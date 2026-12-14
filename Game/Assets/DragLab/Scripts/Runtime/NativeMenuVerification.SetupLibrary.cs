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
        IEnumerator SetupStatClick(WindowsKeyboardProbe input,string id)
        {var target=shell.Root.Q<NativeStatsPanel>("setupLibraryStats").Q(id);shell.Root.Q<ScrollView>("setupLibraryPreview").ScrollTo(target);yield return new WaitForSecondsRealtime(.15f);yield return Click(input,target);}
        void SetupLibraryBounds()
        {
            var page=shell.Root.Q("setupLibraryPage").worldBound;var columns=shell.Root.Q("setupLibraryColumns").worldBound;
            Check(columns.width>0&&columns.yMax<=page.yMax&&columns.xMax<=page.xMax,"Setup list/comparison columns fit the viewport at "+Screen.width+" / "+shell.Panel.scale);
            Check(shell.Root.Q<ScrollView>("setupLibraryList").worldBound.xMax<shell.Root.Q("setupLibraryPreview").worldBound.xMin,"Setup list and preview remain separate anchored columns");
        }
        IEnumerator SetupLibraryChecks(WindowsKeyboardProbe input, bool verifyProjection = true)
        {
            if (verifyProjection) NativeSetupPreviewChecks.Run(game.vehicles.ToArray(),Check);
            var original=game.Profile;var field=typeof(PrototypeGame).GetField("profile",BindingFlags.Instance|BindingFlags.NonPublic);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);
            var p=DragLab.Domain.Mechanics.EngineWorkshop.Copy(original);MechanicsOwnership.Ensure(p,original.catalog);p.savedSetups.Clear();p.cash=1000000;p.reputation=1000;var car=p.SelectedCar;string carId=car.instanceId;
            p.componentsPart(PartCategory.HeadIntake).condition.health=.65f;car.fuel.litres=7;car.fluids.oilLitres=2;car.fluids.coolantLitres=3;
            string engine=SavedSetups.Save(p,carId,"Sprint engine",SetupScope.Engine);SavedSetups.Save(p,carId,"Road build",SetupScope.WholeCar);SavedSetups.Save(p,carId,"Wet tune",SetupScope.TuneOnly);SavedSetups.Save(p,carId,"Wet tune",SetupScope.TuneOnly);
            var oem=p.componentsPart(PartCategory.HeadIntake);string upgraded=PartOperations.Buy(p,p.catalog,carId,p.catalog.Id(car.vehicleId,PartCategory.HeadIntake,1),true);string track=SavedSetups.Save(p,carId,"Track build",SetupScope.WholeCar);PartOperations.Install(p,p.catalog,carId,oem.instanceId);PartOperations.Sell(p,p.catalog,upgraded);
            var other=game.vehicles.First(v=>v.spec.id!=car.vehicleId);VehicleCollection.Buy(p,p.catalog,new VehicleOffer{model=other.spec.id,price=1,reputation=0,stock=other.CreateStockTune(),paint="#FFFFFF"});string wrong=SavedSetups.Save(p,p.SelectedCar.instanceId,"Other platform",SetupScope.WholeCar);VehicleCollection.Select(p,carId);
            field.SetValue(game,p);game.BeginTuneDraft();game.DraftValues.driverMassKg+=12;shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
            string before=JsonUtility.ToJson(p);var draft=game.DraftValues;
            try{
                Check(shell.Root.Q("tuningLoadSetup").Q<FilledMenuIcon>()!=null,"Load setup reuses a filled-icon shared action");yield return Click(input,"tuningLoadSetup");
                Check(shell.SetupLibraryOpen&&shell.Root.Q("tuningPage").ClassListContains("hidden")&&!shell.Root.Q("setupLibraryPage").ClassListContains("hidden"),"Load setup replaces Tuning content with the saved-setup library");
                Check(shell.Root.Q("setupLibraryGrid").Children().Count()==6&&shell.Root.Q<Label>("setupLibraryCount").text=="6 / 6","Saved scopes, platforms and duplicate names retain distinct cards");SetupLibraryBounds();yield return Capture("setup-library-list");
                yield return Click(input,"setupLibraryScope:Engine + controls");Check(shell.Root.Q<Label>("setupLibraryCount").text=="1 / 6","Scope filter distinguishes engine configurations");
                yield return Click(input,"setupLibraryScope:Tune only");Check(shell.Root.Q<Label>("setupLibraryCount").text=="2 / 6","Scope filter retains independent same-name tuning setups");
                shell.Root.Q<TextField>("setupLibrarySearch").value="not found";Check(!shell.Root.Q("setupLibraryEmpty").ClassListContains("hidden"),"Search has an honest no-matches state");yield return Capture("setup-library-no-match");shell.Root.Q<TextField>("setupLibrarySearch").value="";yield return Click(input,"setupLibraryScope:All");
                shell.Root.Q<ScrollView>("setupLibraryList").ScrollTo(shell.Root.Q("setupCard:"+track));yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"setupCard:"+track);
                var panel=shell.Root.Q<NativeStatsPanel>("setupLibraryStats");var plot=shell.Root.Q<NativeDynoPlot>("setupLibraryDyno");
                Check(panel!=null&&plot.Series.Count==3&&ReferenceEquals(plot.Series[0].Inspection,panel.Current.Inspection)&&ReferenceEquals(plot.Series[1].Inspection,panel.Proposed.Inspection),"Setup dyno and full stats share exact Current / Saved snapshots");
                Check(shell.Root.Q<Label>("setupPlanSummary").text.Contains("1 missing")&&shell.Root.Q<Label>("setupPlanPart:HeadIntake").text.Contains(DisplayUnits.Money(PartsMarket.Quote(p,p.catalog.Find(p.catalog.Id(car.vehicleId,PartCategory.HeadIntake,1)),1).cost)),"Missing hardware is named with its estimated actual set price");
                Check(panel.Proposed.Inspection.source.startingFuel.litres==7&&panel.Proposed.Inspection.source.startingFluids.oilLitres==2&&panel.Current.Inspection.source.components.Any(i=>i.definitionId==oem.definitionId&&i.condition.health==.65f),"Library comparison retains current wear, fuel and liquids");yield return Capture("setup-library-preview");
                int captures=shell.SetupPreviewCaptureCount;yield return new WaitForSecondsRealtime(.5f);shell.Root.Q<TextField>("setupLibrarySearch").value="track";Check(shell.SetupPreviewCaptureCount==captures&&shell.Root.Q<Label>("setupLibraryCount").text=="1 / 6","Idle and list filtering do not recapture previews");shell.Root.Q<TextField>("setupLibrarySearch").value="";
                var bounds=plot.worldBound;input.MoveMouseAt((int)bounds.center.x,(int)bounds.center.y);yield return new WaitForSecondsRealtime(.2f);Check(plot.HoverRpm.HasValue,"Saved-setup dyno retains shared pointer point inspection");
                yield return SetupStatClick(input,"statInfo:tuningWeight");Check(shell.ModalOpen,"Setup summary information uses the shared dialog");yield return Click(input,"modalClose");
                yield return SetupStatClick(input,"statsGroup:Engine");Check(!panel.Q("statsBody:Engine").ClassListContains("hidden"),"Full setup stats use shared collapsible groups");yield return SetupStatClick(input,"statsDifferencesOnly");Check(panel.DifferencesOnly,"Saved-setup comparisons support Differences only");yield return Capture("setup-library-stats");
                shell.Root.Q<ScrollView>("setupLibraryPreview").ScrollTo(shell.Root.Q("setupLibraryWarnings"));yield return new WaitForSecondsRealtime(.2f);yield return Click(input,"setupLibraryWarnings");Check(shell.ModalOpen&&shell.Root.Q<ScrollView>("modalContent").childCount>0,"Setup warnings reuse the combined current/proposed dialog");yield return Capture("setup-library-warnings");yield return Click(input,"modalClose");
                yield return TogglePresentationForChecks();yield return TogglePresentationForChecks();Check(shell.SetupLibraryOpen&&ReferenceEquals(panel,shell.Root.Q<NativeStatsPanel>("setupLibraryStats"))&&ReferenceEquals(draft,game.DraftValues)&&game.DraftDirty,"Fixture presentation switch retains library selection, comparison and the unapplied tuning draft");
                Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);SetupLibraryBounds();yield return Capture("setup-library-compact");Screen.SetResolution(1920,1080,false);yield return new WaitForSecondsRealtime(.4f);SetupLibraryBounds();yield return Capture("setup-library-1080p");
                var target=new RenderTexture(3840,2160,24);target.Create();shell.Panel.targetTexture=target;shell.Refresh();yield return new WaitForSecondsRealtime(.3f);SetupLibraryBounds();Check(shell.Panel.scale==2,"Setup library uses the shared crisp 4K scale");var previous=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(3840,2160,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,3840,2160),0,0);image.Apply();File.WriteAllBytes(Path.Combine(folder,"setup-library-4k.png"),image.EncodeToPNG());RenderTexture.active=previous;shell.Panel.targetTexture=null;target.Release();Destroy(target);Destroy(image);Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
                yield return Click(input,"setupLibraryBack");Check(!shell.SetupLibraryOpen&&ReferenceEquals(draft,game.DraftValues)&&game.DraftDirty,"Back restores the same editable tuning draft without applying a setup");yield return Click(input,"tuningRevert");yield return Click(input,"tuningLoadSetup");
                yield return Click(input,"settingsButton");yield return Click(input,"tabSound");shell.Root.Q<Slider>("masterVolume").value=.63f;yield return Click(input,"cancelSettings");Check(shell.SetupLibraryOpen&&shell.Root.Q<NativeStatsPanel>("setupLibraryStats")!=null,"Settings Cancel returns to the same saved-setup comparison");
                shell.Root.Q<ScrollView>("setupLibraryList").ScrollTo(shell.Root.Q("setupCard:"+wrong));yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"setupCard:"+wrong);Check(shell.Root.Q("setupLibraryDyno")==null&&shell.Root.Q<Label>("setupPreviewUnavailable").text.Contains("another platform"),"Other-platform setups show a clear unavailable comparison instead of invented figures");yield return Capture("setup-library-other-platform");
                Check(before==JsonUtility.ToJson(p)&&disk.SequenceEqual(File.ReadAllBytes(ProfileStore.FilePath)),"Every setup-library interaction is read-only for physical assets, resources, blueprints and saves");
                // The library rendering checks above deliberately use a detached preview profile.
                // Live setup load must instead be captured from the selected durable owner.
                if (game.UsesTypedNativeCheckout)
                {
                    yield return Click(input,"setupLibraryBack");
                    field.SetValue(game,original);game.settings=original.driving;game.BeginTuneDraft();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
                    yield return SetupLoadInteractionChecks(input);original=game.Profile;field.SetValue(game,p);game.BeginTuneDraft();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
                }
                yield return Key(input,0x1B);Check(!shell.SetupLibraryOpen,"Escape returns from the library to Tuning");yield return Click(input,"tuningLoadSetup");shell.Root.Q<ScrollView>("setupLibraryList").ScrollTo(shell.Root.Q("setupCard:"+engine));yield return new WaitForSecondsRealtime(.15f);yield return Click(input,"setupCard:"+engine);
                var detached=JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(p));MechanicsOwnership.Ensure(detached,p.catalog);AssemblyOperations.Detach(detached,detached.SelectedCar.instanceId);field.SetValue(game,detached);game.BeginTuneDraft();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);Check(shell.Root.Q("setupLibraryDyno")==null&&shell.Root.Q<Label>("setupPreviewUnavailable").text.Contains("engine"),"Engine-less chassis has no fabricated setup dyno");yield return Capture("setup-library-no-engine");
                detached.savedSetups.Clear();detached.revision++;shell.Refresh();yield return new WaitForSecondsRealtime(.2f);Check(shell.Root.Q<Label>("setupLibraryEmpty").text=="No saved setups"&&shell.Root.Q("setupLibraryDyno")==null,"Empty setup library removes its obsolete selection/preview");yield return Capture("setup-library-empty");
                Check(shell.Root.Query<VisualElement>().ToList().All(e=>e.tabIndex==-1)&&errors==0,"Setup library keeps the no-Tab contract and has no runtime errors");
            }finally{
                if(shell.ModalOpen)typeof(NativeMenuShell).GetMethod("CloseDialog",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);
                typeof(NativeMenuShell).GetMethod("BackFromSetupLibrary",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);field.SetValue(game,original);game.settings=original.driving;game.BeginTuneDraft();shell.Refresh();
            }
        }
        IEnumerator SetupLoadInteractionChecks(WindowsKeyboardProbe input)
        {
            var original=game.Profile;var field=typeof(PrototypeGame).GetField("profile",BindingFlags.Instance|BindingFlags.NonPublic);byte[] disk=File.ReadAllBytes(ProfileStore.FilePath);byte[] backup=File.Exists(ProfileStore.FilePath+".bak")?File.ReadAllBytes(ProfileStore.FilePath+".bak"):null;
            try{
                // Seed a genuine saved blueprint into the already selected typed save. The
                // replacement is removed before review, so the accepted quote contains a real
                // purchase while retaining the displaced OEM identity and its wear.
                var live=game.Profile;var car=live.SelectedCar;string carId=car.instanceId;
                var originalIntake=live.componentsPart(PartCategory.HeadIntake);string originalIntakeId=originalIntake.instanceId;
                string upgradedDefinition=live.catalog.Id(car.vehicleId,PartCategory.HeadIntake,1);
                live.cash=Math.Max(live.cash,1000000);live.revision++;
                Check(ProfileStore.TrySave(live),"Setup-load UI fixture is saved under the selected durable owner before preparing its blueprint / "+ProfileStore.Status);
                string upgraded=PartOperations.Buy(live,live.catalog,carId,upgradedDefinition,true);
                live.revision++;
                Check(ProfileStore.TrySave(live),"The setup blueprint source hardware is persisted to the selected owner / "+ProfileStore.Status);
                Check(game.SaveNativeSetup(carId,live.revision,"Live buy and load",SetupScope.WholeCar),"A native saved setup is created on the selected durable owner / "+game.NativeNotice);
                live=game.Profile;
                string setupId=live.savedSetups.Last().id;
                PartOperations.Install(live,live.catalog,carId,originalIntakeId);
                PartOperations.Sell(live,live.catalog,upgraded);
                live.revision++;
                Check(ProfileStore.TrySave(live),"The live load fixture restores the exact OEM identity before review / "+ProfileStore.Status);
                game.BeginTuneDraft();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
                yield return Click(input,"tuningLoadSetup");yield return Click(input,"setupCard:"+setupId);
                var quote=NativeSetupLoadQuote.Capture(game.Profile,setupId);string before=JsonUtility.ToJson(game.Profile);
                int cashBefore=game.Profile.cash;int expectedCash=cashBefore-quote.Cost;int expectedCost=quote.Cost;
                string stockBefore=JsonUtility.ToJson(game.Profile.inventory.market);string cartBefore=JsonUtility.ToJson(game.Profile.inventory.cart);
                var expectedAfter=EngineWorkshop.Copy(game.Profile);MechanicsOwnership.Ensure(expectedAfter,game.Profile.catalog);SavedSetups.Apply(expectedAfter,carId,setupId,quote.Revision,quote.BuyMissing,quote.Cost);expectedAfter.revision=quote.Revision+1;
                Check(expectedCost>0&&quote.BuyMissing,"Selected-owner setup review includes the exact missing-part purchase quote");
                game.DraftValues.driverMassKg+=1;shell.Refresh();yield return null;
                Check(!shell.Root.Q<Button>("setupLoad").enabledSelf&&game.DraftDirty&&before==JsonUtility.ToJson(game.Profile),"Setup loading preserves and blocks unapplied tuning rather than silently discarding it");game.BeginTuneDraft();shell.Refresh();yield return null;
                game.AddToCart(game.Profile.catalog.Id(game.Profile.SelectedCar.vehicleId,PartCategory.HeadIntake,1));shell.Refresh();yield return null;Check(!shell.Root.Q<Button>("setupLoad").enabledSelf&&game.CartCount==1,"A pending cart must be resolved before direct setup loading");game.ClearNativeCart();shell.Refresh();yield return null;
                Check(shell.Root.Q<Button>("setupLoad").enabledSelf&&shell.Root.Q("setupLoadActions").worldBound.yMax<=shell.Root.Q("setupLibraryPage").worldBound.yMax,"Load action remains available in a fixed footer beneath the scrolling comparison");
                yield return Click(input,"setupLoad");Check(shell.ModalOpen&&shell.Root.Q<Label>("setupLoadTotal").text.Contains(DisplayUnits.Money(quote.Cost))&&shell.Root.Q<NativeDynoPlot>("setupLoadDyno")!=null,"Buy/load review shows the quoted total, balance and shared resulting dyno");yield return Capture("setup-load-buy-review");yield return Click(input,"setupLoadCancel");Check(before==JsonUtility.ToJson(game.Profile),"Cancelling setup load preserves assets and resources");
                yield return Click(input,"setupLoad");var info=shell.Root.Q<NativeStatsPanel>("setupLoadSummary").Q("statInfo:tuningWeight");shell.Root.Q<ScrollView>("modalContent").ScrollTo(info);yield return new WaitForSecondsRealtime(.15f);yield return Click(input,info);yield return Click(input,"modalClose");yield return new WaitForSecondsRealtime(.2f);Check(shell.ModalOpen&&shell.Root.Q("setupLoadConfirm")!=null,"Setup stat info returns to the same uncommitted load review");
                int receiptCountBefore=SetupLoadReceiptCount();
                using(var entered=new System.Threading.ManualResetEventSlim())using(var release=new System.Threading.ManualResetEventSlim()){
                    var previous=SqliteStateStore.FailureInjection;
                    try{
                        SqliteStateStore.FailureInjection=stage=>{if(stage!="setup-load:before-commit")return;entered.Set();if(!release.Wait(TimeSpan.FromSeconds(15)))throw new IOException("Setup load fixture missed the rollback release.");throw new IOException("Setup load fixture injected rollback.");};
                        yield return Click(input,"setupLoadConfirm");float deadline=Time.realtimeSinceStartup+8;while(!entered.IsSet&&Time.realtimeSinceStartup<deadline)yield return null;
                        Check(entered.IsSet&&game.NativeInventoryMoveState==NativeInventoryMoveState.Pending&&game.PendingSaveBlocksMutation&&game.Profile.cash==cashBefore&&game.Profile.componentsPart(PartCategory.HeadIntake).instanceId==originalIntakeId&&JsonUtility.ToJson(game.Profile.inventory.market)==stockBefore&&JsonUtility.ToJson(game.Profile.inventory.cart)==cartBefore&&game.CartCount==0,"Held setup load keeps cash, stock, cart and exact fitted identity unpublished while SQLite is open");
                        Check(!shell.Root.Q<Button>("setupLoadCancel").enabledSelf&&!shell.Root.Q<Button>("modalClose").enabledSelf,"Pending setup load disables Cancel and X while the owner lease is retained");yield return Key(input,0x1B);Check(shell.ModalOpen&&game.NativeInventoryMoveState==NativeInventoryMoveState.Pending,"Escape cannot dismiss a retained setup-load operation");
                        Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);CheckSetupLoadStatusVisible("Saving","setupLoadConfirm");yield return Capture("setup-load-pending-compact");
                    }finally{release.Set();SqliteStateStore.FailureInjection=previous;}
                }
                yield return InventoryMoveWaitForState("Failed",15,"A held before-commit setup-load fault settles as a definite rollback");
                Check(shell.ModalOpen&&game.Profile.cash==cashBefore&&game.Profile.componentsPart(PartCategory.HeadIntake).instanceId==originalIntakeId&&SetupLoadReceiptCount()==receiptCountBefore,"Rollback restores the review without changing cash, ownership or setup receipts");
                yield return Click(input,"setupLoadReview");Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
                var priorFailure=SqliteStateStore.FailureInjection;
                try{SqliteStateStore.FailureInjection=stage=>{if(stage=="setup-load:after-commit")throw new IOException("Setup load fixture lost the commit acknowledgement.");};yield return Click(input,"setupLoadConfirm");yield return InventoryMoveWaitForState("CheckSave",15,"Lost setup-load acknowledgement exposes Check save");}
                finally{SqliteStateStore.FailureInjection=priorFailure;}
                Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);
                Check(!shell.Root.Q<Button>("setupLoadCancel").enabledSelf&&!shell.Root.Q<Button>("modalClose").enabledSelf&&!shell.Root.Q<Button>("setupLoadConfirm").enabledSelf&&shell.Root.Q<Button>("setupLoadConfirm").ClassListContains("hidden")&&shell.Root.Q<Button>("setupLoadResolve").enabledSelf&&shell.Root.Q<Button>("setupLoadReview").ClassListContains("hidden"),"Check save offers a single recovery action and fences Cancel, X, Review and Load");
                CheckSetupLoadStatusVisible("could not be confirmed","setupLoadResolve");yield return Capture("setup-load-checksave-compact");Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
                var saved=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);string conflictingPaint=game.Profile.SelectedCar.paintHex;
                double conflictingFuel=game.Profile.SelectedCar.fuel.litres;game.Profile.SelectedCar.paintHex="#010203";game.Profile.SelectedCar.fuel.litres=Math.Max(0,conflictingFuel-.25);
                yield return Click(input,"setupLoadResolve");yield return InventoryMoveWaitForState("Recover",15,"Check save fences a same-revision conflicting live owner");Check(game.Profile.SelectedCar.paintHex=="#010203"&&game.Profile.SelectedCar.fuel.litres!=conflictingFuel,"Receipt check preserves conflicting paint and fuel until explicit recovery");
                game.Profile.SelectedCar.paintHex=conflictingPaint;game.Profile.SelectedCar.fuel.litres=conflictingFuel;yield return Click(input,"setupLoadResolve");yield return InventoryMoveWaitForState("Succeeded",15,"Explicit setup-load recovery verifies the durable receipt");
                Check(game.Profile.cash==expectedCash&&game.Profile.revision==quote.Revision+1&&game.Profile.componentsPart(PartCategory.HeadIntake).definitionId==upgradedDefinition&&game.Profile.componentsPart(PartCategory.HeadIntake).instanceId!=originalIntakeId,"Recovered load publishes the exact quoted fee, one revision and the selected replacement identity");
                Check(game.Profile.parts.Any(part=>part.instanceId==originalIntakeId&&part.location==PartLocation.Inventory&&part.condition.health==originalIntake.condition.health),"Setup load retains the exact displaced OEM identity and wear");
                Check(JsonUtility.ToJson(game.Profile.inventory.market)==JsonUtility.ToJson(expectedAfter.inventory.market)&&JsonUtility.ToJson(game.Profile.inventory.cart)==cartBefore&&game.CartCount==0,"Setup load applies the exact quoted stock delta and preserves the cart state");
                var reloaded=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog).LoadedProfile;
                Check(saved.Commit==game.Profile.storageCommit&&reloaded.cash==expectedCash&&reloaded.parts.Any(part=>part.instanceId==game.Profile.componentsPart(PartCategory.HeadIntake).instanceId)&&SetupLoadReceiptCount()==receiptCountBefore+1&&SetupLoadMatchingReceiptCount(game.Profile.storageCommit,game.Profile.revision)==1,"Recovered setup reload has one matching owner receipt, exact cash and installed identity");
                string applied=JsonUtility.ToJson(game.Profile);Check(!game.BeginNativeSetupLoad(quote)&&applied==JsonUtility.ToJson(game.Profile),"Replaying the consumed setup review cannot charge or install a second time");
                // Replay the paid path without an injected interruption, then replay the now
                // owned setup at zero cost. Both commits must advance exactly once.
                string replacementId=game.Profile.componentsPart(PartCategory.HeadIntake).instanceId;
                PartOperations.Install(game.Profile,game.Profile.catalog,carId,originalIntakeId);Check(game.Profile.componentsPart(PartCategory.HeadIntake).instanceId==originalIntakeId,"Reinstall the exact OEM intake to reseed a fresh missing-part review");
                PartOperations.Sell(game.Profile,game.Profile.catalog,replacementId);game.Profile.revision++;
                Check(ProfileStore.TrySave(game.Profile),"Persist the reseeded missing-part fixture under the same selected owner / "+ProfileStore.Status);
                game.BeginTuneDraft();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
                var secondQuote=NativeSetupLoadQuote.Capture(game.Profile,setupId);int secondCashBefore=game.Profile.cash;long secondRevision=game.Profile.revision;string secondStockBefore=JsonUtility.ToJson(game.Profile.inventory.market);
                var secondExpected=EngineWorkshop.Copy(game.Profile);MechanicsOwnership.Ensure(secondExpected,game.Profile.catalog);SavedSetups.Apply(secondExpected,carId,setupId,secondRevision,secondQuote.BuyMissing,secondQuote.Cost);secondExpected.revision=secondRevision+1;
                var paidOwner=game.Profile;int secondReceiptCount=SetupLoadReceiptCount();yield return Click(input,"setupLoad");Check(shell.Root.Q<Label>("setupLoadTotal").text.Contains(DisplayUnits.Money(secondQuote.Cost))&&secondQuote.Cost>0,"Uninterrupted Buy & load reopens the exact current missing-part quote");
                yield return Click(input,"setupLoadConfirm");yield return InventoryMoveWaitForState("Succeeded",15,"Ordinary paid setup load publishes after the worker completes");
                Check(ReferenceEquals(paidOwner,game.Profile)&&game.Profile.cash==secondCashBefore-secondQuote.Cost&&game.Profile.revision==secondRevision+1&&game.Profile.componentsPart(PartCategory.HeadIntake).instanceId!=originalIntakeId,"Uninterrupted paid load publishes one exact charge, revision and replacement into the same live owner");
                var paidReload=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog).LoadedProfile;
                Check(JsonUtility.ToJson(game.Profile.inventory.market)==JsonUtility.ToJson(secondExpected.inventory.market)&&JsonUtility.ToJson(paidReload.inventory.market)==JsonUtility.ToJson(game.Profile.inventory.market)&&paidReload.cash==game.Profile.cash&&paidReload.componentsPart(PartCategory.HeadIntake).instanceId==game.Profile.componentsPart(PartCategory.HeadIntake).instanceId&&SetupLoadReceiptCount()==secondReceiptCount+1&&SetupLoadMatchingReceiptCount(game.Profile.storageCommit,game.Profile.revision)==1,"Uninterrupted paid load matches selected SQLite ownership, stock, balance and one receipt");

                string zeroCostIdentity=game.Profile.componentsPart(PartCategory.HeadIntake).instanceId;int zeroCash=game.Profile.cash;long zeroRevision=game.Profile.revision;string zeroStock=JsonUtility.ToJson(game.Profile.inventory.market);int zeroReceipts=SetupLoadReceiptCount();var zeroOwner=game.Profile;
                var zeroQuote=NativeSetupLoadQuote.Capture(game.Profile,setupId);Check(zeroQuote.Cost==0&&!zeroQuote.BuyMissing,"The fitted saved setup now has a zero-cost native load quote");yield return Click(input,"setupLoad");Check(shell.Root.Q<Label>("setupLoadTotal").text.Contains(DisplayUnits.Money(0)),"Owned-part setup load clearly quotes zero purchase cost");yield return Capture("setup-load-reuse-review");
                yield return Click(input,"setupLoadConfirm");yield return InventoryMoveWaitForState("Succeeded",15,"Ordinary zero-cost setup load publishes after the worker completes");
                Check(ReferenceEquals(zeroOwner,game.Profile)&&game.Profile.cash==zeroCash&&game.Profile.revision==zeroRevision+1&&game.Profile.componentsPart(PartCategory.HeadIntake).instanceId==zeroCostIdentity&&JsonUtility.ToJson(game.Profile.inventory.market)==zeroStock&&SetupLoadReceiptCount()==zeroReceipts+1&&SetupLoadMatchingReceiptCount(game.Profile.storageCommit,game.Profile.revision)==1,"Zero-cost Load advances one receipt and revision while preserving cash, stock and fitted identity");
                var zeroReload=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog).LoadedProfile;Check(zeroReload.cash==zeroCash&&zeroReload.componentsPart(PartCategory.HeadIntake).instanceId==zeroCostIdentity&&JsonUtility.ToJson(zeroReload.inventory.market)==zeroStock,"Zero-cost load preserves exact cash, ownership and stock in the selected SQLite reload");
                Screen.SetResolution(1024,768,false);yield return new WaitForSecondsRealtime(.4f);yield return Click(input,"setupLoad");Check(shell.Root.Q("setupLoadConfirm").worldBound.yMax<=shell.Root.worldBound.yMax&&shell.Root.Q<ScrollView>("modalContent").resolvedStyle.height>0,"Compact setup confirmation retains scrolling review and visible fixed actions");yield return Capture("setup-load-compact");yield return Click(input,"modalClose");Screen.SetResolution(1280,720,false);yield return new WaitForSecondsRealtime(.3f);
            }finally{
                if(shell.ModalOpen)typeof(NativeMenuShell).GetMethod("CloseDialog",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);
                game.ClearNativeCart();ProfileStore.Flush();SqliteStateStore.Invalidate();File.WriteAllBytes(ProfileStore.FilePath,disk);if(backup!=null)File.WriteAllBytes(ProfileStore.FilePath+".bak",backup);else if(File.Exists(ProfileStore.FilePath+".bak"))File.Delete(ProfileStore.FilePath+".bak");
                var restored=ProfileStore.Load();field.SetValue(game,restored);game.settings=restored.driving;game.BeginTuneDraft();shell.Refresh();
            }
        }
        void CheckSetupLoadStatusVisible(string message,string action)
        {
            var status=shell.Root.Q<Label>("setupLoadDialogStatus");
            var review=shell.Root.Q<ScrollView>("modalContent").worldBound;
            var actions=shell.Root.Q("modalActions").worldBound;
            Check(status.text.Contains(message)&&status.worldBound.height>0&&review.height>0&&
                status.worldBound.yMin>=review.yMax&&status.worldBound.yMax<=actions.yMin&&
                shell.Root.Q(action).worldBound.yMax<=shell.Root.worldBound.yMax,
                "Compact setup dialog keeps the status and action visible while the review scrolls: "+message);
        }
        int SetupLoadReceiptCount()
        {using(var db=new SqliteNative(ProfileStore.FilePath,true))return int.Parse(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE command_kind='SetupLoad'"),System.Globalization.CultureInfo.InvariantCulture);}
        int SetupLoadMatchingReceiptCount(long commit,long revision)
        {using(var db=new SqliteNative(ProfileStore.FilePath,true))return int.Parse(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE command_kind='SetupLoad' AND storage_commit_after=? AND ledger_revision_after=?",commit,revision),System.Globalization.CultureInfo.InvariantCulture);}
#endif
    }
}
