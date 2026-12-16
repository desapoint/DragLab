using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Connects already accepted checkout effects to the durable command.</summary>
    internal static class CheckoutCommandAssembly
    {
        internal static TypedCheckoutWriteCommand Prepare(CheckoutReceiptIntentBody accepted, string operationId,
            ScopedCartPayment payment, CheckoutDurableBaseline baseline, IReadOnlyList<string> acceptedLiveDealerIds)
        {
            if (accepted == null) throw new ArgumentNullException(nameof(accepted));
            if (payment == null) throw new ArgumentNullException(nameof(payment));
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            if (acceptedLiveDealerIds == null) throw new ArgumentNullException(nameof(acceptedLiveDealerIds));
            CheckoutEngineSwap swap = payment.Swap == null ? null : new CheckoutEngineSwap(payment.Swap.EngineId,
                payment.Swap.TargetCarId, payment.Swap.ExpectedOutgoingEngineId, payment.Swap.OutgoingEngineId);
            if ((accepted.Swap == null) != (swap == null) || accepted.Swap != null &&
                (accepted.Swap.EngineId != swap.EngineId || accepted.Swap.TargetCarId != swap.TargetCarId ||
                 accepted.Swap.ExpectedOutgoingEngineId != swap.ExpectedOutgoingEngineId ||
                 accepted.Rows.Count == 0 && swap.OutgoingEngineId != swap.ExpectedOutgoingEngineId))
                throw new InvalidDataException("Prepared-engine swap intent and captured owner proof disagree.");
            var owner = baseline.OwnerReceipt;
            if (payment.CarId != accepted.CarId || payment.CarId != baseline.Request.CarId ||
                payment.IssuedTicks != accepted.IssuedTick || payment.AcceptedTicks < accepted.IssuedTick ||
                payment.AcceptedTicks >= accepted.ExpiresTick || !payment.Rows.RawEquals(accepted.Rows) ||
                payment.Changes.CashBefore == null || payment.Changes.CashAfter == null ||
                (long)payment.Changes.CashBefore.Value - payment.Changes.CashAfter.Value != accepted.NetTotal ||
                payment.LedgerRevision != owner.LedgerRevision || payment.StorageCommit != owner.CommitId)
                throw new InvalidDataException("Accepted quote, scoped checkout and durable owner do not agree.");

            var garageCores = VerifyGarageCoreInputs(payment, baseline);
            var commerce = CheckoutCommerceDeltas.Prepare(payment, baseline, accepted, acceptedLiveDealerIds);
            var rows = CheckoutOwnerDeltas.Prepare(payment, baseline).Concat(commerce.Rows).ToArray();
            var result = new CheckoutReceiptResultBody(accepted.CarId, accepted.QuoteId,
                payment.Changes.CashBefore.Value, payment.Changes.CashAfter.Value,
                owner.LedgerRevision, checked(owner.LedgerRevision + 1),
                owner.CommitId, checked(owner.CommitId + 1), CaptureLines(payment, accepted), commerce.HoldDisposition, swap);
            CheckoutReceiptResultCodec.Validate(result);
            var version = new StateCommandVersionFence(owner.LedgerRevision, owner.CommitId, owner.ContentRevision);
            var identity = new StateCommandIdentity(baseline.Binding.SaveSlot, baseline.Binding.ResetGeneration, operationId);
            var intent = new TypedCheckoutReceiptIntent(identity, version, owner.PhysicsIdentity,
                payment.AcceptedTicks, CheckoutReceiptIntentCodec.Encode(accepted));
            return new TypedCheckoutWriteCommand(baseline.Binding, intent, result, baseline.Economy,
                baseline.ReceiptCount, baseline.OldestReceiptId, baseline.LatestReceiptOrder, rows, commerce.Allocations, garageCores);
        }

        static TypedStateRecord[] VerifyGarageCoreInputs(ScopedCartPayment payment, CheckoutDurableBaseline baseline)
        {
            if (baseline.Find(TypedGarageRecords.CarTable, payment.CarId) == null)
                return Array.Empty<TypedStateRecord>(); // Earlier selected formats have no typed garage cores.

            foreach (var car in payment.CarCores)
            {
                var core = baseline.Find(TypedGarageRecords.CarTable, car.CarId);
                if (core == null || core.ReadText("definition_id") != car.VehicleId ||
                    core.ReadText("chassis_id") != car.ChassisId ||
                    core.Fields().Single(field => field.Name == "garage_job_id").TextValue != car.GarageJobId ||
                    core.ReadInt64("installed_version") != car.InstalledVersion ||
                    core.ReadInt64("fuel_initialized") != (car.FuelInitialized ? 1 : 0) || car.Fuel == null ||
                    core.ReadInt64("fuel_litres_bits") != BitConverter.DoubleToInt64Bits(car.Fuel.Litres) ||
                    core.ReadInt64("fuel_cumulative_used_bits") != BitConverter.DoubleToInt64Bits(car.Fuel.CumulativeUsedLitres) ||
                    core.ReadInt64("fuel_flow_bits") != BitConverter.DoubleToInt64Bits(car.Fuel.FlowLitresPerSecond))
                    throw new InvalidDataException("Checkout car identity, garage assignment or fuel differs from the accepted review.");
            }
            foreach (var engine in payment.Changes.Engines.Where(engine => !engine.Deleted))
            {
                var core = baseline.Find(TypedGarageRecords.EngineTable, payment.ResolveIdentity(engine.InstanceId));
                if (core == null || core.ReadText("definition_id") != engine.VehicleDefinitionId ||
                    core.Fields().Single(field => field.Name == "custom_name").TextValue != engine.CustomName)
                    throw new InvalidDataException("Checkout engine identity differs from the accepted review.");
            }
            return baseline.Rows.Where(row => row.TableName == TypedGarageRecords.CarTable ||
                row.TableName == TypedGarageRecords.EngineTable).ToArray();
        }

        // Call on the fenced owner using only the live and saved hold keys. The
        // resulting presence proof is detached before it enters command assembly.
        internal static IReadOnlyList<string> CaptureHeldDealerPresence(PlayerProfile owner, CheckoutDurableBaseline baseline)
        {
            var held = baseline.Rows.Where(row => row.TableName == TypedCartHoldRecords.LinesTable &&
                row.ReadInt64("action") == (int)CartAction.BuyUsed).Select(row => row.Fields().Single(field => field.Name == "asset_id").TextValue)
                .Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
            if (held.Count == 0) return Array.Empty<string>();
            return Array.AsReadOnly(owner.inventory.dealer.Where(stock => stock != null && held.Contains(stock.Id))
                .Select(stock => stock.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        }

        static CheckoutReceiptLineOutcome[] CaptureLines(ScopedCartPayment payment, CheckoutReceiptIntentBody accepted)
        {
            var effects = payment.Changes.Effects.ToLookup(effect => effect.RowIndex);
            var sales = payment.Sales.ToDictionary(effect => effect.RowIndex);
            var supplies = payment.Supply.ToLookup(effect => effect.RowIndex);
            var displaced = payment.Displacements.ToLookup(effect => effect.RowIndex, effect => effect.Id);
            var result = new CheckoutReceiptLineOutcome[accepted.Rows.Count];
            for (int i = 0; i < result.Length; i++)
            {
                var row = accepted.Rows.GetRow(i);
                var supply = supplies[i];
                int net = effects[i].Sum(effect => effect.PaidAmount ?? 0);
                IEnumerable<string> disposed = Array.Empty<string>();
                if (sales.TryGetValue(i, out var sale))
                {
                    net = checked(-sale.Value);
                    disposed = sale.IncludedIds;
                }
                var acquired = effects[i].Where(effect => effect.Identity.HasValue)
                    .Select(effect => payment.ResolveIdentity(effect.Identity.Value));
                var retained = row.Action == CartAction.Move ? new[] { row.AssetId }.Concat(displaced[i]) : displaced[i];
                result[i] = new CheckoutReceiptLineOutcome(row.Action, net, supply.Sum(effect => effect.Fee),
                    supply.Sum(effect => effect.LocalUnits), supply.Sum(effect => effect.HeldUnits), supply.Sum(effect => effect.ExpressUnits),
                    acquired, disposed, retained.Distinct(StringComparer.Ordinal));
            }
            return result;
        }
    }
}
