using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    internal sealed class IndividualMemberActiveHoldWitness
    {
        internal readonly int SupplyOrdinal,Generation,Units;
        internal readonly string DefinitionId;
        internal IndividualMemberActiveHoldWitness(int ordinal,string definitionId,int generation,int units)
        {SupplyOrdinal=ordinal;DefinitionId=definitionId;Generation=generation;Units=units;}
    }

    internal sealed class IndividualMemberPurchaseEvidence
    {
        internal readonly string DefinitionId,NewMemberId;
        internal readonly bool IsPreview;
        internal readonly int MemberCount,BasePrice,CashBefore,CashAfter,ShelfOrdinal,ShelfUnits,ShelfDeliveryPercent,EffectiveAvailableUnits;
        internal readonly long MarketGeneration,VehicleStockGeneration;
        internal readonly CartApplyQuote Quote;
        internal readonly CartApplySupplyDelta[] StockDeltas,HoldDeltas;
        internal readonly string[] ShelfDefinitions;
        internal readonly IndividualMemberActiveHoldWitness[] ActiveHolds;

        internal IndividualMemberPurchaseEvidence(string definitionId,string newMemberId,int memberCount,int basePrice,
            int cashBefore,int cashAfter,CartApplyQuote quote,CartApplySupplyDelta[] stockDeltas,
            CartApplySupplyDelta[] holdDeltas,long marketGeneration,long vehicleStockGeneration,
            int shelfOrdinal,int shelfUnits,int shelfDeliveryPercent,IEnumerable<string> shelfDefinitions,
            int effectiveAvailableUnits,IndividualMemberActiveHoldWitness[] activeHolds,bool isPreview)
        {
            DefinitionId=definitionId;NewMemberId=newMemberId;MemberCount=memberCount;BasePrice=basePrice;
            CashBefore=cashBefore;CashAfter=cashAfter;Quote=quote;
            StockDeltas=stockDeltas==null?Array.Empty<CartApplySupplyDelta>():(CartApplySupplyDelta[])stockDeltas.Clone();
            HoldDeltas=holdDeltas==null?Array.Empty<CartApplySupplyDelta>():(CartApplySupplyDelta[])holdDeltas.Clone();
            MarketGeneration=marketGeneration;VehicleStockGeneration=vehicleStockGeneration;
            ShelfOrdinal=shelfOrdinal;ShelfUnits=shelfUnits;ShelfDeliveryPercent=shelfDeliveryPercent;
            ShelfDefinitions=shelfDefinitions?.ToArray()??Array.Empty<string>();EffectiveAvailableUnits=effectiveAvailableUnits;
            ActiveHolds=activeHolds==null?Array.Empty<IndividualMemberActiveHoldWitness>():(IndividualMemberActiveHoldWitness[])activeHolds.Clone();
            IsPreview=isPreview;
        }
    }

    // A small prepared member move. CartApplyWorkingSet provides the established
    // domain transition rules while keeping edits detached until Apply.
    internal sealed class IndividualMemberInstallation
    {
        readonly PlayerProfile owner;
        readonly string carId, engineId, partId;
        readonly PartInstance livePart;
        readonly PartInstance beforePart, afterPart;
        readonly OwnedCar car;
        readonly EngineAssemblyInstance engine;
        readonly SlotBinding[] carBindings;
        readonly SlotBinding[] engineBindings;
        readonly string chassisId, engineAssemblyId, garageJobId;
        readonly string engineParentVehicleId, engineStorageId, engineVehicleDefinitionId;
        readonly int carOrder, engineOrder, partOrder;
        readonly LooseEngineElement[] consumed;
        readonly LooseEngineElement[] consumedBefore;
        readonly int[] consumedOrder;
        readonly LooseEngineElement[] returned;
        readonly List<LooseEngineElement> liveUnits;
        readonly List<PartInstance> liveParts;
        readonly List<OwnedCar> liveCars;
        readonly List<EngineAssemblyInstance> liveEngines;
        readonly InstalledBuild liveInstalled;
        readonly List<SlotBinding> liveCarBindings, liveEngineBindings;
        bool applied;

        internal OwnedCar Car => car;
        internal EngineAssemblyInstance Engine => engine;
        internal PartInstance LivePart => livePart;
        internal PartInstance BeforePart => beforePart.Copy();
        internal PartInstance AfterPart => afterPart.Copy();
        internal IReadOnlyList<LooseEngineElement> Consumed => Array.AsReadOnly((LooseEngineElement[])consumed.Clone());
        internal IReadOnlyList<LooseEngineElement> Returned => Array.AsReadOnly(returned.Select(CopyUnit).ToArray());
        internal readonly IndividualMemberPurchaseEvidence Purchase;

        IndividualMemberInstallation(PlayerProfile owner, OwnedCar car, EngineAssemblyInstance engine,
            PartInstance livePart, PartInstance beforePart, PartInstance afterPart,
            LooseEngineElement[] consumed, int[] consumedOrder, LooseEngineElement[] returned,
            IndividualMemberPurchaseEvidence purchase=null)
        {
            if((car==null)==(engine==null))throw new ArgumentException("A member move must have exactly one owning car or stored engine.");
            this.owner=owner;this.car=car;this.engine=engine;this.livePart=livePart;
            this.beforePart=beforePart;this.afterPart=afterPart;this.consumed=consumed;
            this.consumedOrder=consumedOrder;this.returned=returned;Purchase=purchase;liveUnits=owner.looseEngineElements;
            carId=car?.instanceId;engineId=engine?.instanceId;partId=livePart.instanceId;
            carOrder=car==null?-1:owner.cars.FindIndex(x=>ReferenceEquals(x,car));
            engineOrder=engine==null?-1:owner.engines.FindIndex(x=>ReferenceEquals(x,engine));
            partOrder=owner.parts.FindIndex(x=>ReferenceEquals(x,livePart));
            carBindings=car?.installed?.slots?.Select(CloneBinding).ToArray();
            engineBindings=engine?.slots?.Select(CloneBinding).ToArray();
            chassisId=car?.chassisId;engineAssemblyId=car?.engineAssemblyId;garageJobId=car?.garageJobId;
            engineParentVehicleId=engine?.parentVehicleId;engineStorageId=engine?.storageId;engineVehicleDefinitionId=engine?.vehicleDefinitionId;
            this.consumedOrder=consumedOrder;
            consumedBefore=consumed.Select(CopyUnit).ToArray();
            liveParts=owner.parts;liveCars=owner.cars;liveEngines=owner.engines;liveInstalled=car?.installed;
            liveCarBindings=car?.installed?.slots;liveEngineBindings=engine?.slots;
        }

        internal static IndividualMemberInstallation PrepareCar(PlayerProfile owner,string carId,string unitId,string position)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            if(owner.catalog==null||owner.parts==null||owner.looseEngineElements==null||owner.cars==null||owner.engines==null||owner.runCheckpoints==null)
                throw new InvalidOperationException("Installed member inventory is unavailable.");
            if(string.IsNullOrEmpty(position))throw new InvalidOperationException("Choose an installed member position.");
            var car=owner.cars.Find(value=>value!=null&&value.instanceId==carId)
                ??throw new InvalidOperationException("Owned car no longer exists.");
            var liveUnit=owner.looseEngineElements.Find(value=>value?.element!=null&&value.element.id==unitId)
                ??throw new InvalidOperationException("Loose member no longer exists.");
            int unitOrder=owner.looseEngineElements.FindIndex(value=>ReferenceEquals(value,liveUnit));
            var livePart=FindCarTarget(owner,car,liveUnit,position);
            var before=livePart.Copy();
            using(var state=new CartApplyWorkingSet(owner))
            {
                InventoryUnits.InstallUnit(state,carId,liveUnit,CartApplyIdentityRef.Existing(unitId),position,-1,0,
                    PartMoveMemberPolicy.ProjectionRequireExisting,false,true);
                var after=state.FindPart(CartApplyIdentityRef.Existing(livePart.instanceId));
                if(after==null)throw new InvalidOperationException("Installed component changed while preparing the member move.");
                var delta=FindUnitDelta(owner,state,unitId);
                if(!delta.consumed.SequenceEqual(new[]{liveUnit},ReferenceEqualityComparer<LooseEngineElement>.Instance))
                    throw new InvalidOperationException("The member transition did not consume the selected physical unit.");
                return new IndividualMemberInstallation(owner,car,null,livePart,before,after.Copy(),
                    new[]{liveUnit},new[]{unitOrder},delta.returned);
            }
        }

        internal static IndividualMemberInstallation PrepareTires(PlayerProfile owner,string carId,IReadOnlyList<TireSwapAssignment> selections)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            var requests=selections?.ToArray()??Array.Empty<TireSwapAssignment>();
            if(requests.Length<1||requests.Length>4||requests.Any(x=>x==null||x.corner<0||x.corner>3||string.IsNullOrEmpty(x.unitId))||
                requests.Select(x=>x.corner).Distinct().Count()!=requests.Length||requests.Select(x=>x.unitId).Distinct(StringComparer.Ordinal).Count()!=requests.Length)
                throw new InvalidOperationException("Each physical tire and corner may appear only once in the swap.");
            if(owner.catalog==null||owner.looseEngineElements==null||owner.parts==null||owner.cars==null||owner.engines==null||owner.runCheckpoints==null)
                throw new InvalidOperationException("Installed tire inventory is unavailable.");
            if(owner.runCheckpoints.Any(run=>run==null||!run.settled))throw new InvalidOperationException("Finish or close the active race before swapping tires.");
            var car=owner.cars.Find(value=>value?.instanceId==carId)??throw new InvalidOperationException("Owned car no longer exists.");
            var binding=car.installed?.slots?.Find(value=>value?.slot==PartCategory.Tires.ToString());
            var livePart=binding==null?null:owner.parts.Find(value=>value?.instanceId==binding.partInstanceId);
            if(livePart==null)throw new InvalidOperationException("Install a complete tire set before swapping individual tires.");
            var inputs=new LooseEngineElement[requests.Length];var orders=new int[requests.Length];
            for(int i=0;i<requests.Length;i++)
            {
                var request=requests[i];var unit=owner.looseEngineElements.Find(value=>value?.element?.id==request.unitId);
                var definition=unit==null?null:owner.catalog.Find(unit.definitionId);
                if(unit==null||!unit.tireUnit||unit.tire==null||unit.tire.Validate()!=null||unit.element==null||
                    (!string.IsNullOrEmpty(unit.tire.id)&&unit.tire.id!=unit.element.id)||definition==null||definition.category!=PartCategory.Tires||
                    !owner.catalog.Fits(owner.catalog.Spec(car.vehicleId),definition))
                    throw new InvalidOperationException("Stored tire is missing, damaged in the inventory data, or incompatible with this car.");
                inputs[i]=unit;orders[i]=owner.looseEngineElements.FindIndex(value=>ReferenceEquals(value,unit));
            }
            var before=livePart.Copy();
            using(var state=new CartApplyWorkingSet(owner))
            {
                foreach(var request in requests.OrderBy(value=>value.corner))
                {
                    var unit=inputs.First(value=>value.element.id==request.unitId);
                    InventoryUnits.InstallUnit(state,carId,unit,CartApplyIdentityRef.Existing(request.unitId),"tire:"+request.corner,-1,0,
                        PartMoveMemberPolicy.ProjectionRequireExisting);
                }
                var after=state.FindPart(CartApplyIdentityRef.Existing(livePart.instanceId));
                if(after==null)throw new InvalidOperationException("Fitted tire set changed while preparing the corner swap.");
                var delta=FindUnitDelta(owner,state,null);
                if(delta.consumed.Length!=inputs.Length||inputs.Any(input=>!delta.consumed.Contains(input,ReferenceEqualityComparer<LooseEngineElement>.Instance)))
                    throw new InvalidOperationException("The tire transition did not consume the selected physical units.");
                return new IndividualMemberInstallation(owner,car,null,livePart,before,after.Copy(),inputs,orders,delta.returned);
            }
        }

        internal static IndividualMemberInstallation PrepareStored(PlayerProfile owner,string engineId,string partId,string memberId,string unitId)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            if(owner.catalog==null||owner.engines==null||owner.cars==null||owner.parts==null||owner.looseEngineElements==null||owner.runCheckpoints==null)
                throw new InvalidOperationException("Stored engine inventory is unavailable.");
            var engine=owner.engines.Find(value=>value?.instanceId==engineId)??throw new InvalidOperationException("Stored engine no longer exists.");
            if(!string.IsNullOrEmpty(engine.parentVehicleId))throw new InvalidOperationException("Detach the engine before editing its stored assembly.");
            var binding=engine.slots?.FirstOrDefault(value=>value?.partInstanceId==partId)
                ??throw new InvalidOperationException("Stored component changed; refresh the selection.");
            var livePart=owner.parts.Find(value=>value?.instanceId==partId);
            if(livePart==null||livePart.location!=PartLocation.Assembly||livePart.ownerId!=engineId||livePart.slot!=binding.slot)
                throw new InvalidOperationException("Stored component placement is inconsistent.");
            var unit=owner.looseEngineElements.Find(value=>value?.element?.id==unitId)
                ??throw new InvalidOperationException("Loose member no longer exists.");
            int unitOrder=owner.looseEngineElements.FindIndex(value=>ReferenceEquals(value,unit));
            var before=livePart.Copy();
            using(var state=new CartApplyWorkingSet(owner))
            {
                EngineElementService.ReplaceStoredMember(state,engine,livePart,memberId,unit,CartApplyIdentityRef.Existing(unitId));
                var after=state.FindPart(CartApplyIdentityRef.Existing(partId));
                if(after==null)throw new InvalidOperationException("Stored component changed while preparing the member swap.");
                var delta=FindUnitDelta(owner,state,unitId);
                if(!delta.consumed.SequenceEqual(new[]{unit},ReferenceEqualityComparer<LooseEngineElement>.Instance))
                    throw new InvalidOperationException("The member transition did not consume the selected physical unit.");
                return new IndividualMemberInstallation(owner,null,engine,livePart,before,after.Copy(),
                    new[]{unit},new[]{unitOrder},delta.returned);
            }
        }

        // Called only after the player confirms a purchase. The generated member
        // identity is retained by this prepared move across writer retries.
        internal static IndividualMemberInstallation PrepareStoredPurchase(PlayerProfile owner,string engineId,
            string partId,string memberId,int expectedPrice,bool previewOnly=false)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            if(owner.catalog==null||owner.engines==null||owner.cars==null||owner.parts==null||owner.looseEngineElements==null||
                owner.inventory?.market?.parts==null||owner.vehicleStock==null||owner.runCheckpoints==null)
                throw new InvalidOperationException("Stored engine inventory is unavailable.");
            if(owner.inventory.market.generation!=owner.vehicleStock.generation)
                throw new InvalidOperationException("Parts market changed; request a new quote.");
            var engine=owner.engines.Find(value=>value?.instanceId==engineId)
                ??throw new InvalidOperationException("Stored engine no longer exists.");
            if(!string.IsNullOrEmpty(engine.parentVehicleId))
                throw new InvalidOperationException("Detach the engine before editing its stored assembly.");
            var binding=engine.slots?.FirstOrDefault(value=>value?.partInstanceId==partId)
                ??throw new InvalidOperationException("Stored component changed; refresh the selection.");
            var livePart=owner.parts.Find(value=>value?.instanceId==partId);
            if(livePart==null||livePart.location!=PartLocation.Assembly||livePart.ownerId!=engineId||livePart.slot!=binding.slot)
                throw new InvalidOperationException("Stored component placement is inconsistent.");
            if(livePart.condition?.elements==null||livePart.condition.elements.Length==0)
                throw new InvalidOperationException("Stored component changed; refresh the quote.");
            var before=livePart.Copy();
            using(var state=previewOnly?new CartApplyWorkingSet(owner):CartApplyWorkingSet.OpenPayment(owner))
            {
                state.SetUsingCartReservation(false);
                var part=state.FindPart(CartApplyIdentityRef.Existing(partId))
                    ??throw new InvalidOperationException("Stored component changed; refresh the quote.");
                var old=part.condition?.elements?.FirstOrDefault(value=>value?.id==memberId)
                    ??throw new InvalidOperationException("Individual component changed; refresh the quote.");
                var definition=state.Catalog.FindDefinition(part.definitionId);
                if(definition==null||!EngineElements.Supported(definition.category)||
                    definition.category==PartCategory.Wheels||definition.category==PartCategory.Tires)
                    throw new InvalidOperationException("This stored member cannot be replaced individually.");
                int count=part.condition.elements.Length;
                int basePrice=InventoryPricing.NewUnit(definition,count);
                var quote=state.Supply.Quote(definition,count,true);
                if(quote.Cost!=expectedPrice)
                    throw new InvalidOperationException("Individual component price or delivery changed; request a new quote.");
                int cashBefore=state.Cash;
                if(cashBefore<quote.Cost)throw new InvalidOperationException("Insufficient cash for this individual component.");
                if(!state.TryReadPaymentStockSource(definition.id,out var shelf,true))
                    throw new InvalidOperationException("Individual component stock changed; request a new quote.");
                if(shelf.Ordinal>=owner.inventory.market.parts.Count)
                    throw new InvalidOperationException("Individual component shelf changed; request a new quote.");
                var shelfRow=shelf.Ordinal<0?null:owner.inventory.market.parts[shelf.Ordinal];
                if(shelf.Ordinal>=0&&(shelfRow==null||shelfRow.units!=shelf.Units||shelfRow.deliveryPercent!=shelf.DeliveryPercent))
                    throw new InvalidOperationException("Individual component shelf changed; request a new quote.");
                int effectiveAvailable=state.EffectiveUnreservedPaymentAvailability(definition.id);
                var shelfDefinitions=shelfRow?.definitions?.ToArray()??Array.Empty<string>();
                var activeHolds=ActiveHoldWitnesses(owner,definition.id,shelfDefinitions);
                CartApplyConsumeReceipt receipt=null;
                if(!previewOnly)
                {
                    receipt=state.Supply.Consume(definition,count,true);
                    if(!SameQuote(quote,receipt.Quote)||receipt.Quote.Cost!=expectedPrice||receipt.HoldDeltas.Length!=0)
                        throw new InvalidOperationException("Individual component supply changed; request a new quote.");
                }
                int cashAfter=checked(cashBefore-quote.Cost);
                if(!previewOnly)state.Cash=cashAfter;

                var allocated=state.Identities.Allocate("element",-1,0,"stored-member/purchased");
                var element=EngineElements.Create(definition.category);
                element.id=allocated.DomainFieldValue;element.definitionId=definition.id;element.role=old.role;
                element.cylinder=old.cylinder;element.valve=old.valve;
                var unit=new LooseEngineElement{definitionId=definition.id,unitPrice=basePrice,element=element};
                state.AppendUnit(unit);
                EngineElementService.ReplaceStoredMember(state,engine,livePart,memberId,unit,allocated.Identity);
                var after=state.FindPart(CartApplyIdentityRef.Existing(partId));
                if(after==null)throw new InvalidOperationException("Stored component changed while preparing the member purchase.");
                var delta=FindUnitDelta(owner,state,null);
                var purchase=new IndividualMemberPurchaseEvidence(definition.id,element.id,count,basePrice,cashBefore,
                    cashAfter,quote,receipt?.StockDeltas,receipt?.HoldDeltas,owner.inventory.market.generation,
                    owner.vehicleStock.generation,shelf.Ordinal,shelf.Units,shelf.DeliveryPercent,shelfDefinitions,
                    effectiveAvailable,activeHolds,previewOnly);
                return new IndividualMemberInstallation(owner,null,engine,livePart,before,after.Copy(),
                    Array.Empty<LooseEngineElement>(),Array.Empty<int>(),delta.returned,purchase);
            }
        }

        static bool SameQuote(CartApplyQuote a,CartApplyQuote b)
            =>a!=null&&b!=null&&a.Cost==b.Cost&&a.Fee==b.Fee&&a.LocalUnits==b.LocalUnits&&a.ExpressUnits==b.ExpressUnits;

        internal static IndividualMemberActiveHoldWitness[] ActiveHoldWitnesses(PlayerProfile profile,string definitionId,string[] shelfDefinitions)
        {
            if(!CartReservations.Active(profile))return Array.Empty<IndividualMemberActiveHoldWitness>();
            var supply=profile.inventory.cart?.supply
                ??throw new InvalidOperationException("Active cart supply reservations are unavailable.");
            var aliases=new HashSet<string>(shelfDefinitions??Array.Empty<string>(),StringComparer.Ordinal);
            var result=new List<IndividualMemberActiveHoldWitness>();
            for(int i=0;i<supply.Count;i++)
            {
                var hold=supply[i];
                if(hold!=null&&hold.generation==profile.inventory.market.generation&&
                    (hold.definitionId==definitionId||aliases.Contains(hold.definitionId)))
                    result.Add(new IndividualMemberActiveHoldWitness(i,hold.definitionId,hold.generation,hold.units));
            }
            return result.ToArray();
        }

        static bool SameActiveHolds(IndividualMemberActiveHoldWitness[] expected,IndividualMemberActiveHoldWitness[] actual)
        {
            expected=expected??Array.Empty<IndividualMemberActiveHoldWitness>();
            actual=actual??Array.Empty<IndividualMemberActiveHoldWitness>();
            if(expected.Length!=actual.Length)return false;
            for(int i=0;i<expected.Length;i++)
                if(expected[i].SupplyOrdinal!=actual[i].SupplyOrdinal||expected[i].DefinitionId!=actual[i].DefinitionId||
                    expected[i].Generation!=actual[i].Generation||expected[i].Units!=actual[i].Units)return false;
            return true;
        }

        internal bool MatchesTopology(PlayerProfile candidate)
        {
            if(applied||!ReferenceEquals(candidate,owner)||!ReferenceEquals(candidate.parts,liveParts)||
                !ReferenceEquals(candidate.looseEngineElements,liveUnits)||!ReferenceEquals(candidate.cars,liveCars)||!ReferenceEquals(candidate.engines,liveEngines)||candidate.runCheckpoints==null||
                candidate.runCheckpoints.Any(run=>run==null||!run.settled)||partOrder<0||partOrder>=candidate.parts.Count||
                !ReferenceEquals(candidate.parts[partOrder],livePart)||!SamePart(livePart,beforePart))return false;
            if(Purchase!=null&&!MatchesPurchase(candidate,Purchase))return false;
            if(car!=null)
            {
                if(candidate.cars==null||carOrder<0||carOrder>=candidate.cars.Count||!ReferenceEquals(candidate.cars[carOrder],car)||
                    car.instanceId!=carId||car.chassisId!=chassisId||car.engineAssemblyId!=engineAssemblyId||car.garageJobId!=garageJobId||
                    car.engineRebuild?.active==true||!ReferenceEquals(car.installed,liveInstalled)||!ReferenceEquals(car.installed?.slots,liveCarBindings)||
                    !BindingsEqual(car.installed?.slots,carBindings))return false;
            }
            if(engine!=null)
            {
                if(candidate.engines==null||engineOrder<0||engineOrder>=candidate.engines.Count||!ReferenceEquals(candidate.engines[engineOrder],engine)||
                    engine.instanceId!=engineId||engine.parentVehicleId!=engineParentVehicleId||engine.storageId!=engineStorageId||
                    engine.vehicleDefinitionId!=engineVehicleDefinitionId||!string.IsNullOrEmpty(engine.parentVehicleId)||
                    !ReferenceEquals(engine.slots,liveEngineBindings)||
                    !BindingsEqual(engine.slots,engineBindings))return false;
            }
            for(int i=0;i<consumed.Length;i++)
            {
                int index=consumedOrder[i];if(index<0||index>=candidate.looseEngineElements.Count||
                    !ReferenceEquals(candidate.looseEngineElements[index],consumed[i])||!SameUnit(consumed[i],consumedBefore[i]))return false;
            }
            return true;
        }

        internal bool MatchesRecoveredPurchase(PlayerProfile candidate)
        {
            if(Purchase==null)return true;
            if(Purchase.IsPreview||candidate==null||candidate.cash!=Purchase.CashAfter||Purchase.HoldDeltas.Length!=0||
                candidate.inventory?.market==null||candidate.vehicleStock==null||
                candidate.inventory.market.generation!=Purchase.MarketGeneration||
                candidate.vehicleStock.generation!=Purchase.VehicleStockGeneration)return false;
            var definition=candidate.catalog?.Find(Purchase.DefinitionId);
            if(definition==null||Purchase.MemberCount!=beforePart.condition.elements.Length||
                Purchase.BasePrice!=InventoryPricing.NewUnit(definition,Purchase.MemberCount))return false;
            using(var state=CartApplyWorkingSet.OpenPayment(candidate))
            {
                if(!state.TryReadPaymentStockSource(Purchase.DefinitionId,out var source,true)||
                    !MatchesRecoveredShelf(candidate,Purchase,source)||
                    !SameActiveHolds(Purchase.ActiveHolds,ActiveHoldWitnesses(candidate,Purchase.DefinitionId,Purchase.ShelfDefinitions)))return false;
            }
            return MatchesAppliedSupplyDeltas(candidate,Purchase);
        }

        static bool MatchesRecoveredShelf(PlayerProfile candidate,IndividualMemberPurchaseEvidence purchase,
            (int Ordinal,int Units,int DeliveryPercent) source)
        {
            if(source.Ordinal!=purchase.ShelfOrdinal||source.DeliveryPercent!=purchase.ShelfDeliveryPercent)return false;
            if(source.Ordinal<0)return purchase.ShelfDefinitions.Length==0&&purchase.ShelfUnits==0;
            var rows=candidate.inventory.market.parts;
            if(rows==null||source.Ordinal>=rows.Count)return false;
            var row=rows[source.Ordinal];
            if(row?.definitions==null||!row.definitions.SequenceEqual(purchase.ShelfDefinitions,StringComparer.Ordinal))return false;
            int expected=purchase.StockDeltas.SelectMany(delta=>delta.Positions.Select(position=>Tuple.Create(delta,position)))
                .Where(value=>value.Item2==purchase.ShelfOrdinal).Select(value=>value.Item1.After)
                .DefaultIfEmpty(purchase.ShelfUnits).First();
            return source.Units==expected;
        }

        static bool MatchesPurchase(PlayerProfile candidate,IndividualMemberPurchaseEvidence purchase)
        {
            if(candidate==null||candidate.cash!=purchase.CashBefore||candidate.catalog==null||
                candidate.inventory?.market==null||candidate.vehicleStock==null||
                candidate.inventory.market.generation!=purchase.MarketGeneration||
                candidate.vehicleStock.generation!=purchase.VehicleStockGeneration||
                purchase.CashAfter!=purchase.CashBefore-purchase.Quote.Cost)return false;
            var definition=candidate.catalog.Find(purchase.DefinitionId);
            if(definition==null||purchase.MemberCount<=0||purchase.BasePrice!=InventoryPricing.NewUnit(definition,purchase.MemberCount))return false;
            using(var state=CartApplyWorkingSet.OpenPayment(candidate))
            {
                state.SetUsingCartReservation(false);
                if(!state.TryReadPaymentStockSource(purchase.DefinitionId,out var source,true)||
                    !MatchesShelf(candidate,purchase,source)||
                    state.EffectiveUnreservedPaymentAvailability(purchase.DefinitionId)!=purchase.EffectiveAvailableUnits||
                    !SameActiveHolds(purchase.ActiveHolds,ActiveHoldWitnesses(candidate,purchase.DefinitionId,purchase.ShelfDefinitions))||
                    purchase.HoldDeltas.Length!=0)return false;
                var quote=state.Supply.Quote(definition,purchase.MemberCount,true);
                if(!SameQuote(purchase.Quote,quote))return false;
                if(purchase.IsPreview)return true;
                var receipt=state.Supply.Consume(definition,purchase.MemberCount,true);
                return SameQuote(purchase.Quote,receipt.Quote)&&
                    SameDeltas(purchase.StockDeltas,receipt.StockDeltas,false)&&receipt.HoldDeltas.Length==0;
            }
        }

        static bool MatchesShelf(PlayerProfile candidate,IndividualMemberPurchaseEvidence purchase,
            (int Ordinal,int Units,int DeliveryPercent) source)
        {
            if(source.Ordinal!=purchase.ShelfOrdinal||source.Units!=purchase.ShelfUnits||
                source.DeliveryPercent!=purchase.ShelfDeliveryPercent)return false;
            if(source.Ordinal<0)return purchase.ShelfDefinitions.Length==0;
            var rows=candidate.inventory.market.parts;
            if(rows==null||source.Ordinal>=rows.Count)return false;
            var row=rows[source.Ordinal];
            return row?.definitions!=null&&row.definitions.SequenceEqual(purchase.ShelfDefinitions,StringComparer.Ordinal);
        }

        static bool MatchesAppliedSupplyDeltas(PlayerProfile candidate,IndividualMemberPurchaseEvidence purchase)
        {
            var market=candidate.inventory.market.parts;
            var holds=candidate.inventory.cart?.supply;
            foreach(var delta in purchase.StockDeltas)
            foreach(int position in delta.Positions)
                if(market==null||position<0||position>=market.Count||market[position]?.units!=delta.After)return false;
            foreach(var delta in purchase.HoldDeltas)
            foreach(int position in delta.Positions)
                if(holds==null||position<0||position>=holds.Count||holds[position]?.units!=delta.After)return false;
            if(purchase.ShelfOrdinal>=0)
            {
                int expected= purchase.StockDeltas.SelectMany(delta=>delta.Positions.Select(position=>Tuple.Create(delta,position)))
                    .Where(value=>value.Item2==purchase.ShelfOrdinal).Select(value=>value.Item1.After)
                    .DefaultIfEmpty(purchase.ShelfUnits).First();
                if(market[purchase.ShelfOrdinal]?.units!=expected)return false;
            }
            return true;
        }

        static bool SameDeltas(CartApplySupplyDelta[] expected,CartApplySupplyDelta[] actual,bool holds)
        {
            var left=(expected??Array.Empty<CartApplySupplyDelta>()).Where(delta=>delta.IsHold==holds)
                .OrderBy(delta=>string.Join(",",delta.Positions),StringComparer.Ordinal).ToArray();
            var right=(actual??Array.Empty<CartApplySupplyDelta>()).Where(delta=>delta.IsHold==holds)
                .OrderBy(delta=>string.Join(",",delta.Positions),StringComparer.Ordinal).ToArray();
            if(left.Length!=right.Length)return false;
            for(int i=0;i<left.Length;i++)
                if(left[i].Before!=right[i].Before||left[i].After!=right[i].After||
                    !left[i].Positions.SequenceEqual(right[i].Positions))return false;
            return true;
        }

        internal void Apply()
        {
            if(Purchase?.IsPreview==true)throw new InvalidOperationException("A purchase preview cannot be published.");
            if(Purchase!=null&&Purchase.HoldDeltas.Length!=0)throw new InvalidOperationException("An individual component purchase cannot consume cart holds.");
            if(!MatchesTopology(owner))throw new InvalidOperationException("The selected member, installed part or owner changed before the move could be applied.");
            var condition=afterPart.condition??throw new InvalidOperationException("Prepared component condition is unavailable.");
            var elements=condition.elements?.Select(element=>element?.Copy()).ToArray();
            var clutch=condition.clutch?.Copy();
            var returnedCopies=returned.Select(CopyUnit).ToArray();
            var removals=(int[])consumedOrder.Clone();
            Array.Sort(removals);
            var marketWrites=new List<Tuple<NewPartStock,int>>();
            if(Purchase!=null)
            {
                foreach(var delta in Purchase.StockDeltas)
                {
                    var positions=delta.Positions;
                    if(positions.Length==0)throw new InvalidOperationException("Prepared market stock rows are unavailable.");
                    foreach(int position in positions)
                    {
                        if(position<0||position>=owner.inventory.market.parts.Count)throw new InvalidOperationException("Prepared market stock rows changed.");
                        var row=owner.inventory.market.parts[position];
                        if(row==null||row.units!=delta.Before)throw new InvalidOperationException("Prepared market stock changed.");
                        marketWrites.Add(Tuple.Create(row,delta.After));
                    }
                }
            }
            int expectedCount=liveUnits.Count-removals.Length+returnedCopies.Length;
            liveUnits.Capacity=Math.Max(liveUnits.Capacity,expectedCount);
            if(livePart.condition==null)throw new InvalidOperationException("Installed component condition is unavailable.");
            if(Purchase!=null)
            {
                foreach(var update in marketWrites)update.Item1.units=update.Item2;
                owner.cash=Purchase.CashAfter;
            }
            CopyConditionInto(livePart.condition,condition,elements,clutch);
            for(int i=removals.Length-1;i>=0;i--)liveUnits.RemoveAt(removals[i]);
            liveUnits.AddRange(returnedCopies);
            applied=true;
        }

        static PartInstance FindCarTarget(PlayerProfile owner,OwnedCar car,LooseEngineElement unit,string position)
        {
            if(car.installed?.slots==null)throw new InvalidOperationException("Install a complete component set before replacing an individual member.");
            var definition=owner.catalog.Find(unit.definitionId);
            if(definition==null)throw new InvalidOperationException("Individual member specification is unavailable.");
            using(var state=new CartApplyWorkingSet(owner))
            {
                var pack=car.installed.slots.Select(slot=>slot==null?null:owner.parts.Find(part=>part?.instanceId==slot.partInstanceId))
                    .FirstOrDefault(part=>definition.category==PartCategory.Tires||definition.category==PartCategory.Wheels
                        ?part?.slot==definition.category.ToString():part?.definitionId==unit.definitionId);
                if(pack==null)throw new InvalidOperationException("Individual replacement needs the same installed specification; use a complete kit to change specification.");
                var part=state.FindPart(CartApplyIdentityRef.Existing(pack.instanceId));
                EngineElement target=null;
                if(definition.category==PartCategory.Tires||definition.category==PartCategory.Wheels)
                {
                    string prefix=definition.category==PartCategory.Tires?"tire:":"wheel:";
                    if(position.StartsWith(prefix,StringComparison.Ordinal)&&int.TryParse(position.Substring(prefix.Length),out int corner)&&corner>=0&&corner<4)
                    {
                        var members=part?.condition?.elements;
                        if(members!=null&&members.Length==4)target=members[corner];
                    }
                }
                else target=part?.condition?.elements?.FirstOrDefault(element=>element?.id==position);
                if(target==null)throw new InvalidOperationException("Individual part is no longer installed.");
                return pack;
            }
        }

        static (LooseEngineElement[] consumed,LooseEngineElement[] returned) FindUnitDelta(PlayerProfile owner,CartApplyWorkingSet state,string selectedId)
        {
            var changes=state.ChangedUnitSnapshots();
            var consumed=changes.Where(change=>change.Deleted&&change.SourceOrdinal>=0&&change.SourceOrdinal<owner.looseEngineElements.Count)
                .Select(change=>owner.looseEngineElements[change.SourceOrdinal])
                .Where(unit=>unit?.element!=null&&(selectedId==null||unit.element.id==selectedId)).ToArray();
            var returned=changes.Where(change=>!change.Deleted&&change.SourceOrdinal<0)
                .OrderBy(change=>change.InsertionOrdinal)
                .Select(change=>state.FindUnitReadOnly(state.OwnedFieldValue(change.Identity)))
                .Where(unit=>unit?.element!=null).Select(CopyUnit).ToArray();
            return(consumed,returned);
        }

        static void CopyConditionInto(ComponentCondition target,ComponentCondition source,EngineElement[] elements,ClutchConditionState clutch)
        {
            target.health=source.health;target.failed=source.failed;target.failureReason=source.failureReason;
            target.runningSeconds=source.runningSeconds;target.distanceM=source.distanceM;target.stressExposure=source.stressExposure;
            target.temperatureC=source.temperatureC;target.slipEnergyJ=source.slipEnergyJ;target.deposits=source.deposits;
            target.leakSeverity=source.leakSeverity;target.adjustmentError=source.adjustmentError;target.serviceWearRemainder=source.serviceWearRemainder;
            target.serviceCount=source.serviceCount;target.reconditionCount=source.reconditionCount;target.lastService=source.lastService;
            target.elements=elements;target.clutch=clutch;
        }
        static SlotBinding CloneBinding(SlotBinding value)=>value==null?null:new SlotBinding{slot=value.slot,partInstanceId=value.partInstanceId};
        static bool BindingsEqual(IList<SlotBinding> actual,SlotBinding[] expected)
        {if(actual==null||expected==null)return actual==null&&expected==null;if(actual.Count!=expected.Length)return false;for(int i=0;i<expected.Length;i++)if(actual[i]?.slot!=expected[i]?.slot||actual[i]?.partInstanceId!=expected[i]?.partInstanceId)return false;return true;}
        static bool SamePart(PartInstance a,PartInstance b)=>a!=null&&b!=null&&a.version==b.version&&a.instanceId==b.instanceId&&a.definitionId==b.definitionId&&a.storageId==b.storageId&&a.location==b.location&&a.ownerId==b.ownerId&&a.slot==b.slot&&SameCondition(a.condition,b.condition);
        static bool SameCondition(ComponentCondition a,ComponentCondition b)
        {if(a==null||b==null)return a==b;if(a.health!=b.health||a.failed!=b.failed||a.failureReason!=b.failureReason||a.runningSeconds!=b.runningSeconds||a.distanceM!=b.distanceM||a.stressExposure!=b.stressExposure||a.temperatureC!=b.temperatureC||a.slipEnergyJ!=b.slipEnergyJ||a.deposits!=b.deposits||a.leakSeverity!=b.leakSeverity||a.adjustmentError!=b.adjustmentError||a.serviceWearRemainder!=b.serviceWearRemainder||a.serviceCount!=b.serviceCount||a.reconditionCount!=b.reconditionCount||a.lastService!=b.lastService||a.clutch?.version!=b.clutch?.version||a.clutch?.oilLitres!=b.clutch?.oilLitres||a.clutch?.oilCondition!=b.clutch?.oilCondition)return false;var x=a.elements??Array.Empty<EngineElement>();var y=b.elements??Array.Empty<EngineElement>();return x.Length==y.Length&&x.Select((e,i)=>SameElement(e,y[i])).All(value=>value);}
        static bool SameElement(EngineElement a,EngineElement b)
        {if(a==null||b==null)return a==b;if(a.GetType()!=b.GetType()||a.id!=b.id||a.definitionId!=b.definitionId||a.health!=b.health||a.role!=b.role||a.cylinder!=b.cylinder||a.valve!=b.valve||a.severity!=b.severity||a.wearRemainder!=b.wearRemainder||a.fault!=b.fault)return false;if(a is TireCondition x&&b is TireCondition y)return x.failed==y.failed&&x.temperatureC==y.temperatureC&&x.slipEnergyJ==y.slipEnergyJ&&x.distanceM==y.distanceM&&x.lastContactWorkJ==y.lastContactWorkJ&&x.consumedLife==y.consumedLife&&x.runningSeconds==y.runningSeconds&&x.failureReason==y.failureReason;return true;}
        static bool SameUnit(LooseEngineElement a,LooseEngineElement b)=>a!=null&&b!=null&&a.definitionId==b.definitionId&&a.storageId==b.storageId&&a.unitPrice==b.unitPrice&&a.tireUnit==b.tireUnit&&SameElement(a.element,b.element);
        static LooseEngineElement CopyUnit(LooseEngineElement unit)=>new LooseEngineElement{definitionId=unit.definitionId,storageId=unit.storageId,unitPrice=unit.unitPrice,tireUnit=unit.tireUnit,element=unit.element?.Copy()};

        sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T:class
        {internal static readonly ReferenceEqualityComparer<T> Instance=new ReferenceEqualityComparer<T>();public bool Equals(T x,T y)=>ReferenceEquals(x,y);public int GetHashCode(T value)=>System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);}
    }
}
