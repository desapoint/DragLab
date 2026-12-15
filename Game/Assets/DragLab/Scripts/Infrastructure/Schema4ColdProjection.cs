using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    // This projection is used only at the versioned migration and legacy-save boundary.
    internal static class Schema4ColdProjection
    {
        const int MaxDepth = 80;
        static readonly string[] CarFields = { "engineAssemblyId", "tune", "installed/slots" };
        static readonly string[] PaintFields = { "paintHex" };
        static readonly string[] RebuildFields = { "engineRebuild" };
        static readonly string[] EngineFields = { "parentVehicleId", "storageId", "tune", "slots" };
        static readonly string[] MarketFields = { "version", "seed", "generation", "guaranteeAtRefresh", "parts" };
        static readonly string[] ConvertedCollections = { "$/parts", "$/looseEngineElements", "$/inventory/dealer",
            "$/inventory/cart", "$/inventory/market/parts", "$/vehicleStock/completedRuns" };

        internal static List<StateRows.Row> Strip(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var cold = new List<StateRows.Row>();
            foreach (var row in source)
            {
                if (ConvertedRow(row)) continue;
                string payload = StripPayload(row);
                cold.Add(new StateRows.Row { path = row.path, key = row.key, order = row.order, json = payload,
                    digest = payload == row.json ? row.digest : null });
            }
            var registry = Registry(cold);
            var liveIds = ValidateReferences(cold, registry);
            if (registry != null && registry.Entries.Count != liveIds.Count)
            {
                var entries = registry.Entries.Where(entry => liveIds.Contains(entry.Id)).Select(entry => entry.Raw);
                registry.Row.json = WriteObject(registry.Root.Select(field =>
                    field.Key == "RefIds" ? new KeyValuePair<string, string>(field.Key, "[" + string.Join(",", entries) + "]") : field));
                registry.Row.digest = null;
            }
            return cold;
        }

        internal static void VerifyCold(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var cold = source.ToList();
            foreach (var row in cold)
                if (ConvertedRow(row) || StripPayload(row) != row.json)
                    throw Invalid("Schema 4 cold state still contains converted legacy values.");
            var registry = Registry(cold);
            var liveIds = ValidateReferences(cold, registry);
            if (registry != null && registry.Entries.Count != liveIds.Count)
                throw Invalid("Schema 4 registry contains an unreferenced positive entry.");
        }

        internal static List<StateRows.Row> StripSavedSetups(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var rows = source.ToList();
            VerifySavedSetupsLocation(rows, out var pointer);
            var cold = rows.Where(row => !ReferenceEquals(row, pointer) && !Under(row.path, "$/savedSetups")).ToList();
            var registry = Registry(cold);
            var liveIds = ValidateReferences(cold, registry);
            if (registry != null && registry.Entries.Count != liveIds.Count)
            {
                var entries = registry.Entries.Where(entry => liveIds.Contains(entry.Id)).Select(entry => entry.Raw);
                string json = WriteObject(registry.Root.Select(field =>
                    field.Key == "RefIds" ? new KeyValuePair<string, string>(field.Key, "[" + string.Join(",", entries) + "]") : field));
                var replacement = new StateRows.Row { path = registry.Row.path, key = registry.Row.key, order = registry.Row.order, json = json };
                int registryIndex = cold.IndexOf(registry.Row);
                cold[registryIndex] = replacement;
            }
            return cold;
        }

        // Schema 8 keeps car/engine identity in authenticated core rows. This
        // boundary removes their old cold owners and moves only the optional
        // preset/pass JSON slices into a synthetic, authenticated extension.
        internal sealed class CarDetailShape
        {
            internal readonly List<Tune> Presets;
            internal readonly bool[] HasPreset;
            internal readonly bool HasLastPass;

            internal CarDetailShape(OwnedCar car)
            {
                Presets = car.presets;
                HasPreset = Presets?.Select(preset => preset != null).ToArray() ?? Array.Empty<bool>();
                HasLastPass = car.lastPass != null;
            }

            internal void RestoreNulls(OwnedCar car)
            {
                // Unity can fill a null inline entry in the managed list while serializing it.
                if (!HasLastPass) car.lastPass = null;
                car.presets = Presets;
                for (int i = 0; i < HasPreset.Length; i++)
                    if (!HasPreset[i]) Presets[i] = null;
            }
        }

        internal static List<StateRows.Row> StripSchema8PurchaseState(IEnumerable<StateRows.Row> source,
            IReadOnlyDictionary<string, CarDetailShape> liveById = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var rows = source.ToList();
            var details = new List<StateRows.Row>();
            var capturedCarIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                ValidateRow(row);
                if ((row.path == "$" && row.key == "ownedCarDetails") || Under(row.path, "$/ownedCarDetails"))
                    throw Invalid("Schema 7 source already contains the schema 8 owned-car detail extension.");
                if (row.path != "$/cars") continue;
                if (!row.key.StartsWith("id:", StringComparison.Ordinal) || row.key.Length == 3)
                    throw Invalid("Schema 8 car details require keyed cold car rows.");
                var fields = Object(row.json);
                string presets = Get(fields, "presets"), lastPass = Get(fields, "lastPass");
                bool hasPresets = presets != null && presets != "[]" && presets != "null";
                bool hasPass = lastPass != null && lastPass != "null";
                if (liveById != null)
                {
                    string carId = row.key.Substring(3);
                    if (!capturedCarIds.Add(carId))
                        throw Invalid("Schema 8 capture contains duplicate cold car rows.");
                    if (!liveById.TryGetValue(carId, out var detail))
                        throw Invalid("Schema 8 capture cold car has no matching live owner.");

                    if (detail.HasPreset.Length == 0)
                    {
                        hasPresets = false;
                    }
                    else
                    {
                        if (presets == null || presets.Length < 2 || presets[0] != '[' || presets[presets.Length - 1] != ']')
                            throw Invalid("Schema 8 capture is missing the live car preset array.");
                        string[] presetItems = StateRows.Items(presets);
                        if (presetItems.Length != detail.HasPreset.Length)
                            throw Invalid("Schema 8 capture preset count differs from the live car.");
                        for (int i = 0; i < presetItems.Length; i++)
                        {
                            if (!detail.HasPreset[i]) presetItems[i] = "null";
                            else
                            {
                                if (presetItems[i] == "null")
                                    throw Invalid("Schema 8 capture lost a nonnull live car preset.");
                                Object(presetItems[i]);
                            }
                        }
                        presets = "[" + string.Join(",", presetItems) + "]";
                        hasPresets = true;
                    }

                    if (!detail.HasLastPass) hasPass = false;
                    else if (lastPass == null || lastPass == "null")
                        throw Invalid("Schema 8 capture lost a nonnull live car last pass.");
                    else hasPass = true;
                }
                if (hasPresets || hasPass)
                {
                    var payload = new List<KeyValuePair<string, string>>();
                    if (hasPresets) payload.Add(new KeyValuePair<string, string>("presets", presets));
                    if (hasPass) payload.Add(new KeyValuePair<string, string>("lastPass", lastPass));
                    details.Add(new StateRows.Row { path = "$/ownedCarDetails", key = row.key,
                        order = row.order, json = WriteObject(payload) });
                }
            }
            if (liveById != null && capturedCarIds.Count != liveById.Count)
                throw Invalid("Schema 8 capture omitted one or more live car cold rows.");

            var cold = new List<StateRows.Row>();
            foreach (var row in rows)
            {
                if (IsSchema8PurchaseRow(row)) continue;
                string next = row.json;
                if (row.path == "$" && row.key == "inventory")
                    next = Rewrite(next, _ => false, market => Rewrite(market, field => field == "engines"), "market");
                cold.Add(next == row.json ? row : Copy(row, next));
            }
            if (details.Count != 0)
            {
                cold.Add(new StateRows.Row { path = "$", key = "ownedCarDetails", order = cold.Where(row => row.path == "$").Select(row => row.order).DefaultIfEmpty(-1).Max() + 1,
                    json = "{\"$draglabRows\":\"$/ownedCarDetails\"}" });
                cold.AddRange(details);
            }
            PruneReferenceRegistry(cold);
            return cold;
        }

        internal static List<StateRows.Row> ConsumeSchema8OwnedCarDetails(IEnumerable<StateRows.Row> source,
            IReadOnlyCollection<string> typedCarIds, out IReadOnlyDictionary<string, string> detailsByCarId)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (typedCarIds == null) throw new ArgumentNullException(nameof(typedCarIds));
            var rows = source.ToList();
            VerifyNoSchema8PurchaseState(rows);
            var ownerSet = new HashSet<string>(typedCarIds, StringComparer.Ordinal);
            var extracted = new Dictionary<string, string>(StringComparer.Ordinal);
            StateRows.Row pointer = null;
            foreach (var row in rows)
            {
                ValidateRow(row);
                if (row.path == "$" && row.key == "ownedCarDetails")
                {
                    if (pointer != null) throw Invalid("Duplicate schema 8 owned-car detail root.");
                    var fields = Object(row.json);
                    if (fields.Count != 1 || fields[0].Key != "$draglabRows" ||
                        fields[0].Value != StateRows.Quote("$/ownedCarDetails"))
                        throw Invalid("Owned-car details require the canonical collection pointer.");
                    pointer = row;
                }
                if (row.path.StartsWith("$/ownedCarDetails/", StringComparison.Ordinal))
                    throw Invalid("Owned-car details cannot contain split child collections.");
                if (row.path != "$/ownedCarDetails") continue;
                if (!row.key.StartsWith("id:", StringComparison.Ordinal) || row.key.Length == 3)
                    throw Invalid("Owned-car detail row has an invalid owner key.");
                string id = row.key.Substring(3);
                if (!ownerSet.Contains(id)) throw Invalid("Owned-car detail references an unknown authenticated car.");
                if (extracted.ContainsKey(id)) throw Invalid("Duplicate owned-car detail owner.");
                var fieldsPayload = Object(row.json);
                if (fieldsPayload.Count == 0 || fieldsPayload.Any(field => field.Key != "presets" && field.Key != "lastPass"))
                    throw Invalid("Owned-car detail payload contains an unsupported field.");
                string presets = Get(fieldsPayload, "presets");
                if (presets != null && presets != "null")
                {
                    if (presets.Length < 2 || presets[0] != '[' || presets[presets.Length - 1] != ']')
                        throw Invalid("Owned-car presets must be an inline array.");
                    foreach (string item in StateRows.Items(presets))
                        if (item != "null") Object(item);
                }
                string lastPass = Get(fieldsPayload, "lastPass");
                if (lastPass != null && lastPass != "null") Object(lastPass);
                Scan(row.json, _ => throw Invalid("Unexpected managed reference in owned-car details."),
                    _ => throw Invalid("Unexpected split collection in owned-car details."));
                extracted.Add(id, row.json);
            }
            bool hasRows = rows.Any(row => Under(row.path, "$/ownedCarDetails"));
            if (hasRows && pointer == null) throw Invalid("Owned-car detail rows are missing their canonical root.");
            if (pointer != null && extracted.Count == 0) throw Invalid("Owned-car detail root has no owner rows.");
            foreach (var row in rows)
            {
                if (row.path == "$" && row.key == "ownedCarDetails") continue;
                if (ContainsCollectionPointer(row.json, "$/ownedCarDetails"))
                    throw Invalid("Owned-car details have an alternate or aliased collection pointer.");
            }
            detailsByCarId = extracted;
            return rows.Where(row => !ReferenceEquals(row, pointer) && !Under(row.path, "$/ownedCarDetails")).ToList();
        }

        internal static void ApplySchema8OwnedCarDetails(PlayerProfile profile, IReadOnlyDictionary<string, string> detailsByCarId)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (detailsByCarId == null) throw new ArgumentNullException(nameof(detailsByCarId));
            var cars = (profile.cars ?? new List<OwnedCar>()).ToDictionary(car => car?.instanceId,
                StringComparer.Ordinal);
            foreach (var pair in detailsByCarId)
            {
                if (!cars.TryGetValue(pair.Key, out var car) || car == null) throw Invalid("Owned-car details reference an unknown materialized car.");
                var fields = Object(pair.Value);
                if (Get(fields, "presets") is string presets && presets != "null")
                {
                    car.presets = UnityEngine.JsonUtility.FromJson<OptionalCarDetails>("{\"presets\":" + presets + "}").presets;
                    string[] items = StateRows.Items(presets);
                    if (car.presets == null || car.presets.Count != items.Length) throw Invalid("Owned-car presets could not be materialized.");
                    for (int i = 0; i < items.Length; i++)
                        if (items[i] == "null") car.presets[i] = null;
                }
                if (Get(fields, "lastPass") is string pass)
                    car.lastPass = pass == "null" ? null :
                        UnityEngine.JsonUtility.FromJson<OptionalCarDetails>("{\"lastPass\":" + pass + "}").lastPass;
            }
        }

        [Serializable]
        sealed class OptionalCarDetails { public List<Tune> presets; public PassRecord lastPass; }

        internal static void VerifyNoSchema8PurchaseState(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            foreach (var row in source)
            {
                ValidateRow(row);
                if (IsSchema8PurchaseRow(row))
                    throw Invalid("Schema 8 cold state still contains converted purchase authority.");
                if (row.path == "$" && row.key == "inventory" && Object(row.json).Any(field => field.Key == "market" &&
                    Object(field.Value).Any(marketField => marketField.Key == "engines")))
                    throw Invalid("Schema 8 prepared engines remain in the cold inventory market.");
            }
        }

        static bool IsSchema8PurchaseRow(StateRows.Row row)
            => (row.path == "$" && (row.key == "cars" || row.key == "engines" || row.key == "vehicleStock" ||
                row.key == "selectedVehicleId" || row.key == "selectedOwnedVehicleId" || row.key == "firstPurchasePending")) ||
                Under(row.path, "$/cars") || Under(row.path, "$/engines") || Under(row.path, "$/vehicleStock") ||
                Under(row.path, "$/inventory/market/engines");

        static void PruneReferenceRegistry(List<StateRows.Row> rows)
        {
            var registry = Registry(rows);
            if (registry == null) return;
            var liveIds = ValidateReferences(rows, registry);
            if (registry.Entries.Count == liveIds.Count) return;
            var entries = registry.Entries.Where(entry => liveIds.Contains(entry.Id)).Select(entry => entry.Raw);
            string json = WriteObject(registry.Root.Select(field => field.Key == "RefIds"
                ? new KeyValuePair<string, string>(field.Key, "[" + string.Join(",", entries) + "]") : field));
            rows[rows.IndexOf(registry.Row)] = Copy(registry.Row, json);
        }

        static StateRows.Row Copy(StateRows.Row row, string json) => new StateRows.Row
        { path = row.path, key = row.key, order = row.order, json = json, digest = null };

        static void ValidateRow(StateRows.Row row)
        { if (row == null || row.path == null || row.key == null || row.json == null) throw Invalid("Missing cold row."); }

        static bool ContainsCollectionPointer(string json, string target, int depth = 0)
        {
            if (depth > MaxDepth) throw Invalid("Cold projection nesting exceeds the supported bound.");
            if (string.IsNullOrEmpty(json)) throw Invalid("Missing cold projection token.");
            if (json[0] == '[') return StateRows.Items(json).Any(item => ContainsCollectionPointer(item, target, depth + 1));
            if (json[0] != '{') return false;
            var fields = Object(json);
            if (fields.Count == 1 && fields[0].Key == "$draglabRows")
                return StateRows.Unquote(fields[0].Value) == target;
            return fields.Any(field => ContainsCollectionPointer(field.Value, target, depth + 1));
        }

        internal static void VerifyNoSavedSetups(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var rows = source.ToList();
            if (rows.Any(row => (row.path == "$" && row.key == "savedSetups") || Under(row.path, "$/savedSetups")))
                throw Invalid("Typed saved setup state also exists in the cold profile.");
        }

        static void VerifySavedSetupsLocation(IReadOnlyList<StateRows.Row> rows, out StateRows.Row pointer)
        {
            pointer = null;
            foreach (var row in rows)
            {
                if (row == null || row.path == null || row.key == null || row.json == null) throw Invalid("Missing cold row.");
                if (row.path == "$" && row.key == "savedSetups")
                {
                    if (pointer != null) throw Invalid("Duplicate saved setup collection root.");
                    var fields = Object(row.json);
                    if (fields.Count != 1 || fields[0].Key != "$draglabRows" || StateRows.Unquote(fields[0].Value) != "$/savedSetups")
                        throw Invalid("Saved setup authority requires the canonical cold collection.");
                    pointer = row;
                }
            }
            if (rows.Any(row => Under(row.path, "$/savedSetups")) && pointer == null)
                throw Invalid("Saved setup rows are missing their canonical collection root.");
        }

        internal static List<StateRows.Row> StripRebuilds(IEnumerable<StateRows.Row> source)
        {
            var rows = new List<StateRows.Row>();
            foreach (var row in source)
            {
                RejectSplitRebuild(row);
                string payload = row.path == "$/cars" ? Rewrite(row.json, field => field == "engineRebuild") : row.json;
                rows.Add(payload == row.json ? row : new StateRows.Row
                {
                    path = row.path, key = row.key, order = row.order, json = payload
                });
            }
            return rows;
        }

        internal static void VerifyNoRebuilds(IEnumerable<StateRows.Row> source)
        {
            foreach (var row in source)
            {
                RejectSplitRebuild(row);
                if (row.path == "$/cars" && Object(row.json).Any(field => field.Key == "engineRebuild"))
                    throw Invalid("Typed rebuild state also exists in the cold car row.");
            }
        }

        internal static List<StateRows.Row> StripCarPaint(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var rows = new List<StateRows.Row>();
            foreach (var row in source)
            {
                VerifyCarPaintLocation(row);
                string payload = row.path == "$/cars" ? Rewrite(row.json, field => field == "paintHex") : row.json;
                rows.Add(payload == row.json ? row : new StateRows.Row
                {
                    path = row.path, key = row.key, order = row.order, json = payload
                });
            }
            return rows;
        }

        internal static void VerifyNoCarPaint(IEnumerable<StateRows.Row> source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            foreach (var row in source)
            {
                VerifyCarPaintLocation(row);
                if (row.path == "$/cars" && Object(row.json).Any(field => field.Key == "paintHex"))
                    throw Invalid("Typed car paint also exists in the cold car row.");
            }
        }

        static void VerifyCarPaintLocation(StateRows.Row row)
        {
            // Selected saves write a single canonical cars collection. An inline
            // array or an aliased reference could bypass the per-car paint check.
            if (row.path == "$" && row.key == "cars")
            {
                if (!row.json.StartsWith("{", StringComparison.Ordinal))
                    throw Invalid("Car paint authority requires the canonical cold cars collection.");
                var fields = Object(row.json);
                if (fields.Count != 1 || fields[0].Key != "$draglabRows" || StateRows.Unquote(fields[0].Value) != "$/cars")
                    throw Invalid("Car paint authority requires the canonical cold cars collection.");
            }
            if (ForbiddenOwnerPath(row.path, "$/cars/", PaintFields))
                throw Invalid("Unexpected split paint state in the cold profile.");
        }

        static void RejectSplitRebuild(StateRows.Row row)
        {
            if (ForbiddenOwnerPath(row.path, "$/cars/", RebuildFields))
                throw Invalid("Unexpected split rebuild state in the cold profile.");
        }

        static bool ConvertedRow(StateRows.Row row)
        {
            if (row == null || row.path == null || row.key == null || row.json == null)
                throw Invalid("Missing cold row.");
            if (row.path == "$") return row.key == "parts" || row.key == "looseEngineElements";
            return ConvertedCollections.Any(prefix => Under(row.path, prefix)) ||
                ForbiddenOwnerPath(row.path, "$/cars/", CarFields) ||
                ForbiddenOwnerPath(row.path, "$/engines/", EngineFields);
        }

        static bool ForbiddenOwnerPath(string path, string prefix, string[] fields)
        {
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            int afterOwner = path.IndexOf('/', prefix.Length);
            if (afterOwner < 0) return false;
            string suffix = path.Substring(afterOwner + 1);
            return fields.Any(field => Under(suffix, field));
        }

        static bool Under(string path, string parent) => path == parent || path.StartsWith(parent + "/", StringComparison.Ordinal);

        static string StripPayload(StateRows.Row row)
        {
            if (row.path == "$/cars")
                return Rewrite(row.json, key => key == "engineAssemblyId" || key == "tune", installed =>
                    Rewrite(installed, key => key == "slots"), "installed");
            if (row.path == "$/engines")
                return Rewrite(row.json, EngineFields.Contains);
            if (row.path == "$" && row.key == "inventory")
                return Rewrite(row.json, key => key == "dealer" || key == "cart", market =>
                    Rewrite(market, MarketFields.Contains), "market");
            if (row.path == "$" && row.key == "vehicleStock")
                return Rewrite(row.json, key => key == "completedRuns");
            return row.json;
        }

        static string Rewrite(string source, Func<string, bool> remove, Func<string, string> update = null, string updatedField = null)
        {
            var original = Object(source);
            var kept = new List<KeyValuePair<string, string>>(original.Count);
            bool changed = false;
            foreach (var field in original)
            {
                if (remove(field.Key)) { changed = true; continue; }
                string value = update != null && field.Key == updatedField ? update(field.Value) : field.Value;
                changed |= value != field.Value;
                kept.Add(new KeyValuePair<string, string>(field.Key, value));
            }
            return changed ? WriteObject(kept) : source;
        }

        static string WriteObject(IEnumerable<KeyValuePair<string, string>> fields)
            => "{" + string.Join(",", fields.Select(field => StateRows.Quote(field.Key) + ":" + field.Value)) + "}";

        sealed class ReferenceRegistry
        {
            internal StateRows.Row Row;
            internal List<KeyValuePair<string, string>> Root;
            internal readonly List<(long Id, string Raw)> Entries = new List<(long, string)>();
            internal readonly Dictionary<long, string> Data = new Dictionary<long, string>();
        }

        static ReferenceRegistry Registry(IReadOnlyList<StateRows.Row> rows)
        {
            ReferenceRegistry registry = null;
            foreach (var row in rows)
            {
                if (row.path != "$" || row.key != "references") continue;
                if (registry != null) throw Invalid("Duplicate managed-reference registry.");
                registry = new ReferenceRegistry { Row = row, Root = Object(row.json) };
            }
            if (registry == null) return null;
            var array = Get(registry.Root, "RefIds");
            if (Get(registry.Root, "version") != "2" || array == null || !array.StartsWith("[", StringComparison.Ordinal))
                throw Invalid("Invalid schema 3 managed-reference registry.");
            foreach (string raw in StateRows.Items(array))
            {
                var entry = Object(raw);
                long id = ReadId(Get(entry, "rid"));
                string data = Get(entry, "data");
                string type = Get(entry, "type");
                if (data == null || !data.StartsWith("{", StringComparison.Ordinal) ||
                    type == null || !type.StartsWith("{", StringComparison.Ordinal))
                    throw Invalid("Incomplete managed-reference registry entry.");
                if (registry.Data.ContainsKey(id)) throw Invalid("Duplicate managed-reference ID.");
                registry.Entries.Add((id, raw));
                registry.Data.Add(id, data);
            }
            return registry;
        }

        static HashSet<long> ValidateReferences(IReadOnlyList<StateRows.Row> cold, ReferenceRegistry registry)
        {
            var paths = cold.Where(row => row.path != "$").ToLookup(row => row.path, StringComparer.Ordinal);
            var livePaths = new HashSet<string>(StringComparer.Ordinal);
            var pendingPaths = new Queue<string>();
            var pendingIds = new Queue<long>();
            void QueuePath(string path)
            {
                if (!path.StartsWith("$/", StringComparison.Ordinal)) throw Invalid("Invalid cold split collection reference.");
                pendingPaths.Enqueue(path);
            }
            foreach (var row in cold)
                if (row.path == "$" && row.key != "references")
                    Scan(row.json, pendingIds.Enqueue, QueuePath);
            while (pendingPaths.Count != 0)
            {
                string path = pendingPaths.Dequeue();
                if (!livePaths.Add(path)) continue;
                foreach (var row in paths[path]) Scan(row.json, pendingIds.Enqueue, QueuePath);
            }
            if (paths.Any(group => !livePaths.Contains(group.Key))) throw Invalid("Unreachable cold split collection.");

            var liveIds = new HashSet<long>();
            // Keep the exact serialized null sentinel even if the cold model has no null references.
            if (registry != null && registry.Data.ContainsKey(-2)) liveIds.Add(-2);
            while (pendingIds.Count != 0)
            {
                long id = pendingIds.Dequeue();
                if (liveIds.Contains(id)) continue;
                if (registry == null || !registry.Data.TryGetValue(id, out string data))
                    throw Invalid("Cold graph has a dangling managed reference.");
                liveIds.Add(id);
                Scan(data, pendingIds.Enqueue, _ => throw Invalid("Split collection inside managed-reference data."));
            }
            return liveIds;
        }

        static List<KeyValuePair<string, string>> Object(string json)
        {
            if (string.IsNullOrEmpty(json) || json[0] != '{' || json[json.Length - 1] != '}')
                throw Invalid("Cold projection expected a JSON object.");
            var fields = StateRows.Fields(json);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in fields)
                if (!names.Add(field.Key)) throw Invalid("Duplicate cold projection field.");
            return fields;
        }

        static string Get(IEnumerable<KeyValuePair<string, string>> fields, string name)
            => fields.FirstOrDefault(field => field.Key == name).Value;

        static long ReadId(string value)
        {
            if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id) ||
                (id <= 0 && id != -2) || id.ToString(CultureInfo.InvariantCulture) != value)
                throw Invalid("Unsupported managed-reference ID.");
            return id;
        }

        static void Scan(string json, Action<long> id, Action<string> path, int depth = 0)
        {
            if (depth > MaxDepth) throw Invalid("Cold projection nesting exceeds the supported bound.");
            if (string.IsNullOrEmpty(json)) throw Invalid("Missing cold projection token.");
            if (json[0] == '[')
            {
                foreach (string item in StateRows.Items(json)) Scan(item, id, path, depth + 1);
                return;
            }
            if (json[0] != '{') return;
            var fields = Object(json);
            string reference = Get(fields, "rid");
            string split = Get(fields, "$draglabRows");
            if (reference != null || split != null)
            {
                if (fields.Count != 1) throw Invalid("Cold reference token contains extra fields.");
                VerifyReferenceToken(json, reference != null ? "\"rid\"" : "\"$draglabRows\"", reference ?? split);
                if (reference != null) { id(ReadId(reference)); return; }
                if (split.Length < 2 || split[0] != '"' || split[split.Length - 1] != '"')
                    throw Invalid("Malformed cold split collection token.");
                path(StateRows.Unquote(split));
                return;
            }
            foreach (var field in fields) Scan(field.Value, id, path, depth + 1);
        }

        // StateRows is a splitter for already-valid persisted JSON. At the
        // conversion boundary, enforce the exact grammar of reserved tokens.
        static void VerifyReferenceToken(string source, string property, string value)
        {
            int cursor = 1;
            void Consume(string token)
            {
                while (cursor < source.Length && " \t\r\n".IndexOf(source[cursor]) >= 0) cursor++;
                if (cursor > source.Length - token.Length ||
                    string.CompareOrdinal(source, cursor, token, 0, token.Length) != 0)
                    throw Invalid("Malformed cold reference punctuation.");
                cursor += token.Length;
            }
            Consume(property);
            Consume(":");
            Consume(value);
            Consume("}");
            if (cursor != source.Length) throw Invalid("Unexpected data after cold reference token.");
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
