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
        const string RecoveryIntentSuffix = ".schema-7-recovery";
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
                "case-folders=interrupt-before-marker,interrupt-after-marker,interrupt-after-primary-commit,recover-newer-v7-backup,same-commit-different-owner-backup,explicit-recovery-absent,explicit-recovery-corrupt,explicit-recovery-stale-floor,explicit-recovery-wrong-backup-version,explicit-recovery-wrong-version,explicit-recovery-future,recovery-intent-wal-retry,backup-worker-future-update,backup-worker-future-reset,stale-reset-floor,authority-floor,future-version,future-recovery-copy," +
                "active-selected-v6-cutover,active-selected-v6-backup,active-selected-v6-damaged,active-selected-v6-truncated,active-selected-future,active-selected-future-backup,active-selected-damaged-wal,active-selected-fresh" + Environment.NewLine,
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
                string establishedV7 = CheckInterruptedBeforeMarker(predecessor, output, catalog, source);
                CheckInterruptedAfterMarker(predecessor, output, catalog, source);
                CheckInterruptedAfterPrimaryCommit(predecessor, output, catalog, source);
                CheckNewerSchema7BackupRecovery(predecessor, establishedV7, output, catalog, source);
                CheckGuards(predecessor, establishedV7, output, catalog, sourceHash);
                CheckExplicitSchema7Recovery(predecessor, establishedV7, output, catalog, source);
                CheckRecoveryIntentWalRetry(establishedV7, output, catalog);
                CheckFutureBackupWorkerPreservation(establishedV7, output, catalog);
                CheckProfileStoreCutover(predecessor, output, catalog, source);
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

        static string CheckInterruptedBeforeMarker(string sourcePath, string output, MechanicalCatalog catalog,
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
            return path;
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

        static void CheckNewerSchema7BackupRecovery(string sourcePath, string establishedV7, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string path = CasePath(output, "recover-newer-v7-backup");
            var installed = CopyEstablishedV7(establishedV7, path, catalog);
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

        static void CheckGuards(string sourcePath, string establishedV7, string output, MechanicalCatalog catalog, string sourceHash)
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
            CopyDatabase(establishedV7 + ".bak", differentOwner + ".bak");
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

        static void CheckExplicitSchema7Recovery(string sourcePath, string establishedV7, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult predecessor)
        {
            CheckRecoveryFromAbsentPrimary(establishedV7, output, catalog);
            CheckRecoveryFromCorruptPrimary(establishedV7, output, catalog);
            CheckRecoveryGuards(sourcePath, establishedV7, output, catalog, predecessor);
        }

        static void CheckRecoveryFromAbsentPrimary(string establishedV7, string output, MechanicalCatalog catalog)
        {
            string primary = CasePath(output, "explicit-recovery-absent");
            var expected = CopyEstablishedV7(establishedV7, primary, catalog);
            string backup = primary + ".bak";
            var approved = SqliteStateStore.ReadSelectedSchema7(backup, catalog);
            Check(SameIdentity(expected, approved) && SameBlueprints(expected.LoadedProfile, approved.LoadedProfile) &&
                SameDatabaseRows(establishedV7 + ".bak", backup),
                "Absent-primary recovery starts with the exact authenticated schema-7 backup");
            string backupHash = HashFile(backup);
            File.Delete(primary);
            SqliteStateStore.RecoverSelectedSchema7(primary, backup, catalog);
            var restored = SqliteStateStore.ReadSelectedSchema7(primary, catalog);
            Check(restored.Commit == expected.Commit && restored.Generation == expected.Generation &&
                SameBlueprints(expected.LoadedProfile, restored.LoadedProfile),
                "Explicit recovery restores an absent v7 primary from its approved backup");
            Check(HashFile(backup) == backupHash && UserVersion(primary) == 7 &&
                File.ReadAllText(primary + SqliteStateStore.SelectedSchema7AuthoritySuffix, Utf8) == "7",
                "Absent-primary recovery preserves the exact backup and established authority marker");
        }

        static void CheckRecoveryFromCorruptPrimary(string establishedV7, string output, MechanicalCatalog catalog)
        {
            string primary = CasePath(output, "explicit-recovery-corrupt");
            var expected = CopyEstablishedV7(establishedV7, primary, catalog);
            string backup = primary + ".bak";
            string backupHash = HashFile(backup);
            // Destroy the SQLite header so the primary is genuinely unreadable while its v7 authority remains established.
            File.WriteAllBytes(primary, new byte[] { 0x44, 0x4c, 0x41, 0x42, 0x00, 0x01, 0x02 });
            string corruptHash = HashFile(primary);
            SqliteStateStore.RecoverSelectedSchema7(primary, backup, catalog);
            var restored = SqliteStateStore.ReadSelectedSchema7(primary, catalog);
            Check(restored.Commit == expected.Commit && restored.Generation == expected.Generation &&
                SameBlueprints(expected.LoadedProfile, restored.LoadedProfile),
                "Explicit recovery restores a genuinely corrupt established v7 primary");
            Check(HashFile(backup) == backupHash && HashFile(primary) != corruptHash && UserVersion(primary) == 7,
                "Corrupt-primary recovery publishes v7 while preserving the approved backup bytes");
            Check(ArchivedPrimaryHasHash(primary, corruptHash),
                "Raw damaged primary header is retained under the scoped corrupt archive name");

            using (var db = new SqliteNative(primary))
                db.Exec("UPDATE saved_setup_blueprints SET name=name||' unauthenticated' WHERE setup_ordinal=0");
            string rowCorruptHash = HashFile(primary);
            SqliteStateStore.RecoverSelectedSchema7(primary, backup, catalog);
            var rowRestored = SqliteStateStore.ReadSelectedSchema7(primary, catalog);
            Check(SameBlueprints(expected.LoadedProfile, rowRestored.LoadedProfile) && HashFile(backup) == backupHash,
                "Explicit recovery restores recognizable schema-7 row damage from the exact backup");
            Check(ArchivedPrimaryHasHash(primary, rowCorruptHash),
                "Authenticated-header row damage is preserved under a scoped corrupt archive name");
        }

        static void CheckRecoveryGuards(string sourcePath, string establishedV7, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult predecessor)
        {
            string stale = CasePath(output, "explicit-recovery-stale-floor");
            var staleState = CopyEstablishedV7(establishedV7, stale, catalog);
            string staleBackup = stale + ".bak";
            long oldGeneration = staleState.Generation;
            File.Delete(stale);
            File.WriteAllText(stale + ".reset-generation", checked(oldGeneration + 1).ToString(CultureInfo.InvariantCulture), Utf8);
            AssertRecoveryRefusedWithoutChanges(stale, staleBackup, catalog, "committed reset floor",
                "Recovery refuses a stale backup below the committed reset floor");

            string wrongBackupFormat = CasePath(output, "explicit-recovery-wrong-backup-version");
            CopyEstablishedV7(establishedV7, wrongBackupFormat, catalog);
            string wrongBackupFile = wrongBackupFormat + ".bak";
            CopyDatabase(sourcePath, wrongBackupFile);
            File.Delete(wrongBackupFormat);
            AssertRecoveryRefusedWithoutChanges(wrongBackupFormat, wrongBackupFile, catalog, "schema 7 candidate has the wrong version",
                "Recovery refuses a schema-6 backup under the established v7 marker");

            string wrongVersion = CasePath(output, "explicit-recovery-wrong-version");
            CopyEstablishedV7(establishedV7, wrongVersion, catalog);
            string wrongBackup = wrongVersion + ".bak";
            CopyDatabase(sourcePath, wrongVersion);
            File.WriteAllText(wrongVersion + SqliteStateStore.SelectedSchema7AuthoritySuffix, "7", Utf8);
            AssertRecoveryRefusedWithoutChanges(wrongVersion, wrongBackup, catalog, "schema 7",
                "Recovery refuses an older schema primary under the v7 authority floor");

            string future = CasePath(output, "explicit-recovery-future");
            CopyEstablishedV7(establishedV7, future, catalog);
            string futureBackup = future + ".bak";
            using (var db = new SqliteNative(future)) db.Exec("PRAGMA user_version=8");
            AssertRecoveryRefusedWithoutChanges(future, futureBackup, catalog, "future",
                "Recovery refuses a recognized future primary");
            Check(predecessor.Generation >= 0, "Recovery guard cases use the pinned populated predecessor");
        }

        static void AssertRecoveryRefusedWithoutChanges(string primary, string backup, MechanicalCatalog catalog,
            string reason, string label)
        {
            string before = FileFamilySnapshot(primary);
            Reject(() => SqliteStateStore.RecoverSelectedSchema7(primary, backup, catalog), reason, label);
            Check(FileFamilySnapshot(primary) == before, label + " preserves primary, backup, marker and sidecar bytes");
        }

        static void CheckFutureBackupWorkerPreservation(string establishedV7, string output, MechanicalCatalog catalog)
        {
            string updatePath = CasePath(output, "backup-worker-future-update");
            CopyEstablishedV7(establishedV7, updatePath, catalog);
            SqliteStateStore.DrainBackups();
            string updateBackup = updatePath + ".bak";
            MarkRecognizedFutureDatabase(updateBackup);
            string updateBackupHash = HashFile(updateBackup);
            string updateBackupFamily = SidecarFamilySnapshot(updateBackup);
            var before = SqliteStateStore.ReadSelectedSchema7(updatePath, catalog);
            var profile = before.LoadedProfile;
            string id = profile.savedSetups[0].id;
            SavedSetups.Rename(profile, id, "Handoff update");
            profile.revision++;
            WriteSchema7(profile, updatePath, reset: false);
            Check(HashFile(updateBackup) == updateBackupHash && UserVersion(updateBackup) == 8 &&
                SidecarFamilySnapshot(updateBackup) == updateBackupFamily,
                "Ordinary v7 backup worker preserves a known-app future recovery copy byte-for-byte");
            Check(SameBlueprints(profile, SqliteStateStore.ReadSelectedSchema7(updatePath, catalog).LoadedProfile),
                "Ordinary update commits the new v7 setup state despite retaining the future backup");

            string resetPath = CasePath(output, "backup-worker-future-reset");
            CopyEstablishedV7(establishedV7, resetPath, catalog);
            SqliteStateStore.DrainBackups();
            string resetBackup = resetPath + ".bak";
            MarkRecognizedFutureDatabase(resetBackup);
            string resetBackupHash = HashFile(resetBackup);
            string resetBackupFamily = SidecarFamilySnapshot(resetBackup);
            var prior = SqliteStateStore.ReadSelectedSchema7(resetPath, catalog);
            var reset = prior.LoadedProfile.RestartKeepingPreferences(639301248000000000L + TimeSpan.TicksPerDay);
            reset.storageCommit = prior.Commit;
            MechanicsOwnership.Ensure(reset, catalog);
            WriteSchema7(reset, resetPath, reset: true);
            var afterReset = SqliteStateStore.ReadSelectedSchema7(resetPath, catalog);
            Check(HashFile(resetBackup) == resetBackupHash && UserVersion(resetBackup) == 8 &&
                SidecarFamilySnapshot(resetBackup) == resetBackupFamily,
                "Synchronous v7 reset backup path preserves a known-app future recovery copy byte-for-byte");
            Check(afterReset.Generation == prior.Generation + 1 && afterReset.LoadedProfile.savedSetups.Count == 0,
                "Reset commits the new v7 generation while retaining the future backup");
        }

        static void CheckRecoveryIntentWalRetry(string establishedV7, string output, MechanicalCatalog catalog)
        {
            string primary = CasePath(output, "recovery-intent-wal-retry");
            var older = CopyEstablishedV7(establishedV7, primary, catalog);
            byte[] olderMain;
            using (var db = new SqliteNative(primary))
            {
                if (!string.Equals(db.Scalar("PRAGMA journal_mode=WAL"), "wal", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unable to prepare the disposable v7 WAL recovery fixture.");
            }
            olderMain = File.ReadAllBytes(primary);
            report.AppendLine("recovery-wal-fixture-main=" + primary);
            report.AppendLine("recovery-wal-fixture-backup=" + primary + ".bak");
            report.AppendLine("recovery-wal-fixture-intent=" + primary + RecoveryIntentSuffix);

            var newerProfile = SqliteStateStore.ReadSelectedSchema7(primary, catalog).LoadedProfile;
            SavedSetups.Rename(newerProfile, newerProfile.savedSetups[0].id, "Newer WAL recovery target");
            newerProfile.revision++;
            WriteSchema7(newerProfile, primary, reset: false);
            var target = SqliteStateStore.ReadSelectedSchema7(primary + ".bak", catalog);
            Check(target.Commit > older.Commit && SameBlueprints(newerProfile, target.LoadedProfile),
                "Recovery WAL scenario has an exact authenticated backup newer than its primary");
            string backupHash = HashFile(primary + ".bak");
            string backupFamily = SidecarFamilySnapshot(primary + ".bak");

            // Regress the main file to a healthy earlier v7 transaction while
            // retaining the newer authenticated backup and authority marker.
            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                if (File.Exists(primary + suffix)) File.Delete(primary + suffix);
            File.WriteAllBytes(primary, olderMain);
            using (var keeper = new SqliteNative(primary))
            {
                if (!string.Equals(keeper.Scalar("PRAGMA journal_mode=WAL"), "wal", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unable to enable WAL for the recovery intent fixture.");
                byte[] pinnedMain = ReadSharedBytes(primary);
                if (!pinnedMain.SequenceEqual(olderMain))
                    throw new InvalidDataException("WAL setup changed the pinned older main database bytes.");

                keeper.Exec("BEGIN IMMEDIATE");
                keeper.Exec("UPDATE saved_setup_blueprints SET name=name||' unauthenticated' WHERE setup_ordinal=0");
                keeper.Exec("COMMIT");
                string walPath = primary + "-wal";
                string shmPath = primary + "-shm";
                if (!File.Exists(walPath)) throw new InvalidDataException("Typed-row corruption did not produce a WAL sidecar.");
                byte[] originalWal = ReadSharedBytes(walPath);
                byte[] originalShm = File.Exists(shmPath) ? ReadSharedBytes(shmPath) : null;
                Check(!File.Exists(primary + "-journal"), "WAL fault fixture has no rollback-journal sidecar");
                string mainHash = HashBytes(pinnedMain);
                string walHash = HashBytes(originalWal);
                var blockedWrite = SqliteStateStore.CaptureSchema4Legacy(older.LoadedProfile, Application.version, null,
                    SqliteStateStore.SelectedSchema7Version);
                var previous = SqliteStateStore.FailureInjection;
                bool reached = false;
                try
                {
                    SqliteStateStore.FailureInjection = step =>
                    {
                        if (step != "selected-schema7:recovery-intent-durable") return;
                        reached = true;
                        throw new IOException("recovery interrupted after durable intent");
                    };
                    Reject(() => SqliteStateStore.RecoverSelectedSchema7(primary, primary + ".bak", catalog),
                        "recovery interrupted after durable intent", "Recovery intent fault injection");
                }
                finally { SqliteStateStore.FailureInjection = previous; }

                string intentPath = primary + RecoveryIntentSuffix;
                Check(reached && File.Exists(intentPath) && HashFile(primary) == mainHash &&
                    HashFile(walPath) == walHash && HashFile(primary + ".bak") == backupHash,
                    "Durable intent interruption retains exact main, effective WAL and approved backup bytes");
                Reject(() => SqliteStateStore.WriteSelectedSchema4(primary, blockedWrite), "Finish the selected migration",
                    "Ordinary v7 writer refuses a pending recovery intent before opening the database");
                Check(HashFile(primary) == mainHash && HashFile(walPath) == walHash && HashFile(primary + ".bak") == backupHash,
                    "Pending-intent writer refusal leaves the live main, WAL and backup unchanged");
                Check(SqliteStateStore.ReadSelectedSchema7(primary + ".bak", catalog).Commit == target.Commit,
                    "Approved recovery target remains independently readable while intent is pending");

                string intentText = File.ReadAllText(intentPath, Utf8);
                string[] intentFields = intentText.Split('|');
                if (intentFields.Length < 2 || intentFields[0] != "S07R1" ||
                    !Guid.TryParseExact(intentFields[1], "N", out _))
                    throw new InvalidDataException("Durable schema-7 recovery intent does not expose its stable archive token.");
                Check(intentFields.Length == 8 && intentFields[3] == mainHash && intentFields[4] == walHash &&
                    intentFields[5] == "ephemeral" && intentFields[6] == "absent",
                    "Recovery intent pins the exact raw main and WAL while marking transient SHM separately");
                string archiveStem = primary + ".corrupt-" + intentFields[1];
                string archivedWal = archiveStem + "-wal";
                string archivedShm = archiveStem + "-shm";
                report.AppendLine("recovery-intent-path=" + intentPath);
                report.AppendLine("recovery-original-main-archive=" + archiveStem);
                report.AppendLine("recovery-original-wal-archive=" + archivedWal);
                report.AppendLine("recovery-approved-backup=" + primary + ".bak");
                File.AppendAllText(Path.Combine(output, "source-manifest.txt"),
                    "recovery-intent=" + intentPath + Environment.NewLine +
                    "recovery-target-backup=" + primary + ".bak" + Environment.NewLine +
                    "recovery-token-archive-main=" + archiveStem + Environment.NewLine +
                    "recovery-token-archive-wal=" + archivedWal + Environment.NewLine +
                    "recovery-token-archive-shm=" + archivedShm + Environment.NewLine,
                    Utf8);
                Check(!File.Exists(archivedWal), "Intent is durable before its WAL sidecar is archived");

                keeper.Dispose();
                foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                    if (File.Exists(primary + suffix)) File.Delete(primary + suffix);
                File.WriteAllBytes(primary, pinnedMain);
                File.WriteAllBytes(archivedWal, originalWal);
                if (originalShm != null) File.WriteAllBytes(archivedShm, originalShm);
                Check(HashFile(primary) == mainHash && HashFile(archivedWal) == walHash,
                    "Crash simulation restores the intent-pinned healthy main and relocates the original WAL by token");
                string olderProbe = Path.Combine(Path.GetDirectoryName(primary), "pinned-main-probe.sqlite3");
                File.WriteAllBytes(olderProbe, pinnedMain);
                using (var db = new SqliteNative(olderProbe, true, create: false))
                    Check(db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == older.Commit.ToString(CultureInfo.InvariantCulture),
                        "Restored raw main is the earlier healthy v7 commit while recovery intent remains pending");

                previous = SqliteStateStore.FailureInjection;
                bool published = false;
                try
                {
                    SqliteStateStore.FailureInjection = step =>
                    {
                        if (step != "selected-schema7:recovery-primary-published") return;
                        published = true;
                        throw new IOException("recovery interrupted after primary publication");
                    };
                    Reject(() => SqliteStateStore.RecoverSelectedSchema7(primary, primary + ".bak", catalog),
                        "recovery interrupted after primary publication", "Recovery fault after publishing the approved target");
                }
                finally { SqliteStateStore.FailureInjection = previous; }
                var publishedState = SqliteStateStore.ReadSelectedSchema7(primary, catalog);
                Check(published && publishedState.Commit == target.Commit &&
                    SameBlueprints(target.LoadedProfile, publishedState.LoadedProfile) && File.Exists(intentPath),
                    "Post-publication interruption leaves the exact target live while intent remains durable");
                Check(HashFile(primary + ".bak") == backupHash && SidecarFamilySnapshot(primary + ".bak") == backupFamily &&
                    HashFile(archiveStem) == mainHash && HashFile(archivedWal) == walHash,
                    "Post-publication interruption retains exact backup and token-matched archives");

                var restored = SqliteStateStore.RecoverSelectedSchema7(primary, primary + ".bak", catalog);
                Check(restored.Commit == target.Commit && restored.Generation == target.Generation &&
                    SameBlueprints(target.LoadedProfile, restored.LoadedProfile),
                    "Durable intent retry recognizes its already-published target and retires cleanly");
                Check(HashFile(primary + ".bak") == backupHash && SidecarFamilySnapshot(primary + ".bak") == backupFamily,
                    "Intent retry preserves the exact approved backup and sidecars");
                Check(!File.Exists(intentPath) && File.Exists(primary + SqliteStateStore.SelectedSchema7AuthoritySuffix) &&
                    File.ReadAllText(primary + SqliteStateStore.SelectedSchema7AuthoritySuffix, Utf8) == "7" &&
                    HashFile(archiveStem) == mainHash && HashFile(archivedWal) == walHash &&
                    (originalShm == null || File.Exists(archivedShm) && HashFile(archivedShm) == HashBytes(originalShm)),
                    "Successful intent retry retires only the intent while retaining the marker and token-matched crash archive");
            }
        }

        static void CheckProfileStoreCutover(string predecessor, string output, MechanicalCatalog catalog,
            SqliteStateLoadResult source)
        {
            string previousVerification = ProfileStore.VerificationPath;
            ProfileStore.CaptureSelectedContext(out string previousSlot, out _, out _);
            try
            {
                ProfileStore.UseSlot("slot-1");
                string primary = CasePath(output, "active-selected-v6-cutover");
                CopyDatabase(predecessor, primary);
                ProfileStore.VerificationPath = primary;
                DrivingPreferences.SaveIfChanged(new PlayerProfile { driving = source.LoadedProfile.driving.Copy(), difficulty = 2 });
                string preferences = DrivingPreferences.FilePath;
                string preferencesHash = HashFile(preferences);

                var loaded = ProfileStore.Load();
                var selected = SqliteStateStore.ReadSelectedSchema7(primary, catalog);
                Check(!ProfileStore.ResetRequired && loaded.storageCommit == source.Commit && loaded.revision == source.LoadedProfile.revision
                    && SameBlueprints(source.LoadedProfile, loaded) && loaded.difficulty == 2 && HashFile(preferences) == preferencesHash,
                    "Normal ProfileStore selection converts an exact schema-6 save and applies separate preferences");
                CheckInstalled(primary, catalog, source, "Normal v6 selected cutover");
                Check(SameDatabaseRows(predecessor, primary + PredecessorArchiveSuffix),
                    "Normal selected cutover preserves the complete authenticated predecessor archive");
                Check(SameIdentity(selected, SqliteStateStore.ReadPrimaryForControlledRecovery(primary, catalog)),
                    "Controlled command recovery reads the current selected format");
                using (var db = new SqliteNative(primary, true, create: false))
                    Check(db.Scalar("PRAGMA journal_mode") == "wal", "Normal current-format open enables WAL");

                string resetIntent = primary + ".reset-intent";
                File.WriteAllText(resetIntent, (selected.Generation + 1).ToString(CultureInfo.InvariantCulture) + "|" +
                    selected.Commit.ToString(CultureInfo.InvariantCulture), Utf8);
                var restored = ProfileStore.Load();
                Check(!ProfileStore.ResetRequired && restored.storageCommit == selected.Commit && !File.Exists(resetIntent),
                    "Normal schema-7 load reconciles an aborted reset intent without losing the selected save");

                string setupId = restored.savedSetups[0].id;
                const string name = "Active selected setup rename";
                SavedSetups.Rename(restored, setupId, name);
                restored.revision++;
                Check(ProfileStore.TrySave(restored), "Normal selected save persists an edited setup through schema 7");
                ProfileStore.Flush();
                var saved = ProfileStore.Load();
                Check(!ProfileStore.ResetRequired && saved.savedSetups.Single(setup => setup.id == setupId).name == name &&
                    SameBlueprints(saved, SqliteStateStore.ReadSelectedSchema7(primary + ".bak", catalog).LoadedProfile),
                    "Normal selected reopen pairs the exact typed edit with its canonical backup");
                Check(ProfileStore.TryReset(saved, out var reset), "Normal ProfileStore reset commits in schema 7");
                Check(reset.savedSetups.Count == 0 && HashFile(preferences) == preferencesHash &&
                    SqliteStateStore.ReadSelectedSchema7(primary, catalog).Generation == selected.Generation + 1,
                    "Normal schema-7 reset creates a new generation and preserves separate preference bytes");

                string backupOnly = CasePath(output, "active-selected-v6-backup");
                CopyDatabase(predecessor, backupOnly + ".bak");
                ProfileStore.VerificationPath = backupOnly;
                var fromBackup = ProfileStore.Load();
                Check(!ProfileStore.ResetRequired && fromBackup.storageCommit == source.Commit &&
                    SameBlueprints(source.LoadedProfile, fromBackup) && UserVersion(backupOnly) == 7 &&
                    UserVersion(backupOnly + ".bak") == 7 && ProfileStore.Status.StartsWith("Recovered previous save database.", StringComparison.Ordinal),
                    "Normal load recovers an exact schema-6 backup and publishes the current selected format");

                string damaged = CasePath(output, "active-selected-v6-damaged");
                CopyDatabase(predecessor, damaged);
                CopyDatabase(predecessor, damaged + ".bak");
                using (var db = new SqliteNative(damaged, create: false))
                    db.Exec("UPDATE state_meta SET value='damaged' WHERE name='records_digest'");
                string damagedHash = HashFile(damaged);
                ProfileStore.VerificationPath = damaged;
                var repaired = ProfileStore.Load();
                Check(!ProfileStore.ResetRequired && repaired.storageCommit == source.Commit &&
                    SameBlueprints(source.LoadedProfile, repaired) && UserVersion(damaged) == 7 &&
                    ProfileStore.Status.StartsWith("Recovered previous save database.", StringComparison.Ordinal),
                    "A recognizable damaged schema-6 primary recovers the verified predecessor backup before cutover");
                Check(Directory.GetFiles(Path.GetDirectoryName(damaged), Path.GetFileName(damaged) + ".corrupt-*")
                    .Any(path => HashFile(path) == damagedHash), "Normal cutover retains exact damaged predecessor bytes");

                string truncated = CasePath(output, "active-selected-v6-truncated");
                var truncatedBytes = new byte[128];
                Encoding.ASCII.GetBytes("SQLite format 3\0").CopyTo(truncatedBytes, 0);
                File.WriteAllBytes(truncated, truncatedBytes);
                CopyDatabase(predecessor, truncated + ".bak");
                ProfileStore.VerificationPath = truncated;
                var fromTruncated = ProfileStore.Load();
                Check(!ProfileStore.ResetRequired && fromTruncated.storageCommit == source.Commit &&
                    UserVersion(truncated) == 7 && SameBlueprints(source.LoadedProfile, fromTruncated),
                    "Confirmed SQLite header corruption can recover a verified predecessor backup");

                string future = CasePath(output, "active-selected-future");
                CopyDatabase(predecessor, future);
                CopyDatabase(predecessor, future + ".bak");
                MarkRecognizedFutureDatabase(future);
                string futureHash = HashFile(future);
                string backupHash = HashFile(future + ".bak");
                ProfileStore.VerificationPath = future;
                ProfileStore.Load();
                Check(ProfileStore.ResetRequired && HashFile(future) == futureHash && HashFile(future + ".bak") == backupHash &&
                    !File.Exists(future + HandoffSuffix) && !File.Exists(future + PredecessorArchiveSuffix),
                    "Normal open keeps a future primary and its older backup byte-for-byte");

                string futureBackup = CasePath(output, "active-selected-future-backup");
                CopyDatabase(predecessor, futureBackup);
                CopyDatabase(predecessor, futureBackup + ".bak");
                MarkRecognizedFutureDatabase(futureBackup + ".bak");
                string originalPrimaryHash = HashFile(futureBackup);
                string futureBackupHash = HashFile(futureBackup + ".bak");
                ProfileStore.VerificationPath = futureBackup;
                ProfileStore.Load();
                Check(ProfileStore.ResetRequired && HashFile(futureBackup) == originalPrimaryHash &&
                    HashFile(futureBackup + ".bak") == futureBackupHash &&
                    !File.Exists(futureBackup + SqliteStateStore.SelectedSchema6AuthoritySuffix) &&
                    !File.Exists(futureBackup + HandoffSuffix) && !File.Exists(futureBackup + PredecessorArchiveSuffix),
                    "A future backup blocks predecessor cutover before opening either file for writes");

                CheckProfileStoreWalRecovery(primary, output, catalog);

                string fresh = CasePath(output, "active-selected-fresh");
                ProfileStore.VerificationPath = fresh;
                var newGame = ProfileStore.Load();
                Check(File.Exists(fresh + ".bak"), "Normal first launch publishes its recovery copy / " + ProfileStore.Status);
                Check(!ProfileStore.ResetRequired && newGame.firstPurchasePending && newGame.savedSetups.Count == 0 &&
                    UserVersion(fresh) == 7 && UserVersion(fresh + ".bak") == 7,
                    "Normal first launch creates an empty schema-7 library and canonical recovery copy");
            }
            finally
            {
                ProfileStore.Flush();
                ProfileStore.VerificationPath = previousVerification;
                ProfileStore.UseSlot(previousSlot);
            }
        }

        static void CheckProfileStoreWalRecovery(string current, string output, MechanicalCatalog catalog)
        {
            string primary = CasePath(output, "active-selected-damaged-wal");
            var expected = CopyEstablishedV7(current, primary, catalog);
            string donor = Path.Combine(Path.GetDirectoryName(primary), "damage-source.sqlite3");
            CopyDatabase(primary, donor);
            using (var writer = new SqliteNative(donor, create: false))
            {
                writer.Exec("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; " +
                    "DELETE FROM state_meta WHERE name='profile_contract'");
                File.Copy(donor, primary, overwrite: true);
                File.Copy(donor + "-wal", primary + "-wal", overwrite: true);
            }
            string primaryHash = HashFile(primary);
            string walHash = HashFile(primary + "-wal");
            string backupHash = HashFile(primary + ".bak");
            ProfileStore.VerificationPath = primary;
            var recovered = ProfileStore.Load();
            Check(!ProfileStore.ResetRequired && recovered.storageCommit == expected.Commit &&
                SameBlueprints(expected.LoadedProfile, recovered) && HashFile(primary + ".bak") == backupHash &&
                ProfileStore.Status.StartsWith("Recovered previous save database.", StringComparison.Ordinal),
                "Normal selected open recovers an identifiable v7 primary with damaged metadata in the WAL");
            Check(Directory.GetFiles(Path.GetDirectoryName(primary), Path.GetFileName(primary) + ".corrupt-*")
                .Any(path => File.Exists(path + "-wal") && HashFile(path) == primaryHash && HashFile(path + "-wal") == walHash),
                "Normal selected recovery archives the original database and WAL before any checkpoint can change their bytes");
        }

        static SqliteStateLoadResult CopyEstablishedV7(string establishedV7, string primary, MechanicalCatalog catalog)
        {
            CopyDatabase(establishedV7, primary);
            CopyDatabase(establishedV7 + ".bak", primary + ".bak");
            File.WriteAllText(primary + SqliteStateStore.SelectedSchema7AuthoritySuffix, "7", Utf8);
            var copiedPrimary = SqliteStateStore.ReadSelectedSchema7(primary, catalog);
            var copiedBackup = SqliteStateStore.ReadSelectedSchema7(primary + ".bak", catalog);
            Check(SameIdentity(copiedPrimary, copiedBackup) &&
                SameBlueprints(copiedPrimary.LoadedProfile, copiedBackup.LoadedProfile) &&
                SameDatabaseRows(establishedV7, primary) && SameDatabaseRows(establishedV7 + ".bak", primary + ".bak"),
                "Disposable v7 primary and backup authenticate as exact copies of the pinned base");
            return copiedPrimary;
        }

        static void MarkRecognizedFutureDatabase(string path)
        {
            using (var db = new SqliteNative(path)) db.Exec("PRAGMA user_version=8");
        }

        static void WriteSchema7(PlayerProfile profile, string path, bool reset)
        {
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null,
                SqliteStateStore.SelectedSchema7Version);
            SqliteStateStore.WriteSelectedSchema4(path, snapshot, reset);
            SqliteStateStore.DrainBackups();
        }

        static string FileFamilySnapshot(string primary)
        {
            string directory = Path.GetDirectoryName(primary);
            return string.Join("\n", Directory.GetFiles(directory)
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => Path.GetFileName(path) + "=" + HashFile(path)));
        }

        static bool ArchivedPrimaryHasHash(string primary, string expectedHash)
        {
            string directory = Path.GetDirectoryName(primary);
            string prefix = Path.GetFileName(primary) + ".corrupt-";
            return Directory.GetFiles(directory).Any(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal) &&
                HashFile(path) == expectedHash);
        }

        static string SidecarFamilySnapshot(string database)
        {
            string directory = Path.GetDirectoryName(database);
            string name = Path.GetFileName(database);
            return string.Join("\n", Directory.GetFiles(directory)
                .Where(path => Path.GetFileName(path) == name || Path.GetFileName(path).StartsWith(name + ".", StringComparison.Ordinal) ||
                    Path.GetFileName(path).StartsWith(name + "-", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => Path.GetFileName(path) + "=" + HashFile(path)));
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
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static byte[] ReadSharedBytes(string path)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                input.CopyTo(memory);
                return memory.ToArray();
            }
        }

        static string HashBytes(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
        }
    }
}
#endif
