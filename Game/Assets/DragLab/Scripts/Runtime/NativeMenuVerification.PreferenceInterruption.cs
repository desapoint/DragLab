using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        static void WriteInterruptionMarker(string path, string stage)
        {
            string temporary = path + ".tmp";
            if (File.Exists(temporary)) File.Delete(temporary);
            File.WriteAllText(temporary, stage, new UTF8Encoding(false));
            File.Move(temporary, path);
        }

        IEnumerator PreferenceInterruptionChecks(WindowsKeyboardProbe input, string mode)
        {
            string[] modes = { "prepared", "committed", "restart-prepared", "restart-committed", "reference" };
            if (Array.IndexOf(modes, mode) < 0) throw new ArgumentException("Unknown preference interruption stage: " + mode);
            string journal = Path.Combine(Path.GetDirectoryName(ProfileStore.FilePath), "settings-commit.json");
            if (mode.StartsWith("restart-", StringComparison.Ordinal))
            {
                bool committed = mode == "restart-committed";
                Check(game.Profile.firstPurchasePending && game.Profile.cars.Count == 0 && game.Profile.cash == 6500 && game.Profile.reputation == 0,
                    "Interrupted preference recovery preserves the unpurchased starter profile and cash");
                Check(!File.Exists(journal) && !PreferenceWriteLease.IsHeld && !PreferenceWriteLease.IsReadFenced,
                    "Startup recovery settles the preference journal and releases its reader fence");
                string interruptionCopies = Path.Combine(folder, "at-interruption");
                foreach (string path in new[] { ProfileStore.FilePath, ProfileStore.FilePath + ".bak" })
                {
                    string copy = Path.Combine(interruptionCopies, Path.GetFileName(path));
                    Check(File.Exists(copy) && File.Exists(path) &&
                        File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(path)),
                        "Startup recovery preserves exact interrupted profile database bytes: " + Path.GetFileName(path));
                    Check(!HasDurableSidecar(path + "-wal") && !HasDurableSidecar(path + "-journal"),
                        "Startup recovery leaves no unexamined progression writes in durable sidecars: " + Path.GetFileName(path));
                }
                Check(game.settings.shifting == (committed ? ShiftMode.Automatic : ShiftMode.Sequential) &&
                    game.settings.simulationDifficulty == SimulationDifficulty.Simulation,
                    committed ? "Committed restart publishes the complete driving preference change" : "Prepared restart restores the original driving preferences");
                Check(SharedUnitSettings.Current.speed == (committed ? SpeedUnit.MilesPerHour : SpeedUnit.KilometresPerHour) &&
                    SharedAudioSettings.MasterVolume == (committed ? .37f : SharedAudioSettings.DefaultVolume),
                    committed ? "Committed restart publishes the complete units and audio changes" : "Prepared restart keeps the original units and audio preferences");
                yield break;
            }

            Check(game.Profile.firstPurchasePending && game.Profile.cars.Count == 0 && game.Profile.cash == 6500 && game.Profile.reputation == 0,
                "Preference transaction starts from the unpurchased starter fixture");
            if (!shell.Visible) yield return SetPresentationForChecks(true);
            if (game.ScreenName != "Settings") yield return Click(input, "settingsButton");
            yield return Click(input, "tabDifficulty");
            var oldDriver = game.settings.Copy();
            var oldUnits = SharedUnitSettings.Current.Copy();
            float oldMaster = SharedAudioSettings.MasterVolume;
            Check(oldDriver.shifting == ShiftMode.Sequential && oldDriver.simulationDifficulty == SimulationDifficulty.Simulation &&
                oldUnits.speed == SpeedUnit.KilometresPerHour && oldMaster == SharedAudioSettings.DefaultVolume,
                "Seeded fixture has the recorded original driving, unit and audio values");
            var owner = game.Profile;
            long revision = owner.revision, storageCommit = owner.storageCommit;
            byte[] oldDatabase = File.ReadAllBytes(ProfileStore.FilePath);

            yield return RevealClick(input, "shifting0");
            yield return Click(input, "tabUnits");
            yield return Click(input, "speed1");
            yield return Click(input, "tabSound");
            shell.Root.Q<FloatField>("masterVolumeValue").value = 37;
            Check(shell.SettingsDirty && game.settings.shifting == oldDriver.shifting &&
                SharedUnitSettings.Current.speed == oldUnits.speed && SharedAudioSettings.MasterVolume == oldMaster,
                "Three real Settings controls hold a shared draft without publishing any preference");
            yield return Click(input, "applySettings");
            Check(shell.ModalOpen, "Real Settings Apply opens its confirmation dialog");

            if (mode == "reference")
            {
                yield return Click(input, "dialogApply");
                float deadline = Time.realtimeSinceStartup + 15f;
                while (shell.ModalOpen && Time.realtimeSinceStartup < deadline) yield return null;
                Check(!shell.ModalOpen && !File.Exists(journal) && !PreferenceWriteLease.IsHeld,
                    "Reference confirmation completes and retires its journal");
                Check(game.settings.shifting == ShiftMode.Automatic && SharedUnitSettings.Current.speed == SpeedUnit.MilesPerHour &&
                    SharedAudioSettings.MasterVolume == .37f,
                    "Reference run durably applies the complete three-file preference draft");
                yield break;
            }

            string stage = mode;
            string marker = Path.GetFullPath(Path.Combine(folder, "preference-interruption.ready"));
            string uiMarker = Path.GetFullPath(Path.Combine(folder, "preference-interruption.ui-ready"));
            string timeoutMarker = Path.GetFullPath(Path.Combine(folder, "preference-interruption.hold-expired"));
            if (File.Exists(marker)) File.Delete(marker);
            if (File.Exists(uiMarker)) File.Delete(uiMarker);
            if (File.Exists(timeoutMarker)) File.Delete(timeoutMarker);
            PreferenceCommit.ArmNextNativeWorkProbe((phase, index) =>
            {
                bool correct = stage == "prepared"
                    ? phase == PreferenceCommit.WorkPhase.WriteSettings && index == 1
                    : phase == PreferenceCommit.WorkPhase.Cleanup && index == -1;
                if (!correct) return;
                WriteInterruptionMarker(marker, stage);
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromSeconds(45)) Thread.Sleep(25);
                WriteInterruptionMarker(timeoutMarker, stage);
            });

            yield return Click(input, "dialogApply");
            float markerDeadline = Time.realtimeSinceStartup + 15f;
            while (!File.Exists(marker) && Time.realtimeSinceStartup < markerDeadline) yield return null;
            Check(File.Exists(marker) && File.ReadAllText(marker, Encoding.UTF8) == stage,
                "Detached preference worker reached the requested durable interruption point");
            int heldFrame = Time.frameCount;
            float uiDeadline = Time.realtimeSinceStartup + 5f;
            while ((shell.Root.Q<Label>("settingsWriteStatus") == null ||
                !shell.Root.Q<Label>("settingsWriteStatus").text.ToLowerInvariant().Contains("saving") || Time.frameCount <= heldFrame) &&
                Time.realtimeSinceStartup < uiDeadline) yield return null;
            Check(shell.ModalOpen && Time.frameCount > heldFrame && shell.Root.Q<Label>("settingsWriteStatus") != null &&
                shell.Root.Q<Label>("settingsWriteStatus").text.ToLowerInvariant().Contains("saving"),
                "Held preference worker leaves the real confirmation responsive with a visible saving state");
            Check(PreferenceWriteLease.IsReadFenced && File.Exists(journal) &&
                game.settings.HasSameValues(oldDriver) && SharedUnitSettings.Current.speed == oldUnits.speed &&
                SharedUnitSettings.Current.pressure == oldUnits.pressure && SharedUnitSettings.Current.torque == oldUnits.torque &&
                SharedAudioSettings.MasterVolume == oldMaster && ReferenceEquals(game.Profile, owner) &&
                owner.revision == revision && owner.storageCommit == storageCommit &&
                oldDatabase.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),
                "Held write keeps its reader fence and applied caches/profile unchanged");
            Check(!shell.Root.Q("modalClose").enabledInHierarchy && !shell.Root.Q("navBar").enabledInHierarchy,
                "Pending confirmed write prevents dismissing the modal or navigating away");
            WriteInterruptionMarker(uiMarker, stage);
            float killDeadline = Time.realtimeSinceStartup + 50f;
            while (!File.Exists(timeoutMarker) && Time.realtimeSinceStartup < killDeadline) yield return null;
            throw new TimeoutException("External runner did not terminate the held preference process before its bounded worker hold expired.");
        }

        static bool HasDurableSidecar(string path) => File.Exists(path) && new FileInfo(path).Length != 0;
#endif
    }
}
