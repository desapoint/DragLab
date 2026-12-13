using System;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain.Mechanics
{
    [Serializable] public sealed class SetupTireLine {public string definitionId,itemId;public int corner,cost;public bool purchase,wheel;internal SupplyQuote supply;}
    public static class SavedTireFitments
    {
        public static void Plan(PlayerProfile p,OwnedCar car,SetupPart desired,SetupPlanLine packLine,SetupPlan plan)
        {
            using var catalog = CartApplyCatalogReaders.Live(p.catalog);
            Plan(p, catalog, desired, packLine, plan);
        }

        internal static void Plan(PlayerProfile p,ICartCatalogRead catalog,SetupPart desired,SetupPlanLine packLine,SetupPlan plan)
        {
            bool wheel=desired.slot=="Wheels";var desiredIds=wheel?desired.wheelDefinitions:desired.tireDefinitions;
            if(desiredIds==null||desiredIds.Length==0)return;
            var pack=packLine.purchase?null:p.parts.Find(i=>i.instanceId==packLine.itemId);
            var installedTires = wheel ? null : pack?.condition.ReadTires(false);
            for(int corner=0;corner<4;corner++){
                string actual = packLine.definitionId;
                if (pack != null)
                {
                    actual = pack.definitionId;
                    if (wheel && pack.condition.elements.Length == 4) actual = WheelFitments.DefinitionId(pack, corner);
                    if (!wheel && installedTires.Length == 4 && !string.IsNullOrEmpty(installedTires[corner].definitionId))
                        actual = installedTires[corner].definitionId;
                }
                string target=desiredIds[corner];if(actual==target)continue;
                var owned=p.looseEngineElements.Where(u=>u.definitionId==target&&(wheel?!u.tireUnit&&u.element.role=="wheel"&&!u.element.Failed:u.tireUnit&&!u.tire.Failed)&&!plan.tires.Any(t=>t.itemId==u.element.id)).OrderByDescending(u=>wheel?u.element.health:TireDynamics.RemainingHealth(u.tire)).ThenBy(u=>u.element.id,StringComparer.Ordinal).FirstOrDefault();
                var d=catalog.FindDefinition(target);var line=new SetupTireLine{wheel=wheel,corner=corner,definitionId=target,itemId=owned?.element.id,purchase=owned==null,cost=owned==null?InventoryPricing.NewUnit(d,4):0};
                if(line.purchase&&p.reputation<d.reputationRequired)plan.errors.Add(d.name+": requires REP "+d.reputationRequired);
                plan.tires.Add(line);plan.cost=checked(plan.cost+line.cost);
            }
        }
        public static void Apply(PlayerProfile p,OwnedCar car,SetupPlan plan,bool preview=false)
        {
            foreach(var line in plan.tires){
                string id=line.itemId;
                if(line.purchase){
                    if(preview){var element=EngineElements.Create(line.wheel?PartCategory.Wheels:PartCategory.Tires);element.id="preview/setup/"+(line.wheel?"wheel/":"tire/")+line.corner;element.definitionId=line.definitionId;element.role=line.wheel?"wheel":"tire";element.cylinder=-1;element.valve=-1;var unit=new LooseEngineElement{definitionId=line.definitionId,tireUnit=!line.wheel,element=element};p.looseEngineElements.Add(unit);id=element.id;}
                    else id=InventoryUnits.Buy(p,car.instanceId,line.definitionId,line.wheel?"wheel":"tire").element.id;
                }
                InventoryUnits.Install(p,car.instanceId,id,(line.wheel?"wheel:":"tire:")+line.corner);
            }
        }
    }
}
