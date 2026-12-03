#if UNITY_EDITOR
using System;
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
    /// <summary>Focused isolated checks for typed checkout quote admission.</summary>
    public static class TypedCheckoutQuoteChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("S07 quote checks require batch Editor outside Play Mode.");
            string run = Argument(args, "--draglab-s07-quote-run");
            string source = Path.GetFullPath(Argument(args, "--draglab-s07-quote-source"));
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= 11 || run != Path.GetFileName(run) ||
                run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-quote-run diagnostic-<name>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07QUOTE", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new S07 quote diagnostic directory.");
            Directory.CreateDirectory(root);
            string save = Path.Combine(root, "quote-fixture.sqlite3");
            string priorPath = ProfileStore.VerificationPath;
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int count = 0;
            void Check(bool value, string label)
            {
                if (!value) throw new InvalidDataException("S07 typed checkout quote check failed: " + label);
                count++;
                report.AppendLine("PASS " + label);
            }
            void Reject(TypedCheckoutQuote quote, PlayerProfile owner, System.Collections.Generic.IReadOnlyList<PartCartLine> rows,
                long tick, ValuationPolicy policy, string label)
            {
                bool rejected = false;
                try { quote.Accept(owner, rows, tick, policy); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, label);
            }
            try
            {
                using (var original = new SqliteNative(source, true)) original.Backup(save);
                ProfileStore.VerificationPath = save;
                var owner = ProfileStore.Load();
                Check(ProfileStore.TryGetCommandOwner(owner, out var binding) && owner.SelectedCar != null,
                    "exact schema 3 backup loads with selected command owner");
                var hold = owner.inventory?.cart;
                Check(hold != null && hold.lines != null && hold.lines.Count > 0,
                    "source fixture includes ordered held cart rows");
                var rows = hold.lines.Select(line => line.Copy()).ToArray();
                var policy = ValuationPolicy.Defaults();
                long now = Math.Max(owner.lastEconomyUtcTicks, 1) + 10;
                if (owner.vehicleStock != null && owner.vehicleStock.completedRuns > 0)
                    Check(true, "fixture has completed race clock for reservation context");
                string digest, commit;
                using (var db = new SqliteNative(binding.CanonicalPath, true))
                {
                    digest = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
                    commit = db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'");
                }
                string sourceState = JsonUtility.ToJson(owner);
                long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
                var quote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                var operations = new System.Collections.Generic.List<CartQueryCheckOperation>();
                var previousOperations = CartQueryOperationScope.OperationsForChecks;
                ScopedCartPayment payment;
                try
                {
                    CartQueryOperationScope.OperationsForChecks = operations;
                    payment = quote.Accept(owner, rows, now, policy);
                }
                finally { CartQueryOperationScope.OperationsForChecks = previousOperations; }
                Check(payment != null && payment.Changes != null && payment.CarId == owner.SelectedCar.instanceId && payment.Rows.Count == rows.Length,
                    "same-clock unmodified quote accepts an owned typed payment");
                Check(operations.Count(operation => operation == CartQueryCheckOperation.Total) == 1 &&
                    payment.Changes.Identities.Length > 0, "acceptance evaluates one fresh total and still creates payable physical identities");
                Check(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == jsonBefore,
                    "issue and accept use no instrumented runtime JSON");
                Check(JsonUtility.ToJson(owner) == sourceState,
                    "accepted payment leaves borrowed owner, wear and assets unchanged");

                var copiedRows = rows.Select(line => line.Copy()).ToArray();
                var privateQuote = TypedCheckoutQuote.Issue(owner, copiedRows, now, 300, policy);
                copiedRows[0].quantity = copiedRows[0].quantity == 99 ? 98 : copiedRows[0].quantity + 1;
                Reject(privateQuote, owner, copiedRows, now, policy, "caller draft mutation after issue is rejected");
                Check(privateQuote.Terms.Rows.Count == rows.Length && JsonUtility.ToJson(owner) == sourceState,
                    "quote retains private ordered row capture without changing owner");
                var changedPositions = rows.Select(line => line.Copy()).ToArray();
                if (changedPositions[0].positions.Count != 0) throw new InvalidDataException("Fixture requires an empty position list.");
                changedPositions[0].positions = null;
                Reject(quote, owner, changedPositions, now, policy, "null and empty position lists are distinct captured draft values");

                var backwards = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                Reject(backwards, owner, rows, now - 1, policy, "backwards acceptance tick rejected");
                var expired = TypedCheckoutQuote.Issue(owner, rows, now, 1, policy);
                Check(expired.Accept(owner, rows, expired.Terms.ExpiresTick - 1, policy) != null,
                    "a fresh scoped evaluation accepts the last tick before quote expiry");
                Reject(expired, owner, rows, checked(now + TimeSpan.TicksPerSecond), policy, "expired quote rejected");
                Reject(quote, owner, rows, owner.lastEconomyUtcTicks - 1, policy, "acceptance before saved economy clock rejected");
                var receiptQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                var receipt = owner.economyReceipts.FirstOrDefault();
                Check(receipt != null, "fixture has retained economy receipts");
                string receiptId = receipt.id;
                receipt.id = receiptQuote.Terms.QuoteId;
                Reject(receiptQuote, owner, rows, now, policy, "duplicate quote receipt identity is rejected");
                receipt.id = receiptId;

                var nameQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                string originalName = owner.SelectedCar.customName;
                owner.SelectedCar.customName = (originalName ?? "") + " ";
                Reject(nameQuote, owner, rows, now, policy, "same-revision name mutation is stale");
                owner.SelectedCar.customName = originalName;
                var cashQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                owner.cash++;
                Reject(cashQuote, owner, rows, now, policy, "same-revision cash mutation is stale");
                owner.cash--;
                int cash = owner.cash;
                owner.cash = 0;
                var insufficient = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                Reject(insufficient, owner, rows, now, policy, "unchanged insufficient balance fails at acceptance");
                owner.cash = cash;
                var holdQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                int oldQuantity = owner.inventory.cart.lines[0].quantity;
                owner.inventory.cart.lines[0].quantity = oldQuantity == 99 ? 98 : oldQuantity + 1;
                Reject(holdQuote, owner, rows, now, policy, "same-revision hold content mutation is stale");
                owner.inventory.cart.lines[0].quantity = oldQuantity;

                var stockIndex = owner.inventory.market.index;
                var stock = PartsMarket.Stock(owner, owner.catalog.Find(rows[0].definitionId));
                var warmedStockIndex = owner.inventory.market.index;
                owner.inventory.market.index = stockIndex;
                Check(stock != null && warmedStockIndex != null, "fixture exposes exact held product stock delivery facts and a warm index");
                var stockQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                int delivery = stock.deliveryPercent;
                stock.deliveryPercent = delivery == 99 ? 98 : delivery + 1;
                Reject(stockQuote, owner, rows, now, policy, "same-revision stock delivery mutation is stale");
                stock.deliveryPercent = delivery;
                owner.inventory.market.index = warmedStockIndex;
                try
                {
                    var duplicateAliasQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                    stock.definitions.Add(stock.definitions[0]);
                    try
                    {
                        Reject(duplicateAliasQuote, owner, rows, now, policy,
                            "malformed live shelf is rejected even with an existing stock index");
                    }
                    finally { stock.definitions.RemoveAt(stock.definitions.Count - 1); }
                    Check(duplicateAliasQuote.Accept(owner, rows, now, policy) != null,
                        "repaired live aliases are observed in the next owner turn without replacing the warm index");
                }
                finally { owner.inventory.market.index = stockIndex; }

                CheckHeldWithoutShelf(owner, rows, stock, now, policy, Check);

                var brakeBinding = owner.SelectedCar.installed.slots.FirstOrDefault(slot => slot.slot == PartCategory.Brakes.ToString());
                var brake = brakeBinding == null ? null : owner.parts.FirstOrDefault(part => part.instanceId == brakeBinding.partInstanceId);
                Check(brake != null, "fixture exposes selected installed brake identity");
                var brakeQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                float brakeHealth = brake.condition.health;
                int brakeServiceCount = brake.condition.serviceCount;
                brake.condition.health = Math.Max(0f, brakeHealth - .001f);
                brake.condition.serviceCount = checked(brakeServiceCount + 1);
                Reject(brakeQuote, owner, rows, now, policy, "same-revision installed brake condition and history mutation is stale");
                brake.condition.health = brakeHealth;
                brake.condition.serviceCount = brakeServiceCount;

                var authored = owner.catalog.Find(rows[0].definitionId);
                Check(authored != null, "fixture authored held product exists");
                var authoredQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                string authoredName = authored.name;
                authored.name = authoredName + " edited";
                Reject(authoredQuote, owner, rows, now, policy, "same-revision authored catalogue edit is stale");
                authored.name = authoredName;

                var used = owner.inventory.dealer.FirstOrDefault(offer => offer.IsPart &&
                    owner.catalog.Find(offer.DefinitionId).reputationRequired <= owner.reputation && offer.part.condition.health > .01f);
                Check(used != null, "fixture exposes used-dealer condition source");
                var usedRows = new[] { new PartCartLine { action = CartAction.BuyUsed,
                    assetId = used.Id, definitionId = used.DefinitionId } };
                var usedQuote = TypedCheckoutQuote.Issue(owner, usedRows, now, 300, policy);
                float usedHealth = used.part.condition.health;
                used.part.condition.health -= .001f;
                Reject(usedQuote, owner, usedRows, now, policy, "same-revision used-dealer condition edit is stale at the same price");
                used.part.condition.health = usedHealth;

                var equalPolicyQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                var equalPolicy = ValuationPolicy.Defaults();
                Check(equalPolicyQuote.Accept(owner, rows, now, equalPolicy) != null,
                    "deep value-equivalent policy accepts");
                var changedPolicyQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                var changedPolicy = ValuationPolicy.Defaults();
                changedPolicy.buyers[0].parts += .125;
                Reject(changedPolicyQuote, owner, rows, now, changedPolicy, "deep same-revision policy edit is stale");

                var changedRows = rows.Select(line => line.Copy()).ToArray();
                if (changedRows.Length > 1) Array.Reverse(changedRows);
                else changedRows[0].destination = changedRows[0].destination == InventoryKind.Storage ? InventoryKind.Car : InventoryKind.Storage;
                Reject(TypedCheckoutQuote.Issue(owner, rows, now, 300, policy), owner, changedRows, now, policy,
                    "ordered or destination draft edit is stale");

                Check(JsonUtility.ToJson(owner) == sourceState, "all admission accepts and rejects leave live profile unchanged");
                using (var db = new SqliteNative(binding.CanonicalPath, true))
                    Check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == digest &&
                        db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == commit,
                        "all quote operations leave durable save unchanged");

                var ownerQuote = TypedCheckoutQuote.Issue(owner, rows, now, 300, policy);
                string otherSave = Path.Combine(root, "other-owner.sqlite3");
                using (var original = new SqliteNative(source, true)) original.Backup(otherSave);
                ProfileStore.VerificationPath = otherSave;
                var otherOwner = ProfileStore.Load();
                Check(ProfileStore.TryGetCommandOwner(otherOwner, out var otherBinding) && !binding.Equals(otherBinding),
                    "second fixture registers a distinct selected save owner");
                Reject(ownerQuote, otherOwner, rows, now, policy, "quote bound to previous owner is rejected");

                string marker = "S07 typed checkout quote RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 typed checkout quote RESULT FAIL count=" + count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                ProfileStore.VerificationPath = priorPath;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "typed-checkout-quote-checks.txt"), report.ToString(), Utf8);
            }
        }

        static void CheckHeldWithoutShelf(PlayerProfile owner, PartCartLine[] rows, NewPartStock stock, long now,
            ValuationPolicy policy, Action<bool, string> check)
        {
            var market = owner.inventory.market;
            var hold = owner.inventory.cart;
            if (rows.Length != 1 || rows[0].quantity != 1 || market.generation < 1 ||
                hold.supply.Count != 1 || hold.supply[0].units != 4)
                throw new InvalidDataException("Fixture requires one four-unit held set and a prior market generation.");
            var repeated = new[] { rows[0].Copy() };
            repeated[0].quantity = 2;
            var sourceIndex = market.index;
            int slot = market.parts.IndexOf(stock);
            int oldGeneration = hold.supply[0].generation;
            market.parts.RemoveAt(slot);
            market.index = null;
            hold.supply[0].generation = market.generation - 1;
            hold.lines[0].quantity = 2;
            try
            {
                var quote = TypedCheckoutQuote.Issue(owner, repeated, now, 300, policy);
                var payment = quote.Accept(owner, repeated, now, policy);
                check(payment.ReleasesHold && payment.Supply.Count == 2 &&
                    payment.Supply.All(line => line.StockSourceOrdinal == -1 && line.LocalUnits == 0 &&
                        line.CurrentGenerationHeldUnits == 0) && payment.Supply[0].HeldUnits == 4 &&
                    payment.Supply[0].ExpressUnits == 0 && payment.Supply[1].HeldUnits == 0 &&
                    payment.Supply[1].ExpressUnits == 4 && quote.DeliveryFee == payment.Supply[1].Fee && quote.DeliveryFee > 0,
                    "a prior-generation hold without a shelf supplies four units once and charges express only on the other set");
            }
            finally
            {
                hold.lines[0].quantity = rows[0].quantity;
                hold.supply[0].generation = oldGeneration;
                market.parts.Insert(slot, stock);
                market.index = sourceIndex;
            }
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                throw new ArgumentException("Missing " + name + " value.");
            return args[index + 1];
        }
    }
}
#endif
