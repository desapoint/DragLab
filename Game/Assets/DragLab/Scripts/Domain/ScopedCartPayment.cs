using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    internal sealed class CheckoutCarCoreWitness
    {
        internal readonly string CarId, VehicleId, ChassisId, GarageJobId, EngineId;
        internal readonly int InstalledVersion;
        internal readonly bool FuelInitialized;
        internal readonly CartApplyFuelSnapshot Fuel;

        internal CheckoutCarCoreWitness(OwnedCar car)
        {
            CarId = car.instanceId;
            VehicleId = car.vehicleId;
            ChassisId = car.chassisId;
            GarageJobId = car.garageJobId;
            EngineId = car.engineAssemblyId;
            InstalledVersion = car.installed?.version ?? 0;
            FuelInitialized = car.fuelInitialized;
            Fuel = car.fuel == null ? null : new CartApplyFuelSnapshot(car.fuel);
        }

        internal bool Matches(OwnedCar car)
            => car != null && CarId == car.instanceId && VehicleId == car.vehicleId && ChassisId == car.chassisId &&
                GarageJobId == car.garageJobId && EngineId == car.engineAssemblyId &&
                InstalledVersion == (car.installed?.version ?? 0) && FuelInitialized == car.fuelInitialized &&
                (Fuel == null ? car.fuel == null : car.fuel != null &&
                    BitConverter.DoubleToInt64Bits(Fuel.Litres) == BitConverter.DoubleToInt64Bits(car.fuel.litres) &&
                    BitConverter.DoubleToInt64Bits(Fuel.CumulativeUsedLitres) == BitConverter.DoubleToInt64Bits(car.fuel.cumulativeUsedLitres) &&
                    BitConverter.DoubleToInt64Bits(Fuel.FlowLitresPerSecond) == BitConverter.DoubleToInt64Bits(car.fuel.flowLitresPerSecond));
    }

    internal readonly struct CartPayableSupplyEffect
    {
        internal readonly int RowIndex, QuantityOrdinal, StockSourceOrdinal;
        internal readonly int LocalUnits, HeldUnits, CurrentGenerationHeldUnits, ExpressUnits, Fee;
        internal readonly string StockAliasId;
        internal readonly int SourceShelfUnits, SourceInitialUnits, SourceDeliveryPercent, SourceMarketGeneration;

        internal CartPayableSupplyEffect(CartApplyRowEffect effect, int stockSourceOrdinal, int held, int currentHeld,
            string stockAliasId, NewPartStock source, int sourceMarketGeneration)
        {
            RowIndex = effect.RowIndex;
            QuantityOrdinal = effect.QuantityOrdinal;
            StockSourceOrdinal = stockSourceOrdinal;
            StockAliasId = stockAliasId;
            SourceShelfUnits = source?.units ?? 0;
            SourceInitialUnits = source?.initialUnits ?? 0;
            SourceDeliveryPercent = source?.deliveryPercent ?? 10;
            SourceMarketGeneration = sourceMarketGeneration;
            LocalUnits = checked(effect.Quote.LocalUnits - held);
            HeldUnits = held;
            CurrentGenerationHeldUnits = currentHeld;
            ExpressUnits = effect.Quote.ExpressUnits;
            Fee = effect.Quote.Fee;
        }
    }

    /// <summary>Owned result of applying an accepted total on the profile owner thread.</summary>
    internal sealed class ScopedCartPayment
    {
        readonly string[] finalIds;
        readonly CartReservationState holdBefore;
        internal readonly OrderedCartApplyResult Changes;
        internal readonly string CarId;
        internal readonly CartRowsSnapshot Rows;
        internal readonly long IssuedTicks, AcceptedTicks, LedgerRevision, StorageCommit;
        internal readonly IReadOnlyList<CartPayableSaleEffect> Sales;
        internal readonly IReadOnlyList<CartPayableSupplyEffect> Supply;
        internal readonly IReadOnlyList<(int RowIndex, string Id)> Displacements;
        internal readonly IReadOnlyList<CheckoutCarCoreWitness> CarCores;
        internal readonly bool ReleasesHold;
        internal readonly PreparedEngineSwapResult Swap;

        ScopedCartPayment(PlayerProfile owner, string carId, CartRowsSnapshot rows, long issuedTicks, long acceptedTicks,
            OrderedCartApplyResult changes, CartPayableSaleEffect[] sales, bool releasesHold,
            string[] finalIds, CartPayableSupplyEffect[] supply, (int RowIndex, string Id)[] displacements,
            PreparedEngineSwapResult swap)
        {
            Changes = changes;
            CarId = carId;
            Rows = rows;
            IssuedTicks = issuedTicks;
            AcceptedTicks = acceptedTicks;
            LedgerRevision = owner.revision;
            StorageCommit = owner.storageCommit;
            Sales = Array.AsReadOnly(sales);
            Supply = Array.AsReadOnly(supply);
            Displacements = Array.AsReadOnly(displacements);
            ReleasesHold = releasesHold;
            Swap = swap;
            this.finalIds = finalIds;
            holdBefore = owner.inventory.cart?.Copy();
            var carIds = changes.Cars.Where(car => !car.Deleted).Select(car => ResolveIdentity(car.InstanceId))
                .Append(carId).Distinct(StringComparer.Ordinal);
            CarCores = Array.AsReadOnly(carIds.Select(id => owner.cars.Find(car => car.instanceId == id))
                .Where(car => car != null).Select(car => new CheckoutCarCoreWitness(car)).ToArray());
        }

        internal string ResolveIdentity(CartApplyIdentityRef identity)
            => identity.IsVirtual ? finalIds[identity.TokenOrdinal] : identity.ExistingId;

        internal CartReservationState CopyHoldBefore() => holdBefore?.Copy();

        // The caller owns the cart quote and must provide the settled Total for these exact rows.
        // Payable sale expiry, reservations and included assets are validated separately from that Total.
        // This function never publishes or writes to the borrowed owner.
        internal static ScopedCartPayment Apply(PlayerProfile owner, string carId, CartQueryInput input,
            CartQueryTotalResult validatedTotal, ValuationPolicy policy, long issuedTicks, long acceptedTicks,
            ICartCatalogRead borrowedCatalog = null, ScopedMarketReadSet.CheckoutAliasRead checkoutAliases = null,
            PreparedEngineSwap swap = null)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (input == null || input.SourceWasNull || input.HasCaptureError || input.Count > 100 ||
                (input.Count < 1 && swap == null))
                throw new ArgumentException("Checkout requires 1–100 accepted cart lines.", nameof(input));
            if (validatedTotal == null || !validatedTotal.Success || !validatedTotal.HasTotal)
                throw new ArgumentException("Checkout requires a validated payable total.", nameof(validatedTotal));
            if (input.Count == 0 && validatedTotal.Total != 0)
                throw new ArgumentException("An empty cart can only accompany a zero-total prepared engine swap.", nameof(validatedTotal));
            swap?.VerifyOwner(owner);
            policy = policy ?? ValuationPolicy.Defaults();
            using var state = CartApplyWorkingSet.OpenPayment(owner, borrowedCatalog, checkoutAliases);
            int cashBefore = state.Cash;
            if (cashBefore < validatedTotal.Total)
                throw new InvalidOperationException("Insufficient cash or changed prices; nothing purchased.");

            var rows = input.ToOwnedLines();
            var saleRows = validatedTotal.SaleRows ?? Array.Empty<CartQuerySaleRow>();
            int nextSale = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                bool isUnit = row?.action == CartAction.SellUnit;
                if (!isUnit && row?.action != CartAction.SellPart) continue;
                if (nextSale >= saleRows.Length || saleRows[nextSale].RowIndex != i || saleRows[nextSale].IsUnit != isUnit ||
                    saleRows[nextSale].RawAssetId != row.assetId || saleRows[nextSale].Action != row.action)
                    throw new InvalidOperationException("Accepted sale rows do not match the cart.");
                nextSale++;
            }
            if (nextSale != saleRows.Length) throw new InvalidOperationException("Accepted sale rows do not match the cart.");

            bool releasesHold = input.Count > 0 && CartReservations.SameCart(owner, carId, input);
            var saleEffects = CartPayableSales.Apply(owner, state, saleRows, policy, issuedTicks, acceptedTicks);
            state.SetUsingCartReservation(releasesHold && CartReservations.Active(owner));
            OrderedCartApplyTransition.ApplyRows(state, carId, rows, false, policy);
            state.SetUsingCartReservation(false);
            if (releasesHold) state.ClearCartReservationForBrowser();
            if (state.Cash != checked(cashBefore - validatedTotal.Total))
                throw new InvalidOperationException("Cart price and actual operations differ.");

            InitializeNewPartHardware(state);
            PreparedEngineSwapResult swapResult = null;
            if (swap != null)
                swapResult = swap.Apply(state);
            var changes = state.CaptureChanges();
            return new ScopedCartPayment(owner, carId, CartRowsSnapshot.Capture(rows), issuedTicks, acceptedTicks,
                changes, saleEffects, releasesHold, state.CapturePayableIds(), CaptureSupply(owner, state, changes.Effects),
                state.CapturePayableDisplacements(), swapResult);
        }

        static void InitializeNewPartHardware(CartApplyWorkingSet state)
        {
            foreach (var effect in state.Effects)
            {
                if (effect.Branch != CartApplyBranch.NewSet) continue;
                var hardware = state.FindPart(effect.Identity.Value);
                var definition = state.Catalog.FindDefinition(effect.DefinitionId);
                InitializePurchasedHardware(state, hardware, definition, effect.RowIndex, effect.QuantityOrdinal);
            }
        }

        internal static void InitializePurchasedHardware(CartApplyWorkingSet state, PartInstance hardware,
            PartDefinition definition, int row, int quantityOrdinal)
        {
            ClutchHardware.Ensure(definition, hardware.condition);
            if (definition.category == PartCategory.Tires)
            {
                TireDynamics.Ensure(hardware.condition);
                var tires = hardware.condition.tires;
                for (int i = 0; i < tires.Length; i++)
                    if (string.IsNullOrWhiteSpace(tires[i].id))
                        tires[i].id = state.Identities.Allocate("tire", row, quantityOrdinal, "part/elements/" + i).DomainFieldValue;
            }
            if (definition.category == PartCategory.Wheels)
            {
                bool hasMembers = hardware.condition.elements?.Length > 0;
                WheelFitments.Ensure(hardware);
                if (!hasMembers)
                    for (int i = 0; i < hardware.condition.elements.Length; i++)
                        state.RecordPayableDerivedIdentity(hardware.condition.elements[i].id, "element",
                            row, quantityOrdinal, "part/elements/" + i);
            }
        }

        static CartPayableSupplyEffect[] CaptureSupply(PlayerProfile owner, CartApplyWorkingSet workspace, CartApplyRowEffect[] effects)
        {
            var result = new List<CartPayableSupplyEffect>();
            var sources = new Dictionary<string, (int Ordinal, string Alias)>(StringComparer.Ordinal);
            foreach (var effect in effects)
            {
                if (effect.Quote == null) continue;
                int stockOrdinal = -1, held = 0, currentHeld = 0, stockDebit = 0;
                foreach (var change in effect.SupplyDeltas)
                {
                    int ordinal = change.Positions.Single();
                    int units = checked(change.Before - change.After);
                    if (change.IsHold)
                    {
                        held = checked(held + units);
                        if (owner.inventory.cart.supply[ordinal].generation == owner.inventory.market.generation)
                            currentHeld = checked(currentHeld + units);
                    }
                    else
                    {
                        if (stockOrdinal >= 0)
                            throw new InvalidOperationException("A new purchase must debit one current stock product.");
                        stockDebit = units;
                        stockOrdinal = ordinal;
                    }
                }
                // A supported sparse shelf can consume a hold without a resolved
                // current stock row. Only report held units that debited that row.
                if (stockOrdinal < 0) currentHeld = 0;
                if (!sources.TryGetValue(effect.DefinitionId, out var witness))
                {
                    if (!workspace.TryReadPaymentStockSource(effect.DefinitionId, out var shelf))
                        throw new InvalidOperationException("Checkout cannot witness the current product shelf.");
                    witness = (shelf.Ordinal, shelf.Ordinal < 0 ? null : FindStockAlias(workspace.Catalog,
                        owner.inventory.market.parts[shelf.Ordinal], effect.DefinitionId));
                    sources.Add(effect.DefinitionId, witness);
                }
                if (stockOrdinal >= 0 && stockOrdinal != witness.Ordinal)
                    throw new InvalidOperationException("Checkout stock debit disagrees with its live shelf source.");
                var line = new CartPayableSupplyEffect(effect, witness.Ordinal, held, currentHeld,
                    witness.Alias, witness.Ordinal < 0 ? null : owner.inventory.market.parts[witness.Ordinal],
                    owner.inventory.market.generation);
                if (line.LocalUnits < 0 || stockDebit != checked(line.LocalUnits + currentHeld))
                    throw new InvalidOperationException("Recorded stock and reservation consumption disagree with the payable line.");
                result.Add(line);
            }
            return result.ToArray();
        }

        static string FindStockAlias(ICartCatalogRead catalog, NewPartStock source, string definitionId)
        {
            if (source.definitions.Contains(definitionId)) return definitionId;
            var product = PartProductValue.Capture(catalog.FindDefinition(definitionId));
            foreach (string id in source.definitions)
            {
                var definition = catalog.FindDefinition(id);
                if (definition == null) continue;
                if (!product.TryProductEquivalent(PartProductValue.Capture(definition), out bool equivalent))
                    throw new InvalidOperationException("Unsupported product value in payable stock lookup.");
                if (equivalent) return id;
            }
            throw new InvalidOperationException("Payable stock has no authored alias for the accepted product.");
        }
    }
}
