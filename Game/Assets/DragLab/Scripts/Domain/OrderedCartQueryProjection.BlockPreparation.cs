using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    internal sealed class BlockPreparationChoice
    {
        internal readonly PartCategory Category;
        internal readonly string Source, Id;

        internal BlockPreparationChoice(PartCategory category, string source, string id)
        {
            Category = category;
            Source = source;
            Id = id;
        }
    }

    internal sealed class BlockPreparationResult
    {
        readonly BlockPreparationChoice[] choices;
        internal readonly string Owner, Error;
        internal readonly CartQueryErrorStage ErrorStage;
        internal readonly string ErrorType, ErrorParameterName;
        internal readonly int ErrorIndex;
        internal readonly CartQueryInput Lines;
        internal readonly int Total;
        internal bool Ready => Error == null && Proposed != null;
        internal readonly CartPhysicalPreview Current, Proposed;
        internal readonly CartHealthyInspectionPreview Healthy;
        internal readonly InspectionStatPresentation Stats;
        internal BlockPreparationChoice[] Choices => (BlockPreparationChoice[])choices.Clone();

        internal BlockPreparationResult(string owner, CartQueryInput lines, List<BlockPreparationChoice> choices,
            int total, string error, CartPhysicalPreview current, CartPhysicalPreview proposed,
            CartHealthyInspectionPreview healthy, InspectionStatPresentation stats, CartQueryFailure failure)
        {
            Owner = owner;
            Lines = lines;
            this.choices = choices.ToArray();
            Total = total;
            Error = failure?.ErrorMessage ?? error;
            Current = current;
            Proposed = proposed;
            Healthy = healthy;
            Stats = stats;
            ErrorStage = failure?.Stage ?? default;
            ErrorType = failure?.ErrorType;
            ErrorParameterName = failure?.ErrorParameterName;
            ErrorIndex = failure?.ErrorIndex ?? -1;
        }
    }

    internal static partial class OrderedCartQueryProjection
    {
        internal static BlockPreparationResult PrepareBlock(PlayerProfile owner, string carId,
            CartQueryLine source, CartQueryInput cart, BlockPreparationMode mode,
            IReadOnlyDictionary<PartCategory, BlockPartChoice> manual, ValuationPolicy policy,
            ReservedBuildContext reservations, CartQueryClockInput clock)
        {
            string prepOwner = source == null || source.IsNull
                ? null : "block/" + source.Action + "/" + (source.AssetId ?? source.DefinitionId);
            var choices = new List<BlockPreparationChoice>();
            List<PartCartLine> rows = null;
            CartQueryInput fullInput = null;
            CartPhysicalPreview current = null, proposed = null;
            CartHealthyInspectionPreview healthy = null;
            InspectionStatPresentation stats = null;
            CarInspection currentInspection = null, proposedInspection = null;
            int total = 0;
            string error = null;
            CartQueryFailure failure = null;
            var stage = CartQueryErrorStage.ApiRequest;
            int rowIndex = -1;
            try
            {
                if (owner == null) throw new ArgumentNullException(nameof(owner));
                if (source == null || source.IsNull) throw new ArgumentNullException(nameof(source));
                var manualCopy = mode == BlockPreparationMode.Manual && manual != null
                    ? manual.ToDictionary(pair => pair.Key, pair => pair.Value == null
                        ? null : new BlockPartChoice(pair.Value.Source, pair.Value.Id))
                    : null;

                using (var scope = new CartQueryOperationScope(owner))
                {
                    var car = scope.Owner.cars.Find(value => value.instanceId == carId)
                        ?? throw new InvalidOperationException("Car no longer exists.");
                    if (string.IsNullOrEmpty(car.engineAssemblyId))
                        throw new InvalidOperationException("Attach an owned engine before replacing its block.");
                    var catalog = scope.GetCatalog();
                    if (catalog.FindDefinition(source.DefinitionId)?.category != PartCategory.CylinderBlock)
                        throw new InvalidOperationException("Choose a compatible engine block.");
                    if (source.Quantity < 1 || source.Quantity > 99)
                        throw new InvalidOperationException("A block line holds 1–99 cores.");

                    stage = CartQueryErrorStage.PhysicalResolve;
                    using (var currentState = scope.OpenState())
                    {
                        var facts = BuildFacts(currentState, carId, catalog);
                        current = CapturePhysicalPreview(owner, currentState, carId, catalog, false, facts,
                            out currentInspection);
                    }

                    stage = CartQueryErrorStage.PhysicalRow;
                    rows = BuildBlockRows(cart, prepOwner, source, carId, ref rowIndex);
                    using (var seedState = scope.OpenState())
                    {
                        ReplayPreviewCartRows(owner, carId, CartQueryInput.Capture(rows), seedState, ref rowIndex);
                        stage = CartQueryErrorStage.PhysicalResolve;
                        ChooseBlockSupport(owner, car, seedState, catalog, mode, manualCopy, prepOwner,
                            rows, choices);
                    }

                    fullInput = CartQueryInput.Capture(rows);
                    var quote = EvaluateTotal(scope, carId, fullInput, reservations, policy, clock, false, false);
                    if (!quote.Success)
                    {
                        failure = new CartQueryFailure(quote.ErrorStage, quote.ErrorType,
                            quote.ErrorMessage, quote.ErrorParameterName, quote.ErrorIndex);
                    }
                    else
                    {
                        total = quote.Total;
                        stage = CartQueryErrorStage.PhysicalRow;
                        using (var finalState = scope.OpenState())
                        {
                            ReplayPreviewCartRows(owner, carId, fullInput, finalState, ref rowIndex);
                            stage = CartQueryErrorStage.PhysicalResolve;
                            var facts = BuildFacts(finalState, carId, catalog);
                            proposed = CapturePhysicalPreview(owner, finalState, carId, catalog, false, facts,
                                out proposedInspection);
                            healthy = CaptureHealthyPreview(finalState, carId, catalog, false, facts);
                            var readiness = facts.Input.Resolve(catalog);
                            if (!readiness.Drivable)
                                error = "Required components / faults: " + string.Join("; ", readiness.errors);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                failure = Failure(exception, stage, rowIndex);
            }

            if (current != null && proposed != null)
            {
                try
                {
                    stats = InspectionStatPresentation.Capture(carId, currentInspection, proposedInspection,
                        new InspectionStatRequest(InspectionStatViews.TuningSummary));
                }
                catch (Exception exception)
                {
                    if (error == null && failure == null)
                        failure = Failure(exception, CartQueryErrorStage.PhysicalResolve, -1);
                }
            }

            if (fullInput == null)
                fullInput = CartQueryInput.Capture(rows ?? Enumerable.Empty<PartCartLine>());
            return new BlockPreparationResult(prepOwner, fullInput, choices, total, error, current, proposed,
                healthy, stats, failure);
        }

        static List<PartCartLine> BuildBlockRows(CartQueryInput cart, string owner, CartQueryLine source,
            string carId, ref int rowIndex)
        {
            if (cart == null || cart.SourceWasNull) throw new ArgumentNullException("source");
            var rows = new List<PartCartLine>();
            for (int i = 0; i < cart.Count; i++)
            {
                rowIndex = i;
                var row = cart.RowAt(i).ToOwnedLine();
                if (row.preparationOwner == owner || BlockPreparation.Owner(row) == owner) continue;
                row.positions ??= new List<string>();
                rows.Add(row);
            }
            if (cart.HasCaptureError)
            {
                rowIndex = cart.CaptureErrorIndex;
                throw CapturedInputError(cart);
            }

            rowIndex = -1;
            var core = source.ToOwnedLine();
            core.positions ??= new List<string>();
            core.preparedBlock = true;
            core.preparationOwner = owner;
            core.install = core.action != CartAction.Move;
            if (core.action == CartAction.Move)
            {
                core.destination = InventoryKind.Car;
                core.destinationId = carId;
            }
            rows.Add(core);
            return rows;
        }

        static void ReplayPreviewCartRows(PlayerProfile owner, string carId, CartQueryInput input,
            CartApplyWorkingSet state, ref int rowIndex)
        {
            CartReservations.SameCart(owner, carId, input);
            bool matches = CartReservations.Matches(owner, carId, input);
            state.InitializePreviewCash(int.MaxValue / 2);
            state.SetUsingCartReservation(matches);
            try
            {
                OrderedCartApplyTransition.ApplyRows(state, carId, EnumerateRows(input), true, null);
            }
            catch
            {
                rowIndex = state.ErrorIndex;
                throw;
            }
            finally
            {
                state.SetUsingCartReservation(false);
            }
        }

        static void ChooseBlockSupport(PlayerProfile owner, OwnedCar car, CartApplyWorkingSet state,
            ICartCatalogRead catalog, BlockPreparationMode mode, IDictionary<PartCategory, BlockPartChoice> manual,
            string prepOwner, List<PartCartLine> rows, List<BlockPreparationChoice> choices)
        {
            var target = state.FindCarState(car.instanceId)
                ?? throw new InvalidOperationException("Car no longer exists.");
            var definitions = state.CarDefinitions(target).ToDictionary(pair => pair.Key, pair => pair.Value);
            var spec = catalog.Resolve(target.VehicleId, definitions, target.OwnedTuneCopy).spec;
            var recipe = catalog.Recipe(car.vehicleId);
            var categories = recipe.Keys.Where(category => (MechanicalCatalog.EngineSlot(category)
                || category == PartCategory.Controls) && category != PartCategory.CylinderBlock
                && (definitions.ContainsKey(category)
                    || !PartSemantics.Optional(category, spec, definitions, catalog.FindDefinition))).ToArray();
            var reserved = rows.Select(line => line.assetId).Where(id => id != null).ToHashSet(StringComparer.Ordinal);
            foreach (var category in categories)
            {
                bool required = !PartSemantics.Optional(category, spec, definitions, catalog.FindDefinition);
                var pending = rows.FirstOrDefault(line => BlockPreparation.Installs(line, car.instanceId)
                    && catalog.FindDefinition(line.definitionId)?.category == category);
                var fitted = car.installed.slots.Find(slot => slot.slot == category.ToString());
                var current = fitted == null ? null : owner.parts.Find(part => part.instanceId == fitted.partInstanceId);
                var choice = BlockPreparation.SelectChoice(mode, manual, category, pending, required,
                    recipe[category], current, spec, owner.parts, reserved, catalog.FindDefinition, catalog.Fits);
                choices.Add(new BlockPreparationChoice(category, choice.Source, choice.Id));
                BlockPreparation.AppendSupport(rows, category, choice, pending, current, owner.parts,
                    catalog.FindDefinition, car.instanceId, prepOwner, reserved);
            }
        }
    }
}
