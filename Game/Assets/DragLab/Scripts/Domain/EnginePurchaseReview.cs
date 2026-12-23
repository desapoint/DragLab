using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    // A quote owns one detached seller configuration. Opening the dialog never
    // builds a candidate profile or consumes identities for a hypothetical sale.
    internal sealed class EnginePurchaseReview
    {
        readonly PlayerProfile reviewedOwner;
        readonly MechanicalCatalog catalog;
        readonly EngineOffer seller;
        readonly int position, price, cash, reputation, seed, generation, catalogRevision;
        readonly long revision, commit, paidClock;

        EnginePurchaseReview(PlayerProfile owner, EngineOffer offer, int index, int cost)
        {
            reviewedOwner = owner;
            catalog = owner.catalog;
            catalogRevision = catalog.AuthoringRevision;
            seller = Copy(offer);
            position = index;
            price = cost;
            cash = owner.cash;
            reputation = owner.reputation;
            seed = owner.inventory.market.seed;
            generation = owner.inventory.market.generation;
            revision = owner.revision;
            commit = owner.storageCommit;
            paidClock = owner.lastEconomyUtcTicks;
        }

        static InvalidOperationException Changed() => new InvalidOperationException("Engine offer changed. Review again.");

        internal static EnginePurchaseReview Capture(PlayerProfile owner, string id, int expectedPrice)
        {
            var offers = owner.inventory.market.engines;
            int index = offers.FindIndex(o => o?.id == id);
            if (index < 0) throw Changed();
            var offer = offers[index];
            VerifyStock(owner, offer, expectedPrice);
            return new EnginePurchaseReview(owner, offer, index, expectedPrice);
        }

        static HashSet<string> VerifyStock(PlayerProfile owner, EngineOffer offer, int price)
        {
            if (owner.runCheckpoints.Any(r => !r.settled))
                throw new InvalidOperationException("Close the active run first.");
            var market = owner.inventory.market;
            if (market.version != 2 || market.seed != owner.vehicleStock.seed || market.generation != owner.vehicleStock.generation ||
                offer?.used == true && offer.quantity == 0 || string.IsNullOrWhiteSpace(offer?.engine?.instanceId) ||
                offer.engine.slots == null || offer.engine.slots.Any(s => s == null) || offer.parts == null ||
                offer.parts.Any(p => p?.condition?.elements == null ||
                    !offer.engine.slots.Any(s => s.partInstanceId == p.instanceId && s.slot == p.slot)))
                throw Changed();

            var ids = PartsMarket.ExistingMarketIdentitySet(owner);
            foreach (var car in owner.cars) { ids.Add(car.instanceId); ids.Add(car.chassisId); }
            foreach (var setup in owner.savedSetups) ids.Add(setup.id);
            foreach (var listing in owner.vehicleStock.listings) ids.Add(listing.listingId);
            if (market.engines.Count(o => o?.id == offer.id) != 1) throw Changed();
            foreach (var other in market.engines)
            {
                if (ReferenceEquals(other, offer)) continue;
                ids.Add(other.id);
                ids.Add(other.engine.instanceId);
                foreach (var part in other.parts) ids.UnionWith(part.ItemIds);
            }
            using var reader = CartApplyCatalogReaders.Scoped(owner.catalog);
            string invalid = PartsMarket.ValidatePreparedEngineOffers(new List<EngineOffer> { offer }, reader, ids,
                part => part.ValidateReadOnly());
            if (invalid != null) throw new InvalidOperationException(invalid);
            // Stored assemblies are normalized after the transaction. Never let
            // normalization manufacture a seller's missing physical members.
            string name = offer.engine.customName;
            if (name != null && (name.Length > VehicleCollection.NameLimit || name.Any(char.IsControl)))
                throw new InvalidOperationException("Invalid engine name.");
            var definitions = AssemblyOperations.Definitions(offer.parts, offer.engine.slots);
            var spec = owner.catalog.Resolve(offer.model, definitions, offer.engine.tune.Copy()).spec;
            foreach (var part in offer.parts)
                if (part.condition.elements.Length != EngineElements.Count(spec, reader.FindDefinition(part.definitionId)))
                    throw new InvalidOperationException("Incomplete engine component set.");
            if (PartsMarket.EnginePrice(offer) != price || owner.cash < price ||
                offer.parts.Any(p => owner.reputation < reader.FindDefinition(p.definitionId).reputationRequired))
                throw new InvalidOperationException("Engine unavailable, price changed or insufficient cash/REP.");
            return ids;
        }

        internal static bool SameOffer(EngineOffer x, EngineOffer y)
        {
            if (x == null || y == null || x.id != y.id || x.price != y.price || x.quantity != y.quantity ||
                x.model != y.model || x.used != y.used || x.parts.Count != y.parts?.Count) return false;
            var a = x.engine;
            var b = y.engine;
            if (b == null || a.instanceId != b.instanceId || a.parentVehicleId != b.parentVehicleId ||
                a.vehicleDefinitionId != b.vehicleDefinitionId || a.customName != b.customName ||
                a.storageId != b.storageId || a.slots.Count != b.slots?.Count ||
                !ReservedBuildValues.SameTuneValues(a.tune, b.tune) ||
                !ReservedBuildValues.SameFluidValues(a.fluids, b.fluids)) return false;
            for (int i = 0; i < a.slots.Count; i++)
                if (b.slots[i] == null || a.slots[i].slot != b.slots[i].slot ||
                    a.slots[i].partInstanceId != b.slots[i].partInstanceId) return false;
            for (int i = 0; i < x.parts.Count; i++)
                if (!ReservedBuildValues.SameStoredPartValues(x.parts[i], y.parts[i])) return false;
            return true;
        }

        static EngineOffer Copy(EngineOffer source)
        {
            var e = source.engine;
            return new EngineOffer
            {
                id = source.id, model = source.model, price = source.price, quantity = source.quantity, used = source.used,
                engine = new EngineAssemblyInstance
                {
                    instanceId = e.instanceId, parentVehicleId = e.parentVehicleId, vehicleDefinitionId = e.vehicleDefinitionId,
                    customName = e.customName, storageId = e.storageId, fluids = e.fluids.Copy(), tune = e.tune.Copy(),
                    slots = e.slots.Select(s => new SlotBinding { slot = s.slot, partInstanceId = s.partInstanceId }).ToList()
                },
                parts = source.parts.Select(p => p.Copy()).ToList()
            };
        }

        EngineOffer Find(PlayerProfile owner)
        {
            var market = owner.inventory.market;
            if (owner.revision != revision || owner.storageCommit != commit || owner.cash != cash ||
                owner.reputation != reputation || owner.lastEconomyUtcTicks != paidClock ||
                market.seed != seed || market.generation != generation || position >= market.engines.Count)
                throw Changed();
            var offer = market.engines[position];
            if (offer?.id != seller.id || offer.quantity != seller.quantity || offer.used != seller.used ||
                offer.model != seller.model || offer.price != seller.price || offer.engine?.instanceId != seller.engine.instanceId)
                throw Changed();
            return offer;
        }

        internal string Apply(PlayerProfile live, PlayerProfile candidate, long now)
        {
            // Check the exact reviewed values on the original owner. The current
            // synchronous transaction bridge can normalize nullable strings.
            if (!ReferenceEquals(live, reviewedOwner) || !ReferenceEquals(live.catalog, catalog) ||
                catalog.AuthoringRevision != catalogRevision || !SameOffer(seller, Find(live))) throw Changed();
            var offer = Find(candidate);
            var ids = VerifyStock(candidate, offer, price);
            string payment = MechanicsOwnership.NewId("payment");
            PaidEconomy.Guard(candidate, now, payment);
            if (revision == long.MaxValue) throw Changed();
            var transfer = Copy(seller);
            var engine = transfer.engine;
            if (!seller.used)
            {
                engine.instanceId = MechanicsOwnership.NewId("engine");
                if (!ids.Add(engine.instanceId)) throw Changed();
                var remap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var part in transfer.parts)
                {
                    string id = MechanicsOwnership.NewId("part");
                    remap.Add(part.instanceId, id);
                    part.instanceId = id;
                    part.ownerId = engine.instanceId;
                    for (int i = 0; i < part.condition.elements.Length; i++)
                        part.condition.elements[i].id = id + "/element/" + i;
                    foreach (string identity in part.ItemIds)
                        if (!ids.Add(identity)) throw Changed();
                }
                foreach (var binding in engine.slots) binding.partInstanceId = remap[binding.partInstanceId];
            }

            candidate.parts.AddRange(transfer.parts);
            candidate.engines.Add(engine);
            if (seller.used) candidate.inventory.market.engines.RemoveAt(position);
            else if (offer.quantity > 0) offer.quantity--;
            candidate.cash -= price;
            PaidEconomy.Record(candidate, payment, "Buy engine", engine.instanceId, cash, now);
            return engine.instanceId;
        }
    }
}
