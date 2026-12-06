using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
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
        IEnumerator MemberInstallationOnlyChecks(WindowsKeyboardProbe input)
        {
            if (!game.UsesTypedNativeCheckout)
                throw new InvalidOperationException("S09b member commands require the selected schema-4 save.");
            var initial=game.Profile;
            var car=initial.SelectedCar;
            if(car==null||string.IsNullOrEmpty(car.engineAssemblyId))
                throw new InvalidOperationException("S09b fixture requires the actual starter car and fitted engine.");

            string carId=car.instanceId;
            var piston=initial.parts.Single(part=>part.instanceId==car.installed.slots.Single(slot=>slot.slot==PartCategory.Pistons.ToString()).partInstanceId);
            var tirePack=initial.parts.Single(part=>part.instanceId==car.installed.slots.Single(slot=>slot.slot==PartCategory.Tires.ToString()).partInstanceId);
            var targetPiston=piston.condition.elements.OfType<PistonElement>().Single(element=>element.cylinder==0);
            string pistonPosition=targetPiston.id;
            string pistonRole=targetPiston.role;
            string pistonDefinition=piston.definitionId;
            string tireDefinition=tirePack.definitionId;
            string selectedUnitId=null, secondUnitId=null;
            Check(game.CommitParts(initial.revision,profile=>{
                profile.cash=Math.Max(profile.cash,100000);
                var selected=InventoryUnits.Buy(profile,carId,pistonDefinition,pistonRole);selected.element.health=.62f;selected.element.fault=ElementFault.CompressionLeak;selected.element.severity=.35f;selectedUnitId=selected.element.id;
                var second=InventoryUnits.Buy(profile,carId,pistonDefinition,pistonRole);second.element.health=.77f;secondUnitId=second.element.id;
                var tireA=InventoryUnits.Buy(profile,carId,tireDefinition,"tire");tireA.tire.health=.73f;tireA.tire.consumedLife=.27f;tireA.tire.distanceM=12345;
                var tireB=InventoryUnits.Buy(profile,carId,tireDefinition,"tire");tireB.tire.health=.68f;tireB.tire.consumedLife=.32f;tireB.tire.distanceM=23456;
                var installed=profile.parts.Single(part=>part.instanceId==piston.instanceId);installed.condition.elements.First(element=>element.id==pistonPosition).health=.4f;EngineElementService.RefreshAggregate(installed.condition);
            }),"Verification setup creates two exact piston members and two stored tires through domain operations.");

            var seeded=game.Profile;
            var pistonUnits=seeded.looseEngineElements.Where(unit=>unit.definitionId==pistonDefinition&&unit.element.role==pistonRole).ToArray();
            Check(pistonUnits.Any(unit=>unit.element.id==selectedUnitId&&unit.element.health==.62f)&&pistonUnits.Any(unit=>unit.element.id==secondUnitId),
                "Selected piston and untouched same-role spare have distinct real identities and retained wear.");
            var durableSeed=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,seeded.catalog);
            Check(durableSeed.LoadedProfile.looseEngineElements.Any(unit=>unit.element.id==selectedUnitId)&&
                  durableSeed.LoadedProfile.looseEngineElements.Any(unit=>unit.element.id==secondUnitId),
                "Member-command fixture setup is saved and reopens before the tested command.");

            // Installed piston replacement: first force a definite rollback, then retry
            // the same reviewed identity. The second attempt commits but loses its first
            // acknowledgement; the explicit Check save action reconciles it.
            yield return Click(input,"navBuild");
            yield return Click(input,"partsSource:Inventory");
            yield return WaitParts();
            var entry=shell.PartBrowser.Entries.FirstOrDefault(candidate=>candidate.Source=="Owned"&&candidate.AssetId==selectedUnitId);
            Check(entry!=null,"Parts inventory exposes the exact seeded loose piston member.");
            if(entry==null)yield break;
            shell.ScrollToPart(entry.Id);yield return new WaitForSecondsRealtime(.1f);
            yield return Click(input,"partCard:"+entry.Id);
            yield return WaitParts();
            yield return Click(input,"partPosition");
            string targetPositionButton="partUnitPosition:"+shell.PartBrowser.PositionLabel(game.Profile,entry,pistonPosition);
            Check(shell.ModalOpen&&shell.Root.Q<Label>("modalTitle").text=="Replacement position"&&shell.Root.Q<Button>(targetPositionButton)!=null,
                "Owned piston detail exposes the exact installed piston position through the native PartBrowser frame.");
            yield return Click(input,targetPositionButton);
            yield return Click(input,"dialogApply");
            yield return WaitParts();
            Check(entry.Position==pistonPosition,"The reviewed PartBrowser position resolves to the requested piston member ID.");
            yield return Click(input,"partPlanInstall");
            Check(shell.ModalOpen&&shell.Root.Q<Label>("modalTitle").text=="Install unit?"&&shell.Root.Q<Button>("dialogInstall")!=null,
                "Owned piston uses its real direct Install unit? confirmation.");
            long baselineCommit=durableSeed.Commit;
            int cashBefore=game.Profile.cash;long clockBefore=game.Profile.lastEconomyUtcTicks;
            string receiptBefore=InventoryMoveReceiptFacts(game.Profile);
            string originalTarget=JsonUtility.ToJson(game.Profile.parts.Single(part=>part.instanceId==piston.instanceId).condition);
            var looseOrderBefore=game.Profile.looseEngineElements.Select(unit=>unit.element.id).ToArray();
            int beforeFaults=0,afterFaults=0,reconcileFaults=0;
            var priorFailure=SqliteStateStore.FailureInjection;
            using var entered=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            try{
                SqliteStateStore.FailureInjection=stage=>
                {
                    if(stage!="member-install:before-commit"||++beforeFaults!=1)return;
                    entered.Set();
                    if(!release.Wait(TimeSpan.FromSeconds(15)))throw new IOException("S09b member-install worker wait expired.");
                    throw new IOException("S09b injected member-install rollback.");
                };
                yield return Click(input,"dialogInstall");
                float pendingDeadline=Time.realtimeSinceStartup+10f;
                while(!entered.IsSet&&Time.realtimeSinceStartup<pendingDeadline)yield return null;
                int frame=Time.frameCount;
                for(int i=0;i<3;i++)yield return null;
                Check(entered.IsSet&&Time.frameCount>=frame+3&&game.NativeInventoryMoveState==NativeInventoryMoveState.Pending&&
                      shell.ModalOpen&&!shell.Root.Q<Button>("dialogInstall").enabledInHierarchy&&
                      !shell.Root.Q<Button>("modalClose").enabledInHierarchy&&
                      game.Profile.looseEngineElements.Any(unit=>unit.element.id==selectedUnitId),
                    "The game keeps rendering with the SQLite writer held, without publishing or accepting a duplicate install.");
                release.Set();
                yield return InventoryMoveWaitForState("Failed",15f,"Definite member-install failure is reported for retry");
                Check(shell.ModalOpen&&shell.Root.Q<Button>("dialogInstall")?.enabledInHierarchy==true&&
                      game.Profile.looseEngineElements.Any(unit=>unit.element.id==selectedUnitId)&&
                      JsonUtility.ToJson(game.Profile.parts.Single(part=>part.instanceId==piston.instanceId).condition)==originalTarget,
                    "Rollback leaves exact incoming and fitted members unchanged and keeps confirmation available.");

                SqliteStateStore.FailureInjection=stage=>{if(stage=="member-install:after-commit"&&++afterFaults==1)throw new IOException("S09b injected lost member-install acknowledgement.");};
                yield return Click(input,"dialogInstall");
                yield return InventoryMoveWaitForState("CheckSave",15f,"Committed member install with lost acknowledgement requires Check save");
                var committed=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
                var durablePiston=committed.LoadedProfile.parts.Single(part=>part.instanceId==piston.instanceId);
                Check(afterFaults==1&&shell.ModalOpen&&MemberInstallCaption("dialogInstall")=="Check save"&&
                      durablePiston.condition.elements.Single(element=>element.cylinder==0).id==selectedUnitId&&
                      committed.Commit==baselineCommit+1,
                    "Lost acknowledgement retains one durable install at the requested piston position.");

                SqliteStateStore.FailureInjection=stage=>{if(stage=="member-install:reconcile"&&++reconcileFaults==1)throw new IOException("S09b injected reconciliation interruption.");};
                yield return Click(input,"dialogInstall");
                float deadline=Time.realtimeSinceStartup+15f;
                while((reconcileFaults==0||game.NativeInventoryMoveState!=NativeInventoryMoveState.CheckSave)&&Time.realtimeSinceStartup<deadline)yield return null;
                Check(reconcileFaults==1&&shell.ModalOpen&&MemberInstallCaption("dialogInstall")=="Check save",
                    "Interrupted reconciliation retains the durable proof and the Check save control.");
                SqliteStateStore.FailureInjection=priorFailure;
                // An unknown commit must not publish over a live owner that changed
                // without advancing its revision. Reconcile, then require recovery.
                game.Profile.parts.Single(part=>part.instanceId==piston.instanceId)
                    .condition.elements.Single(element=>element.id==pistonPosition).health=.23f;
                yield return Click(input,"dialogInstall");
                yield return InventoryMoveWaitForState("Recover",15f,"same-revision member divergence requires explicit recovery");
                Check(shell.ModalOpen&&MemberInstallCaption("dialogInstall")=="Recover save",
                    "Reconciliation distinguishes the saved install from a divergent live owner at the same revision.");
                yield return Capture("s09b-recover-component");
                yield return Click(input,"dialogInstall");
                yield return InventoryMoveWaitForState("Succeeded",15f,"explicit recovery republishes the verified install");
            }finally{release.Set();SqliteStateStore.FailureInjection=priorFailure;}

            Check(!shell.ModalOpen,"Successful member installation closes its confirmation.");
            var installed=game.Profile.parts.Single(part=>part.instanceId==piston.instanceId);
            var installedMembers=installed.condition.elements;
            var displaced=installedMembers.Single(element=>element.cylinder==0);
            var reopened=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            var reopenedPart=reopened.LoadedProfile.parts.Single(part=>part.instanceId==piston.instanceId);
            Check(displaced.id==selectedUnitId&&Math.Abs(displaced.health-.62f)<.0001f&&
                  displaced.fault==ElementFault.CompressionLeak&&Math.Abs(displaced.severity-.35f)<.0001f&&
                  reopenedPart.condition.elements.Single(element=>element.cylinder==0).id==selectedUnitId&&
                  reopenedPart.condition.elements.Single(element=>element.cylinder==0).fault==ElementFault.CompressionLeak&&
                  reopened.LoadedProfile.looseEngineElements.Any(unit=>unit.element.id==secondUnitId),
                "Exact incoming piston ID and wear survive reopen while the untouched piston spare remains loose.");
            Check(game.Profile.cash==cashBefore&&game.Profile.lastEconomyUtcTicks==clockBefore&&InventoryMoveReceiptFacts(game.Profile)==receiptBefore,
                "Direct member installation adds no payment or economy receipt.");
            Check(looseOrderBefore.Where(id=>id!=selectedUnitId).SequenceEqual(game.Profile.looseEngineElements.Take(looseOrderBefore.Length-1).Select(unit=>unit.element.id))&&
                  game.Profile.looseEngineElements.Last().element.id==pistonPosition,
                "Loose unit order is stable; displaced member is appended after existing units.");

            yield return MemberInstallationStoredEngineReuseChecks(input,carId,pistonDefinition,pistonRole);
            yield return Click(input,"navGarage");
            Check(game.Profile.SelectedCar?.instanceId==carId,"Original fixture car remains selected before the tire swap.");
            yield return Click(input,"navBuild");
            yield return WaitParts();
            yield return MemberInstallationTireSwapChecks(input,carId,tireDefinition);
            yield return MemberInstallationWheelChecks(input,carId);
        }

        string MemberInstallCaption(string id)
        {
            var button=shell.Root.Q<Button>(id);
            return button?.Q<Label>()?.text??button?.text;
        }

        IEnumerator MemberInstallationStoredEngineReuseChecks(WindowsKeyboardProbe input,string carId,string definitionId,string role)
        {
            var profile=game.Profile;var vehicle=game.vehicles.First(item=>item.spec.id==profile.SelectedCar.vehicleId);
            string donorCarId=null,storedEngineId=null,partId=null,memberId=null,unitId=null;
            Check(game.CommitParts(profile.revision,p=>{
                donorCarId=VehicleCollection.Buy(p,p.catalog,new VehicleOffer{model=p.SelectedCar.vehicleId,price=1,stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
                var donor=p.cars.Single(car=>car.instanceId==donorCarId);storedEngineId=donor.engineAssemblyId;
                var donorPart=p.parts.Single(part=>part.ownerId==storedEngineId&&part.definitionId==definitionId);partId=donorPart.instanceId;
                memberId=donorPart.condition.elements.First(element=>element.role==role).id;
                foreach(var member in donorPart.condition.elements){member.health=.42f;member.fault=ElementFault.Disabled;}
                EngineElementService.RefreshAggregate(donorPart.condition);
                AssemblyOperations.Detach(p,donorCarId);
                VehicleCollection.Select(p,carId);
                var unit=InventoryUnits.Buy(p,carId,definitionId,role);unit.element.health=.71f;unitId=unit.element.id;
                var market=p.inventory.market;
                var shelf=PartsMarket.Stock(p,p.catalog.Find(definitionId));
                if(shelf==null)
                {
                    shelf=new NewPartStock{definitions={definitionId},discovered=true};
                    market.parts.Add(shelf);
                    market.index=null;
                }
                shelf.initialUnits=Math.Max(2,shelf.initialUnits);
                shelf.units=2;
                shelf.deliveryPercent=7;
                CartReservations.Capture(p,donorCarId,new[]
                {
                    new PartCartLine{action=CartAction.NewUnits,definitionId=definitionId,role=role}
                });
            }),"Fixture stores a second engine and a matching piston, with one stocked replacement available and another held.");
            var before=game.Profile;var beforePart=before.parts.Single(part=>part.instanceId==partId);var beforeMember=beforePart.condition.elements.Single(element=>element.id==memberId);
            var siblings=beforePart.condition.elements.Where(element=>element.id!=memberId).Select(TypedFixtureCondition).ToArray();
            var order=before.looseEngineElements.Select(unit=>unit.element.id).ToArray();long commit=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,before.catalog).Commit;
            yield return Click(input,"partsEngines");yield return Click(input,"engineCard:"+storedEngineId);
            yield return PartEngineClick(input,"engineGroup:Engine");yield return PartEngineClick(input,"engineMembers:"+partId);
            yield return PartDialogClick(input,"engineMemberReuse:"+memberId+":"+unitId);
            Check(shell.ModalOpen&&shell.Root.Q<Label>("modalTitle").text=="Reuse individual component"&&
                  MemberInstallCaption("dialogReplaceunit")=="Replace unit",
                "Stored engine matching spare opens the real Replace unit confirmation.");
            yield return Click(input,"dialogReplaceunit");yield return InventoryMoveWaitForState("Succeeded",15f,"Stored engine member reuse commits");
            var after=game.Profile;var afterPart=after.parts.Single(part=>part.instanceId==partId);var afterMember=afterPart.condition.elements.Single(element=>element.id==unitId);
            var reopened=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,after.catalog);
            Check(afterMember.health==.71f&&afterPart.condition.elements.All(element=>element.id!=memberId)&&
                  after.looseEngineElements.Any(unit=>unit.element.id==memberId&&TypedFixtureCondition(unit.element)==TypedFixtureCondition(beforeMember))&&
                  reopened.LoadedProfile.parts.Single(part=>part.instanceId==partId).condition.elements.Any(element=>element.id==unitId)&&reopened.Commit==commit+1,
                "Stored-engine member replacement preserves incoming wear, returns the exact old member, and reopens once.");
            Check(afterPart.condition.elements.Where(element=>element.id!=unitId).Select(TypedFixtureCondition).SequenceEqual(siblings),
                "Servicing an unavailable set preserves the exact wear and disabled faults on all other fitted members.");
            Check(order.Where(id=>id!=unitId).SequenceEqual(after.looseEngineElements.Take(order.Length-1).Select(unit=>unit.element.id))&&
                  after.looseEngineElements.Last().element.id==memberId,
                "Stored-engine loose ordering keeps unrelated units in place and appends the displaced piston.");
            yield return StoredMemberPurchaseChecks(input,partId,unitId,definitionId);
        }

        static string TypedFixtureCondition(EngineElement element) => TypedPartMemberRecord.Capture(element,null,null).HashHex();

        IEnumerator StoredMemberPurchaseChecks(WindowsKeyboardProbe input,string partId,string memberId,string definitionId)
        {
            for(int order=0;order<2;order++)
            {
                var owner=game.Profile;
                var pack=owner.parts.Single(item=>item.instanceId==partId);
                var beforeMember=pack.condition.elements.Single(item=>item.id==memberId);
                string originalCondition=TypedFixtureCondition(beforeMember);
                int position=Array.IndexOf(pack.condition.elements,beforeMember);
                var definition=owner.catalog.Find(definitionId);
                var quote=PartsMarket.Quote(owner,definition,pack.condition.elements.Length,true);
                var before=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,owner.catalog);
                int cash=owner.cash;
                string economy=InventoryMoveReceiptFacts(owner);
                string hold=JsonUtility.ToJson(owner.inventory.cart);
                int unitsBefore=PartsMarket.Stock(owner,definition).units;
                Check(quote.localUnits==1-order&&quote.expressUnits==order&&
                      (order==0?quote.fee==0:quote.fee>0),
                    "Stored-engine replacement quotes "+(order==0?"one unreserved stocked unit":"one exact express unit with the remaining stock reserved"));
                yield return PartEngineClick(input,"engineGroup:Engine");
                yield return PartEngineClick(input,"engineMembers:"+partId);
                yield return PartDialogClick(input,"engineMemberBuy:"+memberId);
                Check(shell.ModalOpen&&shell.Root.Q<Label>("modalTitle").text=="Replace individual component",
                    "Stored workshop opens its real paid individual replacement dialog.");
                yield return InventoryMoveWaitForButton("dialogReplaceunit",true,15f,"Stored member quote enables confirmation after preview");
                if(order==1)yield return Capture("s09b-express-stored-member");
                if(order==0)
                {
                    var previous=SqliteStateStore.FailureInjection;
                    try
                    {
                        SqliteStateStore.FailureInjection=stage=>
                        {
                            if(stage=="member-install:before-commit")throw new IOException("S09b injected paid member rollback.");
                        };
                        yield return Click(input,"dialogReplaceunit");
                        Check(game.NativeInventoryMoveState!=NativeInventoryMoveState.Succeeded,
                            "Paid confirmation starts a new save · "+shell.Root.Q<Label>("memberInstallationStatus")?.text);
                        yield return InventoryMoveWaitForState("Failed",15f,"Paid member replacement rolls back before commit");
                        var unchanged=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,owner.catalog);
                        Check(unchanged.Commit==before.Commit&&game.Profile.cash==cash&&
                              PartsMarket.Stock(game.Profile,definition).units==unitsBefore&&
                              JsonUtility.ToJson(game.Profile.inventory.cart)==hold&&
                              TypedFixtureCondition(game.Profile.parts.Single(item=>item.instanceId==partId).condition.elements[position])==originalCondition,
                            "Paid rollback leaves the stock, balance and fitted member unchanged.");
                    }
                    finally{SqliteStateStore.FailureInjection=previous;}
                }
                if(order==0)
                {
                    yield return Click(input,"dialogReplaceunit");
                    yield return InventoryMoveWaitForState("Succeeded",15f,"Paid stocked member replacement saves");
                }
                else
                {
                    var prior=SqliteStateStore.FailureInjection;
                    try
                    {
                        SqliteStateStore.FailureInjection=stage=>
                        {
                            if(stage=="member-install:after-commit")throw new IOException("S09b injected lost express acknowledgement.");
                        };
                        yield return Click(input,"dialogReplaceunit");
                        Check(game.NativeInventoryMoveState!=NativeInventoryMoveState.Succeeded,
                            "Express confirmation starts a new save · "+shell.Root.Q<Label>("memberInstallationStatus")?.text);
                        yield return InventoryMoveWaitForState("CheckSave",15f,"Saved express replacement retains its uncertain receipt");
                    }
                    finally{SqliteStateStore.FailureInjection=prior;}
                    var durable=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,owner.catalog);
                    Check(durable.Commit==before.Commit+1&&durable.LoadedProfile.cash==cash-quote.cost&&game.Profile.cash==cash,
                        "The express purchase is charged once durably while the live owner awaits confirmation.");
                    game.Profile.cash++;
                    yield return Click(input,"dialogReplaceunit");
                    yield return InventoryMoveWaitForState("Recover",15f,"Committed express purchase fences the divergent balance");
                    yield return Click(input,"dialogReplaceunit");
                    yield return InventoryMoveWaitForState("Succeeded",15f,"Explicit recovery restores the purchased member and exact balance");
                }
                var reopened=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
                var next=game.Profile.parts.Single(item=>item.instanceId==partId).condition.elements[position];
                Check(next.id!=memberId&&next.cylinder==beforeMember.cylinder&&next.valve==beforeMember.valve&&next.health==1f&&
                      reopened.LoadedProfile.parts.Single(item=>item.instanceId==partId).condition.elements[position].id==next.id,
                    "A fresh purchased member reopens in the exact cylinder and valve position.");
                Check(game.Profile.looseEngineElements.Any(unit=>unit.element.id==memberId&&TypedFixtureCondition(unit.element)==originalCondition),
                    "Paid replacement returns the original member with all of its condition history.");
                Check(reopened.Commit==before.Commit+1&&reopened.LoadedProfile.cash==cash-quote.cost&&game.Profile.cash==cash-quote.cost&&
                      InventoryMoveReceiptFacts(game.Profile)==economy,
                    "Paid replacement charges its exact quote once through the member operation.");
                Check(PartsMarket.Stock(game.Profile,definition).units==unitsBefore-quote.localUnits&&
                      PartsMarket.Stock(reopened.LoadedProfile,definition).units==unitsBefore-quote.localUnits&&
                      JsonUtility.ToJson(reopened.LoadedProfile.inventory.cart)==hold,
                    "The local shelf debit reopens exactly and the reserved stock stays held.");
                memberId=next.id;
            }
        }

        IEnumerator MemberInstallationTireSwapChecks(WindowsKeyboardProbe input,string carId,string tireDefinition)
        {
            var profile=game.Profile;var car=profile.cars.Single(item=>item.instanceId==carId);
            var pack=profile.parts.Single(part=>part.instanceId==car.installed.slots.Single(slot=>slot.slot==PartCategory.Tires.ToString()).partInstanceId);
            string[] seeded={profile.looseEngineElements.Single(unit=>unit.tireUnit&&unit.definitionId==tireDefinition&&unit.tire.distanceM==12345).element.id,
                profile.looseEngineElements.Single(unit=>unit.tireUnit&&unit.definitionId==tireDefinition&&unit.tire.distanceM==23456).element.id};
            var candidates=profile.looseEngineElements.Where(unit=>unit.tireUnit&&unit.tire!=null&&unit.element!=null&&
                    profile.catalog.Find(unit.definitionId)!=null&&profile.catalog.Fits(profile.catalog.Spec(car.vehicleId),profile.catalog.Find(unit.definitionId)))
                .OrderByDescending(unit=>Math.Min(unit.tire.health,Math.Max(0,1-unit.tire.consumedLife)))
                .ThenBy(unit=>unit.element.id,StringComparer.Ordinal).ToArray();
            var groups=candidates.Select((unit,index)=>new{unit,index}).GroupBy(item=>new{item.unit.definitionId,item.unit.tire.health,item.unit.tire.consumedLife,
                item.unit.tire.fault,item.unit.tire.severity,item.unit.tire.failed,item.unit.tire.failureReason})
                .Select(group=>group.Select(item=>item.index).ToArray()).ToArray();
            int[] groupForSeed=seeded.Select(id=>Array.FindIndex(groups,group=>group.Any(index=>candidates[index].element.id==id))).ToArray();
            if(groupForSeed.Any(index=>index<0)||groupForSeed[0]==groupForSeed[1]||
               groups[groupForSeed[0]][0]!=Array.FindIndex(candidates,unit=>unit.element.id==seeded[0])||
               groups[groupForSeed[1]][0]!=Array.FindIndex(candidates,unit=>unit.element.id==seeded[1]))
                throw new InvalidOperationException("S09b tire seeds must be the first exact units in two separate stock groups.");
            string[] incoming=groupForSeed.Select(index=>candidates[groups[index][0]].element.id).ToArray();
            var prior=pack.condition.tires.Select(tire=>tire.Copy()).ToArray();var selected=incoming.Select(id=>profile.looseEngineElements.Single(unit=>unit.element.id==id).tire.Copy()).ToArray();
            var otherIds=profile.looseEngineElements.Where(unit=>unit.tireUnit&&unit.element.id!=incoming[0]&&unit.element.id!=incoming[1]).Select(unit=>unit.element.id).ToArray();
            long commit=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,profile.catalog).Commit;int cash=profile.cash;string receipts=InventoryMoveReceiptFacts(profile);
            yield return Click(input,"partsTireSwap");
            Check(shell.ModalOpen&&shell.Root.Q<Button>("tireSwapStock:"+groupForSeed[0])?.enabledInHierarchy==true,
                "The current Build view opens the actual stored-tire selector · "+shell.PartActionLastRejectedReasonForChecks);
            yield return PartDialogClick(input,"tireSwapStock:"+groupForSeed[0]);
            yield return PartDialogClick(input,"tireSwapCorner:0");yield return PartDialogClick(input,"tireSwapBack");
            yield return PartDialogClick(input,"tireSwapStock:"+groupForSeed[1]);yield return PartDialogClick(input,"tireSwapCorner:1");
            Check(shell.Root.Q<Button>("dialogSwaptires").enabledInHierarchy,"Two distinct stored tires enable one atomic corner-swap command.");
            yield return Capture("s09b-two-corner-review");
            yield return Click(input,"dialogSwaptires");yield return InventoryMoveWaitForState("Succeeded",15f,"Two-corner tire swap commits");
            var fitted=game.Profile.parts.Single(part=>part.instanceId==pack.instanceId).condition.tires;
            var reopened=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            var reopenedTires=reopened.LoadedProfile.parts.Single(part=>part.instanceId==pack.instanceId).condition.tires;
            Check(fitted[0].id==incoming[0]&&fitted[1].id==incoming[1]&&Math.Abs(fitted[0].health-selected[0].health)<.0001f&&
                  Math.Abs(fitted[1].health-selected[1].health)<.0001f&&reopenedTires[0].id==incoming[0]&&reopenedTires[1].id==incoming[1],
                "The chosen tire IDs, corner positions and wear survive durable reopen.");
            Check(game.Profile.looseEngineElements.Any(unit=>unit.element.id==prior[0].id&&JsonUtility.ToJson(unit.tire)==JsonUtility.ToJson(prior[0]))&&
                  game.Profile.looseEngineElements.Any(unit=>unit.element.id==prior[1].id&&JsonUtility.ToJson(unit.tire)==JsonUtility.ToJson(prior[1]))&&
                  otherIds.All(id=>game.Profile.looseEngineElements.Any(unit=>unit.element.id==id))&&game.Profile.cash==cash&&
                  InventoryMoveReceiptFacts(game.Profile)==receipts&&reopened.Commit==commit+1,
                "Only the two chosen corners move; displaced histories and unselected units remain exact without payment.");
        }

        IEnumerator MemberInstallationWheelChecks(WindowsKeyboardProbe input,string carId)
        {
            var owner=game.Profile;
            string heldCarId=owner.cars.First(car=>car.instanceId!=carId).instanceId;
            string packId=owner.SelectedCar.installed.slots.Single(slot=>slot.slot==PartCategory.Wheels.ToString()).partInstanceId;
            var pack=owner.parts.Single(part=>part.instanceId==packId);
            string definitionId=pack.definitionId, incomingId=null;
            var original=pack.condition.elements[2].Copy();
            Check(game.CommitParts(owner.revision,profile=>
            {
                var unit=InventoryUnits.Buy(profile,carId,definitionId,"wheel");
                unit.element.health=.64f;
                incomingId=unit.element.id;
                CartReservations.Capture(profile,heldCarId,new[]
                {
                    new PartCartLine{action=CartAction.SellUnit,assetId=incomingId,definitionId=definitionId}
                });
            }),"Wheel fixture saves a different car's cart with the exact wheel held for sale.");
            var protectedSave=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            string firstHold=InventoryMoveHoldFacts(protectedSave.LoadedProfile);
            yield return OpenWheel();
            yield return Click(input,"dialogInstall");
            var conflictSave=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            Check(shell.ModalOpen&&shell.Root.Q<Label>("memberInstallationStatus").text.Contains("cart")&&
                  conflictSave.Commit==protectedSave.Commit&&InventoryMoveHoldFacts(conflictSave.LoadedProfile)==firstHold&&
                  conflictSave.LoadedProfile.looseEngineElements.Any(unit=>unit.element.id==incomingId),
                "A different car's cart can protect the same physical wheel without writing a new commit.");
            yield return Click(input,"dialogCancel");

            Check(game.CommitParts(game.Profile.revision,profile=>
            {
                var unrelated=profile.looseEngineElements.First(unit=>unit.element is PistonElement);
                CartReservations.Capture(profile,heldCarId,new[]
                {
                    new PartCartLine{action=CartAction.SellUnit,assetId=unrelated.element.id,definitionId=unrelated.definitionId}
                });
            }),"Wheel fixture retains an unrelated persisted cart for the successful install.");
            var before=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            string retainedHold=InventoryMoveHoldFacts(before.LoadedProfile);
            yield return Click(input,"navGarage");
            yield return Click(input,"navBuild");
            yield return OpenWheel();
            yield return Click(input,"dialogInstall");
            yield return InventoryMoveWaitForState("Succeeded",15f,"Unrelated hold permits a scoped wheel installation");
            var after=SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath,game.Profile.catalog);
            var wheel=after.LoadedProfile.parts.Single(part=>part.instanceId==packId).condition.elements[2];
            Check(after.Commit==before.Commit+1&&wheel is WheelElement&&wheel.id==incomingId&&wheel.cylinder==2&&
                  wheel.health==.64f&&after.LoadedProfile.looseEngineElements.Any(unit=>unit.element.id==original.id&&
                      TypedFixtureCondition(unit.element)==TypedFixtureCondition(original))&&
                  InventoryMoveHoldFacts(after.LoadedProfile)==retainedHold,
                "The exact wheel, corner and displaced condition survive reopen alongside the unrelated cart.");

            IEnumerator OpenWheel()
            {
                yield return WaitParts();
                yield return Click(input,"partsSource:Inventory");
                yield return Click(input,"partsTab3");
                yield return WaitParts();
                var unit=game.Profile.looseEngineElements.Single(item=>item.element.id==incomingId);
                yield return OpenOwnedFixtureDetail(input,unit,"owned wheel installation");
                yield return Click(input,"partPosition");
                var entry=shell.PartBrowser.Entries.Single(item=>item.AssetId==incomingId&&item.Source=="Owned");
                string positionButton="partUnitPosition:"+shell.PartBrowser.PositionLabel(game.Profile,entry,"wheel:2");
                yield return PartDialogClick(input,positionButton);
                yield return Click(input,"dialogApply");
                yield return WaitBoundedDetailReady("reviewed rear wheel position",entry.Id);
                yield return Click(input,"partPlanInstall");
            }
        }
#endif
    }
}
