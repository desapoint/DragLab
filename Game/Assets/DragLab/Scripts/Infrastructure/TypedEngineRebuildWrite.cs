using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Immutable, scoped Start/Collect request over the schema-5 rebuild rows.</summary>
    internal sealed class TypedEngineRebuildWrite
    {
        internal const string StartCommandKind = "EngineRebuildStart";
        internal const string CollectCommandKind = "EngineRebuildCollect";
        internal readonly TypedSaveSlotBinding ExpectedBinding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner, NextOwner;
        internal readonly string CarId, OperationId, JobId, CommandKind;
        internal readonly bool IsStart;
        internal readonly string EngineId;
        internal readonly long AcceptedUtcTicks;
        internal readonly long LastEconomyUtcTicksBefore, LastEconomyUtcTicksAfter;
        internal readonly int Price, CashBefore, CashAfter;
        internal readonly string FilterDefinitionId, FilterPartId;
        internal readonly TypedStateRecord ExpectedJob, AfterJob, CarBeforeFacts, CarAfterFacts;
        internal readonly TypedStateRecord BeforeFuel, AfterFuel;
        internal readonly TypedStateRecord EngineFacts, CartFacts;
        internal readonly TypedEngineRebuildSupplyRequirement[] SupplyRequirements;
        internal readonly TypedEngineRebuildSupplyDelta[] SupplyDeltas;
        internal readonly TypedStateRecord ExpectedEconomy, NextEconomy, OperationReceipt, Schema8OperationReceipt;
        internal readonly IReadOnlyList<CheckoutRowDelta> Rows;
        internal readonly SqliteEconomyReceipt PaidReceipt;
        internal readonly int ReceiptCountBefore;
        internal readonly string OldestReceiptIdBefore, NextOldestReceiptIdBefore;
        internal readonly long LatestReceiptRevisionBefore;

        internal TypedEngineRebuildWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expectedOwner, EngineRebuildPlan plan)
        {
            ExpectedBinding = binding ?? throw new ArgumentNullException(nameof(binding));
            ExpectedOwner = expectedOwner ?? throw new ArgumentNullException(nameof(expectedOwner));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (binding.ResetGeneration != expectedOwner.Generation || plan.ExpectedOwnerRevision != expectedOwner.LedgerRevision ||
                plan.ExpectedStorageCommit != expectedOwner.CommitId)
                throw new ArgumentException("Rebuild plan does not match the selected save owner.", nameof(plan));
            if (string.IsNullOrWhiteSpace(plan.CarId) || string.IsNullOrWhiteSpace(plan.OperationId) ||
                plan.AcceptedUtcTicks <= 0 || plan.AcceptedUtcTicks > DateTime.MaxValue.Ticks || plan.Price < 0 ||
                plan.CashBefore < 0 || plan.CashAfter < 0 || plan.LastEconomyUtcTicksBefore < 0 ||
                plan.LastEconomyUtcTicksAfter < 0 || plan.LastEconomyUtcTicksAfter > DateTime.MaxValue.Ticks)
                throw new ArgumentException("Rebuild plan identity, price, cash or clock is invalid.", nameof(plan));

            bool start = plan.Kind == EngineRebuildCommandKind.Start;
            IsStart = start;
            EngineId = plan.CarAfter?.EngineId ?? plan.CarBefore?.EngineId;
            if (start != (plan.Receipt != null) || start && plan.ExpectedJob != null || !start && plan.ExpectedJob == null ||
                start && (plan.AfterJob == null || !plan.AfterJob.active || plan.AfterJob.startedUtcTicks != plan.AcceptedUtcTicks ||
                    plan.AfterJob.id != plan.JobId || plan.AfterJob.paidPrice != plan.Price || plan.CashAfter != plan.CashBefore - plan.Price ||
                    plan.LastEconomyUtcTicksAfter != plan.AcceptedUtcTicks) ||
                !start && (plan.AfterJob != null || plan.CashAfter != plan.CashBefore ||
                    plan.LastEconomyUtcTicksAfter != plan.LastEconomyUtcTicksBefore || plan.SupplyDeltas.Length != 0))
                throw new ArgumentException("Rebuild plan does not match its Start/Collect transition.", nameof(plan));
            if (!start && plan.ExpectedJob.id != plan.JobId)
                throw new ArgumentException("Collect job identity differs from its accepted plan.", nameof(plan));

            CarId = plan.CarId;
            OperationId = plan.OperationId;
            JobId = plan.JobId;
            AcceptedUtcTicks = plan.AcceptedUtcTicks;
            CommandKind = start ? StartCommandKind : CollectCommandKind;
            Price = plan.Price; CashBefore = plan.CashBefore; CashAfter = plan.CashAfter;
            LastEconomyUtcTicksBefore = plan.LastEconomyUtcTicksBefore; LastEconomyUtcTicksAfter = plan.LastEconomyUtcTicksAfter;
            FilterDefinitionId = plan.FilterDefinitionId; FilterPartId = plan.FilterPartId;
            ExpectedJob = plan.ExpectedJob == null ? null : JobRecord(CarId, plan.ExpectedJob);
            AfterJob = plan.AfterJob == null ? null : JobRecord(CarId, plan.AfterJob);
            CarBeforeFacts = plan.CarBefore == null ? null : CarRecord(plan.CarBefore);
            CarAfterFacts = plan.CarAfter == null ? null : CarRecord(plan.CarAfter);
            BeforeFuel = FuelRecord(plan.CarBefore?.Fuel, CarId);
            AfterFuel = FuelRecord(plan.CarAfter?.Fuel, CarId);
            EngineFacts = EngineRecord(plan.EngineFacts);
            CartFacts = CartRecord(plan.CartFacts);
            SupplyRequirements = plan.SupplyRequirements.Select(value => new TypedEngineRebuildSupplyRequirement(value)).ToArray();
            SupplyDeltas = plan.SupplyDeltas.Select(value => new TypedEngineRebuildSupplyDelta(value)).ToArray();
            NextOwner = new SqliteStateOwnerReceipt(checked(expectedOwner.CommitId + 1), expectedOwner.Generation,
                checked(expectedOwner.LedgerRevision + 1), expectedOwner.ContentRevision, expectedOwner.PhysicsIdentity);
            ExpectedEconomy = new SqliteEconomyState(plan.CashBefore, expectedOwner.LedgerRevision,
                plan.LastEconomyUtcTicksBefore).AsStateRecord();
            NextEconomy = new SqliteEconomyState(plan.CashAfter, NextOwner.LedgerRevision,
                plan.LastEconomyUtcTicksAfter).AsStateRecord();
            ReceiptCountBefore = plan.ReceiptCountBefore;
            OldestReceiptIdBefore = plan.OldestReceiptIdBefore;
            NextOldestReceiptIdBefore = plan.NextOldestReceiptIdBefore;
            LatestReceiptRevisionBefore = plan.LatestReceiptRevisionBefore;
            PaidReceipt = start ? SqliteEconomyReceipt.Capture(plan.Receipt, 0) : null;
            Rows = BuildRows(plan).AsReadOnly();
            using var sha = SHA256.Create();
            byte[] priorIntent = sha.ComputeHash(CanonicalIntent());
            OperationReceipt = CreateReceipt(sha, priorIntent, 1);
            // Keep the predecessor intent byte-for-byte stable. Schema 8 also
            // authenticates the exact fuel values that each transition retains.
            var intent = new TypedStateRecord("engine_rebuild_intent", "v2", new[]
            {
                TypedStateField.Blob("prior_intent", priorIntent),
                BeforeFuel == null ? TypedStateField.Null("before_fuel") : TypedStateField.Blob("before_fuel", BeforeFuel.CanonicalBytes()),
                AfterFuel == null ? TypedStateField.Null("after_fuel") : TypedStateField.Blob("after_fuel", AfterFuel.CanonicalBytes())
            });
            Schema8OperationReceipt = CreateReceipt(sha, intent.HashBytes(), 2);
        }

        TypedStateRecord CreateReceipt(SHA256 sha, byte[] intent, int version)
        {
            var identity = new StateCommandIdentity(ExpectedBinding.SaveSlot, ExpectedBinding.ResetGeneration, OperationId);
            return new TypedStateRecord(TypedCheckoutReceiptRecords.OperationTable, TypedCheckoutReceiptRecords.Key(identity), new[]
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Text("command_kind", CommandKind),
                TypedStateField.Int64("intent_version", version),
                TypedStateField.Text("intent_hex", TypedStateEncoding.ToLowerHex(intent)),
                TypedStateField.Text("intent_sha256_hex", TypedStateEncoding.ToLowerHex(sha.ComputeHash(intent))),
                TypedStateField.Int64("ledger_revision_before", ExpectedOwner.LedgerRevision),
                TypedStateField.Int64("ledger_revision_after", NextOwner.LedgerRevision),
                TypedStateField.Int64("storage_commit_before", ExpectedOwner.CommitId),
                TypedStateField.Int64("storage_commit_after", NextOwner.CommitId),
                TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                TypedStateField.Int64("committed_utc_ticks", AcceptedUtcTicks),
                TypedStateField.Null("domain_receipt_id")
            });
        }

        byte[] CanonicalIntent()
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("save_slot", ExpectedBinding.SaveSlot),
                TypedStateField.Int64("reset_generation", ExpectedBinding.ResetGeneration),
                TypedStateField.Text("operation_id", OperationId),
                TypedStateField.Text("car_id", CarId),
                TypedStateField.Text("job_id", JobId),
                TypedStateField.Text("command_kind", CommandKind),
                TypedStateField.Int64("accepted_utc_ticks", AcceptedUtcTicks),
                TypedStateField.Int64("price", Price),
                TypedStateField.Int64("cash_before", CashBefore),
                TypedStateField.Int64("cash_after", CashAfter),
                TypedStateField.Int64("last_economy_before", LastEconomyUtcTicksBefore),
                TypedStateField.Int64("last_economy_after", LastEconomyUtcTicksAfter),
                TypedStateField.Int64("receipt_count_before", ReceiptCountBefore),
                OldestReceiptIdBefore == null ? TypedStateField.Null("oldest_receipt_before") : TypedStateField.Text("oldest_receipt_before", OldestReceiptIdBefore),
                NextOldestReceiptIdBefore == null ? TypedStateField.Null("next_oldest_receipt_before") : TypedStateField.Text("next_oldest_receipt_before", NextOldestReceiptIdBefore),
                TypedStateField.Int64("latest_receipt_revision_before", LatestReceiptRevisionBefore),
                TypedStateField.Text("filter_definition_id", FilterDefinitionId ?? ""),
                TypedStateField.Text("filter_part_id", FilterPartId ?? ""),
                TypedStateField.Int64("row_count", Rows.Count)
            };
            fields.Add(CarBeforeFacts == null ? TypedStateField.Null("car_before") : TypedStateField.Blob("car_before", CarBeforeFacts.CanonicalBytes()));
            fields.Add(CarAfterFacts == null ? TypedStateField.Null("car_after") : TypedStateField.Blob("car_after", CarAfterFacts.CanonicalBytes()));
            fields.Add(EngineFacts == null ? TypedStateField.Null("engine_facts") : TypedStateField.Blob("engine_facts", EngineFacts.CanonicalBytes()));
            fields.Add(CartFacts == null ? TypedStateField.Null("cart_facts") : TypedStateField.Blob("cart_facts", CartFacts.CanonicalBytes()));
            if (ExpectedJob != null)
                fields.Add(TypedStateField.Blob("expected_job", ExpectedJob.CanonicalBytes()));
            else fields.Add(TypedStateField.Null("expected_job"));
            if (AfterJob != null)
                fields.Add(TypedStateField.Blob("after_job", AfterJob.CanonicalBytes()));
            else fields.Add(TypedStateField.Null("after_job"));
            int index = 0;
            foreach (var delta in Rows.OrderBy(value => value.Key.TableName, StringComparer.Ordinal).ThenBy(value => value.Key.RecordKey, StringComparer.Ordinal))
            {
                var key = TypedStateEncoding.CompositeKey(TypedStateField.Text("table", delta.Key.TableName),
                    TypedStateField.Text("record_key", delta.Key.RecordKey));
                var row = new TypedStateRecord("engine_rebuild_intent_row", key, new[]
                {
                    delta.Before == null ? TypedStateField.Null("before") : TypedStateField.Blob("before", delta.Before.CanonicalBytes()),
                    delta.After == null ? TypedStateField.Null("after") : TypedStateField.Blob("after", delta.After.CanonicalBytes())
                });
                fields.Add(TypedStateField.Blob("row_" + index.ToString("D4", CultureInfo.InvariantCulture), row.CanonicalBytes()));
                index++;
            }
            var requirements = SupplyRequirements;
            fields.Add(TypedStateField.Int64("supply_requirement_count", requirements.Length));
            foreach (var item in requirements.OrderBy(value => value.Order))
            {
                string key = "supply_requirement_" + item.Order.ToString("D3", CultureInfo.InvariantCulture);
                fields.Add(TypedStateField.Text(key + "_definition", item.DefinitionId));
                fields.Add(TypedStateField.Int64(key + "_units", item.Units));
                fields.Add(TypedStateField.Int64(key + "_base_price", item.BasePrice));
                fields.Add(TypedStateField.Int64(key + "_quantity", item.Quantity));
                fields.Add(TypedStateField.Int64(key + "_cost", item.Cost));
                fields.Add(TypedStateField.Int64(key + "_fee", item.Fee));
                fields.Add(TypedStateField.Int64(key + "_local_units", item.LocalUnits));
                fields.Add(TypedStateField.Int64(key + "_express_units", item.ExpressUnits));
                fields.Add(TypedStateField.Int64(key + "_stock_generation", item.Stock.Generation));
                fields.Add(TypedStateField.Int64(key + "_stock_position", item.Stock.Position));
                fields.Add(TypedStateField.Int64(key + "_stock_units", item.Stock.Units));
                fields.Add(TypedStateField.Int64(key + "_stock_initial_units", item.Stock.InitialUnits));
                fields.Add(TypedStateField.Int64(key + "_stock_delivery", item.Stock.DeliveryPercent));
                fields.Add(TypedStateField.Int64(key + "_stock_discovered", item.Stock.Discovered ? 1 : 0));
                fields.Add(TypedStateField.Int64(key + "_stock_alias_count", item.Stock.Aliases.Length));
                for (int j = 0; j < item.Stock.Aliases.Length; j++) fields.Add(TypedStateField.Text(key + "_stock_alias_" + j.ToString("D3", CultureInfo.InvariantCulture), item.Stock.Aliases[j]));
                fields.Add(TypedStateField.Int64(key + "_candidate_definition_count", item.Stock.SourceCandidateDefinitionIds.Length));
                for (int j = 0; j < item.Stock.SourceCandidateDefinitionIds.Length; j++)
                    fields.Add(TypedStateField.Text(key + "_candidate_definition_" + j.ToString("D3", CultureInfo.InvariantCulture), item.Stock.SourceCandidateDefinitionIds[j]));
            }
            var supplies = SupplyDeltas;
            fields.Add(TypedStateField.Int64("supply_delta_count", supplies.Length));
            for (int i = 0; i < supplies.Length; i++)
            {
                var item = supplies[i];
                string key = "supply_delta_" + i.ToString("D3", CultureInfo.InvariantCulture);
                fields.Add(TypedStateField.Int64(key + "_group", item.IdentityGroup));
                fields.Add(TypedStateField.Int64(key + "_before", item.Before));
                fields.Add(TypedStateField.Int64(key + "_after", item.After));
                fields.Add(TypedStateField.Int64(key + "_is_hold", item.IsHold ? 1 : 0));
                fields.Add(TypedStateField.Int64(key + "_position_count", item.Positions.Length));
                for (int j = 0; j < item.Positions.Length; j++) fields.Add(TypedStateField.Int64(key + "_position_" + j.ToString("D3", CultureInfo.InvariantCulture), item.Positions[j]));
            }
            fields.Add(PaidReceipt == null ? TypedStateField.Null("paid_receipt") : TypedStateField.Blob("paid_receipt", CanonicalPaidReceipt(PaidReceipt)));
            return new TypedStateRecord("engine_rebuild_intent", "v1", fields).CanonicalBytes();
        }

        static byte[] CanonicalPaidReceipt(SqliteEconomyReceipt receipt)
        {
            var rows = new List<TypedStateField>
            {
                TypedStateField.Text("id", receipt.Id), TypedStateField.Text("operation", receipt.Operation),
                receipt.Target == null ? TypedStateField.Null("target") : TypedStateField.Text("target", receipt.Target),
                TypedStateField.Int64("revision", receipt.Revision), TypedStateField.Int64("utc_ticks", receipt.UtcTicks),
                TypedStateField.Int64("cash_before", receipt.CashBefore), TypedStateField.Int64("cash_after", receipt.CashAfter),
                TypedStateField.Int64("fuel_added_bits", receipt.FuelAddedBits), TypedStateField.Int64("oil_added_bits", receipt.OilAddedBits),
                TypedStateField.Int64("coolant_added_bits", receipt.CoolantAddedBits)
            };
            string[] disposed = receipt.DisposedIds(), retained = receipt.RetainedIds();
            rows.Add(TypedStateField.Int64("disposed_count", disposed.Length));
            rows.Add(TypedStateField.Int64("retained_count", retained.Length));
            for (int i = 0; i < disposed.Length; i++) rows.Add(disposed[i] == null ? TypedStateField.Null("disposed_" + i.ToString("D3", CultureInfo.InvariantCulture)) : TypedStateField.Text("disposed_" + i.ToString("D3", CultureInfo.InvariantCulture), disposed[i]));
            for (int i = 0; i < retained.Length; i++) rows.Add(retained[i] == null ? TypedStateField.Null("retained_" + i.ToString("D3", CultureInfo.InvariantCulture)) : TypedStateField.Text("retained_" + i.ToString("D3", CultureInfo.InvariantCulture), retained[i]));
            return new TypedStateRecord("engine_rebuild_paid_receipt_intent", receipt.Id, rows).CanonicalBytes();
        }

        static TypedStateRecord FuelRecord(FuelState fuel, string carId)
        {
            if (fuel == null) return null;
            return new TypedStateRecord("engine_rebuild_fuel", carId, new[]
            {
                TypedStateField.Int64("fuel_litres_bits", BitConverter.DoubleToInt64Bits(fuel.litres)),
                TypedStateField.Int64("fuel_cumulative_used_bits", BitConverter.DoubleToInt64Bits(fuel.cumulativeUsedLitres)),
                TypedStateField.Int64("fuel_flow_bits", BitConverter.DoubleToInt64Bits(fuel.flowLitresPerSecond))
            });
        }

        static TypedStateRecord CarRecord(EngineRebuildCarState car)
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("car_id", car.CarId), TypedStateField.Text("vehicle_id", car.VehicleId),
                TypedStateField.Text("engine_id", car.EngineId), TypedStateField.Text("garage_job_id", car.GarageJobId ?? ""),
                TypedStateField.Int64("binding_count", car.Bindings.Length)
            };
            int index = 0;
            foreach (var binding in car.Bindings)
            {
                string prefix = "binding_" + (index++).ToString("D3", CultureInfo.InvariantCulture);
                fields.Add(TypedStateField.Text(prefix + "_slot", binding.slot));
                fields.Add(TypedStateField.Text(prefix + "_part_id", binding.partInstanceId));
            }
            fields.Add(car.Tune == null ? TypedStateField.Null("tune") : TypedStateField.Blob("tune", TypedActiveTuneRecord.Capture(car.CarId, car.Tune).CanonicalBytes()));
            fields.Add(car.Fluids == null ? TypedStateField.Null("fluids") : TypedStateField.Blob("fluids", TypedFluidStateRecord.FromFluidState("car", car.CarId, car.Fluids).AsStateRecord().CanonicalBytes()));
            fields.Add(car.Job == null ? TypedStateField.Null("job") : TypedStateField.Blob("job", JobRecord(car.CarId, car.Job).CanonicalBytes()));
            return new TypedStateRecord("engine_rebuild_car_facts", car.CarId, fields);
        }

        static TypedStateRecord EngineRecord(EngineRebuildEngineFacts facts)
        {
            if (facts == null) return null;
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("engine_id", facts.EngineId), TypedStateField.Text("parent_vehicle_id", facts.ParentVehicleId ?? ""),
                TypedStateField.Text("vehicle_definition_id", facts.VehicleDefinitionId ?? ""), TypedStateField.Text("storage_id", facts.StorageId ?? ""),
                TypedStateField.Int64("binding_count", facts.Bindings.Length)
            };
            for (int i = 0; i < facts.Bindings.Length; i++)
            {
                string prefix = "binding_" + i.ToString("D3", CultureInfo.InvariantCulture);
                fields.Add(TypedStateField.Text(prefix + "_slot", facts.Bindings[i].slot));
                fields.Add(TypedStateField.Text(prefix + "_part_id", facts.Bindings[i].partInstanceId));
            }
            fields.Add(facts.Tune == null ? TypedStateField.Null("tune") : TypedStateField.Blob("tune", TypedActiveTuneRecord.Capture(facts.EngineId, facts.Tune).CanonicalBytes()));
            fields.Add(facts.Fluids == null ? TypedStateField.Null("fluids") : TypedStateField.Blob("fluids", TypedFluidStateRecord.FromFluidState("engine", facts.EngineId, facts.Fluids).AsStateRecord().CanonicalBytes()));
            return new TypedStateRecord("engine_rebuild_engine_facts", facts.EngineId, fields);
        }

        internal static TypedStateRecord CartRecord(EngineRebuildCartFacts facts)
        {
            if (facts == null) return null;
            var fields = new List<TypedStateField>
            {
                TypedStateField.Int64("exists", facts.Exists ? 1 : 0), TypedStateField.Int64("active", facts.Active ? 1 : 0),
                TypedStateField.Text("car_id", facts.CarId ?? ""), TypedStateField.Int64("version", facts.Version),
                TypedStateField.Int64("created_run", facts.CreatedRun), TypedStateField.Int64("expires_run", facts.ExpiresRun),
                TypedStateField.Int64("generation", facts.Generation),
                TypedStateField.Int64("hold_count", facts.Holds.Length)
            };
            int lineCount = facts.Lines?.Count ?? 0;
            fields.Add(TypedStateField.Int64("line_count", lineCount));
            for (int i = 0; i < lineCount; i++)
            {
                var line = facts.Lines.GetRow(i); string prefix = "line_" + i.ToString("D3", CultureInfo.InvariantCulture);
                fields.Add(TypedStateField.Int64(prefix + "_null", line.IsNullRow ? 1 : 0));
                fields.Add(line.DefinitionId == null ? TypedStateField.Null(prefix + "_definition") : TypedStateField.Text(prefix + "_definition", line.DefinitionId));
                fields.Add(TypedStateField.Int64(prefix + "_quantity", line.Quantity)); fields.Add(TypedStateField.Int64(prefix + "_install", line.Install ? 1 : 0));
                fields.Add(TypedStateField.Int64(prefix + "_prepared", line.PreparedBlock ? 1 : 0));
                fields.Add(line.PreparationOwner == null ? TypedStateField.Null(prefix + "_preparation_owner") : TypedStateField.Text(prefix + "_preparation_owner", line.PreparationOwner));
                fields.Add(TypedStateField.Int64(prefix + "_action", (int)line.Action));
                fields.Add(line.AssetId == null ? TypedStateField.Null(prefix + "_asset") : TypedStateField.Text(prefix + "_asset", line.AssetId));
                fields.Add(line.Role == null ? TypedStateField.Null(prefix + "_role") : TypedStateField.Text(prefix + "_role", line.Role));
                fields.Add(line.DestinationId == null ? TypedStateField.Null(prefix + "_destination_id") : TypedStateField.Text(prefix + "_destination_id", line.DestinationId));
                fields.Add(TypedStateField.Int64(prefix + "_destination", (int)line.Destination));
                fields.Add(TypedStateField.Int64(prefix + "_positions_null", line.PositionsWasNull ? 1 : 0));
                fields.Add(TypedStateField.Int64(prefix + "_position_count", line.PositionCount));
                for (int j = 0; j < line.PositionCount; j++) fields.Add(TypedStateField.Text(prefix + "_position_" + j.ToString("D3", CultureInfo.InvariantCulture), line.PositionAt(j)));
            }
            for (int i = 0; i < facts.Holds.Length; i++)
            {
                var hold = facts.Holds[i]; string prefix = "hold_" + i.ToString("D3", CultureInfo.InvariantCulture);
                fields.Add(TypedStateField.Int64(prefix + "_position", hold.Position)); fields.Add(TypedStateField.Int64(prefix + "_generation", hold.Generation));
                fields.Add(TypedStateField.Int64(prefix + "_units", hold.Units)); fields.Add(TypedStateField.Text(prefix + "_definition", hold.DefinitionId));
            }
            return new TypedStateRecord("engine_rebuild_cart_facts", "singleton", fields);
        }

        static List<CheckoutRowDelta> BuildRows(EngineRebuildPlan plan)
        {
            var rows = new List<CheckoutRowDelta>();
            var beforeJob = plan.ExpectedJob == null ? null : JobRecord(plan.CarId, plan.ExpectedJob);
            var afterJob = plan.AfterJob == null ? null : JobRecord(plan.CarId, plan.AfterJob);
            rows.Add(new CheckoutRowDelta(beforeJob, afterJob));
            var targets = new Dictionary<(string Table, string Key), TypedStateRecord>();
            if (beforeJob != null) AddTargets(plan.CarId, plan.ExpectedJob, targets);
            if (afterJob != null) AddTargets(plan.CarId, plan.AfterJob, targets);
            foreach (var row in targets.Values)
            {
                TypedStateRecord before = beforeJob == null ? null : row;
                TypedStateRecord after = afterJob == null ? null : row;
                rows.Add(new CheckoutRowDelta(before, after));
            }

            if (plan.FluidsBefore != null || plan.FluidsAfter != null)
                rows.Add(new CheckoutRowDelta(FluidRow(plan.CarId, plan.FluidsBefore), FluidRow(plan.CarId, plan.FluidsAfter)));
            if (!SameTune(plan.TuneBefore, plan.TuneAfter))
                rows.Add(new CheckoutRowDelta(TypedActiveTuneRecord.Capture(plan.CarId, plan.TuneBefore),
                    TypedActiveTuneRecord.Capture(plan.CarId, plan.TuneAfter)));
            else if (plan.TuneBefore != null)
            {
                var tune = TypedActiveTuneRecord.Capture(plan.CarId, plan.TuneBefore);
                rows.Add(new CheckoutRowDelta(tune, tune));
            }

            int newOwnedOrdinal = 0;
            foreach (EngineRebuildPartDelta delta in plan.Parts.OrderBy(value => value.SourceOrder))
            {
                if (delta == null || delta.Before == null && delta.After == null || string.IsNullOrWhiteSpace(delta.PartId))
                    throw new InvalidDataException("Rebuild plan contains an invalid part delta.");
                AddPartRows(rows, delta, delta.Before == null ? newOwnedOrdinal++ : -1);
            }
            return rows;
        }

        static void AddTargets(string carId, EngineRebuildJob job, IDictionary<(string Table, string Key), TypedStateRecord> rows)
        {
            if (job.targets == null) throw new InvalidDataException("Rebuild job target list is missing.");
            for (int i = 0; i < job.targets.Count; i++)
            {
                var row = TypedEngineRebuildRecords.TargetRow(carId, i, job.targets[i]);
                rows[(row.TableName, row.RecordKey)] = row;
            }
        }

        static TypedStateRecord JobRecord(string carId, EngineRebuildJob job)
            => TypedEngineRebuildRecords.JobRow(carId, job);

        static TypedStateRecord FluidRow(string carId, FluidState value)
            => value == null ? null : TypedFluidStateRecord.FromFluidState("car", carId, value).AsStateRecord();

        static void AddPartRows(List<CheckoutRowDelta> rows, EngineRebuildPartDelta delta, int newOwnedOrdinal)
        {
            PartInstance before = delta.Before, after = delta.After;
            TypedStateRecord beforeHardware = before == null ? null : TypedPartRecord.CaptureHardware(before, delta.SourceOrder);
            TypedStateRecord afterHardware = after == null ? null : TypedPartRecord.CaptureHardware(after,
                before == null ? newOwnedOrdinal : delta.SourceOrder);
            rows.Add(new CheckoutRowDelta(beforeHardware, afterHardware));
            rows.Add(new CheckoutRowDelta(before == null ? null : Component(before), after == null ? null : Component(after)));
            rows.Add(new CheckoutRowDelta(before == null ? null : TypedPartRecord.CaptureCondition(before.instanceId, before.condition),
                after == null ? null : TypedPartRecord.CaptureCondition(after.instanceId, after.condition)));

            var oldMembers = before == null ? Array.Empty<TypedStateRecord>() : TypedPartRecord.CaptureMembers(before);
            var newMembers = after == null ? Array.Empty<TypedStateRecord>() : TypedPartRecord.CaptureMembers(after);
            var oldById = oldMembers.ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
            var newById = newMembers.ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
            foreach (string id in oldById.Keys.Union(newById.Keys, StringComparer.Ordinal))
            {
                oldById.TryGetValue(id, out var oldRow); newById.TryGetValue(id, out var newRow);
                rows.Add(new CheckoutRowDelta(oldRow, newRow));
            }
        }

        static TypedStateRecord Component(PartInstance part)
            => new TypedStateRecord("components", part.instanceId, new[]
            {
                TypedStateField.Text("id", part.instanceId), TypedStateField.Text("definition_id", part.definitionId),
                string.IsNullOrEmpty(part.ownerId) ? TypedStateField.Null("owner_id") : TypedStateField.Text("owner_id", part.ownerId),
                TypedStateField.Int64("location", (int)part.location)
            });

        static bool SameTune(Tune left, Tune right)
        {
            if (left == null || right == null) return left == right;
            return TypedActiveTuneRecord.Capture("rebuild-owner", left).HashHex() == TypedActiveTuneRecord.Capture("rebuild-owner", right).HashHex();
        }
    }

    internal sealed class TypedEngineRebuildSupplyRequirement
    {
        internal readonly int Order, Units, BasePrice, Quantity, Cost, Fee, LocalUnits, ExpressUnits;
        internal readonly string DefinitionId;
        internal readonly TypedEngineRebuildStockFact Stock;
        internal TypedEngineRebuildSupplyRequirement(EngineRebuildSupplyRequirement source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            Order = source.Order; Units = source.Units; BasePrice = source.BasePrice; Quantity = source.Quantity;
            Cost = source.Cost; Fee = source.Fee; LocalUnits = source.LocalUnits; ExpressUnits = source.ExpressUnits;
            DefinitionId = source.DefinitionId;
            Stock = new TypedEngineRebuildStockFact(source.Stock);
        }
    }

    internal sealed class TypedEngineRebuildStockFact
    {
        internal readonly string DefinitionId;
        internal readonly int Generation, Position;
        internal readonly int Units, InitialUnits, DeliveryPercent;
        internal readonly bool Discovered;
        internal readonly string[] Aliases;
        internal readonly string[] SourceCandidateDefinitionIds;
        internal TypedEngineRebuildStockFact(EngineRebuildStockFact source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            DefinitionId = source.RequestedDefinitionId; Generation = source.MarketGeneration; Position = source.Position;
            Units = source.Units; InitialUnits = source.InitialUnits; DeliveryPercent = source.DeliveryPercent;
            Discovered = source.Discovered; Aliases = source.Definitions;
            SourceCandidateDefinitionIds = source.SourceCandidateDefinitionIds;
        }
    }

    internal sealed class TypedEngineRebuildSupplyDelta
    {
        readonly int[] positions;
        internal readonly int IdentityGroup, Before, After;
        internal readonly bool IsHold;
        internal int[] Positions => (int[])positions.Clone();
        internal TypedEngineRebuildSupplyDelta(CartApplySupplyDelta source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            IdentityGroup = source.IdentityGroup; Before = source.Before; After = source.After; IsHold = source.IsHold;
            positions = source.Positions;
        }
        internal TypedEngineRebuildSupplyDelta(int identityGroup, int before, int after, bool isHold, int[] sourcePositions)
        {
            IdentityGroup = identityGroup; Before = before; After = after; IsHold = isHold;
            positions = (int[])(sourcePositions ?? Array.Empty<int>()).Clone();
        }
    }
}
