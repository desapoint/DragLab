using System;
using System.Globalization;
using System.IO;
using System.Text;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal const string SelectedSchema8HandoffSuffix = ".schema-8-handoff";
        internal const string SelectedSchema8CandidateSuffix = ".schema-8-candidate";
        internal const string SelectedSchema8AuthoritySuffix = ".schema-8-authority";
        const string SelectedSchema7RollbackSuffix = ".schema-7.bak";
        const string SelectedSchema8FirstSuffix = ".schema-8-first";
        const string Schema8HandoffStage = "selected-schema8:";

        sealed class Schema8HandoffMark
        {
            internal readonly HandoffIdentity Source, Target;
            internal readonly string PendingDigest;

            internal Schema8HandoffMark(HandoffIdentity source, HandoffIdentity target, string pendingDigest)
            {
                RequireSameOwner(source, target, "Schema 8 handoff identities describe different committed transactions.");
                if (!IsSha256Base64(pendingDigest)) throw new InvalidDataException("Schema 8 handoff pending digest is invalid.");
                Source = source;
                Target = target;
                PendingDigest = pendingDigest;
            }
        }

        sealed class Schema8BelowResetFloor : NotSupportedException
        {
            internal Schema8BelowResetFloor() : base("Schema 8 primary predates the committed reset floor.") { }
        }

        static void PublishFirstSchema8(string path)
        {
            foreach (string suffix in SelectedSaveFamilySuffixes)
                if (suffix != SelectedSchema8FirstSuffix && suffix != SelectedSchema8AuthoritySuffix &&
                    suffix != SelectedSchema8AuthoritySuffix + ".tmp" && File.Exists(path + suffix))
                    throw new InvalidDataException("An existing save conflicts with the first schema 8 publication.");
            if (File.Exists(path + SelectedSchema8AuthoritySuffix)) RequireEstablishedSelectedSchema8(path);
            else AtomicText(path + SelectedSchema8AuthoritySuffix, "8");
            File.Move(path + SelectedSchema8FirstSuffix, path);
        }

        internal static SqliteStateLoadResult LoadSelectedSchema8(string path, MechanicalCatalog catalog, out bool recovered)
        {
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema8();
            recovered = false;
            lock (gate)
            {
                string backup = path + ".bak";
                if (File.Exists(path + SelectedSchema8FirstSuffix))
                {
                    var first = InspectSchema8HandoffArtifact(path + SelectedSchema8FirstSuffix, catalog, SelectedSchema8Version);
                    if (first.Save.Commit != 1 || first.Save.Generation != 0)
                        throw new InvalidDataException("Interrupted first save has unexpected clocks.");
                    PublishFirstSchema8(path);
                }
                if (File.Exists(path + SelectedSchema8RecoverySuffix))
                {
                    recovered = true;
                    RecoverSelectedSchema8(path, backup, catalog);
                    return ReadSelectedSchema8Primary(path, catalog);
                }
                if (File.Exists(path + SelectedSchema8HandoffSuffix) || !File.Exists(path + SelectedSchema8AuthoritySuffix))
                    return InstallSelectedSchema8(path, catalog);
                RequireEstablishedSelectedSchema8(path);
                if (IsDatabase(path))
                {
                    try
                    {
                        var loaded = ReadSelectedSchema8Primary(path, catalog);
                        if (loaded.Commit == 1 && loaded.Generation == 0 && !File.Exists(backup))
                            ScheduleBackup(path, SelectedSchema8Version);
                        return loaded;
                    }
                    catch (Exception error) when (File.Exists(backup) &&
                        (error is InvalidDataException || error is SqliteNative.DatabaseCorruptionException || error is Schema8BelowResetFloor))
                    {
                        // Recovery inspects the original header and clocks again before quarantine.
                    }
                }
                recovered = true;
                RecoverSelectedSchema8(path, backup, catalog);
                return ReadSelectedSchema8Primary(path, catalog);
            }
        }

        // The selected slot lease belongs to the caller, as for preceding formats.
        internal static SqliteStateLoadResult InstallSelectedSchema8(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected primary path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            if (path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Install schema 8 on the selected primary path.", nameof(path));
            RequirePreparedSelectedSchema8();
            lock (gate)
            {
                if (File.Exists(path + SelectedSchema7RecoverySuffix) || File.Exists(path + SelectedSchema7HandoffSuffix) ||
                    File.Exists(path + SelectedSchema6HandoffSuffix) || File.Exists(path + SelectedSchema5HandoffSuffix))
                    throw new NotSupportedException("Finish the predecessor's selected handoff or recovery first.");
                if (File.Exists(path + SelectedSchema8RecoverySuffix))
                    return RecoverSelectedSchema8(path, path + ".bak", catalog);
                if (File.Exists(path + SelectedSchema8AuthoritySuffix)) RequireEstablishedSelectedSchema8(path);
                if (File.Exists(path + SelectedSchema8HandoffSuffix))
                    return ResumeSelectedSchema8Handoff(path, catalog);
                if (File.Exists(path + SelectedSchema8AuthoritySuffix))
                    return ReadSelectedSchema8Primary(path, catalog);

                var source = InspectSchema8Primary(path, db => ReadSchema8HandoffSnapshot(db, path, catalog));
                if (source.Version != SelectedSchema7Version)
                    throw new NotSupportedException("Schema 8 installation requires an authenticated schema 7 primary or established schema 8 authority.");
                // Refuse another backup format before resolving any predecessor intent.
                VerifySchema8HandoffBackup(path, catalog, source.Identity, null, source.PendingDigest);
                if (source.Save.Generation < ReadSelectedResetMarker(path))
                    throw new NotSupportedException("The schema 7 source predates the committed reset floor.");
                PrepareSelectedSchema8Handoff(path, catalog, source.Identity, source.PendingDigest);
                return ResumeSelectedSchema8Handoff(path, catalog);
            }
        }

        internal static SqliteStateLoadResult ReadSelectedSchema8Primary(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected primary path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema8();
            lock (gate)
            {
                RequireEstablishedSelectedSchema8(path);
                RequireStableSelectedAuthority(path, SelectedSchema8Version);
                long initialFloor = ReadSelectedResetMarker(path);
                var save = InspectSchema8Primary(path, db =>
                {
                    if (ReadSchema8HandoffVersion(db) != SelectedSchema8Version)
                        throw new NotSupportedException("The selected primary predates its established schema 8 authority.");
                    return ReadSelectedSchema8InTransaction(db, catalog);
                });
                if (save.LoadedProfile == null) throw new InvalidDataException("Schema 8 primary has no committed profile.");
                if (save.Generation < Math.Max(initialFloor, ReadSelectedResetMarker(path)))
                    throw new Schema8BelowResetFloor();
                ResolveResetIntent(path, save.Generation, save.Commit);
                if (save.Generation < Math.Max(initialFloor, ResetFloor(path)))
                    throw new NotSupportedException("Schema 8 primary predates the committed reset floor.");
                if (IsSelfContainedBackup(path))
                {
                    try { SetSelectedSchema4Wal(path); }
                    catch (IOException error) { backupWarning = "Selected save loaded; WAL setup failed: " + error.Message; }
                }
                return save;
            }
        }

        static void RequireEstablishedSelectedSchema8(string path)
        {
            string marker = path + SelectedSchema8AuthoritySuffix;
            if (!File.Exists(marker) || new FileInfo(marker).Length != 1 || File.ReadAllText(marker, Encoding.UTF8) != "8")
                throw new InvalidDataException("Selected schema 8 authority marker is missing or invalid.");
        }

        static void RequireBeforeSelectedSchema8(string path)
        {
            if (File.Exists(path + SelectedSchema8FirstSuffix) || File.Exists(path + SelectedSchema8HandoffSuffix) || File.Exists(path + SelectedSchema8AuthoritySuffix) ||
                File.Exists(path + SelectedSchema8RecoverySuffix))
                throw new NotSupportedException("The selected save has a schema 8 handoff or established authority.");
        }

        static void PrepareSelectedSchema8Handoff(string path, MechanicalCatalog catalog, HandoffIdentity source, string pendingDigest)
        {
            string archive = path + SelectedSchema7RollbackSuffix;
            string candidate = path + SelectedSchema8CandidateSuffix;
            string archiveStage = archive + ".next";
            string candidateStage = candidate + ".next";
            try
            {
                DeleteFamily(archiveStage);
                InspectSchema8Primary(path, db =>
                {
                    if (ReadSchema8HandoffVersion(db) != SelectedSchema7Version)
                        throw new NotSupportedException("Schema 7 source changed before the rollback archive.");
                    db.Backup(archiveStage);
                    return true;
                });
                using (var copy = new SqliteNative(archiveStage, create: false))
                    if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                        throw new IOException("Schema 7 rollback archive could not be made self-contained.");
                VerifySchema8HandoffArtifact(archiveStage, catalog, SelectedSchema7Version, source, pendingDigest);
                CopySelfContained(archiveStage, candidateStage);
                MigrateSchema7Copy(candidateStage, catalog, Schema8HandoffStage + "candidate");
                var staged = InspectSchema8HandoffArtifact(candidateStage, catalog, SelectedSchema8Version);
                var mark = new Schema8HandoffMark(source, staged.Identity, pendingDigest);
                RequireSchema8HandoffMatch(mark.Target, pendingDigest, staged.Identity, staged.PendingDigest);
                VerifySchema8HandoffBackup(path, catalog, mark.Source, mark.Target, mark.PendingDigest);
                if (source.Generation < ReadSelectedResetMarker(path))
                    throw new NotSupportedException("The schema 7 source predates the committed reset floor.");
                ResolveResetIntent(path, source.Generation, source.Commit);
                if (source.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 8 handoff would cross a newer reset floor.");
                if (File.Exists(archive) && !IsSelfContainedBackup(archive))
                    throw new NotSupportedException("The existing schema 7 archive is not self-contained.");
                PublishSchema8HandoffFile(archiveStage, archive);
                FailureInjection?.Invoke(Schema8HandoffStage + "v7-archive-durable");
                DeleteFamily(candidate);
                File.Move(candidateStage, candidate);
                FailureInjection?.Invoke(Schema8HandoffStage + "candidate-durable");
                AtomicText(path + SelectedSchema8HandoffSuffix, EncodeSchema8Handoff(mark));
                FailureInjection?.Invoke(Schema8HandoffStage + "marker-durable");
            }
            finally
            {
                DeleteFamily(archiveStage);
                DeleteFamily(candidateStage);
            }
        }

        static SqliteStateLoadResult ResumeSelectedSchema8Handoff(string path, MechanicalCatalog catalog)
        {
            var mark = DecodeSchema8Handoff(path + SelectedSchema8HandoffSuffix);
            if (mark.Source.Generation < ResetFloor(path))
                throw new NotSupportedException("Marked schema 8 handoff predates the committed reset floor.");

            var current = InspectSchema8Primary(path, db => ReadSchema8HandoffSnapshot(db, path, catalog));
            if (current.Version == SelectedSchema7Version && File.Exists(path + SelectedSchema8AuthoritySuffix))
                throw new NotSupportedException("A predecessor cannot replace established schema 8 authority.");
            RequireSchema8HandoffMatch(current.Version == SelectedSchema7Version ? mark.Source : mark.Target,
                mark.PendingDigest, current.Identity, current.PendingDigest);
            string archive = path + SelectedSchema7RollbackSuffix;
            VerifySchema8HandoffArtifact(archive, catalog, SelectedSchema7Version, mark.Source, mark.PendingDigest);
            VerifySchema8HandoffBackup(path, catalog, mark.Source, mark.Target, mark.PendingDigest);
            string candidate = path + SelectedSchema8CandidateSuffix;
            try { VerifySchema8HandoffArtifact(candidate, catalog, SelectedSchema8Version, mark.Target, mark.PendingDigest); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException)
            {
                string repair = candidate + ".repair";
                try
                {
                    CopySelfContained(archive, repair);
                    MigrateSchema7Copy(repair, catalog, Schema8HandoffStage + "candidate-repair");
                    VerifySchema8HandoffArtifact(repair, catalog, SelectedSchema8Version, mark.Target, mark.PendingDigest);
                    DeleteFamily(candidate);
                    File.Move(repair, candidate);
                    FailureInjection?.Invoke(Schema8HandoffStage + "candidate-regenerated");
                }
                finally { DeleteFamily(repair); }
            }

            if (current.Version == SelectedSchema7Version)
            {
                using var db = new SqliteNative(path, create: false);
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    var source = ReadSelectedSchema7InTransaction(db, catalog);
                    RequireSchema8HandoffMatch(mark.Source, mark.PendingDigest, Identity(source, path, db), Schema8PendingDigest(db));
                    var target = MigrateSchema7Transaction(db, catalog, source, Schema8HandoffStage + "primary");
                    RequireSchema8HandoffMatch(mark.Target, mark.PendingDigest, Identity(target, path, db), Schema8PendingDigest(db));
                    FailureInjection?.Invoke(Schema8HandoffStage + "before-primary-commit");
                    if (target.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 8 handoff would cross a newer reset floor.");
                    db.Exec("COMMIT");
                    Invalidate();
                    FailureInjection?.Invoke(Schema8HandoffStage + "after-primary-commit");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            return FinishSelectedSchema8Handoff(path, candidate, catalog, mark);
        }

        static SqliteStateLoadResult FinishSelectedSchema8Handoff(string primary, string candidate, MechanicalCatalog catalog, Schema8HandoffMark mark)
        {
            var current = InspectSchema8Primary(primary, db => ReadSchema8HandoffSnapshot(db, primary, catalog));
            if (current.Version != SelectedSchema8Version) throw new InvalidDataException("Schema 8 primary has not committed its handoff.");
            RequireSchema8HandoffMatch(mark.Target, mark.PendingDigest, current.Identity, current.PendingDigest);
            string backup = primary + ".bak";
            string stage = backup + ".schema-8-next";
            try
            {
                CopySelfContained(candidate, stage);
                VerifySchema8HandoffArtifact(stage, catalog, SelectedSchema8Version, mark.Target, mark.PendingDigest);
                VerifySchema8HandoffBackup(primary, catalog, mark.Source, mark.Target, mark.PendingDigest);
                if (mark.Target.Generation < ResetFloor(primary))
                    throw new NotSupportedException("Schema 8 backup publication would cross a newer reset floor.");
                if (File.Exists(backup) && !IsDatabase(backup)) PublishOriginalVersionBackup(backup, stage);
                else PublishSchema8HandoffFile(stage, backup);
                VerifySchema8HandoffArtifact(backup, catalog, SelectedSchema8Version, mark.Target, mark.PendingDigest);
                FailureInjection?.Invoke(Schema8HandoffStage + "backup-durable");
                FailureInjection?.Invoke(Schema8HandoffStage + "before-retire");
                if (mark.Target.Generation < ResetFloor(primary))
                    throw new NotSupportedException("Schema 8 authority publication would cross a newer reset floor.");
                if (File.Exists(primary + SelectedSchema8AuthoritySuffix)) RequireEstablishedSelectedSchema8(primary);
                else AtomicText(primary + SelectedSchema8AuthoritySuffix, "8");
                FailureInjection?.Invoke(Schema8HandoffStage + "authority-durable");
                DeleteFamily(candidate);
                FailureInjection?.Invoke(Schema8HandoffStage + "candidate-retired");
                File.Delete(primary + SelectedSchema8HandoffSuffix);
                return current.Save;
            }
            finally { DeleteFamily(stage); }
        }

        static void PublishSchema8HandoffFile(string stage, string target)
        {
            if (File.Exists(target)) File.Replace(stage, target, null);
            else File.Move(stage, target);
        }

        static int ReadSchema8HandoffVersion(SqliteNative db)
        {
            if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new NotSupportedException("Selected schema 8 handoff cannot use a different application format.");
            string version = db.Scalar("PRAGMA user_version");
            if (version == "7") return SelectedSchema7Version;
            if (version == "8") return SelectedSchema8Version;
            if (int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
                parsed > SelectedSchema8Version)
                throw new NotSupportedException("Selected save uses a future schema.");
            throw new NotSupportedException("Selected schema 8 handoff requires schema 7 or schema 8.");
        }

        static (int Version, SqliteStateLoadResult Save, HandoffIdentity Identity, string PendingDigest) ReadSchema8HandoffSnapshot(
            SqliteNative db, string path, MechanicalCatalog catalog)
        {
            int version = ReadSchema8HandoffVersion(db);
            var save = version == SelectedSchema7Version
                ? ReadSelectedSchema7InTransaction(db, catalog) : ReadSelectedSchema8InTransaction(db, catalog);
            if (save.LoadedProfile == null) throw new InvalidDataException("Selected handoff requires a committed profile.");
            return (version, save, Identity(save, path, db), Schema8PendingDigest(db));
        }

        static (int Version, SqliteStateLoadResult Save, HandoffIdentity Identity, string PendingDigest) InspectSchema8HandoffArtifact(
            string path, MechanicalCatalog catalog, int version)
        {
            if (!IsDatabase(path) || !IsSelfContainedBackup(path))
                throw new InvalidDataException("Schema 8 handoff artifact is missing or not self-contained.");
            return InspectSchema8Primary(path, db =>
            {
                if (ReadSchema8HandoffVersion(db) != version) throw new InvalidDataException("Schema 8 handoff artifact has the wrong version.");
                return ReadSchema8HandoffSnapshot(db, path, catalog);
            });
        }

        static void VerifySchema8HandoffArtifact(string path, MechanicalCatalog catalog, int version, HandoffIdentity expected, string pending)
        {
            var snapshot = InspectSchema8HandoffArtifact(path, catalog, version);
            RequireSchema8HandoffMatch(expected, pending, snapshot.Identity, snapshot.PendingDigest);
        }

        static void VerifySchema8HandoffBackup(string primary, MechanicalCatalog catalog, HandoffIdentity source,
            HandoffIdentity target, string pendingDigest)
        {
            string backup = primary + ".bak";
            if (File.Exists(backup + "-wal") || File.Exists(backup + "-shm") || File.Exists(backup + "-journal"))
                throw new NotSupportedException("Schema 8 handoff must preserve a canonical backup with sidecars.");
            if (!IsDatabase(backup)) return;
            if (!IsSelfContainedBackup(backup))
                throw new NotSupportedException("Schema 8 handoff must preserve a non-self-contained canonical backup.");
            InspectSchema8Primary(backup, db =>
            {
                int version = ReadSchema8HandoffVersion(db);
                var existing = ReadSelectedMetadataIdentity(db);
                if (existing.Generation > source.Generation ||
                    existing.Generation == source.Generation && existing.Commit > source.Commit)
                    throw new NotSupportedException("Schema 8 handoff cannot replace an advanced recovery copy.");
                var expected = version == SelectedSchema7Version ? source : target;
                if (expected != null && existing.Generation == expected.Generation && existing.Commit == expected.Commit)
                {
                    var actual = ReadSchema8HandoffSnapshot(db, backup, catalog);
                    if (!SameIdentity(expected, actual.Identity))
                        throw new NotSupportedException("Schema 8 handoff cannot replace a different recovery copy at the same commit.");
                    // The regular backup can predate checkpoint queuing even
                    // though both copies have the same committed profile.
                    if (actual.PendingDigest != pendingDigest &&
                        (version == SelectedSchema8Version || db.Scalar("SELECT 1 FROM pending_checkpoints LIMIT 1") != null))
                        throw new NotSupportedException("Schema 8 handoff cannot replace a different pending checkpoint in the recovery copy.");
                }
                return version;
            });
        }

        static T InspectSchema8Primary<T>(string path, Func<SqliteNative, T> read)
        {
            if (!IsDatabase(path)) throw new InvalidDataException("Selected schema 8 handoff primary is missing or has an invalid header.");
            string shadow = null;
            try
            {
                // A read-only WAL open can create or rebuild SHM. Keep any
                // such side effects off an unclassified or damaged save.
                if (!IsSelfContainedBackup(path))
                {
                    shadow = Path.Combine(Path.GetDirectoryName(path), ".schema8-read-" + Guid.NewGuid().ToString("N"));
                    CopySchema8ProbeFile(path, shadow);
                    foreach (string suffix in new[] { "-wal", "-journal" })
                        if (File.Exists(path + suffix)) CopySchema8ProbeFile(path + suffix, shadow + suffix);
                }
                // A hot rollback journal needs a writable connection to recover.
                // Native recovery is permitted only on the disposable shadow.
                bool hotJournalProbe = shadow != null && File.Exists(shadow + "-journal");
                using var db = new SqliteNative(shadow ?? path, readOnly: !hotJournalProbe, create: false);
                db.Exec("BEGIN");
                try { return read(db); }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            finally { if (shadow != null) DeleteFamily(shadow); }
        }

        static void CopySchema8ProbeFile(string source, string destination)
        {
            using var original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var shadow = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            original.CopyTo(shadow);
        }

        static string Schema8PendingDigest(SqliteNative db)
        {
            var payload = new StringBuilder();
            foreach (var row in db.Query("SELECT typeof(run_id),typeof(payload),hex(CAST(run_id AS BLOB)),hex(CAST(payload AS BLOB)) " +
                "FROM pending_checkpoints ORDER BY run_id"))
            {
                if (row[0] != "text" || row[1] != "text")
                    throw new InvalidDataException("Pending checkpoint state requires text identifiers and payloads.");
                for (int i = 2; i < row.Length; i++)
                {
                    string value = row[i];
                    payload.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
                }
            }
            return Hash(payload.ToString());
        }

        static void RequireSchema8HandoffMatch(HandoffIdentity expected, string pending, HandoffIdentity actual, string actualPending)
        {
            if (!SameIdentity(expected, actual) || pending != actualPending)
                throw new NotSupportedException("Selected save or pending checkpoint differs from the authenticated schema 8 handoff.");
        }

        static string EncodeSchema8Handoff(Schema8HandoffMark mark)
        {
            string body = "S10C8|" + mark.PendingDigest + "|" + EncodeHandoff(mark.Source, mark.Target);
            return body + "|" + Hash(body);
        }

        static Schema8HandoffMark DecodeSchema8Handoff(string path)
        {
            if (new FileInfo(path).Length > 8192) throw new InvalidDataException("Schema 8 handoff marker is oversized.");
            string encoded = File.ReadAllText(path, Encoding.UTF8);
            int end = encoded.LastIndexOf('|');
            if (end < 0 || Hash(encoded.Substring(0, end)) != encoded.Substring(end + 1))
                throw new InvalidDataException("Schema 8 handoff marker has an invalid digest.");
            string[] fields = encoded.Substring(0, end).Split(new[] { '|' }, 3);
            if (fields.Length != 3 || fields[0] != "S10C8") throw new InvalidDataException("Schema 8 handoff marker has an invalid format.");
            var pair = DecodeHandoff(fields[2]);
            return new Schema8HandoffMark(pair.Item1, pair.Item2, fields[1]);
        }
    }
}
