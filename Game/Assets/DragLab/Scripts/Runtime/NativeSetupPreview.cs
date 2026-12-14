using System;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    internal sealed class NativeSetupQuery
    {
        internal string Search="",Scope="All";
        internal static string ScopeName(SetupScope scope)=>new[]{"Engine + controls","Whole car","Tune only"}[(int)scope];
        internal bool Matches(SavedVehicleSetup setup,MechanicalCatalog catalog)
        {
            if(Scope!="All"&&Scope!=ScopeName(setup.scope))return false;
            string text=setup.name+" "+ScopeName(setup.scope)+" "+catalog.Spec(setup.vehicleDefinitionId).displayName;
            return text.IndexOf(Search.Trim(),StringComparison.OrdinalIgnoreCase)>=0;
        }
    }
    internal sealed class NativeSetupPreview
    {
        internal SetupPlan Plan;
        internal CarInspection Current,Proposed;
        internal string Unavailable;
        internal static NativeSetupPreview Capture(PlayerProfile profile, OwnedCar car, SavedVehicleSetup setup,
            NativePartPreviewCache cache = null, SetupPlan acceptedPlan = null)
        {
            var result=new NativeSetupPreview();
            if(car==null){result.Unavailable="Select a car in Garage to compare.";return result;}
            using var pricing = acceptedPlan == null ? SavedSetups.OpenSetupWorkingSet(profile) : null;
            result.Plan = acceptedPlan ?? SavedSetups.Preview(profile, car.instanceId, setup.id, pricing);
            if(!string.IsNullOrEmpty(car.engineAssemblyId)){
                result.Current = cache == null ? NativePartBrowser.Inspect(InspectionBuild.Capture(profile, car)) :
                    cache.InspectSetupCurrent(profile, car);
            }
            if(result.Plan.resolution==null){result.Unavailable=string.Join("\n",result.Plan.errors);return result;}
            if(result.Current==null){result.Unavailable="Attach an engine to compare this setup.";return result;}
            if(result.Plan.resolution.errors.Count>0){result.Unavailable=string.Join("\n",result.Plan.resolution.errors);return result;}
            result.Proposed=NativePartBrowser.Inspect(SetupInspectionProjection.Capture(profile,car,setup,result.Plan),cache);
            return result;
        }
    }
}
