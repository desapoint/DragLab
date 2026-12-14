using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    internal sealed class PreparedVehiclePurchase
    {
        internal readonly VehiclePurchaseTransfer Transfer;
        internal readonly PreparedVehicleMarketPurchase VehicleMarket;
        internal readonly PreparedStarterPartsMarket StarterParts;
        internal readonly EconomyReceipt Receipt;
        internal readonly string EvictedReceiptId;

        internal PreparedVehiclePurchase(VehiclePurchaseTransfer transfer, PreparedVehicleMarketPurchase vehicleMarket,
            PreparedStarterPartsMarket starterParts, EconomyReceipt receipt, string evictedReceiptId)
        {
            Transfer = transfer;
            VehicleMarket = vehicleMarket;
            StarterParts = starterParts;
            Receipt = receipt;
            EvictedReceiptId = evictedReceiptId;
        }
    }

    internal sealed class PreparedStarterPartsMarket
    {
        internal readonly PartsStockState Market;
        internal readonly IReadOnlyList<DealerStock> Dealer;
        internal readonly bool ClearsReservation;

        internal PreparedStarterPartsMarket(PartsStockState market, List<DealerStock> dealer, bool clearsReservation)
        {
            Market = market;
            Dealer = dealer.AsReadOnly();
            ClearsReservation = clearsReservation;
        }
    }

    internal static class VehiclePurchasePreparation
    {
        // Preparation can be abandoned by disposing the iterator. Nothing is
        // published until the caller has a verified durable purchase receipt.
        internal static IEnumerable<object> PrepareSteps(PlayerProfile owner, VehiclePurchaseAcceptance acceptance,
            OperatingPolicy policy, ValuationPolicy prices, long admittedTicks, string carId, string chassisId,
            string engineId, Action<PreparedVehiclePurchase> complete)
        {
            if (acceptance == null) throw new ArgumentNullException(nameof(acceptance));
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            var transfer = acceptance.AdmitTransfer(owner, policy, prices, admittedTicks, carId, chassisId, engineId);
            int balance = checked(owner.cash - acceptance.Cost);
            var receipt = PaidEconomy.CreateReceipt(acceptance.PaymentId, nameof(PaymentKind.Car), acceptance.ModelId,
                owner.cash, balance, admittedTicks, owner.revision, acceptance.FuelLitres, acceptance.OilLitres,
                acceptance.CoolantLitres);
            int receiptCount = owner.economyReceipts.Count;
            string evictedId = receiptCount == PaidEconomy.ReceiptLimit ? owner.economyReceipts[0].id : null;

            // Normal purchases touch one listing. Only the starter transition
            // needs the fitted components, supply ledger and held used stock.
            var starter = owner.firstPurchasePending ? CaptureStarterSupply(owner, transfer) : null;
            var starterWitness = starter == null ? null : new StarterSupplyWitness(owner, starter);
            if (starter != null)
                foreach (var stage in owner.catalog.CapturePurchaseCatalog(snapshot => starter.catalog = snapshot))
                    yield return stage;
            PreparedVehicleMarketPurchase vehicleMarket = null;
            foreach (var stage in VehicleListings.PreparePurchaseSteps(owner, acceptance.ListingId,
                         starter?.catalog ?? owner.catalog, result => vehicleMarket = result))
                yield return stage;
            PreparedStarterPartsMarket starterParts = null;
            if (starter != null)
            {
                starter.vehicleStock = vehicleMarket.StarterMarket;
                foreach (var stage in PartsMarket.RefreshTypedSteps(starter, starter.catalog))
                    yield return stage;
                bool hadReservation = starter.inventory.cart != null;
                CartReservations.Expire(starter);
                starterParts = new PreparedStarterPartsMarket(starter.inventory.market, starter.inventory.dealer,
                    hadReservation && starter.inventory.cart == null);
            }

            acceptance.Validate(owner, policy, prices, admittedTicks);
            acceptance.RequireAvailableIdentities(owner, transfer);
            if (owner.economyReceipts.Count != receiptCount ||
                evictedId != null && owner.economyReceipts[0].id != evictedId ||
                starterWitness != null && !starterWitness.Matches(owner))
                throw new InvalidOperationException("The economy or market settings changed. Review the listing again.");
            complete(new PreparedVehiclePurchase(transfer, vehicleMarket, starterParts, receipt, evictedId));
        }

        static PlayerProfile CaptureStarterSupply(PlayerProfile owner, VehiclePurchaseTransfer transfer)
        {
            // Reuse the domain generator on only the state its supply decisions
            // read. Loose stock, engines, history and old vehicle offers are absent.
            var supply = new PlayerProfile
            {
                reputation = owner.reputation,
                driving = new DriverSettings { guaranteedFittingParts = owner.driving.guaranteedFittingParts }
            };
            var fittedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var car in owner.cars)
            {
                var projected = new OwnedCar { instanceId = car.instanceId, vehicleId = car.vehicleId, tune = car.tune.Copy() };
                if (car.installed?.slots != null)
                {
                    projected.installed = new InstalledBuild();
                    foreach (var binding in car.installed.slots)
                    {
                        fittedIds.Add(binding.partInstanceId);
                        projected.installed.slots.Add(new SlotBinding { slot = binding.slot, partInstanceId = binding.partInstanceId });
                    }
                }
                supply.cars.Add(projected);
            }
            supply.cars.Add(transfer.Car);
            foreach (var part in owner.parts)
                if (fittedIds.Contains(part.instanceId)) supply.parts.Add(VehicleListingsValidationProof.CopyPart(part));
            supply.parts.AddRange(transfer.Parts);

            var previous = owner.inventory.market;
            if (previous != null)
                supply.inventory.market = new PartsStockState
                {
                    seed = previous.seed,
                    generation = previous.generation,
                    parts = previous.parts.Select(row => new NewPartStock
                    {
                        definitions = new List<string>(row.definitions),
                        units = row.units,
                        initialUnits = row.initialUnits,
                        deliveryPercent = row.deliveryPercent,
                        discovered = row.discovered
                    }).ToList()
                };

            var hold = owner.inventory.cart;
            supply.inventory.cart = hold?.Copy();
            foreach (var stock in RetainedDealer(owner))
            {
                var copy = new DealerStock { paidPrice = stock.paidPrice, isUnit = stock.isUnit };
                if (stock.IsPart) copy.part = VehicleListingsValidationProof.CopyPart(stock.part);
                else copy.unit = new LooseEngineElement
                {
                    definitionId = stock.unit.definitionId,
                    storageId = stock.unit.storageId,
                    unitPrice = stock.unit.unitPrice,
                    element = stock.unit.element.Copy(),
                    tireUnit = stock.unit.tireUnit
                };
                supply.inventory.dealer.Add(copy);
            }
            return supply;
        }

        static IEnumerable<DealerStock> RetainedDealer(PlayerProfile owner)
        {
            if (!CartReservations.Active(owner)) yield break;
            var reservedUsed = new HashSet<string>(owner.inventory.cart.lines.Where(line => line.action == CartAction.BuyUsed)
                .Select(line => line.assetId), StringComparer.Ordinal);
            foreach (var stock in owner.inventory.dealer)
                if (stock.Id != null && reservedUsed.Contains(stock.Id)) yield return stock;
        }

        sealed class StarterSupplyWitness
        {
            readonly int guarantee;
            readonly OwnedCar[] cars;
            readonly Dictionary<string, PartInstance> fitted;
            readonly PartsStockState shelf;
            readonly EngineRebuildCartFacts hold;
            readonly DealerStock[] retained;

            internal StarterSupplyWitness(PlayerProfile owner, PlayerProfile captured)
            {
                guarantee = captured.driving.guaranteedFittingParts;
                cars = captured.cars.Take(owner.cars.Count).ToArray();
                var bindings = cars.Where(car => car.installed != null).SelectMany(car => car.installed.slots);
                var ids = new HashSet<string>(bindings.Select(binding => binding.partInstanceId), StringComparer.Ordinal);
                fitted = captured.parts.Where(part => ids.Contains(part.instanceId))
                    .ToDictionary(part => part.instanceId, StringComparer.Ordinal);
                shelf = captured.inventory.market;
                hold = new EngineRebuildCartFacts(owner);
                retained = captured.inventory.dealer.ToArray();
            }

            internal bool Matches(PlayerProfile owner)
            {
                if (guarantee != owner.driving.guaranteedFittingParts || !hold.Matches(owner) ||
                    !SameShelf(shelf, owner.inventory.market) || cars.Length != owner.cars.Count) return false;
                for (int i = 0; i < cars.Length; i++)
                {
                    var before = cars[i];
                    var live = owner.cars[i];
                    if (before.instanceId != live.instanceId || before.vehicleId != live.vehicleId ||
                        !VehicleListingsValidationProof.SameTune(before.tune, live.tune) ||
                        !SameBindings(before.installed?.slots, live.installed?.slots)) return false;
                }
                int matches = 0;
                foreach (var part in owner.parts)
                {
                    if (!fitted.TryGetValue(part.instanceId, out var expected)) continue;
                    if (!VehicleListingsValidationProof.SamePart(expected, part)) return false;
                    matches++;
                }
                if (matches != fitted.Count) return false;
                int reserved = 0;
                foreach (var row in RetainedDealer(owner))
                    if (reserved >= retained.Length || !SameDealer(retained[reserved++], row)) return false;
                return reserved == retained.Length;
            }

            static bool SameBindings(List<SlotBinding> before, List<SlotBinding> live)
            {
                if (before == null || live == null) return before == live;
                if (before.Count != live.Count) return false;
                for (int i = 0; i < before.Count; i++)
                    if (before[i].slot != live[i].slot || before[i].partInstanceId != live[i].partInstanceId) return false;
                return true;
            }

            static bool SameShelf(PartsStockState before, PartsStockState live)
            {
                if (before == null || live == null) return before == live;
                if (before.seed != live.seed || before.generation != live.generation || before.parts.Count != live.parts.Count)
                    return false;
                for (int i = 0; i < before.parts.Count; i++)
                {
                    var a = before.parts[i];
                    var b = live.parts[i];
                    if (a.units != b.units || a.initialUnits != b.initialUnits || a.deliveryPercent != b.deliveryPercent ||
                        a.discovered != b.discovered || !a.definitions.SequenceEqual(b.definitions, StringComparer.Ordinal)) return false;
                }
                return true;
            }

            static bool SameDealer(DealerStock before, DealerStock live)
                => before.paidPrice == live.paidPrice && before.isUnit == live.isUnit && before.Id == live.Id &&
                    (before.IsPart ? VehicleListingsValidationProof.SamePart(before.part, live.part) :
                        live.IsUnit && before.unit.definitionId == live.unit.definitionId &&
                        before.unit.storageId == live.unit.storageId && before.unit.unitPrice == live.unit.unitPrice &&
                        before.unit.tireUnit == live.unit.tireUnit &&
                        VehicleListingsValidationProof.SameElement(before.unit.element, live.unit.element));
        }
    }
}
