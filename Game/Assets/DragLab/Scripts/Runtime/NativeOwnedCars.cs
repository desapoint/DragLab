using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Presentation;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuShell
    {
        ScrollView ownedScroll;
        VisualElement ownedGrid;
        PlayerProfile ownedProfile;
        MechanicalCatalog ownedCatalog;
        long ownedRevision = -1, ownedStorageCommit, ownedOwnerEpoch;
        int ownedAuthoringRevision;
        string ownedSaveSlot;
        string ownedSelection;
        TorqueUnit ownedTorque;
        CancellationTokenSource ownedCancellation;

        sealed class OwnedRatingResult
        {
            internal long Context;
            internal bool IsInspection;
            internal CarInspection Inspection;
            internal BenchmarkResult Rating;
            internal CarInspection Driving;
        }
        sealed class OwnedRatingWork
        {
            internal string CarId;
            internal long Context;
            internal InspectionBuild Source;
            internal bool Inspect;
        }
        readonly Dictionary<string,OwnedRatingResult> ownedRatingCache=new Dictionary<string,OwnedRatingResult>();
        readonly LinkedList<string> ownedRatingRecency=new LinkedList<string>();
        readonly Dictionary<string,LinkedListNode<string>> ownedRatingNodes=new Dictionary<string,LinkedListNode<string>>();
        Task ownedRatings;
        ConcurrentQueue<KeyValuePair<string,OwnedRatingResult>> ownedRatingUpdates;
        readonly Dictionary<string,long> ownedPendingContexts=new Dictionary<string,long>();
        const int OwnedRatingResultsPerFrame=2;
        int ownedRatingPublicationFrame=-1;
        int ownedRatingResultsThisFrame;
        int ownedScopedRatingWorkers;
        internal bool HasPendingOwnedRating => (ownedRatings!=null&&!ownedRatings.IsCompleted)||
            Volatile.Read(ref ownedScopedRatingWorkers)>0||
            (game?.ScreenName=="Garage"&&!game.ResetRequired&&Visible&&
                InterfaceComparison.IsReplacement("Garage")&&HasQueuedOwnedRating);
        bool HasQueuedOwnedRating=>ownedRatingUpdates!=null&&!ownedRatingUpdates.IsEmpty;
        string ownedDetailId;
        Vector2 ownedReturnScroll;
        long ownedDetailRevision;
        VisualElement ownedDetails, ownedDetailContent;
        Button ownedUse;
        internal bool OwnedDetailsOpen => !dealerMode && ownedDetailId != null && game.ScreenName == "Garage" && Visible;
        sealed class OwnedDetailSections
        {
            internal PlayerProfile Profile;
            internal OwnedCar Car;
            internal OwnedInspection Inspection;
            internal BuildResolution Build;
            internal long Revision,StorageCommit,OwnerEpoch;
            internal int AuthoringRevision,NextFrame;
            internal VisualElement Dyno,Maintenance;
            internal IEnumerator<VisualElement> MaintenanceSteps;
        }
        OwnedDetailSections ownedDetailSections;
        internal bool OwnedDetailSectionsPending=>ownedDetailSections!=null&&OwnedDetailsOpen&&!ModalOpen&&disposalCarId==null&&
            !game.ResetRequired&&InterfaceComparison.IsReplacement("Garage");
        readonly List<RacingSurface> ownedSurfaces = new List<RacingSurface>();
        sealed class OwnedPreviewWork
        {
            internal VisualElement Host,Target;
            internal string Model,Family,FallbackArt,Paint;
            internal CarVisualSetup Setup;
            internal bool Detail;
        }
        readonly List<OwnedPreviewWork> ownedPreviewQueue=new List<OwnedPreviewWork>();
        OwnedPreviewWork ownedPreviewActive;
        LayeredCarView.PreviewArtLoad ownedPreviewLoad;
        int ownedPreviewFrame=-1;
        internal int OwnedGridBuildCount { get; private set; }
        internal int OwnedScopedRefillRefreshCount { get; private set; }
        internal void InvalidateOwnedGrid() => ownedRevision = -1;

        void InitializeOwnedCars()
        {
            ownedScroll = new ScrollView { name = "ownedCars", horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            ownedScroll.AddToClassList("owned-cars-scroll"); ownedScroll.AddToClassList("hidden");
            ownedGrid = new VisualElement { name = "ownedCarGrid" }; ownedGrid.AddToClassList("owned-cars-grid");
            ownedScroll.Add(ownedGrid); root.Q(className:"workspace").Add(ownedScroll);
            InitializeOwnedCarFilters();
            ownedDetails = new VisualElement { name = "ownedDetails" }; ownedDetails.AddToClassList("car-details-page"); ownedDetails.AddToClassList("hidden");
            root.Q(className:"workspace").Add(ownedDetails);
            var heading = new VisualElement(); heading.AddToClassList("car-details-heading"); ownedDetails.Add(heading);
            var back = new Button(BackToOwnedCars) { name = "ownedBack", tooltip = "Back to owned cars" }; back.AddToClassList("action-button"); back.AddToClassList("car-back-button");
            back.Add(new FilledMenuIcon("Back")); heading.Add(back); AddSurface(back,RacingSurface.Kind.SecondaryAction);
            var title = new Label { name = "ownedDetailTitle", enableRichText = false }; title.AddToClassList("car-detail-title"); heading.Add(title);
            var rename = new Button(OpenOwnedCarRename) { name = "renameOwnedCar", tooltip = "Rename car" }; rename.AddToClassList("action-button"); rename.AddToClassList("car-rename-button");
            rename.Add(new FilledMenuIcon("Pencil")); heading.Add(rename); AddSurface(rename,RacingSurface.Kind.SecondaryAction);
            AddEngineListening(heading,"ownedHearEngine",()=>InspectionBuild.Capture(game.Profile,game.Profile.cars.Single(c=>c.instanceId==ownedDetailId)),AddSurface);
            var frame = new VisualElement(); frame.AddToClassList("car-details-frame"); ownedDetails.Add(frame); AddSurface(frame,RacingSurface.Kind.Panel);
            var detailScroll = new ScrollView { name = "ownedDetailScroll", horizontalScrollerVisibility = ScrollerVisibility.Hidden }; detailScroll.AddToClassList("car-details-scroll"); frame.Add(detailScroll);
            ownedDetailContent = new VisualElement { name = "ownedCarDetails" }; ownedDetailContent.AddToClassList("car-details-content"); detailScroll.Add(ownedDetailContent);
            var actions = new VisualElement(); actions.AddToClassList("car-details-actions"); ownedDetails.Add(actions);
            var error = new Label { name = "carSelectionError" }; error.AddToClassList("car-critical"); error.AddToClassList("car-selection-error"); actions.Add(error);
            ownedUse = new Button(() => {
                if (!game.SelectNativeCar(ownedDetailId,ownedDetailRevision)) { error.text = game.NativeNotice; return; }
                BackToOwnedCars();
            }) { name = "ownedUseCar", text = "Use this car" };
            ownedUse.AddToClassList("action-button"); ownedUse.AddToClassList("primary-action"); actions.Add(ownedUse); AddSurface(ownedUse,RacingSurface.Kind.Action);
            ownedCompare=CarCompareButton(actions,"ownedCompareCar",ToggleOwnedComparison);
        }
        void RefreshOwnedCars(string route)
        {
            ownedToolbar.EnableInClassList("hidden",route!="Garage"||(dealerMode?dealerDetailId!=null:ownedDetailId!=null));
            ownedScroll.EnableInClassList("hidden", route != "Garage" || dealerMode || ownedDetailId != null);
            ownedDetails.EnableInClassList("hidden", route != "Garage" || dealerMode || ownedDetailId == null || disposalCarId != null);
            if (route != "Garage") return;
            var profile = game.Profile;
            TorqueUnit units = SharedUnitSettings.Current.torque;
            bool scopedRefill=false;
            if(game.TryTakeManualRefillPublication(out var publication))
                scopedRefill=TryRefreshPublishedRefill(publication,profile,units);
            if (!scopedRefill && (!ReferenceEquals(ownedProfile,profile) || ownedRevision != profile.revision ||
                ownedStorageCommit!=profile.storageCommit||!ReferenceEquals(ownedCatalog,profile.catalog)||
                ownedAuthoringRevision!=(profile.catalog?.AuthoringRevision??-1)||
                ownedSelection != profile.selectedOwnedVehicleId || ownedTorque != units || ownedOwnerEpoch!=ProfileStore.OwnerEpoch||
                ownedSaveSlot!=ProfileStore.SelectedSlot))
                BuildOwnedCars(profile,units);
            AdvanceOwnedDetailSections(profile);
            AdvanceOwnedPreview();
            PublishOwnedRatings(profile);
        }

        void PublishOwnedRatings(PlayerProfile profile)
        {
            bool finished=ownedRatings!=null&&ownedRatings.IsCompleted;
            if(!finished&&!HasQueuedOwnedRating)return;
            using var publicationTiming=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.RatingPublication);
            var completed=ownedRatings;
            if(finished)ownedRatings=null;
            try {
                if(finished)completed.GetAwaiter().GetResult();
                bool changed=false,comparisonChanged=false,inspectionChanged=false;
                while(TryReadOwnedRating(profile,true,out var rating,out var current)) {
                    if(!current)continue;
                    if(rating.Value.IsInspection) {
                        inspectionChanged|=PublishOwnedCardInspection(rating.Key);
                        continue;
                    }
                    var label = ownedGrid.Q<Label>("carClass:"+rating.Key);
                    var value=rating.Value?.Rating;
                    string text=value==null?"Class unavailable · PP —":"Class "+value.performanceClass+" · PP "+value.points;
                    if (label != null) label.text = text;
                    RememberOwnedRating(rating.Key,rating.Value);
                    if(ownedEntries.TryGetValue(rating.Key,out var entry)){entry.Rating=value;entry.RatingPending=false;}
                    changed=true;
                    comparisonChanged|=rating.Key==ownedDetailId||rating.Key==profile.selectedOwnedVehicleId;
                    if (ownedDetailId == rating.Key) {
                        var detail = ownedDetailContent.Q<Label>(className:"car-class");
                        if (detail != null) detail.text = text;
                    }
                }
                if(!changed&&!inspectionChanged)return;
                if(inspectionChanged&&OwnedQueryNeedsInspection())ApplyOwnedQuery();
                else if(changed)RefreshOwnedQueryAfterRating();
                else if(!dealerMode)RefreshCarQueryRatingStatus(ownedNoMatches);
                if(comparisonChanged&&ownedDetailId!=null&&comparingOwnedId==ownedDetailId) {
                    var panel=ownedDetailContent.Q<NativeStatsPanel>("ownedCarStats");
                    if(panel?.Proposed!=null&&ownedEntries.TryGetValue(ownedDetailId,out var entry))ComparisonSummary(ownedDetailContent.Q(className:"car-summary"),panel.Current.Inspection,panel.Proposed.Inspection,entry);
                }
            } catch (Exception) {
                ownedGrid.Query<Label>(className:"car-class").ForEach(label => label.text = "Class unavailable · PP —");
                foreach(var entry in ownedEntries.Values){
                    entry.RatingPending=false;
                    PublishOwnedCardInspection(entry.Id);
                }
                if(OwnedQueryNeedsInspection())ApplyOwnedQuery();
                else RefreshOwnedQueryAfterRating();
            }
        }

        bool OwnedQueryNeedsInspection()=>!dealerMode&&(savedOwnedQuery.HasInspectionFilter||savedOwnedQuery.Status!="All"||
            savedOwnedQuery.Sort>=OwnedCarSort.HP&&savedOwnedQuery.Sort<=OwnedCarSort.Condition);

        bool PublishOwnedCardInspection(string id)
        {
            if(!ownedEntries.TryGetValue(id,out var entry)||!entry.InspectionPending||
                !carInspections.TryGetValue(id,out var inspection))return false;
            var card=ownedGrid.Q("ownedCar:"+id);
            if(card==null)return false;
            entry.InspectionPending=false;
            var stats=inspection.Stats;
            var warning=card.Q<Button>("ownedWarnings:"+id);
            if(stats==null) {
                if(warning!=null)SetWarningButton(warning,UnavailableOwnedWarnings(),true);
                entry.Status="Unavailable";
                var condition=card.Q<Label>(className:"car-condition");
                if(condition!=null){
                    condition.text="Build data unavailable";
                    condition.RemoveFromClassList("car-ready");
                    condition.RemoveFromClassList("car-warning");
                    condition.AddToClassList("car-critical");
                }
                return true;
            }
            SetOwnedCardNumbers(entry,stats);
            card.Q<Label>("ownedCardHp").text=stats.peakHp.ToString("F0");
            card.Q<Label>("ownedCardTorque").text=OwnedCardTorque(stats,ownedTorque);
            card.Q<Label>("ownedCardWeight").text=OwnedCardWeight(stats);
            ownedWarningSnapshots[id]=stats.warnings.ToArray();
            if(warning!=null)SetWarningButton(warning,ownedWarningSnapshots[id],true);
            return true;
        }

        static void SetOwnedCardNumbers(OwnedCarEntry entry,CarInspection stats)
        {
            entry.Hp=stats.peakHp;
            entry.Torque=stats.peakTorque;
            entry.Weight=stats.vehicleMassKg;
            entry.Condition=stats.condition*100;
        }
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        internal bool HasPublishedRefillRatingForChecks(string id, double oil, double coolant)
        {
            if (!ownedEntries.TryGetValue(id, out var entry) || entry.RatingPending ||
                !ownedRatingCache.TryGetValue(id, out var result)) return false;
            var fluids = result.Driving?.source?.startingFluids;
            if (fluids == null || fluids.oilLitres != oil || fluids.coolantLitres != coolant) return false;

            var value = result.Rating;
            string expected = value == null ? "Class unavailable · PP —" : "Class " + value.performanceClass + " · PP " + value.points;
            return ownedGrid.Q<Label>("carClass:" + id)?.text == expected;
        }
#endif

        bool TryGetOwnedRating(string id,out OwnedRatingResult value)
        {
            if(!ownedRatingCache.TryGetValue(id,out value))return false;
            var node=ownedRatingNodes[id];ownedRatingRecency.Remove(node);ownedRatingRecency.AddLast(node);
            return true;
        }

        bool TryRefreshPublishedRefill(ManualRefillPublication publication,PlayerProfile profile,TorqueUnit units)
        {
            if(!ReferenceEquals(ownedProfile,profile)||!ReferenceEquals(publication.Profile,profile)||!ReferenceEquals(ownedCatalog,profile.catalog)||
                publication.OwnerEpoch!=ownedOwnerEpoch||publication.OwnerEpoch!=ProfileStore.OwnerEpoch||
                publication.SaveSlot!=ownedSaveSlot||publication.SaveSlot!=ProfileStore.SelectedSlot||
                publication.Revision!=profile.revision||publication.StorageCommit!=profile.storageCommit||
                publication.BeforeStorageCommit!=ownedStorageCommit||publication.AuthoringRevision!=ownedAuthoringRevision||
                publication.AuthoringRevision!=(profile.catalog?.AuthoringRevision??-1)||
                publication.SelectedOwnedVehicleId!=profile.selectedOwnedVehicleId||publication.Torque!=units||
                ownedRevision!=publication.BeforeRevision||ownedSelection!=publication.SelectedOwnedVehicleId||ownedTorque!=units)
                return false;
            var car=profile.cars.Find(item=>item!=null&&item.instanceId==publication.CarId);
            if(car==null||!RefreshPublishedOwnedCard(car,units)) return false;
            ownedRevision=publication.Revision;
            ownedStorageCommit=publication.StorageCommit;
            warningProfile=profile;
            warningRevision=profile.revision;
            OwnedScopedRefillRefreshCount++;
            ApplyOwnedQuery();
            RefreshOwnedDetails();
            return true;
        }

        bool RefreshPublishedOwnedCard(OwnedCar car,TorqueUnit units)
        {
            string id = car.instanceId;
            var card = ownedGrid.Q("ownedCar:" + id);
            if (card == null || !ownedEntries.TryGetValue(id, out var entry)) return false;
            var hp = card.Q<Label>("ownedCardHp");
            var torque = card.Q<Label>("ownedCardTorque");
            var weight = card.Q<Label>("ownedCardWeight");
            var rating = card.Q<Label>("carClass:" + id);
            var warning = card.Q<Button>("ownedWarnings:" + id);
            if (hp == null || torque == null || weight == null || rating == null || warning == null) return false;

            OwnedInspection inspection;
            try {
                using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.CardInspection))
                    inspection = InspectOwned(car);
                if (inspection == null) return false;
            } catch (Exception) { return false; }

            var stats = inspection.Stats;
            SetOwnedCardNumbers(entry,stats);
            entry.InspectionPending = false;
            hp.text = stats.peakHp.ToString("F0");
            torque.text = OwnedCardTorque(stats, units);
            weight.text = OwnedCardWeight(stats);
            ownedWarningSnapshots[id] = stats.warnings.ToArray();
            SetWarningButton(warning, ownedWarningSnapshots[id], true);
            entry.Rating = null;
            entry.RatingPending = true;
            rating.text = "Class …";
            ownedPendingContexts[id] = inspection.Generation;
            QueueScopedOwnedRating(id, inspection.Generation, inspection.Stats.source);
            return true;
        }

        void QueueScopedOwnedRating(string id, long generation, InspectionBuild source)
        {
            var updates = ownedRatingUpdates ??= new ConcurrentQueue<KeyValuePair<string, OwnedRatingResult>>();
            Interlocked.Increment(ref ownedScopedRatingWorkers);
            Task.Run(() => {
                try {
                    updates.Enqueue(new KeyValuePair<string, OwnedRatingResult>(id, CalculateOwnedRating(generation, source)));
                } finally {
                    Interlocked.Decrement(ref ownedScopedRatingWorkers);
                }
            });
        }

        static OwnedRatingResult CalculateOwnedRating(long generation, InspectionBuild source)
        {
            var result = new OwnedRatingResult { Context = generation };
            try {
                var stats = CarInspection.Calculate(source);
                result.Driving = stats;
                if (stats.completed) result.Rating = Benchmark.Rating(stats.elapsed, stats.trapMps * 3.6);
            } catch (Exception) { }
            return result;
        }
        void RememberOwnedRating(string id,OwnedRatingResult value)
        {
            if (value?.Driving == null) return;
            if(ownedRatingNodes.TryGetValue(id,out var node))ownedRatingRecency.Remove(node);
            else {
                if(ownedRatingCache.Count>=128){
                    var oldest=ownedRatingRecency.First.Value;
                    ownedRatingRecency.RemoveFirst();ownedRatingNodes.Remove(oldest);ownedRatingCache.Remove(oldest);
                }
            }
            ownedRatingNodes[id]=ownedRatingRecency.AddLast(id);
            ownedRatingCache[id]=value;
        }
        bool TakeCurrentOwnedRating(PlayerProfile owner,string id,OwnedRatingResult result,bool invalidateOnStale)
        {
            if(result==null||!ownedPendingContexts.TryGetValue(id,out var pending)||pending!=result.Context)return false;
            var car=owner.cars.Find(item=>item.instanceId==id);
            if(car!=null&&inspectionOwnerEpoch==ProfileStore.OwnerEpoch&&
                carInspections.TryGetValue(id,out var inspection)&&inspection.Generation==pending)
            {
                try {
                    if(inspection.Matches(owner.catalog,ConcreteInstalledBuildInput.Capture(owner,car))){
                        if(result.IsInspection) {
                            if(inspection.Stats==null) {
                                inspection.Stats=result.Inspection;
                                inspection.StatsUnavailable=result.Inspection==null;
                            }
                        }
                        else ownedPendingContexts.Remove(id);
                        return true;
                    }
                } catch(Exception) { }
            }
            // A same-revision edit can happen while a worker is running. Retire
            // its result and let the roster queue the now-current inspection.
            ownedPendingContexts.Remove(id);
            if(invalidateOnStale)InvalidateOwnedGrid();
            return false;
        }

        void HarvestOwnedRatingUpdates(PlayerProfile owner,bool publishInspections=false)
        {
            if(!HasQueuedOwnedRating)return;
            using var timing=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.RatingPublication);
            // Both harvests already run inside a roster rebuild that inspects current inputs.
            while(TryReadOwnedRating(owner,false,out var update,out var current)) {
                if(!current)continue;
                if(update.Value.IsInspection){if(publishInspections)PublishOwnedCardInspection(update.Key);}
                else RememberOwnedRating(update.Key,update.Value);
            }
        }

        bool TryReadOwnedRating(PlayerProfile owner,bool invalidateOnStale,
            out KeyValuePair<string,OwnedRatingResult> update,out bool current)
        {
            update=default;
            current=false;
            int frame=Time.frameCount;
            if(ownedRatingPublicationFrame!=frame) {
                ownedRatingPublicationFrame=frame;
                ownedRatingResultsThisFrame=0;
            }
            if(ownedRatingResultsThisFrame>=OwnedRatingResultsPerFrame||ownedRatingUpdates==null||
                !ownedRatingUpdates.TryDequeue(out update))return false;
            ownedRatingResultsThisFrame++;
            current=TakeCurrentOwnedRating(owner,update.Key,update.Value,invalidateOnStale);
            FramePacingProbe.ObserveOwnedRatingResult(current);
            return true;
        }

        void BuildOwnedCars(PlayerProfile profile,TorqueUnit units)
        {
            using var gridBuildPhase = FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.GridBuild);
            var previousRatings=ownedRatings;
            SynchronizeOwnedInspectionEpoch();
            HarvestOwnedRatingUpdates(profile);
            var owners=new HashSet<string>(profile.cars.Select(car=>car.instanceId));
            foreach(var id in carInspections.Keys.Where(id=>!owners.Contains(id)).ToArray())carInspections.Remove(id);
            foreach(var id in ownedRatingCache.Keys.Where(id=>!owners.Contains(id)).ToArray())
            {
                ownedRatingRecency.Remove(ownedRatingNodes[id]);
                ownedRatingNodes.Remove(id);ownedRatingCache.Remove(id);
            }
            foreach (var surface in ownedSurfaces) surfaces.Remove(surface);
            ownedSurfaces.Clear();
            ownedPreviewQueue.Clear();
            Vector2 scroll = ownedScroll.scrollOffset; ownedGrid.Clear();ownedEntries.Clear();
            ownedProfile = profile; ownedRevision = profile.revision; ownedSelection = profile.selectedOwnedVehicleId; ownedTorque = units;
            ownedCatalog = profile.catalog;
            ownedStorageCommit = profile.storageCommit;
            ownedAuthoringRevision = ownedCatalog?.AuthoringRevision ?? -1;
            ownedOwnerEpoch = ProfileStore.OwnerEpoch;
            ownedSaveSlot = ProfileStore.SelectedSlot;
            OwnedGridBuildCount++;ownedWarningSnapshots.Clear();warningProfile=profile;warningRevision=profile.revision;
            var probes = new List<OwnedRatingWork>();
            foreach (var car in profile.cars) {
                string id = car.instanceId;
                var entry=new OwnedCarEntry {Id=id,Order=ownedEntries.Count,Name=VehicleCollection.DisplayName(profile.catalog,car),Model=profile.catalog.Spec(car.vehicleId).displayName,Drive=profile.catalog.Spec(car.vehicleId).drive.ToString(),Type=BodyName(profile.catalog.Spec(car.vehicleId).bodyType),Status="Unavailable",RatingPending=true};ownedEntries.Add(id,entry);
                var card = new Button(() => OpenOwnedCar(id)) { name = "ownedCar:"+id, tooltip = VehicleCollection.DisplayName(profile.catalog,car)+" · "+id };
                card.AddToClassList("owned-car-card"); card.AddToClassList("clickable-panel"); ownedGrid.Add(card);
                AddSurface(card,RacingSurface.Kind.Panel); ownedSurfaces.Add(surfaces[surfaces.Count-1]);
                var heading = new VisualElement(); heading.AddToClassList("car-card-heading"); card.Add(heading);
                var title = new Label(VehicleCollection.DisplayName(profile.catalog,car)) { enableRichText = false }; title.AddToClassList("car-card-title"); heading.Add(title);
                if (car.instanceId == profile.SelectedCar?.instanceId) { var current = new Label("CURRENT"); current.AddToClassList("car-current"); heading.Add(current); }
                var identity = new Label("#"+car.instanceId.Substring(Math.Max(0,car.instanceId.Length-6))); identity.AddToClassList("car-identity"); card.Add(identity);
                var body = new VisualElement(); body.AddToClassList("car-card-body"); card.Add(body);
                var visual = new VisualElement(); visual.AddToClassList("car-visual"); body.Add(visual);
                var info = new VisualElement { name = "carSummary" }; info.AddToClassList("car-summary"); body.Add(info);
                try {
                    BuildResolution build;
                    OwnedInspection inspected;
                    int failed=0,worn=0;
                    // Resolve, snapshot, and count from the same ordered fitted bindings.
                    // The borrowed part handles never leave this synchronous scope.
                    InstalledPartLookup lookup;
                    using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.BuildResolve))
                        lookup=InstalledPartLookup.Capture(profile.parts,car.installed.slots);
                    using (lookup) {
                        using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.BuildResolve))
                            build=MechanicsOwnership.Resolve(car,profile.catalog,lookup);
                        using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.CardInspection))
                            inspected=InspectOwned(car,includeChassis:true,installed:lookup,deferStats:id!=ownedSelection);
                        if(inspected!=null)
                            CountOwnedServiceParts(profile.catalog,lookup,out failed,out worn);
                    }
                    QueueOwnedPreview(card,visual,build,car.paintHex,false);
                    if(inspected==null||inspected.StatsUnavailable)throw new InvalidOperationException("Inspection unavailable.");
                    var stats=inspected.Stats;
                    if(stats!=null) {
                        ownedWarningSnapshots[id]=stats.warnings.ToArray();
                        SetOwnedCardNumbers(entry,stats);
                    } else entry.InspectionPending=true;
                    entry.Drive=build.spec.drive.ToString();entry.Type=BodyName(build.spec.bodyType);entry.Gearbox=OwnedCarEntry.GearboxName(TransmissionDynamics.Configuration(build.spec,build.tune));entry.Induction=InductionName(new InductionProfile(build.spec,build.tune).type);entry.LockedCenter=build.spec.drive==DriveType.AWD&&AxleDriveDynamics.Configuration(build.spec,build.tune).mode==AwdMode.LockedCenter;
                    var values = new VisualElement(); values.AddToClassList("car-card-stats"); info.Add(values);
                    CarFact(values,"HP",stats==null?"—":stats.peakHp.ToString("F0")).name = "ownedCardHp";
                    CarFact(values,"Torque",stats==null?"—":OwnedCardTorque(stats,units)).name = "ownedCardTorque";
                    CarFact(values,"Weight",stats==null?"—":OwnedCardWeight(stats)).name = "ownedCardWeight";
                    long generation=inspected.Generation;
                    bool reusedRating=TryGetOwnedRating(car.instanceId,out var prior)&&prior.Context==generation;
                    if(reusedRating){entry.Rating=prior.Rating;entry.RatingPending=false;}
                    string ratingText=reusedRating?(prior.Rating==null?"Class unavailable · PP —":"Class "+prior.Rating.performanceClass+" · PP "+prior.Rating.points):"Class …";
                    var rating = new Label(ratingText) { name = "carClass:"+car.instanceId }; rating.AddToClassList("car-class"); info.Add(rating);
                    bool reserved = !string.IsNullOrEmpty(car.garageJobId) || car.engineRebuild != null;
                    string status = reserved ? "Reserved" : !build.Drivable ? "Unavailable" : car.fuel.litres <= 0 ? "No fuel" : failed > 0 || worn > 0 || build.warnings.Count > 0 ? "Needs service" : "Ready";
                    entry.Status=status;
                    var condition = new Label(status+(failed>0?" · "+failed+" failed":"")+(worn>0?" · "+worn+" worn":""));
                    condition.AddToClassList("car-condition"); condition.AddToClassList(failed>0 || !build.Drivable ? "car-critical" : status=="Ready"?"car-ready":"car-warning"); info.Add(condition);
                    var fuel = new Label(entry.DriveLabel+" · "+entry.Type+" · "+car.fuel.litres.ToString("F1")+" / "+build.spec.fuel.capacityLitres.ToString("F0")+" L"); fuel.AddToClassList("car-identity"); info.Add(fuel);
                    if (!build.Drivable || build.warnings.Count > 0) {
                        var reason = new Label(string.IsNullOrEmpty(car.engineAssemblyId)?"No engine attached":build.errors.Concat(build.warnings).FirstOrDefault()); reason.AddToClassList("car-reason"); info.Add(reason);
                    }
                    if(!reusedRating||stats==null)probes.Add(new OwnedRatingWork{
                        CarId=id,Context=generation,Source=inspected.CurrentSource(),Inspect=stats==null
                    });
                } catch (Exception) {
                    entry.RatingPending=false;
                    entry.InspectionPending=false;
                    var unavailable = new Label("Build data unavailable"); unavailable.AddToClassList("car-critical"); info.Add(unavailable);
                }
                var warnings=entry.InspectionPending?Array.Empty<SetupWarning>():CurrentOwnedWarnings(car);
                var warningButton=WarningButton(heading,"ownedWarnings:"+id,warnings,()=>OpenOwnedWarnings(id),(element,kind)=>{AddSurface(element,kind);ownedSurfaces.Add(element.Q<RacingSurface>());},true);
                if(entry.InspectionPending){
                    warningButton.RemoveFromClassList("warning-clear");
                    warningButton.AddToClassList("warning-pending");
                    warningButton.tooltip="Checking warnings…";
                }
                card.Query<VisualElement>().ForEach(element => { if (element != card) element.pickingMode = PickingMode.Ignore; });
                warningButton.pickingMode=PickingMode.Position;
            }
            if (profile.cars.Count == 0) { var empty = new Label("No owned cars"); empty.AddToClassList("car-empty"); ownedGrid.Add(empty); }
            if(profile.cars.Count==0){var recovery=new Button(()=>game.OpenRecovery()){name="emptyGarageRecovery",text="Recovery work"};recovery.AddToClassList("action-button");ownedGrid.Add(recovery);AddSurface(recovery,RacingSurface.Kind.SecondaryAction);ownedSurfaces.Add(recovery.Q<RacingSurface>());}
            // Rating work can finish while cards are being constructed.
            HarvestOwnedRatingUpdates(profile,publishInspections:true);
            for(int i=probes.Count-1;i>=0;i--){
                var probe=probes[i];
                if(!TryGetOwnedRating(probe.CarId,out var result)||result.Context!=probe.Context)continue;
                if(ownedEntries.TryGetValue(probe.CarId,out var entry)){
                    if(entry.InspectionPending)continue;
                    entry.Rating=result.Rating;entry.RatingPending=false;
                }
                var label=ownedGrid.Q<Label>("carClass:"+probe.CarId);
                if(label!=null)label.text=result.Rating==null?"Class unavailable · PP —":
                    "Class "+result.Rating.performanceClass+" · PP "+result.Rating.points;
                probes.RemoveAt(i);
            }
            ApplyOwnedQuery();ownedScroll.scrollOffset = scroll; RefreshOwnedDetails(); ExcludeTabTraversal();
            // Rebuilding for unit/selection/cosmetic changes must not cancel an
            // identical in-flight physics batch and immediately schedule it again.
            bool hasUnpublishedWork=(previousRatings!=null&&!previousRatings.IsCompleted)||
                Volatile.Read(ref ownedScopedRatingWorkers)>0||HasQueuedOwnedRating;
            if(hasUnpublishedWork&&(ownedCancellation==null||!ownedCancellation.IsCancellationRequested)
                &&probes.Count==ownedPendingContexts.Count
                &&probes.All(p=>ownedPendingContexts.TryGetValue(p.CarId,out var prior)&&prior==p.Context))
                return;
            ownedCancellation?.Cancel();ownedCancellation?.Dispose();
            ownedCancellation=null;ownedRatings=null;ownedRatingUpdates=null;ownedPendingContexts.Clear();
            if(probes.Count==0)return;
            ownedCancellation=new CancellationTokenSource();var token=ownedCancellation.Token;
            var updates=new ConcurrentQueue<KeyValuePair<string,OwnedRatingResult>>();ownedRatingUpdates=updates;
            foreach(var probe in probes)ownedPendingContexts[probe.CarId]=probe.Context;
            var culture=CultureInfo.ReadOnly((CultureInfo)CultureInfo.CurrentCulture.Clone());
            OwnedRatingRunCount++;
            ownedRatings=Task.Run(()=> {
                CultureInfo.CurrentCulture=culture;
                // Publish the quick, exact summaries before starting the longer
                // quarter-mile probes. The worker owns no live save or UI objects.
                var steady=new NativeSteadyOutputCache();
                foreach(var probe in probes) {
                    if(token.IsCancellationRequested)return;
                    if(!probe.Inspect)continue;
                    var result=new OwnedRatingResult{Context=probe.Context,IsInspection=true};
                    try {
                        var prepared=CarInspection.PrepareCar(probe.Source);
                        result.Inspection=CarInspection.CalculatePrepared(probe.Source,prepared,false,steady.For(prepared.induction));
                    } catch(Exception) { }
                    updates.Enqueue(new KeyValuePair<string,OwnedRatingResult>(probe.CarId,result));
                }
                foreach(var probe in probes) {
                    if(token.IsCancellationRequested)return;
                    var result=CalculateOwnedRating(probe.Context,probe.Source);
                    updates.Enqueue(new KeyValuePair<string,OwnedRatingResult>(probe.CarId,result));
                }
            });
        }

        static void CountOwnedServiceParts(MechanicalCatalog catalog,InstalledPartLookup installed,out int failed,out int worn)
        {
            failed=0;
            worn=0;
            for(int i=0;i<installed.Count;i++) {
                var part=installed.EntryAt(i).Part;
                if(part==null)continue;
                var category=catalog.Find(part.definitionId).category;
                var condition=part.condition;
                if(category==PartCategory.Tires) {
                    failed+=condition.tires.Count(t=>t.failed||t.health<=0||t.consumedLife>=1);
                    worn+=condition.tires.Count(t=>!t.failed&&t.health>0&&t.consumedLife<1&&(t.health<=.5f||t.consumedLife>=.5));
                    continue;
                }
                if(condition.failed||condition.health<=0)failed++;
                if(PartSemantics.Wears(category)&&!condition.failed&&condition.health>0&&
                    (condition.health<=.5f||condition.deposits>=.05||condition.leakSeverity>=.01||
                     condition.adjustmentError>=.05||EngineElements.NeedsService(condition)))worn++;
            }
        }

        void OpenOwnedCar(string id)
        {
            if (ModalOpen || dealerMode || game.ScreenName != "Garage") return;
            if (!game.Profile.cars.Exists(car => car.instanceId == id)) return;
            ownedReturnScroll = ownedScroll.scrollOffset;
            ownedDetailId = id;
            BuildOwnedDetails(true); Refresh();
        }
        void OpenOwnedCarRename()
        {
            if (ModalOpen || !OwnedDetailsOpen) return;
            string id = ownedDetailId;
            var car = game.Profile.cars.Find(item => item.instanceId == id);
            if (car == null) return;
            long revision = game.Profile.revision;
            var input = new TextField { name = "ownedCarName", maxLength = VehicleCollection.NameLimit, value = car.customName ?? "", tooltip = "Blank restores the model name" };
            input.AddToClassList("setting-text");
            var error = new Label { name = "renameCarError", enableRichText = false }; error.AddToClassList("car-critical");
            OpenDialog("Rename car", null, new[] {
                new DialogAction("Cancel",CloseDialog),
                new DialogAction("Save",() => {
                    if (!game.RenameNativeCar(id,revision,input.value)) { error.text = game.NativeNotice; return; }
                    CloseDialog(); Refresh();
                },true)
            }, populate:content => {
                content.Add(input);
                var fallback = new Label("Blank: "+game.Profile.catalog.Spec(car.vehicleId).displayName) { name = "renameCarFallback", enableRichText = false };
                fallback.AddToClassList("car-name-fallback"); content.Add(fallback); content.Add(error);
            });
            var save = root.Q<Button>("dialogSave");
            void UpdateRename() {
                try { string name = VehicleCollection.NormalizeName(input.value); error.text = ""; save.SetEnabled(name != (car.customName ?? "")); }
                catch (InvalidOperationException invalid) { error.text = invalid.Message; save.SetEnabled(false); }
            }
            input.RegisterValueChangedCallback(_ => UpdateRename()); UpdateRename();
            input.Focus(); ExcludeTabTraversal();
        }
        void BackToOwnedCars()
        {
            comparingOwnedId=null;
            ownedDetailId = null; ClearOwnedDetailContent();
            root.Q<Label>("carSelectionError").text = "";
            Refresh();
            ownedScroll.schedule.Execute(() => ownedScroll.scrollOffset = ownedReturnScroll);
        }
        void RefreshOwnedDetails() => BuildOwnedDetails(false);

        void BuildOwnedDetails(bool deferSections)
        {
            if (ownedDetailId == null) return;
            using var detailBuildPhase = FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailBuild);
            var profile = game.Profile;
            var car = profile.cars.Find(item => item.instanceId == ownedDetailId);
            var card = ownedGrid.Q("ownedCar:"+ownedDetailId);
            if (car == null || card == null) { ownedDetailId = null; ClearOwnedDetailContent(); ownedDetails.AddToClassList("hidden"); if(game.ScreenName=="Garage"&&!dealerMode)ownedScroll.RemoveFromClassList("hidden"); return; }
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailHeader))
            {
                ownedDetailRevision = profile.revision;
                root.Q<Label>("ownedDetailTitle").text = VehicleCollection.DisplayName(profile.catalog,car);
                root.Q<Label>("carSelectionError").text = "";
                ClearOwnedDetailContent(); ownedDetailContent.tooltip = car.instanceId;
                var identity = new Label("#"+car.instanceId.Substring(Math.Max(0,car.instanceId.Length-6))); identity.AddToClassList("car-identity"); ownedDetailContent.Add(identity);
            }
            bool current=car.instanceId==profile.selectedOwnedVehicleId;
            var selectedCar=profile.SelectedCar;
            CarInspection selected;
            OwnedInspection viewedInspection;
            bool comparing;
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailInspection))
            {
                var selectedInspection=InspectOwned(selectedCar);
                selected=selectedInspection?.Stats;
                viewedInspection=ReferenceEquals(car,selectedCar)?selectedInspection:null;
                comparing=!current&&comparingOwnedId==ownedDetailId&&selected!=null&&(viewedInspection??=InspectOwned(car))!=null;
                ownedCompare.EnableInClassList("hidden",current);ownedCompare.SetEnabled(!current&&selected!=null&&(viewedInspection??=InspectOwned(car))!=null);ownedCompare.EnableInClassList("selected",comparing);
                ownedCompare.tooltip=ownedCompare.enabledSelf?"Compare with the selected car":"Comparison unavailable: engine or build data missing";
            }
            if(comparing)ComparisonHeading(ownedDetailContent,VehicleCollection.DisplayName(profile.catalog,car));
            var body = new VisualElement { name = "ownedDetailsTopRow" }; body.AddToClassList("car-card-body"); body.AddToClassList("car-details-top"); ownedDetailContent.Add(body);
            var visual = new VisualElement(); visual.AddToClassList("car-visual"); body.Add(visual);
            BuildResolution detailBuild;
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.BuildResolve))
                detailBuild = MechanicsOwnership.Resolve(profile,car,profile.catalog);
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailSummary))
            {
                QueueOwnedPreview(body,visual,detailBuild,car.paintHex,true);
                // An actionable card may have been opened before its worker result.
                // Build the requested car's exact summary before copying the detail header.
                if(ownedEntries.TryGetValue(car.instanceId,out var rosterEntry)&&rosterEntry.InspectionPending&&
                    InspectOwned(car,includeChassis:true)!=null&&PublishOwnedCardInspection(car.instanceId)) {
                    if(OwnedQueryNeedsInspection())ApplyOwnedQuery();
                    else RefreshCarQueryRatingStatus(ownedNoMatches);
                }
                body.Add(CopyCarSummary(card.Q("carSummary")));
                if(comparing)ComparisonSummary(body.Q(className:"car-summary"),selected,viewedInspection.Stats,ownedEntries[car.instanceId]);
            }
            VisualElement pendingDyno=null;
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailStatsAndDyno)) {
                if(deferSections&&!comparing&&!string.IsNullOrEmpty(car.engineAssemblyId)) {
                    pendingDyno=OwnedDetailLoading("ownedDynoPending","car-dyno","Calculating dyno…");
                    body.Add(pendingDyno);
                }
                else body.Add(OwnedCarDyno(car,ref viewedInspection,comparing?selected:null));
                BuildOwnedStats(body,car,(viewedInspection??=InspectOwned(car))?.Stats,comparing?selected:null);
            }
            VisualElement secondaryActions;
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailControls))
            {
                var summary=body.Q(className:"car-summary");
                var primaryActions=new VisualElement{name="ownedPrimaryActions"};primaryActions.AddToClassList("car-detail-actions");summary.Add(primaryActions);primaryActions.Add(summary.Q<Button>("ownedStatsToggle"));
                var fitted=new Button(()=>OpenFittedParts(car.installed.slots.Select(slot=>profile.parts.Single(part=>part.instanceId==slot.partInstanceId)),profile.catalog)){name="ownedFittedParts",text="Fitted parts",tabIndex=-1,focusable=false};
                fitted.AddToClassList("action-button");fitted.AddToClassList("car-stats-button");fitted.AddToClassList("fitted-parts-button");fitted.AddToClassList("car-detail-action-last");fitted.Add(new FilledMenuIcon("Build"));primaryActions.Add(fitted);DecorateOwnedStats(fitted,RacingSurface.Kind.SecondaryAction);
                secondaryActions=new VisualElement{name="ownedSecondaryActions"};secondaryActions.AddToClassList("car-detail-actions");summary.Add(secondaryActions);
                WarningButton(secondaryActions,"ownedDetailWarnings",CurrentOwnedWarnings(car),()=>OpenOwnedWarnings(car.instanceId),DecorateOwnedStats);
            }
            if(deferSections&&!comparing) {
                var pendingMaintenance=OwnedDetailLoading("ownedMaintenancePending","car-maintenance","Loading maintenance…");
                ownedDetailContent.Add(pendingMaintenance);
                ownedDetailSections=new OwnedDetailSections {
                    Profile=profile,Car=car,Inspection=viewedInspection??InspectOwned(car,includeChassis:true),Build=detailBuild,
                    Revision=profile.revision,StorageCommit=profile.storageCommit,
                    OwnerEpoch=ProfileStore.OwnerEpoch,AuthoringRevision=profile.catalog.AuthoringRevision,
                    NextFrame=Time.frameCount+1,Dyno=pendingDyno,Maintenance=pendingMaintenance
                };
            }
            else BuildOwnedMaintenance(car,detailBuild);
            using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailControls))
            {
                if(car.usedHistory.Count>0){var history=new Button(()=>OpenDialog("Previous history",string.Join("\n",car.usedHistory),new[]{new DialogAction("Close",CloseDialog)})){name="ownedHistory",text="History",tabIndex=-1,focusable=false};history.AddToClassList("action-button");history.AddToClassList("car-stats-button");history.AddToClassList("car-detail-action-last");history.Add(new FilledMenuIcon("Data"));secondaryActions.Add(history);DecorateOwnedStats(history,RacingSurface.Kind.SecondaryAction);}
                ownedUse.SetEnabled(!current); ownedUse.tooltip = current ? "Already the current car" : "Use this owned car";
                ExcludeTabTraversal(ownedDetailContent);
            }
        }

        static VisualElement OwnedDetailLoading(string id,string style,string text)
        {
            var target=new VisualElement {name=id,pickingMode=PickingMode.Ignore};
            target.AddToClassList(style);
            target.Add(new Label(text) {pickingMode=PickingMode.Ignore});
            return target;
        }

        void AdvanceOwnedDetailSections(PlayerProfile profile)
        {
            var work=ownedDetailSections;
            if(!OwnedDetailSectionsPending||Time.frameCount<work.NextFrame)return;
            using var phase=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailPublication);
            if(!ReferenceEquals(work.Profile,profile)||work.Revision!=profile.revision||
                work.StorageCommit!=profile.storageCommit||work.OwnerEpoch!=ProfileStore.OwnerEpoch||
                work.AuthoringRevision!=profile.catalog.AuthoringRevision||
                work.Car.instanceId!=ownedDetailId||
                !ReferenceEquals(work.Car,profile.cars.Find(car=>car.instanceId==ownedDetailId))||
                work.Maintenance.parent!=ownedDetailContent||(work.Dyno!=null&&work.Dyno.parent==null)) {
                InvalidateOwnedGrid();
                return;
            }
            var inspection=InspectOwned(work.Car,includeChassis:true);
            if(!ReferenceEquals(work.Inspection,inspection)) {
                // The heading and actions still describe the opening inspection.
                // Let the roster rebuild publish a single fresh view.
                InvalidateOwnedGrid();
                return;
            }
            if(work.Dyno!=null) {
                using var dynoTiming=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.DetailStatsAndDyno);
                var parent=work.Dyno.parent;
                int index=parent.IndexOf(work.Dyno);
                var dyno=OwnedCarDyno(work.Car,ref inspection);
                work.Dyno.RemoveFromHierarchy();
                parent.Insert(index,dyno);
                ExcludeTabTraversal(dyno);
                work.Dyno=null;
                work.NextFrame=Time.frameCount+1;
                return;
            }
            if(inspection==null) {
                CancelOwnedDetailSections();
                BuildResolution build;
                using (FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.BuildResolve))
                    build=MechanicsOwnership.Resolve(profile,work.Car,profile.catalog);
                BuildOwnedMaintenance(work.Car,build,work.Maintenance);
                ExcludeTabTraversal(work.Maintenance);
                return;
            }
            work.MaintenanceSteps??=OwnedMaintenanceSteps(work.Car,work.Build,work.Maintenance).GetEnumerator();
            using var maintenanceTiming=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.Maintenance);
            if(work.MaintenanceSteps.MoveNext()) {
                if(ReferenceEquals(work.MaintenanceSteps.Current,work.Maintenance))
                    ExcludeTabTraversal(work.Maintenance);
                work.NextFrame=Time.frameCount+1;
            }
            else CancelOwnedDetailSections();
        }

        void CancelOwnedDetailSections()
        {
            ownedDetailSections?.MaintenanceSteps?.Dispose();
            ownedDetailSections=null;
        }
        static VisualElement CopyCarSummary(VisualElement original)
        {
            VisualElement copy = original is Label label ? new Label(label.text) : new VisualElement();
            foreach (string className in original.GetClasses()) copy.AddToClassList(className);
            foreach (var child in original.Children()) copy.Add(CopyCarSummary(child));
            copy.pickingMode = PickingMode.Ignore;
            return copy;
        }
        static string OwnedCardTorque(CarInspection stats, TorqueUnit units) =>
            DisplayUnits.Torque(stats.peakTorque, units).ToString("F0") + " " + DisplayUnits.TorqueLabel(units);
        static string OwnedCardWeight(CarInspection stats) => stats.vehicleMassKg.ToString("F0") + " kg";

        static Label CarFact(VisualElement parent,string caption,string value)
        {
            var row = new VisualElement(); row.AddToClassList("car-fact"); parent.Add(row);
            var label = new Label(caption); label.AddToClassList("car-fact-label"); row.Add(label);
            var number = new Label(value); number.AddToClassList("car-fact-value"); row.Add(number);
            return number;
        }
        void QueueOwnedPreview(VisualElement host,VisualElement visual,BuildResolution build,string paint,bool detail)
        {
            var preview=CreateCarPreview();
            visual.Add(preview);
            ownedPreviewQueue.Add(new OwnedPreviewWork
            {
                Host=host,Target=preview,Model=build.spec.id,Family=build.spec.modelFamily,FallbackArt=build.spec.artId,
                Paint=paint,Setup=CarVisualSetup.Capture(build.spec,build.tune),Detail=detail
            });
        }

        void CancelOwnedDetailPreviews()=>ownedPreviewQueue.RemoveAll(work=>work.Detail);

        bool OwnedPreviewCurrent(OwnedPreviewWork work) =>
            work.Target.panel!=null && (work.Detail?ownedDetailContent:ownedGrid).Contains(work.Host);

        bool OwnedPreviewVisible(OwnedPreviewWork work,bool detail,Rect viewport) =>
            work.Detail==detail && OwnedPreviewCurrent(work) &&
            (detail || !work.Host.ClassListContains("hidden") && viewport.width>0 && viewport.height>0 &&
                viewport.Overlaps(work.Host.worldBound));

        // Keep speculative market work out of frames with pending foreground Garage content.
        internal bool OwnedPresentationBusy => OwnedDetailSectionsPending || HasPendingVisibleOwnedPreview;

        bool HasPendingVisibleOwnedPreview
        {
            get
            {
                if(!Visible || game.ScreenName!="Garage" || !InterfaceComparison.IsReplacement("Garage") ||
                    dealerMode || disposalCarId!=null)return false;
                if(ownedPreviewActive==null&&ownedPreviewQueue.Count==0)return false;
                bool detail=OwnedDetailsOpen;
                var viewport=ownedScroll.contentViewport.worldBound;
                if(ownedPreviewActive!=null&&OwnedPreviewVisible(ownedPreviewActive,detail,viewport))return true;
                foreach(var work in ownedPreviewQueue)
                    if(OwnedPreviewVisible(work,detail,viewport))return true;
                return false;
            }
        }

        internal bool IsOwnedPreviewLoadingForChecks(VisualElement target) => ReferenceEquals(ownedPreviewActive?.Target,target);

        void AdvanceOwnedPreview()
        {
            if(dealerMode || disposalCarId!=null || ownedPreviewFrame==Time.frameCount ||
                ownedPreviewActive==null&&ownedPreviewQueue.Count==0)return;
            ownedPreviewFrame=Time.frameCount;
            try
            {
                bool detail=OwnedDetailsOpen;
                var viewport=ownedScroll.contentViewport.worldBound;
                if(ownedPreviewActive!=null)
                {
                    using var timing=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.Preview);
                    var work=ownedPreviewActive;
                    bool visible=OwnedPreviewVisible(work,detail,viewport);
                    if(!ownedPreviewLoad.Ready(visible))return;
                    if(visible)
                        FillCarPreview(work.Target,view=>ownedPreviewLoad.Build(view,work.Setup,PreviewPaint(work.Paint)));
                    else if(OwnedPreviewCurrent(work))ownedPreviewQueue.Add(work);
                    ownedPreviewActive=null;ownedPreviewLoad=null;
                    return;
                }

                int index=ownedPreviewQueue.FindIndex(work=>OwnedPreviewVisible(work,detail,viewport));
                if(index<0)return;
                using var requestTiming=FramePacingProbe.MeasureOwnedPhase(FramePacingProbe.OwnedPhase.Preview);
                ownedPreviewActive=ownedPreviewQueue[index];ownedPreviewQueue.RemoveAt(index);
                var next=ownedPreviewActive;
                ownedPreviewLoad=new LayeredCarView.PreviewArtLoad(VehicleArt.Resolve(next.Model,next.Family,next.FallbackArt));
            }
            catch(Exception error)
            {
                if(ownedPreviewActive!=null && OwnedPreviewCurrent(ownedPreviewActive))
                    ownedPreviewActive.Target.tooltip=error.Message;
                ownedPreviewActive=null;ownedPreviewLoad=null;
            }
        }

        static VisualElement CreateCarPreview()
        {
            var preview = new VisualElement { name = "carPreview", pickingMode = PickingMode.Ignore }; preview.AddToClassList("car-preview");
            return preview;
        }

        static Color PreviewPaint(string paintHex)=>ColorUtility.TryParseHtmlString(paintHex,out var paint)?paint:Color.white;

        static VisualElement CarPreview(BuildResolution build,string paintHex)
        {
            var preview=CreateCarPreview();
            FillCarPreview(preview,view=>{view.Build(build.spec,PreviewPaint(paintHex),0,false);view.ApplySetup(build.spec,build.tune);});
            return preview;
        }

        static void FillCarPreview(VisualElement preview,Action<LayeredCarView> populate)
        {
            var stage = new GameObject("Owned car preview source") { hideFlags = HideFlags.HideAndDontSave };
            stage.transform.position = new Vector3(-10000,-10000,0);
            try {
                var view = stage.AddComponent<LayeredCarView>();
                populate(view);
                var layers = stage.GetComponentsInChildren<SpriteRenderer>().Where(layer => layer.enabled && layer.sprite != null).OrderBy(layer => layer.sortingOrder).ToArray();
                if (layers.Length == 0) return;
                Bounds bounds = layers[0].bounds; foreach (var layer in layers) bounds.Encapsulate(layer.bounds);
                foreach (var layer in layers) {
                    var center=layer.transform.TransformPoint(layer.sprite.bounds.center);var size=Vector3.Scale(layer.sprite.bounds.size,layer.transform.lossyScale);
                    var image = new Image { sprite = layer.sprite, tintColor = layer.color, scaleMode = ScaleMode.StretchToFill, pickingMode = PickingMode.Ignore, tabIndex = -1 };
                    image.style.position = Position.Absolute;
                    image.style.left = Length.Percent((center.x-size.x*.5f-bounds.min.x)/bounds.size.x*100);
                    image.style.top = Length.Percent((bounds.max.y-center.y-size.y*.5f)/bounds.size.y*100);
                    image.style.width = Length.Percent(size.x/bounds.size.x*100);
                    image.style.height = Length.Percent(size.y/bounds.size.y*100);
                    image.style.rotate=new Rotate(new Angle(-layer.transform.eulerAngles.z,AngleUnit.Degree));
                    image.name="carLayer:"+layer.gameObject.name;preview.Add(image);
                }
                float aspect = bounds.size.y/bounds.size.x;
                // An asynchronously filled placeholder can already have a width
                // from layout. Use it now and track subsequent width changes.
                if(preview.layout.width>0)preview.style.height=preview.layout.width*aspect;
                preview.RegisterCallback<GeometryChangedEvent>(evt => {
                    if (evt.newRect.width > 0 && !Mathf.Approximately(evt.newRect.width,evt.oldRect.width))
                        preview.style.height = evt.newRect.width*aspect;
                });
            } finally { stage.SetActive(false); Destroy(stage); }
        }
    }
}
