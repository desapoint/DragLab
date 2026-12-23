#if UNITY_EDITOR
using System;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    public static class Schema8EnginePurchaseChecks
    {
        public static void RunStandalone() =>
            Schema8IsolatedChecks.Run("engines", "ENGINE_PURCHASE", "engines.sqlite3", Verify);

        static bool SameMarket(PlayerProfile a, PlayerProfile b)
        {
            var offers = a.inventory.market.engines;
            var expected = b.inventory.market.engines;
            return offers.Count == expected.Count && offers.Select((o, i) => EnginePurchaseReview.SameOffer(o, expected[i])).All(v => v);
        }

        static void Verify(string path, Action<bool, string> check)
        {
            uint state = 20261222u;
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, state);
            owner.cash = 1000000;
            owner.reputation = 1000;
            string model = owner.SelectedCar.vehicleId;
            var fresh = PartsMarket.CreateEngineOffer(owner, model, false, "test-new", ref state);
            var used = PartsMarket.CreateEngineOffer(owner, model, true, "test-used", ref state);
            fresh.quantity = 2;
            used.engine.slots.Reverse();
            used.parts.SelectMany(p => p.condition.elements).First().id = "m1";
            owner.inventory.market.engines.Insert(0, used);
            owner.inventory.market.engines.Add(fresh);
            var slot = new Schema8GarageSlot(path, owner, check, SameMarket);
            var initial = slot.Current;
            check(SameMarket(initial, slot.Read(true)), "Primary and backup agree on prepared offers after migration");
            EngineOffer Find(PlayerProfile p, string id) => p.inventory.market.engines.Single(o => o.id == id);
            var original = Find(initial, used.id);
            var review = EnginePurchaseReview.Capture(initial, used.id, used.price);
            long now = Math.Max(DateTime.UtcNow.Ticks, initial.lastEconomyUtcTicks + 1);
            bool Refused(Action act)
            {
                try { act(); return false; }
                catch (InvalidOperationException) { return true; }
            }
            bool Unchanged() => initial.cash == owner.cash && initial.parts.Count == owner.parts.Count &&
                initial.engines.Count == owner.engines.Count && initial.economyReceipts.Count == owner.economyReceipts.Count;
            check(Unchanged() && SameMarket(initial, slot.Read()), "Opening the purchase review does not mutate the owner");
            original.quantity = 0;
            check(Refused(() => review.Apply(initial, initial, now)) && Unchanged(), "Withdrawn used offer cannot be purchased");
            original.quantity = 1;
            double oil = original.engine.fluids.oilLitres;
            original.engine.fluids.oilLitres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(oil) - 1);
            check(Refused(() => review.Apply(initial, initial, now)) && Unchanged(), "A single changed oil bit invalidates the review");
            original.engine.fluids.oilLitres = oil;
            var member = original.parts.SelectMany(p => p.condition.elements).First();
            member.id = initial.SelectedCar.chassisId;
            check(Refused(() => EnginePurchaseReview.Capture(initial, used.id, used.price)) && Unchanged(),
                "A member collision with an owned chassis is rejected before payment");
            member.id = "m1";
            var pistons = original.parts.Single(p => p.slot == nameof(PartCategory.Pistons));
            var members = pistons.condition.elements;
            pistons.condition.elements = Array.Empty<EngineElement>();
            check(Refused(() => EnginePurchaseReview.Capture(initial, used.id, used.price)) && Unchanged(),
                "Empty piston set cannot be filled by post-purchase normalization");
            pistons.condition.elements = members.Skip(1).ToArray();
            check(Refused(() => EnginePurchaseReview.Capture(initial, used.id, used.price)) && Unchanged(),
                "Partial piston set cannot be sold as complete");
            pistons.condition.elements = members;
            string name = original.engine.customName;
            original.engine.customName = new string('x', VehicleCollection.NameLimit + 1);
            check(Refused(() => EnginePurchaseReview.Capture(initial, used.id, used.price)) && Unchanged(),
                "A name invalid on a stored engine is refused before purchase");
            original.engine.customName = name;
            var last = original.parts.Last();
            string oldSlot = last.slot;
            last.slot = "wrong";
            check(Refused(() => PartsMarket.BuyEngine(initial, used.id, used.price)) && Unchanged(),
                "A malformed final slot leaves no partial assembly or charge");
            last.slot = oldSlot;
            check(Refused(() => review.Apply(slot.Read(), initial, now)) && Unchanged(), "Reload requires a fresh review");
            check(MechanicsTransactions.Try(initial, initial.catalog, initial.revision,
                p => review.Apply(initial, p, now), p => false, out var retained, out var error) == false &&
                error == "Save failed; operation rolled back." && ReferenceEquals(initial, retained) && Unchanged(),
                "The current transaction adapter reaches persistence and rolls back without mutating the seller / " + error);

            var standalone = slot.Read();
            string direct = PartsMarket.BuyEngine(standalone, used.id, used.price);
            check(standalone.revision == initial.revision + 1 && standalone.economyReceipts.Last().target == direct &&
                PaidEconomy.ValidateState(standalone) == null && MechanicsOwnership.Validate(standalone, standalone.catalog) == null,
                "Standalone purchase leaves a valid owner and paid revision");
            check(MechanicsTransactions.Try(initial, initial.catalog, initial.revision,
                p => review.Apply(initial, p, now), p => true, out var adapted, out error) &&
                adapted.economyReceipts.Last().target == direct && adapted.parts.Any(p => p.ItemIds.Contains("m1")) &&
                original.parts.All(p => adapted.parts.Any(x => ReservedBuildValues.SameStoredPartValues(x, p))) && Unchanged(),
                "Normalized transaction preserves the reviewed used members and leaves the original owner untouched / " + error);

            string Buy(string id, int expected, bool interrupt)
            {
                string acquired = null;
                var before = slot.Current;
                var offer = Find(before, id);
                var accepted = EnginePurchaseReview.Capture(before, id, expected);
                long tick = ++now;
                slot.Commit("Buy " + id, p => acquired = accepted.Apply(before, p, tick), interrupt);
                var current = slot.Current;
                var engine = current.engines.Single(e => e.instanceId == acquired);
                var receipt = current.economyReceipts.Last();
                check(receipt.target == acquired && receipt.operation == "Buy engine" && receipt.utcTicks == tick &&
                    receipt.cashBefore == before.cash && receipt.cashAfter == current.cash && before.cash - current.cash == expected &&
                    current.economyReceipts.Count == before.economyReceipts.Count + 1, id + " debits exactly the reviewed price once");
                check(engine.slots.Select(s => s.slot).SequenceEqual(offer.engine.slots.Select(s => s.slot)) &&
                    ReservedBuildValues.SameFluidValues(engine.fluids, offer.engine.fluids) &&
                    ReservedBuildValues.SameTuneValues(engine.tune, offer.engine.tune) && string.IsNullOrEmpty(engine.parentVehicleId),
                    id + " preserves ordered bindings, exact tune, fluids and garage placement");
                var parts = current.parts.Where(p => p.ownerId == acquired).ToArray();
                if (offer.used)
                    check(current.inventory.market.engines.All(o => o.id != id) && acquired == offer.engine.instanceId &&
                        parts.Length == offer.parts.Count && offer.parts.All(p => parts.Any(x => ReservedBuildValues.SameStoredPartValues(x, p))),
                        "Used seller removed with exact assembly, part and opaque member identities and wear transferred");
                else
                {
                    var previous = before.parts.Concat(offer.parts).SelectMany(p => p.ItemIds).ToHashSet();
                    check(Find(current, id).quantity == Math.Max(0, offer.quantity - 1) && acquired != offer.engine.instanceId &&
                        parts.Length == offer.parts.Count && !parts.SelectMany(p => p.ItemIds).Any(previous.Contains),
                        "New seller retains its template and each assembly receives fresh part and member identities");
                }
                return acquired;
            }

            string donor = Buy(used.id, used.price, true);
            string sale = Buy(fresh.id, fresh.price, true);
            Buy(fresh.id, fresh.price, false);
            check(Refused(() => EnginePurchaseReview.Capture(slot.Current, fresh.id, fresh.price)),
                "An out-of-stock engine cannot be ordered at its old price");
            Buy(fresh.id, fresh.price + (int)Math.Ceiling(fresh.price * .1), false);
            var catalog = initial.catalog;
            var stateBefore = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            var buyer = stateBefore.LoadedProfile;
            buyer.catalog = catalog;
            var binding = new TypedSaveSlotBinding(path, "s10c-engines", stateBefore.Generation);
            var swap = PreparedEngineSwap.Capture(buyer, donor, carId);
            var command = ScopedCheckoutWriteChecks.PrepareCheckoutFixture(stateBefore, binding,
                Array.Empty<PartCartLine>(), "swap-acquired-engine", swap, out _, out _);
            var swapped = SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick);
            check(swapped.Status == TypedCheckoutCommitStatus.Committed, "Scoped acquired-engine swap / " + swapped.Error);
            SqliteStateStore.DrainBackups();
            check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.Replayed,
                "The acquired-engine swap replays once");
            var after = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            var seller = after.LoadedProfile;
            seller.catalog = catalog;
            string outgoing = buyer.SelectedCar.engineAssemblyId;
            check(seller.SelectedCar.engineAssemblyId == donor && seller.engines.Single(e => e.instanceId == donor).parentVehicleId == carId &&
                string.IsNullOrEmpty(seller.engines.Single(e => e.instanceId == outgoing).parentVehicleId) &&
                seller.parts.Single(p => p.ItemIds.Contains("m1")).ownerId == donor && slot.Read(true).SelectedCar.engineAssemblyId == donor,
                "Purchased used engine is mounted in both copies and the outgoing engine survives in storage");

            var keep = seller.engines.Single(e => e.instanceId == sale).slots.Single(s => s.slot == nameof(PartCategory.Pistons));
            string[] keepIds = seller.parts.Single(p => p.instanceId == keep.partInstanceId).ItemIds.ToArray();
            var policy = ValuationPolicy.Defaults();
            long issued = seller.lastEconomyUtcTicks + 2048;
            var quote = InventorySaleQuote.Capture(seller, catalog, policy, ValuationKind.Engine, sale, "builder", issued,
                new[] { keep.partInstanceId }, reservations: ReservedBuildContext.FromCreatedJobs(seller, seller.business?.jobs));
            var transition = InventorySaleTransition.Prepare(seller, catalog, policy, quote, issued + 1);
            var baseline = SqliteStateStore.ReadCheckoutBaseline(binding, after.OwnerReceipt, CheckoutBaselineRequest.FromInventorySale(transition));
            var saleCommand = TypedInventorySaleReceipt.Prepare(transition, baseline, "sell-acquired-engine");
            var sold = SqliteStateStore.CommitInventorySale(saleCommand, () => issued + 1);
            check(sold.Status == TypedCheckoutCommitStatus.Committed, "Scoped sale of a purchased engine / " + sold.Error);
            SqliteStateStore.DrainBackups();
            check(SqliteStateStore.ReconcileInventorySale(saleCommand).Status == TypedCheckoutCommitStatus.Replayed,
                "Replay resolves the paid sale without another credit");
            slot.Reload();
            slot.Commit("Rename after scoped swap and sale", p => AssemblyOperations.Rename(p, outgoing, "Spare"));
            foreach (var p in new[] { slot.Read(), slot.Read(true) })
                check(p.cash == seller.cash + transition.Changes.CashDelta && p.engines.All(e => e.instanceId != sale) &&
                    p.economyReceipts.Count(r => r.id == transition.ReceiptId) == 1 && p.SelectedCar.engineAssemblyId == donor &&
                    p.parts.Single(item => item.instanceId == keep.partInstanceId && item.location == PartLocation.Inventory)
                        .ItemIds.SequenceEqual(keepIds) && SameMarket(p, slot.Current),
                    "Sale preserves acquired piston identities, depleted stock, installed donor and a single payout");
        }
    }
}
#endif
