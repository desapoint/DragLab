using System;
using System.Security.Cryptography;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    // Both commands debit one bill, transfer resources and issue one receipt.
    // The worker receives only detached values. Each command owns its physical row proof.
    internal abstract class TypedServiceWrite
    {
        internal readonly TypedSaveSlotBinding Binding;
        internal readonly SqliteStateOwnerReceipt ExpectedOwner, NextOwner;
        internal readonly TypedStateRecord BeforeEconomy, AfterEconomy;
        internal TypedStateRecord OperationReceipt { get; private protected set; }
        internal readonly StateCommandIdentity Identity;
        internal readonly CheckoutCarCoreWitness Car;
        internal readonly string OldestReceiptId, InjectionPrefix;
        internal readonly int ReceiptCount;
        internal readonly long AcceptedUtcTicks, ExpiresUtcTicks;

        private protected TypedServiceWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner,
            StateCommandIdentity identity, CheckoutCarCoreWitness car, int cash, int cost, long previousTicks,
            long accepted, long expires, int count, string oldest, string prefix)
        {
            Binding = binding ?? throw new ArgumentNullException(nameof(binding));
            ExpectedOwner = owner ?? throw new ArgumentNullException(nameof(owner));
            if (identity.SaveSlot != binding.SaveSlot || identity.ResetGeneration != binding.ResetGeneration ||
                owner.Generation != binding.ResetGeneration || cost < 0 || cash < cost)
                throw new InvalidOperationException("Service purchase does not match the selected save or available balance.");
            Identity = identity;
            Car = car;
            ReceiptCount = count;
            OldestReceiptId = oldest;
            InjectionPrefix = prefix;
            AcceptedUtcTicks = accepted;
            ExpiresUtcTicks = expires;
            NextOwner = new SqliteStateOwnerReceipt(checked(owner.CommitId + 1), owner.Generation,
                checked(owner.LedgerRevision + 1), owner.ContentRevision, owner.PhysicsIdentity);
            BeforeEconomy = new SqliteEconomyState(cash, owner.LedgerRevision, previousTicks).AsStateRecord();
            AfterEconomy = new SqliteEconomyState(cash - cost, NextOwner.LedgerRevision, accepted).AsStateRecord();
        }

        internal abstract SqliteEconomyReceipt EconomyReceipt(long order);

        private protected TypedStateRecord Receipt(string kind, byte[] intent)
        {
            using var sha = SHA256.Create();
            return TypedCheckoutReceiptRecords.Materialize(TypedCheckoutReceiptRecords.OperationTable, Identity,
                new object[] { Identity.SaveSlot, Identity.ResetGeneration, Identity.OperationId, kind, 1L,
                    TypedStateEncoding.ToLowerHex(intent), TypedStateEncoding.ToLowerHex(sha.ComputeHash(intent)), ExpectedOwner.LedgerRevision,
                    NextOwner.LedgerRevision, ExpectedOwner.CommitId, NextOwner.CommitId, ExpectedOwner.ContentRevision, ExpectedOwner.PhysicsIdentity,
                    AcceptedUtcTicks, Identity.OperationId });
        }
    }

    internal sealed class TypedFuelPurchaseWrite : TypedServiceWrite
    {
        internal const string CommandKind = "FuelPurchase";
        internal readonly FuelPurchasePlan Plan;
        internal TypedFuelPurchaseWrite(FuelPurchasePlan plan, TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt owner, OwnedCar reviewedCar)
            : base(binding, owner, (plan ?? throw new ArgumentNullException(nameof(plan))).Identity, plan.Car,
                plan.CashBefore, plan.Cost, plan.LastEconomyUtcTicks, plan.AcceptedUtcTicks, plan.ExpiresUtcTicks,
                plan.ReceiptCount, plan.OldestReceiptId, "fuel-purchase")
        {
            Plan = plan;
            if (!plan.Car.Matches(reviewedCar) ||
                owner.CommitId != plan.Versions.ExpectedStorageCommit || owner.LedgerRevision != plan.Versions.ExpectedLedgerRevision ||
                owner.ContentRevision != plan.Versions.ExpectedContentVersion)
                throw new InvalidOperationException("Fuel purchase quote no longer matches the reviewed owner.");
            if (plan.LitresAdded <= 0 || plan.CashBefore < plan.Cost)
                throw new InvalidOperationException("Insufficient cash or no fuel capacity.");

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
            OperationReceipt = Receipt(CommandKind, intent);
        }

        internal override SqliteEconomyReceipt EconomyReceipt(long order)
            => new SqliteEconomyReceipt(Plan.Identity.OperationId, order, PaymentKind.Fuel.ToString(), Plan.Car.CarId,
                NextOwner.LedgerRevision, Plan.AcceptedUtcTicks, Plan.CashBefore, Plan.CashAfter,
                BitConverter.DoubleToInt64Bits(Plan.LitresAdded), BitConverter.DoubleToInt64Bits(0),
                BitConverter.DoubleToInt64Bits(0), Array.Empty<string>(), Array.Empty<string>());
    }
}
