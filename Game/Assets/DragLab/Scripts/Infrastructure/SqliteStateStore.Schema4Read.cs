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
        const string Schema4MigrationName = "004-checkout-authority.sql";
        const string Schema4MigrationChecksum = "DSdWe7+wpTDGaQUkuoT2nk+dxT4Q7nVjLKL4u88kTwg=";

        internal static SqliteStateLoadResult ReadSchema4(string path, MechanicalCatalog catalog)
            => ReadSelectedAuthorityFile(path, catalog, schema4Only: true);

        internal static SqliteStateLoadResult ReadSelectedAuthority(string path, MechanicalCatalog catalog)
            => ReadSelectedAuthorityFile(path, catalog, schema4Only: false);

        static SqliteStateLoadResult ReadSelectedAuthorityFile(string path, MechanicalCatalog catalog, bool schema4Only)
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
                        int floor = schema4Only ? CheckoutSchema : SelectedAuthorityFloor(Primary(path));
                        if (floor >= SelectedSchema7Version) VerifySelectedCommandAuthority(db, Primary(path), allowSchema8: true);
                        var result = floor == SelectedSchema8Version ? ReadSelectedSchema8InTransaction(db, catalog) :
                            floor == SelectedSchema7Version ? ReadSelectedSchema7InTransaction(db, catalog) :
                            ReadSelectedAuthoritySnapshot(db, catalog, schema4Only);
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

        internal static SqliteStateLoadResult ReadSchema4Snapshot(SqliteNative db, MechanicalCatalog catalog)
            => ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: true);

        static SqliteStateLoadResult ReadSupportedSelectedSnapshot(SqliteNative db, MechanicalCatalog catalog)
            => ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false);

        static SqliteStateLoadResult ReadSelectedAuthoritySnapshot(SqliteNative db, MechanicalCatalog catalog, bool schema4Only,
            int? verifiedVersion = null)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (!db.IsInTransaction) throw new InvalidOperationException("Selected save reads require a caller-owned transaction.");
            int version = verifiedVersion ?? VerifySelectedAuthorityIdentity(db);
            if (schema4Only && version != CheckoutSchema)
                throw new InvalidDataException("Expected the exact schema 4 predecessor.");
            bool typedRebuilds = version >= SelectedSchema5Version;
            bool typedPaints = version >= SelectedSchema6Version;
            bool typedSetups = version >= SelectedSchema7Version;
            bool typedVehicles = version == SelectedSchema8Version;
            bool empty = db.Scalar("SELECT COUNT(*) FROM profile_economy") == "0";
            if (!empty && !verifiedVersion.HasValue) ValidateSelectedLogicalContract(db);

            TypedStateRecord[] checkoutRows = typedVehicles
                ? Schema4CheckoutTables.ReadSchema8RetainedRows(db) : Schema4CheckoutTables.Read(db);
            TypedStateRecord[] vehicleRows = typedVehicles
                ? Schema4CheckoutTables.ReadVehiclePurchaseRows(db) : Array.Empty<TypedStateRecord>();
            var coldRows = Rows(db);
            Schema4ColdProjection.VerifyCold(coldRows.Values);
            if (typedRebuilds) Schema4ColdProjection.VerifyNoRebuilds(coldRows.Values);
            if (typedPaints) Schema4ColdProjection.VerifyNoCarPaint(coldRows.Values);
            if (typedSetups) Schema4ColdProjection.VerifyNoSavedSetups(coldRows.Values);
            if (typedPaints) TypedCarPaintProjection.VerifyOwners(db, checkoutRows);
            long generation = VerifyMigrationClock(db, "reset_generation", !empty);
            long commit = VerifyMigrationClock(db, "commit_id", !empty);
            long revision = VerifyMigrationClock(db, "ledger_revision", !empty);
            var receiptIntegrity = TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, generation, commit, revision);
            if (empty && (checkoutRows.Length != 0 || vehicleRows.Length != 0))
                throw new InvalidDataException("Empty bootstrap contains schema 4 profile authority rows.");
            IReadOnlyDictionary<string, string> vehicleDetails = null;
            IEnumerable<StateRows.Row> legacyProfileRows = typedVehicles
                ? Schema4ColdProjection.ConsumeSchema8OwnedCarDetails(coldRows.Values, vehicleRows
                    .Where(row => row.TableName == TypedGarageRecords.CarTable).Select(row => row.ReadText("car_id")).ToArray(),
                    out vehicleDetails)
                : null;
            var authorityRows = typedVehicles ? checkoutRows.Concat(vehicleRows).ToArray() : checkoutRows;
            return ReadStateSnapshot(db, null, loaded =>
            {
                if (loaded.TypedData == null || loaded.TypedData.Economy == null)
                    return null;
                var cold = JsonUtility.FromJson<PlayerProfile>(loaded.LegacyJson);
                if (cold == null) throw new InvalidDataException("Schema 4 cold profile could not be decoded.");
                cold.storageCommit = loaded.Commit;
                if (typedVehicles)
                {
                    var epochs = checkoutRows.Where(row => row.TableName == TypedMarketRecords.EpochTable).ToArray();
                    if (epochs.Length != 1) throw new InvalidDataException("Exactly one commerce epoch is required in schema 8.");
                    var owners = db.Query("SELECT id,kind,definition_id FROM owners")
                        .Select(row => (row[0], row[1], row[2])).ToArray();
                    cold.catalog = catalog;
                    TypedVehiclePurchaseProjection.Restore(cold, vehicleRows, owners, epochs[0], awaitingPhysicalAuthority: true);
                    Schema4ColdProjection.ApplySchema8OwnedCarDetails(cold, vehicleDetails);
                }
                // Restore placement/physical authority before v3 fluid/economy payloads.
                Schema4CheckoutProfile.Restore(cold, checkoutRows);
                if (typedRebuilds) TypedEngineRebuildRecords.Restore(cold, checkoutRows, catalog);
                if (typedPaints) TypedCarPaintProjection.Restore(cold, checkoutRows);
                if (typedSetups) cold.savedSetups = new List<SavedVehicleSetup>(
                    TypedSavedSetupRecords.Restore(checkoutRows, catalog));
                loaded.TypedData.ApplyTo(cold);
                if (typedVehicles) TypedVehiclePurchaseProjection.ValidateMaterializedAuthority(cold);
                LegacyProfileDecoder.ValidateLoadedV12(cold, catalog);
                return cold;
            }, out _, true, true, authorityRows, receiptIntegrity, legacyProfileRows);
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
                    string storedVersion = db.Scalar("PRAGMA user_version");
                    if (IsSelectedAuthorityVersion(storedVersion) || storedVersion == SelectedSchema7Version.ToString(CultureInfo.InvariantCulture) ||
                        storedVersion == SelectedSchema8Version.ToString(CultureInfo.InvariantCulture))
                    {
                        int version = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
                        state = version == SelectedSchema8Version ? ReadSelectedSchema8InTransaction(db, catalog) :
                            version == SelectedSchema7Version ? ReadSelectedSchema7InTransaction(db, catalog) :
                            ReadSupportedSelectedSnapshot(db, catalog);
                    }
                    else
                    {
                        VerifySchema3Identity(db);
                        RequireStableSelectedAuthority(path, SchemaVersion);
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

        static bool IsSelectedAuthorityVersion(string version) => version == "4" || version == "5" || version == "6";

        static void VerifySchema4Identity(SqliteNative db)
        {
            if (VerifySelectedAuthorityIdentity(db) != CheckoutSchema)
                throw new InvalidDataException("Expected the exact schema 4 predecessor.");
        }

        static int VerifySelectedAuthorityIdentity(SqliteNative db, bool allowSchema7 = false, bool allowSchema8 = false)
        {
            string storedVersion = db.Scalar("PRAGMA user_version");
            bool schema7 = allowSchema7 && storedVersion == SelectedSchema7Version.ToString(CultureInfo.InvariantCulture);
            bool schema8 = allowSchema8 && storedVersion == SelectedSchema8Version.ToString(CultureInfo.InvariantCulture);
            if ((!IsSelectedAuthorityVersion(storedVersion) && !schema7 && !schema8) ||
                db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Selected save database identity is invalid.");
            int version = int.Parse(storedVersion, CultureInfo.InvariantCulture);
            var history = db.Query("SELECT version,name,checksum FROM schema_migrations ORDER BY version");
            if (history.Count != version) throw new InvalidDataException("Selected save migration history is incomplete.");
            for (int i = 0; i < 3; i++)
                if (history[i][0] != (i + 1).ToString(CultureInfo.InvariantCulture) || !HistoryMatches(migrations[i], history[i][2]))
                    throw new NotSupportedException("Selected save predecessor migration history does not match this build.");
            if (history[3][0] != "4" || history[3][1] != Schema4MigrationName || history[3][2] != Schema4MigrationChecksum)
                throw new NotSupportedException("Schema 4 checkout-authority migration history does not match this build.");
            if (version >= SelectedSchema5Version &&
                (history[4][0] != "5" || history[4][1] != TypedEngineRebuildRecords.Schema5MigrationName ||
                    history[4][2] != TypedEngineRebuildRecords.Schema5MigrationChecksum))
                throw new NotSupportedException("Schema 5 engine rebuild migration history does not match this build.");
            if (version >= SelectedSchema6Version &&
                (history[5][0] != "6" || history[5][1] != TypedCarPaintRecord.Schema6MigrationName ||
                    history[5][2] != TypedCarPaintRecord.Schema6MigrationChecksum))
                throw new NotSupportedException("Schema 6 car paint migration history does not match this build.");
            if (version >= SelectedSchema7Version &&
                (history[6][0] != "7" || history[6][1] != SelectedSchema7MigrationName ||
                    history[6][2] != SelectedSchema7MigrationChecksum))
                throw new NotSupportedException("Schema 7 saved setup migration history does not match this build.");
            if (schema8 &&
                (history[7][0] != "8" || history[7][1] != SelectedSchema8MigrationName ||
                    history[7][2] != SelectedSchema8MigrationChecksum))
                throw new NotSupportedException("Schema 8 vehicle purchase migration history does not match this build.");
            RequireTriggerFreeMigrationSchema(db);
            return version;
        }

    }
}
