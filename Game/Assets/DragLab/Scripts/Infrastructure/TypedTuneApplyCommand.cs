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
    /// <summary>An accepted tune and paint transition detached from the selected profile.</summary>
    internal sealed class TypedTuneApplyCommand
    {
        internal const string CommandKind = "TuneApply";
        internal readonly TypedSaveSlotBinding ExpectedBinding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner, NextOwner;
        internal readonly PreparedTuneApply Plan;
        internal readonly string OperationId;
        internal readonly IReadOnlyList<CheckoutRowDelta> Rows;
        internal readonly IReadOnlyList<TypedStateRecord> CartBefore;
        internal readonly TypedStateRecord EconomyBefore, EconomyAfter, OperationReceipt;
        internal string CarId => Plan.VehicleInstanceId;

        internal static TypedTuneApplyCommand Prepare(PlayerProfile profile, PreparedTuneApply plan,
            TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, string operationId, long acceptedUtcTicks)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (acceptedUtcTicks <= 0 || acceptedUtcTicks > DateTime.MaxValue.Ticks)
                throw new ArgumentOutOfRangeException(nameof(acceptedUtcTicks));
            if (owner.Generation != binding.ResetGeneration || owner.CommitId != profile.storageCommit ||
                owner.LedgerRevision != profile.revision || profile.SelectedCar?.instanceId != plan.VehicleInstanceId ||
                !plan.MatchesBefore(profile))
                throw new InvalidDataException("The accepted tune no longer matches the selected save, car, or fitted parts.");

            return new TypedTuneApplyCommand(profile, plan, binding, owner, operationId, acceptedUtcTicks);
        }

        TypedTuneApplyCommand(PlayerProfile profile, PreparedTuneApply plan, TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt owner, string operationId, long acceptedUtcTicks)
        {
            Plan = plan;
            ExpectedBinding = binding;
            ExpectedOwner = owner;
            OperationId = operationId;
            NextOwner = new SqliteStateOwnerReceipt(checked(owner.CommitId + 1), owner.Generation,
                checked(owner.LedgerRevision + 1), owner.ContentRevision, owner.PhysicsIdentity);
            Rows = Array.AsReadOnly(new[]
            {
                new CheckoutRowDelta(TypedActiveTuneRecord.Capture(CarId, plan.BeforeTune),
                    TypedActiveTuneRecord.Capture(CarId, plan.AfterTune)),
                new CheckoutRowDelta(TypedCarPaintRecord.Capture(CarId, plan.BeforePaint),
                    TypedCarPaintRecord.Capture(CarId, plan.AfterPaint))
            });
            CartBefore = Array.AsReadOnly(TypedCartHoldRecords.Capture(profile.inventory.cart));
            EconomyBefore = new SqliteEconomyState(profile.cash, owner.LedgerRevision, profile.lastEconomyUtcTicks).AsStateRecord();
            EconomyAfter = new SqliteEconomyState(profile.cash, NextOwner.LedgerRevision, profile.lastEconomyUtcTicks).AsStateRecord();
            OperationReceipt = CreateReceipt(new StateCommandIdentity(binding.SaveSlot, owner.Generation, operationId), acceptedUtcTicks);
            TypedCheckoutReceiptRecords.ReadOperation(OperationReceipt);
        }

        TypedStateRecord CreateReceipt(StateCommandIdentity identity, long acceptedUtcTicks)
        {
            var intent = new List<TypedStateField>
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Text("car_id", CarId),
                TypedStateField.Text("vehicle_id", Plan.VehicleId),
                OptionalText("chassis_id", Plan.ChassisId),
                OptionalText("assembly_id", Plan.InstalledId),
                OptionalText("engine_id", Plan.MountedEngineId),
                OptionalText("garage_job_id", Plan.GarageJobId),
                TypedStateField.Int64("accepted_utc_ticks", acceptedUtcTicks),
                TypedStateField.Int64("storage_commit_before", ExpectedOwner.CommitId),
                TypedStateField.Int64("ledger_revision_before", ExpectedOwner.LedgerRevision),
                TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                TypedStateField.Text("economy_before", EconomyBefore.HashHex()),
                TypedStateField.Text("tune_before", Rows[0].Before.HashHex()),
                TypedStateField.Text("tune_after", Rows[0].After.HashHex()),
                TypedStateField.Text("paint_before", Rows[1].Before.HashHex()),
                TypedStateField.Text("paint_after", Rows[1].After.HashHex())
            };
            for (int i = 0; i < Plan.BindingCount; i++)
            {
                var proof = Plan.BindingAt(i);
                string order = i.ToString("D4", CultureInfo.InvariantCulture);
                var row = new TypedStateRecord("tune_apply_fitted_part", order, new[]
                {
                    TypedStateField.Text("slot", proof.Slot),
                    OptionalText("binding_part_id", proof.BindingPartId),
                    TypedStateField.Int64("has_part", proof.HasPart ? 1 : 0),
                    OptionalText("part_id", proof.PartId),
                    OptionalText("definition_id", proof.DefinitionId),
                    TypedStateField.Int64("location", (long)proof.Location),
                    OptionalText("owner_id", proof.OwnerId),
                    OptionalText("part_slot", proof.PartSlot)
                });
                intent.Add(TypedStateField.Text("binding_" + order, row.HashHex()));
            }
            int cartIndex = 0;
            foreach (var row in CartBefore.OrderBy(row => row.TableName, StringComparer.Ordinal).ThenBy(row => row.RecordKey, StringComparer.Ordinal))
                intent.Add(TypedStateField.Text("hold_" + (cartIndex++).ToString("D4", CultureInfo.InvariantCulture), row.HashHex()));

            var canonical = new TypedStateRecord("tune_apply_intent_v1", TypedCheckoutReceiptRecords.Key(identity), intent);
            byte[] bodyHash = canonical.HashBytes();
            using var sha = SHA256.Create();
            return new TypedStateRecord(TypedCheckoutReceiptRecords.OperationTable, canonical.RecordKey, new[]
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Text("command_kind", CommandKind),
                TypedStateField.Int64("intent_version", 1),
                TypedStateField.Text("intent_hex", TypedStateEncoding.ToLowerHex(bodyHash)),
                TypedStateField.Text("intent_sha256_hex", TypedStateEncoding.ToLowerHex(sha.ComputeHash(bodyHash))),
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

        static TypedStateField OptionalText(string name, string value)
            => value == null ? TypedStateField.Null(name) : TypedStateField.Text(name, value);
    }
}
