using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        // The command verifies its exact fitted build without reconstructing a profile.
        static void VerifyTuneApplyBuild(SqliteNative db, TypedTuneApplyCommand command, int schema)
        {
            if (db == null || command == null || command.Plan == null || string.IsNullOrEmpty(command.CarId))
                throw new InvalidDataException("Tune apply input proof is incomplete.");

            PreparedTuneApply plan = command.Plan;
            if (!string.Equals(plan.VehicleInstanceId, command.CarId, StringComparison.Ordinal) ||
                string.IsNullOrEmpty(plan.VehicleId) || string.IsNullOrEmpty(plan.ChassisId) ||
                string.IsNullOrEmpty(plan.InstalledId))
                throw new InvalidDataException("Tune apply car identity differs from its prepared proof.");

            if (schema == SelectedSchema8Version) VerifyTuneApplyGarageCore(db, command);
            else VerifyTuneApplyPredecessorGarage(db, command);

            string engineId = plan.MountedEngineId;
            VerifyTuneApplyMount(db, command.CarId, engineId, schema);

            var rebuilds = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", command.CarId));
            var rebuildTargets = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.TargetTable, ("car_id", command.CarId));
            foreach (var row in rebuilds.Concat(rebuildTargets)) VerifyCheckoutRow(db, row, row, true);
            if (rebuilds.Length != 0 || rebuildTargets.Length != 0)
                throw new InvalidDataException("Tune apply is unavailable while a typed engine rebuild is active.");

            var expectedBindings = new List<TypedStateRecord>(plan.BindingCount);
            for (int i = 0; i < plan.BindingCount; i++)
            {
                var proof = plan.BindingAt(i);
                if (!proof.HasPart || proof.PartId != proof.BindingPartId || proof.PartSlot != proof.Slot ||
                    (proof.Location == PartLocation.Vehicle ? proof.OwnerId != command.CarId :
                     proof.Location != PartLocation.Assembly || string.IsNullOrEmpty(engineId) || proof.OwnerId != engineId))
                    throw new InvalidDataException("Tune apply installed binding proof is incomplete.");

                // Fitted assembly parts keep an engine hardware owner, but their
                // mounted binding is stored on the car in the exact flattened order.
                expectedBindings.Add(TypedOwnerPlacementRecords.CaptureBinding(command.CarId,
                    new SlotBinding { slot = proof.Slot, partInstanceId = proof.BindingPartId }, i));
                var hardware = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartRecord.HardwareTable, proof.BindingPartId);
                if (hardware == null || hardware.ReadText("definition_id") != proof.DefinitionId ||
                    hardware.ReadText("owner_id") != proof.OwnerId || hardware.ReadText("slot") != proof.PartSlot ||
                    hardware.ReadInt64("location") != (long)proof.Location)
                    throw new InvalidDataException("Tune apply installed part definition or placement changed.");
                VerifyCheckoutRow(db, hardware, hardware, true);
            }

            var activeBindings = Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", command.CarId));
            var installed = Schema4CheckoutTables.ReadScopedGroup(db, "installed_slots", ("owner_id", command.CarId));
            foreach (var row in activeBindings) VerifyCheckoutRow(db, row, row, true);
            if (!SameBindingSet(activeBindings, expectedBindings) ||
                !SameInstalledProjection(installed, expectedBindings.Select(InstalledSlotFromBinding).ToArray()))
                throw new InvalidDataException("Tune apply durable installed positions differ from the accepted bindings.");
            if (!string.IsNullOrEmpty(engineId) &&
                (Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", engineId)).Length != 0 ||
                 Schema4CheckoutTables.ReadScopedGroup(db, "installed_slots", ("owner_id", engineId)).Length != 0))
                throw new InvalidDataException("The mounted engine has unexpected separate bindings.");

            var hold = ReadCartHoldRows(db);
            VerifyCheckoutHoldState(db, hold);
            if (!SameTuneApplyRows(hold, command.CartBefore))
                throw new InvalidDataException("The saved cart reservation changed after the tune was accepted.");
        }

        static void VerifyTuneApplyMount(SqliteNative db, string carId, string engineId, int schema)
        {
            var carLink = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.CarLinkTable, carId);
            if (carLink == null) throw new InvalidDataException("Tune apply car-to-engine link is missing.");
            VerifyCheckoutRow(db, carLink, carLink, true);
            string linkedEngine = carLink.Fields().Single(field => field.Name == "engine_assembly_id").Kind == TypedStateValueKind.Null
                ? null : carLink.ReadText("engine_assembly_id");
            if (!string.Equals(linkedEngine, engineId, StringComparison.Ordinal))
                throw new InvalidDataException("Tune apply mounted engine differs from the authenticated car link.");
            if (!string.IsNullOrEmpty(engineId))
            {
                var placement = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.EnginePlacementTable, engineId);
                if (placement == null) throw new InvalidDataException("Tune apply mounted engine placement is missing.");
                if (schema != SelectedSchema8Version)
                {
                    var owner = Schema4CheckoutTables.ReadScopedTextKey(db, "owners", engineId);
                    if (owner == null || owner.ReadText("kind") != "engine")
                        throw new InvalidDataException("Tune apply mounted engine is missing or has the wrong owner kind.");
                }
                VerifyCheckoutRow(db, placement, placement, true);
                var parentField = placement.Fields().Single(field => field.Name == "parent_vehicle_id");
                var storageField = placement.Fields().Single(field => field.Name == "storage_id");
                string parent = parentField.Kind == TypedStateValueKind.Null ? null : parentField.TextValue;
                string storage = storageField.Kind == TypedStateValueKind.Null ? null : storageField.TextValue;
                if (parent != carId || !string.IsNullOrEmpty(storage))
                    throw new InvalidDataException("Tune apply mounted engine placement is not reciprocal.");
            }
        }

        static void VerifyTuneApplyGarageCore(SqliteNative db, TypedTuneApplyCommand command)
        {
            var plan = command.Plan;
            if (ReadScopedGarageSelection(db) != command.CarId)
                throw new InvalidDataException("The durable selected car differs from the accepted tune.");
            var core = ReadScopedGarageCore(db, TypedGarageRecords.CarTable, command.CarId, "car");
            string garageJobId = core.Fields().Single(field => field.Name == "garage_job_id").TextValue;
            // Schema 8 stores one owner identity for the car and its installed shell.
            if (core.ReadText("definition_id") != plan.VehicleId || core.ReadText("chassis_id") != plan.ChassisId ||
                core.ReadText("car_id") != plan.InstalledId || core.ReadInt64("installed_version") != MechanicsSchema.Version ||
                !string.IsNullOrEmpty(garageJobId) || !string.IsNullOrEmpty(plan.GarageJobId))
                throw new InvalidDataException("Tune apply typed car identity or business availability changed.");
            if (!string.IsNullOrEmpty(plan.MountedEngineId))
                ReadScopedGarageCore(db, TypedGarageRecords.EngineTable, plan.MountedEngineId, "engine");
        }

        static void VerifyTuneApplyPredecessorGarage(SqliteNative db, TypedTuneApplyCommand command)
        {
            VerifyTuneApplyPredecessorSelection(db, command);
            var plan = command.Plan;
            string coldKey = "id:" + command.CarId;
            var cold = db.Query(
                "SELECT o.id,o.kind,o.definition_id,s.record_key,s.ordinal,s.payload,i.row_hash_hex " +
                "FROM owners o LEFT JOIN state_records s ON s.collection='$/cars' AND s.record_key=? " +
                "LEFT JOIN record_integrity i ON i.family='legacy' AND i.record_key=s.collection||char(10)||s.record_key " +
                "WHERE o.id=? LIMIT 2", coldKey, command.CarId);
            if (cold.Count != 1 || cold[0][0] != command.CarId || cold[0][1] != "car" ||
                cold[0][2] != plan.VehicleId || cold[0][3] != coldKey ||
                string.IsNullOrEmpty(cold[0][4]) || string.IsNullOrEmpty(cold[0][5]) || string.IsNullOrEmpty(cold[0][6]))
                throw new InvalidDataException("Tune apply car owner or residual payload is missing or ambiguous.");

            var legacy = new StateRows.Row
            {
                path = "$/cars", key = cold[0][3],
                order = int.Parse(cold[0][4], CultureInfo.InvariantCulture), json = cold[0][5]
            };
            if (!string.Equals(Hex(LegacyHash(legacy)), cold[0][6], StringComparison.Ordinal))
                throw new InvalidDataException("Tune apply residual car payload failed its authenticated row hash.");
            var identity = db.Query(
                "SELECT json_extract(?, '$.instanceId'),json_extract(?, '$.vehicleId')," +
                "json_extract(?, '$.chassisId'),json_extract(?, '$.installed.instanceId')," +
                "json_extract(?, '$.garageJobId')",
                legacy.json, legacy.json, legacy.json, legacy.json, legacy.json);
            if (identity.Count != 1 || identity[0][0] != command.CarId || identity[0][1] != plan.VehicleId ||
                identity[0][2] != plan.ChassisId || identity[0][3] != plan.InstalledId ||
                !string.IsNullOrEmpty(identity[0][4]) || !string.IsNullOrEmpty(plan.GarageJobId))
                throw new InvalidDataException("Tune apply cold car identity or business availability changed.");
        }

        static void VerifyTuneApplyPredecessorSelection(SqliteNative db, TypedTuneApplyCommand command)
        {
            var rows = db.Query(
                "SELECT s.record_key,s.ordinal,s.payload,i.row_hash_hex," +
                "CASE WHEN json_type(s.payload,'$')='text' THEN json_extract(s.payload,'$') END " +
                "FROM state_records s LEFT JOIN record_integrity i ON i.family='legacy' AND i.record_key=s.collection||char(10)||s.record_key " +
                "WHERE s.collection='$' AND s.record_key IN ('selectedOwnedVehicleId','selectedVehicleId') ORDER BY s.record_key");
            if (rows.Count != 2) throw new InvalidDataException("The selected car is missing from the saved owner.");
            foreach (var row in rows)
            {
                var legacy = new StateRows.Row { path = "$", key = row[0], order = int.Parse(row[1], CultureInfo.InvariantCulture), json = row[2] };
                string expected = legacy.key == "selectedOwnedVehicleId" ? command.CarId : command.Plan.VehicleId;
                if (Hex(LegacyHash(legacy)) != row[3] || !string.Equals(expected, row[4], StringComparison.Ordinal))
                    throw new InvalidDataException("The durable selected car differs from the accepted tune.");
            }
        }

        static bool SameTuneApplyRows(IReadOnlyList<TypedStateRecord> actual, IReadOnlyList<TypedStateRecord> expected)
        {
            if (actual == null || expected == null || actual.Count != expected.Count) return false;
            var map = expected.ToDictionary(row => (row.TableName, row.RecordKey));
            return actual.All(row => map.TryGetValue((row.TableName, row.RecordKey), out var prior) && CheckoutRowsEqual(prior, row));
        }
    }
}
