using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Prepared, narrow in-memory publication for a confirmed inventory sale.</summary>
    internal sealed class InventorySaleOwnerPublication
    {
        const int ReceiptLimit = 256;

        readonly PlayerProfile owner;
        readonly List<PartInstance> parts;
        readonly List<LooseEngineElement> units;
        readonly List<EngineAssemblyInstance> engines;
        readonly List<OwnedCar> cars;
        readonly List<DealerStock> dealer;
        readonly DealerStock dealerListing;
        readonly int dealerCount;
        readonly List<EconomyReceipt> receipts;
        readonly PartInstance[] beforeParts;
        readonly PartInstance[] liveParts;
        readonly LooseEngineElement beforeUnit;
        readonly LooseEngineElement expectedUnit;
        readonly EngineAssemblyInstance soldEngine;
        readonly string soldEngineName;
        readonly OwnedCar mountedCar;
        readonly EngineRebuildEngineFacts engineBefore;
        readonly EngineRebuildCarState mountedCarBefore;
        readonly CartApplyCarSnapshot mountedCarAfter;
        readonly SlotBinding[] detachmentSlots;
        readonly Tune detachmentTune;
        readonly FluidState detachedFluids;
        readonly EconomyReceipt[] existingReceipts;
        readonly PartEdit[] partEdits;
        readonly PartEdit[] removedPartEdits;
        readonly PartEdit[] changedPartEdits;
        readonly int cashBefore, cashAfter;
        readonly long revision, storageCommit, lastEconomyTicks;
        readonly EconomyReceipt receipt;
        readonly bool hasUnitSale, hasEngineSale;
        bool applied;

        sealed class PartEdit
        {
            internal readonly string Id;
            internal readonly PartInstance Live, Next;
            internal readonly int Index;
            internal readonly bool Remove;
            internal PartEdit(string id, PartInstance live, PartInstance next, int index, bool remove)
            { Id = id; Live = live; Next = next; Index = index; Remove = remove; }
        }

        internal InventorySaleOwnerPublication(PlayerProfile owner, InventorySaleTransition transition)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            if (transition == null) throw new ArgumentNullException(nameof(transition));
            if (transition.Changes == null || !transition.Changes.Succeeded || !transition.Changes.HasCashDelta ||
                !transition.Changes.CashBefore.HasValue || !transition.Changes.CashAfter.HasValue)
                throw new InvalidDataException("Inventory sale transition has no successful cash change.");
            if (owner.parts == null || owner.looseEngineElements == null || owner.engines == null ||
                owner.cars == null || owner.economyReceipts == null)
                throw new InvalidDataException("Inventory sale owner lists are unavailable.");
            if (owner.revision != transition.OwnerRevision || owner.storageCommit != transition.StorageCommit ||
                owner.cash != transition.Changes.CashBefore || owner.lastEconomyUtcTicks != transition.OwnerLastEconomyUtcTicks ||
                transition.AcceptedUtcTicks < owner.lastEconomyUtcTicks || transition.Changes.CashAfter < owner.cash)
                throw new InvalidDataException("Inventory sale transition no longer matches its live owner clocks.");

            parts = owner.parts;
            units = owner.looseEngineElements;
            engines = owner.engines;
            cars = owner.cars;
            receipts = owner.economyReceipts;
            dealer = owner.inventory?.dealer ?? throw new InvalidDataException("Inventory sale dealer shelf is unavailable.");
            dealerCount = dealer.Count;
            revision = owner.revision;
            storageCommit = owner.storageCommit;
            lastEconomyTicks = owner.lastEconomyUtcTicks;
            cashBefore = owner.cash;
            cashAfter = transition.Changes.CashAfter.Value;
            receipt = transition.CreateEconomyReceipt();
            if (receipt.revision != checked(revision + 1) || receipt.cashBefore != cashBefore ||
                receipt.cashAfter != cashAfter || receipt.utcTicks != transition.AcceptedUtcTicks ||
                receipts.Any(value => value == null || value.id == receipt.id))
                throw new InvalidDataException("Inventory sale receipt conflicts with live owner history.");
            existingReceipts = receipts.ToArray();
            if (receipts.Capacity < Math.Min(ReceiptLimit, receipts.Count + 1))
                receipts.Capacity = Math.Min(ReceiptLimit, receipts.Count + 1);

            beforeParts = RestoreParts(transition.PartsBefore);
            liveParts = beforeParts.Select(expected => FindUnique(parts, part => part?.instanceId == expected.instanceId ? part : null,
                "affected part")).ToArray();
            var changes = transition.Changes;
            var changeParts = changes.Parts ?? Array.Empty<CartApplyPartSnapshot>();
            partEdits = changeParts.Select(snapshot =>
            {
                string id = Existing(snapshot.Identity);
                PartInstance live = FindUnique(parts, part => part?.instanceId == id ? part : null, "affected part");
                int index = parts.IndexOf(live);
                if (snapshot.Deleted) return new PartEdit(id, live, null, index, true);
                var next = CheckoutPaidAssetValues.RestorePart(snapshot, Existing);
                var before = beforeParts.SingleOrDefault(value => value.instanceId == id);
                if (before == null || !SameCondition(next, before))
                    throw new InvalidDataException("Sale publication changes a retained part's physical condition.");
                return new PartEdit(id, live, next, index, false);
            }).ToArray();
            var beforePartIds = new HashSet<string>(beforeParts.Select(value => value.instanceId), StringComparer.Ordinal);
            if (partEdits.Any(edit => !beforePartIds.Contains(edit.Id)))
                throw new InvalidDataException("Sale part changes exceed the captured before-image set.");
            removedPartEdits = partEdits.Where(edit => edit.Remove).OrderByDescending(edit => edit.Index).ToArray();
            changedPartEdits = partEdits.Where(edit => !edit.Remove).ToArray();

            hasUnitSale = transition.Kind == ValuationKind.LooseElement;
            if (transition.Kind == ValuationKind.LoosePart || hasUnitSale)
            {
                if (transition.Kind == ValuationKind.LoosePart && partEdits.Length == 0)
                    throw new InvalidDataException("Loose-part sale has no physical removal evidence.");
                if (transition.Kind == ValuationKind.LoosePart && !partEdits.Any(edit => edit.Remove && edit.Id == transition.AssetId))
                    throw new InvalidDataException("Loose-part sale does not remove its quoted part identity.");
                beforeUnit = hasUnitSale ? FindUnique(units, unit => unit?.element?.id == transition.AssetId ? unit : null,
                    "affected loose element") : null;
                if (hasUnitSale)
                {
                    var expected = transition.LooseUnitBefore;
                    expectedUnit = expected == null ? null : CheckoutPaidAssetValues.RestoreUnit(expected, Existing);
                    if (expectedUnit == null || !SameUnit(beforeUnit, expectedUnit))
                        throw new InvalidDataException("Loose-element sale evidence differs from its live source.");
                    if (!(changes.Units ?? Array.Empty<CartApplyUnitSnapshot>()).Any(value => value.Deleted && Existing(value.Identity) == transition.AssetId))
                        throw new InvalidDataException("Loose-element sale has no matching unit removal evidence.");
                }
                var listing = changes.Dealer.SingleOrDefault(row => !row.Deleted && Existing(row.Identity) == transition.AssetId)
                    ?? throw new InvalidDataException("Loose-item sale is missing its dealer transfer.");
                if (listing.IsUnit != hasUnitSale || listing.PaidPrice != cashAfter - cashBefore)
                    throw new InvalidDataException("Loose-item sale dealer transfer differs from the accepted quote.");
                if (hasUnitSale)
                {
                    if (!SameUnit(beforeUnit, CheckoutPaidAssetValues.RestoreUnit(listing.Unit, Existing)))
                        throw new InvalidDataException("Loose-unit sale would change its physical condition.");
                    dealerListing = new DealerStock { isUnit = true, unit = beforeUnit, paidPrice = listing.PaidPrice };
                }
                else
                {
                    var item = partEdits.Single(edit => edit.Id == transition.AssetId).Live;
                    if (!SamePart(item, CheckoutPaidAssetValues.RestorePart(listing.Part, Existing)))
                        throw new InvalidDataException("Loose-part sale would change its physical condition.");
                    dealerListing = new DealerStock { part = item, paidPrice = listing.PaidPrice };
                }
                if (dealer.Capacity == dealerCount) dealer.Capacity = checked(dealerCount + 1);
            }

            hasEngineSale = transition.Kind == ValuationKind.Engine;
            if (hasEngineSale)
            {
                soldEngine = FindUnique(engines, engine => engine?.instanceId == transition.AssetId ? engine : null,
                    "affected engine");
                soldEngineName = soldEngine.customName;
                if (transition.EngineBefore == null || !transition.EngineBefore.Matches(owner, soldEngine.parentVehicleId))
                    throw new InvalidDataException("Engine-sale evidence differs from its live source.");
                engineBefore = transition.EngineBefore;
                if (transition.MountedCarBefore != null)
                {
                    mountedCar = FindUnique(cars, car => car?.instanceId == transition.MountedCarId ? car : null,
                        "mounted car");
                    if (!transition.MountedCarBefore.Matches(mountedCar))
                        throw new InvalidDataException("Mounted-car sale evidence differs from its live source.");
                    mountedCarBefore = transition.MountedCarBefore;
                    mountedCarAfter = changes.Cars?.SingleOrDefault(value => !value.Deleted && Existing(value.InstanceId) == mountedCar.instanceId)
                        ?? throw new InvalidDataException("Mounted-car detachment snapshot is missing.");
                    if (mountedCar.installed == null || mountedCar.installed.slots == null || mountedCarAfter.Bindings == null)
                        throw new InvalidDataException("Mounted-car detachment bindings are unavailable.");
                    detachmentSlots = mountedCarAfter.Bindings.Select(binding => binding == null ? null :
                        new SlotBinding { slot = binding.Slot, partInstanceId = Existing(binding.PartId) }).ToArray();
                    detachmentTune = CheckoutOwnerDeltas.RestoreTune(mountedCarAfter.Tune);
                    detachedFluids = new FluidState();
                    if (mountedCar.installed.slots.Capacity < detachmentSlots.Length)
                        mountedCar.installed.slots.Capacity = detachmentSlots.Length;
                }
            }
            if (!MatchesLive(owner)) throw new InvalidDataException("Live inventory changed during sale publication preparation.");
        }

        internal bool MatchesLive(PlayerProfile candidate)
        {
            try
            {
                if (applied || !ReferenceEquals(candidate, owner) || candidate.revision != revision ||
                    candidate.storageCommit != storageCommit || candidate.cash != cashBefore ||
                    candidate.lastEconomyUtcTicks != lastEconomyTicks || !ReferenceEquals(candidate.parts, parts) ||
                    !ReferenceEquals(candidate.looseEngineElements, units) || !ReferenceEquals(candidate.engines, engines) ||
                    !ReferenceEquals(candidate.cars, cars) || !ReferenceEquals(candidate.economyReceipts, receipts) ||
                    receipts.Count != existingReceipts.Length || !ReferenceEquals(candidate.inventory?.dealer, dealer) ||
                    dealerListing != null && (dealer.Count != dealerCount || dealer.Any(row => row?.Id == dealerListing.Id)))
                    return false;
                for (int i = 0; i < existingReceipts.Length; i++)
                    if (!ReferenceEquals(receipts[i], existingReceipts[i]) || receipts[i]?.id == receipt.id) return false;
                for (int i = 0; i < beforeParts.Length; i++)
                    if (!ReferenceEquals(FindUnique(parts, part => part?.instanceId == beforeParts[i].instanceId ? part : null, "affected part"), liveParts[i]) ||
                        !SamePart(liveParts[i], beforeParts[i])) return false;
                foreach (var edit in partEdits)
                    if (edit.Index < 0 || edit.Index >= parts.Count || !ReferenceEquals(parts[edit.Index], edit.Live)) return false;
                if (beforeUnit != null && (!ReferenceEquals(FindUnique(units, unit => unit?.element?.id == beforeUnit.element.id ? unit : null,
                        "affected loose element"), beforeUnit) || !SameUnit(beforeUnit, expectedUnit))) return false;
                if (hasEngineSale && (!ReferenceEquals(FindUnique(engines, engine => engine?.instanceId == soldEngine.instanceId ? engine : null,
                        "affected engine"), soldEngine) || soldEngine.customName != soldEngineName ||
                        !engineBefore.Matches(candidate, soldEngine.parentVehicleId))) return false;
                if (mountedCar != null && (!ReferenceEquals(FindUnique(cars, car => car?.instanceId == mountedCar.instanceId ? car : null,
                        "mounted car"), mountedCar) || !mountedCarBefore.Matches(mountedCar))) return false;
                return true;
            }
            catch (InvalidDataException) { return false; }
        }

        internal void Apply()
        {
            if (!MatchesLive(owner)) throw new InvalidOperationException("Inventory sale owner changed before publication.");
            foreach (var edit in removedPartEdits)
                parts.RemoveAt(edit.Index);
            foreach (var edit in changedPartEdits)
                ApplyPart(edit.Live, edit.Next);
            if (beforeUnit != null) units.Remove(beforeUnit);
            if (dealerListing != null) dealer.Add(dealerListing);
            if (hasEngineSale)
            {
                if (mountedCar != null) ApplyMountedCarDetachment(mountedCar);
                engines.Remove(soldEngine);
            }
            owner.cash = cashAfter;
            owner.lastEconomyUtcTicks = receipt.utcTicks;
            while (receipts.Count >= ReceiptLimit) receipts.RemoveAt(0);
            receipts.Add(receipt);
            applied = true;
        }

        void ApplyMountedCarDetachment(OwnedCar car)
        {
            car.engineAssemblyId = string.Empty;
            if (car.installed == null || car.installed.slots == null || mountedCarAfter.Tune == null)
                throw new InvalidDataException("Mounted-car detachment snapshot is incomplete.");
            car.installed.slots.Clear();
            car.installed.slots.AddRange(detachmentSlots);
            car.fluids = detachedFluids;
            car.tune = detachmentTune;
        }

        static PartInstance[] RestoreParts(IReadOnlyList<CartApplyPartSnapshot> snapshots)
            => (snapshots ?? Array.Empty<CartApplyPartSnapshot>()).Select(value => CheckoutPaidAssetValues.RestorePart(value, Existing)).ToArray();

        static string Existing(CartApplyIdentityRef value)
        {
            if (value.IsVirtual)
                throw new InvalidDataException("Inventory sale contains a non-existing physical identity.");
            return value.ExistingId;
        }

        static T FindUnique<T>(IEnumerable<T> values, Func<T, T> match, string label) where T : class
        {
            T found = null;
            foreach (var value in values)
            {
                T candidate = match(value);
                if (candidate == null) continue;
                if (found != null) throw new InvalidDataException("Duplicate " + label + " identity in live owner.");
                found = candidate;
            }
            return found ?? throw new InvalidDataException("Missing " + label + " in live owner.");
        }

        static bool SamePart(PartInstance live, PartInstance expected)
            => Rows(live).SequenceEqual(Rows(expected), StateRowComparer.Instance);

        static bool SameCondition(PartInstance left, PartInstance right)
            => new[] { TypedPartRecord.CaptureCondition(left.instanceId, left.condition) }
                .Concat(TypedPartRecord.CaptureMembers(left))
                .SequenceEqual(new[] { TypedPartRecord.CaptureCondition(right.instanceId, right.condition) }
                    .Concat(TypedPartRecord.CaptureMembers(right)), StateRowComparer.Instance);

        static TypedStateRecord[] Rows(PartInstance part)
            => new[] { TypedPartRecord.CaptureHardware(part, 0), TypedPartRecord.CaptureCondition(part.instanceId, part.condition) }
                .Concat(TypedPartRecord.CaptureMembers(part)).ToArray();

        static bool SameUnit(LooseEngineElement left, LooseEngineElement right)
        {
            if (left?.element == null || right?.element == null) return false;
            var leftRows = new[] { TypedPartInventoryRecords.CaptureLoose(left, null),
                TypedPartMemberRecord.Capture(left.element, null, null) };
            var rightRows = new[] { TypedPartInventoryRecords.CaptureLoose(right, null),
                TypedPartMemberRecord.Capture(right.element, null, null) };
            return leftRows.SequenceEqual(rightRows, StateRowComparer.Instance);
        }

        static void ApplyPart(PartInstance target, PartInstance source)
        {
            target.version = source.version; target.instanceId = source.instanceId; target.definitionId = source.definitionId;
            target.storageId = source.storageId; target.location = source.location; target.ownerId = source.ownerId;
            target.slot = source.slot;
            // Sales only relocate surviving engine parts; physical condition is retained on
            // the original object and never normalized or replaced here.
        }

        sealed class StateRowComparer : IEqualityComparer<TypedStateRecord>
        {
            internal static readonly StateRowComparer Instance = new StateRowComparer();
            public bool Equals(TypedStateRecord x, TypedStateRecord y)
                => x != null && y != null && x.CanonicalBytes().AsSpan().SequenceEqual(y.CanonicalBytes());
            public int GetHashCode(TypedStateRecord value) => 0;
        }
    }
}
