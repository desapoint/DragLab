using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        static SqliteNative OpenPreparedAuxiliaryPrimary(string path, bool readOnly = false)
        {
            if (migrations == null)
                throw new InvalidOperationException("The profile owner must prepare save storage before dispatch.");
            path = Path.GetFullPath(path);
            if (path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || !IsDatabase(path))
                throw new InvalidDataException("A current SQLite save primary is required.");
            return new SqliteNative(path, readOnly, create: false);
        }

        static int VerifyAuxiliarySchema(SqliteNative db, string path, bool allowSchema8 = false)
        {
            if (!db.IsInTransaction) throw new InvalidOperationException("Save identity requires a pinned SQLite transaction.");
            string version = db.Scalar("PRAGMA user_version");
            if (version == SchemaVersion.ToString(CultureInfo.InvariantCulture))
            {
                VerifySchema3Identity(db);
                RequireStableSelectedAuthority(path, SchemaVersion);
                return SchemaVersion;
            }
            if (allowSchema8 && version == SelectedSchema8Version.ToString(CultureInfo.InvariantCulture))
                return VerifyCheckoutSchema(db, path);
            if (IsSelectedAuthorityVersion(version) ||
                version == SelectedSchema7Version.ToString(CultureInfo.InvariantCulture))
                return VerifySelectedCommandAuthority(db, path);
            throw new NotSupportedException("This save schema cannot service an auxiliary transaction.");
        }

        internal static void WriteCheckpoint(string path, string run, string json, long? storageCommit = null,
            long? ledgerRevision = null)
        {
            lock (gate)
            {
                using var db = OpenPreparedAuxiliaryPrimary(path);
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifyAuxiliarySchema(db, path);
                    long generation = VerifyCheckpointGeneration(path, db);
                    if ((storageCommit.HasValue && storageCommit.Value != VerifyMigrationClock(db, "commit_id", true)) ||
                        (ledgerRevision.HasValue && ledgerRevision.Value != VerifyMigrationClock(db, "ledger_revision", true)))
                        throw new InvalidDataException("The race checkpoint belongs to an earlier committed owner.");
                    using (var insert = db.Prepare("INSERT INTO pending_checkpoints(run_id,payload) VALUES(?,?) " +
                        "ON CONFLICT(run_id) DO UPDATE SET payload=excluded.payload"))
                        insert.Execute(run, json);
                    if (generation < ResetFloor(path))
                        throw new InvalidDataException("A newer reset fenced the race checkpoint.");
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        internal static string[] Checkpoints(string path)
        {
            lock (gate)
            {
                if (!File.Exists(path)) return Array.Empty<string>();
                using var db = OpenPreparedAuxiliaryPrimary(path, readOnly: true);
                db.Exec("BEGIN");
                try
                {
                    VerifyAuxiliarySchema(db, path);
                    long generation = VerifyCheckpointGeneration(path, db);
                    var payloads = db.Query("SELECT payload FROM pending_checkpoints ORDER BY run_id").Select(row => row[0]).ToArray();
                    if (generation < ResetFloor(path))
                        throw new InvalidDataException("A newer reset fenced the race checkpoint read.");
                    db.Exec("COMMIT");
                    return payloads;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        internal static void ClearCheckpoints(string path)
        {
            lock (gate)
            {
                if (!File.Exists(path)) return;
                using var db = OpenPreparedAuxiliaryPrimary(path);
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    VerifyAuxiliarySchema(db, path);
                    long generation = VerifyCheckpointGeneration(path, db);
                    db.Exec("DELETE FROM pending_checkpoints");
                    if (generation < ResetFloor(path))
                        throw new InvalidDataException("A newer reset fenced race checkpoint retirement.");
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static long VerifyCheckpointGeneration(string path, SqliteNative db)
        {
            long generation = VerifyMigrationClock(db, "reset_generation", true);
            if (generation < ResetFloor(path))
                throw new InvalidDataException("Race checkpoints predate the current reset.");
            return generation;
        }
    }
}
