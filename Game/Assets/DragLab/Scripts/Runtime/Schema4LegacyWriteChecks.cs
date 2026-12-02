#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>End-to-end legacy write bridge checks over authenticated schema 3 and 4 saves.</summary>
    public static class Schema4LegacyWriteChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static int passed;
        static StringBuilder report;

        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException("S07 schema4 legacy write check failed: " + label);
            passed++;
            report.AppendLine("PASS " + label);
        }

        static string Arg(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing argument " + name);
            return args[index + 1];
        }

        static string FileHash(string path)
        {
            if (!File.Exists(path)) return "absent";
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        static void CopyDatabase(string source, string target)
        {
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                if (File.Exists(target + suffix)) File.Delete(target + suffix);
            using (var db = new SqliteNative(source, true)) db.Backup(target);
        }

        static PlayerProfile MaterializeV3(SqliteStateLoadResult state, MechanicalCatalog catalog)
        {
            var profile = JsonUtility.FromJson<PlayerProfile>(state.LegacyJson);
            if (profile == null) throw new InvalidDataException("Cannot decode authenticated schema 3 profile.");
            profile.catalog = catalog;
            profile.storageCommit = state.Commit;
            state.TypedData.ApplyTo(profile);
            LegacyProfileDecoder.ValidateLoadedV12(profile, catalog);
            return profile;
        }

        static MechanicalCatalog Catalog()
            => new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));

        static string Ddl()
            => File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);

        static string Rows(SqliteNative db, string query)
            => string.Join("\n", db.Query(query).Select(row => string.Join("\u001f", row.Select(value => value ?? "<null>"))));

        static string Receipts(string path)
        {
            using (var db = new SqliteNative(path, true))
                return Rows(db, "SELECT 'economy_receipts',* FROM economy_receipts ORDER BY id") + "\n" +
                    Rows(db, "SELECT 'economy_receipt_items',* FROM economy_receipt_items ORDER BY receipt_id,item_kind,item_order") + "\n" +
                    Rows(db, "SELECT 'operation_receipts',* FROM operation_receipts ORDER BY save_slot,reset_generation,operation_id") + "\n" +
                    Rows(db, "SELECT 'fluid_refill_results',* FROM fluid_refill_results ORDER BY save_slot,reset_generation,operation_id");
        }

        static bool HasConvertedColdRows(SqliteNative db)
            => db.Scalar("SELECT COUNT(*) FROM state_records WHERE (collection='$' AND record_key IN ('parts','looseEngineElements')) OR collection IN ('$/parts','$/looseEngineElements','$/inventory/dealer','$/inventory/cart','$/inventory/market/parts','$/vehicleStock/completedRuns') OR collection LIKE '$/cars/%/engineAssemblyId%' OR collection LIKE '$/cars/%/tune%' OR collection LIKE '$/cars/%/installed/slots%' OR collection LIKE '$/engines/%/parentVehicleId%' OR collection LIKE '$/engines/%/storageId%' OR collection LIKE '$/engines/%/tune%' OR collection LIKE '$/engines/%/slots%'") != "0";

        static long MetaLong(SqliteNative db, string name)
            => long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name=?", name), CultureInfo.InvariantCulture);

        static TypedStateRecord PartOrder(string id, long order)
            => new TypedStateRecord("part_hardware", id, new[] {
                TypedStateField.Text("part_id", id), TypedStateField.Int64("owned_order", order),
                TypedStateField.Text("definition_id", "existing/definition"), TypedStateField.Int64("value_version", 1),
                TypedStateField.Int64("location", 0), TypedStateField.Null("owner_id"),
                TypedStateField.Null("slot"), TypedStateField.Null("storage_id") });

        static long Order(TypedStateRecord row)
            => row.Fields().Single(field => field.Name == "owned_order").Int64Value;

        static void CheckOrderPreservation()
        {
            var prior = new[] { PartOrder("a", 0), PartOrder("b", 3), PartOrder("c", 5), PartOrder("d", 8) };
            var ids = new[] { "a", "b", "c", "d" };
            int permutations = 0;
            void Permute(string[] values, int start)
            {
                if (start == values.Length)
                {
                    var desired = values.Select(id => PartOrder(id, -1)).ToArray();
                    var retained = Schema4CheckoutOrder.Preserve(prior, desired).Select(Order).ToArray();
                    Check(retained.All(value => value >= 0) && retained.Distinct().Count() == retained.Length &&
                        retained.SequenceEqual(retained.OrderBy(value => value)), "sparse ordinal preservation is valid under full permutation " + string.Join("", values));
                    permutations++;
                    return;
                }
                for (int i = start; i < values.Length; i++)
                {
                    (values[start], values[i]) = (values[i], values[start]);
                    Permute(values, start + 1);
                    (values[start], values[i]) = (values[i], values[start]);
                }
            }
            Permute(ids, 0);
            Check(permutations == 24, "all four-row permutations exercised");

            var crowdedPrior = new[] { PartOrder("anchor-a", 1), PartOrder("anchor-b", 10) };
            var crowded = Schema4CheckoutOrder.Preserve(crowdedPrior, new[] {
                PartOrder("new-a", -1), PartOrder("anchor-a", -1), PartOrder("new-b", -1), PartOrder("anchor-b", -1) });
            Check(crowded.Select(Order).SequenceEqual(new long[] { 0, 1, 2, 10 }), "crowded inserts retain the feasible later anchor and assign deterministic free ordinals");

            var maximum = Schema4CheckoutOrder.Preserve(new[] { PartOrder("tail", long.MaxValue) },
                new[] { PartOrder("tail", -1), PartOrder("new-tail", -1) });
            Check(maximum.Select(Order).SequenceEqual(new long[] { 0, 1 }), "long.MaxValue tail falls back without overflow when no later ordinal fits");
            Check(Schema4CheckoutOrder.Preserve(prior, Array.Empty<TypedStateRecord>()).Length == 0,
                "empty desired collection removes all sparse ordinals");
        }

        static string[] Canonical(PlayerProfile profile)
            => Schema4CheckoutProfile.Capture(profile).Select(row => row.TableName + "\u001f" + row.RecordKey + "\u001f" + row.HashHex())
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();

        static TypedStateRecord BindingWith(TypedStateRecord original, string slot, string part, long order)
        {
            const string table = "owner_slot_bindings";
            var owner = TypedStateField.Text("owner_id", original.ReadText("owner_id"));
            var slotField = TypedStateField.Text("slot", slot);
            return new TypedStateRecord(table, TypedStateEncoding.CompositeKey(owner, slotField),
                new[] { owner, slotField, TypedStateField.Text("part_id", part), TypedStateField.Int64("binding_order", order) });
        }

        static void CheckSqlReconciliation(string path)
        {
            using (var db = new SqliteNative(path))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    var current = Schema4CheckoutTables.Read(db);
                    var bindings = current.Where(row => row.TableName == "owner_slot_bindings")
                        .GroupBy(row => row.ReadText("owner_id")).First(group => group.Count() >= 2).Take(2).ToArray();
                    var first = bindings[0];
                    var second = bindings[1];
                    var replacement = BindingWith(second, "s07-test-destination", first.ReadText("part_id"), second.ReadInt64("binding_order"));
                    var moved = BindingWith(first, first.ReadText("slot"), second.ReadText("part_id"), first.ReadInt64("binding_order"));
                    var next = new[] { replacement, moved }.Concat(current.Except(bindings)).ToArray();
                    Schema4CheckoutTables.Reconcile(db, current, next);
                    Check(db.Query("PRAGMA foreign_key_check").Count == 0 &&
                        db.Scalar("SELECT part_id FROM owner_slot_bindings WHERE owner_id=? AND slot=?", first.ReadText("owner_id"), "s07-test-destination") == first.ReadText("part_id") &&
                        db.Scalar("SELECT part_id FROM owner_slot_bindings WHERE owner_id=? AND slot=?", first.ReadText("owner_id"), first.ReadText("slot")) == second.ReadText("part_id"),
                        "SQL write releases both conflicting values before a new slot key and a retained key claim them");

                    current = Schema4CheckoutTables.Read(db);
                    var product = current.First(row => row.TableName == TypedMarketRecords.StockTable);
                    var other = current.First(row => row.TableName == TypedMarketRecords.StockTable && row.RecordKey != product.RecordKey);
                    bool MatchesProduct(TypedStateRecord row, TypedStateRecord root) =>
                        row.TableName == TypedMarketRecords.AliasTable &&
                        row.ReadInt64("market_generation") == root.ReadInt64("market_generation") &&
                        row.ReadInt64("stock_order") == root.ReadInt64("stock_order");
                    int removedAliases = current.Count(row => MatchesProduct(row, product));
                    var remaining = current.Where(row => row != product && !MatchesProduct(row, product)).ToArray();
                    var otherAliases = current.Where(row => MatchesProduct(row, other)).Select(row => row.HashHex()).ToArray();
                    long changes = long.Parse(db.Scalar("SELECT total_changes()"), CultureInfo.InvariantCulture);
                    Schema4CheckoutTables.Reconcile(db, current, remaining);
                    long writes = long.Parse(db.Scalar("SELECT total_changes()"), CultureInfo.InvariantCulture) - changes;
                    var persisted = Schema4CheckoutTables.Read(db);
                    Check(removedAliases > 0 && otherAliases.Length > 0 &&
                        writes == removedAliases + 1 && !persisted.Any(row => MatchesProduct(row, product)) &&
                        persisted.Where(row => MatchesProduct(row, other)).Select(row => row.HashHex()).SequenceEqual(otherAliases),
                        "composite stock deletion touches only the matching product and its aliases");
                }
                finally { db.Exec("ROLLBACK"); }
            }
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !Environment.GetCommandLineArgs().Contains("-batchmode"))
                throw new InvalidOperationException("Run S07 schema4 legacy write checks in an isolated batch Editor outside play mode.");
            string[] args = Environment.GetCommandLineArgs();
            string run = Arg(args, "--draglab-s07-bridge-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length == "diagnostic-".Length ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-bridge-run diagnostic-<name>.");
            string fixtures = Path.GetFullPath(Arg(args, "--draglab-s07-v3-fixtures"));
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07BRIDGE", run));
            Directory.CreateDirectory(root);
            string output = Path.Combine(root, "schema4-legacy-write-checks.txt");
            if (File.Exists(output)) throw new IOException("Use a new isolated schema4 bridge run directory.");
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            passed = 0;
            var catalog = Catalog();
            try
            {
                string ddl = Ddl();
                CheckOrderPreservation();
                foreach (string name in new[] { "1cars-0spares", "5cars-24spares" })
                {
                    string source = Path.Combine(fixtures, name, "fixture", "save-slot-1.sqlite3");
                    if (!File.Exists(source)) throw new FileNotFoundException("Required accepted S07 schema3 fixture is missing.", source);
                    string path = Path.Combine(root, name + "-bridge.sqlite3");
                    CopyDatabase(source, path);
                    SqliteStateStore.Invalidate();
                    SqliteStateStore.InstallSchema4(path, ddl, catalog);
                    if (name == "1cars-0spares") CheckSqlReconciliation(path);
                    var initial = SqliteStateStore.ReadSchema4(path, catalog);
                    string beforeReceipts = Receipts(path);
                    using (var db = new SqliteNative(path, true))
                    {
                        Check(db.Scalar("SELECT COUNT(*) FROM operation_receipts") == "3", name + " fixture has three authenticated operation receipts after migration");
                        Check(db.Scalar("SELECT COUNT(*) FROM fluid_refill_results") == "3" &&
                            db.Scalar("SELECT COUNT(*) FROM fluid_refill_results f JOIN operation_receipts o USING(save_slot,reset_generation,operation_id)") == "3",
                            name + " fixture has three real typed refill results joined to their operation receipts");
                    }
                    var ordinary = SqliteStateStore.CaptureSchema4Legacy(initial.LoadedProfile, Application.version);
                    System.Threading.Tasks.Task.Run(() => SqliteStateStore.WriteSchema4Legacy(path, ordinary)).GetAwaiter().GetResult();
                    SqliteStateStore.DrainBackups();
                    var reopened = SqliteStateStore.ReadSchema4(path, catalog);
                    Check(Receipts(path) == beforeReceipts, name + " ordinary legacy bridge write preserves every economy and typed refill receipt exactly");
                    Check(reopened.Commit == ordinary.committed && reopened.LoadedProfile.revision == initial.LoadedProfile.revision,
                        name + " ordinary bridge write commits and strict reopen retains profile revision");
                    using (var db = new SqliteNative(path, true))
                    {
                        Check(!HasConvertedColdRows(db), name + " ordinary bridge does not recreate converted v3 cold rows");
                        Check(db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0,
                            name + " ordinary bridge leaves strict SQLite integrity");
                    }

                    Dictionary<string, long> oldPartOrders;
                    using (var db = new SqliteNative(path, true))
                        oldPartOrders = db.Query("SELECT part_id,owned_order FROM part_hardware WHERE owned_order IS NOT NULL")
                            .ToDictionary(row => row[0], row => long.Parse(row[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);

                    // A legal condition edit on an existing identity and deletion of an earlier owned
                    // inventory part exercise keyed sync without inventing assets.
                    var edited = reopened.LoadedProfile;
                    var existing = edited.parts.FirstOrDefault(part => part != null && part.condition != null);
                    if (existing == null) throw new InvalidDataException(name + " fixture has no editable owned part.");
                    string existingId = existing.instanceId;
                    existing.condition.health = existing.condition.health > 0.4f ? 0.4f : 0.6f;
                    long maxOwnedOrder = oldPartOrders.Count == 0 ? -1 : oldPartOrders.Values.Max();
                    var removable = edited.parts.FirstOrDefault(part => part != null && part.location == PartLocation.Inventory &&
                        part.instanceId != existingId && oldPartOrders.TryGetValue(part.instanceId, out long order) && order < maxOwnedOrder);
                    bool removed = removable != null;
                    if (name == "5cars-24spares" && !removed)
                        throw new InvalidDataException("The large accepted fixture lacks an earlier owned inventory part for sparse-removal coverage.");
                    if (removed) edited.parts.Remove(removable);
                    var editSnapshot = SqliteStateStore.CaptureSchema4Legacy(edited, Application.version);
                    SqliteStateStore.WriteSchema4Legacy(path, editSnapshot);
                    SqliteStateStore.DrainBackups();
                    var afterEdit = SqliteStateStore.ReadSchema4(path, catalog);
                    Check(afterEdit.LoadedProfile.parts.Any(part => part.instanceId == existingId && part.condition.health == existing.condition.health),
                        name + " common existing-part condition edit survives ordinary bridge write");
                    Check(!removed || afterEdit.LoadedProfile.parts.All(part => part.instanceId != removable.instanceId),
                        name + " existing inventory part deletion is keyed and does not fabricate replacement parts");
                    Check(Receipts(path) == beforeReceipts, name + " common-part edits do not retire receipts");
                    using (var db = new SqliteNative(path, true))
                    {
                        var survivingOrders = db.Query("SELECT part_id,owned_order FROM part_hardware WHERE owned_order IS NOT NULL")
                            .ToDictionary(row => row[0], row => long.Parse(row[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);
                        Check(survivingOrders.All(pair => oldPartOrders.TryGetValue(pair.Key, out long oldOrder) && oldOrder == pair.Value),
                            name + " keyed removals preserve every surviving original owned ordinal");
                        if (removed)
                            Check(survivingOrders.Values.Any(order => survivingOrders.Values.Any(later => later > order + 1)),
                                name + " removal leaves the established sparse owned-order sequence intact");
                    }

                    string beforeFailureRows = Receipts(path);
                    long beforeFailureCommit = afterEdit.Commit;
                    using (var db = new SqliteNative(path))
                        db.Exec("INSERT INTO pending_checkpoints(run_id,payload) VALUES('s07-bridge-fixture','{}')");
                    var failedSnapshot = SqliteStateStore.CaptureSchema4Legacy(afterEdit.LoadedProfile, Application.version);
                    bool injected = false;
                    SqliteStateStore.FailureInjection = label => { if (label == "before-commit") { injected = true; throw new IOException("S07 bridge before-commit injection"); } };
                    bool failed = false;
                    try { SqliteStateStore.WriteSchema4Legacy(path, failedSnapshot); }
                    catch (IOException error) when (error.Message == "S07 bridge before-commit injection") { failed = true; }
                    finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                    var afterFailure = SqliteStateStore.ReadSchema4(path, catalog);
                    Check(injected && failed && afterFailure.Commit == beforeFailureCommit && Receipts(path) == beforeFailureRows,
                        name + " injected pre-commit failure rolls back without publishing a result");
                    using (var db = new SqliteNative(path, true))
                        Check(db.Scalar("SELECT run_id FROM pending_checkpoints WHERE run_id='s07-bridge-fixture'") == "s07-bridge-fixture",
                            name + " failed write preserves the pending race checkpoint");

                    string marker = path + ".reset-generation";
                    string oldMarker = File.Exists(marker) ? File.ReadAllText(marker, Utf8) : null;
                    long generation;
                    using (var db = new SqliteNative(path, true)) generation = MetaLong(db, "reset_generation");
                    File.WriteAllText(marker, checked(generation + 1).ToString(CultureInfo.InvariantCulture), Utf8);
                    var staleSnapshot = SqliteStateStore.CaptureSchema4Legacy(afterFailure.LoadedProfile, Application.version);
                    bool staleRejected = false;
                    try { SqliteStateStore.WriteSchema4Legacy(path, staleSnapshot); }
                    catch (NotSupportedException) { staleRejected = true; }
                    finally
                    {
                        if (oldMarker == null) File.Delete(marker); else File.WriteAllText(marker, oldMarker, Utf8);
                        SqliteStateStore.Invalidate();
                    }
                    Check(staleRejected, name + " stale owner reset clock refuses ordinary bridge write");
                    Check(Canonical(SqliteStateStore.ReadSchema4(path, catalog).LoadedProfile).Length > 0,
                        name + " strict reopen remains available after stale owner rejection");

                    var priorWindow = afterFailure.LoadedProfile;
                    priorWindow.economyReceipts.RemoveAt(0);
                    SqliteStateStore.WriteSchema4Legacy(path, SqliteStateStore.CaptureSchema4Legacy(priorWindow, Application.version));
                    var shifted = SqliteStateStore.ReadSchema4(path, catalog);
                    string shiftedHistory = Receipts(path);
                    SqliteStateStore.WriteSchema4Legacy(path, SqliteStateStore.CaptureSchema4Legacy(shifted.LoadedProfile, Application.version));
                    SqliteStateStore.DrainBackups();
                    using (var db = new SqliteNative(path, true))
                        Check(db.Scalar("SELECT MIN(receipt_order) FROM economy_receipts") == "1" &&
                            db.Scalar("SELECT COUNT(*) FROM operation_receipts") == "3" &&
                            db.Scalar("SELECT COUNT(*) FROM pending_checkpoints") == "0" && Receipts(path) == shiftedHistory,
                            name + " ordinary writes preserve offset receipt order and retire the merged checkpoint once");

                    string backupBeforeReset = FileHash(path + ".bak");
                    var current = SqliteStateStore.ReadSchema4(path, catalog).LoadedProfile;
                    var reset = current.RestartKeepingPreferences(RuntimeEntropy.UtcNow.Ticks);
                    reset.storageCommit = current.storageCommit;
                    MechanicsOwnership.Ensure(reset, catalog);
                    var resetSnapshot = SqliteStateStore.CaptureSchema4Legacy(reset, Application.version);
                    long oldGeneration;
                    using (var db = new SqliteNative(path, true)) oldGeneration = MetaLong(db, "reset_generation");
                    SqliteStateStore.WriteSchema4Legacy(path, resetSnapshot, true);
                    SqliteStateStore.DrainBackups();
                    var afterReset = SqliteStateStore.ReadSchema4(path, catalog);
                    using (var db = new SqliteNative(path, true))
                    {
                        Check(MetaLong(db, "reset_generation") == oldGeneration + 1, name + " reset advances generation");
                        Check(db.Scalar("SELECT COUNT(*) FROM operation_receipts") == "0" && db.Scalar("SELECT COUNT(*) FROM economy_receipts") == "0" &&
                            db.Scalar("SELECT COUNT(*) FROM economy_receipt_items") == "0" && db.Scalar("SELECT COUNT(*) FROM fluid_refill_results") == "0",
                            name + " reset clears operation, economy and refill receipts");
                        Check(db.Scalar("SELECT COUNT(*) FROM fluid_states") == "0" &&
                            db.Scalar("SELECT COUNT(*) FROM part_hardware WHERE owned_order IS NOT NULL") == "0" &&
                            db.Scalar("SELECT COUNT(*) FROM loose_part_units WHERE owned_order IS NOT NULL") == "0" &&
                            db.Scalar("SELECT COUNT(*) FROM installed_slots") == "0" &&
                            Canonical(afterReset.LoadedProfile).SequenceEqual(Canonical(reset)),
                            name + " reset clears owned assets and fluids while retaining fresh market stock");
                        Check(!HasConvertedColdRows(db) &&
                            db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0,
                            name + " reset removes converted legacy rows and passes full SQLite integrity");
                    }
                    Check(afterReset.LoadedProfile.parts.Count == 0 && afterReset.LoadedProfile.cars.Count == 0 && afterReset.Generation == oldGeneration + 1,
                        name + " reset strict read contains no legacy-owned parts or cars");
                    Check(File.Exists(path + ".bak") && FileHash(path + ".bak") != backupBeforeReset &&
                        SqliteStateStore.ReadSchema4(path + ".bak", catalog).Generation == oldGeneration + 1,
                        name + " reset refreshes a strict recovery backup at the new generation");
                }
                report.AppendLine("S07 schema4 legacy write RESULT PASS count=" + passed.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S07 schema4 legacy write RESULT PASS count=" + passed.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                report.AppendLine("S07 schema4 legacy write RESULT FAIL count=" + passed.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                SqliteStateStore.DrainBackups();
                File.WriteAllText(output, report.ToString(), Utf8);
            }
        }
    }
}
#endif
