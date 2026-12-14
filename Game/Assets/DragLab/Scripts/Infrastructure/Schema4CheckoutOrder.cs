using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DragLab.Infrastructure
{
    /// <summary>Retains sparse checkout collection positions across transitional full-state writes.</summary>
    internal static class Schema4CheckoutOrder
    {
        sealed class Item
        {
            internal TypedStateRecord Row;
            internal int Index;
            internal long? PriorOrder;
            internal long Order;
            internal bool Anchored;
        }

        internal static TypedStateRecord[] Preserve(IReadOnlyList<TypedStateRecord> prior, IReadOnlyList<TypedStateRecord> desired)
            => Preserve(prior, desired, includeVehicleAuthority: false);

        internal static TypedStateRecord[] PreserveSchema8(IReadOnlyList<TypedStateRecord> prior, IReadOnlyList<TypedStateRecord> desired)
            => Preserve(prior, desired, includeVehicleAuthority: true);

        static TypedStateRecord[] Preserve(IReadOnlyList<TypedStateRecord> prior, IReadOnlyList<TypedStateRecord> desired,
            bool includeVehicleAuthority)
        {
            if (prior == null) throw new ArgumentNullException(nameof(prior));
            if (desired == null) throw new ArgumentNullException(nameof(desired));

            var result = desired.ToArray();
            PreserveTable(prior, result, "part_hardware", "owned_order");
            PreserveTable(prior, result, "loose_part_units", "owned_order");
            PreserveTable(prior, result, "parts_dealer_listings", "listing_order");
            if (includeVehicleAuthority)
            {
                PreserveTable(prior, result, TypedGarageRecords.CarTable, "car_order", orderFromValues: true);
                PreserveTable(prior, result, TypedGarageRecords.EngineTable, "engine_order", orderFromValues: true);
                PreserveTable(prior, result, TypedVehicleMarketRecords.OfferKeysTable, "offer_order",
                    orderFromValues: true, offerKind: TypedVehicleMarketRecords.VehicleOfferKind);
                PreserveTable(prior, result, TypedVehicleMarketRecords.OfferKeysTable, "offer_order",
                    orderFromValues: true, offerKind: TypedVehicleMarketRecords.PreparedEngineOfferKind);
            }
            return result;
        }

        static void PreserveTable(IReadOnlyList<TypedStateRecord> prior, TypedStateRecord[] result, string table,
            string orderField, bool orderFromValues = false, int? offerKind = null)
        {
            bool Matches(TypedStateRecord row) => row != null && row.TableName == table &&
                (!offerKind.HasValue || row.ReadInt64("offer_kind") == offerKind.Value);
            var priorById = prior.Where(Matches).ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
            var items = new List<Item>();
            bool nullableOrder = table == "part_hardware" || table == "loose_part_units";
            for (int index = 0; index < result.Length; index++)
            {
                var row = result[index];
                if (!Matches(row) || nullableOrder && row.Fields().Single(field => field.Name == orderField).Kind == TypedStateValueKind.Null)
                    continue; // Dealer rows remain NULL until transferred into ownership.
                long? old = null;
                if (priorById.TryGetValue(row.RecordKey, out var oldRow))
                {
                    var oldField = oldRow.Fields().Single(field => field.Name == orderField);
                    if (oldField.Kind == TypedStateValueKind.Int64 && oldField.Int64Value >= 0) old = oldField.Int64Value;
                }
                items.Add(new Item { Row = row, Index = index, PriorOrder = old,
                    Order = orderFromValues ? row.ReadInt64(orderField) : index });
            }
            if (orderFromValues)
            {
                items.Sort((left, right) => left.Order.CompareTo(right.Order));
                long previous = -1;
                foreach (var item in items)
                {
                    if (item.Order <= previous) throw new InvalidDataException("Invalid or duplicate desired order in " + table + ".");
                    previous = item.Order;
                }
            }
            Assign(items);
            foreach (var item in items)
                if (item.Row.ReadInt64(orderField) != item.Order)
                    result[item.Index] = ReplaceOrder(item.Row, orderField, item.Order);
        }

        static void Assign(List<Item> items)
        {
            int count = items.Count;
            if (count == 0) return;
            // For an anchor at desired index i, define slack = oldOrdinal - i.
            // Slack must be nonnegative (enough positions before it), and each
            // later anchor's slack must be at least the earlier slack (enough
            // integer positions for every insertion between them). Bounding slack
            // by MaxValue-(count-1) also leaves room for all desired rows after it.
            // Thus a longest nondecreasing slack subsequence is exactly the largest
            // feasible set of retained positions, including inserts in sparse gaps.
            var predecessor = Enumerable.Repeat(-1, count).ToArray();
            var tailIndices = new List<int>();
            var tailSlacks = new List<long>();
            for (int i = 0; i < count; i++)
            {
                long? value = items[i].PriorOrder;
                if (!value.HasValue) continue;
                if (value.Value < i) continue;
                long slack = value.Value - i;
                if (slack > long.MaxValue - (count - 1L)) continue;

                // Upper bound keeps equal slacks in the same nondecreasing chain.
                int low = 0, high = tailSlacks.Count;
                while (low < high)
                {
                    int middle = low + (high - low) / 2;
                    if (tailSlacks[middle] <= slack) low = middle + 1;
                    else high = middle;
                }
                int length = low;
                if (length > 0) predecessor[i] = tailIndices[length - 1];
                if (length == tailSlacks.Count)
                {
                    tailSlacks.Add(slack);
                    tailIndices.Add(i);
                }
                else
                {
                    tailSlacks[length] = slack;
                    tailIndices[length] = i;
                }
            }
            if (tailIndices.Count > 0)
            {
                for (int i = tailIndices[tailIndices.Count - 1]; i >= 0; i = predecessor[i])
                {
                    items[i].Anchored = true;
                    items[i].Order = items[i].PriorOrder.Value;
                    if (predecessor[i] < 0) break;
                }
            }

            long next = 0;
            for (int i = 0; i < count; i++)
            {
                if (items[i].Anchored)
                {
                    if (i + 1 < count) next = checked(items[i].Order + 1);
                    continue;
                }
                items[i].Order = next;
                if (i + 1 < count) next = checked(next + 1);
            }
        }

        static TypedStateRecord ReplaceOrder(TypedStateRecord row, string fieldName, long order)
        {
            return new TypedStateRecord(row.TableName, row.RecordKey,
                row.Fields().Select(field => field.Name == fieldName ? TypedStateField.Int64(fieldName, order) : field));
        }
    }
}
