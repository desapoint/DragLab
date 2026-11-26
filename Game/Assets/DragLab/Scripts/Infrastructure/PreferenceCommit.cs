using System;
using System.IO;
using System.Text;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    // A write-ahead undo record makes the three existing preference authorities one
    // recoverable operation. No live cache is published before its commit point.
    internal static class PreferenceCommit
    {
        internal enum WorkPhase { Total, Recovery, CheckpointDrain, Encode, ReadExisting, PrepareJournal, WriteSettings, CommitJournal, Cleanup, Rollback, Publish, FileFlush, FilePublish, Count }

        [ThreadStatic] static long[] timingTicks;

        internal readonly struct TimingAttachment : IDisposable
        {
            readonly long[] previous;
            readonly bool active;
            internal TimingAttachment(long[] ticks) { previous = timingTicks; timingTicks = ticks; active = true; }
            public void Dispose() { if (active) timingTicks = previous; }
        }

        readonly struct TimingScope : IDisposable
        {
            readonly long[] ticks;
            readonly int phase;
            readonly long start;
            internal TimingScope(WorkPhase value)
            {
                ticks = timingTicks;
                phase = (int)value;
                start = ticks == null || ticks.Length <= phase ? 0 : Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (start != 0 && ReferenceEquals(timingTicks, ticks))
                    ticks[phase] += Stopwatch.GetTimestamp() - start;
            }
        }

        internal static TimingAttachment AttachTiming(long[] ticks) => new TimingAttachment(ticks);
        static TimingScope Measure(WorkPhase phase) => new TimingScope(phase);

        [Serializable] sealed class Entry { public bool exists; public string text; }
        [Serializable] sealed class Journal { public bool committed; public Entry[] entries; }
        [Serializable] sealed class Audio { public int version = 1; public float masterVolume, opponentVolume, compressorNoise, engineVolume, tireVolume; }
        static string JournalPath => Path.Combine(Path.GetDirectoryName(ProfileStore.FilePath), "settings-commit.json");
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void RecoverBeforeScenes() { if (!Recover(out var error)) Debug.LogError(error); }
        static string[] Paths => new[] { DrivingPreferences.FilePath, SharedAudioSettings.FilePath, SharedUnitSettings.FilePath };
        static void Atomic(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".preferences.tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            { byte[] data = Encoding.UTF8.GetBytes(text); stream.Write(data, 0, data.Length); using (Measure(WorkPhase.FileFlush)) stream.Flush(true); }
            if (File.Exists(path))
            {
                using (Measure(WorkPhase.FilePublish)) File.Replace(temp, path, null);
            }
            else
            {
                using (Measure(WorkPhase.FilePublish)) File.Move(temp, path);
            }
        }
        static void Undo(Journal journal)
        {
            if (journal.entries == null || journal.entries.Length != Paths.Length&&journal.entries.Length!=4) throw new InvalidDataException("Invalid settings recovery record.");
            var paths = journal.entries.Length==4?new[]{ProfileStore.LegacyFilePath,ProfileStore.LegacyFilePath+".bak",SharedAudioSettings.FilePath,SharedUnitSettings.FilePath}:Paths;
            for (int i = 0; i < paths.Length; i++)
            { if (journal.entries[i].exists) Atomic(paths[i], journal.entries[i].text); else if (File.Exists(paths[i])) File.Delete(paths[i]); }
        }
        internal static bool Recover(out string error)
        {
            using var timing = Measure(WorkPhase.Recovery);
            error = null;
            try
            {
                if (!File.Exists(JournalPath)) return true;
                var journal = JsonUtility.FromJson<Journal>(File.ReadAllText(JournalPath, Encoding.UTF8));
                if (journal == null) throw new InvalidDataException("Invalid settings recovery record.");
                if (!journal.committed) Undo(journal);
                File.Delete(JournalPath); DrivingPreferences.ReloadControls(); return true;
            }
            catch (Exception e) { error = "Settings recovery failed: " + e.Message; return false; }
        }
        internal static bool TryApply(PlayerProfile candidate, UnitPreferences units, float master, float opponent, out string error, bool? reverseTouchShifting=null,bool? onboardingComplete=null,float? compressorNoise=null,float? engineVolume=null,float? tireVolume=null)
        {
            return TryApply(candidate?.driving,candidate?.difficulty??1,units,master,opponent,out error,reverseTouchShifting,onboardingComplete,compressorNoise,engineVolume,tireVolume);
        }
        internal static bool TryApply(DriverSettings driver,int difficulty,UnitPreferences units,float master,float opponent,out string error,bool? reverseTouchShifting=null,bool? onboardingComplete=null,float? compressorNoise=null,float? engineVolume=null,float? tireVolume=null)
        {
            using var totalTiming = Measure(WorkPhase.Total);
            error = null;
            if (!Recover(out error)) return false;
            using (Measure(WorkPhase.CheckpointDrain)) RaceCheckpointStore.Drain();
            var paths = Paths; var outputs = new string[paths.Length];
            var journal = new Journal { entries = new Entry[paths.Length] };
            bool prepared = false; DrivingPreferences.Data drivingData=null;
            float noise=compressorNoise??SharedAudioSettings.CompressorNoise;
            float engine=engineVolume??SharedAudioSettings.EngineVolume,tires=tireVolume??SharedAudioSettings.TireVolume;
            try
            {
                using (Measure(WorkPhase.Encode))
                {
                    if (float.IsNaN(master) || float.IsInfinity(master) || float.IsNaN(opponent) || float.IsInfinity(opponent) || master < 0 || master > 1 || opponent < 0 || opponent > 1)
                        throw new InvalidDataException("Volume must be between 0 and 100%.");
                    if(float.IsNaN(noise)||float.IsInfinity(noise)||noise<0||noise>1)throw new InvalidDataException("Compressor noise must be between 0 and 100%.");
                    if(float.IsNaN(engine)||float.IsInfinity(engine)||engine<0||engine>1||float.IsNaN(tires)||float.IsInfinity(tires)||tires<0||tires>1)throw new InvalidDataException("Sound categories must be between 0 and 100%.");
                    drivingData=DrivingPreferences.CreateData(driver,difficulty,reverseTouchShifting,onboardingComplete);
                    outputs[0]=DrivingPreferences.Encode(drivingData);
                    outputs[1]=JsonUtility.ToJson(new Audio { masterVolume = master, opponentVolume = opponent, compressorNoise=noise, engineVolume=engine, tireVolume=tires }, true);
                    outputs[2]=JsonUtility.ToJson(units, true);
                }
                int changedCount=0,changedIndex=-1;
                using (Measure(WorkPhase.ReadExisting))
                {
                    for (int i = 0; i < paths.Length; i++)
                    {
                        bool exists=File.Exists(paths[i]);
                        string original=exists?File.ReadAllText(paths[i],Encoding.UTF8):null;
                        journal.entries[i]=new Entry{exists=exists,text=original};
                        if(!journal.entries[i].exists||!string.Equals(journal.entries[i].text,outputs[i],StringComparison.Ordinal)){changedCount++;changedIndex=i;}
                    }
                }
                if(changedCount==1)
                {
                    using (Measure(WorkPhase.WriteSettings)) Atomic(paths[changedIndex],outputs[changedIndex]);
                }
                else if(changedCount>1)
                {
                    using (Measure(WorkPhase.PrepareJournal))
                        Atomic(JournalPath, JsonUtility.ToJson(journal));
                    prepared = true;
                    using (Measure(WorkPhase.WriteSettings))
                        for(int i=0;i<paths.Length;i++) Atomic(paths[i],outputs[i]);
                    // Settings never serialize or commit progression/database state.
                    journal.committed = true;
                    using (Measure(WorkPhase.CommitJournal)) Atomic(JournalPath, JsonUtility.ToJson(journal));
                }
            }
            catch (Exception e)
            {
                error = e.Message;
                if (prepared) try { using (Measure(WorkPhase.Rollback)) { Undo(journal); File.Delete(JournalPath); } } catch (Exception rollback) { error += " / Recovery required: " + rollback.Message; }
                return false;
            }
            // Once the durable marker is written, cleanup failure cannot turn a
            // successfully committed change into an apparent failure.
            if(prepared)try { using (Measure(WorkPhase.Cleanup)) File.Delete(JournalPath); } catch (Exception) { }
            using (Measure(WorkPhase.Publish)) { DrivingPreferences.PublishControls(drivingData); SharedAudioSettings.Reload(); SharedUnitSettings.Reload(); }
            return true;
        }
    }
}
