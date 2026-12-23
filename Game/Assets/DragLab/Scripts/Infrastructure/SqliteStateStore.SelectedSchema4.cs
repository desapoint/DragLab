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
        static readonly string[] SelectedSaveFamilySuffixes = { "", ".bak", ".schema-3.bak", ".schema-4.bak", ".schema-5.bak", ".schema-6.bak", "-wal", "-shm", "-journal",
            ".reset-generation", ".reset-intent", ".reset-generation.tmp", ".reset-intent.tmp", ".backup-next",
            SelectedSchema5HandoffSuffix, SelectedSchema5HandoffSuffix + ".tmp",
            SelectedSchema5CandidateSuffix, SelectedSchema5CandidateSuffix + ".next",
            SelectedSchema5AuthoritySuffix, SelectedSchema5AuthoritySuffix + ".tmp",
            SelectedSchema6HandoffSuffix, SelectedSchema6HandoffSuffix + ".tmp",
            SelectedSchema6CandidateSuffix, SelectedSchema6CandidateSuffix + ".next", SelectedSchema6CandidateSuffix + ".repair",
            SelectedSchema6AuthoritySuffix, SelectedSchema6AuthoritySuffix + ".tmp",
            SelectedSchema7HandoffSuffix, SelectedSchema7HandoffSuffix + ".tmp",
            SelectedSchema7CandidateSuffix, SelectedSchema7CandidateSuffix + ".next", SelectedSchema7CandidateSuffix + ".repair",
            SelectedSchema7AuthoritySuffix, SelectedSchema7AuthoritySuffix + ".tmp",
            SelectedSchema7RecoverySuffix, SelectedSchema7RecoverySuffix + ".tmp",
            SelectedSchema8FirstSuffix, SelectedSchema8HandoffSuffix, SelectedSchema8HandoffSuffix + ".tmp",
            SelectedSchema8CandidateSuffix, SelectedSchema8CandidateSuffix + ".next", SelectedSchema8CandidateSuffix + ".repair",
            SelectedSchema8AuthoritySuffix, SelectedSchema8AuthoritySuffix + ".tmp",
            SelectedSchema8RecoverySuffix, SelectedSchema8RecoverySuffix + ".tmp", SelectedSchema8RestoreSuffix,
            ".schema-5.bak.next", ".schema-6-restore", ".bak.schema-6-next",
            ".schema-6.bak.next", ".schema-7-restore", ".bak.schema-7-next",
            SelectedSchema7RollbackSuffix, SelectedSchema7RollbackSuffix + ".next", ".bak.schema-8-next" };
        internal static IReadOnlyList<string> SelectedSaveArchiveSuffixes => Array.AsReadOnly(SelectedSaveFamilySuffixes);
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
            int version = snapshot.SelectedAuthorityVersion;
            if (version == SelectedSchema8Version) RequirePreparedSelectedSchema8();
            else if (version == SelectedSchema7Version) RequirePreparedSelectedSchema7();
            else if (version == SelectedSchema6Version) RequirePreparedSelectedSchema6();
            else if (version == SelectedSchema5Version) RequirePreparedSelectedSchema5();
            else if (version != CheckoutSchema)
                throw new InvalidOperationException("Selected writer requires a supported owner capture.");
            if (selectedSchema4Sql == null)
                throw new InvalidOperationException("Prepare selected save storage on the owner thread before dispatch.");

            path = Path.GetFullPath(path);
            if (File.Exists(path))
            {
                if (HasSelectedMigrationHandoff(path))
                    throw new IOException("Finish the selected migration before writing to the save.");
                if (version == SelectedSchema8Version)
                {
                    RequireEstablishedSelectedSchema8(path);
                    // The writer rechecks the pinned schema and reset floor under BEGIN IMMEDIATE.
                    using (var header = new SqliteNative(path, true, create: false))
                        if (ReadSchema8HandoffVersion(header) != version)
                            throw new NotSupportedException("Selected schema 8 writer refuses another save format.");
                    WriteSchema4Legacy(path, snapshot, reset);
                    return;
                }
                if (version < SelectedAuthorityFloor(path) || SelectedVersion(path, allowSchema7: version == SelectedSchema7Version) != version)
                    throw new InvalidDataException("Selected save schema changed before the scoped write.");
                if (version != SelectedSchema7Version) RecordSelectedAuthority(path, version);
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
                if (version == SelectedSchema8Version) CreateEmptySchema8Stage(stage);
                else if (version == SelectedSchema7Version) CreateEmptySchema7Stage(stage);
                else if (version == SelectedSchema6Version) CreateEmptySchema6Stage(stage);
                else if (version == SelectedSchema5Version) CreateEmptySchema5Stage(stage);
                else CreateEmptySchema4Stage(stage, selectedSchema4Sql);
                WriteSchema4Legacy(stage, snapshot, false);
                FreezeAndVerifySelectedSchema4(stage, version);
                string stagedBackup = stage + ".bak";
                bool hasBackup = File.Exists(stagedBackup) && IsSelfContainedBackup(stagedBackup) &&
                    VerifySelectedSchema4Copy(stagedBackup, allowMissingCatalog: true, expectedVersion: version);
                if (version == SelectedSchema8Version && !hasBackup)
                    throw new IOException("First schema 8 save requires an authenticated recovery copy.");
                FailureInjection?.Invoke("selected-schema4:before-publish");
                if (version == SelectedSchema5Version) FailureInjection?.Invoke("selected-schema5:before-publish");
                if (version == SelectedSchema6Version) FailureInjection?.Invoke("selected-schema6:before-publish");
                if (version == SelectedSchema7Version) FailureInjection?.Invoke("selected-schema7:before-publish");

                // Move never overwrites an existing destination. The caller's slot
                // lease serializes this publish check with all selected-save writers.
                EnsureMissingSelectedSaveFamily(path);
                if (version == SelectedSchema8Version)
                {
                    // If interrupted between publishing the verified database and its
                    // authority marker, resume this exact file instead of rerolling stock.
                    File.Move(stage, path + SelectedSchema8FirstSuffix);
                    FailureInjection?.Invoke("selected-schema8:first-staged");
                    PublishFirstSchema8(path);
                }
                else File.Move(stage, path);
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
                try { RecordSelectedAuthority(path, version); }
                catch (Exception error) when (version == SelectedSchema7Version && (error is IOException || error is UnauthorizedAccessException))
                {
                    backupWarning = "Save committed; authority marker could not be published: " + error.Message;
                }
            }
            catch
            {
                snapshot.committed = 0;
                snapshot.OwnerReceipt = null;
                throw;
            }
            finally { DeleteSelectedStageFamily(stage); }
        }

        internal static bool HasSelectedMigrationHandoff(string path) =>
            File.Exists(path + SelectedSchema8FirstSuffix) || File.Exists(path + SelectedSchema8HandoffSuffix) || File.Exists(path + SelectedSchema8RecoverySuffix) ||
            File.Exists(path + SelectedSchema7RecoverySuffix) || File.Exists(path + SelectedSchema7HandoffSuffix) ||
            File.Exists(path + SelectedSchema6HandoffSuffix) ||
            File.Exists(path + SelectedSchema5HandoffSuffix) && !File.Exists(path + SelectedSchema6AuthoritySuffix);

        static int SelectedAuthorityFloor(string path)
        {
            if (File.Exists(path + SelectedSchema8AuthoritySuffix)) return SelectedSchema8Version;
            if (File.Exists(path + SelectedSchema7AuthoritySuffix)) return SelectedSchema7Version;
            if (File.Exists(path + SelectedSchema6AuthoritySuffix)) return SelectedSchema6Version;
            return File.Exists(path + SelectedSchema5AuthoritySuffix) ? SelectedSchema5Version : CheckoutSchema;
        }

        static void RequireStableSelectedAuthority(string path, int version)
        {
            if (HasSelectedMigrationHandoff(path))
                throw new InvalidDataException("A selected save migration has not finished.");
            int floor = SelectedAuthorityFloor(path);
            if (floor > CheckoutSchema && version < floor)
                throw new InvalidDataException("This selected primary predates its established save authority.");
            if (floor == SelectedSchema7Version) RequireEstablishedSelectedSchema7(path);
            if (floor == SelectedSchema8Version) RequireEstablishedSelectedSchema8(path);
        }

        static int VerifySelectedCommandAuthority(SqliteNative db, string path, bool allowSchema8 = false)
        {
            int floor = SelectedAuthorityFloor(path);
            int version = VerifySelectedAuthorityIdentity(db, allowSchema7: floor == SelectedSchema7Version,
                allowSchema8: allowSchema8 && floor == SelectedSchema8Version);
            RequireStableSelectedAuthority(path, version);
            return version;
        }

        static void RecordSelectedAuthority(string path, int version)
        {
            if (version == SelectedSchema7Version) RecordSelectedSchema7Authority(path);
            else if (version == SelectedSchema6Version) RecordSelectedSchema6Authority(path);
            else if (version == SelectedSchema5Version) RecordSelectedSchema5Authority(path);
        }

        // Strict selected-primary read, including migration and reset reconciliation.
        internal static SqliteStateLoadResult ReadSelectedSchema4(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema6();
            lock (gate)
            {
                int authorityFloor = RequireDefaultSelectedAuthority(path);
                if (File.Exists(path + SelectedSchema6HandoffSuffix) || authorityFloor == SelectedSchema6Version)
                {
                    if (File.Exists(path + SelectedSchema6HandoffSuffix) || !File.Exists(path) || SelectedVersion(path) != SelectedSchema6Version)
                        InstallSelectedSchema6(path, catalog);
                }
                else
                {
                    if (File.Exists(path + SelectedSchema5HandoffSuffix) || File.Exists(path) && SelectedVersion(path) == CheckoutSchema)
                        InstallSelectedSchema5(path, catalog);
                    if (!File.Exists(path) || SelectedVersion(path) != SelectedSchema6Version)
                        InstallSelectedSchema6(path, catalog);
                }
                return ReadSelectedSchema4Current(path, catalog);
            }
        }

        static SqliteStateLoadResult ReadSelectedSchema4Exact(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema5();
            if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 4 primary is missing.", path);
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    var result = ReadValidatedSelectedSnapshot(db, catalog, CheckoutSchema);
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

        static SqliteStateLoadResult ReadSelectedSchema4Current(string path, MechanicalCatalog catalog)
        {
            RequirePreparedSelectedSchema6();
            if (!File.Exists(path)) throw new FileNotFoundException("Selected primary is missing.", path);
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
                        var state = ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema6Version);
                        ResolveResetIntent(path, state.Generation, state.Commit);
                        long finalFloor = ResetFloor(path);
                        if (state.Generation < Math.Max(initialMarkerFloor, finalFloor))
                            throw new InvalidDataException("Selected primary predates the committed reset floor.");
                        db.Exec("COMMIT");
                        RecordSelectedSchema6Authority(path);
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

        // Restore only a verified, self-contained selected save. Incompatible
        // and future primary headers are classified before a backup is considered.
        internal static SqliteStateLoadResult RecoverSelectedSchema4(string primary, string backup, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(primary)) throw new ArgumentException("A selected primary path is required.", nameof(primary));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            primary = Path.GetFullPath(primary);
            backup = string.IsNullOrWhiteSpace(backup) ? primary + ".bak" : Path.GetFullPath(backup);
            if (!string.Equals(backup, primary + ".bak", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Selected recovery must use the canonical .bak path.");
            RequirePreparedSelectedSchema6();
            long initialMarkerFloor = ReadSelectedResetMarker(primary);
            lock (gate)
            {
                int authorityFloor = RequireDefaultSelectedAuthority(primary);
                if (File.Exists(primary + SelectedSchema6HandoffSuffix))
                    ResumeSelectedSchema6Handoff(primary, catalog);
                else if (authorityFloor < SelectedSchema6Version)
                    ResumeSelectedSchema5Handoff(primary, catalog);
                authorityFloor = SelectedAuthorityFloor(primary);
                if (File.Exists(primary))
                {
                    try
                    {
                        if (IsDatabase(primary))
                        {
                            using var header = new SqliteNative(primary, true, create: false);
                            string version = header.Scalar("PRAGMA user_version");
                            if (IsSelectedAuthorityVersion(version))
                                authorityFloor = Math.Max(authorityFloor, int.Parse(version, CultureInfo.InvariantCulture));
                        }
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
                if (!File.Exists(backup)) throw new FileNotFoundException("No selected recovery copy is available.", backup);
                if (!IsSelfContainedBackup(backup)) throw new InvalidDataException("Selected recovery copy is not self-contained.");

                string temporary = primary + ".selected-recover-" + Guid.NewGuid().ToString("N");
                string backupStage = temporary + ".bak-stage";
                string corrupt = primary + ".corrupt-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                var moved = new List<KeyValuePair<string, string>>();
                bool primaryPublished = false;
                try
                {
                    CopySelfContained(backup, temporary);
                    SqliteStateLoadResult recovered;
                    int version;
                    using (var staged = new SqliteNative(temporary, true, create: false))
                    {
                        ClassifySelectedSchema4Pragmas(staged);
                        staged.Exec("BEGIN");
                        try
                        {
                            version = VerifySelectedAuthorityIdentity(staged);
                            if (version < authorityFloor)
                                throw new NotSupportedException("An older backup cannot replace this established selected save.");
                            recovered = ReadValidatedSelectedSnapshot(staged, catalog, version);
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
                    if (version < SelectedSchema6Version)
                    {
                        // Upgrade the private copy before either live file is replaced.
                        if (version == CheckoutSchema)
                            MigrateSchema4Copy(temporary, catalog, "selected-schema5:staged-recovery");
                        MigrateSchema5Copy(temporary, catalog, "selected-schema6:staged-recovery");
                        recovered = ReadSelectedSchema6(temporary, catalog);
                        var expected = Identity(recovered, temporary);
                        CopySelfContained(temporary, backupStage);
                        RequireSameIdentity(expected, VerifyV6Copy(backupStage, catalog),
                            "Migrated predecessor recovery copy changed before publication.");
                        if (recovered.Generation < Math.Max(initialMarkerFloor, ResetFloor(primary)))
                            throw new NotSupportedException("Selected recovery copy predates the committed reset floor.");
                        string archiveBase = primary + ".schema-" + version.ToString(CultureInfo.InvariantCulture);
                        string predecessorArchive = archiveBase + ".bak";
                        if (File.Exists(predecessorArchive))
                            predecessorArchive = archiveBase + "-recovery-" + Guid.NewGuid().ToString("N") + ".bak";
                        File.Replace(backupStage, backup, predecessorArchive);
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
                    primaryPublished = true;
                    Invalidate();
                    RecordSelectedSchema6Authority(primary);
                    try { SetSelectedSchema4Wal(primary); }
                    catch (Exception error) { backupWarning = "Recovery committed; WAL setup failed: " + error.Message; }
                    return recovered;
                }
                catch
                {
                    if (!primaryPublished) RestoreArchivedSidecars(moved);
                    throw;
                }
                finally
                {
                    DeleteFamily(temporary);
                    DeleteFamily(backupStage);
                }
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

        static int RequireDefaultSelectedAuthority(string path)
        {
            RequireBeforeSelectedSchema8(path);
            int floor = SelectedAuthorityFloor(path);
            if (floor > SelectedSchema6Version || File.Exists(path + SelectedSchema7HandoffSuffix) ||
                File.Exists(path + SelectedSchema7RecoverySuffix))
                throw new NotSupportedException("Selected save requires a newer schema authority.");
            return floor;
        }

        static void ClassifySelectedSchema4Pragmas(SqliteNative db, bool allowSchema7 = false)
        {
            string app = db.Scalar("PRAGMA application_id");
            string version = db.Scalar("PRAGMA user_version");
            if (app != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new NotSupportedException("Selected save belongs to an unknown application format.");
            if (!IsSelectedAuthorityVersion(version) && !(allowSchema7 && version == SelectedSchema7Version.ToString(CultureInfo.InvariantCulture)))
            {
                bool future = int.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                    parsed > SelectedSchema6Version;
                throw new NotSupportedException(future ? "Selected save uses a future schema." : "Selected save is not a supported selected schema.");
            }
        }

        static void ValidateSelectedSchema4Identity(SqliteNative db, int expectedVersion)
        {
            if (expectedVersion < SelectedSchema7Version) ClassifySelectedSchema4Pragmas(db);
            ValidateSelectedLogicalContract(db);
            if (VerifySelectedAuthorityIdentity(db, allowSchema7: expectedVersion == SelectedSchema7Version,
                allowSchema8: expectedVersion == SelectedSchema8Version) != expectedVersion)
                throw new InvalidDataException("Selected save version changed while validating its identity.");
        }

        static void ValidateSelectedLogicalContract(SqliteNative db)
        {
            string contract = Meta(db, "profile_contract");
            if (!int.TryParse(contract, NumberStyles.Integer, CultureInfo.InvariantCulture, out int savedContract) || savedContract < 0)
                throw new InvalidDataException("Selected save has a damaged logical profile contract.");
            if (savedContract != MechanicsOwnership.SaveVersion)
                throw new NotSupportedException("Selected save uses an incompatible logical profile contract.");
        }

        static SqliteStateLoadResult ReadValidatedSelectedSnapshot(SqliteNative db, MechanicalCatalog catalog, int expectedVersion)
        {
            ClassifySelectedSchema4Pragmas(db);
            ValidateSelectedLogicalContract(db);
            int version = VerifySelectedAuthorityIdentity(db);
            if (version != expectedVersion)
                throw new InvalidDataException("Selected save format changed before its snapshot was read.");
            try { return ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false, verifiedVersion: version); }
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

        static void FreezeAndVerifySelectedSchema4(string path, int expectedVersion)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                if (expectedVersion < SelectedSchema7Version) ClassifySelectedSchema4Pragmas(db);
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Selected first-save stage could not be made self-contained.");
                db.Exec("BEGIN");
                try
                {
                    ValidateSelectedSchema4Identity(db, expectedVersion);
                    VerifySelectedPrimaryRows(db, expectedVersion);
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

        static bool VerifySelectedSchema4Copy(string path, bool allowMissingCatalog, int expectedVersion)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ValidateSelectedSchema4Identity(db, expectedVersion);
                    VerifySelectedPrimaryRows(db, expectedVersion);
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

        static void VerifySelectedPrimaryRows(SqliteNative db, int? expectedVersion = null)
        {
            bool schema8 = expectedVersion == SelectedSchema8Version;
            int version = VerifySelectedAuthorityIdentity(db, allowSchema7: expectedVersion == SelectedSchema7Version,
                allowSchema8: schema8);
            if (expectedVersion.HasValue && version != expectedVersion.Value)
                throw new InvalidDataException("Selected save version changed while verifying its rows.");
            if (db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                throw new InvalidDataException("Selected database failed SQLite integrity checks.");
            bool populated = db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0";
            long generation = VerifyMigrationClock(db, "reset_generation", populated);
            long commit = VerifyMigrationClock(db, "commit_id", populated);
            long revision = VerifyMigrationClock(db, "ledger_revision", populated);
            var history = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, generation, commit, revision);
            var residual = Rows(db);
            if (version >= SelectedSchema5Version) Schema4ColdProjection.VerifyNoRebuilds(residual.Values);
            var checkoutRows = ReadSelectedCheckoutRows(db, schema8);
            if (version >= SelectedSchema6Version)
            {
                Schema4ColdProjection.VerifyNoCarPaint(residual.Values);
                TypedCarPaintProjection.VerifyOwners(db, checkoutRows);
            }
            if (version >= SelectedSchema7Version) Schema4ColdProjection.VerifyNoSavedSetups(residual.Values);
            if (schema8)
            {
                if (populated) ValidateSelectedLogicalContract(db);
                VerifySchema8ColdRows(residual.Values, checkoutRows);
                VerifySchema8RelationalProjections(db);
            }
            VerifySchema4LegacyIntegrity(db, residual, checkoutRows, commit, generation, revision, history);
        }

        static void DeleteSelectedStageFamily(string path)
        {
            foreach (string suffix in SelectedSaveFamilySuffixes)
                try { if (File.Exists(path + suffix)) File.Delete(path + suffix); } catch { }
        }
    }
}
