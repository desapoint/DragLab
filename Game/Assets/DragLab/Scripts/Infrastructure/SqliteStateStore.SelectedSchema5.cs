using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal const int SelectedSchema5Version = 5;
        internal const string SelectedSchema5HandoffSuffix = ".schema-5-handoff";
        internal const string SelectedSchema5CandidateSuffix = ".schema-5-candidate";
        internal const string SelectedSchema5AuthoritySuffix = ".schema-5-authority";
        const string SelectedSchema5Resource = "Persistence/SelectedSave/005-engine-rebuild.sql";
        static string selectedSchema5Sql;

        internal static void PrepareSelectedSchema5()
        {
            PrepareSelectedSchema4();
            if (selectedSchema5Sql != null) return;
            var resource = Resources.Load<TextAsset>(SelectedSchema5Resource);
            if (resource == null || resource.text == null || resource.text.IndexOf('\r') >= 0 ||
                Hash(resource.text) != TypedEngineRebuildRecords.Schema5MigrationChecksum)
                throw new InvalidDataException("Selected-save schema 5 SQL is missing or does not match its approved UTF-8/LF fixture.");
            selectedSchema5Sql = resource.text;
        }

        // Schema 4 remains the exact predecessor format. This method is the
        // selected-save handoff and is safe to retry after interruption.
        internal static SqliteStateLoadResult InstallSelectedSchema5(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema5();
            lock (gate)
            {
                ResumeSelectedSchema5Handoff(path, catalog);
                if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 4 primary is missing.", path);
                int version = SelectedVersion(path);
                if (version == SelectedSchema5Version) return ReadSelectedSchema5(path, catalog);
                if (version != 4) throw new NotSupportedException("Only the authenticated schema 4 predecessor can be upgraded to schema 5.");
                ClassifySelectedPrimary(path);
                if (TryRestoreNewerSelectedSchema5Backup(path, catalog)) return ReadSelectedSchema5(path, catalog);
                if (File.Exists(path + SelectedSchema5AuthoritySuffix))
                    throw new NotSupportedException("An older primary cannot replace this established schema 5 save.");
                ReconcilePredecessorReset(path, catalog);
                BeginSelectedSchema5Handoff(path, catalog);
                ResumeSelectedSchema5Handoff(path, catalog);
                return ReadSelectedSchema5(path, catalog);
            }
        }

        static void RecordSelectedSchema5Authority(string path)
        {
            string authority = path + SelectedSchema5AuthoritySuffix;
            if (!File.Exists(authority)) AtomicText(authority, "5");
        }

        static void ReconcilePredecessorReset(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path + ".reset-intent")) return;
            using var db = OpenSelectedSchema4Writer(path);
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                var state = ReadSchema4Snapshot(db, catalog);
                ResolveResetIntent(path, state.Generation, state.Commit);
                if (state.Generation < ResetFloor(path))
                    throw new InvalidDataException("Schema 4 primary predates the committed reset floor.");
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        internal static void CreateEmptySchema5Stage(string path)
        {
            RequirePreparedSelectedSchema5();
            CreateEmptySchema4Stage(path, selectedSchema4Sql);
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifySchema4Identity(db);
                    db.Exec(selectedSchema5Sql);
                    InsertSchema5History(db);
                    db.Exec("PRAGMA user_version=5");
                    var rows = Rows(db);
                    var typed = ReadAllTypedRecords(db);
                    RebuildIntegrity(db, rows.Values, typed);
                    SetMeta(db, "records_digest", AggregateV2(rows.Values, typed));
                    VerifySelectedAuthorityIdentity(db);
                    if (rows.Count != 0 || typed.Length != 0 || db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                        throw new InvalidDataException("Empty schema 5 bootstrap failed validation.");
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
            FreezeSelectedSchema5(path, null);
        }

        static void RequirePreparedSelectedSchema5()
        {
            if (migrations == null || selectedSchema4Sql == null || selectedSchema5Sql == null)
                throw new InvalidOperationException("Prepare selected schema 5 storage on the owner thread before dispatch.");
        }

        internal static SqliteStateLoadResult ReadSelectedSchema5(string path, MechanicalCatalog catalog)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    var result = ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema5Version);
                    if (result.Generation < ResetFloor(path))
                        throw new NotSupportedException("Selected schema 5 save predates the committed reset floor.");
                    db.Exec("COMMIT");
                    return result;
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }

        static void BeginSelectedSchema5Handoff(string path, MechanicalCatalog catalog)
        {
            if (File.Exists(path + SelectedSchema5HandoffSuffix))
                throw new InvalidDataException("An unresolved schema 5 handoff already exists.");
            string archive = path + ".schema-4.bak";
            string candidate = path + SelectedSchema5CandidateSuffix;
            string archiveStage = archive + ".next";
            string candidateStage = candidate + ".next";
            try
            {
                var v4 = ReadSelectedSchema4Exact(path, catalog);
                if (v4.Generation < ResetFloor(path))
                    throw new InvalidDataException("Schema 4 primary predates the committed reset floor.");
                var source = Identity(v4, path);
                CopySelfContained(path, archiveStage);
                VerifyV4Copy(archiveStage, catalog, source);
                if (File.Exists(archive)) File.Replace(archiveStage, archive, null);
                else File.Move(archiveStage, archive);
                FailureInjection?.Invoke("selected-schema5:v4-archive-durable");

                CopySelfContained(path, candidateStage);
                MigrateSchema4Copy(candidateStage, catalog, "selected-schema5:candidate");
                var next = VerifyV5Copy(candidateStage, catalog);
                RequireSameOwner(source, next, "Schema 5 candidate changed the player transaction identity.");
                if (File.Exists(candidate)) File.Delete(candidate);
                File.Move(candidateStage, candidate);
                FailureInjection?.Invoke("selected-schema5:candidate-durable");

                AtomicText(path + SelectedSchema5HandoffSuffix, EncodeHandoff(source, next));
                FailureInjection?.Invoke("selected-schema5:marker-durable");
                ApplyMarkedSchema5(path, catalog, source, next);
            }
            finally
            {
                DeleteFamily(archiveStage);
                DeleteFamily(candidateStage);
            }
        }

        static void ResumeSelectedSchema5Handoff(string path, MechanicalCatalog catalog)
        {
            string marker = path + SelectedSchema5HandoffSuffix;
            if (!File.Exists(marker)) return;
            var pair = DecodeHandoff(File.ReadAllText(marker, System.Text.Encoding.UTF8));
            var source = pair.Item1;
            var next = pair.Item2;
            string candidate = path + SelectedSchema5CandidateSuffix;
            HandoffIdentity candidateIdentity;
            try { candidateIdentity = VerifyV5Copy(candidate, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException)
            {
                RegenerateMarkedCandidate(path, candidate, catalog, source, next);
                candidateIdentity = VerifyV5Copy(candidate, catalog);
            }
            RequireSameIdentity(next, candidateIdentity, "Handoff candidate no longer matches its durable marker.");

            if (IsDatabase(path))
            {
                int version;
                HandoffIdentity current;
                try
                {
                    version = VerifyMarkedPrimaryHeader(path, source, next);
                    if (version == 4) current = Identity(ReadSelectedSchema4Exact(path, catalog), path);
                    else if (version == SelectedSchema5Version) current = Identity(ReadSelectedSchema5(path, catalog), path);
                    else throw new NotSupportedException("A readable selected primary has an unsupported schema during handoff.");
                }
                catch (NotSupportedException) { throw; }
                catch (InvalidDataException)
                {
                    RestoreMarkedCandidate(path, candidate, catalog, next);
                    version = SelectedSchema5Version;
                    current = next;
                }
                catch (IOException)
                {
                    RestoreMarkedCandidate(path, candidate, catalog, next);
                    version = SelectedSchema5Version;
                    current = next;
                }
                if (version == 4)
                {
                    if (!SameIdentity(source, current))
                        throw new NotSupportedException("Readable schema 4 primary advanced after handoff preparation.");
                    // Keep write failures outside the corruption fallback. An exact
                    // v4 source remains retryable when migration rolls back.
                    ApplyMarkedSchema5(path, catalog, source, next);
                }
                else if (!SameIdentity(next, current))
                    throw new NotSupportedException("Readable schema 5 primary does not match the handoff marker.");
            }
            else RestoreMarkedCandidate(path, candidate, catalog, next);

            FinishSelectedSchema5Handoff(path, candidate, catalog, next);
        }

        static void RegenerateMarkedCandidate(string primary, string candidate, MechanicalCatalog catalog,
            HandoffIdentity source, HandoffIdentity next)
        {
            if (!IsDatabase(primary)) throw new InvalidDataException("Handoff candidate is corrupt and no readable primary can reproduce it.");
            int version = SelectedVersion(primary);
            HandoffIdentity primaryIdentity = version == 4
                ? Identity(ReadSelectedSchema4Exact(primary, catalog), primary)
                : version == SelectedSchema5Version ? Identity(ReadSelectedSchema5(primary, catalog), primary)
                : throw new NotSupportedException("Selected primary cannot regenerate the marked candidate.");
            if (version == 4 && !SameIdentity(source, primaryIdentity) ||
                version == SelectedSchema5Version && !SameIdentity(next, primaryIdentity))
                throw new NotSupportedException("Readable primary does not match the handoff identities needed to regenerate its candidate.");

            string stage = candidate + ".repair";
            try
            {
                CopySelfContained(primary, stage);
                if (version == 4) MigrateSchema4Copy(stage, catalog, "selected-schema5:candidate-repair");
                var repaired = VerifyV5Copy(stage, catalog);
                RequireSameIdentity(next, repaired, "Regenerated schema 5 candidate differs from its marked identity.");
                DeleteFamily(candidate);
                File.Move(stage, candidate);
                FailureInjection?.Invoke("selected-schema5:candidate-regenerated");
            }
            finally { DeleteFamily(stage); }
        }

        static void ApplyMarkedSchema5(string path, MechanicalCatalog catalog, HandoffIdentity source, HandoffIdentity next)
        {
            using (var db = OpenSelectedSchema4Writer(path))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifySchema4Identity(db);
                    var locked = ReadSchema4Snapshot(db, catalog);
                    if (!SameIdentity(source, Identity(locked, path, db)))
                        throw new NotSupportedException("Schema 4 primary changed after the handoff marker was written.");
                    MigrateSchema4Transaction(db, catalog, "selected-schema5:primary");
                    var migrated = ReadSupportedSelectedSnapshot(db, catalog);
                    RequireSameIdentity(next, Identity(migrated, path, db), "Schema 5 primary differs from the authenticated candidate.");
                    FailureInjection?.Invoke("selected-schema5:before-primary-commit");
                    if (migrated.Generation < ResetFloor(path))
                        throw new NotSupportedException("Schema 5 handoff would cross a newer reset floor.");
                    db.Exec("COMMIT");
                    Invalidate();
                    FailureInjection?.Invoke("selected-schema5:after-primary-commit");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }

        static void MigrateSchema4Copy(string path, MechanicalCatalog catalog, string stage)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Schema 5 candidate could not be made self-contained.");
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifySchema4Identity(db);
                    MigrateSchema4Transaction(db, catalog, stage);
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
            FreezeSelectedSchema5(path, catalog);
        }

        static void MigrateSchema4Transaction(SqliteNative db, MechanicalCatalog catalog, string stage)
        {
            var source = ReadSchema4Snapshot(db, catalog);
            var original = Rows(db);
            var rebuilt = source.LoadedProfile == null
                ? Array.Empty<TypedStateRecord>()
                : TypedEngineRebuildRecords.Capture(source.LoadedProfile);
            var cold = Schema4ColdProjection.StripRebuilds(original.Values);
            db.Exec(selectedSchema5Sql);
            InsertSchema5History(db);
            db.Exec("PRAGMA user_version=5");
            FailureInjection?.Invoke(stage + ":ddl");
            if (rebuilt.Length != 0) Schema4CheckoutTables.Insert(db, rebuilt);
            var coldById = cold.ToDictionary(row => row.Id, StringComparer.Ordinal);
            using (var remove = db.Prepare("DELETE FROM state_records WHERE collection=? AND record_key=?"))
            using (var update = db.Prepare("UPDATE state_records SET ordinal=?,payload=? WHERE collection=? AND record_key=?"))
            {
                foreach (var prior in original.Values)
                {
                    if (!coldById.TryGetValue(prior.Id, out var next)) remove.Execute(prior.path, prior.key);
                    else if (prior.order != next.order || prior.json != next.json)
                        update.Execute(next.order, next.json, prior.path, prior.key);
                }
            }
            FailureInjection?.Invoke(stage + ":legacy-stripped");
            var remaining = Rows(db);
            var typed = ReadAllTypedRecords(db);
            var checkout = Schema4CheckoutTables.Read(db);
            bool populated = db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0";
            long generation = VerifyMigrationClock(db, "reset_generation", populated);
            long commit = VerifyMigrationClock(db, "commit_id", populated);
            long revision = VerifyMigrationClock(db, "ledger_revision", populated);
            var history = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, generation, commit, revision);
            var storedIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .ToDictionary(row => (row[0], row[1]), row => row[2]);
            string aggregate = SyncSchema4LegacyIntegrity(db, storedIntegrity, remaining.Values,
                typed.Concat(checkout), history);
            SetMeta(db, "digest_algorithm", "xor-sha256-records-v2");
            SetMeta(db, "records_digest", aggregate);
            FailureInjection?.Invoke(stage + ":integrity-ready");
            if (VerifySelectedAuthorityIdentity(db) != SelectedSchema5Version)
                throw new InvalidDataException("Schema 5 migration history failed validation.");
            var reread = ReadSupportedSelectedSnapshot(db, catalog);
            var reconstructed = reread.LoadedProfile == null
                ? Array.Empty<TypedStateRecord>()
                : TypedEngineRebuildRecords.Capture(reread.LoadedProfile);
            VerifyCheckoutHashes(rebuilt, reconstructed);
            Schema4ColdProjection.VerifyNoRebuilds(Rows(db).Values);
            if (db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                throw new InvalidDataException("Schema 5 migration failed SQLite integrity checks.");
            FailureInjection?.Invoke(stage + ":validated");
        }

        static void InsertSchema5History(SqliteNative db)
        {
            using (var history = db.Prepare("INSERT INTO schema_migrations(version,name,checksum,applied_utc) VALUES(?,?,?,?)"))
                history.Execute(5, TypedEngineRebuildRecords.Schema5MigrationName,
                    TypedEngineRebuildRecords.Schema5MigrationChecksum,
                    RuntimeEntropy.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        static void FinishSelectedSchema5Handoff(string path, string candidate, MechanicalCatalog catalog, HandoffIdentity expected)
        {
            var current = ReadSelectedSchema5(path, catalog);
            RequireSameIdentity(expected, Identity(current, path), "Schema 5 primary is not the exact marked candidate.");
            string backup = path + ".bak";
            string stage = backup + ".schema-5-next";
            try
            {
                CopySelfContained(candidate, stage);
                var staged = VerifyV5Copy(stage, catalog);
                RequireSameIdentity(expected, staged, "Schema 5 recovery copy differs from the handoff candidate.");
                string archived = backup + ".before-schema-5-" + Guid.NewGuid().ToString("N");
                var moved = ArchiveSelectedSidecars(backup, archived);
                try
                {
                    if (File.Exists(backup)) File.Replace(stage, backup, moved.Count == 0 ? null : archived);
                    else File.Move(stage, backup);
                }
                catch
                {
                    RestoreArchivedSidecars(moved);
                    throw;
                }
                var published = VerifyV5Copy(backup, catalog);
                RequireSameIdentity(expected, published, "Published schema 5 backup failed exact verification.");
                FailureInjection?.Invoke("selected-schema5:backup-durable");
                FailureInjection?.Invoke("selected-schema5:before-retire");
                RecordSelectedSchema5Authority(path);
                File.Delete(path + SelectedSchema5HandoffSuffix);
                DeleteFamily(candidate);
            }
            finally { DeleteFamily(stage); }
        }

        static void RestoreMarkedCandidate(string path, string candidate, MechanicalCatalog catalog, HandoffIdentity next)
        {
            var current = VerifyV5Copy(candidate, catalog);
            RequireSameIdentity(next, current, "Marked schema 5 candidate is invalid.");
            if (current.Generation < ResetFloor(path))
                throw new NotSupportedException("Marked schema 5 candidate predates the committed reset floor.");
            string corrupt = path + ".corrupt-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(path, corrupt);
            string stage = path + ".schema-5-restore";
            bool published = false;
            try
            {
                CopySelfContained(candidate, stage);
                if (File.Exists(path)) File.Replace(stage, path, corrupt);
                else File.Move(stage, path);
                published = true;
                Invalidate();
                FailureInjection?.Invoke("selected-schema5:candidate-restored");
            }
            catch
            {
                if (!published) RestoreArchivedSidecars(moved);
                throw;
            }
            finally { DeleteFamily(stage); }
        }

        static void CopySelfContained(string source, string destination)
        {
            DeleteFamily(destination);
            using (var db = new SqliteNative(source, true, create: false)) db.Backup(destination);
            using (var copy = new SqliteNative(destination, create: false))
                if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Selected migration copy could not be made self-contained.");
            if (!IsSelfContainedBackup(destination)) throw new InvalidDataException("Selected migration copy is not self-contained.");
        }

        static void FreezeSelectedSchema5(string path, MechanicalCatalog catalog)
        {
            // Empty staging starts in WAL, so sealing requires a writable handle.
            // This path is only called for private, disposable database copies.
            using (var db = new SqliteNative(path, create: false))
            {
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Selected schema 5 copy could not be made self-contained.");
                db.Exec("BEGIN");
                try
                {
                    VerifySelectedPrimaryRows(db, SelectedSchema5Version);
                    if (catalog != null) ReadSupportedSelectedSnapshot(db, catalog);
                    if (db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                        throw new InvalidDataException("Selected schema 5 copy failed integrity checks.");
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }

        static HandoffIdentity VerifyV4Copy(string path, MechanicalCatalog catalog, HandoffIdentity expected)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db) != 4) throw new InvalidDataException("Schema 4 archive has the wrong version.");
                    var state = ReadSchema4Snapshot(db, catalog);
                    var identity = Identity(state, path, db);
                    RequireSameIdentity(expected, identity, "Schema 4 archive does not exactly match the handoff source.");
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

        static HandoffIdentity VerifyV5Copy(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path) || !IsSelfContainedBackup(path)) throw new InvalidDataException("Schema 5 candidate is missing or not self-contained.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db) != SelectedSchema5Version)
                        throw new InvalidDataException("Schema 5 candidate has the wrong version.");
                    var state = ReadSupportedSelectedSnapshot(db, catalog);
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

        static HandoffIdentity Identity(SqliteStateLoadResult state, string path, SqliteNative db = null)
        {
            if (state == null) throw new InvalidDataException("Selected migration state is missing.");
            if (db == null)
            {
                using (var opened = new SqliteNative(path, true, create: false))
                    return Identity(state, path, opened);
            }
            var owner = state.OwnerReceipt;
            string digest = Meta(db, "records_digest");
            if (owner != null)
                return new HandoffIdentity(state.Generation, state.Commit, owner.LedgerRevision, owner.ContentRevision,
                    owner.PhysicsIdentity, digest);
            long Number(string name) => long.Parse(Meta(db, name) ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture);
            return new HandoffIdentity(state.Generation, state.Commit, Number("ledger_revision"), Number("content_revision"),
                Meta(db, "physics_identity") ?? "", digest);
        }

        static string EncodeHandoff(HandoffIdentity source, HandoffIdentity next)
        {
            string body = string.Join("|", "S09C1", source.Generation.ToString(CultureInfo.InvariantCulture),
                source.Commit.ToString(CultureInfo.InvariantCulture), source.Ledger.ToString(CultureInfo.InvariantCulture),
                source.Content.ToString(CultureInfo.InvariantCulture), source.Physics ?? "", source.Digest,
                next.Generation.ToString(CultureInfo.InvariantCulture), next.Commit.ToString(CultureInfo.InvariantCulture),
                next.Ledger.ToString(CultureInfo.InvariantCulture), next.Content.ToString(CultureInfo.InvariantCulture),
                next.Physics ?? "", next.Digest);
            return body + "|" + Hash(body);
        }

        static Tuple<HandoffIdentity, HandoffIdentity> DecodeHandoff(string value)
        {
            var fields = (value ?? "").Split('|');
            if (fields.Length != 14 || fields[0] != "S09C1" || Hash(string.Join("|", fields.Take(13))) != fields[13])
                throw new InvalidDataException("Selected schema 5 handoff marker is malformed.");
            long L(int i) => long.Parse(fields[i], NumberStyles.Integer, CultureInfo.InvariantCulture);
            var source = new HandoffIdentity(L(1), L(2), L(3), L(4), fields[5], fields[6]);
            var next = new HandoffIdentity(L(7), L(8), L(9), L(10), fields[11], fields[12]);
            if (source.Generation != next.Generation || source.Commit != next.Commit || source.Ledger != next.Ledger ||
                source.Content != next.Content || source.Physics != next.Physics || string.IsNullOrEmpty(source.Digest) || string.IsNullOrEmpty(next.Digest))
                throw new InvalidDataException("Selected schema 5 handoff identities are inconsistent.");
            return Tuple.Create(source, next);
        }

        static void RequireSameOwner(HandoffIdentity a, HandoffIdentity b, string message)
        {
            if (a.Generation != b.Generation || a.Commit != b.Commit || a.Ledger != b.Ledger || a.Content != b.Content || a.Physics != b.Physics)
                throw new InvalidDataException(message);
        }

        static void RequireSameIdentity(HandoffIdentity a, HandoffIdentity b, string message)
        {
            RequireSameOwner(a, b, message);
            if (!string.Equals(a.Digest, b.Digest, StringComparison.Ordinal)) throw new InvalidDataException(message);
        }

        static bool SameIdentity(HandoffIdentity a, HandoffIdentity b)
            => a != null && b != null && a.Generation == b.Generation && a.Commit == b.Commit &&
                a.Ledger == b.Ledger && a.Content == b.Content && a.Physics == b.Physics && a.Digest == b.Digest;

        sealed class HandoffIdentity
        {
            internal readonly long Generation, Commit, Ledger, Content;
            internal readonly string Physics, Digest;
            internal HandoffIdentity(long generation, long commit, long ledger, long content, string physics, string digest)
            { Generation = generation; Commit = commit; Ledger = ledger; Content = content; Physics = physics; Digest = digest; }
        }

        static int SelectedVersion(string path)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                ClassifySelectedSchema4Pragmas(db);
                return VerifySelectedAuthorityIdentity(db);
            }
        }

        static int VerifyMarkedPrimaryHeader(string path, HandoffIdentity predecessor, HandoffIdentity successor)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db);
                    int version = int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
                    var expected = version == 4 ? predecessor : successor;
                    bool DifferentClock(string key, long value) =>
                        long.TryParse(Meta(db, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long observed) && observed != value;
                    bool DifferentText(string key, string value)
                    {
                        string observed = Meta(db, key);
                        return !string.IsNullOrEmpty(observed) && !string.Equals(observed, value, StringComparison.Ordinal);
                    }
                    if (DifferentClock("reset_generation", expected.Generation) || DifferentClock("commit_id", expected.Commit) ||
                        DifferentClock("ledger_revision", expected.Ledger) || DifferentClock("content_revision", expected.Content) ||
                        DifferentText("physics_identity", expected.Physics) || DifferentText("records_digest", expected.Digest))
                        throw new NotSupportedException("Readable primary metadata differs from the migration handoff. Its save was retained.");
                    ValidateSelectedLogicalContract(db);
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static List<KeyValuePair<string, string>> ArchiveSelectedSidecars(string path, string archiveBase)
        {
            var moved = new System.Collections.Generic.List<KeyValuePair<string, string>>();
            try
            {
                foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                {
                    string source = path + suffix;
                    if (!File.Exists(source)) continue;
                    string archived = archiveBase + suffix;
                    File.Move(source, archived);
                    moved.Add(new KeyValuePair<string, string>(source, archived));
                }
                return moved;
            }
            catch { RestoreArchivedSidecars(moved); throw; }
        }

        static void RestoreArchivedSidecars(System.Collections.Generic.IEnumerable<KeyValuePair<string, string>> moved)
        {
            foreach (var item in moved.Reverse())
                if (File.Exists(item.Value) && !File.Exists(item.Key))
                    try { File.Move(item.Value, item.Key); } catch { }
        }

        static void DeleteFamily(string path)
        {
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                try { if (File.Exists(path + suffix)) File.Delete(path + suffix); } catch { }
        }

        static bool TryRestoreNewerSelectedSchema5Backup(string primary, MechanicalCatalog catalog)
        {
            string backup = primary + ".bak";
            if (!File.Exists(backup) || !IsSelfContainedBackup(backup)) return false;
            HandoffIdentity archived;
            try { archived = VerifyV5Copy(backup, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException) { return false; }
            var current = ReadSelectedSchema4Exact(primary, catalog);
            var old = Identity(current, primary);
            if (archived.Generation < old.Generation || archived.Generation < ResetFloor(primary)) return false;
            if (archived.Generation == old.Generation && archived.Commit < old.Commit) return false;
            string stage = primary + ".schema-5-restore";
            string regressed = primary + ".schema-4-regressed-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(primary, regressed);
            bool published = false;
            try
            {
                CopySelfContained(backup, stage);
                if (File.Exists(primary)) File.Replace(stage, primary, regressed);
                else File.Move(stage, primary);
                published = true;
                Invalidate();
                return true;
            }
            catch
            {
                if (!published) RestoreArchivedSidecars(moved);
                throw;
            }
            finally { DeleteFamily(stage); }
        }
    }
}
