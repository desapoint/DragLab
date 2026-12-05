using System;
using System.Collections.Generic;
using System.Linq;
namespace DragLab.Domain.Mechanics
{
    [Serializable] public sealed class EngineRebuildTarget {public string partId, definitionId;public bool replace;}
    [Serializable] public sealed class EngineRebuildJob
    {
        public bool active; public string id, engineId;
        public long startedUtcTicks, readyUtcTicks;
        public int paidPrice;
        public List<EngineRebuildTarget> targets=new List<EngineRebuildTarget>();
    }
    public static class EngineElementService
    {
        public static int Price(PartDefinition d,ComponentCondition c){return InventoryPricing.NewUnit(d,c.elements.Length);}
        static PartInstance Installed(PlayerProfile p,OwnedCar car,string partId)
        {EngineRebuilds.RequireAvailable(car);var item=p.parts.Find(i=>i.instanceId==partId);if(item==null||!car.installed.slots.Any(s=>s.partInstanceId==partId)||item.condition.elements==null||item.condition.elements.Length==0)throw new InvalidOperationException("Individual part is no longer installed.");if(item.condition.failed)foreach(var e in item.condition.elements)e.health=0;return item;}
        public static void RefreshAggregate(ComponentCondition c)
        {if(c.elements==null||c.elements.Length==0)return;c.health=c.elements.Average(e=>e.health);c.failed=c.elements.All(e=>e.Failed);c.failureReason=c.failed?"All individual components unavailable":"";}
        internal static EngineElement MatchedMemberReplacement(PartDefinition definition,PartDefinition spareDefinition,EngineElement old,LooseEngineElement unit)
        {
            if(spareDefinition==null||spareDefinition.category!=definition.category||spareDefinition.fitment!=definition.fitment||spareDefinition.id!=definition.id||!EngineElements.MatchesCategory(definition.category,unit.element)||unit.element.role!=old.role||unit.element.Failed)
                throw new InvalidOperationException("Spare needs the same matched specification and role; mixed piston masses/profiles require a complete matched kit.");
            var replacement=unit.element.Copy();replacement.cylinder=old.cylinder;replacement.valve=old.valve;return replacement;
        }
        public static void Replace(PlayerProfile p,string carId,string partId,string elementId,string spareId=null)
        {
            var car=p.cars.Find(c=>c.instanceId==carId);var item=Installed(p,car,partId);if(p.catalog.Find(item.definitionId).category==PartCategory.Tires)throw new InvalidOperationException("Use per-corner tire replacement instead of generic engine-element service.");if(p.catalog.Find(item.definitionId).category==PartCategory.Wheels){int corner=Array.FindIndex(item.condition.elements,e=>e.id==elementId);if(corner<0)throw new InvalidOperationException("Wheel position changed.");var unit=spareId==null?InventoryUnits.Buy(p,carId,WheelFitments.DefinitionId(item,corner),"wheel"):p.looseEngineElements.Find(u=>u.element.id==spareId);if(unit==null||p.catalog.Find(unit.definitionId)?.category!=PartCategory.Wheels)throw new InvalidOperationException("Choose an owned compatible wheel.");InventoryUnits.Install(p,carId,unit.element.id,"wheel:"+corner);return;}ReplacePack(p,item,elementId,spareId);
        }
        internal static void Replace(ICartApplyState state,string carId,PartInstance sourcePart,string elementId,LooseEngineElement sourceUnit,CartApplyIdentityRef unitIdentity,int rowIndex,int quantityOrdinal,PartMoveMemberPolicy memberPolicy,bool useProjectedPosition=false,bool preserveFailedPackHistory=false)
        {
            var car=state.FindCarState(carId);
            EngineRebuilds.RequireAvailable(car!=null,car?.GarageJobId,car!=null&&car.RebuildActive);
            var partIdentity=sourcePart==null?CartApplyIdentityRef.Existing(null):state.IsCandidateCreated(sourcePart)?state.IdentityFromOwnedField(sourcePart.instanceId):CartApplyIdentityRef.Existing(sourcePart.instanceId);
            var part=sourcePart==null?null:state.FindPart(partIdentity);
            if(part==null||!car.Bindings.Any(s=>s.partInstanceId==part.instanceId)||part.condition.elements==null||part.condition.elements.Length==0)
                throw new InvalidOperationException("Individual part is no longer installed.");
            if(part.condition.failed&&!preserveFailedPackHistory)
            {
                part=state.EditPart(part);
                foreach(var e in part.condition.elements)e.health=0;
            }
            if(state.Catalog.FindDefinition(part.definitionId).category==PartCategory.Tires)throw new InvalidOperationException("Use per-corner tire replacement instead of generic engine-element service.");
            if(state.Catalog.FindDefinition(part.definitionId).category==PartCategory.Wheels)
            {
                int corner=Array.FindIndex(part.condition.elements,e=>e.id==elementId);
                if(corner<0)throw new InvalidOperationException("Wheel position changed.");
                throw new InvalidOperationException("Choose an owned compatible wheel.");
            }
            LooseEngineElement unit=sourceUnit;
            if(memberPolicy==PartMoveMemberPolicy.LegacyEnsure)
            {
                string externalId=unitIdentity.IsVirtual?state.OwnedFieldValue(unitIdentity):unitIdentity.ExistingId;
                unit=null;
                foreach(var candidate in state.UnitsInOrder)if(candidate.element.id==externalId){unit=candidate;break;}
            }
            unit=unit??state.FindUnit(unitIdentity);
            ReplaceMember(state,part,elementId,unit,unitIdentity,useProjectedPosition,preserveFailedPackHistory);
        }
        internal static void ReplaceStoredMember(ICartApplyState state,EngineAssemblyInstance engine,PartInstance sourcePart,
            string elementId,LooseEngineElement sourceUnit,CartApplyIdentityRef unitIdentity)
        {
            if(state==null||engine==null||sourcePart==null)throw new ArgumentNullException();
            if(!string.IsNullOrEmpty(engine.parentVehicleId))throw new InvalidOperationException("Detach the engine before editing its stored assembly.");
            var binding=engine.slots?.FirstOrDefault(row=>row!=null&&row.partInstanceId==sourcePart.instanceId);
            if(binding==null||sourcePart.location!=PartLocation.Assembly||sourcePart.ownerId!=engine.instanceId||sourcePart.slot!=binding.slot)
                throw new InvalidOperationException("Stored component placement is inconsistent.");
            if(sourcePart.condition?.elements==null||sourcePart.condition.elements.Length==0)
                throw new InvalidOperationException("Stored component changed; refresh the quote.");
            var part=state.FindPart(CartApplyIdentityRef.Existing(sourcePart.instanceId))
                ??throw new InvalidOperationException("Stored component changed; refresh the quote.");
            var unit=sourceUnit??state.FindUnit(unitIdentity);
            ReplaceMember(state,part,elementId,unit,unitIdentity,false,true);
        }

