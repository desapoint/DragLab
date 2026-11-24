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
            CartQueryInput input, ReservedBuildContext reservations, CartQueryOutputRequest output, ValuationPolicy policy)
            => PreparedCartPhysicalWork.Prepare(owner, carId, input, reservations, output, policy);

        internal sealed class PreparedCartPhysicalWork
        {
            sealed class InspectionJob
            {
                internal readonly DesktopInspectionSide Side;
                internal readonly InspectionBuild Build;
                internal readonly CarSimulation Simulation;
                internal bool CaptureSnapshot;

                internal InspectionJob(DesktopInspectionSide side, InspectionBuild build, CarSimulation simulation)
                {
                    Side = side;
                    Build = build;
                    Simulation = simulation;
                }
            }

            readonly CartQueryOutputRequest output;
            readonly CultureInfo culture, uiCulture;
            List<InspectionJob> jobs = new List<InspectionJob>(3);
            CartQueryPhysicalResult ownerResult;
            bool captureStats, reuseCurrentForStats;

            PreparedCartPhysicalWork(CartQueryOutputRequest output)
            {
                this.output = output;
                culture = CultureInfo.ReadOnly(CultureInfo.CurrentCulture);
                uiCulture = CultureInfo.ReadOnly(CultureInfo.CurrentUICulture);
            }

            internal static PreparedCartPhysicalWork Prepare(PlayerProfile owner, string carId, CartQueryInput input,
                ReservedBuildContext reservations, CartQueryOutputRequest output, ValuationPolicy policy)
            {
                var error = ValidateRequest(input, reservations, CartQueryPurpose.PhysicalOnly, output, false, false);
                if (error != null) throw error;
                var targets = output.TargetCarIds;
                if (targets == null || targets.Length != 1 || targets[0] != carId || !output.IncludeCurrent ||
                    !output.PresentationOnly || output.IncludeHealthyProposed || output.RunUnassistedProbe)
                    throw new ArgumentException("Prepared Cart presentation requires a single Current target and supports only static Current, No wear, and Planned output.", nameof(output));

                var work = new PreparedCartPhysicalWork(output);
                using var scope = new CartQueryOperationScope(owner, includeReadProvenance: false);
                work.ownerResult = EvaluatePhysical(scope, carId, input, reservations, output, policy, prepared: work);
                return work;
            }

            internal void Add(DesktopInspectionSide side, InspectionBuild build, CarSimulation simulation)
                => jobs.Add(new InspectionJob(side, build, simulation));

            internal void CaptureSnapshot(DesktopInspectionSide side)
            {
                var job = jobs[jobs.Count - 1];
                if (job.Side != side) throw new InvalidOperationException("Prepared Cart inspection sides are out of order.");
                job.CaptureSnapshot = true;
            }

            internal void CaptureStats(bool reuseCurrent)
            {
                captureStats = true;
                reuseCurrentForStats = reuseCurrent;
            }

            internal Task<CartQueryPhysicalResult> StartCalculation()
            {
                var batch = Interlocked.Exchange(ref jobs, null);
                if (batch == null) throw new InvalidOperationException("Prepared Cart inspection was already started.");
                var metadata = ownerResult;
                ownerResult = null;
                var request = output;
                var format = culture;
                var errorFormat = uiCulture;
                bool projectStats = captureStats;
                bool shareCurrent = reuseCurrentForStats;
                return Task.Run(() => Calculate(batch, metadata, request, format, errorFormat, projectStats, shareCurrent));
            }

            static CartQueryPhysicalResult Calculate(List<InspectionJob> batch, CartQueryPhysicalResult metadata,
                CartQueryOutputRequest output, CultureInfo culture, CultureInfo uiCulture, bool captureStats,
                bool reuseCurrentForStats)
            {
                var priorCulture = CultureInfo.CurrentCulture;
                var priorUiCulture = CultureInfo.CurrentUICulture;
                try
                {
                    CultureInfo.CurrentCulture = culture;
                    CultureInfo.CurrentUICulture = uiCulture;
                    var inspections = new CarInspection[3];
                    var snapshots = new CartInspectionSnapshot[3];
                    // Owner reads can discover a later failure before the deferred calculations run.
                    // Complete each reached calculation and its snapshot in original query order.
                    foreach (var job in batch)
                    {
                        var inspection = CarInspection.CalculatePrepared(job.Build, job.Simulation, false);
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
                    if (!metadata.Success) return metadata;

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

                    return new CartQueryPhysicalResult(applyResult: metadata.ApplyResult, current: current,
                        proposed: proposed, healthyCurrent: healthy, dependencies: metadata.ReadProvenance, stats: stats);
                }
                catch (Exception error)
                {
                    return new CartQueryPhysicalResult(Failure(error, CartQueryErrorStage.PhysicalResolve, -1));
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
