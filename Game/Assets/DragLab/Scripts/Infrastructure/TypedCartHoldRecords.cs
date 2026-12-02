using System;
using System.Collections.Generic;
using System.IO;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Canonical row codecs for the dormant parts-cart hold projection.</summary>
    internal static class TypedCartHoldRecords
    {
        internal const string HeaderTable = "parts_cart_hold";
        internal const string LinesTable = "parts_cart_lines";
        internal const string PositionsTable = "parts_cart_positions";
        internal const string SupplyTable = "parts_cart_supply";
        const int MaximumLines = 100;
        const int MaximumQuantity = 99;
        const int MaximumSupplyUnits = 25344;

        static readonly string[] HeaderColumns = { "singleton", "car_id", "hold_version", "created_run", "expires_run", "market_generation" };
        static readonly string[] LineColumns =
        {
            "singleton", "line_order", "action", "quantity", "install", "prepared_block", "preparation_owner",
            "definition_id", "asset_id", "role", "destination", "destination_id"
        };
        static readonly string[] PositionColumns = { "singleton", "line_order", "position_order", "position_id" };
        static readonly string[] SupplyColumns = { "singleton", "supply_order", "definition_id", "units", "market_generation" };

        internal static TypedStateRecord[] Capture(CartReservationState state)
        {
            if (state == null) return Array.Empty<TypedStateRecord>();
            if (state.lines == null || state.lines.Count < 1 || state.lines.Count > MaximumLines || state.supply == null)
                throw new InvalidDataException("Cart hold requires a complete set of lines and supply.");
            var rows = new List<TypedStateRecord> { CaptureHeader(state) };
            for (int i = 0; i < state.lines.Count; i++)
            {
                var line = state.lines[i];
                if (line?.positions == null) throw new InvalidDataException("Missing cart line or position list.");
                rows.Add(CaptureLine(i, line));
                for (int j = 0; j < line.positions.Count; j++) rows.Add(CapturePosition(i, j, line.positions[j]));
            }
            for (int i = 0; i < state.supply.Count; i++)
            {
                if (state.supply[i] == null) throw new InvalidDataException("Null cart supply.");
                rows.Add(CaptureSupply(i, state.supply[i]));
            }
            return rows.ToArray();
        }

        internal static CartReservationState Restore(IReadOnlyList<TypedStateRecord> rows, int currentGeneration, int completedRuns)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (currentGeneration < 0 || completedRuns < 0) throw new InvalidDataException("Negative commerce epoch value.");
            if (rows.Count == 0) return null;

            CartReservationState hold = null;
            var lines = new PartCartLine[Math.Min(rows.Count, MaximumLines)];
            int lineCount = 0;
            var positions = new Dictionary<int, SortedDictionary<long, string>>();
            var supply = new SortedDictionary<long, ReservedPartSupply>();
            foreach (var row in rows)
            {
                switch (row?.TableName)
                {
                    case HeaderTable:
                        if (hold != null) throw new InvalidDataException("Duplicate cart hold header.");
                        hold = ReadHeader(row);
                        break;
                    case LinesTable:
                    {
                        var line = ReadLine(row, out int order);
                        if (order >= lines.Length || lines[order] != null)
                            throw new InvalidDataException("Duplicate or out-of-range cart line ordinal.");
                        lines[order] = line;
                        lineCount++;
                        break;
                    }
                    case PositionsTable:
                    {
                        var read = ReadRow(row, PositionsTable, 3, PositionColumns);
                        int line = read.Int(1);
                        long order = read.Long(2);
                        ValidatePosition(line, order);
                        if (!positions.TryGetValue(line, out var group))
                        {
                            group = new SortedDictionary<long, string>();
                            positions.Add(line, group);
                        }
                        if (group.ContainsKey(order)) throw new InvalidDataException("Duplicate cart position ordinal.");
                        group.Add(order, read.Text(3, true));
                        break;
                    }
                    case SupplyTable:
                    {
                        var read = ReadRow(row, SupplyTable, 2, SupplyColumns);
                        long order = read.Long(1);
                        string definition = read.Text(2);
                        int units = read.Int(3);
                        int generation = read.Int(4);
                        ValidateSupply(order, definition, units, generation);
                        if (generation > currentGeneration || supply.ContainsKey(order))
                            throw new InvalidDataException("Cart supply is duplicated or is from a future generation.");
                        supply.Add(order, new ReservedPartSupply { definitionId = definition, units = units, generation = generation });
                        break;
                    }
                    default:
                        throw new InvalidDataException("Unexpected cart hold row table.");
                }
            }

            if (hold == null || lineCount == 0) throw new InvalidDataException("Cart hold requires a header and one or more lines.");
            if (hold.generation > currentGeneration || hold.createdRun > completedRuns)
                throw new InvalidDataException("Cart hold is from a future commerce epoch.");
            for (int i = 0; i < lineCount; i++)
            {
                if (lines[i] == null) throw new InvalidDataException("Cart line ordinals must be dense.");
                hold.lines.Add(lines[i]);
            }
            foreach (var pair in positions)
            {
                if (pair.Key >= lineCount) throw new InvalidDataException("Cart position references a missing line.");
                AddDense(pair.Value, hold.lines[pair.Key].positions);
            }
            AddDense(supply, hold.supply);
            return hold;
        }

        internal static TypedStateRecord CaptureHeader(CartReservationState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            ValidateHeader(state.carId, state.version, state.createdRun, state.expiresRun, state.generation);
            return new TypedStateRecord(HeaderTable, "1", new[]
            {
                TypedStateField.Int64("singleton", 1),
                TypedStateField.Text("car_id", state.carId),
                TypedStateField.Int64("hold_version", state.version),
                TypedStateField.Int64("created_run", state.createdRun),
                TypedStateField.Int64("expires_run", state.expiresRun),
                TypedStateField.Int64("market_generation", state.generation)
            });
        }

        internal static TypedStateRecord CaptureLine(int lineOrder, PartCartLine line)
        {
            if (line == null) throw new ArgumentNullException(nameof(line));
            ValidateLine(lineOrder, (int)line.action, line.quantity);
            var singleton = TypedStateField.Int64("singleton", 1);
            var order = TypedStateField.Int64("line_order", lineOrder);
            return new TypedStateRecord(LinesTable, SqlitePhysicalPartRow.MakeIntegerKey(singleton, order), new[]
            {
                singleton, order,
                TypedStateField.Int64("action", (int)line.action),
                TypedStateField.Int64("quantity", line.quantity),
                SqlitePhysicalPartRow.BoolField("install", line.install),
                SqlitePhysicalPartRow.BoolField("prepared_block", line.preparedBlock),
                SqlitePhysicalPartRow.TextField("preparation_owner", line.preparationOwner),
                SqlitePhysicalPartRow.TextField("definition_id", line.definitionId),
                SqlitePhysicalPartRow.TextField("asset_id", line.assetId),
                SqlitePhysicalPartRow.TextField("role", line.role),
                TypedStateField.Int64("destination", (int)line.destination),
                SqlitePhysicalPartRow.TextField("destination_id", line.destinationId)
            });
        }

        internal static TypedStateRecord CapturePosition(int lineOrder, long positionOrder, string positionId)
        {
            ValidatePosition(lineOrder, positionOrder);
            var singleton = TypedStateField.Int64("singleton", 1);
            var line = TypedStateField.Int64("line_order", lineOrder);
            var position = TypedStateField.Int64("position_order", positionOrder);
            return new TypedStateRecord(PositionsTable, SqlitePhysicalPartRow.MakeIntegerKey(singleton, line, position),
                new[] { singleton, line, position, SqlitePhysicalPartRow.TextField("position_id", positionId) });
        }

        internal static TypedStateRecord CaptureSupply(long supplyOrder, ReservedPartSupply supply)
        {
            if (supply == null) throw new ArgumentNullException(nameof(supply));
            ValidateSupply(supplyOrder, supply.definitionId, supply.units, supply.generation);
            var singleton = TypedStateField.Int64("singleton", 1);
            var order = TypedStateField.Int64("supply_order", supplyOrder);
            return new TypedStateRecord(SupplyTable, SqlitePhysicalPartRow.MakeIntegerKey(singleton, order), new[]
            {
                singleton, order,
                TypedStateField.Text("definition_id", supply.definitionId),
                TypedStateField.Int64("units", supply.units),
                TypedStateField.Int64("market_generation", supply.generation)
            });
        }

        static SqlitePhysicalPartRow ReadRow(TypedStateRecord row, string table, int keyLength, string[] columns)
        {
            var read = SqlitePhysicalPartRow.IntegerKey(row, table, keyLength, columns);
            if (read.Long(0) != 1) throw new InvalidDataException("Invalid cart singleton.");
            return read;
        }

        static CartReservationState ReadHeader(TypedStateRecord row)
        {
            var read = ReadRow(row, HeaderTable, 1, HeaderColumns);
            string car = read.Text(1);
            int version = read.Int(2);
            int created = read.Int(3);
            int expires = read.Int(4);
            int generation = read.Int(5);
            ValidateHeader(car, version, created, expires, generation);
            return new CartReservationState
            {
                carId = car,
                version = version,
                createdRun = created,
                expiresRun = expires,
                generation = generation
            };
        }

        static PartCartLine ReadLine(TypedStateRecord row, out int order)
        {
            var read = ReadRow(row, LinesTable, 2, LineColumns);
            order = read.Int(1);
            int action = read.Int(2);
            int quantity = read.Int(3);
            ValidateLine(order, action, quantity);
            return new PartCartLine
            {
                action = (CartAction)action,
                quantity = quantity,
                install = read.Flag(4),
                preparedBlock = read.Flag(5),
                preparationOwner = read.Text(6, true),
                definitionId = read.Text(7, true),
                assetId = read.Text(8, true),
                role = read.Text(9, true),
                destination = (InventoryKind)read.Int(10),
                destinationId = read.Text(11, true)
            };
        }

        static void ValidateHeader(string carId, int version, int created, int expires, int generation)
        {
            if (string.IsNullOrEmpty(carId) || version != 1 || created < 0 || generation < 0
                || expires != (long)created + CartReservations.LifetimeRaces)
                throw new InvalidDataException("Invalid cart hold header values.");
        }

        static void ValidateLine(int order, int action, int quantity)
        {
            if (order < 0 || order >= MaximumLines || action < 0 || action > 5 || quantity < 1 || quantity > MaximumQuantity)
                throw new InvalidDataException("Invalid cart line ordinal, action or quantity.");
        }

        static void ValidatePosition(int line, long order)
        {
            if (line < 0 || line >= MaximumLines || order < 0)
                throw new InvalidDataException("Invalid cart position ordinal.");
        }

        static void ValidateSupply(long order, string definition, int units, int generation)
        {
            if (order < 0 || string.IsNullOrEmpty(definition) || units < 0 || units > MaximumSupplyUnits || generation < 0)
                throw new InvalidDataException("Invalid cart supply values.");
        }

        static void AddDense<T>(SortedDictionary<long, T> source, List<T> destination)
        {
            destination.Capacity = source.Count;
            foreach (var pair in source)
            {
                if (pair.Key != destination.Count) throw new InvalidDataException("Cart child ordinals must be dense.");
                destination.Add(pair.Value);
            }
        }
    }
}
