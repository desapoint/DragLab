using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        const int OriginalSchema3Version = 3;

        // The populated-source materializer applies v3 typed values before strict authored validation.
        // A subsequent migration must recheck this read view against the source under its writer lock.
        internal static SqliteStateLoadResult PrepareSchema3MigrationBackup(
            string path, Func<SqliteStateLoadResult, PlayerProfile> validateProfile)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A source database path is required.", nameof(path));
            if (validateProfile == null) throw new ArgumentNullException(nameof(validateProfile));
            Prepare();
            lock (gate)
            {
                using (var source = new SqliteNative(path, true))
                {
                    source.Exec("BEGIN");
                    try
                    {
                        VerifySchema3Identity(source);
                        bool populated = source.Scalar("SELECT COUNT(*) FROM profile_economy") != "0";
                        long generation = VerifyMigrationClock(source, "reset_generation", populated);
                        VerifyMigrationClock(source, "commit_id", populated);
                        SqliteStateLoadResult authenticated = ReadStateSnapshot(source, null, result =>
                        {
                            bool empty = result.TypedData == null || result.TypedData.Economy == null;
                            return empty ? null : validateProfile(result);
                        }, out _, true, true);
                        bool isEmpty = authenticated.TypedData == null || authenticated.TypedData.Economy == null;
                        if (!isEmpty && authenticated.LoadedProfile == null)
                            throw new InvalidDataException("Populated schema-3 source was not materialized.");
                        // A newer reset intent may have appeared while this WAL read view was pinned.
                        // Only the later write-fenced migration may reconcile that marker.
                        if (generation < ResetFloor(path))
                            throw new NotSupportedException("Schema-3 migration source predates the committed reset.");
                        string backup = path + ".schema-3.bak";
                        VerifyOrCreateSchema3OriginalBackup(source, backup);
                        source.Exec("COMMIT");
                        return authenticated;
                    }
                    catch
                    {
                        try { source.Exec("ROLLBACK"); } catch { }
                        throw;
                    }
                }
            }
        }

        static long VerifyMigrationClock(SqliteNative db, string key, bool required)
        {
            string text = Meta(db, key);
            if (!required && text == null) return 0;
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ||
                value < 0 || text != value.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Missing or noncanonical save clock: " + key);
            return value;
        }

        static void VerifySchema3Identity(SqliteNative db)
        {
            if (db.Scalar("PRAGMA user_version") != OriginalSchema3Version.ToString(CultureInfo.InvariantCulture) ||
                db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Schema-3 migration source identity is invalid.");
            var history = db.Query("SELECT version,checksum FROM schema_migrations ORDER BY version");
            if (history.Count != 3)
                throw new InvalidDataException("Schema-3 migration source history is incomplete.");
            for (int i = 0; i < history.Count; i++)
            {
                if (history[i][0] != (i + 1).ToString(CultureInfo.InvariantCulture) ||
                    !HistoryMatches(migrations[i], history[i][1]))
                    throw new NotSupportedException("Schema-3 migration source history does not match this build.");
            }
            var tables = db.Query("SELECT name FROM sqlite_schema WHERE type='table'");
            var expected = new System.Collections.Generic.HashSet<string>(Schema3BackupTables.Select(entry => entry.Table), StringComparer.Ordinal);
            if (!expected.SetEquals(tables.Select(row => row[0])))
                throw new InvalidDataException("Schema-3 migration source has an unexpected table layout.");
            RequireTriggerFreeMigrationSchema(db);
        }

        static void RequireTriggerFreeMigrationSchema(SqliteNative db)
        {
            if (db.Scalar("SELECT name FROM sqlite_schema WHERE type='trigger' LIMIT 1") != null)
                throw new InvalidDataException("Save database contains a trigger outside the approved migration scripts.");
        }

        static readonly (string Table, string Key)[] Schema3BackupTables =
        {
            ("state_meta", "name"), ("state_records", "collection,record_key"),
            ("pending_checkpoints", "run_id"), ("schema_migrations", "version"),
            ("owners", "id"), ("components", "id"), ("installed_slots", "owner_id,slot"),
            ("profile_economy", "singleton"), ("fluid_states", "owner_kind,owner_id"),
            ("economy_receipts", "id"), ("economy_receipt_items", "receipt_id,item_kind,item_order"),
            ("operation_receipts", "save_slot,reset_generation,operation_id"),
            ("fluid_refill_results", "save_slot,reset_generation,operation_id"),
            ("record_integrity", "family,record_key")
        };

        static void VerifyOrCreateSchema3OriginalBackup(SqliteNative source, string backup)
        {
            bool valid = false;
            if (File.Exists(backup))
            {
                try
                {
                    if (IsSelfContainedSchema3Backup(backup))
                    {
                        using (var prior = new SqliteNative(backup, true))
                        {
                            prior.Exec("BEGIN");
                            ValidateSchema3Backup(prior);
                            valid = ExactSchema3Rows(prior, source);
                        }
                    }
                }
                catch (Exception error) when (error is IOException || error is InvalidDataException ||
                    error is NotSupportedException || error is ArgumentException || error is FormatException || error is OverflowException)
                {
                    // Preserve invalid or unreadable prior evidence only after a replacement verifies.
                }
            }
            if (valid) return;

            string temporary = backup + ".next-" + Guid.NewGuid().ToString("N");
            try
            {
                source.Backup(temporary);
                using (var normalize = new SqliteNative(temporary))
                    if (normalize.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                        throw new IOException("Schema-3 backup could not be made self-contained.");
                using (var copy = new SqliteNative(temporary, true))
                {
                    ValidateSchema3Backup(copy);
                    if (!ExactSchema3Rows(copy, source))
                        throw new InvalidDataException("Schema-3 backup copy differs from its authenticated source.");
                }
                PublishOriginalVersionBackup(backup, temporary);
            }
            finally
            {
                foreach (string suffix in new[] { "-wal", "-shm", "-journal", "" })
                    if (File.Exists(temporary + suffix)) File.Delete(temporary + suffix);
            }
        }

        static bool IsSelfContainedSchema3Backup(string path)
        {
            // The writer publishes only DELETE-mode backups. Opening a suspect WAL
            // recovery set for verification can rebuild SHM before we archive it.
            if (File.Exists(path + "-wal") || File.Exists(path + "-shm") || File.Exists(path + "-journal"))
                return false;
            byte[] header = new byte[20];
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return file.Read(header, 0, header.Length) == header.Length && header[18] == 1 && header[19] == 1;
        }

        static void ValidateSchema3Backup(SqliteNative db)
        {
            VerifySchema3Identity(db);
            if (db.Scalar("PRAGMA quick_check") != "ok" ||
                db.Query("PRAGMA foreign_key_check").Count != 0)
                throw new InvalidDataException("Schema-3 original backup is not a valid schema-3 database.");
            var legacy = Rows(db);
            var typed = ReadAllTypedRecords(db);
            VerifyV3Integrity(db, legacy.Values, typed);
            VerifyV3Relations(db, typed);
            if (Meta(db, "records_digest") != AggregateV2(legacy.Values, typed))
                throw new InvalidDataException("Schema-3 original backup digest is invalid.");
        }

        static bool ExactSchema3Rows(SqliteNative left, SqliteNative right)
        {
            const string schema = "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
            var schemaA = left.Query(schema);
            var schemaB = right.Query(schema);
            if (!RowsEqual(schemaA, schemaB)) return false;
            foreach (var entry in Schema3BackupTables)
            {
                string sql = "SELECT * FROM " + entry.Table + " ORDER BY " + entry.Key;
                var a = left.QueryValues(sql, 0);
                var b = right.QueryValues(sql, 0);
                if (a.Count != b.Count) return false;
                for (int row = 0; row < a.Count; row++)
                {
                    if (a[row].Length != b[row].Length) return false;
                    for (int column = 0; column < a[row].Length; column++)
                    {
                        if (!Equals(a[row][column], b[row][column])) return false;
                    }
                }
            }
            return true;
        }
    }
}
