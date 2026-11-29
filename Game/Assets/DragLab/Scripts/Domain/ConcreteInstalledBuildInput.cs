using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    // Detached facts for one concrete installed build. Catalog is deliberately supplied
    // per evaluation and is never retained by this value.
    internal sealed class ConcreteInstalledBuildInput
    {
        const string MissingEngineResolve="No engine attached. Attach a stored engine in Assemblies.";
        const string RebuildResolve="Engine is reserved at the rebuild shop. Collect it after the quoted time.";
        const string GarageJobResolve="Car and installed components are reserved by a garage job. Claim or cancel to release.";
        const string MissingEngineInspection="No engine attached: stored engines retain their own hardware and liquids.";

        readonly string carId,vehicleId,engineAssemblyId,garageJobId;
        readonly bool rebuildReserved,hasFuel;
        readonly double fuelLitres;
        readonly Tune tune;
        readonly Dictionary<PartCategory,string> definitions;
        readonly InstalledBuildComponent[] components;
        readonly FluidState fluids;

        internal int BindingCount=>components.Length;
        internal int ResolvedPartCount=>components.Count(component=>component.Part!=null);
        internal int MissingBindingCount=>components.Length-ResolvedPartCount;

        ConcreteInstalledBuildInput(string carId,string vehicleId,string engineAssemblyId,string garageJobId,
            bool rebuildReserved,Tune tune,Dictionary<PartCategory,string> definitions,
            InstalledBuildComponent[] components,bool hasFuel,double fuelLitres,FluidState fluids)
        {
            this.carId=carId;this.vehicleId=vehicleId;this.engineAssemblyId=engineAssemblyId;this.garageJobId=garageJobId;
            this.rebuildReserved=rebuildReserved;this.tune=tune;this.definitions=definitions;this.components=components;
            this.hasFuel=hasFuel;this.fuelLitres=fuelLitres;this.fluids=fluids;
        }

        internal static ConcreteInstalledBuildInput Capture(PlayerProfile profile,OwnedCar car)
        {
            using var installed=InstalledPartLookup.Capture(profile.parts,car.installed.slots);
            return Capture(car,installed);
        }

        internal static ConcreteInstalledBuildInput Capture(OwnedCar car,InstalledPartLookup installed)
        {
            var definitions=installed.CopyDefinitions();
            var components=new InstalledBuildComponent[installed.Count];
            for(int i=0;i<installed.Count;i++)
            {
                var entry=installed.EntryAt(i);
                string bindingId=car.installed.slots[i].partInstanceId;
                components[i]=new InstalledBuildComponent(entry.Slot,entry.Part?.Copy(),bindingId);
            }
            return new ConcreteInstalledBuildInput(car.instanceId,car.vehicleId,car.engineAssemblyId,car.garageJobId,
                car.engineRebuild!=null,car.tune?.Copy(),definitions,components,car.fuel!=null,
                car.fuel==null?0:car.fuel.litres,car.fluids?.Copy());
        }

        internal static ConcreteInstalledBuildInput FromTransitionFacts(string carId,string vehicleId,string engineAssemblyId,
            string garageJobId,bool rebuildReserved,Tune tune,IDictionary<PartCategory,string> definitions,
            IEnumerable<InstalledBuildComponent> components,FuelState fuel,FluidState fluids)
        {
            var ownedComponents=(components??Enumerable.Empty<InstalledBuildComponent>())
                .Select(component=>new InstalledBuildComponent(component.Slot,component.Part?.Copy(),component.BindingId)).ToArray();
            return new ConcreteInstalledBuildInput(carId,vehicleId,engineAssemblyId,garageJobId,rebuildReserved,tune?.Copy(),
                new Dictionary<PartCategory,string>(definitions),ownedComponents,fuel!=null,fuel==null?0:fuel.litres,fluids?.Copy());
        }

        internal BuildResolution Resolve(MechanicalCatalog catalog)
        {
            return InstalledBuildResolution.Resolve(catalog,vehicleId,new Dictionary<PartCategory,string>(definitions),tune?.Copy(),
                components, !string.IsNullOrEmpty(engineAssemblyId),rebuildReserved,!string.IsNullOrEmpty(garageJobId),
                MissingEngineResolve,RebuildResolve,GarageJobResolve,false);
        }

        internal BuildResolution Resolve(ICartCatalogRead catalog)
        {
            return InstalledBuildResolution.Resolve(catalog, vehicleId,
                new Dictionary<PartCategory,string>(definitions), tune?.Copy(), components,
                !string.IsNullOrEmpty(engineAssemblyId), rebuildReserved,
                !string.IsNullOrEmpty(garageJobId), MissingEngineResolve, RebuildResolve,
                GarageJobResolve, false);
        }

        internal InspectionBuild Inspection(MechanicalCatalog catalog)
        {
            var ownedComponents=components.Where(component=>component.Part!=null)
                .Select(component=>new InstalledBuildComponent(component.Part.slot,component.Part.Copy())).ToArray();
            var result=InstalledBuildResolution.Resolve(catalog,vehicleId,new Dictionary<PartCategory,string>(definitions),tune?.Copy(),
                ownedComponents,!string.IsNullOrEmpty(engineAssemblyId),false,false,
                MissingEngineInspection,null,null,true);
            if(fluids==null)throw new InvalidOperationException("Inspection requires captured fluid state.");
            if(!hasFuel)throw new InvalidOperationException("Inspection requires captured fuel state.");
            var startingFluids=fluids.Copy();
            var startingFuel=new FuelState{litres=fuelLitres};
            return new InspectionBuild
            {
                build=result,
                components=ownedComponents.Select(component=>component.Part).ToList(),
                startingFluids=startingFluids,
                startingFuel=startingFuel
            };
        }

        internal InspectionBuild Inspection(ICartCatalogRead catalog, bool healthy = false)
        {
            var ownedComponents=components.Where(component=>component.Part!=null)
                .Select(component=>new InstalledBuildComponent(component.Part.slot,component.Part.Copy())).ToArray();
            if(healthy) InspectionBuild.ResetHealthOnDetachedComponents(ownedComponents.Select(component=>component.Part));
            return ResolveInspection(catalog, new Dictionary<PartCategory,string>(definitions), ownedComponents);
        }

        internal Dictionary<PartCategory,string> CopyDefinitions() => new Dictionary<PartCategory,string>(definitions);
        internal Tune CopyTune() => tune?.Copy();

        internal bool SameInspectionInputs(ConcreteInstalledBuildInput other)
        {
            if (other == null || carId != other.carId || vehicleId != other.vehicleId ||
                engineAssemblyId != other.engineAssemblyId || garageJobId != other.garageJobId ||
                rebuildReserved != other.rebuildReserved || hasFuel != other.hasFuel ||
                BitConverter.DoubleToInt64Bits(fuelLitres) != BitConverter.DoubleToInt64Bits(other.fuelLitres) ||
                !ReservedBuildValues.SameFluidValues(fluids, other.fluids) ||
                !ReservedBuildValues.SameTuneValues(tune, other.tune) ||
                !definitions.SequenceEqual(other.definitions) || components.Length != other.components.Length)
                return false;
            for (int i = 0; i < components.Length; i++)
            {
                var a = components[i];
                var b = other.components[i];
                if (a.Slot != b.Slot || a.BindingId != b.BindingId || !ReservedBuildValues.SamePartValues(a.Part, b.Part))
                    return false;
            }
            return true;
        }

        internal PartInstance CopyFittedPart(string slot, string definitionId = null)
        {
            var match = components.FirstOrDefault(component => component.Part != null
                && (slot != null ? component.Slot == slot : component.Part.definitionId == definitionId));
            return match.Part?.Copy();
        }

        internal InspectionBuild InspectReplacement(ICartCatalogRead catalog, PartDefinition definition,
            PartInstance replacement, bool replaceMember)
        {
            string slot = definition.category.ToString();
            var map = CopyDefinitions();
            var parts = new List<InstalledBuildComponent>(components.Length + 1);
            foreach (var component in components)
            {
                if (component.Part == null) continue;
                if (component.Part.slot == slot)
                {
                    if (replaceMember && component.Part.instanceId == replacement.instanceId)
                        parts.Add(new InstalledBuildComponent(slot, replacement));
                }
                else parts.Add(new InstalledBuildComponent(component.Part.slot, component.Part.Copy()));
            }
            if (!replaceMember)
            {
                map[definition.category] = definition.id;
                var part = replacement?.Copy() ?? new PartInstance
                {
                    instanceId = "preview/" + definition.id,
                    definitionId = definition.id
                };
                part.slot = slot;
                parts.Add(new InstalledBuildComponent(slot, part));
            }
            return ResolveInspection(catalog, map, parts);
        }

        InspectionBuild ResolveInspection(ICartCatalogRead catalog, IDictionary<PartCategory,string> map,
            IReadOnlyList<InstalledBuildComponent> ownedComponents)
        {
            var result=InstalledBuildResolution.Resolve(catalog,vehicleId,map,tune?.Copy(),
                ownedComponents,!string.IsNullOrEmpty(engineAssemblyId),false,false,
                MissingEngineInspection,null,null,true);
            if(fluids==null)throw new InvalidOperationException("Inspection requires captured fluid state.");
            if(!hasFuel)throw new InvalidOperationException("Inspection requires captured fuel state.");
            var startingFluids=fluids.Copy();
            var startingFuel=new FuelState{litres=fuelLitres};
            return new InspectionBuild
            {
                build=result,
                components=ownedComponents.Select(component=>component.Part).ToList(),
                startingFluids=startingFluids,
                startingFuel=startingFuel
            };
        }
    }
}
