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
                VerifyNumericCooling(root, Check);
                VerifyCurrent(root, Check);
                VerifyHandoff(root, Check);
                VerifyFlush(root, Check);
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

            internal Fixture(string path, bool numericCooling = false)
            {
                Path = path;
                CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out SelectedId, 20261217u);
                Catalog = profile.catalog;
                var target = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(profile);
                CarId = target.instanceId;
                if (numericCooling)
                {
                    var binding = target.installed.slots.Single(s => s.slot == nameof(PartCategory.Cooling));
                    var part = profile.parts.Single(item => item.instanceId == binding.partInstanceId);
                    binding.slot = part.slot = ((int)PartCategory.Cooling).ToString(CultureInfo.InvariantCulture);
                }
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

            internal TypedFluidRefillCommand Prepare(SqliteStateLoadResult loaded, string id, bool review = true,
                string path = null, bool flush = false)
            {
                var profile = loaded.LoadedProfile;
                long accepted = Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks, profile.lastEconomyUtcTicks) + 100;
                long issued = accepted - 1;
                var binding = new TypedSaveSlotBinding(path ?? Path, Slot, loaded.Generation);
                var request = new FluidRefillRequest(new StateCommandIdentity(Slot, loaded.Generation, id),
                    new StateCommandVersionFence(profile.revision, loaded.Commit, MechanicalCatalog.Version),
                    CarId, flush ? 0 : .375, flush ? 0 : .25, issued,
                    issued + TimeSpan.FromSeconds(Policy.quoteSeconds).Ticks, coolantFlush: flush);
                var plan = FluidRefillPlanner.Plan(FluidRefillPlanner.Capture(profile, Policy, request, accepted));
                return TypedFluidRefillCommand.Create(binding, plan, loaded.OwnerReceipt.PhysicsIdentity, accepted,
                    review ? Target(loaded) : null);
            }
        }

        static void VerifyNumericCooling(string root, Action<bool, string> check)
        {
            var fixture = new Fixture(Path.Combine(root, "numeric-cooling.sqlite3"), numericCooling: true);
            fixture.Migrate();
            var before = fixture.Load();
            var command = fixture.Prepare(before, "flush-numeric", flush: true);
            var result = Commit(command);
            check(result.Status == TypedFluidRefillStatus.Committed &&
                command.ReadSet.CoolingSlot == ((int)PartCategory.Cooling).ToString(CultureInfo.InvariantCulture) &&
                !string.IsNullOrEmpty(command.ReadSet.CoolingPartId),
                "A numeric cooling slot survives migration and supplies the durable flush capacity / " + result.Error);
            var after = fixture.Load();
            check(fixture.Target(after).fluids.coolantLitres == command.Plan.CoolantAdded &&
                after.LoadedProfile.cash == before.LoadedProfile.cash - command.Plan.Cost &&
                Reconcile(command).Status == TypedFluidRefillStatus.Replayed,
                "Numeric-slot flush reopens with one charge and its original receipt");
        }

        static void VerifyFlush(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "flush.sqlite3"));
            var old = f.Load(predecessor: true);
            var unsupported = f.Prepare(old, "older-flush", flush: true);
            check(Commit(unsupported).Status == TypedFluidRefillStatus.Rejected &&
                Reconcile(unsupported).Status == TypedFluidRefillStatus.OutcomeUnknown &&
                !SqliteStateStore.VerifyRecoveredFluidRefill(unsupported.Intent, old.OwnerReceipt),
                "A predecessor cannot write, reconcile or certify a schema-8 flush");
            f.Migrate();
            var before = f.Load();
            const string id = "coolant-flush";
            var command = f.Prepare(before, id, flush: true);
            var topUp = f.Prepare(before, id);
            var profile = before.LoadedProfile;
            var service = new PaymentRequest { kind = PaymentKind.CoolantFlush, carId = f.CarId };
            var preview = PaidEconomy.Preview(profile, f.Catalog, Policy, ValuationPolicy.Defaults(), service, command.AcceptedTick);
            double capacity = MechanicsOwnership.Resolve(profile, f.Target(before), f.Catalog).spec.fluids.coolantCapacityLitres;
            check(preview.coolant == capacity && command.Plan.CoolantAdded == capacity && preview.cost == command.Plan.Cost &&
                preview.cost == (int)Math.Ceiling(capacity * Policy.coolantPerLitre - 1e-9) + Policy.coolantFlushLabour &&
                command.Plan.AfterFluids.CoolantLitres == capacity && command.Plan.OilAdded == 0,
                "Flush bills a full replacement volume and labour independently of free space");
            var changed = TypedFluidRefillPilot.CopyPolicy(Policy);
            changed.coolantFlushLabour++;
            var refreshed = FluidRefillPlanner.Capture(profile, changed, command.Request, command.AcceptedTick);
            check(!refreshed.ReadSet.Equals(command.ReadSet) && FluidRefillPlanner.Plan(refreshed).Cost == preview.cost + 1,
                "Labour participates in stale quote detection");
            var insufficient = f.Load();
            insufficient.LoadedProfile.cash = preview.cost - 1;
            var refused = FluidRefillPlanner.Plan(FluidRefillPlanner.Capture(insufficient.LoadedProfile, Policy,
                command.Request, command.AcceptedTick));
            check(!refused.Committable && refused.BeforeFluids.Equals(refused.AfterFluids) && refused.Receipt == null,
                "An unaffordable flush has no fluid or payment effect");
            string digest = Digest(f.Path);
            var changedOwner = f.Load();
            changedOwner.LoadedProfile.cash--;
            var staleCash = f.Prepare(changedOwner, "changed-balance", flush: true);
            check(Reconcile(staleCash).Status == TypedFluidRefillStatus.OutcomeUnknown && Digest(f.Path) == digest,
                "Matching clocks without the reviewed balance cannot prove rollback");
            var changedCooling = f.Load();
            var radiator = changedCooling.LoadedProfile.parts.Single(part => part.instanceId == command.ReadSet.CoolingPartId);
            var mounted = f.Target(changedCooling).installed.slots.Single(slot => slot.partInstanceId == radiator.instanceId);
            string slotName = mounted.slot;
            mounted.slot = radiator.slot = ((int)PartCategory.Cooling).ToString(CultureInfo.InvariantCulture);
            var alias = f.Prepare(changedCooling, "slot-alias", flush: true);
            check(alias.ReadSet.CoolingPartId == radiator.instanceId && alias.ReadSet.CoolingSlot == mounted.slot &&
                alias.ReadSet.CoolingDefinitionId == radiator.definitionId && alias.Plan.Cost == command.Plan.Cost &&
                Commit(alias).Status == TypedFluidRefillStatus.Rejected && Digest(f.Path) == digest,
                "A numeric slot captures the radiator and cannot silently substitute a differently labelled durable binding");
            mounted.slot = radiator.slot = slotName;
            mounted.partInstanceId = radiator.instanceId = "different-radiator";
            var staleCooling = f.Prepare(changedCooling, "changed-radiator", flush: true);
            check(Commit(staleCooling).Status == TypedFluidRefillStatus.Rejected &&
                Reconcile(staleCooling).Status == TypedFluidRefillStatus.OutcomeUnknown && Digest(f.Path) == digest,
                "An identically rated cooling part cannot replace the durable fitted identity during a quote");
            check(Inject(command, "before-commit").Status == TypedFluidRefillStatus.Rejected &&
                Reconcile(command).Status == TypedFluidRefillStatus.NotCommitted && Digest(f.Path) == digest,
                "Flush and labour payment roll back together before commit");
            var lost = Inject(command, "after-commit-before-cache");
            check(lost.Status == TypedFluidRefillStatus.Replayed && lost.Result?.Payment == PaymentKind.CoolantFlush &&
                lost.Result.BusinessReceipt?.Operation == PaymentKind.CoolantFlush.ToString(),
                "Lost acknowledgement recovers the specific coolant service and payment / " + lost.Error);
            var after = f.Load();
            var actual = after.LoadedProfile;
            ServiceOperations.FlushCoolant(profile, f.CarId);
            check(SameFluids(f.Target(before), f.Target(after)) && SameFluids(profile.SelectedCar, actual.SelectedCar) &&
                actual.selectedOwnedVehicleId == f.SelectedId && actual.cash == profile.cash - preview.cost &&
                actual.economyReceipts.Count(r => r.id == id && r.coolantAdded == capacity) == 1,
                "Reopen matches the actual service and preserves unrelated oil, leak history and selection");
            check(Commit(topUp).Status == TypedFluidRefillStatus.IntentMismatch &&
                Commit(command).Status == TypedFluidRefillStatus.Replayed && f.Load().Commit == after.Commit,
                "A top-up cannot replay a flush identity or charge it twice");
            var full = f.Prepare(after, "flush-full", flush: true);
            check(full.Plan.Cost == preview.cost && full.Plan.CoolantAdded == capacity &&
                full.Plan.AfterFluids.Equals(full.Plan.BeforeFluids) && Commit(full).Status == TypedFluidRefillStatus.Committed,
                "An already full system can be drained and replaced at the same price");
            var final = f.Load();
            check(final.LoadedProfile.cash == profile.cash - 2 * preview.cost &&
                SameFluids(f.Target(after), f.Target(final)) && Reconcile(command).Status == TypedFluidRefillStatus.Replayed &&
                SqliteStateStore.VerifyRecoveredFluidRefill(command.Intent, final.OwnerReceipt),
                "The original flush remains provable after a second full-volume service");
            VerifyFlushPublication(f, final, check);
        }

        static void VerifyFlushPublication(Fixture f, SqliteStateLoadResult loaded, Action<bool, string> check)
        {
            string priorPath = ProfileStore.VerificationPath, priorSlot = ProfileStore.SelectedSlot;
            try
            {
                ProfileStore.VerificationPath = f.Path;
                ProfileStore.UseSlot(Slot);
                var live = loaded.LoadedProfile;
                int cash = live.cash;
                long now = Math.Max(DateTime.UtcNow.Ticks, live.lastEconomyUtcTicks + 10);
                var policy = TypedFluidRefillPilot.CopyPolicy(Policy);
                var pilot = new TypedFluidRefillPilot(() => live, () => policy);
                check(ProfileStore.RegisterValidatedOwner(live, Slot, f.Path, ProfileStore.OwnerEpoch, loaded.OwnerReceipt),
                    "The pilot binds the authenticated schema-8 owner");
                check(pilot.TryQuote(live, f.CarId, 0, 0, now, out var quote, out var error, coolantFlush: true) &&
                    !pilot.TryQuote(live, f.CarId, 0, 0, now, out _, out _),
                    "The quote cache separates a full flush from a zero-litre top-up / " + error);
                policy.coolantFlushLabour++;
                check(pilot.TryQuote(live, f.CarId, 0, 0, now, out var fresh, out error, coolantFlush: true) &&
                    fresh.Cost == quote.Cost + 1 && !pilot.TryBegin(quote, now, out _),
                    "Labour invalidates both cached and previously displayed terms / " + error);
                check(pilot.TryBegin(fresh, now, out error) && !pilot.TryBegin(fresh, now, out _) &&
                    live.cash == cash && live.storageCommit == loaded.Commit,
                    "The worker receives one flush while the owner remains unchanged / " + error);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (pilot.HasPending && !pilot.CanRetry && !pilot.NeedsRecovery && timer.Elapsed.TotalSeconds < 30)
                {
                    pilot.Poll();
                    System.Threading.Thread.Sleep(2);
                }
                check(pilot.LastSucceeded && !pilot.HasPending && live.cash == cash - fresh.Cost &&
                    live.storageCommit == loaded.Commit + 1 && live.economyReceipts.Last().operation == "CoolantFlush" &&
                    ProfileStore.TryGetCommandOwner(live, out _, out var proof) && proof.CommitId == live.storageCommit,
                    "The owner publishes the durable flush and next lease proof once / " + pilot.Error);
                var durable = f.Load();
                check(durable.Commit == live.storageCommit && durable.LoadedProfile.cash == live.cash &&
                    SameFluids(f.Target(loaded), f.Target(durable)) && durable.LoadedProfile.selectedOwnedVehicleId == f.SelectedId,
                    "The published inspected car and payment match a fresh SQLite reopen");
            }
            finally
            {
                ProfileStore.UseSlot(priorSlot);
                ProfileStore.VerificationPath = priorPath;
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
