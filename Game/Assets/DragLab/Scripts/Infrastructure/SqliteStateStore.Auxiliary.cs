using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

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
            => WriteCheckpointCore(path, run, json, storageCommit, ledgerRevision, null, null);

        internal static void WriteRaceCheckpoint(string path, RunCheckpoint snapshot, CheckoutCarCoreWitness car,
            long storageCommit, long ledgerRevision)
        {
            if (car == null || snapshot.ownedVehicleId != car.CarId)
                throw new InvalidDataException("Race checkpoint owner changed.");
            string payload = TypedRaceJournal.Encode(snapshot, storageCommit, ledgerRevision);
            WriteCheckpointCore(path, snapshot.runId, payload, storageCommit, ledgerRevision, snapshot, car);
        }

        static void WriteCheckpointCore(string path, string run, string json, long? storageCommit,
            long? ledgerRevision, RunCheckpoint snapshot, CheckoutCarCoreWitness car)
        {
            lock (gate)
            {
                using var db = OpenPreparedAuxiliaryPrimary(path);
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    int schema = VerifyAuxiliarySchema(db, path, allowSchema8: true);
                    long generation = VerifyCheckpointGeneration(path, db);
                    if ((storageCommit.HasValue && storageCommit.Value != VerifyMigrationClock(db, "commit_id", true)) ||
                        (ledgerRevision.HasValue && ledgerRevision.Value != VerifyMigrationClock(db, "ledger_revision", true)))
                        throw new InvalidDataException("The race checkpoint belongs to an earlier committed owner.");
                    if (schema == SelectedSchema8Version)
                    {
                        if (snapshot == null) throw new InvalidDataException("A typed race checkpoint is required.");
                        VerifyRaceEntry(db, snapshot, car);
                    }
                    if (snapshot != null)
                    {
                        string previous = db.Scalar("SELECT payload FROM pending_checkpoints WHERE run_id=?", run);
                        if (previous != null)
                        {
                            var prior = RaceCheckpointStore.DecodeDatabaseRow(previous, run, storageCommit.Value, out long revision);
                            if (revision != ledgerRevision || prior.tick >= snapshot.tick)
                                throw new InvalidDataException("The durable race journal tick must advance.");
                            RaceCheckpointStore.ValidateProgress(prior, snapshot);
                        }
                    }
                    using (var insert = db.Prepare("INSERT INTO pending_checkpoints(run_id,payload) VALUES(?,?) " +
                        "ON CONFLICT(run_id) DO UPDATE SET payload=excluded.payload"))
                        insert.Execute(run, json);
                    FailureInjection?.Invoke("race-journal:before-commit");
                    if (generation < ResetFloor(path))
                        throw new InvalidDataException("A newer reset fenced the race checkpoint.");
                    db.Exec("COMMIT");
                    FailureInjection?.Invoke("race-journal:after-commit");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        // The existing run receipt is still a cold row until race storage migration.
        // Read and authenticate just the entered run, independently of garage selection.
        static void VerifyRaceEntry(SqliteNative db, RunCheckpoint snapshot, CheckoutCarCoreWitness car)
        {
            VerifyScopedCarWrite(db, car.CarId, car, requireMountedEngine: true);
            string key = "id:" + snapshot.runId;
            const string collection = "$/runCheckpoints";
            var rows = db.Query("SELECT ordinal,payload FROM state_records WHERE collection=? AND record_key=?", collection, key);
            if (rows.Count != 1) throw new InvalidDataException("No durable entry for the queued run.");
            var entry = new StateRows.Row { path = collection, key = key,
                order = int.Parse(rows[0][0], CultureInfo.InvariantCulture), json = rows[0][1] };
            if (db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family='legacy' AND record_key=?", entry.Id) != Hex(LegacyHash(entry)))
                throw new InvalidDataException("Race entry integrity changed.");
            var values = StateRows.Fields(entry.json).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
            if (StateRows.Unquote(values["runId"]) != snapshot.runId || StateRows.Unquote(values["ownedVehicleId"]) != car.CarId ||
                values["settled"] != "false" || long.Parse(values["tick"], CultureInfo.InvariantCulture) >= snapshot.tick)
                throw new InvalidDataException("The race entry is closed, stale or belongs to another vehicle.");
        }

        internal static string[] Checkpoints(string path) => ReadJournalRows(path).Select(row => row.Payload).ToArray();

        internal static (string Run, string Payload)[] ReadJournalRows(string path)
        {
            lock (gate)
            {
                if (!File.Exists(path)) return Array.Empty<(string, string)>();
                using var db = OpenPreparedAuxiliaryPrimary(path, readOnly: true);
                db.Exec("BEGIN");
                try
                {
                    VerifyAuxiliarySchema(db, path, allowSchema8: true);
                    long generation = VerifyCheckpointGeneration(path, db);
                    var payloads = db.Query("SELECT run_id,payload FROM pending_checkpoints ORDER BY run_id")
                        .Select(row => (row[0], row[1])).ToArray();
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
                    int schema = VerifyAuxiliarySchema(db, path, allowSchema8: true);
                    long generation = VerifyCheckpointGeneration(path, db);
                    if (schema == SelectedSchema8Version && db.Scalar("SELECT 1 FROM pending_checkpoints LIMIT 1") != null)
                        throw new InvalidDataException("Race checkpoints must retire with the committed resources.");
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
