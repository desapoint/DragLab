#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema7BlueprintMigrationChecks
    {
        const string Prefix = "blueprint-migration-";
        const string RunFlag = "--draglab-s10b-blueprint-migration-run";
        const string PredecessorFlag = "--draglab-s10b-blueprint-migration-predecessor";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Blueprint migration checks require an Editor batch outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            string run = Argument(args, RunFlag);
            string predecessor = Argument(args, PredecessorFlag);
            if (!run.StartsWith(Prefix, StringComparison.Ordinal) || run.Length <= Prefix.Length
                || run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a named disposable run with " + RunFlag + ".");
            if (!File.Exists(predecessor)) throw new ArgumentException("Provide a specific schema-6 fixture with " + PredecessorFlag + ".");
            var wal = new FileInfo(predecessor + "-wal");
            if (wal.Exists && wal.Length != 0) throw new IOException("Use a self-contained schema-6 fixture with no pending WAL data.");
            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10B", run));
            Directory.CreateDirectory(output);
            string verification = Path.Combine(output, "verification.txt");
            if (File.Exists(verification)) throw new IOException("Use a new run name to retain existing evidence.");

            int count = 0;
            var report = new StringBuilder();
            void Check(bool condition, string label)
            {
                if (!condition) throw new InvalidDataException("Blueprint migration: " + label);
                count++;
                report.AppendLine("PASS " + label);
            }

            try
            {
                report.AppendLine($"Unity {Application.unityVersion}, SQLite {SqliteNative.Version}");
                SqliteStateStore.PrepareSelectedSchema7();
                var catalog = MechanicsTransactions.Catalog();
                string sourceHash = HashFile(predecessor);
                string original = Path.Combine(output, "original.sqlite3");
                File.Copy(predecessor, original);
                string candidate = Path.Combine(output, "candidate.sqlite3");
                CheckConversion(original, candidate, catalog, Check, "recorded predecessor");
                string populated = Path.Combine(output, "populated.sqlite3");
                File.Copy(original, populated);
                AddBlueprints(populated, catalog, Check);
                string populatedCandidate = Path.Combine(output, "populated-candidate.sqlite3");
                CheckConversion(populated, populatedCandidate, catalog, Check, "populated predecessor");
                CheckRollbacks(original, output, catalog, Check);
                CheckInvalidCandidates(original, candidate, output, catalog, Check);
                CheckEmpty(output, catalog, Check);
                CheckWriter(output, populatedCandidate, catalog, Check);
                CheckDefaultRouteFence(original, populatedCandidate, output, catalog, Check);
                Check(sourceHash == HashFile(predecessor) && sourceHash == HashFile(original),
                    "The referenced save and its original disposable copy retain exact file bytes");
                report.AppendLine($"S10b blueprint migration RESULT PASS count={count}");
                Debug.Log($"S10b blueprint migration RESULT PASS count={count}");
            }
            catch (Exception error)
            {
                report.AppendLine($"S10b blueprint migration RESULT FAIL count={count}");
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(verification, report.ToString(), Utf8); }
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
        }

        static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create()) return TypedStateEncoding.ToLowerHex(hash.ComputeHash(stream));
        }

        static void AddBlueprints(string path, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var source = SqliteStateStore.ReadSelectedSchema6(path, catalog);
            var profile = source.LoadedProfile;
            var car = profile.SelectedCar;
            check(car != null && profile.savedSetups.Count > 0, "Predecessor has a selected car and an actual saved setup");
            const string name = "Équipe \"Garage\\夜\"";
            string wholeId = SavedSetups.Save(profile, car.instanceId, name, SetupScope.WholeCar);
            SavedSetups.Save(profile, car.instanceId, name, SetupScope.Engine);
            SavedSetups.Save(profile, car.instanceId, name, SetupScope.TuneOnly);
            var whole = profile.savedSetups.Single(setup => setup.id == wholeId);
            var spec = catalog.Spec(car.vehicleId);
            foreach (var category in new[] { PartCategory.Wheels, PartCategory.Tires })
            {
                var part = whole.parts.Single(value => value.slot == category.ToString());
                var alternate = catalog.parts.First(def => def.category == category && def.id != part.definitionId && catalog.Fits(spec, def));
                var corners = new[] { part.definitionId, alternate.id, alternate.id, part.definitionId };
                if (category == PartCategory.Wheels) part.wheelDefinitions = corners;
                else part.tireDefinitions = corners;
            }
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null, SqliteStateStore.SelectedSchema6Version);
            SqliteStateStore.WriteSelectedSchema4(path, snapshot);
            var reopened = SqliteStateStore.ReadSelectedSchema6(path, catalog).LoadedProfile;
            check(reopened.savedSetups.Count == profile.savedSetups.Count && reopened.savedSetups.Select(setup => setup.scope).Distinct().Count() == 3,
                "Schema-6 writer authenticates the complete setup library before migration");
        }

        static void CheckConversion(string original, string candidate, MechanicalCatalog catalog, Action<bool, string> check, string label)
        {
            var before = SqliteStateStore.ReadSelectedSchema6(original, catalog);
            using (var db = new SqliteNative(original, true)) db.Backup(candidate);
            SqliteStateStore.MigrateSchema6Copy(candidate, catalog, "blueprint-stage");
            var after = SqliteStateStore.ReadSelectedSchema7(candidate, catalog);
            check(before.Commit == after.Commit && before.Generation == after.Generation && before.LoadedProfile.revision == after.LoadedProfile.revision,
                label + " preserves commit, reset generation and ledger revision");
            check(BlueprintValues(before.LoadedProfile).SequenceEqual(BlueprintValues(after.LoadedProfile)),
                label + " preserves effective blueprint values and order");
            using (var old = new SqliteNative(original, true))
            using (var next = new SqliteNative(candidate, true))
            {
                check(old.Scalar("PRAGMA user_version") == "6" && next.Scalar("PRAGMA user_version") == "7" &&
                    next.Scalar("PRAGMA journal_mode") == "delete", label + " publishes only a self-contained staged schema-7 copy");
                check(next.Query("PRAGMA foreign_key_check").Count == 0 && next.Scalar("PRAGMA integrity_check") == "ok",
                    label + " keeps SQLite structure and references valid");
                const string cold = "SELECT collection,record_key,ordinal,payload FROM state_records ORDER BY collection,record_key";
                var remainingCold = old.Query(cold).Where(row => !(row[0] == "$" && row[1] == "savedSetups")
                    && row[0] != "$/savedSetups" && !row[0].StartsWith("$/savedSetups/", StringComparison.Ordinal)).ToArray();
                check(SameRows(remainingCold, next.Query(cold)), label + " removes only the cold setup subtree");
                const string integrity = "SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family <> 'legacy' ORDER BY family,record_key";
                var unrelated = next.Query(integrity).Where(row => !TypedSavedSetupRecords.IsSavedSetupTable(row[0])).ToArray();
                check(SameRows(old.Query(integrity), unrelated), label + " keeps authenticated typed rows and receipts identical");
                const string receipts = "SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id";
                check(old.Query(receipts).Count > 0 && SameRows(old.Query(receipts), next.Query(receipts)), label + " retains actual operation history");
                const string meta = "SELECT name,value FROM state_meta WHERE name <> 'records_digest' ORDER BY name";
                check(SameRows(old.Query(meta), next.Query(meta)), label + " retains all unrelated save metadata");
                const string priorMigrations = "SELECT * FROM schema_migrations WHERE version < 7 ORDER BY version";
                check(SameRows(old.Query(priorMigrations), next.Query(priorMigrations)), label + " retains the migration history prefix");
                check(next.Scalar("SELECT COUNT(*) FROM saved_setup_blueprints") == after.LoadedProfile.savedSetups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    label + " has exactly one authoritative header per setup");
            }
        }

        static bool SameRows(IReadOnlyList<string[]> left, IReadOnlyList<string[]> right) =>
            left.Count == right.Count && left.Select((row, index) => row.SequenceEqual(right[index], StringComparer.Ordinal)).All(equal => equal);

        static string[] BlueprintValues(PlayerProfile profile) => profile.savedSetups
            .SelectMany((setup, ordinal) => TypedSavedSetupRecords.Capture(setup, ordinal)).Select(row => row.HashHex()).ToArray();

        static void CheckRollbacks(string original, string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string candidate = Path.Combine(output, "rollback.sqlite3");
            File.Copy(original, candidate);
            var before = SqliteStateStore.ReadSelectedSchema6(original, catalog);
            const string integrity = "SELECT * FROM record_integrity ORDER BY family,record_key";
            List<string[]> expected;
            using (var db = new SqliteNative(original, true)) expected = db.Query(integrity);
            foreach (string fault in new[] { "ddl", "legacy-stripped", "integrity-ready", "validated" })
            {
                var previous = SqliteStateStore.FailureInjection;
                const string failure = "Injected staged schema-7 failure";
                try
                {
                    SqliteStateStore.FailureInjection = step => { if (step == "blueprint-stage:" + fault) throw new IOException(failure); };
                    Reject(() => SqliteStateStore.MigrateSchema6Copy(candidate, catalog, "blueprint-stage"), failure, check, fault + " injection reached");
                }
                finally { SqliteStateStore.FailureInjection = previous; }
                using (var db = new SqliteNative(candidate, true))
                {
                    check(db.Scalar("PRAGMA user_version") == "6" && db.Scalar("SELECT COUNT(*) FROM sqlite_schema WHERE name='saved_setup_blueprints'") == "0",
                        fault + " rollback retains schema 6 and removes partial tables");
                    check(SameRows(expected, db.Query(integrity)), fault + " rollback retains all authenticated row and receipt hashes");
                }
                var restored = SqliteStateStore.ReadSelectedSchema6(candidate, catalog);
                check(restored.Commit == before.Commit && restored.Generation == before.Generation
                    && restored.LoadedProfile.revision == before.LoadedProfile.revision
                    && BlueprintValues(restored.LoadedProfile).SequenceEqual(BlueprintValues(before.LoadedProfile)),
                    fault + " rollback retains exact clocks and the authenticated setup library");
            }
        }

        static void CheckInvalidCandidates(string original, string candidate, string output, MechanicalCatalog catalog,
            Action<bool, string> check)
        {
            Reject(() => SqliteStateStore.ReadSelectedSchema7(original, catalog), "schema 7", check, "Explicit schema-7 reader refuses schema 6");
            Reject(() => SqliteStateStore.ReadSelectedAuthority(candidate, catalog), "identity", check, "Default selected snapshot reader keeps schema 7 dormant");
            string competing = Path.Combine(output, "competing-cold.sqlite3");
            File.Copy(candidate, competing);
            using (var db = new SqliteNative(competing))
                db.Exec("INSERT INTO state_records(collection,record_key,ordinal,payload) VALUES('$','savedSetups',0,'[]')");
            Reject(() => SqliteStateStore.ReadSelectedSchema7(competing, catalog), "cold", check, "Schema 7 rejects a competing cold root");
            string damaged = Path.Combine(output, "missing-header.sqlite3");
            File.Copy(candidate, damaged);
            using (var db = new SqliteNative(damaged)) db.Exec("DELETE FROM saved_setup_blueprints");
            Reject(() => SqliteStateStore.ReadSelectedSchema7(damaged, catalog), "integrity", check, "Schema 7 authenticates the complete setup row set");
            string future = Path.Combine(output, "future.sqlite3");
            File.Copy(original, future);
            using (var db = new SqliteNative(future)) db.Exec("PRAGMA user_version=8");
            string before = HashFile(future);
            Reject(() => SqliteStateStore.MigrateSchema6Copy(future, catalog, "blueprint-stage"), "schema", check, "Migration rejects a future input");
            check(before == HashFile(future), "Future schema refusal preserves exact candidate bytes");
        }

        static void CheckEmpty(string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string empty = Path.Combine(output, "empty.sqlite3");
            SqliteStateStore.CreateEmptySchema6Stage(empty);
            SqliteStateStore.MigrateSchema6Copy(empty, catalog, "blueprint-stage");
            var result = SqliteStateStore.ReadSelectedSchema7(empty, catalog);
            using (var db = new SqliteNative(empty, true))
                check(result.LoadedProfile == null && db.Scalar("PRAGMA user_version") == "7"
                    && db.Scalar("SELECT COUNT(*) FROM saved_setup_blueprints") == "0", "Empty schema-6 bootstrap migrates to empty authenticated schema 7");
        }

        static SqliteStateStore.Snapshot CaptureSchema7(PlayerProfile profile) =>
            SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null, SqliteStateStore.SelectedSchema7Version);

        static void WriteSchema7(string path, PlayerProfile profile, bool reset = false)
        {
            SqliteStateStore.WriteSelectedSchema4(path, CaptureSchema7(profile), reset);
            SqliteStateStore.DrainBackups();
        }

        static SqliteStateLoadResult CheckWriterCopies(string path, PlayerProfile expected, MechanicalCatalog catalog,
            Action<bool, string> check, string label)
        {
            var primary = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            var backup = SqliteStateStore.ReadSelectedSchema7(path + ".bak", catalog);
            string[] setups = BlueprintValues(expected);
            check(primary.Commit == expected.storageCommit + 1 && primary.LoadedProfile.revision == expected.revision
                && primary.LoadedProfile.cash == expected.cash && primary.LoadedProfile.selectedOwnedVehicleId == expected.selectedOwnedVehicleId
                && BlueprintValues(primary.LoadedProfile).SequenceEqual(setups), label + " saves exact setup order and profile clocks");
            check(primary.Commit == backup.Commit && primary.Generation == backup.Generation
                && BlueprintValues(backup.LoadedProfile).SequenceEqual(setups), label + " publishes an authenticated recovery copy at the same commit");
            using (var db = new SqliteNative(path, true))
                check(db.Query("PRAGMA foreign_key_check").Count == 0
                    && db.Scalar("SELECT COUNT(*) FROM state_records WHERE (collection='$' AND record_key='savedSetups') " +
                        "OR collection='$/savedSetups' OR collection LIKE '$/savedSetups/%'") == "0",
                    label + " keeps blueprint values solely in typed tables");
            return primary;
        }

        static void CheckWriter(string output, string populatedCandidate, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string Slot(string directory)
            {
                string folder = Path.Combine(output, directory);
                Directory.CreateDirectory(folder);
                return Path.Combine(folder, "save-slot-1.v4.sqlite3");
            }

            string fresh = Slot("writer-fresh");
            const long fixtureTicks = 639301248000000000L;
            var newProfile = PlayerProfile.NewGame(fixtureTicks);
            MechanicsOwnership.Ensure(newProfile, catalog);
            WriteSchema7(fresh, newProfile);
            var created = CheckWriterCopies(fresh, newProfile, catalog, check, "Explicit schema-7 bootstrap");
            check(created.Commit == 1 && created.Generation == 0 && created.LoadedProfile.firstPurchasePending
                && File.ReadAllText(fresh + SqliteStateStore.SelectedSchema7AuthoritySuffix, Utf8) == "7",
                "Explicit schema-7 bootstrap establishes a new selected authority marker");

            string path = Slot("writer-populated");
            File.Copy(populatedCandidate, path);
            var before = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            var profile = before.LoadedProfile;
            var predecessorWriter = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null, SqliteStateStore.SelectedSchema6Version);
            string beforeHash = HashFile(path);
            Reject(() => SqliteStateStore.WriteSelectedSchema4(path, predecessorWriter), "future schema", check,
                "Schema-6 bridge refuses an explicit schema-7 save");
            check(HashFile(path) == beforeHash && !File.Exists(path + SqliteStateStore.SelectedSchema7AuthoritySuffix),
                "Rejected older writer leaves the staged database and its authority marker untouched");
            string setup = SavedSetups.Save(profile, profile.SelectedCar.instanceId, "Bridge setup", SetupScope.TuneOnly);
            profile.revision++;
            WriteSchema7(path, profile);
            var saved = CheckWriterCopies(path, profile, catalog, check, "Save setup");

            profile = saved.LoadedProfile;
            SavedSetups.Rename(profile, setup, "  Équipe \"Bridge\\夜\"  ");
            profile.revision++;
            WriteSchema7(path, profile);
            var renamed = CheckWriterCopies(path, profile, catalog, check, "Rename setup");
            check(renamed.LoadedProfile.savedSetups.Single(value => value.id == setup).name == "Équipe \"Bridge\\夜\"",
                "Rename retains the existing typed title and normalization behavior");

            profile = renamed.LoadedProfile;
            string complete = profile.savedSetups.First(value => value.scope == SetupScope.WholeCar).id;
            SavedSetups.Delete(profile, complete);
            profile.revision++;
            WriteSchema7(path, profile);
            var deleted = CheckWriterCopies(path, profile, catalog, check, "Delete setup");
            using (var db = new SqliteNative(path, true))
                check(db.Scalar("SELECT COUNT(*) FROM saved_setup_parts WHERE setup_id=?", complete) == "0"
                    && db.Scalar("SELECT COUNT(*) FROM saved_setup_fitments WHERE setup_id=?", complete) == "0",
                    "Delete removes all children and compacts the remaining setup ordinals");
            const string receipts = "SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id";
            using (var original = new SqliteNative(populatedCandidate, true))
            using (var primary = new SqliteNative(path, true))
            using (var backup = new SqliteNative(path + ".bak", true))
            {
                var receiptRows = original.Query(receipts);
                check(receiptRows.Count > 0 && SameRows(receiptRows, primary.Query(receipts)) && SameRows(receiptRows, backup.Query(receipts)),
                    "Save, Rename and Delete retain the original operation receipt on primary and backup");
            }

            string backupHash = HashFile(path + ".bak");
            profile = deleted.LoadedProfile;
            SavedSetups.Rename(profile, setup, "Rollback title");
            profile.revision++;
            var rejected = CaptureSchema7(profile);
            var previous = SqliteStateStore.FailureInjection;
            const string injection = "Injected schema-7 writer failure";
            try
            {
                SqliteStateStore.FailureInjection = step => { if (step == "before-commit") throw new IOException(injection); };
                Reject(() => SqliteStateStore.WriteSelectedSchema4(path, rejected), injection, check, "Writer failure reaches the commit boundary");
            }
            finally { SqliteStateStore.FailureInjection = previous; }
            var restored = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            check(rejected.committed == 0 && rejected.OwnerReceipt == null && restored.Commit == deleted.Commit
                && restored.LoadedProfile.savedSetups.Single(value => value.id == setup).name == "Équipe \"Bridge\\夜\""
                && HashFile(path + ".bak") == backupHash, "Failed rename rolls back primary and retains the previous recovery copy");

            var reset = restored.LoadedProfile.RestartKeepingPreferences(fixtureTicks + TimeSpan.TicksPerDay);
            reset.storageCommit = restored.Commit;
            MechanicsOwnership.Ensure(reset, catalog);
            WriteSchema7(path, reset, reset: true);
            var resetLoad = CheckWriterCopies(path, reset, catalog, check, "Reset schema 7");
            check(resetLoad.Generation == restored.Generation + 1 && resetLoad.LoadedProfile.savedSetups.Count == 0
                && !File.Exists(path + ".reset-intent") && File.Exists(path + ".reset-generation"),
                "Reset clears the setup library and advances its generation fence");
            using (var db = new SqliteNative(path, true))
                check(db.Scalar("SELECT COUNT(*) FROM operation_receipts") == "0",
                    "Reset clears durable operation receipts in the new generation");
            Reject(() => SqliteStateStore.WriteSelectedSchema4(path, rejected), "reload before saving", check,
                "A pre-reset captured write cannot resurrect deleted setups");
        }

        static void CheckDefaultRouteFence(string predecessor, string schema7, string output, MechanicalCatalog catalog,
            Action<bool, string> check)
        {
            foreach (bool backupExists in new[] { false, true })
            {
                string leaf = backupExists ? "regressed-with-backup" : "regressed-no-backup";
                string directory = Path.Combine(output, leaf);
                Directory.CreateDirectory(directory);
                string primary = Path.Combine(directory, "save-slot-1.v4.sqlite3");
                string backup = primary + ".bak";
                string marker = primary + SqliteStateStore.SelectedSchema7AuthoritySuffix;
                File.Copy(predecessor, primary);
                File.WriteAllText(marker, "7", Utf8);
                if (backupExists) File.Copy(schema7, backup);
                string original = HashFile(primary);
                string recovery = backupExists ? HashFile(backup) : null;
                const string fence = "requires a newer schema authority";
                Reject(() => SqliteStateStore.ReadSelectedSchema4(primary, catalog), fence, check, leaf + " default load refuses the older primary");
                Reject(() => SqliteStateStore.RecoverSelectedSchema4(primary, backup, catalog), fence, check, leaf + " default recovery refuses the older primary");
                check(HashFile(primary) == original && File.ReadAllText(marker, Utf8) == "7"
                    && (backupExists ? HashFile(backup) == recovery : !File.Exists(backup))
                    && !File.Exists(primary + SqliteStateStore.SelectedSchema6AuthoritySuffix) && !File.Exists(primary + "-wal"),
                    leaf + " rejection preserves both saves and the established authority marker");
            }
        }

        static void Reject(Action action, string reason, Action<bool, string> check, string label)
        {
            try { action(); }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is NotSupportedException || error is InvalidOperationException)
            {
                for (var cause = error; cause != null; cause = cause.InnerException)
                {
                    if (cause.Message.IndexOf(reason, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    check(true, label);
                    return;
                }
                throw new InvalidDataException(label + ": rejected for the wrong reason.", error);
            }
            check(false, label);
        }
    }
}
#endif
