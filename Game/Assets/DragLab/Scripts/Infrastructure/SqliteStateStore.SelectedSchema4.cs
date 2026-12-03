using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        const string SelectedSchema4Resource = "Persistence/SelectedSave/004-checkout-authority.sql";
        static readonly string[] SelectedSaveFamilySuffixes = { "", ".bak", ".schema-3.bak", ".schema-4.bak", "-wal", "-shm", "-journal",
            ".reset-generation", ".reset-intent", ".reset-generation.tmp", ".reset-intent.tmp", ".backup-next" };
        static string selectedSchema4Sql;

        // Call on the owner thread before a selected-save worker is scheduled.
        internal static void PrepareSelectedSchema4()
        {
            Prepare();
            if (selectedSchema4Sql != null) return;
            var resource = Resources.Load<TextAsset>(SelectedSchema4Resource);
            if (resource == null || resource.text == null || resource.text.IndexOf('\r') >= 0 ||
                Hash(resource.text) != Schema4MigrationChecksum)
                throw new InvalidDataException("Selected-save schema 4 SQL is missing or does not match the approved UTF-8/LF fixture.");
            selectedSchema4Sql = resource.text;
        }

        // Worker-safe. Existing primaries use the authenticated schema 4 writer;
        // the first save is completed in a disposable sibling before publication.
        internal static void WriteSelectedSchema4(string path, Snapshot snapshot, bool reset = false)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (snapshot.Schema4Rows == null || snapshot.rows == null || snapshot.typedData == null)
                throw new InvalidOperationException("A selected schema 4 save requires an owner-thread schema 4 snapshot.");
            string migrationSql = selectedSchema4Sql;
            if (migrationSql == null)
                throw new InvalidOperationException("Prepare selected schema 4 storage on the owner thread before dispatch.");

            path = Path.GetFullPath(path);
            if (File.Exists(path))
            {
                WriteSchema4Legacy(path, snapshot, reset);
                return;
            }

            if (reset) throw new NotSupportedException("A missing selected save cannot be initialized as a reset.");
            EnsureMissingSelectedSaveFamily(path);
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string stage = path + ".selected-stage-" + Guid.NewGuid().ToString("N");
            try
            {
                CreateEmptySchema4Stage(stage, migrationSql);
                WriteSchema4Legacy(stage, snapshot, false);
                FreezeAndVerifySelectedSchema4(stage);
                string stagedBackup = stage + ".bak";
                bool hasBackup = File.Exists(stagedBackup) && IsSelfContainedBackup(stagedBackup) &&
                    VerifySelectedSchema4Copy(stagedBackup, allowMissingCatalog: true);
                FailureInjection?.Invoke("selected-schema4:before-publish");

                // Move never overwrites an existing destination. The caller's slot
                // lease serializes this publish check with all selected-save writers.
                EnsureMissingSelectedSaveFamily(path);
                File.Move(stage, path);
                Invalidate();
                try { SetSelectedSchema4Wal(path); }
                catch (Exception error)
                {
                    // Publication already committed the save. WAL setup is a
                    // recovery warning, never a false failed-save acknowledgement.
                    backupWarning = "Save committed; WAL setup failed: " + error.Message;
                }
                if (hasBackup)
                {
                    try
                    {
                        if (!File.Exists(path + ".bak")) File.Move(stagedBackup, path + ".bak");
                        else backupWarning = "Save committed; an existing recovery copy was left untouched.";
                    }
                    catch (Exception error)
                    {
                        // The primary is already durable. A backup publication issue
                        // must not turn a committed first save into failure.
                        backupWarning = "Save committed; initial recovery copy could not be published: " + error.Message;
                    }
                }
                else backupWarning = "Save committed; initial recovery copy is unavailable.";
            }
            catch
            {
                snapshot.committed = 0;
                snapshot.OwnerReceipt = null;
                throw;
            }
            finally { DeleteSelectedStageFamily(stage); }
        }

        // Strict selected-primary read. It uses a write lock only to reconcile a
        // reset intent against the exact pinned schema 4 clocks.
        internal static SqliteStateLoadResult ReadSelectedSchema4(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            Prepare();
            if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 4 primary is missing.", path);
            long initialMarkerFloor = ReadSelectedResetMarker(path);
            lock (gate)
            {
                // A rejected future save must never be opened read-write, even
                // briefly. Closing such a connection could checkpoint its WAL.
                ClassifySelectedPrimary(path);
                SqliteStateLoadResult result;
                using (var db = OpenSelectedSchema4Writer(path))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    try
                    {
                        var state = ReadValidatedSelectedSchema4(db, catalog);
                        ResolveResetIntent(path, state.Generation, state.Commit);
                        long finalFloor = ResetFloor(path);
                        if (state.Generation < Math.Max(initialMarkerFloor, finalFloor))
                            throw new InvalidDataException("Selected primary predates the committed reset floor.");
                        db.Exec("COMMIT");
                        try { EnableSelectedSchema4Wal(db); }
                        catch (Exception error) { backupWarning = "Selected save loaded; WAL setup failed: " + error.Message; }
                        result = state;
                    }
                    catch
                    {
                        if (db.IsInTransaction) db.Exec("ROLLBACK");
                        throw;
                    }
                }
                return result;
            }
        }

        // Restore only a verified, self-contained current schema 4 copy. Incompatible
        // and future primary headers are classified before a backup is considered.
        internal static SqliteStateLoadResult RecoverSelectedSchema4(string primary, string backup, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(primary)) throw new ArgumentException("A selected primary path is required.", nameof(primary));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            primary = Path.GetFullPath(primary);
            backup = string.IsNullOrWhiteSpace(backup) ? primary + ".bak" : Path.GetFullPath(backup);
            if (!string.Equals(backup, primary + ".bak", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Selected recovery must use the canonical .bak path.");
            Prepare();
            long initialMarkerFloor = ReadSelectedResetMarker(primary);
            lock (gate)
            {
                if (File.Exists(primary))
                {
                    try
                    {
                        ClassifySelectedPrimary(primary);
                        try { return ReadSelectedSchema4(primary, catalog); }
                        catch (Exception error) when (error is IOException || error is InvalidDataException)
                        {
                            // A recognizable current-format primary with damaged
                            // rows can use the authenticated recovery copy.
                        }
                    }
                    catch (NotSupportedException) { throw; }
                    catch (InvalidDataException)
                    {
                        // A damaged SQLite header can use the authenticated copy.
                    }
                    catch (IOException)
                    {
                        // SQLite could not parse a damaged current-namespace primary.
                    }
                }
                if (!File.Exists(backup)) throw new FileNotFoundException("No selected schema 4 recovery copy is available.", backup);
                if (!IsSelfContainedBackup(backup)) throw new InvalidDataException("Selected recovery copy is not self-contained.");

                string temporary = primary + ".selected-recover-" + Guid.NewGuid().ToString("N");
                string corrupt = primary + ".corrupt-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                var moved = new List<KeyValuePair<string, string>>();
                try
                {
                    using (var source = new SqliteNative(backup, true, create: false)) source.Backup(temporary);
                    if (!IsSelfContainedBackup(temporary))
                        throw new InvalidDataException("Selected recovery copy is not self-contained after staging.");
                    SqliteStateLoadResult recovered;
                    using (var staged = new SqliteNative(temporary, true, create: false))
                    {
                        ClassifySelectedSchema4Pragmas(staged);
                        staged.Exec("BEGIN");
                        try
                        {
                            recovered = ReadValidatedSelectedSchema4(staged, catalog);
                            if (recovered.Generation < Math.Max(initialMarkerFloor, ResetFloor(primary)))
                                throw new NotSupportedException("Selected recovery copy predates the committed reset floor.");
                            staged.Exec("COMMIT");
                        }
                        catch
                        {
                            if (staged.IsInTransaction) staged.Exec("ROLLBACK");
                            throw;
                        }
                    }
                    foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                    {
                        string sidecar = primary + suffix;
                        if (!File.Exists(sidecar)) continue;
                        string archived = corrupt + suffix;
                        File.Move(sidecar, archived);
                        moved.Add(new KeyValuePair<string, string>(sidecar, archived));
                    }
                    if (recovered.Generation < Math.Max(initialMarkerFloor, ResetFloor(primary)))
                        throw new NotSupportedException("Selected recovery copy predates the committed reset floor.");
                    if (File.Exists(primary)) File.Replace(temporary, primary, corrupt);
                    else File.Move(temporary, primary);
                    Invalidate();
                    try { SetSelectedSchema4Wal(primary); }
                    catch (Exception error) { backupWarning = "Recovery committed; WAL setup failed: " + error.Message; }
                    return recovered;
                }
                catch
                {
                    foreach (var item in moved.AsEnumerable().Reverse())
                        if (File.Exists(item.Value) && !File.Exists(item.Key))
                            try { File.Move(item.Value, item.Key); } catch { }
                    throw;
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }

        static SqliteNative OpenSelectedSchema4Writer(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 4 database is missing.", path);
            return new SqliteNative(path, create: false);
        }

        static void SetSelectedSchema4Wal(string path)
        {
            using (var db = OpenSelectedSchema4Writer(path)) EnableSelectedSchema4Wal(db);
        }

        static void EnableSelectedSchema4Wal(SqliteNative db)
        {
            if (string.Equals(db.Scalar("PRAGMA journal_mode"), "wal", StringComparison.OrdinalIgnoreCase)) return;
            if (!string.Equals(db.Scalar("PRAGMA journal_mode=WAL"), "wal", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Selected schema 4 primary could not enter WAL mode.");
        }

        static void ClassifySelectedSchema4Pragmas(SqliteNative db)
        {
            string app = db.Scalar("PRAGMA application_id");
            string version = db.Scalar("PRAGMA user_version");
            if (app != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new NotSupportedException("Selected save belongs to an unknown application format.");
            if (!int.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed != 4)
                throw new NotSupportedException(parsed > 4 ? "Selected save uses a future schema." : "Selected save is not schema 4.");
        }

        static void ValidateSelectedSchema4Identity(SqliteNative db)
        {
            ClassifySelectedSchema4Pragmas(db);
            ValidateSelectedLogicalContract(db);
            VerifySchema4Identity(db);
        }

        static void ValidateSelectedLogicalContract(SqliteNative db)
        {
            string contract = Meta(db, "profile_contract");
            if (!int.TryParse(contract, NumberStyles.Integer, CultureInfo.InvariantCulture, out int savedContract) || savedContract < 0)
                throw new InvalidDataException("Selected save has a damaged logical profile contract.");
            if (savedContract != MechanicsOwnership.SaveVersion)
                throw new NotSupportedException("Selected save uses an incompatible logical profile contract.");
        }

        static SqliteStateLoadResult ReadValidatedSelectedSchema4(SqliteNative db, MechanicalCatalog catalog)
        {
            ValidateSelectedSchema4Identity(db);
            try { return ReadSchema4Snapshot(db, catalog); }
            catch (NotSupportedException error)
            {
                throw new InvalidDataException("Current save state does not match its authenticated format.", error);
            }
        }

        static void ClassifySelectedPrimary(string path)
        {
            if (!IsDatabase(path))
                throw new InvalidDataException("Selected primary has a damaged SQLite header.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db);
                    ValidateSelectedLogicalContract(db);
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static long ReadSelectedResetMarker(string path)
        {
            string marker = Primary(path) + ".reset-generation";
            if (!File.Exists(marker)) return 0;
            if (!long.TryParse(File.ReadAllText(marker, System.Text.Encoding.UTF8), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out long floor) || floor < 0)
                throw new InvalidDataException("Selected reset-generation marker is invalid.");
            return floor;
        }

        static void EnsureMissingSelectedSaveFamily(string path)
        {
            if (HasSelectedSaveFamily(path))
                throw new IOException("A selected-save file already exists; first-save bootstrap is unavailable.");
        }

        internal static bool HasSelectedSaveFamily(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            path = Path.GetFullPath(path);
            return SelectedSaveFamilySuffixes.Any(suffix => File.Exists(path + suffix));
        }

        static void CreateEmptySchema4Stage(string path, string migrationSql)
        {
            using (Open(path)) { }
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifySchema3Identity(db);
                    var source = ReadStateSnapshot(db, null, null, out var legacy, true, true);
                    if (source.TypedData == null || source.TypedData.Economy != null || legacy.Count != 0 ||
                        db.Scalar("SELECT COUNT(*) FROM pending_checkpoints") != "0")
                        throw new InvalidDataException("Disposable schema 3 bootstrap is not empty.");
                    db.Exec(migrationSql);
                    using (var history = db.Prepare("INSERT INTO schema_migrations(version,name,checksum,applied_utc) VALUES(?,?,?,?)"))
                        history.Execute(4, Schema4MigrationName, Schema4MigrationChecksum,
                            RuntimeEntropy.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    db.Exec("PRAGMA user_version=4; DROP VIEW IF EXISTS owned_parts;");
                    var rows = Rows(db);
                    var typed = ReadAllTypedRecords(db);
                    if (rows.Count != 0 || typed.Length != 0 || db.Query("PRAGMA foreign_key_check").Count != 0)
                        throw new InvalidDataException("Empty schema 4 bootstrap unexpectedly contains profile state.");
                    RebuildIntegrity(db, rows.Values, typed);
                    SetMeta(db, "digest_algorithm", "xor-sha256-records-v2");
                    SetMeta(db, "records_digest", AggregateV2(rows.Values, typed));
                    VerifySchema4Identity(db);
                    if (db.Scalar("PRAGMA quick_check") != "ok" || !EmptyTypedBootstrap(db, rows.Count,
                        long.Parse(Meta(db, "commit_id") ?? "0", CultureInfo.InvariantCulture),
                        long.Parse(Meta(db, "reset_generation") ?? "0", CultureInfo.InvariantCulture)))
                        throw new InvalidDataException("Disposable empty schema 4 bootstrap failed validation.");
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }

        static void FreezeAndVerifySelectedSchema4(string path)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                ClassifySelectedSchema4Pragmas(db);
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Selected first-save stage could not be made self-contained.");
                db.Exec("BEGIN");
                try
                {
                    ValidateSelectedSchema4Identity(db);
                    VerifySchema4PrimaryRows(db);
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                if (File.Exists(path + suffix)) throw new IOException("Selected first-save stage retained a SQLite sidecar.");
        }

        static bool VerifySelectedSchema4Copy(string path, bool allowMissingCatalog, MechanicalCatalog catalog = null)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ValidateSelectedSchema4Identity(db);
                    if (catalog != null) ReadSchema4Snapshot(db, catalog);
                    else VerifySchema4PrimaryRows(db);
                    db.Exec("COMMIT");
                    return true;
                }
                catch (Exception error)
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    if (allowMissingCatalog && (error is IOException || error is InvalidDataException)) return false;
                    throw;
                }
            }
        }

        static void VerifySchema4PrimaryRows(SqliteNative db)
        {
            VerifySchema4Identity(db);
            if (db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                throw new InvalidDataException("Selected schema 4 database failed SQLite integrity checks.");
            bool populated = db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0";
            long generation = VerifyMigrationClock(db, "reset_generation", populated);
            long commit = VerifyMigrationClock(db, "commit_id", populated);
            long revision = VerifyMigrationClock(db, "ledger_revision", populated);
            var history = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, generation, commit, revision);
            VerifySchema4LegacyIntegrity(db, Rows(db), Schema4CheckoutTables.Read(db), commit, generation, revision, history);
        }

        static void DeleteSelectedStageFamily(string path)
        {
            foreach (string suffix in new[] { "", ".bak", ".schema-3.bak", ".schema-4.bak", "-wal", "-shm", "-journal",
                ".reset-generation", ".reset-intent", ".reset-generation.tmp", ".reset-intent.tmp", ".backup-next" })
                try { if (File.Exists(path + suffix)) File.Delete(path + suffix); } catch { }
        }
    }
}
