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
        internal const int SelectedSchema6Version = 6;
        internal const string SelectedSchema6HandoffSuffix = ".schema-6-handoff";
        internal const string SelectedSchema6CandidateSuffix = ".schema-6-candidate";
        internal const string SelectedSchema6AuthoritySuffix = ".schema-6-authority";
        const string SelectedSchema6Resource = "Persistence/SelectedSave/006-car-paint.sql";
        static string selectedSchema6Sql;

        internal static void PrepareSelectedSchema6()
        {
            PrepareSelectedSchema5();
            if (selectedSchema6Sql != null) return;
            var resource = Resources.Load<TextAsset>(SelectedSchema6Resource);
            if (resource == null || resource.text == null || resource.text.IndexOf('\r') >= 0 ||
                Hash(resource.text) != TypedCarPaintRecord.Schema6MigrationChecksum)
                throw new InvalidDataException("Selected-save schema 6 SQL is missing or does not match its approved UTF-8/LF fixture.");
            selectedSchema6Sql = resource.text;
        }

        internal static void RequirePreparedSelectedSchema6()
        {
            if (migrations == null || selectedSchema4Sql == null || selectedSchema5Sql == null || selectedSchema6Sql == null)
                throw new InvalidOperationException("Prepare selected schema 6 storage on the owner thread before dispatch.");
        }

        internal static SqliteStateLoadResult InstallSelectedSchema6(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema6();
            lock (gate)
            {
                ResumeSelectedSchema6Handoff(path, catalog);
                if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 5 primary is missing.", path);
                int version = SelectedSchema6SourceVersion(path);
                if (version == SelectedSchema6Version)
                {
                    var current = ReadSelectedSchema6(path, catalog);
                    RecordSelectedSchema6Authority(path);
                    return current;
                }
                if (version != SelectedSchema5Version)
                    throw new NotSupportedException("Only the authenticated schema 5 predecessor can be upgraded to schema 6.");
                if (File.Exists(path + SelectedSchema6AuthoritySuffix))
                {
                    if (TryRestoreNewerSelectedSchema6Backup(path, catalog)) return ReadSelectedSchema6(path, catalog);
                    throw new NotSupportedException("An older primary cannot replace this established schema 6 save.");
                }
                ReconcileSelectedSchema6Reset(path, catalog);
                BeginSelectedSchema6Handoff(path, catalog);
                ResumeSelectedSchema6Handoff(path, catalog);
                return ReadSelectedSchema6(path, catalog);
            }
        }

        internal static void RecordSelectedSchema6Authority(string path)
        {
            string authority = path + SelectedSchema6AuthoritySuffix;
            if (!File.Exists(authority)) AtomicText(authority, "6");
        }

        internal static void CreateEmptySchema6Stage(string path)
        {
            RequirePreparedSelectedSchema6();
            CreateEmptySchema5Stage(path);
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifySelectedSchema5Identity(db);
                    db.Exec(selectedSchema6Sql);
                    InsertSchema6History(db);
                    db.Exec("PRAGMA user_version=6");
                    var rows = Rows(db);
                    var typed = ReadAllTypedRecords(db);
                    RebuildIntegrity(db, rows.Values, typed);
                    SetMeta(db, "records_digest", AggregateV2(rows.Values, typed));
                    if (rows.Count != 0 || typed.Length != 0 || VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version ||
                        db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                        throw new InvalidDataException("Empty schema 6 bootstrap failed validation.");
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
            FreezeSelectedSchema6(path, null);
        }

        internal static SqliteStateLoadResult ReadSelectedSchema6(string path, MechanicalCatalog catalog)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    var result = ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema6Version);
                    if (result.Generation < ResetFloor(path)) throw new NotSupportedException("Selected schema 6 save predates the committed reset floor.");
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

        // Public handoff and private backup/recovery staging share the same
        // authenticated schema-5→6 transaction; only their surrounding fences differ.
        internal static void MigrateSchema5Copy(string path, MechanicalCatalog catalog, string stage)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Schema 6 candidate could not be made self-contained.");
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    MigrateSchema5Transaction(db, catalog, stage);
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
            FreezeSelectedSchema6(path, catalog);
        }

        static void MigrateSchema5Transaction(SqliteNative db, MechanicalCatalog catalog, string stage)
        {
            var source = ReadSelectedSchema5InTransaction(db, catalog);
            var tuneBefore = CaptureTuneProof(source.LoadedProfile);
            var original = Rows(db);
            var priorTypedIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .Where(row => row[0] != "legacy").ToDictionary(row => (row[0], row[1]), row => row[2]);
            TypedStateRecord[] paints = source.LoadedProfile == null
                ? Array.Empty<TypedStateRecord>() : TypedCarPaintProjection.Capture(source.LoadedProfile);
            if (source.LoadedProfile != null)
            {
                var ids = source.LoadedProfile.cars.Select(car => car.instanceId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                var paintIds = paints.Select(row => row.RecordKey).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                if (!ids.SequenceEqual(paintIds, StringComparer.Ordinal))
                    throw new InvalidDataException("Schema 5 decoder did not produce exactly one effective paint value per owned car.");
                foreach (var row in paints) TypedCarPaintRecord.Restore(row);
            }
            var cold = Schema4ColdProjection.StripCarPaint(original.Values);
            db.Exec(selectedSchema6Sql);
            InsertSchema6History(db);
            db.Exec("PRAGMA user_version=6");
            FailureInjection?.Invoke(stage + ":ddl");
            Schema4CheckoutTables.Insert(db, paints);
            var coldById = cold.ToDictionary(row => row.Id, StringComparer.Ordinal);
            using (var remove = db.Prepare("DELETE FROM state_records WHERE collection=? AND record_key=?"))
            using (var update = db.Prepare("UPDATE state_records SET ordinal=?,payload=? WHERE collection=? AND record_key=?"))
            {
                foreach (var prior in original.Values)
                {
                    if (!coldById.TryGetValue(prior.Id, out var next)) remove.Execute(prior.path, prior.key);
                    else if (prior.order != next.order || prior.json != next.json) update.Execute(next.order, next.json, prior.path, prior.key);
                }
            }
            FailureInjection?.Invoke(stage + ":legacy-stripped");
            var residual = Rows(db);
            var typed = ReadAllTypedRecords(db);
            var checkout = Schema4CheckoutTables.Read(db);
            bool populated = db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0";
            long generation = VerifyMigrationClock(db, "reset_generation", populated);
            long commit = VerifyMigrationClock(db, "commit_id", populated);
            long revision = VerifyMigrationClock(db, "ledger_revision", populated);
            var history = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, generation, commit, revision);
            if (generation != source.Generation || commit != source.Commit || revision != (source.LoadedProfile?.revision ?? 0))
                throw new InvalidDataException("Schema 6 migration changed the selected save clocks.");
            var storedIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .ToDictionary(row => (row[0], row[1]), row => row[2]);
            string aggregate = SyncSchema4LegacyIntegrity(db, storedIntegrity, residual.Values, typed.Concat(checkout), history);
            var finalTypedIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .Where(row => row[0] != "legacy" && row[0] != TypedCarPaintRecord.Table)
                .ToDictionary(row => (row[0], row[1]), row => row[2]);
            if (priorTypedIntegrity.Count != finalTypedIntegrity.Count ||
                !priorTypedIntegrity.All(row => finalTypedIntegrity.TryGetValue(row.Key, out string hash) && hash == row.Value))
                throw new InvalidDataException("Schema 6 migration changed previously authenticated typed rows or receipts.");
            SetMeta(db, "digest_algorithm", "xor-sha256-records-v2");
            SetMeta(db, "records_digest", aggregate);
            FailureInjection?.Invoke(stage + ":integrity-ready");
            if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version)
                throw new InvalidDataException("Schema 6 migration history failed validation.");
            var reread = ReadSupportedSelectedSnapshot(db, catalog);
            TypedStateRecord[] restored = reread.LoadedProfile == null
                ? Array.Empty<TypedStateRecord>() : TypedCarPaintProjection.Capture(reread.LoadedProfile);
            if (!SameTypedRows(paints, restored)) throw new InvalidDataException("Schema 6 migration changed effective car paint values.");
            if (!SameTypedRows(tuneBefore, CaptureTuneProof(reread.LoadedProfile)))
                throw new InvalidDataException("Schema 6 migration changed a saved car or stored-engine tune.");
            if (db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                throw new InvalidDataException("Schema 6 migration failed SQLite integrity checks.");
            FailureInjection?.Invoke(stage + ":validated");
        }

        static bool SameTypedRows(TypedStateRecord[] left, TypedStateRecord[] right)
        {
            if (left.Length != right.Length) return false;
            var expected = left.ToDictionary(row => row.RecordKey, row => row.HashHex(), StringComparer.Ordinal);
            return right.All(row => expected.TryGetValue(row.RecordKey, out string hash) && hash == row.HashHex());
        }

        static TypedStateRecord[] CaptureTuneProof(PlayerProfile profile)
        {
            if (profile == null) return Array.Empty<TypedStateRecord>();
            return profile.cars.Select(car => TypedActiveTuneRecord.Capture(car.instanceId, car.tune))
                .Concat(profile.engines.Select(engine => TypedActiveTuneRecord.Capture(engine.instanceId, engine.tune))).ToArray();
        }

        static SqliteStateLoadResult ReadSelectedSchema5InTransaction(SqliteNative db, MechanicalCatalog catalog)
        {
            if (VerifySelectedAuthorityIdentity(db) != SelectedSchema5Version)
                throw new NotSupportedException("Schema 6 migration requires the exact schema 5 source.");
            return ReadSupportedSelectedSnapshot(db, catalog);
        }

        static void InsertSchema6History(SqliteNative db)
        {
            using (var history = db.Prepare("INSERT INTO schema_migrations(version,name,checksum,applied_utc) VALUES(?,?,?,?)"))
                history.Execute(6, TypedCarPaintRecord.Schema6MigrationName, TypedCarPaintRecord.Schema6MigrationChecksum,
                    RuntimeEntropy.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        static HandoffIdentity VerifyV6Copy(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path) || !IsSelfContainedBackup(path)) throw new InvalidDataException("Schema 6 candidate is missing or not self-contained.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version) throw new InvalidDataException("Schema 6 candidate has the wrong version.");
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

        static void FreezeSelectedSchema6(string path, MechanicalCatalog catalog)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete") throw new IOException("Selected schema 6 copy could not be made self-contained.");
                db.Exec("BEGIN");
                try
                {
                    VerifySelectedPrimaryRows(db, SelectedSchema6Version);
                    if (catalog != null) ReadSupportedSelectedSnapshot(db, catalog);
                    db.Exec("COMMIT");
                }
                catch { if (db.IsInTransaction) db.Exec("ROLLBACK"); throw; }
            }
            if (!IsSelfContainedBackup(path)) throw new InvalidDataException("Selected schema 6 copy is not self-contained.");
        }

        static void VerifySelectedSchema5Identity(SqliteNative db)
        {
            if (VerifySelectedAuthorityIdentity(db) != SelectedSchema5Version)
                throw new InvalidDataException("Expected the exact schema 5 predecessor.");
        }

        static int SelectedSchema6SourceVersion(string path)
        {
            if (!IsDatabase(path)) throw new InvalidDataException("Selected primary has a damaged SQLite header.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db);
                    int version = VerifySelectedAuthorityIdentity(db);
                    ValidateSelectedLogicalContract(db);
                    if (version != SelectedSchema5Version && version != SelectedSchema6Version)
                        throw new NotSupportedException("Selected schema 6 installation accepts only schema 5 or schema 6.");
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void ReconcileSelectedSchema6Reset(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path + ".reset-intent")) return;
            using var db = new SqliteNative(path, create: false);
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                var state = ReadSelectedSchema5InTransaction(db, catalog);
                ResolveResetIntent(path, state.Generation, state.Commit);
                if (state.Generation < ResetFloor(path)) throw new InvalidDataException("Schema 5 primary predates the committed reset floor.");
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static bool TryRestoreNewerSelectedSchema6Backup(string primary, MechanicalCatalog catalog)
        {
            string backup = primary + ".bak";
            if (!File.Exists(backup) || !IsSelfContainedBackup(backup)) return false;
            HandoffIdentity archived;
            try { archived = VerifyV6Copy(backup, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException) { return false; }
            HandoffIdentity current;
            // This primary is evidence for the comparison. Its age may be the
            // reason that only the v6 recovery copy is eligible for publication.
            using (var db = new SqliteNative(primary, true, create: false))
            {
                db.Exec("BEGIN");
                try { current = Identity(ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema5Version), primary, db); }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            if (archived.Generation < current.Generation || archived.Generation < ResetFloor(primary) ||
                archived.Generation == current.Generation && archived.Commit < current.Commit) return false;
            if (archived.Generation == current.Generation && archived.Commit == current.Commit)
                RequireSameOwner(current, archived, "Schema 6 backup does not belong to the exact schema 5 transaction being restored.");
            string stage = primary + ".schema-6-restore";
            string displaced = primary + ".schema-5-regressed-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(primary, displaced);
            bool published = false;
            try
            {
                CopySelfContained(backup, stage);
                RequireSameIdentity(archived, VerifyV6Copy(stage, catalog), "Schema 6 recovery copy changed before restore.");
                if (archived.Generation < ResetFloor(primary)) throw new NotSupportedException("Schema 6 recovery copy predates the committed reset floor.");
                if (File.Exists(primary)) File.Replace(stage, primary, displaced); else File.Move(stage, primary);
                published = true;
                Invalidate();
                RecordSelectedSchema6Authority(primary);
                return true;
            }
            catch { if (!published) RestoreArchivedSidecars(moved); throw; }
            finally { DeleteFamily(stage); }
        }

        static void BeginSelectedSchema6Handoff(string path, MechanicalCatalog catalog)
        {
            if (File.Exists(path + SelectedSchema6HandoffSuffix)) throw new InvalidDataException("An unresolved schema 6 handoff already exists.");
            string archive = path + ".schema-5.bak";
            string candidate = path + SelectedSchema6CandidateSuffix;
            string archiveStage = archive + ".next", candidateStage = candidate + ".next";
            try
            {
                var state = ReadSelectedSchema5(path, catalog);
                if (state.Generation < ResetFloor(path)) throw new InvalidDataException("Schema 5 primary predates the committed reset floor.");
                var source = Identity(state, path);
                CopySelfContained(path, candidateStage);
                MigrateSchema5Copy(candidateStage, catalog, "selected-schema6:candidate");
                var next = VerifyV6Copy(candidateStage, catalog);
                RequireSameOwner(source, next, "Schema 6 candidate changed the player transaction identity.");
                RequireReplaceableSchema6Backup(path, source, next);
                if (next.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 6 candidate predates the committed reset floor.");
                PublishSelectedHandoffArchive(path, archive, archiveStage,
                    staged => RequireSameIdentity(source, VerifyV5Copy(staged, catalog),
                        "Schema 5 archive does not exactly match the handoff source."), "selected-schema6:v5-archive-durable");
                if (File.Exists(candidate)) File.Delete(candidate);
                File.Move(candidateStage, candidate);
                FailureInjection?.Invoke("selected-schema6:candidate-durable");
                AtomicText(path + SelectedSchema6HandoffSuffix, EncodeHandoff(source, next));
                FailureInjection?.Invoke("selected-schema6:marker-durable");
                ApplyMarkedSelectedSchema6(path, catalog, source, next);
            }
            finally { DeleteFamily(archiveStage); DeleteFamily(candidateStage); }
        }

        static void PublishSelectedHandoffArchive(string source, string archive, string stage,
            Action<string> verify, string durableHook)
        {
            CopySelfContained(source, stage);
            verify(stage);
            if (File.Exists(archive)) File.Replace(stage, archive, null);
            else File.Move(stage, archive);
            FailureInjection?.Invoke(durableHook);
        }

        internal static void ResumeSelectedSchema6Handoff(string path, MechanicalCatalog catalog)
        {
            string marker = path + SelectedSchema6HandoffSuffix;
            if (!File.Exists(marker)) return;
            var pair = DecodeHandoff(File.ReadAllText(marker, System.Text.Encoding.UTF8));
            var source = pair.Item1; var next = pair.Item2;
            RequireSameOwner(source, next, "Schema 6 handoff marker describes different player transactions.");
            RequireReplaceableSchema6Backup(path, source, next);
            string candidate = path + SelectedSchema6CandidateSuffix;
            HandoffIdentity candidateIdentity;
            try { candidateIdentity = VerifyV6Copy(candidate, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException)
            {
                RegenerateSelectedSchema6Candidate(path, candidate, catalog, source, next);
                candidateIdentity = VerifyV6Copy(candidate, catalog);
            }
            RequireSameIdentity(next, candidateIdentity, "Schema 6 candidate no longer matches its durable marker.");
            if (IsDatabase(path))
            {
                int version;
                HandoffIdentity current;
                try
                {
                    version = VerifySelectedSchema6MarkedHeader(path, source, next);
                    current = version == SelectedSchema5Version ? Identity(ReadSelectedSchema5(path, catalog), path) :
                        version == SelectedSchema6Version ? Identity(ReadSelectedSchema6(path, catalog), path) :
                        throw new NotSupportedException("Selected primary has an unsupported schema during schema 6 handoff.");
                }
                catch (NotSupportedException) { throw; }
                catch (InvalidDataException) { RestoreSelectedSchema6Candidate(path, candidate, catalog, next); version = SelectedSchema6Version; current = next; }
                catch (IOException) { RestoreSelectedSchema6Candidate(path, candidate, catalog, next); version = SelectedSchema6Version; current = next; }
                if (version == SelectedSchema5Version)
                {
                    if (!SameIdentity(source, current)) throw new NotSupportedException("Readable schema 5 primary advanced after handoff preparation.");
                    ApplyMarkedSelectedSchema6(path, catalog, source, next);
                }
                else if (!SameIdentity(next, current)) throw new NotSupportedException("Readable schema 6 primary does not match the handoff marker.");
            }
            else RestoreSelectedSchema6Candidate(path, candidate, catalog, next);
            FinishSelectedSchema6Handoff(path, candidate, catalog, source, next);
        }

        static void RegenerateSelectedSchema6Candidate(string primary, string candidate, MechanicalCatalog catalog, HandoffIdentity source, HandoffIdentity next)
        {
            if (!IsDatabase(primary)) throw new InvalidDataException("Schema 6 candidate is corrupt and no readable primary can reproduce it.");
            int version = SelectedSchema6SourceVersion(primary);
            HandoffIdentity identity = version == SelectedSchema5Version ? Identity(ReadSelectedSchema5(primary, catalog), primary) :
                version == SelectedSchema6Version ? Identity(ReadSelectedSchema6(primary, catalog), primary) :
                throw new NotSupportedException("Selected primary cannot regenerate the schema 6 candidate.");
            if (!(version == SelectedSchema5Version && SameIdentity(source, identity) || version == SelectedSchema6Version && SameIdentity(next, identity)))
                throw new NotSupportedException("Readable primary does not match the schema 6 handoff identities.");
            string stage = candidate + ".repair";
            try
            {
                CopySelfContained(primary, stage);
                if (version == SelectedSchema5Version) MigrateSchema5Copy(stage, catalog, "selected-schema6:candidate-repair");
                RequireSameIdentity(next, VerifyV6Copy(stage, catalog), "Regenerated schema 6 candidate differs from its marked identity.");
                DeleteFamily(candidate); File.Move(stage, candidate);
                FailureInjection?.Invoke("selected-schema6:candidate-regenerated");
            }
            finally { DeleteFamily(stage); }
        }

        static void ApplyMarkedSelectedSchema6(string path, MechanicalCatalog catalog, HandoffIdentity source, HandoffIdentity next)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    var locked = ReadSelectedSchema5InTransaction(db, catalog);
                    if (!SameIdentity(source, Identity(locked, path, db))) throw new NotSupportedException("Schema 5 primary changed after the schema 6 handoff marker was written.");
                    MigrateSchema5Transaction(db, catalog, "selected-schema6:primary");
                    var migrated = ReadSupportedSelectedSnapshot(db, catalog);
                    RequireSameIdentity(next, Identity(migrated, path, db), "Schema 6 primary differs from the authenticated candidate.");
                    FailureInjection?.Invoke("selected-schema6:before-primary-commit");
                    if (migrated.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 6 handoff would cross a newer reset floor.");
                    db.Exec("COMMIT"); Invalidate();
                    FailureInjection?.Invoke("selected-schema6:after-primary-commit");
                }
                catch { if (db.IsInTransaction) db.Exec("ROLLBACK"); throw; }
            }
        }

        static int VerifySelectedSchema6MarkedHeader(string path, HandoffIdentity predecessor, HandoffIdentity successor)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db);
                    int version = int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
                    if (version != SelectedSchema5Version && version != SelectedSchema6Version)
                        throw new NotSupportedException("Selected primary has an unsupported schema during schema 6 handoff.");
                    var expected = version == SelectedSchema5Version ? predecessor : successor;
                    bool DifferentLong(string key, long value) => long.TryParse(Meta(db, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long observed) && observed != value;
                    bool DifferentText(string key, string value) => !string.IsNullOrEmpty(Meta(db, key)) && !string.Equals(Meta(db, key), value, StringComparison.Ordinal);
                    if (DifferentLong("reset_generation", expected.Generation) || DifferentLong("commit_id", expected.Commit) ||
                        DifferentLong("ledger_revision", expected.Ledger) || DifferentLong("content_revision", expected.Content) ||
                        DifferentText("physics_identity", expected.Physics) || DifferentText("records_digest", expected.Digest))
                        throw new NotSupportedException("Readable primary metadata differs from the schema 6 handoff identities; its save was retained.");
                    ValidateSelectedLogicalContract(db);
                    VerifySelectedAuthorityIdentity(db);
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void RestoreSelectedSchema6Candidate(string path, string candidate, MechanicalCatalog catalog, HandoffIdentity next)
        {
            RequireSameIdentity(next, VerifyV6Copy(candidate, catalog), "Marked schema 6 candidate is invalid.");
            if (next.Generation < ResetFloor(path)) throw new NotSupportedException("Marked schema 6 candidate predates the committed reset floor.");
            string corrupt = path + ".corrupt-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(path, corrupt);
            string stage = path + ".schema-6-restore"; bool published = false;
            try
            {
                CopySelfContained(candidate, stage);
                if (File.Exists(path)) File.Replace(stage, path, corrupt); else File.Move(stage, path);
                published = true; Invalidate(); FailureInjection?.Invoke("selected-schema6:candidate-restored");
            }
            catch { if (!published) RestoreArchivedSidecars(moved); throw; }
            finally { DeleteFamily(stage); }
        }

        static void RequireReplaceableSchema6Backup(string primary, HandoffIdentity source, HandoffIdentity successor)
        {
            string backup = primary + ".bak";
            if (!IsDatabase(backup)) return;
            try
            {
                using var db = new SqliteNative(backup, true, create: false);
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db);
                    int version = int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
                    if (!long.TryParse(Meta(db, "reset_generation"), NumberStyles.None, CultureInfo.InvariantCulture, out long generation) ||
                        !long.TryParse(Meta(db, "commit_id"), NumberStyles.None, CultureInfo.InvariantCulture, out long commit)) return;
                    if (generation > successor.Generation || generation == successor.Generation && commit > successor.Commit)
                        throw new NotSupportedException("Schema 6 handoff cannot replace an advanced recovery copy.");
                    if (generation != successor.Generation || commit != successor.Commit || version == CheckoutSchema) return;
                    string digest = Meta(db, "records_digest");
                    var expected = version == SelectedSchema5Version ? source : successor;
                    if (!string.IsNullOrEmpty(digest) && digest != expected.Digest)
                        throw new NotSupportedException("Schema 6 handoff cannot replace a different recovery copy at the same commit.");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            catch (IOException)
            {
                // An unreadable copy cannot supersede the authenticated candidate.
            }
        }

        static void FinishSelectedSchema6Handoff(string path, string candidate, MechanicalCatalog catalog,
            HandoffIdentity source, HandoffIdentity expected)
        {
            RequireSameIdentity(expected, Identity(ReadSelectedSchema6(path, catalog), path), "Schema 6 primary is not the exact marked candidate.");
            string backup = path + ".bak", stage = backup + ".schema-6-next";
            try
            {
                CopySelfContained(candidate, stage);
                RequireSameIdentity(expected, VerifyV6Copy(stage, catalog), "Schema 6 recovery copy differs from the handoff candidate.");
                RequireReplaceableSchema6Backup(path, source, expected);
                string archived = backup + ".before-schema-6-" + Guid.NewGuid().ToString("N");
                var moved = ArchiveSelectedSidecars(backup, archived);
                try { if (File.Exists(backup)) File.Replace(stage, backup, moved.Count == 0 ? null : archived); else File.Move(stage, backup); }
                catch { RestoreArchivedSidecars(moved); throw; }
                RequireSameIdentity(expected, VerifyV6Copy(backup, catalog), "Published schema 6 backup failed exact verification.");
                FailureInjection?.Invoke("selected-schema6:backup-durable");
                FailureInjection?.Invoke("selected-schema6:before-retire");
                RecordSelectedSchema6Authority(path);
                File.Delete(path + SelectedSchema6HandoffSuffix);
                DeleteFamily(candidate);
            }
            finally { DeleteFamily(stage); }
        }
    }
}
