using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    internal enum EngineRebuildCommandKind { Start, Collect }

    internal sealed class EngineRebuildTargetFact
    {
        internal readonly int Order;
        internal readonly string PartId, DefinitionId;
        internal readonly bool Replace;
        internal EngineRebuildTargetFact(int order, EngineRebuildTarget target)
        { Order=order; PartId=target.partId; DefinitionId=target.definitionId; Replace=target.replace; }
    }

    internal sealed class EngineRebuildSupplyRequirement
    {
        internal readonly int Order,Units,BasePrice,Quantity,Cost,Fee,LocalUnits,ExpressUnits;
        internal readonly string DefinitionId;
        internal readonly EngineRebuildStockFact Stock;
        internal EngineRebuildSupplyRequirement(int order,PartDefinition definition,int units,int basePrice,int quantity,
            SupplyQuote quote,int marketGeneration,
            (int Position,int Units,int InitialUnits,int DeliveryPercent,bool Discovered,string[] Definitions) source,
            IEnumerable<string> sourceCandidateDefinitionIds)
        {
            Order=order;DefinitionId=definition.id;Units=units;BasePrice=basePrice;Quantity=quantity;
            Cost=quote.cost;Fee=quote.fee;LocalUnits=quote.localUnits;ExpressUnits=quote.expressUnits;
            Stock=new EngineRebuildStockFact(definition.id,marketGeneration,source,sourceCandidateDefinitionIds);
        }
    }

    internal sealed class EngineRebuildStockFact
    {
        readonly string[] definitions;
        readonly string[] sourceCandidateDefinitionIds;
        internal readonly string RequestedDefinitionId;
        internal readonly int MarketGeneration,Position,Units,InitialUnits,DeliveryPercent;
        internal readonly bool Discovered;
        internal string[] Definitions=>(string[])definitions.Clone();
        internal string[] SourceCandidateDefinitionIds=>(string[])sourceCandidateDefinitionIds.Clone();
        internal EngineRebuildStockFact(string definitionId,int generation,
            (int Position,int Units,int InitialUnits,int DeliveryPercent,bool Discovered,string[] Definitions) source,
            IEnumerable<string> sourceCandidateDefinitionIds)
        {
            RequestedDefinitionId=definitionId;MarketGeneration=generation;Position=source.Position;Units=source.Units;
            InitialUnits=source.InitialUnits;DeliveryPercent=source.DeliveryPercent;Discovered=source.Discovered;
            definitions=source.Definitions==null?Array.Empty<string>():(string[])source.Definitions.Clone();
            this.sourceCandidateDefinitionIds=(sourceCandidateDefinitionIds??Array.Empty<string>()).ToArray();
        }
        internal bool Same(EngineRebuildStockFact other)
        {
            if(other==null||RequestedDefinitionId!=other.RequestedDefinitionId||MarketGeneration!=other.MarketGeneration||
                Position!=other.Position||Units!=other.Units||InitialUnits!=other.InitialUnits||
                DeliveryPercent!=other.DeliveryPercent||Discovered!=other.Discovered)return false;
            return definitions.SequenceEqual(other.definitions,StringComparer.Ordinal)&&
                sourceCandidateDefinitionIds.SequenceEqual(other.sourceCandidateDefinitionIds,StringComparer.Ordinal);
        }
    }

    internal sealed class EngineRebuildHoldFact
    {
        internal readonly int Position,Generation,Units;
        internal readonly string DefinitionId;
        internal EngineRebuildHoldFact(int position,ReservedPartSupply supply)
        {Position=position;Generation=supply.generation;Units=supply.units;DefinitionId=supply.definitionId;}
        internal bool Same(EngineRebuildHoldFact other)
            =>other!=null&&Position==other.Position&&Generation==other.Generation&&Units==other.Units&&DefinitionId==other.DefinitionId;
    }

    internal sealed class EngineRebuildCartFacts
    {
        readonly EngineRebuildHoldFact[] holds;
        internal readonly bool Exists,Active;
        internal readonly string CarId;
        internal readonly int Version,CreatedRun,ExpiresRun,Generation;
        internal readonly CartRowsSnapshot Lines;
        internal EngineRebuildHoldFact[] Holds=>(EngineRebuildHoldFact[])holds.Clone();
        internal EngineRebuildCartFacts(PlayerProfile owner)
        {
            var cart=owner.inventory?.cart;
            Exists=cart!=null;Active=CartReservations.Active(owner);
            if(cart==null){CarId=null;Version=CreatedRun=ExpiresRun=Generation=0;Lines=null;holds=Array.Empty<EngineRebuildHoldFact>();return;}
            CarId=cart.carId;Version=cart.version;CreatedRun=cart.createdRun;ExpiresRun=cart.expiresRun;Generation=cart.generation;
            Lines=CartRowsSnapshot.Capture(cart.lines);
            holds=(cart.supply??new List<ReservedPartSupply>()).Select((supply,index)=>new EngineRebuildHoldFact(index,supply)).ToArray();
        }
        internal bool Matches(PlayerProfile owner)
        {
            var cart=owner.inventory?.cart;
            if(Exists!=(cart!=null)||Active!=CartReservations.Active(owner))return false;
            if(cart==null)return true;
            if(CarId!=cart.carId||Version!=cart.version||CreatedRun!=cart.createdRun||ExpiresRun!=cart.expiresRun||Generation!=cart.generation||
                Lines==null||!Lines.MatchesRows(cart.lines)||holds.Length!=(cart.supply?.Count??0))return false;
            for(int i=0;i<holds.Length;i++)if(!holds[i].Same(new EngineRebuildHoldFact(i,cart.supply[i])))return false;
            return true;
        }
        internal bool Same(EngineRebuildCartFacts other)
        {
            if(other==null||Exists!=other.Exists||Active!=other.Active||CarId!=other.CarId||Version!=other.Version||
                CreatedRun!=other.CreatedRun||ExpiresRun!=other.ExpiresRun||Generation!=other.Generation||holds.Length!=other.holds.Length)return false;
            if(Lines==null||other.Lines==null){if(Lines!=other.Lines)return false;}
            else if(!Lines.RawEquals(other.Lines))return false;
            for(int i=0;i<holds.Length;i++)if(!holds[i].Same(other.holds[i]))return false;
            return true;
        }
    }

    internal sealed class EngineRebuildEngineFacts
    {
        readonly SlotBinding[] bindings;
        internal readonly string EngineId,ParentVehicleId,VehicleDefinitionId,StorageId;
        internal readonly FluidState Fluids;
        internal readonly Tune Tune;
        internal SlotBinding[] Bindings=>bindings.Select(binding=>binding==null?null:new SlotBinding{slot=binding.slot,partInstanceId=binding.partInstanceId}).ToArray();
        internal EngineRebuildEngineFacts(EngineAssemblyInstance engine)
        {
            EngineId=engine.instanceId;ParentVehicleId=engine.parentVehicleId;VehicleDefinitionId=engine.vehicleDefinitionId;StorageId=engine.storageId;
            bindings=(engine.slots??new List<SlotBinding>()).Select(binding=>binding==null?null:new SlotBinding{slot=binding.slot,partInstanceId=binding.partInstanceId}).ToArray();
            Fluids=engine.fluids?.Copy();Tune=engine.tune?.Copy();
        }
        internal bool Matches(PlayerProfile owner,string expectedCarId)
        {
            var engine=owner.engines?.SingleOrDefault(value=>value?.instanceId==EngineId);
            if(engine==null||engine.parentVehicleId!=expectedCarId||ParentVehicleId!=expectedCarId||
                engine.vehicleDefinitionId!=VehicleDefinitionId||engine.storageId!=StorageId||
                !ReservedBuildValues.SameFluidValues(engine.fluids,Fluids)||!ReservedBuildValues.SameTuneValues(engine.tune,Tune))return false;
            var current=engine.slots;
            if(current==null||current.Count!=bindings.Length)return false;
            for(int i=0;i<bindings.Length;i++)
                if(bindings[i]==null||current[i]==null||bindings[i].slot!=current[i].slot||bindings[i].partInstanceId!=current[i].partInstanceId)return false;
            return true;
        }
        internal bool Same(EngineRebuildEngineFacts other)
        {
            if(other==null||EngineId!=other.EngineId||ParentVehicleId!=other.ParentVehicleId||
                VehicleDefinitionId!=other.VehicleDefinitionId||StorageId!=other.StorageId||
                !ReservedBuildValues.SameFluidValues(Fluids,other.Fluids)||!ReservedBuildValues.SameTuneValues(Tune,other.Tune)||
                bindings.Length!=other.bindings.Length)return false;
            for(int i=0;i<bindings.Length;i++)
                if(bindings[i]==null||other.bindings[i]==null||bindings[i].slot!=other.bindings[i].slot||bindings[i].partInstanceId!=other.bindings[i].partInstanceId)return false;
            return true;
        }
    }

    internal sealed class EngineRebuildCarState
    {
        readonly SlotBinding[] bindings;
        internal readonly string CarId,VehicleId,EngineId,GarageJobId;
        internal readonly Tune Tune;
        internal readonly FluidState Fluids;
        internal readonly FuelState Fuel;
        internal readonly EngineRebuildJob Job;
        internal SlotBinding[] Bindings
            => bindings.Select(binding => binding == null ? null : new SlotBinding { slot = binding.slot, partInstanceId = binding.partInstanceId }).ToArray();

        internal EngineRebuildCarState(OwnedCar car)
        {
            CarId = car.instanceId;
            VehicleId = car.vehicleId;
            EngineId = car.engineAssemblyId;
            GarageJobId = car.garageJobId;
            bindings = (car.installed?.slots ?? new List<SlotBinding>())
                .Select(binding => binding == null ? null : new SlotBinding { slot = binding.slot, partInstanceId = binding.partInstanceId })
                .ToArray();
            Tune = car.tune?.Copy();
            Fluids = car.fluids?.Copy();
            Fuel = car.fuel?.Copy();
            Job = EngineRebuildQuote.Copy(car.engineRebuild);
        }

        internal bool Matches(OwnedCar car)
        {
            if (car == null || CarId != car.instanceId || VehicleId != car.vehicleId ||
                EngineId != car.engineAssemblyId || GarageJobId != car.garageJobId ||
                !EngineRebuildQuote.SameJob(Job, car.engineRebuild) ||
                !ReservedBuildValues.SameFluidValues(Fluids, car.fluids) ||
                !ReservedBuildValues.SameTuneValues(Tune, car.tune) ||
                !EngineRebuildPlan.SameFuel(Fuel, car.fuel)) return false;

            var current = car.installed?.slots;
            if (current == null || current.Count != bindings.Length) return false;
            for (int i = 0; i < bindings.Length; i++)
            {
                if (bindings[i] == null || current[i] == null ||
                    bindings[i].slot != current[i].slot || bindings[i].partInstanceId != current[i].partInstanceId)
                    return false;
            }
            return true;
        }

        internal bool Same(EngineRebuildCarState other)
        {
            if (other == null || CarId != other.CarId || VehicleId != other.VehicleId ||
                EngineId != other.EngineId || GarageJobId != other.GarageJobId ||
                !EngineRebuildQuote.SameJob(Job, other.Job) ||
                !ReservedBuildValues.SameFluidValues(Fluids, other.Fluids) ||
                !ReservedBuildValues.SameTuneValues(Tune, other.Tune) ||
                !EngineRebuildPlan.SameFuel(Fuel, other.Fuel) || bindings.Length != other.bindings.Length)
                return false;
            for (int i = 0; i < bindings.Length; i++)
            {
                if (bindings[i] == null || other.bindings[i] == null ||
                    bindings[i].slot != other.bindings[i].slot || bindings[i].partInstanceId != other.bindings[i].partInstanceId)
                    return false;
            }
            return true;
        }

        bool SameBindings(OwnedCar car)
        {
            var current = car.installed?.slots;
            if (current == null || current.Count != bindings.Length) return false;
            for (int i = 0; i < bindings.Length; i++)
            {
                if (bindings[i] == null || current[i] == null ||
                    bindings[i].slot != current[i].slot || bindings[i].partInstanceId != current[i].partInstanceId)
                    return false;
            }
            return true;
        }

        internal void ApplyOnlyChanges(OwnedCar car)
        {
            if (!SameBindings(car)) car.installed.slots = Bindings.ToList();
            if (!EngineRebuildQuote.SameJob(car.engineRebuild, Job)) car.engineRebuild = EngineRebuildQuote.Copy(Job);
            if (!ReservedBuildValues.SameTuneValues(car.tune, Tune)) car.tune = Tune?.Copy();
            if (!ReservedBuildValues.SameFluidValues(car.fluids, Fluids)) car.fluids = Fluids?.Copy();
            if (!EngineRebuildPlan.SameFuel(car.fuel, Fuel)) car.fuel = Fuel?.Copy();
        }
    }

    internal sealed class EngineRebuildQuote
    {
        readonly EngineRebuildTargetFact[] targets;
        readonly EngineRebuildSupplyRequirement[] supplies;
        readonly PartInstance[] parts;
        internal readonly EngineRebuildCommandKind Kind;
        internal readonly string CarId, EngineId;
        internal readonly long IssuedUtcTicks, ExpiresUtcTicks, OwnerRevision, StorageCommit;
        internal readonly int Price, ExpressFee, Cash;
        internal readonly long LastEconomyUtcTicks;
        internal readonly EngineRebuildJob JobSnapshot;
        internal readonly OperatingPolicy PolicySnapshot;
        internal readonly EngineRebuildCarState CarFacts;
        internal readonly EngineRebuildEngineFacts EngineFacts;
        internal readonly EngineRebuildCartFacts CartFacts;
        internal readonly string FilterDefinitionId,FilterPartId;
        internal EngineRebuildTargetFact[] Targets=>(EngineRebuildTargetFact[])targets.Clone();
        internal EngineRebuildSupplyRequirement[] Supplies=>(EngineRebuildSupplyRequirement[])supplies.Clone();

        internal EngineRebuildQuote(EngineRebuildCommandKind kind,string carId,string engineId,long issued,long expires,
            long revision,long storageCommit,int price,int expressFee,int cash,long lastEconomy,
            EngineRebuildJob job,IEnumerable<PartInstance> parts,OperatingPolicy policy=null,IEnumerable<EngineRebuildSupplyRequirement> supplies=null,
            EngineRebuildCarState carFacts=null,EngineRebuildEngineFacts engineFacts=null,EngineRebuildCartFacts cartFacts=null,
            string filterDefinitionId=null,string filterPartId=null)
        {
            Kind=kind;CarId=carId;EngineId=engineId;IssuedUtcTicks=issued;ExpiresUtcTicks=expires;
            OwnerRevision=revision;StorageCommit=storageCommit;Price=price;ExpressFee=expressFee;
            Cash=cash;LastEconomyUtcTicks=lastEconomy;JobSnapshot=Copy(job);
            PolicySnapshot=CopyPolicy(policy);
            CarFacts=carFacts;EngineFacts=engineFacts;CartFacts=cartFacts;FilterDefinitionId=filterDefinitionId;FilterPartId=filterPartId;
            targets=(job?.targets??new List<EngineRebuildTarget>()).Select((target,index)=>new EngineRebuildTargetFact(index,target)).ToArray();
            this.supplies=(supplies??Array.Empty<EngineRebuildSupplyRequirement>()).ToArray();
            this.parts=(parts??Array.Empty<PartInstance>()).Select(part=>part?.Copy()).ToArray();
        }
        internal long ReadyUtcTicks=>JobSnapshot?.readyUtcTicks??0;
        internal int TargetCount=>targets.Length;
        internal EngineRebuildJob JobCopy=>Copy(JobSnapshot);
        internal PartInstance[] PartCopies=>parts.Select(part=>part?.Copy()).ToArray();
        internal bool SameReview(EngineRebuildQuote other)
        {
            if (other == null || Kind != other.Kind || CarId != other.CarId || EngineId != other.EngineId || Price != other.Price ||
                IssuedUtcTicks != other.IssuedUtcTicks || ExpiresUtcTicks != other.ExpiresUtcTicks || ExpressFee != other.ExpressFee ||
                Cash != other.Cash || LastEconomyUtcTicks != other.LastEconomyUtcTicks ||
                FilterDefinitionId != other.FilterDefinitionId || FilterPartId != other.FilterPartId ||
                !SameJob(JobSnapshot, other.JobSnapshot) || targets.Length != other.targets.Length ||
                parts.Length != other.parts.Length || supplies.Length != other.supplies.Length ||
                !SamePolicy(PolicySnapshot, other.PolicySnapshot)) return false;
            if (CarFacts != null && !CarFacts.Same(other.CarFacts)) return false;
            if (EngineFacts != null && !EngineFacts.Same(other.EngineFacts)) return false;
            if (CartFacts != null && !CartFacts.Same(other.CartFacts)) return false;

            for (int i = 0; i < targets.Length; i++)
            {
                var left = targets[i];
                var right = other.targets[i];
                if (left.Order != right.Order || left.PartId != right.PartId ||
                    left.DefinitionId != right.DefinitionId || left.Replace != right.Replace) return false;
            }
            for (int i = 0; i < parts.Length; i++)
                if (!SamePart(parts[i], other.parts[i])) return false;
            for (int i = 0; i < supplies.Length; i++)
            {
                var left = supplies[i];
                var right = other.supplies[i];
                if (left.Order != right.Order || left.DefinitionId != right.DefinitionId || left.Units != right.Units ||
                    left.BasePrice != right.BasePrice || left.Quantity != right.Quantity || left.Cost != right.Cost ||
                    left.Fee != right.Fee || left.LocalUnits != right.LocalUnits || left.ExpressUnits != right.ExpressUnits ||
                    !left.Stock.Same(right.Stock))
                    return false;
            }
            return true;
        }
        internal bool MatchesPolicy(OperatingPolicy policy)=>SamePolicy(PolicySnapshot,policy);
        internal static OperatingPolicy CopyPolicy(OperatingPolicy policy)
        {
            if (policy == null) return null;
            return new OperatingPolicy
            {
                id = policy.id,
                version = policy.version,
                quoteSeconds = policy.quoteSeconds,
                fuelPerLitre = policy.fuelPerLitre,
                oilPerLitre = policy.oilPerLitre,
                coolantPerLitre = policy.coolantPerLitre,
                clutchOilPerLitre = policy.clutchOilPerLitre,
                vehicleInspectionFee = policy.vehicleInspectionFee,
                repairLabour = policy.repairLabour,
                oilChangeLabour = policy.oilChangeLabour,
                coolantFlushLabour = policy.coolantFlushLabour,
                rebuildBaseLabour = policy.rebuildBaseLabour,
                rebuildPerCylinder = policy.rebuildPerCylinder,
                repairPriceFraction = policy.repairPriceFraction,
                dealerSpread = policy.dealerSpread,
                newVehiclePremium = policy.newVehiclePremium,
                recoverySeconds = policy.recoverySeconds,
                recoveryReward = policy.recoveryReward,
                recoveryCashLimit = policy.recoveryCashLimit
            };
        }

        static bool SamePolicy(OperatingPolicy left, OperatingPolicy right)
        {
            if (left == null || right == null) return left == right;
            return left.id == right.id && left.version == right.version && left.quoteSeconds == right.quoteSeconds &&
                left.fuelPerLitre == right.fuelPerLitre && left.oilPerLitre == right.oilPerLitre &&
                left.coolantPerLitre == right.coolantPerLitre && left.clutchOilPerLitre == right.clutchOilPerLitre &&
                left.vehicleInspectionFee == right.vehicleInspectionFee && left.repairLabour == right.repairLabour &&
                left.oilChangeLabour == right.oilChangeLabour && left.coolantFlushLabour == right.coolantFlushLabour &&
                left.rebuildBaseLabour == right.rebuildBaseLabour && left.rebuildPerCylinder == right.rebuildPerCylinder &&
                left.repairPriceFraction == right.repairPriceFraction && left.dealerSpread == right.dealerSpread &&
                left.newVehiclePremium == right.newVehiclePremium && left.recoverySeconds == right.recoverySeconds &&
                left.recoveryReward == right.recoveryReward && left.recoveryCashLimit == right.recoveryCashLimit;
        }
        internal static EngineRebuildJob Copy(EngineRebuildJob job)
        {
            if (job == null) return null;
            return new EngineRebuildJob
            {
                active = job.active,
                id = job.id,
                engineId = job.engineId,
                startedUtcTicks = job.startedUtcTicks,
                readyUtcTicks = job.readyUtcTicks,
                paidPrice = job.paidPrice,
                targets = (job.targets ?? new List<EngineRebuildTarget>())
                    .Select(target => target == null ? null : new EngineRebuildTarget
                    {
                        partId = target.partId,
                        definitionId = target.definitionId,
                        replace = target.replace
                    }).ToList()
            };
        }
        internal static bool SameJob(EngineRebuildJob a,EngineRebuildJob b)
        {
            if(ReferenceEquals(a,b))return true;if(a==null||b==null)return false;
            if(a.active!=b.active||a.id!=b.id||a.engineId!=b.engineId||a.startedUtcTicks!=b.startedUtcTicks||
                a.readyUtcTicks!=b.readyUtcTicks||a.paidPrice!=b.paidPrice||a.targets==null||b.targets==null||a.targets.Count!=b.targets.Count)return false;
            for(int i=0;i<a.targets.Count;i++)if(a.targets[i]==null||b.targets[i]==null||a.targets[i].partId!=b.targets[i].partId||
                a.targets[i].definitionId!=b.targets[i].definitionId||a.targets[i].replace!=b.targets[i].replace)return false;
            return true;
        }
        internal static bool SamePart(PartInstance a,PartInstance b)
            =>ReservedBuildValues.SameStoredPartValues(a,b);
    }

    internal sealed class EngineRebuildPartDelta
    {
        internal readonly int SourceOrder;
        internal readonly string PartId;
        internal readonly PartInstance Before,After;
        internal EngineRebuildPartDelta(int order,PartInstance before,PartInstance after)
        {SourceOrder=order;PartId=before?.instanceId??after?.instanceId;Before=before?.Copy();After=after?.Copy();}
    }

    internal sealed class EngineRebuildPlan
    {
        readonly EngineRebuildPartDelta[] parts;
        readonly CartApplySupplyDelta[] supplyDeltas;
        internal readonly EngineRebuildCommandKind Kind;
        internal readonly string CarId,OperationId,JobId;
        internal readonly long AcceptedUtcTicks,ExpectedOwnerRevision,ExpectedStorageCommit;
        internal readonly int Price,CashBefore,CashAfter;
        internal readonly long LastEconomyUtcTicksBefore,LastEconomyUtcTicksAfter;
        internal readonly EngineRebuildJob ExpectedJob,AfterJob;
        internal readonly FluidState FluidsBefore,FluidsAfter;
        internal readonly Tune TuneBefore,TuneAfter;
        internal readonly EngineRebuildCarState CarBefore,CarAfter;
        internal readonly EngineRebuildEngineFacts EngineFacts;
        internal readonly EngineRebuildCartFacts CartFacts;
        internal readonly string FilterDefinitionId,FilterPartId,OldestReceiptIdBefore;
        internal readonly string NextOldestReceiptIdBefore;
        internal readonly int ReceiptCountBefore;
        internal readonly long LatestReceiptRevisionBefore;
        internal readonly EngineRebuildSupplyRequirement[] SupplyRequirements;
        internal readonly OperatingPolicy Policy;
        internal readonly EconomyReceipt Receipt;
        internal EngineRebuildPartDelta[] Parts=>(EngineRebuildPartDelta[])parts.Clone();
        internal CartApplySupplyDelta[] SupplyDeltas=>(CartApplySupplyDelta[])supplyDeltas.Clone();
        internal EngineRebuildPlan(EngineRebuildCommandKind kind,string carId,string operationId,string jobId,long accepted,
            long revision,long storageCommit,int price,int cashBefore,int cashAfter,long economyBefore,long economyAfter,
            EngineRebuildJob expectedJob,EngineRebuildJob afterJob,FluidState fluidsBefore,FluidState fluidsAfter,
            Tune tuneBefore,Tune tuneAfter,EngineRebuildCarState carBefore,EngineRebuildCarState carAfter,
            EngineRebuildEngineFacts engineFacts,EngineRebuildCartFacts cartFacts,
            IEnumerable<EngineRebuildPartDelta> parts,IEnumerable<CartApplySupplyDelta> supply,
            IEnumerable<EngineRebuildSupplyRequirement> supplyRequirements,string filterDefinitionId,string filterPartId,
            OperatingPolicy policy,
            int receiptCount,string oldestReceiptId,string nextOldestReceiptId,long latestReceiptRevision,
            EconomyReceipt receipt)
        {
            Kind=kind;CarId=carId;OperationId=operationId;JobId=jobId;AcceptedUtcTicks=accepted;
            ExpectedOwnerRevision=revision;ExpectedStorageCommit=storageCommit;Price=price;CashBefore=cashBefore;CashAfter=cashAfter;
            LastEconomyUtcTicksBefore=economyBefore;LastEconomyUtcTicksAfter=economyAfter;
            ExpectedJob=EngineRebuildQuote.Copy(expectedJob);AfterJob=EngineRebuildQuote.Copy(afterJob);
            FluidsBefore=fluidsBefore?.Copy();FluidsAfter=fluidsAfter?.Copy();TuneBefore=tuneBefore?.Copy();TuneAfter=tuneAfter?.Copy();
            CarBefore=carBefore;CarAfter=carAfter;
            EngineFacts=engineFacts;CartFacts=cartFacts;
            this.parts=(parts??Array.Empty<EngineRebuildPartDelta>()).ToArray();this.supplyDeltas=(supply??Array.Empty<CartApplySupplyDelta>()).ToArray();Receipt=receipt==null?null:CopyReceipt(receipt);
            SupplyRequirements=(supplyRequirements??Array.Empty<EngineRebuildSupplyRequirement>()).ToArray();FilterDefinitionId=filterDefinitionId;FilterPartId=filterPartId;
            Policy=policy==null?null:EngineRebuildQuote.CopyPolicy(policy);
            ReceiptCountBefore=receiptCount;OldestReceiptIdBefore=oldestReceiptId;NextOldestReceiptIdBefore=nextOldestReceiptId;
            LatestReceiptRevisionBefore=latestReceiptRevision;
        }
        static EconomyReceipt CopyReceipt(EconomyReceipt r)=>new EconomyReceipt{id=r.id,operation=r.operation,target=r.target,cashBefore=r.cashBefore,cashAfter=r.cashAfter,utcTicks=r.utcTicks,revision=r.revision,fuelAdded=r.fuelAdded,oilAdded=r.oilAdded,coolantAdded=r.coolantAdded,disposed=(string[])r.disposed.Clone(),retained=(string[])r.retained.Clone()};
        internal bool MatchesLive(PlayerProfile owner) => LiveChange(owner) == null;

        internal string LiveChange(PlayerProfile owner)
        {
            if (owner == null || owner.revision != ExpectedOwnerRevision || owner.storageCommit != ExpectedStorageCommit ||
                owner.cash != CashBefore || owner.lastEconomyUtcTicks != LastEconomyUtcTicksBefore)
                return "The reviewed balance or save changed.";
            var receipts = owner.economyReceipts;
            if (receipts == null || receipts.Count != ReceiptCountBefore ||
                (ReceiptCountBefore > 0 && (receipts[0]?.id != OldestReceiptIdBefore ||
                    receipts[receipts.Count - 1]?.revision != LatestReceiptRevisionBefore)) ||
                receipts.Any(item => item?.id == OperationId))
                return "The reviewed payment history changed.";
            if (!MatchesSupplyBefore(owner)) return "The available rebuild quantities changed.";
            if (CartFacts == null || !CartFacts.Matches(owner)) return "The saved cart reservation changed.";
            if (EngineFacts == null || !EngineFacts.Matches(owner, CarId)) return "The mounted engine changed.";
            if (!MatchesMarket(owner)) return "The reviewed rebuild stock or delivery terms changed.";
            if (owner.parts == null || owner.runCheckpoints?.Any(run => run == null || !run.settled) == true)
                return "Close the active run before changing the rebuild.";
            var car = owner.cars?.SingleOrDefault(item => item?.instanceId == CarId);
            if (car == null || !EngineRebuildQuote.SameJob(car.engineRebuild, ExpectedJob) ||
                !SameFluids(car.fluids, FluidsBefore) || !SameTune(car.tune, TuneBefore) ||
                (CarBefore != null && !CarBefore.Matches(car)))
                return "The reviewed car or rebuild order changed.";
            int appendOrder = owner.parts.Count;
            foreach (var delta in parts)
            {
                if (delta.Before == null)
                {
                    if (delta.SourceOrder != appendOrder++ || owner.parts.Any(part => part?.instanceId == delta.PartId))
                        return "The inventory changed before replacement parts could be acquired.";
                    continue;
                }
                if (delta.SourceOrder < 0 || delta.SourceOrder >= owner.parts.Count ||
                    !EngineRebuildQuote.SamePart(owner.parts[delta.SourceOrder], delta.Before))
                    return "The condition or order of a fitted component changed.";
            }
            return null;
        }
        internal void Apply(PlayerProfile owner)
        {
            if(!MatchesLive(owner))throw new InvalidOperationException("Rebuild owner changed before confirmed publication.");
            var car=owner.cars.Single(item=>item.instanceId==CarId);
            foreach(var delta in parts)
            {
                if(EngineRebuildQuote.SamePart(delta.Before,delta.After))continue;
                var existing=owner.parts.SingleOrDefault(item=>item?.instanceId==delta.PartId);
                if(delta.After==null){if(existing!=null)owner.parts.Remove(existing);}
                else if(existing==null)owner.parts.Add(delta.After.Copy());
                else {int index=owner.parts.IndexOf(existing);owner.parts[index]=delta.After.Copy();}
            }
            if(CarAfter!=null)CarAfter.ApplyOnlyChanges(car);else{car.engineRebuild=EngineRebuildQuote.Copy(AfterJob);car.fluids=FluidsAfter?.Copy();car.tune=TuneAfter?.Copy();}
            owner.cash=CashAfter;owner.lastEconomyUtcTicks=LastEconomyUtcTicksAfter;
            if(Receipt!=null){owner.economyReceipts.Add(CopyReceipt(Receipt));if(owner.economyReceipts.Count>256)owner.economyReceipts.RemoveAt(0);}
            ApplySupply(owner);
        }
        bool MatchesSupplyBefore(PlayerProfile owner)
        {
            var stock = owner.inventory.market.parts;
            var checkedRows = new HashSet<int>();
            foreach (var delta in supplyDeltas)
            {
                var positions = delta.Positions;
                if (delta.IsHold || positions.Length != 1 || positions[0] < 0 || positions[0] >= stock.Count)
                    return false;
                if (checkedRows.Add(positions[0]) && stock[positions[0]].units != delta.Before)
                    return false;
            }
            return true;
        }

        bool MatchesMarket(PlayerProfile owner)
        {
            if(SupplyRequirements==null)return false;
            var ledger=PartsMarket.Ledger.ForRebuildPreview(owner);
            foreach(var requirement in SupplyRequirements)
            {
                var definition=owner.catalog.Find(requirement.DefinitionId);
                if(definition==null)return false;
                var source=ledger.SourceWitness(definition);
                var current=new EngineRebuildStockFact(definition.id,owner.inventory.market.generation,source,
                    ledger.SourceCandidateDefinitionIds(definition,source.Definitions));
                if(!current.Same(requirement.Stock))return false;
            }
            return true;
        }
        void ApplySupply(PlayerProfile owner)
        {
            foreach(var group in supplyDeltas.GroupBy(delta=>delta.IsHold+":"+string.Join(",",delta.Positions)))
            {var rows=group.ToArray();var first=rows[0];if(first.Positions.Length!=1)throw new InvalidOperationException("Rebuild stock witness must identify exactly one durable row.");int position=first.Positions[0];int current=first.IsHold?owner.inventory.cart.supply[position].units:owner.inventory.market.parts[position].units;if(current!=first.Before)throw new InvalidOperationException("Rebuild supply row changed before publication.");for(int i=1;i<rows.Length;i++)if(rows[i-1].After!=rows[i].Before)throw new InvalidOperationException("Rebuild supply witness chain is inconsistent.");int after=rows[rows.Length-1].After;if(first.IsHold)owner.inventory.cart.supply[position].units=after;else owner.inventory.market.parts[position].units=after;}
        }
        internal static bool SameFluids(FluidState a,FluidState b)=>ReservedBuildValues.SameFluidValues(a,b);
        internal static bool SameTune(Tune a,Tune b)=>ReservedBuildValues.SameTuneValues(a,b);
        internal static bool SameFuel(FuelState a,FuelState b)=>a==null?b==null:b!=null&&a.litres==b.litres&&a.cumulativeUsedLitres==b.cumulativeUsedLitres&&a.flowLitresPerSecond==b.flowLitresPerSecond;
    }

    internal static class EngineRebuildCommand
    {
        internal static EngineRebuildQuote PreviewStart(PlayerProfile owner,OwnedCar inspectedCar,DateTime now,OperatingPolicy policy)
        {
            policy=policy??new OperatingPolicy();
            ValidateClock(now,owner,policy);
            if(owner==null||inspectedCar==null||owner.cars==null||!owner.cars.Any(car=>ReferenceEquals(car,inspectedCar)))throw new InvalidOperationException("Inspected service car is no longer owned.");
            var quote=EngineRebuilds.Preview(owner,inspectedCar,now.Ticks,policy);
            double capacity=MechanicsOwnership.Resolve(owner,inspectedCar,owner.catalog).spec.fluids.oilCapacityLitres;
            var filter=ServiceOperations.OilFilter(owner,inspectedCar);
            var filterBinding=inspectedCar.installed.slots.FirstOrDefault(binding=>binding?.slot==PartCategory.OilFilter.ToString());
            var filterPart=filterBinding==null?null:owner.parts.SingleOrDefault(part=>part?.instanceId==filterBinding.partInstanceId);
            var parts=CaptureFittedParts(owner,inspectedCar);
            var supplies=BuildSupplyRequirements(owner,inspectedCar,quote);
            var engine=owner.engines?.SingleOrDefault(value=>value?.instanceId==inspectedCar.engineAssemblyId);
            if(engine==null||engine.parentVehicleId!=inspectedCar.instanceId)
                throw new InvalidOperationException("Mounted engine placement changed.");
            return new EngineRebuildQuote(EngineRebuildCommandKind.Start,inspectedCar.instanceId,quote.engineId,now.Ticks,
                checked(now.Ticks+TimeSpan.FromSeconds(policy.quoteSeconds).Ticks),owner.revision,owner.storageCommit,
                PaidEconomy.RebuildCost(quote.paidPrice,capacity,policy),supplies.Sum(item=>item.Fee),owner.cash,
                owner.lastEconomyUtcTicks,quote,parts,policy,supplies,new EngineRebuildCarState(inspectedCar),
                new EngineRebuildEngineFacts(engine),new EngineRebuildCartFacts(owner),filter.id,filterPart?.instanceId);
        }

        internal static EngineRebuildQuote PreviewCollect(PlayerProfile owner,string carId,DateTime now)
        {
            if(owner==null||now.Ticks<=0||now.Ticks>DateTime.MaxValue.Ticks-TimeSpan.TicksPerDay||now.Ticks<owner.lastEconomyUtcTicks)
                throw new InvalidOperationException("Rebuild clock is outside the saved time window.");
            RequireNoActiveRace(owner);
            var car=owner.cars?.SingleOrDefault(item=>item?.instanceId==carId)??throw new InvalidOperationException("Service vehicle no longer exists.");
            var job=car.engineRebuild;
            if(job==null||!job.active||EngineRebuilds.Validate(owner,car)!=null)throw new InvalidOperationException("Rebuild job changed or was already collected.");
            var engine=owner.engines?.SingleOrDefault(value=>value?.instanceId==car.engineAssemblyId);
            if(engine==null||engine.parentVehicleId!=car.instanceId)throw new InvalidOperationException("Mounted engine placement changed.");
            var parts=CaptureFittedParts(owner,car);
            return new EngineRebuildQuote(EngineRebuildCommandKind.Collect,carId,job.engineId,now.Ticks,DateTime.MaxValue.Ticks,
                owner.revision,owner.storageCommit,job.paidPrice,0,owner.cash,owner.lastEconomyUtcTicks,job,parts,null,null,
                new EngineRebuildCarState(car),new EngineRebuildEngineFacts(engine),new EngineRebuildCartFacts(owner),null,null);
        }

        internal static EngineRebuildPlan PrepareStart(PlayerProfile owner,EngineRebuildQuote accepted,DateTime acceptedAt,OperatingPolicy policy)
        {
            if(accepted==null||accepted.Kind!=EngineRebuildCommandKind.Start)throw new InvalidOperationException("Start quote is missing.");
            policy=policy??new OperatingPolicy();
            ValidateClock(acceptedAt,owner,policy);
            var current=PreviewStart(owner,owner?.cars?.SingleOrDefault(car=>car?.instanceId==accepted.CarId),new DateTime(accepted.IssuedUtcTicks,DateTimeKind.Utc),policy);
            if(!accepted.SameReview(current)||!accepted.MatchesPolicy(policy)||accepted.OwnerRevision!=owner.revision||accepted.StorageCommit!=owner.storageCommit||
                acceptedAt.Ticks<accepted.IssuedUtcTicks||acceptedAt.Ticks>=accepted.ExpiresUtcTicks)
                throw new InvalidOperationException("Rebuild quote changed or expired. Refresh the quote.");
            if(owner.cash<accepted.Price)throw new InvalidOperationException("Insufficient cash for quoted rebuild.");
            EngineRebuildJob job=accepted.JobCopy;long duration=job.readyUtcTicks-job.startedUtcTicks;
            job.id=MechanicsOwnership.NewId("rebuild");job.startedUtcTicks=acceptedAt.Ticks;
            job.readyUtcTicks=checked(acceptedAt.Ticks+duration);job.paidPrice=accepted.Price;
            string operationId=MechanicsOwnership.NewId("payment");
            var receipt=new EconomyReceipt{id=operationId,operation=PaymentKind.Rebuild.ToString(),target=accepted.CarId,
                cashBefore=owner.cash,cashAfter=checked(owner.cash-accepted.Price),utcTicks=acceptedAt.Ticks,
                revision=checked(owner.revision+1),fuelAdded=0,oilAdded=0,coolantAdded=0,disposed=Array.Empty<string>(),retained=Array.Empty<string>()};
            var deltas=BuildSupplyDeltas(owner,accepted);
            var car=owner.cars.Single(value=>value.instanceId==accepted.CarId);
            var beforeParts=new List<EngineRebuildPartDelta>();var sourceParts=accepted.PartCopies;
            for(int i=0;i<sourceParts.Length;i++){var source=sourceParts[i];int order=owner.parts.FindIndex(part=>part?.instanceId==source.instanceId);beforeParts.Add(new EngineRebuildPartDelta(order,source,source));}
            var beforeCar=new EngineRebuildCarState(car);var afterCar=CopyCar(car);afterCar.engineRebuild=EngineRebuildQuote.Copy(job);var afterFacts=new EngineRebuildCarState(afterCar);
            var receiptRows=owner.economyReceipts??new List<EconomyReceipt>();
            return new EngineRebuildPlan(EngineRebuildCommandKind.Start,accepted.CarId,operationId,job.id,acceptedAt.Ticks,
                owner.revision,owner.storageCommit,accepted.Price,owner.cash,receipt.cashAfter,owner.lastEconomyUtcTicks,acceptedAt.Ticks,
                null,job,car.fluids,car.fluids,car.tune,car.tune,beforeCar,afterFacts,accepted.EngineFacts,accepted.CartFacts,
                beforeParts,deltas,accepted.Supplies,
                accepted.FilterDefinitionId,accepted.FilterPartId,accepted.PolicySnapshot,receiptRows.Count,receiptRows.FirstOrDefault()?.id,
                receiptRows.Count>1?receiptRows[1]?.id:null,receiptRows.LastOrDefault()?.revision??0,receipt);
        }

        internal static EngineRebuildPlan PrepareCollect(PlayerProfile owner,EngineRebuildQuote accepted,DateTime acceptedAt)
        {
            if(accepted==null||accepted.Kind!=EngineRebuildCommandKind.Collect)throw new InvalidOperationException("Collect review is missing.");
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            if(acceptedAt.Kind!=DateTimeKind.Utc||acceptedAt.Ticks<=0||acceptedAt.Ticks>DateTime.MaxValue.Ticks-TimeSpan.TicksPerDay)
                throw new InvalidOperationException("Rebuild clock is outside the saved UTC time window.");
            RequireNoActiveRace(owner);
            if(acceptedAt.Ticks<accepted.IssuedUtcTicks||acceptedAt.Ticks<owner.lastEconomyUtcTicks)throw new InvalidOperationException("Rebuild collection clock moved backwards.");
            if(acceptedAt.Ticks<accepted.ReadyUtcTicks)throw new InvalidOperationException("Rebuild is still in progress.");
            var fresh=PreviewCollect(owner,accepted.CarId,new DateTime(accepted.IssuedUtcTicks,DateTimeKind.Utc));
            if(!accepted.SameReview(fresh)||accepted.OwnerRevision!=owner.revision||accepted.StorageCommit!=owner.storageCommit)
                throw new InvalidOperationException("Rebuild job or its fitted contents changed. Refresh the collection review.");
            var car=owner.cars.Single(value=>value.instanceId==accepted.CarId);
            var engine=owner.engines.SingleOrDefault(value=>value?.instanceId==car.engineAssemblyId);
            if(engine==null||engine.parentVehicleId!=car.instanceId)throw new InvalidOperationException("Mounted engine placement changed.");
            // This private owner-sized working set contains only the reviewed car,
            // its currently fitted roots, and its mounted engine. The catalogue and
            // read-only inventory metadata are borrowed; no whole profile is copied.
            var beforeParts=owner.parts.Select((part,index)=>new {Part=part,Index=index})
                .Where(value=>value.Part!=null&&car.installed.slots.Any(binding=>binding?.partInstanceId==value.Part.instanceId))
                .Select(value=>new EngineRebuildPartDelta(value.Index,value.Part,value.Part)).ToArray();
            var beforeById=beforeParts.ToDictionary(delta=>delta.PartId,delta=>delta.Before,StringComparer.Ordinal);
            var candidateParts=beforeParts.Select(delta=>delta.Before.Copy()).ToList();
            var candidateCar=CopyCar(car);
            var candidateEngine=CopyEngine(engine);
            var working=new PlayerProfile{catalog=owner.catalog,cash=owner.cash,revision=owner.revision,storageCommit=owner.storageCommit,
                lastEconomyUtcTicks=owner.lastEconomyUtcTicks,cars=new List<OwnedCar>{candidateCar},parts=candidateParts,
                engines=new List<EngineAssemblyInstance>{candidateEngine},inventory=new InventoryState(),looseEngineElements=new List<LooseEngineElement>(),
                economyReceipts=new List<EconomyReceipt>(),runCheckpoints=new List<RunCheckpoint>()};
            EngineRebuilds.Collect(working,accepted.CarId,accepted.JobSnapshot.id,acceptedAt.Ticks);
            var finalBuild=MechanicsOwnership.Resolve(working,candidateCar,owner.catalog);
            foreach(var part in working.parts.Where(part=>!beforeById.ContainsKey(part.instanceId)))
            {
                var definition=owner.catalog.Find(part.definitionId)
                    ??throw new InvalidOperationException("Rebuild replacement definition is unavailable.");
                EngineElements.Ensure(finalBuild.spec,definition,part);
            }
            var candidateById=working.parts.ToDictionary(part=>part.instanceId,part=>part,StringComparer.Ordinal);
            var deltas=new List<EngineRebuildPartDelta>();
            foreach(var before in beforeParts)
            {
                candidateById.TryGetValue(before.PartId,out var after);
                deltas.Add(new EngineRebuildPartDelta(before.SourceOrder,before.Before,after));
            }
            int appendOrder=owner.parts.Count;
            foreach(var part in working.parts.Where(part=>!beforeById.ContainsKey(part.instanceId)))deltas.Add(new EngineRebuildPartDelta(appendOrder++,null,part));
            return new EngineRebuildPlan(EngineRebuildCommandKind.Collect,accepted.CarId,MechanicsOwnership.NewId("rebuild-collect"),
                accepted.JobSnapshot.id,acceptedAt.Ticks,owner.revision,owner.storageCommit,0,owner.cash,owner.cash,
                owner.lastEconomyUtcTicks,owner.lastEconomyUtcTicks,car.engineRebuild,candidateCar.engineRebuild,
                car.fluids,candidateCar.fluids,car.tune,candidateCar.tune,new EngineRebuildCarState(car),new EngineRebuildCarState(candidateCar),
                accepted.EngineFacts,accepted.CartFacts,
                deltas,Array.Empty<CartApplySupplyDelta>(),Array.Empty<EngineRebuildSupplyRequirement>(),null,null,null,
                owner.economyReceipts?.Count??0,owner.economyReceipts?.FirstOrDefault()?.id,
                owner.economyReceipts!=null&&owner.economyReceipts.Count>1?owner.economyReceipts[1]?.id:null,
                owner.economyReceipts?.LastOrDefault()?.revision??0,null);
        }

        static OwnedCar CopyCar(OwnedCar source)=>new OwnedCar{instanceId=source.instanceId,chassisId=source.chassisId,engineAssemblyId=source.engineAssemblyId,
            garageJobId=source.garageJobId,installed=source.installed==null?null:new InstalledBuild{version=source.installed.version,instanceId=source.installed.instanceId,
                vehicleDefinitionId=source.installed.vehicleDefinitionId,slots=source.installed.slots.Select(binding=>binding==null?null:new SlotBinding{slot=binding.slot,partInstanceId=binding.partInstanceId}).ToList()},
            fuel=source.fuel?.Copy(),fuelInitialized=source.fuelInitialized,fluids=source.fluids?.Copy(),serviceHardwareVersion=source.serviceHardwareVersion,
            thermalUtcTicks=source.thermalUtcTicks,engineRebuild=EngineRebuildQuote.Copy(source.engineRebuild),massVersion=source.massVersion,vehicleId=source.vehicleId,
            customName=source.customName,usedHistory=source.usedHistory?.ToList(),tune=source.tune?.Copy(),paintHex=source.paintHex,presets=source.presets?.Select(value=>value?.Copy()).ToList()};
        static EngineAssemblyInstance CopyEngine(EngineAssemblyInstance source)=>new EngineAssemblyInstance{instanceId=source.instanceId,parentVehicleId=source.parentVehicleId,
            vehicleDefinitionId=source.vehicleDefinitionId,storageId=source.storageId,customName=source.customName,slots=source.slots?.Select(binding=>binding==null?null:new SlotBinding{slot=binding.slot,partInstanceId=binding.partInstanceId}).ToList(),
            fluids=source.fluids?.Copy(),tune=source.tune?.Copy()};
        static PartInstance[] CaptureFittedParts(PlayerProfile owner,OwnedCar car)
        {
            var ids=new HashSet<string>(car.installed.slots.Where(binding=>binding!=null).Select(binding=>binding.partInstanceId),StringComparer.Ordinal);
            var values=owner.parts.Where(part=>part!=null&&ids.Contains(part.instanceId)).ToArray();
            if(values.Length!=ids.Count)throw new InvalidOperationException("A fitted component changed or is missing.");
            return values.Select(part=>part.Copy()).ToArray();
        }
        static CartApplySupplyDelta[] BuildSupplyDeltas(PlayerProfile owner,EngineRebuildQuote accepted)
        {
            using(var state=CartApplyWorkingSet.OpenPayment(owner))
            {
                state.SetUsingCartReservation(false);
                var values=new List<CartApplySupplyDelta>();
                foreach(var requirement in accepted.Supplies)
                {
                    var definition=owner.catalog.Find(requirement.DefinitionId)
                        ??throw new InvalidOperationException("Rebuild supply definition changed.");
                    var receipt=state.Supply.Consume(definition,requirement.Units,false);
                    if(receipt.Quote.Cost!=requirement.Cost||receipt.Quote.Fee!=requirement.Fee||
                        receipt.Quote.LocalUnits!=requirement.LocalUnits||receipt.Quote.ExpressUnits!=requirement.ExpressUnits)
                        throw new InvalidOperationException("Rebuild supply aliases or cart holds changed. Refresh the quote.");
                    if(receipt.HoldDeltas.Length!=0)
                        throw new InvalidOperationException("Rebuild may not consume reserved stock.");
                    values.AddRange(receipt.StockDeltas);
                }
                return values.ToArray();
            }
        }
        static EngineRebuildSupplyRequirement[] BuildSupplyRequirements(PlayerProfile owner,OwnedCar car,EngineRebuildJob job)
        {
            var ledger=PartsMarket.Ledger.ForRebuildPreview(owner);
            var requirements=new List<EngineRebuildSupplyRequirement>();
            int order=0;
            foreach(var target in job.targets.Where(value=>value.replace))
            {
                var part=owner.parts.Single(value=>value.instanceId==target.partId);var d=owner.catalog.Find(part.definitionId);
                int units=InventoryUnits.Count(owner,car,d);
                var source=ledger.SourceWitness(d);
                var sourceCandidates=ledger.SourceCandidateDefinitionIds(d,source.Definitions);
                var quote=ledger.Take(d,units,d.price);
                requirements.Add(new EngineRebuildSupplyRequirement(order++,d,units,d.price,1,quote,
                    owner.inventory.market.generation,source,sourceCandidates));
            }
            var filter=ServiceOperations.OilFilter(owner,car);
            var filterSource=ledger.SourceWitness(filter);
            var filterCandidates=ledger.SourceCandidateDefinitionIds(filter,filterSource.Definitions);
            var filterQuote=ledger.Take(filter,1,filter.price);
            requirements.Add(new EngineRebuildSupplyRequirement(order,filter,1,filter.price,1,filterQuote,
                owner.inventory.market.generation,filterSource,filterCandidates));
            return requirements.ToArray();
        }
        static void ValidateClock(DateTime now,PlayerProfile owner,OperatingPolicy policy)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));policy=policy??new OperatingPolicy();policy.Validate();
            if(now.Kind!=DateTimeKind.Utc||now.Ticks<=0||now.Ticks>DateTime.MaxValue.Ticks-TimeSpan.TicksPerDay||now.Ticks<owner.lastEconomyUtcTicks)
                throw new InvalidOperationException("Rebuild clock is outside the saved UTC time window.");
            RequireNoActiveRace(owner);
        }

        static void RequireNoActiveRace(PlayerProfile owner)
        {
            if(owner?.runCheckpoints?.Any(run=>run!=null&&!run.settled)==true)
                throw new InvalidOperationException("Close the active run before starting or collecting a rebuild.");
        }
    }
}
