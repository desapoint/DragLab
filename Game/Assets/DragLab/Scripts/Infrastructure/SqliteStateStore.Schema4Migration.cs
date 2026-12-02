using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        // This entry remains isolated until the v3 legacy-write compatibility checkpoint.
        // It intentionally does not change Open() or the default schema version.
        internal static SqliteStateLoadResult InstallSchema4(string path, string migrationSql, MechanicalCatalog catalog)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A source database path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (string.IsNullOrEmpty(migrationSql) || migrationSql.IndexOf('\r') >= 0 || Hash(migrationSql) != Schema4MigrationChecksum)
                throw new InvalidDataException("Schema-4 migration SQL does not match the approved UTF-8/LF fixture.");

            Prepare();
            lock (gate)
            {
                // This pass strictly authenticates the complete v3 state and prepares
                // durable original-version evidence before the migration writer opens.
                PrepareSchema3MigrationBackup(path,
                    result => MaterializeSchema3ForMigration(result, catalog));
                FailureInjection?.Invoke("migration:4:backup-verified");

                using (var db = new SqliteNative(path))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    try
                    {
                        VerifySchema3Identity(db);
                        string backup = path + ".schema-3.bak";
                        if (!IsSelfContainedSchema3Backup(backup))
                            throw new InvalidDataException("Schema-3 original backup is not self-contained.");
                        using (var original = new SqliteNative(backup, true))
                        {
                            original.Exec("BEGIN");
                            ValidateSchema3Backup(original);
                            if (!ExactSchema3Rows(original, db))
                                throw new InvalidDataException("Schema-3 source changed after authentication and backup verification.");
                            original.Exec("COMMIT");
                        }

                        // Another process may have refreshed the shared backup path after
                        // preflight. Derive the backfill from the exact write-locked source.
                        bool populated = db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0";
                        VerifyMigrationClock(db, "reset_generation", populated);
                        VerifyMigrationClock(db, "commit_id", populated);
                        var locked = ReadStateSnapshot(db, null, result => MaterializeSchema3ForMigration(result, catalog),
                            out var originalLegacy, true, true);

                        // Reconcile only after strict authentication under the writer lock.
                        ResolveResetIntent(path, locked.Generation, locked.Commit);
                        if (locked.Generation < ResetFloor(path))
                            throw new NotSupportedException("Schema-3 migration source predates the committed reset floor.");

                        bool emptyBootstrap = locked.TypedData.Economy == null;
                        PlayerProfile profile = locked.LoadedProfile;
                        TypedStateRecord[] checkoutRows = emptyBootstrap
                            ? Array.Empty<TypedStateRecord>()
                            : Schema4CheckoutProfile.Capture(profile);
                        var originalTypedRows = ReadAllTypedRecords(db);

                        FailureInjection?.Invoke("migration:4:source-verified");
                        db.Exec(migrationSql);
                        using (var history = db.Prepare("INSERT INTO schema_migrations(version,name,checksum,applied_utc) VALUES(?,?,?,?)"))
                            history.Execute(4, Schema4MigrationName, Schema4MigrationChecksum, RuntimeEntropy.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                        db.Exec("PRAGMA user_version=4");
                        FailureInjection?.Invoke("migration:4");

                        Schema4CheckoutTables.Insert(db, checkoutRows);
                        var coldRows = Schema4ColdProjection.Strip(originalLegacy.Values);
                        var coldById = coldRows.ToDictionary(row => row.Id, StringComparer.Ordinal);
                        using (var remove = db.Prepare("DELETE FROM state_records WHERE collection=? AND record_key=?"))
                        using (var update = db.Prepare("UPDATE state_records SET ordinal=?,payload=? WHERE collection=? AND record_key=?"))
                        {
                            foreach (var prior in originalLegacy.Values)
                            {
                                if (!coldById.TryGetValue(prior.Id, out var next))
                                    remove.Execute(prior.path, prior.key);
                                else if (prior.order != next.order || prior.json != next.json)
                                    update.Execute(next.order, next.json, prior.path, prior.key);
                            }
                        }
                        FailureInjection?.Invoke("migration:4:backfilled");
                        db.Exec("DROP VIEW IF EXISTS owned_parts");
                        FailureInjection?.Invoke("migration:4:legacy-stripped");

                        var remaining = Rows(db);
                        var typedRows = originalTypedRows.Concat(checkoutRows).ToArray();
                        RebuildIntegrity(db, remaining.Values, typedRows);
                        SetMeta(db, "digest_algorithm", "xor-sha256-records-v2");
                        SetMeta(db, "records_digest", AggregateV2(remaining.Values, typedRows));
                        FailureInjection?.Invoke("migration:4:integrity-ready");

                        // Strict schema-4 reread hydrates the persisted authority. Comparing
                        // its canonical checkout hashes to the prepared rows proves that no
                        // backfilled profile value was silently normalized.
                        var reread = ReadSchema4Snapshot(db, catalog);
                        if (reread == null || (emptyBootstrap ? reread.LoadedProfile != null : reread.LoadedProfile == null))
                            throw new InvalidDataException("Schema-4 migration snapshot did not restore the expected profile state.");
                        var persistedCheckout = emptyBootstrap
                            ? Array.Empty<TypedStateRecord>()
                            : Schema4CheckoutProfile.Capture(reread.LoadedProfile);
                        VerifyCheckoutHashes(checkoutRows, persistedCheckout);
                        FailureInjection?.Invoke("migration:4:validated");
                        FailureInjection?.Invoke("migration:4:before-commit");
                        if (locked.Generation < ResetFloor(path))
                            throw new NotSupportedException("Schema-4 migration would cross a newer reset floor.");
                        db.Exec("COMMIT");
                        return reread;
                    }
                    catch
                    {
                        try { db.Exec("ROLLBACK"); } catch { }
                        throw;
                    }
                }
            }
        }

        static void VerifyCheckoutHashes(IReadOnlyList<TypedStateRecord> expected, IReadOnlyList<TypedStateRecord> actual)
        {
            var left = expected.ToDictionary(row => row.TableName + "\n" + row.RecordKey, row => row.HashHex(), StringComparer.Ordinal);
            var right = actual.ToDictionary(row => row.TableName + "\n" + row.RecordKey, row => row.HashHex(), StringComparer.Ordinal);
            if (left.Count != right.Count || left.Any(pair => !right.TryGetValue(pair.Key, out string hash) || hash != pair.Value))
                throw new InvalidDataException("Schema-4 checkout rows differ from the authenticated migration backfill.");
        }
    }
}
