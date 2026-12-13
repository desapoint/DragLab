using System;
using System.Collections;
using System.IO;
using System.Linq;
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
        IEnumerator ScopedRebuildChecks(WindowsKeyboardProbe input)
        {
            if (!game.UsesTypedNativeCheckout)
                throw new InvalidOperationException("S09c requires the isolated current-save selection.");
            if (!File.Exists(ProfileStore.FilePath))
                throw new InvalidOperationException("S09c requires the isolated current-save fixture.");
            using (var db = new SqliteNative(ProfileStore.FilePath, true, create: false))
                Check(db.Scalar("PRAGMA user_version") == SqliteStateStore.CurrentSelectedSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "The scoped native fixture opens the current selected save schema.");

            using var clock = RuntimeEntropy.BeginScopedRebuildClock();
            var initial = game.Profile;
            var selected = initial.SelectedCar;
            if (selected == null || string.IsNullOrEmpty(selected.engineAssemblyId))
                throw new InvalidOperationException("S09c needs an actual selected car with its fitted engine.");
            string selectedId = selected.instanceId;
            string inspectedId = null;
            string pistonId = null;
            string blockId = null;
            string stockAliasId = null;
            float[] tuneBefore = null;
            string filterDefinition = null;
            double oilBefore = 0;
            double oilConditionBefore = 0;
            bool seeded = game.CommitParts(initial.revision, profile =>
            {
                profile.cash = Math.Max(profile.cash, 1000000);
                var vehicle = game.vehicles.OrderBy(item => item.spec.id, StringComparer.Ordinal).FirstOrDefault(item =>
                {
                    var recipe = profile.catalog.Recipe(item.spec.id, item.CreateStockTune());
                    return recipe.TryGetValue(PartCategory.Pistons, out var definitionId) &&
                           profile.inventory.market.parts.Any(stock => stock.definitions.Contains(definitionId) && stock.definitions.Count > 1);
                });
                if (vehicle == null) throw new InvalidOperationException("No authored stock piston alias is available for the rebuild fixture.");
                inspectedId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
                {
                    model = vehicle.spec.id,
                    price = 1,
                    stock = vehicle.CreateStockTune(),
                    paint = "#FFFFFF"
                });
                VehicleCollection.Select(profile, selectedId);
                var car = profile.cars.Single(item => item.instanceId == inspectedId);
                var piston = profile.parts.Single(part => part.instanceId == car.installed.slots
                    .Single(slot => slot.slot == PartCategory.Pistons.ToString()).partInstanceId);
                var block = profile.parts.Single(part => part.instanceId == car.installed.slots
                    .Single(slot => slot.slot == PartCategory.CylinderBlock.ToString()).partInstanceId);
                var filter = profile.parts.Single(part => part.instanceId == car.installed.slots
                    .Single(slot => slot.slot == PartCategory.OilFilter.ToString()).partInstanceId);
                var pistonStock = profile.inventory.market.parts.SingleOrDefault(stock =>
                    stock.definitions != null && stock.definitions.Contains(piston.definitionId));
                if (pistonStock == null)
                    throw new InvalidOperationException("S09c needs a saved market product for the fitted piston definition.");
                stockAliasId = pistonStock.definitions.FirstOrDefault(id => id != piston.definitionId &&
                    profile.catalog.Find(id)?.category == PartCategory.Pistons);
                if (string.IsNullOrEmpty(stockAliasId))
                    throw new InvalidOperationException("S09c needs an authored piston stock alias for the unrelated hold fixture.");
                pistonStock.units = 1;
                pistonStock.initialUnits = Math.Max(pistonStock.initialUnits, 1);
                pistonStock.deliveryPercent = 7;
                pistonStock.discovered = true;
                var filterStock = profile.inventory.market.parts.Single(stock => stock.definitions.Contains(filter.definitionId));
                filterStock.units = 1;
                filterStock.initialUnits = Math.Max(filterStock.initialUnits, 1);
                filterStock.discovered = true;
                profile.inventory.market.index = null;
                CartReservations.Capture(profile, selectedId, new[]
                {
                    new PartCartLine { action = CartAction.NewSet, definitionId = stockAliasId, quantity = 1 }
                });
                pistonId = piston.instanceId;
                blockId = block.instanceId;
                piston.condition.failed = true;
                piston.condition.failureReason = "S09c native rebuild fixture";
                piston.condition.health = .1f;
                foreach (var member in piston.condition.elements)
                {
                    member.health = 0;
                    member.fault = ElementFault.Seized;
                    member.severity = 1;
                }
                EngineElementService.RefreshAggregate(piston.condition);
                block.condition.health = .62f;
                block.condition.failed = false;
                block.condition.failureReason = "";
                car.tune.finalDrive = Math.Max(.1f, car.tune.finalDrive);
                car.fluids.oilLitres = profile.catalog.Spec(car.vehicleId).fluids.oilCapacityLitres * .25;
                car.fluids.oilCondition = .4;
                tuneBefore = new[] { car.tune.finalDrive, car.tune.launchRpm, car.tune.shiftRpm };
                filterDefinition = filter.definitionId;
                oilBefore = car.fluids.oilLitres;
                oilConditionBefore = car.fluids.oilCondition;
            });
            Check(seeded, "Fixture creates an inspected non-selected car with a failed piston set and serviceable worn block." +
                (seeded ? "" : " " + game.NativeNotice));
            if (inspectedId == selectedId)
                throw new InvalidOperationException("S09c fixture car must remain non-selected.");
            var durableSeed = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var durableCar = durableSeed.LoadedProfile.cars.Single(car => car.instanceId == inspectedId);
            Check(durableSeed.LoadedProfile.selectedOwnedVehicleId == selectedId &&
                  durableCar.engineRebuild == null && durableCar.instanceId != selectedId,
                "Fixture setup reopens with the selected car unchanged.");
            Check(durableSeed.LoadedProfile.economyReceipts.Count > 0,
                "The native fixture keeps earlier paid receipts for Start reconciliation.");
            Check(CartReservations.Active(durableSeed.LoadedProfile) &&
                  durableSeed.LoadedProfile.inventory.cart.carId == selectedId &&
                  durableSeed.LoadedProfile.inventory.cart.lines.Any(line => line.definitionId == stockAliasId) &&
                  durableSeed.LoadedProfile.inventory.market.parts.Any(stock => stock.definitions.Contains(stockAliasId) && stock.units == 1),
                "Durable fixture retains a different car's cart hold against one unit of an authored piston alias.");

            InterfaceComparison.SetReplacement("Garage", true);
            game.QueueNativeNavigation("Garage");
            yield return new WaitForSecondsRealtime(.3f);
            shell.InvalidateOwnedGrid(); shell.Refresh();
            if (shell.OwnedDetailsOpen) yield return Click(input, "ownedBack");
            yield return Click(input, "ownedCar:" + inspectedId);
            var startButton = shell.Root.Q<Button>("maintenanceRebuild");
            Check(shell.OwnedDetailsOpen && shell.Root.Q("maintenanceRebuild") != null &&
                  game.Profile.selectedOwnedVehicleId == selectedId,
                "Native maintenance can inspect the non-selected car without selecting it.");
            if (startButton == null || !startButton.enabledInHierarchy)
                throw new InvalidOperationException("The inspected non-selected car does not expose the rebuild action.");

            int cashBefore = game.Profile.cash;
            long commitBefore = durableSeed.Commit;
            long startReceiptsBefore = RebuildReceiptCount("EngineRebuildStart");
            long collectReceiptsBefore = RebuildReceiptCount("EngineRebuildCollect");
            string quoteCaption = startButton.Q<Label>()?.text;
            yield return MaintenanceClick(input, "maintenanceRebuild");
            var startQuote = EngineRebuildCommand.PreviewStart(game.Profile, game.Profile.cars.Single(car => car.instanceId == inspectedId),
                clock.Current, game.Costs);
            int quotedPrice = startQuote.Price;
            string expectedCost = "Total " + DisplayUnits.Money(quotedPrice) + " · Cash " + DisplayUnits.Money(cashBefore) +
                (startQuote.ExpressFee > 0 ? "\nExpress delivery included · " + DisplayUnits.Money(startQuote.ExpressFee) : "");
            string expectedDuration = TimeSpan.FromTicks(startQuote.ReadyUtcTicks - startQuote.IssuedUtcTicks).TotalMinutes.ToString("F0");
            Check(startButton.tooltip.Contains("Shop time · " + expectedDuration + " minutes"),
                "The non-selected car's native Start action shows the reviewed engine rebuild duration.");
            var pistonSupply = startQuote.Supplies.Single(supply => supply.DefinitionId ==
                game.Profile.parts.Single(part => part.instanceId == pistonId).definitionId);
            Check(startQuote.ExpressFee > 0 && pistonSupply.ExpressUnits > 0 && pistonSupply.LocalUnits == 0 &&
                  CartReservations.Held(game.Profile, game.Profile.catalog.Find(stockAliasId)) > 0,
                "Start prices the alias-held stock as express supply and preserves the unrelated car's reservation.");
            var reviewedStart = EngineRebuildCommand.PrepareStart(game.Profile, startQuote, clock.Current, game.Costs);
            string beforeChange = reviewedStart.LiveChange(game.Profile);
            Check(beforeChange == null, "The exact prepared Start matches the live owner." + (beforeChange == null ? "" : " " + beforeChange));
            var reviewedShelf = game.Profile.inventory.market.parts.Single(stock => stock.definitions.Contains(stockAliasId));
            int reviewedFeePercent = reviewedShelf.deliveryPercent;
            bool expressShelfChanged;
            try
            {
                reviewedShelf.deliveryPercent = reviewedFeePercent == 7 ? 8 : 7;
                expressShelfChanged = !reviewedStart.MatchesLive(game.Profile);
            }
            finally { reviewedShelf.deliveryPercent = reviewedFeePercent; }
            string restoredChange = reviewedStart.LiveChange(game.Profile);
            Check(expressShelfChanged && restoredChange == null,
                "Same-revision fee changes on an entirely held shelf invalidate the reviewed Start publication." +
                (restoredChange == null ? "" : " " + restoredChange));
            Check(shell.Root.Q<Label>("maintenanceCost")?.text == expectedCost && quotedPrice > 0 &&
                  shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                "Start shows the exact payable amount and an enabled native confirmation.");
            yield return Click(input, "dialogCancel");
            var afterCancel = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            Check(!shell.ModalOpen && game.Profile.cash == cashBefore && afterCancel.Commit == commitBefore &&
                  RebuildReceiptCount("EngineRebuildStart") == startReceiptsBefore &&
                  afterCancel.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild == null,
                "Cancelling Start writes neither a job, a charge nor an operation receipt.");

            yield return MaintenanceClick(input, "maintenanceRebuild");
            Check(shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy &&
                  shell.Root.Q<Label>("maintenanceCost")?.text == expectedCost && quoteCaption == "Rebuild engine · " + DisplayUnits.Money(quotedPrice),
                "The reviewed Start quote matches the native button price.");
            var baseline = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            int startBeforeFaults = 0;
            int startAfterFaults = 0;
            int reconcileFaults = 0;
            var oldFailure = SqliteStateStore.FailureInjection;
            using var transactionEntered = new ManualResetEventSlim();
            using var releaseTransaction = new ManualResetEventSlim();
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage != "engine-rebuild:start:before-commit" || ++startBeforeFaults != 1) return;
                    transactionEntered.Set();
                    if (!releaseTransaction.Wait(TimeSpan.FromSeconds(15)))
                        throw new IOException("S09c held Start writer did not release.");
                    throw new IOException("S09c injected Start rollback.");
                };
                yield return Click(input, "dialogConfirm");
                float pendingDeadline = Time.realtimeSinceStartup + 10f;
                while (!transactionEntered.IsSet && Time.realtimeSinceStartup < pendingDeadline) yield return null;
                int heldFrame = Time.frameCount;
                for (int i = 0; i < 3; i++) yield return null;
                Check(transactionEntered.IsSet && Time.frameCount >= heldFrame + 3 &&
                      game.NativeInventoryMoveState == NativeInventoryMoveState.Pending &&
                      shell.ModalOpen && !shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy &&
                      !shell.Root.Q<Button>("dialogCancel").enabledInHierarchy &&
                      !shell.Root.Q<Button>("modalClose").enabledInHierarchy,
                    "Start remains responsive while the worker is held and blocks duplicate, cancel and close actions.");
                yield return Click(input, "navBuild");
                Check(game.ScreenName == "Garage" && shell.ModalOpen && game.NativeInventoryMoveState == NativeInventoryMoveState.Pending,
                    "Garage navigation cannot leave the pending Start confirmation.");
                releaseTransaction.Set();
                yield return InventoryMoveWaitForState("Failed", 15f, "Start pre-commit fault resolves as rollback");
                var rolledBack = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
                Check(shell.ModalOpen && shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy &&
                      rolledBack.Commit == baseline.Commit && game.Profile.cash == cashBefore &&
                      rolledBack.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild == null &&
                      RebuildReceiptCount("EngineRebuildStart") == startReceiptsBefore,
                    "Start rollback preserves cash, stock, jobs and commit, then leaves the same confirmation retryable.");

                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "engine-rebuild:start:after-commit" && ++startAfterFaults == 1)
                        throw new IOException("S09c injected lost Start acknowledgement.");
                };
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("CheckSave", 15f, "Lost Start acknowledgement requires Check save");
                var committedStart = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
                var job = committedStart.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild;
                var targetFacts = startQuote.Targets;
                using (var db = new SqliteNative(ProfileStore.FilePath, true, create: false))
                {
                    var rows = db.Query("SELECT target_order,part_id,definition_id,replace_part FROM engine_rebuild_targets WHERE car_id=? ORDER BY target_order", inspectedId);
                    Check(rows.Count == targetFacts.Length && rows.Select((row, index) =>
                              int.Parse(row[0], System.Globalization.CultureInfo.InvariantCulture) == targetFacts[index].Order &&
                              row[1] == targetFacts[index].PartId && row[2] == targetFacts[index].DefinitionId &&
                              row[3] == (targetFacts[index].Replace ? "1" : "0")).All(equal => equal) &&
                          targetFacts.Single(target => target.PartId == pistonId).Replace &&
                          !targetFacts.Single(target => target.PartId == blockId).Replace,
                        "Start writes the exact ordered frozen target identities and replacement decisions.");
                }
                Check(startAfterFaults == 1 && job != null && job.active && committedStart.Commit == baseline.Commit + 1 &&
                      committedStart.LoadedProfile.cash == cashBefore - quotedPrice &&
                      RebuildReceiptCount("EngineRebuildStart") == startReceiptsBefore + 1 &&
                      (shell.Root.Q<Button>("maintenanceFuel") == null || !shell.Root.Q<Button>("maintenanceFuel").enabledInHierarchy),
                    "Lost Start acknowledgement contains exactly one paid job and one receipt in the selected save.");

                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "engine-rebuild:reconcile" && ++reconcileFaults == 1)
                        throw new IOException("S09c injected Start reconciliation interruption.");
                };
                yield return Click(input, "dialogConfirm");
                float reconcileDeadline = Time.realtimeSinceStartup + 15f;
                while ((reconcileFaults == 0 || game.NativeInventoryMoveState != NativeInventoryMoveState.CheckSave) &&
                       Time.realtimeSinceStartup < reconcileDeadline) yield return null;
                Check(reconcileFaults == 1 && shell.ModalOpen && RebuildCaption("dialogConfirm") == "Check save",
                    "Interrupted receipt reconciliation retains the exact pending Start and Check save action.");
                SqliteStateStore.FailureInjection = oldFailure;
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("Succeeded", 15f, "Start receipt reconciliation publishes the committed job");
            }
            finally
            {
                releaseTransaction.Set();
                SqliteStateStore.FailureInjection = oldFailure;
            }

            var started = game.Profile.cars.Single(car => car.instanceId == inspectedId);
            var persistedStart = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var savedJob = persistedStart.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild;
            Check(!shell.ModalOpen && started.engineRebuild != null && savedJob != null &&
                  started.engineRebuild.id == savedJob.id && started.engineRebuild.readyUtcTicks == savedJob.readyUtcTicks &&
                  persistedStart.Commit == baseline.Commit + 1 && game.Profile.cash == cashBefore - quotedPrice &&
                  game.Profile.selectedOwnedVehicleId == selectedId,
                "Reconciled Start publishes the exact durable timed job while retaining the selected car.");
            var localDebits = startQuote.Supplies.Where(supply => supply.Stock.Position >= 0)
                .GroupBy(supply => supply.Stock.Position).ToDictionary(group => group.Key, group => group.Sum(supply => supply.LocalUnits));
            var initialStock = durableSeed.LoadedProfile.inventory.market.parts;
            var persistedStock = persistedStart.LoadedProfile.inventory.market.parts;
            Check(persistedStock.Count == initialStock.Count && initialStock.Select((stock, index) =>
                    persistedStock[index].units == stock.units - (localDebits.TryGetValue(index, out int debit) ? debit : 0) &&
                    persistedStock[index].definitions.SequenceEqual(stock.definitions)).All(matches => matches),
                "Reconciled Start debits each quoted local shelf exactly once and leaves all other shelves intact.");
            Check(persistedStock.Single(stock => stock.definitions.Contains(stockAliasId)).units == 1 &&
                  JsonUtility.ToJson(persistedStart.LoadedProfile.inventory.cart) == JsonUtility.ToJson(durableSeed.LoadedProfile.inventory.cart),
                "Start leaves the other car's exact reservation and its held stock intact.");
            string stockAfterStart = ScopedRebuildStockFacts(game.Profile);
            string holdAfterStart = JsonUtility.ToJson(game.Profile.inventory.cart);
            long economyClockAfterStart = game.Profile.lastEconomyUtcTicks;
            Check(shell.Root.Q<Button>("maintenanceRebuildCollect") != null &&
                  !shell.Root.Q<Button>("maintenanceRebuildCollect").enabledInHierarchy &&
                  !shell.Root.Q<Button>("maintenanceFuel").enabledInHierarchy,
                "A waiting job disables early collection and its reserved car remains readable.");

            // Exercise the exact deadline boundary using only this isolated fixture clock.
            clock.Advance(TimeSpan.FromTicks(savedJob.readyUtcTicks - clock.Current.Ticks - 1));
            shell.InvalidateOwnedGrid(); shell.Refresh(); yield return new WaitForSecondsRealtime(.15f);
            Check(!shell.Root.Q("maintenanceRebuildCollect").enabledInHierarchy,
                "The Collect button remains unavailable one tick before the persisted deadline.");
            clock.Advance(TimeSpan.FromTicks(1));
            shell.InvalidateOwnedGrid(); shell.Refresh(); yield return new WaitForSecondsRealtime(.15f);
            Check(shell.Root.Q<Button>("maintenanceRebuildCollect").enabledInHierarchy,
                "The Collect button becomes available at the exact persisted deadline.");
            var preCollect = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var preCollectCar = preCollect.LoadedProfile.cars.Single(car => car.instanceId == inspectedId);
            Check(preCollectCar.engineRebuild.id == savedJob.id && preCollectCar.engineRebuild.readyUtcTicks == savedJob.readyUtcTicks,
                "Reopened timed job identity and deadline match the exact ready boundary.");

            yield return MaintenanceClick(input, "maintenanceRebuildCollect");
            Check(shell.Root.Q<Label>("maintenanceError") != null && shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                "Collect reviews the active job through its native dialog.");
            int collectBeforeFaults = 0;
            int collectAfterFaults = 0;
            int collectReconcileFaults = 0;
            var collectBaseline = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            string damagedPistonBefore = JsonUtility.ToJson(game.Profile.parts.Single(part => part.instanceId == pistonId).condition);
            string blockBefore = JsonUtility.ToJson(game.Profile.parts.Single(part => part.instanceId == blockId).condition);
            string otherCarBefore = ScopedRebuildOtherCarFacts(game.Profile.cars.Single(car => car.instanceId == selectedId));
            string fluidBefore = ScopedRebuildUnchangedFluids(started);
            string fuelBefore = JsonUtility.ToJson(started.fuel);
            string historyBefore = JsonUtility.ToJson(started.usedHistory);
            yield return Click(input, "dialogCancel");
            var afterCollectCancel = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            Check(!shell.ModalOpen && afterCollectCancel.Commit == collectBaseline.Commit &&
                  afterCollectCancel.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild.id == savedJob.id &&
                  game.Profile.cash == cashBefore - quotedPrice && RebuildReceiptCount("EngineRebuildCollect") == collectReceiptsBefore,
                "Cancelling Collect keeps the exact ready job, balance and durable state unchanged.");
            yield return MaintenanceClick(input, "maintenanceRebuildCollect");
            Check(shell.ModalOpen && shell.Root.Q<Label>("maintenanceError") != null &&
                  shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                "The ready job can be reviewed again after cancelling Collect.");
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage != "engine-rebuild:collect:before-commit" || ++collectBeforeFaults != 1) return;
                    transactionEntered.Set();
                    if (!releaseTransaction.Wait(TimeSpan.FromSeconds(15)))
                        throw new IOException("S09c held Collect writer did not release.");
                    throw new IOException("S09c injected Collect rollback.");
                };
                transactionEntered.Reset(); releaseTransaction.Reset();
                yield return Click(input, "dialogConfirm");
                float pendingDeadline = Time.realtimeSinceStartup + 10f;
                while (!transactionEntered.IsSet && Time.realtimeSinceStartup < pendingDeadline) yield return null;
                int heldFrame = Time.frameCount;
                for (int i = 0; i < 3; i++) yield return null;
                Check(transactionEntered.IsSet && Time.frameCount >= heldFrame + 3 &&
                      game.NativeInventoryMoveState == NativeInventoryMoveState.Pending &&
                      shell.ModalOpen && !shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                    "Collect remains responsive while its SQLite writer is held and blocks a duplicate action.");
                releaseTransaction.Set();
                yield return InventoryMoveWaitForState("Failed", 15f, "Collect pre-commit fault resolves as rollback");
                var rolledBackCollect = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
                Check(rolledBackCollect.Commit == collectBaseline.Commit &&
                      rolledBackCollect.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild.id == savedJob.id &&
                      JsonUtility.ToJson(game.Profile.parts.Single(part => part.instanceId == pistonId).condition) == damagedPistonBefore &&
                      shell.ModalOpen && shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                    "Collect rollback retains the paid job and exact installed damage for retry.");

                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "engine-rebuild:collect:after-commit" && ++collectAfterFaults == 1)
                        throw new IOException("S09c injected lost Collect acknowledgement.");
                };
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("CheckSave", 15f, "Lost Collect acknowledgement requires Check save");
                var durableCollected = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
                Check(collectAfterFaults == 1 && durableCollected.Commit == collectBaseline.Commit + 1 &&
                      durableCollected.LoadedProfile.cars.Single(car => car.instanceId == inspectedId).engineRebuild == null &&
                      RebuildReceiptCount("EngineRebuildCollect") == collectReceiptsBefore + 1 &&
                      durableCollected.LoadedProfile.cash == cashBefore - quotedPrice,
                    "Lost Collect acknowledgement commits one collection receipt without another charge.");

                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "engine-rebuild:reconcile" && ++collectReconcileFaults == 1)
                        throw new IOException("S09c injected Collect reconciliation interruption.");
                };
                yield return Click(input, "dialogConfirm");
                float checkDeadline = Time.realtimeSinceStartup + 15f;
                while ((collectReconcileFaults == 0 || game.NativeInventoryMoveState != NativeInventoryMoveState.CheckSave) &&
                       Time.realtimeSinceStartup < checkDeadline) yield return null;
                Check(collectReconcileFaults == 1 && RebuildCaption("dialogConfirm") == "Check save",
                    "Collect reconciliation interruption leaves the operation under its save check.");
                SqliteStateStore.FailureInjection = oldFailure;
                game.Profile.cars.Single(car => car.instanceId == inspectedId).tune.finalDrive += .01f;
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("Recover", 15f, "Same-revision live edit requires explicit Recover save");
                Check(RebuildCaption("dialogConfirm") == "Recover save" && shell.ModalOpen,
                    "The native Collect confirmation exposes Recover save after same-revision divergence.");
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("Succeeded", 15f, "Controlled Collect recovery authenticates the saved result");
            }
            finally
            {
                releaseTransaction.Set();
                SqliteStateStore.FailureInjection = oldFailure;
            }

            var final = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var completed = final.LoadedProfile.cars.Single(car => car.instanceId == inspectedId);
            var pistonAfter = final.LoadedProfile.parts.Single(part => part.instanceId == pistonId);
            var blockAfter = final.LoadedProfile.parts.Single(part => part.instanceId == blockId);
            var replacedPiston = final.LoadedProfile.parts.Single(part => part.instanceId == pistonId);
            var installedPiston = final.LoadedProfile.parts.Single(part => part.instanceId ==
                completed.installed.slots.Single(slot => slot.slot == PartCategory.Pistons.ToString()).partInstanceId);
            Check(!shell.ModalOpen && completed.engineRebuild == null && final.Commit == collectBaseline.Commit + 1 &&
                  final.LoadedProfile.cash == cashBefore - quotedPrice &&
                  RebuildReceiptCount("EngineRebuildStart") == startReceiptsBefore + 1 &&
                  RebuildReceiptCount("EngineRebuildCollect") == collectReceiptsBefore + 1,
                "Start and Collect each retain one durable operation receipt and the total fee is charged once.");
            Check(installedPiston.instanceId != pistonId && replacedPiston.location == PartLocation.Inventory &&
                  JsonUtility.ToJson(replacedPiston.condition) == damagedPistonBefore && installedPiston.condition.health > .99f,
                "Failed piston identity and fault remain in inventory while a fresh replacement is fitted.");
            var originalMembers = replacedPiston.condition.elements;
            var replacementMembers = installedPiston.condition.elements;
            Check(originalMembers.Length > 0 && replacementMembers.Length == originalMembers.Length &&
                  replacementMembers.All(member => member.health == 1 && member.fault == ElementFault.None) &&
                  !replacementMembers.Select(member => member.id).Intersect(originalMembers.Select(member => member.id)).Any(),
                "Fresh pistons are initialized with healthy individual members and new identities.");
            Check(blockAfter.instanceId == blockId && blockAfter.location == PartLocation.Assembly &&
                  JsonUtility.ToJson(blockAfter.condition) != blockBefore &&
                  completed.tune.finalDrive == tuneBefore[0] && completed.tune.launchRpm == tuneBefore[1] &&
                  completed.tune.shiftRpm == tuneBefore[2],
                "Serviceable block identity is retained and reconditioned; saved tune is preserved.");
            Check(completed.fluids.oilLitres > oilBefore && completed.fluids.oilCondition > oilConditionBefore &&
                  final.LoadedProfile.parts.Single(part => part.instanceId == completed.installed.slots
                      .Single(slot => slot.slot == PartCategory.OilFilter.ToString()).partInstanceId).definitionId == filterDefinition,
                "Collection renews oil and preserves the fitted filter specification.");
            Check(ScopedRebuildOtherCarFacts(final.LoadedProfile.cars.Single(car => car.instanceId == selectedId)) == otherCarBefore &&
                  final.LoadedProfile.selectedOwnedVehicleId == selectedId &&
                  pistonAfter.instanceId == pistonId,
                "Collect leaves the other car and selection unchanged.");
            Check(ScopedRebuildStockFacts(final.LoadedProfile) == stockAfterStart &&
                  JsonUtility.ToJson(final.LoadedProfile.inventory.cart) == holdAfterStart &&
                  final.LoadedProfile.lastEconomyUtcTicks == economyClockAfterStart,
                "Collect changes no stock/alias quantities, unrelated car hold or paid ledger clock.");
            Check(ScopedRebuildUnchangedFluids(completed) == fluidBefore && JsonUtility.ToJson(completed.fuel) == fuelBefore &&
                  JsonUtility.ToJson(completed.usedHistory) == historyBefore,
                "Rebuild preserves coolant, fuel, leakage/usage metrics and owner history.");
            Check(!string.IsNullOrEmpty(installedPiston.instanceId) && final.LoadedProfile.catalog.Find(installedPiston.definitionId) != null,
                "Collected replacement resolves to its authored fitted definition.");
            yield return Capture("s09c-rebuild-collected");
        }

        string RebuildCaption(string id)
        {
            var button = shell.Root.Q<Button>(id);
            return button?.Q<Label>()?.text ?? button?.text;
        }

        static long RebuildReceiptCount(string kind)
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true, create: false);
            return long.Parse(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE command_kind=?", kind),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        static string ScopedRebuildOtherCarFacts(OwnedCar car)
            => string.Join("|", car.instanceId, car.engineAssemblyId, car.vehicleId, car.fluids.oilLitres,
                car.fluids.oilCondition, car.tune.finalDrive, car.tune.launchRpm, car.tune.shiftRpm,
                JsonUtility.ToJson(car.installed));

        static string ScopedRebuildStockFacts(PlayerProfile profile)
            => string.Join(";", profile.inventory.market.parts.Select(stock =>
                string.Join(",", stock.definitions.OrderBy(id => id, StringComparer.Ordinal)) + ":" + stock.units + ":" +
                stock.initialUnits + ":" + stock.deliveryPercent + ":" + stock.discovered));

        static string ScopedRebuildUnchangedFluids(OwnedCar car)
            => string.Join("|", car.fluids.coolantLitres, car.fluids.coolantPressureBar,
                car.fluids.coolantLostLitres, car.fluids.coolantLeakLps, car.fluids.coolantVentLps,
                car.fluids.oilConsumedLitres, car.fluids.oilLeakedLitres, car.fluids.oilBurnLps,
                car.fluids.oilLeakLps, car.fluids.serviceElapsedSeconds);
#endif
    }
}
