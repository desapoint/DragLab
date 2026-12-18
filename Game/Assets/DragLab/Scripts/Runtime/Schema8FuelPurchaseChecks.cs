#if UNITY_EDITOR
using System;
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
    public static class Schema8FuelPurchaseChecks
    {
        const string Slot = "s10c-fuel";

        public static void RunStandalone()
        {
            const string flag = "--draglab-s10c-fuel-run";
            var arguments = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(arguments, flag);
            string run = at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !System.Text.RegularExpressions.Regex.IsMatch(run, @"\Aschema8-fuel-[a-z0-9-]{1,42}\z"))
                throw new ArgumentException("Use the batch Editor with " + flag + " schema8-fuel-<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a fresh fuel purchase fixture path.");
            Directory.CreateDirectory(root);

            int count = 0;
            var report = new StringBuilder("S10C_SCHEMA8_FUEL_PURCHASE\n");
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                count++;
                report.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                Verify(Path.Combine(root, "fuel.sqlite3"), Check);
                report.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + count).AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), report.ToString(), new UTF8Encoding(false, true));
            }
        }

        static void Verify(string path, Action<bool, string> check)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out var selected, 20261217u);
            var target = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(profile);
            string targetId = target.instanceId;
            CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(profile, targetId);
            target.fuel.litres = 6.25;
            target.fuel.cumulativeUsedLitres = 5.125;
            target.fuel.flowLitresPerSecond = .015;
            VehicleCollection.Select(profile, selected);
            var catalog = profile.catalog;
            var policy = new OperatingPolicy { fuelPerLitre = 2.125 };
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(profile, Application.version,
                null, SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
            SqliteStateStore.InstallSelectedSchema8(path, catalog);

            SqliteStateLoadResult Load()
            {
                var loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
                loaded.LoadedProfile.catalog = catalog;
                return loaded;
            }
            TypedFuelPurchaseWrite Quote(SqliteStateLoadResult source, string id, double requested)
            {
                var owner = source.LoadedProfile;
                var car = owner.cars.Single(c => c.instanceId == targetId);
                long now = Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks, owner.lastEconomyUtcTicks) + 100;
                var plan = FuelPurchasePlan.Prepare(owner, policy, new StateCommandIdentity(Slot, source.Generation, id),
                    targetId, requested, now - 1, now);
                return new TypedFuelPurchaseWrite(plan, new TypedSaveSlotBinding(path, Slot, source.Generation), source.OwnerReceipt, car);
            }
            var before = Load();
            var command = Quote(before, "fuel-on-inspected-chassis", 2.75);
            var quote = PaidEconomy.Preview(before.LoadedProfile, catalog, policy, ValuationPolicy.Defaults(),
                new PaymentRequest { kind = PaymentKind.Fuel, carId = targetId, litres = 2.75 }, command.Plan.AcceptedUtcTicks);
            check(command.Plan.LitresAdded == quote.fuel && command.Plan.Cost == quote.cost &&
                command.Plan.AfterFuel.Litres == 9 && command.Plan.AfterFuel.CumulativeUsedLitres == 5.125 &&
                command.Plan.AfterFuel.FlowLitresPerSecond == 0 && command.Plan.Car.CarId != selected,
                "Typed fuel matches the ordinary quote and refuels an inspected detached chassis");
            var interrupted = Commit(command, "before-commit");
            check(interrupted.Status == TypedCheckoutCommitStatus.Rejected && interrupted.Error == "Injected at before-commit" &&
                SqliteStateStore.ReconcileFuelPurchase(command).Status == TypedCheckoutCommitStatus.NotCommitted,
                "An interrupted purchase leaves the original save and no payment / " + interrupted.Error);
            var lost = Commit(command, "after-commit");
            var reconciled = SqliteStateStore.ReconcileFuelPurchase(command);
            check(lost.Status == TypedCheckoutCommitStatus.OutcomeUnknown && lost.Error == "Injected at after-commit" &&
                reconciled.Status == TypedCheckoutCommitStatus.Replayed,
                "A lost acknowledgement recovers the exact fuel purchase / " + lost.Error + " / " + reconciled.Error);
            var after = Load();
            var refuelled = after.LoadedProfile.cars.Single(c => c.instanceId == targetId);
            check(after.LoadedProfile.cash == before.LoadedProfile.cash - command.Plan.Cost && after.Commit == before.Commit + 1 &&
                after.LoadedProfile.selectedOwnedVehicleId == selected && string.IsNullOrEmpty(refuelled.engineAssemblyId) &&
                refuelled.fuel.litres == 9 && refuelled.fuel.cumulativeUsedLitres == 5.125 && refuelled.fuel.flowLitresPerSecond == 0,
                "Reopen retains cash, original selection, detached assembly and exact fuel values");
            check(after.LoadedProfile.economyReceipts.Count(r => r.id == command.Plan.Identity.OperationId) == 1 &&
                Commit(command).Status == TypedCheckoutCommitStatus.Replayed && Load().Commit == after.Commit,
                "Retry cannot buy the same fuel twice");
            var next = Quote(after, "fill-inspected-tank", 1000);
            check(Commit(next).Status == TypedCheckoutCommitStatus.Committed && next.Plan.AfterFuel.Litres == next.Plan.TankCapacityLitres &&
                SqliteStateStore.ReconcileFuelPurchase(command).DurableCommit == after.Commit + 1,
                "The next purchase clamps to tank capacity and retains the earlier receipt");
        }

        static TypedCheckoutWriteOutcome Commit(TypedFuelPurchaseWrite command, string failure = null)
        {
            if (failure != null)
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "fuel-purchase:" + failure) throw new IOException("Injected at " + failure);
                };
            try { return SqliteStateStore.CommitFuelPurchase(command, command.Plan.AcceptedUtcTicks); }
            finally { SqliteStateStore.FailureInjection = null; }
        }
    }
}
#endif
