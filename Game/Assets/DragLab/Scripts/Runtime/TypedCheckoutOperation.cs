using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>Owner-thread admission and preparation for one background checkout.</summary>
    internal sealed class TypedCheckoutOperation
    {
        internal delegate void PreparePublication(ScopedCartPayment payment, CheckoutDurableBaseline baseline,
            TypedCheckoutWriteCommand command);

        readonly TypedCheckoutCoordinator coordinator;
        ProfileStore.TypedOwnerLease lease;
        TypedCheckoutQuote quote;
        ScopedCartPayment payment;
        IReadOnlyList<string> heldDealerIds;
        bool preparing;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        int checkoutWorkOperation;
#endif

        internal TypedCheckoutOperation(TypedCheckoutCoordinator coordinator)
            => this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

        internal TypedCheckoutCoordinatorState State => coordinator.PendingState;
        internal TypedCheckoutWriteOutcome Outcome => coordinator.PendingOutcome;
        internal TypedCheckoutWriteCommand Command => coordinator.PendingCommand;
        internal ProfileStore.TypedOwnerLease Lease { get { _ = State; return lease; } }

        internal bool TryBegin(PlayerProfile owner, TypedCheckoutQuote acceptedQuote, IReadOnlyList<PartCartLine> draft,
            long acceptedTick, ValuationPolicy policy, out string error)
        {
            if (coordinator.HasPending || lease != null || acceptedQuote == null)
            { error = "A free checkout operation and an active quote are required."; return false; }

            bool began = ProfileStore.TryBeginTypedOperation(owner, coordinator,
                (ProfileStore.TypedOwnerLease admitted, TypedSaveSlotBinding binding, out string startError) =>
                {
                    ScopedCartPayment acceptedPayment;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    using (var scope = FramePacingProbe.MeasureCheckoutWork(0, FramePacingProbe.CheckoutPhase.Accept))
                    {
#endif
                    acceptedPayment = acceptedQuote.AcceptLeased(owner, admitted, draft, acceptedTick, policy);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    scope?.Complete();
                    }
#endif
                    var request = CheckoutBaselineRequest.FromPayment(acceptedQuote.Terms.CarId, acceptedPayment);
                    // Worker dispatch captures only these detached keys and the durable owner proof.
                    if (!coordinator.TryBegin(binding, acceptedQuote.OwnerReceipt, request, out startError)) return false;
                    quote = acceptedQuote;
                    payment = acceptedPayment;
                    return true;
                }, out lease, out error);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (began)
            {
                checkoutWorkOperation = FramePacingProbe.BeginCheckoutWork();
                FramePacingProbe.SetCheckoutPending(true);
            }
#endif
            return began;
        }

        internal void Poll()
        {
            coordinator.Poll();
            // Publication or controlled recovery acknowledges the exact operation in ProfileStore.
            if (lease != null && !coordinator.HasPending) Clear();
        }

        internal bool TryStartAssembly(out string error)
        {
            if (State != TypedCheckoutCoordinatorState.ReadyToPrepare || preparing || lease == null)
            { error = "Checkout assembly needs an authenticated baseline."; return false; }

            preparing = true;
            try
            {
                if (!ProfileStore.TryGetRetainedCommandOwner(lease, out _, out _))
                    throw new InvalidOperationException("The selected checkout owner changed before preparation.");
                var baseline = coordinator.PendingBaseline;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.HeldDealerPresence))
                {
#endif
                    heldDealerIds = CheckoutCommandAssembly.CaptureHeldDealerPresence(lease.Profile, baseline);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    scope?.Complete();
                }
                if (coordinator.TryAssemble(quote.Terms, payment, heldDealerIds, out error, FramePacingProbe.CheckoutWorkEnabled)) return true;
#else
                if (coordinator.TryAssemble(quote.Terms, payment, heldDealerIds, out error)) return true;
#endif
            }
            catch (Exception ex) { error = ex.Message; }
            finally { preparing = false; }

            TryCancelPreparation(error, out _);
            return false;
        }

        internal bool TryPrepareAndCommit(out string error) => TryPrepareAndCommit(null, out error);

        internal bool TryPrepareAndCommit(PreparePublication preparePublication, out string error)
        {
            if (State != TypedCheckoutCoordinatorState.ReadyToApplyPatch || preparing || lease == null)
            { error = "Checkout is waiting for the assembled command."; return false; }

            preparing = true;
            try
            {
                var baseline = coordinator.PendingBaseline;
                var command = coordinator.PendingCommand;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                FramePacingProbe.RecordCheckoutWorker(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.AssembleWorker,
                    coordinator.PendingAssemblyMilliseconds);
                FramePacingProbe.RecordCheckoutWorker(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.OwnerValuesWorker,
                    coordinator.PendingOwnerValuesMilliseconds);
#endif
                preparePublication?.Invoke(payment, baseline, command);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.QuoteRecheck))
                {
#endif
                    quote.VerifyOwnerForAssembly(lease);
                    if (!heldDealerIds.SequenceEqual(CheckoutCommandAssembly.CaptureHeldDealerPresence(lease.Profile, baseline), StringComparer.Ordinal))
                        throw new InvalidOperationException("The dealer reservation changed during checkout preparation.");
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    scope?.Complete();
                }
                using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.OwnerPatch))
                {
#endif
                    ProfileStore.PrepareTypedCheckoutPublication(lease, baseline, command);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    scope?.Complete();
                }
                using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.QueueCommit))
                {
#endif
                    if (coordinator.TryCommit(command, out error))
                    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                        scope?.Complete();
#endif
                        quote = null;
                        payment = null;
                        heldDealerIds = null;
                        return true;
                    }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                }
