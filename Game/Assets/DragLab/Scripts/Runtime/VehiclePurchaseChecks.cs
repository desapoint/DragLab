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
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Independent S10c characterization of one seller listing and its detached transfer.</summary>
    public static class VehiclePurchaseChecks
    {
        const long FixedNow = 638000000000000000L;
        const int Seed = 20261214;

        sealed class Log
        {
            readonly StringBuilder body = new StringBuilder();
            int assertions, failures;
            internal void Check(bool value, string label)
            {
                assertions++;
                if (!value) failures++;
                body.AppendLine("ASSERT|" + (value ? "PASS" : "FAIL") + "|" + label);
            }
            internal void Add(string line) => body.AppendLine(line);
            internal int Failures => failures;
            internal string Finish() => body + "RESULT|" + (failures == 0 ? "PASS" : "FAIL") +
                "|assertions=" + assertions.ToString(CultureInfo.InvariantCulture) +
                "|failures=" + failures.ToString(CultureInfo.InvariantCulture) + Environment.NewLine;
        }

        public static void RunStandalone(string outputFolder, StringBuilder report)
        {
            if (string.IsNullOrWhiteSpace(outputFolder)) throw new ArgumentException("An isolated S10c output folder is required.", nameof(outputFolder));
            if (report == null) throw new ArgumentNullException(nameof(report));
            var log = new Log();
            log.Add("S10C_VEHICLE_PURCHASE_CHARACTERIZATION_V1");
            log.Add("oracle=PaidEconomy.Quote+Pay+VehicleCollection.Buy;candidate=VehiclePurchaseAcceptance+VehiclePurchaseTransfer;scope=starter,later-new,later-used");
            try
            {
                var catalog = MechanicsTransactions.Catalog();
                if (catalog == null || catalog.parts == null || catalog.parts.Count == 0)
                    throw new InvalidOperationException("Authored mechanics catalogue is unavailable.");
                var policy = VehicleListings.Costs;
                var prices = VehicleListings.Values;
                if (policy == null || prices == null) throw new InvalidOperationException("Vehicle purchase pricing assets are unavailable.");

                var starterOwner = NewOwner(catalog, Seed);
                var starter = starterOwner.vehicleStock.listings.OrderBy(row => row.price).First();
                CompareAcceptedTransfer(log, starterOwner, starter, policy, prices, "starter");

                var laterNewOwner = NewLaterOwner(catalog, Seed + 1, policy, prices);
                var laterNew = laterNewOwner.vehicleStock.listings.First(row => !row.used);
                CompareAcceptedTransfer(log, laterNewOwner, laterNew, policy, prices, "later-new");
                ReplacementIdentityFence(log, laterNewOwner, laterNew, policy, prices);
                MalformedWheelTransferChecks(log, catalog, laterNewOwner, laterNew);

                var emptyWheelOwner = NewLaterOwner(catalog, Seed + 3, policy, prices);
                var emptyWheelOffer = emptyWheelOwner.vehicleStock.listings.First(row => !row.used);
                var emptyWheelPack = emptyWheelOffer.parts.Single(part => catalog.Find(part.definitionId).category == PartCategory.Wheels);
                emptyWheelPack.condition.elements = Array.Empty<EngineElement>();
                CompareAcceptedTransfer(log, emptyWheelOwner, emptyWheelOffer, policy, prices, "later-new-empty-wheel-shell");
                EmptyWheelCollisionFence(log, emptyWheelOwner, emptyWheelOffer, policy, prices);

                var laterUsedOwner = NewLaterOwner(catalog, Seed + 2, policy, prices);
                var laterUsed = laterUsedOwner.vehicleStock.listings.First(row => row.used);
                CompareAcceptedTransfer(log, laterUsedOwner, laterUsed, policy, prices, "later-used");
                SellerStaleness(log, laterUsedOwner, laterUsed, policy, prices);
                OwnerAndQuoteStaleness(log, laterUsedOwner, laterUsed, policy, prices);
            IdentityCollisionFence(log, laterUsedOwner, laterUsed, policy, prices);
            }
            catch (Exception error)
            {
                log.Check(false, "S10c characterization completed: " + error.GetType().FullName + " / " + error.Message);
                log.Add("RUNNER_EXCEPTION|" + error);
            }
            report.Append(log.Finish());
            Directory.CreateDirectory(outputFolder);
            File.WriteAllText(Path.Combine(outputFolder, "verification.txt"), report.ToString(), new UTF8Encoding(false));
            Debug.Log("S10c vehicle purchase characterization: " + outputFolder);
            if (log.Failures != 0) throw new InvalidOperationException("S10c vehicle purchase characterization failed; see " + outputFolder);
        }

        static PlayerProfile NewOwner(MechanicalCatalog catalog, int seed)
        {
            var owner = PlayerProfile.NewGame(FixedNow);
            owner.catalog = catalog;
            owner.cash = 100000000;
            owner.reputation = 100000;
            VehicleListings.Initialize(owner, catalog, seed);
            MechanicsOwnership.Ensure(owner, catalog);
            if (!owner.firstPurchasePending || owner.cars.Count != 0 || owner.vehicleStock.listings.Count != 3 ||
                owner.vehicleStock.listings.Any(row => row == null || !row.firstStarter))
                throw new InvalidDataException("Actual seeded starter listing fixture did not retain the first-purchase gate.");
            return owner;
        }

        static PlayerProfile NewLaterOwner(MechanicalCatalog catalog, int seed, OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = NewOwner(catalog, seed);
            var starter = owner.vehicleStock.listings.OrderBy(row => row.price).First();
            long now = Math.Max(FixedNow, owner.lastEconomyUtcTicks + 1024);
            var quote = PaidEconomy.Quote(owner, catalog, policy, prices,
                new PaymentRequest { kind = PaymentKind.Car, offer = starter }, now);
            VehicleCollection.Buy(owner, catalog, VehicleListings.Find(owner, starter.listingId), quote.Cost);
            owner.revision++;
            if (owner.firstPurchasePending || owner.vehicleStock.listings.Count <= 3 || owner.cars.Count != 1)
                throw new InvalidDataException("Actual starter purchase did not expose the later seeded market.");
            return owner;
        }

        static long Issue(PlayerProfile owner) => Math.Max(FixedNow + TimeSpan.TicksPerMinute, owner.lastEconomyUtcTicks + 1024);

        static void CompareAcceptedTransfer(Log log, PlayerProfile owner, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices, string label)
        {
            string before = JsonUtility.ToJson(owner);
            long issued = Issue(owner);
            var randomBefore = UnityEngine.Random.state;
            VehiclePurchaseAcceptance acceptance;
            long jsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            long jsonAfter;
            using (RuntimeDataEncodingProbe.Measure("s10c/purchase-capture-" + label))
            using (var identities = RuntimeEntropy.BeginIdentityObservation(8))
            {
                acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, issued);
                identities.Dispose();
                log.Check(identities.Closed && identities.Count == 1 &&
                    "payment-" + identities.EventAt(0).Value.ToString("N") == acceptance.PaymentId,
                    label + " capture allocates one payment identity and no gameplay asset identities");
            }
            jsonAfter = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            log.Check(jsonAfter == jsonBefore, label + " accepted listing capture makes no instrumented JSON encoding calls");
            log.Check(randomBefore.Equals(UnityEngine.Random.state), label + " acceptance and detached transfer do not consume Unity random state");
            log.Check(JsonUtility.ToJson(owner) == before, label + " acceptance leaves exact live owner values unchanged");
            log.Check(acceptance.ListingId == offer.listingId && acceptance.ModelId == offer.model &&
                acceptance.Cost == PaidEconomy.DealerPrice(owner.catalog, policy, prices, offer) &&
                acceptance.FuelLitres == offer.fuel.litres && acceptance.OilLitres == offer.fluids.oilLitres &&
                acceptance.CoolantLitres == offer.fluids.coolantLitres,
                label + " accepted quote retains exact listing, price and included resource quantities");
            log.Check(acceptance.ExpiresTicks - acceptance.IssuedTicks == TimeSpan.FromSeconds(policy.quoteSeconds).Ticks,
                label + " accepted quote expiry matches the current policy");
            acceptance.Validate(owner, policy, prices, issued);
            bool expired = false;
            try { acceptance.Validate(owner, policy, prices, acceptance.ExpiresTicks); }
            catch (InvalidOperationException) { expired = true; }
            log.Check(expired, label + " quote expiry is exclusive");

            var transfer = acceptance.AdmitTransfer(owner, policy, prices, issued,
                "s10c-car-" + label, "s10c-chassis-" + label, "s10c-engine-" + label);
            var reference = CartPreviewLiteralTestClone.Copy(owner);
            var referenceOffer = VehicleListings.Find(reference, offer.listingId);
            long paidAt = Math.Max(issued, reference.lastEconomyUtcTicks);
            var legacyQuote = PaidEconomy.Quote(reference, reference.catalog, policy, prices,
                new PaymentRequest { kind = PaymentKind.Car, offer = referenceOffer }, issued);
            log.Check(legacyQuote.Cost == acceptance.Cost, label + " typed accepted price matches the existing domain quote");
            if (owner.firstPurchasePending)
            {
                PaidEconomy.Pay(reference, reference.catalog, policy, prices, legacyQuote, paidAt,
                    VehicleListings.Find(reference, offer.listingId));
            }
            else
            {
                VehicleCollection.Buy(reference, reference.catalog, VehicleListings.Find(reference, offer.listingId), legacyQuote.Cost);
                reference.revision++;
            }
            var legacyCar = reference.SelectedCar;
            var legacyEngine = reference.engines.Single(item => item.instanceId == legacyCar.engineAssemblyId);

            var candidateCar = transfer.Car;
            candidateCar.instanceId = legacyCar.instanceId;
            candidateCar.chassisId = legacyCar.chassisId;
            candidateCar.engineAssemblyId = legacyCar.engineAssemblyId;
            candidateCar.installed.instanceId = legacyCar.installed.instanceId;
            log.Check(JsonUtility.ToJson(candidateCar) == JsonUtility.ToJson(legacyCar),
                label + " detached car exactly matches VehicleCollection.Buy after mapping new owner identities");

            var candidateEngine = transfer.Engine;
            candidateEngine.instanceId = legacyEngine.instanceId;
            candidateEngine.parentVehicleId = legacyEngine.parentVehicleId;
            log.Check(JsonUtility.ToJson(candidateEngine) == JsonUtility.ToJson(legacyEngine),
                label + " detached engine placement and values match the existing domain purchase");

            var candidateParts = transfer.Parts.OrderBy(item => item.instanceId, StringComparer.Ordinal).ToArray();
            var legacyParts = legacyCar.installed.slots.Select(binding => reference.parts.Single(item => item.instanceId == binding.partInstanceId))
                .OrderBy(item => item.instanceId, StringComparer.Ordinal).ToArray();
            log.Check(candidateParts.Length == offer.parts.Count && legacyParts.Length == candidateParts.Length,
                label + " transfer contains every exact seller fitted part");
            bool partsMatch = candidateParts.Length == legacyParts.Length;
            for (int i = 0; partsMatch && i < candidateParts.Length; i++)
            {
                var candidate = candidateParts[i];
                var expected = legacyParts[i];
                partsMatch = candidate.instanceId == offer.parts.OrderBy(item => item.instanceId, StringComparer.Ordinal).ElementAt(i).instanceId;
                candidate.ownerId = expected.ownerId;
                partsMatch &= JsonUtility.ToJson(candidate) == JsonUtility.ToJson(expected);
            }
            log.Check(partsMatch, label + " seller part IDs, positions, conditions, faults and member histories match exactly");
            var sellerWheelPack = offer.parts.FirstOrDefault(part => owner.catalog.Find(part.definitionId).category == PartCategory.Wheels);
            if (sellerWheelPack != null && (sellerWheelPack.condition.elements == null || sellerWheelPack.condition.elements.Length == 0))
            {
                var transferredWheelPack = transfer.Parts.Single(part => owner.catalog.Find(part.definitionId).category == PartCategory.Wheels);
                log.Check(transferredWheelPack.condition.elements.Select((member, index) => member.id ==
                    transferredWheelPack.instanceId + "/element/" + index.ToString(CultureInfo.InvariantCulture)).All(value => value),
                    label + " empty wheel shell receives the exact legacy deterministic /element/0..3 member identities");
            }
            log.Check(legacyCar.vehicleId == offer.model && legacyCar.paintHex == offer.paint &&
                legacyCar.mileageKm == offer.mileageKm && legacyCar.usedHistory.SequenceEqual(offer.historyNotes) &&
                legacyCar.fuel.litres == offer.fuel.litres && legacyCar.fluids.oilLitres == offer.fluids.oilLitres &&
                legacyCar.fluids.coolantLitres == offer.fluids.coolantLitres,
                label + " domain purchase retains seller tune, paint, mileage, history and resources");
            if (offer.used)
                log.Check(offer.parts.Any(part => part.condition.health < 1 || part.condition.failed ||
                        part.condition.elements.Any(element => element.health < 1 || element.fault != ElementFault.None) ||
                        part.condition.tires.Any(tire => tire.health < 1 || tire.failed)),
                    label + " used seller fixture contains actual wear or fault evidence");

            long transferJsonBefore = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            long transferJsonAfter;
            using (RuntimeDataEncodingProbe.Measure("s10c/purchase-transfer-" + label))
            using (var identities = RuntimeEntropy.BeginIdentityObservation(8))
            {
                transfer = acceptance.AdmitTransfer(owner, policy, prices, issued,
                    "s10c-car-verify-" + label, "s10c-chassis-verify-" + label, "s10c-engine-verify-" + label);
                identities.Dispose();
                log.Check(identities.Closed && identities.Count == 0,
                    label + " transfer reuses supplied owner identities without allocating IDs");
            }
            transferJsonAfter = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            log.Check(transferJsonAfter == transferJsonBefore, label + " transfer preparation makes no instrumented JSON encoding calls");
            log.Check(JsonUtility.ToJson(owner) == before, label + " transfer leaves seller and live owner data unchanged");
        }

        static void SellerStaleness(Log log, PlayerProfile source, VehicleOffer sourceOffer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            RequireRejected(log, source, sourceOffer, policy, prices, "same-revision seller health mutation", (owner, offer) =>
            {
                owner.vehicleStock.listings.Single(row => row.listingId == offer.listingId).parts[0].condition.health -= .001f;
            });
            RequireRejected(log, source, sourceOffer, policy, prices, "same-revision protected tire-member mutation", (owner, offer) =>
            {
                var tire = owner.vehicleStock.listings.Single(row => row.listingId == offer.listingId).parts
                    .SelectMany(part => part.condition.tires ?? Array.Empty<TireCondition>()).FirstOrDefault();
                if (tire == null) throw new InvalidOperationException("Seeded used listing has no actual tire history member.");
                tire.consumedLife += .0001;
            });
            RequireRejected(log, source, sourceOffer, policy, prices, "same-revision protected fluid mutation", (owner, offer) =>
            {
                owner.vehicleStock.listings.Single(row => row.listingId == offer.listingId).fluids.oilCondition -= .001;
            });
            RequireRejected(log, source, sourceOffer, policy, prices, "same-revision exact fuel history mutation", (owner, offer) =>
            {
                owner.vehicleStock.listings.Single(row => row.listingId == offer.listingId).fuel.cumulativeUsedLitres += .01;
            });
        }

        static void OwnerAndQuoteStaleness(Log log, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            RequireRejected(log, source, offer, policy, prices, "same-revision selected owner change", owner =>
            {
                owner.selectedOwnedVehicleId = "other-selected-owner";
                owner.selectedVehicleId = "other-selected-model";
            });
            RequireRejected(log, source, offer, policy, prices, "same-revision cash change", owner => owner.cash--);
            RequireRejected(log, source, offer, policy, prices, "same-revision reputation change", owner => owner.reputation++);
            RequireRejected(log, source, offer, policy, prices, "same-revision market generation change", owner => owner.vehicleStock.generation++);
            RequireRejected(log, source, offer, policy, prices, "same-revision market knowledge change", owner => owner.vehicleStock.knowledgeRevision++);
            RequireRejected(log, source, offer, policy, prices, "same-revision paid clock change", owner => owner.lastEconomyUtcTicks++);
            RequireRejected(log, source, offer, policy, prices, "same-revision unsettled run admission gate", owner =>
            {
                owner.runCheckpoints.Add(new RunCheckpoint { runId = "s10c-active-run", ownedVehicleId = owner.selectedOwnedVehicleId, settled = false });
            });
            var detachedOwner = CartPreviewLiteralTestClone.Copy(source);
            var acceptance = VehiclePurchaseAcceptance.Capture(detachedOwner, offer.listingId, policy, prices, Issue(detachedOwner));
            bool foreignOwner = false;
            try { acceptance.Validate(source, policy, prices, acceptance.IssuedTicks); }
            catch (InvalidOperationException) { foreignOwner = true; }
            log.Check(foreignOwner, "acceptance cannot be admitted against another PlayerProfile identity");
            bool atIssue = true;
            try { acceptance.Validate(detachedOwner, policy, prices, acceptance.IssuedTicks); }
            catch (InvalidOperationException) { atIssue = false; }
            bool beforeIssueRejected = false;
            try { acceptance.Validate(detachedOwner, policy, prices, acceptance.IssuedTicks - 1); }
            catch (InvalidOperationException) { beforeIssueRejected = true; }
            log.Check(atIssue && beforeIssueRejected, "purchase quote issue time is inclusive and earlier admission is rejected");
        }

        static void ReplacementIdentityFence(Log log, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var accepted = VehicleListings.Find(owner, offer.listingId);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, accepted.listingId, policy, prices, Issue(owner));
            var generator = CartPreviewLiteralTestClone.Copy(source);
            VehicleListings.Consume(generator, generator.catalog, VehicleListings.Find(generator, offer.listingId));
            var replacement = VehicleListings.Find(generator, offer.listingId);
            if (replacement == null || replacement.model != accepted.model || replacement.price != accepted.price ||
                replacement.parts.Select(part => part.instanceId).SequenceEqual(accepted.parts.Select(part => part.instanceId)))
                throw new InvalidDataException("Actual same-model replacement listing did not preserve listing ID/price while changing seller identities.");
            int index = owner.vehicleStock.listings.FindIndex(row => row.listingId == accepted.listingId);
            owner.vehicleStock.listings[index] = replacement;
            bool rejected = false;
            string before = JsonUtility.ToJson(owner);
            try { acceptance.AdmitTransfer(owner, policy, prices, acceptance.IssuedTicks,
                "s10c-car-stale-replacement", "s10c-chassis-stale-replacement", "s10c-engine-stale-replacement"); }
            catch (InvalidOperationException) { rejected = true; }
            log.Check(rejected && JsonUtility.ToJson(owner) == before && replacement.listingId == accepted.listingId && replacement.price == accepted.price &&
                replacement.parts.Select(part => part.instanceId).SequenceEqual(
                    generator.vehicleStock.listings.Single(row => row.listingId == offer.listingId).parts.Select(part => part.instanceId)),
                "same-model/same-listing-ID/same-price regenerated seller is rejected without mutation when actual part identities differ");
        }

        static void IdentityCollisionFence(Log log, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var seller = VehicleListings.Find(owner, offer.listingId);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, seller.listingId, policy, prices, Issue(owner));
            var sellerMember = seller.parts.SelectMany(part =>
                (part.condition.elements ?? Array.Empty<EngineElement>()).Select(element => new { Part = part, Element = element }))
                .FirstOrDefault(row => row.Element != null && !string.IsNullOrEmpty(row.Element.id));
            if (sellerMember == null) throw new InvalidDataException("Actual seller listing has no descendant member identity for collision coverage.");
            var member = sellerMember.Element.Copy();
            string memberDefinition = string.IsNullOrEmpty(member.definitionId) ? sellerMember.Part.definitionId : member.definitionId;
            owner.looseEngineElements.Add(new LooseEngineElement
            {
                definitionId = memberDefinition,
                storageId = SharedInventory.Storage,
                unitPrice = Math.Max(1, catalogPrice(owner.catalog, memberDefinition)),
                tireUnit = member is TireCondition,
                element = member
            });
            string before = JsonUtility.ToJson(owner);
            bool rejected = false;
            try { acceptance.AdmitTransfer(owner, policy, prices, acceptance.IssuedTicks,
                "s10c-car-member-collision", "s10c-chassis-member-collision", "s10c-engine-member-collision"); }
            catch (InvalidOperationException) { rejected = true; }
            log.Check(rejected && JsonUtility.ToJson(owner) == before,
                "same-revision seller member collision with an actual loose engine unit rejects admission without changing owner state");
        }

        static void EmptyWheelCollisionFence(Log log, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var seller = VehicleListings.Find(owner, offer.listingId);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, seller.listingId, policy, prices, Issue(owner));
            var wheel = seller.parts.Single(part => owner.catalog.Find(part.definitionId).category == PartCategory.Wheels);
            string proposedMemberId = wheel.instanceId + "/element/0";
            owner.looseEngineElements.Add(new LooseEngineElement
            {
                definitionId = wheel.definitionId,
                storageId = SharedInventory.Storage,
                unitPrice = Math.Max(1, catalogPrice(owner.catalog, wheel.definitionId)),
                element = new WheelElement
                {
                    id = proposedMemberId, definitionId = wheel.definitionId, role = "wheel", cylinder = -1,
                    valve = -1, health = wheel.condition.health
                }
            });
            string before = JsonUtility.ToJson(owner);
            bool rejected = false;
            try { acceptance.AdmitTransfer(owner, policy, prices, acceptance.IssuedTicks,
                "s10c-car-wheel-collision", "s10c-chassis-wheel-collision", "s10c-engine-wheel-collision"); }
            catch (InvalidOperationException) { rejected = true; }
            log.Check(rejected && JsonUtility.ToJson(owner) == before,
                "deterministic empty-wheel member identity collision with an actual loose wheel rejects without mutation");
        }

        static void MalformedWheelTransferChecks(Log log, MechanicalCatalog catalog,
            PlayerProfile source, VehicleOffer sourceOffer)
        {
            var duplicateOwner = CartPreviewLiteralTestClone.Copy(source);
            var duplicateOffer = VehicleListings.Find(duplicateOwner, sourceOffer.listingId);
            var duplicatePack = duplicateOffer.parts.Single(part => catalog.Find(part.definitionId).category == PartCategory.Wheels);
            duplicatePack.condition.elements[1].cylinder = duplicatePack.condition.elements[0].cylinder;
            RejectMalformedTransfer(log, duplicateOwner, duplicateOffer, "duplicate wheel corner positions");

            var wrongDefinitionOwner = CartPreviewLiteralTestClone.Copy(source);
            var wrongDefinitionOffer = VehicleListings.Find(wrongDefinitionOwner, sourceOffer.listingId);
            var wrongDefinitionPack = wrongDefinitionOffer.parts.Single(part => catalog.Find(part.definitionId).category == PartCategory.Wheels);
            wrongDefinitionPack.condition.elements[0].definitionId = catalog.parts.First(definition => definition.category != PartCategory.Wheels).id;
            RejectMalformedTransfer(log, wrongDefinitionOwner, wrongDefinitionOffer, "wrong authored wheel corner definition");

            var wrongVersionOwner = CartPreviewLiteralTestClone.Copy(source);
            var wrongVersionOffer = VehicleListings.Find(wrongVersionOwner, sourceOffer.listingId);
            var wrongVersionPack = wrongVersionOffer.parts.Single(part => catalog.Find(part.definitionId).category == PartCategory.Wheels);
            wrongVersionPack.version = 0;
            RejectMalformedTransfer(log, wrongVersionOwner, wrongVersionOffer, "unsupported seller wheel pack version");
        }

        static void RejectMalformedTransfer(Log log, PlayerProfile owner, VehicleOffer offer, string label)
        {
            string before = JsonUtility.ToJson(owner);
            bool rejected = false;
            try { VehiclePurchaseTransfer.Prepare(owner.catalog, offer,
                "s10c-malformed-car", "s10c-malformed-chassis", "s10c-malformed-engine"); }
            catch (InvalidOperationException) { rejected = true; }
            log.Check(rejected && JsonUtility.ToJson(owner) == before,
                label + " is rejected without mutating its source fixture");
        }

        static int catalogPrice(MechanicalCatalog catalog, string definitionId)
            => catalog.Find(definitionId)?.price ?? 1;

        delegate void OwnerMutation(PlayerProfile owner);
        delegate void SellerMutation(PlayerProfile owner, VehicleOffer offer);

        static void RequireRejected(Log log, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices, string label, OwnerMutation mutation)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, Issue(owner));
            mutation(owner);
            string before = JsonUtility.ToJson(owner);
            bool rejected = false;
            try { acceptance.AdmitTransfer(owner, policy, prices, acceptance.IssuedTicks,
                "s10c-car-rejected", "s10c-chassis-rejected", "s10c-engine-rejected"); }
            catch (InvalidOperationException) { rejected = true; }
            log.Check(rejected && JsonUtility.ToJson(owner) == before, label + " rejects admission without changing the owner");
        }

        static void RequireRejected(Log log, PlayerProfile source, VehicleOffer offer,
            OperatingPolicy policy, ValuationPolicy prices, string label, SellerMutation mutation)
        {
            var owner = CartPreviewLiteralTestClone.Copy(source);
            var acceptance = VehiclePurchaseAcceptance.Capture(owner, offer.listingId, policy, prices, Issue(owner));
            mutation(owner, VehicleListings.Find(owner, offer.listingId));
            string before = JsonUtility.ToJson(owner);
            log.Check(owner.revision == acceptance.Revision && owner.vehicleStock.listings.Single(row => row.listingId == offer.listingId).price == offer.price,
                label + " fixture keeps ledger revision and public ask unchanged");
            bool rejected = false;
            try { acceptance.AdmitTransfer(owner, policy, prices, acceptance.IssuedTicks,
                "s10c-car-rejected-seller", "s10c-chassis-rejected-seller", "s10c-engine-rejected-seller"); }
            catch (InvalidOperationException) { rejected = true; }
            log.Check(rejected && JsonUtility.ToJson(owner) == before, label + " rejects exact seller admission without changing the owner");
        }
    }
}
#endif
