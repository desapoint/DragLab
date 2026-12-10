using System;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using Unity.Profiling;

namespace DragLab.Runtime
{
    internal enum NativeCartCheckoutState { Idle, Pending, CheckSave, Recover, Failed, Succeeded }

    public sealed partial class PrototypeGame
    {
        static readonly ProfilerMarker CheckoutQuoteMarker = new ProfilerMarker("DragLab.Checkout.Quote");
        static readonly ProfilerMarker CheckoutAcceptMarker = new ProfilerMarker("DragLab.Checkout.Accept");
        static readonly ProfilerMarker CheckoutPrepareMarker = new ProfilerMarker("DragLab.Checkout.Prepare");
        static readonly ProfilerMarker CheckoutPublishMarker = new ProfilerMarker("DragLab.Checkout.Publish");

        TypedCheckoutOperation nativeCheckout;
        NativeCartCheckoutState nativeCheckoutState;
        string nativeCheckoutStatus;
        TypedSaveSlotBinding failedCheckoutBinding;
        TypedSaveSlotBinding pendingCheckoutBinding;
        long pendingCheckoutEpoch;
        bool pendingCheckoutIsSwap;
        bool pendingCheckoutChangesCart;

        internal bool UsesTypedNativeCheckout => ProfileStore.SelectedUsesSchema4(ProfileStore.FilePath);
        internal NativeCartCheckoutState NativeCheckoutState => nativeCheckoutState;
        internal string NativeCheckoutStatus => nativeCheckoutStatus;
        internal bool NativeCheckoutBlocksMutation => nativeCheckoutState == NativeCartCheckoutState.Pending ||
            nativeCheckoutState == NativeCartCheckoutState.CheckSave || nativeCheckoutState == NativeCartCheckoutState.Recover;
        internal bool NativeCommerceSaveBlocksMutation => NativeCheckoutBlocksMutation || MaintenanceReservationBlocksMutation || NativeInventoryMoveBlocksMutation;
        internal bool PendingSaveBlocksMutation => NativeCommerceSaveBlocksMutation || ManualRefillBlocksMutation;
        string PendingSaveStatus => NativeCheckoutBlocksMutation ? NativeCheckoutStatus :
            MaintenanceReservationBlocksMutation ? MaintenanceReservationStatus :
            NativeInventoryMoveBlocksMutation ? NativeInventoryMoveStatus : ManualRefillStatus;

        internal bool BlockForPendingSave()
        {
            if (!PendingSaveBlocksMutation) return false;
            notice = PendingSaveStatus;
            return true;
        }

        internal TypedCheckoutQuote IssueNativeCheckoutQuote(PreparedEngineSwap swap = null)
        {
            using var timing = CheckoutQuoteMarker.Auto();
            string problem = NativeCheckoutAdmissionError(swap != null);
            if (problem != null) throw new InvalidOperationException(problem);
            RefreshOwnerAfterCheckoutFailure(cart.Count > 0);
            if (cart.Count > 0 && !RequestNativePartsLayoutWarmup(profile.catalog))
                throw new InvalidOperationException("Preparing the parts catalogue. Open checkout again shortly.");
            TypedCheckoutQuote quote;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using (var scope = FramePacingProbe.MeasureCheckoutWork(0, FramePacingProbe.CheckoutPhase.QuoteIssue))
            {
#endif
            quote = TypedCheckoutQuote.Issue(profile, cart, RuntimeEntropy.UtcNow.Ticks, Costs.quoteSeconds, PricingPolicy, swap);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                scope?.Complete();
            }
#endif
            nativeCheckoutState = NativeCartCheckoutState.Idle;
            nativeCheckoutStatus = null;
            return quote;
        }

        internal bool BeginNativeCartCheckout(TypedCheckoutQuote quote)
        {
            using var timing = CheckoutAcceptMarker.Auto();
            bool isSwap = quote?.Terms.Swap != null;
            string problem = NativeCheckoutAdmissionError(isSwap);
            if (problem != null)
            {
                nativeCheckoutStatus = problem;
                return false;
            }

            pendingCheckoutIsSwap = isSwap;
            pendingCheckoutChangesCart = quote?.Terms.Rows.Count > 0;
            nativeCheckout ??= new TypedCheckoutOperation(new TypedCheckoutCoordinator());
            bool started = nativeCheckout.TryBegin(profile, quote, cart, RuntimeEntropy.UtcNow.Ticks, PricingPolicy, out problem);
            if (!started && nativeCheckout.Lease == null)
            {
                SetNativeCheckoutFailure(problem);
                return false;
            }
            nativeCheckoutState = NativeCartCheckoutState.Pending;
            nativeCheckoutStatus = isSwap ? "Saving engine swap…" : "Saving checkout…";
            pendingCheckoutBinding = quote.Binding;
            pendingCheckoutEpoch = quote.OwnerEpoch;
            return true;
        }

        string NativeCheckoutAdmissionError(bool swap)
        {
            if (!UsesTypedNativeCheckout || profile == null || resetRequired || Build == null ||
                screen != "Parts" || (cart.Count == 0 ? !swap : cartOwner != Build.instanceId))
                return swap ? "Open the selected car’s engine workshop before swapping." :
                    "Open the selected car’s cart before checkout.";
            if (PendingSaveBlocksMutation) return PendingSaveStatus;
            if (PreferenceWriteLease.IsHeld) return PreferenceWriteLease.BusyMessage;
            if (pendingAction != null || ResultSettlementPending || race != null && !liveRunClosed)
                return "Finish saving the current action before checkout.";
            return null;
        }

