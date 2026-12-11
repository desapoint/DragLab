#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class TuneApplyPreparationChecks
    {
        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--draglab-s10a-tune-run");
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || !run.StartsWith("tune-preparation-", StringComparison.Ordinal) ||
                run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10a-tune-run tune-preparation-<run> in the batch Editor.");
            string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10A", run));
            if (Directory.Exists(directory)) throw new IOException("Tune preparation checks require a new run folder.");
            Directory.CreateDirectory(directory);
            var report = new StringBuilder();
            int count = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                count++;
                report.AppendLine("PASS|" + label);
            }
            void Reject(Action apply, string label)
            {
                bool rejected = false;
                try { apply(); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, label);
            }

            try
            {
                var catalog = MechanicsTransactions.Catalog();
                var profile = PlayerProfile.New(176543210987654321L);
                MechanicsOwnership.Ensure(profile, catalog);
                var car = profile.SelectedCar;
                var engine = profile.engines.Single(item => item.instanceId == car.engineAssemblyId);
                var beforeEngineTune = engine.tune.Copy();
                var beforeTune = car.tune.Copy();
                string beforePaint = car.paintHex;
                var draft = new TuneDraft(car, profile.revision) { paint = "#123456" };
                draft.values.driverMassKg = 104;
                draft.values.payloadMassKg = 1200;
                draft.values.frontTirePressurePsi = 23;
                draft.values.rearTirePressurePsi = 34;
                draft.values.finalDrive = 5.8f;
                draft.values.boostSetting = 1.2f;

                var effective = catalog.Resolve(car.vehicleId, MechanicsOwnership.Definitions(profile, car), draft.values);
                var expectedTune = beforeTune.Copy();
                expectedTune.ApplyAdjustments(effective.tune);
                expectedTune.ClampTo(effective.spec);
                var prepared = draft.Prepare(profile);
                Check(ReservedBuildValues.SameTuneValues(car.tune, beforeTune) && car.paintHex == beforePaint,
                    "Preparation leaves the active tune and paint untouched");
                Check(prepared.MatchesBefore(profile) && ReservedBuildValues.SameTuneValues(prepared.BeforeTune, beforeTune) &&
                    prepared.BeforePaint == beforePaint, "The before-image is the exact selected car state");
                Check(ReservedBuildValues.SameTuneValues(prepared.AfterTune, expectedTune) && prepared.AfterPaint == draft.paint,
                    "Prepared values match the original hardware-aware Apply and clamp calculation");
                Check(MechanicsTransactions.Try(profile, catalog, profile.revision, draft.ApplyTo, _ => true,
                    out var reference, out _) && ReservedBuildValues.SameTuneValues(reference.SelectedCar.tune, expectedTune) &&
                    reference.SelectedCar.paintHex == prepared.AfterPaint,
                    "Normalized transaction and scoped preparation agree");

                draft.values.driverMassKg = 130;
                draft.paint = "#FEDCBA";
                prepared.BeforeTune.driverMassKg = 0;
                prepared.AfterTune.driverMassKg = 0;
                Check(prepared.MatchesBefore(profile) && ReservedBuildValues.SameTuneValues(prepared.AfterTune, expectedTune) &&
                    prepared.AfterPaint == "#123456", "The accepted values survive draft edits and changes to returned copies");

                car.paintHex = "#FFFFFF";
                Check(!prepared.MatchesBefore(profile), "A same-revision paint edit invalidates the prepared command");
                Reject(() => prepared.ApplyTo(profile), "A stale preparation cannot overwrite current paint and tune");
                car.paintHex = beforePaint;
                car.tune.driverMassKg += 1;
                Check(!prepared.MatchesBefore(profile), "A same-revision tune edit invalidates the prepared command");
                car.tune.driverMassKg = beforeTune.driverMassKg;
                var fitted = profile.parts.First(item => item.instanceId == car.installed.slots[0].partInstanceId);
                string beforeDefinition = fitted.definitionId;
                fitted.definitionId += "/changed";
                Check(!prepared.MatchesBefore(profile), "A same-revision fitted definition edit invalidates preparation");
                fitted.definitionId = beforeDefinition;
                profile.revision++;
                Check(!prepared.MatchesBefore(profile), "An advanced revision invalidates the prepared command");
                Reject(() => draft.Prepare(profile), "A stale tuning draft cannot be prepared again");
                profile.revision--;

                string beforeJobId = car.garageJobId;
                car.garageJobId = "accepted-garage-job";
                Reject(() => draft.Prepare(profile), "An assigned garage job fences Apply");
                car.garageJobId = beforeJobId;
                car.engineRebuild = new EngineRebuildJob { active = true, id = "rebuild", engineId = engine.instanceId };
                Reject(() => draft.Prepare(profile), "An active engine rebuild fences Apply");
                car.engineRebuild = null;
                draft.values.rearTirePressurePsi = float.NaN;
                Reject(() => draft.Prepare(profile), "Nonfinite requested tuning is rejected before publication");

                fitted.condition.health = .73f;
                Check(prepared.MatchesBefore(profile), "Unrelated wear does not appear in tuning before-images");
                prepared.ApplyTo(profile);
                Check(prepared.MatchesAfter(profile, profile.revision) &&
                    ReservedBuildValues.SameTuneValues(car.tune, expectedTune) && car.paintHex == "#123456" &&
                    ReservedBuildValues.SameTuneValues(engine.tune, beforeEngineTune) && fitted.condition.health == .73f,
                    "Publication applies exact tune and paint while preserving engine tune and wear");

                car.tune.wheelMass = 7f;
                var clamp = new TuneDraft(car, profile.revision).Prepare(profile);
                Check(clamp.AfterTune.wheelMass == 3f, "Preparation includes clamped fields outside the adjustment list");
                clamp.ApplyTo(profile);
                Check(clamp.MatchesAfter(profile, profile.revision) && car.tune.wheelMass == 3f,
                    "Publication includes fields set by ClampTo and not copied by ApplyAdjustments");

                var rally = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Single(model => model.spec.id == "rally-sedan");
                profile.cash = 1_000_000;
                profile.reputation = 1_000;
                VehicleCollection.Buy(profile, catalog, new VehicleOffer
                {
                    model = rally.spec.id, stock = rally.CreateStockTune(), price = 1, paint = "#DA3448"
                });
                var awdCar = profile.SelectedCar;
                PartOperations.Buy(profile, catalog, awdCar.instanceId, awdCar.vehicleId + "/TransferCase/RatioLocked", true);
                PartOperations.Buy(profile, catalog, awdCar.instanceId, awdCar.vehicleId + "/Gearbox/Interchangeable", true);
                var awdDraft = new TuneDraft(awdCar, profile.revision) { paint = "#9F4E2A" };
                var awdBuild = MechanicsOwnership.Resolve(profile, awdCar, catalog);
                awdDraft.values.awd = AxleDriveDynamics.Configuration(awdBuild.spec, awdBuild.tune).Copy();
                awdDraft.values.awdConfigured = true;
                awdDraft.values.awd.centerSpeedRatio = 1.5f;
                awdDraft.values.frontWheelDiameter = .8f;
                awdDraft.values.rearWheelDiameter = 1.2f;
                awdDraft.values.finalDrive = 5.5f;
                var awd = awdDraft.Prepare(profile);
                var awdTune = awd.AfterTune;
                Check(awdTune.awd.mode == AwdMode.LockedCenter && awdTune.awd.LockedRatio == 1.5 &&
                    awdTune.frontWheelDiameter == .8f && awdTune.rearWheelDiameter == 1.2f && awdTune.finalDrive == 5.5f,
                    "Ratio-capable AWD and its adjustable gearset preserve their supported edits");
                Check(MechanicsTransactions.Try(profile, catalog, profile.revision, awdDraft.ApplyTo, _ => true,
                    out var awdReference, out _) && ReservedBuildValues.SameTuneValues(awdTune, awdReference.SelectedCar.tune) &&
                    awdReference.SelectedCar.paintHex == awd.AfterPaint,
                    "Adjustable AWD and axle sizes match the normalized transaction exactly");
                awdDraft.values.awd.centerSpeedRatio = .9f;
                awd.ApplyTo(profile);
                Check(awd.MatchesAfter(profile, profile.revision) && awdCar.tune.awd.LockedRatio == 1.5,
                    "Published AWD calibration is isolated from later draft changes");
                report.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + count);
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                File.WriteAllText(Path.Combine(directory, "S10A_TUNE_PREPARATION.txt"), report.ToString(), new UTF8Encoding(false));
            }
        }
    }
}
#endif
