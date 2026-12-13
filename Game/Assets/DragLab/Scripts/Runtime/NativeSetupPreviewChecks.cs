using System;
using System.Linq;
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
            string source=JsonUtility.ToJson(p);var cache=new NativePartPreviewCache();var preview=NativeSetupPreview.Capture(p,car,setup,cache);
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
            var expected=EngineWorkshop.Copy(p);expected.catalog=catalog;
            SavedSetups.Apply(expected,car.instanceId,setupId,p.revision,true,plan.cost);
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
                    PlayerProfile committed;string error;bool ok=MechanicsTransactions.Try(p,catalog,p.revision,q=>SavedSetups.Apply(q,quote.CarId,quote.SetupId,quote.Revision,quote.BuyMissing,quote.Cost),q=>false,out committed,out error);
                    check(!ok&&before==JsonUtility.ToJson(p),"Failed durable setup publication retains the entire current build: "+vehicle.spec.id+" / "+scope);
                    ok=MechanicsTransactions.Try(p,catalog,p.revision,q=>SavedSetups.Apply(q,quote.CarId,quote.SetupId,quote.Revision,quote.BuyMissing,quote.Cost),q=>true,out committed,out error);
                    check(ok&&committed.revision==p.revision+1&&committed.cash==p.cash&&committed.SelectedCar.fuel.litres==7&&committed.SelectedCar.fluids.oilLitres==2&&committed.parts.Find(i=>i.instanceId==p.componentsPart(PartCategory.HeadIntake).instanceId).condition.health==.61f,"Confirmed owned setup commits once with actual identities, wear and supplies: "+vehicle.spec.id+" / "+scope+" / "+error);
                    bool stale=false;try{quote.Validate(committed);}catch(InvalidOperationException){stale=true;}check(stale,"A completed setup quote cannot be replayed: "+vehicle.spec.id+" / "+scope);
                }
                string owned=p.componentsPart(PartCategory.HeadIntake).instanceId;string upgraded=PartOperations.Buy(p,catalog,car.instanceId,catalog.Id(car.vehicleId,PartCategory.HeadIntake,1),true);string setup=SavedSetups.Save(p,car.instanceId,"Missing kit",SetupScope.WholeCar);PartOperations.Install(p,catalog,car.instanceId,owned);PartOperations.Sell(p,catalog,upgraded);
                var purchase=NativeSetupLoadQuote.Capture(p,setup);int cash=p.cash;PlayerProfile bought;string problem;
                bool paid=MechanicsTransactions.Try(p,catalog,p.revision,q=>SavedSetups.Apply(q,purchase.CarId,purchase.SetupId,purchase.Revision,purchase.BuyMissing,purchase.Cost),q=>true,out bought,out problem);
                check(paid&&purchase.BuyMissing&&bought.cash==cash-purchase.Cost&&bought.parts.Any(i=>i.instanceId==owned&&i.location==PartLocation.Inventory&&i.condition.health==.61f),"Explicit buy/load charges only missing hardware and retains the worn original: "+vehicle.spec.id+" / "+problem);
                foreach(string change in new[]{"fuel","tune","blueprint","condition","price","hardware"}){
                    var copy=EngineWorkshop.Copy(p);var d=catalog.Find(catalog.Id(car.vehicleId,PartCategory.HeadIntake,1));int price=d.price;float power=d.power;
                    try{if(change=="fuel")copy.SelectedCar.fuel.litres+=1;else if(change=="tune")copy.SelectedCar.tune.driverMassKg+=1;else if(change=="blueprint")copy.savedSetups.Last().tune.launchRpm+=1;else if(change=="condition")copy.componentsPart(PartCategory.HeadIntake).condition.health=.4f;else if(change=="price")d.price++;else d.power+=.01f;
                        bool stale=false;try{purchase.Validate(copy);}catch(InvalidOperationException){stale=true;}check(stale,"Review rejects unrevisioned "+change+" changes: "+vehicle.spec.id);
                    }finally{if(change=="price")d.price=price;else if(change=="hardware")d.power=power;}
                }
                p.cash=0;bool refused=false;try{NativeSetupLoadQuote.Capture(p,setup);}catch(InvalidOperationException){refused=true;}check(refused,"An unaffordable plan cannot open an actionable load quote: "+vehicle.spec.id);
            }
        }
    }
#endif
}
