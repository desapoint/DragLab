using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>One immutable preplanned profile-row replacement or insertion.</summary>
    internal sealed class CheckoutRowDelta
    {
        internal readonly TypedStateRecord Before;
        internal readonly TypedStateRecord After;
        internal TypedStateRecord Key => Before ?? After;

        internal CheckoutRowDelta(TypedStateRecord before, TypedStateRecord after)
        {
            if (before == null && after == null) throw new ArgumentException("A checkout row delta must contain a before or after row.");
            if (before != null && after != null &&
                (!string.Equals(before.TableName, after.TableName, StringComparison.Ordinal) ||
                 !string.Equals(before.RecordKey, after.RecordKey, StringComparison.Ordinal)))
                throw new ArgumentException("Checkout row replacement must preserve its table and record key.");
            Before = before;
            After = after;
        }
    }

    /// <summary>Current-generation debit for one confirmed new-product row.</summary>
    internal sealed class CheckoutStockAllocation
    {
        internal readonly int LineIndex;
        internal readonly int CurrentGenerationHeldUnits;
        internal readonly TypedStateRecord Alias;

        internal CheckoutStockAllocation(int lineIndex, int currentGenerationHeldUnits, TypedStateRecord alias)
        {
            if (lineIndex < 0 || currentGenerationHeldUnits < 0)
                throw new ArgumentOutOfRangeException(nameof(lineIndex));
            if (alias != null)
            {
                if (alias.TableName != "new_part_aliases") throw new ArgumentException("Checkout stock allocation requires an alias row.", nameof(alias));
                Schema4CheckoutTables.ValidateScopedRow(alias);
            }
            LineIndex = lineIndex;
            CurrentGenerationHeldUnits = currentGenerationHeldUnits;
            Alias = alias;
        }
    }

    /// <summary>Detached, validated checkout changes ready for an owner-controlled transaction.</summary>
    internal sealed class TypedCheckoutWriteCommand
    {
        internal readonly TypedSaveSlotBinding ExpectedBinding;
        internal readonly TypedCheckoutReceiptIntent Intent;
        internal readonly CheckoutReceiptResultBody Result;
        internal readonly TypedStateRecord ExpectedEconomy;
        internal readonly int ReceiptCount;
        internal readonly string OldestReceiptId;
        internal readonly long LatestReceiptOrder;
        internal IReadOnlyList<CheckoutRowDelta> Rows { get; }
        internal IReadOnlyList<CheckoutStockAllocation> StockAllocations { get; }

        internal TypedCheckoutWriteCommand(TypedSaveSlotBinding expectedBinding, TypedCheckoutReceiptIntent intent,
            CheckoutReceiptResultBody result, TypedStateRecord expectedEconomy, int receiptCount,
            string oldestReceiptId, long latestReceiptOrder, IEnumerable<CheckoutRowDelta> rows,
            IEnumerable<CheckoutStockAllocation> stockAllocations = null)
        {
            ExpectedBinding = expectedBinding ?? throw new ArgumentNullException(nameof(expectedBinding));
            Intent = intent ?? throw new ArgumentNullException(nameof(intent));
            Result = result ?? throw new ArgumentNullException(nameof(result));
            ExpectedEconomy = expectedEconomy ?? throw new ArgumentNullException(nameof(expectedEconomy));
            if (!string.Equals(intent.Identity.SaveSlot, expectedBinding.SaveSlot, StringComparison.Ordinal) ||
                intent.Identity.ResetGeneration != expectedBinding.ResetGeneration)
                throw new ArgumentException("Checkout intent identity does not match the expected save binding.", nameof(intent));

            SqliteEconomyState economy = SqliteEconomyState.FromStateRecord(expectedEconomy);
            if (economy.Revision != intent.Versions.ExpectedLedgerRevision ||
                economy.Revision != result.LedgerBefore || economy.Cash != result.CashBefore ||
                intent.AcceptedTick < economy.LastEconomyUtcTicks || result.CommitBefore != intent.Versions.ExpectedStorageCommit)
                throw new ArgumentException("Expected economy row disagrees with checkout intent or result versions.", nameof(expectedEconomy));
            if (receiptCount < 0 || receiptCount > 256 || latestReceiptOrder < -1 ||
                (receiptCount == 0 && (oldestReceiptId != null || latestReceiptOrder != -1)) ||
                (receiptCount > 0 && (string.IsNullOrWhiteSpace(oldestReceiptId) || latestReceiptOrder < 0)))
                throw new ArgumentException("Checkout receipt window observations are inconsistent.", nameof(receiptCount));

            CheckoutReceiptIntentBody accepted = CheckoutReceiptIntentCodec.Decode(TypedCheckoutReceiptRecords.Body(intent.IntentRecord));
            TypedCheckoutReceiptStorage.ValidateCanonicalPair(accepted, result, intent.Versions, intent.AcceptedTick, result.ReceiptId);

            if (rows == null) throw new ArgumentNullException(nameof(rows));
            var owned = new List<CheckoutRowDelta>();
            var keys = new HashSet<(string Table, string Key)>();
            foreach (CheckoutRowDelta delta in rows)
            {
                if (delta == null) throw new ArgumentException("Checkout row deltas cannot contain null.", nameof(rows));
                TypedStateRecord key = delta.Key;
                if (!keys.Add((key.TableName, key.RecordKey))) throw new ArgumentException("Checkout row deltas contain duplicate table and record keys.", nameof(rows));
                if (delta.Before != null) Schema4CheckoutTables.ValidateScopedRow(delta.Before);
                if (delta.After != null) Schema4CheckoutTables.ValidateScopedRow(delta.After);
                owned.Add(delta);
            }
            Rows = owned.AsReadOnly();
            var allocations = new List<CheckoutStockAllocation>();
            var allocationLines = new HashSet<int>();
            foreach (var allocation in stockAllocations ?? Array.Empty<CheckoutStockAllocation>())
            {
                if (allocation == null || allocation.LineIndex >= result.Lines.Count || !allocationLines.Add(allocation.LineIndex))
                    throw new ArgumentException("Checkout stock allocation row is invalid or repeated.", nameof(stockAllocations));
                var outcome = result.Lines[allocation.LineIndex];
                if (outcome.Action != DragLab.Domain.Mechanics.CartAction.NewSet && outcome.Action != DragLab.Domain.Mechanics.CartAction.NewUnits ||
                    allocation.CurrentGenerationHeldUnits > outcome.HeldUnits ||
                    ((long)outcome.LocalUnits + allocation.CurrentGenerationHeldUnits > 0 && allocation.Alias == null))
                    throw new ArgumentException("Checkout stock allocation disagrees with the recorded supply.", nameof(stockAllocations));
                allocations.Add(allocation);
            }
            for (int i = 0; i < result.Lines.Count; i++)
                if ((result.Lines[i].Action == DragLab.Domain.Mechanics.CartAction.NewSet ||
                    result.Lines[i].Action == DragLab.Domain.Mechanics.CartAction.NewUnits) && !allocationLines.Contains(i))
                    throw new ArgumentException("A new part requires an explicit current-stock allocation.", nameof(stockAllocations));
            StockAllocations = allocations.AsReadOnly();
            ReceiptCount = receiptCount;
            OldestReceiptId = oldestReceiptId;
            LatestReceiptOrder = latestReceiptOrder;
        }

        internal SqliteEconomyReceipt CreateEconomyReceipt(CheckoutReceiptIntentBody accepted)
        {
            var moved = Enumerable.Range(0, accepted.Rows.Count).Select(accepted.Rows.GetRow)
                .Where(row => row.Action == CartAction.Move).Select(row => row.AssetId);
            return new SqliteEconomyReceipt(Result.ReceiptId, checked(LatestReceiptOrder + 1), "Parts cart",
                Result.CarId, Result.LedgerAfter, Intent.AcceptedTick, Result.CashBefore, Result.CashAfter,
                0, 0, 0, Result.Lines.SelectMany(line => line.Disposed), moved);
        }
    }

    internal enum TypedCheckoutCommitStatus
    {
        Committed,
        Replayed,
        Rejected,
        IntentMismatch,
        OutcomeUnknown,
        NotCommitted
    }

    internal sealed class TypedCheckoutWriteOutcome
    {
        internal readonly TypedCheckoutCommitStatus Status;
        internal readonly CheckoutReceiptResultBody Result;
        internal readonly string Error;
        internal readonly long? DurableCommit;
        internal readonly bool OwnerUnchanged;

        internal TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus status, CheckoutReceiptResultBody result,
            string error, long? durableCommit = null, bool ownerUnchanged = false)
        {
            Status = status;
            Result = result;
            Error = error;
            DurableCommit = durableCommit;
            OwnerUnchanged = ownerUnchanged;
        }
    }
}
