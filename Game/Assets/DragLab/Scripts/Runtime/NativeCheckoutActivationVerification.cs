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
            => CheckoutReceiptResultCodec.Decode(NativeCheckoutReceiptBytes(operationId));

        byte[] NativeCheckoutReceiptBytes(string operationId)
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true);
            return (byte[])db.QueryValues("SELECT value_blob FROM cart_checkout_results WHERE operation_id=?",
                CheckoutReceiptResultCodec.MaximumBytes, operationId).Single()[0];
        }

        (string Digest, int EconomyReceipts, int TypedReceipts) NativeCheckoutDatabaseProof()
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true);
            return (db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'"),
                int.Parse(db.Scalar("SELECT COUNT(*) FROM economy_receipts"), System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(db.Scalar("SELECT COUNT(*) FROM cart_checkout_results"), System.Globalization.CultureInfo.InvariantCulture));
        }

        IEnumerator PrepareNativeCheckoutBasket(WindowsKeyboardProbe input, string excludedDefinitionId = null, int minimumCash = 20000)
        {
            var profile=game.Profile;var car=profile.SelectedCar;
            if(car==null)throw new InvalidOperationException("S07 native checkout needs the selected owned car.");
            var candidate=profile.inventory.market.parts
                .SelectMany(stock=>stock.definitions.Select(id=>new{Stock=stock,Definition=profile.catalog.Find(id)}))
                .FirstOrDefault(row=>row.Definition!=null&&row.Definition.price>=40&&row.Stock.units>=0&&
                    row.Definition.reputationRequired<=profile.reputation&&profile.catalog.Fits(profile.catalog.Spec(car.vehicleId),row.Definition)&&
                    (excludedDefinitionId==null||!row.Stock.definitions.Contains(excludedDefinitionId))&&
                    row.Definition.category!=PartCategory.CylinderBlock&&PartsMarket.Count(profile,car,row.Definition)==1);
            if(candidate==null)throw new InvalidOperationException("S07 fixture has no fitting new stock product for a mixed-stock/express checkout.");
            candidate.Stock.units=1;
            candidate.Stock.initialUnits=Math.Max(1,candidate.Stock.initialUnits);
            candidate.Stock.discovered=true;
            profile.cash=Math.Max(profile.cash,minimumCash);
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

        IEnumerator TypedCheckoutWorkshopInteropChecks(WindowsKeyboardProbe input)
        {
            if(!game.UsesTypedNativeCheckout)
                throw new InvalidOperationException("S07 checkout/workshop interoperability requires the selected schema-4 save.");
            if(game.Profile?.SelectedCar==null||game.Profile.cash<0)
                throw new InvalidOperationException("S07 checkout/workshop fixture requires a valid selected car and economy owner.");

            var profile=game.Profile;
            var receiver=profile.SelectedCar;
            string receiverId=receiver.instanceId;
            string oldEngineId=receiver.engineAssemblyId;
            double oldOil=receiver.fluids.oilLitres,oldCoolant=receiver.fluids.coolantLitres;
            var vehicle=game.vehicles.FirstOrDefault(candidate=>candidate.spec.id==receiver.vehicleId);
            if(vehicle==null)throw new InvalidOperationException("S07 checkout/workshop fixture has no same-model vehicle definition.");
            VehicleCollection.Buy(profile,profile.catalog,new VehicleOffer
                {model=vehicle.spec.id,price=1,reputation=0,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
            profile.selectedOwnedVehicleId=receiverId;
            var donor=profile.cars.Last();
            string donorEngineId=donor.engineAssemblyId;
            donor.fluids.oilLitres=Math.Min(2,donor.fluids.oilLitres);
            donor.fluids.coolantLitres=Math.Min(3,donor.fluids.coolantLitres);
            var piston=profile.parts.FirstOrDefault(part=>part.ownerId==donorEngineId&&
                profile.catalog.Find(part.definitionId).category==PartCategory.Pistons);
            if(piston?.condition.elements==null||piston.condition.elements.Length==0)
                throw new InvalidOperationException("S07 donor engine does not expose a piston member for retained-condition verification.");
            var wornMember=piston.condition.elements[0];
            wornMember.health=.6f;
            wornMember.fault=ElementFault.CompressionLeak;
            wornMember.severity=.2f;
            EngineElementService.RefreshAggregate(piston.condition);
            string donorPartId=piston.instanceId,donorMemberId=wornMember.id;
            double donorOil=donor.fluids.oilLitres,donorCoolant=donor.fluids.coolantLitres;
            AssemblyOperations.Detach(profile,donor.instanceId);
            AssemblyOperations.Rename(profile,donorEngineId,"S07 interop donor");
            profile.revision++;
            MechanicsOwnership.Ensure(profile,profile.catalog);
            Check(ProfileStore.TrySave(profile),"Named worn donor assembly is saved to the current schema-4 owner.");
            var setup=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,profile.catalog).LoadedProfile;
            Check(setup!=null&&setup.selectedOwnedVehicleId==receiverId&&setup.cars.Find(car=>car.instanceId==receiverId).engineAssemblyId==oldEngineId&&
                setup.engines.Find(engine=>engine.instanceId==donorEngineId).parentVehicleId==""&&
                setup.engines.Find(engine=>engine.instanceId==donorEngineId).customName=="S07 interop donor"&&
                setup.engines.Find(engine=>engine.instanceId==donorEngineId).fluids.oilLitres==donorOil&&
                setup.engines.Find(engine=>engine.instanceId==donorEngineId).fluids.coolantLitres==donorCoolant&&
                setup.parts.Find(part=>part.instanceId==donorPartId).condition.elements.Any(member=>member.id==donorMemberId&&
                    member.health==.6f&&member.fault==ElementFault.CompressionLeak&&member.severity==.2f),
                "Strict schema-4 reopen retains the named donor, fluid quantities and exact worn piston identity.");

            yield return PrepareNativeCheckoutBasket(input);
            string firstDefinitionId=game.CartLines.Single().definitionId;
            int firstUnits=game.Profile.inventory.market.parts.Single(stock=>stock.definitions.Contains(firstDefinitionId)).units;
            int firstCashBefore=game.Profile.cash;
            long firstRevision=game.Profile.revision,firstCommit=game.Profile.storageCommit;
            yield return Click(input,"cartCheckout");
            var firstQuote=NativeDisplayedCheckoutQuote();
            if(firstQuote==null)throw new InvalidOperationException("S07 interoperability checkout did not retain its typed quote.");
            string firstOperationId=firstQuote.Terms.QuoteId;
            yield return Click(input,"dialogConfirm");
            yield return WaitCheckout(()=>game.NativeCheckoutState==NativeCartCheckoutState.Succeeded&&game.CartCount==0,15,
                "first typed checkout succeeds before engine workshop swap");
            var firstResult=NativeCheckoutReceipt(firstOperationId);
            byte[] firstResultBytes=NativeCheckoutReceiptBytes(firstOperationId);
            var firstDurable=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            Check(firstResult.CashBefore==firstCashBefore&&firstResult.CashAfter==game.Profile.cash&&
                firstResult.CashAfter==firstCashBefore-firstQuote.Terms.NetTotal&&
                firstDurable.LoadedProfile.revision==firstRevision+1&&firstDurable.Commit==firstCommit+1&&
                firstResult.Lines.Count==1&&firstResult.Lines[0].LocalUnits+firstResult.Lines[0].HeldUnits==1&&
                firstResult.Lines[0].ExpressUnits==1&&
                firstResult.Lines[0].Acquired.Count==2&&firstResult.HoldDisposition==CheckoutReceiptHoldDisposition.Released&&
                firstDurable.Commit==game.Profile.storageCommit&&firstDurable.LoadedProfile.cash==game.Profile.cash&&
                NativeCheckoutReceiptCount(firstOperationId)==1&&
                firstDurable.LoadedProfile.inventory.market.parts.Single(stock=>stock.definitions.Contains(firstDefinitionId)).units==firstUnits-1,
                "First schema-4 checkout records one mixed local/express payment, two acquired IDs and its released hold.");

            yield return PrepareNativeCheckoutBasket(input,firstDefinitionId,0);
            string secondDefinitionId=game.CartLines.Single().definitionId;
            var secondStock=game.Profile.inventory.market.parts.Single(stock=>stock.definitions.Contains(secondDefinitionId));
            Check(secondDefinitionId!=firstDefinitionId&&secondStock.units==1&&game.CartCount==2&&
                CartReservations.Matches(game.Profile,receiverId,game.CartLines)&&
                game.Profile.inventory.cart.supply.Sum(entry=>entry.units)==1&&
                game.Profile.inventory.cart.supply.Single().definitionId==secondDefinitionId,
                "Distinct one-local/one-express stock is reserved for the combined engine-swap cart.");
            var durableBefore=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            var liveBefore=game.Profile;
            var proofBefore=NativeCheckoutDatabaseProof();
            Check(!string.IsNullOrEmpty(proofBefore.Digest)&&proofBefore.TypedReceipts==1&&
                CartReservations.Matches(durableBefore.LoadedProfile,receiverId,game.CartLines)&&
                firstResultBytes.SequenceEqual(NativeCheckoutReceiptBytes(firstOperationId)),
                "The durable swap baseline contains the reserved basket and the unchanged typed receipt.");
            int cashBeforeSwap=game.Profile.cash;
            long revisionBeforeSwap=game.Profile.revision,commitBeforeSwap=durableBefore.Commit;
            int secondStockBefore=durableBefore.LoadedProfile.inventory.market.parts
                .Single(stock=>stock.definitions.Contains(secondDefinitionId)).units;
            var existingPartIds=new System.Collections.Generic.HashSet<string>(
                durableBefore.LoadedProfile.parts.Select(part=>part.instanceId),StringComparer.Ordinal);
            int cartTotal=game.NativeCartTotal();

            if(shell.CartPageOpen)yield return Click(input,"cartBack");
            yield return Click(input,"partsEngines");
            yield return PartEngineClick(input,"engineCard:"+donorEngineId);
            yield return Click(input,"engineSwap");
            yield return PartDialogClick(input,"engineSwapTarget:"+receiverId);
            Check(shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy==true&&shell.ModalOpen,
                "Native swap preview accepts the typed cart and selected receiver.");

            int injectedFailures=0;
            var oldFailure=SqliteStateStore.FailureInjection;
            try
            {
                SqliteStateStore.FailureInjection=stage=>{
                    if(stage=="checkout:before-commit"&&System.Threading.Interlocked.Increment(ref injectedFailures)==1)
                        throw new IOException("S07 combined engine-swap pre-commit failure.");
                };
                yield return Click(input,"dialogConfirm");
                yield return WaitCheckout(()=>game.NativeCheckoutState==NativeCartCheckoutState.Failed,30,"combined swap rollback");
            }
            finally
            {
                SqliteStateStore.FailureInjection=oldFailure;
            }
            var failedDurable=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            Check(injectedFailures==1&&shell.ModalOpen&&ReferenceEquals(game.Profile,liveBefore)&&game.Profile.SelectedCar.engineAssemblyId==oldEngineId&&
                game.Profile.revision==revisionBeforeSwap&&game.Profile.cash==cashBeforeSwap&&game.CartCount==2&&
                CartReservations.Matches(game.Profile,receiverId,game.CartLines)&&
                failedDurable.Commit==commitBeforeSwap&&failedDurable.LoadedProfile.cash==cashBeforeSwap&&
                failedDurable.LoadedProfile.cars.Find(car=>car.instanceId==receiverId).engineAssemblyId==oldEngineId&&
                failedDurable.LoadedProfile.engines.Find(engine=>engine.instanceId==donorEngineId).parentVehicleId==""&&
                failedDurable.LoadedProfile.inventory.market.parts.Single(stock=>stock.definitions.Contains(secondDefinitionId)).units==secondStockBefore&&
                NativeCheckoutDatabaseProof()==proofBefore&&NativeCheckoutReceiptBytes(firstOperationId).SequenceEqual(firstResultBytes),
                "Injected real SQLite pre-commit failure preserves the cart, engine bindings, stock, first receipt and durable owner.");

            yield return Click(input,"dialogCancel");
            yield return Click(input,"engineSwap");
            yield return PartDialogClick(input,"engineSwapTarget:"+receiverId);
            Check(shell.Root.Q<Button>("dialogConfirm")?.enabledInHierarchy==true&&game.NativeCartTotal()==cartTotal,
                "Fresh engine-swap preview retains the unchanged reserved cart total.");
            yield return Click(input,"dialogConfirm");
            yield return WaitCheckout(()=>game.NativeCheckoutState==NativeCartCheckoutState.Succeeded,30,"combined swap publication");

            var after=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            var saved=after.LoadedProfile;
            var installed=saved.engines.Find(engine=>engine.instanceId==donorEngineId);
            var displaced=saved.engines.Find(engine=>engine.instanceId==oldEngineId);
            var installedPiston=saved.parts.Find(part=>part.instanceId==donorPartId);
            var newParts=saved.parts.Where(part=>part.definitionId==secondDefinitionId&&!existingPartIds.Contains(part.instanceId)).ToArray();
            byte[] firstBytesAfter=NativeCheckoutReceiptBytes(firstOperationId);
            string[] firstAcquiredIds=firstResult.Lines.SelectMany(line=>line.Acquired).ToArray();
            string[] latestReceipt;
            using(var db=new SqliteNative(ProfileStore.FilePath,true))
                latestReceipt=db.Query("SELECT operation,target,revision,cash_before,cash_after FROM economy_receipts ORDER BY receipt_order DESC LIMIT 1").Single();
            var proofAfter=NativeCheckoutDatabaseProof();
            Check(after.Commit==commitBeforeSwap+1&&saved.revision==revisionBeforeSwap+1&&saved.cash==cashBeforeSwap-cartTotal&&
                game.Profile.cash==saved.cash&&game.Profile.revision==saved.revision&&game.Profile.storageCommit==after.Commit&&
                game.CartCount==0&&saved.SelectedCar.instanceId==receiverId,
                "Combined commit publishes exactly one durable owner revision and one cart debit.");
            Check(saved.SelectedCar.engineAssemblyId==donorEngineId&&installed.parentVehicleId==receiverId&&installed.customName=="S07 interop donor"&&
                displaced.parentVehicleId==""&&saved.parts.Count(part=>part.instanceId==donorPartId)==1&&
                installedPiston.ownerId==donorEngineId&&installedPiston.condition.elements.Any(member=>member.id==donorMemberId&&
                    member.health==.6f&&member.fault==ElementFault.CompressionLeak&&member.severity==.2f)&&saved.SelectedCar.fluids.oilLitres==donorOil&&
                saved.SelectedCar.fluids.coolantLitres==donorCoolant&&
                displaced.fluids.oilLitres==oldOil&&displaced.fluids.coolantLitres==oldCoolant,
                "Reopen retains both engine identities, the donor piston fault and the fluids of both assemblies.");
            Check(saved.inventory.market.parts.Single(stock=>stock.definitions.Contains(secondDefinitionId)).units==secondStockBefore-1&&
                saved.inventory.market.parts.Single(stock=>stock.definitions.Contains(firstDefinitionId)).units==firstUnits-1&&
                newParts.Length==2&&newParts.All(part=>part.location==PartLocation.Inventory)&&
                newParts.Select(part=>part.instanceId).Distinct(StringComparer.Ordinal).Count()==2&&
                firstAcquiredIds.Length==2&&firstAcquiredIds.Distinct(StringComparer.Ordinal).Count()==2&&
                firstAcquiredIds.All(id=>saved.parts.Any(part=>part.instanceId==id&&
                    part.definitionId==firstDefinitionId&&part.location==PartLocation.Inventory)),
                "Reopened stock and the four distinct acquired inventory identities match both baskets.");
            var culture=System.Globalization.CultureInfo.InvariantCulture;
            Check(latestReceipt.SequenceEqual(new[]{"Parts cart",receiverId,saved.revision.ToString(culture),
                    cashBeforeSwap.ToString(culture),saved.cash.ToString(culture)})&&
                proofAfter.EconomyReceipts==proofBefore.EconomyReceipts+1&&proofAfter.TypedReceipts==proofBefore.TypedReceipts+1&&
                firstResultBytes.SequenceEqual(firstBytesAfter),
                "The combined command records one typed swap and one ordered economy receipt and preserves the earlier checkout bytes.");
            Check(saved.inventory.cart==null&&game.Profile.inventory.cart==null&&MechanicsOwnership.Validate(saved,saved.catalog)==null,
                "Reopened combined owner has released all cart holds and valid exclusive engine ownership.");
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
