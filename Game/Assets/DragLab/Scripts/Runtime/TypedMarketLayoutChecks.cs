#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Independent bounded parity matrix for detached typed new-supply product groups.</summary>
    public static class TypedMarketLayoutChecks
    {
        sealed class Log
        {
            readonly StringBuilder body = new StringBuilder();
            internal int Assertions, Failures;
            internal void Check(bool value, string label)
            {
                Assertions++;
                if (!value) Failures++;
                body.AppendLine("ASSERT|" + (value ? "PASS" : "FAIL") + "|" + label);
            }
            internal void Add(string line) => body.AppendLine(line);
            internal string Finish() => body + "RESULT|" + (Failures == 0 ? "PASS" : "FAIL") +
                "|assertions=" + Assertions.ToString(CultureInfo.InvariantCulture) +
                "|failures=" + Failures.ToString(CultureInfo.InvariantCulture) + Environment.NewLine;
        }

        public static void RunStandalone(string outputFolder, StringBuilder report)
        {
            if (string.IsNullOrWhiteSpace(outputFolder)) throw new ArgumentException("An isolated typed market-layout report folder is required.", nameof(outputFolder));
            if (report == null) throw new ArgumentNullException(nameof(report));
            var log = new Log();
            log.Add("S10C_TYPED_MARKET_LAYOUT_V1");
            log.Add("oracle=MarketCatalogLayout.Get(JSON product keys);candidate=BuildTypedGroups(detached definitions,specs);worker=Task.Run;scope=whole authored roster plus case/punctuation aliases");
            try
            {
                RunMatrix(log);
            }
            catch (Exception error)
            {
                log.Check(false, "Typed market-layout matrix completed: " + error.GetType().FullName + " / " + error.Message);
                log.Add("RUNNER_EXCEPTION|" + error);
            }
            report.Append(log.Finish());
            Directory.CreateDirectory(outputFolder);
            File.WriteAllText(Path.Combine(outputFolder, "verification.txt"), report.ToString(), new UTF8Encoding(false));
            Debug.Log("S10c typed market-layout verification: " + outputFolder);
            if (log.Failures != 0) throw new InvalidOperationException("S10c typed market-layout verification failed; see " + outputFolder);
        }

        static void RunMatrix(Log log)
        {
            var vehicles = Resources.LoadAll<VehicleDefinition>("Data/Vehicles");
            if (vehicles == null || vehicles.Length == 0) throw new InvalidOperationException("Authored vehicles are unavailable.");
            var normalCatalog = new MechanicalCatalog(vehicles.Select(vehicle => vehicle.spec));
            NewSupplyChecks.LayoutRegression(normalCatalog, log.Check);

            var catalog = new MechanicalCatalog(vehicles.Select(vehicle => vehicle.spec));
            string sourceId = AddAliasFixture(catalog);
            var modelIds = catalog.parts.Where(definition => definition.category == PartCategory.CylinderBlock)
                .Select(definition => definition.id.Split('/')[0]).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var specs = modelIds.Select(catalog.Spec).ToArray();
            var definitions = catalog.parts.ToArray();
            InvalidSourceChecks(log, definitions, specs);
            HashCollisionChecks(log, definitions[0], specs);
            var cultures = new[] { "en-US", "tr-TR", "sv-SE" };
            foreach (string cultureName in cultures)
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                var previousCulture = Thread.CurrentThread.CurrentCulture;
                var previousUiCulture = Thread.CurrentThread.CurrentUICulture;
                try
                {
                    Thread.CurrentThread.CurrentCulture = culture;
                    Thread.CurrentThread.CurrentUICulture = culture;
                    CompareCulture(log, catalog, definitions, specs, sourceId, culture);
                }
                finally
                {
                    Thread.CurrentThread.CurrentCulture = previousCulture;
                    Thread.CurrentThread.CurrentUICulture = previousUiCulture;
                }
            }
        }

        static string AddAliasFixture(MechanicalCatalog catalog)
        {
            var source = catalog.parts.First(definition => definition.category == PartCategory.Brakes && definition.price < int.MaxValue);
            string[] ids =
            {
                "!A-s10c-layout-uppercase-prefix",
                "!a-s10c-layout-lowercase-prefix",
                "!s10c-layout-punctuation",
                "s10c-layout-alias/A-uppercase",
                "s10c-layout-alias/a-lowercase",
                "s10c-layout-alias/I-dotless-pair",
                "s10c-layout-alias/i-dotted-pair",
                "s10c-layout-alias/\u0130-dotted-uppercase",
                "s10c-layout-alias/\u0131-dotless-lowercase",
                "s10c-layout-alias/~punctuation"
            };
            foreach (string id in ids)
            {
                var alias = source.Copy();
                alias.id = id;
                catalog.parts.Add(alias);
            }
            var distinct = source.Copy();
            distinct.id = "s10c-layout-distinct-product";
            distinct.price = checked(source.price + 1);
            catalog.parts.Add(distinct);
            catalog.RebuildIndexes();
            return source.id;
        }

        static void CompareCulture(Log log, MechanicalCatalog catalog, PartDefinition[] authored,
            VehicleSpec[] authoredSpecs, string aliasSourceId, CultureInfo culture)
        {
            MarketCatalogLayout.ClearForVerification(catalog);
            var keys = authored.ToDictionary(definition => definition.id, MarketCatalogLayout.Key, StringComparer.Ordinal);
            var legacy = MarketCatalogLayout.Get(catalog, keys, authoredSpecs);
            if (legacy == null || legacy.groups == null || legacy.groups.Length == 0)
                throw new InvalidOperationException("Legacy whole-roster grouping returned no groups.");

            var detachedDefinitions = authored.Select(definition => definition.Copy()).ToArray();
            var detachedSpecs = authoredSpecs.Select(spec => spec.Copy()).ToArray();
            log.Check(detachedDefinitions.Length == authored.Length &&
                detachedDefinitions.Select((item, index) => !ReferenceEquals(item, authored[index])).All(value => value) &&
                detachedSpecs.All(spec => authoredSpecs.All(source => !ReferenceEquals(spec, source))),
                culture.Name + " worker inputs contain detached definition and full-roster spec copies");

            var aliasId = "!s10c-layout-punctuation";
            var sourceAlias = catalog.Find(aliasId);
            string originalDescription = sourceAlias.description;
            sourceAlias.description = (originalDescription ?? "") + " / source edited after detached capture";
            try
            {
                long keysBefore = MarketCatalogLayout.CanonicalKeyRequestCount;
                long jsonBefore = MarketCatalogLayout.CanonicalJsonEncodeCount;
                var typed = Task.Run(() =>
                {
                    var priorCulture = Thread.CurrentThread.CurrentCulture;
                    var priorUiCulture = Thread.CurrentThread.CurrentUICulture;
                    try
                    {
                        Thread.CurrentThread.CurrentCulture = culture;
                        Thread.CurrentThread.CurrentUICulture = culture;
                        return MarketCatalogLayout.BuildTypedGroups(detachedDefinitions, detachedSpecs);
                    }
                    finally
                    {
                        Thread.CurrentThread.CurrentCulture = priorCulture;
                        Thread.CurrentThread.CurrentUICulture = priorUiCulture;
                    }
                }).GetAwaiter().GetResult();
                log.Check(MarketCatalogLayout.CanonicalKeyRequestCount == keysBefore &&
                    MarketCatalogLayout.CanonicalJsonEncodeCount == jsonBefore,
                    culture.Name + " typed worker requests zero canonical JSON keys or JSON encodes");
                log.Check(typed != null && typed.Length == legacy.groups.Length,
                    culture.Name + " typed detached result has exact whole-roster group count");
                bool same = typed != null && typed.Length == legacy.groups.Length;
                for (int i = 0; same && i < typed.Length; i++)
                {
                    var candidate = typed[i];
                    var expected = legacy.groups[i];
                    same = candidate != null && candidate.definition != null &&
                        candidate.definition.id == expected.definition.id &&
                        candidate.ids.SequenceEqual(expected.ids, StringComparer.Ordinal) &&
                        candidate.maximum == expected.maximum && candidate.deliverable == expected.deliverable &&
                        !authored.Any(source => ReferenceEquals(source, candidate.definition));
                }
                log.Check(same,
                    culture.Name + " typed groups match legacy alias membership/order, representative, maximum set quantity and deliverable flag");

                var aliases = typed?.SingleOrDefault(group => group.ids.Contains(aliasId));
                var expectedLegacyAliasGroup = legacy.groups.Single(group => group.ids.Contains(aliasId));
                var expectedAliases = expectedLegacyAliasGroup.ids.ToArray();
                log.Check(aliases != null && aliases.ids.SequenceEqual(expectedAliases, StringComparer.Ordinal) &&
                    aliases.definition.id == expectedLegacyAliasGroup.definition.id,
                    culture.Name + " full legacy alias group retains every authored alias, ordering and representative");
                string defaultMinimum = expectedAliases.Min();
                string ordinalRepresentative = expectedAliases.OrderBy(id => id, StringComparer.Ordinal).First();
                log.Check(defaultMinimum != ordinalRepresentative,
                    culture.Name + " adversarial case aliases make default-culture minimum differ from ordinal representative");
                log.Check(idsSorted().All(expectedAliases.Contains),
                    culture.Name + " alias fixture IDs cover punctuation, case and Turkish dotted-I spellings");
                var distinctGroup = typed?.SingleOrDefault(group => group.ids.Contains("s10c-layout-distinct-product"));
                log.Check(distinctGroup != null && aliases != null && !ReferenceEquals(distinctGroup, aliases) &&
                    !distinctGroup.ids.Intersect(aliases.ids, StringComparer.Ordinal).Any(),
                    culture.Name + " one changed product field remains a distinct product instead of an alias");
            }
            finally
            {
                sourceAlias.description = originalDescription;
            }
        }

        static void InvalidSourceChecks(Log log, PartDefinition[] definitions, VehicleSpec[] specs)
        {
            void Reject(PartDefinition[] candidate, string label)
            {
                bool rejected = false;
                try { MarketCatalogLayout.BuildTypedGroups(candidate, specs); }
                catch (InvalidOperationException) { rejected = true; }
                log.Check(rejected, label + " is rejected before grouping");
            }

            Reject(definitions.Concat(new[] { definitions[0].Copy() }).ToArray(), "duplicate authored definition ID");
            var emptyId = definitions[0].Copy();
            emptyId.id = "";
            Reject(new[] { emptyId }, "empty authored definition ID");
            Reject(new PartDefinition[] { null }, "null authored definition record");
        }

        static void HashCollisionChecks(Log log, PartDefinition source, VehicleSpec[] specs)
        {
            var aa = source.Copy();
            aa.id = "s10c-layout-hash-collision-Aa";
            aa.name = "Aa";
            var bb = source.Copy();
            bb.id = "s10c-layout-hash-collision-BB";
            bb.name = "BB";
            bool hashesCollide = PartProductValue.Capture(aa).TryGetProductHashCode(out int aaHash) &&
                PartProductValue.Capture(bb).TryGetProductHashCode(out int bbHash) && aaHash == bbHash;
            log.Check(hashesCollide, "Aa and BB product values exercise a real hash collision");
            var groups = MarketCatalogLayout.BuildTypedGroups(new[] { aa, bb }, specs);
            log.Check(groups.Length == 2 && groups.All(group => group.ids.Count == 1) &&
                groups.Select(group => group.definition.id).ToHashSet(StringComparer.Ordinal).SetEquals(new[] { aa.id, bb.id }),
                "typed grouping keeps unequal Aa and BB products separate despite equal hashes");
        }

        static string[] idsSorted() => new[]
        {
            "!A-s10c-layout-uppercase-prefix",
            "!a-s10c-layout-lowercase-prefix",
            "!s10c-layout-punctuation",
            "s10c-layout-alias/A-uppercase",
            "s10c-layout-alias/I-dotless-pair",
            "s10c-layout-alias/a-lowercase",
            "s10c-layout-alias/i-dotted-pair",
            "s10c-layout-alias/~punctuation",
            "s10c-layout-alias/\u0130-dotted-uppercase",
            "s10c-layout-alias/\u0131-dotless-lowercase"
        };
    }
}
#endif
