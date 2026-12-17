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
    public static class Schema8FluidRefillChecks
    {
        const string Slot = "s10c-refill";
        static readonly OperatingPolicy Policy = new OperatingPolicy
        {
            oilPerLitre = 6.125, coolantPerLitre = 3.875, quoteSeconds = 300
        };

        public static void RunStandalone()
        {
            const string flag = "--draglab-s10c-schema8-refill-run", prefix = "schema8-refill-";
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, flag);
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run the refill fixture in the batch Editor outside play mode.");
            if (!run.StartsWith(prefix, StringComparison.Ordinal) || run.Length <= prefix.Length || run.Length > 64 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide " + flag + " " + prefix + "<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new refill test output directory.");
            Directory.CreateDirectory(root);
            var log = new StringBuilder("S10C_SCHEMA8_FLUID_REFILL\nUnity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version + "\n");
            int count = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidDataException(label);
                count++;
                log.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                VerifyCurrent(root, Check);
                VerifyHandoff(root, Check);
                log.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                log.AppendLine("RESULT|FAIL|assertions=" + count).AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), log.ToString(), new UTF8Encoding(false, true));
            }
        }

        sealed class Fixture
        {
            internal readonly string Path, CarId, SelectedId;
            internal readonly MechanicalCatalog Catalog;

            internal Fixture(string path)
            {
                Path = path;
                CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out SelectedId, 20261217u);
                Catalog = profile.catalog;
                var target = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(profile);
                CarId = target.instanceId;
                var fluids = target.fluids;
                fluids.oilLitres = .5;
                fluids.coolantLitres = 1;
                fluids.oilCondition = .63;
                fluids.oilConsumedLitres = .12;
                fluids.coolantLostLitres = .04;
                VehicleCollection.Select(profile, SelectedId);
                SqliteStateStore.WriteSelectedSchema4(Path, SqliteStateStore.CaptureSchema4Legacy(profile, Application.version,
                    null, SqliteStateStore.SelectedSchema7Version));
                SqliteStateStore.DrainBackups();
            }

            internal void Migrate()
            {
                SqliteStateStore.DrainBackups();
                SqliteStateStore.InstallSelectedSchema8(Path, Catalog);
            }

            internal SqliteStateLoadResult Load(bool predecessor = false, string path = null)
            {
                var loaded = predecessor ? SqliteStateStore.ReadSelectedSchema7(path ?? Path, Catalog) :
                    SqliteStateStore.ReadSelectedSchema8Primary(path ?? Path, Catalog);
                loaded.LoadedProfile.catalog = Catalog;
                return loaded;
            }

            internal OwnedCar Target(SqliteStateLoadResult state) => state.LoadedProfile.cars.Single(car => car.instanceId == CarId);

            internal TypedFluidRefillCommand Prepare(SqliteStateLoadResult loaded, string id, bool review = true, string path = null)
            {
                var profile = loaded.LoadedProfile;
                long accepted = Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks, profile.lastEconomyUtcTicks) + 100;
                long issued = accepted - 1;
                var binding = new TypedSaveSlotBinding(path ?? Path, Slot, loaded.Generation);
                var request = new FluidRefillRequest(new StateCommandIdentity(Slot, loaded.Generation, id),
                    new StateCommandVersionFence(profile.revision, loaded.Commit, MechanicalCatalog.Version),
                    CarId, .375, .25, issued, issued + TimeSpan.FromSeconds(Policy.quoteSeconds).Ticks);
                var plan = FluidRefillPlanner.Plan(FluidRefillPlanner.Capture(profile, Policy, request, accepted));
                return TypedFluidRefillCommand.Create(binding, plan, loaded.OwnerReceipt.PhysicsIdentity, accepted,
                    review ? Target(loaded) : null);
            }
        }

        static void VerifyCurrent(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "refill.sqlite3"));
            f.Migrate();
            var before = f.Load();
            check(before.LoadedProfile.SelectedCar.instanceId == f.SelectedId && f.SelectedId != f.CarId,
                "Inspected fluid service target is distinct from the selected car");
            string digest = Digest(f.Path);
            var unreviewed = f.Prepare(before, "unreviewed", review: false);
            check(Commit(unreviewed).Status == TypedFluidRefillStatus.Rejected && Digest(f.Path) == digest,
                "A new schema-8 refill requires a reviewed target");

            var fuel = f.Target(before).fuel;
            double litres = fuel.litres;
            fuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(litres) ^ 1L);
            var stale = f.Prepare(before, "stale-fuel");
            fuel.litres = litres;
            check(Commit(stale).Status == TypedFluidRefillStatus.Rejected && Digest(f.Path) == digest,
                "The typed witness refuses even a one-bit target fuel mismatch before changing payment");

            var command = f.Prepare(before, "paid-top-up");
            check(Inject(command, "before-commit").Status == TypedFluidRefillStatus.Rejected && Digest(f.Path) == digest &&
                Reconcile(command).Status == TypedFluidRefillStatus.NotCommitted,
                "A failure before commit rolls back fluids, cash and both receipts together");
            var outcome = Inject(command, "after-commit-before-cache");
            check(outcome.Status == TypedFluidRefillStatus.Replayed && outcome.Result != null,
                "A lost acknowledgement is reconciled against the durable refill / " + outcome.Error);
            var after = f.Load();
            var target = f.Target(after);
            check(after.LoadedProfile.SelectedCar.instanceId == f.SelectedId &&
                SameFluids(before.LoadedProfile.SelectedCar, after.LoadedProfile.SelectedCar),
                "The selected car and its fluids stay unchanged");
            check(TypedFluidStateRecord.FromFluidState("car", f.CarId, target.fluids).AsStateRecord().HashHex() ==
                command.Intent.Review.AfterFluid.HashHex() &&
                BitConverter.DoubleToInt64Bits(target.fuel.litres) == BitConverter.DoubleToInt64Bits(litres),
                "The inspected car retains fuel and exact fluid history with only oil and coolant added");
            check(after.LoadedProfile.cash == before.LoadedProfile.cash - command.Plan.Cost && after.Commit == before.Commit + 1 &&
                after.LoadedProfile.economyReceipts.Count(r => r.id == "paid-top-up") == 1 && ReceiptVersion(f.Path, "paid-top-up") == "2",
                "Fluids, payment and a reviewed version-2 receipt commit only once");
            string committed = Digest(f.Path);
            check(Commit(command).Status == TypedFluidRefillStatus.Replayed && committed == Digest(f.Path) &&
                SqliteStateStore.VerifyRecoveredFluidRefill(command.Intent, after.OwnerReceipt),
                "Exact replay and reopened owner proof preserve the committed digest");
            var next = f.Prepare(after, "next-top-up");
            check(Commit(next).Status == TypedFluidRefillStatus.Committed, "A later refill advances the same owner");
            var advanced = f.Load();
            check(Reconcile(command).ObservedStorageCommit == advanced.Commit &&
                SqliteStateStore.VerifyRecoveredFluidRefill(command.Intent, advanced.OwnerReceipt) &&
                !SqliteStateStore.VerifyRecoveredFluidRefill(command.Intent, after.OwnerReceipt),
                "An advanced owner proves the retained original receipt and rejects a stale reread");
            check(Reconcile(unreviewed).Status == TypedFluidRefillStatus.OutcomeUnknown,
                "Missing rows on an advanced owner cannot prove an earlier refill never committed");

            string resetPath = Path.Combine(root, "refill-reset.sqlite3");
            SqliteStateStore.DrainBackups();
            File.Copy(f.Path + ".bak", resetPath);
            string authority = SqliteStateStore.SelectedSchema8AuthoritySuffix;
            File.Copy(f.Path + authority, resetPath + authority);
            var reset = f.Load(path: resetPath);
            var fenced = f.Prepare(reset, "reset-top-up", path: resetPath);
            string resetDigest = Digest(resetPath);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "fluid-refill:before-commit")
                    File.WriteAllText(resetPath + ".reset-generation", (reset.Generation + 1).ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
            };
            try
            {
                check(Commit(fenced).Status == TypedFluidRefillStatus.Rejected && Digest(resetPath) == resetDigest &&
                    ReceiptVersion(resetPath, "reset-top-up") == null, "A newer reset before commit fences the paid refill");
            }
            finally { SqliteStateStore.FailureInjection = null; }

            string orphanPath = Path.Combine(root, "refill-orphan-payment.sqlite3");
            File.Copy(f.Path + ".bak", orphanPath);
            File.Copy(f.Path + authority, orphanPath + authority);
            var orphan = f.Prepare(before, "paid-top-up", path: orphanPath);
            using (var db = new SqliteNative(orphanPath, false, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                db.Exec("DELETE FROM fluid_refill_results WHERE operation_id='paid-top-up'");
                db.Exec("DELETE FROM operation_receipts WHERE operation_id='paid-top-up'");
                db.Exec("COMMIT");
            }
            check(Commit(orphan).Status == TypedFluidRefillStatus.OutcomeUnknown &&
                Reconcile(orphan).Status == TypedFluidRefillStatus.OutcomeUnknown && ReceiptVersion(orphanPath, "paid-top-up") == null,
                "An isolated surviving payment requires recovery and cannot trigger a second charge");
        }

        static void VerifyHandoff(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "refill-handoff.sqlite3"));
            var old = f.Prepare(f.Load(predecessor: true), "v7-paid", review: false);
            check(Commit(old).Status == TypedFluidRefillStatus.Committed && ReceiptVersion(f.Path, "v7-paid") == "1",
                "The predecessor keeps its original version-1 receipt");
            var pending = f.Prepare(f.Load(predecessor: true), "v7-pending", review: false);
            check(Inject(pending, "after-receipts").Status == TypedFluidRefillStatus.Rejected,
                "The interrupted predecessor command rolls back its result and payment");
            f.Migrate();
            var migrated = f.Load();
            string digest = Digest(f.Path);
            var replay = Reconcile(old);
            check(replay.Status == TypedFluidRefillStatus.Replayed && Commit(old).Status == TypedFluidRefillStatus.Replayed &&
                SqliteStateStore.VerifyRecoveredFluidRefill(old.Intent, migrated.OwnerReceipt),
                "The archived version-1 receipt confirms the exact migrated effect / " + replay.Error);
            check(Reconcile(pending).Status == TypedFluidRefillStatus.NotCommitted &&
                Commit(pending).Status == TypedFluidRefillStatus.Rejected && ReceiptVersion(f.Path, "v7-pending") == null &&
                Digest(f.Path) == digest, "An uncommitted predecessor command needs a fresh review after migration");

            var later = Commit(f.Prepare(migrated, "after-handoff"));
            var advanced = f.Load();
            check(later.Status == TypedFluidRefillStatus.Committed && Reconcile(old).ObservedStorageCommit == advanced.Commit &&
                SqliteStateStore.VerifyRecoveredFluidRefill(old.Intent, advanced.OwnerReceipt),
                "A newer owner recovers the original predecessor result after another refill");
            digest = Digest(f.Path);

            string archive = f.Path + ".schema-7.bak";
            string held = archive + ".fixture-unavailable";
            File.Move(archive, held);
            try
            {
                check(Reconcile(old).Status == TypedFluidRefillStatus.OutcomeUnknown &&
                    !SqliteStateStore.VerifyRecoveredFluidRefill(old.Intent, advanced.OwnerReceipt) && Digest(f.Path) == digest,
                    "Missing archive evidence cannot confirm a predecessor receipt or repeat its charge");
            }
            finally { File.Move(held, archive); }
        }

        static TypedFluidRefillOutcome Inject(TypedFluidRefillCommand command, string phase)
        {
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "fluid-refill:" + phase) throw new IOException("Injected at " + phase);
            };
            try { return Commit(command); }
            finally { SqliteStateStore.FailureInjection = null; }
        }

        static TypedFluidRefillOutcome Commit(TypedFluidRefillCommand command)
            => SqliteStateStore.CommitFluidRefill(command.ExpectedBinding, command, command.AcceptedTick);

        static TypedFluidRefillOutcome Reconcile(TypedFluidRefillCommand command)
            => SqliteStateStore.ReconcileFluidRefill(command.ExpectedBinding, command);

        static bool SameFluids(OwnedCar first, OwnedCar second)
            => TypedFluidStateRecord.FromFluidState("car", first.instanceId, first.fluids).AsStateRecord().HashHex() ==
                TypedFluidStateRecord.FromFluidState("car", second.instanceId, second.fluids).AsStateRecord().HashHex();

        static string Digest(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            return db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
        }

        static string ReceiptVersion(string path, string id)
        {
            using var db = new SqliteNative(path, true, create: false);
            return db.Scalar("SELECT intent_version FROM operation_receipts WHERE operation_id=?", id);
        }
    }
}
#endif
