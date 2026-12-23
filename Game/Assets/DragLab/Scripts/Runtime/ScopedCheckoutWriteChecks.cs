#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class ScopedCheckoutWriteChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        // Disposable selected-schema-8 checkout gate. The historical S07 runner remains unchanged.
        public static void RunSchema8Standalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run schema-8 checkout checks in a batch Editor outside play mode.");
            const string flag = "--draglab-s10c-schema8-checkout-run", prefix = "schema8-checkout-";
            string run = Argument(args, flag);
            if (!run.StartsWith(prefix, StringComparison.Ordinal) || run.Length <= prefix.Length || run.Length > 64 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide " + flag + " " + prefix + "<id>.");
            string parent = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C"));
            string root = Path.GetFullPath(Path.Combine(parent, run));
            if (!root.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(root))
                throw new IOException("Choose a new S10C checkout output directory.");
            Directory.CreateDirectory(root);
            var log = new StringBuilder("S10C_SCHEMA8_SCOPED_CHECKOUT\nUnity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version + "\n");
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
                VerifySchema8Checkout(root, catalog, false, Check);
                VerifySchema8Checkout(root, catalog, true, Check);
                VerifySchema8CheckoutHandoff(root, catalog, Check);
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
                File.WriteAllText(Path.Combine(root, "verification.txt"), log.ToString(), Utf8);
            }
        }

        static void VerifySchema8Checkout(string root, MechanicalCatalog catalog, bool preparedSwap, Action<bool, string> check)
        {
            string name = preparedSwap ? "prepared-swap" : "mixed-cart";
            string path = Path.Combine(root, name + ".sqlite3");
            CreateCheckoutSeed(path, catalog, preparedSwap, out string donor);
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            var initial = SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            var owner = initial.LoadedProfile;
            owner.catalog = catalog;
            var car = owner.SelectedCar;
            var binding = new TypedSaveSlotBinding(path, "s10c-checkout", initial.Generation);
            var rows = owner.inventory.cart.lines.Select(line => line.Copy()).ToArray();
            var swap = preparedSwap ? PreparedEngineSwap.Capture(owner, donor, car.instanceId) : null;
            var command = PrepareCheckoutFixture(initial, binding, rows, name, swap, out var payment, out var baseline);
            check(command.GarageCores.Any(row => row.TableName == TypedGarageRecords.CarTable && row.RecordKey == car.instanceId) &&
                command.GarageCores.Any(row => row.TableName == TypedGarageRecords.EngineTable && row.RecordKey == car.engineAssemblyId),
                name + " reads authenticated car and mounted engine cores");
            check(command.Result.Lines.Count == 2 && command.Result.Lines[0].HeldUnits > 0 &&
                command.Result.Lines[0].ExpressUnits > 0 && command.Result.Lines[0].Fee > 0,
                name + " accepts held stock plus express delivery in the same line");
            check(!command.Rows.Any(delta => Schema4CheckoutTables.IsVehiclePurchaseTable(delta.Key.TableName)),
                name + " leaves typed garage and seller rows outside the write set");

            var patch = new TypedCheckoutOwnerPatch(owner, new TypedCheckoutOwnerPatch.PreparedValues(payment, baseline, command));
            string before = CheckoutFingerprint(path);
            foreach (string id in new[] { car.chassisId, owner.vehicleStock.listings.First().listingId })
            {
                bool refused = false;
                try
                {
                    SqliteStateStore.ReadCheckoutBaseline(binding, initial.OwnerReceipt,
                        new CheckoutBaselineRequest(car.instanceId, new[] { id }, Array.Empty<string>(), Array.Empty<int>()));
                }
                catch (InvalidDataException error) when (error.Message.Contains("identity already belongs")) { refused = true; }
                check(refused && CheckoutFingerprint(path) == before, name + " refuses an acquisition identity used by a chassis or seller offer");
            }
            double fuel = car.fuel.litres;
            car.fuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(fuel) ^ 1L);
            try
            {
                check(!patch.Matches(), name + " blocks publication after a same-revision one-bit fuel edit");
                bool refused = false;
                try { PrepareCheckoutFixture(initial, binding, rows, "stale-" + name, swap: null, out _, out _); }
                catch (InvalidDataException error) when (error.Message.Contains("garage assignment or fuel")) { refused = true; }
                check(refused && CheckoutFingerprint(path) == before, name + " refuses a stale fuel review before any debit");
            }
            finally { car.fuel.litres = fuel; }
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "checkout:before-commit") throw new IOException("Abort schema-8 checkout before commit.");
            };
            TypedCheckoutWriteOutcome rolled;
            try { rolled = CommitCheckoutFixture(binding, command); }
            finally { SqliteStateStore.FailureInjection = null; }
            check(rolled.Status == TypedCheckoutCommitStatus.Rejected && rolled.OwnerUnchanged &&
                CheckoutFingerprint(path) == before &&
                SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.NotCommitted,
                name + " rollback retains balance, stock, reservations and receipt absence / " + rolled.Error);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "checkout:after-commit") throw new IOException("Lose schema-8 checkout acknowledgement.");
            };
            TypedCheckoutWriteOutcome lost;
            try { lost = CommitCheckoutFixture(binding, command); }
            finally { SqliteStateStore.FailureInjection = null; }
            check(lost.Status == TypedCheckoutCommitStatus.OutcomeUnknown, name + " lost acknowledgement retains the command");
            var replay = SqliteStateStore.ReconcileCheckout(binding, command);
            check(replay.Status == TypedCheckoutCommitStatus.Replayed && replay.DurableCommit == command.Result.CommitAfter,
                name + " verifies the exact durable replay / " + replay.Error);
            var recovered = SqliteStateStore.ReadPrimaryForControlledRecovery(path, catalog, command);
            var loaded = recovered.LoadedProfile;
            check(recovered.Commit == initial.Commit + 1 && loaded.cash == command.Result.CashAfter &&
                loaded.inventory.cart == null && loaded.economyReceipts.Count == owner.economyReceipts.Count + 1 &&
                loaded.economyReceipts.Last().id == command.Result.ReceiptId &&
                BitConverter.DoubleToInt64Bits(loaded.SelectedCar.fuel.litres) == BitConverter.DoubleToInt64Bits(fuel),
                name + " recovery restores one payment and exact retained fuel");
            check(loaded.SelectedCar.engineAssemblyId == (donor ?? car.engineAssemblyId) &&
                (!preparedSwap || string.IsNullOrEmpty(loaded.engines.Single(engine => engine.instanceId == car.engineAssemblyId).parentVehicleId)),
                name + " restores original mount or swaps while retaining the outgoing engine");
            var stock = command.Rows.Where(delta => delta.Key.TableName == TypedMarketRecords.StockTable).ToArray();
            check(stock.Length > 0 && stock.All(delta => loaded.inventory.market.parts[
                checked((int)delta.Key.ReadInt64("stock_order"))].units == delta.After.ReadInt64("units")) &&
                command.Result.Lines.SelectMany(line => line.Acquired).All(id => loaded.parts.Any(part => part.instanceId == id)),
                name + " restores all acquisitions and consumes exact shelf units");
            check(patch.Matches(), name + " confirms precise live publication inputs");
            patch.Apply();
            check(owner.cash == loaded.cash && owner.inventory.cart == null && owner.storageCommit == recovered.Commit &&
                owner.SelectedCar.engineAssemblyId == loaded.SelectedCar.engineAssemblyId,
                name + " publishes paid checkout to the original owner");

            string committed = CheckoutFingerprint(path);
            check(CommitCheckoutFixture(binding, command).Status == TypedCheckoutCommitStatus.Replayed && CheckoutFingerprint(path) == committed,
                name + " repeats no payment, hold removal, stock debit or swap");
            if (!preparedSwap) VerifyMissingCheckoutPayment(root, path, binding, command, check);
            using var db = new SqliteNative(path, true);
            check(db.Scalar("PRAGMA quick_check") == "ok" && db.Query("PRAGMA foreign_key_check").Count == 0,
                name + " SQLite integrity and foreign keys agree");
        }

        static void VerifyMissingCheckoutPayment(string root, string primary, TypedSaveSlotBinding original,
            TypedCheckoutWriteCommand command, Action<bool, string> check)
        {
            string path = Path.Combine(root, "missing-paid-receipt.sqlite3");
            using (var source = new SqliteNative(primary, true)) source.Backup(path);
            using (var db = new SqliteNative(path))
            using (var statement = db.Prepare("DELETE FROM economy_receipts WHERE id=?"))
                statement.Execute(command.Result.ReceiptId);
            File.WriteAllText(path + SqliteStateStore.SelectedSchema8AuthoritySuffix, "8", Utf8);
            var binding = new TypedSaveSlotBinding(path, original.SaveSlot, original.ResetGeneration);
            var rebound = new TypedCheckoutWriteCommand(binding, command.Intent, command.Result, command.ExpectedEconomy,
                command.ReceiptCount, command.OldestReceiptId, command.LatestReceiptOrder, command.Rows, command.StockAllocations,
                command.GarageCores);
            string before = CheckoutFingerprint(path);
            var replay = SqliteStateStore.ReconcileCheckout(binding, rebound);
            check(replay.Status == TypedCheckoutCommitStatus.OutcomeUnknown && !string.IsNullOrEmpty(replay.Error) &&
                replay.Error.Contains("paid receipt") && CheckoutFingerprint(path) == before,
                "Exact checkout replay refuses missing payment evidence and leaves the fixture untouched / " + replay.Error);
        }

        static void VerifySchema8CheckoutHandoff(string root, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string path = Path.Combine(root, "handoff-checkout.sqlite3");
            CreateCheckoutSeed(path, catalog, false, out _);
            var initial = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            var owner = initial.LoadedProfile;
            owner.catalog = catalog;
            var binding = new TypedSaveSlotBinding(path, "s10c-checkout", initial.Generation);
            var rows = owner.inventory.cart.lines.Select(line => line.Copy()).ToArray();
            var paid = PrepareCheckoutFixture(initial, binding, rows, "prior-paid", null, out _, out _);
            check(paid.GarageCores.Count == 0 &&
                CommitCheckoutFixture(binding, paid).Status == TypedCheckoutCommitStatus.Committed,
                "Predecessor commits a checkout with its existing receipt format");
            var advanced = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            advanced.LoadedProfile.catalog = catalog;
            var uncommitted = PrepareCheckoutFixture(advanced, binding, rows, "prior-uncommitted", null, out _, out _);
            SqliteStateStore.DrainBackups();
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            string before = CheckoutFingerprint(path);
            var replay = SqliteStateStore.ReconcileCheckout(binding, paid);
            check(replay.Status == TypedCheckoutCommitStatus.Replayed &&
                SqliteStateStore.ReadPrimaryForControlledRecovery(path, catalog, paid).Commit == advanced.Commit &&
                CheckoutFingerprint(path) == before, "Schema-7 committed receipt verifies unchanged after handoff / " + replay.Error);
            var rejected = CommitCheckoutFixture(binding, uncommitted);
            check(rejected.Status == TypedCheckoutCommitStatus.Rejected && CheckoutFingerprint(path) == before,
                "Uncommitted schema-7 quote requires new authenticated review after handoff / " + rejected.Error);
        }

        static void CreateCheckoutSeed(string path, MechanicalCatalog catalog, bool preparedSwap, out string donor)
        {
            var owner = PlayerProfile.New(DateTime.UtcNow.Ticks);
            owner.catalog = catalog;
            MechanicsOwnership.Ensure(owner, catalog);
            owner.cash = 1000000;
            owner.reputation = 1000;
            var model = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(vehicle => vehicle.spec.id, StringComparer.Ordinal).First();
            string Buy() => VehicleCollection.Buy(owner, catalog, new VehicleOffer
            {
                model = model.spec.id, price = 1, stock = model.CreateStockTune(), paint = "#FFFFFF"
            });
            string target = Buy();
            donor = preparedSwap ? AssemblyOperations.Detach(owner, Buy()) : null;
            VehicleCollection.Select(owner, target);
            var car = owner.SelectedCar;
            car.fuel.litres *= .8;
            car.fuel.cumulativeUsedLitres = .25;
            string brake = car.installed.slots.Single(slot => slot.slot == nameof(PartCategory.Brakes)).partInstanceId;
            string filter = car.installed.slots.Single(slot => slot.slot == nameof(PartCategory.OilFilter)).partInstanceId;
            var brakeDefinition = catalog.Find(owner.parts.Single(part => part.instanceId == brake).definitionId);
            var filterDefinition = catalog.Find(owner.parts.Single(part => part.instanceId == filter).definitionId);
            var shelf = PartsMarket.Stock(owner, brakeDefinition);
            if (shelf == null)
            {
                shelf = new NewPartStock { definitions = new List<string> { brakeDefinition.id }, deliveryPercent = 8, discovered = true };
                owner.inventory.market.parts.Add(shelf);
                owner.inventory.market.index = null;
            }
            shelf.units = 1;
            shelf.initialUnits = Math.Max(1, shelf.initialUnits);
            var otherShelf = PartsMarket.Stock(owner, filterDefinition);
            if (otherShelf != null) otherShelf.units = 0;
            CartReservations.Capture(owner, target, new[]
            {
                new PartCartLine { action = CartAction.NewSet, quantity = 1, install = true, definitionId = brakeDefinition.id },
                new PartCartLine { action = CartAction.NewSet, quantity = 1, definitionId = filterDefinition.id }
            });
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(owner, Application.version, null,
                SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
        }

        internal static TypedCheckoutWriteCommand PrepareCheckoutFixture(SqliteStateLoadResult initial, TypedSaveSlotBinding binding,
            PartCartLine[] rows, string id, PreparedEngineSwap swap, out ScopedCartPayment payment, out CheckoutDurableBaseline baseline)
        {
            var owner = initial.LoadedProfile;
            string carId = owner.SelectedCar.instanceId;
            long issued = checked(owner.lastEconomyUtcTicks + 1024);
            var input = CartQueryInput.Capture(rows);
            var policy = ValuationPolicy.Defaults();
            CartQueryTotalResult total;
            if (rows.Length == 0 && swap != null)
            {
                // Mirror TypedCheckoutQuote.Issue for a stand-alone engine swap.
                total = new CartQueryTotalResult(total: 0, effectiveNowTicks: issued);
            }
            else
            {
                var query = OrderedCartQueryProjection.Evaluate(owner, carId, input, ReservedBuildContext.FromImportedResults(null),
                    CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, policy, new CartQueryClockInput(issued), true, false,
                    includeReadProvenance: false);
                if (query.RequestError != null || query.TotalResult == null || !query.TotalResult.Success || !query.TotalResult.HasTotal)
                    throw new InvalidDataException(id + " cannot quote cart / " + (query.RequestError?.ErrorMessage ?? query.TotalResult?.ErrorMessage));
                total = query.TotalResult;
            }
            payment = ScopedCartPayment.Apply(owner, carId, input, total, policy, issued, issued + 1, swap: swap);
            baseline = SqliteStateStore.ReadCheckoutBaseline(binding, initial.OwnerReceipt, CheckoutBaselineRequest.FromPayment(carId, payment));
            var swapTerms = swap == null ? null : new CheckoutEngineSwap(swap.EngineId, swap.TargetCarId, swap.ExpectedOutgoingId);
            var intent = new CheckoutReceiptIntentBody(carId, id, issued, checked(issued + TimeSpan.TicksPerSecond),
                total.Total, CartRowsSnapshot.Capture(rows), swapTerms);
            return CheckoutCommandAssembly.Prepare(intent, id, payment, baseline, CheckoutCommandAssembly.CaptureHeldDealerPresence(owner, baseline));
        }

        static TypedCheckoutWriteOutcome CommitCheckoutFixture(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
            => SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick);

        static string CheckoutFingerprint(string path)
        {
            using var db = new SqliteNative(path, true);
            return Digest(db) + "|" + db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") + "|" +
                db.Scalar("SELECT cash FROM profile_economy WHERE singleton=1") + "|" +
                db.Scalar("SELECT COUNT(*) FROM operation_receipts") + "|" +
                db.Scalar("SELECT COUNT(*) FROM economy_receipts") + "|" +
                db.Scalar("SELECT COUNT(*) FROM parts_cart_hold");
        }

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run scoped checkout checks in a batch Editor outside play mode.");
            string run = Argument(args, "--draglab-s07-write-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= 11 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide an isolated diagnostic name.");
            string source = Path.GetFullPath(Argument(args, "--draglab-s07-write-source"));
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07WRITE", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new checkout test output directory.");
            Directory.CreateDirectory(root);
            string save = Path.Combine(root, "scoped-checkout.sqlite3");
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int checks = 0;
            void Check(bool passed, string label)
            {
                if (!passed) throw new InvalidDataException(label);
                checks++;
                report.AppendLine("PASS " + label);
            }
            try
            {
                using (var original = new SqliteNative(source, true)) original.Backup(save);
                var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));
                string ddl = File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);
                var initial = SqliteStateStore.InstallSchema4(save, ddl, catalog);
                SqliteStateStore.DrainBackups();
                var p = initial.LoadedProfile;
                var hold = p.inventory.cart;
                var cart = hold.lines.Select(line => line.Copy()).ToArray();
                string carId = hold.carId;
                Check(cart.Length == 1 && cart[0].action == CartAction.NewSet && cart[0].quantity == 1 &&
                    cart[0].install && CartReservations.Matches(p, carId, cart) && hold.supply.Sum(entry => entry.units) == 4,
                    "accepted fixture has one held four-unit set installation");
                long accepted = checked(p.lastEconomyUtcTicks + 1024);
                string slot, beforeDigest;
                string[] durableReceipts;
                using (var db = new SqliteNative(save, true))
                {
                    slot = db.Scalar("SELECT save_slot FROM operation_receipts LIMIT 1");
                    beforeDigest = Digest(db);
                    durableReceipts = db.Query("SELECT id,receipt_order FROM economy_receipts ORDER BY receipt_order").Select(row => string.Join("|", row)).ToArray();
                }
                var economy = SqliteEconomyState.Capture(p);
                long latestOrder = long.Parse(durableReceipts[durableReceipts.Length - 1].Split('|')[1], CultureInfo.InvariantCulture);
                string oldestId = durableReceipts[0].Split('|')[0];
                var before = Schema4CheckoutProfile.Capture(p);
                var stockAlias = before.Single(row => row.TableName == "new_part_aliases" &&
                    row.ReadText("definition_id") == cart[0].definitionId);
                var stockAllocations = new[] { new CheckoutStockAllocation(0, 4, stockAlias) };
                var beforeProjection = Projection(SqliteStateStore.CaptureSchema4Legacy(p, Application.version));
                var oldAssets = new HashSet<string>(p.parts.Select(part => part.instanceId), StringComparer.Ordinal);
                string originalBrake = p.SelectedCar.installed.slots.Single(value => value.slot == "Brakes").partInstanceId;
                // Use the existing payable path solely to produce the isolated fixture's expected effect.
                var quote = PartCart.Quote(p, carId, cart, accepted, 30);
                PartCart.Checkout(p, quote, accepted);
                p.revision++;
                MechanicsOwnership.Ensure(p, catalog);
                var after = Schema4CheckoutOrder.Preserve(before, Schema4CheckoutProfile.Capture(p));
                var afterProjection = Projection(SqliteStateStore.CaptureSchema4Legacy(p, Application.version));
                var deltas = Delta(before.Concat(beforeProjection), after.Concat(afterProjection));
                var acquired = p.parts.Single(part => !oldAssets.Contains(part.instanceId));
                Check(quote.total > 0 && economy.Cash - p.cash == quote.total && p.inventory.cart == null &&
                    deltas.Any(delta => delta.Key.TableName == "new_part_stock") &&
                    deltas.Any(delta => delta.Key.TableName == "parts_cart_supply" && delta.After == null),
                    "fixture payable transition consumes held stock, debits cash and releases the reservation");
                var binding = new TypedSaveSlotBinding(save, slot, initial.Generation);
                var fence = new StateCommandVersionFence(economy.Revision, initial.Commit, initial.OwnerReceipt.ContentRevision);
                var identity = new StateCommandIdentity(slot, initial.Generation, "scoped-fixture-purchase");
                var result = new CheckoutReceiptResultBody(carId, quote.id, economy.Cash, p.cash, economy.Revision, p.revision,
                    initial.Commit, initial.Commit + 1, new[] { new CheckoutReceiptLineOutcome(CartAction.NewSet, quote.total, 0, 0, 4, 0,
                        new[] { acquired.instanceId }, Array.Empty<string>(), new[] { originalBrake }) },
                    CheckoutReceiptHoldDisposition.Released);
                TypedCheckoutWriteCommand Command(StateCommandIdentity id, IEnumerable<PartCartLine> lines,
                    IEnumerable<CheckoutRowDelta> writeRows)
                {
                    byte[] acceptedBody = CheckoutReceiptIntentCodec.Encode(new CheckoutReceiptIntentBody(carId, quote.id, quote.issued,
                        quote.expires, quote.total, CartRowsSnapshot.Capture(lines)));
                    var request = new TypedCheckoutReceiptIntent(id, fence, initial.OwnerReceipt.PhysicsIdentity, accepted, acceptedBody);
                    return new TypedCheckoutWriteCommand(binding, request, result, economy.AsStateRecord(), durableReceipts.Length,
                        oldestId, latestOrder, writeRows, stockAllocations);
                }
                var command = Command(identity, cart, deltas);

                void StillOriginal(string label)
                {
                    using var db = new SqliteNative(save, true);
                    Check(Digest(db) == beforeDigest &&
                        db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == initial.Commit.ToString(CultureInfo.InvariantCulture) &&
                        db.Scalar("SELECT COUNT(*) FROM cart_checkout_results") == "0" &&
                        db.Scalar("SELECT COUNT(*) FROM parts_cart_hold") == "1",
                        label);
                }
                using (var db = new SqliteNative(save))
                {
                    var rows = before.Where(row => row.TableName == "owner_slot_bindings" && row.ReadText("owner_id") == carId).Take(2).ToArray();
                    TypedStateRecord SwapOrder(TypedStateRecord row, TypedStateRecord other)
                        => new TypedStateRecord(row.TableName, row.RecordKey, row.Fields().Select(field =>
                            field.Name == "binding_order" ? other.Fields().Single(value => value.Name == field.Name) : field));
                    var first = SwapOrder(rows[0], rows[1]);
                    var second = SwapOrder(rows[1], rows[0]);
                    db.Exec("BEGIN IMMEDIATE");
                    try
                    {
                        Schema4CheckoutTables.ApplyScopedRows(db, new[]
                        {
                            new CheckoutRowDelta(rows[0], first), new CheckoutRowDelta(rows[1], second)
                        });
                        Check(Schema4CheckoutTables.ReadScopedRow(db, first)?.HashHex() == first.HashHex() &&
                            Schema4CheckoutTables.ReadScopedRow(db, second)?.HashHex() == second.HashHex(),
                            "scoped writer stages and swaps two declared unique binding orders");
                    }
                    finally { db.Exec("ROLLBACK"); }
                }
                var stock = deltas.Single(delta => delta.Key.TableName == "new_part_stock").Before;
                var stockKey = stock.RecordKey;
                void SetStockHash(string hash)
                {
                    using var db = new SqliteNative(save);
                    using var update = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family='new_part_stock' AND record_key=?");
                    update.Execute(hash, stockKey);
                }
                SetStockHash(new string('0', 64));
                try
                {
                    var badHash = SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick);
                    Check(badHash.Status == TypedCheckoutCommitStatus.Rejected && badHash.Error.Contains("integrity", StringComparison.OrdinalIgnoreCase),
                        "a touched row hash mismatch rejects at the same commit and ledger");
                }
                finally { SetStockHash(stock.HashHex()); }
                StillOriginal("same-version row-integrity rejection did not consume the hold");
                var missingDebit = Command(identity, cart, deltas.Where(delta => delta.Key.TableName != "new_part_stock"));
                Check(SqliteStateStore.CommitCheckout(binding, missingDebit, () => missingDebit.Intent.AcceptedTick).Status == TypedCheckoutCommitStatus.Rejected,
                    "a held new product cannot be delivered without declaring its stock debit");
                StillOriginal("omitted current-generation debit did not consume the hold");
                var activeTune = before.Single(row => row.TableName == TypedActiveTuneRecord.Table && row.ReadText("owner_id") == carId);
                var withoutTune = Command(identity, cart, deltas.Where(delta => delta.Key.TableName != activeTune.TableName ||
                    delta.Key.RecordKey != activeTune.RecordKey).Append(new CheckoutRowDelta(activeTune, null)));
                var tuneDeletion = SqliteStateStore.CommitCheckout(binding, withoutTune, () => withoutTune.Intent.AcceptedTick);
                Check(tuneDeletion.Status == TypedCheckoutCommitStatus.Rejected && tuneDeletion.Error.Contains("active tune", StringComparison.Ordinal),
                    "a payable write cannot remove a persistent owner's required tune");
                StillOriginal("rejected tune deletion left the payable transaction unchanged");

                foreach (string stage in new[] { "checkout:after-state-rows", "checkout:after-receipts", "checkout:before-commit" })
                {
                    SqliteStateStore.FailureInjection = name => { if (name == stage) throw new IOException("fixture " + stage); };
                    var failed = SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick);
                    SqliteStateStore.FailureInjection = null;
                    Check(failed.Status == TypedCheckoutCommitStatus.Rejected && failed.Error == "fixture " + stage,
                        "the writer reached and reported the injected failure at " + stage + " (" + failed.Error + ")");
                    StillOriginal("rollback preserved all recorded authority at " + stage);
                    Check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.NotCommitted,
                        "rolled-back attempt remains verifiably absent after " + stage);
                }
                var incomplete = Command(identity, cart, deltas.Where(delta => delta.Key.TableName != "parts_cart_supply"));
                var unsafeWrite = SqliteStateStore.CommitCheckout(binding, incomplete, () => incomplete.Intent.AcceptedTick);
                Check(unsafeWrite.Status == TypedCheckoutCommitStatus.Rejected &&
                    unsafeWrite.Error.Contains("undeclared dependent writes", StringComparison.Ordinal),
                    "an omitted hold child forces rollback rather than an unhashed cascade");
                StillOriginal("uncovered cascade did not consume cash, stock or hold");
                var wrongBinding = new TypedSaveSlotBinding(save, slot, initial.Generation + 1);
                Check(SqliteStateStore.CommitCheckout(wrongBinding, command, () => command.Intent.AcceptedTick).Status == TypedCheckoutCommitStatus.Rejected,
                    "changed selected generation cannot replay or mutate the save");
                Check(SqliteStateStore.ReconcileCheckout(wrongBinding, command).Status == TypedCheckoutCommitStatus.Rejected,
                    "reconciliation cannot authenticate a changed selected generation");

                void SetMeta(string name, string value)
                {
                    using var db = new SqliteNative(save);
                    using var update = db.Prepare("UPDATE state_meta SET value=? WHERE name=?");
                    update.Execute(value, name);
                }
                void SetCommit(long commit) => SetMeta("commit_id", commit.ToString(CultureInfo.InvariantCulture));
                foreach (long otherCommit in new[] { initial.Commit - 1, initial.Commit + 1 })
                {
                    SetCommit(otherCommit);
                    try
                    {
                        Check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                            "receipt absence is inconclusive at a " + (otherCommit < initial.Commit ? "stale" : "newer") + " durable commit");
                    }
                    finally { SetCommit(initial.Commit); }
                }
                void OffsetCash(int delta)
                {
                    using var db = new SqliteNative(save);
                    using var update = db.Prepare("UPDATE profile_economy SET cash=cash+? WHERE singleton=1");
                    update.Execute(delta);
                }
                OffsetCash(1);
                try
                {
                    Check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                        "matching clocks cannot prove absence with invalid economy authority");
                }
                finally { OffsetCash(-1); }
                SetMeta("physics_identity", "changed-checkout-authority");
                try
                {
                    var changedAuthority = SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick);
                    Check(changedAuthority.Status == TypedCheckoutCommitStatus.OutcomeUnknown && !changedAuthority.DurableCommit.HasValue &&
                        SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                        "same commit with different owner authority cannot authorize a rollback proof or a fresh checkout");
                }
                finally { SetMeta("physics_identity", initial.OwnerReceipt.PhysicsIdentity); }
                string resetIntentPath = save + ".reset-intent";
                string resetIntent = (initial.Generation + 1).ToString(CultureInfo.InvariantCulture) + "|" +
                    initial.Commit.ToString(CultureInfo.InvariantCulture);
                using (var stream = new FileStream(resetIntentPath, FileMode.CreateNew))
                using (var writer = new StreamWriter(stream, Utf8)) writer.Write(resetIntent);
                try
                {
                    Check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                        File.ReadAllText(resetIntentPath, Utf8) == resetIntent,
                        "a pending newer reset fences receipt lookup without resolving its marker");
                }
                finally { File.Delete(resetIntentPath); }

                var absent = SqliteStateStore.ReconcileCheckout(binding, command);
                Check(absent.Status == TypedCheckoutCommitStatus.NotCommitted && absent.Result == null,
                    "authenticated receipt absence is reported as not committed");
                using (var db = new SqliteNative(save))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    try
                    {
                        var whileWriterHeld = SqliteStateStore.ReconcileCheckout(binding, command);
                        Check(whileWriterHeld.Status == TypedCheckoutCommitStatus.NotCommitted && Digest(db) == beforeDigest,
                            "receipt reconciliation remains read-only while another SQLite writer holds BEGIN IMMEDIATE");
                    }
                    finally { db.Exec("ROLLBACK"); }
                }
                StillOriginal("read-only absent reconciliation preserved the accepted hold and receipts");
                long executionTick = command.Intent.AcceptedTick;
                int clockReads = 0;
                SqliteStateStore.FailureInjection = stage => { if (stage == "checkout:after-begin") executionTick = quote.expires; };
                var expired = SqliteStateStore.CommitCheckout(binding, command, () => { clockReads++; return executionTick; });
                SqliteStateStore.FailureInjection = null;
                Check(expired.Status == TypedCheckoutCommitStatus.Rejected && clockReads == 1,
                    "a fresh intent valid when queued is rejected at expiry after acquiring the write lock");
                StillOriginal("expired fresh intent retained every durable row");
                var early = SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick - 1);
                Check(early.Status == TypedCheckoutCommitStatus.Rejected,
                    "fresh intent before acceptance is rejected without publishing a write");
                StillOriginal("pre-accept fresh intent retained every durable row");

                SqliteStateStore.FailureInjection = stage => { if (stage == "checkout:after-commit") throw new IOException("lost delivery"); };
                var lost = Task.Run(() => SqliteStateStore.CommitCheckout(binding, command, () => command.Intent.AcceptedTick)).GetAwaiter().GetResult();
                SqliteStateStore.FailureInjection = null;
                Check(lost.Status == TypedCheckoutCommitStatus.OutcomeUnknown, "a post-commit acknowledgement loss stays unknown");
                SqliteStateStore.DrainBackups();
                string committedDigest;
                using (var db = new SqliteNative(save, true)) committedDigest = Digest(db);
                var replayed = SqliteStateStore.CommitCheckout(binding, command, () => throw new InvalidOperationException("replay must not read the clock"));
                Check(replayed.Status == TypedCheckoutCommitStatus.Replayed && replayed.Result.CashAfter == result.CashAfter &&
                    replayed.Result.Lines[0].Acquired[0] == acquired.instanceId && replayed.DurableCommit == initial.Commit + 1,
                    "same operation replays the exact result without reading the clock or applying a second payment");
                var reconciled = SqliteStateStore.ReconcileCheckout(binding, command);
                Check(reconciled.Status == TypedCheckoutCommitStatus.Replayed && reconciled.Result.CashAfter == result.CashAfter &&
                    reconciled.Result.Lines[0].Acquired[0] == acquired.instanceId && reconciled.DurableCommit == initial.Commit + 1,
                    "reconciliation returns the exact durable result after a lost acknowledgement");
                using (var db = new SqliteNative(save, true))
                    Check(Digest(db) == committedDigest, "exact replay and reconciliation perform no durable writes");
                var changedCart = cart.Select(line => line.Copy()).ToArray();
                changedCart[0].role = "different accepted facts";
                var conflict = Command(identity, changedCart, deltas);
                Check(SqliteStateStore.CommitCheckout(binding, conflict, () => conflict.Intent.AcceptedTick).Status == TypedCheckoutCommitStatus.IntentMismatch,
                    "same operation key and changed accepted cart conflict");
                Check(SqliteStateStore.ReconcileCheckout(binding, conflict).Status == TypedCheckoutCommitStatus.IntentMismatch,
                    "read-only reconciliation distinguishes a conflicting accepted intent from absence");
                SetCommit(initial.Commit);
                try
                {
                    Check(SqliteStateStore.ReconcileCheckout(binding, conflict).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                        "a conflicting receipt ahead of the durable owner is inconclusive");
                }
                finally { SetCommit(initial.Commit + 1); }
                var staleId = new StateCommandIdentity(slot, initial.Generation, "stale-fixture-new-operation");
                var staleCommand = Command(staleId, cart, deltas);
                Check(SqliteStateStore.CommitCheckout(binding, staleCommand, () => staleCommand.Intent.AcceptedTick).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                    "a different operation cannot treat stale owner clocks and a used quote as a proven rollback");
                var reopened = SqliteStateStore.ReadSchema4(save, catalog);
                Check(reopened.Commit == initial.Commit + 1 && reopened.LoadedProfile.cash == p.cash &&
                    reopened.LoadedProfile.revision == p.revision && reopened.LoadedProfile.inventory.cart == null,
                    "strict reopen matches payable authority and the one-step owner clocks");
                using (var db = new SqliteNative(save, true))
                {
                    db.Exec("BEGIN");
                    Check(SameRows(Schema4CheckoutTables.Read(db), after),
                        "all checkout rows, including untouched stock and part neighbors, match the fixture payable transition");
                    Check(db.Scalar("SELECT COUNT(*) FROM fluid_refill_results") == "3" &&
                        db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE command_kind='CartCheckout'") == "1" &&
                        db.Query("PRAGMA foreign_key_check").Count == 0 && db.Scalar("PRAGMA integrity_check") == "ok",
                        "checkout coexists with genuine refill results and preserves native integrity");
                    db.Exec("COMMIT");
                }
                Check(SqliteStateStore.ReadSchema4(save + ".bak", catalog).Commit == reopened.Commit,
                    "validated recovery backup contains the committed checkout");
                SqliteStateStore.DrainBackups();
                string backupDigest;
                using (var db = new SqliteNative(save + ".bak", true)) backupDigest = Digest(db);
                string resultRecordKey = TypedCheckoutReceiptRecords.Key(identity);
                string resultHash;
                using (var db = new SqliteNative(save, true))
                    resultHash = db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family='cart_checkout_results' AND record_key=?", resultRecordKey);
                using (var db = new SqliteNative(save))
                using (var update = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family='cart_checkout_results' AND record_key=?"))
                    update.Execute(new string('0', 64), resultRecordKey);
                try
                {
                    Check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                        "corrupt durable receipt evidence reconciles as unknown");
                }
                finally
                {
                    using var db = new SqliteNative(save);
                    using var update = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family='cart_checkout_results' AND record_key=?");
                    update.Execute(resultHash, resultRecordKey);
                }
                string unavailable = save + ".primary-unavailable";
                File.Move(save, unavailable);
                try
                {
                    Check(SqliteStateStore.ReconcileCheckout(binding, command).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                        "missing primary reconciles as unknown without using its backup");
                    using var db = new SqliteNative(save + ".bak", true);
                    Check(Digest(db) == backupDigest, "unknown reconciliation leaves the recovery backup untouched");
                }
                finally { File.Move(unavailable, save); }
                string marker = "S07 scoped checkout write RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 scoped checkout write RESULT FAIL").AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "scoped-checkout-write-checks.txt"), report.ToString(), Utf8);
            }
        }

        static string Digest(SqliteNative db) => db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name + ".");
            return args[index + 1];
        }

        static IEnumerable<TypedStateRecord> Projection(SqliteStateStore.Snapshot state)
        {
            foreach (var row in state.components)
                yield return new TypedStateRecord("components", row[0], new[] { TypedStateField.Text("id", row[0]),
                    TypedStateField.Text("definition_id", row[1]), row[2] == null ? TypedStateField.Null("owner_id") :
                        TypedStateField.Text("owner_id", row[2]), TypedStateField.Int64("location", long.Parse(row[3], CultureInfo.InvariantCulture)) });
            foreach (var row in state.slots)
            {
                var owner = TypedStateField.Text("owner_id", row[0]);
                var slot = TypedStateField.Text("slot", row[1]);
                yield return new TypedStateRecord("installed_slots", TypedStateEncoding.CompositeKey(owner, slot),
                    new[] { owner, slot, TypedStateField.Text("part_id", row[2]) });
            }
        }

        static CheckoutRowDelta[] Delta(IEnumerable<TypedStateRecord> prior, IEnumerable<TypedStateRecord> next)
        {
            var before = prior.ToDictionary(row => (row.TableName, row.RecordKey));
            var after = next.ToDictionary(row => (row.TableName, row.RecordKey));
            return before.Keys.Union(after.Keys).Select(key =>
            {
                before.TryGetValue(key, out var old);
                after.TryGetValue(key, out var value);
                return new CheckoutRowDelta(old, value);
            }).Where(delta => delta.Before?.HashHex() != delta.After?.HashHex()).ToArray();
        }

        static bool SameRows(IEnumerable<TypedStateRecord> actual, IEnumerable<TypedStateRecord> expected)
            => Delta(actual, expected).Length == 0;
    }
}
#endif
