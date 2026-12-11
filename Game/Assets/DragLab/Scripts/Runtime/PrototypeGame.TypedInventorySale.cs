using System;
using System.Collections.Generic;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        InventorySaleQuote reviewedInventorySale;
        PlayerProfile inventorySaleQuoteOwner;
        long inventorySaleQuoteEpoch;
        string inventorySaleQuoteRoute;

        internal InventorySaleQuote CaptureNativeInventorySaleQuote(ValuationKind kind, string assetId, string buyerId,
            IEnumerable<string> retain = null)
        {
            if (!ProfileStore.TryGetReservedBuildContext(profile, out var reservations))
                throw new InvalidOperationException("The selected garage reservations could not be verified. Reload the garage and review the sale.");

            var quote = InventorySaleQuote.Capture(profile, profile.catalog, PricingPolicy, kind, assetId, buyerId,
                RuntimeEntropy.UtcNow.Ticks, retain, reservations);
            ProfileStore.CaptureSelectedContext(out _, out _, out inventorySaleQuoteEpoch);
            inventorySaleQuoteOwner = profile;
            inventorySaleQuoteRoute = screen;
            reviewedInventorySale = quote;
            return quote;
        }

        internal void EndNativeInventorySaleReview(InventorySaleQuote quote)
        {
            if (!ReferenceEquals(quote, reviewedInventorySale)) return;
            reviewedInventorySale = null;
            inventorySaleQuoteOwner = null;
            inventorySaleQuoteRoute = null;
        }

        internal bool BeginNativeInventorySale(InventorySaleQuote quote)
        {
            if (BlockForPendingSave()) return false;
            ProfileStore.CaptureSelectedContext(out _, out _, out var epoch);
            if (quote == null || !ReferenceEquals(quote, reviewedInventorySale) ||
                !ReferenceEquals(profile, inventorySaleQuoteOwner) || epoch != inventorySaleQuoteEpoch ||
                screen != inventorySaleQuoteRoute || (screen != "Parts" && screen != "Valuation"))
            {
                notice = "The selected garage changed. Refresh the sale quote.";
                return false;
            }
            if (!CanBeginInventoryMove(inventorySaleQuoteOwner, quote.Revision, requireEmptyCart: false, route: screen))
                return false;

            InventorySaleTransition transition;
            SalePublication publication;
            try
            {
                transition = InventorySaleTransition.Prepare(profile, profile.catalog, PricingPolicy, quote, RuntimeEntropy.UtcNow.Ticks);
                if (transition.ConflictsWithCart(cartOwner, cart, InventorySaleAssetDefinition) ||
                    CartReservations.Active(profile) && transition.ConflictsWithCart(profile.inventory.cart.carId,
                        profile.inventory.cart.lines, InventorySaleAssetDefinition))
                    throw new InvalidOperationException("The cart already uses an item in this sale. Remove its cart row first.");
                publication = new SalePublication(profile, transition, Build?.instanceId, screen);
            }
            catch (Exception error)
            {
                notice = error.Message;
                return false;
            }

            inventoryMoveOperation ??= new TypedInventoryMoveOperation();
            inventoryMovePublication = publication;
            bool began = inventoryMoveOperation.TryBeginInventorySale(profile, transition, out var reason);
            return FinishInventoryMoveSubmission(began, reason, "Saving inventory sale…");
        }

        string InventorySaleAssetDefinition(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            string owned = profile.parts.Find(part => part.instanceId == id)?.definitionId ??
                profile.looseEngineElements.Find(unit => unit.element.id == id)?.definitionId;
            if (owned != null) return owned;
            var stock = profile.inventory.dealer.Find(row => row.Id == id);
            return stock?.part?.definitionId ?? stock?.unit?.definitionId;
        }

        sealed class SalePublication : InventoryPublication
        {
            readonly InventorySaleOwnerPublication publication;
            readonly string route;
            internal override string Route => route;
            internal override string OperationLabel => "sale";

            internal SalePublication(PlayerProfile profile, InventorySaleTransition sale, string selectedCarId, string route)
                : base(selectedCarId)
            {
                this.route = route;
                publication = new InventorySaleOwnerPublication(profile, sale);
            }

            internal override bool MatchesLive(PlayerProfile owner) => publication.MatchesLive(owner);
            internal override bool MatchesRecovered(PlayerProfile owner, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt) => operation.VerifyRecoveredInventorySale(receipt);
            internal override void Apply() => publication.Apply();
            internal override string SuccessMessage(bool recovered) => recovered ? "Inventory sale recovered." : "Inventory sale saved.";
        }
    }
}
