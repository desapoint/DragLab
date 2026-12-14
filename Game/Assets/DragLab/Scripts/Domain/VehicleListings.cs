using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DragLab.Data;
namespace DragLab.Domain.Mechanics {
 [Serializable] public sealed class VehicleStockState {public int version=1,seed,generation,purchases,completedRuns,knowledgeRevision;public List<VehicleOffer> listings=new List<VehicleOffer>();}
 internal sealed class PreparedVehicleMarketPurchase
 {
  public int ListingIndex {get;}
  public int Purchases {get;}
  public VehicleOffer Replacement {get;}
  public VehicleStockState StarterMarket {get;}
  internal PreparedVehicleMarketPurchase(int index,int purchases,VehicleOffer replacement,VehicleStockState starterMarket)
  {ListingIndex=index;Purchases=purchases;Replacement=replacement;StarterMarket=starterMarket;}
 }
 sealed class VehicleGenerationModel
 {
  internal string Id,Paint;internal Tune Tune;internal int Price,Reputation;
  internal static VehicleGenerationModel Capture(VehicleDefinition source)
  {var modelId=source.spec.id;return new VehicleGenerationModel{Id=modelId,Tune=source.CreateStockTune(),
    Paint="#"+ColorUtility.ToHtmlStringRGB(source.defaultPaint),Price=source.purchasePrice,Reputation=source.reputationRequired};}
 }
 public static class VehicleListings {
 public static readonly string[] StarterModels={"starter-hatch","city-three","finch","wren","comet","aster","lark","mistral","rook","swift","vale","cinder","reed","piper","sable"};
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MechanicalCatalog,HashSet<string>> warmed=new System.Runtime.CompilerServices.ConditionalWeakTable<MechanicalCatalog,HashSet<string>>();
 public static OperatingPolicy Costs=>Resources.Load<OperatingPolicyDefinition>("Data/Economy/OperatingPolicy")?.policy??new OperatingPolicy();
 public static ValuationPolicy Values=>Resources.Load<ValuationPolicyDefinition>("Data/Economy/ValuationPolicy")?.policy??ValuationPolicy.Defaults();
 public static void Ensure(PlayerProfile p,MechanicalCatalog c){if(p.vehicleStock!=null){var offers=p.vehicleStock.listings??new List<VehicleOffer>();foreach(var offer in offers)VehicleInspection.Migrate(c,offer,p.firstPurchasePending);
 // Add price metadata to old new-car listings without rerolling asks, contents or identities.
 if(offers.Any(o=>!o.used&&o.cataloguePrice==0)){var prices=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").ToDictionary(v=>v.spec.id,v=>v.purchasePrice);foreach(var offer in offers.Where(o=>!o.used&&o.cataloguePrice==0))offer.cataloguePrice=prices.TryGetValue(offer.model,out var price)?Math.Max(1,price):offer.price;}
 return;}Initialize(p,c,DragLab.Domain.RuntimeEntropy.MarketSeed);}
 public static void Initialize(PlayerProfile p,MechanicalCatalog c,int seed){p.vehicleStock=new VehicleStockState{seed=seed==0?1:seed};Generate(p,c);}
 public static VehicleOffer Find(PlayerProfile p,string id)=>p.vehicleStock?.listings.FirstOrDefault(o=>o.listingId==id);
 public static void RequireCurrent(PlayerProfile p,VehicleOffer offer){if(offer==null)throw new InvalidOperationException("Missing offer.");if(string.IsNullOrEmpty(offer.listingId)){if(p.firstPurchasePending)throw new InvalidOperationException("Choose one of the starter listings first.");return;}var actual=Find(p,offer.listingId);if(actual==null||!SnapshotEquality.Serialized(JsonUtility.ToJson(actual),offer))throw new InvalidOperationException("Listing sold or changed. Reopen the dealership.");}
 public static void Consume(PlayerProfile p,MechanicalCatalog c,VehicleOffer offer){
 if(string.IsNullOrEmpty(offer.listingId))return;
 var stock=p.vehicleStock;stock.listings.RemoveAll(o=>o.listingId==offer.listingId);stock.purchases++;
 if(p.firstPurchasePending){p.firstPurchasePending=false;stock.generation++;Generate(p,c);}
 else if(!offer.used){var v=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Single(a=>a.spec.id==offer.model);uint seed=1;stock.listings.Add(Create(c,v,offer.model,false,1,0,stock.generation,stock.purchases,stock.seed,ref seed));}
 }
 // Prepares only the vehicle-market consequences of accepting one exact
 // listing. The owner is read once before the first yield; generation then
 // operates on captured values and never mutates the live market.
 internal static IEnumerable<object> PreparePurchaseSteps(PlayerProfile owner,string listingId,MechanicalCatalog catalog,
     Action<PreparedVehicleMarketPurchase> complete)
 {
  if(owner==null)throw new ArgumentNullException(nameof(owner));
  if(complete==null)throw new ArgumentNullException(nameof(complete));
  var stock=owner.vehicleStock;
  string invalid=ValidateMarketHeader(stock,owner.firstPurchasePending);
  if(invalid!=null)throw new InvalidOperationException(invalid);
  int index=-1;
  for(int i=0;i<stock.listings.Count;i++)if(stock.listings[i]?.listingId==listingId){if(index>=0)throw new InvalidOperationException("Duplicate dealership listing.");index=i;}
  if(index<0||!VehicleListingsValidationProof.TryCopyOffer(stock.listings[index],out var seller))throw new InvalidOperationException("Dealership listing changed.");
  if(!VehicleListingsValidationProof.SameOffer(stock.listings[index],seller))throw new InvalidOperationException("Dealership listing changed.");
  if(catalog==null)throw new InvalidOperationException("Vehicle catalogue is unavailable.");bool starter=owner.firstPurchasePending;
  int oldVersion=stock.version,seedValue=stock.seed,generation=stock.generation,purchases=checked(stock.purchases+1);
  int completedRuns=stock.completedRuns,knowledge=stock.knowledgeRevision;
  VehicleStockState starterMarket=null;VehicleOffer replacement=null;
  if(starter)
  {
   var costs=Costs.Copy();var values=Values.Copy();
   var source=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(v=>v.spec.id,StringComparer.Ordinal).ToArray();
   var cars=new VehicleGenerationModel[source.Length];
   for(int i=0;i<source.Length;i++){
    cars[i]=VehicleGenerationModel.Capture(source[i]);
    if((i+1)%8==0)yield return "cars/catalogue capture";
   }
   starterMarket=new VehicleStockState{version=oldVersion,seed=seedValue,generation=checked(generation+1),
    purchases=purchases,completedRuns=completedRuns,knowledgeRevision=knowledge,listings=new List<VehicleOffer>()};
   foreach(var stage in GenerateVehicleOffersSteps(catalog,cars,starterMarket,costs,values))yield return stage;
  }
  else if(!seller.used)
  {
   var vehicle=VehicleGenerationModel.Capture(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Single(v=>v.spec.id==seller.model));
   uint replacementSeed=1;
   replacement=Create(catalog,vehicle,seller.model,false,1,0,generation,purchases,seedValue,ref replacementSeed);
  }
  complete(new PreparedVehicleMarketPurchase(index,purchases,replacement,starterMarket));
 }
 public static void AfterRace(PlayerProfile p,MechanicalCatalog c){foreach(var unused in AfterRaceSteps(p,c,false)){} }
 public static IEnumerable<object> AfterRaceSteps(PlayerProfile p,MechanicalCatalog c,bool incremental=true){if(p.firstPurchasePending)yield break;Ensure(p,c);p.vehicleStock.completedRuns++;CartReservations.Expire(p);if(p.vehicleStock.completedRuns%3==0){p.vehicleStock.generation++;foreach(var unused in GenerateSteps(p,c,incremental))yield return unused;}}
 public static System.Collections.IEnumerable WarmNext(PlayerProfile p){
 var cars=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(v=>v.spec.id,StringComparer.Ordinal).ToArray();int generation=p.vehicleStock.generation+1,purchases=p.vehicleStock.purchases+(p.firstPurchasePending?1:0),marketSeed=p.vehicleStock.seed;var catalog=p.catalog;uint seed=(uint)marketSeed^(uint)(generation+1)*2654435761u;if(seed==0)seed=1;
 foreach(var unused in WarmGeneration(catalog,cars,generation,purchases,marketSeed,seed))yield return null;
 }
 static System.Collections.IEnumerable WarmGeneration(MechanicalCatalog c,VehicleDefinition[] cars,int generation,int purchases,int marketSeed,uint seed){
 var scheduled=warmed.GetValue(c,_=>new HashSet<string>());string key=marketSeed+"/"+generation+"/"+seed;if(scheduled.Contains(key))yield break;
 for(int i=0;i<7;i++){var v=cars[(int)(Next(ref seed)*cars.Length)%cars.Length];double health=.58+Next(ref seed)*.39;double km=10000+Next(ref seed)*180000;Create(c,v,"used:"+generation+":"+i,true,health,km,generation,purchases,marketSeed,ref seed,false,true);yield return null;}
 if(scheduled.Count>=8)scheduled.Clear();scheduled.Add(key);
 }
 static double Next(ref uint seed){seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;return seed/(double)uint.MaxValue;}
 static void Generate(PlayerProfile p,MechanicalCatalog c){foreach(var unused in GenerateSteps(p,c,false)){} }
 static IEnumerable<object> GenerateSteps(PlayerProfile p,MechanicalCatalog c,bool incremental){
 p.catalog=c;foreach(var unused in PartsMarket.RefreshSteps(p,incremental))yield return unused;
 var stock=p.vehicleStock;stock.listings.Clear();var cars=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(v=>v.spec.id,StringComparer.Ordinal).ToArray();uint seed=(uint)stock.seed^(uint)(stock.generation+1)*2654435761u;if(seed==0)seed=1;
 if(p.firstPurchasePending){
 // The save seed owns the opening shortlist; browsing and reloading cannot reroll it.
 uint selection;unchecked{selection=(uint)stock.seed^0x85ebca6bu;selection^=selection>>16;selection*=0x7feb352du;selection^=selection>>15;selection*=0x846ca68bu;selection^=selection>>16;}if(selection==0)selection=1;
 var pool=StarterModels.Select(id=>cars.Single(v=>v.spec.id==id)).ToList();
 for(int i=0;i<3;i++){int pick=(int)(Next(ref selection)*pool.Count)%pool.Count;var v=pool[pick];pool.RemoveAt(pick);
 double health=.64+Next(ref selection)*.3,km=45000+Next(ref selection)*170000;
 var offer=Create(c,v,"starter:"+v.spec.id,true,health,km,0,0,stock.seed,ref selection,true);offer.reputation=0;stock.listings.Add(offer);yield return "cars/starter";}yield break;}

 foreach(var v in cars){stock.listings.Add(Create(c,v,v.spec.id,false,1,0,stock.generation,stock.purchases,stock.seed,ref seed));yield return "cars/offer";}
 // On a cold miss, launch the seven independent inspections before awaiting any result.
 foreach(var unused in WarmGeneration(c,cars,stock.generation,stock.purchases,stock.seed,seed))yield return "cars/inspection preparation";
 if(incremental)while(VehicleAssessmentCache.Pending)yield return "cars/inspection wait";
 for(int i=0;i<7;i++){var v=cars[(int)(Next(ref seed)*cars.Length)%cars.Length];double health=.58+Next(ref seed)*.39;double km=10000+Next(ref seed)*180000;stock.listings.Add(Create(c,v,"used:"+stock.generation+":"+i,true,health,km,stock.generation,stock.purchases,stock.seed,ref seed));yield return "cars/offer";}
 }
 sealed class PendingVehicleAssessment {internal VehicleOffer Offer;internal System.Threading.Tasks.Task<VehicleAssessmentCache.Result> Task;internal double Spread;internal int BasePrice;}
 static IEnumerable<object> GenerateVehicleOffersSteps(MechanicalCatalog c,VehicleGenerationModel[] cars,VehicleStockState stock,
     OperatingPolicy costs,ValuationPolicy values)
 {
  uint seed=(uint)stock.seed^(uint)(stock.generation+1)*2654435761u;if(seed==0)seed=1;
  var pending=new List<PendingVehicleAssessment>(7);
  foreach(var v in cars){stock.listings.Add(Create(c,v,v.Id,false,1,0,stock.generation,stock.purchases,stock.seed,ref seed,costs:costs,values:values));yield return "cars/offer";}
  for(int i=0;i<7;i++)
  {
   var v=cars[(int)(Next(ref seed)*cars.Length)%cars.Length];double health=.58+Next(ref seed)*.39;double km=10000+Next(ref seed)*180000;
   var offer=Create(c,v,"used:"+stock.generation+":"+i,true,health,km,stock.generation,stock.purchases,stock.seed,ref seed,deferred:pending);
   stock.listings.Add(offer);yield return "cars/offer";
  }
  var results=System.Threading.Tasks.Task.WhenAll(pending.Select(p=>p.Task));yield return new MarketWorkerWait(results);
  var assessments=results.GetAwaiter().GetResult();
  for(int i=0;i<pending.Count;i++){var assessment=pending[i];var result=assessments[i];assessment.Offer.engineRuns=result.engineRuns;assessment.Offer.drives=result.drives;SetPrice(c,costs,values,assessment.Offer,assessment.BasePrice,assessment.Spread,true);yield return "cars/inspection price";}
 }
 static double UsedHealth(double history,ref uint seed){double roll=Next(ref seed),oldChance=.08+(1-history)*.65;return roll<oldChance?.25+Next(ref seed)*.2:roll<oldChance+.3?.5+Next(ref seed)*.3:.86+Next(ref seed)*.13;}
 static VehicleOffer Create(MechanicalCatalog c,VehicleDefinition v,string id,bool used,double health,double km,int generation,int purchases,int marketSeed,ref uint seed,bool starter=false,bool warm=false)
  =>Create(c,VehicleGenerationModel.Capture(v),id,used,health,km,generation,purchases,marketSeed,ref seed,starter,warm,null);
 static VehicleOffer Create(MechanicalCatalog c,VehicleGenerationModel v,string id,bool used,double health,double km,int generation,int purchases,int marketSeed,ref uint seed,bool starter=false,bool warm=false,List<PendingVehicleAssessment> deferred=null,OperatingPolicy costs=null,ValuationPolicy values=null){
 var wornSlots=new[]{PartCategory.Brakes,PartCategory.Cooling,PartCategory.Exhaust,PartCategory.Tires};
 var memberSlots=new[]{PartCategory.Pistons,PartCategory.PistonRings,PartCategory.Valves,PartCategory.Followers};
 var wornSlot=starter?wornSlots[(int)(Next(ref seed)*wornSlots.Length)%wornSlots.Length]:PartCategory.Brakes;if(starter&&v.Id=="sable")wornSlot=PartCategory.Brakes;
 var wornMemberSlot=starter?(v.Id=="sable"?PartCategory.ValveSeals:memberSlots[(int)(Next(ref seed)*memberSlots.Length)%memberSlots.Length]):PartCategory.Pistons;
 var map=c.Recipe(v.Id);if(used&&!starter&&Next(ref seed)>.55){map[PartCategory.HeadIntake]=c.Id(v.Id,PartCategory.HeadIntake,1);map[PartCategory.Exhaust]=c.Id(v.Id,PartCategory.Exhaust,1);}if(used&&!starter&&Next(ref seed)>.75)map.Remove(PartCategory.Interior);
 var build=c.Resolve(v.Id,map,v.Tune);string identity=marketSeed+"/"+id+"/"+generation+"/"+purchases;
 var offer=new VehicleOffer{listingId=id,model=v.Id,stock=build.tune.Copy(),paint=v.Paint,used=used,disclosureVersion=1,inspected=!used||starter,firstStarter=starter,estimateSeed=(int)seed,mileageKm=Math.Round(km),price=Math.Max(1,v.Price),cataloguePrice=Math.Max(1,v.Price),reputation=v.Reputation,parts=new List<PartInstance>(),fuel=new FuelState{litres=build.spec.fuel.capacityLitres*(used?.35:1)},fluids=FluidState.Full(build.spec.fluids)};
 if(used)offer.fluids.oilCondition=starter?.9:.55+Next(ref seed)*.4;
 foreach(var entry in map){var d=c.Find(entry.Value);double h=PartSemantics.Wears(d.category)?(used?UsedHealth(health,ref seed):1):1;if(starter&&PartSemantics.Wears(d.category))h=d.category==wornSlot?.3+Next(ref seed)*.1:.55+Next(ref seed)*.43;if(starter&&d.category!=wornSlot&&MechanicalCatalog.EngineSlot(d.category)&&PartSemantics.Wears(d.category))h=v.Id=="sable"?.98+Next(ref seed)*.015:.9+Next(ref seed)*.08;if(starter&&d.category==PartCategory.Clutch)h=Math.Max(h,.95);var part=new PartInstance{instanceId=identity+"/"+entry.Key,definitionId=d.id,slot=entry.Key.ToString(),condition=new ComponentCondition{health=(float)h,distanceM=km*1000,runningSeconds=km/45*3600}};EngineElements.Ensure(build.spec,d,part);ClutchHardware.Ensure(d,part.condition);if(d.category==PartCategory.Tires){TireDynamics.SeedNew(part.condition);for(int i=0;i<4;i++){var tire=part.condition.tires[i];tire.id=part.instanceId+"/tire/"+i;tire.definitionId=d.id;}}if(used&&part.condition.elements.Length>0&&d.category!=PartCategory.Tires){
 for(int i=0;i<part.condition.elements.Length;i++)part.condition.elements[i].health=(float)(starter?DragMath.Clamp(h+(Next(ref seed)-.5)*.05,.25,.995):UsedHealth(health,ref seed));
 if(starter&&d.category==wornMemberSlot)part.condition.elements[(int)(Next(ref seed)*part.condition.elements.Length)%part.condition.elements.Length].health=(float)(.3+Next(ref seed)*.1);
 part.condition.health=part.condition.elements.Average(e=>e.health);
 }
 if(used&&d.category==PartCategory.Tires){for(int i=0;i<4;i++)part.condition.tires[i].health=(float)(starter?DragMath.Clamp(h+(Next(ref seed)-.5)*.18,.3,.98):UsedHealth(health,ref seed));TireDynamics.SyncSummary(part.condition);}
 offer.parts.Add(part);}
 if(used&&!starter){
 double roll=Next(ref seed);offer.historyNotes.Add(roll<.28?"Repeated high-load use":roll<.55?"Neglected maintenance":roll<.75?"Previous overheating":"Routine road use");
 offer.fuel.litres=build.spec.fuel.capacityLitres*(.03+Next(ref seed)*.82);
 offer.fluids.oilLitres=build.spec.fluids.oilCapacityLitres*(.25+Next(ref seed)*.75);
 offer.fluids.coolantLitres=build.spec.fluids.coolantCapacityLitres*(.25+Next(ref seed)*.75);
 if(roll<.28){var categories=new[]{PartCategory.Brakes,PartCategory.Driveshaft,PartCategory.Clutch,PartCategory.OilPump,PartCategory.Pistons};var category=categories[(int)(Next(ref seed)*categories.Length)%categories.Length];var damaged=offer.parts.Single(p=>p.slot==category.ToString());damaged.condition.failed=true;damaged.condition.health=.15f;damaged.condition.failureReason=category==PartCategory.Pistons?"Previous engine seizure":"Unrepaired "+PartSemantics.Friendly(category.ToString())+" failure";damaged.condition.stressExposure=1500;foreach(var e in damaged.condition.elements){e.health=0;if(category==PartCategory.Pistons){e.fault=ElementFault.Seized;e.severity=1;}}}
 else if(roll<.55){var cooling=offer.parts.Single(p=>p.slot=="Cooling");cooling.condition.leakSeverity=.35+Next(ref seed)*.45;cooling.condition.lastService="Leak left unrepaired";}
 else if(roll<.75){var rings=offer.parts.Single(p=>p.slot=="PistonRings");rings.condition.elements[0].fault=ElementFault.CompressionLeak;rings.condition.elements[0].severity=.55f;rings.condition.stressExposure=1000;}
 }
 if(starter)offer.historyNotes.Add("Documented starter service; clutch replaced");
 offer.reportedCondition=VehicleInspection.Overall(c,offer);
 TireFitments.Capture(build.spec,offer.parts,c);
 if(!used||starter)offer.engineRuns=offer.drives=true;else if(warm)VehicleAssessmentCache.Prepare(c,offer,build);else if(deferred==null)VehicleInspection.Assess(c,offer,build);
 // Exact condition/history floor prevents instant part-out profit. Deal spread varies above it.
 double spread=starter?1:used?1.02+Next(ref seed)*.24:1;if(warm)return offer;
 if(deferred!=null&&used&&!starter){deferred.Add(new PendingVehicleAssessment{Offer=offer,Task=VehicleAssessmentCache.StartCaptured(offer,build),Spread=spread,BasePrice=v.Price});offer.price=1;return offer;}
 SetPrice(c,costs??Costs,values??Values,offer,v.Price,spread,used);return offer;
 }
 static void SetPrice(MechanicalCatalog c,OperatingPolicy costs,ValuationPolicy values,VehicleOffer offer,int basePrice,double spread,bool used)
 {offer.price=1;int floor=PaidEconomy.DealerPrice(c,costs,values,offer);offer.price=(int)Math.Ceiling(Math.Max(floor,basePrice*(used?(offer.drives?.72:.35):1))*spread);}
 public static string Validate(PlayerProfile p,MechanicalCatalog c)
 {
     if(VehicleListingsValidationProof.TryValidate(p,c,out var cached))return cached;
     VehicleListingsValidationProof.RecordCoreRun();
     // An owner with a ready catalogue can seed both consumers with one
     // execution of the same read-only listing rules. Keep public catalogue
     // lookup and index publication behavior.
     bool shareValidation = p != null && ReferenceEquals(p.catalog, c) &&
         MarketCatalogLayout.TryCaptureReadyContentToken(c, out _);
     using var reader = CartApplyCatalogReaders.Live(c);
     string result = shareValidation ? ValidateReadOnly(p, reader) : ValidateCore(p, reader);
     if(result==null)VehicleListingsValidationProof.StoreValid(p,c,shareValidation);
     return result;
 }

 static string ValidateReadOnly(PlayerProfile p, ICartCatalogRead reader)
     => ValidateCore(p, reader, OrderedCartQueryProjection.ValidateConditionForQuery, VehicleInspection.ValidateForQuery);

 internal static string ValidateForQuery(PlayerProfile p,ICartCatalogRead explicitCatalog)
 {
     VehicleListingsValidationProof.RecordTypedCoreRun();
     return ValidateReadOnly(p, explicitCatalog);
 }
 internal static string ValidateForQuery(PlayerProfile p,ICartCatalogRead explicitCatalog,
     ICartCatalogRead profileCatalog,CartQueryOperationScope trustedScope)
 {
     using var measure=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.VehicleListings);
     if(trustedScope==null||!trustedScope.TryGetTrustedVehicleListingsSource(p,explicitCatalog,profileCatalog,out var source))
         return ValidateForQuery(p,explicitCatalog);
     if (VehicleListingsValidationProof.TryValidateTyped(p, source, trustedScope.PublishTypedVehicleListingsProof)) return null;
     VehicleListingsValidationProof.RecordTypedCoreRun();
     string result=ValidateReadOnly(p, explicitCatalog);
     if (result == null && !VehicleListingsValidationProof.StoreValidTyped(p, source) &&
         trustedScope.PublishTypedVehicleListingsProof &&
         trustedScope.TryGetTrustedVehicleListingsSource(p, explicitCatalog, profileCatalog, out var current) &&
         ReferenceEquals(source, current))
         VehicleListingsValidationProof.StoreValid(p, source, typedValidated: true, inventoryOnly: true);
     return result;
 }
 static string ValidateCore(PlayerProfile p,ICartCatalogRead explicitCatalog,
     Func<ComponentCondition,string> validateCondition=null,
     Func<VehicleOffer,string> validateDisclosure=null)
 {
     using var measure=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.VehicleListingCore);
     var error=ValidateMarketHeader(p.vehicleStock,p.firstPurchasePending);
     if(error!=null)return error;
     var ids=new HashSet<string>();
     var components=new HashSet<string>(p.parts.Select(i=>i.instanceId));
     foreach(var offer in p.vehicleStock.listings)
     {
         error=ValidateOffer(offer,explicitCatalog,ids,components,validateCondition,validateDisclosure);
         if(error!=null)return error;
     }
     return null;
 }

