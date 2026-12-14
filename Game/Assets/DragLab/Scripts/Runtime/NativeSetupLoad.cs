using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Infrastructure;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    internal sealed class NativeSetupLoadQuote
    {
        internal string CarId,SetupId,Name,CarName;
        internal long Revision;internal SetupScope Scope;
        internal NativeSetupPreview Preview;
        internal SetupLoadAcceptance Acceptance;
        internal PlayerProfile ReviewedOwner;
        internal long SelectionEpoch;
        internal int Cost=>Preview.Plan.cost;
        internal bool BuyMissing=>Preview.Plan.Missing>0;
        internal static NativeSetupLoadQuote Capture(PlayerProfile p,string setupId,NativePartPreviewCache cache=null)
        {
            var car=p.SelectedCar??throw new InvalidOperationException("Select a car in Garage.");
            AssemblyOperations.MutableCar(p,car.instanceId);
            var setup=p.savedSetups.Find(s=>s.id==setupId)??throw new InvalidOperationException("Saved setup no longer exists.");
            var acceptance=SetupLoadAcceptance.Capture(p,car.instanceId,setup.id,buyMissing:true,out var acceptedPlan);
            var preview=NativeSetupPreview.Capture(p,car,setup,cache,acceptedPlan);
            if(preview.Unavailable!=null)throw new InvalidOperationException(preview.Unavailable);
            if(preview.Plan.errors.Count>0)throw new InvalidOperationException(string.Join("\n",preview.Plan.errors.Distinct()));
            if(preview.Proposed==null)throw new InvalidOperationException("This setup cannot be loaded on the selected car.");
            ProfileStore.CaptureSelectedContext(out _,out _,out var selectionEpoch);
            return new NativeSetupLoadQuote{CarId=car.instanceId,SetupId=setupId,Revision=p.revision,Scope=setup.scope,Name=setup.name,CarName=VehicleCollection.DisplayName(p.catalog,car)+" · #"+car.instanceId.Substring(Math.Max(0,car.instanceId.Length-6)),Preview=preview,Acceptance=acceptance,ReviewedOwner=p,SelectionEpoch=selectionEpoch};
        }
        internal void Validate(PlayerProfile p)
        {
            if(!ReferenceEquals(p,ReviewedOwner)||p.SelectedCar?.instanceId!=CarId||p.revision!=Revision)throw new InvalidOperationException("Setup, parts or prices changed. Reopen the load review.");
            ProfileStore.CaptureSelectedContext(out _,out _,out var currentSelectionEpoch);
            if(currentSelectionEpoch!=SelectionEpoch)throw new InvalidOperationException("The selected save changed. Reopen the load review.");
            Acceptance.ValidateForStage(p);
        }
    }
    internal sealed partial class NativeMenuShell
    {
        Button setupLoad;Label setupLoadStatus;
        NativeSetupLoadQuote setupLoadDialogQuote;
        Label setupLoadDialogError,setupLoadDialogStatus;
        Button setupLoadConfirm,setupLoadResolve,setupLoadCancel,setupLoadReview;
        bool setupLoadNeedsReview;
        NativeInventoryMoveState? setupLoadRenderedState;
        string setupLoadRenderedStatus;
        void InitializeSetupLoad()
        {
            var actions=new VisualElement{name="setupLoadActions"};actions.AddToClassList("car-details-actions");setupPage.Add(actions);
            setupLoadStatus=new Label{name="setupLoadStatus",enableRichText=false};setupLoadStatus.AddToClassList("settings-status");setupLoadStatus.style.whiteSpace=WhiteSpace.Normal;setupLoadStatus.style.flexShrink=1;actions.Add(setupLoadStatus);
            setupLoad=new Button(()=>OpenSetupLoadReview()){name="setupLoad",text="Load",focusable=false,tabIndex=-1};setupLoad.AddToClassList("action-button");setupLoad.AddToClassList("primary-action");actions.Add(setupLoad);AddSurface(setupLoad,RacingSurface.Kind.Action);setupLoad.Insert(1,new FilledMenuIcon("Business"));
        }
        void RefreshSetupLoadAction()
        {
            setupDelete.SetEnabled(game.Profile.savedSetups.Any(s=>s.id==setupSelectedId));
            string reason=game.DraftDirty?"Apply or revert tuning changes first.":game.CartCount>0?"Checkout or clear the cart first.":setupPreview?.Unavailable;
            if(reason==null&&setupPreview?.Plan.errors.Count>0)reason=setupPreview.Plan.errors[0];
            bool selected=setupPreview?.Proposed!=null;setupLoad.SetEnabled(selected&&reason==null);setupLoadStatus.text=reason??"";setupLoad.tooltip=reason??"Review and confirm this saved setup.";
            setupLoad.Q<Label>().text=setupPreview?.Plan.Missing>0?"Buy & load · "+DisplayUnits.Money(setupPreview.Plan.cost):"Load";
        }
        void OpenSetupLoadReview(NativeSetupLoadQuote captured=null)
        {
            NativeSetupLoadQuote quote;
            try{
                if(game.DraftDirty||game.CartCount>0)throw new InvalidOperationException(game.DraftDirty?"Apply or revert tuning changes first.":"Checkout or clear the cart first.");
                quote=captured??NativeSetupLoadQuote.Capture(game.Profile,setupSelectedId,partPreviewCache);
            }catch(Exception e){setupLoadStatus.text=e.Message;return;}
            setupLoadDialogQuote=quote;
            setupLoadNeedsReview=false;setupLoadRenderedState=null;setupLoadRenderedStatus=null;
            var error=new Label{name="setupLoadError",enableRichText=false};error.AddToClassList("car-critical");setupLoadDialogError=error;
            var status=new Label{name="setupLoadDialogStatus",enableRichText=false};status.AddToClassList("settings-status");status.style.whiteSpace=WhiteSpace.Normal;setupLoadDialogStatus=status;
            var plan=quote.Preview.Plan;
            var feedback=new VisualElement{name="partPurchaseReview"};feedback.AddToClassList("part-purchase-review");
            feedback.Add(status);feedback.Add(error);feedback.AddToClassList("hidden");
            OpenDialog("Load setup",null,new[]{new DialogAction("Cancel",CloseDialog,id:"setupLoadCancel"),new DialogAction("Review",()=>{game.DismissNativeSetupLoadStatus();OpenSetupLoadReview();},id:"setupLoadReview"),new DialogAction("Check save",()=>game.ResolveNativeInventoryMove(),true,"setupLoadResolve"),new DialogAction(quote.BuyMissing?"Buy & load":"Load",()=>{
                if(setupSelectedId!=quote.SetupId||!ReferenceEquals(game.Profile,quote.ReviewedOwner)){
                    error.text="The selected save or setup changed. Review the setup again.";
                    setupLoadNeedsReview=true;UpdateSetupLoadDialog();return;
                }
                if(!game.BeginNativeSetupLoad(quote)){error.text=game.NativeNotice;setupLoadNeedsReview=true;UpdateSetupLoadDialog();return;}
                error.text="";UpdateSetupLoadDialog();
            },true,"setupLoadConfirm")},dismiss:()=>{if(game.NativeInventoryMoveBlocksMutation)root.schedule.Execute(()=>{if(game.NativeSetupLoadStatusVisible&&ReferenceEquals(setupLoadDialogQuote,quote))OpenSetupLoadReview(quote);});else{game.DismissNativeSetupLoadStatus();if(ReferenceEquals(setupLoadDialogQuote,quote)){setupLoadDialogQuote=null;setupLoadDialogError=null;setupLoadDialogStatus=null;setupLoadCancel=setupLoadResolve=setupLoadConfirm=setupLoadReview=null;setupLoadNeedsReview=false;}}},populate:content=>{
                content.Add(new Label(quote.Name+" · "+NativeSetupQuery.ScopeName(quote.Scope)){enableRichText=false,name="setupLoadIdentity"});
                content.Add(new Label(quote.CarName){enableRichText=false});
                content.Add(new Label(plan.lines.Count(l=>l.installed)+" fitted · "+plan.lines.Count(l=>!l.installed&&!l.purchase)+" reuse · "+plan.Missing+" buy"));
                content.Add(new Label("Total "+DisplayUnits.Money(quote.Cost)+" · Balance "+DisplayUnits.Money(game.Profile.cash-quote.Cost)){name="setupLoadTotal"});
                EngineComparison(content,quote.Preview.Current,quote.Preview.Proposed,"setupLoad",(element,kind)=>{AddSurface(element,kind);dialogSurfaces.Add(element.Q<RacingSurface>());},false,info:(definition,panel)=>{if(game.NativeInventoryMoveBlocksMutation)return;OpenDialog(definition.Label,definition.InfoExplanation(panel.Current,panel.Proposed),new[]{new DialogAction("Close",CloseDialog)},dismiss:()=>root.schedule.Execute(()=>{if(game.ScreenName=="Tuning"&&setupLibraryOpen&&setupSelectedId==quote.SetupId)OpenSetupLoadReview(quote);}));},proposedLabel:"Saved setup");
                foreach(var line in plan.lines.Where(l=>!l.installed)){var d=game.Profile.catalog.Find(line.definitionId);var item=game.Profile.parts.Find(i=>i.instanceId==line.itemId);content.Add(new Label(d.name+" · "+(line.purchase?"Buy · "+DisplayUnits.Money(line.cost)+" · "+SupplyText(line.supply):"Reuse · "+PrototypeGame.MaintenanceConditionHealth(item).ToString("P0"))){enableRichText=false});}
                foreach(var line in plan.tires){var unit=game.Profile.looseEngineElements.Find(u=>u.element.id==line.itemId);string disposition=line.purchase?"Buy · "+DisplayUnits.Money(line.cost)+" · "+SupplyText(line.supply):"Reuse · "+(line.wheel?unit.element.health:TireDynamics.RemainingHealth(unit.tire)).ToString("P0");content.Add(new Label(InventoryUnits.PositionLabel(game.Profile,game.Profile.SelectedCar,line.definitionId,(line.wheel?"wheel:":"tire:")+line.corner)+" · "+game.Profile.catalog.Find(line.definitionId).name+" · "+disposition){enableRichText=false});}
                foreach(var warning in quote.Preview.Proposed.warnings){var label=new Label(warning.title+" · "+SharedUnitSettings.TorqueText(warning.explanation)+"\n"+SharedUnitSettings.TorqueText(warning.suggestion)){enableRichText=false};label.AddToClassList(warning.critical?"car-critical":"car-warning");content.Add(label);}
                if(plan.deliveryFee>0)content.Add(new Label("Includes express delivery · "+DisplayUnits.Money(plan.deliveryFee)){name="setupLoadDelivery",enableRichText=false});
                content.Add(new Label("Removed parts stay in inventory. Existing wear and liquids are retained."));
            });
            var actions=root.Q("modalActions");setupLoadCancel=actions.Q<Button>("setupLoadCancel");setupLoadResolve=actions.Q<Button>("setupLoadResolve");setupLoadReview=actions.Q<Button>("setupLoadReview");setupLoadConfirm=actions.Q<Button>("setupLoadConfirm");
            actions.parent.Insert(actions.parent.IndexOf(actions),feedback);
            setupLoadResolve.EnableInClassList("hidden",true);setupLoadReview.EnableInClassList("hidden",true);UpdateSetupLoadDialog();ExcludeTabTraversal();
        }
        static string SupplyText(SupplyQuote quote)=>quote==null?"Stock plan":quote.localUnits+" stock · "+quote.expressUnits+" express"+(quote.fee>0?" · fee "+DisplayUnits.Money(quote.fee):"");
        internal void UpdateSetupLoadDialog()
        {
            if(setupLoadDialogQuote==null||setupLoadDialogStatus==null||root.Q<Button>("setupLoadConfirm")==null)return;
            if(setupLoadNeedsReview)
            {
                setupLoadReview?.EnableInClassList("hidden",false);setupLoadReview?.SetEnabled(true);
                setupLoadConfirm?.SetEnabled(false);
                setupLoadDialogStatus.AddToClassList("hidden");
                setupLoadDialogError.RemoveFromClassList("hidden");
                setupLoadDialogError.parent.RemoveFromClassList("hidden");
                return;
            }
            if(!game.NativeSetupLoadStatusVisible)return;
            var state=game.NativeInventoryMoveState;string status=game.NativeInventoryMoveStatus;
            if(setupLoadRenderedState==state&&setupLoadRenderedStatus==status)return;
            setupLoadRenderedState=state;setupLoadRenderedStatus=status;
            bool held=state==NativeInventoryMoveState.Pending||state==NativeInventoryMoveState.CheckSave||state==NativeInventoryMoveState.Recover||state==NativeInventoryMoveState.Reload;
            root.Q<Button>("modalClose").SetEnabled(!held);setupLoadCancel?.SetEnabled(!held);
            setupLoadReview?.EnableInClassList("hidden",held||state==NativeInventoryMoveState.Succeeded);
            setupLoadReview?.SetEnabled(!held&&state!=NativeInventoryMoveState.Succeeded);
            bool resolve=state==NativeInventoryMoveState.CheckSave||state==NativeInventoryMoveState.Recover||state==NativeInventoryMoveState.Reload;
            setupLoadResolve?.EnableInClassList("hidden",!resolve);setupLoadResolve?.SetEnabled(resolve);
            string label=state==NativeInventoryMoveState.CheckSave?"Check save":state==NativeInventoryMoveState.Recover?"Recover save":state==NativeInventoryMoveState.Reload?"Reload garage":"Check save";
            if(setupLoadResolve!=null){setupLoadResolve.text=label;var text=setupLoadResolve.Q<Label>();if(text!=null)text.text=label;}
            setupLoadConfirm?.SetEnabled(!held&&state!=NativeInventoryMoveState.Succeeded);
            setupLoadConfirm?.EnableInClassList("hidden",resolve);
            if(setupLoadConfirm!=null){setupLoadConfirm.text=state==NativeInventoryMoveState.Pending?"Saving…":(setupLoadDialogQuote.BuyMissing?"Buy & load":"Load");var text=setupLoadConfirm.Q<Label>();if(text!=null)text.text=setupLoadConfirm.text;}
            setupLoadDialogStatus.text=status??"";
            setupLoadDialogStatus.EnableInClassList("hidden",string.IsNullOrEmpty(status));
            setupLoadDialogError.AddToClassList("hidden");
            setupLoadDialogStatus.parent.EnableInClassList("hidden",string.IsNullOrEmpty(status));
            if(state==NativeInventoryMoveState.Succeeded){CloseDialog();setupLoadDialogQuote=null;setupLibraryKey=null;Refresh();}
            if(state==NativeInventoryMoveState.Failed){setupLoadDialogError.text=status??"The setup load was rolled back. Review it again before retrying.";setupLoadNeedsReview=true;UpdateSetupLoadDialog();}
        }
    }
}
