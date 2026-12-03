#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>End-to-end regression for assembling an accepted payable cart into durable typed rows.</summary>
    public static class CheckoutCommandAssemblyChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run checkout assembly checks in a batch Editor outside play mode.");
            string run = Argument(args, "--draglab-s07-assembly-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= 11 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide an isolated diagnostic name.");
            string source = Path.GetFullPath(Argument(args, "--draglab-s07-assembly-source"));
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07ASSEMBLY", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new checkout assembly output directory.");
            Directory.CreateDirectory(root);
            string save = Path.Combine(root, "assembled-checkout.sqlite3");
            string oraclePath = Path.Combine(root, "legacy-oracle.sqlite3");
            string originalVerificationPath = ProfileStore.VerificationPath;
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int checks = 0;
            void Check(bool passed, string label)
            {
                if (!passed) throw new InvalidDataException(label);
                checks++;
                report.AppendLine("PASS " + label);
            }

            try
            {
                using (var original = new SqliteNative(source, true)) original.Backup(save);
                var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));
                string ddl = File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,
                    "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);
                var initial = SqliteStateStore.InstallSchema4(save, ddl, catalog);
                PlayerProfile owner = initial.LoadedProfile;
                var hold = owner.inventory.cart;
                if (hold == null || hold.lines.Count != 1 || hold.supply.Count == 0)
                    throw new InvalidDataException("Accepted first-car fixture must contain its held checkout row and supply.");
                PartCartLine[] lines = hold.lines.Select(line => line.Copy()).ToArray();
                string carId = hold.carId;
                string oldBrake = owner.SelectedCar.installed.slots.Single(slot => slot.slot == "Brakes").partInstanceId;
                PartDefinition brake = catalog.Find(lines[0].definitionId);
                Check(lines[0].action == CartAction.NewSet && lines[0].install && brake?.category == PartCategory.Brakes &&
                    lines[0].quantity == 1 && CartReservations.Matches(owner, carId, lines),
                    "accepted first-car fixture holds one reserved brake set installation");

                long issued = checked(owner.lastEconomyUtcTicks + 1024);
                var policy = ValuationPolicy.Defaults();
                var input = CartQueryInput.Capture(lines);
                var query = OrderedCartQueryProjection.Evaluate(owner, carId, input,
                    ReservedBuildContext.FromImportedResults(null), CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None,
                    policy, new CartQueryClockInput(issued), true, false, includeReadProvenance: false);
                if (query.RequestError != null || query.TotalResult == null || !query.TotalResult.Success || !query.TotalResult.HasTotal)
                    throw new InvalidOperationException("Accepted fixture payable query failed: " + (query.RequestError?.ErrorMessage ?? query.TotalResult?.ErrorMessage));
                var payable = PartCart.Quote(owner, carId, lines, issued, 30);
                Check(payable.total == query.TotalResult.Total && payable.total > 0 && owner.cash >= payable.total,
                    "current payable query agrees with the accepted legacy quote and available cash");

                // The old payable path is retained only as an independent semantic oracle on its own reopened copy.
                using (var original = new SqliteNative(save, true)) original.Backup(oraclePath);
                var oracle = SqliteStateStore.ReadSchema4(oraclePath, catalog).LoadedProfile;
                var oracleQuote = PartCart.Quote(oracle, carId, lines, issued, 30);
                PartCart.Checkout(oracle, oracleQuote, issued + 1);
                oracle.revision++;
                MechanicsOwnership.Ensure(oracle, catalog);
                var oracleInstalled = oracle.SelectedCar.installed.slots.Single(slot => slot.slot == "Brakes").partInstanceId;
                var oracleNewPart = oracle.parts.Single(part => part.instanceId == oracleInstalled);

                string slotId;
                using (var db = new SqliteNative(save, true)) slotId = db.Scalar("SELECT save_slot FROM operation_receipts LIMIT 1");
                var binding = new TypedSaveSlotBinding(save, slotId, initial.Generation);
                ProfileStore.VerificationPath = save;
                Check(ProfileStore.RegisterValidatedOwner(owner, slotId, save, ProfileStore.OwnerEpoch, initial.OwnerReceipt),
                    "the migrated fixture is the registered selected checkout owner");
                WaitCallback queued = null;
                var operation = new TypedCheckoutOperation(new TypedCheckoutCoordinator(queue: callback =>
                {
                    if (queued != null) throw new InvalidOperationException("Another checkout worker is already queued.");
                    queued = callback;
                    return true;
                }));
                void RunQueuedWork()
                {
                    var callback = queued ?? throw new InvalidOperationException("No checkout worker was queued.");
                    queued = null;
                    Task.Run(() => callback(null)).GetAwaiter().GetResult();
                    operation.Poll();
                }

                long quoteTime = RuntimeEntropy.UtcNow.Ticks;
                var accepted = TypedCheckoutQuote.Issue(owner, lines, quoteTime, 300, policy);
                Check(operation.TryBegin(owner, accepted, lines, quoteTime, policy, out var beginError),
                    "confirmed checkout dispatches a read-only baseline under its owner lease / " + beginError);
                Check(operation.State == TypedCheckoutCoordinatorState.BaselineInFlight &&
                    !ProfileStore.CanBeginLegacyWrite() && !ProfileStore.CanChangeSelection(),
                    "queued read keeps the selected owner fenced without doing work inline");
                RunQueuedWork();
                bool rejected = operation.TryPrepareAndCommit((_, _, _) =>
                    throw new InvalidOperationException("fixture publication preparation failure"), out var prepareError);
                Check(!rejected && prepareError == "fixture publication preparation failure" && queued == null &&
                    operation.TryDismissTerminal(out _) && ProfileStore.TryGetCommandOwner(owner, out _),
                    "failed publication preparation dispatches no write and restores the original owner proof");

                Check(operation.TryBegin(owner, accepted, lines, quoteTime, policy, out beginError),
                    "the same unspent quote can be admitted after failed preparation / " + beginError);
                RunQueuedWork();
                string previousName = owner.SelectedCar.customName;
                rejected = operation.TryPrepareAndCommit((_, _, _) => owner.SelectedCar.customName = "Changed after acceptance", out _);
                owner.SelectedCar.customName = previousName;
                Check(!rejected && queued == null && operation.TryDismissTerminal(out _),
                    "an in-place owner dependency change during preparation dispatches no write");

                Check(operation.TryBegin(owner, accepted, lines, quoteTime, policy, out beginError),
                    "unchanged quote can be admitted for the background write / " + beginError);
                RunQueuedWork();
                TypedCheckoutWriteCommand command = null;
                TypedStateRecord oldBrakeCondition = null;
                Check(operation.TryPrepareAndCommit((payment, baseline, prepared) =>
                {
                    command = prepared;
                    oldBrakeCondition = baseline.Find(TypedPartRecord.ConditionTable, oldBrake);
                    if (oldBrakeCondition == null || payment.Changes.CashAfter != command.Result.CashAfter)
                        throw new InvalidDataException("Fixture could not stage the expected owner publication.");
                }, out prepareError), "the scoped command and its publication input are ready before dispatch / " + prepareError);
                Check(operation.State == TypedCheckoutCoordinatorState.CommitInFlight && ReferenceEquals(command, operation.Command) &&
                    owner.inventory.cart == hold && owner.cash == command.Result.CashBefore,
                    "queued checkout leaves the in-memory balance and matched hold intact");
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "checkout:after-commit") throw new IOException("fixture loses checkout acknowledgement");
                };
                try { RunQueuedWork(); }
                finally { SqliteStateStore.FailureInjection = null; }
                Check(operation.State == TypedCheckoutCoordinatorState.OutcomeUnknown && !ProfileStore.CanLoadSelectedOwner() &&
                    !operation.TryDismissTerminal(out _), "lost acknowledgement retains the exact request and selected owner lease");
                Check(operation.TryReconcile(out var reconcileError), "unknown checkout schedules read-only receipt lookup / " + reconcileError);
                RunQueuedWork();
                var committed = operation.Outcome;
                Check(committed.Status == TypedCheckoutCommitStatus.Replayed && committed.Result != null &&
                    committed.DurableCommit == initial.Commit + 1 && ReferenceEquals(operation.Command, command),
                    "background lookup returns the original command result without a second write");
                SqliteStateStore.DrainBackups();
                Check(ProfileStore.TryControlledRecoveryLoad(operation.Lease, out var after, out var recoveredReceipt, out var recoveryError),
                    "the retained typed checkout can read the validated current primary for controlled recovery / " + recoveryError);
                string newBrake = after.SelectedCar.installed.slots.Single(value => value.slot == "Brakes").partInstanceId;
                var purchased = after.parts.Single(part => part.instanceId == newBrake);
                var displaced = after.parts.Single(part => part.instanceId == oldBrake);
                var reopenedOldBrakeCondition = Schema4CheckoutProfile.Capture(after).Single(row =>
                    row.TableName == TypedPartRecord.ConditionTable && row.RecordKey == oldBrake);
                var resultLine = committed.Result.Lines.Single();
                Check(recoveredReceipt.CommitId == initial.Commit + 1 && after.cash == command.Result.CashAfter &&
                    after.revision == owner.revision + 1 && after.inventory.cart == null,
                    "strict reopen contains the one-step debit and released matching hold");
                Check(newBrake == resultLine.Acquired.Single() && purchased.definitionId == lines[0].definitionId &&
                    displaced.location == PartLocation.Inventory && displaced.instanceId == oldBrake &&
                    reopenedOldBrakeCondition.HashHex() == oldBrakeCondition.HashHex() &&
                    oracleInstalled != oldBrake && oracleNewPart.definitionId == purchased.definitionId &&
                    Math.Abs(oracle.cash - after.cash) == 0,
                    "receipt identity, purchased hardware, displaced original and legacy payable oracle agree");
                Check(committed.Result.CashBefore == oracleQuote.total + oracle.cash &&
                    committed.Result.CashAfter == oracle.cash && committed.Result.HoldDisposition == CheckoutReceiptHoldDisposition.Released,
                    "durable receipt records the exact quote cash transition and released reservation");
                Check(ProfileStore.TryCompleteControlledRecovery(operation.Lease, after, recoveredReceipt, binding.ResetGeneration,
                    committed.DurableCommit.Value, committed.Result.LedgerAfter, out recoveryError),
                    "checking the exact purchased result permits acknowledgement of the recovered owner / " + recoveryError);
                operation.Poll();
                Check(operation.Lease == null && ProfileStore.TryGetCommandOwner(after, out _),
                    "acknowledged recovery hands authority to the verified owner and frees the checkout operation");

                var replay = SqliteStateStore.ReconcileCheckout(binding, command);
                Check(replay.Status == TypedCheckoutCommitStatus.Replayed && replay.Result.CashAfter == committed.Result.CashAfter &&
                    replay.Result.Lines.Single().Acquired.SequenceEqual(committed.Result.Lines.Single().Acquired) &&
                    SqliteStateStore.ReadSchema4(save, catalog).Commit == initial.Commit + 1,
                    "strictly reopened checkout replays the exact stored result without a second commit");

                string alternate = Path.Combine(root, "alternate-checkout.sqlite3");
                using (var original = new SqliteNative(oraclePath, true)) original.Backup(alternate);
                CheckRetainedHoldAndEngineMove(alternate, slotId, catalog, brake, Check);
                string stale = Path.Combine(root, "stale-hold-checkout.sqlite3");
                using (var original = new SqliteNative(oraclePath, true)) original.Backup(stale);
                CheckExpiredDealerHold(stale, slotId, catalog, brake, Check);

                string marker = "S07 checkout assembly RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 checkout assembly RESULT FAIL").AppendLine(error.ToString());
                throw;
            }
            finally
            {
                if (ProfileStore.CanChangeSelection()) ProfileStore.VerificationPath = originalVerificationPath;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "checkout-command-assembly-checks.txt"), report.ToString(), Utf8);
            }
        }

        static void CheckRetainedHoldAndEngineMove(string save, string slotId, MechanicalCatalog catalog,
            PartDefinition brake, Action<bool, string> check)
        {
            var initial = SqliteStateStore.ReadSchema4(save, catalog);
            var binding = new TypedSaveSlotBinding(save, slotId, initial.Generation);
            var owner = initial.LoadedProfile;
            string carId = owner.SelectedCar.instanceId;
            var tire = catalog.parts.First(part => part.category == PartCategory.Tires &&
                part.reputationRequired <= owner.reputation && catalog.Fits(catalog.Spec(owner.SelectedCar.vehicleId), part));
            var liveLines = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = tire.id } };
            CartReservations.Capture(owner, carId, liveLines);
            var liveHoldHashes = TypedCartHoldRecords.Capture(owner.inventory.cart).Select(row => row.HashHex()).ToArray();

            var order = new PartCartLine { action = CartAction.NewSet, definitionId = brake.id, quantity = 3 };
            var command = Assemble(initial, binding, order, "s07-assembly-bulk-reservation", out var payment);
            // Mutating a cart after applying the private candidate cannot change what was captured.
            CartReservations.Clear(owner);
            check(!payment.ReleasesHold && TypedCartHoldRecords.Capture(payment.CopyHoldBefore())
                .Select(row => row.HashHex()).SequenceEqual(liveHoldHashes), "payment freezes the separately edited live hold");
            var line = command.Result.Lines.Single();
            var stock = command.Rows.Single(delta => delta.Key.TableName == "new_part_stock");
            check(command.StockAllocations.Count == 1 && line.Acquired.Count == 3 && line.HeldUnits == 0 &&
                line.LocalUnits == 8 && line.ExpressUnits == 4 && line.Fee > 0 &&
                stock.Before.ReadInt64("units") - stock.After.ReadInt64("units") == line.LocalUnits,
                "one three-set cart line aggregates local and express purchases and debits the shelf once");
            var committed = CommitAtAcceptance(binding, command);
            check(committed.Status == TypedCheckoutCommitStatus.Committed &&
                committed.Result.HoldDisposition == CheckoutReceiptHoldDisposition.Retained,
                "checkout persists the unrelated live hold atomically with the three purchases / " + committed.Error);
            var afterBulk = SqliteStateStore.ReadSchema4(save, catalog);
            check(TypedCartHoldRecords.Capture(afterBulk.LoadedProfile.inventory.cart).Select(row => row.HashHex())
                .SequenceEqual(liveHoldHashes) && line.Acquired.All(id => afterBulk.LoadedProfile.parts.Any(part => part.instanceId == id)),
                "strict reopen retains exact edited reservation and all three distinct acquired identities");

            var express = new PartCartLine { action = CartAction.NewSet, definitionId = brake.id };
            var expressCommand = Assemble(afterBulk, binding, express, "s07-assembly-empty-shelf", out _);
            var expressLine = expressCommand.Result.Lines.Single();
            var emptyStock = expressCommand.Rows.Single(delta => delta.Key.TableName == "new_part_stock");
            check(expressLine.LocalUnits == 0 && expressLine.ExpressUnits == 4 && expressLine.Fee > 0 &&
                emptyStock.Before.ReadInt64("units") == 0 && emptyStock.Before.HashHex() == emptyStock.After.HashHex() &&
                expressCommand.StockAllocations.Single().Alias != null, "express-only checkout authenticates the empty shelf that priced it");
            var expressResult = CommitAtAcceptance(binding, expressCommand);
            check(expressResult.Status == TypedCheckoutCommitStatus.Committed, "empty-shelf express checkout commits / " + expressResult.Error);
            var afterExpress = SqliteStateStore.ReadSchema4(save, catalog);
            var bulkReplay = SqliteStateStore.ReconcileCheckout(binding, command);
            check(bulkReplay.Status == TypedCheckoutCommitStatus.Replayed && bulkReplay.DurableCommit == afterExpress.Commit &&
                bulkReplay.Result.CommitAfter == afterBulk.Commit && CheckoutReceiptResultCodec.Encode(bulkReplay.Result)
                    .SequenceEqual(CheckoutReceiptResultCodec.Encode(committed.Result)),
                "receipt lookup after a later payment returns the original result and the newer owner commit");

            var car = afterExpress.LoadedProfile.SelectedCar;
            string engineId = car.engineAssemblyId;
            string[] engineParts = car.installed.slots.Where(slot => MechanicalCatalog.EngineSlot(AssemblyOperations.Parse(slot.slot)))
                .Select(slot => slot.partInstanceId).ToArray();
            double oil = car.fluids.oilLitres;
            var carTune = TypedActiveTuneRecord.Capture(carId, car.tune).ReadBlob("value_blob");
            check(oil > 0 && engineParts.Length > 0, "engine movement fixture starts with oil and fitted hardware");
            var detach = new PartCartLine { action = CartAction.Move, assetId = engineId,
                destination = InventoryKind.Storage, destinationId = SharedInventory.Storage };
            var detachResult = CommitAtAcceptance(binding,
                Assemble(afterExpress, binding, detach, "s07-assembly-detach-engine", out _));
            check(detachResult.Status == TypedCheckoutCommitStatus.Committed &&
                detachResult.Result.Lines.Single().Retained.SequenceEqual(new[] { engineId }),
                "whole engine detaches through the typed checkout / " + detachResult.Error);
            var afterDetach = SqliteStateStore.ReadSchema4(save, catalog);
            var engine = afterDetach.LoadedProfile.engines.Single(value => value.instanceId == engineId);
            check(string.IsNullOrEmpty(afterDetach.LoadedProfile.SelectedCar.engineAssemblyId) &&
                string.IsNullOrEmpty(engine.parentVehicleId) && engine.slots.Select(slot => slot.partInstanceId).SequenceEqual(engineParts) &&
                engine.fluids.oilLitres == oil && TypedActiveTuneRecord.Capture(engineId, engine.tune).ReadBlob("value_blob")
                    .SequenceEqual(carTune), "detached engine keeps the ordered component identities, tune and oil on strict reopen");

            var attach = new PartCartLine { action = CartAction.Move, assetId = engineId,
                destination = InventoryKind.Car, destinationId = carId };
            var attachResult = CommitAtAcceptance(binding,
                Assemble(afterDetach, binding, attach, "s07-assembly-reattach-engine", out _));
            check(attachResult.Status == TypedCheckoutCommitStatus.Committed, "whole engine reattaches through checkout / " + attachResult.Error);
            var reattached = SqliteStateStore.ReadSchema4(save, catalog).LoadedProfile;
            check(reattached.SelectedCar.engineAssemblyId == engineId && reattached.SelectedCar.fluids.oilLitres == oil &&
                reattached.SelectedCar.installed.slots.Where(slot => MechanicalCatalog.EngineSlot(AssemblyOperations.Parse(slot.slot)))
                    .Select(slot => slot.partInstanceId).SequenceEqual(engineParts) &&
                reattached.engines.Single(value => value.instanceId == engineId).fluids == null,
                "reattached engine restores ordered bindings and fluid authority to the car");
        }

        static void CheckExpiredDealerHold(string save, string slotId, MechanicalCatalog catalog,
            PartDefinition brake, Action<bool, string> check)
        {
            var seeded = SqliteStateStore.ReadSchema4(save, catalog).LoadedProfile;
            var usedPart = seeded.inventory.dealer.First(offer => offer.IsPart);
            var usedUnit = seeded.inventory.dealer.First(offer => offer.IsUnit);
            var held = new[] { usedPart, usedUnit }.Select(offer => new PartCartLine
            {
                action = CartAction.BuyUsed, definitionId = offer.DefinitionId, assetId = offer.Id
            }).ToArray();
            CartReservations.Capture(seeded, seeded.SelectedCar.instanceId, held);
            seeded.inventory.cart.generation--;
            SqliteStateStore.WriteSchema4Legacy(save, SqliteStateStore.CaptureSchema4Legacy(seeded, Application.version));
            SqliteStateStore.DrainBackups();

            var initial = SqliteStateStore.ReadSchema4(save, catalog);
            var owner = initial.LoadedProfile;
            var binding = new TypedSaveSlotBinding(save, slotId, initial.Generation);
            check(owner.inventory.cart.generation < owner.inventory.market.generation &&
                held.All(line => owner.inventory.dealer.Any(offer => offer.Id == line.assetId)),
                "durable stale hold contains a used part and a used unit");
            CartReservations.Clear(owner);
            string[] expectedDealer = owner.inventory.dealer.Select(offer => offer.Id).ToArray();
            var purchase = new PartCartLine { action = CartAction.NewSet, definitionId = brake.id };
            var command = Assemble(initial, binding, purchase, "s07-assembly-expired-used-hold", out _);
            var paid = CommitAtAcceptance(binding, command);
            check(paid.Status == TypedCheckoutCommitStatus.Committed && paid.Result.HoldDisposition == CheckoutReceiptHoldDisposition.Released,
                "checkout removes both released used offers and their closed physical rows / " + paid.Error);
            var reopened = SqliteStateStore.ReadSchema4(save, catalog).LoadedProfile;
            check(reopened.inventory.cart == null && reopened.inventory.dealer.Select(offer => offer.Id).SequenceEqual(expectedDealer),
                "strict reopen preserves every unrelated used listing and order");
        }

        static TypedCheckoutWriteCommand Assemble(SqliteStateLoadResult initial, TypedSaveSlotBinding binding,
            PartCartLine row, string operationId, out ScopedCartPayment payment)
        {
            var owner = initial.LoadedProfile;
            string carId = owner.SelectedCar.instanceId;
            long issued = checked(owner.lastEconomyUtcTicks + 1024);
            var rows = new[] { row };
            var input = CartQueryInput.Capture(rows);
            var policy = ValuationPolicy.Defaults();
            var query = OrderedCartQueryProjection.Evaluate(owner, carId, input, ReservedBuildContext.FromImportedResults(null),
                CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, policy, new CartQueryClockInput(issued), true, false,
                includeReadProvenance: false);
            if (query.RequestError != null || query.TotalResult == null || !query.TotalResult.Success || !query.TotalResult.HasTotal)
                throw new InvalidDataException(operationId + " cannot quote cart / " + (query.RequestError?.ErrorMessage ?? query.TotalResult?.ErrorMessage));
            payment = ScopedCartPayment.Apply(owner, carId, input, query.TotalResult, policy, issued, checked(issued + 1));
            var baseline = SqliteStateStore.ReadCheckoutBaseline(binding, initial.OwnerReceipt, CheckoutBaselineRequest.FromPayment(carId, payment));
            var intent = new CheckoutReceiptIntentBody(carId, operationId, issued, checked(issued + TimeSpan.TicksPerSecond),
                query.TotalResult.Total, CartRowsSnapshot.Capture(rows));
            return CheckoutCommandAssembly.Prepare(intent, operationId, payment, baseline,
                CheckoutCommandAssembly.CaptureHeldDealerPresence(owner, baseline));
        }

        static TypedCheckoutWriteOutcome CommitAtAcceptance(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
            => SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick);

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name + ".");
            return args[index + 1];
        }
    }
}
#endif
