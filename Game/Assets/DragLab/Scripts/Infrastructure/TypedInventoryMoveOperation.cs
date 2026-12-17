using System;
using System.Threading.Tasks;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using TypedOwnerLease = DragLab.Infrastructure.ProfileStore.TypedOwnerLease;

namespace DragLab.Infrastructure
{
    internal sealed class TypedInventoryMoveOperation : ITypedOwnerOperation
    {
        TypedInventoryMoveWrite command;
        TypedMemberInstallationWrite memberCommand;
        TypedEngineRebuildWrite rebuildCommand;
        TypedInventorySaleReceipt saleCommand;
        TypedTuneApplyCommand tuneApplyCommand;
        SqliteStateOwnerReceipt saleExpectedOwner;
        TypedSetupLoadCommand setupLoadCommand;
        SqliteStateOwnerReceipt setupLoadExpectedOwner;
        TypedSetupLoadPublication.PreparedValues setupLoadPublication;
        TypedSetupLoadPublication.LivePatch setupLoadLivePatch;
        Task<(TypedSetupLoadCommand Command, TypedInventoryMoveOutcome Outcome)> pendingSetupLoad;
        Task<(TypedInventorySaleReceipt Command, TypedInventoryMoveOutcome Outcome)> pendingSale;
        Task<TypedInventoryMoveOutcome> pending;
        internal TypedOwnerLease Lease { get; private set; }
        internal TypedInventoryMoveOutcome Outcome { get; private set; }
        internal bool IsRunning => pending != null || pendingSale != null || pendingSetupLoad != null;
        public bool HasPending => command != null || memberCommand != null || rebuildCommand != null || saleExpectedOwner != null || tuneApplyCommand != null || setupLoadExpectedOwner != null;
        public bool HasCommittedOutcome => !IsRunning && Outcome?.Status == TypedInventoryMoveStatus.Committed;

