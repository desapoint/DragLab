using System;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    // Applies one offer to an already-detached inspection target. It does not open a
    // profile, replay a cart, allocate identities, or mutate the offered inventory unit.
    internal static class BrowserUnitInspection
    {
        internal static PartInstance Apply(PartInstance detachedTargetPack, LooseEngineElement offerUnit,
            int positionIndex, string garageJobId, bool rebuildActive, bool hasUnsettledRun,
            ICartCatalogRead catalog, VehicleSpec baseVehicleSpec)
        {
            EngineRebuilds.RequireAvailable(true, garageJobId, rebuildActive);
            if (hasUnsettledRun) throw new InvalidOperationException("Close the active run before changing hardware.");
            if (detachedTargetPack == null || offerUnit == null || offerUnit.element == null || catalog == null || baseVehicleSpec == null)
                throw new ArgumentNullException("A detached target, concrete offer, position index, catalogue and base vehicle spec are required.");
            if (positionIndex < 0) throw new ArgumentOutOfRangeException(nameof(positionIndex));

            var target = detachedTargetPack.Copy();
            var incoming = catalog.FindDefinition(offerUnit.definitionId);
            var current = catalog.FindDefinition(target.definitionId);
            if (incoming == null || current == null || !catalog.Fits(baseVehicleSpec, incoming))
                throw new InvalidOperationException("Individual part does not fit this car.");

            if (incoming.category == PartCategory.Tires)
            {
                if (current.category != PartCategory.Tires || positionIndex > 3 || !offerUnit.tireUnit || offerUnit.tire == null)
                    throw new InvalidOperationException("Choose a compatible stored tire.");
                if (target.condition.elements == null || target.condition.elements.Length != 4
                    || target.condition.elements.Any(member => !(member is TireCondition)))
                    throw new CartApplyMalformedSourceException("parts[" + target.instanceId + "].condition.tires");
                var next = offerUnit.tire.Copy();
                next.id = offerUnit.element.id;
                next.definitionId = incoming.id;
                next.lastContactWorkJ = 0;
                target.condition.elements[positionIndex] = next;
                TireDynamics.SyncSummary(target.condition);
                return target;
            }

            if (incoming.category == PartCategory.Wheels)
            {
                if (current.category != PartCategory.Wheels || positionIndex > 3 || !EngineElements.MatchesCategory(PartCategory.Wheels, offerUnit.element))
                    throw new InvalidOperationException("Choose a physical wheel member, not another component type.");
                if (target.condition.elements == null || target.condition.elements.Length != 4
                    || target.condition.elements.Any(member => !(member is WheelElement)))
                    throw new CartApplyMalformedSourceException("parts[" + target.instanceId + "].condition.elements");
                var next = offerUnit.element.Copy();
                next.role = "wheel";
                next.definitionId = incoming.id;
                next.cylinder = positionIndex;
                next.valve = -1;
                target.condition.elements[positionIndex] = next;
                WheelFitments.RefreshReplacement(target, BrowserPosition.ForCorner(PartCategory.Wheels, positionIndex).Label);
                return target;
            }

            if (incoming.category != current.category)
                throw new InvalidOperationException("Spare needs the same matched specification and role; mixed piston masses/profiles require a complete matched kit.");
            if (positionIndex >= (target.condition.elements == null ? 0 : target.condition.elements.Length))
                throw new InvalidOperationException("Individual component changed; refresh the quote.");
            if (target.condition.failed)
                foreach (var element in target.condition.elements) element.health = 0;
            var oldMember = target.condition.elements[positionIndex];
            var replacement = EngineElementService.MatchedMemberReplacement(current, incoming, oldMember, offerUnit);
            target.condition.elements[positionIndex] = replacement;
            EngineElementService.RefreshAggregate(target.condition);
            target.condition.serviceCount++;
            target.condition.lastService = "Individual " + oldMember.role + " replaced / cylinder " + (oldMember.cylinder + 1);
            return target;
        }

    }
}
