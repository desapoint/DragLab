using System;
using System.Collections;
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
            brakeStock.units = 2;
            brakeStock.initialUnits = Math.Max(brakeStock.initialUnits, brakeStock.units);
            brakeStock.discovered = true;
            pistonStock.units = 1;
            pistonStock.initialUnits = Math.Max(pistonStock.initialUnits, pistonStock.units);
            pistonStock.discovered = true;
            profile.revision++;
            Check(ProfileStore.TrySave(profile), "Actual selected-car broken components and partial supply are saved to the current schema-4 owner.");

            var setup = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
            var durableSetup = setup.LoadedProfile;
            var savedBrake = durableSetup.parts.Single(part => part.instanceId == brakeId);
            var savedMember = durableSetup.parts.Single(part => part.instanceId == pistonId).condition.elements.Single(member => member.id == memberId);
            Check(durableSetup.SelectedCar.instanceId == carId && savedBrake.condition.failed &&
                  savedBrake.condition.failureReason == brake.condition.failureReason && savedMember.health == .73f &&
                  savedMember.fault == ElementFault.Disabled && savedMember.severity == .4f &&
                  durableSetup.inventory.market.parts.Single(stock => stock.definitions.Contains(brake.definitionId)).units == 2 &&
                  durableSetup.inventory.market.parts.Single(stock => stock.definitions.Contains(pistons.definitionId)).units == 1,
                "Strict schema-4 reopen preserves the exact failed brake, faulted member and 2-of-4/1-of-2 supply fixture.");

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
            yield return MaintenanceClick(input, "maintenanceReplaceBroken");
            var targetScroll = shell.Root.Q<ScrollView>("modalContent");
            foreach (var toggle in shell.Root.Query<Toggle>().ToList().Where(toggle => toggle.name.StartsWith("maintenanceTarget:") &&
                         toggle.name != "maintenanceTarget:" + brakeId && toggle.name != "maintenanceTarget:" + memberKey).ToArray())
            {
                targetScroll.ScrollTo(toggle);
                yield return new WaitForSecondsRealtime(.12f);
                yield return Click(input, toggle);
            }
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
                   reviewedRows.RawEquals(CartRowsSnapshot.Capture(owner.inventory.cart.lines));

            yield return Click(input, "dialogConfirm");
            float stageUntil = Time.realtimeSinceStartup + 15f;
            while (!MatchesReviewedHold(game.Profile) && Time.realtimeSinceStartup < stageUntil)
                yield return new WaitForSecondsRealtime(.1f);
            Check(MatchesReviewedHold(game.Profile) && game.CartCount > 0 &&
                  reviewedRows.RawEquals(CartRowsSnapshot.Capture(game.CartLines)),
                "Add to cart publishes the exact reviewed replacement basket.");
            SqliteStateLoadResult staged = null;
            while (Time.realtimeSinceStartup < stageUntil)
            {
                var latest = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
                if (latest.Commit == commitBeforeStage + 1 && MatchesReviewedHold(latest.LoadedProfile))
                { staged = latest; break; }
                yield return new WaitForSecondsRealtime(.1f);
            }
            if (staged == null) staged = SqliteStateStore.ReadSchema4(ProfileStore.FilePath, profile.catalog);
            var stagedOwner = staged.LoadedProfile;
            var stagedBrake = stagedOwner.parts.Single(part => part.instanceId == brakeId);
            var stagedMember = stagedOwner.parts.Single(part => part.instanceId == pistonId).condition.elements.Single(member => member.id == memberId);
            Check(staged.Commit == commitBeforeStage + 1 && stagedOwner.cash == cashBefore && stagedBrake.condition.failed &&
                  stagedMember.fault == ElementFault.Disabled && stagedMember.health == .73f &&
                  MatchesReviewedHold(stagedOwner) &&
                  stagedOwner.parts.Single(part => part.instanceId == brakeId).location == PartLocation.Vehicle,
                "Selected-save stage reopens once while retaining cash, installed references and exact faulty original components.");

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
                  final.inventory.cart == null && MechanicsOwnership.Validate(final, final.catalog) == null,
                "Strict schema-4 reopen installs replacement hardware and retains both removed originals with exact fault and condition.");
        }
#endif
    }
}
