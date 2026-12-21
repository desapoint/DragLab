using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    // Owner-thread projection. The worker receives frozen rows, never the live car or catalogue.
    internal sealed class TypedOilChangeWrite : TypedServiceWrite
    {
        internal readonly IReadOnlyList<CheckoutRowDelta> Rows;
        internal readonly TypedMemberPurchase Filter;
        readonly string[] filterCandidates;
        internal string[] FilterCandidates => (string[])filterCandidates.Clone();
        internal readonly int Cost;
        internal readonly double Litres;

        internal static TypedOilChangeWrite Prepare(PlayerProfile profile, OperatingPolicy policy,
            TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, string operationId,
            string carId, long issued, long accepted)
        {
            policy.Validate();
            var identity = new StateCommandIdentity(binding.SaveSlot, binding.ResetGeneration, operationId);
            if (issued <= 0 || issued > accepted || profile.revision != owner.LedgerRevision ||
                profile.storageCommit != owner.CommitId || owner.ContentRevision != MechanicalCatalog.Version ||
                profile.economyReceipts.Count > PaidEconomy.ReceiptLimit ||
                profile.inventory.market.generation != profile.vehicleStock.generation)
                throw new InvalidOperationException("The oil service review is stale.");
            long expires = checked(issued + TimeSpan.FromSeconds(policy.quoteSeconds).Ticks);
            var versions = new StateCommandVersionFence(profile.revision, profile.storageCommit, owner.ContentRevision);
            var request = new FluidRefillRequest(identity, versions, carId, 0, 0, issued, expires);
            var review = FluidRefillPlanner.Capture(profile, policy, request, accepted).ReadSet;
            var car = profile.cars.Single(c => c.instanceId == carId);
            PartInstance Installed(PartCategory category)
            {
                var slot = car.installed.slots.SingleOrDefault(s => FluidRefillPlanner.MatchesSlot(s.slot, category));
                if (slot == null) return null;
                var part = profile.parts.Single(p => p.instanceId == slot.partInstanceId);
                if (part.location != PartLocation.Assembly || part.slot != slot.slot || part.ownerId != car.engineAssemblyId ||
                    profile.catalog.Find(part.definitionId)?.category != category)
                    throw new InvalidOperationException("Invalid fitted oil system.");
                return part;
            }

            var pan = Installed(PartCategory.OilPan);
            var old = Installed(PartCategory.OilFilter);
            // With an empty slot, the existing service rule buys the default filter at the market price.
            var definition = old == null ? ServiceOperations.OilFilter(profile, car) : profile.catalog.Find(old.definitionId);
            using var state = CartApplyWorkingSet.OpenPayment(profile);
            state.SetUsingCartReservation(false);
            var target = state.FindCarState(carId);
            if (old != null)
            {
                // Replace a numeric legacy label on the private candidate only, so the common
                // installation transition displaces the original instead of adding a second filter.
                target.Bindings.Single(b => b.partInstanceId == old.instanceId).slot = nameof(PartCategory.OilFilter);
            }
            if (!state.TryReadPaymentStockSource(definition.id, out var shelf, true))
                throw new InvalidOperationException("Cannot resolve the filter shelf.");
            var aliases = shelf.Ordinal < 0 ? Array.Empty<string>() : profile.inventory.market.parts[shelf.Ordinal].definitions.ToArray();
            int available = state.EffectiveUnreservedPaymentAvailability(definition.id);
            var holds = IndividualMemberInstallation.ActiveHoldWitnesses(profile, definition.id, aliases);
            var filter = PartOperations.BuyPart(state, carId, definition.id, true, -1, 0, out var bill);
            var stock = bill.SupplyDeltas;
            if (stock.Any(delta => delta.IsHold) || bill.Quote.LocalUnits + bill.Quote.ExpressUnits != 1 ||
                state.Cash != profile.cash - bill.Quote.Cost)
                throw new InvalidOperationException("Oil service must buy exactly one unreserved filter.");
            var purchase = TypedMemberPurchase.Capture(new IndividualMemberPurchaseEvidence(definition.id, filter.instanceId,
                1, definition.price, profile.cash, state.Cash, bill.Quote, stock, null, profile.inventory.market.generation,
                profile.vehicleStock.generation, shelf.Ordinal, shelf.Units, shelf.DeliveryPercent, aliases, available, holds, false));
            int cost = PaidEconomy.OilChangeCost(review.OilCapacityLitres, policy, bill.Quote.Cost);
            target.Fluids.oilLitres = review.OilCapacityLitres;
            target.Fluids.oilCondition = 1;

            var before = TypedInventoryMoveWrite.CaptureBindings(carId, car.installed.slots).ToList();
            var after = TypedInventoryMoveWrite.CaptureBindings(carId, target.Bindings.ToArray()).ToList();
            before.Add(TypedFluidStateRecord.FromFluidState("car", carId, car.fluids).AsStateRecord());
            after.Add(TypedFluidStateRecord.FromFluidState("car", carId, target.Fluids).AsStateRecord());
            // A like-for-like service must not project new calibration or clamp a saved adjustment.
            var tune = TypedActiveTuneRecord.Capture(carId, car.tune);
            before.Add(tune);
            after.Add(tune);
            if (pan != null)
            {
                var hardware = TypedPartRecord.CaptureHardware(pan, 0);
                before.Add(hardware);
                after.Add(hardware);
            }
            if (old != null)
            {
                var removed = state.FindPart(CartApplyIdentityRef.Existing(old.instanceId));
                if (removed.location != PartLocation.Inventory || removed.instanceId != old.instanceId)
                    throw new InvalidOperationException("The original filter was not retained.");
                CaptureFilter(before, old);
                CaptureFilter(after, removed);
            }
            CaptureFilter(after, filter);
            var original = before.ToDictionary(row => (row.TableName, row.RecordKey));
            var final = after.ToDictionary(row => (row.TableName, row.RecordKey));
            var rows = new List<CheckoutRowDelta>();
            foreach (var key in original.Keys.Union(final.Keys).OrderBy(k => k.TableName, StringComparer.Ordinal)
                .ThenBy(k => k.RecordKey, StringComparer.Ordinal))
            {
                original.TryGetValue(key, out var prior);
                final.TryGetValue(key, out var next);
                rows.Add(new CheckoutRowDelta(prior, next));
            }
            return new TypedOilChangeWrite(binding, owner, identity, car, review, policy, issued, accepted, expires,
                cost, purchase, rows.AsReadOnly(), PartsMarket.Ledger.SourceCandidateDefinitionIds(profile.catalog, definition, aliases));
        }

        static void CaptureFilter(List<TypedStateRecord> records, PartInstance part)
        {
            if (TypedPartRecord.CaptureMembers(part).Length != 0)
                throw new InvalidOperationException("Unexpected individual members on the oil filter.");
            records.Add(TypedPartRecord.CaptureHardware(part, 0)); // Actual sparse owned_order is resolved inside SQLite.
            records.Add(TypedPartRecord.CaptureCondition(part.instanceId, part.condition));
            records.Add(TypedInventoryMoveWrite.CaptureComponent(part));
        }

        TypedOilChangeWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner, StateCommandIdentity identity,
            OwnedCar car, FluidRefillReadSet review, OperatingPolicy policy, long issued, long accepted, long expires,
            int cost, TypedMemberPurchase purchase, IReadOnlyList<CheckoutRowDelta> rows, string[] candidates)
            : base(binding, owner, identity, new CheckoutCarCoreWitness(car), review.Cash, cost,
                review.LastEconomyUtcTicks, accepted, expires, review.EconomyReceiptCount, review.OldestEconomyReceiptId, "oil-change")
        {
            Filter = purchase;
            filterCandidates = candidates;
            Rows = rows;
            Cost = cost;
            Litres = review.OilCapacityLitres;
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("car_id", Car.CarId),
                TypedStateField.Text("policy_id", policy.id), TypedStateField.Int64("policy_version", policy.version),
                TypedStateField.Int64("issued", issued), TypedStateField.Int64("expires", expires),
                TypedStateField.Int64("price_bits", BitConverter.DoubleToInt64Bits(review.OilPerLitre)),
                TypedStateField.Int64("litres_bits", BitConverter.DoubleToInt64Bits(Litres)),
                TypedStateField.Int64("labour", policy.oilChangeLabour), TypedStateField.Int64("cost", Cost),
                TypedStateField.Int64("receipt_count", ReceiptCount),
                OldestReceiptId == null ? TypedStateField.Null("oldest_receipt") : TypedStateField.Text("oldest_receipt", OldestReceiptId)
            };
            fields.AddRange(Filter.CanonicalFields());
            for (int j = 0; j < candidates.Length; j++)
                fields.Add(TypedStateField.Text("alias_" + j.ToString(CultureInfo.InvariantCulture), candidates[j]));
            for (int index = 0; index < Rows.Count; index++)
            {
                string suffix = index.ToString(CultureInfo.InvariantCulture);
                var row = Rows[index];
                fields.Add(row.Before == null ? TypedStateField.Null("from_" + suffix) : TypedStateField.Blob("from_" + suffix, row.Before.HashBytes()));
                fields.Add(row.After == null ? TypedStateField.Null("to_" + suffix) : TypedStateField.Blob("to_" + suffix, row.After.HashBytes()));
            }
            var witness = new TypedGarageWriteWitness(null, car, review.Cash, review.LastEconomyUtcTicks);
            var terms = new TypedStateRecord("oil_change_terms", "1", fields);
            OperationReceipt = Receipt("OilChange", witness.BindIntent("oil_change_review", terms.HashBytes()));
        }

        internal override SqliteEconomyReceipt EconomyReceipt(long order)
            => new SqliteEconomyReceipt(Identity.OperationId, order, PaymentKind.OilChange.ToString(), Car.CarId,
                NextOwner.LedgerRevision, AcceptedUtcTicks, Filter.CashBefore, Filter.CashBefore - Cost,
                0, BitConverter.DoubleToInt64Bits(Litres), 0, Array.Empty<string>(), Array.Empty<string>());
    }
}
