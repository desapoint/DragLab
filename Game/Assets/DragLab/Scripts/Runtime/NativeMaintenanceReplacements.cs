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
    internal sealed class MaintenanceReplacementActionProof
    {
        sealed class TargetFact
        {
            internal readonly string Key,PartId,DefinitionId,Position,Role,MemberId;
            internal readonly bool Complete,Broken;
            internal readonly long ConditionBits;
            internal readonly int Count,Category;
            internal readonly ElementFault Fault;
            internal TargetFact(ReplacementTarget value)
            {Key=value.key;PartId=value.partId;DefinitionId=value.definitionId;Position=value.position;Role=value.role;MemberId=value.MemberId;Fault=value.Fault;Complete=value.complete;Broken=value.broken;ConditionBits=BitConverter.DoubleToInt64Bits(value.condition);Count=value.count;Category=(int)value.category;}
            internal bool Matches(TargetFact value)=>value!=null&&Key==value.Key&&PartId==value.PartId&&DefinitionId==value.DefinitionId&&Position==value.Position&&Role==value.Role&&MemberId==value.MemberId&&Fault==value.Fault&&Complete==value.Complete&&Broken==value.Broken&&ConditionBits==value.ConditionBits&&Count==value.Count&&Category==value.Category;
        }
        sealed class SupplyFact
        {
            internal readonly string DefinitionId;
            internal readonly int Units,Generation;
            internal SupplyFact(ReservedPartSupply value){DefinitionId=value.definitionId;Units=value.units;Generation=value.generation;}
            internal bool Matches(SupplyFact value)=>value!=null&&DefinitionId==value.DefinitionId&&Units==value.Units&&Generation==value.Generation;
        }
        readonly PlayerProfile owner;
        readonly OwnedCar targetOwner;
        readonly string carId,selectedOwnerId;
        readonly long revision,thresholdBits;
        readonly bool brokenOnly;
        readonly int total,cash,reputation,completedRuns,cartVersion,cartCreatedRun,cartExpiresRun,cartGeneration;
        readonly string reservedCartCarId;
        readonly CartRowsSnapshot originalCart,plannedRows,reservationRows;
        readonly string[] selectedKeys;
        readonly TargetFact[] candidates,selectedTargets;
        readonly CartQueryPurchaseRow[] purchases;
        readonly CartQuerySaleRow[] sales;
        readonly CartQueryBlockCheck[] blocks;
        readonly SupplyFact[] reservedSupply;
        readonly int deliveryFee,localUnits,expressUnits;
        internal long Revision=>revision;
        MaintenanceReplacementActionProof(PlayerProfile profile,string targetCarId,long capturedRevision,string selectedId,
            CartRowsSnapshot cart,ReplacementPlan plan,ReplacementCartPlan combined,bool onlyBroken,double threshold,IEnumerable<ReplacementTarget> allTargets,IEnumerable<string> keys)
        {
            owner=profile;targetOwner=profile.cars.Find(c=>c.instanceId==targetCarId);carId=targetCarId;selectedOwnerId=selectedId;revision=capturedRevision;
            brokenOnly=onlyBroken;thresholdBits=BitConverter.DoubleToInt64Bits(threshold);originalCart=cart;plannedRows=CartRowsSnapshot.Capture(combined.lines);
            cash=profile.cash;reputation=profile.reputation;completedRuns=profile.vehicleStock.completedRuns;
            var reservation=profile.inventory.cart;cartVersion=reservation?.version??-1;cartCreatedRun=reservation?.createdRun??-1;cartExpiresRun=reservation?.expiresRun??-1;cartGeneration=reservation?.generation??-1;reservedCartCarId=reservation?.carId;
            reservationRows=reservation?.lines==null?null:CartRowsSnapshot.Capture(reservation.lines);
            reservedSupply=reservation?.supply==null?Array.Empty<SupplyFact>():reservation.supply.Select(s=>new SupplyFact(s)).ToArray();
            selectedKeys=(keys??Enumerable.Empty<string>()).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            candidates=allTargets.Select(t=>new TargetFact(t)).ToArray();selectedTargets=plan.targets.Select(t=>new TargetFact(t)).ToArray();
            purchases=combined.QueryTotal.PurchaseRows;sales=combined.QueryTotal.SaleRows;blocks=combined.QueryTotal.BlockChecks;total=combined.cost;
            deliveryFee=combined.deliveryFee;localUnits=combined.localUnits;expressUnits=combined.expressUnits;
        }
        internal static MaintenanceReplacementActionProof Capture(PlayerProfile profile,string carId,long revision,string selectedOwnerId,
            CartRowsSnapshot cart,ReplacementPlan plan,ReplacementCartPlan combined,bool brokenOnly,double threshold,
            IEnumerable<ReplacementTarget> candidates,IEnumerable<string> keys)
            =>new MaintenanceReplacementActionProof(profile,carId,revision,selectedOwnerId,cart,plan,combined,brokenOnly,threshold,candidates,keys);
        internal bool Matches(PlayerProfile profile,string targetCarId,long currentRevision,CartRowsSnapshot currentCart,
            ReplacementPlan plan,ReplacementCartPlan combined,bool onlyBroken,double threshold,
            IEnumerable<ReplacementTarget> currentCandidates,IEnumerable<string> keys,out string mismatch)
        {
            if(!MatchesOwner(profile,targetCarId,currentRevision,currentCart,currentCandidates,out mismatch))return false;
            if(brokenOnly!=onlyBroken||thresholdBits!=BitConverter.DoubleToInt64Bits(threshold)||
                !plannedRows.RawEquals(CartRowsSnapshot.Capture(combined.lines))||
                !selectedKeys.SequenceEqual((keys??Enumerable.Empty<string>()).OrderBy(x=>x,StringComparer.Ordinal),StringComparer.Ordinal))return Fail(out mismatch,"review context or cart rows differ");
            var nowSelected=plan.targets.Select(t=>new TargetFact(t)).ToArray();
            if(!MatchTargets(selectedTargets,nowSelected))return Fail(out mismatch,"selected target facts differ");
            if(combined.cost!=total||combined.deliveryFee!=deliveryFee||combined.localUnits!=localUnits||combined.expressUnits!=expressUnits)return Fail(out mismatch,"combined total or delivery facts differ");
            if(!MatchPurchases(purchases,combined.QueryTotal.PurchaseRows))return Fail(out mismatch,"ordered purchase rows differ");
            if(!MatchSales(sales,combined.QueryTotal.SaleRows))return Fail(out mismatch,"ordered sale rows differ");
            if(!MatchBlocks(blocks,combined.QueryTotal.BlockChecks))return Fail(out mismatch,"ordered physical block checks differ");
            return true;
        }

        internal bool MatchesOwner(PlayerProfile profile,string targetCarId,long currentRevision,CartRowsSnapshot currentCart,
            IEnumerable<ReplacementTarget> currentCandidates,out string mismatch)
        {
            mismatch=null;
            if(!ReferenceEquals(owner,profile)||targetCarId!=carId||currentRevision!=revision||profile.selectedOwnedVehicleId!=selectedOwnerId||
                !ReferenceEquals(targetOwner,profile.cars.Find(c=>c.instanceId==carId))||originalCart==null||!originalCart.RawEquals(currentCart))
                return Fail(out mismatch,"review context or cart rows differ");
            if(profile.cash!=cash||profile.reputation!=reputation||profile.vehicleStock.completedRuns!=completedRuns)return Fail(out mismatch,"cash, reputation or run count differs");
            var reservation=profile.inventory.cart;
            if((reservation?.version??-1)!=cartVersion||(reservation?.createdRun??-1)!=cartCreatedRun||(reservation?.expiresRun??-1)!=cartExpiresRun||
                (reservation?.generation??-1)!=cartGeneration||reservation?.carId!=reservedCartCarId)return Fail(out mismatch,"reservation header differs");
            var reservationRowsNow=reservation?.lines==null?null:CartRowsSnapshot.Capture(reservation.lines);
            if(reservationRows==null?reservationRowsNow!=null:!reservationRows.RawEquals(reservationRowsNow))return Fail(out mismatch,"reserved rows differ");
            var supplyNow=reservation?.supply==null?Array.Empty<SupplyFact>():reservation.supply.Select(s=>new SupplyFact(s)).ToArray();
            if(reservedSupply.Length!=supplyNow.Length)return Fail(out mismatch,"reserved supply count differs");for(int i=0;i<reservedSupply.Length;i++)if(!reservedSupply[i].Matches(supplyNow[i]))return Fail(out mismatch,"reserved supply facts differ");
            var nowCandidates=currentCandidates.Select(t=>new TargetFact(t)).ToArray();
            if(!MatchTargets(candidates,nowCandidates))return Fail(out mismatch,"candidate target facts differ");
            return true;
        }

        internal bool MatchesCurrentOwner(PlayerProfile profile,string targetCarId,CartRowsSnapshot currentCart)
            => MatchesOwner(profile,targetCarId,profile.revision,currentCart,
                MaintenanceReplacements.Candidates(profile,targetCarId,brokenOnly,BitConverter.Int64BitsToDouble(thresholdBits)),out _);

        static bool Fail(out string mismatch,string reason){mismatch=reason;return false;}
        static bool MatchTargets(TargetFact[] expected,TargetFact[] actual)
        {if(expected==null||actual==null)return expected==actual;if(expected.Length!=actual.Length)return false;for(int i=0;i<expected.Length;i++)if(!expected[i].Matches(actual[i]))return false;return true;}
        static bool MatchPurchases(CartQueryPurchaseRow[] expected,CartQueryPurchaseRow[] actual)
        {
            if(expected==null||actual==null)return expected==actual;
            if(expected.Length!=actual.Length)return false;
            for(int i=0;i<expected.Length;i++){var a=expected[i];var b=actual[i];if(a.RowIndex!=b.RowIndex||a.QuantityOrdinal!=b.QuantityOrdinal||a.RequiredUnits!=b.RequiredUnits||a.BasePrice!=b.BasePrice||a.Cost!=b.Cost||a.Fee!=b.Fee||a.LocalUnits!=b.LocalUnits||a.ExpressUnits!=b.ExpressUnits||a.MarketSourceOrdinal!=b.MarketSourceOrdinal||a.AvailableBefore!=b.AvailableBefore||a.AvailableAfter!=b.AvailableAfter||a.Action!=b.Action||a.DefinitionId!=b.DefinitionId||a.Role!=b.Role)return false;}
            return true;
        }
        static bool MatchSales(CartQuerySaleRow[] expected,CartQuerySaleRow[] actual)
        {
            if(expected==null||actual==null)return expected==actual;
            if(expected.Length!=actual.Length)return false;
            for(int i=0;i<expected.Length;i++){var a=expected[i];var b=actual[i];if(a.RowIndex!=b.RowIndex||a.RoundedPrice!=b.RoundedPrice||a.Action!=b.Action||a.RawAssetId!=b.RawAssetId||a.IsUnit!=b.IsUnit)return false;}
            return true;
        }
        static bool MatchBlocks(CartQueryBlockCheck[] expected,CartQueryBlockCheck[] actual)
        {
            if(expected==null||actual==null)return expected==actual;
            if(expected.Length!=actual.Length)return false;
            for(int i=0;i<expected.Length;i++){var a=expected[i];var b=actual[i];var aErrors=a.Errors;var bErrors=b.Errors;if(a.TargetCarId!=b.TargetCarId||a.Drivable!=b.Drivable||(aErrors==null||bErrors==null?aErrors!=bErrors:!aErrors.SequenceEqual(bErrors,StringComparer.Ordinal)))return false;}
            return true;
        }
    }
    internal sealed partial class NativeMenuShell
    {
        Action updateMaintenanceReservationDialog;

        internal void UpdateMaintenanceReservationDialog() => updateMaintenanceReservationDialog?.Invoke();

        void ReplacementActions(VisualElement parent,OwnedCar car,bool available,bool hasBroken)
        {
            var row=new VisualElement();row.AddToClassList("maintenance-part-actions");parent.Add(row);
            MaintenanceButton(row,"maintenanceReplaceBroken","Replace broken",()=>OpenReplacements(car.instanceId,true),available&&hasBroken);
            MaintenanceButton(row,"maintenanceReplaceWorn","Replace under 15%",()=>OpenReplacements(car.instanceId,false),available);
            var held=game.Profile.inventory.cart;
            if(held?.carId==car.instanceId&&held.lines.Count>0)MaintenanceButton(row,"maintenanceCart","View cart",()=>{
                if(!game.SelectNativeCar(car.instanceId,game.Profile.revision)){root.Q<Label>("carSelectionError").text=game.NativeNotice;return;}
                cartPageRequestedOwner=car.instanceId;game.QueueNativeNavigation("Parts");
            },true);
        }
        void OpenReplacements(string carId,bool brokenOnly)
        {
            if(ModalOpen||!OwnedDetailsOpen||ownedDetailId!=carId)return;
            long revision=game.Profile.revision;double threshold=15;
            var excluded=new HashSet<string>(StringComparer.Ordinal);var selected=new HashSet<string>(StringComparer.Ordinal);
            var pills=new Dictionary<string,Label>();
            var list=new VisualElement{name="maintenanceReplacementTargets"};
            var summary=new Label{name="maintenanceReplacementSummary",enableRichText=false};var cost=new Label{name="maintenanceReplacementCost",enableRichText=false};
            var delivery=new Label{name="maintenanceReplacementDelivery",enableRichText=false};delivery.AddToClassList("car-warning");
            var error=new Label{name="maintenanceReplacementError",enableRichText=false};error.AddToClassList("car-critical");ReplacementPlan plan=null;
            var review=new VisualElement{name="maintenanceReplacementReview"};review.AddToClassList("part-purchase-review");review.Add(summary);review.Add(cost);review.Add(delivery);review.Add(error);
            Action reprice=null,rebuild=null;MaintenanceReplacementActionProof reviewed=null;
            var cartSnapshot=game.NativeReplacementCartSnapshot(carId);
            NativeTuningRange range=null;
            bool thresholdChangedDuringDrag=false;
            bool typedReservation=game.UsesTypedNativeCheckout;
            bool submitted=typedReservation&&game.MaintenanceReservationNeedsReload;
            var dialogActions=new List<DialogAction>{new DialogAction("Cancel",CloseDialog),new DialogAction("Add to cart",()=>{
                if(plan==null||plan.lines.Count==0||range?.Dragging==true)return;
                if(!game.StageNativeReplacements(carId,reviewed,cartSnapshot,brokenOnly,threshold,selected.ToArray())){error.text=game.NativeNotice;return;}
                if(typedReservation){submitted=true;UpdateMaintenanceReservationDialog();return;}
                CloseDialog();InvalidateOwnedGrid();Refresh();
            },true,id:"dialogConfirm")};
            if(typedReservation)
                dialogActions.Add(new DialogAction("Check save",()=>{
                    game.ResolveNativeMaintenanceReservation();UpdateMaintenanceReservationDialog();
                },true,id:"maintenanceCheckSave"));
            OpenDialog(brokenOnly?"Replace broken":"Replace worn",null,dialogActions.ToArray(),dismiss:()=>{
                updateMaintenanceReservationDialog=null;
                range?.RemoveFromHierarchy();
                review.RemoveFromHierarchy();
            },populate:content=>{
                var car=game.Profile.cars.Find(c=>c.instanceId==carId);content.Add(new Label(VehicleCollection.DisplayName(game.Profile.catalog,car)){name="maintenanceReplacementCar",enableRichText=false});
                content.Add(new Label("Matching parts · Install checked · Pay at checkout"){enableRichText=false});
                if(!brokenOnly){
                    content.Add(new Label("Below remaining condition"));
                    range=new NativeTuningRange("maintenanceThreshold",()=>(float)threshold,v=>threshold=Math.Round(v,1),()=>0,()=>100,()=>15,1,.1f,"%",()=>{
                        if(range.Dragging)thresholdChangedDuringDrag=true;
                        else rebuild();
                    },message=>error.text=message);
                    range.GestureStarted+=()=>{
                        list.SetEnabled(false);
                        root.Q<Button>("dialogConfirm").SetEnabled(false);
                    };
                    range.GestureFinished+=()=>{
                        list.SetEnabled(true);
                        if(thresholdChangedDuringDrag){thresholdChangedDuringDrag=false;rebuild();}
                        else root.Q<Button>("dialogConfirm").SetEnabled(plan?.lines.Count>0);
                    };
                    range.style.flexGrow=1;content.Add(range);
                }
                content.Add(list);
            });
            var actions=root.Q("modalActions");actions.parent.Insert(actions.parent.IndexOf(actions),review);
            reprice=()=>{
                try{
                    plan=game.PrepareNativeReplacementSelection(carId,brokenOnly,threshold,selected,out var candidates);int units=plan.targets.Sum(t=>t.count);summary.text=units+(units==1?" unit selected":" units selected");
                    var combined=game.PreviewNativeReplacements(carId,plan);cost.text="Cart total "+DisplayUnits.Money(combined.cost)+" · Balance after "+DisplayUnits.Money((long)game.Profile.cash-combined.cost);
                    reviewed=MaintenanceReplacementActionProof.Capture(game.Profile,carId,revision,game.Profile.selectedOwnedVehicleId,cartSnapshot,plan,combined,brokenOnly,threshold,candidates,selected);
                    delivery.text="Stock "+combined.localUnits+" units · Express "+combined.expressUnits+" units"+(combined.deliveryFee>0?" · Fee "+DisplayUnits.Money(combined.deliveryFee)+" included":"");
                    foreach(var pair in pills){
                        var definitions=plan.targets.Where(t=>t.partId==pair.Key).Select(t=>t.definitionId).ToArray();
                        var quotes=combined.lines.Where(l=>l.install&&definitions.Contains(l.definitionId)).Select(l=>combined.supply.TryGetValue(l.action+"/"+l.definitionId+"/"+l.role,out var q)?q:null).Where(q=>q!=null).ToArray();
                        int missing=quotes.Sum(q=>q.expressUnits),stock=quotes.Sum(q=>q.localUnits),fee=quotes.Sum(q=>q.fee),total=stock+missing;
                        pair.Value.text=missing>0?"Express · "+missing+"/"+total:"In stock · "+stock;
                        pair.Value.tooltip="Shop stock: "+stock+" of "+total+" units · Express: "+missing+(fee>0?" · +"+DisplayUnits.Money(fee)+" included in cart total":" · No delivery fee");
                        pair.Value.EnableInClassList("hidden",quotes.Length==0);pair.Value.EnableInClassList("car-warning",missing>0);
                    }
                    error.text=game.Profile.cash<combined.cost?"Not enough cash to checkout yet.":"";root.Q<Button>("dialogConfirm").SetEnabled(plan.lines.Count>0);
                }
                catch(Exception e){plan=null;reviewed=null;error.text=e.Message;root.Q<Button>("dialogConfirm").SetEnabled(false);}
            };
            rebuild=()=>{
                ClearPartCartSwitches();list.Clear();selected.Clear();pills.Clear();var candidates=MaintenanceReplacements.Candidates(game.Profile,carId,brokenOnly,threshold);
                foreach(var section in candidates.GroupBy(t=>NativePartBrowser.Section(t.category))){var group=new VisualElement();group.AddToClassList("owned-query-group");list.Add(group);group.Add(new Label(NativePartBrowser.SectionNames[(int)section.Key]));
                    foreach(var set in section.GroupBy(t=>t.partId)){var def=game.Profile.catalog.Find(game.Profile.parts.Find(p=>p.instanceId==set.Key).definitionId);var heading=new VisualElement();heading.AddToClassList("maintenance-supply-heading");group.Add(heading);heading.Add(new Label(def.name){enableRichText=false});var pill=new Label{name="maintenanceSupply:"+set.Key,enableRichText=false};pill.AddToClassList("maintenance-supply-pill");heading.Add(pill);pills[set.Key]=pill;
                        foreach(var target in set){if(!excluded.Contains(target.key))selected.Add(target.key);var row=new VisualElement();row.AddToClassList("setting-row");group.Add(row);var captionGroup=new VisualElement();captionGroup.AddToClassList("setting-caption");row.Add(captionGroup);string label=target.complete?(target.count>1?"Complete set · "+target.count+" units":"Complete part"):InventoryUnits.PositionLabel(game.Profile,game.Profile.cars.Find(c=>c.instanceId==carId),target.definitionId,target.position);var caption=new Label(label+" · "+target.condition.ToString("P1")+(target.broken?" · Fault":"")){enableRichText=false,tooltip=target.key};caption.AddToClassList("maintenance-part-name");caption.AddToClassList(target.broken?"car-critical":ServiceConditionClass(target.condition));captionGroup.Add(caption);
                            var toggle=new Toggle{name="maintenanceTarget:"+target.key,value=selected.Contains(target.key),focusable=false,tabIndex=-1};toggle.AddToClassList("setting-toggle");row.Add(toggle);var surface=new SwitchSurface(toggle);toggle.Q(className:"unity-toggle__input").Add(surface);switchSurfaces.Add(surface);partCartSwitches.Add(surface);surface.SetValue(toggle.value);toggle.RegisterValueChangedCallback(e=>{if(e.newValue){excluded.Remove(target.key);selected.Add(target.key);}else{excluded.Add(target.key);selected.Remove(target.key);}surface.SetValue(e.newValue);reprice();});
                        }
                    }
                }
                if(candidates.Length==0)list.Add(new Label("No matching components"));reprice();ExcludeTabTraversal();
            };
            rebuild();

            if(!typedReservation)return;
            var confirm=root.Q<Button>("dialogConfirm");
            var cancel=root.Q<Button>("dialogCancel");
            var close=root.Q<Button>("modalClose");
            var checkSave=root.Q<Button>("maintenanceCheckSave");
            var checkSaveCaption=checkSave.Q<Label>();
            checkSave.AddToClassList("hidden");
            NativeMaintenanceReservationState? shownState=null;
            string shownStatus=null;
            updateMaintenanceReservationDialog=()=>{
                if(!submitted)return;
                var state=game.MaintenanceReservationState;
                string status=game.MaintenanceReservationStatus;
                if(shownState==state&&shownStatus==status)return;
                shownState=state;shownStatus=status;

                if(state==NativeMaintenanceReservationState.Succeeded||state==NativeMaintenanceReservationState.Idle)
                {
                    CloseDialog();InvalidateOwnedGrid();Refresh();return;
                }

                bool held=game.MaintenanceReservationBlocksMutation;
                bool reload=game.MaintenanceReservationNeedsReload;
                bool check=state==NativeMaintenanceReservationState.CheckSave||state==NativeMaintenanceReservationState.Recover||reload;
                cancel.SetEnabled(!held);close.SetEnabled(!held);list.SetEnabled(!held&&!reload);
                range?.Allow(!held&&!reload);
                confirm.EnableInClassList("hidden",check);
                confirm.SetEnabled(!held&&!reload&&plan!=null&&plan.lines.Count>0);
                checkSave.EnableInClassList("hidden",!check);
                checkSave.SetEnabled(check);
                if(check)checkSaveCaption.text=reload?"Reload garage":state==NativeMaintenanceReservationState.Recover?"Recover save":"Check save";
                error.text=status;
                error.EnableInClassList("car-critical",state==NativeMaintenanceReservationState.Failed);
                error.EnableInClassList("car-warning",held);
                if(state==NativeMaintenanceReservationState.Failed&&!reload)submitted=false;
            };
            UpdateMaintenanceReservationDialog();
        }
    }
    public sealed partial class PrototypeGame
    {
        PartCartLine[] NativeReplacementCart(string carId)
        {
            var saved=profile.inventory.cart;
            if(saved!=null&&saved.carId!=carId)throw new InvalidOperationException("The cart belongs to another car. Checkout or clear it first.");
            if(cart.Count>0){if(cartOwner!=carId)throw new InvalidOperationException("The cart belongs to another car. Checkout or clear it first.");return cart.Select(l=>l.Copy()).ToArray();}
            if(saved==null)return Array.Empty<PartCartLine>();
            return saved.lines.Select(l=>l.Copy()).ToArray();
        }
        internal CartRowsSnapshot NativeReplacementCartSnapshot(string carId)
        {try{return CartRowsSnapshot.Capture(NativeReplacementCart(carId));}catch(InvalidOperationException){return null;}}
        internal ReplacementPlan PrepareNativeReplacementSelection(string carId,bool brokenOnly,double threshold,
            IEnumerable<string> keys,out ReplacementTarget[] candidates)
        {
            var plan=MaintenanceReplacements.PrepareSelection(profile,carId,brokenOnly,threshold,keys,out candidates);
            foreach(var line in plan.lines)
                MaintenanceReplacements.RequireOffer(profile,profile.catalog.Find(line.definitionId));
            return plan;
        }

        internal ReplacementCartPlan PreviewNativeReplacements(string carId,ReplacementPlan plan)
        {
            var existing=NativeReplacementCart(carId);
            if(plan.lines.Count==0&&existing.Length==0)
                return new ReplacementCartPlan{lines=new List<PartCartLine>(),QueryTotal=new CartQueryTotalResult(total:0)};
            var rows=MaintenanceReplacements.MergeRows(plan,existing);
            var total=QueryCartTotal(carId,CartQueryInput.Capture(rows),true);
            return MaintenanceReplacements.PriceCart(rows,total);
        }
        internal bool StageNativeReplacements(string carId,MaintenanceReplacementActionProof reviewed,CartRowsSnapshot cartSnapshot,bool brokenOnly,double threshold,string[] keys)
        {
            if(BlockForPendingSave())return false;
            try{
                if(screen!="Garage"||pendingAction!=null||reviewed==null)throw new InvalidOperationException("Car or stock changed. Reopen maintenance.");
                if(cartSnapshot==null||!cartSnapshot.RawEquals(NativeReplacementCartSnapshot(carId)))throw new InvalidOperationException("Cart changed. Reopen maintenance.");
                var plan=PrepareNativeReplacementSelection(carId,brokenOnly,threshold,keys,out var allTargets);if(plan.lines.Count==0)throw new InvalidOperationException("Select at least one replacement.");
                var combined=PreviewNativeReplacements(carId,plan);
                if(!reviewed.Matches(profile,carId,profile.revision,NativeReplacementCartSnapshot(carId),plan,combined,brokenOnly,threshold,allTargets,keys,out var mismatch))throw new InvalidOperationException("Car, stock or replacement targets changed. Reopen maintenance. Stale proof: "+mismatch+".");
                if(UsesTypedNativeCheckout)
                    return BeginMaintenanceReservation(carId,reviewed,combined);
                if(!CartReservations.SameCart(profile,carId,CartQueryInput.Capture(combined.lines))&&
                    !CommitParts(reviewed.Revision,p=>CartReservations.Capture(p,carId,combined.lines)))return false;
                cartOwner=carId;cart.Clear();cart.AddRange(combined.lines.Select(l=>l.Copy()));CartChanged();notice="Replacements added to cart. Pay and install at checkout.";return true;
            }catch(Exception e){notice=e.Message;return false;}
        }
    }
}
