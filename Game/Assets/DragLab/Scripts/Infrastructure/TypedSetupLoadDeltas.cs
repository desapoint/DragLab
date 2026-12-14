using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Projects one staged saved-setup transition onto authenticated typed rows.</summary>
    internal static class TypedSetupLoadDeltas
    {
        internal static CheckoutBaselineRequest Request(OrderedCartApplyResult changes, string[] generatedIds,
            string carId, IEnumerable<string> assetProofIds, IEnumerable<string> ownerProofIds,
            IEnumerable<int> stockProofOrders)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            ValidateGeneratedIds(changes, generatedIds);
            if (string.IsNullOrWhiteSpace(carId)) throw new ArgumentException("A selected car is required.", nameof(carId));
            if (assetProofIds == null) throw new ArgumentNullException(nameof(assetProofIds));
            if (ownerProofIds == null) throw new ArgumentNullException(nameof(ownerProofIds));
            if (stockProofOrders == null) throw new ArgumentNullException(nameof(stockProofOrders));

            var assets = ChangedAssetIds(changes, Resolve(changes, generatedIds))
                .Concat(generatedIds).Concat(assetProofIds).Distinct(StringComparer.Ordinal).ToArray();
            var owners = changes.Cars.Cast<CartApplyRecordSnapshot>().Concat(changes.Engines)
                .Concat(changes.Owners).Select(row => Resolve(changes, generatedIds)(row.Identity))
                .Concat(ownerProofIds).Append(carId).Distinct(StringComparer.Ordinal).ToArray();
            var stock = changes.SupplyDeltas.Where(delta => !delta.IsHold)
                .SelectMany(delta => delta.Positions).Concat(stockProofOrders).Distinct().ToArray();
            return new CheckoutBaselineRequest(carId, assets, owners, stock);
        }

        internal static IReadOnlyList<CheckoutRowDelta> Prepare(OrderedCartApplyResult changes,
            string[] generatedIds, string carId, int cost, CheckoutDurableBaseline baseline)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            ValidateGeneratedIds(changes, generatedIds);
            if (baseline.Request.CarId != carId) throw Invalid("Setup projection selected car differs from its durable baseline.");
            if (cost < 0) throw Invalid("Setup cost cannot be negative.");
            if (!changes.Succeeded || !changes.HasCashDelta || changes.CashBefore == null ||
                changes.CashAfter == null || changes.CashDelta == null)
                throw Invalid("Setup transition has no successful cash before and after values.");
            long effectsTotal = (changes.Effects ?? Array.Empty<CartApplyRowEffect>())
                .Where(effect => effect.PaidAmount.HasValue).Sum(effect => (long)effect.PaidAmount.Value);
            var economy = SqliteEconomyState.FromStateRecord(baseline.Economy);
            if (effectsTotal != cost || economy.Cash != changes.CashBefore.Value || changes.CashDelta.Value != -cost ||
                changes.CashAfter.Value != checked(changes.CashBefore.Value - cost) || cost < 0)
                throw Invalid("Setup cash effect differs from the accepted setup price and durable cash.");

            Func<CartApplyIdentityRef, string> resolve = Resolve(changes, generatedIds);
            if (!changes.Cars.Any(car => !car.Deleted && resolve(car.InstanceId) == carId))
                throw Invalid("Setup transition does not include the selected car snapshot.");

            var rows = CheckoutOwnerDeltas.Prepare(changes, resolve, baseline, null)
                .Concat(CheckoutPaidAssetValues.PrepareDeltas(changes, resolve, baseline)).ToList();
            rows.AddRange(StockDeltas(changes, baseline));
            var duplicate = rows.GroupBy(row => (row.Key.TableName, row.Key.RecordKey))
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null) throw Invalid("Setup projection produced duplicate typed row deltas.");
            return rows.AsReadOnly();
        }

        static IEnumerable<CheckoutRowDelta> StockDeltas(OrderedCartApplyResult changes, CheckoutDurableBaseline baseline)
        {
            var debits = new Dictionary<int, long>();
            foreach (CartApplySupplyDelta delta in changes.SupplyDeltas)
            {
                if (delta.IsHold) throw Invalid("Setup load must not consume or rewrite a cart reservation.");
                int[] positions = delta.Positions;
                if (positions.Length != 1 || positions[0] < 0 || delta.Before < delta.After)
                    throw Invalid("Setup supply effect has an invalid stock shelf witness.");
                long amount = checked((long)delta.Before - delta.After);
                if (amount == 0) continue;
                debits.TryGetValue(positions[0], out long prior);
                debits[positions[0]] = checked(prior + amount);
            }

            var epoch = baseline.Find(TypedMarketRecords.EpochTable, "1") ??
                throw Invalid("Setup baseline has no authenticated commerce epoch.");
            long generation = epoch.ReadInt64("market_generation");
            foreach (var debit in debits)
            {
                var matches = baseline.Rows.Where(row => row.TableName == TypedMarketRecords.StockTable &&
                    row.ReadInt64("market_generation") == generation && row.ReadInt64("stock_order") == debit.Key).ToArray();
                if (matches.Length != 1) throw Invalid("Setup stock shelf is missing or ambiguous in its baseline.");
                TypedStateRecord before = matches[0];
                long units = before.ReadInt64("units");
                if (debit.Value > units) throw Invalid("Setup stock debit exceeds authenticated shelf units.");
                TypedStateRecord after = new TypedStateRecord(before.TableName, before.RecordKey,
                    before.Fields().Select(field => field.Name == "units"
                        ? TypedStateField.Int64("units", checked(units - debit.Value)) : field));
                yield return new CheckoutRowDelta(before, after);
            }
        }

        static IEnumerable<string> ChangedAssetIds(OrderedCartApplyResult changes,
            Func<CartApplyIdentityRef, string> resolve)
            => changes.Parts.Cast<CartApplyRecordSnapshot>().Concat(changes.Units).Concat(changes.Dealer)
                .Select(row => resolve(row.Identity));

        static Func<CartApplyIdentityRef, string> Resolve(OrderedCartApplyResult changes, string[] generatedIds)
        {
            var identities = changes.Identities.ToDictionary(value => value.TokenOrdinal);
            var values = new Dictionary<int, string>();
            if (identities.Count != generatedIds.Length) throw Invalid("Generated setup identity count differs from the staged identity map.");
            int index = 0;
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (CartApplyIdentity identity in changes.Identities)
            {
                string id = generatedIds[index++];
                if (string.IsNullOrWhiteSpace(id) || !unique.Add(id) || !values.TryAdd(identity.TokenOrdinal, id))
                    throw Invalid("Generated setup identities are missing or duplicated.");
            }
            return identity =>
            {
                if (!identity.IsVirtual) return identity.ExistingId;
                if (!values.TryGetValue(identity.TokenOrdinal, out string id))
                    throw Invalid("Setup transition refers to an unallocated identity.");
                return id;
            };
        }

        static void ValidateGeneratedIds(OrderedCartApplyResult changes, string[] generatedIds)
        {
            if (generatedIds == null) throw new ArgumentNullException(nameof(generatedIds));
            _ = Resolve(changes, generatedIds);
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
