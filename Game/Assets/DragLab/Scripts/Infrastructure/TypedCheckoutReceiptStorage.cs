using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    // Full-save validation only keeps hashes for operation bodies already checked.
    // A long checkout history must not retain all decoded carts or BLOBs in memory.
    internal sealed class CheckoutReceiptDigest
    {
        internal readonly string Family, Key, Hex, DomainReceiptId;
        internal readonly long? EconomyTick;
        readonly byte[] hash;
        internal ReadOnlySpan<byte> Hash => hash;

        internal CheckoutReceiptDigest(TypedStateRecord row, string domainReceiptId, long? economyTick)
        {
            Family = row.TableName;
            Key = row.RecordKey;
            DomainReceiptId = domainReceiptId;
            EconomyTick = economyTick;
            hash = row.HashBytes();
            Hex = TypedStateEncoding.ToLowerHex(hash);
        }
    }

    internal enum CheckoutReceiptStatus
    {
        Absent,
        Conflict,
        Replayed,
        OutcomeUnknown
    }

    /// <summary>Result of looking up one operation while the caller owns a stable SQLite transaction.</summary>
    internal sealed class CheckoutReceiptObservation
    {
        internal readonly CheckoutReceiptStatus Status;
        internal readonly CheckoutReceiptEnvelope Envelope;
        internal readonly TypedStateRecord Result;
        internal readonly string Error;

        internal CheckoutReceiptObservation(CheckoutReceiptStatus status, CheckoutReceiptEnvelope envelope,
            TypedStateRecord result, string error)
        {
            Status = status;
            Envelope = envelope;
            Result = result;
            Error = error;
        }
    }

    /// <summary>
    /// Dormant schema-4 checkout receipt lookup and insertion. The caller owns the surrounding transaction,
    /// has already authenticated the selected slot, owner generation and reset floor, and retains ownership
    /// until its durable acknowledgement is known. Read requires a stable read transaction; Insert requires
    /// the caller's write transaction. Neither method commits or rolls back.
    /// </summary>
    internal static class TypedCheckoutReceiptStorage
    {
        const int AggregateBytes = 32;
        const string WhereIdentity = " WHERE save_slot=? AND reset_generation=? AND operation_id=?";

        internal static CheckoutReceiptObservation Read(SqliteNative db, TypedCheckoutReceiptIntent request,
            int maximumIntentBytes, int maximumResultBytes)
            => ReadCore(db, request, maximumIntentBytes, maximumResultBytes, false);

        internal static CheckoutReceiptObservation ReadCanonical(SqliteNative db, TypedCheckoutReceiptIntent request)
            => ReadCore(db, request, CheckoutReceiptIntentCodec.MaximumBytes, CheckoutReceiptResultCodec.MaximumBytes, true);

        static CheckoutReceiptObservation ReadCore(SqliteNative db, TypedCheckoutReceiptIntent request,
            int maximumIntentBytes, int maximumResultBytes, bool canonical)
        {
            RequireTransaction(db);
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (maximumIntentBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumIntentBytes));
            if (maximumResultBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumResultBytes));

            try
            {
                var identity = request.Identity;
                ReadOnlySpan<byte> requestedBody = TypedCheckoutReceiptRecords.Body(request.IntentRecord);
                if (requestedBody.Length > maximumIntentBytes)
                    return Unknown("Requested checkout intent exceeds the configured read bound.");
                CheckoutReceiptIntentBody requested = canonical ? CheckoutReceiptIntentCodec.Decode(requestedBody) : null;
                object[] key = { identity.SaveSlot, identity.ResetGeneration, identity.OperationId };
                string operationColumns = TypedCheckoutReceiptRecords.Columns(TypedCheckoutReceiptRecords.OperationTable);
                var parentRows = db.QueryValues("SELECT " + operationColumns + " FROM operation_receipts" + WhereIdentity + " LIMIT 2", 0, key);
                if (parentRows.Count == 0)
                {
                    if (HasUnparentedEvidence(db, identity))
                        return Unknown("Checkout receipt evidence exists without its operation envelope.");
                    return new CheckoutReceiptObservation(CheckoutReceiptStatus.Absent, null, null, null);
                }
                if (parentRows.Count != 1) return Unknown("Operation identity has duplicate receipt rows.");

                var envelopeRecord = TypedCheckoutReceiptRecords.Materialize(TypedCheckoutReceiptRecords.OperationTable,
                    identity, parentRows[0]);
                VerifyIntegrity(db, envelopeRecord);
                var envelope = TypedCheckoutReceiptRecords.ReadOperation(envelopeRecord);
                if ((!canonical && !string.Equals(envelope.CommandKind, TypedCheckoutReceiptRecords.CommandKind, StringComparison.Ordinal)) ||
                    (canonical && !string.Equals(envelope.CommandKind, requested.CommandKind, StringComparison.Ordinal)))
                    return new CheckoutReceiptObservation(CheckoutReceiptStatus.Conflict, envelope, null,
                        "Operation identity belongs to a different command.");

                // A checkout parent owns two required children. Validate both before judging request equality.
                var intent = ReadChild(db, TypedCheckoutReceiptRecords.IntentTable, identity, maximumIntentBytes);
                var result = ReadChild(db, TypedCheckoutReceiptRecords.ResultTable, identity, maximumResultBytes);
                if (intent == null || result == null) throw new InvalidDataException("Checkout envelope is missing a durable intent or result.");
                if (canonical) TypedCheckoutReceiptRecords.VerifyCanonicalCheckoutBodies(envelope, intent, result);
                else TypedCheckoutReceiptRecords.VerifyCheckoutBodies(envelope, intent, result);
                if (canonical) ValidateCanonicalBodies(db, envelope, intent, result);
                ReadOnlySpan<byte> storedBody = TypedCheckoutReceiptRecords.Body(intent);
                if (!requestedBody.SequenceEqual(storedBody) || !envelope.Versions.Equals(request.Versions) ||
                    !string.Equals(envelope.PhysicsIdentity, request.PhysicsIdentity, StringComparison.Ordinal) ||
                    envelope.AcceptedTick != request.AcceptedTick)
                    return new CheckoutReceiptObservation(CheckoutReceiptStatus.Conflict, envelope, null,
                        "Operation identity was already used for a different checkout intent.");
                return new CheckoutReceiptObservation(CheckoutReceiptStatus.Replayed, envelope, result, null);
            }
            catch (IOException error) { return Unknown(error.Message); }
            catch (ArgumentException error) { return Unknown(error.Message); }
            catch (InvalidDataException error) { return Unknown(error.Message); }
        }

        internal static byte[] Insert(SqliteNative db, TypedCheckoutReceiptIntent request, string receiptId,
            byte[] result, byte[] aggregateBefore)
        {
            RequireTransaction(db);
            // Capture every row and digest before the first SQL mutation. SQL INSERT intentionally has no
            // conflict handler so duplicate keys and integrity keys remain visible to the owner writer.
            TypedStateRecord[] rows = TypedCheckoutReceiptRecords.Capture(request, receiptId, result);
            return InsertRows(db, rows, aggregateBefore);
        }

        static byte[] InsertRows(SqliteNative db, TypedStateRecord[] rows, byte[] aggregateBefore)
        {
            if (aggregateBefore == null || aggregateBefore.Length != AggregateBytes)
                throw new ArgumentException("The typed integrity aggregate must be exactly 32 bytes.", nameof(aggregateBefore));
            var nextAggregate = (byte[])aggregateBefore.Clone();
            foreach (var row in rows)
            {
                byte[] digest = row.HashBytes();
                for (int i = 0; i < nextAggregate.Length; i++) nextAggregate[i] ^= digest[i];
            }

            foreach (var row in rows)
            {
                InsertRecord(db, row);
                using (var integrity = db.Prepare("INSERT INTO record_integrity(family,record_key,row_hash_hex) VALUES(?,?,?)"))
                    integrity.Execute(row.TableName, row.RecordKey, row.HashHex());
            }
            return nextAggregate;
        }

        internal static byte[] InsertCanonical(SqliteNative db, TypedCheckoutReceiptIntent request,
            CheckoutReceiptResultBody receipt, byte[] aggregateBefore)
        {
            RequireTransaction(db);
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (receipt == null) throw new ArgumentNullException(nameof(receipt));
            var intent = CheckoutReceiptIntentCodec.Decode(TypedCheckoutReceiptRecords.Body(request.IntentRecord));
            ValidateCanonicalPair(intent, receipt, request.Versions, request.AcceptedTick, receipt.ReceiptId);
            ValidatePresentEconomyReceipt(db, intent, receipt, request.AcceptedTick);
            TypedStateRecord[] rows = TypedCheckoutReceiptRecords.CaptureCanonical(request, receipt.ReceiptId, receipt);
            return InsertRows(db, rows, aggregateBefore);
        }

        internal static CheckoutReceiptDigest[] ReadCanonicalHistory(SqliteNative db,
            long generation, long storageCommit, long ledgerRevision)
        {
            RequireTransaction(db);
            var parents = db.QueryValues("SELECT " + TypedCheckoutReceiptRecords.Columns(TypedCheckoutReceiptRecords.OperationTable) +
                " FROM operation_receipts WHERE command_kind IN (?,?) ORDER BY save_slot,reset_generation,operation_id",
                0, TypedCheckoutReceiptRecords.CommandKind, TypedCheckoutReceiptRecords.PreparedEngineSwapCommandKind);
            if (db.Scalar("SELECT COUNT(*) FROM cart_checkout_intents") != parents.Count.ToString(CultureInfo.InvariantCulture) ||
                db.Scalar("SELECT COUNT(*) FROM cart_checkout_results") != parents.Count.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Checkout history has missing or unparented bodies.");
            if (parents.Count == 0) return Array.Empty<CheckoutReceiptDigest>();
            if (!long.TryParse(db.Scalar("SELECT last_economy_utc_ticks FROM profile_economy WHERE singleton=1"),
                NumberStyles.None, CultureInfo.InvariantCulture, out long economyTick))
                throw new InvalidDataException("Checkout history has no durable economy clock.");
            var hashes = new List<CheckoutReceiptDigest>();
            foreach (var parent in parents)
            {
                if (!(parent[0] is string slot) || !(parent[1] is long reset) || !(parent[2] is string operation))
                    throw new InvalidDataException("Checkout history has an invalid identity shape.");
                StateCommandIdentity identity;
                try { identity = new StateCommandIdentity(slot, reset, operation); }
                catch (ArgumentException error) { throw new InvalidDataException("Checkout history has an invalid identity.", error); }
                var record = TypedCheckoutReceiptRecords.Materialize(TypedCheckoutReceiptRecords.OperationTable, identity, parent);
                VerifyIntegrity(db, record);
                var envelope = TypedCheckoutReceiptRecords.ReadOperation(record);
                if (reset != generation || envelope.CommitAfter > storageCommit || envelope.LedgerAfter > ledgerRevision)
                    throw new InvalidDataException("Checkout receipt is outside the durable owner clocks.");
                var intent = ReadChild(db, TypedCheckoutReceiptRecords.IntentTable, identity, CheckoutReceiptIntentCodec.MaximumBytes);
                var result = ReadChild(db, TypedCheckoutReceiptRecords.ResultTable, identity, CheckoutReceiptResultCodec.MaximumBytes);
                if (intent == null || result == null)
                    throw new InvalidDataException("Checkout operation is missing its required bodies.");
                TypedCheckoutReceiptRecords.VerifyCanonicalCheckoutBodies(envelope, intent, result);
                CheckoutReceiptIntentBody accepted = CheckoutReceiptIntentCodec.Decode(TypedCheckoutReceiptRecords.Body(intent));
                if (accepted.Rows.Count != 0 && envelope.AcceptedTick > economyTick)
                    throw new InvalidDataException("Paid checkout receipt is ahead of the durable economy clock.");
                ValidateCanonicalBodies(db, envelope, intent, result);
                long? paidTick = accepted.Rows.Count == 0 ? (long?)null : envelope.AcceptedTick;
                hashes.Add(new CheckoutReceiptDigest(intent, envelope.ReceiptId, paidTick));
                hashes.Add(new CheckoutReceiptDigest(result, envelope.ReceiptId, paidTick));
            }
            return hashes.ToArray();
        }

        static void ValidateCanonicalBodies(SqliteNative db, CheckoutReceiptEnvelope envelope, TypedStateRecord intent, TypedStateRecord result)
        {
            var accepted = CheckoutReceiptIntentCodec.Decode(TypedCheckoutReceiptRecords.Body(intent));
            var outcome = CheckoutReceiptResultCodec.Decode(TypedCheckoutReceiptRecords.Body(result));
            ValidateCanonicalPair(accepted, outcome, envelope.Versions, envelope.AcceptedTick, envelope.ReceiptId);
            if (envelope.LedgerAfter != outcome.LedgerAfter || envelope.CommitAfter != outcome.CommitAfter)
                throw new InvalidDataException("Checkout operation envelope clocks differ from its canonical result.");
            ValidatePresentEconomyReceipt(db, accepted, outcome, envelope.AcceptedTick);
        }

        static void ValidatePresentEconomyReceipt(SqliteNative db, CheckoutReceiptIntentBody intent,
            CheckoutReceiptResultBody result, long tick)
        {
            var rows = db.QueryValues("SELECT operation,target,revision,utc_ticks,cash_before,cash_after FROM economy_receipts WHERE id=? LIMIT 2", 0, result.ReceiptId);
            if (intent.Swap != null && intent.Rows.Count == 0)
            {
                if (rows.Count != 0) throw new InvalidDataException("No-cart prepared-engine swap reuses a paid economy receipt ID.");
                return;
            }
            if (rows.Count == 0) return; // The shorter economy window can evict this receipt.
            var row = rows[0];
            if (rows.Count != 1 || !Equals(row[0], "Parts cart") || !Equals(row[1], result.CarId) ||
                !Equals(row[2], result.LedgerAfter) || !Equals(row[3], tick) ||
                !Equals(row[4], (long)result.CashBefore) || !Equals(row[5], (long)result.CashAfter))
                throw new InvalidDataException("Checkout result differs from its retained economy receipt.");
            string[] Items(string kind) => db.Query(
                "SELECT item_id FROM economy_receipt_items WHERE receipt_id=? AND item_kind=? ORDER BY item_order",
                result.ReceiptId, kind).Select(item => item[0]).ToArray();
            var disposed = result.Lines.SelectMany(line => line.Disposed);
            var moved = Enumerable.Range(0, intent.Rows.Count).Select(intent.Rows.GetRow)
                .Where(line => line.Action == CartAction.Move).Select(line => line.AssetId);
            if (!Items("disposed").SequenceEqual(disposed, StringComparer.Ordinal) ||
                !Items("retained").SequenceEqual(moved, StringComparer.Ordinal))
                throw new InvalidDataException("Checkout asset evidence differs from its retained economy receipt.");
        }

        internal static void ValidateCanonicalPair(CheckoutReceiptIntentBody intent, CheckoutReceiptResultBody result,
            StateCommandVersionFence versions, long acceptedTick, string receiptId)
        {
            bool noCartSwap = intent.Swap != null && intent.Rows.Count == 0;
            if (acceptedTick < intent.IssuedTick || acceptedTick >= intent.ExpiresTick ||
                intent.CarId != result.CarId || intent.QuoteId != receiptId || result.ReceiptId != receiptId ||
                result.LedgerBefore != versions.ExpectedLedgerRevision ||
                result.LedgerAfter != result.LedgerBefore + 1 ||
                result.CommitBefore != versions.ExpectedStorageCommit || result.CommitAfter != result.CommitBefore + 1 ||
                (long)result.CashBefore - result.CashAfter != intent.NetTotal || intent.Rows.Count != result.Lines.Count ||
                (intent.Swap == null) != (result.Swap == null) || intent.Swap != null &&
                (intent.Swap.EngineId != result.Swap.EngineId || intent.Swap.TargetCarId != result.Swap.TargetCarId ||
                 intent.Swap.ExpectedOutgoingEngineId != result.Swap.ExpectedOutgoingEngineId ||
                 noCartSwap && intent.Swap.ExpectedOutgoingEngineId != result.Swap.OutgoingEngineId))
                throw new InvalidDataException("Checkout receipt disagrees with the confirmed quote or durable versions.");
            if (result.Swap?.OutgoingEngineId != null && result.Swap.OutgoingEngineId != intent.Swap.ExpectedOutgoingEngineId &&
                !Enumerable.Range(0, intent.Rows.Count).Select(intent.Rows.GetRow).Any(row =>
                    row.Action == CartAction.Move && row.AssetId == result.Swap.OutgoingEngineId &&
                    row.Destination == InventoryKind.Car && row.DestinationId == intent.Swap.TargetCarId))
                throw new InvalidDataException("Prepared engine swap retained an engine outside the accepted cart.");
            for (int i = 0; i < intent.Rows.Count; i++)
            {
                var line = intent.Rows.GetRow(i);
                var outcome = result.Lines[i];
                if (line.Action != outcome.Action)
                    throw new InvalidDataException("Checkout receipt row action differs from the accepted cart.");
                switch (line.Action)
                {
                    case CartAction.NewSet:
                    case CartAction.NewUnits:
                        int supplied = outcome.LocalUnits + outcome.HeldUnits + outcome.ExpressUnits;
                        if (string.IsNullOrWhiteSpace(line.DefinitionId) || outcome.Acquired.Count != line.Quantity ||
                            (line.Action == CartAction.NewUnits ? supplied != line.Quantity :
                                supplied < line.Quantity || supplied > 256 * line.Quantity || supplied % line.Quantity != 0))
                            throw new InvalidDataException("Checkout receipt disagrees with the accepted purchase quantities.");
                        if (line.Action == CartAction.NewUnits && line.Install)
                        {
                            var positions = line.CopyPositions();
                            if (positions.Length == 0 || positions.Length > line.Quantity ||
                                positions.Any(string.IsNullOrWhiteSpace) || positions.Distinct(StringComparer.Ordinal).Count() != positions.Length)
                                throw new InvalidDataException("Checkout receipt has invalid installed unit positions.");
                        }
                        break;
                    case CartAction.BuyUsed:
                        if (line.Quantity != 1 || outcome.Acquired.Count != 1 || outcome.Acquired[0] != line.AssetId ||
                            string.IsNullOrWhiteSpace(line.DefinitionId) ||
                            outcome.LocalUnits != 0 || outcome.HeldUnits != 0 || outcome.ExpressUnits != 0)
                            throw new InvalidDataException("Checkout receipt disagrees with the accepted used part.");
                        break;
                    case CartAction.SellPart:
                    case CartAction.SellUnit:
                        if (line.Quantity != 1 || outcome.Disposed.Count == 0 || outcome.Disposed[0] != line.AssetId ||
                            (line.Action == CartAction.SellUnit && outcome.Disposed.Count != 1))
                            throw new InvalidDataException("Checkout receipt disagrees with the accepted sale.");
                        break;
                    case CartAction.Move:
                        if (line.Quantity != 1 || outcome.Retained.Count == 0 || outcome.Retained[0] != line.AssetId ||
                            line.Destination > InventoryKind.Engine || string.IsNullOrWhiteSpace(line.DestinationId))
                            throw new InvalidDataException("Checkout receipt disagrees with the accepted move.");
                        break;
                }
            }
        }

        static void RequireTransaction(SqliteNative db)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (!db.IsInTransaction) throw new InvalidOperationException("Checkout receipt storage requires a caller-owned SQLite transaction.");
        }

        static CheckoutReceiptObservation Unknown(string error)
            => new CheckoutReceiptObservation(CheckoutReceiptStatus.OutcomeUnknown, null, null, error);

        static bool HasUnparentedEvidence(SqliteNative db, StateCommandIdentity identity)
        {
            const string key = " WHERE save_slot=?1 AND reset_generation=?2 AND operation_id=?3";
            var rows = db.QueryValues("SELECT EXISTS(SELECT 1 FROM cart_checkout_intents" + key + ") OR " +
                "EXISTS(SELECT 1 FROM cart_checkout_results" + key + ") OR " +
                "EXISTS(SELECT 1 FROM record_integrity WHERE family IN (" +
                "'operation_receipts','cart_checkout_intents','cart_checkout_results') AND record_key=?4)", 0,
                identity.SaveSlot, identity.ResetGeneration, identity.OperationId, TypedCheckoutReceiptRecords.Key(identity));
            return (long)rows[0][0] == 1L;
        }

        static TypedStateRecord ReadChild(SqliteNative db, string table, StateCommandIdentity identity, int maximumBytes)
        {
            object[] key = { identity.SaveSlot, identity.ResetGeneration, identity.OperationId };
            var rows = db.QueryValues("SELECT " + TypedCheckoutReceiptRecords.Columns(table) + " FROM " + table +
                WhereIdentity + " LIMIT 2", maximumBytes, key);
            if (rows.Count == 0) return null;
            if (rows.Count != 1) throw new InvalidDataException("Checkout child identity has duplicate rows.");
            var record = TypedCheckoutReceiptRecords.Materialize(table, identity, rows[0]);
            VerifyIntegrity(db, record);
            return record;
        }

        static void VerifyIntegrity(SqliteNative db, TypedStateRecord record)
        {
            var hashes = db.QueryValues("SELECT row_hash_hex FROM record_integrity WHERE family=? AND record_key=?", 0,
                record.TableName, record.RecordKey);
            if (hashes.Count != 1 || !(hashes[0][0] is string saved) ||
                !string.Equals(saved, record.HashHex(), StringComparison.Ordinal))
                throw new InvalidDataException("Checkout receipt integrity mismatch: " + record.TableName + ".");
        }

        static void InsertRecord(SqliteNative db, TypedStateRecord row)
        {
            var values = row.SqlValues();
            string columns = TypedCheckoutReceiptRecords.Columns(row.TableName);
            using (var insert = db.Prepare("INSERT INTO " + row.TableName + "(" + columns +
                ") VALUES(" + string.Join(",", values.Select(_ => "?")) + ")"))
                insert.Execute(values);
        }
    }
}
