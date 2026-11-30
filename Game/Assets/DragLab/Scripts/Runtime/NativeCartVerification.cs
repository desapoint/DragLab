using System;
using System.Collections;
using System.IO;
using System.Linq;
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
        IEnumerator CartClick(WindowsKeyboardProbe input,string id)
        {shell.Root.Q<ScrollView>("cartScroll").ScrollTo(shell.Root.Q(id));yield return new WaitForSecondsRealtime(.15f);yield return Click(input,id);}
        IEnumerator CartStatClick(WindowsKeyboardProbe input,string id)
        {var target=shell.Root.Q<NativeStatsPanel>("cartStats").Q(id);shell.Root.Q<ScrollView>("cartPreviewScroll").ScrollTo(target);yield return new WaitForSecondsRealtime(.15f);yield return Click(input,target);}

        IEnumerator NativeCartPendingScrollChecks(WindowsKeyboardProbe input, PlayerProfile owner)
        {
            var preview = shell.Root.Q<ScrollView>("cartPreviewScroll");
            float position = Mathf.Min(150, preview.verticalScroller.highValue / 2);
            Check(position >= 25, "Cart scroll fixture has enough laid-out content to test restoration");
            int cash = owner.cash;
            string balance = shell.Root.Q<Label>("cartBalance").text;
            var endOfFrame = new WaitForEndOfFrame();
            bool previousPublicationHold = shell.CartInspectionPublicationHeld;
            bool Restored() => Mathf.Abs(preview.scrollOffset.y - position) < 1;
            bool BeginPendingRefresh()
            {
                preview.scrollOffset = new Vector2(0, position);
                if (!Restored()) return false;
                shell.CartInspectionPublicationHeld = true;
                owner.cash = cash + 1;
                shell.Refresh();
                return shell.Root.Q("cartPricingPending") != null || shell.Root.Q("cartPreviewPending") != null;
            }
            try
            {
                var rows = shell.Root.Q<ScrollView>("cartScroll");
                float rowPosition = Mathf.Min(100, rows.verticalScroller.highValue / 2);
                Check(rowPosition >= 10, "Cart fixture has enough rows to check its pricing-phase scroll");
                rows.scrollOffset = new Vector2(0, rowPosition);
                owner.cash = cash + 1;
                shell.Refresh();
                Check(shell.Root.Q("cartPricingPending") != null && !shell.Root.Q<Button>("cartCheckout").enabledInHierarchy,
                    "Cart enters neutral pricing from a scrolled row list");
                game.QueueNativeNavigation("Settings");
                yield return WaitPurchaseState(() => game.ScreenName == "Settings", "Settings interrupts deferred Cart pricing");
                owner.cash = cash;
                yield return Click(input, "cancelSettings");
                yield return WaitPurchaseState(() => game.ScreenName == "Parts" && shell.Root.Q("cartDyno") != null &&
                    Mathf.Abs(rows.scrollOffset.y - rowPosition) < 1,
                    "Cart restores left row scroll after returning from interrupted pricing");
                rows.scrollOffset = Vector2.zero;

                bool settingsPending = BeginPendingRefresh();
                yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before Settings navigation");
                game.QueueNativeNavigation("Settings");
                yield return WaitPurchaseState(() => game.ScreenName == "Settings", "Settings opens while a scrolled preview is pending");
                owner.cash = cash;
                yield return Click(input, "cancelSettings");
                shell.CartInspectionPublicationHeld = false;
                yield return WaitPurchaseState(() => game.ScreenName == "Parts" && shell.Root.Q("cartDyno") != null,
                    "Cart rebuilds its scrolled preview after returning from Settings");
                yield return endOfFrame;
                yield return endOfFrame;
                Check(settingsPending && Restored(), "Pending preview resumes at the same scroll position after Settings");

                yield return null;
                bool comparisonPending = BeginPendingRefresh();
                yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before Fixture presentation switch comparison");
                yield return endOfFrame;
                comparisonPending &= shell.Root.Q("cartPreviewPending") != null && preview.scrollOffset.y < position;
                // Switch the route immediately so the open request is cancelled
                // before the next LateUpdate can publish it.
                InterfaceComparison.SetReplacement("Parts", false);
                shell.Refresh();
                yield return endOfFrame;
                bool comparisonHidden = !shell.Visible && shell.CartPageOpen;
                owner.cash = cash;
                shell.CartInspectionPublicationHeld = false;
                yield return TogglePresentationForChecks();
                yield return WaitPurchaseState(() => shell.Visible && shell.Root.Q("cartDyno") != null,
                    "Cart rebuilds its scrolled preview after Fixture presentation switch");
                yield return endOfFrame;
                yield return endOfFrame;
                Check(comparisonPending && comparisonHidden && Restored(),
                    "Pending preview resumes at the same scroll position after Fixture presentation switch");

                bool movedPending = BeginPendingRefresh();
                yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before viewport input");
                shell.CartInspectionPublicationHeld = false;
                yield return WaitPurchaseState(() => shell.Root.Q("cartDyno") != null,
                    "Cart publishes a replacement for the viewport input check");
                float newerPosition = position / 3;
                preview.scrollOffset = new Vector2(0, newerPosition);
                yield return endOfFrame;
                yield return endOfFrame;
                Check(movedPending && Mathf.Abs(preview.scrollOffset.y - newerPosition) < 1,
                    "A viewport scroll after preview publication takes precedence over restoration");
                owner.cash = cash;
                yield return WaitPurchaseState(() => shell.Root.Q("cartDyno") != null &&
                    shell.Root.Q<Label>("cartBalance").text == balance,
                    "Cart returns to the original balance after the viewport input check");

                var fitted = owner.parts.Single(part => part.ownerId == owner.SelectedCar.instanceId &&
                    part.slot == nameof(PartCategory.Tires));
                var fittedElements = fitted.condition.tires;
                Check(fittedElements != null && fittedElements.Length == 4,
                    "Fitted-wear fixture has all four live tire conditions");
                if (fittedElements != null && fittedElements.Length == 4)
                {
                    var fittedElement = fittedElements.OrderBy(element => element.health).First();
                    float fittedHealth = fittedElement.health;
                    long fittedRevision = owner.revision;
                    try
                    {
                        bool wearPending = BeginPendingRefresh();
                        yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before fitted-wear change");
                        int workerLaunches = shell.CartInspectionWorkerLaunchCount;
                        fittedElement.health = 0;
                        shell.Refresh();
                        yield return WaitPurchaseState(() => shell.CartInspectionWorkerLaunchCount > workerLaunches &&
                            shell.CartInspectionWorkReady, "Same-revision fitted wear schedules fresh physical work");
                        Check(wearPending && owner.revision == fittedRevision && fittedElement.health < fittedHealth &&
                            shell.Root.Q("cartPreviewPending") != null && shell.CartInspectionPublicationHeld,
                            "In-place fitted wear invalidates pending Cart physical work without changing profile revision");
                        shell.CartInspectionPublicationHeld = false;
                        yield return WaitPurchaseState(() => shell.Root.Q("cartPreviewPending") == null && shell.Root.Q("cartDyno") != null,
                            "Cart publishes physical output for the same-revision fitted wear");
                        var published = shell.Root.Q<NativeDynoPlot>("cartDyno");
                        Check(published.Series.Single(series => series.Id == "Current").CartInspection.LowestTireHealth == 0 &&
                            published.Series.Single(series => series.Id == "Plan").CartInspection.LowestTireHealth == 0,
                            "Published Current and Planned inspection inputs contain the new fitted tire wear");
                    }
                    finally
                    {
                        fittedElement.health = fittedHealth;
                        owner.cash = cash;
                        shell.CartInspectionPublicationHeld = previousPublicationHold;
                        shell.Refresh();
                    }
                    yield return WaitPurchaseState(() => shell.Root.Q("cartPreviewPending") == null && shell.Root.Q("cartDyno") != null,
                        "Cart republishes after fitted wear is restored");
                }

                var fittedHead = owner.componentsPart(PartCategory.HeadIntake);
                var factoryHead = owner.catalog.Find(owner.catalog.Recipe(owner.SelectedCar.vehicleId)[PartCategory.HeadIntake]);
                var spec = owner.catalog.Spec(owner.SelectedCar.vehicleId);
                string originalHead = fittedHead.definitionId;
                long oemRevision = owner.revision;
                string alternateHead = owner.catalog.parts.First(part => part.category == PartCategory.HeadIntake &&
                    part.id != factoryHead.id && owner.catalog.Fits(spec, part)).id;
                fittedHead.definitionId = alternateHead;
                float factoryMass = factoryHead.massKg;
                try
                {
                    bool oemPending = BeginPendingRefresh();
                    yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before unfitted OEM reference change");
                    int rejectedBefore = shell.CartInspectionStaleRejectCount;
                    int launchedBefore = shell.CartInspectionWorkerLaunchCount;
                    factoryHead.massKg += 5;
                    shell.CartInspectionPublicationHeld = false;
                    yield return WaitPurchaseState(() => shell.CartInspectionStaleRejectCount > rejectedBefore &&
                        shell.CartInspectionWorkerLaunchCount > launchedBefore && shell.CartInspectionWorkReady,
                        "Changed unfitted OEM reference rejects old physical proof and starts fresh work");
                    Check(oemPending && owner.revision == oemRevision && fittedHead.definitionId == alternateHead,
                        "Unfitted OEM reference proof rejects same-revision Cart work while the fitted aftermarket head stays unchanged");
                    yield return WaitPurchaseState(() => shell.Root.Q("cartPreviewPending") == null && shell.Root.Q("cartDyno") != null,
                        "Cart publishes after refreshing its unfitted OEM reference proof");
                }
                finally
                {
                    fittedHead.definitionId = originalHead;
                    factoryHead.massKg = factoryMass;
                    owner.cash = cash;
                    shell.CartInspectionPublicationHeld = previousPublicationHold;
                    shell.Refresh();
                }
                yield return WaitPurchaseState(() => shell.Root.Q("cartPreviewPending") == null && shell.Root.Q("cartDyno") != null,
                    "Cart republishes after fitted and OEM references are restored");

                bool shorterPending = BeginPendingRefresh();
                yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before shorter-preview invalidation");
                var listing = owner.vehicleStock.listings.First();
                int price = listing.price;
                try
                {
                    listing.price = 0;
                    shell.CartInspectionPublicationHeld = false;
                    yield return WaitPurchaseState(() => shell.Root.Q("cartPreviewPending") == null &&
                        shell.Root.Q<Label>("cartError").text == "Invalid vehicle listing.", "Repriced Cart shows the shorter unavailable preview");
                    yield return endOfFrame;
                    yield return endOfFrame;
                    Check(shorterPending && preview.verticalScroller.highValue < position &&
                        Mathf.Abs(preview.scrollOffset.y - Mathf.Max(0, preview.verticalScroller.highValue)) < 1,
                        "Restoration clamps to the shorter preview's actual scroll range");
                }
                finally { listing.price = price; }
                owner.cash = cash;
                shell.CartInspectionPublicationHeld = false;
                yield return WaitPurchaseState(() => shell.Root.Q("cartDyno") != null, "Cart restores its comparison after repair");
                yield return endOfFrame;
                yield return endOfFrame;
                Check(preview.scrollOffset.y < 1, "A settled shorter preview releases the old scroll position");

                bool epochPending = BeginPendingRefresh();
                yield return WaitPurchaseState(() => shell.CartInspectionWorkReady, "Prepared Cart preview pauses before save-binding change");
                // Re-select the current disposable slot to change the save-owner
                // epoch without replacing its car identity or writing the save.
                ProfileStore.UseSlot(ProfileStore.SelectedSlot);
                owner.cash = cash;
                shell.CartInspectionPublicationHeld = false;
                yield return WaitPurchaseState(() => shell.Root.Q("cartDyno") != null,
                    "Cart rebuilds its preview under the changed save binding");
                yield return endOfFrame;
                yield return endOfFrame;
                Check(epochPending && preview.scrollOffset.y < 1, "A new save binding does not inherit the same car ID's Cart offset");

                preview.scrollOffset = new Vector2(0, position);
                yield return Click(input, "cartBack");
                yield return Click(input, "partsCart");
                yield return WaitPurchaseState(() => shell.CartPageOpen && shell.Root.Q("cartDyno") != null,
                    "Cart opens a fresh preview from Build");
                yield return endOfFrame;
                Check(preview.scrollOffset.y < 1, "A fresh Cart opened from Build starts its preview at the top");

                preview.scrollOffset = new Vector2(0, position);
                yield return Click(input, "navBuild");
                Check(!shell.CartPageOpen, "Build navigation returns to its default page");
                yield return Click(input, "partsCart");
                yield return WaitPurchaseState(() => shell.CartPageOpen && shell.Root.Q("cartDyno") != null,
                    "Cart reopens after explicit Build navigation");
                yield return endOfFrame;
                Check(preview.scrollOffset.y < 1, "Build navigation resets Cart preview scroll for the next visit");

                var engine = shell.Root.Q<NativeStatsPanel>("cartStats").Q("statsBody:Engine");
                Check(engine.ClassListContains("hidden"), "Fresh Build navigation also restores the default stat disclosure");
                // Later row edits exercise retention of an already open group.
                yield return CartStatClick(input, "statsGroup:Engine");
            }
            finally
            {
                shell.CartInspectionPublicationHeld = previousPublicationHold;
                owner.cash = cash;
                preview.scrollOffset = Vector2.zero;
            }
        }

        void CheckCartDeliveryFee(bool requireExpress=false)
        {
            var input=CartQueryInput.Capture(game.CartLines);
            var fee=game.QueryCartFee(game.Profile.SelectedCar.instanceId,input);
            var note=shell.Root.Q<Label>("cartDelivery");
            Check(fee.Success && (!requireExpress || fee.DeliveryFee>0) && (fee.DeliveryFee>0
                ? !note.ClassListContains("hidden") && note.text == "Express delivery included · "+DisplayUnits.Money(fee.DeliveryFee)+" (5–10% on missing stock)"
                : note.ClassListContains("hidden")),"Displayed delivery charge matches the independently queried fee");
        }
        void CheckCartWarningSummary()
        {
            (int Count,string Tooltip) Expected(SetupWarning[] current,SetupWarning[] planned)
            {
                var combined=NativeWarningOverview.Combine(current,planned,planned!=null);
                return (combined.Length,combined.Length==0?"No warnings reported":
                    string.Join(" · ",combined.GroupBy(w=>w.State).Select(g=>g.Count()+" "+g.Key.ToLowerInvariant())));
            }
            var currentCases=new[]{
                new SetupWarning("Oil needs service","Oil condition","Service it"),
                new SetupWarning("Oil needs service","Same title","Service it",true),
                new SetupWarning("Component needs attention","Tires","Check tread"),
                new SetupWarning("Component needs attention","Brakes","Check pads")
            };
            var plannedCases=new[]{
                currentCases[0],currentCases[0],currentCases[2],new SetupWarning("Clutch may slip","Clutch","Check it")
            };
            var none=Array.Empty<SetupWarning>();
            Check(new[]{(none,none),(currentCases,null),(none,plannedCases),(currentCases,none),(currentCases,plannedCases)}
                .All(pair=>NativeWarningOverview.Summarize(pair.Item1,pair.Item2)==Expected(pair.Item1,pair.Item2)),
                "Cart header counts match detailed warning states for duplicates, component keys, and empty comparisons");

            var plot=shell.Root.Q<NativeDynoPlot>("cartDyno");
            SetupWarning[] Warnings(string id)=>plot.Series.Single(series=>series.Id==id).CartInspection.Warnings
                .Select(w=>new SetupWarning(w.Title,w.Explanation,w.Suggestion,w.Critical)).ToArray();
            var expected=Expected(Warnings("Current"),Warnings("Plan"));
            var button=shell.Root.Q<Button>("cartWarnings");
            Check(button.Q<Label>().text=="Warnings · "+expected.Count&&button.tooltip==expected.Tooltip,
                "Published Cart warning count and tooltip match the detailed live comparison");
        }

        IEnumerator NativeCartStatChecks(WindowsKeyboardProbe input)
        {
            CheckCartWarningSummary();
            var panel=shell.Root.Q<NativeStatsPanel>("cartStats");
            var p=game.Profile;var car=p.SelectedCar;
            int oracleFrame=Time.frameCount;
            long oracleStarted=FramePacingProbe.Active?System.Diagnostics.Stopwatch.GetTimestamp():0L;
            var current=NativePartBrowser.Inspect(InspectionBuild.Capture(p,car));
            var proposed=NativePartBrowser.Inspect(InspectionBuild.Capture(p,car,cart:game.CartLines));
            var beforeStats=new NativeStatsSnapshot(current);var afterStats=new NativeStatsSnapshot(proposed);
            var affected=Enum.GetValues(typeof(PartCategory)).Cast<PartCategory>().Where(c=>JsonUtility.ToJson(current.source.components.FirstOrDefault(part=>part.slot==c.ToString()))!=JsonUtility.ToJson(proposed.source.components.FirstOrDefault(part=>part.slot==c.ToString()))).ToArray();
            var expected=NativeStatCatalog.PartEffects(current,proposed,affected);
            Check(expected.All(g=>panel.Q("statsGroup:"+g.Id)!=null)&&expected.Count>0&&shell.Root.Q<NativeStatsPanel>("cartSpecificStats")!=null,"Cart separates actual part changes from category-relevant build effects");
            Check(expected.All(g=>panel.Q("statsBody:"+g.Id).ClassListContains("hidden")),"Category-relevant cart groups start collapsed below the build summary");
            int builds=shell.CartPreviewBuildCount;string before=JsonUtility.ToJson(game.Profile),lines=JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()});byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);float footer=shell.Root.Q("cartFooter").worldBound.yMin;
            if(oracleStarted!=0)
            {
                double oracleMs=(System.Diagnostics.Stopwatch.GetTimestamp()-oracleStarted)*1000.0/System.Diagnostics.Stopwatch.Frequency;
                report.AppendLine(FormattableString.Invariant($"CART_STAT_ORACLE|executingFrame={oracleFrame}|nextProbeFrame={oracleFrame+1}|elapsedMs={oracleMs:F3}"));
            }
            yield return CartStatClick(input,"statsGroup:Engine");var hp=NativeStatCatalog.Engine.Definitions.First(d=>d.Id=="peakHp");
            Check(panel.Q<Label>("statValue:peakHp").text==hp.Value(beforeStats,SharedUnitSettings.Current)+" → "+hp.Value(afterStats,SharedUnitSettings.Current),"Full comparison reads actual Current and Planned values from the shared snapshot");
            Check(panel.Q("stat:peakHp").Q(className:"stat-bar-change")!=null&&panel.Q<Label>("statDelta:peakHp").text.Contains("Better"),"Shared change bars and positive/negative interpretation remain visible");
            yield return CartStatClick(input,"statInfo:peakHp");Check(shell.ModalOpen&&shell.Root.Q<ScrollView>("modalContent").Query<Label>().ToList().Any(l=>l.text==hp.InfoExplanation(beforeStats,afterStats)),"Cart info uses the same concise general/tradeoff explanation without repeated figures");yield return Click(input,"modalClose");
            var specific=shell.Root.Q<NativeStatsPanel>("cartSpecificStats");Check(specific.Q("statsBody:PartChanges").childCount>0&&specific.worldBound.yMin<shell.Root.Q("cartQuickStats").worldBound.yMin,"Actual component changes are expanded above the general build summary");
            yield return CartStatClick(input,"cartDifferencesOnly");Check(panel.DifferencesOnly&&panel.Query<VisualElement>(className:"stat-row").ToList().All(row=>row.ClassListContains("hidden")==!((InspectionStatRow)row.userData).Differs),"Differences only hides unchanged full-list values using the common comparison rules");
            Check(shell.Root.Q<NativeStatsPanel>("cartQuickStats").Q("stat:tuningWeight")!=null&&!shell.Root.Q<NativeStatsPanel>("cartQuickStats").Q("stat:tuningWeight").ClassListContains("hidden"),"Full-list filtering leaves relevant summary stats visible");
            Check(Math.Abs(footer-shell.Root.Q("cartFooter").worldBound.yMin)<1&&shell.Root.Q("cartPreviewScroll").worldBound.yMax<=shell.Root.Q("cartFooter").worldBound.yMin,"Expanded groups scroll without moving or obscuring totals and checkout");yield return CartStatClick(input,"statsGroup:Engine");yield return CartStatClick(input,"statsGroup:Engine");yield return Capture("cart-full-stats");
            yield return TogglePresentationForChecks();yield return TogglePresentationForChecks();Check(panel==shell.Root.Q<NativeStatsPanel>("cartStats")&&panel.DifferencesOnly&&!panel.Q("statsBody:Engine").ClassListContains("hidden"),"Fixture presentation switch preserves the same full-stat panel and disclosure/filter state");
            Check(builds==shell.CartPreviewBuildCount&&before==JsonUtility.ToJson(game.Profile)&&lines==JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()})&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Full-stat browsing, filtering and info never recapture, edit, heal or save the build/cart");
            yield return CartStatClick(input,"cartDifferencesOnly");shell.Root.Q<ScrollView>("cartPreviewScroll").scrollOffset=Vector2.zero;
        }
        IEnumerator NativeCartChecks(WindowsKeyboardProbe input)
        {
            game.ClearNativeCart();yield return new WaitForSecondsRealtime(.2f);
            var p=game.Profile;var car=p.SelectedCar;string before=JsonUtility.ToJson(p);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);
            var pistons=p.componentsPart(PartCategory.Pistons);string definition=pistons.definitionId,role=InventoryUnits.Roles(p,car,p.catalog.Find(definition))[0];string first=pistons.condition.elements[0].id,second=pistons.condition.elements[1].id;
            var valves=p.componentsPart(PartCategory.Valves);string valveRole=InventoryUnits.Roles(p,car,p.catalog.Find(valves.definitionId)).Last();
            game.StageNativePurchase(definition,null,3,true);game.StageNativePurchase(p.componentsPart(PartCategory.Cooling).definitionId,null,1,false);game.StageNativePurchase(valves.definitionId,valveRole,2,false);
            var spare=p.looseEngineElements.First();game.StageInventory(new PartCartLine{action=CartAction.SellUnit,assetId=spare.element.id,definitionId=spare.definitionId});
            string pendingTotal=null;
            bool neutralPricingFrame=false;
            int firstPricingFrame=-1, firstQuoteFrame=-1;
            bool footerReadyWhilePending=false;
            bool verifyFreshness=!FramePacingProbe.Active;
            bool invalidatedQuoteSeen=false;
            bool invalidatedShelfQuoteSeen=false;
            bool quoteObserved=false;
            var listing=p.vehicleStock.listings.First();
            int listingPrice=listing.price;
            long quoteRevision=p.revision;
            var quoteRows=verifyFreshness?CartRowsSnapshot.Capture(game.CartLines):null;
            var stockRows=p.inventory.market.parts;
            var unrelatedStock=verifyFreshness?stockRows.Last(row=>row.definitions.All(id=>game.CartLines.All(line=>line.definitionId!=id))):null;
            string originalAlias=unrelatedStock?.definitions[0];
            string duplicateAlias=verifyFreshness?stockRows.First(row=>!ReferenceEquals(row,unrelatedStock)).definitions[0]:null;
            bool QuoteUnavailableWith(string error) => shell.Root.Q<Label>("cartError").text==error&&
                shell.Root.Q<Label>("cartTotal").text=="Unavailable"&&
                !shell.Root.Q<Button>("cartCheckout").enabledInHierarchy&&shell.Root.Q("cartDyno")==null;
            string QuoteState() => "frame="+Time.frameCount+", error="+shell.Root.Q<Label>("cartError").text+
                ", total="+shell.Root.Q<Label>("cartTotal").text+", enabled="+shell.Root.Q<Button>("cartCheckout").enabledInHierarchy+
                ", pricing="+(shell.Root.Q("cartPricingPending")!=null)+", dyno="+(shell.Root.Q("cartDyno")!=null);
            IEnumerator ObserveFirstCartFrame()
            {
                var endOfFrame=new WaitForEndOfFrame();
                for (;;)
                {
                    yield return endOfFrame;
                    if(shell.Root.Q("cartPricingPending")!=null && firstPricingFrame<0)
                    {
                        firstPricingFrame=Time.frameCount;
                        neutralPricingFrame=shell.CartPageOpen&&shell.Root.Q<Label>("cartTotal").text=="—"&&
                            !shell.Root.Q<Button>("cartCheckout").enabledInHierarchy&&
                            !shell.Root.Q<Button>("cartWarnings").enabledInHierarchy&&shell.Root.Q("cartDyno")==null;
                    }
                    if(shell.Root.Q("cartPreviewPending")==null)continue;
                    firstQuoteFrame=Time.frameCount;
                    pendingTotal=shell.Root.Q<Label>("cartTotal").text;
                    footerReadyWhilePending=shell.CartPageOpen&&shell.Root.Q<Button>("cartCheckout").enabledInHierarchy&&
                        !shell.Root.Q<Button>("cartWarnings").enabledInHierarchy&&shell.Root.Q("cartDyno")==null;
                    if(verifyFreshness)
                    {
                        listing.price=0;
                        yield return endOfFrame;
                        invalidatedQuoteSeen=QuoteUnavailableWith("Invalid vehicle listing.");
                        listing.price=listingPrice;
                        yield return endOfFrame;
                        bool repairedQuoteIsPending=shell.Root.Q("cartPreviewPending")!=null&&
                            shell.Root.Q<Label>("cartTotal").text==pendingTotal&&shell.Root.Q<Button>("cartCheckout").enabledInHierarchy;
                        p.inventory.market.index=null;
                        unrelatedStock.definitions[0]=duplicateAlias;
                        yield return endOfFrame;
                        report.AppendLine("CART_COLD_STOCK_CHANGED, repairedPending="+repairedQuoteIsPending+", "+QuoteState());
                        bool unavailableImmediately=QuoteUnavailableWith("Invalid new-parts stock.");
                        bool neutralBeforeQuote=shell.Root.Q("cartPricingPending")!=null&&
                            shell.Root.Q<Label>("cartTotal").text=="—"&&!shell.Root.Q<Button>("cartCheckout").enabledInHierarchy&&
                            shell.Root.Q("cartDyno")==null;
                        yield return endOfFrame;
                        report.AppendLine("CART_COLD_STOCK_REPRICED, "+QuoteState());
                        invalidatedShelfQuoteSeen=repairedQuoteIsPending&&(unavailableImmediately||neutralBeforeQuote)&&
                            QuoteUnavailableWith("Invalid new-parts stock.");
                        unrelatedStock.definitions[0]=originalAlias;
                    }
                    quoteObserved=true;
                    yield break;
                }
            }
            var firstCartFrame=StartCoroutine(ObserveFirstCartFrame());
            yield return Click(input,"partsCart");
            yield return WaitPurchaseState(()=>quoteObserved,"The first cart footer and pending preview were observed in the player");
            StopCoroutine(firstCartFrame);
            listing.price=listingPrice;
            if(verifyFreshness)unrelatedStock.definitions[0]=originalAlias;
            yield return WaitPurchaseState(()=>shell.Root.Q("cartPricingPending")==null&&shell.Root.Q("cartPreviewPending")==null,"The cart finishes publishing its preview");
            Check(neutralPricingFrame&&firstQuoteFrame==firstPricingFrame+1,
                "Cart opens immediately and enables price-dependent actions after the next-frame exact quote");
            Check(footerReadyWhilePending&&pendingTotal==shell.Root.Q<Label>("cartTotal").text,
                "Cart publishes usable exact totals while its preview is pending, then retains that price when comparisons arrive");
            if(verifyFreshness)
            {
                bool repaired=ReferenceEquals(game.Profile,p)&&p.revision==quoteRevision&&
                    quoteRows.MatchesRows(game.CartLines)&&
                    shell.Root.Q<Button>("cartCheckout").enabledInHierarchy&&shell.Root.Q("cartDyno")!=null;
                Check(invalidatedQuoteSeen&&repaired,"A same-revision listing error clears the pending sale quote and preview, and repair refreshes both");
                Check(invalidatedShelfQuoteSeen&&repaired,"A same-revision duplicate on an unrelated shelf clears the pending sale quote and preview, and repair refreshes both");
            }
            Check(shell.CartPageOpen&&!shell.ModalOpen&&shell.Root.Q("partsPage").ClassListContains("hidden"),"Cart replaces Build content as a full page with persistent navigation");
            Check(shell.Root.Q("cartBack").ClassListContains("car-back-button")&&shell.Root.Q("cartBack").worldBound.width==40&&shell.Root.Q("cartBack").worldBound.height==34,"Cart uses the original compact shared Back control");
            Check(shell.Root.Q("cartRows").Query(className:"cart-row").ToList().Count==4&&shell.Root.Q<NativeDynoPlot>("cartDyno")!=null&&shell.Root.Q<NativeStatsPanel>("cartQuickStats")!=null,"All existing rows and cumulative dyno/four-stat preview are retained on the cart page / rows "+shell.Root.Q("cartRows").childCount+" / "+shell.Root.Q<Label>("cartError").text+" / "+game.NativeNotice);
            Check(shell.Root.Q<Label>("cartGuidance").text.Contains("confirm checkout")&&game.CartLines.Where(l=>l.install).All(l=>shell.Root.Q<Label>("cartDestination:"+NativeMenuShell.NativeCartRowKey(l)).text.Contains(VehicleCollection.DisplayName(p.catalog,car))),"Cart explains the confirmation boundary and names the actual installation car");
            Check(shell.Root.Q("cartRows").Query<Label>().ToList().Any(l=>l.text=="3 complete sets · "+InventoryUnits.Count(p,car,p.catalog.Find(definition))+" units per set"),"Cart distinguishes ordered set quantity from the number of physical members in each set");
            CheckCartDeliveryFee();
            yield return NativeCartStatChecks(input);
            int expected=game.NativeCartTotal();Check(shell.Root.Q<Label>("cartTotal").text==DisplayUnits.Money(expected)&&shell.Root.Q<Label>("cartBalance").text==DisplayUnits.Money((long)p.cash-expected)&&shell.Root.Q<Label>("cartCredits").text==DisplayUnits.Money(game.NativeSalePrice(spare.element.id,true)),"Purchases, sale credits, net total and remaining cash use actual shared pricing");
            int captures=shell.CartPreviewBuildCount,models=shell.PartBrowserBuildCount,workers=shell.CartInspectionWorkerLaunchCount;yield return new WaitForSecondsRealtime(.5f);Check(shell.CartPreviewBuildCount==captures&&shell.PartBrowserBuildCount==models&&shell.CartInspectionWorkerLaunchCount==workers,"Idle cart does not recalculate previews, launch workers or evaluate hidden shop offers");yield return Capture("cart-page");
            yield return TogglePresentationForChecks();yield return TogglePresentationForChecks();Check(shell.CartPageOpen&&game.CartLines.Count==4,"Fixture presentation switch preserves the complete cart page and the same transaction plan");
            string settingsCart=JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()});yield return Click(input,"settingsButton");yield return Click(input,"tabSound");shell.Root.Q<Slider>("masterVolume").value=.63f;yield return Click(input,"navBuild");Check(shell.ModalOpen&&shell.SettingsDirty,"Build navigation from cart Settings still protects unapplied preferences");yield return Click(input,"dialogStay");yield return Click(input,"cancelSettings");Check(shell.CartPageOpen&&game.ScreenName=="Parts"&&settingsCart==JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()}),"Settings cancellation returns to the same cart without changing its plan");
            if (verifyFreshness) yield return NativeCartPendingScrollChecks(input, p);
            var line=game.CartLines.First(l=>l.definitionId==definition&&l.action==CartAction.NewSet);var original=CartRowsSnapshot.Capture(game.CartLines);string signature=JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()});
            yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(line));Check(shell.Root.Q<FloatField>("partQuantity").value==3&&shell.Root.Q<Button>("partPurchaseDestination:Install").ClassListContains("selected"),"Cart Edit initializes the shared replacement dialog from the row, not the last shop draft");
            yield return PartDialogClick(input,"partPurchaseMode:Individual");yield return PartDialogClick(input,"purchasePosition:"+second);yield return PartDialogClick(input,"partQuantityPlus");yield return Capture("cart-edit-pistons");yield return Click(input,"modalClose");
            Check(signature==JsonUtility.ToJson(new PartCart.Lines{entries=game.CartLines.Select(l=>l.Copy()).ToList()})&&before==JsonUtility.ToJson(p),"Cart edit X discards mode, quantity and cylinder changes without applying or adding purchases");
            yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(line));yield return PartDialogClick(input,"partPurchaseMode:Individual");yield return PartDialogClick(input,"purchasePosition:"+second);yield return PartDialogClick(input,"partQuantityPlus");yield return Click(input,"dialogApply");
            Check(game.CartLines.Count==4&&line.action==CartAction.NewUnits&&line.quantity==2&&line.positions.SequenceEqual(new[]{second})&&before==JsonUtility.ToJson(p),"Apply converts the same kit row into exact individual replacements and extras without duplicate charges");
            yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(line));Check(shell.Root.Q<Button>("purchasePosition:"+second).ClassListContains("selected")&&shell.Root.Q<FloatField>("partQuantity").value==2,"Reopened cart editing retains the exact selected position and quantity");yield return Click(input,"dialogCancel");
            Check(!shell.Root.Q<NativeStatsPanel>("cartStats").Q("statsBody:Engine").ClassListContains("hidden"),"A changed cart preview retains expanded full-stat groups");
            int memoHits=shell.CartInspectionMemoHits;
            var number=shell.Root.Q<FloatField>("cartQuantity:"+NativeMenuShell.NativeCartRowKey(line));number.value=4;yield return new WaitForSecondsRealtime(.2f);Check(line.quantity==4&&line.positions.SequenceEqual(new[]{second})&&game.CartLines.Count==4,"Inline quantity replaces its row count and preserves selected replacements");
            Check(shell.CartInspectionMemoHits>=memoHits+2&&shell.Root.Q("cartDyno")!=null,
                "A native Cart row edit reuses both fitted inspections and publishes a fresh comparison in the player's default culture");
            number=shell.Root.Q<FloatField>("cartQuantity:"+NativeMenuShell.NativeCartRowKey(line));number.value=float.NaN;Check(line.quantity==4&&number.value==4,"Non-finite inline quantities are rejected");number.value=2.5f;Check(line.quantity==4&&number.value==4,"Fractional inline quantities are rejected");number.value=100;Check(line.quantity==4&&number.value==4,"Inline quantities respect the 99-unit limit");
            var valveLine=game.CartLines.First(l=>l.definitionId==valves.definitionId);yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(valveLine));yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return PartDialogClick(input,"partPurchaseRole:"+InventoryUnits.Roles(p,car,p.catalog.Find(valves.definitionId))[0]);
            string valveTarget=InventoryUnits.Positions(p,car,valves.definitionId,InventoryUnits.Roles(p,car,p.catalog.Find(valves.definitionId))[0])[0];yield return PartDialogClick(input,"purchasePosition:"+valveTarget);yield return Capture("cart-edit-valves");yield return Click(input,"dialogApply");Check(valveLine.install&&valveLine.positions.SequenceEqual(new[]{valveTarget})&&valveLine.quantity==2,"Other repeated components expose role/cylinder selection and keep uninstalled extras");
            var snapshot=CartRowsSnapshot.Capture(game.CartLines);Check(!game.EditNativeCartPurchase(line,original,car.instanceId,true,role,5,true,new[]{first})&&snapshot.RawEquals(CartRowsSnapshot.Capture(game.CartLines)),"Stale row signatures cannot overwrite subsequent cart edits");Check(!game.EditNativeCartPurchase(line,snapshot,car.instanceId,true,role,5,true,new[]{"missing-position"})&&line.quantity==4,"Stale replacement positions cannot publish a cart edit");
            Check(!game.EditNativeCartPurchase(line,snapshot,"another-car",true,role,5,false,new string[0])&&line.quantity==4,"Edits cannot cross the selected car owner");
            game.StageNativePurchase(definition,null,1,false);yield return new WaitForSecondsRealtime(.2f);var duplicate=game.CartLines.First(l=>l.definitionId==definition&&l.action==CartAction.NewSet);snapshot=CartRowsSnapshot.Capture(game.CartLines);Check(!game.EditNativeCartPurchase(duplicate,snapshot,car.instanceId,true,role,1,false,new string[0])&&snapshot.RawEquals(CartRowsSnapshot.Capture(game.CartLines)),"Converting into another row's offer/role is rejected without merging or losing either row");game.RemoveNativeCartLine(duplicate);yield return new WaitForSecondsRealtime(.2f);
            game.StageNativePurchase(p.componentsPart(PartCategory.Tires).definitionId,null,1,false);yield return new WaitForSecondsRealtime(.2f);var tire=game.CartLines.First(l=>p.catalog.Find(l.definitionId).category==PartCategory.Tires);yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(tire));yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return PartDialogClick(input,"purchasePosition:tire:3");yield return Click(input,"dialogApply");Check(tire.action==CartAction.NewUnits&&tire.positions.SequenceEqual(new[]{"tire:3"}),"Cart editing can convert a tire kit into one exact corner replacement");
            yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(line));yield return PartDialogClick(input,"partPurchaseDestination:Store");yield return Click(input,"dialogApply");Check(!line.install&&line.positions.Count==0&&line.quantity==4,"Store clears only that row's installation targets and preserves its purchased quantity");
            var usedStock=p.inventory.dealer.First(s=>s.unit!=null&&s.DefinitionId==definition);var usedOffer=new NativePartEntry{Source="Used",Definition=p.catalog.Find(definition),AssetId=usedStock.Id,Unit=usedStock.unit};game.StageNativePart(usedOffer,false);yield return new WaitForSecondsRealtime(.2f);var used=game.CartLines.First(l=>l.assetId==usedStock.Id);yield return CartClick(input,"cartEdit:"+NativeMenuShell.NativeCartRowKey(used));Check(!shell.Root.Q<FloatField>("partQuantity").enabledInHierarchy&&shell.Root.Q<Label>("partPurchaseCondition").text.Contains((usedStock.unit.element.health*100).ToString("0.#")),"Used cart editing retains its exact quantity and incoming condition");yield return PartDialogClick(input,"partPurchaseDestination:Install");yield return PartDialogClick(input,"purchasePosition:"+first);yield return Click(input,"dialogApply");Check(used.quantity==1&&used.install&&used.positions.SequenceEqual(new[]{first})&&used.assetId==usedStock.Id&&usedStock.unit.element.health<1,"A used component can change replacement position without converting into new stock or healing wear");game.RemoveNativeCartLine(used);yield return new WaitForSecondsRealtime(.2f);
            yield return Click(input,"cartClear");yield return Click(input,"dialogCancel");Check(game.CartLines.Count==5,"Clear cancellation retains purchases, sales and installation targets");
            Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);Check(shell.Root.Q("cartFooter").worldBound.yMax<shell.Root.worldBound.yMax&&shell.Root.Q("cartColumns").worldBound.yMax<=shell.Root.Q("cartFooter").worldBound.yMin&&shell.Root.Q("cartColumns").worldBound.xMax<=shell.Root.worldBound.xMax,"Compact cart keeps scrolling rows, preview and fixed totals/actions inside the viewport");yield return Capture("cart-compact");
            Screen.SetResolution(1920,1080,false);yield return new WaitForSecondsRealtime(.4f);yield return Capture("cart-1080p");var target=new RenderTexture(3840,2160,24);target.Create();shell.Panel.targetTexture=target;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);Check(shell.Panel.scale==2&&shell.Root.Q("cartFooter").worldBound.yMax<=shell.Root.worldBound.yMax,"Cart uses shared crisp 4K scaling and bounded footer anchors");var previous=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(3840,2160,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,3840,2160),0,0);image.Apply();File.WriteAllBytes(Path.Combine(folder,"cart-4k.png"),image.EncodeToPNG());RenderTexture.active=previous;shell.Panel.targetTexture=null;target.Release();Destroy(target);Destroy(image);Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
            Check(before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"All cart edits/removals/previews remain isolated from actual assets, resources and save files");
            yield return Click(input,"cartCheckout");yield return Click(input,"dialogCancel");Check(shell.CartPageOpen&&!shell.ModalOpen&&game.CartLines.Count==5,"Cancelling checkout returns to the same full cart without losing its plan");
            yield return CartClick(input,"cartRemove:"+NativeMenuShell.NativeCartRowKey(tire));Check(!game.CartLines.Contains(tire),"Remove affects only the targeted row");yield return Click(input,"cartClear");yield return Click(input,"dialogClear");Check(shell.CartPageOpen&&game.CartCount==0&&!shell.Root.Q<Button>("cartCheckout").enabledInHierarchy,"Confirmed Clear leaves an honest empty cart and disabled checkout");
            shell.Root.Q<NativeStatsPanel>("cartStats").SetDifferencesOnly(true);Check(!shell.Root.Q<NativeStatsPanel>("cartStats").Q("statsNoDifferences").ClassListContains("hidden"),"An empty cart compares Current to itself and shows no differing stats honestly");
            yield return Click(input,"cartBack");Check(!shell.CartPageOpen&&!shell.Root.Q("partsPage").ClassListContains("hidden"),"Back restores the previous Build content without touching the car");
            yield return CommerceSaleFlowChecks(input);
            yield return CartReservationInterfaceChecks(input);
        }
        IEnumerator CommerceSaleFlowChecks(WindowsKeyboardProbe input)
        {
            yield return Click(input,"partsCart");yield return Click(input,"cartShop");yield return WaitParts();
            Check(!shell.CartPageOpen&&game.PartsPage=="Shop"&&shell.PartQuery.Search==""&&shell.PartQuery.Sort=="Price"&&!shell.PartQuery.Descending&&shell.PartQuery.InStockOnly&&shell.PartQuery.Compatibility=="Compatible"&&shell.Root.Q<Label>("partsGuidance").text.Contains("Review and confirm"),"Empty-cart shop shortcut opens a fresh, explained shop flow with Price ascending, Compatible and In stock");
            yield return Click(input,"partsCart");yield return Click(input,"cartInventory");yield return WaitParts();
            var p=game.Profile;var unit=p.looseEngineElements.First(u=>p.catalog.Find(u.definitionId).category==PartCategory.Pistons);var definition=p.catalog.Find(unit.definitionId);
            Check(!shell.CartPageOpen&&game.PartsPage=="Inventory"&&shell.Root.Q<Label>("partsGuidance").text.Contains("spare parts"),"Empty-cart inventory shortcut opens owned spares with appropriate guidance");
            shell.Root.Q<TextField>("partsSearch").value=definition.name;yield return WaitParts();
            var entry=shell.PartBrowser.Entries.First(e=>e.AssetId==unit.element.id);shell.ScrollToPart(entry.Id);yield return WaitParts();
            yield return Click(input,"partCard:"+entry.Id);yield return WaitParts();
            string before=JsonUtility.ToJson(p);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);int cash=p.cash,credit=game.NativeSalePrice(unit.element.id,true);
            yield return Click(input,"partPlanSale");
            yield return WaitParts();
            Check(game.CartLines.Single().assetId==unit.element.id&&shell.Root.Q<Label>("partQueued").text.Contains("Sell to dealer")&&!shell.Root.Q("partCartReview").ClassListContains("hidden")&&before==JsonUtility.ToJson(p),"Adding a sale shows staged status and a review shortcut without removing or paying for the part");
            yield return Capture("commerce-sale-staged");yield return Click(input,"partReviewCart");
            Check(shell.CartPageOpen&&shell.Root.Q<Label>("cartHeadingTotal").text=="You receive"&&shell.Root.Q<Label>("cartTotal").text==DisplayUnits.Money(credit)&&shell.Root.Q<Label>("cartBalance").text==DisplayUnits.Money((long)cash+credit),"Sale-only cart shows positive proceeds and the resulting balance");
            Check(!shell.PartBrowserPreparationPending,"Cart opened from a part detail stops reporting hidden browser preparation");
            CheckCartDeliveryFee();
            yield return Capture("commerce-sale-cart");yield return Click(input,"cartCheckout");
            Check(shell.Root.Q<ScrollView>("modalContent").Query<Label>().ToList().Any(l=>l.text.Contains("1 sale")&&l.text.Contains("You receive "+DisplayUnits.Money(credit))&&l.text.Contains(DisplayUnits.Money((long)cash+credit))),"Checkout reviews the exact sale, proceeds and balance before applying it");
            yield return Click(input,"dialogCancel");Check(game.CartCount==1&&before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Cancelling sale checkout retains the exact asset, cart, money and durable save");
            yield return Click(input,"cartCheckout");
            using(var locked=new FileStream(ProfileStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)){
                yield return Click(input,"dialogConfirm");Check(shell.ModalOpen&&game.CartCount==1&&before==JsonUtility.ToJson(game.Profile)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Failed sale save keeps the confirmation open and preserves assets, proceeds and cart for retry");
            }
            yield return Click(input,"dialogConfirm");
            Check(!shell.ModalOpen&&game.CartCount==0&&game.Profile.cash==cash+credit&&!game.Profile.looseEngineElements.Any(u=>u.element.id==unit.element.id)&&game.Profile.inventory.dealer.Any(s=>s.Id==unit.element.id),"Retry sells the exact spare and pays once through the existing atomic transaction");
            Check(shell.Root.Q<Label>("cartEmpty").text.Contains("Checkout complete")&&shell.Root.Q<Label>("cartEmpty").text.Contains("You receive "+DisplayUnits.Money(credit))&&shell.Root.Q<Button>("cartInventory").enabledInHierarchy,"Successful checkout provides a receipt and a direct route to remaining inventory");
            yield return Capture("commerce-checkout-complete");
            Screen.SetResolution(1024,640,false);yield return new WaitForSecondsRealtime(.4f);NativeMobile.SimulatedTouch=true;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);
            Check(shell.Root.Q("cartFooter").worldBound.yMax<=shell.Root.Q("footerBar").worldBound.yMin&&shell.Root.Q("cartInventory").worldBound.xMax<=shell.Root.worldBound.xMax,"Compact touch cart keeps its receipt, navigation and checkout footer within the screen");yield return Capture("commerce-touch-compact");
            NativeMobile.SimulatedTouch=false;Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.4f);yield return Click(input,"cartInventory");yield return WaitParts();
            Check(shell.PartBrowserActionsEnabled && !shell.Root.Q("partsScroll").ClassListContains("hidden") &&
                !shell.Root.Q("partsToolbar").ClassListContains("hidden") && shell.Root.Q("partsDetail").ClassListContains("hidden"),
                "Receipt inventory opens the actionable part list and dismisses the prior detail");
            Check(!shell.PartBrowser.Entries.Any(e=>e.AssetId==unit.element.id)&&MechanicsOwnership.Validate(game.Profile,game.Profile.catalog)==null,"Return to inventory reflects the completed sale and retains a valid ownership graph");
            yield return Click(input,"partsCart");yield return Click(input,"cartInstalled");yield return WaitParts();Check(!shell.CartPageOpen&&game.PartsPage=="Installed"&&shell.Root.Q<Label>("partsGuidance").text.Contains("Parts fitted"),"Receipt shortcut opens the installed-parts browser with its own guidance");
        }
#endif
    }
}