        void UpdateNativeCheckout()
        {
            if (nativeCheckoutState == NativeCartCheckoutState.Pending)
            {
                nativeCheckout.Poll();
                switch (nativeCheckout.State)
                {
                    case TypedCheckoutCoordinatorState.ReadyToPrepare:
                        nativeCheckout.TryStartAssembly(out _);
                        break;
                    case TypedCheckoutCoordinatorState.ReadyToApplyPatch:
                        using (CheckoutPrepareMarker.Auto()) nativeCheckout.TryPrepareAndCommit(out _);
                        break;
                    case TypedCheckoutCoordinatorState.Terminal:
                        var outcome = nativeCheckout.Outcome;
                        if (nativeCheckout.TryDismissTerminal(out var cleanupError))
                        {
                            if (!ProfileStore.TryGetCommandOwner(profile, out _)) failedCheckoutBinding = pendingCheckoutBinding;
                            pendingCheckoutBinding = null;
                            SetNativeCheckoutFailure(outcome?.Error);
                        }
                        else nativeCheckoutStatus = cleanupError;
                        break;
                    case TypedCheckoutCoordinatorState.OutcomeUnknown:
                        nativeCheckoutState = NativeCartCheckoutState.CheckSave;
                        nativeCheckoutStatus = pendingCheckoutIsSwap ? "Engine swap status is uncertain. Check the save." :
                            "Checkout status is uncertain. Check the save for this payment.";
                        break;
                    case TypedCheckoutCoordinatorState.CommittedAwaitingHandling:
                        using (CheckoutPublishMarker.Auto())
                        {
                            if (nativeCheckout.TryPublish(out var publishError)) FinishNativeCheckout();
                            else
                            {
                                nativeCheckoutState = NativeCartCheckoutState.Recover;
                                nativeCheckoutStatus = publishError;
                            }
                        }
                        break;
                }
            }
            nativeMenu?.UpdateNativeCheckoutDialog();
        }

        internal bool ResolveNativeCartCheckout()
        {
            if (nativeCheckoutState == NativeCartCheckoutState.CheckSave)
            {
                if (!nativeCheckout.TryReconcile(out var error))
                {
                    nativeCheckoutStatus = error;
                    return false;
                }
                nativeCheckoutState = NativeCartCheckoutState.Pending;
                nativeCheckoutStatus = pendingCheckoutIsSwap ? "Checking the saved engine swap…" : "Checking the saved payment…";
                return true;
            }
            if (nativeCheckoutState != NativeCartCheckoutState.Recover) return false;
            var result = nativeCheckout.Outcome?.Result;
            if (!nativeCheckout.TryRecover(out var recovered, out var recoveryError))
            {
                nativeCheckoutStatus = recoveryError;
                return false;
            }
            profile = recovered;
            settings = profile.driving;
            FinishNativeCheckout(retainCurrentDraft: profile.storageCommit > result.CommitAfter);
            return true;
        }

        void SetNativeCheckoutFailure(string problem)
        {
            nativeCheckoutState = NativeCartCheckoutState.Failed;
            nativeCheckoutStatus = !string.IsNullOrEmpty(problem) ? problem : pendingCheckoutIsSwap ?
                "Engine swap was declined. Review the swap again." : "Checkout was declined. Review your cart.";
        }

        void RefreshOwnerAfterCheckoutFailure(bool requireCartOwner)
        {
            if (failedCheckoutBinding == null) return;
            ProfileStore.CaptureSelectedContext(out var slot, out var path, out var epoch);
            var binding = new TypedSaveSlotBinding(path, slot, failedCheckoutBinding.ResetGeneration);
            if (epoch != pendingCheckoutEpoch || !failedCheckoutBinding.Matches(binding))
                throw new InvalidOperationException("The selected save changed. Open its cart again.");

            var refreshed = ProfileStore.Load(false);
            if (!ProfileStore.TryGetCommandOwner(refreshed, out var current) || !binding.Matches(current))
                throw new InvalidOperationException("The selected save could not be verified for checkout.");
            profile = refreshed;
            settings = profile.driving;
            failedCheckoutBinding = null;
            pendingCheckoutBinding = null;
            InvalidateCheckoutViews();
            if (Build == null || (requireCartOwner && Build.instanceId != cartOwner))
                throw new InvalidOperationException("The selected car changed. Open its cart again.");
        }

        void FinishNativeCheckout(bool retainCurrentDraft = false)
        {
            if (pendingCheckoutChangesCart || retainCurrentDraft)
            {
                cart.Clear();
                cartOwner = null;
                if (!retainCurrentDraft) cartOwner = Build?.instanceId;
                else if (Build != null) EnsureCartOwner();
            }
            failedCheckoutBinding = null;
            pendingCheckoutBinding = null;
            InvalidateCheckoutViews();
            nativeCheckoutState = NativeCartCheckoutState.Succeeded;
            notice = nativeCheckoutStatus = pendingCheckoutIsSwap ? "Engine swap complete." : "Checkout complete.";
        }

        void InvalidateCheckoutViews()
        {
            previewCart = false;
            previewDefinitionId = previewInstanceId = null;
            previewRemoval = null;
            statsKey = cartPriceKey = offerTemplateKey = lastBenchmarkKey = null;
            setupPlan = null;
            draft = null;
            paymentCosts.Clear();
            nativeMenu?.InvalidateOwnedGrid();
        }
    }
}
