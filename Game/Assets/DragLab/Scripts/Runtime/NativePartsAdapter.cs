using System;
using System.Linq;
using System.Collections.Generic;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        static readonly ReservedBuildContext EmptyCartReservations = ReservedBuildContext.FromImportedResults(null);

        internal static ReservedBuildContext CartReservationsForQuery(PlayerProfile owner)
            => ProfileStore.TryGetReservedBuildContext(owner, out var reservations) ? reservations : EmptyCartReservations;

        internal static CartQueryClockInput CartQueryClock()
            => new CartQueryClockInput(0, () => RuntimeEntropy.UtcNow.Ticks);

        CartQueryResult EvaluateCartQuery(string carId, CartQueryInput input, CartQueryPurpose purpose,
            CartQueryOutputRequest output, bool validateBlocks, bool includeOwnerReservation,
            CartInspectionMemo inspectionMemo = null, bool useSparseTotalLedger = false)
        {
            var result = OrderedCartQueryProjection.Evaluate(profile, carId, input, CartReservationsForQuery(profile),
                purpose, output, PricingPolicy, CartQueryClock(), validateBlocks, includeOwnerReservation,
                includeReadProvenance: false, trustTypedVehicleListingsProof: true, inspectionMemo: inspectionMemo,
                useSparseTotalLedger: useSparseTotalLedger);
            if (result.RequestError != null) throw new InvalidOperationException(result.RequestError.ErrorMessage);
            return result;
        }

        internal CartQueryTotalResult QueryCartTotal(string carId, CartQueryInput input,
            bool includeOwnerReservation = false, bool useSparseTotalLedger = false)
            => EvaluateCartQuery(carId, input, CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, true,
                includeOwnerReservation, useSparseTotalLedger: useSparseTotalLedger).TotalResult;

        internal CartQueryPhysicalResult QueryCartPhysical(string carId, CartQueryInput input, CartQueryOutputRequest output,
            CartInspectionMemo inspectionMemo = null)
            => EvaluateCartQuery(carId, input, CartQueryPurpose.PhysicalOnly, output, false, false, inspectionMemo).PhysicalResult;

        internal OrderedCartQueryProjection.PreparedCartPhysicalWork PrepareCartPhysicalPresentation(
            string carId, CartQueryInput input, CartQueryOutputRequest output, CartInspectionMemo inspectionMemo = null)
        {
            NativePartsOwnerContext.AssertMainThread();
            var owner = profile;
            var reservations = CartReservationsForQuery(owner);
            var policy = PricingPolicy;
            return OrderedCartQueryProjection.PreparePhysicalPresentation(owner, carId, input, reservations, output, policy, inspectionMemo);
        }

        internal CartQueryFeeResult QueryCartFee(string carId, CartQueryInput input)
            => EvaluateCartQuery(carId, input, CartQueryPurpose.FeeOnly, CartQueryOutputRequest.None, false, false).FeeResult;

        internal CartQueryFeeResult QueryCartFeeForDisplay(string carId, CartQueryInput input, out int?[] purchasePrices)
            => OrderedCartQueryProjection.EvaluateFeeForDisplay(profile, carId, input, out purchasePrices);

        internal LooseSalePriceBatch CaptureNativeSalePrices(LooseSalePriceRequest[] requests,
            bool stopOnFirstPriceError = false, bool trustTypedVehicleListingsProof = false)
            => Valuations.CaptureLooseSalePrices(profile, PricingPolicy, "wholesale", RuntimeEntropy.UtcNow.Ticks,
                CartReservationsForQuery(profile), requests, stopOnFirstPriceError, trustTypedVehicleListingsProof);

        internal void PrepareNativeCart(){if(Build!=null)EnsureCartOwner();}
        internal void RemoveNativeCartLine(PartCartLine line){if(BlockForPendingSave())return;if(line.preparedBlock&&line.preparationOwner!=null)cart.RemoveAll(l=>l.preparationOwner==line.preparationOwner);else cart.Remove(line);CartChanged();}
        internal void ClearNativeCart(){if(BlockForPendingSave())return;cart.Clear();CartChanged();}
        internal void SetNativeCartInstall(PartCartLine line,bool install){SetCartInstallation(line,install);}
        internal int NativeCartTotal()
        {
            if (cart.Count == 0) return 0;
            var result = QueryCartTotal(Build.instanceId, CartQueryInput.Capture(cart));
            if (!result.Success) throw new InvalidOperationException(result.ErrorMessage);
            return result.Total;
        }
        internal int NativeUsedPrice(DealerStock stock)=>InventoryPricing.BuyUsed(stock,PricingPolicy);
        internal Func<string,bool,int> NativeSalePrices()=>Valuations.LoosePriceView(profile,PricingPolicy,"wholesale",DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);
        internal int NativeSalePrice(string id, bool unit)
        {
            var batch = CaptureNativeSalePrices(new[] { new LooseSalePriceRequest(id, unit) });
            if (batch.Error != null) throw new InvalidOperationException(batch.Error.Message);
            var row = batch[0];
            return row.Price ?? throw new InvalidOperationException(row.Error?.Message ?? "Sale price unavailable.");
        }
        internal bool NativeBlockPreparationPending(PartDefinition definition)=>definition?.category==PartCategory.CylinderBlock&&(!MechanicsOwnership.Definitions(profile,Build).TryGetValue(PartCategory.CylinderBlock,out var installed)||installed!=definition.id);
        internal bool InstallNativeUnit(string id,string position,long revision)
        {
            if (UsesTypedNativeCheckout)
            {
                notice = "Review the individual installation in the current confirmation dialog.";
                return false;
            }
            return CommitParts(revision,p=>InventoryUnits.Install(p,p.SelectedCar.instanceId,id,position));
        }
        internal PartCartQuote QuoteNativeCart()=>PartCart.Quote(profile,Build.instanceId,cart,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks,Costs.quoteSeconds,PricingPolicy);
        internal bool CommitNativeCart(PartCartQuote quote)
        {
            if (UsesTypedNativeCheckout) { notice = "Review this cart in the current checkout dialog."; return false; }
            if(!CommitParts(quote.revision,p=>PartCart.Checkout(p,quote,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks,PricingPolicy)))return false;
            cart.Clear();CartChanged();return true;
        }
        bool ValidateNativeUnitPlan(PartCartLine current,PartDefinition definition,string role,int quantity,List<string> positions)
        {
            var available=InventoryUnits.Positions(profile,Build,definition.id,role);
            if(positions.Count==0||positions.Count>quantity||positions.Any(p=>!available.Contains(p))){notice="Select fitted positions matching this specification and quantity.";return false;}
            if(cart.Any(l=>l!=current&&l.install&&((l.action==CartAction.NewSet||l.action==CartAction.BuyUsed&&!IsUnit(l))&&profile.catalog.Find(l.definitionId)?.category==definition.category||l.positions.Any(positions.Contains)))){notice="Another cart installation uses this slot or position.";return false;}
            return true;
        }
        internal bool SetNativeCartUnitPositions(PartCartLine line,IEnumerable<string> targets)
        {
            if(BlockForPendingSave())return false;
            if(!cart.Contains(line)||line.action!=CartAction.NewUnits){notice="Cart line changed; review it again.";return false;}
            var selected=targets.Distinct().ToList();if(!ValidateNativeUnitPlan(line,profile.catalog.Find(line.definitionId),line.role,line.quantity,selected))return false;
            line.positions=selected;line.install=true;notice="";CartChanged();return true;
        }
        internal bool StageNativePurchase(string definition,string role,int quantity,bool install,IEnumerable<string> targets=null)
        {
            if(BlockForPendingSave())return false;
            PrepareNativeCart();var d=profile.catalog.Find(definition);var positions=(targets??Enumerable.Empty<string>()).Distinct().ToList();
            if(d==null||install&&!profile.catalog.Fits(Selected.spec,d)||profile.reputation<d.reputationRequired||quantity<1||quantity>99){notice="Offer or quantity unavailable.";return false;}
            bool unit=role!=null;
            if(unit&&!InventoryUnits.Roles(profile,Build,d).Contains(role)){notice="Individual role unavailable.";return false;}
            if(install&&NativeBlockPreparationPending(d)){notice="Prepare a complete engine installation before installing this block.";return false;}
            var action=unit?CartAction.NewUnits:CartAction.NewSet;var existing=cart.Find(l=>l.action==action&&l.definitionId==definition&&(!unit||l.role==role));
            if(existing!=null&&existing.quantity+quantity>99){notice="A cart line holds at most 99 sets or units.";return false;}
            if(existing==null&&cart.Count>=100){notice="Cart holds at most 100 distinct lines.";return false;}
            if(unit&&install&&!ValidateNativeUnitPlan(existing,d,role,quantity,positions))return false;
            var line=existing??new PartCartLine{definitionId=definition,action=action,role=role,quantity=0};
            if(d.category!=PartCategory.CylinderBlock)line.preparationOwner=null;
            line.quantity+=quantity;if(existing==null)cart.Add(line);
            if(install){if(unit){line.positions=line.positions.Union(positions).ToList();line.install=true;}else SetCartInstallation(line,true);}
            if(unit)unitOffers[definition]=role;else unitOffers.Remove(definition);
            notice="";CartChanged();return true;
        }
        internal int?[] NativeCartRowPrices(IReadOnlyList<PartCartLine> lines, CartQueryTotalResult total,
            CartQueryFeeResult fee, int?[] displayPurchasePrices, out string error)
        {
            var prices = displayPurchasePrices ?? new int?[lines.Count];
            if (prices.Length != lines.Count)
            {
                prices = new int?[lines.Count];
                Array.Copy(displayPurchasePrices, prices, Math.Min(displayPurchasePrices.Length, prices.Length));
            }
            error = null;
            if (total?.Success == true)
            {
                foreach (var row in total.PurchaseRows ?? Array.Empty<CartQueryPurchaseRow>())
                    prices[row.RowIndex] = checked((prices[row.RowIndex] ?? 0) + row.Cost);
                foreach (var row in total.SaleRows ?? Array.Empty<CartQuerySaleRow>()) prices[row.RowIndex] = -row.RoundedPrice;
            }
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (prices[i].HasValue) continue;
                try
                {
                    switch (line.action)
                    {
                        case CartAction.Move:
                            prices[i] = 0;
                            break;
                        case CartAction.BuyUsed:
                            var stock = profile.inventory.dealer.Find(s => s.Id == line.assetId);
                            if (stock == null) throw new InvalidOperationException("Used stock unavailable.");
                            prices[i] = NativeUsedPrice(stock);
                            break;
                        case CartAction.SellPart:
                        case CartAction.SellUnit:
                            prices[i] = -NativeSalePrice(line.assetId, line.action == CartAction.SellUnit);
                            break;
                        default:
                            error ??= fee?.ErrorMessage ?? "Offer unavailable.";
                            break;
                    }
                }
                catch (Exception failure) { error ??= failure.Message; }
            }
            return prices;
        }
        internal bool EditNativeCartPurchase(PartCartLine current,CartRowsSnapshot expected,string carId,bool individual,string role,int quantity,bool install,IEnumerable<string> targets)
        {
            if(BlockForPendingSave())return false;
            if(Build==null||Build.instanceId!=carId){notice="Selected car changed; review the cart again.";return false;}
            PrepareNativeCart();
            if(!cart.Contains(current)||expected?.MatchesRows(cart)!=true){notice="Cart changed; review the row again.";return false;}
            var d=profile.catalog.Find(current.definitionId);bool fresh=current.action==CartAction.NewSet||current.action==CartAction.NewUnits;
            if(d==null||install&&!profile.catalog.Fits(Selected.spec,d)||profile.reputation<d.reputationRequired||quantity<1||quantity>99||!fresh&&current.action!=CartAction.BuyUsed){notice="Offer or quantity unavailable.";return false;}
            var stock=fresh?null:profile.inventory.dealer.Find(s=>s.Id==current.assetId);
            if(!fresh&&(stock==null||stock.DefinitionId!=d.id||quantity!=1||individual!=stock.IsUnit||individual&&role!=stock.unit.element.role)){notice="Used stock changed; review it again.";return false;}
            var candidate=current.Copy();candidate.action=fresh?individual?CartAction.NewUnits:CartAction.NewSet:CartAction.BuyUsed;candidate.role=individual?role:null;candidate.quantity=quantity;candidate.install=install;candidate.positions=individual&&install?targets.Distinct().ToList():new List<string>();
            if(individual&&!InventoryUnits.Roles(profile,Build,d).Contains(role)){notice="Individual role unavailable.";return false;}
            if(cart.Any(l=>l!=current&&l.action==candidate.action&&l.definitionId==d.id&&l.role==candidate.role&&fresh)){notice="Another row already buys this offer and role. Edit that row or remove it first.";return false;}
            if(install&&NativeBlockPreparationPending(d)&&!current.preparedBlock){notice="Prepare a complete engine installation before installing this block.";return false;}
            if (current.preparedBlock)
            {
                var review = cart.Where(l => l != current && (install || l.preparationOwner != current.preparationOwner)).ToList();
                review.Add(candidate);
                var total = QueryCartTotal(carId, CartQueryInput.Capture(review));
                if (!total.Success) { notice = total.ErrorMessage; return false; }
                if (!install)
                {
                    cart.RemoveAll(l => l != current && l.preparationOwner == current.preparationOwner);
                    current.preparedBlock = false;
                    current.preparationOwner = null;
                }
            }
            if(individual&&install&&!ValidateNativeUnitPlan(current,d,role,quantity,candidate.positions))return false;
            if(install&&!individual&&cart.Any(l=>l!=current&&(l.install||l.action==CartAction.Move&&l.destination==InventoryKind.Car&&l.destinationId==carId)&&profile.catalog.Find(l.definitionId)?.category==d.category)){notice="Another row installs in this slot. Store or remove it first.";return false;}
            current.action=candidate.action;current.role=candidate.role;current.quantity=candidate.quantity;current.install=candidate.install;current.positions=candidate.positions;
            if(d.category!=PartCategory.CylinderBlock)current.preparationOwner=null;
            notice="";CartChanged();return true;
        }
        internal void StageNativePart(NativePartEntry entry,bool install,string position=null)
        {
            if(BlockForPendingSave())return;
            PrepareNativeCart();
            if(entry.Source=="New") {unitOffers.Remove(entry.Definition.id);var existing=cart.Find(l=>l.action==CartAction.NewSet&&l.definitionId==entry.Definition.id);if(install&&existing!=null)SetCartInstallation(existing,true);else AddToCart(entry.Definition.id,install);return;}
            var line=new PartCartLine{definitionId=entry.Definition.id,assetId=entry.AssetId,quantity=1,install=install};
            if(entry.Source=="Used")line.action=CartAction.BuyUsed;
            else if(entry.Unit!=null){line.action=CartAction.Move;throw new InvalidOperationException("Individual units need a fitted position.");}
            else{line.action=CartAction.Move;line.install=false;line.destination=install?InventoryKind.Car:InventoryKind.Storage;line.destinationId=install?Build.instanceId:SharedInventory.Garage;}
            if(entry.Unit!=null){line.role=entry.Unit.element.role;if(install){if(string.IsNullOrEmpty(position))throw new InvalidOperationException("Choose a fitted position.");line.positions.Add(position);}}
            StageInventory(line);
            if(install&&entry.Unit==null&&line.action==CartAction.BuyUsed)SetCartInstallation(line,true);
        }
    }
}
