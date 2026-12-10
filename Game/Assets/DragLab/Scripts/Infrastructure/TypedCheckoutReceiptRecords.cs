using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Immutable accepted checkout command facts and canonical intent bytes.</summary>
    internal sealed class TypedCheckoutReceiptIntent
    {
        internal readonly TypedStateRecord IntentRecord;
        internal readonly StateCommandIdentity Identity;
        internal readonly StateCommandVersionFence Versions;
        internal readonly string PhysicsIdentity;
        internal readonly long AcceptedTick;

        internal TypedCheckoutReceiptIntent(StateCommandIdentity identity, StateCommandVersionFence versions,
            string physicsIdentity, long acceptedTick, byte[] canonicalIntent)
        {
            Identity = identity ?? throw new ArgumentNullException(nameof(identity));
            Versions = versions ?? throw new ArgumentNullException(nameof(versions));
            if (!StateCommandIdentity.ValidToken(physicsIdentity, 192)) throw new ArgumentException("Invalid physics identity.", nameof(physicsIdentity));
            if (acceptedTick <= 0 || acceptedTick > DateTime.MaxValue.Ticks) throw new ArgumentOutOfRangeException(nameof(acceptedTick));
            if (canonicalIntent == null) throw new ArgumentNullException(nameof(canonicalIntent));
            if (canonicalIntent.Length == 0) throw new ArgumentException("Checkout intent bytes are required.", nameof(canonicalIntent));
            PhysicsIdentity = physicsIdentity;
            AcceptedTick = acceptedTick;
            IntentRecord = TypedCheckoutReceiptRecords.Child(TypedCheckoutReceiptRecords.IntentTable, identity, canonicalIntent);
        }
    }

    internal sealed class CheckoutReceiptEnvelope
    {
        internal readonly string CommandKind;
        internal readonly StateCommandVersionFence Versions;
        internal readonly string PhysicsIdentity;
        internal readonly long AcceptedTick;
        internal readonly string ReceiptId;
        internal readonly long LedgerAfter;
        internal readonly long CommitAfter;
        internal readonly string OperationKey;
        internal readonly string IntentHex;
        internal readonly string IntentSha256Hex;

        internal CheckoutReceiptEnvelope(string commandKind, StateCommandVersionFence versions, string physicsIdentity,
            long acceptedTick, string receiptId, long ledgerAfter, long commitAfter, string operationKey, string intentHex, string intentSha256Hex)
        {
            CommandKind = commandKind; Versions = versions; PhysicsIdentity = physicsIdentity;
            AcceptedTick = acceptedTick; ReceiptId = receiptId; LedgerAfter = ledgerAfter; CommitAfter = commitAfter;
            OperationKey = operationKey; IntentHex = intentHex; IntentSha256Hex = intentSha256Hex;
        }
    }

    /// <summary>Canonical storage codecs for durable checkout command receipts.</summary>
    internal static class TypedCheckoutReceiptRecords
    {
        internal const string OperationTable = "operation_receipts";
        internal const string IntentTable = "cart_checkout_intents";
        internal const string ResultTable = "cart_checkout_results";
        internal const string CommandKind = "CartCheckout";
        internal const string PreparedEngineSwapCommandKind = "PreparedEngineSwap";
        const string EnvelopePrefix = "draglab-cart-checkout/v1\0";
        const int EnvelopeBytes = 32;

        internal static string Columns(string table)
        {
            switch (table)
            {
                case OperationTable: return "save_slot,reset_generation,operation_id,command_kind,intent_version,intent_hex,intent_sha256_hex,ledger_revision_before,ledger_revision_after,storage_commit_before,storage_commit_after,content_revision,physics_identity,committed_utc_ticks,domain_receipt_id";
                case IntentTable: case ResultTable: return "save_slot,reset_generation,operation_id,value_version,value_blob";
                default: throw new ArgumentException("Unknown checkout receipt table.", nameof(table));
            }
        }

        internal static string Key(StateCommandIdentity identity)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            return TypedStateEncoding.CompositeKey(TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId));
        }

        internal static TypedStateRecord Materialize(string table, StateCommandIdentity identity, object[] values)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            if (values == null) throw new ArgumentNullException(nameof(values));
            string[] columns = Columns(table).Split(',');
            if (values.Length != columns.Length) throw new InvalidDataException("Checkout SQL row column count is invalid.");
            var fields = new TypedStateField[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                string name = columns[i]; object value = values[i];
                bool text = table == OperationTable ? i == 0 || i == 2 || i == 3 || i == 5 || i == 6 || i == 12 || i == 14 : i == 0 || i == 2;
                bool nullable = table == OperationTable && i == 14;
                bool blob = table != OperationTable && i == 4;
                if (value == null)
                {
                    if (!nullable) throw new InvalidDataException("Unexpected NULL in checkout SQL row: " + name);
                    fields[i] = TypedStateField.Null(name);
                }
                else if (text && value is string str) fields[i] = TypedStateField.Text(name, str);
                else if (blob && value is byte[] bytes) fields[i] = TypedStateField.Blob(name, bytes);
                else if (!text && !blob && value is long number) fields[i] = TypedStateField.Int64(name, number);
                else throw new InvalidDataException("Checkout SQL value has an unexpected storage type: " + name);
            }
            var record = new TypedStateRecord(table, Key(identity), fields);
            VerifyKey(record, identity);
            return record;
        }

        internal static TypedStateRecord[] Capture(TypedCheckoutReceiptIntent intent, string receiptId, byte[] result)
        {
            if (intent == null) throw new ArgumentNullException(nameof(intent));
            if (!StateCommandIdentity.ValidToken(receiptId, 192)) throw new ArgumentException("Checkout receipt ID is invalid.", nameof(receiptId));
            if (result == null || result.Length == 0) throw new ArgumentException("Checkout result bytes are required.", nameof(result));
            return CaptureCore(intent, receiptId, result, CommandKind,
                checked(intent.Versions.ExpectedLedgerRevision + 1));
        }

        internal static TypedStateRecord[] CaptureCanonical(TypedCheckoutReceiptIntent intent, string receiptId,
            CheckoutReceiptResultBody result)
        {
            if (intent == null) throw new ArgumentNullException(nameof(intent));
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!StateCommandIdentity.ValidToken(receiptId, 192)) throw new ArgumentException("Checkout receipt ID is invalid.", nameof(receiptId));
            CheckoutReceiptIntentBody accepted = CheckoutReceiptIntentCodec.Decode(Body(intent.IntentRecord));
            TypedCheckoutReceiptStorage.ValidateCanonicalPair(accepted, result, intent.Versions, intent.AcceptedTick, receiptId);
            return CaptureCore(intent, receiptId, CheckoutReceiptResultCodec.Encode(result), accepted.CommandKind, result.LedgerAfter);
        }

        static TypedStateRecord[] CaptureCore(TypedCheckoutReceiptIntent intent, string receiptId, byte[] result,
            string commandKind, long ledgerAfter)
        {
            StateCommandIdentity id = intent.Identity;
            long commitAfter = checked(intent.Versions.ExpectedStorageCommit + 1);
            TypedStateRecord intentRow = intent.IntentRecord;
            TypedStateRecord resultRow = Child(ResultTable, id, result);
            ReadOnlySpan<byte> intentBody = Body(intentRow);
            ReadOnlySpan<byte> resultBody = Body(resultRow);
            byte[] envelope = CompactEnvelope(intentBody, resultBody);
            string digest = HashHex(envelope);
            var opFields = new[]
            {
                TypedStateField.Text("save_slot", id.SaveSlot), TypedStateField.Int64("reset_generation", id.ResetGeneration),
                TypedStateField.Text("operation_id", id.OperationId), TypedStateField.Text("command_kind", commandKind),
                TypedStateField.Int64("intent_version", 1), TypedStateField.Text("intent_hex", Hex(envelope)),
                TypedStateField.Text("intent_sha256_hex", digest),
                TypedStateField.Int64("ledger_revision_before", intent.Versions.ExpectedLedgerRevision), TypedStateField.Int64("ledger_revision_after", ledgerAfter),
                TypedStateField.Int64("storage_commit_before", intent.Versions.ExpectedStorageCommit), TypedStateField.Int64("storage_commit_after", commitAfter),
                TypedStateField.Int64("content_revision", intent.Versions.ExpectedContentVersion), TypedStateField.Text("physics_identity", intent.PhysicsIdentity),
                TypedStateField.Int64("committed_utc_ticks", intent.AcceptedTick), TypedStateField.Text("domain_receipt_id", receiptId)
            };
            string key = Key(id);
            var operation = new TypedStateRecord(OperationTable, key, opFields);
            return new[] { operation, intentRow, resultRow };
        }

        internal static CheckoutReceiptEnvelope ReadOperation(TypedStateRecord operation)
        {
            try { return ReadOperationCore(operation); }
            catch (InvalidDataException) { throw; }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is IOException || error is OverflowException || error is System.Collections.Generic.KeyNotFoundException)
            { throw new InvalidDataException("Malformed operation receipt evidence.", error); }
        }

        static CheckoutReceiptEnvelope ReadOperationCore(TypedStateRecord operation)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            RequireShape(operation, OperationTable,
                "save_slot", "reset_generation", "operation_id", "command_kind", "intent_version", "intent_hex", "intent_sha256_hex",
                "ledger_revision_before", "ledger_revision_after", "storage_commit_before", "storage_commit_after", "content_revision",
                "physics_identity", "committed_utc_ticks", "domain_receipt_id");
            TypedStateField[] typedFields = operation.Fields();
            for (int i = 0; i < typedFields.Length; i++)
            {
                TypedStateValueKind expected = i == 0 || i == 2 || i == 3 || i == 5 || i == 6 || i == 12
                    ? TypedStateValueKind.Text : TypedStateValueKind.Int64;
                if (i == 14)
                {
                    if (typedFields[i].Kind != TypedStateValueKind.Null && typedFields[i].Kind != TypedStateValueKind.Text)
                        throw new InvalidDataException("Invalid operation receipt domain receipt field type.");
                }
                else if (typedFields[i].Kind != expected) throw new InvalidDataException("Operation receipt field type is invalid: " + typedFields[i].Name);
            }
            StateCommandIdentity identity;
            try { identity = new StateCommandIdentity(operation.ReadText("save_slot"), operation.ReadInt64("reset_generation"), operation.ReadText("operation_id")); }
            catch (Exception error) when (error is ArgumentException || error is OverflowException) { throw new InvalidDataException("Invalid operation receipt identity.", error); }
            VerifyKey(operation, identity);
            string kind = operation.ReadText("command_kind");
            if (!StateCommandIdentity.ValidToken(kind, 64)) throw new InvalidDataException("Invalid operation command kind.");
            long version = operation.ReadInt64("intent_version");
            string compactHex = operation.ReadText("intent_hex");
            string digestHex = operation.ReadText("intent_sha256_hex");
            ValidateHex(compactHex, false, "intent_hex");
            if (compactHex.Length < 2 || compactHex.Length > 4096) throw new InvalidDataException("Operation receipt envelope length is invalid.");
            ValidateDigest(digestHex);
            byte[] compact = FromHex(compactHex);
            if (!string.Equals(HashHex(compact), digestHex, StringComparison.Ordinal)) throw new InvalidDataException("Operation receipt envelope digest does not match.");
            long ledgerBefore = operation.ReadInt64("ledger_revision_before"), ledgerAfter = operation.ReadInt64("ledger_revision_after");
            long commitBefore = operation.ReadInt64("storage_commit_before"), commitAfter = operation.ReadInt64("storage_commit_after");
            long content = operation.ReadInt64("content_revision"), accepted = operation.ReadInt64("committed_utc_ticks");
            string physics = operation.ReadText("physics_identity");
            if (ledgerBefore < 0 || ledgerBefore >= long.MaxValue - 1 ||
                ledgerAfter != ledgerBefore + 1 ||
                commitBefore < 0 || commitBefore >= long.MaxValue - 1 || commitAfter != commitBefore + 1 ||
                content < 0 || content == long.MaxValue || accepted <= 0 || accepted > DateTime.MaxValue.Ticks ||
                !StateCommandIdentity.ValidToken(physics, 192)) throw new InvalidDataException("Invalid operation receipt metadata.");
            TypedStateField receiptField = typedFields[14];
            if (receiptField.Kind != TypedStateValueKind.Null && receiptField.Kind != TypedStateValueKind.Text)
                throw new InvalidDataException("Invalid nullable operation receipt ID.");
            string receiptId = receiptField.Kind == TypedStateValueKind.Null ? null : receiptField.TextValue;
            var versions = new StateCommandVersionFence(ledgerBefore, commitBefore, content);
            if (kind == CommandKind || kind == PreparedEngineSwapCommandKind)
            {
                if (version != 1 || compact.Length != Encoding.UTF8.GetByteCount(EnvelopePrefix) + 2 * EnvelopeBytes ||
                    !StateCommandIdentity.ValidToken(receiptId, 192))
                    throw new InvalidDataException("Invalid checkout operation envelope version or length.");
                byte[] prefix = Encoding.UTF8.GetBytes(EnvelopePrefix);
                for (int i = 0; i < prefix.Length; i++) if (compact[i] != prefix[i]) throw new InvalidDataException("Invalid checkout envelope prefix.");
            }
            else if (version <= 0) throw new InvalidDataException("Invalid foreign operation intent version.");
            return new CheckoutReceiptEnvelope(kind, versions, physics, accepted, receiptId, ledgerAfter, commitAfter,
                operation.RecordKey, compactHex, digestHex);
        }

        internal static ReadOnlySpan<byte> Body(TypedStateRecord child)
        {
            if (child == null) throw new ArgumentNullException(nameof(child));
            if (child.TableName != IntentTable && child.TableName != ResultTable) throw new InvalidDataException("Unexpected checkout child table.");
            RequireShape(child, child.TableName, "save_slot", "reset_generation", "operation_id", "value_version", "value_blob");
            TypedStateField[] fields = child.Fields();
            if (fields[0].Kind != TypedStateValueKind.Text || fields[1].Kind != TypedStateValueKind.Int64 ||
                fields[2].Kind != TypedStateValueKind.Text || fields[3].Kind != TypedStateValueKind.Int64 || fields[4].Kind != TypedStateValueKind.Blob)
                throw new InvalidDataException("Checkout child field types are invalid.");
            if (child.ReadInt64("value_version") != 1) throw new InvalidDataException("Unsupported checkout child version.");
            ReadOnlySpan<byte> body = fields[4].BlobBytes;
            if (body.IsEmpty) throw new InvalidDataException("Checkout child body is empty.");
            return body;
        }

        internal static void VerifyCheckoutBodies(CheckoutReceiptEnvelope envelope, TypedStateRecord intent, TypedStateRecord result)
        {
            if (envelope == null || intent == null || result == null) throw new ArgumentNullException("Checkout envelope and child rows are required.");
            if (envelope.CommandKind != CommandKind)
                throw new InvalidDataException("Operation is not a CartCheckout receipt.");
            VerifyChildKey(intent, IntentTable, envelope.OperationKey); VerifyChildKey(result, ResultTable, envelope.OperationKey);
            VerifyBodyHashes(envelope, intent, result);
        }

        internal static void VerifyCanonicalCheckoutBodies(CheckoutReceiptEnvelope envelope,
            TypedStateRecord intent, TypedStateRecord result)
        {
            if (envelope == null || intent == null || result == null) throw new ArgumentNullException("Checkout envelope and child rows are required.");
            if (envelope.CommandKind != CommandKind && envelope.CommandKind != PreparedEngineSwapCommandKind)
                throw new InvalidDataException("Operation is not a checkout receipt or prepared-engine swap.");
            VerifyChildKey(intent, IntentTable, envelope.OperationKey); VerifyChildKey(result, ResultTable, envelope.OperationKey);
            CheckoutReceiptIntentBody accepted = CheckoutReceiptIntentCodec.Decode(Body(intent));
            CheckoutReceiptResultBody outcome = CheckoutReceiptResultCodec.Decode(Body(result));
            if (accepted.CommandKind != envelope.CommandKind ||
                !((accepted.Swap == null && outcome.Swap == null) ||
                  (accepted.Swap != null && outcome.Swap != null &&
                   accepted.Swap.EngineId == outcome.Swap.EngineId &&
                   accepted.Swap.TargetCarId == outcome.Swap.TargetCarId &&
                   accepted.Swap.ExpectedOutgoingEngineId == outcome.Swap.ExpectedOutgoingEngineId)))
                throw new InvalidDataException("Operation kind or prepared-engine swap proof differs from its bodies.");
            VerifyBodyHashes(envelope, intent, result);
        }

        static void VerifyBodyHashes(CheckoutReceiptEnvelope envelope, TypedStateRecord intent, TypedStateRecord result)
        {
            ReadOnlySpan<byte> intentBody = Body(intent), resultBody = Body(result);
            byte[] intentHash = Sha256(intentBody), resultHash = Sha256(resultBody);
            byte[] expected = CompactEnvelopeHashes(intentHash, resultHash);
            if (!string.Equals(Hex(expected), envelope.IntentHex, StringComparison.Ordinal) || !string.Equals(HashHex(expected), envelope.IntentSha256Hex, StringComparison.Ordinal))
                throw new InvalidDataException("Checkout child bodies do not match both operation receipt SHA bindings.");
        }

        internal static TypedStateRecord Child(string table, StateCommandIdentity id, byte[] body) => new TypedStateRecord(table, Key(id), new[]
        {
            TypedStateField.Text("save_slot", id.SaveSlot), TypedStateField.Int64("reset_generation", id.ResetGeneration),
            TypedStateField.Text("operation_id", id.OperationId), TypedStateField.Int64("value_version", 1), TypedStateField.Blob("value_blob", body)
        });

        static void VerifyChildKey(TypedStateRecord child, string table, string expectedKey)
        {
            if (child.TableName != table) throw new InvalidDataException("Unexpected checkout child family.");
            StateCommandIdentity id;
            try { id = new StateCommandIdentity(child.ReadText("save_slot"), child.ReadInt64("reset_generation"), child.ReadText("operation_id")); }
            catch (Exception error) when (error is ArgumentException || error is OverflowException) { throw new InvalidDataException("Invalid checkout child identity.", error); }
            VerifyKey(child, id);
            if (child.RecordKey != expectedKey) throw new InvalidDataException("Checkout child identity does not match its operation receipt.");
        }

        static void VerifyKey(TypedStateRecord row, StateCommandIdentity id)
        {
            if (row.RecordKey != Key(id) || row.ReadText("save_slot") != id.SaveSlot ||
                row.ReadInt64("reset_generation") != id.ResetGeneration || row.ReadText("operation_id") != id.OperationId)
                throw new InvalidDataException("Checkout receipt key does not match its fields.");
        }

        static void RequireShape(TypedStateRecord row, string table, params string[] names)
        {
            if (row.TableName != table) throw new InvalidDataException("Unexpected checkout receipt table.");
            TypedStateField[] fields = row.Fields();
            if (fields.Length != names.Length) throw new InvalidDataException("Checkout receipt field count is invalid.");
            for (int i = 0; i < names.Length; i++) if (fields[i].Name != names[i]) throw new InvalidDataException("Checkout receipt field order is invalid.");
        }

        static byte[] CompactEnvelope(ReadOnlySpan<byte> intent, ReadOnlySpan<byte> result) => CompactEnvelopeHashes(Sha256(intent), Sha256(result));
        static byte[] CompactEnvelopeHashes(byte[] intentHash, byte[] resultHash)
        {
            byte[] prefix = Encoding.UTF8.GetBytes(EnvelopePrefix);
            var bytes = new byte[prefix.Length + 2 * EnvelopeBytes]; Buffer.BlockCopy(prefix, 0, bytes, 0, prefix.Length);
            Buffer.BlockCopy(intentHash, 0, bytes, prefix.Length, EnvelopeBytes);
            Buffer.BlockCopy(resultHash, 0, bytes, prefix.Length + EnvelopeBytes, EnvelopeBytes);
            return bytes;
        }
        static byte[] Sha256(ReadOnlySpan<byte> data)
        {
            using (var sha = SHA256.Create())
            {
                var digest = new byte[EnvelopeBytes];
                if (!sha.TryComputeHash(data, digest, out int written) || written != EnvelopeBytes)
                    throw new CryptographicException("SHA-256 could not hash the complete checkout body.");
                return digest;
            }
        }
        static byte[] Sha256(byte[] data) { using (var sha = SHA256.Create()) return sha.ComputeHash(data); }
        static string HashHex(byte[] bytes) => Hex(Sha256(bytes));
        static string Hex(byte[] bytes) => TypedStateEncoding.ToLowerHex(bytes);
        static void ValidateDigest(string value) { ValidateHex(value, true, "intent_sha256_hex"); if (value.Length != 64) throw new InvalidDataException("Invalid operation receipt digest length."); }
        static void ValidateHex(string value, bool digest, string name)
        {
            if (value == null || (digest && (value.Length & 1) != 0)) throw new InvalidDataException("Invalid lower-case hexadecimal " + name + ".");
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) throw new InvalidDataException("Invalid lower-case hexadecimal " + name + ".");
        }
        static byte[] FromHex(string value)
        {
            if ((value.Length & 1) != 0) throw new InvalidDataException("Hexadecimal receipt envelope has odd length.");
            var bytes = new byte[value.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((HexDigit(value[i * 2]) << 4) | HexDigit(value[i * 2 + 1]));
            return bytes;
        }
        static int HexDigit(char c) => c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : throw new InvalidDataException("Invalid lower-case hexadecimal receipt data.");
    }
}
