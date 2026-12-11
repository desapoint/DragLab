using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuShell
    {
        bool engineMarketOpen;bool enginePageOpen;string engineDetailId,engineViewKey,engineReferenceId,engineSearch="";PlayerProfile engineViewProfile;CartRowsSnapshot engineCartView;
        VisualElement enginePage,engineContent,engineActions;ScrollView engineScroll;Label engineTitle;Button engineRename;
        readonly List<RacingSurface> engineSurfaces=new List<RacingSurface>();readonly Dictionary<string,bool> engineCollapsed=new Dictionary<string,bool>();
        internal int EngineViewBuildCount{get;private set;}
        void EngineSurface(VisualElement owner,RacingSurface.Kind kind){AddSurface(owner,kind);engineSurfaces.Add(owner.Q<RacingSurface>());}
        void AddEngineTypedStats(VisualElement parent,InspectionStatPresentation presentation,Action<VisualElement,RacingSurface.Kind> decorate=null,string summaryName=null)
        {
            if(presentation==null)return;
            decorate??=EngineSurface;
            foreach(var section in presentation.Sections){var panel=new NativeStatsPanel(section,presentation.HasProposed,SharedUnitSettings.Current,engineCollapsed,
                    row=>OpenDialog(row.Label,row.Information,new[]{new DialogAction("Close",CloseDialog)}),decorate);
                if(summaryName!=null&&section.View==InspectionStatViews.TuningSummary)panel.name=summaryName;
                parent.Add(panel);}
        }
        void AddEngineTypedDyno(VisualElement parent,string id,CartPhysicalPreview current,CartPhysicalPreview proposed,CartHealthyInspectionPreview healthy,string proposedLabel)
        {
            if(proposed==null)return;var series=new List<NativeDynoSeries>();
            if(current!=null)series.Add(new NativeDynoSeries("Current","Current",current.Inspection,NativeDynoStyle.Primary));
            series.Add(new NativeDynoSeries("Proposed",proposedLabel,proposed.Inspection,NativeDynoStyle.Alternative));
            if(healthy!=null)series.Add(new NativeDynoSeries("NoWear","No wear",healthy.Inspection,NativeDynoStyle.Reference));
            parent.Add(new NativeDynoPanel(series,SharedUnitSettings.Current.torque,id+"Dyno"));
        }
        Button EngineButton(VisualElement parent,string id,string caption,Action action,bool primary=false)
        {var b=new Button(action){name=id,text=caption,focusable=false,tabIndex=-1};b.AddToClassList("action-button");if(primary)b.AddToClassList("primary-action");parent.Add(b);EngineSurface(b,primary?RacingSurface.Kind.Action:RacingSurface.Kind.SecondaryAction);return b;}
        void InitializeNativeEngines()
        {
            enginePage=new VisualElement{name="enginePage"};enginePage.AddToClassList("car-details-page");enginePage.AddToClassList("hidden");root.Q(className:"workspace").Add(enginePage);
            var heading=new VisualElement();heading.AddToClassList("car-details-heading");enginePage.Add(heading);
            var back=new Button(()=>{if(engineDetailId!=null){engineDetailId=null;engineViewKey=null;}else enginePageOpen=false;Refresh();}){name="engineBack",focusable=false,tabIndex=-1};back.AddToClassList("action-button");back.AddToClassList("car-back-button");heading.Add(back);AddSurface(back,RacingSurface.Kind.SecondaryAction);back.Add(new FilledMenuIcon("Back"));
            engineTitle=new Label("Engines"){name="engineTitle",enableRichText=false};engineTitle.AddToClassList("car-detail-title");heading.Add(engineTitle);
            engineRename=new Button(OpenEngineRename){name="engineRename",focusable=false,tabIndex=-1,tooltip="Rename engine"};engineRename.AddToClassList("action-button");engineRename.AddToClassList("car-rename-button");heading.Add(engineRename);AddSurface(engineRename,RacingSurface.Kind.SecondaryAction);engineRename.Add(new FilledMenuIcon("Pencil"));
            var cartButton=new Button(()=>{enginePageOpen=false;OpenNativeCart();Refresh();}){name="engineCart",text="Cart",focusable=false,tabIndex=-1};cartButton.AddToClassList("action-button");heading.Add(cartButton);AddSurface(cartButton,RacingSurface.Kind.SecondaryAction);
            var frame=new VisualElement();frame.AddToClassList("car-details-frame");enginePage.Add(frame);AddSurface(frame,RacingSurface.Kind.Panel);
            engineScroll=new ScrollView{name="engineScroll",horizontalScrollerVisibility=ScrollerVisibility.Hidden};engineScroll.AddToClassList("car-details-scroll");frame.Add(engineScroll);engineContent=new VisualElement{name="engineContent"};engineContent.AddToClassList("car-details-content");engineScroll.Add(engineContent);
            engineActions=new VisualElement{name="engineActions"};engineActions.AddToClassList("car-details-actions");enginePage.Add(engineActions);
        }
        void RefreshEngines(string route)
        {
            if(route!="Parts"&&route!="Settings")enginePageOpen=false;
            enginePage.EnableInClassList("hidden",route!="Parts"||!enginePageOpen);if(route!="Parts"||!enginePageOpen)return;
            var cartView=CartRowsSnapshot.Capture(game.CartLines);var units=SharedUnitSettings.Current;
            string key=game.Profile.revision+"/"+engineMarketOpen+"/"+engineDetailId+"/"+engineReferenceId+"/"+units.speed+"/"+units.pressure+"/"+units.torque;
            if(engineViewProfile==game.Profile&&engineViewKey==key&&engineCartView!=null&&engineCartView.RawEquals(cartView))return;engineViewProfile=game.Profile;engineViewKey=key;engineCartView=cartView;EngineViewBuildCount++;
            foreach(var s in engineSurfaces)surfaces.Remove(s);engineSurfaces.Clear();var offset=engineScroll.scrollOffset;engineContent.Clear();engineActions.Clear();
            var engine=game.Profile.engines.Find(e=>e.instanceId==engineDetailId);if(engineDetailId!=null&&engine==null)engineDetailId=null;
            engineRename.EnableInClassList("hidden",engine==null);engineTitle.text=engine==null?"Engines":AssemblyOperations.DisplayName(game.Profile,engine);
            if(engine==null)BuildEngineGrid();else BuildEngineDetail(engine);ExcludeTabTraversal();engineScroll.schedule.Execute(()=>engineScroll.scrollOffset=offset);
        }
        void BuildEngineGrid()
        {
            EngineButton(engineContent,"engineMarketToggle",engineMarketOpen?"Owned engines":"Engine shop",()=>{engineMarketOpen=!engineMarketOpen;engineViewKey=null;engineScroll.scrollOffset=Vector2.zero;Refresh();});
            if(engineMarketOpen){BuildEngineMarket();return;}
            var search=new TextField{name="engineSearch",value=engineSearch,maxLength=128};search.AddToClassList("setting-text");search.AddToClassList("owned-car-search");engineContent.Add(search);search.tooltip="Search engine names / models";
            var grid=new VisualElement{name="engineGrid"};grid.AddToClassList("owned-cars-grid");engineContent.Add(grid);
            foreach(var engine in game.Profile.engines.OrderBy(e=>AssemblyOperations.DisplayName(game.Profile,e),StringComparer.OrdinalIgnoreCase)){
                string id=engine.instanceId;var card=new Button(()=>{engineDetailId=id;engineReferenceId=null;engineViewKey=null;engineScroll.scrollOffset=Vector2.zero;Refresh();}){name="engineCard:"+id,focusable=false,tabIndex=-1};card.AddToClassList("owned-car-card");card.AddToClassList("clickable-panel");grid.Add(card);EngineSurface(card,RacingSurface.Kind.Panel);
                var title=new Label(AssemblyOperations.DisplayName(game.Profile,engine)){enableRichText=false};title.AddToClassList("car-card-title");card.Add(title);card.Add(new Label(game.Profile.catalog.Spec(engine.vehicleDefinitionId).displayName+" · #"+id.Substring(Math.Max(0,id.Length-6))){enableRichText=false});
                card.Add(new Label(string.IsNullOrEmpty(engine.parentVehicleId)?InventoryLocation(SharedInventory.StorageOf(engine.storageId)):InventoryLocation(engine.parentVehicleId)){enableRichText=false});
                var parts=EngineWorkshop.Parts(game.Profile,engine);card.Add(new Label(parts.Length+" parts · "+(parts.Length==0?"—":parts.Average(i=>i.condition.health).ToString("P0"))+" condition"));
                int faults=parts.Count(i=>i.condition.failed||EngineElements.NeedsService(i.condition));var status=new Label(EngineWorkshop.Missing(game.Profile,engine).Length+" missing · "+faults+" need service");status.AddToClassList(faults>0?"car-warning":"car-identity");card.Add(status);
                card.Query<VisualElement>().ForEach(e=>{if(e!=card)e.pickingMode=PickingMode.Ignore;});
            }
            void Filter(){foreach(var e in game.Profile.engines){var name=AssemblyOperations.DisplayName(game.Profile,e)+" "+game.Profile.catalog.Spec(e.vehicleDefinitionId).displayName;grid.Q("engineCard:"+e.instanceId).EnableInClassList("hidden",!name.ToLowerInvariant().Contains(engineSearch.Trim().ToLowerInvariant()));}}
            search.RegisterValueChangedCallback(e=>{engineSearch=e.newValue;Filter();});Filter();if(game.Profile.engines.Count==0)engineContent.Add(new Label("No owned engines"));
        }
        void BuildEngineMarket()
        {
            var p=game.Profile;
            engineContent.Add(new Label("Stock refreshes with the dealership · every 3 completed races"));
            var search=new TextField{name="engineMarketSearch",value=engineSearch,maxLength=128};search.AddToClassList("setting-text");engineContent.Add(search);
            var grid=new VisualElement{name="engineMarketGrid"};grid.AddToClassList("owned-cars-grid");engineContent.Add(grid);
            foreach(var offer in p.inventory.market.engines.Where(o=>!o.used||o.quantity>0)){
                string id=offer.id;var spec=p.catalog.Spec(offer.model);int price=PartsMarket.EnginePrice(offer);
                var card=new Button(()=>OpenEngineMarketPurchase(id)){name="engineOffer:"+id,focusable=false,tabIndex=-1};card.AddToClassList("owned-car-card");card.AddToClassList("clickable-panel");grid.Add(card);EngineSurface(card,RacingSurface.Kind.Panel);
                card.Add(new Label(spec.displayName+" · OEM engine"){enableRichText=false});
                card.Add(new Label((offer.used?"Used":"New")+" · "+offer.parts.Average(i=>i.condition.health).ToString("P0")+" condition · "+offer.parts.Count+" parts"));
                card.Add(new Label(offer.quantity>0?offer.quantity+" in stock":"Express delivery · +10%"));card.Add(new Label(DisplayUnits.Money(price)));
                card.tooltip="Buy into storage; swap or prepare later. Chassis compatibility is checked at installation.";
                card.Query<VisualElement>().ForEach(e=>{if(e!=card)e.pickingMode=PickingMode.Ignore;});
            }
            void Filter(){foreach(var o in p.inventory.market.engines){var card=grid.Q("engineOffer:"+o.id);if(card!=null)card.EnableInClassList("hidden",!(p.catalog.Spec(o.model).displayName+" "+(o.used?"used":"new")).ToLowerInvariant().Contains(engineSearch.Trim().ToLowerInvariant()));}}
            search.RegisterValueChangedCallback(e=>{engineSearch=e.newValue;Filter();});Filter();if(grid.childCount==0)engineContent.Add(new Label("No engines in stock"));
        }
        void OpenEngineMarketPurchase(string id)
        {
            var offer=game.Profile.inventory.market.engines.Find(o=>o.id==id);if(offer==null)return;
            long revision=game.Profile.revision;int price=PartsMarket.EnginePrice(offer);string snapshot=JsonUtility.ToJson(offer);
            var error=new Label{name="enginePurchaseError",enableRichText=false};error.AddToClassList("car-critical");bool valid=true;
            try{PartsMarket.BuyEngine(EngineWorkshop.Copy(game.Profile),id,price);}catch(Exception e){valid=false;error.text=e.Message;}
            OpenDialog("Buy engine",DisplayUnits.Money(price)+" · Balance "+DisplayUnits.Money(game.Profile.cash)+(offer.quantity==0?" · Express delivery included (+10%)":""),new[]{new DialogAction("Cancel",CloseDialog),new DialogAction("Buy",()=>{
                if(game.CartCount>0){error.text="Checkout or clear the cart first.";return;}
                if(!game.CommitEngineAction(revision,p=>{var current=p.inventory.market.engines.Find(o=>o.id==id);if(current==null||!SnapshotEquality.Serialized(snapshot,current))throw new InvalidOperationException("Engine offer changed. Review again.");PartsMarket.BuyEngine(p,id,price);})){error.text=game.NativeNotice;return;}
                CloseDialog();engineViewKey=null;partsStateKey=null;Refresh();
            },true)},populate:content=>{
                content.Add(new Label(game.Profile.catalog.Spec(offer.model).displayName+" · stock configuration · store in garage"){enableRichText=false});
                content.Add(new Label("Oil "+offer.engine.fluids.oilLitres.ToString("0.##")+" L · coolant "+offer.engine.fluids.coolantLitres.ToString("0.##")+" L"));
                foreach(var section in offer.parts.GroupBy(i=>NativePartBrowser.Section(game.Profile.catalog.Find(i.definitionId).category))){content.Add(new Label(NativePartBrowser.SectionNames[(int)section.Key]));foreach(var item in section)content.Add(new Label(game.Profile.catalog.Find(item.definitionId).name+" · "+item.condition.health.ToString("P0")){enableRichText=false});}content.Add(error);
            });root.Q<Button>("dialogBuy").SetEnabled(valid&&game.CartCount==0);ExcludeTabTraversal();
        }
        void OpenEngineRename()
        {
            var engine=game.Profile.engines.Find(e=>e.instanceId==engineDetailId);if(engine==null)return;string id=engine.instanceId;long revision=game.Profile.revision;
            var input=new TextField{name="engineName",value=engine.customName??"",maxLength=VehicleCollection.NameLimit};input.AddToClassList("setting-text");var error=new Label{name="engineNameError",enableRichText=false};error.AddToClassList("car-critical");
            OpenDialog("Rename engine",null,new[]{new DialogAction("Cancel",CloseDialog),new DialogAction("Save",()=>{if(!game.RenameNativeEngine(id,revision,input.value)){error.text=game.NativeNotice;return;}CloseDialog();engineViewKey=null;Refresh();},true)},populate:content=>{content.Add(input);content.Add(new Label("Blank: "+game.Profile.catalog.Spec(engine.vehicleDefinitionId).displayName+" engine"));content.Add(error);});input.Focus();ExcludeTabTraversal();
        }
        OwnedCar EngineReference(EngineAssemblyInstance engine)
        {
            var p=game.Profile;return p.cars.Find(c=>c.instanceId==(engine.parentVehicleId??engineReferenceId))??p.cars.Find(c=>c.instanceId==engineReferenceId&&AssemblyOperations.Fits(engine,c))??p.cars.Find(c=>c.instanceId==p.selectedOwnedVehicleId&&AssemblyOperations.Fits(engine,c))??p.cars.FirstOrDefault(c=>AssemblyOperations.Fits(engine,c));
        }
        void EngineComparison(VisualElement parent,CarInspection current,CarInspection proposed,string id,Action<VisualElement,RacingSurface.Kind> decorate,bool detailed=true,CarInspection healthy=null,Action<NativeStatDefinition,NativeStatsPanel> info=null,string proposedLabel="With engine")
        {
            if(proposed==null){parent.Add(new Label("Dyno unavailable · choose a compatible chassis"));return;}
            var series=new List<NativeDynoSeries>();if(current!=null)series.Add(new NativeDynoSeries("Current","Current car",current,NativeDynoStyle.Primary));series.Add(new NativeDynoSeries("Engine",proposedLabel,proposed,NativeDynoStyle.Alternative));if(healthy!=null)series.Add(new NativeDynoSeries("NoWear","No wear",healthy,NativeDynoStyle.Reference));parent.Add(new NativeDynoPanel(series,SharedUnitSettings.Current.torque,id+"Dyno"));
            NativeStatsPanel quick=null;quick=new NativeStatsPanel(current??proposed,SharedUnitSettings.Current,new[]{NativeStatCatalog.TuningSummary()},new Dictionary<string,bool>(),d=>{if(info!=null)info(d,quick);else OpenDialog(d.Label,d.InfoExplanation(quick.Current,quick.Proposed),new[]{new DialogAction("Close",CloseDialog)});},decorate,current==null?null:proposed){name=id+"Summary"};parent.Add(quick);
            if(detailed){NativeStatsPanel full=null;var groups=NativeStatCatalog.Groups(current??proposed,proposed).Select(g=>new NativeStatGroup(g.Id,g.Title,g.Definitions.ToArray()){InitiallyCollapsed=true,Children=g.Children});full=new NativeStatsPanel(current??proposed,SharedUnitSettings.Current,groups,engineCollapsed,d=>OpenDialog(d.Label,d.InfoExplanation(full.Current,full.Proposed),new[]{new DialogAction("Close",CloseDialog)}),decorate,current==null?null:proposed){name=id+"Stats"};parent.Add(full);}
        }
        void BuildEngineDetail(EngineAssemblyInstance engine)
        {
            var p=game.Profile;bool stored=string.IsNullOrEmpty(engine.parentVehicleId);string id=engine.instanceId;var reference=EngineReference(engine);var workshopTarget=reference??(stored?p.SelectedCar:null);EngineWorkshopPreviewResult workshop=null;string error=null;
            if(workshopTarget!=null){workshop=OrderedCartQueryProjection.PreviewEngineWorkshop(p,id,workshopTarget.instanceId,CartQueryInput.Capture(game.CartLines),PrototypeGame.CartReservationsForQuery(p),PrototypeGame.CartQueryClock(),EngineWorkshopPreviewView.Detail);error=workshop.Failure?.ErrorMessage;}
            engineContent.Add(new Label(stored?InventoryLocation(SharedInventory.StorageOf(engine.storageId)):InventoryLocation(engine.parentVehicleId)){name="engineLocation",enableRichText=false});
            var actions=engineActions;
            if(stored){EngineButton(actions,"enginePrepare","Prepare parts",()=>OpenEnginePartPicker(id));EngineButton(actions,"engineSwap","Swap / install",()=>OpenEngineSwap(id),true).SetEnabled(p.cars.Any(c=>AssemblyOperations.Fits(engine,c)));}
            else EngineButton(actions,"engineDetach","Detach",()=>ConfirmEngineAction("Detach engine",id,q=>AssemblyOperations.Detach(q,engine.parentVehicleId),"The car cannot run until an engine is installed. Parts, wear and fluids stay with this engine."));
            if (game.UsesTypedNativeCheckout) EngineButton(actions,"engineDirectSale","Sell engine",()=>OpenInventorySale(ValuationKind.Engine,id,id));
            if(workshopTarget!=null)engineContent.Add(new Label("Preview in "+VehicleCollection.DisplayName(p.catalog,workshopTarget)){enableRichText=false});
            if(error!=null){var unavailable=new Label(error){enableRichText=false};unavailable.AddToClassList("car-critical");engineContent.Add(unavailable);}else{AddEngineTypedStats(engineContent,workshop?.Stats);AddEngineTypedDyno(engineContent,"engineWorkshop",workshop?.Current,workshop?.Proposed,workshop?.Healthy,"With engine");}
            if(workshop?.Proposed!=null){var warningRows=workshop.Proposed.Inspection.Warnings;if(warningRows.Length>0)EngineButton(actions,"engineWarnings","Warnings · "+warningRows.Length,()=>OpenDialog("Engine warnings",string.Join("\n\n",warningRows.Select(w=>w.Title+" · "+w.Explanation+"\n"+w.Suggestion)),new[]{new DialogAction("Close",CloseDialog)}));}
            var missing=EngineWorkshop.Missing(p,engine);if(missing.Length>0){engineContent.Add(new Label("Missing: "+string.Join(" · ",missing.Select(def=>PartSemantics.Friendly(p.catalog.Find(def).category.ToString())))));if(stored){int price=EngineWorkshop.MissingPrice(p,engine);EngineButton(engineContent,"engineBuyMissing","Buy missing OEM · "+DisplayUnits.Money(price),()=>ConfirmEngineAction("Buy missing OEM parts",id,q=>{if(EngineWorkshop.MissingPrice(q,q.engines.Find(e=>e.instanceId==id))!=price)throw new InvalidOperationException("Required parts or prices changed.");foreach(string def in missing)EngineWorkshop.BuyPart(q,id,def,PartsMarket.Quote(q,q.catalog.Find(def),EngineWorkshop.Count(q,q.engines.Find(e=>e.instanceId==id),q.catalog.Find(def))).cost);},DisplayUnits.Money(price)+" · Existing parts and fluids are retained."),true);}}
            foreach(var section in EngineWorkshop.Parts(p,engine).GroupBy(part=>NativePartBrowser.Section(p.catalog.Find(part.definitionId).category))){
                var body=new VisualElement();var toggle=EngineButton(engineContent,"engineGroup:"+section.Key,NativePartBrowser.SectionNames[(int)section.Key]+" · "+section.Count(),()=>body.EnableInClassList("hidden",!body.ClassListContains("hidden")));body.AddToClassList("hidden");engineContent.Add(body);
                foreach(var part in section){string partId=part.instanceId;var row=new VisualElement();row.AddToClassList("warning-item");body.Add(row);row.Add(new Label(p.catalog.Find(part.definitionId).name+" · "+part.condition.health.ToString("P0")+(part.condition.failed?" · FAILED":"")){enableRichText=false});
                    if(part.condition.elements.Length>0)EngineButton(row,"engineMembers:"+partId,"Individual components · "+part.condition.elements.Length,()=>OpenEngineMembers(id,partId)).SetEnabled(stored);
                    if(stored)EngineButton(row,"engineRemove:"+partId,"Remove",()=>ConfirmStoredEnginePartMove(id,partId,install:false));
                }
            }
        }
        Action updateEngineInventoryMove;

        internal void UpdateEngineInventoryMoveDialog() => updateEngineInventoryMove?.Invoke();

        void WatchInventorySaveDialog(Label feedback, string buttonId, string idleCaption,
            Action<bool> holdChoices = null, Action onSaved = null, VisualElement dialogOwner = null)
        {
            var primary = root.Q<Button>(buttonId);
            var cancel = root.Q<Button>("dialogCancel");
            var close = root.Q<Button>("modalClose");
            NativeInventoryMoveState? rendered = null;
            string renderedStatus = null;
            updateEngineInventoryMove = () =>
            {
                if (!IsPartDialogOwner(dialogOwner ?? feedback))
                {
                    updateEngineInventoryMove = null;
                    return;
                }
                var state = game.NativeInventoryMoveState;
                string status = game.NativeInventoryMoveStatus;
                if (rendered == state && renderedStatus == status) return;
                rendered = state;
                renderedStatus = status;
                if (state == NativeInventoryMoveState.Succeeded)
                {
                    CloseDialog();
                    engineViewKey = partsStateKey = null;
                    cartPageKey = null;
                    onSaved?.Invoke();
                    Refresh();
                    return;
                }
                bool held = game.NativeInventoryMoveBlocksMutation;
                cancel.SetEnabled(!held);
                close.SetEnabled(!held);
                primary.SetEnabled(state != NativeInventoryMoveState.Pending);
                holdChoices?.Invoke(held);
                string caption = InventorySaveCaption(state, idleCaption);
                var captionLabel = primary.Q<Label>();
                if (captionLabel == null) primary.text = caption;
                else captionLabel.text = caption;
                feedback.text = status;
            };
            UpdateEngineInventoryMoveDialog();
        }

        static string InventorySaveCaption(NativeInventoryMoveState state, string idleCaption) => state switch
        {
            NativeInventoryMoveState.Pending => "Saving…",
            NativeInventoryMoveState.CheckSave => "Check save",
            NativeInventoryMoveState.Recover => "Recover save",
            NativeInventoryMoveState.Reload => "Reload garage",
            _ => idleCaption
        };

        void ConfirmMemberInstallation(PlayerProfile owner, string title, string description, string caption,
            Func<IndividualMemberInstallation> prepare, string storedEngineId = null, Func<IndividualMemberInstallation> preparePreview = null)
        {
            long revision = owner.revision;
            string buttonId = "dialog" + caption.Replace(" ", "");
            var feedback = new Label { name = "memberInstallationStatus", enableRichText = false };
            feedback.AddToClassList("car-critical");
            var preview = storedEngineId == null ? null : new VisualElement { name = "engineActionPreview" };
            IndividualMemberInstallation prepared = null;
            OpenDialog(title, description, new[]
            {
                new DialogAction("Cancel", CloseDialog),
                new DialogAction(caption, () =>
                {
                    if (game.NativeInventoryMoveBlocksMutation) { game.ResolveNativeInventoryMove(); return; }
                    if (!IsPartDialogOwner(feedback)) return;
                    if (!ReferenceEquals(game.Profile, owner) || owner.revision != revision)
                    {
                        feedback.text = "Inventory changed. Review the installation again.";
                        return;
                    }
                    try
                    {
                        var move = prepared ??= prepare();
                        if (game.BeginNativeMemberInstallation(move, owner, revision))
                            WatchInventorySaveDialog(feedback, buttonId, caption, held => preview?.SetEnabled(!held));
                        else feedback.text = game.NativeNotice;
                    }
                    catch (InvalidOperationException error) { feedback.text = error.Message; }
                }, true, buttonId)
            }, dismiss: () => updateEngineInventoryMove = null, populate: content =>
            {
                if (preview != null)
                {
                    preview.Add(new Label("Preparing preview…"));
                    content.Add(preview);
                }
                content.Add(feedback);
            });
            if (preview == null) return;
            var primary = root.Q<Button>(buttonId);
            primary.SetEnabled(false);
            game.StartCoroutine(PrepareStoredPreview());

            IEnumerator PrepareStoredPreview()
            {
                yield return null;
                if (!Application.isEditor && !Application.isBatchMode) yield return new WaitForEndOfFrame();
                if (!IsPartDialogOwner(feedback)) yield break;
                preview.Clear();
                using var timing = FramePacingProbe.MeasurePartsPhase(FramePacingProbe.PartsPhase.MovePreview);
                try
                {
                    if (!ReferenceEquals(game.Profile, owner) || owner.revision != revision)
                        throw new InvalidOperationException("Inventory changed. Review the installation again.");
                    if (game.CartCount > 0)
                        throw new InvalidOperationException("Checkout or clear the cart before this workshop action.");
                    var previewPlan = preparePreview == null ? (prepared = prepare()) : preparePreview();
                    primary.SetEnabled(true);
                    var reference = EngineReference(previewPlan.Engine);
                    if (reference == null) yield break;
                    var result = OrderedCartQueryProjection.PreviewEngineWorkshop(owner, storedEngineId, reference.instanceId,
                        CartQueryInput.Capture(Array.Empty<PartCartLine>()), PrototypeGame.CartReservationsForQuery(owner),
                        PrototypeGame.CartQueryClock(), EngineWorkshopPreviewView.PartMove, previewPlan);
                    if (result.Failure != null)
                    {
                        feedback.text = result.Failure.ErrorMessage;
                        yield break;
                    }
                    AddEngineTypedStats(preview, result.Stats, Decorate, "engineActionSummary");
                    AddEngineTypedDyno(preview, "engineAction", result.Current, result.Proposed, result.Healthy, "With replacement");
                    foreach (var warning in result.Proposed?.Inspection.Warnings ?? Array.Empty<CartQueryWarningSnapshot>())
                    {
                        var label = new Label(warning.Title + " · " + warning.Explanation) { enableRichText = false };
                        label.AddToClassList(warning.Critical ? "car-critical" : "car-warning");
                        preview.Add(label);
                    }
                    ExcludeTabTraversal(preview);
                }
                catch (Exception error) { feedback.text = error.Message; }
            }

            void Decorate(VisualElement element, RacingSurface.Kind kind)
            {
                AddSurface(element, kind);
                dialogSurfaces.Add(element.Q<RacingSurface>());
            }
        }

        void ConfirmStoredEnginePartMove(string engineId, string partId, bool install)
        {
            var owner = game.Profile;
            long revision = owner.revision;
            var part = owner.parts.Find(item => item.instanceId == partId);
            var definition = part == null ? null : owner.catalog.Find(part.definitionId);
            string title = install ? "Install owned part" : "Remove part";
            string message = install ? definition?.name + " · " + part?.condition.health.ToString("P0") + " · Removed part stays in storage" :
                "The exact part moves to storage. The engine may become incomplete.";
            if (!game.UsesTypedNativeCheckout)
            {
                if (definition == null) return;
                ConfirmEngineAction(title, engineId, install
                    ? profile => AssemblyOperations.InstallPart(profile, engineId, partId)
                    : profile => AssemblyOperations.RemovePart(profile, engineId, definition.category), message);
                return;
            }

            StoredEnginePartMove move = null;
            var error = new Label { name = "engineActionError", enableRichText = false };
            error.AddToClassList("car-critical");
            var previewPanel = new VisualElement { name = "engineActionPreview" };
            OpenDialog(title, message, new[]
            {
                new DialogAction("Cancel", CloseDialog),
                new DialogAction("Confirm", () =>
                {
                    if (game.NativeInventoryMoveBlocksMutation) game.ResolveNativeInventoryMove();
                    else if (move != null)
                    {
                        if (game.BeginNativeInventoryMove(move, owner, revision))
                            WatchInventorySaveDialog(error, "dialogConfirm", "Confirm", held => previewPanel.SetEnabled(!held));
                        else error.text = game.NativeNotice;
                    }
                    UpdateEngineInventoryMoveDialog();
                }, true)
            }, dismiss: () => updateEngineInventoryMove = null, populate: content =>
            {
                previewPanel.Add(new Label("Preparing move preview…"));
                content.Add(previewPanel);
                content.Add(error);
            });
            var primary = root.Q<Button>("dialogConfirm");
            primary.SetEnabled(false);
            game.StartCoroutine(PreparePreview());

            IEnumerator PreparePreview()
            {
                yield return null;
                if (!Application.isEditor && !Application.isBatchMode) yield return new WaitForEndOfFrame();
                if (!IsPartDialogOwner(previewPanel)) yield break;
                previewPanel.Clear();
                using var timing = FramePacingProbe.MeasurePartsPhase(FramePacingProbe.PartsPhase.MovePreview);
                try
                {
                    if (!ReferenceEquals(game.Profile, owner) || owner.revision != revision)
                        throw new InvalidOperationException("The workshop changed. Review the move again.");
                    if (game.CartCount > 0) throw new InvalidOperationException("Checkout or clear the cart before moving this part.");
                    if (definition == null) throw new InvalidOperationException("The selected part is unavailable.");
                    var planned = StoredEnginePartMove.Prepare(owner, engineId, partId, install);
                    var reference = EngineReference(planned.Engine);
                    if (reference != null)
                    {
                        var line = new PartCartLine
                        {
                            action = CartAction.Move, assetId = partId, definitionId = definition.id,
                            destination = install ? InventoryKind.Engine : InventoryKind.Storage,
                            destinationId = install ? engineId : SharedInventory.StorageOf(part.storageId)
                        };
                        var preview = OrderedCartQueryProjection.PreviewEngineWorkshop(owner, engineId, reference.instanceId,
                            CartQueryInput.Capture(new[] { line }), PrototypeGame.CartReservationsForQuery(owner),
                            PrototypeGame.CartQueryClock(), EngineWorkshopPreviewView.PartMove);
                        if (preview.Failure != null)
                            previewPanel.Add(new Label("Dyno unavailable · " + preview.Failure.ErrorMessage) { enableRichText = false });
                        else if (preview.Proposed != null)
                        {
                            Action<VisualElement, RacingSurface.Kind> decorate = (element, kind) =>
                            {
                                AddSurface(element, kind);
                                dialogSurfaces.Add(element.Q<RacingSurface>());
                            };
                            AddEngineTypedStats(previewPanel, preview.Stats, decorate, "engineActionSummary");
                            AddEngineTypedDyno(previewPanel, "engineAction", preview.Current, preview.Proposed, preview.Healthy, "With engine");
                            foreach (var warning in preview.Proposed.Inspection.Warnings)
                            {
                                var label = new Label(warning.Title + " · " + warning.Explanation + "\n" + warning.Suggestion);
                                label.AddToClassList(warning.Critical ? "car-critical" : "car-warning");
                                previewPanel.Add(label);
                            }
                        }
                    }
                    move = planned;
                    primary.SetEnabled(true);
                }
                catch (Exception failure) { error.text = failure.Message; }
            }
        }

        void ConfirmEngineAction(string title,string id,Action<PlayerProfile> action,string message)
        {
            long revision=game.Profile.revision;var error=new Label{name="engineActionError",enableRichText=false};error.AddToClassList("car-critical");
            bool valid=false;
            OpenDialog(title,message,new[]{new DialogAction("Cancel",CloseDialog),new DialogAction("Confirm",()=>{if(game.CartCount>0){error.text="Checkout or clear the cart before this direct workshop action.";return;}if(!game.CommitEngineAction(revision,action)){error.text=game.NativeNotice;return;}CloseDialog();engineViewKey=null;partsStateKey=null;Refresh();},true)},populate:content=>{
                try{if(game.CartCount>0)throw new InvalidOperationException("Checkout or clear the cart before this direct workshop action.");var copy=EngineWorkshop.Copy(game.Profile);action(copy);MechanicsOwnership.Ensure(copy,copy.catalog);valid=true;
                    var engine=copy.engines.Find(e=>e.instanceId==id);var reference=EngineReference(game.Profile.engines.Find(e=>e.instanceId==id));
                    if(reference!=null&&title!="Detach engine"){var preview=EngineWorkshop.Preview(copy,id,reference.instanceId);var car=preview.cars.Find(c=>c.instanceId==reference.instanceId);var inspection=NativePartBrowser.Inspect(InspectionBuild.Capture(preview,car));EngineComparison(content,InspectOwned(reference)?.Stats,inspection,"engineAction",(element,kind)=>{AddSurface(element,kind);dialogSurfaces.Add(element.Q<RacingSurface>());},false,NativePartBrowser.Inspect(InspectionBuild.Capture(preview,car,healthy:true)));
                        foreach(var warning in inspection.warnings){var text=new Label(warning.title+" · "+warning.explanation+"\n"+warning.suggestion){enableRichText=false};text.AddToClassList(warning.critical?"car-critical":"car-warning");content.Add(text);}
                    }
                }catch(Exception e){error.text=e.Message;}
                content.Add(error);
            });root.Q<Button>("dialogConfirm").SetEnabled(valid);ExcludeTabTraversal();
        }
        void OpenEngineSwap(string id, string targetId = null)
        {
            var owner = game.Profile;
            long revision = owner.revision;
            long commit = owner.storageCommit;
            var engine = owner.engines.Find(item => item.instanceId == id);
            string carId = targetId ?? EngineReference(engine)?.instanceId ?? owner.SelectedCar?.instanceId;
            var capturedCart = CartRowsSnapshot.Capture(game.CartLines);
            bool scoped = game.UsesTypedNativeCheckout;
            PartCartQuote legacyQuote = null;
            string quoteError = null;
            if (!scoped && game.CartCount > 0)
            {
                try { legacyQuote = game.QuoteNativeCart(); }
                catch (Exception error) { quoteError = error.Message; }
            }

            var status = new Label { name = "engineSwapError", enableRichText = false };
            status.AddToClassList("car-critical");
            var preview = new VisualElement { name = "engineSwapPreview" };
            var targets = new List<Button>();
            OpenDialog("Swap engine", null, new[] {
                new DialogAction("Cancel", CloseDialog),
                new DialogAction("Confirm", Confirm, true)
            }, dismiss: scoped ? (Action)ClearNativeCheckoutDialog : null, populate: content =>
            {
                foreach (var car in owner.cars)
                {
                    string target = car.instanceId;
                    string suffix = target.Substring(Math.Max(0, target.Length - 6));
                    var button = new Button(() => { carId = target; UpdatePreview(); })
                    {
                        name = "engineSwapTarget:" + target,
                        text = VehicleCollection.DisplayName(owner.catalog, car) + " · #" + suffix +
                            (target == owner.selectedOwnedVehicleId ? " · CURRENT" : ""),
                        focusable = false,
                        tabIndex = -1
                    };
                    button.AddToClassList("action-button");
                    button.AddToClassList("inventory-target");
                    content.Add(button);
                    AddSurface(button, RacingSurface.Kind.SecondaryAction);
                    dialogSurfaces.Add(button.Q<RacingSurface>());
                    button.SetEnabled(AssemblyOperations.Fits(engine, car));
                    if (!button.enabledSelf) button.tooltip = "Engine mounts do not fit this chassis.";
                    targets.Add(button);
                }
                content.Add(preview);
                content.Add(status);
            });
            if (scoped)
            {
                ClearNativeCheckoutDialog();
                BindNativeCheckoutButtons();
                nativeCheckoutStatus = status;
                reviewEngineSwap = () => { CloseDialog(); OpenEngineSwap(id, carId); };
                finishEngineSwap = Finish;
            }
            UpdatePreview();
            ExcludeTabTraversal();

            void Confirm()
            {
                if (scoped)
                {
                    NativeCheckoutPrimaryAction();
                    if (game.NativeCheckoutBlocksMutation)
                        foreach (var target in targets) target.SetEnabled(false);
                    return;
                }
                try
                {
                    var reviewed = Evaluate();
                    if (reviewed.Total != legacyQuote?.total)
                        throw new InvalidOperationException("Cart total changed. Reopen swap preview.");
                    if (!game.CommitEngineSwap(revision, id, carId, legacyQuote))
                    {
                        status.text = game.NativeNotice;
                        return;
                    }
                    Finish();
                }
                catch (Exception error) { status.text = error.Message; }
            }

            void Finish()
            {
                CloseDialog();
                engineViewKey = null;
                partsStateKey = null;
                Refresh();
            }

            EngineWorkshopPreviewResult Evaluate()
            {
                if (!ReferenceEquals(game.Profile, owner) || owner.revision != revision || owner.storageCommit != commit)
                    throw new InvalidOperationException("Engine owner changed. Reopen swap preview.");
                if (quoteError != null) throw new InvalidOperationException(quoteError);
                if (!capturedCart.MatchesRows(game.CartLines))
                    throw new InvalidOperationException("Cart changed. Reopen swap preview.");
                var result = OrderedCartQueryProjection.PreviewEngineWorkshop(owner, id, carId, CartQueryInput.Capture(game.CartLines),
                    PrototypeGame.CartReservationsForQuery(owner), PrototypeGame.CartQueryClock(), EngineWorkshopPreviewView.Swap);
                if (result.Failure != null) throw new InvalidOperationException(result.Failure.ErrorMessage);
                return result;
            }

            void UpdatePreview()
            {
                preview.Clear();
                status.text = "";
                var confirm = root.Q<Button>("dialogConfirm");
                confirm.SetEnabled(false);
                foreach (var target in targets)
                    target.EnableInClassList("selected", target.name == "engineSwapTarget:" + carId);
                if (scoped) nativeCheckoutQuote = null;
                if (carId == null) return;

                try
                {
                    var result = Evaluate();
                    int? total = legacyQuote?.total;
                    if (scoped)
                    {
                        var swap = PreparedEngineSwap.Capture(owner, id, carId);
                        nativeCheckoutQuote = game.IssueNativeCheckoutQuote(swap);
                        total = nativeCheckoutQuote.Terms.Rows.Count > 0 ? (int?)nativeCheckoutQuote.Terms.NetTotal : null;
                    }
                    if (result.Total != total) throw new InvalidOperationException("Cart total changed. Reopen swap preview.");

                    string retained = result.RetainedEngine == null ? "Empty chassis" :
                        "Store " + (string.IsNullOrEmpty(result.RetainedEngine.CustomName) ? "Engine" : result.RetainedEngine.CustomName) +
                        " · #" + result.RetainedEngine.InstanceId.ExistingId;
                    string incoming = (string.IsNullOrEmpty(result.IncomingEngine?.CustomName) ? "Incoming engine" :
                        result.IncomingEngine.CustomName) + " · #" + (result.IncomingEngine?.InstanceId.ExistingId ?? id);
                    string payment = total.HasValue ? " · " + DisplayUnits.Money(total.Value) + " cart total" : "";
                    preview.Add(new Label(incoming + " · " + retained + payment) { enableRichText = false });
                    var retainedParts = result.RetainedParts;
                    if (retainedParts.Length > 0)
                    {
                        double health = retainedParts.Where(part => part.Condition != null)
                            .Select(part => part.Condition.Health).DefaultIfEmpty(0).Average();
                        preview.Add(new Label("Retained engine condition · " + health.ToString("P0") + " · " +
                            retainedParts.Length + " components") { enableRichText = false });
                    }
                    if (result.Drivable == false)
                    {
                        var warning = new Label("Replacement cannot run: " + string.Join(" · ", result.ReadinessErrors))
                            { enableRichText = false };
                        warning.AddToClassList("car-critical");
                        preview.Add(warning);
                    }
                    AddEngineTypedStats(preview, result.Stats, (element, kind) =>
                    {
                        AddSurface(element, kind);
                        dialogSurfaces.Add(element.Q<RacingSurface>());
                    }, "engineSwapSummary");
                    AddEngineTypedDyno(preview, "engineSwap", result.Current, result.Proposed, result.Healthy, "With engine");
                    confirm.SetEnabled(result.Proposed != null);
                }
                catch (Exception error) { status.text = error.Message; }
            }
        }
        void OpenEnginePartPicker(string id,PartCategory? initialCategory=null)
        {
            var engine=game.Profile.engines.Find(e=>e.instanceId==id);PartCategory category=initialCategory??PartCategory.Pistons;VisualElement choices=null;Action update=null;
            OpenDialog("Prepare engine parts",null,new[]{new DialogAction("Close",CloseDialog)},populate:content=>{
                QueryChoices(content,"enginePartCategory","Category",MechanicalCatalog.Slots(game.Profile.catalog.Spec(engine.vehicleDefinitionId)).Where(MechanicalCatalog.EngineSlot).Select(c=>c.ToString()).ToArray(),()=>category.ToString(),value=>{category=(PartCategory)Enum.Parse(typeof(PartCategory),value);update();},3);
                foreach(var b in content.Query<Button>().ToList().Where(b=>b.name.StartsWith("enginePartCategory:")))b.Q<Label>().text=PartSemantics.Friendly(b.name.Substring("enginePartCategory:".Length));
                choices=new VisualElement();content.Add(choices);update=()=>{choices.Clear();
                    foreach(var part in game.Profile.parts.Where(i=>i.location==PartLocation.Inventory&&game.Profile.catalog.Find(i.definitionId).category==category&&game.Profile.catalog.Fits(game.Profile.catalog.Spec(engine.vehicleDefinitionId),game.Profile.catalog.Find(i.definitionId)))){string partId=part.instanceId;var b=new Button(()=>ConfirmStoredEnginePartMove(id,partId,install:true)){name="engineFit:"+partId,text="Owned · "+game.Profile.catalog.Find(part.definitionId).name+" · "+part.condition.health.ToString("P0"),focusable=false,tabIndex=-1};b.AddToClassList("action-button");b.AddToClassList("inventory-target");choices.Add(b);AddSurface(b,RacingSurface.Kind.SecondaryAction);dialogSurfaces.Add(b.Q<RacingSurface>());}
                    foreach(var definition in game.Profile.catalog.parts.Where(d=>d.category==category&&game.Profile.catalog.Fits(game.Profile.catalog.Spec(engine.vehicleDefinitionId),d)).OrderBy(d=>d.price)){string def=definition.id;int price=PartsMarket.Quote(game.Profile,definition,EngineWorkshop.Count(game.Profile,engine,definition)).cost;int count=EngineWorkshop.Count(game.Profile,engine,definition);var b=new Button(()=>ConfirmEngineAction("Buy & install complete set",id,q=>EngineWorkshop.BuyPart(q,id,def,price),definition.name+" · "+count+" units · "+DisplayUnits.Money(price)+" · Removed part stays in storage")){name="engineBuy:"+def,text=definition.name+" · "+count+" units · "+DisplayUnits.Money(price),focusable=false,tabIndex=-1};b.AddToClassList("action-button");b.AddToClassList("inventory-target");b.SetEnabled(game.Profile.cash>=price&&game.Profile.reputation>=definition.reputationRequired);choices.Add(b);AddSurface(b,RacingSurface.Kind.SecondaryAction);dialogSurfaces.Add(b.Q<RacingSurface>());}
                };
            });update();ExcludeTabTraversal();
        }
        void OpenEngineMembers(string engineId,string partId)
        {
            var owner=game.Profile;
            var part=owner.parts.Find(i=>i.instanceId==partId);
            var definition=owner.catalog.Find(part.definitionId);
            int count=part.condition.elements.Length;
            SupplyQuote quote;
            if(game.UsesTypedNativeCheckout)
            {
                var stock=PartsMarket.Stock(owner,definition);
                int available=Math.Max(0,(stock?.units??0)-CartReservations.Held(owner,definition,true,stock));
                quote=PartsMarket.Calculate(available,stock?.deliveryPercent??10,1,InventoryPricing.NewUnit(definition,count),1);
            }
            else quote=PartsMarket.Quote(owner,definition,count,true);
            OpenDialog("Individual components",null,new[]{new DialogAction("Close",CloseDialog)},populate:content=>{
                foreach(var element in part.condition.elements){string member=element.id;var row=new VisualElement();row.AddToClassList("warning-item");content.Add(row);row.Add(new Label(InventoryUnits.PositionLabel(game.Profile,null,part.definitionId,member)+" · "+element.health.ToString("P0")+" · "+PartSemantics.Friendly(element.fault.ToString())+" · "+definition.name){enableRichText=false});
                    var buy=new Button(()=>ConfirmStoredMemberPurchase(owner,engineId,part,member,quote)){name="engineMemberBuy:"+member,text="Replace · "+DisplayUnits.Money(quote.cost),focusable=false,tabIndex=-1};buy.AddToClassList("action-button");row.Add(buy);AddSurface(buy,RacingSurface.Kind.SecondaryAction);dialogSurfaces.Add(buy.Q<RacingSurface>());
                    foreach(var spare in game.Profile.looseEngineElements.Where(u=>u.definitionId==part.definitionId&&u.element.role==element.role&&!u.element.Failed)){string spareId=spare.element.id;var reuse=new Button(()=>ConfirmStoredMemberReuse(engineId,partId,member,spareId,spare.element.health)){name="engineMemberReuse:"+member+":"+spareId,text="Reuse spare · "+spare.element.health.ToString("P0"),focusable=false,tabIndex=-1};reuse.AddToClassList("action-button");row.Add(reuse);AddSurface(reuse,RacingSurface.Kind.SecondaryAction);dialogSurfaces.Add(reuse.Q<RacingSurface>());}
                }
            });ExcludeTabTraversal();
        }

        void ConfirmStoredMemberPurchase(PlayerProfile owner, string engineId, PartInstance part, string member, SupplyQuote quote)
        {
            const string title = "Replace individual component";
            string partId = part.instanceId;
            string description = InventoryUnits.PositionLabel(owner, null, part.definitionId, member) + " · " +
                DisplayUnits.Money(quote.cost) + " · " + quote.Summary + " · Retain removed component";
            if (game.UsesTypedNativeCheckout)
            {
                ConfirmMemberInstallation(owner, title, description, "Replace unit",
                    () => PreparePurchase(false), engineId, () => PreparePurchase(true));
                return;
            }
            ConfirmEngineAction(title, engineId, profile =>
            {
                var pack = profile.parts.Find(item => item.instanceId == partId);
                if (PartsMarket.Quote(profile, profile.catalog.Find(pack.definitionId), pack.condition.elements.Length, true).cost != quote.cost)
                    throw new InvalidOperationException("Price changed.");
                EngineElementService.ReplaceStored(profile, engineId, partId, member);
            }, description);

            IndividualMemberInstallation PreparePurchase(bool previewOnly)
            {
                var plan = IndividualMemberInstallation.PrepareStoredPurchase(owner, engineId, partId, member, quote.cost, previewOnly);
                var current = plan.Purchase.Quote;
                if (current.Fee != quote.fee || current.LocalUnits != quote.localUnits || current.ExpressUnits != quote.expressUnits)
                    throw new InvalidOperationException("The replacement supply changed. Review the price again.");
                return plan;
            }
        }

        void ConfirmStoredMemberReuse(string engineId, string partId, string member, string spareId, float health)
        {
            string description = health.ToString("P0") + " · Retain wear and removed component";
            var owner = game.Profile;
            if (game.UsesTypedNativeCheckout)
                ConfirmMemberInstallation(owner, "Reuse individual component", description, "Replace unit",
                    () => IndividualMemberInstallation.PrepareStored(owner, engineId, partId, member, spareId), engineId);
            else
                ConfirmEngineAction("Reuse individual component", engineId,
                    profile => EngineElementService.ReplaceStored(profile, engineId, partId, member, spareId), description);
        }
    }
}
