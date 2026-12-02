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
    /// <summary>Isolated S07 checks for exact, non-mutating schema 3 migration backups.</summary>
    public static class Schema3MigrationBackupChecks
    {
        static string root;
        static int passed;
        static readonly StringBuilder report = new StringBuilder();

        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("S07 schema 3 backup check failed: " + name);
            passed++;
            report.AppendLine("PASS " + name);
        }

        static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        static string FileHash(string path)
        {
            if (!File.Exists(path)) return "absent";
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static string FilesFingerprint(string path)
            => string.Join("|", new[] { "", "-wal", "-shm", "-journal" }.Select(s => s + ":" + FileHash(path + s)));

        static string DurableWalFingerprint(string path)
        {
            // A read-only WAL connection can create an empty -wal file and update
            // read marks in -shm without modifying the database or any durable WAL frames.
            var wal = new FileInfo(path + "-wal");
            return FileHash(path) + "|" + (wal.Exists && wal.Length != 0 ? FileHash(wal.FullName) : "empty") +
                "|" + FileHash(path + "-journal");
        }

        static string LogicalFingerprint(string path)
        {
            using (var db = new SqliteNative(path, true))
            {
                var text = new StringBuilder();
                foreach (var table in db.Query("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"))
                {
                    string name = table[0];
                    string quoted = "\"" + name.Replace("\"", "\"\"") + "\"";
                    text.Append(name).Append('\n');
                    foreach (var row in db.Query("SELECT * FROM " + quoted).Select(r => string.Join("\u001f", r.Select(v => v ?? "<null>"))).OrderBy(v => v, StringComparer.Ordinal))
                        text.Append(row).Append('\n');
                }
                return Hash(Encoding.UTF8.GetBytes(text.ToString()));
            }
        }

        static string Root(string run)
        {
            if (string.IsNullOrWhiteSpace(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || run.Contains("..") || run.Contains("/") || run.Contains("\\"))
                throw new ArgumentException("Run name must be a simple diagnostic name.", nameof(run));
            return Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07V3BACKUP", run));
        }

        static string RunName(string[] args)
        {
            int index = Array.IndexOf(args, "--draglab-s07-v3-backup-run");
            if (index < 0 || index + 1 >= args.Length) throw new InvalidOperationException("Pass --draglab-s07-v3-backup-run diagnostic-name.");
            return args[index + 1];
        }

        static MechanicalCatalog Catalog()
            => new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(v => v.spec));

        static PlayerProfile AuthoredProfile(MechanicalCatalog catalog, VehicleDefinition vehicle)
        {
            var profile = PlayerProfile.New(DateTime.UtcNow.Ticks);
            profile.SelectedCar.vehicleId = profile.selectedVehicleId = vehicle.spec.id;
            profile.catalog = catalog;
            MechanicsOwnership.Ensure(profile, catalog);
            profile.cash = 456789;
            profile.revision = 23;
            profile.lastEconomyUtcTicks = DateTime.UtcNow.Ticks;
            profile.SelectedCar.fluids.oilLitres = 0.8125;
            profile.SelectedCar.fluids.coolantLitres = 1.3125;
            if (MechanicsOwnership.Validate(profile, catalog) != null)
                throw new InvalidDataException("Authored schema 3 backup profile failed ownership validation.");
            return profile;
        }

        static PlayerProfile ValidateTyped(SqliteStateLoadResult state, MechanicalCatalog catalog)
        {
            if (state == null || state.TypedData == null) throw new InvalidDataException("Missing typed schema 3 snapshot.");
            var profile = JsonUtility.FromJson<PlayerProfile>(state.LegacyJson);
            if (profile == null) throw new InvalidDataException("Legacy projection could not be decoded.");
            profile.catalog = catalog;
            profile.storageCommit = state.Commit;
            state.TypedData.ApplyTo(profile);
            LegacyProfileDecoder.ValidateLoadedV12(profile, catalog);
            return profile;
        }

        static void CopyDatabase(string source, string target)
        {
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" }) if (File.Exists(target + suffix)) File.Delete(target + suffix);
            using (var db = new SqliteNative(source, true)) db.Backup(target);
        }

        static string Checkpoint(string path, string id)
        {
            using (var db = new SqliteNative(path, true)) return db.Scalar("SELECT payload FROM pending_checkpoints WHERE run_id=?", id);
        }

        static string[] PreservedBackupFiles(string backup)
            => Directory.GetFiles(root, Path.GetFileName(backup) + ".unverified-*").OrderBy(p => p, StringComparer.Ordinal).ToArray();

        public static void RunStandalone()
        {
            var args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("S07 checks run only in an isolated Unity batch Editor outside play mode.");
            root = Root(RunName(args));
            Directory.CreateDirectory(root);
            if (File.Exists(Path.Combine(root, "populated-schema3-source.sqlite3")) ||
                File.Exists(Path.Combine(root, "schema3-backup-checks.txt")))
                throw new InvalidOperationException("Refusing to overwrite existing S07 fixture or report in: " + root);
            var catalog = Catalog();
            var vehicles = Resources.LoadAll<VehicleDefinition>("Data/Vehicles");
            if (vehicles == null || vehicles.Length == 0) throw new InvalidDataException("No authored vehicle definitions are available.");
            string source = Path.Combine(root, "populated-schema3-source.sqlite3");
            try
            {
                var expected = AuthoredProfile(catalog, vehicles[0]);
                var written = SqliteStateStore.Capture(expected);
                SqliteStateStore.Write(source, written);
                expected.storageCommit = written.committed;
                using (var db = new SqliteNative(source))
                    if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete") throw new IOException("Could not open DELETE-mode fixture.");
                string populatedSourceFiles = FilesFingerprint(source);
                var populated = SqliteStateStore.PrepareSchema3MigrationBackup(source, state => ValidateTyped(state, catalog));
                Check(populated != null && populated.LoadedProfile.cash == expected.cash &&
                    LogicalFingerprint(source + ".schema-3.bak") == LogicalFingerprint(source),
                    "populated authored schema-3 source creates exact backup with typed profile validation");
                Check(FilesFingerprint(source) == populatedSourceFiles,
                    "successful populated backup preparation leaves source bytes and sidecars unchanged without a writer");
                string walSource = Path.Combine(root, "held-wal-source.sqlite3");
                CopyDatabase(source, walSource);
                using (var db = new SqliteNative(walSource))
                    if (db.Scalar("PRAGMA journal_mode=WAL") != "wal") throw new IOException("Could not open WAL-mode fixture.");
                SqliteStateStore.WriteCheckpoint(walSource, "s07-held-snapshot", "{\"tick\":17,\"phase\":\"before-callback\"}");
                SqliteStateStore.Invalidate();
                string beforeFingerprint = LogicalFingerprint(walSource);
                string backup = walSource + ".schema-3.bak";
                if (File.Exists(backup)) File.Delete(backup);

                bool callbackRan = false;
                string sourceFilesAfterConcurrentCommit = null;
                var prepared = SqliteStateStore.PrepareSchema3MigrationBackup(walSource, state =>
                {
                    var profile = ValidateTyped(state, catalog);
                    if (profile.cash != expected.cash || profile.revision != expected.revision ||
                        profile.SelectedCar.fluids.oilLitres != expected.SelectedCar.fluids.oilLitres)
                        throw new InvalidDataException("Typed callback did not receive the authored source values.");
                    // A second WAL connection commits after the validated read view exists.
                    using (var writer = new SqliteNative(walSource))
                    using (var update = writer.Prepare("UPDATE pending_checkpoints SET payload=? WHERE run_id=?"))
                        update.Execute("{\"tick\":18,\"phase\":\"after-callback\"}", "s07-held-snapshot");
                    sourceFilesAfterConcurrentCommit = DurableWalFingerprint(walSource);
                    callbackRan = true;
                    return profile;
                });
                Check(callbackRan, "typed authored-profile validator ran");
                Check(prepared != null && prepared.LoadedProfile != null && prepared.LoadedProfile.cash == expected.cash,
                    "prepared snapshot returns the validated typed profile");
                Check(File.Exists(backup) && LogicalFingerprint(backup) == beforeFingerprint,
                    "schema-3 backup preserves exact authenticated pre-callback logical state");
                Check(Checkpoint(backup, "s07-held-snapshot") == "{\"tick\":17,\"phase\":\"before-callback\"}" &&
                    Checkpoint(walSource, "s07-held-snapshot") == "{\"tick\":18,\"phase\":\"after-callback\"}",
                    "held WAL read snapshot is backed up while concurrent committed source write remains isolated");
                Check(DurableWalFingerprint(walSource) == sourceFilesAfterConcurrentCommit,
                    "successful backup preparation preserves main data and durable frames after the separate WAL commit");
                Check(prepared.Commit == expected.storageCommit && prepared.TypedData.Economy.Cash == expected.cash,
                    "backup snapshot retains commit and typed economy fences");

                string empty = Path.Combine(root, "empty-schema3-bootstrap.sqlite3");
                SqliteStateStore.Migrate(empty);
                bool emptyCallback = false;
                var emptyResult = SqliteStateStore.PrepareSchema3MigrationBackup(empty, state =>
                {
                    emptyCallback = true;
                    if (state == null || state.TypedData.Economy != null || state.TypedData.Fluids.Length != 0)
                        throw new InvalidDataException("Empty schema 3 bootstrap contains partial typed profile data.");
                    return null;
                });
                Check(!emptyCallback && emptyResult != null && emptyResult.LoadedProfile == null &&
                    LogicalFingerprint(empty + ".schema-3.bak") == LogicalFingerprint(empty),
                    "real empty schema-3 bootstrap skips profile validation and creates an exact verified backup");

                byte[] firstSnapshotBytes = File.ReadAllBytes(backup);
                string sourceBeforeRefresh = DurableWalFingerprint(walSource);
                var refreshed = SqliteStateStore.PrepareSchema3MigrationBackup(walSource, state => ValidateTyped(state, catalog));
                Check(refreshed != null && Checkpoint(backup, "s07-held-snapshot") == "{\"tick\":18,\"phase\":\"after-callback\"}",
                    "changed source WAL snapshot refreshes the prior authenticated backup");
                Check(DurableWalFingerprint(walSource) == sourceBeforeRefresh,
                    "backup refresh reads committed WAL contents without changing main data or durable frames");
                byte[] verifiedBytes = File.ReadAllBytes(backup);
                string sourceBeforeReuse = DurableWalFingerprint(walSource);
                var reused = SqliteStateStore.PrepareSchema3MigrationBackup(walSource, state => ValidateTyped(state, catalog));
                Check(reused != null && File.ReadAllBytes(backup).SequenceEqual(verifiedBytes), "equal verified backup is reused");
                Check(DurableWalFingerprint(walSource) == sourceBeforeReuse, "equal backup reuse leaves main data and durable frames unchanged");
                var refreshedArchives = PreservedBackupFiles(backup);
                string firstSnapshotArchive = refreshedArchives.FirstOrDefault(path => FileHash(path) == Hash(firstSnapshotBytes));
                Check(firstSnapshotArchive != null && Checkpoint(firstSnapshotArchive, "s07-held-snapshot") == "{\"tick\":17,\"phase\":\"before-callback\"}",
                    "replaced pre-callback backup is retained byte-for-byte as an unverified archive");

                string[] rejected =
                {
                    "UPDATE record_integrity SET row_hash_hex=printf('%064d',0) WHERE family=(SELECT family FROM record_integrity ORDER BY family,record_key LIMIT 1) AND record_key=(SELECT record_key FROM record_integrity ORDER BY family,record_key LIMIT 1)",
                    "UPDATE state_meta SET value='bad' WHERE name='records_digest'",
                    "UPDATE profile_economy SET cash=cash+1",
                    "UPDATE state_meta SET value='-1' WHERE name='ledger_revision'",
                    "UPDATE owners SET definition_id='tampered/owner' WHERE kind='car'"
                };
                string[] labels = { "keyed record hash tamper", "aggregate digest tamper", "economy projection tamper", "ledger fence tamper", "ownership projection alignment tamper" };
                for (int i = 0; i < rejected.Length; i++)
                {
                    string bad = Path.Combine(root, "rejected-" + i.ToString(CultureInfo.InvariantCulture) + ".sqlite3");
                    CopyDatabase(source, bad);
                    using (var db = new SqliteNative(bad)) db.Exec(rejected[i]);
                    string bytes = FilesFingerprint(bad), logical = LogicalFingerprint(bad);
                    bool refused = false;
                    try { SqliteStateStore.PrepareSchema3MigrationBackup(bad, state => ValidateTyped(state, catalog)); }
                    catch (Exception) { refused = true; }
                    Check(refused && FilesFingerprint(bad) == bytes && LogicalFingerprint(bad) == logical,
                        labels[i] + " is rejected without changing source bytes or sidecars");
                }

                string[] identityTampering = { "PRAGMA application_id=12345", "UPDATE schema_migrations SET checksum='bad' WHERE version=3" };
                string[] identityLabels = { "wrong application guard", "schema 3 migration history checksum" };
                for (int i = 0; i < identityTampering.Length; i++)
                {
                    string bad = Path.Combine(root, "identity-rejected-" + i.ToString(CultureInfo.InvariantCulture) + ".sqlite3");
                    CopyDatabase(source, bad);
                    using (var db = new SqliteNative(bad)) db.Exec(identityTampering[i]);
                    string bytes = FilesFingerprint(bad), logical = LogicalFingerprint(bad);
                    bool refused = false;
                    try { SqliteStateStore.PrepareSchema3MigrationBackup(bad, state => ValidateTyped(state, catalog)); }
                    catch (Exception) { refused = true; }
                    Check(refused && FilesFingerprint(bad) == bytes && LogicalFingerprint(bad) == logical,
                        identityLabels[i] + " is rejected without rewriting source bytes");
                }

                string belowResetFloor = Path.Combine(root, "below-reset-floor.sqlite3");
                CopyDatabase(source, belowResetFloor);
                long currentGeneration;
                using (var db = new SqliteNative(belowResetFloor, true))
                    currentGeneration = long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name='reset_generation'"), CultureInfo.InvariantCulture);
                File.WriteAllText(belowResetFloor + ".reset-generation", checked(currentGeneration + 1).ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
                string floorBytes = FilesFingerprint(belowResetFloor), floorLogical = LogicalFingerprint(belowResetFloor);
                bool floorRejected = false;
                try { SqliteStateStore.PrepareSchema3MigrationBackup(belowResetFloor, state => ValidateTyped(state, catalog)); }
                catch (NotSupportedException) { floorRejected = true; }
                Check(floorRejected && FilesFingerprint(belowResetFloor) == floorBytes && LogicalFingerprint(belowResetFloor) == floorLogical &&
                    !File.Exists(belowResetFloor + ".schema-3.bak"), "committed reset floor rejects older source without modifying source or creating a backup");

                string resetDuringRead = Path.Combine(root, "reset-during-read.sqlite3");
                CopyDatabase(walSource, resetDuringRead);
                string intentPath = resetDuringRead + ".reset-intent";
                string stagedReset = null;
                bool resetRejected = false;
                try
                {
                    SqliteStateStore.PrepareSchema3MigrationBackup(resetDuringRead, state =>
                    {
                        var profile = ValidateTyped(state, catalog);
                        stagedReset = checked(state.Generation + 1).ToString(CultureInfo.InvariantCulture) + "|" +
                            state.Commit.ToString(CultureInfo.InvariantCulture);
                        File.WriteAllText(intentPath, stagedReset, new UTF8Encoding(false));
                        return profile;
                    });
                }
                catch (NotSupportedException) { resetRejected = true; }
                Check(resetRejected && stagedReset != null && File.ReadAllText(intentPath, Encoding.UTF8) == stagedReset &&
                    !File.Exists(resetDuringRead + ".schema-3.bak"),
                    "newer reset intent staged during validation rejects the pinned view and preserves the exact recovery marker");

                string unexpectedTable = Path.Combine(root, "unknown-schema-table.sqlite3");
                CopyDatabase(source, unexpectedTable);
                using (var db = new SqliteNative(unexpectedTable)) db.Exec("CREATE TABLE sqliteXunexpected(id INTEGER PRIMARY KEY)");
                bool tableRejected = false;
                try { SqliteStateStore.PrepareSchema3MigrationBackup(unexpectedTable, state => ValidateTyped(state, catalog)); }
                catch (InvalidDataException) { tableRejected = true; }
                Check(tableRejected && !File.Exists(unexpectedTable + ".schema-3.bak"),
                    "unexpected table with SQLite-like prefix rejects instead of being omitted from comparison");

                string validatorFailure = Path.Combine(root, "validator-rejection.sqlite3");
                CopyDatabase(source, validatorFailure);
                string validatorBytes = FilesFingerprint(validatorFailure);
                bool validatorRefused = false;
                try { SqliteStateStore.PrepareSchema3MigrationBackup(validatorFailure, _ => throw new InvalidDataException("intentional validator rejection")); }
                catch (InvalidDataException) { validatorRefused = true; }
                Check(validatorRefused && FilesFingerprint(validatorFailure) == validatorBytes,
                    "profile validator rejection preserves source bytes and sidecars");

                string stale = Path.Combine(root, "stale-backup.sqlite3");
                CopyDatabase(source, stale);
                string staleBackup = stale + ".schema-3.bak";
                CopyDatabase(stale, staleBackup);
                using (var db = new SqliteNative(staleBackup))
                using (var add = db.Prepare("INSERT INTO pending_checkpoints(run_id,payload) VALUES(?,?)"))
                    add.Execute("s07-stale-backup-marker", "\"stale\"");
                string staleBytes = FileHash(staleBackup);
                string staleSidecars = string.Join("|", new[] { "-wal", "-shm", "-journal" }.Select(suffix => FileHash(staleBackup + suffix)));
                var staleResult = SqliteStateStore.PrepareSchema3MigrationBackup(stale, state => ValidateTyped(state, catalog));
                var staleArchive = PreservedBackupFiles(staleBackup);
                Check(staleResult != null && LogicalFingerprint(staleBackup) == LogicalFingerprint(stale),
                    "stale schema-3 backup is replaced with exact source copy");
                string staleMainArchive = staleArchive.FirstOrDefault(path => FileHash(path) == staleBytes);
                Check(staleMainArchive != null && string.Join("|", new[] { "-wal", "-shm", "-journal" }.Select(suffix => FileHash(staleMainArchive + suffix))) == staleSidecars,
                    "stale schema-3 main and ordered sidecars are preserved byte-for-byte under the unverified name");

                string corrupt = Path.Combine(root, "corrupt-backup.sqlite3");
                CopyDatabase(source, corrupt);
                File.WriteAllBytes(corrupt + ".schema-3.bak", Encoding.UTF8.GetBytes("corrupt-backup-marker"));
                File.WriteAllBytes(corrupt + ".schema-3.bak-wal", Encoding.UTF8.GetBytes("corrupt WAL evidence"));
                File.WriteAllBytes(corrupt + ".schema-3.bak-shm", Encoding.UTF8.GetBytes("corrupt SHM evidence"));
                string corruptBytes = FilesFingerprint(corrupt + ".schema-3.bak");
                SqliteStateStore.PrepareSchema3MigrationBackup(corrupt, state => ValidateTyped(state, catalog));
                var corruptArchive = PreservedBackupFiles(corrupt + ".schema-3.bak");
                Check(LogicalFingerprint(corrupt + ".schema-3.bak") == LogicalFingerprint(corrupt) &&
                    corruptArchive.Length == 3 && FilesFingerprint(corruptArchive[0]) == corruptBytes,
                    "corrupt schema-3 backup and actual sidecars are preserved under the unverified name before verified replacement");

                int acceptedIndex = Array.IndexOf(args, "--draglab-s07-source-fixture");
                if (acceptedIndex >= 0)
                {
                    if (acceptedIndex + 1 >= args.Length) throw new ArgumentException("An explicit S06 source fixture path is required.");
                    string accepted = Path.GetFullPath(args[acceptedIndex + 1]);
                    string acceptedCopy = Path.Combine(root, "accepted-s06.sqlite3");
                    string acceptedBefore = FileHash(accepted);
                    CopyDatabase(accepted, acceptedCopy);
                    var acceptedResult = SqliteStateStore.PrepareSchema3MigrationBackup(acceptedCopy, state => ValidateTyped(state, catalog));
                    using (var copy = new SqliteNative(acceptedCopy + ".schema-3.bak", true))
                        Check(acceptedResult.Commit == 5 && acceptedResult.LoadedProfile != null &&
                            copy.Scalar("SELECT count(*) FROM operation_receipts") == "3" &&
                            copy.Scalar("SELECT count(*) FROM fluid_refill_results") == "3" &&
                            copy.Scalar("SELECT count(*) FROM economy_receipts") == "3" &&
                            LogicalFingerprint(acceptedCopy + ".schema-3.bak") == LogicalFingerprint(acceptedCopy) &&
                            FileHash(accepted) == acceptedBefore,
                            "accepted S06 Windows save preserves actual refill operations, results, linked economy, and source bytes");
                }

                report.Insert(0, "S07 schema 3 migration backup checks\npopulatedFixture=" + source + "\nwalControlFixture=" + walSource + "\nbackup=" + backup + "\n");
                report.AppendLine("RESULT PASS checks=" + passed.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(Path.Combine(root, "schema3-backup-checks.txt"), report.ToString(), new UTF8Encoding(false));
                Debug.Log("S07 schema3 backup RESULT PASS count=" + passed.ToString(CultureInfo.InvariantCulture) + " path=" + root);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT FAIL after=" + passed.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                File.WriteAllText(Path.Combine(root, "schema3-backup-checks.txt"), report.ToString(), new UTF8Encoding(false));
                throw;
            }
            finally
            {
                SqliteStateStore.Invalidate();
            }
        }
    }
}
#endif
