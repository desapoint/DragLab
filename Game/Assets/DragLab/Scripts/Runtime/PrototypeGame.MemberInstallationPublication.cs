using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
#if UNITY_EDITOR
        internal static TypedMemberInstallationWrite CaptureMemberInstallationForVerification(PlayerProfile owner,
            IndividualMemberInstallation move, TypedSaveSlotBinding binding, SqliteStateOwnerReceipt receipt,
            string operationId, long acceptedTick, bool predecessor = false)
        {
            var publication = new MemberInstallationPublication(owner, move, owner.SelectedCar?.instanceId);
            return publication.CreateWrite(binding, receipt, operationId, acceptedTick, predecessor);
        }
#endif

        sealed class MemberInstallationPublication : InventoryPublication
        {
            readonly IndividualMemberInstallation move;
            readonly PartInstance afterPart;
            readonly LooseEngineElement[] returned;
            readonly HashSet<string> consumedIds;
            readonly HashSet<string> replacedMemberIds = new HashSet<string>(StringComparer.Ordinal);
            readonly HashSet<string> replacedPositions = new HashSet<string>(StringComparer.Ordinal);
            readonly string partId, ownerId;
            readonly PartCategory category;
            readonly bool storedEngine;
            readonly int partOrder;
            readonly TypedStateRecord beforeHardware, beforeCondition;
            readonly TypedStateRecord[] beforeFittedMembers;
            readonly (LooseEngineElement Unit, int Order, TypedStateRecord Wrapper, TypedStateRecord Member)[] beforeLoose;

            internal TypedStateRecord Placement { get; }
            internal TypedStateRecord Binding { get; }
            internal CheckoutRowDelta[] Rows { get; }
            internal TypedMemberPurchase Purchase { get; }
            readonly TypedGarageWriteWitness ownerFacts;

            internal MemberInstallationPublication(PlayerProfile owner, IndividualMemberInstallation move, string selectedCarId)
                : base(selectedCarId)
            {
                this.move = move;
                var beforePart = move.BeforePart;
                afterPart = move.AfterPart;
                partId = beforePart.instanceId;
                ownerId = beforePart.ownerId;
                category = owner.catalog.Find(beforePart.definitionId).category;
                storedEngine = move.Engine != null;
                if (!storedEngine && move.Car?.instanceId != CarId)
                    throw new InvalidOperationException("The selected car changed. Review the installation again.");
                if (!TryCaptureTarget(owner, out var placement, out var binding))
                    throw new InvalidOperationException("The installed part changed. Review the installation again.");
                Placement = placement;
                Binding = binding;
                Purchase = move.Purchase == null ? null : TypedMemberPurchase.Capture(move.Purchase);
                ownerFacts = new TypedGarageWriteWitness(move.Engine, owner.SelectedCar, owner.cash, owner.lastEconomyUtcTicks);
                partOrder = owner.parts.IndexOf(move.LivePart);
                beforeHardware = TypedPartRecord.CaptureHardware(beforePart, partOrder);
                beforeCondition = TypedPartRecord.CaptureCondition(partId, beforePart.condition);
                beforeFittedMembers = TypedPartRecord.CaptureMembers(beforePart);

                var rows = new List<CheckoutRowDelta>
                {
                    new CheckoutRowDelta(beforeHardware, beforeHardware),
                    new CheckoutRowDelta(beforeCondition, TypedPartRecord.CaptureCondition(partId, afterPart.condition))
                };
                var before = beforeFittedMembers.ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
                var after = TypedPartRecord.CaptureMembers(afterPart).ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
                var consumed = move.Consumed;
                consumedIds = new HashSet<string>(consumed.Select(unit => unit.element.id), StringComparer.Ordinal);
                returned = move.Returned.ToArray();
                beforeLoose = new (LooseEngineElement, int, TypedStateRecord, TypedStateRecord)[consumed.Count];
                for (int index = 0; index < consumed.Count; index++)
                {
                    var unit = consumed[index];
                    int order = owner.looseEngineElements.IndexOf(unit);
                    var wrapper = TypedPartInventoryRecords.CaptureLoose(unit, order);
                    var member = TypedPartMemberRecord.Capture(unit.element, null, null);
                    beforeLoose[index] = (unit, order, wrapper, member);
                    rows.Add(new CheckoutRowDelta(wrapper, null));
                    before.Add(unit.element.id, member);
                }
                for (int order = 0; order < returned.Length; order++)
                {
                    var unit = returned[order];
                    rows.Add(new CheckoutRowDelta(null, TypedPartInventoryRecords.CaptureLoose(unit, order)));
                    after.Add(unit.element.id, TypedPartMemberRecord.Capture(unit.element, null, null));
                    replacedMemberIds.Add(unit.element.id);
                    replacedPositions.Add(unit.element.id);
                    int fittedIndex = Array.FindIndex(beforePart.condition.elements, member => member.id == unit.element.id);
                    if (category == PartCategory.Tires || category == PartCategory.Wheels)
                        replacedPositions.Add((category == PartCategory.Tires ? "tire:" : "wheel:") +
                            fittedIndex.ToString(CultureInfo.InvariantCulture));
                }
                foreach (string id in before.Keys.Union(after.Keys, StringComparer.Ordinal))
                {
                    before.TryGetValue(id, out var previous);
                    after.TryGetValue(id, out var next);
                    rows.Add(new CheckoutRowDelta(previous, next));
                }
                Rows = rows.ToArray();
            }

            internal TypedMemberInstallationWrite CreateWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt receipt,
                string operationId, long acceptedTick, bool predecessor = false)
                => new TypedMemberInstallationWrite(binding, receipt, CarId, Placement, Binding, Rows, operationId,
                    acceptedTick, Purchase, predecessor ? null : ownerFacts);

            bool MatchesGarage(PlayerProfile owner, int? expectedCash = null)
                => ownerFacts.Matches(owner, storedEngine ? owner.engines.Find(engine => engine.instanceId == ownerId) : null,
                    expectedCash);

            bool TryCaptureTarget(PlayerProfile owner, out TypedStateRecord placement, out TypedStateRecord binding)
            {
                placement = null;
                binding = null;
                List<SlotBinding> slots;
                string bindingOwner;
                if (storedEngine)
                {
                    var engine = owner.engines.Find(item => item.instanceId == ownerId);
                    if (engine?.slots == null || !string.IsNullOrEmpty(engine.parentVehicleId)) return false;
                    slots = engine.slots;
                    bindingOwner = engine.instanceId;
                    placement = TypedOwnerPlacementRecords.CaptureEnginePlacement(engine);
                }
                else
                {
                    var car = owner.cars.Find(item => item.instanceId == CarId);
                    // A mounted engine's bindings are on the car. The pack's hardware
                    // stays owned by the engine assembly when the car holds that engine.
                    if (car?.installed?.slots == null || ownerId != car.instanceId && ownerId != car.engineAssemblyId)
                        return false;
                    slots = car.installed.slots;
                    bindingOwner = car.instanceId;
                    placement = TypedOwnerPlacementRecords.CaptureCarLink(car);
                }
                int order = slots.FindIndex(slot => slot?.partInstanceId == partId);
                if (order < 0) return false;
                binding = TypedOwnerPlacementRecords.CaptureBinding(bindingOwner, slots[order], order);
                return true;
            }

            internal override bool MatchesLive(PlayerProfile owner)
            {
                if (!move.MatchesTopology(owner) || !MatchesGarage(owner) ||
                    !TryCaptureTarget(owner, out var placement, out var binding) ||
                    !Same(Placement, placement) || !Same(Binding, binding) ||
                    !Same(beforeHardware, TypedPartRecord.CaptureHardware(move.LivePart, partOrder)) ||
                    !Same(beforeCondition, TypedPartRecord.CaptureCondition(partId, move.LivePart.condition)) ||
                    !SameMembers(beforeFittedMembers, TypedPartRecord.CaptureMembers(move.LivePart)))
                    return false;
                foreach (var entry in beforeLoose)
                {
                    if (!Same(entry.Wrapper, TypedPartInventoryRecords.CaptureLoose(entry.Unit, entry.Order)) ||
                        !Same(entry.Member, TypedPartMemberRecord.Capture(entry.Unit.element, null, null)))
                        return false;
                }
                return true;
            }

            internal override bool MatchesRecovered(PlayerProfile owner, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt)
            {
                if (!operation.VerifyRecoveredMemberInstallation(receipt)) return false;
                if (receipt.CommitId != operation.Outcome.NextOwner.CommitId) return true;
                if (!MatchesGarage(owner, Purchase?.CashAfter) || !TryCaptureTarget(owner, out var placement, out var binding) ||
                    !Same(Placement, placement) || !Same(Binding, binding) ||
                    partOrder >= owner.parts.Count || owner.parts[partOrder].instanceId != partId ||
                    !move.MatchesRecoveredPurchase(owner))
                    return false;
                var recovered = owner.parts[partOrder];
                if (!Same(TypedPartRecord.CaptureHardware(afterPart, partOrder), TypedPartRecord.CaptureHardware(recovered, partOrder)) ||
                    !Same(TypedPartRecord.CaptureCondition(partId, afterPart.condition), TypedPartRecord.CaptureCondition(partId, recovered.condition)))
                    return false;
                if (!SameMembers(TypedPartRecord.CaptureMembers(afterPart), TypedPartRecord.CaptureMembers(recovered)) ||
                    owner.looseEngineElements.Any(unit => consumedIds.Contains(unit.element.id)))
                    return false;
                int firstReturned = owner.looseEngineElements.Count - returned.Length;
                if (firstReturned < 0) return false;
                for (int order = 0; order < returned.Length; order++)
                {
                    var expected = returned[order];
                    var actual = owner.looseEngineElements[firstReturned + order];
                    if (!Same(TypedPartInventoryRecords.CaptureLoose(expected, order), TypedPartInventoryRecords.CaptureLoose(actual, order)) ||
                        !Same(TypedPartMemberRecord.Capture(expected.element, null, null), TypedPartMemberRecord.Capture(actual.element, null, null)))
                        return false;
                }
                return true;
            }

            static bool SameMembers(TypedStateRecord[] expected, TypedStateRecord[] actual)
            {
                if (expected.Length != actual.Length) return false;
                for (int order = 0; order < expected.Length; order++)
                    if (!Same(expected[order], actual[order])) return false;
                return true;
            }

            internal bool ConflictsWithCart(PlayerProfile owner, IReadOnlyList<PartCartLine> cart, string cartCarId)
            {
                foreach (var row in cart)
                {
                    if (row == null || row.assetId == partId || consumedIds.Contains(row.assetId) ||
                        replacedMemberIds.Contains(row.assetId) || row.positions?.Any(replacedMemberIds.Contains) == true)
                        return true;
                    bool fitting = !storedEngine && (row.install && cartCarId == CarId ||
                        row.action == CartAction.Move && row.destination == InventoryKind.Car && row.destinationId == CarId);
                    if (fitting && owner.catalog.Find(row.definitionId)?.category == category &&
                        (row.positions == null || row.positions.Count == 0 || row.positions.Any(replacedPositions.Contains)))
                        return true;
                }
                return false;
            }

            internal override void Apply() => move.Apply();
        }
    }
}
