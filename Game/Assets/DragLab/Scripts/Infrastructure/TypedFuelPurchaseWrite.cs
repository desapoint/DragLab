using System;
using System.Security.Cryptography;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal sealed class TypedFuelPurchaseWrite
    {
        internal const string CommandKind = "FuelPurchase";
        internal readonly FuelPurchasePlan Plan;
        internal readonly TypedSaveSlotBinding Binding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner, NextOwner;
        internal readonly TypedStateRecord BeforeEconomy, AfterEconomy, OperationReceipt;

        internal TypedFuelPurchaseWrite(FuelPurchasePlan plan, TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt owner, OwnedCar reviewedCar)
        {
            Plan = plan ?? throw new ArgumentNullException(nameof(plan));
            Binding = binding ?? throw new ArgumentNullException(nameof(binding));
            ExpectedOwner = owner ?? throw new ArgumentNullException(nameof(owner));
            if (!plan.Car.Matches(reviewedCar) || plan.Identity.SaveSlot != binding.SaveSlot ||
                plan.Identity.ResetGeneration != binding.ResetGeneration || owner.Generation != binding.ResetGeneration ||
                owner.CommitId != plan.Versions.ExpectedStorageCommit || owner.LedgerRevision != plan.Versions.ExpectedLedgerRevision ||
                owner.ContentRevision != plan.Versions.ExpectedContentVersion)
                throw new InvalidOperationException("Fuel purchase quote no longer matches the reviewed owner.");
            if (plan.LitresAdded <= 0 || plan.CashBefore < plan.Cost)
                throw new InvalidOperationException("Insufficient cash or no fuel capacity.");

            NextOwner = new SqliteStateOwnerReceipt(checked(owner.CommitId + 1), owner.Generation,
                checked(owner.LedgerRevision + 1), owner.ContentRevision, owner.PhysicsIdentity);
            BeforeEconomy = new SqliteEconomyState(plan.CashBefore, owner.LedgerRevision, plan.LastEconomyUtcTicks).AsStateRecord();
            AfterEconomy = new SqliteEconomyState(plan.CashAfter, NextOwner.LedgerRevision, plan.AcceptedUtcTicks).AsStateRecord();
            var terms = new TypedStateRecord("fuel_purchase_terms", "1", new[]
            {
                TypedStateField.Text("policy_id", plan.PolicyId), TypedStateField.Int64("policy_version", plan.PolicyVersion),
                TypedStateField.Int64("price_bits", BitConverter.DoubleToInt64Bits(plan.PricePerLitre)),
                TypedStateField.Int64("tank_bits", BitConverter.DoubleToInt64Bits(plan.TankCapacityLitres)),
                TypedStateField.Int64("requested_bits", BitConverter.DoubleToInt64Bits(plan.RequestedLitres)),
                TypedStateField.Int64("issued_ticks", plan.IssuedUtcTicks), TypedStateField.Int64("expires_ticks", plan.ExpiresUtcTicks),
                TypedStateField.Int64("fuel_added_bits", BitConverter.DoubleToInt64Bits(plan.LitresAdded)),
                TypedStateField.Int64("fuel_after_bits", BitConverter.DoubleToInt64Bits(plan.AfterFuel.Litres)),
                TypedStateField.Int64("used_after_bits", BitConverter.DoubleToInt64Bits(plan.AfterFuel.CumulativeUsedLitres)),
                TypedStateField.Int64("flow_after_bits", BitConverter.DoubleToInt64Bits(plan.AfterFuel.FlowLitresPerSecond)),
                TypedStateField.Int64("cash_after", plan.CashAfter), TypedStateField.Int64("receipt_count", plan.ReceiptCount),
                plan.OldestReceiptId == null ? TypedStateField.Null("oldest_receipt") : TypedStateField.Text("oldest_receipt", plan.OldestReceiptId)
            });
            var witness = new TypedGarageWriteWitness(null, reviewedCar, plan.CashBefore, plan.LastEconomyUtcTicks);
            byte[] intent = witness.BindIntent("fuel_purchase_review", terms.HashBytes());
            using var sha = SHA256.Create();
            OperationReceipt = TypedCheckoutReceiptRecords.Materialize(TypedCheckoutReceiptRecords.OperationTable, plan.Identity,
                new object[] { plan.Identity.SaveSlot, plan.Identity.ResetGeneration, plan.Identity.OperationId, CommandKind, 1L,
                    TypedStateEncoding.ToLowerHex(intent), TypedStateEncoding.ToLowerHex(sha.ComputeHash(intent)), owner.LedgerRevision,
                    NextOwner.LedgerRevision, owner.CommitId, NextOwner.CommitId, owner.ContentRevision, owner.PhysicsIdentity,
                    plan.AcceptedUtcTicks, plan.Identity.OperationId });
        }

        internal SqliteEconomyReceipt EconomyReceipt(long order)
            => new SqliteEconomyReceipt(Plan.Identity.OperationId, order, PaymentKind.Fuel.ToString(), Plan.Car.CarId,
                NextOwner.LedgerRevision, Plan.AcceptedUtcTicks, Plan.CashBefore, Plan.CashAfter,
                BitConverter.DoubleToInt64Bits(Plan.LitresAdded), BitConverter.DoubleToInt64Bits(0),
                BitConverter.DoubleToInt64Bits(0), Array.Empty<string>(), Array.Empty<string>());
    }
}
