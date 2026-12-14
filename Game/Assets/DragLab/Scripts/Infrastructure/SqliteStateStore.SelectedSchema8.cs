using System;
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
        internal const int SelectedSchema8Version = 8;
        internal const string SelectedSchema8MigrationName = "008-vehicle-purchase-authority.sql";
        internal const string SelectedSchema8MigrationChecksum = "r2fsdQViW52kf7HH+yLyIjnl+7cfmTTMKTxjPxJFWzI=";
        const string SelectedSchema8Resource = "Persistence/SelectedSave/008-vehicle-purchase-authority.sql";
        static string selectedSchema8Sql;

        // This DDL can be exercised on a disposable schema 7 stage. Selected
        // slots stay on schema 7 until the migration and all writers are ready.
        internal static void PrepareSelectedSchema8()
        {
            PrepareSelectedSchema7();
            if (selectedSchema8Sql != null) return;
            var resource = Resources.Load<TextAsset>(SelectedSchema8Resource);
            if (resource == null || resource.text == null || resource.text.IndexOf('\r') >= 0 ||
                Hash(resource.text) != SelectedSchema8MigrationChecksum)
                throw new InvalidDataException("Selected-save schema 8 SQL is missing or does not match its UTF-8/LF checksum.");
            selectedSchema8Sql = resource.text;
        }

        static void RequirePreparedSelectedSchema8()
        {
            if (selectedSchema8Sql == null) throw new InvalidOperationException("Prepare selected schema 8 storage on the owner thread before dispatch.");
            RequirePreparedSelectedSchema7();
        }

        internal static SqliteStateLoadResult ReadSelectedSchema8(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            RequirePreparedSelectedSchema8();
            path = Path.GetFullPath(path);
            if (!IsDatabase(path) || !IsSelfContainedBackup(path))
                throw new InvalidDataException("Schema 8 candidate reads require a self-contained SQLite database.");
            using var db = new SqliteNative(path, true, create: false);
            db.Exec("BEGIN");
            try
            {
                var result = ReadSelectedSchema8InTransaction(db, catalog);
                if (result.Generation < ResetFloor(path)) throw new NotSupportedException("Selected schema 8 save predates the committed reset floor.");
                db.Exec("COMMIT");
                return result;
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static SqliteStateLoadResult ReadSelectedSchema8InTransaction(SqliteNative db, MechanicalCatalog catalog)
        {
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 8 reads require a caller-owned transaction.");
            if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new NotSupportedException("Selected save belongs to an unknown application format.");
            if (db.Scalar("PRAGMA user_version") != SelectedSchema8Version.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Expected the exact selected schema 8 format.");
            int version = VerifySelectedAuthorityIdentity(db, allowSchema8: true);
            if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
            try { return ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false, verifiedVersion: version); }
            catch (NotSupportedException error)
            {
                throw new InvalidDataException("Current save state does not match its authenticated format.", error);
            }
        }

        // Only the caller's disposable SQLite copy is ever written here.
        internal static void MigrateSchema7Copy(string path, MechanicalCatalog catalog, string stage)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A staged database path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            RequirePreparedSelectedSchema8();
            path = Path.GetFullPath(path);
            if (!IsDatabase(path) || !IsSelfContainedBackup(path))
                throw new InvalidDataException("Schema 8 migration requires a self-contained SQLite copy.");

            using var db = new SqliteNative(path, create: false);
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                var source = ReadSelectedSchema7InTransaction(db, catalog);
                if (source.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 7 source predates the committed reset floor.");
                MigrateSchema7Transaction(db, catalog, source, stage);
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static void MigrateSchema7Transaction(SqliteNative db, MechanicalCatalog catalog, SqliteStateLoadResult source, string stage)
        {
            var originalCold = Rows(db);
            var expectedCold = Schema4ColdProjection.StripSchema8PurchaseState(originalCold.Values);
            var expectedVehicles = source.LoadedProfile == null
                ? Array.Empty<TypedStateRecord>() : TypedVehiclePurchaseProjection.Capture(source.LoadedProfile);
            var receiptHistory = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, source.Generation, source.Commit,
                source.OwnerReceipt?.LedgerRevision ?? 0);
            var priorIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .ToDictionary(row => (Family: row[0], Key: row[1]), row => row[2]);
            var protectedIntegrity = priorIntegrity.Where(pair => pair.Key.Family != "legacy").ToArray();

            ApplySchema8Tables(db);
            FailureInjection?.Invoke(stage + ":ddl");
            Schema4CheckoutTables.InsertVehiclePurchaseRows(db, expectedVehicles);
            ApplySelectedColdProjection(db, originalCold, expectedCold);
            FailureInjection?.Invoke(stage + ":legacy-stripped");

            var residualCold = Rows(db);
            RequireSameLegacyRows(expectedCold, residualCold.Values, "Schema 8 migration changed residual cold records.");
            var vehicleRows = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
            RequireSameTypedRows(expectedVehicles, vehicleRows, "Schema 8 migration changed persisted vehicle authority records.");
            var typed = ReadAllTypedRecords(db).Concat(Schema4CheckoutTables.ReadSchema8RetainedRows(db)).Concat(vehicleRows);
            string aggregate = SyncSchema4LegacyIntegrity(db, priorIntegrity, residualCold.Values, typed, receiptHistory);
            var retainedIntegrity = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family <> 'legacy'")
                .Where(row => !Schema4CheckoutTables.IsVehiclePurchaseTable(row[0]))
                .ToDictionary(row => (row[0], row[1]), row => row[2]);
            if (protectedIntegrity.Length != retainedIntegrity.Count ||
                protectedIntegrity.Any(pair => !retainedIntegrity.TryGetValue(pair.Key, out string hash) || hash != pair.Value))
                throw new InvalidDataException("Schema 8 migration changed authenticated typed records or receipts outside vehicle purchase authority.");
            SetMeta(db, "records_digest", aggregate);
            FailureInjection?.Invoke(stage + ":integrity-ready");

            var migrated = ReadSelectedSchema8InTransaction(db, catalog);
            if (migrated.Generation != source.Generation || migrated.Commit != source.Commit ||
                migrated.OwnerReceipt?.LedgerRevision != source.OwnerReceipt?.LedgerRevision ||
                migrated.OwnerReceipt?.ContentRevision != source.OwnerReceipt?.ContentRevision ||
                migrated.OwnerReceipt?.PhysicsIdentity != source.OwnerReceipt?.PhysicsIdentity ||
                (migrated.LoadedProfile == null) != (source.LoadedProfile == null))
                throw new InvalidDataException("Schema 8 migration changed selected-save ownership clocks or bootstrap presence.");
            if (migrated.LoadedProfile != null)
                RequireSameTypedRows(expectedVehicles, TypedVehiclePurchaseProjection.Capture(migrated.LoadedProfile),
                    "Schema 8 migration changed effective vehicle purchase state.");
            FailureInjection?.Invoke(stage + ":validated");
        }

        static void ApplySchema8Tables(SqliteNative db)
        {
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 8 requires a caller-owned migration transaction.");
            if (selectedSchema8Sql == null) throw new InvalidOperationException("Prepare schema 8 on the owner thread before staging.");
            if (VerifySelectedAuthorityIdentity(db, allowSchema7: true) != SelectedSchema7Version)
                throw new NotSupportedException("Schema 8 DDL requires the authenticated schema 7 predecessor.");
            db.Exec(selectedSchema8Sql);
            using var history = db.Prepare("INSERT INTO schema_migrations(version,name,checksum,applied_utc) VALUES(?,?,?,?)");
            history.Execute(SelectedSchema8Version, SelectedSchema8MigrationName, SelectedSchema8MigrationChecksum,
                RuntimeEntropy.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            db.Exec("PRAGMA user_version=8");
        }

#if UNITY_EDITOR
        internal static void CreateSchema8CodecStage(string path)
        {
            PrepareSelectedSchema8();
            CreateEmptySchema7Stage(path);
            using var db = new SqliteNative(path, create: false);
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                if (!EmptyTypedBootstrap(db, Rows(db).Count, 0, 0) ||
                    ReadAllTypedRecords(db).Length != 0 || Schema4CheckoutTables.Read(db).Length != 0)
                    throw new InvalidDataException("The schema 8 codec fixture requires an empty schema 7 stage.");
                ApplySchema8Tables(db);
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }
#endif
    }
}
