using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;
using Unity.Profiling;
using EngineRecorder = UnityEngine.Profiling.Recorder;

namespace DragLab.Runtime
{
    // Opt-in measurement only: never changes simulation, saving, frame rate or quality.
    [DefaultExecutionOrder(-32000)]
    public sealed class FramePacingProbe : MonoBehaviour
    {
        static FramePacingProbe instance;
        public static bool Active=>instance!=null;
        static readonly string[] Names = { "raceUpdate", "benchUpdate", "simulation", "checkpoint", "raceGUI", "benchGUI", "scenarioPreparation", "export", "importAndVerification", "nativeOwned", "nativeParts", "nativeCart", "nativeOtherMenus", "nativeSurfaces" };
        internal const int NativeCartSlot = 11;
        internal enum PartsPhase
        {
            CaptureInputs, PriceFacts, InventoryPrices, ReadSetFence, BuildAdvance,
            DetailEvaluate, DetailFacts, DetailActions, DetailStats, DetailPrice,
            DetailAttach, DetailPublish, WindowBuild, WindowLayout, PurchaseOpen, PurchaseStage, InventoryListingPreparation,
            BrowserCurrent, BrowserPlanTotal, BrowserPlanProjection, MovePreview, MovePreviewTotal, MovePreviewPhysical, Count
        }
        internal enum CartPhase { SourceFreshness, SourceCapture, Total, FeeAndRowPrices, RowAndFooterUi, PhysicalQuery, PreviewUi, PreviewBuild, PreviewAttach, PreviewReveal, PreviewWarnings, PreviewSurfaces }
        internal enum OwnedPhase
        {
            GridBuild, BuildResolve, CardInspection, Preview, DetailBuild, DetailStatsAndDyno, RatingPreparation,
            RefillRecovery, Maintenance, MaintenanceRebuildPreview, MaintenancePrices, RatingPublication,
            DetailPublication, DetailHeader, DetailInspection, DetailSummary, DetailControls, Count
        }
        internal enum LegacyGaragePhase { Garage, Fluids, Rebuild, RebuildQuote, Inspection, InspectionCapture, InspectionCalculate, Count }
        static readonly string[] CartPhaseNames={"sourceFreshness","sourceCapture","total","feeAndRowPrices","rowAndFooterUi","physicalQuery","previewUi","previewBuild","previewAttach","previewReveal","previewWarnings","previewSurfaces"};
        static readonly int NativeSettingsApplySlot = Names.Length+(int)OwnedPhase.Count;
        static readonly int LegacyGarageStartSlot = NativeSettingsApplySlot+1;
        readonly double[] costs = new double[LegacyGarageStartSlot+(int)LegacyGaragePhase.Count];
        int legacyGarageCalls, legacyRebuildQuoteCalls, legacyInspectionCalculateCalls;
        int ownedRatingsDequeued, ownedRatingsAccepted;
        struct Row { public int frame,gc; public string phase; public double ms,a,b,c,d,e,f,g,h,i,j,k,l,m,n,settingsApply; public long bytes,unityBytes; }
        struct CartDetailRow { public int frame;public string phase;public double sourceFreshness,sourceCapture,total,feeAndRowPrices,rowAndFooterUi,physicalQuery,previewUi,previewBuild,previewAttach,previewReveal,previewWarnings,previewSurfaces;public long listingProofHits,listingValidationRuns; }
        struct OwnedDetailRow
        {
            public int frame;
            public string phase;
            public double gridBuild,buildResolve,cardInspection,preview,detailBuild,detailStatsAndDyno,ratingPreparation,refillRecovery;
            public double maintenance,maintenanceRebuildPreview,maintenancePrices,ratingPublication,detailPublication;
            public double detailHeader,detailInspection,detailSummary,detailControls;
            public int ratingsDequeued,ratingsAccepted;
        }
        struct LegacyGarageRow
        {
            public int frame, garageCalls, rebuildQuoteCalls, inspectionCalculateCalls;
            public string phase;
            public double garage, fluids, rebuild, rebuildQuote, inspection, inspectionCapture, inspectionCalculate;
        }
        readonly List<Row> rows = new List<Row>(100000);
        readonly List<CartDetailRow> cartDetailRows = new List<CartDetailRow>(4096);
        readonly List<OwnedDetailRow> ownedDetailRows = new List<OwnedDetailRow>(128);
        readonly List<LegacyGarageRow> legacyGarageRows = new List<LegacyGarageRow>(4096);
        // Captures a deliberately small set of engine markers. Setup resolves support once;
        // Update only copies fixed-size samples and never writes files.
        const int EngineMarkerCapacity = 4096;
        static readonly string[] EngineMarkerNames = {
            "Main Thread", "UIElementsUpdatePanels", "UIElementsRepaintPanels",
            "UIElements.UpdateLayout", "LayoutUpdater.ComputeLayout", "UIR.AdvanceFrame",
            "UIR.GenerateEntries", "FinishFrameRendering",
            "TimeUpdate.WaitForLastPresentationAndUpdateTime", "WaitForTargetFPS",
            "DXGI.WaitOnSwapChain", "Update.ScriptRunDelayedDynamicFrameRate", "DelayedCallManager", "GC.Collect"
        };
        struct EngineMarkerRow
        {
            public int frame, completedEngineFrame, sampleMask;
        }
        List<EngineMarkerRow> engineMarkerRows;
        long[] engineMarkerNanoseconds;
        EngineRecorder[] engineMarkerRecorders;
        string[] engineMarkerResolvedNames;
        bool engineMarkerTruncated;
        readonly List<(int Frame,long[] Ticks)> cartQueryRows = new List<(int,long[])>();
        readonly List<(int Frame, string Phase, long[] Ticks)> preferenceWorkRows = new List<(int, string, long[])>();
        readonly double[] cartPhaseCosts=new double[CartPhaseNames.Length];
        readonly long[] cartQueryTicks=new long[(int)CartQueryWorkTiming.Phase.Count];
        readonly long[] preferenceWorkTicks = new long[(int)PreferenceCommit.WorkPhase.Count];
        const int PartsWorkCapacity = 4096;
        long[] partsTicks, partsQueryTicks, partsSamples, partsQuerySamples;
        int[] partsSampleFrames;
        string[] partsSamplePhases;
        int partsSampleCount;
        bool measureCartQueryWork,cartQueryMeasured,partsWorkMeasured;
        bool measureCheckoutWork, checkoutPending;
        int checkoutSequence;
        const int CheckoutWorkCapacity = 256;
        List<CheckoutWorkRow> checkoutWorkRows;
        internal enum CheckoutPhase
        {
            QuoteIssue, AcceptFreshness, AcceptTotal, AcceptPayment, Accept, HeldDealerPresence, AssembleWorker,
            OwnerValuesWorker, QuoteRecheck, OwnerPatch, QueueCommit, Publish, Reconcile, Recovery
        }
        struct CheckoutWorkRow { public int operation, frame; public CheckoutPhase phase; public double elapsedMs; public long bytes; public bool success; }
        internal static bool CheckoutWorkEnabled => instance != null && instance.measureCheckoutWork;
        internal static void SetCheckoutPending(bool pending) { if (CheckoutWorkEnabled) instance.checkoutPending = pending; }
        internal static int BeginCheckoutWork() => CheckoutWorkEnabled ? ++instance.checkoutSequence : 0;
        internal static CheckoutWorkScope MeasureCheckoutWork(int operation, CheckoutPhase phase)
            => CheckoutWorkEnabled && instance.checkoutWorkRows != null && instance.checkoutWorkRows.Count < CheckoutWorkCapacity
                ? new CheckoutWorkScope(instance, operation, phase) : null;
        internal static void RecordCheckoutWorker(int operation, CheckoutPhase phase, double elapsedMs)
        {
            if (!CheckoutWorkEnabled || instance.checkoutWorkRows.Count >= CheckoutWorkCapacity) return;
            // Unity frame is observed on the owner when the completed worker mailbox is consumed.
            instance.checkoutWorkRows.Add(new CheckoutWorkRow { operation = operation, frame = Time.frameCount,
                phase = phase, elapsedMs = elapsedMs, bytes = -1, success = true });
        }
        internal sealed class CheckoutWorkScope : IDisposable
        {
            readonly FramePacingProbe owner;
            readonly int operation;
            readonly CheckoutPhase phase;
            readonly long start, allocated;
            bool success;
            internal CheckoutWorkScope(FramePacingProbe probe, int operation, CheckoutPhase phase)
            {
                owner = probe;
                this.operation = operation; this.phase = phase;
                success = false;
                start = Stopwatch.GetTimestamp();
                allocated = GC.GetAllocatedBytesForCurrentThread();
            }
            internal void Complete() => success = true;
            public void Dispose()
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                owner.checkoutWorkRows.Add(new CheckoutWorkRow { operation = operation, frame = Time.frameCount,
                    phase = phase, elapsedMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency,
                    bytes = bytes, success = success });
            }
        }
        long cartListingProofHits,cartListingValidationRuns;
        int cartRefreshDepth;
        string folder;
        long last, allocated;
        int collections;
        ProfilerRecorder gcAllocated;
        public static string Phase = "startup";
        // Opt-in scenario labels take precedence over the normal menu/race label so
        // a verification sequence can retain its pending/publication frame interval.
        public static string OverridePhase;
        internal struct CartPhaseScope:IDisposable
        {
            readonly FramePacingProbe owner;
            readonly int phase;
            readonly long start,listingProofHits,listingValidationRuns;
            readonly bool measureQuery;
            readonly CartQueryWorkTiming.Attachment queryAttachment;
            internal CartPhaseScope(FramePacingProbe probe,int index)
            {
                owner=probe;phase=index;start=probe==null?0:Stopwatch.GetTimestamp();
                bool measureListingValidation=probe!=null&&index==(int)CartPhase.Total;
                listingProofHits=measureListingValidation?VehicleListingsValidationProof.TypedProofHitsForChecks:0;
                listingValidationRuns=measureListingValidation?VehicleListingsValidationProof.TypedCoreRunsForChecks:0;
                measureQuery=probe?.measureCartQueryWork==true&&(index==(int)CartPhase.SourceCapture||
                    index==(int)CartPhase.Total||index==(int)CartPhase.PhysicalQuery);
                queryAttachment=measureQuery?CartQueryWorkTiming.Attach(probe.cartQueryTicks):default;
                if(measureQuery)probe.cartQueryMeasured=true;
            }
            public void Dispose()
            {
                if(measureQuery)queryAttachment.Dispose();
                if(start==0||!ReferenceEquals(instance,owner))return;
                owner.cartPhaseCosts[phase]+=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
                if(phase!=(int)CartPhase.Total)return;
                owner.cartListingProofHits+=VehicleListingsValidationProof.TypedProofHitsForChecks-listingProofHits;
                owner.cartListingValidationRuns+=VehicleListingsValidationProof.TypedCoreRunsForChecks-listingValidationRuns;
            }
        }
        internal readonly struct PartsPhaseScope : IDisposable
        {
            readonly FramePacingProbe owner;
            readonly PartsPhase phase;
            readonly long start;
            readonly bool queryAttached;
            readonly CartQueryWorkTiming.Attachment queryAttachment;

            internal PartsPhaseScope(FramePacingProbe probe, PartsPhase phase)
            {
                owner = probe?.partsTicks != null ? probe : null;
                this.phase = phase;
                start = owner == null ? 0 : Stopwatch.GetTimestamp();
                queryAttached = owner != null && (phase == PartsPhase.InventoryPrices || phase == PartsPhase.DetailEvaluate ||
                    phase == PartsPhase.InventoryListingPreparation || phase == PartsPhase.BrowserCurrent ||
                    phase == PartsPhase.BrowserPlanTotal || phase == PartsPhase.BrowserPlanProjection ||
                    phase == PartsPhase.MovePreviewTotal || phase == PartsPhase.MovePreviewPhysical);
                queryAttachment = queryAttached ? CartQueryWorkTiming.Attach(owner.partsQueryTicks) : default;
            }

            public void Dispose()
            {
                if (queryAttached) queryAttachment.Dispose();
                if (owner == null) return;
                owner.partsWorkMeasured = true;
                owner.partsTicks[(int)phase] += Stopwatch.GetTimestamp() - start;
            }
        }

