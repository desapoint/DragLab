using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal sealed class TypedInventoryMoveOwnerFacts
    {
        internal readonly string EngineId, EngineModel, EngineName;
        internal readonly CheckoutCarCoreWitness Car;
        internal readonly int Cash;
        internal readonly long LastEconomyTicks;

        internal TypedInventoryMoveOwnerFacts(EngineAssemblyInstance engine, OwnedCar car, int cash, long lastEconomyUtcTicks)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            if (cash < 0 || lastEconomyUtcTicks < 0) throw new ArgumentOutOfRangeException(nameof(cash));
            EngineId = engine.instanceId;
            EngineModel = engine.vehicleDefinitionId;
            EngineName = engine.customName;
            Car = car == null ? null : new CheckoutCarCoreWitness(car);
            Cash = cash;
            LastEconomyTicks = lastEconomyUtcTicks;
        }

        internal bool Matches(PlayerProfile owner, EngineAssemblyInstance engine)
            => owner.cash == Cash && owner.lastEconomyUtcTicks == LastEconomyTicks &&
                (Car == null ? owner.SelectedCar == null : Car.Matches(owner.SelectedCar)) &&
                engine != null && engine.instanceId == EngineId && engine.vehicleDefinitionId == EngineModel && engine.customName == EngineName;
    }

    /// <summary>Detached scoped row changes for a direct physical inventory move.</summary>
    internal sealed class TypedInventoryMoveWrite
    {
        internal const string CommandKind = "InventoryMove";
        static readonly HashSet<string> AllowedTables = new HashSet<string>(StringComparer.Ordinal)
        {
            "part_hardware", "part_conditions", "part_members", "components", "owner_slot_bindings", "installed_slots"
        };

        internal TypedSaveSlotBinding ExpectedBinding { get; }
        internal SqliteStateOwnerReceipt ExpectedOwner { get; }
        internal string CarId { get; }
        internal TypedStateRecord EnginePlacement { get; }
        internal IReadOnlyList<CheckoutRowDelta> Rows { get; }
        internal string OperationId { get; }
        internal TypedStateRecord OperationReceipt { get; }
        internal TypedStateRecord Schema8OperationReceipt { get; }
        internal TypedInventoryMoveOwnerFacts OwnerFacts { get; }
        internal SqliteStateOwnerReceipt NextOwner { get; }

        internal TypedInventoryMoveWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expectedOwner,
            string carId, TypedStateRecord enginePlacement, IReadOnlyList<CheckoutRowDelta> rows,
            string operationId, long acceptedTick, TypedInventoryMoveOwnerFacts ownerFacts = null)
        {
            ExpectedBinding = binding ?? throw new ArgumentNullException(nameof(binding));
            ExpectedOwner = expectedOwner ?? throw new ArgumentNullException(nameof(expectedOwner));
            if (carId != null && string.IsNullOrWhiteSpace(carId)) throw new ArgumentException("Selected car identity must be null or nonblank.", nameof(carId));
            var identity = new StateCommandIdentity(binding.SaveSlot, binding.ResetGeneration, operationId);
            if (acceptedTick <= 0 || acceptedTick > DateTime.MaxValue.Ticks) throw new ArgumentOutOfRangeException(nameof(acceptedTick));
            if (binding.ResetGeneration != expectedOwner.Generation)
                throw new ArgumentException("Selected save binding does not match the expected owner.", nameof(binding));
            if (enginePlacement == null || enginePlacement.TableName != "engine_placements")
                throw new ArgumentException("A detached engine placement dependency is required.", nameof(enginePlacement));
            Schema4CheckoutTables.ValidateScopedRow(enginePlacement);
            string parent = enginePlacement.Fields().Single(field => field.Name == "parent_vehicle_id").Kind == TypedStateValueKind.Null
                ? null : enginePlacement.ReadText("parent_vehicle_id");
            if (enginePlacement.ReadText("engine_id") != enginePlacement.RecordKey || !string.IsNullOrEmpty(parent))
                throw new ArgumentException("Inventory moves require an unchanged detached engine placement.", nameof(enginePlacement));
            if (ownerFacts != null && (ownerFacts.EngineId != enginePlacement.RecordKey || ownerFacts.Car?.CarId != carId))
                throw new ArgumentException("Inventory move facts must match the selected car and detached engine.", nameof(ownerFacts));
            if (rows == null || rows.Count == 0) throw new ArgumentException("Inventory move rows are required.", nameof(rows));

            var owned = new List<CheckoutRowDelta>(rows.Count);
            var keys = new HashSet<(string Table, string Key)>();
            foreach (CheckoutRowDelta delta in rows)
            {
                if (delta == null) throw new ArgumentException("Inventory move rows cannot contain null.", nameof(rows));
                var key = delta.Key;
                if (!AllowedTables.Contains(key.TableName))
                    throw new ArgumentException("Inventory move contains a row outside its write scope: " + key.TableName, nameof(rows));
                if (!keys.Add((key.TableName, key.RecordKey)))
                    throw new ArgumentException("Inventory move contains duplicate row keys.", nameof(rows));
                bool immutable = key.TableName == "part_conditions" || key.TableName == "part_members";
                if (immutable && (delta.Before == null || delta.After == null || !SameRecord(delta.Before, delta.After)))
                    throw new ArgumentException("Inventory moves may only carry unchanged condition and member rows.", nameof(rows));
                if (key.TableName == "part_hardware" && (delta.Before == null || delta.After == null))
                    throw new ArgumentException("Inventory moves must retain the same physical part root.", nameof(rows));
                if (delta.Before != null) Schema4CheckoutTables.ValidateScopedRow(delta.Before);
                if (delta.After != null) Schema4CheckoutTables.ValidateScopedRow(delta.After);
                owned.Add(delta);
            }
            var changedHardware = owned.Where(delta => delta.Key.TableName == "part_hardware" && !SameRecord(delta.Before, delta.After)).ToArray();
            if (changedHardware.Length < 1 || changedHardware.Length > 2)
                throw new ArgumentException("Inventory move may change one whole part and its displaced slot occupant.", nameof(rows));
            string engineId = enginePlacement.ReadText("engine_id");
            var directions = changedHardware.Select(delta =>
            {
                if (!SameRawField(delta.Before, delta.After, "definition_id") ||
                    !SameRawField(delta.Before, delta.After, "storage_id") ||
                    !SameRawField(delta.Before, delta.After, "owned_order") ||
                    !SameRawField(delta.Before, delta.After, "value_version"))
                    throw new ArgumentException("Inventory moves must preserve each part's raw identity, storage and order.", nameof(rows));
                string beforeOwner = NormalizeOwner(OptionalText(delta.Before, "owner_id"));
                string afterOwner = NormalizeOwner(OptionalText(delta.After, "owner_id"));
                long beforeLocation = delta.Before.ReadInt64("location");
                long afterLocation = delta.After.ReadInt64("location");
                bool fromEngine = beforeOwner == engineId && beforeLocation == (long)PartLocation.Assembly;
                bool toEngine = afterOwner == engineId && afterLocation == (long)PartLocation.Assembly;
                bool fromInventory = beforeOwner == null && beforeLocation == (long)PartLocation.Inventory;
                bool toInventory = afterOwner == null && afterLocation == (long)PartLocation.Inventory;
                if (fromInventory && toEngine) return (Delta: delta, ToEngine: true, Slot: delta.After.ReadText("slot"));
                if (fromEngine && toInventory) return (Delta: delta, ToEngine: false, Slot: delta.Before.ReadText("slot"));
                throw new ArgumentException("Inventory move must transfer whole parts between storage and one detached engine.", nameof(rows));
            }).ToArray();
            int incoming = directions.Count(value => value.ToEngine);
            int outgoing = directions.Length - incoming;
            if (incoming > 1 || outgoing > 1 || incoming == 0 && outgoing != 1 || incoming == 1 && outgoing == 1 &&
                !string.Equals(directions.Single(value => value.ToEngine).Slot,
                    directions.Single(value => !value.ToEngine).Slot, StringComparison.Ordinal))
                throw new ArgumentException("Inventory move may install one part, displace that slot's part, or remove one part.", nameof(rows));
            var roots = new HashSet<string>(owned.Where(delta => delta.Key.TableName == "part_hardware" || delta.Key.TableName == "components")
                .Select(delta => delta.Key.RecordKey), StringComparer.Ordinal);
            var movedPartIds = new HashSet<string>(changedHardware.Select(delta => delta.Key.RecordKey), StringComparer.Ordinal);
            if (roots.Count != movedPartIds.Count || roots.Any(id => !movedPartIds.Contains(id)) ||
                movedPartIds.Any(id => owned.Count(delta => delta.Key.TableName == "part_conditions" && delta.Key.RecordKey == id) != 1))
                throw new ArgumentException("Inventory move requires one unchanged condition row for every affected part.", nameof(rows));
            if (owned.Any(delta => delta.Key.TableName == "part_conditions" && !roots.Contains(delta.Key.RecordKey)) ||
                owned.Where(delta => delta.Key.TableName == "part_members").Any(delta => !movedPartIds.Contains(delta.Before.ReadText("part_id"))))
                throw new ArgumentException("Inventory move contains unrelated condition or member evidence.", nameof(rows));
            foreach (var delta in owned.Where(delta => delta.Key.TableName == "owner_slot_bindings" || delta.Key.TableName == "installed_slots"))
                if (delta.Before != null && delta.Before.ReadText("owner_id") != engineId ||
                    delta.After != null && delta.After.ReadText("owner_id") != engineId)
                    throw new ArgumentException("Inventory move slot scope must belong to the detached engine.", nameof(rows));

            CarId = carId;
            EnginePlacement = enginePlacement;
            Rows = owned.AsReadOnly();
            OwnerFacts = ownerFacts;
            OperationId = identity.OperationId;
            NextOwner = new SqliteStateOwnerReceipt(checked(expectedOwner.CommitId + 1), expectedOwner.Generation,
                checked(expectedOwner.LedgerRevision + 1), expectedOwner.ContentRevision, expectedOwner.PhysicsIdentity);
            using var sha = SHA256.Create();
            byte[] original = sha.ComputeHash(CanonicalIntent(identity, CarId, EnginePlacement, Rows));
            OperationReceipt = CreateOperationReceipt(identity, acceptedTick, sha, original, 1);
            if (ownerFacts != null)
                Schema8OperationReceipt = CreateOperationReceipt(identity, acceptedTick, sha, GarageIntent(original), 2);
        }

        TypedStateRecord CreateOperationReceipt(StateCommandIdentity identity, long acceptedTick, SHA256 sha, byte[] digest, int version)
        {
            var fields = new[]
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Text("command_kind", CommandKind),
                TypedStateField.Int64("intent_version", version),
                TypedStateField.Text("intent_hex", TypedStateEncoding.ToLowerHex(digest)),
                TypedStateField.Text("intent_sha256_hex", TypedStateEncoding.ToLowerHex(sha.ComputeHash(digest))),
                TypedStateField.Int64("ledger_revision_before", ExpectedOwner.LedgerRevision),
                TypedStateField.Int64("ledger_revision_after", NextOwner.LedgerRevision),
                TypedStateField.Int64("storage_commit_before", ExpectedOwner.CommitId),
                TypedStateField.Int64("storage_commit_after", NextOwner.CommitId),
                TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                TypedStateField.Int64("committed_utc_ticks", acceptedTick),
                TypedStateField.Null("domain_receipt_id")
            };
            return new TypedStateRecord(TypedCheckoutReceiptRecords.OperationTable, TypedCheckoutReceiptRecords.Key(identity), fields);
        }

        byte[] GarageIntent(byte[] original)
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Blob("original_intent", original),
                TypedStateField.Text("engine_model", OwnerFacts.EngineModel),
                Text("engine_name", OwnerFacts.EngineName),
                TypedStateField.Int64("cash", OwnerFacts.Cash),
                TypedStateField.Int64("economy_ticks", OwnerFacts.LastEconomyTicks)
            };
            var car = OwnerFacts.Car;
            if (car != null)
            {
                fields.Add(TypedStateField.Text("car_model", car.VehicleId));
                fields.Add(TypedStateField.Text("chassis_id", car.ChassisId));
                fields.Add(Text("garage_job_id", car.GarageJobId));
                fields.Add(Text("mounted_engine_id", car.EngineId));
                fields.Add(TypedStateField.Int64("installed_version", car.InstalledVersion));
                fields.Add(TypedStateField.Int64("fuel_initialized", car.FuelInitialized ? 1 : 0));
                if (car.Fuel != null)
                {
                    fields.Add(TypedStateField.Int64("fuel_litres_bits", BitConverter.DoubleToInt64Bits(car.Fuel.Litres)));
                    fields.Add(TypedStateField.Int64("fuel_cumulative_used_bits", BitConverter.DoubleToInt64Bits(car.Fuel.CumulativeUsedLitres)));
                    fields.Add(TypedStateField.Int64("fuel_flow_bits", BitConverter.DoubleToInt64Bits(car.Fuel.FlowLitresPerSecond)));
                }
            }
            return new TypedStateRecord("inventory_move_intent", "v2", fields).HashBytes();

            TypedStateField Text(string key, string value)
                => value == null ? TypedStateField.Null(key) : TypedStateField.Text(key, value);
        }

        internal static CheckoutRowDelta[] CaptureRows(StoredEnginePartMove move)
        {
            var rows = new List<CheckoutRowDelta>();
            foreach (var part in move.Parts)
            {
                rows.Add(new CheckoutRowDelta(TypedPartRecord.CaptureHardware(part.Before, part.Order),
                    TypedPartRecord.CaptureHardware(part.After, part.Order)));
                rows.Add(new CheckoutRowDelta(CaptureComponent(part.Before), CaptureComponent(part.After)));
                Keep(TypedPartRecord.CaptureCondition(part.Before.instanceId, part.Before.condition));
                foreach (var member in TypedPartRecord.CaptureMembers(part.Before)) Keep(member);
            }
            var before = CaptureBindings(move.Engine.instanceId, move.BeforeBindings).ToDictionary(row => (row.TableName, row.RecordKey));
            var after = CaptureBindings(move.Engine.instanceId, move.AfterBindings).ToDictionary(row => (row.TableName, row.RecordKey));
            foreach (var key in before.Keys.Union(after.Keys))
            {
                before.TryGetValue(key, out var old);
                after.TryGetValue(key, out var next);
                rows.Add(new CheckoutRowDelta(old, next));
            }
            return rows.ToArray();

            void Keep(TypedStateRecord row) => rows.Add(new CheckoutRowDelta(row, row));
        }

        internal static TypedStateRecord CaptureComponent(PartInstance part) =>
            new TypedStateRecord("components", part.instanceId, new[]
            {
                TypedStateField.Text("id", part.instanceId), TypedStateField.Text("definition_id", part.definitionId),
                string.IsNullOrEmpty(part.ownerId) ? TypedStateField.Null("owner_id") : TypedStateField.Text("owner_id", part.ownerId),
                TypedStateField.Int64("location", (int)part.location)
            });

        internal static IEnumerable<TypedStateRecord> CaptureBindings(string engineId, IReadOnlyList<SlotBinding> bindings)
        {
            var owner = TypedStateField.Text("owner_id", engineId);
            for (int index = 0; index < bindings.Count; index++)
            {
                var binding = bindings[index];
                yield return TypedOwnerPlacementRecords.CaptureBinding(engineId, binding, index);
                var slot = TypedStateField.Text("slot", binding.slot);
                yield return new TypedStateRecord("installed_slots", TypedStateEncoding.CompositeKey(owner, slot),
                    new[] { owner, slot, TypedStateField.Text("part_id", binding.partInstanceId) });
            }
        }

        static byte[] CanonicalIntent(StateCommandIdentity identity, string carId,
            TypedStateRecord enginePlacement, IReadOnlyList<CheckoutRowDelta> rows)
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                carId == null ? TypedStateField.Null("car_id") : TypedStateField.Text("car_id", carId),
                TypedStateField.Blob("engine_placement", enginePlacement.CanonicalBytes()),
                TypedStateField.Int64("row_count", rows.Count)
            };
            int index = 0;
            foreach (var delta in rows.OrderBy(value => value.Key.TableName, StringComparer.Ordinal)
                .ThenBy(value => value.Key.RecordKey, StringComparer.Ordinal))
            {
                string key = TypedStateEncoding.CompositeKey(TypedStateField.Text("table", delta.Key.TableName),
                    TypedStateField.Text("record_key", delta.Key.RecordKey));
                var row = new TypedStateRecord("inventory_move_intent_row", key, new[]
                {
                    delta.Before == null ? TypedStateField.Null("before") : TypedStateField.Blob("before", delta.Before.CanonicalBytes()),
                    delta.After == null ? TypedStateField.Null("after") : TypedStateField.Blob("after", delta.After.CanonicalBytes())
                });
                fields.Add(TypedStateField.Blob("row_" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture), row.CanonicalBytes()));
                index++;
            }
            return new TypedStateRecord("inventory_move_intent", "v1", fields.ToArray()).CanonicalBytes();
        }

        internal static bool SameRecord(TypedStateRecord left, TypedStateRecord right)
            => left == null ? right == null : right != null && left.HashHex() == right.HashHex();

        static string OptionalText(TypedStateRecord row, string name)
        {
            var field = row.Fields().Single(value => value.Name == name);
            return field.Kind == TypedStateValueKind.Null ? null : row.ReadText(name);
        }

        static string NormalizeOwner(string value) => string.IsNullOrEmpty(value) ? null : value;

        static bool SameRawField(TypedStateRecord left, TypedStateRecord right, string name)
        {
            var a = left.Fields().Single(field => field.Name == name);
            var b = right.Fields().Single(field => field.Name == name);
            if (a.Kind != b.Kind) return false;
            switch (a.Kind)
            {
                case TypedStateValueKind.Null: return true;
                case TypedStateValueKind.Text: return string.Equals(a.TextValue, b.TextValue, StringComparison.Ordinal);
                case TypedStateValueKind.Int64: return a.Int64Value == b.Int64Value;
                case TypedStateValueKind.Blob: return a.BlobCopy().AsSpan().SequenceEqual(b.BlobCopy());
                default: return false;
            }
        }
    }

    internal enum TypedInventoryMoveStatus
    {
        Committed,
        RolledBack,
        Stale,
        Unknown
    }

    /// <summary>Storage result with exact owner-version and integrity proofs.</summary>
    internal sealed class TypedInventoryMoveOutcome
    {
        internal readonly TypedInventoryMoveStatus Status;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner;
        internal readonly SqliteStateOwnerReceipt NextOwner;
        internal readonly string Error;
        internal readonly string BeforeDigest;
        internal readonly string AfterDigest;
        internal readonly bool RequiresRecovery;

        internal TypedInventoryMoveOutcome(TypedInventoryMoveStatus status, SqliteStateOwnerReceipt expectedOwner,
            SqliteStateOwnerReceipt nextOwner, string error, string beforeDigest = null, string afterDigest = null,
            bool requiresRecovery = false)
        {
            Status = status;
            ExpectedOwner = expectedOwner;
            NextOwner = nextOwner;
            Error = error;
            BeforeDigest = beforeDigest;
            AfterDigest = afterDigest;
            RequiresRecovery = requiresRecovery;
        }
    }
}
