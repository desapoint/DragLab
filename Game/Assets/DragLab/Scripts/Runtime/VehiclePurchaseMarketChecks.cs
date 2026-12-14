#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Focused S10c checks for detached seeded vehicle market preparation.</summary>
    public static class VehiclePurchaseMarketChecks
    {
        const long FixedNow = 638000000000000000L;
        const int Seed = 20261214;

        sealed class Checks
        {
            readonly StringBuilder output = new StringBuilder("S10C_VEHICLE_PURCHASE_MARKET_PREPARATION_V1" + Environment.NewLine +
                "seed=" + Seed.ToString(CultureInfo.InvariantCulture) + " / starter-seed+1=later-market" + Environment.NewLine +
                "oracle=VehicleCollection.Buy+PaidEconomy.Record" + Environment.NewLine);
            int count, failures;

            internal void Check(bool passed, string label)
            {
                count++;
                if (!passed) failures++;
                output.AppendLine("ASSERT|" + (passed ? "PASS" : "FAIL") + "|" + label);
            }

            internal string Finish() => output + "RESULT|" + (failures == 0 ? "PASS" : "FAIL") +
                "|assertions=" + count.ToString(CultureInfo.InvariantCulture) +
                "|failures=" + failures.ToString(CultureInfo.InvariantCulture) + Environment.NewLine;
            internal int Failures => failures;
        }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S10c vehicle market verification requires batch EditMode.");
            string[] args = Environment.GetCommandLineArgs();
            int arg = Array.IndexOf(args, "--draglab-s10c-vehicle-purchase-market-run");
            string run = arg >= 0 && arg + 1 < args.Length ? args[arg + 1] : "";
            if (!run.StartsWith("vehicle-purchase-market-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique vehicle-purchase-market-<run> folder name.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C"));
            string folder = Path.GetFullPath(Path.Combine(root, run));
            if (!folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(folder))
                throw new IOException("S10c market checks require a fresh isolated report folder.");
            Directory.CreateDirectory(folder);

            var checks = new Checks();
            checks.Check(true, "S10c detached seeded market preparation begins");
            try
            {
                var catalog = MechanicsTransactions.Catalog();
                var policy = VehicleListings.Costs;
                var prices = VehicleListings.Values;
                if (catalog == null || policy == null || prices == null) throw new InvalidOperationException("Authored purchase data is unavailable.");

                var starter = NewStarter(catalog, Seed);
                var starterOffer = starter.vehicleStock.listings.OrderBy(row => row.price).First();
                var cold = Prepare(checks, starter, starterOffer, policy, prices, "cold-starter");

                // Seed the retired warm path for the same market epoch, then compare the new typed path.
                var ownerBeforeWarm = JsonUtility.ToJson(starter);
                int missesBeforeWarm = VehicleAssessmentCache.Misses;
                int hitsBeforeWarm = VehicleAssessmentCache.Hits;
                var warm = VehicleListings.WarmNext(starter).GetEnumerator();
                try { while (warm.MoveNext()) { } }
                finally { (warm as IDisposable)?.Dispose(); }
                while (VehicleAssessmentCache.Pending) Thread.Sleep(1);
                checks.Check(VehicleAssessmentCache.Misses + VehicleAssessmentCache.Hits > missesBeforeWarm + hitsBeforeWarm &&
                    JsonUtility.ToJson(starter) == ownerBeforeWarm,
                    "legacy WarmNext populated cache entries for the same starter handoff without changing owner data");
                var warmStarter = Prepare(checks, starter, starterOffer, policy, prices, "warm-starter");
                checks.Check(SameVehicleMarket(cold.VehicleMarket.StarterMarket, warmStarter.VehicleMarket.StarterMarket),
                    "cold and warm seeded starter handoff produce the same ordered vehicle offers");
                checks.Check(SamePartsMarket(cold.StarterParts.Market, warmStarter.StarterParts.Market) &&
                    SameDealer(cold.StarterParts.Dealer, warmStarter.StarterParts.Dealer),
                    "cold and warm starter handoff produce the same seeded parts and engine offers");
                CompareStarter(checks, starter, starterOffer, cold, policy, prices);
                CancelPreparation(checks, starter, starterOffer, policy, prices);
                RejectStaleMarketPreference(checks, starter, starterOffer, policy, prices);
                RejectStaleStockedRow(checks, starter, starterOffer, policy, prices);

                var later = NewLaterOwner(catalog, Seed + 1, policy, prices);
                var used = later.vehicleStock.listings.First(row => row.used);
                var usedPrepared = Prepare(checks, later, used, policy, prices, "later-used");
                CompareLater(checks, later, used, usedPrepared, policy, prices, false);
                var newOffer = later.vehicleStock.listings.First(row => !row.used);
                var newPrepared = Prepare(checks, later, newOffer, policy, prices, "later-new");
                CompareLater(checks, later, newOffer, newPrepared, policy, prices, true);
            }
            catch (Exception error)
            {
                checks.Check(false, "market preparation completed: " + error.GetType().FullName + " / " + error.Message);
                Debug.LogException(error);
            }
            File.WriteAllText(Path.Combine(folder, "verification.txt"), checks.Finish(), new UTF8Encoding(false));
            Debug.Log("S10c vehicle purchase market report: " + Path.Combine(folder, "verification.txt"));
            if (checks.Failures != 0) throw new InvalidOperationException("S10c vehicle purchase market verification failed; see " + folder);
        }

        static PlayerProfile NewStarter(MechanicalCatalog catalog, int seed)
        {
            var owner = PlayerProfile.NewGame(FixedNow);
            owner.catalog = catalog;
            owner.cash = 100000000;
            owner.reputation = 100000;
            VehicleListings.Initialize(owner, catalog, seed);
            MechanicsOwnership.Ensure(owner, catalog);
            return owner;
        }

        static PlayerProfile NewLaterOwner(MechanicalCatalog catalog, int seed, OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = NewStarter(catalog, seed);
            var first = owner.vehicleStock.listings.OrderBy(row => row.price).First();
            SettleOracle(owner, first, policy, prices, "fixture-starter");
            var held = owner.inventory.dealer.FirstOrDefault(row => row.IsPart && catalog.Find(row.part.definitionId)?.category == PartCategory.Tires);
            if (held == null)
            {
                var source = owner.parts.First(part => catalog.Find(part.definitionId).category == PartCategory.Tires);
                var tire = VehicleListingsValidationProof.CopyPart(source);
                tire.instanceId = "fixture-held-tire-pack";
                tire.location = PartLocation.Inventory;
                tire.storageId = SharedInventory.Storage;
                tire.ownerId = SharedInventory.Storage;
                for (int i = 0; i < tire.condition.tires.Length; i++) tire.condition.tires[i].id = tire.instanceId + "/tire/" + i;
                held = new DealerStock { part = tire, paidPrice = 1 };
                owner.inventory.dealer.Add(held);
            }
            CartReservations.Capture(owner, owner.selectedOwnedVehicleId, new[]
                { new PartCartLine { action = CartAction.BuyUsed, assetId = held.Id } });
            return owner;
        }

        static PreparedVehiclePurchase Prepare(Checks checks, PlayerProfile owner, VehicleOffer offer, OperatingPolicy policy,
            ValuationPolicy prices, string label)
        {
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, Issue(owner));
            PreparedVehiclePurchase result = null;
            string ownerBefore = JsonUtility.ToJson(owner);
            var typedOwnerBefore = CartPreviewLiteralTestClone.Copy(owner);
            long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            long legacyKeyBefore = RuntimeDataEncodingProbe.PartConsumerLegacyKeyCallCount;
            long canonicalJsonBefore = MarketCatalogLayout.CanonicalJsonEncodeCount;
            long canonicalKeysBefore = MarketCatalogLayout.CanonicalKeyRequestCount;
            long typedListingRunsBefore = VehicleListingsValidationProof.TypedCoreRunsForChecks;
            int assessmentMissesBefore = VehicleAssessmentCache.Misses;
            int assessmentHitsBefore = VehicleAssessmentCache.Hits;
            var randomBefore = UnityEngine.Random.state;
            var identities = RuntimeEntropy.BeginIdentityObservation(8);
            try
            {
                using (RuntimeDataEncodingProbe.Measure("s10c/purchase-market-" + label))
                    foreach (object stage in VehiclePurchasePreparation.PrepareSteps(owner, acceptance, policy, prices,
                        acceptance.IssuedTicks, "market-car-" + label, "market-chassis-" + label,
                        "market-engine-" + label, value => result = value))
                        if (stage is MarketWorkerWait wait) wait.task.GetAwaiter().GetResult();
            }
            finally { identities.Dispose(); }
            checks.Check(identities.Closed && identities.Count == 0 && !identities.Overflowed && randomBefore.Equals(UnityEngine.Random.state),
                label + " seeded preparation allocates no random gameplay identities or Unity random draws");
            checks.Check(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == jsonBefore,
                label + " seeded preparation makes no instrumented JSON calls");
            checks.Check(RuntimeDataEncodingProbe.PartConsumerLegacyKeyCallCount == legacyKeyBefore &&
                MarketCatalogLayout.CanonicalJsonEncodeCount == canonicalJsonBefore &&
                MarketCatalogLayout.CanonicalKeyRequestCount == canonicalKeysBefore &&
                VehicleListingsValidationProof.TypedCoreRunsForChecks == typedListingRunsBefore,
                label + " preparation avoids legacy canonical keys and full listing validation scans");
            checks.Check(JsonUtility.ToJson(owner) == ownerBefore,
                label + " preparation preserves selected car, balance, revision, inventory and active cart hold");
            checks.Check(SameDealer(typedOwnerBefore.inventory.dealer, owner.inventory.dealer) &&
                JsonUtility.ToJson(typedOwnerBefore.inventory.cart) == JsonUtility.ToJson(owner.inventory.cart),
                label + " preparation preserves held unit identities and the exact tire-member array type");
            checks.Check(VehicleAssessmentCache.Misses == assessmentMissesBefore && VehicleAssessmentCache.Hits == assessmentHitsBefore,
                label + " typed preparation neither consults nor populates the retired JSON-backed assessment cache");
            if (result == null) throw new InvalidOperationException("Preparation did not return a detached result.");
            return result;
        }

        static void CompareStarter(Checks checks, PlayerProfile owner, VehicleOffer offer, PreparedVehiclePurchase prepared,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var reference = CartPreviewLiteralTestClone.Copy(owner);
            long admitted = Issue(reference);
            var acceptance = VehiclePurchaseAcceptance.Capture(reference, offer.listingId, policy, prices, admitted);
            int before = reference.cash;
            VehicleCollection.Buy(reference, reference.catalog, VehicleListings.Find(reference, offer.listingId), acceptance.Cost);
            PaidEconomy.Record(reference, acceptance.PaymentId, nameof(PaymentKind.Car), acceptance.ModelId, before, admitted,
                acceptance.FuelLitres, acceptance.OilLitres, acceptance.CoolantLitres);
            var receipt = reference.economyReceipts.Last();
            receipt.id = prepared.Receipt.id;
            checks.Check(SameVehicleMarket(prepared.VehicleMarket.StarterMarket, reference.vehicleStock),
                "starter handoff exactly matches the legacy seeded market transition, including offer order and identities");
            checks.Check(prepared.StarterParts != null && SamePartsMarket(prepared.StarterParts.Market, reference.inventory.market),
                "starter handoff matches the legacy seeded parts stock, including product quantities");
            checks.Check(prepared.StarterParts != null && SameDealer(prepared.StarterParts.Dealer, reference.inventory.dealer),
                "starter handoff matches the legacy seeded used parts and engine offer pool");
            checks.Check(JsonUtility.ToJson(prepared.Receipt) == JsonUtility.ToJson(receipt) &&
                prepared.Receipt.cashBefore == owner.cash && prepared.Receipt.cashAfter == owner.cash - acceptance.Cost,
                "starter receipt preserves accepted price, balance and admitted clock");
            checks.Check(prepared.EvictedReceiptId == null,
                "starter preparation preserves the receipt window when no prior receipt is at the eviction limit");
            checks.Check(owner.cash == before && owner.firstPurchasePending && owner.cars.Count == 0,
                "starter preparation leaves live owner balance, selection and first-purchase state untouched");
        }

        static void CompareLater(Checks checks, PlayerProfile owner, VehicleOffer offer, PreparedVehiclePurchase prepared,
            OperatingPolicy policy, ValuationPolicy prices, bool isNew)
        {
            var reference = CartPreviewLiteralTestClone.Copy(owner);
            long admitted = Issue(reference);
            var acceptance = VehiclePurchaseAcceptance.Capture(reference, offer.listingId, policy, prices, admitted);
            int before = reference.cash;
            int index = reference.vehicleStock.listings.FindIndex(row => row.listingId == offer.listingId);
            VehicleCollection.Buy(reference, reference.catalog, VehicleListings.Find(reference, offer.listingId), acceptance.Cost);
            PaidEconomy.Record(reference, acceptance.PaymentId, nameof(PaymentKind.Car), acceptance.ModelId, before, admitted,
                acceptance.FuelLitres, acceptance.OilLitres, acceptance.CoolantLitres);
            var receipt = reference.economyReceipts.Last();
            receipt.id = prepared.Receipt.id;
            checks.Check(prepared.VehicleMarket.ListingIndex == index && prepared.VehicleMarket.Purchases == reference.vehicleStock.purchases,
                (isNew ? "new" : "used") + " purchase records exact listing position and purchase counter");
            if (isNew)
            {
                var expected = reference.vehicleStock.listings.Last();
                checks.Check(prepared.VehicleMarket.Replacement != null && VehicleListingsValidationProof.SameOffer(prepared.VehicleMarket.Replacement, expected),
                    "new purchase appends the exact seeded replacement offer after preserving existing order");
            }
            else
                checks.Check(prepared.VehicleMarket.Replacement == null && reference.vehicleStock.listings.All(row => row.listingId != offer.listingId),
                    "used purchase removes only the accepted listing and leaves its slot vacant");
            checks.Check(JsonUtility.ToJson(prepared.Receipt) == JsonUtility.ToJson(receipt) &&
                prepared.Receipt.cashBefore == before && prepared.Receipt.cashAfter == before - acceptance.Cost,
                (isNew ? "new" : "used") + " purchase keeps the accepted balance and receipt values");
            checks.Check(prepared.EvictedReceiptId == null,
                (isNew ? "new" : "used") + " purchase does not evict an existing receipt below the 256-entry limit");
        }

        static void CancelPreparation(Checks checks, PlayerProfile owner, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, Issue(owner));
            string before = JsonUtility.ToJson(owner);
            bool completed = false;
            var steps = VehiclePurchasePreparation.PrepareSteps(owner, acceptance, policy, prices, acceptance.IssuedTicks,
                "cancel-car", "cancel-chassis", "cancel-engine", _ => completed = true).GetEnumerator();
            try { steps.MoveNext(); }
            finally { steps.Dispose(); }
            checks.Check(!completed && JsonUtility.ToJson(owner) == before,
                "cancelling yielded starter preparation publishes nothing and preserves the owner snapshot and holds");
        }

        static void RejectStaleMarketPreference(Checks checks, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, Issue(owner));
            PreparedVehiclePurchase result = null;
            bool rejected = false;
            var steps = VehiclePurchasePreparation.PrepareSteps(owner, acceptance, policy, prices, acceptance.IssuedTicks,
                "stale-car", "stale-chassis", "stale-engine", value => result = value).GetEnumerator();
            try
            {
                if (!steps.MoveNext()) throw new InvalidOperationException("Starter preparation did not yield a cancellable step.");
                owner.driving.guaranteedFittingParts = owner.driving.guaranteedFittingParts == 0 ? 5 : 0;
                string externallyChanged = JsonUtility.ToJson(owner);
                try { while (steps.MoveNext()) if (steps.Current is MarketWorkerWait wait) wait.task.GetAwaiter().GetResult(); }
                catch (InvalidOperationException error) { rejected = error.Message.IndexOf("market", StringComparison.OrdinalIgnoreCase) >= 0; }
                checks.Check(rejected && result == null && JsonUtility.ToJson(owner) == externallyChanged,
                    "a market guarantee change during preparation rejects the stale candidate without publishing owner data");
            }
            finally { steps.Dispose(); }
        }

        static void RejectStaleStockedRow(Checks checks, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, Issue(owner));
            if (owner.inventory.market?.parts == null || owner.inventory.market.parts.Count == 0)
                throw new InvalidOperationException("The starter fixture requires at least one typed stocked product.");
            PreparedVehiclePurchase result = null;
            bool rejected = false;
            var steps = VehiclePurchasePreparation.PrepareSteps(owner, acceptance, policy, prices, acceptance.IssuedTicks,
                "stale-stock-car", "stale-stock-chassis", "stale-stock-engine", value => result = value).GetEnumerator();
            try
            {
                if (!steps.MoveNext()) throw new InvalidOperationException("Starter preparation did not yield before its market rows were checked.");
                owner.inventory.market.parts[0].units = checked(owner.inventory.market.parts[0].units + 1);
                string externallyChanged = JsonUtility.ToJson(owner);
                try { while (steps.MoveNext()) if (steps.Current is MarketWorkerWait wait) wait.task.GetAwaiter().GetResult(); }
                catch (InvalidOperationException error) { rejected = error.Message.IndexOf("market", StringComparison.OrdinalIgnoreCase) >= 0; }
                checks.Check(rejected && result == null && JsonUtility.ToJson(owner) == externallyChanged,
                    "a stocked quantity edit without a revision change rejects the detached starter market result");
            }
            finally { steps.Dispose(); }
        }

        static void SettleOracle(PlayerProfile owner, VehicleOffer offer, OperatingPolicy policy, ValuationPolicy prices, string id)
        {
            long now = Issue(owner);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, now);
            int before = owner.cash;
            VehicleCollection.Buy(owner, owner.catalog, VehicleListings.Find(owner, offer.listingId), acceptance.Cost);
            PaidEconomy.Record(owner, "fixture-" + id, nameof(PaymentKind.Car), acceptance.ModelId, before, now,
                acceptance.FuelLitres, acceptance.OilLitres, acceptance.CoolantLitres);
            owner.revision++;
        }

        static long Issue(PlayerProfile owner) => Math.Max(FixedNow + TimeSpan.TicksPerMinute, owner.lastEconomyUtcTicks + 1024);

        static bool SameVehicleMarket(VehicleStockState a, VehicleStockState b)
        {
            if (a == null || b == null || a.version != b.version || a.seed != b.seed || a.generation != b.generation ||
                a.purchases != b.purchases || a.completedRuns != b.completedRuns || a.knowledgeRevision != b.knowledgeRevision ||
                a.listings == null || b.listings == null || a.listings.Count != b.listings.Count) return false;
            for (int i = 0; i < a.listings.Count; i++)
                if (!VehicleListingsValidationProof.SameOffer(a.listings[i], b.listings[i])) return false;
            return true;
        }

        static bool SamePartsMarket(PartsStockState a, PartsStockState b)
        {
            if (a == null || b == null || a.version != b.version || a.seed != b.seed || a.generation != b.generation ||
                a.guaranteeAtRefresh != b.guaranteeAtRefresh || a.parts == null || b.parts == null || a.engines == null ||
                b.engines == null || a.parts.Count != b.parts.Count || a.engines.Count != b.engines.Count) return false;
            for (int i = 0; i < a.parts.Count; i++)
            {
                var x = a.parts[i]; var y = b.parts[i];
                if (x == null || y == null || x.units != y.units || x.initialUnits != y.initialUnits ||
                    x.deliveryPercent != y.deliveryPercent || x.discovered != y.discovered ||
                    x.definitions == null || y.definitions == null || !x.definitions.SequenceEqual(y.definitions)) return false;
            }
            for (int i = 0; i < a.engines.Count; i++)
            {
                var x = a.engines[i]; var y = b.engines[i];
                if (x == null || y == null || x.id != y.id || x.model != y.model || x.used != y.used ||
                    x.quantity != y.quantity || x.price != y.price || JsonUtility.ToJson(x.engine) != JsonUtility.ToJson(y.engine) ||
                    !SamePartsAsOffer(x.model, x.parts, y.parts)) return false;
            }
            return true;
        }

        static bool SamePartsAsOffer(string model, System.Collections.Generic.List<PartInstance> a,
            System.Collections.Generic.List<PartInstance> b)
        {
            var left = new VehicleOffer { model = model, listingId = "engine-check", stock = new Tune(), fuel = new FuelState(),
                fluids = new FluidState(), historyNotes = new System.Collections.Generic.List<string>(), parts = a };
            var right = new VehicleOffer { model = model, listingId = "engine-check", stock = new Tune(), fuel = new FuelState(),
                fluids = new FluidState(), historyNotes = new System.Collections.Generic.List<string>(), parts = b };
            return VehicleListingsValidationProof.SameOffer(left, right);
        }

        static bool SameDealer(System.Collections.Generic.IReadOnlyList<DealerStock> a,
            System.Collections.Generic.IReadOnlyList<DealerStock> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i]; var y = b[i];
                if (x == null || y == null || x.paidPrice != y.paidPrice || x.IsPart != y.IsPart || x.IsUnit != y.IsUnit ||
                    string.IsNullOrEmpty(x.Id) || x.Id != y.Id) return false;
                if (x.IsPart && (x.part == null || y.part == null || !SamePartsAsOffer("dealer-check", new System.Collections.Generic.List<PartInstance> { x.part },
                    new System.Collections.Generic.List<PartInstance> { y.part }))) return false;
                if (x.IsUnit && (x.unit == null || y.unit == null || x.unit.definitionId != y.unit.definitionId || x.unit.storageId != y.unit.storageId ||
                    x.unit.unitPrice != y.unit.unitPrice || x.unit.tireUnit != y.unit.tireUnit ||
                    !SameElements(x.unit.element, y.unit.element))) return false;
            }
            return true;
        }

        static bool SameElements(EngineElement a, EngineElement b)
        {
            if (a == null || b == null || a.GetType() != b.GetType()) return a == b;
            var ca = new ComponentCondition { elements = new[] { a } };
            var cb = new ComponentCondition { elements = new[] { b } };
            return VehicleListingsValidationProof.SameOffer(
                new VehicleOffer { model = "unit-check", listingId = "unit-check", stock = new Tune(), fuel = new FuelState(), fluids = new FluidState(), historyNotes = new System.Collections.Generic.List<string>(), parts = new System.Collections.Generic.List<PartInstance> { new PartInstance { instanceId = "unit", definitionId = a.definitionId, condition = ca } } },
                new VehicleOffer { model = "unit-check", listingId = "unit-check", stock = new Tune(), fuel = new FuelState(), fluids = new FluidState(), historyNotes = new System.Collections.Generic.List<string>(), parts = new System.Collections.Generic.List<PartInstance> { new PartInstance { instanceId = "unit", definitionId = b.definitionId, condition = cb } } });
        }
    }
}
#endif
