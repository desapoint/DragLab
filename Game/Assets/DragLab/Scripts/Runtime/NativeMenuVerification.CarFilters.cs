using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        VisualElement[] VisibleOwnedCards()=>shell.Root.Q("ownedCarGrid").Children().Where(c=>c.ClassListContains("owned-car-card")&&!c.ClassListContains("hidden")).ToArray();
        IEnumerator CarFilterClick(WindowsKeyboardProbe input,string id)
        {
            shell.Root.Q<ScrollView>("modalContent").ScrollTo(shell.Root.Q(id));yield return new WaitForSecondsRealtime(.1f);yield return Click(input,id);
        }
        IEnumerator WaitForOwnedRatings()
        {
            float deadline=Time.realtimeSinceStartup+40;
            while((shell.HasPendingOwnedRating||shell.OwnedEntries.Any(entry=>entry.RatingPending||entry.InspectionPending))&&Time.realtimeSinceStartup<deadline)
                yield return null;
            Check(!shell.HasPendingOwnedRating&&shell.OwnedEntries.All(entry=>!entry.RatingPending&&!entry.InspectionPending),
                "Every owned inspection and rating completes publication");
        }
        IEnumerator OwnedRatingPublicationChecks(WindowsKeyboardProbe input)
        {
            var profile=game.Profile;
            var cars=profile.cars.Select(car=>(Car:car,Oil:car.fluids.oilLitres)).ToArray();
            var disk=System.IO.File.ReadAllBytes(ProfileStore.FilePath);
            long revision=profile.revision;
            string oldPhase=FramePacingProbe.OverridePhase;
            Check(cars.Length>=5,"Rating publication fixture has multiple cars in the same roster");
            try {
                FramePacingProbe.OverridePhase="owned-ratings/default-order";
                foreach(var item in cars)item.Car.fluids.oilLitres=item.Oil*.9;
                shell.InvalidateOwnedGrid();shell.Refresh();
                string selected=profile.SelectedCar.instanceId;
                Check(VisibleOwnedCards().Length==cars.Length&&
                    shell.OwnedEntries.Any(entry=>entry.InspectionPending&&entry.Id!=selected)&&
                    shell.OwnedEntries.Any(entry=>entry.Id==selected&&!entry.InspectionPending&&entry.Hp.HasValue),
                    "Cold roster exposes every card and the current car's exact facts before copied inspections finish");
                Check(shell.OwnedEntries.Where(entry=>entry.InspectionPending).All(entry=>
                    !entry.Hp.HasValue&&!entry.Torque.HasValue&&!entry.Weight.HasValue&&!entry.Condition.HasValue&&
                    shell.Root.Q<Button>("ownedCar:"+entry.Id).enabledInHierarchy&&
                    shell.Root.Q<Button>("ownedWarnings:"+entry.Id).ClassListContains("warning-pending")&&
                    shell.Root.Q("ownedCar:"+entry.Id).Q<Label>("ownedCardHp").text=="—"),
                    "Pending facts stay unknown and a cold card remains actionable");
                int ratingRuns=shell.OwnedRatingRunCount;
                shell.InvalidateOwnedGrid();shell.Refresh();
                Check(shell.OwnedRatingRunCount==ratingRuns,
                    "A same-input rebuild preserves the pending ratings");
                var opened=shell.OwnedEntries.Last(entry=>entry.InspectionPending);
                var open=typeof(NativeMenuShell).GetMethod("OpenOwnedCar",BindingFlags.Instance|BindingFlags.NonPublic);
                var back=typeof(NativeMenuShell).GetMethod("BackToOwnedCars",BindingFlags.Instance|BindingFlags.NonPublic);
                open.Invoke(shell,new object[]{opened.Id});
                Check(shell.OwnedDetailsOpen&&shell.Root.Q("ownedCarDetails").tooltip==opened.Id&&
                    !opened.InspectionPending&&opened.Hp.HasValue&&shell.Root.Q<Button>("ownedFittedParts")!=null,
                    "Opening a pending car shows its exact summary and fitted-parts action immediately");
                back.Invoke(shell,null);
                int queries=shell.OwnedQueryRefreshCount, builds=shell.OwnedGridBuildCount;
                var cards=VisibleOwnedCards();
                Check(shell.OwnedQuery.Sort==OwnedCarSort.OwnedOrder&&shell.OwnedEntries.Any(entry=>entry.RatingPending),
                    "Default roster shows which cards are waiting for a rating");
                yield return WaitForOwnedRatings();
                Check(shell.OwnedQueryRefreshCount==queries&&shell.OwnedGridBuildCount==builds&&cards.SequenceEqual(VisibleOwnedCards()),
                    "Default-order rating publication preserves card order without reapplying the grid query");
                Check(shell.OwnedEntries.Any(entry=>entry.Rating!=null)&&shell.OwnedEntries.All(entry=>
                    shell.Root.Q<Label>("carClass:"+entry.Id).text==(entry.Rating==null?"Class unavailable · PP —":
                        "Class "+entry.Rating.performanceClass+" · PP "+entry.Rating.points)),
                    "Class and PP labels report the corresponding completed rating");

                FramePacingProbe.OverridePhase="owned-ratings/inspection-freshness";
                shell.OwnedQuery.Minimum[1]=0;
                foreach(var item in cars)item.Car.fluids.oilLitres=item.Oil*.85;
                shell.InvalidateOwnedGrid();shell.Refresh();
                Check(shell.OwnedEntries.Any(entry=>entry.InspectionPending)&&VisibleOwnedCards().Length<cars.Length,
                    "An HP range excludes pending measurements while inspection is running");
                var changed=cars.Last(item=>item.Oil>.1&&shell.OwnedEntries.Any(entry=>entry.Id==item.Car.instanceId&&entry.InspectionPending));
                var filter=typeof(NativeMenuShell).GetMethod("OpenOwnedCarFilters",BindingFlags.Instance|BindingFlags.NonPublic);
                filter.Invoke(shell,new object[]{null});
                var preview=shell.Root.Q<Label>("ownedFilterPreview");
                Check(preview.text=="Calculating car stats…","The open filter marks its count pending while car facts are unknown");
                var beforeSource=InspectionBuild.Capture(profile,changed.Car);
                var before=CarInspection.CalculatePrepared(beforeSource,CarInspection.PrepareCar(beforeSource),false);
                changed.Car.fluids.oilLitres=changed.Oil*.75;
                var source=InspectionBuild.Capture(profile,changed.Car);
                var expectedInspection=CarInspection.CalculatePrepared(source,CarInspection.PrepareCar(source),false);
                bool showedOld=false;
                float inspectionDeadline=Time.realtimeSinceStartup+40;
                while(shell.HasPendingOwnedRating&&Time.realtimeSinceStartup<inspectionDeadline) {
                    showedOld|=shell.OwnedEntries.Any(entry=>entry.Id==changed.Car.instanceId&&entry.Weight==before.vehicleMassKg);
                    yield return null;
                }
                yield return WaitForOwnedRatings();
                var refreshed=shell.OwnedEntries.Single(entry=>entry.Id==changed.Car.instanceId);
                Check(!showedOld&&before.vehicleMassKg!=expectedInspection.vehicleMassKg&&
                    refreshed.Hp==expectedInspection.peakHp&&refreshed.Torque==expectedInspection.peakTorque&&
                    refreshed.Weight==expectedInspection.vehicleMassKg&&VisibleOwnedCards().Length==cars.Length&&
                    !shell.Root.Q<Button>("ownedWarnings:"+refreshed.Id).ClassListContains("warning-pending"),
                    "Same-revision edits reject stale worker facts and the HP range includes the exact updated card");
                Check(ReferenceEquals(preview,shell.Root.Q<Label>("ownedFilterPreview"))&&
                    preview.text==cars.Length+" / "+cars.Length+" cars",
                    "The same open filter shows the exact later count without editing its draft");
                yield return Click(input,"dialogCancel");
                shell.OwnedQuery.Minimum[1]=null;
                shell.ApplyOwnedQuery();

                FramePacingProbe.OverridePhase="owned-ratings/pp-sort";
                yield return Click(input,"ownedCarSort");yield return CarFilterClick(input,"ownedSortBy:PP");
                yield return CarFilterClick(input,"ownedSortDirection:Descending");yield return Click(input,"dialogApply");
                foreach(var item in cars)item.Car.fluids.oilLitres=item.Oil*.8;
                shell.InvalidateOwnedGrid();shell.Refresh();
                queries=shell.OwnedQueryRefreshCount; builds=shell.OwnedGridBuildCount;
                yield return WaitForOwnedRatings();
                var expected=shell.OwnedEntries.ToList();expected.Sort(shell.OwnedQuery.Compare);
                Check(shell.OwnedQuery.Sort==OwnedCarSort.PP&&shell.OwnedQuery.Descending&&
                    shell.OwnedQueryRefreshCount>queries&&shell.OwnedGridBuildCount==builds&&
                    VisibleOwnedCards().Select(card=>card.name).SequenceEqual(expected.Select(entry=>"ownedCar:"+entry.Id)),
                    "Rating publication reapplies a real PP sort and keeps unavailable values in stable order");

                FramePacingProbe.OverridePhase="owned-ratings/dealer-isolation";
                yield return Click(input,"garageDealer");
                float dealerDeadline=Time.realtimeSinceStartup+40;
                while(shell.CaptureTasksPending&&Time.realtimeSinceStartup<dealerDeadline)yield return null;
                yield return null;
                Check(!shell.CaptureTasksPending&&shell.Root.Q("dealerCarGrid").childCount>0,"Dealership ratings finish before the isolation check");
                foreach(var item in cars)item.Car.fluids.oilLitres=item.Oil*.7;
                shell.InvalidateOwnedGrid();shell.Refresh();
                queries=shell.OwnedQueryRefreshCount;
                var dealerCards=shell.Root.Q("dealerCarGrid").Children().ToArray();
                yield return WaitForOwnedRatings();
                Check(shell.OwnedQueryRefreshCount==queries&&dealerCards.SequenceEqual(shell.Root.Q("dealerCarGrid").Children()),
                    "Owned rating publication preserves the open dealership query and cards");
                yield return Click(input,"garageOwned");
                Check(profile.revision==revision&&disk.SequenceEqual(System.IO.File.ReadAllBytes(ProfileStore.FilePath)),
                    "Rating publication and sorting do not persist the fixture's temporary fluid edits");
            } finally {
                FramePacingProbe.OverridePhase=oldPhase;
                foreach(var item in cars)item.Car.fluids.oilLitres=item.Oil;
                shell.ResetOwnedQuery();shell.InvalidateOwnedGrid();shell.Refresh();
            }
        }
        IEnumerator CarFilterChecks(WindowsKeyboardProbe input)
        {
            var profile=game.Profile;string baseline=JsonUtility.ToJson(profile),disk=System.IO.File.ReadAllText(ProfileStore.FilePath);
            int builds=shell.OwnedGridBuildCount,probes=shell.OwnedRatingRunCount;
            var entries=shell.OwnedEntries;
            Check(entries.Count==profile.cars.Count&&entries.All(e=>e.Type!="Unspecified"),"Authored body types cover every owned model without deriving type from temporary sprite art");
            Check(entries.Where(e=>e.Rating!=null).All(e=>shell.Root.Q<Label>("carClass:"+e.Id).text.Contains("PP "+e.Rating.points)),"Cards show PP from the same completed quarter-mile rating as rank");
            yield return Click(input,"ownedCarSearch");yield return Key(input,0x4A);yield return Key(input,0x55);yield return Key(input,0x4E);
            Check(shell.Root.Q<TextField>("ownedCarSearch").value.ToLowerInvariant()=="jun"&&VisibleOwnedCards().Length==entries.Count(e=>new OwnedCarQuery {Search="jun"}.Matches(e)),"Real keyboard search filters named/model instances as text is entered");
            yield return Capture("car-search");yield return Click(input,"ownedCarClear");
            Check(VisibleOwnedCards().Length==entries.Count&&shell.OwnedQuery.Search=="","Clear restores the complete grid without selecting another car");
            yield return Click(input,"ownedCarFilters");yield return CarFilterClick(input,"ownedFilterType:Coupe");
            Check(shell.OwnedQuery.Type=="All"&&VisibleOwnedCards().Length==entries.Count,"Filter dialog choices stay draft until Apply");
            yield return Capture("car-filters");yield return Click(input,"dialogCancel");
            Check(shell.OwnedQuery.Type=="All","Cancel discards filter draft");
            yield return Click(input,"ownedCarFilters");yield return CarFilterClick(input,"ownedFilterType:Coupe");yield return Click(input,"dialogApply");
            Check(VisibleOwnedCards().Select(c=>c.name).SequenceEqual(entries.Where(e=>e.Type=="Coupe").Select(e=>"ownedCar:"+e.Id)),"Body-type Apply shows exact matching instances in stable owned order");
            yield return Click(input,"settingsButton");yield return Click(input,"cancelSettings");
            Check(shell.OwnedQuery.Type=="Coupe"&&VisibleOwnedCards().Length==entries.Count(e=>e.Type=="Coupe"),"Settings Cancel retains search/filter state");
            yield return TogglePresentationForChecks();Check(!shell.Visible,"Fixture presentation switch can compare the legacy Garage while a native filter is applied");yield return TogglePresentationForChecks();
            Check(shell.OwnedQuery.Type=="Coupe"&&VisibleOwnedCards().Length==entries.Count(e=>e.Type=="Coupe"),"Fixture presentation switch whole-interface comparison retains the native filtered view");
            yield return Click(input,"ownedCarFilters");yield return Click(input,"dialogReset");
            Check(shell.OwnedQuery.Type=="Coupe"&&shell.ModalOpen&&shell.Root.Q<Label>("ownedFilterPreview").text.StartsWith(entries.Count+" /"),"Reset previews cleared filter criteria without publishing until Apply");yield return Click(input,"dialogCancel");
            yield return Click(input,"ownedCarSort");yield return CarFilterClick(input,"ownedSortBy:HP");yield return CarFilterClick(input,"ownedSortDirection:Descending");yield return Click(input,"dialogApply");
            var expected=entries.Where(shell.OwnedQuery.Matches).ToList();expected.Sort(shell.OwnedQuery.Compare);
            Check(VisibleOwnedCards().Select(c=>c.name).SequenceEqual(expected.Select(e=>"ownedCar:"+e.Id)),"Real sort controls order the filtered grid by applied HP descending");
            yield return Capture("car-sorted-hp");
            yield return Click(input,"ownedCarFilters");yield return CarFilterClick(input,"ownedFilterType:All");
            var min=shell.Root.Q<TextField>("ownedFilterMin2");var max=shell.Root.Q<TextField>("ownedFilterMax2");
            min.value="500";max.value="100";Check(!shell.Root.Q<Button>("dialogApply").enabledSelf&&shell.Root.Q<Label>("ownedFilterError").text.Length>0,"Inverted ranges disable Apply instead of silently exchanging values");
            min.value="NaN";max.value="";Check(!shell.Root.Q<Button>("dialogApply").enabledSelf,"Non-finite numeric filter input rejects");
            min.value="200";max.value="";Check(shell.Root.Q<Button>("dialogApply").enabledSelf,"Blank upper bound means unrestricted rather than zero");
            yield return CarFilterClick(input,"ownedFilterMin2");yield return Capture("car-filter-ranges");yield return Click(input,"dialogApply");
            Check(Math.Abs(shell.OwnedQuery.Minimum[2].Value-200/DisplayUnits.Torque(1,SharedUnitSettings.Current.torque))<.001&&VisibleOwnedCards().Length==entries.Count(shell.OwnedQuery.Matches),"Torque range converts selected display units back to canonical Nm");
            yield return Click(input,"ownedCarClear");
            yield return Click(input,"ownedCarFilters");yield return CarFilterClick(input,"ownedFilterType:SUV");yield return Click(input,"dialogApply");
            Check(VisibleOwnedCards().Length==0&&!shell.Root.Q("ownedCarNoMatches").ClassListContains("hidden")&&profile.cars.Count==entries.Count,"Zero matches show a recoverable filter state without fabricating cars or emptying ownership");
            yield return Capture("car-no-matches");yield return Click(input,"ownedCarClear");
            foreach(string drive in new[] {"FWD","RWD","AWD","4×4"}) {
                var query=new OwnedCarQuery {Drive=drive};
                Check(entries.Where(query.Matches).All(e=>drive=="4×4"?e.LockedCenter:e.Drive==drive),"Drivetrain query uses applied coupling semantics: "+drive);
            }
            foreach(string status in new[] {"Ready","Needs service","Reserved","Unavailable","No fuel"}) {
                var query=new OwnedCarQuery {Status=status};Check(entries.Count(query.Matches)==entries.Count(e=>e.Status==status),"Readiness filter preserves actual availability: "+status);
            }
            foreach(var sort in Enum.GetValues(typeof(OwnedCarSort)).Cast<OwnedCarSort>())foreach(bool descending in new[] {false,true}) {
                var query=new OwnedCarQuery {Sort=sort,Descending=descending};var ordered=entries.ToList();ordered.Sort(query.Compare);
                Check(ordered.Zip(ordered.Skip(1),(a,b)=>query.Compare(a,b)<=0).All(ok=>ok),"Sort is consistent with stable ties/unavailable values: "+sort+" / "+descending);
            }
            foreach(string rank in new[] {"F","E","D","C","B","A","S"})Check(entries.Count(new OwnedCarQuery {Rank=rank}.Matches)==entries.Count(e=>e.Rating?.performanceClass==rank),"Rank filter uses authoritative completed classification: "+rank);
            var combined=new OwnedCarQuery {Drive="RWD",Type="Coupe",Minimum=new double?[] {null,100,100,null,null},Maximum=new double?[] {null,null,null,3000,100}};
            Check(entries.Where(combined.Matches).All(e=>e.Drive=="RWD"&&e.Type=="Coupe"&&e.Hp>=100&&e.Torque>=100&&e.Weight<=3000),"Category and numeric filters intersect on the same applied snapshot");
            var noRating=new OwnedCarEntry {Id="unknown",Name="Unknown",Order=100,RatingPending=true};
            var known=new OwnedCarEntry {Id="known",Name="Known",Order=0,Rating=new BenchmarkResult {performanceClass="B",points=600}};
            foreach(bool descending in new[] {false,true})Check(new OwnedCarQuery {Sort=OwnedCarSort.PP,Descending=descending}.Compare(noRating,known)>0&&!new OwnedCarQuery {Minimum=new double?[] {0,null,null,null,null}}.Matches(noRating),"Unavailable PP stays last and cannot pass a numeric bound: "+descending);
            var locked=new OwnedCarEntry {Drive="AWD",LockedCenter=true};Check(new OwnedCarQuery {Drive="AWD"}.Matches(locked)&&new OwnedCarQuery {Drive="4×4"}.Matches(locked)&&new OwnedCarQuery {Search="4x4"}.Matches(locked),"Locked-center 4×4 is an explicit searchable subset of the modeled AWD family");
            Check(new OwnedCarQuery {Sort=OwnedCarSort.Drivetrain}.Compare(locked,new OwnedCarEntry {Drive="AWD"})!=0,"Drivetrain sorting distinguishes locked-center 4×4 from other AWD setups");
            Check(shell.OwnedGridBuildCount==builds&&shell.OwnedRatingRunCount==probes,"Search/filter/sort gestures reuse cards and ratings without new inspection runs");
            Check(JsonUtility.ToJson(profile)==baseline&&System.IO.File.ReadAllText(ProfileStore.FilePath)==disk,"Search/filter/sort/cancel/clear preserve player assets, selected car and save file");
            Check(shell.Root.Q("ownedCarToolbar").Query<Button>().ToList().All(b=>b.tabIndex==-1),"New browsing controls preserve no Tab traversal");
        }
        void CarFilterToolbarLayout(int width)
        {
            var toolbar=shell.Root.Q("ownedCarToolbar");var field=shell.Root.Q("ownedCarSearch");var filters=shell.Root.Q("ownedCarFilters");var sort=shell.Root.Q("ownedCarSort");var count=shell.Root.Q("ownedCarCount");
            Check(!toolbar.ClassListContains("hidden")&&field.worldBound.xMax<=filters.worldBound.xMin+1&&filters.worldBound.xMax<=sort.worldBound.xMin+1&&count.worldBound.xMax<=toolbar.worldBound.xMax+1,"Search/filter/sort/count anchors fit without overlap at "+width);
        }
#endif
    }
}
