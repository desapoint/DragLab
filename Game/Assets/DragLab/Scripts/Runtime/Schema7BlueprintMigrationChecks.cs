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
                CheckConversion(populated, Path.Combine(output, "populated-candidate.sqlite3"), catalog, Check, "populated predecessor");
                CheckRollbacks(original, output, catalog, Check);
                CheckInvalidCandidates(original, candidate, output, catalog, Check);
                CheckEmpty(output, catalog, Check);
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

        static void Reject(Action action, string reason, Action<bool, string> check, string label)
        {
            try { action(); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException)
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
