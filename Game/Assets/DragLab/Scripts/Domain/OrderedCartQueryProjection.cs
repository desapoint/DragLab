using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using QueryPhase = DragLab.Domain.Mechanics.CartQueryWorkTiming.Phase;

namespace DragLab.Domain.Mechanics
{
    internal enum CartQueryPurpose { TotalOnly, FeeOnly, PhysicalOnly, Combined }

    internal enum CartQueryCheckOperation
    {
        Total, TotalSaleValidation, TotalBlockResolve, Fee, FeeLedger, FeeTake,
        Physical, PhysicalCalculation, PhysicalProbe
    }

    // Carries a captured validation failure without retaining the original exception.
    // Query boundaries translate these owned strings into their mode-local result.
    internal static partial class OrderedCartQueryProjection
    {
        static bool UsesCachedTireView(ComponentCondition condition)
        {
            var elements = condition == null ? null : condition.elements;
            return elements != null && elements.Length == 4
                && !(elements is TireCondition[])
                && elements.All(element => element is TireCondition);
        }

        internal static PartInstance QueryTirePart(PartInstance part)
            => part != null && UsesCachedTireView(part.condition) ? part.Copy() : part;

        internal static string ValidatePartForQuery(PartInstance part)
            => QueryTirePart(part).Validate();

        internal static string ValidateConditionForQuery(ComponentCondition condition)
            => (UsesCachedTireView(condition) ? condition.Copy() : condition).Validate();

        internal static TireCondition[] ReadQueryTires(ComponentCondition condition)
        {
            if (!UsesCachedTireView(condition))
                return condition.tires;
            var elements = condition.elements;
            return new[] {
                (TireCondition)elements[0], (TireCondition)elements[1],
                (TireCondition)elements[2], (TireCondition)elements[3]
            };
        }

        internal static CartQueryResult Evaluate(PlayerProfile owner, string carId, CartQueryInput input,
            ReservedBuildContext reservations, CartQueryPurpose purpose, CartQueryOutputRequest output,
            ValuationPolicy policy, CartQueryClockInput clock, bool validateBlocks, bool includeOwnerReservation,
            bool includeReadProvenance = true, bool trustTypedVehicleListingsProof = false,
            CartInspectionMemo inspectionMemo = null, bool useSparseTotalLedger = false, bool includeHeldWithoutShelf = false)
        {
            var requestError = ValidateRequest(input, reservations, purpose, output, validateBlocks,
                includeOwnerReservation);
            if (requestError != null)
                return new CartQueryResult(purpose, new CartQueryRequestError(requestError));

            using (var scope = new CartQueryOperationScope(owner, includeReadProvenance, trustTypedVehicleListingsProof))
            {
                switch (purpose)
                {
                    case CartQueryPurpose.TotalOnly:
                        return new CartQueryResult(purpose, totalResult: EvaluateTotal(scope, carId, input,
                            reservations, policy, clock, validateBlocks, includeOwnerReservation,
                            useSparseTotalLedger, includeHeldWithoutShelf));
                    case CartQueryPurpose.FeeOnly:
                        return new CartQueryResult(purpose, feeResult: EvaluateFee(scope, carId, input));
                    case CartQueryPurpose.PhysicalOnly:
                        return new CartQueryResult(purpose, physicalResult: EvaluatePhysical(scope, carId,
                            input, reservations, output, policy, inspectionMemo: inspectionMemo));
                    case CartQueryPurpose.Combined:
                        var total = EvaluateTotal(scope, carId, input, reservations, policy, clock,
                            validateBlocks, includeOwnerReservation);
                        var fee = EvaluateFee(scope, carId, input);
                        var physical = EvaluatePhysical(scope, carId, input, reservations, output, policy);
                        return new CartQueryResult(purpose, totalResult: total, feeResult: fee,
                            physicalResult: physical);
                    default:
                        // ValidateRequest rejects undefined enum values before any scope is created.
                        throw new InvalidOperationException("Validated query purpose was not dispatched.");
                }
            }
        }

        // Checkout acceptance may keep one owner-thread operation scope open across
        // freshness checks, total evaluation and payment. Preserve Evaluate's
        // request-only preflight so invalid requests never touch that scope.
        internal static CartQueryResult EvaluateCheckoutTotal(CartQueryOperationScope scope, string carId,
            CartQueryInput input, ReservedBuildContext reservations, ValuationPolicy policy,
            CartQueryClockInput clock)
        {
            var requestError = ValidateRequest(input, reservations, CartQueryPurpose.TotalOnly,
                CartQueryOutputRequest.None, validateBlocks: true, includeOwnerReservation: false);
            if (requestError != null)
                return new CartQueryResult(CartQueryPurpose.TotalOnly, new CartQueryRequestError(requestError));

            if (scope == null) throw new ArgumentNullException(nameof(scope));
            return new CartQueryResult(CartQueryPurpose.TotalOnly, totalResult: EvaluateTotal(scope,
                carId, input, reservations, policy, clock, validateBlocks: true,
                includeOwnerReservation: false, useSparseTotalLedger: true, includeHeldWithoutShelf: true));
        }