        internal bool TryBegin(PlayerProfile profile,
            Func<TypedSaveSlotBinding, SqliteStateOwnerReceipt, TypedInventoryMoveWrite> prepare, out string error)
        {
            if (HasPending)
            {
                error = "An inventory move is already awaiting its save result.";
                return false;
            }
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease lease, TypedSaveSlotBinding binding, out string reason) =>
                {
                    reason = null;
                    if (!ProfileStore.TryGetPreparingCommandOwner(profile, lease, out var exact, out var receipt) ||
                        !binding.Matches(exact))
                    {
                        reason = "The selected save changed. Review the move again.";
                        return false;
                    }
                    var request = prepare(exact, receipt);
                    if (!request.ExpectedBinding.Matches(exact) || !ReferenceEquals(request.ExpectedOwner, receipt))
                    {
                        reason = "The move could not retain the selected save proof.";
                        return false;
                    }
                    pending = StartCommit(request);
                    command = request;
                    return true;
                }, out var acquired, out error);
            Lease = acquired;
            return began;
        }

        internal bool TryBeginMemberInstallation(PlayerProfile profile,
            Func<TypedSaveSlotBinding, SqliteStateOwnerReceipt, TypedMemberInstallationWrite> prepare, out string error)
        {
            if (HasPending)
            {
                error = "An inventory move is already awaiting its save result.";
                return false;
            }
            if (prepare == null) { error = "Member installation preparation is required."; return false; }
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease lease, TypedSaveSlotBinding binding, out string reason) =>
                {
                    reason = null;
                    if (!ProfileStore.TryGetPreparingCommandOwner(profile, lease, out var exact, out var receipt) ||
                        !binding.Matches(exact))
                    {
                        reason = "The selected save changed. Review the member installation again.";
                        return false;
                    }
                    var request = prepare(exact, receipt);
                    if (!request.ExpectedBinding.Matches(exact) || !ReferenceEquals(request.ExpectedOwner, receipt))
                    {
                        reason = "The member installation could not retain the selected save proof.";
                        return false;
                    }
                    pending = StartMemberCommit(request);
                    memberCommand = request;
                    return true;
                }, out var acquired, out error);
            Lease = acquired;
            return began;
        }

        internal bool TryBeginEngineRebuild(PlayerProfile profile,
            Func<TypedSaveSlotBinding, SqliteStateOwnerReceipt, TypedEngineRebuildWrite> prepare, out string error)
        {
            if (HasPending)
            {
                error = "An engine rebuild is already awaiting its save result.";
                return false;
            }
            if (prepare == null) { error = "Engine rebuild preparation is required."; return false; }
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease lease, TypedSaveSlotBinding binding, out string reason) =>
                {
                    reason = null;
                    if (!ProfileStore.TryGetPreparingCommandOwner(profile, lease, out var exact, out var receipt) ||
                        !binding.Matches(exact))
                    {
                        reason = "The selected save changed. Review the engine rebuild again.";
                        return false;
                    }
                    var request = prepare(exact, receipt);
                    if (request == null || !request.ExpectedBinding.Matches(exact) || !ReferenceEquals(request.ExpectedOwner, receipt))
                    {
                        reason = "The engine rebuild could not retain the selected save proof.";
                        return false;
                    }
                    pending = StartRebuildCommit(request);
                    rebuildCommand = request;
                    return true;
                }, out var acquired, out error);
            Lease = acquired;
            return began;
        }

        internal bool TryBeginInventorySale(PlayerProfile profile, InventorySaleTransition transition, out string error)
        {
            if (HasPending || transition == null)
            {
                error = "An inventory sale is already awaiting its save result or has no accepted quote.";
                return false;
            }
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease lease, TypedSaveSlotBinding binding, out string reason) =>
                {
                    if (!ProfileStore.TryGetPreparingCommandOwner(profile, lease, out var exact, out var receipt) ||
                        !binding.Matches(exact) || transition.OwnerRevision != receipt.LedgerRevision ||
                        transition.StorageCommit != receipt.CommitId)
                    {
                        reason = "The selected save changed. Review the sale again.";
                        return false;
                    }
                    reason = null;
                    string operationId = Guid.NewGuid().ToString("N");
                    pendingSale = Task.Run(() => PrepareAndCommitSale(binding, receipt, transition, operationId));
                    saleExpectedOwner = receipt;
                    return true;
                }, out var acquired, out error);
            Lease = acquired;
            return began;
        }

        internal bool TryBeginTuneApply(PlayerProfile profile, PreparedTuneApply plan, out string error)
        {
            if (HasPending || plan == null)
            {
                error = "A Tune Apply is already awaiting its save result or has no accepted draft.";
                return false;
            }
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease lease, TypedSaveSlotBinding binding, out string reason) =>
                {
                    if (!ProfileStore.TryGetPreparingCommandOwner(profile, lease, out var exact, out var receipt) ||
                        !binding.Matches(exact) || plan.ExpectedRevision != receipt.LedgerRevision)
                    {
                        reason = "The selected save changed. Review the tune again.";
                        return false;
                    }
                    reason = null;
                    try
                    {
                        var request = TypedTuneApplyCommand.Prepare(profile, plan, exact, receipt,
                            Guid.NewGuid().ToString("N"), RuntimeEntropy.UtcNow.Ticks);
                        if (!request.ExpectedBinding.Matches(exact) || !ReferenceEquals(request.ExpectedOwner, receipt))
                        {
                            reason = "Tune Apply could not retain the selected save proof.";
                            return false;
                        }
                        var dispatched = Task.Run(() => TuneApplyOutcome(request,
                            SqliteStateStore.CommitTuneApply(request), reconciliation: false));
                        tuneApplyCommand = request;
                        pending = dispatched;
                        return true;
                    }
                    catch (Exception failure)
                    {
                        reason = failure.Message;
                        return false;
                    }
                }, out var acquired, out error);
            Lease = acquired;
            return began;
        }

        internal bool TryBeginSetupLoad(PlayerProfile profile, SetupLoadAcceptance acceptance, out string error)
        {
            if (HasPending || acceptance == null)
            {
                error = "A setup load is already awaiting its save result or has no accepted review.";
                return false;
            }
            bool began = ProfileStore.TryBeginTypedOperation(profile, this,
                (TypedOwnerLease lease, TypedSaveSlotBinding binding, out string reason) =>
                {
                    if (!ProfileStore.TryGetPreparingCommandOwner(profile, lease, out var exact, out var receipt) ||
                        !binding.Matches(exact) || acceptance.Revision != receipt.LedgerRevision ||
                        acceptance.StorageCommit != receipt.CommitId)
                    {
                        reason = "The selected save changed. Review the setup load again.";
                        return false;
                    }
                    try
                    {
                        var preparation = TypedSetupLoadCommand.Capture(profile, acceptance, exact, receipt,
                            Guid.NewGuid().ToString("N"), RuntimeEntropy.UtcNow.Ticks);
                        var dispatched = Task.Run(() => PrepareAndCommitSetupLoad(preparation, receipt));
                        setupLoadExpectedOwner = receipt;
                        pendingSetupLoad = dispatched;
                        reason = null;
                        return true;
                    }
                    catch (Exception failure)
                    {
                        reason = failure.Message;
                        return false;
                    }
                }, out var acquired, out error);
            Lease = acquired;
            return began;
        }

        internal void Poll()
        {
            if (pendingSetupLoad != null)
            {
                if (!pendingSetupLoad.IsCompleted) return;
                var completed = pendingSetupLoad;
                pendingSetupLoad = null;
                try
                {
                    var result = completed.GetAwaiter().GetResult();
                    setupLoadCommand = result.Command;
                    setupLoadPublication = result.Command?.Publication;
                    Outcome = result.Outcome;
                }
                catch (Exception failure) { Outcome = Unknown(failure.Message, Outcome); }
                return;
            }
            if (pendingSale != null)
            {
                if (!pendingSale.IsCompleted) return;
                var completed = pendingSale;
                pendingSale = null;
                try { (saleCommand, Outcome) = completed.GetAwaiter().GetResult(); }
                catch (Exception error) { Outcome = Unknown(error.Message, Outcome); }
                return;
            }
            if (pending == null || !pending.IsCompleted) return;
            var prior = Outcome;
            try { Outcome = pending.GetAwaiter().GetResult(); }
            catch (Exception error) { Outcome = Unknown(error.Message, prior); }
            Outcome ??= Unknown("The save did not return a result.", prior);
            pending = null;
        }

        internal bool TryCheckSave(out string error)
        {
            error = null;
            if (!HasPending || IsRunning || Outcome?.Status != TypedInventoryMoveStatus.Unknown)
            {
                error = "There is no uncertain move to check.";
                return false;
            }
            var request = command;
            var prior = Outcome;
            var sale = saleCommand;
            var tune = tuneApplyCommand;
            var setup = setupLoadCommand;
            try { pending = setup != null
                    ? Task.Run(() => SetupLoadOutcome(setup, SqliteStateStore.ReconcileSetupLoad(setup)))
                    : sale != null
                    ? Task.Run(() => ReconcileSale(sale))
                    : tune != null
                    ? Task.Run(() => TuneApplyOutcome(tune, SqliteStateStore.ReconcileTuneApply(tune), reconciliation: true))
                    : rebuildCommand != null
                    ? Task.Run(() => SqliteStateStore.ReconcileEngineRebuild(rebuildCommand, prior))
                    : memberCommand != null
                        ? Task.Run(() => SqliteStateStore.ReconcileMemberInstallation(memberCommand, prior))
                        : Task.Run(() => SqliteStateStore.ReconcileInventoryMove(request, prior)); }
            catch (Exception problem) { error = problem.Message; return false; }
            return true;
        }

        internal bool VerifyRecoveredTuneApply(SqliteStateOwnerReceipt recovered)
            => tuneApplyCommand != null && HasCommittedOutcome && recovered != null &&
                SqliteStateStore.VerifyRecoveredTuneApply(tuneApplyCommand, recovered);

        internal bool VerifyRecoveredSetupLoad(SqliteStateOwnerReceipt recovered)
            => setupLoadCommand != null && HasCommittedOutcome && recovered != null &&
                SqliteStateStore.VerifyRecoveredSetupLoad(setupLoadCommand, recovered);

        internal bool SetupLoadMatchesLive(PlayerProfile owner)
        {
            if (setupLoadCommand == null || setupLoadPublication == null || owner == null ||
                !HasCommittedOutcome || Outcome.RequiresRecovery ||
                !ReferenceEquals(Lease?.Profile, owner) ||
                !SameSetupLoadReceipt(Outcome.NextOwner, setupLoadCommand.NextOwner)) return false;
            try
            {
                setupLoadLivePatch ??= TypedSetupLoadPublication.PrepareLive(owner, setupLoadPublication);
                return setupLoadLivePatch.Matches(setupLoadPublication);
            }
            catch { return false; }
        }

        internal void ApplySetupLoad(PlayerProfile owner)
        {
            if (!SetupLoadMatchesLive(owner)) throw new InvalidOperationException("The setup load publication is no longer current.");
            setupLoadLivePatch.Apply(setupLoadPublication);
        }

        internal bool VerifyRecoveredEngineRebuild(SqliteStateOwnerReceipt recovered)
        {
            return rebuildCommand != null && HasCommittedOutcome &&
                Outcome.NextOwner != null && recovered != null &&
                SqliteStateStore.VerifyRecoveredEngineRebuild(rebuildCommand, Outcome, recovered);
        }

        internal bool VerifyRecoveredInventoryMove(SqliteStateOwnerReceipt recovered)
            => command != null && HasCommittedOutcome && SqliteStateStore.VerifyRecoveredInventoryMove(command, Outcome, recovered);

        internal bool VerifyRecoveredMemberInstallation(SqliteStateOwnerReceipt recovered)
            => memberCommand != null && HasCommittedOutcome &&
                SqliteStateStore.VerifyRecoveredMemberInstallation(memberCommand, Outcome, recovered);

        internal bool VerifyRecoveredInventorySale(SqliteStateOwnerReceipt recovered)
        {
            if (saleCommand == null || !HasCommittedOutcome || recovered == null) return false;
            var next = saleCommand.NextOwner;
            if (recovered.Generation != next.Generation || recovered.CommitId < next.CommitId ||
                recovered.LedgerRevision < next.LedgerRevision || recovered.ContentRevision != next.ContentRevision ||
                recovered.PhysicsIdentity != next.PhysicsIdentity)
                return false;
            var replay = SqliteStateStore.ReconcileInventorySale(saleCommand);
            return replay.Status == TypedCheckoutCommitStatus.Replayed && replay.DurableCommit == recovered.CommitId;
        }

        internal bool TryDismiss(out string error)
        {
            var lease = Lease;
            var status = Outcome?.Status;
            if (!Acknowledge(false, out error)) return false;
            if (status == TypedInventoryMoveStatus.RolledBack
                ? ProfileStore.ReleaseUnchangedTypedLease(lease) : ProfileStore.ReleaseTypedLease(lease))
                return true;
            error = "The move save could not release the selected profile.";
            return false;
        }

        public bool Acknowledge(bool ownerHandled, out string error)
        {
            error = null;
            var status = Outcome?.Status;
            if (!HasPending || IsRunning || status == null || status == TypedInventoryMoveStatus.Unknown ||
                status == TypedInventoryMoveStatus.Committed && !ownerHandled)
            {
                error = "The inventory move still requires a confirmed save result.";
                return false;
            }
            command = null;
            memberCommand = null;
            rebuildCommand = null;
            tuneApplyCommand = null;
            setupLoadCommand = null;
            setupLoadExpectedOwner = null;
            setupLoadPublication = null;
            setupLoadLivePatch = null;
            saleCommand = null;
            saleExpectedOwner = null;
            Outcome = null;
            Lease = null;
            return true;
        }

        TypedInventoryMoveOutcome Unknown(string error, TypedInventoryMoveOutcome prior)
            => new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                setupLoadExpectedOwner ?? saleExpectedOwner ?? rebuildCommand?.ExpectedOwner ?? memberCommand?.ExpectedOwner ?? command?.ExpectedOwner,
                prior?.NextOwner, error, prior?.BeforeDigest, prior?.AfterDigest);

        static (TypedSetupLoadCommand Command, TypedInventoryMoveOutcome Outcome) PrepareAndCommitSetupLoad(
            TypedSetupLoadCommand.Preparation preparation, SqliteStateOwnerReceipt expectedOwner)
        {
            TypedSetupLoadCommand request;
            try { request = preparation.Prepare(); }
            catch (Exception error)
            {
                bool ownerUnchanged = preparation.VerifyOriginalOwner();
                var status = ownerUnchanged ? TypedInventoryMoveStatus.RolledBack : TypedInventoryMoveStatus.Stale;
                return (null, new TypedInventoryMoveOutcome(status, expectedOwner,
                    ownerUnchanged ? expectedOwner : null, error.Message));
            }
            try { return (request, SetupLoadOutcome(request, SqliteStateStore.CommitSetupLoad(request))); }
            catch (Exception error)
            {
                return (request, new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, request.ExpectedOwner, null, error.Message));
            }
        }

        static TypedInventoryMoveOutcome SetupLoadOutcome(TypedSetupLoadCommand setup, TypedCheckoutWriteOutcome result)
        {
            switch (result.Status)
            {
                case TypedCheckoutCommitStatus.Committed:
                case TypedCheckoutCommitStatus.Replayed:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, setup.ExpectedOwner,
                        setup.NextOwner, null, requiresRecovery: result.DurableCommit != setup.NextOwner.CommitId);
                case TypedCheckoutCommitStatus.NotCommitted:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, setup.ExpectedOwner,
                        setup.ExpectedOwner, result.Error);
                case TypedCheckoutCommitStatus.Rejected:
                    return new TypedInventoryMoveOutcome(result.OwnerUnchanged ? TypedInventoryMoveStatus.RolledBack :
                        TypedInventoryMoveStatus.Stale, setup.ExpectedOwner, result.OwnerUnchanged ? setup.ExpectedOwner : null, result.Error);
                case TypedCheckoutCommitStatus.IntentMismatch:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, setup.ExpectedOwner, null, result.Error);
                default:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, setup.ExpectedOwner, null, result.Error);
            }
        }

        static bool SameSetupLoadReceipt(SqliteStateOwnerReceipt a, SqliteStateOwnerReceipt b)
            => a != null && b != null && a.CommitId == b.CommitId && a.Generation == b.Generation &&
                a.LedgerRevision == b.LedgerRevision && a.ContentRevision == b.ContentRevision && a.PhysicsIdentity == b.PhysicsIdentity;

        static (TypedInventorySaleReceipt Command, TypedInventoryMoveOutcome Outcome) PrepareAndCommitSale(
            TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, InventorySaleTransition sale, string operationId)
        {
            TypedInventorySaleReceipt request;
            try
            {
                var baseline = SqliteStateStore.ReadCheckoutBaseline(binding, owner, CheckoutBaselineRequest.FromInventorySale(sale));
                request = TypedInventorySaleReceipt.Prepare(sale, baseline, operationId);
            }
            catch (Exception error)
            {
                return (null, new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, owner, null, error.Message));
            }
            try { return (request, SaleOutcome(request, SqliteStateStore.CommitInventorySale(request))); }
            catch (Exception error)
            {
                return (request, new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, owner, null, error.Message));
            }
        }

        static TypedInventoryMoveOutcome ReconcileSale(TypedInventorySaleReceipt sale)
        {
            var observed = SqliteStateStore.ReconcileInventorySale(sale);
            // An advanced owner without an authenticated sale needs a fresh
            // validated reload before another sale can be reviewed.
            if (observed.Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                observed.DurableCommit > sale.ExpectedOwner.CommitId)
                return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, sale.ExpectedOwner, null, observed.Error);
            return SaleOutcome(sale, observed);
        }

        static TypedInventoryMoveOutcome SaleOutcome(TypedInventorySaleReceipt sale, TypedCheckoutWriteOutcome result)
        {
            switch (result.Status)
            {
                case TypedCheckoutCommitStatus.Committed:
                case TypedCheckoutCommitStatus.Replayed:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, sale.ExpectedOwner, sale.NextOwner,
                        null, requiresRecovery: result.DurableCommit != sale.NextOwner.CommitId);
                case TypedCheckoutCommitStatus.OutcomeUnknown:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, sale.ExpectedOwner, null, result.Error);
                default:
                    return new TypedInventoryMoveOutcome(result.OwnerUnchanged ? TypedInventoryMoveStatus.RolledBack :
                        TypedInventoryMoveStatus.Stale, sale.ExpectedOwner, null, result.Error);
            }
        }

        TypedInventoryMoveOutcome TuneApplyOutcome(TypedTuneApplyCommand tune, TypedCheckoutWriteOutcome result, bool reconciliation)
        {
            switch (result.Status)
            {
                case TypedCheckoutCommitStatus.Committed:
                case TypedCheckoutCommitStatus.Replayed:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, tune.ExpectedOwner,
                        tune.NextOwner, null, requiresRecovery: result.DurableCommit != tune.NextOwner.CommitId);
                case TypedCheckoutCommitStatus.NotCommitted:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, tune.ExpectedOwner,
                        tune.ExpectedOwner, result.Error);
                case TypedCheckoutCommitStatus.Rejected:
                    if (result.OwnerUnchanged)
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, tune.ExpectedOwner,
                            tune.ExpectedOwner, result.Error);
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, tune.ExpectedOwner, null, result.Error);
                case TypedCheckoutCommitStatus.IntentMismatch:
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, tune.ExpectedOwner, null, result.Error);
                case TypedCheckoutCommitStatus.OutcomeUnknown:
                    if (!reconciliation && result.DurableCommit.HasValue &&
                        result.DurableCommit.Value != tune.ExpectedOwner.CommitId)
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, tune.ExpectedOwner, null, result.Error);
                    return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, tune.ExpectedOwner, null, result.Error);
                default:
                    return new TypedInventoryMoveOutcome(reconciliation ? TypedInventoryMoveStatus.Stale : TypedInventoryMoveStatus.RolledBack,
                        tune.ExpectedOwner, tune.ExpectedOwner, result.Error);
            }
        }

        static Task<TypedInventoryMoveOutcome> StartCommit(TypedInventoryMoveWrite command)
            => Task.Run(() => SqliteStateStore.CommitInventoryMove(command));

        static Task<TypedInventoryMoveOutcome> StartMemberCommit(TypedMemberInstallationWrite command)
            => Task.Run(() => SqliteStateStore.CommitMemberInstallation(command));

        static Task<TypedInventoryMoveOutcome> StartRebuildCommit(TypedEngineRebuildWrite command)
            => Task.Run(() => SqliteStateStore.CommitEngineRebuild(command));
    }
}
