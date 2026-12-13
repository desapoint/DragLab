using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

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
