using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal sealed class TypedSetupLoadCommand
    {
        internal const string CommandKind = "SetupLoad";
        internal readonly TypedSaveSlotBinding ExpectedBinding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner, NextOwner;
        internal readonly TypedSetupLoadInputs Inputs;
        internal readonly string OperationId;
        internal readonly IReadOnlyList<CheckoutRowDelta> Rows;
        internal readonly IReadOnlyList<string> GeneratedIds;
        internal readonly TypedStateRecord EconomyBefore, EconomyAfter, OperationReceipt;
        internal readonly TypedSetupLoadPublication.PreparedValues Publication;
        internal string CarId => Inputs.CarId;

        // Live selection is only touched on the owner thread. Capture can be
        // separated from the durable preparation when the native route is wired.
        internal static TypedSetupLoadCommand Prepare(PlayerProfile profile, SetupLoadAcceptance acceptance,
            TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, string operationId, long acceptedUtcTicks)
            => Capture(profile, acceptance, binding, owner, operationId, acceptedUtcTicks).Prepare();

        internal static Preparation Capture(PlayerProfile profile, SetupLoadAcceptance acceptance,
            TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, string operationId, long acceptedUtcTicks)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (acceptance == null) throw new ArgumentNullException(nameof(acceptance));
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (acceptedUtcTicks <= 0 || acceptedUtcTicks > DateTime.MaxValue.Ticks)
                throw new ArgumentOutOfRangeException(nameof(acceptedUtcTicks));
            var identity = new StateCommandIdentity(binding.SaveSlot, binding.ResetGeneration, operationId);
            if (Path.GetFileName(binding.CanonicalPath) != "save-" + binding.SaveSlot + ProfileStore.CurrentSaveSuffix ||
                owner.Generation != binding.ResetGeneration || owner.CommitId != profile.storageCommit ||
                owner.LedgerRevision != profile.revision || profile.selectedOwnedVehicleId != acceptance.CarId)
                throw new InvalidDataException("The setup review no longer matches the selected save or car.");

            var staged = acceptance.Stage(profile, out var ids);
            var inputs = new TypedSetupLoadInputs(profile, acceptance, staged);
            return new Preparation(binding, owner, identity, inputs, staged, ids, acceptance.TotalCost, acceptedUtcTicks);
        }

        internal sealed class Preparation
        {
            readonly TypedSaveSlotBinding binding;
            readonly SqliteStateOwnerReceipt owner;
            readonly StateCommandIdentity identity;
            readonly TypedSetupLoadInputs inputs;
            readonly OrderedCartApplyResult staged;
            readonly string[] ids;
            readonly int cost;
            readonly long acceptedUtcTicks;

            internal Preparation(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, StateCommandIdentity identity,
                TypedSetupLoadInputs inputs, OrderedCartApplyResult staged, string[] ids, int cost, long acceptedUtcTicks)
            {
                this.binding = binding;
                this.owner = owner;
                this.identity = identity;
                this.inputs = inputs;
                this.staged = staged;
                this.ids = ids;
                this.cost = cost;
                this.acceptedUtcTicks = acceptedUtcTicks;
            }

            internal TypedSetupLoadCommand Prepare()
            {
                var engine = string.IsNullOrEmpty(inputs.EngineId) ? Array.Empty<string>() : new[] { inputs.EngineId };
                var request = TypedSetupLoadDeltas.Request(staged, ids, inputs.CarId, inputs.AssetIds, engine, inputs.StockOrders);
                var baseline = SqliteStateStore.ReadSetupLoadBaseline(binding, owner, request, inputs);
                var rows = TypedSetupLoadDeltas.Prepare(staged, ids, inputs.CarId, cost, baseline);
                return new TypedSetupLoadCommand(binding, owner, identity, inputs, rows, ids, cost, acceptedUtcTicks, baseline);
            }

            internal bool VerifyOriginalOwner() => SqliteStateStore.VerifySetupLoadOriginalInputs(binding, owner, inputs);
        }

        TypedSetupLoadCommand(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, StateCommandIdentity identity,
            TypedSetupLoadInputs inputs, IReadOnlyList<CheckoutRowDelta> rows,
            string[] ids, int cost, long acceptedUtcTicks, CheckoutDurableBaseline baseline)
        {
            ExpectedBinding = binding;
            ExpectedOwner = owner;
            NextOwner = new SqliteStateOwnerReceipt(checked(owner.CommitId + 1), owner.Generation,
                checked(owner.LedgerRevision + 1), owner.ContentRevision, owner.PhysicsIdentity);
            OperationId = identity.OperationId;
            Inputs = inputs;
            Rows = Array.AsReadOnly(rows.ToArray());
            GeneratedIds = Array.AsReadOnly((string[])ids.Clone());
            EconomyBefore = inputs.Economy;
            var economy = SqliteEconomyState.FromStateRecord(EconomyBefore);
            if (cost < 0 || cost > economy.Cash) throw new InvalidDataException("Invalid setup purchase total.");
            EconomyAfter = new SqliteEconomyState(checked(economy.Cash - cost), NextOwner.LedgerRevision,
                economy.LastEconomyUtcTicks).AsStateRecord();
            OperationReceipt = CreateReceipt(identity, acceptedUtcTicks);
            TypedCheckoutReceiptRecords.ReadOperation(OperationReceipt);
            Publication = TypedSetupLoadPublication.PrepareValues(this, baseline);
        }

        TypedStateRecord CreateReceipt(StateCommandIdentity identity, long acceptedUtcTicks)
        {
            var intent = new List<TypedStateField>
            {
                TypedStateField.Text("car_id", CarId),
                TypedStateField.Text("setup_id", Inputs.SetupId),
                TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                TypedStateField.Int64("revision", ExpectedOwner.LedgerRevision),
                TypedStateField.Int64("commit_id", ExpectedOwner.CommitId),
                TypedStateField.Int64("accepted_utc_ticks", acceptedUtcTicks),
                TypedStateField.Text("economy_before", EconomyBefore.HashHex()),
                TypedStateField.Text("economy_after", EconomyAfter.HashHex())
            };
            Inputs.AddReceiptFields(intent);
            int ordinal = 0;
            foreach (var delta in Rows.OrderBy(row => row.Key.TableName, StringComparer.Ordinal).ThenBy(row => row.Key.RecordKey, StringComparer.Ordinal))
            {
                string position = (ordinal++).ToString("D6", CultureInfo.InvariantCulture);
                intent.Add(delta.Before == null ? TypedStateField.Null("before_" + position) : TypedStateField.Text("before_" + position, delta.Before.HashHex()));
                intent.Add(delta.After == null ? TypedStateField.Null("after_" + position) : TypedStateField.Text("after_" + position, delta.After.HashHex()));
            }
            for (int i = 0; i < GeneratedIds.Count; i++)
                intent.Add(TypedStateField.Text("id_" + i.ToString("D6", CultureInfo.InvariantCulture), GeneratedIds[i]));
            string key = TypedCheckoutReceiptRecords.Key(identity);
            byte[] body = new TypedStateRecord("setup_load_intent_v1", key, intent).HashBytes();
            using var sha = SHA256.Create();
            return new TypedStateRecord(TypedCheckoutReceiptRecords.OperationTable, key, new[]
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Text("command_kind", CommandKind),
                TypedStateField.Int64("intent_version", 1),
                TypedStateField.Text("intent_hex", TypedStateEncoding.ToLowerHex(body)),
                TypedStateField.Text("intent_sha256_hex", TypedStateEncoding.ToLowerHex(sha.ComputeHash(body))),
                TypedStateField.Int64("ledger_revision_before", ExpectedOwner.LedgerRevision),
                TypedStateField.Int64("ledger_revision_after", NextOwner.LedgerRevision),
                TypedStateField.Int64("storage_commit_before", ExpectedOwner.CommitId),
                TypedStateField.Int64("storage_commit_after", NextOwner.CommitId),
                TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                TypedStateField.Int64("committed_utc_ticks", acceptedUtcTicks),
                TypedStateField.Null("domain_receipt_id")
            });
        }
    }
}
