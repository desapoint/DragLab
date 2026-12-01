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
    /// <summary>Isolated differential checks for the S07 frozen payable checkout route.</summary>
    public static class LegacyPayableCartChecks
    {
        const string ReportFlag = "-draglabS07PayableReportFolder";
        const uint Seed = 20261201u;

        sealed class Report
        {
            readonly StringBuilder text = new StringBuilder();
            public int Passed { get; private set; }
            public int Failed { get; private set; }
            public void Vector(string name, bool pass, string evidence)
            {
                if (pass) Passed++; else Failed++;
                text.Append(pass ? "PASS|" : "FAIL|").Append(name).Append('|').AppendLine(evidence ?? "");
                if (!pass) Debug.LogError("S07_PAYABLE|vector-failed|" + name + "|" + evidence);
            }
            public void Open(string name, string reason) => text.Append("OPEN|").Append(name).Append('|').AppendLine(reason);
            public string Text => text.ToString();
        }

        public static void RunBatch()
        {
            string folder = ReportFolder();
            if (EditorApplication.isPlayingOrWillChangePlaymode || !Environment.GetCommandLineArgs().Contains("-batchmode"))
                throw new InvalidOperationException("S07 payable checks require a separate batch Editor outside play mode.");
            Directory.CreateDirectory(folder);
            var report = new Report();
            report.Vector("report-path", true, "operator supplied path=" + folder);
            try
            {
                BuildAndRun(report);
            }
            catch (Exception error)
            {
                report.Vector("runner-completed", false, error.GetType().FullName + " | " + error.Message);
                report.Open("remaining-vectors", "runner stopped before reaching the remaining explicitly listed cases");
                Debug.LogError("S07_PAYABLE|runner-exception|" + error);
            }
            finally
            {
                string result = report.Failed == 0 && !report.Text.Contains("OPEN|") ? "PASS" : "FAIL";
                string body = "S07_PAYABLE_BASELINE_ORACLE_V1\n" +
                    "baseline=3d8818b\n" +
                    "candidate=live PartCart.Quote -> MechanicsTransactions.Try -> PartCart.Checkout\n" +
                    "reference=LegacyPayableCartReference.Issue -> TryCommit on separate disposable clones\n" +
                    "result=" + result + "\npassed=" + report.Passed.ToString(CultureInfo.InvariantCulture) +
                    "\nfailed=" + report.Failed.ToString(CultureInfo.InvariantCulture) + "\n" + report.Text;
                File.WriteAllText(Path.Combine(folder, "S07_PAYABLE_BASELINE_ORACLE.txt"), body.Replace("\r\n", "\n"), new UTF8Encoding(false));
                Debug.Log("S07_PAYABLE|" + result + "|passed=" + report.Passed + "|failed=" + report.Failed + "|report=" + folder);
            }
            if (report.Failed != 0 || report.Text.Contains("OPEN|"))
                throw new InvalidOperationException("S07 payable baseline checks have failures or open vectors; see " + Path.Combine(folder, "S07_PAYABLE_BASELINE_ORACLE.txt"));
        }

        static string ReportFolder()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (!String.Equals(args[i], ReportFlag, StringComparison.Ordinal)) continue;
                if (i + 1 >= args.Length || String.IsNullOrWhiteSpace(args[i + 1]))
                    throw new ArgumentException(ReportFlag + " requires a nonempty path.");
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor"));
                string path = Path.GetFullPath(args[i + 1]);
                if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(ReportFlag + " must name a new reports/save-refactor/S07* directory.");
                string first = path.Substring(root.Length + 1).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (!first.StartsWith("S07", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(ReportFlag + " must name a path under reports/save-refactor/S07*.");
                return path;
            }
            throw new ArgumentException("Pass an explicit report path with " + ReportFlag + ".");
        }

        static PlayerProfile Clone(PlayerProfile source)
        {
            var result = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(source));
            result.storageCommit = source.storageCommit;
            // Prepare a valid disposable pre-quote owner. Unity's inline JSON creates
            // empty optional objects such as RecoveryWork during the fixture clone.
            MechanicsOwnership.Ensure(result, source.catalog);
            return result;
        }

        static void BuildAndRun(Report report)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out PlayerProfile fixture, out string carId, Seed);
            OwnedCar car = fixture.cars.Single(value => value.instanceId == carId);
            PartDefinition offer = fixture.catalog.parts
                .Where(value => value != null && value.price >= 0 && fixture.catalog.Fits(fixture.catalog.Spec(car.vehicleId), value))
                .Where(value => PartsMarket.Stock(fixture, value)?.units > 0)
                .OrderBy(value => value.id, StringComparer.Ordinal).FirstOrDefault();
            if (offer == null) throw new InvalidOperationException("No authored compatible stocked offer for the S07 payable fixture.");
            string saleId = PartOperations.Buy(fixture, fixture.catalog, carId, offer.id, false);
            if (String.IsNullOrEmpty(saleId)) throw new InvalidOperationException("Could not create a real loose sale asset on the disposable fixture.");
            PartDefinition buy = fixture.catalog.parts
                .Where(value => value != null && value.id != offer.id && value.price >= 0 && fixture.catalog.Fits(fixture.catalog.Spec(car.vehicleId), value))
                .Where(value => PartsMarket.Stock(fixture, value)?.units > 0)
                .OrderBy(value => value.id, StringComparer.Ordinal).FirstOrDefault();
            if (buy == null) throw new InvalidOperationException("No second authored compatible stocked offer for mixed payable fixture.");

            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks + 1000;
            var mixed = new[]
            {
                new PartCartLine { action = CartAction.SellPart, definitionId = offer.id, assetId = saleId, quantity = 1 },
                new PartCartLine { action = CartAction.NewSet, definitionId = buy.id, quantity = 1 }
            };
            int payable = LegacyCartQueryReference.Total(Clone(fixture), carId, mixed, policy, now);
            int grossPurchase = LegacyCartQueryReference.Total(Clone(fixture), carId, new[] { mixed[1] }, policy, now);
            fixture.cash = Math.Max(0, payable);
            report.Vector("fixture/sale-funds-purchase", payable < grossPurchase && fixture.cash < grossPurchase,
                "netPayable=" + payable + ";grossPurchase=" + grossPurchase + ";startingCash=" + fixture.cash + ";saleProceedsRequired=true");
            QuoteAndPay(report, "mixed-sale-funded-purchase", fixture, carId, mixed, now, policy);
            QuoteRejections(report, fixture, carId, mixed, now, policy);
            SaleExpiry(report, fixture, carId, mixed, now);
            FailureAndFreshness(report, fixture, carId, mixed, now, policy);
            ReservationAndEngineVectors(report, fixture, carId, buy, now, policy);
            UnitPayments(report, fixture, carId, now, policy);
        }

        static void QuoteAndPay(Report report, string name, PlayerProfile source, string carId, PartCartLine[] rows, long now, ValuationPolicy policy)
        {
            var liveSource = Clone(source);
            var refSource = Clone(source);
            PartCartQuote liveQuote = null;
            LegacyPayableCartReference.QuoteData refQuote = null;
            var liveQuoteIds = Observe(() => liveQuote = PartCart.Quote(liveSource, carId, rows, now, 60, policy));
            var refQuoteIds = Observe(() => refQuote = LegacyPayableCartReference.Issue(refSource, carId, rows, now, 60, policy));
            bool identityMap = IdentityMap(liveQuoteIds, refQuoteIds, out var identityPairs);
            report.Vector("quote/" + name, liveQuote.total == refQuote.Total && liveQuote.revision == refQuote.Revision &&
                liveQuote.issued == refQuote.Issued && liveQuote.expires == refQuote.Expires && liveQuote.carId == refQuote.CarId &&
                !String.IsNullOrEmpty(liveQuote.id) && !String.IsNullOrEmpty(refQuote.Id) && identityMap &&
                identityPairs.Any(pair => pair.Item1 == liveQuote.id && pair.Item2 == refQuote.Id),
                "total=" + liveQuote.total + ";referenceTotal=" + refQuote.Total + ";identityEvents=" + liveQuoteIds.Length + ";identityMapping=" + identityMap);

            PlayerProfile liveResult = null; string liveError = null;
            bool liveSaved = false;
            var liveCheckoutIds = Observe(() => liveSaved = MechanicsTransactions.Try(liveSource, liveSource.catalog, liveQuote.revision,
                candidate => PartCart.Checkout(candidate, liveQuote, now + 1, policy), _ => true, out liveResult, out liveError));
            PlayerProfile refResult = null; string refError = null;
            bool refSaved = false;
            var refCheckoutIds = Observe(() => refSaved = LegacyPayableCartReference.TryCommit(refSource, refQuote, now + 1, policy, _ => true, out refResult, out refError));
            identityMap &= IdentityMap(liveCheckoutIds, refCheckoutIds, out var checkoutPairs);
            identityPairs.AddRange(checkoutPairs);
            bool fullProfileParity = identityMap && CanonicalProfile(liveResult, identityPairs) == CanonicalProfile(refResult, null);
            bool saleMoved = liveResult.inventory.dealer.Any(stock => stock.part != null && stock.part.instanceId == rows[0].assetId) &&
                refResult.inventory.dealer.Any(stock => stock.part != null && stock.part.instanceId == rows[0].assetId);
            int beforeCount = source.parts.Count(part => part.definitionId == rows[1].definitionId && part.location == PartLocation.Inventory);
            var liveAdded = liveResult.parts.Where(part => part.definitionId == rows[1].definitionId && part.location == PartLocation.Inventory &&
                !source.parts.Any(prior => prior.instanceId == part.instanceId)).ToArray();
            var refAdded = refResult.parts.Where(part => part.definitionId == rows[1].definitionId && part.location == PartLocation.Inventory &&
                !source.parts.Any(prior => prior.instanceId == part.instanceId)).ToArray();
            bool purchasePresent = liveAdded.Length == refAdded.Length && liveAdded.Length == 1 &&
                liveResult.parts.Count(part => part.definitionId == rows[1].definitionId && part.location == PartLocation.Inventory) == beforeCount + 1 &&
                refResult.parts.Count(part => part.definitionId == rows[1].definitionId && part.location == PartLocation.Inventory) == beforeCount + 1;
            bool receipt = liveResult.economyReceipts.Any(item => item.id == liveQuote.id && item.cashAfter == liveResult.cash) &&
                refResult.economyReceipts.Any(item => item.id == refQuote.Id && item.cashAfter == refResult.cash);
            report.Vector("checkout/" + name, liveSaved && refSaved && liveError == null && refError == null &&
                liveResult.cash == refResult.cash && saleMoved && purchasePresent && receipt && fullProfileParity,
                "live=" + liveSaved + ";reference=" + refSaved + ";cash=" + liveResult.cash + ";referenceCash=" + refResult.cash +
                ";saleMoved=" + saleMoved + ";purchaseCountAndIdentityEvents=" + purchasePresent + ";receipts=" + receipt +
                ";fullProfileParity=" + fullProfileParity + ";mappedIdentityEvents=" + (liveCheckoutIds.Length + liveQuoteIds.Length));
        }

        static string[] Observe(Action action)
        {
            var observation = RuntimeEntropy.BeginIdentityObservation(1024);
            try { action(); }
            finally { observation.Dispose(); }
            if (observation.Overflowed) throw new InvalidOperationException("Identity observation overflowed; no identity parity is credited.");
            return Enumerable.Range(0, observation.Count).Select(index =>
            {
                var item = observation.EventAt(index);
                return item.Scope + "-" + item.Value.ToString("N");
            }).ToArray();
        }

        static bool IdentityMap(string[] left, string[] right, out System.Collections.Generic.List<Tuple<string, string>> pairs)
        {
            pairs = new System.Collections.Generic.List<Tuple<string, string>>();
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
            {
                int a = left[i].Length - 33, b = right[i].Length - 33;
                if (a <= 0 || b <= 0 || !String.Equals(left[i].Substring(0, a), right[i].Substring(0, b), StringComparison.Ordinal)) return false;
                pairs.Add(Tuple.Create(left[i], right[i]));
            }
            return true;
        }

        static string CanonicalProfile(PlayerProfile profile, System.Collections.Generic.IEnumerable<Tuple<string, string>> pairs)
        {
            string json = JsonUtility.ToJson(profile);
            foreach (var pair in (pairs ?? Enumerable.Empty<Tuple<string, string>>()).OrderByDescending(item => item.Item1.Length))
                json = json.Replace("\"" + pair.Item1 + "\"", "\"" + pair.Item2 + "\"");
            return json;
        }

        static void QuoteRejections(Report report, PlayerProfile source, string carId, PartCartLine[] rows, long now, ValuationPolicy policy)
        {
            var l = Clone(source); var r = Clone(source);
            var lq = PartCart.Quote(l, carId, rows, now, 1, policy);
            var rq = LegacyPayableCartReference.Issue(r, carId, rows, now, 1, policy);
            foreach (long tick in new[] { now - 1, now, lq.expires - 1, lq.expires })
            {
                bool le = TryCheckout(l, lq, tick, policy, out _, out string lm);
                bool re = TryReference(r, rq, tick, policy, out _, out string rm);
                // Only the expiry boundary is intended to be a checkout error. Earlier valid ticks
                // still obey the quoted sequence; issue-boundary and expiry-1 are independently recorded.
                bool expectedReject = tick == now - 1 || tick == lq.expires;
                report.Vector("clock/" + TickName(tick, now, lq.expires), le == !expectedReject && re == !expectedReject && lm == rm,
                    "tick=" + tick + ";liveRejected=" + !le + ";referenceRejected=" + !re + ";liveError=" + lm + ";referenceError=" + rm);
                // Recreate quotes for the next tick since successful commits mutate only their own profiles.
                if (tick != lq.expires)
                {
                    l = Clone(source); r = Clone(source);
                    lq = PartCart.Quote(l, carId, rows, now, 1, policy);
                    rq = LegacyPayableCartReference.Issue(r, carId, rows, now, 1, policy);
                }
            }
        }

        static void SaleExpiry(Report report, PlayerProfile source, string carId, PartCartLine[] rows, long now)
        {
            var policy = ValuationPolicy.Defaults();
            policy.quoteSeconds = 1;
            var live = Clone(source);
            var frozen = Clone(source);
            var liveQuote = PartCart.Quote(live, carId, rows, now, 30, policy);
            var frozenQuote = LegacyPayableCartReference.Issue(frozen, carId, rows, now, 30, policy);
            long expiry = checked(now + TimeSpan.TicksPerSecond);
            bool liveSaved = TryCheckout(live, liveQuote, expiry, policy, out var liveResult, out string liveError);
            bool frozenSaved = TryReference(frozen, frozenQuote, expiry, policy, out var frozenResult, out string frozenError);
            bool rejected = !liveSaved && !frozenSaved && ReferenceEquals(liveResult, live) &&
                ReferenceEquals(frozenResult, frozen) && liveError == frozenError &&
                liveError == "Quote expired or clock moved backwards. Refresh.";
            report.Vector("clock/sale-expiry-before-cart-expiry",
                liveQuote.expires > expiry && frozenQuote.Expires > expiry && rejected,
                "saleExpiry=" + expiry + ";cartExpiry=" + liveQuote.expires + ";liveError=" + liveError + ";referenceError=" + frozenError);
        }

        static void FailureAndFreshness(Report report, PlayerProfile source, string carId, PartCartLine[] rows, long now, ValuationPolicy policy)
        {
            var l = Clone(source); var r = Clone(source);
            var lq = PartCart.Quote(l, carId, rows, now, 30, policy);
            var rq = LegacyPayableCartReference.Issue(r, carId, rows, now, 30, policy);
            string lb = JsonUtility.ToJson(l), rb = JsonUtility.ToJson(r);
            bool lpersist = false, rpersist = false;
            bool ls = MechanicsTransactions.Try(l, l.catalog, lq.revision, candidate => PartCart.Checkout(candidate, lq, now + 1, policy),
                _ => { lpersist = true; return false; }, out PlayerProfile lc, out string le);
            bool rs = LegacyPayableCartReference.TryCommit(r, rq, now + 1, policy,
                _ => { rpersist = true; return false; }, out PlayerProfile rc, out string re);
            report.Vector("persistence/callback-rejection", !ls && !rs && lpersist && rpersist && le == re &&
                JsonUtility.ToJson(l) == lb && JsonUtility.ToJson(r) == rb && ReferenceEquals(lc, l) && ReferenceEquals(rc, r),
                "liveError=" + le + ";referenceError=" + re + ";sourceUnchanged=true;callbacks=" + lpersist + "/" + rpersist);

            foreach (string control in new[] { "cash", "policy", "same-revision-profile" })
            {
                l = Clone(source); r = Clone(source);
                lq = PartCart.Quote(l, carId, rows, now, 30, policy);
                rq = LegacyPayableCartReference.Issue(r, carId, rows, now, 30, policy);
                ValuationPolicy changedPolicy = policy;
                if (control == "cash") { l.cash--; r.cash--; }
                else if (control == "policy") { changedPolicy = ValuationPolicy.Defaults(); changedPolicy.usedPartFraction += .01; }
                else { l.cars[0].customName += "-freshness-probe"; r.cars[0].customName += "-freshness-probe"; }
                bool lok = TryCheckout(l, lq, now + 1, changedPolicy, out _, out string lerr);
                bool rok = TryReference(r, rq, now + 1, changedPolicy, out _, out string rerr);
                string expected = control == "policy" ? "Pricing policy changed; review the cart again."
                    : "Assets or offers changed; review the cart again.";
                report.Vector("freshness/" + control, !lok && !rok && lerr == rerr && lerr == expected,
                    "liveRejected=" + !lok + ";referenceRejected=" + !rok + ";liveError=" + lerr + ";referenceError=" + rerr);
            }

            l = Clone(source); r = Clone(source);
            lq = PartCart.Quote(l, carId, rows, now, 30, policy); rq = LegacyPayableCartReference.Issue(r, carId, rows, now, 30, policy);
            l.cars[0].customName += "-priority"; r.cars[0].customName += "-priority";
            var stricterPolicy = ValuationPolicy.Defaults(); stricterPolicy.usedPartFraction += .02;
            bool lpriority = TryCheckout(l, lq, lq.expires, stricterPolicy, out _, out string lpriorityError);
            bool rpriority = TryReference(r, rq, rq.Expires, stricterPolicy, out _, out string rpriorityError);
            report.Vector("freshness/expiry-before-profile-and-policy", !lpriority && !rpriority && lpriorityError == rpriorityError &&
                lpriorityError == "Cart quote stale, expired or already purchased.",
                "liveError=" + lpriorityError + ";referenceError=" + rpriorityError);
            lpriority = TryCheckout(l, lq, now + 1, stricterPolicy, out _, out lpriorityError);
            rpriority = TryReference(r, rq, now + 1, stricterPolicy, out _, out rpriorityError);
            report.Vector("freshness/profile-before-policy", !lpriority && !rpriority && lpriorityError == rpriorityError &&
                lpriorityError == "Assets or offers changed; review the cart again.",
                "liveError=" + lpriorityError + ";referenceError=" + rpriorityError);
        }

        static void ReservationAndEngineVectors(Report report, PlayerProfile source, string carId, PartDefinition offer, long now, ValuationPolicy policy)
        {
            var rows = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = offer.id, quantity = 1 } };
            var exact = Clone(source); exact.cash = 100000000; CartReservations.Capture(exact, carId, rows);
            var mismatch = Clone(exact);
            mismatch.inventory.cart.lines[0].definitionId = source.catalog.parts.First(item => item.id != offer.id && item.price >= 0 &&
                source.catalog.Fits(source.catalog.Spec(source.cars.Single(c => c.instanceId == carId).vehicleId), item)).id;
            foreach (var pair in new[] { Tuple.Create("exact", exact, true), Tuple.Create("same-car-mismatched", mismatch, false) })
            {
                var l = Clone(pair.Item2); var r = Clone(pair.Item2);
                var lq = PartCart.Quote(l, carId, rows, now, 30, policy);
                var rq = LegacyPayableCartReference.Issue(r, carId, rows, now, 30, policy);
                bool lok = TryCheckout(l, lq, now + 1, policy, out PlayerProfile lc, out string le);
                bool rok = TryReference(r, rq, now + 1, policy, out PlayerProfile rc, out string re);
                report.Vector("reservation/" + pair.Item1, lok && rok && le == re &&
                    (pair.Item3 ? lc.inventory.cart == null && rc.inventory.cart == null : lc.inventory.cart != null && rc.inventory.cart != null),
                    "live=" + lok + ";reference=" + rok + ";remainingHold=" + (lc.inventory.cart != null) + "/" + (rc.inventory.cart != null) + ";errors=" + le + "/" + re);
            }

            var oldGeneration = Clone(source); oldGeneration.cash = 100000000;
            DealerStock oldUsed = oldGeneration.inventory.dealer.FirstOrDefault(stock => stock != null && stock.IsPart);
            if (oldUsed == null) report.Open("reservation/race-nine-old-used-listing", "normalized authored fixture did not provide a real held used-part listing");
            var oldRows = oldUsed == null ? rows : new[] { rows[0], new PartCartLine { action = CartAction.BuyUsed,
                definitionId = oldUsed.DefinitionId, assetId = oldUsed.Id, quantity = 1 } };
            CartReservations.Capture(oldGeneration, carId, oldRows);
            for (int completed = 0; completed < CartReservations.LifetimeRaces; completed++)
                VehicleListings.AfterRace(oldGeneration, oldGeneration.catalog);
            bool oldExact = oldUsed != null && oldGeneration.inventory.cart != null && oldGeneration.inventory.cart.generation < oldGeneration.inventory.market.generation &&
                CartReservations.Active(oldGeneration) && CartReservations.Matches(oldGeneration, carId, oldRows) &&
                (oldUsed == null || oldGeneration.inventory.dealer.Any(stock => stock.Id == oldUsed.Id));
            var oldLive = Clone(oldGeneration); var oldFrozen = Clone(oldGeneration);
            var oldLq = PartCart.Quote(oldLive, carId, oldRows, now, 30, policy);
            var oldRq = LegacyPayableCartReference.Issue(oldFrozen, carId, oldRows, now, 30, policy);
            bool oldLok = TryCheckout(oldLive, oldLq, now + 1, policy, out PlayerProfile oldLc, out string oldLe);
            bool oldRok = TryReference(oldFrozen, oldRq, now + 1, policy, out PlayerProfile oldRc, out string oldRe);
            report.Vector("reservation/old-exact-generation-hold", oldExact && oldLok && oldRok && oldLe == oldRe &&
                oldLc.cash == oldRc.cash && oldLc.inventory.market.generation == oldRc.inventory.market.generation && oldLc.inventory.cart == null && oldRc.inventory.cart == null,
                "sourceHoldGeneration=" + oldGeneration.inventory.cart.generation + ";marketGeneration=" + oldGeneration.inventory.market.generation +
                ";live=" + oldLok + ";reference=" + oldRok + ";errors=" + oldLe + "/" + oldRe);
            var expired = Clone(oldGeneration); VehicleListings.AfterRace(expired, expired.catalog);
            bool expiredNotActive = expired.inventory.cart != null && CartReservations.SameCart(expired, carId, oldRows) && !CartReservations.Active(expired) &&
                (oldUsed == null || !expired.inventory.dealer.Any(stock => stock.Id == oldUsed.Id));
            report.Vector("reservation/expired-at-race-plus-ten", expiredNotActive,
                "completedRuns=" + expired.vehicleStock.completedRuns + ";priorExpiresRun=" + (oldGeneration.inventory.cart?.expiresRun ?? -1) +
                ";active=" + CartReservations.Active(expired) + ";recordRetained=" + (expired.inventory.cart != null) +
                ";oldHeldUsedReleased=" + (oldUsed == null || !expired.inventory.dealer.Any(stock => stock.Id == oldUsed.Id)));

            EngineMove(report, "attached-to-storage", Clone(source), carId, source.cars.Single(c => c.instanceId == carId).engineAssemblyId,
                InventoryKind.Storage, SharedInventory.Storage, now, policy);
            FailedDetachCommit(report, Clone(source), carId, now, policy);
            try
            {
                var engineFixture = Clone(source);
                var detached = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(engineFixture, carId);
                report.Vector("engine/actual-detach-to-storage-fixture", detached != null && detached.storageId == SharedInventory.Storage &&
                    String.IsNullOrEmpty(detached.parentVehicleId), "engine=" + (detached == null ? "missing" : detached.instanceId));
                EngineMove(report, "storage-to-garage", Clone(engineFixture), carId, detached.instanceId,
                    InventoryKind.Storage, SharedInventory.Garage, now, policy);
                EngineMove(report, "storage-to-car", Clone(engineFixture), carId, detached.instanceId,
                    InventoryKind.Car, carId, now, policy);
                var transfer = Clone(source);
                transfer.cash = 1000000;
                string model = transfer.cars.Single(item => item.instanceId == carId).vehicleId;
                var offerForSameModel = transfer.vehicleStock.listings.First(item => !item.used && item.model == model);
                string targetId = VehicleCollection.Buy(transfer, transfer.catalog, offerForSameModel);
                string transferEngine = transfer.cars.Single(item => item.instanceId == carId).engineAssemblyId;
                CompareOccupiedTargetQuote(report, transfer, carId, transferEngine, targetId, now, policy);
                CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(transfer, targetId);
                EngineMove(report, "attached-to-compatible-empty-car", transfer, carId, transferEngine,
                    InventoryKind.Car, targetId, now, policy);
            }
            catch (Exception error)
            {
                report.Open("engine/whole-engine-move", error.GetType().FullName + " | " + error.Message);
            }
        }

        static void FailedDetachCommit(Report report, PlayerProfile source, string carId, long now, ValuationPolicy policy)
        {
            string engineId = source.cars.Single(car => car.instanceId == carId).engineAssemblyId;
            var rows = new[] { new PartCartLine { action = CartAction.Move, assetId = engineId,
                destination = InventoryKind.Storage, destinationId = SharedInventory.Storage, quantity = 1 } };
            var live = Clone(source); var frozen = Clone(source);
            var lq = PartCart.Quote(live, carId, rows, now, 30, policy);
            var rq = LegacyPayableCartReference.Issue(frozen, carId, rows, now, 30, policy);
            string beforeLive = JsonUtility.ToJson(live), beforeFrozen = JsonUtility.ToJson(frozen);
            bool liveReachedDetachedCandidate = false, referenceReachedDetachedCandidate = false;
            bool lok = MechanicsTransactions.Try(live, live.catalog, lq.revision,
                candidate => PartCart.Checkout(candidate, lq, now + 1, policy), candidate =>
                {
                    var moved = candidate.engines.SingleOrDefault(item => item.instanceId == engineId);
                    liveReachedDetachedCandidate = moved != null && String.IsNullOrEmpty(moved.parentVehicleId) && moved.storageId == SharedInventory.Storage;
                    return false;
                }, out PlayerProfile lc, out string le);
            bool rok = LegacyPayableCartReference.TryCommit(frozen, rq, now + 1, policy, candidate =>
            {
                var moved = candidate.engines.SingleOrDefault(item => item.instanceId == engineId);
                referenceReachedDetachedCandidate = moved != null && String.IsNullOrEmpty(moved.parentVehicleId) && moved.storageId == SharedInventory.Storage;
                return false;
            }, out PlayerProfile rc, out string re);
            report.Vector("engine/detached-candidate-commit-failure", !lok && !rok && liveReachedDetachedCandidate &&
                referenceReachedDetachedCandidate && le == re && JsonUtility.ToJson(live) == beforeLive &&
                JsonUtility.ToJson(frozen) == beforeFrozen && ReferenceEquals(lc, live) && ReferenceEquals(rc, frozen),
                "candidateDetached=" + liveReachedDetachedCandidate + "/" + referenceReachedDetachedCandidate +
                ";sourceStillAttached=" + source.cars.Single(car => car.instanceId == carId).engineAssemblyId +
                ";errors=" + le + "/" + re);
        }

        static void EngineMove(Report report, string name, PlayerProfile source, string carId, string engineId,
            InventoryKind destination, string destinationId, long now, ValuationPolicy policy)
        {
            if (String.IsNullOrEmpty(engineId))
            {
                report.Open("engine/" + name, "fixture has no actual engine identity for this move");
                return;
            }
            var row = new PartCartLine
            {
                action = CartAction.Move, assetId = engineId,
                destination = destination, destinationId = destinationId, quantity = 1
            };
            CompareSinglePayment(report, "engine/" + name, source, carId, row, now, policy, candidate =>
            {
                var engine = candidate.engines.Single(item => item.instanceId == engineId);
                return destination == InventoryKind.Car
                    ? engine.parentVehicleId == destinationId && candidate.cars.Single(item => item.instanceId == destinationId).engineAssemblyId == engineId
                    : String.IsNullOrEmpty(engine.parentVehicleId) && engine.storageId == destinationId &&
                        !candidate.cars.Any(item => item.engineAssemblyId == engineId);
            });
        }

        static void CompareOccupiedTargetQuote(Report report, PlayerProfile source, string carId, string engineId,
            string targetId, long now, ValuationPolicy policy)
        {
            var rows = new[] { new PartCartLine { action = CartAction.Move, assetId = engineId,
                destination = InventoryKind.Car, destinationId = targetId } };
            var live = Clone(source);
            var frozen = Clone(source);
            string liveBefore = JsonUtility.ToJson(live), frozenBefore = JsonUtility.ToJson(frozen);
            string liveError = CaptureError(() => PartCart.Quote(live, carId, rows, now, 30, policy));
            string frozenError = CaptureError(() => LegacyPayableCartReference.Issue(frozen, carId, rows, now, 30, policy));
            report.Vector("engine/occupied-target-rejects-after-candidate-detach",
                liveError == frozenError && liveError == "Detach the current engine first." &&
                liveBefore == JsonUtility.ToJson(live) && frozenBefore == JsonUtility.ToJson(frozen),
                "liveError=" + liveError + ";referenceError=" + frozenError);
        }

        static string CaptureError(Action action)
        {
            try { action(); return null; }
            catch (InvalidOperationException error) { return error.Message; }
        }

        static bool TryCheckout(PlayerProfile p, PartCartQuote quote, long now, ValuationPolicy policy, out PlayerProfile committed, out string error)
        {
            return MechanicsTransactions.Try(p, p.catalog, quote.revision, candidate => PartCart.Checkout(candidate, quote, now, policy),
                _ => true, out committed, out error);
        }

        static bool TryReference(PlayerProfile p, LegacyPayableCartReference.QuoteData quote, long now, ValuationPolicy policy,
            out PlayerProfile committed, out string error)
        {
            return LegacyPayableCartReference.TryCommit(p, quote, now, policy, _ => true, out committed, out error);
        }

        static void UnitPayments(Report report, PlayerProfile fixture, string carId, long now, ValuationPolicy policy)
        {
            var source = Clone(fixture);
            source.cash = 1000000;
            var car = source.cars.Single(item => item.instanceId == carId);
            string tireId = car.installed.slots.Single(binding => binding.slot == PartCategory.Tires.ToString()).partInstanceId;
            var tirePack = source.parts.Single(part => part.instanceId == tireId);
            var original = tirePack.condition.tires[0];
            string position = InventoryUnits.Positions(source, car, tirePack.definitionId, "tire")[0];
            var newLine = new PartCartLine
            {
                action = CartAction.NewUnits, definitionId = tirePack.definitionId, role = "tire",
                quantity = 2, install = true
            };
            newLine.positions.Add(position);
            CompareSinglePayment(report, "unit/new-two-install-one", source, carId, newLine, now, policy, candidate =>
            {
                var fitted = candidate.parts.Single(part => part.instanceId == tireId).condition.tires[0];
                var removed = candidate.looseEngineElements.SingleOrDefault(unit => unit.element.id == original.id);
                return fitted.id != original.id && removed?.element.health == original.health &&
                    candidate.looseEngineElements.Count == source.looseEngineElements.Count + 2;
            });

            var spare = InventoryUnits.Buy(source, carId, tirePack.definitionId, "tire");
            spare.element.health = .67f;
            string spareId = spare.element.id;
            var sellLine = new PartCartLine
            {
                action = CartAction.SellUnit, definitionId = spare.definitionId, assetId = spareId, role = "tire"
            };
            CompareSinglePayment(report, "unit/sell-loose-worn-tire", source, carId, sellLine, now, policy,
                candidate => !candidate.looseEngineElements.Any(unit => unit.element.id == spareId) &&
                    candidate.inventory.dealer.Any(item => item.IsUnit && item.Id == spareId && item.unit.element.health == .67f));

            uint usedSeed = Seed ^ 0xb379df21u;
            var stock = CartPreviewCharacterizationFixtures.AddUsedUnit(source, "s07-old-unit", ref usedSeed);
            string usedId = stock.Id;
            var usedLine = new PartCartLine
            {
                action = CartAction.BuyUsed, definitionId = stock.DefinitionId, assetId = usedId, role = stock.unit.element.role
            };
            CompareSinglePayment(report, "unit/buy-real-used-unit", source, carId, usedLine, now, policy,
                candidate => !candidate.inventory.dealer.Any(item => item.Id == usedId) &&
                    candidate.looseEngineElements.Any(item => item.element.id == usedId &&
                        item.element.GetType() == stock.unit.element.GetType() && item.element.health == stock.unit.element.health &&
                        item.element.fault == stock.unit.element.fault));
        }

        static void CompareSinglePayment(Report report, string name, PlayerProfile source, string carId, PartCartLine row,
            long now, ValuationPolicy policy, Func<PlayerProfile, bool> expected)
        {
            var liveSource = Clone(source);
            var refSource = Clone(source);
            var rows = new[] { row };
            PartCartQuote liveQuote = null;
            LegacyPayableCartReference.QuoteData refQuote = null;
            var liveQuoteIds = Observe(() => liveQuote = PartCart.Quote(liveSource, carId, rows, now, 30, policy));
            var refQuoteIds = Observe(() => refQuote = LegacyPayableCartReference.Issue(refSource, carId, rows, now, 30, policy));
            bool ids = IdentityMap(liveQuoteIds, refQuoteIds, out var pairs);

            PlayerProfile live = null, frozen = null;
            string liveError = null, frozenError = null;
            bool liveSaved = false, frozenSaved = false;
            var liveIds = Observe(() => liveSaved = TryCheckout(liveSource, liveQuote, now + 1, policy, out live, out liveError));
            var frozenIds = Observe(() => frozenSaved = TryReference(refSource, refQuote, now + 1, policy, out frozen, out frozenError));
            ids &= IdentityMap(liveIds, frozenIds, out var commitPairs);
            pairs.AddRange(commitPairs);
            bool matchingState = ids && CanonicalProfile(live, pairs) == CanonicalProfile(frozen, null);
            bool expectedEffects = liveSaved && frozenSaved && expected(live) && expected(frozen);
            report.Vector(name, expectedEffects && matchingState && liveQuote.total == refQuote.Total &&
                live.cash == source.cash - liveQuote.total && live.economyReceipts.Last().id == liveQuote.id &&
                frozen.economyReceipts.Last().id == refQuote.Id,
                "amount=" + liveQuote.total + ";referenceAmount=" + refQuote.Total + ";expectedEffects=" + expectedEffects +
                ";fullProfileParity=" + matchingState + ";liveError=" + liveError + ";referenceError=" + frozenError);
        }

        static string TickName(long tick, long issued, long expires)
            => tick == issued - 1 ? "issued-minus-one" : tick == issued ? "issued" : tick == expires - 1 ? "expires-minus-one" : "expires";
    }
}
#endif
