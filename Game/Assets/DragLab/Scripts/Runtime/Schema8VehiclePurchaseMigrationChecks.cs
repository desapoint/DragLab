#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Disposable authenticated schema-7 to schema-8 migration gate for S10c.</summary>
    public static class Schema8VehiclePurchaseMigrationChecks
    {
        const string Stage = "vehicle-purchase-stage";
        const int Seed = 20261214;
        const long Now = 638000000000000000L;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone(string output, StringBuilder report)
        {
            if (string.IsNullOrWhiteSpace(output) || report == null) throw new ArgumentException("A unique output and report are required.");
            Directory.CreateDirectory(output);
            int assertions = 0;
            void Check(bool pass, string label)
            {
                report.AppendLine((pass ? "PASS " : "FAIL ") + label);
                assertions++;
                if (!pass) throw new InvalidDataException("Schema-8 vehicle purchase migration: " + label);
            }
            report.AppendLine("S10C_SCHEMA8_VEHICLE_PURCHASE_MIGRATION_V1");
            report.AppendLine("Unity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version);
            try
            {
                var catalog = MechanicsTransactions.Catalog();
                if (catalog == null || catalog.parts == null || catalog.parts.Count == 0)
                    throw new InvalidOperationException("Authored mechanics catalogue is unavailable.");
                SqliteStateStore.PrepareSelectedSchema8();

                string predecessor = Path.Combine(output, "schema7-populated-predecessor.sqlite3");
                var fixture = BuildFixture(catalog);
                WriteSchema7(predecessor, fixture);
                string originalHash = HashFile(predecessor);
                var before = SqliteStateStore.ReadSelectedSchema7(predecessor, catalog);
                if (before.LoadedProfile == null) throw new InvalidDataException("Schema-7 predecessor did not contain a profile.");
                Check(before.LoadedProfile.SelectedCar != null && before.LoadedProfile.cars.Count > 0,
                    "Fixture is a populated, authenticated schema-7 predecessor with an effective selected car");
                Check(before.LoadedProfile.SelectedCar.presets != null && before.LoadedProfile.SelectedCar.presets.Count == 3
                    && before.LoadedProfile.SelectedCar.presets[2] != null
                    && Math.Abs(before.LoadedProfile.SelectedCar.presets[2].driverMassKg - 93.5f) < .001f,
                    "Effective persisted preset list keeps all three positions and the distinct third-slot tune");

                var sourceRows = TypedVehiclePurchaseProjection.Capture(before.LoadedProfile);
                Check(sourceRows.Any(row => row.TableName == TypedVehicleMarketRecords.EngineOfferTable) &&
                    before.LoadedProfile.inventory.market.engines.All(offer => offer.parts.Count > 0),
                    "Authenticated predecessor carries a prepared engine and its seller hardware");
                string candidate = Path.Combine(output, "schema8-candidate.sqlite3");
                File.Copy(predecessor + ".bak", candidate);
                SqliteStateStore.MigrateSchema7Copy(candidate, catalog, Stage);
                var after = SqliteStateStore.ReadSelectedSchema8(candidate, catalog);
                Check(after.Commit == before.Commit && after.Generation == before.Generation
                    && after.LoadedProfile.revision == before.LoadedProfile.revision
                    && after.LoadedProfile.storageCommit == before.LoadedProfile.storageCommit,
                    "Migration preserves commit, reset generation, ledger revision, and storage commit");
                Check(SameHashes(sourceRows, TypedVehiclePurchaseProjection.Capture(after.LoadedProfile)),
                    "Populated schema-8 read preserves every typed vehicle, engine, dealer, and prepared-engine value");
                string residualDifference = LogicalRowsDifference(
                    Schema4ColdProjection.StripSchema8PurchaseState(StateRows.Capture(before.LoadedProfile)),
                    Schema4ColdProjection.StripSchema8PurchaseState(StateRows.Capture(after.LoadedProfile)));
                Check(residualDifference == null, "Complete residual logical profile is byte-identical after schema-8 capture projection"
                    + (residualDifference == null ? string.Empty : "; " + residualDifference));
                CheckDetailsShapeValidation(before.LoadedProfile, Check);
                Check(DetailsEqual(before.LoadedProfile.SelectedCar, after.LoadedProfile.SelectedCar),
                    "Optional car details retain last-pass data and sparse preset positions exactly");
                string heldAsset = before.LoadedProfile.inventory.cart?.lines?.Single().assetId;
                Check(after.LoadedProfile.SelectedCar.customName == before.LoadedProfile.SelectedCar.customName
                    && after.LoadedProfile.SelectedCar.usedHistory.SequenceEqual(before.LoadedProfile.SelectedCar.usedHistory)
                    && after.LoadedProfile.selectedOwnedVehicleId == before.LoadedProfile.selectedOwnedVehicleId
                    && !string.IsNullOrEmpty(heldAsset) && CartReservations.Active(after.LoadedProfile)
                    && CartReservations.HoldsUsed(after.LoadedProfile, heldAsset),
                    "Owner identity, Unicode history, selection, and exact existing active market hold remain effective");

                using (var oldDb = new SqliteNative(predecessor, true))
                using (var newDb = new SqliteNative(candidate, true))
                {
                    Check(oldDb.Scalar("PRAGMA user_version") == "7" && newDb.Scalar("PRAGMA user_version") == "8",
                        "Only the disposable candidate advances from schema 7 to schema 8");
                    Check(newDb.Query("PRAGMA foreign_key_check").Count == 0 && newDb.Scalar("PRAGMA integrity_check") == "ok",
                        "Migrated database passes SQLite integrity and foreign-key checks");
                    var expectedCold = Schema4ColdProjection.StripSchema8PurchaseState(oldDb.Query(ColdRowsSql()).Select(row =>
                        new StateRows.Row { path = row[0], key = row[1], order = int.Parse(row[2], CultureInfo.InvariantCulture), json = row[3] }))
                        .Select(row => new[] { row.path, row.key, row.order.ToString(CultureInfo.InvariantCulture), row.json })
                        .OrderBy(row => row[0], StringComparer.Ordinal).ThenBy(row => row[1], StringComparer.Ordinal)
                        .ThenBy(row => int.Parse(row[2], CultureInfo.InvariantCulture)).ToArray();
                    Check(SameRows(expectedCold, newDb.Query(ColdRowsSql())),
                        "Migrated SQL cold rows match the official stripping projection including the canonical details extension");
                    Check(oldDb.Scalar("SELECT COUNT(*) FROM profile_economy") != "0"
                        && SameRows(oldDb.Query("SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id"),
                            newDb.Query("SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id"))
                        && SameRows(oldDb.Query("SELECT * FROM economy_receipts ORDER BY receipt_order,id"),
                            newDb.Query("SELECT * FROM economy_receipts ORDER BY receipt_order,id"))
                        && SameRows(oldDb.Query("SELECT run_id,payload FROM pending_checkpoints ORDER BY run_id"),
                            newDb.Query("SELECT run_id,payload FROM pending_checkpoints ORDER BY run_id")),
                        "Existing typed economy state, operation/economy receipts, and checkpoint payloads are preserved");
                    var generatedFamilies = new HashSet<string>(sourceRows.Select(row => row.TableName), StringComparer.Ordinal);
                    var oldIntegrity = oldDb.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family <> 'legacy' ORDER BY family,record_key")
                        .Where(row => !generatedFamilies.Contains(row[0])).ToArray();
                    var newIntegrity = newDb.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family <> 'legacy' ORDER BY family,record_key")
                        .Where(row => !generatedFamilies.Contains(row[0])).ToArray();
                    Check(SameRows(oldIntegrity, newIntegrity), "Existing authenticated typed-row hashes remain unchanged");
                    var owners = newDb.Query("SELECT id,kind,definition_id FROM owners ORDER BY id");
                    var ownerIds = after.LoadedProfile.cars.Select(car => car.instanceId)
                        .Concat(after.LoadedProfile.engines.Select(engine => engine.instanceId)).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                    Check(owners.Select(row => row[0]).SequenceEqual(ownerIds), "Authenticated car and engine core rows have no duplicate or missing owners");
                    Check(newDb.Scalar("SELECT COUNT(*) FROM vehicle_market_header") == "1"
                        && newDb.Scalar("SELECT COUNT(*) FROM owned_car_core") == after.LoadedProfile.cars.Count.ToString(CultureInfo.InvariantCulture),
                        "Schema-8 market header and owned-car core rows are retained exactly once");
                }
                Check(originalHash == HashFile(predecessor), "Migration leaves the original schema-7 predecessor byte-for-byte untouched");

                CheckSchema8Writer(output, catalog, Check);

                CheckWalRefusal(predecessor, output, catalog, Check);
                CheckEmptyMigration(output, catalog, Check);
                CheckTrueEmptyBootstrap(output, catalog, Check);
                CheckRollback(predecessor, output, catalog, Check);
                CheckCorruption(predecessor, output, catalog, Check);
                CheckCandidateCorruption(candidate, output, catalog, Check);
                CheckFutureRefusal(predecessor, output, catalog, Check);
                report.AppendLine("RESULT PASS assertions=" + assertions.ToString(CultureInfo.InvariantCulture));
                Debug.Log("Schema-8 vehicle purchase migration checks passed: " + output);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT FAIL assertions=" + assertions.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(Path.Combine(output, "verification.txt"), report.ToString(), Utf8); }
        }

        static PlayerProfile BuildFixture(MechanicalCatalog catalog)
        {
            var profile = PlayerProfile.NewGame(Now);
            profile.catalog = catalog;
            profile.cash = 125000;
            profile.reputation = 400;
            VehicleListings.Initialize(profile, catalog, Seed);
            MechanicsOwnership.Ensure(profile, catalog);
            var starter = profile.vehicleStock.listings.FirstOrDefault(item => item.firstStarter)
                ?? throw new InvalidDataException("Fixture market has no starter vehicle offer.");
            string carId = VehicleCollection.Buy(profile, catalog, starter);
            profile.revision++;
            var car = profile.cars.Single(item => item.instanceId == carId);
            car.customName = "Équipe migration 漢";
            car.usedHistory.Add("Dealer record — café 漢");
            var thirdPreset = car.tune.Copy();
            thirdPreset.driverMassKg = 93.5f;
            car.presets = new List<Tune> { car.tune.Copy(), null, thirdPreset };
            car.lastPass = new PassRecord { distanceM = 402.336, elapsedSeconds = 12.345, reactionSeconds = 0.123,
                trapKmh = 188.75, tune = car.tune.Copy() };
            if (profile.inventory.market.engines.Count == 0)
            {
                uint marketStream = 0x51A8C0DE;
                profile.inventory.market.engines.Add(PartsMarket.CreateEngineOffer(profile, car.vehicleId, false,
                    "schema8-migration-engine", ref marketStream));
            }
            var holdItem = profile.inventory.dealer.First(item => item.Id != null);
            CartReservations.Capture(profile, car.instanceId, new[]
            {
                new PartCartLine { action = CartAction.BuyUsed, assetId = holdItem.Id }
            });
            return profile;
        }

        static void WriteSchema7(string path, PlayerProfile profile)
        {
            SqliteStateStore.WriteSelectedSchema4(path,
                SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null, SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
        }

        static void CheckSchema8Writer(string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string source = Path.Combine(output, "schema7-writer-source.sqlite3");
            var owner = BuildFixture(catalog);
            owner.SelectedCar.fluids.oilLitres *= .55;
            owner.SelectedCar.fluids.coolantLitres *= .55;
            WriteSchema7(source, owner);

            var loaded = SqliteStateStore.ReadSelectedSchema7(source, catalog);
            long generation;
            using (var db = new SqliteNative(source, true))
                generation = long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name='reset_generation'"), CultureInfo.InvariantCulture);
            long refillTick = Math.Max(Now, checked(loaded.LoadedProfile.lastEconomyUtcTicks + 2));
            var refill = Schema4RefillRoutingChecks.Command(source, "slot-1", generation, loaded.LoadedProfile,
                loaded.OwnerReceipt.ContentRevision, loaded.OwnerReceipt.PhysicsIdentity, "schema8-writer-refill", refillTick);
            var refillResult = SqliteStateStore.CommitFluidRefill(new TypedSaveSlotBinding(source, "slot-1", generation), refill, refillTick);
            check(refillResult.Status == TypedFluidRefillStatus.Committed && refillResult.Result != null,
                "A genuine scoped schema-7 fluid refill creates the source receipt pair before migration");

            loaded = SqliteStateStore.ReadSelectedSchema7(source, catalog);
            var profile = loaded.LoadedProfile;
            var build = MechanicsOwnership.Resolve(profile, profile.SelectedCar, catalog);
            var simulation = new CarSimulation(build.spec, build.tune, profile.driving, profile.parts);
            simulation.SetFluids(profile.SelectedCar.fluids);
            simulation.SetMassInputs(75, 0, 1.5, .45, profile.SelectedCar.fuel.litres);
            string raceId = MechanicsOwnership.NewId("schema8-writer-race");
            MechanicsTransactions.ApplyCheckpoint(profile, RunPersistence.Capture(raceId, profile.SelectedCar.instanceId, 0, simulation));
            profile.revision++;
            var entry = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null,
                SqliteStateStore.SelectedSchema7Version);
            SqliteStateStore.WriteSelectedSchema4(source, entry);
            SqliteStateStore.DrainBackups();
            profile = SqliteStateStore.ReadSelectedSchema7(source, catalog).LoadedProfile;
            var checkpoint = RunPersistence.Capture(raceId, profile.SelectedCar.instanceId, 137, simulation);
            checkpoint.fuel.litres = Math.Max(0, checkpoint.fuel.litres - .075);
            checkpoint.fuel.cumulativeUsedLitres += .075;
            checkpoint.components[0].condition.health *= .93f;
            double capturedFuel = checkpoint.fuel.litres;
            string capturedPartId = checkpoint.components[0].instanceId;
            float capturedWear = checkpoint.components[0].condition.health;
            if (!RaceCheckpointStore.TryQueue(source, profile, checkpoint, out string queueError))
                throw new InvalidDataException("Could not queue a real schema-7 checkpoint: " + queueError);
            RaceCheckpointStore.Drain();

            string candidate = Path.Combine(output, "schema8-writer-candidate.sqlite3");
            using (var db = new SqliteNative(source, true)) db.Backup(candidate);
            using (var db = new SqliteNative(candidate))
            {
                db.Exec("PRAGMA journal_mode=DELETE");
                check(db.Scalar("PRAGMA journal_mode") == "delete"
                    && db.Scalar("SELECT COUNT(*) FROM pending_checkpoints WHERE run_id=?", raceId) == "1",
                    "The copied authenticated schema-7 candidate is self-contained and carries the queued race checkpoint");
            }
            SqliteStateStore.MigrateSchema7Copy(candidate, catalog, Stage);
            var migrated = SqliteStateStore.ReadSelectedSchema8(candidate, catalog);
            using (var original = new SqliteNative(source, true))
            using (var db = new SqliteNative(candidate, true))
                check(db.Scalar("SELECT COUNT(*) FROM fluid_refill_results WHERE operation_id='schema8-writer-refill'") == "1"
                    && db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE operation_id='schema8-writer-refill'") == "1"
                    && db.Scalar("SELECT COUNT(*) FROM economy_receipts") != "0"
                    && db.Scalar("SELECT COUNT(*) FROM pending_checkpoints WHERE run_id=?", raceId) == "1"
                    && ReceiptDigest(original) == ReceiptDigest(db)
                    && original.Scalar("SELECT payload FROM pending_checkpoints WHERE run_id=?", raceId)
                        == db.Scalar("SELECT payload FROM pending_checkpoints WHERE run_id=?", raceId),
                    "Schema-8 migration preserves the real paired refill receipts and pending checkpoint bytes");

            string beforeFailure = TableDigest(candidate);
            var failedProfile = migrated.LoadedProfile;
            failedProfile.cash += 11;
            var failedSnapshot = SqliteStateStore.CaptureSchema4Legacy(failedProfile, Application.version, null,
                SqliteStateStore.SelectedSchema8Version);
            bool injected = false;
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "before-commit") { injected = true; throw new IOException("schema8 writer before-commit injection"); }
            };
            bool failed = false;
            try { SqliteStateStore.WriteSchema8Candidate(candidate, failedSnapshot); }
            catch (IOException error) when (error.Message == "schema8 writer before-commit injection") { failed = true; }
            finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
            check(injected && failed && TableDigest(candidate) == beforeFailure,
                "Schema-8 pre-commit failure preserves every durable row and the pending race checkpoint");

            var recovery = SqliteStateStore.ReadSelectedSchema8(candidate, catalog).LoadedProfile;
            check(RaceCheckpointStore.Merge(source, recovery, true, out string mergeError),
                "The original schema-7 auxiliary route merges the authentic checkpoint into the schema-8 owner / " + mergeError);
            check(Math.Abs(recovery.SelectedCar.fuel.litres - capturedFuel) < 1e-9
                && recovery.parts.Any(part => part.instanceId == capturedPartId && part.condition.health == capturedWear),
                "Merged checkpoint applies its captured fuel and component wear");

            var committed = SqliteStateStore.CaptureSchema4Legacy(recovery, Application.version, null,
                SqliteStateStore.SelectedSchema8Version);
            SqliteStateStore.WriteSchema8Candidate(candidate, committed);
            SqliteStateStore.DrainBackups();
            var reopened = SqliteStateStore.ReadSelectedSchema8(candidate, catalog);
            using (var original = new SqliteNative(source, true))
            using (var db = new SqliteNative(candidate, true))
            using (var backup = new SqliteNative(candidate + ".bak", true))
                check(reopened.LoadedProfile.storageCommit == committed.committed
                    && db.Scalar("SELECT COUNT(*) FROM pending_checkpoints WHERE run_id=?", raceId) == "0"
                    && ReceiptDigest(original) == ReceiptDigest(db) && ReceiptDigest(db) == ReceiptDigest(backup)
                    && Math.Abs(reopened.LoadedProfile.SelectedCar.fuel.litres - capturedFuel) < 1e-9
                    && reopened.LoadedProfile.parts.Any(part => part.instanceId == capturedPartId && part.condition.health == capturedWear)
                    && db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0,
                    "Successful schema-8 commit durably merges checkpoint effects and preserves exact prior receipts in both copies");
            check(File.Exists(candidate + ".bak") && SqliteStateStore.ReadSelectedSchema8(candidate + ".bak", catalog).LoadedProfile != null,
                "Normal schema-8 primary and recovery-backup reopen both succeed");

            var staleSnapshot = SqliteStateStore.CaptureSchema4Legacy(reopened.LoadedProfile, Application.version, null,
                SqliteStateStore.SelectedSchema8Version);
            var nextOwner = reopened.LoadedProfile;
            nextOwner.cash += 1;
            SqliteStateStore.WriteSchema8Candidate(candidate, SqliteStateStore.CaptureSchema4Legacy(nextOwner,
                Application.version, null, SqliteStateStore.SelectedSchema8Version));
            bool staleRejected = false;
            try { SqliteStateStore.WriteSchema8Candidate(candidate, staleSnapshot); }
            catch (InvalidOperationException) { staleRejected = true; }
            SqliteStateStore.DrainBackups();
            check(staleRejected && SqliteStateStore.ReadSelectedSchema8(candidate, catalog).LoadedProfile.cash == nextOwner.cash,
                "Schema-8 compare-and-swap rejects a stale snapshot without overwriting the newer owner");

            RaceCheckpointStore.Retire(source, false);
            SqliteStateStore.DrainBackups();
            SqliteStateStore.Invalidate();
        }

        static bool DetailsEqual(OwnedCar left, OwnedCar right)
        {
            if (left.presets == null || right.presets == null || left.presets.Count != right.presets.Count
                || left.lastPass == null || right.lastPass == null) return false;
            for (int i = 0; i < left.presets.Count; i++)
                if ((left.presets[i] == null) != (right.presets[i] == null)
                    || left.presets[i] != null && JsonUtility.ToJson(left.presets[i]) != JsonUtility.ToJson(right.presets[i])) return false;
            return JsonUtility.ToJson(left.lastPass) == JsonUtility.ToJson(right.lastPass);
        }

        static void CheckEmptyMigration(string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string predecessor = Path.Combine(output, "schema7-empty-predecessor.sqlite3");
            string candidate = Path.Combine(output, "schema8-empty-candidate.sqlite3");
            var empty = PlayerProfile.NewGame(Now);
            empty.catalog = catalog;
            VehicleListings.Initialize(empty, catalog, Seed);
            MechanicsOwnership.Ensure(empty, catalog);
            WriteSchema7(predecessor, empty);
            File.Copy(predecessor + ".bak", candidate);
            SqliteStateStore.MigrateSchema7Copy(candidate, catalog, Stage);
            var result = SqliteStateStore.ReadSelectedSchema8(candidate, catalog);
            using (var db = new SqliteNative(candidate, true))
                check(result.LoadedProfile != null && result.LoadedProfile.SelectedCar == null
                    && result.LoadedProfile.cars.Count == 0 && db.Scalar("PRAGMA user_version") == "8"
                    && !TypedVehiclePurchaseProjection.Capture(result.LoadedProfile).Any(row => row.TableName == "owned_car_core"),
                    "Ownerless schema-7 bootstrap migrates with null selection and no synthesized owner or optional detail rows");
        }

        static void CheckTrueEmptyBootstrap(string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string candidate = Path.Combine(output, "schema8-true-empty-candidate.sqlite3");
            SqliteStateStore.CreateEmptySchema7Stage(candidate);
            SqliteStateStore.MigrateSchema7Copy(candidate, catalog, Stage);
            var result = SqliteStateStore.ReadSelectedSchema8(candidate, catalog);
            using (var db = new SqliteNative(candidate, true))
                check(result.LoadedProfile == null && db.Scalar("PRAGMA user_version") == "8"
                    && db.Scalar("SELECT COUNT(*) FROM owned_car_core") == "0"
                    && db.Scalar("SELECT COUNT(*) FROM vehicle_market_header") == "0",
                    "True empty schema-7 bootstrap migrates without synthesizing a profile, owner, or market header");
        }

        static void CheckDetailsShapeValidation(PlayerProfile source, Action<bool, string> check)
        {
            var car = source.SelectedCar;
            var ids = new[] { car.instanceId };
            var rows = new List<StateRows.Row>
            {
                new StateRows.Row { path = "$", key = "ownedCarDetails", order = 0,
                    json = "{\"$draglabRows\":" + StateRows.Quote("$/ownedCarDetails") + "}" },
                new StateRows.Row { path = "$/ownedCarDetails", key = "id:" + car.instanceId, order = 0,
                    json = "{\"presets\":[{},null,{}],\"lastPass\":null}" }
            };
            var cold = Schema4ColdProjection.ConsumeSchema8OwnedCarDetails(rows, ids, out var details);
            var shell = PlayerProfile.NewGame(Now);
            shell.catalog = source.catalog;
            shell.cars.Add(JsonUtility.FromJson<OwnedCar>(JsonUtility.ToJson(car)));
            Schema4ColdProjection.ApplySchema8OwnedCarDetails(shell, details);
            check(shell.cars[0].presets != null && shell.cars[0].presets.Count == 3 && shell.cars[0].presets[1] == null
                && cold.All(row => !(row.path == "$" && row.key == "ownedCarDetails") && row.path != "$/ownedCarDetails"),
                "Canonical detail consume/apply retains an interior literal null and removes its synthetic extension");

            RejectDetails(rows.Select(row => row.path == "$/ownedCarDetails"
                ? new StateRows.Row { path = row.path, key = row.key, order = row.order,
                    json = "{\"presets\":7,\"lastPass\":null}" } : row).ToArray(), ids, check,
                "Malformed scalar preset array is rejected");
            RejectDetails(rows.Select(row => row.path == "$/ownedCarDetails"
                ? new StateRows.Row { path = row.path, key = row.key, order = row.order,
                    json = "{\"presets\":[null],\"lastPass\":[]}" } : row).ToArray(), ids, check,
                "Malformed pass payload is rejected");
            RejectDetails(rows.Concat(new[] { new StateRows.Row { path = "$/ownedCarDetails/extra", key = "id:" + car.instanceId,
                order = 1, json = "{}" } }).ToArray(), ids, check, "Unexpected detail descendant is rejected");
        }

        static void RejectDetails(IReadOnlyList<StateRows.Row> rows, IReadOnlyCollection<string> ids, Action<bool, string> check, string label)
        {
            try
            {
                Schema4ColdProjection.ConsumeSchema8OwnedCarDetails(rows, ids, out var details);
                var shell = PlayerProfile.NewGame(Now);
                shell.cars.Add(new OwnedCar { instanceId = ids.Single() });
                Schema4ColdProjection.ApplySchema8OwnedCarDetails(shell, details);
            }
            catch (Exception error) when (error is InvalidDataException || error is ArgumentException || error is FormatException)
            { check(true, label); return; }
            check(false, label);
        }

        static void CheckRollback(string predecessor, string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string candidate = Path.Combine(output, "rollback.sqlite3");
            File.Copy(predecessor + ".bak", candidate);
            string expectedIntegrity;
            using (var db = new SqliteNative(candidate, true))
                expectedIntegrity = RowsFingerprint(db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity ORDER BY family,record_key"));
            foreach (string fault in new[] { "ddl", "legacy-stripped", "integrity-ready", "validated" })
            {
                var previous = SqliteStateStore.FailureInjection;
                const string marker = "Injected schema-8 migration failure";
                try
                {
                    SqliteStateStore.FailureInjection = step => { if (step == Stage + ":" + fault) throw new IOException(marker); };
                    Reject(() => SqliteStateStore.MigrateSchema7Copy(candidate, catalog, Stage), marker, check,
                        fault + " injection reaches the migration transaction");
                }
                finally { SqliteStateStore.FailureInjection = previous; }
                using (var db = new SqliteNative(candidate, true))
                    check(db.Scalar("PRAGMA user_version") == "7"
                        && RowsFingerprint(db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity ORDER BY family,record_key")) == expectedIntegrity,
                        fault + " rollback restores schema 7 and every authenticated row hash");
                var restored = SqliteStateStore.ReadSelectedSchema7(candidate, catalog);
                check(restored.LoadedProfile != null, fault + " rollback leaves predecessor readable");
            }
            SqliteStateStore.MigrateSchema7Copy(candidate, catalog, Stage);
            check(SqliteStateStore.ReadSelectedSchema8(candidate, catalog).LoadedProfile != null,
                "Rolled-back schema-8 candidate can retry and migrate successfully");
        }

        static void CheckCorruption(string predecessor, string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string damaged = Path.Combine(output, "corrupt-predecessor.sqlite3");
            File.Copy(predecessor + ".bak", damaged);
            using (var db = new SqliteNative(damaged))
            {
                using var update = db.Prepare("UPDATE state_records SET payload=? WHERE collection='$' AND record_key='reputation'");
                update.Execute("999");
            }
            string damagedHash = HashFile(damaged);
            Reject(() => SqliteStateStore.MigrateSchema7Copy(damaged, catalog, Stage), "integrity", check,
                "Corrupt authenticated schema-7 source is rejected before publication");
            check(damagedHash == HashFile(damaged) && File.Exists(damaged), "Corruption rejection leaves the supplied predecessor bytes untouched");
        }

        static void CheckCandidateCorruption(string candidate, string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string damaged = Path.Combine(output, "corrupt-typed-candidate.sqlite3");
            File.Copy(candidate, damaged);
            using (var db = new SqliteNative(damaged, create: false))
                db.Exec("UPDATE owned_car_core SET custom_name='tampered'");
            string before = HashFile(damaged);
            Reject(() => SqliteStateStore.ReadSelectedSchema8(damaged, catalog), "integrity",
                check, "Schema-8 read authenticates the added typed car core");
            check(before == HashFile(damaged), "Typed integrity refusal preserves candidate bytes");

            string substituted = Path.Combine(output, "substituted-owner-candidate.sqlite3");
            File.Copy(candidate, substituted);
            using (var db = new SqliteNative(substituted, create: false))
                db.Exec("UPDATE owners SET definition_id='substituted' WHERE kind='car'");
            before = HashFile(substituted);
            Reject(() => SqliteStateStore.ReadSelectedSchema8(substituted, catalog), "model differs from its authenticated core",
                check, "Schema-8 read rejects a substituted SQL owner projection");
            check(before == HashFile(substituted), "Owner projection refusal preserves candidate bytes");
        }

        static void CheckFutureRefusal(string predecessor, string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string future = Path.Combine(output, "future-schema.sqlite3");
            File.Copy(predecessor + ".bak", future);
            using (var db = new SqliteNative(future)) db.Exec("PRAGMA user_version=9");
            string before = HashFile(future);
            Reject(() => SqliteStateStore.MigrateSchema7Copy(future, catalog, Stage), "schema", check,
                "Migration rejects an unsupported future schema");
            check(before == HashFile(future), "Future-schema refusal preserves the candidate bytes");
        }

        static void CheckWalRefusal(string predecessor, string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string walCopy = Path.Combine(output, "wal-mode-refused.sqlite3");
            File.Copy(predecessor, walCopy);
            string before = HashFile(walCopy);
            Reject(() => SqliteStateStore.MigrateSchema7Copy(walCopy, catalog, Stage), "self-contained", check,
                "Migration refuses a WAL-mode candidate that is not self-contained");
            check(before == HashFile(walCopy), "WAL-mode preflight refusal preserves candidate bytes");
        }

        static string ColdRowsSql() => "SELECT collection,record_key,ordinal,payload FROM state_records ORDER BY collection,record_key,ordinal";
        static bool SameHashes(IReadOnlyList<TypedStateRecord> left, IReadOnlyList<TypedStateRecord> right)
            => left.Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal)
                .SequenceEqual(right.Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal));
        static bool SameRows(IReadOnlyList<string[]> left, IReadOnlyList<string[]> right)
            => left.Count == right.Count && left.Select((row, index) => row.SequenceEqual(right[index], StringComparer.Ordinal)).All(equal => equal);
        static string LogicalRowsDifference(IReadOnlyList<StateRows.Row> left, IReadOnlyList<StateRows.Row> right)
        {
            int shared = Math.Min(left.Count, right.Count);
            for (int i = 0; i < shared; i++)
            {
                var before = left[i]; var after = right[i];
                if (before.path == after.path && before.key == after.key && before.order == after.order && before.json == after.json) continue;
                return "first difference row=" + i.ToString(CultureInfo.InvariantCulture) + " before=" + before.path + "/" + before.key
                    + "#" + before.order.ToString(CultureInfo.InvariantCulture) + " after=" + after.path + "/" + after.key
                    + "#" + after.order.ToString(CultureInfo.InvariantCulture);
            }
            return left.Count == right.Count ? null : "row count differs before=" + left.Count.ToString(CultureInfo.InvariantCulture)
                + " after=" + right.Count.ToString(CultureInfo.InvariantCulture);
        }
        static string RowsFingerprint(IReadOnlyList<string[]> rows) => string.Join("\n", rows.Select(row => string.Join("\t", row)));
        static string ReceiptDigest(SqliteNative db)
            => QueryFingerprint(db, "SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id") +
                QueryFingerprint(db, "SELECT * FROM fluid_refill_results ORDER BY save_slot,reset_generation,operation_id") +
                QueryFingerprint(db, "SELECT * FROM economy_receipts ORDER BY receipt_order,id");

        static string QueryFingerprint(SqliteNative db, string sql)
        {
            var result = new StringBuilder();
            foreach (var row in db.QueryValues(sql, 16 * 1024 * 1024))
            {
                foreach (object field in row)
                {
                    string text = field is byte[] bytes ? Convert.ToBase64String(bytes) : Convert.ToString(field, CultureInfo.InvariantCulture);
                    var kind = field == null ? 'N' : field is byte[] ? 'B' : field is long ? 'I' : 'T';
                    result.Append(kind).Append(text?.Length ?? 0).Append(':').Append(text);
                }
                result.Append('\n');
            }
            return result.ToString();
        }

        static string TableDigest(string path)
        {
            using (var db = new SqliteNative(path, true))
            {
                var text = new StringBuilder();
                foreach (string table in db.Query("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name").Select(row => row[0]))
                {
                    text.Append('[').Append(table).Append("]\n");
                    text.Append(QueryFingerprint(db, "SELECT * FROM \"" + table + "\""));
                }
                return text.ToString();
            }
        }
        static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create()) return TypedStateEncoding.ToLowerHex(hash.ComputeHash(stream));
        }
        static void Reject(Action action, string reason, Action<bool, string> check, string label)
        {
            try { action(); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException || error is InvalidOperationException)
            {
                for (var cause = error; cause != null; cause = cause.InnerException)
                    if (cause.Message.IndexOf(reason, StringComparison.OrdinalIgnoreCase) >= 0) { check(true, label); return; }
                throw new InvalidDataException(label + ": rejected for the wrong reason.", error);
            }
            check(false, label);
        }
    }
}
#endif
