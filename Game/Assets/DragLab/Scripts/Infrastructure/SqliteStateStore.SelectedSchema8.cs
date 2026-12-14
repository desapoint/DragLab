using System;
using System.Globalization;
using System.IO;
using DragLab.Domain;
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
