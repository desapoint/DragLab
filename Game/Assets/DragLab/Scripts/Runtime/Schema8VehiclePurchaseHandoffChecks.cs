#if UNITY_EDITOR
using System;
using System.Globalization;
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
    /// <summary>Focused proof of the opt-in selected schema-8 in-place handoff.</summary>
    public static class Schema8VehiclePurchaseHandoffChecks
    {
        const string RunFlag = "--draglab-s10c-schema8-handoff-run";
        const string PredecessorFlag = "--draglab-s10c-schema8-handoff-predecessor";
        const string HotSourceFlag = "--draglab-s10c-schema8-handoff-hot-source";
        const string RunPrefix = "schema8-handoff-";
        const string HandoffSuffix = ".schema-8-handoff";
        const string CandidateSuffix = ".schema-8-candidate";
        const string AuthoritySuffix = ".schema-8-authority";
        const string ArchiveSuffix = ".schema-7.bak";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static StringBuilder report;
        static int checks;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S10c schema-8 handoff: " + label);
            checks++;
            report.AppendLine("PASS " + label);
        }

        static void Reject(Action action, string reason, string label)
        {
            try { action(); }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is NotSupportedException || error is InvalidOperationException)
            {
                for (var cause = error; cause != null; cause = cause.InnerException)
                    if (cause.Message.IndexOf(reason, StringComparison.OrdinalIgnoreCase) >= 0)
                    { Check(true, label + " is rejected with its authority guard"); return; }
                throw new InvalidDataException(label + " was rejected for the wrong reason.", error);
            }
            throw new InvalidDataException("Expected schema-8 handoff guard: " + label);
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Schema-8 handoff checks require an Editor batch outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            string run = Argument(args, RunFlag);
            string predecessor = Argument(args, PredecessorFlag);
            if (!run.StartsWith(RunPrefix, StringComparison.Ordinal) || run.Length <= RunPrefix.Length ||
                run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a named disposable run with " + RunFlag + ".");
            if (!File.Exists(predecessor)) throw new ArgumentException("Provide the exact schema-7 predecessor with " + PredecessorFlag + ".");
            var wal = new FileInfo(predecessor + "-wal");
            if (wal.Exists && wal.Length != 0) throw new IOException("The schema-7 predecessor must have no pending WAL data.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string output = Path.GetFullPath(Path.Combine(root, "reports/save-refactor/S10C", run));
            string reportRoot = Path.GetFullPath(Path.Combine(root, "reports/save-refactor/S10C"));
            if (!output.StartsWith(reportRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Handoff output escaped its report root.");
            if (Directory.Exists(output)) throw new IOException("Use a new run name to retain prior handoff evidence.");
            Directory.CreateDirectory(output);
            report = new StringBuilder(); checks = 0;
            string sourceHash = HashFile(predecessor);
            try
            {
                report.AppendLine("S10C_SCHEMA8_VEHICLE_PURCHASE_HANDOFF_V1");
                report.AppendLine("predecessor=" + Path.GetFullPath(predecessor));
                report.AppendLine("Unity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version);
                SqliteStateStore.PrepareSelectedSchema8();
                var catalog = MechanicsTransactions.Catalog();
                var source = SqliteStateStore.ReadSelectedSchema7(predecessor, catalog);
                Check(source.LoadedProfile != null && source.LoadedProfile.cars.Count > 0,
                    "Pinned source is an authenticated populated schema-7 save");
                Check(source.LoadedProfile.SelectedCar != null && source.LoadedProfile.inventory.market != null,
                    "Source carries selected vehicle and market state");
                using (var db = new SqliteNative(predecessor, true, create: false))
                    Check(db.Scalar("SELECT COUNT(*) FROM pending_checkpoints") == "1" &&
                        db.Scalar("SELECT COUNT(*) FROM operation_receipts") == "1" &&
                        db.Scalar("SELECT COUNT(*) FROM economy_receipts") == "1" &&
                        db.Scalar("SELECT COUNT(*) FROM fluid_refill_results") == "1",
                        "Pinned source contains a real pending checkpoint and paired durable refill receipts");
                CheckInterruptedAtEachHandoffMarker(predecessor, output, catalog, source);
                CheckInstallAndArchive(predecessor, output, catalog, source);
                CheckGuards(predecessor, output, catalog);
                CheckPendingAndResetFences(predecessor, output, catalog, source);
                CheckHotJournalResume(predecessor, Argument(args, HotSourceFlag), output, catalog, source);
                Check(sourceHash == HashFile(predecessor), "Caller-held schema-7 source remains byte-for-byte unchanged");
                report.AppendLine("RESULT PASS checks=" + checks.ToString(CultureInfo.InvariantCulture));
                Debug.Log("Schema-8 selected handoff checks passed: " + output);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT FAIL checks=" + checks.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(Path.Combine(output, "verification.txt"), report.ToString(), Utf8); }
        }

        static void CheckInterruptedAtEachHandoffMarker(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string markedFixture = CasePath(output, "prepared-handoff-fixture");
            CopyDatabase(sourcePath, markedFixture);
            StopAfterMark(markedFixture, catalog);
            foreach (string phase in new[] { "v7-archive-durable", "candidate-durable", "marker-durable",
                "primary:ddl", "primary:legacy-stripped", "primary:integrity-ready", "primary:validated",
                "before-primary-commit", "after-primary-commit", "backup-durable", "before-retire", "authority-durable", "candidate-retired" })
            {
                string path = CasePath(output, "interrupt-" + phase.Replace(':', '-'));
                if (phase == "v7-archive-durable" || phase == "candidate-durable" || phase == "marker-durable")
                    CopyDatabase(sourcePath, path);
                else
                    foreach (string suffix in new[] { "", ArchiveSuffix, HandoffSuffix, CandidateSuffix })
                        File.Copy(markedFixture + suffix, path + suffix);
                var previous = SqliteStateStore.FailureInjection;
                bool reached = false;
                try
                {
                    SqliteStateStore.FailureInjection = step =>
                    {
                        if (step != "selected-schema8:" + phase) return;
                        reached = true;
                        throw new IOException("schema-8 handoff interruption " + phase);
                    };
                    Reject(() => SqliteStateStore.InstallSelectedSchema8(path, catalog),
                        "schema-8 handoff interruption " + phase, "Install interruption at " + phase);
                }
                finally { SqliteStateStore.FailureInjection = previous; }
                Check(reached, "Interruption hook reaches " + phase);
                Check(File.Exists(path + ArchiveSuffix), "Interruption retains schema-7 archive at " + phase);
                var archive = SqliteStateStore.ReadSelectedSchema7(path + ArchiveSuffix, catalog);
                Check(SameIdentity(source, archive) && SameDatabaseRows(sourcePath, path + ArchiveSuffix),
                    "Archive preserves exact predecessor clocks and semantic SQL rows at " + phase);
                SqliteStateStore.InstallSelectedSchema8(path, catalog);
                CheckInstalled(path, catalog, source, "Retry after " + phase);
            }

            string regenerationPath = CasePath(output, "interrupt-candidate-regenerated");
            CopyDatabase(sourcePath, regenerationPath);
            var prior = SqliteStateStore.FailureInjection;
            try
            {
                SqliteStateStore.FailureInjection = step =>
                {
                    if (step == "selected-schema8:after-primary-commit") throw new IOException("stop after schema-8 primary commit");
                };
                Reject(() => SqliteStateStore.InstallSelectedSchema8(regenerationPath, catalog), "stop after schema-8 primary commit",
                    "Install stops after committed primary before candidate retirement");
            }
            finally { SqliteStateStore.FailureInjection = prior; }
            if (File.Exists(regenerationPath + CandidateSuffix)) File.Delete(regenerationPath + CandidateSuffix);
            bool regenerated = false;
            try
            {
                SqliteStateStore.FailureInjection = step => regenerated |= step == "selected-schema8:candidate-regenerated";
                SqliteStateStore.InstallSelectedSchema8(regenerationPath, catalog);
            }
            finally { SqliteStateStore.FailureInjection = prior; }
            Check(regenerated, "Retry regenerates a missing candidate from the committed primary and exact archive");
            CheckInstalled(regenerationPath, catalog, source, "Retry after candidate regeneration");
        }

        static void CheckInstallAndArchive(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string path = CasePath(output, "complete-install");
            CopyDatabase(sourcePath, path);
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            CheckInstalled(path, catalog, source, "Initial schema-8 handoff");
            Check(SameDatabaseRows(sourcePath, path + ArchiveSuffix),
                "Schema-7 archive preserves every predecessor state, receipt, checkpoint, and metadata row");
            string archiveHash = HashFile(path + ArchiveSuffix);
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            CheckInstalled(path, catalog, source, "Idempotent completed handoff");
            Check(HashFile(path + ArchiveSuffix) == archiveHash, "Idempotent retry leaves the canonical archive unchanged");
            Reject(() => SqliteStateStore.LoadSelectedSchema7(path, path + ".bak", catalog, out _),
                "established authority", "Schema-7 routing cannot reopen an established schema-8 primary");
        }

        static void CheckGuards(string sourcePath, string output, MechanicalCatalog catalog)
        {
            foreach (string mode in new[] { "advanced-canonical-backup", "future-canonical-backup", "future-primary" })
            {
                string path = CasePath(output, mode);
                CopyDatabase(sourcePath, path);
                CopyDatabase(sourcePath, path + ".bak");
                if (mode == "advanced-canonical-backup")
                {
                    string advanced = Path.Combine(Path.GetDirectoryName(path), "advanced.sqlite3");
                    CreateSchema7Branch(sourcePath, advanced, catalog, "Advanced handoff backup");
                    CopyDatabase(advanced, path + ".bak");
                }
                if (mode == "future-canonical-backup") MarkFuture(path + ".bak");
                if (mode == "future-primary") MarkFuture(path);
                string primaryHash = HashFile(path), backupHash = HashFile(path + ".bak");
                Reject(() => SqliteStateStore.InstallSelectedSchema8(path, catalog),
                    mode.StartsWith("future", StringComparison.Ordinal) ? "future" : "advanced",
                    "Install refuses " + mode);
                Check(HashFile(path) == primaryHash && HashFile(path + ".bak") == backupHash,
                    mode + " refusal leaves canonical primary and recovery copy unchanged");
            }

            string divergent = CasePath(output, "same-commit-divergent-canonical-backup");
            string branchA = Path.Combine(Path.GetDirectoryName(divergent), "branch-a.sqlite3");
            string branchB = Path.Combine(Path.GetDirectoryName(divergent), "branch-b.sqlite3");
            CreateSchema7Branch(sourcePath, branchA, catalog, "Handoff branch A");
            CreateSchema7Branch(sourcePath, branchB, catalog, "Handoff branch B");
            var branchAIdentity = SqliteStateStore.ReadSelectedSchema7(branchA, catalog);
            var branchBIdentity = SqliteStateStore.ReadSelectedSchema7(branchB, catalog);
            Check(branchAIdentity.Commit == branchBIdentity.Commit && branchAIdentity.Generation == branchBIdentity.Generation &&
                !SameVehicleState(branchAIdentity, branchBIdentity),
                "Synthetic schema-7 branches have divergent authenticated content at the same clocks");
            CopyDatabase(branchA, divergent);
            CopyDatabase(branchB, divergent + ".bak");
            string mainHash = HashFile(divergent), backupHashSameCommit = HashFile(divergent + ".bak");
            Reject(() => SqliteStateStore.InstallSelectedSchema8(divergent, catalog),
                "different recovery copy at the same commit", "Install refuses a divergent canonical backup at the same commit");
            Check(HashFile(divergent) == mainHash && HashFile(divergent + ".bak") == backupHashSameCommit,
                "Same-commit divergent-backup refusal leaves both canonical files unchanged");
        }

        static void CreateSchema7Branch(string sourcePath, string branchPath, MechanicalCatalog catalog, string customName)
        {
            CopyDatabase(sourcePath, branchPath);
            var profile = SqliteStateStore.ReadSelectedSchema7(branchPath, catalog).LoadedProfile;
            profile.SelectedCar.customName = customName;
            profile.revision++;
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null,
                SqliteStateStore.SelectedSchema7Version);
            SqliteStateStore.WriteSelectedSchema4(branchPath, snapshot);
            SqliteStateStore.DrainBackups();
        }

        static void CheckInstalled(string path, MechanicalCatalog catalog, SqliteStateLoadResult source, string label)
        {
            var result = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            Check(SameIdentity(source, result) && SameVehicleState(source, result), label + " preserves clocks and typed vehicle state");
            Check(UserVersion(path) == 8 && File.ReadAllText(path + AuthoritySuffix, Utf8) == "8",
                label + " publishes matching schema version and authority marker");
            using (var primary = new SqliteNative(path, true, create: false))
            using (var backup = new SqliteNative(path + ".bak", true, create: false))
                Check(backup.Scalar("PRAGMA user_version") == "8" &&
                    primary.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") ==
                        backup.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") &&
                    SameRows(primary.Query("SELECT run_id,payload FROM pending_checkpoints ORDER BY run_id"),
                        backup.Query("SELECT run_id,payload FROM pending_checkpoints ORDER BY run_id")) &&
                    !File.Exists(path + HandoffSuffix) && !File.Exists(path + CandidateSuffix),
                    label + " publishes matching backup and retires the handoff artifacts");
            using (var db = new SqliteNative(path, true, create: false))
                Check(db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0,
                    label + " retains SQLite integrity and ownership constraints");
        }

        static void CheckPendingAndResetFences(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string allowed = CasePath(output, "backup-before-pending");
            CopyDatabase(sourcePath, allowed);
            CopyDatabase(sourcePath, allowed + ".bak");
            using (var db = new SqliteNative(allowed + ".bak", create: false)) db.Exec("DELETE FROM pending_checkpoints");
            File.WriteAllText(allowed + ".reset-intent", "1|" + source.Commit.ToString(CultureInfo.InvariantCulture), Utf8);
            SqliteStateStore.InstallSelectedSchema8(allowed, catalog);
            CheckInstalled(allowed, catalog, source, "Migration with a backup from before checkpoint queueing");
            Check(!File.Exists(allowed + ".reset-intent"), "Exact aborted reset intent reconciles before schema 8 publication");
            using (var db = new SqliteNative(allowed + ".bak", true, create: false))
                Check(db.Scalar("SELECT COUNT(*) FROM pending_checkpoints") == "1",
                    "Canonical backup receives the pending checkpoint pinned during handoff");

            File.WriteAllText(allowed + ".reset-generation", "1", Utf8);
            File.WriteAllText(allowed + ".reset-intent", "0|" + source.Commit.ToString(CultureInfo.InvariantCulture), Utf8);
            for (int attempt = 0; attempt < 2; attempt++)
                Reject(() => SqliteStateStore.ReadSelectedSchema8Primary(allowed, catalog), "committed reset floor",
                    "Established primary below the reset floor, attempt " + (attempt + 1).ToString(CultureInfo.InvariantCulture));
            Check(File.ReadAllText(allowed + ".reset-generation", Utf8) == "1" &&
                File.ReadAllText(allowed + ".reset-intent", Utf8).StartsWith("0|", StringComparison.Ordinal),
                "An older reset intent cannot lower the committed reset floor");

            string conflict = CasePath(output, "different-pending-backup");
            CopyDatabase(sourcePath, conflict);
            CopyDatabase(sourcePath, conflict + ".bak");
            using (var db = new SqliteNative(conflict + ".bak", create: false))
                db.Exec("UPDATE pending_checkpoints SET payload=payload || ' '");
            string backupHash = HashFile(conflict + ".bak"), primaryHash = HashFile(conflict);
            Reject(() => SqliteStateStore.InstallSelectedSchema8(conflict, catalog), "different pending checkpoint",
                "Install refuses a same-commit backup with different pending work");
            Check(HashFile(conflict) == primaryHash && HashFile(conflict + ".bak") == backupHash &&
                !File.Exists(conflict + HandoffSuffix), "Pending conflict leaves the selected save family untouched");

            string moved = CasePath(output, "pending-advanced-after-marker");
            CopyDatabase(sourcePath, moved);
            StopAfterMark(moved, catalog);
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(source.LoadedProfile, Application.version, null,
                SqliteStateStore.SelectedSchema7Version);
            Reject(() => SqliteStateStore.WriteSelectedSchema4(moved, snapshot), "finish the selected migration",
                "Schema-7 writer is fenced after the schema-8 marker");
            using (var db = new SqliteNative(moved, create: false))
                db.Exec("UPDATE pending_checkpoints SET payload=payload || ' '");
            string movedHash = HashFile(moved);
            Reject(() => SqliteStateStore.InstallSelectedSchema8(moved, catalog), "pending checkpoint differs",
                "Resume refuses a same-commit primary with changed pending work");
            Check(HashFile(moved) == movedHash && File.Exists(moved + HandoffSuffix) && UserVersion(moved) == 7,
                "Changed pending work and both handoff copies remain recoverable");

            string future = CasePath(output, "future-wal-primary");
            CopyDatabase(sourcePath, future);
            using (var db = new SqliteNative(future, create: false))
            {
                db.Exec("PRAGMA journal_mode=WAL");
                db.Exec("PRAGMA wal_autocheckpoint=0");
                db.Exec("PRAGMA user_version=9");
                var family = new[] { future, future + "-wal", future + "-shm" };
                var hashes = family.Select(HashFile).ToArray();
                Reject(() => SqliteStateStore.InstallSelectedSchema8(future, catalog), "future",
                    "Install refuses the future version committed only in WAL");
                Check(hashes.SequenceEqual(family.Select(HashFile), StringComparer.Ordinal),
                    "Future WAL refusal preserves original main, WAL and SHM bytes");
            }
        }

        static void CheckHotJournalResume(string sourcePath, string hotSource, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            if (!File.Exists(hotSource) || !File.Exists(hotSource + "-journal") ||
                new FileInfo(hotSource + "-journal").Length <= 512)
                throw new ArgumentException("Pass the killed-process rollback-journal fixture through " + HotSourceFlag + ".");
            string hotHash = HashFile(hotSource), journalHash = HashFile(hotSource + "-journal");
            string path = CasePath(output, "resume-hot-journal");
            CopyDatabase(sourcePath, path);
            StopAfterMark(path, catalog);
            File.Copy(hotSource, path, true);
            File.Copy(hotSource + "-journal", path + "-journal");
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            CheckInstalled(path, catalog, source, "Resume after a killed process leaves a hot journal");
            Check(!File.Exists(path + "-journal") && HashFile(hotSource) == hotHash &&
                HashFile(hotSource + "-journal") == journalHash,
                "Native rollback recovers the accepted primary and preserves the supplied fixture bytes");
        }

        static void StopAfterMark(string path, MechanicalCatalog catalog)
        {
            var previous = SqliteStateStore.FailureInjection;
            try
            {
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "selected-schema8:marker-durable") throw new IOException("schema 8 fixture stopped at durable marker");
                };
                Reject(() => SqliteStateStore.InstallSelectedSchema8(path, catalog), "stopped at durable marker",
                    "Interrupt after publishing the authenticated handoff marker");
            }
            finally { SqliteStateStore.FailureInjection = previous; }
        }

        static bool SameVehicleState(SqliteStateLoadResult left, SqliteStateLoadResult right)
        {
            var a = TypedVehiclePurchaseProjection.Capture(left.LoadedProfile).Select(row => row.HashHex());
            var b = TypedVehiclePurchaseProjection.Capture(right.LoadedProfile).Select(row => row.HashHex());
            return a.SequenceEqual(b, StringComparer.Ordinal);
        }

        static bool SameIdentity(SqliteStateLoadResult left, SqliteStateLoadResult right) =>
            left.Commit == right.Commit && left.Generation == right.Generation && left.LoadedProfile.revision == right.LoadedProfile.revision;

        static bool SameDatabaseRows(string left, string right)
        {
            using (var a = new SqliteNative(left, true, create: false))
            using (var b = new SqliteNative(right, true, create: false))
                foreach (string query in new[]
                {
                    "SELECT collection,record_key,ordinal,payload FROM state_records ORDER BY collection,record_key",
                    "SELECT family,record_key,row_hash_hex FROM record_integrity ORDER BY family,record_key",
                    "SELECT name,value FROM state_meta ORDER BY name",
                    "SELECT * FROM schema_migrations ORDER BY version",
                    "SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id",
                    "SELECT * FROM fluid_refill_results ORDER BY save_slot,reset_generation,operation_id",
                    "SELECT * FROM economy_receipts ORDER BY receipt_order,id",
                    "SELECT run_id,payload FROM pending_checkpoints ORDER BY run_id"
                }) if (!SameRows(a.Query(query), b.Query(query))) return false;
            return true;
        }

        static bool SameRows(System.Collections.Generic.IReadOnlyList<string[]> left,
            System.Collections.Generic.IReadOnlyList<string[]> right) => left.Count == right.Count &&
            left.Select((row, index) => row.SequenceEqual(right[index], StringComparer.Ordinal)).All(equal => equal);

        static void CopyDatabase(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            if (File.Exists(destination)) File.Delete(destination);
            using (var db = new SqliteNative(source, true, create: false)) db.Backup(destination);
            using (var copy = new SqliteNative(destination, create: false)) copy.Exec("PRAGMA journal_mode=DELETE");
        }

        static void MarkFuture(string path)
        {
            using (var db = new SqliteNative(path)) db.Exec("PRAGMA user_version=9");
        }

        static string CasePath(string output, string name)
        {
            string directory = Path.Combine(output, name);
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "save-slot-1.v4.sqlite3");
        }

        static int UserVersion(string path)
        {
            using (var db = new SqliteNative(path, true, create: false))
                return int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
        }

        static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty;
        }
    }
}
#endif
