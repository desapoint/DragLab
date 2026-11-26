#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DragLab.Domain;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DragLab.Runtime
{
    /// <summary>Isolated Editor checks for the staged settings-file transaction.</summary>
    public static class PreferenceFileWorkChecks
    {
        const string ReportFlag = "-draglabL1DQueryReportFolder";
        static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        sealed class Trace
        {
            readonly string path;
            readonly StringBuilder text = new StringBuilder();
            int count;

            internal Trace(string reportPath)
            {
                path = reportPath;
                text.AppendLine("S06 preference file work; isolated authored files only; no player save or Unity scene.");
            }

            internal void Check(bool condition, string label)
            {
                text.AppendLine((condition ? "PASS: " : "FAIL: ") + label);
                if (!condition)
                {
                    throw new InvalidOperationException(label);
                }
                count++;
            }

            internal void Note(string value) => text.AppendLine(value);

            internal void Write(bool passed = true)
            {
                text.AppendLine("RESULT " + (passed ? "PASS" : "FAIL") + " count=" + count);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text.ToString(), Utf8NoBom);
            }
        }

        static FieldInfo RequiredStaticField(Type type, string name, BindingFlags flags)
            => type.GetField(name, flags) ?? throw new MissingFieldException(type.FullName, name);

        static void WithVerificationPaths(string profilePath, string audioPath, string unitPath, Action action)
        {
            var profile = RequiredStaticField(typeof(ProfileStore), "verificationPath", BindingFlags.Static | BindingFlags.NonPublic);
            var profileStatus = RequiredStaticField(typeof(ProfileStore), "status", BindingFlags.Static | BindingFlags.NonPublic);
            var audio = RequiredStaticField(typeof(SharedAudioSettings), "VerificationPath", BindingFlags.Static | BindingFlags.Public);
            var units = RequiredStaticField(typeof(SharedUnitSettings), "VerificationPath", BindingFlags.Static | BindingFlags.Public);
            var controlsPath = RequiredStaticField(typeof(DrivingPreferences), "controlsPath", BindingFlags.Static | BindingFlags.NonPublic);
            var reverseTouch = RequiredStaticField(typeof(DrivingPreferences), "reverseTouchShifting", BindingFlags.Static | BindingFlags.NonPublic);
            var onboarding = RequiredStaticField(typeof(DrivingPreferences), "appliedOnboardingComplete", BindingFlags.Static | BindingFlags.NonPublic);
            object oldProfile = profile.GetValue(null), oldAudio = audio.GetValue(null), oldUnits = units.GetValue(null);
            object oldProfileStatus = profileStatus.GetValue(null);
            object oldControlsPath = controlsPath.GetValue(null), oldReverseTouch = reverseTouch.GetValue(null);
            object oldOnboarding = onboarding.GetValue(null);
            try
            {
                profile.SetValue(null, profilePath);
                audio.SetValue(null, audioPath);
                units.SetValue(null, unitPath);
                action();
            }
            finally
            {
                profile.SetValue(null, oldProfile);
                profileStatus.SetValue(null, oldProfileStatus);
                audio.SetValue(null, oldAudio);
                units.SetValue(null, oldUnits);
                controlsPath.SetValue(null, oldControlsPath);
                reverseTouch.SetValue(null, oldReverseTouch);
                onboarding.SetValue(null, oldOnboarding);
            }
        }

        static void WithPreferenceCachesRestored(Action action)
        {
            const BindingFlags staticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var audioFields = typeof(SharedAudioSettings).GetFields(staticFields)
                .Where(field => !field.IsInitOnly && !field.IsLiteral).ToArray();
            var audioBefore = audioFields.Select(field => field.GetValue(null)).ToArray();
            var unitsField = RequiredStaticField(typeof(SharedUnitSettings), "preferences", staticFields);
            object unitsBefore = unitsField.GetValue(null);
            float listenerBefore = AudioListener.volume;
            try { action(); }
            finally
            {
                for (int i = 0; i < audioFields.Length; i++) audioFields[i].SetValue(null, audioBefore[i]);
                unitsField.SetValue(null, unitsBefore);
                AudioListener.volume = listenerBefore;
            }
        }

        static string ReportFolder()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], ReportFlag, StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(args[i + 1])) break;
                    return Path.GetFullPath(args[i + 1]);
                }
            throw new InvalidOperationException("Pass an isolated report folder with " + ReportFlag + ".");
        }

        static string RunFolder(string reportFolder)
        {
            string folder = Path.Combine(reportFolder, "preference-file-work-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        static void Put(string path, string value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, value, Utf8NoBom);
        }

        static bool ExactUtf8(string path, string expected)
            => File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(Utf8NoBom.GetBytes(expected));

        static bool NoArtifacts(string journalPath, params string[] paths)
            => !File.Exists(journalPath) && !File.Exists(journalPath + ".preferences.tmp") &&
                paths.All(path => !File.Exists(path + ".preferences.tmp"));

        static PreferenceCommit.FileWork NewWork(string journal, string[] paths, string[] outputs)
            => PreferenceCommit.CaptureFileWork(journal, paths, outputs);

        static PreferenceCommit.FileWorkResult Execute(PreferenceCommit.FileWork work,
            Action<PreferenceCommit.WorkPhase, int> hook = null)
            => hook == null ? work.Execute() : work.ExecuteForChecks(hook);

        static void CheckZeroAndSingles(Trace trace, string root)
        {
            string journal = Path.Combine(root, "zero", "settings-commit.json");
            string[] zeroPaths = ThreePaths(root, "zero");
            string[] zeroValues = { "original-driving", "original-audio", "original-units" };
            SeedThree(zeroPaths, zeroValues);
            var zeroCalls = new List<string>();
            var noChange = Execute(NewWork(journal, (string[])zeroPaths.Clone(), (string[])zeroValues.Clone()),
                (phase, index) => zeroCalls.Add(phase + ":" + index));
            trace.Check(noChange.Succeeded && !noChange.RequiresRecovery && Exactly(zeroPaths, zeroValues) &&
                NoArtifacts(journal, zeroPaths) && zeroCalls.Count == 0,
                "zero changes do not write, create a journal, invoke a stage, or leave temporary files");

            string existingJournal = Path.Combine(root, "single-existing", "settings-commit.json");
            string[] existingPaths = ThreePaths(root, "single-existing");
            string[] existingValues = { "old-existing", "same-audio", "same-units" };
            string[] existingOutputs = { "new-existing", "same-audio", "same-units" };
            SeedThree(existingPaths, existingValues);
            var replaceCalls = new List<string>();
            var replace = Execute(NewWork(existingJournal, existingPaths, existingOutputs),
                (phase, index) => replaceCalls.Add(phase + ":" + index));
            trace.Check(replace.Succeeded && !replace.RequiresRecovery && Exactly(existingPaths, existingOutputs) &&
                NoArtifacts(existingJournal, existingPaths) && string.Join("|", replaceCalls) == "WriteSettings:0",
                "single existing target is replaced without a journal and writes only its changed index");

            string missingJournal = Path.Combine(root, "single-missing", "settings-commit.json");
            string[] missingPaths = ThreePaths(root, "single-missing");
            string[] missingOutputs = { "same-driving", "new-missing", "same-units" };
            Put(missingPaths[0], missingOutputs[0]);
            Put(missingPaths[2], missingOutputs[2]);
            var moveCalls = new List<string>();
            var move = Execute(NewWork(missingJournal, missingPaths, missingOutputs),
                (phase, index) => moveCalls.Add(phase + ":" + index));
            trace.Check(move.Succeeded && !move.RequiresRecovery && Exactly(missingPaths, missingOutputs) &&
                NoArtifacts(missingJournal, missingPaths) && string.Join("|", moveCalls) == "WriteSettings:1",
                "single missing target is moved without a journal and writes only its changed index");
        }

        static string[] ThreePaths(string root, string leaf)
            => new[] { "driving-settings", "audio", "units" }.Select(name => Path.Combine(root, leaf, name + ".json")).ToArray();

        static string[] OldValues(string leaf)
            => new[] { leaf + "-old-driving\n", leaf + "-old-audio\n", leaf + "-old-units\n" };

        static string[] NewValues(string leaf)
            => new[] { leaf + "-new-driving\n", leaf + "-new-audio\n", leaf + "-new-units\n" };

        static string[] RecoveryValues(string leaf, bool old)
        {
            var values = old ? OldValues(leaf) : NewValues(leaf);
            values[0] = JsonUtility.ToJson(new DrivingPreferences.Data
            {
                driving = new DragLab.Domain.DriverSettings
                {
                    shifting = old ? DragLab.Domain.ShiftMode.Automatic : DragLab.Domain.ShiftMode.ManualClutch
                },
                difficulty = old ? 1 : 2
            });
            return values;
        }

        static void SeedThree(string[] paths, string[] values)
        {
            for (int i = 0; i < paths.Length; i++) Put(paths[i], values[i]);
        }

        static bool Exactly(string[] paths, string[] expected)
            => paths.Length == expected.Length && paths.Select((path, index) => ExactUtf8(path, expected[index])).All(value => value);

        static void CheckCopiesAndOrderedCommit(Trace trace, string root)
        {
            string journal = Path.Combine(root, "copy", "settings-commit.json");
            string[] paths = ThreePaths(root, "copy");
            string[] oldValues = OldValues("copy");
            string[] newValues = NewValues("copy");
            SeedThree(paths, oldValues);
            string[] capturedPaths = (string[])paths.Clone();
            string[] capturedOutputs = (string[])newValues.Clone();
            var work = NewWork(journal, capturedPaths, capturedOutputs);
            capturedPaths[0] = Path.Combine(root, "mutated", "wrong.json");
            capturedOutputs[0] = "mutated-output";
            string[] order = Array.Empty<string>();
            var result = Execute(work, (phase, index) =>
            {
                string token = phase == PreferenceCommit.WorkPhase.WriteSettings ? "WriteSettings:" + index : phase.ToString();
                order = order.Concat(new[] { token }).ToArray();
            });
            string expectedOrder = "PrepareJournal|WriteSettings:0|WriteSettings:1|WriteSettings:2|CommitJournal|Cleanup";
            trace.Check(result.Succeeded && !result.RequiresRecovery && Exactly(paths, newValues) &&
                !File.Exists(Path.Combine(root, "mutated", "wrong.json")),
                "captured paths and outputs are detached from caller arrays and all three outputs publish");
            trace.Check(string.Join("|", order) == expectedOrder,
                "multi-file operation preserves prepared journal, ordered writes, commit marker and cleanup");
            trace.Check(NoArtifacts(journal, paths), "successful multi-file commit retires journal and temporary files");
        }

        static void CheckHeldManagedHandoff(Trace trace, string root)
        {
            const string leaf = "held-managed-worker";
            string journal = Path.Combine(root, leaf, "settings-commit.json");
            string[] paths = ThreePaths(root, leaf);
            string[] oldValues = OldValues(leaf), newValues = NewValues(leaf);
            SeedThree(paths, oldValues);
            var captureTimer = Stopwatch.StartNew();
            var work = NewWork(journal, paths, newValues);
            captureTimer.Stop();
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            Task<(PreferenceCommit.FileWorkResult Result, double WorkerMs)> task = Task.Run(() =>
            {
                entered.Set();
                release.Wait();
                var workerTimer = Stopwatch.StartNew();
                var result = work.Execute();
                workerTimer.Stop();
                return (result, workerTimer.Elapsed.TotalMilliseconds);
            });
            (PreferenceCommit.FileWorkResult Result, double WorkerMs) completed = default;
            try
            {
                bool started = entered.Wait(TimeSpan.FromSeconds(5));
                trace.Check(started && !task.IsCompleted && Exactly(paths, oldValues) &&
                    !File.Exists(journal), "held managed worker remains incomplete without changing files before release");
            }
            finally
            {
                release.Set();
                completed = task.GetAwaiter().GetResult();
            }
            trace.Check(completed.Result.Succeeded && !completed.Result.RequiresRecovery && Exactly(paths, newValues) &&
                NoArtifacts(journal, paths), "released managed worker completes the immutable file handoff");
            trace.Note("TIMING held-managed-handoff capture_ms=" + captureTimer.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture) +
                " worker_execute_ms=" + completed.WorkerMs.ToString("F3", CultureInfo.InvariantCulture) +
                " artificial_hold_excluded=true scheduler_and_completion_latency=not_measured");
        }

        static void CheckInjectedFailures(Trace trace, string root)
        {
            foreach (var injection in new[]
            {
                (Phase: PreferenceCommit.WorkPhase.PrepareJournal, Index: -1, Name: "before prepared journal"),
                (Phase: PreferenceCommit.WorkPhase.WriteSettings, Index: 0, Name: "before first target"),
                (Phase: PreferenceCommit.WorkPhase.WriteSettings, Index: 1, Name: "before second target"),
                (Phase: PreferenceCommit.WorkPhase.WriteSettings, Index: 2, Name: "before third target"),
                (Phase: PreferenceCommit.WorkPhase.CommitJournal, Index: -1, Name: "before commit marker")
            })
            {
                string leaf = "failure-" + injection.Index + "-" + injection.Phase;
                string journal = Path.Combine(root, leaf, "settings-commit.json");
                string[] paths = ThreePaths(root, leaf);
                string[] oldValues = OldValues(leaf);
                SeedThree(paths, oldValues);
                string[] newValues = NewValues(leaf);
                bool sawPartialDurableState = false;
                var result = Execute(NewWork(journal, paths, newValues), (phase, index) =>
                {
                    if (phase == PreferenceCommit.WorkPhase.WriteSettings && index == 1)
                        sawPartialDurableState = File.Exists(journal) && ExactUtf8(paths[0], newValues[0]) &&
                            ExactUtf8(paths[1], oldValues[1]) && ExactUtf8(paths[2], oldValues[2]);
                    if (phase == injection.Phase && index == injection.Index)
                        throw new IOException("injected " + injection.Name);
                });
                trace.Check(!result.Succeeded && !result.RequiresRecovery && !string.IsNullOrWhiteSpace(result.Error) && Exactly(paths, oldValues) &&
                    NoArtifacts(journal, paths), "failure " + injection.Name + " rolls back exact originals and removes the journal");
                if (injection.Phase == PreferenceCommit.WorkPhase.WriteSettings && injection.Index == 1)
                    trace.Check(sawPartialDurableState, "second-target boundary observes prepared journal and only the first durable target changed");
            }

            string missingLeaf = "failure-missing-origin";
            string missingJournal = Path.Combine(root, missingLeaf, "settings-commit.json");
            string[] missingPaths = ThreePaths(root, missingLeaf);
            string[] missingOriginals = OldValues(missingLeaf);
            Put(missingPaths[0], missingOriginals[0]);
            Put(missingPaths[1], missingOriginals[1]);
            var missingResult = Execute(NewWork(missingJournal, missingPaths, NewValues(missingLeaf)), (phase, index) =>
            {
                if (phase == PreferenceCommit.WorkPhase.CommitJournal)
                    throw new IOException("injected marker failure for absent origin");
            });
            trace.Check(!missingResult.Succeeded && !missingResult.RequiresRecovery &&
                ExactUtf8(missingPaths[0], missingOriginals[0]) && ExactUtf8(missingPaths[1], missingOriginals[1]) &&
                !File.Exists(missingPaths[2]) &&
                NoArtifacts(missingJournal, missingPaths), "rollback deletes a target that did not exist in the captured origin");
        }

        static void CheckRecoveryAndCleanup(Trace trace, string root)
        {
            string profilePath = Path.Combine(root, "recovery", "save-slot-1.sqlite3");
            string profileDirectory = Path.GetDirectoryName(profilePath);
            Directory.CreateDirectory(profileDirectory);
            string journalPath = Path.Combine(profileDirectory, "settings-commit.json");
            string[] paths = new[]
            {
                Path.Combine(profileDirectory, "driving-settings.json"),
                Path.Combine(root, "recovery", "audio-settings.json"),
                Path.Combine(root, "recovery", "unit-settings.json")
            };

            WithVerificationPaths(profilePath, paths[1], paths[2], () =>
            {
                string leaf = "recovery-three";
                string[] oldValues = RecoveryValues(leaf, true), newValues = RecoveryValues(leaf, false);
                SeedThree(paths, oldValues);
                var failed = Execute(NewWork(journalPath, paths, newValues), (phase, index) =>
                {
                    if (phase == PreferenceCommit.WorkPhase.WriteSettings && index == 1)
                        throw new IOException("injected target failure");
                    if (phase == PreferenceCommit.WorkPhase.Rollback)
                        throw new IOException("injected rollback failure");
                });
                trace.Check(!failed.Succeeded && failed.RequiresRecovery && File.Exists(journalPath),
                    "failed rollback retains the uncommitted journal and reports recovery required");
                if (!PreferenceCommit.Recover(out var recoveryError) || recoveryError != null)
                    throw new InvalidOperationException("Owner-thread recovery failed: " + recoveryError);
                trace.Check(Exactly(paths, oldValues) && !File.Exists(journalPath),
                    "existing owner-thread recovery restores exact three-file origins after rollback failure");

                string cleanupLeaf = "cleanup-committed";
                oldValues = RecoveryValues(cleanupLeaf, true); newValues = RecoveryValues(cleanupLeaf, false);
                SeedThree(paths, oldValues);
                bool committedMarkerObserved = false;
                FileStream cleanupLock = null;
                PreferenceCommit.FileWorkResult committed;
                try
                {
                    committed = Execute(NewWork(journalPath, paths, newValues), (phase, index) =>
                    {
                        if (phase != PreferenceCommit.WorkPhase.Cleanup) return;
                        var marker = JsonUtility.FromJson<LegacyJournal>(File.ReadAllText(journalPath, Encoding.UTF8));
                        committedMarkerObserved = marker != null && marker.committed;
                        if (Application.platform == RuntimePlatform.WindowsEditor)
                            cleanupLock = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        else throw new IOException("injected cleanup failure");
                    });
                }
                finally { cleanupLock?.Dispose(); }
                trace.Check(committed.Succeeded && !committed.RequiresRecovery && File.Exists(journalPath) && Exactly(paths, newValues),
                    "cleanup failure after the commit marker remains a successful committed result");
                trace.Check(committedMarkerObserved &&
                    (Application.platform != RuntimePlatform.WindowsEditor || cleanupLock != null),
                    Application.platform == RuntimePlatform.WindowsEditor
                        ? "real journal FileShare.Read blocks cleanup after the committed marker"
                        : "committed marker is present before injected cleanup failure");
                if (!PreferenceCommit.Recover(out recoveryError) || recoveryError != null)
                    throw new InvalidOperationException("Committed cleanup recovery failed: " + recoveryError);
                trace.Check(!File.Exists(journalPath) && Exactly(paths, newValues),
                    "recovery of a committed journal removes it without undoing outputs");
            });
        }

        [Serializable]
        sealed class LegacyEntry
        {
            public bool exists;
            public string text;
        }

        [Serializable]
        sealed class LegacyJournal
        {
            public bool committed;
            public LegacyEntry[] entries;
        }

        static void CheckLegacyFourEntryRecovery(Trace trace, string root)
        {
            string profilePath = Path.Combine(root, "legacy-four", "save-slot-1.sqlite3");
            string directory = Path.GetDirectoryName(profilePath);
            Directory.CreateDirectory(directory);
            string legacy = Path.Combine(directory, "profile-v1.json");
            string backup = legacy + ".bak";
            string audio = Path.Combine(root, "legacy-four", "audio-settings.json");
            string units = Path.Combine(root, "legacy-four", "unit-settings.json");
            string[] paths = { legacy, backup, audio, units };
            string[] before = { "legacy-profile-original", "", "legacy-audio-original", "legacy-units-original" };
            string[] after = { "legacy-profile-replaced", "legacy-backup-created", "legacy-audio-replaced", "legacy-units-replaced" };
            for (int i = 0; i < paths.Length; i++) Put(paths[i], after[i]);
            var entries = paths.Select((path, index) => new LegacyEntry
            {
                exists = index != 1,
                text = index == 1 ? null : before[index]
            }).ToArray();
            string journal = Path.Combine(directory, "settings-commit.json");
            Put(journal, JsonUtility.ToJson(new LegacyJournal { committed = false, entries = entries }));

            WithVerificationPaths(profilePath, audio, units, () =>
            {
                if (!PreferenceCommit.Recover(out var error) || error != null)
                    throw new InvalidOperationException("Legacy four-entry recovery failed: " + error);
                trace.Check(ExactUtf8(legacy, before[0]) && !File.Exists(backup) &&
                    ExactUtf8(audio, before[2]) && ExactUtf8(units, before[3]) &&
                    !File.Exists(journal), "historical four-entry recovery restores legacy profile/backup/audio/units mapping");
            });
        }

        static void CheckActualWindowsLock(Trace trace, string root)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                trace.Note("SKIP: Windows FileShare.Read replacement semantics are only checked on Windows Editor.");
                return;
            }
            string leaf = "actual-lock";
            string journal = Path.Combine(root, leaf, "settings-commit.json");
            string[] paths = ThreePaths(root, leaf);
            string[] oldValues = RecoveryValues(leaf, true);
            SeedThree(paths, oldValues);
            PreferenceCommit.FileWorkResult result;
            using (new FileStream(paths[0], FileMode.Open, FileAccess.Read, FileShare.Read))
                result = Execute(NewWork(journal, paths, RecoveryValues(leaf, false)));
            trace.Check(!result.Succeeded && result.RequiresRecovery && File.Exists(journal),
                "real FileShare.Read lock preserves the prepared journal when rollback cannot replace the locked target");

            string profilePath = Path.Combine(root, leaf, "save-slot-1.sqlite3");
            WithVerificationPaths(profilePath, paths[1], paths[2], () =>
            {
                if (!PreferenceCommit.Recover(out var error) || error != null)
                    throw new InvalidOperationException("Locked-file recovery failed: " + error);
                trace.Check(Exactly(paths, oldValues) && NoArtifacts(journal, paths),
                    "real lock release followed by existing recovery restores exact files");
            });
        }

        [Serializable]
        sealed class SavedAudioReference
        {
            public int version = 1;
            public float masterVolume, opponentVolume, compressorNoise, engineVolume, tireVolume;
        }

        static void CheckAudioEncoding(Trace trace)
        {
            var random = new System.Random(171818);
            float NextGain() => BitConverter.ToSingle(BitConverter.GetBytes(random.Next(0x3f800001)), 0);
            int Bits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
            int FileBits(float value) => value == 0f ? 0 : Bits(value);
            for (int i = 0; i < 2048; i++)
            {
                var input = new SavedAudioReference
                {
                    masterVolume = i == 0 ? 0f : NextGain(),
                    opponentVolume = i == 0 ? 1f : NextGain(),
                    compressorNoise = i == 0 ? float.Epsilon : NextGain(),
                    engineVolume = i == 0 ? BitConverter.ToSingle(BitConverter.GetBytes(int.MinValue), 0) : NextGain(),
                    tireVolume = i == 0 ? .65f : NextGain()
                };
                var audio = new SharedAudioSettings.PreparedCommit(input.masterVolume, input.opponentVolume,
                    input.compressorNoise, input.engineVolume, input.tireVolume);
                var encoded = audio.Encode();
                var loaded = JsonUtility.FromJson<SavedAudioReference>(encoded);
                if (encoded != JsonUtility.ToJson(input, true) || loaded.version != input.version ||
                    Bits(Mathf.Clamp01(loaded.masterVolume)) != FileBits(input.masterVolume) ||
                    Bits(Mathf.Clamp01(loaded.opponentVolume)) != FileBits(input.opponentVolume) ||
                    Bits(Mathf.Clamp01(loaded.compressorNoise)) != FileBits(input.compressorNoise) ||
                    Bits(Mathf.Clamp01(loaded.engineVolume)) != FileBits(input.engineVolume) ||
                    Bits(Mathf.Clamp01(loaded.tireVolume)) != FileBits(input.tireVolume))
                    throw new InvalidOperationException("Typed audio differs from the file boundary at vector " + i + " / " + encoded);
            }
            trace.Check(true, "2,048 typed audio vectors match existing file bytes and decoded gain bits");
        }

        static void CheckTypedPublication(Trace trace, string root)
        {
            string leaf = "typed-publication";
            string[] paths = ThreePaths(root, leaf);
            string profilePath = Path.Combine(root, leaf, "save-slot-1.sqlite3");
            string journalPath = Path.Combine(root, leaf, "settings-commit.json");
            WithPreferenceCachesRestored(() =>
            {
                WithVerificationPaths(profilePath, paths[1], paths[2], () =>
                {
                    var candidate = new UnitPreferences { speed = SpeedUnit.MilesPerHour,
                        pressure = PressureUnit.Psi, torque = TorqueUnit.PoundFeet };
                    SharedUnitSettings.Reload();
                    var originalUnits = SharedUnitSettings.Current;
                    bool Apply(float master, UnitPreferences units, out string error) =>
                        PreferenceCommit.TryApply(new DriverSettings(), 1, units, master, .41f, out error,
                            true, true, .15f, .65f, .28f);
                    trace.Check(Apply(.32f, candidate, out var error) && error == null,
                        "synchronous Apply publishes the captured values after a successful durable transaction");
                    var committed = SharedUnitSettings.Current;
                    candidate.speed = SpeedUnit.MetresPerSecond;
                    trace.Check(!ReferenceEquals(committed, candidate) && !ReferenceEquals(committed, originalUnits) &&
                        committed.speed == SpeedUnit.MilesPerHour && committed.pressure == PressureUnit.Psi &&
                        committed.torque == TorqueUnit.PoundFeet && originalUnits.speed == SpeedUnit.KilometresPerHour,
                        "unit publication detaches the confirmed values and preserves previously held snapshots");
                    bool AudioMatches() => SharedAudioSettings.MasterVolume == .32f &&
                        SharedAudioSettings.OpponentVolume == .41f && SharedAudioSettings.DspMasterVolume == .32f &&
                        SharedAudioSettings.DspCompressorNoise == .15f && SharedAudioSettings.DspEngineVolume == .65f &&
                        SharedAudioSettings.DspTireVolume == .28f;
                    trace.Check(AudioMatches() && DrivingPreferences.ReverseTouchShifting &&
                        AudioListener.volume == 1f && SharedAudioSettings.Status == "Shared audio settings loaded.",
                        "typed audio publication installs the exact display and DSP values with the driving controls");
                    SharedAudioSettings.Reload();
                    SharedUnitSettings.Reload();
                    var reloaded = SharedUnitSettings.Current;
                    trace.Check(AudioMatches() && reloaded.speed == committed.speed &&
                        reloaded.pressure == committed.pressure && reloaded.torque == committed.torque,
                        "explicit reload agrees with the typed publication");
                    if (Application.platform == RuntimePlatform.WindowsEditor)
                    {
                        using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                            trace.Check(!Apply(.81f, new UnitPreferences(), out error) && error != null &&
                                ReferenceEquals(SharedUnitSettings.Current, reloaded) && AudioMatches() &&
                                File.Exists(journalPath), "a locked write retains the previously applied cache objects and DSP gains");
                        trace.Check(PreferenceCommit.Recover(out error) && error == null && NoArtifacts(journalPath, paths),
                            "failed publication fixture recovers its isolated preferences after the lock is released");
                    }
                    float negativeZero = BitConverter.ToSingle(BitConverter.GetBytes(int.MinValue), 0);
                    bool PositiveZero(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0) == 0;
                    trace.Check(PreferenceCommit.TryApply(new DriverSettings(), 1, reloaded, negativeZero, negativeZero,
                        out error, true, true, negativeZero, negativeZero, negativeZero) && error == null &&
                        PositiveZero(SharedAudioSettings.MasterVolume) && PositiveZero(SharedAudioSettings.OpponentVolume) &&
                        PositiveZero(SharedAudioSettings.DspMasterVolume) && PositiveZero(SharedAudioSettings.DspCompressorNoise) &&
                        PositiveZero(SharedAudioSettings.DspEngineVolume) && PositiveZero(SharedAudioSettings.DspTireVolume),
                        "confirmed signed-zero gains publish the same positive-zero bits as the stored format");
                });
            });

            bool DefaultUnits(UnitPreferences value) => value.version == 1 && value.speed == SpeedUnit.KilometresPerHour &&
                value.pressure == PressureUnit.Bar && value.torque == TorqueUnit.NewtonMetres;
            trace.Check(DefaultUnits(SharedUnitSettings.PrepareCommitted(null)) &&
                DefaultUnits(SharedUnitSettings.PrepareCommitted(new UnitPreferences { version = 2, speed = SpeedUnit.MilesPerHour })) &&
                DefaultUnits(SharedUnitSettings.PrepareCommitted(new UnitPreferences { speed = (SpeedUnit)99,
                    pressure = (PressureUnit)99, torque = (TorqueUnit)99 })),
                "typed unit preparation uses the disk loader's default and sanitization rules");
        }

        static void CheckPreparedApplyOwnership(Trace trace, string root)
        {
            string leaf = "prepared-apply";
            string[] paths = ThreePaths(root, leaf);
            string profilePath = Path.Combine(root, leaf, "save-slot-1.sqlite3");
            string journalPath = Path.Combine(root, leaf, "settings-commit.json");
            WithPreferenceCachesRestored(() => WithVerificationPaths(profilePath, paths[1], paths[2], () =>
            {
                string[] oldValues = RecoveryValues(leaf, true);
                SeedThree(paths, oldValues);
                var originalAudio = new SharedAudioSettings.PreparedCommit(.21f, .31f, .41f, .51f, .61f);
                Put(paths[1], originalAudio.Encode());
                var originalUnits = new UnitPreferences { speed = SpeedUnit.KilometresPerHour,
                    pressure = PressureUnit.Bar, torque = TorqueUnit.NewtonMetres };
                Put(paths[2], JsonUtility.ToJson(originalUnits, true));

                SharedAudioSettings.ClearVerificationCache();
                SharedUnitSettings.Reload();
                float oldMaster = SharedAudioSettings.MasterVolume;
                float oldOpponent = SharedAudioSettings.OpponentVolume;
                float oldNoise = SharedAudioSettings.DspCompressorNoise;
                float oldEngine = SharedAudioSettings.DspEngineVolume;
                float oldTires = SharedAudioSettings.DspTireVolume;
                var oldUnitObject = SharedUnitSettings.Current;
                DrivingPreferences.PublishControls(new DrivingPreferences.Data { reverseTouchShifting = false });
                float listenerBefore = AudioListener.volume;

                var draftUnits = new UnitPreferences { speed = SpeedUnit.MilesPerHour,
                    pressure = PressureUnit.Psi, torque = TorqueUnit.PoundFeet };
                const float master = .72f, opponent = .63f, noise = .14f, engine = .83f, tires = .37f;
                bool Capture(UnitPreferences candidate, out PreferenceCommit.PreparedApply prepared, out string error)
                    => PreferenceCommit.TryCaptureApply(new DriverSettings(), 2, candidate, master, opponent,
                        out prepared, out error, true, true, noise, engine, tires);
                bool Rejected(Action action)
                {
                    try { action(); return false; }
                    catch (InvalidOperationException) { return true; }
                }
                trace.Check(Capture(draftUnits, out var prepared, out var captureError) && captureError == null,
                    "prepared Apply captures typed settings and detached disk work on the owner thread");
                bool OldCaches()
                {
                    var current = SharedUnitSettings.Current;
                    return ReferenceEquals(current, oldUnitObject) && current.speed == SpeedUnit.KilometresPerHour &&
                        current.pressure == PressureUnit.Bar && current.torque == TorqueUnit.NewtonMetres &&
                        SharedAudioSettings.MasterVolume == oldMaster && SharedAudioSettings.OpponentVolume == oldOpponent &&
                        SharedAudioSettings.CompressorNoise == oldNoise && SharedAudioSettings.EngineVolume == oldEngine &&
                        SharedAudioSettings.TireVolume == oldTires &&
                        SharedAudioSettings.DspMasterVolume == oldMaster && SharedAudioSettings.DspCompressorNoise == oldNoise &&
                        SharedAudioSettings.DspEngineVolume == oldEngine && SharedAudioSettings.DspTireVolume == oldTires &&
                        !DrivingPreferences.ReverseTouchShifting && AudioListener.volume == listenerBefore;
                }
                trace.Check(OldCaches(), "typed capture leaves audio, DSP, unit and driving-control caches unchanged");
                var fabricatedSuccess = new PreferenceCommit.FileWorkResult(true, false, null);
                trace.Check(Rejected(() => prepared.Publish(fabricatedSuccess)) && OldCaches(),
                    "a fabricated success cannot publish a draft before disk work");

                draftUnits.speed = SpeedUnit.MetresPerSecond;
                draftUnits.pressure = PressureUnit.Kilopascals;
                string[] expectedOutputs =
                {
                    DrivingPreferences.Encode(new DriverSettings(), 2, true, true),
                    new SharedAudioSettings.PreparedCommit(master, opponent, noise, engine, tires).Encode(),
                    JsonUtility.ToJson(new UnitPreferences { speed = SpeedUnit.MilesPerHour,
                        pressure = PressureUnit.Psi, torque = TorqueUnit.PoundFeet }, true)
                };
                var work = prepared.Work;
                var worker = Task.Run(work.Execute);
                var durable = worker.GetAwaiter().GetResult();
                trace.Check(durable.Succeeded && !durable.RequiresRecovery && Exactly(paths, expectedOutputs) && OldCaches(),
                    "worker executes only captured disk work; durable files do not publish caches before owner handoff");
                trace.Check(Rejected(() => prepared.Publish(fabricatedSuccess)) && OldCaches(),
                    "publication requires the actual result instance even after the write settles");
                trace.Check(Rejected(() => work.Execute()) && Exactly(paths, expectedOutputs) && OldCaches(),
                    "executed file work rejects a repeat and preserves its durable outcome");
                bool wrongThreadRejected = Task.Run(() => Rejected(() => prepared.Publish(durable))).GetAwaiter().GetResult();
                trace.Check(wrongThreadRejected && OldCaches(),
                    "prepared publication rejects a worker thread and leaves the live caches untouched");
                trace.Check(Rejected(() => prepared.Publish(default)) && OldCaches(),
                    "prepared publication rejects a default disk result");

                var otherUnits = new UnitPreferences { speed = SpeedUnit.MetresPerSecond,
                    pressure = PressureUnit.Kilopascals, torque = TorqueUnit.NewtonMetres };
                if (!Capture(otherUnits, out var foreign, out captureError) || captureError != null)
                    throw new InvalidOperationException("Foreign prepared Apply capture failed: " + captureError);
                trace.Check(Rejected(() => foreign.Publish(durable)) && OldCaches(),
                    "a different prepared Apply rejects this disk result without publication");

                if (!Capture(otherUnits, out var failedPrepared, out captureError) || captureError != null)
                    throw new InvalidOperationException("Failure prepared Apply capture failed: " + captureError);
                var failed = failedPrepared.Work.ExecuteForChecks((phase, index) =>
                {
                    if (phase == PreferenceCommit.WorkPhase.WriteSettings)
                        throw new IOException("injected prepared-apply disk failure");
                });
                trace.Check(!failed.Succeeded && !failed.RequiresRecovery && NoArtifacts(journalPath, paths) &&
                    Exactly(paths, expectedOutputs) &&
                    Rejected(() => failedPrepared.Publish(failed)) && OldCaches(),
                    "failed matching disk proof is rejected and preserves all published caches");

                prepared.Publish(durable);
                var appliedUnits = SharedUnitSettings.Current;
                bool AppliedAudio() => SharedAudioSettings.MasterVolume == master &&
                    SharedAudioSettings.OpponentVolume == opponent && SharedAudioSettings.CompressorNoise == noise &&
                    SharedAudioSettings.EngineVolume == engine && SharedAudioSettings.TireVolume == tires &&
                    SharedAudioSettings.DspMasterVolume == master &&
                    SharedAudioSettings.DspCompressorNoise == noise && SharedAudioSettings.DspEngineVolume == engine &&
                    SharedAudioSettings.DspTireVolume == tires;
                trace.Check(!ReferenceEquals(appliedUnits, oldUnitObject) && !ReferenceEquals(appliedUnits, draftUnits) &&
                    appliedUnits.speed == SpeedUnit.MilesPerHour && appliedUnits.pressure == PressureUnit.Psi &&
                    appliedUnits.torque == TorqueUnit.PoundFeet && AppliedAudio() &&
                    DrivingPreferences.ReverseTouchShifting && AudioListener.volume == 1f,
                    "owner publication installs detached captured units, display audio, DSP gains and driving control");
                trace.Check(Rejected(() => prepared.Publish(durable)),
                    "prepared Apply rejects duplicate publication");

                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    var lockedCandidate = new UnitPreferences { speed = SpeedUnit.MetresPerSecond,
                        pressure = PressureUnit.Bar, torque = TorqueUnit.NewtonMetres };
                    if (!PreferenceCommit.TryCaptureApply(new DriverSettings(), 1, lockedCandidate,
                        .81f, .82f, out var lockedPrepared, out captureError, false, true, .83f, .84f, .85f) ||
                        captureError != null)
                        throw new InvalidOperationException("Locked prepared Apply capture failed: " + captureError);
                    PreferenceCommit.FileWorkResult lockedResult;
                    var lockedWork = lockedPrepared.Work;
                    using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        var lockedWorker = Task.Run(lockedWork.Execute);
                        lockedResult = lockedWorker.GetAwaiter().GetResult();
                    }
                    trace.Check(!lockedResult.Succeeded && lockedResult.RequiresRecovery && File.Exists(journalPath) &&
                        ReferenceEquals(SharedUnitSettings.Current, appliedUnits) && AppliedAudio() &&
                        DrivingPreferences.ReverseTouchShifting && Rejected(() => lockedPrepared.Publish(lockedResult)),
                        "locked prepared write retains the prepared journal and all previously published cache values");
                    if (!PreferenceCommit.Recover(out var lockRecoveryError) || lockRecoveryError != null)
                        throw new InvalidOperationException("Locked prepared Apply recovery failed: " + lockRecoveryError);
                    trace.Check(NoArtifacts(journalPath, paths) && Exactly(paths, expectedOutputs) &&
                        ReferenceEquals(SharedUnitSettings.Current, appliedUnits) &&
                        AppliedAudio() && DrivingPreferences.ReverseTouchShifting,
                        "owner recovery after locked prepared write restores files without changing applied caches");
                }
            }));
        }

        static bool RejectsInvalidOperation(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException) { return true; }
        }

        static void CheckDriverValueComparison(Trace trace)
        {
            var baseline = new DriverSettings();
            string baselineJson = JsonUtility.ToJson(baseline);
            trace.Check(baseline.HasSameValues(baseline) && baseline.HasSameValues(baseline.Copy()) &&
                !baseline.HasSameValues(null), "typed driver comparison handles identity, copies and null");
            foreach (var field in typeof(DriverSettings).GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                var changed = baseline.Copy();
                object original = field.GetValue(baseline);
                object distinct = original switch
                {
                    bool flag => !flag,
                    float number => number + 1f,
                    double number => number + 1d,
                    int count => count + 1,
                    Enum option => Enum.GetValues(option.GetType()).Cast<object>().First(value => !Equals(value, option)),
                    _ => throw new InvalidOperationException("Add a driving value comparison case for " + field.Name)
                };
                field.SetValue(changed, distinct);
                trace.Check(!baseline.HasSameValues(changed) && !changed.HasSameValues(baseline) &&
                    JsonUtility.ToJson(changed) != baselineJson,
                    "typed comparison and the historical fixture both detect " + field.Name);
            }

            var zero = new DriverSettings { reactionSeconds = 0d, clutchReleaseSeconds = 0f, soundVolume = 0f };
            var signedZero = zero.Copy();
            signedZero.reactionSeconds = BitConverter.Int64BitsToDouble(long.MinValue);
            signedZero.clutchReleaseSeconds = BitConverter.Int32BitsToSingle(int.MinValue);
            signedZero.soundVolume = signedZero.clutchReleaseSeconds;
            trace.Check(zero.HasSameValues(signedZero) && JsonUtility.ToJson(zero) == JsonUtility.ToJson(signedZero),
                "signed zero retains the existing driving preference equality");
            zero.reactionSeconds = signedZero.reactionSeconds = double.NaN;
            zero.clutchReleaseSeconds = signedZero.clutchReleaseSeconds = float.PositiveInfinity;
            trace.Check(zero.HasSameValues(signedZero), "equal non-finite representations do not dirty an unchanged draft");
            signedZero.clutchReleaseSeconds = float.NegativeInfinity;
            trace.Check(!zero.HasSameValues(signedZero), "a real non-finite value change remains distinct");
        }

        static void CheckWriterLease(Trace trace)
        {
            if (!PreferenceWriteLease.TryAcquire(out var first))
                throw new InvalidOperationException("Preference writer lease was already held before the fixture.");
            try
            {
                trace.Check(PreferenceWriteLease.IsHeld && !PreferenceWriteLease.TryAcquire(out var competing) && competing == null,
                    "an active process-wide lease excludes another preference writer on the same thread");
                trace.Check(Task.Run(() => !PreferenceWriteLease.TryAcquire(out _) &&
                    RejectsInvalidOperation(first.RequireOwner) && RejectsInvalidOperation(first.Release)).GetAwaiter().GetResult() &&
                    PreferenceWriteLease.IsHeld, "other threads cannot acquire, use or release the active writer lease");
            }
            finally { first.Release(); }
            if (!PreferenceWriteLease.TryAcquire(out var second))
                throw new InvalidOperationException("Preference lease was not released for the next owner.");
            try
            {
                trace.Check(RejectsInvalidOperation(first.Release) && PreferenceWriteLease.IsHeld,
                    "releasing a stale lease cannot clear the active replacement");
                second.RequireOwner();
            }
            finally { second.Release(); }
            trace.Check(!PreferenceWriteLease.IsHeld, "the current owner explicitly releases the process-wide lease");
        }

        static void PollOwnerApply(PreferenceCommit.OwnerApply operation)
        {
            if (!SpinWait.SpinUntil(() =>
            {
                operation.Poll();
                return operation.State != PreferenceCommit.OwnerApplyState.Writing;
            }, TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Preference file worker did not settle.");
        }

        static void CheckRetainedOwnerApply(Trace trace, string root)
        {
            const string leaf = "lease";
            string[] paths = ThreePaths(root, leaf);
            string profilePath = Path.Combine(root, leaf, "save-slot-1.sqlite3");
            string journalPath = Path.Combine(root, leaf, "settings-commit.json");
            WithPreferenceCachesRestored(() => WithVerificationPaths(profilePath, paths[1], paths[2], () =>
            {
                var originalDriver = new DriverSettings { shifting = ShiftMode.Automatic };
                var changedDriver = new DriverSettings { shifting = ShiftMode.ManualClutch };
                var originalUnits = new UnitPreferences();
                var changedUnits = new UnitPreferences { speed = SpeedUnit.MilesPerHour };
                string[] Outputs(DriverSettings driver, int difficulty, UnitPreferences units, float master, bool reverse)
                    => new[] { DrivingPreferences.Encode(driver, difficulty, reverse, reverse),
                        new SharedAudioSettings.PreparedCommit(master, .3f, .4f, .5f, .6f).Encode(), JsonUtility.ToJson(units, true) };
                string[] original = Outputs(originalDriver, 1, originalUnits, .2f, false);
                string[] changed = Outputs(changedDriver, 2, changedUnits, .7f, true);
                SeedThree(paths, original);
                SharedAudioSettings.ClearVerificationCache();
                SharedUnitSettings.Reload();
                DrivingPreferences.ReloadControls();
                var appliedUnits = SharedUnitSettings.Current;
                trace.Check(SharedAudioSettings.MasterVolume == .2f && !DrivingPreferences.ReverseTouchShifting,
                    "retained writer fixture seeds previously applied caches");
                SharedAudioSettings.SetOpponentVolume(.34f, false);

                bool currentOwner = true;
                bool Begin(DriverSettings driver, int difficulty, UnitPreferences units, float master, bool reverse,
                    Task fence, out PreferenceCommit.OwnerApply pending, out string error)
                    => PreferenceCommit.OwnerApply.TryBegin(driver, difficulty, units, master, .3f,
                        fence, () => currentOwner, out pending, out error, reverse, reverse, .4f, .5f, .6f);
                bool OldCaches() => ReferenceEquals(SharedUnitSettings.Current, appliedUnits) &&
                    SharedAudioSettings.MasterVolume == .2f && SharedAudioSettings.OpponentVolume == .34f &&
                    SharedAudioSettings.DspMasterVolume == .2f &&
                    !DrivingPreferences.ReverseTouchShifting;

                trace.Check(!Begin(changedDriver, 2, changedUnits, 2, true, null, out var invalid, out var invalidError) &&
                    invalid == null && !string.IsNullOrEmpty(invalidError) && !PreferenceWriteLease.IsHeld &&
                    Exactly(paths, original) && OldCaches(), "invalid capture releases the acquired lease with no file or cache changes");
                const string unreadableDriving = "Invalid driving preferences";
                Put(paths[0], unreadableDriving);
                trace.Check(!Begin(changedDriver, 2, changedUnits, .7f, true, null, out var invalidSeed, out var seedError) &&
                    invalidSeed == null && !string.IsNullOrEmpty(seedError) && !PreferenceWriteLease.IsHeld &&
                    ExactUtf8(paths[0], unreadableDriving) && OldCaches() && changedDriver.shifting == ShiftMode.ManualClutch &&
                    changedUnits.speed == SpeedUnit.MilesPerHour, "invalid driving seed returns a capture error and preserves the draft and source");
                Put(paths[0], original[0]);

                var fence = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!Begin(changedDriver, 2, changedUnits, .7f, true, fence.Task, out var operation, out var beginError))
                    throw new InvalidOperationException("Held preference capture failed: " + beginError);
                try
                {
                    operation.Poll();
                    trace.Check(operation.State == PreferenceCommit.OwnerApplyState.Writing && PreferenceWriteLease.IsHeld &&
                        OldCaches() && Exactly(paths, original) && NoArtifacts(journalPath, paths),
                        "held predecessor permits owner polling and preserves old files and caches");
                    SharedAudioSettings.SetMasterVolume(.91f, false);
                    SharedAudioSettings.SetOpponentVolume(.92f);
                    SharedAudioSettings.Save();
                    SharedUnitSettings.Set(SpeedUnit.MetresPerSecond, PressureUnit.Psi);
                    SharedUnitSettings.Set(SpeedUnit.MetresPerSecond, PressureUnit.Psi, TorqueUnit.PoundFeet);
                    trace.Check(PreferenceWriteLease.IsReadFenced && OldCaches() && Exactly(paths, original),
                        "legacy audio setters, deferred audio save and both unit setters preserve held files and caches");
                    var quickDraft = new PlayerProfile { driving = changedDriver, difficulty = 2 };
                    trace.Check(!ProfileStore.TrySavePreferences(quickDraft, out var drivingError) &&
                        !string.IsNullOrEmpty(drivingError) && RejectsInvalidOperation(() => DrivingPreferences.Ensure(quickDraft)) &&
                        !PreferenceCommit.TryApply(quickDraft, changedUnits, .7f, .3f, out var applyError) &&
                        !string.IsNullOrEmpty(applyError) && Exactly(paths, original),
                        "direct driving autosave, ensure and synchronous preference Apply yield the active writer");
                    trace.Check(!PreferenceCommit.PreparedApply.TryCapture(changedDriver, 2, changedUnits, .7f, .3f,
                        out var uncoupled, out _, out _, null, true, true, .4f, .5f, .6f) && uncoupled == null,
                        "the prepared capture entry point requires the active writer lease while a write is held");
                    ProfileStore.CaptureSelectedContext(out var selectedSlot, out var selectedPath, out var initialEpoch);
                    bool resetRequired = ProfileStore.ResetRequired;
                    trace.Check(RejectsInvalidOperation(() => ProfileStore.Load(false)) &&
                        RejectsInvalidOperation(() => ProfileStore.UseSlot("lease-switch")) &&
                        RejectsInvalidOperation(() => ProfileStore.VerificationPath = Path.Combine(root, leaf, "other-profile.sqlite3")),
                        "load and both selection paths refuse before touching the retained preference owner");
                    trace.Check(!ProfileStore.TryReset(quickDraft, out var fresh) && ReferenceEquals(fresh, quickDraft) &&
                        !ProfileStore.TryResetIncompatibleSave(out var resetError) && resetError == PreferenceWriteLease.BusyMessage &&
                        !ProfileStore.TrySave(quickDraft) && RejectsInvalidOperation(() => ProfileStore.BeginValidatedSave(quickDraft)),
                        "reset and both legacy write entries refuse while the preference owner is retained");
                    ProfileStore.CaptureSelectedContext(out var currentSlot, out var currentPath, out var currentEpoch);
                    trace.Check(currentSlot == selectedSlot && currentPath == selectedPath && currentEpoch == initialEpoch &&
                        ProfileStore.ResetRequired == resetRequired && !File.Exists(profilePath) && Exactly(paths, original) &&
                        quickDraft.mechanicsVersion == 0 && OldCaches(),
                        "refusals preserve selection, reset status, files and unnormalized input owner");
                    trace.Check(!Begin(changedDriver, 2, changedUnits, .8f, true, null, out var competitor, out var busyError) &&
                        competitor == null && !string.IsNullOrEmpty(busyError), "a second preference writer sees immediate busy while work is held");
                    trace.Check(Task.Run(() => RejectsInvalidOperation(operation.Poll) &&
                        RejectsInvalidOperation(() => operation.TryPublish(() => { }, out _))).GetAwaiter().GetResult(),
                        "worker thread cannot poll or publish the pending owner operation");
                }
                finally { fence.TrySetResult(true); }

                PollOwnerApply(operation);
                trace.Check(operation.State == PreferenceCommit.OwnerApplyState.PublicationRequired && PreferenceWriteLease.IsHeld &&
                    Exactly(paths, changed) && OldCaches(), "durable write retains its lease and remains unpublished until owner acknowledgement");
                SharedAudioSettings.Reload();
                SharedAudioSettings.ClearVerificationCache();
                SharedUnitSettings.Reload();
                DrivingPreferences.ReloadControls();
                var controls = DrivingPreferences.CreateData(originalDriver, 1);
                trace.Check(PreferenceWriteLease.IsReadFenced && OldCaches() && !DrivingPreferences.OnboardingComplete &&
                    !controls.reverseTouchShifting && !controls.onboardingComplete &&
                    RejectsInvalidOperation(() => DrivingPreferences.AddToJson("{}")),
                    "reload and lazy readers preserve applied caches while disk has new preferences; merged legacy read yields the fence");
                int publicationAttempts = 0;
                currentOwner = false;
                trace.Check(!operation.TryPublish(() => publicationAttempts++, out var ownerError) && !string.IsNullOrEmpty(ownerError) &&
                    publicationAttempts == 0 && OldCaches() && PreferenceWriteLease.IsHeld,
                    "selected owner mismatch retains the durable outcome before changing any applied cache");
                currentOwner = true;
                WithVerificationPaths(Path.Combine(root, leaf, "save-other.sqlite3"), paths[1], paths[2], () =>
                {
                    trace.Check(!operation.TryPublish(() => publicationAttempts++, out _) && publicationAttempts == 0 &&
                        OldCaches() && PreferenceWriteLease.IsHeld,
                        "a different save file sharing the settings journal cannot receive the old owner's durable outcome");
                });
                var epoch = RequiredStaticField(typeof(ProfileStore), "selectionEpoch", BindingFlags.Static | BindingFlags.NonPublic);
                long selectedEpoch = ProfileStore.OwnerEpoch;
                try
                {
                    epoch.SetValue(null, selectedEpoch + 2);
                    trace.Check(!operation.TryPublish(() => publicationAttempts++, out _) && publicationAttempts == 0 &&
                        OldCaches() && PreferenceWriteLease.IsHeld,
                        "the original save path reselected at a new epoch cannot publish the old operation");
                }
                finally { epoch.SetValue(null, selectedEpoch); }
                WithVerificationPaths(profilePath, paths[1], Path.Combine(root, leaf, "other-units.json"), () =>
                {
                    trace.Check(!operation.TryPublish(() => publicationAttempts++, out _) && publicationAttempts == 0 &&
                        OldCaches() && PreferenceWriteLease.IsHeld,
                        "publication verifies the preference file locations as well as the selected save");
                });
                trace.Check(!operation.TryPublish(() =>
                {
                    publicationAttempts++;
                    throw new IOException("injected owner reconciliation failure");
                }, out var publishError) && publishError.Contains("injected owner reconciliation failure") &&
                    operation.State == PreferenceCommit.OwnerApplyState.PublicationRequired && PreferenceWriteLease.IsHeld &&
                    Exactly(paths, changed), "owner reconciliation error retains a durable result and the process lease");
                var publishedUnits = SharedUnitSettings.Current;
                trace.Check(operation.TryPublish(() =>
                {
                    trace.Check(RejectsInvalidOperation(() => operation.TryPublish(() => publicationAttempts++, out _)) &&
                        PreferenceWriteLease.IsHeld, "reentrant reconciliation cannot settle or clear the writer lease");
                    publicationAttempts++;
                }, out var settleError) && settleError == null &&
                    operation.State == PreferenceCommit.OwnerApplyState.Succeeded && !PreferenceWriteLease.IsHeld && !PreferenceWriteLease.IsReadFenced &&
                    publicationAttempts == 2 && ReferenceEquals(SharedUnitSettings.Current, publishedUnits) &&
                    publishedUnits.speed == SpeedUnit.MilesPerHour && SharedAudioSettings.MasterVolume == .7f &&
                    DrivingPreferences.ReverseTouchShifting && DrivingPreferences.OnboardingComplete && Exactly(paths, changed),
                    "retry reconciles the same durable result without repeating cache publication or file work");

                if (!Begin(changedDriver, 2, changedUnits, .7f, true, Task.FromException(new IOException("checkpoint failed")),
                    out var failedFence, out beginError)) throw new InvalidOperationException(beginError);
                failedFence.DrainFileWorkForQuit();
                trace.Check(failedFence.State == PreferenceCommit.OwnerApplyState.RecoveryRequired &&
                    failedFence.Error == "checkpoint failed" && PreferenceWriteLease.IsHeld && NoArtifacts(journalPath, paths) &&
                    Exactly(paths, changed), "orderly quit observes the faulted prerequisite as retained recovery without changing files");
                trace.Check(failedFence.TryRecover(out var fenceError) && fenceError == null &&
                    failedFence.State == PreferenceCommit.OwnerApplyState.Failed && !PreferenceWriteLease.IsHeld,
                    "verified recovery settles a failed prerequisite and releases the writer lease");

                var quitFence = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!Begin(changedDriver, 2, changedUnits, .7f, true, quitFence.Task, out var zero, out beginError))
                    throw new InvalidOperationException(beginError);
                Task.Run(() => quitFence.SetResult(true));
                zero.DrainFileWorkForQuit();
                trace.Check(zero.State == PreferenceCommit.OwnerApplyState.PublicationRequired && PreferenceWriteLease.IsHeld &&
                    NoArtifacts(journalPath, paths) && Exactly(paths, changed) && zero.TryPublish(() => { }, out _),
                    "orderly quit can drain a writing command and publish its own exact result");
                zero.DrainFileWorkForQuit();
                trace.Check(zero.State == PreferenceCommit.OwnerApplyState.Succeeded && !PreferenceWriteLease.IsHeld,
                    "orderly quit preserves an already-published preference outcome");
                publishedUnits = SharedUnitSettings.Current;

                if (Application.platform != RuntimePlatform.WindowsEditor) return;
                fence = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!Begin(originalDriver, 1, originalUnits, .2f, false, fence.Task, out var locked, out beginError))
                    throw new InvalidOperationException(beginError);
                using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    fence.SetResult(true);
                    PollOwnerApply(locked);
                    trace.Check(locked.State == PreferenceCommit.OwnerApplyState.RecoveryRequired &&
                        PreferenceWriteLease.IsHeld && File.Exists(journalPath) &&
                        SharedAudioSettings.MasterVolume == .7f && DrivingPreferences.ReverseTouchShifting,
                        "real blocked rollback retains the journal, owner lease and applied settings");
                    trace.Check(!locked.TryRecover(out var error) && !string.IsNullOrEmpty(error) &&
                        PreferenceWriteLease.IsHeld && File.Exists(journalPath), "failed recovery keeps competing preference writers fenced");
                    trace.Check(!PreferenceCommit.Recover(out var competingRecovery) && !string.IsNullOrEmpty(competingRecovery) &&
                        PreferenceWriteLease.IsReadFenced && File.Exists(journalPath) &&
                        SharedAudioSettings.MasterVolume == .7f && DrivingPreferences.OnboardingComplete,
                        "direct recovery leaves the retained journal and applied controls under the active owner's fence");
                }
                string wrongAudio = Path.Combine(root, leaf, "other-audio.json");
                WithVerificationPaths(profilePath, wrongAudio, paths[2], () =>
                {
                    trace.Check(!locked.TryRecover(out _) && PreferenceWriteLease.IsHeld && File.Exists(journalPath) &&
                        !File.Exists(wrongAudio), "recovery cannot restore the original journal into a different settings file");
                });
                trace.Check(locked.TryRecover(out var recoveryError) && recoveryError == null &&
                    locked.State == PreferenceCommit.OwnerApplyState.Failed && !PreferenceWriteLease.IsHeld &&
                    Exactly(paths, changed) && NoArtifacts(journalPath, paths) && ReferenceEquals(SharedUnitSettings.Current, publishedUnits),
                    "retry after releasing the lock restores exact applied files and frees the process lease");

                var interrupted = NewWork(journalPath, paths, original);
                SharedAudioSettings.ClearVerificationCache();
                SharedUnitSettings.Reload();
                using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    trace.Check(interrupted.Execute().RequiresRecovery, "a prior interrupted operation leaves a recoverable journal");
                    trace.Check(Begin(originalDriver, 1, originalUnits, .2f, false, null, out var blocked, out var blockedError) &&
                        !string.IsNullOrEmpty(blockedError) && blocked.State == PreferenceCommit.OwnerApplyState.RecoveryRequired &&
                        PreferenceWriteLease.IsHeld && !blocked.TryRecover(out _),
                        "failed preflight recovery retains an owner operation with no new file work");
                    trace.Check(PreferenceWriteLease.IsReadFenced && SharedAudioSettings.MasterVolume == SharedAudioSettings.DefaultVolume &&
                        SharedAudioSettings.DspMasterVolume == SharedAudioSettings.DefaultVolume &&
                        SharedUnitSettings.Current.speed == originalUnits.speed,
                        "cold readers use transient defaults during a retained journal without loading partial files");
                    locked = blocked;
                }
                trace.Check(locked.TryRecover(out _) && !PreferenceWriteLease.IsHeld && Exactly(paths, changed),
                    "settling retained preflight recovery releases the lease without applying the new draft");
                trace.Check(!PreferenceWriteLease.IsReadFenced && SharedAudioSettings.MasterVolume == .7f &&
                    SharedUnitSettings.Current.speed == SpeedUnit.MilesPerHour && DrivingPreferences.OnboardingComplete,
                    "cold fallback does not cache the defaults after recovery releases the reads");

                fence = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!Begin(changedDriver, 2, changedUnits, .8f, true, fence.Task, out var single, out beginError))
                    throw new InvalidOperationException(beginError);
                using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    fence.SetResult(true);
                    PollOwnerApply(single);
                    trace.Check(single.State == PreferenceCommit.OwnerApplyState.Failed && !PreferenceWriteLease.IsHeld &&
                        !string.IsNullOrEmpty(single.Error) && !File.Exists(journalPath) && Exactly(paths, changed),
                        "settled single-file failure releases the lease and preserves its original files");
                }
                if (!Begin(changedDriver, 2, changedUnits, .8f, true, null, out var retry, out beginError))
                    throw new InvalidOperationException(beginError);
                PollOwnerApply(retry);
                trace.Check(retry.State == PreferenceCommit.OwnerApplyState.PublicationRequired && !File.Exists(journalPath) &&
                    retry.TryPublish(() => { }, out _) && !PreferenceWriteLease.IsHeld && SharedAudioSettings.MasterVolume == .8f,
                    "settled write failure retries with a fresh one-file capture and owner publication");
            }));
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlaying)
                throw new InvalidOperationException("Preference file work checks require an explicit Editor batch invocation outside Play Mode.");
            string folder = RunFolder(ReportFolder());
            var trace = new Trace(Path.Combine(folder, "verification.txt"));
            try
            {
                CheckZeroAndSingles(trace, folder);
                CheckCopiesAndOrderedCommit(trace, folder);
                CheckHeldManagedHandoff(trace, folder);
                CheckInjectedFailures(trace, folder);
                CheckRecoveryAndCleanup(trace, folder);
                CheckLegacyFourEntryRecovery(trace, folder);
                CheckActualWindowsLock(trace, folder);
                CheckAudioEncoding(trace);
                CheckTypedPublication(trace, folder);
                CheckPreparedApplyOwnership(trace, folder);
                CheckDriverValueComparison(trace);
                CheckWriterLease(trace);
                CheckRetainedOwnerApply(trace, folder);
                trace.Note("scope=preference file work, retained owner outcome and direct preference readers/writers; live worker UI remains an activation gate.");
                trace.Write();
                Debug.Log("Preference file work checks passed in " + folder);
            }
            catch (Exception error)
            {
                trace.Note(error.ToString());
                trace.Write(false);
                Debug.LogException(error);
                throw;
            }
        }
    }
}
#endif
