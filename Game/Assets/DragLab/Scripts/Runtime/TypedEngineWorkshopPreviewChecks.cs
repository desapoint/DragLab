#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Independent Editor characterization of the typed EngineWorkshop preview.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string TypedEngineWorkshopReportFlag = "-draglabEngineWorkshopReportFolder";

        public static void RunTypedEngineWorkshopPreview() => RunTypedEngineWorkshopPreviewCore(false);

        public static void RunTypedEngineWorkshopCartRegressions() => RunTypedEngineWorkshopPreviewCore(true);

        static void RunTypedEngineWorkshopPreviewCore(bool cartRegressions)
        {
            string folder = TypedEngineWorkshopReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) =>
            {
                if (!passed) Debug.LogError("S06D2B1ENGINE|assertion-failed|" + label);
            }, folder, true);
            trace.Add(cartRegressions ? "S06D2B1_TYPED_ENGINE_WORKSHOP_CART_REGRESSIONS_V1" : "S06D2B1_TYPED_ENGINE_WORKSHOP_PREVIEW_V1");
            trace.Add("reference=LegacyEngineWorkshopPreviewReference@cb55eba;candidate=OrderedCartQueryProjection.PreviewEngineWorkshop;runtime-json=must-be-zero");
            try
            {
                if (cartRegressions)
                {
                    RunWholeEngineMove((passed, label) => trace.Assert(passed, label), folder);
                    trace.Add("ENGINE_CART_REGRESSIONS|completed|scope=existing whole-engine-move affected regression vectors");
                }
                else
                {
                    RunEngineWorkshopPreviewCases(trace);
                }
                if (trace.Text.ToString().IndexOf("OPEN|", StringComparison.Ordinal) >= 0)
                    trace.Assert(false, "all authored EngineWorkshop fixtures required by the focused checkpoint were available");
            }
            catch (Exception error)
            {
                trace.Assert(false, "Typed EngineWorkshop runner caught " + error.GetType().FullName + " | " + error.Message);
                trace.Add("RUNNER_EXCEPTION|" + error);
            }
            finally
            {
                trace.Add("RESULT|" + (trace.Failures == 0 ? "PASS" : "FAIL") + "|assertions=" + trace.Assertions + ";failures=" + trace.Failures);
                File.WriteAllText(Path.Combine(folder, cartRegressions
                    ? "S06D2B1_TYPED_ENGINE_WORKSHOP_CART_REGRESSIONS.txt" : "S06D2B1_TYPED_ENGINE_WORKSHOP_PREVIEW.txt"),
                    trace.Text.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
            }
            if (trace.Failures != 0)
                throw new InvalidOperationException("Typed EngineWorkshop preview checks failed: " + trace.Failures + " assertion(s). Report: " + folder);
        }

        static string TypedEngineWorkshopReportFolder()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == TypedEngineWorkshopReportFlag && i + 1 < args.Length) return args[i + 1];
                if (args[i].StartsWith(TypedEngineWorkshopReportFlag + "=", StringComparison.Ordinal))
                    return args[i].Substring(TypedEngineWorkshopReportFlag.Length + 1);
            }
            throw new ArgumentException("Pass an isolated report path with " + TypedEngineWorkshopReportFlag + " <folder>.");
        }

        static void RunEngineWorkshopPreviewCases(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string selectedId, 20261111u);
            var selected = owner.cars.Single(car => car.instanceId == selectedId);
            var attached = owner.engines.Single(engine => engine.instanceId == selected.engineAssemblyId);
            CompareEngineWorkshopPreview(trace, "attached-same-target-no-op-detail", owner, attached.instanceId,
                selectedId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Detail,
                requireSuccess: true, expectedIncomingId: attached.instanceId, expectedRetainedId: null);
            var runNoOpOwner = CartPreviewLiteralTestClone.Copy(owner);
            runNoOpOwner.runCheckpoints.Add(new RunCheckpoint { runId = "typed-engine-active-no-op", ownedVehicleId = selectedId, settled = false });
            CompareEngineWorkshopPreview(trace, "attached-same-target-active-run-no-op", runNoOpOwner, attached.instanceId,
                selectedId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: attached.instanceId, expectedRetainedId: null);
            CompareEngineWorkshopPreview(trace, "omitted-cart-is-empty", owner, attached.instanceId,
                selectedId, null, EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: attached.instanceId, expectedRetainedId: null);

            if (!GraphCreateSameModelPair(owner, out var donor, out var target, out string reason))
            {
                trace.Add("OPEN|stored-engine-replacement|" + reason);
                trace.Assert(false, "actual authored same-model pair is available for stored-engine replacement");
                return;
            }
            string donorId = donor.instanceId, targetId = target.instanceId;
            string donorAttachedEngineId = donor.engineAssemblyId;
            CompareEngineWorkshopPreview(trace, "attached-engine-still-on-donor-cannot-swap", owner, donorAttachedEngineId,
                targetId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedError: "Detach the engine before editing its stored assembly.");
            SetWorkshopPistonWear(owner, donor, .69f, 1432.25);
            SetWorkshopPistonWear(owner, target, .84f, 2635.5);
            var incoming = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(owner, donorId);
            var retained = owner.engines.Single(engine => engine.instanceId == target.engineAssemblyId);
            CompareEngineWorkshopPreview(trace, "stored-engine-replaces-installed", owner, incoming.instanceId,
                targetId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: incoming.instanceId, expectedRetainedId: retained.instanceId);

            CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(owner, targetId);
            CompareEngineWorkshopPreview(trace, "stored-engine-to-empty-compatible-target", owner, incoming.instanceId,
                targetId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: incoming.instanceId, expectedRetainedId: null);

            CartPreviewCharacterizationFixtures.CreateNormalized(out var runOwner, out _, 20261114u);
            if (!GraphCreateSameModelPair(runOwner, out var runDonor, out var runTarget, out string runReason))
            {
                trace.Add("OPEN|unsettled-run-stored-engine-guard|" + runReason);
                trace.Assert(false, "actual authored same-model pair exists for unsettled run guard");
                return;
            }
            string runEngineId = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(runOwner, runDonor.instanceId).instanceId;
            runOwner.runCheckpoints.Add(new RunCheckpoint { runId = "typed-engine-active-run", ownedVehicleId = runTarget.instanceId, settled = false });
            CompareEngineWorkshopPreview(trace, "unsettled-run-stored-engine-guard", runOwner, runEngineId,
                runTarget.instanceId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedError: "Close the active run first.");

            CartPreviewCharacterizationFixtures.CreateNormalized(out var jobOwner, out _, 20261115u);
            if (!GraphCreateSameModelPair(jobOwner, out var jobDonor, out var jobTarget, out string jobReason))
            {
                trace.Add("OPEN|garage-job-target-guard|" + jobReason);
                trace.Assert(false, "actual authored same-model pair exists for garage job guard");
                return;
            }
            string jobEngineId = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(jobOwner, jobDonor.instanceId).instanceId;
            GarageBusiness.Assign(jobOwner, new GarageBusinessPolicy(), jobTarget.instanceId, "photo-session",
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            CompareEngineWorkshopPreview(trace, "garage-job-target-guard", jobOwner, jobEngineId,
                jobTarget.instanceId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedError: "Car and installed components reserved by garage job; claim or cancel it first.");

            CartPreviewCharacterizationFixtures.CreateNormalized(out var rebuildOwner, out _, 20261116u);
            if (!GraphCreateSameModelPair(rebuildOwner, out var rebuildDonor, out var rebuildTarget, out string rebuildReason))
            {
                trace.Add("OPEN|active-rebuild-target-guard|" + rebuildReason);
                trace.Assert(false, "actual authored same-model pair exists for rebuild guard");
                return;
            }
            string rebuildEngineId = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(rebuildOwner, rebuildDonor.instanceId).instanceId;
            rebuildTarget.engineRebuild = EngineRebuilds.Quote(rebuildOwner, rebuildTarget,
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            CompareEngineWorkshopPreview(trace, "active-rebuild-target-guard", rebuildOwner, rebuildEngineId,
                rebuildTarget.instanceId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedError: "Engine reserved at rebuild shop; collect it before modifying/racing this car.");
            CompareEngineWorkshopPreview(trace, "missing-engine-precedes-stale-target", owner, "missing-engine-preview-id",
                "missing-engine-preview-target", Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedError: "Engine no longer exists.");
            CompareEngineWorkshopPreview(trace, "total-failure-precedes-swap", owner, incoming.instanceId,
                targetId, new[] { new PartCartLine { action = CartAction.SellPart, assetId = "missing-preview-sale-asset", quantity = 1 } },
                EngineWorkshopPreviewView.Swap, requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedStage: EngineWorkshopPreviewStage.Total);
            CompareEngineWorkshopPreview(trace, "null-cart-row-total-failure", owner, incoming.instanceId,
                targetId, new PartCartLine[] { null }, EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedStage: EngineWorkshopPreviewStage.Total);

            CartPreviewCharacterizationFixtures.CreateNormalized(out var mismatchOwner, out _, 20261113u);
            var mismatchDonor = mismatchOwner.SelectedCar;
            string mismatchEngineId = mismatchDonor.engineAssemblyId;
            CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(mismatchOwner, mismatchDonor.instanceId);
            var mismatchTarget = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(mismatchOwner);
            CompareEngineWorkshopPreview(trace, "incompatible-authored-mounts", mismatchOwner, mismatchEngineId,
                mismatchTarget.instanceId, Array.Empty<PartCartLine>(), EngineWorkshopPreviewView.Swap,
                requireSuccess: false, expectedIncomingId: null, expectedRetainedId: null,
                expectedError: "Engine mounts are incompatible with this chassis.");

            // Ordered cart transfer attaches the requested engine before the swap phase. The later
            // same-target branch must preserve it without requiring a Stored engine.
            CartPreviewCharacterizationFixtures.CreateNormalized(out var transferOwner, out _, 20261112u);
            if (!GraphCreateSameModelPair(transferOwner, out var transferDonor, out var transferTarget, out string transferReason))
            {
                trace.Add("OPEN|cart-attaches-requested-engine-to-destination|" + transferReason);
                trace.Assert(false, "actual authored same-model pair exists for retained cart row transfer");
                return;
            }
            CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(transferOwner, transferTarget.instanceId);
            string transferEngineId = transferDonor.engineAssemblyId;
            VehicleCollection.Select(transferOwner, transferDonor.instanceId);
            var transferRow = new PartCartLine { action = CartAction.Move, assetId = transferEngineId,
                definitionId = transferOwner.engines.Single(engine => engine.instanceId == transferEngineId).vehicleDefinitionId,
                destination = InventoryKind.Car, destinationId = transferTarget.instanceId };
            CompareEngineWorkshopPreview(trace, "cart-attaches-requested-engine-to-destination", transferOwner,
                transferEngineId, transferTarget.instanceId, new[] { transferRow }, EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: transferEngineId, expectedRetainedId: null);
            RunOrderSensitiveEngineWorkshopCart(trace);

            CartPreviewCharacterizationFixtures.CreateNormalized(out var selectedOwner, out _, 20261117u);
            if (!GraphCreateSameModelPair(selectedOwner, out var selectedDonor, out var selectedTarget, out string selectedReason))
            {
                trace.Add("OPEN|selected-car-cart-row-different-swap-target|" + selectedReason);
                trace.Assert(false, "actual authored same-model pair exists for selected car/destination split");
                return;
            }
            var tireOffer = FindOffer(selectedOwner, selectedDonor, PartCategory.Tires, false);
            if (tireOffer == null)
            {
                trace.Add("OPEN|selected-car-cart-row-different-swap-target|no actual authored tire offer");
                trace.Assert(false, "actual authored tire offer exists for ordered selected-car cart row");
                return;
            }
            string movedTireId = PartOperations.Buy(selectedOwner, selectedOwner.catalog, selectedDonor.instanceId,
                tireOffer.id, true);
            string selectedIncomingId = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(selectedOwner,
                selectedDonor.instanceId).instanceId;
            var selectedRow = new PartCartLine { action = CartAction.Move, assetId = movedTireId, quantity = 1,
                destination = InventoryKind.Storage, destinationId = SharedInventory.Storage };
            CompareEngineWorkshopPreview(trace, "selected-car-cart-row-different-swap-target", selectedOwner,
                selectedIncomingId, selectedTarget.instanceId, new[] { selectedRow }, EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: selectedIncomingId, expectedRetainedId: selectedTarget.engineAssemblyId);

            CartPreviewCharacterizationFixtures.CreateNormalized(out var heldOwner, out _, 20261119u);
            if (!GraphCreateSameModelPair(heldOwner, out var heldSelected, out var heldTarget, out string heldReason))
            {
                trace.Add("OPEN|exact-held-new-stock-cart-row|" + heldReason);
                trace.Assert(false, "actual authored same-model pair exists for held stock cart row");
                return;
            }
            var sameModelListing = heldOwner.vehicleStock.listings.FirstOrDefault(item => item != null && !item.used &&
                item.model == heldSelected.vehicleId && item.price > 0 && item.stock != null);
            if (sameModelListing == null)
            {
                trace.Add("OPEN|exact-held-new-stock-cart-row|no further actual same-model new-car offer");
                trace.Assert(false, "actual authored offer exists for third same-model engine donor");
                return;
            }
            string heldDonorId = VehicleCollection.Buy(heldOwner, heldOwner.catalog, sameModelListing);
            var heldDonor = heldOwner.cars.Single(car => car.instanceId == heldDonorId);
            VehicleCollection.Select(heldOwner, heldSelected.instanceId);
            string heldEngineId = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(heldOwner, heldDonorId).instanceId;
            var heldOffer = heldOwner.catalog.parts.Where(definition => definition != null &&
                    definition.category == PartCategory.Tires && heldOwner.catalog.Fits(heldOwner.catalog.Spec(heldSelected.vehicleId), definition))
                .OrderBy(definition => definition.id, StringComparer.Ordinal)
                .FirstOrDefault(definition => heldOwner.inventory.market.parts.Any(stock => stock != null &&
                    stock.units >= InventoryUnits.Count(heldOwner, heldSelected, definition) &&
                    stock.definitions.Contains(definition.id)));
            if (heldOffer == null)
            {
                trace.Add("OPEN|exact-held-new-stock-cart-row|no actual authored new tire-set offer");
                trace.Assert(false, "actual authored stocked tire set exists for exact held cart row");
                return;
            }
            var heldRow = new PartCartLine { action = CartAction.NewSet, definitionId = heldOffer.id,
                quantity = 1, install = true };
            CartReservations.Capture(heldOwner, heldSelected.instanceId, new[] { heldRow });
            int heldUnits = CartReservations.Held(heldOwner, heldOffer);
            int requiredUnits = InventoryUnits.Count(heldOwner, heldSelected, heldOffer);
            trace.Assert(CartReservations.Matches(heldOwner, heldSelected.instanceId, new[] { heldRow }) && heldUnits > 0,
                "actual current new-part stock is held by the exact selected-car cart row");
            trace.Assert(heldUnits == requiredUnits,
                "persisted hold covers the full authored set quantity for the selected cart row");
            var heldPreview = CompareEngineWorkshopPreview(trace, "exact-held-new-stock-cart-row", heldOwner, heldEngineId,
                heldTarget.instanceId, new[] { heldRow }, EngineWorkshopPreviewView.Swap,
                requireSuccess: true, expectedIncomingId: heldEngineId, expectedRetainedId: heldTarget.engineAssemblyId);
            var heldQuoteOwner = CartPreviewLiteralTestClone.Copy(heldOwner);
            var heldQuote = PartCart.Quote(heldQuoteOwner, heldSelected.instanceId, new[] { heldRow },
                CartPreviewCharacterizationFixtures.FixedNowTicks, 60, ValuationPolicy.Defaults());
            int heldDeliveryFee = PartCart.DeliveryFee(CartPreviewLiteralTestClone.Copy(heldOwner), heldSelected.instanceId,
                new[] { heldRow });
            trace.Assert(heldPreview?.Total == heldQuote.total && heldDeliveryFee >= 0,
                "held-stock preview Total matches the explicit checkout quote and its independent delivery-fee calculation");

            CartPreviewCharacterizationFixtures.CreateNormalized(out var incompleteOwner, out _, 20261118u);
            if (!GraphCreateSameModelPair(incompleteOwner, out var incompleteDonor, out var incompleteTarget, out string incompleteReason))
            {
                trace.Add("OPEN|stored-incomplete-engine|" + incompleteReason);
                trace.Assert(false, "actual authored same-model pair exists for incomplete stored engine");
                return;
            }
            var incompleteEngine = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(incompleteOwner,
                incompleteDonor.instanceId);
            string missingSlot = incompleteEngine.slots.FirstOrDefault()?.slot;
            if (string.IsNullOrWhiteSpace(missingSlot) || !Enum.TryParse(missingSlot, out PartCategory missingCategory))
            {
                trace.Add("OPEN|stored-incomplete-engine|stored authored engine has no removable fitted component");
                trace.Assert(false, "actual stored engine contains a removable authored component");
                return;
            }
            AssemblyOperations.RemovePart(incompleteOwner, incompleteEngine.instanceId, missingCategory);
            var incompleteResult = CompareEngineWorkshopPreview(trace, "stored-incomplete-engine-remains-not-ready", incompleteOwner,
                incompleteEngine.instanceId, incompleteTarget.instanceId, Array.Empty<PartCartLine>(),
                EngineWorkshopPreviewView.Swap, requireSuccess: true, expectedIncomingId: incompleteEngine.instanceId,
                expectedRetainedId: incompleteTarget.engineAssemblyId);
            trace.Assert(incompleteResult?.Drivable == false && incompleteResult.ReadinessErrors.Length > 0,
                "stored incomplete engine attaches but its ordered readiness errors remain visible");

            RunEngineWorkshopNoTargetAndCapture(trace, owner, incoming.instanceId, targetId);
        }

        static void SetWorkshopPistonWear(PlayerProfile owner, OwnedCar car, float health, double distanceM)
        {
            var binding = car.installed.slots.Single(slot => slot.slot == nameof(PartCategory.Pistons));
            var condition = owner.parts.Single(part => part.instanceId == binding.partInstanceId).condition;
            condition.distanceM = distanceM;
            condition.runningSeconds = distanceM / 4;
            var piston = condition.elements[0];
            piston.health = health;
            piston.wearRemainder = .0001;
            piston.fault = ElementFault.CompressionLeak;
            piston.severity = .08f;
            EngineElementService.RefreshAggregate(condition);
        }

        static void RunOrderSensitiveEngineWorkshopCart(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out _, 20261120u);
            if (!GraphCreateSameModelPair(owner, out var donor, out var target, out string reason))
            {
                trace.Add("OPEN|ordered-engine-and-part-rows|" + reason);
                return;
            }
            var definition = FindOffer(owner, target, PartCategory.Pistons, false);
            if (definition == null)
            {
                trace.Add("OPEN|ordered-engine-and-part-rows|compatible authored piston offer unavailable");
                return;
            }
            string incomingId = donor.engineAssemblyId;
            string oldEngineId = target.engineAssemblyId;
            string partId = PartOperations.Buy(owner, owner.catalog, target.instanceId, definition.id, false);
            VehicleCollection.Select(owner, target.instanceId);
            var detach = new PartCartLine { action = CartAction.Move, assetId = oldEngineId,
                destination = InventoryKind.Storage, destinationId = SharedInventory.Storage };
            var attach = new PartCartLine { action = CartAction.Move, assetId = incomingId,
                destination = InventoryKind.Car, destinationId = target.instanceId };
            var install = new PartCartLine { action = CartAction.Move, assetId = partId, definitionId = definition.id,
                destination = InventoryKind.Car, destinationId = target.instanceId };
            var plan = CompareEngineWorkshopPreview(trace, "ordered-engine-and-part-rows", owner, incomingId,
                target.instanceId, new[] { detach, attach, install }, EngineWorkshopPreviewView.Swap, true, incomingId, null);
            trace.Assert(plan?.Proposed?.Build.Components.Any(component => component.Category == PartCategory.Pistons &&
                component.Identity.ExistingId == partId) == true,
                "cart replay installs the actual stored piston set on the cart-attached incoming engine");
            CompareEngineWorkshopPreview(trace, "reversed-engine-rows-fail-before-part-install", owner, incomingId,
                target.instanceId, new[] { attach, detach, install }, EngineWorkshopPreviewView.Swap, false, null, null,
                expectedError: "Detach the current engine first.", expectedStage: EngineWorkshopPreviewStage.Total);
        }

        static EngineWorkshopPreviewResult CompareEngineWorkshopPreview(Trace trace, string label, PlayerProfile source, string engineId,
            string targetId, PartCartLine[] rows, EngineWorkshopPreviewView view, bool requireSuccess,
            string expectedIncomingId, string expectedRetainedId, string expectedError = null,
            EngineWorkshopPreviewStage? expectedStage = null)
        {
            var candidateOwner = CartPreviewLiteralTestClone.Copy(source);
            var legacyOwner = CartPreviewLiteralTestClone.Copy(source);
            string sourceBefore = SourceSnapshot(candidateOwner), catalogBefore = CatalogSnapshot(candidateOwner);
            object[] referencesBefore = C0ProfileReferences(candidateOwner);
            string callerBefore = SourceSnapshot(source), callerCatalogBefore = CatalogSnapshot(source);
            object[] callerReferencesBefore = C0ProfileReferences(source);
            string rowsBefore = RowsSnapshot(rows);
            var input = CartQueryInput.Capture(rows);
            string capturedBefore = RowsSnapshot(input.ToOwnedLines());
            string selectedId = source.SelectedCar?.instanceId;
            string expectedCurrentId = source.cars.FirstOrDefault(car => car.instanceId == targetId)?.engineAssemblyId;
            if (string.IsNullOrEmpty(expectedCurrentId)) expectedCurrentId = null;
            long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            var randomBefore = UnityEngine.Random.state;
            EngineWorkshopPreviewResult result = null;
            RuntimeEntropy.IdentityObservation identities = null;
            using (identities = RuntimeEntropy.BeginIdentityObservation())
            using (RuntimeDataEncodingProbe.Measure("typed-engine-workshop/" + label))
            {
                result = OrderedCartQueryProjection.PreviewEngineWorkshop(candidateOwner, engineId, targetId,
                    input, L1DQueryEmptyReservations(),
                    new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), view);
            }
            long jsonDelta = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount - jsonBefore;
            PlayerProfile expected = null;
            Exception legacyError = null;
            try { expected = LegacyEngineWorkshopPreviewReference.Preview(legacyOwner, engineId, targetId, rows, CartPreviewCharacterizationFixtures.FixedNowTicks); }
            catch (Exception error) { legacyError = error; }

            int? expectedTotal = null;
            Exception totalError = null;
            if (rows != null && rows.Length > 0)
            {
                try { expectedTotal = LegacyCartPreviewOracle.Total(CartPreviewLiteralTestClone.Copy(source), selectedId, rows,
                    now: CartPreviewCharacterizationFixtures.FixedNowTicks); }
                catch (Exception error) { totalError = error; }
            }

            bool succeeded = result != null && result.Failure == null;
            trace.Assert(succeeded == requireSuccess && (legacyError == null) == requireSuccess,
                label + " / typed and frozen reference reach the intended success or failure branch");
            if (!requireSuccess && expectedError != null)
                trace.Assert(result?.Failure?.ErrorMessage == expectedError && legacyError?.Message == expectedError &&
                    (!expectedStage.HasValue || result.Stage == expectedStage.Value),
                    label + " / exact first guard and expected failure stage are retained");
            if (!requireSuccess && expectedStage.HasValue)
                trace.Assert(result?.Stage == expectedStage.Value && result?.Failure != null,
                    label + " / failure stops at expected " + expectedStage.Value + " stage");
            if (!requireSuccess && expectedStage == EngineWorkshopPreviewStage.Total)
                trace.Assert(totalError != null && result?.Failure?.ErrorMessage == totalError.Message &&
                    result.Failure.ErrorType == totalError.GetType().FullName && result.Current == null &&
                    result.Proposed == null && result.Total == null,
                    label + " / Total first error and pre-inspection stage outputs are exact");
            if (rows != null && rows.Length > 0)
                trace.Assert((expectedTotal.HasValue && result?.Total == expectedTotal) ||
                    (!expectedTotal.HasValue && result?.Total == null && totalError != null),
                    label + " / independent legacy Total value or failure is exact");
            trace.Assert(result != null && result.TargetCarId == targetId && result.RequestedEngineId == engineId &&
                result.CartCarId == (rows == null || rows.Length == 0 ? null : selectedId), label + " / requested target, engine and selected-cart identities are exact");
            if (succeeded && expected != null)
            {
                var expectedTarget = expected.cars.Single(car => car.instanceId == targetId);
                trace.Assert(expectedTarget.engineAssemblyId == expectedIncomingId,
                    label + " / frozen legacy fixture reaches expected attached engine identity");
                trace.Assert(result.IncomingEngine != null && result.IncomingEngine.InstanceId.ExistingId == expectedIncomingId,
                    label + " / typed incoming engine retains the exact physical identity");
                trace.Assert((result.RetainedEngine?.InstanceId.ExistingId) == expectedRetainedId,
                    label + " / typed retained engine identity matches the detached target engine");
                trace.Assert(result.Proposed != null && result.Proposed.TargetCarId == targetId &&
                    result.Proposed.EngineIdentity?.ExistingId == expectedIncomingId,
                    label + " / Proposed describes the requested destination and incoming engine");
                var expectedIncoming = expected.engines.Single(engine => engine.instanceId == expectedIncomingId);
                trace.Assert(result.IncomingEngine.Slots.Select(binding => (binding.Slot, binding.PartId.ExistingId))
                    .SequenceEqual(expectedIncoming.slots.Select(binding => (binding.slot, binding.partInstanceId))),
                    label + " / incoming assembly binding records match the frozen attachment");
                trace.Assert(TypedCanonical(result.IncomingEngine.Tune, new System.Collections.Generic.Dictionary<string, string>()) ==
                    TypedCanonical(expectedIncoming.tune == null ? null : new CartApplyTuneSnapshot(expectedIncoming.tune), new System.Collections.Generic.Dictionary<string, string>()) &&
                    TypedCanonical(result.IncomingEngine.Fluids, new System.Collections.Generic.Dictionary<string, string>()) ==
                    TypedCanonical(expectedIncoming.fluids == null ? null : new CartApplyFluidSnapshot(expectedIncoming.fluids), new System.Collections.Generic.Dictionary<string, string>()),
                    label + " / incoming engine tune and fluid state retain exact physical values");
                trace.Assert(TypedCanonical(result.Proposed.StartingFuel, new System.Collections.Generic.Dictionary<string, string>()) ==
                    TypedCanonical(new CartApplyFuelSnapshot(expectedTarget.fuel), new System.Collections.Generic.Dictionary<string, string>()) &&
                    TypedCanonical(result.Proposed.StartingFluids, new System.Collections.Generic.Dictionary<string, string>()) ==
                    TypedCanonical(new CartApplyFluidSnapshot(expectedTarget.fluids), new System.Collections.Generic.Dictionary<string, string>()),
                    label + " / destination chassis fuel and fluids remain exact");
                var expectedBindings = expectedTarget.installed.slots.OrderBy(slot => slot.slot, StringComparer.Ordinal)
                    .Select(slot => slot.slot + "|" + expected.parts.Single(part => part.instanceId == slot.partInstanceId).definitionId + "|" + slot.partInstanceId).ToArray();
                var proposedBindings = result.Proposed.Build.Components.OrderBy(component => component.Slot, StringComparer.Ordinal)
                    .Select(component => component.Slot + "|" + component.DefinitionId + "|" + component.Identity.ExistingId).ToArray();
                trace.Assert(proposedBindings.SequenceEqual(expectedBindings),
                    label + " / Proposed fitted members preserve slot, authored definition and physical identity");
                bool proposedPartFactsMatch = true;
                foreach (var component in result.Proposed.Build.Components)
                {
                    var expectedPart = expected.parts.Find(part => part.instanceId == component.Identity.ExistingId);
                    if (expectedPart == null || !EngineWorkshopPartFactsMatch(trace, label + "/proposed",
                        component.Part, expectedPart, source))
                        proposedPartFactsMatch = false;
                }
                trace.Assert(proposedPartFactsMatch, label + " / Proposed preserves exact fitted part condition and member identities");
                if (expectedCurrentId != null)
                    trace.Assert(result.Current != null && result.Current.EngineIdentity?.ExistingId == expectedCurrentId,
                        label + " / Current retains the original destination engine identity");
                var expectedCurrentCar = source.cars.FirstOrDefault(car => car.instanceId == targetId);
                var expectedCurrent = expectedCurrentId == null || expectedCurrentCar == null ? null :
                    L1DQueryCaptureInspection(InspectionBuild.Capture(source, expectedCurrentCar), false);
                var expectedProposedCar = expected.cars.Single(car => car.instanceId == targetId);
                var expectedProposed = L1DQueryCaptureInspection(InspectionBuild.Capture(expected, expectedProposedCar), false);
                var expectedHealthy = CartHealthyExpected(expected, targetId, false);
                trace.Assert((result.Current != null) == (expectedCurrent != null) &&
                    (result.Proposed != null) == (expectedProposed != null) && result.Healthy != null,
                    label + " / Current, Proposed and no-wear output stage presence is exact");
                if (expectedCurrent != null)
                    trace.Assert(L1DInspectionProjectionMatches(result.Current.Inspection, expectedCurrent), label + " / Current inspection equals the frozen destination");
                trace.Assert(L1DInspectionProjectionMatches(result.Proposed.Inspection, expectedProposed), label + " / Proposed inspection equals frozen attached state");
                trace.Assert(L1DInspectionProjectionMatches(result.Healthy.Inspection, expectedHealthy), label + " / no-wear inspection equals frozen attached state after wear reset");
                var requestedViews = view == EngineWorkshopPreviewView.Detail
                    ? InspectionStatViews.TuningSummary | InspectionStatViews.Full : InspectionStatViews.TuningSummary;
                var expectedStats = InspectionStatPresentation.Capture(targetId,
                    expectedCurrent ?? expectedProposed, expectedCurrent == null ? null : expectedProposed,
                    new InspectionStatRequest(requestedViews));
                trace.Assert(result.Stats != null && result.Stats.TargetCarId == targetId &&
                    result.Stats.HasProposed == expectedStats.HasProposed &&
                    TypedBlockStatsCanonical(result.Stats) == TypedBlockStatsCanonical(expectedStats),
                    label + " / exact requested stats views and values match frozen inspection pair");
                trace.Assert(result.Drivable.HasValue == (view == EngineWorkshopPreviewView.Swap) && result.ReadinessErrors != null,
                    label + " / readiness is requested only for the swap view");
                if (result.ReadinessErrors.Length > 0)
                {
                    var exposedErrors = result.ReadinessErrors;
                    string firstError = exposedErrors[0];
                    exposedErrors[0] = "mutated-check-copy";
                    trace.Assert(result.ReadinessErrors[0] == firstError,
                        label + " / ReadinessErrors returns a defensive array");
                }
                if (view == EngineWorkshopPreviewView.Swap)
                {
                    var expectedReadiness = MechanicsOwnership.Resolve(expected, expectedTarget, expected.catalog);
                    trace.Assert(result.Drivable == expectedReadiness.Drivable &&
                        result.ReadinessErrors.SequenceEqual(expectedReadiness.errors),
                        label + " / installed-build readiness and ordered errors match frozen profile");
                }
                var retainedParts = result.RetainedParts;
                trace.Assert(expectedRetainedId == null ? retainedParts != null && retainedParts.Length == 0 : retainedParts != null && retainedParts.Length > 0,
                    label + " / detached assembly fitted parts are captured in slot order");
                if (expectedRetainedId != null)
                {
                    var retainedEngine = expected.engines.Single(engine => engine.instanceId == expectedRetainedId);
                    var expectedPartIds = retainedEngine.slots?.Select(slot => slot.partInstanceId).ToArray() ?? Array.Empty<string>();
                    trace.Assert(result.RetainedEngine != null && result.RetainedEngine.Slots.Select(slot => slot.PartId.ExistingId)
                        .SequenceEqual(expectedPartIds) && retainedParts.Select(part => part.InstanceId.ExistingId)
                        .SequenceEqual(result.RetainedEngine.Slots.Select(slot => slot.PartId.ExistingId)),
                        label + " / retained engine bindings and fitted part records preserve slot order and identities");
                    bool retainedFactsMatch = true;
                    foreach (var partId in expectedPartIds)
                    {
                        var expectedPart = expected.parts.Single(part => part.instanceId == partId);
                        var actualPart = retainedParts.Single(part => part.InstanceId.ExistingId == partId);
                        if (!EngineWorkshopPartFactsMatch(trace, label + "/retained", actualPart, expectedPart, source))
                            retainedFactsMatch = false;
                    }
                    trace.Assert(retainedFactsMatch,
                        label + " / retained fitted part definitions, ownership, wear, faults and element identities match frozen state");
                    trace.Assert(TypedCanonical(result.RetainedEngine.Tune, new System.Collections.Generic.Dictionary<string, string>()) ==
                        TypedCanonical(new CartApplyTuneSnapshot(retainedEngine.tune), new System.Collections.Generic.Dictionary<string, string>()) &&
                        TypedCanonical(result.RetainedEngine.Fluids, new System.Collections.Generic.Dictionary<string, string>()) ==
                        TypedCanonical(new CartApplyFluidSnapshot(retainedEngine.fluids), new System.Collections.Generic.Dictionary<string, string>()),
                        label + " / retained engine tune and fluids match exact physical source values");
                }
                if (retainedParts?.Length > 0)
                {
                    var exposed = result.RetainedParts;
                    exposed[0] = null;
                    trace.Assert(result.RetainedParts[0] != null, label + " / RetainedParts returns a defensive array");
                }
            }
            else
            {
                trace.Assert(result?.Failure != null && result.Stage != EngineWorkshopPreviewStage.None,
                    label + " / failed branch owns a stage-specific error");
            }
            trace.Assert(sourceBefore == SourceSnapshot(candidateOwner) && catalogBefore == CatalogSnapshot(candidateOwner) &&
                C0SameReferences(referencesBefore, C0ProfileReferences(candidateOwner)), label + " / borrowed profile graph and references remain unchanged");
            trace.Assert(callerBefore == SourceSnapshot(source) && callerCatalogBefore == CatalogSnapshot(source) &&
                C0SameReferences(callerReferencesBefore, C0ProfileReferences(source)), label + " / caller source graph remains unchanged");
            trace.Assert(rowsBefore == RowsSnapshot(rows) && capturedBefore == RowsSnapshot(input.ToOwnedLines()),
                label + " / caller cart rows and owned captured rows remain unchanged");
            trace.Assert(jsonDelta == 0, label + " / no observed runtime JSON calls (delta=" + jsonDelta + ")");
            trace.Assert(identities != null && identities.Closed && !identities.Overflowed && identities.Count == 0,
                label + " / no gameplay identity allocation");
            trace.Assert(randomBefore.Equals(UnityEngine.Random.state), label + " / Unity random stream is unchanged");
            trace.Add("ENGINE_CASE|" + label + "|stage=" + result?.Stage + "|success=" + succeeded +
                "|incoming=" + (result?.IncomingEngine?.InstanceId.ExistingId ?? "<none>") +
                "|retained=" + (result?.RetainedEngine?.InstanceId.ExistingId ?? "<none>") +
                "|readiness=" + (result?.Drivable?.ToString() ?? "<none>") + "|json=" + jsonDelta +
                "|identityEvents=" + (identities?.Count ?? -1));
            return result;
        }

        static bool EngineWorkshopPartFactsMatch(Trace trace, string label, CartApplyPartSnapshot actual,
            PartInstance expected, PlayerProfile source)
        {
            var expectedCondition = new CartApplyConditionSnapshot(expected.condition,
                CartApplyIdentityRef.Existing, new CartApplyCaptureContext());
            var aliases = new System.Collections.Generic.Dictionary<string, string>();
            // Unity's legacy clone turns a missing optional member definition into an empty string.
            // Compare that representation at the oracle boundary, and verify raw values against the source.
            var actualText = TypedCanonical(TypedEngineConditionFacts(actual.Condition, true), aliases);
            var expectedText = TypedCanonical(TypedEngineConditionFacts(expectedCondition, true), aliases);
            var sourcePart = source.parts.Find(part => part.instanceId == actual.InstanceId.ExistingId);
            var sourceCondition = sourcePart == null ? null : new CartApplyConditionSnapshot(sourcePart.condition,
                CartApplyIdentityRef.Existing, new CartApplyCaptureContext());
            bool sourceMatches = sourceCondition != null &&
                TypedCanonical(TypedEngineConditionFacts(actual.Condition), aliases) ==
                TypedCanonical(TypedEngineConditionFacts(sourceCondition), aliases);
            bool metadataMatches = actual.DefinitionId == expected.definitionId && actual.Slot == expected.slot &&
                actual.Location == expected.location && actual.OwnerId.ExistingId == expected.ownerId &&
                actual.InstanceId.ExistingId == expected.instanceId;
            if (metadataMatches && sourceMatches && actualText == expectedText) return true;
            int difference = 0;
            int length = Math.Min(actualText.Length, expectedText.Length);
            while (difference < length && actualText[difference] == expectedText[difference]) difference++;
            int start = Math.Max(0, difference - 40);
            trace.Add("ENGINE_PART_DIFF|" + label + "|" + actual.DefinitionId + "|exactRawSource=" + sourceMatches +
                "|metadata=" + actual.Slot + "/" + actual.Location + "/" + actual.OwnerId.ExistingId +
                " vs " + expected.slot + "/" + expected.location + "/" + expected.ownerId +
                "|condition=" + actualText.Substring(start, Math.Min(120, actualText.Length - start)) +
                " vs " + expectedText.Substring(start, Math.Min(120, expectedText.Length - start)));
            return false;
        }

        static object TypedEngineConditionFacts(CartApplyConditionSnapshot condition, bool normalizeLegacyDefinition = false)
        {
            if (condition == null) return null;
            object Element(CartApplyElementSnapshot element) => element == null ? null : new object[]
            {
                element.TypeName, element.Id.ExistingId,
                normalizeLegacyDefinition ? element.DefinitionId ?? "" : element.DefinitionId, element.Health, element.Role,
                element.Cylinder, element.Valve, element.Severity, element.WearRemainder, element.Fault,
                element.FailureReason, element.TireFailed, element.TemperatureC, element.SlipEnergyJ,
                element.DistanceM, element.LastContactWorkJ, element.ConsumedLife, element.RunningSeconds
            };
            return new object[]
            {
                condition.Health, condition.Failed, condition.FailureReason, condition.LastService,
                condition.RunningSeconds, condition.DistanceM, condition.StressExposure, condition.TemperatureC,
                condition.SlipEnergyJ, condition.Deposits, condition.LeakSeverity, condition.AdjustmentError,
                condition.ServiceWearRemainder, condition.ServiceCount, condition.ReconditionCount,
                condition.Clutch == null ? null : new object[] { condition.Clutch.Version,
                    condition.Clutch.OilLitres, condition.Clutch.OilCondition },
                condition.Elements?.Select(Element).ToArray(), condition.Tires?.Select(Element).ToArray()
            };
        }

        static void RunEngineWorkshopNoTargetAndCapture(Trace trace, PlayerProfile source, string engineId, string targetId)
        {
            var capturedFailure = CartQueryInput.Capture(TypedEngineWorkshopThrowingRows());
            var profile = CartPreviewLiteralTestClone.Copy(source);
            string profileBefore = SourceSnapshot(profile), catalogBefore = CatalogSnapshot(profile);
            object[] referencesBefore = C0ProfileReferences(profile);
            long json = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            long clockCalls = 0;
            var randomBefore = UnityEngine.Random.state;
            RuntimeEntropy.IdentityObservation identities = null;
            EngineWorkshopPreviewResult result;
            using (identities = RuntimeEntropy.BeginIdentityObservation())
            using (RuntimeDataEncodingProbe.Measure("typed-engine-workshop/no-target-short-circuit"))
                result = OrderedCartQueryProjection.PreviewEngineWorkshop(profile, engineId, null, capturedFailure,
                    L1DQueryEmptyReservations(), new CartQueryClockInput(0, () => { clockCalls++; return 0; }), EngineWorkshopPreviewView.Detail);
            trace.Assert(result != null && result.NoTarget && result.Stage == EngineWorkshopPreviewStage.None && result.Failure == null &&
                result.Current == null && result.Proposed == null && result.Total == null && clockCalls == 0,
                "no-target path returns before cart, clock and inspection access");
            trace.Assert(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == json && identities != null && identities.Closed && identities.Count == 0,
                "no-target path performs no JSON or identity allocation");
            trace.Assert(profileBefore == SourceSnapshot(profile) && catalogBefore == CatalogSnapshot(profile) &&
                C0SameReferences(referencesBefore, C0ProfileReferences(profile)) && randomBefore.Equals(UnityEngine.Random.state),
                "no-target path preserves source profile, catalog, references and random stream");

            var broken = CartQueryInput.Capture(TypedEngineWorkshopThrowingRows());
            var failure = OrderedCartQueryProjection.PreviewEngineWorkshop(CartPreviewLiteralTestClone.Copy(source), engineId,
                targetId, broken, L1DQueryEmptyReservations(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), EngineWorkshopPreviewView.Detail);
            trace.Assert(failure.Stage == EngineWorkshopPreviewStage.CartCapture && failure.Failure != null &&
                failure.Failure.ErrorType == typeof(InvalidOperationException).FullName &&
                failure.Failure.ErrorMessage == "engine-preview-capture-sentinel" && failure.Failure.ErrorIndex == 1 &&
                failure.Current == null && failure.Proposed == null && failure.Total == null,
                "cart traversal failure is captured before Current, Total and engine lookup");
            trace.Add("ENGINE_CASE|no-target-before-capture-failure|captureStage=" + capturedFailure.CaptureErrorStage + "|clockCalls=" + clockCalls);
            trace.Add("ENGINE_CASE|capture-throw|stage=" + failure.Stage + "|error=" + failure.Failure?.ErrorMessage);
        }

        static System.Collections.Generic.IEnumerable<PartCartLine> TypedEngineWorkshopThrowingRows()
        {
            yield return new PartCartLine { action = CartAction.SellPart, assetId = "fixture-prefix" };
            throw new InvalidOperationException("engine-preview-capture-sentinel");
        }
    }
}
#endif
