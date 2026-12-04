#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    // Editor verification reaches internal preparation seams through this development-only bridge.
    public static class MaintenancePreparationChecks
    {
        public static bool TypedSelectionMatchesPreview(PlayerProfile profile,string carId,bool brokenOnly,double threshold,IEnumerable<string> selected)
        {
            var prepared=MaintenanceReplacements.PrepareSelection(profile,carId,brokenOnly,threshold,selected,out _);
            var preview=MaintenanceReplacements.Preview(profile,carId,brokenOnly,threshold,selected);
            return CartRowsSnapshot.Capture(prepared.lines).RawEquals(CartRowsSnapshot.Capture(preview.lines));
        }

        public static void RunReservationCapture(PlayerProfile original,string carId,string newDefinitionId,Action<bool,string> check)
        {
            var profile=EngineWorkshop.Copy(original);
            CheckThresholdReview(profile,carId,check);
            var definition=profile.catalog.Find(newDefinitionId);
            if(definition==null)throw new InvalidOperationException("Maintenance preparation fixture definition is unavailable.");
            var newLine=new PartCartLine{action=CartAction.NewSet,definitionId=definition.id,quantity=1};
            var sourceCart=profile.inventory.cart;
            var dealerBefore=profile.inventory.dealer.ToArray();
            var stockBefore=profile.inventory.market.parts.Select(row=>row.units).ToArray();
            int cashBefore=profile.cash;long revisionBefore=profile.revision;int catalogRevisionBefore=profile.catalog.AuthoringRevision;
            var prepared=CartReservations.PrepareCapture(profile,carId,new[]{newLine});
            check(prepared.Changed&&prepared.State!=null&&prepared.State.carId==carId&&prepared.State.lines.Count==1&&
                !ReferenceEquals(prepared.State.lines[0],newLine),
                "reservation preparation returns the detached next new-part hold");
            check(ReferenceEquals(profile.inventory.cart,sourceCart)&&SameReferences(dealerBefore,profile.inventory.dealer)&&
                stockBefore.SequenceEqual(profile.inventory.market.parts.Select(row=>row.units))&&profile.cash==cashBefore&&
                profile.revision==revisionBefore&&profile.catalog.AuthoringRevision==catalogRevisionBefore,
                "new-part hold preparation leaves reservation, dealer, stock, money, revision and catalog revision untouched");

            CartReservations.Capture(profile,carId,new[]{newLine});
            var captured=profile.inventory.cart;
            var capturedDealer=profile.inventory.dealer.ToArray();
            var repeated=CartReservations.PrepareCapture(profile,carId,captured.lines);
            check(!repeated.Changed&&repeated.State==null&&repeated.ReleasedOldUsedRows.Length==0&&
                ReferenceEquals(profile.inventory.cart,captured)&&SameReferences(capturedDealer,profile.inventory.dealer),
                "same-cart preparation is a no-op with no dealer scan result");

            var release=EngineWorkshop.Copy(original);
            var releaseDefinition=release.catalog.Find(newDefinitionId);
            if(release.inventory.market.generation==0)release.inventory.market.generation=1;
            string retainedId="maintenance-test-retained-used",removedId="maintenance-test-expired-used",unrelatedId="maintenance-test-unrelated-used";
            var retained=UsedListing(retainedId,releaseDefinition.id);
            var removed=UsedListing(removedId,releaseDefinition.id);
            var unrelated=UsedListing(unrelatedId,releaseDefinition.id);
            var originalDealer=release.inventory.dealer.ToArray();
            release.inventory.dealer.Add(retained);release.inventory.dealer.Add(removed);release.inventory.dealer.Add(unrelated);
            var oldReservation=new CartReservationState{carId=carId,generation=release.inventory.market.generation-1,
                createdRun=release.vehicleStock.completedRuns,expiresRun=release.vehicleStock.completedRuns+CartReservations.LifetimeRaces,
                lines=new List<PartCartLine>{UsedLine(retainedId,releaseDefinition.id),UsedLine(removedId,releaseDefinition.id)},
                supply=new List<ReservedPartSupply>()};
            release.inventory.cart=oldReservation;
            var keepLine=UsedLine(retainedId,releaseDefinition.id);
            var releaseDealerBefore=release.inventory.dealer.ToArray();
            var releasePreparation=CartReservations.PrepareCapture(release,carId,new[]{keepLine});
            check(releasePreparation.Changed&&releasePreparation.ReleasedOldUsedRows.Length==1&&
                ReferenceEquals(releasePreparation.ReleasedOldUsedRows[0],removed),
                "stale used-hold preparation names only the exact obsolete dealer row");
            check(ReferenceEquals(release.inventory.cart,oldReservation)&&SameReferences(releaseDealerBefore,release.inventory.dealer),
                "stale used-hold preparation leaves reservation and all dealer rows untouched");
            CartReservations.Capture(release,carId,new[]{keepLine});
            var expectedDealer=originalDealer.Concat(new[]{retained,unrelated}).ToArray();
            check(release.inventory.cart!=null&&release.inventory.cart.lines.Count==1&&SameReferences(expectedDealer,release.inventory.dealer),
                "capture retires only the old-generation unretained listing and preserves exact retained row references");
        }

        static void CheckThresholdReview(PlayerProfile profile,string carId,Action<bool,string> check)
        {
            var car=profile.cars.Find(value=>value.instanceId==carId);
            PartInstance Installed(PartCategory category)
                => profile.parts.Find(part=>part.instanceId==car.installed.slots.Find(slot=>slot.slot==category.ToString()).partInstanceId);
            var piston=Installed(PartCategory.Pistons).condition.elements[1];
            var tire=Installed(PartCategory.Tires).condition.tires[1];
            float originalHealth=piston.health,originalTireHealth=tire.health;
            string tireId=tire.id;
            double originalConsumedLife=tire.consumedLife;
            bool Includes(double threshold,string memberId)
                => MaintenanceReplacements.Candidates(profile,carId,false,threshold).Any(target=>target.MemberId==memberId);
            try
            {
                piston.health=.35f;
                tire.consumedLife=.65;
                check(!Includes(35,piston.id)&&!Includes(35,tire.id)&&Includes(35.1,piston.id)&&Includes(35.1,tire.id),
                    "float component health and exact tire life both exclude the 35% cutoff");
                piston.health=.151f;
                check(!Includes(15.1,piston.id)&&Includes(15.2,piston.id),
                    "a precise 15.1% cutoff excludes the exact float condition boundary");

                tire.health=1;
                foreach(var boundary in new[]{(Threshold:33d,Consumed:.67),(Threshold:99.9,Consumed:.001)})
                {
                    tire.consumedLife=boundary.Consumed;
                    bool excludesExact=!Includes(boundary.Threshold,tire.id);
                    tire.consumedLife=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(boundary.Consumed)+1);
                    check(excludesExact&&Includes(boundary.Threshold,tire.id),
                        "tire life excludes the exact decimal cutoff and includes the next worn value at "+boundary.Threshold);
                }

                piston.health=.1f;
                tire.consumedLife=.9;
                var plan=MaintenanceReplacements.PrepareSelection(profile,carId,false,15,null,out var candidates);
                var originalCart=CartRowsSnapshot.Capture(Array.Empty<PartCartLine>());
                var quote=new ReplacementCartPlan{lines=plan.lines,QueryTotal=new CartQueryTotalResult(total:0)};
                var proof=MaintenanceReplacementActionProof.Capture(profile,carId,profile.revision,profile.selectedOwnedVehicleId,
                    originalCart,plan,quote,false,15,candidates,plan.targets.Select(target=>target.key));
                check(proof.MatchesCurrentOwner(profile,carId,originalCart),"deferred verification reproduces the reviewed worn candidates");
                piston.health=.15f;
                check(!proof.MatchesCurrentOwner(profile,carId,originalCart),"same-revision eligibility change invalidates the deferred worn review");
                piston.health=.1f;
                tire.id=tireId+"-different";
                check(!proof.MatchesCurrentOwner(profile,carId,originalCart),"same-position tire identity change invalidates the deferred worn review");
            }
            finally
            {
                piston.health=originalHealth;
                tire.health=originalTireHealth;
                tire.id=tireId;
                tire.consumedLife=originalConsumedLife;
            }
        }

        static bool SameReferences<T>(IEnumerable<T> expected,IEnumerable<T> actual) where T:class
        {
            var left=expected.ToArray();var right=actual.ToArray();
            return left.Length==right.Length&&left.Select((value,index)=>ReferenceEquals(value,right[index])).All(equal=>equal);
        }
        static DealerStock UsedListing(string id,string definitionId)
            =>new DealerStock{part=new PartInstance{instanceId=id,definitionId=definitionId}};
        static PartCartLine UsedLine(string id,string definitionId)
            =>new PartCartLine{action=CartAction.BuyUsed,assetId=id,definitionId=definitionId,quantity=1};
    }
}
#endif
