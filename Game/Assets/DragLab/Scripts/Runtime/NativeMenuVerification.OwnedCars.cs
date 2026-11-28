using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Data;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        IEnumerator EngineListeningChecks(WindowsKeyboardProbe input,bool controlsOnly=false)
        {
            foreach(string model in new[]{"city-three","super-v8","fjord","rally-sedan"})Check(game.vehicles.Any(v=>v.spec.id==model),"Listening fixture references an existing catalogue ID / "+model);
            var p=game.Profile;string before=JsonUtility.ToJson(p);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);string id=p.SelectedCar.instanceId;
            yield return Click(input,"ownedCar:"+id);yield return Click(input,"ownedHearEngine");
            var playback=shell.Listening;Check(playback!=null&&playback.Audio.Ready&&playback.Car.state.gear==0,"Owned-car Hear engine starts isolated production DSP at neutral idle");
            var captured=InspectionBuild.Capture(p,p.SelectedCar);using(var initial=new EngineListeningPlayback(captured,game.transform)){Check(initial.Car.mechanics.parts.All(part=>{var actual=p.parts.Single(v=>v.instanceId==part.instanceId);return !ReferenceEquals(actual,part)&&actual.definitionId==part.definitionId&&Math.Abs(actual.condition.health-part.condition.health)<1e-7&&actual.condition.failed==part.condition.failed&&actual.condition.elements.Select(e=>e.fault).SequenceEqual(part.condition.elements.Select(e=>e.fault));}),"Listening copies actual component identities, remaining health and faults before ticking");}
            if(!controlsOnly){
            float deadline=Time.realtimeSinceStartup+35;double peak=0;while(playback.Playing&&Time.realtimeSinceStartup<deadline){peak=Math.Max(peak,playback.Audio.OutputRms);yield return null;}
            report.AppendLine("OWNED LISTEN "+p.SelectedCar.vehicleId+" / elapsed "+playback.Elapsed+" / duration "+playback.Duration+" / playing "+playback.Playing+" / max gear "+playback.HighestGear+" / RMS "+peak+" / failed "+playback.Car.state.engineFailed+" / stalled "+playback.Car.state.stalled);
            Check(!playback.Playing&&playback.Elapsed>=playback.Duration&&peak>1e-6,"Full owned-car sequence completes audibly without requiring a worn car to achieve a healthy car's gear changes");
            Check(before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Complete listening sequence spends no owned fuel, wear, money or durable state");
            yield return Capture("owned-engine-listening");yield return Click(input,"dialogReplay");Check(shell.Listening!=null&&shell.Listening!=playback&&shell.Listening.Elapsed<1,"Replay starts a fresh copy of the same car");
            yield return Click(input,"dialogStop");Check(shell.Listening==null,"Stop immediately silences and releases preview audio without leaving the page");yield return Click(input,"modalClose");
            yield return Click(input,"ownedHearEngine");yield return Key(input,0x77);Check(shell.Listening!=null&&shell.ModalOpen,"F8 leaves the listening dialog open");InterfaceComparison.SetReplacement("Garage",false);shell.Refresh();yield return null;Check(shell.Listening==null,"Hiding the native interface silences listening");InterfaceComparison.SetReplacement("Garage",true);shell.Refresh();if(shell.ModalOpen)yield return Click(input,"modalClose");
            foreach(string model in new[]{"city-three","super-v8","fjord","rally-sedan"}){
                var vehicle=game.vehicles.Single(v=>v.spec.id==model);var tune=vehicle.CreateStockTune();var build=p.catalog.Resolve(model,p.catalog.Recipe(model,tune),tune);var initialized=new CarSimulation(build.spec,build.tune,new DriverSettings());
                var source=new InspectionBuild{build=build,components=initialized.mechanics.parts,startingFuel=new FuelState{litres=build.spec.fuel.capacityLitres*.6},startingFluids=FluidState.Full(build.spec.fluids)};
                Func<string> snapshot=()=>JsonUtility.ToJson(source.build.spec)+JsonUtility.ToJson(source.build.tune)+JsonUtility.ToJson(source.startingFuel)+JsonUtility.ToJson(source.startingFluids)+string.Join("\n",source.components.Select(part=>JsonUtility.ToJson(part)));string sourceBefore=snapshot();double energy=0;int releases=0;
                using(var sample=new EngineListeningPlayback(source,game.transform)){
                    float end=Time.realtimeSinceStartup+35;while(sample.Playing&&Time.realtimeSinceStartup<end){sample.Tick(Time.unscaledDeltaTime);energy=Math.Max(energy,sample.Audio.OutputRms);releases=Math.Max(releases,sample.Audio.BlowOffCount);yield return null;}
                    if(model=="rally-sedan")Check(releases>0&&!sample.Car.state.engineFailed,"Turbo audition produces a real pressure-release event without failing its copied engine / releases "+releases);
                    Check(!sample.Playing&&sample.HighestGear>1&&energy>1e-6&&sample.Audio.CallbackCount>0,"Production listening completes audible multi-gear sequence / "+model);
                    Check(sourceBefore==snapshot(),"Playback does not mutate captured hardware/fluids / "+model);
                }
                report.AppendLine("LISTEN "+model+" / peak RMS "+energy+" / pressure releases "+releases);
            }
            Check(before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Petrol/diesel/3/4/8-cylinder auditions preserve the player's complete state");
            }else{yield return new WaitForSecondsRealtime(.5f);Check(playback.Audio.OutputRms>1e-6,"Header listening control produces audible output");yield return Capture("owned-hear-engine-header");yield return Click(input,"modalClose");}
            yield return Click(input,"ownedBack");yield return Click(input,"garageDealer");yield return null;
            var offer=p.vehicleStock.listings.First(o=>!o.used||o.engineRuns);var card=shell.Root.Q("dealerCar:"+offer.listingId);shell.Root.Q<ScrollView>("dealerCars").ScrollTo(card);yield return Click(input,card);yield return Click(input,"dealerHearEngine");
            Check(shell.Listening!=null&&shell.Root.Q("engineListeningStage")!=null,"Dealership offers the same isolated listening dialog");yield return new WaitForSecondsRealtime(.3f);yield return Click(input,"modalClose");Check(shell.Listening==null&&before==JsonUtility.ToJson(p),"Closing dealership listening stops all preview audio without buying or inspecting the car");
        }
        IEnumerator OwnedFittedPartsChecks(WindowsKeyboardProbe input)
        {
            var original=game.Profile;var field=typeof(PrototypeGame).GetField("profile",BindingFlags.Instance|BindingFlags.NonPublic);
            var fixture=EngineWorkshop.Copy(original);fixture.cash=1000000;fixture.reputation=1000;
            var vehicle=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").First(v=>v.spec.id==fixture.SelectedCar.vehicleId);
            for(int i=0;i<2;i++)VehicleCollection.Buy(fixture,fixture.catalog,new VehicleOffer{model=vehicle.spec.id,price=vehicle.purchasePrice,reputation=0,stock=vehicle.CreateStockTune(),paint="#DA3448"});
            var cars=new[]{fixture.cars[0],fixture.cars[fixture.cars.Count-2],fixture.cars.Last()};AssemblyOperations.Detach(fixture,cars[2].instanceId);
            foreach(var car in cars.Take(2))foreach(var category in new[]{PartCategory.Tires,PartCategory.Wheels}){
                var pack=fixture.parts.Single(p=>p.instanceId==car.installed.slots.First(s=>s.slot==category.ToString()).partInstanceId);
                var alternative=fixture.catalog.parts.First(d=>d.category==category&&d.id!=pack.definitionId&&d.name!=fixture.catalog.Find(pack.definitionId).name&&fixture.catalog.Fits(fixture.catalog.Spec(car.vehicleId),d));
                foreach(int corner in car==cars[0]?new[]{2,3}:new[]{0,1,2,3}){
                    var unit=InventoryUnits.Buy(fixture,car.instanceId,alternative.id,category==PartCategory.Tires?"tire":"wheel");
                    if(category==PartCategory.Tires){unit.tire.health=.9f;unit.tire.consumedLife=.2+corner*.1;unit.tire.distanceM=2000+corner*1000;}
                    else unit.element.health=.6f+corner*.1f;
                    InventoryUnits.Install(fixture,car.instanceId,unit.element.id,(category==PartCategory.Tires?"tire:":"wheel:")+corner);
                }
                if(category==PartCategory.Tires&&car==cars[0]){pack.condition.tires[0].health=.9f;pack.condition.tires[0].consumedLife=.6;pack.condition.tires[1].failed=true;pack.condition.tires[1].failureReason="Fixture tire failure";}
            }
            Check(MechanicsOwnership.Validate(fixture,fixture.catalog)==null,"Mixed and uniformly replaced corner fixtures retain valid physical identities and typed tire failures");
            string selected=fixture.selectedOwnedVehicleId;byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);string baseline=JsonUtility.ToJson(fixture);
            try{
                field.SetValue(game,fixture);game.settings=fixture.driving;
                foreach(var car in cars){
                    game.QueueNativeNavigation("Garage",true);yield return new WaitForSecondsRealtime(.4f);shell.InvalidateOwnedGrid();shell.Refresh();yield return null;
                    shell.Root.Q<ScrollView>("ownedCars").ScrollTo(shell.Root.Q("ownedCar:"+car.instanceId));yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"ownedCar:"+car.instanceId);
                    if(car==cars[0]){
                        var refresh=typeof(NativeMenuShell).GetMethod("RefreshOwnedDetails",BindingFlags.Instance|BindingFlags.NonPublic);
                        Check(refresh!=null,"Same-render owned-detail refresh entry point is available to the focused verification");
                        var initialDyno=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                        Check(initialDyno!=null&&initialDyno.Series!=null&&initialDyno.Series.Count>=2,"Ordinary owned details expose current and no-wear inspections before the reuse check");
                        if(refresh==null||initialDyno==null||initialDyno.Series==null||initialDyno.Series.Count<2){yield break;}
                        var initialCurrent=initialDyno.Series[0].Inspection;var initialHealthy=initialDyno.Series[1].Inspection;
                        Check(shell.Root.Q<NativeStatsPanel>("ownedCarStats")==null,"Closed Stats has not materialized before the warm inspection reuse check");
                        int legacyBefore=NativePartPreviewCache.LegacyCarSignatureJsonCount;
                        refresh.Invoke(shell,null);
                        var warmDyno=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                        Check(NativePartPreviewCache.LegacyCarSignatureJsonCount==legacyBefore,
                            "Same-render detail refresh reuses typed inputs without computing a legacy car signature");
                        Check(warmDyno!=null&&ReferenceEquals(warmDyno.Series[0].Inspection,initialCurrent)&&ReferenceEquals(warmDyno.Series[1].Inspection,initialHealthy),"Same-render detail refresh reuses the warm current and no-wear inspection references");
                        if(warmDyno==null||warmDyno.Series==null||warmDyno.Series.Count<2){yield break;}

                        double originalFuel=car.fuel.litres;long sameRevision=fixture.revision;
                        double capacity=fixture.catalog.Spec(car.vehicleId).fuel.capacityLitres;
                        double changedFuel=originalFuel>.25?originalFuel-.25:Math.Min(capacity,originalFuel+.25);
                        var originalDyno=warmDyno;
                        try{
                            car.fuel.litres=changedFuel;
                            refresh.Invoke(shell,null);
                            var changedDyno=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                            Check(fixture.revision==sameRevision&&changedFuel!=originalFuel&&changedDyno!=null&&changedDyno.Series.Count>=2
                                &&!ReferenceEquals(changedDyno.Series[0].Inspection,originalDyno.Series[0].Inspection)
                                &&!ReferenceEquals(changedDyno.Series[1].Inspection,originalDyno.Series[1].Inspection)
                                &&Math.Abs(changedDyno.Series[0].Inspection.source.startingFuel.litres-changedFuel)<1e-9
                                &&Math.Abs(changedDyno.Series[1].Inspection.source.startingFuel.litres-changedFuel)<1e-9,
                                "Same-revision fuel change refreshes fresh current and no-wear inspections from the exact stored litres");
                        }finally{
                            car.fuel.litres=originalFuel;
                            refresh.Invoke(shell,null);
                        }
                    }
                    var button=shell.Root.Q<Button>("ownedFittedParts");
                    Check(button!=null&&button.Q<FilledMenuIcon>()!=null&&!button.focusable&&button.tabIndex==-1,"Owned details expose the shared fitted-parts action: "+car.instanceId);
                    if(car==cars[0])foreach(int width in new[]{1024,1280}){
                        Screen.SetResolution(width,720,false);yield return new WaitForSecondsRealtime(.4f);
                        var stats=shell.Root.Q("ownedStatsToggle").worldBound;var parts=button.worldBound;var warnings=shell.Root.Q("ownedDetailWarnings").worldBound;var history=shell.Root.Q("ownedHistory");
                        Check(Math.Abs(stats.yMin-parts.yMin)<1&&Math.Abs(parts.xMin-stats.xMax-10)<1&&Math.Abs(warnings.yMin-stats.yMax-10)<1&&parts.xMax<=button.parent.worldBound.xMax+1,"Owned actions use aligned rows and consistent ten-point spacing at "+width);
                        Check(history!=null&&Math.Abs(history.worldBound.yMin-warnings.yMin)<1&&Math.Abs(history.worldBound.xMin-warnings.xMax-10)<1&&history.worldBound.xMax<=history.parent.worldBound.xMax+1,"Warnings and History share the second row without overflow at "+width);
                        yield return Capture("owned-action-rows-"+width);
                    }
                    if(car==cars[0]){
                        var statsToggle=shell.Root.Q<Button>("ownedStatsToggle");
                        var dyno=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                        Check(shell.Root.Q<NativeStatsPanel>("ownedCarStats")==null,"Single-car Stats stays unmaterialized while closed on the first mixed owned car");
                        string previousPhase=FramePacingProbe.OverridePhase;
                        try{FramePacingProbe.OverridePhase="owned-stats/first-open";yield return Click(input,statsToggle);}
                        finally{FramePacingProbe.OverridePhase=previousPhase;}
                        var statsPanel=shell.Root.Q<NativeStatsPanel>("ownedCarStats");
                        Check(statsPanel!=null&&dyno!=null&&ReferenceEquals(statsPanel.Current.Inspection,dyno.Series[0].Inspection),"First open materializes Stats with the same applied inspection already used by the dyno");
                        var details=shell.Root.Q("ownedCarDetails");var maintenance=shell.Root.Q("carMaintenance");
                        Check(statsPanel.parent==details&&details.IndexOf(statsPanel)+1==details.IndexOf(maintenance),"Materialized Stats panel is inserted immediately before maintenance in the details child order");
                        Check(!statsPanel.ClassListContains("hidden")&&statsToggle.ClassListContains("selected")&&game.ScreenName=="Garage"&&!shell.ModalOpen&&!statsPanel.focusable&&statsPanel.tabIndex==-1&&!statsToggle.focusable&&statsToggle.tabIndex==-1,"Open Stats stays on Garage without a dialog, focus target or keyboard traversal");
                        yield return Click(input,statsToggle);
                        Check(statsPanel.ClassListContains("hidden")&&!statsToggle.ClassListContains("selected"),"Closing Stats hides the retained panel and clears its selected toggle state");
                        yield return Click(input,statsToggle);
                        Check(ReferenceEquals(statsPanel,shell.Root.Q<NativeStatsPanel>("ownedCarStats"))&&!statsPanel.ClassListContains("hidden")&&statsToggle.ClassListContains("selected"),"Reopening Stats reuses the same panel instance and restores its navigation state");
                        yield return Click(input,statsToggle);
                    }
                    shell.Root.Q<ScrollView>("ownedDetailScroll").ScrollTo(button);yield return new WaitForSecondsRealtime(.15f);yield return Capture("owned-fitted-details-"+Array.IndexOf(cars,car));yield return Click(input,button);
                    var list=shell.Root.Q("fittedPartsList");var rows=list.Query(className:"fitted-part").ToList();
                    Check(rows.Select(r=>r.name.Substring("fittedPart:".Length)).ToHashSet().SetEquals(car.installed.slots.Select(s=>s.partInstanceId)),"Owned fitted dialog shows only the viewed car's actual installed identities, including detached-engine state");
                    Check(rows.All(r=>r.parent.name=="fittedPartsBody:"+NativeMenuShell.FittedPartGroup((PartCategory)r.userData)),"Owned fitted rows reuse the shared component-system groups");
                    DialogScrollBounds("owned fitted parts");yield return Capture("owned-fitted-groups-"+Array.IndexOf(cars,car));
                    var binding=car.installed.slots.First(s=>s.slot=="Tires");var part=fixture.parts.Single(p=>p.instanceId==binding.partInstanceId);
                    yield return PartDialogClick(input,"fittedPartsGroup:Wheels & brakes");var row=list.Q("fittedPart:"+part.instanceId);
                    Check(row.Q<Label>(className:"car-fact-value").text==(PrototypeGame.PartFailed(part)?"Failed · "+TireDynamics.FailedCorners(part.condition):PrototypeGame.MaintenanceConditionHealth(part).ToString("P0")),"Owned fitted row displays actual remaining tire condition and corner failures");
                    foreach(var category in new[]{PartCategory.Tires,PartCategory.Wheels}){
                        var pack=fixture.parts.Single(p=>p.instanceId==car.installed.slots.First(s=>s.slot==category.ToString()).partInstanceId);
                        var cornerRow=list.Q("fittedPart:"+pack.instanceId);
                        var defs=Enumerable.Range(0,4).Select(i=>fixture.catalog.Find(category==PartCategory.Tires?TireFitments.DefinitionId(pack,i):WheelFitments.DefinitionId(pack,i))).ToArray();
                        string title=defs.Select(d=>d.id).Distinct().Count()==1?defs[0].name:category==PartCategory.Tires?"Mixed tires":"Mixed wheels";
                        Check(cornerRow.Q<Label>(className:"car-fact-label").text==title,"Fitted set title follows actual corners rather than the original wrapper: "+category);
                        for(int i=0;i<4;i++){
                            var member=pack.condition.elements[i];var detail=cornerRow.Q("fittedCorner:"+pack.instanceId+":"+i);
                            float health=category==PartCategory.Tires?TireDynamics.RemainingHealth(pack.condition.tires[i]):member.health;
                            Check(detail!=null&&(string)detail.userData==member.id&&detail.Q<Label>(className:"car-fact-label").text==new[]{"Front left","Front right","Rear left","Rear right"}[i]+" · "+defs[i].name,"Fitted corner shows its actual member identity and specification: "+category+" / "+i);
                            string value=detail?.Q<Label>(className:"car-fact-value").text;
                            Check(member.Failed?value!=null&&value.StartsWith("Failed"):value==health.ToString("P0"),"Fitted corner condition uses remaining physical life, not the neutral set wrapper: "+category+" / "+i);
                        }
                    }
                    var shop=row.Q<Button>("fittedPartShop:"+part.instanceId);shell.Root.Q<ScrollView>("modalContent").ScrollTo(shop);yield return new WaitForSecondsRealtime(.15f);yield return Capture("owned-fitted-expanded-"+Array.IndexOf(cars,car));
                    if(car==cars[1]){
                        yield return Click(input,shop);yield return WaitParts();
                        Check(game.ScreenName=="Parts"&&game.PartsPage=="Shop"&&shell.PartQuery.Categories.SetEquals(new[]{PartCategory.Tires})&&shell.PartQuery.InStockOnly&&shell.PartQuery.Compatibility=="Compatible","Owned fitted Shop uses the same default filters plus component type");
                    }else yield return Click(input,"dialogClose");
                    Check(game.Profile.selectedOwnedVehicleId==selected&&JsonUtility.ToJson(fixture)==baseline&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Viewing owned fitted parts and Shop never switches cars, buys, installs or saves");
                }
            }finally{if(shell.ModalOpen)typeof(NativeMenuShell).GetMethod("CloseDialog",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);field.SetValue(game,original);game.settings=original.driving;shell.InvalidateOwnedGrid();}
        }
        IEnumerator OwnedInspectionCacheChecks(WindowsKeyboardProbe input)
        {
            var profile=game.Profile;
            var car=profile.SelectedCar;
            string id=car.instanceId;
            long revision=profile.revision,commit=profile.storageCommit;
            double oil=car.fluids.oilLitres,coolant=car.fluids.coolantLitres;
            var fitted=profile.componentsPart(PartCategory.HeadIntake);
            float fittedHealth=fitted.condition.health;
            var authored=profile.catalog.Find(fitted.definitionId);
            var unrelated=profile.catalog.parts.First(definition=>definition.category==PartCategory.Body&&
                !definition.id.StartsWith(car.vehicleId+"/",StringComparison.Ordinal));
            int unrelatedPrice=unrelated.price;
            float power=authored.power;
            int signatures=NativePartPreviewCache.LegacyCarSignatureJsonCount;
            try
            {
                yield return OwnedPreviewLoadingChecks(car);
                yield return OwnedDetailSectionChecks(input,car);
                yield return Click(input,"ownedCar:"+id);
                var plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                var actual=plot.Series[0].Inspection;
                var healthy=plot.Series[1].Inspection;
                shell.InvalidateOwnedGrid();shell.Refresh();
                plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                Check(ReferenceEquals(plot.Series[0].Inspection,actual)&&ReferenceEquals(plot.Series[1].Inspection,healthy),
                    "Forced owned detail rebuild reuses both exact typed dyno results");
                unrelated.price++;
                shell.InvalidateOwnedGrid();shell.Refresh();
                plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                Check(ReferenceEquals(plot.Series[0].Inspection,actual)&&ReferenceEquals(plot.Series[1].Inspection,healthy),
                    "Unrelated authored edits preserve the scoped owned-car inspection");
                unrelated.price=unrelatedPrice;

                authored.power+=.05f;
                shell.InvalidateOwnedGrid();shell.Refresh();
                plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                var fresh=InspectionBuild.Capture(profile,car);
                var expected=CarInspection.CalculatePrepared(fresh,CarInspection.PrepareCar(fresh),false);
                Check(!ReferenceEquals(plot.Series[0].Inspection,actual)&&!ReferenceEquals(plot.Series[1].Inspection,healthy)&&
                    Math.Abs(plot.Series[0].Inspection.peakHp-expected.peakHp)<.001&&
                    Math.Abs(plot.Series[0].Inspection.peakTorque-expected.peakTorque)<.001,
                    "Same-revision fitted definition edit invalidates both curves and matches the live physics oracle");
                authored.power=power;

                double firstOil=oil+.20,finalOil=oil+.40;
                car.fluids.oilLitres=firstOil;
                shell.InvalidateOwnedGrid();shell.Refresh();
                car.fluids.oilLitres=finalOil;
                bool staleRatingShown=false;
                float deadline=Time.realtimeSinceStartup+40;
                while(!shell.HasPublishedRefillRatingForChecks(id,finalOil,coolant)&&Time.realtimeSinceStartup<deadline)
                {
                    staleRatingShown|=shell.HasPublishedRefillRatingForChecks(id,firstOil,coolant);
                    yield return null;
                }
                plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                Check(!staleRatingShown&&shell.HasPublishedRefillRatingForChecks(id,finalOil,coolant),
                    "A same-revision fluid edit rejects the pending rating and publishes the replacement");
                Check(plot.Series[0].Inspection.source.startingFluids.oilLitres==finalOil&&
                    plot.Series[1].Inspection.source.startingFluids.oilLitres==finalOil&&
                    plot.Series[0].Inspection.vehicleMassKg>actual.vehicleMassKg&&
                    plot.Series[1].Inspection.vehicleMassKg>healthy.vehicleMassKg&&fitted.condition.health==fittedHealth&&
                    profile.revision==revision&&profile.storageCommit==commit,
                    "Current and no-wear inspections reflect live fluid mass without saving or healing");
                var beforeRemoval=plot.Series[0].Inspection;
                int originalIndex=profile.cars.IndexOf(car);
                profile.cars.RemoveAt(originalIndex);
                try
                {
                    shell.InvalidateOwnedGrid();shell.Refresh();
                    Check(!shell.OwnedDetailsOpen&&shell.Root.Q("ownedCar:"+id)==null,
                        "Same-owner removal retires the detail and roster entry");
                }
                finally { profile.cars.Insert(originalIndex,car); }
                shell.InvalidateOwnedGrid();shell.Refresh();
                yield return Click(input,"ownedCar:"+id);
                var reintroduced=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                Check(reintroduced!=null&&!ReferenceEquals(reintroduced.Series[0].Inspection,beforeRemoval),
                    "A reintroduced owned ID does not reuse the removed inspection");
                Check(NativePartPreviewCache.LegacyCarSignatureJsonCount==signatures,
                    "Native Garage rebuild and rating publication avoid the legacy JSON car signature");
            }
            finally
            {
                unrelated.price=unrelatedPrice;
                authored.power=power;
                car.fluids.oilLitres=oil;
            }
        }

        IEnumerator OwnedDetailSectionChecks(WindowsKeyboardProbe input,OwnedCar car)
        {
            var open=typeof(NativeMenuShell).GetMethod("OpenOwnedCar",BindingFlags.Instance|BindingFlags.NonPublic);
            var back=typeof(NativeMenuShell).GetMethod("BackToOwnedCars",BindingFlags.Instance|BindingFlags.NonPublic);
            byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);
            open.Invoke(shell,new object[]{car.instanceId});
            var cancelledDyno=shell.Root.Q("ownedDynoPending");
            var cancelledMaintenance=shell.Root.Q("ownedMaintenancePending");
            Check(shell.OwnedDetailSectionsPending&&shell.Root.Q<Button>("ownedStatsToggle").enabledInHierarchy&&
                shell.Root.Q<Button>("ownedFittedParts").enabledInHierarchy&&cancelledDyno!=null&&cancelledMaintenance!=null&&
                shell.Root.Q("carMaintenance")==null,
                "Opening a car builds Stats and Fitted parts before its dyno and maintenance");
            back.Invoke(shell,null);
            yield return null;
            Check(!shell.OwnedDetailSectionsPending&&cancelledDyno.panel==null&&cancelledMaintenance.panel==null&&
                shell.Root.Q("ownedDynoPlot")==null&&shell.Root.Q("carMaintenance")==null,
                "Leaving an unfinished detail cancels both pending sections");
            open.Invoke(shell,new object[]{car.instanceId});
            int openedFrame=Time.frameCount,dynoFrame=-1,refillFrame=-1;
            bool refillReadyBeforePartWork=false;
            float deadline=Time.realtimeSinceStartup+10;
            while(shell.OwnedDetailSectionsPending&&Time.realtimeSinceStartup<deadline)
            {
                if(dynoFrame<0&&shell.Root.Q("ownedDynoPlot")!=null)dynoFrame=Time.frameCount;
                if(refillFrame<0&&shell.Root.Q<Button>("maintenanceOil") is Button refill)
                {
                    refillFrame=Time.frameCount;
                    refillReadyBeforePartWork=refill.enabledInHierarchy&&shell.Root.Q("maintenanceCoolant")!=null&&
                        shell.Root.Q("maintenanceParts")==null&&shell.Root.Q("maintenanceRebuild")==null;
                }
                yield return null;
            }
            var plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
            Check(!shell.OwnedDetailSectionsPending&&dynoFrame>openedFrame&&Time.frameCount>dynoFrame&&plot?.Series.Count==2&&
                shell.Root.Q("maintenanceFuel")!=null&&shell.Root.Q("maintenanceOil")!=null&&shell.Root.Q("maintenanceCoolant")!=null,
                "Dyno and maintenance finish on separate frames with the same fitted curves and service controls");
            Check(refillFrame>dynoFrame&&Time.frameCount>refillFrame&&refillReadyBeforePartWork&&
                shell.Root.Q("carMaintenance")!=null&&shell.Root.Q("maintenanceRebuild")!=null,
                "Refills become actionable before worn-part rows and the rebuild quote finish");
            Check(disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Phased detail opening leaves the durable save intact");
            back.Invoke(shell,null);

            double oil=car.fluids.oilLitres;
            long revision=game.Profile.revision;
            try
            {
                open.Invoke(shell,new object[]{car.instanceId});
                deadline=Time.realtimeSinceStartup+10;
                while(shell.OwnedDetailSectionsPending&&shell.Root.Q("maintenanceOil")==null&&
                    Time.realtimeSinceStartup<deadline)yield return null;
                var staleDyno=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                var staleMaintenance=shell.Root.Q("ownedMaintenancePending");
                Check(shell.OwnedDetailSectionsPending&&staleDyno!=null&&staleMaintenance!=null,
                    "The freshness fixture edits the car with the maintenance overview already attached");
                car.fluids.oilLitres=oil+.125;
                deadline=Time.realtimeSinceStartup+10;
                while(shell.OwnedDetailSectionsPending&&Time.realtimeSinceStartup<deadline)yield return null;
                plot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                Check(!shell.OwnedDetailSectionsPending&&staleDyno.panel==null&&staleMaintenance.panel==null&&plot?.Series.Count==2&&
                    plot.Series.All(series=>series.Inspection.source.startingFluids.oilLitres==car.fluids.oilLitres)&&
                    game.Profile.revision==revision&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),
                    "A same-revision fluid edit discards the pending view and publishes both curves from current state");
                yield return Click(input,"ownedStatsToggle");
                var stats=shell.Root.Q<NativeStatsPanel>("ownedCarStats");
                var level=shell.Root.Q<Label>("maintenanceLevel:oil");
                Check(ReferenceEquals(stats?.Current.Inspection,plot.Series[0].Inspection)&&
                    level!=null&&level.text.StartsWith(car.fluids.oilLitres.ToString("F2")+" / ",StringComparison.Ordinal),
                    "Stats, dyno and maintenance agree after a pending detail is replaced");
                yield return Click(input,"ownedStatsToggle");
            }
            finally
            {
                back.Invoke(shell,null);
                car.fluids.oilLitres=oil;
                shell.InvalidateOwnedGrid();shell.Refresh();
            }
        }

        IEnumerator WaitOwnedPreview(VisualElement preview)
        {
            float deadline=Time.realtimeSinceStartup+30;
            while(preview!=null && preview.childCount==0 && Time.realtimeSinceStartup<deadline)yield return null;
        }

        IEnumerator OwnedPreviewLoadingChecks(OwnedCar car)
        {
            var profile=game.Profile;
            string paint=car.paintHex;
            byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);
            var scroll=shell.Root.Q<ScrollView>("ownedCars");
            Vector2 offset=scroll.scrollOffset;
            try
            {
                shell.InvalidateOwnedGrid();shell.Refresh();
                var card=shell.Root.Q<Button>("ownedCar:"+car.instanceId);
                var retired=card.Q("carPreview");
                Check(card.enabledInHierarchy&&retired.childCount==0&&card.Q("ownedCardHp")!=null,
                    "A rebuilt roster exposes its exact actionable card and physical facts before loading artwork");
                yield return null;
                scroll.ScrollTo(card);
                float deadline=Time.realtimeSinceStartup+30;
                while(!shell.IsOwnedPreviewLoadingForChecks(retired) && retired.childCount==0 &&
                    Time.realtimeSinceStartup<deadline)yield return null;
                Check(shell.IsOwnedPreviewLoadingForChecks(retired),
                    "The previous card starts asynchronously loading before its visual ticket is replaced");

                car.paintHex="#19375A";
                shell.InvalidateOwnedGrid();shell.Refresh();
                var replacement=shell.Root.Q<Button>("ownedCar:"+car.instanceId);
                var preview=replacement.Q("carPreview");
                yield return null;
                scroll.ScrollTo(replacement);
                yield return WaitOwnedPreview(preview);
                var actual=preview.Query<Image>().ToList();
                var oracle=(VisualElement)typeof(NativeMenuShell).GetMethod("CarPreview",BindingFlags.Static|BindingFlags.NonPublic)
                    .Invoke(null,new object[]{MechanicsOwnership.Resolve(profile,car,profile.catalog),car.paintHex});
                var expected=oracle.Query<Image>().ToList();
                Check(actual.Count>0&&actual.Count==expected.Count&&actual.Zip(expected,(left,right)=>
                    left.sprite==right.sprite&&left.name==right.name&&left.tintColor==right.tintColor&&
                    left.style.left.Equals(right.style.left)&&left.style.top.Equals(right.style.top)&&
                    left.style.width.Equals(right.style.width)&&left.style.height.Equals(right.style.height)&&
                    left.style.rotate.Equals(right.style.rotate)).All(matches=>matches),
                    "The published async preview preserves synchronous layer assets, paint, order and geometry");
                Check(retired.panel==null&&retired.childCount==0&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),
                    "A replaced card never receives late preview layers and artwork loading leaves the save intact");
                yield return Capture("owned-async-preview");
            }
            finally
            {
                car.paintHex=paint;
                shell.InvalidateOwnedGrid();shell.Refresh();
                scroll.scrollOffset=offset;
            }
        }

        IEnumerator OwnedCarChecks(WindowsKeyboardProbe input)
        {
            var original = game.Profile;
            var profileField = typeof(PrototypeGame).GetField("profile",BindingFlags.Instance|BindingFlags.NonPublic);
            var fixture = DragLab.Domain.Mechanics.EngineWorkshop.Copy(original); fixture.catalog = original.catalog;
            string disk = File.ReadAllText(ProfileStore.FilePath);
            byte[] diskBytes=File.ReadAllBytes(ProfileStore.FilePath), backupBytes=File.Exists(ProfileStore.FilePath+".bak")?File.ReadAllBytes(ProfileStore.FilePath+".bak"):null;
            try {
                fixture.cash = 1000000; fixture.reputation = 1000;
                foreach (var vehicle in Resources.LoadAll<VehicleDefinition>("Data/Vehicles"))
                    VehicleCollection.Buy(fixture,fixture.catalog,new VehicleOffer { model=vehicle.spec.id,price=vehicle.purchasePrice,reputation=vehicle.reputationRequired,stock=vehicle.CreateStockTune(),paint="#DA3448" });
                var first = fixture.cars[0]; var second = fixture.cars[1];
                var worn = fixture.parts.Find(p => p.instanceId==first.installed.slots.First(s=>s.slot=="Pistons").partInstanceId); worn.condition.health=.25f;
                var failed = fixture.parts.Find(p => p.instanceId==second.installed.slots.First(s=>s.slot=="Brakes").partInstanceId); failed.condition.failed=true; failed.condition.health=0; failed.condition.failureReason="Fixture brake failure";
                AssemblyOperations.Detach(fixture,fixture.cars[2].instanceId);
                GarageBusiness.Assign(fixture,GarageBusiness.DefaultPolicy(),fixture.cars[3].instanceId,"photo-session",DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);
                fixture.cars[4].fuel.litres=0;
                Check(MechanicsOwnership.Validate(fixture,fixture.catalog)==null,"Owned-car interaction fixture has valid complete reservation/asset identities");
                profileField.SetValue(game,fixture); game.QueueNativeNavigation("Garage"); yield return new WaitForSecondsRealtime(.4f);
                if (!shell.Visible) yield return SetPresentationForChecks(true);
                shell.InvalidateOwnedGrid(); shell.Refresh(); yield return new WaitForSecondsRealtime(.3f);
                string baseline = JsonUtility.ToJson(fixture);
                Check(shell.Root.Q("ownedCarGrid").Query(className:"owned-car-card").ToList().Count==fixture.cars.Count,"Grid shows every owned instance, including duplicate models");
                Check(shell.Root.Query(className:"car-current").ToList().Count==1,"Only the actual current owned instance is marked");
                var previewScroll=shell.Root.Q<ScrollView>("ownedCars");
                Vector2 beforePreviews=previewScroll.scrollOffset;
                foreach (var car in fixture.cars) {
                    var card = shell.Root.Q("ownedCar:"+car.instanceId);
                    if(card!=null)previewScroll.ScrollTo(card);
                    yield return WaitOwnedPreview(card?.Q("carPreview"));
                    Check(card!=null && card.Q("carPreview")?.Query<Image>().ToList().Count>0,"Layered preview and exact card ID exist: "+car.instanceId);
                }
                previewScroll.scrollOffset=beforePreviews;
                yield return null;
                Check(((Label)shell.Root.Q("ownedCar:"+first.instanceId).Q(className:"car-condition")).text.Contains("worn"),"Worn installed component is visible without healing");
                Check(((Label)shell.Root.Q("ownedCar:"+second.instanceId).Q(className:"car-condition")).text.Contains("failed"),"Failed brakes remain a component warning instead of disabling all cars");
                Check(((Label)shell.Root.Q("ownedCar:"+fixture.cars[2].instanceId).Q(className:"car-condition")).text.Contains("Unavailable"),"Missing engine remains visibly unavailable");
                Check(((Label)shell.Root.Q("ownedCar:"+fixture.cars[3].instanceId).Q(className:"car-condition")).text.Contains("Reserved"),"Reserved car remains visible with its restriction");
                Check(((Label)shell.Root.Q("ownedCar:"+fixture.cars[4].instanceId).Q(className:"car-condition")).text.Contains("No fuel"),"Empty tank remains visible without refilling");
                int builds = shell.OwnedGridBuildCount;
                yield return new WaitForSecondsRealtime(.3f); shell.Refresh();
                Check(shell.OwnedGridBuildCount==builds,"Unchanged frames retain cached card geometry and previews");
                float deadline = Time.realtimeSinceStartup+45;
                while (shell.Root.Query<Label>(className:"car-class").ToList().Any(label=>label.text=="Class …") && Time.realtimeSinceStartup<deadline)
                    yield return new WaitForSecondsRealtime(.1f);
                Check(shell.Root.Query<Label>(className:"car-class").ToList().All(label=>label.text!="Class …"),"Shared background inspection finishes class estimates without UI rebuilding");
                Check(shell.OwnedGridBuildCount==builds,"Class results update labels without rebuilding cards");
                int reusedCaptures=shell.InspectionCaptureCount, reusedRatings=shell.OwnedRatingRunCount;
                shell.InvalidateOwnedGrid();shell.Refresh();
                Check(shell.InspectionCaptureCount==reusedCaptures&&shell.OwnedRatingRunCount==reusedRatings
                    &&shell.Root.Query<Label>(className:"car-class").ToList().All(label=>label.text!="Class …"),
                    "Forced Garage refresh reuses unchanged per-car inspections and completed quarter-mile ratings");
                // Recorded performance, cosmetic presentation and name changes
                // rebuild their cards, not the car's physical simulation.
                string oldName=first.customName,oldPaint=first.paintHex;
                double oldBest=first.bestQuarterSeconds;
                first.customName="Cosmetic-only audit";first.paintHex="#19375A";first.bestQuarterSeconds=8.999;
                fixture.revision++;
                shell.Refresh();
                Check(shell.InspectionCaptureCount==reusedCaptures&&shell.OwnedRatingRunCount==reusedRatings
                    &&shell.Root.Q<Label>("carClass:"+first.instanceId).text!="Class …",
                    "Rename, repaint and records preserve cached physics and completed PP");
                first.customName=oldName;first.paintHex=oldPaint;first.bestQuarterSeconds=oldBest;
                fixture.revision--;
                shell.Refresh();
                yield return CarFilterChecks(input);
                CarFilterToolbarLayout(1280);yield return Capture("owned-cars-1280");
                var cardRect=shell.Root.Q("ownedCar:"+first.instanceId).worldBound;
                input.MouseButtonAt((int)cardRect.center.x,(int)cardRect.center.y,true); yield return new WaitForSecondsRealtime(.1f);input.MouseButtonAt((int)cardRect.center.x,(int)cardRect.center.y,false);
                yield return new WaitForSecondsRealtime(.2f);
                Check(shell.OwnedDetailsOpen && !shell.ModalOpen && shell.Root.Q("ownedCarDetails").tooltip==first.instanceId && shell.Root.Q("ownedCars").ClassListContains("hidden"),"Clicking a card replaces the grid with exact-instance details, without a dialog");
                Check(shell.Root.Q("ownedCarDetails").Q(className:"car-preview")!=null && shell.Root.Q("ownedCarDetails").Q(className:"car-card-stats").childCount==3,"Details reuse layered preview and common HP/torque/weight facts");
                var dyno=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");
                var expectedSource=InspectionBuild.Capture(fixture,first);var expectedDyno=CarInspection.CalculatePrepared(expectedSource,CarInspection.PrepareCar(expectedSource),false);
                Check(dyno!=null&&dyno.Series[0].Inspection.curve.Count==expectedDyno.curve.Count&&Math.Abs(dyno.Series[0].Inspection.peakHp-expectedDyno.peakHp)<.001&&Math.Abs(dyno.Series[0].Inspection.peakTorque-expectedDyno.peakTorque)<.001,"Details dyno resolves the inspected applied build through authoritative inspection");
                Check(dyno.Series[1].Inspection!=null&&dyno.Series[1].Inspection.peakHp>dyno.Series[0].Inspection.peakHp&&worn.condition.health==.25f,"Details dyno shows reduced worn output and a detached no-wear reference without healing");
                Check(shell.Root.Q("ownedCarDyno").worldBound.xMin>=shell.Root.Q("ownedCarDetails").Q(className:"car-summary").worldBound.xMax&&shell.Root.Q("ownedCarDyno").worldBound.xMax<=shell.Root.Q("ownedDetailsTopRow").worldBound.xMax+1,"Dyno fits to the right of preview/stats in the first details row");
                shell.Refresh();Check(ReferenceEquals(dyno,shell.Root.Q<NativeDynoPlot>("ownedDynoPlot")),"Unchanged details frames retain the computed dyno without running another simulation");
                Check(shell.Root.Q("dynoCurrentLegend").Query<Label>().ToList().First().text=="Current"&&shell.Root.Q("dynoNoWearLegend").Query<Label>().ToList().First().text=="No wear"&&shell.Root.Q("dynoNoWearLegend").Query<Label>().ToList().Last().text.Contains(DisplayUnits.Torque(dyno.Series[1].Inspection.peakTorque,dyno.Units).ToString("F0")),"Dyno legend has separate neutral Current/No wear groups with peak figures");
                var detailBar=shell.Root.Q<ScrollView>("ownedDetailScroll").verticalScroller;
                Check(Mathf.Abs(shell.Root.Q(className:"car-details-frame").worldBound.xMax-detailBar.worldBound.xMax-10)<1&&detailBar.ClassListContains("settings-scrollbar"),"Details scrollbar shares Settings styling and its ten-point right inset");
                var plot=dyno.PlotRect;var point=dyno.LocalToWorld(new Vector2(plot.center.x,plot.yMin+plot.height*.2f));
                input.MoveMouseAt((int)point.x,(int)point.y);yield return new WaitForSecondsRealtime(.2f);
                double middleRpm=expectedSource.build.spec.redlineRpm*.5;var midpoint=expectedDyno.curve.OrderBy(p=>Math.Abs(p.rpm-middleRpm)).First();
                Check(dyno.HoverRpm.HasValue&&Math.Abs(dyno.HoverRpm.Value-middleRpm)<30&&dyno.HoverSamples[0].HasValue&&Math.Abs(dyno.HoverSamples[0].Value.hp-midpoint.hp)<2&&Math.Abs(dyno.HoverSamples[0].Value.torque-midpoint.torque)<2&&dyno.HoverSamples[1].HasValue,"Real pointer hover interpolates current/no-wear figures at the cursor RPM");
                var readout=shell.Root.Q("dynoHoverValues");Check(!readout.ClassListContains("hidden")&&readout.worldBound.xMin>=dyno.worldBound.xMin&&readout.worldBound.xMax<=dyno.worldBound.xMax+1,"Hover figures are visible and clamped inside the dyno sheet");
                yield return Capture("owned-car-dyno-hover");
                point=dyno.LocalToWorld(new Vector2(plot.xMin+2,plot.center.y));input.MoveMouseAt((int)point.x,(int)point.y);yield return new WaitForSecondsRealtime(.1f);
                Check(dyno.HoverRpm.HasValue&&!dyno.HoverSamples[0].HasValue&&!dyno.HoverSamples[1].HasValue,"Hover below the first curve sample does not fabricate idle/output figures");
                input.MoveMouseAt(10,100);yield return new WaitForSecondsRealtime(.1f);Check(!dyno.HoverRpm.HasValue&&readout.ClassListContains("hidden"),"Leaving the plot removes cursor line, intersections and readout");
                yield return EngineStatsChecks(input,dyno);
                // Exercise reuse as a different caller, with no profile or Garage dependency in the component.
                var otherSource=fixture.cars.Where(car=>!string.IsNullOrEmpty(car.engineAssemblyId)).Select(car=>InspectionBuild.Capture(fixture,car)).OrderByDescending(source=>source.build.spec.redlineRpm).First();
                var otherStats=CarInspection.CalculatePrepared(otherSource,CarInspection.PrepareCar(otherSource),false);
                var series=new[] {
                    new NativeDynoSeries("Applied","Applied",dyno.Series[0].Inspection,NativeDynoStyle.Primary),
                    new NativeDynoSeries("Draft","Draft",otherStats,NativeDynoStyle.Alternative),
                    new NativeDynoSeries("Baseline","Applied without wear",dyno.Series[1].Inspection,NativeDynoStyle.Reference)
                };
                var reused=new NativeDynoPanel(series,TorqueUnit.PoundFeet,"comparisonDynoPlot");
                series[0]=series[1];
                Check(reused.Plot.Series.Count==3&&reused.Plot.Series[0].Id=="Applied","Shared dyno captures independent labelled series instead of retaining the caller's mutable list");
                var originalChart=shell.Root.Q("ownedCarDyno");var chartParent=originalChart.parent;int chartIndex=chartParent.IndexOf(originalChart);
                originalChart.RemoveFromHierarchy();reused.AddToClassList("car-dyno");chartParent.Insert(chartIndex,reused);yield return new WaitForSecondsRealtime(.2f);
                Check(reused.Q("dynoDraftLegend").Query<Label>().ToList().First().text=="Draft"&&reused.Q("dynoBaselineLegend").Query<Label>().ToList().First().text=="Applied without wear","Shared legend labels belong to the supplied comparison, without hardcoded Current/No wear headings");
                Check(reused.Plot.RpmLimit>dyno.RpmLimit&&Math.Abs(reused.Plot.RpmLimit-reused.Plot.Series.Max(item=>item.Inspection.source.build.spec.redlineRpm))<.001&&Math.Abs(reused.Plot.HpScale-reused.Plot.Series.Max(item=>item.Inspection.peakHp)*1.08)<.001&&Math.Abs(reused.Plot.TorqueScale-reused.Plot.Series.Max(item=>item.Inspection.peakTorque)*1.08)<.001,"Comparison axes include every supplied build rather than clipping to the first build's limits");
                Check(reused.Q("dynoDraftLegend").Query<Label>().ToList().Last().text.Contains("lb-ft")&&reused.Plot.Units==TorqueUnit.PoundFeet,"Shared comparison converts displayed torque units while retaining Nm inspections");
                var reusePoint=reused.Plot.LocalToWorld(reused.Plot.PlotRect.center);input.MoveMouseAt((int)reusePoint.x,(int)reusePoint.y);yield return new WaitForSecondsRealtime(.2f);
                Check(reused.Plot.HoverRpm.HasValue&&reused.Plot.HoverSamples.All(sample=>sample.HasValue)&&reused.Q<Label>("dynoHoverDraft").text.StartsWith("Draft  ")&&reused.Q<Label>("dynoHoverBaseline").text.StartsWith("Applied without wear  "),"Real pointer inspection synchronizes three labelled builds at one RPM");
                Check(NativeDynoPlot.CurveColor(reused.Plot,true,NativeDynoStyle.Alternative)!=NativeDynoPlot.CurveColor(reused.Plot,true,NativeDynoStyle.Primary)&&NativeDynoPlot.CurveColor(reused.Plot,true,NativeDynoStyle.Alternative)!=NativeDynoPlot.CurveColor(reused.Plot,true,NativeDynoStyle.Reference),"Optional proposed curve has a distinct shared palette and dash pattern");
                Check(!reused.Plot.focusable&&reused.Plot.tabIndex==-1&&JsonUtility.ToJson(fixture)==baseline&&File.ReadAllText(ProfileStore.FilePath)==disk,"Shared comparison rendering does not focus, mutate, heal, refill or save player assets");
                yield return Capture("shared-dyno-three-series");
                input.MoveMouseAt(10,100);yield return new WaitForSecondsRealtime(.1f);
                Check(!reused.Plot.HoverRpm.HasValue&&reused.Plot.HoverSamples.All(sample=>!sample.HasValue),"Shared comparison clears all series on pointer leave");
                reused.RemoveFromHierarchy();chartParent.Insert(chartIndex,originalChart);yield return new WaitForSecondsRealtime(.1f);
                yield return TogglePresentationForChecks();Check(!shell.Visible,"Fixture presentation switch compares the whole Garage details page");
                yield return TogglePresentationForChecks();Check(shell.OwnedDetailsOpen,"Returning from Fixture presentation switch retains inspected car details");
                yield return Key(input,0x50);Check(game.ScreenName=="Garage" && JsonUtility.ToJson(game.Profile)==baseline,"Details block practice shortcut without altering car state");
                yield return Capture("owned-car-details-1280");
                yield return Click(input,"settingsButton");yield return Click(input,"cancelSettings");
                Check(shell.OwnedDetailsOpen && shell.Root.Q("ownedCarDetails").tooltip==first.instanceId,"Settings Cancel returns to the same inspected car page");
                yield return Click(input,"ownedBack");Check(!shell.OwnedDetailsOpen,"Back returns to the grid without selecting a car");
                yield return TogglePresentationForChecks(); yield return TogglePresentationForChecks();
                Check(JsonUtility.ToJson(fixture)==baseline && File.ReadAllText(ProfileStore.FilePath)==disk,"Reading/clicking cards and Fixture presentation switch do not select, save, spend, heal or replace assets");
                foreach (int width in new[] {1024,1920}) {
                    Screen.SetResolution(width,width==1024?768:1080,false); yield return new WaitForSecondsRealtime(.4f);shell.Refresh();yield return new WaitForEndOfFrame();
                    var viewport=shell.Root.Q<ScrollView>("ownedCars").contentViewport.worldBound;
                    var cards=shell.Root.Q("ownedCarGrid").Query(className:"owned-car-card").ToList();
                    Check(cards.All(card=>card.worldBound.xMin>=viewport.xMin-1 && card.worldBound.xMax<=viewport.xMax+1),"Grid reflows without horizontal overflow at "+width);
                    Check(cards.All(card=>card.tabIndex==-1),"Cards do not introduce Tab traversal at "+width);
                    Check(cards.Count(card=>Mathf.Abs(card.worldBound.yMin-cards[0].worldBound.yMin)<1)==2,"Garage keeps exactly two cards per row at "+width);
                    Check(cards.All(card=>card.Q("carSummary").worldBound.xMin>=card.Q("carPreview").worldBound.xMax && card.Q("carSummary").worldBound.xMax<=card.worldBound.xMax && card.Q(className:"car-card-stats").childCount==3),"HP, torque and weight stay to the right of each preview at "+width);
                    CarFilterToolbarLayout(width);yield return Capture("owned-cars-"+width);
                    {
                        yield return Click(input,"ownedCar:"+first.instanceId);
                        var detail=shell.Root.Q("ownedDetails").worldBound;
                        Check(detail.xMin>=0 && detail.xMax<=shell.Root.worldBound.xMax && shell.Root.Q("ownedUseCar").worldBound.yMax<=shell.Root.worldBound.yMax,"Car detail actions remain reachable at compact resolution");
                        var chart=shell.Root.Q("ownedCarDyno");
                        Check(chart.worldBound.width>250&&chart.worldBound.xMax<=shell.Root.Q("ownedDetailsTopRow").worldBound.xMax+1,"Details dyno remains readable and within its first row at "+width);
                        yield return Capture("owned-car-details-"+width);
                        var sizedPlot=shell.Root.Q<NativeDynoPlot>("ownedDynoPlot");var sizedPoint=sizedPlot.LocalToWorld(sizedPlot.PlotRect.center);
                        input.MoveMouseAt((int)sizedPoint.x,(int)sizedPoint.y);yield return new WaitForSecondsRealtime(.15f);
                        var sizedReadout=shell.Root.Q("dynoHoverValues");Check(sizedPlot.HoverRpm.HasValue&&sizedReadout.worldBound.xMax<=sizedPlot.worldBound.xMax+1&&sizedReadout.worldBound.yMax<=sizedPlot.worldBound.yMax+1,"Hover readout fits the dyno sheet at "+width);
                        yield return Capture("owned-car-dyno-hover-"+width);
                        yield return Click(input,"ownedStatsToggle");
                        var statScroll=shell.Root.Q<ScrollView>("ownedDetailScroll");statScroll.scrollOffset=new Vector2(0,320);yield return new WaitForSecondsRealtime(.15f);
                        var statPanel=shell.Root.Q<NativeStatsPanel>("ownedCarStats");var statViewport=statScroll.contentViewport.worldBound;
                        Check(!statPanel.ClassListContains("hidden")&&statPanel.Query(className:"stat-row").ToList().All(row=>row.worldBound.xMin>=statViewport.xMin-1&&row.worldBound.xMax<=statViewport.xMax+1),"Expanded Engine stats reflow inside the details viewport at "+width);
                        Check(statPanel.Query<Label>(className:"stat-value").ToList().All(label=>label.worldBound.xMax<=statViewport.xMax+1)&&shell.Root.Q("ownedUseCar").worldBound.yMax<=shell.Root.worldBound.yMax,"Engine values and car actions remain reachable at "+width);
                        yield return Capture("engine-stats-"+width);yield return StatGroupLayoutChecks(input,width);statScroll.scrollOffset=Vector2.zero;yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"ownedStatsToggle");

                        yield return Click(input,"ownedBack");
                    }
                }
                var target = new RenderTexture(3840,2160,24); target.Create();
                shell.Panel.targetTexture = target; yield return new WaitForSecondsRealtime(.4f); yield return new WaitForEndOfFrame();
                CarFilterToolbarLayout(3840);
                var viewport4k = shell.Root.Q<ScrollView>("ownedCars").contentViewport.worldBound;
                Check(shell.Panel.scale==2 && shell.Root.Q("ownedCarGrid").Query(className:"owned-car-card").ToList().All(card=>card.worldBound.xMax<=viewport4k.xMax+1),"Owned grid fits true 4K target with shared two-times scale");
                var cards4k=shell.Root.Q("ownedCarGrid").Query(className:"owned-car-card").ToList();
                Check(cards4k.Count(card=>Mathf.Abs(card.worldBound.yMin-cards4k[0].worldBound.yMin)<1)==2,"Garage keeps exactly two cards per row at 4K");
                Check(cards4k.All(card=>card.Q("carSummary").worldBound.xMin>=card.Q("carPreview").worldBound.xMax && card.Q("carSummary").worldBound.xMax<=card.worldBound.xMax),"Right-side car summaries fit at 4K");
                var previous = RenderTexture.active; RenderTexture.active=target;
                var image = new Texture2D(3840,2160,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,3840,2160),0,0);image.Apply();
                File.WriteAllBytes(Path.Combine(folder,"owned-cars-4k-target.png"),image.EncodeToPNG());
                RenderTexture.active=previous;shell.Panel.targetTexture=null;target.Release();Destroy(target);Destroy(image);
                Screen.SetResolution(1280,720,false); yield return new WaitForSecondsRealtime(.3f);
                var scroll=shell.Root.Q<ScrollView>("ownedCars");scroll.scrollOffset=new Vector2(0,100);yield return new WaitForSecondsRealtime(.2f);
                yield return Click(input,"settingsButton"); yield return Click(input,"cancelSettings");
                Check(scroll.scrollOffset.y>50,"Garage scroll position survives Settings and Cancel");
                Check(File.ReadAllText(ProfileStore.FilePath)==disk,"Read-only grid and detail scenarios leave durable player assets untouched");
                yield return Click(input,"ownedCar:"+first.instanceId);
                yield return Click(input,"ownedBack");Check(scroll.scrollOffset.y>50,"Back from car details restores the grid scroll position");
                scroll.scrollOffset=Vector2.zero;yield return new WaitForSecondsRealtime(.2f);
                yield return Click(input,"ownedCar:"+first.instanceId);yield return Click(input,"ownedUseCar");
                yield return Capture("owned-car-use-result");
                Check(!shell.OwnedDetailsOpen && game.Profile.selectedOwnedVehicleId==first.instanceId,"Use this car selects the exact inspected owned instance: "+game.NativeNotice);
                var stored=JsonUtility.FromJson<PlayerProfile>(ProfileSaveCodec.ReadJson(ProfileStore.FilePath));
                Check(stored.selectedOwnedVehicleId==first.instanceId && game.Profile.revision==fixture.revision+1,"Current-car change is saved through one profile transaction");
                var unchanged=JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(game.Profile));unchanged.selectedOwnedVehicleId=fixture.selectedOwnedVehicleId;unchanged.selectedVehicleId=fixture.selectedVehicleId;unchanged.revision=fixture.revision;
                Check(JsonUtility.ToJson(unchanged)==baseline,"Selection preserves all car/part identities, wear, faults, resources, settings and records");
                fixture=game.Profile;
                Check(shell.Root.Query(className:"car-current").ToList().Count==1 && shell.Root.Q("ownedCar:"+first.instanceId).Q(className:"car-current")!=null,"CURRENT marker moves only to the newly selected exact car");
                string saved=File.ReadAllText(ProfileStore.FilePath);
                yield return Click(input,"ownedCar:"+first.instanceId);
                Check(!shell.Root.Q("ownedUseCar").enabledInHierarchy,"Already-current car cannot create a redundant save");
                yield return Key(input,0x1b);Check(!shell.OwnedDetailsOpen && File.ReadAllText(ProfileStore.FilePath)==saved,"Escape returns from current-car details without saving");
                yield return Click(input,"ownedCar:"+second.instanceId);
                long staleRevision=fixture.revision;fixture.revision++;
                Check(!game.SelectNativeCar(second.instanceId,staleRevision) && fixture.selectedOwnedVehicleId==first.instanceId && File.ReadAllText(ProfileStore.FilePath)==saved,"Stale selection command rejects the change and retains the current car/save");
                shell.Refresh();
                using(var locked=new FileStream(ProfileStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                    yield return Click(input,"ownedUseCar");
                    Check(shell.OwnedDetailsOpen && !string.IsNullOrEmpty(shell.Root.Q<Label>("carSelectionError").text) && game.Profile.selectedOwnedVehicleId==first.instanceId && File.ReadAllText(ProfileStore.FilePath)==saved,"Failed selection save reports an inline error and rolls back the live choice");
                }
                yield return Click(input,"ownedUseCar");
                fixture=game.Profile;
                Check(!shell.OwnedDetailsOpen && fixture.selectedOwnedVehicleId==second.instanceId && fixture.parts.Find(part=>part.instanceId==failed.instanceId).condition.failed,"Retry after save failure selects the car while keeping failed brakes failed");
                yield return Click(input,"ownedCar:"+fixture.cars[2].instanceId);yield return Click(input,"ownedUseCar");fixture=game.Profile;
                Check(!shell.OwnedDetailsOpen && fixture.selectedOwnedVehicleId==fixture.cars[2].instanceId && string.IsNullOrEmpty(fixture.SelectedCar.engineAssemblyId),"Incomplete cars remain selectable for management without recreating an engine");
                yield return Capture("owned-cars-selected");
                yield return RenameCarChecks(input,first.instanceId);
                fixture=game.Profile;
                yield return MaintenanceChecks(input,first.instanceId,second.instanceId,fixture.cars[3].instanceId);
                fixture=game.Profile;
                saved=File.ReadAllText(ProfileStore.FilePath);
                fixture.cars.Clear();shell.InvalidateOwnedGrid();shell.Refresh();yield return Capture("owned-cars-empty");
                Check(shell.Root.Q("ownedCarGrid").Query(className:"owned-car-card").ToList().Count==0 && shell.Root.Q<Label>(className:"car-empty").text=="No owned cars","Empty garage shows no fabricated car");
                Check(File.ReadAllText(ProfileStore.FilePath)==saved,"Empty-state browsing does not write another save");
            } finally {
                if(shell.OwnedDetailsOpen)typeof(NativeMenuShell).GetMethod("BackToOwnedCars",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);
                profileField.SetValue(game,original);game.settings=original.driving;
                typeof(PrototypeGame).GetMethod("ShowGarageCar",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(game,null);
                ProfileStore.Flush();SqliteStateStore.Invalidate();File.WriteAllBytes(ProfileStore.FilePath,diskBytes);
                if(backupBytes!=null)File.WriteAllBytes(ProfileStore.FilePath+".bak",backupBytes);
                else if(File.Exists(ProfileStore.FilePath+".bak"))File.Delete(ProfileStore.FilePath+".bak");
                shell.InvalidateOwnedGrid();shell.Refresh();
            }
        }
        IEnumerator RenameCarChecks(WindowsKeyboardProbe input, string id)
        {
            var before = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(game.Profile)); before.catalog=game.Profile.catalog;
            var originalCar = before.cars.Find(car=>car.instanceId==id);
            string originalName=originalCar.customName, saved=File.ReadAllText(ProfileStore.FilePath);
            var oldCar=JsonUtility.FromJson<OwnedCar>("{\"vehicleId\":\"starter-hatch\"}");
            Check(VehicleCollection.DisplayName(before.catalog,oldCar)==before.catalog.Spec(oldCar.vehicleId).displayName,"Existing owned-car data without a custom name falls back to the model name");
            yield return Click(input,"ownedCar:"+id);yield return Click(input,"renameOwnedCar");
            var field=shell.Root.Q<TextField>("ownedCarName");
            Check(shell.ModalOpen && !shell.Root.Q("ownedDetails").enabledInHierarchy && field.maxLength==48 && field.tabIndex==-1,"Pencil opens a themed rename form with modal ownership and a bounded editable input");
            Check(!shell.Root.Q("dialogSave").enabledInHierarchy,"Unchanged name cannot create a redundant save");
            yield return Click(input,"ownedCarName");
            foreach(char letter in "track build")yield return Key(input,(ushort)(letter==' '?0x20:char.ToUpperInvariant(letter)));
            Check(field.value=="track build" && shell.EditingText,"Real keyboard text entry edits the name draft");
            yield return Key(input,0x77);Check(shell.Visible && shell.ModalOpen && field.value=="track build","F8 leaves the rename draft and confirmation in place");
            yield return Key(input,0x09);Check(shell.EditingText && shell.ModalOpen,"Rename form preserves the no-Tab-navigation policy");
            yield return Capture("owned-car-rename-dialog");
            yield return Click(input,"dialogCancel");
            Check(!shell.ModalOpen && shell.OwnedDetailsOpen && JsonUtility.ToJson(game.Profile)==JsonUtility.ToJson(before) && File.ReadAllText(ProfileStore.FilePath)==saved,"Cancel discards the typed name without leaving details or saving");
            yield return Click(input,"renameOwnedCar");shell.Root.Q<TextField>("ownedCarName").value="discard x";yield return Click(input,"modalClose");
            Check(!shell.ModalOpen && shell.OwnedDetailsOpen && File.ReadAllText(ProfileStore.FilePath)==saved,"Rename X discards the draft and retains the details page");
            yield return Click(input,"renameOwnedCar");shell.Root.Q<TextField>("ownedCarName").value="discard escape";yield return Key(input,0x1b);
            Check(!shell.ModalOpen && shell.OwnedDetailsOpen && File.ReadAllText(ProfileStore.FilePath)==saved,"Escape closes only the rename dialog, without cascading to Back");
            yield return Click(input,"renameOwnedCar");field=shell.Root.Q<TextField>("ownedCarName");field.value="  Track build  ";
            Check(JsonUtility.ToJson(game.Profile)==JsonUtility.ToJson(before) && File.ReadAllText(ProfileStore.FilePath)==saved,"Previewing a changed name does not mutate assets or write saves");
            yield return Click(input,"dialogSave");
            Check(!shell.ModalOpen && shell.OwnedDetailsOpen && shell.Root.Q<Label>("ownedDetailTitle").text=="Track build","Confirming a name retains details and updates its heading");
            var stored=JsonUtility.FromJson<PlayerProfile>(ProfileSaveCodec.ReadJson(ProfileStore.FilePath)); stored.catalog=before.catalog;
            Check(stored.cars.Find(car=>car.instanceId==id).customName=="Track build" && game.Profile.revision==before.revision+1,"Trimmed per-instance name survives save deserialization with exactly one transaction");
            var unchanged=JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(game.Profile));unchanged.revision=before.revision;unchanged.cars.Find(car=>car.instanceId==id).customName=originalName;
            Check(JsonUtility.ToJson(unchanged)==JsonUtility.ToJson(before),"Renaming preserves selection, all other names, parts, condition, resources, settings and records");
            Check(VehicleCollection.Label(stored.catalog,stored.cars.Find(car=>car.instanceId==id)).StartsWith("Track build / "),"Shared legacy ownership labels also identify the renamed build");
            yield return Click(input,"ownedBack");
            Check(shell.Root.Q("ownedCar:"+id).Q<Label>(className:"car-card-title").text=="Track build" && game.Profile.cars.Where(car=>car.vehicleId==originalCar.vehicleId && car.instanceId!=id).All(car=>car.customName==before.cars.Find(old=>old.instanceId==car.instanceId).customName),"Grid uses the custom name without renaming duplicate models");
            yield return Capture("owned-car-renamed-grid");
            saved=File.ReadAllText(ProfileStore.FilePath);
            Check(game.RenameNativeCar(id,game.Profile.revision,"Track build") && File.ReadAllText(ProfileStore.FilePath)==saved,"Same-name command is a no-op without a save");
            Check(!game.RenameNativeCar(id,game.Profile.revision-1,"stale") && !game.RenameNativeCar("missing-car",game.Profile.revision,"missing") && !game.RenameNativeCar(id,game.Profile.revision,new string('x',49)) && !game.RenameNativeCar(id,game.Profile.revision,"bad\nname") && File.ReadAllText(ProfileStore.FilePath)==saved,"Stale/missing targets and overlong/multiline names reject without saving");
            yield return Click(input,"ownedCar:"+id);yield return Click(input,"renameOwnedCar");field=shell.Root.Q<TextField>("ownedCarName");field.value="Retry build";
            using(var locked=new FileStream(ProfileStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                yield return Click(input,"dialogSave");
                Check(shell.ModalOpen && field.value=="Retry build" && !string.IsNullOrEmpty(shell.Root.Q<Label>("renameCarError").text) && game.Profile.cars.Find(car=>car.instanceId==id).customName=="Track build" && File.ReadAllText(ProfileStore.FilePath)==saved,"Failed rename save retains the draft, reports an inline error and rolls back the name");
            }
            yield return Click(input,"dialogSave");Check(!shell.ModalOpen && game.Profile.cars.Find(car=>car.instanceId==id).customName=="Retry build","Rename can retry after a save failure");
            yield return Click(input,"renameOwnedCar");field=shell.Root.Q<TextField>("ownedCarName");field.value=new string('W',48);
            Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);shell.Refresh();yield return new WaitForEndOfFrame();
            Check(shell.Root.Q("dialogSave").worldBound.xMax<=shell.Root.worldBound.xMax && field.worldBound.xMin>=0 && field.worldBound.xMax<=shell.Root.worldBound.xMax,"Rename input and confirmation fit the compact window");
            yield return Capture("owned-car-rename-1024");yield return Click(input,"dialogSave");yield return new WaitForEndOfFrame();
            Check(shell.Root.Q("renameOwnedCar").worldBound.xMax<=shell.Root.worldBound.xMax && !shell.Root.Q<Label>("ownedDetailTitle").enableRichText,"Maximum-length headings keep the pencil reachable and render names as plain text");
            yield return Capture("owned-car-long-name-1024");
            yield return Click(input,"renameOwnedCar");shell.Root.Q<TextField>("ownedCarName").value="";yield return Click(input,"dialogSave");
            Check(shell.Root.Q<Label>("ownedDetailTitle").text==before.catalog.Spec(originalCar.vehicleId).displayName && game.Profile.cars.Find(car=>car.instanceId==id).customName=="","Clearing the name explicitly restores the model name");
            yield return Click(input,"ownedBack");
            Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
        }
#endif
    }
}
