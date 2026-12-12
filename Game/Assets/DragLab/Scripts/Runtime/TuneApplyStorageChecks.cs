using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
#if UNITY_EDITOR
    /// <summary>Focused durable transaction checks for the scoped S10a Tune Apply writer.</summary>
    public static class TuneApplyStorageChecks
    {
        const string Slot = "s10a_tune_storage";
        static int checks;
        static StringBuilder report;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S10a Tune Apply storage check failed: " + label);
            checks++;
            report.AppendLine("PASS|" + label);
        }

        static string Meta(string path, string key)
        {
            using (var db = new SqliteNative(path, true)) return db.Scalar("SELECT value FROM state_meta WHERE name=?", key);
        }

        static PlayerProfile NewProfile(MechanicalCatalog catalog)
        {
            var profile = PlayerProfile.New(DateTime.UtcNow.Ticks);
            profile.catalog = catalog;
            MechanicsOwnership.Ensure(profile, catalog);
            profile.cash = 987654;
            profile.reputation = 1000;
            var vehicle = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(row => row.spec.id, StringComparer.Ordinal).First();
            VehicleCollection.Buy(profile, catalog, new VehicleOffer { model = vehicle.spec.id, price = 1, reputation = 0,
                stock = vehicle.CreateStockTune(), paint = "#FFFFFF" });
            MechanicsOwnership.Ensure(profile, catalog);
            var heldFor = profile.cars.First(car => car.instanceId != profile.SelectedCar.instanceId);
            var supply = profile.inventory.market.parts
                .SelectMany(stock => stock.definitions.Select(id => (Stock: stock, Definition: catalog.Find(id))))
                .First(row => row.Definition != null && row.Definition.reputationRequired <= profile.reputation &&
                    catalog.Fits(catalog.Spec(heldFor.vehicleId), row.Definition) && PartsMarket.Count(profile, heldFor, row.Definition) == 1);
            supply.Stock.units = Math.Max(1, supply.Stock.units);
            supply.Stock.initialUnits = Math.Max(supply.Stock.units, supply.Stock.initialUnits);
            supply.Stock.discovered = true;
            CartReservations.Capture(profile, heldFor.instanceId,
                new[] { new PartCartLine { action = CartAction.NewSet, definitionId = supply.Definition.id, quantity = 1 } });
            return profile;
        }

        static TypedTuneApplyCommand Command(PlayerProfile profile, TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt owner, string id, string paint, float massDelta = 31)
        {
            var draft = new TuneDraft(profile.SelectedCar, profile.revision) { paint = paint };
            draft.values.driverMassKg += massDelta;
            return TypedTuneApplyCommand.Prepare(profile, draft.Prepare(profile), binding, owner, id, DateTime.UtcNow.Ticks);
        }

        static void CopyDatabase(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (var db = new SqliteNative(source, true)) db.Backup(destination);
            using var copy = new SqliteNative(destination);
            if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete") throw new IOException("The Tune Apply fixture could not be sealed.");
        }

        static (string Family, string Key, string Hash)[] UnchangedRows(string path, TypedTuneApplyCommand command)
        {
            using var db = new SqliteNative(path, true);
            return db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity " +
                    "WHERE family<>'profile_economy' AND NOT (family IN ('owner_active_tunes','owner_car_paints') AND record_key=?) " +
                    "AND NOT (family='operation_receipts' AND record_key=?) ORDER BY family,record_key", command.CarId, command.OperationReceipt.RecordKey)
                .Select(row => (row[0], row[1], row[2])).ToArray();
        }

        static void VerifySuccessAndReplay(string path, MechanicalCatalog catalog)
        {
            var state = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var profile = state.LoadedProfile;
            var car = profile.SelectedCar;
            var engine = profile.engines.Single(row => row.instanceId == car.engineAssemblyId);
            var engineTune = engine.tune.Copy();
            int cash = profile.cash;
            long paidClock = profile.lastEconomyUtcTicks;
            string carId = car.instanceId;
            var binding = new TypedSaveSlotBinding(path, Slot, state.OwnerReceipt.Generation);
            var command = Command(profile, binding, state.OwnerReceipt, "s10a-success", null);
            Check(command.CartBefore.Count > 0 && profile.inventory.cart.carId != carId,
                "fixture has an authenticated stock hold belonging to the other car");
            var preserved = UnchangedRows(path, command);
            Check(command.Rows.Count == 2 && command.Rows[1].After.Fields().Any(field => field.Kind == TypedStateValueKind.Null),
                "accepted transaction carries tune and exact null paint post-images");
            var committed = SqliteStateStore.CommitTuneApply(command);
            Check(committed.Status == TypedCheckoutCommitStatus.Committed && committed.DurableCommit == state.Commit + 1,
                "scoped Apply commits one owner revision / " + committed.Status + " " + committed.Error);
            var after = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var applied = after.LoadedProfile;
            Check(applied.cars.Single(row => row.instanceId == carId).paintHex == null &&
                applied.SelectedCar.tune.driverMassKg == command.Plan.AfterTune.driverMassKg,
                "cold selected read restores exact tune and null paint");
            Check(applied.cash == cash && applied.lastEconomyUtcTicks == paidClock &&
                ReservedBuildValues.SameTuneValues(applied.engines.Single(row => row.instanceId == engine.instanceId).tune, engineTune),
                "Apply preserves money, paid clock and independent mounted engine tune");
            Check(preserved.SequenceEqual(UnchangedRows(path, command)),
                "every prior authenticated row outside this tune, paint and economy revision is unchanged");
            SqliteStateStore.DrainBackups();
            var recoveredCopy = SqliteStateStore.ReadSelectedAuthority(path + ".bak", catalog);
            Check(recoveredCopy.Commit == after.Commit && recoveredCopy.LoadedProfile.SelectedCar.paintHex == null &&
                Meta(path, "records_digest") == Meta(path + ".bak", "records_digest"),
                "recovery copy retains the exact scoped Apply commit and digest");
            using (var db = new SqliteNative(path, true))
                Check(db.Scalar("SELECT paint_hex FROM owner_car_paints WHERE car_id=?", carId) == null,
                    "typed paint row stores SQL NULL without a residual payload copy");
            var replay = SqliteStateStore.CommitTuneApply(command);
            Check(replay.Status == TypedCheckoutCommitStatus.Replayed && replay.DurableCommit == after.Commit,
                "same operation identity replays its exact receipt without a second revision");
            Check(SqliteStateStore.VerifyRecoveredTuneApply(command, after.OwnerReceipt),
                "recovery verifier authenticates the exact committed owner and both post-images");

            var different = Command(profile, binding, state.OwnerReceipt, "s10a-success", "", 32);
            var mismatch = SqliteStateStore.ReconcileTuneApply(different);
            Check(mismatch.Status == TypedCheckoutCommitStatus.IntentMismatch,
                "same operation identity with changed accepted values is rejected");

            var unchangedState = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var unchanged = Command(unchangedState.LoadedProfile,
                new TypedSaveSlotBinding(path, Slot, unchangedState.OwnerReceipt.Generation), unchangedState.OwnerReceipt,
                "s10a-explicit-unchanged", unchangedState.LoadedProfile.SelectedCar.paintHex, 0);
            long unchangedCommit = unchangedState.Commit;
            var unchangedResult = SqliteStateStore.CommitTuneApply(unchanged);
            Check(unchangedResult.Status == TypedCheckoutCommitStatus.Committed && unchangedResult.DurableCommit == unchangedCommit + 1,
                "explicit unchanged Apply retains its one-revision transaction behavior");

            var emptyState = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var empty = Command(emptyState.LoadedProfile,
                new TypedSaveSlotBinding(path, Slot, emptyState.OwnerReceipt.Generation), emptyState.OwnerReceipt,
                "s10a-empty-paint", "");
            var emptyResult = SqliteStateStore.CommitTuneApply(empty);
            var emptyAfter = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            Check(emptyResult.Status == TypedCheckoutCommitStatus.Committed && emptyAfter.LoadedProfile.SelectedCar.paintHex == "",
                "typed paint authority preserves an empty string distinctly from null");
        }

        static void VerifyBoundaries(string source, string parent, MechanicalCatalog catalog)
        {
            foreach (string stage in new[] { "tune-apply:after-begin", "tune-apply:after-state-rows", "tune-apply:before-commit" })
            {
                string path = Path.Combine(parent, "rollback-" + stage.Substring(stage.LastIndexOf(':') + 1), "save-" + Slot + ".v4.sqlite3");
                CopyDatabase(source, path);
                var before = SqliteStateStore.ReadSelectedAuthority(path, catalog);
                var binding = new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation);
                var command = Command(before.LoadedProfile, binding, before.OwnerReceipt, "s10a-rollback-" + stage, "#A1B2C3");
                string digest = Meta(path, "records_digest");
                SqliteStateStore.FailureInjection = label => { if (label == stage) throw new IOException("Injected S10a boundary " + stage); };
                TypedCheckoutWriteOutcome outcome;
                try { outcome = SqliteStateStore.CommitTuneApply(command); }
                finally { SqliteStateStore.FailureInjection = null; }
                SqliteStateStore.Invalidate();
                var after = SqliteStateStore.ReadSelectedAuthority(path, catalog);
                Check(after.Commit == before.Commit && after.OwnerReceipt.LedgerRevision == before.OwnerReceipt.LedgerRevision &&
                    Meta(path, "records_digest") == digest && after.LoadedProfile.SelectedCar.paintHex == before.LoadedProfile.SelectedCar.paintHex &&
                    ReservedBuildValues.SameTuneValues(after.LoadedProfile.SelectedCar.tune, before.LoadedProfile.SelectedCar.tune),
                    "" + stage + " rolls back tune, paint, hashes and owner versions");
                var reconciled = SqliteStateStore.ReconcileTuneApply(command);
                Check(reconciled.Status == TypedCheckoutCommitStatus.NotCommitted && reconciled.OwnerUnchanged,
                    "" + stage + " is resolved by exact predecessor before-image reconciliation");
                if (stage != "tune-apply:after-begin")
                    Check(outcome.Status == TypedCheckoutCommitStatus.Rejected && outcome.OwnerUnchanged,
                        "" + stage + " reports a verified atomic rollback");
            }

            string lostPath = Path.Combine(parent, "lost-ack", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, lostPath);
            var owner = SqliteStateStore.ReadSelectedAuthority(lostPath, catalog);
            var slot = new TypedSaveSlotBinding(lostPath, Slot, owner.OwnerReceipt.Generation);
            var lost = Command(owner.LoadedProfile, slot, owner.OwnerReceipt, "s10a-lost-ack", "#0A0B0C");
            SqliteStateStore.FailureInjection = label => { if (label == "tune-apply:after-commit") throw new IOException("Injected lost acknowledgement"); };
            TypedCheckoutWriteOutcome uncertain;
            try { uncertain = SqliteStateStore.CommitTuneApply(lost); }
            finally { SqliteStateStore.FailureInjection = null; }
            SqliteStateStore.Invalidate();
            var committed = SqliteStateStore.ReconcileTuneApply(lost);
            Check(uncertain.Status == TypedCheckoutCommitStatus.OutcomeUnknown && committed.Status == TypedCheckoutCommitStatus.Replayed,
                "lost acknowledgement is recovered from the committed receipt without resubmission");
            var recovered = SqliteStateStore.ReadSelectedAuthority(lostPath, catalog);
            Check(SqliteStateStore.VerifyRecoveredTuneApply(lost, recovered.OwnerReceipt),
                "exact committed owner with retained receipt passes recovery verification");
            var subsequentlySaved = recovered.LoadedProfile;
            subsequentlySaved.SelectedCar.paintHex = "#304050";
            subsequentlySaved.SelectedCar.tune.driverMassKg += 2;
            subsequentlySaved.revision++;
            SaveProfile(lostPath, subsequentlySaved);
            var later = SqliteStateStore.ReadSelectedAuthority(lostPath, catalog);
            var laterReceipt = SqliteStateStore.ReconcileTuneApply(lost);
            Check(laterReceipt.Status == TypedCheckoutCommitStatus.Replayed && laterReceipt.DurableCommit == later.Commit &&
                SqliteStateStore.VerifyRecoveredTuneApply(lost, later.OwnerReceipt) &&
                later.LoadedProfile.SelectedCar.paintHex == "#304050" && later.Commit > recovered.Commit,
                "retained receipt recognizes a later save while preserving its new tune and paint");

            string advancedPath = Path.Combine(parent, "advanced-without-receipt", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, advancedPath);
            var predecessor = SqliteStateStore.ReadSelectedAuthority(advancedPath, catalog);
            var advancedBinding = new TypedSaveSlotBinding(advancedPath, Slot, predecessor.OwnerReceipt.Generation);
            var absent = Command(predecessor.LoadedProfile, advancedBinding, predecessor.OwnerReceipt,
                "s10a-absent-receipt", "#C0FFEE");
            var newer = predecessor.LoadedProfile;
            newer.cash--;
            newer.revision++;
            SaveProfile(advancedPath, newer);
            var missing = SqliteStateStore.ReconcileTuneApply(absent);
            Check(missing.Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                !SqliteStateStore.VerifyRecoveredTuneApply(absent,
                    SqliteStateStore.ReadSelectedAuthority(advancedPath, catalog).OwnerReceipt),
                "missing receipt after owner advancement remains ambiguous and fails recovery verification");
        }

        static void SaveProfile(string path, PlayerProfile profile, bool reset = false)
        {
            SqliteStateStore.Invalidate();
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null, SqliteStateStore.SelectedSchema6Version);
            SqliteStateStore.WriteSelectedSchema4(path, snapshot, reset);
            SqliteStateStore.DrainBackups();
        }

        static void VerifyRejectedInputs(string source, string parent, MechanicalCatalog catalog)
        {
            string path = Path.Combine(parent, "rejected-inputs", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, path);
            var before = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var binding = new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation);
            var command = Command(before.LoadedProfile, binding, before.OwnerReceipt, "s10a-guarded-input", "#C4DEFA");
            SqliteStateStore.WriteCheckpoint(path, "unsettled-tune-test", "{}");
            Check(SqliteStateStore.CommitTuneApply(command).Status == TypedCheckoutCommitStatus.Rejected &&
                Meta(path, "commit_id") == before.Commit.ToString(CultureInfo.InvariantCulture),
                "an unsettled race prevents the tune and paint transaction");
            SqliteStateStore.ClearCheckpoints(path);

            var live = before.LoadedProfile;
            string savedPaint = live.SelectedCar.paintHex;
            live.SelectedCar.paintHex = "same-revision-edit";
            var stale = Command(live, binding, before.OwnerReceipt, "s10a-stale-before-image", "#AABBCC");
            live.SelectedCar.paintHex = savedPaint;
            Check(SqliteStateStore.CommitTuneApply(stale).Status == TypedCheckoutCommitStatus.Rejected &&
                SqliteStateStore.ReconcileTuneApply(stale).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "a different paint before-image cannot commit or prove rollback");

            string savedSelection = live.SelectedCar.instanceId;
            VehicleCollection.Select(live, live.cars.First(car => car.instanceId != savedSelection).instanceId);
            var wrongSelection = Command(live, binding, before.OwnerReceipt, "s10a-unsaved-selection", "#7D8991");
            var unselected = SqliteStateStore.CommitTuneApply(wrongSelection);
            Check(unselected.Status == TypedCheckoutCommitStatus.Rejected && unselected.Error.Contains("durable selected car") &&
                Meta(path, "commit_id") == before.Commit.ToString(CultureInfo.InvariantCulture),
                "an unsaved selection cannot apply a tune to another owned car");
            VehicleCollection.Select(live, savedSelection);

            var reset = live.RestartKeepingPreferences(DateTime.UtcNow.Ticks);
            reset.storageCommit = before.Commit;
            MechanicsOwnership.Ensure(reset, catalog);
            SaveProfile(path, reset, reset: true);
            var afterReset = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            Check(SqliteStateStore.CommitTuneApply(command).Status == TypedCheckoutCommitStatus.Rejected &&
                !SqliteStateStore.VerifyRecoveredTuneApply(command, afterReset.OwnerReceipt) && afterReset.LoadedProfile.cars.Count == 0,
                "reset fences a command accepted on the prior generation");
        }

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--draglab-s10a-tune-storage-run");
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode ||
                !run.StartsWith("tune-storage-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10a-tune-storage-run tune-storage-<run> in the batch Editor.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10A"));
            string output = Path.GetFullPath(Path.Combine(root, run));
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
                throw new IOException("S10a storage checks require a new run folder under reports/save-refactor/S10A.");
            Directory.CreateDirectory(output);
            string result = Path.Combine(output, "tune-apply-storage.txt");
            string oldPath = ProfileStore.VerificationPath;
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + Environment.NewLine);
            checks = 0;
            try
            {
                var catalog = MechanicsTransactions.Catalog();
                SqliteStateStore.PrepareSelectedSchema6();
                string primary = Path.Combine(output, "source", "save-" + Slot + ".v4.sqlite3");
                ProfileStore.VerificationPath = primary;
                ProfileStore.UseSlot(Slot);
                var seed = NewProfile(catalog);
                if (!ProfileStore.TrySave(seed)) throw new IOException("Could not initialize S10a selected schema 6: " + ProfileStore.Status);
                SqliteStateStore.Invalidate();
                var initial = SqliteStateStore.ReadSelectedAuthority(primary, catalog);
                VerifySuccessAndReplay(primary, catalog);
                VerifyBoundaries(primary, output, catalog);
                VerifyRejectedInputs(primary, output, catalog);
                Check(initial.OwnerReceipt != null && initial.Commit > 0, "fresh selected-format fixture has authenticated owner fences");
                report.AppendLine("RESULT|PASS|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                ProfileStore.VerificationPath = oldPath;
                File.WriteAllText(result, report.ToString(), new UTF8Encoding(false));
                Debug.Log("S10a Tune Apply storage checks: " + output);
            }
        }
    }
#endif
}
