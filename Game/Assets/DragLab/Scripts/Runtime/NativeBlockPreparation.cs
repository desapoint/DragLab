using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        internal bool StagePreparedBlock(BlockPreparationResult plan,CartQueryLine source,BlockPreparationMode mode,IReadOnlyDictionary<PartCategory,BlockPartChoice> manual,CartRowsSnapshot expected,long revision,string carId)
        {
            if(BlockForManualRefill())return false;
            if(profile.revision!=revision||Build?.instanceId!=carId||expected==null||!expected.RawEquals(CartRowsSnapshot.Capture(cart))){notice="Car or cart changed. Reopen block preparation.";return false;}
            if(plan==null||!plan.Ready){notice=plan?.Error??"Preparation unavailable.";return false;}
            try{var current=OrderedCartQueryProjection.PrepareBlock(profile,carId,source,CartQueryInput.Capture(cart),mode,manual,PricingPolicy,PrototypeGame.CartReservationsForQuery(profile),PrototypeGame.CartQueryClock());
                if(!current.Ready)throw new InvalidOperationException(current.Error??"Preparation changed. Review the exact parts and price again.");
                var rows=current.Lines.ToOwnedLines();var exact=CartRowsSnapshot.Capture(rows);var shown=CartRowsSnapshot.Capture(plan.Lines.ToOwnedLines());
                var nowChoices=current.Choices;var shownChoices=plan.Choices;bool choicesMatch=nowChoices.Length==shownChoices.Length;
                for(int i=0;choicesMatch&&i<nowChoices.Length;i++)choicesMatch=nowChoices[i].Category==shownChoices[i].Category&&nowChoices[i].Source==shownChoices[i].Source&&nowChoices[i].Id==shownChoices[i].Id;
                if(current.Total!=plan.Total||current.Owner!=plan.Owner||!choicesMatch||!exact.RawEquals(shown))throw new InvalidOperationException("Preparation changed. Review the exact parts and price again.");
                cart.Clear();cart.AddRange(rows);CartChanged();notice="";return true;}catch(Exception e){notice=e.Message;return false;}
        }
    }
    internal sealed partial class NativeMenuShell
    {
        void OpenBlockPreparation(NativePartEntry offer,int quantity=1,PartCartLine editing=null,BlockPreparationMode initialMode=BlockPreparationMode.Reuse,IDictionary<PartCategory,BlockPartChoice> prior=null,CartRowsSnapshot expectedCart=null,long capturedRevision=-1,PartActionOrigin origin=null,HashSet<PartCategory> restoreExpanded=null,Vector2? restoreScroll=null)
        {
            if(origin!=null&&!TryValidatePartAction(origin,out _,out var initialReason)){RejectPartAction(initialReason);return;}
            var p=game.Profile;string carId=p.SelectedCar.instanceId;long revision=capturedRevision<0?p.revision:capturedRevision;expectedCart??=CartRowsSnapshot.Capture(game.CartLines);
            var block=editing?.Copy()??new PartCartLine{definitionId=offer.Definition.id,quantity=quantity,action=offer.Source=="New"?CartAction.NewSet:offer.Source=="Used"?CartAction.BuyUsed:CartAction.Move,assetId=offer.Source=="New"?null:offer.AssetId};
            block.quantity=quantity;
            if(editing?.preparedBlock==true&&prior==null){prior=game.CartLines.Where(l=>!l.preparedBlock&&l.preparationOwner==editing.preparationOwner).ToDictionary(l=>p.catalog.Find(l.definitionId).category,l=>new BlockPartChoice(l.action==CartAction.Move?l.destination==InventoryKind.Storage?"Missing":"Owned":"New",l.action==CartAction.Move?l.assetId:l.definitionId));initialMode=BlockPreparationMode.Manual;}
            if(editing==null){var old=game.CartLines.FirstOrDefault(l=>BlockPreparation.Owner(l)==BlockPreparation.Owner(block));if(old!=null&&block.action==CartAction.NewSet)block.quantity=old.quantity+quantity;}
            BlockPreparationMode mode=initialMode;var manual=prior==null?new Dictionary<PartCategory,BlockPartChoice>():new Dictionary<PartCategory,BlockPartChoice>(prior);var expanded=restoreExpanded==null?new HashSet<PartCategory>():new HashSet<PartCategory>(restoreExpanded);BlockPreparationResult plan=null;VisualElement review=null,choices=null;var error=new Label{name="blockPreparationError",enableRichText=false};error.AddToClassList("car-critical");Action update=null;
            bool Current(){if(!ReferenceEquals(game.Profile,p)||p.revision!=revision||p.SelectedCar.instanceId!=carId||!expectedCart.RawEquals(CartRowsSnapshot.Capture(game.CartLines))){error.text="Car or cart changed. Reopen block preparation.";return false;}if(origin==null)return true;if(TryValidatePartAction(origin,out _,out var reason))return true;error.text=reason;RejectPartAction(reason);return false;}
            void RestorePreparation(BlockPreparationMode capturedMode,Dictionary<PartCategory,BlockPartChoice> capturedManual,HashSet<PartCategory> capturedExpanded,Vector2 capturedScroll,VisualElement capturedModal)
            {
                root.schedule.Execute(()=>{
                    if(game.ScreenName!="Parts"||!Visible||!InterfaceComparison.IsReplacement("Parts")||ModalOpen||
                        !ReferenceEquals(game.Profile,p)||p.revision!=revision||p.SelectedCar?.instanceId!=carId||
                        expectedCart==null||!expectedCart.MatchesRows(game.CartLines)||!ReferenceEquals(root.Q("modalLayer"),capturedModal))return;
                    if(origin!=null&&!TryValidatePartAction(origin,out _,out _))return;
                    OpenBlockPreparation(offer,quantity,editing,capturedMode,capturedManual,expectedCart,revision,origin,capturedExpanded,capturedScroll);
                });
            }
            void ShowStatInfo(InspectionStatRow row)
            {
                var capturedMode=mode;
                var capturedManual=manual.ToDictionary(pair=>pair.Key,pair=>pair.Value==null?null:new BlockPartChoice(pair.Value.Source,pair.Value.Id));
                var capturedExpanded=new HashSet<PartCategory>(expanded);
                var capturedScroll=root.Q<ScrollView>("modalContent").scrollOffset;
                var capturedModal=root.Q("modalLayer");
                OpenDialog(row.Label,row.Information,new[]{new DialogAction("Close",CloseDialog)},
                    dismiss:()=>RestorePreparation(capturedMode,capturedManual,capturedExpanded,capturedScroll,capturedModal));
            }
            OpenDialog("Prepare block installation",null,new[]{new DialogAction("Cancel",CloseDialog),new DialogAction("Add plan",()=>{if(!Current())return;if(!game.StagePreparedBlock(plan,new CartQueryLine(0,block),mode,manual,expectedCart,revision,carId)){error.text=game.NativeNotice;return;}CloseDialog();partsStateKey=null;cartPageKey=null;if(editing!=null)RefreshNativeCart("Parts");},true)},populate:content=>{
                content.Add(new Label(offer.Definition.name){enableRichText=false});QueryChoices(content,"blockPreparationMode","Components",new[]{"Reuse","Manual","OEM"},()=>mode.ToString(),value=>{mode=(BlockPreparationMode)Enum.Parse(typeof(BlockPreparationMode),value);update();},3);
                review=new VisualElement{name="blockPreparationReview"};content.Add(review);choices=new VisualElement{name="blockPreparationChoices"};content.Add(choices);content.Add(error);
                update=()=>{if(!Current())return;
                    foreach(var s in choices.Query<RacingSurface>().ToList().Concat(review.Query<RacingSurface>().ToList())){surfaces.Remove(s);dialogSurfaces.Remove(s);}choices.Clear();review.Clear();
                    plan=OrderedCartQueryProjection.PrepareBlock(game.Profile,carId,new CartQueryLine(0,block),CartQueryInput.Capture(game.CartLines),mode,manual,game.PricingPolicy,PrototypeGame.CartReservationsForQuery(game.Profile),PrototypeGame.CartQueryClock());error.text=plan.Error??"";
                    foreach(var choice in plan.Choices){var group=new VisualElement();group.AddToClassList("warning-item");choices.Add(group);var selected=new BlockPartChoice(choice.Source,choice.Id);group.Add(new Label(PartSemantics.Friendly(choice.Category.ToString())+" · "+BlockChoiceText(selected)){enableRichText=false});
                        if(mode==BlockPreparationMode.Manual){PartCategory category=choice.Category;var optionBody=new VisualElement();optionBody.EnableInClassList("hidden",!expanded.Contains(category));var toggle=new Button(()=>{if(!Current())return;if(!expanded.Add(category))expanded.Remove(category);optionBody.EnableInClassList("hidden",!expanded.Contains(category));}){name="blockCategory:"+category,text="Choose",focusable=false,tabIndex=-1};toggle.AddToClassList("action-button");group.Add(toggle);AddSurface(toggle,RacingSurface.Kind.SecondaryAction);dialogSurfaces.Add(toggle.Q<RacingSurface>());group.Add(optionBody);var options=new List<BlockPartChoice>{new BlockPartChoice("Missing")};var slot=p.SelectedCar.installed.slots.Find(s=>s.slot==category.ToString());if(slot!=null)options.Add(new BlockPartChoice("Keep",slot.partInstanceId));if(selected.Source=="Cart")options.Add(selected);
                            options.AddRange(p.parts.Where(i=>i.location==PartLocation.Inventory&&p.catalog.Find(i.definitionId)?.category==category&&p.catalog.Fits(p.catalog.Spec(p.SelectedCar.vehicleId),p.catalog.Find(i.definitionId))).Select(i=>new BlockPartChoice("Owned",i.instanceId)));
                            options.AddRange(p.catalog.parts.Where(d=>d.category==category&&p.catalog.Fits(p.catalog.Spec(p.SelectedCar.vehicleId),d)).OrderBy(d=>d.price).Select(d=>new BlockPartChoice("New",d.id)));
                            foreach(var option in options){var captured=option;var b=new Button(()=>{if(!Current())return;manual[category]=captured;update();}){name="blockChoice:"+category+":"+option.Source+":"+option.Id,text=BlockChoiceText(option),focusable=false,tabIndex=-1};b.AddToClassList("action-button");b.AddToClassList("inventory-target");b.AddToClassList("block-choice-row");b.EnableInClassList("selected",selected.Source==option.Source&&selected.Id==option.Id);optionBody.Add(b);AddSurface(b,RacingSurface.Kind.SecondaryAction);dialogSurfaces.Add(b.Q<RacingSurface>());}
                        }
                    }
                    review.Add(new Label(plan.Proposed==null?"Total unavailable":"Cart total · "+DisplayUnits.Money(plan.Total)+" · Balance after · "+DisplayUnits.Money((long)p.cash-plan.Total)){name="blockPreparationTotal"});
                    if(plan.Stats!=null){var summary=new VisualElement{name="blockPreparationSummary"};foreach(var section in plan.Stats.Sections.Where(s=>s.View==InspectionStatViews.TuningSummary))summary.Add(new NativeStatsPanel(section,plan.Stats.HasProposed,SharedUnitSettings.Current,new Dictionary<string,bool>(),ShowStatInfo,(element,kind)=>{AddSurface(element,kind);dialogSurfaces.Add(element.Q<RacingSurface>());}));review.Add(summary);}
                    AddEngineTypedDyno(review,"blockPreparation",plan.Current,plan.Proposed,plan.Healthy,"With block");
                    if(plan.Proposed!=null)foreach(var w in plan.Proposed.Inspection.Warnings){var label=new Label(w.Title+" · "+SharedUnitSettings.TorqueText(w.Explanation)+"\n"+SharedUnitSettings.TorqueText(w.Suggestion)){enableRichText=false};label.AddToClassList(w.Critical?"car-critical":"car-warning");review.Add(label);}
                    root.Q<Button>("dialogAddplan").SetEnabled(plan.Ready);ExcludeTabTraversal();
                };
            });update();if(restoreScroll.HasValue){var restoredReview=review;root.schedule.Execute(()=>{var content=root.Q<ScrollView>("modalContent");if(game.ScreenName=="Parts"&&Visible&&InterfaceComparison.IsReplacement("Parts")&&ReferenceEquals(game.Profile,p)&&p.revision==revision&&p.SelectedCar?.instanceId==carId&&expectedCart.MatchesRows(game.CartLines)&&content!=null&&ReferenceEquals(root.Q("blockPreparationReview"),restoredReview)){var offset=restoreScroll.Value;content.scrollOffset=new Vector2(Mathf.Clamp(offset.x,0,content.horizontalScroller.highValue),Mathf.Clamp(offset.y,0,content.verticalScroller.highValue));}});}
        }
        string BlockChoiceText(BlockPartChoice choice)
        {
            if(choice.Source=="Missing")return "Missing / no part";if(choice.Source=="Cart")return "Cart · "+game.Profile.catalog.Find(choice.Id)?.name;
            if(choice.Source=="New"){var d=game.Profile.catalog.Find(choice.Id);return "New · "+d.name+" · "+InventoryUnits.Count(game.Profile,game.Profile.SelectedCar,d)+" units · "+DisplayUnits.Money(PartsMarket.Quote(game.Profile,d,InventoryUnits.Count(game.Profile,game.Profile.SelectedCar,d)).cost);}
            var part=game.Profile.parts.Find(i=>i.instanceId==choice.Id);return choice.Source+" · "+game.Profile.catalog.Find(part.definitionId).name+" · "+part.condition.health.ToString("P0")+(part.condition.failed?" · FAILED":"")+" · #"+part.instanceId.Substring(Math.Max(0,part.instanceId.Length-6));
        }
    }
}
