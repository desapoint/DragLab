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
        internal const int SelectedSchema7Version = 7;
        internal const int CurrentSelectedSchemaVersion = SelectedSchema7Version;
        internal const string SelectedSchema7MigrationName = "007-saved-setup-blueprints.sql";
        internal const string SelectedSchema7MigrationChecksum = "2avFn8NgTfeDwLd+3P1rzkLEG/cKS3KYX0SQ4GFdl2g=";
        internal const string SelectedSchema7AuthoritySuffix = ".schema-7-authority";
        const string SelectedSchema7Resource = "Persistence/SelectedSave/007-saved-setup-blueprints.sql";
        static string selectedSchema7Sql;

        /// <summary>Pin selected schema-7 DDL on the owner thread before storage work is queued.</summary>
        internal static void PrepareSelectedSchema7()
        {
            PrepareSelectedSchema6();
            if (selectedSchema7Sql != null) return;
            var resource = Resources.Load<TextAsset>(SelectedSchema7Resource);
            if (resource == null || resource.text == null || resource.text.IndexOf('\r') >= 0 ||
                Hash(resource.text) != SelectedSchema7MigrationChecksum)
                throw new InvalidDataException("Selected-save schema 7 SQL is missing or does not match its approved UTF-8/LF fixture.");
            selectedSchema7Sql = resource.text;
        }

        static void RequirePreparedSelectedSchema7()
        {
            if (selectedSchema7Sql == null) throw new InvalidOperationException("Prepare selected schema 7 storage on the owner thread before dispatch.");
            RequirePreparedSelectedSchema6();
        }

        static void RecordSelectedSchema7Authority(string path)
        {
            string authority = path + SelectedSchema7AuthoritySuffix;
            if (!File.Exists(authority)) AtomicText(authority, "7");
        }

        internal static void CreateEmptySchema7Stage(string path)
        {
            RequirePreparedSelectedSchema7();
            CreateEmptySchema6Stage(path);
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version ||
                        !EmptyTypedBootstrap(db, Rows(db).Count, 0, 0) ||
                        ReadAllTypedRecords(db).Length != 0 || Schema4CheckoutTables.Read(db).Length != 0)
                        throw new InvalidDataException("Schema 7 bootstrap requires a verified empty schema 6 stage.");
                    ApplySchema7Tables(db);
                    VerifySelectedPrimaryRows(db, SelectedSchema7Version);
                    db.Exec("COMMIT");
                }
                finally
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                }
            }
            if (!IsSelfContainedBackup(path)) throw new IOException("Empty schema 7 stage is not self-contained.");
        }

        /// <summary>Read an authenticated schema-7 database without mutating or opening a selected writer.</summary>
        internal static SqliteStateLoadResult ReadSelectedSchema7(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema7();
            using var db = new SqliteNative(path, true, create: false);
            db.Exec("BEGIN");
            try
            {
                var result = ReadSelectedSchema7InTransaction(db, catalog);
                if (result.Generation < ResetFloor(path)) throw new NotSupportedException("Selected schema 7 save predates the committed reset floor.");
                db.Exec("COMMIT");
                return result;
            }
            catch
            {
                if (db.IsInTransaction) db.Exec("ROLLBACK");
                throw;
            }
        }

        // The caller owns the slot lease and store gate. A read-only transaction
        // preserves the exact main and WAL for recovery if authentication fails.
        static SqliteStateLoadResult ReadSelectedSchema7Primary(string path, MechanicalCatalog catalog)
        {
            long initialFloor = ReadSelectedResetMarker(path);
            SqliteStateLoadResult state;
            bool enableWal;
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                    state = ReadSelectedSchema7InTransaction(db, catalog);
                    if (state.LoadedProfile == null) throw new InvalidDataException("Selected primary has no committed profile.");
                    ResolveResetIntent(path, state.Generation, state.Commit);
                    if (state.Generation < Math.Max(initialFloor, ResetFloor(path)))
                        throw new InvalidDataException("Selected primary predates the committed reset floor.");
                    enableWal = !string.Equals(db.Scalar("PRAGMA journal_mode"), "wal", StringComparison.OrdinalIgnoreCase);
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            RecordSelectedSchema7Authority(path);
            if (enableWal)
            {
                try { SetSelectedSchema4Wal(path); }
                catch (Exception error) { backupWarning = "Selected save loaded; WAL setup failed: " + error.Message; }
            }
            return state;
        }

        static SqliteStateLoadResult ReadSelectedSchema7InTransaction(SqliteNative db, MechanicalCatalog catalog)
        {
            if (db == null || catalog == null) throw new ArgumentNullException(db == null ? nameof(db) : nameof(catalog));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 7 reads require a caller-owned transaction.");
            if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new NotSupportedException("Selected save belongs to an unknown application format.");
            if (db.Scalar("PRAGMA user_version") != SelectedSchema7Version.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Expected the exact selected schema 7 format.");
            int version = VerifySelectedAuthorityIdentity(db, allowSchema7: true);
            if (version != SelectedSchema7Version) throw new InvalidDataException("Selected schema 7 authority identity does not match its header.");
            if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
            try { return ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false, verifiedVersion: version); }
            catch (NotSupportedException error)
            {
                throw new InvalidDataException("Current save state does not match its authenticated format.", error);
            }
        }

        /// <summary>
        /// Migrate one disposable, self-contained schema-6 stage to schema 7.
        /// This helper never publishes or replaces a selected primary.
        /// </summary>
        internal static void MigrateSchema6Copy(string path, MechanicalCatalog catalog, string stage)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A staged database path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            RequirePreparedSelectedSchema7();
            path = Path.GetFullPath(path);
            if (!IsDatabase(path)) throw new InvalidDataException("Schema 7 migration stage is not a SQLite database.");

            using (var db = new SqliteNative(path, create: false))
            {
                if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture) ||
                    db.Scalar("PRAGMA user_version") != SelectedSchema6Version.ToString(CultureInfo.InvariantCulture))
                    throw new NotSupportedException("Schema 7 migration requires the exact selected schema 6 predecessor.");
                if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Schema 7 migration stage could not be made self-contained.");
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    MigrateSchema6Transaction(db, catalog, stage);
                    db.Exec("COMMIT");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
            if (!IsSelfContainedBackup(path)) throw new InvalidDataException("Schema 7 migration stage is not self-contained.");
        }

        static void MigrateSchema6Transaction(SqliteNative db, MechanicalCatalog catalog, string stage)
        {
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 7 conversion requires the caller to own the write transaction.");
            int sourceVersion = VerifySelectedAuthorityIdentity(db);
            if (sourceVersion != SelectedSchema6Version)
                throw new NotSupportedException("Schema 7 migration requires the exact selected schema 6 predecessor.");

            if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
            var source = ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false, verifiedVersion: sourceVersion);
            var originalCold = Rows(db);
            var expectedCold = Schema4ColdProjection.StripSavedSetups(originalCold.Values);
            var receiptHistory = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, source.Generation,
                source.Commit, source.OwnerReceipt?.LedgerRevision ?? 0);
            var priorIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .ToDictionary(row => (Family: row[0], Key: row[1]), row => row[2]);
            var protectedIntegrity = priorIntegrity.Where(pair => pair.Key.Family != "legacy")
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            var blueprintRows = CaptureSavedSetups(source.LoadedProfile?.savedSetups);

            ApplySchema7Tables(db);
            FailureInjection?.Invoke(stage + ":ddl");

            Schema4CheckoutTables.Insert(db, blueprintRows);
            ApplySelectedColdProjection(db, originalCold, expectedCold);
            FailureInjection?.Invoke(stage + ":legacy-stripped");

            var residualCold = Rows(db);
            Schema4ColdProjection.VerifyNoSavedSetups(residualCold.Values);
            RequireSameLegacyRows(expectedCold, residualCold.Values, "Schema 7 migration changed cold records outside the saved setup family.");
            var typed = ReadAllTypedRecords(db);
            var checkout = Schema4CheckoutTables.Read(db);
            RequireSameSavedSetupRows(blueprintRows, checkout.Where(row => TypedSavedSetupRecords.IsSavedSetupTable(row.TableName)));

            string aggregate = SyncSchema4LegacyIntegrity(db, priorIntegrity, residualCold.Values,
                typed.Concat(checkout), receiptHistory);
            var retainedIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family <> 'legacy'")
                .Where(row => !TypedSavedSetupRecords.IsSavedSetupTable(row[0]))
                .ToDictionary(row => (row[0], row[1]), row => row[2]);
            if (protectedIntegrity.Count != retainedIntegrity.Count ||
                protectedIntegrity.Any(pair => !retainedIntegrity.TryGetValue(pair.Key, out string hash) || hash != pair.Value))
                throw new InvalidDataException("Schema 7 migration changed authenticated typed records or receipts outside the setup library.");
            SetMeta(db, "records_digest", aggregate);
            FailureInjection?.Invoke(stage + ":integrity-ready");

            var migrated = ReadSelectedSchema7InTransaction(db, catalog);
            if (migrated.Generation != source.Generation || migrated.Commit != source.Commit ||
                (migrated.OwnerReceipt?.LedgerRevision ?? 0) != (source.OwnerReceipt?.LedgerRevision ?? 0) ||
                (migrated.OwnerReceipt?.ContentRevision ?? 0) != (source.OwnerReceipt?.ContentRevision ?? 0) ||
                (migrated.OwnerReceipt?.PhysicsIdentity ?? "") != (source.OwnerReceipt?.PhysicsIdentity ?? ""))
                throw new InvalidDataException("Schema 7 migration changed selected-save ownership clocks.");
            if (source.LoadedProfile == null)
            {
                if (migrated.LoadedProfile != null || blueprintRows.Length != 0)
                    throw new InvalidDataException("Empty schema 6 bootstrap acquired profile or setup state during migration.");
            }
            else
            {
                var restored = migrated.LoadedProfile?.savedSetups?.ToArray() ?? Array.Empty<SavedVehicleSetup>();
                RequireSameSavedSetupRows(blueprintRows, CaptureSavedSetups(restored));
            }
            if (db.Scalar("PRAGMA quick_check") != "ok" || db.Query("PRAGMA foreign_key_check").Count != 0)
                throw new InvalidDataException("Schema 7 candidate failed SQLite integrity checks.");
            FailureInjection?.Invoke(stage + ":validated");
        }

        static void ApplySelectedColdProjection(SqliteNative db, Dictionary<string, StateRows.Row> original,
            List<StateRows.Row> expected)
        {
            var next = expected.ToDictionary(row => row.Id, StringComparer.Ordinal);
            using (var remove = db.Prepare("DELETE FROM state_records WHERE collection=? AND record_key=?"))
            using (var update = db.Prepare("UPDATE state_records SET ordinal=?,payload=? WHERE collection=? AND record_key=?"))
            using (var insert = db.Prepare("INSERT INTO state_records(collection,record_key,ordinal,payload) VALUES(?,?,?,?)"))
            {
                foreach (var prior in original.Values)
                {
                    if (!next.TryGetValue(prior.Id, out var replacement)) remove.Execute(prior.path, prior.key);
                    else if (prior.order != replacement.order || prior.json != replacement.json)
                        update.Execute(replacement.order, replacement.json, prior.path, prior.key);
                }
                foreach (var row in expected)
                    if (!original.ContainsKey(row.Id)) insert.Execute(row.path, row.key, row.order, row.json);
            }
        }

        static TypedStateRecord[] CaptureSavedSetups(IEnumerable<SavedVehicleSetup> setups)
            => (setups ?? Array.Empty<SavedVehicleSetup>()).SelectMany((setup, ordinal) => TypedSavedSetupRecords.Capture(setup, ordinal)).ToArray();

        static void RequireSameSavedSetupRows(IEnumerable<TypedStateRecord> expected, IEnumerable<TypedStateRecord> actual)
            => RequireSameTypedRows(expected, actual, "Schema 7 migration changed effective saved setup values or order.");

        static void RequireSameTypedRows(IEnumerable<TypedStateRecord> expected, IEnumerable<TypedStateRecord> actual, string message)
        {
            var left = (expected ?? Array.Empty<TypedStateRecord>()).ToDictionary(row => row.TableName + "\n" + row.RecordKey, row => row.HashHex(), StringComparer.Ordinal);
            var right = (actual ?? Array.Empty<TypedStateRecord>()).ToDictionary(row => row.TableName + "\n" + row.RecordKey, row => row.HashHex(), StringComparer.Ordinal);
            if (left.Count != right.Count || left.Any(pair => !right.TryGetValue(pair.Key, out string hash) || hash != pair.Value))
                throw new InvalidDataException(message);
        }

        static void RequireSameLegacyRows(IEnumerable<StateRows.Row> expected, IEnumerable<StateRows.Row> actual, string message)
        {
            var left = (expected ?? Array.Empty<StateRows.Row>()).ToDictionary(row => row.Id, StringComparer.Ordinal);
            var right = (actual ?? Array.Empty<StateRows.Row>()).ToDictionary(row => row.Id, StringComparer.Ordinal);
            if (left.Count != right.Count || left.Any(pair => !right.TryGetValue(pair.Key, out var row) ||
                row.order != pair.Value.order || row.json != pair.Value.json))
                throw new InvalidDataException(message);
        }

        static void ApplySchema7Tables(SqliteNative db)
        {
            db.Exec(selectedSchema7Sql);
            using var history = db.Prepare("INSERT INTO schema_migrations(version,name,checksum,applied_utc) VALUES(?,?,?,?)");
            history.Execute(SelectedSchema7Version, SelectedSchema7MigrationName, SelectedSchema7MigrationChecksum,
                RuntimeEntropy.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            db.Exec("PRAGMA user_version=7");
        }
    }
}
