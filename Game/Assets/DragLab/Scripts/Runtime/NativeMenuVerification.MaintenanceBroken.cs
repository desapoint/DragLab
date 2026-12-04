using System;
using System.Collections;
using System.Linq;
using System.IO;
using System.Threading;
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
        IEnumerator MaintenanceBrokenSchema4Checks(WindowsKeyboardProbe input)
        {
            if (!game.UsesTypedNativeCheckout)
                throw new InvalidOperationException("S08a Replace broken requires the selected schema-4 save.");
            var profile = game.Profile;
            var car = profile.SelectedCar;
            if (car == null) throw new InvalidOperationException("S08a requires an actual selected owned car.");
            string carId = car.instanceId;
            var brake = profile.parts.Single(part => part.instanceId == car.installed.slots
                .Single(slot => slot.slot == PartCategory.Brakes.ToString()).partInstanceId);
            var pistons = profile.parts.Single(part => part.instanceId == car.installed.slots
                .Single(slot => slot.slot == PartCategory.Pistons.ToString()).partInstanceId);
            var faultyMember = pistons.condition.elements.FirstOrDefault();
            if (faultyMember == null) throw new InvalidOperationException("S08a requires an authored piston member on the actual selected car.");

            string brakeId = brake.instanceId;
            string pistonId = pistons.instanceId;
            string memberId = faultyMember.id;
            var adjacentMember = pistons.condition.elements.FirstOrDefault(member => member.id != memberId);
            if (adjacentMember == null) throw new InvalidOperationException("S08a requires an adjacent piston member to verify unchanged condition.");
            string adjacentId = adjacentMember.id;
            float adjacentHealth = adjacentMember.health;
            ElementFault adjacentFault = adjacentMember.fault;
            float adjacentSeverity = adjacentMember.severity;
            faultyMember.health = .73f;
            faultyMember.fault = ElementFault.Disabled;
            faultyMember.severity = .4f;
            EngineElementService.RefreshAggregate(pistons.condition);
            brake.condition.failed = true;
            brake.condition.failureReason = "S08a actual-player replacement fixture";
            int cashBefore = Math.Max(profile.cash, 100000);
            profile.cash = cashBefore;

            foreach (var stock in profile.inventory.market.parts) stock.units = 0;
            var brakeStock = profile.inventory.market.parts.Single(stock => stock.definitions.Contains(brake.definitionId));
            var pistonStock = profile.inventory.market.parts.Single(stock => stock.definitions.Contains(pistons.definitionId));
            int brakeStockOrder = profile.inventory.market.parts.IndexOf(brakeStock);
            int pistonStockOrder = profile.inventory.market.parts.IndexOf(pistonStock);
            if (brakeStock.definitions.Count < 2)
                throw new InvalidOperationException("S08a requires an equivalent authored brake product alias.");
            brakeStock.definitions.Remove(brake.definitionId);
            profile.inventory.market.index = null;
            brakeStock.units = 2;
            brakeStock.initialUnits = Math.Max(brakeStock.initialUnits, brakeStock.units);
            brakeStock.discovered = true;
            pistonStock.units = 1;
            pistonStock.initialUnits = Math.Max(pistonStock.initialUnits, pistonStock.units);
            pistonStock.discovered = true;
            var retiredParts = new[] { profile.inventory.dealer.First(row => row.IsPart), profile.inventory.dealer.First(row => row.IsUnit) };
            var retiredIds = retiredParts.Select(row => row.Id).ToArray();
            var survivingDealerIds = profile.inventory.dealer.Select(row => row.Id).Except(retiredIds, StringComparer.Ordinal).ToArray();
            CartReservations.Capture(profile, carId, retiredParts.Select(row => new PartCartLine
            { action = CartAction.BuyUsed, definitionId = row.DefinitionId, assetId = row.Id }));
            profile.inventory.cart.generation = profile.inventory.market.generation - 1;
            profile.revision++;
            Check(ProfileStore.TrySave(profile), "Actual selected-car broken components and partial supply are saved to the current schema-4 owner.");

            var setup = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
            var durableSetup = setup.LoadedProfile;
            var savedBrake = durableSetup.parts.Single(part => part.instanceId == brakeId);
            var savedMember = durableSetup.parts.Single(part => part.instanceId == pistonId).condition.elements.Single(member => member.id == memberId);
            Check(durableSetup.SelectedCar.instanceId == carId && savedBrake.condition.failed &&
                  savedBrake.condition.failureReason == brake.condition.failureReason && savedMember.health == .73f &&
                  savedMember.fault == ElementFault.Disabled && savedMember.severity == .4f &&
                  durableSetup.inventory.market.parts[brakeStockOrder].units == 2 &&
                  !durableSetup.inventory.market.parts[brakeStockOrder].definitions.Contains(brake.definitionId) &&
                  durableSetup.inventory.market.parts[pistonStockOrder].units == 1,
                "Strict schema-4 reopen preserves the failures and partial stock, including brakes stocked through an equivalent product alias.");
            var oldHoldRows = CartRowsSnapshot.Capture(durableSetup.inventory.cart.lines);
            Check(durableSetup.inventory.cart.generation < durableSetup.inventory.market.generation &&
                  retiredIds.All(id => durableSetup.inventory.dealer.Any(row => row.Id == id)),
                "Fixture has a durable old-generation cart with a dealer part and a loose unit.");
            game.PrepareNativeCart();
            game.ClearNativeCart();
            Check(profile.inventory.cart == null && profile.inventory.dealer.Select(row => row.Id).SequenceEqual(survivingDealerIds),
                "Ordinary cart clearing removes only the obsolete dealer rows from the live draft before the next save.");

            var candidateTargets = MaintenanceReplacements.Candidates(profile, carId, true);
            string memberKey = pistonId + "/" + memberId;
            Check(candidateTargets.Any(target => target.key == brakeId) && candidateTargets.Any(target => target.key == memberKey),
                "Broken-only planner targets the real failed brake set and exact faulted piston member.");
            long commitBeforeStage = setup.Commit;
            InterfaceComparison.SetReplacement("Garage", true);
            game.QueueNativeNavigation("Garage");
            shell.Refresh();
            yield return new WaitForSecondsRealtime(.25f);
            shell.InvalidateOwnedGrid();
            shell.Refresh();
            if (!shell.OwnedDetailsOpen) yield return Click(input, "ownedCar:" + carId);
            IEnumerator DeselectUnrelatedTargets()
            {
                var scroll = shell.Root.Q<ScrollView>("modalContent");
                foreach (var toggle in shell.Root.Query<Toggle>().ToList().Where(toggle => toggle.name.StartsWith("maintenanceTarget:") &&
                             toggle.name != "maintenanceTarget:" + brakeId && toggle.name != "maintenanceTarget:" + memberKey).ToArray())
                {
                    scroll.ScrollTo(toggle);
                    yield return new WaitForSecondsRealtime(.12f);
                    yield return Click(input, toggle);
                }
            }
            yield return MaintenanceClick(input, "maintenanceReplaceBroken");
            var targetScroll = shell.Root.Q<ScrollView>("modalContent");
            yield return DeselectUnrelatedTargets();
            Check(shell.Root.Q("tuneRange:maintenanceThreshold") == null &&
                  shell.Root.Q<Toggle>("maintenanceTarget:" + brakeId)?.value == true &&
                  shell.Root.Q<Toggle>("maintenanceTarget:" + memberKey)?.value == true &&
                  shell.Root.Query<Toggle>().ToList().Where(toggle => toggle.name.StartsWith("maintenanceTarget:")).
                      All(toggle => toggle.value == (toggle.name == "maintenanceTarget:" + brakeId || toggle.name == "maintenanceTarget:" + memberKey)),
                "Replace broken opens with the exact failed set and faulted member selected, without a threshold control.");
            foreach (string key in new[] { brakeId, memberKey })
            {
                var toggle = shell.Root.Q<Toggle>("maintenanceTarget:" + key);
                targetScroll.ScrollTo(toggle);
                yield return new WaitForSecondsRealtime(.12f);
                yield return Click(input, toggle);
            }
            Check(shell.Root.Q<Label>("maintenanceReplacementSummary").text.StartsWith("0 units") &&
                  shell.Root.Q<Label>("maintenanceReplacementCost").text.Contains(DisplayUnits.Money(0)) &&
                  string.IsNullOrEmpty(shell.Root.Q<Label>("maintenanceReplacementError").text) &&
                  !shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                "Empty broken selection shows zero units and cost without an error and cannot be added to cart.");
            foreach (string key in new[] { brakeId, memberKey })
            {
                var toggle = shell.Root.Q<Toggle>("maintenanceTarget:" + key);
                targetScroll.ScrollTo(toggle);
                yield return new WaitForSecondsRealtime(.12f);
                yield return Click(input, toggle);
            }
            Check(shell.Root.Q<Toggle>("maintenanceTarget:" + brakeId).value &&
                  shell.Root.Q<Toggle>("maintenanceTarget:" + memberKey).value &&
                  shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                "Restoring the two exact broken targets re-enables the reviewed basket.");
            var preview = game.PreviewNativeReplacements(carId, MaintenanceReplacements.Preview(profile, carId, true, 15,
                new[] { brakeId, memberKey }));
            string supply = shell.Root.Q<Label>("maintenanceSupply:" + brakeId)?.text;
            string pistonSupply = shell.Root.Q<Label>("maintenanceSupply:" + pistonId)?.text;
            string displayedFee = shell.Root.Q<Label>("maintenanceReplacementDelivery")?.text;
            Check(supply == "Express · 2/4" && pistonSupply == "In stock · 1" &&
                  preview.localUnits == 3 && preview.expressUnits == 2 &&
                  preview.deliveryFee > 0 && displayedFee != null && displayedFee.Contains("Fee") &&
                  shell.Root.Q<Label>("maintenanceReplacementCost").text.Contains(DisplayUnits.Money(preview.cost)),
                "Native replacement review captures two local and two express brakes, one stocked piston and the express fee in its total.");

            var reviewedRows = CartRowsSnapshot.Capture(preview.lines);
            bool MatchesReviewedHold(PlayerProfile owner)
                => CartReservations.Active(owner) && owner.inventory.cart.carId == carId &&
                   reviewedRows.RawEquals(CartRowsSnapshot.Capture(owner.inventory.cart.lines)) &&
                   owner.inventory.cart.supply.Count == 2 &&
                   owner.inventory.cart.supply.Any(row => row.definitionId == brake.definitionId && row.units == 2 &&
                       row.generation == owner.inventory.market.generation) &&
                   owner.inventory.cart.supply.Any(row => row.definitionId == pistons.definitionId && row.units == 1 &&
                       row.generation == owner.inventory.market.generation);

            string[] ReadMaintenanceHoldHeaderClock()
            {
                using (var db = new SqliteNative(ProfileStore.FilePath, true, create: false))
                {
                    var rows = db.Query("SELECT cash,last_economy_utc_ticks,revision,(SELECT value FROM state_meta WHERE name='commit_id')," +
                        "(SELECT COUNT(*) FROM parts_cart_hold WHERE singleton=1),(SELECT COUNT(*) FROM parts_cart_lines) " +
                        "FROM profile_economy WHERE singleton=1");
                    if (rows.Count != 1) throw new InvalidOperationException("S08a read-only cart-hold probe could not read the selected owner.");
                    return rows[0];
                }
            }

            int liveCashBeforeHold = profile.cash;
            long liveClockBeforeHold = profile.lastEconomyUtcTicks;
            var noHoldRows = CartRowsSnapshot.Capture(game.CartLines);
            bool ExactUnchangedOwner(PlayerProfile owner, bool durable = false)
            {
                var savedBrakeNow = owner.parts.Single(part => part.instanceId == brakeId);
                var savedPistonsNow = owner.parts.Single(part => part.instanceId == pistonId);
                var savedMemberNow = savedPistonsNow.condition.elements.Single(member => member.id == memberId);
                var savedAdjacentNow = savedPistonsNow.condition.elements.Single(member => member.id == adjacentId);
                bool preservedCart = durable
                    ? CartReservations.Active(owner) && oldHoldRows.MatchesRows(owner.inventory.cart.lines) &&
                        retiredIds.All(id => owner.inventory.dealer.Any(row => row.Id == id))
                    : owner.inventory.cart == null && owner.inventory.dealer.Select(row => row.Id).SequenceEqual(survivingDealerIds);
                return owner.cash == liveCashBeforeHold && owner.lastEconomyUtcTicks == liveClockBeforeHold && preservedCart &&
                       savedBrakeNow.condition.failed && savedBrakeNow.condition.failureReason == brake.condition.failureReason &&
                       savedBrakeNow.location == PartLocation.Vehicle &&
                       savedMemberNow.health == .73f && savedMemberNow.fault == ElementFault.Disabled && savedMemberNow.severity == .4f &&
                       savedAdjacentNow.health == adjacentHealth && savedAdjacentNow.fault == adjacentFault && savedAdjacentNow.severity == adjacentSeverity;
            }
            var oldFailure = SqliteStateStore.FailureInjection;
            int beforeHoldFaults = 0, afterHoldFaults = 0;
            var beforeHoldEntered = new ManualResetEventSlim(false);
            var releaseBeforeHold = new ManualResetEventSlim(false);
            SqliteStateLoadResult staged = null;
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "cart-hold:before-commit" && Interlocked.Increment(ref beforeHoldFaults) == 1)
                    {
                        beforeHoldEntered.Set();
                        if (!releaseBeforeHold.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("S08a held cart-reservation pre-commit gate expired.");
                        throw new IOException("S08a injected definite pre-commit cart-reservation failure.");
                    }
                };
                yield return Click(input, "dialogConfirm");
                float holdUntil = Time.realtimeSinceStartup + 10f;
                while (!beforeHoldEntered.IsSet && Time.realtimeSinceStartup < holdUntil)
                    yield return new WaitForSecondsRealtime(.1f);
                Check(beforeHoldEntered.IsSet && game.MaintenanceReservationState.ToString() == "Pending" &&
                      game.MaintenanceReservationBlocksMutation &&
                      shell.ModalOpen && shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy == false &&
                      shell.Root.Q<Button>("dialogCancel").enabledInHierarchy == false &&
                      shell.Root.Q<Button>("modalClose").enabledInHierarchy == false &&
                      (game.MaintenanceReservationStatus == null || !game.MaintenanceReservationStatus.Contains("success", StringComparison.OrdinalIgnoreCase)),
                    "Held real cart-reservation write remains pending with modal actions blocked and no false success shown.");
                game.ClearNativeCart();
                input.Key(0x1B, true); yield return null; input.Key(0x1B, false);
                yield return new WaitForSecondsRealtime(.15f);
                var durableWhileHeld = ReadMaintenanceHoldHeaderClock();
                for (int frame = 0; frame < 4; frame++) yield return null;
                Check(game.MaintenanceReservationState.ToString() == "Pending" && ExactUnchangedOwner(game.Profile) &&
                      noHoldRows.RawEquals(CartRowsSnapshot.Capture(game.CartLines)) &&
                      durableWhileHeld[0] == liveCashBeforeHold.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                      durableWhileHeld[1] == liveClockBeforeHold.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                      durableWhileHeld[3] == commitBeforeStage.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                      durableWhileHeld[4] == "1" && durableWhileHeld[5] == "2" && shell.ModalOpen,
                    "Escape and programmatic cart clear stay fenced while several rendered frames preserve live owner and read-only durable clock/hold state.");
                releaseBeforeHold.Set();
                holdUntil = Time.realtimeSinceStartup + 15f;
                while (game.MaintenanceReservationState.ToString() != "Failed" && Time.realtimeSinceStartup < holdUntil)
                    yield return new WaitForSecondsRealtime(.1f);
                SqliteStateStore.FailureInjection = oldFailure;
                var failedHold = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
                Check(beforeHoldFaults == 1 && game.MaintenanceReservationState.ToString() == "Failed" &&
                      ExactUnchangedOwner(game.Profile) && noHoldRows.RawEquals(CartRowsSnapshot.Capture(game.CartLines)) &&
                      ExactUnchangedOwner(failedHold.LoadedProfile, durable:true) &&
                      failedHold.Commit == commitBeforeStage,
                    "Injected pre-commit failure rolls back without changing either hold owner, cash, faulted parts, clock or commit.");

                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "cart-hold:after-commit" && Interlocked.Increment(ref afterHoldFaults) == 1)
                        throw new IOException("S08a injected lost post-commit cart-reservation acknowledgement.");
                };
                yield return Click(input, "dialogConfirm");
                holdUntil = Time.realtimeSinceStartup + 15f;
                while (game.MaintenanceReservationState.ToString() != "CheckSave" && Time.realtimeSinceStartup < holdUntil)
                    yield return new WaitForSecondsRealtime(.1f);
                var committedHold = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
                Check(afterHoldFaults == 1 && game.MaintenanceReservationState.ToString() == "CheckSave" &&
                      game.Profile == profile && game.Profile.parts.Single(part => part.instanceId == brakeId) == brake &&
                      game.Profile.parts.Single(part => part.instanceId == pistonId) == pistons &&
                      ExactUnchangedOwner(game.Profile) && committedHold.Commit == commitBeforeStage + 1 &&
                      MatchesReviewedHold(committedHold.LoadedProfile) && committedHold.LoadedProfile.cash == liveCashBeforeHold &&
                      committedHold.LoadedProfile.lastEconomyUtcTicks == liveClockBeforeHold,
                    "Lost post-commit acknowledgement enters CheckSave with one exact durable hold and no speculative live publication.");
                int checkFaults = 0;
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "cart-hold:reconcile" && Interlocked.Increment(ref checkFaults) == 1)
                        throw new IOException("S08a injected temporary failure while checking the save.");
                };
                yield return Click(input, "maintenanceCheckSave");
                holdUntil = Time.realtimeSinceStartup + 15f;
                while ((checkFaults == 0 || game.MaintenanceReservationState != NativeMaintenanceReservationState.CheckSave) &&
                       Time.realtimeSinceStartup < holdUntil) yield return null;
                Check(checkFaults == 1 && game.MaintenanceReservationState == NativeMaintenanceReservationState.CheckSave &&
                      ExactUnchangedOwner(game.Profile) && shell.Root.Q<Button>("maintenanceCheckSave").enabledInHierarchy,
                    "An interrupted save check retains the committed hold proof for a second check.");
                SqliteStateStore.FailureInjection = oldFailure;
                yield return Click(input, "maintenanceCheckSave");
                holdUntil = Time.realtimeSinceStartup + 15f;
                while (game.MaintenanceReservationState.ToString() != "Succeeded" && Time.realtimeSinceStartup < holdUntil)
                    yield return new WaitForSecondsRealtime(.1f);
                staged = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
                Check(game.MaintenanceReservationState.ToString() == "Succeeded" && game.Profile == profile &&
                      game.Profile.SelectedCar == car &&
                      game.Profile.parts.Single(part => part.instanceId == brakeId) == brake &&
                      game.Profile.parts.Single(part => part.instanceId == pistonId) == pistons &&
                      pistons.condition.elements.Single(member => member.id == memberId) == faultyMember &&
                      MatchesReviewedHold(game.Profile) && staged.Commit == commitBeforeStage + 1 && MatchesReviewedHold(staged.LoadedProfile),
                    "Check save publishes the retained owner and exact held rows once while preserving profile and component references.");
            }
            finally
            {
                SqliteStateStore.FailureInjection = oldFailure;
                releaseBeforeHold.Set();
                if (!game.MaintenanceReservationBlocksMutation)
                {
                    beforeHoldEntered.Dispose();
                    releaseBeforeHold.Dispose();
                }
            }
            var stagedOwner = staged.LoadedProfile;
            var stagedBrake = stagedOwner.parts.Single(part => part.instanceId == brakeId);
            var stagedMember = stagedOwner.parts.Single(part => part.instanceId == pistonId).condition.elements.Single(member => member.id == memberId);
            Check(staged.Commit == commitBeforeStage + 1 && stagedOwner.cash == cashBefore && stagedBrake.condition.failed &&
                  stagedMember.fault == ElementFault.Disabled && stagedMember.health == .73f &&
                  MatchesReviewedHold(stagedOwner) &&
                  stagedOwner.parts.Single(part => part.instanceId == brakeId).location == PartLocation.Vehicle,
                "Selected-save stage reopens once while retaining cash, installed references and exact faulty original components.");
            Check(stagedOwner.inventory.dealer.Select(row => row.Id).SequenceEqual(survivingDealerIds) &&
                  stagedOwner.inventory.market.parts[brakeStockOrder].units == 2 &&
                  stagedOwner.inventory.market.parts[pistonStockOrder].units == 1,
                "Staging closes both obsolete durable dealer records and leaves unrelated listings and physical shelf quantities intact.");

            int expiresRun = stagedOwner.inventory.cart.expiresRun;
            yield return MaintenanceClick(input, "maintenanceReplaceBroken");
            yield return DeselectUnrelatedTargets();
            yield return Click(input, "dialogConfirm");
            float repeatUntil = Time.realtimeSinceStartup + 15f;
            while (game.MaintenanceReservationState != NativeMaintenanceReservationState.Succeeded &&
                   Time.realtimeSinceStartup < repeatUntil) yield return null;
            var repeated = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
            Check(game.MaintenanceReservationState == NativeMaintenanceReservationState.Succeeded && !shell.ModalOpen &&
                  game.Profile == profile && repeated.Commit == staged.Commit && repeated.LoadedProfile.revision == stagedOwner.revision &&
                  MatchesReviewedHold(repeated.LoadedProfile) && repeated.LoadedProfile.inventory.cart.expiresRun == expiresRun,
                "Adding the identical selection again keeps the exact hold, expiry and owner clocks without a second commit.");

            yield return MaintenanceClick(input, "maintenanceCart");
            yield return new WaitForSecondsRealtime(.3f);
            Check(shell.CartPageOpen && game.Profile.SelectedCar.instanceId == carId,
                "View cart opens the shared Parts checkout for the serviced car.");
            yield return Click(input, "cartCheckout");
            var canceledQuote = NativeDisplayedCheckoutQuote();
            if (canceledQuote == null) throw new InvalidOperationException("S08a checkout did not produce a typed quote.");
            Check(canceledQuote.DeliveryFee == preview.deliveryFee && canceledQuote.DeliveryFee > 0 &&
                  canceledQuote.Terms.NetTotal == preview.cost,
                "Typed checkout quote retains the exact captured express fee and delivered total.");
            yield return Click(input, "dialogCancel");
            Check(game.Profile.cash == cashBefore && game.CartCount > 0 &&
                  SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog).LoadedProfile.cash == cashBefore,
                "Canceling checkout leaves the typed replacement basket and owner balance unchanged.");

            yield return Click(input, "cartCheckout");
            var quote = NativeDisplayedCheckoutQuote();
            if (quote == null) throw new InvalidOperationException("S08a retry checkout did not produce a typed quote.");
            Check(quote.DeliveryFee == canceledQuote.DeliveryFee && quote.Terms.NetTotal == canceledQuote.Terms.NetTotal,
                "Reopened typed checkout preserves the captured fee and total after cancel.");
            int cashAtPayment = game.Profile.cash;
            long revisionAtPayment = game.Profile.revision;
            long commitAtPayment = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog).Commit;
            yield return Click(input, "dialogConfirm");
            yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Succeeded && game.CartCount == 0,
                15, "S08a typed replacement checkout completes once");

            var finalState = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
            var final = finalState.LoadedProfile;
            var finalCar = final.cars.Single(item => item.instanceId == carId);
            var oldBrake = final.parts.Single(part => part.instanceId == brakeId);
            var installedBrakeId = finalCar.installed.slots.Single(slot => slot.slot == PartCategory.Brakes.ToString()).partInstanceId;
            var installedBrake = final.parts.Single(part => part.instanceId == installedBrakeId);
            var removedMember = final.looseEngineElements.Single(item => item.element.id == memberId).element;
            var receipt = NativeCheckoutReceipt(quote.Terms.QuoteId);
            Check(finalState.Commit == commitAtPayment + 1 && final.revision == revisionAtPayment + 1 &&
                  final.cash == cashAtPayment - quote.Terms.NetTotal && final.cash == receipt.CashAfter &&
                  receipt.CashBefore == cashAtPayment && receipt.Lines.Sum(line => line.Fee) == quote.DeliveryFee &&
                  NativeCheckoutReceiptCount(quote.Terms.QuoteId) == 1,
                "One typed checkout receipt debits the captured total and delivery fee exactly once.");
            Check(oldBrake.location == PartLocation.Inventory && oldBrake.condition.failed &&
                  oldBrake.condition.failureReason == brake.condition.failureReason && installedBrakeId != brakeId &&
                  installedBrake.location == PartLocation.Vehicle && !installedBrake.condition.failed &&
                  !final.parts.Single(part => part.instanceId == pistonId).condition.elements.Any(member => member.id == memberId) &&
                  removedMember.health == .73f && removedMember.fault == ElementFault.Disabled && removedMember.severity == .4f &&
                  final.parts.Single(part => part.instanceId == pistonId).condition.elements.Any(member => member.id == adjacentId &&
                      member.health == adjacentHealth && member.fault == adjacentFault && member.severity == adjacentSeverity) &&
                  final.inventory.cart == null && final.inventory.market.parts[brakeStockOrder].units == 0 &&
                  final.inventory.market.parts[pistonStockOrder].units == 0 && MechanicsOwnership.Validate(final, final.catalog) == null,
                "Strict schema-4 reopen installs replacement hardware and retains both removed originals with exact fault and condition.");
        }
#endif
    }
}
