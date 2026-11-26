using System;
using System.IO;
using System.Text;
using System.Threading;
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

        internal sealed class FileWorkResult
        {
            internal readonly bool Succeeded;
            internal readonly bool RequiresRecovery;
            internal readonly string Error;
            internal FileWorkResult(bool succeeded, bool requiresRecovery, string error)
            { Succeeded = succeeded; RequiresRecovery = requiresRecovery; Error = error; }
        }

        internal sealed class FileWork
        {
            readonly struct FileEntry
            {
                internal readonly string Path, Output, Original;
                internal readonly bool Existed;

                internal FileEntry(string path, string output)
                {
                    Path = path;
                    Output = output;
                    Existed = File.Exists(path);
                    Original = Existed ? File.ReadAllText(path, Encoding.UTF8) : null;
                }
            }

            readonly string journalPath;
            readonly FileEntry[] files;
            readonly int changedCount, changedIndex;
            readonly string preparedJournal, committedJournal;
            int executionStarted;
            FileWorkResult successfulOutcome;

            FileWork(string resolvedJournalPath, FileEntry[] capturedFiles, int changedFiles,
                int changedFileIndex, string prepared, string committed)
            {
                journalPath = resolvedJournalPath;
                files = capturedFiles;
                changedCount = changedFiles;
                changedIndex = changedFileIndex;
                preparedJournal = prepared;
                committedJournal = committed;
            }

            internal static FileWork Capture(string journalPath, string[] paths, string[] outputs)
            {
                if (journalPath == null) throw new ArgumentNullException(nameof(journalPath));
                if (paths == null) throw new ArgumentNullException(nameof(paths));
                if (outputs == null) throw new ArgumentNullException(nameof(outputs));
                if (paths.Length != 3 || outputs.Length != 3)
                    throw new ArgumentException("Preference file work requires exactly three target paths and outputs.");

                var files = new FileEntry[paths.Length];
                int changedCount = 0, changedIndex = -1;
                using (Measure(WorkPhase.ReadExisting))
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        var entry = new FileEntry(paths[i], outputs[i]);
                        files[i] = entry;
                        if (entry.Existed && string.Equals(entry.Original, entry.Output, StringComparison.Ordinal)) continue;
                        changedCount++;
                        changedIndex = i;
                    }
                }

                string prepared = null, committed = null;
                if (changedCount > 1)
                {
                    using var encode = Measure(WorkPhase.Encode);
                    var entries = new Entry[files.Length];
                    for (int i = 0; i < entries.Length; i++)
                        entries[i] = new Entry { exists = files[i].Existed, text = files[i].Original };
                    var journal = new Journal { entries = entries };
                    prepared = JsonUtility.ToJson(journal);
                    journal.committed = true;
                    committed = JsonUtility.ToJson(journal);
                }
                return new FileWork(journalPath, files, changedCount, changedIndex, prepared, committed);
            }

            internal FileWorkResult Execute()
            {
#if UNITY_EDITOR
                return ExecuteCore(null);
#else
                return ExecuteCore();
#endif
            }

            internal bool OwnsSuccessfulOutcome(FileWorkResult outcome)
                => outcome != null && ReferenceEquals(Volatile.Read(ref successfulOutcome), outcome);

#if UNITY_EDITOR
            internal FileWorkResult ExecuteForChecks(Action<WorkPhase, int> beforeStep)
                => ExecuteCore(beforeStep);
            FileWorkResult ExecuteCore(Action<WorkPhase, int> beforeStep)
#else
            FileWorkResult ExecuteCore()
