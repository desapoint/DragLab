using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    // Immutable record of one accepted payable sale transferred into the candidate dealer.
    internal sealed class CartPayableSaleEffect
    {
        readonly ReadOnlyCollection<string> includedIds;

        internal readonly int RowIndex;
        internal readonly int Value;
        internal readonly string AssetId;
        internal IReadOnlyList<string> IncludedIds => includedIds;

        internal CartPayableSaleEffect(int rowIndex, int value, string assetId, IEnumerable<string> ids)
        {
            RowIndex = rowIndex;
            Value = value;
            AssetId = assetId;
            includedIds = Array.AsReadOnly(ids.ToArray());
        }
    }

    // Enforces sale-specific authorization in addition to the confirmed cart quote.
    // The typed Total supplies displayed prices. Reservations, sale expiry and exact
    // physical identities are checked here before applying proceeds to the candidate.
    internal static class CartPayableSales
    {
        internal static CartPayableSaleEffect[] Apply(PlayerProfile owner, CartApplyWorkingSet state,
            IReadOnlyList<CartQuerySaleRow> validatedSales, ValuationPolicy policy, long issuedTicks, long acceptedTicks)
        {
            if (validatedSales.Count == 0) return Array.Empty<CartPayableSaleEffect>();
            long expires = checked(issuedTicks + TimeSpan.FromSeconds(policy.quoteSeconds).Ticks);
            if (issuedTicks <= 0 || acceptedTicks < issuedTicks || acceptedTicks >= expires)
                throw new InvalidOperationException("Quote expired or clock moved backwards. Refresh.");

            var prepared = new PreparedSale[validatedSales.Count];
            var usedAssets = new HashSet<string>(StringComparer.Ordinal);
            var allIncludedIds = new HashSet<string>(StringComparer.Ordinal);
            // Validate every sale before checking the amount to transfer. This
            // preserves the original precedence of a later authorization error.
            for (int i = 0; i < validatedSales.Count; i++)
            {
                var row = validatedSales[i];
                if (row == null || row.RowIndex < 0 || string.IsNullOrWhiteSpace(row.RawAssetId) || row.RoundedPrice < 0)
                    throw new InvalidOperationException("Invalid accepted cart sale row.");
                bool unit = row.Action == CartAction.SellUnit;
                if (!unit && row.Action != CartAction.SellPart)
                    throw new InvalidOperationException("Accepted cart sale has an incompatible action.");
                if (row.IsUnit != unit || !usedAssets.Add(row.RawAssetId))
                    throw new InvalidOperationException("Accepted cart sale identity or kind changed.");
                if (GarageBusiness.Reserved(owner, row.RawAssetId) || ((ICartApplyState)state).HasUnsettledRun)
                    throw new InvalidOperationException("Asset reserved by a rebuild or unsettled run. Inspection only.");

                PartInstance part = null;
                LooseEngineElement looseUnit = null;
                string definitionId;
                string[] includedIds;
                if (unit)
                {
                    looseUnit = state.FindUnitReadOnly(row.RawAssetId);
                    if (looseUnit?.element == null || string.IsNullOrWhiteSpace(looseUnit.definitionId))
                        throw new InvalidOperationException("Accepted cart sale unit is no longer one exact loose root.");
                    definitionId = looseUnit.definitionId;
                    includedIds = new[] { row.RawAssetId };
                }
                else
                {
                    part = state.FindPartReadOnly(row.RawAssetId);
                    if (part == null || part.location != PartLocation.Inventory || part.condition == null)
                        throw new InvalidOperationException("Accepted cart sale part is no longer one exact loose root.");
                    definitionId = part.definitionId;
                    includedIds = part.ItemIds.ToArray();
                    if (includedIds.Length == 0 || includedIds[0] != row.RawAssetId)
                        throw new InvalidOperationException("Accepted cart sale part has invalid ordered member identities.");
                }

                var definition = state.Catalog.FindDefinition(definitionId);
                if (definition == null || definition.id != definitionId)
                    throw new InvalidOperationException("Accepted cart sale definition is unavailable.");
                foreach (string id in includedIds)
                    if (string.IsNullOrWhiteSpace(id) || !allIncludedIds.Add(id))
                        throw new InvalidOperationException("Accepted cart sales contain a missing or repeated physical identity.");

                prepared[i] = new PreparedSale(row, part, looseUnit, includedIds);
            }

            var effects = new CartPayableSaleEffect[prepared.Length];
            int balance = state.Cash;
            foreach (var sale in prepared) balance = checked(balance + sale.Row.RoundedPrice);
            for (int i = 0; i < prepared.Length; i++)
            {
                var sale = prepared[i];
                var row = sale.Row;
                state.BeginRow(row.RowIndex);
                if (sale.Part != null)
                {
                    state.RemovePart(sale.Part);
                    state.AppendDealerStock(new DealerStock { part = sale.Part, paidPrice = row.RoundedPrice });
                }
                else
                {
                    state.RemoveUnit(sale.Unit);
                    state.AppendDealerStock(new DealerStock { isUnit = true, unit = sale.Unit, paidPrice = row.RoundedPrice });
                }
                state.Cash = checked(state.Cash + row.RoundedPrice);
                effects[i] = new CartPayableSaleEffect(row.RowIndex, row.RoundedPrice, row.RawAssetId, sale.IncludedIds);
                state.CompleteRow(row.RowIndex + 1);
            }
            if (state.Cash != balance)
                throw new InvalidOperationException("Cart sale proceeds differ from the accepted payable rows.");
            return effects;
        }

        sealed class PreparedSale
        {
            internal readonly CartQuerySaleRow Row;
            internal readonly PartInstance Part;
            internal readonly LooseEngineElement Unit;
            internal readonly string[] IncludedIds;

            internal PreparedSale(CartQuerySaleRow row, PartInstance part, LooseEngineElement unit, string[] includedIds)
            { Row = row; Part = part; Unit = unit; IncludedIds = includedIds; }
        }
    }
}
