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
    /// <summary>Focused proof of the opt-in selected schema-7 handoff.</summary>
    public static class Schema7BlueprintHandoffChecks
    {
        const string RunFlag = "--draglab-s10b-blueprint-handoff-run";
        const string RunPrefix = "blueprint-handoff-";
        const string PredecessorFlag = "--draglab-s10b-blueprint-handoff-predecessor";
        const string HandoffSuffix = ".schema-7-handoff";
        const string CandidateSuffix = ".schema-7-candidate";
        const string PredecessorArchiveSuffix = ".schema-6.bak";
        const string FutureBackupReason = "cannot replace a recognized future recovery copy";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static StringBuilder report;
        static int checks;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S10b schema-7 handoff: " + label);
            checks++;
            report.AppendLine("PASS " + label);
        }

        static void Reject(Action action, string reason, string label)
        {
            try { action(); }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is NotSupportedException || error is InvalidOperationException)
            {
                bool matched = false;
                for (var cause = error; cause != null; cause = cause.InnerException)
                    if (cause.Message.IndexOf(reason, StringComparison.OrdinalIgnoreCase) >= 0) { matched = true; break; }
                if (!matched) throw new InvalidDataException(label + " was rejected for the wrong reason.", error);
                Check(true, label + " is rejected with its authority guard");
                return;
            }
            throw new InvalidDataException("Expected schema-7 handoff guard: " + label);
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Schema-7 handoff checks require an Editor batch outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            string run = Argument(args, RunFlag);
            string predecessor = Argument(args, PredecessorFlag);
            if (!run.StartsWith(RunPrefix, StringComparison.Ordinal) || run.Length <= RunPrefix.Length ||
                run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a named disposable run with " + RunFlag + ".");
            if (!File.Exists(predecessor)) throw new ArgumentException("Provide the exact schema-6 predecessor with " + PredecessorFlag + ".");
            var wal = new FileInfo(predecessor + "-wal");
            if (wal.Exists && wal.Length != 0) throw new IOException("The schema-6 predecessor must be self-contained without pending WAL data.");

            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10B", run));
            Directory.CreateDirectory(output);
            string verification = Path.Combine(output, "verification.txt");
            string manifest = Path.Combine(output, "source-manifest.txt");
            if (File.Exists(verification) || File.Exists(manifest)) throw new IOException("Use a new run name to retain prior handoff evidence.");
            File.WriteAllText(manifest,
                "schema6-predecessor=" + Path.GetFullPath(predecessor) + Environment.NewLine +
                "case-folders=interrupt-before-marker,interrupt-after-marker,interrupt-after-primary-commit,recover-newer-v7-backup,same-commit-different-owner-backup,stale-reset-floor,authority-floor,future-version,future-recovery-copy" + Environment.NewLine,
                Utf8);
            checks = 0;
            report = new StringBuilder();
            string sourceHash = HashFile(predecessor);
            try
            {
                report.AppendLine("source-fixture=" + Path.GetFullPath(predecessor));
                report.AppendLine("case-root=" + output);
                report.AppendLine("Unity " + Application.unityVersion + "; SQLite " + SqliteNative.Version);
                SqliteStateStore.PrepareSelectedSchema7();
                var catalog = MechanicsTransactions.Catalog();
                var source = SqliteStateStore.ReadSelectedSchema6(predecessor, catalog);
                Check(source.LoadedProfile != null && source.LoadedProfile.savedSetups.Count > 0,
                    "Pinned source is a populated authenticated schema-6 predecessor");
                CheckInterruptedBeforeMarker(predecessor, output, catalog, source);
                CheckInterruptedAfterMarker(predecessor, output, catalog, source);
                CheckInterruptedAfterPrimaryCommit(predecessor, output, catalog, source);
                CheckNewerSchema7BackupRecovery(predecessor, output, catalog, source);
                CheckGuards(predecessor, output, catalog, sourceHash);
                Check(sourceHash == HashFile(predecessor), "The caller-provided predecessor fixture remains byte-for-byte unchanged");
                report.AppendLine("S10b schema-7 handoff RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S10b schema-7 handoff RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                report.AppendLine("S10b schema-7 handoff RESULT FAIL count=" + checks.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(verification, report.ToString(), Utf8); }
        }

        static void CheckInterruptedBeforeMarker(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string path = CasePath(output, "interrupt-before-marker");
            CopyDatabase(sourcePath, path);
            var previous = SqliteStateStore.FailureInjection;
            bool reached = false;
            try
            {
                SqliteStateStore.FailureInjection = step =>
                {
                    if (step != "selected-schema7:candidate-durable") return;
                    reached = true;
                    throw new IOException("handoff interruption before marker");
                };
                Reject(() => SqliteStateStore.InstallSelectedSchema7(path, catalog), "handoff interruption before marker", "Install interruption before marker");
            }
            finally { SqliteStateStore.FailureInjection = previous; }
            Check(reached, "Interruption hook runs after candidate durability and before marker publication");
            Check(UserVersion(path) == 6 && !File.Exists(path + HandoffSuffix) && File.Exists(path + CandidateSuffix),
                "Pre-marker interruption leaves the primary at schema 6 with its candidate and no handoff marker");
            var archived = SqliteStateStore.ReadSelectedSchema6(path + PredecessorArchiveSuffix, catalog);
            Check(SameIdentity(source, archived) && SameBlueprints(source.LoadedProfile, archived.LoadedProfile),
                "Durable predecessor archive authenticates the exact schema-6 clocks and setup library");
            Check(SameDatabaseRows(sourcePath, path + PredecessorArchiveSuffix),
                "Durable predecessor archive preserves every source state row, integrity hash and metadata value");
            var candidate = SqliteStateStore.ReadSelectedSchema7(path + CandidateSuffix, catalog);
            Check(SameBlueprints(source.LoadedProfile, candidate.LoadedProfile),
                "Durable staged candidate preserves the exact setup library");
            SqliteStateStore.InstallSelectedSchema7(path, catalog);
            CheckInstalled(path, catalog, source, "Retry after pre-marker interruption");
        }

        static void CheckInterruptedAfterPrimaryCommit(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string path = CasePath(output, "interrupt-after-primary-commit");
            CopyDatabase(sourcePath, path);
            var previous = SqliteStateStore.FailureInjection;
            bool reached = false;
            try
            {
                SqliteStateStore.FailureInjection = step =>
                {
                    if (step != "selected-schema7:after-primary-commit") return;
                    reached = true;
                    throw new IOException("handoff interruption after primary commit");
                };
                Reject(() => SqliteStateStore.InstallSelectedSchema7(path, catalog), "handoff interruption after primary commit", "Install interruption after primary commit");
            }
            finally { SqliteStateStore.FailureInjection = previous; }
            Check(reached && UserVersion(path) == 7 && File.Exists(path + HandoffSuffix),
                "Post-commit interruption leaves the committed schema-7 primary and resumable marker");
            File.Delete(path + CandidateSuffix);
            bool regenerated = false;
            try
            {
                SqliteStateStore.FailureInjection = step => regenerated |= step == "selected-schema7:candidate-regenerated";
                SqliteStateStore.ResumeSelectedSchema7Handoff(path, catalog);
            }
            finally { SqliteStateStore.FailureInjection = previous; }
            Check(regenerated, "Resume regenerates a missing candidate from the exact committed primary");
            CheckInstalled(path, catalog, source, "Resume after primary commit");
            SqliteStateStore.InstallSelectedSchema7(path, catalog);
            CheckInstalled(path, catalog, source, "Retry after completed resume");
            Check(!File.Exists(path + HandoffSuffix) && !File.Exists(path + CandidateSuffix),
                "Successful resume retires handoff and candidate sidecars");
        }

        static void CheckInterruptedAfterMarker(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string path = CasePath(output, "interrupt-after-marker");
            CopyDatabase(sourcePath, path);
            var previous = SqliteStateStore.FailureInjection;
            bool reached = false;
            try
            {
                SqliteStateStore.FailureInjection = step =>
                {
                    if (step != "selected-schema7:marker-durable") return;
                    reached = true;
                    throw new IOException("handoff interruption after marker");
                };
                Reject(() => SqliteStateStore.InstallSelectedSchema7(path, catalog), "handoff interruption after marker",
                    "Install interruption after marker");
            }
            finally { SqliteStateStore.FailureInjection = previous; }
            string primaryHash = HashFile(path);
            string marker = File.ReadAllText(path + HandoffSuffix, Utf8);
            Check(reached && UserVersion(path) == 6 && File.Exists(path + CandidateSuffix),
                "Marker interruption leaves a recoverable schema-6 primary and durable candidate");
            Reject(() => SqliteStateStore.ReadSelectedSchema4(path, catalog), "newer schema authority",
                "Default schema-6 reader refuses the marked handoff");
            Check(HashFile(path) == primaryHash && File.ReadAllText(path + HandoffSuffix, Utf8) == marker,
                "Default-reader refusal leaves the marked primary and handoff unchanged");
            string archive = path + PredecessorArchiveSuffix;
            byte[] archivedBytes = File.ReadAllBytes(archive);
            string candidateHash = HashFile(path + CandidateSuffix);
            File.Delete(archive);
            Reject(() => SqliteStateStore.ResumeSelectedSchema7Handoff(path, catalog), "Schema 6 archive does not match",
                "Resume refuses a missing exact predecessor archive");
            Check(HashFile(path) == primaryHash && File.ReadAllText(path + HandoffSuffix, Utf8) == marker &&
                HashFile(path + CandidateSuffix) == candidateHash,
                "Missing-archive refusal leaves primary, marker and candidate unchanged");
            File.WriteAllBytes(archive, archivedBytes);
            using (var db = new SqliteNative(archive))
                db.Exec("UPDATE state_meta SET value=CAST(value AS INTEGER)+1 WHERE name='content_revision'");
            var metadataChanged = SqliteStateStore.ReadSelectedSchema6(archive, catalog);
            Check(metadataChanged.Commit == source.Commit && metadataChanged.Generation == source.Generation &&
                SameBlueprints(source.LoadedProfile, metadataChanged.LoadedProfile),
                "Metadata-only archive variation still authenticates as schema 6 with identical durable rows");
            string mismatchedArchiveHash = HashFile(archive);
            Reject(() => SqliteStateStore.ResumeSelectedSchema7Handoff(path, catalog), "Schema 6 archive does not match",
                "Resume refuses an authenticated archive with mismatched owner metadata");
            Check(HashFile(path) == primaryHash && File.ReadAllText(path + HandoffSuffix, Utf8) == marker &&
                HashFile(path + CandidateSuffix) == candidateHash && HashFile(archive) == mismatchedArchiveHash,
                "Mismatched-archive refusal fails closed without changing handoff artifacts");
            File.WriteAllBytes(archive, archivedBytes);
            using (var db = new SqliteNative(archive))
            using (var digest = db.Prepare("UPDATE state_meta SET value=? WHERE name='records_digest'"))
                digest.Execute(new string('0', 64));
            string corruptArchiveHash = HashFile(archive);
            Reject(() => SqliteStateStore.ResumeSelectedSchema7Handoff(path, catalog), "Schema 6 archive does not match",
                "Resume refuses a corrupted predecessor archive digest");
            Check(HashFile(path) == primaryHash && File.ReadAllText(path + HandoffSuffix, Utf8) == marker &&
                HashFile(path + CandidateSuffix) == candidateHash && HashFile(archive) == corruptArchiveHash,
                "Corrupt-archive refusal leaves primary, marker, candidate and archive unchanged");
            File.WriteAllBytes(archive, archivedBytes);
            using (var db = new SqliteNative(path))
                db.Exec("UPDATE state_meta SET value=CAST(value AS INTEGER)+1 WHERE name='content_revision'");
            string advancedPrimary = HashFile(path);
            Reject(() => SqliteStateStore.ResumeSelectedSchema7Handoff(path, catalog), "primary metadata differs",
                "Resume refuses a readable primary that changed after the marker");
            Check(HashFile(path) == advancedPrimary && HashFile(path + CandidateSuffix) == candidateHash
                && File.ReadAllText(path + HandoffSuffix, Utf8) == marker,
                "Changed-primary refusal leaves the save and marked recovery inputs unchanged");
            File.Delete(path);
            SqliteStateStore.ResumeSelectedSchema7Handoff(path, catalog);
            CheckInstalled(path, catalog, source, "Restore missing primary after marker interruption");
        }

        static void CheckNewerSchema7BackupRecovery(string sourcePath, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string path = CasePath(output, "recover-newer-v7-backup");
            CopyDatabase(sourcePath, path);
            SqliteStateStore.InstallSelectedSchema7(path, catalog);
            var installed = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            var changed = installed.LoadedProfile;
            changed.savedSetups[0].name += " recovered";
            changed.revision++;
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(changed, Application.version, null,
                SqliteStateStore.SelectedSchema7Version);
            SqliteStateStore.WriteSelectedSchema4(path, snapshot);
            SqliteStateStore.DrainBackups();
            var expected = SqliteStateStore.ReadSelectedSchema7(path + ".bak", catalog);
            Check(expected.Commit > installed.Commit && SameBlueprints(changed, expected.LoadedProfile),
                "Established v7 backup contains the newer committed setup library");

            CopyDatabase(sourcePath, path);
            File.WriteAllText(path + SqliteStateStore.SelectedSchema7AuthoritySuffix, "7", Utf8);
            string backupHash = HashFile(path + ".bak");
            SqliteStateStore.InstallSelectedSchema7(path, catalog);
            var restored = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            Check(restored.Commit == expected.Commit && restored.Generation == expected.Generation &&
                SameBlueprints(expected.LoadedProfile, restored.LoadedProfile),
                "Explicit install restores the established newer v7 authority from its exact backup");
            Check(HashFile(path + ".bak") == backupHash && UserVersion(path) == 7,
                "Newer v7 recovery leaves its authoritative backup unchanged");
            Check(source.Generation == installed.Generation, "Recovery case uses the same pinned predecessor generation");
        }

        static void CheckGuards(string sourcePath, string output, MechanicalCatalog catalog, string sourceHash)
        {
            string stale = CasePath(output, "stale-reset-floor");
            CopyDatabase(sourcePath, stale);
            File.WriteAllText(stale + ".reset-generation", "999", Utf8);
            string staleHash = HashFile(stale);
            Reject(() => SqliteStateStore.InstallSelectedSchema7(stale, catalog), "committed reset floor", "Stale reset floor");
            Check(HashFile(stale) == staleHash && UserVersion(stale) == 6,
                "Stale reset-floor refusal leaves the schema-6 primary unchanged");

            string authority = CasePath(output, "authority-floor");
            CopyDatabase(sourcePath, authority);
            File.WriteAllText(authority + SqliteStateStore.SelectedSchema7AuthoritySuffix, "7", Utf8);
            string authorityHash = HashFile(authority);
            Reject(() => SqliteStateStore.InstallSelectedSchema7(authority, catalog), "older primary cannot replace", "Established authority floor");
            Check(HashFile(authority) == authorityHash && File.ReadAllText(authority + SqliteStateStore.SelectedSchema7AuthoritySuffix, Utf8) == "7",
                "Established schema-7 authority floor prevents predecessor replacement");

            string future = CasePath(output, "future-version");
            CopyDatabase(sourcePath, future);
            using (var db = new SqliteNative(future)) db.Exec("PRAGMA user_version=8");
            string futureHash = HashFile(future);
            Reject(() => SqliteStateStore.InstallSelectedSchema7(future, catalog), "future schema", "Future schema version");
            Check(HashFile(future) == futureHash && UserVersion(future) == 8,
                "Future-version guard preserves the exact disposable primary bytes");

            string futureBackup = CasePath(output, "future-recovery-copy");
            CopyDatabase(sourcePath, futureBackup);
            CopyDatabase(sourcePath, futureBackup + ".bak");
            using (var db = new SqliteNative(futureBackup + ".bak")) db.Exec("PRAGMA user_version=8");
            string futurePrimaryHash = HashFile(futureBackup);
            string futureBackupHash = HashFile(futureBackup + ".bak");
            Reject(() => SqliteStateStore.InstallSelectedSchema7(futureBackup, catalog), FutureBackupReason,
                "Known-application future recovery-copy guard");
            Check(HashFile(futureBackup) == futurePrimaryHash && HashFile(futureBackup + ".bak") == futureBackupHash &&
                !File.Exists(futureBackup + PredecessorArchiveSuffix) && !File.Exists(futureBackup + CandidateSuffix) &&
                !File.Exists(futureBackup + HandoffSuffix),
                "Future recovery-copy refusal preserves both databases and creates no handoff artifacts");

            string differentOwner = CasePath(output, "same-commit-different-owner-backup");
            CopyDatabase(sourcePath, differentOwner);
            CopyDatabase(sourcePath, differentOwner + ".bak");
            SqliteStateStore.InstallSelectedSchema7(differentOwner + ".bak", catalog);
            using (var db = new SqliteNative(differentOwner + ".bak"))
                db.Exec("UPDATE state_meta SET value=CAST(value AS INTEGER)+1 WHERE name='content_revision'");
            var sameCommitBackup = SqliteStateStore.ReadSelectedSchema7(differentOwner + ".bak", catalog);
            Check(sameCommitBackup.Commit == SqliteStateStore.ReadSelectedSchema6(differentOwner, catalog).Commit &&
                sameCommitBackup.Generation == SqliteStateStore.ReadSelectedSchema6(differentOwner, catalog).Generation,
                "Recovery comparison fixture keeps the same commit and generation");
            File.WriteAllText(differentOwner + SqliteStateStore.SelectedSchema7AuthoritySuffix, "7", Utf8);
            string differentOwnerPrimaryHash = HashFile(differentOwner);
            string differentOwnerBackupHash = HashFile(differentOwner + ".bak");
            Reject(() => SqliteStateStore.InstallSelectedSchema7(differentOwner, catalog),
                "does not belong to the exact schema 6 transaction", "Same-commit different-owner recovery guard");
            Check(HashFile(differentOwner) == differentOwnerPrimaryHash && HashFile(differentOwner + ".bak") == differentOwnerBackupHash &&
                !File.Exists(differentOwner + PredecessorArchiveSuffix) && !File.Exists(differentOwner + CandidateSuffix) &&
                !File.Exists(differentOwner + HandoffSuffix),
                "Same-commit backup with different owner metadata is preserved without handoff artifacts");
            Check(sourceHash == HashFile(sourcePath), "All guard cases preserve the source fixture bytes");
        }

        static void CheckInstalled(string path, MechanicalCatalog catalog, SqliteStateLoadResult source, string label)
        {
            var result = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            Check(result.Commit == source.Commit && result.Generation == source.Generation &&
                result.LoadedProfile.revision == source.LoadedProfile.revision &&
                SameBlueprints(source.LoadedProfile, result.LoadedProfile), label + " preserves clocks and typed setup values");
            Check(UserVersion(path) == 7 && File.ReadAllText(path + SqliteStateStore.SelectedSchema7AuthoritySuffix, Utf8) == "7",
                label + " publishes the matching schema-7 version and authority marker");
            using (var db = new SqliteNative(path, true))
                Check(db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0 &&
                    db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") != null,
                    label + " retains SQLite integrity, ownership and authenticated digest");
        }

        static string CasePath(string output, string name)
        {
            string directory = Path.Combine(output, name);
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "save-slot-1.v4.sqlite3");
        }

        static void CopyDatabase(string source, string destination)
        {
            if (File.Exists(destination)) File.Delete(destination);
            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                if (File.Exists(destination + suffix)) File.Delete(destination + suffix);
            using (var db = new SqliteNative(source, true, create: false)) db.Backup(destination);
            using (var copy = new SqliteNative(destination, create: false))
                if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete") throw new IOException("Disposable handoff fixture is not self-contained.");
        }

        static bool SameIdentity(SqliteStateLoadResult left, SqliteStateLoadResult right) =>
            left.Commit == right.Commit && left.Generation == right.Generation && left.LoadedProfile.revision == right.LoadedProfile.revision;

        static bool SameDatabaseRows(string left, string right)
        {
            using (var a = new SqliteNative(left, true, create: false))
            using (var b = new SqliteNative(right, true, create: false))
            {
                foreach (string query in new[]
                {
                    "SELECT collection,record_key,ordinal,payload FROM state_records ORDER BY collection,record_key",
                    "SELECT family,record_key,row_hash_hex FROM record_integrity ORDER BY family,record_key",
                    "SELECT name,value FROM state_meta ORDER BY name",
                    "SELECT * FROM schema_migrations ORDER BY version",
                    "SELECT * FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id"
                })
                    if (!SameRows(a.Query(query), b.Query(query))) return false;
                return true;
            }
        }

        static bool SameRows(System.Collections.Generic.IReadOnlyList<string[]> left,
            System.Collections.Generic.IReadOnlyList<string[]> right) => left.Count == right.Count &&
            left.Select((row, index) => row.SequenceEqual(right[index], StringComparer.Ordinal)).All(equal => equal);

        static bool SameBlueprints(PlayerProfile left, PlayerProfile right)
        {
            string[] Values(PlayerProfile profile) => profile.savedSetups
                .SelectMany((setup, ordinal) => TypedSavedSetupRecords.Capture(setup, ordinal))
                .Select(row => row.HashHex()).ToArray();
            return Values(left).SequenceEqual(Values(right), StringComparer.Ordinal);
        }

        static int UserVersion(string path)
        {
            using (var db = new SqliteNative(path, true, create: false))
                return int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
        }

        static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(path)) return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
        }
    }
}
#endif
