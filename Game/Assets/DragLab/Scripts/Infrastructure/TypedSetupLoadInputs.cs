using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    // Values captured on the owner thread. Ordinals of owned assets are supplied
    // by SQLite because previous scoped commits may have left gaps in the lists.
    internal sealed class TypedSetupLoadInputs
    {
        internal readonly string CarId, VehicleId, ChassisId, InstalledId, EngineId, SetupId;
        internal readonly int Reputation;
        internal readonly bool FuelInitialized;
        internal readonly double FuelLitres, FuelUsedLitres, FuelFlowLitresPerSecond;
        internal readonly TypedStateRecord Economy, Epoch, CarLink, EnginePlacement, Tune, Fluids;
        internal readonly TypedStateRecord[] Blueprint, Bindings, Hold;
        internal readonly string[] PartDefinitions, UnitDefinitions, InventoryParts, InventoryUnits;
        internal readonly TypedSetupAsset[] Parts, LooseUnits;
        internal readonly TypedSetupSupply[] Supply;

        internal IEnumerable<string> AssetIds => Parts.Select(value => value.Id).Concat(LooseUnits.Select(value => value.Id));
        internal IEnumerable<int> StockOrders => Supply.Where(value => value.Position >= 0).Select(value => value.Position);

        internal TypedSetupLoadInputs(PlayerProfile profile, SetupLoadAcceptance acceptance, OrderedCartApplyResult staged)
        {
            var car = profile.cars.Single(value => value.instanceId == acceptance.CarId);
            int setupIndex = profile.savedSetups.FindIndex(value => value.id == acceptance.SetupId);
            var setup = profile.savedSetups[setupIndex];
            CarId = car.instanceId;
            VehicleId = car.vehicleId;
            ChassisId = car.chassisId;
            InstalledId = car.installed.instanceId;
            EngineId = car.engineAssemblyId;
            SetupId = setup.id;
            Reputation = profile.reputation;
            FuelInitialized = car.fuelInitialized;
            FuelLitres = car.fuel.litres;
            FuelUsedLitres = car.fuel.cumulativeUsedLitres;
            FuelFlowLitresPerSecond = car.fuel.flowLitresPerSecond;
            Economy = SqliteEconomyState.Capture(profile).AsStateRecord();
            Epoch = TypedMarketRecords.CaptureEpoch(profile.inventory.market, profile.vehicleStock);
            Blueprint = TypedSavedSetupRecords.Capture(setup, setupIndex);
            Hold = TypedCartHoldRecords.Capture(profile.inventory.cart);
            CarLink = TypedOwnerPlacementRecords.CaptureCarLink(car);
            EnginePlacement = string.IsNullOrEmpty(EngineId) ? null : TypedOwnerPlacementRecords.CaptureEnginePlacement(
                profile.engines.Single(value => value.instanceId == EngineId));
            Tune = TypedActiveTuneRecord.Capture(CarId, car.tune);
            Fluids = TypedFluidStateRecord.FromFluidState("car", CarId, car.fluids).AsStateRecord();
            Bindings = car.installed.slots.Select((slot, ordinal) => TypedOwnerPlacementRecords.CaptureBinding(CarId, slot, ordinal)).ToArray();

            var wantedParts = setup.parts.Select(part => part.definitionId).ToHashSet(StringComparer.Ordinal);
            var wantedUnits = setup.parts.SelectMany(part => (part.wheelDefinitions ?? Array.Empty<string>())
                .Concat(part.tireDefinitions ?? Array.Empty<string>())).ToHashSet(StringComparer.Ordinal);
            PartDefinitions = wantedParts.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            UnitDefinitions = wantedUnits.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var fitted = car.installed.slots.Select(slot => slot.partInstanceId).ToHashSet(StringComparer.Ordinal);
            var candidates = profile.parts.Where(part => part.location == PartLocation.Inventory && wantedParts.Contains(part.definitionId)).ToArray();
            var units = profile.looseEngineElements.Where(unit => wantedUnits.Contains(unit.definitionId)).ToArray();
            InventoryParts = candidates.Select(part => part.instanceId).ToArray();
            InventoryUnits = units.Select(unit => unit.element.id).ToArray();
            Parts = profile.parts.Where(part => fitted.Contains(part.instanceId)).Concat(candidates).Select(part => new TypedSetupAsset(part)).ToArray();
            LooseUnits = units.Select(unit => new TypedSetupAsset(unit)).ToArray();
            using var scope = new CartApplyWorkingSet(profile);
            Supply = staged.Effects.Select(effect => new TypedSetupSupply(profile, scope, effect)).ToArray();
        }

        internal void AddReceiptFields(List<TypedStateField> fields)
        {
            fields.Add(TypedStateField.Text("vehicle_id", VehicleId));
            fields.Add(TypedStateField.Text("chassis_id", ChassisId));
            fields.Add(TypedStateField.Text("installed_id", InstalledId));
            fields.Add(TypedStateField.Int64("reputation", Reputation));
            fields.Add(TypedStateField.Int64("fuel_initialized", FuelInitialized ? 1 : 0));
            fields.Add(TypedStateField.Int64("fuel_litres_bits", BitConverter.DoubleToInt64Bits(FuelLitres)));
            fields.Add(TypedStateField.Int64("fuel_used_bits", BitConverter.DoubleToInt64Bits(FuelUsedLitres)));
            fields.Add(TypedStateField.Int64("fuel_flow_bits", BitConverter.DoubleToInt64Bits(FuelFlowLitresPerSecond)));
            var rows = new[] { Epoch, CarLink, EnginePlacement, Tune, Fluids }.Where(row => row != null)
                .Concat(Blueprint).Concat(Bindings).Concat(Hold)
                .Concat(Parts.Concat(LooseUnits).SelectMany(asset => asset.Rows))
                .Concat(Supply.SelectMany(requirement => requirement.ReceiptRows()));
            int ordinal = 0;
            foreach (var row in rows)
                fields.Add(TypedStateField.Text("input_" + (ordinal++).ToString("D6", CultureInfo.InvariantCulture), row.HashHex()));
        }
    }

    internal sealed class TypedSetupAsset
    {
        internal readonly string Id;
        internal readonly TypedStateRecord Header, Condition;
        internal readonly TypedStateRecord[] Members;
        internal IEnumerable<TypedStateRecord> Rows => new[] { Header, Condition }.Where(row => row != null).Concat(Members);

        internal TypedSetupAsset(PartInstance part)
        {
            Id = part.instanceId;
            Header = TypedPartRecord.CaptureHardware(part, 0);
            Condition = TypedPartRecord.CaptureCondition(Id, part.condition);
            Members = TypedPartRecord.CaptureMembers(part);
        }

        internal TypedSetupAsset(LooseEngineElement unit)
        {
            Id = unit.element.id;
            Header = TypedPartInventoryRecords.CaptureLoose(unit, 0);
            Members = new[] { TypedPartMemberRecord.Capture(unit.element, null, null) };
        }
    }

    internal sealed class TypedSetupSupply
    {
        internal readonly int Order, Position, Units, BasePrice;
        internal readonly string DefinitionId;
        internal readonly string[] CandidateAliases, SourceAliases;
        internal readonly TypedStateRecord Source;
        internal readonly TypedStateRecord[] Aliases;
        internal readonly CartApplyQuote Quote;

        internal TypedSetupSupply(PlayerProfile profile, CartApplyWorkingSet scope, CartApplyRowEffect effect)
        {
            Order = effect.RowIndex;
            DefinitionId = effect.DefinitionId;
            var definition = scope.Catalog.FindDefinition(DefinitionId);
            Quote = effect.Quote;
            Units = checked(Quote.LocalUnits + Quote.ExpressUnits);
            BasePrice = effect.Branch == CartApplyBranch.NewUnits ? InventoryPricing.NewUnit(definition, 4) : definition.price;
            if (!scope.TryReadPaymentStockSource(DefinitionId, out var source, inspectLiveAliases: true))
                throw new InvalidDataException("The setup shelf aliases cannot be authenticated.");
            Position = source.Ordinal;
            var market = profile.inventory.market;
            var row = Position < 0 ? null : market.parts[Position];
            Source = row == null ? null : TypedMarketRecords.CaptureStock(market.generation, Position, row);
            SourceAliases = row?.definitions.ToArray() ?? Array.Empty<string>();
            Aliases = SourceAliases.Select((alias, order) => TypedMarketRecords.CaptureAlias(market.generation, Position, order, alias)).ToArray();
            CandidateAliases = SourceAliases.Contains(DefinitionId, StringComparer.Ordinal)
                ? new[] { DefinitionId } : EquivalentDefinitions(profile.catalog, definition);
        }

        static string[] EquivalentDefinitions(MechanicalCatalog catalog, PartDefinition definition)
        {
            if (MarketCatalogLayout.TryReadyShopProductGroups(catalog, out _, out var groups) &&
                groups.TryGetValue(definition.id, out var group))
                return group.DefinitionIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var product = PartProductValue.Capture(definition);
            return catalog.parts.Where(candidate => candidate.category == definition.category && candidate.price == definition.price &&
                product.TryProductEquivalent(PartProductValue.Capture(candidate), out bool same) && same)
                .Select(candidate => candidate.id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }

        internal IEnumerable<TypedStateRecord> ReceiptRows()
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("definition_id", DefinitionId),
                TypedStateField.Int64("stock_order", Position),
                TypedStateField.Int64("unit_count", Units),
                TypedStateField.Int64("base_price", BasePrice),
                TypedStateField.Int64("paid", Quote.Cost),
                TypedStateField.Int64("fee", Quote.Fee),
                TypedStateField.Int64("stocked", Quote.LocalUnits),
                TypedStateField.Int64("express", Quote.ExpressUnits)
            };
            for (int i = 0; i < CandidateAliases.Length; i++)
                fields.Add(TypedStateField.Text("alias_" + i.ToString("D6", CultureInfo.InvariantCulture), CandidateAliases[i]));
            yield return new TypedStateRecord("setup_load_supply", Order.ToString(CultureInfo.InvariantCulture), fields);
            if (Source != null) yield return Source;
            foreach (var alias in Aliases) yield return alias;
        }
    }
}
