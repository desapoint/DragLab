#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Editor-only typed L1D query contract checks. This runner never activates a production caller.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string OrderedCartQueryReportFlag = "-draglabL1DQueryReportFolder";
        const string OrderedCartQueryPhaseFlag = "-draglabL1DQueryPhase";

        /// <summary>Root-owned batch entry point; run with Unity -executeMethod.</summary>
        public static void RunOrderedCartQuery()
        {
            string folder = OrderedCartQueryReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) =>
            {
                if (!passed) Debug.LogError("S06D2B1L1D|assertion-failed|" + label);
            }, folder, true);
            trace.Add("S06D2B1L1D_ORDERED_CART_QUERY_V1");
            trace.Add("candidate=OrderedCartQueryProjection.Evaluate;oracle=LegacyCartQueryReference+independent-authored-fixtures;scope=typed-dormant-query-only");
            try
            {
                L1DQueryPhase(trace, "source hashes and preflight");
                L1DQuerySourceHashes(trace);
                L1DQueryPreflightSourceOrder(trace);
                L1DQueryPhaseComplete(trace, "source hashes and preflight");
                HashSet<string> selectedPhases = OrderedCartQuerySelectedPhases();
                bool fullRun = selectedPhases == null;
                trace.Add("RUN_MODE|" + (fullRun ? "FULL" : "DIAGNOSTIC_ONLY") + "|selected=" +
                (fullRun ? "all" : string.Join(",", selectedPhases.OrderBy(value => value, StringComparer.Ordinal))));
                if (fullRun)
                {
                    L1DQueryPhase(trace, "request-mask matrix");
                    L1DQueryRequestMaskMatrix(trace);
                    L1DQueryPhaseComplete(trace, "request-mask matrix");
                    L1DQueryPhase(trace, "input capture");
                    L1DQueryInputCapture(trace);
                    L1DQueryCapturedNullSourceChecks(trace);
                    L1DQueryPhaseComplete(trace, "input capture");
                    L1DQueryPhase(trace, "clock boundary");
                    L1DQueryClockBoundaryChecks(trace);
                    L1DQueryPhaseComplete(trace, "clock boundary");
                    L1DQueryPhase(trace, "four-purpose differential matrix");
                    L1DQueryFourPurposeMatrix(trace);
                    L1DQueryRemainingBlockAndDuplicateVectors(trace);
                    L1DQueryPhaseComplete(trace, "four-purpose differential matrix");
                    L1DQueryPhase(trace, "historical preview purity replay");
                    L1DQueryHistoricPreviewPurityReplay(trace);
                    L1DQueryPhaseComplete(trace, "historical preview purity replay");
                    L1DQueryPhase(trace, "concrete fitted-state inspection");
                    L1DQueryConcreteFittedStateChecks(trace);
                    L1DQueryPhaseComplete(trace, "concrete fitted-state inspection");
                    L1DQueryPhase(trace, "native Cart presentation parity");
                    L1DQueryPresentationChecks(trace);
                    L1DQueryPhaseComplete(trace, "native Cart presentation parity");
                    L1DQueryPhase(trace, "detached Cart physical presentation");
                    L1DQueryPreparedPhysicalChecks(trace);
                    L1DQueryPhaseComplete(trace, "detached Cart physical presentation");
                    L1DQueryPhase(trace, "independent mode failures and operation order");
                    L1DQueryCombinedIsolationChecks(trace);
                    L1DQueryBranchLaziness(trace);
                    L1DQueryPhaseComplete(trace, "independent mode failures and operation order");
                    L1DQueryPhase(trace, "inactive reservation and business-context matrices");
                    L1DQueryInactiveReservationChecks(trace);
                    L1DQueryBusinessContextMatrix(trace);
                    L1DQueryPhaseComplete(trace, "inactive reservation and business-context matrices");
                    L1DQueryPhase(trace, "sale validation and reservation working-set seams");
                    L1DQuerySaleValidationLaziness(trace);
                    L1DQueryColdTireValidationChecks(trace);
                    L1DQueryReservationScopeChecks(trace);
                    L1DQueryPhaseComplete(trace, "sale validation and reservation working-set seams");
                    L1DQueryPhase(trace, "proof cache and same-revision freshness");
                    L1DQueryValidationProofChecks(trace);
                    L1DQueryFreshRecalculationChecks(trace);
                    L1DQueryCartSourceChecks(trace);
                    L1DQueryPhaseComplete(trace, "proof cache and same-revision freshness");
                    L1DQueryPhase(trace, "performance descriptions and frozen regressions");
                    L1DQueryPerformanceMeasurements(trace);
                    CartQueryReferenceValuation(trace);
                    L1DQueryPhaseComplete(trace, "performance descriptions and frozen regressions");
                }
                else
                {
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "guards", "request-mask matrix", () => L1DQueryRequestMaskMatrix(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "input", "input capture", () =>
                    { L1DQueryInputCapture(trace); L1DQueryCapturedNullSourceChecks(trace); });
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "clock", "clock boundary", () => L1DQueryClockBoundaryChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "vectors", "four-purpose differential matrix", () =>
                    { L1DQueryFourPurposeMatrix(trace); L1DQueryRemainingBlockAndDuplicateVectors(trace); });
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "historic", "historical preview purity replay",
                        () => L1DQueryHistoricPreviewPurityReplay(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "fitted", "concrete fitted-state inspection",
                        () => L1DQueryConcreteFittedStateChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "isolation", "independent mode failures and operation order",
                        () => { L1DQueryCombinedIsolationChecks(trace); L1DQueryBranchLaziness(trace); });
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "physical", "physical Current/Proposed output diagnostics",
                        () => L1DQueryFourPurposeMatrix(trace, physicalOnly: true));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "presentation", "native Cart presentation parity",
                        () => L1DQueryPresentationChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "prepared", "detached Cart physical presentation",
                        () => L1DQueryPreparedPhysicalChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "business", "inactive reservation and business-context matrices", () =>
                    { L1DQueryInactiveReservationChecks(trace); L1DQueryBusinessContextMatrix(trace); });
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "scope", "sale validation and reservation working-set seams", () =>
                    { L1DQuerySaleValidationLaziness(trace); L1DQueryReservationScopeChecks(trace); });
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "tire", "cold tire validation cache preservation",
                        () => L1DQueryColdTireValidationChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "proof", "proof cache", () => L1DQueryValidationProofChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "fresh", "same-revision freshness", () => L1DQueryFreshRecalculationChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "source", "cart page source capture", () => L1DQueryCartSourceChecks(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "perf", "performance descriptions", () => L1DQueryPerformanceMeasurements(trace));
                    L1DQueryRunSelectedPhase(trace, selectedPhases, "legacy", "frozen regressions", () => CartQueryReferenceValuation(trace));
                    trace.Add("OPEN|selected phase subset is diagnostic only and is not the full L1D checkpoint");
                    trace.Assert(false, "selected phase subset cannot pass the full L1D checkpoint");
                }
                if (fullRun)
                {
                    bool openPrerequisites = trace.Text.ToString().Split('\n')
                        .Any(line => line.StartsWith("OPEN|", StringComparison.Ordinal));
                    trace.Assert(!openPrerequisites, "the full query matrix has no open fixture prerequisites");
                }
            }
            catch (Exception error)
            {
                trace.Assert(false, "Ordered cart query runner completed / " + C0Error(error));
                trace.Add("RUNNER_EXCEPTION|" + error);
                Debug.LogError("S06D2B1L1D|runner-exception|" + error);
            }
            finally
            {
                trace.Add("RESULT|" + (trace.Failures == 0 ? "PASS" : "FAIL") + "|assertions=" +
                    trace.Assertions.ToString(CultureInfo.InvariantCulture) + ";failures=" + trace.Failures.ToString(CultureInfo.InvariantCulture));
                string stable = trace.Text.ToString().Replace("\r\n", "\n");
                File.WriteAllText(Path.Combine(folder, "S06D2B1L1D_ORDERED_CART_QUERY.txt"), stable, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(folder, "S06D2B1L1D_ORDERED_CART_QUERY.sha256"),
                    L1DQueryHash(stable) + "  S06D2B1L1D_ORDERED_CART_QUERY.txt\n", new UTF8Encoding(false));
                Debug.Log("S06D2B1L1D|suite-complete|failures=" + trace.Failures.ToString(CultureInfo.InvariantCulture) +
                    "|report=" + folder);
                if (trace.Failures != 0)
                    throw new InvalidOperationException("L1D typed-query checks recorded " +
                        trace.Failures.ToString(CultureInfo.InvariantCulture) + " failure(s); see " + folder);
            }
        }

        static HashSet<string> OrderedCartQuerySelectedPhases()
        {
            string[] allowed = { "guards", "input", "clock", "vectors", "historic", "fitted", "isolation", "physical", "presentation", "prepared", "business", "scope", "tire", "proof", "fresh", "source", "perf", "legacy" };
            string[] args = Environment.GetCommandLineArgs();
            int flagIndex = -1;
            for (int i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], OrderedCartQueryPhaseFlag, StringComparison.Ordinal)) continue;
                if (flagIndex >= 0) throw new ArgumentException("The L1D query phase flag may be supplied only once.", OrderedCartQueryPhaseFlag);
                flagIndex = i;
            }
            if (flagIndex < 0) return null;
            if (flagIndex + 1 >= args.Length || string.IsNullOrWhiteSpace(args[flagIndex + 1]))
                throw new ArgumentException("The L1D query phase selection is empty.", OrderedCartQueryPhaseFlag);
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in args[flagIndex + 1].Split(','))
            {
                string phase = raw.Trim();
                if (phase.Length == 0 || !allowed.Contains(phase, StringComparer.Ordinal))
                    throw new ArgumentException("Unknown L1D query phase: " + phase, OrderedCartQueryPhaseFlag);
                if (!selected.Add(phase))
                    throw new ArgumentException("Duplicate L1D query phase: " + phase, OrderedCartQueryPhaseFlag);
            }
            return selected;
        }

        static void L1DQueryRunSelectedPhase(Trace trace, HashSet<string> selected, string key,
            string label, Action action)
        {
            if (!selected.Contains(key)) return;
            L1DQueryPhase(trace, label);
            action();
            L1DQueryPhaseComplete(trace, label);
        }

        static void L1DQueryPhase(Trace trace, string label)
        {
            string marker = "S06D2B1L1D|phase-begin|" + label;
            trace.Add(marker);
            Debug.Log(marker);
        }

        static void L1DQueryPhaseComplete(Trace trace, string label)
        {
            string marker = "S06D2B1L1D|phase-complete|" + label;
            trace.Add(marker);
            Debug.Log(marker);
        }

        static string OrderedCartQueryReportFolder()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (!string.Equals(args[i], OrderedCartQueryReportFlag, StringComparison.Ordinal)) continue;
                if (string.IsNullOrWhiteSpace(args[i + 1]))
                    throw new ArgumentException("The L1D query report folder argument is empty.", OrderedCartQueryReportFlag);
                if (!Path.IsPathRooted(args[i + 1]))
                    throw new ArgumentException("The L1D query report folder override must be absolute.", OrderedCartQueryReportFlag);
                return Path.GetFullPath(args[i + 1]);
            }
            string projectRoot = Directory.GetParent(Directory.GetParent(Application.dataPath).FullName).FullName;
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            return Path.Combine(projectRoot, "reports", "save-refactor", "S06D2B1L1D", "ordered-query-" + stamp);
        }

        static string L1DQueryHash(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", string.Empty);
        }

        static void L1DQuerySourceHashes(Trace trace)
        {
            string scripts = Path.Combine(Application.dataPath, "DragLab", "Scripts");
            foreach (string relative in new[]
            {
                "Domain/PartCart.cs", "Domain/CartApplyContracts.cs", "Domain/CartApplyResult.cs",
                "Domain/OrderedCartQueryProjection.cs", "Domain/CartApplyState.cs", "Domain/CartReservations.cs",
                "Domain/Valuation.cs", "Runtime/LegacyCartQueryReference.cs",
                "Runtime/LegacyCartQueryValuationReference.cs", "Runtime/LegacyCartQueryBusinessReference.cs",
                "Runtime/OrderedCartQueryChecks.cs"
            })
            {
                string path = Path.Combine(scripts, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path))
                {
                    trace.Assert(false, "required query/source hash path is available / " + relative);
                    trace.Add("SOURCE_HASH|OPEN|" + relative);
                    continue;
                }
                using (var sha = SHA256.Create())
                    trace.Add("SOURCE_HASH|" + relative + "|" + BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", string.Empty));
            }
        }

        // Root-owned descriptive Editor measurements. Fixture preparation and
        // independent source checks are outside each measured interval.
        static void L1DQueryClockBoundaryChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, 20261113u);
            var car = source.cars.Find(value => value.instanceId == carId);
            var offer = FindOffer(source, car, PartCategory.HeadIntake, false);
            trace.Assert(offer != null, "clock cases use an actual authored compatible offer");
            if (offer == null) return;
            foreach (var purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
            foreach (string kind in new[] { "supplied", "provided", "trusted", "missing", "throwing", "earlier-empty" })
            {
                string label = "clock-" + kind + "/" + purpose;
                var rows = kind == "earlier-empty" ? Array.Empty<PartCartLine>() : new[] {
                    new PartCartLine { action = CartAction.NewSet, definitionId = offer.id, quantity = 1 } };
                var fixture = C0BuildFixture(source, carId, rows, C0CatalogShape.Warm);
                int calls = 0, expectedCalls = 0;
                long observedProviderTicks = 0;
                Func<long> provider = () => {
                    calls++;
                    if (kind == "trusted") return observedProviderTicks = PartCart.CaptureQueryDefaultNowTicks();
                    if (kind == "throwing") throw new InvalidOperationException("L1D clock fixture failure.");
                    return CartPreviewCharacterizationFixtures.FixedNowTicks;
                };
                Func<long> referenceProvider = () => {
                    expectedCalls++;
                    if (kind == "throwing") throw new InvalidOperationException("L1D clock fixture failure.");
                    return CartPreviewCharacterizationFixtures.FixedNowTicks;
                };
                long ticks = kind == "supplied" ? CartPreviewCharacterizationFixtures.FixedNowTicks : 0;
                var clock = new CartQueryClockInput(ticks, kind == "missing" ? null : provider);
                var input = CartQueryInput.Capture(fixture.LiveRows);
                string before = SourceSnapshot(fixture.Live), catalogBefore = CatalogSnapshot(fixture.Live);
                string indicesBefore = C0CatalogIndexSnapshot(fixture.Live.catalog);
                string marketBefore = C0MarketIndexSnapshot(fixture.Live);
                var references = C0ProfileReferences(fixture.Live);
                string requestBefore = TypedCanonical(input, new System.Collections.Generic.Dictionary<string, string>());
                var actual = L1DQueryInvoke(fixture.Live, carId, input, L1DQueryEmptyReservations(),
                    purpose, CartQueryOutputRequest.None, ValuationPolicy.Defaults(), clock, false, false,
                    trace, label);
                long referenceTicks = kind == "trusted" ? observedProviderTicks : ticks;
                var expected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(
                    fixture.Frozen, carId, fixture.FrozenRows, ValuationPolicy.Defaults(), referenceTicks,
                    false, false, referenceProvider));
                var total = actual?.TotalResult;
                bool reached = actual != null && actual.RequestError == null && total != null;
                trace.Assert(reached, label + " reaches a mode-local result, not an API error");
                if (!reached) continue;
                bool correct;
                if (kind == "missing")
                {
                    // The typed API deliberately refuses an implicit global clock.
                    // A supplied reference provider independently proves this point is reached.
                    correct = expected.Error == null && expectedCalls == 1 && calls == 0 && !total.Success &&
                        total.ErrorType == "MissingCapturedTime" &&
                        total.ErrorMessage == "No captured time or default-time provider was supplied." &&
                        total.ErrorParameterName == null && total.ErrorStage == CartQueryErrorStage.TotalDefaultTime &&
                        total.ErrorIndex == -1;
                }
                else if (expected.Error != null)
                {
                    correct = !total.Success && total.ErrorType == expected.Error.GetType().FullName &&
                        total.ErrorMessage == expected.Error.Message &&
                        total.ErrorParameterName == (expected.Error as ArgumentException)?.ParamName &&
                        total.ErrorIndex == -1 && total.ErrorStage == (kind == "throwing"
                            ? CartQueryErrorStage.TotalDefaultTime : CartQueryErrorStage.TotalSetup) &&
                        calls == expectedCalls && calls == (kind == "throwing" ? 1 : 0);
                }
                else
                {
                    correct = total.Success && total.HasTotal && total.Total == (int)expected.Value &&
                        total.HasEffectiveNowTicks &&
                        total.EffectiveNowTicks > 0 && total.EffectiveNowTicks == (kind == "trusted"
                            ? observedProviderTicks : CartPreviewCharacterizationFixtures.FixedNowTicks) &&
                        total.ClockReadProvenance == (kind == "supplied"
                            ? CartQueryClockReadProvenance.SuppliedNonzero : CartQueryClockReadProvenance.CallerProvider) &&
                        calls == (kind == "supplied" ? 0 : 1) &&
                        expectedCalls == (kind == "supplied" || kind == "trusted" ? 0 : 1);
                }
                trace.Assert(correct, label + " preserves the exact reached clock point/call count/value/error / reference=" +
                    expected.Text + ";providerCalls=" + calls + ";referenceCalls=" + expectedCalls);
                if (!total.Success)
                    trace.Assert(!total.HasTotal && !total.HasEffectiveNowTicks && !total.HasCashRead &&
                        !total.HasSaleValuation && total.ClockReadProvenance == CartQueryClockReadProvenance.Unread &&
                        total.SaleRows == null && total.PurchaseRows == null && total.BlockChecks == null &&
                        total.SupplyDeltas == null && total.MoveState == null && total.ReadProvenance == null,
                        label + " failed Total exposes no partial numeric/clock/effect/graph outputs");
                if (purpose == CartQueryPurpose.Combined)
                    trace.Assert(actual.FeeResult != null && actual.FeeResult.Success &&
                        actual.PhysicalResult != null && actual.PhysicalResult.Success,
                        label + " Combined still evaluates independent Fee and Physical siblings");
                else trace.Assert(actual.FeeResult == null && actual.PhysicalResult == null,
                    label + " TotalOnly exposes no sibling result");
                trace.Assert(before == SourceSnapshot(fixture.Live) && catalogBefore == CatalogSnapshot(fixture.Live) &&
                    indicesBefore == C0CatalogIndexSnapshot(fixture.Live.catalog) &&
                    marketBefore == C0MarketIndexSnapshot(fixture.Live) &&
                    C0SameReferences(references, C0ProfileReferences(fixture.Live)) &&
                    requestBefore == TypedCanonical(input, new System.Collections.Generic.Dictionary<string, string>()) &&
                    ReferenceEquals(clock.CaptureDefaultNowAtLegacyPoint, kind == "missing" ? null : provider),
                    label + " preserves source/reference/index/input/provider ownership");
            }
        }


        static void L1DQueryPerformanceMeasurements(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261112u);
            var car = owner.cars.Find(value => value.instanceId == carId);
            var definition = FindOffer(owner, car, PartCategory.HeadIntake, false);
            trace.Assert(definition != null, "performance fixture uses an actual authored compatible offer");
            if (definition == null) return;
            string spare = PartOperations.Buy(owner, owner.catalog, carId, definition.id, false);
            var purchase = CartQueryInput.Capture(new[] { new PartCartLine {
                action = CartAction.NewSet, definitionId = definition.id, quantity = 1 } });
            var sale = CartQueryInput.Capture(new[] { new PartCartLine {
                action = CartAction.SellPart, assetId = spare, quantity = 1 } });
            var move = CartQueryInput.Capture(new[] { new PartCartLine {
                action = CartAction.Move, assetId = spare, quantity = 1,
                destination = InventoryKind.Storage, destinationId = SharedInventory.Garage } });
            var context = L1DQueryEmptyReservations();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            var policy = ValuationPolicy.Defaults();
            var outputs = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true);
            var probe = new CartQueryOutputRequest(new[] { carId }, includeProposed: true, runUnassistedProbe: true);
            trace.Add("PERFORMANCE_FIXTURE|stockRows=" + owner.inventory.market.parts.Count +
                "|authoredDefinitions=" + owner.catalog.parts.Count + "|particularCar=" + car.vehicleId);
            string before = SourceSnapshot(owner), catalogBefore = CatalogSnapshot(owner);
            string indexBefore = C0CatalogIndexSnapshot(owner.catalog), marketBefore = C0MarketIndexSnapshot(owner);
            var references = C0ProfileReferences(owner);
            var rng = UnityEngine.Random.state;
            CartQueryResult last = null;
            foreach (CartQueryPurpose purpose in Enum.GetValues(typeof(CartQueryPurpose)))
            {
                var output = purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.FeeOnly
                    ? CartQueryOutputRequest.None : outputs;
                bool blocks = purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined;
                L1DQueryPerformanceSeries(trace, purpose.ToString(), () => last = OrderedCartQueryProjection.Evaluate(
                    owner, carId, purchase, context, purpose, output, policy, clock, blocks, false));
                trace.Assert(last != null && last.RequestError == null &&
                    (last.TotalResult == null || last.TotalResult.Success) &&
                    (last.FeeResult == null || last.FeeResult.Success) &&
                    (last.PhysicalResult == null || last.PhysicalResult.Success),
                    "performance series reached successful actual mode / " + purpose);
            }
            L1DQueryPerformanceSeries(trace, "TotalOnly/sale-validation", () =>
                OrderedCartQueryProjection.Evaluate(owner, carId, sale, context, CartQueryPurpose.TotalOnly,
                    CartQueryOutputRequest.None, policy, clock, false, false));
            L1DQueryPerformanceSeries(trace, "TotalOnly/Move-scratch", () =>
                OrderedCartQueryProjection.Evaluate(owner, carId, move, context, CartQueryPurpose.TotalOnly,
                    CartQueryOutputRequest.None, policy, clock, false, false));
            L1DQueryPerformanceSeries(trace, "PhysicalOnly/unassisted-probe", () =>
                OrderedCartQueryProjection.Evaluate(owner, carId, purchase, context, CartQueryPurpose.PhysicalOnly,
                    probe, policy, clock, false, false));
            if (last?.TotalResult != null && last.FeeResult != null && last.PhysicalResult != null)
            {
                var total = last.TotalResult; var fee = last.FeeResult; var physical = last.PhysicalResult;
                L1DQueryPerformanceSeries(trace, "DTO/TotalResult-owned-array-copy", () =>
                    new CartQueryTotalResult(total: total.Total, effectiveNowTicks: total.EffectiveNowTicks,
                        clockReadProvenance: total.ClockReadProvenance, hasCashRead: total.HasCashRead,
                        sales: total.SaleRows, purchases: total.PurchaseRows, blocks: total.BlockChecks,
                        supply: total.SupplyDeltas, moveState: total.MoveState, dependencies: total.ReadProvenance));
                L1DQueryPerformanceSeries(trace, "DTO/FeeResult-owned-array-copy", () =>
                    new CartQueryFeeResult(deliveryFee: fee.DeliveryFee, rows: fee.Rows,
                        supply: fee.SupplyDeltas, dependencies: fee.ReadProvenance));
                L1DQueryPerformanceSeries(trace, "DTO/PhysicalResult-owned-array-copy", () =>
                    new CartQueryPhysicalResult(applyResult: physical.ApplyResult, current: physical.Current,
                        proposed: physical.Proposed, dependencies: physical.ReadProvenance));
            }
            trace.Assert(before == SourceSnapshot(owner) && catalogBefore == CatalogSnapshot(owner) &&
                indexBefore == C0CatalogIndexSnapshot(owner.catalog) && marketBefore == C0MarketIndexSnapshot(owner) &&
                C0SameReferences(references, C0ProfileReferences(owner)) && rng.Equals(UnityEngine.Random.state),
                "all descriptive performance series preserve exact source values, references, indexes and Unity RNG");
            trace.Add("PERFORMANCE_SCOPE|Editor same-thread descriptive samples; fixture setup and source checks excluded; no native/device/frame-budget acceptance");
        }

        static void L1DQueryPerformanceSeries(Trace trace, string label, Func<object> action)
        {
            Debug.Log("S06D2B1L1D|benchmark-begin|" + label);
            GC.KeepAlive(action());
            long calibrationBefore = GC.GetAllocatedBytesForCurrentThread();
            var calibration = new byte[65536];
            long calibrationDelta = GC.GetAllocatedBytesForCurrentThread() - calibrationBefore;
            GC.KeepAlive(calibration);
            bool allocationCounterSupported = calibrationDelta >= calibration.Length;
            const int count = 7;
            var elapsed = new double[count]; var allocated = new long[count];
            var watch = new System.Diagnostics.Stopwatch();
            bool successfulQueries = true;
            for (int index = 0; index < count; index++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                object value = action();
                watch.Stop();
                allocated[index] = GC.GetAllocatedBytesForCurrentThread() - before;
                elapsed[index] = watch.Elapsed.TotalMilliseconds;
                if (value is CartQueryResult query)
                    successfulQueries &= query.RequestError == null &&
                        (query.TotalResult == null || query.TotalResult.Success) &&
                        (query.FeeResult == null || query.FeeResult.Success) &&
                        (query.PhysicalResult == null || query.PhysicalResult.Success);
                GC.KeepAlive(value);
            }
            Array.Sort(elapsed); Array.Sort(allocated);
            trace.Add("PERFORMANCE|" + label + "|warmup=1|samples=" + count +
                "|medianMs=" + elapsed[count / 2].ToString("F6", CultureInfo.InvariantCulture) +
                "|maxMs=" + elapsed[count - 1].ToString("F6", CultureInfo.InvariantCulture) +
                "|medianAllocatedBytes=" + (allocationCounterSupported
                    ? allocated[count / 2].ToString(CultureInfo.InvariantCulture) : "NA-counter-calibration-failed") +
                "|allocationCalibrationDelta=" + calibrationDelta.ToString(CultureInfo.InvariantCulture));
            trace.Assert(successfulQueries, "performance samples reached successful query results / " + label);
            Debug.Log("S06D2B1L1D|benchmark-complete|" + label + "|samples=" + count +
                "|maxMs=" + elapsed[count - 1].ToString("F6", CultureInfo.InvariantCulture));
        }

        static void L1DQueryPreflightSourceOrder(Trace trace)
        {
            string path = Path.Combine(Application.dataPath, "DragLab", "Scripts", "Domain", "OrderedCartQueryProjection.cs");
            string source = File.ReadAllText(path, new UTF8Encoding(false));
            int guard = source.IndexOf("var requestError = ValidateRequest(input, reservations, purpose, output, validateBlocks,", StringComparison.Ordinal);
            int scope = source.IndexOf("using (var scope = new CartQueryOperationScope(", StringComparison.Ordinal);
            bool order = guard >= 0 && scope > guard;
            trace.Assert(order, "source preflight places all request guards before any query operation scope / guard=" + guard + ";scope=" + scope);
            trace.Add("PREFLIGHT_SOURCE_ORDER|guard=" + guard.ToString(CultureInfo.InvariantCulture) +
                "|scope=" + scope.ToString(CultureInfo.InvariantCulture) + "|valid=" + order);
        }

        static ReservedBuildContext L1DQueryEmptyReservations() =>
            ReservedBuildContext.FromImportedResults(Array.Empty<ReservedBuildImportResult>());

        // Each bit is a materialized input perturbation, not a claim that every
        // combination is jointly active. The expected first guard is derived
        // independently in the documented API order for every request.
        static void L1DQueryRequestMaskMatrix(Trace trace)
        {
            foreach (CartQueryPurpose basePurpose in new[]
                { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly, CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
            {
                for (int mask = 0; mask < 128; mask++)
                {
                    CartQueryPurpose purpose = (mask & 1) != 0 ? (CartQueryPurpose)999 : basePurpose;
                    CartQueryInput input = (mask & 2) != 0 ? null : CartQueryInput.Capture(Array.Empty<PartCartLine>());
                    CartQueryOutputRequest output = (mask & 4) != 0 ? null :
                        (mask & 8) != 0 && (basePurpose == CartQueryPurpose.TotalOnly || basePurpose == CartQueryPurpose.FeeOnly)
                            ? new CartQueryOutputRequest(new[] { "not-a-query-target" }, includeCurrent: true)
                            : CartQueryOutputRequest.None;
                    bool validateBlocks = (mask & 16) != 0;
                    bool includeOwnerReservation = (mask & 32) != 0;
                    ReservedBuildContext reservations = (mask & 64) != 0 ? null : L1DQueryEmptyReservations();
                    int clockCalls = 0;
                    var clock = new CartQueryClockInput(0, () => { clockCalls++; return CartPreviewCharacterizationFixtures.FixedNowTicks; });

                    string expectedType, expectedMessage, expectedParameter;
                    bool expectedRequestError = L1DQueryFirstGuard(purpose, input, output, validateBlocks,
                        includeOwnerReservation, reservations, out expectedType, out expectedMessage, out expectedParameter);
                    string label = "request-mask|base=" + basePurpose + "|mask=" + mask.ToString("D3", CultureInfo.InvariantCulture);
                    long scopesBefore = CartQueryOperationScope.ScopesOpenedForChecks;
                    long ownerReadsBefore = CartQueryOperationScope.OwnerReadsForChecks;
                    long catalogRequestsBefore = CartQueryOperationScope.CatalogRequestsForChecks;
                    long catalogResolutionsBefore = CartQueryOperationScope.CatalogResolutionsForChecks;
                    var result = L1DQueryInvoke(null, "l1d-null-owner", input, reservations, purpose, output, null, clock,
                        validateBlocks, includeOwnerReservation, trace, label);
                    if (result == null) continue;
                    long scopeDelta = CartQueryOperationScope.ScopesOpenedForChecks - scopesBefore;
                    long ownerReadDelta = CartQueryOperationScope.OwnerReadsForChecks - ownerReadsBefore;
                    long catalogRequestDelta = CartQueryOperationScope.CatalogRequestsForChecks - catalogRequestsBefore;
                    long catalogResolutionDelta = CartQueryOperationScope.CatalogResolutionsForChecks - catalogResolutionsBefore;

                    bool errorMatches = expectedRequestError
                        ? result.RequestError != null && result.RequestError.Stage == CartQueryErrorStage.ApiRequest &&
                            result.RequestError.ErrorIndex == -1 && result.RequestError.ErrorType == expectedType &&
                            result.RequestError.ErrorMessage == expectedMessage && result.RequestError.ErrorParameterName == expectedParameter
                        : result.RequestError == null;
                    trace.Assert(errorMatches, label + " / exact independently derived first guard / expected=" +
                        (expectedRequestError ? expectedType + "(" + expectedParameter + ")" : "valid request") +
                        ";actual=" + (result.RequestError == null ? "none" : result.RequestError.ErrorType + "(" +
                        result.RequestError.ErrorParameterName + ") at " + result.RequestError.Stage + "/" + result.RequestError.ErrorIndex));

                    bool slots = expectedRequestError
                        ? result.TotalResult == null && result.FeeResult == null && result.PhysicalResult == null
                        : L1DQueryPurposeSlots(result, purpose);
                    trace.Assert(slots, label + " / request rejection has absent mode slots; valid requests retain only requested purpose slots");
                    trace.Assert(clockCalls == 0, label + " / request validation never invokes caller clock / calls=" + clockCalls);
                    if (expectedRequestError)
                    {
                        trace.Assert(result.RequestError != null && result.RequestError.Stage == CartQueryErrorStage.ApiRequest,
                            label + " / zero-owner request guard is resolved before null owner can be observed");
                        trace.Assert(scopeDelta == 0 && ownerReadDelta == 0 && catalogRequestDelta == 0 && catalogResolutionDelta == 0,
                            label + " / rejected API request performs zero operation-scope, owner or catalog accesses / scopes=" + scopeDelta +
                            ";ownerReads=" + ownerReadDelta + ";catalogRequests=" + catalogRequestDelta +
                            ";catalogResolutions=" + catalogResolutionDelta);
                    }
                    else
                    {
                        trace.Assert(result.RequestError == null, label + " / valid request enters mode-local result path without converting mode errors to API errors");
                        bool nativeSetup = L1DQueryNullOwnerSetupErrors(result, purpose);
                        trace.Assert(nativeSetup && scopeDelta == 1 && ownerReadDelta > 0 &&
                            catalogRequestDelta == 0 && catalogResolutionDelta == 0,
                            label + " / API-valid null-owner request reaches exact mode setup NRE in one scope before catalog request / " +
                            "modeErrors=" + nativeSetup + ";scopes=" + scopeDelta + ";ownerReads=" + ownerReadDelta +
                            ";catalogRequests=" + catalogRequestDelta + ";catalogResolutions=" + catalogResolutionDelta);
                    }

                    trace.Add("REQUEST_MASK|" + basePurpose + "|" + mask.ToString("D3", CultureInfo.InvariantCulture) +
                        "|first=" + (expectedRequestError ? expectedParameter ?? "purpose" : "none") +
                        "|switches=" + ((mask & 1) != 0 ? "purpose," : string.Empty) + ((mask & 2) != 0 ? "input," : string.Empty) +
                        ((mask & 4) != 0 ? "output-null," : string.Empty) + ((mask & 8) != 0 ? "output-incompatible," : string.Empty) +
                        ((mask & 16) != 0 ? "validateBlocks," : string.Empty) + ((mask & 32) != 0 ? "includeOwnerReservation," : string.Empty) +
                        ((mask & 64) != 0 ? "reservations-null" : string.Empty) +
                        "|scope=" + scopeDelta + ";ownerReads=" + ownerReadDelta + ";catalogRequests=" + catalogRequestDelta +
                        ";catalogResolutions=" + catalogResolutionDelta + "|outputSwitch=" + ((mask & 8) != 0 &&
                            (basePurpose == CartQueryPurpose.PhysicalOnly || basePurpose == CartQueryPurpose.Combined)
                            ? "INAPPLICABLE-valid-output-request" : "materialized"));
                }
            }
            trace.Add("REQUEST_ACCESS_SCOPE|apiRejects=zeroScope,owner,catalog,clock|apiValidNullOwner=modeSetupNre,oneScope,noCatalog|ownerReadCount=nonzeroOnly|reservedContext=static-typed-preflight-closure");
        }

        static bool L1DQueryNullOwnerSetupErrors(CartQueryResult result, CartQueryPurpose purpose)
        {
            var emptyRows = Array.Empty<PartCartLine>();
            var totalExpected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(null, null,
                emptyRows, ValuationPolicy.Defaults(), CartPreviewCharacterizationFixtures.FixedNowTicks,
                true, false, null)).Error;
            var feeExpected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.DeliveryFee(null, null,
                emptyRows)).Error;
            var physicalExpected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.Preview(null, null,
                emptyRows)).Error;
            bool Matches(CartQueryModeResult mode, CartQueryErrorStage stage, Exception expected) =>
                expected != null && mode != null && !mode.Success && mode.ErrorStage == stage &&
                mode.ErrorType == expected.GetType().FullName && mode.ErrorMessage == expected.Message &&
                mode.ErrorParameterName == (expected as ArgumentException)?.ParamName && mode.ErrorIndex == -1;
            if (purpose == CartQueryPurpose.TotalOnly)
                return Matches(result.TotalResult, CartQueryErrorStage.TotalSetup, totalExpected);
            if (purpose == CartQueryPurpose.FeeOnly)
                return Matches(result.FeeResult, CartQueryErrorStage.FeeSetup, feeExpected);
            if (purpose == CartQueryPurpose.PhysicalOnly)
                return Matches(result.PhysicalResult, CartQueryErrorStage.PhysicalSetup, physicalExpected);
            return purpose == CartQueryPurpose.Combined &&
                Matches(result.TotalResult, CartQueryErrorStage.TotalSetup, totalExpected) &&
                Matches(result.FeeResult, CartQueryErrorStage.FeeSetup, feeExpected) &&
                Matches(result.PhysicalResult, CartQueryErrorStage.PhysicalSetup, physicalExpected);
        }

        static bool L1DQueryFirstGuard(CartQueryPurpose purpose, CartQueryInput input, CartQueryOutputRequest output,
            bool validateBlocks, bool includeOwnerReservation, ReservedBuildContext reservations,
            out string type, out string message, out string parameter)
        {
            Exception error = null;
            if (!Enum.IsDefined(typeof(CartQueryPurpose), purpose)) error = new ArgumentOutOfRangeException("purpose");
            else if (input == null) error = new ArgumentNullException("input");
            else if (output == null) error = new ArgumentNullException("output");
            else if ((purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.FeeOnly) && !output.IsCanonicalNone)
                error = new ArgumentException("Output request is not supported for query purpose.", "output");
            else if (validateBlocks && purpose != CartQueryPurpose.TotalOnly && purpose != CartQueryPurpose.Combined)
                error = new ArgumentException("validateBlocks is only available for TotalOnly or Combined.", "validateBlocks");
            else if (includeOwnerReservation && purpose != CartQueryPurpose.TotalOnly && purpose != CartQueryPurpose.Combined)
                error = new ArgumentException("includeOwnerReservation is only available for TotalOnly or Combined.", "includeOwnerReservation");
            else if (reservations == null) error = new ArgumentNullException("reservations");
            type = error?.GetType().FullName;
            message = error?.Message;
            parameter = (error as ArgumentException)?.ParamName;
            return error != null;
        }

        static bool L1DQueryPurposeSlots(CartQueryResult result, CartQueryPurpose purpose)
        {
            if (purpose == CartQueryPurpose.TotalOnly)
                return result.TotalResult != null && result.FeeResult == null && result.PhysicalResult == null;
            if (purpose == CartQueryPurpose.FeeOnly)
                return result.TotalResult == null && result.FeeResult != null && result.PhysicalResult == null;
            if (purpose == CartQueryPurpose.PhysicalOnly)
                return result.TotalResult == null && result.FeeResult == null && result.PhysicalResult != null;
            return result.TotalResult != null && result.FeeResult != null && result.PhysicalResult != null;
        }

        static void L1DQueryCapturedNullSourceChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261114u);
            var input = CartQueryInput.Capture(null);
            var context = L1DQueryEmptyReservations();
            var policy = ValuationPolicy.Defaults();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            string sourceBefore = SourceSnapshot(owner);
            object[] refsBefore = C0ProfileReferences(owner);
            var randomBefore = UnityEngine.Random.state;
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
            {
                var result = L1DQueryInvoke(owner, carId, input, context, purpose, CartQueryOutputRequest.None,
                    policy, clock, purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined,
                    false, trace, "captured-null-source/" + purpose);
                if (result == null) continue;
                bool total = true, fee = true, physical = true;
                if (purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined)
                {
                    var frozen = CartPreviewLiteralTestClone.Copy(owner);
                    var expected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(frozen,
                        carId, null, policy, CartPreviewCharacterizationFixtures.FixedNowTicks, true, false, null));
                    total = L1DQueryModeErrorMatches(result.TotalResult, expected.Error,
                        CartQueryErrorStage.TotalSetup, -1);
                    trace.Assert(total, "captured-null source Total error exactly matches frozen legacy source traversal / " + expected.Text +
                        ";typed=" + L1DDescribeMode(result.TotalResult));
                }
                if (purpose == CartQueryPurpose.FeeOnly || purpose == CartQueryPurpose.Combined)
                {
                    var frozen = CartPreviewLiteralTestClone.Copy(owner);
                    var expected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.DeliveryFee(frozen, carId, null));
                    fee = L1DQueryModeErrorMatches(result.FeeResult, expected.Error, CartQueryErrorStage.FeeRow, -1);
                    trace.Assert(fee, "captured-null source Fee error exactly matches frozen legacy source traversal / " + expected.Text +
                        ";typed=" + L1DDescribeMode(result.FeeResult));
                }
                if (purpose == CartQueryPurpose.PhysicalOnly || purpose == CartQueryPurpose.Combined)
                {
                    var frozen = CartPreviewLiteralTestClone.Copy(owner);
                    var frozenCar = frozen.cars.Find(value => value != null && value.instanceId == carId);
                    var expected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.Preview(frozen, frozenCar, null));
                    physical = L1DQueryModeErrorMatches(result.PhysicalResult, expected.Error,
                        CartQueryErrorStage.PhysicalSetup, -1);
                    trace.Assert(physical, "captured-null source Physical error exactly matches frozen legacy source traversal / " + expected.Text +
                        ";typed=" + L1DDescribeMode(result.PhysicalResult));
                }
                trace.Assert(result.RequestError == null && L1DQueryPurposeSlots(result, purpose) && total && fee && physical,
                    "captured-null source retains valid request and requested purpose slots / " + purpose);
            }
            trace.Assert(input.SourceWasNull && sourceBefore == SourceSnapshot(owner) &&
                C0SameReferences(refsBefore, C0ProfileReferences(owner)) && randomBefore.Equals(UnityEngine.Random.state),
                "captured-null source probes preserve input owner graph and Unity RNG");
        }

        static bool L1DQueryModeErrorMatches(CartQueryModeResult actual, Exception expected,
            CartQueryErrorStage stage, int index)
        {
            return expected != null && actual != null && !actual.Success && actual.ErrorStage == stage &&
                actual.ErrorType == expected.GetType().FullName && actual.ErrorMessage == expected.Message &&
                actual.ErrorParameterName == (expected as ArgumentException)?.ParamName && actual.ErrorIndex == index;
        }

        static string L1DDescribeMode(CartQueryModeResult value) => value == null ? "null" :
            value.Success ? "success" : value.ErrorType + ":" + value.ErrorMessage + "(" + value.ErrorParameterName + ")@" +
            value.ErrorStage + "/" + value.ErrorIndex;

        static void L1DQueryHistoricPreviewPurityReplay(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, CartQueryReferenceSeed + 4u);
            var car = source.cars.Find(item => item != null && item.instanceId == carId);
            var set = car == null ? null : FindOffer(source, car, PartCategory.HeadIntake, false);
            if (set == null)
            {
                trace.Add("OPEN|historic-purity-replay|actual authored HeadIntake offer unavailable");
                trace.Assert(false, "historic purity replay fixture has actual authored HeadIntake offer");
                return;
            }

            string[] required =
            {
                "preview-profile-new-set-two", "preview-profile-source-usingCartReservation-False",
                "preview-profile-source-usingCartReservation-True", "preview-profile-empty",
                "preview-profile-exact-active-reservation", "preview-profile-null-enumerable",
                "preview-inspection-new-set-two", "preview-inspection-exact-active-reservation",
                "preview-inspection-empty", "preview-profile-q99-express-capable",
                "preview-inspection-null-enumerable", "preview-profile-enumerator-fails-after-one-row",
                "preview-enumerator-fails-after-one-row", "preview-profile-used-real-part",
                "preview-profile-used-real-unit", "preview-profile-real-part-move-to-storage",
                "preview-inspection-real-part-move-to-storage", "preview-profile-partial-first-row-before-invalid-action",
                "preview-partial-first-row-before-invalid-action", "preview-profile-skips-sale-with-actual-asset",
                "preview-profile-mixed-new-set-then-real-move", "preview-profile-real-tire-new-set-and-unit-install",
                "preview-inspection-real-tire-new-set-and-unit-install", "preview-profile-real-used-tire-unit",
                "preview-profile-real-used-tire-part", "preview-profile-real-wheel-new-set-and-unit-install",
                "preview-inspection-real-wheel-new-set-and-unit-install", "preview-profile-real-used-wheel-unit",
                "preview-profile-real-used-wheel-part"
            };
            var wanted = new HashSet<string>(required, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // Replay immediately so each case sees precisely the historical state of the
            // shared disposable fixture before the next owned asset or stock row is added.
            void Replay(string id, PartCartLine[] rows, bool exactReservation = false,
                bool inspection = false, bool throwOnCaptureAfterOne = false, bool? reservationFlag = null)
            {
                bool unique = seen.Add(id) && wanted.Contains(id);
                trace.Assert(unique, "historic purity case label is unique and expected / " + id);
                if (!unique) return;
                var owner = CartPreviewLiteralTestClone.Copy(source);
                owner.catalog = C0NewIndependentCatalog(source.catalog, C0CatalogShape.Warm);
                var inputRows = CopyRows(rows);
                if (reservationFlag.HasValue)
                    owner.inventory.usingCartReservation = reservationFlag.Value;
                if (exactReservation)
                    CartQueryPrepareReservation(owner, carId, inputRows, "exact");

                IEnumerable<PartCartLine> captureSource = inputRows;
                if (throwOnCaptureAfterOne)
                    captureSource = new CartQueryCountingRows(inputRows, 1, id + "-enumerator");
                CartQueryInput input = CartQueryInput.Capture(captureSource);
                var output = inspection
                    ? new CartQueryOutputRequest(new[] { carId }, includeProposed: true)
                    : CartQueryOutputRequest.None;
                var reservations = L1DQueryEmptyReservations();
                var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
                string ownerBefore = SourceSnapshot(owner);
                string catalogBefore = CatalogSnapshot(owner);
                string marketBefore = C0MarketIndexSnapshot(owner);
                string catalogIndexBefore = C0CatalogIndexSnapshot(owner.catalog);
                var referencesBefore = L1DCollectSourceObjectGraphReferences(owner);
                string rowsBefore = RowsSnapshot(inputRows);
                string inputBefore = TypedCanonical(input, new Dictionary<string, string>());
                string outputBefore = TypedCanonical(output, new Dictionary<string, string>());
                string reservationsBefore = TypedCanonical(reservations, new Dictionary<string, string>());
                var randomBefore = UnityEngine.Random.state;
                var actual = L1DQueryInvoke(owner, carId, input, reservations, CartQueryPurpose.PhysicalOnly,
                    output, ValuationPolicy.Defaults(), clock, false, false, trace, "historic-purity/" + id);
                var physical = actual?.PhysicalResult;
                bool stateStable = ownerBefore == SourceSnapshot(owner) &&
                    catalogBefore == CatalogSnapshot(owner) && marketBefore == C0MarketIndexSnapshot(owner) &&
                    catalogIndexBefore == C0CatalogIndexSnapshot(owner.catalog) &&
                    referencesBefore.SetEquals(L1DCollectSourceObjectGraphReferences(owner)) &&
                    rowsBefore == RowsSnapshot(inputRows) &&
                    inputBefore == TypedCanonical(input, new Dictionary<string, string>()) &&
                    outputBefore == TypedCanonical(output, new Dictionary<string, string>()) &&
                    reservationsBefore == TypedCanonical(reservations, new Dictionary<string, string>()) &&
                    randomBefore.Equals(UnityEngine.Random.state);
                bool reached = actual != null && actual.RequestError == null && physical != null;
                bool failureHasNoPartialOutputs = physical != null && !physical.Success &&
                    physical.Current == null && physical.Proposed == null;
                bool invalidAction = id.Contains("invalid-action", StringComparison.Ordinal);
                bool expectedFailure = rows == null
                    ? physical?.ErrorStage == CartQueryErrorStage.PhysicalSetup && physical.ErrorIndex == -1 &&
                        physical.ErrorType == typeof(ArgumentNullException).FullName && physical.ErrorParameterName == "source"
                    : throwOnCaptureAfterOne
                        ? physical?.ErrorStage == CartQueryErrorStage.PhysicalRow && physical.ErrorIndex == 1 &&
                            physical.ErrorType == typeof(InvalidOperationException).FullName && physical.ErrorMessage == id + "-enumerator"
                        : invalidAction && physical?.ErrorStage == CartQueryErrorStage.PhysicalRow && physical.ErrorIndex == 1 &&
                            physical.ErrorType == typeof(InvalidOperationException).FullName && physical.ErrorMessage == "Used stock unavailable or invalid.";
                bool successHasRequestedShape = physical != null && physical.Success &&
                    (inspection
                        ? physical.Current == null && physical.Proposed?.Length == 1
                        : physical.Current == null && physical.Proposed == null);
                trace.Assert(reached && stateStable, "historic candidate leaves all borrowed source values/references unchanged / " + id);
                if (rows == null || throwOnCaptureAfterOne ||
                    invalidAction)
                    trace.Assert(failureHasNoPartialOutputs && expectedFailure, "historic candidate failure has no partial physical outputs / " + id);
                else trace.Assert(successHasRequestedShape, "historic candidate reaches requested physical output shape / " + id);
                trace.Add("HISTORIC_PURITY_REPLAY|" + id + "|reached=" + reached +
                    "|sourceChangedPaths=" + (stateStable ? 0 : -1) + "|referenceChangedPaths=" + (stateStable ? 0 : -1) +
                    "|jsonAndIdentity=checked-by-L1DQueryInvoke|inspection=" + inspection);
            }

            var newSet2 = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 2, install = false } };
            Replay("preview-profile-new-set-two", newSet2);
            Replay("preview-profile-source-usingCartReservation-False", newSet2, reservationFlag: false);
            Replay("preview-profile-source-usingCartReservation-True", newSet2, reservationFlag: true);
            Replay("preview-profile-empty", Array.Empty<PartCartLine>());
            Replay("preview-profile-exact-active-reservation", newSet2, exactReservation: true);
            Replay("preview-profile-null-enumerable", null);
            Replay("preview-inspection-new-set-two", newSet2, inspection: true);
            Replay("preview-inspection-exact-active-reservation", newSet2, exactReservation: true, inspection: true);
            Replay("preview-inspection-empty", Array.Empty<PartCartLine>(), inspection: true);

            // Preserve the historical actual q99 mixed local/express stock condition and cash top-up.
            var q99Definition = source.catalog.parts.Where(definition => definition != null && definition.price >= 0 &&
                    source.catalog.Fits(source.catalog.Spec(car.vehicleId), definition))
                .OrderBy(definition => definition.price).ThenBy(definition => definition.id, StringComparer.Ordinal)
                .FirstOrDefault(definition => source.inventory.market.parts.Any(stock => stock != null && stock.units > 0 &&
                    stock.units < 99 && stock.definitions != null && stock.definitions.Contains(definition.id)));
            if (q99Definition == null)
            {
                trace.Add("OPEN|preview-profile-q99-express-capable|no actual compatible authored mixed-stock offer");
                trace.Assert(false, "historical q99 purity fixture has real local and express stock");
            }
            else
            {
                var q99Rows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = q99Definition.id, quantity = 99 } };
                var q99Quote = new LegacyScopedSupplyReference.Ledger(source).Quote(q99Definition,
                    InventoryUnits.Count(source, car, q99Definition), q99Definition.price, 99);
                source.cash = Math.Max(source.cash, q99Quote.cost);
                bool q99Ready = q99Quote.localUnits > 0 && q99Quote.expressUnits > 0 && source.cash >= q99Quote.cost;
                trace.Assert(q99Ready, "historical q99 fixture retains actual mixed stock and explicit sufficient cash");
                if (q99Ready) Replay("preview-profile-q99-express-capable", q99Rows);
            }
            Replay("preview-inspection-null-enumerable", null, inspection: true);
            Replay("preview-profile-enumerator-fails-after-one-row", newSet2, throwOnCaptureAfterOne: true);
            Replay("preview-enumerator-fails-after-one-row", newSet2, inspection: true, throwOnCaptureAfterOne: true);

            uint usedPartSeed = CartQueryReferenceSeed ^ 0x9e3779b9u;
            DealerStock usedPart = CartQueryAddUsedPartForCategory(source, "l1d-query/apply-used-part",
                PartCategory.HeadIntake, ref usedPartSeed);
            if (usedPart?.part == null)
            {
                trace.Add("OPEN|preview-profile-used-real-part|actual authored dealer part unavailable");
                trace.Assert(false, "historic used-part purity fixture uses actual dealer part");
            }
            else
            {
                var rows = new[] { new PartCartLine { action = CartAction.BuyUsed, definitionId = usedPart.DefinitionId,
                    assetId = usedPart.Id, quantity = 1 } };
                Replay("preview-profile-used-real-part", rows);
            }

            uint unitSeed = CartQueryReferenceSeed ^ 0x85ebca6bu;
            var unitDefinition = source.catalog.parts.Where(definition => definition != null && definition.price >= 0 &&
                    definition.reputationRequired <= source.reputation && source.catalog.Fits(source.catalog.Spec(car.vehicleId), definition) &&
                    InventoryUnits.Roles(source, car, definition).Length > 0)
                .OrderBy(definition => definition.price).ThenBy(definition => definition.id, StringComparer.Ordinal).FirstOrDefault();
            string unitRole = unitDefinition == null ? null : InventoryUnits.Roles(source, car, unitDefinition)[0];
            DealerStock usedUnit = unitDefinition == null ? null :
                CartQueryAddUsedUnitForCategory(source, "l1d-query/apply-used-unit", unitDefinition.category, unitRole, ref unitSeed);
            if (usedUnit?.unit?.element == null)
            {
                trace.Add("OPEN|preview-profile-used-real-unit|actual authored dealer unit unavailable");
                trace.Assert(false, "historic used-unit purity fixture uses actual dealer unit");
            }
            else
            {
                var rows = new[] { new PartCartLine { action = CartAction.BuyUsed, definitionId = usedUnit.DefinitionId,
                    assetId = usedUnit.Id, role = usedUnit.unit.element.role, quantity = 1 } };
                Replay("preview-profile-used-real-unit", rows);
            }

            string moveId = PartOperations.Buy(source, source.catalog, carId, set.id, false);
            trace.Assert(!string.IsNullOrWhiteSpace(moveId) && source.parts.Any(item => item != null && item.instanceId == moveId),
                "historic Move and sale vectors use an actual owned authored part");
            if (string.IsNullOrWhiteSpace(moveId)) return;
            var moveRows = new[] { new PartCartLine { action = CartAction.Move, definitionId = set.id, assetId = moveId,
                quantity = 1, destination = InventoryKind.Storage, destinationId = SharedInventory.Storage } };
            Replay("preview-profile-real-part-move-to-storage", moveRows);
            Replay("preview-inspection-real-part-move-to-storage", moveRows, inspection: true);

            var failureRows = new[]
            {
                new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 },
                new PartCartLine { action = (CartAction)999, definitionId = set.id, quantity = 1 }
            };
            Replay("preview-profile-partial-first-row-before-invalid-action", failureRows);
            Replay("preview-partial-first-row-before-invalid-action", failureRows, inspection: true);
            Replay("preview-profile-skips-sale-with-actual-asset",
                new[] { new PartCartLine { action = CartAction.SellPart, definitionId = set.id, assetId = moveId, quantity = 1 } });
            var mixedRows = new[]
            {
                new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 },
                new PartCartLine { action = CartAction.Move, assetId = moveId, destination = InventoryKind.Storage,
                    destinationId = SharedInventory.Storage, quantity = 1 }
            };
            Replay("preview-profile-mixed-new-set-then-real-move", mixedRows);

            foreach (var category in new[] { PartCategory.Tires, PartCategory.Wheels })
            {
                string role = category == PartCategory.Tires ? "tire" : "wheel";
                var corner = FindOffer(source, car, category, false);
                var positions = corner == null ? Array.Empty<string>() : InventoryUnits.Positions(source, car, corner.id, role);
                if (corner != null && InventoryUnits.Roles(source, car, corner).Contains(role) && positions.Length > 0)
                {
                    var installRows = new[]
                    {
                        new PartCartLine { action = CartAction.NewSet, definitionId = corner.id, quantity = 1 },
                        new PartCartLine { action = CartAction.NewUnits, definitionId = corner.id, role = role,
                            quantity = 1, install = true, positions = new List<string> { positions[0] } }
                    };
                    Replay("preview-profile-real-" + role + "-new-set-and-unit-install", installRows);
                    Replay("preview-inspection-real-" + role + "-new-set-and-unit-install",
                        installRows, inspection: true);
                }
                else
                {
                    string id = "preview-profile-real-" + role + "-new-set-and-unit-install";
                    trace.Add("OPEN|" + id + "|actual authored stocked unit position unavailable");
                    trace.Assert(false, "historic " + role + " install purity fixture has authored position");
                }

                uint usedUnitSeed = CartQueryReferenceSeed ^ (category == PartCategory.Tires ? 0x51ed270bu : 0x165667c5u);
                DealerStock cornerUnit = CartQueryAddUsedUnitForCategory(source, "l1d-query/" + role + "-used",
                    category, role, ref usedUnitSeed);
                if (cornerUnit?.unit?.element != null)
                    Replay("preview-profile-real-used-" + role + "-unit",
                        new[] { new PartCartLine { action = CartAction.BuyUsed, definitionId = cornerUnit.DefinitionId,
                            assetId = cornerUnit.Id, role = role, quantity = 1 } });
                else
                {
                    string id = "preview-profile-real-used-" + role + "-unit";
                    trace.Add("OPEN|" + id + "|actual authored dealer unit unavailable");
                    trace.Assert(false, "historic " + role + " used-unit purity fixture is authored");
                }

                uint usedPackSeed = CartQueryReferenceSeed ^ (category == PartCategory.Tires ? 0x2c1b3c6du : 0x297a2d39u);
                DealerStock cornerPack = CartQueryAddUsedPartForCategory(source, "l1d-query/" + role + "-used-pack",
                    category, ref usedPackSeed);
                if (cornerPack?.part != null)
                    Replay("preview-profile-real-used-" + role + "-part",
                        new[] { new PartCartLine { action = CartAction.BuyUsed, definitionId = cornerPack.DefinitionId,
                            assetId = cornerPack.Id, quantity = 1 } });
                else
                {
                    string id = "preview-profile-real-used-" + role + "-part";
                    trace.Add("OPEN|" + id + "|actual authored dealer pack unavailable");
                    trace.Assert(false, "historic " + role + " used-pack purity fixture is authored");
                }
            }

            string[] missing = wanted.Except(seen).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            trace.Assert(seen.Count == 29 && missing.Length == 0, "historic purity replay did not omit labels / " + string.Join(",", missing));
            trace.Add("HISTORIC_PURITY_REPLAY|complete|expected=29|reached=" + seen.Count);
        }

        static CartQueryCheckOperation[] L1DRecordCandidateOperations(Action run)
        {
            var observed = new List<CartQueryCheckOperation>();
            CartQueryOperationScope.OperationsForChecks = observed;
            try { run(); }
            finally { CartQueryOperationScope.OperationsForChecks = null; }
            return observed.ToArray();
        }

        static void L1DQueryBranchLaziness(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out string carId, 20261120u);
            var car = source.cars.Single(value => value.instanceId == carId);
            var definition = FindOffer(source, car, PartCategory.HeadIntake, false);
            trace.Assert(definition != null, "lazy query fixtures use an actual authored stocked part");
            if (definition == null) return;
            string ownedId = PartOperations.Buy(source, source.catalog, carId, definition.id, false);
            string secondOwnedId = PartOperations.Buy(source, source.catalog, carId, definition.id, false);
            var purchase = new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, quantity = 1 };
            var sale = new PartCartLine { action = CartAction.SellPart, assetId = ownedId, quantity = 1 };
            var secondSale = new PartCartLine { action = CartAction.SellPart, assetId = secondOwnedId, quantity = 1 };
            var empty = Array.Empty<PartCartLine>();
            var none = CartQueryOutputRequest.None;
            var inspect = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true);
            var probe = new CartQueryOutputRequest(new[] { carId }, includeProposed: true, runUnassistedProbe: true);

            CartQueryResult Observe(string label, CartQueryPurpose purpose, PartCartLine[] rows,
                CartQueryOutputRequest output, bool noCatalogRead, params CartQueryCheckOperation[] expected)
            {
                long catalogBefore = CartQueryOperationScope.CatalogResolutionsForChecks;
                CartQueryResult actual = null;
                var events = L1DRecordCandidateOperations(() => actual = L1DQueryInvoke(source, carId,
                    CartQueryInput.Capture(rows), L1DQueryEmptyReservations(), purpose, output,
                    ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),
                    false, false, trace, label));
                long catalogReads = CartQueryOperationScope.CatalogResolutionsForChecks - catalogBefore;
                trace.Assert(actual != null && actual.RequestError == null &&
                    (actual.TotalResult?.Success ?? true) && (actual.FeeResult?.Success ?? true) &&
                    (actual.PhysicalResult?.Success ?? true) && events.SequenceEqual(expected) &&
                    (!noCatalogRead || catalogReads == 0),
                    label + " / exact reached operations and order / events=" + string.Join(",", events) +
                    ";catalogReads=" + catalogReads);
                return actual;
            }

            Observe("ordinary-total-lazy", CartQueryPurpose.TotalOnly, new[] { purchase }, none, false,
                CartQueryCheckOperation.Total);
            Observe("fee-selected-row-lazy", CartQueryPurpose.FeeOnly, new[] { sale, purchase }, none, false,
                CartQueryCheckOperation.Fee, CartQueryCheckOperation.FeeLedger, CartQueryCheckOperation.FeeTake);
            Observe("physical-empty-lazy", CartQueryPurpose.PhysicalOnly, empty, none, true,
                CartQueryCheckOperation.Physical);
            Observe("physical-sale-skip-lazy", CartQueryPurpose.PhysicalOnly, new[] { sale }, none, true,
                CartQueryCheckOperation.Physical);
            Observe("physical-two-outputs-no-probe", CartQueryPurpose.PhysicalOnly, empty, inspect, false,
                CartQueryCheckOperation.Physical, CartQueryCheckOperation.PhysicalCalculation,
                CartQueryCheckOperation.PhysicalCalculation);
            var withProbe = Observe("physical-requested-probe", CartQueryPurpose.PhysicalOnly, empty, probe, false,
                CartQueryCheckOperation.Physical, CartQueryCheckOperation.PhysicalCalculation,
                CartQueryCheckOperation.PhysicalProbe);
            trace.Assert(withProbe?.PhysicalResult?.Proposed?.SingleOrDefault()?.Inspection.Elapsed > 0,
                "the requested unassisted probe actually advances simulation");
            Observe("combined-operation-order", CartQueryPurpose.Combined, new[] { purchase, sale, secondSale }, none, false,
                CartQueryCheckOperation.Total, CartQueryCheckOperation.TotalSaleValidation,
                CartQueryCheckOperation.Fee, CartQueryCheckOperation.FeeLedger, CartQueryCheckOperation.FeeTake,
                CartQueryCheckOperation.Physical);
        }

        static void L1DQueryCombinedIsolationChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out string carId, 20261120u);
            var car = source.cars.Single(value => value.instanceId == carId);
            var definition = FindOffer(source, car, PartCategory.HeadIntake, false);
            trace.Assert(definition != null, "mode-isolation fixtures use an actual authored stocked set");
            if (definition == null) return;
            L1DQueryDifferentialCase(trace, source, carId, "combined-total-fee-mixed-stock-aggregate",
                new[] { new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, quantity = 2 } },
                CartQueryPurpose.Combined, CartQueryOutputRequest.None, inspectResult: result =>
                {
                    var total = result.TotalResult; var fee = result.FeeResult;
                    var purchases = total?.PurchaseRows ?? Array.Empty<CartQueryPurchaseRow>();
                    long purchaseFee = purchases.Sum(row => (long)row.Fee);
                    trace.Assert(total?.Success == true && fee?.Success == true && fee.HasDeliveryFee &&
                        purchases.Length == 2 && purchases.Any(row => row.LocalUnits > 0) &&
                        purchases.Any(row => row.ExpressUnits > 0) && purchaseFee == fee.DeliveryFee,
                        "actual authored mixed local/express Total purchase fees equal the independent FeeOnly result");
                }, prepareFixture: fixture =>
                {
                    foreach (var owner in new[] { fixture.Live, fixture.Frozen })
                    {
                        var fixtureCar = owner.cars.Single(value => value.instanceId == carId);
                        var fixtureDefinition = owner.catalog.Find(definition.id);
                        PartsMarket.Stock(owner, fixtureDefinition).units =
                            InventoryUnits.Count(owner, fixtureCar, fixtureDefinition);
                    }
                });
            bool EligibleAlias(PartDefinition candidate) => candidate != null && candidate.price >= 0 &&
                candidate.reputationRequired <= source.reputation;
            var aliasStock = source.inventory.market.parts.FirstOrDefault(stock => stock != null &&
                stock.definitions != null && stock.definitions.Count > 1 && stock.definitions
                    .Select(id => source.catalog.Find(id)).Count(EligibleAlias) >= 2);
            var aliasDefinitions = aliasStock?.definitions.Select(id => source.catalog.Find(id))
                .Where(EligibleAlias).Take(2).ToArray();
            trace.Assert(aliasStock != null && aliasDefinitions?.Length == 2,
                "two actual authored aliases share one ordered stock row for the fee aggregation fixture");
            if (aliasStock != null && aliasDefinitions?.Length == 2)
            {
                string firstAlias = aliasDefinitions[0].id, secondAlias = aliasDefinitions[1].id;
                L1DQueryDifferentialCase(trace, source, carId, "combined-total-fee-two-ordered-alias-rows",
                    new[]
                    {
                        new PartCartLine { action = CartAction.NewSet, definitionId = firstAlias, quantity = 1 },
                        new PartCartLine { action = CartAction.NewSet, definitionId = secondAlias, quantity = 1 }
                    }, CartQueryPurpose.Combined, CartQueryOutputRequest.None, inspectResult: result =>
                    {
                        var total = result.TotalResult; var fee = result.FeeResult;
                        var purchases = total?.PurchaseRows ?? Array.Empty<CartQueryPurchaseRow>();
                        long purchaseFee = purchases.Sum(row => (long)row.Fee);
                        trace.Assert(total?.Success == true && fee?.Success == true && fee.HasDeliveryFee &&
                            purchases.Length == 2 && purchases[0].RowIndex == 0 && purchases[0].DefinitionId == firstAlias &&
                            purchases[1].RowIndex == 1 && purchases[1].DefinitionId == secondAlias &&
                            purchases[0].MarketSourceOrdinal >= 0 && purchases[0].MarketSourceOrdinal == purchases[1].MarketSourceOrdinal &&
                            purchases[0].LocalUnits == purchases[0].RequiredUnits && purchases[1].ExpressUnits == purchases[1].RequiredUnits &&
                            purchaseFee == fee.DeliveryFee,
                            "ordered alias rows allocate the first locally and the second by express, with Total fees matching FeeOnly");
                    }, prepareFixture: fixture =>
                    {
                        foreach (var owner in new[] { fixture.Live, fixture.Frozen })
                        {
                            var stock = owner.inventory.market.parts.First(row => row.definitions.Contains(firstAlias));
                            var fixtureCar = owner.cars.Single(value => value.instanceId == carId);
                            stock.units = InventoryUnits.Count(owner, fixtureCar, owner.catalog.Find(firstAlias));
                        }
                    });
            }
            var output = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true);
            var newSet = new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, quantity = 1 };
            var sale = new PartCartLine { action = CartAction.SellPart, assetId = "l1d-missing-sale-asset", quantity = 1 };
            L1DQueryDifferentialCase(trace, source, carId, "combined-total-sale-failure",
                new[] { newSet, sale }, CartQueryPurpose.Combined, output, CartQueryErrorStage.TotalRow, 1,
                inspectResult: result =>
                {
                    trace.Assert(result.TotalResult?.Success == false && result.TotalResult.PurchaseRows == null &&
                        result.TotalResult.SaleRows == null && result.TotalResult.SupplyDeltas == null &&
                        result.FeeResult?.Success == true && result.FeeResult.Rows?.Length == 1 &&
                        result.PhysicalResult?.Success == true && result.PhysicalResult.Current?.Length == 1 &&
                        result.PhysicalResult.Proposed?.Length == 1,
                        "late Total sale error discards the earlier quote while both sibling modes finish");
                });

            var missing = new PartCartLine { action = CartAction.NewSet, definitionId = "l1d-missing-offer", quantity = 1 };
            L1DQueryDifferentialCase(trace, source, carId, "combined-fee-selected-row-failure",
                new[] { newSet, missing }, CartQueryPurpose.Combined, output, CartQueryErrorStage.TotalRow, 1,
                expectedFeeErrorIndex: 1, inspectResult: result =>
                {
                    var fee = result.FeeResult;
                    trace.Assert(fee?.Success == false && fee.ErrorStage == CartQueryErrorStage.FeeRow &&
                        fee.ErrorIndex == 1 && !fee.HasDeliveryFee && fee.Rows == null && fee.SupplyDeltas == null &&
                        result.PhysicalResult?.ErrorStage == CartQueryErrorStage.PhysicalRow &&
                        result.PhysicalResult.ErrorIndex == 1 && result.PhysicalResult.Current == null &&
                        result.PhysicalResult.Proposed == null,
                        "Fee stops at its second selected row, discards partial results and allows Physical to report its own error");
                });

            var legacyFirstCost = PartsMarket.Quote(source, definition, InventoryUnits.Count(source, car, definition)).cost;
            var displayInput = CartQueryInput.Capture(new[] { newSet, missing, newSet.Copy() });
            var displayFee = OrderedCartQueryProjection.EvaluateFeeForDisplay(source, carId, displayInput, out var prices);
            var ordinaryFee = OrderedCartQueryProjection.Evaluate(source, carId, displayInput, L1DQueryEmptyReservations(),
                CartQueryPurpose.FeeOnly, CartQueryOutputRequest.None, ValuationPolicy.Defaults(), default, false, false).FeeResult;
            trace.Assert(!displayFee.Success && !ordinaryFee.Success && displayFee.ErrorIndex == 1 && displayFee.Rows == null &&
                displayFee.ErrorStage == CartQueryErrorStage.FeeRow && displayFee.ErrorStage == ordinaryFee.ErrorStage &&
                displayFee.ErrorType == ordinaryFee.ErrorType && displayFee.ErrorMessage == ordinaryFee.ErrorMessage &&
                !displayFee.HasDeliveryFee && prices.SequenceEqual(new int?[] { legacyFirstCost, null, null }),
                "Cart display retains the valid earlier price when a later purchase cannot be quoted");

            var overflowOwner = CartPreviewLiteralTestClone.Copy(source);
            overflowOwner.catalog = C0NewIndependentCatalog(source.catalog, C0CatalogShape.Warm);
            overflowOwner.inventory.market.parts.Clear();
            overflowOwner.inventory.market.index = null;
            var overflowDefinition = overflowOwner.catalog.Find(definition.id);
            overflowDefinition.price = 1_500_000_000;
            var overflowRows = Enumerable.Range(0, 16).Select(_ => newSet.Copy()).Append(missing.Copy()).ToArray();
            var overflowInput = CartQueryInput.Capture(overflowRows);
            var formalFee = OrderedCartQueryProjection.Evaluate(overflowOwner, carId, overflowInput,
                L1DQueryEmptyReservations(), CartQueryPurpose.FeeOnly, CartQueryOutputRequest.None,
                ValuationPolicy.Defaults(), default, false, false).FeeResult;
            var overflowDisplay = OrderedCartQueryProjection.EvaluateFeeForDisplay(overflowOwner, carId, overflowInput,
                out var overflowPrices);
            trace.Assert(!formalFee.Success && formalFee.ErrorIndex == 14 &&
                formalFee.ErrorType == typeof(OverflowException).FullName &&
                !overflowDisplay.Success && overflowDisplay.ErrorIndex == formalFee.ErrorIndex &&
                overflowDisplay.ErrorStage == formalFee.ErrorStage && overflowDisplay.ErrorType == formalFee.ErrorType &&
                overflowDisplay.ErrorMessage == formalFee.ErrorMessage && overflowDisplay.Rows == null && !overflowDisplay.HasDeliveryFee &&
                overflowPrices.Take(16).All(price => price == 1_650_000_000) && !overflowPrices[16].HasValue,
                "Aggregate delivery fee overflow keeps the original fee failure and every independently valid purchase price");

            L1DQueryDifferentialCase(trace, source, carId, "combined-physical-cash-failure",
                new[] { newSet }, CartQueryPurpose.Combined, output, inspectResult: result =>
                {
                    var physical = result.PhysicalResult;
                    trace.Assert(result.TotalResult?.Success == true && result.TotalResult.Total > int.MaxValue / 2 &&
                        result.FeeResult?.Success == true && physical?.Success == false &&
                        physical.ErrorStage == CartQueryErrorStage.PhysicalRow && physical.ErrorIndex == 0 &&
                        physical.ErrorType == typeof(InvalidOperationException).FullName &&
                        physical.ErrorMessage == "Insufficient cash." && physical.Current == null &&
                        physical.Proposed == null && physical.ApplyResult?.Succeeded == false,
                        "the physical preview cash limit rejects the purchase and suppresses snapshots while Total and Fee succeed");
                }, prepareFixture: fixture =>
                {
                    // Apply the test price after pairing the independent authored catalogs.
                    foreach (var owner in new[] { fixture.Live, fixture.Frozen })
                    {
                        owner.catalog.Find(definition.id).price = 1100000000;
                        owner.catalog.RebuildIndexes();
                        owner.cash = int.MaxValue;
                    }
                });

            L1DQueryMultipleBlockTargets(trace, source, carId);
        }

        static PartDefinition[] L1DQueryAuthoredBlocks(PlayerProfile source, OwnedCar car)
        {
            MechanicsOwnership.Definitions(source, car).TryGetValue(PartCategory.CylinderBlock, out string installed);
            var spec = source.catalog.Spec(car.vehicleId);
            return source.catalog.parts.Where(definition => definition != null &&
                    definition.category == PartCategory.CylinderBlock && definition.id != installed &&
                    definition.price >= 0 && definition.reputationRequired <= source.reputation &&
                    source.catalog.Fits(spec, definition))
                .OrderBy(definition => definition.id, StringComparer.Ordinal).ToArray();
        }

        static string L1DQueryFindReadyBlock(PlayerProfile source, string carId, IEnumerable<PartDefinition> definitions)
        {
            foreach (var definition in definitions)
            {
                var rows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = definition.id,
                    quantity = 1, install = true, preparedBlock = true } };
                var frozen = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(
                    CartPreviewLiteralTestClone.Copy(source), carId, rows, ValuationPolicy.Defaults(),
                    CartPreviewCharacterizationFixtures.FixedNowTicks, true, false, null));
                if (frozen.Error == null) return definition.id;
            }
            return null;
        }

        static void L1DQueryMultipleBlockTargets(Trace trace, PlayerProfile baseline, string carId)
        {
            var source = CartPreviewLiteralTestClone.Copy(baseline);
            var primary = source.cars.Single(car => car.instanceId == carId);
            string blockId = L1DQueryFindReadyBlock(source, carId, L1DQueryAuthoredBlocks(source, primary));
            trace.Assert(blockId != null, "multi-target tests use a genuinely ready authored upgrade block");
            if (blockId == null) return;
            var offer = source.vehicleStock.listings.SingleOrDefault(row => !row.used && row.model == primary.vehicleId);
            trace.Assert(offer != null, "multiple-block fixture uses a second actual dealership car with the same fitment");
            if (offer == null) return;
            string otherId = VehicleCollection.Buy(source, source.catalog, offer);
            var other = source.cars.Single(car => car.instanceId == otherId);
            bool differentBlocks = new[] { primary, other }.All(car =>
                MechanicsOwnership.Definitions(source, car).TryGetValue(PartCategory.CylinderBlock, out string installed) &&
                installed != blockId);
            trace.Assert(differentBlocks, "the tested compatible block changes the actual hardware on both cars");
            if (!differentBlocks) return;
            string loose = PartOperations.Buy(source, source.catalog, carId, blockId, false);
            var move = new PartCartLine { action = CartAction.Move, assetId = loose, definitionId = blockId,
                destination = InventoryKind.Car, destinationId = otherId, quantity = 1, preparedBlock = true };
            var purchase = new PartCartLine { action = CartAction.NewSet, definitionId = blockId,
                quantity = 1, install = true, preparedBlock = true };
            foreach (bool moveFirst in new[] { true, false })
            {
                var rows = moveFirst ? new[] { move, purchase } : new[] { purchase, move };
                var targets = moveFirst ? new[] { otherId, carId } : new[] { carId, otherId };
                var output = new CartQueryOutputRequest(targets, includeCurrent: true, includeProposed: true);
                var events = L1DRecordCandidateOperations(() =>
                    L1DQueryDifferentialCase(trace, source, carId, moveFirst ? "multi-block-move-first" : "multi-block-purchase-first",
                    rows, CartQueryPurpose.Combined, output, expectedBlockTargetIds: targets, inspectResult: result =>
                    {
                        var checks = result.TotalResult?.BlockChecks;
                        var previews = result.PhysicalResult?.Proposed;
                        trace.Assert(result.TotalResult?.Success == true && result.FeeResult?.Success == true &&
                            result.PhysicalResult?.Success == true && checks?.Length == 2 &&
                            checks.Select(check => check.TargetCarId).SequenceEqual(targets) &&
                            checks.All(check => check.Drivable && check.Errors?.Length == 0),
                            "two ready block targets are checked once in first-occurrence row order");
                        trace.Assert(previews?.Length == 2 && previews.Select(preview => preview.TargetCarId).SequenceEqual(targets) &&
                            previews.All(preview => preview.Build.Components.Single(component =>
                                component.Category == PartCategory.CylinderBlock).DefinitionId == blockId),
                            "the ordered proposed output shows the actual changed block on each target");
                    }));
                var expected = new[] { CartQueryCheckOperation.Total, CartQueryCheckOperation.TotalBlockResolve,
                    CartQueryCheckOperation.TotalBlockResolve, CartQueryCheckOperation.Fee,
                    CartQueryCheckOperation.FeeLedger, CartQueryCheckOperation.FeeTake, CartQueryCheckOperation.Physical,
                    CartQueryCheckOperation.PhysicalCalculation, CartQueryCheckOperation.PhysicalCalculation,
                    CartQueryCheckOperation.PhysicalCalculation, CartQueryCheckOperation.PhysicalCalculation };
                trace.Assert(events.SequenceEqual(expected), "only the two requested block checks run before the fee and physical children / " +
                    string.Join(",", events));
                var disabled = L1DRecordCandidateOperations(() =>
                    L1DQueryDifferentialCase(trace, source, carId, "multi-block-validation-disabled", rows,
                        CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, validateBlocksOverride: false));
                trace.Assert(disabled.SequenceEqual(new[] { CartQueryCheckOperation.Total }),
                    "disabled block validation never resolves a readiness check");
            }
        }

        static void L1DQueryPresentationChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261118u);
            var car = owner.SelectedCar;
            var definition = FindOffer(owner, car, PartCategory.HeadIntake, false);
            trace.Assert(definition != null, "presentation fixture uses an actual stocked compatible part");
            if (definition == null) return;

            string looseId = PartOperations.Buy(owner, owner.catalog, carId, definition.id, false);
            var fitted = WpmInstalledPart(owner, car, PartCategory.HeadIntake);
            fitted.condition.leakSeverity = .12;
            var pistons = WpmInstalledPart(owner, car, PartCategory.Pistons);
            var pistonDefinition = owner.catalog.Find(pistons.definitionId);
            string pistonRole = InventoryUnits.Roles(owner, car, pistonDefinition).First();
            string pistonPosition = InventoryUnits.Positions(owner, car, pistonDefinition.id, pistonRole).First();
            pistons.condition.elements[0].health = .82f;
            var purchase = new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, install = true };
            var unit = new PartCartLine { action = CartAction.NewUnits, definitionId = pistonDefinition.id, install = true,
                role = pistonRole, positions = new List<string> { pistonPosition } };
            var move = new PartCartLine { action = CartAction.Move, assetId = looseId,
                destination = InventoryKind.Car, destinationId = carId };
            var invalid = new PartCartLine { action = (CartAction)int.MaxValue, assetId = "missing/native-cart" };
            var policy = ValuationPolicy.Defaults();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            var reservations = L1DQueryEmptyReservations();

            (CartQueryPhysicalResult Full, CartQueryPhysicalResult Compact) Evaluate(string label, IEnumerable<PartCartLine> rows,
                bool compare = true, bool current = true, string target = null)
            {
                var input = CartQueryInput.Capture(rows);
                var observed = new CartQueryPhysicalResult[2];
                var operations = new CartQueryCheckOperation[2][];
                for (int i = 0; i < observed.Length; i++)
                {
                    bool compact = i != 0;
                    var output = new CartQueryOutputRequest(new[] { target ?? carId }, includeCurrent: current,
                        includeProposed: compare, includeHealthyCurrent: compare && current,
                        stats: compare && current ? new InspectionStatRequest(InspectionStatViews.PartSummary |
                            InspectionStatViews.PartSpecific | InspectionStatViews.PartEffects) : null,
                        inferStatCategories: compare && current, reuseCurrentForEmptyPlan: compare && current,
                        presentationOnly: compact);
                    operations[i] = L1DRecordCandidateOperations(() =>
                        observed[i] = L1DQueryInvoke(owner, carId, input, reservations, CartQueryPurpose.PhysicalOnly,
                            output, policy, clock, false, false, trace, label + (compact ? "/compact" : "/full"),
                            includeReadProvenance: false)?.PhysicalResult);
                }
                trace.Assert(operations[0].SequenceEqual(operations[1]), label + " / runs the same physical operations in order");
                return (observed[0], observed[1]);
            }

            CartQueryPhysicalResult Compare(string label, PartCartLine[] rows, bool compare = true)
            {
                var (full, compact) = Evaluate(label, rows, compare);
                trace.Assert(full?.Success == true && compact?.Success == true &&
                    full.ApplyResult?.Succeeded == true && compact.ApplyResult == null,
                    label + " / successful compact output omits the Apply graph / " + L1DDescribeMode(compact));
                trace.Assert(L1DPresentationPreviewsMatch(full?.Current, compact?.Current) &&
                    L1DPresentationPreviewsMatch(full?.Proposed, compact?.Proposed) &&
                    (compare
                        ? L1DPresentationValuesEqual(full?.HealthyCurrent?.SingleOrDefault()?.Inspection,
                            compact?.HealthyCurrent?.SingleOrDefault()?.Inspection) &&
                            compact?.HealthyCurrent?.SingleOrDefault()?.TargetCarId == carId
                        : full?.HealthyCurrent == null && compact?.HealthyCurrent == null) &&
                    compact?.HealthyProposed == null,
                    label + " / fitted payload is omitted and dyno curves, warnings and identity match");
                trace.Assert(L1DPresentationValuesEqual(full?.Stats, compact?.Stats) &&
                    (compare ? compact?.Stats?.SingleOrDefault()?.HasProposed == true : compact?.Stats == null),
                    label + " / comparison stat sections, ordered groups, rows and explanations match");
                return full;
            }

            void Reject(string label, IEnumerable<PartCartLine> rows, CartQueryErrorStage stage, int index,
                string message, bool current = true, string target = null, string parameter = null)
            {
                var (full, compact) = Evaluate(label, rows, current: current, target: target);
                trace.Assert(full?.Success == false && compact?.Success == false &&
                    compact.ErrorStage == stage && full.ErrorStage == stage &&
                    compact.ErrorIndex == index && full.ErrorIndex == index &&
                    compact.ErrorType == full.ErrorType && compact.ErrorMessage == message &&
                    full.ErrorMessage == message && compact.ErrorParameterName == parameter &&
                    full.ErrorParameterName == parameter &&
                    compact.Current == null && compact.Proposed == null && compact.HealthyCurrent == null &&
                    compact.HealthyProposed == null && compact.Stats == null,
                    label + " / exact first error and no partial output / " + L1DDescribeMode(compact));
            }

            var before = SourceSnapshot(owner);
            var bought = Compare("presentation/installed new set", new[] { purchase });
            trace.Assert(bought?.Proposed?.SingleOrDefault()?.Build?.Components.Any(component =>
                    component.Category == PartCategory.HeadIntake && component.DefinitionId == definition.id && component.Identity.IsVirtual) == true &&
                bought.Current.Single().Inspection.Warnings.Any(warning => warning.Title == "HeadIntake leak") &&
                bought.Proposed.Single().Inspection.Warnings.All(warning => warning.Title != "HeadIntake leak"),
                "presentation fixture reaches a virtual installation and removes the fitted leak from the plan");
            var moved = Compare("presentation/owned part moved onto the car", new[] { move });
            trace.Assert(moved?.Proposed?.SingleOrDefault()?.Build?.Components.Any(component =>
                    component.Category == PartCategory.HeadIntake && component.Identity == CartApplyIdentityRef.Existing(looseId)) == true,
                "presentation move reaches the actual owned replacement identity");
            var replaced = Compare("presentation/individual piston installation", new[] { unit });
            trace.Assert(replaced?.ApplyResult?.Cars?.Any(snapshot => snapshot.InstanceId == CartApplyIdentityRef.Existing(carId)) == true,
                "presentation fixture reaches affected-car bookkeeping for an individual install");
            var empty = Compare("presentation/empty plan", Array.Empty<PartCartLine>());
            trace.Assert(ReferenceEquals(empty?.Current?.SingleOrDefault(), empty?.Proposed?.SingleOrDefault()) &&
                empty?.Current?.SingleOrDefault() != null, "empty plan reaches the shared Current and Proposed result");
            Compare("presentation/Current-only fallback", Array.Empty<PartCartLine>(), compare: false);
            Reject("presentation/row failure wins over proposed resolution", new[] { purchase, invalid },
                CartQueryErrorStage.PhysicalRow, 1, "Used stock unavailable or invalid.", current: false, target: "missing/target");
            Reject("presentation/proposed target failure", new[] { purchase },
                CartQueryErrorStage.PhysicalResolve, -1, "Owned car no longer exists.", current: false, target: "missing/target");
            const string enumeratorError = "presentation fixture stops on its second captured row";
            Reject("presentation/captured enumerator failure",
                new CartQueryCountingRows(new[] { purchase, move }, 1, enumeratorError),
                CartQueryErrorStage.PhysicalRow, 1, enumeratorError);
            trace.Assert(before == SourceSnapshot(owner), "full and compact previews leave owner, catalogue and market state untouched");

            owner.parts.Add(null);
            try { Compare("presentation/trailing malformed source row", Array.Empty<PartCartLine>(), compare: false); }
            finally { owner.parts.RemoveAt(owner.parts.Count - 1); }

            uint dealerSeed = 20261122u;
            var dealerA = CartPreviewCharacterizationFixtures.AddUsedPart(owner, "presentation-duplicate/a", ref dealerSeed);
            var dealerB = CartPreviewCharacterizationFixtures.AddUsedPart(owner, "presentation-duplicate/b", ref dealerSeed);
            dealerB.part.instanceId = dealerA.part.instanceId;
            var buyUsed = new PartCartLine { action = CartAction.BuyUsed, assetId = dealerA.Id, definitionId = dealerA.DefinitionId };
            var (fullDuplicate, compactDuplicate) = Evaluate("presentation/duplicate changed identity", new[] { buyUsed, buyUsed });
            trace.Assert(fullDuplicate?.Success == false && compactDuplicate?.Success == false &&
                fullDuplicate.ErrorStage == CartQueryErrorStage.PhysicalResolve && fullDuplicate.ErrorIndex == -1 &&
                fullDuplicate.ErrorType == typeof(ArgumentException).FullName &&
                compactDuplicate.ErrorStage == fullDuplicate.ErrorStage && compactDuplicate.ErrorIndex == fullDuplicate.ErrorIndex &&
                compactDuplicate.ErrorType == fullDuplicate.ErrorType && compactDuplicate.ErrorMessage == fullDuplicate.ErrorMessage &&
                compactDuplicate.ErrorParameterName == fullDuplicate.ErrorParameterName && compactDuplicate.Proposed == null,
                "presentation retains the exact duplicate changed identity error after proposed inspection");

            pistons.condition.elements = Array.Empty<EngineElement>();
            Reject("presentation/current fitted-state failure wins over row failure", new[] { invalid },
                CartQueryErrorStage.PhysicalResolve, -1, "Inspection cannot initialize missing fitted Pistons members.");
        }

        static bool L1DPresentationPreviewsMatch(CartPhysicalPreview[] full, CartPhysicalPreview[] compact)
        {
            if (full == null || compact == null) return full == null && compact == null;
            return full.Length == compact.Length && full.Length > 0 && full.Zip(compact, (a, b) =>
                a != null && b != null && a.TargetCarId == b.TargetCarId && a.CarIdentity == b.CarIdentity &&
                a.EngineIdentity == b.EngineIdentity && a.Build != null && b.Build == null &&
                b.StartingFuel == null && b.StartingFluids == null && b.Inspection?.Curve?.Length > 0 &&
                L1DPresentationValuesEqual(a.Inspection, b.Inspection)).All(value => value);
        }

        static void L1DQueryPreparedPhysicalChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261118u);
            var car = owner.SelectedCar;
            var offer = FindOffer(owner, car, PartCategory.HeadIntake, false);
            trace.Assert(offer != null, "detached preparation fixture has a real compatible engine offer");
            if (offer == null) return;

            var fitted = WpmInstalledPart(owner, car, PartCategory.HeadIntake);
            fitted.condition.leakSeverity = .12;
            var pistons = WpmInstalledPart(owner, car, PartCategory.Pistons);
            var pistonDefinition = owner.catalog.Find(pistons.definitionId);
            string role = InventoryUnits.Roles(owner, car, pistonDefinition).First();
            string position = InventoryUnits.Positions(owner, car, pistonDefinition.id, role).First();
            pistons.condition.elements[0].health = .82f;
            var install = new PartCartLine { action = CartAction.NewSet, definitionId = offer.id, install = true };
            var replaceMember = new PartCartLine { action = CartAction.NewUnits, definitionId = pistons.definitionId,
                install = true, role = role, positions = new List<string> { position } };
            string loose = PartOperations.Buy(owner, owner.catalog, carId, offer.id, false);
            var move = new PartCartLine { action = CartAction.Move, assetId = loose,
                destination = InventoryKind.Car, destinationId = carId };
            var invalid = new PartCartLine { action = (CartAction)int.MaxValue, assetId = "missing/prepared-cart" };
            var policy = ValuationPolicy.Defaults();
            var reservations = L1DQueryEmptyReservations();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            var empty = Array.Empty<PartCartLine>();
            var comparison = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true,
                includeHealthyCurrent: true, stats: new InspectionStatRequest(InspectionStatViews.PartSummary |
                    InspectionStatViews.PartSpecific | InspectionStatViews.PartEffects),
                inferStatCategories: true, reuseCurrentForEmptyPlan: true, presentationOnly: true);
            var currentOnly = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, presentationOnly: true);

            CartQueryPhysicalResult Reference(CartQueryInput input, CartQueryOutputRequest output, string label)
                => L1DQueryInvoke(owner, carId, input, reservations, CartQueryPurpose.PhysicalOnly, output,
                    policy, clock, false, false, trace, label + " / synchronous", includeReadProvenance: false)?.PhysicalResult;

            CartQueryPhysicalResult CheckPreparation(string label, IEnumerable<PartCartLine> rows, bool success = true,
                CartQueryOutputRequest output = null)
            {
                output ??= comparison;
                var input = CartQueryInput.Capture(rows);
                var expected = Reference(input, output, label);
                var original = SourceSnapshot(owner);
                var random = UnityEngine.Random.state;
                var before = System.Diagnostics.Stopwatch.StartNew();
                var capture = CartQueryReferenceInvoke(() => OrderedCartQueryProjection.PreparePhysicalPresentation(
                    owner, carId, input, reservations, output, policy));
                before.Stop();
                var preparation = capture.Value as OrderedCartQueryProjection.PreparedCartPhysicalWork;
                trace.Assert(capture.Error == null && preparation != null,
                    label + " / scoped preparation returns a detached calculation packet");
                if (preparation == null) return null;
                var worker = System.Diagnostics.Stopwatch.StartNew();
                var actual = preparation.StartCalculation().GetAwaiter().GetResult();
                worker.Stop();
                trace.Assert(expected?.Success == success && SamePreparedPhysical(expected, actual),
                    label + " / exact detached result, including ordered failure, identities, dyno, warnings and stats / " +
                    L1DDescribeMode(actual));
                trace.Assert(capture.JsonCalls == 0 && capture.Identities?.Count == 0 && capture.Identities.Closed,
                    label + " / owner preparation requires no JSON or gameplay identity");
                trace.Assert(random.Equals(UnityEngine.Random.state) && original == SourceSnapshot(owner),
                    label + " / calculation and preparation preserve the owner and Unity RNG");
                trace.Add("PREPARED_PHYSICAL|" + label + "|ownerMs=" +
                    before.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture) + "|workerWaitMs=" +
                    worker.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture));
                return actual;
            }

            CheckPreparation("prepared/new set", new[] { install });
            var individual = CheckPreparation("prepared/individual replacement", new[] { replaceMember });
            trace.Assert(individual?.Stats?.SingleOrDefault()?.Sections.Any(section => section.View == InspectionStatViews.PartSpecific) == true,
                "individual wear change retains component-specific comparison");
            CheckPreparation("prepared/owned move", new[] { move });
            var noRows = CheckPreparation("prepared/empty plan", empty);
            trace.Assert(noRows?.Current?.SingleOrDefault() != null &&
                ReferenceEquals(noRows.Current.Single(), noRows.Proposed.Single()),
                "detached empty plan reuses one Current and Proposed snapshot");
            CheckPreparation("prepared/Current-only fallback", empty, output: currentOnly);
            L1DQueryPreparedReadProofChecks(trace, owner, carId, install, replaceMember, comparison, policy, reservations);
            CheckPreparation("prepared/null captured source", null, success: false);
            CheckPreparation("prepared/invalid row after current", new[] { invalid }, success: false);
            CheckPreparation("prepared/captured sequence failure",
                new CartQueryCountingRows(new[] { install, move }, 1, "detached capture stops on row one"), success: false);

            var invalidInput = CartQueryInput.Capture(new[] { invalid });
            var deferredFailure = OrderedCartQueryProjection.PreparePhysicalPresentation(
                owner, carId, invalidInput, reservations, comparison, policy);
            // Corrupt only the first detached job after owner preparation. No
            // authored or fitted value changes to synthesize the worker fault.
            const System.Reflection.BindingFlags instanceFields = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var deferredJobs = (System.Collections.IList)deferredFailure.GetType().GetField("jobs", instanceFields).GetValue(deferredFailure);
            var firstJob = deferredJobs[0];
            var detachedBuild = (InspectionBuild)firstJob.GetType().GetField("Build", instanceFields).GetValue(firstJob);
            detachedBuild.build.spec.gears = null;
            var workerFailure = deferredFailure.StartCalculation().GetAwaiter().GetResult();
            trace.Assert(workerFailure?.Success == false && workerFailure.ErrorStage == CartQueryErrorStage.PhysicalResolve &&
                workerFailure.ErrorType == typeof(ArgumentNullException).FullName && workerFailure.ErrorParameterName == "source" &&
                workerFailure.ErrorIndex == -1 && workerFailure.Current == null && workerFailure.Proposed == null &&
                workerFailure.HealthyCurrent == null && workerFailure.Stats == null && workerFailure.ApplyResult == null,
                "earlier detached calculation failure wins over captured later row failure without publishing partial values");

            var warmedSpec = InspectionBuild.Capture(owner, car).build.spec;
            var warmedFlywheel = warmedSpec.FittedFlywheel;
            var copiedSpec = warmedSpec.Copy();
            var cachedOwner = typeof(VehicleSpec).GetField("flywheelLookupOwner", instanceFields);
            var cachedFlywheel = typeof(VehicleSpec).GetField("fittedFlywheel", instanceFields);
            trace.Assert(warmedFlywheel != null && cachedOwner.GetValue(copiedSpec) == null &&
                cachedFlywheel.GetValue(copiedSpec) == null &&
                ReferenceEquals(copiedSpec.FittedFlywheel, copiedSpec.fittedParts.Single(part => part.category == PartCategory.Flywheel)) &&
                !ReferenceEquals(warmedFlywheel, copiedSpec.FittedFlywheel),
                "copying a warmed specification releases the source flywheel cache and binds only copied definitions");

            foreach (var unsupported in new[]
            {
                new CartQueryOutputRequest(new[] { carId }, includeCurrent: true),
                new CartQueryOutputRequest(new[] { carId, "another-car" }, includeCurrent: true, presentationOnly: true),
                new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, runUnassistedProbe: true, presentationOnly: true)
            })
            {
                var rejected = CartQueryReferenceInvoke(() => OrderedCartQueryProjection.PreparePhysicalPresentation(
                    owner, carId, invalidInput, reservations, unsupported, policy));
                trace.Assert(rejected.Error is ArgumentException && rejected.Value == null,
                    "detached preparation rejects an unsupported raw, multi-target or driving-probe request");
            }

            var fittedMembers = pistons.condition.elements;
            pistons.condition.elements = Array.Empty<EngineElement>();
            try
            {
                var badCurrent = CheckPreparation("prepared/invalid current before invalid row", new[] { invalid }, success: false);
                trace.Assert(badCurrent?.ErrorStage == CartQueryErrorStage.PhysicalResolve && badCurrent.ErrorIndex == -1 &&
                    badCurrent.ErrorMessage == "Inspection cannot initialize missing fitted Pistons members.",
                    "detached capture still reports the earlier current fitted failure");
            }
            finally { pistons.condition.elements = fittedMembers; }

            double originalOil = car.fluids.oilLitres;
            try
            {
                car.fluids.oilLitres = double.NaN;
                var badFluids = CheckPreparation("prepared/invalid captured fluids before invalid row", new[] { invalid }, success: false);
                trace.Assert(badFluids?.ErrorStage == CartQueryErrorStage.PhysicalResolve && badFluids.ErrorIndex == -1 &&
                    badFluids.ErrorMessage == "Invalid fluid state.",
                    "simulation preparation remains an owner-thread step with the earlier fluid error");
            }
            finally { car.fluids.oilLitres = originalOil; }

            var previousCulture = CultureInfo.CurrentCulture;
            var originalPower = offer.power;
            var originalLeak = fitted.condition.leakSeverity;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-CA");
                var input = CartQueryInput.Capture(new[] { install });
                var expected = Reference(input, comparison, "prepared/detached-culture");
                var preparation = OrderedCartQueryProjection.PreparePhysicalPresentation(
                    owner, carId, input, reservations, comparison, policy);

                fitted.condition.leakSeverity = .45;
                offer.power *= 1.1f;
                var changed = Reference(input, comparison, "prepared/changed source control");
                trace.Assert(changed?.Success == true && expected?.Success == true &&
                    !SamePreparedPhysical(expected, changed), "live edits would change a freshly evaluated comparison");
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                var actual = preparation.StartCalculation().GetAwaiter().GetResult();
                trace.Assert(SamePreparedPhysical(expected, actual),
                    "worker keeps the captured culture, worn condition and fitted authored values after live edits");
                trace.Assert(CultureInfo.CurrentCulture.Name == "en-US", "worker does not change the owner culture");
                var repeated = CartQueryReferenceInvoke(() => preparation.StartCalculation());
                trace.Assert(repeated.Error is InvalidOperationException,
                    "an already handed-off preparation cannot launch its mutable simulation twice");
            }
            finally
            {
                offer.power = originalPower;
                fitted.condition.leakSeverity = originalLeak;
                CultureInfo.CurrentCulture = previousCulture;
            }
        }

        static void L1DQueryPreparedReadProofChecks(Trace trace, PlayerProfile owner, string carId, PartCartLine install,
            PartCartLine replaceMember, CartQueryOutputRequest output, ValuationPolicy policy, ReservedBuildContext reservations)
        {
            var car = owner.SelectedCar;
            var catalog = owner.catalog;
            var spec = catalog.Spec(car.vehicleId);
            var input = CartQueryInput.Capture(new[] { install });
            var unitInput = CartQueryInput.Capture(new[] { replaceMember });
            var emptyInput = CartQueryInput.Capture(Array.Empty<PartCartLine>());
            var oldCulture = CultureInfo.CurrentCulture;
            var oldUiCulture = CultureInfo.CurrentUICulture;
            var culture = CultureInfo.GetCultureInfo("fr-CA");
            try
            {
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;
                OrderedCartQueryProjection.PreparedCartPhysicalWork Prepare(CartQueryInput rows)
                    => OrderedCartQueryProjection.PreparePhysicalPresentation(owner, carId, rows, reservations, output, policy);
                var original = Prepare(input);
                var currentReplay = Prepare(input);
                trace.Assert(original.MatchesPreparation(currentReplay) && !original.MatchesPreparation(original),
                    "equal live replay proves the same prepared comparison and self-comparison cannot stand in for it");
                trace.Assert(!System.Threading.Tasks.Task.Run(() => original.MatchesPreparation(currentReplay)).GetAwaiter().GetResult(),
                    "physical read proof is unavailable away from its capture thread");
                const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var proofRows = (System.Collections.IList)original.GetType().GetField("proofJobs", fields).GetValue(original);
                var identitiesField = proofRows[0].GetType().GetField("Identities", fields);
                var installedIdentities = (CartApplyIdentityRef[])identitiesField.GetValue(proofRows[0]);
                var plannedIdentities = (CartApplyIdentityRef[])identitiesField.GetValue(proofRows[proofRows.Count - 1]);
                trace.Assert(installedIdentities.All(id => !id.IsVirtual) && plannedIdentities.Any(id => id.IsVirtual),
                    "fitted identity proof retains existing and virtual namespaces through the ordered transition");
                var worker = original.StartCalculation();
                trace.Assert(original.MatchesPreparation(Prepare(input)) && worker.GetAwaiter().GetResult().Success,
                    "owner retains the comparison proof after handing off both jobs and simulation metadata");
                trace.Assert(!original.MatchesPreparation(Prepare(CartQueryInput.Capture(new[] { install }))),
                    "proof is bound to the original immutable Cart request");
                var differentOwner = CartPreviewLiteralTestClone.Copy(owner);
                var differentOwnerPreparation = OrderedCartQueryProjection.PreparePhysicalPresentation(differentOwner, carId,
                    input, reservations, output, policy);
                trace.Assert(!original.MatchesPreparation(differentOwnerPreparation),
                    "equivalent values from a different owner do not admit the prior worker result");

                long revision = owner.revision;
                int authoring = catalog.AuthoringRevision;
                void Reject(string label, Action change, Action restore, CartQueryInput rows = null)
                {
                    rows ??= input;
                    var before = Prepare(rows);
                    try
                    {
                        change();
                        trace.Assert(!before.MatchesPreparation(Prepare(rows)), label);
                    }
                    finally { restore(); }
                    trace.Assert(before.MatchesPreparation(Prepare(rows)), label + " / value restoration matches again");
                }
                double fuel = car.fuel.litres, oil = car.fluids.oilLitres;
                float cam = car.tune.camTimingDegrees;
                Reject("fuel changed at the same owner revision", () => car.fuel.litres -= .1, () => car.fuel.litres = fuel);
                Reject("oil changed at the same owner revision", () => car.fluids.oilLitres -= .1, () => car.fluids.oilLitres = oil);
                Reject("tune changed at the same owner revision", () => car.tune.camTimingDegrees += 1, () => car.tune.camTimingDegrees = cam);
                var piston = WpmInstalledPart(owner, car, PartCategory.Pistons).condition.elements[0];
                float pistonHealth = piston.health;
                Reject("wear changed on a single fitted member", () => piston.health *= .9f, () => piston.health = pistonHealth, unitInput);
                var invalidRows = CartQueryInput.Capture(new[] { new PartCartLine
                    { action = (CartAction)int.MaxValue, assetId = "prepared-proof/invalid" } });
                var invalidBefore = Prepare(invalidRows);
                trace.Assert(invalidBefore.MatchesPreparation(Prepare(invalidRows)) &&
                    invalidBefore.StartCalculation().GetAwaiter().GetResult().ErrorStage == CartQueryErrorStage.PhysicalRow,
                    "equivalent comparison failures retain the reached job prefix and later row error");
                Reject("different reached Current inputs invalidate even the same later row error",
                    () => piston.health *= .9f, () => piston.health = pistonHealth, invalidRows);
                try
                {
                    car.fluids.oilLitres = double.NaN;
                    var failedResolve = Prepare(invalidRows);
                    trace.Assert(failedResolve.MatchesPreparation(Prepare(invalidRows)) &&
                        failedResolve.StartCalculation().GetAwaiter().GetResult().ErrorStage == CartQueryErrorStage.PhysicalResolve,
                        "equal reached values can admit the same original failed simulation preparation");
                    Reject("changed fitted facts invalidate even the same early resolve error",
                        () => piston.health *= .9f, () => piston.health = pistonHealth, invalidRows);
                }
                finally { car.fluids.oilLitres = oil; }

                var fittedHead = WpmInstalledPart(owner, car, PartCategory.HeadIntake);
                var factoryHead = catalog.Find(catalog.Recipe(car.vehicleId)[PartCategory.HeadIntake]);
                string originalHead = fittedHead.definitionId;
                fittedHead.definitionId = catalog.parts.First(part => part.category == PartCategory.HeadIntake &&
                    part.id != factoryHead.id && catalog.Fits(spec, part)).id;
                try
                {
                    var readOem = Prepare(emptyInput);
                    float mass = factoryHead.massKg;
                    Reject("unfitted OEM reference changed in place", () => factoryHead.massKg += 5,
                        () => factoryHead.massKg = mass, emptyInput);
                    trace.Assert(readOem.StartCalculation().GetAwaiter().GetResult().Success,
                        "OEM reference fixture reaches a successful fitted comparison");
                }
                finally { fittedHead.definitionId = originalHead; }

                var tirePack = WpmInstalledPart(owner, car, PartCategory.Tires);
                var tire = tirePack.condition.tires[0];
                var cornerDefinition = catalog.parts.First(part => part.category == PartCategory.Tires &&
                    part.id != tirePack.definitionId && catalog.Fits(spec, part));
                string originalTire = tire.definitionId;
                tire.definitionId = cornerDefinition.id;
                try
                {
                    float grip = cornerDefinition.grip;
                    Reject("authored tire override changed at one fitted corner", () => cornerDefinition.grip += .03f,
                        () => cornerDefinition.grip = grip);
                    int ordinal = catalog.parts.IndexOf(cornerDefinition);
                    var otherDefinition = cornerDefinition.Copy();
                    otherDefinition.id = "prepared-proof/unreached-tire";
                    Reject("a reached corner definition disappeared",
                        () => catalog.parts[ordinal] = otherDefinition, () => catalog.parts[ordinal] = cornerDefinition);
                }
                finally { tire.definitionId = originalTire; }
                var wheelPack = WpmInstalledPart(owner, car, PartCategory.Wheels);
                var wheel = wheelPack.condition.elements[0];
                var cornerWheel = catalog.parts.First(part => part.category == PartCategory.Wheels &&
                    part.id != wheelPack.definitionId && catalog.Fits(spec, part));
                string originalWheel = wheel.definitionId;
                wheel.definitionId = cornerWheel.id;
                try
                {
                    float mass = cornerWheel.massKg;
                    Reject("authored wheel override changed at one fitted corner", () => cornerWheel.massKg += 1,
                        () => cornerWheel.massKg = mass);
                }
                finally { wheel.definitionId = originalWheel; }
                trace.Assert(owner.revision == revision && catalog.AuthoringRevision == authoring,
                    "proof mutation controls do not depend on a save or catalog revision increment");

                var engineSlots = MechanicalCatalog.EngineSlots;
                PartCategory first = engineSlots[0], second = engineSlots[1];
                Reject("global engine-slot order changed",
                    () => { engineSlots[0] = second; engineSlots[1] = first; },
                    () => { engineSlots[0] = first; engineSlots[1] = second; });

                var listing = owner.vehicleStock.listings.First();
                int listingPrice = listing.price;
                try
                {
                    var prior = Prepare(input);
                    listing.price = 0;
                    trace.Assert(prior.MatchesPreparation(Prepare(input)),
                        "physical proof deliberately leaves unrelated sale-listing freshness to exact repricing");
                }
                finally { listing.price = listingPrice; }

                var memo = new CartInspectionMemo();
                OrderedCartQueryProjection.PreparedCartPhysicalWork PrepareWithMemo(CartQueryInput rows)
                    => OrderedCartQueryProjection.PreparePhysicalPresentation(owner, carId, rows, reservations, output, policy, memo);
                var cold = PrepareWithMemo(input);
                var coldResult = cold.StartCalculation().GetAwaiter().GetResult();
                bool coldAdmitted = coldResult.Success && cold.MatchesPreparation(PrepareWithMemo(input));
                trace.Assert(coldAdmitted, "memo fills only after the completed preparation still matches live owner reads");
                if (coldAdmitted)
                {
                    cold.PublishMemo();
                    int hits = memo.Hits;
                    var warm = PrepareWithMemo(unitInput);
                    trace.Assert(memo.Hits == hits + 2,
                        "different planned rows reuse only Current and No wear inspections after publication");
                    var warmCalculation = warm.StartCalculation();
                    var freshResult = Prepare(unitInput).StartCalculation().GetAwaiter().GetResult();
                    trace.Assert(warm.MatchesPreparation(PrepareWithMemo(unitInput)) &&
                        SamePreparedPhysical(freshResult, warmCalculation.GetAwaiter().GetResult()),
                        "cached detached calculation remains equal to uncached output and proves the warm replay");
                }

                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                trace.Assert(!original.MatchesPreparation(Prepare(input)), "a different formatting culture requires a new calculation");
                CultureInfo.CurrentCulture = (CultureInfo)culture.Clone();
                CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator = "?";
                var customCulture = Prepare(input);
                trace.Assert(!original.MatchesPreparation(customCulture) && !customCulture.MatchesPreparation(Prepare(input)),
                    "proof makes no reusable claim for caller-mutable culture settings");
            }
            finally
            {
                CultureInfo.CurrentCulture = oldCulture;
                CultureInfo.CurrentUICulture = oldUiCulture;
            }
        }

        static bool SamePreparedPhysical(CartQueryPhysicalResult expected, CartQueryPhysicalResult actual)
            => expected != null && actual != null && expected.Success == actual.Success &&
                expected.ErrorStage == actual.ErrorStage && expected.ErrorIndex == actual.ErrorIndex &&
                expected.ErrorType == actual.ErrorType && expected.ErrorMessage == actual.ErrorMessage &&
                expected.ErrorParameterName == actual.ErrorParameterName &&
                L1DPresentationValuesEqual(expected, actual);

        // The Unity-serialized canonical form skips readonly result fields. Compare
        // the immutable data actually returned, including private owned arrays.
        static bool L1DPresentationValuesEqual(object full, object compact)
        {
            if (ReferenceEquals(full, compact)) return true;
            if (full == null || compact == null || full.GetType() != compact.GetType()) return false;
            if (full is Array a && compact is Array b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++)
                    if (!L1DPresentationValuesEqual(a.GetValue(i), b.GetValue(i))) return false;
                return true;
            }
            if (full is double x && compact is double y)
                return BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y);
            var type = full.GetType();
            if (type.IsPrimitive || type.IsEnum || full is string) return full.Equals(compact);
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            return type.GetFields(fields).All(field =>
                L1DPresentationValuesEqual(field.GetValue(full), field.GetValue(compact)));
        }

        static void L1DQueryConcreteFittedStateChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out string carId, 20261118u);
            var emptyRows = Array.Empty<PartCartLine>();
            var policy = ValuationPolicy.Defaults();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);

            PartInstance Fitted(PlayerProfile owner, string target, PartCategory category)
            {
                var car = owner.cars.Single(value => value.instanceId == target);
                var binding = car.installed.slots.Single(value => value.slot == category.ToString());
                return owner.parts.Single(part => part.instanceId == binding.partInstanceId);
            }

            CartQueryPhysicalResult Inspect(string label, PlayerProfile owner, string target,
                CartQueryOutputRequest output)
            {
                var sourceBefore = SourceSnapshot(owner);
                var catalogBefore = CatalogSnapshot(owner);
                var marketIndexBefore = C0MarketIndexSnapshot(owner);
                var catalogIndexBefore = C0CatalogIndexSnapshot(owner.catalog);
                var references = L1DCollectSourceObjectGraphReferences(owner);
                var query = L1DQueryInvoke(owner, target, CartQueryInput.Capture(emptyRows),
                    L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly, output, policy, clock,
                    false, false, trace, label);
                trace.Assert(sourceBefore == SourceSnapshot(owner) && catalogBefore == CatalogSnapshot(owner) &&
                    marketIndexBefore == C0MarketIndexSnapshot(owner) &&
                    catalogIndexBefore == C0CatalogIndexSnapshot(owner.catalog) &&
                    references.SetEquals(L1DCollectSourceObjectGraphReferences(owner)),
                    label + " / exact source values, indexes and references remain unchanged");
                return query?.PhysicalResult;
            }

            void Reject(string label, PlayerProfile baseline, string target, Action<PlayerProfile> alter,
                string expectedError)
            {
                var owner = CartPreviewLiteralTestClone.Copy(baseline);
                alter(owner);
                var output = new CartQueryOutputRequest(new[] { target }, includeProposed: true);
                var actual = Inspect(label, owner, target, output);
                trace.Assert(actual != null && !actual.Success && actual.Current == null && actual.Proposed == null &&
                    actual.ApplyResult == null && actual.ErrorStage == CartQueryErrorStage.PhysicalResolve &&
                    actual.ErrorIndex == -1 && actual.ErrorType == typeof(InvalidOperationException).FullName &&
                    actual.ErrorParameterName == null && actual.ErrorMessage == expectedError,
                    label + " / fitted-state rejection without a partial preview / " +
                    actual?.ErrorMessage + "@" + actual?.ErrorStage + "/" + actual?.ErrorIndex);
            }

            var detached = CartPreviewLiteralTestClone.Copy(source);
            var detachedCar = detached.cars.Single(car => car.instanceId == carId);
            var storedEngine = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(detached, carId);
            trace.Assert(string.IsNullOrEmpty(detachedCar.engineAssemblyId) &&
                string.IsNullOrEmpty(storedEngine.parentVehicleId) && storedEngine.storageId == SharedInventory.Storage,
                "no-engine fixture uses the actual detach operation and retains the engine in storage");
            foreach (bool empty in new[] { false, true })
            {
                if (empty)
                    foreach (var binding in detachedCar.installed.slots.ToArray())
                        PartOperations.Remove(detached, carId, (PartCategory)Enum.Parse(typeof(PartCategory), binding.slot));
                int expectedCount = detachedCar.installed.slots.Count;
                trace.Assert(empty ? expectedCount == 0 : expectedCount > 0,
                    "detached chassis has the intended actual fitted component count / " + expectedCount);
                var output = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true,
                    includeProposed: true, runUnassistedProbe: empty);
                string label = empty ? "empty-authored-chassis" : "detached-authored-chassis";
                var actual = Inspect(label, detached, carId, output);
                var previews = (actual?.Current ?? Array.Empty<CartPhysicalPreview>())
                    .Concat(actual?.Proposed ?? Array.Empty<CartPhysicalPreview>()).ToArray();
                trace.Assert(actual?.Success == true && previews.Length == 2 && previews.All(preview =>
                    preview.EngineIdentity == null && !preview.Build.Drivable &&
                    preview.Build.Components?.Length == expectedCount && preview.Inspection.ProbeComplete == empty),
                    label + " / Current and Proposed use the actual chassis with no generated hardware");
                var frozen = CartPreviewLiteralTestClone.Copy(detached);
                L1DComparePhysical(trace, label, actual, frozen, carId, emptyRows, policy, output);
            }

            const string wrongPiston = "Installed member type does not match Pistons. Reset incompatible save.";
            Reject("base-engine-member", source, carId, owner =>
            {
                var part = Fitted(owner, carId, PartCategory.Pistons);
                var first = part.condition.elements[0];
                var members = part.condition.elements.Cast<EngineElement>().ToList();
                members[0] = new EngineElement { id = first.id, role = first.role, cylinder = first.cylinder,
                    valve = first.valve, health = first.health, definitionId = first.definitionId };
                part.condition.elements = members.ToArray();
            }, wrongPiston);
            Reject("wrong-category-engine-member", source, carId, owner =>
            {
                var part = Fitted(owner, carId, PartCategory.Pistons);
                var members = part.condition.elements.Cast<EngineElement>().ToList();
                members[0] = Fitted(owner, carId, PartCategory.Rods).condition.elements[0];
                part.condition.elements = members.ToArray();
            }, wrongPiston);
            Reject("missing-existing-pistons", source, carId,
                owner => Fitted(owner, carId, PartCategory.Pistons).condition.elements = Array.Empty<EngineElement>(),
                "Inspection cannot initialize missing fitted Pistons members.");
            Reject("partial-existing-pistons", source, carId, owner =>
            {
                var part = Fitted(owner, carId, PartCategory.Pistons);
                part.condition.elements = part.condition.elements.Skip(1).ToArray();
            }, "Inspection has incomplete fitted Pistons members.");
            Reject("wrong-fault-on-piston", source, carId,
                owner => Fitted(owner, carId, PartCategory.Pistons).condition.elements[0].fault = ElementFault.WeakSpring,
                "Inspection fitted Pistons contains an invalid member condition or fault.");
            Reject("missing-existing-tires", source, carId,
                owner => Fitted(owner, carId, PartCategory.Tires).condition.elements = Array.Empty<EngineElement>(),
                "Inspection cannot initialize missing fitted Tires members.");
            Reject("dangling-fitted-binding", source, carId,
                owner => owner.parts.Remove(Fitted(owner, carId, PartCategory.Exhaust)),
                "Inspection binding has no fitted component.");

            var qualified = CartPreviewLiteralTestClone.Copy(source);
            var fuelAndWet = qualified.vehicleStock.listings.Where(offer => !offer.used).ToArray();
            var diesel = fuelAndWet.FirstOrDefault(offer => offer.parts.Any(part => part.slot == nameof(PartCategory.GlowPlugs)));
            var wet = fuelAndWet.FirstOrDefault(offer => offer.parts.Any(part => part.slot == nameof(PartCategory.Clutch) &&
                qualified.catalog.Find(part.definitionId).clutchEnvironment == ClutchEnvironment.Wet));
            trace.Assert(diesel != null && wet != null, "concrete fitted tests use actual authored glow-plug and wet-clutch vehicles");
            if (diesel == null || wet == null) return;

            string dieselId = VehicleCollection.Buy(qualified, qualified.catalog, diesel);
            string wetId = ReferenceEquals(wet, diesel) ? dieselId : VehicleCollection.Buy(qualified, qualified.catalog, wet);
            var tire = (TireCondition)Fitted(qualified, carId, PartCategory.Tires).condition.elements[0];
            tire.consumedLife = 1;
            trace.Assert(tire.health > 0 && !tire.failed && tire.Failed,
                "fitted tire failure depends on the TireCondition override for consumed life");
            var types = new HashSet<string>(StringComparer.Ordinal);
            foreach (string target in new[] { carId, dieselId, wetId }.Distinct(StringComparer.Ordinal))
            {
                string label = "authored-fitted-member-types/" + qualified.cars.Single(car => car.instanceId == target).vehicleId;
                var output = new CartQueryOutputRequest(new[] { target }, includeCurrent: true);
                var actual = Inspect(label, qualified, target, output);
                var fitted = actual?.Current?.SingleOrDefault();
                trace.Assert(actual?.Success == true && fitted != null, label + " / valid fitted state reaches inspection");
                if (fitted == null) continue;
                foreach (var member in fitted.Build.Components.SelectMany(component =>
                    component.Part.Condition.Elements ?? Array.Empty<CartApplyElementSnapshot>()))
                    types.Add(member.TypeName);
                if (target == carId)
                    trace.Assert(fitted.Build.Warnings.Contains("Front left tire failed"),
                        "inspection uses TireCondition.Failed for the actual front-left tire");
            }
            var expectedTypes = new[] { typeof(PistonElement), typeof(ConnectingRodElement),
                typeof(PistonRingElement), typeof(BearingElement), typeof(ValveElement), typeof(ValveSpringElement),
                typeof(ValveSealElement), typeof(FollowerElement), typeof(WheelElement), typeof(TireCondition),
                typeof(IgnitionElement), typeof(SparkPlugElement), typeof(GlowPlugElement), typeof(FuelSystemElement) };
            trace.Assert(types.SetEquals(expectedTypes.Select(type => type.FullName)),
                "inspection captures all fourteen registered concrete fitted member types / " +
                string.Join(", ", expectedTypes.Where(type => !types.Contains(type.FullName)).Select(type => type.Name)));

            Reject("missing-existing-wet-clutch-fluid", qualified, wetId,
                owner => Fitted(owner, wetId, PartCategory.Clutch).condition.ClearClutch(),
                "Inspection requires captured wet-clutch fluid.");
            Reject("invalid-existing-wet-clutch-fluid", qualified, wetId,
                owner => Fitted(owner, wetId, PartCategory.Clutch).condition.clutch.oilLitres = -1,
                "Inspection has invalid fitted wet-clutch fluid.");
        }

        static void L1DQueryFourPurposeMatrix(Trace trace, bool physicalOnly = false)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, 20261104u);
            var car = source.cars.Find(value => value != null && value.instanceId == carId);
            var set = car == null ? null : FindOffer(source, car, PartCategory.HeadIntake, false);
            trace.Assert(set != null, "four-purpose purchase vectors use an actual authored stocked HeadIntake offer");
            if (set == null) { trace.Add("OPEN|four-purpose-purchase-vectors|no actual authored offer"); return; }

            var vectors = new System.Collections.Generic.List<Tuple<string, PartCartLine[]>>();
            vectors.Add(Tuple.Create("empty-rows", Array.Empty<PartCartLine>()));
            vectors.Add(Tuple.Create("new-set", new[] { new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 } }));
            vectors.Add(Tuple.Create("new-set-quantity-99", new[] { new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 99 } }));

            var unitDefinition = source.catalog.parts.Where(definition => definition != null && definition.price >= 0 &&
                    definition.reputationRequired <= source.reputation && source.catalog.Fits(source.catalog.Spec(car.vehicleId), definition))
                .OrderBy(definition => definition.id, StringComparer.Ordinal)
                .FirstOrDefault(definition => InventoryUnits.Roles(source, car, definition).Any(role =>
                    InventoryUnits.Positions(source, car, definition.id, role).Length > 0));
            if (unitDefinition != null)
            {
                string role = InventoryUnits.Roles(source, car, unitDefinition).First(value =>
                    InventoryUnits.Positions(source, car, unitDefinition.id, value).Length > 0);
                string position = InventoryUnits.Positions(source, car, unitDefinition.id, role)[0];
                vectors.Add(Tuple.Create("new-units-install-authored-position", new[] { new PartCartLine {
                    action = CartAction.NewUnits, definitionId = unitDefinition.id, role = role, quantity = 1,
                    install = true, positions = new System.Collections.Generic.List<string> { position } } }));
            }
            else trace.Add("OPEN|new-units-purpose-vector|no actual compatible authored modeled unit position");

            uint usedPartSeed = 20261105u;
            DealerStock usedPart = null;
            try { usedPart = CartPreviewCharacterizationFixtures.AddUsedPart(source, "l1d-query/matrix-used-part", ref usedPartSeed); }
            catch (Exception error) { trace.Add("OPEN|used-part-purpose-vector|" + C0Error(error)); }
            if (usedPart?.part != null)
                vectors.Add(Tuple.Create("buy-used-actual-part", new[] { new PartCartLine { action = CartAction.BuyUsed,
                    definitionId = usedPart.DefinitionId, assetId = usedPart.Id, quantity = 1 } }));
            else trace.Add("OPEN|used-part-purpose-vector|no actual dealer part fixture");

            DealerStock usedUnit = null;
            if (unitDefinition != null)
            {
                uint usedUnitSeed = 20261106u;
                try { usedUnit = CartPreviewCharacterizationFixtures.AddUsedUnit(source, "l1d-query/matrix-used-unit", ref usedUnitSeed); }
                catch (Exception error) { trace.Add("OPEN|used-unit-purpose-vector|" + C0Error(error)); }
            }
            if (usedUnit?.unit?.element != null)
                vectors.Add(Tuple.Create("buy-used-actual-unit", new[] { new PartCartLine { action = CartAction.BuyUsed,
                    definitionId = usedUnit.DefinitionId, assetId = usedUnit.Id, role = usedUnit.unit.element.role, quantity = 1 } }));
            else trace.Add("OPEN|used-unit-purpose-vector|no actual dealer unit fixture");

            string loosePartId = PartOperations.Buy(source, source.catalog, carId, set.id, false);
            trace.Assert(!string.IsNullOrWhiteSpace(loosePartId) && source.parts.Any(item => item != null && item.instanceId == loosePartId),
                "sale vector uses an actual owned loose authored part");
            if (!string.IsNullOrWhiteSpace(loosePartId))
            {
                vectors.Add(Tuple.Create("sale-only", new[] { new PartCartLine { action = CartAction.SellPart,
                    assetId = loosePartId, quantity = 1 } }));
                vectors.Add(Tuple.Create("sale-first-then-purchase", new[] {
                    new PartCartLine { action = CartAction.SellPart, assetId = loosePartId, quantity = 1 },
                    new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 } }));
                vectors.Add(Tuple.Create("purchase-first-then-sale", new[] {
                    new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 },
                    new PartCartLine { action = CartAction.SellPart, assetId = loosePartId, quantity = 1 } }));
                vectors.Add(Tuple.Create("sale-ignored-by-physical", new[] {
                    new PartCartLine { action = CartAction.SellPart, assetId = loosePartId, quantity = 1 } }));
            }
            else trace.Add("OPEN|sale-only and sale-order vectors|actual loose part unavailable");

            string moveId = PartOperations.Buy(source, source.catalog, carId, set.id, false);
            trace.Assert(!string.IsNullOrWhiteSpace(moveId) && source.parts.Any(item => item != null && item.instanceId == moveId),
                "Move vector uses a second actual owned loose authored part");
            if (!string.IsNullOrWhiteSpace(moveId))
                vectors.Add(Tuple.Create("move-to-storage", new[] { new PartCartLine { action = CartAction.Move,
                    assetId = moveId, quantity = 1, destination = InventoryKind.Storage, destinationId = SharedInventory.Storage } }));
            else trace.Add("OPEN|Move vector|actual loose part unavailable");

            vectors.Add(Tuple.Create("late-invalid-action", new[] {
                new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 },
                new PartCartLine { action = (CartAction)999, definitionId = set.id, quantity = 1 } }));
            vectors.Add(Tuple.Create("null-row", new PartCartLine[] { null }));

            if (!physicalOnly)
                foreach (var vector in vectors)
                    foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                        CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                        L1DQueryDifferentialCase(trace, source, carId, vector.Item1, vector.Item2, purpose,
                            CartQueryOutputRequest.None);

            var partialBaseline = CartPreviewLiteralTestClone.Copy(source);
            var partialCar = partialBaseline.cars.Find(value => value != null && value.instanceId == carId);
            var partialOffer = partialCar == null ? null : FindOffer(partialBaseline, partialCar, PartCategory.Tires, false);
            var partialDefinition = partialOffer == null ? null : partialBaseline.catalog.Find(partialOffer.id);
            var partialStock = partialBaseline.inventory.market.parts.FirstOrDefault(value => value != null &&
                value.definitions != null && partialOffer != null && value.definitions.Contains(partialOffer.id));
            int requiredSetUnits = partialCar == null || partialDefinition == null ? 0 :
                InventoryUnits.Count(partialBaseline, partialCar, partialDefinition);
            if (partialStock != null && requiredSetUnits > 1)
            {
                partialStock.units = Math.Min(partialStock.units, 2);
                if (!physicalOnly)
                {
                    var partialRows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 } };
                    foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                        CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                        L1DQueryDifferentialCase(trace, partialBaseline, carId, "new-set-partial-market-stock", partialRows,
                            purpose, CartQueryOutputRequest.None);
                    trace.Add("PARTIAL_STOCK_VECTOR|definition=" + set.id + "|required=" + requiredSetUnits +
                        "|available=" + partialStock.units + "|purposes=4");
                }
            }
            else if (!physicalOnly)
                trace.Add("OPEN|partial-stock purchase vector|authored tire-set offer has no multi-unit demand / stock row");

            // Explicit target capture verifies Current-before/Proposed-after presence and requested ordering.
            var requested = new CartQueryOutputRequest(new[] { carId, carId }, includeCurrent: true, includeProposed: true);
            L1DQueryDifferentialCase(trace, source, carId, "physical-current-proposed-duplicate-targets",
                new[] { new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 } },
                CartQueryPurpose.PhysicalOnly, requested);
            trace.Assert(requested.TargetCarIds.Length == 2 && requested.TargetCarIds[0] == carId &&
                requested.TargetCarIds[1] == carId && requested.IncludeCurrent && requested.IncludeProposed,
                "caller-owned inspection request retains exact duplicate target order and flags after evaluation");
            L1DQueryDifferentialCase(trace, source, carId, "physical-explicit-empty-targets",
                Array.Empty<PartCartLine>(), CartQueryPurpose.PhysicalOnly,
                new CartQueryOutputRequest(Array.Empty<string>(), includeCurrent: true, includeProposed: true));
            L1DQueryDifferentialCase(trace, source, carId, "physical-forward-unassisted-probe-flag",
                new[] { new PartCartLine { action = CartAction.NewSet, definitionId = set.id, quantity = 1 } },
                CartQueryPurpose.PhysicalOnly,
                new CartQueryOutputRequest(new[] { carId }, includeProposed: true, runUnassistedProbe: true));
            var installDefinition = source.catalog.Find(set.id);
            bool installCompatible = installDefinition != null && source.catalog.Fits(
                source.catalog.Spec(car.vehicleId), installDefinition);
            trace.Assert(installCompatible,
                "physical installed-purchase preview uses the actual authored offer only when it fits the actual vehicle");
            if (installCompatible)
            {
                var installRows = new[] { new PartCartLine { action = CartAction.NewSet,
                    definitionId = set.id, quantity = 1, install = true } };
                var installOutput = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true);
                L1DQueryDifferentialCase(trace, source, carId,
                    "physical-installed-newset-current-proposed-virtual-identity", installRows,
                    CartQueryPurpose.PhysicalOnly, installOutput);
                var installFixture = C0BuildFixture(source, carId, installRows, C0CatalogShape.Warm);
                var installResult = L1DQueryInvoke(installFixture.Live, carId,
                    CartQueryInput.Capture(installFixture.LiveRows), L1DQueryEmptyReservations(),
                    CartQueryPurpose.PhysicalOnly, installOutput, ValuationPolicy.Defaults(),
                    new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false,
                    trace, "physical-installed-newset-current-proposed-virtual-identity/explicit-token-check");
                var installedComponents = installResult?.PhysicalResult?.Proposed?.FirstOrDefault()?.Build?.Components;
                trace.Assert(installResult?.PhysicalResult?.Success == true && installedComponents != null &&
                    installedComponents.Any(component => component != null && component.DefinitionId == set.id &&
                        component.Identity.IsVirtual),
                    "installed NewSet Proposed snapshot carries the virtual identity for the actual installed part");
            }
            else trace.Add("OPEN|physical installed-purchase snapshot|actual authored offer does not fit selected vehicle");
            trace.Add("FOUR_PURPOSE_MATRIX|vectors=" + vectors.Count.ToString(CultureInfo.InvariantCulture) +
                "|purposes=4|targets=duplicate-ordered|fixture=authored starter + actual part identities");
        }

        static void L1DQueryRemainingBlockAndDuplicateVectors(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, 20261115u);
            var car = source.cars.Find(value => value != null && value.instanceId == carId);
            var purchase = car == null ? null : FindOffer(source, car, PartCategory.HeadIntake, false);
            if (purchase == null)
            {
                trace.Add("OPEN|remaining duplicate/block vectors|actual authored HeadIntake offer unavailable");
                trace.Assert(false, "remaining vectors have an actual authored purchase offer");
                return;
            }

            var repeatedOfferRows = new[]
            {
                new PartCartLine { action = CartAction.NewSet, definitionId = purchase.id, quantity = 1 },
                new PartCartLine { action = CartAction.NewSet, definitionId = purchase.id, quantity = 1 }
            };
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, source, carId, "duplicate-authored-offer-rows", repeatedOfferRows,
                    purpose, CartQueryOutputRequest.None, CartQueryErrorStage.TotalRow, 1);

            var unitDefinition = source.catalog.parts.Where(definition => definition != null && definition.price >= 0 &&
                    definition.reputationRequired <= source.reputation && source.catalog.Fits(source.catalog.Spec(car.vehicleId), definition))
                .OrderBy(definition => definition.id, StringComparer.Ordinal)
                .FirstOrDefault(definition => InventoryUnits.Roles(source, car, definition).Any(role =>
                    InventoryUnits.Positions(source, car, definition.id, role).Length > 0));
            string repeatedPosition = null;
            string role = null;
            if (unitDefinition != null)
            {
                role = InventoryUnits.Roles(source, car, unitDefinition).FirstOrDefault(value =>
                    InventoryUnits.Positions(source, car, unitDefinition.id, value).Length > 0);
                repeatedPosition = InventoryUnits.Positions(source, car, unitDefinition.id, role).FirstOrDefault();
            }
            if (string.IsNullOrEmpty(repeatedPosition))
            {
                trace.Add("OPEN|remaining duplicate position vector|no actual compatible authored modeled position");
                trace.Assert(false, "duplicate-position vector has an actual authored fitted position");
            }
            else
            {
                var duplicatePositions = new[] { new PartCartLine { action = CartAction.NewUnits,
                    definitionId = unitDefinition.id, role = role, quantity = 2, install = true,
                    positions = new System.Collections.Generic.List<string> { repeatedPosition, repeatedPosition } } };
                foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                    CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                    L1DQueryDifferentialCase(trace, source, carId, "duplicate-actual-unit-install-position",
                        duplicatePositions, purpose, CartQueryOutputRequest.None, CartQueryErrorStage.TotalRow, 0);
            }

            var actualBlocks = L1DQueryAuthoredBlocks(source, car);
            if (actualBlocks.Length == 0)
            {
                trace.Add("OPEN|remaining block vectors|no distinct compatible authored CylinderBlock");
                trace.Assert(false, "block readiness vector has an actual distinct compatible authored CylinderBlock");
                return;
            }

            string unpreparedBlockId = null;
            foreach (var definition in actualBlocks)
            {
                var rows = new[] { new PartCartLine { action = CartAction.NewSet,
                    definitionId = definition.id, quantity = 1, install = true, preparedBlock = false } };
                var enabled = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(CartPreviewLiteralTestClone.Copy(source), carId,
                    rows, ValuationPolicy.Defaults(), CartPreviewCharacterizationFixtures.FixedNowTicks,
                    true, false, null));
                var disabled = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(CartPreviewLiteralTestClone.Copy(source), carId,
                    rows, ValuationPolicy.Defaults(), CartPreviewCharacterizationFixtures.FixedNowTicks,
                    false, false, null));
                if (enabled.Error is InvalidOperationException &&
                    enabled.Error.Message == "Prepare the block and its required components before installation." &&
                    disabled.Error == null)
                { unpreparedBlockId = definition.id; break; }
            }
            if (unpreparedBlockId == null)
            {
                trace.Add("OPEN|unprepared/validateBlocks=false block vector|no actual authored block passes frozen availability and guard controls");
                trace.Assert(false, "unprepared and validateBlocks=false vectors use an actual stocked authored block");
            }
            else
            {
                var unpreparedRows = new[] { new PartCartLine { action = CartAction.NewSet,
                    definitionId = unpreparedBlockId, quantity = 1, install = true, preparedBlock = false } };
                foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                    CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                    L1DQueryDifferentialCase(trace, source, carId, "unprepared-authored-cylinder-block", unpreparedRows,
                        purpose, CartQueryOutputRequest.None,
                        purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined
                            ? CartQueryErrorStage.TotalPostpass : (CartQueryErrorStage?)null,
                        purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined ? -2 : (int?)null);
                foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
                    L1DQueryDifferentialCase(trace, source, carId, "unprepared-block-readiness-disabled", unpreparedRows,
                        purpose, CartQueryOutputRequest.None, validateBlocksOverride: false);
            }
            string blockProbeBefore = SourceSnapshot(source);
            object[] blockProbeReferences = C0ProfileReferences(source);
            string readyPreparedBlockId = L1DQueryFindReadyBlock(source, carId, actualBlocks);
            trace.Assert(blockProbeBefore == SourceSnapshot(source) && C0SameReferences(blockProbeReferences, C0ProfileReferences(source)),
                "independent frozen block-selection probes preserve the actual authored owner values and references");
            if (readyPreparedBlockId == null)
            {
                trace.Add("OPEN|prepared block success|frozen oracle found no actual authored block with complete readiness");
                trace.Assert(false, "prepared block success uses a real authored block and frozen Total success");
            }
            else
            {
                var preparedSuccess = new[] { new PartCartLine { action = CartAction.NewSet,
                    definitionId = readyPreparedBlockId, quantity = 1, install = true, preparedBlock = true } };
                foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
                    L1DQueryDifferentialCase(trace, source, carId, "prepared-authored-block-ready",
                        preparedSuccess, purpose, CartQueryOutputRequest.None, expectedBlockTargetIds: new[] { carId });

                string movedRequiredPartId = null;
                PartCartLine[] preparedIncompleteRows = null;
                foreach (var binding in car.installed.slots)
                {
                    if (binding == null || string.IsNullOrEmpty(binding.partInstanceId)) continue;
                    var actualInstalledPart = source.parts.FirstOrDefault(part => part != null &&
                        part.instanceId == binding.partInstanceId && part.location != PartLocation.Inventory);
                    if (actualInstalledPart == null) continue;
                    var candidateRows = new[]
                    {
                        new PartCartLine { action = CartAction.Move, assetId = actualInstalledPart.instanceId,
                            destination = InventoryKind.Storage, destinationId = SharedInventory.Storage, quantity = 1 },
                        new PartCartLine { action = CartAction.NewSet, definitionId = readyPreparedBlockId,
                            quantity = 1, install = true, preparedBlock = true }
                    };
                    var enabled = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(
                        CartPreviewLiteralTestClone.Copy(source), carId, candidateRows, ValuationPolicy.Defaults(),
                        CartPreviewCharacterizationFixtures.FixedNowTicks, true, false, null));
                    var disabled = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(
                        CartPreviewLiteralTestClone.Copy(source), carId, candidateRows, ValuationPolicy.Defaults(),
                        CartPreviewCharacterizationFixtures.FixedNowTicks, false, false, null));
                    if (disabled.Error == null && enabled.Error is InvalidOperationException &&
                        enabled.Error.Message.StartsWith("Block preparation is incomplete: ", StringComparison.Ordinal))
                    {
                        movedRequiredPartId = actualInstalledPart.instanceId;
                        preparedIncompleteRows = candidateRows;
                        break;
                    }
                }
                trace.Assert(blockProbeBefore == SourceSnapshot(source) && C0SameReferences(blockProbeReferences, C0ProfileReferences(source)),
                    "frozen required-part removal probes preserve source values and references");
                if (preparedIncompleteRows == null)
                {
                    trace.Add("OPEN|prepared block rejection|no actual installed part move yields frozen readiness-incomplete error while validateBlocks=false succeeds");
                    trace.Assert(false, "prepared block rejection removes an actual required installed part and has a frozen incomplete result");
                }
                else
                {
                    trace.Assert(source.parts.Any(part => part != null && part.instanceId == movedRequiredPartId) &&
                        car.installed.slots.Any(binding => binding != null && binding.partInstanceId == movedRequiredPartId),
                        "prepared incomplete control moves an actual component from the target car's installed bindings");
                    foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
                    {
                        L1DQueryDifferentialCase(trace, source, carId, "prepared-authored-block-moved-required-part-incomplete",
                            preparedIncompleteRows, purpose, CartQueryOutputRequest.None,
                            CartQueryErrorStage.TotalPostpass, -2);
                        L1DQueryDifferentialCase(trace, source, carId, "prepared-authored-block-moved-part-readiness-disabled",
                            preparedIncompleteRows, purpose, CartQueryOutputRequest.None,
                            validateBlocksOverride: false);
                    }
                }
            }

            CartPreviewCharacterizationFixtures.CreateNormalized(out var malformed, out var malformedCarId, 20261116u);
            var malformedCar = malformed.cars.Find(value => value != null && value.instanceId == malformedCarId);
            var looseDefinition = malformedCar == null ? null : FindOffer(malformed, malformedCar, PartCategory.HeadIntake, false);
            if (malformedCar == null || looseDefinition == null)
            {
                trace.Add("OPEN|malformed/no-heal sale validation|actual normalized sale fixture unavailable");
                trace.Assert(false, "malformed/no-heal vector begins from an actual authored sale fixture");
            }
            else
            {
                string assetId = PartOperations.Buy(malformed, malformed.catalog, malformedCarId, looseDefinition.id, false);
                var installed = malformedCar.installed.slots.FirstOrDefault();
                var installedPart = installed == null ? null : malformed.parts.FirstOrDefault(value =>
                    value != null && value.instanceId == installed.partInstanceId);
                if (string.IsNullOrWhiteSpace(assetId) || installedPart == null)
                {
                    trace.Add("OPEN|malformed/no-heal sale validation|actual owned loose or installed part unavailable");
                    trace.Assert(false, "malformed/no-heal vector has actual owned loose and installed parts");
                }
                else
                {
                    installedPart.condition = null;
                    var malformedSale = new[] { new PartCartLine { action = CartAction.SellPart,
                        assetId = assetId, quantity = 1 } };
                    foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
                        L1DQueryDifferentialCase(trace, malformed, malformedCarId,
                            "malformed-installed-condition-sale-validation-no-heal", malformedSale, purpose,
                            CartQueryOutputRequest.None, CartQueryErrorStage.TotalRow, 0);
                }
            }
            L1DQueryMalformedSourceNoHealVectors(trace, source, carId, purchase);
           trace.Add("QUERY_REMAINING_VECTORS|duplicate-offer=4modes|duplicate-actual-position=4modes|block=actual-authored-frozen-selected|malformed=target,rebuild,stock,loose-sale,installed-condition-no-heal");
        }

        static void L1DQueryMalformedSourceNoHealVectors(Trace trace, PlayerProfile source, string carId,
            PartDefinition purchase)
        {
            var purchaseRows = new[] { new PartCartLine { action = CartAction.NewSet,
                definitionId = purchase.id, quantity = 1 } };
            L1DQueryDifferentialCase(trace, source, null, "malformed-guard-null-target-no-heal",
                purchaseRows, CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None,
                CartQueryErrorStage.TotalSetup, -1);

            var rebuilding = CartPreviewLiteralTestClone.Copy(source);
            var rebuildingCar = rebuilding.cars.Find(value => value != null && value.instanceId == carId);
            if (rebuildingCar == null)
            {
                trace.Add("OPEN|malformed rebuild guard|actual target car unavailable");
                trace.Assert(false, "rebuild guard fixture retains the actual target car");
            }
            else
            {
                rebuildingCar.engineRebuild = new EngineRebuildJob { active = true };
                L1DQueryDifferentialCase(trace, rebuilding, carId, "active-rebuild-guard-no-heal",
                    purchaseRows, CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None,
                    CartQueryErrorStage.TotalSetup, -1);
            }

            var malformedStock = CartPreviewLiteralTestClone.Copy(source);
            malformedStock.inventory.market.parts.Insert(0, null);
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, malformedStock, carId, "malformed-null-market-row-no-heal",
                    purchaseRows, purpose, CartQueryOutputRequest.None);

            CartPreviewCharacterizationFixtures.CreateNormalized(out var malformedSale, out var saleCarId, 20261116u);
            var saleCar = malformedSale.cars.Find(value => value != null && value.instanceId == saleCarId);
            var saleOffer = saleCar == null ? null : FindOffer(malformedSale, saleCar, PartCategory.HeadIntake, false);
            if (saleCar == null || saleOffer == null)
            {
                trace.Add("OPEN|malformed sale metadata|actual authored loose-part offer unavailable");
                trace.Assert(false, "malformed sale metadata vector starts from an actual owned-part offer");
                return;
            }
            string assetId = PartOperations.Buy(malformedSale, malformedSale.catalog, saleCarId, saleOffer.id, false);
            var salePart = malformedSale.parts.FirstOrDefault(value => value != null && value.instanceId == assetId);
            if (string.IsNullOrWhiteSpace(assetId) || salePart == null)
            {
                trace.Add("OPEN|malformed sale metadata|actual loose owned part unavailable");
                trace.Assert(false, "malformed sale metadata vector has an actual owned loose part");
                return;
            }
            salePart.location = (PartLocation)999;
            var saleRows = new[] { new PartCartLine { action = CartAction.SellPart, assetId = assetId, quantity = 1 } };
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, malformedSale, saleCarId, "malformed-loose-sale-metadata-no-heal",
                    saleRows, purpose, CartQueryOutputRequest.None, CartQueryErrorStage.TotalRow, 0);

            CartPreviewCharacterizationFixtures.CreateNormalized(out var malformedInstalled, out var installedCarId, 20261117u);
            var installedCar = malformedInstalled.cars.Find(value => value != null && value.instanceId == installedCarId);
            var installedOffer = installedCar == null ? null : FindOffer(malformedInstalled, installedCar, PartCategory.HeadIntake, false);
            if (installedCar == null || installedOffer == null)
            {
                trace.Add("OPEN|malformed installed condition|actual owned-part offer unavailable");
                trace.Assert(false, "installed-condition vector starts from an actual sale fixture");
                return;
            }
            string installedSaleId = PartOperations.Buy(malformedInstalled, malformedInstalled.catalog,
                installedCarId, installedOffer.id, false);
            var binding = installedCar.installed.slots.FirstOrDefault();
            var installedPart = binding == null ? null : malformedInstalled.parts.FirstOrDefault(value =>
                value != null && value.instanceId == binding.partInstanceId);
            if (string.IsNullOrWhiteSpace(installedSaleId) || installedPart == null)
            {
                trace.Add("OPEN|malformed installed condition|actual loose or installed component unavailable");
                trace.Assert(false, "installed-condition vector has actual loose and installed components");
                return;
            }
            installedPart.condition = null;
            var installedSaleRows = new[] { new PartCartLine { action = CartAction.SellPart,
                assetId = installedSaleId, quantity = 1 } };
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, malformedInstalled, installedCarId,
                    "malformed-installed-condition-sale-validation-no-heal", installedSaleRows, purpose,
                    CartQueryOutputRequest.None, CartQueryErrorStage.TotalRow, 0);
        }
        static void L1DQueryInactiveReservationChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, 20261108u);
            var car = source.cars.Find(value => value != null && value.instanceId == carId);
            var definition = car == null ? null : FindOffer(source, car, PartCategory.HeadIntake, false);
            if (definition == null)
            { trace.Add("OPEN|inactive reservation checks|actual authored purchase offer unavailable"); return; }
            var purchase = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, quantity = 1 } };
            var empty = Array.Empty<PartCartLine>();
            var otherCar = "unrelated-cart-car";
            var cases = new[]
            {
                Tuple.Create("wrong-version-unread-lines-and-supply", new CartReservationState { version = 0,
                    carId = otherCar, lines = null, supply = null }),
                Tuple.Create("active-other-car-null-lines-invalid-unused-supply", new CartReservationState { version = 1,
                    carId = otherCar, lines = null, supply = new System.Collections.Generic.List<ReservedPartSupply> {
                        null, new ReservedPartSupply { definitionId = "missing-unused-definition", units = -17, generation = int.MaxValue } } }),
                Tuple.Create("expired-other-car-unread-lines-and-supply", new CartReservationState { version = 1,
                    carId = otherCar, createdRun = -1, expiresRun = -1, lines = null, supply = null })
            };
            foreach (var item in cases)
            {
                var baseline = CartPreviewLiteralTestClone.Copy(source);
                baseline.inventory.cart = item.Item2;
                var rows = item.Item1.StartsWith("expired", StringComparison.Ordinal) ? purchase : empty;
                foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                    CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                    L1DQueryDifferentialCase(trace, baseline, carId, "inactive-reservation-" + item.Item1, rows,
                        purpose, CartQueryOutputRequest.None);
            }

            // Non-acquisition operations must retain legacy laziness when an unrelated market row is malformed.
            var looseId = PartOperations.Buy(source, source.catalog, carId, definition.id, false);
            var moveBaseline = CartPreviewLiteralTestClone.Copy(source);
            moveBaseline.inventory.market.parts.Add(null);
            var move = new[] { new PartCartLine { action = CartAction.Move, assetId = looseId, quantity = 1,
                destination = InventoryKind.Storage, destinationId = SharedInventory.Storage } };
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, moveBaseline, carId, "irrelevant-null-market-row-with-move", move,
                    purpose, CartQueryOutputRequest.None);
            trace.Add("INACTIVE_RESERVATION_MATRIX|states=wrong-version,active-other-car-null-lines-invalid-supply,expired-other-car|purposes=4|unrelatedMarketRow=malformed");
        }

        static void L1DQueryColdTireValidationChecks(Trace trace)
        {
            var viewField = typeof(ComponentCondition).GetField("tireView",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            trace.Assert(viewField != null, "cold tire checks can observe the private cache without invoking its getter");
            if (viewField == null) return;

            bool MakeCold(PartInstance part)
            {
                var elements = part?.condition?.elements;
                if (elements == null || elements.Length != 4 || elements.Any(member => !(member is TireCondition)))
                    return false;
                var members = new EngineElement[4];
                Array.Copy(elements, members, 4);
                part.condition.elements = members;
                viewField.SetValue(part.condition, null);
                return true;
            }

            void Preserve(string label, PlayerProfile owner, PartInstance[] parts, Action evaluate)
            {
                var before = SourceSnapshot(owner);
                var catalogBefore = CatalogSnapshot(owner);
                var marketIndex = C0MarketIndexSnapshot(owner);
                var catalogIndex = C0CatalogIndexSnapshot(owner.catalog);
                var references = L1DCollectSourceObjectGraphReferences(owner);
                var arrays = parts.Select(part => part.condition.elements).ToArray();
                var views = parts.Select(part => viewField.GetValue(part.condition)).ToArray();
                var members = arrays.Select(array => array.ToArray()).ToArray();
                evaluate();
                bool stable = before == SourceSnapshot(owner) && catalogBefore == CatalogSnapshot(owner) &&
                    marketIndex == C0MarketIndexSnapshot(owner) && catalogIndex == C0CatalogIndexSnapshot(owner.catalog) &&
                    references.SetEquals(L1DCollectSourceObjectGraphReferences(owner));
                for (int i = 0; i < parts.Length; i++)
                {
                    stable &= ReferenceEquals(arrays[i], parts[i].condition.elements) &&
                        ReferenceEquals(views[i], viewField.GetValue(parts[i].condition));
                    stable &= members[i].Select((member, index) =>
                        ReferenceEquals(member, parts[i].condition.elements[index])).All(same => same);
                }
                trace.Assert(stable, label + " / exact source values, indexes, member identities and tire cache are preserved");
            }

            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out string carId, 20261127u);
            var car = source.cars.Single(value => value.instanceId == carId);
            var offer = FindOffer(source, car, PartCategory.Tires, false);
            var binding = car.installed.slots.FirstOrDefault(value => value.slot == PartCategory.Tires.ToString());
            trace.Assert(offer != null && binding != null, "tire sale uses a compatible offer and an actual installed set");
            if (offer == null || binding == null) return;
            string soldId = binding.partInstanceId;
            PartOperations.Remove(source, carId, PartCategory.Tires);
            var sold = source.parts.Single(value => value.instanceId == soldId);
            bool soldReady = sold.location == PartLocation.Inventory && MakeCold(sold);
            trace.Assert(soldReady,
                "removing the installed tires places the actual four-member set in storage");
            if (!soldReady) return;

            DealerStock dealer = null;
            var spec = source.catalog.Spec(car.vehicleId);
            uint seed = 0x61d2b1u;
            for (int attempt = 0; attempt < 16 && dealer == null; attempt++)
            {
                int start = source.inventory.dealer.Count;
                PartsMarket.AddUsedSupply(source, spec, offer, "l1d/used-tires/" + attempt, ref seed);
                dealer = source.inventory.dealer.Skip(start).FirstOrDefault(row => row.part != null);
            }
            bool dealerReady = dealer != null && MakeCold(dealer.part);
            trace.Assert(dealerReady, "used stock factory supplies a cold four-member dealer set");
            if (!dealerReady) return;
            var engine = PartsMarket.CreateEngineOffer(source, car.vehicleId, false, "l1d/tire-engine", ref seed);
            source.inventory.market.engines.Add(engine);

            var validationControl = CartPreviewLiteralTestClone.Copy(source);
            string validationError = MechanicsOwnership.Validate(validationControl, validationControl.catalog);
            trace.Assert(validationError == null, "tire sale baseline passes legacy ownership validation / " + validationError);
            if (validationError != null) return;

            var rows = new[] { new PartCartLine { action = CartAction.SellPart, assetId = soldId, quantity = 1 } };
            var policy = ValuationPolicy.Defaults();
            var now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            foreach (bool warm in new[] { false, true })
            {
                var fixture = C0BuildFixture(source, carId, rows, C0CatalogShape.Warm);
                var tracked = new[] {
                    fixture.Live.parts.Single(part => part.instanceId == soldId),
                    fixture.Live.inventory.dealer.Single(row => row.part?.instanceId == dealer.part.instanceId).part
                };
                var control = new[] {
                    fixture.Frozen.parts.Single(part => part.instanceId == soldId),
                    fixture.Frozen.inventory.dealer.Single(row => row.part?.instanceId == dealer.part.instanceId).part
                };
                bool cold = tracked.Concat(control).All(MakeCold);
                trace.Assert(cold, "sale and dealer fixtures retain their four real members");
                if (!cold) return;
                if (warm)
                {
                    foreach (var part in tracked) _ = part.condition.tires;
                    trace.Assert(tracked.All(part => viewField.GetValue(part.condition) is TireCondition[] array &&
                        array.Length == 4), "populated candidate fixture has four-member cache views before evaluation");
                }
                string label = warm ? "populated-owned-and-dealer-tires" : "cold-owned-and-dealer-tires";
                Preserve(label, fixture.Live, tracked, () =>
                {
                    var result = L1DQueryInvoke(fixture.Live, carId, CartQueryInput.Capture(fixture.LiveRows),
                        L1DQueryEmptyReservations(), CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None,
                        policy, new CartQueryClockInput(now), true, false, trace, label);
                    trace.Assert(result?.TotalResult?.Success == true, label + " reaches a successful loose tire sale quote");
                    L1DCompareTotal(trace, label, result?.TotalResult, source, carId, fixture.Frozen, fixture.FrozenRows, policy);
                });
                trace.Assert(control.All(part => viewField.GetValue(part.condition) is TireCondition[] array &&
                    array.Length == 4), label + " frozen quote reaches both legacy cache writes");
            }

            // Put an actual tire payload on an isolated engine stock part. The frozen
            // validator reaches its tire cache before rejecting the member category.
            var enginePart = engine.parts[0];
            enginePart.condition = sold.condition.Copy();
            var malformed = C0BuildFixture(source, carId, rows, C0CatalogShape.Warm);
            var badPart = malformed.Live.inventory.market.engines.Single(value => value.id == engine.id).parts[0];
            var frozenBadPart = malformed.Frozen.inventory.market.engines.Single(value => value.id == engine.id).parts[0];
            bool malformedCold = MakeCold(badPart) && MakeCold(frozenBadPart);
            trace.Assert(malformedCold, "malformed engine stock carries four actual cold tire members");
            if (!malformedCold) return;
            const string engineLabel = "cold-tires-in-malformed-engine-offer";
            Preserve(engineLabel, malformed.Live, new[] { badPart }, () =>
            {
                var result = L1DQueryInvoke(malformed.Live, carId, CartQueryInput.Capture(malformed.LiveRows),
                    L1DQueryEmptyReservations(), CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, policy,
                    new CartQueryClockInput(now), true, false, trace, engineLabel);
                trace.Assert(result?.TotalResult?.ErrorMessage == "Invalid offered engine component.",
                    "malformed engine offer fails at the reached engine component guard");
                L1DCompareTotal(trace, engineLabel, result?.TotalResult, source, carId, malformed.Frozen,
                    malformed.FrozenRows, policy, CartQueryErrorStage.TotalRow, 0);
            });
            trace.Assert(viewField.GetValue(frozenBadPart.condition) is TireCondition[],
                "frozen malformed engine control reaches the legacy tire cache write");

            var career = PlayerProfile.NewGame(now);
            career.catalog = source.catalog;
            VehicleListings.Initialize(career, career.catalog, 20261127);
            var starter = career.vehicleStock.listings.First(listing => listing.firstStarter);
            var starterTire = starter.parts.First(part => career.catalog.Find(part.definitionId).category == PartCategory.Tires);
            bool starterReady = MakeCold(starterTire);
            trace.Assert(starterReady, "new-career factory supplies an actual starter with four tire members");
            if (!starterReady) return;
            trace.Assert(L1DQueryWarmProofCatalog(career.catalog), "starter listing catalogue can publish a reusable proof");
            foreach (bool fail in new[] { false, true })
            {
                var owner = CartPreviewLiteralTestClone.Copy(career);
                var tire = owner.vehicleStock.listings.First(listing => listing.listingId == starter.listingId)
                    .parts.Single(part => part.instanceId == starterTire.instanceId);
                if (fail) ((TireCondition)tire.condition.elements[0]).health = 0;
                var frozen = CartPreviewLiteralTestClone.Copy(owner);
                var frozenTire = frozen.vehicleStock.listings.First(listing => listing.listingId == starter.listingId)
                    .parts.Single(part => part.instanceId == starterTire.instanceId);
                var expected = VehicleListings.ValidateWithoutProofForChecks(frozen, frozen.catalog);
                string label = fail ? "starter-failed-tire" : "starter-cold-tire";
                trace.Assert(expected == (fail ? "Invalid starter disclosure or condition." : null) &&
                    viewField.GetValue(frozenTire.condition) is TireCondition[],
                    label + " / legacy listing validator reaches the expected tire condition path");
                Preserve(label, owner, new[] { tire }, () =>
                {
                    using (var reader = CartApplyCatalogReaders.Scoped(owner.catalog))
                    {
                        var call = CartQueryReferenceInvoke(() => VehicleListings.ValidateForQuery(owner, reader));
                        trace.Assert(call.Error == null && Equals(call.Value, expected) && call.JsonCalls == 0 &&
                            call.Identities.Count == 0, label + " / exact listing validation result without JSON or new identities");
                    }
                });

                Preserve(label + "/ready-public", owner, new[] { tire }, () =>
                {
                    var call = CartQueryReferenceInvoke(() => VehicleListings.Validate(owner, owner.catalog));
                    trace.Assert(call.Error == null && Equals(call.Value, expected) && call.JsonCalls == 0 &&
                        call.Identities.Count == 0 && VehicleListings.DirectProofMatchesForChecks(owner, owner.catalog) == !fail,
                        label + " / shared public rules keep the exact result, and only valid starter tires seed a certificate");
                });
            }

            var mixedOwner = CartPreviewLiteralTestClone.Copy(career);
            var mixedOffer = mixedOwner.vehicleStock.listings.First(listing => listing.listingId == starter.listingId);
            var mixedTire = mixedOffer.parts.Single(part => part.instanceId == starterTire.instanceId);
            mixedTire.condition.elements[3] = new EngineElement();
            var mixedExpected = CartQueryReferenceInvoke(() => VehicleListings.ValidateWithoutProofForChecks(mixedOwner, mixedOwner.catalog));
            using (var reader = CartApplyCatalogReaders.Scoped(mixedOwner.catalog))
            {
                var publicRead = CartQueryReferenceInvoke(() => VehicleListings.Validate(mixedOwner, mixedOwner.catalog));
                var typedRead = CartQueryReferenceInvoke(() => VehicleListings.ValidateForQuery(mixedOwner, reader));
                trace.Assert(mixedExpected.Error is InvalidOperationException &&
                    publicRead.Error?.GetType() == mixedExpected.Error.GetType() &&
                    typedRead.Error?.GetType() == mixedExpected.Error.GetType() &&
                    publicRead.Error.Message == mixedExpected.Error.Message && typedRead.Error.Message == mixedExpected.Error.Message &&
                    !VehicleListings.DirectProofMatchesForChecks(mixedOwner, mixedOwner.catalog),
                    "mixed starter tire members keep the original exception in both listing readers and never seed a proof");
                mixedOffer.disclosureVersion = 0;
                trace.Assert(VehicleListings.Validate(mixedOwner, mixedOwner.catalog) == "Invalid vehicle disclosure/history." &&
                    VehicleListings.ValidateForQuery(mixedOwner, reader) == "Invalid vehicle disclosure/history.",
                    "both readers reject disclosure metadata before reaching malformed tire members");
            }
        }

        static void L1DQuerySaleValidationLaziness(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, 20261112u);
            var car = source.cars.Find(value => value != null && value.instanceId == carId);
            var offer = car == null ? null : FindOffer(source, car, PartCategory.HeadIntake, false);
            if (offer == null)
            { trace.Add("OPEN|sale-validation-laziness|actual authored offer unavailable"); return; }
            string loosePartId = PartOperations.Buy(source, source.catalog, carId, offer.id, false);
            if (string.IsNullOrEmpty(loosePartId))
            { trace.Add("OPEN|sale-validation-laziness|actual owned loose part unavailable"); return; }
            var baseline = CartPreviewLiteralTestClone.Copy(source);
            baseline.cash = -1;
            var noSale = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = offer.id, quantity = 1 } };
            var sale = new[] { new PartCartLine { action = CartAction.SellPart, assetId = loosePartId, quantity = 1 } };
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, baseline, carId, "invalid-owner-cash-no-sale-validation-is-lazy", noSale,
                    purpose, CartQueryOutputRequest.None);
            foreach (CartQueryPurpose purpose in new[] { CartQueryPurpose.TotalOnly, CartQueryPurpose.FeeOnly,
                CartQueryPurpose.PhysicalOnly, CartQueryPurpose.Combined })
                L1DQueryDifferentialCase(trace, baseline, carId, "invalid-owner-cash-sale-branch-validates-source", sale,
                    purpose, CartQueryOutputRequest.None,
                    purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined
                        ? CartQueryErrorStage.TotalRow : (CartQueryErrorStage?)null,
                    purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined ? 0 : (int?)null);
            trace.Add("SALE_VALIDATION_LAZINESS|invalidCash=-1|noSaleTotalExpected=success|saleTotalExpected=TotalRow/0");
        }

        static void L1DCompactMarketFreshnessChecks(Trace trace, PlayerProfile owner)
        {
            var market = owner.inventory.market;
            var originalRows = market.parts;
            var sourceAliases = originalRows.FirstOrDefault(row => row != null && row.definitions != null && row.definitions.Count >= 2)?.definitions;
            trace.Assert(sourceAliases != null, "compact market freshness has two genuine aliases for flattened multi-alias coverage");
            if (sourceAliases == null) return;

            // Use real product identifiers, with an empty row before a multi-alias
            // row and another multi-alias row at the end to exercise flat offsets.
            var empty = new NewPartStock { units = 1, initialUnits = 2, deliveryPercent = 3, definitions = new List<string>() };
            var middle = new NewPartStock { units = 4, initialUnits = 5, deliveryPercent = 6,
                definitions = new List<string> { sourceAliases[0], sourceAliases[1] } };
            var last = new NewPartStock { units = 7, initialUnits = 8, deliveryPercent = 9,
                definitions = new List<string> { sourceAliases[1], sourceAliases[0] } };
            market.parts = new List<NewPartStock> { empty, middle, last };
            CartQueryProvenanceFence full = null, compact = null;
            void Capture()
            {
                full = new CartQueryProvenanceFence(true);
                compact = new CartQueryProvenanceFence(false);
                full.PinMarket(owner);
                compact.PinMarket(owner);
            }
            void Check(bool expected, string label) =>
                trace.Assert(full.IsCurrent == expected && compact.IsCurrent == expected,
                    "full and compact market proofs agree / " + label);
            try
            {
                Capture();
                Check(true, "original rows include empty and multi-alias spans");
                last.definitions[1] += ":changed";
                Check(false, "last-row final alias ordinal changed");
                last.definitions[1] = sourceAliases[0];
                Check(true, "last-row alias restored");
                last.definitions.Add(sourceAliases[1]);
                Check(false, "last-row alias count changed");
                last.definitions.RemoveAt(last.definitions.Count - 1);
                Check(true, "last-row alias count restored");
                last.units++;
                Check(false, "last-row scalar metadata changed");
                last.units--;
                Check(true, "last-row scalar metadata restored");
                last.initialUnits++;
                Check(false, "last-row initial quantity changed");
                last.initialUnits--;
                last.deliveryPercent++;
                Check(false, "last-row delivery metadata changed");
                last.deliveryPercent--;
                Check(true, "last-row scalar metadata restored");
                var originalAliases = last.definitions;
                last.definitions = new List<string>(originalAliases);
                Check(false, "last-row alias-list identity changed with equal contents");
                last.definitions = originalAliases;
                Check(true, "last-row alias-list identity restored");
                market.parts[2] = new NewPartStock { units = last.units, initialUnits = last.initialUnits,
                    deliveryPercent = last.deliveryPercent, definitions = new List<string>(last.definitions) };
                Check(false, "last-row metadata and alias identities replaced with equal values");
                market.parts[2] = last;
                Check(true, "last-row identities restored");
                market.parts.Add(new NewPartStock { definitions = new List<string>() });
                Check(false, "row count changed after empty final row");
                market.parts.RemoveAt(market.parts.Count - 1);
                Check(true, "row count restored");

                // Both implementations must fail at capture on malformed raw shape,
                // with the same first exception, rather than silently normalizing it.
                last.definitions = null;
                string fullError = null, compactError = null;
                try { new CartQueryProvenanceFence(true).PinMarket(owner); }
                catch (Exception error) { fullError = error.GetType().FullName + "|" + error.Message; }
                try { new CartQueryProvenanceFence(false).PinMarket(owner); }
                catch (Exception error) { compactError = error.GetType().FullName + "|" + error.Message; }
                trace.Assert(!string.IsNullOrEmpty(fullError) && fullError == compactError,
                    "full and compact market capture preserve the same malformed null-definitions failure");
            }
            finally
            {
                market.parts = originalRows;
            }
        }

        static void L1DQueryCartSourceChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out _, WholePartMoveSeed + 2);
            if (!GraphCreateSameModelPair(owner, out var donor, out var target, out string reason))
            {
                trace.Assert(false, "cart source fixture has a distinct matching-model move target / " + reason);
                return;
            }

            var selected = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(owner);
            var detached = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(owner, selected.instanceId);
            var donorPart = WpmInstalledPart(owner, donor, PartCategory.Pistons);
            var targetPart = WpmInstalledPart(owner, target, PartCategory.Pistons);
            var enginePart = WpmEnginePart(owner, detached, PartCategory.Pistons);
            var engineCompanion = WpmEnginePart(owner, detached, PartCategory.Rods);
            var targetMember = targetPart?.condition?.elements?.FirstOrDefault(member => member != null);
            bool fitted = donorPart != null && targetPart != null && enginePart != null && engineCompanion != null && targetMember != null;
            trace.Assert(fitted, "cart source fixture has real fitted donor, destination and detached engine members");
            if (!fitted) return;

            var piston = owner.catalog.Find(targetPart.definitionId);
            var memberOverride = piston.Copy();
            memberOverride.id += "/cart-source-member";
            targetMember.definitionId = memberOverride.id;
            var missingOffer = piston.Copy();
            missingOffer.id += "/cart-source-purchase";
            owner.catalog.parts.Add(memberOverride);
            owner.catalog.parts.Add(missingOffer);
            owner.catalog.RebuildIndexes();

            var stockedOffer = owner.catalog.Find(WpmInstalledPart(owner, donor, PartCategory.Cooling).definitionId);
            var unrelatedOffer = owner.catalog.Find(WpmInstalledPart(owner, donor, PartCategory.Rods).definitionId);
            var stocked = L1BStock(stockedOffer.id);
            var unrelated = L1BStock(unrelatedOffer.id);
            owner.inventory.market = new PartsStockState { generation = 4, parts = new List<NewPartStock> { stocked, unrelated } };

            var carMove = new PartCartLine { action = CartAction.Move, assetId = donorPart.instanceId,
                definitionId = donorPart.definitionId, destination = InventoryKind.Car, destinationId = target.instanceId };
            var rows = new[]
            {
                carMove, carMove,
                new PartCartLine { action = CartAction.Move, assetId = donorPart.instanceId,
                    destination = InventoryKind.Engine, destinationId = detached.instanceId },
                new PartCartLine { action = CartAction.Move, assetId = enginePart.instanceId,
                    destination = InventoryKind.Car, destinationId = target.instanceId },
                new PartCartLine { action = CartAction.NewSet, definitionId = stockedOffer.id },
                new PartCartLine { action = CartAction.NewUnits, definitionId = missingOffer.id }
            };

            long revision = owner.revision, commit = owner.storageCommit;
            int authoringRevision = owner.catalog.AuthoringRevision, generation = owner.inventory.market.generation;
            string sourceBefore = SourceSnapshot(owner);
            var references = NormalizationReferences(owner);
            var stockBefore = L1BSourceState(owner, stockedOffer, missingOffer, memberOverride);
            var rowsBefore = CartRowsSnapshot.Capture(rows);
            var randomBefore = UnityEngine.Random.state;
            var capture = CartQueryReferenceInvoke(() => new PrototypeGame.CartPreviewSources(owner, selected, rows));
            var sources = capture.Value as PrototypeGame.CartPreviewSources;
            trace.Assert(sources != null && capture.Error == null && capture.JsonCalls == 0 && capture.Identities.Count == 0,
                "cart page captures duplicate and cross-target rows without JSON or gameplay identities / " + capture.Error);
            if (sources == null) return;

            void Expect(bool expected, string label)
            {
                var observed = CartQueryReferenceInvoke(() => sources.Matches(owner));
                trace.Assert(observed.Error == null && Equals(observed.Value, expected) && observed.JsonCalls == 0 &&
                    observed.Identities.Count == 0 && owner.revision == revision && owner.storageCommit == commit &&
                    owner.catalog.AuthoringRevision == authoringRevision && owner.inventory.market.generation == generation,
                    "cart page source freshness and purity at the same revision / " + label + " / " + observed.Error);
            }

            void Change(Action change, Action restore, string label)
            {
                change();
                try { Expect(false, label); }
                finally { restore(); }
                Expect(true, label + " restored");
            }

            Expect(true, "unchanged mixed source");
            string paint = donor.paintHex;
            Change(() => donor.paintHex = paint + "-changed", () => donor.paintHex = paint, "non-selected fitted donor");
            string selectedPaint = selected.paintHex;
            Change(() => selected.paintHex = selectedPaint + "-changed", () => selected.paintHex = selectedPaint,
                "selected car omitted from the move rows");
            float targetHealth = targetPart.condition.health;
            Change(() => targetPart.condition.health = targetHealth == .5f ? .75f : .5f, () => targetPart.condition.health = targetHealth,
                "other car's fitted destination part");
            float engineHealth = engineCompanion.condition.health;
            Change(() => engineCompanion.condition.health = engineHealth == .5f ? .75f : .5f,
                () => engineCompanion.condition.health = engineHealth, "detached engine fitted part omitted from the move rows");
            string description = memberOverride.description;
            Change(() => memberOverride.description += " changed", () => memberOverride.description = description,
                "authored definition referenced only by a fitted car member");
            int offerPrice = stockedOffer.price;
            Change(() => stockedOffer.price++, () => stockedOffer.price = offerPrice, "explicit purchase definition");
            int units = stocked.units;
            Change(() => stocked.units--, () => stocked.units = units, "available shelf units");
            Change(() => stocked.definitions.Add(unrelatedOffer.id), () => stocked.definitions.RemoveAt(1), "available shelf aliases");
            Change(() => unrelated.definitions[0] = piston.id, () => unrelated.definitions[0] = unrelatedOffer.id,
                "previously missing offer resolves by product to an existing shelf row");

            trace.Assert(sourceBefore == SourceSnapshot(owner) &&
                NormalizationReferenceDiff(references, NormalizationReferences(owner)).Count == 0 &&
                stockBefore.Same(L1BSourceState(owner, stockedOffer, missingOffer, memberOverride)) &&
                rowsBefore.MatchesRows(rows) && ReferenceEquals(rows[0], rows[1]) && randomBefore.Equals(UnityEngine.Random.state),
                "capture and freshness checks preserve source values, references, catalogue and stock indexes, ordered rows and RNG");
        }

        static void L1DQueryFreshRecalculationChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261113u);
            L1DCompactMarketFreshnessChecks(trace, owner);
            owner.catalog = C0NewIndependentCatalog(owner.catalog, C0CatalogShape.Warm);
            var car = owner.cars.Find(value => value != null && value.instanceId == carId);
            var offer = car == null ? null : FindOffer(owner, car, PartCategory.HeadIntake, false);
            if (offer == null)
            { trace.Add("OPEN|fresh recalculation|actual authored sale part offer unavailable"); return; }
            string assetId = PartOperations.Buy(owner, owner.catalog, carId, offer.id, false);
            var part = owner.parts.Find(value => value != null && value.instanceId == assetId);
            if (part == null)
            { trace.Add("OPEN|fresh recalculation|actual owned loose part unavailable"); return; }
            var rows = new[] { new PartCartLine { action = CartAction.SellPart, assetId = assetId, quantity = 1 } };
            var input = CartQueryInput.Capture(rows);
            var policy = ValuationPolicy.Defaults();
            long revision = owner.revision;
            CartQueryTotalResult retained = null;
            string retainedBefore = null;
            int evaluations = 0;
            Action<string> evaluate = label =>
            {
                var result = L1DQueryInvoke(owner, carId, input, L1DQueryEmptyReservations(),
                    CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, policy,
                    new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), true, false,
                    trace, label);
                if (result == null || result.TotalResult == null) return;
                var frozen = CartPreviewLiteralTestClone.Copy(owner);
                var frozenRows = rows.Select(value => value == null ? null : value.Copy()).ToArray();
                L1DCompareTotal(trace, label, result.TotalResult, owner, carId, frozen, frozenRows, policy);
                if (evaluations == 0)
                {
                    retained = result.TotalResult;
                    retainedBefore = TypedCanonical(retained, new System.Collections.Generic.Dictionary<string, string>());
                }
                else trace.Assert(retained != null && retainedBefore ==
                    TypedCanonical(retained, new System.Collections.Generic.Dictionary<string, string>()),
                    label + " / prior result remains an owned immutable snapshot after later source edits");
                evaluations++;
                trace.Assert(owner.revision == revision, label + " / direct source edits keep the same revision for cache-freshness probe");
            };

            evaluate("fresh-sale-query-initial");
            part.condition.health = Math.Max(.05f, part.condition.health * .5f);
            evaluate("fresh-sale-query-after-condition-edit-same-revision");
            car.tune.finalDrive += .05f;
            evaluate("fresh-sale-query-after-tune-edit-same-revision");
            car.fluids.oilLitres = Math.Max(0, car.fluids.oilLitres - .1);
            evaluate("fresh-sale-query-after-fluids-edit-same-revision");
            policy.usedPartFraction = Math.Min(1, policy.usedPartFraction + .1);
            evaluate("fresh-sale-query-after-policy-edit-same-revision");
            owner.runCheckpoints.Add(new RunCheckpoint { runId = "l1d-fresh-run", ownedVehicleId = carId,
                model = MechanicsSchema.Model, revision = owner.revision, tick = 0, settled = true });
            evaluate("fresh-sale-query-after-settled-run-edit-same-revision");
            int ordinal = owner.parts.FindIndex(value => value != null && value.instanceId == assetId);
            var replacement = owner.parts[ordinal].Copy();
            owner.parts[ordinal] = replacement;
            evaluate("fresh-sale-query-after-record-replacement-same-revision");
            var catalogDefinition = owner.catalog.Find(offer.id);
            catalogDefinition.price = checked(catalogDefinition.price + 10);
            evaluate("fresh-sale-query-after-authored-definition-price-edit-same-revision");
            var authoredSpec = owner.catalog.Spec(car.vehicleId);
            authoredSpec.redlineRpm += 1;
            evaluate("fresh-sale-query-after-authored-spec-edit-same-revision");

            var aliasRow = owner.inventory.market.parts.FirstOrDefault(value => value != null && value.definitions != null &&
                value.definitions.Count > 1);
            if (aliasRow != null)
            {
                var aliasDefinition = owner.catalog.Find(aliasRow.definitions[0]);
                rows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = aliasDefinition.id, quantity = 1 } };
                input = CartQueryInput.Capture(rows);
                policy = ValuationPolicy.Defaults();
                evaluate("fresh-purchase-query-before-member-alias-reorder-same-revision");
                aliasRow.definitions.Reverse();
                evaluate("fresh-purchase-query-after-member-alias-reorder-same-revision");
            }
            else trace.Add("OPEN|fresh recalculation|actual authored market row with multiple definition aliases unavailable");
            trace.Add("FRESH_RECALCULATION|sameRevision=" + (owner.revision == revision) + "|evaluations=" + evaluations +
                "|condition,tune,fluids,policy,run,recordReplacement,authoredDefinition/spec,memberAliasOrder=checked|priorResultRetained=" +
                (retained != null && retainedBefore == TypedCanonical(retained, new System.Collections.Generic.Dictionary<string, string>())));
        }

        static void L1DQueryValidationProofChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var ordinary, out _, 20261109u);
            bool ordinaryWarm = L1DQueryWarmProofCatalog(ordinary.catalog);
            trace.Assert(ordinaryWarm, "VehicleListings proof fixture observes a ready catalog token without warming unrelated market layouts");
            if (!ordinaryWarm) return;
            string seed = VehicleListings.Validate(ordinary, ordinary.catalog);
            bool ordinarySeeded = seed == null && VehicleListings.DirectProofMatchesForChecks(ordinary, ordinary.catalog);
            long hitsBefore = VehicleListings.ValidationProofHitsForChecks;
            long runsBefore = VehicleListings.ValidationCoreRunsForChecks;
            string ordinaryResult = MechanicsOwnership.ValidateForQuote(ordinary, ordinary.catalog);
            bool publicProof = ordinaryResult == null && VehicleListings.ValidationProofHitsForChecks == hitsBefore + 1 &&
                VehicleListings.ValidationCoreRunsForChecks == runsBefore;
            trace.Assert(ordinarySeeded && publicProof,
                "public ValidateForQuote preserves ordinary VehicleListings proof cache hit / seeded=" + ordinarySeeded +
                ";result=" + (ordinaryResult ?? "valid") + ";hits=" + (VehicleListings.ValidationProofHitsForChecks - hitsBefore) +
                ";coreRuns=" + (VehicleListings.ValidationCoreRunsForChecks - runsBefore));

            CartPreviewCharacterizationFixtures.CreateNormalized(out var retry, out _, 20261110u);
            bool retryWarm = L1DQueryWarmProofCatalog(retry.catalog);
            trace.Assert(retryWarm, "dealer retry proof fixture observes a ready catalog token without warming unrelated market layouts");
            if (!retryWarm) return;
            uint stockSeed = 20261111u;
            DealerStock part = CartPreviewCharacterizationFixtures.AddUsedPart(retry, "l1d-proof/retry", ref stockSeed);
            string retrySeed = VehicleListings.Validate(retry, retry.catalog);
            if (part == null || string.IsNullOrEmpty(part.Id) || retrySeed != null)
            {
                trace.Assert(false, "dealer retry fixture has authored dealer part and seeded VehicleListings certificate / " +
                    (retrySeed ?? (part == null ? "missing dealer row" : "missing part identity")));
                return;
            }
            part.isUnit = !part.isUnit;
            bool retryCertificateStillApplies = VehicleListings.DirectProofMatchesForChecks(retry, retry.catalog);
            hitsBefore = VehicleListings.ValidationProofHitsForChecks;
            runsBefore = VehicleListings.ValidationCoreRunsForChecks;
            string retryResult = MechanicsOwnership.ValidateForQuote(retry, retry.catalog);
            bool retryProof = retryResult == null && VehicleListings.ValidationProofHitsForChecks == hitsBefore + 2 &&
                VehicleListings.ValidationCoreRunsForChecks == runsBefore;
            trace.Assert(retryCertificateStillApplies && retryProof,
                "public dealer-discriminator retry invokes the supplied VehicleListings callback on both validation passes and retains proof hits / result=" +
                (retryResult ?? "valid") + ";proofMatched=" + retryCertificateStillApplies +
                ";hits=" + (VehicleListings.ValidationProofHitsForChecks - hitsBefore) +
                ";coreRuns=" + (VehicleListings.ValidationCoreRunsForChecks - runsBefore));

            using (var explicitReader = CartApplyCatalogReaders.Live(retry.catalog))
            using (var profileReader = CartApplyCatalogReaders.Live(retry.catalog))
            {
                hitsBefore = VehicleListings.ValidationProofHitsForChecks;
                runsBefore = VehicleListings.ValidationCoreRunsForChecks;
                string typedResult = MechanicsOwnership.ValidateForQuoteTyped(retry, explicitReader, profileReader,
                    L1DQueryEmptyReservations());
                bool typedBypassesProof = typedResult == null && VehicleListings.ValidationProofHitsForChecks == hitsBefore &&
                    VehicleListings.ValidationCoreRunsForChecks == runsBefore;
                trace.Assert(typedBypassesProof,
                    "typed dealer-discriminator retry bypasses public proof cache callback on both validation passes / result=" +
                    (typedResult ?? "valid") + ";hits=" + (VehicleListings.ValidationProofHitsForChecks - hitsBefore) +
                    ";coreRuns=" + (VehicleListings.ValidationCoreRunsForChecks - runsBefore));
            }
            trace.Add("VALIDATION_PROOF|ordinaryPublicHit=" + publicProof + "|dealerPublicRetryHit=" + retryProof +
                "|typedRetryBypass=" + (VehicleListings.ValidationProofHitsForChecks - hitsBefore == 0));
            L1DQueryTypedListingProofChecks(trace);
            L1DQueryTypedListingProofBenchmark(trace);
        }

        static CartQueryReferenceCall L1DTypedListingTrustedCall(PlayerProfile owner, PlayerProfile scopeOwner = null,
            bool trustProof = true)
        {
            using (var scope = new CartQueryOperationScope(scopeOwner ?? owner, true, trustProof))
            {
                var reader = scope.GetCatalog();
                scope.ResolveCatalog();
                return CartQueryReferenceInvoke(() => MechanicsOwnership.ValidateForQuoteTyped(owner, reader, reader,
                    L1DQueryEmptyReservations(), scope));
            }
        }

        static CartQueryReferenceCall L1DTypedListingFullCall(PlayerProfile owner)
        {
            using (var explicitReader = CartApplyCatalogReaders.Scoped(owner.catalog))
            using (var profileReader = CartApplyCatalogReaders.Scoped(owner.catalog))
                return CartQueryReferenceInvoke(() => MechanicsOwnership.ValidateForQuoteTyped(owner, explicitReader,
                    profileReader, L1DQueryEmptyReservations()));
        }

        static bool L1DTypedListingCallClean(CartQueryReferenceCall call)
            => call != null && call.Error == null && call.JsonCalls == 0 && call.Identities != null &&
                call.Identities.Closed && call.Identities.Count == 0 && !call.Identities.Overflowed;

        static void L1DQueryTypedListingProofChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out _, 20261201u);
            bool warm = L1DQueryWarmProofCatalog(owner.catalog);
            trace.Assert(warm && !VehicleListings.DirectProofMatchesForChecks(owner, owner.catalog),
                "typed proof fixture starts with a warm ready catalogue and no validation certificate");
            if (!warm) return;

            long typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            long typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var unprimed = L1DTypedListingTrustedCall(owner);
            trace.Assert(L1DTypedListingCallClean(unprimed) && Equals(unprimed.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 1 &&
                !VehicleListings.DirectProofMatchesForChecks(owner, owner.catalog),
                "trusted deferred typed validation without a public certificate runs the full typed core and stores no proof");

            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var arbitrary = L1DTypedListingFullCall(owner);
            trace.Assert(L1DTypedListingCallClean(arbitrary) && Equals(arbitrary.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 1,
                "arbitrary typed readers stay uncached even after an unprimed trusted call");

            long publicRuns = VehicleListings.ValidationCoreRunsForChecks;
            var publicSeed = VehicleListings.Validate(owner, owner.catalog);
            trace.Assert(publicSeed == null && VehicleListings.ValidationCoreRunsForChecks == publicRuns + 1 &&
                VehicleListings.DirectProofMatchesForChecks(owner, owner.catalog),
                "public validation creates a certificate from the common read-only listing rules");
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var firstTrusted = L1DTypedListingTrustedCall(owner);
            bool firstHit = L1DTypedListingCallClean(firstTrusted) && Equals(firstTrusted.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits + 1 &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns;
            var trustedHit = L1DTypedListingTrustedCall(owner);
            bool hit = L1DTypedListingCallClean(trustedHit) && Equals(trustedHit.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits + 2 &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns;
            trace.Assert(firstHit && hit,
                "both trusted deferred calls reuse the exact public proof without revalidating the listings");

            long publicHits = VehicleListings.ValidationProofHitsForChecks;
            publicRuns = VehicleListings.ValidationCoreRunsForChecks;
            string publicAgain = MechanicsOwnership.ValidateForQuote(owner, owner.catalog);
            trace.Assert(publicAgain == null && VehicleListings.ValidationProofHitsForChecks == publicHits + 1 &&
                VehicleListings.ValidationCoreRunsForChecks == publicRuns,
                "both audiences can still use the same valid listing certificate");

            var foreignOwner = CartPreviewLiteralTestClone.Copy(owner);
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var wrongOwnerScope = L1DTypedListingTrustedCall(owner, foreignOwner);
            trace.Assert(L1DTypedListingCallClean(wrongOwnerScope) && Equals(wrongOwnerScope.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 1,
                "a deferred reader scoped to another profile cannot hit the existing typed proof");

            var wrongCatalogOwner = CartPreviewLiteralTestClone.Copy(owner);
            wrongCatalogOwner.catalog = C0NewIndependentCatalog(owner.catalog, C0CatalogShape.Warm);
            bool wrongCatalogWarm = L1DQueryWarmProofCatalog(wrongCatalogOwner.catalog);
            if (wrongCatalogWarm)
            {
                using (var foreignScope = new CartQueryOperationScope(wrongCatalogOwner, true, true))
                {
                    var foreignReader = foreignScope.GetCatalog();
                    foreignScope.ResolveCatalog();
                    typedHits = VehicleListings.TypedValidationProofHitsForChecks;
                    typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
                    var catalogMismatch = CartQueryReferenceInvoke(() => MechanicsOwnership.ValidateForQuoteTyped(owner,
                        foreignReader, foreignReader, L1DQueryEmptyReservations(), foreignScope));
                    trace.Assert(L1DTypedListingCallClean(catalogMismatch) &&
                        VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                        VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 1,
                        "deferred reader from a different catalogue falls back to the exact typed core");
                }
            }

            L1DTypedListingProofMutationCase(trace, "typed-proof-invalid-listing-price", owner,
                profile => profile.vehicleStock.listings[0].price = 0,
                profile => profile.vehicleStock.listings[0].price = Math.Max(1, profile.vehicleStock.listings[0].cataloguePrice));
            L1DTypedListingProofMutationCase(trace, "typed-proof-invalid-listing-condition", owner,
                profile => profile.vehicleStock.listings[0].parts[0].condition.health = float.NaN,
                profile => profile.vehicleStock.listings[0].parts[0].condition.health = 1);
            string originalOwnedPartId = owner.parts[0].instanceId;
            L1DTypedListingProofMutationCase(trace, "typed-proof-owned-part-identity-collides-with-listing", owner,
                profile => profile.parts[0].instanceId = profile.vehicleStock.listings[0].parts[0].instanceId,
                profile => profile.parts[0].instanceId = originalOwnedPartId);

            var definitionOwner = CartPreviewLiteralTestClone.Copy(owner);
            definitionOwner.catalog = C0NewIndependentCatalog(owner.catalog, C0CatalogShape.Warm);
            trace.Assert(L1DQueryWarmProofCatalog(definitionOwner.catalog) &&
                VehicleListings.Validate(definitionOwner, definitionOwner.catalog) == null,
                "authored edit test seeds a successful certificate on its independent catalogue");
            _ = L1DTypedListingTrustedCall(definitionOwner);
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            _ = L1DTypedListingTrustedCall(definitionOwner);
            trace.Assert(VehicleListings.TypedValidationProofHitsForChecks == typedHits + 1,
                "authored edit test observes a typed proof hit before mutating the catalogue");
            var authored = definitionOwner.catalog.parts.First(value => value != null && value.price >= 0);
            int authoredPrice = authored.price;
            authored.price = checked(authored.price + 1);
            var refs = C0ProfileReferences(definitionOwner);
            string definitionBefore = SourceSnapshot(definitionOwner);
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var definitionEdit = L1DTypedListingTrustedCall(definitionOwner);
            bool definitionMiss = L1DTypedListingCallClean(definitionEdit) && Equals(definitionEdit.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 1 &&
                definitionBefore == SourceSnapshot(definitionOwner) && authored.price == authoredPrice + 1 &&
                C0SameReferences(refs, C0ProfileReferences(definitionOwner));
            authored.price = authoredPrice;
            trace.Assert(L1DQueryWarmProofCatalog(definitionOwner.catalog) &&
                VehicleListings.Validate(definitionOwner, definitionOwner.catalog) == null,
                "index rebuild test refreshes the certificate after repairing the catalogue");
            _ = L1DTypedListingTrustedCall(definitionOwner);
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            _ = L1DTypedListingTrustedCall(definitionOwner);
            trace.Assert(VehicleListings.TypedValidationProofHitsForChecks == typedHits + 1,
                "index rebuild test observes a typed proof hit before rebuilding");
            definitionOwner.catalog.RebuildIndexes();
            var rebuiltReferences = C0ProfileReferences(definitionOwner);
            string rebuiltSource = SourceSnapshot(definitionOwner);
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var rebuiltIndex = L1DTypedListingTrustedCall(definitionOwner);
            trace.Assert(definitionMiss && L1DTypedListingCallClean(rebuiltIndex) && Equals(rebuiltIndex.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 1 &&
                rebuiltSource == SourceSnapshot(definitionOwner) && C0SameReferences(rebuiltReferences, C0ProfileReferences(definitionOwner)),
                "same-revision authored definition edits and catalogue index rebuilds invalidate typed reuse without profile mutation");

            bool seededSlotProof = L1DQueryWarmProofCatalog(definitionOwner.catalog) &&
                VehicleListings.Validate(definitionOwner, definitionOwner.catalog) == null &&
                VehicleListings.DirectProofMatchesForChecks(definitionOwner, definitionOwner.catalog);
            var originalEngineSlot = MechanicalCatalog.EngineSlots[0];
            try
            {
                MechanicalCatalog.EngineSlots[0] = MechanicalCatalog.EngineSlots[1];
                typedHits = VehicleListings.TypedValidationProofHitsForChecks;
                typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
                bool slotProofRejected = !VehicleListings.DirectProofMatchesForChecks(definitionOwner, definitionOwner.catalog);
                var uncachedSlots = L1DTypedListingFullCall(definitionOwner);
                var trustedSlots = L1DTypedListingTrustedCall(definitionOwner);
                trace.Assert(seededSlotProof && slotProofRejected && L1DTypedListingCallClean(uncachedSlots) &&
                    L1DTypedListingCallClean(trustedSlots) && Equals(uncachedSlots.Value, trustedSlots.Value) &&
                    VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                    VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 2,
                    "in-place engine slot rule edits fall back to the same listing validation without reusing a certificate");
            }
            finally { MechanicalCatalog.EngineSlots[0] = originalEngineSlot; }

            CartPreviewCharacterizationFixtures.CreateNormalized(out var coldOwner, out _, 20261202u);
            coldOwner.catalog = C0NewIndependentCatalog(coldOwner.catalog, C0CatalogShape.ColdIndex);
            bool readyBeforeColdCall = MarketCatalogLayout.TryCaptureReadyContentToken(coldOwner.catalog, out _);
            typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var coldOne = L1DTypedListingTrustedCall(coldOwner);
            var coldTwo = L1DTypedListingTrustedCall(coldOwner);
            trace.Assert(!readyBeforeColdCall && L1DTypedListingCallClean(coldOne) &&
                L1DTypedListingCallClean(coldTwo) && Equals(coldOne.Value, null) && Equals(coldTwo.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns + 2,
                "cold catalogue readiness gate safely leaves both trusted calls on the exact typed core");

            trace.Add("TYPED_VALIDATION_PROOF|unprimedTrustedStores=false|publicSharedCoreSupportsImmediateTrustedHit=true|foreignOwnerAndCatalogUncached=true|sameRevisionListingPartConditionInvalidation=checked|catalogContentAndIndexInvalidation=checked|coldReadyGateFallback=checked|jsonAndIdentitySideEffects=zero");
        }

        static void L1DTypedListingProofMutationCase(Trace trace, string label, PlayerProfile baseline,
            Action<PlayerProfile> invalidate, Action<PlayerProfile> repair)
        {
            var owner = CartPreviewLiteralTestClone.Copy(baseline);
            bool ready = L1DQueryWarmProofCatalog(owner.catalog);
            trace.Assert(ready, label + " / catalogue is ready before proof seeding");
            if (!ready) return;
            string publicSeed = VehicleListings.Validate(owner, owner.catalog);
            long seedHits = VehicleListings.TypedValidationProofHitsForChecks;
            long seedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            var firstHit = L1DTypedListingTrustedCall(owner);
            var hit = L1DTypedListingTrustedCall(owner);
            trace.Assert(publicSeed == null && L1DTypedListingCallClean(firstHit) && L1DTypedListingCallClean(hit) &&
                Equals(firstHit.Value, null) && Equals(hit.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == seedHits + 2 &&
                VehicleListings.TypedValidationCoreRunsForChecks == seedRuns,
                label + " / both trusted calls reuse the public validation before mutation");
            invalidate(owner);
            long revision = owner.revision;
            string before = SourceSnapshot(owner);
            string catalogBefore = CatalogSnapshot(owner);
            object[] refs = C0ProfileReferences(owner);
            var random = UnityEngine.Random.state;
            long hits = VehicleListings.TypedValidationProofHitsForChecks;
            long runs = VehicleListings.TypedValidationCoreRunsForChecks;
            var uncached = L1DTypedListingFullCall(owner);
            var trusted = L1DTypedListingTrustedCall(owner);
            bool invalidExact = L1DTypedListingCallClean(uncached) && L1DTypedListingCallClean(trusted) &&
                uncached.Value is string && Equals(uncached.Value, trusted.Value) &&
                VehicleListings.TypedValidationProofHitsForChecks == hits &&
                VehicleListings.TypedValidationCoreRunsForChecks == runs + 2 && owner.revision == revision &&
                before == SourceSnapshot(owner) && catalogBefore == CatalogSnapshot(owner) &&
                C0SameReferences(refs, C0ProfileReferences(owner)) && random.Equals(UnityEngine.Random.state);
            repair(owner);
            var repairedFull = L1DTypedListingFullCall(owner);
            var repairedTrusted = L1DTypedListingTrustedCall(owner);
            bool repairExact = L1DTypedListingCallClean(repairedFull) && L1DTypedListingCallClean(repairedTrusted) &&
                Equals(repairedFull.Value, null) && Equals(repairedTrusted.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == hits &&
                VehicleListings.TypedValidationCoreRunsForChecks == runs + 4;
            string repairedPublic = VehicleListings.Validate(owner, owner.catalog);
            var repairedHit = L1DTypedListingTrustedCall(owner);
            trace.Assert(invalidExact && repairExact && repairedPublic == null &&
                L1DTypedListingCallClean(repairedHit) && Equals(repairedHit.Value, null) &&
                VehicleListings.TypedValidationProofHitsForChecks == hits + 1 &&
                VehicleListings.TypedValidationCoreRunsForChecks == runs + 4,
                label + " / invalid same-revision source returns the same uncached typed error and repaired public validation enables immediate reuse");
        }

        static void L1DQueryTypedListingProofBenchmark(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261203u);
            var car = owner.cars.Single(value => value.instanceId == carId);
            var offer = FindOffer(owner, car, PartCategory.HeadIntake, false);
            string assetId = offer == null ? null : PartOperations.Buy(owner, owner.catalog, carId, offer.id, false);
            trace.Assert(offer != null && !string.IsNullOrEmpty(assetId),
                "typed proof benchmark uses an actual normalized cart-sale asset");
            if (offer == null || string.IsNullOrEmpty(assetId)) return;
            bool ready = L1DQueryWarmProofCatalog(owner.catalog);
            trace.Assert(ready, "typed proof benchmark catalog token is ready before samples");
            if (!ready) return;
            var rows = new[] { new PartCartLine { action = CartAction.SellPart, assetId = assetId, quantity = 1 } };
            var input = CartQueryInput.Capture(rows);
            var policy = ValuationPolicy.Defaults();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            double publicSeedMs;
            var watch = new System.Diagnostics.Stopwatch();
            watch.Start(); string publicSeed = VehicleListings.Validate(owner, owner.catalog); watch.Stop();
            publicSeedMs = watch.Elapsed.TotalMilliseconds;
            long typedHits = VehicleListings.TypedValidationProofHitsForChecks;
            long typedRuns = VehicleListings.TypedValidationCoreRunsForChecks;
            watch.Restart();
            var query = OrderedCartQueryProjection.Evaluate(owner, carId, input, L1DQueryEmptyReservations(),
                CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, policy, clock, true, false,
                trustTypedVehicleListingsProof: true);
            watch.Stop();
            double firstTrustedSaleMs = watch.Elapsed.TotalMilliseconds;
            trace.Assert(publicSeed == null && query.TotalResult?.Success == true &&
                VehicleListings.TypedValidationProofHitsForChecks == typedHits + 1 &&
                VehicleListings.TypedValidationCoreRunsForChecks == typedRuns,
                "first actual cart-sale quote reuses the public listing proof without a promotion validation");
            L1DCompareTotal(trace, "first-sale/typed-listing-proof", query.TotalResult, owner, carId,
                CartPreviewLiteralTestClone.Copy(owner), rows.Select(row => row.Copy()).ToArray(), policy);

            var trustedSamples = new double[9];
            var fullSamples = new double[9];
            for (int i = 0; i < trustedSamples.Length; i++)
            {
                watch.Restart(); var call = L1DTypedListingTrustedCall(owner); watch.Stop();
                trustedSamples[i] = watch.Elapsed.TotalMilliseconds;
                trace.Assert(L1DTypedListingCallClean(call) && Equals(call.Value, null),
                    "trusted typed validation benchmark sample remains successful / " + i);
                watch.Restart(); call = L1DTypedListingTrustedCall(owner, trustProof: false); watch.Stop();
                fullSamples[i] = watch.Elapsed.TotalMilliseconds;
                trace.Assert(L1DTypedListingCallClean(call) && Equals(call.Value, null),
                    "forced full typed validation benchmark sample remains successful / " + i);
            }
            Func<double[], double> median = values => values.OrderBy(value => value).ElementAt(values.Length / 2);
            var coldOwner = CartPreviewLiteralTestClone.Copy(owner);
            var coldListing = coldOwner.vehicleStock.listings[0];
            coldListing.price = Math.Max(1, coldListing.price + 1);
            VehicleListings.Validate(coldOwner, coldOwner.catalog);
            // Change a listed value after the public seed so this first trusted attempt measures
            // the exact typed-core miss path before a matching public certificate can be reused.
            coldListing.price = Math.Max(1, coldListing.price + 1);
            watch.Restart(); var coldMiss = L1DTypedListingTrustedCall(coldOwner); watch.Stop();
            double coldTypedMissMs = watch.Elapsed.TotalMilliseconds;
            trace.Assert(L1DTypedListingCallClean(coldMiss) && Equals(coldMiss.Value, null),
                "cold typed miss is timed separately from warmed proof hits");
            trace.Assert(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == jsonBefore,
                "typed proof and benchmark samples make no runtime JSON calls");
            trace.Add("TYPED_VALIDATION_BENCH|fixture=actual-cart-sale|samples=9|publicSeedMs=" + publicSeedMs.ToString("F4", CultureInfo.InvariantCulture) +
                "|firstTrustedSaleMs=" + firstTrustedSaleMs.ToString("F4", CultureInfo.InvariantCulture) +
                "|trustedHitMedianMs=" + median(trustedSamples).ToString("F4", CultureInfo.InvariantCulture) +
                "|forcedFullTypedMedianMs=" + median(fullSamples).ToString("F4", CultureInfo.InvariantCulture) +
                "|staleCertificateTypedMissMs=" + coldTypedMissMs.ToString("F4", CultureInfo.InvariantCulture) +
                "|trustedHitSamples=" + string.Join(",", trustedSamples.Select(value => value.ToString("F4", CultureInfo.InvariantCulture))) +
                "|forcedFullSamples=" + string.Join(",", fullSamples.Select(value => value.ToString("F4", CultureInfo.InvariantCulture))));
        }

        static bool L1DQueryWarmProofCatalog(MechanicalCatalog catalog)
        {
            Debug.Log("S06D2B1L1D|proof-catalog-ready-begin");
            if (MarketCatalogLayout.TryCaptureReadyContentToken(catalog, out var ready) && ready.MatchesCurrent(catalog))
            {
                Debug.Log("S06D2B1L1D|proof-catalog-ready-complete|warmSteps=0");
                return true;
            }
            int warmSteps = 0;
            foreach (var unused in MarketCatalogLayout.WarmSteps(catalog))
            {
                warmSteps++;
                if (MarketCatalogLayout.TryCaptureReadyContentToken(catalog, out ready) && ready.MatchesCurrent(catalog))
                    break;
            }
            bool matched = MarketCatalogLayout.TryCaptureReadyContentToken(catalog, out ready) && ready.MatchesCurrent(catalog);
            Debug.Log("S06D2B1L1D|proof-catalog-ready-complete|warmSteps=" + warmSteps + "|matched=" + matched);
            return matched;
        }

        static void L1DQueryCaseMarker(Trace trace, string marker)
        {
            trace.Add(marker);
            Debug.Log("S06D2B1L1D|" + marker);
        }

        static void L1DQueryDifferentialCase(Trace trace, PlayerProfile baseline, string carId, string label,
            PartCartLine[] rows, CartQueryPurpose purpose, CartQueryOutputRequest output,
            CartQueryErrorStage? expectedTotalErrorStage = null, int? expectedTotalErrorIndex = null,
            bool? validateBlocksOverride = null, string[] expectedBlockTargetIds = null,
            int? expectedFeeErrorIndex = null, Action<CartQueryResult> inspectResult = null,
            Action<C0Fixture> prepareFixture = null)
        {
            var caseTimer = new System.Diagnostics.Stopwatch();
            L1DQueryCaseMarker(trace, "CASE_BEGIN|" + label + "|step=fixture");
            caseTimer.Start();
            C0Fixture fixture;
            try
            {
                fixture = C0BuildFixture(baseline, carId, rows, C0CatalogShape.Warm);
                prepareFixture?.Invoke(fixture);
            }
            catch (Exception error)
            { caseTimer.Stop(); L1DQueryCaseMarker(trace, "CASE_COMPLETE|" + label + "|step=fixture|elapsedMs=" + caseTimer.ElapsedMilliseconds + "|failed=true"); trace.Assert(false, "independent authored fixture built / " + label + " / " + C0Error(error)); return; }
            caseTimer.Stop();
            L1DQueryCaseMarker(trace, "CASE_COMPLETE|" + label + "|step=fixture|elapsedMs=" + caseTimer.ElapsedMilliseconds);

            var policy = ValuationPolicy.Defaults();
            var input = CartQueryInput.Capture(fixture.LiveRows);
            string inputBefore = TypedCanonical(input, new System.Collections.Generic.Dictionary<string, string>());
            string outputBefore = TypedCanonical(output, new System.Collections.Generic.Dictionary<string, string>());
            string profileBefore = SourceSnapshot(fixture.Live);
            string catalogBefore = CatalogSnapshot(fixture.Live);
            string marketIndexBefore = C0MarketIndexSnapshot(fixture.Live);
            string catalogIndexBefore = C0CatalogIndexSnapshot(fixture.Live.catalog);
            object[] referencesBefore = C0ProfileReferences(fixture.Live);
            string rowsBefore = RowsSnapshot(fixture.LiveRows);
            var randomBefore = UnityEngine.Random.state;
            var reservations = L1DQueryEmptyReservations();
            string reservationsBefore = TypedCanonical(reservations, new System.Collections.Generic.Dictionary<string, string>());
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            bool validateBlocks = validateBlocksOverride ??
                (purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined);
            L1DQueryCaseMarker(trace, "CASE_BEGIN|" + label + "|step=candidate-invoke");
            caseTimer.Restart();
            var result = L1DQueryInvoke(fixture.Live, carId, input, reservations, purpose, output, policy,
                clock, validateBlocks, false,
                trace, label + "/" + purpose);
            caseTimer.Stop();
            L1DQueryCaseMarker(trace, "CASE_COMPLETE|" + label + "|step=candidate-invoke|elapsedMs=" + caseTimer.ElapsedMilliseconds);
            if (result == null) return;
            if (result.RequestError != null)
            {
                trace.Assert(false, label + "/" + purpose + " / valid purpose options pass API request guards / " +
                    result.RequestError.ErrorType + ":" + result.RequestError.ErrorMessage);
                return;
            }

            bool slots = result.RequestError == null && L1DQueryPurposeSlots(result, purpose);
            trace.Assert(slots, label + "/" + purpose + " / each valid request has only its requested result slots");
            inspectResult?.Invoke(result);
            L1DQueryCaseMarker(trace, "CASE_BEGIN|" + label + "|step=frozen-comparison");
            caseTimer.Restart();
            if (purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined)
                L1DCompareTotal(trace, label + "/" + purpose, result.TotalResult, baseline, carId, fixture.Frozen,
                    fixture.FrozenRows, policy, expectedTotalErrorStage, expectedTotalErrorIndex,
                    validateBlocks, expectedBlockTargetIds);
            else trace.Assert(result.TotalResult == null, label + "/" + purpose + " / Total-only fields are absent");
            if (purpose == CartQueryPurpose.FeeOnly || purpose == CartQueryPurpose.Combined)
                L1DCompareFee(trace, label + "/" + purpose, result.FeeResult, fixture.Frozen, carId,
                    fixture.FrozenRows, expectedFeeErrorIndex);
            else trace.Assert(result.FeeResult == null, label + "/" + purpose + " / Fee-only fields are absent");
            if (purpose == CartQueryPurpose.PhysicalOnly || purpose == CartQueryPurpose.Combined)
                L1DComparePhysical(trace, label + "/" + purpose, result.PhysicalResult, fixture.Frozen,
                    carId, fixture.FrozenRows, policy, output);
            else trace.Assert(result.PhysicalResult == null, label + "/" + purpose + " / Physical-only fields are absent");
            caseTimer.Stop();
            L1DQueryCaseMarker(trace, "CASE_COMPLETE|" + label + "|step=frozen-comparison|elapsedMs=" + caseTimer.ElapsedMilliseconds);

            L1DQueryCaseMarker(trace, "CASE_BEGIN|" + label + "|step=source-purity");
            caseTimer.Restart();
            bool sourceValues = profileBefore == SourceSnapshot(fixture.Live) &&
                catalogBefore == CatalogSnapshot(fixture.Live) && marketIndexBefore == C0MarketIndexSnapshot(fixture.Live) &&
                catalogIndexBefore == C0CatalogIndexSnapshot(fixture.Live.catalog);
            bool references = C0SameReferences(referencesBefore, C0ProfileReferences(fixture.Live));
            bool rowsStable = rowsBefore == RowsSnapshot(fixture.LiveRows);
            bool inputsStable = inputBefore == TypedCanonical(input, new System.Collections.Generic.Dictionary<string, string>()) &&
                outputBefore == TypedCanonical(output, new System.Collections.Generic.Dictionary<string, string>()) &&
                reservationsBefore == TypedCanonical(reservations, new System.Collections.Generic.Dictionary<string, string>());
            var forbidden = new System.Collections.Generic.HashSet<object>(new ObjectReferenceComparer())
                { fixture.Live, fixture.Live.catalog, input, output, policy, reservations, fixture.LiveRows };
            if (fixture.LiveRows != null)
                foreach (var inputRow in fixture.LiveRows)
                {
                    if (inputRow == null) continue;
                    forbidden.Add(inputRow);
                    if (inputRow.positions != null) forbidden.Add(inputRow.positions);
                }
            forbidden.UnionWith(L1DCollectSourceObjectGraphReferences(fixture.Live));
            if (clock.CaptureDefaultNowAtLegacyPoint != null) forbidden.Add(clock.CaptureDefaultNowAtLegacyPoint);
            bool ownedResult = L1DQueryResultOwnsNoBorrowedReferences(result, forbidden);
            bool defensiveArrays = L1DQueryArraysAreDefensive(result);
            trace.Assert(sourceValues && references && rowsStable && inputsStable && ownedResult &&
                defensiveArrays && randomBefore.Equals(UnityEngine.Random.state),
                label + "/" + purpose + " / borrowed owner/catalog/rows/context/provider do not escape and retain exact values/references/Unity RNG");
            caseTimer.Stop();
            L1DQueryCaseMarker(trace, "CASE_COMPLETE|" + label + "|step=source-purity|elapsedMs=" + caseTimer.ElapsedMilliseconds);
            trace.Add("QUERY_CASE|" + label + "|purpose=" + purpose + "|success=" +
                (purpose == CartQueryPurpose.TotalOnly ? result.TotalResult.Success.ToString() :
                 purpose == CartQueryPurpose.FeeOnly ? result.FeeResult.Success.ToString() :
                 purpose == CartQueryPurpose.PhysicalOnly ? result.PhysicalResult.Success.ToString() :
                 result.TotalResult.Success + "/" + result.FeeResult.Success + "/" + result.PhysicalResult.Success) +
                "|source=" + sourceValues + ";refs=" + references + ";rows=" + rowsStable + ";inputs=" + inputsStable +
                ";ownedResult=" + ownedResult + ";defensiveArrays=" + defensiveArrays);
        }

        static bool L1DQueryArraysAreDefensive(CartQueryResult result)
        {
            if (result == null || result.RequestError != null) return true;
            bool good = true;
            if (result.TotalResult != null)
                foreach (string property in new[] { "SaleRows", "PurchaseRows", "BlockChecks", "SupplyDeltas", "Effects",
                    "Identities", "Parts", "Engines", "Units", "Dealer", "Cars", "Owners", "ReadProvenance" })
                    good &= L1DArrayPropertyIsDefensive(result.TotalResult, property);
            if (result.FeeResult != null)
                foreach (string property in new[] { "Rows", "SupplyDeltas", "ReadProvenance" })
                    good &= L1DArrayPropertyIsDefensive(result.FeeResult, property);
            if (result.PhysicalResult != null)
            {
                foreach (string property in new[] { "Current", "Proposed", "ReadProvenance" })
                    good &= L1DArrayPropertyIsDefensive(result.PhysicalResult, property);
                foreach (string group in new[] { "Current", "Proposed" })
                {
                    var previews = typeof(CartQueryPhysicalResult).GetProperty(group,
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(result.PhysicalResult, null) as CartPhysicalPreview[];
                    if (previews == null) continue;
                    foreach (var preview in previews)
                    {
                        if (preview?.Build == null || preview.Inspection == null) { good = false; continue; }
                        foreach (string property in new[] { "Errors", "Warnings", "Components" })
                            good &= L1DArrayPropertyIsDefensive(preview.Build, property);
                        foreach (string property in new[] { "Curve", "Warnings", "WheelRadiiIn", "WheelMassesKg", "WheelInertias",
                            "WheelGripFactors", "WheelRollingLifeKm", "WheelSlidingLifeMj", "GearRedlineMps", "RpmAfterUpshift" })
                            good &= L1DArrayPropertyIsDefensive(preview.Inspection, property);
                    }
                }
            }
            return good;
        }

        static bool L1DArrayPropertyIsDefensive(object target, string propertyName)
        {
            var property = target.GetType().GetProperty(propertyName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);
            if (property == null || !property.PropertyType.IsArray) return false;
            var first = property.GetValue(target, null) as Array;
            if (first == null) return property.GetValue(target, null) == null;
            string before = TypedCanonical(first, new System.Collections.Generic.Dictionary<string, string>());
            if (first.Length > 0) Array.Clear(first, 0, first.Length);
            var second = property.GetValue(target, null) as Array;
            return second != null && !ReferenceEquals(first, second) && before ==
                TypedCanonical(second, new System.Collections.Generic.Dictionary<string, string>());
        }

        static bool L1DQueryResultOwnsNoBorrowedReferences(object root,
            System.Collections.Generic.HashSet<object> forbidden)
        {
            var pending = new System.Collections.Generic.Stack<object>();
            var visited = new System.Collections.Generic.HashSet<object>(new ObjectReferenceComparer());
            if (root != null) pending.Push(root);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            while (pending.Count > 0)
            {
                object value = pending.Pop();
                if (value == null) continue;
                if (forbidden.Contains(value)) return false;
                Type type = value.GetType();
                if (typeof(Delegate).IsAssignableFrom(type)) return false;
                if (type == typeof(string) || type.IsPrimitive || type.IsEnum || type.IsPointer || type == typeof(Type)) continue;
                if (!type.IsValueType && !visited.Add(value)) continue;
                if (value is System.Collections.IEnumerable sequence)
                {
                    foreach (object item in sequence) if (item != null) pending.Push(item);
                    continue;
                }
                foreach (var field in type.GetFields(flags))
                    if (!field.IsStatic && field.GetValue(value) is object child) pending.Push(child);
            }
            return true;
        }

        // Editor-only ownership oracle: capture every reference reachable from the live
        // profile, including private nested records and collection backing arrays.
        static System.Collections.Generic.HashSet<object> L1DCollectSourceObjectGraphReferences(object root)
        {
            var references = new System.Collections.Generic.HashSet<object>(new ObjectReferenceComparer());
            var pending = new System.Collections.Generic.Stack<object>();
            if (root != null) pending.Push(root);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.DeclaredOnly;
            while (pending.Count > 0)
            {
                object value = pending.Pop();
                if (value == null) continue;
                Type type = value.GetType();
                if (type == typeof(string) || type.IsPrimitive || type.IsEnum || type.IsPointer ||
                    type == typeof(Type) || type == typeof(decimal) || type == typeof(Guid) ||
                    type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)) continue;
                if (typeof(Delegate).IsAssignableFrom(type))
                {
                    references.Add(value);
                    continue;
                }
                if (!type.IsValueType && !references.Add(value)) continue;
                bool enumerable = value is System.Collections.IEnumerable;
                if (value is System.Collections.IEnumerable sequence)
                    foreach (object item in sequence) if (item != null) pending.Push(item);
                // Non-generic IDictionary enumeration boxes KeyValuePair values; explicitly
                // enqueue keys and values so object references hidden in map entries are seen.
                if (value is System.Collections.IDictionary dictionary)
                    foreach (System.Collections.DictionaryEntry entry in dictionary)
                    {
                        if (entry.Key != null) pending.Push(entry.Key);
                        if (entry.Value != null) pending.Push(entry.Value);
                    }
                // Walk private fields of collection types to include backing arrays. Avoid
                // reflection through unrelated framework and Unity implementation objects.
                if (type.Namespace != null &&
                    ((type.Namespace.StartsWith("System", StringComparison.Ordinal) && !enumerable) ||
                     type.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal))) continue;
                for (Type current = type; current != null && current != typeof(object); current = current.BaseType)
                    foreach (var field in current.GetFields(flags))
                        if (!field.IsStatic && field.GetValue(value) is object child) pending.Push(child);
            }
            return references;
        }

        static void L1DCompareTotal(Trace trace, string label, CartQueryTotalResult actual, PlayerProfile baseline,
            string carId, PlayerProfile frozen, PartCartLine[] frozenRows, ValuationPolicy policy,
            CartQueryErrorStage? explicitErrorStage = null, int? explicitErrorIndex = null,
            bool validateBlocks = true, string[] expectedBlockTargetIds = null)
        {
            var legacy = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(frozen, carId,
                frozenRows, policy, CartPreviewCharacterizationFixtures.FixedNowTicks, validateBlocks, false, null));
            bool outcome = actual != null && actual.Success == (legacy.Error == null);
            if (legacy.Error == null)
                outcome &= legacy.Value is int total && actual.HasTotal && actual.Total == total &&
                    actual.HasEffectiveNowTicks && actual.EffectiveNowTicks == CartPreviewCharacterizationFixtures.FixedNowTicks &&
                    actual.ClockReadProvenance == CartQueryClockReadProvenance.SuppliedNonzero;
            else
            {
                int expectedIndex = frozenRows == null || frozenRows.Length < 1 || frozenRows.Length > 100 ? -1 :
                    Array.FindIndex(frozenRows, row => row == null || !Enum.IsDefined(typeof(CartAction), row.action) ||
                        row.quantity < 1 || row.quantity > 99);
                CartQueryErrorStage expectedStage = explicitErrorStage ??
                    (expectedIndex >= 0 ? CartQueryErrorStage.TotalRow : CartQueryErrorStage.TotalSetup);
                if (explicitErrorIndex.HasValue) expectedIndex = explicitErrorIndex.Value;
                outcome &= actual.ErrorType == legacy.Error.GetType().FullName && actual.ErrorMessage == legacy.Error.Message &&
                    actual.ErrorParameterName == (legacy.Error as ArgumentException)?.ParamName &&
                    actual.ErrorStage == expectedStage && actual.ErrorIndex == expectedIndex;
            }
            bool slots = actual != null && (actual.Success
                ? actual.SaleRows != null && actual.PurchaseRows != null &&
                    L1DQueryBlockChecksMatch(actual.BlockChecks, expectedBlockTargetIds)
                : actual.SaleRows == null && actual.PurchaseRows == null && actual.BlockChecks == null);
            trace.Assert(outcome && slots, label + " / exact frozen legacy Total value/error and owned successful output presence / legacy=" +
                legacy.Text + ";typed=" + (actual == null ? "null" : actual.Success ? actual.Total.ToString(CultureInfo.InvariantCulture) :
                actual.ErrorType + ":" + actual.ErrorMessage + "@" + actual.ErrorStage + "/" + actual.ErrorIndex));

            if (actual?.Success != true || legacy.Error != null) return;
            var purchases = actual.PurchaseRows ?? Array.Empty<CartQueryPurchaseRow>();
            if (legacy.Error == null && frozenRows != null && frozenRows.Length == 1 && frozenRows[0] != null &&
                frozenRows[0].action == CartAction.NewSet)
                trace.Assert(L1DCompareSingleSetQuote(frozen, carId, frozenRows[0], purchases),
                    label + " / Total row quote/stock observations match independent frozen legacy ledger replay");
            if (legacy.Error == null && frozenRows != null)
            {
                var expectedSales = new System.Collections.Generic.List<CartQuerySaleRow>();
                foreach (var pair in frozenRows.Select((row, index) => new { row, index }))
                {
                    if (pair.row == null || pair.row.action != CartAction.SellPart && pair.row.action != CartAction.SellUnit) continue;
                    int rounded = LegacyCartQueryValuationReference.DisplayLooseTotal(frozen, frozen.catalog, policy,
                        pair.row.action == CartAction.SellUnit ? ValuationKind.LooseElement : ValuationKind.LoosePart,
                        pair.row.assetId, "wholesale", CartPreviewCharacterizationFixtures.FixedNowTicks);
                    expectedSales.Add(new CartQuerySaleRow(pair.index, pair.row.action, pair.row.assetId,
                        pair.row.action == CartAction.SellUnit, rounded));
                }
                trace.Assert(actual.SaleRows.Length == expectedSales.Count && actual.HasSaleValuation == (expectedSales.Count > 0) &&
                    actual.SaleRows.Select(row => TypedCanonical(row, new System.Collections.Generic.Dictionary<string, string>()))
                        .SequenceEqual(expectedSales.Select(row => TypedCanonical(row, new System.Collections.Generic.Dictionary<string, string>()))),
                    label + " / ordered sale rows and rounded display prices match independent frozen valuation calls");
            }
            if (legacy.Error == null && frozenRows != null && frozenRows.Length > 0 &&
                frozenRows.All(row => row != null && row.action != CartAction.NewSet && row.action != CartAction.NewUnits))
                trace.Assert(purchases.Length == 0, label + " / non-acquisition rows have no Total purchase quote rows");
            if (legacy.Error == null && frozenRows != null && frozenRows.Length > 0 &&
                frozenRows.All(row => row != null && row.action != CartAction.SellPart && row.action != CartAction.SellUnit))
                trace.Assert(actual.SaleRows.Length == 0 && !actual.HasSaleValuation,
                    label + " / sale valuation remains lazy and absent when no sale row is reached");
        }

        static bool L1DQueryBlockChecksMatch(CartQueryBlockCheck[] actual, string[] expectedTargetIds)
        {
            if (expectedTargetIds == null) return actual == null;
            return actual != null && actual.Length == expectedTargetIds.Length &&
                actual.All(check => check != null && check.Drivable && check.Errors.Length == 0) &&
                actual.Select(check => check.TargetCarId).SequenceEqual(expectedTargetIds);
        }

        static bool L1DCompareSingleSetQuote(PlayerProfile frozen, string carId, PartCartLine row,
            CartQueryPurchaseRow[] actual)
        {
            var car = frozen.cars.Find(value => value != null && value.instanceId == carId);
            var definition = frozen.catalog.Find(row.definitionId);
            if (car == null || definition == null) return false;
            int units = InventoryUnits.Count(frozen, car, definition);
            var ledger = new LegacyScopedSupplyReference.Ledger(frozen);
            int before = ledger.Available(definition);
            var quote = ledger.Take(definition, units, InventoryPricing.NewSet(definition), row.quantity);
            int after = ledger.Available(definition);
            var stock = LegacyScopedSupplyReference.Stock(frozen, definition);
            int sourceOrdinal = stock == null ? -1 : frozen.inventory.market.parts.IndexOf(stock);
            if (actual.Length != row.quantity) return false;
            int remainingBefore = before;
            for (int i = 0; i < actual.Length; i++)
            {
                int local = Math.Min(units, remainingBefore);
                int express = units - local;
                int fee = express == 0 ? 0 : checked((int)Math.Ceiling(definition.price *
                    (express / (double)units) * (stock?.deliveryPercent ?? 10) / 100.0));
                var item = actual[i];
                if (item == null || item.RowIndex != 0 || item.QuantityOrdinal != i || item.Action != CartAction.NewSet ||
                    item.DefinitionId != definition.id || item.Role != row.role || item.RequiredUnits != units ||
                    item.BasePrice != InventoryPricing.NewSet(definition) || item.Cost != checked(item.BasePrice + fee) ||
                    item.Fee != fee || item.LocalUnits != local || item.ExpressUnits != express ||
                    item.MarketSourceOrdinal != sourceOrdinal || item.AvailableBefore != remainingBefore ||
                    item.AvailableAfter != remainingBefore - local) return false;
                remainingBefore -= local;
            }
            return quote.localUnits == actual.Sum(item => item.LocalUnits) && quote.expressUnits == actual.Sum(item => item.ExpressUnits) && after == remainingBefore;
        }

        static void L1DCompareFee(Trace trace, string label, CartQueryFeeResult actual,
            PlayerProfile frozen, string carId, PartCartLine[] rows, int? explicitErrorIndex = null)
        {
            var legacy = CartQueryReferenceInvoke(() => LegacyCartQueryReference.DeliveryFee(frozen, carId, rows));
            bool outcome = actual != null && actual.Success == (legacy.Error == null);
            if (legacy.Error == null)
                outcome &= legacy.Value is int fee && actual.HasDeliveryFee && actual.DeliveryFee == fee;
            else
            {
                int expectedIndex = explicitErrorIndex ?? (rows == null ? -1 : Array.FindIndex(rows, row => row == null));
                outcome &= actual.ErrorType == legacy.Error.GetType().FullName && actual.ErrorMessage == legacy.Error.Message &&
                    actual.ErrorParameterName == (legacy.Error as ArgumentException)?.ParamName &&
                    actual.ErrorStage == (expectedIndex >= 0 ? CartQueryErrorStage.FeeRow : CartQueryErrorStage.FeeSetup) &&
                    actual.ErrorIndex == expectedIndex;
            }
            bool detail = actual != null && (legacy.Error != null
                ? actual.Rows == null
                : actual.Rows != null && actual.Rows.All(row => row != null && row.RowIndex >= 0 &&
                    (row.Action == CartAction.NewSet || row.Action == CartAction.NewUnits)));
            trace.Assert(outcome && detail, label + " / exact frozen DeliveryFee total/error with purchase-only ordered detail rows / legacy=" +
                legacy.Text + ";typed=" + (actual == null ? "null" : actual.Success ? actual.DeliveryFee.ToString(CultureInfo.InvariantCulture) :
                actual.ErrorType + ":" + actual.ErrorMessage + "@" + actual.ErrorStage + "/" + actual.ErrorIndex));
            if (actual?.Success != true || legacy.Error != null) return;
            if (rows != null && rows.Length > 0 && rows.All(row => row != null && row.action != CartAction.NewSet && row.action != CartAction.NewUnits))
                trace.Assert(actual.Rows.Length == 0 && actual.DeliveryFee == 0,
                    label + " / FeeOnly filters sale/move/invalid action without entering Total validation");
            if (legacy.Error == null && rows != null && rows.Length == 1 && rows[0] != null &&
                (rows[0].action == CartAction.NewSet || rows[0].action == CartAction.NewUnits))
                trace.Assert(L1DCompareSingleFeeQuote(frozen, carId, rows[0], actual.Rows),
                    label + " / Fee quote/stock observations match an independent frozen legacy ledger replay");
        }

        static bool L1DCompareSingleFeeQuote(PlayerProfile frozen, string carId, PartCartLine row,
            CartQueryFeeRow[] actual)
        {
            var car = frozen.cars.Find(value => value != null && value.instanceId == carId);
            var definition = frozen.catalog.Find(row.definitionId);
            if (car == null || definition == null) return false;
            int count = InventoryUnits.Count(frozen, car, definition);
            bool unit = row.action == CartAction.NewUnits;
            int basePrice = unit ? InventoryPricing.NewUnit(definition, count) : definition.price;
            int unitsPerIteration = unit ? 1 : count;
            var ledger = new LegacyScopedSupplyReference.Ledger(frozen);
            int before = ledger.Available(definition);
            var quote = ledger.Take(definition, unitsPerIteration, basePrice, row.quantity);
            int after = ledger.Available(definition);
            var stock = LegacyScopedSupplyReference.Stock(frozen, definition);
            int sourceOrdinal = stock == null ? -1 : frozen.inventory.market.parts.IndexOf(stock);
            return actual.Length == 1 && actual[0] != null && actual[0].RowIndex == 0 &&
                actual[0].Action == row.action && actual[0].DefinitionId == definition.id &&
                actual[0].Quantity == row.quantity && actual[0].UnitsPerIteration == unitsPerIteration &&
                actual[0].BasePrice == basePrice && actual[0].Fee == quote.fee &&
                actual[0].LocalUnits == quote.localUnits && actual[0].ExpressUnits == quote.expressUnits &&
                actual[0].MarketSourceOrdinal == sourceOrdinal && actual[0].AvailableBefore == before &&
                actual[0].AvailableAfter == after;
        }

        static void L1DQueryLedgerInitializationChecks(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var authored, out string carId, 20261106u);
            var source = CartPreviewLiteralTestClone.Copy(authored);
            var sourceRows = source.inventory.market.parts?.Where(row => row != null).ToList()
                ?? new System.Collections.Generic.List<NewPartStock>();
            var positiveAuthoredRow = sourceRows.FirstOrDefault(row => row.units > 0 && row.definitions != null &&
                row.definitions.Any(id => !string.IsNullOrEmpty(id)));
            trace.Assert(positiveAuthoredRow != null,
                "actual authored market contains positive stock for the bounded ledger fixture");
            if (positiveAuthoredRow == null) return;
            var aliasAuthoredRow = sourceRows.FirstOrDefault(row => row.definitions != null && row.definitions.Count > 1);
            var authoredRows = new System.Collections.Generic.List<NewPartStock> { positiveAuthoredRow };
            if (aliasAuthoredRow != null && !ReferenceEquals(aliasAuthoredRow, positiveAuthoredRow))
                authoredRows.Add(aliasAuthoredRow);
            authoredRows.AddRange(sourceRows.Where(row => !authoredRows.Any(selected => ReferenceEquals(selected, row)))
                .Take(3 - authoredRows.Count));
            trace.Assert(authoredRows.Count > 0 && authoredRows.Count <= 3,
                "ledger constructor matrix uses at most three actual authored market stock rows");
            if (authoredRows.Count == 0) return;
            source.inventory.market.parts = authoredRows;
            source.inventory.market.index = null;
            var requestIds = authoredRows.SelectMany(row => row.definitions ?? new System.Collections.Generic.List<string>())
                .Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
            if (requestIds.Count == 0)
            {
                trace.Assert(false, "actual authored ledger fixture has at least one catalog-backed stock definition");
                return;
            }

            var firstRow = authoredRows.FirstOrDefault(row => row.units > 0 && row.definitions != null &&
                row.definitions.Any(id => !string.IsNullOrEmpty(id)));
            trace.Assert(firstRow != null, "bounded ledger overlay/hold fixture selects an actual authored row with positive stock");
            if (firstRow == null) return;
            string firstId = firstRow.definitions.First(id => !string.IsNullOrEmpty(id));
            L1DQueryLedgerConstructorFailure(trace, "null-market-source", source,
                profile => profile.inventory.market.parts = null);
            L1DQueryLedgerConstructorFailure(trace, "reached-null-market-row", source,
                profile => profile.inventory.market.parts = new System.Collections.Generic.List<NewPartStock>
                    { profile.inventory.market.parts[0], null });
            L1DQueryLedgerConstructorFailure(trace, "unrelated-null-stock-alias", source,
                profile => profile.inventory.market.parts.Last().definitions.Add(null));

            var empty = CartPreviewLiteralTestClone.Copy(source);
            empty.inventory.market.parts = new System.Collections.Generic.List<NewPartStock>();
            empty.inventory.market.index = null;
            L1DQueryLedgerParityCase(trace, "empty-market-rows", empty, new[] { firstId }, false, false);

            L1DQueryLedgerParityCase(trace, "authored-market-cold-index", source, requestIds, false, false);
            var warm = CartPreviewLiteralTestClone.Copy(source);
            L1DQueryLedgerWarmIndex(warm);
            L1DQueryLedgerParityCase(trace, "authored-market-warm-index", warm, requestIds, false, false);

            var duplicateReference = CartPreviewLiteralTestClone.Copy(source);
            var repeated = duplicateReference.inventory.market.parts[0];
            duplicateReference.inventory.market.parts = new System.Collections.Generic.List<NewPartStock> { repeated, repeated };
            duplicateReference.inventory.market.index = null;
            bool repeatedReference = ReferenceEquals(duplicateReference.inventory.market.parts[0],
                duplicateReference.inventory.market.parts[1]);
            trace.Assert(repeatedReference, "duplicate-row fixture preserves a repeated authored stock-row reference");
            L1DQueryLedgerParityCase(trace, "duplicate-stock-row-reference", duplicateReference,
                repeated.definitions.Where(id => !string.IsNullOrEmpty(id)).ToArray(), false, false);

            var aliasRow = authoredRows.FirstOrDefault(row => row.definitions != null && row.definitions.Count > 1);
            trace.Assert(aliasRow != null,
                "actual authored stock rows expose at least one direct multi-definition stock alias");
            if (aliasRow != null)
            {
                bool sameProduct = aliasRow.definitions.Select(id => source.catalog.Find(id))
                    .Where(definition => definition != null)
                    .Select(LegacyCartCanonicalBoundaryReference.ProductCacheMiss).Distinct(StringComparer.Ordinal).Count() == 1;
                trace.Assert(sameProduct, "authored row aliases share the frozen legacy product equivalence key");
            }

            string equivalentUnstockedId = aliasRow?.definitions?.LastOrDefault();
            string retainedAliasId = aliasRow?.definitions?.FirstOrDefault(id => id != equivalentUnstockedId);
            var equivalentDefinition = string.IsNullOrEmpty(equivalentUnstockedId) ? null : source.catalog.Find(equivalentUnstockedId);
            var retainedDefinition = string.IsNullOrEmpty(retainedAliasId) ? null : source.catalog.Find(retainedAliasId);
            bool productEquivalent = equivalentDefinition != null && retainedDefinition != null &&
                LegacyCartCanonicalBoundaryReference.ProductCacheMiss(equivalentDefinition) ==
                LegacyCartCanonicalBoundaryReference.ProductCacheMiss(retainedDefinition);
            var equivalentUnstocked = CartPreviewLiteralTestClone.Copy(source);
            var fallbackRow = string.IsNullOrEmpty(equivalentUnstockedId) ? null :
                equivalentUnstocked.inventory.market.parts.FirstOrDefault(row => row != null && row.definitions != null &&
                    row.definitions.Contains(equivalentUnstockedId));
            bool omittedActualAlias = fallbackRow != null && fallbackRow.definitions.Count > 1 &&
                fallbackRow.definitions.Remove(equivalentUnstockedId);
            equivalentUnstocked.inventory.market.index = null;
            trace.Assert(productEquivalent && omittedActualAlias,
                "fallback fixture omits one real catalog ID from an actual multi-definition stock row while retaining its equivalent authored alias");
            if (productEquivalent && omittedActualAlias)
                L1DQueryLedgerParityCase(trace, "equivalent-unstocked-product-alias", equivalentUnstocked,
                    requestIds.Concat(new[] { equivalentUnstockedId, firstId }).ToArray(), false, false);

            var duplicateAlias = CartPreviewLiteralTestClone.Copy(source);
            duplicateAlias.inventory.market.parts.Add(new NewPartStock
            {
                definitions = new List<string> { firstId }, units = firstRow.units + 1,
                initialUnits = firstRow.units + 1, deliveryPercent = 10
            });
            L1DQueryLedgerParityCase(trace, "last-direct-alias-wins-in-scan-order", duplicateAlias,
                new[] { firstId, firstId }, false, false);

            var reordered = CartPreviewLiteralTestClone.Copy(equivalentUnstocked);
            reordered.inventory.market.parts.Reverse();
            reordered.inventory.market.index = null;
            L1DQueryLedgerParityCase(trace, "authored-stock-group-order-reversed", reordered,
                requestIds.Concat(string.IsNullOrEmpty(equivalentUnstockedId)
                    ? Array.Empty<string>() : new[] { equivalentUnstockedId }).ToArray(), false, false);

            var held = CartPreviewLiteralTestClone.Copy(source);
            held.inventory.market.index = null;
            int heldUnits = Math.Min(1, firstRow.units);
            held.inventory.cart = new CartReservationState
            {
                version = 1,
                createdRun = held.vehicleStock.completedRuns,
                expiresRun = checked(held.vehicleStock.completedRuns + CartReservations.LifetimeRaces),
                generation = held.inventory.market.generation,
                carId = carId,
                lines = new System.Collections.Generic.List<PartCartLine>
                    { new PartCartLine { action = CartAction.NewSet, definitionId = firstId, quantity = 1 } },
                supply = new System.Collections.Generic.List<ReservedPartSupply>()
            };
            if (heldUnits > 0)
                held.inventory.cart.supply.Add(new ReservedPartSupply
                    { definitionId = firstId, units = heldUnits, generation = held.inventory.market.generation });
            if (held.inventory.market.generation > 0)
                held.inventory.cart.supply.Add(new ReservedPartSupply
                    { definitionId = firstId, units = 1, generation = held.inventory.market.generation - 1 });
            trace.Assert(CartReservations.Active(held), "ledger held/include fixture carries an active authored-cart hold");
            L1DQueryLedgerParityCase(trace, "active-holds-excluded-from-default-ledger", held, requestIds, false, false);
            L1DQueryLedgerParityCase(trace, "active-holds-included-in-default-ledger", held, requestIds, true, false);

            var borrowed = CartPreviewLiteralTestClone.Copy(source);
            var borrowedRow = borrowed.inventory.market.parts[0];
            borrowedRow.units = 3;
            borrowedRow.initialUnits = Math.Max(borrowedRow.initialUnits, borrowedRow.units);
            borrowed.inventory.market.parts.Reverse();
            L1DQueryLedgerParentOverlayCase(trace, "parent-stock-overlay-before-ledger", borrowed,
                requestIds.ToArray(), firstId);
            trace.Add("LEDGER_INITIALIZATION|authoredRows=" + authoredRows.Count + "|directAliases=" +
                (aliasRow?.definitions.Count ?? 0) + "|equivalentUnstocked=" +
                (!string.IsNullOrEmpty(equivalentUnstockedId)) + "|cases=null,empty,reached-null,duplicate-ref,alias,equivalent,group-order,held/include,parent-overlay");
        }

        static void L1DQueryLedgerConstructorFailure(Trace trace, string label, PlayerProfile baseline,
            Action<PlayerProfile> mutate)
        {
            var candidate = CartPreviewLiteralTestClone.Copy(baseline);
            var frozen = CartPreviewLiteralTestClone.Copy(baseline);
            mutate(candidate); mutate(frozen);
            L1DQueryLedgerWarmCatalogIndex(candidate.catalog);
            string sourceBefore = SourceSnapshot(candidate);
            string catalogBefore = CatalogSnapshot(candidate);
            string marketIndexBefore = C0MarketIndexSnapshot(candidate);
            string catalogIndexBefore = C0CatalogIndexSnapshot(candidate.catalog);
            object[] graphBefore = L1DCollectSourceObjectGraphReferences(candidate).ToArray();
            Exception expected = L1DQueryLedgerCaptureError(() => new LegacyScopedSupplyReference.Ledger(frozen, false));
            bool SameError(Exception actual) => expected != null && actual != null &&
                expected.GetType() == actual.GetType() && expected.Message == actual.Message &&
                (expected as ArgumentException)?.ParamName == (actual as ArgumentException)?.ParamName;
            Exception actual, sparse;
            using (var scope = ScopedMarketReadSet.OpenBorrowed(candidate))
                actual = L1DQueryLedgerCaptureError(() => scope.OpenDefaultLedger(false));
            using (var scope = ScopedMarketReadSet.OpenBorrowed(candidate))
                sparse = L1DQueryLedgerCaptureError(() => scope.OpenTotalLedger(
                    CartQueryInput.Capture(Array.Empty<PartCartLine>()), false));
            bool sourceStable = sourceBefore == SourceSnapshot(candidate) && catalogBefore == CatalogSnapshot(candidate) &&
                marketIndexBefore == C0MarketIndexSnapshot(candidate) &&
                catalogIndexBefore == C0CatalogIndexSnapshot(candidate.catalog) &&
                C0SameReferences(graphBefore, L1DCollectSourceObjectGraphReferences(candidate).ToArray());
            trace.Assert(SameError(actual) && SameError(sparse) && sourceStable,
                label + " / both ledger constructors preserve the exact reached error and source/index/reference graph / legacy=" +
                C0Error(expected) + ";scoped=" + C0Error(actual) + ";sparse=" + C0Error(sparse));
        }

        static Exception L1DQueryLedgerCaptureError(Action action)
        {
            try { action(); return null; }
            catch (Exception error) { return error; }
        }

        static void L1DQueryLedgerWarmCatalogIndex(MechanicalCatalog catalog)
        {
            if (catalog?.parts == null) return;
            foreach (var definition in catalog.parts)
                if (definition != null && !string.IsNullOrEmpty(definition.id)) catalog.Find(definition.id);
        }

        static void L1DQueryLedgerWarmIndex(PlayerProfile profile)
        {
            var index = new System.Collections.Generic.Dictionary<string, NewPartStock>(StringComparer.Ordinal);
            foreach (var row in profile.inventory.market.parts)
                foreach (string id in row.definitions)
                    if (!index.ContainsKey(id)) index.Add(id, row);
            profile.inventory.market.index = index;
        }

        static void L1DQueryLedgerParityCase(Trace trace, string label, PlayerProfile baseline,
            IEnumerable<string> requests, bool includeReserved, bool warmIndex)
        {
            var candidate = CartPreviewLiteralTestClone.Copy(baseline);
            var frozen = CartPreviewLiteralTestClone.Copy(baseline);
            if (warmIndex) { L1DQueryLedgerWarmIndex(candidate); L1DQueryLedgerWarmIndex(frozen); }
            string[] requestIds = requests.ToArray();
            var definitions = requestIds.Select(id => new
            {
                Id = id,
                Actual = candidate.catalog.Find(id),
                Expected = frozen.catalog.Find(id)
            }).ToArray();
            L1DQueryLedgerWarmCatalogIndex(candidate.catalog);
            string sourceBefore = SourceSnapshot(candidate);
            string catalogBefore = CatalogSnapshot(candidate);
            string marketIndexBefore = C0MarketIndexSnapshot(candidate);
            string catalogIndexBefore = C0CatalogIndexSnapshot(candidate.catalog);
            object[] graphBefore = L1DCollectSourceObjectGraphReferences(candidate).ToArray();
            var input = CartQueryInput.Capture(requestIds.Select(id => new PartCartLine
                { action = CartAction.NewSet, definitionId = id }));
            foreach (bool sparse in new[] { false, true })
            {
                bool parity = true;
                using var scope = ScopedMarketReadSet.OpenBorrowed(candidate);
                var actual = sparse ? scope.OpenTotalLedger(input, includeReserved) : scope.OpenDefaultLedger(includeReserved);
                var expected = new LegacyScopedSupplyReference.Ledger(frozen, includeReserved);
                foreach (var request in definitions)
                {
                    var actualDefinition = request.Actual;
                    var expectedDefinition = request.Expected;
                    if (actualDefinition == null || expectedDefinition == null) { parity = false; continue; }
                    parity &= L1DQueryLedgerValuesMatch(actual, expected, actualDefinition, expectedDefinition,
                        1, Math.Max(0, actualDefinition.price), 1);
                }
                bool sourceStable = sourceBefore == SourceSnapshot(candidate) && catalogBefore == CatalogSnapshot(candidate) &&
                    marketIndexBefore == C0MarketIndexSnapshot(candidate) &&
                    catalogIndexBefore == C0CatalogIndexSnapshot(candidate.catalog) &&
                    C0SameReferences(graphBefore, L1DCollectSourceObjectGraphReferences(candidate).ToArray());
                trace.Assert(parity && sourceStable, label + " / " + (sparse ? "sparse" : "default") +
                    " ledger initialization, aliases, sequential take, held totals and source/index/reference purity match frozen L1B / rows=" +
                    baseline.inventory.market.parts.Count + ";includeReserved=" + includeReserved + ";requests=" +
                    string.Join(",", requestIds) + ";sourceStable=" + sourceStable);
            }
        }

        static bool L1DQueryLedgerValuesMatch(ScopedMarketReadSet.ScopedSupplyLedger actual, LegacyScopedSupplyReference.Ledger expected,
            PartDefinition actualDefinition, PartDefinition expectedDefinition, int units, int basePrice, int quantity)
        {
            bool same = actual.Available(actualDefinition) == expected.Available(expectedDefinition) &&
                actual.Held(actualDefinition, true) == expected.Held(expectedDefinition, true) &&
                actual.Held(actualDefinition, false) == expected.Held(expectedDefinition, false);
            var actualTake = actual.Take(actualDefinition, units, basePrice, quantity, false)?.Quote;
            var expectedTake = expected.Take(expectedDefinition, units, basePrice, quantity, false);
            same &= actualTake != null && expectedTake != null && actualTake.Cost == expectedTake.cost &&
                actualTake.Fee == expectedTake.fee && actualTake.LocalUnits == expectedTake.localUnits &&
                actualTake.ExpressUnits == expectedTake.expressUnits &&
                actual.Available(actualDefinition) == expected.Available(expectedDefinition);
            return same;
        }

        static void L1DQueryLedgerParentOverlayCase(Trace trace, string label, PlayerProfile baseline,
            string[] requests, string consumeId)
        {
            var candidate = CartPreviewLiteralTestClone.Copy(baseline);
            var frozen = CartPreviewLiteralTestClone.Copy(baseline);
            candidate.inventory.market.index = null; frozen.inventory.market.index = null;
            var actualDefinition = candidate.catalog.Find(consumeId);
            var expectedDefinition = frozen.catalog.Find(consumeId);
            if (actualDefinition == null || expectedDefinition == null)
            { trace.Assert(false, label + " / actual authored product resolves for overlay read"); return; }
            L1DQueryLedgerWarmCatalogIndex(candidate.catalog);
            string sourceBefore = SourceSnapshot(candidate);
            string catalogBefore = CatalogSnapshot(candidate);
            string marketIndexBefore = C0MarketIndexSnapshot(candidate);
            string catalogIndexBefore = C0CatalogIndexSnapshot(candidate.catalog);
            object[] graphBefore = L1DCollectSourceObjectGraphReferences(candidate).ToArray();
            // A single requested unit is enough to exercise the parent stock overlay while
            // keeping the fixture work bounded and using the authored product's own price.
            const int count = 1;
            var scope = ScopedMarketReadSet.OpenBorrowed(candidate);
            try
            {
                var expectedStock = LegacyScopedSupplyReference.Stock(frozen, expectedDefinition);
                int expectedBeforeUnits = expectedStock?.units ?? 0;
                int[] expectedPositions = expectedStock == null ? Array.Empty<int>() :
                    Enumerable.Range(0, frozen.inventory.market.parts.Count)
                        .Where(index => ReferenceEquals(frozen.inventory.market.parts[index], expectedStock)).ToArray();
                var actualConsume = scope.Consume(actualDefinition, count, false);
                var expectedConsume = LegacyScopedSupplyReference.Consume(frozen, expectedDefinition, count, false);
                int expectedAfterUnits = expectedStock?.units ?? 0;
                bool quote = actualConsume.Quote.Cost == expectedConsume.cost &&
                    actualConsume.Quote.Fee == expectedConsume.fee && actualConsume.Quote.LocalUnits == expectedConsume.localUnits &&
                    actualConsume.Quote.ExpressUnits == expectedConsume.expressUnits;
                var stockDeltas = actualConsume.StockDeltas;
                bool deltaOrder = expectedConsume.localUnits > 0
                    ? stockDeltas.Length == 1 && stockDeltas[0].Before == expectedBeforeUnits &&
                        stockDeltas[0].After == expectedAfterUnits &&
                        stockDeltas[0].Positions.SequenceEqual(expectedPositions)
                    : stockDeltas.Length == 0;
                var actualLedger = scope.OpenDefaultLedger(false);
                var input = CartQueryInput.Capture(requests.Select(id => new PartCartLine
                    { action = CartAction.NewSet, definitionId = id, quantity = 1 }));
                var sparseLedger = scope.OpenTotalLedger(input, false);
                var expectedLedger = new LegacyScopedSupplyReference.Ledger(frozen, false);
                bool parity = quote && deltaOrder;
                foreach (string id in requests)
                {
                    var a = candidate.catalog.Find(id); var e = frozen.catalog.Find(id);
                    if (a == null || e == null) { parity = false; continue; }
                    parity &= actualLedger.Available(a) == expectedLedger.Available(e) &&
                        sparseLedger.Available(a) == expectedLedger.Available(e) &&
                        actualLedger.Held(a, true) == expectedLedger.Held(e, true) &&
                        actualLedger.Held(a, false) == expectedLedger.Held(e, false);
                }
                var secondConsume = scope.Consume(actualDefinition, count, false);
                var expectedSecond = LegacyScopedSupplyReference.Consume(frozen, expectedDefinition, count, false);
                var reopened = scope.OpenTotalLedger(input, false);
                var freshReference = new LegacyScopedSupplyReference.Ledger(frozen, false);
                trace.Assert(stockDeltas.Length == 1 && stockDeltas[0].IdentityGroup == 0 &&
                    expectedPositions.Length == 1 && expectedPositions[0] > 0 && expectedSecond.localUnits == 1 &&
                    secondConsume.Quote.LocalUnits == expectedSecond.localUnits &&
                    sparseLedger.Available(actualDefinition) == expectedLedger.Available(expectedDefinition) &&
                    reopened.Available(actualDefinition) == freshReference.Available(expectedDefinition),
                    label + " / a group registered out of shelf order retains its captured quantity and a reopened sparse ledger sees the later overlay");
                bool sourceStable = sourceBefore == SourceSnapshot(candidate) && catalogBefore == CatalogSnapshot(candidate) &&
                    marketIndexBefore == C0MarketIndexSnapshot(candidate) &&
                    catalogIndexBefore == C0CatalogIndexSnapshot(candidate.catalog) &&
                    C0SameReferences(graphBefore, L1DCollectSourceObjectGraphReferences(candidate).ToArray());
                trace.Assert(parity && sourceStable, label + " / parent overlay, ordered stock positions/quantity delta, frozen ledger and candidate source/index/reference purity / quote=" + quote + ";deltaOrder=" + deltaOrder + ";sourceStable=" + sourceStable);
            }
            finally { scope.Dispose(); }
        }

        static void L1DQueryReservationScopeChecks(Trace trace)
        {
            L1DQueryLedgerInitializationChecks(trace);
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out var carId, 20261107u);
            PartDefinition definition = null;
            PartCartLine line = null;
            bool activeHold = false;
            var vehicleSpec = source.catalog.Spec(source.cars.Find(value => value.instanceId == carId).vehicleId);
            foreach (var candidate in source.catalog.parts.Where(value => value != null && value.price > 0)
                .OrderBy(value => value.id, StringComparer.Ordinal))
            {
                if (!source.catalog.Fits(vehicleSpec, candidate)) continue;
                var candidateStock = source.inventory.market.parts.FirstOrDefault(value => value != null && value.units > 0 &&
                    value.definitions != null && value.definitions.Contains(candidate.id) &&
                    value.definitions.Any(alias => alias != candidate.id && source.catalog.Find(alias) != null));
                if (candidateStock == null) continue;
                var trial = CartPreviewLiteralTestClone.Copy(source);
                trial.inventory.cart = null;
                var trialLine = new PartCartLine { action = CartAction.NewSet, definitionId = candidate.id, quantity = 1 };
                CartReservations.Capture(trial, carId, new[] { trialLine });
                bool held = CartReservations.Active(trial) && trial.inventory.cart.supply.Any(value =>
                    value != null && value.definitionId == candidate.id && value.units > 0);
                if (!held) continue;
                source = trial; definition = candidate; line = trialLine; activeHold = true; break;
            }
            trace.Assert(definition != null && activeHold, "reservation scope selects actual authored market stock that creates an active held supply row");
            trace.Assert(activeHold, "reservation override fixture has an actual active held supply row");
            if (definition == null || !activeHold) { trace.Add("OPEN|borrowed-market-reservation-seam|actual authored active hold unavailable"); return; }

            L1DQuerySparseTotalParity(trace, "sparse quote with active local supply reservation", source, carId, line, success: true,
                expectReservationCapture: true);

            // Keep a real active reservation, but split its held quantity across
            // the current and a prior market generation and key one row by an
            // authored alias from the same stock identity.
            var heldStock = source.inventory.market.parts.First(row => row.definitions.Contains(line.definitionId));
            string heldAlias = heldStock.definitions.FirstOrDefault(id => id != line.definitionId && source.catalog.Find(id) != null);
            if (heldAlias != null)
            {
                // Pin a warm index before adding a duplicate shelf alias: the
                // cold legacy index builder rejects duplicate keys by design.
                PartsMarket.Stock(source, definition);
                var capturedSupply = source.inventory.cart.supply;
                int originalGeneration = source.inventory.market.generation;
                int originalStockUnits = heldStock.units;
                int originalLineQuantity = line.quantity;
                int originalReservedQuantity = source.inventory.cart.lines[0].quantity;
                int originalDefinitionCount = heldStock.definitions.Count;
                try
                {
                    if (source.inventory.market.generation == 0) source.inventory.market.generation = 1;
                    heldStock.units = 1;
                    line.quantity = 3;
                    source.inventory.cart.lines[0].quantity = 3;
                    source.inventory.cart.supply = new List<ReservedPartSupply>
                    {
                        new ReservedPartSupply { definitionId = line.definitionId, units = 1,
                            generation = source.inventory.market.generation },
                        new ReservedPartSupply { definitionId = heldAlias, units = 1,
                            generation = source.inventory.market.generation - 1 }
                    };
                    L1DQuerySparseTotalParity(trace, "sparse quote with mixed-generation alias holds", source, carId, line,
                        success: true, expectReservationCapture: true, expectedAvailableBefore: 2);
                    // The repeated shelf alias must not make its single keyed
                    // reservation count more than once.
                    heldStock.definitions.Add(heldAlias);
                    L1DQuerySparseTotalParity(trace, "sparse quote with duplicate shelf alias", source, carId, line,
                        success: true, expectReservationCapture: true, expectedAvailableBefore: 2);
                }
                finally
                {
                    while (heldStock.definitions.Count > originalDefinitionCount)
                        heldStock.definitions.RemoveAt(heldStock.definitions.Count - 1);
                    source.inventory.market.generation = originalGeneration;
                    heldStock.units = originalStockUnits;
                    line.quantity = originalLineQuantity;
                    source.inventory.cart.lines[0].quantity = originalReservedQuantity;
                    source.inventory.cart.supply = capturedSupply;
                }
            }
            else trace.Add("OPEN|sparse-alias-hold|no authored alias in selected market identity");

            // A cold index exercises the ordered shelf scan; a deliberately stale
            // warm entry verifies parity when the legacy anchor lookup points at a
            // different row than the current ordered shelf contents.
            var savedIndex = source.inventory.market.index;
            source.inventory.market.index = null;
            try { L1DQuerySparseTotalParity(trace, "sparse quote with cold stock index", source, carId, line, success: true,
                expectReservationCapture: true); }
            finally { source.inventory.market.index = savedIndex; }
            var otherStock = source.inventory.market.parts.FirstOrDefault(row => row != heldStock && row.units > 0);
            if (otherStock != null)
            {
                var warmIndex = source.inventory.market.index == null
                    ? new Dictionary<string, NewPartStock>(StringComparer.Ordinal)
                    : new Dictionary<string, NewPartStock>(source.inventory.market.index, StringComparer.Ordinal);
                warmIndex[heldStock.definitions[0]] = otherStock;
                source.inventory.market.index = warmIndex;
                try { L1DQuerySparseTotalParity(trace, "sparse quote with stale warm anchor index", source, carId, line, success: true,
                    expectReservationCapture: true); }
                finally { source.inventory.market.index = savedIndex; }
            }

            var originalSupply = source.inventory.cart.supply;
            source.inventory.cart.supply = new List<ReservedPartSupply>(originalSupply) { null };
            try { L1DQuerySparseTotalParity(trace, "null reservation entry preserves setup failure order", source, carId, line, success: false); }
            finally { source.inventory.cart.supply = originalSupply; }

            int generation = source.inventory.market.generation;
            source.inventory.cart.supply = new List<ReservedPartSupply>
            {
                new ReservedPartSupply { definitionId = line.definitionId, generation = generation, units = int.MaxValue },
                new ReservedPartSupply { definitionId = line.definitionId, generation = generation, units = 1 }
            };
            try { L1DQuerySparseTotalParity(trace, "overflowing matching holds preserve the checked setup exception", source, carId, line, success: false); }
            finally { source.inventory.cart.supply = originalSupply; }

            var unrelated = source.inventory.market.parts.Last(row => !row.definitions.Contains(line.definitionId));
            string unrelatedAlias = unrelated.definitions[0];
            unrelated.definitions[0] = null;
            try { L1DQuerySparseTotalParity(trace, "malformed unrequested alias precedes cart rows", source, carId, line, success: false); }
            finally { unrelated.definitions[0] = unrelatedAlias; }

            foreach (bool ownerFlag in new[] { false, true })
            {
                source.inventory.usingCartReservation = ownerFlag;
                L1DRunReservationScopeCase(trace, source, carId, line, ownerFlag, null, false,
                    "default-owner-flag-" + ownerFlag);
                L1DRunReservationScopeCase(trace, source, carId, line, ownerFlag, !ownerFlag, false,
                    "override-before-catalog-owner-flag-" + ownerFlag);
                L1DRunReservationScopeCase(trace, source, carId, line, ownerFlag, !ownerFlag, true,
                    "override-after-catalog-owner-flag-" + ownerFlag);
            }

            source.inventory.usingCartReservation = false;
            var cash = source.cash;
            string profileBefore = SourceSnapshot(source);
            object[] referencesBefore = C0ProfileReferences(source);
            using (var reader = CartApplyCatalogReaders.Scoped(source.catalog))
            {
                var scopedReader = reader as CartApplyWorkingSet.ScopedCartCatalogRead;
                trace.Assert(scopedReader != null, "preview cash seam has the concrete borrowed parent catalog scope");
                if (scopedReader != null)
                {
                    var state = new CartApplyWorkingSet(source, reader);
                    state.InitializePreviewCash(int.MaxValue / 2);
                    bool privateBaseline = !state.HasCashRead && !state.CashBeforeValue.HasValue &&
                        !state.CashAfterValue.HasValue && !state.CashDeltaValue.HasValue;
                    int value = state.Cash;
                    bool cashReadUsesOnlySentinel = state.HasCashRead && value == int.MaxValue / 2 &&
                        state.CashBeforeValue == int.MaxValue / 2 && state.CashAfterValue == int.MaxValue / 2 &&
                        state.CashDeltaValue == 0;
                    state.Dispose();
                    bool borrowedReaderSurvived = state.IsDisposed && !scopedReader.IsDisposed &&
                        reader.FindDefinition(definition.id) != null;
                    trace.Assert(privateBaseline && cashReadUsesOnlySentinel && borrowedReaderSurvived &&
                        source.cash == cash && profileBefore == SourceSnapshot(source) &&
                        C0SameReferences(referencesBefore, C0ProfileReferences(source)),
                        "preview cash initializer establishes a private baseline without reading/writing owner cash; child disposal preserves parent reader");
                    trace.Add("PREVIEW_CASH_SEAM|baselineUnobserved=" + privateBaseline + "|sentinelRead=" +
                        cashReadUsesOnlySentinel + "|borrowedReaderAlive=" + borrowedReaderSurvived);
                }
            }
        }

        static void L1DQuerySparseTotalParity(Trace trace, string label, PlayerProfile source, string carId,
            PartCartLine line, bool success, bool expectReservationCapture = false, int? expectedAvailableBefore = null)
        {
            var input = CartQueryInput.Capture(new[] { line });
            var reservations = L1DQueryEmptyReservations();
            var policy = ValuationPolicy.Defaults();
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            var before = SourceSnapshot(source);
            var stockBefore = C0MarketIndexSnapshot(source);
            var full = L1DQueryInvoke(source, carId, input, reservations, CartQueryPurpose.TotalOnly,
                CartQueryOutputRequest.None, policy, clock, true, false, trace, label + " / full",
                includeReadProvenance: false)?.TotalResult;
            var timing = new long[(int)CartQueryWorkTiming.Phase.Count];
            CartQueryTotalResult sparse;
            using (CartQueryWorkTiming.Attach(timing))
                sparse = L1DQueryInvoke(source, carId, input, reservations, CartQueryPurpose.TotalOnly,
                    CartQueryOutputRequest.None, policy, clock, true, false, trace, label + " / sparse",
                    includeReadProvenance: false, useSparseTotalLedger: true)?.TotalResult;
            bool reservationCapture = timing[(int)CartQueryWorkTiming.Phase.TotalReservationCapture] > 0;
            bool expectedQuote = !expectedAvailableBefore.HasValue ||
                full?.PurchaseRows.FirstOrDefault()?.AvailableBefore == expectedAvailableBefore.Value &&
                sparse?.PurchaseRows.FirstOrDefault()?.AvailableBefore == expectedAvailableBefore.Value &&
                full.PurchaseRows.Any(row => row.ExpressUnits > 0 && row.Fee > 0) &&
                sparse.PurchaseRows.Any(row => row.ExpressUnits > 0 && row.Fee > 0);
            trace.Assert(full?.Success == success && sparse?.Success == success &&
                full.ErrorStage == sparse.ErrorStage && full.ErrorIndex == sparse.ErrorIndex &&
                full.ErrorType == sparse.ErrorType && full.ErrorMessage == sparse.ErrorMessage &&
                full.ErrorParameterName == sparse.ErrorParameterName &&
                L1DPresentationValuesEqual(full, sparse) &&
                (success ? full.PurchaseRows.Length > 0 : full.ErrorStage == CartQueryErrorStage.TotalSetup) &&
                before == SourceSnapshot(source) && stockBefore == C0MarketIndexSnapshot(source) &&
                (!expectReservationCapture || reservationCapture) && expectedQuote,
                label + " / exact pricing, supply or first error and owner/index purity");
        }

        static void L1DRunReservationScopeCase(Trace trace, PlayerProfile baseline, string carId, PartCartLine line,
            bool sourceFlag, bool? policyOverride, bool setAfterCatalog, string label)
        {
            C0Fixture fixture;
            try { fixture = C0BuildFixture(baseline, carId, new[] { line }, C0CatalogShape.Warm); }
            catch (Exception error)
            { trace.Assert(false, "reservation seam has independent authored fixture / " + label + " / " + C0Error(error)); return; }

            fixture.Live.inventory.usingCartReservation = sourceFlag;
            fixture.Frozen.inventory.usingCartReservation = policyOverride ?? sourceFlag;
            // The frozen helper lazily creates market/catalog lookup indexes. Give those reads
            // a disposable independent profile so the purity assertion observes only the
            // candidate's live input graph.
            var legacyReadOwner = CartPreviewLiteralTestClone.Copy(fixture.Live);
            var legacyReadDefinition = legacyReadOwner.catalog.Find(line.definitionId);
            string sourceBefore = SourceSnapshot(fixture.Live);
            object[] referencesBefore = C0ProfileReferences(fixture.Live);
            var candidateDefinition = fixture.Live.catalog.Find(line.definitionId);
            var expectedDefinition = fixture.Frozen.catalog.Find(line.definitionId);
            var candidateCar = fixture.Live.cars.Find(value => value.instanceId == carId);
            int count = InventoryUnits.Count(fixture.Live, candidateCar, candidateDefinition);
            int basePrice = InventoryPricing.NewSet(candidateDefinition);
            var expectedQuote = LegacyScopedSupplyReference.Quote(fixture.Frozen, expectedDefinition, count);
            var expectedConsume = LegacyScopedSupplyReference.Consume(fixture.Frozen, expectedDefinition, count);
            bool earlyStore = false, sameReader = false, overrideDoesNotAffectRawReads = false;
            bool quoteParity = false, consumeParity = false, childDisposed = false, parentAlive = false;

            using (var reader = CartApplyCatalogReaders.Scoped(fixture.Live.catalog))
            {
                var parent = reader as CartApplyWorkingSet.ScopedCartCatalogRead;
                var state = new CartApplyWorkingSet(fixture.Live, reader);
                if (policyOverride.HasValue && !setAfterCatalog)
                {
                    state.SetUsingCartReservation(policyOverride.Value);
                    var marketField = typeof(CartApplyWorkingSet).GetField("market",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    earlyStore = marketField != null && marketField.GetValue(state) == null;
                }
                var borrowed = state.Catalog;
                sameReader = ReferenceEquals(reader, borrowed);
                var supply = state.Supply;
                var marketFieldAfterOpen = typeof(CartApplyWorkingSet).GetField("market",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var market = marketFieldAfterOpen?.GetValue(state) as ScopedMarketReadSet;
                int available = market?.Available(candidateDefinition) ?? -1;
                int held = market?.Held(candidateDefinition) ?? -1;
                int ledgerAvailableBefore = market?.OpenDefaultLedger(false).Available(candidateDefinition) ?? -1;
                if (policyOverride.HasValue && setAfterCatalog) state.SetUsingCartReservation(policyOverride.Value);
                int ledgerAvailableAfter = market?.OpenDefaultLedger(false).Available(candidateDefinition) ?? -1;
                overrideDoesNotAffectRawReads = available == LegacyScopedSupplyReference.Available(legacyReadOwner, legacyReadDefinition) &&
                    held == LegacyScopedSupplyReference.Held(legacyReadOwner, legacyReadDefinition, true) &&
                    ledgerAvailableBefore == ledgerAvailableAfter;

                var quote = supply.Quote(candidateDefinition, count, false, 1);
                quoteParity = quote.Cost == expectedQuote.cost && quote.Fee == expectedQuote.fee &&
                    quote.LocalUnits == expectedQuote.localUnits && quote.ExpressUnits == expectedQuote.expressUnits;
                var consume = supply.Consume(candidateDefinition, count, false);
                consumeParity = consume.Quote.Cost == expectedConsume.cost && consume.Quote.Fee == expectedConsume.fee &&
                    consume.Quote.LocalUnits == expectedConsume.localUnits && consume.Quote.ExpressUnits == expectedConsume.expressUnits &&
                    L1DStockDeltasMatch(consume.StockDeltas, fixture.Baseline.inventory.market.parts,
                        fixture.Frozen.inventory.market.parts) &&
                    L1DHoldDeltasMatch(consume.HoldDeltas, fixture.Baseline.inventory.cart.supply,
                        fixture.Frozen.inventory.cart.supply);
                state.Dispose();
                childDisposed = state.IsDisposed;
                parentAlive = parent != null && !parent.IsDisposed && reader.FindDefinition(line.definitionId) != null;
            }

            bool inputFlagAndSourceStable = fixture.Live.inventory.usingCartReservation == sourceFlag &&
                sourceBefore == SourceSnapshot(fixture.Live) &&
                C0SameReferences(referencesBefore, C0ProfileReferences(fixture.Live));
            trace.Assert(sameReader && (!policyOverride.HasValue || setAfterCatalog || earlyStore),
                label + " / borrowed reader identity and override-before-open ownership boundary");
            trace.Assert(overrideDoesNotAffectRawReads, label + " / override changes only Quote/Consume, not Available/Held/default-ledger reads");
            trace.Assert(quoteParity && consumeParity, label + " / quote and exact stock/hold COW deltas match independent frozen legacy supply functions");
            trace.Assert(childDisposed && parentAlive, label + " / child disposes fully while borrowed parent reader remains usable");
            trace.Assert(inputFlagAndSourceStable, label + " / owner reservation flag, market, holds, and graph refs remain unchanged");
            trace.Add("RESERVATION_SCOPE|" + label + "|ownerFlag=" + sourceFlag + "|override=" +
                (policyOverride.HasValue ? policyOverride.Value.ToString() : "default") + "|setAfter=" + setAfterCatalog +
                "|earlyStore=" + earlyStore + "|rawReadStable=" + overrideDoesNotAffectRawReads +
                "|quote=" + quoteParity + "|consume=" + consumeParity + "|source=" + inputFlagAndSourceStable +
                "|parent=" + parentAlive);
        }

        static bool L1DStockDeltasMatch(CartApplySupplyDelta[] deltas,
            System.Collections.Generic.IList<NewPartStock> before, System.Collections.Generic.IList<NewPartStock> after)
        {
            var changed = new System.Collections.Generic.List<Tuple<int, int, int>>();
            for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
            {
                int oldUnits = before[i]?.units ?? 0, newUnits = after[i]?.units ?? 0;
                if (oldUnits != newUnits) changed.Add(Tuple.Create(i, oldUnits, newUnits));
            }
            if (changed.Count == 0) return deltas != null && deltas.Length == 0;
            return deltas != null && deltas.Length == changed.Count && deltas.All(delta => delta != null && !delta.IsHold &&
                delta.Positions.Length == 1 && changed.Any(item => item.Item1 == delta.Positions[0] &&
                    item.Item2 == delta.Before && item.Item3 == delta.After));
        }

        static bool L1DHoldDeltasMatch(CartApplySupplyDelta[] deltas,
            System.Collections.Generic.IList<ReservedPartSupply> before, System.Collections.Generic.IList<ReservedPartSupply> after)
        {
            var changed = new System.Collections.Generic.List<Tuple<int, int, int>>();
            for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
            {
                int oldUnits = before[i]?.units ?? 0, newUnits = after[i]?.units ?? 0;
                if (oldUnits != newUnits) changed.Add(Tuple.Create(i, oldUnits, newUnits));
            }
            if (changed.Count == 0) return deltas != null && deltas.Length == 0;
            return deltas != null && deltas.Length == changed.Count && deltas.All(delta => delta != null && delta.IsHold &&
                delta.Positions.Length == 1 && changed.Any(item => item.Item1 == delta.Positions[0] &&
                    item.Item2 == delta.Before && item.Item3 == delta.After));
        }

        static void L1DComparePhysical(Trace trace, string label, CartQueryPhysicalResult actual,
            PlayerProfile frozen, string carId, PartCartLine[] rows, ValuationPolicy policy,
            CartQueryOutputRequest output)
        {
            bool disposed, children;
            int tokens;
            RuntimeEntropy.IdentityObservation observation;
            // The frozen legacy preview always operates on a disposable profile with its
            // private cash sentinel. Model that preview baseline for the expected C1 apply;
            // validating the caller's (possibly invalid) cash here would test checkout rules.
            var previewBaseline = CartPreviewLiteralTestClone.Copy(frozen);
            previewBaseline.cash = int.MaxValue / 2;
            var expected = C1Evaluate(previewBaseline, carId, rows, true, policy, null,
                out disposed, out children, out tokens, out observation);
            bool outcome = actual != null && actual.Success == expected.Succeeded;
            if (expected.Succeeded)
                outcome &= actual?.ApplyResult != null &&
                    TypedCanonical(actual.ApplyResult, new System.Collections.Generic.Dictionary<string, string>()) ==
                    TypedCanonical(expected, new System.Collections.Generic.Dictionary<string, string>());
            else
                outcome &= actual != null && actual.ErrorType == expected.ErrorType && actual.ErrorMessage == expected.ErrorMessage &&
                    actual.ErrorParameterName == expected.ErrorParameterName && actual.ErrorIndex == expected.ErrorIndex;
            string[] targets = output.TargetCarIds;
            bool inspections = actual != null && (expected.Succeeded
                ? L1DPhysicalPreviewPresence(actual.Current, targets, output.IncludeCurrent) &&
                    L1DPhysicalPreviewPresence(actual.Proposed, targets, output.IncludeProposed)
                : actual.Current == null && actual.Proposed == null);
            var inspectionDiagnostics = new System.Collections.Generic.List<string>();
            if (actual?.Success == true && expected.Succeeded && inspections && targets != null)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    var currentProfile = CartPreviewLiteralTestClone.Copy(frozen);
                    var currentCar = currentProfile.cars.Find(value => value != null && value.instanceId == targets[i]);
                    if (output.IncludeCurrent)
                    {
                        if (currentCar == null) { inspections = false; continue; }
                        var currentBuild = InspectionBuild.Capture(currentProfile, currentCar);
                        var currentInspection = L1DQueryCaptureInspection(currentBuild, output.RunUnassistedProbe);
                        inspections &= L1DPhysicalPreviewMatches(actual.Current[i], currentCar,
                            currentProfile, carId, rows, actual.ApplyResult, null,
                            currentBuild.build, currentBuild, currentInspection,
                            currentBuild.components, currentBuild.components, out string currentDetails);
                        if (currentDetails != "ok") inspectionDiagnostics.Add("Current[" + i + "]:" + currentDetails);
                    }
                    if (output.IncludeProposed)
                    {
                        var proposedSourceProfile = CartPreviewLiteralTestClone.Copy(frozen);
                        var proposedProfile = CartPreviewLiteralTestClone.Copy(proposedSourceProfile);
                        var proposedCar = proposedProfile.cars.Find(value => value != null && value.instanceId == targets[i]);
                        if (proposedCar == null) { inspections = false; continue; }
                        var proposedCall = CartQueryReferenceInvoke(() =>
                        {
                            if (proposedCar.instanceId == carId)
                                return LegacyCartQueryReference.Preview(proposedProfile, proposedCar, rows);
                            var applyCar = proposedProfile.cars.Single(value => value.instanceId == carId);
                            var projected = LegacyCartQueryReference.PreviewProfile(proposedProfile, applyCar, rows);
                            var target = projected.cars.Single(value => value.instanceId == proposedCar.instanceId);
                            return InspectionBuild.Capture(projected, target);
                        });
                        var proposedBuild = proposedCall.Value as InspectionBuild;
                        if (proposedCall.Error != null || proposedBuild == null) { inspections = false; continue; }
                        var proposedInspection = L1DQueryCaptureInspection(proposedBuild, output.RunUnassistedProbe);
                        // Retain frozen JSON preview as the numeric/inspection oracle. Obtain raw
                        // proposed PartInstance values with frozen C1 Apply on a literal clone.
                        // The legacy JSON round-trip can normalize null and empty StorageId values.
                        var rawProposedProfile = CartPreviewLiteralTestClone.Copy(proposedSourceProfile);
                        rawProposedProfile.cash = int.MaxValue / 2;
                        bool rawOwnsReservation = LegacyCartQueryReference.SameCart(rawProposedProfile,
                            carId, rows);
                        rawProposedProfile.inventory.usingCartReservation =
                            LegacyCartQueryReference.Matches(rawProposedProfile, carId, rows);
                        var rawApplyError = C1Frozen(rawProposedProfile, carId, rows, true,
                            ValuationPolicy.Defaults(), out RuntimeEntropy.IdentityObservation rawObservation);
                        rawProposedProfile.inventory.usingCartReservation = false;
                        if (rawOwnsReservation) LegacyCartQueryReference.ClearReservation(rawProposedProfile);
                        if (rawApplyError != null)
                        {
                            inspections = false;
                            inspectionDiagnostics.Add("Proposed[" + i + "]:raw frozen C1 Apply failed: " + C0Error(rawApplyError));
                            continue;
                        }
                        var rawProposedCar = rawProposedProfile.cars.Find(value => value != null &&
                            value.instanceId == proposedCar.instanceId);
                        if (rawProposedCar == null)
                        {
                            inspections = false;
                            inspectionDiagnostics.Add("Proposed[" + i + "]:raw frozen C1 target missing");
                            continue;
                        }
                        var rawProposedBuild = InspectionBuild.Capture(rawProposedProfile, rawProposedCar);
                        bool rawJsonPartControl = L1DPhysicalRawJsonPartControl(proposedSourceProfile, carId, rows,
                            proposedCall.Identities, rawObservation, proposedBuild.components, rawProposedBuild.components,
                            out string rawJsonDiff);
                        // The numerical oracle serializes its private profile and can normalize
                        // raw fields such as StorageId and individual member DefinitionId.
                        if (!rawJsonPartControl)
                            trace.Add("LEGACY_JSON_PART_DIFFERENCE|" + label + "|target=" + i + "|" + rawJsonDiff);
                        inspections &= L1DPhysicalPreviewMatches(actual.Proposed[i], proposedCar,
                            proposedSourceProfile, carId, rows, actual.ApplyResult, rawObservation,
                            proposedBuild.build, proposedBuild, proposedInspection,
                            rawProposedBuild.components, proposedBuild.components, out string proposedDetails);
                        string storageDiff = L1DQueryPhysicalStorageDifference(
                            actual.Proposed[i]?.Build?.Components, proposedBuild.components, rawProposedBuild.components);
                        if (!string.IsNullOrEmpty(storageDiff)) proposedDetails += ";storage=" + storageDiff;
                        if (!rawJsonPartControl) proposedDetails += ";raw/json PartInstance control=" + rawJsonDiff;
                        if (proposedDetails != "ok") inspectionDiagnostics.Add("Proposed[" + i + "]:" + proposedDetails);
                    }
                }
            }
            trace.Assert(outcome && inspections, label + " / independent C1 effects and requested Current-before/Proposed-after inspection snapshots");
            trace.Add("PHYSICAL_RESULT|" + label + "|expectedC1=" + expected.Succeeded +
                "|actual=" + (actual == null ? "null" : actual.Success.ToString()) +
                "|requestedCurrent=" + (output.IncludeCurrent ? targets?.Length ?? 0 : 0) +
                "|requestedProposed=" + (output.IncludeProposed ? targets?.Length ?? 0 : 0) +
                "|inspectionFields=" + inspections + "|previewDiffs=" + string.Join(" || ", inspectionDiagnostics) +
                "|details=" + (expected.Succeeded ? "independent raw CarInspection field mapping" : expected.ErrorType + "/" + expected.ErrorMessage));
        }

        static bool L1DPhysicalPreviewPresence(CartPhysicalPreview[] values, string[] targets, bool requested)
        {
            if (!requested) return values == null;
            if (targets == null) return values == null;
            if (values == null || values.Length != targets.Length) return false;
            for (int i = 0; i < targets.Length; i++)
                if (values[i] == null || values[i].TargetCarId != targets[i]) return false;
            return true;
        }

        static CarInspection L1DQueryCaptureInspection(InspectionBuild build, bool runUnassistedProbe)
        {
            var simulation = CarInspection.PrepareCar(build);
            return CarInspection.CalculatePrepared(build, simulation, runUnassistedProbe);
        }

        static bool L1DPhysicalPreviewMatches(CartPhysicalPreview actual, OwnedCar car,
            PlayerProfile expectedProfile, string carId, PartCartLine[] rows, OrderedCartApplyResult applyResult,
            RuntimeEntropy.IdentityObservation observation, BuildResolution expectedResolution,
            InspectionBuild expectedBuild, CarInspection expectedInspection,
            System.Collections.Generic.IList<PartInstance> rawExpectedComponents,
            System.Collections.Generic.IList<PartInstance> jsonExpectedComponents, out string details)
        {
            var diffs = new System.Collections.Generic.List<string>();
            details = "invalid preview/reference";
            if (actual == null || car == null || expectedBuild == null || expectedResolution == null) return false;
            var expectedCar = CartApplyIdentityRef.Existing(car.instanceId);
            CartApplyIdentityRef? expectedEngine = string.IsNullOrEmpty(car.engineAssemblyId)
                ? (CartApplyIdentityRef?)null : CartApplyIdentityRef.Existing(car.engineAssemblyId);
            bool basics = actual.TargetCarId == car.instanceId && actual.CarIdentity.Equals(expectedCar) &&
                Nullable.Equals(actual.EngineIdentity, expectedEngine) && actual.Build != null &&
                actual.Build.Drivable == expectedResolution.Drivable && actual.Build.SafeRpm.Equals(expectedResolution.safeRpm) &&
                actual.Build.SafeTorqueNm.Equals(expectedResolution.safeTorqueNm) &&
                actual.Build.Errors.SequenceEqual(expectedResolution.errors) &&
                actual.Build.Warnings.SequenceEqual(expectedResolution.warnings) &&
                L1DFuelSnapshotMatchesRaw(actual.StartingFuel, expectedBuild.startingFuel) &&
                L1DFluidSnapshotMatchesRaw(actual.StartingFluids, expectedBuild.startingFluids);
            bool components = L1DPhysicalComponentsMatch(actual.Build?.Components, rawExpectedComponents,
                expectedProfile, carId, rows, applyResult, observation, out string componentDiffs);
            bool jsonStructure = L1DPhysicalComponentListsSameStructure(jsonExpectedComponents, rawExpectedComponents);
            if (!jsonStructure) componentDiffs += "; frozen JSON-preview slot/definition order differs";
            components &= jsonStructure;
            bool inspection = L1DInspectionProjectionMatches(actual.Inspection, expectedInspection);
            if (!basics) diffs.Add("basics/fuel/fluid differs");
            if (!components) diffs.Add("components=" + componentDiffs);
            if (!inspection) diffs.Add("inspection scalar/array/warnings/mass mapping differs");
            details = diffs.Count == 0 ? "ok" : string.Join("; ", diffs);
            return basics && components && inspection;
        }

        static bool L1DFuelSnapshotMatchesRaw(CartApplyFuelSnapshot actual, FuelState expected)
        {
            if (actual == null || expected == null) return actual == null && expected == null;
            return actual.Litres.Equals(expected.litres) &&
                actual.CumulativeUsedLitres.Equals(expected.cumulativeUsedLitres) &&
                actual.FlowLitresPerSecond.Equals(expected.flowLitresPerSecond);
        }

        static bool L1DFluidSnapshotMatchesRaw(CartApplyFluidSnapshot actual, FluidState expected)
        {
            if (actual == null || expected == null) return actual == null && expected == null;
            return actual.OilLitres.Equals(expected.oilLitres) && actual.CoolantLitres.Equals(expected.coolantLitres) &&
                actual.OilTemperatureC.Equals(expected.oilTemperatureC) && actual.OilPressureBar.Equals(expected.oilPressureBar) &&
                actual.CoolantPressureBar.Equals(expected.coolantPressureBar) && actual.OilCondition.Equals(expected.oilCondition) &&
                actual.OilConsumedLitres.Equals(expected.oilConsumedLitres) && actual.OilLeakedLitres.Equals(expected.oilLeakedLitres) &&
                actual.CoolantLostLitres.Equals(expected.coolantLostLitres) && actual.ServiceElapsedSeconds.Equals(expected.serviceElapsedSeconds) &&
                actual.OilBurnLps.Equals(expected.oilBurnLps) && actual.OilLeakLps.Equals(expected.oilLeakLps) &&
                actual.CoolantLeakLps.Equals(expected.coolantLeakLps) && actual.CoolantVentLps.Equals(expected.coolantVentLps);
        }

        static bool L1DPhysicalComponentsMatch(CartBuildComponentSnapshot[] actual,
            System.Collections.Generic.IList<PartInstance> expected, PlayerProfile source, string carId,
            PartCartLine[] rows, OrderedCartApplyResult applyResult, RuntimeEntropy.IdentityObservation observation,
            out string details)
        {
            var diffs = new System.Collections.Generic.List<string>();
            details = "ok";
            if (actual == null || expected == null || actual.Length != expected.Count || applyResult == null || source == null)
            {
                details = "array/reference shape actual=" + (actual == null ? "null" : actual.Length.ToString()) +
                    " expected=" + (expected == null ? "null" : expected.Count.ToString()) +
                    " apply=" + (applyResult != null) + " source=" + (source != null);
                return false;
            }
            var emissions = observation == null ? new System.Collections.Generic.List<IdentityExpectedEmission>() :
                C1RawApplyIdentityExpectedEmissions(source, carId, rows);
            var legacyIds = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            bool mapped = observation == null ? emissions.Count == 0 :
                observation.Closed && !observation.Overflowed && observation.Count == emissions.Count;
            if (!mapped) diffs.Add("identity emissions mapped=" + mapped + " expected=" + emissions.Count +
                " observed=" + (observation == null ? "null" : observation.Count.ToString()) +
                " closed=" + (observation?.Closed.ToString() ?? "n/a") + " overflow=" + (observation?.Overflowed.ToString() ?? "n/a"));
            for (int i = 0; observation != null && i < Math.Min(observation.Count, emissions.Count); i++)
            {
                var entropy = observation.EventAt(i);
                mapped &= entropy.Scope == emissions[i].Scope;
                legacyIds[emissions[i].Key] = entropy.Scope + "-" + entropy.Value.ToString("N");
            }
            if (observation != null)
            foreach (var pair in rows.Select((line, index) => new { line, index }))
            {
                var line = pair.line;
                if (line?.action != CartAction.NewSet) continue;
                var car = source.cars?.FirstOrDefault(value => value?.instanceId == carId);
                var definition = source.catalog?.Find(line.definitionId);
                for (int quantity = 0; quantity < line.quantity; quantity++)
                {
                    string rootKey = IdentityKey(pair.index, line.action, quantity, "part-root", null, -1, null);
                    if (!legacyIds.TryGetValue(rootKey, out string rootId)) { mapped = false; continue; }
                    if (definition == null || definition.category == PartCategory.Tires) continue;
                    var elements = InventoryUnits.Template(source, car, definition)?.condition?.elements;
                    for (int ordinal = 0; ordinal < (elements?.Length ?? 0); ordinal++)
                    {
                        string key = IdentityMemberKey(pair.index, line, quantity, definition.category,
                            elements[ordinal]?.role ?? "<null>", ordinal);
                        legacyIds[key] = rootId + "/element/" + ordinal.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }
            var tokenToLegacyId = new System.Collections.Generic.Dictionary<int, string>();
            var legacyIdToToken = new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var identity in observation == null ? Array.Empty<CartApplyIdentity>() :
                applyResult.Identities ?? Array.Empty<CartApplyIdentity>())
            {
                string key = C1IdentitySemanticKey(source, carId, rows, identity);
                if (key == null || !legacyIds.TryGetValue(key, out string id) ||
                    tokenToLegacyId.ContainsKey(identity.TokenOrdinal) || legacyIdToToken.ContainsKey(id))
                { mapped = false; continue; }
                tokenToLegacyId.Add(identity.TokenOrdinal, id);
                legacyIdToToken.Add(id, identity.TokenOrdinal);
            }
            var previousOrdinals = C1CurrentOrdinals;
            var ordinals = new System.Collections.Generic.Dictionary<object, int>(new C1ReferenceComparer());
            C1CurrentOrdinals = ordinals;
            try
            {
                int nextOrdinal = 0;
                bool equal = mapped;
                for (int i = 0; i < expected.Count; i++)
                {
                    var part = expected[i]; var component = actual[i];
                    if (part == null || component == null) { equal = false; continue; }
                    if (observation == null && component.Identity.IsVirtual) { equal = false; continue; }
                    string resolved = C1ResolvedId(component.Identity, tokenToLegacyId);
                    int sourceOrdinal = source.parts?.FindIndex(value => value?.instanceId == resolved) ?? -1;
                    int insertionOrdinal = sourceOrdinal < 0
                        ? C1InsertionOrdinal(applyResult.Parts, component.Identity, tokenToLegacyId) : -1;
                    equal &= component.Slot == part.slot && component.DefinitionId == part.definitionId &&
                        Enum.TryParse(part.slot, out PartCategory category) && component.Category == category;
                    bool ordinalsMatch = component.Part != null && component.Part.SourceOrdinal == sourceOrdinal &&
                        component.Part.InsertionOrdinal == insertionOrdinal;
                    if (!ordinalsMatch) diffs.Add("component[" + i + "] identity=" + component.Identity +
                        " resolved=" + resolved + " sourceOrdinal=" + sourceOrdinal + "/" +
                        (component.Part == null ? "<null>" : component.Part.SourceOrdinal.ToString()) +
                        " insertionOrdinal=" + insertionOrdinal + "/" +
                        (component.Part == null ? "<null>" : component.Part.InsertionOrdinal.ToString()));
                    bool identityMatches = C1DtoValueEquals(component.Identity, part.instanceId, legacyIdToToken, ordinals, out string identityDiff);
                    if (!identityMatches) diffs.Add("component[" + i + "] identity DTO: " + identityDiff);
                    equal &= identityMatches;
                    C1RegisterSnapshotOrdinals(part.condition, ordinals, ref nextOrdinal);
                    bool partMatches = C1DtoMatchesSource(component.Part, part, legacyIdToToken, ordinals, out string partDiff);
                    if (!partMatches) diffs.Add("component[" + i + "] raw PartSnapshot: " + partDiff);
                    equal &= partMatches;
                }
                details = mapped && equal ? "ok" : string.Join("; ", diffs);
                return equal;
            }
            finally { C1CurrentOrdinals = previousOrdinals; }
        }

        // Independent field mapping from raw CarInspection. This intentionally does not use
        // CartInspectionSnapshot.Capture/constructor as its expected-value oracle.
        static bool L1DInspectionProjectionMatches(CartInspectionSnapshot actual, CarInspection expected)
        {
            if (actual == null || expected == null) return false;
            bool scalars = actual.PeakHp.Equals(expected.peakHp) && actual.HpRpm.Equals(expected.hpRpm) &&
                actual.PeakTorque.Equals(expected.peakTorque) && actual.TorqueRpm.Equals(expected.torqueRpm) &&
                actual.BoostBar.Equals(expected.boostBar) && actual.WheelRadiusIn.Equals(expected.wheelRadiusIn) &&
                actual.WheelDiameterIn.Equals(expected.wheelDiameterIn) && actual.WheelMassKg.Equals(expected.wheelMassKg) &&
                actual.VehicleMassKg.Equals(expected.vehicleMassKg) && actual.EffectiveMassKg.Equals(expected.effectiveMassKg) &&
                actual.WheelInertia.Equals(expected.wheelInertia) && actual.FlywheelMassKg.Equals(expected.flywheelMassKg) &&
                actual.FlywheelInertia.Equals(expected.flywheelInertia) && actual.ClutchCapacityNm.Equals(expected.clutchCapacityNm) &&
                actual.ShiftSeconds.Equals(expected.shiftSeconds) && actual.BrakeG.Equals(expected.brakeG) &&
                actual.Condition.Equals(expected.condition) && actual.TurboSpoolSeconds.Equals(expected.turboSpoolSeconds) &&
                actual.CoolingTransferPercent.Equals(expected.coolingTransferPercent) &&
                actual.RadiatorWattsPerC.Equals(expected.radiatorWattsPerC) &&
                actual.TireRollingLifeKm.Equals(expected.tireRollingLifeKm) && actual.TireSlidingLifeMj.Equals(expected.tireSlidingLifeMj) &&
                actual.TireGripFactor.Equals(expected.tireGripFactor) && actual.LowestTireHealth.Equals(expected.lowestTireHealth) &&
                actual.SafeOperatingRpm.Equals(expected.safeOperatingRpm) &&
                actual.EngineTorqueHeadroomNm.Equals(expected.engineTorqueHeadroomNm) &&
                actual.Elapsed.Equals(expected.elapsed) && actual.TrapMps.Equals(expected.trapMps) &&
                actual.MaxSlip.Equals(expected.maxSlip) && actual.MaxClutchSlip.Equals(expected.maxClutchSlip) &&
                actual.SlippingSeconds.Equals(expected.slippingSeconds) && actual.Completed == expected.completed &&
                actual.ProbeFailed == expected.probeFailed && actual.ProbeComplete == expected.probeComplete &&
                actual.Transmission == expected.transmission && actual.RpmLimitPart == expected.rpmLimitPart &&
                actual.TorqueLimitPart == expected.torqueLimitPart && actual.Induction == expected.induction &&
                actual.Fueling == expected.fueling && actual.TransmissionName == expected.transmissionName;
            bool arrays = L1DSequenceCanonical(actual.Curve, expected.curve) &&
                L1DSequenceCanonical(actual.WheelRadiiIn, expected.wheelRadiiIn) &&
                L1DSequenceCanonical(actual.WheelMassesKg, expected.wheelMassesKg) &&
                L1DSequenceCanonical(actual.WheelInertias, expected.wheelInertias) &&
                L1DSequenceCanonical(actual.WheelGripFactors, expected.wheelGripFactors) &&
                L1DSequenceCanonical(actual.WheelRollingLifeKm, expected.wheelRollingLifeKm) &&
                L1DSequenceCanonical(actual.WheelSlidingLifeMj, expected.wheelSlidingLifeMj) &&
                L1DSequenceCanonical(actual.GearRedlineMps, expected.gearRedlineMps) &&
                L1DSequenceCanonical(actual.RpmAfterUpshift, expected.rpmAfterUpshift);
            var actualWarnings = actual.Warnings;
            bool warnings = expected.warnings == null ? actualWarnings == null :
                actualWarnings != null && actualWarnings.Length == expected.warnings.Count;
            if (warnings && expected.warnings != null)
                for (int i = 0; i < expected.warnings.Count; i++)
                {
                    var a = actualWarnings[i]; var e = expected.warnings[i];
                    warnings &= a == null ? e == null : e != null && a.Title == e.title &&
                        a.Explanation == e.explanation && a.Suggestion == e.suggestion && a.Critical == e.critical;
                }
            bool mass = expected.mass == null ? actual.Mass == null : actual.Mass != null &&
                actual.Mass.ChassisKg.Equals(expected.mass.chassisKg) &&
                actual.Mass.InstalledComponentKg.Equals(expected.mass.installedComponentKg) &&
                actual.Mass.ClutchFluidDeltaKg.Equals(expected.mass.clutchFluidDeltaKg) &&
                actual.Mass.DryInstalledKg.Equals(expected.mass.dryInstalledKg) &&
                actual.Mass.DriverKg.Equals(expected.mass.driverKg) && actual.Mass.PayloadKg.Equals(expected.mass.payloadKg) &&
                actual.Mass.FuelKg.Equals(expected.mass.fuelKg) && actual.Mass.FrontNormalLoadN.Equals(expected.mass.frontNormalLoadN) &&
                actual.Mass.RearNormalLoadN.Equals(expected.mass.rearNormalLoadN) &&
                actual.Mass.EngineInertiaKgM2.Equals(expected.mass.engineInertiaKgM2) &&
                actual.Mass.WheelInertiaKgM2.Equals(expected.mass.wheelInertiaKgM2) &&
                actual.Mass.CenterOfGravityFromFrontAxleM.Equals(expected.mass.centerOfGravityFromFrontM) &&
                actual.Mass.CenterOfGravityHeightM.Equals(expected.mass.centerOfGravityHeightM) &&
                actual.Mass.FrontWeightFraction.Equals(expected.mass.frontWeightFraction);
            return scalars && arrays && warnings && mass;
        }

        static bool L1DSequenceCanonical<T>(System.Collections.Generic.IEnumerable<T> actual,
            System.Collections.Generic.IEnumerable<T> expected)
        {
            if (actual == null || expected == null) return actual == null && expected == null;
            var left = actual.Cast<object>().Select(value => TypedCanonical(value, new System.Collections.Generic.Dictionary<string, string>())).ToArray();
            var right = expected.Cast<object>().Select(value => TypedCanonical(value, new System.Collections.Generic.Dictionary<string, string>())).ToArray();
            return left.SequenceEqual(right);
        }

        static CartQueryResult L1DQueryInvoke(PlayerProfile owner, string carId, CartQueryInput input,
            ReservedBuildContext reservations, CartQueryPurpose purpose, CartQueryOutputRequest output,
            ValuationPolicy policy, CartQueryClockInput clock, bool validateBlocks, bool includeOwnerReservation,
            Trace trace, string label, bool includeReadProvenance = true, bool useSparseTotalLedger = false)
        {
            var randomBefore = UnityEngine.Random.state;
            var call = CartQueryReferenceInvoke(() => OrderedCartQueryProjection.Evaluate(owner, carId, input,
                reservations, purpose, output, policy, clock, validateBlocks, includeOwnerReservation, includeReadProvenance,
                useSparseTotalLedger: useSparseTotalLedger));
            trace.Assert(call.Error == null, label + " / query returns typed result rather than throwing / " +
                (call.Error == null ? "none" : C0Error(call.Error)));
            trace.Assert(call.JsonCalls == 0 && call.Identities != null && call.Identities.Closed &&
                call.Identities.Count == 0 && !call.Identities.Overflowed,
                label + " / no runtime JSON or physical identity entropy / json=" + call.JsonCalls +
                ";identity=" + C0IdentitySummary(call.Identities));
            trace.Assert(randomBefore.Equals(UnityEngine.Random.state), label + " / Unity RNG state remains unchanged");
            if (call.Error != null)
            {
                trace.Add("QUERY_EXCEPTION|" + label + "|" + C0Error(call.Error));
                return null;
            }
            return call.Value as CartQueryResult;
        }

        static void L1DQueryBusinessContextMatrix(Trace trace)
        {
            var source = L1DQueryBusinessAssignedSaleProfile(trace, "typed-query-business-source",
                false, out string carId, out string saleAssetId);
            if (source == null) return;

            var hashMatched = L1DQueryBusinessSaleFixture(trace, source, carId, saleAssetId, "typed-business-hash-matched");
            if (hashMatched == null) return;
            var hashMatchedLive = L1DQueryBusinessImportPair(trace, hashMatched,
                "typed-business-hash-matched", ReservedBuildImportKind.HashMatchedAtImport,
                ReservedBuildFallbackKind.Values, true);
            if (hashMatchedLive != null)
            {
                L1DQueryBusinessParityCase(trace, "typed-business-hash-matched-total", hashMatched,
                    hashMatchedLive, CartQueryPurpose.TotalOnly);
                L1DQueryBusinessParityCase(trace, "typed-business-hash-matched-combined", hashMatched,
                    hashMatchedLive, CartQueryPurpose.Combined);
            }

            var noSale = L1DQueryBusinessPurchaseFixture(trace, source, carId, "typed-business-no-sale-lazy");
            if (noSale != null)
            {
                var empty = L1DQueryEmptyReservations();
                L1DQueryBusinessParityCase(trace, "typed-business-no-sale-total", noSale, empty,
                    CartQueryPurpose.TotalOnly);
                L1DQueryBusinessParityCase(trace, "typed-business-no-sale-combined", noSale, empty,
                    CartQueryPurpose.Combined);
            }

            var missingContext = L1DQueryBusinessSaleFixture(trace, source, carId, saleAssetId, "typed-business-missing-job-context");
            if (missingContext != null)
            {
                var empty = L1DQueryEmptyReservations();
                L1DQueryBusinessMissingContextCase(trace, "typed-business-missing-job-context-total",
                    missingContext, empty, CartQueryPurpose.TotalOnly);
                L1DQueryBusinessMissingContextCase(trace, "typed-business-missing-job-context-combined",
                    missingContext, empty, CartQueryPurpose.Combined);
            }

            var exactText = L1DQueryBusinessSaleFixture(trace, source, carId, saleAssetId, "typed-business-exact-text-fallback");
            if (exactText != null)
            {
                CartQueryBusinessMutateJobs(exactText, job => job.snapshot = (job.snapshot ?? string.Empty) + "-forced-hash-miss");
                CartQueryBusinessHashMissControl(trace, "typed-business-exact-text-fallback", exactText);
                var context = L1DQueryBusinessImportPair(trace, exactText, "typed-business-exact-text-fallback",
                    ReservedBuildImportKind.HashMismatchAtImport, ReservedBuildFallbackKind.Values, true);
                if (context != null)
                    L1DQueryBusinessParityCase(trace, "typed-business-exact-text-fallback", exactText, context,
                        CartQueryPurpose.TotalOnly);
            }

            var decodedSource = L1DQueryBusinessAssignedSaleProfile(trace, "typed-business-decoded-source",
                true, out string decodedCarId, out string decodedAssetId);
            if (decodedSource == null) return;
            foreach (int ulps in new[] { 4, 5 })
            {
                bool expectedFallbackMatch = ulps == 4;
                string label = "typed-business-decoded-" + ulps.ToString(CultureInfo.InvariantCulture) + "-ulp";
                var referenceControl = CartQueryBusinessFixture(trace, decodedSource, decodedCarId, label + ".frozen-control");
                if (referenceControl != null)
                    CartQueryBusinessToleranceCase(trace, referenceControl, ulps, expectedFallbackMatch,
                        label + ".frozen-control");

                var fixture = L1DQueryBusinessSaleFixture(trace, decodedSource, decodedCarId, decodedAssetId, label);
                if (fixture == null) continue;
                CartQueryBusinessMutateJobs(fixture, job =>
                {
                    job.snapshot = (job.snapshot ?? string.Empty) + "-forced-hash-miss";
                    job.snapshotJson = "\n" + job.snapshotJson;
                });
                foreach (var profile in new[] { fixture.Live, fixture.Frozen })
                {
                    var car = CartQueryBusinessCar(profile, decodedCarId);
                    car.fluids.oilTemperatureC = CQRNextPositiveDouble(car.fluids.oilTemperatureC, ulps);
                }
                bool frozenExpected = SnapshotEquality.Serialized(CartQueryBusinessJobs(fixture.Frozen)[0].snapshotJson,
                    CartQueryBusinessContents(fixture.Frozen, CartQueryBusinessCar(fixture.Frozen, decodedCarId))) == expectedFallbackMatch;
                trace.Assert(frozenExpected,
                    label + " frozen R2 values independently establish the expected decoded fallback result before import");
                var context = L1DQueryBusinessImportPair(trace, fixture, label,
                    ReservedBuildImportKind.HashMismatchAtImport, ReservedBuildFallbackKind.Values, expectedFallbackMatch);
                if (context != null)
                    L1DQueryBusinessParityCase(trace, label, fixture, context, CartQueryPurpose.TotalOnly,
                        expectLegacySuccess: expectedFallbackMatch);
            }

            var malformed = L1DQueryBusinessSaleFixture(trace, source, carId, saleAssetId, "typed-business-imported-fallback-error");
            if (malformed != null)
            {
                CartQueryBusinessMutateJobs(malformed, job =>
                { job.snapshot = (job.snapshot ?? string.Empty) + "-forced-hash-miss"; job.snapshotJson = "{"; });
                var frozenDecode = CartQueryReferenceInvoke(() => JsonUtility.FromJson<ReservedBuildSnapshot>("{"));
                CartQueryBusinessMatchErrorCase(trace, "typed-business-imported-fallback-error.frozen-control",
                    malformed, frozenDecode.Error);
                var context = L1DQueryBusinessImportPair(trace, malformed, "typed-business-imported-fallback-error",
                    ReservedBuildImportKind.HashMismatchAtImport, ReservedBuildFallbackKind.Error, null);
                if (context != null)
                    L1DQueryBusinessErrorParityCase(trace, "typed-business-imported-fallback-error", malformed,
                        context, CartQueryPurpose.TotalOnly);
            }

            var stalePayload = L1DQueryBusinessSaleFixture(trace, decodedSource, decodedCarId, decodedAssetId, "typed-business-stale-payload");
            if (stalePayload != null)
            {
                CartQueryBusinessMutateJobs(stalePayload, job => job.snapshot = (job.snapshot ?? string.Empty) + "-forced-hash-miss");
                var context = L1DQueryBusinessImportPair(trace, stalePayload, "typed-business-stale-payload",
                    ReservedBuildImportKind.HashMismatchAtImport, ReservedBuildFallbackKind.Values, true);
                if (context != null)
                {
                    CartQueryBusinessMutateJobs(stalePayload, job => job.snapshotJson = "\n" + job.snapshotJson);
                    CartQueryBusinessMatchCase(trace, "typed-business-stale-payload.frozen-control", stalePayload, true);
                    L1DQueryBusinessExpectedValidationFailure(trace, "typed-business-stale-payload", stalePayload,
                        context, CartQueryPurpose.TotalOnly, expectLegacySuccess: true);
                }
            }

            var metadataFirst = L1DQueryBusinessSaleFixture(trace, source, carId, saleAssetId, "typed-business-metadata-before-match");
            if (metadataFirst != null)
            {
                var context = L1DQueryBusinessImportPair(trace, metadataFirst, "typed-business-metadata-before-match",
                    ReservedBuildImportKind.HashMatchedAtImport, ReservedBuildFallbackKind.Values, true);
                if (context != null)
                {
                    CartQueryBusinessMutateJobs(metadataFirst, job =>
                    { job.engineId = null; job.snapshot = (job.snapshot ?? string.Empty) + "-changed-key"; job.snapshotJson = "{"; });
                    CartQueryBusinessValidateCase(trace, "typed-business-metadata-before-match.frozen-control",
                        metadataFirst, "Invalid/dangling garage reservation.");
                    L1DQueryBusinessErrorParityCase(trace, "typed-business-metadata-before-match", metadataFirst,
                        context, CartQueryPurpose.TotalOnly);
                }
            }
            trace.Add("QUERY_BUSINESS_CONTEXT_MATRIX|cases=hash-hit,exact-text,decoded-4ulp,decoded-5ulp,error,stale-payload,metadata-before-match,missing-job-key,no-sale-lazy|modes=TotalOnly,Combined|contexts=prebuilt-before-evaluation");
        }

        static PlayerProfile L1DQueryBusinessAssignedSaleProfile(Trace trace, string label, bool decodedFallback,
            out string carId, out string saleAssetId)
        {
            carId = null;
            saleAssetId = null;
            try
            {
                CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out carId,
                    decodedFallback ? 20261112u : 20261111u);
                var car = CartQueryBusinessCar(profile, carId);
                if (car == null) throw new InvalidOperationException("The actual normalized starter car is missing.");
                if (decodedFallback)
                {
                    var authoredAwd = profile.catalog.Spec(car.vehicleId)?.awd;
                    if (authoredAwd == null || car.tune.awdConfigured)
                        throw new InvalidOperationException("The bounded decoded-fallback fixture requires the actual inactive authored AWD slot.");
                    CartQueryBusinessPrepareDecodedContents(trace, profile, car, authoredAwd, label);
                }
                var definition = FindOffer(profile, car, PartCategory.HeadIntake, false);
                if (definition == null) throw new InvalidOperationException("The actual authored loose-part offer is unavailable.");
                string acquiredSaleAssetId = PartOperations.Buy(profile, profile.catalog, carId, definition.id, false);
                saleAssetId = acquiredSaleAssetId;
                if (string.IsNullOrWhiteSpace(acquiredSaleAssetId) || !profile.parts.Any(part => part != null && part.instanceId == acquiredSaleAssetId))
                    throw new InvalidOperationException("The actual loose authored part was not added to owned parts.");
                string validation = MechanicsOwnership.Validate(profile, profile.catalog);
                if (validation != null) throw new InvalidOperationException("The owned-part fixture is not a valid profile: " + validation);
                var queryTarget = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(profile);
                bool distinctQueryTarget = queryTarget != null && queryTarget.instanceId != carId &&
                    !string.IsNullOrEmpty(queryTarget.engineAssemblyId);
                trace.Assert(distinctQueryTarget, label + " fixture acquires a distinct actual owned query car with an attached engine");
                if (!distinctQueryTarget) throw new InvalidOperationException("The business fixture could not acquire a distinct actual query vehicle.");
                var policy = GarageBusiness.DefaultPolicy();
                if (policy.offers == null || !policy.offers.Any(offer => offer != null && offer.id == "photo-session"))
                    throw new InvalidOperationException("The authored photo-session offer is unavailable.");
                GarageBusiness.Assign(profile, policy, carId, "photo-session", CartPreviewCharacterizationFixtures.FixedNowTicks);
                var job = CartQueryBusinessJobs(profile).Single();
                car = CartQueryBusinessCar(profile, carId);
                bool shape = car != null && car.garageJobId == job.id && job.carId == carId &&
                    job.engineId == car.engineAssemblyId && job.partIds != null &&
                    profile.parts.Any(part => part != null && part.instanceId == acquiredSaleAssetId);
                trace.Assert(shape, label + " fixture buys an actual loose part before assigning a real matching GarageBusiness job");
                if (!shape) throw new InvalidOperationException("The assigned job / owned loose-part fixture metadata does not match.");
                if (decodedFallback)
                {
                    var contents = CartQueryBusinessContents(profile, car);
                    bool decodedBaseline = SnapshotEquality.Serialized("\n" + job.snapshotJson, contents);
                    trace.Assert(decodedBaseline, label + " fixture retains the independently verified decoded-fallback contents baseline");
                    if (!decodedBaseline) throw new InvalidOperationException("The independently decoded reservation baseline changed after assignment.");
                }
                return profile;
            }
            catch (Exception error)
            {
                trace.Add("OPEN|" + label + "|actual buy-before-assignment reservation fixture unavailable / " + C0Error(error));
                trace.Assert(false, label + " actual owned loose-part / assigned-job fixture is available");
                return null;
            }
        }

        static string L1DQueryBusinessTargetCarId(PlayerProfile profile, string reservedCarId)
        {
            return profile?.cars?.FirstOrDefault(car => car != null && car.instanceId != reservedCarId &&
                !string.IsNullOrEmpty(car.engineAssemblyId))?.instanceId;
        }

        static C0Fixture L1DQueryBusinessSaleFixture(Trace trace, PlayerProfile source, string carId,
            string assetId, string label)
        {
            trace.Assert(!string.IsNullOrWhiteSpace(assetId) && source.parts.Any(part => part != null && part.instanceId == assetId),
                label + " sale row references the actual owned loose authored part acquired before job assignment");
            if (string.IsNullOrWhiteSpace(assetId)) return null;
            var rows = new[] { new PartCartLine { action = CartAction.SellPart, assetId = assetId, quantity = 1 } };
            return CartQueryReferenceBuildCase(trace, label, source, carId, rows)?.Fixture;
        }

        static C0Fixture L1DQueryBusinessPurchaseFixture(Trace trace, PlayerProfile source, string carId, string label)
        {
            var car = CartQueryBusinessCar(source, carId);
            var definition = car == null ? null : FindOffer(source, car, PartCategory.HeadIntake, false);
            if (definition == null)
            {
                trace.Assert(false, label + " uses an actual authored purchase offer");
                return null;
            }
            var rows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, quantity = 1 } };
            return CartQueryReferenceBuildCase(trace, label, source, carId, rows)?.Fixture;
        }

        static ReservedBuildContext L1DQueryBusinessImportPair(Trace trace, C0Fixture fixture, string label,
            ReservedBuildImportKind expectedKind, ReservedBuildFallbackKind expectedFallback, bool? expectedFallbackMatch)
        {
            // These imports are explicit Editor fixture preparation, before any measured query call.
            var live = LegacyReservedBuildImport.FromLegacyOwner(fixture.Live);
            var frozen = LegacyReservedBuildImport.FromLegacyOwner(fixture.Frozen);
            var liveJob = CartQueryBusinessJobs(fixture.Live).Single();
            var frozenJob = CartQueryBusinessJobs(fixture.Frozen).Single();
            bool liveBound = live.TryGet(liveJob.id, liveJob.carId, liveJob.snapshot, out var liveResult);
            bool frozenBound = frozen.TryGet(frozenJob.id, frozenJob.carId, frozenJob.snapshot, out var frozenResult);
            bool result = liveBound && frozenBound && liveResult.Kind == expectedKind && frozenResult.Kind == expectedKind &&
                liveResult.FallbackKind == expectedFallback && frozenResult.FallbackKind == expectedFallback &&
                liveResult.FallbackMatchedAtImport == frozenResult.FallbackMatchedAtImport &&
                (!expectedFallbackMatch.HasValue || liveResult.FallbackMatchedAtImport == expectedFallbackMatch.Value) &&
                liveResult.JobId == liveJob.id && frozenResult.JobId == frozenJob.id &&
                liveResult.CarId == liveJob.carId && frozenResult.CarId == frozenJob.carId &&
                liveResult.SnapshotHash == liveJob.snapshot && frozenResult.SnapshotHash == frozenJob.snapshot;
            trace.Assert(result, label + " R1 live/frozen reservation contexts are independently imported and bound to the expected job/car/hash branch / live=" +
                (liveBound ? liveResult.Kind + "/" + liveResult.FallbackKind + "/" + liveResult.FallbackMatchedAtImport : "missing") +
                ";frozen=" + (frozenBound ? frozenResult.Kind + "/" + frozenResult.FallbackKind + "/" + frozenResult.FallbackMatchedAtImport : "missing"));
            return result ? live : null;
        }

        static void L1DQueryBusinessParityCase(Trace trace, string label, C0Fixture fixture,
            ReservedBuildContext reservations, CartQueryPurpose purpose, bool expectLegacySuccess = true)
        {
            var result = L1DQueryBusinessEvaluate(trace, label, fixture, reservations, purpose);
            if (result == null || result.RequestError != null) return;
            bool slots = L1DQueryPurposeSlots(result, purpose);
            trace.Assert(slots, label + " valid business-context request preserves purpose-only result slots");
            L1DQueryBusinessCompareTotal(trace, label, result.TotalResult, fixture, expectLegacySuccess);
            if (purpose == CartQueryPurpose.Combined)
            {
                L1DCompareFee(trace, label + "/fee-sibling", result.FeeResult, fixture.Frozen,
                    L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId), fixture.FrozenRows);
                L1DComparePhysical(trace, label + "/physical-sibling", result.PhysicalResult, fixture.Frozen,
                    L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId), fixture.FrozenRows, ValuationPolicy.Defaults(), CartQueryOutputRequest.None);
            }
        }

        static void L1DQueryBusinessMissingContextCase(Trace trace, string label, C0Fixture fixture,
            ReservedBuildContext reservations, CartQueryPurpose purpose)
        {
            var result = L1DQueryBusinessEvaluate(trace, label, fixture, reservations, purpose);
            if (result == null || result.RequestError != null) return;
            L1DQueryBusinessExpectedValidationFailure(trace, label, result, fixture, expectLegacySuccess: true);
            if (purpose == CartQueryPurpose.Combined)
            {
                L1DCompareFee(trace, label + "/fee-sibling", result.FeeResult, fixture.Frozen,
                    L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId), fixture.FrozenRows);
                L1DComparePhysical(trace, label + "/physical-sibling", result.PhysicalResult, fixture.Frozen,
                    L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId), fixture.FrozenRows, ValuationPolicy.Defaults(), CartQueryOutputRequest.None);
            }
        }

        static CartQueryResult L1DQueryBusinessEvaluate(Trace trace, string label, C0Fixture fixture,
            ReservedBuildContext reservations, CartQueryPurpose purpose)
        {
            var policy = ValuationPolicy.Defaults();
            var input = CartQueryInput.Capture(fixture.LiveRows);
            var output = CartQueryOutputRequest.None;
            var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            string inputBefore = TypedCanonical(input, new System.Collections.Generic.Dictionary<string, string>());
            string contextBefore = TypedCanonical(reservations, new System.Collections.Generic.Dictionary<string, string>());
            string liveBefore = SourceSnapshot(fixture.Live), liveCatalogBefore = CatalogSnapshot(fixture.Live);
            string liveMarketBefore = C0MarketIndexSnapshot(fixture.Live), liveCatalogIndexBefore = C0CatalogIndexSnapshot(fixture.Live.catalog);
            var liveSourceGraph = L1DCollectSourceObjectGraphReferences(fixture.Live);
            foreach (object businessReference in CartQueryBusinessReferences(fixture.Live))
                if (businessReference != null) liveSourceGraph.Add(businessReference);
            object[] liveReferencesBefore = liveSourceGraph.ToArray();
            string rowsBefore = RowsSnapshot(fixture.LiveRows);
            string liveTargetId = L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId);
            string frozenTargetId = L1DQueryBusinessTargetCarId(fixture.Frozen, fixture.CarId);
            var liveJob = CartQueryBusinessJobs(fixture.Live).SingleOrDefault();
            var frozenJob = CartQueryBusinessJobs(fixture.Frozen).SingleOrDefault();
            var liveTarget = fixture.Live.cars.FirstOrDefault(car => car != null && car.instanceId == liveTargetId);
            var frozenTarget = fixture.Frozen.cars.FirstOrDefault(car => car != null && car.instanceId == frozenTargetId);
            bool targetReady = !string.IsNullOrEmpty(liveTargetId) && liveTargetId == frozenTargetId &&
                liveTargetId != fixture.CarId && liveJob != null && frozenJob != null &&
                liveJob.carId == fixture.CarId && frozenJob.carId == fixture.CarId &&
                liveTarget != null && frozenTarget != null &&
                !string.IsNullOrEmpty(liveTarget.engineAssemblyId) && !string.IsNullOrEmpty(frozenTarget.engineAssemblyId);
            trace.Assert(targetReady, label + " candidate/frozen query targets are the same distinct actual owned car with attached engines; reserved job remains on " + fixture.CarId);
            if (!targetReady) return null;
            var result = L1DQueryInvoke(fixture.Live, liveTargetId, input, reservations, purpose, output, policy,
                clock, purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.Combined, false, trace, label);
            if (result == null) return null;
            var forbidden = new System.Collections.Generic.HashSet<object>(new ObjectReferenceComparer())
                { fixture.Live, fixture.Live.catalog, input, reservations, output, policy, clock.CaptureDefaultNowAtLegacyPoint, fixture.LiveRows };
            forbidden.UnionWith(liveSourceGraph);
            bool sourceValues = liveBefore == SourceSnapshot(fixture.Live);
            bool catalogValues = liveCatalogBefore == CatalogSnapshot(fixture.Live);
            bool marketIndex = liveMarketBefore == C0MarketIndexSnapshot(fixture.Live);
            bool catalogIndex = liveCatalogIndexBefore == C0CatalogIndexSnapshot(fixture.Live.catalog);
            bool sourceRefs = L1DQueryBusinessSameSourceGraph(liveReferencesBefore, fixture.Live);
            bool rowsStable = rowsBefore == RowsSnapshot(fixture.LiveRows);
            bool inputStable = inputBefore == TypedCanonical(input, new System.Collections.Generic.Dictionary<string, string>());
            bool contextStable = contextBefore == TypedCanonical(reservations, new System.Collections.Generic.Dictionary<string, string>());
            bool ownedResult = L1DQueryResultOwnsNoBorrowedReferences(result, forbidden);
            bool defensiveArrays = L1DQueryArraysAreDefensive(result);
            bool pure = sourceValues && catalogValues && marketIndex && catalogIndex && sourceRefs && rowsStable &&
                inputStable && contextStable && ownedResult && defensiveArrays;
            if (!pure)
                trace.Add("BUSINESS_PURITY_DIFF|" + label + "|sourceValues=" + sourceValues +
                    "|catalogValues=" + catalogValues + "|marketIndex=" + marketIndex +
                    "|catalogIndex=" + catalogIndex + "|sourceRefs=" + sourceRefs +
                    "|referenceDiff=" + L1DQueryBusinessReferenceDiff(liveReferencesBefore, fixture.Live) +
                    "|rows=" + rowsStable + "|input=" + inputStable + "|context=" + contextStable +
                    "|ownedResult=" + ownedResult + "|defensiveArrays=" + defensiveArrays +
                    "|sourceTextDiff=" + (sourceValues ? "none" : L1DQueryBusinessTextDifference(liveBefore, SourceSnapshot(fixture.Live))));
            trace.Assert(pure, label + " candidate performs no query-time JSON/mutation/identity work and retains no source, row, or context reference");
            return result;
        }

        static string L1DQueryBusinessTextDifference(string before, string after)
        {
            if (before == after) return "none";
            if (before == null || after == null) return "null-transition:" + (before == null) + "/" + (after == null);
            int limit = Math.Min(before.Length, after.Length), index = 0;
            while (index < limit && before[index] == after[index]) index++;
            int start = Math.Max(0, index - 48);
            int beforeLength = Math.Min(96, before.Length - start), afterLength = Math.Min(96, after.Length - start);
            return "offset=" + index + ";before=" + before.Substring(start, beforeLength) +
                ";after=" + after.Substring(start, afterLength) + ";lengths=" + before.Length + "/" + after.Length;
        }

        static string L1DQueryBusinessReferenceDiff(object[] before, PlayerProfile owner)
        {
            var current = L1DCollectSourceObjectGraphReferences(owner);
            foreach (object businessReference in CartQueryBusinessReferences(owner))
                if (businessReference != null) current.Add(businessReference);
            var beforeSet = new System.Collections.Generic.HashSet<object>(before ?? Array.Empty<object>(), new ObjectReferenceComparer());
            var missing = beforeSet.Where(value => !current.Contains(value)).Select(value => value.GetType().FullName)
                .GroupBy(type => type, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Take(8).Select(group => group.Key + "x" + group.Count()).ToArray();
            var added = current.Where(value => !beforeSet.Contains(value)).Select(value => value.GetType().FullName)
                .GroupBy(type => type, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Take(8).Select(group => group.Key + "x" + group.Count()).ToArray();
            return "before=" + beforeSet.Count + ";after=" + current.Count +
                ";missingTypes=" + string.Join(",", missing) + ";addedTypes=" + string.Join(",", added);
        }

        static bool L1DQueryBusinessSameSourceGraph(object[] before, PlayerProfile owner)
        {
            var current = L1DCollectSourceObjectGraphReferences(owner);
            foreach (object businessReference in CartQueryBusinessReferences(owner))
                if (businessReference != null) current.Add(businessReference);
            return C0SameReferences(before, current.ToArray());
        }

        static void L1DQueryBusinessCompareTotal(Trace trace, string label, CartQueryTotalResult actual,
            C0Fixture fixture, bool expectLegacySuccess)
        {
            var expected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(fixture.Frozen,
                L1DQueryBusinessTargetCarId(fixture.Frozen, fixture.CarId), fixture.FrozenRows, ValuationPolicy.Defaults(),
                CartPreviewCharacterizationFixtures.FixedNowTicks, true, false, null));
            bool legacyShape = (expected.Error == null) == expectLegacySuccess;
            bool compared;
            if (expected.Error == null)
            {
                compared = actual != null && actual.Success && expected.Value is int total && actual.HasTotal &&
                    actual.Total == total && actual.HasEffectiveNowTicks &&
                    actual.EffectiveNowTicks == CartPreviewCharacterizationFixtures.FixedNowTicks &&
                    actual.ClockReadProvenance == CartQueryClockReadProvenance.SuppliedNonzero &&
                    actual.SaleRows != null && actual.SaleRows.Length == fixture.FrozenRows.Count(row =>
                        row != null && (row.action == CartAction.SellPart || row.action == CartAction.SellUnit)) &&
                    actual.HasSaleValuation == (actual.SaleRows.Length != 0) && actual.PurchaseRows != null &&
                    actual.BlockChecks == null;
            }
            else
            {
                compared = actual != null && !actual.Success && actual.ErrorType == expected.Error.GetType().FullName &&
                    actual.ErrorMessage == expected.Error.Message &&
                    actual.ErrorParameterName == (expected.Error as ArgumentException)?.ParamName &&
                    actual.ErrorStage == CartQueryErrorStage.TotalRow && actual.ErrorIndex == 0 &&
                    !actual.HasTotal && !actual.HasEffectiveNowTicks && actual.SaleRows == null &&
                    actual.PurchaseRows == null && actual.BlockChecks == null && actual.MoveState == null;
            }
            trace.Assert(legacyShape && compared,
                label + " Total matches independent frozen legacy result/error, row stage/index, and failure output suppression / frozen=" +
                expected.Text + ";typed=" + (actual == null ? "null" : actual.Success ? actual.Total.ToString(CultureInfo.InvariantCulture) :
                    actual.ErrorType + ":" + actual.ErrorMessage + "@" + actual.ErrorStage + "/" + actual.ErrorIndex));
        }

        static void L1DQueryBusinessExpectedValidationFailure(Trace trace, string label, C0Fixture fixture,
            ReservedBuildContext reservations, CartQueryPurpose purpose, bool expectLegacySuccess)
        {
            var result = L1DQueryBusinessEvaluate(trace, label + ".candidate", fixture, reservations, purpose);
            if (result == null || result.RequestError != null) return;
            L1DQueryBusinessAssertValidationFailure(trace, label, result, fixture, purpose, expectLegacySuccess);
        }

        static void L1DQueryBusinessExpectedValidationFailure(Trace trace, string label, CartQueryResult result,
            C0Fixture fixture, bool expectLegacySuccess)
        {
            L1DQueryBusinessAssertValidationFailure(trace, label, result, fixture, CartQueryPurpose.TotalOnly,
                expectLegacySuccess);
        }

        static void L1DQueryBusinessAssertValidationFailure(Trace trace, string label, CartQueryResult result,
            C0Fixture fixture, CartQueryPurpose purpose, bool expectLegacySuccess)
        {
            if (result == null || result.RequestError != null) return;
            var expected = CartQueryReferenceInvoke(() => LegacyCartQueryReference.TotalWithClock(fixture.Frozen,
                L1DQueryBusinessTargetCarId(fixture.Frozen, fixture.CarId), fixture.FrozenRows, ValuationPolicy.Defaults(),
                CartPreviewCharacterizationFixtures.FixedNowTicks, true, false, null));
            var total = result.TotalResult;
            bool typedFailure = total != null && !total.Success &&
                total.ErrorType == typeof(InvalidOperationException).FullName &&
                total.ErrorMessage == "Invalid/dangling garage reservation." && total.ErrorParameterName == null &&
                total.ErrorStage == CartQueryErrorStage.TotalRow && total.ErrorIndex == 0 && !total.HasTotal &&
                !total.HasEffectiveNowTicks && total.SaleRows == null && total.PurchaseRows == null &&
                total.BlockChecks == null && total.MoveState == null;
            bool oracleShape = (expected.Error == null) == expectLegacySuccess;
            trace.Assert(oracleShape && typedFailure,
                label + " typed reserved-context rejection occurs only at sale validation and suppresses Total outputs / frozen=" +
                expected.Text + ";typed=" + (total == null ? "null" : total.Success ? "success" :
                    total.ErrorType + ":" + total.ErrorMessage + "@" + total.ErrorStage + "/" + total.ErrorIndex));
            if (purpose == CartQueryPurpose.Combined)
            {
                L1DCompareFee(trace, label + "/fee-sibling", result.FeeResult, fixture.Frozen,
                    L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId), fixture.FrozenRows);
                L1DComparePhysical(trace, label + "/physical-sibling", result.PhysicalResult, fixture.Frozen,
                    L1DQueryBusinessTargetCarId(fixture.Live, fixture.CarId), fixture.FrozenRows, ValuationPolicy.Defaults(), CartQueryOutputRequest.None);
            }
        }

        static void L1DQueryBusinessErrorParityCase(Trace trace, string label, C0Fixture fixture,
            ReservedBuildContext reservations, CartQueryPurpose purpose)
        {
            var result = L1DQueryBusinessEvaluate(trace, label, fixture, reservations, purpose);
            if (result == null || result.RequestError != null) return;
            L1DQueryBusinessCompareTotal(trace, label, result.TotalResult, fixture, expectLegacySuccess: false);
        }

        static void L1DQueryInputCapture(Trace trace)
        {
            L1DQueryInputFailureBoundaries(trace);
            var nullSource = CartQueryInput.Capture(null);
            trace.Assert(nullSource.SourceWasNull && nullSource.Count == 0 && !nullSource.HasCaptureError,
                "Capture(null) preserves the distinct source-null intent without treating it as a capture exception");

            var positions = new System.Collections.Generic.List<string> { "front-left", null, "rear-right" };
            var row = new PartCartLine { action = CartAction.NewUnits, definitionId = "authored-fixture-sentinel",
                quantity = 2, install = true, positions = positions };
            var countingRows = new L1DCountingCartRows(new[] { row, null, new PartCartLine { action = CartAction.Move, positions = null } });
            var captured = CartQueryInput.Capture(countingRows);
            object[] callerReferences = { countingRows, row, positions };
            positions[0] = "mutated-after-capture";
            row.definitionId = "mutated-after-capture";
            row.positions.Clear();
            var snapshot = captured.Rows;
            var clonedPositions = snapshot[0].Positions;
            clonedPositions[2] = "mutated-through-array-copy";
            trace.Assert(!captured.SourceWasNull && !captured.HasCaptureError && captured.Count == 3 &&
                snapshot[0].DefinitionId == "authored-fixture-sentinel" && snapshot[0].Positions[0] == "front-left" &&
                snapshot[0].Positions[1] == null && snapshot[0].Positions[2] == "rear-right" && snapshot[1].IsNull &&
                snapshot[2].PositionsWereNull && snapshot[2].Positions == null,
                "Capture owns row scalars, ordered null-containing positions, null rows, and null-versus-empty positions");
            trace.Assert(countingRows.Enumerators == 1 && countingRows.MoveNextCalls == 4 &&
                countingRows.CurrentReads == 3 && countingRows.Disposals == 1,
                "Capture obtains one enumerator, reads each Current once, advances through completion, and disposes once");
            trace.Assert(L1DQueryInputDoesNotBorrow(captured, callerReferences),
                "Captured request object/rows retain no source enumerable, source row, or source position-list references");

            var ownedLines = captured.ToOwnedLines();
            ownedLines[0].positions[0] = "mutated-owned-copy";
            trace.Assert(captured.RowAt(0).Positions[0] == "front-left" && captured.Rows[0].Positions[2] == "rear-right",
                "Capture row/position accessors return detached arrays and owned-line copies");

            var emptyPositions = CartQueryInput.Capture(new[] { new PartCartLine { positions = new System.Collections.Generic.List<string>() } });
            trace.Assert(!emptyPositions.RowAt(0).PositionsWereNull && emptyPositions.RowAt(0).Positions.Length == 0,
                "Capture preserves empty positions separately from null positions");

            var failed = CartQueryInput.Capture(new L1DThrowingCartRows("capture-movenext-sentinel"));
            trace.Assert(failed.HasCaptureError && failed.CaptureErrorStage == "MoveNext" &&
                failed.CaptureErrorTypeName == typeof(InvalidOperationException).FullName &&
                failed.CaptureErrorMessage == "capture-movenext-sentinel" && failed.CaptureErrorIndex == 0 && failed.Count == 0,
                "Capture records exact first MoveNext failure metadata and next traversal index without rethrowing");

            trace.Add("CAPTURE|source-null=" + nullSource.SourceWasNull + "|ownedRows=" + captured.Count +
                "|failure=" + failed.CaptureErrorStage + "/" + failed.CaptureErrorIndex + "/" + failed.CaptureErrorTypeName);
        }

        static void L1DQueryInputFailureBoundaries(Trace trace)
        {
            foreach (string stage in new[] { "GetEnumerator", "MoveNext", "Current", "Dispose" })
            {
                foreach (bool alsoFailDispose in new[] { false, true })
                {
                    var rows = new L1DFaultingCartRows(stage, alsoFailDispose);
                    var captured = CartQueryInput.Capture(rows);
                    int prefix = stage == "GetEnumerator" ? 0 : stage == "Dispose" ? 2 : 1;
                    trace.Assert(captured.HasCaptureError && captured.CaptureErrorStage == stage &&
                        captured.CaptureErrorIndex == prefix && captured.Count == prefix &&
                        captured.CaptureErrorTypeName == typeof(ArgumentException).FullName &&
                        captured.CaptureErrorMessage == rows.Primary.Message &&
                        captured.CaptureErrorParameterName == "source",
                        "Capture preserves first exact " + stage + " error and prefix / disposeAlso=" + alsoFailDispose);
                    trace.Assert(rows.Enumerators == 1 && rows.Disposals == (stage == "GetEnumerator" ? 0 : 1),
                        "Capture releases its sole obtained iterator exactly once / " + stage + "/" + alsoFailDispose);
                    trace.Assert(L1DQueryInputDoesNotBorrow(captured, new object[] { rows, rows.Primary }),
                        "Capture stores no enumerable or original exception / " + stage + "/" + alsoFailDispose);
                    if (prefix > 0)
                        trace.Assert(captured.RowAt(0).DefinitionId == "prefix-0" && captured.RowAt(0).RowIndex == 0,
                            "Capture keeps successful prefix order / " + stage + "/" + alsoFailDispose);
                }
            }
        }

        sealed class L1DFaultingCartRows : IEnumerable<PartCartLine>, IEnumerator<PartCartLine>
        {
            readonly string stage;
            readonly bool alsoFailDispose;
            internal readonly ArgumentException Primary;
            internal int Enumerators, Disposals;
            int index = -1;
            internal L1DFaultingCartRows(string failureStage, bool disposeToo)
            {
                stage = failureStage; alsoFailDispose = disposeToo;
                Primary = new ArgumentException("capture-" + failureStage + "-sentinel", "source");
            }
            public IEnumerator<PartCartLine> GetEnumerator()
            {
                Enumerators++;
                if (stage == "GetEnumerator") throw Primary;
                return this;
            }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            public PartCartLine Current
            {
                get
                {
                    if (stage == "Current" && index == 1) throw Primary;
                    return new PartCartLine { definitionId = "prefix-" + index };
                }
            }
            object System.Collections.IEnumerator.Current => Current;
            public bool MoveNext()
            {
                if (stage == "MoveNext" && index == 0) throw Primary;
                return ++index < 2;
            }
            public void Reset() => throw new NotSupportedException();
            public void Dispose()
            {
                Disposals++;
                if (stage == "Dispose") throw Primary;
                if (alsoFailDispose) throw new InvalidOperationException("later-dispose-must-not-replace-first");
            }
        }

        sealed class L1DThrowingCartRows : System.Collections.Generic.IEnumerable<PartCartLine>
        {
            readonly string message;
            internal L1DThrowingCartRows(string errorMessage) { message = errorMessage; }
            public System.Collections.Generic.IEnumerator<PartCartLine> GetEnumerator()
            { return new L1DThrowingCartEnumerator(message); }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
        }

        sealed class L1DCountingCartRows : System.Collections.Generic.IEnumerable<PartCartLine>
        {
            readonly PartCartLine[] rows;
            internal int Enumerators, MoveNextCalls, CurrentReads, Disposals;
            internal L1DCountingCartRows(PartCartLine[] values) { rows = values; }
            public System.Collections.Generic.IEnumerator<PartCartLine> GetEnumerator()
            {
                Enumerators++;
                return new L1DCountingCartEnumerator(this, rows);
            }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
        }

        sealed class L1DCountingCartEnumerator : System.Collections.Generic.IEnumerator<PartCartLine>
        {
            readonly L1DCountingCartRows owner;
            readonly PartCartLine[] rows;
            int index = -1;
            internal L1DCountingCartEnumerator(L1DCountingCartRows source, PartCartLine[] values) { owner = source; rows = values; }
            public PartCartLine Current
            {
                get { owner.CurrentReads++; return rows[index]; }
            }
            object System.Collections.IEnumerator.Current => Current;
            public bool MoveNext()
            {
                owner.MoveNextCalls++;
                if (index + 1 >= rows.Length) return false;
                index++;
                return true;
            }
            public void Reset() { index = -1; }
            public void Dispose() { owner.Disposals++; }
        }

        static bool L1DQueryInputDoesNotBorrow(CartQueryInput input, object[] forbidden)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var field in typeof(CartQueryInput).GetFields(flags))
                if (field.FieldType != typeof(bool) && field.FieldType != typeof(int) && field.FieldType != typeof(string) &&
                    field.FieldType != typeof(CartQueryLine[]) && field.GetValue(input) != null) return false;
            foreach (var line in input.Rows)
            {
                if (line == null) return false;
                foreach (var field in typeof(CartQueryLine).GetFields(flags))
                {
                    object value = field.GetValue(line);
                    for (int i = 0; i < forbidden.Length; i++)
                        if (ReferenceEquals(value, forbidden[i])) return false;
                    if (value is string[] strings)
                        for (int j = 0; j < strings.Length; j++)
                            for (int i = 0; i < forbidden.Length; i++)
                                if (ReferenceEquals(strings, forbidden[i]) || ReferenceEquals(strings[j], forbidden[i])) return false;
                }
            }
            return true;
        }

        sealed class L1DThrowingCartEnumerator : System.Collections.Generic.IEnumerator<PartCartLine>
        {
            readonly string message;
            internal L1DThrowingCartEnumerator(string errorMessage) { message = errorMessage; }
            public PartCartLine Current => throw new InvalidOperationException("Current should not be read after MoveNext fails.");
            object System.Collections.IEnumerator.Current => Current;
            public bool MoveNext() { throw new InvalidOperationException(message); }
            public void Reset() { }
            public void Dispose() { }
        }

        static bool L1DPhysicalRawJsonPartControl(PlayerProfile source, string carId, PartCartLine[] rows,
            RuntimeEntropy.IdentityObservation jsonObservation, RuntimeEntropy.IdentityObservation rawObservation,
            System.Collections.Generic.IList<PartInstance> jsonParts,
            System.Collections.Generic.IList<PartInstance> rawParts, out string details)
        {
            details = "ok";
            if (!L1DPhysicalComponentListsSameStructure(jsonParts, rawParts))
            { details = "component count/slot/definition ordering differs"; return false; }
            var emissions = C1RawApplyIdentityExpectedEmissions(source, carId, rows);
            var jsonAliases = L1DPhysicalIdentityAliases(source, carId, rows, jsonObservation, emissions, out bool jsonMapped);
            var rawAliases = L1DPhysicalIdentityAliases(source, carId, rows, rawObservation, emissions, out bool rawMapped);
            bool valid = jsonMapped && rawMapped;
            var differences = new System.Collections.Generic.List<string>();
            for (int i = 0; i < jsonParts.Count; i++)
            {
                var json = jsonParts[i]; var raw = rawParts[i];
                if (json == null || raw == null) { valid = false; differences.Add(i + ":null PartInstance"); continue; }
                bool storageAllowed = json.storageId == raw.storageId ||
                    (json.storageId == null && raw.storageId == string.Empty) ||
                    (json.storageId == string.Empty && raw.storageId == null);
                // This control overrides one scalar only. PartInstance.Copy would also
                // change the runtime array type and transient view of its condition.
                var rawAsJson = new PartInstance {
                    version = raw.version, instanceId = raw.instanceId, definitionId = raw.definitionId,
                    storageId = json.storageId, location = raw.location, ownerId = raw.ownerId,
                    slot = raw.slot, condition = raw.condition
                };
                string legacyFields = TypedCanonical(json, jsonAliases);
                string rawFields = TypedCanonical(rawAsJson, rawAliases);
                bool sameOtherFields = legacyFields == rawFields;
                valid &= storageAllowed && sameOtherFields;
                if (!storageAllowed || !sameOtherFields)
                    differences.Add(i + ":legacyJson=" + L1DQueryDescribeNullableText(json.storageId) +
                        ",rawC1=" + L1DQueryDescribeNullableText(raw.storageId) +
                        ",storagePairAllowed=" + storageAllowed + ",allOtherFieldsEqual=" + sameOtherFields +
                        (sameOtherFields ? "" : ",firstDifference=" + L1DQueryBusinessTextDifference(legacyFields, rawFields)));
                if (differences.Count == 8) break;
            }
            details = differences.Count == 0 ? "ok" : string.Join("|", differences);
            return valid;
        }

        static Dictionary<string, string> L1DPhysicalIdentityAliases(PlayerProfile source, string carId,
            PartCartLine[] rows, RuntimeEntropy.IdentityObservation observation,
            System.Collections.Generic.IList<IdentityExpectedEmission> emissions, out bool mapped)
        {
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            var idsByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            mapped = observation != null && observation.Closed && !observation.Overflowed &&
                observation.Count == emissions.Count;
            for (int i = 0; observation != null && i < Math.Min(observation.Count, emissions.Count); i++)
            {
                var item = observation.EventAt(i);
                mapped &= item.Scope == emissions[i].Scope;
                string id = item.Scope + "-" + item.Value.ToString("N");
                idsByKey[emissions[i].Key] = id;
                aliases[id] = "<identity:" + emissions[i].Key + ">";
            }
            foreach (var indexed in rows.Select((line, index) => new { line, index }))
            {
                var line = indexed.line;
                if (line?.action != CartAction.NewSet) continue;
                var definition = source.catalog?.Find(line.definitionId);
                if (definition == null || definition.category == PartCategory.Tires) continue;
                var car = source.cars?.FirstOrDefault(value => value?.instanceId == carId);
                var elements = InventoryUnits.Template(source, car, definition)?.condition?.elements ?? Array.Empty<EngineElement>();
                for (int quantity = 0; quantity < line.quantity; quantity++)
                {
                    string rootKey = IdentityKey(indexed.index, line.action, quantity, "part-root", null, -1, null);
                    if (!idsByKey.TryGetValue(rootKey, out string rootId)) { mapped = false; continue; }
                    for (int ordinal = 0; ordinal < elements.Length; ordinal++)
                    {
                        string memberKey = IdentityMemberKey(indexed.index, line, quantity, definition.category,
                            elements[ordinal]?.role ?? "<null>", ordinal);
                        aliases[rootId + "/element/" + ordinal.ToString(CultureInfo.InvariantCulture)] =
                            "<identity:" + memberKey + ">";
                    }
                }
            }
            return aliases;
        }

        static bool L1DPhysicalComponentListsSameStructure(System.Collections.Generic.IList<PartInstance> left,
            System.Collections.Generic.IList<PartInstance> right)
        {
            if (left == null || right == null || left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++)
                if (left[i] == null || right[i] == null || left[i].slot != right[i].slot ||
                    left[i].definitionId != right[i].definitionId) return false;
            return true;
        }

        static string L1DQueryPhysicalStorageDifference(CartBuildComponentSnapshot[] actual,
            System.Collections.Generic.IList<PartInstance> legacyJson, System.Collections.Generic.IList<PartInstance> rawC1)
        {
            if (actual == null || legacyJson == null || rawC1 == null)
                return "shape=" + (actual == null ? "actual-null" : "actual-" + actual.Length) + "/" +
                    (legacyJson == null ? "json-null" : "json-" + legacyJson.Count) + "/" +
                    (rawC1 == null ? "raw-null" : "raw-" + rawC1.Count);
            var differences = new System.Collections.Generic.List<string>();
            int count = Math.Min(actual.Length, Math.Min(legacyJson.Count, rawC1.Count));
            for (int i = 0; i < count; i++)
            {
                string candidate = actual[i]?.Part?.StorageId;
                string json = legacyJson[i]?.storageId;
                string raw = rawC1[i]?.storageId;
                if (candidate == json && json == raw) continue;
                differences.Add(i + ":legacyJson=" + L1DQueryDescribeNullableText(json) +
                    ",rawFrozenC1=" + L1DQueryDescribeNullableText(raw) +
                    ",candidateSnapshot=" + L1DQueryDescribeNullableText(candidate));
                if (differences.Count == 6) break;
            }
            return string.Join("|", differences);
        }

        static string L1DQueryDescribeNullableText(string value)
            => value == null ? "<null>" : value.Length == 0 ? "<empty>" : "<value:" + value + ">";
    }
}
#endif
