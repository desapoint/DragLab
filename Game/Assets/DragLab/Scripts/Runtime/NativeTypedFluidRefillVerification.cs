using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>Advancing-player checks for the S06c manual refill dialog.</summary>
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        [Serializable] sealed class AudioSettingsProof { public float masterVolume,opponentVolume; }

        PlayerProfile ReloadVerifiedNativeProfile()
        {
            var loaded=ProfileStore.Load();
            var profileField=typeof(PrototypeGame).GetField("profile",BindingFlags.Instance|BindingFlags.NonPublic);
            if(profileField==null)throw new InvalidOperationException("Could not install the official isolated-profile reload in native verification.");
            profileField.SetValue(game,loaded);game.settings=loaded.driving;
            return loaded;
        }

        bool PersistNativeFluidCapacityFixture(string carId,out string error)
        {
            using var timing=FramePacingProbe.Measure(6);
            error=null;
            var current=game.Profile;
            var car=current?.cars?.Find(c=>c.instanceId==carId);
            if(car==null||car.fluids==null){error="The selected owned car has no fluid state.";return false;}
            bool saved=MechanicsTransactions.Try(current,current.catalog,current.revision,p=>
            {
                var owned=p.cars.Find(c=>c.instanceId==carId);
                if(owned==null||owned.fluids==null)throw new InvalidOperationException("Native refill fixture car is missing.");
                var capacities=p.catalog.Spec(owned.vehicleId).fluids;
                owned.fluids.oilLitres=Math.Max(0,capacities.oilCapacityLitres-.5);
                owned.fluids.coolantLitres=Math.Max(0,capacities.coolantCapacityLitres-.5);
            },ProfileStore.TrySave,out _,out error);
            if(!saved)return false;
            var loaded=ReloadVerifiedNativeProfile();
            var restored=loaded.cars.Find(c=>c.instanceId==carId);
            if(restored==null||restored.instanceId!=loaded.selectedOwnedVehicleId||restored.fluids==null)
            {error="Persisted native refill fixture did not reload as the selected car.";return false;}
            return true;
        }

        IEnumerator CaptureTypedRefillFixture(string name)
        {
            string previous=FramePacingProbe.OverridePhase;
            FramePacingProbe.OverridePhase=(previous??"typed-refill")+"/fixture-capture";
            try{yield return Capture(name);}
            finally{FramePacingProbe.OverridePhase=previous;}
        }

        IEnumerator RefreshTypedOwnedCar(WindowsKeyboardProbe input,string carId)
        {
            if(shell.OwnedDetailsOpen)
                typeof(NativeMenuShell).GetMethod("BackToOwnedCars",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(shell,null);
            shell.InvalidateOwnedGrid();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
            yield return Click(input,"ownedCar:"+carId);
        }
        IEnumerator TypedRefillMaintenanceClick(WindowsKeyboardProbe input,string id)
        {
            if(!shell.ModalOpen){shell.Root.Q<ScrollView>("ownedDetailScroll").ScrollTo(shell.Root.Q(id));yield return new WaitForSecondsRealtime(.15f);}
            yield return Click(input,id);
        }

        bool TypedRefillActionCaptionVisible(string id,string text)
        {
            var button=shell.Root.Q<Button>(id);var caption=button?.Q<Label>();
            if(button==null||caption==null||caption.text!=text||!string.IsNullOrEmpty(button.text)||
                caption.resolvedStyle.display==DisplayStyle.None)return false;
            var bounds=caption.worldBound;
            return bounds.width>0&&bounds.height>0;
        }

        IEnumerator TypedRefillLegacyGuiClick(WindowsKeyboardProbe input,string id)
        {
            for(int i=0;i<8&&!game.partRects.ContainsKey(id);i++)yield return new WaitForEndOfFrame();
            game.ScrollToPart(id);yield return new WaitForSecondsRealtime(.12f);yield return new WaitForEndOfFrame();
            if(!game.partRects.TryGetValue(id,out var rect)||rect.width<=0||rect.height<=0)
                throw new InvalidOperationException("Legacy fluid action did not expose its legacy player control: "+id);
            Check(rect.center.y>=125&&rect.center.y<Screen.height-70,"Legacy refill control is visible before the real click: "+id);
            input.MouseButtonAt((int)rect.center.x,(int)rect.center.y,true);yield return null;
            yield return new WaitForSecondsRealtime(.08f);input.MouseButtonAt((int)rect.center.x,(int)rect.center.y,false);
            yield return new WaitForSecondsRealtime(.2f);
        }

        bool RebuildQuoteMatchesPreview(EngineRebuildJob quote,EngineRebuildJob preview)
        {
            if(quote==null||preview==null||preview.id!=null||quote.engineId!=preview.engineId||
                quote.startedUtcTicks!=preview.startedUtcTicks||quote.readyUtcTicks!=preview.readyUtcTicks||
                quote.paidPrice!=preview.paidPrice||quote.targets==null||preview.targets==null||
                quote.targets.Count!=preview.targets.Count||
                quote.readyUtcTicks-quote.startedUtcTicks!=preview.readyUtcTicks-preview.startedUtcTicks)return false;
            for(int i=0;i<quote.targets.Count;i++)
            {
                var expected=quote.targets[i];var actual=preview.targets[i];
                if(expected==null||actual==null||expected.partId!=actual.partId||
                    expected.definitionId!=actual.definitionId||expected.replace!=actual.replace)return false;
            }
            return true;
        }

        void VerifyLegacyRebuildPreviewParity()
        {
            var profile=game.Profile;var car=profile.SelectedCar;
            long now=DragLab.Domain.RuntimeEntropy.UtcNow.Ticks;var costs=game.Costs;
            var preview=EngineRebuilds.Preview(profile,car,now,costs);
            var quote=EngineRebuilds.Quote(profile,car,now,costs);
            Check(RebuildQuoteMatchesPreview(quote,preview),
                "Legacy real-car rebuild preview matches legacy quote targets, base price and ready duration field by field");
            Check(string.IsNullOrEmpty(preview.id),"Legacy rebuild preview has no generated job id");
            double oilCapacity=MechanicsOwnership.Resolve(profile,car,profile.catalog).spec.fluids.oilCapacityLitres;
            int displayedRebuildCost=PaidEconomy.RebuildCost(preview.paidPrice,oilCapacity,costs);
            int paymentPreview=PaidEconomy.Preview(profile,profile.catalog,costs,game.PricingPolicy,
                new PaymentRequest{kind=PaymentKind.Rebuild,carId=car.instanceId},now).cost;
            Check(displayedRebuildCost==paymentPreview,
                "Legacy rebuild display price including renewal oil matches the shared paid-economy preview");

            var filter=ServiceOperations.OilFilter(profile,car);
            var matchingRows=profile.inventory.market.parts.Where(row=>row.definitions.Contains(filter.id)).ToArray();
            Check(!CartReservations.Active(profile)&&matchingRows.Length==1,
                "Legacy oil-filter express fixture has one exact shelf row and no active cart reservation");
            var filterRow=matchingRows[0];
            int savedUnits=filterRow.units;
            long savedRevision=profile.revision;
            var target=car.installed.slots.Select(binding=>profile.parts.Find(part=>part.instanceId==binding.partInstanceId))
                .First(part=>EngineRebuilds.Scope(profile.catalog.Find(part.definitionId).category));
            var savedCondition=target.condition;
            try
            {
                int changedUnits=savedUnits==0?1:0;
                filterRow.units=changedUnits;
                int expectedExpress=changedUnits==0?1:0;
                var legacySupply=new PartsMarket.Ledger(profile).Quote(filter,1,filter.price);
                var previewSupply=PartsMarket.Ledger.ForRebuildPreview(profile).Quote(filter,1,filter.price);
                var rowPreview=EngineRebuilds.Preview(profile,car,now,costs);
                var rowQuote=EngineRebuilds.Quote(profile,car,now,costs);
                Check(profile.revision==savedRevision&&filterRow.units==changedUnits&&
                    legacySupply.expressUnits==expectedExpress&&previewSupply.expressUnits==expectedExpress&&
                    rowPreview.paidPrice!=preview.paidPrice&&RebuildQuoteMatchesPreview(rowQuote,rowPreview),
                    "Legacy same-revision oil-filter quantity changes express pricing without consuming stock");
                target.condition=savedCondition.Copy();target.condition.health=0;target.condition.failed=true;
                var wornPreview=EngineRebuilds.Preview(profile,car,now,costs);
                var wornQuote=EngineRebuilds.Quote(profile,car,now,costs);
                Check(profile.revision==savedRevision&&wornPreview.targets.Any(item=>item.partId==target.instanceId&&item.replace)&&
                    RebuildQuoteMatchesPreview(wornQuote,wornPreview),
                    "Legacy temporary broken-part replacement variant retains ordered rebuild preview parity");
            }
            finally
            {
                target.condition=savedCondition;
                filterRow.units=savedUnits;
            }
        }

        IEnumerator TypedLegacyFluidRefillChecks(WindowsKeyboardProbe input)
        {
            bool restoreNative=shell.Visible;
            string carId=game.Profile.SelectedCar.instanceId;
            FramePacingProbe.OverridePhase="typed-refill/f8-capacity-fixture";
            Check(PersistNativeFluidCapacityFixture(carId,out var fixtureError),"Legacy oil/coolant capacities are prepared through a persisted and reloaded owned-car fixture: "+fixtureError);
            if(restoreNative)yield return SetPresentationForChecks(false);
            Check(!shell.Visible&&game.ScreenName=="Garage","Legacy shows the legacy manual Garage actions on desktop");
            int cash=game.Profile.cash;double oil=game.Profile.SelectedCar.fluids.oilLitres;
            var entered=new ManualResetEventSlim(false);var release=new ManualResetEventSlim(false);var workerDone=new ManualResetEventSlim(false);
            var prior=SqliteStateStore.FailureInjection;
            SqliteStateStore.FailureInjection=label=>
            {
                if(label==null||!label.EndsWith(":before-commit",StringComparison.Ordinal))return;
                entered.Set();try{if(!release.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException("Legacy refill writer release expired.");}
                finally{workerDone.Set();}
            };
            try
            {
                FramePacingProbe.OverridePhase="typed-refill/f8-oil-pending";
                yield return TypedRefillLegacyGuiClick(input,"oil-topup");
                float enterDeadline=Time.realtimeSinceStartup+5;
                while(!entered.IsSet&&Time.realtimeSinceStartup<enterDeadline)yield return null;
                Check(entered.IsSet,"Legacy oil top-up button dispatches the shared typed pilot");
                Check(game.ManualRefillPending&&game.Profile.cash==cash&&game.Profile.SelectedCar.fluids.oilLitres==oil,
                    "Legacy manual action shares typed pending state and does not mutate before durability");
            }
            finally { release.Set();SqliteStateStore.FailureInjection=prior; }
            FramePacingProbe.OverridePhase="typed-refill/f8-oil-publication";
            float workerDeadline=Time.realtimeSinceStartup+8;
            while(!workerDone.IsSet&&Time.realtimeSinceStartup<workerDeadline)yield return null;
            Check(workerDone.IsSet,"Legacy SQLite worker exits the held-write callback before fixture cleanup");
            entered.Dispose();release.Dispose();workerDone.Dispose();
            float deadline=Time.realtimeSinceStartup+8;
            while(game.ManualRefillPending&&Time.realtimeSinceStartup<deadline)yield return null;
            Check(!game.ManualRefillPending&&game.ManualRefillLastSucceeded&&game.Profile.cash<cash&&
                game.Profile.SelectedCar.fluids.oilLitres>oil,"Legacy refill publishes through the same one-effect owner path");
            FramePacingProbe.OverridePhase="typed-refill/f8-coolant";
            int coolantCash=game.Profile.cash;long completion=game.ManualRefillCompletion;
            double coolantBefore=game.Profile.SelectedCar.fluids.coolantLitres,oilAfter=game.Profile.SelectedCar.fluids.oilLitres;
            yield return TypedRefillLegacyGuiClick(input,"coolant-topup");
            float coolantDeadline=Time.realtimeSinceStartup+10;
            while(game.ManualRefillCompletion==completion&&Time.realtimeSinceStartup<coolantDeadline)yield return null;
            Check(game.ManualRefillCompletion>completion&&game.ManualRefillLastSucceeded&&
                game.Profile.cash<coolantCash&&game.Profile.SelectedCar.fluids.coolantLitres>coolantBefore&&
                game.Profile.SelectedCar.fluids.oilLitres==oilAfter,
                "Legacy selected-coolant refill publishes coolant and cash while preserving oil");

            FramePacingProbe.OverridePhase="typed-refill/f8-combined-fixture";
            Check(PersistNativeFluidCapacityFixture(carId,out fixtureError),"Legacy combined refill uses a fresh persisted/reloaded capacity fixture for both fluids: "+fixtureError);
            yield return null;
            int combinedCash=game.Profile.cash;long combinedCompletion=game.ManualRefillCompletion;
            double combinedOilBefore=game.Profile.SelectedCar.fluids.oilLitres;
            double combinedCoolantBefore=game.Profile.SelectedCar.fluids.coolantLitres;
            FramePacingProbe.OverridePhase="typed-refill/f8-combined";
            yield return TypedRefillLegacyGuiClick(input,"fluids-fill");
            float combinedDeadline=Time.realtimeSinceStartup+30;
            while((game.ManualRefillCompletion==combinedCompletion||game.ManualRefillPending)&&
                Time.realtimeSinceStartup<combinedDeadline)yield return null;
            Check(game.ManualRefillCompletion>combinedCompletion&&game.ManualRefillLastSucceeded&&
                game.Profile.cash<combinedCash&&game.Profile.SelectedCar.fluids.oilLitres>combinedOilBefore&&
                game.Profile.SelectedCar.fluids.coolantLitres>combinedCoolantBefore,
                "Legacy combined fill publishes both fluid quantities and one cash effect / "+game.ManualRefillStatus);
            if(restoreNative&&!shell.Visible)yield return SetPresentationForChecks(true);
            string priorPhase=FramePacingProbe.OverridePhase;
            FramePacingProbe.OverridePhase="typed-refill/f8-rebuild-preview-parity";
            try
            {
                using(FramePacingProbe.Measure(8))VerifyLegacyRebuildPreviewParity();
                yield return null;
            }
            finally { FramePacingProbe.OverridePhase=priorPhase; }
            FramePacingProbe.OverridePhase=null;
        }

        IEnumerator TypedFluidRefillChecks(WindowsKeyboardProbe input)
        {
            var priorFailureInjection=SqliteStateStore.FailureInjection;
            if(!shell.OwnedDetailsOpen)
            {
                shell.InvalidateOwnedGrid();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
                yield return Click(input,"ownedCar:"+game.Profile.SelectedCar.instanceId);
            }
            string carId=game.Profile.SelectedCar.instanceId;
            var car=game.Profile.cars.Find(c=>c.instanceId==carId);
            Check(car!=null&&car.fluids!=null,"typed maintenance starts from the actual selected owned car");
            var priorShift=game.Profile.driving.shifting;
            float originalAppliedMaster=SharedAudioSettings.MasterVolume;
            FramePacingProbe.OverridePhase="typed-refill/native-capacity-fixture";
            Check(PersistNativeFluidCapacityFixture(carId,out var prepareError),"native oil/coolant capacity fixture is officially saved and reloaded with the same selected owned car: "+prepareError);
            car=game.Profile.cars.Find(c=>c.instanceId==carId);int cash=game.Profile.cash;
            double oil=car.fluids.oilLitres;
            yield return RefreshTypedOwnedCar(input,carId);
            game.Profile.cash=0;
            yield return TypedRefillMaintenanceClick(input,"maintenanceOil");
            Check(shell.ModalOpen&&!shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy&&
                shell.Root.Q<Label>("maintenanceError").text.Length>0,
                "insufficient cash leaves the shared confirmation disabled with an explanatory error");
            yield return Click(input,"dialogCancel");game.Profile.cash=cash;
            FramePacingProbe.OverridePhase="typed-refill/native-oil-quote-stale";
            yield return TypedRefillMaintenanceClick(input,"maintenanceOil");
            var slider=shell.Root.Q<Slider>("maintenanceQuantitySlider");var cost=shell.Root.Q<Label>("maintenanceCost");
            Check(shell.ModalOpen&&slider!=null&&cost!=null&&cost.text.Contains("Total ")&&cost.text.Contains("Cash "),
                "oil refill dialog uses the shared quantity slider and live money preview");
            yield return CaptureTypedRefillFixture("typed-refill-native-quote");
            slider.value=Mathf.Min(slider.highValue,Mathf.Max(.01f,(float)((slider.highValue-slider.lowValue)*.25f)));
            yield return new WaitForSecondsRealtime(.1f);
            double coolantPressure=car.fluids.coolantPressureBar;string stalePrice=cost.text;
            car.fluids.coolantPressureBar+=.125;
            yield return Click(input,"dialogConfirm");
            Check(TypedRefillActionCaptionVisible("dialogConfirm","Recover")&&game.ManualRefillNeedsRecovery,
                "stale admission immediately renders the explicit Recover action caption above the shared button surface");
            Check(!game.ManualRefillPending&&game.Profile.cash==cash&&car.fluids.oilLitres==oil&&
                shell.Root.Q<Label>("maintenanceError").text.Length>0&&cost.text==stalePrice,
                "a physical read-set change rejects the shown quote without silently repricing or charging");
            Check(cost.text==stalePrice,"recovery-required stale quote keeps its original displayed amount and price for review");
            yield return CaptureTypedRefillFixture("typed-refill-native-stale-quote");
            car.fluids.coolantPressureBar=coolantPressure;
            yield return new WaitForEndOfFrame();shell.UpdateTypedRefillDialog();
            if(game.ManualRefillNeedsRecovery)
            {
                yield return new WaitForEndOfFrame();shell.UpdateTypedRefillDialog();
                var confirm=shell.Root.Q<Button>("dialogConfirm");
                Check(confirm.enabledInHierarchy&&TypedRefillActionCaptionVisible("dialogConfirm","Recover"),"stale live read-set requires explicit recovery through the visible refill-dialog action");
                yield return Click(input,"dialogConfirm");
                Check(!game.ManualRefillNeedsRecovery,"dialog recovery reloads the validated current save");
                car=game.Profile.cars.Find(c=>c.instanceId==carId);cash=game.Profile.cash;oil=car.fluids.oilLitres;
            }
            yield return Click(input,"dialogCancel");
            if(game.ManualRefillNeedsRecovery)throw new InvalidOperationException("Stale quote recovery did not clear its owner fence.");
            yield return RefreshTypedOwnedCar(input,carId);
            FramePacingProbe.OverridePhase="typed-refill/native-oil-pending";
            yield return TypedRefillMaintenanceClick(input,"maintenanceOil");
            slider=shell.Root.Q<Slider>("maintenanceQuantitySlider");cost=shell.Root.Q<Label>("maintenanceCost");
            slider.value=Mathf.Min(slider.highValue,Mathf.Max(.01f,(float)((slider.highValue-slider.lowValue)*.25f)));
            yield return new WaitForSecondsRealtime(.1f);
            string shown=cost.text;int dispatches=0;var entered=new ManualResetEventSlim(false);var release=new ManualResetEventSlim(false);var workerDone=new ManualResetEventSlim(false);
            float pendingVolumeDraft=0;
            SqliteStateStore.FailureInjection=label=>
            {
                if(label==null||!label.EndsWith(":before-commit",StringComparison.Ordinal))return;
                Interlocked.Increment(ref dispatches);entered.Set();
                try{if(!release.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException("Native typed refill held-writer release expired.");}
                finally{workerDone.Set();}
            };
            try
            {
                yield return Click(input,"dialogConfirm");
                float enterDeadline=Time.realtimeSinceStartup+5;
                while(!entered.IsSet&&Time.realtimeSinceStartup<enterDeadline)yield return null;
                Check(entered.IsSet,"confirmation dispatches the actual SQLite worker");
                for(int frame=0;frame<8;frame++){yield return new WaitForEndOfFrame();shell.UpdateTypedRefillDialog();}
                Check(game.Profile.cash==cash&&car.fluids.oilLitres==oil&&shell.ModalOpen&&
                    shell.Root.Q<Label>("maintenanceRefillStatus").text.Length>0&&
                    !shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy,
                    "held writer keeps live resources unchanged, reports pending status, and disables duplicate confirmation over advancing frames");
                Check(dispatches==1&&cost.text==shown,"pending UI preserves its quote and does not dispatch a second purchase");
                yield return CaptureTypedRefillFixture("typed-refill-native-pending");
                yield return Click(input,"dialogConfirm");
                Check(dispatches==1&&game.Profile.cash==cash&&car.fluids.oilLitres==oil,
                    "a second confirmation click during the delayed write is idempotently blocked");
                var changedShift=priorShift==ShiftMode.Automatic?ShiftMode.Sequential:ShiftMode.Automatic;
                game.Profile.driving.shifting=changedShift;
                bool preferenceSaved=ProfileStore.TrySavePreferences(game.Profile,out var preferenceError);
                var storedPreferences=File.Exists(DrivingPreferences.FilePath)?JsonUtility.FromJson<DrivingPreferences.Data>(
                    File.ReadAllText(DrivingPreferences.FilePath,Encoding.UTF8)):null;
                Check(preferenceSaved&&game.ManualRefillPending&&storedPreferences!=null&&storedPreferences.driving.shifting==changedShift,
                    "a changed separate preference persists while retaining the typed refill lease: "+preferenceError);
                game.StartPractice();
                Check(game.Race==null&&game.Profile.cash==cash&&car.fluids.oilLitres==oil,
                    "race entry is blocked before it can mutate live state while refill publication is pending");
                // Navigation can close the view while the operation remains retained.
                yield return Click(input,"modalClose");
                Check(!shell.ModalOpen,"closing the refill view does not require cancelling accepted work");
                yield return Click(input,"navBuild");
                Check(game.ScreenName!="Garage"&&game.ManualRefillPending&&game.Profile.cash==cash&&car.fluids.oilLitres==oil,
                    "browsing to Build leaves delayed refill work retained without applying it");
                var browserTiming=shell.PartBrowser;
                if(browserTiming!=null)report.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "NOTE pending Build browser readyGroups={0} lookupMs={1:F3} inspectionMs={2:F3} shopPopulationMs={3:F3} ledgerSetupMs={4:F3} enumerationMs={5:F3} classificationMs={6:F3}",
                    browserTiming.UsedReadyProductGroups,browserTiming.ProductGroupLookupMilliseconds,
                    browserTiming.CurrentInspectionMilliseconds,browserTiming.ShopPopulationMilliseconds,
                    browserTiming.ShopLedgerSetupMilliseconds,browserTiming.ShopProductEnumerationMilliseconds,
                    browserTiming.ShopClassificationMilliseconds));
                if(browserTiming!=null)report.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "NOTE pending Build phase sums representativeMs={0:F3} supplyCountMs={1:F3} quoteHoldMs={2:F3} entryMs={3:F3} aliasMs={4:F3} usedMs={5:F3} stockBindingMs={6:F3} bound={7}",
                    browserTiming.ShopRepresentativeMilliseconds,browserTiming.ShopSupplyCountMilliseconds,
                    browserTiming.ShopQuoteAndHoldMilliseconds,browserTiming.ShopEntryCreationMilliseconds,
                    browserTiming.ShopAliasMilliseconds,browserTiming.ShopUsedOfferMilliseconds,
                    browserTiming.ShopStockBindingMilliseconds,browserTiming.UsedReadyStockBinding));
                FramePacingProbe.OverridePhase="typed-refill/native-settings-draft-pending";
                yield return Click(input,"settingsButton");
                yield return Click(input,"tabSound");
                var volumeDraft=shell.Root.Q<FloatField>("masterVolumeValue");
                float originalVolumeDraft=volumeDraft.value;
                var profileBeforeApply=game.Profile;
                float appliedVolumeDraft=originalVolumeDraft<50?58:42;
                volumeDraft.value=appliedVolumeDraft;
                yield return Click(input,"applySettings");
                Check(shell.ModalOpen,"native Settings change opens its real confirmation while refill publication is pending");
                if(!File.Exists(DrivingPreferences.FilePath)||!File.Exists(SharedUnitSettings.FilePath)||!File.Exists(SharedAudioSettings.FilePath))
                    throw new InvalidOperationException("The isolated refill fixture must already contain driving, unit, and audio preference files before the Settings confirmation.");
                byte[] priorDrivingBytes=File.ReadAllBytes(DrivingPreferences.FilePath);
                byte[] priorUnitBytes=File.ReadAllBytes(SharedUnitSettings.FilePath);
                string settingsJournal=Path.Combine(Path.GetDirectoryName(ProfileStore.FilePath),"settings-commit.json");
                if(File.Exists(settingsJournal))throw new InvalidOperationException("The isolated refill fixture unexpectedly has a pending settings journal before confirmation.");
                string previousPhase=FramePacingProbe.OverridePhase;
                using(var drivingReadLock=new FileStream(DrivingPreferences.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var unitReadLock=new FileStream(SharedUnitSettings.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    try
                    {
                        FramePacingProbe.OverridePhase="typed-refill/native-settings-confirm-pending";
                        yield return Click(input,"dialogApply");
                    }
                    finally { FramePacingProbe.OverridePhase=previousPhase; }
                    Check(ExactBytesMatch(priorDrivingBytes,File.ReadAllBytes(DrivingPreferences.FilePath))&&
                        ExactBytesMatch(priorUnitBytes,File.ReadAllBytes(SharedUnitSettings.FilePath)),
                        "audio-only Settings Apply leaves the exact driving and unit preference bytes unchanged while refill publication is pending");
                }
                Check(!File.Exists(settingsJournal),"audio-only Settings Apply leaves no multi-file settings journal");
                string savedAudioJson=File.ReadAllText(SharedAudioSettings.FilePath,Encoding.UTF8);
                var savedAudio=JsonUtility.FromJson<AudioSettingsProof>(savedAudioJson);
                SharedAudioSettings.Reload();
                Check(savedAudio!=null&&Math.Abs(savedAudio.masterVolume-appliedVolumeDraft/100f)<.001f&&
                    Math.Abs(SharedAudioSettings.MasterVolume-appliedVolumeDraft/100f)<.001f,
                    "audio-only Settings Apply persists the changed audio JSON value and reloads it");
                Check(!shell.ModalOpen&&ReferenceEquals(game.Profile,profileBeforeApply)&&game.ManualRefillPending&&
                    game.Profile.cash==cash&&car.fluids.oilLitres==oil&&
                    Math.Abs(SharedAudioSettings.MasterVolume-appliedVolumeDraft/100f)<.001f,
                    "separate native Settings Apply retains the same profile and pending refill resources");
                pendingVolumeDraft=appliedVolumeDraft<50?55:45;
                volumeDraft.value=pendingVolumeDraft;
                Check(shell.SettingsDirty&&Mathf.Abs(volumeDraft.value-pendingVolumeDraft)<.01f&&
                    game.ManualRefillPending&&game.Profile.cash==cash&&car.fluids.oilLitres==oil,
                    "an unsaved native Settings draft remains editable while the typed refill worker is pending");

            }
            finally
            {
                release.Set();SqliteStateStore.FailureInjection=priorFailureInjection;
            }
            FramePacingProbe.OverridePhase="typed-refill/native-oil-publication";
            float workerDeadline=Time.realtimeSinceStartup+8;
            while(!workerDone.IsSet&&Time.realtimeSinceStartup<workerDeadline)yield return null;
            Check(workerDone.IsSet,"typed refill SQLite worker exits the held-write callback before fixture cleanup");
            entered.Dispose();release.Dispose();workerDone.Dispose();
            float until=Time.realtimeSinceStartup+8;
            while(game.ManualRefillPending&&Time.realtimeSinceStartup<until)yield return null;
            FramePacingProbe.OverridePhase="typed-refill/native-publication-settings-draft";
            Check(!game.ManualRefillPending&&game.ManualRefillLastSucceeded&&game.Profile.cash<cash&&car.fluids.oilLitres>oil,
                "closed-view operation publishes once after durable success");
            Check(shell.SettingsDirty&&Mathf.Abs(shell.Root.Q<FloatField>("masterVolumeValue").value-pendingVolumeDraft)<.01f,
                "native unsaved Settings draft survives typed refill completion without being applied");
            yield return CaptureTypedRefillFixture("typed-refill-native-settings-draft");
            Check(game.Profile.driving.shifting!=priorShift,
                "affected refill publication preserves the preference draft/save made while the worker was pending");
            Check(game.Profile.economyReceipts.Count<=256&&game.Profile.economyReceipts.Count>0,
                "native completion retains the bounded business receipt window");
            yield return Click(input,"revertSettings");
            yield return Click(input,"navGarage");
            if(!shell.OwnedDetailsOpen)
            {
                shell.InvalidateOwnedGrid();shell.Refresh();yield return new WaitForSecondsRealtime(.2f);
                yield return Click(input,"ownedCar:"+carId);
            }
            yield return TypedRefillMaintenanceClick(input,"maintenanceOil");
            Check(shell.ModalOpen&&shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy&&
                TypedRefillActionCaptionVisible("dialogConfirm","Confirm"),
                "a fresh refill dialog after prior success can quote and confirm a distinct operation");
            yield return Click(input,"dialogCancel");

            FramePacingProbe.OverridePhase="typed-refill/native-coolant-quote";
            yield return TypedRefillMaintenanceClick(input,"maintenanceCoolant");
            slider=shell.Root.Q<Slider>("maintenanceQuantitySlider");cost=shell.Root.Q<Label>("maintenanceCost");
            Check(shell.ModalOpen&&slider!=null&&cost!=null&&cost.text.Contains("Total ")&&cost.text.Contains("Cash "),
                "coolant refill dialog quotes an explicit quantity and cost");
            slider.value=Mathf.Min(slider.highValue,Mathf.Max(.01f,(float)((slider.highValue-slider.lowValue)*.25f)));
            yield return new WaitForSecondsRealtime(.1f);
            int coolantCash=game.Profile.cash;long coolantCompletion=game.ManualRefillCompletion;
            double coolantBefore=car.fluids.coolantLitres,oilBeforeCoolant=car.fluids.oilLitres;
            FramePacingProbe.OverridePhase="typed-refill/native-coolant-confirm";
            yield return Click(input,"dialogConfirm");
            float coolantCommitDeadline=Time.realtimeSinceStartup+10;
            while(game.ManualRefillCompletion==coolantCompletion&&Time.realtimeSinceStartup<coolantCommitDeadline)yield return null;
            Check(game.ManualRefillCompletion>coolantCompletion&&game.ManualRefillLastSucceeded&&
                game.Profile.cash<coolantCash&&car.fluids.coolantLitres>coolantBefore&&car.fluids.oilLitres==oilBeforeCoolant,
                "native coolant confirmation commits coolant and cash while leaving oil unchanged");
            Check(!shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy&&TypedRefillActionCaptionVisible("dialogConfirm","Complete"),
                "completed native refill renders its disabled Complete caption above the shared button surface");
            yield return CaptureTypedRefillFixture("typed-refill-native-complete");
            yield return Click(input,"dialogCancel");
            game.Profile.driving.shifting=priorShift;
            Check(ProfileStore.TrySavePreferences(game.Profile,out var restoreError),"native verification restores the isolated profile's original driving preference: "+restoreError);
            SharedAudioSettings.SetMasterVolume(originalAppliedMaster,true);
            yield return TypedFluidRefillMultiFileSettingsOverlap(input,carId);
            FramePacingProbe.OverridePhase=null;
        }

        IEnumerator TypedFluidRefillMultiFileSettingsOverlap(WindowsKeyboardProbe input,string carId)
        {
            var originalDriver=game.settings.Copy();
            var originalUnits=SharedUnitSettings.Current.Copy();
            float originalMaster=SharedAudioSettings.MasterVolume;
            float originalOpponent=SharedAudioSettings.OpponentVolume;
            float originalEngine=SharedAudioSettings.EngineVolume,originalTires=SharedAudioSettings.TireVolume;
            float originalCompressor=SharedAudioSettings.CompressorNoise;
            Check(PersistNativeFluidCapacityFixture(carId,out var fixtureError),
                "separate multi-file overlap uses a fresh persisted/reloaded oil capacity fixture: "+fixtureError);
            yield return RefreshTypedOwnedCar(input,carId);
            yield return TypedRefillMaintenanceClick(input,"maintenanceOil");
            var slider=shell.Root.Q<Slider>("maintenanceQuantitySlider");
            slider.value=Mathf.Min(slider.highValue,Mathf.Max(.01f,(float)((slider.highValue-slider.lowValue)*.2f)));
            yield return new WaitForSecondsRealtime(.1f);
            var owner=game.Profile;var car=owner.cars.Find(c=>c.instanceId==carId);
            int cashBefore=owner.cash;double oilBefore=car.fluids.oilLitres;
            long revisionBefore=owner.revision,commitBefore=owner.storageCommit;
            byte[] drivingBefore=File.ReadAllBytes(DrivingPreferences.FilePath);
            byte[] unitsBefore=File.ReadAllBytes(SharedUnitSettings.FilePath);
            byte[] audioBefore=File.ReadAllBytes(SharedAudioSettings.FilePath);
            long completionBefore=game.ManualRefillCompletion;
            var priorFailure=SqliteStateStore.FailureInjection;
            var refillEntered=new ManualResetEventSlim(false);
            var refillRelease=new ManualResetEventSlim(false);
            var refillWorkerDone=new ManualResetEventSlim(false);
            SqliteStateStore.FailureInjection=label=>
            {
                if(label==null||!label.EndsWith(":before-commit",StringComparison.Ordinal))return;
                refillEntered.Set();
                try{if(!refillRelease.Wait(TimeSpan.FromSeconds(25)))throw new TimeoutException("Multi-file overlap refill release expired.");}
                finally{refillWorkerDone.Set();}
            };
            TaskCompletionSource<bool> checkpointFence=null;
            FieldInfo checkpointField=null;
            object previousCheckpoint=null;
            var expectedDriver=originalDriver.Copy();expectedDriver.optimalThermals=!originalDriver.optimalThermals;
            expectedDriver.simulationDifficulty=SimulationDifficulty.Custom;
            var expectedUnits=originalUnits.Copy();expectedUnits.speed=originalUnits.speed==SpeedUnit.MilesPerHour?SpeedUnit.KilometresPerHour:SpeedUnit.MilesPerHour;
            float savedMaster=originalMaster<.5f?.58f:.42f;
            try
            {
                FramePacingProbe.OverridePhase="typed-refill/native-settings-multifile-overlap-pending";
                yield return Click(input,"dialogConfirm");
                float deadline=Time.realtimeSinceStartup+5;
                while(!refillEntered.IsSet&&Time.realtimeSinceStartup<deadline)yield return null;
                Check(refillEntered.IsSet&&game.ManualRefillPending&&owner.revision==revisionBefore&&owner.storageCommit==commitBefore,
                    "second actual refill is held before SQLite COMMIT with original owner revision and commit");
                yield return Click(input,"modalClose");
                yield return Click(input,"settingsButton");
                yield return Click(input,"tabDifficulty");
                yield return RevealClick(input,"heatManagement");
                Check(shell.DraftDriver.HasSameValues(expectedDriver),"heat toggle captures the expected driving change and Custom preset");
                yield return Click(input,"tabUnits");
                yield return Click(input,originalUnits.speed==SpeedUnit.MilesPerHour?"speed0":"speed1");
                yield return Click(input,"tabSound");
                shell.Root.Q<FloatField>("masterVolumeValue").value=savedMaster*100f;
                yield return Click(input,"applySettings");
                Check(shell.ModalOpen,"actual confirmation contains driving, units and audio changes during a second held refill");
                checkpointField=typeof(RaceCheckpointStore).GetField("worker",BindingFlags.Static|BindingFlags.NonPublic);
                if(checkpointField==null)throw new InvalidOperationException("Could not capture the actual preference checkpoint worker fence.");
                previousCheckpoint=checkpointField.GetValue(null);
                checkpointFence=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                checkpointField.SetValue(null,checkpointFence.Task);
                yield return Click(input,"dialogApply");
                deadline=Time.realtimeSinceStartup+8;
                while((shell.Root.Q<Label>("settingsWriteStatus")==null||string.IsNullOrEmpty(shell.Root.Q<Label>("settingsWriteStatus").text))&&Time.realtimeSinceStartup<deadline)yield return null;
                var status=shell.Root.Q<Label>("settingsWriteStatus");
                Check(status!=null&&status.text.Length>0&&game.ManualRefillPending&&ReferenceEquals(game.Profile,owner)&&
                    owner.revision==revisionBefore&&owner.storageCommit==commitBefore&&
                    ExactBytesMatch(drivingBefore,File.ReadAllBytes(DrivingPreferences.FilePath))&&
                    ExactBytesMatch(unitsBefore,File.ReadAllBytes(SharedUnitSettings.FilePath))&&
                    ExactBytesMatch(audioBefore,File.ReadAllBytes(SharedAudioSettings.FilePath))&&
                    game.settings.HasSameValues(originalDriver)&&SharedUnitSettings.Current.speed==originalUnits.speed&&
                    SharedUnitSettings.Current.pressure==originalUnits.pressure&&SharedUnitSettings.Current.torque==originalUnits.torque&&
                    Math.Abs(SharedAudioSettings.MasterVolume-originalMaster)<.001f&&Math.Abs(SharedAudioSettings.OpponentVolume-originalOpponent)<.001f&&
                    Math.Abs(SharedAudioSettings.EngineVolume-originalEngine)<.001f&&Math.Abs(SharedAudioSettings.TireVolume-originalTires)<.001f&&
                    Math.Abs(SharedAudioSettings.CompressorNoise-originalCompressor)<.001f,
                    "fenced real multi-file GUI worker leaves all preference bytes and applied caches unchanged");

                refillRelease.Set();
                deadline=Time.realtimeSinceStartup+10;
                while(game.ManualRefillPending&&Time.realtimeSinceStartup<deadline)yield return null;
                long refilledRevision=owner.revision,refilledCommit=owner.storageCommit;
                int refilledCash=owner.cash;double refilledOil=car.fluids.oilLitres;
                Check(!game.ManualRefillPending&&game.ManualRefillLastSucceeded&&game.ManualRefillCompletion>completionBefore&&
                    ReferenceEquals(game.Profile,owner)&&refilledRevision>revisionBefore&&refilledCommit>commitBefore&&
                    refilledCash<cashBefore&&refilledOil>oilBefore,
                    "held SQLite refill durably advances the same owner's revision, commit, cash and oil before preference publication");
                Check(shell.Root.Q<Label>("settingsWriteStatus")!=null&&
                    ExactBytesMatch(drivingBefore,File.ReadAllBytes(DrivingPreferences.FilePath))&&
                    ExactBytesMatch(unitsBefore,File.ReadAllBytes(SharedUnitSettings.FilePath))&&
                    ExactBytesMatch(audioBefore,File.ReadAllBytes(SharedAudioSettings.FilePath))&&
                    game.settings.HasSameValues(originalDriver)&&SharedUnitSettings.Current.speed==originalUnits.speed&&
                    SharedUnitSettings.Current.pressure==originalUnits.pressure&&SharedUnitSettings.Current.torque==originalUnits.torque&&
                    Math.Abs(SharedAudioSettings.MasterVolume-originalMaster)<.001f&&Math.Abs(SharedAudioSettings.OpponentVolume-originalOpponent)<.001f&&
                    Math.Abs(SharedAudioSettings.EngineVolume-originalEngine)<.001f&&Math.Abs(SharedAudioSettings.TireVolume-originalTires)<.001f&&
                    Math.Abs(SharedAudioSettings.CompressorNoise-originalCompressor)<.001f,
                    "refill commit and publication leave the actual held Settings worker unapplied");

                checkpointFence.TrySetResult(true);
                deadline=Time.realtimeSinceStartup+10;
                while(shell.ModalOpen&&Time.realtimeSinceStartup<deadline)yield return null;
                SharedUnitSettings.Reload();SharedAudioSettings.Reload();
                var savedDriving=JsonUtility.FromJson<DrivingPreferences.Data>(File.ReadAllText(DrivingPreferences.FilePath,Encoding.UTF8));
                var savedUnits=JsonUtility.FromJson<UnitPreferences>(File.ReadAllText(SharedUnitSettings.FilePath,Encoding.UTF8));
                var savedAudio=JsonUtility.FromJson<AudioSettingsProof>(File.ReadAllText(SharedAudioSettings.FilePath,Encoding.UTF8));
                Check(!shell.ModalOpen&&ReferenceEquals(game.Profile,owner)&&owner.revision==refilledRevision&&owner.storageCommit==refilledCommit&&
                    owner.cash==refilledCash&&car.fluids.oilLitres==refilledOil&&
                    !ExactBytesMatch(drivingBefore,File.ReadAllBytes(DrivingPreferences.FilePath))&&
                    !ExactBytesMatch(unitsBefore,File.ReadAllBytes(SharedUnitSettings.FilePath))&&
                    !ExactBytesMatch(audioBefore,File.ReadAllBytes(SharedAudioSettings.FilePath))&&
                    savedDriving!=null&&savedDriving.driving.HasSameValues(expectedDriver)&&savedUnits!=null&&
                    savedUnits.speed==expectedUnits.speed&&savedUnits.pressure==expectedUnits.pressure&&savedUnits.torque==expectedUnits.torque&&
                    savedAudio!=null&&Math.Abs(savedAudio.masterVolume-savedMaster)<.001f&&Math.Abs(savedAudio.opponentVolume-originalOpponent)<.001f&&
                    game.settings.HasSameValues(expectedDriver)&&SharedUnitSettings.Current.speed==expectedUnits.speed&&
                    SharedUnitSettings.Current.pressure==expectedUnits.pressure&&SharedUnitSettings.Current.torque==expectedUnits.torque&&
                    Math.Abs(SharedAudioSettings.MasterVolume-savedMaster)<.001f&&
                    Math.Abs(SharedAudioSettings.OpponentVolume-originalOpponent)<.001f&&
                    Math.Abs(SharedAudioSettings.EngineVolume-originalEngine)<.001f&&Math.Abs(SharedAudioSettings.TireVolume-originalTires)<.001f&&
                    Math.Abs(SharedAudioSettings.CompressorNoise-originalCompressor)<.001f,
                    "released three-file Apply durably saves its confirmed fields while preserving the exact refill result and commit");
            }
            finally
            {
                refillRelease.Set();
                checkpointFence?.TrySetResult(true);
                if(checkpointField!=null)checkpointField.SetValue(null,previousCheckpoint);
                SqliteStateStore.FailureInjection=priorFailure;
            }
            float workerDeadline=Time.realtimeSinceStartup+8;
            while(!refillWorkerDone.IsSet&&Time.realtimeSinceStartup<workerDeadline)yield return null;
            Check(refillWorkerDone.IsSet,"second held SQLite worker leaves its commit fence before fixture cleanup");
            refillEntered.Dispose();refillRelease.Dispose();refillWorkerDone.Dispose();
            float preferenceDeadline=Time.realtimeSinceStartup+8;
            while(PreferenceWriteLease.IsHeld&&Time.realtimeSinceStartup<preferenceDeadline)yield return null;
            Check(!PreferenceWriteLease.IsHeld,"combined Settings worker releases its captured preference lease after settlement");
            game.Profile.driving=originalDriver.Copy();game.settings=game.Profile.driving;
            SharedUnitSettings.Set(originalUnits.speed,originalUnits.pressure,originalUnits.torque);
            SharedAudioSettings.SetMasterVolume(originalMaster,true);
            SharedAudioSettings.SetOpponentVolume(originalOpponent,true);
            Check(ProfileStore.TrySavePreferences(game.Profile,out var restoreError),"separate overlap fixture restores its scoped driving preference: "+restoreError);
        }

        static bool ExactBytesMatch(byte[] left,byte[] right)
        {
            if(left==null||right==null||left.Length!=right.Length)return false;
            for(int i=0;i<left.Length;i++)if(left[i]!=right[i])return false;
            return true;
        }
#endif
    }
}