#endif
            }
            catch (Exception ex) { error = ex.Message; }
            finally { preparing = false; }

            TryCancelPreparation(error, out _);
            return false;
        }

        internal bool TryCancelPreparation(string reason, out string error)
        {
            if (preparing || lease == null)
            { error = "Checkout preparation is not available to cancel."; return false; }
            if (!coordinator.TryCancelPreparation(reason, out error)) return false;
            quote = null;
            payment = null;
            heldDealerIds = null;
            return true;
        }

        internal bool TryReconcile(out string error)
        {
            bool reconciled;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.Reconcile))
            {
#endif
                reconciled = coordinator.TryReconcile(out error);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (reconciled) scope?.Complete();
            }
#endif
                return reconciled;
        }

        internal bool TryPublish(out string error)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.Publish))
            {
#endif
            if (!ProfileStore.TryPublishTypedCheckout(Lease, out error)) return false;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                scope?.Complete();
            }
#endif
            Clear();
            return true;
        }

        internal bool TryRecover(out PlayerProfile recovered, out string error)
        {
            recovered = null;
            var committed = Outcome;
            var command = Command;
            if (State != TypedCheckoutCoordinatorState.CommittedAwaitingHandling || lease == null ||
                command == null || committed?.Result == null || !committed.DurableCommit.HasValue)
            {
                error = "Only a confirmed checkout can recover the current save.";
                return false;
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using (var scope = FramePacingProbe.MeasureCheckoutWork(checkoutWorkOperation, FramePacingProbe.CheckoutPhase.Recovery))
            {
#endif
            if (!ProfileStore.TryControlledRecoveryLoad(lease, out var loaded, out var receipt, out error)) return false;
            var result = committed.Result;
            try
            {
                if (!ProfileStore.TryCompleteControlledRecovery(lease, loaded, receipt, command.ExpectedBinding.ResetGeneration,
                    committed.DurableCommit.Value, result.LedgerAfter, out error)) return false;
                recovered = loaded;
                Clear();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                scope?.Complete();
#endif
                return true;
            }
            catch (Exception failure)
            {
                error = "Could not verify the recovered checkout: " + failure.Message;
                return false;
            }
            finally
            {
                if (recovered == null) ProfileStore.AbandonControlledRecoveryLoad(lease);
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            }
#endif
        }

        internal bool TryDismissTerminal(out string error)
        {
            if (State != TypedCheckoutCoordinatorState.Terminal || lease == null)
            { error = "Only a checkout with a definite failure or cancellation may be dismissed."; return false; }
            var result = Outcome;
            var command = Command;
            bool unchanged = coordinator.PendingBaseline != null || command != null && result?.OwnerUnchanged == true &&
                (result.Status == TypedCheckoutCommitStatus.Rejected || result.Status == TypedCheckoutCommitStatus.NotCommitted) &&
                result.DurableCommit == command.Result.CommitBefore;
            if (!coordinator.Acknowledge(false, out error)) return false;
            // A terminal storage response can prove no debit while leaving the live owner's rows stale.
            bool released = unchanged ? ProfileStore.ReleaseUnchangedTypedLease(lease) : ProfileStore.ReleaseTypedLease(lease);
            if (!released)
            { error = "The completed checkout lease could not be released."; return false; }
            Clear();
            return true;
        }

        void Clear()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            FramePacingProbe.SetCheckoutPending(false);
            checkoutWorkOperation = 0;
#endif
            lease = null;
            quote = null;
            payment = null;
            heldDealerIds = null;
        }
    }
}
