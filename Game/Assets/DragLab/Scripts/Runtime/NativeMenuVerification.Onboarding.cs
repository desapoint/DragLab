using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Infrastructure;
namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        IEnumerator OnboardingChecks(WindowsKeyboardProbe input)
        {
            if(!game.Profile.firstPurchasePending||DrivingPreferences.OnboardingComplete){Check(!shell.ModalOpen,"Completed onboarding does not reopen on relaunch or an existing garage");yield break;}
            Check(shell.ModalOpen&&shell.Root.Q<Label>("modalTitle").text=="Welcome to DragLab","First start opens preset onboarding before shopping");
            Check(game.settings.shifting==ShiftMode.Sequential&&game.settings.simulationDifficulty==SimulationDifficulty.Simulation&&game.settings.guaranteedFittingParts==5,"Fresh defaults are Shift myself / Simulation / Normal market");
            string profile=JsonUtility.ToJson(game.Profile),stock=JsonUtility.ToJson(game.Profile.vehicleStock),preferences=File.ReadAllText(DrivingPreferences.FilePath,System.Text.Encoding.UTF8);
            byte[] database=File.ReadAllBytes(ProfileStore.FilePath);
            string journal=Path.Combine(Path.GetDirectoryName(ProfileStore.FilePath),"settings-commit.json");
            yield return Capture("onboarding-presets");DialogScrollBounds("onboarding presets");
            yield return SelectOnboardingChoice(input,"onboardingDriving:Automatic");yield return SelectOnboardingChoice(input,"onboardingSimulation:Balanced");yield return Click(input,"onboardingNext");
            Check(shell.Root.Q<Label>("modalTitle").text=="Market difficulty"&&shell.Root.Q<Button>("onboardingMarket:Normal · 5").ClassListContains("selected"),"Presets precede independent Normal market selection");
            Check(JsonUtility.ToJson(game.Profile)==profile&&File.ReadAllText(DrivingPreferences.FilePath,System.Text.Encoding.UTF8)==preferences,"Next keeps all settings as unsaved drafts");
            yield return SelectOnboardingChoice(input,"onboardingMarket:Hard · 0");yield return Click(input,"onboardingBack");
            Check(shell.Root.Q<Button>("onboardingDriving:Automatic").ClassListContains("selected")&&shell.Root.Q<Button>("onboardingSimulation:Balanced").ClassListContains("selected"),"Back retains both preset drafts");
            yield return SelectOnboardingChoice(input,"onboardingDriving:Shift myself");yield return SelectOnboardingChoice(input,"onboardingSimulation:Simulation");yield return Click(input,"onboardingNext");
            Check(shell.Root.Q<Button>("onboardingMarket:Hard · 0").ClassListContains("selected"),"Returning to market retains its independent draft");
            yield return SelectOnboardingChoice(input,"onboardingMarket:Normal · 5");yield return Capture("onboarding-market");DialogScrollBounds("onboarding market");
            using(var locked=new FileStream(DrivingPreferences.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)){
                yield return Click(input,"onboardingApply");
                float failureDeadline=Time.realtimeSinceStartup+8f;
                while((shell.Root.Q<Label>("settingsWriteStatus")==null||!shell.Root.Q<Label>("settingsWriteStatus").text.ToLowerInvariant().Contains("recovery")||
                    shell.Root.Q<Button>("onboardingApply").Q<Label>().text!="Retry")&&Time.realtimeSinceStartup<failureDeadline)yield return null;
                Check(shell.ModalOpen&&shell.Root.Q<Label>("settingsWriteStatus")!=null&&shell.Root.Q<Label>("settingsWriteStatus").text.ToLowerInvariant().Contains("recovery")&&
                    shell.Root.Q<Button>("onboardingApply").Q<Label>().text=="Retry"&&shell.Root.Q<Button>("onboardingApply").enabledInHierarchy&&
                    File.Exists(journal)&&PreferenceWriteLease.IsReadFenced&&!DrivingPreferences.OnboardingComplete,
                    "Failed preference write settles into visible recovery with an explicit Retry action");
                Check(JsonUtility.ToJson(game.Profile)==profile&&File.ReadAllText(DrivingPreferences.FilePath,System.Text.Encoding.UTF8)==preferences,"Failed onboarding preserves original state and preferences");
            }
            string[] targets={DrivingPreferences.FilePath,SharedAudioSettings.FilePath,SharedUnitSettings.FilePath};
            byte[][] oldFiles=Array.ConvertAll(targets,path=>File.Exists(path)?File.ReadAllBytes(path):null);
            var oldDriving=game.settings.Copy();
            var oldUnits=SharedUnitSettings.Current.Copy();
            float oldMaster=SharedAudioSettings.MasterVolume,oldOpponent=SharedAudioSettings.OpponentVolume;
            var checkpointField=typeof(RaceCheckpointStore).GetField("worker",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
            object priorCheckpoint=checkpointField.GetValue(null);
            var heldCheckpoint=new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            string priorPhase=FramePacingProbe.OverridePhase;
            checkpointField.SetValue(null,heldCheckpoint.Task);
            FramePacingProbe.OverridePhase="onboarding/multi-file-held-confirmation";
            int retryFrame=Time.frameCount;
            try
            {
                yield return Click(input,"onboardingApply");
                Check(shell.ModalOpen&&shell.Root.Q<Label>("settingsWriteStatus")!=null&&PreferenceWriteLease.IsReadFenced&&Time.frameCount>retryFrame,
                    "Onboarding retry starts held multi-file work while owner frames continue");
                Check(shell.Root.Q<Label>("settingsWriteStatus").text.ToLowerInvariant().Contains("saving"),
                    "Pending confirmation exposes its live saving status");
                Check(!shell.Root.Q("onboardingBack").enabledInHierarchy&&!shell.Root.Q("modalClose").enabledInHierarchy,
                    "Back and dialog close are disabled while confirmed onboarding is pending");
                Check(!shell.Root.Q<Button>("onboardingMarket:Normal · 5").enabledInHierarchy&&
                    shell.Root.Q<Button>("onboardingMarket:Normal · 5").ClassListContains("selected"),
                    "Market choices stay disabled while the originally selected Normal draft remains visible");
                Check(!DrivingPreferences.OnboardingComplete&&JsonUtility.ToJson(game.Profile)==profile&&
                    stock==JsonUtility.ToJson(game.Profile.vehicleStock)&&database.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),
                    "Pending onboarding leaves completion, starter shortlist, profile and SQLite unchanged");
                Check(targets.Select((path,index)=>File.Exists(path)==(oldFiles[index]!=null)&&
                    (oldFiles[index]==null||File.ReadAllBytes(path).SequenceEqual(oldFiles[index]))).All(same=>same)&&
                    File.ReadAllText(DrivingPreferences.FilePath,System.Text.Encoding.UTF8)==preferences&&game.settings.HasSameValues(oldDriving)&&
                    SharedUnitSettings.Current.speed==oldUnits.speed&&SharedUnitSettings.Current.pressure==oldUnits.pressure&&SharedUnitSettings.Current.torque==oldUnits.torque&&
                    SharedAudioSettings.MasterVolume==oldMaster&&SharedAudioSettings.OpponentVolume==oldOpponent,
                    "Held worker leaves all three preference files and applied caches unchanged");
                yield return Key(input,0x1b);
                shell.TouchBack();
                Check(shell.ModalOpen&&!DrivingPreferences.OnboardingComplete&&targets.Select((path,index)=>File.Exists(path)==(oldFiles[index]!=null)&&
                    (oldFiles[index]==null||File.ReadAllBytes(path).SequenceEqual(oldFiles[index]))).All(same=>same),
                    "Escape and Back cannot dismiss or publish while onboarding worker is held");
                yield return null;yield return null;
                Check(Time.frameCount>retryFrame+2&&shell.ModalOpen,"Owner continues rendering frames during held onboarding file work");
                if(Array.IndexOf(Environment.GetCommandLineArgs(),"--draglab-onboarding-only-verify")>=0)
                    yield return Capture("onboarding-multi-file-pending");
            }
            finally
            {
                heldCheckpoint.TrySetResult(true);
                checkpointField.SetValue(null,priorCheckpoint);
                FramePacingProbe.OverridePhase=priorPhase;
            }
            FramePacingProbe.OverridePhase="onboarding/multi-file-publication";
            try
            {
                float outcomeDeadline=Time.realtimeSinceStartup+8f;
                while(shell.ModalOpen&&Time.realtimeSinceStartup<outcomeDeadline)yield return null;
            }
            finally { FramePacingProbe.OverridePhase=priorPhase; }
            Check(!shell.ModalOpen&&DrivingPreferences.OnboardingComplete&&!File.Exists(journal)&&!PreferenceWriteLease.IsHeld,
                "Explicit confirmation persists completion, settles the journal and returns to starter selection");
            Check(game.settings.simulationDifficulty==SimulationDifficulty.Simulation&&game.settings.shifting==ShiftMode.Sequential&&game.settings.guaranteedFittingParts==5,"Normal market applies after Simulation rather than becoming Hard");
            Check(database.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath))&&stock==JsonUtility.ToJson(game.Profile.vehicleStock)&&profile==JsonUtility.ToJson(game.Profile),"Onboarding changes preferences only; exact starter stock, money and progression remain intact");
            var loaded=ProfileStore.Load();Check(loaded.driving.simulationDifficulty==SimulationDifficulty.Simulation&&loaded.driving.guaranteedFittingParts==5&&loaded.driving.shifting==ShiftMode.Sequential,"Confirmed presets reload independently from SQLite progression");
            yield return Capture("onboarding-applied-starters");
        }

        IEnumerator SelectOnboardingChoice(WindowsKeyboardProbe input, string id)
        {
            yield return Click(input, id);
            if (shell.Root.Q<Button>(id)?.ClassListContains("selected") == true) yield break;

            // Retry an unacknowledged choice before advancing the page. Only
            // idempotent preset picks can repeat. Apply and Back still click once.
            report.AppendLine("NOTE: Onboarding input replay retries unacknowledged choice " + id);
            yield return Click(input, id);
            if (shell.Root.Q<Button>(id)?.ClassListContains("selected") != true)
                throw new InvalidOperationException("Real mouse input did not select the onboarding choice: " + id);
        }
#endif
    }
}
