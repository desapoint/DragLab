using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    // A detached race snapshot only. Migration 001 restricts pending_checkpoints.payload to
    // JSON-valid text, so frame the binary bytes as one quoted Base64 value until the
    // dedicated journal schema replaces that column. No object serialization is involved.
    internal static class TypedRaceJournal
    {
        const string Prefix = "\"DLCP1:";
        const int MaximumBytes = 4 * 1024 * 1024;
        const int DigestSize = 32;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static bool IsTyped(string value) => value != null && value.StartsWith(Prefix, StringComparison.Ordinal);

        internal static string Encode(RunCheckpoint snapshot, long commit, long revision)
        {
            if (!snapshot.hasFuel || snapshot.settled || snapshot.fluids == null ||
                snapshot.components.Count < 1 || snapshot.components.Count > 256)
                throw new InvalidDataException("A race journal needs one complete, open vehicle snapshot.");
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer, Utf8, true);
            writer.Write(commit);
            writer.Write(revision);
            writer.Write(snapshot.version);
            Text(snapshot.model);
            Text(snapshot.runId);
            Text(snapshot.ownedVehicleId);
            writer.Write(snapshot.tick);
            writer.Write(snapshot.thermalUtcTicks);
            writer.Write(snapshot.fuel.litres);
            writer.Write(snapshot.fuel.cumulativeUsedLitres);
            writer.Write(snapshot.fuel.flowLitresPerSecond);
            Row(TypedFluidStateRecord.FromFluidState("car", snapshot.ownedVehicleId, snapshot.fluids).AsStateRecord());
            writer.Write(snapshot.components.Count);
            for (int index = 0; index < snapshot.components.Count; index++)
            {
                var part = snapshot.components[index];
                Row(TypedPartRecord.CaptureHardware(part, index));
                Row(TypedPartRecord.CaptureCondition(part.instanceId, part.condition));
                var members = TypedPartRecord.CaptureMembers(part);
                if (members.Length > 128) throw new InvalidDataException("Too many race component members.");
                writer.Write(members.Length);
                foreach (var member in members) Row(member);
            }
            using var sha = SHA256.Create();
            writer.Write(sha.ComputeHash(buffer.GetBuffer(), 0, checked((int)buffer.Length)));
            return Prefix + Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length) + "\"";

            void Text(string value)
            {
                if (Utf8.GetByteCount(value) > 65536) throw new InvalidDataException("Race journal text is too long.");
                TypedStateEncoding.WriteText(buffer, value);
            }
            void Row(TypedStateRecord row)
            {
                if (row.Fields().Length > 64) throw new InvalidDataException("Too many race journal fields.");
                writer.Write(row.CanonicalBytes());
                if (buffer.Length > MaximumBytes - DigestSize)
                    throw new InvalidDataException("Race journal exceeds its storage bound.");
            }
        }

        internal static RunCheckpoint Decode(string payload, string run, long commit, out long revision)
        {
            if (!IsTyped(payload) || payload.Length > Prefix.Length + ((MaximumBytes + 2) / 3) * 4 + 1 ||
                payload[payload.Length - 1] != '"') throw new InvalidDataException("Invalid race journal frame.");
            string encoded = payload.Substring(Prefix.Length, payload.Length - Prefix.Length - 1);
            byte[] bytes = Convert.FromBase64String(encoded);
            int size = bytes.Length - DigestSize;
            if (size <= 0 || bytes.Length > MaximumBytes || Convert.ToBase64String(bytes) != encoded)
                throw new InvalidDataException("Invalid race journal length or encoding.");
            using var sha = SHA256.Create();
            if (!bytes.AsSpan(size).SequenceEqual(sha.ComputeHash(bytes, 0, size)))
                throw new InvalidDataException("Race journal checksum mismatch.");

            using var buffer = new MemoryStream(bytes, 0, size, false);
            using var reader = new BinaryReader(buffer, Utf8);
            if (reader.ReadInt64() != commit) throw new InvalidDataException("Race journal belongs to another storage commit.");
            revision = reader.ReadInt64();
            var snapshot = new RunCheckpoint
            {
                version = reader.ReadInt32(), model = Text(), runId = Text(), ownedVehicleId = Text(),
                tick = reader.ReadInt64(), thermalUtcTicks = reader.ReadInt64(), hasFuel = true,
                fuel = new FuelState { litres = reader.ReadDouble(), cumulativeUsedLitres = reader.ReadDouble(),
                    flowLitresPerSecond = reader.ReadDouble() }
            };
            if (run != snapshot.runId || revision < 0 || snapshot.tick < 0 ||
                snapshot.version != MechanicsSchema.Version || string.IsNullOrEmpty(snapshot.model))
                throw new InvalidDataException("Race journal identity or simulation version mismatch.");
            var fluids = TypedFluidStateRecord.FromStateRecord(Row());
            if (fluids.OwnerKind != "car" || fluids.OwnerId != snapshot.ownedVehicleId)
                throw new InvalidDataException("Race journal fluid owner mismatch.");
            snapshot.fluids = fluids.Restore();
            int count = Count(256);
            if (count == 0) throw new InvalidDataException("Race journal has no installed hardware.");
            for (int index = 0; index < count; index++)
            {
                var hardware = Row();
                var condition = Row();
                var members = new TypedStateRecord[Count(128)];
                for (int j = 0; j < members.Length; j++) members[j] = Row();
                var part = TypedPartRecord.Restore(hardware, condition, members, out var order);
                if (order != index) throw new InvalidDataException("Race journal hardware order mismatch.");
                snapshot.components.Add(part);
            }
            if (buffer.Position != size) throw new InvalidDataException("Trailing race journal data.");
            return snapshot;

            int Count(int limit)
            {
                int value = reader.ReadInt32();
                if (value < 0 || value > limit) throw new InvalidDataException("Invalid race journal count.");
                return value;
            }
            string Text()
            {
                int length = Count(size);
                if (length > buffer.Length - buffer.Position) throw new EndOfStreamException();
                string value = Utf8.GetString(bytes, (int)buffer.Position, length);
                buffer.Position += length;
                return value;
            }
            TypedStateRecord Row()
            {
                if (Text() != "draglab-record/v1") throw new InvalidDataException("Unknown race journal row version.");
                string table = Text(), key = Text();
                var fields = new TypedStateField[Count(64)];
                for (int j = 0; j < fields.Length; j++)
                {
                    string name = Text();
                    switch ((TypedStateValueKind)reader.ReadByte())
                    {
                        case TypedStateValueKind.Null: fields[j] = TypedStateField.Null(name); break;
                        case TypedStateValueKind.Text: fields[j] = TypedStateField.Text(name, Text()); break;
                        case TypedStateValueKind.Int64: fields[j] = TypedStateField.Int64(name, reader.ReadInt64()); break;
                        default: throw new InvalidDataException("Unsupported race journal field.");
                    }
                }
                return new TypedStateRecord(table, key, fields);
            }
        }
    }
}
