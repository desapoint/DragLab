#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema4CheckpointRoutingChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run schema 4 checkpoint checks in a batch Editor outside Play Mode.");
            string run = Argument(args, "--draglab-s07-checkpoint-route-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Choose an isolated schema 4 checkpoint test run name.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07AUX", run, "checkpoint"));
            if (Directory.Exists(root)) throw new IOException("Choose a fresh checkpoint test output directory.");
            Directory.CreateDirectory(root);
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int checks = 0;
            void Check(bool passed, string name)
            {
                if (!passed) throw new InvalidDataException(name);
                checks++;
                report.AppendLine("PASS " + name);
            }

            string save = Path.Combine(root, "race.sqlite3");
            try
            {
                string source = Path.GetFullPath(Argument(args, "--draglab-s07-checkpoint-route-source"));
                using (var db = new SqliteNative(source, true)) db.Backup(save);
                var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));
                string ddl = File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,
                    "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);
                var initial = SqliteStateStore.InstallSchema4(save, ddl, catalog);
                var entered = initial.LoadedProfile;
                var selected = entered.SelectedCar;
                var build = MechanicsOwnership.Resolve(entered, selected, catalog);
                var car = new CarSimulation(build.spec, build.tune, entered.driving, entered.parts);
                car.SetFluids(selected.fluids);
                car.SetMassInputs(75, 0, 1.5, .45, selected.fuel.litres);
                string race = MechanicsOwnership.NewId("schema4-race");
                MechanicsTransactions.ApplyCheckpoint(entered, RunPersistence.Capture(race, selected.instanceId, 0, car));
                entered.revision++;
                CommitProfile(save, entered);
                var enteredCommit = entered.storageCommit;
                Check(SqliteStateStore.ReadSchema4(save, catalog).Commit == enteredCommit,
                    "ordinary schema 4 bridge persists the open race entry");

                var checkpoint = RunPersistence.Capture(race, selected.instanceId, 120, car);
                checkpoint.fuel.litres -= .05;
                checkpoint.fuel.cumulativeUsedLitres += .05;
                checkpoint.components[0].condition.health *= .9f;
                double fuel = checkpoint.fuel.litres;
                var wear = checkpoint.components[0].condition.health;
                string part = checkpoint.components[0].instanceId;
                Check(RaceCheckpointStore.TryQueue(save, entered, checkpoint, out string queueError),
                    "race checkpoint queues against the committed schema 4 owner / " + queueError);
                checkpoint.fuel.litres = 0;
                RaceCheckpointStore.Drain();
                Check(RaceCheckpointStore.Error == null && SqliteStateStore.Checkpoints(save).Length == 1 &&
                    !File.Exists(RaceCheckpointStore.JournalPath(save)),
                    "worker stores a detached checkpoint inside SQLite / " + RaceCheckpointStore.Error);

                var state = SqliteStateStore.ReadSchema4(save, catalog);
                var recovered = state.LoadedProfile;
                Check(state.Commit == enteredCommit && recovered.cash == entered.cash &&
                    RaceCheckpointStore.Merge(save, recovered, true, out _),
                    "schema 4 reopen merges the checkpoint without advancing the durable owner");
                Check(Math.Abs(recovered.SelectedCar.fuel.litres - fuel) < 1e-9 &&
                    recovered.parts.Single(value => value.instanceId == part).condition.health == wear,
                    "interrupted run preserves the captured fuel and wear");
                Check(RunPersistence.RecoverInterrupted(recovered) && recovered.cash == entered.cash,
                    "interrupted schema 4 race can settle resources without awarding cash");
                CommitProfile(save, recovered);
                RaceCheckpointStore.Retire(save, false);
                Check(SqliteStateStore.Checkpoints(save).Length == 0 &&
                    SqliteStateStore.ReadSchema4(save, catalog).Commit == enteredCommit + 1,
                    "the full schema 4 transaction retires its superseded checkpoint");

                var delayed = RunPersistence.Capture(race, selected.instanceId, 180, car);
                Check(RaceCheckpointStore.TryQueue(save, entered, delayed, out queueError),
                    "a delayed checkpoint is handed to the worker with the old durable commit / " + queueError);
                RaceCheckpointStore.Drain();
                Check(RaceCheckpointStore.Error?.Contains("earlier committed owner", StringComparison.Ordinal) == true &&
                    SqliteStateStore.Checkpoints(save).Length == 0 &&
                    SqliteStateStore.ReadSchema4(save, catalog).Commit == enteredCommit + 1,
                    "the writer rejects old commit and revision under the SQLite lock");
                Check(Reject<InvalidDataException>(() => SqliteStateStore.WriteCheckpoint(save, "wrong-ledger", "{}",
                    recovered.storageCommit, entered.revision)) &&
                    Reject<InvalidDataException>(() => SqliteStateStore.WriteCheckpoint(save, "wrong-commit", "{}",
                        enteredCommit, recovered.revision)) && SqliteStateStore.Checkpoints(save).Length == 0,
                    "both owner clocks must independently match before journal mutation");

                SqliteStateStore.WriteCheckpoint(save, "retire-probe", "{\"tick\":1}");
                string reset = save + ".reset-intent";
                string intent = (initial.Generation + 1).ToString(CultureInfo.InvariantCulture) + "|" +
                    recovered.storageCommit.ToString(CultureInfo.InvariantCulture);
                using (var file = new FileStream(reset, FileMode.CreateNew))
                using (var text = new StreamWriter(file, Utf8)) text.Write(intent);
                try
                {
                    Check(Reject<InvalidDataException>(() => SqliteStateStore.WriteCheckpoint(save, "old-reset", "{}")) &&
                        Reject<InvalidDataException>(() => SqliteStateStore.Checkpoints(save)) &&
                        Reject<InvalidDataException>(() => SqliteStateStore.ClearCheckpoints(save)) &&
                        File.ReadAllText(reset, Utf8) == intent,
                        "a newer reset fences checkpoint read, write and retirement while preserving its marker");
                }
                finally { File.Delete(reset); }
                Check(SqliteStateStore.Checkpoints(save).SequenceEqual(new[] { "{\"tick\":1}" }),
                    "reset fencing preserves the previously persisted journal");
                SqliteStateStore.ClearCheckpoints(save);
                Check(SqliteStateStore.Checkpoints(save).Length == 0, "explicit schema 4 checkpoint retirement succeeds");

                string missing = Path.Combine(root, "missing.sqlite3");
                Check(Reject<InvalidDataException>(() => SqliteStateStore.WriteCheckpoint(missing, "missing", "{}")) &&
                    SqliteStateStore.Checkpoints(missing).Length == 0 && !File.Exists(missing),
                    "auxiliary checkpoint routing cannot create a missing save");
                string future = Path.Combine(root, "future.sqlite3");
                using (var db = new SqliteNative(save, true)) db.Backup(future);
                using (var db = new SqliteNative(future)) db.Exec("PRAGMA user_version=5");
                byte[] before = File.ReadAllBytes(future);
                Check(Reject<NotSupportedException>(() => SqliteStateStore.WriteCheckpoint(future, "future", "{}")) &&
                    Reject<NotSupportedException>(() => SqliteStateStore.Checkpoints(future)) &&
                    Reject<NotSupportedException>(() => SqliteStateStore.ClearCheckpoints(future)) &&
                    File.ReadAllBytes(future).SequenceEqual(before),
                    "unsupported schema refuses all checkpoint operations and preserves the file");

                string marker = "S07 schema4 checkpoint routing RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 schema4 checkpoint routing RESULT FAIL").AppendLine(error.ToString());
                throw;
            }
            finally
            {
                RaceCheckpointStore.Retire(save, false);
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "checkpoint-routing-checks.txt"), report.ToString(), Utf8);
            }
        }

        static void CommitProfile(string save, PlayerProfile owner)
        {
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(owner, Application.version);
            SqliteStateStore.WriteSchema4Legacy(save, snapshot);
            owner.storageCommit = snapshot.committed;
        }

        static bool Reject<T>(Action call) where T : Exception
        {
            try { call(); return false; }
            catch (T) { return true; }
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name + ".");
            return args[index + 1];
        }
    }
}
#endif
