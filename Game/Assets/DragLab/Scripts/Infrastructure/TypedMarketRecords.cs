using System;
using System.Collections.Generic;
using System.IO;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Typed codecs for the dormant S07 new-parts market rows.</summary>
    internal static class TypedMarketRecords
    {
        internal const string EpochTable = "parts_commerce_epoch";
        internal const string StockTable = "new_part_stock";
        internal const string AliasTable = "new_part_aliases";
        static readonly string[] EpochColumns = { "singleton", "market_version", "market_seed", "market_generation", "guarantee_at_refresh", "completed_runs" };
        static readonly string[] StockColumns = { "market_generation", "stock_order", "units", "initial_units", "delivery_percent", "discovered" };
        static readonly string[] AliasColumns = { "market_generation", "stock_order", "alias_order", "definition_id" };

        internal static TypedStateRecord CaptureEpoch(PartsStockState market, VehicleStockState vehicles)
        {
            if (market == null) throw new ArgumentNullException(nameof(market));
            if (vehicles == null) throw new ArgumentNullException(nameof(vehicles));
            ValidateEpoch(market.version, market.seed, market.generation, market.guaranteeAtRefresh,
                vehicles, vehicles.completedRuns);
            return new TypedStateRecord(EpochTable, "1", new[]
            {
                TypedStateField.Int64("singleton", 1),
                TypedStateField.Int64("market_version", market.version),
                TypedStateField.Int64("market_seed", market.seed),
                TypedStateField.Int64("market_generation", market.generation),
                TypedStateField.Int64("guarantee_at_refresh", market.guaranteeAtRefresh),
                TypedStateField.Int64("completed_runs", vehicles.completedRuns)
            });
        }

        internal static void ApplyEpoch(TypedStateRecord row, PartsStockState market, VehicleStockState vehicles,
            bool vehicleClockFromEpoch = false)
        {
            if (market == null) throw new ArgumentNullException(nameof(market));
            if (vehicles == null) throw new ArgumentNullException(nameof(vehicles));
            var read = SqlitePhysicalPartRow.IntegerKey(row, EpochTable, 1, EpochColumns);
            if (read.Long(0) != 1) throw new InvalidDataException("Invalid parts commerce epoch key.");
            int version = read.Int(1);
            int seed = read.Int(2);
            int generation = read.Int(3);
            int guarantee = read.Int(4);
            int runs = read.Int(5);
            ValidateEpoch(version, seed, generation, guarantee, vehicles, runs, vehicleClockFromEpoch);
            if (vehicleClockFromEpoch)
            {
                vehicles.seed = seed;
                vehicles.generation = generation;
            }
            market.version = version;
            market.seed = seed;
            market.generation = generation;
            market.guaranteeAtRefresh = guarantee;
            vehicles.completedRuns = runs;
        }

        static void ValidateEpoch(int version, int seed, int generation, int guarantee, VehicleStockState vehicles, int runs,
            bool vehicleClockFromEpoch = false)
        {
            if (version != 2 || generation < 0 || guarantee < 0 || guarantee > 20 || runs < 0
                || (vehicleClockFromEpoch ? seed == 0 : vehicles.generation != generation || vehicles.seed != seed))
                throw new InvalidDataException("Parts market epoch is invalid or disagrees with the vehicle market.");
        }

        internal static TypedStateRecord CaptureStock(int generation, long stockOrder, NewPartStock stock)
        {
            if (stock == null) throw new ArgumentNullException(nameof(stock));
            ValidateStock(generation, stockOrder, stock.units, stock.initialUnits, stock.deliveryPercent);
            var epoch = TypedStateField.Int64("market_generation", generation);
            var order = TypedStateField.Int64("stock_order", stockOrder);
            return new TypedStateRecord(StockTable, SqlitePhysicalPartRow.MakeIntegerKey(epoch, order), new[]
            {
                epoch, order,
                TypedStateField.Int64("units", stock.units),
                TypedStateField.Int64("initial_units", stock.initialUnits),
                TypedStateField.Int64("delivery_percent", stock.deliveryPercent),
                SqlitePhysicalPartRow.BoolField("discovered", stock.discovered)
            });
        }

        internal static NewPartStock RestoreStock(TypedStateRecord row, out int generation, out long stockOrder)
        {
            var read = SqlitePhysicalPartRow.IntegerKey(row, StockTable, 2, StockColumns);
            generation = read.Int(0);
            stockOrder = read.Long(1);
            int units = read.Int(2);
            int initial = read.Int(3);
            int delivery = read.Int(4);
            bool discovered = read.Flag(5);
            ValidateStock(generation, stockOrder, units, initial, delivery);
            return new NewPartStock
            {
                units = units,
                initialUnits = initial,
                deliveryPercent = delivery,
                discovered = discovered
            };
        }

        static void ValidateStock(int generation, long order, int units, int initial, int delivery)
        {
            if (generation < 0 || order < 0 || units < 0 || initial < 0 || units > initial || delivery < 5 || delivery > 10)
                throw new InvalidDataException("Invalid new-part stock values.");
        }

        internal static TypedStateRecord CaptureAlias(int generation, long stockOrder, long aliasOrder, string definitionId)
        {
            if (definitionId == null) throw new ArgumentNullException(nameof(definitionId));
            if (generation < 0 || stockOrder < 0 || aliasOrder < 0 || definitionId.Length == 0) throw new InvalidDataException("Invalid new-part alias values.");
            var epoch = TypedStateField.Int64("market_generation", generation);
            var stock = TypedStateField.Int64("stock_order", stockOrder);
            var alias = TypedStateField.Int64("alias_order", aliasOrder);
            return new TypedStateRecord(AliasTable, SqlitePhysicalPartRow.MakeIntegerKey(epoch, stock, alias),
                new[] { epoch, stock, alias, TypedStateField.Text("definition_id", definitionId) });
        }

        internal static List<NewPartStock> RestoreShelf(int generation, IReadOnlyList<TypedStateRecord> stockRows, IReadOnlyList<TypedStateRecord> aliasRows)
        {
            if (stockRows == null) throw new ArgumentNullException(nameof(stockRows));
            if (aliasRows == null) throw new ArgumentNullException(nameof(aliasRows));
            if (generation < 0) throw new InvalidDataException("Invalid parts market generation.");
            var stocks = new NewPartStock[stockRows.Count];
            foreach (var row in stockRows)
            {
                if (row == null) throw new InvalidDataException("Null stock row.");
                var stock = RestoreStock(row, out int rowGeneration, out long order);
                if (rowGeneration != generation || order >= stocks.Length || stocks[(int)order] != null)
                    throw new InvalidDataException("Stock order is not dense or belongs to a different generation.");
                stocks[(int)order] = stock;
            }

            var aliases = new List<(long Order, string Definition)>[stocks.Length];
            var definitions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in aliasRows)
            {
                if (row == null) throw new InvalidDataException("Null alias row.");
                var read = SqlitePhysicalPartRow.IntegerKey(row, AliasTable, 3, AliasColumns);
                int rowGeneration = read.Int(0);
                long stockOrder = read.Long(1);
                long aliasOrder = read.Long(2);
                string definition = read.Text(3);
                if (rowGeneration != generation || stockOrder < 0 || stockOrder >= stocks.Length || aliasOrder < 0
                    || definition.Length == 0 || !definitions.Add(definition))
                    throw new InvalidDataException("Invalid, duplicate or orphan new-part alias.");
                int index = (int)stockOrder;
                if (aliases[index] == null) aliases[index] = new List<(long, string)>();
                aliases[index].Add((aliasOrder, definition));
            }
            for (int i = 0; i < stocks.Length; i++)
            {
                var group = aliases[i];
                if (group == null) throw new InvalidDataException("Stock row has no definition aliases.");
                var orderedDefinitions = new string[group.Count];
                foreach (var alias in group)
                {
                    if (alias.Order >= orderedDefinitions.Length || orderedDefinitions[(int)alias.Order] != null)
                        throw new InvalidDataException("Alias order is not dense.");
                    orderedDefinitions[(int)alias.Order] = alias.Definition;
                }
                stocks[i].definitions.AddRange(orderedDefinitions);
            }
            return new List<NewPartStock>(stocks);
        }
    }
}
