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
    /// <summary>Isolated native SQLite durability and recovery checks for S09e inventory sales.</summary>
    public static class InventorySaleStorageChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        const string RunFlag = "--draglab-s09e-sale-storage-run";

        sealed class Case
        {
            internal string Save, Slot, Asset, Car, Engine;
            internal SqliteStateLoadResult Loaded;
            internal PlayerProfile Owner;
            internal TypedSaveSlotBinding Binding;
            internal InventorySaleTransition Transition;
            internal TypedInventorySaleReceipt Command;
            internal CheckoutDurableBaseline Baseline;
            internal string BeforeDigest;
            internal long Accepted;
            internal bool Schema8;
        }

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run S09e storage checks in a batch Editor outside play mode.");
            string run = Arg(args, RunFlag);
            if (run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !run.StartsWith("inventory-sale-", StringComparison.Ordinal))
                throw new ArgumentException("Provide a unique inventory-sale-<run> name.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S09E", run));
            if (!root.Replace('\\', '/').Contains("/reports/save-refactor/S09E/") || Directory.Exists(root))
                throw new IOException("S09e storage output must be a new reports/save-refactor/S09E/<run> folder.");
            Directory.CreateDirectory(root);
            var log = new StringBuilder("S09E_INVENTORY_SALE_SQLITE_STORAGE\nUnity=" + Application.unityVersion + ";SQLite=" + SqliteNative.Version + "\n");
            int checks = 0;
            void Check(bool pass, string label)
            {
                if (!pass) throw new InvalidDataException(label);
                checks++;
                log.AppendLine("PASS|" + label);
            }

            try
            {
                var catalog = MechanicsTransactions.Catalog();
                var pack = PrepareCase(root, "loose-pack", catalog, ValuationKind.LoosePart);
                VerifyCommitAndCopies(pack, catalog, Check, "loose pack");
                var tire = PrepareCase(root, "tire-unit", catalog, ValuationKind.LooseElement);
                VerifyCommitAndCopies(tire, catalog, Check, "individual tire unit");
                var engine = PrepareCase(root, "mounted-engine", catalog, ValuationKind.Engine);
                VerifyCommitAndCopies(engine, catalog, Check, "mounted engine with retained parts");
                var stored = PrepareCase(root, "stored-engine", catalog, ValuationKind.Engine, noCar: true);
                VerifyCommitAndCopies(stored, catalog, Check, "stored engine without car owner");
                VerifyRollbackAndRecovery(root, catalog, Check);
                VerifyDuplicateAndFence(root, catalog, Check);
                VerifySavedReservation(root, catalog, Check);
                VerifyShellAuthentication(root, catalog, Check);
                VerifyPreparedAgainstDurableWear(root, catalog, Check);
                log.AppendLine("RESULT|PASS|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                log.AppendLine("RESULT|FAIL|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
                log.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "S09E_INVENTORY_SALE_SQLITE_CHECKS.txt"), log.ToString(), Utf8);
                File.WriteAllText(Path.Combine(root, "status.txt"), log.ToString().Contains("RESULT|PASS") ? "PASS\n" : "FAIL\n", Utf8);
            }
        }

        // Focused S10c coverage. Keep the established S09e schema-7 runner above
        // intact while exercising the same authenticated sale against a migrated
        // schema-8 candidate using explicit authority APIs.
        public static void RunSchema8Standalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            const string flag = "--draglab-s10c-sale-storage-run";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run S10c schema-8 sale checks in a batch Editor outside play mode.");
            string run = Arg(args, flag);
            if (run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !run.StartsWith("schema8-inventory-sale-", StringComparison.Ordinal))
                throw new ArgumentException("Provide a unique schema8-inventory-sale-<run> name.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (!root.Replace('\\', '/').Contains("/reports/save-refactor/S10C/") || Directory.Exists(root))
                throw new IOException("S10c output must be a new reports/save-refactor/S10C/<run> folder.");
            Directory.CreateDirectory(root);
            var log = new StringBuilder("S10C_SCHEMA8_INVENTORY_SALE_SQLITE_STORAGE\nUnity=" + Application.unityVersion + ";SQLite=" + SqliteNative.Version + "\n");
            int checks = 0;
            void Check(bool pass, string label)
            {
                if (!pass) throw new InvalidDataException(label);
                checks++;
                log.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                var catalog = MechanicsTransactions.Catalog();
                foreach (var spec in new[] {
                    (Name: "mounted-engine", Kind: ValuationKind.Engine, NoCar: false),
                    (Name: "stored-engine", Kind: ValuationKind.Engine, NoCar: true),
                    (Name: "loose-set", Kind: ValuationKind.LoosePart, NoCar: false),
                    (Name: "loose-member", Kind: ValuationKind.LooseElement, NoCar: false) })
                {
                    var item = PrepareCase(root, spec.Name, catalog, spec.Kind, noCar: spec.NoCar, schema8: true);
                    VerifyCommitAndCopies(item, catalog, Check, "schema-8 " + spec.Name);
                }
                VerifySchema8StaleMountedEngineWitness(root, catalog, Check);
                VerifySchema8RollbackAndAcknowledgement(root, catalog, Check);
                VerifySaleAcrossSchema8Handoff(root, catalog, Check);
                log.AppendLine("RESULT|PASS|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                log.AppendLine("RESULT|FAIL|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
                log.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "S10C_SCHEMA8_INVENTORY_SALE_SQLITE_CHECKS.txt"), log.ToString(), Utf8);
                File.WriteAllText(Path.Combine(root, "status.txt"), log.ToString().Contains("RESULT|PASS") ? "PASS\n" : "FAIL\n", Utf8);
            }
        }

        static Case PrepareCase(string root, string name, MechanicalCatalog catalog, ValuationKind kind,
            bool noCar = false, bool conflictingHold = false, bool unrelatedHold = false, bool? holdEngineInstall = null,
            bool schema8 = false, bool schema7 = false)
        {
            string save = Path.Combine(root, name + ".sqlite3");
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261215u);
            owner.catalog = catalog;
            string asset;
            if (kind == ValuationKind.LoosePart)
            {
                var car = owner.cars.Single(item => item.instanceId == carId);
                asset = car.installed.slots.Single(item => AssemblyOperations.Parse(item.slot) == PartCategory.Tires).partInstanceId;
                PartOperations.Remove(owner, carId, PartCategory.Tires);
                var sold = owner.parts.Single(item => item.instanceId == asset);
                sold.condition.tires[0].health = .63f;
                sold.condition.tires[0].distanceM = 18765;
                sold.condition.tires[0].runningSeconds = 123;
            }
            else if (kind == ValuationKind.LooseElement)
            {
                var car = owner.cars.Single(item => item.instanceId == carId);
                var definition = catalog.parts.First(item => item.category == PartCategory.Tires && catalog.Fits(catalog.Spec(car.vehicleId), item));
                string role = InventoryUnits.Roles(owner, car, definition).First(item => item.IndexOf("tire", StringComparison.OrdinalIgnoreCase) >= 0);
                var unit = InventoryUnits.Buy(owner, carId, definition.id, role);
                var tire = (TireCondition)unit.element;
                tire.health = unrelatedHold ? .81f : .47f;
                tire.failed = !unrelatedHold;
                tire.failureReason = tire.failed ? "Fixture puncture" : "";
                tire.consumedLife = unrelatedHold ? .06 : .41;
                asset = unit.element.id;
            }
            else
            {
                var car = owner.cars.Single(item => item.instanceId == carId);
                asset = car.engineAssemblyId;
                if (noCar)
                {
                    SharedInventory.Move(owner, asset, InventoryKind.Storage, SharedInventory.Storage);
                    var chassisPolicy = ValuationPolicy.Defaults();
                    var chassis = Valuations.Capture(owner, catalog, chassisPolicy, ValuationKind.Chassis, car.chassisId,
                        "recycler", CartPreviewCharacterizationFixtures.FixedNowTicks);
                    PaidEconomy.Sell(owner, catalog, chassisPolicy, chassis, CartPreviewCharacterizationFixtures.FixedNowTicks);
                    owner.revision++;
                }
            }
            if (conflictingHold)
                CartReservations.Capture(owner, carId, new[] { new PartCartLine { action = CartAction.SellPart, assetId = asset, quantity = 1 } });
            if (unrelatedHold || holdEngineInstall.HasValue)
            {
                var car = owner.SelectedCar;
                var offer = owner.inventory.market.parts.SelectMany(stock => stock.definitions
                    .Select(id => (Stock: stock, Definition: catalog.Find(id))))
                    .First(entry => entry.Definition != null && entry.Stock.units > 0 &&
                        catalog.Fits(catalog.Spec(car.vehicleId), entry.Definition) &&
                        (!holdEngineInstall.HasValue || MechanicalCatalog.EngineSlot(entry.Definition.category) == holdEngineInstall.Value) &&
                        PartsMarket.Count(owner, car, entry.Definition) == 1);
                CartReservations.Capture(owner, carId, new[] { new PartCartLine
                    { action = CartAction.NewSet, definitionId = offer.Definition.id, quantity = 1, install = holdEngineInstall.HasValue } });
            }
            if (schema8) SqliteStateStore.PrepareSelectedSchema8();
            else if (schema7) SqliteStateStore.PrepareSelectedSchema7();
            else SqliteStateStore.PrepareSelectedSchema5();
            SqliteStateStore.WriteSelectedSchema4(save, SqliteStateStore.CaptureSchema4Legacy(owner, Application.version,
                selectedAuthorityVersion: schema8 || schema7 ? SqliteStateStore.SelectedSchema7Version : SqliteStateStore.SelectedSchema5Version));
            SqliteStateStore.DrainBackups();
            if (schema8)
            {
                using (var db = new SqliteNative(save, create: false))
                    if (db.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                        throw new IOException("Schema-8 sale fixture could not leave WAL mode before migration.");
                SqliteStateStore.MigrateSchema7Copy(save, catalog, "vehicle-purchase-stage");
                File.WriteAllText(save + SqliteStateStore.SelectedSchema8AuthoritySuffix, "8", Utf8);
            }
            var migrated = schema8 ? SqliteStateStore.ReadSelectedSchema8(save, catalog) : SqliteStateStore.ReadSelectedAuthority(save, catalog);
            owner = migrated.LoadedProfile;
            var engine = kind == ValuationKind.Engine ? owner.engines.Single(item => item.instanceId == asset) : null;
            string mountedCar = engine != null && !string.IsNullOrEmpty(engine.parentVehicleId) ? engine.parentVehicleId : null;
            var bindings = mountedCar == null ? engine?.slots : owner.cars.Single(item => item.instanceId == mountedCar).installed.slots;
            string[] retain = bindings?.Where(item => AssemblyOperations.Parse(item.slot) == PartCategory.Pistons)
                .Select(item => item.partInstanceId).ToArray();
            long issued = Math.Max(DateTime.UtcNow.Ticks, checked(owner.lastEconomyUtcTicks + 2048));
            var policy = ValuationPolicy.Defaults();
            var quote = InventorySaleQuote.Capture(owner, catalog, policy, kind, asset,
                kind == ValuationKind.LooseElement ? "recycler" : kind == ValuationKind.Engine ? "builder" : "wholesale", issued,
                retain, reservations: ReservedBuildContext.FromCreatedJobs(owner, owner.business?.jobs));
            var transition = InventorySaleTransition.Prepare(owner, catalog, policy, quote, issued + 1);
            string slot = schema8 ? "s10c-schema8-storage" : "s09e-storage";
            var binding = new TypedSaveSlotBinding(save, slot, migrated.Generation);
            var request = CheckoutBaselineRequest.FromInventorySale(transition);
            var baseline = SqliteStateStore.ReadCheckoutBaseline(binding, migrated.OwnerReceipt, request);
            string digest;
            using (var db = new SqliteNative(save, true)) digest = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
            var command = TypedInventorySaleReceipt.Prepare(transition, baseline, (schema8 ? "s10c-schema8-" : "s09e-") + name);
            return new Case { Save = save, Slot = slot, Asset = asset, Car = mountedCar, Engine = kind == ValuationKind.Engine ? asset : null, Schema8 = schema8,
                Loaded = migrated, Owner = owner, Binding = binding, Transition = transition, Command = command,
                Baseline = baseline, BeforeDigest = digest, Accepted = issued + 1 };
        }

        static void VerifyCommitAndCopies(Case item, MechanicalCatalog catalog, Action<bool,string> check, string label)
        {
            var prepared = new InventorySaleOwnerPublication(item.Owner, item.Transition);
            check(prepared.MatchesLive(item.Owner), label + " can prepare a matching in-memory publication");
            var outcome = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted);
            check(outcome.Status == TypedCheckoutCommitStatus.Committed && outcome.DurableCommit == item.Loaded.Commit + 1,
                label + " commits exactly one durable owner revision / " + outcome.Error);
            SqliteStateStore.DrainBackups();
            string backup = item.Save + ".bak";
            foreach (string path in new[] { item.Save, backup })
            {
                var reopened = ReadProfile(item, path, catalog);
                check(reopened.economyReceipts.Any(row => row.id == item.Transition.ReceiptId && row.operation == "Sell " + item.Transition.Kind &&
                    row.target == item.Asset && row.cashAfter == row.cashBefore + item.Transition.Changes.CashDelta),
                    label + " exact typed economy receipt reopens from " + Path.GetFileName(path));
                if (item.Transition.Kind == ValuationKind.Engine)
                {
                    check(!reopened.engines.Any(engine => engine.instanceId == item.Asset), label + " sold engine root is retired");
                    var retained = reopened.parts.Where(part => part.location == PartLocation.Inventory)
                        .SelectMany(part => part.ItemIds).ToHashSet(StringComparer.Ordinal);
                    check(item.Transition.RetainedIds.Count > 0 && item.Transition.RetainedIds.All(retained.Contains),
                        label + " retains the exact part and every member identity");
                    var remaining = reopened.parts.SelectMany(part => part.ItemIds).ToHashSet(StringComparer.Ordinal);
                    check(!item.Transition.DisposedIds.Any(remaining.Contains), label + " removes all sold hardware");
                    if (item.Owner.cars.Count == 0) check(reopened.cars.Count == 0, "engine sale works without any owned chassis");
                    if (item.Car != null)
                    {
                        var car = reopened.cars.Single(value => value.instanceId == item.Car);
                        check(string.IsNullOrEmpty(car.engineAssemblyId) && item.Transition.MountedCarId == item.Car,
                            label + " detaches only the sold engine from its original chassis");
                    }
                    if (item.Schema8)
                    {
                        using var db = new SqliteNative(path, true, create: false);
                        check(db.Scalar("SELECT COUNT(*) FROM owners WHERE id=?", item.Asset) == "0" &&
                            db.Scalar("SELECT COUNT(*) FROM owned_engine_core WHERE engine_id=?", item.Asset) == "0" &&
                            db.Scalar("SELECT COUNT(*) FROM engine_placements WHERE engine_id=?", item.Asset) == "0",
                            label + " deletes the authenticated engine owner core and dependent placement rows");
                        if (item.Car != null)
                        {
                            var expected = item.Baseline.Find(TypedGarageRecords.CarTable, item.Car);
                            check(expected != null && db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family=? AND record_key=?",
                                TypedGarageRecords.CarTable, item.Car) == expected.HashHex(),
                                label + " keeps the retained car's exact authenticated core including all fuel values");
                        }
                    }
                }
                else
                {
                    check(reopened.inventory.dealer.Any(value => value.Id == item.Asset), label + " exact sold physical identity enters dealer inventory");
                    if (item.Transition.Kind == ValuationKind.LoosePart)
                    {
                        var expected = item.Owner.parts.Single(value => value.instanceId == item.Asset);
                        var actual = reopened.inventory.dealer.Single(value => value.Id == item.Asset).part;
                        check(actual != null && actual.definitionId == expected.definitionId && actual.condition.tires.Length == 4 &&
                            actual.ItemIds.SequenceEqual(expected.ItemIds) &&
                            actual.condition.tires[0].health == expected.condition.tires[0].health &&
                            actual.condition.tires[0].distanceM == expected.condition.tires[0].distanceM &&
                            actual.condition.tires[0].runningSeconds == expected.condition.tires[0].runningSeconds,
                            "loose pack dealer entry keeps exact identity and condition");
                    }
                    else
                    {
                        var unit = reopened.inventory.dealer.Single(value => value.Id == item.Asset).unit;
                        check(unit?.element is TireCondition tire && tire.id == item.Asset && tire.health == .47f &&
                            tire.failed && tire.failureReason == "Fixture puncture" && tire.consumedLife == .41,
                            "individual tire dealer entry keeps concrete type, identity, fault and condition");
                    }
                }
                if (item.Schema8)
                {
                    using var db = new SqliteNative(path, true, create: false);
                    check(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE save_slot=? AND reset_generation=? AND operation_id=?",
                            item.Slot, item.Loaded.Generation.ToString(CultureInfo.InvariantCulture), item.Command.OperationId) == "1" &&
                        db.Scalar("SELECT COUNT(*) FROM economy_receipts WHERE id=?", item.Transition.ReceiptId) == "1",
                        label + " persists exactly one authenticated operation and payout row");
                    var untouched = item.Owner.parts.Where(part => !item.Transition.DisposedIds.Contains(part.instanceId) &&
                        !item.Transition.RetainedIds.Contains(part.instanceId)).SelectMany(part => part.ItemIds).ToArray();
                    check(untouched.All(id => reopened.parts.SelectMany(part => part.ItemIds).Contains(id)),
                        label + " preserves every unrelated owned part and member identity");
                }
            }
            using (var db = new SqliteNative(item.Save, true))
                check(db.Scalar("PRAGMA integrity_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0,
                    label + " primary passes SQLite structural and ownership checks");
            VerifyPublishedOwner(item, prepared, ReadProfile(item, item.Save, catalog), check, label);
        }

        static PlayerProfile ReadProfile(Case item, string path, MechanicalCatalog catalog)
            => item.Schema8 ? SqliteStateStore.ReadSelectedSchema8(path, catalog).LoadedProfile
                : SqliteStateStore.ReadSelectedAuthority(path, catalog).LoadedProfile;

        static void VerifySaleAcrossSchema8Handoff(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var paid = PrepareCase(root, "predecessor-paid", catalog, ValuationKind.Engine, schema7: true);
            VerifyCommitAndCopies(paid, catalog, check, "active schema-7 engine sale");
            var migrated = SqliteStateStore.InstallSelectedSchema8(paid.Save, catalog);
            var replay = SqliteStateStore.ReconcileInventorySale(paid.Command);
            check(replay.Status == TypedCheckoutCommitStatus.Replayed && replay.DurableCommit == migrated.Commit &&
                migrated.LoadedProfile.cash == paid.Command.EconomyAfter.ReadInt64("cash") &&
                migrated.LoadedProfile.economyReceipts.Count(row => row.id == paid.Transition.ReceiptId) == 1,
                "schema-8 handoff retains a committed predecessor engine sale and replays its original payout receipt / " + replay.Error);
            SqliteStateStore.DrainBackups();

            var uncommitted = PrepareCase(root, "predecessor-quote", catalog, ValuationKind.Engine, schema7: true);
            var before = SqliteStateStore.InstallSelectedSchema8(uncommitted.Save, catalog);
            var unmatched = SqliteStateStore.CommitInventorySale(uncommitted.Command, () => uncommitted.Accepted);
            var after = SqliteStateStore.ReadSelectedSchema8Primary(uncommitted.Save, catalog);
            check(unmatched.Status == TypedCheckoutCommitStatus.OutcomeUnknown && unmatched.Error.Contains("new quote") &&
                after.Commit == before.Commit && after.LoadedProfile.cash == before.LoadedProfile.cash &&
                after.LoadedProfile.engines.Any(engine => engine.instanceId == uncommitted.Asset),
                "uncommitted predecessor engine quote cannot retire schema-8 hardware without typed proof / " + unmatched.Error);
        }

        static void VerifySchema8RollbackAndAcknowledgement(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var rollback = PrepareCase(root, "rollback", catalog, ValuationKind.Engine, schema8: true);
            SqliteStateStore.FailureInjection = label => { if (label == "inventory-sale:before-commit") throw new IOException("Injected schema-8 rollback"); };
            TypedCheckoutWriteOutcome rejected;
            try { rejected = SqliteStateStore.CommitInventorySale(rollback.Command, () => rollback.Accepted); }
            finally { SqliteStateStore.FailureInjection = null; }
            var afterRollback = SqliteStateStore.ReadSelectedSchema8(rollback.Save, catalog);
            check(rejected.Status == TypedCheckoutCommitStatus.Rejected && rejected.OwnerUnchanged &&
                afterRollback.Commit == rollback.Loaded.Commit && afterRollback.LoadedProfile.cash == rollback.Owner.cash &&
                !afterRollback.LoadedProfile.economyReceipts.Any(row => row.id == rollback.Transition.ReceiptId) &&
                afterRollback.LoadedProfile.cars.Single(car => car.instanceId == rollback.Car).engineAssemblyId == rollback.Engine,
                "schema-8 pre-commit failure restores the mounted engine, payout, receipt and owner clock exactly");
            using (var db = new SqliteNative(rollback.Save, true, create: false))
                check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == rollback.BeforeDigest &&
                    db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE save_slot=? AND reset_generation=? AND operation_id=?",
                        rollback.Slot, rollback.Loaded.Generation.ToString(CultureInfo.InvariantCulture), rollback.Command.OperationId) == "0",
                    "schema-8 rollback restores the exact authenticated digest and leaves no operation receipt");

            var acknowledged = PrepareCase(root, "lost-ack", catalog, ValuationKind.Engine, schema8: true);
            SqliteStateStore.FailureInjection = label => { if (label == "inventory-sale:after-commit") throw new IOException("Injected schema-8 lost acknowledgement"); };
            TypedCheckoutWriteOutcome unknown;
            try { unknown = SqliteStateStore.CommitInventorySale(acknowledged.Command, () => acknowledged.Accepted); }
            finally { SqliteStateStore.FailureInjection = null; }
            SqliteStateStore.Invalidate();
            var replay = SqliteStateStore.ReconcileInventorySale(acknowledged.Command);
            check(unknown.Status == TypedCheckoutCommitStatus.OutcomeUnknown && replay.Status == TypedCheckoutCommitStatus.Replayed &&
                replay.DurableCommit == acknowledged.Loaded.Commit + 1,
                "schema-8 lost acknowledgement reconciles from its exact authenticated receipt");
            SqliteStateStore.DrainBackups();
            var primary = SqliteStateStore.ReadSelectedSchema8(acknowledged.Save, catalog);
            var backup = SqliteStateStore.ReadSelectedSchema8(acknowledged.Save + ".bak", catalog);
            check(primary.Commit == backup.Commit && primary.LoadedProfile.cash == backup.LoadedProfile.cash &&
                primary.LoadedProfile.economyReceipts.Count(row => row.id == acknowledged.Transition.ReceiptId) == 1 &&
                backup.LoadedProfile.economyReceipts.Count(row => row.id == acknowledged.Transition.ReceiptId) == 1,
                "schema-8 backup refresh contains the same one-time sale payout and commit");
        }

        static void VerifySchema8StaleMountedEngineWitness(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var item = PrepareCase(root, "stale-engine-witness", catalog, ValuationKind.Engine, schema8: true);
            if (item.Car == null) throw new InvalidDataException("Stale-witness fixture requires a mounted engine.");
            using (var db = new SqliteNative(item.Save, create: false))
            using (var update = db.Prepare("UPDATE owned_car_core SET fuel_flow_bits=fuel_flow_bits+1 WHERE car_id=?"))
            {
                update.Execute(item.Car);
                check(db.Scalar("SELECT changes()") == "1", "stale sale fixture changed one retained car core");
            }
            var outcome = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted);
            using (var db = new SqliteNative(item.Save, true, create: false))
                check(outcome.Status == TypedCheckoutCommitStatus.OutcomeUnknown && outcome.Error.Contains("owned_car_core") &&
                    db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == item.Loaded.Commit.ToString(CultureInfo.InvariantCulture) &&
                    db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE save_slot=? AND reset_generation=? AND operation_id=?",
                        item.Slot, item.Loaded.Generation.ToString(CultureInfo.InvariantCulture), item.Command.OperationId) == "0" &&
                    db.Scalar("SELECT COUNT(*) FROM owners WHERE id=? AND kind='engine'", item.Engine) == "1",
                    "schema-8 mounted sale refuses a changed retained-car fuel witness before paying or retiring the engine");
        }

        static void VerifyPublishedOwner(Case item, InventorySaleOwnerPublication prepared, PlayerProfile durable,
            Action<bool, string> check, string label)
        {
            var owner = item.Owner;
            var unrelated = owner.parts.FirstOrDefault(part => !item.Transition.DisposedIds.Contains(part.instanceId) &&
                !item.Transition.RetainedIds.Contains(part.instanceId));
            var liveParts = owner.parts;
            var liveCars = owner.cars;
            var priorRevision = owner.revision;
            var priorCommit = owner.storageCommit;
            if (item.Transition.PartsBefore.Count > 0)
            {
                string affectedId = item.Transition.PartsBefore[0].InstanceId.ExistingId;
                var condition = owner.parts.Single(part => part.instanceId == affectedId).condition;
                var original = condition.distanceM;
                condition.distanceM += 20;
                check(!prepared.MatchesLive(owner), label + " rejects same-revision condition drift before publication");
                condition.distanceM = original;
            }

            prepared.Apply();
            check(ReferenceEquals(liveParts, owner.parts) && ReferenceEquals(liveCars, owner.cars) &&
                (unrelated == null || owner.parts.Contains(unrelated)) && owner.revision == priorRevision &&
                owner.storageCommit == priorCommit, label + " publishes narrowly and leaves version clocks to the owner lease");
            var receipt = owner.economyReceipts.Single(row => row.id == item.Transition.ReceiptId);
            var savedReceipt = durable.economyReceipts.Single(row => row.id == receipt.id);
            check(owner.cash == durable.cash && owner.lastEconomyUtcTicks == durable.lastEconomyUtcTicks &&
                receipt.disposed.SequenceEqual(savedReceipt.disposed) && receipt.retained.SequenceEqual(savedReceipt.retained) &&
                owner.parts.SelectMany(part => part.ItemIds).SequenceEqual(durable.parts.SelectMany(part => part.ItemIds)) &&
                owner.looseEngineElements.Select(unit => unit.element.id).SequenceEqual(durable.looseEngineElements.Select(unit => unit.element.id)) &&
                owner.inventory.dealer.Select(stock => stock.Id).SequenceEqual(durable.inventory.dealer.Select(stock => stock.Id)) &&
                owner.engines.Select(engine => engine.instanceId).SequenceEqual(durable.engines.Select(engine => engine.instanceId)) &&
                owner.cars.Select(car => car.engineAssemblyId ?? "").SequenceEqual(durable.cars.Select(car => car.engineAssemblyId ?? "")),
                label + " publishes the same assets and payout as the authenticated save");
        }

        static void VerifyRollbackAndRecovery(string root, MechanicalCatalog catalog, Action<bool,string> check)
        {
            var item = PrepareCase(root, "rollback-recovery", catalog, ValuationKind.Engine);
            SqliteStateStore.FailureInjection = stage => { if (stage == "inventory-sale:after-state-rows") throw new IOException("injected rollback"); };
            TypedCheckoutWriteOutcome failed;
            try { failed = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted); }
            finally { SqliteStateStore.FailureInjection = null; }
            check(failed.Status == TypedCheckoutCommitStatus.Rejected && failed.OwnerUnchanged,
                "failure after sale rows rolls transaction back with owner unchanged");
            using (var db = new SqliteNative(item.Save, true))
                check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == item.BeforeDigest &&
                    db.Scalar("SELECT COUNT(*) FROM economy_receipts WHERE id=?", item.Transition.ReceiptId) == "0" &&
                    db.Scalar("SELECT 1 FROM state_records WHERE collection='$/engines' AND record_key=?", "id:" + item.Engine) == "1",
                    "rollback leaves the exact baseline digest and engine header without a sale receipt");
            SqliteStateStore.FailureInjection = stage => { if (stage == "inventory-sale:after-commit") throw new IOException("lost sale acknowledgement"); };
            TypedCheckoutWriteOutcome unknown;
            try { unknown = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted); }
            finally { SqliteStateStore.FailureInjection = null; }
            check(unknown.Status == TypedCheckoutCommitStatus.OutcomeUnknown, "lost acknowledgement after COMMIT is reported unknown");
            var recovered = SqliteStateStore.ReconcileInventorySale(item.Command);
            check(recovered.Status == TypedCheckoutCommitStatus.Replayed && recovered.DurableCommit == item.Loaded.Commit + 1,
                "recovery authenticates the exact sale receipt without applying a second credit");
            SqliteStateStore.DrainBackups();
            foreach (string path in new[] { item.Save, item.Save + ".bak" })
            {
                var profile = SqliteStateStore.ReadSelectedAuthority(path, catalog).LoadedProfile;
                check(profile.economyReceipts.Count(row => row.id == item.Transition.ReceiptId) == 1 &&
                    profile.cash == item.Transition.Changes.CashAfter &&
                    profile.engines.All(engine => engine.instanceId != item.Engine),
                    "recovered engine sale is present exactly once after reopen: " + Path.GetFileName(path));
            }
        }

        static void VerifySavedReservation(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var conflict = PrepareCase(root, "reserved-sale-asset", catalog, ValuationKind.LoosePart, conflictingHold: true);
            var rejected = SqliteStateStore.CommitInventorySale(conflict.Command, () => conflict.Accepted);
            check(rejected.Status == TypedCheckoutCommitStatus.Rejected && rejected.OwnerUnchanged &&
                rejected.Error.Contains("reserved in a cart"), "a competing exact saved cart asset rejects the direct sale");
            var unchanged = SqliteStateStore.ReadSelectedAuthority(conflict.Save, catalog).LoadedProfile;
            check(unchanged.cash == conflict.Owner.cash && unchanged.parts.Any(part => part.instanceId == conflict.Asset) &&
                CartReservations.Matches(unchanged, conflict.Owner.inventory.cart.carId, conflict.Owner.inventory.cart.lines),
                "a conflicting cart leaves the part, cash and exact reserved row unchanged");

            var independent = PrepareCase(root, "unrelated-stock-hold", catalog, ValuationKind.LooseElement, unrelatedHold: true);
            var outcome = SqliteStateStore.CommitInventorySale(independent.Command, () => independent.Accepted);
            check(outcome.Status == TypedCheckoutCommitStatus.Committed && independent.Command.EconomyReceipt.CashAfter >
                independent.Command.EconomyReceipt.CashBefore, "an unrelated stock reservation permits a positive-price direct unit sale / " + outcome.Error);
            SqliteStateStore.DrainBackups();
            var hold = independent.Owner.inventory.cart;
            foreach (string path in new[] { independent.Save, independent.Save + ".bak" })
            {
                var profile = SqliteStateStore.ReadSelectedAuthority(path, catalog).LoadedProfile;
                check(CartReservations.Matches(profile, hold.carId, hold.lines) &&
                    profile.inventory.cart.supply.Select(row => (row.definitionId, row.units))
                        .SequenceEqual(hold.supply.Select(row => (row.definitionId, row.units))) &&
                    profile.inventory.market.parts.Select(row => row.units)
                        .SequenceEqual(independent.Owner.inventory.market.parts.Select(row => row.units)),
                    "unrelated hold and stock quantities survive the sale in " + Path.GetFileName(path));
            }

            var engineFit = PrepareCase(root, "held-engine-install", catalog, ValuationKind.Engine, holdEngineInstall: true);
            var blocked = SqliteStateStore.CommitInventorySale(engineFit.Command, () => engineFit.Accepted);
            check(blocked.Status == TypedCheckoutCommitStatus.Rejected && blocked.OwnerUnchanged &&
                blocked.Error.Contains("reserved in a cart"),
                "a saved install targeting the mounted engine blocks disposal without naming an owned part");
            var pendingFit = engineFit.Owner.inventory.cart;
            check(engineFit.Transition.ConflictsWithCart(pendingFit.carId, pendingFit.lines, _ => null) &&
                !engineFit.Transition.ConflictsWithCart("another-car", pendingFit.lines, _ => null),
                "a live install only conflicts when its destination car would lose the engine");

            var engineProduct = pendingFit.lines.Single().definitionId;
            var move = new PartCartLine { action = CartAction.Move, assetId = "loose-engine-part",
                destination = InventoryKind.Car, destinationId = engineFit.Car };
            check(engineFit.Transition.ConflictsWithCart("another-car", new[] { move }, _ => engineProduct),
                "a planned move to the mounted engine blocks disposal even from another car's cart");

            var chassisFit = PrepareCase(root, "held-chassis-install", catalog, ValuationKind.Engine, holdEngineInstall: false);
            var allowed = SqliteStateStore.CommitInventorySale(chassisFit.Command, () => chassisFit.Accepted);
            check(allowed.Status == TypedCheckoutCommitStatus.Committed, "a chassis-only installation does not block an engine sale / " + allowed.Error);
            var reopened = SqliteStateStore.ReadSelectedAuthority(chassisFit.Save, catalog).LoadedProfile;
            var chassisHold = chassisFit.Owner.inventory.cart;
            check(CartReservations.Matches(reopened, chassisHold.carId, chassisHold.lines),
                "the chassis installation remains reserved after engine sale");
        }

        static void VerifyDuplicateAndFence(string root, MechanicalCatalog catalog, Action<bool,string> check)
        {
            var item = PrepareCase(root, "duplicate-sale", catalog, ValuationKind.LoosePart);
            var policy = ValuationPolicy.Defaults();
            var alternative = InventorySaleQuote.Capture(item.Owner, catalog, policy, item.Transition.Kind,
                item.Asset, "recycler", item.Accepted - 1);
            var alternateTransition = InventorySaleTransition.Prepare(item.Owner, catalog, policy, alternative, item.Accepted);
            var mismatch = TypedInventorySaleReceipt.Prepare(alternateTransition, item.Baseline, item.Command.OperationId);
            var first = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted);
            var duplicate = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted);
            check(first.Status == TypedCheckoutCommitStatus.Committed && duplicate.Status == TypedCheckoutCommitStatus.Replayed &&
                duplicate.DurableCommit == first.DurableCommit, "duplicate operation ID replays the original sale receipt");
            var conflict = SqliteStateStore.CommitInventorySale(mismatch, () => item.Accepted);
            check(conflict.Status == TypedCheckoutCommitStatus.IntentMismatch, "same operation ID for a different buyer and quote is rejected");

            var current = SqliteStateStore.ReadSelectedAuthority(item.Save, catalog).LoadedProfile;
            SqliteStateStore.WriteSchema4Legacy(item.Save, SqliteStateStore.CaptureSchema4Legacy(current, Application.version,
                selectedAuthorityVersion: SqliteStateStore.SelectedSchema5Version));
            SqliteStateStore.DrainBackups();
            var replay = SqliteStateStore.ReconcileInventorySale(item.Command);
            check(replay.Status == TypedCheckoutCommitStatus.Replayed && replay.DurableCommit > duplicate.DurableCommit,
                "the original sale still replays after an ordinary save advances the owner");

            var before = PrepareCase(root, "baseline-reconcile", catalog, ValuationKind.LoosePart);
            var expired = SqliteStateStore.CommitInventorySale(before.Command, () => before.Transition.ExpiresUtcTicks);
            check(expired.Status == TypedCheckoutCommitStatus.Rejected && expired.OwnerUnchanged &&
                expired.Error.Contains("execution window"), "a delayed worker cannot execute an expired quote");
            SqliteStateStore.FailureInjection = stage => { if (stage == "inventory-sale:after-state-rows") throw new IOException("rollback"); };
            try { SqliteStateStore.CommitInventorySale(before.Command, () => before.Accepted); }
            finally { SqliteStateStore.FailureInjection = null; }
            var absent = SqliteStateStore.ReconcileInventorySale(before.Command);
            check(absent.Status == TypedCheckoutCommitStatus.Rejected && absent.OwnerUnchanged,
                "absent exact receipt at exact baseline is proven not committed");
            SqliteStateStore.WriteSchema4Legacy(before.Save, SqliteStateStore.CaptureSchema4Legacy(before.Owner, Application.version,
                selectedAuthorityVersion: SqliteStateStore.SelectedSchema5Version));
            SqliteStateStore.DrainBackups();
            var advanced = SqliteStateStore.ReconcileInventorySale(before.Command);
            check(advanced.Status == TypedCheckoutCommitStatus.OutcomeUnknown || advanced.Status == TypedCheckoutCommitStatus.Rejected && !advanced.OwnerUnchanged,
                "advanced owner without exact receipt is never reported as a clean baseline rollback");
        }

        static void VerifyShellAuthentication(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var item = PrepareCase(root, "retired-shell-fence", catalog, ValuationKind.Engine);
            using (var db = new SqliteNative(item.Save, create: false))
            using (var change = db.Prepare("UPDATE state_records SET payload=payload || ' ' WHERE collection='$/engines' AND record_key=?"))
                change.Execute("id:" + item.Engine);
            var outcome = SqliteStateStore.CommitInventorySale(item.Command, () => item.Accepted);
            using (var db = new SqliteNative(item.Save, true))
                check(outcome.Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                    outcome.Error.Contains("failed authentication") &&
                    db.Scalar("SELECT cash FROM profile_economy WHERE singleton=1") == item.Owner.cash.ToString(CultureInfo.InvariantCulture) &&
                    db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE operation_id=?", item.Command.OperationId) == "0",
                    "altered engine header blocks the sale before cash or receipt can change");
        }

        static void VerifyPreparedAgainstDurableWear(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var item = PrepareCase(root, "same-revision-wear", catalog, ValuationKind.LoosePart);
            var tire = item.Owner.parts.Single(part => part.instanceId == item.Asset).condition.tires[0];
            tire.health -= .1f;
            var policy = ValuationPolicy.Defaults();
            var quote = InventorySaleQuote.Capture(item.Owner, catalog, policy, ValuationKind.LoosePart, item.Asset,
                "wholesale", item.Accepted - 1);
            var sale = InventorySaleTransition.Prepare(item.Owner, catalog, policy, quote, item.Accepted);
            bool blocked = false;
            try { TypedInventorySaleReceipt.Prepare(sale, item.Baseline, item.Command.OperationId); }
            catch (InvalidDataException error) { blocked = error.Message.Contains("part_members"); }
            check(blocked, "a quote for same-revision live wear cannot pay against different durable tire condition");
        }

        static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            if (i < 0 || i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])) throw new ArgumentException("Missing " + name + " value.");
            return args[i + 1];
        }
    }
}
#endif
