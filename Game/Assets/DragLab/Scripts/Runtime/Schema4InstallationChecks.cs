#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>Authenticated end-to-end checks for installing and reopening schema 4.</summary>
    public static class Schema4InstallationChecks
    {
        static readonly string[] Cases = { "1cars-0spares", "5cars-24spares", "20cars-96spares" };
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        const string PendingRun = "s07-install-verification";
        const string PendingPayload = "{\"reason\":\"pending checkpoint migration probe\"}";
        static int count;
        static StringBuilder report;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S07 schema4 install check failed: " + label);
            count++;
            report.AppendLine("PASS " + label);
        }

        static void Reject<T>(Action action, string label) where T : Exception
        {
            try { action(); }
            catch (T) { Check(true, label); return; }
            throw new InvalidDataException("Expected rejection: " + label);
        }

        static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        static string FileHash(string path)
        {
            if (!File.Exists(path)) return "absent";
            using (var sha = SHA256.Create())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Convert.ToBase64String(sha.ComputeHash(file));
        }

        static string Files(string path) => string.Join("|", new[] { "", "-wal", "-shm", "-journal" }.Select(s => s + ":" + FileHash(path + s)));

        static string Logical(string path)
        {
            using (var db = new SqliteNative(path, true))
            {
                var text = new StringBuilder();
                text.Append("user_version=").Append(db.Scalar("PRAGMA user_version"))
                    .Append(";application_id=").Append(db.Scalar("PRAGMA application_id")).Append('\n');
                foreach (var entry in db.Query("SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name"))
                    text.Append(string.Join("\u001f", entry)).Append('\n');
                foreach (var table in db.Query("SELECT name,sql FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"))
                {
                    text.Append(table[0]).Append('\n').Append(table[1]).Append('\n');
                    string quoted = "\"" + table[0].Replace("\"", "\"\"") + "\"";
                    foreach (var row in db.Query("SELECT * FROM " + quoted).Select(r => string.Join("\u001f", r.Select(v => v ?? "<null>"))).OrderBy(v => v, StringComparer.Ordinal))
                        text.Append(row).Append('\n');
                }
                return Hash(Encoding.UTF8.GetBytes(text.ToString()));
            }
        }

        static void CopyDatabase(string source, string target)
        {
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" }) if (File.Exists(target + suffix)) File.Delete(target + suffix);
            using (var db = new SqliteNative(source, true)) db.Backup(target);
        }

        static void SetJournalMode(string path, string mode)
        {
            using (var db = new SqliteNative(path))
                if (db.Scalar("PRAGMA journal_mode=" + mode) != mode)
                    throw new IOException("Could not configure the isolated journal mode.");
        }

        static void ValidateRetainedRows(string installed, string original)
        {
            using (var current = new SqliteNative(installed, true))
            using (var previous = new SqliteNative(original, true))
            {
                string[] retainedQueries = {
                    "SELECT name,value FROM state_meta WHERE name!='records_digest' ORDER BY name",
                    "SELECT * FROM schema_migrations WHERE version<4 ORDER BY version",
                    "SELECT * FROM profile_economy ORDER BY singleton",
                    "SELECT * FROM fluid_states ORDER BY owner_kind,owner_id",
                    "SELECT * FROM economy_receipts ORDER BY id",
                    "SELECT * FROM economy_receipt_items ORDER BY receipt_id,item_kind,item_order",
                    "SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id",
                    "SELECT * FROM fluid_refill_results ORDER BY save_slot,reset_generation,operation_id",
                    "SELECT * FROM pending_checkpoints ORDER BY run_id",
                    "SELECT * FROM record_integrity WHERE family IN ('profile_economy','fluid_states','economy_receipts','economy_receipt_items','operation_receipts','fluid_refill_results') ORDER BY family,record_key"
                };
                Check(previous.Scalar("SELECT COUNT(*) FROM operation_receipts") == "3", "source fixture contains three real operation receipts");
                foreach (string query in retainedQueries)
                {
                    var before = previous.QueryValues(query, 0);
                    var after = current.QueryValues(query, 0);
                    Check(before.Count == after.Count && before.Zip(after, (a, b) => a.SequenceEqual(b)).All(equal => equal),
                        Path.GetFileName(installed) + " preserves exact retained SQL rows from " + query);
                }
            }
        }

        static string ReadArg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            if (i < 0 || i + 1 >= args.Length) throw new ArgumentException("Missing argument " + name);
            return args[i + 1];
        }

        static PlayerProfile MaterializeV3(SqliteStateLoadResult state, MechanicalCatalog catalog)
        {
            var profile = JsonUtility.FromJson<PlayerProfile>(state.LegacyJson);
            if (profile == null) throw new InvalidDataException("Cannot decode authenticated schema 3 profile.");
            profile.catalog = catalog;
            profile.storageCommit = state.Commit;
            state.TypedData.ApplyTo(profile);
            LegacyProfileDecoder.ValidateLoadedV12(profile, catalog);
            return profile;
        }

        static string[] Canonical(PlayerProfile profile)
            => Schema4CheckoutProfile.Capture(profile).Select(row => row.TableName + "\u001f" + row.RecordKey + "\u001f" + row.HashHex())
                .OrderBy(row => row, StringComparer.Ordinal).ToArray();

        static bool Equal(string[] a, string[] b) => a.Length == b.Length && a.SequenceEqual(b, StringComparer.Ordinal);

        static void ValidateInstalled(string path, PlayerProfile source, SqliteStateLoadResult installed, MechanicalCatalog catalog, long commit, long generation)
        {
            if (installed == null || installed.LoadedProfile == null) throw new InvalidDataException("Schema 4 install did not return a strict hydrated profile.");
            var reopened = SqliteStateStore.ReadSchema4(path, catalog);
            Check(installed.Commit == commit && installed.Generation == generation && installed.LoadedProfile.revision == source.revision,
                Path.GetFileName(path) + " preserves old commit, generation and profile revision");
            Check(Equal(Canonical(source), Canonical(installed.LoadedProfile)) && Equal(Canonical(source), Canonical(reopened.LoadedProfile)),
                Path.GetFileName(path) + " runtime typed canonical state matches after installation and strict reopen");
            using (var db = new SqliteNative(path, true))
                Check(db.Scalar("PRAGMA user_version") == "4" && db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == commit.ToString(CultureInfo.InvariantCulture),
                    Path.GetFileName(path) + " is schema 4 without changing commit metadata");
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !Environment.GetCommandLineArgs().Contains("-batchmode"))
                throw new InvalidOperationException("Run S07 schema4 installation checks in an isolated batch Editor outside play mode.");
            var args = Environment.GetCommandLineArgs();
            string run = ReadArg(args, "--draglab-s07-install-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Invalid diagnostic run name.");
            string fixtures = Path.GetFullPath(ReadArg(args, "--draglab-s07-v3-fixtures"));
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07INSTALL", run));
            Directory.CreateDirectory(root);
            string result = Path.Combine(root, "schema4-install-checks.txt");
            if (File.Exists(result) || Cases.Any(name => File.Exists(Path.Combine(root, name + "-installed.sqlite3"))))
                throw new IOException("Use a new isolated installation run directory.");
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            count = 0;
            try
            {
                string ddlPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql"));
                string ddl = File.ReadAllText(ddlPath, Utf8);
                var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(v => v.spec));
                foreach (string name in Cases)
                {
                    string original = Path.Combine(fixtures, name, "fixture", "save-slot-1.sqlite3");
                    if (!File.Exists(original)) throw new FileNotFoundException("Required accepted S07 schema3 fixture is missing.", original);
                    string sourceHash = FileHash(original);
                    string file = Path.Combine(root, name + "-installed.sqlite3");
                    CopyDatabase(original, file);
                    using (var db = new SqliteNative(file))
                    using (var add = db.Prepare("INSERT INTO pending_checkpoints(run_id,payload) VALUES(?,?)"))
                        add.Execute(PendingRun, PendingPayload);
                    var source = SqliteStateStore.ReadState(file, materializeLoaded: state => MaterializeV3(state, catalog));
                    var expected = Canonical(source.LoadedProfile);
                    long oldCommit = source.Commit, oldGeneration = source.Generation, oldRevision = source.LoadedProfile.revision;
                    File.Copy(file, file + ".schema3-copy", true);
                    SqliteStateStore.Invalidate();
                    var installed = SqliteStateStore.InstallSchema4(file, ddl, catalog);
                    Check(installed.LoadedProfile.revision == oldRevision, name + " strict migration materialized profile");
                    ValidateInstalled(file, source.LoadedProfile, installed, catalog, oldCommit, oldGeneration);
                    using (var db = new SqliteNative(file, true))
                        Check(db.Scalar("SELECT payload FROM pending_checkpoints WHERE run_id=?", PendingRun) == PendingPayload,
                            name + " pending checkpoint payload is preserved byte-for-byte");
                    Check(Logical(file + ".schema-3.bak") == Logical(file + ".schema3-copy"), name + " exact original schema3 rows and migration history are preserved in the backup");
                    ValidateRetainedRows(file, file + ".schema-3.bak");
                    Check(FileHash(original) == sourceHash, name + " accepted source fixture bytes are unchanged");
                    Check(Equal(expected, Canonical(SqliteStateStore.ReadSchema4(file, catalog).LoadedProfile)), name + " schema4 replay matches original typed state");
                }

                // SQLite can reuse bytes on already-free pages during a rolled-back write.
                // Compare all logical rows and verify recovery files are closed after rollback.
                string baseFile = Path.Combine(fixtures, Cases[0], "fixture", "save-slot-1.sqlite3");
                string[] hooks = { "migration:4:backup-verified", "migration:4:source-verified", "migration:4", "migration:4:backfilled", "migration:4:legacy-stripped", "migration:4:integrity-ready", "migration:4:validated", "migration:4:before-commit" };
                foreach (string hook in hooks)
                {
                    string path = Path.Combine(root, "rollback-" + hook.Replace(':', '-') + ".sqlite3");
                    CopyDatabase(baseFile, path);
                    SetJournalMode(path, "delete");
                    string beforeFiles = Files(path), beforeLogical = Logical(path);
                    string message = "S07 rollback injection " + hook;
                    SqliteStateStore.FailureInjection = stage => { if (stage == hook) throw new IOException(message); };
                    bool refused = false;
                    try { SqliteStateStore.InstallSchema4(path, ddl, catalog); }
                    catch (IOException error) when (error.Message == message) { refused = true; }
                    finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                    Check(refused && Logical(path) == beforeLogical && Logical(path + ".schema-3.bak") == beforeLogical,
                        hook + " rollback restores exact schema, rows and versions, and keeps the verified backup");
                    using (var db = new SqliteNative(path, true))
                        Check(db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0 &&
                            !File.Exists(path + "-journal") && !File.Exists(path + "-wal"),
                            hook + " rollback leaves an intact reusable database with a closed journal");
                    if (hook == "migration:4:backup-verified" || hook == "migration:4:source-verified")
                        Check(Files(path) == beforeFiles, hook + " before the first write also preserves source bytes");
                }

                string concurrent = Path.Combine(root, "source-changed-after-backup.sqlite3");
                CopyDatabase(baseFile, concurrent);
                SetJournalMode(concurrent, "wal");
                bool writerCommitted = false;
                string concurrentFingerprint = null;
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage != "migration:4:backup-verified") return;
                    using (var writer = new SqliteNative(concurrent))
                    {
                        using (var add = writer.Prepare("INSERT INTO pending_checkpoints(run_id,payload) VALUES(?,?)"))
                            add.Execute(PendingRun, PendingPayload);
                    }
                    writerCommitted = true;
                    concurrentFingerprint = Logical(concurrent);
                };
                bool concurrentRejected = false;
                try { SqliteStateStore.InstallSchema4(concurrent, ddl, catalog); }
                catch (InvalidDataException) { concurrentRejected = true; }
                finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                using (var db = new SqliteNative(concurrent, true))
                    Check(writerCommitted && concurrentRejected && db.Scalar("PRAGMA user_version") == "3" &&
                        db.Scalar("SELECT payload FROM pending_checkpoints WHERE run_id=?", PendingRun) == PendingPayload &&
                        Logical(concurrent) == concurrentFingerprint,
                        "source checkpoint changed after verified backup is detected and the concurrent commit remains");

                string refreshed = Path.Combine(root, "source-and-backup-refreshed.sqlite3");
                CopyDatabase(baseFile, refreshed);
                int nextBalance = 0;
                long nextCommit = 0;
                float nextHealth = 0;
                string changedPart = null;
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage != "migration:4:backup-verified") return;
                    SqliteStateStore.Invalidate();
                    var source = SqliteStateStore.ReadState(refreshed, materializeLoaded: state => MaterializeV3(state, catalog));
                    source.LoadedProfile.cash += 7;
                    nextBalance = source.LoadedProfile.cash;
                    var part = source.LoadedProfile.parts[0];
                    changedPart = part.instanceId;
                    nextHealth = part.condition.health > 0.5f ? 0.5f : 0.75f;
                    part.condition.health = nextHealth;
                    var snapshot = SqliteStateStore.Capture(source.LoadedProfile);
                    SqliteStateStore.WriteLegacy(refreshed, snapshot);
                    nextCommit = snapshot.committed;
                    SqliteStateStore.PrepareSchema3MigrationBackup(refreshed, state => MaterializeV3(state, catalog));
                };
                SqliteStateLoadResult refreshedResult;
                try { refreshedResult = SqliteStateStore.InstallSchema4(refreshed, ddl, catalog); }
                finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                Check(nextCommit > 0 && refreshedResult.Commit == nextCommit && refreshedResult.LoadedProfile.cash == nextBalance &&
                    refreshedResult.LoadedProfile.parts.Single(part => part.instanceId == changedPart).condition.health == nextHealth,
                    "after a valid wallet and wear write refreshes source and backup, backfill uses the authenticated locked profile");
                ValidateRetainedRows(refreshed, refreshed + ".schema-3.bak");

                string empty = Path.Combine(root, "empty-schema3.sqlite3");
                SqliteStateStore.Migrate(empty);
                var emptyInstalled = SqliteStateStore.InstallSchema4(empty, ddl, catalog);
                Check(emptyInstalled != null && emptyInstalled.LoadedProfile == null, "empty v3 bootstrap migrates without inventing a populated profile");
                using (var db = new SqliteNative(empty, true)) Check(db.Scalar("PRAGMA user_version") == "4", "empty v3 bootstrap reaches schema 4");

                string mismatch = Path.Combine(root, "ddl-mismatch.sqlite3");
                CopyDatabase(baseFile, mismatch);
                SetJournalMode(mismatch, "delete");
                string mismatchFiles = Files(mismatch), mismatchLogical = Logical(mismatch);
                Reject<InvalidDataException>(() => SqliteStateStore.InstallSchema4(mismatch, ddl + "\n-- altered\n", catalog), "DDL checksum mismatch is rejected");
                Check(Files(mismatch) == mismatchFiles && Logical(mismatch) == mismatchLogical, "DDL mismatch does not modify v3 source");

                // Strict v4 reopen must reject independently tampered data, integrity and missing-row cases.
                string valid = Path.Combine(root, Cases[0] + "-installed.sqlite3");
                string[] corruptSql = {
                    "UPDATE part_hardware SET definition_id='tampered/part' WHERE part_id=(SELECT part_id FROM part_hardware LIMIT 1)",
                    "UPDATE record_integrity SET row_hash_hex=printf('%064d',0) WHERE family=(SELECT family FROM record_integrity ORDER BY family,record_key LIMIT 1) AND record_key=(SELECT record_key FROM record_integrity ORDER BY family,record_key LIMIT 1)",
                    "DELETE FROM part_conditions WHERE part_id=(SELECT part_id FROM part_conditions LIMIT 1)",
                    "DELETE FROM state_meta WHERE name='commit_id'",
                    "UPDATE state_meta SET value='00' WHERE name='reset_generation'"
                };
                string[] labels = { "typed row corruption", "integrity hash corruption", "missing required typed row",
                    "missing populated commit fence", "noncanonical reset generation" };
                for (int i = 0; i < corruptSql.Length; i++)
                {
                    string bad = Path.Combine(root, "corrupt-" + i.ToString(CultureInfo.InvariantCulture) + ".sqlite3");
                    CopyDatabase(valid, bad);
                    using (var db = new SqliteNative(bad)) db.Exec(corruptSql[i]);
                    Reject<InvalidDataException>(() => SqliteStateStore.ReadSchema4(bad, catalog), labels[i] + " is rejected by strict reopen");
                }
                string stale = Path.Combine(root, "stale-reset-floor.sqlite3");
                CopyDatabase(baseFile, stale);
                SetJournalMode(stale, "delete");
                long generation;
                using (var db = new SqliteNative(stale, true)) generation = long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name='reset_generation'"), CultureInfo.InvariantCulture);
                File.WriteAllText(stale + ".reset-generation", checked(generation + 1).ToString(CultureInfo.InvariantCulture), Utf8);
                string staleFiles = Files(stale), staleLogical = Logical(stale);
                Reject<NotSupportedException>(() => SqliteStateStore.InstallSchema4(stale, ddl, catalog), "stale reset floor is rejected");
                Check(Files(stale) == staleFiles && Logical(stale) == staleLogical, "stale reset floor leaves source rows and bytes untouched");

                string newerReset = Path.Combine(root, "newer-reset-before-commit.sqlite3");
                CopyDatabase(baseFile, newerReset);
                SetJournalMode(newerReset, "delete");
                string originalResetState = Logical(newerReset);
                string floor = checked(generation + 1).ToString(CultureInfo.InvariantCulture);
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "migration:4:before-commit")
                        File.WriteAllText(newerReset + ".reset-generation", floor, Utf8);
                };
                try
                {
                    Reject<NotSupportedException>(() => SqliteStateStore.InstallSchema4(newerReset, ddl, catalog),
                        "a newly published reset floor fences the write at commit");
                }
                finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                Check(Logical(newerReset) == originalResetState && File.ReadAllText(newerReset + ".reset-generation", Utf8) == floor,
                    "late reset floor leaves the original database and newer marker intact");

                string triggered = Path.Combine(root, "unapproved-trigger.sqlite3");
                CopyDatabase(baseFile, triggered);
                SetJournalMode(triggered, "delete");
                using (var db = new SqliteNative(triggered))
                {
                    using (var add = db.Prepare("INSERT INTO pending_checkpoints(run_id,payload) VALUES(?,?)"))
                        add.Execute(PendingRun, PendingPayload);
                    db.Exec("CREATE TRIGGER lose_checkpoint AFTER DELETE ON state_records BEGIN DELETE FROM pending_checkpoints; END");
                }
                string triggerFingerprint = Logical(triggered);
                Reject<InvalidDataException>(() => SqliteStateStore.InstallSchema4(triggered, ddl, catalog), "legacy trigger could alter pending checkpoints and blocks migration");
                Check(Logical(triggered) == triggerFingerprint && !File.Exists(triggered + ".schema-3.bak"),
                    "unapproved trigger leaves the original schema and pending checkpoint untouched");

                SqliteStateStore.DrainBackups();
                string pass = "S07 schema4 installation RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(pass);
                Debug.Log(pass);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 schema4 installation RESULT FAIL");
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                SqliteStateStore.DrainBackups();
                File.WriteAllText(result, report.ToString(), Utf8);
            }
        }
    }
}
#endif
