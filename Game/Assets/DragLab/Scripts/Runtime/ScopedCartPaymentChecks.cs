#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Disposable differential checks for S07 owner-scoped payable application.</summary>
    public static class ScopedCartPaymentChecks
    {
        const string RunFlag = "--draglab-s07-payment-run";
        const uint Seed = 20261202u;

        sealed class Report
        {
            readonly StringBuilder body = new StringBuilder();
            internal int Passed, Failed;
            internal void Check(string name, bool pass, string evidence)
            {
                if (pass) Passed++; else Failed++;
                body.Append(pass ? "PASS|" : "FAIL|").Append(name).Append('|').AppendLine(evidence ?? "");
                if (!pass) Debug.LogError("S07_PAYMENT|FAIL|" + name + "|" + evidence);
            }
            internal string Text => body.ToString();
        }

        /// <summary>Entry point for the disposable Editor diagnostic runner.</summary>
        public static void RunStandalone()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !Environment.GetCommandLineArgs().Contains("-batchmode"))
                throw new InvalidOperationException("S07 payment checks require a separate batch Editor outside play mode.");
            string folder = ReportFolder();
            if (Directory.Exists(folder)) throw new IOException("Choose a fresh payment diagnostic folder.");
            Directory.CreateDirectory(folder);
            var report = new Report();
            report.Check("report-path", true, "path=" + folder);
            try { BuildAndRun(report); }
            catch (Exception error)
            {
                report.Check("runner-completed", false, error.GetType().FullName + " | " + error.Message);
                Debug.LogError("S07_PAYMENT|runner-exception|" + error);
            }
            finally
            {
                string result = report.Failed == 0 ? "PASS" : "FAIL";
                var output = new StringBuilder()
                    .AppendLine("S07_SCOPED_PAYMENT_DIFFERENTIAL_V1")
                    .AppendLine("candidate=ScopedCartPayment.Apply on disposable owner")
                    .AppendLine("reference=LegacyPayableCartReference.Issue and TryCommit on separate disposable owner")
                    .AppendLine("query=OrderedCartQueryProjection.TotalOnly using accepted input and owner reservations")
                    .AppendLine("result=" + result)
                    .AppendLine("passed=" + report.Passed.ToString(CultureInfo.InvariantCulture))
                    .AppendLine("failed=" + report.Failed.ToString(CultureInfo.InvariantCulture))
                    .Append(report.Text);
                File.WriteAllText(Path.Combine(folder, "S07_SCOPED_PAYMENT_DIFFERENTIAL.txt"), output.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
                Debug.Log("S07_PAYMENT|" + result + "|passed=" + report.Passed + "|failed=" + report.Failed + "|report=" + folder);
            }
            if (report.Failed != 0)
                throw new InvalidOperationException("S07 scoped payment checks failed; see " + Path.Combine(folder, "S07_SCOPED_PAYMENT_DIFFERENTIAL.txt"));
        }

        static string ReportFolder()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (!String.Equals(args[i], RunFlag, StringComparison.Ordinal)) continue;
                if (i + 1 >= args.Length || String.IsNullOrWhiteSpace(args[i + 1]))
                    throw new ArgumentException(RunFlag + " must be followed by a report folder.");
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07PAYMENT"));
                string path = Path.GetFullPath(args[i + 1]);
                if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(RunFlag + " report folder must be below reports/save-refactor/S07PAYMENT/<name>.");
                return path;
            }
            throw new ArgumentException("Pass --draglab-s07-payment-run followed by reports/save-refactor/S07PAYMENT/<name>.");
        }

        static PlayerProfile Clone(PlayerProfile source)
        {
            var copy = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(source));
            copy.storageCommit = source.storageCommit;
            MechanicsOwnership.Ensure(copy, source.catalog);
            return copy;
        }

        static void BuildAndRun(Report report)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out PlayerProfile baseline, out string carId, Seed);
            var car = baseline.cars.Single(value => value.instanceId == carId);
            var saleDefinition = baseline.catalog.parts
                .Where(part => part != null && part.price >= 0 && baseline.catalog.Fits(baseline.catalog.Spec(car.vehicleId), part))
                .Where(part => PartsMarket.Stock(baseline, part)?.units > 0)
                .OrderBy(part => part.id, StringComparer.Ordinal).FirstOrDefault();
            var buyDefinition = baseline.catalog.parts
                .Where(part => part != null && part.price >= 0 && part.id != saleDefinition?.id && baseline.catalog.Fits(baseline.catalog.Spec(car.vehicleId), part))
                .Where(part => PartsMarket.Stock(baseline, part)?.units > 0)
                .OrderBy(part => part.id, StringComparer.Ordinal).FirstOrDefault();
            if (saleDefinition == null || buyDefinition == null)
                throw new InvalidOperationException("The normalized fixture lacks two distinct compatible stocked definitions.");
            string saleId = PartOperations.Buy(baseline, baseline.catalog, carId, saleDefinition.id, false);
            if (String.IsNullOrWhiteSpace(saleId)) throw new InvalidOperationException("Could not create a real owned sale asset.");

            var mixed = new[]
            {
                new PartCartLine { action = CartAction.NewSet, definitionId = buyDefinition.id, quantity = 1 },
                new PartCartLine { action = CartAction.SellPart, definitionId = saleDefinition.id, assetId = saleId, quantity = 1 }
            };
            var policy = ValuationPolicy.Defaults();
            var fundingQuery = QueryTotal(Clone(baseline), carId, mixed, policy, CartPreviewCharacterizationFixtures.FixedNowTicks + 1000);
            int payable = fundingQuery.Total;
            var payOwner = Clone(baseline);
            payOwner.cash = Math.Max(0, payable);
            report.Check("fixture/sale-funded", payable < LegacyCartQueryReference.Total(Clone(baseline), carId, new[] { mixed[0] }, policy,
                    CartPreviewCharacterizationFixtures.FixedNowTicks + 1000),
                "net=" + payable + ";grossPurchase=" + LegacyCartQueryReference.Total(Clone(baseline), carId, new[] { mixed[0] }, policy,
                    CartPreviewCharacterizationFixtures.FixedNowTicks + 1000));
            ComparePayment(report, "mixed-sale-funded-purchase", payOwner, carId, mixed, policy,
                CartPreviewCharacterizationFixtures.FixedNowTicks + 1000, false, saleId, saleDefinition.id, buyDefinition.id);

            var holdRows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = buyDefinition.id, quantity = 1 } };
            var holdOwner = Clone(baseline);
            holdOwner.cash = 100000000;
            CartReservations.Capture(holdOwner, carId, holdRows);
            ComparePayment(report, "reserved-set-release", holdOwner, carId, holdRows, policy,
                CartPreviewCharacterizationFixtures.FixedNowTicks + 2000, true, null, null, buyDefinition.id);
            for (int race = 0; race < CartReservations.LifetimeRaces; race++) VehicleListings.AfterRace(holdOwner, holdOwner.catalog);
            ComparePayment(report, "race-nine-past-generation-hold", holdOwner, carId, holdRows, policy,
                CartPreviewCharacterizationFixtures.FixedNowTicks + 2500, true, null, null, buyDefinition.id, expectPastHold: true);

            TireSale(report, baseline, carId, policy, CartPreviewCharacterizationFixtures.FixedNowTicks + 3000);
            var wetClutch = baseline.catalog.parts.First(part => part.category == PartCategory.Clutch &&
                part.clutchEnvironment == ClutchEnvironment.Wet && part.reputationRequired <= baseline.reputation);
            var wetRows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = wetClutch.id, quantity = 1 } };
            ComparePayment(report, "wet-clutch-purchase", baseline, carId, wetRows, policy,
                CartPreviewCharacterizationFixtures.FixedNowTicks + 3500, false, null, null, wetClutch.id);
            FailureVectors(report, baseline, carId, holdRows, policy, CartPreviewCharacterizationFixtures.FixedNowTicks + 4000);
            CheckoutAliasSharing(report, baseline);
        }

        static void ComparePayment(Report report, string name, PlayerProfile source, string carId, PartCartLine[] rows,
            ValuationPolicy policy, long now, bool expectRelease, string expectedSaleId, string expectedSaleDefinition,
            string expectedPurchaseDefinition, bool expectPastHold = false)
        {
            var owner = Clone(source);
            var referenceOwner = Clone(source);
            string before = JsonUtility.ToJson(owner);
            var input = CartQueryInput.Capture(rows);
            var total = QueryTotal(owner, carId, rows, policy, now);
            long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            ScopedCartPayment payment;
            // Force the checkout turn through its own cold alias snapshot even
            // when the standalone query above accessed an in-memory index.
            owner.inventory.market.index = null;
            using var aliases = new ScopedMarketReadSet.CheckoutAliasRead(owner);
            using (RuntimeDataEncodingProbe.Measure("s07-scoped-payment/" + name))
            {
                using var scope = new CartQueryOperationScope(owner, includeReadProvenance: false,
                    trustTypedVehicleListingsProof: true, checkoutAliases: aliases);
                var refreshed = OrderedCartQueryProjection.EvaluateCheckoutTotal(scope, carId, input,
                    ReservedBuildContext.FromImportedResults(null), policy, new CartQueryClockInput(now));
                report.Check("live-checkout-total/" + name,
                    refreshed.RequestError == null && refreshed.TotalResult is { Success: true, HasTotal: true } &&
                    refreshed.TotalResult.Total == total.Total,
                    "The live checkout scope produces the same fresh total as the standalone evaluator.");
                payment = ScopedCartPayment.Apply(owner, carId, input, refreshed.TotalResult, policy,
                    issuedTicks: now, acceptedTicks: now + 1, borrowedCatalog: scope.GetCatalog(), checkoutAliases: aliases);
            }
            int expectedBuilds = CartReservations.Active(owner) || rows.Any(row =>
                row.action == CartAction.NewSet || row.action == CartAction.NewUnits) ? 1 : 0;
            report.Check("aliases/shared-owner-turn/" + name, aliases.BuildCount == expectedBuilds,
                "ownerTurnBuilds=" + aliases.BuildCount + ";expected=" + expectedBuilds);
            long jsonDelta = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount - jsonBefore;

            var quote = LegacyPayableCartReference.Issue(referenceOwner, carId, rows, now, 60, policy);
            bool committed = LegacyPayableCartReference.TryCommit(referenceOwner, quote, now + 1, policy, _ => true,
                out PlayerProfile referenceResult, out string referenceError);
            if (!committed || referenceResult == null)
            {
                report.Check("reference/" + name, false, referenceError ?? "Reference did not publish a candidate.");
                return;
            }
            bool sourceReadOnly = before == JsonUtility.ToJson(owner);
            bool cashParity = payment.Changes.Succeeded && payment.Changes.HasCashDelta &&
                payment.Changes.CashBefore == source.cash && payment.Changes.CashAfter == referenceResult.cash &&
                payment.Changes.CashDelta == referenceResult.cash - source.cash;
            bool purchaseIdentityParity = PurchaseParity(payment, source, referenceResult, expectedPurchaseDefinition, rows.Length);
            bool saleParity = expectedSaleId == null
                ? payment.Sales.Count == 0
                : payment.Sales.Count == 1 && payment.Sales[0].AssetId == expectedSaleId &&
                    payment.Sales[0].Value >= 0 && payment.Sales[0].IncludedIds.Contains(expectedSaleId) &&
                    total.SaleRows != null && total.SaleRows.Length == 1 && payment.Sales[0].Value == total.SaleRows[0].RoundedPrice &&
                    payment.Sales[0].IncludedIds.SequenceEqual(referenceResult.economyReceipts.Last().disposed) &&
                    referenceResult.inventory.dealer.Any(stock => stock != null && stock.Id == expectedSaleId &&
                        stock.part != null && stock.part.definitionId == expectedSaleDefinition && stock.paidPrice == payment.Sales[0].Value &&
                        payment.Changes.Dealer.Any(change => change.Part != null && !change.IsUnit && !change.Deleted &&
                            payment.ResolveIdentity(change.Identity) == stock.Id && change.PaidPrice == stock.paidPrice &&
                            change.Part.DefinitionId == stock.part.definitionId && ConditionParity(change.Part.Condition, stock.part.condition) &&
                            change.Part.Condition.Elements.Select(member => payment.ResolveIdentity(member.Id))
                                .SequenceEqual(stock.part.condition.elements.Select(member => member.id))));
            bool holdParity = payment.ReleasesHold == expectRelease &&
                (expectRelease ? referenceResult.inventory.cart == null :
                    (source.inventory.cart == null ? referenceResult.inventory.cart == null : referenceResult.inventory.cart != null));
            report.Check("differential/" + name, committed && referenceError == null && sourceReadOnly && cashParity &&
                purchaseIdentityParity && saleParity && holdParity,
                "total=" + total.Total + ";referenceCash=" + referenceResult.cash + ";candidateCashAfter=" + payment.Changes.CashAfter +
                ";identities=" + (payment.Changes.Identities?.Length ?? 0) + ";sales=" + payment.Sales.Count +
                ";releasesHold=" + payment.ReleasesHold + ";ownerUnchanged=" + sourceReadOnly + ";referenceCommitted=" + committed +
                ";candidateJsonDelta=" + jsonDelta + ";referenceError=" + (referenceError ?? "none"));
            report.Check("encoding/no-runtime-json-" + name, jsonDelta == 0, "candidateApplyJsonCalls=" + jsonDelta);
            var debits = payment.Supply.Where(effect => effect.StockSourceOrdinal >= 0).GroupBy(effect => effect.StockSourceOrdinal)
                .ToDictionary(group => group.Key, group => group.Sum(effect => effect.LocalUnits + effect.CurrentGenerationHeldUnits));
            bool stockParity = source.inventory.market.parts.Count == referenceResult.inventory.market.parts.Count;
            for (int stockIndex = 0; stockParity && stockIndex < source.inventory.market.parts.Count; stockIndex++)
            {
                var beforeStock = source.inventory.market.parts[stockIndex];
                var afterStock = referenceResult.inventory.market.parts[stockIndex];
                debits.TryGetValue(stockIndex, out int debit);
                stockParity = beforeStock.definitions.SequenceEqual(afterStock.definitions) && beforeStock.units - debit == afterStock.units;
            }
            report.Check("supply/exact-stock-" + name, stockParity, "exactDebitedProducts=" + debits.Count);
            var priced = total.PurchaseRows ?? Array.Empty<CartQueryPurchaseRow>();
            bool fulfilled = priced.Length == payment.Supply.Count && priced.Select((expected, index) =>
            {
                var actual = payment.Supply[index];
                return actual.RowIndex == expected.RowIndex && actual.QuantityOrdinal == expected.QuantityOrdinal &&
                    actual.LocalUnits + actual.HeldUnits == expected.LocalUnits && actual.ExpressUnits == expected.ExpressUnits &&
                    actual.Fee == expected.Fee;
            }).All(value => value);
            report.Check("supply/exact-delivery-" + name, fulfilled,
                "fulfilledUnits=" + payment.Supply.Sum(line => line.LocalUnits + line.HeldUnits + line.ExpressUnits) +
                ";expressUnits=" + payment.Supply.Sum(line => line.ExpressUnits) + ";expressFee=" + payment.Supply.Sum(line => line.Fee));

            if (rows.Any(row => row.install) && expectedPurchaseDefinition != null)
            {
                string slot = source.catalog.Find(expectedPurchaseDefinition).category.ToString();
                string oldId = source.cars.Single(car => car.instanceId == carId).installed.slots.Single(binding => binding.slot == slot).partInstanceId;
                var retained = payment.Changes.Parts.SingleOrDefault(part => payment.ResolveIdentity(part.Identity) == oldId);
                var expected = referenceResult.parts.Single(part => part.instanceId == oldId);
                bool sameOriginal = retained != null && !retained.Deleted && retained.Location == expected.location &&
                    retained.StorageId == expected.storageId && ConditionParity(retained.Condition, expected.condition) &&
                    retained.Condition.Elements.Select(member => payment.ResolveIdentity(member.Id)).SequenceEqual(expected.condition.elements.Select(member => member.id));
                report.Check("installation/displaced-original-" + name, sameOriginal, "originalIdentity=" + oldId);
            }

            if (expectedSaleId != null)
            {
                var expiredOwner = Clone(source);
                string expiredBefore = JsonUtility.ToJson(expiredOwner);
                var expiredTotal = QueryTotal(expiredOwner, carId, rows, policy, now);
                long expiry = checked(now + TimeSpan.FromSeconds(policy.quoteSeconds).Ticks);
                string expiryError = CaptureError(() => ScopedCartPayment.Apply(expiredOwner, carId,
                    CartQueryInput.Capture(rows), expiredTotal, policy, issuedTicks: now, acceptedTicks: expiry));
                report.Check("failure/sale-expiry-atomic-" + name,
                    expiryError == "Quote expired or clock moved backwards. Refresh." && JsonUtility.ToJson(expiredOwner) == expiredBefore,
                    "acceptedAtExpiry=true;error=" + (expiryError ?? "none") + ";ownerUnchanged=" + (JsonUtility.ToJson(expiredOwner) == expiredBefore));
            }

            if (expectRelease)
            {
                bool reservedSupply = payment.Supply.Sum(line => line.HeldUnits) > 0 && payment.Supply.All(line => line.RowIndex == 0 &&
                    (expectPastHold ? line.CurrentGenerationHeldUnits == 0 : line.StockSourceOrdinal >= 0 && line.CurrentGenerationHeldUnits == line.HeldUnits) &&
                    line.LocalUnits >= 0 && line.ExpressUnits >= 0 && line.Fee >= 0);
                report.Check("reservation/supply-disposition-" + name, reservedSupply,
                    "supplyLines=" + payment.Supply.Count + ";held=" + String.Join(",", payment.Supply.Select(line => line.HeldUnits)) +
                    ";currentGenerationHeld=" + String.Join(",", payment.Supply.Select(line => line.CurrentGenerationHeldUnits)));
            }

            if (payment.Sales.Count > 0)
            {
                bool immutable = false;
                try { ((System.Collections.Generic.IList<string>)payment.Sales[0].IncludedIds)[0] = "mutated"; }
                catch (NotSupportedException) { immutable = true; }
                report.Check("sales/immutable-" + name, immutable && payment.Sales[0].IncludedIds[0] == expectedSaleId,
                    "includedIdsCount=" + payment.Sales[0].IncludedIds.Count + ";mutationRejected=" + immutable);
            }
        }

        static bool PurchaseParity(ScopedCartPayment payment, PlayerProfile source, PlayerProfile reference,
            string definitionId, int rowCount)
        {
            var identities = payment.Changes.Identities ?? Array.Empty<CartApplyIdentity>();
            if (definitionId == null) return identities.Length == 0;
            if (identities.Length == 0 || identities.Any(identity => identity.RowIndex < 0 || identity.RowIndex >= rowCount)) return false;
            var snapshots = (payment.Changes.Parts ?? Array.Empty<CartApplyPartSnapshot>())
                .Where(part => part != null && !part.Deleted && part.InsertionOrdinal >= 0 && part.DefinitionId == definitionId).ToArray();
            var beforeIds = new System.Collections.Generic.HashSet<string>(source.parts.Select(part => part.instanceId), StringComparer.Ordinal);
            var oracle = reference.parts.Where(part => part != null && !beforeIds.Contains(part.instanceId) &&
                part.definitionId == definitionId).ToArray();
            if (snapshots.Length != 1 || oracle.Length != 1) return false;
            var candidate = snapshots[0];
            var expected = oracle[0];
            string resolvedId = payment.ResolveIdentity(candidate.InstanceId);
            return !String.IsNullOrWhiteSpace(resolvedId) && candidate.Identity == candidate.InstanceId &&
                candidate.Version == expected.version && candidate.DefinitionId == expected.definitionId &&
                candidate.Location == expected.location && candidate.StorageId == expected.storageId &&
                candidate.Slot == expected.slot && payment.ResolveIdentity(candidate.OwnerId) == expected.ownerId &&
                ConditionParity(candidate.Condition, expected.condition) &&
                identities.Select(value => value.TokenOrdinal).Distinct().Count() == identities.Length;
        }

        static bool ConditionParity(CartApplyConditionSnapshot actual, ComponentCondition expected)
        {
            if (actual == null || expected == null || actual.Health != expected.health || actual.Failed != expected.failed ||
                actual.FailureReason != expected.failureReason || actual.Elements == null || expected.elements == null ||
                actual.Elements.Length != expected.elements.Length) return false;
            if ((actual.Clutch == null) != (expected.clutch == null)) return false;
            if (actual.Clutch != null && (actual.Clutch.Version != expected.clutch.version ||
                actual.Clutch.OilLitres != expected.clutch.oilLitres || actual.Clutch.OilCondition != expected.clutch.oilCondition)) return false;
            var elements = actual.Elements;
            for (int i = 0; i < elements.Length; i++)
            {
                var left = elements[i]; var right = expected.elements[i];
                if (left == null || right == null)
                {
                    if (left != null || right != null) return false;
                    continue;
                }
                if (left.TypeName != right.GetType().FullName || left.Role != right.role || left.DefinitionId != right.definitionId || left.Health != right.health ||
                    left.Severity != right.severity || left.Cylinder != right.cylinder || left.Valve != right.valve ||
                    left.WearRemainder != right.wearRemainder || left.Fault != right.fault) return false;
                var tire = right as TireCondition;
                if (left.TireFailed != (tire != null && tire.failed) || left.FailureReason != tire?.failureReason ||
                    left.TemperatureC != (tire?.temperatureC ?? 0) || left.SlipEnergyJ != (tire?.slipEnergyJ ?? 0) ||
                    left.DistanceM != (tire?.distanceM ?? 0) || left.LastContactWorkJ != (tire?.lastContactWorkJ ?? 0) ||
                    left.ConsumedLife != (tire?.consumedLife ?? 0) || left.RunningSeconds != (tire?.runningSeconds ?? 0)) return false;
            }
            return true;
        }

        static void TireSale(Report report, PlayerProfile source, string carId, ValuationPolicy policy, long now)
        {
            var tire = source.catalog.parts.Where(part => part != null && part.category == PartCategory.Tires && part.price >= 0 &&
                    source.catalog.Fits(source.catalog.Spec(source.cars.Single(car => car.instanceId == carId).vehicleId), part))
                .Where(part => PartsMarket.Stock(source, part)?.units > 0)
                .OrderBy(part => part.id, StringComparer.Ordinal).FirstOrDefault();
            if (tire == null)
            {
                report.Check("tire/source-fixture", false, "No real four-unit stocked tire definition is available.");
                return;
            }
            var owner = Clone(source);
            owner.cash = 100000000;
            var tirePurchase = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = tire.id, quantity = 1 } };
            ComparePayment(report, "tire-set-purchase", owner, carId, tirePurchase, policy, now, false, null, null, tire.id);
            tirePurchase[0].install = true;
            ComparePayment(report, "tire-set-purchase-and-install", owner, carId, tirePurchase, policy, now + 1,
                false, null, null, tire.id);

            owner = Clone(source);
            string root = PartOperations.Buy(owner, owner.catalog, carId, tire.id, false);
            if (String.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Could not create a real tire set with exact member identities.");
            // The old transaction normalizes a purchase before it becomes an owned asset.
            // Establish those four identities once, before cloning either comparison side.
            MechanicsOwnership.Ensure(owner, owner.catalog);
            var condition = owner.parts.Single(part => part.instanceId == root).condition;
            condition.tires[2].health = .63f;
            condition.tires[2].consumedLife = .37;
            condition.tires[2].distanceM = 14000;
            TireDynamics.SyncSummary(condition);
            var sale = new[] { new PartCartLine { action = CartAction.SellPart, definitionId = tire.id, assetId = root, quantity = 1 } };
            ComparePayment(report, "tire-set-sale", owner, carId, sale, policy, now, false, root, tire.id, null);
        }

        static void FailureVectors(Report report, PlayerProfile source, string carId, PartCartLine[] rows,
            ValuationPolicy policy, long now)
        {
            var poor = Clone(source);
            poor.cash = 0;
            var poorBefore = JsonUtility.ToJson(poor);
            var input = CartQueryInput.Capture(rows);
            var total = QueryTotal(poor, carId, rows, policy, now);
            string insufficient = CaptureError(() => ScopedCartPayment.Apply(poor, carId, input, total, policy,
                issuedTicks: now, acceptedTicks: now + 1));
            report.Check("failure/insufficient-cash-is-atomic", insufficient == "Insufficient cash or changed prices; nothing purchased." &&
                JsonUtility.ToJson(poor) == poorBefore,
                "error=" + (insufficient ?? "none") + ";ownerUnchanged=" + (JsonUtility.ToJson(poor) == poorBefore));

            var invalid = Clone(source);
            string invalidBefore = JsonUtility.ToJson(invalid);
            string invalidTotal = CaptureError(() => ScopedCartPayment.Apply(invalid, carId, input, null, policy,
                issuedTicks: now, acceptedTicks: now + 1));
            report.Check("failure/missing-total-rejected", invalidTotal != null && invalidTotal.Contains("validated payable total") &&
                JsonUtility.ToJson(invalid) == invalidBefore,
                "error=" + (invalidTotal ?? "none") + ";ownerUnchanged=" + (JsonUtility.ToJson(invalid) == invalidBefore));
        }

        static void CheckoutAliasSharing(Report report, PlayerProfile source)
        {
            var owner = Clone(source);
            var stock = owner.inventory.market.parts.FirstOrDefault(row => row != null && row.units > 0 &&
                row.definitions != null && row.definitions.Any(id => owner.catalog.Find(id) != null));
            if (stock == null)
            {
                report.Check("aliases/stale-index-live-read", false, "Fixture has no stocked definition alias.");
                return;
            }
            string alias = stock.definitions.First(id => owner.catalog.Find(id) != null);
            var definition = owner.catalog.Find(alias);
            int sourceUnits = stock.units;
            if (definition == null)
            {
                report.Check("aliases/stale-index-live-read", false, "Fixture alias has no catalog definition.");
                return;
            }
            var wrongRow = owner.inventory.market.parts.FirstOrDefault(row => row != null && !ReferenceEquals(row, stock) &&
                row.definitions != null && row.definitions.Any(id => owner.catalog.Find(id) != null));
            if (wrongRow == null)
            {
                report.Check("aliases/stale-index-live-read", false, "Fixture has no second stock row for stale-index injection.");
                return;
            }
            // Warm the in-memory market index, then deliberately point its alias
            // at a different shelf row while leaving the live row data intact.
            PartsMarket.Stock(owner, definition);
            owner.inventory.market.index[alias] = wrongRow;
            int staleOrdinal;
            using (var staleMarket = ScopedMarketReadSet.OpenBorrowed(owner))
            {
                bool staleFound = staleMarket.TryReadStockSource(definition, out var staleSource);
                staleOrdinal = staleSource.Ordinal;
                report.Check("aliases/stale-index-control", staleFound && staleOrdinal == owner.inventory.market.parts.IndexOf(wrongRow),
                    "observedStaleOrdinal=" + staleOrdinal + ";injectedWrongOrdinal=" + owner.inventory.market.parts.IndexOf(wrongRow));
            }
            using (var aliases = new ScopedMarketReadSet.CheckoutAliasRead(owner))
            {
                using (var market = ScopedMarketReadSet.OpenBorrowedForCheckout(owner, aliases))
                {
                    bool found = market.TryReadStockSource(definition, out var sourceRow, inspectLiveAliases: true);
                    report.Check("aliases/stale-index-live-read", found && staleOrdinal != sourceRow.Ordinal &&
                        sourceRow.Ordinal == owner.inventory.market.parts.IndexOf(stock),
                        "staleIndexOrdinal=" + owner.inventory.market.parts.IndexOf(wrongRow) +
                        ";liveOrdinal=" + sourceRow.Ordinal + ";expectedOrdinal=" + owner.inventory.market.parts.IndexOf(stock));
                }
                report.Check("aliases/live-read-builds-once", aliases.BuildCount == 1,
                    "readerBuilds=" + aliases.BuildCount);
            }

            // Move an existing alias between owner turns. This fixture covers the
            // complete catalogue, so there is no unassigned alias to add.
            string nextAlias = wrongRow.definitions.First(id => owner.catalog.Find(id) != null);
            wrongRow.definitions.Remove(nextAlias);
            stock.definitions.Add(nextAlias);
            var nextDefinition = owner.catalog.Find(nextAlias);
            owner.inventory.market.index = null;
            using (var aliases = new ScopedMarketReadSet.CheckoutAliasRead(owner))
            {
                using var first = ScopedMarketReadSet.OpenBorrowedForCheckout(owner, aliases);
                using var second = ScopedMarketReadSet.OpenBorrowedForCheckout(owner, aliases);
                bool decodedNewAlias = first.TryReadStockSource(nextDefinition, out var freshSource);
                int beforeFirst = first.Available(nextDefinition);
                int beforeSecond = second.Available(nextDefinition);
                var firstTake = first.Consume(nextDefinition, 1);
                int afterFirst = first.Available(nextDefinition);
                var secondTake = second.Consume(nextDefinition, 1);
                int afterSecond = second.Available(nextDefinition);
                bool independent = decodedNewAlias && freshSource.Ordinal == owner.inventory.market.parts.IndexOf(stock) &&
                    firstTake.Quote.LocalUnits > 0 && secondTake.Quote.LocalUnits > 0 &&
                    afterFirst < beforeFirst && afterSecond < beforeSecond && beforeFirst == beforeSecond &&
                    stock.units == sourceUnits;
                report.Check("aliases/next-owner-turn-and-independent-overlays",
                    aliases.BuildCount == 1 && independent,
                    "nextOwnerTurnBuilds=" + aliases.BuildCount + ";newAliasOrdinal=" + freshSource.Ordinal +
                    ";expectedOrdinal=" + owner.inventory.market.parts.IndexOf(stock) + ";before=" + beforeFirst +
                    ";firstLocal=" + firstTake.Quote.LocalUnits + ";firstAfter=" + afterFirst +
                    ";secondLocal=" + secondTake.Quote.LocalUnits + ";secondAfter=" + afterSecond);
            }
        }

        static string CaptureError(Action action)
        {
            try { action(); return null; }
            catch (Exception error) { return error.Message; }
        }

        static CartQueryTotalResult QueryTotal(PlayerProfile owner, string carId, PartCartLine[] rows,
            ValuationPolicy policy, long now)
        {
            var result = OrderedCartQueryProjection.Evaluate(owner, carId, CartQueryInput.Capture(rows),
                ReservedBuildContext.FromImportedResults(null), CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None,
                policy, new CartQueryClockInput(now), true, false, includeReadProvenance: false);
            if (result.RequestError != null) throw new InvalidOperationException(result.RequestError.ErrorMessage);
            if (result.TotalResult == null || !result.TotalResult.Success || !result.TotalResult.HasTotal)
                throw new InvalidOperationException("TotalOnly failed: " + result.TotalResult?.ErrorType + " | " + result.TotalResult?.ErrorMessage);
            return result.TotalResult;
        }
    }
}
#endif
