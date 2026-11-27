#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Focused parity checks for the dormant typed Native Parts preview capability.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string TypedBrowserReportFlag = "-draglabTypedBrowserReportFolder";

        public static void RunTypedBrowserPreview()
        {
            string folder = TypedBrowserReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) => { if (!passed) Debug.LogError("Typed browser preview: " + label); }, folder, true);
            trace.Add("TYPED_BROWSER_PREVIEW_V1");
            try { RunTypedBrowserPreviewCases(trace); }
            catch (Exception error)
            {
                trace.Assert(false, "Runner exception: " + error.GetType().FullName + " | " + error.Message);
                trace.Add("RUNNER_EXCEPTION|" + error);
            }
            string report = trace.Text.ToString().Replace("\r\n", "\n");
            bool open = report.Split('\n').Any(line => line.StartsWith("OPEN|", StringComparison.Ordinal) || line.Contains("|OPEN|"));
            trace.Assert(!open, "No OPEN cases remain");
            trace.Assert(trace.Failures == 0, "No failed assertions or runner exceptions");
            trace.Add("RESULT|" + (trace.Failures == 0 ? "PASS" : "FAIL") + "|assertions=" + trace.Assertions + "|failures=" + trace.Failures);
            report = trace.Text.ToString().Replace("\r\n", "\n");
            File.WriteAllText(Path.Combine(folder, "TYPED_BROWSER_PREVIEW_V1.txt"), report, new UTF8Encoding(false));
            if (trace.Failures != 0 || open) throw new InvalidOperationException("Typed browser preview checks failed; see " + folder);
        }

        static string TypedBrowserReportFolder()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith(TypedBrowserReportFlag + "=", StringComparison.Ordinal)) return args[i].Substring(TypedBrowserReportFlag.Length + 1);
                if (args[i] == TypedBrowserReportFlag && i + 1 < args.Length) return args[i + 1];
            }
            throw new InvalidOperationException("Missing " + TypedBrowserReportFlag + " argument.");
        }

        static void TypedBrowserCheck(Trace trace, bool value, string label) => trace.Assert(value, label);

        static void RunTypedBrowserPreviewCases(Trace trace)
        {
            // Keep the authored source frozen for the legacy route. The typed route
            // receives a separately cloned fixture, so the oracle's JSON mutation
            // and its row types cannot become an implementation input.
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out _, 20261122u);
            var ownedSpare = BrowserFittedPart(source, source.SelectedCar, PartCategory.HeadIntake);
            PartOperations.Buy(source, source.catalog, source.SelectedCar.instanceId, ownedSpare.definitionId, false);
            source.cash = 0;
            var baseline = SourceSnapshot(source);
            var frozenReferences = C0ProfileReferences(source);
            var car = source.SelectedCar;
            if (car == null) { trace.Add("OPEN|authored selected vehicle unavailable"); return; }

            var rows = Array.Empty<PartCartLine>();
            foreach (string page in new[] { "Shop", "Inventory", "Installed" })
            foreach (bool planned in new[] { false, true })
            {
                var legacyOwner = CartPreviewLiteralTestClone.Copy(source);
                var typedOwner = CartPreviewLiteralTestClone.Copy(source);
                var legacy = LegacyNativePartBrowserReference.Capture(legacyOwner, rows, planned, page,
                    stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
                var input = CartQueryInput.Capture(rows);
                var reservations = ReservedBuildContext.FromImportedResults(null);
                var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
                long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
                var typed = OrderedCartQueryProjection.PrepareBrowserPreview(typedOwner, input, reservations, clock, planned);
                TypedBrowserCheck(trace, typed.TargetCarId == legacyOwner.SelectedCar.instanceId && !typed.NoTarget,
                    "Target and empty-browser state / " + page + "/" + (planned ? "Planned" : "Current"));
                TypedBrowserCheck(trace, InspectionMatches(typed.Current, legacy.Current) &&
                    InspectionMatches(typed.Plan, legacy.Plan) && InspectionMatches(typed.Reference, legacy.Reference) &&
                    typed.PlanError == legacy.PlanError,
                    "Current, plan, effective reference and error parity / " + page + "/" + (planned ? "Planned" : "Current"));
                var noWear = OrderedCartQueryProjection.BrowserCurrentNoWear(typedOwner, typed);
                TypedBrowserCheck(trace, RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == jsonBefore,
                    "Typed reference and no-wear execute zero instrumented JSON calls / " + page + "/" + planned);
                var expectedNoWear = legacy.HealthyCurrent;
                TypedBrowserCheck(trace, expectedNoWear == null ? noWear == null
                    : L1DInspectionProjectionMatches(noWear, expectedNoWear),
                    "Actual-car Current No Wear inspection parity / " + page + "/" + (planned ? "Planned" : "Current"));
                TypedBrowserCheck(trace, TypedBrowserSnapshot(typedOwner) == baseline && C0SameReferences(frozenReferences, C0ProfileReferences(source)),
                    "Typed preparation preserves owner and frozen fixture topology / " + page + "/" + (planned ? "Planned" : "Current"));
                trace.Add("CASE|BASE|page=" + page + "|mode=" + (planned ? "Planned" : "Current") + "|target=" + typed.TargetCarId + "|error=" + (typed.PlanError ?? "<none>"));
            }

            RunTypedBrowserOfferCases(trace, source);
            RunTypedBrowserUnitCases(trace, source);
            RunTypedBrowserSecondaryCases(trace, source);
            RunTypedBrowserOldUsedRelease(trace, source);
            RunTypedBrowserOtherCar(trace, source);
            RunTypedBrowserFailureCases(trace, source);
            var noTarget = CartPreviewLiteralTestClone.Copy(source);
            noTarget.selectedOwnedVehicleId = null;
            noTarget.selectedVehicleId = null;
            var empty = OrderedCartQueryProjection.PrepareBrowserPreview(noTarget, CartQueryInput.Capture(rows),
                ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), true);
            TypedBrowserCheck(trace, empty.NoTarget && empty.Current == null && empty.Plan == null
                && empty.Reference == null && empty.FittedDefinitionIds.Length == 0, "No selected vehicle produces an empty prepared reference");
            var noEngine = CartPreviewLiteralTestClone.Copy(source);
            AssemblyOperations.Detach(noEngine, noEngine.SelectedCar.instanceId);
            var detached = OrderedCartQueryProjection.PrepareBrowserPreview(noEngine, CartQueryInput.Capture(rows),
                ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false);
            string tire = BrowserFittedPart(noEngine, noEngine.SelectedCar, PartCategory.Tires).definitionId;
            var classification = OrderedCartQueryProjection.ClassifyBrowserOffer(noEngine, detached, tire);
            TypedBrowserCheck(trace, !detached.NoTarget && detached.Current == null && detached.Reference == null
                && classification.Compatibility == "Compatible" && !classification.RequiresEstimate
                && classification.Reason == "Attach an engine to compare performance.", "Engine-less car retains structural fit without an inspection");
            TypedBrowserCheck(trace, SourceSnapshot(source) == baseline && C0SameReferences(frozenReferences, C0ProfileReferences(source)),
                "All isolated typed and legacy comparisons leave the authored fixture unchanged");
        }

        static void RunTypedBrowserOfferCases(Trace trace, PlayerProfile source)
        {
            var car = source.SelectedCar;
            var fitted = BrowserFittedPart(source, car, PartCategory.HeadIntake);
            if (fitted == null) { trace.Add("OPEN|authored fitted part unavailable"); return; }
            var planDefinition = source.catalog.parts.FirstOrDefault(part => part.category == PartCategory.HeadIntake
                && part.id != fitted.definitionId && part.id.StartsWith(car.vehicleId + "/", StringComparison.Ordinal)
                && source.catalog.Fits(source.catalog.Spec(car.vehicleId), part));
            if (planDefinition == null) { trace.Add("OPEN|actual stocked set offer unavailable for effective-fitment probe"); return; }
            string definitionId = planDefinition.id;
            var lines = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = definitionId, quantity = 1, install = true } };
            foreach (string page in new[] { "Shop", "Inventory", "Installed" })
            foreach (bool planned in new[] { false, true })
            {
                var typedOwner = CartPreviewLiteralTestClone.Copy(source);
                var legacyOwner = CartPreviewLiteralTestClone.Copy(source);
                var legacy = LegacyNativePartBrowserReference.Capture(legacyOwner, lines, planned, page,
                    stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
                var input = CartQueryInput.Capture(lines);
                var reservations = ReservedBuildContext.FromImportedResults(null);
                var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
                var browser = OrderedCartQueryProjection.PrepareBrowserPreview(typedOwner, input, reservations, clock, planned);
                TypedBrowserCheck(trace, browser.PlanError == null && browser.Plan != null
                    && InspectionMatches(browser.Current, legacy.Current) && InspectionMatches(browser.Plan, legacy.Plan)
                    && InspectionMatches(browser.Reference, legacy.Reference), "Valid nonempty browser parity / " + page + "/" + planned);
                TypedBrowserCheck(trace, planned ? browser.FittedDefinitionIds.Contains(definitionId)
                    : browser.FittedDefinitionIds.Contains(fitted.definitionId) && !browser.FittedDefinitionIds.Contains(definitionId),
                    "Effective fitment authority is independent from actual offer ownership / " + page + "/" + planned);
                var legacyOffer = page == "Shop" ? legacy.FindOffer("new:" + definitionId)
                    ?? legacy.Entries.FirstOrDefault(offer => offer.Source == "New" && offer.SearchExtra.Split(' ').Contains(definitionId))
                    : legacy.Entries.FirstOrDefault(offer => offer.Part != null);
                if (legacyOffer == null) { trace.Add("OPEN|legacy authored shop offer unavailable|" + definitionId); continue; }
                legacy.Evaluate(legacyOffer);
                var previousOperations = CartQueryOperationScope.OperationsForChecks;
                var detailOperations = new List<CartQueryCheckOperation>();
                OrderedCartQueryProjection.BrowserOfferPreview typedOffer;
                try
                {
                    CartQueryOperationScope.OperationsForChecks = detailOperations;
                    typedOffer = OrderedCartQueryProjection.EvaluateBrowserOffer(typedOwner, browser,
                        legacyOffer.Definition.id, legacyOffer.AssetId, false, null, true);
                }
                finally { CartQueryOperationScope.OperationsForChecks = previousOperations; }
                TypedBrowserCheck(trace, typedOffer.Stats != null
                    && detailOperations.SequenceEqual(new[] { CartQueryCheckOperation.PhysicalCalculation }),
                    "Detailed offer calculates only the proposed inspection / " + page + "/" + planned);
                TypedBrowserCheck(trace, typedOffer.Compatibility == legacyOffer.Compatibility && typedOffer.Reason == legacyOffer.Reason &&
                    typedOffer.RequiresMatchingSet == legacyOffer.RequiresMatchingSet && Canonical(typedOffer.Change) == Canonical(legacyOffer.Change),
                    "Offer fit, warning and seven deltas parity / " + (planned ? "Planned" : "Current"));
                var statRequest = new InspectionStatRequest(InspectionStatViews.PartSummary | InspectionStatViews.PartEffects |
                    InspectionStatViews.PartSpecific, new[] { legacyOffer.Definition.category });
                var expectedStats = legacy.Reference == null || legacyOffer.Proposed == null ? null : InspectionStatPresentation.Capture(source.SelectedCar.instanceId,
                    legacy.Reference, legacyOffer.Proposed, statRequest);
                TypedBrowserCheck(trace, InspectionMatches(typedOffer.Proposed, legacyOffer.Proposed) &&
                    Canonical(typedOffer.Stats) == Canonical(expectedStats) && typedOwner.cash == source.cash,
                    "Proposed inspection and Part Summary/Effects/Specific stats / " + (planned ? "Planned" : "Current"));
                var deferred = OrderedCartQueryProjection.EvaluateBrowserOffer(typedOwner, browser,
                    legacyOffer.Definition.id, legacyOffer.AssetId, false, null, includeStats: true, deferStats: true);
                var workerStats = deferred.DeferredStats == null ? null :
                    Task.Run(deferred.DeferredStats.Capture).GetAwaiter().GetResult();
                TypedBrowserCheck(trace, deferred.Stats == null && workerStats != null
                    && Canonical(workerStats) == Canonical(expectedStats)
                    && InspectionMatches(deferred.Proposed, legacyOffer.Proposed),
                    "Detached worker projection matches synchronous stats and inspection / " + page + "/" + planned);
                trace.Add("CASE|OFFER|definition=" + definitionId + "|mode=" + (planned ? "Planned" : "Current") + "|fit=" + typedOffer.Compatibility);
            }
        }

        static void RunTypedBrowserFailureCases(Trace trace, PlayerProfile source)
        {
            var invalid = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = "typed-browser-missing-definition", quantity = 1 } };
            foreach (string page in new[] { "Shop", "Inventory", "Installed" })
            foreach (bool planned in new[] { false, true })
            {
                var browser = OrderedCartQueryProjection.PrepareBrowserPreview(CartPreviewLiteralTestClone.Copy(source), CartQueryInput.Capture(invalid),
                    ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), planned);
                var legacy = LegacyNativePartBrowserReference.Capture(CartPreviewLiteralTestClone.Copy(source), invalid, planned, page,
                    stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
                TypedBrowserCheck(trace, !string.IsNullOrEmpty(browser.PlanError) && browser.PlanError == legacy.PlanError && browser.Plan == null &&
                    (planned ? browser.Reference == null : InspectionMatches(browser.Reference, legacy.Reference)),
                    "Invalid cart failure and reference route / " + page + "/" + (planned ? "Planned" : "Current"));
            }
        }

        static void RunTypedBrowserUnitCases(Trace trace, PlayerProfile source)
        {
            var unitSource = CartPreviewLiteralTestClone.Copy(source);
            var pistonPack = BrowserFittedPart(unitSource, unitSource.SelectedCar, PartCategory.Pistons);
            var member = pistonPack.condition.elements[0].Copy();
            member.id = "typed-browser/used-piston";
            member.health = .72f;
            var dealerUnit = new DealerStock { isUnit = true, paidPrice = 80, unit = new LooseEngineElement
            {
                definitionId = pistonPack.definitionId,
                element = member,
                unitPrice = 120
            } };
            unitSource.inventory.dealer.Add(dealerUnit);
            string definitionId = dealerUnit.DefinitionId;
            string unitId = dealerUnit.Id;
            string role = dealerUnit.unit.element.role;
            foreach (bool matching in new[] { true, false })
            {
                var typedOwner = CartPreviewLiteralTestClone.Copy(unitSource);
                var legacyOwner = CartPreviewLiteralTestClone.Copy(unitSource);
                var typedDealer = typedOwner.inventory.dealer.First(stock => stock.Id == unitId);
                var legacyDealer = legacyOwner.inventory.dealer.First(stock => stock.Id == unitId);
                if (!matching)
                {
                    var variant = unitSource.catalog.parts.First(definition => definition.category == PartCategory.Pistons
                        && definition.id != definitionId && unitSource.catalog.Fits(unitSource.catalog.Spec(unitSource.SelectedCar.vehicleId), definition));
                    typedDealer.unit.definitionId = variant.id;
                    legacyDealer.unit.definitionId = variant.id;
                }
                string offerDefinition = typedDealer.DefinitionId;
                var lines = Array.Empty<PartCartLine>();
                var input = CartQueryInput.Capture(lines);
                var reservations = ReservedBuildContext.FromImportedResults(null);
                var clock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
                var typedBrowser = OrderedCartQueryProjection.PrepareBrowserPreview(typedOwner, input, reservations, clock, false);
                var typedPositions = OrderedCartQueryProjection.BrowserPositions(typedOwner, typedBrowser, offerDefinition, role);
                var position = typedPositions.FirstOrDefault();
                var typed = OrderedCartQueryProjection.EvaluateBrowserOffer(typedOwner, typedBrowser, offerDefinition, unitId,
                    true, matching ? (BrowserPosition?)position : null, true);
                var legacy = LegacyNativePartBrowserReference.Capture(legacyOwner, lines, false, "Shop",
                    stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
                var legacyEntry = legacy.FindOffer("used:" + unitId);
                TypedBrowserCheck(trace, legacyEntry != null, "Authored dealer engine unit is exposed / matching=" + matching);
                if (legacyEntry == null) continue;
                legacy.Evaluate(legacyEntry);
                TypedBrowserCheck(trace, typed.RequiresMatchingSet == !matching && typed.RequiresMatchingSet == legacyEntry.RequiresMatchingSet &&
                    typed.Compatibility == legacyEntry.Compatibility && typed.Reason == legacyEntry.Reason &&
                    Canonical(typed.Change) == Canonical(legacyEntry.Change),
                    "Engine member matching/full-set fit, warnings and seven deltas / matching=" + matching);
                TypedBrowserCheck(trace, InspectionMatches(typed.Proposed, legacyEntry.Proposed),
                    "Engine member proposed inspection / matching=" + matching);
                trace.Add("CASE|UNIT|definition=" + definitionId + "|role=" + role + "|matching=" + matching + "|fit=" + typed.Compatibility);
            }

            // A planned replacement creates member identities that do not exist
            // in the owner. Keep the BrowserPosition token scoped to this fresh
            // operation and prove it resolves against the same effective plan.
            var plannedTypedOwner = CartPreviewLiteralTestClone.Copy(unitSource);
            var plannedLegacyOwner = CartPreviewLiteralTestClone.Copy(unitSource);
            var planLines = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = definitionId, quantity = 1, install = true } };
            var plannedInput = CartQueryInput.Capture(planLines);
            var reservationsForPlan = ReservedBuildContext.FromImportedResults(null);
            var planClock = new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks);
            var plannedBrowser = OrderedCartQueryProjection.PrepareBrowserPreview(plannedTypedOwner, plannedInput,
                reservationsForPlan, planClock, true);
            var virtualPositions = OrderedCartQueryProjection.BrowserPositions(plannedTypedOwner, plannedBrowser, definitionId, role);
            TypedBrowserCheck(trace, virtualPositions.Any(position => position.Kind == BrowserPositionKind.EngineMember && position.Member.IsVirtual),
                "Fresh planned replacement exposes a typed virtual engine-member position");
            var virtualPosition = virtualPositions.FirstOrDefault(position => position.Kind == BrowserPositionKind.EngineMember && position.Member.IsVirtual);
            var virtualPreview = OrderedCartQueryProjection.EvaluateBrowserOffer(plannedTypedOwner, plannedBrowser, definitionId,
                unitId, true, virtualPosition, true);
            var plannedLegacy = LegacyNativePartBrowserReference.Capture(plannedLegacyOwner, planLines, true, "Shop",
                stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
            var legacyVirtualEntry = plannedLegacy.FindOffer("used:" + unitId);
            if (legacyVirtualEntry != null) plannedLegacy.Evaluate(legacyVirtualEntry);
            TypedBrowserCheck(trace, legacyVirtualEntry != null && legacyVirtualEntry.Proposed != null &&
                InspectionMatches(virtualPreview.Proposed, legacyVirtualEntry.Proposed) &&
                Canonical(virtualPreview.Change) == Canonical(legacyVirtualEntry.Change),
                "Virtual member is consumed only inside the same planned preview and matches full-set reference");

            var legacyNewOffer = plannedLegacy.FindOffer("new:" + definitionId);
            if (legacyNewOffer == null || legacyVirtualEntry == null || virtualPositions.Length < 2)
            { trace.Add("OPEN|planned matched-member multi-position fixture unavailable"); return; }
            var expectedMulti = plannedLegacy.PreviewNewUnit(legacyNewOffer, role, plannedLegacy.Positions(legacyVirtualEntry).Take(2));
            var virtualMulti = OrderedCartQueryProjection.PreviewBrowserNewUnit(plannedTypedOwner, plannedInput,
                reservationsForPlan, planClock, true, definitionId, role, virtualPositions.Take(2), true);
            TypedBrowserCheck(trace, virtualMulti.SecondaryFailure == null && virtualMulti.SecondaryTotal.HasValue
                && virtualMulti.Position.HasValue && virtualMulti.Position.Value.Member.IsVirtual
                && InspectionMatches(virtualMulti.Proposed, expectedMulti.Proposed)
                && Canonical(virtualMulti.Change) == Canonical(expectedMulti.Change),
                "Explicit second replay installs both virtual planned engine members and preserves first-position deltas");
        }

        static void RunTypedBrowserSecondaryCases(Trace trace, PlayerProfile source)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var tirePack = BrowserFittedPart(owner, owner.SelectedCar, PartCategory.Tires);
            string tireId = TireFitments.DefinitionId(tirePack, 0);
            var tire = owner.catalog.Find(tireId);
            if (tire == null) { trace.Add("OPEN|authored tire offer unavailable"); return; }
            string role = InventoryUnits.Roles(owner, owner.SelectedCar, tire)[0];
            var positions = InventoryUnits.Positions(owner, owner.SelectedCar, tireId, role);
            if (positions.Length != 4) { trace.Add("OPEN|four fitted tire positions unavailable"); return; }
            foreach (string caseName in new[] { "matching-base", "nonmatching-hold", "retained-secondary-hold", "prior-generation-hold", "expired-base" })
            {
                var typedOwner = CartPreviewLiteralTestClone.Copy(owner);
                var legacyOwner = CartPreviewLiteralTestClone.Copy(owner);
                string typedTireId = TireFitments.DefinitionId(BrowserFittedPart(typedOwner, typedOwner.SelectedCar, PartCategory.Tires), 0);
                string legacyTireId = TireFitments.DefinitionId(BrowserFittedPart(legacyOwner, legacyOwner.SelectedCar, PartCategory.Tires), 0);
                var typedTire = typedOwner.catalog.Find(typedTireId);
                var legacyTire = legacyOwner.catalog.Find(legacyTireId);
                BrowserSetStock(PartsMarket.Stock(typedOwner, typedTire), 2, 10);
                BrowserSetStock(PartsMarket.Stock(legacyOwner, legacyTire), 2, 10);
                string typedRole = InventoryUnits.Roles(typedOwner, typedOwner.SelectedCar, typedTire)[0];
                string legacyRole = InventoryUnits.Roles(legacyOwner, legacyOwner.SelectedCar, legacyTire)[0];
                var typedPositions = InventoryUnits.Positions(typedOwner, typedOwner.SelectedCar, typedTireId, typedRole);
                var legacyPositions = InventoryUnits.Positions(legacyOwner, legacyOwner.SelectedCar, legacyTireId, legacyRole);
                var secondary = BrowserSecondaryLine(typedTireId, typedRole, typedPositions[1], typedPositions[2]);
                PartCartLine[] baseRows;
                bool tireBase = caseName == "matching-base" || caseName == "prior-generation-hold" || caseName == "expired-base";
                if (tireBase)
                    baseRows = new[] { BrowserSecondaryLine(typedTireId, typedRole, typedPositions[0]) };
                else
                    baseRows = new[] { new PartCartLine { action = CartAction.NewSet,
                        definitionId = BrowserFittedPart(typedOwner, typedOwner.SelectedCar, PartCategory.HeadIntake).definitionId,
                        quantity = 1, install = true } };
                PartCartLine[] legacyRows = tireBase
                    ? new[] { BrowserSecondaryLine(legacyTireId, legacyRole, legacyPositions[0]) }
                    : new[] { new PartCartLine { action = CartAction.NewSet,
                        definitionId = BrowserFittedPart(legacyOwner, legacyOwner.SelectedCar, PartCategory.HeadIntake).definitionId,
                        quantity = 1, install = true } };
                if (caseName == "retained-secondary-hold")
                {
                    CartReservations.Capture(typedOwner, typedOwner.SelectedCar.instanceId,
                        new[] { BrowserSecondaryLine(typedTireId, typedRole, typedPositions[1], typedPositions[2]) });
                    CartReservations.Capture(legacyOwner, legacyOwner.SelectedCar.instanceId,
                        new[] { BrowserSecondaryLine(legacyTireId, legacyRole, legacyPositions[1], legacyPositions[2]) });
                }
                else if (caseName == "nonmatching-hold")
                {
                    CartReservations.Capture(typedOwner, typedOwner.SelectedCar.instanceId,
                        new[] { BrowserSecondaryLine(typedTireId, typedRole, typedPositions[0]) });
                    CartReservations.Capture(legacyOwner, legacyOwner.SelectedCar.instanceId,
                        new[] { BrowserSecondaryLine(legacyTireId, legacyRole, legacyPositions[0]) });
                }
                else if (tireBase)
                {
                    CartReservations.Capture(typedOwner, typedOwner.SelectedCar.instanceId, baseRows);
                    CartReservations.Capture(legacyOwner, legacyOwner.SelectedCar.instanceId, legacyRows);
                }
                if (caseName == "prior-generation-hold")
                {
                    typedOwner.inventory.market.generation++;
                    typedOwner.vehicleStock.generation++;
                    legacyOwner.inventory.market.generation++;
                    legacyOwner.vehicleStock.generation++;
                }
                if (caseName == "expired-base")
                {
                    typedOwner.vehicleStock.completedRuns = typedOwner.inventory.cart.expiresRun + 1;
                    legacyOwner.vehicleStock.completedRuns = legacyOwner.inventory.cart.expiresRun + 1;
                    TypedBrowserCheck(trace, !CartReservations.Active(typedOwner)
                        && CartReservations.SameCart(typedOwner, typedOwner.SelectedCar.instanceId, CartQueryInput.Capture(baseRows)),
                        "Expired reservation still matches exact base rows");
                }
                var before = SourceSnapshot(typedOwner);
                var beforeReferences = C0ProfileReferences(typedOwner);
                // The legacy route and the typed route receive equivalent ordered
                // rows, with only owner-specific authored IDs translated.
                var typedInput = CartQueryInput.Capture(baseRows);
                var legacyBrowser = LegacyNativePartBrowserReference.Capture(legacyOwner, legacyRows, true, "Shop",
                    stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
                var legacyOffer = legacyBrowser.FindOffer("new:" + legacyTireId);
                TypedBrowserCheck(trace, legacyOffer != null, "Tire offer exists / " + caseName);
                if (legacyOffer == null) continue;
                var legacyPreview = legacyBrowser.PreviewNewUnit(legacyOffer, legacyRole, new[] { legacyPositions[1], legacyPositions[2] });
                long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
                var typedPositionsForPreview = OrderedCartQueryProjection.BrowserPositions(typedOwner,
                    OrderedCartQueryProjection.PrepareBrowserPreview(typedOwner, typedInput,
                        ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), true), typedTireId, typedRole);
                var typedPreview = OrderedCartQueryProjection.PreviewBrowserNewUnit(typedOwner, typedInput,
                    ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), true,
                    typedTireId, typedRole, typedPositionsForPreview.Where(position => position.Corner == 1 || position.Corner == 2), true);
                TypedBrowserCheck(trace, InspectionMatches(typedPreview.Proposed, legacyPreview.Proposed),
                    "Multi-position result inspection / " + caseName);
                var request = new InspectionStatRequest(InspectionStatViews.PartSummary | InspectionStatViews.PartSpecific
                    | InspectionStatViews.PartEffects, new[] { PartCategory.Tires });
                var expectedStats = InspectionStatPresentation.Capture(legacyOwner.SelectedCar.instanceId,
                    legacyBrowser.Reference, legacyPreview.Proposed, request);
                TypedBrowserCheck(trace, Canonical(typedPreview.Stats) == Canonical(expectedStats),
                    "Multi-position stats use the effective planned reference / " + caseName);
                var deferred = OrderedCartQueryProjection.PreviewBrowserNewUnit(typedOwner, typedInput,
                    ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), true,
                    typedTireId, typedRole, typedPositionsForPreview.Where(position => position.Corner == 1 || position.Corner == 2), true, true);
                var workerStats = deferred.DeferredStats == null ? null :
                    Task.Run(deferred.DeferredStats.Capture).GetAwaiter().GetResult();
                TypedBrowserCheck(trace, deferred.Stats == null && workerStats != null
                    && Canonical(workerStats) == Canonical(expectedStats)
                    && deferred.SecondaryTotal == typedPreview.SecondaryTotal
                    && deferred.SecondaryLocalUnits == typedPreview.SecondaryLocalUnits
                    && deferred.SecondaryExpressUnits == typedPreview.SecondaryExpressUnits,
                    "Detached multi-position projection preserves stats and stock split / " + caseName);
                int expectedLocal = caseName == "matching-base" || caseName == "nonmatching-hold" || caseName == "expired-base" ? 1 : 2;
                int expectedExpress = expectedLocal == 1 ? 1 : 0;
                int expectedFee = expectedExpress == 1 ? 5 : 0;
                int expectedCost = expectedExpress == 1 ? 95 : 90;
                TypedBrowserCheck(trace, typedPreview.Price == legacyPreview.Price &&
                    typedPreview.SecondaryLocalUnits == expectedLocal && typedPreview.SecondaryExpressUnits == expectedExpress &&
                    typedPreview.SecondaryFee == expectedFee && typedPreview.SecondaryTotal == expectedCost &&
                    typedPreview.SecondaryFailure == null && typedOwner.cash == owner.cash,
                    "Actual offer quote and exact secondary stock, fee, cost, error and cash facts / " + caseName);
                TypedBrowserCheck(trace, typedPreview.Position.HasValue && typedPreview.Position.Value.Corner == 1 &&
                    typedPreview.Position.Value.Kind == BrowserPositionKind.TireCorner && typedPreview.Position.Value.Label == "Front right",
                    "Typed corner position and label selection / " + caseName);
                TypedBrowserCheck(trace, before == SourceSnapshot(typedOwner)
                    && C0SameReferences(beforeReferences, C0ProfileReferences(typedOwner))
                    && RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == jsonBefore,
                    "Secondary candidate preserves actual source values and references and observes zero JSON / " + caseName);
                trace.Add("CASE|SECONDARY|" + caseName + "|local=" + typedPreview.SecondaryLocalUnits + "|express=" + typedPreview.SecondaryExpressUnits +
                    "|fee=" + typedPreview.SecondaryFee + "|total=" + typedPreview.SecondaryTotal + "|failure=" + (typedPreview.SecondaryFailure?.ErrorMessage ?? "<none>"));
            }
        }

        static void RunTypedBrowserOldUsedRelease(Trace trace, PlayerProfile source)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            uint seed = 20261124u;
            var held = CartPreviewCharacterizationFixtures.AddUsedPart(owner, "typed-browser/held-used", ref seed);
            string id = held.Id;
            string carId = owner.SelectedCar.instanceId;
            var rows = new[] { new PartCartLine { action = CartAction.BuyUsed, assetId = id, quantity = 1 } };
            CartReservations.Capture(owner, carId, rows);
            owner.vehicleStock.generation++;
            owner.inventory.market.generation++;
            var legacy = CartPreviewLiteralTestClone.Copy(owner);
            // Compare Clear in isolation. A normal BuyUsed row removes its own
            // listing before Clear runs, hiding the independent pruning rule.
            CartReservations.Clear(legacy);
            using (var state = new CartApplyWorkingSet(owner))
            {
                TypedBrowserCheck(trace, state.FindDealerStockReadOnly(id) != null, "Raw replay starts with carried dealer stock");
                state.ClearCartReservationForBrowser();
                TypedBrowserCheck(trace, state.BrowserReservationWasCleared && state.FindDealerStockReadOnly(id) == null
                    && legacy.inventory.cart == null && legacy.inventory.dealer.All(stock => stock.Id != id)
                    && owner.inventory.cart != null && owner.inventory.dealer.Any(stock => stock.Id == id),
                    "Clearing old-generation exact hold prunes its unused dealer row only in the disposable replay");
            }
        }

        static void RunTypedBrowserOtherCar(Trace trace, PlayerProfile source)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var selected = owner.SelectedCar;
            owner.cash = 100000000;
            var other = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(owner);
            owner.selectedOwnedVehicleId = selected.instanceId;
            owner.selectedVehicleId = selected.vehicleId;
            var donor = BrowserFittedPart(owner, other, PartCategory.Interior);
            if (donor == null) { trace.Add("OPEN|second authored car has no interior for move"); return; }
            var lines = new[] { new PartCartLine { action = CartAction.Move, assetId = donor.instanceId,
                definitionId = donor.definitionId, quantity = 1, destination = InventoryKind.Storage, destinationId = SharedInventory.Garage } };
            var legacy = LegacyNativePartBrowserReference.Capture(CartPreviewLiteralTestClone.Copy(owner), lines, true, "Inventory",
                stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
            var browser = OrderedCartQueryProjection.PrepareBrowserPreview(owner, CartQueryInput.Capture(lines),
                ReservedBuildContext.FromImportedResults(null), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), true);
            TypedBrowserCheck(trace, browser.TargetCarId == selected.instanceId && browser.PlanError == null && browser.Plan != null
                && InspectionMatches(browser.Reference, legacy.Reference) && InspectionMatches(browser.Plan, legacy.Current)
                && owner.parts.Any(part => part.instanceId == donor.instanceId && part.ownerId == other.instanceId),
                "Move affecting a different owned car preserves the selected inspection and actual inventory");
        }

        static string TypedBrowserSnapshot(PlayerProfile profile) => SourceSnapshot(profile);

        static bool InspectionMatches(CartInspectionSnapshot actual, CarInspection expected)
            => actual == null ? expected == null : expected != null && L1DInspectionProjectionMatches(actual, expected);

        // This comparer observes declared typed output fields only. It deliberately
        // does not serialize through JSON or compare a typed result to itself.
        static string Canonical(object value)
        {
            var builder = new StringBuilder();
            AppendCanonical(builder, value, new HashSet<object>(ReferenceComparer<object>.Instance));
            return builder.ToString();
        }

        static void AppendCanonical(StringBuilder output, object value, HashSet<object> active)
        {
            if (value == null) { output.Append("NULL;"); return; }
            Type type = value.GetType();
            if (value is string text) { output.Append('S').Append(text.Length).Append(':').Append(text).Append(';'); return; }
            if (type.IsEnum || type.IsPrimitive || type == typeof(decimal))
            {
                if (type == typeof(float)) output.Append("F32:").Append(BitConverter.ToInt32(BitConverter.GetBytes((float)value), 0).ToString("X8", CultureInfo.InvariantCulture)).Append(';');
                else if (type == typeof(double)) output.Append("F64:").Append(BitConverter.ToInt64(BitConverter.GetBytes((double)value), 0).ToString("X16", CultureInfo.InvariantCulture)).Append(';');
                else output.Append(type.FullName).Append(':').Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append(';');
                return;
            }
            if (!type.IsValueType && !active.Add(value)) { output.Append("CYCLE:").Append(type.FullName).Append(';'); return; }
            if (value is System.Collections.IEnumerable sequence)
            {
                output.Append("SEQ:").Append(type.FullName).Append('{');
                foreach (var item in sequence) AppendCanonical(output, item, active);
                output.Append("}ENDSEQ;");
            }
            else
            {
                output.Append("OBJ:").Append(type.FullName).Append('{');
                foreach (var field in TypedBrowserOutputFields(type))
                { output.Append(field.Name).Append('='); AppendCanonical(output, field.GetValue(value), active); }
                output.Append("}ENDOBJ;");
            }
            if (!type.IsValueType) active.Remove(value);
        }

        static IEnumerable<FieldInfo> TypedBrowserOutputFields(Type type)
        {
            var hierarchy = new Stack<Type>();
            for (var current = type; current != null && current != typeof(object); current = current.BaseType) hierarchy.Push(current);
            while (hierarchy.Count > 0)
                foreach (var field in hierarchy.Pop().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .OrderBy(item => item.MetadataToken))
                {
                    if (field.IsStatic || field.IsNotSerialized) continue;
                    yield return field;
                }
        }
    }
}
#endif
