using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Immutable owner-thread snapshot for one schema-4 cart reservation stage.</summary>
    internal sealed class TypedCartHoldWrite
    {
        internal readonly TypedSaveSlotBinding ExpectedBinding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner;
        internal readonly string CarId;
        internal readonly string SelectedCarId;
        internal readonly CheckoutCarCoreWitness ReviewedCar;
        internal readonly int Cash, CompletedRuns, MarketGeneration;
        internal readonly long LastEconomyTicks;
        internal IReadOnlyList<TypedStateRecord> HoldRows { get; }
        internal IReadOnlyList<TypedStateRecord> StockDependencies { get; }
        internal IReadOnlyDictionary<string, int> HeldStockOrders { get; }
        internal IReadOnlyList<string> ReleasedUsedIds { get; }
        internal IReadOnlyList<string> AvailableUsedIds { get; }

        internal TypedCartHoldWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected,
            string carId, int cash, long lastEconomyTicks, int completedRuns, int marketGeneration,
            IEnumerable<TypedStateRecord> holdRows, IEnumerable<TypedStateRecord> stockDependencies,
            IReadOnlyDictionary<string, int> heldStockOrders, IEnumerable<string> releasedUsedIds, IEnumerable<string> availableUsedIds,
            CheckoutCarCoreWitness reviewedCar = null, string selectedCarId = null)
        {
            ExpectedBinding = binding ?? throw new ArgumentNullException(nameof(binding));
            ExpectedOwner = expected ?? throw new ArgumentNullException(nameof(expected));
            if (string.IsNullOrWhiteSpace(carId)) throw new ArgumentException("A selected car is required.", nameof(carId));
            if (cash < 0 || lastEconomyTicks < 0 || completedRuns < 0 || marketGeneration < 0)
                throw new ArgumentOutOfRangeException(nameof(cash));
            CarId = carId;
            if (reviewedCar != null && (reviewedCar.CarId != carId || string.IsNullOrWhiteSpace(selectedCarId)))
                throw new ArgumentException("Cart hold target and selected car must match the reviewed garage facts.", nameof(reviewedCar));
            ReviewedCar = reviewedCar;
            SelectedCarId = selectedCarId;
            Cash = cash;
            LastEconomyTicks = lastEconomyTicks;
            CompletedRuns = completedRuns;
            MarketGeneration = marketGeneration;
            HoldRows = CopyRows(holdRows, nameof(holdRows), HoldTable);
            StockDependencies = CopyRows(stockDependencies, nameof(stockDependencies), StockTable);
            if (heldStockOrders == null) throw new ArgumentNullException(nameof(heldStockOrders));
            var sourceOrders = new Dictionary<string,int>(StringComparer.Ordinal);
            foreach (var pair in heldStockOrders)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 0)
                    throw new ArgumentException("Held stock must identify a product and its shelf row.", nameof(heldStockOrders));
                sourceOrders.Add(pair.Key, pair.Value);
            }
            HeldStockOrders = new ReadOnlyDictionary<string,int>(sourceOrders);
            ReleasedUsedIds = CopyIds(releasedUsedIds, nameof(releasedUsedIds));
            AvailableUsedIds = CopyIds(availableUsedIds, nameof(availableUsedIds));
            if (ExpectedBinding.ResetGeneration != ExpectedOwner.Generation)
                throw new ArgumentException("Cart hold binding and owner receipt generations differ.", nameof(binding));
            ValidateHoldRows(HoldRows, MarketGeneration, CompletedRuns, CarId);
        }

        static IReadOnlyList<TypedStateRecord> CopyRows(IEnumerable<TypedStateRecord> rows, string name,
            Func<string, bool> allowed)
        {
            if (rows == null) throw new ArgumentNullException(name);
            var copy = new List<TypedStateRecord>();
            var keys = new HashSet<(string Table, string Key)>();
            foreach (var row in rows)
            {
                if (row == null || !allowed(row.TableName)) throw new ArgumentException("Cart hold write contains a row outside its typed scope.", name);
                Schema4CheckoutTables.ValidateScopedRow(row);
                if (!keys.Add((row.TableName, row.RecordKey))) throw new ArgumentException("Cart hold write contains duplicate typed rows.", name);
                copy.Add(row);
            }
            return copy.AsReadOnly();
        }

        static IReadOnlyList<string> CopyIds(IEnumerable<string> ids, string name)
        {
            if (ids == null) throw new ArgumentNullException(name);
            var copy = ids.ToArray();
            if (copy.Any(string.IsNullOrWhiteSpace) || copy.Distinct(StringComparer.Ordinal).Count() != copy.Length)
                throw new ArgumentException("Cart hold identities must be nonempty and unique.", name);
            return Array.AsReadOnly(copy);
        }

        static bool HoldTable(string name) => name == TypedCartHoldRecords.HeaderTable ||
            name == TypedCartHoldRecords.LinesTable || name == TypedCartHoldRecords.PositionsTable ||
            name == TypedCartHoldRecords.SupplyTable;

        static bool StockTable(string name) => name == "new_part_stock" || name == "new_part_aliases";

        internal static void ValidateHoldRows(IReadOnlyList<TypedStateRecord> rows, int generation, int runs, string carId)
        {
            foreach (var row in rows) if (row == null || !HoldTable(row.TableName))
                throw new InvalidDataException("Cart hold contains an unrelated typed row.");
            if (rows.Count == 0) return;
            var state = TypedCartHoldRecords.Restore(rows, generation, runs);
            if (state == null || !string.Equals(state.carId, carId, StringComparison.Ordinal))
                throw new InvalidDataException("Cart hold closure does not match its selected car and commerce epoch.");
        }
    }

    internal enum TypedCartHoldWriteStatus { Committed, RolledBack, Unknown, Stale }

    /// <summary>Write result and authenticated proofs needed to reconcile an interrupted commit.</summary>
    internal sealed class TypedCartHoldWriteOutcome
    {
        internal readonly TypedCartHoldWriteStatus Status;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner, NextOwner;
        internal readonly string Error;
        internal readonly string BeforeDigest, NextDigest;
        internal readonly IReadOnlyList<TypedStateRecord> BeforeHoldRows, NextHoldRows;

        internal TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus status, SqliteStateOwnerReceipt expectedOwner,
            SqliteStateOwnerReceipt nextOwner, string error, string beforeDigest = null, string nextDigest = null,
            IEnumerable<TypedStateRecord> beforeHoldRows = null, IEnumerable<TypedStateRecord> nextHoldRows = null)
        {
            Status = status;
            ExpectedOwner = expectedOwner;
            NextOwner = nextOwner;
            Error = error;
            BeforeDigest = beforeDigest;
            NextDigest = nextDigest;
            BeforeHoldRows = Array.AsReadOnly((beforeHoldRows ?? Array.Empty<TypedStateRecord>()).ToArray());
            NextHoldRows = Array.AsReadOnly((nextHoldRows ?? Array.Empty<TypedStateRecord>()).ToArray());
        }
    }
}
