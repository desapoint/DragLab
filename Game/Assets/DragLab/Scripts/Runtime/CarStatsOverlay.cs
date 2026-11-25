using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        readonly CarStatsView statsView = new CarStatsView();
        string previewDefinitionId, previewInstanceId, statsKey;
        PartCategory? previewRemoval;
        CarInspection savedStats, proposedStats, healthyStats;
        DesktopInspectionPreparation cartInspection;
        Task<DesktopInspectionProbeResult> cartInspectionTask;
        DesktopInspectionProbeResult cartInspectionResult;
        bool cartInspectionProbeStarted;
        CartRowsSnapshot cartInspectionRows;
        CartPreviewSources cartInspectionSources;
        string cartInspectionCar, cartInspectionPage;
        internal CarInspection HealthyInspection => healthyStats;
        internal DragLab.Presentation.LayeredCarView CarViewForVerification { get { return playerView; } }
        internal CarInspection SavedInspection { get { return savedStats; } }
        internal CarInspection ProposedInspection { get { return proposedStats; } }
        internal CarInspectionPresentation DesktopCartInspection => cartInspectionResult?.Proposed ?? cartInspection?.Proposed;
        CarInspectionPresentation DesktopCartCurrent => cartInspectionResult?.Current ?? cartInspection?.Current;
        internal void ScrollInspectionTo(float y) { statsView.SetScrollForInspection(y); }
        internal System.Collections.Generic.List<string> StatsSummaryForVerification { get { return statsView.SummaryForVerification; } }
        internal Rect StatsSummaryRect { get { return statsView.SummaryRect; } }
        internal void PreviewPart(string definitionId = null, string instanceId = null, PartCategory? remove = null)
        { previewCart=false; previewDefinitionId = definitionId; previewInstanceId = instanceId; previewRemoval = remove; statsKey = null; }
        Task<CarInspection[]> inspectionTask;
        ReservedBuildValues inspectionBuildInputs, inspectionTaskBuildInputs;
        PlayerProfile inspectionOwner;
        string inspectionCar, inspectionEngine;
        long inspectionRevision;
        int inspectionCatalogRevision;
        string inspectionTaskKey;
        Tune inspectionDraft;
        InspectionBuild inspectionPendingSource;
        float inspectionChangedAt;
        int inspectionFrame=-1;
        internal bool InspectionBusy => screen == "Parts" && previewCart
            ? cartInspectionTask != null || cartInspection?.Current != null && cartInspectionResult == null
            : inspectionTask != null || savedStats != null && !savedStats.probeComplete || proposedStats != null && !proposedStats.probeComplete || healthyStats != null && !healthyStats.probeComplete;
        internal void RefreshInspection()
        {
            if(inspectionFrame==Time.frameCount)return; inspectionFrame=Time.frameCount;
            if (screen == "Parts" && previewCart)
            {
                RefreshDesktopCartInspection();
                return;
            }
            if (cartInspection != null)
            {
                cartInspection = null;
                cartInspectionTask = null;
                cartInspectionResult = null;
                cartInspectionSources = null;
            }
            var car = Build;
            bool installedChanged = inspectionBuildInputs == null || !ReferenceEquals(profile, inspectionOwner) ||
                profile.revision != inspectionRevision || car.instanceId != inspectionCar || car.engineAssemblyId != inspectionEngine ||
                profile.catalog.AuthoringRevision != inspectionCatalogRevision || !inspectionBuildInputs.MatchesInspection(profile, car);
            string key=screen+"/"+previewDefinitionId+"/"+previewInstanceId+"/"+previewRemoval+"/"+draft?.paint;
            bool previewChanged = installedChanged || key != statsKey || !ReservedBuildValues.SameTuneValues(inspectionDraft, draft?.values);
            if(inspectionTask!=null && inspectionTask.IsCompleted) {
                try {
                    var result=inspectionTask.GetAwaiter().GetResult();
                    if(!installedChanged&&ReferenceEquals(inspectionTaskBuildInputs,inspectionBuildInputs)){savedStats=result[0];healthyStats=result[2];}
                    if(!previewChanged&&inspectionTaskKey==key&&ReferenceEquals(inspectionTaskBuildInputs,inspectionBuildInputs))proposedStats=result[1];
                } catch(Exception e) { notice="Inspection probe failed: "+e.Message; }
                inspectionTask=null;
            }
            if(previewChanged) {
                statsKey=key;inspectionChangedAt=Time.realtimeSinceStartup;
                inspectionDraft = draft?.values.Copy();
                if(installedChanged || savedStats==null) {
                    inspectionOwner = profile;
                    inspectionCar = car.instanceId;
                    inspectionEngine = car.engineAssemblyId;
                    inspectionRevision = profile.revision;
                    inspectionCatalogRevision = profile.catalog.AuthoringRevision;
                    inspectionBuildInputs = ReservedBuildValues.CaptureInspection(profile, car);
                    InspectionBuild capture;
                    using(FramePacingProbe.MeasureLegacyGaragePhase(FramePacingProbe.LegacyGaragePhase.InspectionCapture))
                        capture=InspectionBuild.Capture(profile,Build);
                    using(FramePacingProbe.MeasureLegacyGaragePhase(FramePacingProbe.LegacyGaragePhase.InspectionCalculate))
                        savedStats=CarInspection.CalculatePrepared(capture,CarInspection.PrepareCar(capture),false);
                    healthyStats=null;
                    if(capture.components.Any(p=>p.condition.health<.9999f||p.condition.failed||p.condition.deposits>.001||p.condition.leakSeverity>.001||p.condition.adjustmentError>.001||p.condition.clutchOilCondition<.9999||p.condition.elements.Any(e=>e.health<.9999f||e.fault!=ElementFault.None)||p.condition.tires.Any(t=>TireDynamics.RemainingHealth(t)<.9999f||t.Failed))) {
                        InspectionBuild healthy;
                        using(FramePacingProbe.MeasureLegacyGaragePhase(FramePacingProbe.LegacyGaragePhase.InspectionCapture))
                            healthy=InspectionBuild.Capture(profile,Build,healthy:true);
                        using(FramePacingProbe.MeasureLegacyGaragePhase(FramePacingProbe.LegacyGaragePhase.InspectionCalculate))
                            healthyStats=CarInspection.CalculatePrepared(healthy,CarInspection.PrepareCar(healthy),false);
                    }
                }
                inspectionPendingSource=null;proposedStats=null;
                if(screen=="Tuning"&&draft!=null&&DraftDirty)inspectionPendingSource=InspectionBuild.Capture(profile,Build,draft.values);
                else if(screen=="Parts"&&(previewDefinitionId!=null||previewInstanceId!=null||previewRemoval.HasValue))inspectionPendingSource=InspectionBuild.Capture(profile,Build,definitionId:previewDefinitionId,instanceId:previewInstanceId,remove:previewRemoval);
                if(inspectionPendingSource!=null)proposedStats=CarInspection.CalculatePrepared(inspectionPendingSource,CarInspection.PrepareCar(inspectionPendingSource),false);
            }
            if(inspectionTask==null&&Time.realtimeSinceStartup-inspectionChangedAt>=.12f&&(!savedStats.probeComplete||proposedStats!=null&&!proposedStats.probeComplete||healthyStats!=null&&!healthyStats.probeComplete)) {
                var saved=savedStats;var proposed=proposedStats;var healthy=healthyStats;
                var savedCar=saved.probeComplete?null:CarInspection.PrepareCar(saved.source);
                var proposedCar=proposed==null?null:CarInspection.PrepareCar(proposed.source);
                var healthyCar=healthy==null||healthy.probeComplete?null:CarInspection.PrepareCar(healthy.source);
                inspectionTaskKey=key;inspectionTaskBuildInputs=inspectionBuildInputs;
                inspectionTask=Task.Run(()=>new[]{saved.probeComplete?saved:CarInspection.CalculatePrepared(saved.source,savedCar),proposed==null?null:CarInspection.CalculatePrepared(proposed.source,proposedCar),healthy==null?null:healthy.probeComplete?healthy:CarInspection.CalculatePrepared(healthy.source,healthyCar)});
            }
            var visible = (proposedStats ?? savedStats).source.build;
            playerView.ApplySetup(visible.spec, visible.tune);
            Color paint; string paintHex = screen == "Tuning" && draft != null ? draft.paint : Build.paintHex;
            if (ColorUtility.TryParseHtmlString(paintHex, out paint)) playerView.SetPaint(paint);
        }

        void RefreshDesktopCartInspection()
        {
            var selected = Build;
            bool contextChanged = cartInspection == null || statsKey == null || selected.instanceId != cartInspectionCar ||
                partsPage != cartInspectionPage || !cartInspectionRows.MatchesRows(cart) ||
                !cartInspectionSources.Matches(profile);
            if (!contextChanged && cartInspectionTask?.IsCompleted == true)
            {
                try
                {
                    var result = cartInspectionTask.GetAwaiter().GetResult();
                    cartInspectionResult = result;
                }
                catch (Exception error)
                {
                    notice = "Inspection probe failed: " + error.Message;
                    cartInspectionResult = new DesktopInspectionProbeResult(cartInspection.Current, cartInspection.Proposed, cartInspection.Healthy);
                }
                cartInspectionTask = null;
            }
            if (contextChanged)
            {
                RefreshCartPrice();
                var empty = CartQueryInput.Capture(Array.Empty<PartCartLine>());
                bool includeProposed = cartError == null && cart.Any(line => line.install || line.action == CartAction.Move);
                cartInspection = OrderedCartQueryProjection.PrepareDesktopInspection(profile, selected.instanceId,
                    includeProposed ? CartQueryInput.Capture(cart) : empty, CartReservationsForQuery(profile), PricingPolicy, includeProposed);
                if (cartInspection.Failure != null && includeProposed)
                {
                    notice = cartInspection.Failure.ErrorMessage;
                    cartInspection = OrderedCartQueryProjection.PrepareDesktopInspection(profile, selected.instanceId,
                        empty, CartReservationsForQuery(profile), PricingPolicy, false);
                }
                cartInspectionRows = CartRowsSnapshot.Capture(cart);
                cartInspectionCar = selected.instanceId;
                cartInspectionPage = partsPage;
                cartInspectionSources = new CartPreviewSources(profile, selected, cart);
                cartInspectionTask = null;
                cartInspectionResult = null;
                cartInspectionProbeStarted = false;
                inspectionChangedAt = Time.realtimeSinceStartup;
                statsKey = "cart";
            }
            if (cartInspection?.Current == null) return;
            if (!cartInspectionProbeStarted && Time.realtimeSinceStartup - inspectionChangedAt >= .12f)
            {
                cartInspectionProbeStarted = true;
                cartInspectionTask = cartInspection.StartProbe();
            }
            playerView.ApplySetup(cartInspection.VisibleSetup);
            if (ColorUtility.TryParseHtmlString(selected.paintHex, out var paint)) playerView.SetPaint(paint);
        }
        void DrawCarStats(float width, float height)
        {
            RefreshInspection();

            float left = panelWidth + 30;
            if (width - left < 260) return;
            if (screen == "Parts" && previewCart)
            {
                var current = DesktopCartCurrent;
                var proposed = DesktopCartInspection;
                var area = new Rect(left, 150, width - left - 16, height - 166);
                if (current != null)
                    statsView.Draw(area, current, proposed, proposed == null ? "FULL CAR STATS / " + Selected.spec.displayName :
                        "CART PREVIEW / current → combined installs", healthyReference: cartInspectionResult?.Healthy ?? cartInspection.Healthy);
                else GUI.Label(area, cartInspection?.Failure?.ErrorMessage ?? "Engine preview unavailable.");
                return;
            }
            string title = screen == "Tuning" ? "CAR STATS / " + (DraftDirty ? "DRAFT TUNE" : "saved tune") : screen == "Parts" && proposedStats != null ? (previewCart?"CART PREVIEW / current → combined installs":"PART PREVIEW / saved → proposed") : "FULL CAR STATS / " + Selected.spec.displayName;
            string slot = null;
            if (screen == "Parts" && !previewCart) {
                var item = previewInstanceId == null ? null : profile.parts.Find(p => p.instanceId == previewInstanceId);
                var definition = profile.catalog.Find(item == null ? previewDefinitionId : item.definitionId);
                slot = previewRemoval.HasValue ? previewRemoval.Value.ToString() : definition != null ? definition.category.ToString() : partCategory.ToString();
            }
            statsView.Draw(new Rect(left, 150, width - left - 16, height - 166), savedStats, proposedStats, title, slot, healthyStats);
        }
        void OnDestroy() { race?.CloseOpponentWorker(); statsView.Dispose(); }
    }
}
