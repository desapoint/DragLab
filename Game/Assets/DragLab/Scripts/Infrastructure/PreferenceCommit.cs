using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
        // Development verifier seam. Arm on the owner thread before preparing the
        // next native apply; CaptureFileWork consumes it into detached FileWork.
        static Action<WorkPhase, int> nextNativeWorkProbe;
        internal static void ArmNextNativeWorkProbe(Action<WorkPhase, int> probe)
        {
            if (probe == null) throw new ArgumentNullException(nameof(probe));
            if (nextNativeWorkProbe != null) throw new InvalidOperationException("A native preference work probe is already armed.");
            nextNativeWorkProbe = probe;
        }

        static Action<WorkPhase, int> ConsumeNativeWorkProbe()
        {
            var probe = nextNativeWorkProbe;
            nextNativeWorkProbe = null;
            return probe;
        }
#endif

        [ThreadStatic] static long[] timingTicks;

        internal readonly struct TimingAttachment : IDisposable
        {
            readonly long[] previous;
            readonly bool active;
            internal TimingAttachment(long[] ticks) { previous = timingTicks; timingTicks = ticks; active = true; }
            public void Dispose() { if (active) timingTicks = previous; }
        }

        internal readonly struct TimingScope : IDisposable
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
        internal static TimingScope MeasureOwnerApply() => Measure(WorkPhase.Total);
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

            internal int ChangedFileCount => changedCount;

            readonly string journalPath;
            readonly FileEntry[] files;
            readonly int changedCount, changedIndex;
            readonly string preparedJournal, committedJournal;
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
            readonly Action<WorkPhase, int> nativeWorkProbe;
#endif
            int executionStarted;
            FileWorkResult successfulOutcome;

            FileWork(string resolvedJournalPath, FileEntry[] capturedFiles, int changedFiles,
                int changedFileIndex, string prepared, string committed
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
                , Action<WorkPhase, int> probe
#endif
                )
            {
                journalPath = resolvedJournalPath;
                files = capturedFiles;
                changedCount = changedFiles;
                changedIndex = changedFileIndex;
                preparedJournal = prepared;
                committedJournal = committed;
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
                nativeWorkProbe = probe;
#endif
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
                return new FileWork(journalPath, files, changedCount, changedIndex, prepared, committed
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
                    , ConsumeNativeWorkProbe()
#endif
                    );
            }

            internal FileWorkResult Execute()
            {
#if UNITY_EDITOR
                return ExecuteCore(null);
#elif UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
                return ExecuteCore(nativeWorkProbe);
#else
                return ExecuteCore();
#endif
            }

            internal bool OwnsSuccessfulOutcome(FileWorkResult outcome)
                => outcome != null && ReferenceEquals(Volatile.Read(ref successfulOutcome), outcome);

#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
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
#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
                        beforeStep?.Invoke(WorkPhase.WriteSettings, changedIndex);