 internal static string ValidateMarketHeader(VehicleStockState stock,bool firstPurchasePending)
 {
     if(stock==null||stock.version!=1||stock.seed==0||stock.generation<0||stock.purchases<0||
         stock.completedRuns<0||stock.knowledgeRevision<0||stock.listings==null||stock.listings.Count>100)
         return "Invalid vehicle market.";
     if(firstPurchasePending&&(stock.listings.Count!=3||stock.listings.Any(o=>o==null||!o.firstStarter)))
         return "Initial market must contain the three fully disclosed starter choices.";
     return null;
 }

 internal static string ValidateReadOnlyOffer(VehicleOffer offer,ICartCatalogRead catalog,
     HashSet<string> ids,HashSet<string> components)
     => ValidateOffer(offer,catalog,ids,components,OrderedCartQueryProjection.ValidateConditionForQuery,
         VehicleInspection.ValidateForQuery);

 static string ValidateOffer(VehicleOffer offer,ICartCatalogRead catalog,HashSet<string> ids,HashSet<string> components,
     Func<ComponentCondition,string> validateCondition,Func<VehicleOffer,string> validateDisclosure)
 {
     if(offer==null||string.IsNullOrEmpty(offer.listingId)||!ids.Add(offer.listingId)||offer.price<=0||
         offer.cataloguePrice<0||offer.reputation<0||offer.stock==null||offer.parts==null||offer.fuel==null||
         offer.fluids==null||!MechanicsSchema.Finite(offer.mileageKm)||offer.mileageKm<0)
         return "Invalid vehicle listing.";
     var disclosureValidator=validateDisclosure??VehicleInspection.Validate;
     string disclosureError=disclosureValidator(offer);
     if(disclosureError!=null)return disclosureError;
     var spec=catalog.Spec(offer.model);
     var map=new Dictionary<PartCategory,string>();
     foreach(var part in offer.parts)
     {
         var definition=catalog.FindDefinition(part.definitionId);
         if(definition==null||!catalog.Fits(spec,definition)||!components.Add(part.instanceId)||
             (validateCondition==null?part.condition.Validate():validateCondition(part.condition))!=null||
             (part.condition.elements??Array.Empty<EngineElement>()).Any(e=>!EngineElements.FaultAllowed(definition.category,e))||
             map.ContainsKey(definition.category))
             return "Invalid listing component identity/fitment/condition.";
         map.Add(definition.category,definition.id);
     }
     var build=catalog.Resolve(offer.model,map,offer.stock);
     return !build.Drivable||offer.fuel.Validate(build.spec.fuel)!=null||offer.fluids.Validate(build.spec.fluids)!=null
         ? "Invalid listing build/resources." : null;
 }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
 internal static long ValidationProofHitsForChecks=>VehicleListingsValidationProof.ProofHitsForChecks;
 internal static long ValidationCoreRunsForChecks=>VehicleListingsValidationProof.CoreRunsForChecks;
 internal static long TypedValidationProofHitsForChecks=>VehicleListingsValidationProof.TypedProofHitsForChecks;
 internal static long TypedValidationCoreRunsForChecks=>VehicleListingsValidationProof.TypedCoreRunsForChecks;
 internal static bool DirectProofMatchesForChecks(PlayerProfile p,MechanicalCatalog c)=>VehicleListingsValidationProof.DirectMatchesForChecks(p,c);
 internal static string ValidateWithoutProofForChecks(PlayerProfile p,MechanicalCatalog c)=>ValidateCore(p,CartApplyCatalogReaders.Live(c));
 internal static string ValidateForQueryWithoutProofForChecks(PlayerProfile p,ICartCatalogRead reader)=>ValidateReadOnly(p,reader);
#endif
 }
}
