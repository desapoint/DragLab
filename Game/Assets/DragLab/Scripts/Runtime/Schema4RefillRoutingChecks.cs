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
    /// <summary>Routes real durable fluid refills through installed schema 4 saves.</summary>
    public static class Schema4RefillRoutingChecks
    {
        const string FixtureName = "1cars-0spares";
        const long QuoteSpan = TimeSpan.TicksPerMinute * 5;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly OperatingPolicy Policy = new OperatingPolicy { oilPerLitre = 6.125, coolantPerLitre = 3.875, quoteSeconds = 300 };
        static int count;
        static StringBuilder report;

        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException("S07 schema4 refill routing check failed: " + label);
            count++;
            report.AppendLine("PASS " + label);
        }

        static string Arg(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing argument " + name);
            return args[index + 1];
        }

        static MechanicalCatalog Catalog()
            => new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));

        static void CopyDatabase(string source, string target)
        {
            if (File.Exists(target) || File.Exists(target + "-wal") || File.Exists(target + "-shm") || File.Exists(target + "-journal"))
                throw new IOException("Isolated refill target already exists: " + target);
            using (var db = new SqliteNative(source, true)) db.Backup(target);
        }

        internal static TypedFluidRefillCommand Command(string path, string slot, long generation,
            PlayerProfile profile, long contentRevision, string physicsIdentity, string operation, long now)
        {
            var binding = new TypedSaveSlotBinding(path, slot, generation);
            var request = new FluidRefillRequest(new StateCommandIdentity(slot, generation, operation),
                new StateCommandVersionFence(profile.revision, profile.storageCommit, contentRevision),
                profile.SelectedCar.instanceId, .375, .25, now, checked(now + QuoteSpan));
            var plan = FluidRefillPlanner.Plan(FluidRefillPlanner.Capture(profile, Policy, request, now));
            if (!plan.Committable) throw new InvalidOperationException("Fixture did not produce a paid refill plan: " + plan.Error);
            return TypedFluidRefillCommand.Create(binding, plan, physicsIdentity, now);
        }

        static string TableDigest(string path)
        {
            using (var db = new SqliteNative(path, true))
            {
                var text = new StringBuilder();
                foreach (string table in db.Query("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name").Select(row => row[0]))
                {
                    text.Append('[').Append(table).Append(']');
                    foreach (var row in db.QueryValues("SELECT * FROM \"" + table + "\" ORDER BY 1", 16 * 1024 * 1024))
                        text.Append(string.Join("\u001f", row.Select(ValueText))).Append('\n');
                }
                return text.ToString();
            }
        }

        static string ValueText(object value)
        {
            if (value == null) return "N";
            if (value is byte[] bytes) return "B" + Convert.ToBase64String(bytes);
            if (value is long number) return "I" + number.ToString(CultureInfo.InvariantCulture);
            return "T" + Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static string CheckoutEvidence(string path)
        {
            using (var db = new SqliteNative(path, true))
            {
                string Rows(string table)
                {
                    var builder = new StringBuilder();
                    foreach (var row in db.QueryValues("SELECT * FROM " + table + " ORDER BY save_slot,reset_generation,operation_id", 1024 * 1024))
                        builder.Append(string.Join("\u001f", row.Select(ValueText))).Append('\n');
                    return builder.ToString();
                }
                return Rows("cart_checkout_intents") + "--results--\n" + Rows("cart_checkout_results");
            }
        }

        static long MetaLong(SqliteNative db, string name)
            => long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name=?", name), CultureInfo.InvariantCulture);

        static void Exercise(string path, MechanicalCatalog catalog, bool requireCheckoutEvidence, bool checkoutAfterRefill)
        {
            string checkoutBefore = CheckoutEvidence(path);
            if (requireCheckoutEvidence && string.IsNullOrWhiteSpace(checkoutBefore.Replace("--results--\n", string.Empty)))
                throw new InvalidDataException("Pinned paid schema 4 source contains no checkout receipt evidence.");
            var initial = SqliteStateStore.ReadSchema4(path, catalog);
            var profile = initial.LoadedProfile;
            profile.catalog = catalog;
            long generation;
            using (var db = new SqliteNative(path, true)) generation = MetaLong(db, "reset_generation");
            var binding = new TypedSaveSlotBinding(path, "slot-1", generation);
            long now = Math.Max(DateTime.UtcNow.Ticks, checked(profile.lastEconomyUtcTicks + 2));
            var command = Command(path, "slot-1", generation, profile, initial.OwnerReceipt.ContentRevision, initial.OwnerReceipt.PhysicsIdentity,
                "s07-schema4-refill-route", now);

            using (var db = new SqliteNative(path))
                db.Exec("INSERT INTO pending_checkpoints(run_id,payload) VALUES('s07-refill-pending','{\"run\":\"pending\"}')");
            string pendingBefore = TableDigest(path);
            var pending = SqliteStateStore.CommitFluidRefill(binding, command, now);
            Check(pending.Status == TypedFluidRefillStatus.Rejected && TableDigest(path) == pendingBefore,
                "pending race checkpoint rejects refill without changing any schema 4 table");
            using (var db = new SqliteNative(path)) db.Exec("DELETE FROM pending_checkpoints WHERE run_id='s07-refill-pending'");

            string beforeFailure = TableDigest(path);
            bool injected = false;
            TypedFluidRefillOutcome failed;
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "fluid-refill:before-commit") { injected = true; throw new IOException("S07 route rollback injection"); }
            };
            try { failed = SqliteStateStore.CommitFluidRefill(binding, command, now); }
            finally { SqliteStateStore.FailureInjection = null; }
            Check(injected && failed.Status == TypedFluidRefillStatus.Rejected && TableDigest(path) == beforeFailure,
                "injected schema 4 pre-commit failure rolls back cash, fluids, clocks, receipts, and aggregate");

            var committed = SqliteStateStore.CommitFluidRefill(binding, command, now);
            Check(committed.Status == TypedFluidRefillStatus.Committed && committed.Result != null,
                "real typed refill commits through schema 4 routing");
            var replay = SqliteStateStore.CommitFluidRefill(binding, command, now);
            var reconciled = SqliteStateStore.ReconcileFluidRefill(binding, command);
            Check(replay.Status == TypedFluidRefillStatus.Replayed && reconciled.Status == TypedFluidRefillStatus.Replayed,
                "ordinary receipt replay and explicit reconciliation return the durable schema 4 result");
            Check(committed.Result.Cost == command.Plan.Cost && committed.Result.CashAfter == command.Plan.CashAfter &&
                BitConverter.DoubleToInt64Bits(committed.Result.OilAfter) == BitConverter.DoubleToInt64Bits(command.Plan.AfterFluids.OilLitres) &&
                BitConverter.DoubleToInt64Bits(committed.Result.CoolantAfter) == BitConverter.DoubleToInt64Bits(command.Plan.AfterFluids.CoolantLitres) &&
                committed.Result.AcceptedTick == now && committed.Result.BusinessReceiptUtcTicks == now &&
                committed.Result.CommittedLedgerRevision == profile.revision + 1 && committed.Result.CommittedStorageCommit == profile.storageCommit + 1,
                "committed cash, oil, coolant, receipt time, ledger revision, and storage clock match the exact plan");
            Check(replay.Result.Cost == committed.Result.Cost && replay.Result.CashAfter == committed.Result.CashAfter &&
                replay.Result.CommittedStorageCommit == committed.Result.CommittedStorageCommit &&
                reconciled.Result.OperationId == committed.Result.OperationId,
                "replay and reconciliation preserve original durable command identity and clocks");

            SqliteStateStore.DrainBackups();
            using (var db = new SqliteNative(path, true))
            {
                Check(db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0 &&
                    db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE operation_id='s07-schema4-refill-route'") == "1" &&
                    db.Scalar("SELECT COUNT(*) FROM fluid_refill_results WHERE operation_id='s07-schema4-refill-route'") == "1" &&
                    MetaLong(db, "commit_id") == profile.storageCommit + 1 && MetaLong(db, "ledger_revision") == profile.revision + 1,
                    "schema 4 tables contain one durable effect and pass integrity and foreign-key checks");
            }
            var reopened = SqliteStateStore.ReadSchema4(path, catalog);
            Check(reopened.Commit == committed.Result.CommittedStorageCommit &&
                reopened.LoadedProfile.cash == committed.Result.CashAfter &&
                BitConverter.DoubleToInt64Bits(reopened.LoadedProfile.SelectedCar.fluids.oilLitres) == BitConverter.DoubleToInt64Bits(committed.Result.OilAfter) &&
                BitConverter.DoubleToInt64Bits(reopened.LoadedProfile.SelectedCar.fluids.coolantLitres) == BitConverter.DoubleToInt64Bits(committed.Result.CoolantAfter) &&
                reopened.LoadedProfile.revision == committed.Result.CommittedLedgerRevision &&
                reopened.LoadedProfile.lastEconomyUtcTicks == now,
                "full strict schema 4 reopen materializes exact refill cash, both fluids, and clocks");
            Check(File.Exists(path + ".bak") && SqliteStateStore.ReadSchema4(path + ".bak", catalog).Commit == reopened.Commit,
                "scheduled schema 4 backup strictly reopens at the committed refill clock");
            Check(CheckoutEvidence(path) == checkoutBefore && CheckoutEvidence(path + ".bak") == checkoutBefore,
                "every pre-existing checkout intent and result remains byte-exact in primary and scheduled backup after strict reopen");
            if (checkoutAfterRefill)
            {
                var next = CheckoutCommandAssemblyChecks.Assemble(reopened, binding,
                    reopened.LoadedProfile.inventory.cart.lines.Single().Copy(), "s07-refill-then-checkout", out _);
                var paid = SqliteStateStore.CommitCheckout(binding, next, () => next.Intent.AcceptedTick);
                Check(paid.Status == TypedCheckoutCommitStatus.Committed && paid.Result != null,
                    "real checkout commits after the schema 4 refill on the migrated fixture");
                SqliteStateStore.DrainBackups();
                var refillReplay = SqliteStateStore.ReconcileFluidRefill(binding, command);
                var afterBoth = SqliteStateStore.ReadSchema4(path, catalog);
                string checkoutAfter = CheckoutEvidence(path);
                Check(refillReplay.Status == TypedFluidRefillStatus.Replayed && afterBoth.LoadedProfile.cash == paid.Result.CashAfter &&
                    checkoutAfter.Contains("s07-refill-then-checkout"),
                    "later checkout leaves the exact refill receipt reconcilable and its checkout result durable");
                var verifiedAgain = SqliteStateStore.ReadSchema4(path, catalog);
                Check(afterBoth.Commit == verifiedAgain.Commit && CheckoutEvidence(path) == checkoutAfter &&
                    SqliteStateStore.ReadSchema4(path + ".bak", catalog).Commit == verifiedAgain.Commit,
                    "strict schema 4 reopen and scheduled backup retain both refill-then-checkout commands");
            }
        }

        static void SeedRefillHeadroom(string path, MechanicalCatalog catalog)
        {
            var state = SqliteStateStore.ReadSchema4(path, catalog);
            state.LoadedProfile.catalog = catalog;
            state.LoadedProfile.SelectedCar.fluids.oilLitres = .5;
            state.LoadedProfile.SelectedCar.fluids.coolantLitres = .5;
            SqliteStateStore.WriteSchema4Legacy(path,
                SqliteStateStore.CaptureSchema4Legacy(state.LoadedProfile, Application.version));
            SqliteStateStore.DrainBackups();
            var reopened = SqliteStateStore.ReadSchema4(path, catalog);
            Check(reopened.LoadedProfile.SelectedCar.fluids.oilLitres == .5 &&
                reopened.LoadedProfile.SelectedCar.fluids.coolantLitres == .5,
                "isolated schema 4 owner receives refill headroom through the established bridge");
        }

        static void ExercisePaidFixture(string source, string root, MechanicalCatalog catalog)
        {
            string path = Path.Combine(root, "paid-schema4-refill.sqlite3");
            CopyDatabase(source, path);
            SeedRefillHeadroom(path, catalog);
            Exercise(path, catalog, requireCheckoutEvidence: true, checkoutAfterRefill: false);
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !Environment.GetCommandLineArgs().Contains("-batchmode"))
                throw new InvalidOperationException("Run S07 schema4 refill routing checks in an isolated batch Editor outside play mode.");
            var args = Environment.GetCommandLineArgs();
            string run = Arg(args, "--draglab-s07-refill-route-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length == "diagnostic-".Length ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-refill-route-run diagnostic-<name>.");
            string fixtures = Path.GetFullPath(Arg(args, "--draglab-s07-refill-route-source"));
            string paidSource = Path.GetFullPath(Arg(args, "--draglab-s07-refill-route-paid-source"));
            string source = Path.Combine(fixtures, FixtureName, "fixture", "save-slot-1.sqlite3");
            if (!File.Exists(source)) throw new FileNotFoundException("Exact S06 schema 3 refill-routing fixture is missing.", source);
            if (!File.Exists(paidSource)) throw new FileNotFoundException("Pinned S07 paid schema 4 fixture is missing.", paidSource);
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07AUX", run));
            Directory.CreateDirectory(root);
            string output = Path.Combine(root, "schema4-refill-routing.txt");
            if (File.Exists(output)) throw new IOException("Use a new isolated refill-routing run directory.");
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            count = 0;
            try
            {
                string path = Path.Combine(root, FixtureName + "-schema4-refill.sqlite3");
                CopyDatabase(source, path);
                string ddl = File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);
                var catalog = Catalog();
                SqliteStateStore.InstallSchema4(path, ddl, catalog);
                SeedRefillHeadroom(path, catalog);
                Exercise(path, catalog, requireCheckoutEvidence: false, checkoutAfterRefill: true);
                ExercisePaidFixture(paidSource, root, catalog);
                SqliteStateStore.DrainBackups();
                string marker = "S07 schema4 refill routing RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 schema4 refill routing RESULT FAIL count=" + count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                SqliteStateStore.DrainBackups();
                File.WriteAllText(output, report.ToString(), Utf8);
            }
        }
    }
}
#endif
