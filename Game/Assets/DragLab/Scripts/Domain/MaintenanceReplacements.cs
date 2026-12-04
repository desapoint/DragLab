using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    public sealed class ReplacementTarget
    {
        public string key, partId, definitionId, position, role;
        internal string MemberId;
        internal ElementFault Fault;
        public bool complete, broken;
        public double condition;
        public int count;
        public PartCategory category;
    }
    public sealed class ReplacementPlan
    {
        public readonly List<ReplacementTarget> targets=new List<ReplacementTarget>();
        public readonly List<PartCartLine> lines=new List<PartCartLine>();
        public int cost, deliveryFee, localUnits, expressUnits;
    }
    public sealed class ReplacementCartPlan
    {
        public List<PartCartLine> lines;
        public int cost,deliveryFee,localUnits,expressUnits;
        public readonly Dictionary<string,SupplyQuote> supply=new Dictionary<string,SupplyQuote>();
        internal CartQueryTotalResult QueryTotal;
    }
    // Selection is read-only. Checkout uses the same matched sets, exact units and stock ledger as Build.
    public static class MaintenanceReplacements
    {
        // Work on copies: a conflict must not partly modify an existing shopping basket.
        public static ReplacementCartPlan AddToCart(PlayerProfile p,string carId,ReplacementPlan plan,IEnumerable<PartCartLine> existing,ValuationPolicy policy=null)
        {
            var rows=MergeRows(plan,existing);
            var result=new ReplacementCartPlan{lines=rows,cost=PartCart.Total(p,carId,rows,policy,includeOwnerReservation:true)};
            var car=p.cars.Find(c=>c.instanceId==carId);var ledger=new PartsMarket.Ledger(p,p.inventory.cart?.carId==carId);
            foreach(var row in rows.Where(l=>l.action==CartAction.NewSet||l.action==CartAction.NewUnits)){
                var d=p.catalog.Find(row.definitionId);int count=InventoryUnits.Count(p,car,d);bool unit=row.action==CartAction.NewUnits;
                var q=ledger.Take(d,unit?1:count,unit?InventoryPricing.NewUnit(d,count):d.price,row.quantity);
                result.deliveryFee=checked(result.deliveryFee+q.fee);result.localUnits+=q.localUnits;result.expressUnits+=q.expressUnits;
                result.supply[row.action+"/"+row.definitionId+"/"+row.role]=q;
            }
            return result;
        }
        // Live native previews use the ordered typed total as their single price and supply authority.
        internal static ReplacementCartPlan PriceCart(List<PartCartLine> rows,CartQueryTotalResult total)
        {
            if(total==null||!total.Success||!total.HasTotal)throw new InvalidOperationException(total?.ErrorMessage??"Cart total is unavailable.");
            var purchases=total.PurchaseRows??Array.Empty<CartQueryPurchaseRow>();
            var result=new ReplacementCartPlan{lines=rows,cost=total.Total,QueryTotal=total};
            foreach(var group in purchases.GroupBy(q=>q.Action+"/"+q.DefinitionId+"/"+q.Role)){
                var quote=new SupplyQuote{cost=group.Sum(q=>q.Cost),fee=group.Sum(q=>q.Fee),localUnits=group.Sum(q=>q.LocalUnits),expressUnits=group.Sum(q=>q.ExpressUnits)};
                result.supply[group.Key]=quote;result.deliveryFee=checked(result.deliveryFee+quote.fee);result.localUnits=checked(result.localUnits+quote.localUnits);result.expressUnits=checked(result.expressUnits+quote.expressUnits);
            }
            return result;
        }
        internal static List<PartCartLine> MergeRows(ReplacementPlan plan,IEnumerable<PartCartLine> existing)
        {
            var rows=existing.Select(l=>l.Copy()).ToList();
            foreach(var replacement in plan.lines){
                if(replacement.action==CartAction.NewUnits&&rows.Any(l=>l.install&&l.action==CartAction.NewSet&&l.definitionId==replacement.definitionId))continue;
                if(replacement.action==CartAction.NewSet)foreach(var covered in rows.Where(l=>l.install&&l.action==CartAction.NewUnits&&l.definitionId==replacement.definitionId).ToArray()){
                    if(!string.IsNullOrEmpty(covered.preparationOwner))throw new InvalidOperationException("This replacement conflicts with a prepared engine. Review the cart first.");
                    covered.quantity-=covered.positions.Count;covered.positions.Clear();covered.install=false;if(covered.quantity==0)rows.Remove(covered);
                }
                var line=rows.Find(l=>l.action==replacement.action&&l.definitionId==replacement.definitionId&&(l.role??"")==(replacement.role??""));
                if(line==null){rows.Add(replacement.Copy());continue;}
                if(!string.IsNullOrEmpty(line.preparationOwner))throw new InvalidOperationException("This replacement conflicts with a prepared engine. Review the cart first.");
                if(replacement.action==CartAction.NewUnits){line.positions=(line.install?line.positions:Enumerable.Empty<string>()).Union(replacement.positions).ToList();line.quantity=Math.Max(line.quantity,line.positions.Count);}
                line.install=true;
            }
            return rows;
        }
        static bool Broken(ComponentCondition c)=>c.failed||c.health<=0;
        static bool Select(bool broken,float health,bool brokenOnly,double threshold,double consumedLife=0)
        {
            if(broken)return true;
            if(brokenOnly)return false;
            double cutoff=threshold/100;
            if(health<(float)cutoff)return true;
            // Subtract before converting back to double so an exact decimal limit stays exact.
            return consumedLife>0&&consumedLife>(double)((100m-(decimal)threshold)/100m);
        }
        public static ReplacementTarget[] Candidates(PlayerProfile p,string carId,bool brokenOnly,double belowPercent=15)
        {
            if(double.IsNaN(belowPercent)||double.IsInfinity(belowPercent)||belowPercent<0||belowPercent>100)throw new InvalidOperationException("Condition must be 0–100%.");
            var car=p.cars.Find(c=>c.instanceId==carId)??throw new InvalidOperationException("Car no longer exists.");
            var result=new List<ReplacementTarget>();
            foreach(var binding in car.installed.slots.OrderBy(s=>s.slot,StringComparer.Ordinal)){
                var part=p.parts.Find(i=>i.instanceId==binding.partInstanceId);if(part==null)continue;
                result.AddRange(Targets(part,p.catalog.Find(part.definitionId),brokenOnly,belowPercent));
            }
            return result.ToArray();
        }

        internal static bool HasBrokenCandidates(IEnumerable<(PartInstance Part,PartDefinition Definition)> installed)
            => installed.Any(item=>Targets(item.Part,item.Definition,true,15).Any());

        static IEnumerable<ReplacementTarget> Targets(PartInstance part,PartDefinition d,bool brokenOnly,double belowPercent)
        {
            var c=part.condition;bool isTire=d.category==PartCategory.Tires;bool broken=!isTire&&Broken(c);int members=isTire?c.tires.Length:c.elements.Length;
            bool everyMemberFailed=c.tires.Length==4?c.tires.All(t=>t.failed||t.health<=0||t.consumedLife>=1):c.elements.Length>0&&c.elements.All(e=>e.Failed);
            // An independent set-level failure cannot be repaired by replacing one healthy member.
            if(members==0||broken&&!everyMemberFailed){
                if(Select(broken,c.health,brokenOnly,belowPercent)&&(broken||PartSemantics.Wears(d.category)))yield return new ReplacementTarget{key=part.instanceId,partId=part.instanceId,definitionId=d.id,complete=true,condition=c.health,broken=broken,category=d.category,count=Math.Max(members,d.category==PartCategory.Brakes?4:1)};
                yield break;
            }
            for(int n=0;n<members;n++){
                bool tire=d.category==PartCategory.Tires;var e=tire?null:c.elements[n];var t=tire?c.tires[n]:null;
                double health=tire?Math.Min(t.health,Math.Max(0,1-t.consumedLife)):e.health;
                bool failed=tire?t.failed||health<=0:e.Failed||e.fault!=ElementFault.None;
                if(!Select(failed,tire?t.health:e.health,brokenOnly,belowPercent,t?.consumedLife??0))continue;
                string def=tire?TireFitments.DefinitionId(part,n):d.category==PartCategory.Wheels?WheelFitments.DefinitionId(part,n):d.id;
                string position=tire?"tire:"+n:d.category==PartCategory.Wheels?"wheel:"+n:e.id;
                yield return new ReplacementTarget{key=part.instanceId+"/"+position,partId=part.instanceId,definitionId=def,position=position,role=tire?"tire":e.role,condition=health,broken=failed,category=d.category,count=1,MemberId=tire?t.id:e.id,Fault=tire?t.fault:e.fault};
            }
        }
        public static ReplacementPlan Preview(PlayerProfile p,string carId,bool brokenOnly,double belowPercent=15,IEnumerable<string> selected=null)
        {
            var plan=PrepareSelection(p,carId,brokenOnly,belowPercent,selected,out _);
            var car=p.cars.Find(c=>c.instanceId==carId);
            var supply=new PartsMarket.Ledger(p);
            foreach(var line in plan.lines){var d=p.catalog.Find(line.definitionId);RequireOffer(p,d);int count=PartsMarket.Count(p,car,d);bool unit=line.action==CartAction.NewUnits;var q=supply.Take(d,unit?1:count,unit?InventoryPricing.NewUnit(d,count):d.price,line.quantity);plan.cost=checked(plan.cost+q.cost);plan.deliveryFee=checked(plan.deliveryFee+q.fee);plan.localUnits+=q.localUnits;plan.expressUnits+=q.expressUnits;}
            return plan;
        }

        internal static void RequireOffer(PlayerProfile profile,PartDefinition definition)
        {
            if(profile.reputation<definition.reputationRequired)
                throw new InvalidOperationException(definition.name+" requires REP "+definition.reputationRequired+". Deselect it to replace other parts.");
        }

        internal static ReplacementPlan PrepareSelection(PlayerProfile p,string carId,bool brokenOnly,double belowPercent,
            IEnumerable<string> selected,out ReplacementTarget[] candidates)
        {
            var car=p.cars.Find(c=>c.instanceId==carId)??throw new InvalidOperationException("Car no longer exists.");
            EngineRebuilds.RequireAvailable(car);if(p.runCheckpoints.Any(r=>!r.settled))throw new InvalidOperationException("Close the active run first.");
            candidates=Candidates(p,carId,brokenOnly,belowPercent);
            var candidateKeys=candidates.Select(t=>t.key).ToHashSet(StringComparer.Ordinal);
            var keys=selected==null?candidateKeys:new HashSet<string>(selected,StringComparer.Ordinal);
            if(!keys.IsSubsetOf(candidateKeys))throw new InvalidOperationException("Replacement targets changed; reopen maintenance.");
            var plan=new ReplacementPlan();plan.targets.AddRange(candidates.Where(t=>keys.Contains(t.key)));
            void AddSet(string id){plan.lines.Add(new PartCartLine{definitionId=id,action=CartAction.NewSet,quantity=1,install=true});}
            void AddUnit(string id,string role,string position){var line=plan.lines.Find(l=>l.action==CartAction.NewUnits&&l.definitionId==id&&l.role==role);if(line==null){line=new PartCartLine{action=CartAction.NewUnits,definitionId=id,role=role,quantity=0,install=true};plan.lines.Add(line);}line.quantity++;line.positions.Add(position);}
            foreach(var group in plan.targets.GroupBy(t=>t.partId)){
                var part=p.parts.Find(i=>i.instanceId==group.Key);var d=p.catalog.Find(part.definitionId);var targets=group.ToArray();
                if(targets[0].complete){
                    if(d.category==PartCategory.Tires&&TireFitments.HasOverrides(part))for(int n=0;n<4;n++)AddUnit(TireFitments.DefinitionId(part,n),"tire","tire:"+n);
                    else if(d.category==PartCategory.Wheels&&WheelFitments.HasOverrides(part))for(int n=0;n<4;n++)AddUnit(WheelFitments.DefinitionId(part,n),"wheel","wheel:"+n);
                    else AddSet(d.id);
                }else if(targets.Length==(d.category==PartCategory.Tires?4:part.condition.elements.Length)&&targets.Select(t=>t.definitionId).Distinct().Count()==1)AddSet(targets[0].definitionId);
                else foreach(var target in targets)AddUnit(target.definitionId,target.role,target.position);
            }
            return plan;
        }
    }
}
