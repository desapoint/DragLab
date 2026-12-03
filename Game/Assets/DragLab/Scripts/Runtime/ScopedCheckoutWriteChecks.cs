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
