using System;
using System.Threading;
using DragLab.Domain;
using TypedOwnerLease = DragLab.Infrastructure.ProfileStore.TypedOwnerLease;

namespace DragLab.Infrastructure
{
    internal interface ITypedCartHoldExecutor
    {
        TypedCartHoldWriteOutcome Commit(TypedCartHoldWrite write);
        TypedCartHoldWriteOutcome Reconcile(TypedCartHoldWrite write, TypedCartHoldWriteOutcome prior);
    }

    internal sealed class SqliteTypedCartHoldExecutor : ITypedCartHoldExecutor
    {
        public TypedCartHoldWriteOutcome Commit(TypedCartHoldWrite write) => SqliteStateStore.CommitCartHold(write);
        public TypedCartHoldWriteOutcome Reconcile(TypedCartHoldWrite write, TypedCartHoldWriteOutcome prior)
            => SqliteStateStore.ReconcileCartHold(write, prior);
    }

    internal interface ITypedCartHoldScheduler
    {
        bool Queue(WaitCallback callback);
    }

    internal sealed class ThreadPoolTypedCartHoldScheduler : ITypedCartHoldScheduler
    {
        public bool Queue(WaitCallback callback) => ThreadPool.QueueUserWorkItem(callback);
    }

    internal enum TypedCartHoldCoordinatorState
    {
        Idle, CommitInFlight, ReconcileInFlight, OutcomeUnknown, Terminal, CommittedAwaitingHandling
    }

    /// <summary>Owns one immutable cart-hold write and its exact selected-owner lease.</summary>
    internal sealed class TypedCartHoldCoordinator : ITypedOwnerOperation
    {
        sealed class Completion
        {
            internal TypedCartHoldWriteOutcome Outcome;
            internal int Ready, DispatchGate;
            internal void Publish(TypedCartHoldWriteOutcome value)
            {
                if (Interlocked.CompareExchange(ref Ready, -1, 0) != 0) return;
                Outcome = value;
                Volatile.Write(ref Ready, 1);
            }
        }

        sealed class Pending
        {
            internal TypedSaveSlotBinding Binding;
            internal SqliteStateOwnerReceipt Owner;
            internal TypedCartHoldWrite Write;
            internal Completion Completion;
        }

        readonly int ownerThreadId;
        readonly ITypedCartHoldExecutor executor;
        readonly ITypedCartHoldScheduler scheduler;
        Pending pending;
        TypedCartHoldCoordinatorState state;
        TypedCartHoldWriteOutcome outcome;
        TypedOwnerLease lease;

        internal TypedCartHoldCoordinator(ITypedCartHoldExecutor executor = null, ITypedCartHoldScheduler scheduler = null)
        {
            this.executor = executor ?? new SqliteTypedCartHoldExecutor();
            this.scheduler = scheduler ?? new ThreadPoolTypedCartHoldScheduler();
            ownerThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        internal TypedOwnerLease Lease { get { CheckOwner(); return lease; } }
        internal TypedCartHoldWriteOutcome Outcome { get { CheckOwner(); return outcome; } }
        internal bool IsRunning { get { CheckOwner(); return state == TypedCartHoldCoordinatorState.CommitInFlight || state == TypedCartHoldCoordinatorState.ReconcileInFlight; } }
        internal TypedCartHoldCoordinatorState State { get { CheckOwner(); return state; } }
        internal bool HasPending { get { CheckOwner(); return pending != null; } }
        bool ITypedOwnerOperation.HasPending => HasPending;
        bool ITypedOwnerOperation.HasCommittedOutcome => HasPending && state == TypedCartHoldCoordinatorState.CommittedAwaitingHandling;
        bool ITypedOwnerOperation.Acknowledge(bool ownerHandled, out string error) => Acknowledge(ownerHandled, out error);

        internal bool TryBegin(PlayerProfile profile,
            Func<TypedSaveSlotBinding, SqliteStateOwnerReceipt, TypedCartHoldWrite> capture, out string error)
        {
            CheckOwner(); error = null;
            if (capture == null) { error = "A cart-hold capture callback is required."; return false; }
            if (pending != null) { error = "A cart-hold operation is already retained."; return false; }
            TypedOwnerLease acquired;
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease candidate, TypedSaveSlotBinding binding, out string reason) =>
                    BeginCapture(profile, candidate, binding, capture, out reason),
                out acquired, out error);
            lease = acquired;
            return began;
        }

