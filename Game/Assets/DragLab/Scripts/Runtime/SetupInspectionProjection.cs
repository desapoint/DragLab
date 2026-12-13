using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    // Builds the same projected fitted order as the old full-profile preview copy, but
    // owns only the selected car's fitted records, chosen setup records and chosen units.
    internal static class SetupInspectionProjection
    {
        internal static InspectionBuild Capture(PlayerProfile source, OwnedCar car,
            SavedVehicleSetup setup, SetupPlan plan)
        {
            var projectedCar = CopyCarForInspection(car);
            projectedCar.installed.slots.Clear();
            var projected = new PlayerProfile
            {
                catalog = source.catalog,
                selectedOwnedVehicleId = car.instanceId,
                cars = new List<OwnedCar> { projectedCar },
                parts = new List<PartInstance>(),
                looseEngineElements = new List<LooseEngineElement>()
            };

            var requestedPartIds = new List<string>();
            foreach (var binding in car.installed.slots)
                if (binding != null && !string.IsNullOrWhiteSpace(binding.partInstanceId) &&
                    !SavedSetups.InScope(setup.scope, AssemblyOperations.Parse(binding.slot)))
                    requestedPartIds.Add(binding.partInstanceId);
            foreach (var line in plan.lines)
                if (!line.purchase && !string.IsNullOrWhiteSpace(line.itemId)) requestedPartIds.Add(line.itemId);
            var distinctPartIds = requestedPartIds.Distinct(StringComparer.Ordinal).ToArray();
            using (var partIndex = OwnedPartIdentityIndex.BuildRequested(source.parts, distinctPartIds))
            {

                // Preserve unaffected bindings in their original order, then append setup
                // bindings in plan order, matching the former projected profile mutation.
                foreach (var binding in car.installed.slots)
                {
                    if (SavedSetups.InScope(setup.scope, AssemblyOperations.Parse(binding.slot))) continue;
                    projectedCar.installed.slots.Add(new SlotBinding
                    {
                        slot = binding.slot,
                        partInstanceId = binding.partInstanceId
                    });
                    var part = FindPart(source.parts, partIndex, binding.partInstanceId);
                    if (part != null) projected.parts.Add(part.Copy());
                }

                foreach (var line in plan.lines)
                {
                    PartInstance item;
                    if (line.purchase)
                    {
                        var definition = source.catalog.Find(line.definitionId);
                        item = new PartInstance
                        {
                            instanceId = "preview/setup/" + line.category,
                            definitionId = line.definitionId,
                            slot = line.category.ToString(),
                            ownerId = projectedCar.instanceId,
                            location = PartLocation.Vehicle
                        };
                        EngineElements.Ensure(plan.resolution.spec, definition, item);
                        if (line.category == PartCategory.Tires) TireDynamics.Ensure(item.condition);
                    }
                    else
                    {
                        var owned = FindPart(source.parts, partIndex, line.itemId);
                        if (owned == null) throw new InvalidOperationException("Owned setup component is unavailable.");
                        item = owned.Copy();
                    }

                    item.slot = line.category.ToString();
                    item.ownerId = projectedCar.instanceId;
                    item.location = PartLocation.Vehicle;
                    projected.parts.Add(item);
                    projectedCar.installed.slots.Add(new SlotBinding
                    {
                        slot = line.category.ToString(),
                        partInstanceId = item.instanceId
                    });
                }
            }

            foreach (var line in plan.tires)
            {
                if (line.purchase) continue; // Preview acquisition uses synthetic IDs in the shared apply primitive.
                var unit = source.looseEngineElements.Find(candidate => candidate.element != null && candidate.element.id == line.itemId);
                if (unit == null) throw new InvalidOperationException("Owned setup fitment is unavailable.");
                projected.looseEngineElements.Add(CopyUnit(unit));
            }

            // Carry only the boolean fences consumed by the existing fitment primitive.
            // Preview remains a projection; neither the source profile nor its assets move.
            if (source.runCheckpoints.Any(run => !run.settled))
                projected.runCheckpoints.Add(new RunCheckpoint { settled = false });
            SavedTireFitments.Apply(projected, projectedCar, plan, true);
            return InspectionBuild.Capture(projected, projectedCar, plan.tune);
        }

        static PartInstance FindPart(IList<PartInstance> parts, OwnedPartIdentityIndex index, string id)
        {
            return index.TryGetPosition(id, out int position) ? parts[position] : null;
        }

        static OwnedCar CopyCarForInspection(OwnedCar source)
        {
            return new OwnedCar
            {
                instanceId = source.instanceId,
                chassisId = source.chassisId,
                engineAssemblyId = source.engineAssemblyId,
                garageJobId = source.garageJobId,
                installed = new InstalledBuild
                {
                    instanceId = source.installed.instanceId,
                    vehicleDefinitionId = source.installed.vehicleDefinitionId,
                    slots = new List<SlotBinding>()
                },
                fuel = source.fuel.Copy(),
                fluids = source.fluids.Copy(),
                engineRebuild = source.engineRebuild == null ? null : new EngineRebuildJob { active = source.engineRebuild.active },
                vehicleId = source.vehicleId,
                tune = source.tune.Copy()
            };
        }

        static LooseEngineElement CopyUnit(LooseEngineElement source)
        {
            return new LooseEngineElement
            {
                definitionId = source.definitionId,
                storageId = source.storageId,
                unitPrice = source.unitPrice,
                tireUnit = source.tireUnit,
                element = source.element?.Copy()
            };
        }
    }
}