        // Shared no-cost member exchange used by owned and detached assemblies.
        // Callers prepare against CartApplyWorkingSet so failure leaves live data untouched.
        internal static void ReplaceMember(ICartApplyState state,PartInstance sourcePart,string elementId,
            LooseEngineElement sourceUnit,CartApplyIdentityRef unitIdentity,bool useProjectedPosition,bool preserveFailedPackHistory=false)
        {
            if(sourcePart==null||sourcePart.condition?.elements==null||sourcePart.condition.elements.Length==0)
                throw new InvalidOperationException("Individual part is no longer installed.");
            bool aggregateFailed=sourcePart.condition.failed;
            bool everyOriginalMemberFailed=sourcePart.condition.elements.All(element=>element!=null&&element.Failed);
            float aggregateHealth=sourcePart.condition.health;
            string aggregateFailureReason=sourcePart.condition.failureReason;
            var part=state.EditPart(sourcePart);
            if(part.condition.failed&&!preserveFailedPackHistory)foreach(var element in part.condition.elements)element.health=0;
            var requested=useProjectedPosition?state.IdentityFromOwnedField(elementId):CartApplyIdentityRef.Existing(elementId);
            var old=part.condition.elements.FirstOrDefault(element=>
                (useProjectedPosition||state.IsCandidateCreated(part)?state.IdentityFromOwnedField(element.id):CartApplyIdentityRef.Existing(element.id))==requested);
            if(old==null)throw new InvalidOperationException("Individual component changed; refresh the quote.");
            var unit=sourceUnit??state.FindUnit(unitIdentity);
            var definition=state.Catalog.FindDefinition(part.definitionId);
            var spareDefinition=unit==null?null:state.Catalog.FindDefinition(unit.definitionId);
            var replacement=MatchedMemberReplacement(definition,spareDefinition,old,unit);
            state.RemoveUnit(unit);
            int index=Array.IndexOf(part.condition.elements,old);
            state.AppendUnit(new LooseEngineElement{definitionId=part.definitionId,unitPrice=Price(definition,part.condition),element=old.Copy()});
            CartApplyWorkingSet.RecordPayableDisplacement(state,old.id);
            part=state.EditPart(part);part.condition.elements[index]=replacement;RefreshAggregate(part.condition);
            if(preserveFailedPackHistory&&aggregateFailed&&!everyOriginalMemberFailed)
            {
                part.condition.health=aggregateHealth;part.condition.failed=true;part.condition.failureReason=aggregateFailureReason;
            }
            part.condition.serviceCount++;part.condition.lastService="Individual "+old.role+" replaced / cylinder "+(old.cylinder+1);
        }
        public static void ReplaceStored(PlayerProfile p,string engineId,string partId,string elementId,string spareId=null)
        {
            var engine=AssemblyOperations.Stored(p,engineId);var item=p.parts.Find(i=>i.instanceId==partId);
            if(item==null||!engine.slots.Any(s=>s.partInstanceId==partId)||item.condition.elements.Length==0)throw new InvalidOperationException("Stored component changed; refresh the quote.");
            if(item.condition.failed)foreach(var e in item.condition.elements)e.health=0;
            ReplacePack(p,item,elementId,spareId);
        }
        static void ReplacePack(PlayerProfile p,PartInstance item,string elementId,string spareId)
        {
            var old=item.condition.elements.FirstOrDefault(e=>e.id==elementId);if(old==null)throw new InvalidOperationException("Individual component changed; refresh the quote.");
            var d=p.catalog.Find(item.definitionId);EngineElement replacement;
            if(spareId==null){int count=item.condition.elements.Length;int price=PartsMarket.Quote(p,d,count,true).cost;if(p.cash<price)throw new InvalidOperationException("Insufficient cash for this individual component.");PartsMarket.Consume(p,d,count,true);p.cash-=price;replacement=EngineElements.Create(d.category);replacement.id=MechanicsOwnership.NewId("element");replacement.role=old.role;replacement.cylinder=old.cylinder;replacement.valve=old.valve;}
            else {var loose=p.looseEngineElements.Find(e=>e.element.id==spareId);var source=loose==null?null:p.catalog.Find(loose.definitionId);if(source==null||source.category!=d.category||source.fitment!=d.fitment||source.id!=d.id||!EngineElements.MatchesCategory(d.category,loose.element)||loose.element.role!=old.role||loose.element.Failed)throw new InvalidOperationException("Spare needs the same matched specification and role; mixed piston masses/profiles require a complete matched kit.");replacement=loose.element.Copy();replacement.cylinder=old.cylinder;replacement.valve=old.valve;p.looseEngineElements.Remove(loose);}
            int index=Array.IndexOf(item.condition.elements,old);p.looseEngineElements.Add(new LooseEngineElement{definitionId=item.definitionId,unitPrice=Price(d,item.condition),element=old.Copy()});item.condition.elements[index]=replacement;RefreshAggregate(item.condition);item.condition.serviceCount++;item.condition.lastService="Individual "+old.role+" replaced / cylinder "+(old.cylinder+1);
        }
        public static int SalePrice(PlayerProfile p,LooseEngineElement e){return (int)Math.Floor(e.unitPrice*.45*e.element.health*(e.element.Failed?.1:1));}
        public static void Sell(PlayerProfile p,string id){var loose=p.looseEngineElements.Find(e=>e.element.id==id);if(loose==null)throw new InvalidOperationException("Individual spare already sold/moved.");int price=SalePrice(p,loose);p.cash=checked(p.cash+price);p.looseEngineElements.Remove(loose);p.inventory.dealer.Add(new DealerStock{isUnit=true,unit=loose,paidPrice=price});}
    }
    public static class EngineRebuilds
    {
        public static void RequireAvailable(OwnedCar c){if(c==null)throw new InvalidOperationException("Service vehicle no longer exists.");RequireAvailable(true,c.garageJobId,c.engineRebuild!=null&&c.engineRebuild.active);}
        internal static void RequireAvailable(bool carExists,string garageJobId,bool rebuildActive){if(!carExists)throw new InvalidOperationException("Service vehicle no longer exists.");if(!string.IsNullOrEmpty(garageJobId))throw new InvalidOperationException("Car and installed components reserved by garage job; claim or cancel it first.");if(rebuildActive)throw new InvalidOperationException("Engine reserved at rebuild shop; collect it before modifying/racing this car.");}
        public static bool Scope(PartCategory c){return PartSemantics.EngineInternal(c)||c==PartCategory.HeadIntake||c==PartCategory.Camshaft||c==PartCategory.Valves||c==PartCategory.ValveSprings||c==PartCategory.Followers||c==PartCategory.TimingDrive||c==PartCategory.PistonRings||c==PartCategory.CylinderBlock||c==PartCategory.Bearings||c==PartCategory.ValveSeals||c==PartCategory.OilPump;}
        public static EngineRebuildJob Quote(PlayerProfile p,OwnedCar car,long now,OperatingPolicy costs=null)
            => BuildQuote(p,car,now,costs,preview:false);

