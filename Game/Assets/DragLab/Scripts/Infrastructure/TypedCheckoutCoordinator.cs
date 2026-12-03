using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal interface ITypedCheckoutExecutor
    {
        CheckoutDurableBaseline ReadBaseline(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected, CheckoutBaselineRequest request);
        TypedCheckoutWriteOutcome Commit(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command);
        TypedCheckoutWriteOutcome Reconcile(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command);
    }

    internal sealed class SqliteTypedCheckoutExecutor : ITypedCheckoutExecutor
    {
        public CheckoutDurableBaseline ReadBaseline(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected, CheckoutBaselineRequest request)
            => SqliteStateStore.ReadCheckoutBaseline(binding, expected, request);
        public TypedCheckoutWriteOutcome Commit(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
            => SqliteStateStore.CommitCheckout(binding, command);
        public TypedCheckoutWriteOutcome Reconcile(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
            => SqliteStateStore.ReconcileCheckout(binding, command);
    }

    internal enum TypedCheckoutCoordinatorState
    {
        Idle, BaselineInFlight, ReadyToPrepare, AssemblyInFlight, ReadyToApplyPatch, CommitInFlight, ReconcileInFlight,
        OutcomeUnknown, Terminal, CommittedAwaitingHandling
    }

    /// <summary>Single retained, owner-thread checkout with bounded asynchronous SQLite work.</summary>
    internal sealed class TypedCheckoutCoordinator : ITypedOwnerOperation
    {
        sealed class Completion
        {
            internal CheckoutDurableBaseline Baseline;
            internal TypedCheckoutWriteCommand Command;
            internal TypedCheckoutOwnerPatch.PreparedValues OwnerValues;
            internal TypedCheckoutWriteOutcome Outcome;
            internal string Error;
            internal double AssemblyMilliseconds, OwnerValuesMilliseconds;
            internal int Ready, DispatchGate;
            internal void Publish(CheckoutDurableBaseline value, TypedCheckoutWriteOutcome result, string error)
            {
                if (Interlocked.CompareExchange(ref Ready, -1, 0) != 0) return;
                Baseline = value; Outcome = result; Error = error;
                Volatile.Write(ref Ready, 1);
            }
        }

        sealed class Pending
        {
            internal TypedSaveSlotBinding Binding;
            internal SqliteStateOwnerReceipt Receipt;
            internal CheckoutBaselineRequest Request;
            internal CheckoutDurableBaseline Baseline;
            internal TypedCheckoutWriteCommand Command;
            internal TypedCheckoutOwnerPatch.PreparedValues OwnerValues;
            internal double AssemblyMilliseconds, OwnerValuesMilliseconds;
            internal string AssemblyOperationId;
            internal Completion Completion;
            internal bool CancelRequested;
            internal string CancelReason;
        }

        readonly int ownerThreadId;
        readonly ITypedCheckoutExecutor executor;
        readonly Func<WaitCallback, bool> queue;
        Pending pending;
        TypedCheckoutCoordinatorState state;
        TypedCheckoutWriteOutcome outcome;
        bool dispatching;

        internal TypedCheckoutCoordinator(ITypedCheckoutExecutor executor = null, Func<WaitCallback, bool> queue = null)
        {
            this.executor = executor ?? new SqliteTypedCheckoutExecutor();
            this.queue = queue ?? ThreadPool.QueueUserWorkItem;
            ownerThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        internal bool HasPending { get { CheckOwner(); return pending != null; } }
        bool ITypedOwnerOperation.HasPending => HasPending;
        bool ITypedOwnerOperation.HasCommittedOutcome => HasPending && PendingState == TypedCheckoutCoordinatorState.CommittedAwaitingHandling;
        bool ITypedOwnerOperation.Acknowledge(bool ownerHandled, out string error) => Acknowledge(ownerHandled, out error);
        internal TypedCheckoutCoordinatorState PendingState { get { CheckOwner(); return state; } }
        internal CheckoutDurableBaseline PendingBaseline { get { CheckOwner(); return pending?.Baseline; } }
        internal TypedCheckoutWriteCommand PendingCommand { get { CheckOwner(); return pending?.Command; } }
        internal TypedCheckoutOwnerPatch.PreparedValues PendingOwnerValues { get { CheckOwner(); return pending?.OwnerValues; } }
        internal TypedCheckoutWriteOutcome PendingOutcome { get { CheckOwner(); return outcome; } }
        internal double PendingAssemblyMilliseconds { get { CheckOwner(); return pending?.AssemblyMilliseconds ?? 0; } }
        internal double PendingOwnerValuesMilliseconds { get { CheckOwner(); return pending?.OwnerValuesMilliseconds ?? 0; } }

        internal bool TryBegin(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt receipt,
            CheckoutBaselineRequest request, out string error)
        {
            CheckOwner(); error = null;
            if (pending != null) { error = "A checkout operation is already retained."; return false; }
            if (binding == null || receipt == null || request == null) { error = "A selected binding, owner receipt, and baseline request are required."; return false; }
            if (binding.ResetGeneration != receipt.Generation) { error = "Checkout binding and owner receipt generations differ."; return false; }
            var target = new Pending { Binding = binding, Receipt = receipt, Request = request };
            pending = target; state = TypedCheckoutCoordinatorState.BaselineInFlight;
            if (!Dispatch(target, Work.Baseline, out error)) { Release(); return false; }
            return true;
        }

        internal void Poll()
        {
            CheckOwner(); var current = pending; var completion = current?.Completion;
            if (dispatching || completion == null || Volatile.Read(ref completion.Ready) != 1) return;
            current.Completion = null;
            if (state == TypedCheckoutCoordinatorState.BaselineInFlight)
            {
                if (current.CancelRequested) { state = TypedCheckoutCoordinatorState.Terminal; outcome = Rejected(current.CancelReason ?? "Checkout preparation was cancelled."); return; }
                if (completion.Error != null || completion.Baseline == null || !ValidBaseline(current, completion.Baseline))
                {
                    state = TypedCheckoutCoordinatorState.Terminal;
                    outcome = Rejected(completion.Error ?? "Checkout baseline was missing or did not match its selected owner and request.");
                    return;
                }
                current.Baseline = completion.Baseline; state = TypedCheckoutCoordinatorState.ReadyToPrepare; return;
            }
            if (state == TypedCheckoutCoordinatorState.AssemblyInFlight)
            {
                current.AssemblyMilliseconds = completion.AssemblyMilliseconds;
                current.OwnerValuesMilliseconds = completion.OwnerValuesMilliseconds;
                if (current.CancelRequested)
                { state = TypedCheckoutCoordinatorState.Terminal; outcome = Rejected(current.CancelReason ?? "Checkout preparation was cancelled."); return; }
                var prepared = completion.OwnerValues;
                if (completion.Error != null || prepared == null || !ReferenceEquals(prepared.Baseline, current.Baseline) ||
                    !ReferenceEquals(prepared.Command, completion.Command) || !ValidCommand(current, completion.Command) ||
                    completion.Command.Intent.Identity.OperationId != current.AssemblyOperationId)
                {
                    state = TypedCheckoutCoordinatorState.Terminal;
                    outcome = Rejected(completion.Error ?? "Checkout assembly returned a command that did not match its retained binding or operation.");
                    return;
                }
                current.Command = completion.Command;
                current.OwnerValues = prepared;
                state = TypedCheckoutCoordinatorState.ReadyToApplyPatch; return;
            }
            outcome = completion.Outcome ?? Unknown(completion.Error ?? "Checkout worker returned no outcome.");
            switch (outcome.Status)
            {
                case TypedCheckoutCommitStatus.Committed:
                case TypedCheckoutCommitStatus.Replayed: state = TypedCheckoutCoordinatorState.CommittedAwaitingHandling; break;
                case TypedCheckoutCommitStatus.OutcomeUnknown: state = TypedCheckoutCoordinatorState.OutcomeUnknown; break;
                default: state = TypedCheckoutCoordinatorState.Terminal; break;
            }
        }

        internal bool TryCommit(TypedCheckoutWriteCommand command, out string error)
            => TryQueueCommit(command, TypedCheckoutCoordinatorState.ReadyToApplyPatch, out error);

#if UNITY_EDITOR
        // Synthetic storage-isolation checks have no live owner or payable effects to assemble.
        internal bool TryCommitBaselineForChecks(TypedCheckoutWriteCommand command, out string error)
            => TryQueueCommit(command, TypedCheckoutCoordinatorState.ReadyToPrepare, out error);
#endif

        bool TryQueueCommit(TypedCheckoutWriteCommand command, TypedCheckoutCoordinatorState readyState, out string error)
        {
            CheckOwner(); error = null;
            if (pending == null || state != readyState || pending.Completion != null || pending.Baseline == null)
            { error = "Checkout is not ready to queue its write."; return false; }
            if (readyState == TypedCheckoutCoordinatorState.ReadyToApplyPatch && !ReferenceEquals(command, pending.Command))
            { error = "The exact detached command prepared for owner patch application is required."; return false; }
            if (!ValidCommand(pending, command)) { error = "Checkout command does not match the pinned binding, baseline versions, car, or economy."; return false; }
            pending.Command = command;
            state = TypedCheckoutCoordinatorState.CommitInFlight;
            if (!Dispatch(pending, Work.Commit, out error))
            { state = readyState; if (readyState == TypedCheckoutCoordinatorState.ReadyToPrepare) pending.Command = null; return false; }
            pending.Baseline = null;
            pending.OwnerValues = null;
            return true;
        }

        internal bool TryAssemble(CheckoutReceiptIntentBody accepted, ScopedCartPayment payment,
            IReadOnlyList<string> heldDealerIds, out string error, bool measureWorker = false)
        {
            CheckOwner(); error = null;
            if (pending == null || state != TypedCheckoutCoordinatorState.ReadyToPrepare || pending.Completion != null || pending.Baseline == null)
            { error = "A validated checkout baseline must be ready before assembly."; return false; }
            if (accepted == null || payment == null || heldDealerIds == null)
            { error = "Accepted checkout inputs and held dealer IDs are required."; return false; }
            if (accepted.QuoteId == null || !StateCommandIdentity.ValidToken(accepted.QuoteId, 192))
            { error = "Accepted checkout operation ID is invalid."; return false; }
            var detachedHeldDealerIds = Array.AsReadOnly(heldDealerIds.ToArray());
            pending.AssemblyOperationId = accepted.QuoteId;
            state = TypedCheckoutCoordinatorState.AssemblyInFlight;
            if (!Dispatch(pending, Work.Assemble, out error, accepted, payment, detachedHeldDealerIds, measureWorker))
            { state = TypedCheckoutCoordinatorState.ReadyToPrepare; pending.AssemblyOperationId = null; return false; }
            return true;
        }

        internal bool TryCancelPreparation(string reason, out string error)
        {
            CheckOwner(); error = null;
            if (pending == null || (state != TypedCheckoutCoordinatorState.BaselineInFlight && state != TypedCheckoutCoordinatorState.ReadyToPrepare &&
                state != TypedCheckoutCoordinatorState.AssemblyInFlight && state != TypedCheckoutCoordinatorState.ReadyToApplyPatch))
            { error = "Checkout preparation can no longer be cancelled after a write may have started."; return false; }
            if (state == TypedCheckoutCoordinatorState.BaselineInFlight || state == TypedCheckoutCoordinatorState.AssemblyInFlight)
            {
                pending.CancelRequested = true; pending.CancelReason = reason;
                return true;
            }
            outcome = Rejected(reason ?? "Checkout preparation was cancelled."); state = TypedCheckoutCoordinatorState.Terminal;
            return true;
        }

        internal bool TryReconcile(out string error)
        {
            CheckOwner(); error = null;
            if (pending == null || pending.Command == null || state != TypedCheckoutCoordinatorState.OutcomeUnknown || pending.Completion != null)
            { error = "Only a retained unknown checkout can be reconciled."; return false; }
            state = TypedCheckoutCoordinatorState.ReconcileInFlight;
            if (!Dispatch(pending, Work.Reconcile, out error)) { state = TypedCheckoutCoordinatorState.OutcomeUnknown; return false; }
            return true;
        }

        internal bool Acknowledge(bool ownerHandled, out string error)
        {
            CheckOwner(); error = null;
            if (pending == null) { error = "There is no retained checkout to acknowledge."; return false; }
            if (state == TypedCheckoutCoordinatorState.Terminal) { Release(); return true; }
            if (state != TypedCheckoutCoordinatorState.CommittedAwaitingHandling || !ownerHandled)
            { error = "A committed checkout remains retained until its owner handles the result."; return false; }
            Release(); return true;
        }

        enum Work { Baseline, Assemble, Commit, Reconcile }
        bool Dispatch(Pending target, Work work, out string error, CheckoutReceiptIntentBody accepted = null,
            ScopedCartPayment payment = null, IReadOnlyList<string> heldDealerIds = null, bool measureWorker = false)
        {
            error = null; var completion = new Completion(); target.Completion = completion;
            // Capture immutable persistence values and the executor only. The callback never closes over coordinator/owner/profile state.
            var workerExecutor = executor; var binding = target.Binding; var receipt = target.Receipt;
            var request = target.Request; var command = target.Command; var baselineSnapshot = target.Baseline;
            var operationId = target.AssemblyOperationId;
            int dispatchThreadId = ownerThreadId;
            dispatching = true;
            try
            {
                bool queueAccepted = queue(_ =>
                {
                    if (Thread.CurrentThread.ManagedThreadId == dispatchThreadId)
                    {
                        if (Interlocked.CompareExchange(ref completion.DispatchGate, 2, 0) == 0)
                        {
                            const string issue = "Checkout work was delivered on the owner thread without entering storage.";
                            // A delayed owner-thread callback can arrive after Queue returned successfully.
                            // Publish definite no-executor evidence so the reserved mailbox can drain.
                            completion.Publish(null, work == Work.Reconcile ? Unknown(issue) : Rejected(issue), issue);
                        }
                        return;
                    }
                    if (Interlocked.CompareExchange(ref completion.DispatchGate, 1, 0) != 0) return;
                    CheckoutDurableBaseline baseline = null;
                    TypedCheckoutWriteCommand assembled = null;
                    TypedCheckoutOwnerPatch.PreparedValues prepared = null;
                    TypedCheckoutWriteOutcome result = null;
                    string failure = null;
                    double assemblyMilliseconds = 0;
                    double ownerValuesMilliseconds = 0;
                    try
                    {
                        switch (work)
                        {
                            case Work.Baseline: baseline = workerExecutor.ReadBaseline(binding, receipt, request); break;
                            case Work.Assemble:
                            {
                                long start = measureWorker ? Stopwatch.GetTimestamp() : 0;
                                assembled = CheckoutCommandAssembly.Prepare(accepted, operationId, payment, baselineSnapshot, heldDealerIds);
                                long assembledAt = measureWorker ? Stopwatch.GetTimestamp() : 0;
                                prepared = new TypedCheckoutOwnerPatch.PreparedValues(payment, baselineSnapshot, assembled);
                                if (measureWorker)
                                {
                                    assemblyMilliseconds = (assembledAt - start) * (1000.0 / Stopwatch.Frequency);
                                    ownerValuesMilliseconds = (Stopwatch.GetTimestamp() - assembledAt) * (1000.0 / Stopwatch.Frequency);
                                }
                                break;
                            }
                            case Work.Commit: result = ValidateOutcome(command, workerExecutor.Commit(binding, command), false); break;
                            default: result = ValidateOutcome(command, workerExecutor.Reconcile(binding, command), true); break;
                        }
                    }
                    catch (Exception ex) { failure = ex.Message; }
                    completion.Command = assembled;
                    completion.OwnerValues = prepared;
                    completion.AssemblyMilliseconds = assemblyMilliseconds;
                    completion.OwnerValuesMilliseconds = ownerValuesMilliseconds;
                    completion.Publish(baseline, result, failure);
                });
                if (Volatile.Read(ref completion.DispatchGate) == 2 ||
                    (!queueAccepted && Interlocked.CompareExchange(ref completion.DispatchGate, 2, 0) != 1))
                { target.Completion = null; error = "The checkout worker could not be scheduled."; return false; }
                return true;
            }
            catch (Exception ex)
            {
                if (Interlocked.CompareExchange(ref completion.DispatchGate, 2, 0) != 1)
                { target.Completion = null; error = "The checkout worker could not be scheduled: " + ex.Message; return false; }
                return true; // Callback entered: retain the operation until its mailbox is published.
            }
            finally { dispatching = false; }
        }

        static bool ValidBaseline(Pending target, CheckoutDurableBaseline baseline)
        {
            if (!target.Binding.Matches(baseline.Binding) || !SameReceipt(target.Receipt, baseline.OwnerReceipt) || baseline.Request == null) return false;
            var a = target.Request; var b = baseline.Request;
            return a.CarId == b.CarId && a.AssetIds.SequenceEqual(b.AssetIds, StringComparer.Ordinal) &&
                a.OwnerIds.SequenceEqual(b.OwnerIds, StringComparer.Ordinal) && a.StockOrders.SequenceEqual(b.StockOrders);
        }

        static bool ValidCommand(Pending target, TypedCheckoutWriteCommand command)
        {
            if (command == null || !target.Binding.Matches(command.ExpectedBinding)) return false;
            var baseline = target.Baseline; var intent = command.Intent; var result = command.Result;
            if (intent.Identity.SaveSlot != target.Binding.SaveSlot || intent.Identity.ResetGeneration != target.Binding.ResetGeneration ||
                intent.Versions.ExpectedLedgerRevision != baseline.OwnerReceipt.LedgerRevision ||
                intent.Versions.ExpectedStorageCommit != baseline.OwnerReceipt.CommitId ||
                intent.Versions.ExpectedContentVersion != baseline.OwnerReceipt.ContentRevision ||
                intent.PhysicsIdentity != baseline.OwnerReceipt.PhysicsIdentity || result.CarId != baseline.Request.CarId ||
                !SameRecord(command.ExpectedEconomy, baseline.Economy) || command.ReceiptCount != baseline.ReceiptCount ||
                command.OldestReceiptId != baseline.OldestReceiptId || command.LatestReceiptOrder != baseline.LatestReceiptOrder)
                return false;
            return true;
        }

        static TypedCheckoutWriteOutcome ValidateOutcome(TypedCheckoutWriteCommand command, TypedCheckoutWriteOutcome value, bool reconciling)
        {
            if (value == null) return Unknown("Checkout worker returned no outcome; durability is unknown.");
            switch (value.Status)
            {
                case TypedCheckoutCommitStatus.OutcomeUnknown:
                    return Unknown(value.Error ?? "Checkout durability remains unknown.");
                case TypedCheckoutCommitStatus.Committed when !reconciling:
                case TypedCheckoutCommitStatus.Replayed:
                    var result = value.Result;
                    if (result != null && value.DurableCommit is long observed && observed >= result.CommitAfter &&
                        (value.Status == TypedCheckoutCommitStatus.Replayed || observed == result.CommitAfter) &&
                        (ReferenceEquals(result, command.Result) || CheckoutReceiptResultCodec.Encode(result)
                            .SequenceEqual(CheckoutReceiptResultCodec.Encode(command.Result)))) return value;
                    return Unknown("Checkout durable result did not match the retained command and version clock.");
                case TypedCheckoutCommitStatus.Rejected when !reconciling:
                case TypedCheckoutCommitStatus.IntentMismatch when !reconciling:
                    if (value.Result == null && (!value.DurableCommit.HasValue || value.DurableCommit == command.Result.CommitBefore))
                        return value;
                    return Unknown("Checkout negative outcome contains malformed result or durable clock evidence.");
                case TypedCheckoutCommitStatus.NotCommitted when reconciling:
                    if (value.Result == null && value.DurableCommit == command.Result.CommitBefore) return value;
                    return Unknown("Checkout receipt absence did not authenticate the original durable commit.");
                default:
                    return Unknown(value.Error ?? "The lookup could not prove the result of the retained checkout.");
            }
        }

        static bool SameReceipt(SqliteStateOwnerReceipt a, SqliteStateOwnerReceipt b)
            => a != null && b != null && a.CommitId == b.CommitId && a.Generation == b.Generation &&
                a.LedgerRevision == b.LedgerRevision && a.ContentRevision == b.ContentRevision && a.PhysicsIdentity == b.PhysicsIdentity;
        static bool SameRecord(TypedStateRecord a, TypedStateRecord b)
            => a != null && b != null && a.TableName == b.TableName && a.RecordKey == b.RecordKey && a.HashHex() == b.HashHex();
        static TypedCheckoutWriteOutcome Rejected(string message)
            => new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Rejected, null, message);
        static TypedCheckoutWriteOutcome Unknown(string message)
            => new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.OutcomeUnknown, null, message);
        void Release() { pending = null; outcome = null; state = TypedCheckoutCoordinatorState.Idle; }
        void CheckOwner() { if (Thread.CurrentThread.ManagedThreadId != ownerThreadId) throw new InvalidOperationException("Typed checkout coordinator operations must run on its owner thread."); }
    }
}
