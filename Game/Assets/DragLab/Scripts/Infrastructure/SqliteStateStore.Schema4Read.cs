using System;
using System.Globalization;
using System.IO;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        const string Schema4MigrationName = "004-checkout-authority.sql";
        const string Schema4MigrationChecksum = "DSdWe7+wpTDGaQUkuoT2nk+dxT4Q7nVjLKL4u88kTwg=";

        internal static SqliteStateLoadResult ReadSchema4(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A database path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            Prepare();
            lock (gate)
            {
                using (var db = new SqliteNative(path, true))
                {
                    db.Exec("BEGIN");
                    try
                    {
                        var result = ReadSchema4Snapshot(db, catalog);
                        // This reader observes a pinned WAL view. Reset intent and floor
                        // reconciliation belongs to the write-fenced reopen path.
                        if (result.Generation < ResetFloor(path))
                            throw new NotSupportedException("Recovery database predates the committed reset.");
                        db.Exec("COMMIT");
                        return result;
                    }
                    catch
                    {
                        try { db.Exec("ROLLBACK"); } catch { }
                        throw;
                    }
                }
            }
        }

        static SqliteStateLoadResult ReadSchema4Snapshot(SqliteNative db, MechanicalCatalog catalog)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 4 reads require a caller-owned transaction.");
            VerifySchema4Identity(db);

            TypedStateRecord[] checkoutRows = Schema4CheckoutTables.Read(db);
            var coldRows = Rows(db);
            Schema4ColdProjection.VerifyCold(coldRows.Values);
            bool empty = db.Scalar("SELECT COUNT(*) FROM profile_economy") == "0";
            long generation = VerifyMigrationClock(db, "reset_generation", !empty);
            long commit = VerifyMigrationClock(db, "commit_id", !empty);
            long revision = VerifyMigrationClock(db, "ledger_revision", !empty);
            var receiptIntegrity = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, generation, commit, revision);
            if (empty && checkoutRows.Length != 0)
                throw new InvalidDataException("Empty bootstrap contains schema 4 profile authority rows.");
            return ReadStateSnapshot(db, null, loaded =>
            {
                if (loaded.TypedData == null || loaded.TypedData.Economy == null)
                    return null;
                var cold = JsonUtility.FromJson<PlayerProfile>(loaded.LegacyJson);
                if (cold == null) throw new InvalidDataException("Schema 4 cold profile could not be decoded.");
                cold.storageCommit = loaded.Commit;
                // Restore placement/physical authority before v3 fluid/economy payloads.
                Schema4CheckoutProfile.Restore(cold, checkoutRows);
                loaded.TypedData.ApplyTo(cold);
                LegacyProfileDecoder.ValidateLoadedV12(cold, catalog);
                return cold;
            }, out _, true, true, checkoutRows, receiptIntegrity);
        }

        // Recover a retained command from a verified primary without running the
        // ordinary open/migration, backup restore or checkpoint merge paths.
        internal static SqliteStateLoadResult ReadPrimaryForControlledRecovery(string path, MechanicalCatalog catalog,
            TypedCheckoutWriteCommand checkout = null)
        {
            Prepare();
            lock (gate)
            {
                if (path != Primary(path) || !IsDatabase(path))
                    throw new InvalidDataException("The selected primary database is unavailable for controlled recovery.");
                long initialResetFloor = ResetFloor(path);
                using var db = new SqliteNative(path, true);
                db.Exec("BEGIN");
                try
                {
                    SqliteStateLoadResult state;
                    if (db.Scalar("PRAGMA user_version") == "4")
                        state = ReadSchema4Snapshot(db, catalog);
                    else
                    {
                        VerifySchema3Identity(db);
                        state = ReadStateSnapshot(db, null, input => MaterializeSchema3ForMigration(input, catalog),
                            out _, verifyV3Relations: true);
                    }
                    if (checkout != null) VerifyCheckoutRecovery(db, state, checkout);
                    if (state.Generation < Math.Max(initialResetFloor, ResetFloor(path)) ||
                        db.Scalar("SELECT 1 FROM pending_checkpoints LIMIT 1") != null)
                        throw new InvalidDataException("A reset or pending race checkpoint prevents controlled recovery.");
                    db.Exec("COMMIT");
                    return state;
                }
                catch
                {
                    try { db.Exec("ROLLBACK"); } catch { }
                    throw;
                }
            }
        }

        static PlayerProfile MaterializeSchema3ForMigration(SqliteStateLoadResult input, MechanicalCatalog catalog)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (input.ValidatedMigrationProfile != null) return input.ValidatedMigrationProfile;
            if (input.TypedData == null || input.TypedData.Economy == null) return null;
            var profile = JsonUtility.FromJson<PlayerProfile>(input.LegacyJson);
            if (profile == null) throw new InvalidDataException("Schema 3 migration profile could not be decoded.");
            profile.storageCommit = input.Commit;
            input.TypedData.ApplyTo(profile);
            LegacyProfileDecoder.ValidateLoadedV12(profile, catalog);
            return profile;
        }

        static void VerifySchema4Identity(SqliteNative db)
        {
            if (db.Scalar("PRAGMA user_version") != "4" ||
                db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Schema 4 database identity is invalid.");
            var history = db.Query("SELECT version,name,checksum FROM schema_migrations ORDER BY version");
            if (history.Count != 4) throw new InvalidDataException("Schema 4 migration history is incomplete.");
            for (int i = 0; i < 3; i++)
                if (history[i][0] != (i + 1).ToString(CultureInfo.InvariantCulture) || !HistoryMatches(migrations[i], history[i][2]))
                    throw new NotSupportedException("Schema 4 predecessor migration history does not match this build.");
            if (history[3][0] != "4" || history[3][1] != Schema4MigrationName || history[3][2] != Schema4MigrationChecksum)
                throw new NotSupportedException("Schema 4 checkout-authority migration history does not match this build.");
            RequireTriggerFreeMigrationSchema(db);
        }

    }
}
