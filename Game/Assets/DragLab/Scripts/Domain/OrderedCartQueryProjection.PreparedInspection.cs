using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace DragLab.Domain.Mechanics
{
    internal static partial class OrderedCartQueryProjection
    {
        internal static PreparedCartPhysicalWork PreparePhysicalPresentation(PlayerProfile owner, string carId,
            CartQueryInput input, ReservedBuildContext reservations, CartQueryOutputRequest output, ValuationPolicy policy,
            CartInspectionMemo inspectionMemo = null)
            => PreparedCartPhysicalWork.Prepare(owner, carId, input, reservations, output, policy, inspectionMemo);

        internal sealed class PreparedCartPhysicalWork
        {
            sealed class InspectionJob
            {
                internal readonly DesktopInspectionSide Side;
                internal readonly InspectionBuild Build;
                internal readonly CarSimulation Simulation;
                internal readonly CarInspection CachedInspection;
                internal readonly bool IsCached;
                internal bool CaptureSnapshot;

                internal InspectionJob(DesktopInspectionSide side, InspectionBuild build, CarSimulation simulation,
                    CarInspection cachedInspection = null)
                {
                    Side = side;
                    Build = build;
                    Simulation = simulation;
                    CachedInspection = cachedInspection;
                    IsCached = cachedInspection != null;
                }
            }

            sealed class ProofJob
            {
                internal readonly DesktopInspectionSide Side;
                internal readonly ConcreteInstalledBuildInput Input;
                internal readonly CartApplyIdentityRef[] Identities;
                internal readonly CartInspectionMemo.DefinitionReads Reads = new CartInspectionMemo.DefinitionReads();
                internal bool PreparedSimulation, CaptureSnapshot;
                internal bool CachedInspection;
                internal ProofJob(DesktopInspectionSide side, ConcreteInstalledBuildInput input, CartApplyIdentityRef[] identities)
                { Side = side; Input = input; Identities = identities; }
            }

            readonly CartQueryOutputRequest output;
            readonly CartQueryInput input;
            readonly WeakReference<PlayerProfile> owner;
            readonly WeakReference<MechanicalCatalog> catalog;
            readonly int capturedThread, catalogRevision;
            readonly long profileRevision, storageCommit;
            readonly PartCategory[] engineSlots;
            readonly CultureInfo culture, uiCulture;
            readonly CultureInfo originalCulture, originalUiCulture;
            readonly NumberFormatInfo numberFormat;
            readonly bool cultureIdentitySupported;
            readonly CartInspectionMemo inspectionMemo;
            List<InspectionJob> jobs = new List<InspectionJob>(3);
            readonly List<ProofJob> proofJobs = new List<ProofJob>(3);
            CartQueryPhysicalResult ownerResult;
            readonly CartInspectionMemo.DefinitionReads definitionReads = new CartInspectionMemo.DefinitionReads();
            bool definitionReadsConsistent = true;
            bool captureStats, reuseCurrentForStats;
            Task<CartQueryPhysicalResult> completionTask;
            readonly DetachedCompletionSlot completion = new DetachedCompletionSlot();

            sealed class DetachedCompletionSlot
            {
                internal DetachedCompletion Value;
            }

            sealed class DetachedCompletion
            {
                internal readonly CartQueryPhysicalResult Result;
                internal readonly CarInspection[] Inspections;
                internal DetachedCompletion(CartQueryPhysicalResult result, CarInspection[] inspections)
                { Result = result; Inspections = inspections; }
            }

            PreparedCartPhysicalWork(PlayerProfile owner, MechanicalCatalog catalog, CartQueryInput input, CartQueryOutputRequest output,
                CartInspectionMemo inspectionMemo)
            {
                this.output = output;
                this.input = input;
                this.inspectionMemo = inspectionMemo;
                this.owner = new WeakReference<PlayerProfile>(owner);
                this.catalog = catalog == null ? null : new WeakReference<MechanicalCatalog>(catalog);
                capturedThread = Thread.CurrentThread.ManagedThreadId;
                profileRevision = owner?.revision ?? -1;
                storageCommit = owner?.storageCommit ?? -1;
                catalogRevision = catalog?.AuthoringRevision ?? -1;
                engineSlots = (PartCategory[])MechanicalCatalog.EngineSlots.Clone();
                originalCulture = CultureInfo.CurrentCulture;
                originalUiCulture = CultureInfo.CurrentUICulture;
                numberFormat = NumberFormatInfo.CurrentInfo;
                cultureIdentitySupported = originalCulture.IsReadOnly && originalUiCulture.IsReadOnly;
                culture = CultureInfo.ReadOnly(originalCulture);
                uiCulture = CultureInfo.ReadOnly(originalUiCulture);
            }

            internal static PreparedCartPhysicalWork Prepare(PlayerProfile owner, string carId, CartQueryInput input,
                ReservedBuildContext reservations, CartQueryOutputRequest output, ValuationPolicy policy,
                CartInspectionMemo inspectionMemo)
            {
                var error = ValidateRequest(input, reservations, CartQueryPurpose.PhysicalOnly, output, false, false);
                if (error != null) throw error;
                var targets = output.TargetCarIds;
                if (targets == null || targets.Length != 1 || targets[0] != carId || !output.IncludeCurrent ||
                    !output.PresentationOnly || output.IncludeHealthyProposed || output.RunUnassistedProbe)
                    throw new ArgumentException("Prepared Cart presentation requires a single Current target and supports only static Current, No wear, and Planned output.", nameof(output));

                var work = new PreparedCartPhysicalWork(owner, owner?.catalog, input, output, inspectionMemo);
                using var scope = new CartQueryOperationScope(owner, includeReadProvenance: false);
                work.ownerResult = EvaluatePhysical(scope, carId, input, reservations, output, policy, prepared: work,
                    inspectionMemo: inspectionMemo);
                return work;
            }

            internal void BeginInspection(DesktopInspectionSide side, ConcreteInstalledBuildInput input, CartApplyIdentityRef[] identities)
                => proofJobs.Add(new ProofJob(side, input, identities));

            internal void Add(DesktopInspectionSide side, InspectionBuild build, CarSimulation simulation)
            {
                jobs.Add(new InspectionJob(side, build, simulation));
                proofJobs[proofJobs.Count - 1].PreparedSimulation = true;
            }

            internal void AddCached(DesktopInspectionSide side, CarInspection inspection)
            {
                jobs.Add(new InspectionJob(side, null, null, inspection));
                proofJobs[proofJobs.Count - 1].CachedInspection = true;
            }

            internal void RecordDefinition(string id, PartDefinition definition)
            {
                if (id == null) return;
                if (!definitionReads.RecordExact(id, definition)) definitionReadsConsistent = false;
                if (proofJobs.Count > 0 && !proofJobs[proofJobs.Count - 1].Reads.RecordExact(id, definition))
                    definitionReadsConsistent = false;
            }

            // Capture the second operand from the live owner at admission.
            // The caller independently checks the view and the current quote.
            internal bool MatchesPreparation(PreparedCartPhysicalWork other)
            {
                if (other == null || ReferenceEquals(this, other) || !cultureIdentitySupported || !other.cultureIdentitySupported ||
                    Thread.CurrentThread.ManagedThreadId != capturedThread ||
                    capturedThread != other.capturedThread || !ReferenceEquals(input, other.input) ||
                    !ReferenceEquals(output, other.output) || profileRevision != other.profileRevision ||
                    storageCommit != other.storageCommit || catalogRevision != other.catalogRevision ||
                    !ReferenceEquals(originalCulture, other.originalCulture) ||
                    !ReferenceEquals(originalUiCulture, other.originalUiCulture) ||
                    !SameSlots(engineSlots, other.engineSlots) || proofJobs.Count != other.proofJobs.Count)
                    return false;
                if (catalog == null || other.catalog == null ||
                    !owner.TryGetTarget(out var firstOwner) || !other.owner.TryGetTarget(out var secondOwner) ||
                    !ReferenceEquals(firstOwner, secondOwner) || !catalog.TryGetTarget(out var firstCatalog) ||
                    !other.catalog.TryGetTarget(out var secondCatalog) || !ReferenceEquals(firstCatalog, secondCatalog)) return false;
                for (int i = 0; i < proofJobs.Count; i++)
                {
                    var a = proofJobs[i];
                    var b = other.proofJobs[i];
                    if (a.Side != b.Side || a.PreparedSimulation != b.PreparedSimulation || a.CachedInspection != b.CachedInspection ||
                        a.CaptureSnapshot != b.CaptureSnapshot || !a.Identities.AsSpan().SequenceEqual(b.Identities) ||
                        !a.Input.SameInspectionInputs(b.Input)) return false;
                }
                if (!definitionReadsConsistent || !other.definitionReadsConsistent ||
                    !definitionReads.SameCaptured(other.definitionReads) ||
                    ownerResult?.ErrorStage == CartQueryErrorStage.Freshness ||
                    other.ownerResult?.ErrorStage == CartQueryErrorStage.Freshness) return false;
                return SameMetadata(ownerResult, other.ownerResult) && captureStats == other.captureStats &&
                    reuseCurrentForStats == other.reuseCurrentForStats;
            }

            static bool SameSlots(PartCategory[] a, PartCategory[] b)
            {
                if (a == null || b == null || a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                return true;
            }

            static bool SameMetadata(CartQueryPhysicalResult a, CartQueryPhysicalResult b)
            {
                if (a == null || b == null || a.Success != b.Success || a.ErrorStage != b.ErrorStage ||
                    a.ErrorType != b.ErrorType || a.ErrorMessage != b.ErrorMessage ||
                    a.ErrorParameterName != b.ErrorParameterName || a.ErrorIndex != b.ErrorIndex) return false;
                var aa = a.ApplyResult; var bb = b.ApplyResult;
                if ((aa == null) != (bb == null)) return false;
                if (aa != null && (aa.Succeeded != bb.Succeeded || aa.ErrorType != bb.ErrorType ||
                    aa.ErrorMessage != bb.ErrorMessage || aa.ErrorParameterName != bb.ErrorParameterName ||
                    aa.ErrorIndex != bb.ErrorIndex)) return false;
                var ac = a.Current; var ap = a.Proposed; var bc = b.Current; var bp = b.Proposed;
                bool aliasA = ac != null && ap != null && ac.Length == 1 && ap.Length == 1 && ReferenceEquals(ac[0], ap[0]);
                bool aliasB = bc != null && bp != null && bc.Length == 1 && bp.Length == 1 && ReferenceEquals(bc[0], bp[0]);
                return aliasA == aliasB && SamePreviewShape(ac, bc) && SamePreviewShape(ap, bp) &&
                    SameHealthyShape(a.HealthyCurrent, b.HealthyCurrent);
            }

            static bool SamePreviewShape(CartPhysicalPreview[] a, CartPhysicalPreview[] b)
            {
                if ((a == null) != (b == null)) return false;
                if (a == null) return true;
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++)
                    if (a[i] == null || b[i] == null || a[i].TargetCarId != b[i].TargetCarId ||
                        !Nullable.Equals(a[i].EngineIdentity, b[i].EngineIdentity) ||
                        !a[i].CarIdentity.Equals(b[i].CarIdentity)) return false;
                return true;
            }

            static bool SameHealthyShape(CartHealthyInspectionPreview[] a, CartHealthyInspectionPreview[] b)
            {
                if ((a == null) != (b == null)) return false;
                if (a == null) return true;
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] == null || b[i] == null || a[i].TargetCarId != b[i].TargetCarId) return false;
                return true;
            }

            internal void CaptureSnapshot(DesktopInspectionSide side)
            {
                var job = jobs[jobs.Count - 1];
                if (job.Side != side) throw new InvalidOperationException("Prepared Cart inspection sides are out of order.");
                job.CaptureSnapshot = true;
                proofJobs[proofJobs.Count - 1].CaptureSnapshot = true;
            }

            internal void CaptureStats(bool reuseCurrent)
            {
                captureStats = true;
                reuseCurrentForStats = reuseCurrent;
            }

            internal Task<CartQueryPhysicalResult> StartCalculation()
            {
                if (Thread.CurrentThread.ManagedThreadId != capturedThread)
                    throw new InvalidOperationException("Start prepared Cart work on its capture thread.");
                var batch = Interlocked.Exchange(ref jobs, null);
                if (batch == null) throw new InvalidOperationException("Prepared Cart inspection was already started.");
                var metadata = ownerResult;
                var request = output;
                var format = culture;
                var errorFormat = uiCulture;
                bool projectStats = captureStats;
                bool shareCurrent = reuseCurrentForStats;
                var slot = completion;
                return completionTask = Task.Run(() =>
                {
                    var result = Calculate(batch, metadata, request, format, errorFormat, projectStats, shareCurrent);
                    slot.Value = result;
                    return result.Result;
                });
            }

            internal void PublishMemo()
            {
                if (Thread.CurrentThread.ManagedThreadId != capturedThread || completionTask == null ||
                    completionTask.Status != TaskStatus.RanToCompletion || completion.Value == null)
                    throw new InvalidOperationException("Publish prepared Cart memo entries on the owner thread after calculation completes.");
                var completed = completion.Value;
                if (inspectionMemo == null || !cultureIdentitySupported || numberFormat?.IsReadOnly != true ||
                    !completed.Result.Success || catalog == null ||
                    !catalog.TryGetTarget(out var sourceCatalog)) return;
                for (int index = 0; index < proofJobs.Count; index++)
                {
                    var proof = proofJobs[index];
                    if (proof.Side == DesktopInspectionSide.Proposed) continue;
                    var job = completed.Inspections[(int)proof.Side];
                    if (job != null && !proof.CachedInspection)
                        inspectionMemo.Store(sourceCatalog, catalogRevision, proof.Input,
                            proof.Side == DesktopInspectionSide.Healthy, numberFormat, proof.Reads, job,
                            originalCulture, originalUiCulture);
                }
            }

            static DetachedCompletion Calculate(List<InspectionJob> batch, CartQueryPhysicalResult metadata,
                CartQueryOutputRequest output, CultureInfo culture, CultureInfo uiCulture, bool captureStats,
                bool reuseCurrentForStats)
            {
                var priorCulture = CultureInfo.CurrentCulture;
                var priorUiCulture = CultureInfo.CurrentUICulture;
                var inspections = new CarInspection[3];
                try
                {
                    CultureInfo.CurrentCulture = culture;
                    CultureInfo.CurrentUICulture = uiCulture;
                    var snapshots = new CartInspectionSnapshot[3];
                    // Owner reads can discover a later failure before the deferred calculations run.
                    // Complete each reached calculation and its snapshot in original query order.
                    foreach (var job in batch)
                    {
                        var inspection = job.IsCached ? job.CachedInspection : CarInspection.CalculatePrepared(job.Build, job.Simulation, false);
                        inspections[(int)job.Side] = inspection;
                        if (job.CaptureSnapshot)
                            snapshots[(int)job.Side] = CartInspectionSnapshot.Capture(inspection);
                    }
                    // The synchronous stats projection precedes the owner scope's final fence.
                    InspectionStatPresentation[] stats = null;
                    if (captureStats)
                    {
                        var before = new[] { inspections[(int)DesktopInspectionSide.Current] };
                        CarInspection[] after = null;
                        if (reuseCurrentForStats) after = before;
                        else if (output.IncludeProposed) after = new[] { inspections[(int)DesktopInspectionSide.Proposed] };
                        stats = CapturePhysicalStats(output.TargetCarIds, before, after, output);
                    }
                    if (!metadata.Success) return new DetachedCompletion(metadata, inspections);

                    var current = metadata.Current;
                    var proposed = metadata.Proposed;
                    var healthy = metadata.HealthyCurrent;
                    bool reuseCurrent = proposed != null && ReferenceEquals(current[0], proposed[0]);
                    current[0] = WithInspection(current[0], snapshots[(int)DesktopInspectionSide.Current]);
                    if (reuseCurrent) proposed = current;
                    else if (proposed != null)
                        proposed[0] = WithInspection(proposed[0], snapshots[(int)DesktopInspectionSide.Proposed]);
                    if (healthy != null)
                        healthy[0] = new CartHealthyInspectionPreview(healthy[0].TargetCarId,
                            snapshots[(int)DesktopInspectionSide.Healthy]);

                    return new DetachedCompletion(new CartQueryPhysicalResult(applyResult: metadata.ApplyResult, current: current,
                        proposed: proposed, healthyCurrent: healthy, dependencies: metadata.ReadProvenance, stats: stats), inspections);
                }
                catch (Exception error)
                {
                    return new DetachedCompletion(new CartQueryPhysicalResult(Failure(error, CartQueryErrorStage.PhysicalResolve, -1)), inspections);
                }
                finally
                {
                    CultureInfo.CurrentCulture = priorCulture;
                    CultureInfo.CurrentUICulture = priorUiCulture;
                }
            }

            static CartPhysicalPreview WithInspection(CartPhysicalPreview value, CartInspectionSnapshot inspection)
                => new CartPhysicalPreview(value.TargetCarId, value.CarIdentity, value.EngineIdentity,
                    value.Build, value.StartingFuel, value.StartingFluids, inspection);
        }
    }
}
