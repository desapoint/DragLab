using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DragLab.Domain;
namespace DragLab.Domain.Mechanics
{
    [Serializable] public sealed class ReservedPartSupply {public string definitionId;public int units,generation;}
    [Serializable] public sealed class CartReservationState
    {
        public int version=1,createdRun,expiresRun,generation;
        public string carId;
        public List<PartCartLine> lines=new List<PartCartLine>();
        public List<ReservedPartSupply> supply=new List<ReservedPartSupply>();

        internal CartReservationState Copy() => new CartReservationState
        {
            carId = carId, version = version, createdRun = createdRun, expiresRun = expiresRun,
            generation = generation, lines = lines.Select(line => line.Copy()).ToList(),
            supply = supply.Select(row => new ReservedPartSupply
                { definitionId = row.definitionId, generation = row.generation, units = row.units }).ToList()
        };
    }
    internal sealed class CartReservationCapturePreparation
    {
        internal readonly CartReservationState State;
        internal readonly bool Changed;
        internal readonly DealerStock[] ReleasedOldUsedRows;
        internal CartReservationCapturePreparation(CartReservationState state,bool changed,DealerStock[] releasedOldUsedRows)
        {State=state;Changed=changed;ReleasedOldUsedRows=releasedOldUsedRows??Array.Empty<DealerStock>();}
    }
    sealed class CartReservationCaptureStatePreparation
    {
        internal readonly CartReservationState State,PreviousState;
        internal readonly bool Changed;
        internal readonly HashSet<string> KeepUsedIds;
        internal CartReservationCaptureStatePreparation(CartReservationState state,CartReservationState previous,bool changed,HashSet<string> keepUsedIds)
        {State=state;PreviousState=previous;Changed=changed;KeepUsedIds=keepUsedIds;}
    }
    public static class CartReservations
    {
        public const int LifetimeRaces=9;
        static string Lines(IEnumerable<PartCartLine> rows)=>JsonUtility.ToJson(new PartCart.Lines{entries=rows.Select(l=>l?.Copy()).ToList()});
        // The ninth completion and its third refresh retain the hold; the following completion expires it.
        public static bool Active(PlayerProfile p)=>p.inventory.cart!=null&&p.inventory.cart.version==1&&p.vehicleStock.completedRuns<=p.inventory.cart.expiresRun;
        public static bool SameCart(PlayerProfile p,string carId,IEnumerable<PartCartLine> rows)=>p.inventory.cart!=null&&p.inventory.cart.carId==carId&&Lines(p.inventory.cart.lines)==Lines(rows);
        public static bool Matches(PlayerProfile p,string carId,IEnumerable<PartCartLine> rows)=>Active(p)&&SameCart(p,carId,rows);
        internal static bool SameCart(PlayerProfile p,string carId,CartQueryInput input)
        {
            var state=p.inventory.cart;
            if(state==null||state.carId!=carId)return false;

            // Legacy Lines evaluates its owner-side copy/serialization before it
            // begins enumerating the requested rows. Materialize that side first.
            var ownerRows=CartRowsSnapshot.Capture(state.lines);
            if(input.SourceWasNull)CartRowsSnapshot.Capture(null);

            var requestedRows=new List<PartCartLine>();
            for(int i=0;i<input.Count;i++)requestedRows.Add(input.RowAt(i).ToOwnedLine());
            if(input.HasCaptureError)
                throw new CartQueryCapturedValidationException(input.CaptureErrorTypeName,
                    input.CaptureErrorMessage,input.CaptureErrorParameterName);
            return ownerRows.CartSignatureEquals(CartRowsSnapshot.Capture(requestedRows));
        }
        internal static bool Matches(PlayerProfile p,string carId,CartQueryInput input)
            =>Active(p)&&SameCart(p,carId,input);
        static bool SameProduct(PartProductValue first, PartProductValue second)
        {
            if (first == null || second == null) return first == second;
            if (!first.TryProductEquivalent(second, out var same))
                throw new InvalidOperationException("Unsupported part product facts in reservation.");
            return same;
        }
        public static int Held(PlayerProfile p,PartDefinition d,bool currentOnly=false)
        {if(!Active(p))return 0;var stock=PartsMarket.Stock(p,d);return p.inventory.cart.supply.Where(s=>(!currentOnly||s.generation==p.inventory.market.generation)&&(s.definitionId==d.id||stock!=null&&stock.definitions.Contains(s.definitionId))).Sum(s=>s.units);}
        internal static int Held(PlayerProfile p,PartDefinition d,bool currentOnly,NewPartStock resolvedStock)
        {if(!Active(p)||d==null)return 0;return p.inventory.cart.supply.Where(s=>(!currentOnly||s.generation==p.inventory.market.generation)&&(s.definitionId==d.id||resolvedStock!=null&&resolvedStock.definitions!=null&&resolvedStock.definitions.Contains(s.definitionId))).Sum(s=>s.units);}
        public static bool HoldsUsed(PlayerProfile p,string id)=>Active(p)&&p.inventory.cart.lines.Any(l=>l.action==CartAction.BuyUsed&&l.assetId==id);
        public static void Capture(PlayerProfile p,string carId,IEnumerable<PartCartLine> rows)
        {
            var preparation=PrepareCaptureState(p,carId,rows,false);
            if(!preparation.Changed)return;
            p.inventory.cart=preparation.State;
            ReleaseOldUsed(p,preparation.PreviousState,preparation.KeepUsedIds);
        }
        internal static CartReservationCapturePreparation PrepareCapture(PlayerProfile p,string carId,IEnumerable<PartCartLine> rows)
        {
            var preparation=PrepareCaptureState(p,carId,rows,true);
            var released=preparation.Changed?OldUsedRowsToRelease(p,preparation.PreviousState,preparation.KeepUsedIds):Array.Empty<DealerStock>();
            return new CartReservationCapturePreparation(preparation.State,preparation.Changed,released);
        }
        static CartReservationCaptureStatePreparation PrepareCaptureState(PlayerProfile p,string carId,IEnumerable<PartCartLine> rows,bool isolatedReads)
        {
            var lines=rows.Select(l=>l.Copy()).ToList();var old=p.inventory.cart;
            if(lines.Count==0)return new CartReservationCaptureStatePreparation(null,old,old!=null,new HashSet<string>());
            // An unchanged preparation carries no next state. This keeps the common
            // SameCart query allocation-free beyond the already captured input rows.
            if(SameCart(p,carId,CartQueryInput.Capture(lines)))return new CartReservationCaptureStatePreparation(null,old,false,new HashSet<string>());
            var car=p.cars.Find(c=>c.instanceId==carId);
            if(car==null)return new CartReservationCaptureStatePreparation(null,old,old!=null,new HashSet<string>());
            bool retain=Active(p)&&old.carId==carId;
            var next=new CartReservationState{carId=carId,createdRun=p.vehicleStock.completedRuns,expiresRun=checked(p.vehicleStock.completedRuns+LifetimeRaces),generation=p.inventory.market.generation,lines=lines};
            using(var catalog=isolatedReads?CartApplyCatalogReaders.Scoped(p.catalog):CartApplyCatalogReaders.Live(p.catalog))
            using(var state=isolatedReads?new CartApplyWorkingSet(p,catalog):null)
            {
            var scopedCar=isolatedReads?state.FindCarState(carId):null;
            var products = new Dictionary<string, PartProductValue>(StringComparer.Ordinal);
            PartProductValue Product(string id)
            {
                if (id == null) return null;
                if (!products.TryGetValue(id, out var value))
                {
                    var definition = catalog.FindDefinition(id);
                    products[id] = value = definition == null ? null : PartProductValue.Capture(definition);
                }
                return value;
            }
            var requirements = new List<(PartDefinition Definition, PartProductValue Product, int Needed)>();
            foreach (var line in lines)
            {
                if (line.action != CartAction.NewSet && line.action != CartAction.NewUnits) continue;
                var definition = catalog.FindDefinition(line.definitionId);
                if (definition == null) throw new InvalidOperationException("Offer unavailable.");
                var product = Product(definition.id);
                int requiredUnits=line.action==CartAction.NewUnits?1:isolatedReads
                    ?InventoryUnits.Count(state,scopedCar,definition):InventoryUnits.Count(p,car,definition);
                int needed = checked(line.quantity * requiredUnits);
                int index = requirements.FindIndex(entry => SameProduct(entry.Product, product));
                if (index < 0) requirements.Add((definition, product, needed));
                else
                {
                    var existing = requirements[index];
                    requirements[index] = (existing.Definition, existing.Product, checked(existing.Needed + needed));
                }
            }
            using (var market = isolatedReads?ScopedMarketReadSet.OpenBorrowed(p,catalog):ScopedMarketReadSet.OpenBorrowed(p))
                foreach (var group in requirements)
                {
                    var definition = group.Definition;
                    int needed = group.Needed, heldCurrent = 0;
                    if (retain)
                        foreach (var prior in old.supply.Where(s => s.definitionId == definition.id ||
                            SameProduct(Product(s.definitionId), group.Product)).OrderBy(s => s.generation))
                        {
                            int take = Math.Min(needed, prior.units);
                            if (take <= 0) continue;
                            next.supply.Add(new ReservedPartSupply { definitionId = definition.id, units = take, generation = prior.generation });
                            needed -= take;
                            if (prior.generation == p.inventory.market.generation) heldCurrent += take;
                        }
                    var stock = market.Stock(definition);
                    int fresh = Math.Min(needed, Math.Max(0, stock.Units - heldCurrent));
                    if (fresh > 0) next.supply.Add(new ReservedPartSupply { definitionId = definition.id, units = fresh, generation = p.inventory.market.generation });
                }
            var keep=new HashSet<string>(lines.Where(l=>l.action==CartAction.BuyUsed).Select(l=>l.assetId));
            return new CartReservationCaptureStatePreparation(next,old,true,keep);
            }
        }
        static DealerStock[] OldUsedRowsToRelease(PlayerProfile p,CartReservationState old,HashSet<string> keep)
        {
            if(old==null||old.generation>=p.inventory.market.generation)return Array.Empty<DealerStock>();
            var ids=new HashSet<string>(old.lines.Where(l=>l.action==CartAction.BuyUsed).Select(l=>l.assetId));
            if(ids.Count==0||ids.All(keep.Contains))return Array.Empty<DealerStock>();
            return p.inventory.dealer.FindAll(s=>ids.Contains(s.Id)&&!keep.Contains(s.Id)).ToArray();
        }
        static void ReleaseOldUsed(PlayerProfile p,CartReservationState old,HashSet<string> keep)
        {if(old!=null&&old.generation<p.inventory.market.generation){var ids=new HashSet<string>(old.lines.Where(l=>l.action==CartAction.BuyUsed).Select(l=>l.assetId));p.inventory.dealer.RemoveAll(s=>ids.Contains(s.Id)&&!keep.Contains(s.Id));}}
        public static void Clear(PlayerProfile p){var old=p.inventory.cart;p.inventory.cart=null;ReleaseOldUsed(p,old,new HashSet<string>());}
        public static void Expire(PlayerProfile p)
        {
            var state=p.inventory.cart;if(state==null)return;
            if(string.IsNullOrEmpty(state.carId)&&state.lines!=null&&state.lines.Count==0&&state.supply!=null&&state.supply.Count==0){p.inventory.cart=null;return;}
            if(!p.cars.Any(c=>c.instanceId==state.carId)){Clear(p);return;}
            if(!Active(p))ReleaseOldUsed(p,state,new HashSet<string>());
        }
        public static string Validate(PlayerProfile p)
            =>Validate(p,CartApplyCatalogReaders.Live(p.catalog));
        internal static string Validate(PlayerProfile p,ICartCatalogRead profileCatalog)
        {
            var state=p.inventory.cart;if(state==null)return null;
            if(state.version!=1||string.IsNullOrEmpty(state.carId)||state.lines==null||state.supply==null||state.lines.Count<1||state.lines.Count>100||state.createdRun<0||state.createdRun>p.vehicleStock.completedRuns||state.expiresRun!=(long)state.createdRun+LifetimeRaces||state.generation<0||state.generation>p.inventory.market.generation)return "Invalid cart reservation clock or owner.";
            if(state.lines.Any(l=>l==null||!Enum.IsDefined(typeof(CartAction),l.action)||l.quantity<1||l.quantity>99||l.positions==null||l.definitionId!=null&&profileCatalog.FindDefinition(l.definitionId)==null)||state.supply.Any(s=>s==null||s.units<0||s.units>25344||s.generation<0||s.generation>p.inventory.market.generation||profileCatalog.FindDefinition(s.definitionId)==null))return "Invalid reserved stock or cart lines.";
            if(Active(p))foreach(var row in p.inventory.market.parts){int held=state.supply.Where(s=>s.generation==p.inventory.market.generation&&row.definitions.Contains(s.definitionId)).Sum(s=>s.units);if(held>row.units)return "Reserved stock exceeds its original supply.";}
            return null;
        }
    }
}
