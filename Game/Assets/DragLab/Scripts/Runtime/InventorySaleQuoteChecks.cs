#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Editor-only S09e direct inventory-sale quote and detached staging checks.</summary>
    public static class InventorySaleQuoteChecks
    {
        const string ReportFlag = "-draglabS09eSaleQuoteReportFolder";

        sealed class CheckLog
        {
            readonly StringBuilder text = new StringBuilder();
            int assertions, failures;
            internal void Check(bool pass, string label)
            {
                assertions++;
                if (!pass) failures++;
                string line = "ASSERT|" + (pass ? "PASS" : "FAIL") + "|" + label;
                text.AppendLine(line);
                Debug.Log("S09E_SALE_QUOTE|" + line);
            }
            internal void Add(string line) => text.AppendLine(line);
            internal string Finish() => text + "RESULT|" + (failures == 0 ? "PASS" : "FAIL") +
                "|assertions=" + assertions.ToString() + "|failures=" + failures.ToString() + "\n";
            internal int Failures => failures;
        }

        public static void Run()
        {
            string folder = ReportFolder();
            Directory.CreateDirectory(folder);
            var log = new CheckLog();
            log.Add("S09E_INVENTORY_SALE_QUOTE_V1");
            log.Add("oracle=Valuations.Capture;candidate=InventorySaleQuote;transition=InventorySaleTransition.Prepare;scope=loose-part,loose-element,engine;car-and-chassis-excluded");
            try
            {
                QuoteParityAndPurity(log);
                MutationAndLifetime(log);
                ReservationGuards(log);
                DetachedTransitionChecks(log);
                LoadedOwnershipAndAuthoredFacts(log);
            }
            catch (Exception error)
            {
                log.Check(false, "S09e quote suite completed: " + error.GetType().FullName + " / " + error.Message);
                log.Add("RUNNER_EXCEPTION|" + error);
            }
            finally
            {
                string report = log.Finish();
                File.WriteAllText(Path.Combine(folder, "S09E_SALE_QUOTE_CHECKS.txt"), report, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(folder, "status.txt"),
                    (log.Failures == 0 ? "PASS" : "FAIL") + "|report=S09E_SALE_QUOTE_CHECKS.txt\n", new UTF8Encoding(false));
                Debug.Log("S09E_SALE_QUOTE|complete|failures=" + log.Failures + "|report=" + folder);
                if (log.Failures != 0) throw new InvalidOperationException("S09e inventory sale quote checks failed; see " + folder);
            }
        }

        static string ReportFolder()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
                if (String.Equals(args[i], ReportFlag, StringComparison.Ordinal))
                {
                    if (i + 1 >= args.Length || String.IsNullOrWhiteSpace(args[i + 1]))
                        throw new ArgumentException(ReportFlag + " requires a nonempty path.");
                    string folder = Path.GetFullPath(args[i + 1]);
                    if (!folder.Replace('\\', '/').Contains("/reports/save-refactor/S09E/"))
                        throw new ArgumentException("S09e reports must be written below reports/save-refactor/S09E/<run>.");
                    return folder;
                }
            throw new ArgumentException("Pass an explicit isolated report path with " + ReportFlag + ".");
        }

        static void QuoteParityAndPurity(CheckLog log)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261210u);
            var car = owner.cars.Single(item => item.instanceId == carId);
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;

            var partDefinition = owner.catalog.parts.First(item => item.category == PartCategory.HeadIntake && owner.catalog.Fits(owner.catalog.Spec(car.vehicleId), item));
            string partId = PartOperations.Buy(owner, owner.catalog, carId, partDefinition.id, false);
            var loosePart = owner.parts.Single(item => item.instanceId == partId);
            loosePart.condition.health = .61f;
            loosePart.condition.distanceM = 45678;
            loosePart.condition.stressExposure = 3.25;
            loosePart.condition.reconditionCount = 1;

            var unitDefinition = owner.catalog.parts.First(item => item.category == PartCategory.Pistons && owner.catalog.Fits(owner.catalog.Spec(car.vehicleId), item));
            string role = InventoryUnits.Roles(owner, car, unitDefinition).First();
            var looseUnit = InventoryUnits.Buy(owner, carId, unitDefinition.id, role);
            looseUnit.element.health = .43f;
            looseUnit.element.fault = ElementFault.CompressionLeak;
            looseUnit.element.severity = .35f;

            var engine = owner.engines.Single(item => item.instanceId == car.engineAssemblyId);
            string retainedPartId = car.installed.slots.Single(item =>
                AssemblyOperations.Parse(item.slot) == PartCategory.Pistons).partInstanceId;
            var requests = new[]
            {
                Tuple.Create(ValuationKind.LoosePart, partId, "wholesale", (string[])null),
                Tuple.Create(ValuationKind.LooseElement, looseUnit.element.id, "recycler", (string[])null),
                Tuple.Create(ValuationKind.Engine, engine.instanceId, "builder", new[] { retainedPartId })
            };
            foreach (var request in requests)
                CompareQuote(log, owner, owner.catalog, policy, request.Item1, request.Item2, request.Item3, now, request.Item4,
                    "mounted " + request.Item1);

            var ownerBefore = JsonUtility.ToJson(owner);
            var policyBefore = JsonUtility.ToJson(policy);
            var catalogBefore = JsonUtility.ToJson(owner.catalog);
            var randomBefore = UnityEngine.Random.state;
            InventorySaleQuote candidate;
            using (var identities = RuntimeEntropy.BeginIdentityObservation(8))
            {
                candidate = InventorySaleQuote.Capture(owner, owner.catalog, policy, ValuationKind.LoosePart,
                    partId, "wholesale", now);
                identities.Dispose();
                log.Check(identities.Closed && identities.Count == 1 && identities.EventAt(0).Value.ToString("N") == candidate.Id,
                    "capture emits only its quote identity and no gameplay asset identity");
            }
            log.Check(ownerBefore == JsonUtility.ToJson(owner) && policyBefore == JsonUtility.ToJson(policy) &&
                catalogBefore == JsonUtility.ToJson(owner.catalog) && randomBefore.Equals(UnityEngine.Random.state),
                "capture leaves owner, policy, authored catalogue and Unity random state unchanged");
            log.Check(candidate.Terms.ProfileJson == null && candidate.Terms.Fingerprint == null,
                "typed quote does not retain the legacy whole-profile JSON snapshot or fingerprint");
            log.Check(candidate.VerifyOwner(owner, owner.catalog, policy, now) == null,
                "fresh exact owner terms validate before expiry");

            var detachedOwner = CartPreviewLiteralTestClone.Copy(owner);
            var detachedCar = detachedOwner.cars.Single(item => item.instanceId == carId);
            string detachedEngineId = detachedCar.engineAssemblyId;
            SharedInventory.Move(detachedOwner, detachedEngineId, InventoryKind.Storage, SharedInventory.Storage);
            var detachedEngine = detachedOwner.engines.Single(item => item.instanceId == detachedEngineId);
            CompareQuote(log, detachedOwner, detachedOwner.catalog, policy, ValuationKind.Engine, detachedEngineId,
                "wholesale", now, detachedEngine.slots.Take(1).Select(item => item.partInstanceId).ToArray(), "detached engine");
        }

        static void CompareQuote(CheckLog log, PlayerProfile owner, MechanicalCatalog catalog, ValuationPolicy policy,
            ValuationKind kind, string assetId, string buyerId, long now, string[] retain, string label)
        {
            var expected = Valuations.Capture(owner, catalog, policy, kind, assetId, buyerId, now, retain);
            var actual = InventorySaleQuote.Capture(owner, catalog, policy, kind, assetId, buyerId, now, retain);
            bool lines = expected.Lines.Count == actual.Lines.Count && expected.Lines.Zip(actual.Lines,
                (a, b) => a.AssetId == b.AssetId && a.Label == b.Label && a.Explanation == b.Explanation &&
                    a.Before == b.Before && a.After == b.After).All(equal => equal);
            log.Check(actual.Kind == expected.Kind && actual.AssetId == expected.AssetId && actual.BuyerId == expected.BuyerId &&
                actual.BuyerName == expected.BuyerName && actual.Revision == expected.Revision &&
                actual.IssuedUtcTicks == expected.IssuedUtcTicks && actual.ExpiresUtcTicks == expected.ExpiresUtcTicks &&
                actual.OwnerCash == owner.cash && actual.OwnerLastEconomyUtcTicks == owner.lastEconomyUtcTicks &&
                actual.Total == expected.Total && actual.LoosePartTotal == expected.LoosePartTotal &&
                actual.Complete == expected.Complete && actual.Faulty == expected.Faulty && actual.Reserved == expected.Reserved &&
                actual.IncludedIds.SequenceEqual(expected.IncludedIds) && actual.RetainedIds.SequenceEqual(expected.RetainedIds) &&
                actual.Warnings.SequenceEqual(expected.Warnings) && lines,
                "typed quote matches legacy valuation values, ordered IDs, terms and lines / " + label);
            log.Check(actual.VerifyOwner(owner, catalog, policy, now) == null,
                "exact " + label + " owner is accepted");
        }

        static void MutationAndLifetime(CheckLog log)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261211u);
            var policy = ValuationPolicy.Defaults();
            var definition = owner.catalog.parts.First(item => item.category == PartCategory.HeadIntake && owner.catalog.Fits(owner.catalog.Spec(owner.SelectedCar.vehicleId), item));
            string id = PartOperations.Buy(owner, owner.catalog, carId, definition.id, false);
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            InventorySaleQuote Fresh() => InventorySaleQuote.Capture(owner, owner.catalog, policy, ValuationKind.LoosePart, id, "wholesale", now);
            var quote = Fresh();
            log.Check(quote.VerifyOwner(owner, owner.catalog, policy, quote.ExpiresUtcTicks - 1) == null &&
                quote.VerifyOwner(owner, owner.catalog, policy, quote.ExpiresUtcTicks) != null &&
                quote.VerifyOwner(owner, owner.catalog, policy, quote.IssuedUtcTicks - 1) != null,
                "quote lifetime accepts the last tick and rejects expiry or a backwards clock");

            var part = owner.parts.Single(item => item.instanceId == id);
            float health = part.condition.health;
            part.condition.health = health - .1f;
            log.Check(quote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "same-revision asset wear invalidates quote contents");
            part.condition.health = health;
            quote = Fresh();

            var buyer = policy.buyers.Single(item => item.id == "wholesale");
            double factor = buyer.parts;
            buyer.parts += .01;
            log.Check(quote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "same-revision buyer policy change invalidates quote");
            buyer.parts = factor;
            quote = Fresh();

            int authoredPrice = definition.price;
            definition.price++;
            log.Check(quote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "same-reference authored product price change invalidates quote");
            definition.price = authoredPrice;
            quote = Fresh();

            owner.cash++;
            log.Check(quote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "cash change invalidates quote without requiring a revision change");
            owner.cash--;
            owner.revision++;
            log.Check(quote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "owner revision change invalidates quote");
        }

        static void ReservationGuards(CheckLog log)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261212u);
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            GarageBusiness.Ensure(owner);
            GarageBusiness.Assign(owner, GarageBusiness.DefaultPolicy(), carId, "photo-session", now);
            string engineId = owner.cars.Single(item => item.instanceId == carId).engineAssemblyId;
            var businessQuote = InventorySaleQuote.Capture(owner, owner.catalog, policy, ValuationKind.Engine,
                engineId, "builder", now, reservations: ReservedBuildContext.FromCreatedJobs(owner, owner.business.jobs));
            log.Check(businessQuote.Reserved && businessQuote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "actual assigned garage job reserves its engine sale quote");
            owner.business.jobs.Clear();
            owner.cars.Single(item => item.instanceId == carId).garageJobId = "";

            var definition = owner.catalog.parts.First(item => item.category == PartCategory.HeadIntake && owner.catalog.Fits(owner.catalog.Spec(owner.SelectedCar.vehicleId), item));
            string id = PartOperations.Buy(owner, owner.catalog, carId, definition.id, false);
            owner.runCheckpoints.Add(new RunCheckpoint { runId = "s09e-unsettled", ownedVehicleId = carId, settled = false });
            var runQuote = InventorySaleQuote.Capture(owner, owner.catalog, policy, ValuationKind.LoosePart, id, "wholesale", now);
            log.Check(runQuote.Reserved && runQuote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "unsettled run remains inspection-only");

            bool rejectsCar = Throws(() => InventorySaleQuote.Capture(owner, owner.catalog, policy,
                ValuationKind.Car, carId, "wholesale", now));
            bool rejectsChassis = Throws(() => InventorySaleQuote.Capture(owner, owner.catalog, policy,
                ValuationKind.Chassis, owner.SelectedCar.chassisId, "wholesale", now));
            log.Check(rejectsCar && rejectsChassis, "whole-car and chassis quote kinds remain outside S09e");
        }

        static void DetachedTransitionChecks(CheckLog log)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261213u);
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            var car = owner.cars.Single(item => item.instanceId == carId);
            var partDefinition = owner.catalog.parts.First(item => item.category == PartCategory.HeadIntake && owner.catalog.Fits(owner.catalog.Spec(car.vehicleId), item));
            string partId = PartOperations.Buy(owner, owner.catalog, carId, partDefinition.id, false);
            var unitDefinition = owner.catalog.parts.First(item => item.category == PartCategory.Pistons && owner.catalog.Fits(owner.catalog.Spec(car.vehicleId), item));
            var unit = InventoryUnits.Buy(owner, carId, unitDefinition.id, InventoryUnits.Roles(owner, car, unitDefinition).First());
            var engine = owner.engines.Single(item => item.instanceId == car.engineAssemblyId);
            string keepId = car.installed.slots.Single(item =>
                AssemblyOperations.Parse(item.slot) == PartCategory.Pistons).partInstanceId;

            CheckTransition(log, owner, policy, ValuationKind.LoosePart, partId, "wholesale", null, now, "loose part");
            CheckTransition(log, owner, policy, ValuationKind.LooseElement, unit.element.id, "recycler", null, now, "loose unit");
            CheckTransition(log, owner, policy, ValuationKind.Engine, engine.instanceId, "builder", new[] { keepId }, now, "mounted engine with retained part");

            var detached = CartPreviewLiteralTestClone.Copy(owner);
            var detachedCar = detached.cars.Single(item => item.instanceId == carId);
            string detachedEngineId = detachedCar.engineAssemblyId;
            SharedInventory.Move(detached, detachedEngineId, InventoryKind.Storage, SharedInventory.Storage);
            CheckTransition(log, detached, policy, ValuationKind.Engine, detachedEngineId, "builder",
                detached.engines.Single(item => item.instanceId == detachedEngineId).slots.Take(1).Select(item => item.partInstanceId).ToArray(), now, "detached engine");
        }

        static void LoadedOwnershipAndAuthoredFacts(CheckLog log)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261214u);
            var car = owner.SelectedCar;
            var policy = ValuationPolicy.Defaults();
            long now = CartPreviewCharacterizationFixtures.FixedNowTicks;
            string tireId = car.installed.slots.Single(item =>
                AssemblyOperations.Parse(item.slot) == PartCategory.Tires).partInstanceId;
            PartOperations.Remove(owner, carId, PartCategory.Tires);
            var tires = owner.parts.Single(item => item.instanceId == tireId).condition;
            tires.elements = tires.elements.Cast<EngineElement>().ToArray();
            var tireView = typeof(ComponentCondition).GetField("tireView",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            tireView.SetValue(tires, null);
            var tireQuote = InventorySaleQuote.Capture(owner, owner.catalog, policy, ValuationKind.LoosePart,
                tireId, "wholesale", now);
            var staged = InventorySaleTransition.Prepare(owner, owner.catalog, policy, tireQuote, now + 1);
            log.Check(staged.Changes.CashDelta == tireQuote.Total && tireView.GetValue(tires) == null,
                "loaded tire pricing and staging leave the source condition's transient cache empty");

            var engine = owner.engines.Single(item => item.instanceId == car.engineAssemblyId);
            string partId = car.installed.slots.Single(item =>
                AssemblyOperations.Parse(item.slot) == PartCategory.Pistons).partInstanceId;
            owner.parts.Single(item => item.instanceId == partId).condition.elements[0].definitionId = "archived-piston";
            CompareQuote(log, owner, owner.catalog, policy, ValuationKind.Engine, engine.instanceId,
                "builder", now, null, "engine with an archived member specification");
            var engineQuote = InventorySaleQuote.Capture(owner, owner.catalog, policy, ValuationKind.Engine,
                engine.instanceId, "builder", now);
            string originalEngineName = engine.customName;
            engine.customName = "Renamed after quote";
            log.Check(engineQuote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                "same-revision rename invalidates the affected engine quote");
            engine.customName = originalEngineName;

            var authored = (System.Collections.Generic.Dictionary<string, VehicleSpec>)typeof(MechanicalCatalog)
                .GetField("specs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(owner.catalog);
            var model = authored[engine.vehicleDefinitionId];
            string originalModelName = model.displayName;
            try
            {
                model.displayName += " revised";
                log.Check(engineQuote.VerifyOwner(owner, owner.catalog, policy, now) != null,
                    "same-revision model edit invalidates the displayed engine valuation");
            }
            finally { model.displayName = originalModelName; }
        }

        static void CheckTransition(CheckLog log, PlayerProfile owner, ValuationPolicy policy, ValuationKind kind,
            string id, string buyer, string[] retain, long now, string label)
        {
            var quote = InventorySaleQuote.Capture(owner, owner.catalog, policy, kind, id, buyer, now, retain);
            string before = JsonUtility.ToJson(owner);
            var transition = InventorySaleTransition.Prepare(owner, owner.catalog, policy, quote, now + 1);
            var legacyOwner = CartPreviewLiteralTestClone.Copy(owner);
            var legacyQuote = Valuations.Capture(legacyOwner, legacyOwner.catalog, policy, kind, id, buyer, now, retain);
            PaidEconomy.Sell(legacyOwner, legacyOwner.catalog, policy, legacyQuote, now + 1);
            var receipt = transition.CreateEconomyReceipt();
            var legacyReceipt = legacyOwner.economyReceipts.Last();
            bool detached = before == JsonUtility.ToJson(owner);
            bool cash = transition.Changes.Succeeded && transition.Changes.HasCashDelta &&
                transition.Changes.CashBefore == owner.cash && transition.Changes.CashAfter == owner.cash + quote.Total &&
                transition.Changes.CashDelta == quote.Total;
            bool receiptParity = receipt.id == quote.Id && receipt.operation == legacyReceipt.operation &&
                receipt.target == legacyReceipt.target && receipt.cashBefore == legacyReceipt.cashBefore &&
                receipt.cashAfter == legacyReceipt.cashAfter && receipt.disposed.SequenceEqual(legacyReceipt.disposed) &&
                receipt.retained.SequenceEqual(legacyReceipt.retained) &&
                transition.DisposedIds.SequenceEqual(legacyReceipt.disposed) && transition.RetainedIds.SequenceEqual(legacyReceipt.retained);
            bool engineRules = kind != ValuationKind.Engine || transition.RetiredEngineId == id &&
                transition.MountedCarId == (string.IsNullOrEmpty(owner.engines.Single(item => item.instanceId == id).parentVehicleId)
                    ? null : owner.engines.Single(item => item.instanceId == id).parentVehicleId) &&
                !(transition.Changes.Dealer ?? Array.Empty<CartApplyDealerSnapshot>()).Any(item => item.Identity.ExistingId == id);
            if (kind == ValuationKind.Engine && transition.MountedCarId != null)
            {
                var legacyCar = legacyOwner.cars.Single(item => item.instanceId == transition.MountedCarId);
                engineRules = engineRules && string.IsNullOrEmpty(legacyCar.engineAssemblyId) &&
                    transition.Changes.Cars.Any(item => item.Identity.ExistingId == legacyCar.instanceId &&
                        !item.Deleted && item.EngineAssemblyId.ExistingId == legacyCar.engineAssemblyId);
            }
            log.Check(detached && cash && receiptParity,
                "staged " + label + " matches paid-sale receipts without mutating source owner");
            if (kind == ValuationKind.Engine)
                log.Check(engineRules &&
                    transition.Changes.Parts.Any(item => item.Identity.ExistingId == retain?.FirstOrDefault() && !item.Deleted),
                    "engine sale detaches the chassis when mounted, retires the engine and retains the exact selected part / " + label);
            else
                log.Check((transition.Changes.Dealer ?? Array.Empty<CartApplyDealerSnapshot>()).Any(item => item.Identity.ExistingId == id && !item.Deleted),
                    "loose sale stages the exact physical asset into dealer stock / " + label);
        }

        static bool Throws(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException) { return true; }
        }
    }
}
#endif
