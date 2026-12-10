using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Commerce and asset row changes prepared from one accepted checkout scope.</summary>
    internal sealed class CheckoutCommerceDeltas
    {
        internal readonly IReadOnlyList<CheckoutRowDelta> Rows;
        internal readonly IReadOnlyList<CheckoutStockAllocation> Allocations;
        internal readonly CheckoutReceiptHoldDisposition HoldDisposition;

        CheckoutCommerceDeltas(IReadOnlyList<CheckoutRowDelta> rows,
            IReadOnlyList<CheckoutStockAllocation> allocations, CheckoutReceiptHoldDisposition holdDisposition)
        { Rows = rows; Allocations = allocations; HoldDisposition = holdDisposition; }

        internal static CheckoutCommerceDeltas Prepare(ScopedCartPayment payment, CheckoutDurableBaseline baseline,
            CheckoutReceiptIntentBody accepted, IReadOnlyList<string> acceptedLiveDealerIds)
        {
            if (payment == null) throw new ArgumentNullException(nameof(payment));
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            if (accepted == null) throw new ArgumentNullException(nameof(accepted));
            if (acceptedLiveDealerIds == null) throw new ArgumentNullException(nameof(acceptedLiveDealerIds));
            if (accepted.Rows == null || !payment.Rows.CartSignatureEquals(accepted.Rows) ||
                payment.Supply.Any(supply => supply.RowIndex < 0 || supply.RowIndex >= accepted.Rows.Count) ||
                payment.Changes.Effects.Any(effect => effect.RowIndex < 0 || effect.RowIndex >= accepted.Rows.Count ||
                    accepted.Rows.GetRow(effect.RowIndex).Action != effect.RequestedAction))
                throw Invalid("Payable effects refer to a missing accepted row.");

            var rows = CheckoutPaidAssetValues.PrepareDeltas(payment, baseline).ToList();
            var durableHold = baseline.Rows.Where(row => HoldTable(row.TableName)).ToArray();
            var holdBefore = payment.CopyHoldBefore();
            IReadOnlyList<TypedStateRecord> acceptedLiveHold = TypedCartHoldRecords.Capture(holdBefore);
            var restoredHold = ValidateHold(acceptedLiveHold, baseline);
            if (accepted.Rows.Count == 0)
            {
                if (payment.ReleasesHold || Diff(durableHold, acceptedLiveHold).Any())
                    throw Invalid("A no-cart prepared-engine swap cannot change or release a durable reservation.");
                bool hasDurableHold = durableHold.Any(row => row.TableName == TypedCartHoldRecords.HeaderTable);
                return new CheckoutCommerceDeltas(rows.AsReadOnly(), Array.Empty<CheckoutStockAllocation>(),
                    hasDurableHold ? CheckoutReceiptHoldDisposition.Retained : CheckoutReceiptHoldDisposition.None);
            }
            bool holdMatchesCart = restoredHold != null && restoredHold.carId == accepted.CarId &&
                CartRowsSnapshot.Capture(restoredHold.lines).CartSignatureEquals(accepted.Rows);
            if (payment.ReleasesHold != holdMatchesCart)
                throw Invalid("Captured live hold does not match the accepted same-cart release decision.");
            IReadOnlyList<TypedStateRecord> finalHold = payment.ReleasesHold
                ? Array.Empty<TypedStateRecord>() : acceptedLiveHold;
            rows.AddRange(Diff(durableHold, finalHold));
            bool hadDurableHold = durableHold.Any(row => row.TableName == TypedCartHoldRecords.HeaderTable);
            bool hasAcceptedHold = finalHold.Any(row => row.TableName == TypedCartHoldRecords.HeaderTable);
            var disposition = hasAcceptedHold ? CheckoutReceiptHoldDisposition.Retained : hadDurableHold
                ? CheckoutReceiptHoldDisposition.Released : CheckoutReceiptHoldDisposition.None;

            if (acceptedLiveDealerIds.Any(string.IsNullOrWhiteSpace) ||
                acceptedLiveDealerIds.Distinct(StringComparer.Ordinal).Count() != acceptedLiveDealerIds.Count)
                throw Invalid("Accepted live used-offer identities are missing or duplicated.");
            var liveDealerIds = new HashSet<string>(acceptedLiveDealerIds, StringComparer.Ordinal);
            var transitionRoots = payment.Changes.Parts.Cast<CartApplyRecordSnapshot>().Concat(payment.Changes.Units)
                .Concat(payment.Changes.Dealer).Select(row => payment.ResolveIdentity(row.Identity)).ToHashSet(StringComparer.Ordinal);
            var durableHeldUsedIds = durableHold.Where(row => row.TableName == TypedCartHoldRecords.LinesTable &&
                row.ReadInt64("action") == (int)CartAction.BuyUsed)
                .Select(row => row.Fields().Single(field => field.Name == "asset_id").TextValue)
                .Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
            if (liveDealerIds.Any(id => !durableHeldUsedIds.Contains(id)))
                throw Invalid("Accepted dealer presence contains a key outside the durable held-used closure.");
            var epoch = baseline.Rows.SingleOrDefault(row => row.TableName == "parts_commerce_epoch");
            var holdHeader = durableHold.SingleOrDefault(row => row.TableName == TypedCartHoldRecords.HeaderTable);
            bool staleHeldUsed = holdHeader != null && epoch != null &&
                holdHeader.ReadInt64("market_generation") < epoch.ReadInt64("market_generation");
            foreach (string id in durableHeldUsedIds)
            {
                if (liveDealerIds.Contains(id) || transitionRoots.Contains(id)) continue;
                var before = baseline.Find(TypedPartInventoryRecords.DealerTable, id);
                if (before == null) continue;
                if (!staleHeldUsed)
                    throw Invalid("A current-generation held used listing disappeared from the accepted owner scope.");
                AddReleasedDealerClosure(rows, baseline, id);
            }

            var stockDebits = new Dictionary<(long Generation, long Order), long>();
            var suppliesByLine = payment.Supply.GroupBy(supply => supply.RowIndex)
                .ToDictionary(group => group.Key, group => group.ToArray());
            var allocations = new List<CheckoutStockAllocation>();
            for (int lineIndex = 0; lineIndex < accepted.Rows.Count; lineIndex++)
            {
                var acceptedRow = accepted.Rows.GetRow(lineIndex);
                bool newPurchase = acceptedRow.Action == CartAction.NewSet || acceptedRow.Action == CartAction.NewUnits;
                if (!newPurchase) continue;
                if (!suppliesByLine.TryGetValue(lineIndex, out var supplies) || supplies.Length == 0)
                    throw Invalid("Accepted new purchase is missing its captured supply effect.");
                if (acceptedRow.DefinitionId == null)
                    throw Invalid("Checkout supply does not refer to an accepted new part row.");

                var sourced = supplies.Where(supply => supply.StockSourceOrdinal >= 0).ToArray();
                if (supplies.Any(supply => supply.StockSourceOrdinal < 0 && supply.CurrentGenerationHeldUnits != 0))
                    throw Invalid("Current-generation held units have no witnessed stock shelf.");
                int? sourceOrdinal = null;
                string sourceAlias = null;
                long? sourceGeneration = null, sourceUnits = null, sourceInitialUnits = null, sourceDeliveryPercent = null;
                foreach (var supply in sourced)
                {
                    if (!sourceOrdinal.HasValue)
                    {
                        sourceOrdinal = supply.StockSourceOrdinal;
                        sourceAlias = supply.StockAliasId;
                        sourceGeneration = supply.SourceMarketGeneration;
                        sourceUnits = supply.SourceShelfUnits;
                        sourceInitialUnits = supply.SourceInitialUnits;
                        sourceDeliveryPercent = supply.SourceDeliveryPercent;
                    }
                    else if (sourceOrdinal.Value != supply.StockSourceOrdinal || sourceAlias != supply.StockAliasId ||
                        sourceGeneration.Value != supply.SourceMarketGeneration || sourceUnits.Value != supply.SourceShelfUnits ||
                        sourceInitialUnits != supply.SourceInitialUnits || sourceDeliveryPercent != supply.SourceDeliveryPercent)
                        throw Invalid("Repeated purchase quantities disagree on their witnessed stock shelf or alias.");
                }

                var currentHeld = supplies.Where(supply => sourceOrdinal.HasValue &&
                    supply.StockSourceOrdinal == sourceOrdinal.Value).Sum(supply => (long)supply.CurrentGenerationHeldUnits);
                TypedStateRecord alias = null;
                if (sourceOrdinal.HasValue)
                {
                    var stock = baseline.Find("new_part_stock", KeyForStock(baseline, sourceOrdinal.Value, sourceGeneration.Value));
                    if (stock == null || stock.ReadInt64("market_generation") != sourceGeneration.Value ||
                        stock.ReadInt64("units") != sourceUnits.Value || stock.ReadInt64("initial_units") != sourceInitialUnits.Value ||
                        stock.ReadInt64("delivery_percent") != sourceDeliveryPercent.Value)
                        throw Invalid("Checkout baseline stock differs from the accepted shelf witness.");
                    long generation = stock.ReadInt64("market_generation"), order = stock.ReadInt64("stock_order");
                    var aliases = baseline.Rows.Where(row => row.TableName == "new_part_aliases" &&
                        row.ReadInt64("market_generation") == generation && row.ReadInt64("stock_order") == order &&
                        row.ReadText("definition_id") == sourceAlias).ToArray();
                    if (aliases.Length != 1) throw Invalid("The witnessed stock alias is missing or ambiguous.");
                    alias = aliases[0];
                    long localUnits = supplies.Sum(supply => (long)supply.LocalUnits);
                    long debit = checked(localUnits + currentHeld);
                    if (debit > 0)
                    {
                        var key = (generation, order);
                        stockDebits.TryGetValue(key, out long prior);
                        stockDebits[key] = checked(prior + debit);
                    }
                }
                else if (supplies.Any(supply => supply.LocalUnits != 0 || supply.CurrentGenerationHeldUnits != 0))
                    throw Invalid("Local or current-generation held units have no witnessed stock shelf.");
                if (currentHeld > int.MaxValue) throw Invalid("Current-generation held units exceed the stock allocation bound.");
                allocations.Add(new CheckoutStockAllocation(lineIndex, (int)currentHeld, alias));
            }

            foreach (var debit in stockDebits)
            {
                var before = baseline.Rows.SingleOrDefault(row => row.TableName == "new_part_stock" &&
                    row.ReadInt64("market_generation") == debit.Key.Generation && row.ReadInt64("stock_order") == debit.Key.Order);
                if (before == null || before.ReadInt64("units") < debit.Value)
                    throw Invalid("Checkout stock debit exceeds the authenticated shelf units.");
                var after = new TypedStateRecord("new_part_stock", before.RecordKey, before.Fields().Select(field =>
                    field.Name == "units" ? TypedStateField.Int64("units", checked(field.Int64Value - debit.Value)) : field));
                rows.Add(new CheckoutRowDelta(before, after));
            }

            foreach (var shelf in payment.Supply.Where(supply => supply.StockSourceOrdinal >= 0)
                .Select(supply => (Generation: (long)supply.SourceMarketGeneration, Order: (long)supply.StockSourceOrdinal))
                .Distinct())
            {
                if (stockDebits.ContainsKey(shelf)) continue;
                var before = baseline.Rows.SingleOrDefault(row => row.TableName == "new_part_stock" &&
                    row.ReadInt64("market_generation") == shelf.Generation && row.ReadInt64("stock_order") == shelf.Order);
                if (before == null) throw Invalid("Checkout baseline is missing a witnessed zero-debit stock shelf.");
                rows.Add(new CheckoutRowDelta(before, before));
            }

            var duplicate = rows.GroupBy(delta => (delta.Key.TableName, delta.Key.RecordKey)).FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null) throw Invalid("Checkout planner produced duplicate row deltas.");
            return new CheckoutCommerceDeltas(rows.AsReadOnly(), allocations.AsReadOnly(), disposition);
        }

        static string KeyForStock(CheckoutDurableBaseline baseline, int sourceOrdinal, long generation)
        {
            var rows = baseline.Rows.Where(row => row.TableName == "new_part_stock" &&
                row.ReadInt64("market_generation") == generation && row.ReadInt64("stock_order") == sourceOrdinal).ToArray();
            if (rows.Length != 1) throw Invalid("Checkout stock source ordinal is missing or ambiguous.");
            return rows[0].RecordKey;
        }

        static bool HoldTable(string table) => table == TypedCartHoldRecords.HeaderTable ||
            table == TypedCartHoldRecords.LinesTable || table == TypedCartHoldRecords.PositionsTable || table == TypedCartHoldRecords.SupplyTable;

        static CartReservationState ValidateHold(IReadOnlyList<TypedStateRecord> rows, CheckoutDurableBaseline baseline)
        {
            foreach (var row in rows)
            {
                if (row == null || !HoldTable(row.TableName)) throw Invalid("Accepted live hold contains an unrelated row.");
                Schema4CheckoutTables.ValidateScopedRow(row);
            }
            if (rows.Count == 0) return null;
            var epoch = baseline.Rows.SingleOrDefault(row => row.TableName == "parts_commerce_epoch");
            if (epoch == null) throw Invalid("Checkout baseline has no authenticated commerce epoch.");
            var restored = TypedCartHoldRecords.Restore(rows, checked((int)epoch.ReadInt64("market_generation")),
                checked((int)epoch.ReadInt64("completed_runs")));
            if (restored == null) throw Invalid("Accepted live hold closure is inconsistent.");
            return restored;
        }

        static void AddReleasedDealerClosure(List<CheckoutRowDelta> rows, CheckoutDurableBaseline baseline, string rootId)
        {
            var memberIds = baseline.Rows.Where(row => row.TableName == TypedPartMemberRecord.Table &&
                    TypedPartMemberRecord.ParentId(row) == rootId)
                .Select(row => row.RecordKey).ToHashSet(StringComparer.Ordinal);
            memberIds.Add(rootId);
            foreach (var row in baseline.Rows)
            {
                bool remove = row.TableName == TypedPartInventoryRecords.DealerTable && row.RecordKey == rootId ||
                    row.TableName == TypedPartRecord.HardwareTable && row.RecordKey == rootId ||
                    row.TableName == TypedPartRecord.ConditionTable && row.RecordKey == rootId ||
                    row.TableName == "components" && row.RecordKey == rootId ||
                    row.TableName == TypedPartInventoryRecords.LooseTable && memberIds.Contains(row.RecordKey) ||
                    row.TableName == TypedPartMemberRecord.Table && memberIds.Contains(row.RecordKey);
                if (!remove || rows.Any(delta => delta.Key.TableName == row.TableName && delta.Key.RecordKey == row.RecordKey)) continue;
                rows.Add(new CheckoutRowDelta(row, null));
            }
        }

        static IEnumerable<CheckoutRowDelta> Diff(IReadOnlyList<TypedStateRecord> before, IReadOnlyList<TypedStateRecord> after)
        {
            var oldRows = before.ToDictionary(row => (row.TableName, row.RecordKey));
            var newRows = after.ToDictionary(row => (row.TableName, row.RecordKey));
            foreach (var key in oldRows.Keys.Union(newRows.Keys))
            {
                oldRows.TryGetValue(key, out var prior);
                newRows.TryGetValue(key, out var next);
                if (prior == null || next == null || !prior.CanonicalBytes().AsSpan().SequenceEqual(next.CanonicalBytes()))
                    yield return new CheckoutRowDelta(prior, next);
            }
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
