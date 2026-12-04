using System;
using System.IO;
using System.Threading;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    // Owner-thread state only. The operation is responsible for deciding when a
    // worker outcome is definite and retaining durable success until handled.
    internal interface ITypedOwnerOperation
    {
        bool HasPending { get; }
        bool HasCommittedOutcome { get; }
        bool Acknowledge(bool ownerHandled, out string error);
    }

    public static partial class ProfileStore
    {
        sealed class SelectedOwnerProof
        {
            internal PlayerProfile Profile;
            internal string Slot, Path;
            internal long Epoch, ProfileRevision, StorageCommit;
            internal SqliteStateOwnerReceipt Receipt;
        }

        sealed class CheckoutPublication
        {
            internal TypedOwnerLease Lease;
            internal TypedCheckoutOwnerPatch Patch;
            internal SelectedOwnerProof Proof;
            internal ReservedBuildOwnerBinding Reservations;
        }

        internal sealed class TypedOwnerLease
        {
            internal readonly object OwnerToken;
            internal readonly PlayerProfile Profile;
            internal readonly ITypedOwnerOperation Operation;
            internal readonly string Slot, Path;
            internal readonly long Epoch;
            internal ReservedBuildOwnerBinding PendingReservedBuildOwner;
            internal bool BeginAttempted;
            internal TypedOwnerLease(object token, PlayerProfile profile, ITypedOwnerOperation operation,
                string slot, string path, long epoch)
            { OwnerToken=token; Profile=profile; Operation=operation; Slot=slot; Path=path; Epoch=epoch; }
        }

        internal delegate bool BeginTypedOwnerOperation(TypedOwnerLease lease, TypedSaveSlotBinding binding, out string error);

        static readonly int commandOwnerThreadId = Thread.CurrentThread.ManagedThreadId;
        static SelectedOwnerProof selectedOwnerProof;
        static TypedOwnerLease typedOwnerLease;
        static CheckoutPublication checkoutPublication;
        // Allows exactly one synchronous, explicit validated recovery load for the
        // retained completed typed operation. It is never set for ordinary reads.
        static TypedOwnerLease controlledRecoveryLease;
        static bool handlingOwnerResult;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // Isolated verification may fail the load boundary without corrupting a
        // database. This hook never exists in a release player or runs on a worker.
        internal static Action ControlledRecoveryFailureInjection;
#endif
        static long selectionEpoch;
        static bool selectedCheckpointDirty;

        internal static long OwnerEpoch { get { CheckCommandOwnerThread(); return selectionEpoch; } }
        internal static string SelectedSlot { get { CheckCommandOwnerThread(); return slot; } }

        static void CheckCommandOwnerThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != commandOwnerThreadId)
                throw new InvalidOperationException("Selected save ownership is main-thread-only.");
        }

        static string CanonicalOwnerPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            return Path.GetFullPath(path);
        }

        static bool ContextMatches(string expectedSlot, string expectedPath, long expectedEpoch)
        {
            return expectedEpoch == selectionEpoch && string.Equals(expectedSlot, slot, StringComparison.Ordinal) &&
                string.Equals(CanonicalOwnerPath(expectedPath), CanonicalOwnerPath(FilePath),
                    Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        internal static void InvalidateOwnerProof()
        {
            CheckCommandOwnerThread();
            selectedOwnerProof = null;
        }

        internal static bool RegisterValidatedOwner(PlayerProfile profile, string ownerSlot, string ownerPath,
            long ownerEpoch, SqliteStateOwnerReceipt receipt)
            => RegisterValidatedOwner(profile, ownerSlot, ownerPath, ownerEpoch, receipt, null);

        static bool RegisterValidatedOwner(PlayerProfile profile, string ownerSlot, string ownerPath,
            long ownerEpoch, SqliteStateOwnerReceipt receipt, TypedOwnerLease recovery)
        {
            CheckCommandOwnerThread();
            if (profile == null || receipt == null || receipt.Generation < 0 || receipt.CommitId < 0 ||
                receipt.LedgerRevision < 0 || receipt.ContentRevision < 0 || string.IsNullOrEmpty(receipt.PhysicsIdentity) ||
                !ContextMatches(ownerSlot, ownerPath, ownerEpoch) || selectedCheckpointDirty || writeBlocked ||
                !ReferenceEquals(typedOwnerLease, recovery) ||
                (recovery != null && !ReferenceEquals(recovery, controlledRecoveryLease)) ||
                profile.revision != receipt.LedgerRevision || profile.storageCommit != receipt.CommitId)
            {
                selectedOwnerProof = null;
                return false;
            }
            selectedOwnerProof = new SelectedOwnerProof
            {
                Profile=profile, Slot=ownerSlot, Path=CanonicalOwnerPath(ownerPath), Epoch=ownerEpoch,
                ProfileRevision=profile.revision, StorageCommit=profile.storageCommit, Receipt=receipt
            };
            return true;
        }

        // Only this owner registry can create a production binding. It performs no storage I/O.
        internal static bool TryGetCommandOwner(PlayerProfile profile, out TypedSaveSlotBinding binding)
            => TryGetCommandOwner(profile,out binding,out _);

        internal static bool TryGetCommandOwner(PlayerProfile profile, out TypedSaveSlotBinding binding,
            out SqliteStateOwnerReceipt receipt)
            => TryGetCommandOwner(profile, null, out binding, out receipt);

        // Reuses the exact registered proof while the admitted callback prepares
        // its private candidate. Public owner lookups stay fenced during this window.
        internal static bool TryGetPreparingCommandOwner(PlayerProfile profile, TypedOwnerLease lease,
            out TypedSaveSlotBinding binding, out SqliteStateOwnerReceipt receipt)
        {
            CheckCommandOwnerThread();
            if (lease == null || !ReferenceEquals(lease, typedOwnerLease) || lease.BeginAttempted ||
                !ReferenceEquals(lease.Profile, profile) || !ReferenceEquals(lease.OwnerToken, selectedOwnerProof))
            {
                binding = null;
                receipt = null;
                return false;
            }
            return TryGetCommandOwner(profile, lease, out binding, out receipt);
        }

        internal static bool TryGetRetainedCommandOwner(TypedOwnerLease lease,
            out TypedSaveSlotBinding binding, out SqliteStateOwnerReceipt receipt)
        {
            CheckCommandOwnerThread();
            if (lease == null || !lease.BeginAttempted || !ReferenceEquals(lease, typedOwnerLease) ||
                !ReferenceEquals(lease.OwnerToken, selectedOwnerProof) || handlingOwnerResult || controlledRecoveryLease != null)
            {
                binding = null;
                receipt = null;
                return false;
            }
            return TryGetCommandOwner(lease.Profile, lease, out binding, out receipt);
        }

        static bool TryGetCommandOwner(PlayerProfile profile, TypedOwnerLease preparingLease,
            out TypedSaveSlotBinding binding, out SqliteStateOwnerReceipt receipt)
        {
            CheckCommandOwnerThread();
            binding = null;
            receipt = null;
            var proof = selectedOwnerProof;
            if (proof == null || profile == null || IsValidatedSavePending() || !ReferenceEquals(profile, proof.Profile) || writeBlocked ||
                selectedCheckpointDirty || !ContextMatches(proof.Slot, proof.Path, proof.Epoch) ||
                !string.Equals(CanonicalOwnerPath(FilePath), proof.Path,
                    Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                profile.revision != proof.ProfileRevision || profile.storageCommit != proof.StorageCommit ||
                proof.Receipt.Generation < 0 || proof.Receipt.CommitId != profile.storageCommit ||
                proof.Receipt.LedgerRevision != profile.revision || !ReferenceEquals(typedOwnerLease, preparingLease))
            {
                if (proof != null && (writeBlocked || selectedCheckpointDirty ||
                    !ContextMatches(proof.Slot, proof.Path, proof.Epoch) || profile == proof.Profile &&
                    (profile.revision != proof.ProfileRevision || profile.storageCommit != proof.StorageCommit)))
                    selectedOwnerProof = null;
                return false;
            }
            binding = new TypedSaveSlotBinding(proof.Path, proof.Slot, proof.Receipt.Generation);
            receipt = proof.Receipt;
            return true;
        }

        internal static bool ReleaseTypedLease(TypedOwnerLease lease)
            => ReleaseTypedLease(lease, false);

        internal static bool ReleaseUnchangedTypedLease(TypedOwnerLease lease)
            => ReleaseTypedLease(lease, TryGetRetainedCommandOwner(lease, out _, out _));

        static bool ReleaseTypedLease(TypedOwnerLease lease, bool preserveProof)
        {
            CheckCommandOwnerThread();
            if (handlingOwnerResult || lease == null || !ReferenceEquals(typedOwnerLease, lease) || !lease.BeginAttempted ||
                ReferenceEquals(controlledRecoveryLease, lease) || lease.Operation.HasPending) return false;
            typedOwnerLease = null;
            checkoutPublication = null;
            // Acknowledgement ends the operation; the profile must be rebound after its
            // affected-row patch is published with the new durable receipt.
            if (!preserveProof) selectedOwnerProof = null;
            return true;
        }

        // Publishes a prepared affected-row patch and transfers the proof to the new
        // in-memory owner as one main-thread owner operation. All allocation/validation
        // is done before the callback; after acknowledgement only field assignments occur.
        internal static bool TryPublishTypedRefill(TypedOwnerLease lease, SqliteStateOwnerReceipt receipt,
            long beforeRevision, long beforeCommit, Action applyPreparedPatch, out string error)
        {
            CheckCommandOwnerThread(); error=null;
            if (handlingOwnerResult || controlledRecoveryLease != null)
            { error = "Another owner publication or recovery is already active."; return false; }
            var profile=lease==null?null:lease.Profile;
            var coordinator=lease?.Operation as TypedFluidRefillCoordinator;
            var outcome=coordinator?.PendingOutcome;
            if(lease==null||!ReferenceEquals(typedOwnerLease,lease)||!lease.BeginAttempted||coordinator==null||
                coordinator.PendingState!=TypedFluidRefillCoordinatorState.CommittedAwaitingHandling||
                outcome==null||(outcome.Status!=TypedFluidRefillStatus.Committed&&outcome.Status!=TypedFluidRefillStatus.Replayed)||
                !outcome.ObservedStorageCommit.HasValue||outcome.Result==null||
                outcome.ObservedStorageCommit.Value!=outcome.Result.CommittedStorageCommit||
                receipt==null||receipt.Generation!=outcome.Result.ResetGeneration||
                receipt.CommitId!=outcome.Result.CommittedStorageCommit||receipt.LedgerRevision!=outcome.Result.CommittedLedgerRevision||
                profile==null||!ContextMatches(lease.Slot,lease.Path,lease.Epoch)||profile.revision!=beforeRevision||profile.storageCommit!=beforeCommit)
            { error="Typed owner or durable refill proof changed before publication."; return false; }
            if(applyPreparedPatch==null){error="A prepared affected-row publication is required.";return false;}
            SelectedOwnerProof nextProof;
            ReservedBuildOwnerBinding nextReservedOwner;
            try
            {
                nextProof=new SelectedOwnerProof { Profile=profile,Slot=lease.Slot,Path=CanonicalOwnerPath(lease.Path),Epoch=lease.Epoch,
                    ProfileRevision=receipt.LedgerRevision,StorageCommit=receipt.CommitId,Receipt=receipt };
                nextReservedOwner=PrepareTypedReservedBuildOwner(profile,receipt.CommitId);
            }
            catch(Exception ex){error="Owner proof could not be prepared: "+ex.Message;return false;}
            handlingOwnerResult = true;
            selectedOwnerProof = null;
            try
            {
                applyPreparedPatch();
                if (profile.revision != nextProof.ProfileRevision || profile.storageCommit != nextProof.StorageCommit)
                { error="The durable refill remains retained; published versions did not match its owner proof."; return false; }
                if (!coordinator.Acknowledge(true, out error)) return false;
                // Acknowledgement retired the result. Publish the exact proof prepared
                // above and clear the matching lease without a throwing callback.
                typedOwnerLease = null;
                selectedOwnerProof = nextProof;
                reservedBuildOwner = nextReservedOwner;
                lease.PendingReservedBuildOwner = null;
                return true;
            }
            catch (Exception ex) { error="The durable refill remains retained; prepared publication failed: "+ex.Message; return false; }
            finally { handlingOwnerResult = false; }
        }

        internal static void PrepareTypedCheckoutPublication(TypedOwnerLease lease, CheckoutDurableBaseline baseline,
            TypedCheckoutWriteCommand command)
        {
            if (!TryGetRetainedCommandOwner(lease, out var binding, out var current) ||
                !(lease.Operation is TypedCheckoutCoordinator coordinator) ||
                coordinator.PendingState != TypedCheckoutCoordinatorState.ReadyToApplyPatch ||
                !ReferenceEquals(coordinator.PendingBaseline, baseline) || !ReferenceEquals(coordinator.PendingCommand, command) ||
                !command.ExpectedBinding.Matches(binding) ||
                baseline.OwnerReceipt.CommitId != current.CommitId || baseline.OwnerReceipt.LedgerRevision != current.LedgerRevision)
                throw new InvalidOperationException("Checkout publication requires the exact retained owner and baseline.");
            var prepared = coordinator.PendingOwnerValues;
            if (prepared == null || !ReferenceEquals(prepared.Baseline, baseline) || !ReferenceEquals(prepared.Command, command))
                throw new InvalidOperationException("Checkout publication values do not match the retained command.");

            var result = command.Result;
            var next = new SqliteStateOwnerReceipt(result.CommitAfter, current.Generation, result.LedgerAfter,
                current.ContentRevision, current.PhysicsIdentity);
            checkoutPublication = new CheckoutPublication
            {
                Lease = lease,
                Patch = new TypedCheckoutOwnerPatch(lease.Profile, prepared),
                Proof = new SelectedOwnerProof
                {
                    Profile = lease.Profile, Slot = lease.Slot, Path = lease.Path, Epoch = lease.Epoch,
                    ProfileRevision = next.LedgerRevision, StorageCommit = next.CommitId, Receipt = next
                },
                Reservations = PrepareTypedReservedBuildOwner(lease.Profile, next.CommitId)
            };
        }

        internal static bool TryPublishTypedCheckout(TypedOwnerLease lease, out string error)
        {
            CheckCommandOwnerThread();
            error = null;
            var prepared = checkoutPublication;
            if (prepared == null || !ReferenceEquals(prepared.Lease, lease) ||
                !TryGetRetainedCommandOwner(lease, out _, out _) ||
                !(lease.Operation is TypedCheckoutCoordinator coordinator) ||
                coordinator.PendingState != TypedCheckoutCoordinatorState.CommittedAwaitingHandling ||
                !ReferenceEquals(coordinator.PendingCommand, prepared.Patch.Command) ||
                coordinator.PendingOutcome?.DurableCommit != prepared.Proof.StorageCommit)
            {
                error = "Checkout publication requires the exact committed owner. Recover the current save if it advanced.";
                return false;
            }

            try
            {
                if (!prepared.Patch.Matches())
                {
                    error = "The live owner changed during checkout. The durable purchase remains available for recovery.";
                    return false;
                }
                handlingOwnerResult = true;
                selectedOwnerProof = null;
                prepared.Patch.Apply();
                if (!coordinator.Acknowledge(true, out error)) return false;
                selectedOwnerProof = prepared.Proof;
                reservedBuildOwner = prepared.Reservations;
                typedOwnerLease = null;
                checkoutPublication = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "The committed checkout could not be published: " + ex.Message;
                return false;
            }
            finally { handlingOwnerResult = false; }
        }

        internal static bool TryPublishTypedCartHold(TypedOwnerLease lease, TypedCartHoldWriteOutcome outcome,
            Func<bool> matches, Action applyPreparedHold, out string error)
        {
            CheckCommandOwnerThread(); error = null;
            var profile = lease?.Profile;
            var coordinator = lease?.Operation as TypedCartHoldCoordinator;
            if (handlingOwnerResult || controlledRecoveryLease != null || lease == null ||
                !ReferenceEquals(typedOwnerLease, lease) || !lease.BeginAttempted || coordinator == null ||
                !ReferenceEquals(coordinator.Lease, lease) || coordinator.State != TypedCartHoldCoordinatorState.CommittedAwaitingHandling ||
                !ReferenceEquals(coordinator.Outcome, outcome) || outcome?.Status != TypedCartHoldWriteStatus.Committed ||
                outcome.ExpectedOwner == null || outcome.NextOwner == null ||
                !TryGetRetainedCommandOwner(lease, out _, out var current) ||
                !TypedCartHoldCoordinator.SameReceipt(outcome.ExpectedOwner, current) ||
                !ContextMatches(lease.Slot, lease.Path, lease.Epoch) || profile == null)
            { error = "Cart-hold publication requires the exact committed owner lease and receipt."; return false; }
            if (matches == null || applyPreparedHold == null)
            { error = "A live-state match and prepared cart-hold application are required."; return false; }

            var next = outcome.NextOwner;
            bool noOp = TypedCartHoldCoordinator.SameReceipt(current, next);
            if (!noOp && (current.CommitId == long.MaxValue || current.LedgerRevision == long.MaxValue ||
                next.Generation != current.Generation || next.CommitId != current.CommitId + 1 ||
                next.LedgerRevision != current.LedgerRevision + 1 || next.ContentRevision != current.ContentRevision ||
                !string.Equals(next.PhysicsIdentity, current.PhysicsIdentity, StringComparison.Ordinal)))
            { error = "Cart-hold committed owner receipt has an unexpected version step."; return false; }

            SelectedOwnerProof nextProof;
            ReservedBuildOwnerBinding nextReservedOwner;
            try
            {
                nextProof = new SelectedOwnerProof
                {
                    Profile = profile, Slot = lease.Slot, Path = CanonicalOwnerPath(lease.Path), Epoch = lease.Epoch,
                    ProfileRevision = next.LedgerRevision, StorageCommit = next.CommitId, Receipt = next
                };
                nextReservedOwner = PrepareTypedReservedBuildOwner(profile, next.CommitId);
            }
            catch (Exception ex) { error = "Cart-hold owner proof could not be prepared: " + ex.Message; return false; }

            try
            {
                handlingOwnerResult = true;
                if (!matches())
                { error = "The live cart or selected owner changed; the committed hold remains retained for recovery."; return false; }
                if (noOp)
                {
                    var unchangedProof = selectedOwnerProof;
                    selectedOwnerProof = null;
                    applyPreparedHold();
                    if (!lease.Operation.Acknowledge(true, out error)) return false;
                    typedOwnerLease = null;
                    selectedOwnerProof = unchangedProof;
                    return true;
                }
                selectedOwnerProof = null;
                applyPreparedHold();
                profile.storageCommit = next.CommitId;
                profile.revision = next.LedgerRevision;
                if (!lease.Operation.Acknowledge(true, out error)) return false;
                selectedOwnerProof = nextProof;
                reservedBuildOwner = nextReservedOwner;
                typedOwnerLease = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "The committed cart hold remains retained; prepared publication failed: " + ex.Message;
                return false;
            }
            finally { handlingOwnerResult = false; }
        }

        internal static bool TryPublishInventoryMove(TypedInventoryMoveOperation operation, Func<bool> matches,
            Action apply, out string error)
        {
            CheckCommandOwnerThread();
            var lease = operation.Lease;
            var outcome = operation.Outcome;
            var next = outcome?.NextOwner;
            if (!ReferenceEquals(lease?.Operation, operation) || !operation.HasCommittedOutcome || outcome.RequiresRecovery ||
                !TryGetRetainedCommandOwner(lease, out _, out var current) ||
                !TypedCartHoldCoordinator.SameReceipt(outcome?.ExpectedOwner, current) || next == null ||
                next.Generation != current.Generation || next.ContentRevision != current.ContentRevision ||
                next.PhysicsIdentity != current.PhysicsIdentity || current.CommitId == long.MaxValue ||
                current.LedgerRevision == long.MaxValue || next.CommitId != current.CommitId + 1 ||
                next.LedgerRevision != current.LedgerRevision + 1)
            {
                error = "The confirmed move requires the original save owner.";
                return false;
            }
            try
            {
                handlingOwnerResult = true;
                if (!matches())
                {
                    error = "The live engine or parts changed. Recover the saved move.";
                    return false;
                }
                var profile = lease.Profile;
                var nextProof = new SelectedOwnerProof
                {
                    Profile = profile, Slot = lease.Slot, Path = lease.Path, Epoch = lease.Epoch,
                    ProfileRevision = next.LedgerRevision, StorageCommit = next.CommitId, Receipt = next
                };
                var nextReservations = PrepareTypedReservedBuildOwner(profile, next.CommitId);
                selectedOwnerProof = null;
                apply();
                profile.storageCommit = next.CommitId;
                profile.revision = next.LedgerRevision;
                if (!operation.Acknowledge(true, out error)) return false;
                selectedOwnerProof = nextProof;
                reservedBuildOwner = nextReservations;
                typedOwnerLease = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "The saved move requires recovery: " + ex.Message;
                return false;
            }
            finally { handlingOwnerResult = false; }
        }

        // Completes a controlled validated load while preserving its proof. The caller
        // verifies command-specific receipt facts before calling this acknowledgement gate.
        internal static bool TryCompleteControlledRecovery(TypedOwnerLease lease, PlayerProfile profile,
            SqliteStateOwnerReceipt receipt, long originalGeneration, long minimumCommit, long minimumRevision,
            out string error)
        {
            CheckCommandOwnerThread(); error=null;
            if (handlingOwnerResult) { error = "Another owner result is already being handled."; return false; }
            var proof=selectedOwnerProof;
            var pendingReservations=lease?.PendingReservedBuildOwner;
            if(lease==null||!ReferenceEquals(typedOwnerLease,lease)||!lease.BeginAttempted||!lease.Operation.HasCommittedOutcome||
                !ReferenceEquals(controlledRecoveryLease,lease)||profile==null||proof==null||!ReferenceEquals(proof.Profile,profile)||
                !ContextMatches(lease.Slot,lease.Path,lease.Epoch)||proof.Receipt!=receipt||receipt==null||
                receipt.Generation!=originalGeneration||receipt.CommitId<minimumCommit||receipt.LedgerRevision<minimumRevision||
                profile.storageCommit!=receipt.CommitId||profile.revision!=receipt.LedgerRevision||
                pendingReservations==null||!ReferenceEquals(pendingReservations.Profile,profile)||pendingReservations.Commit!=receipt.CommitId)
            { if(lease!=null&&ReferenceEquals(controlledRecoveryLease,lease))AbandonControlledRecoveryLoad(lease);
              error="Controlled recovery did not return the validated current owner for this lease."; return false; }
            bool handled = false;
            handlingOwnerResult = true;
            try { handled = lease.Operation.Acknowledge(true, out error); }
            catch (Exception ex) { error = ex.Message; }
            finally { handlingOwnerResult = false; }
            if (!handled)
            {
                AbandonControlledRecoveryLoad(lease);
                error ??= "The committed operation remains retained after recovery acknowledgement failed.";
                return false;
            }
            controlledRecoveryLease=null;
            typedOwnerLease=null;
            checkoutPublication=null;
            reservedBuildOwner=pendingReservations;
            lease.PendingReservedBuildOwner=null;
            // The validated primary snapshot registered selectedOwnerProof above.
            return true;
        }

        internal static void AbandonControlledRecoveryLoad(TypedOwnerLease lease)
        {
            CheckCommandOwnerThread();
            if(!handlingOwnerResult&&lease!=null&&ReferenceEquals(typedOwnerLease,lease)&&ReferenceEquals(controlledRecoveryLease,lease))
            { controlledRecoveryLease=null; selectedOwnerProof=null;lease.PendingReservedBuildOwner=null; }
        }

        internal static bool TryBeginTypedOperation(PlayerProfile profile, TypedFluidRefillCoordinator coordinator,
            Func<long,TypedFluidRefillCommand> factory, long executionNowTicks, out TypedOwnerLease lease, out string error)
        {
            CheckCommandOwnerThread();
            if (factory == null)
            {
                lease = null;
                error = "A fluid command factory is required.";
                return false;
            }
            return TryBeginTypedOperation(profile, coordinator,
                (TypedOwnerLease _, TypedSaveSlotBinding binding, out string reason) =>
                    coordinator.TryBegin(binding, factory, executionNowTicks, out reason), out lease, out error);
        }

        // Install the single owner fence before capture or worker dispatch. A thrown
        // callback or failed scheduler may still have left an operation in flight.
        internal static bool TryBeginTypedOperation(PlayerProfile profile, ITypedOwnerOperation operation,
            BeginTypedOwnerOperation begin, out TypedOwnerLease lease, out string error)
        {
            CheckCommandOwnerThread();
            lease = null;
            error = null;
            if (operation == null || begin == null) { error = "A typed save operation and begin callback are required."; return false; }
            if (operation.HasPending) { error = "The typed operation already retains a result or request."; return false; }
            if (!TryGetCommandOwner(profile, out var binding, out _))
            { error = "The selected profile has no current typed owner proof."; return false; }

            var proof = selectedOwnerProof;
            var acquired = new TypedOwnerLease(proof, profile, operation, proof.Slot, proof.Path, proof.Epoch);
            typedOwnerLease = acquired;
            bool began = false;
            string beginError = null;
            try { began = begin(acquired, binding, out beginError); }
            catch (Exception ex) { beginError = ex.Message; }
            finally { acquired.BeginAttempted = true; }

            if (!operation.HasPending)
            {
                ReleaseUnchangedTypedLease(acquired);
                lease = null;
                error = beginError ?? "The typed operation did not retain a request.";
                return false;
            }
            lease = acquired;
            error = beginError;
            if (!began) error ??= "The typed operation remains retained after an incomplete start.";
            return began;
        }

        internal static bool CanBeginLegacyWrite() => typedOwnerLease == null && !IsValidatedSavePending();
        internal static bool CanChangeSelection() => typedOwnerLease == null && !IsValidatedSavePending();
        internal static bool CanLoadSelectedOwner() => typedOwnerLease == null && !IsValidatedSavePending();

        internal static bool TryControlledRecoveryLoad(TypedOwnerLease lease, out PlayerProfile profile,
            out SqliteStateOwnerReceipt receipt, out string error)
        {
            CheckCommandOwnerThread(); profile=null; receipt=null; error=null;
            if (PreferenceWriteLease.IsHeld)
            { error=PreferenceWriteLease.BusyMessage; return false; }
            if (handlingOwnerResult || lease==null || !ReferenceEquals(typedOwnerLease,lease) || !lease.BeginAttempted ||
                !lease.Operation.HasCommittedOutcome ||
                controlledRecoveryLease!=null || !ContextMatches(lease.Slot,lease.Path,lease.Epoch))
            { error="Only the exact retained completed operation can enter controlled recovery."; return false; }
            controlledRecoveryLease=lease;
            lease.PendingReservedBuildOwner=null;
            try
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                ControlledRecoveryFailureInjection?.Invoke();
#endif
                var before = ((SelectedOwnerProof)lease.OwnerToken).Receipt;
                var checkout = (lease.Operation as TypedCheckoutCoordinator)?.PendingCommand;
                var state = SqliteStateStore.ReadPrimaryForControlledRecovery(lease.Path, MechanicsTransactions.Catalog(), checkout);
                var loaded = state.LoadedProfile;
                var observed = state.OwnerReceipt;
                if (loaded == null || observed == null || observed.Generation != before.Generation ||
                    observed.ContentRevision != before.ContentRevision || observed.PhysicsIdentity != before.PhysicsIdentity ||
                    observed.CommitId <= before.CommitId || observed.LedgerRevision <= before.LedgerRevision)
                    throw new InvalidDataException("The selected primary does not contain a newer validated commit for this owner.");
                DrivingPreferences.ApplyLoadedValues(loaded);
                var reservations = LegacyReservedBuildImport.FromLegacyOwner(loaded);
                if (!RegisterValidatedOwner(loaded, lease.Slot, lease.Path, lease.Epoch, observed, lease))
                    throw new InvalidDataException("Validated recovery did not return a current clean selected owner.");
                BindReservedBuildOwner(loaded, lease.Slot, lease.Path, lease.Epoch, observed.CommitId, reservations);
                profile = loaded;
                receipt = observed;
                return true;
            }
            catch(Exception ex) { AbandonControlledRecoveryLoad(lease);profile=null;error="Validated recovery failed: "+ex.Message;return false; }
        }
        internal static bool CanUseCheckpoint() => typedOwnerLease == null && !IsValidatedSavePending();
        internal static void MarkSelectedCheckpointDirty() { CheckCommandOwnerThread(); selectedCheckpointDirty=true; selectedOwnerProof=null; }
        internal static void MarkSelectedCheckpointVerifiedClean() { CheckCommandOwnerThread(); selectedCheckpointDirty=false; }

        internal static void CaptureSelectedContext(out string capturedSlot, out string capturedPath, out long capturedEpoch)
        {
            CheckCommandOwnerThread(); capturedSlot=slot; capturedPath=CanonicalOwnerPath(FilePath); capturedEpoch=selectionEpoch;
        }

        internal static void InvalidateForFailedLoad()
        {
            CheckCommandOwnerThread(); selectedOwnerProof=null; selectedCheckpointDirty=false;
        }
    }
}
