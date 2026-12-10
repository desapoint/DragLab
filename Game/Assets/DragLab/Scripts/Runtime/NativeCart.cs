using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuShell
    {
        bool cartPageOpen;
        string cartPageOwner,cartPageRequestedOwner;
        long cartPageOwnerEpoch;
        CartRowsSnapshot cartPageKey;
        readonly CartInspectionMemo cartInspectionMemo = new CartInspectionMemo();
        CartPricingRequest pendingCartPricing;
        CartInspectionRequest pendingCartInspection;
        Task<CartQueryPhysicalResult> cartInspectionWorker;
        static readonly CartQueryInput EmptyCartInspectionInput = CartQueryInput.Capture(Array.Empty<PartCartLine>());
        readonly CartScrollRestore cartRowScrollRestore = new CartScrollRestore();
        readonly CartScrollRestore cartPreviewScrollRestore = new CartScrollRestore();
        PrototypeGame.CartPreviewSources cartPageSources;
        long cartPageRevision;
        int cartPageCash;
        (SpeedUnit Speed, PressureUnit Pressure, TorqueUnit Torque) cartPageUnits;
        VisualElement cartPage,cartRows,cartPreview;
        ScrollView cartScroll,cartPreviewScroll;
        Label cartError,cartEmpty;
        string cartReceipt;
        Button cartCheckout,cartClear,cartWarnings;
        TypedCheckoutQuote nativeCheckoutQuote;
        string nativeCheckoutContents,nativeCheckoutPayment;
        Button nativeCheckoutConfirm,nativeCheckoutCancel,nativeCheckoutClose;
        Label nativeCheckoutConfirmCaption,nativeCheckoutStatus;
        bool nativeCheckoutSubmitted,nativeCheckoutActionIsReview;
        Action reviewEngineSwap, finishEngineSwap;
        SetupWarning[] cartCurrentWarnings=Array.Empty<SetupWarning>(),cartPlannedWarnings;
        string cartWarningUnavailable;
        readonly Dictionary<string,Dictionary<string,bool>> cartStatGroups=new Dictionary<string,Dictionary<string,bool>>();
        readonly Dictionary<string,bool> cartStatDifferences=new Dictionary<string,bool>();
        readonly List<RacingSurface> cartPageSurfaces=new List<RacingSurface>();
        internal bool CartPageOpen=>cartPageOpen;
        internal int CartPreviewBuildCount {get;private set;}
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal int CartInspectionMemoHits => cartInspectionMemo.Hits;
        internal bool CartInspectionPublicationHeld { get; set; }
        internal bool CartInspectionWorkReady => pendingCartInspection?.Worker?.IsCompleted == true &&
            (pendingCartInspection.Result != null || pendingCartInspection.Worker.Status != TaskStatus.RanToCompletion);
        internal int CartInspectionStaleRejectCount { get; private set; }
        internal int CartInspectionWorkerLaunchCount { get; private set; }
#endif
        bool NativeCheckoutDialogAttached=>nativeCheckoutStatus!=null&&nativeCheckoutConfirm!=null&&
            nativeCheckoutStatus.panel!=null&&nativeCheckoutConfirm.panel!=null&&
            ReferenceEquals(nativeCheckoutStatus.panel,root.panel)&&ReferenceEquals(nativeCheckoutConfirm.panel,root.panel)&&ModalOpen;

        void SetNativeCheckoutAction(string caption,bool enabled)
        {
            if(nativeCheckoutConfirm==null)return;
            if(nativeCheckoutConfirmCaption!=null)nativeCheckoutConfirmCaption.text=caption;
            else nativeCheckoutConfirm.text=caption;
            nativeCheckoutConfirm.SetEnabled(enabled);
        }

        void ClearNativeCheckoutDialog()
        {
            nativeCheckoutQuote=null;
            nativeCheckoutConfirm=nativeCheckoutCancel=nativeCheckoutClose=null;
            nativeCheckoutConfirmCaption=nativeCheckoutStatus=null;
            nativeCheckoutSubmitted=nativeCheckoutActionIsReview=false;
            reviewEngineSwap=finishEngineSwap=null;
        }

        // The owner tick updates only the existing checkout dialog. It never rebuilds or retries
        // a purchase; Check save and Recover are explicit, read-only/recovery actions.
        internal void UpdateNativeCheckoutDialog()
        {
            if(!NativeCheckoutDialogAttached||!nativeCheckoutSubmitted)return;

            bool dismissible=!game.NativeCheckoutBlocksMutation;
            nativeCheckoutCancel.SetEnabled(dismissible);
            nativeCheckoutClose.SetEnabled(dismissible);

            string status=game.NativeCheckoutStatus;
            switch(game.NativeCheckoutState) {
                case NativeCartCheckoutState.Pending:
                    nativeCheckoutStatus.text=string.IsNullOrEmpty(status)?"Saving checkout…":status;
                    SetNativeCheckoutAction("Confirm",false);
                    break;
                case NativeCartCheckoutState.CheckSave:
                    nativeCheckoutStatus.text=string.IsNullOrEmpty(status)?"Checking whether checkout was saved…":status;
                    nativeCheckoutActionIsReview=false;
                    SetNativeCheckoutAction("Check save",true);
                    break;
                case NativeCartCheckoutState.Recover:
                    nativeCheckoutStatus.text=string.IsNullOrEmpty(status)?"Checkout needs save recovery.":status;
                    nativeCheckoutActionIsReview=false;
                    SetNativeCheckoutAction("Recover",true);
                    break;
                case NativeCartCheckoutState.Failed:
                    nativeCheckoutSubmitted=false;
                    nativeCheckoutStatus.text=string.IsNullOrEmpty(status)?"Checkout failed. Review the cart before trying again.":status;
                    nativeCheckoutActionIsReview=true;
                    SetNativeCheckoutAction(NativeCheckoutReviewCaption,true);
                    break;
                case NativeCartCheckoutState.Succeeded:
                    nativeCheckoutSubmitted=false;
                    if(finishEngineSwap!=null){finishEngineSwap();break;}
                    cartReceipt="Checkout complete · "+nativeCheckoutContents+"\n"+nativeCheckoutPayment+" · Balance "+DisplayUnits.Money(game.Profile.cash)+"\nOpen inventory to find your stored parts, or Installed to review your fitted parts.";
                    cartPageKey=null;partsStateKey=null;partsNotice.text="";
                    CloseDialog();
                    break;
                default:
                    nativeCheckoutSubmitted=false;
                    nativeCheckoutStatus.text=string.IsNullOrEmpty(status)?"Checkout was not completed. Review the cart for a fresh quote.":status;
                    nativeCheckoutActionIsReview=true;
                    SetNativeCheckoutAction(NativeCheckoutReviewCaption,true);
                    break;
            }
        }
        internal static string NativeCartRowKey(PartCartLine line)=>line.action+"/"+(line.assetId??line.definitionId)+"/"+line.role;
        internal static string CartPaymentTitle(long total)=>total<0?"You receive":total>0?"You pay":"No payment";
        internal static string CartPaymentAmount(long total)=>DisplayUnits.Money(total<0?-total:total);
        string CartLineSummary(PartCartLine line)
        {
            if(line.action==CartAction.Move)return "Move to "+InventoryLocation(line.destinationId)+" · At checkout";
            if(line.action==CartAction.SellPart||line.action==CartAction.SellUnit)return "Sell to dealer · Paid at checkout";
            bool fresh=line.action==CartAction.NewSet||line.action==CartAction.NewUnits;
            return "Buy "+(fresh?"new":"used")+" · "+(line.install?"Install on "+VehicleCollection.DisplayName(game.Profile.catalog,game.Profile.SelectedCar):"Keep in "+InventoryLocation(SharedInventory.Garage));
        }
        void BrowseFromCart(string source)
        {
            ResetMenuEntry("Parts");game.SelectPartsPage(source);cartPage.AddToClassList("hidden");RefreshParts("Parts");
        }
        void CartSurface(VisualElement owner,RacingSurface.Kind kind){AddSurface(owner,kind);cartPageSurfaces.Add(owner.Q<RacingSurface>());}
        Button CartButton(VisualElement parent,string id,string text,Action action)
        {
            var b=new Button(action){name=id,text=text,focusable=false,tabIndex=-1};b.AddToClassList("action-button");parent.Add(b);CartSurface(b,RacingSurface.Kind.SecondaryAction);return b;
        }
        void InitializeNativeCart()
        {
            cartPage=new VisualElement{name="cartPage"};cartPage.AddToClassList("cart-page");cartPage.AddToClassList("hidden");root.Q(className:"workspace").Add(cartPage);
            var heading=new VisualElement();heading.AddToClassList("car-details-heading");cartPage.Add(heading);
            var back=new Button(BackFromNativeCart){name="cartBack",focusable=false,tabIndex=-1};back.AddToClassList("action-button");back.AddToClassList("car-back-button");heading.Add(back);AddSurface(back,RacingSurface.Kind.SecondaryAction);back.Add(new FilledMenuIcon("Back"));back.tooltip="Back to parts";
            var title=new Label("Cart");title.AddToClassList("car-detail-title");heading.Add(title);
            cartWarnings=WarningButton(heading,"cartWarnings",cartCurrentWarnings,()=>OpenCombinedWarnings(cartCurrentWarnings,cartPlannedWarnings,true,"Warnings",cartWarningUnavailable),(element,kind)=>AddSurface(element,kind));
            cartWarnings.AddToClassList("warning-header-button");
            var guidance=new Label("Review purchases, sales and moves. Your money and parts change together when you confirm checkout."){name="cartGuidance"};guidance.AddToClassList("commerce-guidance");cartPage.Add(guidance);
            var columns=new VisualElement{name="cartColumns"};columns.AddToClassList("cart-columns");cartPage.Add(columns);
            var list=new VisualElement();list.AddToClassList("cart-list-frame");columns.Add(list);AddSurface(list,RacingSurface.Kind.Panel);
            cartScroll=new ScrollView{name="cartScroll",horizontalScrollerVisibility=ScrollerVisibility.Hidden};cartScroll.AddToClassList("cart-list-scroll");list.Add(cartScroll);
            cartRows=new VisualElement{name="cartRows"};cartScroll.Add(cartRows);cartEmpty=new Label{name="cartEmpty",enableRichText=false};cartEmpty.AddToClassList("car-empty");cartScroll.Add(cartEmpty);
            var browse=new VisualElement{name="cartBrowseActions"};browse.AddToClassList("cart-row-controls");cartScroll.Add(browse);
            PartButton(browse,"cartShop","Browse shop",()=>BrowseFromCart("Shop"));PartButton(browse,"cartInventory","View inventory",()=>BrowseFromCart("Inventory"));PartButton(browse,"cartInstalled","View installed",()=>BrowseFromCart("Installed"));
            var right=new VisualElement();right.AddToClassList("cart-preview-frame");columns.Add(right);AddSurface(right,RacingSurface.Kind.Panel);
            cartPreviewScroll=new ScrollView{name="cartPreviewScroll",horizontalScrollerVisibility=ScrollerVisibility.Hidden};cartPreviewScroll.AddToClassList("cart-preview-scroll");right.Add(cartPreviewScroll);cartPreview=new VisualElement();cartPreviewScroll.Add(cartPreview);
            var footer=new VisualElement{name="cartFooter"};footer.AddToClassList("cart-footer");cartPage.Add(footer);
            var totals=new VisualElement{name="cartTotals"};totals.AddToClassList("cart-totals");footer.Add(totals);
            foreach(string id in new[]{"Purchases","Credits","Total","Balance"}){var cell=new VisualElement();cell.AddToClassList("cart-total-cell");totals.Add(cell);cell.Add(new Label(id=="Balance"?"Balance after":id=="Credits"?"Sales":id=="Total"?"You pay":id){name="cartHeading"+id});var value=new Label{name="cart"+id};value.AddToClassList("cart-total-value");cell.Add(value);}
            var deliveryNote=new Label{name="cartDelivery",enableRichText=false};deliveryNote.AddToClassList("car-warning");deliveryNote.AddToClassList("hidden");footer.Add(deliveryNote);
            cartError=new Label{name="cartError",enableRichText=false};cartError.AddToClassList("car-critical");footer.Add(cartError);
            var actions=new VisualElement{name="cartActions"};actions.AddToClassList("car-details-actions");footer.Add(actions);
            cartClear=new Button(()=>OpenDialog("Clear cart?","Remove all planned purchases, sales and moves, and release their stock reservations. Your owned parts and money stay as they are.",new[]{new DialogAction("Cancel",CloseDialog),new DialogAction("Clear",()=>{game.ClearNativeCart();CloseDialog();partsStateKey=null;cartPageKey=null;RefreshNativeCart("Parts");},true)})){name="cartClear",text="Clear",focusable=false,tabIndex=-1};cartClear.AddToClassList("action-button");actions.Add(cartClear);AddSurface(cartClear,RacingSurface.Kind.SecondaryAction);
            cartCheckout=new Button(ConfirmNativeCart){name="cartCheckout",text="Checkout",focusable=false,tabIndex=-1};cartCheckout.AddToClassList("action-button");cartCheckout.AddToClassList("primary-action");actions.Add(cartCheckout);AddSurface(cartCheckout,RacingSurface.Kind.Action);
        }
        void OpenNativeCart()
        {
            using var cartTiming = FramePacingProbe.Measure(FramePacingProbe.NativeCartSlot);
            if(ModalOpen)CloseDialog();game.PrepareNativeCart();SetCartPageOwner(game.Profile.SelectedCar?.instanceId);cartPageOpen=true;
            RefreshParts("Parts");
            RefreshNativeCart("Parts");
        }
        void BackFromNativeCart()
        {
            ResetCartPreviewScroll();
            cartPageOpen=false;cartPage.AddToClassList("hidden");RefreshParts("Parts");
        }
        void SetCartPageOwner(string owner)
        {
            long epoch = ProfileStore.OwnerEpoch;
            if (cartPageOwner == owner && cartPageOwnerEpoch == epoch) return;
            ResetCartPreviewScroll();
            cartPageKey = null;
            cartReceipt = null;
            cartPageOwner = owner;
            cartPageOwnerEpoch = epoch;
        }
        void ResetCartPreviewScroll()
        {
            InvalidatePendingCartInspection();
            cartRowScrollRestore.Clear();
            cartPreviewScrollRestore.Clear();
            cartPreviewScroll.scrollOffset = Vector2.zero;
        }
        void EditCartPurchase(PartCartLine line)
        {
            var d=game.Profile.catalog.Find(line.definitionId);if(d==null){cartError.text="Offer unavailable.";return;}
            var stock=line.action==CartAction.BuyUsed?game.Profile.inventory.dealer.Find(s=>s.Id==line.assetId):null;
            if(line.action==CartAction.BuyUsed&&stock==null){cartError.text="Used stock unavailable.";return;}
            OpenPartPurchase(new NativePartEntry{Id=stock==null?"new:"+d.id:"used:"+stock.Id,Source=stock==null?"New":"Used",Definition=d,AssetId=stock?.Id,Part=stock?.part,Unit=stock?.unit,Price=stock==null?InventoryPricing.NewSet(d):game.NativeUsedPrice(stock)},line);
        }
        void RefreshNativeCart(string route, CartDisplayQuote refreshedQuote=null)
        {
            if (game.NativeCheckoutBlocksMutation) return;
            using var cartTiming = FramePacingProbe.Measure(FramePacingProbe.NativeCartSlot);
            PlayerProfile p;OwnedCar car;var units=default(UnitPreferences);var displayUnits=default((SpeedUnit Speed, PressureUnit Pressure, TorqueUnit Torque));
            bool current;
            using(FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.SourceFreshness))
            {
            if(route=="Parts"&&cartPageRequestedOwner!=null){SetCartPageOwner(cartPageRequestedOwner);cartPageOpen=cartPageOwner==game.Profile.SelectedCar?.instanceId;cartPageRequestedOwner=null;}
            else if(route!="Garage"&&route!="Parts")cartPageRequestedOwner=null;
            if(route!="Parts"&&route!="Settings"&&cartPageOpen)
            {
                ResetCartPreviewScroll();
                cartPageOpen=false;
            }
            if((cartPageOpen||cartPageOwner!=null)&&cartPageOwner!=game.Profile.SelectedCar?.instanceId){SetCartPageOwner(null);cartPageOpen=false;}
            else if (cartPageOpen && cartPageOwnerEpoch != ProfileStore.OwnerEpoch) SetCartPageOwner(cartPageOwner);
            cartPage.EnableInClassList("hidden",route!="Parts"||!cartPageOpen);
            if(route!="Parts"||!cartPageOpen)
            {
                CancelPendingCartInspection();
                return;
            }
            game.PrepareNativeCart();p=game.Profile;car=p.SelectedCar;units=SharedUnitSettings.Current;
            displayUnits=(units.speed,units.pressure,units.torque);
            current=cartPageRevision==p.revision&&cartPageCash==p.cash&&cartPageUnits.Equals(displayUnits)&&
                cartPageKey?.MatchesRows(game.CartLines)==true&&cartPageSources?.Matches(p)==true;
            }
            if(current)
            {
                if (pendingCartPricing != null)
                {
                    var pricing = pendingCartPricing;
                    if (!ModalOpen && pricing.IssuedFrame != Time.frameCount)
                        PublishCartQuote(p, car, game.CartLines, cartPageKey, pricing);
                }
                else
                {
                    cartRowScrollRestore.TryRestore(cartScroll, cartRows);
                    if (pendingCartInspection != null) PublishPendingCartInspection(car, units);
                    else cartPreviewScrollRestore.TryRestore(cartPreviewScroll, cartPreview);
                }
                return;
            }
            PartCartLine[] lines;CartRowsSnapshot key;CartQueryInput input;
            using(FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.SourceCapture))
            {
            lines = game.CartLines.ToArray();
            key = CartRowsSnapshot.Capture(lines);
            cartPageRevision = p.revision;
            cartPageCash = p.cash;
            cartPageUnits = displayUnits;
            cartPageKey = key;
            cartPageSources = new PrototypeGame.CartPreviewSources(p, car, lines);
            // The placeholder can shrink the scroller to zero before another refresh or route change.
            cartRowScrollRestore.Capture(cartScroll);
            cartPreviewScrollRestore.Capture(cartPreviewScroll);
            pendingCartPricing=null;
            pendingCartInspection=null;
            }
            using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.RowAndFooterUi))
            {
                foreach (var surface in cartPageSurfaces) surfaces.Remove(surface);
                cartPageSurfaces.Clear();
                cartRows.Clear();
                cartPreview.Clear();
            }
            using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.SourceCapture))
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceQueryInput))
                input = CartQueryInput.Capture(lines);

            var request = new CartPricingRequest(input, Time.frameCount);
            if (lines.Length > 0 && refreshedQuote == null)
            {
                using var priceUi = FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.RowAndFooterUi);
                pendingCartPricing = request;
                cartCheckout.SetEnabled(false);
                cartClear.SetEnabled(true);
                ShowCartWarningsPending("Pricing cart…");
                cartError.text = "";
                cartEmpty.AddToClassList("hidden");
                root.Q("cartBrowseActions").AddToClassList("hidden");
                root.Q("cartDelivery").AddToClassList("hidden");
                root.Q<Label>("cartHeadingTotal").text = "Total";
                foreach (string id in new[] { "cartPurchases", "cartCredits", "cartTotal", "cartBalance" })
                    root.Q<Label>(id).text = "—";
                cartPreview.Add(new Label("Pricing cart…") { name = "cartPricingPending", tabIndex = -1 });
                return;
            }
            PublishCartQuote(p, car, lines, key, request, refreshedQuote);
        }

        sealed class CartPricingRequest
        {
            internal readonly CartQueryInput Input;
            internal readonly int IssuedFrame;

            internal CartPricingRequest(CartQueryInput input, int issuedFrame)
            { Input = input; IssuedFrame = issuedFrame; }
        }

        void PublishCartQuote(PlayerProfile p, OwnedCar car, IReadOnlyList<PartCartLine> lines, CartRowsSnapshot key,
            CartPricingRequest request, CartDisplayQuote refreshedQuote = null)
        {
            pendingCartPricing = null;
            var quote = refreshedQuote ?? PriceNativeCart(car, request.Input, lines);
            string problem=quote.TotalError ?? quote.RowError;
            int total=quote.Total;
            using(FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.RowAndFooterUi))
            {
            cartPreview.Clear();
            long purchases=0,credits=0;
            for (int index = 0; index < lines.Count; index++) {
                var line = lines[index];
                string id=NativeCartRowKey(line);var d=p.catalog.Find(line.definitionId);int? amount=quote.Prices[index];
                if (amount >= 0) purchases += amount.Value;
                else if (amount.HasValue) credits -= amount.Value;
                var row=new VisualElement{name="cartRow:"+id};row.AddToClassList("cart-row");cartRows.Add(row);
                var top=new VisualElement();top.AddToClassList("cart-row-heading");row.Add(top);var name=new Label(d?.name??line.assetId){enableRichText=false};name.AddToClassList("cart-row-name");top.Add(name);
                var price=new Label(amount.HasValue?(amount.Value<0?"Receive ":"")+CartPaymentAmount(amount.Value):"Unavailable"){name="cartPrice:"+id};price.AddToClassList("cart-row-price");top.Add(price);
                bool buying=line.action==CartAction.NewSet||line.action==CartAction.NewUnits||line.action==CartAction.BuyUsed,fresh=line.action==CartAction.NewSet||line.action==CartAction.NewUnits;
                var stock=line.action==CartAction.BuyUsed?p.inventory.dealer.Find(s=>s.Id==line.assetId):null;bool individual=line.action==CartAction.NewUnits||stock?.unit!=null;
                var summary=new Label(CartLineSummary(line)){name="cartDestination:"+id,enableRichText=false};summary.AddToClassList("cart-row-summary");row.Add(summary);
                int setSize=buying&&d!=null?InventoryUnits.Count(p,car,d):1;
                if(buying){var contents=new Label(individual?line.quantity+(line.quantity==1?" individual unit":" individual units")+" · "+line.role:setSize>1?line.quantity+(line.quantity==1?" complete set":" complete sets")+" · "+setSize+" units per set":line.quantity+(line.quantity==1?" part":" parts"));contents.AddToClassList("cart-row-summary");row.Add(contents);}
                if(line.preparationOwner!=null){var prepared=new Label(line.preparedBlock?"Prepared block installation":"Block companion · "+(line.action==CartAction.Move?"Reuse":"Purchase"));prepared.AddToClassList("cart-row-summary");row.Add(prepared);}
                if(buying&&amount.HasValue){var each=new Label(DisplayUnits.Money(amount.Value/line.quantity)+" each");each.AddToClassList("cart-row-summary");row.Add(each);}
                if(individual&&line.install){var target=new Label(string.Join(" · ",line.positions.Select(pos=>InventoryUnits.PositionLabel(p,car,line.definitionId,pos)))+" · "+(line.quantity-line.positions.Count)+" in storage"){name="cartTargets:"+id,enableRichText=false};target.AddToClassList("cart-row-summary");row.Add(target);}
                else if(buying&&line.install&&line.quantity>1){var extras=new Label((line.quantity-1)+(setSize>1?" sets":" parts")+" in storage");extras.AddToClassList("cart-row-summary");row.Add(extras);}
                var controls=new VisualElement();controls.AddToClassList("cart-row-controls");row.Add(controls);
                if(buying){controls.Add(new Label(individual?"Units":setSize>1?"Sets":"Quantity"));var number=new FloatField{name="cartQuantity:"+id,isDelayed=true,formatString="0"};number.AddToClassList("setting-number");number.SetValueWithoutNotify(line.quantity);number.SetEnabled(fresh);controls.Add(number);
                    number.RegisterValueChangedCallback(e=>{float value=e.newValue;if(float.IsNaN(value)||float.IsInfinity(value)||value!=Mathf.Floor(value)||value<1||value>99){number.SetValueWithoutNotify(line.quantity);cartError.text="Enter a whole quantity from 1 to 99.";return;}
                        if(!game.EditNativeCartPurchase(line,key,car.instanceId,individual,line.role,(int)value,line.install,line.positions)){number.SetValueWithoutNotify(line.quantity);cartError.text=game.NativeNotice;return;}partsStateKey=null;cartPageKey=null;});
                    CartButton(controls,"cartEdit:"+id,"Edit",()=>EditCartPurchase(line)).Insert(1,new FilledMenuIcon("Pencil"));}
                CartButton(controls,"cartRemove:"+id,"Remove",()=>{game.RemoveNativeCartLine(line);partsStateKey=null;cartPageKey=null;});
            }
            var note=root.Q<Label>("cartDelivery");note.AddToClassList("hidden");
            if (quote.DeliveryFee > 0 && quote.DeliveryFee <= int.MaxValue)
            {
                note.text="Express delivery included · "+DisplayUnits.Money((int)quote.DeliveryFee)+" (5–10% on missing stock)";
                note.RemoveFromClassList("hidden");
            }
            if(game.CartCount>0)cartReceipt=null;
            cartEmpty.text=cartReceipt??"Your cart is empty. Browse the shop to buy parts, or open inventory to fit, move or sell your spares.";
            cartEmpty.EnableInClassList("hidden",game.CartCount>0);root.Q("cartBrowseActions").EnableInClassList("hidden",game.CartCount>0);cartClear.SetEnabled(game.CartCount>0);
            root.Q<Label>("cartPurchases").text=DisplayUnits.Money(purchases);root.Q<Label>("cartCredits").text=DisplayUnits.Money(credits);
            root.Q<Label>("cartHeadingTotal").text=problem==null?CartPaymentTitle(total):"Total";
            root.Q<Label>("cartTotal").text=problem==null?CartPaymentAmount(total):"Unavailable";root.Q<Label>("cartBalance").text=problem==null?DisplayUnits.Money((long)p.cash-total):"—";
            var reservation=p.inventory.cart;if(reservation!=null&&reservation.carId==car?.instanceId){var status=new Label(CartReservations.Active(p)?(reservation.expiresRun==p.vehicleStock.completedRuns?"Stock reserved · until next race completes":"Stock reserved · "+(reservation.expiresRun-p.vehicleStock.completedRuns)+" races remaining"):"Reservation expired · review stock"){name="cartReservationStatus"};status.AddToClassList("cart-row-summary");cartRows.Insert(0,status);}
            cartError.text=problem??(total>p.cash?"Insufficient cash.":"");cartCheckout.SetEnabled(problem==null&&game.CartCount>0&&total<=p.cash);
            cartWarnings.SetEnabled(false);
            }
            using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewUi))
            {
                ShowCartWarningsPending(car==null?"No selected car":"Calculating cart preview…", car != null);
                if (car!=null)
                {
                    cartPreview.Add(new Label(cartWarningUnavailable) { name="cartPreviewPending", tabIndex = -1 });
                    pendingCartInspection=new CartInspectionRequest(request.Input,quote,Time.frameCount);
                }
                else cartPreviewScrollRestore.Clear();
            }
            ExcludeTabTraversal(cartRows);
            cartRowScrollRestore.Arm(cartScroll);
        }

        void ShowCartWarningsPending(string message, bool waiting = true)
        {
            cartCurrentWarnings = Array.Empty<SetupWarning>();
            cartPlannedWarnings = null;
            cartWarningUnavailable = message;
            cartWarnings.SetEnabled(false);
            SetWarningButton(cartWarnings, cartCurrentWarnings);
            cartWarnings.tooltip = message;
            if (waiting) cartWarnings.Q<Label>().text = "Warnings · …";
        }

        CartDisplayQuote PriceNativeCart(OwnedCar car, CartQueryInput input, IReadOnlyList<PartCartLine> lines)
        {
            CartQueryTotalResult total;
            using(FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.Total))
                total=lines.Count==0?null:game.QueryCartTotal(car.instanceId,input,useSparseTotalLedger:true);
            using(FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.FeeAndRowPrices))
            {
                CartQueryFeeResult fallbackFee=null;
                int?[] fallbackPurchasePrices=null;
                long deliveryFee=0;
                if(total?.Success==true)
                {
                    foreach(var purchase in total.PurchaseRows)deliveryFee+=purchase.Fee;
                }
                else if(lines.Count!=0)
                {
                    fallbackFee=game.QueryCartFeeForDisplay(car.instanceId,input,out fallbackPurchasePrices);
                    if(fallbackFee?.Success==true)deliveryFee=fallbackFee.DeliveryFee;
                }
                var prices=game.NativeCartRowPrices(lines,total,fallbackFee,fallbackPurchasePrices,out var rowError);
                string totalError=total?.InvalidColdStockIndex==true?PartsMarket.InvalidNewStockMessage:total?.ErrorMessage;
                return new CartDisplayQuote(total?.Success!=false,total?.Total??0,totalError,rowError,deliveryFee,prices);
            }
        }

        sealed class CartDisplayQuote
        {
            internal readonly bool PreviewPlan;
            internal readonly int Total;
            internal readonly string TotalError,RowError;
            internal readonly long DeliveryFee;
            internal readonly int?[] Prices;

            internal CartDisplayQuote(bool previewPlan,int total,string totalError,string rowError,long deliveryFee,int?[] prices)
            {
                PreviewPlan=previewPlan;
                Total=total;
                TotalError=totalError;
                RowError=rowError;
                DeliveryFee=deliveryFee;
                Prices=prices;
            }

            internal bool Matches(CartDisplayQuote other) => PreviewPlan==other.PreviewPlan&&Total==other.Total&&
                TotalError==other.TotalError&&RowError==other.RowError&&DeliveryFee==other.DeliveryFee&&
                Prices.SequenceEqual(other.Prices);
        }

        sealed class CartInspectionRequest
        {
            internal readonly CartQueryInput Input;
            internal readonly CartDisplayQuote Quote;
            internal int LastAdvancedFrame;
            internal int RejectedPreparations;
            internal bool QuoteChecked;
            internal CartQueryOutputRequest Output;
            internal OrderedCartQueryProjection.PreparedCartPhysicalWork Preparation;
            internal Task<CartQueryPhysicalResult> Worker;
            internal CartQueryPhysicalResult Result;
            internal CartInspectionContent Content;

            internal CartInspectionRequest(CartQueryInput input, CartDisplayQuote quote, int issuedFrame)
            {
                Input=input;
                Quote=quote;
                LastAdvancedFrame=issuedFrame;
            }

            internal CartQueryInput PhysicalInput => Quote.PreviewPlan ? Input : EmptyCartInspectionInput;
        }

        sealed class CartInspectionContent
        {
            internal readonly List<VisualElement> Elements = new List<VisualElement>(4);
            internal readonly List<RacingSurface> Surfaces = new List<RacingSurface>();
            internal readonly CultureInfo Culture = CultureInfo.CurrentCulture;
            internal readonly CultureInfo UiCulture = CultureInfo.CurrentUICulture;
            internal SetupWarning[] CurrentWarnings, PlannedWarnings;
            internal string WarningUnavailable;
            internal (int Count,string Tooltip) WarningSummary;
            internal Dictionary<string, bool> StatGroups;
            internal bool Published;
        }

        void CancelPendingCartInspection()
        {
            if (cartPageOpen && cartPreview.childCount > 0)
            {
                cartPreviewScrollRestore.Capture(cartPreviewScroll);
            }
            InvalidatePendingCartInspection();
            ReleaseObsoleteCartWorker();
        }

        void InvalidatePendingCartInspection()
        {
            if(pendingCartInspection==null&&pendingCartPricing==null)return;
            pendingCartPricing=null;
            pendingCartInspection=null;
            cartPageKey=null;
        }

        void ReleaseObsoleteCartWorker()
        {
            if (cartInspectionWorker?.IsCompleted != true ||
                ReferenceEquals(cartInspectionWorker, pendingCartInspection?.Worker)) return;
            // An abandoned calculation owns only detached values. Read an unexpected
            // task exception without blocking and free the lane for the current view.
            _ = cartInspectionWorker.Exception;
            cartInspectionWorker = null;
        }

        sealed class CartScrollRestore
        {
            float? savedOffset;
            float offsetAtPublication;
            int publicationFrame = -1;

            internal void Capture(ScrollView scroll)
            {
                float offset = scroll.scrollOffset.y;
                if (!savedOffset.HasValue && offset > 0f) savedOffset = offset;
                publicationFrame = -1;
            }

            internal void Clear()
            {
                savedOffset = null;
                publicationFrame = -1;
            }

            internal void Arm(ScrollView scroll)
            {
                offsetAtPublication = scroll.scrollOffset.y;
                publicationFrame = Time.frameCount;
            }

            internal void TryRestore(ScrollView scroll, VisualElement content)
            {
                if (!savedOffset.HasValue) return;
                if (content.childCount == 0)
                {
                    Clear();
                    return;
                }
                if (publicationFrame < 0) Arm(scroll);
                // A new scroller range is available only after the published layout runs.
                if (Time.frameCount == publicationFrame || !(content[0].layout.height > 0f) ||
                    !(scroll.contentViewport.layout.height > 0f)) return;

                float maximum = scroll.verticalScroller.highValue;
                if (float.IsNaN(maximum) || float.IsInfinity(maximum)) return;
                maximum = Mathf.Max(0f, maximum);
                float liveOffset = scroll.scrollOffset.y;
                float target = Mathf.Clamp(savedOffset.Value, 0f, maximum);
                // A scroll made after publication takes precedence over the saved position.
                if (Mathf.Approximately(liveOffset, Mathf.Clamp(offsetAtPublication, 0f, maximum)) &&
                    !Mathf.Approximately(liveOffset, target))
                    scroll.scrollOffset = new Vector2(0f, target);
                Clear();
            }
        }

        // Called only after the complete cart and owner fence was compared in
        // this frame. Retain no profile, catalog reader or mutable cart row.
        void PublishPendingCartInspection(OwnedCar car, UnitPreferences units)
        {
            ReleaseObsoleteCartWorker();
            var request = pendingCartInspection;
            if (request == null || request.LastAdvancedFrame == Time.frameCount || ModalOpen) return;
            request.LastAdvancedFrame = Time.frameCount;

            if (!request.QuoteChecked)
            {
                if (!RefreshPendingCartQuote(car, request)) return;
                request.QuoteChecked = true;
                if (string.IsNullOrEmpty(car.engineAssemblyId))
                {
                    FinishCartInspection(car, request, units, null, null);
                }
                return;
            }

            if (request.Worker == null)
            {
                if (cartInspectionWorker != null) return;
                request.Output ??= CartPhysicalOutput(car.instanceId, request.Quote.PreviewPlan);
                if (!CultureInfo.CurrentCulture.IsReadOnly || !CultureInfo.CurrentUICulture.IsReadOnly)
                {
                    if (RefreshPendingCartQuote(car, request)) FinishCartInspectionOnOwner(car, request, units);
                    return;
                }
                using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PhysicalQuery))
                {
                    request.Preparation = game.PrepareCartPhysicalPresentation(car.instanceId,
                        request.PhysicalInput, request.Output, cartInspectionMemo);
                    request.Worker = cartInspectionWorker = request.Preparation.StartCalculation();
                    _ = request.Worker.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                CartInspectionWorkerLaunchCount++;
#endif
                return;
            }

            if (!request.Worker.IsCompleted) return;
            if (request.Worker.Status == TaskStatus.RanToCompletion && request.Result == null)
            {
                request.Result = request.Worker.GetAwaiter().GetResult();
                if (request.Result.Success || !request.Quote.PreviewPlan)
                {
                    // Build expensive controls off-tree. The next frame still checks
                    // the live quote and fitted values before attaching anything.
                    request.Content = BuildCartInspectionContent(car, request, units,
                        request.Quote.PreviewPlan ? request.Result : null, request.Result);
                    return;
                }
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (CartInspectionPublicationHeld) return;
#endif
            if (!RefreshPendingCartQuote(car, request)) return;

            bool proofMatches;
            using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PhysicalQuery))
            {
                var fresh = game.PrepareCartPhysicalPresentation(car.instanceId, request.PhysicalInput,
                    request.Output, cartInspectionMemo);
                proofMatches = request.Preparation.MatchesPreparation(fresh);
            }
            var completed = request.Worker;
            cartInspectionWorker = null;
            request.Worker = null;
            if (!proofMatches)
            {
                _ = completed.Exception;
                request.Preparation = null;
                request.Content = null;
                request.Result = null;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                CartInspectionStaleRejectCount++;
#endif
                // An unstable or unprovable source must not keep the preview pending.
                // This refresh already validated the quote on the owner thread.
                if (++request.RejectedPreparations == 2) FinishCartInspectionOnOwner(car, request, units);
                return;
            }
            if (completed.Status != TaskStatus.RanToCompletion)
            {
                _ = completed.Exception;
                FinishCartInspectionOnOwner(car, request, units);
                return;
            }

            var result = request.Result;
            request.Preparation.PublishMemo();
            var plan = request.Quote.PreviewPlan ? result : null;
            var actual = plan == null || plan.Success ? result : QueryCurrentCartInspection(car.instanceId);
            FinishCartInspection(car, request, units, plan, actual);
        }

        bool RefreshPendingCartQuote(OwnedCar car, CartInspectionRequest request)
        {
            if (request.Input.Count == 0) return true;
            // Sale validation and stock alias reads extend beyond the physical proof.
            var currentQuote = PriceNativeCart(car, request.Input, game.CartLines);
            if (request.Quote.Matches(currentQuote)) return true;
            cartPageKey = null;
            RefreshNativeCart("Parts", currentQuote);
            return false;
        }

        static CartQueryOutputRequest CartPhysicalOutput(string carId, bool comparison)
            => comparison ? new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true,
                includeHealthyCurrent: true,
                stats: new InspectionStatRequest(InspectionStatViews.PartSummary | InspectionStatViews.PartSpecific | InspectionStatViews.PartEffects),
                inferStatCategories: true, reuseCurrentForEmptyPlan: true, presentationOnly: true)
                : new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, presentationOnly: true);

        CartQueryPhysicalResult QueryCurrentCartInspection(string carId)
        {
            using var timing = FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PhysicalQuery);
            return game.QueryCartPhysical(carId, EmptyCartInspectionInput,
                CartPhysicalOutput(carId, comparison: false), cartInspectionMemo);
        }

        void FinishCartInspectionOnOwner(OwnedCar car, CartInspectionRequest request, UnitPreferences units)
        {
            CartQueryPhysicalResult plan = null;
            if (request.Quote.PreviewPlan)
                using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PhysicalQuery))
                    plan = game.QueryCartPhysical(car.instanceId, request.Input, request.Output, cartInspectionMemo);
            var actual = plan?.Success == true ? plan : QueryCurrentCartInspection(car.instanceId);
            FinishCartInspection(car, request, units, plan, actual);
        }

        void FinishCartInspection(OwnedCar car, CartInspectionRequest request, UnitPreferences units,
            CartQueryPhysicalResult plan, CartQueryPhysicalResult actual)
        {
            var content = request.Content;
            if (content == null || !ReferenceEquals(content.Culture, CultureInfo.CurrentCulture) ||
                !ReferenceEquals(content.UiCulture, CultureInfo.CurrentUICulture))
                content = BuildCartInspectionContent(car, request, units, plan, actual);
            pendingCartInspection = null;
            using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewUi))
            using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewReveal))
            {
                CartPreviewBuildCount++;
                using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewAttach))
                    cartPreview.Clear();
                using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewWarnings))
                {
                    cartWarnings.SetEnabled(true);
                    cartCurrentWarnings = content.CurrentWarnings;
                    cartPlannedWarnings = content.PlannedWarnings;
                    cartWarningUnavailable = content.WarningUnavailable;
                    SetWarningButton(cartWarnings, cartPlannedWarnings ?? cartCurrentWarnings);
                    if (!string.IsNullOrEmpty(car.engineAssemblyId))
                    {
                        cartWarnings.Q<Label>().text = "Warnings · " + content.WarningSummary.Count;
                        cartWarnings.tooltip = content.WarningSummary.Tooltip;
                    }
                }
                if (content.StatGroups != null) cartStatGroups[car.instanceId] = content.StatGroups;
                content.Published = true;
                using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewSurfaces))
                {
                    RegisterStagedPartSurfaces(content.Surfaces);
                    cartPageSurfaces.AddRange(content.Surfaces);
                }
                using (FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewAttach))
                    foreach (var element in content.Elements) cartPreview.Add(element);
                content.Surfaces.Clear();
                content.Elements.Clear();
            }
            cartPreviewScrollRestore.Arm(cartPreviewScroll);
        }

        CartInspectionContent BuildCartInspectionContent(OwnedCar car, CartInspectionRequest request, UnitPreferences units,
            CartQueryPhysicalResult plan, CartQueryPhysicalResult actual)
        {
            using var timing = FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewUi);
            using var buildTiming=FramePacingProbe.MeasureCartPhase(FramePacingProbe.CartPhase.PreviewBuild);
            var content = new CartInspectionContent();
            string carId = car.instanceId;
            if (string.IsNullOrEmpty(car.engineAssemblyId))
            {
                content.CurrentWarnings = CurrentOwnedWarnings(car);
                content.PlannedWarnings = request.Input.Count == 0 ? content.CurrentWarnings : null;
                content.WarningUnavailable = request.Input.Count == 0 ? null : "Planned inspection unavailable · " +
                    (request.Quote.TotalError ?? "Check the installation plan.");
                content.Elements.Add(new Label("Engine preview unavailable.") { tabIndex = -1 });
                return content;
            }
            var current = actual.Current?.SingleOrDefault()?.Inspection;
            var proposed = plan?.Proposed?.SingleOrDefault()?.Inspection;
            content.CurrentWarnings = CartWarnings(current) ?? Array.Empty<SetupWarning>();
            content.PlannedWarnings = CartWarnings(proposed);
            content.WarningSummary=NativeWarningOverview.Summarize(content.CurrentWarnings,content.PlannedWarnings);
            var problem = request.Quote.TotalError ?? plan?.ErrorMessage ?? actual.ErrorMessage;
            content.WarningUnavailable = proposed == null ? "Planned inspection unavailable · " + (problem ?? "Check the installation plan.") : null;
            if (current == null || proposed == null)
            {
                content.Elements.Add(new Label(problem ?? (current == null ? "Engine preview unavailable." : "Preview unavailable.")) { enableRichText = false, tabIndex = -1 });
                return content;
            }

            var healthy = plan.HealthyCurrent?.SingleOrDefault()?.Inspection;
            var dyno = new List<NativeDynoSeries> {
                new NativeDynoSeries("Current", "Current", current, NativeDynoStyle.Primary),
                new NativeDynoSeries("Plan", "Planned", proposed, NativeDynoStyle.Alternative)
            };
            if (healthy != null) dyno.Add(new NativeDynoSeries("NoWear", "No wear", healthy, NativeDynoStyle.Reference));
            content.Elements.Add(new NativeDynoPanel(dyno, units.torque, "cartDyno"));
            var sections = plan.Stats.Single().Sections;
            if (!cartStatGroups.TryGetValue(carId, out var collapsed))
                collapsed = new Dictionary<string, bool>();
            content.StatGroups = collapsed;
            void Info(InspectionStatRow row) => OpenDialog(row.Label, row.Information, new[] { new DialogAction("Close", CloseDialog) });
            void Decorate(VisualElement owner, RacingSurface.Kind kind)
            {
                if (content.Published) CartSurface(owner, kind);
                else content.Surfaces.Add(CreateStagedPartSurface(owner, kind));
            }
            var quick = new NativeStatsPanel(sections.Single(section => section.View == InspectionStatViews.PartSummary),
                true, units, new Dictionary<string, bool>(), Info, Decorate) { name = "cartQuickStats" };
            quick.AddToClassList("part-quick-stats");
            quick.Q<Button>("statsDifferencesOnly").name = "cartQuickDifferences";
            var details = new NativeStatsPanel(sections.Single(section => section.View == InspectionStatViews.PartEffects),
                true, units, collapsed, Info, Decorate, cartStatDifferences.TryGetValue(carId, out var only) && only) { name = "cartStats" };
            details.AddToClassList("cart-detailed-stats");
            details.Q<Button>("statsDifferencesOnly").name = "cartDifferencesOnly";
            details.GroupOpened = _ => ExcludeTabTraversal(details);
            var partChanges = sections.SingleOrDefault(section => section.View == InspectionStatViews.PartSpecific);
            NativeStatsPanel specific = null;
            if (partChanges != null)
            {
                specific = new NativeStatsPanel(partChanges, true, units, collapsed, Info, Decorate, details.DifferencesOnly) { name = "cartSpecificStats" };
                specific.Q<Button>("statsDifferencesOnly").AddToClassList("hidden");
                content.Elements.Add(specific);
            }
            details.DifferencesOnlyChanged = value =>
            {
                cartStatDifferences[carId] = value;
                if (specific != null && specific.DifferencesOnly != value) specific.SetDifferencesOnly(value);
            };
            content.Elements.Add(quick);
            content.Elements.Add(details);
            foreach (var element in content.Elements) ExcludeTabTraversal(element);
            return content;
        }

        static SetupWarning[] CartWarnings(CartInspectionSnapshot inspection) => inspection?.Warnings?.Select(w =>
            new SetupWarning(w.Title, w.Explanation, w.Suggestion, w.Critical)).ToArray();
    }
}
