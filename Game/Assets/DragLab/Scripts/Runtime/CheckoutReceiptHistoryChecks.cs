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
    public static class CheckoutReceiptHistoryChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            var args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run checkout history checks in a batch Editor outside play mode.");
            string name = Argument(args, "--draglab-s07-history-run");
            if (!name.StartsWith("diagnostic-", StringComparison.Ordinal) || name.Length <= 11 ||
                name != Path.GetFileName(name) || name.Contains("..") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide an isolated diagnostic run name.");
            string source = Path.GetFullPath(Argument(args, "--draglab-s07-history-source"));
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07BODYHISTORY", name));
            if (Directory.Exists(root)) throw new IOException("Choose a fresh checkout history output directory.");
            Directory.CreateDirectory(root);
            string save = Path.Combine(root, "checkout-history.sqlite3");
            string result = Path.Combine(root, "checkout-history-checks.txt");
            var output = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int count = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidDataException(label);
                count++;
                output.AppendLine("PASS " + label);
            }
            try
            {
                using (var original = new SqliteNative(source, true)) original.Backup(save);
                var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));
                string ddl = File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);
                var migrated = SqliteStateStore.InstallSchema4(save, ddl, catalog);
                var profile = migrated.LoadedProfile;
                string car = profile.SelectedCar.instanceId;
                string asset = profile.parts[0].instanceId;
                const string quote = "fixture-checkout-quote";
                long accepted = checked(profile.lastEconomyUtcTicks + 20);
                string slot;
                using (var db = new SqliteNative(save, true))
                    slot = db.Scalar("SELECT save_slot FROM operation_receipts LIMIT 1");
                long priorCommit = migrated.Commit, priorRevision = migrated.OwnerReceipt.LedgerRevision;
                // Stage a domain-history fixture at a new accepted clock. The
                // checkout planner and atomic gameplay write are tested separately.
                PaidEconomy.Record(profile, quote, "Parts cart", car, profile.cash, accepted, retained: new[] { asset });
                profile.revision++;
                var synthetic = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version);
                SqliteStateStore.WriteSchema4Legacy(save, synthetic);
                SqliteStateStore.DrainBackups();
                Check(synthetic.committed == priorCommit + 1, "history fixture has a new durable receipt clock after genuine refill operations");
                var identity = new StateCommandIdentity(slot, migrated.Generation, "fixture-checkout");
                var versions = new StateCommandVersionFence(priorRevision, priorCommit, migrated.OwnerReceipt.ContentRevision);
                var line = new PartCartLine { action = CartAction.Move, assetId = asset, destination = InventoryKind.Storage, destinationId = "garage" };
                byte[] CanonicalIntent() => CheckoutReceiptIntentCodec.Encode(new CheckoutReceiptIntentBody(car, quote, accepted - 10, accepted + 10, 0, CartRowsSnapshot.Capture(new[] { line })));
                var request = new TypedCheckoutReceiptIntent(identity, versions, migrated.OwnerReceipt.PhysicsIdentity, accepted, CanonicalIntent());
                var moves = new[] { new CheckoutReceiptLineOutcome(CartAction.Move, 0, 0, 0, 0, 0,
                    Array.Empty<string>(), Array.Empty<string>(), new[] { asset }) };
                var hold = profile.inventory.cart == null
                    ? CheckoutReceiptHoldDisposition.None : CheckoutReceiptHoldDisposition.Retained;
                var receipt = new CheckoutReceiptResultBody(car, quote, profile.cash, profile.cash,
                    priorRevision, priorRevision + 1, priorCommit, priorCommit + 1, moves, hold);
                using (var db = new SqliteNative(save))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    Check(TypedCheckoutReceiptStorage.ReadCanonical(db, request).Status == CheckoutReceiptStatus.Absent,
                        "unseen operation is absent under a stable transaction");
                    byte[] next = TypedCheckoutReceiptStorage.InsertCanonical(db, request, receipt, Aggregate(db));
                    SetDigest(db, next);
                    db.Exec("COMMIT");
                }
                // Drop the writer connection before reconciling the reply.
                var replayed = Observe(save, request);
                Check(replayed.Status == CheckoutReceiptStatus.Replayed &&
                    CheckoutReceiptResultCodec.Decode(TypedCheckoutReceiptRecords.Body(replayed.Result)).Lines[0].Retained[0] == asset &&
                    CheckoutReceiptResultCodec.Decode(TypedCheckoutReceiptRecords.Body(replayed.Result)).HoldDisposition == hold,
                    "reopened operation returns the original ordered result after a lost acknowledgement");
                line.destination = InventoryKind.Engine;
                var different = new TypedCheckoutReceiptIntent(identity, versions, migrated.OwnerReceipt.PhysicsIdentity, accepted, CanonicalIntent());
                Check(Observe(save, different).Status == CheckoutReceiptStatus.Conflict,
                    "same operation with a changed destination conflicts");
                var loaded = SqliteStateStore.ReadSchema4(save, catalog);
                Check(loaded.Commit == synthetic.committed && loaded.LoadedProfile.parts.Count == profile.parts.Count,
                    "strict schema 4 reopen authenticates both receipt bodies with the owner state");

                var alteredOwner = SqliteStateStore.ReadSchema4(save, catalog).LoadedProfile;
                var alteredReceipt = alteredOwner.economyReceipts.Single(value => value.id == quote);
                alteredReceipt.cashBefore++;
                alteredReceipt.cashAfter++;
                bool rejectedBridgeRewrite = false;
                try { SqliteStateStore.WriteSchema4Legacy(save, SqliteStateStore.CaptureSchema4Legacy(alteredOwner, Application.version)); }
                catch (InvalidDataException) { rejectedBridgeRewrite = true; }
                var unchanged = SqliteStateStore.ReadSchema4(save, catalog);
                Check(rejectedBridgeRewrite && unchanged.Commit == loaded.Commit &&
                    unchanged.LoadedProfile.economyReceipts.Single(value => value.id == quote).cashBefore == profile.cash &&
                    Observe(save, request).Status == CheckoutReceiptStatus.Replayed,
                    "bridge rollback protects the surviving economy receipt from a same-key balance rewrite");

                using (var db = new SqliteNative(save))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    try
                    {
                        db.Exec("SAVEPOINT checked_bodies");
                        var bad = new TypedCheckoutReceiptIntent(new StateCommandIdentity(slot, migrated.Generation, "fixture-corrupt"),
                            versions, migrated.OwnerReceipt.PhysicsIdentity, accepted, CanonicalIntent());
                        byte[] wrong = CheckoutReceiptResultCodec.Encode(new CheckoutReceiptResultBody("different-car", quote,
                            profile.cash, profile.cash, priorRevision, priorRevision + 1, priorCommit, priorCommit + 1, moves));
                        bool rejectedBeforeInsert = false;
                        try { TypedCheckoutReceiptStorage.InsertCanonical(db, bad, CheckoutReceiptResultCodec.Decode(wrong), Aggregate(db)); }
                        catch (InvalidDataException) { rejectedBeforeInsert = true; }
                        Check(rejectedBeforeInsert && TypedCheckoutReceiptStorage.ReadCanonical(db, bad).Status == CheckoutReceiptStatus.Absent,
                            "canonical writer checks paired facts before staging records");
                        SetDigest(db, TypedCheckoutReceiptStorage.Insert(db, bad, quote, wrong, Aggregate(db)));
                        Check(TypedCheckoutReceiptStorage.ReadCanonical(db, bad).Status == CheckoutReceiptStatus.OutcomeUnknown,
                            "keyed hashes for a mismatched result do not permit replay");
                        bool rejectedHistory = false;
                        try { TypedCheckoutReceiptStorage.ReadCanonicalHistory(db, migrated.Generation, synthetic.committed, profile.revision); }
                        catch (InvalidDataException) { rejectedHistory = true; }
                        Check(rejectedHistory, "full history also rejects logically mismatched authenticated bytes");
                        db.Exec("ROLLBACK TO checked_bodies");
                        db.Exec("RELEASE checked_bodies");

                        byte[] wrongBalance = CheckoutReceiptResultCodec.Encode(new CheckoutReceiptResultBody(car, quote,
                            profile.cash + 1, profile.cash + 1, priorRevision, priorRevision + 1, priorCommit, priorCommit + 1, moves));
                        SetDigest(db, TypedCheckoutReceiptStorage.Insert(db, bad, quote, wrongBalance, Aggregate(db)));
                        Check(TypedCheckoutReceiptStorage.ReadCanonical(db, bad).Status == CheckoutReceiptStatus.OutcomeUnknown,
                            "canonical replay refuses a rehashed result with balances that differ from its retained economy receipt");
                    }
                    finally { db.Exec("ROLLBACK"); }
                }

                using (var db = new SqliteNative(save))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    try
                    {
                        const string purchaseQuote = "fixture-split-stock";
                        var purchaseLine = new PartCartLine { action = CartAction.NewUnits, quantity = 2,
                            definitionId = profile.parts[0].definitionId, install = true, positions = new List<string> { "left" } };
                        var splitId = new StateCommandIdentity(slot, migrated.Generation, "fixture-split-stock");
                        TypedCheckoutReceiptIntent SplitRequest() => new TypedCheckoutReceiptIntent(splitId, versions,
                            migrated.OwnerReceipt.PhysicsIdentity, accepted, CheckoutReceiptIntentCodec.Encode(
                                new CheckoutReceiptIntentBody(car, purchaseQuote, accepted - 10, accepted + 10, 205,
                                    CartRowsSnapshot.Capture(new[] { purchaseLine }))));
                        var splitResult = new CheckoutReceiptResultBody(car, purchaseQuote, 500, 295, priorRevision,
                            priorRevision + 1, priorCommit, priorCommit + 1,
                            new[] { new CheckoutReceiptLineOutcome(CartAction.NewUnits, 205, 5, 0, 1, 1,
                                new[] { "new-left", "new-spare" }, Array.Empty<string>(), new[] { "removed-left" }) },
                            CheckoutReceiptHoldDisposition.Released);
                        var splitRequest = SplitRequest();
                        SetDigest(db, TypedCheckoutReceiptStorage.InsertCanonical(db, splitRequest, splitResult, Aggregate(db)));
                        var split = TypedCheckoutReceiptStorage.ReadCanonical(db, splitRequest);
                        var outcome = CheckoutReceiptResultCodec.Decode(TypedCheckoutReceiptRecords.Body(split.Result));
                        Check(split.Status == CheckoutReceiptStatus.Replayed && outcome.Lines[0].HeldUnits == 1 &&
                            outcome.Lines[0].ExpressUnits == 1 && outcome.Lines[0].Fee == 5 &&
                            outcome.Lines[0].Retained[0] == "removed-left" && outcome.HoldDisposition == CheckoutReceiptHoldDisposition.Released,
                            "canonical stock result retains split sourcing, express fee, displaced identity and released hold");
                        purchaseLine.positions.Clear();
                        bool rejectedPosition = false;
                        try { TypedCheckoutReceiptStorage.InsertCanonical(db, SplitRequest(), splitResult, Aggregate(db)); }
                        catch (InvalidDataException) { rejectedPosition = true; }
                        Check(rejectedPosition, "installed individual purchase with no selected positions cannot stage a canonical receipt");
                    }
                    finally { db.Exec("ROLLBACK"); }
                }

                string beforeEviction = Path.Combine(root, "checkout-history-with-domain.sqlite3");
                using (var db = new SqliteNative(save, true)) db.Backup(beforeEviction);
                Check(loaded.LoadedProfile.economyReceipts.RemoveAll(value => value.id == quote) == 1,
                    "the fixture evicts the short economy receipt while preserving the checkout command");
                var normal = SqliteStateStore.CaptureSchema4Legacy(loaded.LoadedProfile, Application.version);
                Task.Run(() => SqliteStateStore.WriteSchema4Legacy(save, normal)).GetAwaiter().GetResult();
                SqliteStateStore.DrainBackups();
                Check(Observe(save, request).Result.HashHex() == replayed.Result.HashHex() &&
                    Observe(save + ".bak", request).Result.HashHex() == replayed.Result.HashHex(),
                    "ordinary worker save and authenticated backup preserve replay after economy receipt eviction");
                string beforeReset = Path.Combine(root, "checkout-history-before-reset.sqlite3");
                using (var db = new SqliteNative(save, true)) db.Backup(beforeReset);

                var before = SqliteStateStore.ReadSchema4(save, catalog);
                before.LoadedProfile.lastEconomyUtcTicks = accepted - 1;
                bool rejectedClock = false;
                try { SqliteStateStore.WriteSchema4Legacy(save, SqliteStateStore.CaptureSchema4Legacy(before.LoadedProfile, Application.version)); }
                catch (InvalidDataException) { rejectedClock = true; }
                var verifiedClock = SqliteStateStore.ReadSchema4(save, catalog);
                Check(rejectedClock && verifiedClock.Commit == before.Commit &&
                    verifiedClock.LoadedProfile.lastEconomyUtcTicks == accepted,
                    "bridge rejects rolling the economy clock back past a retained checkout after eviction");
                var fresh = before.LoadedProfile.RestartKeepingPreferences(RuntimeEntropy.UtcNow.Ticks);
                fresh.storageCommit = before.Commit;
                MechanicsOwnership.Ensure(fresh, catalog);
                SqliteStateStore.WriteSchema4Legacy(save, SqliteStateStore.CaptureSchema4Legacy(fresh, Application.version), true);
                SqliteStateStore.DrainBackups();
                var reset = SqliteStateStore.ReadSchema4(save, catalog);
                Check(reset.Generation == migrated.Generation + 1 && Observe(save, request).Status == CheckoutReceiptStatus.Absent,
                    "reset advances the owner generation and removes the complete receipt");
                using (var db = new SqliteNative(save, true))
                    Check(db.Scalar("SELECT COUNT(*) FROM cart_checkout_intents") == "0" &&
                        db.Scalar("SELECT COUNT(*) FROM cart_checkout_results") == "0" &&
                        db.Scalar("SELECT COUNT(*) FROM record_integrity WHERE family IN ('cart_checkout_intents','cart_checkout_results')") == "0",
                        "reset cascades both BLOB children and retires their keyed integrity");

                string marker = "S07 checkout history RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture);
                output.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                output.AppendLine("S07 checkout history RESULT FAIL").AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(result, output.ToString(), Utf8);
            }
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name + ".");
            return args[index + 1];
        }

        static byte[] Aggregate(SqliteNative db)
        {
            string hex = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
            return Enumerable.Range(0, 32).Select(i => byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        }

        static void SetDigest(SqliteNative db, byte[] digest)
        {
            using (var write = db.Prepare("UPDATE state_meta SET value=? WHERE name='records_digest'"))
                write.Execute(TypedStateEncoding.ToLowerHex(digest));
        }

        static CheckoutReceiptObservation Observe(string path, TypedCheckoutReceiptIntent request)
        {
            using (var db = new SqliteNative(path, true))
            {
                db.Exec("BEGIN");
                var observed = TypedCheckoutReceiptStorage.ReadCanonical(db, request);
                db.Exec("COMMIT");
                return observed;
            }
        }
    }
}
#endif
