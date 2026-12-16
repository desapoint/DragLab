using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    /// <summary>Detached changes for a confirmed sale of an inventory item or engine.</summary>
    internal sealed class InventorySaleTransition
    {
        readonly HashSet<string> engineDefinitions;
        internal ValuationKind Kind { get; }
        internal string AssetId { get; }
        internal string ReceiptId { get; }
        internal string BuyerId { get; }
        internal string MountedCarId { get; }
        internal string RetiredEngineId => Kind == ValuationKind.Engine ? AssetId : null;
        internal long OwnerRevision { get; }
        internal long StorageCommit { get; }
        internal long OwnerLastEconomyUtcTicks { get; }
        internal long AcceptedUtcTicks { get; }
        internal long ExpiresUtcTicks { get; }
        internal IReadOnlyList<string> DisposedIds { get; }
        internal IReadOnlyList<string> RetainedIds { get; }
        internal IReadOnlyList<CartApplyPartSnapshot> PartsBefore { get; }
        internal CartApplyUnitSnapshot LooseUnitBefore { get; }
        internal EngineRebuildEngineFacts EngineBefore { get; }
        internal string EngineNameBefore { get; }
        internal EngineRebuildCarState MountedCarBefore { get; }
        internal OrderedCartApplyResult Changes { get; }

        InventorySaleTransition(PlayerProfile owner, MechanicalCatalog catalog, InventorySaleQuote quote, long acceptedTicks,
            string mountedCarId, IReadOnlyList<string> retainedIds, OrderedCartApplyResult changes)
        {
            Kind = quote.Kind;
            AssetId = quote.AssetId;
            ReceiptId = quote.Id;
            BuyerId = quote.BuyerId;
            MountedCarId = mountedCarId;
            if (mountedCarId != null)
                engineDefinitions = catalog.parts.Where(definition => MechanicalCatalog.EngineSlot(definition.category))
                    .Select(definition => definition.id).ToHashSet(StringComparer.Ordinal);
            OwnerRevision = owner.revision;
            StorageCommit = owner.storageCommit;
            OwnerLastEconomyUtcTicks = quote.OwnerLastEconomyUtcTicks;
            AcceptedUtcTicks = acceptedTicks;
            ExpiresUtcTicks = quote.ExpiresUtcTicks;
            DisposedIds = quote.IncludedIds;
            RetainedIds = Array.AsReadOnly(retainedIds.ToArray());
            PartsBefore = Array.AsReadOnly(quote.CapturePartsBefore());
            LooseUnitBefore = quote.CaptureLooseUnitBefore();
            EngineBefore = quote.EngineBefore;
            EngineNameBefore = quote.EngineNameBefore;
            MountedCarBefore = quote.MountedCarBefore;
            Changes = changes;
        }

        internal static InventorySaleTransition Prepare(PlayerProfile owner, MechanicalCatalog catalog,
            ValuationPolicy policy, InventorySaleQuote quote, long acceptedTicks)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (quote == null) throw new InvalidOperationException("Request a sale quote first.");
            string invalid = quote.VerifyOwner(owner, catalog, policy, acceptedTicks);
            if (invalid != null) throw new InvalidOperationException(invalid);

            using var reads = CartApplyCatalogReaders.Scoped(catalog);
            using var state = CartApplyWorkingSet.OpenPayment(owner, reads);
            int after = checked(state.Cash + quote.Total);
            string mountedCarId = null;
            IReadOnlyList<string> retainedIds = Array.Empty<string>();
            switch (quote.Kind)
            {
                case ValuationKind.LoosePart:
                case ValuationKind.LooseElement:
                    var unit = quote.Kind == ValuationKind.LooseElement;
                    var line = new CartQuerySaleRow(0, unit ? CartAction.SellUnit : CartAction.SellPart,
                        quote.AssetId, unit, quote.Total);
                    var sale = CartPayableSales.Apply(owner, state, new[] { line }, policy, quote.IssuedUtcTicks, acceptedTicks).Single();
                    if (!sale.IncludedIds.SequenceEqual(quote.IncludedIds, StringComparer.Ordinal))
                        throw new InvalidOperationException("The sold item's physical identities changed. Refresh the quote.");
                    break;
                case ValuationKind.Engine:
                    retainedIds = StageEngineSale(state, reads, quote, out mountedCarId);
                    state.Cash = after;
                    break;
                default:
                    throw new InvalidOperationException("This sale only accepts loose parts, individual units and engines.");
            }

            if (state.Cash != after) throw new InvalidOperationException("Sale proceeds differ from the accepted quote.");
            return new InventorySaleTransition(owner, catalog, quote, acceptedTicks, mountedCarId, retainedIds, state.CaptureChanges());
        }

        internal bool ConflictsWithCart(string cartCarId, IEnumerable<PartCartLine> rows, Func<string, string> assetDefinition)
        {
            var affected = DisposedIds.Concat(RetainedIds).ToHashSet(StringComparer.Ordinal);
            foreach (var line in rows)
            {
                if (affected.Contains(line.assetId) || affected.Contains(line.destinationId) ||
                    line.positions != null && line.positions.Any(affected.Contains))
                    return true;
                if (engineDefinitions == null) continue;
                if (line.action == CartAction.Move && line.destination == InventoryKind.Car &&
                    line.destinationId == MountedCarId && engineDefinitions.Contains(assetDefinition(line.assetId)))
                    return true;
                if (cartCarId == MountedCarId && line.install &&
                    (line.action == CartAction.NewSet || line.action == CartAction.NewUnits || line.action == CartAction.BuyUsed) &&
                    engineDefinitions.Contains(line.action == CartAction.BuyUsed
                        ? assetDefinition(line.assetId) ?? line.definitionId : line.definitionId))
                    return true;
            }
            return false;
        }

        static IReadOnlyList<string> StageEngineSale(CartApplyWorkingSet state, ICartCatalogRead catalog,
            InventorySaleQuote quote, out string mountedCarId)
        {
            var engine = state.FindEngine(quote.AssetId) ?? throw new InvalidOperationException("Owned engine no longer exists.");
            mountedCarId = string.IsNullOrEmpty(engine.ParentVehicleId) ? null : engine.ParentVehicleId;
            if (mountedCarId != null && InstalledEngineTransition.Detach(state, mountedCarId, catalog) != engine.Id)
                throw new InvalidOperationException("Mounted engine no longer matches the sale quote.");

            var keep = new HashSet<string>(quote.RetainedIds, StringComparer.Ordinal);
            var sold = engine.Bindings.Where(binding => !keep.Contains(binding.partInstanceId))
                .OrderBy(binding => binding.partInstanceId, StringComparer.Ordinal)
                .Select(binding => state.FindPartReadOnly(binding.partInstanceId) ??
                    throw new InvalidOperationException("A quoted engine part is missing."))
                .ToArray();
            if (!sold.SelectMany(part => part.ItemIds).Prepend(engine.Id).SequenceEqual(quote.IncludedIds, StringComparer.Ordinal))
                throw new InvalidOperationException("The engine's physical identities changed. Refresh the quote.");

            var retained = new List<string>();
            foreach (string id in quote.RetainedIds)
            {
                var part = state.FindPartReadOnly(id) ?? throw new InvalidOperationException("A retained engine part is missing.");
                InstalledPartTransition.RemoveEnginePart(state, engine.Id, catalog.FindDefinition(part.definitionId).category);
                retained.AddRange(part.ItemIds);
            }
            foreach (var part in sold) state.RemovePart(part);

            // The working set stages detach and retained-part transfers. Persistence retires
            // the sold engine root and its associated owner rows using RetiredEngineId.
            return retained;
        }

        internal EconomyReceipt CreateEconomyReceipt() => new EconomyReceipt
        {
            id = ReceiptId,
            operation = "Sell " + Kind,
            target = AssetId,
            revision = checked(OwnerRevision + 1),
            utcTicks = AcceptedUtcTicks,
            cashBefore = Changes.CashBefore.Value,
            cashAfter = Changes.CashAfter.Value,
            disposed = DisposedIds.ToArray(),
            retained = RetainedIds.ToArray()
        };
    }
}
