using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using DragLab.Data;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    [Serializable] public sealed class NewPartStock
    {
        public List<string> definitions = new List<string>();
        public int units, initialUnits, deliveryPercent;
        public bool discovered;
    }
    [Serializable] public sealed class EngineOffer
    {
        public string id, model;
        public bool used;
        public int quantity, price;
        public EngineAssemblyInstance engine;
        public List<PartInstance> parts = new List<PartInstance>();
    }
    [Serializable] public sealed class PartsStockState
    {
        public int version, seed, generation, guaranteeAtRefresh;
        public List<NewPartStock> parts = new List<NewPartStock>();
        public List<EngineOffer> engines = new List<EngineOffer>();
        [NonSerialized] internal Dictionary<string,NewPartStock> index;
    }
    public sealed class SupplyQuote
    {
        public int cost, fee, localUnits, expressUnits;
        public string Summary => expressUnits == 0 ? "In stock" : "Express delivery · +" + DisplayUnits.Money(fee);
    }
    // Settlement waits on this completed immutable task handle, never on a worker
    // accessing the live UI profile. A worker may only mutate its private candidate.
    public sealed class MarketWorkerWait
    {
        public readonly Task task;
        public MarketWorkerWait(Task job){task=job;}
    }
    // One persisted market epoch. Previews use a disposable ledger, never replenish live stock.
    public static class PartsMarket
    {
        internal const string InvalidNewStockMessage = "Invalid new-parts stock.";
        public static Action<string,double> Measurement;
        static long Stamp()=>Measurement==null?0:System.Diagnostics.Stopwatch.GetTimestamp();
        static void Measured(string phase,long stamp){if(stamp!=0)Measurement?.Invoke(phase,(System.Diagnostics.Stopwatch.GetTimestamp()-stamp)*1000.0/System.Diagnostics.Stopwatch.Frequency);}
        public static string ProductKey(PartDefinition d) => MarketCatalogLayout.Key(d);
        // Avalanche adjacent save seeds before splitting the product and quantity streams.
        static uint Stream(PartsStockState state,uint salt)
        {
            unchecked{uint value=(uint)state.seed^((uint)(state.generation+1)*2246822519u)^salt;value^=value>>16;value*=0x85ebca6bu;value^=value>>13;value*=0xc2b2ae35u;value^=value>>16;return value==0?1:value;}
        }
        static double Next(ref uint s) { s^=s<<13;s^=s>>17;s^=s<<5;return s/(double)uint.MaxValue; }
        public static int Count(VehicleSpec spec,PartDefinition d) {if(d.category==PartCategory.Ignition&&!CombustionHardware.Diesel(spec)){spec=spec.Copy();spec.combustion.separateSparkPlugs=true;}if(d.category==PartCategory.FuelSystem&&d.fuelDelivery!=FuelDeliveryHardware.Factory){spec=spec.Copy();FuelingHardware.Apply(spec,d);}return Math.Max(d.category==PartCategory.Tires||d.category==PartCategory.Brakes?4:1,EngineElements.Count(spec,d));}
        public static int Count(PlayerProfile p,OwnedCar car,PartDefinition d) {if(d.category==PartCategory.Tires||d.category==PartCategory.Wheels||d.category==PartCategory.Brakes)return 4;if(!EngineElements.Supported(d.category))return 1;if(car!=null&&p.catalog.Fits(p.catalog.Spec(car.vehicleId),d))return InventoryUnits.Count(p,car,d);return Models(p.catalog).Any(m=>p.catalog.Fits(p.catalog.Spec(m),d))?Count(Reference(p,d),d):1;}
        // Read-only topology projection for a single browser rebuild. Checkout still resolves the actual build.
        public static Func<PartDefinition,int> Counter(PlayerProfile p,OwnedCar car)
        {
            var selected=car==null?null:p.catalog.Spec(car.vehicleId);var specs=Models(p.catalog).Select(p.catalog.Spec).ToArray();
            return d=>{if(d.category==PartCategory.Tires||d.category==PartCategory.Wheels||d.category==PartCategory.Brakes)return 4;if(!EngineElements.Supported(d.category))return 1;var spec=selected!=null&&p.catalog.Fits(selected,d)?selected:specs.FirstOrDefault(v=>p.catalog.Fits(v,d));return spec==null?1:Count(spec,d);};
        }
        // Native Shop projection: interface equality is only a candidate prefilter.
        // Selected-spec priority, exact Fits, and the original Count remain authoritative.
        internal static Func<PartDefinition,int> CounterIndexed(PlayerProfile p,OwnedCar car)
        {
            var selected=car==null?null:p.catalog.Spec(car.vehicleId);
            var specs=Models(p.catalog).Select(p.catalog.Spec).ToArray();
            Dictionary<PartCategory,Dictionary<string,VehicleSpec[]>> byInterface;
            try
            {
                var building=new Dictionary<PartCategory,Dictionary<string,List<VehicleSpec>>>();
                var categories=(PartCategory[])Enum.GetValues(typeof(PartCategory));
                foreach(var spec in specs)
                    foreach(PartCategory category in categories)
                    {
                        string fitment=MechanicalCatalog.Interface(spec,category);
                        if(fitment==null)continue;
                        if(!building.TryGetValue(category,out var byFitment))
                        {byFitment=new Dictionary<string,List<VehicleSpec>>(StringComparer.Ordinal);building.Add(category,byFitment);}
                        if(!byFitment.TryGetValue(fitment,out var candidates))
                        {candidates=new List<VehicleSpec>();byFitment.Add(fitment,candidates);}
                        candidates.Add(spec);
                    }
                byInterface=building.ToDictionary(pair=>pair.Key,
                    pair=>pair.Value.ToDictionary(value=>value.Key,value=>value.Value.ToArray(),StringComparer.Ordinal));
            }
            catch(Exception)
            {
                // A malformed or exceptional interface must retain the exact old scan.
                return Counter(p,car);
            }
            Func<PartDefinition,int> exactFallback=null;
            return d=>
            {
                if(d.category==PartCategory.Tires||d.category==PartCategory.Wheels||d.category==PartCategory.Brakes)return 4;
                if(!EngineElements.Supported(d.category))return 1;
                if(selected!=null&&p.catalog.Fits(selected,d))return Count(selected,d);
                if(d.fitment==null||!byInterface.TryGetValue(d.category,out var byFitment)||
                    !byFitment.TryGetValue(d.fitment,out var candidates))
                {
                    if(exactFallback==null)exactFallback=Counter(p,car);
                    return exactFallback(d);
                }
                foreach(var candidate in candidates)
                    if(p.catalog.Fits(candidate,d))return Count(candidate,d);
                return 1;
            };
        }
        public static bool FitsAny(PlayerProfile p,PartDefinition d)=>d!=null&&Models(p.catalog).Any(m=>p.catalog.Fits(p.catalog.Spec(m),d));
        public static VehicleSpec Reference(PlayerProfile p,PartDefinition d) {string model=Models(p.catalog).FirstOrDefault(m=>p.catalog.Fits(p.catalog.Spec(m),d));if(model==null)throw new InvalidOperationException("No supported engine or vehicle accepts this part.");return p.catalog.Resolve(model,p.catalog.Recipe(model),new Tune()).spec;}
        internal static bool FitsAny(ICartApplyState state,PartDefinition d)=>d!=null&&state.Catalog.Models().Any(m=>state.Catalog.FitsModel(m,d));
        internal static VehicleSpec Reference(ICartApplyState state,PartDefinition d)
        {string model=state.Catalog.Models().FirstOrDefault(m=>state.Catalog.FitsModel(m,d));if(model==null)throw new InvalidOperationException("No supported engine or vehicle accepts this part.");return state.Catalog.Resolve(model,state.Catalog.Recipe(model),new Tune()).spec;}
        internal static int Count(ICartApplyState state,PartMoveCarState car,PartDefinition d)
        {if(d.category==PartCategory.Tires||d.category==PartCategory.Wheels||d.category==PartCategory.Brakes)return 4;if(!EngineElements.Supported(d.category))return 1;if(car!=null&&state.Catalog.FitsModel(car.VehicleId,d))return InventoryUnits.Count(state,car,d);return FitsAny(state,d)?Count(Reference(state,d),d):1;}
        static string[] Models(MechanicalCatalog c) => c.parts.Where(d=>d.category==PartCategory.CylinderBlock).Select(d=>d.id.Split('/')[0]).Distinct().OrderBy(s=>s,StringComparer.Ordinal).ToArray();
        public static void Ensure(PlayerProfile p,bool allowMigration=false)
        {
            if(p.inventory.market==null||p.inventory.market.version==0&&p.inventory.market.seed==0&&p.inventory.market.generation==0&&(p.inventory.market.parts==null||p.inventory.market.parts.Count==0)&&(p.inventory.market.engines==null||p.inventory.market.engines.Count==0)){if(!allowMigration)throw new InvalidOperationException("Missing current parts market; recover the save backup.");Generate(p,false);}
            else if(p.inventory.market.seed!=p.vehicleStock.seed||p.inventory.market.generation!=p.vehicleStock.generation)throw new InvalidOperationException("Parts and car market epochs disagree.");
            // Add history metadata only: never reroll stock or recreate owned hardware on load.
            if(p.inventory.market.version==1){foreach(var row in p.inventory.market.parts)row.discovered=row.initialUnits>0||row.units>0;p.inventory.market.version=2;}
        }
        public static void Refresh(PlayerProfile p) { if(p.inventory!=null)Generate(p,true); }
        static void Generate(PlayerProfile p,bool expire){foreach(var unused in GenerateSteps(p,expire,false)){} }
        public static IEnumerable<object> RefreshSteps(PlayerProfile p,bool offloadDelivery=false)=>GenerateSteps(p,true,offloadDelivery);
        // Operates on a bounded, already detached purchase projection. The
        // ordinary live refresh retains its canonical-key path.
        internal static IEnumerable<object> RefreshTypedSteps(PlayerProfile candidate,MechanicalCatalog catalog)
            =>GenerateSteps(candidate,true,false,catalog);
        sealed class InitialGroup
        {
            internal string[] ids;internal int maximum;
        }
        sealed class InitialPlan
        {
            internal List<NewPartStock> rows;internal int newCount;
        }
        static InitialPlan BuildInitialPlan(InitialGroup[] groups,uint selection,uint quantity)
        {
            // Initial rolls and row ordering are the same as the original path.
            // Pure managed data only; does not touch a profile or any Unity API.
            int newCount=Math.Min(groups.Length,24+(int)(Next(ref selection)*21)%21);
            var candidates=Enumerable.Range(0,groups.Length).ToList();
            var chosen=new bool[groups.Length];
            for(int n=0;n<newCount;n++){
                int pick=(int)(Next(ref selection)*candidates.Count)%candidates.Count;
                chosen[candidates[pick]]=true;candidates.RemoveAt(pick);
            }
            var rows=new List<NewPartStock>(groups.Length);
            for(int i=0;i<groups.Length;i++){
                var group=groups[i];
                rows.Add(new NewPartStock{definitions=new List<string>(group.ids),
                    deliveryPercent=5+(int)(Next(ref selection)*6)%6});
            }
            for(int i=0;i<groups.Length;i++)if(chosen[i]){
                double roll=Next(ref quantity);int sets=groups[i].maximum>1?
                    (roll<.5?1:roll<.85?2:3):(roll<.8?1:roll<.97?2:3);
                rows[i].units=rows[i].initialUnits=groups[i].maximum*sets;
            }
            return new InitialPlan{rows=rows,newCount=newCount};
        }
        static IEnumerable<object> GenerateSteps(PlayerProfile p,bool expire,bool offloadDelivery,MechanicalCatalog typedCatalog=null)
        {
            if(typedCatalog!=null)p.catalog=typedCatalog;
            bool typed=typedCatalog!=null;
            if(expire){var retained=p.inventory.dealer.Where(s=>s.Id!=null&&CartReservations.HoldsUsed(p,s.Id)).ToArray();p.inventory.dealer.Clear();p.inventory.dealer.AddRange(retained);}
            var previous=p.inventory.market;
            var state=new PartsStockState{version=2,seed=p.vehicleStock.seed,generation=p.vehicleStock.generation,guaranteeAtRefresh=p.driving.guaranteedFittingParts};p.inventory.market=state;
            uint random=Stream(state,0x91e10da5u),newQuantity=Stream(state,0x27d4eb2fu),usedRandom=Stream(state,0x165667b1u),usedQuantity=Stream(state,0x85ebca6bu),engineRandom=Stream(state,0xc2b2ae35u),engineQuantity=Stream(state,0xd3a2646cu),coverageRandom=Stream(state,0xfd7046c5u),coverageQuantity=Stream(state,0xb55a4f09u);
            long stamp=Stamp();
            Dictionary<string,string> productKeys=null;
            bool reused=!typed&&offloadDelivery&&MarketCatalogLayout.TryReadyProductKeys(p.catalog,out productKeys);
            MarketCatalogLayout.Layout layout=null;
            InitialPlan initial=null;
            if(typed)
            {
                // Capture the remaining shared fitment input before grouping the
                // purchase's private managed catalogue off-thread.
                var detachedDefinitions=p.catalog.parts.ToArray();
                var typedModels=Models(p.catalog);
                var detachedSpecs=typedModels.Select(p.catalog.Spec).ToArray();
                var engineSlots=(PartCategory[])MechanicalCatalog.EngineSlots.Clone();
                uint planSelection=random,planQuantity=newQuantity;
                var grouping=Task.Run(()=>{
                    var groups=MarketCatalogLayout.BuildTypedGroups(detachedDefinitions,detachedSpecs,engineSlots);
                    var planGroups=groups.Select(g=>new InitialGroup{ids=g.ids.ToArray(),maximum=g.maximum}).ToArray();
                    return (Groups:groups,Plan:BuildInitialPlan(planGroups,planSelection,planQuantity));
                });
                var waiting=new MarketWorkerWait(grouping);
                yield return waiting;
                while(!grouping.IsCompleted)yield return waiting;
                var staged=grouping.GetAwaiter().GetResult();
                layout=new MarketCatalogLayout.Layout{groups=staged.Groups};
                initial=staged.Plan;
            }
            else if(!reused)
            {
                // JsonUtility-backed equivalence keys stay on Unity's main thread.
                // The editor/synchronous path deliberately validates each definition
                // for direct authored mutations even without an explicit revision.
                var definitions=p.catalog.parts.ToArray();
                int revision=p.catalog.AuthoringRevision;
                productKeys=new Dictionary<string,string>(StringComparer.Ordinal);
                long keysStart=System.Diagnostics.Stopwatch.GetTimestamp();
                int indexed=0;
                foreach(var definition in definitions)
                {
                    productKeys.Add(definition.id,ProductKey(definition));
                    if(++indexed%512==0||
                        (System.Diagnostics.Stopwatch.GetTimestamp()-keysStart)*1000.0/
                            System.Diagnostics.Stopwatch.Frequency>=2.0)
                    {
                        yield return "parts/product keys";
                        keysStart=System.Diagnostics.Stopwatch.GetTimestamp();
                    }
                }
                // Store a finished keyed snapshot for later race epochs even
                // if the non-race warmup was interrupted or never completed.
                if(offloadDelivery)
                    MarketCatalogLayout.PublishProductKeys(p.catalog,definitions,revision,productKeys);
            }
            if(reused)Measurement?.Invoke("product keys reused",0);
            Measured(typed?"typed parts layout":"product keys",stamp);stamp=Stamp();
            if(typed)yield return "parts/typed layout";
            if(!typed&&!reused)yield return "parts/product keys";
            var models=Models(p.catalog);var specs=models.Select(p.catalog.Spec).ToArray();
            if(!typed)
                foreach(var marker in MarketCatalogLayout.GetSteps(p.catalog,productKeys,specs,value=>layout=value,offloadDelivery))
                    yield return marker;
            if(initial==null)
            {
                var planGroups=layout.groups.Select(g=>new InitialGroup{ids=g.ids.ToArray(),maximum=g.maximum}).ToArray();
                if(offloadDelivery)
                {
                    var task=Task.Run(()=>BuildInitialPlan(planGroups,random,newQuantity));
                    var waiting=new MarketWorkerWait(task);
                    yield return waiting;
                    while(!task.IsCompleted)yield return waiting;
                    initial=task.GetAwaiter().GetResult();
                }
                else initial=BuildInitialPlan(planGroups,random,newQuantity);
            }
            // Publish to the detached candidate only after every selection/quantity
            // roll has finished. Used and engine streams are independent.
            state.parts.AddRange(initial.rows);
            int newCount=initial.newCount;
            Measured("new product selection/quantities",stamp);stamp=Stamp();yield return "parts/layout and selection";
            // A single shared pool: no model quotas for used parts or engines.
            var owned=p.cars.Select(c=>c.vehicleId).Distinct().ToArray();var targets=owned.Length==0?specs:owned.Select(p.catalog.Spec).ToArray();
            var fitting=state.parts.Where(row=>row.definitions.Any(id=>{var d=p.catalog.Find(id);return d.reputationRequired==0&&targets.Any(spec=>p.catalog.Fits(spec,d));})).ToList();
            while(fitting.Count(row=>row.units>0)<Math.Min(state.guaranteeAtRefresh,fitting.Count)){
                var missing=fitting.Where(row=>row.units==0).ToArray();var row=missing[(int)(Next(ref coverageRandom)*missing.Length)%missing.Length];var d=p.catalog.Find(row.definitions[0]);int max=specs.Where(spec=>p.catalog.Fits(spec,d)).Select(spec=>Count(spec,d)).DefaultIfEmpty(1).Max();row.units=row.initialUnits=max*(1+(int)(Next(ref coverageQuantity)*3)%3);
            }
            Measured("new fitting guarantee",stamp);stamp=Stamp();yield return "parts/new guarantee";string prefix="market/"+state.seed+"/"+state.generation+"/";
            var usedCandidates=layout.groups.Where(g=>PartSemantics.Wears(g.definition.category)).ToList();
            int usedCount=Math.Min(usedCandidates.Count,state.parts.Count(row=>row.units>0)+12+(int)(Next(ref usedRandom)*13)%13);
            var selectedUsed=new List<Tuple<VehicleSpec,PartDefinition>>();
            for(int n=0;n<usedCount;n++){
                int pick=(int)(Next(ref usedRandom)*usedCandidates.Count)%usedCandidates.Count;var group=usedCandidates[pick];usedCandidates.RemoveAt(pick);
                var d=p.catalog.Find(group.ids[(int)(Next(ref usedRandom)*group.ids.Count)%group.ids.Count]);
                string model=d.id.Split('/')[0];selectedUsed.Add(Tuple.Create(layout.Stock(p.catalog,model),d));
            }
            for(int n=0;n<selectedUsed.Count;n++){AddUsedSupply(p,selectedUsed[n].Item1,selectedUsed[n].Item2,prefix+"used/"+n,ref usedQuantity);yield return "parts/used supply";}
            if(owned.Length>0&&state.guaranteeAtRefresh>0){
                var generated=p.inventory.dealer.Where(row=>row.Id.StartsWith(prefix+"used/",StringComparison.Ordinal)).ToArray();
                if(typed)
                {
                    // Product-equivalent aliases carry the same category,
                    // reputation and fitment, so filtering full typed groups is
                    // equivalent to grouping the filtered authored rows.
                    var candidates=layout.groups.Where(group=>PartSemantics.Wears(group.definition.category)&&
                        group.definition.reputationRequired<=p.reputation&&targets.Any(spec=>p.catalog.Fits(spec,group.definition)))
                        .Select(group=>new{group,definition=group.definition}).ToArray();
                    var byId=new Dictionary<string,MarketCatalogLayout.Group>(StringComparer.Ordinal);
                    foreach(var candidate in candidates)foreach(var id in candidate.group.ids)byId[id]=candidate.group;
                    var present=new HashSet<MarketCatalogLayout.Group>();
                    foreach(var row in generated){var d=p.catalog.Find(row.DefinitionId);if(d!=null&&d.reputationRequired<=p.reputation&&targets.Any(spec=>p.catalog.Fits(spec,d))&&byId.TryGetValue(d.id,out var group))present.Add(group);}
                    while(present.Count<state.guaranteeAtRefresh)
                    {
                        var remaining=candidates.Where(item=>!present.Contains(item.group)).ToArray();if(remaining.Length==0)break;
                        var candidate=remaining[(int)(Next(ref coverageRandom)*remaining.Length)%remaining.Length];var d=candidate.definition;
                        var platforms=targets.Where(spec=>p.catalog.Fits(spec,d)).ToArray();var source=platforms[(int)(Next(ref coverageRandom)*platforms.Length)%platforms.Length];var spec=layout.Stock(p.catalog,source.id);
                        AddUsedSupply(p,spec,d,prefix+"used/guaranteed/"+present.Count,ref coverageQuantity);present.Add(candidate.group);yield return "parts/used guarantee";
                    }
                }
                else
                {
                    var present=new HashSet<string>(generated.Where(row=>{var d=p.catalog.Find(row.DefinitionId);return d.reputationRequired<=p.reputation&&targets.Any(spec=>p.catalog.Fits(spec,d));}).Select(row=>productKeys[row.DefinitionId]),StringComparer.Ordinal);
                    var candidates=p.catalog.parts.Where(d=>PartSemantics.Wears(d.category)&&d.reputationRequired<=p.reputation&&targets.Any(spec=>p.catalog.Fits(spec,d))).GroupBy(d=>productKeys[d.id],StringComparer.Ordinal).OrderBy(g=>g.Min(d=>d.id),StringComparer.Ordinal).Select(g=>g.OrderBy(d=>d.id,StringComparer.Ordinal).First()).ToList();
                    while(present.Count<state.guaranteeAtRefresh){var remaining=candidates.Where(d=>!present.Contains(productKeys[d.id])).ToArray();if(remaining.Length==0)break;var d=remaining[(int)(Next(ref coverageRandom)*remaining.Length)%remaining.Length];var platforms=targets.Where(spec=>p.catalog.Fits(spec,d)).ToArray();var source=platforms[(int)(Next(ref coverageRandom)*platforms.Length)%platforms.Length];var spec=layout.Stock(p.catalog,source.id);AddUsedSupply(p,spec,d,prefix+"used/guaranteed/"+present.Count,ref coverageQuantity);present.Add(productKeys[d.id]);yield return "parts/used guarantee";}
                }
            }
            Measured("used parts/guarantee",stamp);stamp=Stamp();
            bool carry=expire&&previous!=null&&previous.seed==state.seed&&previous.generation<state.generation;
            if(offloadDelivery)
            {
                // The prior used/engine RNG streams and generated used dealer rows
                // are complete at this point. Only the private settlement candidate
                // can be changed; the live profile is never handed to the worker.
                var originalCatalog=p.catalog;
                // Export immutable, definition-free membership before launching the worker.
                var categoryIndex=NewSupplyCatalogIndex.ForDetached(originalCatalog);
                if(categoryIndex!=null)Measurement?.Invoke("catalog membership index reused",0);
                var detachedCatalog=originalCatalog.DetachedNewSupplySnapshot();
                var detachedLayout=new MarketCatalogLayout.Layout{
                    groups=layout.groups.Select(g=>new MarketCatalogLayout.Group{
                        definition=detachedCatalog.Find(g.definition.id),
                        ids=new List<string>(g.ids),
                        maximum=g.maximum,deliverable=g.deliverable
                    }).ToArray()
                };
                var observer=Measurement;
                var samples=observer==null?null:new List<KeyValuePair<string,double>>();
                Action<string,double> collect=null;
                if(samples!=null)collect=(stage,ms)=>samples.Add(new KeyValuePair<string,double>(stage,ms));
                uint workerSelection=Stream(state,0x91e10da5u);
                uint workerQuantity=Stream(state,0x27d4eb2fu);
                uint guarantee=Stream(state,0xa24baed5u);
                uint guaranteeQuantity=Stream(state,0x9fb21c65u);
                NewPartSupply.Next(ref workerSelection); // Initial opportunity-budget roll.
                p.catalog=detachedCatalog;
                try
                {
                    var job=Task.Run(()=>{
                        long entire=System.Diagnostics.Stopwatch.GetTimestamp();
                        var products=NewPartSupply.Prepare(p,detachedLayout,carry?previous:null,true,categoryIndex);
                        long wearStart=System.Diagnostics.Stopwatch.GetTimestamp();
                        var needs=SupplyWear.Build(p,products);
                        if(collect!=null)collect("wear/preparation CPU total ("+needs.Length+" needs)",(System.Diagnostics.Stopwatch.GetTimestamp()-wearStart)*1000.0/System.Diagnostics.Stopwatch.Frequency);
                        var pool=NewPartSupply.PrepareDeliveryPool(products.ToList(),collect);
                        NewPartSupply.DeliverBatch(pool,needs,newCount,ref workerSelection,ref workerQuantity,collect);
                        // Final fitting guarantee belongs to the same complete
                        // new-parts worker, not an extra main-thread iteration.
                        var ownedSpecs=p.cars.Select(car=>p.catalog.Spec(car.vehicleId)).ToArray();
                        var eligible=products.Where(product=>product.definition.reputationRequired==0&&
                            ownedSpecs.Any(spec=>p.catalog.Fits(spec,product.definition))).ToArray();
                        while(eligible.Count(product=>product.stock.units>0)<Math.Min(state.guaranteeAtRefresh,eligible.Length))
                        {
                            var missing=eligible.Where(product=>product.stock.units==0).ToList();
                            NewPartSupply.DeliverDetached(missing,Array.Empty<SupplyWear.Need>(),ref guarantee,ref guaranteeQuantity,collect);
                        }
                        if(collect!=null)collect("new complete worker CPU",(System.Diagnostics.Stopwatch.GetTimestamp()-entire)*1000.0/System.Diagnostics.Stopwatch.Frequency);
                    });
                    var waiting=new MarketWorkerWait(job);
                    // The player remains on Results until validated persistence.
                    while(!job.IsCompleted)yield return waiting;
                    job.GetAwaiter().GetResult();
                    if(samples!=null)foreach(var sample in samples)observer(sample.Key,sample.Value);
                }
                finally {p.catalog=originalCatalog;}
            }
            else
            {
                // Synchronous/editor path is unchanged; exact seeded parity is
                // asserted against the isolated-worker after-race refresh.
                var products=NewPartSupply.Prepare(p,layout,carry?previous:null,typed);
                var worn=new List<SupplyWear.Need>();
                long wearCpuTicks=0,wearMaxStepTicks=0;
                int wearAdvanceCount=0;
                using(var wearSteps=SupplyWear.Steps(p,products).GetEnumerator()){
                    while(true){
                        long start=Stamp();
                        bool hasNeed=wearSteps.MoveNext();
                        if(start!=0){
                            long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start;
                            wearCpuTicks+=elapsed;
                            if(elapsed>wearMaxStepTicks)wearMaxStepTicks=elapsed;
                            wearAdvanceCount++;
                        }
                        if(!hasNeed)break;
                        worn.Add(wearSteps.Current);
                        yield return "parts/wear coverage";
                    }
                }
                if(Measurement!=null){
                    Measurement("wear/preparation CPU total ("+worn.Count+" needs, "+wearAdvanceCount+" advances)",wearCpuTicks*1000.0/System.Diagnostics.Stopwatch.Frequency);
                    Measurement("wear/preparation slowest MoveNext",wearMaxStepTicks*1000.0/System.Diagnostics.Stopwatch.Frequency);
                }
                var wornNeeds=worn.ToArray();
                uint supplySelection=Stream(state,0x91e10da5u),supplyQuantity=Stream(state,0x27d4eb2fu);
                NewPartSupply.Next(ref supplySelection);
                var deliveryPool=NewPartSupply.PrepareDeliveryPool(products.ToList(),typed?null:Measurement);
                for(int n=0;n<newCount;n++){
                    if(typed)NewPartSupply.DeliverBatch(deliveryPool,wornNeeds,1,ref supplySelection,ref supplyQuantity,null);
                    else NewPartSupply.Deliver(deliveryPool,wornNeeds,ref supplySelection,ref supplyQuantity);
                    yield return "parts/new supply";
                }
                uint guarantee=Stream(state,0xa24baed5u),guaranteeQuantity=Stream(state,0x9fb21c65u);
                var guaranteed=products.Where(product=>product.definition.reputationRequired==0&&targets.Any(spec=>p.catalog.Fits(spec,product.definition))).ToArray();
                while(guaranteed.Count(product=>product.stock.units>0)<Math.Min(state.guaranteeAtRefresh,guaranteed.Length)){
                    var missing=guaranteed.Where(product=>product.stock.units==0).ToList();
                    if(typed)NewPartSupply.DeliverDetached(missing,Array.Empty<SupplyWear.Need>(),ref guarantee,ref guaranteeQuantity,null);
                    else NewPartSupply.Deliver(missing,Array.Empty<SupplyWear.Need>(),ref guarantee,ref guaranteeQuantity);
                    yield return "parts/new fitting guarantee";
                }
            }
            Measured("new supply opportunities",stamp);stamp=Stamp();int engines=Next(ref engineRandom)<.25?0:1+(int)(Next(ref engineRandom)*6)%6;var newModels=new HashSet<string>();var selectedEngines=new List<Tuple<string,bool>>();
            for(int n=0;n<engines;n++){
                string model=models[(int)(Next(ref engineRandom)*models.Length)%models.Length];bool used=Next(ref engineRandom)<.6;if(!used&&!newModels.Add(model))used=true;selectedEngines.Add(Tuple.Create(model,used));
            }
            VehicleDefinition[] typedVehicleDefinitions=typed?Resources.LoadAll<VehicleDefinition>("Data/Vehicles"):null;
            for(int n=0;n<selectedEngines.Count;n++){
                var selected=selectedEngines[n];var id=prefix+"engine/"+n;
                state.engines.Add(typed
                    ?CreateEngineOffer(p,typedVehicleDefinitions.First(v=>v.spec.id==selected.Item1),selected.Item1,selected.Item2,id,ref engineQuantity)
                    :CreateEngineOffer(p,selected.Item1,selected.Item2,id,ref engineQuantity));
                yield return "parts/engine offer";
            }
            Measured("engine offers",stamp);
        }
        public static EngineOffer CreateEngineOffer(PlayerProfile p,string model,bool used,string id,ref uint random)
        {
            var definition=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").First(v=>v.spec.id==model);
            return CreateEngineOffer(p,definition,model,used,id,ref random);
        }
        static EngineOffer CreateEngineOffer(PlayerProfile p,VehicleDefinition definition,string model,bool used,string id,ref uint random)
        {
            double quantityRoll=Next(ref random);var offer=new EngineOffer{id=id,model=model,used=used,quantity=used?1:quantityRoll<.75?1:quantityRoll<.95?2:3};
            float health=used?(float)(Math.Floor((.45+Next(ref random)*.5)*1024)/1024):1;
            var tune=definition.CreateStockTune();var recipe=p.catalog.Recipe(model);var resolved=p.catalog.Resolve(model,recipe,tune);
            offer.engine=new EngineAssemblyInstance{instanceId=offer.id+"/assembly",vehicleDefinitionId=model,storageId=SharedInventory.Garage,fluids=FluidState.Full(resolved.spec.fluids),tune=resolved.tune.Copy()};
            if(used){offer.engine.fluids.oilCondition=health;offer.engine.fluids.oilLitres*=.65+Next(ref random)*.35;offer.engine.fluids.coolantLitres*=.65+Next(ref random)*.35;offer.engine.fluids.oilLitres=Math.Floor(offer.engine.fluids.oilLitres*1024)/1024;offer.engine.fluids.coolantLitres=Math.Floor(offer.engine.fluids.coolantLitres*1024)/1024;}
            foreach(var pair in recipe.Where(v=>MechanicalCatalog.EngineSlot(v.Key)).OrderBy(v=>v.Key)){
                var d=p.catalog.Find(pair.Value);var part=CreatePart(resolved.spec,d,offer.id+"/"+pair.Key,PartSemantics.Wears(d.category)?health:1);
                part.location=PartLocation.Assembly;part.ownerId=offer.engine.instanceId;part.slot=pair.Key.ToString();offer.parts.Add(part);offer.engine.slots.Add(new SlotBinding{slot=part.slot,partInstanceId=part.instanceId});
            }
            offer.price=Math.Max(1,(int)Math.Ceiling(offer.parts.Sum(i=>(double)p.catalog.Find(i.definitionId).price)*(used?.4+.6*health:1.2)));return offer;
        }
        public static void AddUsedSupply(PlayerProfile p,VehicleSpec spec,PartDefinition d,string id,ref uint random)
        {
            float health=(float)(Math.Floor((.35+Next(ref random)*.6)*1024)/1024);var pack=CreatePart(spec,d,id,health);int count=pack.condition.elements.Length>0?pack.condition.elements.Length:d.category==PartCategory.Tires?4:1;double roll=Next(ref random);
            if(count<=1||roll<.7){p.inventory.dealer.Add(new DealerStock{part=pack,paidPrice=Math.Max(1,(int)Math.Ceiling(d.price*.48*health))});return;}
            int quantity=roll<.9&&count>2?2+(int)(Next(ref random)*Math.Min(3,count-2))%Math.Min(3,count-2):1;
            var positions=Enumerable.Range(0,count).ToList();
            for(int n=0;n<quantity;n++){
                int pick=(int)(Next(ref random)*positions.Count)%positions.Count,index=positions[pick];positions.RemoveAt(pick);
                var tire=d.category==PartCategory.Tires?pack.condition.tires[index].Copy():null;
                var element=tire==null?pack.condition.elements[index].Copy():(EngineElement)tire; if(tire!=null)element.cylinder=element.valve=-1;
                int unitPrice=InventoryPricing.NewUnit(d,count);var unit=new LooseEngineElement{definitionId=d.id,unitPrice=unitPrice,element=element,tireUnit=tire!=null,tire=tire};p.inventory.dealer.Add(new DealerStock{isUnit=true,unit=unit,paidPrice=Math.Max(1,(int)Math.Ceiling(unitPrice*.48*health))});
            }
        }
        static PartInstance CreatePart(VehicleSpec spec,PartDefinition d,string id,float health)
        {
            if(d.category==PartCategory.FuelSystem&&d.fuelDelivery!=FuelDeliveryHardware.Factory){spec=spec.Copy();FuelingHardware.Apply(spec,d);}
            var item=new PartInstance{instanceId=id,definitionId=d.id,condition=new ComponentCondition{health=health,distanceM=Math.Round((1-health)*80000000),runningSeconds=Math.Round((1-health)*1000000)}};
            EngineElements.Ensure(spec,d,item);ClutchHardware.Ensure(d,item.condition);
            if(d.category==PartCategory.Tires){TireDynamics.SeedNew(item.condition);for(int i=0;i<4;i++){var t=item.condition.tires[i];t.id=id+"/tire/"+i;t.definitionId=d.id;}}
            return item;
        }
        public sealed class Ledger
        {
            readonly PlayerProfile owner;
            readonly Dictionary<string,NewPartStock> stocks=new Dictionary<string,NewPartStock>(StringComparer.Ordinal);
            readonly Dictionary<NewPartStock,int> remaining=new Dictionary<NewPartStock,int>();
            Dictionary<string,NewPartStock> products;
            IReadOnlyDictionary<string,MarketCatalogLayout.ReadyProductGroup> readyAliasGroups;
            Dictionary<MarketCatalogLayout.ReadyProductGroup,NewPartStock> readyGroupStocks;
            readonly bool rebuildPreview, sparseUnreserved;
            public Ledger(PlayerProfile p,bool includeReserved=false):this(p,includeReserved,null,null,false){}
            internal Ledger(PlayerProfile p,bool includeReserved,IReadOnlyList<MarketCatalogLayout.ReadyProductGroup> groups,IReadOnlyDictionary<string,MarketCatalogLayout.ReadyProductGroup> groupById)
                :this(p,includeReserved,groups,groupById,false){}
            Ledger(PlayerProfile p,bool includeReserved,IReadOnlyList<MarketCatalogLayout.ReadyProductGroup> groups,IReadOnlyDictionary<string,MarketCatalogLayout.ReadyProductGroup> groupById,bool rebuildPreview)
            {
                owner=p;
                this.rebuildPreview=rebuildPreview;
                sparseUnreserved=rebuildPreview&&!CartReservations.Active(p);
                bool ready=groups!=null||groupById!=null;
                if(ready&&(groups==null||groupById==null||!BindReadyProductGroups(groups,groupById)))
                    throw new InvalidOperationException("Ready product bindings are unavailable; retry after bounded catalog preparation.");
                if(sparseUnreserved)
                {
                    // Preserve the legacy constructor's eager shelf-shape failures
                    // without allocating whole-shelf quantity or alias maps.
                    foreach(var s in p.inventory.market.parts)
                    {
                        _=s.units;
                        foreach(string id in s.definitions)if(id==null)throw new ArgumentNullException("key");
                    }
                    return;
                }
                if(ready)foreach(var row in p.inventory.market.parts)foreach(string id in row.definitions)stocks[id]=row;
                bool reserved=CartReservations.Active(p);
                foreach(var s in p.inventory.market.parts){remaining[s]=s.units;if(reserved){var d=p.catalog.Find(s.definitions[0]);var resolved=ready?Find(d):s;int held=ready?CartReservations.Held(p,d,true,resolved):CartReservations.Held(p,d,true);remaining[s]=Math.Max(0,s.units-held)+(includeReserved?(ready?CartReservations.Held(p,d,false,resolved):CartReservations.Held(p,d)):0);}if(!ready)foreach(string id in s.definitions)stocks[id]=s;}
            }
            internal static Ledger ForRebuildPreview(PlayerProfile p)
                =>new Ledger(p,false,null,null,true);
            // Bind only after the browser has obtained a fully validated authored
            // product group snapshot. The local map resolves aliases to the same
            // first equivalent market row as the legacy products-key dictionary.
            internal bool BindReadyProductGroups(
                IReadOnlyList<MarketCatalogLayout.ReadyProductGroup> groups,
                IReadOnlyDictionary<string,MarketCatalogLayout.ReadyProductGroup> groupById)
            {
                if(groups==null||groupById==null)return false;
                foreach(var group in groups)
                {
                    if(group==null||group.DefinitionIds==null||group.DefinitionIds.Count==0)return false;
                    foreach(var id in group.DefinitionIds)
                        if(string.IsNullOrEmpty(id)||!groupById.TryGetValue(id,out var indexed)||!ReferenceEquals(indexed,group))return false;
                }
                var firstRows=new Dictionary<MarketCatalogLayout.ReadyProductGroup,NewPartStock>();
                foreach(var row in owner.inventory.market.parts)
                    foreach(var id in row.definitions)
                        if(groupById.TryGetValue(id,out var group)&&!firstRows.ContainsKey(group))firstRows.Add(group,row);
                readyAliasGroups=groupById;readyGroupStocks=firstRows;
                return true;
            }
            internal int Held(PartDefinition d,bool currentOnly=false)
                =>readyAliasGroups==null?CartReservations.Held(owner,d,currentOnly):CartReservations.Held(owner,d,currentOnly,Find(d));
            public SupplyQuote Take(PartDefinition d,int units,int basePrice,int quantity=1,bool consume=false)
            {
                if(rebuildPreview&&consume)throw new InvalidOperationException("Rebuild preview ledger is read-only.");
                var stock=Find(d);int available=stock==null?0:Remaining(stock);var q=Calculate(available,stock?.deliveryPercent??10,units,basePrice,quantity);
                if(stock!=null){remaining[stock]=available-q.localUnits;if(consume)stock.units=remaining[stock];}return q;
            }
            public SupplyQuote Quote(PartDefinition d,int units,int basePrice,int quantity=1){var stock=Find(d);return Calculate(stock==null?0:Remaining(stock),stock?.deliveryPercent??10,units,basePrice,quantity);}
            // The rebuild writer needs a narrow proof of the exact shelf row selected
            // by this same ordered alias lookup, including express-only purchases.
            internal (int Position,int Units,int InitialUnits,int DeliveryPercent,bool Discovered,string[] Definitions)
                SourceWitness(PartDefinition definition)
            {
                var stock=Find(definition);
                if(stock==null)return(-1,0,0,10,false,Array.Empty<string>());
                int position=owner.inventory.market.parts.FindIndex(row=>ReferenceEquals(row,stock));
                return(position,stock.units,stock.initialUnits,stock.deliveryPercent,stock.discovered,
                    stock.definitions==null?null:stock.definitions.ToArray());
            }
            // Capture the candidate aliases that can select this exact source row.
            // The direct-id path in the sparse rebuild ledger takes precedence and
            // intentionally resolves to the last direct row. Without a direct alias,
            // Find uses the first shelf containing any ProductKey-equivalent alias.
            internal string[] SourceCandidateDefinitionIds(PartDefinition definition, string[] selectedAliases)
                => SourceCandidateDefinitionIds(owner.catalog, definition, selectedAliases);

            internal static string[] SourceCandidateDefinitionIds(MechanicalCatalog catalog, PartDefinition definition, string[] selectedAliases)
            {
                if(selectedAliases?.Contains(definition.id,StringComparer.Ordinal)==true)
                    return new[]{definition.id};

                if(MarketCatalogLayout.TryReadyShopProductGroups(catalog,out _,out var groupById)&&
                    groupById.TryGetValue(definition.id,out var readyGroup))
                    return readyGroup.DefinitionIds.OrderBy(id=>id,StringComparer.Ordinal).ToArray();

                var target=PartProductValue.Capture(definition);
                string legacyKey=null;
                var candidates=new List<string>();
                foreach(var candidate in catalog.parts)
                {
                    if(candidate.category!=definition.category||candidate.price!=definition.price)continue;
                    if(!target.TryProductEquivalent(PartProductValue.Capture(candidate),out bool equivalent))
                    {
                        legacyKey??=ProductKey(definition);
                        equivalent=ProductKey(candidate)==legacyKey;
                    }
                    if(equivalent)candidates.Add(candidate.id);
                }
                candidates.Sort(StringComparer.Ordinal);
                return candidates.ToArray();
            }
            NewPartStock Find(PartDefinition d)
            {
                if(stocks.TryGetValue(d.id,out var stock))return stock;
                if(sparseUnreserved)
                {
                    foreach(var row in owner.inventory.market.parts)
                        foreach(string id in row.definitions)
                            if(id==d.id)stock=row;
                    if(stock!=null){stocks[d.id]=stock;return stock;}
                }
                if(readyAliasGroups!=null&&readyAliasGroups.TryGetValue(d.id,out var product)&&
                    readyGroupStocks!=null)
                {readyGroupStocks.TryGetValue(product,out stock);stocks[d.id]=stock;return stock;}
                if(products==null){products=new Dictionary<string,NewPartStock>(StringComparer.Ordinal);foreach(var row in owner.inventory.market.parts)foreach(string id in row.definitions){var definition=owner.catalog.Find(id);if(definition!=null){string key=ProductKey(definition);if(!products.ContainsKey(key))products[key]=row;}}}
                products.TryGetValue(ProductKey(d),out stock);stocks[d.id]=stock;return stock;
            }
            int Remaining(NewPartStock stock)
            {
                if(!sparseUnreserved)return remaining[stock];
                return remaining.TryGetValue(stock,out int count)?count:stock.units;
            }
            public int Available(PartDefinition d){var stock=Find(d);return stock==null?0:Remaining(stock);}
        }
        internal static NewPartStock Stock(PlayerProfile p,PartDefinition d)
        {
            var market=p.inventory.market;
            if(market.index==null)
            {
                market.index=new Dictionary<string,NewPartStock>(StringComparer.Ordinal);
                foreach(var row in market.parts)
                    foreach(string id in row.definitions)
                        market.index.Add(id,row);
            }
            if(market.index.TryGetValue(d.id,out var stock))return stock;

            // Product keys include category and integer price. Keep the shelf's
            // first matching row and use its full product identity for aliases.
            PartProductValue target=null;
            string legacyKey=null;
            foreach(var row in market.parts)
            foreach(string id in row.definitions)
            {
                var existing=p.catalog.Find(id);
                if(existing==null||existing.category!=d.category||existing.price!=d.price)continue;

                target??=PartProductValue.Capture(d);
                if(!target.TryProductEquivalent(PartProductValue.Capture(existing),out bool equivalent))
                {
                    legacyKey??=ProductKey(d);
                    equivalent=ProductKey(existing)==legacyKey;
                }
                if(!equivalent)continue;
                market.index[d.id]=row;
                return row;
            }
            return null;
        }
        internal static SupplyQuote Calculate(int available,int percent,int units,int basePrice,int quantity)
        {
            if(available<0||percent<5||percent>10||units<1||basePrice<0||quantity<1||quantity>99)throw new InvalidOperationException("Invalid supply request.");var q=new SupplyQuote();
            for(int i=0;i<quantity;i++){int local=Math.Min(units,available),express=units-local;available-=local;int fee=express==0?0:checked((int)Math.Ceiling(basePrice*(express/(double)units)*percent/100.0));q.localUnits+=local;q.expressUnits+=express;q.fee=checked(q.fee+fee);q.cost=checked(q.cost+basePrice+fee);}return q;
        }
        public static SupplyQuote Quote(PlayerProfile p,PartDefinition d,int count,bool unit=false,int quantity=1)
        {
            var stock=Stock(p,d);
            // Preserve the existing hold validation if a cached row was malformed in place.
            int Held(bool currentOnly)=>stock!=null&&stock.definitions==null
                ?CartReservations.Held(p,d,currentOnly)
                :CartReservations.Held(p,d,currentOnly,stock);
            int activeHolds=Held(true);
            int available=Math.Max(0,(stock?.units??0)-activeHolds);
            if(p.inventory.usingCartReservation)available+=Held(false);
            return Calculate(available,stock?.deliveryPercent??10,unit?1:count,unit?InventoryPricing.NewUnit(d,count):d.price,quantity);
        }
        public static SupplyQuote Consume(PlayerProfile p,PartDefinition d,int count,bool unit=false)
        {
            var q=Quote(p,d,count,unit);var stock=Stock(p,d);int left=q.localUnits;
            if(p.inventory.usingCartReservation&&CartReservations.Active(p))foreach(var hold in p.inventory.cart.supply.Where(s=>s.definitionId==d.id||stock!=null&&stock.definitions.Contains(s.definitionId)).OrderBy(s=>s.generation)){int take=Math.Min(left,hold.units);hold.units-=take;left-=take;if(stock!=null&&hold.generation==p.inventory.market.generation)stock.units-=take;}
            if(stock!=null)stock.units-=left;return q;
        }
        public static int Available(PlayerProfile p,PartDefinition d) => Math.Max(0,(Stock(p,d)?.units??0)-CartReservations.Held(p,d,true));
        public static int EnginePrice(EngineOffer offer) => checked(offer.price+(offer.quantity==0&&!offer.used?(int)Math.Ceiling(offer.price*.1):0));
        public static string BuyEngine(PlayerProfile p,string id,int expectedPrice)
        {
            if(p.runCheckpoints.Any(r=>!r.settled))throw new InvalidOperationException("Close the active run first.");
            var offer=p.inventory.market.engines.Find(o=>o.id==id)??throw new InvalidOperationException("Engine stock changed.");
            int price=EnginePrice(offer);if(offer.used&&offer.quantity==0||price!=expectedPrice||p.cash<price||offer.parts.Any(i=>p.reputation<p.catalog.Find(i.definitionId).reputationRequired))throw new InvalidOperationException("Engine unavailable, price changed or insufficient cash/REP.");
            var engine=JsonUtility.FromJson<EngineAssemblyInstance>(JsonUtility.ToJson(offer.engine));string newId=offer.used?engine.instanceId:MechanicsOwnership.NewId("engine");engine.instanceId=newId;engine.slots.Clear();
            foreach(var original in offer.parts){var item=JsonUtility.FromJson<PartInstance>(JsonUtility.ToJson(original));string old=item.instanceId;item.instanceId=offer.used?item.instanceId:MechanicsOwnership.NewId("part");item.ownerId=newId;
                foreach(var element in item.condition.elements)element.id=item.instanceId+element.id.Substring(old.Length);
                foreach(var tire in item.condition.tires)if(!string.IsNullOrEmpty(tire.id))tire.id=item.instanceId+tire.id.Substring(old.Length);
                p.parts.Add(item);engine.slots.Add(new SlotBinding{slot=item.slot,partInstanceId=item.instanceId});
            }
            p.engines.Add(engine);p.cash-=price;if(offer.quantity>0)offer.quantity--;if(offer.used)p.inventory.market.engines.Remove(offer);return newId;
        }
        public static string Validate(PlayerProfile p)
            =>Validate(p,CartApplyCatalogReaders.Live(p.catalog));
        internal static string Validate(PlayerProfile p,ICartCatalogRead profileCatalog,
            Func<PartInstance,string> validatePart = null)
        {
            using var measure=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PartsMarketValidation);
            var m=p.inventory.market;
            if(m==null||m.version!=2||m.seed!=p.vehicleStock.seed||m.generation!=p.vehicleStock.generation||m.guaranteeAtRefresh<0||m.guaranteeAtRefresh>20||m.parts==null||m.engines==null)return "Invalid parts market epoch.";
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PartsMarketShelfValidation))
                if (!ValidateShelf(m.parts,profileCatalog)) return InvalidNewStockMessage;
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PartsMarketReservationValidation))
            {
                string reservationError=CartReservations.Validate(p,profileCatalog);
                if(reservationError!=null)return reservationError;
            }
            HashSet<string> ids;
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PartsMarketIdentityValidation))
                ids=ExistingMarketIdentitySet(p);
            using var engineTiming=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PartsMarketEngineValidation);
            return ValidatePreparedEngineOffers(m.engines,profileCatalog,ids,validatePart);
        }

        internal static string ValidatePreparedEngineOffers(List<EngineOffer> offers, ICartCatalogRead profileCatalog,
            HashSet<string> ids, Func<PartInstance, string> validatePart)
        {
            foreach(var o in offers){if(o==null||string.IsNullOrWhiteSpace(o.id)||!ids.Add(o.id)||!ids.Add(o.engine?.instanceId??"")||o.quantity<0||o.quantity>3||o.used&&o.quantity>1||o.price<1||o.engine==null||o.engine.vehicleDefinitionId!=o.model||!string.IsNullOrEmpty(o.engine.parentVehicleId)||o.parts==null||o.parts.Count==0||o.engine.slots==null||o.engine.slots.Count!=o.parts.Count)return "Invalid engine stock.";
                var map=new Dictionary<PartCategory,string>();foreach(var i in o.parts){var d=profileCatalog.FindDefinition(i.definitionId);if(d==null||!MechanicalCatalog.EngineSlot(d.category)||!profileCatalog.FitsModel(o.model,d)||(validatePart==null?i.Validate():validatePart(i))!=null||!ids.Add(i.instanceId)||i.ownerId!=o.engine.instanceId||i.location!=PartLocation.Assembly||map.ContainsKey(d.category)||!o.engine.slots.Any(s=>s.partInstanceId==i.instanceId&&s.slot==d.category.ToString()))return "Invalid offered engine component.";map.Add(d.category,d.id);foreach(var e in i.condition.elements)if(!ids.Add(e.id)||!EngineElements.FaultAllowed(d.category,e))return "Invalid offered engine descendant.";}
                if(profileCatalog.Recipe(o.model).Any(v=>MechanicalCatalog.EngineSlot(v.Key)&&!map.ContainsKey(v.Key))||o.engine.fluids==null||o.engine.fluids.Validate(profileCatalog.Spec(o.model).fluids)!=null||o.engine.tune==null)return "Incomplete offered engine.";
            }return null;
        }

        static bool ValidateShelf(List<NewPartStock> rows, ICartCatalogRead catalog)
        {
            if (rows.Count==0) return true;
            if (!ValidShelfRow(rows[0])) return false;
            if (rows[0].definitions[0]!=null && TryBorrowShelfOrdinals(catalog,out var lookup,out int count) &&
                TryValidateIndexedShelf(rows,lookup,count,out bool valid)) return valid;

            // Retain lookup order and any live/private repair for a reader or
            // shelf that cannot prove membership directly from its index.
            var ids=new HashSet<string>();
            foreach (var row in rows)
            {
                if (!ValidShelfRow(row)) return false;
                foreach (string id in row.definitions)
                    if (catalog.FindDefinition(id)==null || !ids.Add(id)) return false;
            }
            return true;
        }

        static bool ValidShelfRow(NewPartStock row) => row!=null && row.definitions!=null && row.definitions.Count!=0 &&
            row.units>=0 && row.units<=row.initialUnits && row.initialUnits>=0 && row.deliveryPercent>=5 && row.deliveryPercent<=10;

        static bool TryBorrowShelfOrdinals(ICartCatalogRead catalog,out MechanicalCatalog.LookupScope lookup,out int count)
        {
            if (catalog is CartQueryDeferredCatalogRead deferred)
                return deferred.TryBorrowDefinitionOrdinals(out lookup,out count);
            if (catalog is CartApplyWorkingSet.ScopedCartCatalogRead scoped)
                return scoped.TryBorrowDefinitionOrdinals(out lookup,out count);
            lookup=null;
            count=0;
            return false;
        }

        static bool TryValidateIndexedShelf(List<NewPartStock> rows,MechanicalCatalog.LookupScope lookup,int count,out bool valid)
        {
            valid=false;
            // This caps scratch space at 2 KiB. Larger catalogues use regular lookup.
            if (count>16384) return false;
            using var timing=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PartsMarketShelfIndexed);
            Span<ulong> seen=stackalloc ulong[(count+63)/64];
            seen.Clear();
            foreach (var row in rows)
            {
                if (!ValidShelfRow(row)) return true;
                foreach (string id in row.definitions)
                {
                    if (!lookup.TryGetIndexedDefinitionPosition(id,out int position)) return false;
                    int word=position>>6;
                    ulong bit=1UL<<(position&63);
                    if ((seen[word]&bit)!=0) return true;
                    seen[word]|=bit;
                }
            }
            valid=true;
            return true;
        }

        static HashSet<string> ExistingMarketIdentitySet(PlayerProfile p)
        {
            // The source LINQ expression validates all source arguments before the
            // HashSet starts enumerating; preserve that exception order without
            // allocating a SelectMany/Concat/ItemIds iterator for each part.
            var parts=p.parts;if(parts==null)throw new ArgumentNullException("source");
            var engines=p.engines;if(engines==null)throw new ArgumentNullException("source");
            var looseUnits=p.looseEngineElements;if(looseUnits==null)throw new ArgumentNullException("source");
            var dealer=p.inventory.dealer;if(dealer==null)throw new ArgumentNullException("source");
            var listings=p.vehicleStock.listings;if(listings==null)throw new ArgumentNullException("source");

            var ids=new HashSet<string>();
            foreach(var part in parts)AddPartIds(ids,part);
            foreach(var engine in engines)ids.Add(engine.instanceId);
            foreach(var unit in looseUnits)ids.Add(unit.element.id);
            foreach(var stock in dealer)
            {
                if(stock.IsPart)AddPartIds(ids,stock.part);
                else if(stock.IsUnit)ids.Add(stock.unit.element.id);
            }
            foreach(var listing in listings)
            {
                var listingParts=listing.parts;if(listingParts==null)throw new ArgumentNullException("source");
                foreach(var part in listingParts)AddPartIds(ids,part);
            }
            return ids;
        }
        static void AddPartIds(HashSet<string> ids,PartInstance part)
        {
            ids.Add(part.instanceId);
            var elements=part.condition.elements;
            if(elements==null)return;
            for(int i=0;i<elements.Length;i++)
            {
                var element=elements[i];
                if(element!=null&&!string.IsNullOrEmpty(element.id))ids.Add(element.id);
            }
        }
    }
}
