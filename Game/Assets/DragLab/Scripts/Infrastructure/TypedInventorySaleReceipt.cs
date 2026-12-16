using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Authenticated typed receipt assembly for one confirmed loose-part, loose-element, or engine sale.</summary>
    internal sealed class TypedInventorySaleReceipt
    {
        internal const string CommandKind = "InventorySale";
        static readonly HashSet<string> RowTables = new HashSet<string>(StringComparer.Ordinal)
        {
            "owners", "components", "installed_slots", "fluid_states", "part_hardware", "part_conditions",
            "part_members", "loose_part_units", "parts_dealer_listings", "owner_slot_bindings",
            "car_engine_links", "engine_placements", "owner_active_tunes", TypedGarageRecords.CarTable,
            TypedGarageRecords.EngineTable
        };

        internal readonly TypedSaveSlotBinding ExpectedBinding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner;
        internal readonly string OperationId;
        internal readonly InventorySaleTransition Transition;
        internal readonly IReadOnlyList<CheckoutRowDelta> Rows;
        internal readonly SqliteEconomyReceipt EconomyReceipt;
        internal readonly TypedStateRecord EconomyBefore, EconomyAfter;
        internal readonly int ReceiptCount;
        internal readonly string OldestReceiptId;
        internal readonly TypedStateRecord OperationReceipt;
        internal readonly SqliteStateOwnerReceipt NextOwner;
        internal readonly string RetiredEngineShellHash;

        internal static TypedInventorySaleReceipt Prepare(InventorySaleTransition transition,
            CheckoutDurableBaseline baseline, string operationId)
            => new TypedInventorySaleReceipt(baseline, operationId, transition,
                InventorySaleCommandAssembly.PrepareRows(transition, baseline));

        TypedInventorySaleReceipt(CheckoutDurableBaseline baseline, string operationId,
            InventorySaleTransition transition, IReadOnlyList<CheckoutRowDelta> rows)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            ExpectedBinding = baseline.Binding;
            ExpectedOwner = baseline.OwnerReceipt;
            var retiredEngineShellHash = baseline.RetiredEngineShellHash;
            if (transition == null) throw new ArgumentNullException(nameof(transition));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            long economyReceiptOrder = checked(baseline.LatestReceiptOrder + 1);

            if (baseline.Request.CarId != transition.MountedCarId ||
                baseline.Request.RetiredEngineId != transition.RetiredEngineId)
                throw new ArgumentException("Inventory sale baseline belongs to different owners.", nameof(baseline));

            var identity = new StateCommandIdentity(ExpectedBinding.SaveSlot, ExpectedBinding.ResetGeneration, operationId);
            if (ExpectedBinding.ResetGeneration != ExpectedOwner.Generation || transition.OwnerRevision != ExpectedOwner.LedgerRevision ||
                transition.StorageCommit != ExpectedOwner.CommitId)
                throw new ArgumentException("Sale transition does not belong to the expected selected owner.", nameof(transition));
            if (transition.Kind != ValuationKind.LoosePart && transition.Kind != ValuationKind.LooseElement &&
                transition.Kind != ValuationKind.Engine)
                throw new ArgumentException("Inventory sale receipt only supports loose parts, loose elements, and engines.", nameof(transition));
            if (transition.Kind == ValuationKind.Engine)
            {
                bool hasEngineCore = baseline.Find(TypedGarageRecords.EngineTable, transition.RetiredEngineId) != null;
                if (hasEngineCore ? retiredEngineShellHash != null : !IsSha256Hex(retiredEngineShellHash))
                    throw new ArgumentException("Engine sale requires exactly one authenticated retired-engine record.", nameof(baseline));
            }
            else if (retiredEngineShellHash != null)
                throw new ArgumentException("Loose-item sales cannot retire an engine shell row.", nameof(retiredEngineShellHash));
            if (string.IsNullOrWhiteSpace(transition.AssetId) || string.IsNullOrWhiteSpace(transition.ReceiptId) ||
                string.IsNullOrWhiteSpace(transition.BuyerId))
                throw new ArgumentException("Sale identity, quote receipt, and buyer are required.", nameof(transition));
            if (transition.AcceptedUtcTicks <= 0 || transition.AcceptedUtcTicks > DateTime.MaxValue.Ticks ||
                transition.ExpiresUtcTicks < transition.AcceptedUtcTicks)
                throw new ArgumentException("Sale quote clock is invalid.", nameof(transition));
            if (transition.Changes == null || !transition.Changes.Succeeded || !transition.Changes.HasCashDelta ||
                !transition.Changes.CashBefore.HasValue || !transition.Changes.CashAfter.HasValue ||
                transition.Changes.CashAfter.Value < transition.Changes.CashBefore.Value)
                throw new ArgumentException("Sale transition does not contain a successful cash credit.", nameof(transition));

            var copiedRows = new List<CheckoutRowDelta>(rows.Count);
            var keys = new HashSet<(string Table, string Key)>();
            foreach (var delta in rows)
            {
                if (delta == null) throw new ArgumentException("Sale row evidence cannot contain null.", nameof(rows));
                if (!keys.Add((delta.Key.TableName, delta.Key.RecordKey)))
                    throw new ArgumentException("Sale row evidence contains duplicate keys.", nameof(rows));
                if (!RowTables.Contains(delta.Key.TableName))
                    throw new ArgumentException("Sale row evidence contains an unsupported record family: " + delta.Key.TableName, nameof(rows));
                if (delta.Key.TableName == TypedGarageRecords.EngineTable &&
                    (delta.Key.RecordKey != transition.RetiredEngineId || delta.Before == null || delta.After != null))
                    throw new InvalidDataException("An engine sale can only remove the quoted engine core.");
                if (delta.Key.TableName == TypedGarageRecords.CarTable &&
                    (delta.Key.RecordKey != transition.MountedCarId || delta.Before == null || delta.After == null ||
                    delta.Before.HashHex() != delta.After.HashHex()))
                    throw new InvalidDataException("An engine sale must preserve the mounted car core.");
                if (delta.Before != null) Schema4CheckoutTables.ValidateScopedRow(delta.Before);
                if (delta.After != null) Schema4CheckoutTables.ValidateScopedRow(delta.After);
                var saved = baseline.Find(delta.Key.TableName, delta.Key.RecordKey);
                if (saved == null ? delta.Before != null : delta.Before == null || saved.HashHex() != delta.Before.HashHex())
                    throw new InvalidDataException("Sale row differs from its authenticated baseline.");
                copiedRows.Add(delta);
            }
            if (copiedRows.Count == 0) throw new ArgumentException("Sale row evidence is required.", nameof(rows));
            if (transition.RetiredEngineId != null && retiredEngineShellHash == null &&
                (!keys.Contains((TypedGarageRecords.EngineTable, transition.RetiredEngineId)) ||
                transition.MountedCarId != null && !keys.Contains((TypedGarageRecords.CarTable, transition.MountedCarId))))
                throw new InvalidDataException("The sale is missing its authenticated garage core rows.");

            Transition = transition;
            RetiredEngineShellHash = retiredEngineShellHash;
            Rows = copiedRows.AsReadOnly();
            OperationId = identity.OperationId;
            NextOwner = new SqliteStateOwnerReceipt(checked(ExpectedOwner.CommitId + 1), ExpectedOwner.Generation,
                checked(ExpectedOwner.LedgerRevision + 1), ExpectedOwner.ContentRevision, ExpectedOwner.PhysicsIdentity);

            var savedEconomy = SqliteEconomyState.FromStateRecord(baseline.Economy);
            if (savedEconomy.Revision != ExpectedOwner.LedgerRevision ||
                savedEconomy.Cash != transition.Changes.CashBefore.Value ||
                savedEconomy.LastEconomyUtcTicks != transition.OwnerLastEconomyUtcTicks)
                throw new InvalidDataException("Sale quote and durable economy disagree.");
            EconomyBefore = baseline.Economy;
            EconomyAfter = new SqliteEconomyState(transition.Changes.CashAfter.Value,
                NextOwner.LedgerRevision, transition.AcceptedUtcTicks).AsStateRecord();
            ReceiptCount = baseline.ReceiptCount;
            OldestReceiptId = baseline.OldestReceiptId;
            var receipt = transition.CreateEconomyReceipt();
            EconomyReceipt = new SqliteEconomyReceipt(receipt.id, economyReceiptOrder, receipt.operation, receipt.target,
                receipt.revision, receipt.utcTicks, receipt.cashBefore, receipt.cashAfter,
                BitConverter.DoubleToInt64Bits(receipt.fuelAdded), BitConverter.DoubleToInt64Bits(receipt.oilAdded),
                BitConverter.DoubleToInt64Bits(receipt.coolantAdded), receipt.disposed, receipt.retained);
            if (EconomyReceipt.Id != transition.ReceiptId || EconomyReceipt.Operation != "Sell " + transition.Kind ||
                EconomyReceipt.Target != transition.AssetId || EconomyReceipt.Revision != NextOwner.LedgerRevision ||
                EconomyReceipt.UtcTicks != transition.AcceptedUtcTicks ||
                EconomyReceipt.CashBefore != transition.Changes.CashBefore.Value ||
                EconomyReceipt.CashAfter != transition.Changes.CashAfter.Value ||
                !EconomyReceipt.DisposedIds().SequenceEqual(transition.DisposedIds, StringComparer.Ordinal) ||
                !EconomyReceipt.RetainedIds().SequenceEqual(transition.RetainedIds, StringComparer.Ordinal))
                throw new InvalidDataException("Sale economy receipt does not exactly match its accepted transition.");
            using (var sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(CanonicalIntent(identity));
                string intentHex = TypedStateEncoding.ToLowerHex(digest);
                OperationReceipt = new TypedStateRecord(TypedCheckoutReceiptRecords.OperationTable,
                    TypedCheckoutReceiptRecords.Key(identity), new[]
                    {
                        TypedStateField.Text("save_slot", identity.SaveSlot),
                        TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                        TypedStateField.Text("operation_id", identity.OperationId),
                        TypedStateField.Text("command_kind", CommandKind),
                        TypedStateField.Int64("intent_version", 1),
                        TypedStateField.Text("intent_hex", intentHex),
                        TypedStateField.Text("intent_sha256_hex", TypedStateEncoding.ToLowerHex(sha.ComputeHash(digest))),
                        TypedStateField.Int64("ledger_revision_before", ExpectedOwner.LedgerRevision),
                        TypedStateField.Int64("ledger_revision_after", NextOwner.LedgerRevision),
                        TypedStateField.Int64("storage_commit_before", ExpectedOwner.CommitId),
                        TypedStateField.Int64("storage_commit_after", NextOwner.CommitId),
                        TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                        TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                        TypedStateField.Int64("committed_utc_ticks", transition.AcceptedUtcTicks),
                        TypedStateField.Text("domain_receipt_id", transition.ReceiptId)
                    });
            }
        }

        internal bool MatchesOperationReceipt(TypedStateRecord receipt)
            => receipt != null && receipt.TableName == OperationReceipt.TableName &&
                receipt.RecordKey == OperationReceipt.RecordKey && receipt.HashHex() == OperationReceipt.HashHex();

        internal bool MatchesEconomyReceipt(SqliteEconomyReceipt receipt)
            => receipt != null && receipt.AsStateRecord().HashHex() == EconomyReceipt.AsStateRecord().HashHex() &&
                receipt.DisposedIds().SequenceEqual(EconomyReceipt.DisposedIds(), StringComparer.Ordinal) &&
                receipt.RetainedIds().SequenceEqual(EconomyReceipt.RetainedIds(), StringComparer.Ordinal) &&
                receipt.ReceiptOrder == EconomyReceipt.ReceiptOrder;

        byte[] CanonicalIntent(StateCommandIdentity identity)
        {
            var owner = ExpectedOwner;
            var transition = Transition;
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Int64("owner_commit", owner.CommitId),
                TypedStateField.Int64("owner_generation", owner.Generation),
                TypedStateField.Int64("owner_ledger_revision", owner.LedgerRevision),
                TypedStateField.Int64("content_revision", owner.ContentRevision),
                TypedStateField.Text("physics_identity", owner.PhysicsIdentity),
                TypedStateField.Text("sale_kind", transition.Kind.ToString()),
                TypedStateField.Text("asset_id", transition.AssetId),
                TypedStateField.Text("quote_receipt_id", transition.ReceiptId),
                TypedStateField.Text("buyer_id", transition.BuyerId),
                transition.MountedCarId == null ? TypedStateField.Null("mounted_car_id") : TypedStateField.Text("mounted_car_id", transition.MountedCarId),
                TypedStateField.Int64("quote_owner_revision", transition.OwnerRevision),
                TypedStateField.Int64("quote_storage_commit", transition.StorageCommit),
                TypedStateField.Int64("accepted_utc_ticks", transition.AcceptedUtcTicks),
                TypedStateField.Int64("expires_utc_ticks", transition.ExpiresUtcTicks),
                RetiredEngineShellHash != null
                    ? TypedStateField.Text("retired_engine_shell_sha256", RetiredEngineShellHash)
                    : TypedStateField.Null("retired_engine_shell_sha256"),
                TypedStateField.Int64("row_count", Rows.Count),
                TypedStateField.Blob("economy_before", EconomyBefore.CanonicalBytes()),
                TypedStateField.Int64("receipt_count", ReceiptCount),
                OldestReceiptId == null ? TypedStateField.Null("oldest_receipt_id") : TypedStateField.Text("oldest_receipt_id", OldestReceiptId),
                TypedStateField.Blob("economy_receipt", EconomyReceipt.AsStateRecord().CanonicalBytes())
            };
            AddOrderedIds(fields, "disposed", transition.DisposedIds);
            AddOrderedIds(fields, "retained", transition.RetainedIds);

            int index = 0;
            foreach (var delta in Rows.OrderBy(value => value.Key.TableName, StringComparer.Ordinal)
                .ThenBy(value => value.Key.RecordKey, StringComparer.Ordinal))
            {
                string key = TypedStateEncoding.CompositeKey(TypedStateField.Text("table", delta.Key.TableName),
                    TypedStateField.Text("record_key", delta.Key.RecordKey));
                var row = new TypedStateRecord("inventory_sale_intent_row", key, new[]
                {
                    delta.Before == null ? TypedStateField.Null("before") : TypedStateField.Blob("before", delta.Before.CanonicalBytes()),
                    delta.After == null ? TypedStateField.Null("after") : TypedStateField.Blob("after", delta.After.CanonicalBytes())
                });
                fields.Add(TypedStateField.Blob("row_" + index.ToString("D4", CultureInfo.InvariantCulture), row.CanonicalBytes()));
                index++;
            }
            foreach (var item in EconomyReceipt.ItemStateRecords().OrderBy(value => value.RecordKey, StringComparer.Ordinal))
                fields.Add(TypedStateField.Blob("economy_item_" + fields.Count.ToString("D4", CultureInfo.InvariantCulture), item.CanonicalBytes()));
            return new TypedStateRecord("inventory_sale_intent", "v1", fields.ToArray()).CanonicalBytes();
        }

        static bool IsSha256Hex(string value)
        {
            if (value == null || value.Length != 64) return false;
            for (int i = 0; i < value.Length; i++)
                if (!((value[i] >= '0' && value[i] <= '9') || (value[i] >= 'a' && value[i] <= 'f') ||
                    (value[i] >= 'A' && value[i] <= 'F'))) return false;
            return true;
        }

        static void AddOrderedIds(List<TypedStateField> fields, string name, IReadOnlyList<string> ids)
        {
            if (ids == null) throw new InvalidDataException("Sale transition is missing ordered " + name + " identities.");
            fields.Add(TypedStateField.Int64(name + "_count", ids.Count));
            for (int i = 0; i < ids.Count; i++)
                fields.Add(ids[i] == null
                    ? TypedStateField.Null(name + "_" + i.ToString("D4", CultureInfo.InvariantCulture))
                    : TypedStateField.Text(name + "_" + i.ToString("D4", CultureInfo.InvariantCulture), ids[i]));
        }
    }
}
