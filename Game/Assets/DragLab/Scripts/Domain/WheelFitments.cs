using System;
using System.Collections.Generic;
using System.Linq;
namespace DragLab.Domain.Mechanics
{
    // Wheel members reuse the inventory's unit identity/condition records, not engine combustion behavior.
    public static class WheelFitments
    {
        public static string DefinitionId(PartInstance pack,int corner)=>string.IsNullOrEmpty(pack.condition.elements[corner].definitionId)?pack.definitionId:pack.condition.elements[corner].definitionId;
        public static bool HasOverrides(PartInstance pack)=>pack!=null&&pack.condition.elements.Length==4&&pack.condition.elements.All(e=>e.role=="wheel")&&Enumerable.Range(0,4).Any(i=>DefinitionId(pack,i)!=pack.definitionId);
        public static void Ensure(PartInstance pack)
        {
            if(pack.condition.elements!=null&&pack.condition.elements.Length>0)return;
            pack.condition.elements=Enumerable.Range(0,4).Select(i=>new WheelElement{id=pack.instanceId+"/wheel/"+i,role="wheel",cylinder=i,valve=-1,health=pack.condition.failed?0:pack.condition.health}).ToArray();
        }
        public static void Capture(VehicleSpec spec,IEnumerable<PartInstance> parts,MechanicalCatalog catalog)
        {
            spec.cornerWheelDefinitions=new PartDefinition[0];var pack=parts.FirstOrDefault(p=>p.slot=="Wheels");if(pack==null)return;
            spec.cornerWheelDefinitions=Enumerable.Range(0,4).Select(i=>{
                var d=catalog.Find(pack.condition.elements.Length==4?DefinitionId(pack,i):pack.definitionId);if(d==null||d.category!=PartCategory.Wheels||!catalog.Fits(spec,d))throw new InvalidOperationException("Invalid wheel specification at corner "+(i+1));return d.Copy();
            }).ToArray();
        }
        internal static void Capture(VehicleSpec spec,IEnumerable<PartInstance> parts,ICartCatalogRead catalog)
        {
            spec.cornerWheelDefinitions=new PartDefinition[0];var pack=parts.FirstOrDefault(p=>p.slot=="Wheels");if(pack==null)return;
            spec.cornerWheelDefinitions=Enumerable.Range(0,4).Select(i=>{
                var d=catalog.FindDefinition(pack.condition.elements.Length==4?DefinitionId(pack,i):pack.definitionId);if(d==null||d.category!=PartCategory.Wheels||!catalog.Fits(spec,d))throw new InvalidOperationException("Invalid wheel specification at corner "+(i+1));return d.Copy();
            }).ToArray();
        }
        public static void Install(PlayerProfile p,OwnedCar car,LooseEngineElement unit,string position)
        {
            if(!EngineElements.MatchesCategory(PartCategory.Wheels,unit.element))throw new InvalidOperationException("Choose a physical wheel member, not another component type.");
            if(!InventoryUnits.Positions(p,car,unit.definitionId,"wheel").Contains(position))throw new InvalidOperationException("Choose a valid wheel position.");
            var slot=car.installed.slots.Find(s=>s.slot=="Wheels");var pack=p.parts.Find(i=>i.instanceId==slot.partInstanceId);Ensure(pack);int corner=int.Parse(position.Substring(6));
            var old=pack.condition.elements[corner];string oldDefinition=DefinitionId(pack,corner);
            p.looseEngineElements.Add(new LooseEngineElement{definitionId=oldDefinition,unitPrice=InventoryPricing.NewUnit(p.catalog.Find(oldDefinition),4),element=old.Copy()});
            var next=unit.element.Copy();next.role="wheel";next.definitionId=unit.definitionId;next.cylinder=corner;next.valve=-1;pack.condition.elements[corner]=next;p.looseEngineElements.Remove(unit);
            RefreshReplacement(pack, InventoryUnits.PositionLabel(p,car,unit.definitionId,position));
        }
        internal static void Install(ICartApplyState state,PartMoveCarState car,LooseEngineElement unit,CartApplyIdentityRef unitIdentity,string position,int rowIndex,int quantityOrdinal,PartMoveMemberPolicy memberPolicy)
        {
            if(!EngineElements.MatchesCategory(PartCategory.Wheels,unit.element))throw new InvalidOperationException("Choose a physical wheel member, not another component type.");
            if(!InventoryUnits.Positions(state,car,unit.definitionId,"wheel").Contains(position))throw new InvalidOperationException("Choose a valid wheel position.");
            var binding=car.Bindings.FirstOrDefault(s=>s.slot=="Wheels");
            var pack=state.FindPart(state.IdentityFromOwnedField(binding.partInstanceId));
            if(pack!=null&&memberPolicy==PartMoveMemberPolicy.ProjectionRequireExisting&&!state.IsCandidateCreated(pack)&&(pack.condition.elements==null||pack.condition.elements.Length==0))
                throw new CartApplyMalformedSourceException("parts["+pack.instanceId+"].condition.elements");
            Ensure(pack);
            int corner=int.Parse(position.Substring(6));
            var old=pack.condition.elements[corner];string oldDefinition=DefinitionId(pack,corner);
            state.AppendUnit(new LooseEngineElement{definitionId=oldDefinition,unitPrice=InventoryPricing.NewUnit(state.Catalog.FindDefinition(oldDefinition),4),element=old.Copy()});
            CartApplyWorkingSet.RecordPayableDisplacement(state, old.id);
            pack=state.EditPart(pack);
            var next=unit.element.Copy();next.role="wheel";next.definitionId=unit.definitionId;next.cylinder=corner;next.valve=-1;pack.condition.elements[corner]=next;
            state.RemoveUnit(unit);
            RefreshReplacement(pack, InventoryUnits.PositionLabel(state,car,unit.definitionId,position));
        }

        internal static void RefreshReplacement(PartInstance pack, string label)
        {
            pack.condition.health = pack.condition.elements.Min(member => member.health);
            pack.condition.failed = pack.condition.elements.All(member => member.Failed);
            pack.condition.failureReason = pack.condition.failed ? "Wheels unavailable" : "";
            pack.condition.serviceCount++;
            pack.condition.lastService = "Individual wheel replaced / " + label;
        }
    }
}
