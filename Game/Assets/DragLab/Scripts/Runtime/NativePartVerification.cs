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
        static string NormalizePartCardId(string id)=>id!=null&&id.StartsWith("partCard:",StringComparison.Ordinal)?id.Substring("partCard:".Length):id;
        Button PartCard(string id)=>shell.Root.Q<Button>("partCard:"+NormalizePartCardId(id));
        IEnumerator RevealPartCard(string id)
        {
            id=NormalizePartCardId(id);
            Check(shell.PartBrowser!=null&&shell.PartBrowser.Entries.Any(entry=>entry.Id==id),"Requested browser entry exists before scrolling: "+id);
            var scroll=shell.Root.Q<ScrollView>("partsScroll");Button card=null;var viewport=scroll.contentViewport.worldBound;
            for(int attempt=0;attempt<2;attempt++)
            {
                shell.ScrollToPart(id);
                card=PartCard(id);
                if(card!=null&&!viewport.Contains(card.worldBound.center))scroll.ScrollTo(card);
                yield return null;
                yield return WaitParts();
                card=PartCard(id);viewport=scroll.contentViewport.worldBound;
                if(card!=null&&viewport.Contains(card.worldBound.center))break;
            }
            Check(shell.PartBrowserActionsEnabled&&shell.PartBrowserWindowGeometryCurrentForChecks&&card!=null&&card.panel!=null&&
                !card.ClassListContains("hidden")&&card.worldBound.height>0&&viewport.Contains(card.worldBound.center),
                "Exact bounded card is attached, visible and accepted after the asynchronous window rebuild: "+id+" / "+shell.PartBrowserPreparationState);
        }
        IEnumerator ClickPartCard(WindowsKeyboardProbe input,string id)
        {
            id=NormalizePartCardId(id);
            yield return RevealPartCard(id);
            yield return Click(input,PartCard(id));
            yield return WaitPartDetail(id);
        }
        IEnumerator WaitPartDetail(string id)
        {
            id=NormalizePartCardId(id);
            yield return null;
            float until=Time.realtimeSinceStartup+45;
            bool Ready()
            {
                var detail=shell.Root.Q("partsDetail");
                var actions=detail?.Q("partDetailActions");
                return shell.PartBrowserDetailId==id&&shell.PartBrowserDetailCurrent&&!shell.PartBrowserPreparationPending&&
                    detail!=null&&!detail.ClassListContains("hidden")&&actions!=null&&actions.worldBound.width>0&&actions.worldBound.height>0;
            }
            while(Time.realtimeSinceStartup<until&&!Ready()&&
                string.IsNullOrEmpty(shell.PartBrowserPreparationFailureForChecks))yield return null;
            Check(Ready(),
                "Mouse-opened part detail is current for the exact entry and has published actions: "+id+" / "+shell.PartBrowserPreparationState+" / "+shell.PartBrowserPreparationFailureForChecks);
        }
        IEnumerator WaitPurchaseState(Func<bool> ready,string description)
        {
            float until=Time.realtimeSinceStartup+45;
            while(Time.realtimeSinceStartup<until&&!ready())yield return null;
            Check(ready(),description);
        }
        IEnumerator PartDialogClick(WindowsKeyboardProbe input,string id)
        {
            var target=shell.Root.Q(id);
            var advanced=shell.Root.Q("partAdvancedFilters");
            if(advanced!=null&&advanced.ClassListContains("hidden")&&advanced.Contains(target))
                yield return PartDialogClick(input,"partAdvancedToggle");
            var view=shell.Root.Q<ScrollView>("modalContent");
            if (target == null || view == null) throw new InvalidOperationException("Dialog click target is missing: " + id);
            view.ScrollTo(target);
            yield return new WaitForSecondsRealtime(.15f);
            var picked=shell.Root.panel?.Pick(target.worldBound.center);
            if (!target.enabledInHierarchy || (picked != target && (picked == null || !target.Contains(picked))))
                throw new InvalidOperationException("Dialog click target is not hit-testable: " + id +
                    " / picked " + (picked?.name ?? "none") + " / target " + target.worldBound + " / viewport " + view.contentViewport.worldBound);
            yield return Click(input,target);
        }
        IEnumerator WaitParts()
        {
            float begin=Time.realtimeSinceStartup,until=begin+45;while((shell.PartBrowserPreparationPending||shell.PartComparisonPending||shell.PartBrowser==null)&&Time.realtimeSinceStartup<until)yield return null;
            Check(!shell.PartBrowserPreparationPending&&!shell.PartComparisonPending&&shell.PartBrowser!=null,"Requested part preparation/window/comparisons finish without a race probe / route "+game.ScreenName+" visible "+shell.Visible+" state "+shell.PartBrowserPreparationState);
            report.AppendLine("Browser ready wait: "+(Time.realtimeSinceStartup-begin).ToString("F2")+" s / "+shell.PartBrowser.Entries.Count+" offers / "+shell.PartBrowser.EvaluationCount+" full comparisons / "+shell.PartBrowser.EvaluationMilliseconds.ToString("F2")+" ms / "+shell.PartCacheHits+" cache hits");

        }
        void PartDetailLayoutChecks()
        {
            var root=shell.Root;var view=root.Q<ScrollView>("partsDetailScroll");var back=root.Q("partBack");var title=root.Q("partDetailTitle");var actions=root.Q("partDetailActions");
            Check(Math.Abs(back.worldBound.width-40)<.1&&Math.Abs(back.worldBound.height-34)<.1&&title.worldBound.xMin-back.worldBound.xMax>=15,"Detail Back uses the existing shared 40-by-34 style and title gutter");
            Check(root.Q(className:"parts-sources").ClassListContains("hidden")&&root.Q("partsToolbar").ClassListContains("hidden"),"Details omit Shop/Inventory/Installed and browsing tools");
            Check(!string.IsNullOrWhiteSpace(root.Q<Label>("partDescription").text)&&root.Q<NativeStatsPanel>("partSpecificStats").Query<VisualElement>(className:"stat-row").ToList().Count>0&&root.Q("partDetailFacts").Query<Label>().ToList().Any(l=>l.text=="Compatible"),"Description, key specifications and physical fit status are visible");
            Check(!root.Q<Label>("partDescription").text.Contains("Supplier:")&&!root.Q<Label>("partDescription").text.Contains("Fitment:"),"Main description omits duplicated supplier and internal fitment boilerplate");
            var facts=root.Q("partDetailFacts").worldBound;var dyno=root.Q("partDetailDyno").worldBound;
            Check(facts.xMax<dyno.xMin&&Math.Abs(facts.yMin-dyno.yMin)<1&&dyno.xMax<=view.contentViewport.worldBound.xMax+1,"Facts and dyno use a bounded side-by-side first row");
            Check(root.Q("partQuickStats").Query<VisualElement>(className:"stat-row").ToList().Count==4&&root.Q("partQuickStats").worldBound.yMin>=root.Q("partDetailTop").worldBound.yMax&&root.Q("partStats").worldBound.width>=view.contentViewport.worldBound.width-5,"Four summary bars and detailed comparisons follow the first row at full width");
            Check(root.Q("partKeySpecs").ClassListContains("hidden"),"Typed comparison hides the duplicated key-specification list");
            var specific=root.Q<NativeStatsPanel>("partSpecificStats");var quick=root.Q<NativeStatsPanel>("partQuickStats");var effects=root.Q<NativeStatsPanel>("partStats");
            Check(specific!=null&&!specific.Q("statsBody:PartChanges").ClassListContains("hidden")&&specific.worldBound.yMin<quick.worldBound.yMin&&quick.worldBound.yMin<effects.worldBound.yMin,"Part-specific changes are expanded above summary and category-relevant build effects");
            var effectGroups=effects.Query<VisualElement>(className:"stat-group").ToList();
            Check(effectGroups.Count>0&&effectGroups.All(group=>group.Q<VisualElement>(className:"stat-grid").ClassListContains("hidden")),"Category-relevant build effect groups start collapsed");
            bool priorDifferences=effects.DifferencesOnly;effects.SetDifferencesOnly(!priorDifferences);
            Check(specific.DifferencesOnly==!priorDifferences,"Part-specific and general effect difference filters stay synchronized");
            effects.SetDifferencesOnly(priorDifferences);
            Check(actions.GetFirstAncestorOfType<ScrollView>()==null&&actions.worldBound.yMax<=root.Q("footerBar").worldBound.yMin,"Price and cart actions remain outside content scrolling");
        }
        void PartsModelChecks(PlayerProfile p)
        {
            string before=JsonUtility.ToJson(p);var car=p.SelectedCar;var catalog=p.catalog;
            Check(Enum.GetValues(typeof(PartCategory)).Cast<PartCategory>().All(c=>Enum.IsDefined(typeof(NativePartSection),NativePartBrowser.Section(c))),"All mechanical categories map to the five Build sections");
            var model=new NativePartBrowser(p,new PartCartLine[0],false,"Shop",s=>100,(id,u)=>100);
            var head=model.Entries.First(e=>e.Definition.id==catalog.Id(car.vehicleId,PartCategory.HeadIntake,1));model.Evaluate(head);
            Check(head.Proposed!=null&&head.Compatibility=="Compatible"&&head.Change[0]>0,"Projected HP gain uses the authoritative selected-car build");
            var query=new NativePartQuery{InStockOnly=false};query.Direction[0]="Increase";Check(query.Matches(head,p.cash),"HP-gain filter accepts measured gains");query.Direction[0]="Decrease";Check(!query.Matches(head,p.cash),"HP-loss filter rejects measured gains");query.Direction[0]="Any";query.Minimum[0]=head.Change[0]+1;Check(!query.Matches(head,p.cash),"Minimum gain magnitude is enforced");query.Minimum[0]=null;
            query.Categories.Add(PartCategory.HeadIntake);query.Categories.Add(PartCategory.Camshaft);Check(query.Matches(head,p.cash),"Subcategory selections combine with OR inside the category filter");query.Categories.Clear();
            var foreign=model.Entries.First(e=>!catalog.Fits(catalog.Spec(car.vehicleId),e.Definition));model.Evaluate(foreign);Check(foreign.Compatibility=="Incompatible"&&foreign.Proposed==null&&foreign.Change.All(v=>!v.HasValue),"Foreign hardware has no fabricated performance gain or zero measurement");query.Direction[0]="Unchanged";Check(!query.Matches(foreign,p.cash),"Unavailable values do not match unchanged-performance filters");query.Direction[0]="Any";
            query.Sort="HP change";query.Descending=true;Check(query.Compare(head,foreign)<0,"Unknown sort values stay last even in descending order");query.Availability="Affordable";Check(query.Matches(head,head.Price.Value)&&!query.Matches(head,head.Price.Value-1),"Affordability includes equality and uses actual offer price");
            var current=model.Entries.First(e=>e.Definition.id==catalog.Id(car.vehicleId,PartCategory.HeadIntake,0));model.Evaluate(current);
            var plan=new[]{new PartCartLine{definitionId=head.Definition.id,install=true}};var planned=new NativePartBrowser(p,plan,true,"Shop",s=>100,(id,u)=>100);var replacement=planned.Entries.First(e=>e.Id==current.Id);planned.Evaluate(replacement);
            Check(planned.Plan!=null&&planned.Reference.peakHp>model.Reference.peakHp&&replacement.Change[0]<0,"Planned reference accounts for pending installs when evaluating a downgrade");
            var invalid=new NativePartBrowser(p,new[]{new PartCartLine{definitionId="missing-offer",install=true}},true,"Shop",s=>100,(id,u)=>100);var invalidItem=invalid.Entries.First();invalid.Evaluate(invalidItem);Check(invalid.PlanError!=null&&invalid.Reference==null&&invalidItem.Compatibility=="Unavailable","Invalid planned builds stay unavailable instead of falling back to installed parts");
            var installed=new NativePartBrowser(p,new PartCartLine[0],false,"Installed",s=>100,(id,u)=>100);foreach(var e in installed.Entries)installed.Evaluate(e);
            Check(installed.Entries.Where(e=>e.Proposed!=null).All(e=>Math.Abs(e.Change[0]??0)<.001&&Math.Abs(e.Change[2]??0)<.001),"Installed-item comparisons preserve exact wear and mass");
            var pistonOffer=model.Entries.First(e=>e.Definition.id==p.componentsPart(PartCategory.Pistons).definitionId);model.Evaluate(pistonOffer);
            var pistonParts=p.componentsPart(PartCategory.Pistons);string purchaseRole=InventoryUnits.Roles(p,car,pistonOffer.Definition)[0];
            var one=model.PreviewNewUnit(pistonOffer,purchaseRole,new[]{pistonParts.condition.elements[0].id});
            var two=model.PreviewNewUnit(pistonOffer,purchaseRole,pistonParts.condition.elements.Take(2).Select(x=>x.id));
            var expected=NativePartBrowser.Inspect(PartCart.Preview(p,car,new[]{new PartCartLine{action=CartAction.NewUnits,definitionId=pistonOffer.Definition.id,role=purchaseRole,quantity=2,install=true,positions=pistonParts.condition.elements.Take(2).Select(x=>x.id).ToList()}}));
            Check(one.Proposed!=null&&two.Proposed!=null&&Math.Abs(two.Proposed.peakHp-expected.peakHp)<.01&&Math.Abs(two.Proposed.peakTorque-expected.peakTorque)<.01,"Individual purchase preview matches the authoritative selected-position operation / one "+one.Proposed?.peakHp+" / two "+two.Proposed?.peakHp+" / expected "+expected.peakHp+" / "+one.Reason);

            Check(one.Price==PartsMarket.Quote(p,pistonOffer.Definition,InventoryUnits.Count(p,car,pistonOffer.Definition),true).cost,"Individual purchase uses the shared per-unit pricing calculation");
            Check(before==JsonUtility.ToJson(p),"Model evaluation never edits supplies, identities, wear, money or fitted parts");
            var riskProfile=JsonUtility.FromJson<PlayerProfile>(before);riskProfile.catalog=new MechanicalCatalog(game.vehicles.Select(v=>v.spec));
            var riskCam=riskProfile.catalog.Find(riskProfile.catalog.Id(car.vehicleId,PartCategory.Camshaft,1));riskCam.camLiftMm=30;
            var risky=new NativePartBrowser(riskProfile,new PartCartLine[0],false,"Shop",s=>100,(id,u)=>100);var riskyItem=risky.Entries.First(e=>e.Definition.id==riskCam.id);risky.Evaluate(riskyItem);
            var fitsQuery=new NativePartQuery{Compatibility="Compatible",InStockOnly=false};
            Check(riskyItem.Compatibility=="Compatible"&&riskyItem.Reason.Contains("spring travel")&&fitsQuery.Matches(riskyItem,p.cash),"Spring-travel and potential engine-damage warnings remain visible in Compatible");
            var springs=riskProfile.catalog.Find(riskProfile.catalog.Id(car.vehicleId,PartCategory.ValveSprings,1));springs.springMaxLiftMm=1;
            var riskyPlan=new NativePartBrowser(riskProfile,new[]{new PartCartLine{definitionId=springs.id,install=true}},true,"Shop",s=>100,(id,u)=>100);riskyItem=riskyPlan.Entries.First(e=>e.Definition.id==riskCam.id);riskyPlan.Evaluate(riskyItem);
            Check(riskyItem.Compatibility=="Compatible"&&riskyItem.Reason.Contains("spring travel")&&fitsQuery.Matches(riskyItem,p.cash),"Planned-build fit compatibility also includes parts carrying operating risks");
            var clone=JsonUtility.FromJson<PlayerProfile>(before);clone.catalog=new MechanicalCatalog(game.vehicles.Select(v=>v.spec));var cam=clone.catalog.Find(clone.catalog.Id(car.vehicleId,PartCategory.Camshaft,1));cam.followerInterface="probe-roller";var followers=clone.catalog.Find(clone.catalog.Id(car.vehicleId,PartCategory.Followers,1));followers.followerInterface="probe-roller";
            var a=new NativePartBrowser(clone,new PartCartLine[0],false,"Shop",s=>100,(id,u)=>100);var c=a.Entries.First(e=>e.Definition.id==cam.id);a.Evaluate(c);Check(c.Compatibility=="Requires supporting changes"&&c.Proposed==null,"Cam/follower dependency is distinguished from mounting incompatibility");
            var b=new NativePartBrowser(clone,new[]{new PartCartLine{definitionId=followers.id,install=true}},true,"Shop",s=>100,(id,u)=>100);c=b.Entries.First(e=>e.Definition.id==cam.id);b.Evaluate(c);Check(c.Compatibility=="Compatible"&&c.Proposed!=null,"Pending matching followers satisfy the cam dependency");
            var detached=JsonUtility.FromJson<PlayerProfile>(before);detached.catalog=catalog;AssemblyOperations.Detach(detached,detached.SelectedCar.instanceId);var bare=new NativePartBrowser(detached,new PartCartLine[0],false,"Shop",s=>100,(id,u)=>100);var wheel=bare.Entries.First(e=>e.Definition.id==catalog.Id(car.vehicleId,PartCategory.Wheels,1));bare.Evaluate(wheel);Check(wheel.Compatibility=="Compatible"&&wheel.Proposed==null&&fitsQuery.Matches(wheel,p.cash),"A fitting wheel remains compatible on an engine-less chassis without an invented dyno");
            var unitProfile=JsonUtility.FromJson<PlayerProfile>(before);unitProfile.catalog=catalog;var pistons=catalog.Id(car.vehicleId,PartCategory.Pistons,1);var role=InventoryUnits.Roles(unitProfile,unitProfile.SelectedCar,catalog.Find(pistons))[0];var unit=InventoryUnits.Buy(unitProfile,car.instanceId,pistons,role);
            var spares=new NativePartBrowser(unitProfile,new PartCartLine[0],false,"Inventory",s=>100,(id,u)=>100);var spare=spares.Entries.First(e=>e.AssetId==unit.element.id);spares.Evaluate(spare);Check(spare.Compatibility=="Compatible"&&spare.Position==null&&spare.Proposed!=null&&spare.RequiresMatchingSet&&fitsQuery.Matches(spare,p.cash),"A fitting loose unit has a labelled matching-set comparison without enabling individual installation");
            var pack=unitProfile.componentsPart(PartCategory.Pistons);pack.condition.elements[0].health=.1f;pack.condition.elements[1].health=.9f;pack.condition.health=.1f;var replacementUnit=InventoryUnits.Buy(unitProfile,car.instanceId,pack.definitionId,role);
            spares=new NativePartBrowser(unitProfile,new PartCartLine[0],false,"Inventory",s=>100,(id,u)=>100);spare=spares.Entries.First(e=>e.AssetId==replacementUnit.element.id);spares.Evaluate(spare);Check(spare.Change[3].HasValue,"Matched individual-unit preview is available: "+spare.Reason);double first=spare.Change[3].Value;spare.Position=pack.condition.elements[1].id;spare.Ready=false;spares.Evaluate(spare);
            Check(Math.Abs(first-90)<.001&&Math.Abs(spare.Change[3].Value-10)<.001&&pack.condition.elements[0].health==.1f,"Individual-unit preview follows the chosen cylinder condition without healing any actual element");
            foreach(var vehicle in game.vehicles){var carProfile=PlayerProfile.New(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);MechanicsOwnership.Ensure(carProfile,catalog);carProfile.cash=1000000;carProfile.reputation=1000;VehicleCollection.Buy(carProfile,catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
                var matrix=new NativePartBrowser(carProfile,new PartCartLine[0],false,"Shop",s=>100,(id,u)=>100);string immutable=JsonUtility.ToJson(carProfile);
                foreach(var category in new[]{PartCategory.HeadIntake,PartCategory.Cooling,PartCategory.Gearbox,PartCategory.Tires,PartCategory.Interior}){var item=matrix.Entries.First(e=>e.Definition.id==catalog.Id(vehicle.spec.id,category,1));matrix.Evaluate(item);Check(item.Compatibility=="Compatible"&&item.Proposed!=null,"Candidate fits and compares across all five systems: "+vehicle.spec.id+" / "+category);}
                foreach(var category in new[]{PartCategory.Pistons,PartCategory.Valves,PartCategory.Ignition,PartCategory.SparkPlugs,PartCategory.GlowPlugs,PartCategory.Tires,PartCategory.Wheels,PartCategory.Brakes}){
                    var offer=matrix.Entries.FirstOrDefault(e=>e.Definition.id==catalog.Id(vehicle.spec.id,category,0));if(offer==null||!catalog.Fits(vehicle.spec,offer.Definition))continue;
                    var roles=InventoryUnits.Roles(carProfile,carProfile.SelectedCar,offer.Definition);int size=InventoryUnits.Count(carProfile,carProfile.SelectedCar,offer.Definition);
                    Check(size>=1&&(category!=PartCategory.Tires&&category!=PartCategory.Wheels&&category!=PartCategory.Brakes||size==4)&&roles.All(role=>InventoryPricing.NewUnit(offer.Definition,size)>0),"Set topology and role pricing: "+vehicle.spec.id+" / "+category);
                    if(category==PartCategory.Wheels)Check(roles.SequenceEqual(new[]{"wheel"})&&InventoryUnits.Positions(carProfile,carProfile.SelectedCar,offer.Definition.id,"wheel").Length==4,"Rims expose four actual individually replaceable corner positions: "+vehicle.spec.id);
                    if(category==PartCategory.Brakes)Check(roles.Length==0,"Brake hardware retains its existing set topology: "+vehicle.spec.id);
                }
                Check(immutable==JsonUtility.ToJson(carProfile),"Varied-car previews preserve applied condition/resources: "+vehicle.spec.id);
            }
        }
        IEnumerator NativePurchaseChecks(WindowsKeyboardProbe input)
        {
            yield return Click(input,"partsSource:Shop");yield return Click(input,"partsClear");yield return WaitParts();
            var profile=game.Profile;var car=profile.SelectedCar;var pack=profile.componentsPart(PartCategory.Pistons);var definition=profile.catalog.Find(pack.definitionId);
            string id="new:"+definition.id,role=InventoryUnits.Roles(profile,car,definition)[0],first=pack.condition.elements[0].id,second=pack.condition.elements[1].id;
            var fittedPistonOffer=shell.PartBrowser.Entries.First(entry=>entry.Id==id);
            Check(fittedPistonOffer.StockUnits>0&&PartsMarket.Available(profile,definition)>0,"Deterministic browser fixture stocks the exact fitted piston offer before the default in-stock filter is exercised");
            yield return ClickPartCard(input,id);
            string before=JsonUtility.ToJson(profile);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);int builds=shell.PartBrowserBuildCount;
            Check(shell.Root.Q("partPurchaseMode:Complete set")==null&&shell.Root.Q("partPlanInstall")==null,"Details have one purchase action without duplicated mode, destination or quantity controls");
            yield return Click(input,"partAdd");
            Check(shell.ModalOpen&&shell.Root.Q<Button>("partPurchaseMode:Complete set").ClassListContains("selected")&&shell.Root.Q<FloatField>("partQuantity").value==1&&shell.Root.Q<Button>("partPurchaseDestination:Store").ClassListContains("selected"),"Unified dialog defaults to a complete set and storage");
            Check(shell.Root.Q<Label>("partPurchaseUnitPrice").text=="1 set · "+InventoryUnits.Count(profile,car,definition)+" units · "+DisplayUnits.Money(InventoryPricing.NewSet(definition))&&shell.Root.Q("partPurchasePositions").ClassListContains("hidden"),"Set size and price are explicit; storage needs no cylinder selection");
            yield return PartDialogClick(input,"partQuantityPlus");yield return PartDialogClick(input,"partQuantityPlus");
            Check(shell.Root.Q<FloatField>("partQuantity").value==3&&shell.Root.Q<Label>("partPurchaseSummary").text.Contains(DisplayUnits.Money(PartsMarket.Quote(profile,definition,InventoryUnits.Count(profile,car,definition),false,3).cost)),"Dialog quantity and exact total update together");
            yield return Click(input,"modalClose");yield return Click(input,"partAdd");Check(shell.Root.Q<FloatField>("partQuantity").value==1&&game.CartCount==0,"X discards unconfirmed buying choices and leaves the cart empty");
            Check(builds==shell.PartBrowserBuildCount,"Opening, editing and closing the initial purchase dialog does not rebuild browser comparisons");
            yield return PartDialogClick(input,"partPurchaseDestination:Install");
            Check(shell.Root.Q<Button>("purchasePosition:"+first).ClassListContains("selected")&&shell.Root.Q<Label>("positionWear:"+first).text.Contains("70%")&&shell.Root.Q<Label>("positionWear:"+second).text.Contains("20%")&&shell.Root.Q<Label>("positionTitle:"+first).text=="Piston 1","Complete installation shows actual member numbers and wear with all positions selected");
            Check(shell.Root.Q<Label>("positionFault:"+first).text.Contains("compression")&&shell.Root.Q<Label>("positionSpec:"+first).text.Contains(definition.name),"Actual fitted specification and faults appear in the same dialog");
            yield return PartDialogClick(input,"partQuantityPlus");yield return PartDialogClick(input,"partQuantityPlus");yield return Capture("purchase-set-install");yield return Click(input,"dialogAddtocart");yield return WaitPartDetail(id);
            Check(game.CartLines.Single().action==CartAction.NewSet&&game.CartLines.Single().quantity==3&&game.CartLines.Single().install&&before==JsonUtility.ToJson(profile),"Three sets stage with one installed; car and resources stay unchanged before checkout");
            Check(shell.Root.Q<Label>("partQueued").text.Contains("Install on "+VehicleCollection.DisplayName(profile.catalog,car))&&!shell.Root.Q("partCartReview").ClassListContains("hidden"),"Staged purchase names its installation car and exposes Review cart");
            yield return Click(input,"partReviewCart");Check(shell.CartPageOpen&&shell.Root.Q<Label>("cartDestination:"+NativeMenuShell.NativeCartRowKey(game.CartLines.Single())).text.Contains(VehicleCollection.DisplayName(profile.catalog,car)),"Purchase review shortcut opens the same planned installation in the cart");yield return Click(input,"cartBack");
            yield return TogglePresentationForChecks();yield return TogglePresentationForChecks();yield return WaitPartDetail(id);yield return Click(input,"partAdd");Check(shell.Root.Q<FloatField>("partQuantity").value==3&&game.CartCount==3,"Fixture presentation switch retains the last confirmed purchase and shared cart");int cancelBuilds=shell.PartBrowserBuildCount;yield return Click(input,"dialogCancel");Check(cancelBuilds==shell.PartBrowserBuildCount,"Canceling the reopened purchase draft does not rebuild browser comparisons");game.ClearNativeCart();yield return WaitPartDetail(id);
            int editBuilds=shell.PartBrowserBuildCount;yield return Click(input,"partAdd");
            Check(shell.ModalOpen&&shell.Root.Q<Button>("partPurchaseDestination:Install").ClassListContains("selected"),
                "Reopened purchase retains the confirmed Install draft / modal="+shell.ModalOpen+" / "+shell.PartBrowserPreparationState+" / "+shell.PartActionLastRejectedReasonForChecks);
            Check(editBuilds==shell.PartBrowserBuildCount,"Reopening the purchase dialog does not rebuild browser comparisons");
            yield return PartDialogClick(input,"purchasePosition:"+first);
            Check(shell.Root.Q<Button>("partPurchaseMode:Individual").ClassListContains("selected")&&shell.Root.Q<FloatField>("partQuantity").value==1&&shell.Root.Q<Label>("partPurchaseSummary").text.Contains("piston 1"),"Clicking a matching member switches to its explicit single replacement / "+shell.Root.Q<Label>("partPurchaseSummary").text);
            yield return PartDialogClick(input,"purchasePosition:"+second);yield return PartDialogClick(input,"partQuantityPlus");yield return PartDialogClick(input,"partQuantityPlus");
            Check(shell.Root.Q<Label>("partPurchaseSummary").text.Contains("Buy 4 units")&&shell.Root.Q<Label>("partPurchaseSummary").text.Contains("piston 1, piston 2")&&shell.Root.Q<Label>("partPurchaseSummary").text.Contains("Store 2 units")&&shell.Root.Q<Label>("partPurchaseSummary").text.Contains("Keep removed parts"),"Summary separates purchased count, exact replacements, spare units and retained originals");
            yield return Capture("purchase-individual-extras");yield return Click(input,"dialogCancel");yield return Click(input,"partAdd");Check(shell.Root.Q<Button>("partPurchaseMode:Complete set").ClassListContains("selected")&&shell.Root.Q<FloatField>("partQuantity").value==3,"Cancel retains the previous confirmed draft instead of publishing changes");
            yield return PartDialogClick(input,"partPurchaseMode:Individual");yield return PartDialogClick(input,"partSelectWorn");Check(shell.Root.Q<Button>("purchasePosition:"+first).ClassListContains("selected")&&!shell.Root.Q<Button>("purchasePosition:"+second).ClassListContains("selected"),"Worn shortcut selects members with at least 50 percent actual wear");
            yield return PartDialogClick(input,"partSelectFailed");Check(!shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy,"Failed shortcut selects only failed members; a repairable leak is not fabricated as a failed part");
            yield return PartDialogClick(input,"partSelectAll");Check(shell.Root.Q<FloatField>("partQuantity").value==pack.condition.elements.Length&&shell.Root.Q("partPurchasePositions").Query<Button>(className:"part-position-choice").ToList().All(b=>b.ClassListContains("selected")),"All selects actual matched units and expands quantity to cover them");
            yield return PartDialogClick(input,"partSelectClear");Check(!shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy,"An empty individual installation cannot stage");
            var number=shell.Root.Q<FloatField>("partQuantity");number.value=0;Check(number.value==1&&!shell.Root.Q<Button>("partQuantityMinus").enabledInHierarchy,"Quantity cannot drop below one");number.value=1000;Check(number.value==99&&!shell.Root.Q<Button>("partQuantityPlus").enabledInHierarchy,"Quantity caps at 99");number.value=2.5f;Check(number.value==99&&shell.Root.Q<Label>("partPurchaseError").text.Length>0,"Fractions are rejected without silently rounding a purchase");number.value=float.NaN;Check(number.value==99,"Non-finite quantities are rejected");
            yield return PartDialogClick(input,"partQuantity");input.Key(0x11,true);yield return Key(input,0x41);input.Key(0x11,false);yield return Key(input,0x34);yield return Key(input,0x0d);Check(number.value==4,"Real keyboard numeric entry commits a whole quantity in the shared dialog");
            yield return PartDialogClick(input,"purchasePosition:"+first);yield return PartDialogClick(input,"purchasePosition:"+second);number.value=1;Check(shell.Root.Q<Button>("purchasePosition:"+first).ClassListContains("selected")&&!shell.Root.Q<Button>("purchasePosition:"+second).ClassListContains("selected"),"Reducing quantity prunes excess targets in actual position order");number.value=4;yield return PartDialogClick(input,"purchasePosition:"+second);
            Check(before==JsonUtility.ToJson(profile)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Dialog editing never changes car/resources or saved files");
            Check(editBuilds==shell.PartBrowserBuildCount,"Dialog editing never rebuilds browser comparisons");
            yield return Click(input,"dialogAddtocart");yield return WaitPurchaseState(()=>game.CartLines.Count==1,"Confirmed individual purchase is published to the cart");var line=game.CartLines.Single();Check(line.action==CartAction.NewUnits&&line.quantity==4&&line.positions.SequenceEqual(new[]{first,second}),"Confirmation stages exact targets and purchased extras through the shared cart");
            Check(!game.StageNativePurchase(definition.id,role,99,false)&&line.quantity==4&&!game.StageNativePurchase(definition.id,role,1,true,new[]{"missing-position"}),"Invalid merged quantity and stale positions are rejected before cart mutation");
            var other=pack.condition.elements.Skip(2).Select(e=>e.health).ToArray();int loose=profile.looseEngineElements.Count;
            yield return Click(input,"partsCart");yield return Click(input,"cartCheckout");yield return Click(input,"dialogConfirm");yield return WaitPurchaseState(()=>game.CartCount==0&&game.Profile.componentsPart(PartCategory.Pistons).condition.elements.Take(2).All(e=>e.health==1),"Piston checkout publishes the exact replacement result");
            Check(game.CartCount==0&&game.Profile.componentsPart(PartCategory.Pistons).condition.elements.Take(2).All(e=>e.health==1)&&game.Profile.componentsPart(PartCategory.Pistons).condition.elements.Skip(2).Select(e=>e.health).SequenceEqual(other),"Checkout renews only selected pistons and retains all other condition");
            Check(game.Profile.looseEngineElements.Count==loose+4&&MechanicsOwnership.Validate(game.Profile,game.Profile.catalog)==null,"Checkout retains two purchased extras and two original members with valid identities");
            yield return Click(input,"cartBack");yield return WaitPartDetail(id);yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseDestination:Store");yield return Click(input,"dialogAddtocart");yield return WaitPurchaseState(()=>game.CartLines.Count==1,"Individual storage purchase is published to the cart");Check(game.CartLines.Single().quantity==4&&!game.CartLines.Single().install&&game.CartLines.Single().positions.Count==0,"Individual storage purchase needs no installed positions after replacements changed their identities");
            string staged=JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()});yield return Click(input,"partsCart");yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(game.CartLines.Single()));yield return Click(input,"dialogCancel");Check(staged==JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()}),"Existing cart position editing remains draft-only and cancellation preserves storage plan");game.ClearNativeCart();yield return new WaitForSecondsRealtime(.2f);yield return Click(input,"cartBack");
            yield return Click(input,"partBack");yield return WaitParts();var alternative=shell.PartBrowser.Entries.First(e=>e.Source=="New"&&e.Definition.category==PartCategory.Pistons&&e.Definition.id!=definition.id&&e.Compatibility=="Compatible"&&e.StockUnits>0&&PartsMarket.Available(profile,e.Definition)>0);yield return ClickPartCard(input,alternative.Id);yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseMode:Individual");
            Check(shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy,"A differing individual specification can be bought as a spare without requiring a fitted position");yield return PartDialogClick(input,"partPurchaseDestination:Install");Check(!shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy&&shell.Root.Q<Label>("partPurchaseNotice").text.Contains("fitted specification"),"Individual mixing is blocked only for installation, with a clear matched-set requirement");yield return PartDialogClick(input,"partPurchaseMode:Complete set");Check(shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy,"Complete matched-set replacement remains available for a new specification");yield return Capture("purchase-mismatched");yield return Click(input,"dialogCancel");
            yield return Click(input,"partBack");
            yield return WaitParts();
            yield return WaitPurchaseState(()=>shell.PartBrowserDetailId==null && !shell.ModalOpen &&
                shell.PartBrowserActionsEnabled && shell.PartBrowserWindowGeometryCurrentForChecks &&
                !shell.Root.Q("partsToolbar").ClassListContains("hidden") &&
                shell.Root.Q<Button>("partsFilters").enabledInHierarchy,
                "Part list is actionable again after closing the mismatched purchase and detail");
            yield return Click(input,"partsFilters");
            Check(shell.ModalOpen && shell.Root.Q<Button>("partCategory:Valves")!=null,
                "Real Filters click opens valve categories / "+shell.PartActionLastRejectedReasonForChecks);
            yield return PartDialogClick(input,"partCategory:Valves");yield return Click(input,"dialogApply");yield return WaitParts();
            var valve=shell.PartBrowser.Entries.First(e=>e.Source=="New"&&e.Definition.id==game.Profile.componentsPart(PartCategory.Valves).definitionId);yield return ClickPartCard(input,valve.Id);yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseMode:Individual");
            string valveRole=InventoryUnits.Roles(game.Profile,game.Profile.SelectedCar,valve.Definition).Last();yield return PartDialogClick(input,"partPurchaseRole:"+valveRole);yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return PartDialogClick(input,"partSelectAll");
            Check(shell.Root.Q("replacementGroup:Cylinder 1")!=null&&shell.Root.Q("partPurchasePositions").Query<Button>(className:"part-position-choice").ToList().Where(b=>!b.ClassListContains("hidden")).All(b=>InventoryUnits.Positions(game.Profile,game.Profile.SelectedCar,valve.Definition.id,valveRole).Contains(b.name.Substring("purchasePosition:".Length))),"Valve groups use real cylinders and only the selected intake/exhaust role");yield return Capture("purchase-valves");
            Check(shell.Root.Q("partPurchaseSummary").parent==shell.Root.Q("partPurchaseReview")&&shell.Root.Q("partPurchaseReview").parent!=shell.Root.Q<ScrollView>("modalContent"),"Exact purchase summary stays outside member scrolling");
            Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);Check(shell.Root.Q("modalContent").worldBound.xMax<=shell.Root.worldBound.xMax&&shell.Root.Q("modalActions").worldBound.yMax<=shell.Root.worldBound.yMax&&shell.Root.Q("partPurchaseQuantity").worldBound.width<shell.Root.Q("modalContent").worldBound.width,"Dialog quantities, scroll and fixed actions fit the compact viewport");Check(shell.Root.Q("partPurchaseReview").worldBound.yMax<=shell.Root.Q("modalActions").worldBound.yMin&&shell.Root.Q("modalContent").worldBound.yMax<=shell.Root.Q("partPurchaseReview").worldBound.yMin,"Long member lists cannot hide or overlap the purchase summary and actions");yield return Capture("purchase-compact");
            Screen.SetResolution(1920,1080,false);yield return new WaitForSecondsRealtime(.4f);yield return Capture("purchase-1080p");
            var target=new RenderTexture(3840,2160,24);target.Create();shell.Panel.targetTexture=target;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);Check(shell.Panel.scale==2&&shell.Root.Q("modalActions").worldBound.yMax<=shell.Root.worldBound.yMax,"Unified dialog retains bounded crisp 4K scaling");var previous=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(3840,2160,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,3840,2160),0,0);image.Apply();File.WriteAllBytes(Path.Combine(folder,"purchase-4k.png"),image.EncodeToPNG());RenderTexture.active=previous;shell.Panel.targetTexture=null;target.Release();Destroy(target);Destroy(image);
            Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);yield return Click(input,"dialogCancel");yield return Click(input,"partBack");yield return Click(input,"partsTab3");yield return new WaitForSecondsRealtime(.3f);
            string tiresId="new:"+game.Profile.componentsPart(PartCategory.Tires).definitionId;yield return ClickPartCard(input,tiresId);yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseDestination:Install");
            Check(shell.Root.Q<Label>("positionTitle:tire:0").text=="Front left"&&shell.Root.Q("replacementGroup:Front axle")!=null&&shell.Root.Q("replacementGroup:Rear axle")!=null,"Tires use the same purchase flow with exact corners grouped by axle");yield return PartDialogClick(input,"purchasePosition:tire:0");yield return Click(input,"dialogAddtocart");yield return WaitPurchaseState(()=>game.CartLines.Count==1,"Tire purchase is published to the cart");Check(game.CartLines.Single().action==CartAction.NewUnits&&game.CartLines.Single().positions.SequenceEqual(new[]{"tire:0"}),"A tire purchase stages only its selected corner");
            game.ClearNativeCart();
            yield return WaitPartDetail(tiresId);
            yield return Click(input,"partBack");
            Check(shell.PartBrowserDetailId==null,"Back closes the refreshed tire detail after clearing the purchase");
            yield return WaitParts();
            yield return Click(input,"partsTab0");
            Check(shell.Root.Q("partsTab0").ClassListContains("selected"),"Engine is selected before opening an individual used piston");
            yield return Click(input,"partsClear");yield return WaitParts();
            var used=shell.PartBrowser.Entries.First(e=>e.Source=="Used"&&e.Unit!=null&&e.Definition.id==definition.id);yield return ClickPartCard(input,used.Id);yield return Click(input,"partAdd");
            string usedBefore=JsonUtility.ToJson(game.Profile);var usedStock=game.Profile.inventory.dealer.First(d=>d.Id==used.AssetId);Check(!shell.Root.Q<FloatField>("partQuantity").enabledInHierarchy&&shell.Root.Q("partPurchaseMode:Complete set")==null&&shell.Root.Q<Label>("partPurchaseUnitPrice").text=="1 unit · "+DisplayUnits.Money(game.NativeUsedPrice(usedStock)),"Used individual is one exact asset at the actual dealer price, not a new bundle");Check(shell.Root.Q<Label>("partPurchaseCondition").text=="Used · 65% condition","Incoming used-unit condition is identified separately from the fitted member wear");
            yield return PartDialogClick(input,"partPurchaseDestination:Install");var usedTarget=InventoryUnits.Positions(game.Profile,game.Profile.SelectedCar,definition.id,role)[0];yield return PartDialogClick(input,"purchasePosition:"+usedTarget);yield return Capture("purchase-used-unit");yield return Click(input,"dialogAddtocart");yield return WaitPurchaseState(()=>game.CartLines.Count==1,"Used individual purchase is published to the cart");Check(game.CartLines.Single().action==CartAction.BuyUsed&&game.CartLines.Single().assetId==used.AssetId&&game.CartLines.Single().positions.SequenceEqual(new[]{usedTarget})&&usedBefore==JsonUtility.ToJson(game.Profile),"Used install stages the exact retained asset and explicit target without healing it");
            yield return Click(input,"partsCart");yield return Click(input,"cartCheckout");yield return Click(input,"dialogConfirm");yield return WaitPurchaseState(()=>game.CartCount==0&&game.Profile.componentsPart(PartCategory.Pistons).condition.elements[0].id==used.AssetId,"Used checkout publishes the exact retained asset");Check(game.Profile.componentsPart(PartCategory.Pistons).condition.elements[0].health==.65f&&MechanicsOwnership.Validate(game.Profile,game.Profile.catalog)==null,"Used checkout preserves its physical identity and wear when replacing the selected member");
            yield return Click(input,"cartBack");yield return Click(input,"partsSource:Shop");yield return Click(input,"partsClear");yield return WaitParts();var usedSet=shell.PartBrowser.Entries.First(e=>e.Source=="Used"&&e.Part?.instanceId=="used-piston-set-probe");yield return ClickPartCard(input,usedSet.Id);yield return Click(input,"partAdd");Check(!shell.Root.Q<FloatField>("partQuantity").enabledInHierarchy&&shell.Root.Q("partPurchaseMode:Individual")==null&&shell.Root.Q<Label>("partPurchaseSummary").text.Contains("Buy 1 set"),"Used sets remain exact retained kits instead of inventing splittable seller stock");yield return Click(input,"dialogCancel");Check(shell.Root.Q("partPurchaseReview")==null&&game.CartCount==0,"Closing the purchase removes its fixed review without leaking it into other dialogs");yield return Click(input,"partBack");
        }
        IEnumerator NativePartsChecks(WindowsKeyboardProbe input)
        {
            var original=game.Profile;var profileField=typeof(PrototypeGame).GetField("profile",BindingFlags.Instance|BindingFlags.NonPublic);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath),backup=File.Exists(ProfileStore.FilePath+".bak")?File.ReadAllBytes(ProfileStore.FilePath+".bak"):null;
            var fixture=DragLab.Domain.Mechanics.EngineWorkshop.Copy(original);fixture.catalog=original.catalog;fixture.cash=1000000;fixture.reputation=1000;
            foreach(var stock in fixture.inventory.market.parts.Where(s=>s.definitions.Any(id=>id.StartsWith(fixture.SelectedCar.vehicleId+"/",StringComparison.Ordinal))))stock.units=stock.initialUnits=Math.Max(stock.initialUnits,64);
            var pistonPack=fixture.componentsPart(PartCategory.Pistons);pistonPack.condition.elements[0].health=.3f;pistonPack.condition.elements[1].health=.8f;pistonPack.condition.elements[0].fault=ElementFault.CompressionLeak;pistonPack.condition.elements[0].severity=.35f;EngineElementService.RefreshAggregate(pistonPack.condition);var pistonRole=pistonPack.condition.elements[0].role;var spareUnit=InventoryUnits.Buy(fixture,fixture.SelectedCar.instanceId,pistonPack.definitionId,pistonRole);
            var dealerUnit=InventoryUnits.Buy(fixture,fixture.SelectedCar.instanceId,pistonPack.definitionId,pistonRole);fixture.looseEngineElements.Remove(dealerUnit);dealerUnit.element.health=.65f;fixture.inventory.dealer.Add(new DealerStock{unit=dealerUnit,isUnit=true,paidPrice=20});
            var secondDealerUnit=InventoryUnits.Buy(fixture,fixture.SelectedCar.instanceId,pistonPack.definitionId,pistonRole);fixture.looseEngineElements.Remove(secondDealerUnit);secondDealerUnit.element.health=.5f;fixture.inventory.dealer.Add(new DealerStock{unit=secondDealerUnit,isUnit=true,paidPrice=15});
            var dealerPack=InventoryUnits.Template(fixture,fixture.SelectedCar,fixture.catalog.Find(pistonPack.definitionId));dealerPack.instanceId="used-piston-set-probe";dealerPack.location=PartLocation.Inventory;dealerPack.condition.health=.7f;foreach(var e in dealerPack.condition.elements)e.health=.7f;fixture.inventory.dealer.Add(new DealerStock{part=dealerPack,paidPrice=90});
            var differentDefinition=fixture.catalog.Find(fixture.catalog.Id(fixture.SelectedCar.vehicleId,PartCategory.Pistons,1));
            var differentUnit=InventoryUnits.Buy(fixture,fixture.SelectedCar.instanceId,differentDefinition.id,InventoryUnits.Roles(fixture,fixture.SelectedCar,differentDefinition)[0]);fixture.looseEngineElements.Remove(differentUnit);differentUnit.element.health=.77f;fixture.inventory.dealer.Add(new DealerStock{unit=differentUnit,isUnit=true,paidPrice=30});
            try{
                PartsModelChecks(fixture);profileField.SetValue(game,fixture);ProfileStore.Save(fixture);game.ClearNativeCart();if(!shell.Visible)yield return SetPresentationForChecks(true);yield return Click(input,"navBuild");yield return Capture("parts-loading");yield return WaitParts();
                if(Environment.GetCommandLineArgs().Contains("--draglab-cart-only-verify")){yield return NativeCartChecks(input);yield break;}
                if(Environment.GetCommandLineArgs().Contains("--draglab-warnings-only-verify")){yield return NativeWarningsChecks(input);yield break;}
                if(Environment.GetCommandLineArgs().Contains("--draglab-block-only-verify")){yield return NativeBlockChecks(input);yield break;}
                if(Environment.GetCommandLineArgs().Contains("--draglab-workshop-only-verify")){yield return NativeMoveChecks(input);yield return NativeEngineChecks(input);yield return NativeBlockChecks(input);yield break;}
                if(Environment.GetCommandLineArgs().Contains("--draglab-purchase-only-verify")){yield return NativePurchaseChecks(input);yield break;}
                Check(game.ScreenName=="Parts"&&!shell.Root.Q("partsPage").ClassListContains("hidden"),"Build displays the native shared part browser");
                Check(shell.Root.Q("partsTabs").Query<Button>().ToList().Count==5,"Build has five broad category tabs");
                var cards=shell.Root.Q("partsGrid").Query<Button>(className:"part-card").ToList().Where(b=>!b.ClassListContains("hidden")).ToList();Check(cards.Count>=3&&cards[0].worldBound.yMin==cards[1].worldBound.yMin&&cards[2].worldBound.yMin>cards[0].worldBound.yMin,"Parts use a two-column card grid");yield return Capture("parts-grid");yield return ShopStabilityChecks(input);
                Check(shell.Root.Q("partsTabs").worldBound.height>=42&&shell.Root.Q("partsToolbar").worldBound.yMin>=shell.Root.Q("partsTabs").worldBound.yMax,"Part category tabs have a complete unclipped control height");
                int builds=shell.PartBrowserBuildCount;string before=JsonUtility.ToJson(game.Profile);byte[] saved=File.ReadAllBytes(ProfileStore.FilePath);
                yield return Click(input,"partsFilters");yield return PartDialogClick(input,"partCategory:HeadIntake");yield return PartDialogClick(input,"partCategory:Camshaft");yield return Click(input,"dialogCancel");Check(shell.PartQuery.Categories.Count==0,"Filter Cancel discards multi-select changes");
                yield return Click(input,"partsFilters");yield return PartDialogClick(input,"partCategory:HeadIntake");yield return PartDialogClick(input,"partDirection0:Increase");yield return Click(input,"dialogApply");yield return WaitParts();
                Check(shell.PartQuery.Categories.Contains(PartCategory.HeadIntake)&&shell.PartQuery.Direction[0]=="Increase","Filter Apply commits local subcategory and HP criteria");
                cards=shell.Root.Q("partsGrid").Query<Button>(className:"part-card").ToList().Where(b=>!b.ClassListContains("hidden")).ToList();Check(cards.Count>0&&cards.All(b=>shell.PartBrowser.Entries.First(e=>"partCard:"+e.Id==b.name).Change[0]>0),"Visible cards respect combined filters");
                string head="new:"+fixture.catalog.Id(fixture.SelectedCar.vehicleId,PartCategory.HeadIntake,1);yield return ClickPartCard(input,head);Check(!shell.Root.Q("partsDetail").ClassListContains("hidden")&&shell.Root.Q<NativeDynoPlot>("partDyno")!=null&&shell.Root.Q<NativeStatsPanel>("partStats")!=null,"Part details reuse the shared dyno and full comparison stats");PartDetailLayoutChecks();yield return Capture("part-comparison");
                Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);PartDetailLayoutChecks();yield return Capture("part-details-compact");Screen.SetResolution(1920,1080,false);yield return new WaitForSecondsRealtime(.4f);PartDetailLayoutChecks();yield return Capture("part-details-1080p");
                var detailTarget=new RenderTexture(3840,2160,24);detailTarget.Create();shell.Panel.targetTexture=detailTarget;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);PartDetailLayoutChecks();Check(shell.Panel.scale==2,"Part details retain shared crisp 4K scaling");var detailPrevious=RenderTexture.active;RenderTexture.active=detailTarget;var detailImage=new Texture2D(3840,2160,TextureFormat.RGB24,false);detailImage.ReadPixels(new Rect(0,0,3840,2160),0,0);detailImage.Apply();File.WriteAllBytes(Path.Combine(folder,"part-details-4k.png"),detailImage.EncodeToPNG());RenderTexture.active=detailPrevious;shell.Panel.targetTexture=null;detailTarget.Release();Destroy(detailTarget);Destroy(detailImage);
                Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
                var detailView=shell.Root.Q<ScrollView>("partsDetailScroll");detailView.ScrollTo(shell.Root.Q("partStats"));yield return new WaitForSecondsRealtime(.15f);float actionY=shell.Root.Q("partDetailActions").worldBound.yMin;yield return Click(input,"statsGroup:Engine");detailView.ScrollTo(shell.Root.Q("partDifferencesOnly"));yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"partDifferencesOnly");yield return new WaitForSecondsRealtime(.15f);Check(Math.Abs(actionY-shell.Root.Q("partDetailActions").worldBound.yMin)<1,"Expanded detail content cannot move the checkout actions");
                detailView.scrollOffset=Vector2.zero;yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"partInfo");Check(shell.ModalOpen,"Compact part information action opens the shared specifications dialog");yield return Click(input,"modalClose");
                yield return Click(input,"partBack");Check(shell.PartQuery.Categories.Contains(PartCategory.HeadIntake)&&shell.PartQuery.Direction[0]=="Increase","Returning from details retains browsing criteria");yield return Click(input,"partsSort");yield return PartDialogClick(input,"partSortBy:HP change");yield return PartDialogClick(input,"partSortDirection:Descending");yield return Click(input,"dialogApply");yield return WaitParts();Check(shell.PartQuery.Sort=="HP change"&&shell.PartQuery.Descending,"Sort supports magnitude and direction");
                Check(before==JsonUtility.ToJson(game.Profile)&&saved.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath))&&shell.PartBrowserBuildCount==builds,"Searching, filters, sorting and comparisons do not save or rebuild the source model");
                yield return Click(input,"partsClear");yield return WaitParts();string differentId="used:"+differentUnit.element.id;
                yield return ClickPartCard(input,differentId);
                Check(shell.Root.Q<NativeDynoPlot>("partDyno")!=null&&shell.Root.Q<NativeStatsPanel>("partStats")!=null&&shell.Root.Q<NativeStatsPanel>("partSpecificStats")!=null&&shell.Root.Q("partMatchingSetNotice")!=null,"Used unmatched piston retains dyno, specific and general comparisons with an explicit matching-set notice");
                Check(shell.PartBrowser.Entries.First(e=>e.Id==differentId).Position==null&&shell.Root.Q<Label>("partDetailPrice").text==DisplayUnits.Money(game.NativeUsedPrice(fixture.inventory.dealer.First(s=>s.Id==differentUnit.element.id))),"Matching-set estimate keeps the individual offer price and does not invent an installation position");
                yield return Capture("part-used-matching-set");yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseDestination:Install");
                Check(!shell.Root.Q<Button>("dialogAddtocart").enabledInHierarchy&&shell.Root.Q<Label>("partPurchaseNotice").text.Contains("fitted specification"),"The matching-set graph does not permit buying an unmatched unit for individual installation");
                yield return Click(input,"dialogCancel");yield return Click(input,"partBack");
                foreach(var category in new[]{PartCategory.Pistons,PartCategory.Brakes,PartCategory.Cooling}){
                    if(!shell.Root.Q("partsDetail").ClassListContains("hidden"))yield return Click(input,"partBack");yield return Click(input,"partsTab"+(int)NativePartBrowser.Section(category));yield return Click(input,"partsClear");yield return WaitParts();string part="new:"+fixture.catalog.Id(fixture.SelectedCar.vehicleId,category,1);
                    yield return ClickPartCard(input,part);
                    Check(!shell.Root.Q("partsDetail").ClassListContains("hidden")&&shell.Root.Q<Label>("partDetailTitle").text.Contains(fixture.catalog.Find(part.Substring(4)).name),"Real mouse opens the requested visible category detail: "+category);
                    var effects=shell.Root.Q<NativeStatsPanel>("partStats");var own=shell.Root.Q<NativeStatsPanel>("partSpecificStats");
                    var oracleSource=JsonUtility.ToJson(game.Profile);var oracleCar=game.Profile.SelectedCar;
                    var oracleCurrent=NativePartBrowser.Inspect(InspectionBuild.Capture(game.Profile,oracleCar));
                    var oraclePlan=PartCart.Preview(game.Profile,oracleCar,new[]{new PartCartLine{action=CartAction.NewSet,definitionId=part.Substring("new:".Length),quantity=1,install=true}});
                    var oracleProposed=NativePartBrowser.Inspect(oraclePlan);
                    var expectedGroups=NativeStatCatalog.PartEffects(oracleCurrent,oracleProposed,new[]{category});
                    Check(oracleSource==JsonUtility.ToJson(game.Profile),"Independent "+category+" comparison oracle leaves source profile unchanged");
                    var actualGroupIds=effects.Query<Button>().ToList().Where(button=>button.name.StartsWith("statsGroup:",StringComparison.Ordinal)).Select(button=>button.name.Substring("statsGroup:".Length)).OrderBy(value=>value,StringComparer.Ordinal).ToArray();
                    Check(actualGroupIds.SequenceEqual(expectedGroups.Select(group=>group.Id).OrderBy(value=>value,StringComparer.Ordinal)),"Rendered "+category+" comparison uses the independent reference group filter");
                    foreach(var group in expectedGroups){
                        var header=effects.Q<Button>("statsGroup:"+group.Id);shell.Root.Q<ScrollView>("partsDetailScroll").ScrollTo(header);yield return new WaitForSecondsRealtime(.15f);yield return Click(input,header);
                    }
                    Check(own!=null&&effects.Q("stat:wheelMass")==null&&effects.Q("stat:wheelInertia")==null&&effects.Q("stat:gearRatio:0")==null,"Rendered "+category+" comparison omits unrelated wheel and gearbox specifications");
                    Check(category!=PartCategory.Brakes||effects.Q("stat:brakeG")!=null&&effects.Q("stat:peakHp")==null&&effects.Q("stat:compression")==null,"Rendered brake comparison has stopping effects without engine-output/geometry rows");
                    Check(category!=PartCategory.Cooling||effects.Q("stat:radiatorRejection")!=null&&effects.Q("stat:clutchCapacity")==null&&effects.Q("stat:oilCapacity")==null,"Rendered radiator comparison has cooling effects without unrelated coupling/oil-pan ratings");
                    var firstHeader=effects.Query<Button>().ToList().First(b=>b.name.StartsWith("statsGroup:"));shell.Root.Q<ScrollView>("partsDetailScroll").ScrollTo(firstHeader);yield return new WaitForSecondsRealtime(.15f);yield return Capture("part-scope-"+category.ToString().ToLowerInvariant()+"-effects");shell.Root.Q<ScrollView>("partsDetailScroll").scrollOffset=Vector2.zero;yield return new WaitForSecondsRealtime(.15f);yield return Capture("part-scope-"+category.ToString().ToLowerInvariant());
                }
                yield return Click(input,"partBack");yield return Click(input,"partsTab0");yield return Click(input,"partsClear");yield return Click(input,"partsFilters");yield return PartDialogClick(input,"partCategory:HeadIntake");yield return PartDialogClick(input,"partDirection0:Increase");yield return Click(input,"dialogApply");yield return WaitParts();


                yield return ClickPartCard(input,head);yield return Click(input,"partAdd");yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return Click(input,"dialogAddtocart");yield return WaitPurchaseState(()=>game.CartCount==1,"Planned set purchase is published to the cart");
                Check(game.CartCount==1&&before==JsonUtility.ToJson(game.Profile),"Planning installation stages one complete set without touching the car");
                yield return Click(input,"partBack");
                yield return WaitParts();
                yield return WaitPurchaseState(()=>shell.PartBrowserActionsEnabled&&shell.PartBrowserWindowGeometryCurrentForChecks&&
                    !shell.Root.Q("partsToolbar").ClassListContains("hidden")&&shell.Root.Q<Button>("partsFilters").enabledInHierarchy,
                    "Returned parts list is actionable before opening filters for the staged plan");
                yield return Click(input,"partsFilters");
                Check(shell.ModalOpen&&shell.Root.Q<Button>("partReference:Planned build")!=null,
                    "Real Filters click opens the planned-build option after cart staging / "+shell.PartActionLastRejectedReasonForChecks);
                yield return PartDialogClick(input,"partReference:Planned build");yield return Click(input,"dialogApply");yield return WaitParts();
                Check(shell.PartsPlanned&&shell.PartBrowser.TypedPlan!=null,"Compatibility reference switches to the same pending cart plan");
                yield return TogglePresentationForChecks();Check(!shell.Visible&&game.CartCount==1,"Fixture presentation switch exposes the legacy parts interface with the same staged cart");yield return TogglePresentationForChecks();Check(shell.Visible&&game.CartCount==1&&shell.PartsPlanned,"Fixture presentation switch returns to native Build without losing filters or plan");
                yield return Click(input,"partsCart");Check(shell.CartPageOpen&&!shell.ModalOpen&&shell.Root.Q<NativeDynoPlot>("cartDyno")!=null,"Cart page shows cumulative actual-condition and no-wear curves");yield return Capture("parts-cart");yield return Click(input,"cartCheckout");
                string failed=JsonUtility.ToJson(game.Profile);using(var locked=new FileStream(ProfileStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)){yield return Click(input,"dialogConfirm");Check(shell.ModalOpen&&game.CartCount==1&&failed==JsonUtility.ToJson(game.Profile),"Failed durable checkout keeps the cart and applied assets intact");}
                yield return Click(input,"dialogConfirm");yield return WaitPurchaseState(()=>game.CartCount==0&&MechanicsOwnership.Definitions(game.Profile,game.Profile.SelectedCar)[PartCategory.HeadIntake]==fixture.catalog.Id(fixture.SelectedCar.vehicleId,PartCategory.HeadIntake,1),"Planned set checkout publishes the exact installed definition");Check(!shell.ModalOpen,"Confirmed checkout closes its confirmation after applying the quoted set");
                Check(MechanicsOwnership.Validate(game.Profile,game.Profile.catalog)==null,"Checkout preserves valid ownership and exact component identities");
                yield return Click(input,"cartBack");yield return Click(input,"partsSource:Installed");yield return WaitParts();Check(shell.PartBrowser.Entries.All(e=>e.Source=="Installed"),"Installed source contains only actual fitted components");
                yield return Click(input,"partsSource:Inventory");yield return WaitParts();Check(shell.PartBrowser.Entries.Any(e=>e.Part?.definitionId==fixture.catalog.Id(fixture.SelectedCar.vehicleId,PartCategory.HeadIntake,0)),"Replaced OEM set remains accessible in retained inventory");
                yield return ClickPartCard(input,spareUnit.element.id);yield return Click(input,"partPosition");yield return PartDialogClick(input,"partUnitPosition:Cylinder 2 / "+pistonRole);yield return Click(input,"dialogApply");
                yield return WaitPartDetail(spareUnit.element.id);
                var chosen=shell.PartBrowser.Entries.First(e=>e.AssetId==spareUnit.element.id);
                Check(Math.Abs(chosen.Change[3].Value-20)<.001,"Native position choice previews the explicitly selected cylinder");
                yield return Click(input,"partBack");
                Check(shell.PartBrowserDetailId==null,"Back closes the refreshed individual-position detail");
                yield return WaitParts();
                yield return RevealPartCard(spareUnit.element.id);
                Check(PartCard(spareUnit.element.id).Query<Label>().ToList().Any(l=>l.text.Contains("+20 pp")),"Returning to the grid refreshes the unit card's selected-position condition delta");
                foreach(string index in new[]{"1","2","3","4","0"}){yield return Click(input,"partsTab"+index);Check(shell.Root.Q<Button>("partsTab"+index).ClassListContains("selected"),"Build category selection works: "+index);}
                Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);Check(shell.Root.Q("partsTabs").worldBound.xMax<=shell.Root.worldBound.xMax&&shell.Root.Q("partsToolbar").worldBound.xMax<=shell.Root.worldBound.xMax,"Tabs and browser tools fit the compact viewport");yield return Capture("parts-compact");
                Screen.SetResolution(1920,1080,false);yield return new WaitForSecondsRealtime(.4f);yield return Capture("parts-1080p");
                var target=new RenderTexture(3840,2160,24);target.Create();shell.Panel.targetTexture=target;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);Check(shell.Panel.scale==2&&shell.Root.Q("partsTabs").worldBound.xMax<=shell.Root.worldBound.xMax,"Build uses shared crisp 4K scaling and anchored tabs");
                var previous=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(3840,2160,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,3840,2160),0,0);image.Apply();File.WriteAllBytes(Path.Combine(folder,"parts-4k.png"),image.EncodeToPNG());RenderTexture.active=previous;shell.Panel.targetTexture=null;target.Release();Destroy(target);Destroy(image);
                Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);yield return NativePurchaseChecks(input);yield return NativeCartChecks(input);
                Check(shell.Root.Query<VisualElement>().ToList().All(e=>e.tabIndex==-1)&&errors==0,"Build retains the no-Tab contract with no runtime errors");
            }finally{
                if(shell.ModalOpen)typeof(NativeMenuShell).GetMethod("CloseDialog",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);profileField.SetValue(game,original);game.settings=original.driving;game.ClearNativeCart();game.DiscardPreviews();ProfileStore.Flush();SqliteStateStore.Invalidate();File.WriteAllBytes(ProfileStore.FilePath,disk);if(backup!=null)File.WriteAllBytes(ProfileStore.FilePath+".bak",backup);game.QueueNativeNavigation("Garage");Screen.SetResolution(1280,720,false);
            }
        }
#endif
    }
}
