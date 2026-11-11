#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Editor-only characterization of the dormant owned no-wear cart inspection outputs.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string CartHealthyReportFlag = "-draglabCartHealthyReportFolder";

        public static void RunCartHealthyInspection()
        {
            string folder = CartHealthyReportFolder();
            Directory.CreateDirectory(folder);
            var trace = new Trace((passed, label) =>
            {
                if (!passed) Debug.LogError("S06D2B1HEALTHY|assertion-failed|" + label);
            }, folder, true);
            trace.Add("S06D2B1_CART_HEALTHY_INSPECTION_V1");
            trace.Add("scope=Editor-only dormant PhysicalOnly capability; fixture=authored and literal-cloned; oracle=LegacyCartPreviewOracle+local-frozen-reset");
            try
            {
                RunCartHealthyInspectionCase(trace, "healthy-current-only", planned: false, actual: false,
                    healthyCurrent: true, healthyProposed: false, probe: false);
                RunCartHealthyInspectionCase(trace, "healthy-proposed-only", planned: true, actual: false,
                    healthyCurrent: false, healthyProposed: true, probe: false);
                RunCartHealthyInspectionCase(trace, "healthy-both-and-probe", planned: true, actual: true,
                    healthyCurrent: true, healthyProposed: true, probe: true);
                RunCartHealthyMissingHardware(trace);
                RunCartHealthyEmptyAndFailureShapes(trace);
            }
            catch (Exception error)
            {
                trace.Assert(false, "Healthy inspection runner caught " + error.GetType().FullName + " | " + error.Message);
                trace.Add("RUNNER_EXCEPTION|" + error.GetType().FullName + "|" + error.Message);
            }
            finally
            {
                trace.Add("RESULT|" + (trace.Failures == 0 ? "PASS" : "FAIL") + "|assertions=" + trace.Assertions + ";failures=" + trace.Failures);
                File.WriteAllText(Path.Combine(folder, "S06D2B1_CART_HEALTHY_INSPECTION.txt"), trace.Text.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
            }
            if (trace.Failures != 0) throw new InvalidOperationException("Cart healthy inspection checks failed: " + trace.Failures + " assertion(s). Report: " + folder);
        }

        static string CartHealthyReportFolder()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == CartHealthyReportFlag && i + 1 < args.Length) return args[i + 1];
                if (args[i].StartsWith(CartHealthyReportFlag + "=", StringComparison.Ordinal)) return args[i].Substring(CartHealthyReportFlag.Length + 1);
            }
            throw new ArgumentException("Pass an isolated report path with " + CartHealthyReportFlag + " <folder>.");
        }

        static void RunCartHealthyInspectionCase(Trace trace, string label, bool planned,
            bool actual, bool healthyCurrent, bool healthyProposed, bool probe)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261107u);
            var car = owner.cars.Find(value => value != null && value.instanceId == carId);
            MakeCartHealthySource(owner, car);
            var rows = planned ? CartHealthyInstallRow(owner, car) : Array.Empty<PartCartLine>();
            trace.Assert(!planned || rows.Length == 1, label + " / planned-path fixture has a compatible authored install offer");
            trace.Assert(owner.parts.Any(part => part != null && part.slot == nameof(PartCategory.Tires) &&
                    part.condition.tires != null && part.condition.tires.Any(tire => tire.health < 1 && tire.consumedLife > 0)) &&
                owner.parts.Any(part => part != null && part.slot == nameof(PartCategory.ValveSprings) &&
                    part.condition.elements != null && part.condition.elements.Any(element => element.fault == ElementFault.WeakSpring)) &&
                (car.fluids.oilLitres < 2.5 || car.fluids.coolantLitres < 7.5),
                label + " / authored fixture contains independent tire wear, a valve-spring fault and low fluid");
            var input = CartQueryInput.Capture(rows);
            var output = new CartQueryOutputRequest(new[] { carId, carId },
                includeCurrent: actual, includeProposed: actual && planned, runUnassistedProbe: probe,
                includeHealthyCurrent: healthyCurrent, includeHealthyProposed: healthyProposed);
            var before = SourceSnapshot(owner);
            var references = C0ProfileReferences(owner);
            var marketIndex = C0MarketIndexSnapshot(owner);
            var catalogIndex = C0CatalogIndexSnapshot(owner.catalog);
            CartQueryResult result = null;
            var operations = L1DRecordCandidateOperations(() =>
            {
                using (RuntimeDataEncodingProbe.Measure("healthy-inspection/" + label))
                    result = L1DQueryInvoke(owner, carId, input, L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly,
                        output, ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),
                        false, false, trace, label);
            });

            var physical = result?.PhysicalResult;
            bool success = physical?.Success == true;
            trace.Assert(success, label + " / authentic source reaches successful physical result");
            int expectedCalculations = 2 * new[] { output.IncludeCurrent, output.IncludeProposed,
                output.IncludeHealthyCurrent, output.IncludeHealthyProposed }.Count(requested => requested);
            trace.Assert(operations.Count(operation => operation == CartQueryCheckOperation.PhysicalCalculation) == expectedCalculations &&
                operations.Count(operation => operation == CartQueryCheckOperation.PhysicalProbe) == (probe ? expectedCalculations : 0),
                label + " / runs only requested calculations and probes");
            trace.Assert(physical != null && (healthyCurrent ? physical.HealthyCurrent?.Length == 2 : physical.HealthyCurrent == null) &&
                (healthyProposed ? physical.HealthyProposed != null && physical.HealthyProposed.Length == 2 : physical.HealthyProposed == null),
                label + " / requested output shape is independent of ordinary inspection flags");
            trace.Assert(physical != null && (actual ? physical.Current?.Length == 2 : physical.Current == null) &&
                (actual && planned ? physical.Proposed?.Length == 2 : physical.Proposed == null),
                label + " / ordinary outputs retain their own request mask");
            if (success)
            {
                if (healthyCurrent)
                {
                    var expected = CartHealthyExpected(owner, carId, probe);
                    var snapshots = physical.HealthyCurrent;
                    trace.Assert(snapshots?.Length == 2 && snapshots.All(value => value != null && value.TargetCarId == carId &&
                        L1DInspectionProjectionMatches(value.Inspection, expected)),
                        label + " / current no-wear snapshot matches local frozen reset path field by field");
                    if (actual && physical.Current?.Length == 2 && snapshots?.Length == 2)
                        trace.Assert(physical.Current[0].Inspection.LowestTireHealth < snapshots[0].Inspection.LowestTireHealth,
                            label + " / ordinary inspection retains actual individual tire wear");
                }
                if (healthyProposed)
                {
                    var frozenOwner = CartPreviewLiteralTestClone.Copy(owner);
                    var frozenCar = frozenOwner.cars.Single(value => value.instanceId == carId);
                    var proposedOracle = LegacyCartPreviewOracle.PreviewProfile(frozenOwner, frozenCar, rows);
                    var expectedProposed = CartHealthyExpected(proposedOracle, carId, probe);
                    trace.Assert(physical.HealthyProposed != null && physical.HealthyProposed.Length == 2 &&
                        physical.HealthyProposed.All(value => value != null && value.TargetCarId == carId &&
                            L1DInspectionProjectionMatches(value.Inspection, expectedProposed)),
                        label + " / planned no-wear snapshot matches frozen legacy planned profile plus local reset");
                }
            }
            trace.Assert(before == SourceSnapshot(owner) && C0SameReferences(references, C0ProfileReferences(owner)) &&
                marketIndex == C0MarketIndexSnapshot(owner) && catalogIndex == C0CatalogIndexSnapshot(owner.catalog),
                label + " / source values, object graph and indexes remain unchanged");
            trace.Assert(output.TargetCarIds.Length == 2 && output.TargetCarIds[0] == carId && output.TargetCarIds[1] == carId,
                label + " / duplicate target order remains owned and exact");
        }

        static CarInspection CartHealthyExpected(PlayerProfile profile, string carId, bool runProbe)
        {
            var expectedProfile = CartPreviewLiteralTestClone.Copy(profile);
            var expectedCar = expectedProfile.cars.Find(value => value != null && value.instanceId == carId);
            // Frozen pre-refactor path: reset an independent profile clone before capture/resolution.
            foreach (var part in expectedProfile.parts.Where(value => value != null &&
                expectedCar.installed.slots.Any(slot => slot.partInstanceId == value.instanceId)))
                CartHealthyLocalReset(part);
            var build = InspectionBuild.Capture(expectedProfile, expectedCar);
            var simulation = CarInspection.PrepareCar(build);
            return CarInspection.CalculatePrepared(build, simulation, runProbe);
        }

        static void CartHealthyLocalReset(PartInstance part)
        {
            var c = part.condition;
            c.health = 1; c.failed = false; c.failureReason = string.Empty;
            c.deposits = c.leakSeverity = c.adjustmentError = c.stressExposure = c.serviceWearRemainder = 0;
            c.clutchOilCondition = 1;
            if (c.elements != null) foreach (var e in c.elements) if (e != null)
            { e.health = 1; e.fault = ElementFault.None; e.severity = 0; e.wearRemainder = 0; }
            if (c.tires != null) foreach (var t in c.tires) if (t != null)
            { t.health = 1; t.failed = false; t.consumedLife = 0; }
        }

        static void MakeCartHealthySource(PlayerProfile profile, OwnedCar car)
        {
            var tire = profile.parts.FirstOrDefault(part => part != null && part.slot == nameof(PartCategory.Tires) &&
                car.installed.slots.Any(slot => slot.partInstanceId == part.instanceId));
            if (tire != null && tire.condition.tires != null && tire.condition.tires.Length > 0)
            { tire.condition.tires[0].health = .42f; tire.condition.tires[0].consumedLife = .58; }
            var memberPart = profile.parts.FirstOrDefault(part => part != null && part.slot == nameof(PartCategory.ValveSprings) &&
                part.condition?.elements != null && part.condition.elements.Length > 0 &&
                car.installed.slots.Any(slot => slot.partInstanceId == part.instanceId));
            if (memberPart != null)
            { memberPart.condition.elements[0].health = .63f; memberPart.condition.elements[0].fault = ElementFault.WeakSpring; memberPart.condition.elements[0].severity = .17f; }
            car.fluids.oilLitres = Math.Min(car.fluids.oilLitres, .2f);
            car.fluids.coolantLitres = Math.Min(car.fluids.coolantLitres, .2f);
        }

        static PartCartLine[] CartHealthyInstallRow(PlayerProfile profile, OwnedCar car)
        {
            var offer = FindOffer(profile, car, PartCategory.HeadIntake, false);
            return offer == null ? Array.Empty<PartCartLine>() : new[] { new PartCartLine {
                action = CartAction.NewSet, definitionId = offer.id, quantity = 1, install = true } };
        }

        static void RunCartHealthyMissingHardware(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261109u);
            var otherCar = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(owner);
            string otherId = otherCar.instanceId;
            AssemblyOperations.Detach(owner, otherId);
            var targets = new[] { otherId, carId, otherId };
            var output = new CartQueryOutputRequest(targets, includeCurrent: true,
                runUnassistedProbe: true, includeHealthyCurrent: true);
            targets[0] = carId;
            var expected = CartHealthyExpected(owner, otherId, true);
            CartQueryResult result = null;
            var operations = L1DRecordCandidateOperations(() =>
            {
                using (RuntimeDataEncodingProbe.Measure("healthy-missing-hardware"))
                    result = L1DQueryInvoke(owner, carId, CartQueryInput.Capture(Array.Empty<PartCartLine>()),
                        L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly, output, ValuationPolicy.Defaults(),
                        new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false, trace,
                        "healthy-missing-hardware");
            });
            var physical = result?.PhysicalResult;
            var healthy = physical?.HealthyCurrent;
            trace.Assert(physical?.Success == true && healthy?.Length == 3 &&
                healthy.Select(value => value.TargetCarId).SequenceEqual(new[] { otherId, carId, otherId }),
                "healthy outputs preserve ordered distinct and duplicate targets and own the input array");
            trace.Assert(physical?.Current?.Length == 3 && physical.Current[0].EngineIdentity == null &&
                !physical.Current[0].Build.Drivable && !expected.source.build.Drivable && healthy?.Length == 3 &&
                L1DInspectionProjectionMatches(healthy[0].Inspection, expected),
                "no-wear preview does not invent an engine or clear the missing-engine warning");
            trace.Assert(operations.Count(operation => operation == CartQueryCheckOperation.PhysicalCalculation) == 6 &&
                operations.Count(operation => operation == CartQueryCheckOperation.PhysicalProbe) == 2,
                "missing-engine targets skip both ordinary and no-wear probes");
            if (healthy?.Length == 3)
            {
                healthy[0] = null;
                trace.Assert(physical.HealthyCurrent[0]?.TargetCarId == otherId, "healthy result returns defensive output arrays");
            }
        }

        static void RunCartHealthyEmptyAndFailureShapes(Trace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out var carId, 20261108u);
            var outputEmpty = new CartQueryOutputRequest(Array.Empty<string>(), includeHealthyCurrent: true, includeHealthyProposed: true);
            var empty = L1DQueryInvoke(owner, carId, CartQueryInput.Capture(Array.Empty<PartCartLine>()), L1DQueryEmptyReservations(),
                CartQueryPurpose.PhysicalOnly, outputEmpty, ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),
                false, false, trace, "healthy-empty-target-list");
            trace.Assert(empty?.PhysicalResult?.Success == true && empty.PhysicalResult.HealthyCurrent != null &&
                empty.PhysicalResult.HealthyCurrent.Length == 0 && empty.PhysicalResult.HealthyProposed.Length == 0,
                "empty target list produces requested empty owned arrays");
            var outputNull = new CartQueryOutputRequest(null, includeHealthyCurrent: true, includeHealthyProposed: true);
            var nullTargets = L1DQueryInvoke(owner, carId, CartQueryInput.Capture(Array.Empty<PartCartLine>()), L1DQueryEmptyReservations(),
                CartQueryPurpose.PhysicalOnly, outputNull, ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),
                false, false, trace, "healthy-null-target-list");
            trace.Assert(nullTargets?.PhysicalResult?.Success == true && nullTargets.PhysicalResult.HealthyCurrent == null &&
                nullTargets.PhysicalResult.HealthyProposed == null, "null target list preserves unrequested target shape");

            var badRows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = "missing/offer", quantity = 1 } };
            var failure = L1DQueryInvoke(owner, carId, CartQueryInput.Capture(badRows), L1DQueryEmptyReservations(),
                CartQueryPurpose.PhysicalOnly, new CartQueryOutputRequest(new[] { carId }, includeHealthyCurrent: true, includeHealthyProposed: true),
                ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),
                false, false, trace, "healthy-early-row-failure");
            trace.Assert(failure?.PhysicalResult?.Success == false && failure.PhysicalResult.ErrorStage == CartQueryErrorStage.PhysicalRow &&
                failure.PhysicalResult.HealthyCurrent == null &&
                failure.PhysicalResult.HealthyProposed == null, "physical row failure leaves every healthy output absent");

            var malformed = CartPreviewLiteralTestClone.Copy(owner);
            var malformedCar = malformed.cars.Find(value => value != null && value.instanceId == carId);
            var malformedPack = malformed.parts.First(part => part != null && part.slot == nameof(PartCategory.ValveSprings) &&
                malformedCar.installed.slots.Any(slot => slot.partInstanceId == part.instanceId));
            malformedPack.condition.elements = Array.Empty<EngineElement>();
            var malformedResult = L1DQueryInvoke(malformed, carId, CartQueryInput.Capture(Array.Empty<PartCartLine>()),
                L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly,
                new CartQueryOutputRequest(new[] { carId }, includeHealthyCurrent: true), ValuationPolicy.Defaults(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false, trace,
                "healthy-malformed-fitted-member");
            trace.Assert(malformedResult?.PhysicalResult?.Success == false && malformedResult.PhysicalResult.HealthyCurrent == null,
                "healthy path preserves existing guard against a missing fitted member");

            var malformedPackProfile = CartPreviewLiteralTestClone.Copy(owner);
            var malformedPackCar = malformedPackProfile.cars.Find(value => value != null && value.instanceId == carId);
            var malformedPackPart = malformedPackProfile.parts.First(part => part != null &&
                malformedPackCar.installed.slots.Any(slot => slot.partInstanceId == part.instanceId));
            malformedPackPart.condition.health = 1.5f;
            var malformedPackResult = L1DQueryInvoke(malformedPackProfile, carId,
                CartQueryInput.Capture(Array.Empty<PartCartLine>()), L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly,
                new CartQueryOutputRequest(new[] { carId }, includeHealthyCurrent: true), ValuationPolicy.Defaults(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false, trace,
                "healthy-malformed-pack-condition");
            trace.Assert(malformedPackResult?.PhysicalResult?.Success == false &&
                malformedPackResult.PhysicalResult.HealthyCurrent == null,
                "healthy path validates original fitted pack condition before its private health reset");

            trace.Assert(!new CartQueryOutputRequest(null, includeHealthyCurrent: true).IsCanonicalNone,
                "healthy flags make PhysicalOnly output request noncanonical-none");
            var totalRejected = OrderedCartQueryProjection.Evaluate(owner, carId, CartQueryInput.Capture(Array.Empty<PartCartLine>()),
                L1DQueryEmptyReservations(), CartQueryPurpose.TotalOnly, new CartQueryOutputRequest(new[] { carId }, includeHealthyCurrent: true),
                ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false);
            trace.Assert(totalRejected?.RequestError != null, "TotalOnly rejects healthy physical outputs at request guard");
            var feeRejected = OrderedCartQueryProjection.Evaluate(owner, carId, CartQueryInput.Capture(Array.Empty<PartCartLine>()),
                L1DQueryEmptyReservations(), CartQueryPurpose.FeeOnly, new CartQueryOutputRequest(new[] { carId }, includeHealthyProposed: true),
                ValuationPolicy.Defaults(), new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false);
            trace.Assert(feeRejected?.RequestError != null, "FeeOnly rejects healthy physical outputs at request guard");
        }
    }
}
#endif
