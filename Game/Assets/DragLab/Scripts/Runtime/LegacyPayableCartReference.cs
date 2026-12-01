#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>
    /// Frozen editor-only payable cart path. Keep the quote and checkout ordering independent
    /// from PartCart so candidate routes can be compared against the legacy authority.
    /// </summary>
    internal static class LegacyPayableCartReference
    {
        [Serializable]
        sealed class Lines { public List<PartCartLine> entries = new List<PartCartLine>(); }

        internal sealed class QuoteData
        {
            internal readonly string Id, CarId;
            internal readonly long Revision, Issued, Expires;
            internal readonly int Total;
            internal readonly string ProfileJson, CatalogJson, LinesJson, PolicyJson;
            internal readonly ValuationQuote[] Sales;

            internal QuoteData(PlayerProfile profile, string carId, PartCartLine[] rows, int total,
                long now, int quoteSeconds, ValuationPolicy policy, ValuationQuote[] sales)
            {
                Id = MechanicsOwnership.NewId("cart");
                CarId = carId;
                Revision = profile.revision;
                Issued = now;
                Expires = checked(now + TimeSpan.FromSeconds(quoteSeconds).Ticks);
                Total = total;
                PartCart.RecordRuntimeJsonCall();
                ProfileJson = JsonUtility.ToJson(profile);
                CatalogJson = LegacyCatalogSnapshot(profile.catalog, carId, profile);
                var captured = rows.Select(row => row.Copy()).ToList();
                PartCart.RecordRuntimeJsonCall();
                LinesJson = JsonUtility.ToJson(new Lines { entries = captured });
                PartCart.RecordRuntimeJsonCall();
                PolicyJson = JsonUtility.ToJson(policy);
                Sales = sales;
            }
        }

        // Literal frozen PartCart.CatalogSnapshot body; retain raw authored-order equality.
        static string LegacyCatalogSnapshot(MechanicalCatalog catalog, string id, PlayerProfile profile)
        {
            PartCart.RecordRuntimeJsonCall();
            return JsonUtility.ToJson(catalog.Spec(profile.cars.Find(car => car.instanceId == id).vehicleId)) +
                string.Join("/", catalog.parts.Select(MarketCatalogLayout.Json));
        }

        internal static QuoteData Issue(PlayerProfile profile, string carId,
            IEnumerable<PartCartLine> lines, long now, int quoteSeconds, ValuationPolicy policy = null)
        {
            if (now < profile.lastEconomyUtcTicks || profile.runCheckpoints.Any(run => !run.settled) || quoteSeconds < 1)
                throw new InvalidOperationException("Close the run and use a valid saved clock before checkout.");

            policy = policy ?? ValuationPolicy.Defaults();
            var captured = lines.Select(row => row.Copy()).ToArray();
            int total = LegacyCartQueryReference.Total(profile, carId, captured, policy, now);
            var sales = captured
                .Where(row => row.action == CartAction.SellPart || row.action == CartAction.SellUnit)
                .Select(row => InventoryPricing.Sell(profile, row.assetId,
                    row.action == CartAction.SellUnit, policy, "wholesale", now))
                .ToArray();
            return new QuoteData(profile, carId, captured, total, now, quoteSeconds, policy, sales);
        }

        internal static void ApplyPayment(PlayerProfile profile, QuoteData quote, long now, ValuationPolicy policy = null)
        {
            if (quote == null || now < quote.Issued || now >= quote.Expires || now < profile.lastEconomyUtcTicks ||
                profile.revision != quote.Revision || profile.runCheckpoints.Any(run => !run.settled) ||
                profile.economyReceipts.Any(receipt => receipt.id == quote.Id))
                throw new InvalidOperationException("Cart quote stale, expired or already purchased.");

            if (!SnapshotEquality.Profile(quote.ProfileJson, profile, profile.catalog) ||
                quote.CatalogJson != LegacyCatalogSnapshot(profile.catalog, quote.CarId, profile))
                throw new InvalidOperationException("Assets or offers changed; review the cart again.");

            PartCart.RecordRuntimeJsonCall();
            var rows = JsonUtility.FromJson<Lines>(quote.LinesJson).entries;
            policy = policy ?? ValuationPolicy.Defaults();
            PartCart.RecordRuntimeJsonCall();
            if (quote.PolicyJson != JsonUtility.ToJson(policy))
                throw new InvalidOperationException("Pricing policy changed; review the cart again.");

            int total = LegacyCartQueryReference.Total(profile, quote.CarId, rows, policy, now);
            if (total != quote.Total || profile.cash < total)
                throw new InvalidOperationException("Insufficient cash or changed prices; nothing purchased.");
            foreach (var sale in quote.Sales)
            {
                string error = Valuations.Validate(sale, profile, profile.catalog, policy, now);
                if (error != null) throw new InvalidOperationException(error);
            }

            int before = profile.cash;
            foreach (var sale in quote.Sales)
            {
                if (sale.Kind == ValuationKind.LoosePart)
                {
                    var item = profile.parts.Find(part => part.instanceId == sale.AssetId);
                    profile.parts.Remove(item);
                    profile.inventory.dealer.Add(new DealerStock { part = item, paidPrice = sale.Total });
                }
                else
                {
                    var item = profile.looseEngineElements.Find(unit => unit.element.id == sale.AssetId);
                    profile.looseEngineElements.Remove(item);
                    profile.inventory.dealer.Add(new DealerStock { isUnit = true, unit = item, paidPrice = sale.Total });
                }
                profile.cash = checked(profile.cash + sale.Total);
            }

            bool ownsReservation = LegacyCartQueryReference.SameCart(profile, quote.CarId, rows);
            profile.inventory.usingCartReservation = LegacyCartQueryReference.Matches(profile, quote.CarId, rows);
            try { LegacyCartApplyReference.Apply(profile, quote.CarId, rows, policy: policy); }
            finally { profile.inventory.usingCartReservation = false; }
            if (ownsReservation) LegacyCartQueryReference.ClearReservation(profile);
            if (profile.cash != checked(before - total))
                throw new InvalidOperationException("Cart price and actual operations differ.");

            PaidEconomy.Record(profile, quote.Id, "Parts cart", quote.CarId, before, now,
                disposed: quote.Sales.SelectMany(sale => sale.IncludedIds).ToArray(),
                retained: rows.Where(row => row.action == CartAction.Move).Select(row => row.assetId).ToArray());
        }

        internal static bool TryCommit(PlayerProfile current, QuoteData quote, long now,
            ValuationPolicy policy, Func<PlayerProfile, bool> persist,
            out PlayerProfile committed, out string error)
        {
            committed = current;
            try
            {
                if (current.revision != (quote == null ? current.revision : quote.Revision))
                    throw new InvalidOperationException("Stale action; refresh the garage.");
                var candidate = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(current));
                candidate.storageCommit = current.storageCommit;
                candidate.catalog = current.catalog;
                MechanicsOwnership.Ensure(candidate, current.catalog);
                ApplyPayment(candidate, quote, now, policy);
                candidate.revision = current.revision + 1;
                MechanicsOwnership.Ensure(candidate, current.catalog);
                if (!persist(candidate)) throw new InvalidOperationException("Save failed; operation rolled back.");
                committed = candidate;
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }
    }
}
#endif
