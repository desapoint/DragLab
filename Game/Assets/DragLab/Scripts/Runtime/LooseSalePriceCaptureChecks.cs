#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Editor-only contract checks for dormant standalone loose-sale capture.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string LooseSaleReportFlag = "-draglabLooseSaleReportFolder";

        sealed class LooseSaleExpected
        {
            internal int? Price;
            internal Exception Error;
        }

        /// <summary>Batch entry point for S06D2B1 standalone sale-price capture.</summary>
        public static void RunLooseSalePriceCapture()
        {
            string folder = LooseSaleReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) =>
            {
                if (!passed) Debug.LogError("S06D2B1_LOOSE_SALE|assertion-failed|" + label);
            }, folder, true);
            trace.Add("S06D2B1_LOOSE_SALE_PRICE_CAPTURE_V1");
            trace.Add("candidate=Valuations.CaptureLooseSalePrices;oracle=LegacyCartQueryValuationReference.LoosePriceView+literal-authored-fixture;scope=dormant-editor-only");
            try
            {
                LooseSaleBuildFixture(trace, out PlayerProfile profile, out string[] partIds,
                    out string[] unitIds, out string[] fixtureLabels);
                if (profile != null)
                {
                    LooseSaleCaptureMatrix(trace, profile, partIds, unitIds, fixtureLabels);
                    LooseSaleTrustedListingProofChecks(trace, profile, partIds[0], unitIds[0]);
                    LooseSaleGuardAndResultChecks(trace, profile, partIds[0]);
                    LooseSalePurityChecks(trace, profile, partIds[1], unitIds[0]);
                    LooseSaleFreshnessCheck(trace, profile, partIds[0]);
                    LooseSaleFitmentFreshnessCheck(trace, profile, partIds[0]);
                    LooseSaleReservationCheck(trace);
                    LooseSalePriceL1DRegression(trace);
                }
                bool open = trace.Text.ToString().Split('\n').Any(line => line.StartsWith("OPEN|", StringComparison.Ordinal));
                trace.Assert(!open, "all authored loose-sale fixture prerequisites are available");
            }
            catch (Exception error)
            {
                trace.Assert(false, "loose-sale capture runner completed / " + C0Error(error));
                trace.Add("RUNNER_EXCEPTION|" + error);
                Debug.LogError("S06D2B1_LOOSE_SALE|runner-exception|" + error);
            }
            finally
            {
                trace.Add("RESULT|" + (trace.Failures == 0 ? "PASS" : "FAIL") + "|assertions=" +
                    trace.Assertions.ToString(CultureInfo.InvariantCulture) + ";failures=" + trace.Failures.ToString(CultureInfo.InvariantCulture));
                string report = trace.Text.ToString().Replace("\r\n", "\n");
                File.WriteAllText(Path.Combine(folder, "S06D2B1_LOOSE_SALE_PRICE_CAPTURE.txt"), report, new UTF8Encoding(false));
                Debug.Log("S06D2B1_LOOSE_SALE|suite-complete|failures=" + trace.Failures.ToString(CultureInfo.InvariantCulture) + "|report=" + folder);
                if (trace.Failures != 0)
                    throw new InvalidOperationException("Loose-sale capture checks recorded " + trace.Failures.ToString(CultureInfo.InvariantCulture) + " failure(s); see " + folder);
            }
        }

        static string LooseSaleReportFolder()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
                if (String.Equals(args[i], LooseSaleReportFlag, StringComparison.Ordinal))
                {
                    if (i + 1 >= args.Length || String.IsNullOrWhiteSpace(args[i + 1]))
                        throw new ArgumentException(LooseSaleReportFlag + " requires a nonempty path.");
                    return Path.GetFullPath(args[i + 1]);
                }
            throw new ArgumentException("Pass an explicit report path with " + LooseSaleReportFlag + ".");
        }

        static void LooseSaleBuildFixture(Trace trace, out PlayerProfile profile, out string[] partIds,
            out string[] unitIds, out string[] labels)
        {
            profile = null; partIds = Array.Empty<string>(); unitIds = Array.Empty<string>(); labels = Array.Empty<string>();
            try
            {
                CartPreviewCharacterizationFixtures.CreateNormalized(out profile, out string carId, 20261129u);
                var car = profile.cars.Find(value => value.instanceId == carId);
                var parts = new System.Collections.Generic.List<string>();
                var units = new System.Collections.Generic.List<string>();
                var names = new System.Collections.Generic.List<string>();
                var ordinary = FindOffer(profile, car, PartCategory.HeadIntake, false);
                if (ordinary == null) throw new InvalidOperationException("actual compatible authored loose-part offer is missing");
                parts.Add(PartOperations.Buy(profile, profile.catalog, carId, ordinary.id, false)); names.Add("ordinary part");
                foreach (PartCategory category in new[] { PartCategory.Tires, PartCategory.Wheels })
                {
                    var set = car.installed.slots.SingleOrDefault(slot => slot.slot == category.ToString());
                    var member = FindOffer(profile, car, category, true);
                    if (set == null || member == null) throw new InvalidOperationException("actual authored " + category + " set/member fixture is missing");
                    PartOperations.Remove(profile, carId, category);
                    parts.Add(set.partInstanceId); names.Add(category + " set");
                    string role = category == PartCategory.Tires ? "tire" : "wheel";
                    var first = InventoryUnits.Buy(profile, carId, member.id, role);
                    units.Add(first.element.id); names.Add(category + " first individual corner");
                    var second = InventoryUnits.Buy(profile, carId, member.id, role);
                    units.Add(second.element.id); names.Add(category + " second individual corner");
                }
                partIds = parts.ToArray(); unitIds = units.ToArray(); labels = names.ToArray();
                string invalid = MechanicsOwnership.Validate(profile, profile.catalog);
                if (invalid != null) throw new InvalidOperationException("authored standalone-sale fixture is invalid: " + invalid);
                trace.Add("FIXTURE|actual-authored|parts=" + partIds.Length + "|individual-members=" + unitIds.Length + "|ids=" + string.Join(",", partIds.Concat(unitIds)));
                trace.Assert(partIds.Length == 3 && unitIds.Length == 4, "authored fixture reaches ordinary part, tire/wheel sets and four tire/wheel corner members");
            }
            catch (Exception error)
            {
                trace.Add("OPEN|authored standalone loose-part, tire/wheel set, or corner fixture|" + C0Error(error));
                trace.Assert(false, "authored standalone loose-sale fixture prerequisites exist / " + C0Error(error));
                profile = null;
            }
        }

        static void LooseSaleCaptureMatrix(Trace trace, PlayerProfile profile, string[] partIds,
            string[] unitIds, string[] fixtureLabels)
        {
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            var requests = partIds.Select(id => new LooseSalePriceRequest(id, false))
                .Concat(unitIds.Select(id => new LooseSalePriceRequest(id, true)))
                .Concat(new[] { new LooseSalePriceRequest(partIds[0], false), new LooseSalePriceRequest(null, false),
                    new LooseSalePriceRequest(string.Empty, false),
                    new LooseSalePriceRequest("missing-authored-sale-asset", false) }).ToArray();
            var profileBefore = SourceSnapshot(profile); var catalogBefore = CatalogSnapshot(profile);
            var random = UnityEngine.Random.state;
            var reservations = ReservedBuildContext.FromImportedResults(null);
            CartQueryReferenceCall call;
            using (RuntimeDataEncodingProbe.Measure("standalone loose-sale capture"))
                call = CartQueryReferenceInvoke(() => Valuations.CaptureLooseSalePrices(profile, policy, "wholesale", now,
                    reservations, requests, false));
            var actual = call.Value as LooseSalePriceBatch;
            trace.Assert(actual != null && actual.Error == null && actual.Count == requests.Length,
                "standalone batch preserves ordered requests, duplicate IDs, null IDs and empty/missing identifiers");
            trace.Assert(profileBefore == SourceSnapshot(profile) && catalogBefore == CatalogSnapshot(profile),
                "standalone capture preserves owner and catalogue authored values");
            trace.Assert(random.Equals(UnityEngine.Random.state) && call.Identities != null && call.Identities.Closed && call.Identities.Count == 0,
                "standalone capture does not consume RNG or gameplay identities");
            trace.Assert(call.JsonCalls == 0, "standalone capture makes zero observed runtime JSON calls");
            if (actual != null && actual.Error == null && actual.Count == requests.Length)
            {
                var oracleProfile = CartPreviewLiteralTestClone.Copy(profile);
                Func<string, bool, int> frozen = LegacyCartQueryValuationReference.LoosePriceView(oracleProfile, policy, "wholesale", now);
                for (int i = 0; i < requests.Length; i++)
                {
                    var expected = LooseSaleEvaluate(frozen, requests[i]);
                    var row = actual[i];
                    bool match = expected.Error == null
                        ? row.Error == null && row.Price == expected.Price
                        : row.Price == null && LooseSaleErrorMatches(expected.Error, row.Error);
                    bool requestMatches = row.Request.AssetId == requests[i].AssetId && row.Request.IsUnit == requests[i].IsUnit;
                    bool expectPrice = i <= fixtureLabels.Length;
                    trace.Assert(match && requestMatches && row.Price.HasValue == expectPrice,
                        "frozen standalone price/error parity / index=" + i + "/" + (i < fixtureLabels.Length ? fixtureLabels[i] : "duplicate/null/empty/missing"));
                }
            }
            trace.Add("FIXTURE_CASES|reached=" + string.Join(",", fixtureLabels) + "|requests=" + requests.Length);
        }

        static void LooseSaleTrustedListingProofChecks(Trace trace, PlayerProfile profile, string partId, string unitId)
        {
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            var reservations = ReservedBuildContext.FromImportedResults(null);
            var requests = new[] {
                new LooseSalePriceRequest(partId, false), new LooseSalePriceRequest(unitId, true),
                new LooseSalePriceRequest(partId, false), new LooseSalePriceRequest(null, false),
                new LooseSalePriceRequest("missing-trusted-loose-sale", false)
            };
            LooseSalePriceBatch Capture(bool trust, bool stop = false) => Valuations.CaptureLooseSalePrices(
                profile, policy, "wholesale", now, reservations, requests, stop, trust);
            bool SameError(LooseSalePriceError a, LooseSalePriceError b) =>
                a == null ? b == null : b != null && a.TypeName == b.TypeName && a.Message == b.Message && a.ParameterName == b.ParameterName;
            bool SameBatch(LooseSalePriceBatch a, LooseSalePriceBatch b)
            {
                if (a == null || b == null || a.Count != b.Count || !SameError(a.Error, b.Error)) return false;
                for (int i = 0; i < a.Count; i++) {
                    if (a[i].Request.AssetId != b[i].Request.AssetId || a[i].Request.IsUnit != b[i].Request.IsUnit ||
                        a[i].Price != b[i].Price || !SameError(a[i].Error, b[i].Error)) return false;
                }
                return true;
            }

            bool ready = L1DQueryWarmProofCatalog(profile.catalog) && VehicleListings.Validate(profile, profile.catalog) == null &&
                VehicleListings.DirectProofMatchesForChecks(profile, profile.catalog);
            trace.Assert(ready, "loose-sale replay prepares the existing exact dealership listing validation proof");
            if (!ready) return;

            var prepared = Capture(true);
            trace.Assert(prepared.Error == null && prepared.Count == requests.Length && prepared[0].Price.HasValue &&
                prepared[1].Price.HasValue && prepared[2].Price == prepared[0].Price && prepared[3].Error != null && prepared[4].Error != null,
                "trusted batch reaches valid part/unit/duplicate and invalid request rows");
            long hits = VehicleListings.TypedValidationProofHitsForChecks;
            long runs = VehicleListings.TypedValidationCoreRunsForChecks;
            var fullCall = CartQueryReferenceInvoke(() => Capture(false));
            var cachedCall = CartQueryReferenceInvoke(() => Capture(true));
            var full = fullCall.Value as LooseSalePriceBatch;
            trace.Assert(fullCall.Error == null && cachedCall.Error == null && SameBatch(full, cachedCall.Value as LooseSalePriceBatch) &&
                fullCall.JsonCalls == 0 && cachedCall.JsonCalls == 0 &&
                VehicleListings.TypedValidationProofHitsForChecks == hits + 1 &&
                VehicleListings.TypedValidationCoreRunsForChecks == runs + 1,
                "only the opted-in batch reuses the proof with exact ordered prices/errors and no runtime JSON");
            var stopped = Capture(true, true);
            trace.Assert(stopped.Count == 4 && SameBatch(Capture(false, true), stopped),
                "proof reuse preserves stop-on-first row error");

            var listing = profile.vehicleStock.listings[0];
            long revision = profile.revision;
            int price = listing.price;
            try {
                listing.price = 0;
                hits = VehicleListings.TypedValidationProofHitsForChecks;
                runs = VehicleListings.TypedValidationCoreRunsForChecks;
                var rejected = Capture(true);
                trace.Assert(profile.revision == revision && rejected.Count == 0 && rejected.Error?.Message == "Invalid vehicle listing." &&
                    SameBatch(Capture(false), rejected) && VehicleListings.TypedValidationProofHitsForChecks == hits &&
                    VehicleListings.TypedValidationCoreRunsForChecks == runs + 2,
                    "a same-revision invalid listing forces full rejection with the same error before any price row");
            } finally {
                listing.price = price;
            }
            hits = VehicleListings.TypedValidationProofHitsForChecks;
            runs = VehicleListings.TypedValidationCoreRunsForChecks;
            bool absent = !VehicleListings.DirectProofMatchesForChecks(profile, profile.catalog);
            var restored = Capture(true);
            trace.Assert(profile.revision == revision && absent && SameBatch(full, restored) &&
                VehicleListings.TypedValidationProofHitsForChecks == hits && VehicleListings.TypedValidationCoreRunsForChecks == runs + 1 &&
                VehicleListings.DirectProofMatchesForChecks(profile, profile.catalog),
                "successful trusted validation restores exact pricing and publishes a fresh proof for a ready catalogue");
            using (var cartScope = new CartQueryOperationScope(profile, trustTypedVehicleListingsProof: true))
            {
                var reader = cartScope.GetCatalog();
                trace.Assert(!VehicleListingsValidationProof.TryValidate(profile, profile.catalog, out _) &&
                    MechanicsOwnership.ValidateForQuoteTyped(profile, reader, reader, reservations, cartScope) == null &&
                    VehicleListings.TypedValidationProofHitsForChecks == hits && VehicleListings.TypedValidationCoreRunsForChecks == runs + 2,
                    "ordinary listing and Cart validation do not reuse an Inventory-only proof");
            }
            trace.Assert(SameBatch(full, Capture(true)) && VehicleListings.TypedValidationProofHitsForChecks == hits + 1 &&
                VehicleListings.TypedValidationCoreRunsForChecks == runs + 2,
                "the next Inventory batch uses the proof seeded by its own successful validation");

            VehicleListingsValidationProof.StoreValid(profile, profile.catalog, typedValidated: false);
            trace.Assert(VehicleListingsValidationProof.TryValidate(profile, profile.catalog, out _) &&
                !VehicleListingsValidationProof.TryValidateTyped(profile, profile.catalog),
                "an exact public validation proof initially needs typed promotion");
            trace.Assert(SameBatch(full, Capture(true)) &&
                VehicleListingsValidationProof.TryValidate(profile, profile.catalog, out _) &&
                VehicleListingsValidationProof.TryValidateTyped(profile, profile.catalog),
                "Inventory promotes an existing public proof for all its intended readers");
        }

        static LooseSaleExpected LooseSaleEvaluate(Func<string, bool, int> frozen, LooseSalePriceRequest request)
        {
            try { return new LooseSaleExpected { Price = frozen(request.AssetId, request.IsUnit) }; }
            catch (Exception error) { return new LooseSaleExpected { Error = error }; }
        }

        static bool LooseSaleErrorMatches(Exception expected, LooseSalePriceError actual)
        {
            if (expected == null || actual == null) return false;
            var captured = expected as CartQueryCapturedValidationException;
            var argument = expected as ArgumentException;
            string type = captured == null ? expected.GetType().FullName : captured.CapturedErrorType;
            string message = captured == null ? expected.Message : captured.CapturedErrorMessage;
            string parameter = captured == null ? argument?.ParamName : captured.CapturedErrorParameterName;
            return actual.TypeName == type && actual.Message == message && actual.ParameterName == parameter;
        }

        static void LooseSaleGuardAndResultChecks(Trace trace, PlayerProfile profile, string validPartId)
        {
            var validPolicy = ValuationPolicy.Defaults();
            bool requestFirst = LooseSaleThrown(() => Valuations.CaptureLooseSalePrices(null, null, null, 0, null, null, false), typeof(ArgumentNullException), "requests");
            bool reservationSecond = LooseSaleThrown(() => Valuations.CaptureLooseSalePrices(null, null, null, 0, null, Array.Empty<LooseSalePriceRequest>(), false), typeof(ArgumentNullException), "reservations");
            trace.Assert(requestFirst && reservationSecond, "null requests precede null reservations, owner borrowing and policy validation");

            var badPolicy = ValuationPolicy.Defaults(); badPolicy.id = "";
            var policyResult = Valuations.CaptureLooseSalePrices(null, badPolicy, "wholesale",
                CartPreviewCharacterizationFixtures.FixedNowTicks, ReservedBuildContext.FromImportedResults(null),
                Array.Empty<LooseSalePriceRequest>(), false);
            trace.Assert(policyResult.Error != null && policyResult.Count == 0 && policyResult.Error.TypeName == typeof(InvalidOperationException).FullName,
                "invalid policy is reported before null owner state, including for an empty request array");

            var commonOwner = Valuations.CaptureLooseSalePrices(null, validPolicy, "wholesale",
                CartPreviewCharacterizationFixtures.FixedNowTicks, ReservedBuildContext.FromImportedResults(null),
                Array.Empty<LooseSalePriceRequest>(), false);
            trace.Assert(commonOwner.Error != null && commonOwner.Count == 0,
                "common owner validation failure returns a zero-row batch");
            var empty = Valuations.CaptureLooseSalePrices(profile, validPolicy, "wholesale",
                CartPreviewCharacterizationFixtures.FixedNowTicks, ReservedBuildContext.FromImportedResults(null),
                Array.Empty<LooseSalePriceRequest>(), false);
            trace.Assert(empty.Error == null && empty.Count == 0, "valid empty capture succeeds with zero rows");

            var mixed = new[] { new LooseSalePriceRequest(validPartId, false), new LooseSalePriceRequest("missing-after-valid", false),
                new LooseSalePriceRequest("unreached-after-stop", false) };
            var stop = Valuations.CaptureLooseSalePrices(profile, validPolicy, "wholesale", CartPreviewCharacterizationFixtures.FixedNowTicks,
                ReservedBuildContext.FromImportedResults(null), mixed, true);
            var continueRows = Valuations.CaptureLooseSalePrices(profile, validPolicy, "wholesale", CartPreviewCharacterizationFixtures.FixedNowTicks,
                ReservedBuildContext.FromImportedResults(null), mixed, false);
            trace.Assert(stop.Error == null && stop.Count == 2 && stop[0].Price.HasValue && stop[1].Error != null,
                "stop mode retains reached successful row and first item error only");
            trace.Assert(continueRows.Error == null && continueRows.Count == 3 && continueRows[1].Error != null && continueRows[2].Error != null,
                "continue mode captures later per-price failures after an item error");
            LooseSaleCompareBadRequest(trace, profile, validPolicy, new LooseSalePriceRequest(validPartId, false), "invalid-now", "wholesale", 0);
            LooseSaleCompareBadRequest(trace, profile, validPolicy, new LooseSalePriceRequest(validPartId, false), "unknown-buyer", "no-such-buyer",
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            var selectedCar = profile.SelectedCar;
            string installedId = selectedCar?.installed?.slots.Select(slot => profile.parts.Find(item => item.instanceId == slot.partInstanceId))
                .FirstOrDefault(item => item != null)?.instanceId;
            if (installedId == null) trace.Add("OPEN|installed-part sale fixture|normalized selected car has no installed part");
            else LooseSaleCompareBadRequest(trace, profile, validPolicy, new LooseSalePriceRequest(installedId, false), "installed-part", "wholesale",
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            mixed[0] = new LooseSalePriceRequest("mutated-caller-array", true);
            bool requestCopied = stop.Count > 0 && stop[0].Request.AssetId == validPartId && !stop[0].Request.IsUnit;
            bool readonlySurface = typeof(LooseSalePriceRequest).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                    .All(field => field.IsInitOnly) &&
                typeof(LooseSalePriceRow).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                    .All(field => field.IsInitOnly) &&
                typeof(LooseSalePriceError).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                    .All(field => field.IsInitOnly);
            trace.Assert(requestCopied && readonlySurface, "results own request values and expose no writable properties");
            trace.Assert(LooseSaleThrown(() => { var ignored = stop[stop.Count]; }, typeof(IndexOutOfRangeException), null),
                "batch indexer rejects access beyond reached rows");
        }

        static bool LooseSaleThrown(Action action, Type type, string parameterName)
        {
            try { action(); return false; }
            catch (Exception error) { return error.GetType() == type && (parameterName == null || (error as ArgumentException)?.ParamName == parameterName); }
        }

        static void LooseSaleCompareBadRequest(Trace trace, PlayerProfile profile, ValuationPolicy policy,
            LooseSalePriceRequest request, string label, string buyerId, long now)
        {
            var frozen = LegacyCartQueryValuationReference.LoosePriceView(CartPreviewLiteralTestClone.Copy(profile), policy, buyerId, now);
            var expected = LooseSaleEvaluate(frozen, request);
            var actual = Valuations.CaptureLooseSalePrices(profile, policy, buyerId, now,
                ReservedBuildContext.FromImportedResults(null), new[] { request }, false);
            bool match = actual.Error == null && actual.Count == 1 && actual[0].Error != null &&
                expected.Error != null && LooseSaleErrorMatches(expected.Error, actual[0].Error);
            trace.Assert(match, "invalid input field parity with frozen standalone quote / " + label);
        }

        static void LooseSalePurityChecks(Trace trace, PlayerProfile profile, string tireSetId, string unitId)
        {
            var set = profile.parts.Single(part => part.instanceId == tireSetId);
            var viewField = typeof(ComponentCondition).GetField("tireView", BindingFlags.Instance | BindingFlags.NonPublic);
            var members = set.condition.elements;
            bool canMakeCold = viewField != null && members.Length == 4 && members.All(member => member is TireCondition);
            trace.Assert(canMakeCold, "authored loose tire set can be tested with a cold private tire cache");
            if (!canMakeCold) return;
            set.condition.elements = members.ToArray();
            viewField.SetValue(set.condition, null);
            var referencesBefore = NormalizationReferences(profile);
            string before = SourceSnapshot(profile), catalog = CatalogSnapshot(profile);
            string marketIndex = C0MarketIndexSnapshot(profile), catalogIndex = C0CatalogIndexSnapshot(profile.catalog);
            var actual = Valuations.CaptureLooseSalePrices(profile, ValuationPolicy.Defaults(), "wholesale", CartPreviewCharacterizationFixtures.FixedNowTicks,
                ReservedBuildContext.FromImportedResults(null), new[] { new LooseSalePriceRequest(tireSetId, false), new LooseSalePriceRequest(unitId, true) }, false);
            var referencesAfter = NormalizationReferences(profile);
            trace.Assert(actual.Error == null && actual.Count == 2 && actual[0].Price.HasValue && actual[1].Price.HasValue &&
                viewField.GetValue(set.condition) == null && before == SourceSnapshot(profile) && catalog == CatalogSnapshot(profile) &&
                marketIndex == C0MarketIndexSnapshot(profile) && catalogIndex == C0CatalogIndexSnapshot(profile.catalog) &&
                NormalizationReferenceDiff(referencesBefore, referencesAfter).Count == 0,
                "capture prices a cold tire set and preserves its cache, owner/catalogue values, indexes and graph references");
        }

        static void LooseSaleFreshnessCheck(Trace trace, PlayerProfile profile, string partId)
        {
            var policy = ValuationPolicy.Defaults(); long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            var first = Valuations.CaptureLooseSalePrices(profile, policy, "wholesale", now,
                ReservedBuildContext.FromImportedResults(null), new[] { new LooseSalePriceRequest(partId, false) }, false);
            var part = profile.parts.Find(value => value.instanceId == partId);
            var oldCondition = part.condition;
            var replacement = part.Copy(); replacement.condition.health = (float)Math.Max(.01, oldCondition.health * .4);
            profile.parts[profile.parts.IndexOf(part)] = replacement;
            var second = Valuations.CaptureLooseSalePrices(profile, policy, "wholesale", now,
                ReservedBuildContext.FromImportedResults(null), new[] { new LooseSalePriceRequest(partId, false) }, false);
            var frozen = LegacyCartQueryValuationReference.LoosePriceView(CartPreviewLiteralTestClone.Copy(profile), policy, "wholesale", now);
            int expected = frozen(partId, false);
            trace.Assert(first.Count == 1 && first[0].Price.HasValue && second.Count == 1 && second[0].Price == expected &&
                second[0].Price != first[0].Price,
                "fresh call observes same-revision authored condition edit");
            profile.parts[profile.parts.IndexOf(replacement)] = part;
        }

        static void LooseSaleFitmentFreshnessCheck(Trace trace, PlayerProfile profile, string partId)
        {
            var definition = profile.catalog.Find(profile.parts.First(part =>
                part.location == PartLocation.Assembly && part.ownerId == profile.SelectedCar.engineAssemblyId).definitionId);
            string savedFitment = definition.fitment;
            long revision = profile.revision;
            var requests = new[] { new LooseSalePriceRequest(partId, false) };
            var policy = ValuationPolicy.Defaults();
            var reservations = ReservedBuildContext.FromImportedResults(null);
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            LooseSalePriceBatch Capture() => Valuations.CaptureLooseSalePrices(profile, policy, "wholesale", now, reservations, requests, false);
            var before = Capture();
            LooseSalePriceBatch blocked;
            try
            {
                definition.fitment = savedFitment + "/invalid-for-the-installed-engine";
                blocked = Capture();
            }
            finally { definition.fitment = savedFitment; }
            var restored = Capture();
            trace.Assert(profile.revision == revision && before.Error == null && before.Count == 1 && before[0].Price.HasValue &&
                blocked.Error != null && blocked.Count == 0 &&
                restored.Error == null && restored.Count == 1 && restored[0].Price == before[0].Price,
                "fresh quote rechecks fitment after a same-revision authored edit and recovers after restoration");
        }

        static void LooseSaleReservationCheck(Trace trace)
        {
            const string label = "standalone sale with active business reservation";
            var source = L1DQueryBusinessAssignedSaleProfile(trace, label, false, out string carId, out string partId);
            if (source == null) return;
            var fixture = L1DQueryBusinessSaleFixture(trace, source, carId, partId, label);
            if (fixture == null) return;
            var reservations = L1DQueryBusinessImportPair(trace, fixture, label,
                ReservedBuildImportKind.HashMatchedAtImport, ReservedBuildFallbackKind.Values, true);
            if (reservations == null) return;
            string installedId = CartQueryBusinessJobs(fixture.Live).Single().partIds.First();
            var requests = new[] { new LooseSalePriceRequest(partId, false), new LooseSalePriceRequest(installedId, false) };
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            var expected = LegacyCartQueryValuationReference.LoosePriceView(fixture.Frozen, policy, "wholesale", now);
            var actual = Valuations.CaptureLooseSalePrices(fixture.Live, policy, "wholesale", now, reservations, requests, false);
            trace.Assert(GarageBusiness.Reserved(fixture.Live, installedId) && !GarageBusiness.Reserved(fixture.Live, partId) &&
                actual.Error == null && actual.Count == 2 && actual[0].Error == null && actual[0].Price == expected(partId, false) &&
                actual[1].Price == null && LooseSaleErrorMatches(LooseSaleEvaluate(expected, requests[1]).Error, actual[1].Error),
                "active reservation preserves unrelated loose price and rejection of reserved installed asset");
            var missing = Valuations.CaptureLooseSalePrices(fixture.Live, policy, "wholesale", now,
                ReservedBuildContext.FromImportedResults(null), requests, false);
            trace.Assert(missing.Error != null && missing.Count == 0, "active job with no imported context fails before pricing any row");
        }

        static void LooseSalePriceL1DRegression(Trace trace)
        {
            LooseSaleRunL1D(trace, "L1DQuerySaleValidationLaziness", () => L1DQuerySaleValidationLaziness(trace));
            LooseSaleRunL1D(trace, "L1DQueryColdTireValidationChecks", () => L1DQueryColdTireValidationChecks(trace));
            LooseSaleRunL1D(trace, "L1DQueryBusinessContextMatrix", () => L1DQueryBusinessContextMatrix(trace));
        }

        static void LooseSaleRunL1D(Trace trace, string label, Action action)
        {
            int failures = trace.Failures;
            try { action(); trace.Add("REGRESSION|" + label + "|" + (trace.Failures == failures ? "PASS" : "FAIL")); }
            catch (Exception error) { trace.Add("REGRESSION|" + label + "|FAIL|" + C0Error(error)); trace.Assert(false, "L1D regression completed / " + label); }
        }
    }
}
#endif
