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

        internal string CarId { get; }
        internal string SetupId { get; }
        internal long Revision { get; }
        internal long StorageCommit { get; }
        internal int TotalCost => plan.Cost;
        internal bool BuyMissing { get; }
        readonly HashSet<string> wantedParts, wantedUnits;

        SetupLoadAcceptance(PlayerProfile owner, string carId, string setupId, bool buyMissing, SetupPlan accepted)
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
            wantedParts = setup.Parts.Select(part => part.Definition).ToHashSet(StringComparer.Ordinal);
            wantedUnits = setup.Parts.SelectMany(part => (part.Wheels ?? Array.Empty<string>())
                .Concat(part.Tires ?? Array.Empty<string>())).ToHashSet(StringComparer.Ordinal);
            candidates = ReadCandidates(owner);
            units = ReadUnits(owner);
            stock = CaptureStockSources(owner, accepted);
            hold = HoldValue.Capture(owner.inventory?.cart);
        }

        internal static SetupLoadAcceptance Capture(PlayerProfile owner, string carId, string setupId, bool buyMissing)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            var preview = LiveDetachedPlan(owner, carId, setupId);
            if (preview.errors.Count != 0) throw new InvalidOperationException(string.Join("; ", preview.errors));
            if (preview.Missing > 0 && !buyMissing)
                throw new InvalidOperationException("Missing parts: preview and use Buy missing + apply.");
            return new SetupLoadAcceptance(owner, carId, setupId, buyMissing, preview);
        }

        static SetupLoadStockSource[] CaptureStockSources(PlayerProfile owner, SetupPlan plan)
        {
            using var pricing = new CartApplyWorkingSet(owner);
            pricing.SetUsingCartReservation(false);
            var ids=plan.lines.Where(l=>l.purchase).Select(l=>l.definitionId)
                .Concat(plan.tires.Where(l=>l.purchase).Select(l=>l.definitionId)).Distinct(StringComparer.Ordinal);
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
            if (owner == null || owner.revision != Revision || owner.storageCommit != StorageCommit ||
                owner.selectedOwnedVehicleId != selectedCarAtCapture)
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
            if (!candidates.SequenceEqual(ReadCandidates(owner)) || !units.SequenceEqual(ReadUnits(owner)) ||
                !hold.Matches(owner.inventory?.cart))
                throw new InvalidOperationException("Setup winners or supply changed. Preview again.");
            var current = LiveDetachedPlan(owner, CarId, SetupId);
            if (current.errors.Count != 0 || (!BuyMissing && current.Missing > 0) ||
                !plan.Matches(current) || !StockSourcesMatch(owner, current))
                throw new InvalidOperationException("Setup plan or quote changed. Preview again.");
            return current;
        }

        CandidateValue[] ReadCandidates(PlayerProfile owner)
        {
            var fitted = bindings.Select(binding => binding.PartId).ToHashSet(StringComparer.Ordinal);
            return owner.parts.Where(part => part != null && (fitted.Contains(part.instanceId) ||
                part.location == PartLocation.Inventory && wantedParts.Contains(part.definitionId)))
                .Select(CandidateValue.Capture).ToArray();
        }

        UnitValue[] ReadUnits(PlayerProfile owner) => owner.looseEngineElements
            .Where(unit => unit != null && wantedUnits.Contains(unit.definitionId)).Select(UnitValue.Capture).ToArray();

        static bool SameFuel(FuelState a, FuelState b) => a == null || b == null ? a == b :
            BitConverter.DoubleToInt64Bits(a.litres) == BitConverter.DoubleToInt64Bits(b.litres) &&
            BitConverter.DoubleToInt64Bits(a.cumulativeUsedLitres) == BitConverter.DoubleToInt64Bits(b.cumulativeUsedLitres) &&
            BitConverter.DoubleToInt64Bits(a.flowLitresPerSecond) == BitConverter.DoubleToInt64Bits(b.flowLitresPerSecond);

        sealed class SetupValue
        {
            internal string Id, Name, VehicleId; internal SetupScope Scope; internal Tune Tune;
            internal SetupPartValue[] Parts;
            internal static SetupValue Capture(SavedVehicleSetup s) => new SetupValue { Id=s.id, Name=s.name,
                VehicleId=s.vehicleDefinitionId, Scope=s.scope, Tune=s.tune?.Copy(), Parts=s.parts.Select(SetupPartValue.Capture).ToArray() };
            internal bool Matches(SavedVehicleSetup s) => s != null && Id == s.id && Name == s.name &&
                VehicleId == s.vehicleDefinitionId && Scope == s.scope && ReservedBuildValues.SameTuneValues(Tune, s.tune) &&
                Parts.SequenceEqual(s.parts.Select(SetupPartValue.Capture));
        }
        sealed class BindingValue : IEquatable<BindingValue>
        {
            internal string Slot,PartId;
            internal static BindingValue Capture(SlotBinding b)=>new BindingValue{Slot=b?.slot,PartId=b?.partInstanceId};
            public bool Equals(BindingValue b)=>b!=null&&Slot==b.Slot&&PartId==b.PartId;
        }
        sealed class SetupPartValue : IEquatable<SetupPartValue>
        {
            internal string Slot, Definition; internal string[] Wheels, Tires;
            internal static SetupPartValue Capture(SetupPart p)=>new SetupPartValue{Slot=p.slot,Definition=p.definitionId,Wheels=p.wheelDefinitions?.ToArray(),Tires=p.tireDefinitions?.ToArray()};
            public bool Equals(SetupPartValue x)=>x!=null&&Slot==x.Slot&&Definition==x.Definition&&Same(Wheels,x.Wheels)&&Same(Tires,x.Tires);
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
        sealed class CandidateValue : IEquatable<CandidateValue>
        {
            internal string Id,Definition; internal PartInstance Part;
            internal static CandidateValue Capture(PartInstance p)=>new CandidateValue{Id=p.instanceId,Definition=p.definitionId,Part=p.Copy()};
            public bool Equals(CandidateValue x)=>x!=null&&Id==x.Id&&Definition==x.Definition&&ReservedBuildValues.SameStoredPartValues(Part,x.Part);
        }
        sealed class UnitValue : IEquatable<UnitValue>
        {
            internal string Id,Definition,Storage; internal int Price; internal bool Tire; internal EngineElement Element;
            internal static UnitValue Capture(LooseEngineElement u)=>new UnitValue{Id=u.element?.id,Definition=u.definitionId,Storage=u.storageId,Price=u.unitPrice,Tire=u.tireUnit,Element=u.element?.Copy()};
            public bool Equals(UnitValue x) => x != null && Id == x.Id && Definition == x.Definition && Storage == x.Storage &&
                Price == x.Price && Tire == x.Tire && ReservedBuildValues.SameStoredElementValues(Element, x.Element);
        }
        bool StockSourcesMatch(PlayerProfile owner, SetupPlan plan)
        {
            var current=CaptureStockSources(owner,plan);
            return stock.SequenceEqual(current);
        }
        static SetupPlan LiveDetachedPlan(PlayerProfile owner,string carId,string setupId)
        {
            using var pricing = SavedSetups.OpenSetupWorkingSet(owner);
            return SavedSetups.Preview(owner,carId,setupId,pricing);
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
