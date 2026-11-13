#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;
using UnityEngine.UIElements;

namespace DragLab.Runtime
{
    public static class SharedInspectionPresentationChecks
    {
        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use the batch Editor.");
            int passed = 0;
            void Check(bool result, string name)
            {
                if (!result) throw new InvalidOperationException(name);
                passed++;
            }

            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 173031);
            var car = owner.SelectedCar;
            var source = InspectionBuild.Capture(owner, car);
            var legacy = CarInspection.CalculatePrepared(source, CarInspection.PrepareCar(source), false);
            var display = CarInspectionPresentation.Capture(legacy);
            Check(display.peakHp == legacy.peakHp && display.peakTorque == legacy.peakTorque &&
                display.car.redlineRpm == source.build.spec.redlineRpm, "desktop value capture preserves chart and peaks");
            Check(display.components.Count > 0 && display.componentCount == source.components.Count,
                "desktop fitted component values are captured in source order");
            Check(display.curve.Select(p => (p.rpm, p.hp, p.torque)).SequenceEqual(
                legacy.curve.Select(p => (p.rpm, p.hp, p.torque))), "desktop capture keeps exact ordered curve");

            var nativeSnapshot = CartInspectionSnapshot.Capture(legacy);
            var liveSeries = new NativeDynoSeries("Current", "Current", legacy, NativeDynoStyle.Primary);
            var typedSeries = new NativeDynoSeries("Current", "Current", nativeSnapshot, NativeDynoStyle.Primary);
            var live = new NativeDynoPanel(new[] { liveSeries }, TorqueUnit.NewtonMetres);
            var typed = new NativeDynoPanel(new[] { typedSeries }, TorqueUnit.NewtonMetres);
            Check(live.Plot.RpmLimit == typed.Plot.RpmLimit && live.Plot.HpScale == typed.Plot.HpScale &&
                live.Plot.TorqueScale == typed.Plot.TorqueScale, "typed dyno preserves axis scales");
            Check(live.Query<Label>().ToList().Select(label => label.text).SequenceEqual(
                typed.Query<Label>().ToList().Select(label => label.text)), "typed dyno preserves legend and axis text");

            var altered = InspectionBuild.Capture(owner, car);
            altered.build.tune.launchRpm += 200;
            var next = CarInspection.CalculatePrepared(altered, CarInspection.PrepareCar(altered), false);
            var stats = InspectionStatPresentation.Capture(carId, legacy, next,
                new InspectionStatRequest(InspectionStatViews.TuningSummary));
            var units = new UnitPreferences();
            var native = new NativeStatsPanel(legacy, units, new[] { NativeStatCatalog.TuningSummary() },
                new Dictionary<string,bool>(), _ => {}, (_, _) => {}, next);
            var owned = new NativeStatsPanel(stats.Sections.Single(), stats.HasProposed, units,
                new Dictionary<string,bool>(), _ => {}, (_, _) => {});
            foreach (bool differences in new[] { false, true })
            {
                native.SetDifferencesOnly(differences);
                owned.SetDifferencesOnly(differences);
                var nativeLabels = native.Query<Label>().ToList().Select(label => (label.name,label.text));
                var ownedLabels = owned.Query<Label>().ToList().Select(label => (label.name,label.text));
                Check(nativeLabels.SequenceEqual(ownedLabels), "typed stats preserve numeric, delta and range labels");
                Check(native.Query<VisualElement>(className:"stat-row").ToList().Select(row=>row.ClassListContains("hidden")).SequenceEqual(
                    owned.Query<VisualElement>(className:"stat-row").ToList().Select(row=>row.ClassListContains("hidden"))),
                    "typed stats preserve differences filtering");
            }

            var preparation = OrderedCartQueryProjection.PrepareDesktopInspection(owner, carId,
                CartQueryInput.Capture(Array.Empty<PartCartLine>()), ReservedBuildContext.FromImportedResults(null),
                ValuationPolicy.Defaults(), false);
            Check(preparation.Failure == null && preparation.Current != null && !preparation.Current.probeComplete,
                "typed query prepares owner-thread desktop values without running the probe");
            Check(preparation.Current.peakHp == legacy.peakHp && preparation.Current.peakTorque == legacy.peakTorque,
                "prepared desktop output matches the actual legacy static inspection");
            var task = preparation.StartProbe();
            if (!task.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("The detached desktop probe did not finish.");
            var result = task.GetAwaiter().GetResult();
            var expected = CarInspection.Calculate(InspectionBuild.Capture(owner, car));
            Check(result.Current.probeComplete && result.Current.completed == expected.completed &&
                result.Current.elapsed == expected.elapsed && result.Current.trapMps == expected.trapMps &&
                result.Current.maxSlip == expected.maxSlip, "detached worker uses the same probe and physics");
            Check(result.Current.warnings.Select(w => (w.title,w.explanation,w.suggestion,w.critical)).SequenceEqual(
                expected.warnings.Select(w => (w.title,w.explanation,w.suggestion,w.critical))),
                "worker result retains warning contents and order");

            var fitted = source.components.Single(part => part.slot == nameof(PartCategory.HeadIntake));
            var partDefinition = owner.catalog.parts.First(part => part.category == PartCategory.HeadIntake &&
                part.id != fitted.definitionId && part.id.StartsWith(car.vehicleId + "/", StringComparison.Ordinal) &&
                owner.catalog.Fits(owner.catalog.Spec(car.vehicleId), part));
            var lines = new[] { new PartCartLine
                { action=CartAction.NewSet, definitionId=partDefinition.id, quantity=1, install=true } };
            var legacyPlan = CarInspection.Calculate(InspectionBuild.Capture(owner, car, cart:lines));
            var planned = OrderedCartQueryProjection.PrepareDesktopInspection(owner, carId, CartQueryInput.Capture(lines),
                ReservedBuildContext.FromImportedResults(null), ValuationPolicy.Defaults(), true);
            Check(planned.Failure == null && planned.Proposed != null && !planned.Proposed.probeComplete,
                "typed desktop query captures an actual nonempty install draft: " + planned.Failure?.ErrorMessage);
            Check(planned.Proposed.components.Any(item=>item.definitionId==partDefinition.id) &&
                planned.Proposed.peakHp==legacyPlan.peakHp && planned.Proposed.peakTorque==legacyPlan.peakTorque,
                "draft display uses the exact effective hardware, dyno and peak values");
            lines[0].definitionId = "modified-after-capture";
            var plannedProbe = planned.StartProbe();
            if (!plannedProbe.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("The proposed desktop probe did not finish.");
            var completedPlan = plannedProbe.GetAwaiter().GetResult().Proposed;
            Check(completedPlan.probeComplete && completedPlan.elapsed==legacyPlan.elapsed &&
                completedPlan.trapMps==legacyPlan.trapMps && completedPlan.maxSlip==legacyPlan.maxSlip,
                "proposed worker probe uses the original draft capture after live draft edit");

            double capturedHp = typedSeries.Curve[0].hp;
            legacy.curve[0] = new InspectionCurvePoint();
            Check(typedSeries.Curve[0].hp == capturedHp && display.curve[0].hp == capturedHp,
                "published curves are independent of the original mutable inspection");
            Debug.Log("Shared typed inspection presentation checks passed: " + passed.ToString(CultureInfo.InvariantCulture));
        }
    }
}
#endif