        bool BeginCapture(PlayerProfile profile, TypedOwnerLease candidate, TypedSaveSlotBinding binding,
            Func<TypedSaveSlotBinding, SqliteStateOwnerReceipt, TypedCartHoldWrite> capture, out string error)
        {
            CheckOwner(); error = null;
            if (!ProfileStore.TryGetPreparingCommandOwner(profile, candidate, out var exactBinding, out var receipt) ||
                !binding.Matches(exactBinding) || receipt == null)
            { error = "The selected owner proof changed before cart-hold capture."; return false; }

            var reservation = new Pending { Binding = exactBinding, Owner = receipt };
            pending = reservation; // Reserve before caller capture can throw or re-enter.
            TypedCartHoldWrite write;
            try
            {
                write = capture(exactBinding, receipt);
                if (write == null) throw new InvalidOperationException("Cart-hold capture returned no immutable write.");
                if (write.ExpectedBinding == null || !exactBinding.Matches(write.ExpectedBinding) ||
                    !SameReceipt(receipt, write.ExpectedOwner))
                    throw new InvalidOperationException("Cart-hold write did not retain the exact selected binding and owner receipt.");
            }
            catch (Exception ex) { pending = null; error = ex.Message; return false; }

            reservation.Write = write;
            state = TypedCartHoldCoordinatorState.CommitInFlight;
            if (!Dispatch(reservation, false, out error))
            { pending = null; state = TypedCartHoldCoordinatorState.Idle; return false; }
            return true;
        }

        internal void Poll()
        {
            CheckOwner(); var current = pending; var completion = current?.Completion;
            if (completion == null || Volatile.Read(ref completion.Ready) != 1) return;
            current.Completion = null;
            outcome = ValidateOutcome(current, completion.Outcome);
            switch (outcome.Status)
            {
                case TypedCartHoldWriteStatus.Committed: state = TypedCartHoldCoordinatorState.CommittedAwaitingHandling; break;
                case TypedCartHoldWriteStatus.Unknown: state = TypedCartHoldCoordinatorState.OutcomeUnknown; break;
                default: state = TypedCartHoldCoordinatorState.Terminal; break;
            }
        }

        internal bool TryReconcile(out string error)
        {
            CheckOwner(); error = null;
            if (pending == null || state != TypedCartHoldCoordinatorState.OutcomeUnknown || pending.Completion != null)
            { error = "Only a retained unknown cart-hold outcome can be reconciled."; return false; }
            state = TypedCartHoldCoordinatorState.ReconcileInFlight;
            if (!Dispatch(pending, true, out error)) { state = TypedCartHoldCoordinatorState.OutcomeUnknown; return false; }
            return true;
        }

        internal bool TryDismiss(out string error)
        {
            CheckOwner(); error = null;
            if (pending == null || state != TypedCartHoldCoordinatorState.Terminal || outcome == null ||
                (outcome.Status != TypedCartHoldWriteStatus.RolledBack && outcome.Status != TypedCartHoldWriteStatus.Stale))
            { error = "Only a definite rollback or stale cart-hold outcome can be dismissed."; return false; }
            return ReleaseResult(outcome.Status == TypedCartHoldWriteStatus.Stale, out error);
        }

        internal bool TryDismissNoOp(out string error)
        {
            CheckOwner();
            if (state != TypedCartHoldCoordinatorState.CommittedAwaitingHandling || outcome == null ||
                !SameReceipt(outcome.ExpectedOwner, outcome.NextOwner))
            { error = "Only a verified unchanged cart reservation can be dismissed."; return false; }
            return ReleaseResult(true, out error);
        }

        bool ReleaseResult(bool invalidate, out string error)
        {
            var retainedLease = lease;
            if (!Acknowledge(true, out error)) return false;
            if (retainedLease != null)
            {
                if (invalidate) ProfileStore.InvalidateOwnerProof();
                if (invalidate ? !ProfileStore.ReleaseTypedLease(retainedLease) : !ProfileStore.ReleaseUnchangedTypedLease(retainedLease))
                { error = "Cart-hold lease could not be safely released."; return false; }
            }
            return true;
        }

        internal bool TryPublish(Func<bool> matches, Action applyPreparedHold, out string error)
        {
            CheckOwner(); error = null;
            if (pending == null || state != TypedCartHoldCoordinatorState.CommittedAwaitingHandling || outcome == null ||
                outcome.Status != TypedCartHoldWriteStatus.Committed || lease == null)
            { error = "Only the exact committed cart-hold result can be published."; return false; }
            return ProfileStore.TryPublishTypedCartHold(lease, outcome, matches, applyPreparedHold, out error);
        }

        bool Acknowledge(bool ownerHandled, out string error)
        {
            CheckOwner(); error = null;
            if (pending == null) { error = "There is no retained cart-hold operation."; return false; }
            if (state != TypedCartHoldCoordinatorState.Terminal &&
                (state != TypedCartHoldCoordinatorState.CommittedAwaitingHandling || !ownerHandled))
            { error = "An in-flight, unknown, or unhandled committed cart hold cannot be acknowledged."; return false; }
            pending = null; outcome = null; lease = null; state = TypedCartHoldCoordinatorState.Idle;
            return true;
        }