        internal static EngineRebuildJob Preview(PlayerProfile p,OwnedCar car,long now,OperatingPolicy costs)
            => BuildQuote(p,car,now,costs,preview:true);

        static EngineRebuildJob BuildQuote(PlayerProfile p,OwnedCar car,long now,OperatingPolicy costs,bool preview)
        {
            RequireAvailable(car);if(string.IsNullOrEmpty(car.engineAssemblyId))throw new InvalidOperationException("No engine attached to rebuild.");if(now<=0||now>DateTime.MaxValue.Ticks-TimeSpan.TicksPerDay)throw new ArgumentException("Invalid shop time.");
            var spec = p.catalog.Spec(car.vehicleId);
            var required=MechanicalCatalog.Slots(spec).Where(Scope);
            if(required.Any(c=>!car.installed.slots.Any(s=>s.slot==c.ToString())))throw new InvalidOperationException("Assemble missing engine components before requesting a rebuild.");
            var job=new EngineRebuildJob{active=true,id=preview?null:MechanicsOwnership.NewId("rebuild"),engineId=car.engineAssemblyId,startedUtcTicks=now};
            costs=costs??new OperatingPolicy();costs.Validate();int work=0;
            var supply = preview ? PartsMarket.Ledger.ForRebuildPreview(p) : new PartsMarket.Ledger(p);
            job.paidPrice=checked(costs.rebuildBaseLabour+spec.sound.cylinders*costs.rebuildPerCylinder);
            foreach(var binding in car.installed.slots){var part=p.parts.Find(i=>i.instanceId==binding.partInstanceId);var d=p.catalog.Find(part.definitionId);if(!Scope(d.category))continue;
                bool replace=part.condition.failed||part.condition.health<.35||part.condition.elements.Any(e=>e.Failed||e.fault==ElementFault.DroppedValve||e.fault==ElementFault.Seized||e.fault==ElementFault.WeakSpring);
                job.targets.Add(new EngineRebuildTarget{partId=part.instanceId,definitionId=part.definitionId,replace=replace});job.paidPrice=checked(job.paidPrice+(replace?supply.Take(d,InventoryUnits.Count(p,car,d),d.price).cost:(int)Math.Ceiling(d.price*(1-part.condition.health)*.5)));if(replace||part.condition.health<.9||EngineElements.NeedsService(part.condition))work++;
            }
            var filter=ServiceOperations.OilFilter(p,car);job.paidPrice+=supply.Take(filter,1,filter.price).cost;
            job.readyUtcTicks=checked(now+TimeSpan.TicksPerMinute*(5+work));return job;
        }
        public static void Start(PlayerProfile p,string carId,long now,OperatingPolicy costs=null)
        {var car=p.cars.Find(c=>c.instanceId==carId);var job=Quote(p,car,now,costs);if(p.cash<job.paidPrice)throw new InvalidOperationException("Insufficient cash for quoted rebuild.");foreach(var target in job.targets.Where(t=>t.replace)){var d=p.catalog.Find(target.definitionId);PartsMarket.Consume(p,d,InventoryUnits.Count(p,car,d));}PartsMarket.Consume(p,ServiceOperations.OilFilter(p,car),1);p.cash-=job.paidPrice;car.engineRebuild=job;}
        public static string Validate(PlayerProfile p,OwnedCar car)
        {var j=car.engineRebuild;if(j==null||!j.active)return null;if(string.IsNullOrEmpty(j.id)||j.engineId!=car.engineAssemblyId||j.paidPrice<0||j.startedUtcTicks<=0||j.readyUtcTicks<=j.startedUtcTicks||j.readyUtcTicks>DateTime.MaxValue.Ticks||j.targets==null||j.targets.Count==0||j.targets.Select(t=>t.partId).Distinct().Count()!=j.targets.Count)return "Invalid rebuild quote.";foreach(var t in j.targets)if(!car.installed.slots.Any(s=>s.partInstanceId==t.partId)||!p.parts.Any(i=>i.instanceId==t.partId&&i.definitionId==t.definitionId))return "Rebuild contents changed.";return null;}
        public static void Collect(PlayerProfile p,string carId,string jobId,long now)
        {
            var car=p.cars.Find(c=>c.instanceId==carId);var job=car==null?null:car.engineRebuild;
            if(job==null||!job.active||job.id!=jobId||Validate(p,car)!=null)throw new InvalidOperationException("Rebuild job changed or was already collected.");if(now<job.readyUtcTicks)throw new InvalidOperationException("Rebuild is still in progress.");
            var savedTune=car.tune.Copy();car.engineRebuild=null;
            foreach(var target in job.targets){var old=p.parts.Find(i=>i.instanceId==target.partId);if(target.replace){var item=new PartInstance{instanceId=MechanicsOwnership.NewId("part"),definitionId=target.definitionId};p.parts.Add(item);MechanicsOwnership.Replace(p,car,item,p.catalog);}else{var c=old.condition;c.health=Math.Max(c.health,.95f);c.failed=false;c.failureReason="";c.deposits=c.leakSeverity=c.adjustmentError=c.serviceWearRemainder=0;foreach(var e in c.elements){e.health=Math.Max(e.health,.95f);e.fault=ElementFault.None;e.severity=0;}c.serviceCount++;c.lastService="Shop engine rebuild / reconditioned";}}
            car.fluids.oilLitres=MechanicsOwnership.Resolve(p,car,p.catalog).spec.fluids.oilCapacityLitres;car.fluids.oilCondition=1;
            var filter=new PartInstance{instanceId=MechanicsOwnership.NewId("part"),definitionId=ServiceOperations.OilFilter(p,car).id};p.parts.Add(filter);MechanicsOwnership.Replace(p,car,filter,p.catalog);car.tune=savedTune;
        }
    }
}