        internal static PartsPhaseScope MeasurePartsPhase(PartsPhase phase) => new PartsPhaseScope(instance, phase);
        internal static CartPhaseScope MeasureCartPhase(CartPhase phase)=>new CartPhaseScope(instance,(int)phase);
        public struct Scope : IDisposable
        {
            readonly int slot;
            readonly long start;
            readonly FramePacingProbe owner;
            public Scope(int slot) { this.slot = slot; owner = instance;bool recordCartTotal=owner!=null&&slot==NativeCartSlot&&owner.cartRefreshDepth++==0;start = owner == null||slot==NativeCartSlot&&!recordCartTotal ? 0 : Stopwatch.GetTimestamp(); }
            public void Dispose()
            {
                if(owner!=null&&slot==NativeCartSlot&&owner.cartRefreshDepth>0)owner.cartRefreshDepth--;
                if(start==0||!ReferenceEquals(instance,owner))return;
                owner.costs[slot]+=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
                if(slot<LegacyGarageStartSlot)return;
                switch((LegacyGaragePhase)(slot-LegacyGarageStartSlot))
                {
                    case LegacyGaragePhase.Garage: owner.legacyGarageCalls++; break;
                    case LegacyGaragePhase.RebuildQuote: owner.legacyRebuildQuoteCalls++; break;
                    case LegacyGaragePhase.InspectionCalculate: owner.legacyInspectionCalculateCalls++; break;
                }
            }
        }
        public static Scope Measure(int slot) { return new Scope(slot); }
        internal static Scope MeasureOwnedPhase(OwnedPhase phase) => new Scope(Names.Length+(int)phase);
        internal static void ObserveOwnedRatingResult(bool accepted)
        {
            var owner=instance;
            if(owner==null)return;
            owner.ownedRatingsDequeued++;
            if(accepted)owner.ownedRatingsAccepted++;
        }
        internal readonly struct SettingsApplyScope : IDisposable
        {
            readonly Scope frameScope;
            readonly PreferenceCommit.TimingAttachment preferenceTiming;
            readonly bool recordsWork;

            internal SettingsApplyScope(FramePacingProbe probe)
            {
                frameScope = new Scope(NativeSettingsApplySlot);
                recordsWork = probe != null;
                preferenceTiming = recordsWork ? PreferenceCommit.AttachTiming(probe.preferenceWorkTicks) : default;
            }

            public void Dispose()
            {
                if (recordsWork) preferenceTiming.Dispose();
                frameScope.Dispose();
            }
        }
        internal static SettingsApplyScope MeasureNativeSettingsApply() => new SettingsApplyScope(instance);
        internal static Scope MeasureLegacyGaragePhase(LegacyGaragePhase phase) => new Scope(LegacyGarageStartSlot+(int)phase);
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Attach()
        {
            var args = Environment.GetCommandLineArgs();
            if (!UnityEngine.Debug.isDebugBuild || Array.IndexOf(args, "--draglab-frame-probe") < 0) return;
            int index = Array.IndexOf(args, "--draglab-verify");
            if (index < 0) index = Array.IndexOf(args, "--draglab-driving-verify");
            if (index < 0 || index + 1 >= args.Length) return; // Isolated fixtures only.
            instance = new GameObject("Opt-in frame pacing diagnostics").AddComponent<FramePacingProbe>();
            instance.folder = Path.GetFullPath(args[index + 1]);
            instance.measureCartQueryWork = Array.IndexOf(args, "--draglab-cart-query-work-probe") >= 0;
            instance.measureCheckoutWork = Array.IndexOf(args, "--draglab-checkout-work-probe") >= 0;
            if (instance.measureCheckoutWork) instance.checkoutWorkRows = new List<CheckoutWorkRow>(CheckoutWorkCapacity);
            if (Array.IndexOf(args, "--draglab-parts-work-probe") >= 0)
            {
                instance.partsTicks = new long[(int)PartsPhase.Count];
                instance.partsQueryTicks = new long[(int)CartQueryWorkTiming.Phase.Count];
                instance.partsSamples = new long[PartsWorkCapacity * instance.partsTicks.Length];
                instance.partsQuerySamples = new long[PartsWorkCapacity * instance.partsQueryTicks.Length];
                instance.partsSampleFrames = new int[PartsWorkCapacity];
                instance.partsSamplePhases = new string[PartsWorkCapacity];
            }
            instance.gcAllocated = ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame");
            if (Array.IndexOf(args, "--draglab-engine-marker-probe") >= 0)
                instance.StartEngineMarkerProbe();
            DontDestroyOnLoad(instance.gameObject);
        }
        void StartEngineMarkerProbe()
        {
            engineMarkerRows = new List<EngineMarkerRow>(EngineMarkerCapacity);
            engineMarkerRecorders = new EngineRecorder[EngineMarkerNames.Length];
            engineMarkerResolvedNames = new string[EngineMarkerNames.Length];
            engineMarkerNanoseconds = new long[EngineMarkerCapacity * EngineMarkerNames.Length];
            for (int i = 0; i < EngineMarkerNames.Length; i++)
            {
                string markerName = i switch
                {
                    1 => "PreLateUpdate.UIElementsUpdatePanels",
                    2 => "PostLateUpdate.UIElementsRepaintPanels",
                    7 => "PostLateUpdate.FinishFrameRendering",
                    _ => EngineMarkerNames[i]
                };
                var recorder = EngineRecorder.Get(markerName);
                if (!recorder.isValid && markerName != EngineMarkerNames[i])
                {
                    markerName = EngineMarkerNames[i];
                    recorder = EngineRecorder.Get(markerName);
                }
                if (!recorder.isValid) continue;
                recorder.FilterToCurrentThread();
                recorder.enabled = true;
                engineMarkerRecorders[i] = recorder;
                engineMarkerResolvedNames[i] = markerName;
            }
        }
        void Update()
        {
            long now = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
            int gc = GC.CollectionCount(0);
            if (last != 0 && rows.Count < 100000) {
                int frame=Time.frameCount;string phase=OverridePhase??Phase;
                CaptureEngineMarkerRow(frame);
                rows.Add(new Row{frame=frame,phase=phase,ms=(now-last)*1000.0/Stopwatch.Frequency,a=costs[0],b=costs[1],c=costs[2],d=costs[3],e=costs[4],f=costs[5],g=costs[6],h=costs[7],i=costs[8],j=costs[9],k=costs[10],l=costs[11],m=costs[12],n=costs[13],settingsApply=costs[NativeSettingsApplySlot],bytes=bytes-allocated,gc=gc-collections,unityBytes=gcAllocated.Valid?gcAllocated.LastValue:-1});
                if(cartPhaseCosts[0]+cartPhaseCosts[1]+cartPhaseCosts[2]+cartPhaseCosts[3]+cartPhaseCosts[4]+cartPhaseCosts[5]+cartPhaseCosts[6]>0&&cartDetailRows.Count<100000)
                    cartDetailRows.Add(new CartDetailRow{frame=frame,phase=phase,sourceFreshness=cartPhaseCosts[0],sourceCapture=cartPhaseCosts[1],total=cartPhaseCosts[2],feeAndRowPrices=cartPhaseCosts[3],rowAndFooterUi=cartPhaseCosts[4],physicalQuery=cartPhaseCosts[5],previewUi=cartPhaseCosts[6],previewBuild=cartPhaseCosts[7],previewAttach=cartPhaseCosts[8],previewReveal=cartPhaseCosts[9],previewWarnings=cartPhaseCosts[10],previewSurfaces=cartPhaseCosts[11],listingProofHits=cartListingProofHits,listingValidationRuns=cartListingValidationRuns});
                CaptureOwnedDetailRow(frame,phase);
                CaptureLegacyGarageRow(frame,phase);
                if(cartQueryMeasured&&cartQueryRows.Count<4096)
                    cartQueryRows.Add((frame,(long[])cartQueryTicks.Clone()));
                if (preferenceWorkTicks[(int)PreferenceCommit.WorkPhase.Total] > 0 && preferenceWorkRows.Count < 1024)
                    preferenceWorkRows.Add((frame, phase, (long[])preferenceWorkTicks.Clone()));
                if (partsWorkMeasured && partsSampleCount < PartsWorkCapacity)
                {
                    partsSampleFrames[partsSampleCount] = frame;
                    partsSamplePhases[partsSampleCount] = phase;
                    Array.Copy(partsTicks, 0, partsSamples, partsSampleCount * partsTicks.Length, partsTicks.Length);
                    Array.Copy(partsQueryTicks, 0, partsQuerySamples, partsSampleCount * partsQueryTicks.Length, partsQueryTicks.Length);
                    partsSampleCount++;
                }
            }
            if (partsWorkMeasured)
            {
                partsWorkMeasured = false;
                Array.Clear(partsTicks, 0, partsTicks.Length);
                Array.Clear(partsQueryTicks, 0, partsQueryTicks.Length);
            }
            cartQueryMeasured=false;
            Array.Clear(cartQueryTicks,0,cartQueryTicks.Length);
            Array.Clear(preferenceWorkTicks, 0, preferenceWorkTicks.Length);
            cartListingProofHits=cartListingValidationRuns=0;
            legacyGarageCalls=legacyRebuildQuoteCalls=legacyInspectionCalculateCalls=0;
            ownedRatingsDequeued=ownedRatingsAccepted=0;
            Array.Clear(cartPhaseCosts,0,cartPhaseCosts.Length);
            Array.Clear(costs,0,costs.Length); last=now; allocated=GC.GetAllocatedBytesForCurrentThread(); collections=gc;
        }
        void CaptureEngineMarkerRow(int endingFrame)
        {
            if (engineMarkerRecorders == null || engineMarkerTruncated) return;
            if (engineMarkerRows.Count == EngineMarkerCapacity)
            {
                engineMarkerTruncated = true;
                StopEngineMarkerRecorders();
                return;
            }
            int rowIndex = engineMarkerRows.Count;
            int valueOffset = rowIndex * engineMarkerRecorders.Length;
            int sampleMask = 0;
            for (int i = 0; i < engineMarkerRecorders.Length; i++)
            {
                var recorder = engineMarkerRecorders[i];
                if (recorder == null || recorder.sampleBlockCount == 0) continue;
                engineMarkerNanoseconds[valueOffset + i] = recorder.elapsedNanoseconds;
                sampleMask |= 1 << i;
            }
            engineMarkerRows.Add(new EngineMarkerRow { frame = endingFrame, completedEngineFrame = endingFrame - 1, sampleMask = sampleMask });
        }
        void CaptureOwnedDetailRow(int frame,string phase)
        {
            if(ownedDetailRows.Count>=4096) return;
            double gridBuild=OwnedCost(OwnedPhase.GridBuild);
            double detailBuild=OwnedCost(OwnedPhase.DetailBuild);
            double refillRecovery=OwnedCost(OwnedPhase.RefillRecovery);
            double preview=OwnedCost(OwnedPhase.Preview);
            double ratingPublication=OwnedCost(OwnedPhase.RatingPublication);
            double detailPublication=OwnedCost(OwnedPhase.DetailPublication);
            if(gridBuild==0&&detailBuild==0&&refillRecovery==0&&preview==0&&ratingPublication==0&&detailPublication==0&&ownedRatingsDequeued==0) return;
            ownedDetailRows.Add(new OwnedDetailRow {
                frame=frame,phase=phase,gridBuild=gridBuild,buildResolve=OwnedCost(OwnedPhase.BuildResolve),
                cardInspection=OwnedCost(OwnedPhase.CardInspection),preview=preview,
                detailBuild=detailBuild,detailStatsAndDyno=OwnedCost(OwnedPhase.DetailStatsAndDyno),
                ratingPreparation=OwnedCost(OwnedPhase.RatingPreparation),refillRecovery=refillRecovery,
                maintenance=OwnedCost(OwnedPhase.Maintenance),maintenanceRebuildPreview=OwnedCost(OwnedPhase.MaintenanceRebuildPreview),
                maintenancePrices=OwnedCost(OwnedPhase.MaintenancePrices),ratingPublication=ratingPublication,detailPublication=detailPublication,
                detailHeader=OwnedCost(OwnedPhase.DetailHeader),detailInspection=OwnedCost(OwnedPhase.DetailInspection),
                detailSummary=OwnedCost(OwnedPhase.DetailSummary),detailControls=OwnedCost(OwnedPhase.DetailControls),
                ratingsDequeued=ownedRatingsDequeued,ratingsAccepted=ownedRatingsAccepted
            });
        }
        double OwnedCost(OwnedPhase phase) => costs[Names.Length+(int)phase];
        double LegacyGarageCost(LegacyGaragePhase phase) => costs[LegacyGarageStartSlot+(int)phase];
        void CaptureLegacyGarageRow(int frame,string phase)
        {
            if(legacyGarageRows.Count==4096)return;
            if(legacyGarageCalls==0&&LegacyGarageCost(LegacyGaragePhase.Inspection)==0&&LegacyGarageCost(LegacyGaragePhase.Fluids)==0)return;
            legacyGarageRows.Add(new LegacyGarageRow {
                frame=frame,phase=phase,garageCalls=legacyGarageCalls,rebuildQuoteCalls=legacyRebuildQuoteCalls,
                inspectionCalculateCalls=legacyInspectionCalculateCalls,garage=LegacyGarageCost(LegacyGaragePhase.Garage),
                fluids=LegacyGarageCost(LegacyGaragePhase.Fluids),rebuild=LegacyGarageCost(LegacyGaragePhase.Rebuild),
                rebuildQuote=LegacyGarageCost(LegacyGaragePhase.RebuildQuote),inspection=LegacyGarageCost(LegacyGaragePhase.Inspection),
                inspectionCapture=LegacyGarageCost(LegacyGaragePhase.InspectionCapture),inspectionCalculate=LegacyGarageCost(LegacyGaragePhase.InspectionCalculate)
            });
        }
        void OnApplicationQuit()
        {
            if (folder == null) return;
            Directory.CreateDirectory(folder);
            using(var writer=new StreamWriter(Path.Combine(folder,"frame-pacing.csv"),false,new UTF8Encoding(false))) {
                writer.WriteLine("frame,phase,frameMs,"+string.Join("Ms,",Names,0,9)+"Ms,mainThreadAllocatedBytes,gc0,unityGCAllocatedBytes,"+string.Join("Ms,",Names,9,5)+"Ms");
                foreach(var row in rows)writer.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11:F3},{12},{13},{14},{15:F3},{16:F3},{17:F3},{18:F3},{19:F3}",row.frame,row.phase,row.ms,row.a,row.b,row.c,row.d,row.e,row.f,row.g,row.h,row.i,row.bytes,row.gc,row.unityBytes,row.j,row.k,row.l,row.m,row.n));
            }
            if(rows.Exists(row=>row.settingsApply>0))using(var writer=new StreamWriter(Path.Combine(folder,"settings-frame-detail.csv"),false,new UTF8Encoding(false))) {
                writer.WriteLine("frame,phase,nativeSettingsApplyMs");
                foreach(var row in rows)
                    if(row.settingsApply>0)writer.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F3}",row.frame,row.phase,row.settingsApply));
            }
            if (preferenceWorkRows.Count > 0)
            {
                using var writer = new StreamWriter(Path.Combine(folder, "settings-commit-work.csv"), false, new UTF8Encoding(false));
                writer.Write("frame,phase");
                for (int phase = 0; phase < preferenceWorkTicks.Length; phase++)
                    writer.Write("," + (PreferenceCommit.WorkPhase)phase + "Ms");
                writer.WriteLine();
                foreach (var row in preferenceWorkRows)
                {
                    writer.Write(row.Frame.ToString(CultureInfo.InvariantCulture));
                    writer.Write(',');
                    writer.Write(row.Phase);
                    foreach (long ticks in row.Ticks)
                    {
                        writer.Write(',');
                        writer.Write((ticks * 1000.0 / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture));
                    }
                    writer.WriteLine();
                }
            }
            if(cartDetailRows.Count>0)using(var writer=new StreamWriter(Path.Combine(folder,"cart-frame-detail.csv"),false,new UTF8Encoding(false))) {
                writer.WriteLine("frame,phase,sourceFreshnessMs,sourceCaptureMs,totalMs,feeAndRowPricesMs,rowAndFooterUiMs,physicalQueryMs,previewUiMs,typedListingProofHits,typedListingValidationRuns,previewBuildMs,previewAttachMs,previewRevealMs,previewWarningsMs,previewSurfacesMs");
                foreach(var row in cartDetailRows)writer.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F3},{9},{10},{11:F3},{12:F3},{13:F3},{14:F3},{15:F3}",row.frame,row.phase,row.sourceFreshness,row.sourceCapture,row.total,row.feeAndRowPrices,row.rowAndFooterUi,row.physicalQuery,row.previewUi,row.listingProofHits,row.listingValidationRuns,row.previewBuild,row.previewAttach,row.previewReveal,row.previewWarnings,row.previewSurfaces));
            }
            if(ownedDetailRows.Count>0)using(var writer=new StreamWriter(Path.Combine(folder,"owned-frame-detail.csv"),false,new UTF8Encoding(false))) {
                writer.WriteLine("frame,phase,gridBuildMs,buildResolveMs,cardInspectionMs,previewMs,detailBuildMs,detailStatsAndDynoMs,ratingPreparationMs,refillRecoveryMs,maintenanceMs,maintenanceRebuildPreviewMs,maintenancePricesMs,ratingPublicationMs,ratingsDequeued,ratingsAccepted,detailPublicationMs,detailHeaderMs,detailInspectionMs,detailSummaryMs,detailControlsMs");
                foreach(var row in ownedDetailRows)
                    writer.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11:F3},{12:F3},{13:F3},{14},{15},{16:F3},{17:F3},{18:F3},{19:F3},{20:F3}",
                        row.frame,row.phase,row.gridBuild,row.buildResolve,row.cardInspection,row.preview,row.detailBuild,row.detailStatsAndDyno,row.ratingPreparation,row.refillRecovery,row.maintenance,row.maintenanceRebuildPreview,row.maintenancePrices,row.ratingPublication,row.ratingsDequeued,row.ratingsAccepted,row.detailPublication,
                        row.detailHeader,row.detailInspection,row.detailSummary,row.detailControls));
            }
            if(legacyGarageRows.Count>0)using(var writer=new StreamWriter(Path.Combine(folder,"legacy-garage-frame-detail.csv"),false,new UTF8Encoding(false))) {
                writer.WriteLine("frame,phase,garageCalls,rebuildQuoteCalls,inspectionCalculateCalls,garageMs,fluidsMs,rebuildMs,rebuildQuoteMs,inspectionMs,inspectionCaptureMs,inspectionCalculateMs");
                foreach(var row in legacyGarageRows)
                    writer.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11:F3}",
                        row.frame,row.phase,row.garageCalls,row.rebuildQuoteCalls,row.inspectionCalculateCalls,row.garage,row.fluids,row.rebuild,row.rebuildQuote,row.inspection,row.inspectionCapture,row.inspectionCalculate));
            }
            if(cartQueryRows.Count>0)using(var writer=new StreamWriter(Path.Combine(folder,"cart-query-work.csv"),false,new UTF8Encoding(false))) {
                writer.Write("frame");
                int columns = (int)CartQueryWorkTiming.Phase.LooseSaleCatalogWrapper;
                for(int phase=0;phase<columns;phase++)
                    writer.Write(","+((CartQueryWorkTiming.Phase)phase)+"Ms");
                writer.WriteLine();
                foreach(var row in cartQueryRows) {
                    writer.Write(row.Frame.ToString(CultureInfo.InvariantCulture));
                    WriteMilliseconds(writer, row.Ticks, 0, columns);
                    writer.WriteLine();
                }
            }
            WritePartsWork();
            if (measureCheckoutWork && !checkoutPending) WriteCheckoutWork();
            gcAllocated.Dispose();
            WriteEngineMarkerRows();
        }
        void WriteCheckoutWork()
        {
            if (checkoutWorkRows.Count == 0) return;
            using var writer = new StreamWriter(Path.Combine(folder, "checkout-work.csv"), false, new UTF8Encoding(false));
            writer.WriteLine("operation,frame,phase,elapsedMs,mainThreadAllocatedBytes,success");
            foreach (var row in checkoutWorkRows)
                writer.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3:F4},{4},{5}", row.operation,
                    row.frame, row.phase, row.elapsedMs, row.bytes, row.success ? 1 : 0));
        }
        void WriteEngineMarkerRows()
        {
            if (engineMarkerRecorders == null) return;
            using var writer = new StreamWriter(Path.Combine(folder, "engine-marker-frame-detail.csv"), false, new UTF8Encoding(false));
            writer.WriteLine("# frame joins frame-pacing.csv; completedEngineFrame is the preceding Unity frame; markers are inclusive main-thread nanoseconds; blank means marker unavailable or absent this frame");
            writer.WriteLine("# cap=" + EngineMarkerCapacity + ";truncated=" + engineMarkerTruncated + ";resolvedNames=" +
                string.Join("|", Array.ConvertAll(engineMarkerResolvedNames, name => name ?? "unsupported")));
            writer.WriteLine("frame,completedEngineFrame,sampleMask," + string.Join("Ns,", EngineMarkerNames) + "Ns");
            for (int rowIndex = 0; rowIndex < engineMarkerRows.Count; rowIndex++)
            {
                var row = engineMarkerRows[rowIndex];
                int valueOffset = rowIndex * EngineMarkerNames.Length;
                writer.Write(row.frame.ToString(CultureInfo.InvariantCulture));
                writer.Write(',');
                writer.Write(row.completedEngineFrame.ToString(CultureInfo.InvariantCulture));
                writer.Write(',');
                writer.Write(row.sampleMask.ToString(CultureInfo.InvariantCulture));
                for (int i = 0; i < EngineMarkerNames.Length; i++)
                {
                    writer.Write(',');
                    if ((row.sampleMask & (1 << i)) != 0)
                        writer.Write(engineMarkerNanoseconds[valueOffset + i].ToString(CultureInfo.InvariantCulture));
                }
                writer.WriteLine();
            }
        }
        void StopEngineMarkerRecorders()
        {
            if (engineMarkerRecorders == null) return;
            for (int i = 0; i < engineMarkerRecorders.Length; i++)
            {
                var recorder = engineMarkerRecorders[i];
                if (recorder == null) continue;
                recorder.enabled = false;
                // The thread filter is shared by recorders sampling this marker.
                recorder.CollectFromAllThreads();
                engineMarkerRecorders[i] = null;
            }
        }
        void OnDestroy() => StopEngineMarkerRecorders();

        void WritePartsWork()
        {
            if (partsSampleCount == 0) return;
            using var writer = new StreamWriter(Path.Combine(folder, "parts-frame-work.csv"), false, new UTF8Encoding(false));
            writer.Write("frame,phase");
            for (int phase = 0; phase < partsTicks.Length; phase++)
                writer.Write("," + (PartsPhase)phase + "Ms");
            for (int phase = 0; phase < partsQueryTicks.Length; phase++)
                writer.Write("," + (CartQueryWorkTiming.Phase)phase + "Ms");
            writer.WriteLine();
            for (int sample = 0; sample < partsSampleCount; sample++)
            {
                writer.Write(partsSampleFrames[sample].ToString(CultureInfo.InvariantCulture));
                writer.Write(",");
                writer.Write(partsSamplePhases[sample]);
                WriteMilliseconds(writer, partsSamples, sample * partsTicks.Length, partsTicks.Length);
                WriteMilliseconds(writer, partsQuerySamples, sample * partsQueryTicks.Length, partsQueryTicks.Length);
                writer.WriteLine();
            }
        }

        static void WriteMilliseconds(StreamWriter writer, long[] ticks, int start, int count)
        {
            for (int i = start; i < start + count; i++)
            {
                writer.Write(",");
                writer.Write((ticks[i] * 1000.0 / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture));
            }
        }
    }
}
