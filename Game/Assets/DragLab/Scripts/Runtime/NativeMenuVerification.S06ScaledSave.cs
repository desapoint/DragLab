using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        int scaledSavePhaseCount;

        sealed class ScaledSavePhase
        {
            internal string Name;
            internal int FirstFrame;
        }

        ScaledSavePhase BeginScaledSavePhase(string suffix)
        {
            var phase = new ScaledSavePhase { Name = "scaled-save/" + suffix, FirstFrame = Time.frameCount };
            FramePacingProbe.OverridePhase = phase.Name;
            report.AppendLine("SCALED_PHASE_BEGIN phase=" + phase.Name + " firstFrame=" + phase.FirstFrame.ToString(CultureInfo.InvariantCulture));
            return phase;
        }

        IEnumerator FinishScaledSavePhase(ScaledSavePhase phase, Func<bool> ready, string assertion)
        {
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Check(ready(), assertion);
            int readyFrame = Time.frameCount;
            // Preserve several actual rendered samples after the application state is ready.
            for (int frame = 0; frame < 7; frame++) yield return null;
            int tailFrame = Time.frameCount;
            report.AppendLine("SCALED_PHASE phase=" + phase.Name +
                " firstFrame=" + phase.FirstFrame.ToString(CultureInfo.InvariantCulture) +
                " readyFrame=" + readyFrame.ToString(CultureInfo.InvariantCulture) +
                " tailFrame=" + tailFrame.ToString(CultureInfo.InvariantCulture) + " status=PASS");
            scaledSavePhaseCount++;
        }

        static bool TryScaledWorkload(string workload, out int cars, out int spares)
        {
            cars = spares = 0;
            if (string.IsNullOrWhiteSpace(workload)) return false;
            const string carMarker = "cars-", spareMarker = "spares";
            int split = workload.IndexOf(carMarker, StringComparison.Ordinal);
            int suffix = workload.IndexOf(spareMarker, StringComparison.Ordinal);
            if (split <= 0 || suffix <= split + carMarker.Length || suffix + spareMarker.Length != workload.Length) return false;
            if (!int.TryParse(workload.Substring(0, split), NumberStyles.None, CultureInfo.InvariantCulture, out cars) ||
                !int.TryParse(workload.Substring(split + carMarker.Length, suffix - split - carMarker.Length), NumberStyles.None, CultureInfo.InvariantCulture, out spares))
                return false;
            return new[] { 1, 5, 20 }.Contains(cars) && new[] { 0, 24, 96 }.Contains(spares) &&
                string.Equals(workload, cars.ToString(CultureInfo.InvariantCulture) + "cars-" + spares.ToString(CultureInfo.InvariantCulture) + "spares", StringComparison.Ordinal);
        }

        IEnumerator SetSliderByMouse(WindowsKeyboardProbe input, Slider slider, float fraction)
        {
            if (slider == null || slider.worldBound.width <= 0 || slider.worldBound.height <= 0)
                throw new InvalidOperationException("Scaled refill slider is not visibly laid out.");
            var bounds = slider.worldBound;
            float scale = NativeMenuShell.DisplayScale(Screen.width, Screen.height);
            int x = (int)((bounds.xMin + Mathf.Clamp01(fraction) * bounds.width) * scale);
            int y = (int)(bounds.center.y * scale);
            input.MoveMouseAt(x, y);
            yield return null;
            input.MouseButtonAt(x, y, true);
            yield return null;
            input.MouseButtonAt(x, y, false);
            yield return null;
            yield return new WaitForEndOfFrame();
        }

        IEnumerator ScaledSaveChecks(WindowsKeyboardProbe input, string workload)
        {
            if (!TryScaledWorkload(workload, out int expectedCars, out int expectedSpares))
                throw new ArgumentException("Scaled native replay workload must be Ncars-Xspares for the nine seeded fixture sizes.", nameof(workload));

            var profile = game.Profile;
            var selected = profile?.SelectedCar;
            RequireScaled(profile != null && profile.cars != null && profile.parts != null && profile.inventory?.market != null && profile.vehicleStock != null,
                "Loaded current-format scaled profile has all typed ownership and market roots.");
            RequireScaled(profile.cars.Count == expectedCars && profile.parts.Count(part => part.location == PartLocation.Inventory) == expectedSpares,
                "Loaded current-format profile matches the requested physical workload / " + workload);
            RequireScaled(profile.vehicleStock.seed == 731942 && profile.inventory.market.seed == 731942 &&
                profile.inventory.market.generation == profile.vehicleStock.generation,
                "Loaded vehicle and parts markets use the exact pinned seed / generation.");
            RequireScaled(selected != null && selected.vehicleId == "city-three" && selected.instanceId == profile.selectedOwnedVehicleId,
                "Loaded fixture selects the exact city-three car before any measured interface action.");
            var carId = selected.instanceId;
            var ownedRefreshBeforeOil = CaptureScaledOwnedRefresh(carId);
            var city = profile.catalog.Spec("city-three");
            double initialOilRoom = city.fluids.oilCapacityLitres - selected.fluids.oilLitres;
            double initialCoolantRoom = city.fluids.coolantCapacityLitres - selected.fluids.coolantLitres;
            RequireScaled(initialOilRoom > .5 && initialCoolantRoom > .5, "Selected city-three has positive partial refill room for oil and coolant.");

            const string brakeDefinitionId = "city-three/Brakes/1";
            const int brakeQuote = 600;
            var brakeDefinition = profile.catalog.Find(brakeDefinitionId);
            RequireScaled(brakeDefinition != null && profile.catalog.Fits(city, brakeDefinition), "The seeded brake product is an authored compatible city-three component.");
            var brakeStock = PartsMarket.Stock(profile, brakeDefinition);
            int brakeSetUnits = PartsMarket.Count(profile, selected, brakeDefinition);
            int brakeAvailable = PartsMarket.Available(profile, brakeDefinition);
            RequireScaled(brakeStock != null && brakeStock.units == 8 && brakeAvailable == 8 && brakeSetUnits == 4,
                "Pinned live brake shelf is exactly four required units and eight available.");
            report.AppendLine("SCALED_REPLAY_BEGIN workload=" + workload + " initialFrame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture));
            report.AppendLine("SCALED_PREFLIGHT PASS cars=" + expectedCars.ToString(CultureInfo.InvariantCulture) +
                " spares=" + expectedSpares.ToString(CultureInfo.InvariantCulture) +
                " selected=" + selected.vehicleId + "/" + carId + " seed=" + profile.vehicleStock.seed.ToString(CultureInfo.InvariantCulture) +
                " oilRoom=" + initialOilRoom.ToString("R", CultureInfo.InvariantCulture) +
                " coolantRoom=" + initialCoolantRoom.ToString("R", CultureInfo.InvariantCulture) +
                " brake=" + brakeDefinitionId + " required=" + brakeSetUnits.ToString(CultureInfo.InvariantCulture) +
                " available=" + brakeAvailable.ToString(CultureInfo.InvariantCulture) + " quote=" + brakeQuote.ToString(CultureInfo.InvariantCulture) +
                " cash=" + profile.cash.ToString(CultureInfo.InvariantCulture));
            scaledSavePhaseCount = 0;

            RequireScaled(shell.Visible && game.ScreenName == "Garage", "Scaled replay starts on the current native Garage route.");
            var garageSelect = BeginScaledSavePhase("garage-select");
            yield return Click(input, "ownedCar:" + carId);
            yield return FinishScaledSavePhase(garageSelect, () => shell.OwnedDetailsOpen && shell.Root.Q("carMaintenance") != null,
                "Real mouse selection opens the exact city-three owned details.");

            var ownedReturn = BeginScaledSavePhase("owned-return");
            yield return Click(input, "ownedBack");
            yield return FinishScaledSavePhase(ownedReturn, () => !shell.OwnedDetailsOpen &&
                shell.Root.Q("ownedCars") != null && shell.Root.Q("ownedCars").resolvedStyle.display != DisplayStyle.None,
                "Real Back control returns from exact-city owned details to the Garage roster.");

            var oilPhase = BeginScaledSavePhase("oil-refill");
            yield return Click(input, "ownedCar:" + carId);
            RequireScaled(shell.OwnedDetailsOpen, "Exact city-three maintenance details are open before native refill interactions.");
            var oilBefore = game.Profile.cars.Single(car => car.instanceId == carId).fluids.oilLitres;
            var coolantBeforeOil = game.Profile.cars.Single(car => car.instanceId == carId).fluids.coolantLitres;
            int oilCashBefore = game.Profile.cash;
            long oilCommitBefore = game.Profile.storageCommit;
            long oilRevisionBefore = game.Profile.revision;
            long oilCompletionBefore = game.ManualRefillCompletion;
            yield return TypedRefillMaintenanceClick(input, "maintenanceOil");
            var oilSlider = shell.Root.Q<Slider>("maintenanceQuantitySlider");
            RequireScaled(shell.ModalOpen && oilSlider != null && oilSlider.highValue > .5f,
                "Native oil top-up opens a live quantity control with remaining capacity.");
            yield return SetSliderByMouse(input, oilSlider, .5f);
            double requestedOil = oilSlider.value;
            RequireScaled(requestedOil > .1 && requestedOil < oilSlider.highValue - .1,
                "Actual mouse slider input selects a partial oil top-up rather than a full-capacity fill.");
            yield return Click(input, "dialogConfirm");
            float oilDeadline = Time.realtimeSinceStartup + 45f;
            while ((game.ManualRefillCompletion == oilCompletionBefore || game.ManualRefillPending ||
                shell.OwnedScopedRefillRefreshCount < ownedRefreshBeforeOil.RefreshCount + 1) && Time.realtimeSinceStartup < oilDeadline) yield return null;
            var oilCar = game.Profile.cars.Single(car => car.instanceId == carId);
            Check(game.ManualRefillCompletion == oilCompletionBefore + 1 && !game.ManualRefillPending && game.ManualRefillLastSucceeded &&
                ReferenceEquals(game.Profile, profile) && game.Profile.storageCommit == oilCommitBefore + 1 &&
                game.Profile.revision == oilRevisionBefore + 1 && game.Profile.cash < oilCashBefore &&
                oilCar.fluids.oilLitres > oilBefore && oilCar.fluids.oilLitres < city.fluids.oilCapacityLitres &&
                oilCar.fluids.coolantLitres == coolantBeforeOil && oilCar.fluids.oilLitres - oilBefore <= requestedOil + .02,
                "Confirmed partial oil top-up publishes one durable result on the same owner and retains coolant and oil headroom.");
            Check(shell.OwnedScopedRefillRefreshCount == ownedRefreshBeforeOil.RefreshCount + 1,
                "Accepted oil refill schedules exactly one scoped owned-roster refresh.");
            Check(ScaledOwnedRefreshPreservesScope(ownedRefreshBeforeOil, carId, true),
                "Oil roster refresh retains unrelated card and entry references while updating the refilled target weight.");
            yield return CloseScaledRefill(input);
            yield return FinishScaledSavePhase(oilPhase, () => !game.ManualRefillPending && game.ManualRefillCompletion > oilCompletionBefore &&
                shell.OwnedDetailsOpen && !shell.ModalOpen,
                "Native oil refill owner publication is complete and Garage details remain responsive.");

            var coolantPhase = BeginScaledSavePhase("coolant-refill");
            var coolantCarBefore = game.Profile.cars.Single(car => car.instanceId == carId);
            var ownedRefreshBeforeCoolant = CaptureScaledOwnedRefresh(carId);
            double oilBeforeCoolant = coolantCarBefore.fluids.oilLitres;
            double coolantBefore = coolantCarBefore.fluids.coolantLitres;
            int coolantCashBefore = game.Profile.cash;
            long coolantCommitBefore = game.Profile.storageCommit;
            long coolantRevisionBefore = game.Profile.revision;
            long coolantCompletionBefore = game.ManualRefillCompletion;
            yield return TypedRefillMaintenanceClick(input, "maintenanceCoolant");
            var coolantSlider = shell.Root.Q<Slider>("maintenanceQuantitySlider");
            RequireScaled(shell.ModalOpen && coolantSlider != null && coolantSlider.highValue > .5f,
                "Native coolant top-up opens a live quantity control with remaining capacity.");
            yield return SetSliderByMouse(input, coolantSlider, .5f);
            double requestedCoolant = coolantSlider.value;
            RequireScaled(requestedCoolant > .1 && requestedCoolant < coolantSlider.highValue - .1,
                "Actual mouse slider input selects a partial coolant top-up rather than a full-capacity fill.");
            yield return Click(input, "dialogConfirm");
            float coolantDeadline = Time.realtimeSinceStartup + 45f;
            while ((game.ManualRefillCompletion == coolantCompletionBefore || game.ManualRefillPending ||
                shell.OwnedScopedRefillRefreshCount < ownedRefreshBeforeCoolant.RefreshCount + 1) && Time.realtimeSinceStartup < coolantDeadline) yield return null;
            var coolantCar = game.Profile.cars.Single(car => car.instanceId == carId);
            Check(game.ManualRefillCompletion == coolantCompletionBefore + 1 && !game.ManualRefillPending && game.ManualRefillLastSucceeded &&
                ReferenceEquals(game.Profile, profile) && game.Profile.storageCommit == coolantCommitBefore + 1 &&
                game.Profile.revision == coolantRevisionBefore + 1 && game.Profile.cash < coolantCashBefore &&
                coolantCar.fluids.coolantLitres > coolantBefore && coolantCar.fluids.coolantLitres < city.fluids.coolantCapacityLitres &&
                coolantCar.fluids.oilLitres == oilBeforeCoolant && coolantCar.fluids.coolantLitres - coolantBefore <= requestedCoolant + .02,
                "Confirmed partial coolant top-up publishes one durable result on the same owner and retains oil and coolant headroom.");
            Check(shell.OwnedScopedRefillRefreshCount == ownedRefreshBeforeCoolant.RefreshCount + 1,
                "Accepted coolant refill schedules exactly one scoped owned-roster refresh.");
            Check(ScaledOwnedRefreshPreservesScope(ownedRefreshBeforeCoolant, carId, true),
                "Coolant roster refresh retains unrelated card and entry references while updating the refilled target weight.");
            yield return CloseScaledRefill(input);
            yield return FinishScaledSavePhase(coolantPhase, () => !game.ManualRefillPending && game.ManualRefillCompletion > coolantCompletionBefore &&
                shell.OwnedDetailsOpen && !shell.ModalOpen,
                "Native coolant refill owner publication is complete and Garage details remain responsive.");
            var buildPhase = BeginScaledSavePhase("build-navigation");
            yield return Click(input, "ownedBack");
            yield return Click(input, "navBuild");
            yield return WaitParts();
            yield return FinishScaledSavePhase(buildPhase, () => game.ScreenName == "Parts" && shell.PartBrowser != null &&
                !shell.PartBrowserPreparationPending && !shell.PartComparisonPending && shell.Root.Q("partsGrid") != null &&
                shell.Root.Q("partsGrid").resolvedStyle.display != DisplayStyle.None,
                "Real Build navigation publishes a ready Shop browser for the 20/5/1-car and spare workload.");

            var inventoryPhase = BeginScaledSavePhase("inventory-transition");
            long listingRunsBefore = VehicleListings.TypedValidationCoreRunsForChecks;
            long listingProofsBefore = VehicleListings.TypedValidationProofHitsForChecks;
            double priceWorkBefore = shell.PartPriceFactoryMilliseconds;
            int priceCallsBefore = shell.PartPriceFactoryCallCount;
            yield return Click(input, "partsSource:Inventory");
            yield return Click(input, "partsTab4");
            yield return WaitParts();
            yield return FinishScaledSavePhase(inventoryPhase, () => game.PartsPage == "Inventory" && shell.PartBrowser != null &&
                !shell.PartBrowserPreparationPending && !shell.PartComparisonPending &&
                shell.Root.Q("partsTab4").ClassListContains("selected") && (expectedSpares == 0
                    ? shell.Root.Q<Label>("partsEmpty").text == "No matching parts" && !shell.Root.Q("partsEmpty").ClassListContains("hidden")
                    : shell.PartBrowserWindowCardCount > 0),
                "Native Inventory source transition completes its exact browser and owned spare listing.");
            Check(profile.parts.Where(part => part.location == PartLocation.Inventory).Select(part => part.instanceId).OrderBy(id => id, StringComparer.Ordinal)
                .SequenceEqual(shell.PartBrowser.Entries.Where(entry => entry.Part?.location == PartLocation.Inventory)
                    .Select(entry => entry.AssetId).OrderBy(id => id, StringComparer.Ordinal)),
                "Native Inventory browser contains the exact archived spare identities.");
            report.AppendLine("SCALED_INVENTORY_PRICES calls=" + (shell.PartPriceFactoryCallCount - priceCallsBefore).ToString(CultureInfo.InvariantCulture) +
                " captureMs=" + (shell.PartPriceFactoryMilliseconds - priceWorkBefore).ToString("F3", CultureInfo.InvariantCulture) +
                " listingCoreRuns=" + (VehicleListings.TypedValidationCoreRunsForChecks - listingRunsBefore).ToString(CultureInfo.InvariantCulture) +
                " listingProofHits=" + (VehicleListings.TypedValidationProofHitsForChecks - listingProofsBefore).ToString(CultureInfo.InvariantCulture));

            var installedPhase = BeginScaledSavePhase("installed-transition");
            yield return Click(input, "partsSource:Installed");
            yield return WaitParts();
            yield return FinishScaledSavePhase(installedPhase, () => game.PartsPage == "Installed" && shell.PartBrowser != null &&
                !shell.PartBrowserPreparationPending && !shell.PartComparisonPending,
                "Native Installed source transition completes for the selected physical city-three build.");

            var shopPhase = BeginScaledSavePhase("shop-return");
            yield return Click(input, "partsSource:Shop");
            yield return Click(input, "partsTab3");
            yield return WaitParts();
            var brakeEntry = shell.PartBrowser?.Entries.FirstOrDefault(entry => entry.Source == "New" && entry.Definition?.id == brakeDefinitionId);
            Check(game.PartsPage == "Shop" && shell.Root.Q<Button>("partsTab3").ClassListContains("selected") && brakeEntry != null &&
                brakeEntry.StockUnits == 8 && brakeEntry.Compatibility == "Compatible" && shell.PartBrowserWindowGeometryCurrentForChecks,
                "Native Shop page publishes the exact eight-stock brake card after source/tab readiness.");
            yield return FinishScaledSavePhase(shopPhase, () => shell.PartBrowserDetailId == null && shell.PartBrowser != null &&
                !shell.PartBrowserPreparationPending && !shell.PartComparisonPending &&
                shell.PartBrowser.Entries.Any(entry => entry.Id == "new:" + brakeDefinitionId && entry.StockUnits == 8),
                "Warm Shop/Brakes browser is ready for the exact seeded full set.");

            var purchasePhase = BeginScaledSavePhase("brake-add-install");
            int statWorkerLaunches = shell.PartDetailStatWorkerLaunchCount;
            yield return ClickPartCard(input, "new:" + brakeDefinitionId);
            Check(shell.PartDetailStatWorkerLaunchCount == statWorkerLaunches + 1 &&
                brakeEntry.TypedStats != null && shell.Root.Q("partQuickStats") != null,
                "The first visible brake detail uses one stat worker and publishes its completed comparison.");
            yield return Click(input, "partAdd");
            RequireScaled(shell.ModalOpen && shell.Root.Q("partPurchaseDestination:Install") != null,
                "Actual brake purchase dialog exposes install destination.");
            yield return PartDialogClick(input, "partPurchaseDestination:Install");
            Check(shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy,
                "Four-unit city-three brake set is enabled for add-and-install at the live quote.");
            yield return Click(input, "dialogAddtocart");
            float cartDeadline = Time.realtimeSinceStartup + 30f;
            while ((shell.ModalOpen || game.CartCount != 1) && Time.realtimeSinceStartup < cartDeadline) yield return null;
            Check(!shell.ModalOpen && game.CartCount == 1 && game.CartLines.Single().definitionId == brakeDefinitionId &&
                game.CartLines.Single().action == CartAction.NewSet && game.CartLines.Single().install && game.CartLines.Single().quantity == 1,
                "Actual purchase-dialog Add to cart stages one complete four-brake add-and-install set without checkout.");
            yield return WaitPartDetail("new:" + brakeDefinitionId);
            yield return FinishScaledSavePhase(purchasePhase, () => !shell.ModalOpen && game.CartCount == 1 &&
                ScaledCartReviewButton() != null,
                "Nonempty brake set is ready to review from its real part detail.");

            var savedDetail = shell.Root.Q("partsDetail");
            var savedPurchase = savedDetail.Q<Button>("partAdd");
            int detailBuilds = shell.PartBrowserBuildCount;
            int detailQueries = shell.PartQueryApplyCount;
            long cartReturnRevision = profile.revision;
            long cartReturnCommit = profile.storageCommit;
            var unchangedCart = CartRowsSnapshot.Capture(game.CartLines);
            var cartPhase = BeginScaledSavePhase("cart-open-ready");
            yield return Click(input, ScaledCartReviewButton());
            Check(shell.CartPageOpen, "Clicking the hit-tested Review cart button opens the native Cart.");
            Check(!savedPurchase.enabledInHierarchy, "The suspended detail purchase is disabled while Cart is visible.");
            yield return WaitForScaledCartPreview(brakeDefinitionId, brakeQuote);
            yield return FinishScaledSavePhase(cartPhase, () => shell.CartPageOpen && game.CartCount == 1 &&
                shell.Root.Q("cartPreviewPending") == null && shell.Root.Q<NativeDynoPlot>("cartDyno") != null &&
                shell.Root.Q<Button>("cartCheckout").enabledInHierarchy && shell.Root.Q<Label>("cartTotal").text == DisplayUnits.Money(brakeQuote),
                "Actual native Cart opens with a complete physical preview, current checkout, and exact displayed $600 total.");
            string firstCartAmount = shell.Root.Q<Label>("cartTotal").text;
            int memoHitsBeforeWarmOpen = shell.CartInspectionMemoHits;

            var warmCartPhase = BeginScaledSavePhase("cart-warm-reopen");
            yield return Click(input, "cartBack");
            RequireScaled(!shell.CartPageOpen && game.CartCount == 1, "Cart Back returns to the same shop detail without clearing its staged line.");
            yield return WaitPartDetail("new:" + brakeDefinitionId);
            Check(ReferenceEquals(savedDetail, shell.Root.Q("partsDetail")) && savedPurchase.enabledInHierarchy &&
                shell.PartBrowserBuildCount == detailBuilds && shell.PartQueryApplyCount == detailQueries &&
                profile.revision == cartReturnRevision && profile.storageCommit == cartReturnCommit && unchangedCart.MatchesRows(game.CartLines),
                "Returning through an unchanged Cart reuses the exact detail and keeps the save and cart intact.");
            yield return WaitPurchaseState(() => ScaledCartReviewButton() != null, "Refreshed detail exposes the hit-testable Review cart action.");
            yield return Click(input, ScaledCartReviewButton());
            Check(shell.CartPageOpen, "Clicking Review cart again reopens the native Cart.");
            yield return WaitForScaledCartPreview(brakeDefinitionId, brakeQuote);
            Check(shell.Root.Q<Label>("cartTotal").text == firstCartAmount && game.CartCount == 1 &&
                game.CartLines.Single().definitionId == brakeDefinitionId && game.CartLines.Single().install,
                "Warm Cart reopen preserves the same installed brake quantity and displayed amount.");
            yield return FinishScaledSavePhase(warmCartPhase, () => shell.CartPageOpen && shell.Root.Q("cartPreviewPending") == null &&
                shell.Root.Q<NativeDynoPlot>("cartDyno") != null && shell.Root.Q<Label>("cartTotal").text == firstCartAmount,
                "Warm Cart reopen reaches its complete same-amount physical preview.");
            report.AppendLine("SCALED_CART_MEMO priorHits=" + memoHitsBeforeWarmOpen.ToString(CultureInfo.InvariantCulture) +
                " currentHits=" + shell.CartInspectionMemoHits.ToString(CultureInfo.InvariantCulture));

            var buildReturn = BeginScaledSavePhase("cart-return");
            yield return Click(input, "cartBack");
            yield return WaitPartDetail("new:" + brakeDefinitionId);
            Check(ReferenceEquals(savedDetail, shell.Root.Q("partsDetail")) && shell.PartBrowserBuildCount == detailBuilds &&
                shell.PartQueryApplyCount == detailQueries,
                "A further unchanged Cart return still reuses the accepted detail and browser.");
            yield return FinishScaledSavePhase(buildReturn, () => shell.Visible && game.ScreenName == "Parts" &&
                !shell.CartPageOpen && game.CartCount == 1 && shell.PartBrowserDetailCurrent,
                "Cart Back restores the same native part detail and staged purchase.");

            var changedReturn = BeginScaledSavePhase("cart-return-after-edit");
            yield return Click(input, ScaledCartReviewButton());
            Check(shell.CartPageOpen, "The real Review cart action reopens Cart for the stale detail control.");
            var existingLine = game.CartLines.Single();
            var fluids = profile.SelectedCar.fluids;
            double previousOilCondition = fluids.oilCondition;
            try
            {
                // Change an ordered cart input without changing either save version.
                existingLine.install = false;
                Check(profile.revision == cartReturnRevision && profile.storageCommit == cartReturnCommit &&
                    !unchangedCart.MatchesRows(game.CartLines), "The stale-cart control changes the plan at the same save revision.");
                yield return Click(input, "cartBack");
                Check(savedDetail.ClassListContains("hidden") && !savedPurchase.enabledInHierarchy,
                    "A failed restore keeps the retired detail and purchase hidden while replacement data is prepared.");
                yield return WaitPartDetail("new:" + brakeDefinitionId);
                Check(!ReferenceEquals(savedDetail, shell.Root.Q("partsDetail")) && savedDetail.panel == null &&
                    shell.PartBrowserBuildCount == detailBuilds + 1 &&
                    shell.Root.Q<Label>("partQueued").text.Contains("Keep in") && !existingLine.install,
                    "A same-revision cart edit discards the retired detail and publishes the changed destination after one rebuild.");
                yield return FinishScaledSavePhase(changedReturn, () => shell.PartBrowserDetailCurrent && !shell.CartPageOpen,
                    "A new accepted detail is ready after the cart edit.");

                var conditionReturn = BeginScaledSavePhase("cart-return-after-condition-change");
                var detailBeforeCondition = shell.Root.Q("partsDetail");
                yield return Click(input, ScaledCartReviewButton());
                Check(shell.CartPageOpen, "Review cart reopens the Cart for the full typed freshness check.");
                // Preserve the references, counts, cart rows and save stamps used by the idle check.
                fluids.oilCondition = previousOilCondition == .5 ? .4 : .5;
                Check(profile.revision == cartReturnRevision && profile.storageCommit == cartReturnCommit &&
                    ReferenceEquals(profile.SelectedCar.fluids, fluids), "The freshness control changes only the live condition value.");
                yield return Click(input, "cartBack");
                Check(detailBeforeCondition.ClassListContains("hidden"), "The full typed check rejects stale condition data before revealing the page.");
                yield return WaitPartDetail("new:" + brakeDefinitionId);
                Check(!ReferenceEquals(detailBeforeCondition, shell.Root.Q("partsDetail")) &&
                    shell.PartBrowserBuildCount == detailBuilds + 2,
                    "Same-revision condition changes force one fresh detail even with identical owner and cart references.");
                yield return FinishScaledSavePhase(conditionReturn, () => shell.PartBrowserDetailCurrent && !shell.CartPageOpen,
                    "The detail is ready again after the typed condition check.");
            }
            finally
            {
                existingLine.install = true;
                fluids.oilCondition = previousOilCondition;
            }

            var garageReturn = BeginScaledSavePhase("garage-return");
            yield return Click(input, "navGarage");
            yield return FinishScaledSavePhase(garageReturn, () => shell.Visible && game.ScreenName == "Garage" &&
                !shell.OwnedDetailsOpen && shell.Root.Q("ownedCar:" + carId) != null,
                "Garage navigation restores the native roster with the selected car.");

            var finalOilPhase = BeginScaledSavePhase("oil-finish-fill");
            var beforeFinalRefresh = CaptureScaledOwnedRefresh(carId);
            double priorOil = game.Profile.SelectedCar.fluids.oilLitres;
            double priorCoolant = game.Profile.SelectedCar.fluids.coolantLitres;
            int priorCash = game.Profile.cash;
            long priorCommit = game.Profile.storageCommit;
            long priorRevision = game.Profile.revision;
            long priorCompletion = game.ManualRefillCompletion;
            yield return Click(input, "ownedCar:" + carId);
            yield return TypedRefillMaintenanceClick(input, "maintenanceOil");
            var finalSlider = shell.Root.Q<Slider>("maintenanceQuantitySlider");
            RequireScaled(shell.ModalOpen && finalSlider != null && finalSlider.highValue > .1f,
                "The second native oil service opens with the remaining capacity.");
            RequireScaled(Math.Abs(finalSlider.value - finalSlider.highValue) <= .01f,
                "The quantity field defaults to a full top-up.");
            yield return Click(input, "dialogConfirm");
            float finalOilDeadline = Time.realtimeSinceStartup + 30f;
            while ((game.ManualRefillCompletion == priorCompletion || game.ManualRefillPending ||
                shell.OwnedScopedRefillRefreshCount < beforeFinalRefresh.RefreshCount + 1) &&
                Time.realtimeSinceStartup < finalOilDeadline) yield return null;
            var refilled = game.Profile.SelectedCar;
            Check(game.ManualRefillCompletion == priorCompletion + 1 && !game.ManualRefillPending && game.ManualRefillLastSucceeded &&
                ReferenceEquals(game.Profile, profile) && game.Profile.storageCommit == priorCommit + 1 &&
                game.Profile.revision == priorRevision + 1 && game.Profile.cash < priorCash &&
                refilled.instanceId == carId && refilled.fluids.oilLitres > priorOil &&
                Math.Abs(refilled.fluids.oilLitres - city.fluids.oilCapacityLitres) <= .02 &&
                refilled.fluids.coolantLitres == priorCoolant,
                "The second native oil top-up commits once, fills remaining capacity, and preserves coolant.");
            Check(ScaledOwnedRefreshPreservesScope(beforeFinalRefresh, carId, true),
                "The third refill keeps the scoped roster update and leaves other cars intact.");
            yield return CloseScaledRefill(input);
            yield return FinishScaledSavePhase(finalOilPhase, () => !game.ManualRefillPending && !shell.ModalOpen && shell.OwnedDetailsOpen,
                "The native Garage detail remains responsive after the final oil refill.");

            var rosterPhase = BeginScaledSavePhase("owned-return-after-refill");
            yield return Click(input, "ownedBack");
            yield return FinishScaledSavePhase(rosterPhase, () => shell.Visible && game.ScreenName == "Garage" &&
                !shell.OwnedDetailsOpen && game.Profile.SelectedCar.instanceId == carId &&
                shell.OwnedScopedRefillRefreshCount == beforeFinalRefresh.RefreshCount + 1 &&
                shell.HasPublishedRefillRatingForChecks(carId, refilled.fluids.oilLitres, refilled.fluids.coolantLitres),
                "The native roster shows the same owned car and its rating after the final refill.");

            // Let the final phase remain active for two more probe samples before the runner exits.
            yield return null;
            yield return null;
            RequireScaled(scaledSavePhaseCount == 17, "All 17 named native interaction phases published timeline bounds.");
            report.AppendLine("SCALED_REPLAY_COMPLETE workload=" + workload + " phaseCount=" + scaledSavePhaseCount.ToString(CultureInfo.InvariantCulture) +
                " finalFrame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture));
        }

        void RequireScaled(bool ok, string label) => Check(ok, label);

        sealed class ScaledOwnedRefreshSnapshot
        {
            internal int RefreshCount;
            internal int GridBuildCount;
            internal string TargetId;
            internal Dictionary<string, VisualElement> Cards = new Dictionary<string, VisualElement>();
            internal Dictionary<string, OwnedCarEntry> Entries = new Dictionary<string, OwnedCarEntry>();
            internal double? TargetWeight;
        }

        ScaledOwnedRefreshSnapshot CaptureScaledOwnedRefresh(string targetId)
        {
            var snapshot = new ScaledOwnedRefreshSnapshot { RefreshCount = shell.OwnedScopedRefillRefreshCount,
                GridBuildCount = shell.OwnedGridBuildCount, TargetId = targetId };
            foreach (var entry in shell.OwnedEntries) {
                snapshot.Entries[entry.Id] = entry;
                var card = shell.Root.Q("ownedCar:" + entry.Id);
                if (card != null) snapshot.Cards[entry.Id] = card;
                if (entry.Id == targetId) snapshot.TargetWeight = entry.Weight;
            }
            return snapshot;
        }

        bool ScaledOwnedRefreshPreservesScope(ScaledOwnedRefreshSnapshot before, string targetId, bool requireTargetWeightChange)
        {
            var current = shell.OwnedEntries.ToDictionary(entry => entry.Id, entry => entry);
            if (!current.ContainsKey(targetId) || !before.Entries.ContainsKey(targetId)) return false;
            if (shell.OwnedGridBuildCount != before.GridBuildCount) return false;
            if (requireTargetWeightChange && (!before.TargetWeight.HasValue ||
                !current[targetId].Weight.HasValue || current[targetId].Weight.Value <= before.TargetWeight.Value)) return false;
            foreach (var pair in before.Entries) {
                if (pair.Key == targetId) continue;
                if (!current.TryGetValue(pair.Key, out var entry) || !ReferenceEquals(pair.Value, entry)) return false;
                var card = shell.Root.Q("ownedCar:" + pair.Key);
                if (!before.Cards.TryGetValue(pair.Key, out var priorCard) || !ReferenceEquals(priorCard, card)) return false;
            }
            return true;
        }

        IEnumerator CloseScaledRefill(WindowsKeyboardProbe input)
        {
            Check(!shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy && TypedRefillActionCaptionVisible("dialogConfirm", "Complete"),
                "The durable refill result is visible in the completed dialog before it is closed.");
            yield return Click(input, "dialogCancel");
        }

        Button ScaledCartReviewButton()
        {
            var review = shell.Root.Q("partCartReview");
            var button = review?.Q<Button>("partReviewCart");
            if (!shell.PartBrowserDetailCurrent || button == null || !button.enabledInHierarchy || review.ClassListContains("hidden"))
                return null;
            var bounds = button.worldBound;
            var target = button.panel?.Pick(bounds.center);
            return bounds.width > 0 && bounds.height > 0 && target != null && (target == button || button.Contains(target)) ? button : null;
        }

        IEnumerator WaitForScaledCartPreview(string definitionId, int amount)
        {
            float deadline = Time.realtimeSinceStartup + 60f;
            bool Ready() => shell.CartPageOpen && game.CartCount == 1 &&
                game.CartLines.Single().definitionId == definitionId && game.CartLines.Single().install &&
                shell.Root.Q("cartPreviewPending") == null && shell.Root.Q<NativeDynoPlot>("cartDyno") != null &&
                shell.Root.Q<Label>("cartTotal")?.text == DisplayUnits.Money(amount);
            while (!Ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Check(Ready(), "Cart preview reaches exact physical readiness and amount: " + definitionId + " / " + amount +
                " / open=" + shell.CartPageOpen + " pending=" + (shell.Root.Q("cartPreviewPending") != null) +
                " plot=" + (shell.Root.Q<NativeDynoPlot>("cartDyno") != null) + " total=" + shell.Root.Q<Label>("cartTotal")?.text +
                " error=" + shell.Root.Q<Label>("cartError")?.text);
        }
#endif
    }
}