        bool Dispatch(Pending target, bool reconcile, out string error)
        {
            error = null; var completion = new Completion(); target.Completion = completion;
            var workerExecutor = executor; var workerScheduler = scheduler;
            var write = target.Write; var prior = outcome;
            int dispatchThreadId = ownerThreadId;
            try
            {
                bool queued = workerScheduler.Queue(_ =>
                {
                    if (Thread.CurrentThread.ManagedThreadId == dispatchThreadId)
                    {
                        if (Interlocked.CompareExchange(ref completion.DispatchGate, 2, 0) == 0)
                            completion.Publish(new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                                write.ExpectedOwner, null, "Cart-hold work was delivered on the owner thread without entering storage."));
                        return;
                    }
                    if (Interlocked.CompareExchange(ref completion.DispatchGate, 1, 0) != 0) return;
                    TypedCartHoldWriteOutcome result;
                    try { result = reconcile ? workerExecutor.Reconcile(write, prior) : workerExecutor.Commit(write); }
                    catch (Exception ex) { result = new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, write.ExpectedOwner, null, ex.Message); }
                    if (result == null) result = new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                        write.ExpectedOwner, null, "Cart-hold worker returned no outcome; durability is unknown.");
                    completion.Publish(result);
                });
                if (!queued && Interlocked.CompareExchange(ref completion.DispatchGate, 2, 0) == 0)
                { target.Completion = null; error = "Cart-hold worker could not be scheduled."; return false; }
                return true;
            }
            catch (Exception ex)
            {
                if (Interlocked.CompareExchange(ref completion.DispatchGate, 2, 0) == 0)
                { target.Completion = null; error = "Cart-hold worker could not be scheduled: " + ex.Message; return false; }
                return true;
            }
        }

        static TypedCartHoldWriteOutcome ValidateOutcome(Pending target, TypedCartHoldWriteOutcome received)
        {
            if (received == null) return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                target.Owner, null, "Cart-hold worker completion was missing; durability is unknown.");
            if (received.Status == TypedCartHoldWriteStatus.Unknown) return received;
            if (received.Status == TypedCartHoldWriteStatus.Stale)
            {
                if (!SameReceipt(target.Owner, received.ExpectedOwner))
                    return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, target.Owner, null,
                        "Stale cart-hold result did not identify the retained expected owner.");
                return received;
            }
            if (!SameReceipt(target.Owner, received.ExpectedOwner))
                return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, target.Owner, null,
                    "Cart-hold result did not match the retained expected owner receipt.");
            if (received.Status == TypedCartHoldWriteStatus.RolledBack)
            {
                if (!SameReceipt(target.Owner, received.NextOwner))
                    return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, target.Owner, null,
                        "Rollback result did not verify the original owner receipt.");
                return received;
            }
            if (received.Status != TypedCartHoldWriteStatus.Committed || received.NextOwner == null)
                return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, target.Owner, null,
                    "Cart-hold result was not a recognized durable outcome.");

            bool noOp = SameReceipt(target.Owner, received.NextOwner);
            bool expectedNext = noOp ||
                target.Owner.CommitId < long.MaxValue && target.Owner.LedgerRevision < long.MaxValue &&
                received.NextOwner.Generation == target.Owner.Generation &&
                received.NextOwner.CommitId == target.Owner.CommitId + 1 &&
                received.NextOwner.LedgerRevision == target.Owner.LedgerRevision + 1 &&
                received.NextOwner.ContentRevision == target.Owner.ContentRevision &&
                string.Equals(received.NextOwner.PhysicsIdentity, target.Owner.PhysicsIdentity, StringComparison.Ordinal);
            if (!expectedNext)
                return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, target.Owner, null,
                    "Committed cart-hold receipt did not match the expected owner version step.");
            return received;
        }

        internal static bool SameReceipt(SqliteStateOwnerReceipt a, SqliteStateOwnerReceipt b)
            => a != null && b != null && a.CommitId == b.CommitId && a.Generation == b.Generation &&
                a.LedgerRevision == b.LedgerRevision && a.ContentRevision == b.ContentRevision &&
                string.Equals(a.PhysicsIdentity, b.PhysicsIdentity, StringComparison.Ordinal);

        void CheckOwner()
        {
            if (Thread.CurrentThread.ManagedThreadId != ownerThreadId)
                throw new InvalidOperationException("Typed cart-hold coordinator operations must run on their owner thread.");
        }
    }
}
