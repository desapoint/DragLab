using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        IEnumerator NativeMoveChecks(WindowsKeyboardProbe input)
        {
            var p=game.Profile;var car=p.SelectedCar;string part=PartOperations.Buy(p,p.catalog,car.instanceId,p.componentsPart(PartCategory.Pistons).definitionId,false);
            p.inventory.storage.Add(new InventoryContainer{kind=InventoryKind.Storage,id="workshop-shelf",name="Workshop shelf"});p.revision++;MechanicsOwnership.Ensure(p,p.catalog);ProfileStore.Save(p);
            yield return Click(input,"partsSource:Inventory");yield return WaitParts();
            var entry=shell.PartBrowser.Entries.First(e=>e.AssetId==part);yield return ClickPartCard(input,entry.Id);
            string before=JsonUtility.ToJson(p);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);
            yield return Click(input,"partMove");Check(shell.ModalOpen&&!shell.Root.Q<Button>("dialogAddmove").enabledSelf,"Move starts as an unselected, nonmutating destination draft");
            yield return PartDialogClick(input,"inventoryMoveTarget:Storage:workshop-shelf");Check(shell.Root.Q<Button>("dialogAddmove").enabledSelf&&game.CartCount==0,"Storage destination preview is valid without staging or saving");yield return Capture("inventory-move");yield return Click(input,"dialogCancel");
            Check(before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath))&&game.CartCount==0,"Move cancellation preserves exact ownership, condition, resources and disk");
            yield return Click(input,"partMove");yield return PartDialogClick(input,"inventoryMoveTarget:Storage:workshop-shelf");yield return Click(input,"dialogAddmove");Check(game.CartLines.Single().destinationId=="workshop-shelf"&&before==JsonUtility.ToJson(p),"Confirmed Move stages an exact destination without applying it");
            yield return Click(input,"partBack");yield return Click(input,"partsCart");yield return Click(input,"cartCheckout");yield return Click(input,"dialogConfirm");yield return new WaitForSecondsRealtime(.3f);
            Check(game.Profile.parts.Find(i=>i.instanceId==part).storageId=="workshop-shelf"&&game.Profile.parts.Find(i=>i.instanceId==part).definitionId==entry.Definition.id&&game.CartCount==0,"Atomic cart checkout moves the retained part without replacing its identity");
            yield return Click(input,"cartBack");yield return Click(input,"partsSource:Inventory");yield return WaitParts();yield return Click(input,"partsFilters");yield return PartDialogClick(input,"partContainer:workshop-shelf");yield return Click(input,"dialogApply");yield return WaitParts();yield return RevealPartCard(part);Check(shell.PartQuery.Container=="workshop-shelf"&&PartCard(part)!=null&&!PartCard(part).ClassListContains("hidden"),"Inventory location filter selects the exact storage container");
            yield return Click(input,"partsClear");game.ClearNativeCart();
        }
        void EngineDomainChecks()
        {
            foreach(var vehicle in game.vehicles){var p=PlayerProfile.New(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);MechanicsOwnership.Ensure(p,new MechanicalCatalog(game.vehicles.Select(v=>v.spec)));p.cash=1000000;p.reputation=1000;
                for(int i=0;i<2;i++)VehicleCollection.Buy(p,p.catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
                var receiver=p.cars[p.cars.Count-2];var donor=p.cars.Last();string oldEngine=receiver.engineAssemblyId,id=donor.engineAssemblyId;donor.fluids.oilLitres=Math.Min(2,donor.fluids.oilLitres);donor.fluids.coolantLitres=Math.Min(3,donor.fluids.coolantLitres);var piston=p.parts.First(part=>part.ownerId==id&&p.catalog.Find(part.definitionId).category==PartCategory.Pistons);piston.condition.elements[0].health=.6f;piston.condition.elements[0].fault=ElementFault.CompressionLeak;piston.condition.elements[0].severity=.2f;EngineElementService.RefreshAggregate(piston.condition);
                string member=piston.condition.elements[0].id;AssemblyOperations.Detach(p,donor.instanceId);AssemblyOperations.Rename(p,id,"  Spare "+vehicle.spec.displayName+"  ");
                var stored=p.engines.Find(e=>e.instanceId==id);Check(stored.customName=="Spare "+vehicle.spec.displayName&&stored.fluids.oilLitres==2&&stored.slots.Any(s=>s.partInstanceId==piston.instanceId),"Named stored engine retains its real parts and liquids: "+vehicle.spec.id);
                string before=JsonUtility.ToJson(p);var preview=EngineWorkshop.Preview(p,id,receiver.instanceId);Check(before==JsonUtility.ToJson(p)&&preview.cars.Find(c=>c.instanceId==receiver.instanceId).engineAssemblyId==id&&preview.engines.Find(e=>e.instanceId==oldEngine).parentVehicleId=="","Copied swap retains the old engine without editing the live profile: "+vehicle.spec.id);
                PlayerProfile committed;string error;Check(!MechanicsTransactions.Try(p,p.catalog,p.revision,q=>EngineWorkshop.Swap(q,id,receiver.instanceId),_=>false,out committed,out error)&&ReferenceEquals(committed,p)&&JsonUtility.ToJson(p)==before,"Failed swap persistence rolls back identities, fluids and condition: "+vehicle.spec.id);
                Check(MechanicsTransactions.Try(p,p.catalog,p.revision,q=>EngineWorkshop.Swap(q,id,receiver.instanceId),_=>true,out committed,out error)&&MechanicsOwnership.Validate(committed,committed.catalog)==null&&committed.parts.Find(i=>i.instanceId==piston.instanceId).condition.elements.Any(e=>e.id==member&&e.health==.6f&&e.fault==ElementFault.CompressionLeak),"Atomic swap retains singular wear/faults with valid exclusive ownership: "+vehicle.spec.id);
                Check(committed.cars.Find(c=>c.instanceId==receiver.instanceId).fluids.oilLitres==2&&committed.cars.Find(c=>c.instanceId==receiver.instanceId).fluids.coolantLitres==3&&committed.engines.Find(e=>e.instanceId==oldEngine).fluids!=null,"Engine liquids move while old-engine supplies remain retained: "+vehicle.spec.id);
                Check(!MechanicsTransactions.Try(p,p.catalog,p.revision-1,q=>AssemblyOperations.Rename(q,id,"stale"),_=>true,out committed,out error)&&!MechanicsTransactions.Try(p,p.catalog,p.revision,q=>AssemblyOperations.Rename(q,id,new string('x',49)),_=>true,out committed,out error),"Stale or invalid engine naming rejects without publication: "+vehicle.spec.id);
                var preparation=EngineWorkshop.Copy(p);string head=preparation.engines.Find(e=>e.instanceId==id).slots.First(s=>s.slot==PartCategory.HeadIntake.ToString()).partInstanceId;string upgraded=preparation.catalog.Id(vehicle.spec.id,PartCategory.HeadIntake,1);EngineWorkshop.BuyPart(preparation,id,upgraded,PartsMarket.Quote(preparation,preparation.catalog.Find(upgraded),EngineWorkshop.Count(preparation,preparation.engines.Find(e=>e.instanceId==id),preparation.catalog.Find(upgraded))).cost);
                Check(preparation.parts.Find(i=>i.instanceId==head).location==PartLocation.Inventory&&preparation.parts.Any(i=>i.ownerId==id&&i.definitionId==upgraded)&&JsonUtility.ToJson(p)==before,"Stored complete-set buying retains originals and leaves the source preview untouched: "+vehicle.spec.id);
                var spare=new LooseEngineElement{definitionId=piston.definitionId,element=piston.condition.elements[0].Copy()};spare.element.id=MechanicsOwnership.NewId("element");spare.element.health=.4f;spare.element.fault=ElementFault.None;spare.element.severity=0;preparation.looseEngineElements.Add(spare);EngineElementService.ReplaceStored(preparation,id,piston.instanceId,member,spare.element.id);
                Check(preparation.parts.Find(i=>i.instanceId==piston.instanceId).condition.elements.Any(e=>e.id==spare.element.id&&e.health==.4f)&&preparation.looseEngineElements.Any(e=>e.element.id==member&&e.element.health==.6f&&e.element.fault==ElementFault.CompressionLeak),"Stored singular reuse keeps incoming wear and outgoing actual faults: "+vehicle.spec.id);
                AssemblyOperations.RemovePart(preparation,id,PartCategory.Crankshaft);MechanicsOwnership.Ensure(preparation,preparation.catalog);var incomplete=EngineWorkshop.Preview(preparation,id,receiver.instanceId);
                Check(!MechanicsOwnership.Resolve(incomplete,incomplete.cars.Find(c=>c.instanceId==receiver.instanceId),incomplete.catalog).Drivable&&!preparation.engines.Find(e=>e.instanceId==id).slots.Any(s=>s.slot==PartCategory.Crankshaft.ToString()),"Incomplete engine preview reports missing hardware without recreating it: "+vehicle.spec.id);
            }
        }
        IEnumerator NativeEngineChecks(WindowsKeyboardProbe input)
        {
            EngineDomainChecks();
            game.Profile.inventory.market.engines.Clear();game.Profile.revision++;ProfileStore.Save(game.Profile);
            yield return Click(input,"partsEngines");yield return Click(input,"engineMarketToggle");Check(shell.Root.Q("engineMarketGrid").childCount==0,"Engine shop supports an empty seeded market without inventing an offer");
            uint marketRandom=211;foreach(bool used in new[]{false,true})game.Profile.inventory.market.engines.Add(PartsMarket.CreateEngineOffer(game.Profile,game.Profile.SelectedCar.vehicleId,used,"native-market-fixture/"+used,ref marketRandom));game.Profile.revision++;MechanicsOwnership.Ensure(game.Profile,game.Profile.catalog);ProfileStore.Save(game.Profile);yield return new WaitForSecondsRealtime(.25f);
            Check(shell.Root.Q("engineMarketGrid")!=null&&shell.Root.Query<Button>().ToList().Any(b=>b.name.StartsWith("engineOffer:")),"Engine shop exposes seeded complete new/used engines");yield return Capture("engine-market");
            var offer=game.Profile.inventory.market.engines.First(o=>o.used&&o.model==game.Profile.SelectedCar.vehicleId);string state=JsonUtility.ToJson(game.Profile);byte[] bytes=File.ReadAllBytes(ProfileStore.FilePath);
            shell.Root.Q<ScrollView>("engineScroll").ScrollTo(shell.Root.Q("engineOffer:"+offer.id));yield return new WaitForSecondsRealtime(.2f);yield return Click(input,"engineOffer:"+offer.id);yield return Capture("engine-market-confirm");yield return Click(input,"dialogCancel");
            Check(state==JsonUtility.ToJson(game.Profile)&&bytes.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Engine purchase cancellation preserves supply, cash and save bytes");
            yield return Click(input,"engineOffer:"+offer.id);int engineCash=game.Profile.cash;yield return Click(input,"dialogBuy");
            Check(game.Profile.cash==engineCash-offer.price&&game.Profile.engines.Any(e=>e.instanceId==offer.engine.instanceId)&&!game.Profile.inventory.market.engines.Any(o=>o.id==offer.id)&&MechanicsOwnership.Validate(game.Profile,game.Profile.catalog)==null,"Engine purchase saves exact used descendants into storage and consumes the offer once");
            yield return Capture("engine-market-bought");yield return PartEngineClick(input,"engineMarketToggle");yield return Click(input,"engineBack");
            var p=game.Profile;var receiver=p.SelectedCar;var vehicle=game.vehicles.First(v=>v.spec.id==receiver.vehicleId);
            VehicleCollection.Buy(p,p.catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});var donor=p.cars.Last();string id=donor.engineAssemblyId,receiverId=receiver.instanceId;
            var pack=p.parts.First(i=>i.ownerId==id&&p.catalog.Find(i.definitionId).category==PartCategory.Pistons);pack.condition.elements[0].health=.6f;pack.condition.elements[0].fault=ElementFault.CompressionLeak;pack.condition.elements[0].severity=.2f;EngineElementService.RefreshAggregate(pack.condition);string partId=pack.instanceId,member=pack.condition.elements[0].id;
            p.selectedOwnedVehicleId=receiverId;p.revision++;MechanicsOwnership.Ensure(p,p.catalog);ProfileStore.Save(p);yield return Click(input,"partsEngines");
            Check(shell.Root.Q("enginePage")!=null&&!shell.Root.Q("enginePage").ClassListContains("hidden")&&shell.Root.Q("partsPage").ClassListContains("hidden"),"Engines replace Build content with the shared full-screen frame");
            yield return Click(input,"engineCard:"+id);string before=JsonUtility.ToJson(game.Profile);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);int builds=shell.EngineViewBuildCount;
            yield return Click(input,"engineRename");shell.Root.Q<TextField>("engineName").value="Canceled name";yield return Click(input,"dialogCancel");Check(before==JsonUtility.ToJson(game.Profile)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Engine naming cancel keeps the exact attached engine and disk");
            yield return Click(input,"engineRename");shell.Root.Q<TextField>("engineName").value="Spare café build";yield return Click(input,"dialogSave");Check(game.Profile.engines.Find(e=>e.instanceId==id).customName=="Spare café build"&&shell.Root.Q<Label>("engineTitle").text=="Spare café build","Unicode engine name is saved and replaces its displayed heading");
            yield return Click(input,"engineDetach");yield return Click(input,"dialogConfirm");Check(game.Profile.cars.Find(c=>c.instanceId==donor.instanceId).engineAssemblyId==""&&game.Profile.engines.Find(e=>e.instanceId==id).slots.Any(s=>s.partInstanceId==partId),"Confirmed detach stores exact engine descendants without changing the selected car");
            yield return PartEngineClick(input,"engineGroup:Engine");yield return PartEngineClick(input,"engineMembers:"+partId);yield return PartDialogClick(input,"engineMemberBuy:"+member);yield return Capture("engine-member-confirm");yield return Click(input,"dialogConfirm");
            Check(game.Profile.looseEngineElements.Any(e=>e.element.id==member&&e.element.health==.6f&&e.element.fault==ElementFault.CompressionLeak)&&game.Profile.parts.Find(i=>i.instanceId==partId).condition.elements.All(e=>e.id!=member),"Stored-engine singular replacement retains the actual worn/faulty original as a spare");
            before=JsonUtility.ToJson(game.Profile);disk=File.ReadAllBytes(ProfileStore.FilePath);yield return Click(input,"engineSwap");Check(shell.Root.Q<NativeDynoPlot>("engineSwapDyno")!=null&&shell.Root.Q<NativeStatsPanel>("engineSwapSummary")!=null,"Swap previews the receiving car using shared dyno and stat comparison controls");yield return Capture("engine-swap");yield return Click(input,"dialogCancel");Check(before==JsonUtility.ToJson(game.Profile)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Swap cancellation retains both engines, resources and saved bytes");
            builds=shell.EngineViewBuildCount;yield return new WaitForSecondsRealtime(.3f);Check(builds==shell.EngineViewBuildCount,"Idle engine details reuse cached inspection and UI without rebuilding");
            Screen.SetResolution(1024,640,false);yield return new WaitForSecondsRealtime(.4f);Check(shell.Root.Q("engineActions").worldBound.yMax<shell.Root.Q("footerBar").worldBound.yMin&&shell.Root.Q("engineScroll").worldBound.yMax<shell.Root.Q("engineActions").worldBound.yMin,"Compact engine view retains scrolling content and fixed actions");yield return Capture("engine-compact");Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
            yield return TogglePresentationForChecks();yield return TogglePresentationForChecks();Check(shell.Root.Q<Label>("engineTitle").text=="Spare café build","Fixture presentation switch retains the named engine detail context");
            string oldEngine=game.Profile.SelectedCar.engineAssemblyId;yield return Click(input,"engineSwap");yield return PartDialogClick(input,"engineSwapTarget:"+receiverId);yield return Click(input,"dialogConfirm");
            if(game.UsesTypedNativeCheckout)yield return WaitCheckout(()=>game.NativeCheckoutState==NativeCartCheckoutState.Succeeded,30,"workshop swap publication");
            Check(game.Profile.SelectedCar.engineAssemblyId==id&&game.Profile.engines.Find(e=>e.instanceId==oldEngine).parentVehicleId==""&&game.Profile.engines.Find(e=>e.instanceId==id).customName=="Spare café build"&&MechanicsOwnership.Validate(game.Profile,game.Profile.catalog)==null,"One confirmed swap installs the named engine and retains the old assembly in storage");
            yield return Capture("engine-detail-installed");yield return Click(input,"engineBack");Check(shell.Root.Q("engineCard:"+id)!=null,"Named assemblies return to the owned-engine grid");yield return Click(input,"engineBack");Check(!shell.Root.Q("partsPage").ClassListContains("hidden"),"Shared Back returns to Build after the engine grid");
            string cooling=game.Profile.componentsPart(PartCategory.Cooling).definitionId;game.StageNativePurchase(cooling,null,1,false);var stale=game.QuoteNativeCart();game.StageNativePurchase(cooling,null,1,false);before=JsonUtility.ToJson(game.Profile);
            Check(!game.CommitEngineSwap(game.Profile.revision,oldEngine,receiverId,stale)&&before==JsonUtility.ToJson(game.Profile)&&game.CartCount==2,"An edited cart invalidates the captured swap without losing its pending purchases");
            var combined=game.QuoteNativeCart();PlayerProfile rejected;string failure;Check(!MechanicsTransactions.Try(game.Profile,game.Profile.catalog,combined.revision,q=>{PartCart.Checkout(q,combined,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);EngineWorkshop.Swap(q,oldEngine,receiverId);},_=>false,out rejected,out failure)&&before==JsonUtility.ToJson(game.Profile),"Combined paid cart and engine-swap save failure leaves the original profile untouched");
            int cash=game.Profile.cash,total=game.NativeCartTotal();yield return Click(input,"partsEngines");yield return Click(input,"engineCard:"+oldEngine);yield return Click(input,"engineSwap");yield return Click(input,"dialogConfirm");
            if(game.UsesTypedNativeCheckout)yield return WaitCheckout(()=>game.NativeCheckoutState==NativeCartCheckoutState.Succeeded,30,"paid workshop swap publication");
            Check(game.Profile.SelectedCar.engineAssemblyId==oldEngine&&game.Profile.cash==cash-total&&game.CartCount==0&&game.Profile.engines.Find(e=>e.instanceId==id).parentVehicleId=="","Combined confirmation charges the pending basket once, swaps and retains the removed engine");yield return Click(input,"engineBack");yield return Click(input,"engineBack");
        }
        IEnumerator PartEngineClick(WindowsKeyboardProbe input,string id)
        {
            var view=shell.Root.Q<ScrollView>("engineScroll");var target=shell.Root.Q(id);
            Check(target!=null,"Engine action exists: "+id);
            view.ScrollTo(target);yield return null;view.ScrollTo(target);yield return new WaitForSecondsRealtime(.2f);
            if(!view.contentViewport.worldBound.Contains(target.worldBound.center)){
                view.verticalScroller.value+=target.worldBound.center.y-view.contentViewport.worldBound.center.y;
                yield return new WaitForSecondsRealtime(.2f);
            }
            Check(target.worldBound.height>0&&target.enabledInHierarchy&&view.contentViewport.worldBound.Contains(target.worldBound.center),"Engine action is visible in its actual viewport: "+id);
            yield return Click(input,id);
        }
        void BlockDomainChecks()
        {
            foreach(var vehicle in game.vehicles){var p=PlayerProfile.New(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);MechanicsOwnership.Ensure(p,new MechanicalCatalog(game.vehicles.Select(v=>v.spec)));p.cash=1000000;p.reputation=1000;VehicleCollection.Buy(p,p.catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
                var car=p.SelectedCar;string engine=car.engineAssemblyId;var raw=new PartCartLine{definitionId=p.catalog.Id(vehicle.spec.id,PartCategory.CylinderBlock,1),action=CartAction.NewSet,quantity=2,install=true};string before=JsonUtility.ToJson(p);bool rejected=false;try{PartCart.Total(p,car.instanceId,new[]{raw});}catch(InvalidOperationException){rejected=true;}Check(rejected,"Unprepared different-block checkout is rejected: "+vehicle.spec.id);
                var reuse=BlockPreparation.Build(p,car.instanceId,raw,Array.Empty<PartCartLine>(),BlockPreparationMode.Reuse);Check(reuse.Ready&&reuse.Choices.Values.All(c=>c.Source=="Keep")&&reuse.Lines.Count==1&&before==JsonUtility.ToJson(p),"Reuse prepares a copied complete engine without automatic companion charges: "+vehicle.spec.id);
                var incomplete=BlockPreparation.Build(p,car.instanceId,raw,Array.Empty<PartCartLine>(),BlockPreparationMode.Manual,new System.Collections.Generic.Dictionary<PartCategory,BlockPartChoice>{{PartCategory.Crankshaft,new BlockPartChoice("Missing")}});Check(!incomplete.Ready&&incomplete.Error.IndexOf("crank",StringComparison.OrdinalIgnoreCase)>=0&&before==JsonUtility.ToJson(p),"Manual missing required parts never dismantles the working engine: "+vehicle.spec.id+" / "+incomplete.Error);
                var oem=BlockPreparation.Build(p,car.instanceId,raw,Array.Empty<PartCartLine>(),BlockPreparationMode.OEM);Check(oem.Ready&&oem.Total>reuse.Total&&oem.Lines.Where(l=>l.preparationOwner!=null).All(l=>l.preparationOwner==oem.Owner)&&before==JsonUtility.ToJson(p),"OEM preparation shows its cumulative package and scoped supporting rows: "+vehicle.spec.id+" / "+oem.Error);
                var spare=JsonUtility.FromJson<PlayerProfile>(before);MechanicsOwnership.Ensure(spare,p.catalog);var crank=spare.parts.Find(i=>i.instanceId==car.installed.slots.Find(s=>s.slot==PartCategory.Crankshaft.ToString()).partInstanceId);crank.condition.health=.72f;SharedInventory.Move(spare,crank.instanceId,InventoryKind.Storage,SharedInventory.Garage);string spareBefore=JsonUtility.ToJson(spare);var reclaimed=BlockPreparation.Build(spare,car.instanceId,raw,Array.Empty<PartCartLine>(),BlockPreparationMode.Reuse);Check(reclaimed.Ready&&reclaimed.Choices[PartCategory.Crankshaft].Id==crank.instanceId&&reclaimed.Lines.Any(l=>l.assetId==crank.instanceId)&&reclaimed.Total==reuse.Total&&spareBefore==JsonUtility.ToJson(spare),"Reuse stages an actual worn loose companion without a hidden purchase: "+vehicle.spec.id+" / "+reclaimed.Error);
                var quote=PartCart.Quote(p,car.instanceId,reuse.Lines,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks,60);PlayerProfile committed;string error;Check(!MechanicsTransactions.Try(p,p.catalog,p.revision,q=>PartCart.Checkout(q,quote,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks),_=>false,out committed,out error)&&before==JsonUtility.ToJson(p),"Failed prepared checkout preserves the complete original engine/resources: "+vehicle.spec.id);
                Check(MechanicsTransactions.Try(p,p.catalog,p.revision,q=>PartCart.Checkout(q,quote,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks),_=>true,out committed,out error)&&committed.SelectedCar.engineAssemblyId==engine&&committed.parts.Count(i=>i.definitionId==raw.definitionId)==2&&MechanicsOwnership.Validate(committed,committed.catalog)==null,"Prepared checkout replaces one block inside the same engine and stores its extra core: "+vehicle.spec.id+" / "+error);
            }
        }
        IEnumerator NativeBlockChecks(WindowsKeyboardProbe input)
        {
            BlockDomainChecks();game.ClearNativeCart();yield return Click(input,"partsSource:Shop");yield return Click(input,"partsClear");yield return WaitParts();var p=game.Profile;var car=p.SelectedCar;string definition=p.catalog.Id(car.vehicleId,PartCategory.CylinderBlock,1);string blockId="new:"+definition;var blockOffer=shell.PartBrowser.Entries.First(entry=>entry.Id==blockId);Check(blockOffer.StockUnits>0&&PartsMarket.Available(p,blockOffer.Definition)>0,"Deterministic browser fixture stocks the exact cylinder-block offer for this preparation check");yield return ClickPartCard(input,blockId);
            string before=JsonUtility.ToJson(p);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return Click(input,"dialogAddtocart");
            Check(shell.ModalOpen&&shell.Root.Q("blockPreparationMode:Reuse")!=null&&shell.Root.Q<Button>("dialogAddplan").enabledSelf&&game.CartCount==0,"Block installation opens a valid Reuse/Manual/OEM draft before cart mutation");
            yield return Capture("block-reuse");
            yield return PartDialogClick(input,"blockPreparationMode:Manual");
            yield return PartDialogClick(input,"blockCategory:Crankshaft");
            yield return PartDialogClick(input,"blockChoice:Crankshaft:Missing:");
            var missingAdd=shell.Root.Q<Button>("dialogAddplan");
            var missingError=shell.Root.Q<Label>("blockPreparationError");
            Check(missingAdd!=null&&missingError!=null&&!missingAdd.enabledSelf&&missingError.text.Length>0,
                "Manual omission blocks staging and explains the missing required component");

            var summary=shell.Root.Q("blockPreparationSummary");
            Check(summary!=null,"Manual Missing preview retains its inspection stat summary");
            var info=summary.Query<Button>().ToList().FirstOrDefault(button=>button!=null&&button.name.StartsWith("statInfo:"));
            Check(info!=null,"Manual Missing summary exposes a stat information action");
            var oldView=shell.Root.Q<ScrollView>("modalContent");
            Check(oldView!=null,"Block preparation has a scrollable modal content view");
            oldView.ScrollTo(info);
            yield return null;
            var expectedOffset=oldView.scrollOffset;
            info.name="blockInfoProbe";
            yield return PartDialogClick(input,info.name);
            var infoClose=shell.Root.Q<Button>("dialogClose");
            Check(infoClose!=null,"Stat information dialog exposes its mouse Close action");
            yield return Click(input,"dialogClose");
            yield return new WaitForSecondsRealtime(.25f);

            var manualMode=shell.Root.Q("blockPreparationMode:Manual");
            var restoredAdd=shell.Root.Q<Button>("dialogAddplan");
            var restoredError=shell.Root.Q<Label>("blockPreparationError");
            var restoredMissing=shell.Root.Q<Button>("blockChoice:Crankshaft:Missing:");
            var restoredView=shell.Root.Q<ScrollView>("modalContent");
            Check(manualMode!=null&&restoredAdd!=null&&restoredError!=null&&restoredMissing!=null&&restoredView!=null,
                "Closing stat information restores the block preparation controls and Missing option");
            Check(manualMode.ClassListContains("selected")&&!restoredAdd.enabledSelf,
                "Stat information returns to the retained manual component choices");
            Check(restoredMissing.ClassListContains("selected")&&restoredMissing.parent!=null&&
                !restoredMissing.parent.ClassListContains("hidden")&&restoredMissing.worldBound.height>0,
                "Stat information restores the expanded, visible exact Missing component choice");
            float expectedX=Mathf.Clamp(expectedOffset.x,0,restoredView.horizontalScroller.highValue);
            float expectedY=Mathf.Clamp(expectedOffset.y,0,restoredView.verticalScroller.highValue);
            Check(Mathf.Abs(restoredView.scrollOffset.x-expectedX)<=1f&&Mathf.Abs(restoredView.scrollOffset.y-expectedY)<=1f,
                "Stat information restores the captured modal scroll position within current bounds");
            Check(restoredError.text=="Required components / faults: Missing Crankshaft: build is incomplete.",
                "Stat information restores the exact Missing component reason");
            yield return PartDialogClick(input,"blockPreparationMode:OEM");Check(shell.Root.Q<Button>("dialogAddplan").enabledSelf&&shell.Root.Q<Label>("blockPreparationTotal").text.Contains("Balance after"),"OEM mode has a complete cumulative price and balance preview");yield return Capture("block-oem");
            Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);Check(shell.Root.Q("modalContent").worldBound.yMax<=shell.Root.Q("modalActions").worldBound.yMin&&shell.Root.Q("modalActions").worldBound.yMax<=shell.Root.worldBound.yMax,"Block choices scroll within fixed actions at compact size");yield return Capture("block-compact");Screen.SetResolution(1920,1080,false);yield return new WaitForSecondsRealtime(.4f);yield return Capture("block-1080p");
            var target=new RenderTexture(3840,2160,24);target.Create();shell.Panel.targetTexture=target;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);Check(shell.Panel.scale==2&&shell.Root.Q("modalActions").worldBound.yMax<=shell.Root.worldBound.yMax,"Block preparation uses bounded shared 4K scaling");var previous=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(3840,2160,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,3840,2160),0,0);image.Apply();File.WriteAllBytes(Path.Combine(folder,"block-4k.png"),image.EncodeToPNG());RenderTexture.active=previous;shell.Panel.targetTexture=null;target.Release();Destroy(target);Destroy(image);Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
            yield return Click(input,"dialogCancel");Check(before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath))&&game.CartCount==0,"Cancel retains engine, parts, money, fluids and disk across all preparation modes");
            yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return Click(input,"dialogAddtocart");yield return Click(input,"dialogAddplan");Check(game.CartLines.Single().preparedBlock&&before==JsonUtility.ToJson(p),"Add plan stages the validated block without applying or saving it");
            yield return Click(input,"partBack");yield return Click(input,"partsCart");Check(shell.Root.Q<Button>("cartCheckout").enabledSelf&&shell.Root.Q<NativeDynoPlot>("cartDyno")!=null,"Prepared block participates in normal cumulative cart comparison and checkout");
            var core=game.CartLines.Single();Check(game.EditNativeCartPurchase(core,CartRowsSnapshot.Capture(game.CartLines),car.instanceId,false,null,2,true,Array.Empty<string>())&&core.quantity==2,"Prepared inline quantity edits remain valid and retain the reviewed installation");yield return new WaitForSecondsRealtime(.3f);yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(core));yield return Click(input,"dialogApply");Check(shell.Root.Q("blockPreparationMode:Manual")!=null&&shell.Root.Q<Button>("dialogAddplan").enabledSelf,"Editing a prepared core reopens component review rather than bypassing it");yield return Click(input,"dialogAddplan");
            string engine=game.Profile.SelectedCar.engineAssemblyId;yield return Click(input,"cartCheckout");yield return Click(input,"dialogConfirm");Check(game.Profile.SelectedCar.engineAssemblyId==engine&&game.Profile.parts.Any(i=>i.definitionId==definition&&i.ownerId==engine)&&game.CartCount==0,"One checkout installs the block inside the retained current engine");yield return Click(input,"cartBack");
            yield return Click(input,"partsSource:Inventory");yield return WaitParts();var owned=shell.PartBrowser.Entries.First(e=>e.Source=="Owned"&&e.Part?.location==PartLocation.Inventory&&e.Definition.category==PartCategory.CylinderBlock&&e.Definition.id!=definition);yield return ClickPartCard(input,owned.Id);string movedBefore=JsonUtility.ToJson(game.Profile);yield return Click(input,"partMove");yield return PartDialogClick(input,"inventoryMoveTarget:Car:"+game.Profile.SelectedCar.instanceId);yield return Click(input,"dialogAddmove");Check(shell.Root.Q("blockPreparationMode:Reuse")!=null&&game.CartCount==0,"Owned block Move uses the same preparation before staging");yield return Click(input,"dialogCancel");Check(movedBefore==JsonUtility.ToJson(game.Profile)&&game.CartCount==0,"Cancelling owned block preparation leaves the current engine intact");yield return Click(input,"partBack");
            var raw=new PartCartLine{action=CartAction.Move,assetId=owned.AssetId,definitionId=owned.Definition.id};
            var source=new CartQueryLine(0,raw);var carId=game.Profile.SelectedCar.instanceId;
            var staged=OrderedCartQueryProjection.PrepareBlock(game.Profile,carId,source,CartQueryInput.Capture(game.CartLines),BlockPreparationMode.OEM,null,game.PricingPolicy,PrototypeGame.CartReservationsForQuery(game.Profile),PrototypeGame.CartQueryClock());
            var signature=CartRowsSnapshot.Capture(game.CartLines);Check(game.StagePreparedBlock(staged,source,BlockPreparationMode.OEM,null,signature,game.Profile.revision,carId)&&game.CartCount>1,"OEM companions stage as one identified block plan");var independent=game.CartLines.First(l=>!l.preparedBlock&&l.action==CartAction.NewSet);Check(game.EditNativeCartPurchase(independent,CartRowsSnapshot.Capture(game.CartLines),carId,false,null,1,true,Array.Empty<string>())&&independent.preparationOwner==null,"Explicit companion edits become independent cart choices");game.RemoveNativeCartLine(game.CartLines.First(l=>l.preparedBlock));Check(game.CartLines.Single()==independent&&movedBefore==JsonUtility.ToJson(game.Profile),"Removing a core clears only its automatic companions without applying the plan");game.ClearNativeCart();
        }
#endif
    }
}
