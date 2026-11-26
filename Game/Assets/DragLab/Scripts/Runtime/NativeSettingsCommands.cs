using System;
using UnityEngine;
using DragLab.Domain;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        // This token belongs to the game owner, not to a Settings view. It retains the
        // exact confirmed draft while file work or owner-side settlement is pending.
        internal sealed class NativeSettingsWrite
        {
            readonly PlayerProfile owner;
            readonly DriverSettings driver;
            readonly int ai;
            readonly PreferenceCommit.OwnerApply operation;
            internal PreferenceCommit.OwnerApplyState State => operation.State;
            internal string Error => operation.Error;

            internal NativeSettingsWrite(PlayerProfile owner, DriverSettings driver, int ai,
                PreferenceCommit.OwnerApply operation)
            {
                this.owner = owner; this.driver = driver; this.ai = ai; this.operation = operation;
            }

            internal bool IsFor(PlayerProfile candidate) => ReferenceEquals(owner, candidate);
            internal bool PollAndNeedsPublication()
            {
                var before = State;
                operation.Poll();
                return before == PreferenceCommit.OwnerApplyState.Writing &&
                    State == PreferenceCommit.OwnerApplyState.PublicationRequired;
            }
            internal bool TryPublish(PrototypeGame game, out string error)
            {
                return operation.TryPublish(() => game.PublishNativeSettings(owner, driver, ai), out error);
            }
            internal bool TryRecover(out string error) => operation.TryRecover(out error);
            internal void DrainForQuit() => operation.DrainFileWorkForQuit();
        }

        NativeSettingsWrite nativeSettingsWrite;

        static bool ValidateNativeSettings(DriverSettings driver, int ai, UnitPreferences units, out string error)
        {
            error = null;
            if (driver.guaranteedFittingParts < 0 || driver.guaranteedFittingParts > 20)
            { error = "Market guarantee must be 0–20 offers."; return false; }
            if (ai < 0 || ai > 2 || float.IsNaN(driver.clutchReleaseSeconds) || float.IsInfinity(driver.clutchReleaseSeconds) || driver.clutchReleaseSeconds < .02f || driver.clutchReleaseSeconds > .6f)
            { error = "Clutch release must be 0.02–0.60 seconds."; return false; }
            foreach (var field in typeof(DriverSettings).GetFields())
                if (field.FieldType.IsEnum && !Enum.IsDefined(field.FieldType, field.GetValue(driver)))
                { error = "Invalid " + field.Name; return false; }
            foreach (var field in typeof(UnitPreferences).GetFields())
                if (field.FieldType.IsEnum && !Enum.IsDefined(field.FieldType, field.GetValue(units)))
                { error = "Invalid " + field.Name; return false; }
            return true;
        }

        internal bool ApplyNativeSettings(DriverSettings driver, int ai, UnitPreferences units, float master, float opponent, out string error, bool? reverseTouchShifting=null,float? compressorNoise=null,float? engineVolume=null,float? tireVolume=null)
        {
            using var timing = FramePacingProbe.MeasureNativeSettingsApply();
            error = null;
            if (screen != "Settings" || pendingAction != null) { error = "Settings are no longer open."; return false; }
            if (!ValidateNativeSettings(driver, ai, units, out error)) return false;
            var appliedDriver = driver.Copy();
            if (!PreferenceCommit.TryApply(appliedDriver, ai, units, master, opponent, out error, reverseTouchShifting,null,compressorNoise,engineVolume,tireVolume)) return false;
            // Separate preference publication retains the authoritative progression
            // owner and its proof; only these independently saved fields change.
            PublishNativeSettings(profile, appliedDriver, ai);
            // A running race owns its captured driver rules; menu edits do not
            // reconstruct its cars, damage, resources or entry contract.
            return true;
        }

        internal bool TryBeginNativeSettingsWrite(DriverSettings driver, int ai, UnitPreferences units,
            float master, float opponent, out NativeSettingsWrite write, out string error,
            bool? reverseTouchShifting=null, float? compressorNoise=null, float? engineVolume=null, float? tireVolume=null,
            bool onboardingComplete=false)
        {
            using var timing = FramePacingProbe.MeasureNativeSettingsApply();
            using var ownerTiming = PreferenceCommit.MeasureOwnerApply();
            write = null;
            error = null;
            bool onboarding = onboardingComplete && screen == "Garage" && profile != null && profile.firstPurchasePending && !DrivingPreferences.OnboardingComplete;
            if ((screen != "Settings" && !onboarding) || pendingAction != null) { error = "Settings are no longer open."; return false; }
            if (nativeSettingsWrite != null) { error = "A confirmed Settings save is still being applied."; return false; }
            if (profile == null) { error = "Settings owner is unavailable."; return false; }
            if (!ValidateNativeSettings(driver, ai, units, out error)) return false;

            var owner = profile;
            var capturedDriver = driver.Copy();
            if (!PreferenceCommit.OwnerApply.TryBegin(capturedDriver, ai, units, master, opponent,
                RaceCheckpointStore.CaptureCompletionFence(), () => ReferenceEquals(profile, owner),
                out var operation, out error, reverseTouchShifting, onboarding ? true : (bool?)null, compressorNoise, engineVolume, tireVolume)) return false;

            write = new NativeSettingsWrite(owner, capturedDriver, ai, operation);
            nativeSettingsWrite = write;
            // Owner execution for a zero/one-file change may already be complete.
            // Settle it here so legacy one-control saves still close on the click.
            if (write.PollAndNeedsPublication())
                TryPublishNativeSettingsWrite(write, out _);
            else if (write.State == PreferenceCommit.OwnerApplyState.Failed)
                nativeSettingsWrite = null;
            return true;
        }

        // Called from PrototypeGame.UpdateMeasured on the owner thread. Publication
        // failures and recovery requirements remain retained but never trigger an
        // automatic second disk operation.
        void PollNativeSettingsWrite()
        {
            var write = nativeSettingsWrite;
            if (write == null) return;
            if (write.PollAndNeedsPublication())
            {
                using var timing = FramePacingProbe.MeasureNativeSettingsApply();
                using var ownerTiming = PreferenceCommit.MeasureOwnerApply();
                TryPublishNativeSettingsWrite(write, out _);
                return;
            }
            if (write.State == PreferenceCommit.OwnerApplyState.Failed)
                nativeSettingsWrite = null;
        }

        internal bool TryRetryNativeSettingsWrite(out string error)
        {
            error = null;
            var write = nativeSettingsWrite;
            if (write == null) { error = "There is no retained Settings save to reconcile."; return false; }
            if (!write.IsFor(profile)) { error = "The selected Settings owner changed."; return false; }

            if (write.State == PreferenceCommit.OwnerApplyState.PublicationRequired)
            {
                if (!TryPublishNativeSettingsWrite(write, out error)) return false;
                return true;
            }

            if (write.State == PreferenceCommit.OwnerApplyState.RecoveryRequired)
            {
                if (!write.TryRecover(out error)) return false;
                nativeSettingsWrite = null;
                return true;
            }
            if (write.State == PreferenceCommit.OwnerApplyState.Writing)
            { error = "Settings file work is still in progress."; return false; }
            if (write.State == PreferenceCommit.OwnerApplyState.Failed)
            {
                nativeSettingsWrite = null;
                return true;
            }
            error = "Settings save is already complete.";
            return false;
        }

        bool TryPublishNativeSettingsWrite(NativeSettingsWrite write, out string error)
        {
            bool published = write.TryPublish(this, out error);
            if (published) nativeSettingsWrite = null;
            return published;
        }

        void PublishNativeSettings(PlayerProfile owner, DriverSettings driver, int ai)
        {
            if (!ReferenceEquals(profile, owner)) throw new InvalidOperationException("The selected Settings owner changed.");
            owner.driving = driver; owner.difficulty = ai;
            settings = profile.driving; difficulty = ai; saveDelay = 0; drivingPreferencesDirty = false;
        }

        bool TrySettleNativeSettingsForQuit()
        {
            var write = nativeSettingsWrite;
            if (write == null) return !PreferenceWriteLease.IsHeld;
            write.DrainForQuit();
            if (write.State == PreferenceCommit.OwnerApplyState.PublicationRequired)
            {
                return TryPublishNativeSettingsWrite(write, out _);
            }
            if (write.State == PreferenceCommit.OwnerApplyState.RecoveryRequired)
            {
                if (!write.TryRecover(out _)) return false;
                nativeSettingsWrite = null;
                return true;
            }
            if (write.State == PreferenceCommit.OwnerApplyState.Failed)
            { nativeSettingsWrite = null; return true; }
            return write.State == PreferenceCommit.OwnerApplyState.Succeeded;
        }

        internal long BeginNativeReset() { if(BlockForManualRefill())return -1; resetGameRevision = profile.revision; resetGameConfirm = true; return resetGameRevision; }
        internal void CancelNativeReset() { resetGameConfirm = false; }
        internal string NativeNotice => notice;
    }
}