        internal static CartQueryTotalResult EvaluateTotal(CartQueryOperationScope scope, string carId,
            CartQueryInput input, ReservedBuildContext reservations, ValuationPolicy suppliedPolicy,
            CartQueryClockInput clock, bool validateBlocks, bool includeOwnerReservation,
            bool useSparseTotalLedger = false, bool includeHeldWithoutShelf = false)
        {
            CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.Total);
            var stage = CartQueryErrorStage.TotalSetup;
            var index = -1;
            CartApplyWorkingSet moveState = null;
            CartApplyWorkingSet readState = null;
            CartApplyWorkingSet blockState = null;
            ScopedMarketReadSet market = null;
            Func<long> provider = clock.CaptureDefaultNowAtLegacyPoint;
            try
            {
                var owner = scope.Owner;
                var fence = scope.CreateFence();
                fence.PinReference("owner", "profile", () => scope.Owner);
                var car = owner.cars.Find(value => value.instanceId == carId);
                EngineRebuilds.RequireAvailable(car);
                fence.PinReference("car", "target", () => owner.cars.Find(value => value.instanceId == carId));
                fence.PinValue("car", "instance-id", () => car.instanceId);
                fence.PinValue("car", "vehicle-id", () => car.vehicleId);
                fence.PinValue("car", "garage-job-id", () => car.garageJobId);
                fence.PinValue("car", "rebuild-active", () => car.engineRebuild != null && car.engineRebuild.active);
                if (input.SourceWasNull) throw new ArgumentNullException("source");
                if (input.HasCaptureError)
                {
                    index = input.CaptureErrorIndex;
                    throw CapturedInputError(input);
                }
                if (input.Count < 1 || input.Count > 100)
                    throw new InvalidOperationException("Cart needs 1–100 distinct offers.");

                var policy = suppliedPolicy ?? ValuationPolicy.Defaults();
                long effectiveNowTicks;
                var clockProvenance = CartQueryClockReadProvenance.SuppliedNonzero;
                if (clock.RequestedNowTicks != 0)
                    effectiveNowTicks = clock.RequestedNowTicks;
                else
                {
                    stage = CartQueryErrorStage.TotalDefaultTime;
                    if (provider == null)
                        return TotalFailure(new CartQueryFailure(stage, "MissingCapturedTime",
                            "No captured time or default-time provider was supplied.", null, -1));
                    effectiveNowTicks = provider();
                    clockProvenance = CartQueryClockReadProvenance.CallerProvider;
                    provider = null;
                    stage = CartQueryErrorStage.TotalSetup;
                }

                bool matches = CartReservations.Matches(owner, carId, input);
                fence.PinReservations(owner, carId, matches, includeOwnerReservation);
                bool useReserved = matches || includeOwnerReservation && owner.inventory.cart?.carId == carId;
                var catalog = scope.GetCatalog();
                scope.PinCatalog(fence);
                using (market = scope.OpenTotalMarket(catalog))
                {
                    ScopedMarketReadSet.ScopedSupplyLedger ledger;
                    using (CartQueryWorkTiming.Measure(QueryPhase.TotalMarketSetup))
                    {
                        ledger = useSparseTotalLedger || includeHeldWithoutShelf
                            ? market.OpenTotalLedger(input, useReserved, includeHeldWithoutShelf) :
                            market.OpenDefaultLedger(useReserved);
                        scope.PinCatalog(fence);
                        fence.PinMarket(owner);
                    }
                    var usedIds = new HashSet<string>(StringComparer.Ordinal);
                    var newOfferIds = new HashSet<string>(StringComparer.Ordinal);
                    var positions = new HashSet<string>(StringComparer.Ordinal);
                    var slots = new HashSet<PartCategory>();
                    var moveSlots = new HashSet<string>(StringComparer.Ordinal);
                    var purchases = new List<CartQueryPurchaseRow>();
                    var sales = new List<CartQuerySaleRow>();
                    var deltas = new Dictionary<int, CartApplySupplyDelta>();
                    var blockChecks = new List<CartQueryBlockCheck>();
                    CartQuerySalePriceView salePrices = null;
                    int total = 0;
                    var carState = default(PartMoveCarState);

                    for (int rowIndex = 0; rowIndex < input.Count; rowIndex++)
                    {
                        var line = input.RowAt(rowIndex);
                        index = rowIndex;
                        stage = CartQueryErrorStage.TotalRow;
                        var definition = line.IsNull ? null : catalog.FindDefinition(line.DefinitionId);
                        scope.PinCatalog(fence);
                        if (line.IsNull || !Enum.IsDefined(typeof(CartAction), line.Action) ||
                            line.Quantity < 1 || line.Quantity > 99)
                            throw new InvalidOperationException("Invalid cart action or quantity.");

                        if (line.Action == CartAction.SellPart || line.Action == CartAction.SellUnit)
                        {
                            if (line.Quantity != 1 || !usedIds.Add(line.AssetId))
                                throw new InvalidOperationException("Owned item may be used only once in a cart.");
                            if (salePrices == null)
                            {
                                CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.TotalSaleValidation);
                                salePrices = Valuations.CreateQuerySalePriceView(owner, policy, "wholesale",
                                    effectiveNowTicks, catalog, catalog, reservations, scope);
                            }
                            int rounded = salePrices.DisplayLooseTotal(
                                line.Action == CartAction.SellUnit ? ValuationKind.LooseElement : ValuationKind.LoosePart,
                                line.AssetId);
                            total = checked(total - rounded);
                            sales.Add(new CartQuerySaleRow(rowIndex, line.Action, line.AssetId,
                                line.Action == CartAction.SellUnit, rounded));
                            continue;
                        }

                        if (line.Action == CartAction.Move)
                        {
                            if (line.Quantity != 1 || !usedIds.Add(line.AssetId))
                                throw new InvalidOperationException("Duplicate move or invalid quantity.");
                            if (moveState == null) moveState = scope.OpenState();
                            SharedInventory.Move(moveState, line.AssetId, line.Destination, line.DestinationId);
                            var moved = owner.parts.Find(item => item.instanceId == line.AssetId);
                            if (moved != null && line.Destination == InventoryKind.Car && line.DestinationId == carId &&
                                !slots.Add(catalog.FindDefinition(moved.definitionId).category))
                                throw new InvalidOperationException("Conflicting slot installations.");
                            if (moved != null && line.Destination != InventoryKind.Storage &&
                                !moveSlots.Add(line.Destination + "/" + line.DestinationId + "/" +
                                    catalog.FindDefinition(moved.definitionId).category))
                                throw new InvalidOperationException("Conflicting destination slot installations.");
                            continue;
                        }

                        if (definition == null || definition.price < 0 ||
                            line.Install && !catalog.FitsModel(car.vehicleId, definition) ||
                            owner.reputation < definition.reputationRequired)
                            throw new InvalidOperationException("Unavailable/incompatible cart offer or reputation.");
                        fence.PinValue("owner", "reputation", () => owner.reputation);
                        fence.PinReference("catalog-definition", definition.id, () => catalog.FindDefinition(definition.id));
                        fence.PinValue("catalog-definition", definition.id + "/price", () => definition.price);
                        fence.PinValue("catalog-definition", definition.id + "/reputation", () => definition.reputationRequired);

                        int price = InventoryPricing.NewSet(definition);
                        bool unit = line.Action == CartAction.NewUnits;
                        DealerStock used = null;
                        if (line.Action == CartAction.BuyUsed)
                        {
                            used = owner.inventory.dealer.Find(stock => stock.Id == line.AssetId);
                            if (used == null || !(used.IsPart || used.IsUnit) || used.DefinitionId != definition.id ||
                                line.Quantity != 1 || !usedIds.Add(line.AssetId))
                                throw new InvalidOperationException("Used stock unavailable or used twice.");
                            unit = used.IsUnit;
                            if (unit && line.Role != used.unit.element.role)
                                throw new InvalidOperationException("Used unit role changed.");
                            price = InventoryPricing.BuyUsed(used, policy);
                        }
                        else if (!newOfferIds.Add(line.Action + "/" + definition.id + "/" + line.Role))
                            throw new InvalidOperationException("Duplicate new offer.");

                        if (unit)
                        {
                            if (readState == null) readState = scope.OpenState();
                            if (carState == null) carState = readState.FindCarState(carId);
                            if (!InventoryUnits.Roles(readState, carState, definition).Contains(line.Role))
                                throw new InvalidOperationException("This offer has no individually modeled units of that type.");
                            int count = line.Action == CartAction.NewUnits
                                ? InventoryUnits.Count(readState, carState, definition)
                                : 0;
                            if (line.Action == CartAction.NewUnits)
                                price = InventoryPricing.NewUnit(definition, count);
                            if (line.Install)
                            {
                                var requestedPositions = line.Positions;
                                if (requestedPositions == null || requestedPositions.Length == 0 ||
                                    requestedPositions.Length > line.Quantity ||
                                    requestedPositions.Any(position => !InventoryUnits.Positions(readState, carState,
                                        definition.id, line.Role).Contains(position) ||
                                        !positions.Add(position)))
                                    throw new InvalidOperationException("Select unique fitted positions for installed units, matching the fitted specification. Unselected extras remain loose.");
                            }
                            if (line.Action == CartAction.BuyUsed)
                                total = checked(total + checked(price * line.Quantity));
                            else
                                total = checked(total + TakeTotalLedger(ledger, market, definition, true, count,
                                    price, line.Quantity, rowIndex, line, purchases, deltas));
                        }
                        else
                        {
                            if (line.Install && !slots.Add(definition.category))
                                throw new InvalidOperationException("Only one cart offer can install in each slot. Other offers may be bought as spares.");
                            if (line.Action == CartAction.BuyUsed)
                                total = checked(total + checked(price * line.Quantity));
                            else
                            {
                                if (readState == null) readState = scope.OpenState();
                                if (carState == null) carState = readState.FindCarState(carId);
                                int count = InventoryUnits.Count(readState, carState, definition);
                                total = checked(total + TakeTotalLedger(ledger, market, definition, false,
                                    count, price, line.Quantity, rowIndex, line, purchases, deltas));
                            }
                        }
                    }

                    stage = CartQueryErrorStage.TotalPostpass;
                    index = -2;
                    foreach (var category in slots)
                    {
                        bool mixed = false;
                        for (int rowIndex = 0; rowIndex < input.Count; rowIndex++)
                        {
                            var line = input.RowAt(rowIndex);
                            if (!line.Install || !(line.Action == CartAction.NewUnits ||
                                line.Action == CartAction.BuyUsed && owner.inventory.dealer.Any(stock =>
                                    stock.Id == line.AssetId && stock.IsUnit))) continue;
                            var definition = catalog.FindDefinition(line.DefinitionId);
                            if (definition.category == category) { mixed = true; break; }
                        }
                        if (mixed)
                            throw new InvalidOperationException("Choose a complete set or individual replacements for a slot, not both.");
                    }

                    if (validateBlocks)
                    {
                        var blocks = new List<CartQueryLine>();
                        for (int rowIndex = 0; rowIndex < input.Count; rowIndex++)
                        {
                            var line = input.RowAt(rowIndex);
                            var blockDefinition = catalog.FindDefinition(line.DefinitionId);
                            if (blockDefinition?.category != PartCategory.CylinderBlock ||
                                !(line.Install || line.Action == CartAction.Move && line.Destination == InventoryKind.Car))
                                continue;
                            string targetId = line.Action == CartAction.Move ? line.DestinationId : carId;
                            var target = owner.cars.Find(value => value.instanceId == targetId);
                            bool changed = target == null;
                            if (target != null)
                            {
                                using (var state = scope.OpenState())
                                {
                                    var targetState = state.FindCarState(targetId);
                                    changed = targetState == null ||
                                        !state.CarDefinitions(targetState).TryGetValue(PartCategory.CylinderBlock, out var old) ||
                                        old != line.DefinitionId;
                                }
                            }
                            if (changed) blocks.Add(line);
                        }
                        if (blocks.Any(line => !line.PreparedBlock))
                            throw new InvalidOperationException("Prepare the block and its required components before installation.");
                        if (blocks.Count > 0)
                        {
                            blockState = scope.OpenState();
                            blockState.InitializePreviewCash(int.MaxValue / 2);
                            blockState.SetUsingCartReservation(matches);
                            OrderedCartApplyTransition.ApplyRows(blockState, carId,
                                (IEnumerable<PartCartLine>)input.ToOwnedLines(), true, policy);
                            blockState.SetUsingCartReservation(false);
                            foreach (var targetId in blocks.Select(line =>
                                line.Action == CartAction.Move ? line.DestinationId : carId).Distinct(StringComparer.Ordinal))
                            {
                                var build = BuildFacts(blockState, targetId, catalog);
                                CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.TotalBlockResolve);
                                var resolution = DragLab.Domain.InstalledBuildResolution.Resolve(
                                    catalog, build.Car.VehicleId, blockState.CarDefinitions(build.Car),
                                    build.Car.Tune?.Copy(), build.Components.Select(component =>
                                        new InstalledBuildComponent(component.Slot, component.Part?.Copy(),
                                            component.BindingId)).ToArray(),
                                    !string.IsNullOrEmpty(build.Car.EngineAssemblyId), build.Car.HasRebuildJob,
                                    !string.IsNullOrEmpty(build.Car.GarageJobId),
                                    "No engine attached. Attach a stored engine in Assemblies.",
                                    "Engine is reserved at the rebuild shop. Collect it after the quoted time.",
                                    "Car and installed components are reserved by a garage job. Claim or cancel to release.",
                                    false);
                                if (!resolution.Drivable)
                                    throw new InvalidOperationException("Block preparation is incomplete: " +
                                        string.Join("; ", resolution.errors));
                                blockChecks.Add(new CartQueryBlockCheck(targetId, resolution.Drivable,
                                    resolution.errors));
                            }
                        }
                    }

