using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    internal readonly struct CartPayableSupplyEffect
    {
        internal readonly int RowIndex, QuantityOrdinal, StockSourceOrdinal;
        internal readonly int LocalUnits, HeldUnits, CurrentGenerationHeldUnits, ExpressUnits, Fee;

        internal CartPayableSupplyEffect(CartApplyRowEffect effect, int stockSourceOrdinal, int held, int currentHeld)
        {
            RowIndex = effect.RowIndex;
            QuantityOrdinal = effect.QuantityOrdinal;
            StockSourceOrdinal = stockSourceOrdinal;
            LocalUnits = checked(effect.Quote.LocalUnits - held);
            HeldUnits = held;
            CurrentGenerationHeldUnits = currentHeld;
            ExpressUnits = effect.Quote.ExpressUnits;
            Fee = effect.Quote.Fee;
        }
    }

    /// <summary>Owned result of applying an accepted total on the profile owner thread.</summary>
    internal sealed class ScopedCartPayment
    {
        readonly string[] finalIds;
        internal readonly OrderedCartApplyResult Changes;
        internal readonly IReadOnlyList<CartPayableSaleEffect> Sales;
        internal readonly IReadOnlyList<CartPayableSupplyEffect> Supply;
        internal readonly bool ReleasesHold;

        ScopedCartPayment(OrderedCartApplyResult changes, CartPayableSaleEffect[] sales, bool releasesHold,
            string[] finalIds, CartPayableSupplyEffect[] supply)
        {
            Changes = changes;
            Sales = Array.AsReadOnly(sales);
            Supply = Array.AsReadOnly(supply);
            ReleasesHold = releasesHold;
            this.finalIds = finalIds;
        }

        internal string ResolveIdentity(CartApplyIdentityRef identity)
            => identity.IsVirtual ? finalIds[identity.TokenOrdinal] : identity.ExistingId;

        // The caller owns the cart quote and must provide the settled Total for these exact rows.
        // Payable sale expiry, reservations and included assets are validated separately from that Total.
        // This function never publishes or writes to the borrowed owner.
        internal static ScopedCartPayment Apply(PlayerProfile owner, string carId, CartQueryInput input,
            CartQueryTotalResult validatedTotal, ValuationPolicy policy, long issuedTicks, long acceptedTicks)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (input == null || input.SourceWasNull || input.HasCaptureError || input.Count < 1 || input.Count > 100)
                throw new ArgumentException("Checkout requires 1–100 accepted cart lines.", nameof(input));
            if (validatedTotal == null || !validatedTotal.Success || !validatedTotal.HasTotal)
                throw new ArgumentException("Checkout requires a validated payable total.", nameof(validatedTotal));
            policy = policy ?? ValuationPolicy.Defaults();
            using var state = CartApplyWorkingSet.OpenPayment(owner);
            int cashBefore = state.Cash;
            if (cashBefore < validatedTotal.Total)
                throw new InvalidOperationException("Insufficient cash or changed prices; nothing purchased.");

            var rows = input.ToOwnedLines();
            var saleRows = validatedTotal.SaleRows ?? Array.Empty<CartQuerySaleRow>();
            int nextSale = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                bool isUnit = row?.action == CartAction.SellUnit;
                if (!isUnit && row?.action != CartAction.SellPart) continue;
                if (nextSale >= saleRows.Length || saleRows[nextSale].RowIndex != i || saleRows[nextSale].IsUnit != isUnit ||
                    saleRows[nextSale].RawAssetId != row.assetId || saleRows[nextSale].Action != row.action)
                    throw new InvalidOperationException("Accepted sale rows do not match the cart.");
                nextSale++;
            }
            if (nextSale != saleRows.Length) throw new InvalidOperationException("Accepted sale rows do not match the cart.");

            bool releasesHold = CartReservations.SameCart(owner, carId, input);
            var saleEffects = CartPayableSales.Apply(owner, state, saleRows, policy, issuedTicks, acceptedTicks);
            state.SetUsingCartReservation(releasesHold && CartReservations.Active(owner));
            OrderedCartApplyTransition.ApplyRows(state, carId, rows, false, policy);
            state.SetUsingCartReservation(false);
            if (releasesHold) state.ClearCartReservationForBrowser();
            if (state.Cash != checked(cashBefore - validatedTotal.Total))
                throw new InvalidOperationException("Cart price and actual operations differ.");

            InitializeNewPartHardware(state);
            var changes = state.CaptureChanges();
            return new ScopedCartPayment(changes, saleEffects, releasesHold, state.CapturePayableIds(),
                CaptureSupply(owner, changes.Effects));
        }

        static void InitializeNewPartHardware(CartApplyWorkingSet state)
        {
            foreach (var effect in state.Effects)
            {
                if (effect.Branch != CartApplyBranch.NewSet) continue;
                var hardware = state.FindPart(effect.Identity.Value);
                var definition = state.Catalog.FindDefinition(effect.DefinitionId);
                ClutchHardware.Ensure(definition, hardware.condition);
                if (definition.category == PartCategory.Tires)
                {
                    TireDynamics.Ensure(hardware.condition);
                    var tires = hardware.condition.tires;
                    for (int i = 0; i < tires.Length; i++)
                        if (string.IsNullOrWhiteSpace(tires[i].id))
                            tires[i].id = state.Identities.Allocate("tire", effect.RowIndex,
                                effect.QuantityOrdinal, "part/elements/" + i).DomainFieldValue;
                }
                if (definition.category == PartCategory.Wheels)
                {
                    bool hasMembers = hardware.condition.elements?.Length > 0;
                    WheelFitments.Ensure(hardware);
                    if (!hasMembers)
                        for (int i = 0; i < hardware.condition.elements.Length; i++)
                            state.RecordPayableDerivedIdentity(hardware.condition.elements[i].id, "element",
                                effect.RowIndex, effect.QuantityOrdinal, "part/elements/" + i);
                }
            }
        }

        static CartPayableSupplyEffect[] CaptureSupply(PlayerProfile owner, CartApplyRowEffect[] effects)
        {
            var result = new List<CartPayableSupplyEffect>();
            foreach (var effect in effects)
            {
                if (effect.Quote == null) continue;
                int stockOrdinal = -1, held = 0, currentHeld = 0, stockDebit = 0;
                foreach (var change in effect.SupplyDeltas)
                {
                    int ordinal = change.Positions.Single();
                    int units = checked(change.Before - change.After);
                    if (change.IsHold)
                    {
                        held = checked(held + units);
                        if (owner.inventory.cart.supply[ordinal].generation == owner.inventory.market.generation)
                            currentHeld = checked(currentHeld + units);
                    }
                    else
                    {
                        if (stockOrdinal >= 0)
                            throw new InvalidOperationException("A new purchase must debit one current stock product.");
                        stockDebit = units;
                        stockOrdinal = ordinal;
                    }
                }
                // A supported sparse shelf can consume a hold without a resolved
                // current stock row. Only report held units that debited that row.
                if (stockOrdinal < 0) currentHeld = 0;
                var line = new CartPayableSupplyEffect(effect, stockOrdinal, held, currentHeld);
                if (line.LocalUnits < 0 || stockDebit != checked(line.LocalUnits + currentHeld))
                    throw new InvalidOperationException("Recorded stock and reservation consumption disagree with the payable line.");
                result.Add(line);
            }
            return result.ToArray();
        }
    }
}
