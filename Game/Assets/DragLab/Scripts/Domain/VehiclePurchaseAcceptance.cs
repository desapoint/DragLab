using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    // A review of one real seller listing. The saved owner is used only to
    // validate admission on its owning thread. The seller data is detached.
    internal sealed class VehiclePurchaseAcceptance
    {
        readonly PlayerProfile reviewedOwner;
        readonly MechanicalCatalog catalog;
        readonly int catalogRevision;
        readonly PartCategory[] engineSlots;
        readonly CartInspectionMemo.DefinitionReads definitions;
        readonly CheckoutValuationPolicySnapshot values;
        readonly PurchaseRules rules;
        readonly VehicleOffer seller;
        readonly (bool Starter, int Version, int Seed, int Generation, int Purchases, int Runs, int Knowledge) market;
        readonly int cash, reputation;
        readonly long paidClock;
        readonly string selectedCar, selectedModel;

        internal string PaymentId { get; }
        internal string ListingId => seller.listingId;
        internal string ModelId => seller.model;
        internal int Cost { get; }
        internal double FuelLitres => seller.fuel.litres;
        internal double OilLitres => seller.fluids.oilLitres;
        internal double CoolantLitres => seller.fluids.coolantLitres;
        internal long Revision { get; }
        internal long StorageCommit { get; }
        internal long IssuedTicks { get; }
        internal long ExpiresTicks { get; }

        VehiclePurchaseAcceptance(PlayerProfile owner, VehicleOffer seller, OperatingPolicy policy,
            ValuationPolicy prices, long issuedTicks, CartInspectionMemo.DefinitionReads definitions, int cost)
        {
            reviewedOwner = owner;
            this.seller = seller;
            this.definitions = definitions;
            catalog = owner.catalog;
            catalogRevision = catalog.AuthoringRevision;
            engineSlots = (PartCategory[])MechanicalCatalog.EngineSlots.Clone();
            values = CheckoutValuationPolicySnapshot.Capture(prices);
            rules = new PurchaseRules(policy);
            market = ReadMarket(owner);
            cash = owner.cash;
            reputation = owner.reputation;
            paidClock = owner.lastEconomyUtcTicks;
            selectedCar = owner.selectedOwnedVehicleId;
            selectedModel = owner.selectedVehicleId;
            Revision = owner.revision;
            StorageCommit = owner.storageCommit;
            PaymentId = MechanicsOwnership.NewId("payment");
            Cost = cost;
            IssuedTicks = issuedTicks;
            ExpiresTicks = checked(issuedTicks + TimeSpan.FromSeconds(policy.quoteSeconds).Ticks);
        }

        internal static VehiclePurchaseAcceptance Capture(PlayerProfile owner, string listingId,
            OperatingPolicy policy, ValuationPolicy prices, long issuedTicks)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            PaidEconomy.Guard(owner, issuedTicks, "");
            string invalid = VehicleListings.ValidateMarketHeader(owner.vehicleStock, owner.firstPurchasePending);
            if (invalid != null) throw new InvalidOperationException(invalid);
            var listing = RequireSeller(owner, listingId);
            if (!VehicleListingsValidationProof.TryCopyOffer(listing, out var seller) || seller.parts.Count == 0)
                throw new InvalidOperationException("The listing has no complete seller configuration.");

            var definitions = new CartInspectionMemo.DefinitionReads();
            using var reader = new CartApplyWorkingSet.ScopedCartCatalogRead(owner.catalog)
                { ObserveDefinition = definitions.Record };
            invalid = VehicleListings.ValidateReadOnlyOffer(seller, reader,
                new HashSet<string>(StringComparer.Ordinal), ConflictingPartIds(owner, seller));
            if (invalid != null) throw new InvalidOperationException(invalid);
            foreach (var part in seller.parts)
                foreach (var member in part.condition.elements ?? Array.Empty<EngineElement>())
                    if (!string.IsNullOrEmpty(member.definitionId)) reader.FindDefinition(member.definitionId);
            int total = PaidEconomy.DealerPrice(owner.catalog, policy, prices, seller, reader);
            if (owner.cash < total) throw new InvalidOperationException("Insufficient cash for this car.");
            if (owner.reputation < seller.reputation) throw new InvalidOperationException("Earn the required reputation first.");
            return new VehiclePurchaseAcceptance(owner, seller, policy, prices, issuedTicks, definitions, total);
        }

        internal void Validate(PlayerProfile owner, OperatingPolicy policy, ValuationPolicy prices, long admittedTicks)
        {
            if (!ReferenceEquals(reviewedOwner, owner) || owner.revision != Revision || owner.storageCommit != StorageCommit ||
                owner.selectedOwnedVehicleId != selectedCar || owner.selectedVehicleId != selectedModel)
                throw new InvalidOperationException("The selected save or car changed. Review the listing again.");
            if (admittedTicks < IssuedTicks || admittedTicks >= ExpiresTicks)
                throw new InvalidOperationException("The purchase quote expired. Review the listing again.");
            PaidEconomy.Guard(owner, admittedTicks, PaymentId);
            if (owner.cash != cash || owner.reputation != reputation || owner.lastEconomyUtcTicks != paidClock ||
                VehicleListings.ValidateMarketHeader(owner.vehicleStock, owner.firstPurchasePending) != null || ReadMarket(owner) != market)
                throw new InvalidOperationException("The balance, reputation or market changed. Review the listing again.");

            var current = RequireSeller(owner, ListingId);
            if (!VehicleListingsValidationProof.SameOffer(seller, current) || ConflictingPartIds(owner, seller).Count != 0)
                throw new InvalidOperationException("The seller configuration changed. Review the listing again.");

            if (!ReferenceEquals(catalog, owner.catalog) || catalogRevision != catalog.AuthoringRevision ||
                !engineSlots.SequenceEqual(MechanicalCatalog.EngineSlots) || policy == null)
                throw new InvalidOperationException("The catalogue or pricing changed. Review the listing again.");
            policy.Validate();
            using var reader = CartApplyCatalogReaders.Scoped(catalog);
            if (!rules.Matches(policy) || !values.Matches(prices) || !definitions.Matches(reader))
                throw new InvalidOperationException("The catalogue or pricing changed. Review the listing again.");
        }

        internal VehiclePurchaseTransfer AdmitTransfer(PlayerProfile owner, OperatingPolicy policy, ValuationPolicy prices,
            long admittedTicks, string carId, string chassisId, string engineId)
        {
            Validate(owner, policy, prices, admittedTicks);
            using var reader = new CartApplyWorkingSet.ScopedCartCatalogRead(catalog);
            reader.ObserveDefinition = (id, definition) =>
            {
                if (!definitions.ContainsExact(id, definition))
                    throw new InvalidOperationException("The catalogue changed. Review the listing again.");
            };
            var transfer = VehiclePurchaseTransfer.Prepare(reader, seller, carId, chassisId, engineId);
            RequireAvailableIdentities(owner, transfer);
            return transfer;
        }

        internal void RequireAvailableIdentities(PlayerProfile owner, VehiclePurchaseTransfer transfer)
        {
            var proposed = new HashSet<string>(StringComparer.Ordinal)
                { transfer.Car.instanceId, transfer.Car.chassisId, transfer.Engine.instanceId };
            foreach (var part in transfer.Parts) proposed.UnionWith(part.ItemIds);

            bool Conflicts(PartInstance part)
            {
                if (part == null) return false;
                if (proposed.Contains(part.instanceId)) return true;
                foreach (var member in part.condition?.elements ?? Array.Empty<EngineElement>())
                    if (proposed.Contains(member?.id)) return true;
                return false;
            }

            bool HasCollision()
            {
                if (owner.cars.Any(car => proposed.Contains(car.instanceId) || proposed.Contains(car.chassisId)) ||
                    owner.engines.Any(engine => proposed.Contains(engine.instanceId)) ||
                    owner.savedSetups.Any(setup => proposed.Contains(setup.id)) ||
                    owner.looseEngineElements.Any(unit => proposed.Contains(unit.element?.id)) || owner.parts.Any(Conflicts))
                    return true;
                foreach (var stock in owner.inventory.dealer)
                    if (stock.IsPart ? Conflicts(stock.part) : proposed.Contains(stock.Id)) return true;
                foreach (var listing in owner.vehicleStock.listings)
                    if (listing.listingId != ListingId && listing.parts.Any(Conflicts)) return true;
                foreach (var offer in owner.inventory.market.engines)
                    if (proposed.Contains(offer.id) || proposed.Contains(offer.engine?.instanceId) || offer.parts.Any(Conflicts))
                        return true;
                return false;
            }

            if (HasCollision()) throw new InvalidOperationException("A seller asset identity is already in use. Review the listing again.");
        }

        static VehicleOffer RequireSeller(PlayerProfile owner, string listingId)
        {
            if (string.IsNullOrEmpty(listingId)) throw new InvalidOperationException("Select a current dealership listing.");
            VehicleOffer found = null;
            foreach (var listing in owner.vehicleStock.listings)
            {
                if (listing?.listingId != listingId) continue;
                if (found != null) throw new InvalidOperationException("This dealership listing has duplicate identities.");
                found = listing;
            }
            return found ?? throw new InvalidOperationException("This dealership listing has been sold or changed.");
        }

        static HashSet<string> ConflictingPartIds(PlayerProfile owner, VehicleOffer offer)
        {
            var sellerIds = new HashSet<string>(offer.parts.Select(part => part.instanceId), StringComparer.Ordinal);
            var conflicts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in owner.parts)
                if (sellerIds.Contains(part.instanceId)) conflicts.Add(part.instanceId);
            foreach (var other in owner.vehicleStock.listings)
            {
                if (other == null || other.listingId == offer.listingId || other.parts == null) continue;
                foreach (var part in other.parts)
                    if (part != null && sellerIds.Contains(part.instanceId)) conflicts.Add(part.instanceId);
            }
            return conflicts;
        }

        static (bool Starter, int Version, int Seed, int Generation, int Purchases, int Runs, int Knowledge)
            ReadMarket(PlayerProfile owner)
        {
            var stock = owner.vehicleStock;
            return (owner.firstPurchasePending, stock.version, stock.seed, stock.generation,
                stock.purchases, stock.completedRuns, stock.knowledgeRevision);
        }

        readonly struct PurchaseRules
        {
            readonly string id;
            readonly int version, quoteSeconds;
            readonly double fuel, oil, coolant, spread, newPremium;

            internal PurchaseRules(OperatingPolicy policy)
            {
                id = policy.id;
                version = policy.version;
                quoteSeconds = policy.quoteSeconds;
                fuel = policy.fuelPerLitre;
                oil = policy.oilPerLitre;
                coolant = policy.coolantPerLitre;
                spread = policy.dealerSpread;
                newPremium = policy.newVehiclePremium;
            }

            internal bool Matches(OperatingPolicy policy) => id == policy.id && version == policy.version &&
                quoteSeconds == policy.quoteSeconds && fuel == policy.fuelPerLitre && oil == policy.oilPerLitre &&
                coolant == policy.coolantPerLitre && spread == policy.dealerSpread && newPremium == policy.newVehiclePremium;
        }
    }
}