                    scope.PinCatalog(fence);
                    var moveResult = CaptureMoveResult(moveState);
                    if (!fence.IsCurrent)
                        return TotalFailure(new CartQueryFailure(CartQueryErrorStage.Freshness,
                            typeof(InvalidOperationException).FullName, "Cart query source changed during evaluation.", null, -3));
                    return new CartQueryTotalResult(total: total, effectiveNowTicks: effectiveNowTicks,
                        clockReadProvenance: clockProvenance, hasCashRead: moveResult?.HasCashDelta ?? false,
                        sales: sales, purchases: purchases, blocks: blockChecks.Count == 0 ? null : blockChecks,
                        supply: deltas.Values, moveState: moveResult, dependencies: fence.Provenance);
                }
            }
            catch (Exception error)
            {
                return TotalFailure(Failure(error, stage, index), market?.CausedColdStockIndexFailure(error) == true);
            }
            finally
            {
                provider = null;
                blockState?.Dispose();
                readState?.Dispose();
                moveState?.Dispose();
            }
        }

        internal static CartQueryFeeResult EvaluateFeeForDisplay(PlayerProfile owner, string carId, CartQueryInput input,
            out int?[] purchasePrices)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            purchasePrices = new int?[input.Count];
            using (var scope = new CartQueryOperationScope(owner, includeReadProvenance: false))
                return EvaluateFee(scope, carId, input, purchasePrices);
        }

        internal static CartQueryFeeResult EvaluateFee(CartQueryOperationScope scope, string carId,
            CartQueryInput input, int?[] displayPurchasePrices = null)
        {
            CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.Fee);
            var stage = CartQueryErrorStage.FeeSetup;
            var index = -1;
            ScopedMarketReadSet market = null;
            CartApplyWorkingSet state = null;
            CartQueryProvenanceFence fence = null;
            CartQueryFailure aggregateFailure = null;
            try
            {
                var owner = scope.Owner;
                fence = scope.CreateFence();
                fence.PinReference("owner", "profile", () => scope.Owner);
                var car = owner.cars.Find(value => value.instanceId == carId);
                if (car != null)
                {
                    fence.PinReference("car", "target", () => owner.cars.Find(value => value.instanceId == carId));
                    fence.PinValue("car", "instance-id", () => car.instanceId);
                    fence.PinValue("car", "vehicle-id", () => car.vehicleId);
                }
                bool matches;
                stage = CartQueryErrorStage.FeeMatch;
                matches = CartReservations.Matches(owner, carId, input);
                fence.PinReservations(owner, carId, matches, false);
                stage = CartQueryErrorStage.FeeSetup;
                var catalog = scope.GetCatalog();
                scope.PinCatalog(fence);
                market = ScopedMarketReadSet.OpenBorrowed(owner, catalog);
                CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.FeeLedger);
                var ledger = market.OpenDefaultLedger(matches);
                scope.PinCatalog(fence);
                fence.PinMarket(owner);
                if (input.SourceWasNull)
                {
                    stage = CartQueryErrorStage.FeeRow;
                    throw new ArgumentNullException("source");
                }
                state = scope.OpenState();
                var carState = state.FindCarState(carId);
                var rows = new List<CartQueryFeeRow>();
                var deltas = new Dictionary<int, CartApplySupplyDelta>();
                int fee = 0;

                for (int rowIndex = 0; rowIndex < input.Count; rowIndex++)
                {
                    var line = input.RowAt(rowIndex);
                    index = rowIndex;
                    stage = CartQueryErrorStage.FeeRow;
                    if (line.IsNull)
                    {
                        // Match the runtime's implicit field-dereference exception,
                        // including its message, rather than the explicit ctor text.
                        PartCartLine missingRow = null;
                        _ = missingRow.action;
                    }
                    if (line.Action != CartAction.NewSet && line.Action != CartAction.NewUnits) continue;
                    var definition = catalog.FindDefinition(line.DefinitionId);
                    scope.PinCatalog(fence);
                    int count = InventoryUnits.Count(state, carState, definition);
                    bool unit = line.Action == CartAction.NewUnits;
                    int basePrice = unit ? InventoryPricing.NewUnit(definition, count) : definition.price;
                    var stock = market.Stock(definition);
                    int availableBefore = ledger.Available(definition);
                    CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.FeeTake);
                    var take = ledger.Take(definition, unit ? 1 : count, basePrice, line.Quantity);
                    int availableAfter = ledger.Available(definition);
                    if (displayPurchasePrices != null) displayPurchasePrices[rowIndex] = take.Quote.Cost;
                    if (aggregateFailure != null) continue;
                    try { fee = checked(fee + take.Quote.Fee); }
                    catch (OverflowException error) when (displayPurchasePrices != null)
                    {
                        // A failed aggregate fee does not invalidate independently priced rows.
                        aggregateFailure = Failure(error, stage, index);
                        continue;
                    }
                    rows.Add(new CartQueryFeeRow(rowIndex, line.Action, definition.id, line.Quantity,
                        unit ? 1 : count, basePrice, take.Quote.Fee, take.Quote.LocalUnits,
                        take.Quote.ExpressUnits, stock.RowOrdinal, availableBefore, availableAfter));
                    if (stock.Found && availableBefore != availableAfter)
                    {
                        int firstAvailable = deltas.TryGetValue(stock.IdentityGroup, out var prior)
                            ? prior.Before : availableBefore;
                        deltas[stock.IdentityGroup] = new CartApplySupplyDelta(stock.IdentityGroup,
                            firstAvailable, availableAfter, stock.Positions, false);
                    }
                }

                if (input.HasCaptureError)
                {
                    stage = CartQueryErrorStage.FeeRow;
                    index = input.CaptureErrorIndex;
                    throw CapturedInputError(input);
                }
                scope.PinCatalog(fence);
                if (!fence.IsCurrent)
                {
                    if (displayPurchasePrices != null) Array.Clear(displayPurchasePrices, 0, displayPurchasePrices.Length);
                    return new CartQueryFeeResult(aggregateFailure ?? new CartQueryFailure(CartQueryErrorStage.Freshness,
                        typeof(InvalidOperationException).FullName, "Cart query source changed during evaluation.", null, -3));
                }
                if (aggregateFailure != null) return new CartQueryFeeResult(aggregateFailure);
                return new CartQueryFeeResult(deliveryFee: fee, rows: rows,
                    supply: deltas.Values, dependencies: fence.Provenance);
            }
            catch (Exception error)
            {
                if (displayPurchasePrices != null && fence?.IsCurrent != true)
                    Array.Clear(displayPurchasePrices, 0, displayPurchasePrices.Length);
                return new CartQueryFeeResult(aggregateFailure ?? Failure(error, stage, index));
            }
            finally
            {
                state?.Dispose();
                market?.Dispose();
            }
        }

        internal static CartQueryPhysicalResult EvaluatePhysical(CartQueryOperationScope scope,
            string carId, CartQueryInput input, ReservedBuildContext reservations,
            CartQueryOutputRequest output, ValuationPolicy policy, DesktopInspectionPreparation desktop = null,
            CartInspectionMemo inspectionMemo = null, PreparedCartPhysicalWork prepared = null)
        {
            CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.Physical);
            var stage = CartQueryErrorStage.PhysicalSetup;
            var index = -1;
            CartApplyWorkingSet state = null;
            try
            {
                var owner = scope.Owner;
                var fence = scope.CreateFence();
                fence.PinReference("owner", "profile", () => scope.Owner);
                var requestedCar = owner.cars.Find(value => value.instanceId == carId);
                if (requestedCar == null)
                    throw new InvalidOperationException("Owned car no longer exists.");

                fence.PinReference("car", "target", () => owner.cars.Find(value => value.instanceId == carId));
                fence.PinValue("car", "instance-id", () => requestedCar.instanceId);
                fence.PinValue("car", "vehicle-id", () => requestedCar.vehicleId);
                state = scope.OpenState();
                state.CaptureRowEffects = !output.PresentationOnly;
                scope.PinCatalog(fence);
                if (state.FindCarState(carId) == null)
                    throw new InvalidOperationException("Owned car no longer exists.");

                // Physical preview follows its own reservation path: exact-cart ownership first,
                // then active matching state. The state holds the temporary flag privately.
                bool sameCart = CartReservations.SameCart(owner, carId, input);
                bool matches = CartReservations.Active(owner) && sameCart;
                fence.PinReservations(owner, carId, matches, false);
                state.SetUsingCartReservation(matches);

                if (input.SourceWasNull)
                    throw new ArgumentNullException("source");

                var targetCarIds = output.TargetCarIds;
                var numberFormat = inspectionMemo != null && desktop == null && !output.RunUnassistedProbe
                    ? NumberFormatInfo.CurrentInfo : null;
                if (numberFormat?.IsReadOnly != true) inspectionMemo = null;
                CartPhysicalPreview[] current = null;
                CartHealthyInspectionPreview[] healthyCurrent = null;
                bool captureStats = output.Stats != null && !output.Stats.IsEmpty;
                CarInspection[] currentInspections = prepared == null && captureStats && targetCarIds != null
                    ? new CarInspection[targetCarIds.Length] : null;
                if ((output.IncludeCurrent || output.IncludeHealthyCurrent) && targetCarIds != null)
                {
                    stage = CartQueryErrorStage.PhysicalResolve;
                    current = output.IncludeCurrent ? new CartPhysicalPreview[targetCarIds.Length] : null;
                    healthyCurrent = output.IncludeHealthyCurrent ? new CartHealthyInspectionPreview[targetCarIds.Length] : null;
                    for (int targetIndex = 0; targetIndex < targetCarIds.Length; targetIndex++)
                    {
                        var target = targetCarIds[targetIndex];
                        var catalog = scope.GetCatalog();
                        var facts = BuildFacts(state, target, catalog);
                        if (output.IncludeCurrent)
                        {
                            current[targetIndex] = CapturePhysicalPreview(owner, state, target,
                                catalog, output.RunUnassistedProbe, facts, out var inspection,
                                desktop, DesktopInspectionSide.Current, scope, inspectionMemo, numberFormat,
                                readChangedParts: () => null, presentationOnly: output.PresentationOnly, prepared: prepared);
                            if (currentInspections != null) currentInspections[targetIndex] = inspection;
                        }
                        if (output.IncludeHealthyCurrent) healthyCurrent[targetIndex] = CaptureHealthyPreview(
                            state, target, catalog, output.RunUnassistedProbe, facts, desktop, scope, inspectionMemo, numberFormat, prepared);
                        else if (desktop != null && desktop.CurrentHasWear)
                            CaptureHealthyPreview(state, target, catalog, false, facts, desktop);
                        scope.PinCatalog(fence);
                    }
                }

                stage = CartQueryErrorStage.PhysicalRow;
                state.InitializePreviewCash(int.MaxValue / 2);
                OrderedCartApplyResult applyResult = null;
                CartApplyPartSnapshot[] presentationPartMetadata = null;
                try
                {
                    using (CartQueryWorkTiming.Measure(QueryPhase.PhysicalTransition))
                        OrderedCartApplyTransition.ApplyRows(state, carId, EnumerateRows(input), true, policy);
                    using (CartQueryWorkTiming.Measure(QueryPhase.PhysicalSnapshot))
                    using (CartQueryWorkTiming.Measure(QueryPhase.PhysicalApplySnapshot))
                    {
                        if (output.PresentationOnly)
                        {
                            presentationPartMetadata = state.ChangedPartSnapshots(includeValues: false);
                            state.PrepareAffectedBuildReads();
                        }
                        else
                        {
                            applyResult = new OrderedCartApplyResult(true, state.HasCashRead, state.CashBeforeValue,
                                state.CashAfterValue, state.CashDeltaValue, state.Effects,
                                state.ChangedPartSnapshots(), state.ChangedEngineSnapshots(), state.ChangedUnitSnapshots(),
                                state.ChangedDealerSnapshots(), state.ChangedCarSnapshots(), state.ChangedOwnerSnapshots(),
                                state.SupplyDeltas(), state.IdentityMap());
                        }
                    }
                }
                catch (Exception error)
                {
                    if (error is CartQueryCapturedValidationException captured)
                        return new CartQueryPhysicalResult(Failure(captured, CartQueryErrorStage.PhysicalRow,
                            state.ErrorIndex));
                    applyResult = OrderedCartApplyResult.Failure(error, state.ErrorIndex);
                }
                finally
                {
                    // The preview override is operation-local and never reaches owner.inventory.
                    state.SetUsingCartReservation(false);
                }

                if (applyResult?.Succeeded == false)
                    return new CartQueryPhysicalResult(
                        new CartQueryFailure(CartQueryErrorStage.PhysicalRow, applyResult.ErrorType,
                            applyResult.ErrorMessage, applyResult.ErrorParameterName, applyResult.ErrorIndex),
                        applyResult: applyResult);

                CartPhysicalPreview[] proposed = null;
                CartHealthyInspectionPreview[] healthyProposed = null;
                CarInspection[] proposedInspections = prepared == null && captureStats && targetCarIds != null
                    && output.IncludeProposed ? new CarInspection[targetCarIds.Length] : null;
                // Empty preview rows have no physical effect. Share the owned current
                // results when available, while preserving the requested output slots.
                bool reuseCurrent = output.ReuseCurrentForEmptyPlan && input.Count == 0 && desktop == null && output.IncludeProposed &&
                    current != null && (!output.IncludeHealthyProposed || healthyCurrent != null);
                if (reuseCurrent)
                {
                    proposed = current;
                    proposedInspections = currentInspections;
                    if (output.IncludeHealthyProposed) healthyProposed = healthyCurrent;
                }
                else if ((output.IncludeProposed || output.IncludeHealthyProposed) && targetCarIds != null)
                {
                    stage = CartQueryErrorStage.PhysicalResolve;
                    proposed = output.IncludeProposed ? new CartPhysicalPreview[targetCarIds.Length] : null;
                    healthyProposed = output.IncludeHealthyProposed ? new CartHealthyInspectionPreview[targetCarIds.Length] : null;
                    Dictionary<CartApplyIdentityRef, CartApplyPartSnapshot> changedParts = null;
                    bool indexedChangedParts = false;
                    Dictionary<CartApplyIdentityRef, CartApplyPartSnapshot> ReadChangedParts()
                    {
                        if (!indexedChangedParts)
                        {
                            // Keep duplicate-identity validation after the first successful
                            // proposed inspection, at the original snapshot boundary.
                            changedParts = IndexChangedParts(presentationPartMetadata ?? applyResult.Parts);
                            indexedChangedParts = true;
                        }
                        return changedParts;
                    }
                    for (int targetIndex = 0; targetIndex < targetCarIds.Length; targetIndex++)
                    {
                        var target = targetCarIds[targetIndex];
                        var catalog = scope.GetCatalog();
                        var facts = BuildFacts(state, target, catalog);
                        if (output.IncludeProposed)
                        {
                            proposed[targetIndex] = CapturePhysicalPreview(owner, state, target,
                                catalog, output.RunUnassistedProbe, facts, out var inspection,
                                desktop, DesktopInspectionSide.Proposed, scope: scope, readChangedParts: ReadChangedParts,
                                presentationOnly: output.PresentationOnly, prepared: prepared);
                            if (proposedInspections != null) proposedInspections[targetIndex] = inspection;
                        }
                        if (output.IncludeHealthyProposed) healthyProposed[targetIndex] = CaptureHealthyPreview(
                            state, target, catalog, output.RunUnassistedProbe, facts);
                        scope.PinCatalog(fence);
                    }
                }

                InspectionStatPresentation[] stats = null;
                if (captureStats && targetCarIds != null)
                {
                    stage = CartQueryErrorStage.PhysicalResolve;
                    if (prepared == null)
                        stats = CapturePhysicalStats(targetCarIds, currentInspections, proposedInspections, output);
                    else
                        prepared.CaptureStats(reuseCurrent);
                }

                scope.PinCatalog(fence);
                if (!fence.IsCurrent)
                    return new CartQueryPhysicalResult(new CartQueryFailure(CartQueryErrorStage.Freshness,
                        typeof(InvalidOperationException).FullName, "Cart query source changed during evaluation.", null, -3));
                return new CartQueryPhysicalResult(applyResult: applyResult,
                    current: current, proposed: proposed, healthyCurrent: healthyCurrent,
                    healthyProposed: healthyProposed, dependencies: fence.Provenance, stats: stats);
            }
            catch (Exception error)
            {
                return new CartQueryPhysicalResult(Failure(error, stage, index));
            }
            finally
            {
                state?.SetUsingCartReservation(false);
                state?.Dispose();
            }
        }

        static InspectionStatPresentation[] CapturePhysicalStats(string[] targetCarIds, CarInspection[] currentInspections,
            CarInspection[] proposedInspections, CartQueryOutputRequest output)
        {
            using var measure = CartQueryWorkTiming.Measure(QueryPhase.PhysicalStats);
            var stats = new InspectionStatPresentation[targetCarIds.Length];
            for (int targetIndex = 0; targetIndex < targetCarIds.Length; targetIndex++)
            {
                var before = currentInspections[targetIndex];
                var after = proposedInspections?[targetIndex];
                var request = output.Stats;
                if (output.InferStatCategories && after != null)
                {
                    var affected = ReferenceEquals(before, after) ? Array.Empty<PartCategory>() : Enum.GetValues(typeof(PartCategory)).Cast<PartCategory>().Where(category =>
                    {
                        var slot = category.ToString();
                        return !ReservedBuildValues.SamePartValues(
                            before.source.components.FirstOrDefault(part => part.slot == slot),
                            after.source.components.FirstOrDefault(part => part.slot == slot));
                    }).ToArray();
                    var views = affected.Length == 0 ? request.Views & ~InspectionStatViews.PartSpecific : request.Views;
                    request = new InspectionStatRequest(views, affected);
                }
                stats[targetIndex] = InspectionStatPresentation.Capture(targetCarIds[targetIndex], before, after, request);
            }
            return stats;
        }

        static IEnumerable<PartCartLine> EnumerateRows(CartQueryInput input)
        {
            for (int row = 0; row < input.Count; row++)
                yield return input.RowAt(row).ToOwnedLine();
            if (input.HasCaptureError) throw CapturedInputError(input);
        }

        sealed class QueryBuildFacts
        {
            internal readonly PartMoveCarState Car;
            internal readonly ConcreteInstalledBuildInput Input;
            internal readonly InstalledBuildComponent[] Components;
            internal QueryBuildFacts(PartMoveCarState car, ConcreteInstalledBuildInput input,
                InstalledBuildComponent[] components)
            { Car = car; Input = input; Components = components; }
        }

        static QueryBuildFacts BuildFacts(CartApplyWorkingSet state, string targetCarId,
            ICartCatalogRead catalog)
        {
            using var measure = CartQueryWorkTiming.Measure(QueryPhase.PhysicalBuildFacts);
            var car = state.FindCarState(targetCarId);
            if (car == null) throw new InvalidOperationException("Owned car no longer exists.");
            var definitions = state.CarDefinitions(car);
            var components = car.Bindings.Select(binding =>
            {
                if (binding == null) return new InstalledBuildComponent(null, null, null);
                var identity = state.IdentityFromOwnedField(binding.partInstanceId);
                var part = identity.IsVirtual
                    ? state.FindPart(identity)
                    : state.FindPartReadOnly(binding.partInstanceId);
                return new InstalledBuildComponent(binding?.slot, part, binding?.partInstanceId);
            }).ToArray();
            var input = ConcreteInstalledBuildInput.FromTransitionFacts(car.Id, car.VehicleId,
                car.EngineAssemblyId, car.GarageJobId, car.HasRebuildJob, car.Tune, definitions,
                components, car.Fuel, car.Fluids);
            return new QueryBuildFacts(car, input, components);
        }

        static CartPhysicalPreview CapturePhysicalPreview(PlayerProfile owner, CartApplyWorkingSet state,
            string targetCarId, ICartCatalogRead catalog, bool runUnassistedProbe, QueryBuildFacts facts,
            out CarInspection calculated, DesktopInspectionPreparation desktop = null,
            DesktopInspectionSide side = DesktopInspectionSide.Current, CartQueryOperationScope scope = null,
            CartInspectionMemo inspectionMemo = null, NumberFormatInfo numberFormat = null,
            Func<Dictionary<CartApplyIdentityRef, CartApplyPartSnapshot>> readChangedParts = null,
            bool presentationOnly = false, PreparedCartPhysicalWork prepared = null)
        {
            calculated = CalculateInspection(state, catalog, runUnassistedProbe, facts,
                healthy: false, out var build, desktop, side, scope, inspectionMemo, numberFormat, prepared);
            using var measure = CartQueryWorkTiming.Measure(QueryPhase.PhysicalSnapshot);
            using var buildMeasure = CartQueryWorkTiming.Measure(QueryPhase.PhysicalBuildSnapshot);
            var changedParts = readChangedParts == null
                ? IndexChangedParts(state.ChangedPartSnapshots()) : readChangedParts();
            var capture = presentationOnly ? null : new CartApplyCaptureContext();
            var components = presentationOnly ? null : new List<CartBuildComponentSnapshot>();
            // The ordinal value is unused in presentation. Retain the original
            // sequential lookup for malformed sources that could throw there.
            bool needsSourceOrdinals = !presentationOnly || owner.parts == null || owner.parts.Exists(part => part == null);
            foreach (var component in facts.Components)
            {
                var part = component.Part;
                if (part == null) continue;
                var identity = state.IdentityFromOwnedField(component.BindingId);
                CartApplyPartSnapshot changed = null;
                changedParts?.TryGetValue(identity, out changed);
                int sourceOrdinal = changed?.SourceOrdinal ?? (needsSourceOrdinals ? owner.parts.FindIndex(
                    source => source.instanceId == component.BindingId) : -1);
                int insertionOrdinal = changed?.InsertionOrdinal ?? -1;
                bool deleted = changed?.Deleted ?? false;
                var partSnapshot = presentationOnly ? null : new CartApplyPartSnapshot(identity, deleted, sourceOrdinal,
                    insertionOrdinal, part, state.IdentityFromOwnedField, capture);
                // Keep the same definition check even for virtual parts whose
                // detailed record is omitted from this output.
                var definition = catalog.FindDefinition(part.definitionId);
                prepared?.RecordDefinition(part.definitionId, definition);
                var category = definition.category;
                components?.Add(new CartBuildComponentSnapshot(component.Slot, part.definitionId,
                    category, identity, partSnapshot));
            }
            var buildSnapshot = presentationOnly ? null : new CartBuildSnapshot(build.build.Drivable, build.build.errors,
                build.build.warnings, build.build.safeRpm, build.build.safeTorqueNm, components);
            CartApplyIdentityRef? engineIdentity = string.IsNullOrEmpty(facts.Car.EngineAssemblyId)
                ? (CartApplyIdentityRef?)null
                : state.IdentityFromOwnedField(facts.Car.EngineAssemblyId);
            var preview = new CartPhysicalPreview(targetCarId, state.IdentityFromOwnedField(facts.Car.Id),
                engineIdentity, buildSnapshot,
                presentationOnly || build.startingFuel == null ? null : new CartApplyFuelSnapshot(build.startingFuel),
                presentationOnly || build.startingFluids == null ? null : new CartApplyFluidSnapshot(build.startingFluids),
                CartInspectionSnapshot.Capture(calculated));
            prepared?.CaptureSnapshot(side);
            return preview;
        }

        static Dictionary<CartApplyIdentityRef, CartApplyPartSnapshot> IndexChangedParts(CartApplyPartSnapshot[] snapshots)
        {
            if (snapshots.Length == 0) return null;
            var index = new Dictionary<CartApplyIdentityRef, CartApplyPartSnapshot>(snapshots.Length);
            foreach (var snapshot in snapshots) index.Add(snapshot.Identity, snapshot);
            return index;
        }

        static CartHealthyInspectionPreview CaptureHealthyPreview(CartApplyWorkingSet state,
            string targetCarId, ICartCatalogRead catalog, bool runUnassistedProbe, QueryBuildFacts facts,
            DesktopInspectionPreparation desktop = null, CartQueryOperationScope scope = null,
            CartInspectionMemo inspectionMemo = null, NumberFormatInfo numberFormat = null,
            PreparedCartPhysicalWork prepared = null)
        {
            var calculated = CalculateInspection(state, catalog, runUnassistedProbe, facts, healthy: true, out _,
                desktop, DesktopInspectionSide.Healthy, scope, inspectionMemo, numberFormat, prepared);
            using var measure = CartQueryWorkTiming.Measure(QueryPhase.PhysicalHealthySnapshot);
            var preview = new CartHealthyInspectionPreview(targetCarId, CartInspectionSnapshot.Capture(calculated));
            prepared?.CaptureSnapshot(DesktopInspectionSide.Healthy);
            return preview;
        }

        static CarInspection CalculateInspection(CartApplyWorkingSet state, ICartCatalogRead catalog,
            bool runUnassistedProbe, QueryBuildFacts facts, bool healthy, out InspectionBuild build,
            DesktopInspectionPreparation desktop = null, DesktopInspectionSide side = DesktopInspectionSide.Current,
            CartQueryOperationScope scope = null, CartInspectionMemo inspectionMemo = null,
            NumberFormatInfo numberFormat = null, PreparedCartPhysicalWork prepared = null)
        {
            prepared?.BeginInspection(side, facts.Input, ReadInspectionIdentities(state, facts));
            CartInspectionMemo.DefinitionReads reads;
            MechanicalCatalog sourceCatalog;
            int revision;
            using (CartQueryWorkTiming.Measure(QueryPhase.PhysicalResolve))
            {
                if (healthy)
                {
                    foreach (var component in facts.Components)
                    {
                        if (component.Part == null || state.IdentityFromOwnedField(component.BindingId).IsVirtual) continue;
                        var condition = component.Part.condition;
                        if (condition?.elements == null)
                            throw new InvalidOperationException("Inspection requires captured condition and members for " + component.Slot + ".");
                        var invalid = ValidateConditionForQuery(condition);
                        if (invalid != null)
                            throw new InvalidOperationException("Inspection has invalid fitted condition for " + component.Slot + ": " + invalid);
                    }
                }
                sourceCatalog = null;
                var reader = inspectionMemo == null && prepared == null ? null : scope.GetInspectionMemoReader(out sourceCatalog);
                revision = sourceCatalog?.AuthoringRevision ?? 0;
                reads = inspectionMemo != null && prepared == null ? new CartInspectionMemo.DefinitionReads() : null;
                var previousObserver = reader?.ObserveDefinition;
                if (prepared != null) reader.ObserveDefinition = prepared.RecordDefinition;
                else if (reads != null) reader.ObserveDefinition = reads.Record;
                CarInspection cached;
                try
                {
                    cached = inspectionMemo?.Find(sourceCatalog, reader, facts.Input, healthy, numberFormat);
                    build = cached?.source ?? facts.Input.Inspection(catalog, healthy);
                    if (!build.build.spec.hasInstalledParts || build.components == null)
                        throw new InvalidOperationException("Inspection requires a concrete installed build.");
                    // Validate original records on both no-wear evaluations and cache hits.
                    RequireExistingFittedState(state, catalog, build.build.spec, facts.Components);
                }
                finally
                {
                    if (reader != null) reader.ObserveDefinition = previousObserver;
                }
                if (cached != null)
                {
                    prepared?.AddCached(side, cached);
                    return prepared == null ? cached : null;
                }
            }
            CarSimulation simulation;
            using (CartQueryWorkTiming.Measure(QueryPhase.PhysicalPrepare))
                simulation = CarInspection.PrepareCar(build);
            if (prepared != null)
            {
                prepared.Add(side, build, simulation);
                return null;
            }
            CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.PhysicalCalculation);
            CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.PhysicalProbe,
                runUnassistedProbe && build.build.Drivable);
            CarInspection result;
            using (CartQueryWorkTiming.Measure(QueryPhase.PhysicalCalculate))
                result = CarInspection.CalculatePrepared(build, simulation, runUnassistedProbe);
            if (reads != null) inspectionMemo.Store(sourceCatalog, revision, facts.Input, healthy, numberFormat, reads, result);
            desktop?.Add(side, result, build);
            return result;
        }

        static CartApplyIdentityRef[] ReadInspectionIdentities(CartApplyWorkingSet state, QueryBuildFacts facts)
        {
            var identities = new List<CartApplyIdentityRef>
            {
                state.IdentityFromOwnedField(facts.Car.Id),
                state.IdentityFromOwnedField(facts.Car.EngineAssemblyId)
            };
            foreach (var component in facts.Components)
            {
                identities.Add(state.IdentityFromOwnedField(component.BindingId));
                var part = component.Part;
                if (part == null) continue;
                identities.Add(state.IdentityFromOwnedField(part.instanceId));
                identities.Add(state.IdentityFromOwnedField(part.ownerId));
                identities.Add(state.IdentityFromOwnedField(part.storageId));
                if (part.condition?.elements == null) continue;
                foreach (var member in part.condition.elements)
                    identities.Add(state.IdentityFromOwnedField(member?.id));
            }
            return identities.ToArray();
        }

        // Simulation initializes fresh parts. An inspection of existing fitted hardware
        // must reject missing member or fluid records before those defaults can be applied.
        static void RequireExistingFittedState(CartApplyWorkingSet state, ICartCatalogRead catalog,
            VehicleSpec spec, InstalledBuildComponent[] components)
        {
            foreach (var component in components)
            {
                if (string.IsNullOrEmpty(component.BindingId)) continue;
                if (component.Part == null)
                    throw new InvalidOperationException("Inspection binding has no fitted component.");
                if (state.IdentityFromOwnedField(component.BindingId).IsVirtual) continue;

                var definition = catalog.FindDefinition(component.Part.definitionId);
                var category = definition.category;
                var condition = component.Part.condition;
                if (condition == null)
                    throw new InvalidOperationException("Inspection requires captured condition for " + category + ".");

                int expectedMembers = category == PartCategory.Tires ? 4 : EngineElements.Count(spec, definition);
                var members = condition.elements ?? Array.Empty<EngineElement>();
                if (expectedMembers > 0 && members.Length == 0)
                    throw new InvalidOperationException("Inspection cannot initialize missing fitted " + category + " members.");
                if (expectedMembers > 0 && members.Length != expectedMembers)
                    throw new InvalidOperationException("Inspection has incomplete fitted " + category + " members.");
                foreach (var member in members)
                {
                    if (!EngineElements.MatchesCategory(category, member))
                        throw new InvalidOperationException("Installed member type does not match " + category + ". Reset incompatible save.");
                    if (!EngineElements.FaultAllowed(category, member) || member.Validate() != null)
                        throw new InvalidOperationException("Inspection fitted " + category + " contains an invalid member condition or fault.");
                }

                if (category == PartCategory.Clutch && definition.clutchEnvironment == ClutchEnvironment.Wet)
                {
                    var fluid = condition.clutch;
                    if (fluid == null || fluid.version == 0)
                        throw new InvalidOperationException("Inspection requires captured wet-clutch fluid.");
                    if (fluid.Validate() != null || fluid.oilLitres > definition.clutchOilCapacityLitres)
                        throw new InvalidOperationException("Inspection has invalid fitted wet-clutch fluid.");
                }
            }
        }

        static CartQueryFailure Failure(Exception error, CartQueryErrorStage stage, int index)
        {
            if (error is CartQueryCapturedValidationException captured)
                return new CartQueryFailure(stage, captured.CapturedErrorType, captured.CapturedErrorMessage,
                    captured.CapturedErrorParameterName, index);
            var argument = error as ArgumentException;
            return new CartQueryFailure(stage, error?.GetType().FullName, error?.Message,
                argument?.ParamName, index);
        }

        static CartQueryCapturedValidationException CapturedInputError(CartQueryInput input)
            => new CartQueryCapturedValidationException(input.CaptureErrorTypeName,
                input.CaptureErrorMessage, input.CaptureErrorParameterName);

        static CartQueryTotalResult TotalFailure(CartQueryFailure failure, bool invalidColdStockIndex = false)
            => new CartQueryTotalResult(failure, invalidColdStockIndex: invalidColdStockIndex);

        static int TakeTotalLedger(ScopedMarketReadSet.ScopedSupplyLedger ledger, ScopedMarketReadSet market,
            PartDefinition definition, bool unit, int count, int basePrice, int quantity, int rowIndex,
            CartQueryLine line, List<CartQueryPurchaseRow> rows, Dictionary<int, CartApplySupplyDelta> deltas)
        {
            using var measure = CartQueryWorkTiming.Measure(QueryPhase.TotalSupplyPrice);
            var stock = market.Stock(definition);
            int cost = 0;
            for (int ordinal = 0; ordinal < quantity; ordinal++)
            {
                int before = ledger.Available(definition);
                var take = ledger.Take(definition, unit ? 1 : count, basePrice, 1);
                int after = ledger.Available(definition);
                cost = checked(cost + take.Quote.Cost);
                rows.Add(new CartQueryPurchaseRow(rowIndex, ordinal, line.Action, definition.id,
                    line.Role, unit ? 1 : count, basePrice, take.Quote.Cost, take.Quote.Fee,
                    take.Quote.LocalUnits, take.Quote.ExpressUnits, stock.RowOrdinal, before, after));
                if (stock.Found && before != after)
                {
                    if (deltas.TryGetValue(stock.IdentityGroup, out var prior))
                        deltas[stock.IdentityGroup] = new CartApplySupplyDelta(stock.IdentityGroup,
                            prior.Before, after, stock.Positions, false);
                    else
                        deltas[stock.IdentityGroup] = new CartApplySupplyDelta(stock.IdentityGroup,
                            before, after, stock.Positions, false);
                }
            }
            return cost;
        }

        static OrderedCartApplyResult CaptureMoveResult(CartApplyWorkingSet state)
        {
            if (state == null) return null;
            return new OrderedCartApplyResult(true, state.HasCashRead, state.CashBeforeValue,
                state.CashAfterValue, state.CashDeltaValue, state.Effects,
                state.ChangedPartSnapshots(), state.ChangedEngineSnapshots(), state.ChangedUnitSnapshots(),
                state.ChangedDealerSnapshots(), state.ChangedCarSnapshots(), state.ChangedOwnerSnapshots(),
                state.SupplyDeltas(), state.IdentityMap());
        }

        // Request-only preflight: keep this free of owner, catalog, context and scope access.
        internal static Exception ValidateRequest(CartQueryInput input, ReservedBuildContext reservations,
            CartQueryPurpose purpose, CartQueryOutputRequest output, bool validateBlocks, bool includeOwnerReservation)
        {
            if (!Enum.IsDefined(typeof(CartQueryPurpose), purpose))
                return new ArgumentOutOfRangeException("purpose");
            if (input == null)
                return new ArgumentNullException("input");
            if (output == null)
                return new ArgumentNullException("output");
            if ((purpose == CartQueryPurpose.TotalOnly || purpose == CartQueryPurpose.FeeOnly) && !output.IsCanonicalNone)
                return new ArgumentException("Output request is not supported for query purpose.", "output");
            if (output.PresentationOnly && (purpose != CartQueryPurpose.PhysicalOnly || output.RunUnassistedProbe))
                return new ArgumentException("Presentation output requires PhysicalOnly without a driving probe.", "output");
            if (output.Stats != null && (output.Stats.Views & ~InspectionStatViews.All) != 0)
                return new ArgumentException("Stats request contains unsupported views.", "output");
            if (output.Stats != null && !output.Stats.IsEmpty && !output.IncludeCurrent)
                return new ArgumentException("Stats output requires Current.", "output");
            if (validateBlocks && purpose != CartQueryPurpose.TotalOnly && purpose != CartQueryPurpose.Combined)
                return new ArgumentException("validateBlocks is only available for TotalOnly or Combined.", "validateBlocks");
            if (includeOwnerReservation && purpose != CartQueryPurpose.TotalOnly && purpose != CartQueryPurpose.Combined)
                return new ArgumentException("includeOwnerReservation is only available for TotalOnly or Combined.", "includeOwnerReservation");
            if (reservations == null)
                return new ArgumentNullException("reservations");
            return null;
        }
    }

    internal sealed class CartQueryOperationScope : IDisposable
    {
        readonly bool includeReadProvenance;
        readonly bool trustTypedVehicleListingsProof;
        ScopedMarketReadSet.CheckoutAliasRead checkoutAliases;
        internal bool PublishTypedVehicleListingsProof { get; }
        PlayerProfile owner;
        MechanicalCatalog catalogSource;
        ICartCatalogRead catalog;
        CartQueryDeferredCatalogRead deferredCatalog;
        bool disposed;

#if UNITY_EDITOR
        [ThreadStatic] internal static List<CartQueryCheckOperation> OperationsForChecks;
        static long scopesOpenedForChecks, ownerReadsForChecks, catalogRequestsForChecks, catalogResolutionsForChecks;
        internal static long ScopesOpenedForChecks => System.Threading.Interlocked.Read(ref scopesOpenedForChecks);
        internal static long OwnerReadsForChecks => System.Threading.Interlocked.Read(ref ownerReadsForChecks);
        internal static long CatalogRequestsForChecks => System.Threading.Interlocked.Read(ref catalogRequestsForChecks);
        internal static long CatalogResolutionsForChecks => System.Threading.Interlocked.Read(ref catalogResolutionsForChecks);
#endif

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        internal static void RecordForChecks(CartQueryCheckOperation operation, bool reached = true)
        {
#if UNITY_EDITOR
            if (reached) OperationsForChecks?.Add(operation);
#endif
        }

        internal CartQueryOperationScope(PlayerProfile owner, bool includeReadProvenance = true,
            bool trustTypedVehicleListingsProof = false, bool publishTypedVehicleListingsProof = false,
            ScopedMarketReadSet.CheckoutAliasRead checkoutAliases = null)
        {
#if UNITY_EDITOR
            System.Threading.Interlocked.Increment(ref scopesOpenedForChecks);
#endif
            this.owner = owner;
            this.includeReadProvenance = includeReadProvenance;
            this.trustTypedVehicleListingsProof = trustTypedVehicleListingsProof;
            this.checkoutAliases = checkoutAliases;
            PublishTypedVehicleListingsProof = publishTypedVehicleListingsProof;
        }

        internal CartQueryProvenanceFence CreateFence() => new CartQueryProvenanceFence(includeReadProvenance);

        internal ScopedMarketReadSet OpenTotalMarket(ICartCatalogRead marketCatalog)
        {
            Check();
            return checkoutAliases == null ? ScopedMarketReadSet.OpenBorrowed(owner, marketCatalog) :
                ScopedMarketReadSet.OpenBorrowedForCheckout(owner, marketCatalog, checkoutAliases);
        }

        internal PlayerProfile Owner
        {
            get
            {
                Check();
#if UNITY_EDITOR
                System.Threading.Interlocked.Increment(ref ownerReadsForChecks);
#endif
                return owner;
            }
        }

        internal ICartCatalogRead GetCatalog()
        {
            Check();
#if UNITY_EDITOR
            System.Threading.Interlocked.Increment(ref catalogRequestsForChecks);
#endif
            if (deferredCatalog == null) deferredCatalog = new CartQueryDeferredCatalogRead(this);
            return deferredCatalog;
        }
        // A proof can be used only by this live query operation and only when both
        // typed validation readers are this scope's exact deferred reader.
        internal bool TryGetTrustedVehicleListingsSource(PlayerProfile candidate,
            ICartCatalogRead explicitReader, ICartCatalogRead profileReader, out MechanicalCatalog source)
        {
            source = null;
            if (disposed || !trustTypedVehicleListingsProof || owner == null || !ReferenceEquals(candidate, owner) || deferredCatalog == null ||
                !ReferenceEquals(explicitReader, deferredCatalog) || !ReferenceEquals(profileReader, deferredCatalog))
                return false;
            // Inventory validates listings before its first catalogue read. Bind
            // the reader after the authority checks, without opening its lookup.
            if (catalog == null && owner.catalog != null) ResolveCatalog();
            var captured = catalogSource;
            if (captured == null || !ReferenceEquals(owner.catalog,captured) ||
                !ReferenceEquals(candidate.catalog,captured)) return false;
            source = captured;
            return true;
        }

        internal ICartCatalogRead ResolveCatalog()
        {
            Check();
#if UNITY_EDITOR
            System.Threading.Interlocked.Increment(ref catalogResolutionsForChecks);
#endif
            if (catalog == null)
            {
                catalogSource = owner.catalog;
                catalog = CartApplyCatalogReaders.Scoped(catalogSource);
            }
            return catalog;
        }

        internal CartApplyWorkingSet.ScopedCartCatalogRead GetInspectionMemoReader(out MechanicalCatalog source)
        {
            var reader = (CartApplyWorkingSet.ScopedCartCatalogRead)ResolveCatalog();
            source = catalogSource;
            return reader;
        }

        internal void PinCatalog(CartQueryProvenanceFence fence)
        {
            if (catalogSource != null) fence.PinCatalog(catalogSource);
        }

        internal CartApplyWorkingSet OpenState()
        {
            Check();
            return new CartApplyWorkingSet(owner, GetCatalog(), null);
        }

        void Check()
        {
            if (disposed) throw new ObjectDisposedException(nameof(CartQueryOperationScope));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            catalog?.Dispose();
            catalog = null;
            catalogSource = null;
            deferredCatalog?.Clear();
            deferredCatalog = null;
            checkoutAliases = null;
            owner = null;
        }
    }

    internal sealed class CartQueryDeferredCatalogRead : ICartCatalogRead
    {
        CartQueryOperationScope scope;
        internal CartQueryDeferredCatalogRead(CartQueryOperationScope value) { scope = value; }
        ICartCatalogRead Reader => scope == null ? throw new ObjectDisposedException(nameof(CartQueryDeferredCatalogRead)) : scope.ResolveCatalog();
        public string[] Models() => Reader.Models();
        public bool FitsModel(string model, PartDefinition definition) => Reader.FitsModel(model, definition);
        public CartApplyCatalogProduct FindProduct(string id) => Reader.FindProduct(id);
        public PartDefinition FindDefinition(string id) => Reader.FindDefinition(id);
        internal bool TryBorrowDefinitionOrdinals(out MechanicalCatalog.LookupScope lookup,out int count)
            => ((CartApplyWorkingSet.ScopedCartCatalogRead)Reader).TryBorrowDefinitionOrdinals(out lookup,out count);
        public Dictionary<PartCategory, string> Recipe(string model) => Reader.Recipe(model);
        public VehicleSpec Spec(string id) => Reader.Spec(id);
        public BuildResolution Resolve(string id, IDictionary<PartCategory, string> installed, Tune adjustments = null)
            => Reader.Resolve(id, installed, adjustments);
        public bool Fits(VehicleSpec spec, PartDefinition definition) => Reader.Fits(spec, definition);
        public void Dispose() { }
        internal void Clear() { scope = null; }
    }

    // Diagnostic checks for the listed observations. Evaluation and source ownership
    // must stay on one uninterrupted owning-thread turn; this is not a writer epoch.
    internal sealed class CartQueryProvenanceFence
    {
        readonly List<CartQueryReadProvenance> dependencies;
        readonly List<Func<bool>> checks = new List<Func<bool>>();

        internal CartQueryProvenanceFence(bool includeReadProvenance)
        {
            if (includeReadProvenance) dependencies = new List<CartQueryReadProvenance>();
        }

        internal void PinValue<T>(string kind, string key, Func<T> current, int ordinal = -1)
        {
            var expected = current();
            dependencies?.Add(new CartQueryReadProvenance(kind, key, Fingerprint(expected), ordinal));
            checks.Add(() => EqualityComparer<T>.Default.Equals(expected, current()));
        }

        internal void PinReference<T>(string kind, string key, Func<T> current, int ordinal = -1) where T : class
        {
            var expected = current();
            dependencies?.Add(new CartQueryReadProvenance(kind, key,
                expected == null ? "null" : "reference", ordinal));
            checks.Add(() => ReferenceEquals(expected, current()));
        }

        internal void PinCatalog(MechanicalCatalog catalog)
        {
            if (catalog == null) return;
            if (MarketCatalogLayout.TryCaptureReadyContentToken(catalog, out var token))
            {
                dependencies?.Add(new CartQueryReadProvenance("catalog", "ready-content-token", "ready"));
                checks.Add(() => MarketCatalogLayout.TryCaptureReadyContentToken(catalog, out var current) &&
                    token.SameContent(current));
            }
            else
            {
                PinValue("catalog", "authoring-revision", () => catalog.AuthoringRevision);
                PinReference("catalog", "authored-parts", () => catalog.parts);
            }
        }

        internal void PinMarket(PlayerProfile owner)
        {
            var inventory = owner.inventory;
            PinReference("owner", "inventory", () => owner.inventory);
            var market = inventory.market;
            PinReference("market", "state", () => owner.inventory.market);
            PinValue("market", "generation", () => market.generation);
            var stockRows = market.parts;
            PinReference("market", "parts", () => owner.inventory.market.parts);
            PinValue("market", "parts-count", () => owner.inventory.market.parts.Count);
            if (dependencies == null)
            {
                using var timing = CartQueryWorkTiming.Measure(QueryPhase.MarketFenceCapture);
                // This capture stays on one uninterrupted owner turn. Keep
                // original row and list identities with one array of alias values.
                var stocks = new (NewPartStock Row, int Units, int Initial, int Delivery, List<string> Aliases, int AliasCount)[stockRows.Count];
                int totalAliases = 0;
                for (int row = 0; row < stocks.Length; row++)
                {
                    var stock = stockRows[row];
                    var aliases = stock.definitions;
                    int aliasCount = aliases.Count;
                    stocks[row] = (stock, stock.units, stock.initialUnits, stock.deliveryPercent, aliases, aliasCount);
                    totalAliases = checked(totalAliases + aliasCount);
                }
                var ids = new string[totalAliases];
                int destination = 0;
                foreach (var stock in stocks)
                {
                    stock.Aliases.CopyTo(0, ids, destination, stock.AliasCount);
                    destination += stock.AliasCount;
                }
                checks.Add(() =>
                {
                    using var verification = CartQueryWorkTiming.Measure(QueryPhase.MarketFenceVerify);
                    int offset = 0;
                    for (int row = 0; row < stocks.Length; row++)
                    {
                        var expected = stocks[row];
                        var current = stockRows[row];
                        if (!ReferenceEquals(expected.Row, current) || expected.Units != current.units ||
                            expected.Initial != current.initialUnits || expected.Delivery != current.deliveryPercent ||
                            !ReferenceEquals(expected.Aliases, current.definitions) || expected.AliasCount != current.definitions.Count)
                            return false;
                        for (int alias = 0; alias < expected.AliasCount; alias++)
                            if (ids[offset + alias] != current.definitions[alias]) return false;
                        offset += expected.AliasCount;
                    }
                    return true;
                });
                return;
            }
            for (int row = 0; row < stockRows.Count; row++)
            {
                int sourceOrdinal = row;
                var stock = stockRows[row];
                PinReference("market-stock", "row", () => owner.inventory.market.parts[sourceOrdinal], sourceOrdinal);
                PinValue("market-stock", "units", () => owner.inventory.market.parts[sourceOrdinal].units, sourceOrdinal);
                PinValue("market-stock", "initial-units", () => owner.inventory.market.parts[sourceOrdinal].initialUnits, sourceOrdinal);
                PinValue("market-stock", "delivery-percent", () => owner.inventory.market.parts[sourceOrdinal].deliveryPercent, sourceOrdinal);
                var ids = stock.definitions;
                PinReference("market-stock", "definition-aliases", () => owner.inventory.market.parts[sourceOrdinal].definitions, sourceOrdinal);
                PinValue("market-stock", "definition-alias-count", () => owner.inventory.market.parts[sourceOrdinal].definitions.Count, sourceOrdinal);
                for (int alias = 0; alias < ids.Count; alias++)
                {
                    int aliasOrdinal = alias;
                    PinValue("market-stock-alias", "definition-id", () => owner.inventory.market.parts[sourceOrdinal].definitions[aliasOrdinal], sourceOrdinal);
                }
            }
        }

        internal void PinReservations(PlayerProfile owner, string carId, bool matches, bool includeOwnerReservation)
        {
            var cart = owner.inventory.cart;
            PinReference("reservation", "cart", () => owner.inventory.cart);
            if (cart == null) return;
            PinValue("reservation", "version", () => owner.inventory.cart.version);
            if (cart.version != 1) return;
            PinValue("reservation", "completed-runs", () => owner.vehicleStock.completedRuns);
            PinValue("reservation", "expires-run", () => owner.inventory.cart.expiresRun);
            if (owner.vehicleStock.completedRuns > cart.expiresRun) return;
            var holds = cart.supply;
            PinReference("reservation", "supply", () => owner.inventory.cart.supply);
            if (holds != null)
            {
                PinValue("reservation", "supply-count", () => owner.inventory.cart.supply.Count);
                for (int hold = 0; hold < holds.Count; hold++)
                {
                    int holdOrdinal = hold;
                    var value = holds[hold];
                    PinReference("reservation-hold", "row", () => owner.inventory.cart.supply[holdOrdinal], holdOrdinal);
                    if (value == null) continue;
                    PinValue("reservation-hold", "definition-id", () => owner.inventory.cart.supply[holdOrdinal].definitionId, holdOrdinal);
                    PinValue("reservation-hold", "units", () => owner.inventory.cart.supply[holdOrdinal].units, holdOrdinal);
                    PinValue("reservation-hold", "generation", () => owner.inventory.cart.supply[holdOrdinal].generation, holdOrdinal);
                }
            }
            if (cart.carId == carId || includeOwnerReservation && !matches)
                PinValue("reservation", "car-id", () => owner.inventory.cart.carId);
            if (cart.carId != carId) return;
            PinValue("reservation", "created-run", () => owner.inventory.cart.createdRun);
            PinValue("reservation", "generation", () => owner.inventory.cart.generation);
            var lines = cart.lines;
            PinReference("reservation", "lines", () => owner.inventory.cart.lines);
            if (lines != null)
            {
                PinValue("reservation", "line-count", () => owner.inventory.cart.lines.Count);
                for (int row = 0; row < lines.Count; row++)
                {
                    int rowOrdinal = row;
                    var line = lines[row];
                    PinReference("reservation-line", "row", () => owner.inventory.cart.lines[rowOrdinal], rowOrdinal);
                    if (line == null) continue;
                    PinValue("reservation-line", "action", () => owner.inventory.cart.lines[rowOrdinal].action, rowOrdinal);
                    PinValue("reservation-line", "definition-id", () => owner.inventory.cart.lines[rowOrdinal].definitionId, rowOrdinal);
                    PinValue("reservation-line", "quantity", () => owner.inventory.cart.lines[rowOrdinal].quantity, rowOrdinal);
                    PinValue("reservation-line", "install", () => owner.inventory.cart.lines[rowOrdinal].install, rowOrdinal);
                    PinValue("reservation-line", "prepared-block", () => owner.inventory.cart.lines[rowOrdinal].preparedBlock, rowOrdinal);
                    PinValue("reservation-line", "preparation-owner", () => owner.inventory.cart.lines[rowOrdinal].preparationOwner, rowOrdinal);
                    PinValue("reservation-line", "asset-id", () => owner.inventory.cart.lines[rowOrdinal].assetId, rowOrdinal);
                    PinValue("reservation-line", "role", () => owner.inventory.cart.lines[rowOrdinal].role, rowOrdinal);
                    PinValue("reservation-line", "destination-id", () => owner.inventory.cart.lines[rowOrdinal].destinationId, rowOrdinal);
                    PinValue("reservation-line", "destination", () => owner.inventory.cart.lines[rowOrdinal].destination, rowOrdinal);
                    var positions = line.positions;
                    PinReference("reservation-line", "positions", () => owner.inventory.cart.lines[rowOrdinal].positions, rowOrdinal);
                    if (positions == null) continue;
                    PinValue("reservation-line", "positions-count", () => owner.inventory.cart.lines[rowOrdinal].positions.Count, rowOrdinal);
                    for (int pos = 0; pos < positions.Count; pos++)
                    {
                        int positionOrdinal = pos;
                        PinValue("reservation-line-position", "position", () => owner.inventory.cart.lines[rowOrdinal].positions[positionOrdinal], rowOrdinal);
                    }
                }
            }
        }

        internal CartQueryReadProvenance[] Provenance => dependencies?.ToArray();

        internal bool IsCurrent
        {
            get
            {
                try
                {
                    for (int index = 0; index < checks.Count; index++)
                        if (!checks[index]()) return false;
                    return true;
                }
                catch { return false; }
            }
        }

        static string Fingerprint<T>(T value)
        {
            if (ReferenceEquals(value, null)) return "null";
            if (value is IFormattable formatted)
                return formatted.ToString(null, CultureInfo.InvariantCulture);
            return value.ToString();
        }
    }

    internal sealed class CartQueryCapturedValidationException : Exception
    {
        internal readonly string CapturedErrorType;
        internal readonly string CapturedErrorMessage;
        internal readonly string CapturedErrorParameterName;

        internal CartQueryCapturedValidationException(string errorType, string errorMessage, string parameterName)
            : base(errorMessage)
        {
            CapturedErrorType = errorType;
            CapturedErrorMessage = errorMessage;
            CapturedErrorParameterName = parameterName;
        }
    }
}