#endif
                        var file = files[changedIndex];
                        using (Measure(WorkPhase.WriteSettings)) Atomic(file.Path, file.Output);
                    }
                    else
                    {
#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
                        beforeStep?.Invoke(WorkPhase.PrepareJournal, -1);
#endif
                        using (Measure(WorkPhase.PrepareJournal)) Atomic(journalPath, preparedJournal);
                        prepared = true;
                        using (Measure(WorkPhase.WriteSettings))
                        {
                            for (int i = 0; i < files.Length; i++)
                            {
#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
                                beforeStep?.Invoke(WorkPhase.WriteSettings, i);
#endif
                                Atomic(files[i].Path, files[i].Output);
                            }
                        }
#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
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
#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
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
#if UNITY_EDITOR || (UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD)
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
                out PreparedApply prepared,out string error,out bool requiresRecovery,PreferenceWriteLease lease,
                bool? reverseTouchShifting,bool? onboardingComplete,float? compressorNoise,float? engineVolume,float? tireVolume)
            {
                prepared = null;
                if (lease == null && PreferenceWriteLease.IsHeld)
                {
                    requiresRecovery = false;
                    error = PreferenceWriteLease.BusyMessage;
                    return false;
                }
                lease?.RequireOwner();
                requiresRecovery = !RecoverFiles(out error);
                if (requiresRecovery) return false;
                if (lease == null)
                {
                    using var drain = Measure(WorkPhase.CheckpointDrain);
                    RaceCheckpointStore.Drain();
                }
                var paths = Paths; var outputs = new string[paths.Length];
                DrivingPreferences.Data drivingData=null;
                SharedAudioSettings.PreparedCommit audioData = default;
                UnitPreferences committedUnits = null;
                float noise=compressorNoise??SharedAudioSettings.CompressorNoise;
                float engine=engineVolume??SharedAudioSettings.EngineVolume,tires=tireVolume??SharedAudioSettings.TireVolume;
                try
                {
                    if (lease != null)
                    {
                        DrivingPreferences.ReloadControls();
                        SharedAudioSettings.EnsureLoaded();
                        _ = SharedUnitSettings.Current;
                    }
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

        internal enum OwnerApplyState { Writing, RecoveryRequired, PublicationRequired, Succeeded, Failed }

        // The owner retains this operation independently of the dialog. Only WorkerInput
        // and its managed prerequisite can be reached from the worker delegate.
        internal sealed class OwnerApply
        {
            sealed class WorkerInput
            {
                readonly FileWork work;
                readonly Task checkpointFence;

                internal WorkerInput(FileWork work, Task checkpointFence)
                {
                    this.work = work;
                    this.checkpointFence = checkpointFence;
                }

                internal async Task<FileWorkResult> Execute()
                {
                    if (checkpointFence != null) await checkpointFence.ConfigureAwait(false);
                    return work.Execute();
                }
            }

            readonly PreferenceWriteLease lease;
            readonly Func<bool> ownerIsCurrent;
            readonly string selectedSlot, selectedPath;
            readonly long selectedEpoch;
            readonly string[] targetPaths;
            PreparedApply prepared;
            Task<FileWorkResult> worker;
            FileWorkResult durable;
            bool preferencesPublished, settling;

            internal OwnerApplyState State { get; private set; } = OwnerApplyState.Writing;
            internal string Error { get; private set; }

            OwnerApply(PreferenceWriteLease lease, Func<bool> ownerIsCurrent)
            {
                this.lease = lease;
                this.ownerIsCurrent = ownerIsCurrent;
                ProfileStore.CaptureSelectedContext(out selectedSlot, out selectedPath, out selectedEpoch);
                targetPaths = Paths;
            }

            // A true result returns an operation the owner must settle, including
            // existing journal failures that still require recovery.
            internal static bool TryBegin(DriverSettings driver, int difficulty, UnitPreferences units, float master,
                float opponent, Task checkpointFence, Func<bool> ownerIsCurrent, out OwnerApply operation, out string error,
                bool? reverseTouchShifting = null, bool? onboardingComplete = null, float? compressorNoise = null,
                float? engineVolume = null, float? tireVolume = null)
            {
                if (ownerIsCurrent == null) throw new ArgumentNullException(nameof(ownerIsCurrent));
                operation = null;
                if (!PreferenceWriteLease.TryAcquire(out var lease))
                {
                    error = PreferenceWriteLease.BusyMessage;
                    return false;
                }

                try
                {
                    var pending = new OwnerApply(lease, ownerIsCurrent);
                    if (ProfileStore.IsValidatedSavePending())
                    {
                        error = "A progression save still needs to finish.";
                        return false;
                    }
                    if (!pending.MatchesOwner(out error)) return false;
                    if (!PreparedApply.TryCapture(driver, difficulty, units, master, opponent, out var prepared, out error,
                        out bool requiresRecovery, lease, reverseTouchShifting, onboardingComplete, compressorNoise,
                        engineVolume, tireVolume))
                    {
                        if (!requiresRecovery) return false;
                        lease.FenceReaders();
                        pending.State = OwnerApplyState.RecoveryRequired;
                        pending.Error = error;
                        operation = pending;
                        return true;
                    }

                    pending.prepared = prepared;
                    lease.FenceReaders();
                    bool checkpointReadyOnOwner = checkpointFence == null || checkpointFence.Status == TaskStatus.RanToCompletion;
                    if (prepared.Work.ChangedFileCount <= 1 && checkpointReadyOnOwner)
                    {
                        // Single-file replacement and no-op settlement are bounded owner
                        // work when no checkpoint writer must be awaited. Multi-file
                        // journal transactions always stay off the UI thread.
                        pending.worker = Task.FromResult(prepared.Work.Execute());
                    }
                    else pending.worker = Task.Run(new WorkerInput(prepared.Work, checkpointFence).Execute);
                    operation = pending;
                    return true;
                }
                finally
                {
                    if (operation == null) lease.Release();
                }
            }

            internal void Poll()
            {
                if (State != OwnerApplyState.Writing) return;
                lease.RequireOwner();
                var status = worker.Status;
                if (status != TaskStatus.RanToCompletion && status != TaskStatus.Faulted && status != TaskStatus.Canceled)
                    return;

                if (status != TaskStatus.RanToCompletion)
                {
                    Error = worker.Exception?.GetBaseException().Message ?? "Settings file work was canceled.";
                    worker = null;
                    State = OwnerApplyState.RecoveryRequired;
                    return;
                }

                var result = worker.Result;
                worker = null;
                if (result.Succeeded)
                {
                    durable = result;
                    State = OwnerApplyState.PublicationRequired;
                    return;
                }

                Error = result.Error;
                if (result.RequiresRecovery) State = OwnerApplyState.RecoveryRequired;
                else Finish(OwnerApplyState.Failed);
            }

            internal void DrainFileWorkForQuit()
            {
                if (State != OwnerApplyState.Writing) return;
                lease.RequireOwner();
                try { worker.GetAwaiter().GetResult(); }
                catch { /* Poll records the same cancellation or fault outcome as Update. */ }
                Poll();
            }

            internal bool TryRecover(out string error)
            {
                BeginSettlement(OwnerApplyState.RecoveryRequired);
                try
                {
                    if (!MatchesOwner(out error) || !RecoverFiles(out error))
                    {
                        Error = error;
                        return false;
                    }

                    Finish(OwnerApplyState.Failed);
                    return true;
                }
                finally { settling = false; }
            }

            // Reconciliation only touches the already-selected progression owner. It
            // must be safe to retry if it reports a post-commit publication failure.
            internal bool TryPublish(Action reconcileOwner, out string error)
            {
                if (reconcileOwner == null) throw new ArgumentNullException(nameof(reconcileOwner));
                BeginSettlement(OwnerApplyState.PublicationRequired);
                try
                {
                    if (!MatchesOwner(out error))
                    {
                        Error = error;
                        return false;
                    }
                    if (!preferencesPublished)
                    {
                        prepared.Publish(durable);
                        preferencesPublished = true;
                    }
                    reconcileOwner();
                    Finish(OwnerApplyState.Succeeded);
                    durable = null;
                    Error = error = null;
                    return true;
                }
                catch (Exception exception)
                {
                    Error = error = "Settings were written but could not be applied: " + exception.Message;
                    return false;
                }
                finally { settling = false; }
            }

            bool MatchesOwner(out string error)
            {
                try
                {
                    if (ownerIsCurrent())
                    {
                        ProfileStore.CaptureSelectedContext(out var slot, out var path, out var epoch);
                        var pathComparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                        if (epoch == selectedEpoch && string.Equals(slot, selectedSlot, StringComparison.Ordinal) &&
                            string.Equals(path, selectedPath, pathComparison))
                        {
                            var currentPaths = Paths;
                            for (int i = 0; i < targetPaths.Length; i++)
                            {
                                if (string.Equals(currentPaths[i], targetPaths[i], pathComparison)) continue;
                                error = "A settings file location changed before the write was settled.";
                                return false;
                            }
                            error = null;
                            return true;
                        }
                    }
                    error = "The selected settings owner or file location changed before the write was settled.";
                }
                catch (Exception exception) { error = "The settings owner could not be verified: " + exception.Message; }
                return false;
            }

            void BeginSettlement(OwnerApplyState expected)
            {
                lease.RequireOwner();
                if (settling || State != expected)
                    throw new InvalidOperationException("The settings write cannot start this settlement step.");
                settling = true;
            }

            void Finish(OwnerApplyState state)
            {
                lease.Release();
                State = state;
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
            if (!PreferenceWriteLease.IsHeld) return RecoverFiles(out error);
            error = PreferenceWriteLease.BusyMessage;
            return false;
        }

        static bool RecoverFiles(out string error)
        {
            using var timing = Measure(WorkPhase.Recovery);
            error = null;
            try
            {
                if (!File.Exists(JournalPath)) return true;
                var journal = JsonUtility.FromJson<Journal>(File.ReadAllText(JournalPath, Encoding.UTF8));
                if (journal == null) throw new InvalidDataException("Invalid settings recovery record.");
                if (!journal.committed) Undo(journal);
                File.Delete(JournalPath); DrivingPreferences.ReloadControlsAfterRecovery(); return true;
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
            => PreparedApply.TryCapture(driver,difficulty,units,master,opponent,out prepared,out error,out _,null,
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
