using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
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
        IEnumerator InventoryMoveOnlyChecks(WindowsKeyboardProbe input)
        {
            if (!game.UsesTypedNativeCheckout)
                throw new InvalidOperationException("S09a direct engine moves require the selected schema-4 save.");
            var initial = game.Profile;
            var car = initial.SelectedCar;
            if (car == null || string.IsNullOrEmpty(car.engineAssemblyId))
                throw new InvalidOperationException("S09a fixture needs the actual starter car and its fitted engine.");

            string carId = car.instanceId;
            string engineId = car.engineAssemblyId;
            var originalEngine = initial.engines.Single(engine => engine.instanceId == engineId);
            var pistonBinding = car.installed.slots.Single(binding => binding.slot == PartCategory.Pistons.ToString());
            var originalPiston = initial.parts.Single(part => part.instanceId == pistonBinding.partInstanceId);
            if (originalPiston.condition?.elements == null || originalPiston.condition.elements.Length == 0)
                throw new InvalidOperationException("S09a fixture needs authored piston members on the actual starter engine.");
            Check(game.CommitParts(initial.revision, owner => owner.cash = Math.Max(100000, owner.cash)),
                "Isolated fixture funds the controlled purchase and sale setup.");
            initial = game.Profile;

            // Acquire real complete piston sets through the existing checkout path. This is
            // fixture setup only; all assertions about movement use the Engine workshop UI.
            var authoredSpareDefinition = initial.catalog.parts
                .Where(definition => definition.category == PartCategory.Pistons &&
                    definition.id != originalPiston.definitionId &&
                    initial.catalog.Fits(initial.catalog.Spec(originalEngine.vehicleDefinitionId), definition) &&
                    initial.reputation >= definition.reputationRequired &&
                    PartsMarket.Quote(initial, definition,
                        EngineWorkshop.Count(initial, originalEngine, definition)).cost <= initial.cash)
                .OrderBy(definition => PartsMarket.Quote(initial, definition,
                    EngineWorkshop.Count(initial, originalEngine, definition)).cost)
                .FirstOrDefault();
            if (authoredSpareDefinition == null)
                throw new InvalidOperationException("S09a fixture needs an authored alternate piston definition that fits the real engine.");

            var seedLine = new PartCartLine
            {
                action = CartAction.NewSet,
                definitionId = authoredSpareDefinition.id,
                quantity = 2,
                install = false,
                destination = InventoryKind.Storage,
                destinationId = SharedInventory.Garage
            };
            var seedQuote = PartCart.Quote(initial, carId, new[] { seedLine }, RuntimeEntropy.UtcNow.Ticks,
                game.Costs.quoteSeconds, game.PricingPolicy);
            Check(game.CommitParts(seedQuote.revision,
                    profile => PartCart.Checkout(profile, seedQuote, RuntimeEntropy.UtcNow.Ticks, game.PricingPolicy)),
                "Isolated fixture acquires two actual compatible piston sets into storage through checkout.");

            var afterPurchase = game.Profile;
            var purchased = afterPurchase.parts.Where(part =>
                !initial.parts.Any(previous => previous.instanceId == part.instanceId) &&
                part.definitionId == authoredSpareDefinition.id && part.location == PartLocation.Inventory).ToArray();
            Check(purchased.Length == 2, "Checkout creates two independently owned piston sets in order.");
            string soldId = purchased[0].instanceId;
            string spareId = purchased[1].instanceId;

            var vehicle = game.vehicles.First(item => item.spec.id == car.vehicleId);
            string heldCarId = null;
            Check(game.CommitParts(afterPurchase.revision, profile =>
            {
                heldCarId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
                {
                    model = car.vehicleId, price = 1, stock = vehicle.CreateStockTune(), paint = "#FFFFFF"
                });
                VehicleCollection.Select(profile, carId);
                AssemblyOperations.Detach(profile, carId);
                profile.parts.Single(part => part.instanceId == spareId).storageId = SharedInventory.Storage;
                profile.engines.Single(item => item.instanceId == engineId).storageId = SharedInventory.Garage;
                var piston = profile.parts.Single(part => part.instanceId == originalPiston.instanceId);
                var member = piston.condition.elements[0];
                member.health = .41f;
                member.fault = ElementFault.Disabled;
                member.severity = .28f;
                EngineElementService.RefreshAggregate(piston.condition);
                var heldDefinition = profile.catalog.parts.First(definition =>
                    profile.catalog.Fits(profile.catalog.Spec(car.vehicleId), definition) &&
                    definition.reputationRequired <= profile.reputation && PartsMarket.Available(profile, definition) > 0);
                CartReservations.Capture(profile, heldCarId, new[]
                {
                    new PartCartLine { action = CartAction.NewSet, definitionId = heldDefinition.id, quantity = 1 }
                });
            }), "Fixture detaches the actual engine, records a worn piston, and reserves stock for another car.");

            long originalOrder = InventoryMoveDurableOrder(spareId);
            yield return InventoryMoveSeedSparseOrder(soldId, authoredSpareDefinition.id);

            var profile = game.Profile;
            var engine = profile.engines.Single(item => item.instanceId == engineId);
            var oldPart = profile.parts.Single(part => part.instanceId == originalPiston.instanceId);
            var spare = profile.parts.Single(part => part.instanceId == spareId);
            Check(InventoryMoveDurableOrder(spareId) == originalOrder && profile.parts.IndexOf(spare) < originalOrder,
                "Typed sale leaves a genuine gap before the reviewed spare's durable order.");
            Check(string.IsNullOrEmpty(engine.parentVehicleId) && engine.storageId == SharedInventory.Garage &&
                  oldPart.location == PartLocation.Assembly && oldPart.ownerId == engineId &&
                  spare.location == PartLocation.Inventory && spare.storageId == SharedInventory.Storage,
                "Fixture contains the same detached engine root, its exact installed part, and a real stored spare.");
            if (game.CartCount != 0 || !CartReservations.Active(profile) || profile.inventory.cart.carId != heldCarId ||
                profile.inventory.cart.supply.Count == 0)
                throw new InvalidOperationException("S09a requires an empty selected cart and an active hold on the other car.");

            string oldPartBefore = JsonUtility.ToJson(oldPart.condition);
            string spareBefore = JsonUtility.ToJson(spare.condition);
            string engineFactsBefore = InventoryMoveEngineFacts(engine);
            int cashBefore = profile.cash;
            long economyClockBefore = profile.lastEconomyUtcTicks;
            string economyReceiptsBefore = InventoryMoveReceiptFacts(profile);
            string marketBefore = JsonUtility.ToJson(profile.inventory.market);
            string holdsBefore = InventoryMoveHoldFacts(profile);
            int cartCountBefore = game.CartCount;
            string baselineOwnerFacts = InventoryMoveOwnerFacts(profile, engineId, oldPart.instanceId, spareId);
            var engineBeforeInstall = engine;
            var durableBaseline = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, profile.catalog);
            Check(InventoryMoveOwnerFacts(durableBaseline.LoadedProfile, engineId, oldPart.instanceId, spareId) ==
                  InventoryMoveOwnerFacts(profile, engineId, oldPart.instanceId, spareId),
                "Fixture setup is durably reopened before testing native moves.");

            yield return Click(input, "navBuild");
            yield return Click(input, "partsEngines");
            yield return Click(input, "engineCard:" + engineId);
            yield return Click(input, "enginePrepare");
            yield return InventoryMoveWaitForElement("engineFit:" + spareId, 15f, "owned compatible spare appears in the native engine picker");

            // Definite rollback: the native review remains available and neither live nor
            // durable ownership may move until the user retries the exact confirmation.
            yield return Click(input, "engineFit:" + spareId);
            yield return InventoryMoveWaitForButton("dialogConfirm", true, 15f, "install review enables after its native preview");
            Check(shell.ModalOpen && shell.Root.Q<Label>("modalTitle").text == "Install owned part" &&
                  shell.Root.Q<Button>("dialogConfirm").Q<Label>().text == "Confirm",
                "Native Fit opens the explicit no-cost confirmation for the actual stored spare.");
            var statInfo = shell.Root.Q("engineActionPreview")?.Q<Button>(className: "info-button");
            Check(statInfo != null, "The compatible stored-engine move provides quick stat information.");
            int beforeCommitFaults = 0;
            var previousFailure = SqliteStateStore.FailureInjection;
            using var transactionEntered = new ManualResetEventSlim();
            using var releaseTransaction = new ManualResetEventSlim();
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "inventory-move:before-commit" && ++beforeCommitFaults == 1)
                    {
                        transactionEntered.Set();
                        releaseTransaction.Wait(TimeSpan.FromSeconds(15));
                        throw new IOException("S09a injected direct-move pre-commit failure.");
                    }
                };
                yield return Click(input, "dialogConfirm");
                float pendingUntil = Time.realtimeSinceStartup + 10f;
                while (!transactionEntered.IsSet && Time.realtimeSinceStartup < pendingUntil) yield return null;
                Check(transactionEntered.IsSet && game.NativeInventoryMoveState == NativeInventoryMoveState.Pending &&
                      shell.ModalOpen && !shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy &&
                      !shell.Root.Q<Button>("dialogCancel").enabledInHierarchy &&
                      !shell.Root.Q<Button>("modalClose").enabledInHierarchy && oldPart.location == PartLocation.Assembly &&
                      spare.location == PartLocation.Inventory, "The game keeps rendering while the worker holds SQLite, with publication and duplicate confirmation fenced.");
                shell.Root.Q<ScrollView>("modalContent").ScrollTo(statInfo);
                yield return Click(input, statInfo);
                Check(!statInfo.enabledInHierarchy && shell.Root.Q<Label>("modalTitle").text == "Install owned part" &&
                      game.NativeInventoryMoveState == NativeInventoryMoveState.Pending,
                    "Preview help cannot replace a move confirmation while the save is held.");
                releaseTransaction.Set();
                yield return InventoryMoveWaitForState("Failed", 15f, "pre-commit direct move settles as a definite failure");
                SqliteStateStore.FailureInjection = previousFailure;
                var rolledBack = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, profile.catalog);
                Check(beforeCommitFaults == 1 && shell.ModalOpen && game.Profile == profile &&
                      InventoryMoveOwnerFacts(game.Profile, engineId, oldPart.instanceId, spareId) == baselineOwnerFacts &&
                      InventoryMoveOwnerFacts(rolledBack.LoadedProfile, engineId, oldPart.instanceId, spareId) == baselineOwnerFacts &&
                      rolledBack.Commit == durableBaseline.Commit && InventoryMoveOperationCount() == 0,
                    "Pre-commit failure leaves the exact live and reopened engine, parts, and commit unchanged.");
                Check(shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy &&
                      !string.IsNullOrWhiteSpace(shell.Root.Q<Label>("engineActionError")?.text),
                    "Definite failure keeps an explicit retry and exposes its error in the owned dialog.");

                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("Succeeded", 15f, "direct engine install retry commits once");
            }
            finally { releaseTransaction.Set(); SqliteStateStore.FailureInjection = previousFailure; }

            Check(!shell.ModalOpen, "Successful direct engine install closes its confirmation.");
            var installedProfile = game.Profile;
            engine = installedProfile.engines.Single(item => item.instanceId == engineId);
            oldPart = installedProfile.parts.Single(part => part.instanceId == originalPiston.instanceId);
            spare = installedProfile.parts.Single(part => part.instanceId == spareId);
            var installedBinding = engine.slots.Single(binding => binding.slot == PartCategory.Pistons.ToString());
            var reopenedInstall = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, installedProfile.catalog);
            Check(ReferenceEquals(engineBeforeInstall, engine) && engine.instanceId == engineId && string.IsNullOrEmpty(engine.parentVehicleId) &&
                  installedBinding.partInstanceId == spareId && spare.location == PartLocation.Assembly && spare.ownerId == engineId &&
                  oldPart.location == PartLocation.Inventory && oldPart.condition.elements[0].health == .41f &&
                  oldPart.condition.elements[0].fault == ElementFault.Disabled && oldPart.condition.elements[0].severity == .28f &&
                  ReferenceEquals(profile, installedProfile) && JsonUtility.ToJson(spare.condition) == spareBefore,
                "Native Fit replaces the occupied slot without replacing the engine root or healing either real part.");
            Check(InventoryMoveOwnerFacts(reopenedInstall.LoadedProfile, engineId, oldPart.instanceId, spareId) ==
                  InventoryMoveOwnerFacts(installedProfile, engineId, oldPart.instanceId, spareId) &&
                  reopenedInstall.Commit == durableBaseline.Commit + 1 && InventoryMoveOperationCount() == 1 &&
                  InventoryMoveDurableOrder(spareId) == originalOrder,
                "Installed part identity, displacement condition, and root placement match after durable reopen.");
            InventoryMoveAssertNoEconomyChange(installedProfile, cashBefore, economyClockBefore,
                economyReceiptsBefore, marketBefore, holdsBefore, cartCountBefore, "install");

            // Remove the newly fitted actual spare. A lost acknowledgement keeps the
            // durable result fenced behind Check save; an interrupted reconciliation is
            // retried, then a same-revision condition edit forces explicit recovery.
            string partGroup = NativePartBrowser.Section(authoredSpareDefinition.category).ToString();
            yield return PartEngineClick(input, "engineGroup:" + partGroup);
            yield return InventoryMoveWaitForElement("engineRemove:" + spareId, 15f, "fitted spare appears in the expanded engine group");
            yield return PartEngineClick(input, "engineRemove:" + spareId);
            yield return InventoryMoveWaitForButton("dialogConfirm", true, 15f, "remove review enables after its native preview");
            Check(shell.ModalOpen && shell.Root.Q<Label>("modalTitle").text == "Remove part" &&
                  shell.Root.Q<Button>("dialogConfirm").Q<Label>().text == "Confirm",
                "Native Remove opens the explicit no-cost confirmation for the fitted real spare.");
            int afterCommitFaults = 0;
            int reconcileFaults = 0;
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "inventory-move:after-commit" && ++afterCommitFaults == 1)
                        throw new IOException("S09a injected lost direct-move commit acknowledgement.");
                };
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("CheckSave", 15f, "lost direct-move acknowledgement requires Check save");
                var durableRemoval = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, installedProfile.catalog);
                var durableEngine = durableRemoval.LoadedProfile.engines.Single(item => item.instanceId == engineId);
                var durablePart = durableRemoval.LoadedProfile.parts.Single(part => part.instanceId == spareId);
                Check(afterCommitFaults == 1 && shell.ModalOpen &&
                      shell.Root.Q<Button>("dialogConfirm").Q<Label>().text == "Check save" &&
                      durableEngine.instanceId == engineId &&
                      durableEngine.slots.All(binding => binding.slot != PartCategory.Pistons.ToString()) &&
                      durablePart.location == PartLocation.Inventory && durablePart.storageId == SharedInventory.Storage &&
                      durableRemoval.Commit == reopenedInstall.Commit + 1 && InventoryMoveOperationCount() == 2,
                    "Lost acknowledgement retains one exact durable removal and exposes Check save.");

                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "inventory-move:reconcile" && ++reconcileFaults == 1)
                        throw new IOException("S09a injected interrupted direct-move reconciliation.");
                };
                yield return Click(input, "dialogConfirm");
                float reconcileDeadline = Time.realtimeSinceStartup + 15f;
                while ((reconcileFaults == 0 || game.NativeInventoryMoveState.ToString() != "CheckSave") &&
                       Time.realtimeSinceStartup < reconcileDeadline) yield return null;
                Check(reconcileFaults == 1 && game.NativeInventoryMoveState.ToString() == "CheckSave" && shell.ModalOpen &&
                      shell.Root.Q<Button>("dialogConfirm").Q<Label>().text == "Check save",
                    "Interrupted reconciliation preserves the committed proof and keeps Check save available.");

                SqliteStateStore.FailureInjection = previousFailure;
                // Exercise same-revision stale detection on a real member field while the
                // owner is still fenced. Recover must reload the committed move exactly.
                var stalePart = game.Profile.parts.Single(part => part.instanceId == spareId);
                stalePart.condition.elements[0].health = .23f;
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("Recover", 15f, "same-revision stale owner requires Recover save");
                Check(shell.ModalOpen && shell.Root.Q<Button>("dialogConfirm").Q<Label>().text == "Recover save",
                    "Changed live member condition at the same revision is fenced behind Recover save.");
                yield return Click(input, "dialogConfirm");
                yield return InventoryMoveWaitForState("Succeeded", 15f, "explicit direct-move recovery completes");
            }
            finally { SqliteStateStore.FailureInjection = previousFailure; }

            Check(!shell.ModalOpen, "Explicit recovery closes the direct move dialog.");
            var finalProfile = game.Profile;
            engine = finalProfile.engines.Single(item => item.instanceId == engineId);
            oldPart = finalProfile.parts.Single(part => part.instanceId == originalPiston.instanceId);
            spare = finalProfile.parts.Single(part => part.instanceId == spareId);
            var reopenedRemoval = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, finalProfile.catalog);
            var reopenedEngine = reopenedRemoval.LoadedProfile.engines.Single(item => item.instanceId == engineId);
            var reopenedSpare = reopenedRemoval.LoadedProfile.parts.Single(part => part.instanceId == spareId);
            Check(engine.instanceId == engineId && string.IsNullOrEmpty(engine.parentVehicleId) &&
                  engine.slots.All(binding => binding.slot != PartCategory.Pistons.ToString()) &&
                  spare.location == PartLocation.Inventory && spare.storageId == SharedInventory.Storage &&
                  JsonUtility.ToJson(spare.condition) == spareBefore &&
                  oldPart.location == PartLocation.Inventory && JsonUtility.ToJson(oldPart.condition) == oldPartBefore,
                "Native Remove and Recover preserve the same engine root and exact removed/displaced part histories live.");
            Check(reopenedEngine.instanceId == engineId && string.IsNullOrEmpty(reopenedEngine.parentVehicleId) &&
                  reopenedEngine.slots.All(binding => binding.slot != PartCategory.Pistons.ToString()) &&
                  reopenedSpare.location == PartLocation.Inventory && reopenedSpare.storageId == SharedInventory.Storage &&
                  JsonUtility.ToJson(reopenedSpare.condition) == spareBefore &&
                  reopenedRemoval.Commit == reopenedInstall.Commit + 1 && InventoryMoveDurableOrder(spareId) == originalOrder &&
                  InventoryMoveOwnerFacts(reopenedRemoval.LoadedProfile, engineId, oldPart.instanceId, spareId) ==
                  InventoryMoveOwnerFacts(finalProfile, engineId, oldPart.instanceId, spareId),
                "Recovered remove has one durable revision and reopens with exact root, part identity and condition.");
            InventoryMoveAssertNoEconomyChange(finalProfile, cashBefore, economyClockBefore,
                economyReceiptsBefore, marketBefore, holdsBefore, cartCountBefore, "remove and recovery");
            Check(InventoryMoveEngineFacts(finalProfile.engines.Single(item => item.instanceId == engineId)) == engineFactsBefore,
                "Direct install/remove preserve all unrelated detached-engine identities, tune and fluids.");
            yield return Capture("s09a-direct-engine-moves");

            Check(game.CommitParts(finalProfile.revision, candidate => CartReservations.Capture(candidate, heldCarId, new[]
            {
                new PartCartLine { action = CartAction.Move, assetId = spareId, definitionId = authoredSpareDefinition.id,
                    destination = InventoryKind.Storage, destinationId = SharedInventory.Garage }
            })), "Fixture reserves the exact spare under a different car's draft.");
            var contested = game.Profile;
            long conflictCommit = contested.storageCommit;
            string conflictingHold = InventoryMoveHoldFacts(contested);
            yield return Click(input, "enginePrepare");
            yield return PartDialogClick(input, "engineFit:" + spareId);
            yield return InventoryMoveWaitForButton("dialogConfirm", true, 15f, "review still shows the selected spare before the durable hold check");
            yield return Click(input, "dialogConfirm");
            yield return InventoryMoveWaitForState("Failed", 15f, "authoritative hold on the exact spare rejects the move");
            var reopenedConflict = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, contested.catalog);
            Check(reopenedConflict.Commit == conflictCommit && InventoryMoveOperationCount() == 2 &&
                  InventoryMoveHoldFacts(reopenedConflict.LoadedProfile) == conflictingHold &&
                  reopenedConflict.LoadedProfile.parts.Single(item => item.instanceId == spareId).location == PartLocation.Inventory &&
                  shell.Root.Q<Label>("engineActionError").text.Contains("reserved in another cart"),
                "A conflicting durable hold survives with no ownership change, commit or operation receipt.");
            yield return Click(input, "dialogCancel");
            Check(!shell.ModalOpen, "The declined reservation conflict can be dismissed without reloading the garage.");

            foreach (string chassisId in game.Profile.cars.Select(car => car.chassisId).ToArray())
            {
                long saleAt = RuntimeEntropy.UtcNow.Ticks;
                bool sold = game.CommitParts(game.Profile.revision, candidate =>
                {
                    CartReservations.Clear(candidate);
                    var sale = Valuations.Capture(candidate, candidate.catalog, game.PricingPolicy,
                        ValuationKind.Chassis, chassisId, "recycler", saleAt);
                    PaidEconomy.Sell(candidate, candidate.catalog, game.PricingPolicy, sale, saleAt);
                });
                Check(sold, "Fixture sells one chassis through its own transaction: " + game.NativeNotice);
            }
            Check(game.Profile.cars.Count == 0 && game.Profile.SelectedCar == null,
                "Fixture clears the test hold and sells both chassis, leaving the stored engines and spare parts available.");
            var noCar = game.Profile;
            long noCarCommit = noCar.storageCommit;
            int noCarCash = noCar.cash;
            string noCarReceipts = InventoryMoveReceiptFacts(noCar);
            yield return Click(input, "navBuild");
            yield return Click(input, "partsEngines");
            yield return Click(input, "engineCard:" + engineId);
            yield return Click(input, "enginePrepare");
            yield return PartDialogClick(input, "engineFit:" + spareId);
            yield return InventoryMoveWaitForButton("dialogConfirm", true, 15f, "install is available without a reference car");
            yield return Click(input, "dialogConfirm");
            yield return InventoryMoveWaitForState("Succeeded", 15f, "install into an empty stored-engine slot succeeds with no owned car");
            var reopenedNoCar = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, noCar.catalog);
            Check(!shell.ModalOpen && ReferenceEquals(game.Profile, noCar) && reopenedNoCar.Commit == noCarCommit + 1 &&
                  reopenedNoCar.LoadedProfile.cars.Count == 0 && reopenedNoCar.LoadedProfile.cash == noCarCash &&
                  InventoryMoveReceiptFacts(reopenedNoCar.LoadedProfile) == noCarReceipts && InventoryMoveOperationCount() == 3 &&
                  reopenedNoCar.LoadedProfile.engines.Single(item => item.instanceId == engineId).slots.Any(binding => binding.partInstanceId == spareId),
                "Engine-only workshop install persists its exact part and operation without touching cash or adding a car.");
            yield return Capture("s09a-engine-only-workshop");
        }

        static long InventoryMoveOperationCount()
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true, create: false);
            return long.Parse(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE command_kind='InventoryMove'"),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        static long InventoryMoveDurableOrder(string partId)
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true, create: false);
            return long.Parse(db.Scalar("SELECT owned_order FROM part_hardware WHERE part_id=?", partId),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        IEnumerator InventoryMoveSeedSparseOrder(string soldId, string definitionId)
        {
            var owner = game.Profile;
            var rows = new[] { new PartCartLine { action = CartAction.SellPart, assetId = soldId, definitionId = definitionId } };
            long tick = RuntimeEntropy.UtcNow.Ticks;
            var quote = TypedCheckoutQuote.Issue(owner, rows, tick, game.Costs.quoteSeconds, game.PricingPolicy);
            var payment = new TypedCheckoutOperation(new TypedCheckoutCoordinator());
            Check(payment.TryBegin(owner, quote, rows, tick, game.PricingPolicy, out var error),
                "Fixture starts a typed sale of the preceding loose part: " + error);
            float deadline = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < deadline)
            {
                payment.Poll();
                if (payment.State == TypedCheckoutCoordinatorState.ReadyToPrepare)
                    Check(payment.TryStartAssembly(out error), "Fixture assembles the sparse-order sale: " + error);
                else if (payment.State == TypedCheckoutCoordinatorState.ReadyToApplyPatch)
                    Check(payment.TryPrepareAndCommit(out error), "Fixture saves the sparse-order sale: " + error);
                else if (payment.State == TypedCheckoutCoordinatorState.CommittedAwaitingHandling)
                {
                    Check(payment.TryPublish(out error) && owner.parts.All(part => part.instanceId != soldId),
                        "Fixture sale publishes without renumbering the surviving parts: " + error);
                    yield break;
                }
                else if (payment.State == TypedCheckoutCoordinatorState.Terminal || payment.State == TypedCheckoutCoordinatorState.OutcomeUnknown)
                    throw new InvalidOperationException("Fixture sale did not commit: " + payment.Outcome?.Error);
                yield return null;
            }
            throw new InvalidOperationException("Fixture sale timed out.");
        }

        IEnumerator InventoryMoveWaitForButton(string id, bool enabled, float seconds, string label)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while ((shell.Root.Q<Button>(id) == null || shell.Root.Q<Button>(id).enabledInHierarchy != enabled) &&
                   Time.realtimeSinceStartup < deadline)
                yield return null;
            var button = shell.Root.Q<Button>(id);
            Check(button != null && button.enabledInHierarchy == enabled,
                label + " · actual=" + (button == null ? "missing" : button.enabledInHierarchy.ToString()));
        }

        IEnumerator InventoryMoveWaitForElement(string id, float seconds, string label)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (shell.Root.Q(id) == null && Time.realtimeSinceStartup < deadline) yield return null;
            Check(shell.Root.Q(id) != null, label);
        }

        IEnumerator InventoryMoveWaitForState(string expected, float seconds, string label)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (game.NativeInventoryMoveState.ToString() != expected && Time.realtimeSinceStartup < deadline)
                yield return new WaitForSecondsRealtime(.05f);
            Check(game.NativeInventoryMoveState.ToString() == expected,
                label + " · actual=" + game.NativeInventoryMoveState + " · " + game.NativeInventoryMoveStatus);
        }

        static string InventoryMoveEngineFacts(EngineAssemblyInstance engine)
            => string.Join("|", engine.instanceId, engine.vehicleDefinitionId, engine.parentVehicleId,
                engine.storageId, engine.customName, JsonUtility.ToJson(engine.tune), JsonUtility.ToJson(engine.fluids),
                string.Join(",", engine.slots.Where(binding => binding.slot != PartCategory.Pistons.ToString())
                    .Select(binding => binding.slot + "=" + binding.partInstanceId).OrderBy(value => value, StringComparer.Ordinal)));

        static string InventoryMoveOwnerFacts(PlayerProfile profile, string engineId, string oldPartId, string spareId)
        {
            var engine = profile.engines.Single(item => item.instanceId == engineId);
            var oldPart = profile.parts.Single(part => part.instanceId == oldPartId);
            var spare = profile.parts.Single(part => part.instanceId == spareId);
            return InventoryMoveEngineFacts(engine) + "|" + string.Join(",", engine.slots.Select(binding => binding.slot + "=" + binding.partInstanceId)) + "|" +
                JsonUtility.ToJson(oldPart) + "|" + JsonUtility.ToJson(spare);
        }

        static string InventoryMoveHoldFacts(PlayerProfile profile)
            => string.Join("|", JsonUtility.ToJson(profile.inventory.cart),
                string.Join(",", profile.inventory.market.parts.Select(row => (row.definitions == null ? "" : string.Join("+", row.definitions)) +
                    "=" + row.units + ":" + row.initialUnits + ":" + row.deliveryPercent + ":" + row.discovered)),
                string.Join(",", profile.inventory.market.engines.Select(row => row.id + "=" + row.quantity)));

        static string InventoryMoveReceiptFacts(PlayerProfile profile)
            => string.Join("|", profile.economyReceipts.Select(receipt => JsonUtility.ToJson(receipt)));

        void InventoryMoveAssertNoEconomyChange(PlayerProfile profile, int cash, long economyClock,
            string receipts, string market, string holds, int cartCount, string action)
        {
            Check(profile.cash == cash && profile.lastEconomyUtcTicks == economyClock &&
                  InventoryMoveReceiptFacts(profile) == receipts,
                "Direct " + action + " creates no cost, cash change or economy receipt.");
            Check(JsonUtility.ToJson(profile.inventory.market) == market &&
                  InventoryMoveHoldFacts(profile) == holds && game.CartCount == cartCount && cartCount == 0 &&
                  CartReservations.Active(profile),
                "Direct " + action + " leaves market stock, cart rows and reservation holds unchanged.");
        }
#endif
    }
}
