using System;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    /// <summary>Prices and computes a fuel purchase without changing any live owner records.</summary>
    internal sealed class FuelPurchasePlan
    {
        internal readonly StateCommandIdentity Identity;
        internal readonly StateCommandVersionFence Versions;
        internal readonly CheckoutCarCoreWitness Car;
        internal readonly CartApplyFuelSnapshot AfterFuel;
        internal readonly string PolicyId, OldestReceiptId;
        internal readonly int PolicyVersion, CashBefore, Cost, ReceiptCount;
        internal readonly long IssuedUtcTicks, ExpiresUtcTicks, AcceptedUtcTicks, LastEconomyUtcTicks;
        internal readonly double RequestedLitres, LitresAdded, TankCapacityLitres, PricePerLitre;
        internal int CashAfter => checked(CashBefore - Cost);

        FuelPurchasePlan(PlayerProfile profile, OperatingPolicy policy, StateCommandIdentity identity,
            OwnedCar car, FuelSpec tank, double requestedLitres, long issued, long expires, long accepted)
        {
            Identity = identity;
            Versions = new StateCommandVersionFence(profile.revision, profile.storageCommit, MechanicalCatalog.Version);
            Car = new CheckoutCarCoreWitness(car);
            PolicyId = policy.id;
            PolicyVersion = policy.version;
            PricePerLitre = policy.fuelPerLitre;
            TankCapacityLitres = tank.capacityLitres;
            RequestedLitres = requestedLitres;
            IssuedUtcTicks = issued;
            ExpiresUtcTicks = expires;
            AcceptedUtcTicks = accepted;
            CashBefore = profile.cash;
            LastEconomyUtcTicks = profile.lastEconomyUtcTicks;
            ReceiptCount = profile.economyReceipts.Count;
            OldestReceiptId = ReceiptCount > 0 ? profile.economyReceipts[0].id : null;

            var (litres, cost) = PaidEconomy.FuelAmounts(requestedLitres, TankCapacityLitres, Car.Fuel.Litres, PricePerLitre);
            var fuel = new FuelState
            {
                litres = Car.Fuel.Litres,
                cumulativeUsedLitres = Car.Fuel.CumulativeUsedLitres,
                flowLitresPerSecond = Car.Fuel.FlowLitresPerSecond
            };
            LitresAdded = litres == 0 ? 0 : FuelDynamics.Refuel(fuel, tank, litres);
            Cost = cost;
            AfterFuel = new CartApplyFuelSnapshot(fuel);
        }

        internal static FuelPurchasePlan Prepare(PlayerProfile profile, OperatingPolicy policy, StateCommandIdentity identity,
            string carId, double requestedLitres, long issuedUtcTicks, long acceptedUtcTicks)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            policy.Validate();
            PaidEconomy.Guard(profile, acceptedUtcTicks, identity.OperationId);
            if (issuedUtcTicks <= 0 || issuedUtcTicks > acceptedUtcTicks)
                throw new InvalidOperationException("Payment quote stale/expired.");
            long expiry = checked(issuedUtcTicks + TimeSpan.FromSeconds(policy.quoteSeconds).Ticks);
            if (acceptedUtcTicks >= expiry) throw new InvalidOperationException("Payment quote stale/expired.");
            if (profile.economyReceipts.Count > PaidEconomy.ReceiptLimit)
                throw new InvalidOperationException("The payment receipt window is invalid.");

            var car = profile.cars.Find(item => item.instanceId == carId);
            EngineRebuilds.RequireAvailable(car);
            var tank = profile.catalog.Spec(car.vehicleId).fuel;
            if (!car.fuelInitialized || car.fuel == null || car.fuel.Validate(tank) != null)
                throw new InvalidOperationException("Invalid fuel state.");
            return new FuelPurchasePlan(profile, policy, identity, car, tank, requestedLitres,
                issuedUtcTicks, expiry, acceptedUtcTicks);
        }
    }
}
