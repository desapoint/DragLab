using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        // Only unconverted commands use this bridge. Capture completes on the
        // owner thread. The database worker sees owned values and cold rows only.
        internal static Snapshot CaptureSchema4Legacy(PlayerProfile profile, string build, SaveTrace trace = null,
            int selectedAuthorityVersion = CheckoutSchema)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (selectedAuthorityVersion != CheckoutSchema && selectedAuthorityVersion != SelectedSchema5Version && selectedAuthorityVersion != SelectedSchema6Version && selectedAuthorityVersion != SelectedSchema7Version && selectedAuthorityVersion != SelectedSchema8Version)
                throw new ArgumentOutOfRangeException(nameof(selectedAuthorityVersion));
            Prepare();
            var details = selectedAuthorityVersion == SelectedSchema8Version
                ? profile.cars.ToDictionary(car => car.instanceId, car => new Schema4ColdProjection.CarDetailShape(car), StringComparer.Ordinal)
                : null;
            // The typed garage and seller values must precede Unity's inline-null normalization.
            var vehicleRows = details == null ? null : TypedVehiclePurchaseProjection.Capture(profile);
            Snapshot snapshot;
            try { snapshot = LegacyCaptureManaged(profile, build, trace); }
            finally
            {
                if (details != null)
                    foreach (var car in profile.cars) details[car.instanceId].RestoreNulls(car);
            }
            snapshot.SelectedAuthorityVersion = selectedAuthorityVersion;
            snapshot.Schema4Rows = Schema4CheckoutProfile.Capture(profile);
            snapshot.rows = Schema4ColdProjection.Strip(snapshot.rows);
            if (selectedAuthorityVersion >= SelectedSchema5Version)
            {
                snapshot.Schema4Rows = snapshot.Schema4Rows.Concat(TypedEngineRebuildRecords.Capture(profile)).ToArray();
                snapshot.rows = Schema4ColdProjection.StripRebuilds(snapshot.rows);
            }
            if (selectedAuthorityVersion >= SelectedSchema6Version)
            {
                snapshot.Schema4Rows = snapshot.Schema4Rows.Concat(TypedCarPaintProjection.Capture(profile)).ToArray();
                snapshot.rows = Schema4ColdProjection.StripCarPaint(snapshot.rows);
            }
            if (selectedAuthorityVersion >= SelectedSchema7Version)
            {
                snapshot.Schema4Rows = snapshot.Schema4Rows.Concat(CaptureSavedSetups(profile.savedSetups)).ToArray();
                snapshot.rows = Schema4ColdProjection.StripSavedSetups(snapshot.rows);
            }
            if (selectedAuthorityVersion == SelectedSchema8Version)
            {
                snapshot.Schema4Rows = snapshot.Schema4Rows.Concat(vehicleRows).ToArray();
                snapshot.rows = Schema4ColdProjection.StripSchema8PurchaseState(snapshot.rows, details);
                Schema4ColdProjection.VerifyNoSchema8PurchaseState(snapshot.rows);
            }
            return snapshot;
        }

        internal static void WriteSchema4Legacy(string path, Snapshot snapshot, bool reset = false)
            => WriteProfile(path, snapshot, reset, true);

        static SqliteNative OpenSchema4LegacyWriter(string path)
        {
            if (migrations == null) throw new InvalidOperationException("Prepare schema 4 save capture on its owner thread.");
            if (!File.Exists(path)) throw new FileNotFoundException("Schema 4 save database is missing.", path);
            return new SqliteNative(path, create: false);
        }

        static void CreateSelectedAuthorityRecoveryCopy(string path, SqliteNative source, int expectedSchema)
        {
            string version = expectedSchema.ToString(CultureInfo.InvariantCulture);
            bool schema8 = expectedSchema == SelectedSchema8Version;
            if (source.Scalar("PRAGMA user_version") != version) return;
            // A first save takes its recovery copy from a staged database. Use
            // a short sibling name so the two temporary suffixes and SQLite's
            // journal suffix cannot exceed the Windows path limit together.
            string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),
                ".backup-next-" + Guid.NewGuid().ToString("N"));
            try
            {
                source.Backup(temporary);
                long generation, commit;
                HandoffIdentity candidate = null;
                using (var copy = new SqliteNative(temporary))
                {
                    if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                        throw new IOException("Selected save recovery copy is not self-contained.");
                    copy.Exec("BEGIN");
                    if (VerifySelectedAuthorityIdentity(copy, allowSchema7: expectedSchema == SelectedSchema7Version,
                        allowSchema8: schema8) != expectedSchema)
                        throw new InvalidDataException("Selected save recovery copy changed schema.");
                    generation = VerifyMigrationClock(copy, "reset_generation", true);
                    commit = VerifyMigrationClock(copy, "commit_id", true);
                    long revision = VerifyMigrationClock(copy, "ledger_revision", true);
                    if (copy.Scalar("PRAGMA quick_check") != "ok" || copy.Query("PRAGMA foreign_key_check").Count != 0)
                        throw new InvalidDataException("Selected save recovery copy has invalid structure or ownership references.");
                    var history = TypedCheckoutReceiptStorage.ReadCanonicalHistory(copy, generation, commit, revision);
                    var residual = Rows(copy);
                    if (expectedSchema >= SelectedSchema5Version) Schema4ColdProjection.VerifyNoRebuilds(residual.Values);
                    var checkoutRows = ReadSelectedCheckoutRows(copy, schema8);
                    if (expectedSchema >= SelectedSchema6Version)
                    {
                        Schema4ColdProjection.VerifyNoCarPaint(residual.Values);
                        TypedCarPaintProjection.VerifyOwners(copy, checkoutRows);
                    }
                    if (expectedSchema >= SelectedSchema7Version)
                        Schema4ColdProjection.VerifyNoSavedSetups(residual.Values);
                    if (schema8)
                    {
                        VerifySchema8ColdRows(residual.Values, checkoutRows);
                        VerifySchema8RelationalProjections(copy);
                        candidate = ReadSelectedMetadataIdentity(copy);
                    }
                    VerifySchema4LegacyIntegrity(copy, residual, checkoutRows, commit, generation, revision, history);
                    copy.Exec("COMMIT");
                }
                lock (gate)
                {
                    // Ordinary backup work can finish after a newer reset. Only
                    // publish a copy from the current generation for this path.
                    using (var current = new SqliteNative(path, create: false))
                    {
                        current.Exec("BEGIN IMMEDIATE");
                        if (current.Scalar("PRAGMA user_version") != version ||
                            generation != VerifyMigrationClock(current, "reset_generation", true) ||
                            generation < ResetFloor(path))
                            return;
                        RequireStableSelectedAuthority(path, expectedSchema);
                        string recovery = path + ".bak";
                        if (expectedSchema == SelectedSchema7Version) RejectFutureSelectedSchema7Backup(path);
                        if (schema8 && (!SameIdentity(candidate, ReadSelectedMetadataIdentity(current)) ||
                            !CanPublishSchema8RecoveryCopy(recovery, candidate))) return;
                        if (File.Exists(recovery) && IsSelfContainedBackup(recovery))
                        {
                            if (RecoveryCopyIsNewer(recovery, version, generation, commit)) return;
                            File.Replace(temporary, recovery, null);
                        }
                        else
                            PublishOriginalVersionBackup(recovery, temporary);
                        current.Exec("COMMIT");
                    }
                    backupWarning = null;
                }
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        static bool RecoveryCopyIsNewer(string path, string version, long generation, long commit)
        {
            try
            {
                using (var db = new SqliteNative(path, true))
                return db.Scalar("PRAGMA user_version") == version &&
                        VerifyMigrationClock(db, "reset_generation", true) == generation &&
                        VerifyMigrationClock(db, "commit_id", true) > commit;
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException)
            {
                return false;
            }
        }

        static void RollbackSchema4LegacyWrite(SqliteNative db, string path, bool reset, long generation, long previousCommit)
        {
            if (!db.IsInTransaction) return;
            try
            {
                if (reset) DeleteExactSchema4ResetIntent(path, generation, previousCommit);
            }
            finally { db.Exec("ROLLBACK"); }
        }

        static void FinalizeSchema4Reset(SqliteNative db, string path, long generation, long commit, int expectedSchema)
        {
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                if (VerifySelectedAuthorityIdentity(db, allowSchema7: expectedSchema == SelectedSchema7Version,
                        allowSchema8: expectedSchema == SelectedSchema8Version) == expectedSchema &&
                    VerifyMigrationClock(db, "reset_generation", true) == generation &&
                    VerifyMigrationClock(db, "commit_id", true) >= commit && ResetFloor(path) <= generation)
                {
                    AtomicText(path + ".reset-generation", generation.ToString(CultureInfo.InvariantCulture));
                    DeleteExactSchema4ResetIntent(path, generation, commit - 1);
                }
                db.Exec("COMMIT");
            }
            catch
            {
                try { db.Exec("ROLLBACK"); } catch { }
                throw;
            }
        }

        static void DeleteExactSchema4ResetIntent(string path, long generation, long previousCommit)
        {
            string marker = path + ".reset-intent";
            if (File.Exists(marker) && File.ReadAllText(marker, System.Text.Encoding.UTF8) ==
                generation.ToString(CultureInfo.InvariantCulture) + "|" + previousCommit.ToString(CultureInfo.InvariantCulture))
                File.Delete(marker);
        }

        static Dictionary<(string Family, string Key), string> VerifySchema4LegacyIntegrity(SqliteNative db,
            IReadOnlyDictionary<string, StateRows.Row> legacy, IReadOnlyList<TypedStateRecord> checkout,
            long commit, long generation, long ledgerRevision, IReadOnlyList<CheckoutReceiptDigest> receipts)
        {
            var stored = db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity")
                .ToDictionary(row => (row[0], row[1]), row => row[2]);
            var sum = new byte[32];
            int expected = 0;
            foreach (var row in legacy.Values)
            {
                row.digest = LegacyHash(row);
                VerifyBridgeHash(stored, "legacy", row.Id, row.digest, sum);
                expected++;
            }
            var typed = ReadAllTypedRecords(db);
            var economy = SqliteTypedProfileData.FromStateRecords(typed).Economy;
            if (economy == null ? checkout.Count != 0 || !EmptyTypedBootstrap(db, legacy.Count, commit, generation)
                : economy.Revision != ledgerRevision)
                throw new InvalidDataException("Schema 4 save economy disagrees with its stored clock.");
            foreach (var row in typed.Concat(checkout))
            {
                VerifyBridgeHash(stored, row.TableName, row.RecordKey, row.HashBytes(), sum);
                expected++;
            }
            foreach (var receipt in receipts)
            {
                if (!stored.TryGetValue((receipt.Family, receipt.Key), out string saved) || saved != receipt.Hex)
                    throw new InvalidDataException("Schema 4 save integrity does not match its checkout receipt.");
                Xor(sum, receipt.Hash);
                expected++;
            }
            if (stored.Count != expected || Meta(db, "digest_algorithm") != "xor-sha256-records-v2" ||
                Meta(db, "records_digest") != Hex(sum))
                throw new InvalidDataException("Schema 4 save integrity disagrees with its stored digest.");
            return stored;
        }

        static void VerifyBridgeHash(Dictionary<(string Family, string Key), string> stored,
            string family, string key, byte[] hash, byte[] sum)
        {
            if (!stored.TryGetValue((family, key), out string saved) || saved != Hex(hash))
                throw new InvalidDataException("Schema 4 save integrity does not match " + family + "/" + key + ".");
            Xor(sum, hash);
        }

        static void PreserveSchema4EconomyOrder(IReadOnlyList<TypedStateRecord> prior, TypedStateRecord[] desired)
        {
            var oldOrders = prior.Where(row => row.TableName == SqliteEconomyReceipt.Table)
                .ToDictionary(row => row.RecordKey, row => row.ReadInt64("receipt_order"), StringComparer.Ordinal);
            if (oldOrders.Count == 0) return;
            long? offset = null;
            const string orderColumn = "receipt_order";
            foreach (var row in desired)
            {
                if (row.TableName != SqliteEconomyReceipt.Table || !oldOrders.TryGetValue(row.RecordKey, out long existing)) continue;
                long candidate = existing - row.ReadInt64(orderColumn);
                if (candidate < 0 || offset.HasValue && offset.Value != candidate)
                    throw new InvalidDataException("Schema 4 economy receipts changed their durable sequence.");
                offset = candidate;
            }
            for (int i = 0; i < desired.Length; i++)
            {
                var row = desired[i];
                if (row.TableName != SqliteEconomyReceipt.Table) continue;
                long start = offset ?? checked(oldOrders.Values.Max() + 1);
                if (start == 0) continue;
                long ordinal = checked(start + row.ReadInt64(orderColumn));
                desired[i] = new TypedStateRecord(row.TableName, row.RecordKey,
                    row.Fields().Select(field => field.Name == orderColumn ? TypedStateField.Int64(orderColumn, ordinal) : field));
                offset = start;
            }
        }

        static void PreserveCheckoutEconomyEvidence(IEnumerable<TypedStateRecord> prior, IEnumerable<TypedStateRecord> desired,
            IReadOnlyList<CheckoutReceiptDigest> history)
        {
            static string ReceiptId(TypedStateRecord row)
            {
                if (row.TableName == SqliteEconomyReceipt.Table) return row.RecordKey;
                if (row.TableName == "economy_receipt_items") return row.ReadText("receipt_id");
                return null;
            }
            var before = prior.ToLookup(ReceiptId, StringComparer.Ordinal);
            var after = desired.ToLookup(ReceiptId, StringComparer.Ordinal);
            foreach (string id in history.Select(receipt => receipt.DomainReceiptId).Distinct(StringComparer.Ordinal))
            {
                // Eviction is allowed. A surviving checkout's economy evidence
                // must match the same bytes authenticated before this write.
                if (!after.Contains(id)) continue;
                var expected = before[id].ToDictionary(row => (row.TableName, row.RecordKey), row => row.HashHex());
                var actual = after[id].ToArray();
                if (actual.Length != expected.Count || actual.Any(row =>
                    !expected.TryGetValue((row.TableName, row.RecordKey), out string hash) || hash != row.HashHex()))
                    throw new InvalidDataException("Legacy save would alter retained checkout economy evidence.");
            }
        }

        static string SyncSchema4LegacyIntegrity(SqliteNative db, Dictionary<(string Family, string Key), string> stored,
            IEnumerable<StateRows.Row> legacy, IEnumerable<TypedStateRecord> typed, IReadOnlyList<CheckoutReceiptDigest> receipts)
        {
            var sum = new byte[32];
            using (var upsert = db.Prepare("INSERT INTO record_integrity(family,record_key,row_hash_hex) VALUES(?,?,?) " +
                "ON CONFLICT(family,record_key) DO UPDATE SET row_hash_hex=excluded.row_hash_hex"))
            using (var delete = db.Prepare("DELETE FROM record_integrity WHERE family=? AND record_key=?"))
            {
                void Apply(string family, string key, string hex, ReadOnlySpan<byte> hash)
                {
                    if (!stored.TryGetValue((family, key), out string prior) || hex != prior)
                        upsert.Execute(family, key, hex);
                    stored.Remove((family, key));
                    Xor(sum, hash);
                }
                foreach (var row in legacy)
                {
                    byte[] hash = row.digest ?? LegacyHash(row);
                    Apply("legacy", row.Id, Hex(hash), hash);
                }
                foreach (var row in typed)
                    Apply(row.TableName, row.RecordKey, row.HashHex(), row.HashBytes());
                foreach (var receipt in receipts)
                    Apply(receipt.Family, receipt.Key, receipt.Hex, receipt.Hash);
                foreach (var key in stored.Keys)
                    delete.Execute(key.Family, key.Key);
            }
            return Hex(sum);
        }
    }
}
