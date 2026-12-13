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
    /// <summary>Current selected-save UI and durable proof for prepared engine swaps.</summary>
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        sealed class PreparedEngineSwapFixture
        {
            internal string CartOwnerId, ReceiverId, FirstDonorId, FirstDonorCarId;
            internal string FirstOutgoingId, FirstPistonId, FirstPistonMemberId;
            internal string SecondDonorId, SecondDonorCarId, SecondPistonId, SecondPistonMemberId;
            internal string HoldDefinitionId;
            internal double FirstOil, FirstCoolant;
            internal float FirstBoost, FirstCam, FirstTurbo;
            internal double SecondOil, SecondCoolant;
            internal double InitialOutgoingOil, InitialOutgoingCoolant;
            internal float InitialOutgoingBoost, InitialOutgoingCam, InitialOutgoingTurbo;
            internal string HoldJson;
        }

        IEnumerator PreparedEngineSwapChecks(WindowsKeyboardProbe input)
        {
            if (!game.UsesTypedNativeCheckout || game.Profile?.SelectedCar == null)
                throw new InvalidOperationException("S09d prepared-engine swap requires the selected current-format save.");

            var fixture = PreparePreparedEngineSwapFixture();
            Check(ProfileStore.FilePath == Path.Combine(folder, "save-slot-1.v4.sqlite3"),
                "Prepared engine swap uses the isolated current-save slot.");
            using (var db = new SqliteNative(ProfileStore.FilePath, true))
                Check(db.Scalar("PRAGMA user_version") == SqliteStateStore.CurrentSelectedSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Prepared engine swap fixture uses the current selected schema.");

            yield return PreparedSwapRollbackAndRecovery(input, fixture);
            yield return PreparedSwapNoCartAndIncompleteEngine(input, fixture);
        }

        PreparedEngineSwapFixture PreparePreparedEngineSwapFixture()
        {
            var profile = game.Profile;
            var selected = profile.SelectedCar ?? throw new InvalidOperationException("S09d fixture needs a selected cart owner.");
            var fixture = new PreparedEngineSwapFixture { CartOwnerId = selected.instanceId };
            var vehicle = game.vehicles.FirstOrDefault(candidate => candidate.spec.id == selected.vehicleId)
                ?? throw new InvalidOperationException("S09d fixture has no selected vehicle definition.");

            string receiverId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
            {
                model = vehicle.spec.id, price = 1, reputation = 0,
                stock = vehicle.CreateStockTune(), paint = "#FFFFFF"
            });
            string firstDonorCarId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
            {
                model = vehicle.spec.id, price = 1, reputation = 0,
                stock = vehicle.CreateStockTune(), paint = "#FFFFFF"
            });
            var receiver = profile.cars.Single(car => car.instanceId == receiverId);
            var firstDonorCar = profile.cars.Single(car => car.instanceId == firstDonorCarId);
            var firstDonor = profile.engines.Single(engine => engine.instanceId == firstDonorCar.engineAssemblyId);
            fixture.ReceiverId = receiverId;
            fixture.FirstDonorCarId = firstDonorCarId;
            fixture.FirstDonorId = firstDonor.instanceId;
            fixture.FirstOutgoingId = receiver.engineAssemblyId;
            fixture.InitialOutgoingOil = receiver.fluids.oilLitres;
            fixture.InitialOutgoingCoolant = receiver.fluids.coolantLitres;
            fixture.InitialOutgoingBoost = receiver.tune.boostSetting;
            fixture.InitialOutgoingCam = receiver.tune.camTimingDegrees;
            fixture.InitialOutgoingTurbo = receiver.tune.turboSize;

            var piston = profile.parts.First(part => part.ownerId == firstDonor.instanceId &&
                profile.catalog.Find(part.definitionId).category == PartCategory.Pistons);
            if (piston.condition?.elements == null || piston.condition.elements.Length == 0)
                throw new InvalidOperationException("S09d donor engine has no piston member for exact condition verification.");
            var member = piston.condition.elements[0];
            member.health = .58f;
            member.fault = ElementFault.CompressionLeak;
            member.severity = .23f;
            EngineElementService.RefreshAggregate(piston.condition);
            fixture.FirstPistonId = piston.instanceId;
            fixture.FirstPistonMemberId = member.id;

            firstDonorCar.fluids.oilLitres = 2.31;
            firstDonorCar.fluids.coolantLitres = 3.12;
            firstDonorCar.tune.boostSetting = .93f;
            firstDonorCar.tune.camTimingDegrees = 4.5f;
            firstDonorCar.tune.turboSize = 1.17f;
            fixture.FirstOil = firstDonorCar.fluids.oilLitres;
            fixture.FirstCoolant = firstDonorCar.fluids.coolantLitres;
            fixture.FirstBoost = firstDonorCar.tune.boostSetting;
            fixture.FirstCam = firstDonorCar.tune.camTimingDegrees;
            fixture.FirstTurbo = firstDonorCar.tune.turboSize;
            AssemblyOperations.Detach(profile, firstDonorCarId);
            AssemblyOperations.Rename(profile, fixture.FirstDonorId, "S09d paid donor");

            string secondDonorCarId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
            {
                model = vehicle.spec.id, price = 1, reputation = 0,
                stock = vehicle.CreateStockTune(), paint = "#FFFFFF"
            });
            var secondDonorCar = profile.cars.Single(car => car.instanceId == secondDonorCarId);
            var secondDonor = profile.engines.Single(engine => engine.instanceId == secondDonorCar.engineAssemblyId);
            fixture.SecondDonorCarId = secondDonorCarId;
            fixture.SecondDonorId = secondDonor.instanceId;
            var secondPiston = profile.parts.First(part => part.ownerId == secondDonor.instanceId &&
                profile.catalog.Find(part.definitionId).category == PartCategory.Pistons);
            if (secondPiston.condition?.elements == null || secondPiston.condition.elements.Length == 0)
                throw new InvalidOperationException("S09d incomplete donor has no piston member.");
            var secondMember = secondPiston.condition.elements[0];
            secondMember.health = .41f;
            secondMember.fault = ElementFault.CompressionLeak;
            secondMember.severity = .31f;
            EngineElementService.RefreshAggregate(secondPiston.condition);
            fixture.SecondPistonId = secondPiston.instanceId;
            fixture.SecondPistonMemberId = secondMember.id;
            secondDonorCar.fluids.oilLitres = 1.73;
            secondDonorCar.fluids.coolantLitres = 2.64;
            fixture.SecondOil = secondDonorCar.fluids.oilLitres;
            fixture.SecondCoolant = secondDonorCar.fluids.coolantLitres;
            AssemblyOperations.Detach(profile, secondDonorCarId);
            AssemblyOperations.RemovePart(profile, fixture.SecondDonorId, PartCategory.Crankshaft);
            AssemblyOperations.Rename(profile, fixture.SecondDonorId, "S09d incomplete donor");
            profile.selectedOwnedVehicleId = fixture.CartOwnerId;
            profile.cash = Math.Max(profile.cash, 50000);
            profile.revision++;
            MechanicsOwnership.Ensure(profile, profile.catalog);
            Check(ProfileStore.TrySave(profile), "Prepared engine swap fixture saved to current typed authority / " + ProfileStore.Status);

            var reopened = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, profile.catalog).LoadedProfile;
            Check(reopened != null && reopened.SelectedCar.instanceId == fixture.CartOwnerId &&
                reopened.cars.Single(car => car.instanceId == fixture.ReceiverId).engineAssemblyId == fixture.FirstOutgoingId &&
                reopened.engines.Single(engine => engine.instanceId == fixture.FirstDonorId).parentVehicleId == "" &&
                reopened.engines.Single(engine => engine.instanceId == fixture.SecondDonorId).slots.All(slot => slot.slot != PartCategory.Crankshaft.ToString()) &&
                reopened.parts.Single(part => part.instanceId == fixture.FirstPistonId).condition.elements.Any(element =>
                    element.id == fixture.FirstPistonMemberId && element.health == .58f &&
                    element.fault == ElementFault.CompressionLeak && element.severity == .23f),
                "Reopen preserves selected cart owner, donor IDs, exact worn piston, and the incomplete donor topology.");
            return fixture;
        }

        IEnumerator PreparedSwapRollbackAndRecovery(WindowsKeyboardProbe input, PreparedEngineSwapFixture fixture)
        {
            yield return PrepareNativeCheckoutBasket(input, minimumCash: 50000);
            string definitionId = game.CartLines.Single().definitionId;
            var stock = game.Profile.inventory.market.parts.Single(row => row.definitions.Contains(definitionId));
            int stockBefore = stock.units;
            int cashBefore = game.Profile.cash;
            long revisionBefore = game.Profile.revision;
            var durableBefore = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var proofBefore = NativeCheckoutDatabaseProof();
            var liveBefore = game.Profile;
            yield return OpenPreparedSwap(input, fixture.FirstDonorId, fixture.ReceiverId);
            var reviewedQuote = NativeDisplayedCheckoutQuote();
            Check(reviewedQuote?.Terms.Swap != null && reviewedQuote.Terms.CarId == fixture.CartOwnerId &&
                reviewedQuote.Terms.Swap.EngineId == fixture.FirstDonorId &&
                reviewedQuote.Terms.Swap.TargetCarId == fixture.ReceiverId && fixture.ReceiverId != fixture.CartOwnerId,
                "Prepared swap quote binds the donor and distinct receiver while the staged cart keeps its selected owner.");
            Check(game.CartCount == 2 && CartReservations.Matches(game.Profile, fixture.CartOwnerId, game.CartLines) &&
                shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy == true,
                "Swap preview accepts the reserved stocked-plus-express basket.");

            int entered = 0;
            using (var workerEntered = new ManualResetEventSlim(false))
            using (var releaseWorker = new ManualResetEventSlim(false))
            {
                var oldFailure = SqliteStateStore.FailureInjection;
                try
                {
                    SqliteStateStore.FailureInjection = stage =>
                    {
                        if (stage != "checkout:before-commit" || Interlocked.Increment(ref entered) != 1) return;
                        workerEntered.Set();
                        if (!releaseWorker.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("S09d rollback gate expired.");
                        throw new IOException("S09d injected prepared-swap pre-commit failure.");
                    };
                    yield return Click(input, "dialogConfirm");
                    yield return WaitCheckout(() => workerEntered.IsSet, 12, "prepared swap worker reaches the held pre-commit boundary");
                    Check(game.NativeCheckoutBlocksMutation && shell.ModalOpen && game.CartCount == 2 &&
                        shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy == false &&
                        shell.Root.Q<Button>("dialogCancel")?.enabledInHierarchy == false &&
                        shell.Root.Q<Button>("modalClose")?.enabledInHierarchy == false,
                        "Held prepared swap fences confirmation, cancellation, close, and cart mutation.");
                    game.ClearNativeCart();
                    Check(game.CartCount == 2, "Programmatic cart clear is blocked while the prepared swap worker holds the write.");
                    var operationField = typeof(PrototypeGame).GetField("nativeCheckout",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var operation = operationField?.GetValue(game) as TypedCheckoutOperation;
                    var command = operation?.Command ?? throw new InvalidOperationException("The held swap command is missing.");
                    bool rejectedUnboundReceipt = false;
                    try
                    {
                        var disconnectedRows = command.Rows.Where(delta =>
                            delta.Key.TableName != TypedOwnerPlacementRecords.CarLinkTable || delta.Key.RecordKey != fixture.ReceiverId);
                        _ = new TypedCheckoutWriteCommand(command.ExpectedBinding, command.Intent, command.Result,
                            command.ExpectedEconomy, command.ReceiptCount, command.OldestReceiptId, command.LatestReceiptOrder,
                            disconnectedRows, command.StockAllocations);
                    }
                    catch (InvalidDataException) { rejectedUnboundReceipt = true; }
                    Check(rejectedUnboundReceipt, "The writer rejects a valid-looking swap receipt without its receiving car link delta.");
                    releaseWorker.Set();
                    yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Failed, 15,
                        "prepared swap pre-commit failure reports a retryable rollback");
                }
                finally
                {
                    releaseWorker.Set();
                    SqliteStateStore.FailureInjection = oldFailure;
                }
            }

            var failedDurable = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            Check(entered == 1 && ReferenceEquals(game.Profile, liveBefore) && game.Profile.revision == revisionBefore &&
                game.Profile.cash == cashBefore && game.CartCount == 2 &&
                failedDurable.Commit == durableBefore.Commit && failedDurable.LoadedProfile.cash == cashBefore &&
                failedDurable.LoadedProfile.cars.Single(car => car.instanceId == fixture.ReceiverId).engineAssemblyId == fixture.FirstOutgoingId &&
                failedDurable.LoadedProfile.engines.Single(engine => engine.instanceId == fixture.FirstDonorId).parentVehicleId == "" &&
                failedDurable.LoadedProfile.inventory.market.parts.Single(row => row.definitions.Contains(definitionId)).units == stockBefore &&
                NativeCheckoutDatabaseProof() == proofBefore,
                "Pre-commit rollback retains exact owner, receiver/donor placement, cash, stock, holds, and receipt history.");
            if (shell.ModalOpen) yield return Click(input, "dialogCancel");
            game.ClearNativeCart();
            Check(ProfileStore.TrySave(game.Profile), "Clear failed cart after the rollback proof / " + ProfileStore.Status);
            yield return Click(input, "navBuild");

            // Recreate a mixed cart on the selected cart owner; then lose the SQLite
            // worker acknowledgement after its atomic durable commit and recover it.
            yield return PrepareNativeCheckoutBasket(input, definitionId, 50000);
            var paidDefinitionId = game.CartLines.Single().definitionId;
            var paidStockBefore = game.Profile.inventory.market.parts.Single(row => row.definitions.Contains(paidDefinitionId)).units;
            var paidCashBefore = game.Profile.cash;
            var paidCartTotal = game.NativeCartTotal();
            long paidRevisionBefore = game.Profile.revision;
            long paidCommitBefore = game.Profile.storageCommit;
            var paidProofBefore = NativeCheckoutDatabaseProof();
            yield return OpenPreparedSwap(input, fixture.FirstDonorId, fixture.ReceiverId);
            var quote = NativeDisplayedCheckoutQuote();
            if (quote?.Terms.Swap == null) throw new InvalidOperationException("S09d paid swap did not retain its typed swap quote.");
            string operationId = quote.Terms.QuoteId;
            int afterFaults = 0;
            var oldAfterFailure = SqliteStateStore.FailureInjection;
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "checkout:after-commit" && Interlocked.Increment(ref afterFaults) == 1)
                        throw new IOException("S09d injected lost prepared-swap acknowledgement.");
                };
                yield return Click(input, "dialogConfirm");
                yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.CheckSave, 15,
                    "durable prepared swap reaches explicit Check save after acknowledgement loss");
            }
            finally { SqliteStateStore.FailureInjection = oldAfterFailure; }

            var committedOwner = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var committed = committedOwner.LoadedProfile;
            var durableResult = NativeCheckoutReceipt(operationId);
            Check(afterFaults == 1 && game.NativeCheckoutBlocksMutation && game.CartCount == 2 &&
                ReferenceEquals(game.Profile, liveBefore) && committed.cash == paidCashBefore - paidCartTotal &&
                committedOwner.Commit == paidCommitBefore + 1 &&
                NativeCheckoutReceiptCount(operationId) == 1 && durableResult.Swap != null &&
                durableResult.Swap.EngineId == fixture.FirstDonorId && durableResult.Swap.TargetCarId == fixture.ReceiverId &&
                durableResult.Swap.ExpectedOutgoingEngineId == fixture.FirstOutgoingId &&
                durableResult.Swap.OutgoingEngineId == fixture.FirstOutgoingId,
                "Lost acknowledgement leaves one authenticated swap receipt and one durable paid owner while live cart stays fenced.");
            Check(committed.cash == paidCashBefore - paidCartTotal &&
                committed.inventory.market.parts.Single(row => row.definitions.Contains(paidDefinitionId)).units == paidStockBefore - 1 &&
                durableResult.Lines.Count == 1 && durableResult.Lines[0].LocalUnits + durableResult.Lines[0].HeldUnits == 1 &&
                durableResult.Lines[0].ExpressUnits == 1 && durableResult.HoldDisposition == CheckoutReceiptHoldDisposition.Released,
                "Durable swap payment consumes one local unit, charges one express unit, and releases only its cart hold.");

            // A same-revision live-only edit makes Check save refuse publication and
            // route the exact committed result through explicit controlled recovery.
            var staleOwner = game.Profile;
            var livePiston = staleOwner.parts.Single(part => part.instanceId == fixture.FirstPistonId);
            livePiston.condition.elements.Single(element => element.id == fixture.FirstPistonMemberId).health = .42f;
            EngineElementService.RefreshAggregate(livePiston.condition);
            Check(game.Profile == staleOwner && game.Profile.revision == paidRevisionBefore &&
                committed.parts.Single(part => part.instanceId == fixture.FirstPistonId).condition.elements
                    .Single(element => element.id == fixture.FirstPistonMemberId).health == .58f,
                "Recovery fixture changes an unchanged donor member in the retained live owner without changing its revision.");
            yield return Click(input, "dialogConfirm");
            yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Recover, 15,
                "Check save detects the same-revision live edit and requires controlled recovery");
            Check(ReferenceEquals(game.Profile, staleOwner) && NativeCheckoutReceiptCount(operationId) == 1,
                "Check save keeps the conflicting live owner fenced beside the committed swap receipt.");
            yield return Click(input, "dialogConfirm");
            yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Succeeded, 20,
                "controlled recovery reloads the exact committed prepared-swap owner");
            if (shell.ModalOpen) yield return Click(input, "dialogCancel");

            var recoveredOwner = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var saved = recoveredOwner.LoadedProfile;
            var incoming = saved.engines.Single(engine => engine.instanceId == fixture.FirstDonorId);
            var outgoing = saved.engines.Single(engine => engine.instanceId == fixture.FirstOutgoingId);
            var savedPiston = saved.parts.Single(part => part.instanceId == fixture.FirstPistonId);
            var resultBytes = NativeCheckoutReceiptBytes(operationId);
            var intent = ReadCheckoutIntent(operationId);
            Check(saved.SelectedCar.instanceId == fixture.CartOwnerId &&
                saved.cars.Single(car => car.instanceId == fixture.ReceiverId).engineAssemblyId == fixture.FirstDonorId &&
                incoming.parentVehicleId == fixture.ReceiverId && incoming.tune.boostSetting == fixture.FirstBoost &&
                incoming.tune.camTimingDegrees == fixture.FirstCam && incoming.tune.turboSize == fixture.FirstTurbo &&
                incoming.slots.Count == 0 && saved.cars.Single(car => car.instanceId == fixture.ReceiverId).fluids.oilLitres == fixture.FirstOil &&
                saved.cars.Single(car => car.instanceId == fixture.ReceiverId).fluids.coolantLitres == fixture.FirstCoolant &&
                outgoing.parentVehicleId == "" && outgoing.slots.Count > 0 && outgoing.fluids != null &&
                outgoing.fluids.oilLitres == fixture.InitialOutgoingOil && outgoing.fluids.coolantLitres == fixture.InitialOutgoingCoolant &&
                outgoing.tune.boostSetting == fixture.InitialOutgoingBoost && outgoing.tune.camTimingDegrees == fixture.InitialOutgoingCam &&
                outgoing.tune.turboSize == fixture.InitialOutgoingTurbo &&
                savedPiston.ownerId == fixture.FirstDonorId && savedPiston.condition.elements.Any(element =>
                    element.id == fixture.FirstPistonMemberId && element.health == .58f &&
                    element.fault == ElementFault.CompressionLeak && element.severity == .23f),
                "Recovered owner reopens exact receiver, detached outgoing assembly, donor tune/fluids, bindings, and worn piston identity.");
            Check(intent.Swap != null && intent.Swap.EngineId == fixture.FirstDonorId &&
                intent.Swap.TargetCarId == fixture.ReceiverId && intent.Swap.ExpectedOutgoingEngineId == fixture.FirstOutgoingId &&
                ReadCommandKind(operationId) == TypedCheckoutReceiptRecords.PreparedEngineSwapCommandKind &&
                NativeCheckoutReceiptCount(operationId) == 1 &&
                resultBytes.SequenceEqual(NativeCheckoutReceiptBytes(operationId)) && saved.cash == paidCashBefore - paidCartTotal &&
                NativeCheckoutDatabaseProof().EconomyReceipts == paidProofBefore.EconomyReceipts + 1 &&
                NativeCheckoutDatabaseProof().TypedReceipts == paidProofBefore.TypedReceipts + 1 &&
                saved.revision == paidRevisionBefore + 1 && saved.storageCommit == committedOwner.Commit &&
                MechanicsOwnership.Validate(saved, saved.catalog) == null,
                "Reopen verifies PreparedEngineSwap intent/result proof, one payment, one owner revision, and valid exclusive ownership.");
            CheckBackupMatchesCurrent(saved, recoveredOwner.Commit, fixture.FirstDonorId, fixture.ReceiverId,
                "paid prepared swap primary and backup");
        }

        IEnumerator PreparedSwapNoCartAndIncompleteEngine(WindowsKeyboardProbe input, PreparedEngineSwapFixture fixture)
        {
            var profile = game.Profile;
            if (game.CartCount != 0) game.ClearNativeCart();
            var stockCandidate = profile.inventory.market.parts
                .SelectMany(row => row.definitions.Select(id => new { Stock = row, Definition = profile.catalog.Find(id) }))
                .First(row => row.Definition != null && row.Definition.reputationRequired <= profile.reputation &&
                    profile.catalog.Fits(profile.catalog.Spec(profile.SelectedCar.vehicleId), row.Definition) &&
                    row.Stock.units >= 0 && PartsMarket.Count(profile, profile.SelectedCar, row.Definition) == 1);
            stockCandidate.Stock.units = Math.Max(1, stockCandidate.Stock.units);
            stockCandidate.Stock.initialUnits = Math.Max(stockCandidate.Stock.units, stockCandidate.Stock.initialUnits);
            stockCandidate.Stock.discovered = true;
            var heldLines = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = stockCandidate.Definition.id, quantity = 1 } };
            CartReservations.Capture(profile, fixture.CartOwnerId, heldLines);
            profile.revision++;
            MechanicsOwnership.Ensure(profile, profile.catalog);
            Check(CartReservations.Matches(profile, fixture.CartOwnerId, heldLines) && game.CartCount == 0,
                "No-cart fixture retains an active stock hold for the selected cart owner.");
            fixture.HoldDefinitionId = stockCandidate.Definition.id;
            fixture.HoldJson = JsonUtility.ToJson(profile.inventory.cart);
            Check(ProfileStore.TrySave(profile), "No-cart hold fixture saved / " + ProfileStore.Status);

            int cashBefore = profile.cash;
            long economyTickBefore = profile.lastEconomyUtcTicks;
            long revisionBefore = profile.revision;
            long commitBefore = profile.storageCommit;
            var receiverBefore = profile.cars.Single(car => car.instanceId == fixture.ReceiverId);
            var retainedTune = receiverBefore.tune.Copy();
            var retainedFluids = receiverBefore.fluids.Copy();
            var stockBefore = JsonUtility.ToJson(profile.inventory.market);
            var holdBefore = JsonUtility.ToJson(profile.inventory.cart);
            var historyBefore = NativeCheckoutDatabaseProof();
            yield return OpenPreparedSwap(input, fixture.SecondDonorId, fixture.ReceiverId);
            var quote = NativeDisplayedCheckoutQuote();
            Check(quote?.Terms.Swap != null && quote.Terms.Rows.Count == 0 && quote.Terms.NetTotal == 0 &&
                quote.Terms.CarId == fixture.CartOwnerId && quote.Terms.Swap.TargetCarId == fixture.ReceiverId,
                "No-cart swap quote retains a distinct receiver and zero cart payment.");
            var preview = shell.Root.Q("engineSwapPreview");
            string previewText = string.Join("\n", preview?.Query<Label>().ToList().Select(label => label.text) ?? Enumerable.Empty<string>());
            Check(previewText.IndexOf("cannot run", StringComparison.OrdinalIgnoreCase) >= 0 ||
                previewText.IndexOf("crankshaft", StringComparison.OrdinalIgnoreCase) >= 0,
                "Incomplete engine preview keeps its missing-hardware warning visible.");
            Check(shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy == true,
                "Incomplete engine remains a prepared swap choice with the readiness warning shown.");

            var noCartOperationId = quote.Terms.QuoteId;
            yield return Click(input, "dialogConfirm");
            yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Succeeded, 20,
                "no-cart prepared swap commits without an economy payment");
            if (shell.ModalOpen) yield return Click(input, "dialogCancel");

            var reopened = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, profile.catalog);
            var saved = reopened.LoadedProfile;
            var installed = saved.engines.Single(engine => engine.instanceId == fixture.SecondDonorId);
            var displaced = saved.engines.Single(engine => engine.instanceId == fixture.FirstDonorId);
            var missingPiston = saved.parts.Single(part => part.instanceId == fixture.SecondPistonId);
            Check(saved.cars.Single(car => car.instanceId == fixture.ReceiverId).engineAssemblyId == fixture.SecondDonorId &&
                installed.parentVehicleId == fixture.ReceiverId && installed.slots.Count == 0 &&
                saved.cars.Single(car => car.instanceId == fixture.ReceiverId).fluids.oilLitres == fixture.SecondOil &&
                saved.cars.Single(car => car.instanceId == fixture.ReceiverId).fluids.coolantLitres == fixture.SecondCoolant &&
                displaced.parentVehicleId == "" && displaced.slots.Count > 0 &&
                ReservedBuildValues.SameFluidValues(displaced.fluids, retainedFluids) &&
                ReservedBuildValues.SameTuneValues(displaced.tune, retainedTune) &&
                missingPiston.ownerId == fixture.SecondDonorId &&
                missingPiston.condition.elements.Any(element => element.id == fixture.SecondPistonMemberId &&
                    element.health == .41f && element.fault == ElementFault.CompressionLeak && element.severity == .31f) &&
                saved.cars.Single(car => car.instanceId == fixture.ReceiverId).installed.slots.All(slot =>
                    slot.slot != PartCategory.Crankshaft.ToString()),
                "No-cart incomplete swap preserves both engine identities, exact retained members, fluids, and missing crankshaft.");
            Check(saved.cash == cashBefore && saved.revision == revisionBefore + 1 && saved.lastEconomyUtcTicks == economyTickBefore &&
                reopened.Commit == commitBefore + 1 && JsonUtility.ToJson(saved.inventory.market) == stockBefore &&
                JsonUtility.ToJson(saved.inventory.cart) == holdBefore && CartReservations.Matches(saved, fixture.CartOwnerId, heldLines) &&
                NativeCheckoutDatabaseProof().EconomyReceipts == historyBefore.EconomyReceipts &&
                NativeCheckoutDatabaseProof().TypedReceipts == historyBefore.TypedReceipts + 1 &&
                NativeCheckoutReceiptCount(noCartOperationId) == 1 &&
                ReadCommandKind(noCartOperationId) == TypedCheckoutReceiptRecords.PreparedEngineSwapCommandKind,
                "No-cart swap records one owner revision and storage commit while preserving cash, stock, hold, and paid history.");
            var noCartResult = NativeCheckoutReceipt(noCartOperationId);
            Check(noCartResult.Swap != null && noCartResult.Swap.EngineId == fixture.SecondDonorId &&
                noCartResult.Swap.TargetCarId == fixture.ReceiverId && noCartResult.Swap.ExpectedOutgoingEngineId == fixture.FirstDonorId &&
                noCartResult.Swap.OutgoingEngineId == fixture.FirstDonorId &&
                noCartResult.Lines.Count == 0 && noCartResult.CashBefore == cashBefore && noCartResult.CashAfter == cashBefore &&
                noCartResult.LedgerAfter == noCartResult.LedgerBefore + 1,
                "No-cart receipt records the exact prepared swap and owner revision with no fabricated cart line.");
            CheckBackupMatchesCurrent(saved, reopened.Commit, fixture.SecondDonorId, fixture.ReceiverId,
                "no-cart prepared swap primary and backup");
            byte[] noCartReceiptBytes = NativeCheckoutReceiptBytes(noCartOperationId);
            Check(ProfileStore.TrySave(game.Profile), "An ordinary save after a no-cart swap succeeds / " + ProfileStore.Status);
            var afterSave = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, profile.catalog);
            Check(afterSave.LoadedProfile.lastEconomyUtcTicks == economyTickBefore &&
                NativeCheckoutReceiptBytes(noCartOperationId).SequenceEqual(noCartReceiptBytes) &&
                afterSave.LoadedProfile.cars.Single(car => car.instanceId == fixture.ReceiverId).engineAssemblyId == fixture.SecondDonorId,
                "An ordinary save and reopen retain the swap receipt and placement at the same economy clock.");
            CheckBackupMatchesCurrent(afterSave.LoadedProfile, afterSave.Commit, fixture.SecondDonorId, fixture.ReceiverId,
                "post-swap ordinary save primary and backup");
        }

        IEnumerator OpenPreparedSwap(WindowsKeyboardProbe input, string engineId, string receiverId)
        {
            if (shell.CartPageOpen) yield return Click(input, "cartBack");
            if (game.ScreenName != "Parts" || shell.Root.Q("enginePage")?.ClassListContains("hidden") == false)
                yield return Click(input, "navBuild");
            yield return Click(input, "partsEngines");
            yield return PartEngineClick(input, "engineCard:" + engineId);
            yield return Click(input, "engineSwap");
            yield return PartDialogClick(input, "engineSwapTarget:" + receiverId);
            Check(shell.ModalOpen && shell.Root.Q("engineSwapPreview") != null &&
                shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy == true,
                "Real engine workshop opens an enabled prepared swap preview for receiver " + receiverId + ".");
        }

        CheckoutReceiptIntentBody ReadCheckoutIntent(string operationId)
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true);
            byte[] value = (byte[])db.QueryValues("SELECT value_blob FROM " + TypedCheckoutReceiptRecords.IntentTable + " WHERE operation_id=?",
                CheckoutReceiptIntentCodec.MaximumBytes, operationId).Single()[0];
            return CheckoutReceiptIntentCodec.Decode(value);
        }

        string ReadCommandKind(string operationId)
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true);
            return db.Scalar("SELECT command_kind FROM operation_receipts WHERE operation_id=?", operationId);
        }

        void CheckBackupMatchesCurrent(PlayerProfile expected, long expectedCommit, string engineId, string targetCarId, string label)
        {
            ProfileStore.Flush();
            using (var primary = new SqliteNative(ProfileStore.FilePath, true))
            using (var backup = new SqliteNative(ProfileStore.FilePath + ".bak", true))
            {
                Check(primary.Scalar("PRAGMA integrity_check") == "ok" && backup.Scalar("PRAGMA integrity_check") == "ok" &&
                    primary.Query("PRAGMA foreign_key_check").Count == 0 && backup.Query("PRAGMA foreign_key_check").Count == 0,
                    label + " both pass SQLite integrity and foreign-key checks.");
                string currentSchema = SqliteStateStore.CurrentSelectedSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Check(primary.Scalar("PRAGMA user_version") == currentSchema && backup.Scalar("PRAGMA user_version") == currentSchema &&
                    primary.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == expectedCommit.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                    backup.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == expectedCommit.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                    primary.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == backup.Scalar("SELECT value FROM state_meta WHERE name='records_digest'"),
                    label + " primary and recovery copy share the current schema, commit and authenticated record digest.");
                Check(primary.Scalar("SELECT parent_vehicle_id FROM engine_placements WHERE engine_id=?", engineId) == targetCarId &&
                    backup.Scalar("SELECT parent_vehicle_id FROM engine_placements WHERE engine_id=?", engineId) == targetCarId &&
                    expected.engines.Any(engine => engine.instanceId == engineId && engine.parentVehicleId == targetCarId),
                    label + " primary and recovery copy reopen the exact installed engine placement.");
            }
        }
#endif
    }
}
