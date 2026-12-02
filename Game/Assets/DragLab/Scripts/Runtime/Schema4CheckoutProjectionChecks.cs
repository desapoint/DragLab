#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema4CheckoutProjectionChecks
    {
        static readonly string[] Cases = { "1cars-0spares", "5cars-24spares", "20cars-96spares" };
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        sealed class Suite
        {
            readonly StringBuilder report;
            readonly string ddl;
            readonly MechanicalCatalog catalog;
            internal int Count { get; private set; }

            internal Suite(StringBuilder report, string ddl)
            {
                this.report = report;
                this.ddl = ddl;
                catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(definition => definition.spec));
            }

            void Check(bool result, string label)
            {
                if (!result) throw new InvalidOperationException(label);
                Count++;
                report.AppendLine("PASS " + label);
            }

            void Reject(Action action, string label)
            {
                try { action(); }
                catch (InvalidDataException) { Check(true, label); return; }
                throw new InvalidOperationException("Invalid projection accepted: " + label);
            }

            static string HashFile(string path)
            {
                using (var sha = SHA256.Create())
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return Convert.ToBase64String(sha.ComputeHash(file));
            }

            static List<StateRows.Row> LegacyRows(SqliteNative db)
                => db.QueryValues("SELECT collection,record_key,ordinal,payload FROM state_records ORDER BY collection,ordinal,record_key", 0)
                    .Select(data => new StateRows.Row { path = (string)data[0], key = (string)data[1],
                        order = checked((int)(long)data[2]), json = (string)data[3] }).ToList();

            PlayerProfile Decode(string json)
            {
                var profile = JsonUtility.FromJson<PlayerProfile>(json);
                if (profile == null) throw new InvalidDataException("Failed to decode profile shell.");
                return profile;
            }

            PlayerProfile MaterializeV3(SqliteStateLoadResult state)
            {
                var profile = Decode(state.LegacyJson);
                profile.storageCommit = state.Commit;
                state.TypedData.ApplyTo(profile);
                LegacyProfileDecoder.ValidateLoadedV12(profile, catalog);
                return profile;
            }

            static Dictionary<(string, string), string> Hashes(IEnumerable<TypedStateRecord> rows)
                => rows.ToDictionary(row => (row.TableName, row.RecordKey), row => row.HashHex());

            static bool EqualRows(IEnumerable<TypedStateRecord> before, IEnumerable<TypedStateRecord> after)
            {
                var expected = Hashes(before);
                var actual = Hashes(after);
                return actual.Count == expected.Count && expected.All(pair =>
                    actual.TryGetValue(pair.Key, out string value) && value == pair.Value);
            }

            static int RegistryCount(IReadOnlyList<StateRows.Row> rows)
            {
                var registry = rows.Single(row => row.path == "$" && row.key == "references");
                return StateRows.Items(StateRows.Fields(registry.json).Single(property => property.Key == "RefIds").Value).Length;
            }

            internal void Registry()
            {
                const string nullEntry = "{\"rid\":-2,\"type\":{\"class\":\"\",\"ns\":\"\",\"asm\":\"\"},\"data\":{}}";
                const string type = ",\"type\":{\"class\":\"PistonElement\",\"ns\":\"DragLab.Domain.Mechanics\",\"asm\":\"Assembly-CSharp\"}";
                const string leaf = "{\"rid\":20" + type + ",\"data\":{\"number\":1.2500, \"nested\":{\"rid\":-2}}}";
                const string shared = "{\"rid\":10" + type + ",\"data\":{\"next\":[{\"rid\":20}]}}";
                const string orphan = "{\"rid\":30" + type + ",\"data\":{\"number\":9}}";
                const string kept = "{\"text\":\"{\\\"rid\\\":30}\", \"actual\":[{\"rid\":10}]}";
                string registry = "{\"version\":2,\"RefIds\":[" + string.Join(",", new[] { leaf, nullEntry, shared, orphan }) + "]}";
                StateRows.Row Row(string path, string key, string json) => new StateRows.Row { path = path, key = key, json = json };
                var layout = new[]
                {
                    Row("$", "fixture", kept), Row("$", "references", registry),
                    Row("$", "parts", "{\"$draglabRows\":\"$/parts\"}"),
                    Row("$/parts", "row:0", "{\"member\":{\"rid\":30}}")
                };
                var cold = Schema4ColdProjection.Strip(layout);
                Schema4ColdProjection.VerifyCold(cold);
                var saved = cold.Single(row => row.key == "references");
                var output = StateRows.Items(StateRows.Fields(saved.json).Single(prop => prop.Key == "RefIds").Value);
                Check(output.SequenceEqual(new[] { leaf, nullEntry, shared }) && cold.Single(row => row.key == "fixture").json == kept,
                    "registry follows transitive array references and retains order, raw entry bytes and the null sentinel");
                Check(layout[1].json == registry, "registry trimming does not modify the source rows");
                Reject(() => Schema4ColdProjection.VerifyCold(new[] { Row("$", "fixture", kept), Row("$", "references", registry) }),
                    "cold validation rejects unreferenced managed values left behind");
                Reject(() => Schema4ColdProjection.Strip(new[] { Row("$", "fixture", "{\"rid\":777}"), Row("$", "references", registry) }),
                    "cold projection rejects reachable references without registry entries");
                Reject(() => Schema4ColdProjection.Strip(new[] { Row("$", "fixture", "{\"rid\":20,\"extra\":0}"), Row("$", "references", registry) }),
                    "malformed managed reference with extra fields is rejected");
                Reject(() => Schema4ColdProjection.Strip(new[] { Row("$", "fixture", "{\"rid\":+20}"), Row("$", "references", registry) }),
                    "noncanonical managed reference number is rejected even when the parsed ID would exist");
                Reject(() => Schema4ColdProjection.Strip(new[] { Row("$", "fixture", "{\"rid\" 20}"), Row("$", "references", registry) }),
                    "reserved reference with a missing colon is rejected");
                Reject(() => Schema4ColdProjection.Strip(new[] { Row("$", "fixture", "{\"rid\":20,}"), Row("$", "references", registry) }),
                    "reserved reference with a trailing comma is rejected");
                Reject(() => Schema4ColdProjection.VerifyCold(cold.Concat(new[] { Row("$/inventory/cart/lines", "row:0", "{}") })),
                    "cold validation rejects converted children even without their former root field");
            }

            void Project(string name, string path, bool malformedChecks, bool sparse)
            {
                var exact = SqliteStateStore.ReadState(path, materializeLoaded: MaterializeV3);
                var source = exact.LoadedProfile;
                var typed = Schema4CheckoutProfile.Capture(source);
                int preservedParts = source.parts.Count;
                int preservedDealer = source.inventory.dealer.Count;
                int preservedStock = source.inventory.market.parts.Count;
                int preservedOwnedLoose = source.looseEngineElements.Count;
                int preservedCart = source.inventory.cart?.lines.Count ?? 0;
                using (var db = new SqliteNative(path))
                {
                    var legacy = LegacyRows(db);
                    Check(legacy.Any(row => row.path == "$" && row.key == "parts"),
                        name + " source starts with the legacy owned-part root");
                    var cold = Schema4ColdProjection.Strip(legacy);
                    Schema4ColdProjection.VerifyCold(cold);
                    Check(legacy.Any(row => row.path == "$" && row.key == "parts") &&
                        !cold.Any(row => row.path == "$" && row.key == "parts"),
                        name + " source rows stay intact while detached cold projection removes the owned-part root");
                    Check(cold.Count < legacy.Count && RegistryCount(cold) < RegistryCount(legacy),
                        name + " removed converted split rows and pruned converted-only Unity references");
                    if (Cases.Contains(name))
                        Check(RegistryCount(cold) == 6643, name + " retains exactly the reachable 6,642 cold IDs and one null sentinel");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec(ddl);
                    if (malformedChecks)
                    {
                        Reject(() => Schema4CheckoutTables.Insert(db, new[] { typed[0], typed[0] }),
                            "duplicate typed write set is rejected before row insertion");
                        Check(db.Scalar("SELECT count(*) FROM part_hardware") == "0", "rejected write did not insert a physical root");
                    }
                    Schema4CheckoutTables.Insert(db, typed);
                    Check(EqualRows(typed, Schema4CheckoutTables.Read(db)), name + " SQLite preserves all canonical typed hashes");
                    if (sparse)
                    {
                        db.Exec("UPDATE part_hardware SET owned_order=owned_order+100000 WHERE owned_order IS NOT NULL");
                        db.Exec("UPDATE loose_part_units SET owned_order=owned_order+100000 WHERE owned_order IS NOT NULL");
                        db.Exec("UPDATE parts_dealer_listings SET listing_order=listing_order+100000");
                    }
                    db.Exec("DELETE FROM state_records");
                    using (var statement = db.Prepare("INSERT INTO state_records(collection,record_key,ordinal,payload) VALUES(?,?,?,?)"))
                        foreach (var row in cold) statement.Execute(row.path, row.key, row.order, row.json);
                    db.Exec("COMMIT");
                    Check(db.Scalar("PRAGMA quick_check") == "ok" && db.QueryValues("PRAGMA foreign_key_check", 0).Count == 0,
                        name + " SQLite ownership and layout checks passed");
                }
                using (var reopened = new SqliteNative(path, true))
                {
                    reopened.Exec("BEGIN");
                    var cold = LegacyRows(reopened);
                    Schema4ColdProjection.VerifyCold(cold);
                    string coldJson = StateRows.Restore(cold);
                    var rows = Schema4CheckoutTables.Read(reopened);
                    var reloaded = Decode(coldJson);
                    Check((reloaded.parts == null || reloaded.parts.Count == 0) &&
                        (reloaded.inventory.market.parts == null || reloaded.inventory.market.parts.Count == 0),
                        name + " typed restore starts without legacy physical or new-stock records");
                    var coldEngineOffers = reloaded.inventory.market.engines;
                    var coldListings = reloaded.vehicleStock.listings;
                    var headers = reloaded.cars.Select(car => car.installed).ToArray();
                    Schema4CheckoutProfile.Restore(reloaded, rows.Reverse().ToArray());
                    exact.TypedData.ApplyTo(reloaded);
                    reloaded.storageCommit = exact.Commit;
                    LegacyProfileDecoder.ValidateLoadedV12(reloaded, catalog);
                    Check(reloaded.parts.Count == preservedParts && reloaded.inventory.dealer.Count == preservedDealer &&
                        reloaded.inventory.market.parts.Count == preservedStock && reloaded.looseEngineElements.Count == preservedOwnedLoose &&
                        (reloaded.inventory.cart?.lines.Count ?? 0) == preservedCart,
                        name + " strict hydration retained physical inventory, stock, and hold counts");
                    Check(ReferenceEquals(coldEngineOffers, reloaded.inventory.market.engines) &&
                        ReferenceEquals(coldListings, reloaded.vehicleStock.listings) &&
                        headers.SequenceEqual(reloaded.cars.Select(car => car.installed)),
                        name + " retained existing installed headers and cold engine and vehicle offer authority");
                    Check(EqualRows(typed, Schema4CheckoutProfile.Capture(reloaded)),
                        name + " restored typed values, exact wear, tunes, links, stock, and logical order after reopen");
                    Check(EqualRows(exact.TypedData.StateRecords(), SqliteTypedProfileData.Capture(reloaded).StateRecords()),
                        name + " preserved existing typed economy and fluid values through placement-first hydration");
                    if (malformedChecks)
                    {
                        Malformed(coldJson, rows);
                        var historical = Decode(coldJson);
                        var oldHold = rows.Single(row => row.TableName == TypedCartHoldRecords.HeaderTable);
                        const string noLongerOwned = "historical-hold-car";
                        var changedHold = new TypedStateRecord(oldHold.TableName, oldHold.RecordKey,
                            oldHold.Fields().Select(field => field.Name == "car_id" ? TypedStateField.Text(field.Name, noLongerOwned) : field));
                        Schema4CheckoutProfile.Restore(historical, rows.Select(row => row == oldHold ? changedHold : row).ToArray());
                        exact.TypedData.ApplyTo(historical);
                        LegacyProfileDecoder.ValidateLoadedV12(historical, catalog);
                        Check(historical.inventory.cart.carId == noLongerOwned,
                            "an existing hold for a non-selected historical car preserves the current save validation semantics");
                    }
                    reopened.Exec("COMMIT");
                }
            }

            void Malformed(string json, TypedStateRecord[] rows)
            {
                var shell = Decode(json);
                var oldParts = shell.parts;
                var oldTune = shell.cars[0].tune;
                Reject(() => Schema4CheckoutProfile.Restore(shell,
                    rows.Where(row => row.TableName != TypedMarketRecords.EpochTable).ToArray()),
                    "missing typed commerce root is rejected");
                Reject(() => Schema4CheckoutProfile.Restore(shell, rows.Concat(new[] { rows[0] }).ToArray()),
                    "duplicate row identity is rejected");
                var missingCondition = rows.First(row => row.TableName == TypedPartRecord.ConditionTable);
                Reject(() => Schema4CheckoutProfile.Restore(shell, rows.Where(row => !ReferenceEquals(row, missingCondition)).ToArray()),
                    "missing required part condition is rejected");
                var missingTune = rows.First(row => row.TableName == TypedActiveTuneRecord.Table);
                Reject(() => Schema4CheckoutProfile.Restore(shell, rows.Where(row => !ReferenceEquals(row, missingTune)).ToArray()),
                    "missing active tune is rejected");
                Check(ReferenceEquals(oldParts, shell.parts) && ReferenceEquals(oldTune, shell.cars[0].tune),
                    "rejected restore cannot publish a partial owner projection");
            }

            internal void RealFixture(string root, string name, string output, bool malformedChecks)
            {
                string original = Path.Combine(root, name, "fixture", "save-slot-1.sqlite3");
                if (!File.Exists(original)) throw new FileNotFoundException("Expected named S06 save fixture.", original);
                string file = Path.Combine(output, name + "-isolated-projection.sqlite3");
                string originalHash = HashFile(original);
                using (var input = new SqliteNative(original, true)) input.Backup(file);
                Project(name, file, malformedChecks, sparse: false);
                Check(HashFile(original) == originalHash, name + " original accepted save bytes are preserved");
            }

            internal void DetachedFixture(string root, string output)
            {
                string original = Path.Combine(root, Cases[0], "fixture", "save-slot-1.sqlite3");
                string editable = Path.Combine(output, "detached-authoring.sqlite3");
                using (var input = new SqliteNative(original, true)) input.Backup(editable);
                var state = SqliteStateStore.ReadState(editable, materializeLoaded: MaterializeV3);
                var profile = state.LoadedProfile;
                var tires = profile.parts.First(part => part.condition.elements?.Any(member => member is TireCondition) == true);
                var specimen = (TireCondition)tires.condition.elements.First(member => member is TireCondition);
                LooseEngineElement Unit(string id)
                {
                    var member = (TireCondition)specimen.Copy();
                    member.id = id;
                    member.health = 0.72f;
                    return new LooseEngineElement { definitionId = tires.definitionId, tireUnit = true, unitPrice = 99, element = member };
                }
                profile.looseEngineElements.Add(Unit("schema4-owned-loose-tire"));
                profile.inventory.dealer.Add(new DealerStock { isUnit = true, paidPrice = 5, unit = Unit("schema4-dealer-loose-tire") });
                string detached = AssemblyOperations.Detach(profile, profile.SelectedCar.instanceId);
                var engine = profile.engines.Single(candidate => candidate.instanceId == detached);
                if (!string.IsNullOrEmpty(engine.parentVehicleId) || engine.slots.Count == 0 || engine.fluids == null)
                    throw new InvalidDataException("Detachment fixture failed to form true detached hardware.");
                profile.inventory.cart = null;
                profile.storageCommit = 0;
                string file = Path.Combine(output, "detached-isolated-projection.sqlite3");
                SqliteStateStore.Write(file, SqliteStateStore.Capture(profile));
                Project("detached engine, loose/dealer tires and sparse orders", file, malformedChecks: false, sparse: true);
            }
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Use an isolated batch Editor outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            string name = ReadArgument(args, "--draglab-s07-projection-run");
            if (!name.StartsWith("diagnostic-", StringComparison.Ordinal) || name.Length <= "diagnostic-".Length ||
                name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Invalid isolated projection run name.");
            string sourceRoot = Path.GetFullPath(ReadArgument(args, "--draglab-s07-v3-fixtures"));
            string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07PROJECTION", name));
            Directory.CreateDirectory(folder);
            string result = Path.Combine(folder, "checkout-projection-checks.txt");
            if (File.Exists(result) || File.Exists(Path.Combine(folder, Cases[0] + "-isolated-projection.sqlite3")))
                throw new IOException("Use a new isolated projection run directory.");
            var report = new StringBuilder();
            Suite suite = null;
            try
            {
                report.AppendLine("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version);
                string ddl = File.ReadAllText(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql"), Utf8);
                suite = new Suite(report, ddl);
                SqliteStateStore.DrainBackups();
                suite.Registry();
                foreach (string filename in Cases)
                    suite.RealFixture(sourceRoot, filename, folder, filename == Cases[0]);
                suite.DetachedFixture(sourceRoot, folder);
                SqliteStateStore.DrainBackups();
                string status = "S07 schema4 projection RESULT PASS count=" + suite.Count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(status);
                Debug.Log(status);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 schema4 projection RESULT FAIL");
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.Invalidate();
                File.WriteAllText(result, report.ToString(), Utf8);
            }
        }

        static string ReadArgument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 == args.Length) throw new ArgumentException("Missing argument " + name);
            return args[index + 1];
        }
    }
}
#endif
