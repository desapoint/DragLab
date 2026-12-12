using System;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    public sealed class TuneDraft
    {
        public readonly string vehicleInstanceId;
        public readonly long revision;
        public readonly Tune saved;
        public readonly string savedPaint;
        public Tune values;
        public string paint;
        public TuneDraft(OwnedCar car, long revision)
        {
            vehicleInstanceId = car.instanceId; this.revision = revision; saved = car.tune.Copy(); values = saved.Copy(); savedPaint = paint = car.paintHex;
        }
        public void ApplyTo(PlayerProfile profile)
        {
            var car = ReviewCar(profile);
            var effective = profile.catalog.Resolve(car.vehicleId, MechanicsOwnership.Definitions(profile, car), values);
            car.tune.ApplyAdjustments(effective.tune);
            car.tune.ClampTo(effective.spec);
            car.paintHex = paint;
        }

        // Prepare against the transaction's normalized candidate. The transition owns only
        // the tune, paint, and identity facts needed to prove and apply this command.
        internal PreparedTuneApply Prepare(PlayerProfile profile)
        {
            var car = ReviewCar(profile);
            using (var installed = InstalledPartLookup.Capture(profile.parts, car.installed.slots))
            {
                var bindings = new PreparedTuneApply.BindingProof[installed.Count];
                for (int i = 0; i < bindings.Length; i++)
                {
                    var entry = installed.EntryAt(i);
                    var binding = car.installed.slots[i];
                    var part = entry.Part;
                    bindings[i] = new PreparedTuneApply.BindingProof(entry.Slot, binding.partInstanceId,
                        part != null, part?.instanceId, part?.definitionId, part?.location ?? default(PartLocation),
                        part?.ownerId, part?.slot);
                }
                var effective = profile.catalog.Resolve(car.vehicleId, installed.CopyDefinitions(), values);
                var afterTune = car.tune.Copy();
                afterTune.ApplyAdjustments(effective.tune);
                afterTune.ClampTo(effective.spec);
                return new PreparedTuneApply(revision, car, bindings, car.tune, car.paintHex, afterTune, paint);
            }
        }

        OwnedCar ReviewCar(PlayerProfile profile)
        {
            if (profile.revision != revision) throw new InvalidOperationException("The installed build changed. Reopen tuning before applying.");
            var car = profile.cars.Find(c => c.instanceId == vehicleInstanceId);
            if (car == null) throw new InvalidOperationException("The tuned car no longer exists.");
            EngineRebuilds.RequireAvailable(car);
            string awdError = values.awd?.Validate();
            if (awdError != null) throw new InvalidOperationException(awdError);
            foreach (var field in typeof(Tune).GetFields()) if (field.FieldType == typeof(float))
            { float v = (float)field.GetValue(values); if (float.IsNaN(v) || float.IsInfinity(v)) throw new InvalidOperationException("Tune values must be finite."); }
            foreach (float grip in new[] { values.frontLeftGrip, values.frontRightGrip, values.rearLeftGrip, values.rearRightGrip }) if (grip < 0 || grip > 1.5f) throw new InvalidOperationException("Split-grip inputs must be 0–1.5.");
            return car;
        }
    }

    internal sealed class PreparedTuneApply
    {
        internal readonly string VehicleInstanceId;
        internal readonly long ExpectedRevision;
        internal readonly string ChassisId, VehicleId, MountedEngineId;
        readonly string installedId, garageJobId, rebuildId, rebuildEngineId;
        readonly bool rebuildActive;
        readonly Tune beforeTune, afterTune;
        readonly string beforePaint, afterPaint;
        readonly BindingProof[] bindings;

        internal readonly struct BindingProof
        {
            internal readonly string Slot, BindingPartId, PartId, DefinitionId, OwnerId, PartSlot;
            internal readonly bool HasPart;
            internal readonly PartLocation Location;
            internal BindingProof(string slot, string bindingPartId, bool hasPart, string partId,
                string definitionId, PartLocation location, string ownerId, string partSlot)
            { Slot=slot; BindingPartId=bindingPartId; HasPart=hasPart; PartId=partId; DefinitionId=definitionId; Location=location; OwnerId=ownerId; PartSlot=partSlot; }
        }

        internal PreparedTuneApply(long revision, OwnedCar car, BindingProof[] bindings,
            Tune beforeTune, string beforePaint, Tune afterTune, string afterPaint)
        {
            ExpectedRevision=revision; VehicleInstanceId=car.instanceId; ChassisId=car.chassisId;
            VehicleId=car.vehicleId; MountedEngineId=car.engineAssemblyId; installedId=car.installed.instanceId;
            garageJobId=car.garageJobId; rebuildId=car.engineRebuild?.id;
            rebuildEngineId=car.engineRebuild?.engineId; rebuildActive=car.engineRebuild!=null&&car.engineRebuild.active;
            this.bindings=(BindingProof[])bindings.Clone(); this.beforeTune=beforeTune.Copy();
            this.beforePaint=beforePaint; this.afterTune=afterTune.Copy(); this.afterPaint=afterPaint;
        }

        internal Tune BeforeTune => beforeTune.Copy();
        internal Tune AfterTune => afterTune.Copy();
        internal string BeforePaint => beforePaint;
        internal string AfterPaint => afterPaint;
        internal string InstalledId => installedId;
        internal string GarageJobId => garageJobId;
        internal int BindingCount => bindings.Length;
        internal BindingProof BindingAt(int index) => bindings[index];

        internal bool MatchesBefore(PlayerProfile profile)
            => Matches(profile, ExpectedRevision, beforeTune, beforePaint);

        internal bool MatchesAfter(PlayerProfile profile, long expectedCurrentRevision)
            => Matches(profile, expectedCurrentRevision, afterTune, afterPaint);

        bool Matches(PlayerProfile profile, long expectedRevision, Tune expectedTune, string expectedPaint)
        {
            if (profile == null || profile.revision != expectedRevision || profile.cars == null || profile.parts == null) return false;
            OwnedCar car = null;
            for (int i = 0; i < profile.cars.Count; i++)
            {
                var candidate = profile.cars[i];
                if (candidate?.instanceId != VehicleInstanceId) continue;
                if (car != null) return false;
                car = candidate;
            }
            if (car == null || car.chassisId != ChassisId || car.vehicleId != VehicleId || car.engineAssemblyId != MountedEngineId ||
                car.installed == null || car.installed.instanceId != installedId || car.installed.slots == null ||
                car.garageJobId != garageJobId || car.engineRebuild?.id != rebuildId ||
                car.engineRebuild?.engineId != rebuildEngineId || (car.engineRebuild!=null&&car.engineRebuild.active)!=rebuildActive ||
                !ReservedBuildValues.SameTuneValues(car.tune, expectedTune) || car.paintHex != expectedPaint ||
                car.installed.slots.Count != bindings.Length) return false;
            using (var installed = InstalledPartLookup.Capture(profile.parts, car.installed.slots))
            {
                for (int i = 0; i < bindings.Length; i++)
                {
                    var entry = installed.EntryAt(i); var proof = bindings[i];
                    var binding = car.installed.slots[i]; var part = entry.Part;
                    if (entry.Slot != proof.Slot || binding.partInstanceId != proof.BindingPartId ||
                        (part != null) != proof.HasPart) return false;
                    if (part != null && (part.instanceId != proof.PartId || part.definitionId != proof.DefinitionId ||
                        part.location != proof.Location || part.ownerId != proof.OwnerId || part.slot != proof.PartSlot)) return false;
                }
                return true;
            }
        }

        internal void ApplyTo(PlayerProfile profile)
        {
            if (!MatchesBefore(profile)) throw new InvalidOperationException("Tune apply source changed after preparation.");
            var car = profile.cars.Find(c => c.instanceId == VehicleInstanceId);
            car.tune = afterTune.Copy();
            car.paintHex = afterPaint;
        }
    }
}
