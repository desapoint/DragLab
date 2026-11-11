#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Data;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Editor characterization of the dormant typed block planner.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string TypedBlockReportFlag = "-draglabBlockPreparationReportFolder";

        public static void RunTypedBlockPreparation()
        {
            RunTypedBlockPreparationCore(includeCartRegressions: false);
        }

        public static void RunTypedBlockCartRegressions()
        {
            RunTypedBlockPreparationCore(includeCartRegressions: true);
        }

        static void RunTypedBlockPreparationCore(bool includeCartRegressions)
        {
            string folder = TypedBlockReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) =>
            {
                if (!passed) Debug.LogError("S06D2B1BLOCK|assertion-failed|" + label);
            }, folder, true);
            trace.Add("S06D2B1_TYPED_BLOCK_PREPARATION_V1");
            trace.Add("reference=LegacyBlockPreparationReference@84fe9f2;candidate=OrderedCartQueryProjection.PrepareBlock;runtime-json=must-be-zero");
            try
            {
                if (includeCartRegressions)
                {
                    L1DQueryRemainingBlockAndDuplicateVectors(trace);
                    trace.Add("CART_REGRESSIONS|completed|scope=affected remaining-block and duplicate vectors");
                }
                else
                {
                    RunTypedBlockBaselineModes(trace);
                    RunTypedBlockFailureAndRows(trace);
                    RunTypedBlockHeldStock(trace);
                    RunTypedBlockCaptureFailure(trace);
                }
                if (trace.Text.ToString().IndexOf("OPEN|", StringComparison.Ordinal) >= 0)
                    trace.Assert(false, "all authored block fixtures required by the focused checkpoint were available");
            }
            catch (Exception error)
            {
                trace.Assert(false, "Typed block runner caught " + error.GetType().FullName + " | " + error.Message);
                trace.Add("RUNNER_EXCEPTION|" + error.GetType().FullName + "|" + error.Message);
            }
            finally
            {
                trace.Add("RESULT|" + (trace.Failures == 0 ? "PASS" : "FAIL") + "|assertions=" + trace.Assertions + ";failures=" + trace.Failures);
                File.WriteAllText(Path.Combine(folder, includeCartRegressions
                    ? "S06D2B1_TYPED_BLOCK_CART_REGRESSIONS.txt" : "S06D2B1_TYPED_BLOCK_PREPARATION.txt"),
                    trace.Text.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
            }
            if (trace.Failures != 0)
                throw new InvalidOperationException("Typed block preparation checks failed: " + trace.Failures + " assertion(s). Report: " + folder);
        }

        static string TypedBlockReportFolder()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == TypedBlockReportFlag && i + 1 < args.Length) return args[i + 1];
                if (args[i].StartsWith(TypedBlockReportFlag + "=", StringComparison.Ordinal)) return args[i].Substring(TypedBlockReportFlag.Length + 1);
            }
            throw new ArgumentException("Pass an isolated report path with " + TypedBlockReportFlag + " <folder>.");
        }

        static void RunTypedBlockBaselineModes(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var baseline, out string carId, 20261110u);
            var car = baseline.cars.Single(value => value.instanceId == carId);
            var spec = baseline.catalog.Spec(car.vehicleId);
            string installedBlock = MechanicsOwnership.Definitions(baseline, car)[PartCategory.CylinderBlock];
            var offers = baseline.catalog.parts.Where(definition => definition != null && definition.category == PartCategory.CylinderBlock &&
                    definition.id != installedBlock && baseline.catalog.Fits(spec, definition))
                .OrderBy(definition => definition.price).ThenBy(definition => definition.id, StringComparer.Ordinal).ToArray();
            trace.Add("DISCOVERY|car=" + carId + ";vehicle=" + car.vehicleId + ";installedBlock=" + installedBlock +
                ";replacementOffers=" + string.Join(",", offers.Select(value => value.id)));
            trace.Assert(offers.Length > 0, "authored compatible replacement block exists");
            if (offers.Length == 0)
            {
                trace.Add("OPEN|typed-block-baseline|authored compatible replacement block unavailable");
                return;
            }

            var core = new PartCartLine { action = CartAction.NewSet, definitionId = offers[0].id, quantity = 1, install = true };
            var unrelated = new PartCartLine { action = CartAction.NewSet, definitionId = baseline.catalog.Find(installedBlock).id, quantity = 1 };
            var stale = new PartCartLine { action = CartAction.NewSet, definitionId = offers[0].id, quantity = 2,
                preparedBlock = true, preparationOwner = LegacyBlockPreparationReference.Owner(core) };
            var rows = new[] { unrelated, stale };
            foreach (BlockPreparationMode mode in Enum.GetValues(typeof(BlockPreparationMode)))
                CompareTypedBlockPlan(trace, "baseline-" + mode, baseline, carId, core, rows, mode, null);
            var quantityCore = core.Copy(); quantityCore.quantity = 2;
            CompareTypedBlockPlan(trace, "multiple-core-quantity", baseline, carId, quantityCore, Array.Empty<PartCartLine>(),
                BlockPreparationMode.Reuse, null);
            var nullPositionsCore = core.Copy();
            nullPositionsCore.positions = null;
            var nullPositionsRow = unrelated.Copy();
            nullPositionsRow.positions = null;
            var normalized = CompareTypedBlockPlan(trace, "null-positions-copy", baseline, carId, nullPositionsCore,
                new[] { nullPositionsRow }, BlockPreparationMode.Reuse, null);
            trace.Assert(normalized?.Ready == true && normalized.Lines.ToOwnedLines().All(row => row.positions != null)
                && nullPositionsCore.positions == null && nullPositionsRow.positions == null,
                "planner copies null position lists to empty without mutating the input rows");

            var requiredCategory = baseline.catalog.Recipe(car.vehicleId).Keys.FirstOrDefault(category =>
                MechanicalCatalog.EngineSlot(category) && category != PartCategory.CylinderBlock &&
                !PartSemantics.Optional(category, spec, MechanicsOwnership.Definitions(baseline, car), baseline.catalog));
            var fitted = requiredCategory == PartCategory.CylinderBlock ? null : car.installed.slots.FirstOrDefault(slot => slot.slot == requiredCategory.ToString());
            if (fitted != null)
            {
                CompareTypedBlockPlan(trace, "manual-explicit-keep", baseline, carId, core, rows, BlockPreparationMode.Manual,
                    new Dictionary<PartCategory, BlockPartChoice> { [requiredCategory] = new BlockPartChoice("Keep", fitted.partInstanceId) });
                if (baseline.catalog.Recipe(car.vehicleId).TryGetValue(requiredCategory, out var authoredNew))
                    CompareTypedBlockPlan(trace, "manual-explicit-new", baseline, carId, core, rows, BlockPreparationMode.Manual,
                        new Dictionary<PartCategory, BlockPartChoice> { [requiredCategory] = new BlockPartChoice("New", authoredNew) });
                CompareTypedBlockPlan(trace, "manual-unknown-source", baseline, carId, core, rows, BlockPreparationMode.Manual,
                    new Dictionary<PartCategory, BlockPartChoice> { [requiredCategory] = new BlockPartChoice("UnknownSource", fitted.partInstanceId) });
                var wrongSupportDefinition = baseline.catalog.parts.FirstOrDefault(definition => definition != null &&
                    definition.category != requiredCategory && baseline.catalog.Fits(spec, definition));
                if (wrongSupportDefinition != null)
                {
                    var wrongSupport = CompareTypedBlockPlan(trace, "manual-new-wrong-category", baseline, carId, core, rows,
                        BlockPreparationMode.Manual, new Dictionary<PartCategory, BlockPartChoice>
                        { [requiredCategory] = new BlockPartChoice("New", wrongSupportDefinition.id) });
                    trace.Assert(wrongSupport?.Error == "Supporting offer has the wrong component type." &&
                        wrongSupport.ErrorType == typeof(InvalidOperationException).FullName &&
                        wrongSupport.ErrorStage == CartQueryErrorStage.PhysicalResolve && wrongSupport.Current != null,
                        "Manual New rejects a real wrong-category authored offer at PhysicalResolve after Current");
                }
            }
            else
            {
                trace.Add("OPEN|typed-block-manual-keep|no actual fitted required support category");
                trace.Assert(false, "actual fitted required category exists for Manual Keep vector");
            }
            if (requiredCategory != PartCategory.CylinderBlock)
            {
                CompareTypedBlockPlan(trace, "manual-invalid-keep", baseline, carId, core, rows, BlockPreparationMode.Manual,
                    new Dictionary<PartCategory, BlockPartChoice> { [requiredCategory] = new BlockPartChoice("Keep", "missing-real-part") });
                var alternate = baseline.catalog.parts.FirstOrDefault(definition => definition != null && definition.category == requiredCategory &&
                    definition.id != (fitted == null ? null : baseline.parts.FirstOrDefault(part => part.instanceId == fitted.partInstanceId)?.definitionId) &&
                    baseline.catalog.Fits(spec, definition));
                if (alternate != null)
                {
                    var pending = new PartCartLine { action = CartAction.NewSet, definitionId = alternate.id, quantity = 1, install = true };
                    CompareTypedBlockPlan(trace, "retained-cart-support-row", baseline, carId, core,
                        new[] { unrelated, pending }, BlockPreparationMode.Reuse, null);
                }
                else
                {
                    trace.Add("OPEN|typed-block-retained-row|no authored alternate fitting component for " + requiredCategory);
                    trace.Assert(false, "authored alternate fitting required component exists for retained cart row");
                }

                if (fitted != null)
                {
                    var looseOwner = CartPreviewLiteralTestClone.Copy(baseline);
                    var looseCar = looseOwner.cars.Single(value => value.instanceId == carId);
                    var looseBinding = looseCar.installed.slots.First(slot => slot.slot == requiredCategory.ToString());
                    string looseId = looseBinding.partInstanceId;
                    var loosePart = looseOwner.parts.Single(part => part.instanceId == looseId);
                    loosePart.condition.runningSeconds = 321.5;
                    loosePart.condition.distanceM = 5678.25;
                    if (loosePart.condition.elements.Length != 0)
                    {
                        loosePart.condition.elements[0].health = .75f;
                        loosePart.condition.elements[0].wearRemainder = .0001;
                        EngineElementService.RefreshAggregate(loosePart.condition);
                    }
                    SharedInventory.Move(looseOwner, looseId, InventoryKind.Storage, SharedInventory.Garage);
                    var loosePlanCore = core.Copy();
                    var loosePlan = CompareTypedBlockPlan(trace, "actual-owned-support-" + requiredCategory, looseOwner, carId, loosePlanCore,
                        Array.Empty<PartCartLine>(), BlockPreparationMode.Reuse, null);
                    RequireFittedBlockAsset(trace, "owned support", loosePlan, loosePart);
                }
            }

            var oldBlockBinding = car.installed.slots.First(slot => slot.slot == nameof(PartCategory.CylinderBlock));
            var movedOwner = CartPreviewLiteralTestClone.Copy(baseline);
            var movedPart = movedOwner.parts.Single(part => part.instanceId == oldBlockBinding.partInstanceId);
            movedPart.condition.runningSeconds = 123.75;
            movedPart.condition.distanceM = 2345.5;
            SharedInventory.Move(movedOwner, oldBlockBinding.partInstanceId, InventoryKind.Storage, SharedInventory.Garage);
            var movedCore = new PartCartLine { action = CartAction.Move, assetId = oldBlockBinding.partInstanceId,
                definitionId = installedBlock, quantity = 1, destination = InventoryKind.Storage, destinationId = SharedInventory.Garage };
            var movedPlan = CompareTypedBlockPlan(trace, "actual-moved-block-core", movedOwner, carId, movedCore,
                Array.Empty<PartCartLine>(), BlockPreparationMode.Reuse, null);
            RequireFittedBlockAsset(trace, "moved core", movedPlan, movedPart);

            var usedStock = baseline.inventory.dealer.FirstOrDefault(stock => stock != null && stock.IsPart &&
                baseline.catalog.Find(stock.DefinitionId)?.category == PartCategory.CylinderBlock && stock.DefinitionId != installedBlock);
            var usedOwner = CartPreviewLiteralTestClone.Copy(baseline);
            if (usedStock == null)
            {
                var usedCar = usedOwner.cars.Single(value => value.instanceId == carId);
                var usedSpec = usedOwner.catalog.Spec(usedCar.vehicleId);
                var usedDefinition = offers.FirstOrDefault(definition => usedOwner.catalog.Fits(usedSpec, definition));
                if (usedDefinition != null)
                {
                    uint supplySeed = 0x42A19u;
                    int before = usedOwner.inventory.dealer.Count;
                    PartsMarket.AddUsedSupply(usedOwner, usedSpec, usedDefinition, "typed-block/actual-used/" + usedDefinition.id, ref supplySeed);
                    usedStock = usedOwner.inventory.dealer.Skip(before).FirstOrDefault(stock => stock != null && stock.IsPart && stock.DefinitionId == usedDefinition.id);
                }
            }
            if (usedStock != null)
            {
                var usedCore = new PartCartLine { action = CartAction.BuyUsed, assetId = usedStock.Id,
                    definitionId = usedStock.DefinitionId, quantity = 1, install = true };
                var usedPlan = CompareTypedBlockPlan(trace, "actual-used-block-core", usedOwner, carId, usedCore,
                    Array.Empty<PartCartLine>(), BlockPreparationMode.Reuse, null);
                RequireFittedBlockAsset(trace, "used core", usedPlan, usedStock.part);
            }
            else
            {
                trace.Add("OPEN|typed-block-used-core|actual authored used-block generator returned no physical dealer part");
                trace.Assert(false, "actual used block dealer identity exists for BuyUsed core coverage");
            }

            RunTypedBlockEfiTopology(trace);

            // The frozen planner is retained as an independent compatibility surface while
            // shared choice rules are extracted. Compare its current output with the frozen copy.
            var plannerInput = CartPreviewLiteralTestClone.Copy(baseline);
            var plannerRows = rows.Select(line => line.Copy()).ToArray();
            var plannerCore = core.Copy();
            var frozen = LegacyBlockPreparationReference.Build(plannerInput, carId, plannerCore, plannerRows,
                BlockPreparationMode.Reuse, null, ValuationPolicy.Defaults(), CartPreviewCharacterizationFixtures.FixedNowTicks);
            var live = BlockPreparation.Build(CartPreviewLiteralTestClone.Copy(baseline), carId, core.Copy(),
                rows.Select(line => line.Copy()).ToArray(), BlockPreparationMode.Reuse, null, ValuationPolicy.Defaults());
            trace.Assert(BlockPlansEquivalent(live, frozen), "legacy live and frozen block planner rules agree on normalized Reuse vector");
        }

        static void RequireFittedBlockAsset(Trace trace, string label, BlockPreparationResult plan, PartInstance expected)
        {
            var identity = CartApplyIdentityRef.Existing(expected.instanceId);
            var fitted = plan?.Proposed?.Build?.Components.SingleOrDefault(component => component.Identity == identity);
            trace.Assert(fitted?.Part != null && fitted.Part.InstanceId == identity && fitted.DefinitionId == expected.definitionId,
                label + " / Proposed uses the actual persisted part identity and authored definition");
            var expectedCondition = new CartApplyConditionSnapshot(expected.condition, CartApplyIdentityRef.Existing,
                new CartApplyCaptureContext());
            var aliases = new Dictionary<string, string>();
            trace.Assert(fitted?.Part?.Condition != null &&
                TypedCanonical(BlockConditionValues(fitted.Part.Condition), aliases) ==
                TypedCanonical(BlockConditionValues(expectedCondition), aliases),
                label + " / Proposed preserves exact condition, wear history, fault and member identity values");
        }

        static object[] BlockConditionValues(CartApplyConditionSnapshot condition)
        {
            return new object[] { condition.Health, condition.Failed, condition.FailureReason, condition.LastService,
                condition.RunningSeconds, condition.DistanceM, condition.StressExposure, condition.TemperatureC,
                condition.SlipEnergyJ, condition.Deposits, condition.LeakSeverity, condition.AdjustmentError,
                condition.ServiceWearRemainder, condition.ServiceCount, condition.ReconditionCount, condition.Clutch,
                condition.Elements?.Select(BlockElementValues).ToArray(), condition.Tires?.Select(BlockElementValues).ToArray() };
        }

        static object[] BlockElementValues(CartApplyElementSnapshot element)
        {
            // ObjectOrdinal represents capture order across the build. Physical member identity is Id.
            return element == null ? null : new object[] { element.TypeName, element.Role, element.DefinitionId,
                element.FailureReason, element.Id, element.Health, element.Severity, element.Cylinder, element.Valve,
                element.WearRemainder, element.TemperatureC, element.SlipEnergyJ, element.DistanceM,
                element.LastContactWorkJ, element.ConsumedLife, element.RunningSeconds, element.Fault, element.TireFailed };
        }

        static BlockPreparationResult CompareTypedBlockPlan(Trace trace, string label, PlayerProfile source, string carId,
            PartCartLine core, PartCartLine[] rows, BlockPreparationMode mode,
            IReadOnlyDictionary<PartCategory, BlockPartChoice> manual)
        {
            var candidateOwner = CartPreviewLiteralTestClone.Copy(source);
            var legacyOwner = CartPreviewLiteralTestClone.Copy(source);
            string originalBefore = SourceSnapshot(source), originalCatalogBefore = CatalogSnapshot(source);
            object[] originalReferences = C0ProfileReferences(source);
            string sourceBefore = SourceSnapshot(candidateOwner), catalogBefore = CatalogSnapshot(candidateOwner);
            object[] referencesBefore = C0ProfileReferences(candidateOwner);
            string rowBefore = RowsSnapshot(rows), coreBefore = RowsSnapshot(new[] { core });
            var captured = CartQueryInput.Capture(rows);
            string capturedRowsBefore = RowsSnapshot(captured.ToOwnedLines());
            var typedCore = new CartQueryLine(0, core);
            var typedManual = manual == null ? null : new Dictionary<PartCategory, BlockPartChoice>(manual);
            var inputReferences = new[] { (object)captured, typedCore };
            long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            var randomBefore = UnityEngine.Random.state;
            BlockPreparationResult result = null;
            RuntimeEntropy.IdentityObservation identities = null;
            using (identities = RuntimeEntropy.BeginIdentityObservation())
            using (RuntimeDataEncodingProbe.Measure("typed-block/" + label))
            {
                result = OrderedCartQueryProjection.PrepareBlock(candidateOwner, carId, typedCore, captured, mode,
                    typedManual, ValuationPolicy.Defaults(), L1DQueryEmptyReservations(),
                    new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks));
            }
            long jsonDelta = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount - jsonBefore;
            var expected = LegacyBlockPreparationReference.Build(legacyOwner, carId, core, rows,
                mode, manual == null ? null : new Dictionary<PartCategory, BlockPartChoice>(manual), ValuationPolicy.Defaults(),
                CartPreviewCharacterizationFixtures.FixedNowTicks);

            trace.Assert(result != null && result.Owner == expected.Owner && result.Total == expected.Total &&
                result.Ready == expected.Ready && result.Error == expected.Error,
                label + " / owner, total, readiness and exact error match frozen planner");
            if (label.StartsWith("baseline-", StringComparison.Ordinal) || label == "manual-explicit-keep" ||
                label == "manual-explicit-new" || label == "retained-cart-support-row" ||
                label.StartsWith("actual-owned-support-", StringComparison.Ordinal) || label == "actual-moved-block-core" ||
                label == "actual-used-block-core" || label == "topology-efi-controls-required" ||
                label == "topology-carb-controls-optional")
                trace.Assert(result?.Ready == true && expected.Ready,
                    label + " / actual authored plan reaches intended ready selection");
            if (label.StartsWith("missing-required-", StringComparison.Ordinal))
                trace.Assert(result?.Ready == false && result.Error != null && result.Error.StartsWith("Required components / faults: ", StringComparison.Ordinal),
                    label + " / controlled missing hardware remains not ready with the expected readiness error");
            trace.Assert(BlockChoicesEquivalent(result?.Choices, expected.Choices), label + " / ordered category choices match frozen planner");
            var actualRows = result?.Lines?.ToOwnedLines() ?? Array.Empty<PartCartLine>();
            trace.Assert(BlockRowsEquivalent(actualRows, expected.Lines), label + " / exact ordered rows, tags and line fields match frozen planner");
            if (label == "retained-cart-support-row")
                trace.Assert(result?.Choices?.Any(choice => choice.Source == "Cart") == true,
                    label + " / retained authored install is selected as Cart support");
            if (label.StartsWith("actual-owned-support-", StringComparison.Ordinal))
                trace.Assert(result?.Choices?.Any(choice => choice.Source == "Owned") == true,
                    label + " / actual loose part is selected as Owned support");

            if (result != null && expected.Current != null)
                trace.Assert(L1DInspectionProjectionMatches(result.Current?.Inspection, expected.Current), label + " / Current physical inspection matches frozen planner");
            if (result != null && expected.Proposed != null)
                trace.Assert(L1DInspectionProjectionMatches(result.Proposed?.Inspection, expected.Proposed), label + " / Proposed physical inspection matches frozen planner");
            if (result != null && expected.Healthy != null)
                trace.Assert(L1DInspectionProjectionMatches(result.Healthy?.Inspection, expected.Healthy), label + " / Proposed No Wear matches frozen planner");
            trace.Assert(result == null || (result.Current != null) == (expected.Current != null) &&
                (result.Proposed != null) == (expected.Proposed != null) && (result.Healthy != null) == (expected.Healthy != null),
                label + " / inspection stage presence matches frozen planner");
            trace.Assert((result?.Stats != null) == (expected.Current != null && expected.Proposed != null),
                label + " / Tuning Summary presence follows actual Current and Proposed");
            if (result?.Stats != null)
            {
                var expectedStats = expected.Current == null ? null : InspectionStatPresentation.Capture(carId,
                    expected.Current, expected.Proposed, new InspectionStatRequest(InspectionStatViews.TuningSummary));
                trace.Assert(result.Stats.TargetCarId == carId && result.Stats.HasProposed && expectedStats != null &&
                    TypedBlockStatsCanonical(result.Stats) == TypedBlockStatsCanonical(expectedStats),
                    label + " / owned Tuning Summary values and ordering match frozen CarInspection pair");
            }

            trace.Assert(sourceBefore == SourceSnapshot(candidateOwner) && catalogBefore == CatalogSnapshot(candidateOwner) &&
                C0SameReferences(referencesBefore, C0ProfileReferences(candidateOwner)), label + " / borrowed owner graph, references and catalog remain unchanged");
            trace.Assert(originalBefore == SourceSnapshot(source) && originalCatalogBefore == CatalogSnapshot(source) &&
                C0SameReferences(originalReferences, C0ProfileReferences(source)), label + " / caller-owned source graph and references remain unchanged");
            trace.Assert(rowBefore == RowsSnapshot(rows) && coreBefore == RowsSnapshot(new[] { core }) &&
                capturedRowsBefore == RowsSnapshot(captured.ToOwnedLines()) && inputReferences.Length == 2 &&
                captured.Count == rows.Length && typedCore.DefinitionId == core.definitionId,
                label + " / caller cart, core and captured inputs remain unchanged");
            trace.Assert(jsonDelta == 0, label + " / zero observed runtime JSON calls (delta=" + jsonDelta + ")");
            trace.Assert(identities != null && identities.Closed && !identities.Overflowed && identities.Count == 0,
                label + " / no gameplay identity allocation");
            trace.Assert(randomBefore.Equals(UnityEngine.Random.state), label + " / Unity random state unchanged");
            if (result?.Choices?.Length > 0)
            {
                var exposedChoices = result.Choices;
                exposedChoices[0] = null;
                trace.Assert(result.Choices[0] != null, label + " / Choices returns a defensive array");
            }
            if (result?.Lines?.Count > 0)
            {
                var exposedLines = result.Lines.ToOwnedLines();
                string expectedFirst = exposedLines[0]?.definitionId;
                if (exposedLines[0] != null) exposedLines[0].definitionId = "mutated-check-copy";
                trace.Assert(result.Lines.ToOwnedLines()[0]?.definitionId == expectedFirst,
                    label + " / Lines exposes only copied PartCartLine values");
            }
            trace.Add("BLOCK_CASE|" + label + "|mode=" + mode + "|ready=" + (result?.Ready.ToString() ?? "<null>") +
                "|total=" + (result?.Total.ToString() ?? "<null>") + "|error=" + (result?.Error ?? "<none>") +
                "|rows=" + actualRows.Length + "|choices=" + (result?.Choices?.Length ?? 0) + "|json=" + jsonDelta +
                "|identityEvents=" + (identities?.Count ?? -1));
            return result;
        }

        static void RunTypedBlockFailureAndRows(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out string carId, 20261111u);
            var car = profile.cars.Single(value => value.instanceId == carId);
            string installed = MechanicsOwnership.Definitions(profile, car)[PartCategory.CylinderBlock];
            string blockId = profile.catalog.parts.First(value => value != null && value.category == PartCategory.CylinderBlock &&
                value.id != installed &&
                profile.catalog.Fits(profile.catalog.Spec(car.vehicleId), value)).id;
            var core = new PartCartLine { action = CartAction.NewSet, definitionId = blockId, quantity = 1, install = true };
            var unrelated = new PartCartLine { action = CartAction.NewSet, definitionId = profile.catalog.parts.First(value => value.category == PartCategory.HeadIntake).id, quantity = 1 };
            var oldOwner = LegacyBlockPreparationReference.Owner(core);
            var existing = new PartCartLine { action = CartAction.NewSet, definitionId = blockId, quantity = 1,
                preparedBlock = true, preparationOwner = oldOwner };
            CompareTypedBlockPlan(trace, "same-owner-removal-unrelated-order", profile, carId, core, new[] { unrelated, existing }, BlockPreparationMode.Reuse, null);

            var required = profile.catalog.Recipe(car.vehicleId).Keys.Where(category => MechanicalCatalog.EngineSlot(category) && category != PartCategory.CylinderBlock)
                .FirstOrDefault(category => !PartSemantics.Optional(category, profile.catalog.Spec(car.vehicleId), MechanicsOwnership.Definitions(profile, car), profile.catalog));
            if (!Enum.IsDefined(typeof(PartCategory), required) || required == PartCategory.CylinderBlock)
            {
                trace.Add("OPEN|typed-block-missing-required|actual authored required engine component unavailable");
                trace.Assert(false, "authored required engine component exists for partial-failure fixture");
                return;
            }
            var missingProfile = CartPreviewLiteralTestClone.Copy(profile);
            var missingCar = missingProfile.cars.Single(value => value.instanceId == carId);
            var binding = missingCar.installed.slots.FirstOrDefault(slot => slot.slot == required.ToString());
            if (binding == null)
            {
                trace.Add("OPEN|typed-block-missing-required|fitted binding unavailable for " + required);
                trace.Assert(false, "required component has a real fitted binding to remove");
                return;
            }
            missingCar.installed.slots.Remove(binding);
            missingProfile.parts.RemoveAll(part => part.instanceId == binding.partInstanceId);
            CompareTypedBlockPlan(trace, "missing-required-" + required, missingProfile, carId, core,
                Array.Empty<PartCartLine>(), BlockPreparationMode.Manual,
                new Dictionary<PartCategory, BlockPartChoice> { [required] = new BlockPartChoice("Missing") });

            var wrongCategory = profile.catalog.parts.First(definition => definition != null && definition.category == PartCategory.HeadIntake);
            var wrongCore = new PartCartLine { action = CartAction.NewSet, definitionId = wrongCategory.id, quantity = 1, install = true };
            var wrongCandidate = OrderedCartQueryProjection.PrepareBlock(CartPreviewLiteralTestClone.Copy(profile), carId,
                new CartQueryLine(0, wrongCore), CartQueryInput.Capture(Array.Empty<PartCartLine>()), BlockPreparationMode.Reuse,
                null, ValuationPolicy.Defaults(), L1DQueryEmptyReservations(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks));
            var wrongFrozen = LegacyBlockPreparationReference.Build(CartPreviewLiteralTestClone.Copy(profile), carId,
                wrongCore, Array.Empty<PartCartLine>(), BlockPreparationMode.Reuse, null, ValuationPolicy.Defaults(),
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            trace.Assert(wrongCandidate.Error == wrongFrozen.Error && wrongCandidate.Error == "Choose a compatible engine block." &&
                wrongCandidate.ErrorType == typeof(InvalidOperationException).FullName && wrongCandidate.ErrorStage == CartQueryErrorStage.ApiRequest &&
                wrongCandidate.Current == null && wrongCandidate.Lines.Count == 0,
                "wrong-category source returns exact pre-Current stage, error and empty rows");

        }

        static void RunTypedBlockEfiTopology(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var normalized, out _, 20261114u);
            var vehicle = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").SingleOrDefault(value => value != null && value.spec.id == "v8-muscle");
            if (vehicle == null)
            {
                trace.Add("OPEN|typed-block-efi-topology|authored v8-muscle VehicleDefinition unavailable");
                trace.Assert(false, "authored v8-muscle VehicleDefinition exists");
                return;
            }
            var owner = CartPreviewLiteralTestClone.Copy(normalized);
            string carId = VehicleCollection.Buy(owner, owner.catalog, new VehicleOffer
            {
                model = vehicle.spec.id, price = 1, stock = vehicle.CreateStockTune(), paint = "#FFFFFF"
            });
            var car = owner.cars.Single(value => value.instanceId == carId);
            var definitions = MechanicsOwnership.Definitions(owner, car);
            string controlsAsset = null;
            if (definitions.TryGetValue(PartCategory.Controls, out var controlsDefinition))
            {
                var controlBinding = car.installed.slots.FirstOrDefault(slot => slot.slot == PartCategory.Controls.ToString());
                var controlPart = controlBinding == null ? null : owner.parts.FirstOrDefault(part => part.instanceId == controlBinding.partInstanceId);
                if (controlPart != null)
                {
                    controlsAsset = controlPart.instanceId;
                    SharedInventory.Move(owner, controlPart.instanceId, InventoryKind.Storage, SharedInventory.Garage);
                }
            }
            car = owner.cars.Single(value => value.instanceId == carId);
            definitions = MechanicsOwnership.Definitions(owner, car);
            var carbSpec = owner.catalog.Resolve(car.vehicleId, definitions, car.tune).spec;
            bool controlsOptionalBefore = PartSemantics.Optional(PartCategory.Controls, carbSpec, definitions, owner.catalog);
            trace.Add("EFI_TOPOLOGY|car=" + carId + ";controlsAssetMoved=" + (controlsAsset ?? "<absent>") +
                ";controlsPresentBefore=" + definitions.ContainsKey(PartCategory.Controls) + ";optionalBefore=" + controlsOptionalBefore);
            trace.Assert(car.vehicleId == "v8-muscle" && !definitions.ContainsKey(PartCategory.Controls) && controlsOptionalBefore,
                "actual carbureted v8-muscle begins without required Controls hardware");

            const string efiId = "v8-muscle/FuelSystem/EfiThrottleBody";
            const string controlsId = "v8-muscle/Controls/EfiStreet";
            var efi = owner.catalog.Find(efiId);
            var controls = owner.catalog.Find(controlsId);
            trace.Assert(efi?.category == PartCategory.FuelSystem && controls?.category == PartCategory.Controls,
                "authored EFI and EFI Controls definitions exist with their actual categories");
            if (efi == null || controls == null) return;
            var efiRows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = efiId, quantity = 1, install = true } };
            // Build the independent post-row oracle on one graph so all identities and bindings refer to it.
            var efiOracleOwner = CartPreviewLiteralTestClone.Copy(owner);
            var efiOracleCar = efiOracleOwner.cars.Single(value => value.instanceId == carId);
            var efiPreview = LegacyCartPreviewOracle.PreviewProfile(efiOracleOwner, efiOracleCar, efiRows);
            var efiOracleCarAfter = efiPreview.cars.Single(value => value.instanceId == carId);
            var efiDefinitions = MechanicsOwnership.Definitions(efiPreview, efiOracleCarAfter);
            var efiSpec = efiPreview.catalog.Resolve(efiOracleCarAfter.vehicleId, efiDefinitions, efiOracleCarAfter.tune).spec;
            bool controlsOptionalAfter = PartSemantics.Optional(PartCategory.Controls, efiSpec, efiDefinitions, efiPreview.catalog);
            trace.Assert(!efiDefinitions.ContainsKey(PartCategory.Controls) && !controlsOptionalAfter,
                "retained authored EFI row makes Controls required while preserving the actual missing Controls hardware");
            trace.Assert(owner.catalog.Fits(efiSpec, controls),
                "authored EFI Controls definition fits the independently resolved EFI topology");

            string installedBlock = MechanicsOwnership.Definitions(owner, car).TryGetValue(PartCategory.CylinderBlock, out var blockId)
                ? blockId : null;
            var replacementBlock = owner.catalog.parts.FirstOrDefault(definition => definition != null && definition.category == PartCategory.CylinderBlock &&
                definition.id != installedBlock && owner.catalog.Fits(carbSpec, definition) && owner.catalog.Fits(efiSpec, definition));
            if (replacementBlock == null)
            {
                trace.Add("OPEN|typed-block-efi-topology|no actual authored cylinder block fits both carb and EFI resolved specs");
                trace.Assert(false, "actual block fits both independently resolved authored topologies");
                return;
            }
            var core = new PartCartLine { action = CartAction.NewSet, definitionId = replacementBlock.id, quantity = 1, install = true };
            var manual = new Dictionary<PartCategory, BlockPartChoice>
            {
                [PartCategory.Controls] = new BlockPartChoice("New", controlsId)
            };
            var withEfi = CompareTypedBlockPlan(trace, "topology-efi-controls-required", owner, carId, core, efiRows,
                BlockPreparationMode.Manual, manual);
            trace.Assert(withEfi?.Ready == true && withEfi.Choices.Any(choice => choice.Category == PartCategory.Controls &&
                choice.Source == "New" && choice.Id == controlsId),
                "typed planner emits exact authored EFI Controls New choice after EFI alters the target topology");
            var preparedOwner = LegacyBlockPreparationReference.Owner(core);
            var preparedRows = withEfi?.Lines?.ToOwnedLines() ?? Array.Empty<PartCartLine>();
            trace.Assert(preparedRows.Length >= 3 && preparedRows[0].definitionId == efiId &&
                preparedRows[1].definitionId == core.definitionId && preparedRows[1].preparedBlock &&
                preparedRows.Skip(2).Any(row => row.definitionId == controlsId && row.preparationOwner == preparedOwner),
                "typed output keeps retained EFI first, appends the replacement core, then its owned Controls support row");

            var withoutEfi = CompareTypedBlockPlan(trace, "topology-carb-controls-optional", owner, carId, core,
                Array.Empty<PartCartLine>(), BlockPreparationMode.Manual, manual);
            trace.Assert(withoutEfi?.Ready == true && withoutEfi.Choices.All(choice => choice.Category != PartCategory.Controls) &&
                !withoutEfi.Lines.ToOwnedLines().Any(row => row.definitionId == controlsId),
                "control run without retained EFI has no Controls choice or support purchase");
        }

        static void RunTypedBlockHeldStock(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out string carId, 20261112u);
            var car = profile.cars.Single(value => value.instanceId == carId);
            string installed = MechanicsOwnership.Definitions(profile, car)[PartCategory.CylinderBlock];
            var block = profile.catalog.parts.First(value => value != null && value.category == PartCategory.CylinderBlock &&
                value.id != installed &&
                profile.catalog.Fits(profile.catalog.Spec(car.vehicleId), value));
            var stock = PartsMarket.Stock(profile, block);
            if (stock == null)
            {
                // Keep the authored product identity and build one controlled valid market row for this fixture.
                stock = new NewPartStock { units = 1, initialUnits = 1, deliveryPercent = 10, discovered = true };
                stock.definitions.Add(block.id);
                profile.inventory.market.parts.Add(stock);
                profile.inventory.market.index = null;
            }
            trace.Assert(PartsMarket.Stock(profile, block) != null, "active hold fixture uses actual authored product identity in market stock");
            stock.units = 1; stock.initialUnits = Math.Max(1, stock.initialUnits);
            var core = new PartCartLine { action = CartAction.NewSet, definitionId = block.id, quantity = 2, install = true };
            var heldCore = core.Copy(); heldCore.preparedBlock = true;
            heldCore.preparationOwner = LegacyBlockPreparationReference.Owner(core);
            CartReservations.Capture(profile, carId, new[] { heldCore });
            profile.inventory.usingCartReservation = true;
            SupplyQuote quote;
            try { quote = PartsMarket.Quote(profile, block, InventoryUnits.Count(profile, car, block), false, core.quantity); }
            finally { profile.inventory.usingCartReservation = false; }
            trace.Assert(profile.inventory.cart?.supply?.Sum(item => item.units) == 1 && quote.localUnits == 1 && quote.expressUnits > 0,
                "same prepared core has one held local unit and explicitly quotes remaining quantity as express");
            CompareTypedBlockPlan(trace, "active-prepared-core-hold-express-quantity", profile, carId, core, Array.Empty<PartCartLine>(), BlockPreparationMode.Reuse, null);
            trace.Assert(profile.inventory.cart != null && CartReservations.Active(profile) && profile.inventory.cart.carId == carId &&
                profile.inventory.cart.lines.Count == 1 && profile.inventory.cart.lines[0].preparedBlock,
                "typed planner leaves the matching active prepared-core reservation intact");
        }

        static void RunTypedBlockCaptureFailure(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var source, out string carId, 20261113u);
            var car = source.cars.Single(value => value.instanceId == carId);
            string installed = MechanicsOwnership.Definitions(source, car)[PartCategory.CylinderBlock];
            var block = source.catalog.parts.FirstOrDefault(definition => definition != null && definition.category == PartCategory.CylinderBlock &&
                definition.id != installed && source.catalog.Fits(source.catalog.Spec(car.vehicleId), definition));
            if (block == null)
            {
                trace.Add("OPEN|typed-block-capture-error|no actual replacement block");
                trace.Assert(false, "actual block exists for captured cart error timing");
                return;
            }
            var core = new PartCartLine { action = CartAction.NewSet, definitionId = block.id, quantity = 1, install = true };
            var typedOwner = CartPreviewLiteralTestClone.Copy(source);
            var input = CartQueryInput.Capture(TypedBlockThrowingRows());
            BlockPreparationResult typed;
            using (RuntimeDataEncodingProbe.Measure("typed-block/cart-enumerator-failure"))
                typed = OrderedCartQueryProjection.PrepareBlock(typedOwner, carId, new CartQueryLine(0, core), input,
                    BlockPreparationMode.Reuse, null, ValuationPolicy.Defaults(), L1DQueryEmptyReservations(),
                    new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks));
            var legacy = LegacyBlockPreparationReference.Build(CartPreviewLiteralTestClone.Copy(source), carId, core.Copy(),
                TypedBlockThrowingRows(), BlockPreparationMode.Reuse, null, ValuationPolicy.Defaults(),
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            trace.Assert(typed?.Current != null && legacy.Current != null, "throwing cart enumeration preserves captured Current inspection");
            trace.Assert(typed?.Lines?.Count == 0 && legacy.Lines != null && legacy.Lines.Count == 0,
                "throwing cart enumeration preserves empty ordered rows");
            trace.Assert(typed?.Error == legacy.Error && typed?.Error == "typed block cart enumeration sentinel",
                "throwing cart enumeration preserves the exact first error");
            trace.Assert(typed?.ErrorType == typeof(InvalidOperationException).FullName &&
                typed.ErrorStage == CartQueryErrorStage.PhysicalRow && typed.ErrorIndex == 0,
                "throwing cart enumeration preserves typed stage, exception type and row index");

            CompareTypedBlockInputFailure(trace, source, carId, core, null, "null-cart-source",
                typeof(ArgumentNullException).FullName, CartQueryErrorStage.PhysicalRow, -1);
            CompareTypedBlockInputFailure(trace, source, carId, core, new PartCartLine[] { null }, "null-cart-row",
                typeof(NullReferenceException).FullName, CartQueryErrorStage.PhysicalRow, 0);
        }

        static void CompareTypedBlockInputFailure(Trace trace, PlayerProfile source, string carId, PartCartLine core,
            IEnumerable<PartCartLine> rows, string label, string expectedType, CartQueryErrorStage expectedStage, int expectedIndex)
        {
            var typed = OrderedCartQueryProjection.PrepareBlock(CartPreviewLiteralTestClone.Copy(source), carId,
                new CartQueryLine(0, core.Copy()), CartQueryInput.Capture(rows), BlockPreparationMode.Reuse,
                null, ValuationPolicy.Defaults(), L1DQueryEmptyReservations(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks));
            var frozen = LegacyBlockPreparationReference.Build(CartPreviewLiteralTestClone.Copy(source), carId,
                core.Copy(), rows, BlockPreparationMode.Reuse, null, ValuationPolicy.Defaults(),
                CartPreviewCharacterizationFixtures.FixedNowTicks);
            trace.Assert(typed.Current != null && frozen.Current != null && typed.Lines.Count == 0 && frozen.Lines.Count == 0,
                label + " / Current remains available and rows remain empty");
            trace.Assert(typed.Error == frozen.Error && typed.ErrorType == expectedType && typed.ErrorStage == expectedStage &&
                typed.ErrorIndex == expectedIndex,
                label + " / exact frozen error, type, stage and input index" +
                " | actual=" + typed.ErrorType + ":" + typed.ErrorStage + ":" + typed.ErrorIndex + ":" + typed.Error +
                " | expected=" + expectedType + ":" + expectedStage + ":" + expectedIndex + ":" + frozen.Error);
        }

        static IEnumerable<PartCartLine> TypedBlockThrowingRows()
        {
            throw new InvalidOperationException("typed block cart enumeration sentinel");
#pragma warning disable 162
            yield break;
#pragma warning restore 162
        }

        static string TypedBlockStatsCanonical(InspectionStatPresentation presentation)
        {
            if (presentation == null) return "<null>";
            var text = new StringBuilder();
            text.Append(presentation.TargetCarId).Append('|').Append(presentation.HasProposed).Append('|');
            foreach (var section in presentation.Sections)
            {
                text.Append((int)section.View).Append('{');
                foreach (var group in section.Groups) TypedBlockAppendStatsGroup(text, group);
                text.Append('}');
            }
            return text.ToString();
        }

        static void TypedBlockAppendStatsGroup(StringBuilder text, InspectionStatGroup group)
        {
            text.Append(group.Id).Append(':').Append(group.Title).Append(':').Append(group.InitiallyCollapsed).Append('[');
            foreach (var row in group.Rows)
                text.Append(row.Id).Append('|').Append(row.Label).Append('|').Append(row.IsNumeric).Append('|')
                    .Append(row.CurrentNumber?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "<null>").Append('|')
                    .Append(row.ProposedNumber?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "<null>").Append('|')
                    .Append(row.CurrentText).Append('|').Append(row.ProposedText).Append('|')
                    .Append(row.Minimum.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                    .Append(row.Maximum.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                    .Append(row.BenefitDirection).Append('|').Append(row.Unit).Append('|').Append(row.Format).Append('|')
                    .Append(row.Information).Append('|').Append(row.Differs).Append(';');
            text.Append(']');
            foreach (var child in group.Children) TypedBlockAppendStatsGroup(text, child);
            text.Append("/group");
        }

        static bool BlockPlansEquivalent(BlockPreparationPlan actual, BlockPreparationPlan expected)
        {
            return actual != null && expected != null && actual.Owner == expected.Owner && actual.Total == expected.Total &&
                actual.Ready == expected.Ready && actual.Error == expected.Error && BlockRowsEquivalent(actual.Lines, expected.Lines) &&
                BlockChoicesEquivalent(actual.Choices.Select(pair => new BlockPreparationChoice(pair.Key, pair.Value.Source, pair.Value.Id)).ToArray(), expected.Choices);
        }

        static bool BlockRowsEquivalent(IReadOnlyList<PartCartLine> actual, IReadOnlyList<PartCartLine> expected)
        {
            if (actual == null || expected == null || actual.Count != expected.Count) return actual == null && expected == null;
            for (int i = 0; i < actual.Count; i++)
            {
                var a = actual[i]; var e = expected[i];
                if (a == null || e == null) { if (a != e) return false; else continue; }
                if (a.action != e.action || a.definitionId != e.definitionId || a.quantity != e.quantity || a.install != e.install ||
                    a.preparedBlock != e.preparedBlock || a.preparationOwner != e.preparationOwner || a.assetId != e.assetId ||
                    a.destination != e.destination || a.destinationId != e.destinationId || a.role != e.role ||
                    !(a.positions ?? new List<string>()).SequenceEqual(e.positions ?? new List<string>())) return false;
            }
            return true;
        }

        static bool BlockChoicesEquivalent(IReadOnlyList<BlockPreparationChoice> actual, IDictionary<PartCategory, BlockPartChoice> expected)
        {
            if (actual == null || expected == null || actual.Count != expected.Count) return actual == null && expected == null;
            var ordered = expected.ToArray();
            for (int i = 0; i < actual.Count; i++)
                if (actual[i] == null || actual[i].Category != ordered[i].Key || actual[i].Source != ordered[i].Value.Source || actual[i].Id != ordered[i].Value.Id) return false;
            return true;
        }

        static bool BlockChoicesEquivalent(BlockPreparationChoice[] actual, IDictionary<PartCategory, BlockPartChoice> expected)
            => BlockChoicesEquivalent((IReadOnlyList<BlockPreparationChoice>)actual, expected);
    }
}
#endif
