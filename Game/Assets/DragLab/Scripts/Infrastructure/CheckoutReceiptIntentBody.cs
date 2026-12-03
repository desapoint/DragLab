using System;
using System.IO;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Owned immutable values captured for one checkout authorization.</summary>
    internal sealed class CheckoutReceiptIntentBody
    {
        internal readonly string CarId;
        internal readonly string QuoteId;
        internal readonly long IssuedTick;
        internal readonly long ExpiresTick;
        internal readonly int NetTotal;
        internal readonly CartRowsSnapshot Rows;

        internal CheckoutReceiptIntentBody(string carId, string quoteId, long issuedTick, long expiresTick,
            int netTotal, CartRowsSnapshot rows)
        {
            CarId = carId; QuoteId = quoteId; IssuedTick = issuedTick; ExpiresTick = expiresTick;
            NetTotal = netTotal; Rows = rows;
        }
    }

    /// <summary>Bounded, versioned little-endian wire format for checkout intent facts.</summary>
    internal static class CheckoutReceiptIntentCodec
    {
        const int Magic = 0x31494344; // DCI1
        const int MaximumRows = 100;
        const int MaximumPositions = 99;
        const int MaximumTextBytes = CheckoutReceiptWireWriter.MaxTextBytes;
        // Header, metadata, row markers and all bounded row fields/positions.
        internal const int MaximumBytes = 4 + 2 * (4 + MaximumTextBytes) + 8 + 8 + 4 + 4 +
            MaximumRows * (1 + 5 * (4 + MaximumTextBytes) + 4 + 3 + 4 + 4 + 4 +
                MaximumPositions * (4 + MaximumTextBytes));

        internal static byte[] Encode(CheckoutReceiptIntentBody value)
        {
            ValidateCount(value);
            using (var writer = new CheckoutReceiptWireWriter(MaximumBytes))
            {
                writer.WriteInt(Magic); writer.WriteText(value.CarId); writer.WriteText(value.QuoteId);
                writer.WriteLong(value.IssuedTick); writer.WriteLong(value.ExpiresTick); writer.WriteInt(value.NetTotal);
                writer.WriteInt(value.Rows.Count);
                for (int i = 0; i < value.Rows.Count; i++) WriteRow(writer, value.Rows.GetRow(i));
                return writer.Finish();
            }
        }

        internal static void Validate(CheckoutReceiptIntentBody value)
        {
            ValidateCount(value);
            CheckoutReceiptWireWriter.MeasureText(value.CarId);
            CheckoutReceiptWireWriter.MeasureText(value.QuoteId);
            for (int i = 0; i < value.Rows.Count; i++)
            {
                var row = value.Rows.GetRow(i);
                ValidateRow(row);
                CheckoutReceiptWireWriter.MeasureText(row.DefinitionId);
                CheckoutReceiptWireWriter.MeasureText(row.PreparationOwner);
                CheckoutReceiptWireWriter.MeasureText(row.AssetId);
                CheckoutReceiptWireWriter.MeasureText(row.Role);
                CheckoutReceiptWireWriter.MeasureText(row.DestinationId);
                for (int position = 0; position < row.PositionCount; position++)
                    CheckoutReceiptWireWriter.MeasureText(row.PositionAt(position));
            }
        }

        internal static CheckoutReceiptIntentBody Decode(ReadOnlySpan<byte> bytes)
        {
            var reader = new CheckoutReceiptWireReader(bytes, MaximumBytes);
            if (reader.ReadInt() != Magic) throw new InvalidDataException("Checkout intent magic or version is invalid.");
            string car = reader.ReadText(), quote = reader.ReadText();
            long issued = reader.ReadLong(), expires = reader.ReadLong(); int total = reader.ReadInt();
            if (!StateCommandIdentity.ValidToken(car, 192) || !StateCommandIdentity.ValidToken(quote, 192) ||
                issued < 0 || expires <= issued || expires > DateTime.MaxValue.Ticks)
                throw new InvalidDataException("Checkout intent metadata is invalid.");
            int count = reader.ReadCount(MaximumRows);
            if (count == 0) throw new InvalidDataException("Checkout intent has no rows.");
            var lines = new PartCartLine[count];
            for (int i = 0; i < count; i++) lines[i] = ReadRow(ref reader);
            reader.RequireEnd();
            return new CheckoutReceiptIntentBody(car, quote, issued, expires, total, CartRowsSnapshot.Capture(lines));
        }

        static void ValidateCount(CheckoutReceiptIntentBody value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (!StateCommandIdentity.ValidToken(value.CarId, 192) || !StateCommandIdentity.ValidToken(value.QuoteId, 192) ||
                value.IssuedTick < 0 || value.ExpiresTick <= value.IssuedTick || value.ExpiresTick > DateTime.MaxValue.Ticks || value.Rows == null)
                throw new InvalidDataException("Checkout intent metadata is invalid.");
            if (value.Rows.Count < 1 || value.Rows.Count > MaximumRows) throw new InvalidDataException("Checkout row count is invalid.");
        }

        static void ValidateRow(CartRowValue row)
        {
            if (row == null || row.IsNullRow) throw new InvalidDataException("Checkout intent contains an empty row.");
            if (row.Quantity < 1 || row.Quantity > 99 || !Enum.IsDefined(typeof(CartAction), row.Action) ||
                !Enum.IsDefined(typeof(InventoryKind), row.Destination) || row.PositionCount > MaximumPositions)
                throw new InvalidDataException("Checkout row action, destination, quantity, or positions are invalid.");
        }

        static void WriteRow(CheckoutReceiptWireWriter writer, CartRowValue row)
        {
            ValidateRow(row);
            writer.WriteFlag(false);
            writer.WriteText(row.DefinitionId); writer.WriteInt(row.Quantity); writer.WriteFlag(row.Install);
            writer.WriteFlag(row.PreparedBlock); writer.WriteText(row.PreparationOwner); writer.WriteInt((int)row.Action);
            writer.WriteText(row.AssetId); writer.WriteText(row.Role); writer.WriteText(row.DestinationId);
            writer.WriteInt((int)row.Destination); writer.WriteFlag(row.PositionsWasNull);
            writer.WriteInt(row.PositionCount);
            for (int i = 0; i < row.PositionCount; i++) writer.WriteText(row.PositionAt(i));
        }

        static PartCartLine ReadRow(ref CheckoutReceiptWireReader reader)
        {
            if (reader.ReadFlag()) throw new InvalidDataException("Checkout intent contains an empty row.");
            var row = new PartCartLine();
            row.definitionId = reader.ReadText(); row.quantity = reader.ReadInt();
            row.install = reader.ReadFlag(); row.preparedBlock = reader.ReadFlag(); row.preparationOwner = reader.ReadText();
            int action = reader.ReadInt(); row.assetId = reader.ReadText(); row.role = reader.ReadText();
            row.destinationId = reader.ReadText(); int destination = reader.ReadInt(); row.positions = null;
            row.action = (CartAction)action; row.destination = (InventoryKind)destination;
            bool positionsNull = reader.ReadFlag(); int positions = reader.ReadCount(MaximumPositions);
            if (row.quantity < 1 || row.quantity > 99 || !Enum.IsDefined(typeof(CartAction), row.action) ||
                !Enum.IsDefined(typeof(InventoryKind), row.destination) || positionsNull && positions != 0)
                throw new InvalidDataException("Checkout row action, destination, quantity, or positions are invalid.");
            if (!positionsNull)
            {
                row.positions = new System.Collections.Generic.List<string>(positions);
                for (int i = 0; i < positions; i++) row.positions.Add(reader.ReadText());
            }
            return row;
        }
    }

    /// <summary>Shared bounded primitive writer for strict binary records.</summary>
    internal sealed class CheckoutReceiptWireWriter : IDisposable
    {
        internal const int MaxTextBytes = 1024;
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        readonly int maximumBytes;
        readonly MemoryStream stream;
        bool finished;

        internal CheckoutReceiptWireWriter(int maximumBytes)
        {
            if (maximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
            this.maximumBytes = maximumBytes; stream = new MemoryStream(Math.Min(maximumBytes, 4096));
        }
        internal void WriteInt(int value) { Ensure(4); WriteByte((byte)value); WriteByte((byte)(value >> 8)); WriteByte((byte)(value >> 16)); WriteByte((byte)(value >> 24)); }
        internal void WriteLong(long value) { Ensure(8); ulong bits = unchecked((ulong)value); for (int i = 0; i < 8; i++) WriteByte((byte)(bits >> (8 * i))); }
        internal void WriteFlag(bool value) => WriteByte(value ? (byte)1 : (byte)0);
        internal void WriteText(string value)
        {
            if (value == null) { WriteInt(-1); return; }
            int size = MeasureText(value);
            Ensure(checked(4 + size)); WriteInt(size);
            byte[] encoded;
            try { encoded = StrictUtf8.GetBytes(value); }
            catch (EncoderFallbackException e) { throw new InvalidDataException("Text contains invalid Unicode.", e); }
            stream.Write(encoded, 0, encoded.Length);
        }
        internal static int MeasureText(string value)
        {
            if (value == null) return 0;
            int size;
            try { size = StrictUtf8.GetByteCount(value); }
            catch (EncoderFallbackException e) { throw new InvalidDataException("Text contains invalid Unicode.", e); }
            if (size > MaxTextBytes) throw new InvalidDataException("Text exceeds the wire byte limit.");
            return size;
        }
        internal byte[] Finish() { if (finished) throw new InvalidOperationException("Writer is already finished."); finished = true; return stream.ToArray(); }
        void Ensure(int count) { if (finished) throw new InvalidOperationException("Writer is already finished."); if (count < 0 || stream.Length > maximumBytes - count) throw new InvalidDataException("Wire record exceeds its byte limit."); }
        void WriteByte(byte value) { Ensure(1); stream.WriteByte(value); }
        public void Dispose() => stream.Dispose();
    }

    /// <summary>Shared strict primitive reader over a bounded byte span.</summary>
    internal ref struct CheckoutReceiptWireReader
    {
        internal const int MaxTextBytes = 1024;
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        readonly ReadOnlySpan<byte> bytes;
        readonly int maximumBytes;
        int offset;
        internal CheckoutReceiptWireReader(ReadOnlySpan<byte> bytes, int maximumBytes)
        {
            if (maximumBytes < 0 || bytes.Length > maximumBytes) throw new InvalidDataException("Wire record exceeds its byte limit.");
            this.bytes = bytes; this.maximumBytes = maximumBytes; offset = 0;
        }
        internal int ReadInt() { Require(4); int value = bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16 | bytes[offset + 3] << 24; offset += 4; return value; }
        internal long ReadLong() { Require(8); ulong value = 0; for (int i = 0; i < 8; i++) value |= (ulong)bytes[offset + i] << (8 * i); offset += 8; return unchecked((long)value); }
        internal bool ReadFlag() { Require(1); byte value = bytes[offset++]; if (value > 1) throw new InvalidDataException("Wire flag is invalid."); return value == 1; }
        internal string ReadText()
        {
            int length = ReadInt(); if (length == -1) return null;
            if (length < 0 || length > MaxTextBytes) throw new InvalidDataException("Wire text length is invalid.");
            Require(length);
            try { string result = StrictUtf8.GetString(bytes.Slice(offset, length)); offset += length; return result; }
            catch (DecoderFallbackException e) { throw new InvalidDataException("Wire text is not valid UTF-8.", e); }
        }
        internal int ReadCount(int maximum) { int count = ReadInt(); if (count < 0 || count > maximum) throw new InvalidDataException("Wire count is invalid."); return count; }
        internal void RequireEnd() { if (offset != bytes.Length) throw new InvalidDataException("Wire record has trailing bytes."); }
        void Require(int length) { if (length < 0 || offset > bytes.Length - length || bytes.Length > maximumBytes) throw new InvalidDataException("Wire record is truncated or out of bounds."); }
    }
}
