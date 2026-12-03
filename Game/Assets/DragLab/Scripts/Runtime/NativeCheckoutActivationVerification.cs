using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>Real Windows UI and schema-4 save activation checks for complete-cart checkout.</summary>
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        TypedCheckoutQuote NativeDisplayedCheckoutQuote()
        {
            var field=typeof(NativeMenuShell).GetField("nativeCheckoutQuote",BindingFlags.Instance|BindingFlags.NonPublic);
            if(field==null)throw new MissingFieldException(typeof(NativeMenuShell).FullName,"nativeCheckoutQuote");
            return field.GetValue(shell) as TypedCheckoutQuote;
        }

        IEnumerator WaitCheckout(Func<bool> condition,float seconds,string label)
        {
            float until=Time.realtimeSinceStartup+seconds;
            while(!condition()&&Time.realtimeSinceStartup<until)yield return null;
            Check(condition(),"bounded native checkout wait: "+label+"; state="+game.NativeCheckoutState+"; status="+game.NativeCheckoutStatus);
        }

        string[] NativeCheckoutDurableOwner()
        {
            using(var db=new SqliteNative(ProfileStore.FilePath,true))
            {
                var rows=db.Query("SELECT cash,revision FROM profile_economy WHERE singleton=1");
                if(rows.Count!=1)throw new InvalidDataException("S07 native checkout could not read the durable economy row.");
                return new[]{rows[0][0],rows[0][1],db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'"),
                    db.Scalar("SELECT value FROM state_meta WHERE name='reset_generation'")};
            }
        }

        int NativeCheckoutReceiptCount(string operationId)
        {
            using(var db=new SqliteNative(ProfileStore.FilePath,true))
                return int.Parse(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE operation_id=?",operationId),System.Globalization.CultureInfo.InvariantCulture);
        }

        CheckoutReceiptResultBody NativeCheckoutReceipt(string operationId)
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true);
            var result = db.QueryValues("SELECT value_blob FROM cart_checkout_results WHERE operation_id=?",
                CheckoutReceiptResultCodec.MaximumBytes, operationId).Single();
            return CheckoutReceiptResultCodec.Decode((byte[])result[0]);
        }

        IEnumerator PrepareNativeCheckoutBasket(WindowsKeyboardProbe input)
        {
            var profile=game.Profile;var car=profile.SelectedCar;
            if(car==null)throw new InvalidOperationException("S07 native checkout needs the selected owned car.");
            var candidate=profile.inventory.market.parts
                .SelectMany(stock=>stock.definitions.Select(id=>new{Stock=stock,Definition=profile.catalog.Find(id)}))
                .FirstOrDefault(row=>row.Definition!=null&&row.Definition.price>=40&&row.Stock.units>=0&&
                    row.Definition.reputationRequired<=profile.reputation&&profile.catalog.Fits(profile.catalog.Spec(car.vehicleId),row.Definition)&&
                    row.Definition.category!=PartCategory.CylinderBlock&&PartsMarket.Count(profile,car,row.Definition)==1);
            if(candidate==null)throw new InvalidOperationException("S07 fixture has no fitting new stock product for a mixed-stock/express checkout.");
            candidate.Stock.units=1;
            candidate.Stock.initialUnits=Math.Max(1,candidate.Stock.initialUnits);
            candidate.Stock.discovered=true;
            profile.cash=Math.Max(profile.cash,20000);
            game.ClearNativeCart();
            game.StageNativePurchase(candidate.Definition.id,null,2,false);
            Check(game.CartLines.Count==1&&game.CartLines[0].definitionId==candidate.Definition.id&&game.CartCount==2,
                "native checkout fixture stages two real new-stock units for one available and one express unit");
            CartReservations.Capture(profile,car.instanceId,game.CartLines);
            Check(ProfileStore.TrySave(profile),"mixed-stock/express cart fixture is durably saved in the isolated schema-4 slot / "+ProfileStore.Status);
            if(!shell.CartPageOpen)
            {
                if(game.ScreenName!="Parts")yield return Click(input,"navBuild");
                yield return Click(input,"partsCart");
            }
            if(!shell.CartPageOpen)throw new InvalidOperationException("S07 native cart page did not open through the existing Parts UI.");
            yield return new WaitForSecondsRealtime(.25f);
        }

        IEnumerator TypedCheckoutActivationChecks(WindowsKeyboardProbe input)
        {
            if(!game.UsesTypedNativeCheckout)throw new InvalidOperationException("S07 typed checkout activation requires the selected schema-4 save.");
            var oldFailure=SqliteStateStore.FailureInjection;
            string oldPhase=FramePacingProbe.OverridePhase;
            int beforeFaults=0,afterFaults=0;
            var beforeEntered=new ManualResetEventSlim(false);var releaseBefore=new ManualResetEventSlim(false);
            string firstId=null,retryId=null,secondId=null;
            try
            {
                yield return PrepareNativeCheckoutBasket(input);
                FramePacingProbe.OverridePhase="native-checkout/precommit-confirm";
                yield return Click(input,"cartCheckout");
                var firstQuote=NativeDisplayedCheckoutQuote();
                if(firstQuote==null)throw new InvalidOperationException("S07 native confirmation did not retain the typed checkout quote.");
                firstId=firstQuote.Terms.QuoteId;
                Check(firstQuote.DeliveryFee>0&&shell.Root.Q<Label>("nativeCheckoutStatus")!=null,
                    "native confirmation displays the typed quote and mixed-stock express fee");
                yield return Capture("native-checkout-confirmation");

                SqliteStateStore.FailureInjection=stage=>{
                    if(stage=="checkout:before-commit"&&Interlocked.Increment(ref beforeFaults)==1){beforeEntered.Set();if(!releaseBefore.Wait(TimeSpan.FromSeconds(20)))throw new TimeoutException("S07 pre-commit gate expired.");throw new IOException("S07 injected definite pre-commit checkout failure.");}
                };
                yield return Click(input,"dialogConfirm");
                yield return WaitCheckout(()=>beforeEntered.IsSet,8,"real SQLite worker reaches the held pre-commit boundary");
                Check(game.NativeCheckoutBlocksMutation&&game.CartCount==2&&shell.ModalOpen&&
                    shell.Root.Q<Button>("dialogConfirm").enabledInHierarchy==false&&
                    shell.Root.Q<Button>("dialogCancel").enabledInHierarchy==false&&
                    shell.Root.Q<Button>("modalClose").enabledInHierarchy==false,
                    "held pre-commit disables confirmation, Cancel and X and keeps cart mutations fenced");
                game.ClearNativeCart();
                Check(game.CartCount==2,"programmatic cart-clear action is also fenced during the retained save");
                input.Key(0x1B,true);yield return null;input.Key(0x1B,false);yield return new WaitForSecondsRealtime(.15f);
                Check(shell.ModalOpen&&game.NativeCheckoutBlocksMutation,"Escape cannot dismiss an admitted checkout while its save is pending");
                FramePacingProbe.OverridePhase="native-checkout/precommit-pending-review";
                yield return Capture("native-checkout-precommit-pending");
                releaseBefore.Set();
                yield return WaitCheckout(()=>game.NativeCheckoutState.ToString()=="Failed",10,"definite pre-commit rollback reaches review state");
                SqliteStateStore.FailureInjection=oldFailure;
                var failedOwner=NativeCheckoutDurableOwner();
                Check(beforeFaults==1&&game.CartCount==2&&game.Profile.cash.ToString(System.Globalization.CultureInfo.InvariantCulture)==failedOwner[0]&&
                    NativeCheckoutReceiptCount(firstId)==0,
                    "pre-commit rollback leaves the cart payable and records no operation receipt");
                yield return Capture("native-checkout-precommit-failed");
                FramePacingProbe.OverridePhase="native-checkout/review-after-precommit";
                yield return Click(input,"dialogConfirm");
                var retryQuote=NativeDisplayedCheckoutQuote();
                if(retryQuote==null)throw new InvalidOperationException("Review cart did not issue a fresh native checkout quote.");
                retryId=retryQuote.Terms.QuoteId;
                Check(game.NativeCheckoutState.ToString()=="Idle"||game.NativeCheckoutState.ToString()=="Failed",
                    "Review cart replaces the failed intent with a fresh confirmation");
                if(!shell.ModalOpen)yield return Click(input,"cartCheckout");
                if(shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy!=false)
                    yield return Click(input,"dialogConfirm");
                yield return WaitCheckout(()=>game.NativeCheckoutState.ToString()=="Succeeded",15,"freshly reviewed checkout publishes once");
                var firstDurable=NativeCheckoutDurableOwner();
                Check(game.CartCount==0&&NativeCheckoutReceiptCount(firstId)==0&&NativeCheckoutReceiptCount(retryId)==1&&
                    int.Parse(firstDurable[0],System.Globalization.CultureInfo.InvariantCulture)==game.Profile.cash&&
                    long.Parse(firstDurable[1],System.Globalization.CultureInfo.InvariantCulture)==game.Profile.revision&&
                    long.Parse(firstDurable[2],System.Globalization.CultureInfo.InvariantCulture)==game.Profile.storageCommit,
                    "reviewed retry has one durable owner transition matching published cash/revision/commit");
                var paid = NativeCheckoutReceipt(retryId);
                var line = paid.Lines.Single();
                Check(line.LocalUnits+line.HeldUnits==1&&line.ExpressUnits==1&&line.Acquired.Count==2&&line.Fee==retryQuote.DeliveryFee&&
                    paid.CashBefore-paid.CashAfter==retryQuote.Terms.NetTotal&&paid.HoldDisposition==CheckoutReceiptHoldDisposition.Released,
                    "durable payment consumes one stocked unit and charges express only for the missing unit");
                yield return Capture("native-checkout-first-success");

                // A second real checkout loses only the post-COMMIT delivery acknowledgement.
                yield return PrepareNativeCheckoutBasket(input);
                int secondCashBefore=game.Profile.cash;
                FramePacingProbe.OverridePhase="native-checkout/after-commit-confirm";
                yield return Click(input,"cartCheckout");
                var secondQuote=NativeDisplayedCheckoutQuote();
                if(secondQuote==null)throw new InvalidOperationException("S07 second native confirmation lost its typed quote.");
                secondId=secondQuote.Terms.QuoteId;
                SqliteStateStore.FailureInjection=stage=>{if(stage=="checkout:after-commit"&&Interlocked.Increment(ref afterFaults)==1)throw new IOException("S07 injected lost post-commit acknowledgement.");};
                yield return Click(input,"dialogConfirm");
                yield return WaitCheckout(()=>game.NativeCheckoutState.ToString()=="CheckSave",15,"durable checkout reaches explicit Check save state");
                var committed=NativeCheckoutDurableOwner();int durableCash=int.Parse(committed[0],System.Globalization.CultureInfo.InvariantCulture);
                Check(afterFaults==1&&NativeCheckoutReceiptCount(secondId)==1&&game.CartCount==2&&game.NativeCheckoutBlocksMutation,
                    "lost acknowledgement leaves the exact checkout receipt durable while the live basket stays retained");
                Check(game.Profile.cash==secondCashBefore&&durableCash==checked(secondCashBefore-secondQuote.Terms.NetTotal),
                    "ambiguous result does not publish a speculative or duplicate debit before checking the save");
                yield return Capture("native-checkout-check-save");
                var staleOwner=game.Profile;
                int durablePaidBalance=durableCash;
                staleOwner.cash=checked(staleOwner.cash+1);
                Check(game.Profile==staleOwner&&game.Profile.cash!=durablePaidBalance,
                    "controlled recovery fixture changes only the retained live owner after the durable commit");
                FramePacingProbe.OverridePhase="native-checkout/check-save-reconcile";
                yield return Click(input,"dialogConfirm");
                yield return WaitCheckout(()=>game.NativeCheckoutState.ToString()=="Recover",15,"Check save retains the durable result when the live owner changed");
                Check(game.Profile==staleOwner&&NativeCheckoutReceiptCount(secondId)==1,
                    "failed publication keeps the conflicting owner object fenced with its original durable receipt");
                yield return Capture("native-checkout-recovery-required");
                FramePacingProbe.OverridePhase="native-checkout/controlled-recovery";
                yield return Click(input,"dialogConfirm");
                yield return WaitCheckout(()=>game.NativeCheckoutState.ToString()=="Succeeded",15,"Recover reloads the exact durable checkout owner");
                var reopened=NativeCheckoutDurableOwner();
                Check(game.Profile!=staleOwner&&game.CartCount==0&&NativeCheckoutReceiptCount(secondId)==1&&
                    int.Parse(reopened[0],System.Globalization.CultureInfo.InvariantCulture)==game.Profile.cash&&
                    game.Profile.cash==durablePaidBalance&&
                    long.Parse(reopened[1],System.Globalization.CultureInfo.InvariantCulture)==game.Profile.revision&&
                    long.Parse(reopened[2],System.Globalization.CultureInfo.InvariantCulture)==game.Profile.storageCommit,
                    "controlled recovery reopens the exact paid balance and owner versions with one receipt");
                yield return Capture("native-checkout-recovered-success");
                if(shell.ModalOpen)yield return Click(input,"dialogCancel");
                if(!shell.CartPageOpen)yield return Click(input,"partsCart");
                yield return new WaitForSecondsRealtime(.2f);
                FramePacingProbe.OverridePhase="native-checkout/post-success-navigation";
                yield return Click(input,"cartInventory");
                Check(!shell.CartPageOpen&&!game.NativeCheckoutBlocksMutation&&game.NativeCheckoutState.ToString()=="Succeeded",
                    "successful receipt permits subsequent native inventory navigation");
                yield return Capture("native-checkout-post-navigation");
            }
            finally
            {
                SqliteStateStore.FailureInjection=oldFailure;
                releaseBefore.Set();beforeEntered.Dispose();releaseBefore.Dispose();
                FramePacingProbe.OverridePhase=oldPhase;
            }
        }
#endif
    }
}
