using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    internal enum DesktopInspectionSide { Current, Proposed, Healthy }

    internal sealed class DesktopInspectionPreparation
    {
        readonly InspectionBuild[] inputs = new InspectionBuild[3];
        readonly CarInspectionPresentation[] display = new CarInspectionPresentation[3];
        readonly int ownerThread = Thread.CurrentThread.ManagedThreadId;
        internal CartQueryFailure Failure { get; }
        internal CarInspectionPresentation Current => display[(int)DesktopInspectionSide.Current];
        internal CarInspectionPresentation Proposed => display[(int)DesktopInspectionSide.Proposed];
        internal CarInspectionPresentation Healthy => display[(int)DesktopInspectionSide.Healthy];
        internal bool CurrentHasWear => inputs[0] != null && HasWear(inputs[0]);
        internal CarVisualSetup VisibleSetup { get; private set; }

        internal DesktopInspectionPreparation(CartQueryFailure failure = null) { Failure = failure; }

        internal void Add(DesktopInspectionSide side, CarInspection inspection, InspectionBuild input)
        {
            if (!input.build.spec.hasInstalledParts)
                throw new InvalidOperationException("A desktop probe requires detached fitted definitions.");
            int index = (int)side;
            // The query built this graph from detached fitted records and resolved definitions.
            // No catalog reader, working set or profile leaves the owner-thread query.
            inputs[index] = input;
            display[index] = CarInspectionPresentation.Capture(inspection);
            if (side != DesktopInspectionSide.Healthy)
                VisibleSetup = CarVisualSetup.Capture(input.build.spec, input.build.tune);
        }

        internal static bool HasWear(InspectionBuild input)
            => input.components.Any(p => p.condition.health < .9999f || p.condition.failed ||
                p.condition.deposits > .001 || p.condition.leakSeverity > .001 || p.condition.adjustmentError > .001 ||
                p.condition.clutchOilCondition < .9999 ||
                p.condition.elements.Any(e => e.health < .9999f || e.fault != ElementFault.None) ||
                p.condition.tires.Any(t => TireDynamics.RemainingHealth(t) < .9999f || t.Failed));

        // Call once, after the existing debounce on the owner. Completion is only a
        // value result. The runtime owner checks its current view and dependencies before using it.
        internal Task<DesktopInspectionProbeResult> StartProbe()
        {
            if (Thread.CurrentThread.ManagedThreadId != ownerThread)
                throw new InvalidOperationException("Prepare the driving probe on its owning thread.");
            if (Current == null || inputs[0] == null)
                throw new InvalidOperationException("The driving probe has no prepared inputs.");
            var work = new ProbeWork(inputs[0], inputs[1], inputs[2]);
            Array.Clear(inputs, 0, inputs.Length);
            return Task.Run(work.Run);
        }

        sealed class ProbeWork
        {
            readonly ProbeInput current, proposed, healthy;
            internal ProbeWork(InspectionBuild current, InspectionBuild proposed, InspectionBuild healthy)
            {
                this.current = new ProbeInput(current);
                this.proposed = proposed == null ? null : new ProbeInput(proposed);
                this.healthy = healthy == null ? null : new ProbeInput(healthy);
            }
            internal DesktopInspectionProbeResult Run()
                => new DesktopInspectionProbeResult(current.Run(), proposed?.Run(), healthy?.Run());
        }

        sealed class ProbeInput
        {
            readonly InspectionBuild source;
            readonly CarSimulation simulation;
            internal ProbeInput(InspectionBuild source)
            {
                this.source = source;
                simulation = CarInspection.PrepareCar(source);
            }
            internal CarInspectionPresentation Run()
                => CarInspectionPresentation.Capture(CarInspection.CalculatePrepared(source, simulation));
        }
    }

    internal sealed class DesktopInspectionProbeResult
    {
        internal readonly CarInspectionPresentation Current, Proposed, Healthy;
        internal DesktopInspectionProbeResult(CarInspectionPresentation current,
            CarInspectionPresentation proposed, CarInspectionPresentation healthy)
        {
            Current = current;
            Proposed = proposed;
            Healthy = healthy;
        }
    }

    internal static partial class OrderedCartQueryProjection
    {
        internal static DesktopInspectionPreparation PrepareDesktopInspection(PlayerProfile owner, string carId,
            CartQueryInput input, ReservedBuildContext reservations, ValuationPolicy policy, bool includeProposed)
        {
            var output = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: includeProposed);
            var requestError = ValidateRequest(input, reservations, CartQueryPurpose.PhysicalOnly, output, false, false);
            if (requestError != null) throw requestError;
            var preparation = new DesktopInspectionPreparation();
            using (var scope = new CartQueryOperationScope(owner))
            {
                var result = EvaluatePhysical(scope, carId, input, reservations, output, policy, preparation);
                if (result.Success) return preparation;
                return new DesktopInspectionPreparation(new CartQueryFailure(result.ErrorStage, result.ErrorType,
                    result.ErrorMessage, result.ErrorParameterName, result.ErrorIndex));
            }
        }
    }
}
