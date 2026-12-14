using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using DragLab.Data;
using DragLab.Infrastructure;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    public static class NativeSetupPreviewChecks
    {
        public static void Run(VehicleDefinition[] vehicles,Action<bool,string> check)
        {
            TireMemberProjectionChecks(vehicles,check);
            StagedNewPackOverlayChecks(vehicles, check);
            var catalog=new MechanicalCatalog(vehicles.Select(v=>v.spec));
            foreach(var vehicle in vehicles){
                var p=PlayerProfile.New(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);MechanicsOwnership.Ensure(p,catalog);p.cash=1000000;p.reputation=1000;
                VehicleCollection.Buy(p,catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});var car=p.SelectedCar;
                p.componentsPart(PartCategory.HeadIntake).condition.health=.65f;car.fuel.litres=7;car.fluids.oilLitres=2;car.fluids.coolantLitres=3;car.fluids.oilCondition=.5;
                foreach(SetupScope scope in Enum.GetValues(typeof(SetupScope))){
                    SavedSetups.Save(p,car.instanceId,"Café "+scope,scope);var saved=p.savedSetups.Last();saved.tune.driverMassKg+=20;saved.tune.launchRpm+=200;
                    string before=JsonUtility.ToJson(p);var preview=NativeSetupPreview.Capture(p,car,saved);
                    check(preview.Current!=null&&preview.Proposed!=null&&preview.Plan.Missing==0&&before==JsonUtility.ToJson(p),"Setup preview is complete and read-only: "+vehicle.spec.id+" / "+scope);
                    check(preview.Proposed.source.startingFuel.litres==7&&preview.Proposed.source.startingFluids.oilLitres==2&&preview.Proposed.source.startingFluids.oilCondition==.5&&preview.Proposed.source.components.Any(i=>i.definitionId==p.componentsPart(PartCategory.HeadIntake).definitionId&&i.condition.health==.65f),"Setup preview retains actual wear and liquids: "+vehicle.spec.id+" / "+scope);
                    var applied=JsonUtility.FromJson<PlayerProfile>(before);applied.catalog=catalog;foreach(var c in applied.cars)if(p.cars.Find(i=>i.instanceId==c.instanceId).engineRebuild==null)c.engineRebuild=null;SavedSetups.Apply(applied,car.instanceId,saved.id,p.revision,false,preview.Plan.cost);var expected=NativePartBrowser.Inspect(InspectionBuild.Capture(applied,applied.SelectedCar));
                    check(Math.Abs(expected.peakHp-preview.Proposed.peakHp)<1e-8&&Math.Abs(expected.vehicleMassKg-preview.Proposed.vehicleMassKg)<1e-8&&JsonUtility.ToJson(expected.source.build.tune)==JsonUtility.ToJson(preview.Proposed.source.build.tune),"Preview agrees with actual setup application and hardware limits: "+vehicle.spec.id+" / "+scope);
                    var query=new NativeSetupQuery{Search="café",Scope=NativeSetupQuery.ScopeName(scope)};check(query.Matches(saved,catalog)&&!new NativeSetupQuery{Search="not present"}.Matches(saved,catalog),"Setup search and scope match the saved metadata: "+vehicle.spec.id+" / "+scope);
                }
                var oem=p.componentsPart(PartCategory.HeadIntake);string upgraded=PartOperations.Buy(p,catalog,car.instanceId,catalog.Id(car.vehicleId,PartCategory.HeadIntake,1),true);SavedSetups.Save(p,car.instanceId,"Track build",SetupScope.WholeCar);var track=p.savedSetups.Last();PartOperations.Install(p,catalog,car.instanceId,oem.instanceId);
                var spare=p.parts.Find(i=>i.instanceId==upgraded);spare.condition.health=.61f;string state=JsonUtility.ToJson(p);var retained=NativeSetupPreview.Capture(p,car,track);
                check(retained.Proposed!=null&&retained.Plan.lines.Any(l=>l.itemId==upgraded&&!l.installed&&!l.purchase)&&retained.Proposed.source.components.Any(i=>i.instanceId==upgraded&&i.slot=="HeadIntake"&&i.condition.health==.61f)&&state==JsonUtility.ToJson(p),"Inventory preview projects the exact retained worn part into its slot: "+vehicle.spec.id);
                PartOperations.Sell(p,catalog,upgraded);state=JsonUtility.ToJson(p);var missing=NativeSetupPreview.Capture(p,car,track);
                check(missing.Proposed!=null&&missing.Plan.Missing==1&&missing.Plan.cost==PartsMarket.Quote(p,catalog.Find(track.parts.First(i=>i.slot=="HeadIntake").definitionId),1).cost&&state==JsonUtility.ToJson(p),"Missing hardware is a priced preview, never a granted asset: "+vehicle.spec.id);
                var bought=JsonUtility.FromJson<PlayerProfile>(state);bought.catalog=catalog;foreach(var c in bought.cars)if(p.cars.Find(i=>i.instanceId==c.instanceId).engineRebuild==null)c.engineRebuild=null;SavedSetups.Apply(bought,car.instanceId,track.id,p.revision,true,missing.Plan.cost);var real=NativePartBrowser.Inspect(InspectionBuild.Capture(bought,bought.SelectedCar));
                check(Math.Abs(real.peakHp-missing.Proposed.peakHp)<1e-8&&Math.Abs(real.vehicleMassKg-missing.Proposed.vehicleMassKg)<1e-8,"Missing-part curve matches the existing buy/apply transaction: "+vehicle.spec.id);
                p.cash=0;var unaffordable=NativeSetupPreview.Capture(p,car,track);check(unaffordable.Proposed!=null&&unaffordable.Plan.errors.Any(e=>e.Contains("Insufficient cash")),"Unaffordable setups remain inspectable with an explicit error: "+vehicle.spec.id);
            }
        }

        static void StagedNewPackOverlayChecks(VehicleDefinition[] vehicles, Action<bool, string> check)
        {
            var vehicle = vehicles.First(item => item.spec.id == "starter-hatch");
            var catalog = new MechanicalCatalog(vehicles.Select(item => item.spec));
            var owner = PlayerProfile.New(25122027);
            MechanicsOwnership.Ensure(owner, catalog);
            owner.cash = 1000000;
            owner.reputation = 1000;
            VehicleCollection.Buy(owner, catalog, new VehicleOffer { model = vehicle.spec.id, price = 1,
                reputation = 0, stock = vehicle.CreateStockTune(), paint = "#FFFFFF" });
            var car = owner.SelectedCar;
            var original = owner.componentsPart(PartCategory.Tires);
            var looseDefinition = catalog.Find(original.definitionId);
            var replacement = catalog.parts.First(part => part.category == PartCategory.Tires &&
                part.id != original.definitionId && catalog.Fits(vehicle.spec, part));
            var stock = PartsMarket.Stock(owner, replacement);
            stock.units = stock.initialUnits = 2;
            stock.discovered = true;
            const string retainedId = "setup-stage-loose-corner";
            AddTireUnit(owner, looseDefinition, retainedId, .73f, .27, 37500, 1820);
            string setupId = SavedSetups.Save(owner, car.instanceId, "Pack then corner", SetupScope.WholeCar);
            var tireSetup = owner.savedSetups.Single().parts.Single(part => part.slot == "Tires");
            tireSetup.definitionId = replacement.id;
            tireSetup.tireDefinitions = new[] { original.definitionId, replacement.id, replacement.id, replacement.id };

            var plan = SavedSetups.Preview(owner, car.instanceId, setupId);
            var expected = LegacyApplyWithExactTunes(owner, car.instanceId, setupId, true, plan.cost);
            MechanicsOwnership.Ensure(expected, catalog);
            string baseline = JsonUtility.ToJson(owner);
            var staged = SavedSetups.StageApply(owner, car.instanceId, setupId, owner.revision, true, out var generated, plan.cost);
            var binding = staged.Cars.Single().Bindings.Single(item => item.Slot == "Tires");
            var fitted = staged.Parts.Single(part => part.Identity == binding.PartId);
            var purchase = staged.Effects.Single();
            var retired = staged.Parts.Single(part => part.InstanceId == CartApplyIdentityRef.Existing(original.instanceId));
            var displaced = staged.Units.Single(unit => !unit.Deleted);
            var applied = expected.componentsPart(PartCategory.Tires);

            check(staged.Succeeded && staged.CashAfter == expected.cash && JsonUtility.ToJson(owner) == baseline &&
                binding.PartId.IsVirtual && fitted.DefinitionId == applied.definitionId &&
                fitted.OwnerId == CartApplyIdentityRef.Existing(car.instanceId) && fitted.Location == PartLocation.Vehicle &&
                purchase.Identity == binding.PartId && purchase.Quote.LocalUnits == 2 && purchase.Quote.ExpressUnits == 2 &&
                purchase.Quote.Fee == plan.deliveryFee && generated[binding.PartId.TokenOrdinal].StartsWith("part-", StringComparison.Ordinal),
                "Staged setup buys a complete replacement pack at the exact mixed-stock quote and binds it in the original car.");
            var newTires = fitted.Condition.Tires;
            check(retired.Location == PartLocation.Inventory && retired.Condition.Tires.Select(tire => tire.Id.ExistingId)
                    .SequenceEqual(original.condition.tires.Select(tire => tire.id)) &&
                staged.Units.Any(unit => unit.Deleted && unit.Identity == CartApplyIdentityRef.Existing(retainedId)) &&
                newTires[0].Id == CartApplyIdentityRef.Existing(retainedId) &&
                newTires[0].Health == applied.condition.tires[0].health &&
                newTires[0].ConsumedLife == applied.condition.tires[0].consumedLife &&
                newTires[0].DistanceM == applied.condition.tires[0].distanceM &&
                newTires.Skip(1).All(tire => tire.Id.IsVirtual && tire.Health == 1) &&
                displaced.Identity.IsVirtual && displaced.DefinitionId == replacement.id && displaced.Element.Health == 1 &&
                generated[displaced.Identity.TokenOrdinal].StartsWith("tire-", StringComparison.Ordinal),
                "Later corner fit consumes the exact worn unit and retains both the original pack and the displaced new tire.");
        }

        static void TireMemberProjectionChecks(VehicleDefinition[] vehicles,Action<bool,string> check)
        {
            var vehicle=vehicles.First(v=>v.spec.id=="starter-hatch");
            var catalog=new MechanicalCatalog(vehicles.Select(v=>v.spec));
            var p=PlayerProfile.New(25122026);MechanicsOwnership.Ensure(p,catalog);p.cash=1000000;p.reputation=1000;
            VehicleCollection.Buy(p,catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
            var car=p.SelectedCar;var wheels=p.componentsPart(PartCategory.Wheels);var tires=p.componentsPart(PartCategory.Tires);
            WheelFitments.Ensure(wheels);TireDynamics.Ensure(tires);
            var wheelOptions=catalog.parts.Where(d=>d.category==PartCategory.Wheels&&catalog.Fits(catalog.Spec(car.vehicleId),d)).ToArray();
            var tireOptions=catalog.parts.Where(d=>d.category==PartCategory.Tires&&catalog.Fits(catalog.Spec(car.vehicleId),d)).ToArray();
            if(wheelOptions.Length<2||tireOptions.Length<2)throw new InvalidOperationException("The starter setup preview fixture needs two compatible wheel and tire definitions.");
            var originalWheelIds=Enumerable.Range(0,4).Select(i=>WheelFitments.DefinitionId(wheels,i)).ToArray();
            var originalTireIds=Enumerable.Range(0,4).Select(i=>TireFitments.DefinitionId(tires,i)).ToArray();
            for(int i=0;i<4;i++){
                wheels.condition.elements[i].health=.91f-i*.07f;
                tires.condition.tires[i].health=.84f-i*.06f;tires.condition.tires[i].consumedLife=.11+i*.09;
                tires.condition.tires[i].temperatureC=33+i*4;tires.condition.tires[i].distanceM=4000+i*3000;
                tires.condition.tires[i].slipEnergyJ=700+i*500;tires.condition.tires[i].lastContactWorkJ=120+i*70;
            }
            car.fuel.litres=6.75;car.fluids.oilLitres=2.125;car.fluids.coolantLitres=3.375;
            car.fluids.oilCondition=.43;car.fluids.oilTemperatureC=87;car.fluids.oilPressureBar=1.21;
            car.fluids.oilConsumedLitres=.23;car.fluids.oilLeakedLitres=.14;car.fluids.coolantLostLitres=.31;
            string setupId=SavedSetups.Save(p,car.instanceId,"Mixed corner fitments",SetupScope.WholeCar);
            var setup=p.savedSetups.Single(s=>s.id==setupId);
            var wheelSetup=setup.parts.Single(s=>s.slot=="Wheels");var tireSetup=setup.parts.Single(s=>s.slot=="Tires");
            var wheelTargets=new string[4];var tireTargets=new string[4];
            for(int corner=0;corner<4;corner++){
                wheelTargets[corner]=ChooseTarget(wheelOptions,originalWheelIds[corner],corner==0?null:wheelTargets[corner-1]);
                tireTargets[corner]=ChooseTarget(tireOptions,originalTireIds[corner],corner==0?null:tireTargets[corner-1]);
            }
            wheelSetup.wheelDefinitions=wheelTargets;tireSetup.tireDefinitions=tireTargets;
            AddWheelUnit(p,wheelOptions.First(d=>d.id==wheelTargets[0]),"setup-preview-owned-wheel-0",.72f);
            AddWheelUnit(p,wheelOptions.First(d=>d.id==wheelTargets[1]),"setup-preview-owned-wheel-1",.64f);
            AddTireUnit(p,tireOptions.First(d=>d.id==tireTargets[0]),"setup-preview-owned-tire-0",.68f,.32,52000,8700);
            AddTireUnit(p,tireOptions.First(d=>d.id==tireTargets[1]),"setup-preview-owned-tire-1",.57f,.41,71000,12400);
            var stockedWheel=PartsMarket.Stock(p,p.catalog.Find(wheelTargets[2]));
            stockedWheel.units=stockedWheel.initialUnits=1;stockedWheel.discovered=true;
            var heldTire=p.catalog.Find(tireTargets[2]);var heldStock=PartsMarket.Stock(p,heldTire);heldStock.units=1;heldStock.initialUnits=1;heldStock.discovered=true;
            CartReservations.Capture(p,car.instanceId,new[]{new PartCartLine{action=CartAction.NewUnits,definitionId=heldTire.id,quantity=1}});
            string previewSource=JsonUtility.ToJson(p);var cache=new NativePartPreviewCache();var preview=NativeSetupPreview.Capture(p,car,setup,cache);
            check(previewSource==JsonUtility.ToJson(p),"Mixed wheel/tire setup preview leaves source assets and active cart hold unchanged.");
            var plan=preview.Plan;bool exactPlan=preview.Proposed!=null&&plan.tires.Count==8;
            for(int corner=0;corner<4;corner++)foreach(bool wheel in new[]{true,false}){
                string target=wheel?wheelTargets[corner]:tireTargets[corner];
                var line=plan.tires.SingleOrDefault(t=>t.corner==corner&&t.wheel==wheel);
                bool expectedOwned=corner<2;string expectedId="setup-preview-owned-"+(wheel?"wheel-":"tire-")+corner;
                exactPlan&=line!=null&&line.definitionId==target&&line.purchase!=expectedOwned&&line.itemId==(expectedOwned?expectedId:null)&&(expectedOwned?line.cost==0:line.cost>0);
            }
            check(exactPlan,"Mixed four-corner setup preview binds each retained member and each missing wheel/tire to the correct corner.");
            var current=preview.Current;int hits=cache.Hits;var cached=NativeSetupPreview.Capture(p,car,setup,cache);
            check(ReferenceEquals(current,cached.Current)&&cache.Hits>hits,"Setup preview reuses the cached current-car inspection for the same unchanged profile.");
            var expected=LegacyApplyWithExactTunes(p,car.instanceId,setupId,true,plan.cost);
            string heldCart=JsonUtility.ToJson(p.inventory.cart);p.inventory.market.index=null;string source=JsonUtility.ToJson(p);
            var staged=SavedSetups.StageApply(p,car.instanceId,setupId,p.revision,true,out var generatedIds,plan.cost);
            var stagedCar=staged.Cars.SingleOrDefault(value=>value.Identity==CartApplyIdentityRef.Existing(car.instanceId));
            bool stageLeftIndexCold=p.inventory.market.index==null;
            bool holdRemains=CartReservations.Active(p)&&CartReservations.Held(p,heldTire,true)==1;
            p.inventory.market.index=null;
            check(StagedCarMatches(stagedCar,expected.cars.Single(value=>value.instanceId==car.instanceId)),
                "Staged mixed setup matches the car's ordered bindings, tune, fuel and fluids.");
            check(StagedPartMembersMatch(staged,expected,p,generatedIds,"Wheels"),
                "Staged mixed setup matches exact wheel placements and condition.");
            check(StagedPartMembersMatch(staged,expected,p,generatedIds,"Tires"),
                "Staged mixed setup matches exact tire placements and condition.");
            var expectedPurchaseOrder=plan.lines.Where(line=>line.purchase).Select(line=>line.definitionId)
                .Concat(plan.tires.Where(line=>line.purchase).Select(line=>line.definitionId)).ToArray();
            var purchaseEffects=staged.Effects.Where(effect=>effect.Branch==CartApplyBranch.NewSet||effect.Branch==CartApplyBranch.NewUnits).ToArray();
            bool effectsOrdered=purchaseEffects.Select(effect=>effect.DefinitionId).SequenceEqual(expectedPurchaseOrder)&&
                purchaseEffects.Zip(purchaseEffects.Skip(1),(left,right)=>left.RowIndex<right.RowIndex).All(value=>value)&&
                purchaseEffects.Where(effect=>effect.DefinitionId==heldTire.id).All(effect=>effect.Quote!=null&&effect.Quote.LocalUnits==0&&effect.Quote.ExpressUnits>0);
            bool stagedParity=staged.Succeeded&&
                generatedIds!=null&&generatedIds.Length==staged.Identities.Length&&generatedIds.Distinct(StringComparer.Ordinal).Count()==generatedIds.Length&&
                generatedIds.All(id=>!string.IsNullOrEmpty(id)&&!p.parts.Any(value=>value.instanceId==id)&&!p.looseEngineElements.Any(value=>value.element?.id==id))&&
                staged.HasCashDelta&&staged.CashBefore==p.cash&&staged.CashAfter==expected.cash&&staged.CashDelta==expected.cash-p.cash&&
                effectsOrdered&&staged.SupplyDeltas.Length>0&&staged.SupplyDeltas.All(delta=>!delta.IsHold)&&stageLeftIndexCold&&
                JsonUtility.ToJson(p.inventory.cart)==heldCart&&holdRemains;
            check(stagedParity,"Staged whole-car setup matches legacy apply scope, engine ownership, ordered corner placements, retained identities, fluids, scoped supply and the untouched durable hold.");
            var actual=NativePartBrowser.Inspect(InspectionBuild.Capture(expected,expected.SelectedCar));
            var proposed=preview.Proposed;
            check(proposed.source.components.Select(part=>part.slot).SequenceEqual(plan.lines.Select(line=>line.category.ToString())),
                "Whole-car comparison preserves the blueprint's projected slot order.");
            check(Math.Abs(proposed.peakHp-actual.peakHp)<1e-8&&Math.Abs(proposed.peakTorque-actual.peakTorque)<1e-8&&
                  Math.Abs(proposed.vehicleMassKg-actual.vehicleMassKg)<1e-8&&
                  proposed.wheelRadiiIn.SequenceEqual(actual.wheelRadiiIn)&&proposed.wheelGripFactors.SequenceEqual(actual.wheelGripFactors)&&
                  proposed.warnings.Select(warning=>warning.title).SequenceEqual(actual.warnings.Select(warning=>warning.title)),
                "Mixed wheel and tire comparison matches applied performance, grip and warnings.");
            bool projection=preview.Proposed!=null&&JsonUtility.ToJson(preview.Proposed.source.startingFuel)==JsonUtility.ToJson(actual.source.startingFuel)&&
                JsonUtility.ToJson(preview.Proposed.source.startingFluids)==JsonUtility.ToJson(actual.source.startingFluids);
            foreach(string slot in new[]{"Wheels","Tires"}){
                var a=preview.Proposed.source.components.Single(c=>c.slot==slot);var b=actual.source.components.Single(c=>c.slot==slot);
                projection&=a.definitionId==b.definitionId;
                for(int corner=0;corner<4;corner++){
                    if(slot=="Wheels"){
                        var x=a.condition.elements[corner];var y=b.condition.elements[corner];
                        projection&=x.definitionId==y.definitionId&&x.health==y.health&&x.role==y.role&&x.cylinder==y.cylinder&&
                            ((corner<2&&x.id==y.id)||(corner>=2&&x.id.StartsWith("preview/setup/wheel/",StringComparison.Ordinal)));
                    }else{
                        var x=a.condition.tires[corner];var y=b.condition.tires[corner];
                        projection&=x.definitionId==y.definitionId&&x.health==y.health&&x.consumedLife==y.consumedLife&&
                            x.temperatureC==y.temperatureC&&x.distanceM==y.distanceM&&x.slipEnergyJ==y.slipEnergyJ&&x.lastContactWorkJ==y.lastContactWorkJ&&
                            ((corner<2&&x.id==y.id)||(corner>=2&&x.id.StartsWith("preview/setup/tire/",StringComparison.Ordinal)));
                    }
                }
            }
            check(projection,"Setup preview projects exact corner order, retained wear, purchased-member values, fuel and liquids from the applied build.");
            check(source==JsonUtility.ToJson(p),"Mixed wheel/tire setup preview leaves the source profile, retained inventory members and setup definition unchanged.");

            car.engineRebuild=new EngineRebuildJob{active=false};
            var inactive=NativeSetupPreview.Capture(p,car,setup);
            check(inactive.Proposed!=null&&inactive.Plan.errors.Count>0,
                "An inactive rebuild order keeps the same inspectable comparison and plan error.");
            car.engineRebuild.active=true;
            bool blocked=false;
            try{NativeSetupPreview.Capture(p,car,setup);}
            catch(InvalidOperationException error){blocked=error.Message.Contains("Engine reserved at rebuild shop");}
            check(blocked,"An active rebuild still prevents projecting individual replacements through the install primitive.");
        }

        static void AddWheelUnit(PlayerProfile p,PartDefinition definition,string id,float health)
        {
            var element=new WheelElement{id=id,definitionId=definition.id,role="wheel",cylinder=-1,valve=-1,health=health};
            p.looseEngineElements.Add(new LooseEngineElement{definitionId=definition.id,storageId=SharedInventory.Garage,
                unitPrice=InventoryPricing.NewUnit(definition,4),element=element});
        }
        static string ChooseTarget(PartDefinition[] options,string original,string previous)
            =>options.Select(d=>d.id).FirstOrDefault(id=>id!=original&&id!=previous)??options.Select(d=>d.id).First(id=>id!=original);

        static PlayerProfile LegacyApplyWithExactTunes(PlayerProfile owner, string carId, string setupId, bool buyMissing, int cost)
        {
            var reference = EngineWorkshop.Copy(owner);
            // Unity JSON instantiates a default AwdSpec for null. Restore the typed
            // inputs so the comparison measures the load, rather than the clone.
            reference.cars.Single(car => car.instanceId == carId).tune = owner.cars.Single(car => car.instanceId == carId).tune.Copy();
            reference.savedSetups.Single(setup => setup.id == setupId).tune = owner.savedSetups.Single(setup => setup.id == setupId).tune.Copy();
            SavedSetups.Apply(reference, carId, setupId, owner.revision, buyMissing, cost);
            return reference;
        }

        static bool StagedCarMatches(CartApplyCarSnapshot staged,OwnedCar expected)
        {
            if(staged==null||expected==null||staged.Deleted||staged.InstanceId!=CartApplyIdentityRef.Existing(expected.instanceId)||
                staged.EngineAssemblyId!=CartApplyIdentityRef.Existing(expected.engineAssemblyId)||staged.HasInstalledBuild!=(expected.installed!=null)||
                staged.FuelInitialized!=expected.fuelInitialized||!SnapshotFieldsMatch(expected.fuel,staged.Fuel)||
                !SnapshotFieldsMatch(expected.fluids,staged.Fluids)||!SnapshotFieldsMatch(expected.tune,staged.Tune))return false;
            var expectedBindings=expected.installed?.slots??new System.Collections.Generic.List<SlotBinding>();
            var stagedBindings=staged.Bindings??Array.Empty<CartApplyBindingSnapshot>();
            return expectedBindings.Count==stagedBindings.Length&&expectedBindings.Select((value,index)=>value!=null&&stagedBindings[index]!=null&&
                value.slot==stagedBindings[index].Slot&&CartApplyIdentityRef.Existing(value.partInstanceId)==stagedBindings[index].PartId).All(value=>value);
        }
        static bool StagedPartMembersMatch(OrderedCartApplyResult staged,PlayerProfile expected,PlayerProfile source,string[] generatedIds,string slot)
        {
            var expectedBinding=expected.SelectedCar.installed.slots.Single(value=>value.slot==slot);
            var expectedPart=expected.parts.Single(value=>value.instanceId==expectedBinding.partInstanceId);
            bool partExisted=source.parts.Any(value=>value.instanceId==expectedPart.instanceId);
            var actual=partExisted?staged.Parts.SingleOrDefault(value=>value.InstanceId==CartApplyIdentityRef.Existing(expectedPart.instanceId)):
                staged.Parts.SingleOrDefault(value=>!value.Deleted&&value.InsertionOrdinal>=0&&value.DefinitionId==expectedPart.definitionId&&
                    value.Location==PartLocation.Vehicle&&value.OwnerId==CartApplyIdentityRef.Existing(expected.SelectedCar.instanceId)&&value.Slot==slot);
            if(actual==null||actual.Deleted||actual.Condition==null)return false;
            if(slot=="Wheels"){
                var elements=expectedPart.condition.elements;var result=actual.Condition.Elements;
                return elements.Length==result.Length&&elements.Select((value,index)=>IdentityMatches(source,value.id,result[index].Id,generatedIds)&&value.definitionId==result[index].DefinitionId&&
                    value.health==result[index].Health&&value.fault==result[index].Fault&&value.severity==result[index].Severity&&value.role==result[index].Role&&
                    value.cylinder==result[index].Cylinder&&value.valve==result[index].Valve).All(value=>value);
            }
            var tires=expectedPart.condition.tires;var stagedTires=actual.Condition.Tires;
            return tires.Length==stagedTires.Length&&tires.Select((value,index)=>IdentityMatches(source,value.id,stagedTires[index].Id,generatedIds)&&value.definitionId==stagedTires[index].DefinitionId&&
                value.health==stagedTires[index].Health&&value.failed==stagedTires[index].TireFailed&&value.failureReason==stagedTires[index].FailureReason&&
                value.role==stagedTires[index].Role&&value.consumedLife==stagedTires[index].ConsumedLife&&value.distanceM==stagedTires[index].DistanceM&&
                value.temperatureC==stagedTires[index].TemperatureC&&value.slipEnergyJ==stagedTires[index].SlipEnergyJ&&
                value.lastContactWorkJ==stagedTires[index].LastContactWorkJ&&value.runningSeconds==stagedTires[index].RunningSeconds).All(value=>value);
        }
        static bool IdentityMatches(PlayerProfile source,string expectedId,CartApplyIdentityRef actual,string[] generatedIds)
        {
            bool existed=source.parts.Any(part=>(part.condition?.elements??Array.Empty<EngineElement>()).Any(element=>element?.id==expectedId)||
                (part.condition?.tires??Array.Empty<TireCondition>()).Any(tire=>tire?.id==expectedId))||
                source.looseEngineElements.Any(unit=>unit.element?.id==expectedId);
            return existed?(!actual.IsVirtual&&actual.ExistingId==expectedId):actual.IsVirtual&&actual.TokenOrdinal>=0&&
                generatedIds!=null&&actual.TokenOrdinal<generatedIds.Length&&!string.IsNullOrEmpty(generatedIds[actual.TokenOrdinal]);
        }
        static bool SnapshotFieldsMatch(object source,object snapshot)
        {
            if(source==null||snapshot==null)return source==null&&snapshot==null;
            foreach(var target in snapshot.GetType().GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)){
                if(target.Name.Contains("k__BackingField"))continue;
                string sourceName=char.ToLowerInvariant(target.Name[0])+target.Name.Substring(1);
                var input=source.GetType().GetField(sourceName,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
                if(input==null)throw new InvalidOperationException("Missing source field for " + target.Name + ".");
                object expected=input.GetValue(source),actual=target.GetValue(snapshot);
                if(expected==null||actual==null){if(expected!=actual)throw new InvalidOperationException("Null mismatch for " + target.Name + ".");continue;}
                if(expected is AwdSpec awd&&actual is CartApplyAwdSnapshot awdSnapshot){if(!SnapshotFieldsMatch(awd,awdSnapshot))return false;continue;}
                if(!expected.Equals(actual))throw new InvalidOperationException(target.Name + " differs: expected " + expected + " · actual " + actual);
            }
            return true;
        }
        static void AddTireUnit(PlayerProfile p,PartDefinition definition,string id,float health,double life,double distance,double slip)
        {
            var tire=new TireCondition{id=id,definitionId=definition.id,role="tire",cylinder=-1,valve=-1,health=health,
                consumedLife=life,distanceM=distance,temperatureC=51,slipEnergyJ=slip,lastContactWorkJ=slip*.3,runningSeconds=8100};
            p.looseEngineElements.Add(new LooseEngineElement{definitionId=definition.id,storageId=SharedInventory.Garage,
                unitPrice=InventoryPricing.NewUnit(definition,4),tireUnit=true,element=tire});
        }
        public static void LoadChecks(VehicleDefinition[] vehicles,Action<bool,string> check)
        {
            var catalog=new MechanicalCatalog(vehicles.Select(v=>v.spec));
            foreach(var vehicle in vehicles){
                var p=PlayerProfile.New(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);MechanicsOwnership.Ensure(p,catalog);p.cash=1000000;p.reputation=1000;VehicleCollection.Buy(p,catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});var car=p.SelectedCar;
                p.componentsPart(PartCategory.HeadIntake).condition.health=.61f;car.fuel.litres=7;car.fluids.oilLitres=2;car.fluids.coolantLitres=3;
                foreach(SetupScope scope in Enum.GetValues(typeof(SetupScope))){
                    string id=SavedSetups.Save(p,car.instanceId,"Load "+scope,scope);p.savedSetups.Last().tune.launchRpm+=100;
                    string before=JsonUtility.ToJson(p);var quote=NativeSetupLoadQuote.Capture(p,id);quote.Validate(p);
                    check(before==JsonUtility.ToJson(p)&&!quote.BuyMissing&&quote.Cost==0,"Review captures the real scope without changing assets: "+vehicle.spec.id+" / "+scope);
                    var staged=SavedSetups.StageApply(p,quote.CarId,quote.SetupId,quote.Revision,quote.BuyMissing,out var generatedIds,quote.Cost);
                    PlayerProfile committed;string error;bool ok=MechanicsTransactions.Try(p,catalog,p.revision,q=>SavedSetups.Apply(q,quote.CarId,quote.SetupId,quote.Revision,quote.BuyMissing,quote.Cost),q=>false,out committed,out error);
                    check(!ok&&before==JsonUtility.ToJson(p),"Failed durable setup publication retains the entire current build: "+vehicle.spec.id+" / "+scope);
                    ok=MechanicsTransactions.Try(p,catalog,p.revision,q=>SavedSetups.Apply(q,quote.CarId,quote.SetupId,quote.Revision,quote.BuyMissing,quote.Cost),q=>true,out committed,out error);
                    check(ok&&committed.revision==p.revision+1&&committed.cash==p.cash&&committed.SelectedCar.fuel.litres==7&&committed.SelectedCar.fluids.oilLitres==2&&committed.parts.Find(i=>i.instanceId==p.componentsPart(PartCategory.HeadIntake).instanceId).condition.health==.61f,"Confirmed owned setup commits once with actual identities, wear and supplies: "+vehicle.spec.id+" / "+scope+" / "+error);
                    var stagedCar=staged.Cars.SingleOrDefault(value=>value.Identity==CartApplyIdentityRef.Existing(quote.CarId));
                    var reference=LegacyApplyWithExactTunes(p,quote.CarId,quote.SetupId,false,quote.Cost);
                    check(staged.Succeeded&&StagedCarMatches(stagedCar,reference.cars.Single(value=>value.instanceId==quote.CarId))&&
                        generatedIds!=null&&generatedIds.Length==0&&staged.SupplyDeltas.Length==0,
                        "Staged "+scope+" setup matches exact legacy bindings, engine ownership, tune and fluids without supply changes: "+vehicle.spec.id);
                    bool stale=false;try{quote.Validate(committed);}catch(InvalidOperationException){stale=true;}check(stale,"A completed setup quote cannot be replayed: "+vehicle.spec.id+" / "+scope);
                }
                string owned=p.componentsPart(PartCategory.HeadIntake).instanceId;string upgraded=PartOperations.Buy(p,catalog,car.instanceId,catalog.Id(car.vehicleId,PartCategory.HeadIntake,1),true);string setup=SavedSetups.Save(p,car.instanceId,"Missing kit",SetupScope.WholeCar);PartOperations.Install(p,catalog,car.instanceId,owned);PartOperations.Sell(p,catalog,upgraded);
                NativeSetupLoadQuote purchase;
                using (RuntimeDataEncodingProbe.Measure("setup load review"))
                {
                    long encoded = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
                    purchase = NativeSetupLoadQuote.Capture(p, setup, new NativePartPreviewCache());
                    purchase.Validate(p);
                    check(encoded == RuntimeDataEncodingProbe.CurrentThreadJsonCallCount,
                        "Setup review and its current-car inspection use typed inputs: " + vehicle.spec.id);
                }
                int cash=p.cash;PlayerProfile bought;string problem;
                bool paid=MechanicsTransactions.Try(p,catalog,p.revision,q=>SavedSetups.Apply(q,purchase.CarId,purchase.SetupId,purchase.Revision,purchase.BuyMissing,purchase.Cost),q=>true,out bought,out problem);
                check(paid&&purchase.BuyMissing&&bought.cash==cash-purchase.Cost&&bought.parts.Any(i=>i.instanceId==owned&&i.location==PartLocation.Inventory&&i.condition.health==.61f),"Explicit buy/load charges only missing hardware and retains the worn original: "+vehicle.spec.id+" / "+problem);
                var intake = p.componentsPart(PartCategory.HeadIntake);
                var definition = catalog.Find(catalog.Id(car.vehicleId, PartCategory.HeadIntake, 1));
                var savedTune = p.savedSetups.Last().tune;
                var fuel = car.fuel.litres;
                var driverMass = car.tune.driverMassKg;
                var launch = savedTune.launchRpm;
                var health = intake.condition.health;
                var price = definition.price;
                var power = definition.power;
                void CheckSameOwner(string name, Action change, Action restore)
                {
                    change();
                    try
                    {
                        bool stale = false;
                        try { purchase.Validate(p); } catch (InvalidOperationException) { stale = true; }
                        check(stale, "Review rejects unrevisioned " + name + " changes on the same owner: " + vehicle.spec.id);
                    }
                    finally { restore(); }
                }
                CheckSameOwner("fuel", () => car.fuel.litres++, () => car.fuel.litres = fuel);
                CheckSameOwner("tune", () => car.tune.driverMassKg++, () => car.tune.driverMassKg = driverMass);
                CheckSameOwner("blueprint", () => savedTune.launchRpm++, () => savedTune.launchRpm = launch);
                CheckSameOwner("condition", () => intake.condition.health = .4f, () => intake.condition.health = health);
                CheckSameOwner("price", () => definition.price++, () => definition.price = price);
                CheckSameOwner("hardware", () => definition.power += .01f, () => definition.power = power);
                p.cash=0;bool refused=false;try{NativeSetupLoadQuote.Capture(p,setup);}catch(InvalidOperationException){refused=true;}check(refused,"An unaffordable plan cannot open an actionable load quote: "+vehicle.spec.id);
            }
        }
    }
#endif
}
