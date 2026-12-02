using System;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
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
                object[] key = { identity.SaveSlot, identity.ResetGeneration, identity.OperationId };
                string operationColumns = TypedCheckoutReceiptRecords.Columns(TypedCheckoutReceiptRecords.OperationTable);
                var parentRows = db.QueryValues("SELECT " + operationColumns + " FROM operation_receipts" + WhereIdentity, 0, key);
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
                if (!string.Equals(envelope.CommandKind, TypedCheckoutReceiptRecords.CommandKind, StringComparison.Ordinal))
                    return new CheckoutReceiptObservation(CheckoutReceiptStatus.Conflict, envelope, null,
                        "Operation identity belongs to a different command.");

                // A checkout parent owns two required children. Validate both before judging request equality.
                var intent = ReadChild(db, TypedCheckoutReceiptRecords.IntentTable, identity, maximumIntentBytes);
                var result = ReadChild(db, TypedCheckoutReceiptRecords.ResultTable, identity, maximumResultBytes);
                if (intent == null || result == null) throw new InvalidDataException("Checkout envelope is missing a durable intent or result.");
                TypedCheckoutReceiptRecords.VerifyCheckoutBodies(envelope, intent, result);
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
            if (aggregateBefore == null || aggregateBefore.Length != AggregateBytes)
                throw new ArgumentException("The typed integrity aggregate must be exactly 32 bytes.", nameof(aggregateBefore));

            // Capture every row and digest before the first SQL mutation. SQL INSERT intentionally has no
            // conflict handler so duplicate keys and integrity keys remain visible to the owner writer.
            TypedStateRecord[] rows = TypedCheckoutReceiptRecords.Capture(request, receiptId, result);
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
                WhereIdentity, maximumBytes, key);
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
