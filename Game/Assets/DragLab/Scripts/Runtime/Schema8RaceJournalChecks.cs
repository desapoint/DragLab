#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema8RaceJournalChecks
    {

        [Serializable] sealed class PredecessorRow
        {
            public int version = 1;
            public long baseRevision;
            public RunCheckpoint checkpoint;
        }

        public static void RunStandalone() => RunIsolated("race", "RACE_JOURNAL", Verify);

        public static void RunFinishStandalone() => RunIsolated("finish", "RACE_FINISH", Schema8RaceFinishChecks.Verify);

        static void RunIsolated(string name, string title, Action<string, Action<bool, string>> scenario)
        {
            string flag = "--draglab-s10c-" + name + "-run";
            var arguments = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(arguments, flag);
            string run = at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !System.Text.RegularExpressions.Regex.IsMatch(run, @"\Aschema8-" + name + @"-[a-z0-9-]{1,42}\z"))
                throw new ArgumentException("Use the batch Editor with " + flag + " schema8-" + name + "-<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a fresh race journal fixture path.");
            Directory.CreateDirectory(root);

            int count = 0;
            var report = new StringBuilder("S10C_SCHEMA8_" + title + "\n");
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                count++;
                report.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                scenario(Path.Combine(root, "race.sqlite3"), Check);
                report.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + count).AppendLine(error.ToString());
                throw;
            }
            finally
            {
                RaceCheckpointStore.Retire(Path.Combine(root, "race.sqlite3"), false);
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), report.ToString(), new UTF8Encoding(false, true));
            }
        }

        static void Verify(string path, Action<bool, string> check)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out var selected, 20261217u);
            var catalog = profile.catalog;
            var build = MechanicsOwnership.Resolve(profile, profile.SelectedCar, catalog);
            var simulation = new CarSimulation(build.spec, build.tune, profile.driving, profile.parts);
            simulation.SetFluids(profile.SelectedCar.fluids);
            simulation.SetMassInputs(75, 0, 1.5, .45, profile.SelectedCar.fuel.litres);
            const string run = "s10c-open-race";
            MechanicsTransactions.ApplyCheckpoint(profile, RunPersistence.Capture(run, selected, 0, simulation));
            profile.revision++;
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(profile, Application.version,
                null, SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
            var old = SqliteStateStore.ReadSelectedSchema7(path, catalog).LoadedProfile;
            old.catalog = catalog;
            RunCheckpoint Capture(int tick, double used)
            {
                var cp = RunPersistence.Capture(run, selected, tick, simulation);
                cp.fuel.litres -= used;
                cp.fuel.cumulativeUsedLitres += used;
                cp.fuel.flowLitresPerSecond = .00123456789123;
                cp.fluids.oilLitres -= used * .02;
                cp.fluids.oilConsumedLitres += used * .02;
                cp.fluids.coolantLitres -= used * .01;
                cp.fluids.coolantLostLitres += used * .01;
                var tire = cp.components.Single(p => p.slot == "Tires").condition.tires[1];
                tire.distanceM += used * 123.432101234567;
                tire.slipEnergyJ += used * 997;
                tire.health *= (float)(1 - used);
                cp.components.Single(p => p.slot == "OilFilter").condition.health *= (float)(1 - used);
                return cp;
            }
            void Queue(PlayerProfile owner, RunCheckpoint snapshot, string injected = null)
            {
                if (injected != null) SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "race-journal:" + injected) throw new IOException(injected);
                };
                try
                {
                    if (!RaceCheckpointStore.TryQueue(path, owner, snapshot, out string error)) throw new InvalidDataException(error);
                    snapshot.fuel.litres = 0;
                    snapshot.components.Clear();
                    RaceCheckpointStore.Drain();
                }
                finally { SqliteStateStore.FailureInjection = null; }
            }
            SqliteStateLoadResult Load()
            {
                var loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
                loaded.LoadedProfile.catalog = catalog;
                return loaded;
            }
            string Payload() => SqliteStateStore.Checkpoints(path).Single();
            void Reject(Action operation, string label)
            {
                bool rejected = false;
                try { operation(); }
                catch (InvalidDataException) { rejected = true; }
                check(rejected, label);
            }
            void Compare(PlayerProfile owner, RunCheckpoint expected, string label)
            {
                var car = owner.SelectedCar;
                bool exact = TypedFluidStateRecord.FromFluidState("car", selected, expected.fluids).AsStateRecord().HashHex()
                    == TypedFluidStateRecord.FromFluidState("car", selected, car.fluids).AsStateRecord().HashHex();
                foreach (var item in expected.components)
                {
                    var saved = owner.parts.Single(p => p.instanceId == item.instanceId);
                    exact &= TypedPartRecord.CaptureCondition(item.instanceId, item.condition).HashHex() ==
                        TypedPartRecord.CaptureCondition(saved.instanceId, saved.condition).HashHex();
                    exact &= TypedPartRecord.CaptureMembers(item).Select(row => row.HashHex())
                        .SequenceEqual(TypedPartRecord.CaptureMembers(saved).Select(row => row.HashHex()));
                }
                check(exact && owner.cash == old.cash && owner.reputation == old.reputation && car.instanceId == selected &&
                    owner.runCheckpoints.Single(c => c.runId == run).tick == expected.tick &&
                    car.fuel.litres == expected.fuel.litres && car.fuel.cumulativeUsedLitres == expected.fuel.cumulativeUsedLitres &&
                    car.fuel.flowLitresPerSecond == expected.fuel.flowLitresPerSecond, label);
            }

            Queue(old, Capture(120, .05));
            check(RaceCheckpointStore.Error == null && TypedRaceJournal.IsTyped(Payload()),
                "A real schema 7 worker queues a typed snapshot / " + RaceCheckpointStore.Error);
            string initial = Payload();
            var original = SqliteStateStore.ReadSelectedSchema7(path, catalog).LoadedProfile;
            original.catalog = catalog;
            check(RaceCheckpointStore.Merge(path, original, true, out string warning), "Original slot merges / " + warning);
            Compare(original, Capture(120, .05), "All original member, condition and resource bits survive detached capture");
            RaceCheckpointStore.Retire(path, false);
            string priorPath = Path.Combine(Path.GetDirectoryName(path), "predecessor.sqlite3");
            using (var db = new SqliteNative(path, true)) db.Backup(priorPath);
            string prior = JsonUtility.ToJson(new PredecessorRow { baseRevision = old.revision, checkpoint = Capture(120, .05) });
            void ReplacePayload(string target, string payload)
            {
                using var db = new SqliteNative(target, create: false);
                using var update = db.Prepare("UPDATE pending_checkpoints SET payload=? WHERE run_id=?");
                update.Execute(payload, run);
            }
            string selectedPath = Path.Combine(Path.GetDirectoryName(path), "interrupted" + ProfileStore.CurrentSaveSuffix);
            using (var db = new SqliteNative(path, true)) db.Backup(selectedPath);
            File.Copy(path + SqliteStateStore.SelectedSchema7AuthoritySuffix, selectedPath + SqliteStateStore.SelectedSchema7AuthoritySuffix);
            string savedPath = ProfileStore.VerificationPath;
            string savedSlot = ProfileStore.SelectedSlot;
            try
            {
                ProfileStore.VerificationPath = selectedPath;
                ProfileStore.UseSlot("journal-test");
                string corrupt = initial.Substring(0, 30) + (initial[30] == 'A' ? "B" : "A") + initial.Substring(31);
                ReplacePayload(selectedPath, corrupt);
                var readOnly = ProfileStore.Load(true);
                check(!ProfileStore.ResetRequired && readOnly.cash == old.cash && readOnly.storageCommit == old.storageCommit &&
                    readOnly.SelectedCar?.instanceId == selected && readOnly.runCheckpoints.Any(c => c.runId == run && !c.settled && c.tick == 0) &&
                    ProfileStore.Status.Contains("checkpoint unreadable") && !ProfileStore.TryGetCommandOwner(readOnly, out _),
                    "Selected startup keeps the garage readable without closing the damaged open run or granting writer ownership");
                check(!ProfileStore.TrySave(readOnly) && SqliteStateStore.Checkpoints(selectedPath).Single() == corrupt,
                    "An attempted full save cannot erase a damaged pending checkpoint");
                ReplacePayload(selectedPath, initial);
                var restored = ProfileStore.Load(true);
                SqliteStateStore.DrainBackups();
                check(!ProfileStore.ResetRequired && restored.storageCommit == old.storageCommit + 1 &&
                    restored.runCheckpoints.Single(c => c.runId == run).settled && !SqliteStateStore.Checkpoints(selectedPath).Any(),
                    "Verified selected startup retires a repaired checkpoint together with shutdown wear");
                Compare(restored, Capture(120, .05), "Selected schema 7 recovery preserves exact individual wear and fuel");
            }
            finally
            {
                ProfileStore.VerificationPath = savedPath;
                ProfileStore.UseSlot(savedSlot);
            }
            ReplacePayload(priorPath, prior);
            SqliteStateStore.InstallSelectedSchema8(priorPath, catalog);
            var previous = SqliteStateStore.ReadSelectedSchema8Primary(priorPath, catalog).LoadedProfile;
            previous.catalog = catalog;
            check(SqliteStateStore.Checkpoints(priorPath).Single() == prior &&
                RaceCheckpointStore.Merge(priorPath, previous, true, out warning) && previous.runCheckpoints.Single(c => c.runId == run).tick == 120,
                "The existing schema 7 journal survives handoff and remains readable");
            var next = Capture(180, .07);
            var originalWitness = new CheckoutCarCoreWitness(old.SelectedCar);
            void Advance() => SqliteStateStore.WriteRaceCheckpoint(priorPath, next, originalWitness, old.storageCommit, old.revision);
            ReplacePayload(priorPath, JsonUtility.ToJson(new PredecessorRow { baseRevision = old.revision + 1, checkpoint = Capture(120, .05) }));
            Reject(Advance, "A predecessor row from a different ledger revision cannot be overwritten");
            ReplacePayload(priorPath, prior);
            Advance();
            string advanced = SqliteStateStore.Checkpoints(priorPath).Single();
            check(TypedRaceJournal.IsTyped(advanced) && TypedRaceJournal.Decode(advanced, run, old.storageCommit, out _).tick == 180,
                "The first newer tick advances an existing predecessor journal into typed storage");
            var verbose = Capture(180, .07);
            verbose.components[0].condition.lastService = new string('é', 34000);
            string verbosePayload = TypedRaceJournal.Encode(verbose, old.storageCommit, old.revision);
            check(TypedRaceJournal.Decode(verbosePayload, run, old.storageCommit, out _).components[0].condition.lastService ==
                verbose.components[0].condition.lastService, "Long UTF-8 service history round trips within the frame size limit");

            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            var state = Load();
            var entered = state.LoadedProfile;
            check(Payload() == initial && entered.storageCommit == old.storageCommit && entered.revision == old.revision,
                "Handoff keeps the journal and its owner clocks unchanged");
            var migrated = Load().LoadedProfile;
            check(RaceCheckpointStore.Merge(path, migrated, true, out warning), "Schema 8 primary merges its own journal / " + warning);
            Compare(migrated, Capture(120, .05), "Migrated checkpoint retains individual tire slip and wear");
            Reject(() => SqliteStateStore.ClearCheckpoints(path), "A standalone clear cannot discard unmerged schema 8 wear");
            Queue(entered, Capture(100, .03));
            check(RaceCheckpointStore.Error?.Contains("tick must advance") == true && Payload() == initial,
                "Restarting the queue cannot rewind the durable tick");
            RaceCheckpointStore.Retire(path, false);
            Queue(entered, Capture(130, .01));
            check(RaceCheckpointStore.Error?.Contains("rewind") == true && Payload() == initial,
                "Later ticks cannot heal the persisted resources");
            RaceCheckpointStore.Retire(path, false);
            Queue(entered, Capture(180, .07), "before-commit");
            check(RaceCheckpointStore.Error?.Contains("before-commit") == true && Payload() == initial,
                "Journal failure before commit preserves earlier wear / " + RaceCheckpointStore.Error);
            Queue(entered, Capture(240, .1), "after-commit");
            check(RaceCheckpointStore.Error?.Contains("after-commit") == true && Payload() != initial,
                "Lost journal acknowledgement leaves the newer snapshot / " + RaceCheckpointStore.Error);
            RaceCheckpointStore.Retire(path, false);
            string latest = Payload();
            var witness = new CheckoutCarCoreWitness(entered.SelectedCar);
            Reject(() => SqliteStateStore.WriteRaceCheckpoint(path, Capture(300, .13), witness, state.Commit - 1, entered.revision),
                "Commit and revision are independently fenced, old commit");
            Reject(() => SqliteStateStore.WriteRaceCheckpoint(path, Capture(300, .13), witness, state.Commit, entered.revision - 1),
                "Commit and revision are independently fenced, old revision");
            var absent = Capture(300, .13);
            absent.runId = "never-entered";
            Reject(() => SqliteStateStore.WriteRaceCheckpoint(path, absent, witness, state.Commit, entered.revision),
                "Unknown run cannot overwrite the durable journal");
            Reject(() => TypedRaceJournal.Decode(latest, "wrong-key", state.Commit, out _), "Run and database key must agree");
            Reject(() => TypedRaceJournal.Decode(latest, run, state.Commit + 1, out _), "Snapshot binds the durable commit");
            string damaged = latest.Substring(0, 30) + (latest[30] == 'A' ? "B" : "A") + latest.Substring(31);
            Reject(() => TypedRaceJournal.Decode(damaged, run, state.Commit, out _), "Checksum rejects a changed snapshot");
            ReplacePayload(path, damaged);
            Reject(() => RaceCheckpointStore.Merge(path, entered, false, out _), "A damaged checkpoint blocks full-save retirement");
            check(!RaceCheckpointStore.Merge(path, entered, true, out warning) && warning != null &&
                entered.cash == old.cash && entered.runCheckpoints.Single(c => c.runId == run).tick == 0,
                "A damaged checkpoint leaves the last validated owner readable with a recovery warning");
            check(Payload() == damaged, "Corruption leaves the original bytes available for recovery");
            ReplacePayload(path, latest);
            var stale = Load().LoadedProfile.SelectedCar;
            stale.fuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(stale.fuel.litres) - 1);
            Reject(() => SqliteStateStore.WriteRaceCheckpoint(path, Capture(300, .13), new CheckoutCarCoreWitness(stale),
                state.Commit, entered.revision), "A changed car fuel witness rejects the queued checkpoint");
            string reset = path + ".reset-intent";
            string intent = (state.Generation + 1).ToString(CultureInfo.InvariantCulture) + "|" + state.Commit.ToString(CultureInfo.InvariantCulture);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "race-journal:before-commit") File.WriteAllText(reset, intent, new UTF8Encoding(false));
            };
            try
            {
                Reject(() => SqliteStateStore.WriteRaceCheckpoint(path, Capture(300, .13), witness, state.Commit, entered.revision),
                    "A reset started during the write rolls back the later tick");
                Reject(() => SqliteStateStore.Checkpoints(path), "Reset intent fences pending reads");
                check(File.ReadAllText(reset, Encoding.UTF8) == intent, "The checkpoint preserves a competing reset intent");
            }
            finally { SqliteStateStore.FailureInjection = null; File.Delete(reset); }
            check(Payload() == latest, "The previous durable tick survives the reset race");
            var recovered = Load().LoadedProfile;
            check(RaceCheckpointStore.Merge(path, recovered, true, out warning) &&
                !RaceCheckpointStore.Merge(path, recovered, true, out _), "The later snapshot applies exactly once / " + warning);
            Compare(recovered, Capture(240, .1), "Independent tire and fluid losses survive a lost acknowledgement");
            check(RunPersistence.RecoverInterrupted(recovered) && !RunPersistence.RecoverInterrupted(recovered) &&
                recovered.cash == old.cash, "Interrupted race closes once without rewards");
            void Commit() => SqliteStateStore.WriteSchema4Legacy(path, SqliteStateStore.CaptureSchema4Legacy(
                recovered, Application.version, null, SqliteStateStore.SelectedSchema8Version));
            bool failed = false;
            SqliteStateStore.FailureInjection = stage => { if (stage == "before-commit") throw new IOException("ledger interrupted"); };
            try { Commit(); }
            catch (IOException error) when (error.Message == "ledger interrupted") { failed = true; }
            finally { SqliteStateStore.FailureInjection = null; }
            check(failed && Payload() == latest && Load().Commit == state.Commit,
                "Resource retirement rolls back with the failed full-ledger boundary");
            Commit();
            SqliteStateStore.DrainBackups();
            var final = Load();
            var backup = SqliteStateStore.ReadSelectedSchema8(path + ".bak", catalog);
            check(SqliteStateStore.Checkpoints(path).Length == 0 && final.Commit == state.Commit + 1 &&
                final.Commit == backup.Commit && final.LoadedProfile.runCheckpoints.Single(c => c.runId == run).settled,
                "Recovery commits and retires the checkpoint in one transaction");
            Compare(final.LoadedProfile, Capture(240, .1), "Primary retains exact interrupted wear and fuel");
            Compare(backup.LoadedProfile, Capture(240, .1), "Backup retains exact interrupted wear and fuel");
            Queue(entered, Capture(360, .16));
            check(RaceCheckpointStore.Error?.Contains("earlier committed owner") == true && SqliteStateStore.Checkpoints(path).Length == 0,
                "Delayed worker cannot recreate the retired journal");
            Reject(() => SqliteStateStore.WriteRaceCheckpoint(path, Capture(360, .16), witness, final.Commit, recovered.revision),
                "An already closed entry rejects another snapshot");
        }
    }
}
#endif
