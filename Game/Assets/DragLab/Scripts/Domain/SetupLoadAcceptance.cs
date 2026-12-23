using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    // A domain-owned, typed review of one setup transition. It deliberately stores
    // values and identities, never references to mutable profile rows.
    internal sealed class SetupLoadAcceptance
    {
        readonly string selectedCarAtCapture;
        readonly string engineAssemblyId;
        readonly string engineParentId, engineStorageId;
        readonly bool engineExists;
        readonly string vehicleId;
        readonly string chassisId, installedId;
        readonly string garageJobId;
        readonly bool hadRebuild;
        readonly bool fuelInitialized;
        readonly long paidClock;
        readonly int cash, reputation;
        readonly FuelState beforeFuel;
        readonly BindingValue[] bindings;
        readonly Tune beforeTune;
        readonly FluidState beforeFluids;
        readonly SetupValue setup;
        readonly PlanValue plan;
        readonly CandidateValue[] candidates;
        readonly UnitValue[] units;
        readonly SetupLoadStockSource[] stock;
        readonly HoldValue hold;
        readonly int catalogRevision;
        readonly MechanicalCatalog catalogSource;
        readonly PartCategory[] engineSlots;
        readonly CartInspectionMemo.DefinitionReads definitions;
        readonly int marketGeneration, marketSeed, completedRuns;

        internal string CarId { get; }
        internal string SetupId { get; }
        internal long Revision { get; }
        internal long StorageCommit { get; }
        internal int TotalCost => plan.Cost;
        internal bool BuyMissing { get; }
        readonly HashSet<string> fittedParts, wantedParts, wantedUnits;

        SetupLoadAcceptance(PlayerProfile owner, string carId, string setupId, bool buyMissing, SetupPlan accepted,
            CartInspectionMemo.DefinitionReads definitions, CartApplyWorkingSet pricing)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            var car = owner.cars.Find(c => c.instanceId == carId)
                ?? throw new InvalidOperationException("Car no longer exists.");
            var blueprint = owner.savedSetups.Find(s => s.id == setupId)
                ?? throw new InvalidOperationException("Saved setup no longer exists.");
            CarId = carId; SetupId = setupId; Revision = owner.revision; StorageCommit = owner.storageCommit;
            BuyMissing = buyMissing; selectedCarAtCapture = owner.selectedOwnedVehicleId;
            vehicleId = car.vehicleId; engineAssemblyId = car.engineAssemblyId; garageJobId = car.garageJobId;
            chassisId = car.chassisId;
            installedId = car.installed?.instanceId;
            fuelInitialized = car.fuelInitialized;
            paidClock = owner.lastEconomyUtcTicks;
            var engine=string.IsNullOrEmpty(engineAssemblyId)?null:owner.engines.Find(e=>e.instanceId==engineAssemblyId);
            engineExists=engine!=null;engineParentId=engine?.parentVehicleId;engineStorageId=engine?.storageId;
            hadRebuild = car.engineRebuild != null; beforeTune = car.tune?.Copy(); beforeFluids = car.fluids?.Copy();
            beforeFuel=car.fuel?.Copy();cash=owner.cash;reputation=owner.reputation;
            bindings=(car.installed?.slots??new List<SlotBinding>()).Select(BindingValue.Capture).ToArray();
            setup = SetupValue.Capture(blueprint); plan = PlanValue.Capture(accepted);
            marketGeneration = owner.inventory.market.generation;
            marketSeed = owner.inventory.market.seed;
            completedRuns = owner.vehicleStock.completedRuns;
            fittedParts = bindings.Select(binding => binding.PartId).ToHashSet(StringComparer.Ordinal);
            wantedParts = setup.Definitions.ToHashSet(StringComparer.Ordinal);
            wantedUnits = setup.Units.ToHashSet(StringComparer.Ordinal);
            candidates = ReadCandidates(owner).Select(CandidateValue.Capture).ToArray();
            units = ReadUnits(owner).Select(UnitValue.Capture).ToArray();
            catalogSource = owner.catalog;
            catalogRevision = catalogSource.AuthoringRevision;
            engineSlots = (PartCategory[])MechanicalCatalog.EngineSlots.Clone();
            this.definitions = definitions;
            stock = CaptureStockSources(owner, PurchasedDefinitions(accepted), pricing);
            hold = HoldValue.Capture(owner.inventory?.cart);
        }

        internal static SetupLoadAcceptance Capture(PlayerProfile owner, string carId, string setupId, bool buyMissing)
            => Capture(owner, carId, setupId, buyMissing, out _);

        internal static SetupLoadAcceptance Capture(PlayerProfile owner, string carId, string setupId, bool buyMissing,
            out SetupPlan preview)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            var definitions = new CartInspectionMemo.DefinitionReads();
            using var catalog = new CartApplyWorkingSet.ScopedCartCatalogRead(owner.catalog) { ObserveDefinition = definitions.Record };
            using var pricing = SavedSetups.OpenSetupWorkingSet(owner, catalog);
            preview = SavedSetups.Preview(owner, carId, setupId, pricing);
            if (preview.errors.Count != 0) throw new InvalidOperationException(string.Join("; ", preview.errors));
            if (preview.Missing > 0 && !buyMissing)
                throw new InvalidOperationException("Missing parts: preview and use Buy missing + apply.");
            // Resolve visits the mapped parts. Inspect also depends on each
            // fitted wheel and tire specification when the pack has overrides.
            var car = owner.cars.Single(value => value.instanceId == carId);
            using var installed = InstalledPartLookup.Capture(owner.parts, car.installed.slots);
            for (int i = 0; i < installed.Count; i++)
            {
                var part = installed.EntryAt(i).Part;
                if (part == null) continue;
                foreach (var member in part.condition?.elements ?? Array.Empty<EngineElement>())
                    if (!string.IsNullOrEmpty(member?.definitionId)) catalog.FindDefinition(member.definitionId);
            }
            return new SetupLoadAcceptance(owner, carId, setupId, buyMissing, preview, definitions, pricing);
        }

        static IEnumerable<string> PurchasedDefinitions(SetupPlan plan) => plan.lines.Where(line => line.purchase)
            .Select(line => line.definitionId).Concat(plan.tires.Where(line => line.purchase).Select(line => line.definitionId))
            .Distinct(StringComparer.Ordinal);

        static SetupLoadStockSource[] CaptureStockSources(PlayerProfile owner, IEnumerable<string> ids, CartApplyWorkingSet pricing)
        {
            var rows=new List<SetupLoadStockSource>();
            foreach(var id in ids)
            {
                if(!pricing.TryReadPaymentStockSource(id,out var source,true))
                    throw new InvalidOperationException("Setup stock source is unavailable. Preview again.");
                var market = owner.inventory.market;
                var shelf = source.Ordinal < 0 ? null : market.parts[source.Ordinal];
                rows.Add(new SetupLoadStockSource(id, source.Ordinal, source.Units, source.DeliveryPercent, market.generation, shelf));
            }
            return rows.ToArray();
        }

        internal OrderedCartApplyResult Stage(PlayerProfile owner, out string[] generatedIds)
            => SavedSetups.StageApply(owner, this, out generatedIds);

        internal SetupPlan ValidateForStage(PlayerProfile owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            using var pricing = SavedSetups.OpenSetupWorkingSet(owner);
            return ValidateForStage(owner, pricing);
        }

        internal SetupPlan ValidateForStage(PlayerProfile owner, CartApplyWorkingSet pricing)
        {
            ValidateBefore(owner, pricing.Catalog);
            var current = SavedSetups.Preview(owner, CarId, SetupId, pricing);
            if (current.errors.Count != 0 || (!BuyMissing && current.Missing > 0) ||
                !plan.Matches(current) || !stock.SequenceEqual(CaptureStockSources(owner, PurchasedDefinitions(current), pricing)))
                throw new InvalidOperationException("Setup plan or quote changed. Preview again.");
            return current;
        }

        internal void ValidateBeforePublication(PlayerProfile owner)
        {
            using var pricing = SavedSetups.OpenSetupWorkingSet(owner);
            ValidateBefore(owner, pricing.Catalog);
            if (!stock.SequenceEqual(CaptureStockSources(owner, stock.Select(source => source.DefinitionId), pricing)))
                throw new InvalidOperationException("The reviewed setup supply changed while saving.");
        }

        void ValidateBefore(PlayerProfile owner, ICartCatalogRead catalog)
        {
            if (owner == null || owner.revision != Revision || owner.storageCommit != StorageCommit ||
                owner.selectedOwnedVehicleId != selectedCarAtCapture || !ReferenceEquals(owner.catalog, catalogSource) ||
                catalogSource.AuthoringRevision != catalogRevision || !engineSlots.SequenceEqual(MechanicalCatalog.EngineSlots) ||
                owner.inventory.market.generation != marketGeneration || owner.inventory.market.seed != marketSeed ||
                owner.vehicleStock.completedRuns != completedRuns || owner.runCheckpoints.Any(run => !run.settled))
                throw new InvalidOperationException("Setup review is stale. Preview again.");
            var car = owner.cars.Find(c => c.instanceId == CarId);
            var blueprint = owner.savedSetups.Find(s => s.id == SetupId);
            if (car == null || blueprint == null || car.vehicleId != vehicleId || car.chassisId != chassisId ||
                car.installed?.instanceId != installedId || car.fuelInitialized != fuelInitialized || owner.lastEconomyUtcTicks != paidClock ||
                car.engineAssemblyId != engineAssemblyId || car.garageJobId != garageJobId ||
                (car.engineRebuild != null) != hadRebuild || !ReservedBuildValues.SameTuneValues(beforeTune, car.tune) ||
                !ReservedBuildValues.SameFluidValues(beforeFluids, car.fluids) || !SameFuel(beforeFuel,car.fuel) || owner.cash!=cash || owner.reputation!=reputation ||
                !bindings.SequenceEqual((car.installed?.slots ?? new List<SlotBinding>()).Select(BindingValue.Capture)) || !setup.Matches(blueprint))
                throw new InvalidOperationException("Setup, fitted state or blueprint changed. Preview again.");
            var currentEngine=string.IsNullOrEmpty(engineAssemblyId)?null:owner.engines.Find(e=>e.instanceId==engineAssemblyId);
            if((currentEngine!=null)!=engineExists||currentEngine?.parentVehicleId!=engineParentId||currentEngine?.storageId!=engineStorageId)
                throw new InvalidOperationException("Mounted engine placement changed. Preview again.");
            if (!MatchesCandidates(owner) || !MatchesUnits(owner) ||
                !hold.Matches(owner.inventory?.cart))
                throw new InvalidOperationException("Setup winners or supply changed. Preview again.");
            if (!definitions.Matches(catalog))
                throw new InvalidOperationException("Reviewed part specifications changed. Preview again.");
        }

        IEnumerable<PartInstance> ReadCandidates(PlayerProfile owner) => owner.parts.Where(part => part != null &&
            (fittedParts.Contains(part.instanceId) || part.location == PartLocation.Inventory && wantedParts.Contains(part.definitionId)));

        IEnumerable<LooseEngineElement> ReadUnits(PlayerProfile owner) => owner.looseEngineElements
            .Where(unit => unit != null && wantedUnits.Contains(unit.definitionId));

        bool MatchesCandidates(PlayerProfile owner)
        {
            int i = 0;
            foreach (var part in ReadCandidates(owner))
                if (i >= candidates.Length || !candidates[i++].Matches(part)) return false;
            return i == candidates.Length;
        }

        bool MatchesUnits(PlayerProfile owner)
        {
            int i = 0;
            foreach (var unit in ReadUnits(owner))
                if (i >= units.Length || !units[i++].Matches(unit)) return false;
            return i == units.Length;
        }

        static bool SameFuel(FuelState a, FuelState b) => a == null || b == null ? a == b :
            BitConverter.DoubleToInt64Bits(a.litres) == BitConverter.DoubleToInt64Bits(b.litres) &&
            BitConverter.DoubleToInt64Bits(a.cumulativeUsedLitres) == BitConverter.DoubleToInt64Bits(b.cumulativeUsedLitres) &&
            BitConverter.DoubleToInt64Bits(a.flowLitresPerSecond) == BitConverter.DoubleToInt64Bits(b.flowLitresPerSecond);

        // One reviewed blueprint, shared by load, rename and delete. Keep the copied
        // tune and ordered corner arrays private so later edits cannot alter the proof.
        internal sealed class SetupValue
        {
            readonly string id, name, vehicleId;
            readonly SetupScope scope;
            readonly Tune tune;
            readonly SetupPartValue[] parts;

            SetupValue(SavedVehicleSetup source)
            {
                id = source.id;
                name = source.name;
                vehicleId = source.vehicleDefinitionId;
                scope = source.scope;
                tune = source.tune?.Copy();
                parts = source.parts.Select(SetupPartValue.Capture).ToArray();
            }

            internal static SetupValue Capture(SavedVehicleSetup source) => new SetupValue(source);
            internal IEnumerable<string> Definitions => parts.Select(part => part.Definition);
            internal IEnumerable<string> Units => parts.SelectMany(part => (part.Wheels ?? Array.Empty<string>())
                .Concat(part.Tires ?? Array.Empty<string>()));
            internal bool Matches(SavedVehicleSetup s)
            {
                if (s == null || id != s.id || name != s.name || vehicleId != s.vehicleDefinitionId ||
                    scope != s.scope || !ReservedBuildValues.SameTuneValues(tune, s.tune) ||
                    s.parts == null || parts.Length != s.parts.Count) return false;
                for (int i = 0; i < parts.Length; i++)
                    if (!parts[i].Matches(s.parts[i])) return false;
                return true;
            }
        }
        sealed class BindingValue : IEquatable<BindingValue>
        {
            internal string Slot,PartId;
            internal static BindingValue Capture(SlotBinding b)=>new BindingValue{Slot=b?.slot,PartId=b?.partInstanceId};
            public bool Equals(BindingValue b)=>b!=null&&Slot==b.Slot&&PartId==b.PartId;
        }
        sealed class SetupPartValue
        {
            internal string Slot, Definition; internal string[] Wheels, Tires;
            internal static SetupPartValue Capture(SetupPart p)=>new SetupPartValue{Slot=p.slot,Definition=p.definitionId,Wheels=p.wheelDefinitions?.ToArray(),Tires=p.tireDefinitions?.ToArray()};
            internal bool Matches(SetupPart x)=>x!=null&&Slot==x.slot&&Definition==x.definitionId&&Same(Wheels,x.wheelDefinitions)&&Same(Tires,x.tireDefinitions);
            static bool Same(string[] a, string[] b) => a == null || b == null ? a == b : a.SequenceEqual(b);
        }
        sealed class PlanValue
        {
            internal int Cost, Fee; internal LineValue[] Lines; internal TireValue[] Tires; internal Tune Tune;
            internal static PlanValue Capture(SetupPlan p)=>new PlanValue{Cost=p.cost,Fee=p.deliveryFee,Tune=p.tune.Copy(),Lines=p.lines.Select(LineValue.Capture).ToArray(),Tires=p.tires.Select(TireValue.Capture).ToArray()};
            internal bool Matches(SetupPlan p)=>Cost==p.cost&&Fee==p.deliveryFee&&ReservedBuildValues.SameTuneValues(Tune,p.tune)&&
                Lines.SequenceEqual(p.lines.Select(LineValue.Capture)) && Tires.SequenceEqual(p.tires.Select(TireValue.Capture));
        }
        sealed class LineValue : IEquatable<LineValue>
        {
            internal PartCategory Category; internal string Definition,Id; internal bool Purchase,Installed; internal int Cost; internal QuoteValue Quote;
            internal static LineValue Capture(SetupPlanLine l)=>new LineValue{Category=l.category,Definition=l.definitionId,Id=l.itemId,Purchase=l.purchase,Installed=l.installed,Cost=l.cost,Quote=QuoteValue.Capture(l.supply)};
            public bool Equals(LineValue x)=>x!=null&&Category==x.Category&&Definition==x.Definition&&Id==x.Id&&Purchase==x.Purchase&&Installed==x.Installed&&Cost==x.Cost&&QuoteValue.Same(Quote,x.Quote);
        }
        sealed class TireValue : IEquatable<TireValue>
        {
            internal string Definition,Id; internal int Index,Cost; internal bool Purchase,Wheel; internal QuoteValue Quote;
            internal static TireValue Capture(SetupTireLine l)=>new TireValue{Definition=l.definitionId,Id=l.itemId,Index=l.corner,Cost=l.cost,Purchase=l.purchase,Wheel=l.wheel,Quote=QuoteValue.Capture(l.supply)};
            public bool Equals(TireValue x)=>x!=null&&Definition==x.Definition&&Id==x.Id&&Index==x.Index&&Cost==x.Cost&&Purchase==x.Purchase&&Wheel==x.Wheel&&QuoteValue.Same(Quote,x.Quote);
        }
        sealed class QuoteValue
        {
            internal int Cost,Fee,Local,Express; internal static QuoteValue Capture(SupplyQuote q)=>q==null?null:new QuoteValue{Cost=q.cost,Fee=q.fee,Local=q.localUnits,Express=q.expressUnits};
            internal static bool Same(QuoteValue a, QuoteValue b) => a == null || b == null ? a == b :
                a.Cost == b.Cost && a.Fee == b.Fee && a.Local == b.Local && a.Express == b.Express;
        }
        sealed class CandidateValue
        {
            internal PartInstance Part;
            internal static CandidateValue Capture(PartInstance part) => new CandidateValue { Part = part.Copy() };
            internal bool Matches(PartInstance part) => ReservedBuildValues.SameStoredPartValues(Part, part);
        }
        sealed class UnitValue
        {
            internal string Id,Definition,Storage; internal int Price; internal bool Tire; internal EngineElement Element;
            internal static UnitValue Capture(LooseEngineElement u)=>new UnitValue{Id=u.element?.id,Definition=u.definitionId,Storage=u.storageId,Price=u.unitPrice,Tire=u.tireUnit,Element=u.element?.Copy()};
            internal bool Matches(LooseEngineElement unit) => Id == unit.element?.id && Definition == unit.definitionId &&
                Storage == unit.storageId && Price == unit.unitPrice && Tire == unit.tireUnit &&
                ReservedBuildValues.SameStoredElementValues(Element, unit.element);
        }
        sealed class HoldValue
        {
            internal string Car; internal int Generation,Version,CreatedRun,ExpiresRun;
            internal HoldLine[] Lines = Array.Empty<HoldLine>();
            internal (string Definition, int Generation, int Units)[] Supply = Array.Empty<(string, int, int)>();
            internal static HoldValue Capture(CartReservationState hold) => hold == null ? new HoldValue() : new HoldValue
            {
                Car = hold.carId,
                Generation = hold.generation,
                Version = hold.version,
                CreatedRun = hold.createdRun,
                ExpiresRun = hold.expiresRun,
                Lines = hold.lines?.Select(HoldLine.Capture).ToArray() ?? Array.Empty<HoldLine>(),
                Supply = hold.supply?.Select(item => (item.definitionId, item.generation, item.units)).ToArray() ??
                    Array.Empty<(string, int, int)>()
            };

            internal bool Matches(CartReservationState hold)
            {
                var candidate = Capture(hold);
                return Car == candidate.Car && Generation == candidate.Generation && Version == candidate.Version &&
                    CreatedRun == candidate.CreatedRun && ExpiresRun == candidate.ExpiresRun &&
                    Lines.SequenceEqual(candidate.Lines) && Supply.SequenceEqual(candidate.Supply);
            }
        }
        sealed class HoldLine : IEquatable<HoldLine>
        {
            internal string Definition,Owner,Asset,Role,DestinationId;internal int Quantity;internal bool Install,Prepared;internal CartAction Action;internal InventoryKind Destination;internal string[] Positions;
            internal static HoldLine Capture(PartCartLine l)=>l==null?new HoldLine():new HoldLine{Definition=l.definitionId,Owner=l.preparationOwner,Asset=l.assetId,Role=l.role,DestinationId=l.destinationId,Quantity=l.quantity,Install=l.install,Prepared=l.preparedBlock,Action=l.action,Destination=l.destination,Positions=l.positions?.ToArray()??Array.Empty<string>()};
            public bool Equals(HoldLine l)=>l!=null&&Definition==l.Definition&&Owner==l.Owner&&Asset==l.Asset&&Role==l.Role&&DestinationId==l.DestinationId&&Quantity==l.Quantity&&Install==l.Install&&Prepared==l.Prepared&&Action==l.Action&&Destination==l.Destination&&Positions.SequenceEqual(l.Positions);
        }
    }

    internal sealed class SetupLoadStockSource : IEquatable<SetupLoadStockSource>
    {
        readonly string definitionId;
        internal string DefinitionId => definitionId;
        readonly int ordinal, units, initialUnits, deliveryPercent, generation;
        readonly bool discovered;
        readonly string[] aliases;

        internal SetupLoadStockSource(string definitionId, int ordinal, int units, int delivery, int generation, NewPartStock shelf)
        {
            this.definitionId = definitionId;
            this.ordinal = ordinal;
            this.units = units;
            this.generation = generation;
            deliveryPercent = delivery;
            initialUnits = shelf?.initialUnits ?? 0;
            discovered = shelf?.discovered ?? false;
            aliases = shelf?.definitions.ToArray() ?? Array.Empty<string>();
        }

        public bool Equals(SetupLoadStockSource other) => other != null && definitionId == other.definitionId &&
            ordinal == other.ordinal && units == other.units && initialUnits == other.initialUnits &&
            deliveryPercent == other.deliveryPercent && generation == other.generation && discovered == other.discovered &&
            aliases.SequenceEqual(other.aliases);
    }
}
