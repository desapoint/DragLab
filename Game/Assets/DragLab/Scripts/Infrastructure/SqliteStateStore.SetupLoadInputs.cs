using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        static void VerifySetupLoadInputs(SqliteNative db, TypedSetupLoadInputs inputs, int schema, IReadOnlyList<CheckoutRowDelta> deltas = null)
        {
            VerifyCheckoutRow(db, inputs.Economy, ReadCheckoutEconomy(db), true);
            if (schema == SelectedSchema8Version) VerifySetupLoadSchema8Car(db, inputs);
            else VerifySetupLoadPredecessorCar(db, inputs);
            VerifySetupLoadMount(db, inputs, schema);
            VerifySetupRow(db, inputs.Tune);
            VerifySetupRow(db, inputs.Fluids);
            if (inputs.EnginePlacement != null)
            {
                VerifySetupGroup(db, Array.Empty<TypedStateRecord>(), Schema4CheckoutTables.ReadScopedGroup(db,
                    TypedOwnerPlacementRecords.BindingTable, ("owner_id", inputs.EngineId)), "mounted engine bindings");
                VerifySetupGroup(db, Array.Empty<TypedStateRecord>(), Schema4CheckoutTables.ReadScopedGroup(db,
                    "installed_slots", ("owner_id", inputs.EngineId)), "mounted engine slot projection");
            }

            var rebuilds = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", inputs.CarId));
            var rebuildTargets = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.TargetTable, ("car_id", inputs.CarId));
            if (rebuilds.Length != 0 || rebuildTargets.Length != 0)
                throw new InvalidDataException("Collect the engine rebuild before applying this setup.");

            VerifySetupGroup(db, inputs.Bindings, Schema4CheckoutTables.ReadScopedGroup(db,
                TypedOwnerPlacementRecords.BindingTable, ("owner_id", inputs.CarId)), "fitted bindings");
            VerifySetupGroup(db, inputs.Bindings.Select(InstalledSlotFromBinding), Schema4CheckoutTables.ReadScopedGroup(db,
                "installed_slots", ("owner_id", inputs.CarId)), "fitted slot projection");
            var blueprint = Schema4CheckoutTables.ReadScopedGroup(db, TypedSavedSetupRecords.BlueprintTable, ("setup_id", inputs.SetupId))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, TypedSavedSetupRecords.PartTable, ("setup_id", inputs.SetupId)))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, TypedSavedSetupRecords.FitmentTable, ("setup_id", inputs.SetupId)));
            VerifySetupGroup(db, inputs.Blueprint, blueprint, "saved blueprint");

            VerifySetupCandidateIds(db, inputs.PartDefinitions, inputs.InventoryParts, loose: false);
            VerifySetupCandidateIds(db, inputs.UnitDefinitions, inputs.InventoryUnits, loose: true);
            foreach (var asset in inputs.Parts) VerifySetupAsset(db, asset, loose: false);
            foreach (var asset in inputs.LooseUnits) VerifySetupAsset(db, asset, loose: true);

            VerifySetupRow(db, inputs.Epoch);
            var holds = ReadCartHoldRows(db);
            VerifySetupGroup(db, inputs.Hold, holds, "reserved stock");
            bool active = VerifyCheckoutHoldState(db, holds, out var hold);
            long generation = inputs.Epoch.ReadInt64("market_generation");
            var debits = new Dictionary<int, int>();
            foreach (var requirement in inputs.Supply)
            {
                int position = ResolveRebuildShelfPosition(db, generation, requirement.DefinitionId, requirement.CandidateAliases);
                if (position != requirement.Position)
                    throw new InvalidDataException("The available setup stock product changed.");
                if (requirement.Source != null)
                {
                    VerifySetupRow(db, requirement.Source);
                    VerifySetupGroup(db, requirement.Aliases, Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.AliasTable,
                        ("market_generation", generation), ("stock_order", (long)position)), "shelf aliases");
                }
                int reserved = active ? hold.supply.Where(item => item.generation == generation &&
                    (item.definitionId == requirement.DefinitionId || requirement.SourceAliases.Contains(item.definitionId, StringComparer.Ordinal)))
                    .Sum(item => item.units) : 0;
                debits.TryGetValue(position, out int priorDebit);
                int sourceUnits = checked((int)(requirement.Source?.ReadInt64("units") ?? 0));
                int delivery = checked((int)(requirement.Source?.ReadInt64("delivery_percent") ?? 10));
                var price = PartsMarket.Calculate(Math.Max(0, sourceUnits - reserved - priorDebit), delivery,
                    requirement.Units, requirement.BasePrice, 1);
                var quote = requirement.Quote;
                if (price.cost != quote.Cost || price.fee != quote.Fee || price.localUnits != quote.LocalUnits ||
                    price.expressUnits != quote.ExpressUnits)
                    throw new InvalidDataException("The stocked and express setup allocations changed.");
                if (price.localUnits > 0) debits[position] = checked(priorDebit + price.localUnits);
            }
            if (deltas != null) VerifySetupSupplyWrites(inputs, deltas, debits);
        }

        static void VerifySetupSupplyWrites(TypedSetupLoadInputs inputs, IReadOnlyList<CheckoutRowDelta> deltas,
            IReadOnlyDictionary<int, int> debits)
        {
            var stock = deltas.Where(row => row.Key.TableName == TypedMarketRecords.StockTable)
                .ToDictionary(row => checked((int)row.Key.ReadInt64("stock_order")));
            if (stock.Count != debits.Count) throw new InvalidDataException("Setup shelf writes differ from the accepted local allocations.");
            foreach (var debit in debits)
            {
                var before = inputs.Supply.First(value => value.Position == debit.Key).Source;
                var expected = new TypedStateRecord(before.TableName, before.RecordKey, before.Fields().Select(field =>
                    field.Name == "units" ? TypedStateField.Int64("units", before.ReadInt64("units") - debit.Value) : field));
                if (!stock.TryGetValue(debit.Key, out var delta) ||
                    !CheckoutRowsEqual(before, delta.Before) || !CheckoutRowsEqual(expected, delta.After))
                    throw new InvalidDataException("A setup shelf debit differs from the accepted local allocations.");
            }
        }

        static void VerifySetupLoadMount(SqliteNative db, TypedSetupLoadInputs inputs, int schema)
        {
            VerifySetupRow(db, inputs.CarLink);
            if (inputs.EnginePlacement == null) return;

            VerifySetupRow(db, inputs.EnginePlacement);
            if (inputs.EnginePlacement.ReadText("parent_vehicle_id") != inputs.CarId)
                throw new InvalidDataException("The setup's mounted engine is no longer attached to this car.");
            if (schema == SelectedSchema8Version)
                VerifyScopedMountedEngineModel(db, inputs.EngineId, inputs.VehicleId);
            else
            {
                var engine = Schema4CheckoutTables.ReadScopedTextKey(db, "owners", inputs.EngineId);
                if (engine == null || engine.ReadText("kind") != "engine")
                    throw new InvalidDataException("The setup's mounted engine owner changed.");
            }
        }

        static void VerifySetupLoadSchema8Car(SqliteNative db, TypedSetupLoadInputs inputs)
        {
            if (!string.Equals(ReadScopedGarageSelection(db), inputs.CarId, StringComparison.Ordinal))
                throw new InvalidDataException("The selected car changed after the setup review.");
            var core = ReadScopedGarageCore(db, TypedGarageRecords.CarTable, inputs.CarId, "car");
            if (core.ReadText("definition_id") != inputs.VehicleId || core.ReadText("chassis_id") != inputs.ChassisId ||
                core.ReadText("car_id") != inputs.InstalledId || core.ReadInt64("installed_version") != MechanicsSchema.Version ||
                !string.IsNullOrEmpty(core.Fields().Single(field => field.Name == "garage_job_id").TextValue) ||
                core.ReadInt64("fuel_initialized") != (inputs.FuelInitialized ? 1 : 0) ||
                core.ReadInt64("fuel_litres_bits") != BitConverter.DoubleToInt64Bits(inputs.FuelLitres) ||
                core.ReadInt64("fuel_cumulative_used_bits") != BitConverter.DoubleToInt64Bits(inputs.FuelUsedLitres) ||
                core.ReadInt64("fuel_flow_bits") != BitConverter.DoubleToInt64Bits(inputs.FuelFlowLitresPerSecond))
                throw new InvalidDataException("The setup car's fuel, identity or business availability changed.");

            var reputation = db.Query("SELECT s.record_key,s.ordinal,s.payload,i.row_hash_hex " +
                "FROM state_records s LEFT JOIN record_integrity i ON i.family='legacy' AND i.record_key=s.collection||char(10)||s.record_key " +
                "WHERE s.collection='$' AND s.record_key='reputation' LIMIT 2");
            if (reputation.Count != 1) throw new InvalidDataException("The saved reputation is missing.");
            VerifySetupColdRow("$", reputation[0]);
            if (reputation[0][2] != inputs.Reputation.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Reputation changed after the setup review.");
        }

        static void VerifySetupLoadPredecessorCar(SqliteNative db, TypedSetupLoadInputs inputs)
        {
            var selection = db.Query("SELECT s.record_key,s.ordinal,s.payload,i.row_hash_hex,json_extract(s.payload,'$') " +
                "FROM state_records s LEFT JOIN record_integrity i ON i.family='legacy' AND i.record_key=s.collection||char(10)||s.record_key " +
                "WHERE s.collection='$' AND s.record_key IN ('selectedOwnedVehicleId','selectedVehicleId','reputation')");
            if (selection.Count != 3) throw new InvalidDataException("The durable setup selection is missing.");
            foreach (var row in selection)
            {
                VerifySetupColdRow("$", row);
                string expected = row[0] == "selectedOwnedVehicleId" ? inputs.CarId : row[0] == "selectedVehicleId" ? inputs.VehicleId :
                    inputs.Reputation.ToString(CultureInfo.InvariantCulture);
                if (row[4] != expected) throw new InvalidDataException("The selected car or reputation changed after the setup review.");
            }

            var car = Schema4CheckoutTables.ReadScopedTextKey(db, "owners", inputs.CarId);
            if (car == null || car.ReadText("kind") != "car" || car.ReadText("definition_id") != inputs.VehicleId)
                throw new InvalidDataException("The setup build owner changed.");
            var cold = db.Query("SELECT s.record_key,s.ordinal,s.payload,i.row_hash_hex,json_extract(s.payload,'$.instanceId')," +
                "json_extract(s.payload,'$.vehicleId'),json_extract(s.payload,'$.chassisId')," +
                "json_extract(s.payload,'$.installed.instanceId'),json_extract(s.payload,'$.garageJobId')," +
                "json_extract(s.payload,'$.fuelInitialized')," +
                "json_extract(s.payload,'$.fuel.litres')=CAST(? AS REAL)," +
                "json_extract(s.payload,'$.fuel.cumulativeUsedLitres')=CAST(? AS REAL)," +
                "json_extract(s.payload,'$.fuel.flowLitresPerSecond')=CAST(? AS REAL) " +
                "FROM state_records s LEFT JOIN record_integrity i ON i.family='legacy' AND i.record_key=s.collection||char(10)||s.record_key " +
                "WHERE s.collection='$/cars' AND s.record_key=? LIMIT 2",
                inputs.FuelLitres.ToString("R", CultureInfo.InvariantCulture), inputs.FuelUsedLitres.ToString("R", CultureInfo.InvariantCulture),
                inputs.FuelFlowLitresPerSecond.ToString("R", CultureInfo.InvariantCulture), "id:" + inputs.CarId);
            if (cold.Count != 1) throw new InvalidDataException("The setup car's saved identity is missing.");
            var owner = cold[0];
            VerifySetupColdRow("$/cars", owner);
            if (owner[4] != inputs.CarId || owner[5] != inputs.VehicleId || owner[6] != inputs.ChassisId ||
                owner[7] != inputs.InstalledId || !string.IsNullOrEmpty(owner[8]) || owner[9] != (inputs.FuelInitialized ? "1" : "0") ||
                owner[10] != "1" || owner[11] != "1" || owner[12] != "1")
                throw new InvalidDataException("The setup car's fuel, identity or business availability changed.");
        }

        static void VerifySetupColdRow(string collection, string[] fields)
        {
            var row = new StateRows.Row { path = collection, key = fields[0],
                order = int.Parse(fields[1], CultureInfo.InvariantCulture), json = fields[2] };
            if (Hex(LegacyHash(row)) != fields[3]) throw new InvalidDataException("The setup owner record failed authentication.");
        }

        static void VerifySetupCandidateIds(SqliteNative db, string[] definitions, string[] expected, bool loose)
        {
            if (definitions.Length == 0) return;
            string id = loose ? "member_id" : "part_id";
            string table = loose ? TypedPartInventoryRecords.LooseTable : TypedPartRecord.HardwareTable;
            string placement = loose ? "" : " AND location=" + ((int)PartLocation.Inventory).ToString(CultureInfo.InvariantCulture);
            string placeholders = string.Join(",", definitions.Select(_ => "?"));
            var actual = db.Query("SELECT " + id + " FROM " + table + " WHERE owned_order IS NOT NULL" + placement +
                " AND definition_id IN (" + placeholders + ")", definitions.Cast<object>().ToArray()).Select(row => row[0]);
            if (!expected.ToHashSet(StringComparer.Ordinal).SetEquals(actual))
                throw new InvalidDataException("The available owned setup replacement candidates changed.");
        }

        static void VerifySetupAsset(SqliteNative db, TypedSetupAsset asset, bool loose)
        {
            var actual = Schema4CheckoutTables.ReadScopedTextKey(db, asset.Header.TableName, asset.Id);
            var order = actual?.Fields().Single(field => field.Name == "owned_order");
            if (order?.Kind != TypedStateValueKind.Int64)
                throw new InvalidDataException("A reviewed setup part is no longer owned.");
            var header = new TypedStateRecord(asset.Header.TableName, asset.Id,
                asset.Header.Fields().Select(field => field.Name == order.Name ? order : field));
            VerifyCheckoutRow(db, header, actual, true);
            if (loose) VerifySetupRow(db, asset.Members.Single());
            else
            {
                VerifySetupRow(db, asset.Condition);
                VerifySetupGroup(db, asset.Members, Schema4CheckoutTables.ReadScopedGroup(db, TypedPartMemberRecord.Table,
                    ("part_id", asset.Id)), "pack members");
            }
        }

        static void VerifySetupRow(SqliteNative db, TypedStateRecord row)
            => VerifyCheckoutRow(db, row, Schema4CheckoutTables.ReadScopedRow(db, row), true);

        static void VerifySetupGroup(SqliteNative db, IEnumerable<TypedStateRecord> expected,
            IEnumerable<TypedStateRecord> actual, string name)
        {
            var pending = expected.ToDictionary(row => (row.TableName, row.RecordKey));
            foreach (var row in actual)
            {
                var key = (row.TableName, row.RecordKey);
                if (!pending.TryGetValue(key, out var prior)) throw new InvalidDataException("Unexpected setup " + name + ".");
                VerifyCheckoutRow(db, prior, row, Schema4CheckoutTables.TracksIntegrity(row.TableName));
                pending.Remove(key);
            }
            if (pending.Count != 0) throw new InvalidDataException("Missing setup " + name + ".");
        }
    }
}
