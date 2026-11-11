using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
namespace DragLab.Domain.Mechanics
{
    public enum BlockPreparationMode { Reuse,Manual,OEM }
    public sealed class BlockPartChoice {public string Source,Id;public BlockPartChoice(string source,string id=null){Source=source;Id=id;}}
    public sealed class BlockPreparationPlan
    {
        public List<PartCartLine> Lines=new List<PartCartLine>();
        public Dictionary<PartCategory,BlockPartChoice> Choices=new Dictionary<PartCategory,BlockPartChoice>();
        public CarInspection Current,Proposed,Healthy;
        public int Total;public string Error,Owner;
        public bool Ready=>Error==null&&Proposed!=null;
    }
    public static class BlockPreparation
    {
        public static string Owner(PartCartLine line)=>"block/"+line.action+"/"+(line.assetId??line.definitionId);
        public static bool Installs(PartCartLine line,string carId)=>line.install||line.action==CartAction.Move&&line.destination==InventoryKind.Car&&line.destinationId==carId;
        internal static BlockPartChoice SelectChoice(BlockPreparationMode mode,IDictionary<PartCategory,BlockPartChoice> manual,
            PartCategory category,PartCartLine pending,bool required,string oemId,PartInstance current,
            VehicleSpec spec,IEnumerable<PartInstance> parts,ISet<string> reserved,
            Func<string,PartDefinition> find,Func<VehicleSpec,PartDefinition,bool> fits)
        {
            BlockPartChoice choice=null;
            if(mode==BlockPreparationMode.Manual&&manual!=null)manual.TryGetValue(category,out choice);
            if(choice!=null)return choice;
            if(pending!=null)return new BlockPartChoice("Cart",pending.definitionId);
            if(mode==BlockPreparationMode.OEM&&required)return new BlockPartChoice("New",oemId);
            if(current!=null&&fits(spec,find(current.definitionId)))return new BlockPartChoice("Keep",current.instanceId);
            var owned=parts.Where(item=>item.location==PartLocation.Inventory&&!reserved.Contains(item.instanceId)
                &&!item.condition.failed&&item.condition.health>0&&find(item.definitionId)?.category==category
                &&fits(spec,find(item.definitionId)))
                .OrderByDescending(item=>item.condition.health).ThenBy(item=>item.instanceId,StringComparer.Ordinal).FirstOrDefault();
            return new BlockPartChoice(owned==null?"Missing":"Owned",owned?.instanceId);
        }

