#if UNITY_EDITOR
using System;
using System.Collections.Generic;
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
    public static class Schema8CartHoldChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            var args = Environment.GetCommandLineArgs();
            const string flag = "--draglab-s10c-schema8-hold-run", prefix = "schema8-hold-";
            int i = Array.IndexOf(args, flag);
            string run = i >= 0 && i + 1 < args.Length ? args[i + 1] : "";
            if (!Application.isBatchMode || !args.Contains("-batchmode") || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run cart hold checks in batch Editor outside play mode.");
            if (!run.StartsWith(prefix, StringComparison.Ordinal) || run.Length <= prefix.Length || run.Length > 64 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide " + flag + " " + prefix + "<id>.");
            string parent = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C"));
            string root = Path.GetFullPath(Path.Combine(parent, run));
            if (!root.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(root))
                throw new IOException("Choose a new S10C hold output directory.");
            Directory.CreateDirectory(root);
            var log = new StringBuilder("S10C_SCHEMA8_CART_HOLD\nUnity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version + "\n");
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
                var catalog = MechanicsTransactions.Catalog();
                Verify(root, catalog, false, Check);
                Verify(root, catalog, true, Check);
                VerifyExpiredRelease(root, catalog, Check);
                log.AppendLine("RESULT|PASS|assertions=" + count.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                log.AppendLine("RESULT|FAIL|assertions=" + count.ToString(CultureInfo.InvariantCulture));
                log.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), log.ToString(), Utf8);
            }
        }

        static PlayerProfile NewProfile(MechanicalCatalog catalog, int seed)
        {
            var p = PlayerProfile.NewGame(638000000000000000L);
            p.catalog = catalog;
            p.cash = 100000000;
            p.reputation = 100000;
            VehicleListings.Initialize(p, catalog, seed);
            MechanicsOwnership.Ensure(p, catalog);
            return p;
        }

        static void Verify(string root, MechanicalCatalog catalog, bool predecessor, Action<bool, string> check)
        {
            string path = Path.Combine(root, predecessor ? "handoff.sqlite3" : "hold.sqlite3");
            var owner = NewProfile(catalog, 18746531);
            var starter = owner.vehicleStock.listings.First(x => x.firstStarter);
            string carId = VehicleCollection.Buy(owner, catalog, starter);
            var target = owner.cars.Single(car => car.instanceId == carId);
            string selection = carId;
            if (!predecessor)
            {
                var definitionAsset = Resources.LoadAll<VehicleDefinition>("Data/Vehicles")
                    .Single(vehicle => vehicle.spec.id == target.vehicleId);
                selection = VehicleCollection.Buy(owner, catalog, new VehicleOffer
                {
                    model = target.vehicleId, price = 1, stock = definitionAsset.CreateStockTune(), paint = "#FFFFFF"
                });
                VehicleCollection.Select(owner, selection);
            }
            owner.cash = 1000000;
            var definition = catalog.Find(catalog.Id(target.vehicleId, PartCategory.Brakes));
            var stock = PartsMarket.Stock(owner, definition);
            if (stock == null)
            {
                stock = new NewPartStock { definitions = new List<string> { definition.id }, discovered = true, deliveryPercent = 8 };
                owner.inventory.market.parts.Add(stock);
                owner.inventory.market.index = null;
            }
            stock.units = 2;
            stock.initialUnits = Math.Max(stock.initialUnits, 2);
            var used = owner.inventory.dealer.First(x => x.Id != null);
            var initialRows = new[]
            {
                new PartCartLine { action = CartAction.NewSet, definitionId = definition.id, quantity = 1 },
                new PartCartLine { action = CartAction.BuyUsed, assetId = used.Id, quantity = 1 }
            };
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(owner, Application.version, null,
                SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
            TypedCartHoldWrite write7 = null;
            TypedCartHoldWriteOutcome unknown7 = null;
            TypedCartHoldWrite clear7 = null;
            TypedCartHoldWriteOutcome rolled7 = null;
            if (predecessor)
            {
                var before7 = SqliteStateStore.ReadSelectedSchema7(path, catalog);
                before7.LoadedProfile.catalog = catalog;
                var binding7 = new TypedSaveSlotBinding(path, "s10c-hold", before7.Generation);
                write7 = Prepare(before7, binding7, carId, initialRows, legacy: true);
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "cart-hold:after-commit") throw new IOException("Lost schema-7 hold acknowledgement.");
                };
                try { unknown7 = SqliteStateStore.CommitCartHold(write7); }
                finally { SqliteStateStore.FailureInjection = null; }
                check(unknown7.Status == TypedCartHoldWriteStatus.Unknown, "Schema-7 hold loses acknowledgement after commit");
                var committed7 = SqliteStateStore.ReadSelectedSchema7(path, catalog);
                committed7.LoadedProfile.catalog = catalog;
                clear7 = Prepare(committed7, binding7, carId, Array.Empty<PartCartLine>(), legacy: true);
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "cart-hold:before-commit") throw new IOException("Roll back predecessor clear.");
                };
                try { rolled7 = SqliteStateStore.CommitCartHold(clear7); }
                finally { SqliteStateStore.FailureInjection = null; }
                check(rolled7.Status == TypedCartHoldWriteStatus.RolledBack, "Schema-7 clear rolls back before handoff");
                SqliteStateStore.DrainBackups();
            }
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            var loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            loaded.LoadedProfile.catalog = catalog;
            var binding = new TypedSaveSlotBinding(path, "s10c-hold", loaded.Generation);
            if (predecessor)
            {
                var tampered = new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, unknown7.ExpectedOwner,
                    unknown7.NextOwner, unknown7.Error, unknown7.BeforeDigest, "invalid-digest",
                    unknown7.BeforeHoldRows, unknown7.NextHoldRows);
                check(SqliteStateStore.ReconcileCartHold(write7, tampered).Status != TypedCartHoldWriteStatus.Committed,
                    "Handoff refuses a tampered predecessor digest");
                var replay = SqliteStateStore.ReconcileCartHold(write7, unknown7);
                check(replay.Status == TypedCartHoldWriteStatus.Committed,
                    "Schema-7 committed lost acknowledgement reconciles after schema-8 handoff / " + replay.Error);
                var rolledUnknown = new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                    rolled7.ExpectedOwner, rolled7.NextOwner, rolled7.Error, rolled7.BeforeDigest,
                    rolled7.NextDigest, rolled7.BeforeHoldRows, rolled7.NextHoldRows);
                check(SqliteStateStore.ReconcileCartHold(clear7, rolledUnknown).Status == TypedCartHoldWriteStatus.RolledBack,
                    "Schema-7 rolled-back clear reconciles after schema-8 handoff");
                VerifyRetainedMutation(root, path, catalog, loaded, write7, unknown7, check);
                check(CartReservations.HoldsUsed(loaded.LoadedProfile, used.Id) &&
                    loaded.LoadedProfile.inventory.cart.supply.Count > 0,
                    "Committed predecessor hold and exact supply survive schema-8 handoff");
                return;
            }
            var p = loaded.LoadedProfile;
            check(p.selectedOwnedVehicleId == selection && selection != carId, "Reservation targets an inspected car without changing the garage selection");
            var selectedFuel = p.cars.Single(car => car.instanceId == carId).fuel;
            long fuelBits = BitConverter.DoubleToInt64Bits(selectedFuel.litres);
            int cash = loaded.LoadedProfile.cash;
            var write = Prepare(loaded, binding, carId, initialRows);
            string original = Fingerprint(path);
            double originalLitres = selectedFuel.litres;
            selectedFuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(originalLitres) ^ 1L);
            TypedCartHoldWrite staleFuel;
            try { staleFuel = Prepare(loaded, binding, carId, initialRows); }
            finally { selectedFuel.litres = originalLitres; }
            check(SqliteStateStore.CommitCartHold(staleFuel).Status != TypedCartHoldWriteStatus.Committed &&
                Fingerprint(path) == original, "One-bit stale reviewed fuel cannot write a hold");
            VehicleCollection.Select(p, carId);
            TypedCartHoldWrite staleSelection;
            try { staleSelection = Prepare(loaded, binding, carId, initialRows); }
            finally { VehicleCollection.Select(p, selection); }
            check(SqliteStateStore.CommitCartHold(staleSelection).Status == TypedCartHoldWriteStatus.Stale &&
                Fingerprint(path) == original, "An unstored selection cannot authorize a cart hold at the same revision");
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "cart-hold:before-commit") throw new IOException("Abort hold before commit.");
            };
            TypedCartHoldWriteOutcome rolled;
            try { rolled = SqliteStateStore.CommitCartHold(write); }
            finally { SqliteStateStore.FailureInjection = null; }
            check(rolled.Status == TypedCartHoldWriteStatus.RolledBack && Fingerprint(path) == original,
                "Failed hold write rolls back all rows and clocks");
            check(SqliteStateStore.ReconcileCartHold(write, new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                rolled.ExpectedOwner, rolled.NextOwner, rolled.Error, rolled.BeforeDigest, rolled.NextDigest,
                rolled.BeforeHoldRows, rolled.NextHoldRows)).Status == TypedCartHoldWriteStatus.RolledBack,
                "Rollback proof reconciles unchanged owner");
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "cart-hold:after-commit") throw new IOException("Lost hold acknowledgement.");
            };
            TypedCartHoldWriteOutcome lost;
            try { lost = SqliteStateStore.CommitCartHold(write); }
            finally { SqliteStateStore.FailureInjection = null; }
            check(lost.Status == TypedCartHoldWriteStatus.Unknown, "Committed hold reports lost acknowledgement");
            check(SqliteStateStore.ReconcileCartHold(write, lost).Status == TypedCartHoldWriteStatus.Committed,
                "Lost acknowledgement verifies exact hold and owner digest");
            loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            p = loaded.LoadedProfile;
            p.catalog = catalog;
            check(CartReservations.HoldsUsed(p, used.Id) && p.inventory.cart.carId == carId &&
                p.inventory.cart.supply.Sum(s => s.units) == 2 &&
                p.inventory.cart.expiresRun == p.inventory.cart.createdRun + 9, "Typed hold restores used listing and exact stock");
            check(p.cash == cash && p.selectedOwnedVehicleId == selection &&
                BitConverter.DoubleToInt64Bits(p.cars.Single(car => car.instanceId == carId).fuel.litres) == fuelBits,
                "Capture preserves cash, selection and exact fuel");
            var replace = Prepare(loaded, binding, carId, new[] { new PartCartLine
                { action = CartAction.NewSet, definitionId = definition.id, quantity = 2 } });
            check(SqliteStateStore.CommitCartHold(replace).Status == TypedCartHoldWriteStatus.Committed, "Replace hold commits");
            loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            p = loaded.LoadedProfile;
            p.catalog = catalog;
            check(p.inventory.cart.supply.Sum(s => s.units) == 2 && !CartReservations.HoldsUsed(p, used.Id) &&
                p.inventory.dealer.Any(d => d.Id == used.Id), "Replacement retains current dealer stock and exact new supply");
            string reserved = Fingerprint(path);
            var same = Prepare(loaded, binding, carId, p.inventory.cart.lines.ToArray());
            var noOp = SqliteStateStore.CommitCartHold(same);
            check(noOp.Status == TypedCartHoldWriteStatus.Committed && noOp.NextOwner.CommitId == loaded.Commit &&
                Fingerprint(path) == reserved, "Saving the same reservation again changes no rows or clocks");
            var clear = Prepare(loaded, binding, carId, Array.Empty<PartCartLine>());
            check(SqliteStateStore.CommitCartHold(clear).Status == TypedCartHoldWriteStatus.Committed, "Remove hold commits");
            loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            p = loaded.LoadedProfile;
            p.catalog = catalog;
            check(p.inventory.cart == null && p.cash == cash && p.selectedOwnedVehicleId == selection &&
                BitConverter.DoubleToInt64Bits(p.cars.Single(car => car.instanceId == carId).fuel.litres) == fuelBits,
                "Removal preserves cash and fuel");
        }

        static void VerifyRetainedMutation(string root, string path, MechanicalCatalog catalog, SqliteStateLoadResult loaded,
            TypedCartHoldWrite original, TypedCartHoldWriteOutcome unknown, Action<bool, string> check)
        {
            string copy = Path.Combine(root, "retained-mutation.sqlite3");
            using (var db = new SqliteNative(path, true)) db.Backup(copy);
            File.Copy(path + SqliteStateStore.SelectedSchema8AuthoritySuffix, copy + SqliteStateStore.SelectedSchema8AuthoritySuffix);
            const string predecessorArchive = ".schema-7.bak";
            File.Copy(path + predecessorArchive, copy + predecessorArchive);
            var market = loaded.LoadedProfile.inventory.market;
            int order = Enumerable.Range(0, market.parts.Count).Where(index =>
                market.parts[index].deliveryPercent >= 5 && market.parts[index].deliveryPercent <= 10 &&
                !original.HeldStockOrders.Values.Contains(index)).DefaultIfEmpty(-1).First();
            if (order < 0) throw new InvalidDataException("No retained stock with a mutable delivery percentage.");
            var before = TypedMarketRecords.CaptureStock(market.generation, order, market.parts[order]);
            long percent = before.ReadInt64("delivery_percent");
            long changed = percent == 10 ? 9 : percent + 1;
            var after = new TypedStateRecord(before.TableName, before.RecordKey, before.Fields().Select(field =>
                field.Name == "delivery_percent" ? TypedStateField.Int64(field.Name, changed) : field));
            using (var db = new SqliteNative(copy))
            {
                db.Exec("BEGIN IMMEDIATE");
                string digest = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
                byte[] aggregate = Enumerable.Range(0, digest.Length / 2)
                    .Select(i => Convert.ToByte(digest.Substring(i * 2, 2), 16)).ToArray();
                byte[] a = before.HashBytes(), b = after.HashBytes();
                for (int i = 0; i < aggregate.Length; i++) aggregate[i] ^= (byte)(a[i] ^ b[i]);
                string next = BitConverter.ToString(aggregate).Replace("-", "").ToLowerInvariant();
                using (var statement = db.Prepare("UPDATE new_part_stock SET delivery_percent=? WHERE market_generation=? AND stock_order=?"))
                    statement.Execute(changed, (long)market.generation, (long)order);
                using (var statement = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family=? AND record_key=?"))
                    statement.Execute(after.HashHex(), after.TableName, after.RecordKey);
                using (var statement = db.Prepare("UPDATE state_meta SET value=? WHERE name='records_digest'"))
                    statement.Execute(next);
                db.Exec("COMMIT");
            }
            var observed = SqliteStateStore.ReadSelectedSchema8Primary(copy, catalog);
            check(observed.Commit == loaded.Commit && observed.OwnerReceipt.LedgerRevision == loaded.OwnerReceipt.LedgerRevision &&
                observed.LoadedProfile.inventory.market.parts[order].deliveryPercent == changed,
                "Strict schema-8 read accepts authenticated unrelated stock change at unchanged clocks");
            var binding = new TypedSaveSlotBinding(copy, original.ExpectedBinding.SaveSlot, original.ExpectedBinding.ResetGeneration);
            var rebound = new TypedCartHoldWrite(binding, original.ExpectedOwner, original.CarId, original.Cash,
                original.LastEconomyTicks, original.CompletedRuns, original.MarketGeneration, original.HoldRows,
                original.StockDependencies, original.HeldStockOrders, original.ReleasedUsedIds, original.AvailableUsedIds);
            string fingerprint = Fingerprint(copy);
            check(SqliteStateStore.ReconcileCartHold(rebound, unknown).Status != TypedCartHoldWriteStatus.Committed &&
                Fingerprint(copy) == fingerprint,
                "Handoff refuses a different authenticated retained typed row at the same clocks");
        }

        static void VerifyExpiredRelease(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var p = NewProfile(catalog, 18746532);
            p.cash = 1000000;
            string carId = VehicleCollection.Buy(p, catalog, p.vehicleStock.listings.First(x => x.firstStarter));
            var used = p.inventory.dealer.First(x => x.Id != null).Id;
            CartReservations.Capture(p, carId, new[] { new PartCartLine { action = CartAction.BuyUsed, assetId = used, quantity = 1 } });
            for (int n = 0; n < 9; n++) VehicleListings.AfterRace(p, catalog);
            check(CartReservations.Active(p) && CartReservations.HoldsUsed(p, used), "Hold remains active through ninth race");
            // The third refresh retains the held dealer listing until release.
            check(p.inventory.dealer.Any(d => d.Id == used), "Refreshed dealer retains held used listing");
            string path = Path.Combine(root, "expired-release.sqlite3");
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(p, Application.version, null,
                SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            var loaded = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            loaded.LoadedProfile.catalog = catalog;
            var binding = new TypedSaveSlotBinding(path, "s10c-hold", loaded.Generation);
            var clear = Prepare(loaded, binding, carId, Array.Empty<PartCartLine>());
            check(clear.ReleasedUsedIds.Contains(used), "Clearing old-generation hold releases its used listing");
            check(SqliteStateStore.CommitCartHold(clear).Status == TypedCartHoldWriteStatus.Committed, "Old used listing release commits");
            var after = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog).LoadedProfile;
            check(after.inventory.cart == null && !after.inventory.dealer.Any(d => d.Id == used) &&
                after.cash == p.cash && BitConverter.DoubleToInt64Bits(after.SelectedCar.fuel.litres) ==
                BitConverter.DoubleToInt64Bits(p.SelectedCar.fuel.litres), "Release removes only held used stock without charging or fuel changes");
            VehicleListings.AfterRace(p, catalog);
            check(!CartReservations.Active(p) && !p.inventory.dealer.Any(d => d.Id == used), "Tenth race expires hold and releases old used stock");
        }

        static TypedCartHoldWrite Prepare(SqliteStateLoadResult loaded, TypedSaveSlotBinding binding, string carId, PartCartLine[] lines, bool legacy = false)
        {
            var p = loaded.LoadedProfile;
            var prepared = CartReservations.PrepareCapture(p, carId, lines);
            var hold = prepared.Changed ? prepared.State : p.inventory.cart;
            var market = p.inventory.market;
            var orders = new Dictionary<string, int>(StringComparer.Ordinal);
            var rows = new List<TypedStateRecord>();
            if (hold != null)
                foreach (string id in hold.supply.Where(s => s.generation == market.generation).Select(s => s.definitionId).Distinct())
                {
                    int order = market.parts.IndexOf(PartsMarket.Stock(p, p.catalog.Find(id)));
                    if (order < 0) throw new InvalidDataException("Missing stock source for " + id);
                    orders.Add(id, order);
                }
            foreach (int order in orders.Values.Distinct())
            {
                var stock = market.parts[order];
                rows.Add(TypedMarketRecords.CaptureStock(market.generation, order, stock));
                for (int j = 0; j < stock.definitions.Count; j++)
                    rows.Add(TypedMarketRecords.CaptureAlias(market.generation, order, j, stock.definitions[j]));
            }
            return new TypedCartHoldWrite(binding, loaded.OwnerReceipt, carId, p.cash, p.lastEconomyUtcTicks,
                p.vehicleStock.completedRuns, market.generation, TypedCartHoldRecords.Capture(hold), rows, orders,
                prepared.ReleasedOldUsedRows.Select(d => d.Id), p.inventory.dealer.Select(d => d.Id),
                legacy ? null : new CheckoutCarCoreWitness(p.cars.Find(c => c.instanceId == carId)),
                legacy ? null : p.selectedOwnedVehicleId);
        }

        static string Fingerprint(string path)
        {
            using var db = new SqliteNative(path, true);
            return db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") + "|" +
                db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") + "|" +
                db.Scalar("SELECT value FROM state_meta WHERE name='ledger_revision'") + "|" +
                db.Scalar("SELECT cash FROM profile_economy WHERE singleton=1");
        }
    }
}
#endif
