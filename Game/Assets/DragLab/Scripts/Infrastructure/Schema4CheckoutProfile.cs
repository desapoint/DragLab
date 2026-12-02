using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Composes the schema 4 authorities that replace selected legacy profile fields.</summary>
    internal static class Schema4CheckoutProfile
    {
        // Dense order is assigned when initially migrating a legacy profile. A writer
        // updating existing typed rows must preserve retained sparse ownership keys.
        internal static TypedStateRecord[] Capture(PlayerProfile source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var market = source.inventory?.market;
            if (market?.parts == null || source.vehicleStock == null)
                throw new InvalidDataException("Missing source parts or vehicle market.");
            var rows = new List<TypedStateRecord>();
            TypedCheckoutPhysicalProjection.Capture(source, rows);
            rows.Add(TypedMarketRecords.CaptureEpoch(market, source.vehicleStock));
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            for (int stockOrder = 0; stockOrder < market.parts.Count; stockOrder++)
            {
                var item = market.parts[stockOrder];
                if (item?.definitions == null || item.definitions.Count == 0)
                    throw new InvalidDataException("New-stock row is missing its definition aliases.");
                rows.Add(TypedMarketRecords.CaptureStock(market.generation, stockOrder, item));
                for (int aliasOrder = 0; aliasOrder < item.definitions.Count; aliasOrder++)
                {
                    string definition = item.definitions[aliasOrder];
                    if (!aliases.Add(definition))
                        throw new InvalidDataException("New-stock definition belongs to multiple aliases.");
                    rows.Add(TypedMarketRecords.CaptureAlias(market.generation, stockOrder, aliasOrder, definition));
                }
            }
            rows.AddRange(TypedCartHoldRecords.Capture(source.inventory.cart));
            return rows.ToArray();
        }

        // Apply to a private, freshly decoded cold profile before applying v3
        // economy/fluid rows or running authored ownership validation.
        internal static void Restore(PlayerProfile target, IReadOnlyList<TypedStateRecord> records)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (records == null) throw new ArgumentNullException(nameof(records));
            var coldMarket = target.inventory?.market;
            if (coldMarket?.engines == null || target.vehicleStock == null || target.cars == null)
                throw new InvalidDataException("Missing cold market or garage shell.");

            var keys = new HashSet<(string, string)>();
            foreach (var row in records)
                if (row == null || !Schema4CheckoutTables.Contains(row.TableName) || !keys.Add((row.TableName, row.RecordKey)))
                    throw new InvalidDataException("Unexpected or duplicate checkout authority row.");
            var rows = records.ToLookup(row => row.TableName, StringComparer.Ordinal);
            var epochs = rows[TypedMarketRecords.EpochTable].ToArray();
            if (epochs.Length != 1) throw new InvalidDataException("Exactly one commerce epoch is required for a populated profile.");

            // Stage the market and holds first. If validation fails, the original
            // cold profile stays untouched and can never be published.
            var market = new PartsStockState();
            var vehicles = new VehicleStockState { seed = target.vehicleStock.seed, generation = target.vehicleStock.generation };
            TypedMarketRecords.ApplyEpoch(epochs[0], market, vehicles);
            market.parts = TypedMarketRecords.RestoreShelf(market.generation,
                rows[TypedMarketRecords.StockTable].ToArray(), rows[TypedMarketRecords.AliasTable].ToArray());
            var holdRows = rows[TypedCartHoldRecords.HeaderTable].Concat(rows[TypedCartHoldRecords.LinesTable])
                .Concat(rows[TypedCartHoldRecords.PositionsTable]).Concat(rows[TypedCartHoldRecords.SupplyTable]).ToArray();
            var hold = TypedCartHoldRecords.Restore(holdRows, market.generation, vehicles.completedRuns);

            TypedCheckoutPhysicalProjection.Restore(target, rows);
            coldMarket.version = market.version;
            coldMarket.seed = market.seed;
            coldMarket.generation = market.generation;
            coldMarket.guaranteeAtRefresh = market.guaranteeAtRefresh;
            coldMarket.parts = market.parts;
            coldMarket.index = null;
            target.vehicleStock.completedRuns = vehicles.completedRuns;
            target.inventory.cart = hold;
            target.inventory.usingCartReservation = false;
        }
    }
}