#endif
            {
                // A retry must capture the latest files and originals for rollback.
                if (Interlocked.Exchange(ref executionStarted, 1) != 0)
                    throw new InvalidOperationException("Preference file work was already executed.");
                var success = new FileWorkResult(true, false, null);
                if (changedCount == 0)
                {
                    Volatile.Write(ref successfulOutcome, success);
                    return success;
                }
                bool prepared = false;
                try
                {
                    if (changedCount == 1)
                    {
#if UNITY_EDITOR
                        beforeStep?.Invoke(WorkPhase.WriteSettings, changedIndex);
#endif
                        var file = files[changedIndex];
                        using (Measure(WorkPhase.WriteSettings)) Atomic(file.Path, file.Output);
                    }
                    else
                    {
#if UNITY_EDITOR
                        beforeStep?.Invoke(WorkPhase.PrepareJournal, -1);
#endif
                        using (Measure(WorkPhase.PrepareJournal)) Atomic(journalPath, preparedJournal);
                        prepared = true;
                        using (Measure(WorkPhase.WriteSettings))
                        {
                            for (int i = 0; i < files.Length; i++)
                            {
#if UNITY_EDITOR
                                beforeStep?.Invoke(WorkPhase.WriteSettings, i);
#endif
                                Atomic(files[i].Path, files[i].Output);
                            }
                        }
#if UNITY_EDITOR
                        beforeStep?.Invoke(WorkPhase.CommitJournal, -1);
#endif
                        using (Measure(WorkPhase.CommitJournal)) Atomic(journalPath, committedJournal);
                    }
                }
                catch (Exception error)
                {
                    string message = error.Message;
                    if (prepared)
                    {
                        try
                        {
#if UNITY_EDITOR
                            beforeStep?.Invoke(WorkPhase.Rollback, -1);
#endif
                            using (Measure(WorkPhase.Rollback))
                            {
                                foreach (var file in files) RestoreOriginalFile(file.Path, file.Existed, file.Original);
                                File.Delete(journalPath);
                            }
                        }
                        catch (Exception rollback)
                        {
                            return new FileWorkResult(false, true, message + " / Recovery required: " + rollback.Message);
                        }
                    }
                    return new FileWorkResult(false, false, message);
                }

                if (prepared)
                {
                    try
                    {
#if UNITY_EDITOR
                        beforeStep?.Invoke(WorkPhase.Cleanup, -1);
#endif
                        using (Measure(WorkPhase.Cleanup)) File.Delete(journalPath);
                    }
                    catch (Exception) { }
                }
                Volatile.Write(ref successfulOutcome, success);
                return success;
            }
        }

        internal sealed class PreparedApply
        {
            readonly int ownerThreadId;
            readonly DrivingPreferences.Data drivingData;
            readonly SharedAudioSettings.PreparedCommit audioData;
            readonly UnitPreferences committedUnits;
            bool published;
            internal readonly FileWork Work;

            PreparedApply(DrivingPreferences.Data driving, SharedAudioSettings.PreparedCommit audio,
                UnitPreferences units, FileWork work)
            {
                ownerThreadId = Thread.CurrentThread.ManagedThreadId;
                drivingData = driving;
                audioData = audio;
                committedUnits = units;
                Work = work;
            }

            internal static bool TryCapture(DriverSettings driver,int difficulty,UnitPreferences units,float master,float opponent,
                out PreparedApply prepared,out string error,bool? reverseTouchShifting=null,bool? onboardingComplete=null,
                float? compressorNoise=null,float? engineVolume=null,float? tireVolume=null)
            {
                prepared = null;
                error = null;
                if (!Recover(out error)) return false;
                using (Measure(WorkPhase.CheckpointDrain)) RaceCheckpointStore.Drain();
                var paths = Paths; var outputs = new string[paths.Length];
                DrivingPreferences.Data drivingData=null;
                SharedAudioSettings.PreparedCommit audioData = default;
                UnitPreferences committedUnits = null;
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
                        audioData = new SharedAudioSettings.PreparedCommit(master, opponent, noise, engine, tires);
                        outputs[1] = audioData.Encode();
                        outputs[2]=JsonUtility.ToJson(units, true);
                        committedUnits = SharedUnitSettings.PrepareCommitted(units);
                    }
                    var work = CaptureFileWork(JournalPath, paths, outputs);
                    prepared = new PreparedApply(drivingData, audioData, committedUnits, work);
                    return true;
                }
                catch (Exception e)
                {
                    prepared = null;
                    error = e.Message;
                    return false;
                }
            }

            internal void Publish(FileWorkResult outcome)
            {
                if (outcome?.Succeeded != true) throw new InvalidOperationException("Preference file work did not succeed.");
                if (!Work.OwnsSuccessfulOutcome(outcome)) throw new InvalidOperationException("Preference file work result does not belong to this apply.");
                if (Thread.CurrentThread.ManagedThreadId != ownerThreadId) throw new InvalidOperationException("Preference apply must publish on its owner thread.");
                if (published) throw new InvalidOperationException("Preference apply was already published.");

                using (Measure(WorkPhase.Publish))
                {
                    DrivingPreferences.PublishControls(drivingData);
                    audioData.Publish();
                    SharedUnitSettings.PublishCommitted(committedUnits);
                }
                published = true;
            }
        }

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
        static void RestoreOriginalFile(string path, bool existed, string text)
        {
            if (existed) Atomic(path, text);
            else if (File.Exists(path)) File.Delete(path);
        }
        static void Undo(Journal journal)
        {
            if (journal.entries == null || journal.entries.Length != Paths.Length&&journal.entries.Length!=4) throw new InvalidDataException("Invalid settings recovery record.");
            var paths = journal.entries.Length==4?new[]{ProfileStore.LegacyFilePath,ProfileStore.LegacyFilePath+".bak",SharedAudioSettings.FilePath,SharedUnitSettings.FilePath}:Paths;
            for (int i = 0; i < paths.Length; i++)
            {
                var entry = journal.entries[i];
                RestoreOriginalFile(paths[i], entry.exists, entry.text);
            }
        }

        internal static FileWork CaptureFileWork(string journalPath, string[] paths, string[] outputs)
            => FileWork.Capture(journalPath, paths, outputs);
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
        internal static bool TryCaptureApply(DriverSettings driver,int difficulty,UnitPreferences units,float master,float opponent,
            out PreparedApply prepared,out string error,bool? reverseTouchShifting=null,bool? onboardingComplete=null,
            float? compressorNoise=null,float? engineVolume=null,float? tireVolume=null)
            => PreparedApply.TryCapture(driver,difficulty,units,master,opponent,out prepared,out error,
                reverseTouchShifting,onboardingComplete,compressorNoise,engineVolume,tireVolume);

        internal static bool TryApply(DriverSettings driver,int difficulty,UnitPreferences units,float master,float opponent,
            out string error,bool? reverseTouchShifting=null,bool? onboardingComplete=null,float? compressorNoise=null,
            float? engineVolume=null,float? tireVolume=null)
        {
            using var totalTiming = Measure(WorkPhase.Total);
            if (!TryCaptureApply(driver,difficulty,units,master,opponent,out var prepared,out error,
                reverseTouchShifting,onboardingComplete,compressorNoise,engineVolume,tireVolume)) return false;
            FileWorkResult outcome;
            try { outcome = prepared.Work.Execute(); }
            catch (Exception exception) { error = exception.Message; return false; }
            if (!outcome.Succeeded) { error = outcome.Error; return false; }
            prepared.Publish(outcome);
            return true;
        }
    }
}
