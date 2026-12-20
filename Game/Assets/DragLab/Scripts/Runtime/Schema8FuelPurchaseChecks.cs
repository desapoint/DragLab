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
            for (int i = 0; i < PaidEconomy.ReceiptLimit; i++)
            {
                PaidEconomy.Record(profile, "earlier-" + i, "History", targetId, profile.cash,
                    Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks, profile.lastEconomyUtcTicks) + 1);
                profile.revision++;
            }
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
            TypedFuelPurchaseWrite Quote(SqliteStateLoadResult source, string id, double requested, string destination = null)
            {
                var owner = source.LoadedProfile;
                var car = owner.cars.Single(c => c.instanceId == targetId);
                long now = Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks, owner.lastEconomyUtcTicks) + 100;
                var plan = FuelPurchasePlan.Prepare(owner, policy, new StateCommandIdentity(Slot, source.Generation, id),
                    targetId, requested, now - 1, now);
                return new TypedFuelPurchaseWrite(plan, new TypedSaveSlotBinding(destination ?? path, Slot, source.Generation), source.OwnerReceipt, car);
            }
            string CopySave(string suffix)
            {
                SqliteStateStore.DrainBackups();
                string destination = Path.Combine(Path.GetDirectoryName(path), "fuel-" + suffix + ".sqlite3");
                File.Copy(path + ".bak", destination);
                string marker = SqliteStateStore.SelectedSchema8AuthoritySuffix;
                File.Copy(path + marker, destination + marker);
                return destination;
            }
            var before = Load();
            var command = Quote(before, "fuel-on-inspected-chassis", 2.75);
            var quote = PaidEconomy.Preview(before.LoadedProfile, catalog, policy, ValuationPolicy.Defaults(),
                new PaymentRequest { kind = PaymentKind.Fuel, carId = targetId, litres = 2.75 }, command.Plan.AcceptedUtcTicks);
            check(command.Plan.LitresAdded == quote.fuel && command.Plan.Cost == quote.cost &&
                command.Plan.AfterFuel.Litres == 9 && command.Plan.AfterFuel.CumulativeUsedLitres == 5.125 &&
                command.Plan.AfterFuel.FlowLitresPerSecond == 0 && command.Plan.Car.CarId != selected,
                "Typed fuel matches the ordinary quote and refuels an inspected detached chassis");
            check(SqliteStateStore.CommitFuelPurchase(command, command.Plan.ExpiresUtcTicks).Status == TypedCheckoutCommitStatus.Rejected &&
                Load().Commit == before.Commit, "An expired fuel quote cannot debit the selected save");
            var targetCar = before.LoadedProfile.cars.Single(c => c.instanceId == targetId);
            double original = targetCar.fuel.litres;
            targetCar.fuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(original) ^ 1L);
            var stale = Quote(before, "stale-tank", 2.75);
            targetCar.fuel.litres = original;
            check(Commit(stale).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                SqliteStateStore.ReconcileFuelPurchase(stale).Status == TypedCheckoutCommitStatus.OutcomeUnknown && Load().Commit == before.Commit,
                "A one-bit difference in reviewed fuel refuses the payment");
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
            check(after.LoadedProfile.economyReceipts.Count == PaidEconomy.ReceiptLimit &&
                after.LoadedProfile.economyReceipts[0].id == before.LoadedProfile.economyReceipts[1].id &&
                after.LoadedProfile.economyReceipts.Last().id == command.Plan.Identity.OperationId,
                "A full payment window evicts only the oldest receipt");
            check(Commit(Quote(before, command.Plan.Identity.OperationId, 3)).Status == TypedCheckoutCommitStatus.IntentMismatch &&
                Load().Commit == after.Commit, "One operation ID cannot pay for a different requested quantity");
            string orphan = CopySave("orphan");
            using (var db = new SqliteNative(orphan, false, create: false))
                db.Exec("DELETE FROM operation_receipts WHERE operation_id='fuel-on-inspected-chassis'");
            var unpaid = Quote(before, command.Plan.Identity.OperationId, 2.75, orphan);
            check(Commit(unpaid).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                SqliteStateStore.ReconcileFuelPurchase(unpaid).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "A surviving debit without its operation cannot be paid again");
            string badHash = CopySave("stray-hash");
            var stray = Quote(after, "stray", 1, badHash);
            using (var db = new SqliteNative(badHash, false, create: false))
            using (var insert = db.Prepare("INSERT INTO record_integrity(family,record_key,row_hash_hex) VALUES(?,?,?)"))
                insert.Execute(stray.OperationReceipt.TableName, stray.OperationReceipt.RecordKey, stray.OperationReceipt.HashHex());
            check(SqliteStateStore.ReconcileFuelPurchase(stray).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                Commit(stray).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "A leftover operation hash prevents both rollback confirmation and insertion");
            string reset = CopySave("reset");
            var fenced = Quote(after, "reset", 1, reset);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "fuel-purchase:before-commit")
                    File.WriteAllText(reset + ".reset-generation", (after.Generation + 1).ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
            };
            var resetResult = Commit(fenced);
            using (var db = new SqliteNative(reset, true, create: false))
                check(resetResult.Status != TypedCheckoutCommitStatus.Committed &&
                    db.Scalar("SELECT 1 FROM economy_receipts WHERE id='reset'") == null &&
                    db.Scalar("SELECT 1 FROM operation_receipts WHERE operation_id='reset'") == null &&
                    db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == after.Commit.ToString(CultureInfo.InvariantCulture) &&
                    File.Exists(reset + ".reset-generation"), "A newer reset during commit rolls back fuel, payment and receipts");
            var next = Quote(after, "fill-inspected-tank", 1000);
            check(Commit(next).Status == TypedCheckoutCommitStatus.Committed && next.Plan.AfterFuel.Litres == next.Plan.TankCapacityLitres &&
                SqliteStateStore.ReconcileFuelPurchase(command).DurableCommit == after.Commit + 1,
                "The next purchase clamps to tank capacity and retains the earlier receipt");
            string missing = CopySave("missing-payment");
            using (var db = new SqliteNative(missing, false, create: false))
            {
                db.Exec("DELETE FROM economy_receipts WHERE id='fuel-on-inspected-chassis'");
                db.Exec("DELETE FROM record_integrity WHERE family='economy_receipts' AND record_key='fuel-on-inspected-chassis'");
            }
            var corrupted = Quote(before, command.Plan.Identity.OperationId, 2.75, missing);
            check(SqliteStateStore.ReconcileFuelPurchase(corrupted).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                Commit(corrupted).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "One later purchase does not prove a missing payment aged out");
            var advanced = Load().LoadedProfile;
            for (int i = 0; i < PaidEconomy.ReceiptLimit; i++)
            {
                PaidEconomy.Record(advanced, "later-" + i, "History", targetId, advanced.cash, advanced.lastEconomyUtcTicks + 1);
                advanced.revision++;
            }
            // Exercise the existing database bridge without activating schema 8 for ordinary slots.
            SqliteStateStore.WriteSchema4Legacy(path, SqliteStateStore.CaptureSchema4Legacy(advanced, Application.version,
                null, SqliteStateStore.SelectedSchema8Version));
            var evicted = Load();
            check(evicted.LoadedProfile.economyReceipts.All(r => r.revision > next.NextOwner.LedgerRevision) &&
                SqliteStateStore.ReconcileFuelPurchase(command).Status == TypedCheckoutCommitStatus.Replayed &&
                Commit(next).Status == TypedCheckoutCommitStatus.Replayed && Load().Commit == evicted.Commit &&
                evicted.LoadedProfile.cash == advanced.cash && evicted.LoadedProfile.cars.Single(c => c.instanceId == targetId).fuel.litres == next.Plan.TankCapacityLitres,
                "A full save retains both fuel operations after genuine payment eviction without charging twice");
            string forged = CopySave("damaged-window");
            using (var db = new SqliteNative(forged, false, create: false))
                db.Exec("UPDATE economy_receipts SET cash_after=cash_after-1 WHERE id='later-127'");
            var invalidWindow = Quote(before, command.Plan.Identity.OperationId, 2.75, forged);
            check(SqliteStateStore.ReconcileFuelPurchase(invalidWindow).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "An altered payment inside the retained window cannot prove eviction");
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
