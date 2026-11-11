#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Independent replay checks for Native Parts secondary previews over a cart plan.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string BrowserSecondaryReportFlag = "-draglabBrowserReferenceReportFolder";

        public static void RunBrowserSecondaryReference()
        {
            string folder = BrowserSecondaryReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) => { if (!passed) Debug.LogError("Browser secondary reference: " + label); }, folder, true);
            trace.Add("BROWSER_SECONDARY_PREVIEW_REFERENCE_V1");
            try
            {
                RunBrowserSecondarySupplyCases(trace);
            }
            catch (Exception error)
            {
                trace.Assert(false, "Runner exception: " + error.GetType().FullName + " | " + error.Message);
                trace.Add("RUNNER_EXCEPTION|" + error);
            }
            string report = trace.Text.ToString().Replace("\r\n", "\n");
            bool open = report.Split('\n').Any(line => line.StartsWith("OPEN|", StringComparison.Ordinal) || line.Contains("|OPEN|"));
            trace.Assert(!open, "No OPEN cases remain");
            trace.Assert(trace.Failures == 0, "No failed assertions or runner exceptions");
            trace.Add("RESULT|" + (trace.Failures == 0 && !open ? "PASS" : "FAIL") + "|assertions=" + trace.Assertions + "|failures=" + trace.Failures);
            report = trace.Text.ToString().Replace("\r\n", "\n");
            File.WriteAllText(Path.Combine(folder, "BROWSER_SECONDARY_PREVIEW_REFERENCE_V1.txt"), report, new UTF8Encoding(false));
            if (trace.Failures != 0 || open) throw new InvalidOperationException("Browser secondary reference checks failed; see " + folder);
        }

        static string BrowserSecondaryReportFolder()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith(BrowserSecondaryReportFlag + "=", StringComparison.Ordinal)) return args[i].Substring(BrowserSecondaryReportFlag.Length + 1);
                if (args[i] == BrowserSecondaryReportFlag && i + 1 < args.Length) return args[i + 1];
            }
            throw new InvalidOperationException("Missing " + BrowserSecondaryReportFlag + " argument.");
        }

        static void RunBrowserSecondarySupplyCases(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out _, 20261121u);
            owner.cash = 0;
            var car = owner.SelectedCar;
            var tirePack = BrowserFittedPart(owner, car, PartCategory.Tires);
            string tireId = TireFitments.DefinitionId(tirePack, 0);
            var tire = owner.catalog.Find(tireId);
            if (tire == null) { trace.Add("OPEN|authored fitted tire definition unavailable"); return; }
            string role = InventoryUnits.Roles(owner, car, tire)[0];
            var positions = InventoryUnits.Positions(owner, car, tireId, role);
            trace.Assert(owner.cash == 0 && positions.Length == 4, "Authored starter-hatch owner has zero cash and four fitted tire positions");
            if (positions.Length != 4 || tire == null) { trace.Add("OPEN|authored tire offer and four positions unavailable"); return; }
            var authoredStock = PartsMarket.Stock(owner, tire);
            trace.Assert(authoredStock != null && authoredStock.definitions != null && authoredStock.definitions.Contains(tireId), "Actual market has an authored stock row for the fitted tire product");
            if (authoredStock == null || authoredStock.definitions == null || !authoredStock.definitions.Contains(tireId))
            { trace.Add("OPEN|no authored stock row for fitted tire product"); return; }

            var heldBase = BrowserSecondaryLine(tireId, role, positions[0]);
            BrowserSetStock(authoredStock, 2, 10);
            CartReservations.Capture(owner, car.instanceId, new[] { heldBase });
            var sourceBefore = SourceSnapshot(owner);
            var sourceReferences = C0ProfileReferences(owner);
            int capturedHold = CartReservations.Held(owner, tire);
            var baseOracleOwner = CartPreviewLiteralTestClone.Copy(owner);
            var absentDealerUnit = baseOracleOwner.inventory.dealer.FirstOrDefault(stock => stock.IsPart && stock.unit == null);
            var basePlan = LegacyCartPreviewOracle.PreviewProfile(baseOracleOwner, baseOracleOwner.SelectedCar, new[] { heldBase });
            trace.Assert(absentDealerUnit != null && absentDealerUnit.unit != null && !absentDealerUnit.isUnit,
                "Frozen serializer materializes an unused dealer-unit shell on its disposable input");
            trace.Add("LEGACY_SOURCE_EFFECT|base-raw-replay|dealer part row null unit becomes an unused object");
            var baseCar = basePlan.cars.Single(c => c.instanceId == car.instanceId);
            int remainingAfterBase = PartsMarket.Stock(basePlan, tire).units;
            var plannedBrowser = LegacyNativePartBrowserReference.Capture(CartPreviewLiteralTestClone.Copy(owner),
                new[] { heldBase }, true, "Shop",
                stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
            var currentOracleOwner = CartPreviewLiteralTestClone.Copy(owner);
            var currentBrowser = LegacyNativePartBrowserReference.Capture(currentOracleOwner, new[] { heldBase }, false, "Shop",
                stock => InventoryPricing.BuyUsed(stock), (id, unit) => 0);
            var expectedCurrent = LegacyNativePartBrowserReference.Inspect(InspectionBuild.Capture(currentOracleOwner, currentOracleOwner.SelectedCar));
            var expectedPlan = LegacyNativePartBrowserReference.Inspect(InspectionBuild.Capture(basePlan, baseCar));
            trace.Assert(capturedHold == 1, "Matching base cart establishes one held local tire unit");
            trace.Assert(basePlan.inventory.cart == null, "Matching base cart clears its copied reservation");
            trace.Assert(remainingAfterBase == 1, "Matching base cart consumes one local tire unit");
            trace.Assert(plannedBrowser.PlanError == null && plannedBrowser.Plan != null && plannedBrowser.Reference != null && expectedPlan != null &&
                BrowserInspectionMatches(plannedBrowser.Plan, expectedPlan) &&
                BrowserInspectionMatches(plannedBrowser.Reference, expectedPlan),
                "Planned browser route uses its frozen prepared cart as effective reference");
            trace.Assert(currentBrowser.PlanError == null && currentBrowser.Current != null && currentBrowser.Reference != null &&
                BrowserInspectionMatches(currentBrowser.Current, expectedCurrent) &&
                BrowserInspectionMatches(currentBrowser.Reference, expectedCurrent),
                "Unplanned browser route retains current inspection as effective reference");
            trace.Assert(basePlan.cash == int.MaxValue / 2 - LegacyCartPreviewOracle.Total(
                CartPreviewLiteralTestClone.Copy(owner), car.instanceId, new[] { heldBase }, now: CartPreviewCharacterizationFixtures.FixedNowTicks),
                "Base replay resets cash and subtracts authoritative cart cost");

            var secondary = BrowserSecondaryLine(tireId, role, positions[1], positions[2]);
            var secondaryQuoteOwner = CartPreviewLiteralTestClone.Copy(basePlan);
            int secondaryTotal = LegacyCartPreviewOracle.Total(secondaryQuoteOwner, car.instanceId, new[] { secondary }, now: CartPreviewCharacterizationFixtures.FixedNowTicks);
            int secondaryFee = LegacyCartPreviewOracle.DeliveryFee(CartPreviewLiteralTestClone.Copy(basePlan), car.instanceId, new[] { secondary });
            var stockView = new PartsMarket.Ledger(basePlan, false);
            var quote = stockView.Quote(tire, 1, InventoryPricing.NewUnit(tire, InventoryUnits.Count(basePlan, baseCar, tire)), 2);
            trace.Assert(quote.localUnits == 1 && quote.expressUnits == 1, "Secondary two-tire request sees one local and one express unit");
            trace.Assert(secondaryTotal == quote.cost && secondaryFee == quote.fee && secondaryFee > 0,
                "Secondary replay cost and express fee agree with one-local and one-express units");

            var browser = plannedBrowser;
            var offer = browser.FindOffer("new:" + tireId);
            trace.Assert(offer != null, "Frozen browser exposes authored new tire offer");
            if (offer != null)
            {
                var preview = browser.PreviewNewUnit(offer, secondary.role, secondary.positions);
                var expectedOwner = LegacyCartPreviewOracle.PreviewProfile(basePlan, baseCar, new[] { secondary });
                var expected = LegacyNativePartBrowserReference.Inspect(InspectionBuild.Capture(expectedOwner, expectedOwner.SelectedCar));
                trace.Assert(BrowserInspectionMatches(preview.Proposed, expected),
                    "Frozen PreviewNewUnit matches independent secondary cart replay inspection");
                trace.Assert(preview.Position == positions[1] && preview.Unit != null && preview.Unit.element.role == role,
                    "Secondary browser preview preserves first selected physical position and actual unit role");
                trace.Assert(expectedOwner.cash == int.MaxValue / 2 - secondaryTotal, "Secondary replay resets cash and applies the independently quoted cost");
                trace.Assert(PartsMarket.Stock(expectedOwner, tire).units == 0, "Secondary replay consumes the remaining local unit");
            }
            // A differing base cart must preserve and subtract an active tire hold.
            var mismatchOwner = CartPreviewLiteralTestClone.Copy(owner);
            BrowserSetStock(PartsMarket.Stock(mismatchOwner, tire), 2, 10);
            var heldLine = BrowserSecondaryLine(tireId, role, positions[0]);
            CartReservations.Capture(mismatchOwner, car.instanceId, new[] { heldLine });
            var unrelated = new PartCartLine { action = CartAction.NewSet,
                definitionId = BrowserFittedPart(mismatchOwner, mismatchOwner.SelectedCar, PartCategory.HeadIntake).definitionId,
                quantity = 1 };
            var mismatchPlan = LegacyCartPreviewOracle.PreviewProfile(mismatchOwner, mismatchOwner.SelectedCar, new[] { unrelated });
            trace.Assert(mismatchPlan.inventory.cart != null && CartReservations.Active(mismatchPlan), "Nonmatching base rows preserve the active reservation");
            trace.Assert(PartsMarket.Stock(mismatchPlan, tire).units == 2 && CartReservations.Held(mismatchPlan, tire) == 1, "Nonmatching base replay preserves physical units and one held unit");
            var heldLedger = new PartsMarket.Ledger(mismatchPlan, false);
            var tireCount = InventoryUnits.Count(mismatchPlan, mismatchPlan.SelectedCar, tire);
            var heldQuote = heldLedger.Quote(tire, 1, InventoryPricing.NewUnit(tire, tireCount), 2);
            trace.Assert(heldQuote.localUnits == 1 && heldQuote.expressUnits == 1, "Nonmatching active hold is subtracted from secondary availability");
            var mismatchReplay = LegacyCartPreviewOracle.PreviewProfile(mismatchPlan, mismatchPlan.SelectedCar, new[] { secondary });
            trace.Assert(mismatchReplay.cash == int.MaxValue / 2 - heldQuote.cost &&
                PartsMarket.Stock(mismatchReplay, tire).units == 1 && CartReservations.Held(mismatchReplay, tire) == 1,
                "Secondary raw replay consumes only the unheld unit and preserves the unrelated active hold");

            // Base unrelated rows leave the exact secondary hold available; that exact replay consumes and clears it.
            var exactOwner = CartPreviewLiteralTestClone.Copy(owner);
            BrowserSetStock(PartsMarket.Stock(exactOwner, tire), 2, 10);
            var exactLine = BrowserSecondaryLine(tireId, role, positions[1], positions[2]);
            CartReservations.Capture(exactOwner, car.instanceId, new[] { exactLine });
            var unrelatedPlan = LegacyCartPreviewOracle.PreviewProfile(exactOwner, exactOwner.SelectedCar, new[] { unrelated });
            trace.Assert(unrelatedPlan.inventory.cart != null && CartReservations.Held(unrelatedPlan, tire) == 2, "Unrelated base rows retain the exact two-position secondary reservation");
            var exactReplay = LegacyCartPreviewOracle.PreviewProfile(unrelatedPlan, unrelatedPlan.SelectedCar, new[] { exactLine });
            trace.Assert(exactReplay.inventory.cart == null, "Exact secondary replay clears its retained reservation");
            trace.Assert(PartsMarket.Stock(exactReplay, tire).units == 0 &&
                exactReplay.cash == int.MaxValue / 2 - 2 * InventoryPricing.NewUnit(tire, tireCount),
                "Exact held secondary replay consumes both reserved units with zero express surcharge");

            var priorGeneration = CartPreviewLiteralTestClone.Copy(owner);
            priorGeneration.inventory.market.generation++;
            priorGeneration.vehicleStock.generation++;
            var oldGenerationCart = priorGeneration.inventory.cart;
            trace.Assert(oldGenerationCart != null && oldGenerationCart.generation < priorGeneration.inventory.market.generation &&
                CartReservations.Active(priorGeneration), "Earlier-generation reservation remains active within its lifetime");
            var priorLedger = new PartsMarket.Ledger(priorGeneration, false);
            var priorCount = InventoryUnits.Count(priorGeneration, priorGeneration.SelectedCar, tire);
            var priorQuote = priorLedger.Quote(tire, 1, InventoryPricing.NewUnit(tire, priorCount), 2);
            trace.Assert(priorQuote.localUnits == 2 && priorQuote.expressUnits == 0, "Earlier-generation hold does not subtract current-generation stock");
            var priorBase = LegacyCartPreviewOracle.PreviewProfile(priorGeneration, priorGeneration.SelectedCar, new[] { heldBase });
            trace.Assert(priorBase.inventory.cart == null && PartsMarket.Stock(priorBase, tire).units == 2 &&
                priorBase.cash == int.MaxValue / 2 - InventoryPricing.NewUnit(tire, priorCount),
                "Exact earlier-generation base replay uses its carried unit and leaves current shelf stock intact");
            var priorReplay = LegacyCartPreviewOracle.PreviewProfile(priorBase, priorBase.SelectedCar, new[] { secondary });
            trace.Assert(priorReplay.cash == int.MaxValue / 2 - 2 * InventoryPricing.NewUnit(tire, priorCount) &&
                PartsMarket.Stock(priorReplay, tire).units == 0,
                "After the earlier-generation hold clears, the secondary replay consumes two current units");
            trace.Assert(owner.cash == 0 && SourceSnapshot(owner) == sourceBefore &&
                C0SameReferences(sourceReferences, C0ProfileReferences(owner)),
                "Independent disposable replay inputs leave the baseline owner values and references unchanged");
            trace.Add("CASE|matching-base|hold=1->cleared|stock=2->1|secondary=local:1,express:1|fee=" + secondaryFee + "|cost=" + secondaryTotal);
            trace.Add("CASE|nonmatching-base|stock=2|hold=1|secondary-availability=local:1,express:1");
            trace.Add("CASE|retained-exact-hold|stock=2|hold=2|secondary-replay=consumed-and-cleared");
            trace.Add("CASE|prior-generation-hold|current-stock-availability=2|current-hold=0");
        }

        static PartCartLine BrowserSecondaryLine(string id, string role, params string[] positions)
            => new PartCartLine { action = CartAction.NewUnits, definitionId = id, role = role, quantity = Math.Max(1, positions.Length), install = true, positions = positions.ToList() };

        static PartInstance BrowserFittedPart(PlayerProfile owner, OwnedCar car, PartCategory category)
        {
            var binding = car.installed.slots.Single(slot => slot.slot == category.ToString());
            return owner.parts.Single(part => part.instanceId == binding.partInstanceId);
        }

        static bool BrowserInspectionMatches(CarInspection actual, CarInspection expected)
            => actual != null && expected != null && L1DInspectionProjectionMatches(CartInspectionSnapshot.Capture(actual), expected);

        static void BrowserSetStock(NewPartStock stock, int units, int deliveryPercent)
        {
            if (stock == null) throw new InvalidOperationException("Authored stock row disappeared from fixture copy.");
            stock.units = units;
            stock.initialUnits = units;
            stock.deliveryPercent = deliveryPercent;
            stock.discovered = true;
        }
    }
}
#endif
