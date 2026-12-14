using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        bool setupLoadStatusVisible;
        internal bool NativeSetupLoadStatusVisible => setupLoadStatusVisible;

        internal bool BeginNativeSetupLoad(NativeSetupLoadQuote quote)
        {
            if (BlockForPendingSave()) return false;
            if (DraftDirty)
            {
                notice = "Apply or revert tuning changes before loading a setup.";
                return false;
            }
            if (CartCount > 0)
            {
                notice = "Check out or clear the cart before loading a setup.";
                return false;
            }

            ProfileStore.CaptureSelectedContext(out _, out _, out var epoch);
            if (quote == null || quote.SelectionEpoch != epoch || !ReferenceEquals(quote.ReviewedOwner, profile) ||
                Build?.instanceId != quote.CarId)
            {
                notice = "The selected save or car changed. Review the setup again.";
                return false;
            }
            if (!CanBeginInventoryMove(quote.ReviewedOwner, quote.Revision, requireEmptyCart: true, route: "Tuning"))
                return false;

            inventoryMoveOperation ??= new TypedInventoryMoveOperation();
            var publication = new SetupLoadPublication(this, inventoryMoveOperation, quote.Acceptance);
            bool began = inventoryMoveOperation.TryBeginSetupLoad(profile, quote.Acceptance, out var reason);
            inventoryMovePublication = publication;
            return FinishInventoryMoveSubmission(began, reason, "Saving setup…");
        }

        internal void DismissNativeSetupLoadStatus()
        {
            if (!NativeInventoryMoveBlocksMutation) setupLoadStatusVisible = false;
        }

        sealed class SetupLoadPublication : InventoryPublication
        {
            readonly PrototypeGame game;
            readonly TypedInventoryMoveOperation operation;
            readonly PlayerProfile acceptedOwner;
            readonly TuneDraft acceptedDraft;
            readonly MechanicalCatalog catalog;
            readonly int catalogRevision;
            readonly SetupLoadAcceptance acceptance;

            internal SetupLoadPublication(PrototypeGame game, TypedInventoryMoveOperation operation,
                SetupLoadAcceptance acceptance) : base(acceptance.CarId)
            {
                this.game = game;
                this.operation = operation;
                this.acceptance = acceptance;
                acceptedOwner = game.profile;
                acceptedDraft = game.draft;
                catalog = acceptedOwner.catalog;
                catalogRevision = catalog.AuthoringRevision;
            }

            internal override string Route => "Tuning";
            internal override string OperationLabel => "setup load";

            internal override bool MatchesLive(PlayerProfile owner)
            {
                if (!ReferenceEquals(acceptedOwner, owner) || !ReferenceEquals(acceptedDraft, game.draft) ||
                    game.DraftDirty || !ReferenceEquals(catalog, owner.catalog) || catalogRevision != catalog.AuthoringRevision)
                    return false;
                try
                {
                    acceptance.ValidateBeforePublication(owner);
                }
                catch (System.InvalidOperationException) { return false; }
                return operation.SetupLoadMatchesLive(owner);
            }

            internal override void Apply() => operation.ApplySetupLoad(acceptedOwner);

            internal override bool MatchesRecovered(PlayerProfile owner, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt) => operation.VerifyRecoveredSetupLoad(receipt);

            internal override string SuccessMessage(bool recovered) => recovered ? "Saved setup recovered." : "Setup loaded.";
        }
    }
}