        internal static void AppendSupport(List<PartCartLine> rows, PartCategory category, BlockPartChoice choice,
            PartCartLine pending, PartInstance current, List<PartInstance> parts, Func<string, PartDefinition> find,
            string carId, string preparationOwner, ISet<string> reserved)
        {
            switch (choice.Source)
            {
                case "Keep":
                    if (current == null || current.instanceId != choice.Id)
                        throw new InvalidOperationException("Fitted component changed.");
                    break;
                case "Cart":
                    if (pending == null)
                        throw new InvalidOperationException("Supporting cart row no longer exists.");
                    break;
                case "Owned":
                    if (!parts.Any(part => part.instanceId == choice.Id && part.location == PartLocation.Inventory
                        && find(part.definitionId)?.category == category) || reserved.Contains(choice.Id))
                        throw new InvalidOperationException("Owned supporting part is unavailable or already planned.");
                    break;
                case "New":
                    if (find(choice.Id)?.category != category)
                        throw new InvalidOperationException("Supporting offer has the wrong component type.");
                    break;
                case "Missing":
                    break;
                default:
                    throw new InvalidOperationException("Unknown component source.");
            }
            if (pending != null && choice.Source != "Cart")
                throw new InvalidOperationException("Another cart row installs " + PartSemantics.Friendly(category.ToString()) + ". Keep Cart or edit that row first.");

            PartCartLine line;
            switch (choice.Source)
            {
                case "Owned":
                    line = new PartCartLine { action = CartAction.Move, assetId = choice.Id,
                        definitionId = parts.Find(part => part.instanceId == choice.Id)?.definitionId,
                        destination = InventoryKind.Car, destinationId = carId };
                    break;
                case "New":
                    line = new PartCartLine { action = CartAction.NewSet, definitionId = choice.Id, install = true };
                    break;
                case "Missing" when current != null:
                    line = new PartCartLine { action = CartAction.Move, assetId = current.instanceId,
                        definitionId = current.definitionId, destination = InventoryKind.Storage,
                        destinationId = SharedInventory.Garage };
                    break;
                default:
                    return;
            }
            line.preparationOwner = preparationOwner;
            rows.Add(line);
            if (line.assetId != null) reserved.Add(line.assetId);
        }
        public static BlockPreparationPlan Build(PlayerProfile p,string carId,PartCartLine source,IEnumerable<PartCartLine> cart,BlockPreparationMode mode,IDictionary<PartCategory,BlockPartChoice> manual=null,ValuationPolicy policy=null)
        {
            var plan=new BlockPreparationPlan{Owner=Owner(source)};
            try{
                var car=p.cars.Find(c=>c.instanceId==carId)??throw new InvalidOperationException("Car no longer exists.");if(string.IsNullOrEmpty(car.engineAssemblyId))throw new InvalidOperationException("Attach an owned engine before replacing its block.");
                var block=p.catalog.Find(source.definitionId);if(block?.category!=PartCategory.CylinderBlock)throw new InvalidOperationException("Choose a compatible engine block.");
                if(source.quantity<1||source.quantity>99)throw new InvalidOperationException("A block line holds 1–99 cores.");
                plan.Current=NativeInspect(p,car);
                plan.Lines=cart.Where(l=>l.preparationOwner!=plan.Owner&&Owner(l)!=plan.Owner).Select(l=>l.Copy()).ToList();
                var core=source.Copy();core.preparedBlock=true;core.preparationOwner=plan.Owner;if(core.action==CartAction.Move){core.install=false;core.destination=InventoryKind.Car;core.destinationId=carId;}else core.install=true;plan.Lines.Add(core);
                var reference=PartCart.PreviewProfile(p,car,plan.Lines);var target=reference.cars.Find(c=>c.instanceId==carId);var definitions=MechanicsOwnership.Definitions(reference,target);var spec=reference.catalog.Resolve(target.vehicleId,definitions,target.tune).spec;
                var recipe=p.catalog.Recipe(car.vehicleId);var categories=recipe.Keys.Where(c=>(MechanicalCatalog.EngineSlot(c)||c==PartCategory.Controls)&&c!=PartCategory.CylinderBlock&&(definitions.ContainsKey(c)||!PartSemantics.Optional(c,spec,definitions,p.catalog))).ToArray();
                var reserved=plan.Lines.Select(l=>l.assetId).Where(id=>id!=null).ToHashSet();
                foreach(var category in categories){
                    bool required=!PartSemantics.Optional(category,spec,definitions,p.catalog);var pending=plan.Lines.FirstOrDefault(l=>Installs(l,carId)&&p.catalog.Find(l.definitionId)?.category==category);var fitted=car.installed.slots.Find(s=>s.slot==category.ToString());var current=fitted==null?null:p.parts.Find(i=>i.instanceId==fitted.partInstanceId);
                    var choice=SelectChoice(mode,manual,category,pending,required,recipe[category],current,spec,
                        p.parts,reserved,p.catalog.Find,p.catalog.Fits);
                    plan.Choices[category]=choice;
                    AppendSupport(plan.Lines,category,choice,pending,current,p.parts,p.catalog.Find,carId,plan.Owner,reserved);
                }
                plan.Total=PartCart.Total(p,carId,plan.Lines,policy,validateBlocks:false);var preview=PartCart.PreviewProfile(p,car,plan.Lines);var proposed=preview.cars.Find(c=>c.instanceId==carId);plan.Proposed=NativeInspect(preview,proposed);var healthy=InspectionBuild.Capture(preview,proposed,healthy:true);plan.Healthy=CarInspection.CalculatePrepared(healthy,CarInspection.PrepareCar(healthy),false);
                var result=MechanicsOwnership.Resolve(preview,proposed,preview.catalog);if(!result.Drivable)plan.Error="Required components / faults: "+string.Join("; ",result.errors);
            }catch(Exception e){plan.Error=e.Message;}
            return plan;
        }
        static CarInspection NativeInspect(PlayerProfile p,OwnedCar car){var source=InspectionBuild.Capture(p,car);return CarInspection.CalculatePrepared(source,CarInspection.PrepareCar(source),false);}
    }
}
