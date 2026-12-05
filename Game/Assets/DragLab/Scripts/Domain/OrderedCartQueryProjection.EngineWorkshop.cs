using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    internal enum EngineWorkshopPreviewView { Detail, Swap, PartMove }
    internal enum EngineWorkshopPreviewStage
    {
        None, CartCapture, Total, CartApply, Swap, Readiness, Proposed, Healthy, Stats
    }

    internal sealed class EngineWorkshopPreviewResult
    {
        readonly CartApplyPartSnapshot[] retainedParts;
        readonly string[] readinessErrors;
        internal readonly bool NoTarget;
        internal readonly string TargetCarId, RequestedEngineId, CartCarId;
        internal readonly int? Total;
        internal readonly CartPhysicalPreview Current, Proposed;
        internal readonly CartHealthyInspectionPreview Healthy;
        internal readonly InspectionStatPresentation Stats;
        internal readonly CartApplyEngineSnapshot IncomingEngine, RetainedEngine;
        internal readonly bool? Drivable;
        internal readonly CartQueryFailure Failure;
        internal readonly EngineWorkshopPreviewStage Stage;
        internal CartApplyPartSnapshot[] RetainedParts => (CartApplyPartSnapshot[])retainedParts.Clone();
        internal string[] ReadinessErrors => readinessErrors == null
            ? Array.Empty<string>() : (string[])readinessErrors.Clone();

        internal EngineWorkshopPreviewResult(bool noTarget, string targetCarId, string requestedEngineId,
            string cartCarId, int? total, CartPhysicalPreview current, CartPhysicalPreview proposed,
            CartHealthyInspectionPreview healthy, InspectionStatPresentation stats,
            CartApplyEngineSnapshot incomingEngine, CartApplyEngineSnapshot retainedEngine,
            IEnumerable<CartApplyPartSnapshot> retainedParts, bool? drivable,
            IEnumerable<string> readinessErrors, CartQueryFailure failure, EngineWorkshopPreviewStage stage)
        {
            NoTarget = noTarget; TargetCarId = targetCarId; RequestedEngineId = requestedEngineId;
            CartCarId = cartCarId; Total = total; Current = current; Proposed = proposed; Healthy = healthy;
            Stats = stats; IncomingEngine = incomingEngine; RetainedEngine = retainedEngine;
            this.retainedParts = retainedParts == null
                ? Array.Empty<CartApplyPartSnapshot>() : retainedParts.ToArray();
            Drivable = drivable; this.readinessErrors = readinessErrors?.ToArray();
            Failure = failure; Stage = stage;
        }
    }

    internal static partial class OrderedCartQueryProjection
    {
        internal static EngineWorkshopPreviewResult PreviewEngineWorkshop(PlayerProfile owner,
            string engineId, string targetCarId, CartQueryInput cart, ReservedBuildContext reservations,
            CartQueryClockInput totalClock, EngineWorkshopPreviewView view, IndividualMemberInstallation memberInstallation = null)
        {
            if (targetCarId == null)
                return EmptyEnginePreview(true, targetCarId, engineId, null, EngineWorkshopPreviewStage.None);

            var input = cart == null || cart.SourceWasNull
                ? CartQueryInput.Capture(Array.Empty<PartCartLine>()) : cart;
            if (input.HasCaptureError)
            {
                var failure = new CartQueryFailure(CartQueryErrorStage.ApiRequest,
                    input.CaptureErrorTypeName, input.CaptureErrorMessage,
                    input.CaptureErrorParameterName, input.CaptureErrorIndex);
                return EmptyEnginePreview(false, targetCarId, engineId, null,
                    EngineWorkshopPreviewStage.CartCapture, failure);
            }

            int? total = null;
            string cartCarId = null;
            CartPhysicalPreview current = null, proposed = null;
            CartHealthyInspectionPreview healthy = null;
            InspectionStatPresentation stats = null;
            CartApplyEngineSnapshot incoming = null, retained = null;
            CartApplyPartSnapshot[] retainedParts = null;
            bool? drivable = null;
            string[] readinessErrors = Array.Empty<string>();
            CarInspection currentInspection = null, proposedInspection = null;
            EngineWorkshopPreviewStage stage = EngineWorkshopPreviewStage.None;
            CartQueryFailure operationFailure = null;
            var queryStage = CartQueryErrorStage.ApiRequest;
            var rowIndex = -1;

            try
            {
                if (owner == null) throw new ArgumentNullException(nameof(owner));
                if (!Enum.IsDefined(typeof(EngineWorkshopPreviewView), view))
                    throw new ArgumentOutOfRangeException(nameof(view));
                if (reservations == null) throw new ArgumentNullException(nameof(reservations));

                using (var scope = new CartQueryOperationScope(owner))
                {
                    var actualOwner = scope.Owner;
                    var catalog = scope.GetCatalog();

                    // Detail asks the owned-car cache for Current before entering Preview.
                    // A missing engine or an unavailable inspection simply omits Current.
                    if (view != EngineWorkshopPreviewView.Swap)
                        CaptureOriginalEngineCurrent(actualOwner, scope, targetCarId, catalog,
                            out current, out currentInspection);

                    if (input.Count > 0)
                    {
                        stage = EngineWorkshopPreviewStage.Total;
                        queryStage = CartQueryErrorStage.TotalSetup;
                        var selected = actualOwner.SelectedCar;
                        cartCarId = selected.instanceId;
                        var totalResult = EvaluateTotal(scope, cartCarId, input, reservations,
                            null, totalClock, validateBlocks: true, includeOwnerReservation: false);
                        if (!totalResult.Success)
                        {
                            operationFailure = new CartQueryFailure(totalResult.ErrorStage,
                                totalResult.ErrorType, totalResult.ErrorMessage,
                                totalResult.ErrorParameterName, totalResult.ErrorIndex);
                            return MakeEngineResult();
                        }
                        total = totalResult.Total;
                    }

                    using (var state = scope.OpenState())
                    {
                        QueryBuildFacts proposedFacts = null;
                        if (memberInstallation != null)
                        {
                            if (input.Count != 0 || memberInstallation.Engine?.instanceId != engineId ||
                                !memberInstallation.MatchesTopology(actualOwner))
                                throw new InvalidOperationException("The stored component changed. Reopen its preview.");
                            var part = state.FindPart(CartApplyIdentityRef.Existing(memberInstallation.LivePart.instanceId));
                            if (part == null) throw new InvalidOperationException("Stored fitted part no longer exists.");
                            state.EditPart(part).condition = memberInstallation.AfterPart.condition;
                        }
                        if (input.Count > 0)
                        {
                            stage = EngineWorkshopPreviewStage.CartApply;
                            queryStage = CartQueryErrorStage.PhysicalRow;
                            rowIndex = -1;
                            ReplayPreviewCartRows(actualOwner, cartCarId, input, state, ref rowIndex);
                        }

                        stage = EngineWorkshopPreviewStage.Swap;
                        queryStage = CartQueryErrorStage.PhysicalSetup;
                        rowIndex = -1;
                        var requested = state.FindEngine(engineId)
                            ?? throw new InvalidOperationException("Engine no longer exists.");
                        string retainedId = null;
                        if (requested.ParentVehicleId != targetCarId)
                        {
                            var stored = InstalledPartTransition.Stored(state, engineId);
                            var target = InstalledPartTransition.MutableCar(state, targetCarId);
                            if (!InstalledEngineTransition.Fits(stored.VehicleDefinitionId, target.VehicleId))
                                throw new InvalidOperationException("Engine mounts are incompatible with this chassis.");
                            if (!string.IsNullOrEmpty(target.EngineAssemblyId))
                            {
                                retainedId = target.EngineAssemblyId;
                                InstalledEngineTransition.Detach(state, targetCarId, catalog);
                            }
                            InstalledEngineTransition.Attach(state, engineId, targetCarId, catalog);
                        }

                        requested = state.FindEngine(engineId)
                            ?? throw new InvalidOperationException("Engine no longer exists.");
                        incoming = SnapshotEngine(actualOwner, state, requested);
                        if (retainedId != null)
                        {
                            var retainedState = state.FindEngine(retainedId)
                                ?? throw new InvalidOperationException("Stored engine no longer exists.");
                            retained = SnapshotEngine(actualOwner, state, retainedState);
                            retainedParts = SnapshotEngineParts(actualOwner, state, retainedState);
                        }

                        if (view == EngineWorkshopPreviewView.Swap)
                        {
                            stage = EngineWorkshopPreviewStage.Readiness;
                            queryStage = CartQueryErrorStage.PhysicalResolve;
                            proposedFacts = BuildFacts(state, targetCarId, catalog);
                            var readiness = proposedFacts.Input.Resolve(catalog);
                            drivable = readiness.Drivable;
                            readinessErrors = readiness.errors.ToArray();
                        }

                        if (view == EngineWorkshopPreviewView.Swap)
                            CaptureOriginalEngineCurrent(actualOwner, scope, targetCarId, catalog,
                                out current, out currentInspection);

                        stage = EngineWorkshopPreviewStage.Proposed;
                        queryStage = CartQueryErrorStage.PhysicalResolve;
                        var facts = proposedFacts ?? BuildFacts(state, targetCarId, catalog);
                        proposed = CapturePhysicalPreview(actualOwner, state, targetCarId, catalog,
                            false, facts, out proposedInspection);

                        stage = EngineWorkshopPreviewStage.Healthy;
                        healthy = CaptureHealthyPreview(state, targetCarId, catalog, false, facts);

                        stage = EngineWorkshopPreviewStage.Stats;
                        var request = new InspectionStatRequest(view == EngineWorkshopPreviewView.Detail
                            ? InspectionStatViews.TuningSummary | InspectionStatViews.Full
                            : InspectionStatViews.TuningSummary);
                        stats = currentInspection == null
                            ? InspectionStatPresentation.Capture(targetCarId, proposedInspection, null, request)
                            : InspectionStatPresentation.Capture(targetCarId, currentInspection, proposedInspection, request);
                    }
                }
            }
            catch (Exception error)
            {
                operationFailure = Failure(error, queryStage, rowIndex);
            }

            return MakeEngineResult();

            EngineWorkshopPreviewResult MakeEngineResult()
                => new EngineWorkshopPreviewResult(false, targetCarId, engineId, cartCarId, total,
                    current, proposed, healthy, stats, incoming, retained, retainedParts,
                    drivable, readinessErrors, operationFailure, operationFailure == null
                        ? EngineWorkshopPreviewStage.None : stage);
        }

        static EngineWorkshopPreviewResult EmptyEnginePreview(bool noTarget, string targetCarId,
            string engineId, string cartCarId, EngineWorkshopPreviewStage stage,
            CartQueryFailure failure = null)
            => new EngineWorkshopPreviewResult(noTarget, targetCarId, engineId, cartCarId, null,
                null, null, null, null, null, null, null, null, null, failure, stage);

        static void CaptureOriginalEngineCurrent(PlayerProfile owner, CartQueryOperationScope scope,
            string carId, ICartCatalogRead catalog, out CartPhysicalPreview current,
            out CarInspection inspection)
        {
            current = null; inspection = null;
            try
            {
                var liveCar = owner.cars.Find(value => value.instanceId == carId);
                if (liveCar == null || string.IsNullOrEmpty(liveCar.engineAssemblyId)) return;
                using (var state = scope.OpenState())
                {
                    var facts = BuildFacts(state, carId, catalog);
                    current = CapturePhysicalPreview(owner, state, carId, catalog, false, facts,
                        out inspection);
                }
            }
            catch
            {
                current = null; inspection = null;
            }
        }

        static CartApplyEngineSnapshot SnapshotEngine(PlayerProfile owner, CartApplyWorkingSet state,
            PartMoveEngineState engine)
        {
            int ordinal = owner.engines.FindIndex(value => value.instanceId == engine.Id);
            return new CartApplyEngineSnapshot(state.IdentityFromOwnedField(engine.Id), false,
                ordinal, -1, engine.SnapshotCopy(), state.IdentityFromOwnedField);
        }

        static CartApplyPartSnapshot[] SnapshotEngineParts(PlayerProfile owner, CartApplyWorkingSet state,
            PartMoveEngineState engine)
        {
            var changed = state.ChangedPartSnapshots().ToDictionary(value => value.Identity);
            var capture = new CartApplyCaptureContext();
            var result = new List<CartApplyPartSnapshot>();
            foreach (var binding in engine.Bindings)
            {
                if (binding == null) continue;
                var identity = state.IdentityFromOwnedField(binding.partInstanceId);
                var part = identity.IsVirtual ? state.FindPart(identity)
                    : state.FindPartReadOnly(binding.partInstanceId);
                if (part == null)
                    throw new InvalidOperationException("Engine contains an unresolved installed-part binding.");
                int sourceOrdinal = owner.parts.FindIndex(value => value.instanceId == binding.partInstanceId);
                int insertionOrdinal = -1;
                if (changed.TryGetValue(identity, out var delta))
                {
                    sourceOrdinal = delta.SourceOrdinal;
                    insertionOrdinal = delta.InsertionOrdinal;
                }
                result.Add(new CartApplyPartSnapshot(identity, false, sourceOrdinal,
                    insertionOrdinal, part, state.IdentityFromOwnedField, capture));
            }
            return result.ToArray();
        }
    }
}
