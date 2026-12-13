using System;
using System.Globalization;
using System.IO;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal const string SelectedSchema7HandoffSuffix = ".schema-7-handoff";
        internal const string SelectedSchema7CandidateSuffix = ".schema-7-candidate";

        /// <summary>
        /// Explicitly upgrades an authenticated schema-6 selected save. This is
        /// dormant until a caller opts into schema 7; ordinary ProfileStore
        /// dispatch remains pinned to schema 6.
        /// </summary>
        internal static SqliteStateLoadResult InstallSelectedSchema7(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema7();
            lock (gate)
            {
                if (File.Exists(path + SelectedSchema5HandoffSuffix) || File.Exists(path + SelectedSchema6HandoffSuffix))
                    throw new NotSupportedException("Finish the selected schema 5 or schema 6 handoff before installing schema 7.");
                ResumeSelectedSchema7Handoff(path, catalog);
                if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 6 primary is missing.", path);
                int version = SelectedSchema7SourceVersion(path);
                if (version == SelectedSchema7Version)
                {
                    var current = ReadSelectedSchema7(path, catalog);
                    RecordSelectedSchema7Authority(path);
                    return current;
                }
                if (version != SelectedSchema6Version)
                    throw new NotSupportedException("Only the authenticated schema 6 predecessor can be upgraded to schema 7.");
                if (File.Exists(path + SelectedSchema7AuthoritySuffix))
                {
                    if (TryRestoreNewerSelectedSchema7Backup(path, catalog)) return ReadSelectedSchema7(path, catalog);
                    throw new NotSupportedException("An older primary cannot replace this established schema 7 save.");
                }
                RejectFutureSelectedSchema7Backup(path);
                ReconcileSelectedSchema7Reset(path, catalog);
                BeginSelectedSchema7Handoff(path, catalog);
                ResumeSelectedSchema7Handoff(path, catalog);
                return ReadSelectedSchema7(path, catalog);
            }
        }

        internal static void ResumeSelectedSchema7Handoff(string path, MechanicalCatalog catalog)
        {
            string marker = path + SelectedSchema7HandoffSuffix;
            if (!File.Exists(marker)) return;
            if (File.Exists(path + SelectedSchema5HandoffSuffix) || File.Exists(path + SelectedSchema6HandoffSuffix))
                throw new InvalidDataException("A prior selected-schema handoff must be resolved before schema 7 recovery.");
            var pair = DecodeHandoff(File.ReadAllText(marker, System.Text.Encoding.UTF8));
            var source = pair.Item1;
            var next = pair.Item2;
            RequireSameOwner(source, next, "Schema 7 handoff marker describes different player transactions.");
            HandoffIdentity archivedSource;
            try { archivedSource = VerifyV6Copy(path + ".schema-6.bak", catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException)
            { throw new InvalidDataException("Schema 6 archive does not match the durable schema 7 handoff marker.", error); }
            RequireSameIdentity(source, archivedSource, "Schema 6 archive does not match the durable schema 7 handoff marker.");
            RequireReplaceableSelectedSchema7Backup(path, source, next, catalog);

            string candidate = path + SelectedSchema7CandidateSuffix;
            HandoffIdentity candidateIdentity;
            try { candidateIdentity = VerifyV7Copy(candidate, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException)
            {
                RegenerateSelectedSchema7Candidate(path, candidate, catalog, source, next);
                candidateIdentity = VerifyV7Copy(candidate, catalog);
            }
            RequireSameIdentity(next, candidateIdentity, "Schema 7 candidate no longer matches its durable marker.");

            if (!IsDatabase(path))
            {
                RestoreSelectedSchema7Candidate(path, candidate, catalog, next);
            }
            else
            {
                // Do not treat busy or permission I/O as evidence that the
                // primary is replaceable. Authenticate its marked header first.
                int version = VerifySelectedSchema7MarkedHeader(path, source, next);
                HandoffIdentity current;
                try
                {
                    current = version == SelectedSchema6Version
                        ? Identity(ReadSelectedSchema6(path, catalog), path)
                        : Identity(ReadSelectedSchema7(path, catalog), path);
                }
                catch (InvalidDataException)
                {
                    RestoreSelectedSchema7Candidate(path, candidate, catalog, next);
                    version = SelectedSchema7Version;
                    current = next;
                }

                if (version == SelectedSchema6Version)
                {
                    if (!SameIdentity(source, current)) throw new NotSupportedException("Readable schema 6 primary advanced after handoff preparation.");
                    ApplyMarkedSelectedSchema7(path, catalog, source, next);
                }
                else if (!SameIdentity(next, current))
                    throw new NotSupportedException("Readable schema 7 primary does not match the handoff marker.");
            }

            FinishSelectedSchema7Handoff(path, candidate, catalog, source, next);
        }

        static int SelectedSchema7SourceVersion(string path)
        {
            if (!IsDatabase(path)) throw new InvalidDataException("Selected primary has a damaged SQLite header.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                    string stored = db.Scalar("PRAGMA user_version");
                    int version = VerifySelectedAuthorityIdentity(db, allowSchema7: true);
                    if (version != SelectedSchema6Version && version != SelectedSchema7Version)
                        throw new NotSupportedException("Selected schema 7 installation accepts only schema 6 or schema 7.");
                    if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
                    if (stored != version.ToString(CultureInfo.InvariantCulture))
                        throw new InvalidDataException("Selected save version changed during schema 7 classification.");
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void ReconcileSelectedSchema7Reset(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path + ".reset-intent")) return;
            using var db = new SqliteNative(path, create: false);
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                var state = ReadSelectedSchema6InTransaction(db, catalog);
                ResolveResetIntent(path, state.Generation, state.Commit);
                if (state.Generation < ResetFloor(path)) throw new InvalidDataException("Schema 6 primary predates the committed reset floor.");
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static SqliteStateLoadResult ReadSelectedSchema6InTransaction(SqliteNative db, MechanicalCatalog catalog)
        {
            if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version)
                throw new NotSupportedException("Schema 7 migration requires the exact schema 6 source.");
            if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
            return ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false, verifiedVersion: SelectedSchema6Version);
        }

        static void BeginSelectedSchema7Handoff(string path, MechanicalCatalog catalog)
        {
            if (File.Exists(path + SelectedSchema7HandoffSuffix)) throw new InvalidDataException("An unresolved schema 7 handoff already exists.");
            RejectFutureSelectedSchema7Backup(path);
            string archive = path + ".schema-6.bak";
            string candidate = path + SelectedSchema7CandidateSuffix;
            string archiveStage = archive + ".next";
            string candidateStage = candidate + ".next";
            try
            {
                var state = ReadSelectedSchema6(path, catalog);
                if (state.Generation < ResetFloor(path)) throw new InvalidDataException("Schema 6 primary predates the committed reset floor.");
                var source = Identity(state, path);
                CopySelfContained(path, candidateStage);
                MigrateSchema6Copy(candidateStage, catalog, "selected-schema7:candidate");
                var next = VerifyV7Copy(candidateStage, catalog);
                RequireSameOwner(source, next, "Schema 7 candidate changed the player transaction identity.");
                RequireReplaceableSelectedSchema7Backup(path, source, next, catalog);
                if (next.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 7 candidate predates the committed reset floor.");

                PublishSelectedHandoffArchive(path, archive, archiveStage,
                    staged => RequireSameIdentity(source, VerifyV6Copy(staged, catalog),
                        "Schema 6 archive does not exactly match the handoff source."),
                    "selected-schema7:v6-archive-durable");
                DeleteFamily(candidate);
                File.Move(candidateStage, candidate);
                FailureInjection?.Invoke("selected-schema7:candidate-durable");
                AtomicText(path + SelectedSchema7HandoffSuffix, EncodeHandoff(source, next));
                FailureInjection?.Invoke("selected-schema7:marker-durable");
                ApplyMarkedSelectedSchema7(path, catalog, source, next);
            }
            finally
            {
                DeleteFamily(archiveStage);
                DeleteFamily(candidateStage);
            }
        }

        static void ApplyMarkedSelectedSchema7(string path, MechanicalCatalog catalog, HandoffIdentity source, HandoffIdentity next)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    var locked = ReadSelectedSchema6InTransaction(db, catalog);
                    if (!SameIdentity(source, Identity(locked, path, db)))
                        throw new NotSupportedException("Schema 6 primary changed after the schema 7 handoff marker was written.");
                    MigrateSchema6Transaction(db, catalog, "selected-schema7:primary");
                    var migrated = ReadSelectedSchema7InTransaction(db, catalog);
                    RequireSameIdentity(next, Identity(migrated, path, db), "Schema 7 primary differs from the authenticated candidate.");
                    FailureInjection?.Invoke("selected-schema7:before-primary-commit");
                    if (migrated.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 7 handoff would cross a newer reset floor.");
                    db.Exec("COMMIT");
                    Invalidate();
                    FailureInjection?.Invoke("selected-schema7:after-primary-commit");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }

        static int VerifySelectedSchema7MarkedHeader(string path, HandoffIdentity predecessor, HandoffIdentity successor)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                    int version = int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
                    if (version != SelectedSchema6Version && version != SelectedSchema7Version)
                        throw new NotSupportedException("Selected primary has an unsupported schema during schema 7 handoff.");
                    var expected = version == SelectedSchema6Version ? predecessor : successor;
                    bool DifferentLong(string key, long value) => long.TryParse(Meta(db, key), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out long observed) && observed != value;
                    bool DifferentText(string key, string value) => !string.IsNullOrEmpty(Meta(db, key)) &&
                        !string.Equals(Meta(db, key), value, StringComparison.Ordinal);
                    if (DifferentLong("reset_generation", expected.Generation) || DifferentLong("commit_id", expected.Commit) ||
                        DifferentLong("ledger_revision", expected.Ledger) || DifferentLong("content_revision", expected.Content) ||
                        DifferentText("physics_identity", expected.Physics) || DifferentText("records_digest", expected.Digest))
                        throw new NotSupportedException("Readable primary metadata differs from the schema 7 handoff identities; its save was retained.");
                    if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
                    if (VerifySelectedAuthorityIdentity(db, allowSchema7: version == SelectedSchema7Version) != version)
                        throw new InvalidDataException("Selected schema 7 handoff primary has invalid authenticated history.");
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void RegenerateSelectedSchema7Candidate(string primary, string candidate, MechanicalCatalog catalog,
            HandoffIdentity source, HandoffIdentity next)
        {
            if (!IsDatabase(primary)) throw new InvalidDataException("Schema 7 candidate is corrupt and no readable primary can reproduce it.");
            int version = SelectedSchema7SourceVersion(primary);
            HandoffIdentity identity = version == SelectedSchema6Version
                ? Identity(ReadSelectedSchema6(primary, catalog), primary)
                : version == SelectedSchema7Version ? Identity(ReadSelectedSchema7(primary, catalog), primary)
                : throw new NotSupportedException("Selected primary cannot regenerate the schema 7 candidate.");
            if (!(version == SelectedSchema6Version && SameIdentity(source, identity) ||
                version == SelectedSchema7Version && SameIdentity(next, identity)))
                throw new NotSupportedException("Readable primary does not match the schema 7 handoff identities.");
            string stage = candidate + ".repair";
            try
            {
                CopySelfContained(primary, stage);
                if (version == SelectedSchema6Version) MigrateSchema6Copy(stage, catalog, "selected-schema7:candidate-repair");
                RequireSameIdentity(next, VerifyV7Copy(stage, catalog), "Regenerated schema 7 candidate differs from its marked identity.");
                DeleteFamily(candidate);
                File.Move(stage, candidate);
                FailureInjection?.Invoke("selected-schema7:candidate-regenerated");
            }
            finally { DeleteFamily(stage); }
        }

        static void RestoreSelectedSchema7Candidate(string path, string candidate, MechanicalCatalog catalog, HandoffIdentity next)
        {
            RequireSameIdentity(next, VerifyV7Copy(candidate, catalog), "Marked schema 7 candidate is invalid.");
            if (next.Generation < ResetFloor(path)) throw new NotSupportedException("Marked schema 7 candidate predates the committed reset floor.");
            string corrupt = path + ".corrupt-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(path, corrupt);
            string stage = path + ".schema-7-restore";
            bool published = false;
            try
            {
                CopySelfContained(candidate, stage);
                RequireSameIdentity(next, VerifyV7Copy(stage, catalog), "Schema 7 restore stage differs from its candidate.");
                if (File.Exists(path)) File.Replace(stage, path, corrupt); else File.Move(stage, path);
                published = true;
                Invalidate();
                FailureInjection?.Invoke("selected-schema7:candidate-restored");
            }
            catch { if (!published) RestoreArchivedSidecars(moved); throw; }
            finally { DeleteFamily(stage); }
        }

        static bool TryRestoreNewerSelectedSchema7Backup(string primary, MechanicalCatalog catalog)
        {
            string backup = primary + ".bak";
            if (!File.Exists(backup) || !IsSelfContainedBackup(backup)) return false;
            HandoffIdentity archived;
            try { archived = VerifyV7Copy(backup, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException) { return false; }

            HandoffIdentity current;
            using (var db = new SqliteNative(primary, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version)
                        throw new NotSupportedException("Schema 7 recovery requires an authenticated schema 6 primary.");
                    var currentState = ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema6Version);
                    current = Identity(currentState, primary, db);
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            if (archived.Generation < current.Generation || archived.Generation < ResetFloor(primary) ||
                archived.Generation == current.Generation && archived.Commit < current.Commit) return false;
            if (archived.Generation == current.Generation && archived.Commit == current.Commit)
                RequireSameOwner(current, archived, "Schema 7 backup does not belong to the exact schema 6 transaction being restored.");

            string stage = primary + ".schema-7-restore";
            string displaced = primary + ".schema-6-regressed-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(primary, displaced);
            bool published = false;
            try
            {
                CopySelfContained(backup, stage);
                RequireSameIdentity(archived, VerifyV7Copy(stage, catalog), "Schema 7 recovery copy changed before restore.");
                if (archived.Generation < ResetFloor(primary)) throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                if (File.Exists(primary)) File.Replace(stage, primary, displaced); else File.Move(stage, primary);
                published = true;
                Invalidate();
                RecordSelectedSchema7Authority(primary);
                return true;
            }
            catch { if (!published) RestoreArchivedSidecars(moved); throw; }
            finally { DeleteFamily(stage); }
        }

        static void RejectFutureSelectedSchema7Backup(string primary)
        {
            string backup = primary + ".bak";
            if (!File.Exists(backup) || !IsDatabase(backup)) return;
            using var db = new SqliteNative(backup, true, create: false);
            if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture)) return;
            string stored = db.Scalar("PRAGMA user_version");
            if (int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) &&
                version > SelectedSchema7Version)
                throw new NotSupportedException("Schema 7 handoff cannot replace a recognized future recovery copy.");
        }

        static void RequireReplaceableSelectedSchema7Backup(string primary, HandoffIdentity source, HandoffIdentity successor,
            MechanicalCatalog catalog)
        {
            string backup = primary + ".bak";
            if (!IsDatabase(backup)) return;
            using var db = new SqliteNative(backup, true, create: false);
            db.Exec("BEGIN");
            try
            {
                if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture)) return;
                string stored = db.Scalar("PRAGMA user_version");
                int version = int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
                if (version > SelectedSchema7Version)
                    throw new NotSupportedException("Schema 7 handoff cannot replace a recognized future recovery copy.");
                if (version != SelectedSchema6Version && version != SelectedSchema7Version) return;
                if (VerifySelectedAuthorityIdentity(db, allowSchema7: version == SelectedSchema7Version) != version)
                    throw new InvalidDataException("Selected recovery copy has an invalid schema identity.");
                if (!long.TryParse(Meta(db, "reset_generation"), NumberStyles.None, CultureInfo.InvariantCulture, out long generation) ||
                    !long.TryParse(Meta(db, "commit_id"), NumberStyles.None, CultureInfo.InvariantCulture, out long commit)) return;
                if (generation > successor.Generation || generation == successor.Generation && commit > successor.Commit)
                    throw new NotSupportedException("Schema 7 handoff cannot replace an advanced recovery copy.");
                if (generation != successor.Generation || commit != successor.Commit) return;
                var state = version == SelectedSchema6Version
                    ? ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema6Version)
                    : ReadSelectedSchema7InTransaction(db, catalog);
                var observed = Identity(state, backup, db);
                var expected = version == SelectedSchema6Version ? source : successor;
                if (!SameIdentity(expected, observed))
                    throw new NotSupportedException("Schema 7 handoff cannot replace a different recovery copy at the same commit.");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static void FinishSelectedSchema7Handoff(string path, string candidate, MechanicalCatalog catalog,
            HandoffIdentity source, HandoffIdentity expected)
        {
            RequireSameIdentity(expected, Identity(ReadSelectedSchema7(path, catalog), path), "Schema 7 primary is not the exact marked candidate.");
            string backup = path + ".bak";
            string stage = backup + ".schema-7-next";
            try
            {
                CopySelfContained(candidate, stage);
                RequireSameIdentity(expected, VerifyV7Copy(stage, catalog), "Schema 7 recovery copy differs from the handoff candidate.");
                RequireReplaceableSelectedSchema7Backup(path, source, expected, catalog);
                string archived = backup + ".before-schema-7-" + Guid.NewGuid().ToString("N");
                var moved = ArchiveSelectedSidecars(backup, archived);
                try { if (File.Exists(backup)) File.Replace(stage, backup, moved.Count == 0 ? null : archived); else File.Move(stage, backup); }
                catch { RestoreArchivedSidecars(moved); throw; }
                RequireSameIdentity(expected, VerifyV7Copy(backup, catalog), "Published schema 7 backup failed exact verification.");
                FailureInjection?.Invoke("selected-schema7:backup-durable");
                FailureInjection?.Invoke("selected-schema7:before-retire");
                RecordSelectedSchema7Authority(path);
                File.Delete(path + SelectedSchema7HandoffSuffix);
                DeleteFamily(candidate);
            }
            finally { DeleteFamily(stage); }
        }

        static HandoffIdentity VerifyV7Copy(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path) || !IsSelfContainedBackup(path)) throw new InvalidDataException("Schema 7 candidate is missing or not self-contained.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db, allowSchema7: true) != SelectedSchema7Version)
                        throw new InvalidDataException("Schema 7 candidate has the wrong version.");
                    var state = ReadSelectedSchema7InTransaction(db, catalog);
                    var identity = Identity(state, path, db);
                    db.Exec("COMMIT");
                    return identity;
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }
    }
}
