using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>
    /// Terms and dependency values for one owner-thread checkout confirmation.
    /// The quote and borrowed live scopes are never handed to the save worker.
    /// </summary>
    internal sealed class TypedCheckoutQuote
    {
        const string Stale = "Cart quote stale, expired or already purchased.";
        const string Changed = "Assets or offers changed; review the cart again.";

        readonly CartQueryInput input;
        readonly CartQueryTotalResult quoted;
        readonly PrototypeGame.CartPreviewSources sources;
        readonly CheckoutValuationPolicySnapshot policyValues;
        readonly MarketCatalogLayout.ReadyContentToken readyCatalog;
        readonly PartDefinition[] coldCatalog;
        readonly PreparedEngineSwap preparedSwap;
        internal readonly CheckoutReceiptIntentBody Terms;
        internal readonly TypedSaveSlotBinding Binding;
        internal readonly SqliteStateOwnerReceipt OwnerReceipt;
        internal readonly long OwnerEpoch;
        internal readonly int DeliveryFee;

        TypedCheckoutQuote(CheckoutReceiptIntentBody terms, TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt receipt, long ownerEpoch, CartQueryInput input, CartQueryTotalResult quoted,
            PrototypeGame.CartPreviewSources sources, CheckoutValuationPolicySnapshot policyValues,
            MarketCatalogLayout.ReadyContentToken readyCatalog, PartDefinition[] coldCatalog,
            PreparedEngineSwap preparedSwap)
        {
            Terms = terms;
            Binding = binding;
            OwnerReceipt = receipt;
            OwnerEpoch = ownerEpoch;
            this.input = input;
            this.quoted = quoted;
            this.sources = sources;
            this.policyValues = policyValues;
            this.readyCatalog = readyCatalog;
            this.coldCatalog = coldCatalog;
            this.preparedSwap = preparedSwap;
            DeliveryFee = quoted.PurchaseRows?.Sum(row => row.Fee) ?? 0;
        }

        internal static TypedCheckoutQuote Issue(PlayerProfile owner, IReadOnlyList<PartCartLine> draft,
            long nowTicks, int quoteSeconds, ValuationPolicy policy, PreparedEngineSwap preparedSwap = null)
        {
            if (!ProfileStore.TryGetCommandOwner(owner, out var binding, out var receipt))
                throw new InvalidOperationException("The selected profile has no current typed owner proof.");
            var car = CurrentCar(owner);
            if (nowTicks < 0 || nowTicks < owner.lastEconomyUtcTicks ||
                owner.runCheckpoints.Any(run => run == null || !run.settled) || quoteSeconds < 1 ||
                quoteSeconds > (DateTime.MaxValue.Ticks - nowTicks) / TimeSpan.TicksPerSecond)
                throw new InvalidOperationException("Close the run and use a valid saved clock before checkout.");
            if (draft == null || draft.Count > 100 || (draft.Count == 0 && preparedSwap == null))
                throw new InvalidOperationException("Cart needs 1–100 distinct offers.");
            preparedSwap?.VerifyOwner(owner);
            var input = CartQueryInput.Capture(draft);
            var rows = input.ToOwnedLines();
            var capturedRows = CartRowsSnapshot.Capture(rows);
            long expiry = checked(nowTicks + quoteSeconds * TimeSpan.TicksPerSecond);
            var swap = preparedSwap == null ? null : new CheckoutEngineSwap(preparedSwap.EngineId,
                preparedSwap.TargetCarId, preparedSwap.ExpectedOutgoingId);
            var quoteId = MechanicsOwnership.NewId("cart");
            if (draft.Count == 0)
            {
                var swapTerms = new CheckoutReceiptIntentBody(car.instanceId, quoteId, nowTicks, expiry, 0, capturedRows, swap);
                CheckoutReceiptIntentCodec.Validate(swapTerms);
                return new TypedCheckoutQuote(swapTerms, binding, receipt, ProfileStore.OwnerEpoch, input,
                    new CartQueryTotalResult(total: 0, effectiveNowTicks: nowTicks), null, null, null, null, preparedSwap);
            }
            policy ??= ValuationPolicy.Defaults();
            var policyValues = CheckoutValuationPolicySnapshot.Capture(policy);
            using var aliases = new ScopedMarketReadSet.CheckoutAliasRead(owner);
            using var scope = OpenTotalScope(owner, aliases);
            var quoted = Evaluate(owner, scope, car.instanceId, input, nowTicks, policy);
            var sources = new PrototypeGame.CartPreviewSources(owner, car, rows, forCheckout: true, checkoutAliases: aliases);
            if (!sources.MatchesCheckoutStock(quoted.PurchaseRows)) throw new InvalidOperationException(Changed);
            var catalog = owner.catalog;
            PartDefinition[] cold = null;
            if (!MarketCatalogLayout.TryCaptureReadyContentToken(catalog, out var ready) || !ready.MatchesCurrent(catalog))
            {
                ready = null;
                cold = catalog.parts.Select(MarketCatalogLayout.CopyAuthoredDefinition).ToArray();
            }

            var terms = new CheckoutReceiptIntentBody(car.instanceId, quoteId, nowTicks, expiry, quoted.Total, capturedRows, swap);
            CheckoutReceiptIntentCodec.Validate(terms);
            return new TypedCheckoutQuote(terms, binding, receipt, ProfileStore.OwnerEpoch, input, quoted,
                sources, policyValues, ready, cold, preparedSwap);
        }

        internal ScopedCartPayment Accept(PlayerProfile owner, IReadOnlyList<PartCartLine> currentDraft,
            long nowTicks, ValuationPolicy policy)
        {
            if (!ProfileStore.TryGetCommandOwner(owner, out var binding, out var receipt) ||
                !Binding.Equals(binding))
                throw new InvalidOperationException(Stale);
            return AcceptWithOwnerProof(owner, receipt, currentDraft, nowTicks, policy);
        }

        internal ScopedCartPayment AcceptLeased(PlayerProfile owner, ProfileStore.TypedOwnerLease lease,
            IReadOnlyList<PartCartLine> currentDraft, long nowTicks, ValuationPolicy policy)
        {
            if (!ProfileStore.TryGetPreparingCommandOwner(owner, lease, out var binding, out var receipt) ||
                !Binding.Equals(binding))
                throw new InvalidOperationException(Stale);
            return AcceptWithOwnerProof(owner, receipt, currentDraft, nowTicks, policy);
        }

        internal void VerifyOwnerForAssembly(ProfileStore.TypedOwnerLease lease)
        {
            if (!ProfileStore.TryGetRetainedCommandOwner(lease, out var binding, out var receipt) ||
                !Binding.Equals(binding) || OwnerEpoch != ProfileStore.OwnerEpoch || !SameReceipt(OwnerReceipt, receipt))
                throw new InvalidOperationException(Stale);
            var owner = lease.Profile;
            preparedSwap?.VerifyOwner(owner);
            if ((sources != null && (!sources.Matches(owner) || !CatalogMatches(owner.catalog))) ||
                owner.economyReceipts.Any(row => row == null || row.id == Terms.QuoteId))
                throw new InvalidOperationException(Changed);
        }

        ScopedCartPayment AcceptWithOwnerProof(PlayerProfile owner, SqliteStateOwnerReceipt receipt,
            IReadOnlyList<PartCartLine> currentDraft,
            long nowTicks, ValuationPolicy policy)
        {
            using var aliases = Terms.Rows.Count > 0 ? new ScopedMarketReadSet.CheckoutAliasRead(owner) : null;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using (var freshnessTiming = FramePacingProbe.MeasureCheckoutWork(0, FramePacingProbe.CheckoutPhase.AcceptFreshness))
            {
#endif
            if (OwnerEpoch != ProfileStore.OwnerEpoch || !SameReceipt(OwnerReceipt, receipt) ||
                nowTicks < Terms.IssuedTick || nowTicks >= Terms.ExpiresTick ||
                nowTicks < owner.lastEconomyUtcTicks || owner.runCheckpoints.Any(run => run == null || !run.settled) ||
                owner.economyReceipts.Any(row => row == null || row.id == Terms.QuoteId))
                throw new InvalidOperationException(Stale);
            if (CurrentCar(owner).instanceId != Terms.CarId || !Terms.Rows.MatchesRows(currentDraft))
                throw new InvalidOperationException("Cart changed. Review the updated cart.");

            // The same-revision dependency check catches equal-price asset or shelf changes.
            // A fresh total also checks the complete ordered cart and sale authorization.
            if (sources != null && (!sources.Matches(owner, aliases) || !CatalogMatches(owner.catalog)))
                throw new InvalidOperationException(Changed);
            policy ??= ValuationPolicy.Defaults();
            if (sources != null && !policyValues.Matches(policy))
                throw new InvalidOperationException("Pricing policy changed; review the cart again.");
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                freshnessTiming?.Complete();
            }
#endif

            if (Terms.Rows.Count == 0)
                return ScopedCartPayment.Apply(owner, Terms.CarId, input, quoted, policy, Terms.IssuedTick, nowTicks,
                    swap: preparedSwap);

            // Share the read-only lookups for this owner turn. Pricing and payment
            // keep independent ledgers and resolve product fallback separately.
            using var scope = OpenTotalScope(owner, aliases);
            CartQueryTotalResult current;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using (var totalTiming = FramePacingProbe.MeasureCheckoutWork(0, FramePacingProbe.CheckoutPhase.AcceptTotal))
            {
#endif
            current = Evaluate(owner, scope, Terms.CarId, input, nowTicks, policy);
            if (!SameTerms(quoted, current) || owner.cash < current.Total)
                throw new InvalidOperationException("Insufficient cash or changed prices; nothing purchased.");
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                totalTiming?.Complete();
            }
            using var paymentTiming = FramePacingProbe.MeasureCheckoutWork(0, FramePacingProbe.CheckoutPhase.AcceptPayment);
#endif

            var payment = ScopedCartPayment.Apply(owner, Terms.CarId, input, current, policy, Terms.IssuedTick, nowTicks,
                scope.GetCatalog(), checkoutAliases: aliases, swap: preparedSwap);
            if (!MatchesPaymentSupply(payment, current.PurchaseRows)) throw new InvalidOperationException(Changed);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            paymentTiming?.Complete();
#endif
            return payment;
        }

        static OwnedCar CurrentCar(PlayerProfile owner)
        {
            var car = owner.SelectedCar;
            if (car == null || car.instanceId != owner.selectedOwnedVehicleId || car.vehicleId != owner.selectedVehicleId)
                throw new InvalidOperationException("The selected vehicle is no longer available.");
            return car;
        }

        static CartQueryOperationScope OpenTotalScope(PlayerProfile owner, ScopedMarketReadSet.CheckoutAliasRead aliases)
            => new CartQueryOperationScope(owner, includeReadProvenance: false,
                trustTypedVehicleListingsProof: true, checkoutAliases: aliases);

        static CartQueryTotalResult Evaluate(PlayerProfile owner, CartQueryOperationScope scope, string carId,
            CartQueryInput input, long nowTicks, ValuationPolicy policy)
            => RequireTotal(OrderedCartQueryProjection.EvaluateCheckoutTotal(scope, carId, input,
                PrototypeGame.CartReservationsForQuery(owner), policy, new CartQueryClockInput(nowTicks)));

        static CartQueryTotalResult RequireTotal(CartQueryResult result)
        {
            var total = result.TotalResult;
            if (result.RequestError != null || total == null || !total.Success || !total.HasTotal)
                throw new InvalidOperationException(result.RequestError?.ErrorMessage ?? total?.ErrorMessage ?? Stale);
            return total;
        }

        bool CatalogMatches(MechanicalCatalog catalog)
        {
            if (readyCatalog != null) return readyCatalog.MatchesCurrent(catalog);
            if (catalog.parts.Count != coldCatalog.Length) return false;
            for (int i = 0; i < coldCatalog.Length; i++)
                if (!MarketCatalogLayout.SameAuthoredDefinition(catalog.parts[i], coldCatalog[i])) return false;
            return true;
        }

        static bool SameReceipt(SqliteStateOwnerReceipt left, SqliteStateOwnerReceipt right)
            => left.CommitId == right.CommitId && left.LedgerRevision == right.LedgerRevision &&
                left.Generation == right.Generation && left.ContentRevision == right.ContentRevision &&
                left.PhysicsIdentity == right.PhysicsIdentity;

        static bool SameTerms(CartQueryTotalResult quoted, CartQueryTotalResult current)
            => quoted.Total == current.Total &&
                SameRows(quoted.SaleRows, current.SaleRows, (left, right) =>
                    (left.RowIndex, left.Action, left.RawAssetId, left.IsUnit, left.RoundedPrice) ==
                    (right.RowIndex, right.Action, right.RawAssetId, right.IsUnit, right.RoundedPrice)) &&
                SameRows(quoted.PurchaseRows, current.PurchaseRows, (left, right) => PurchaseTerms(left) == PurchaseTerms(right)) &&
                SameRows(quoted.BlockChecks, current.BlockChecks, (left, right) =>
                    left.TargetCarId == right.TargetCarId && left.Drivable == right.Drivable &&
                    left.Errors.SequenceEqual(right.Errors)) &&
                SameRows(quoted.SupplyDeltas, current.SupplyDeltas, (left, right) =>
                    left.IsHold == right.IsHold && left.Before == right.Before && left.After == right.After &&
                    left.Positions.SequenceEqual(right.Positions));

        static (int, int, CartAction, string, string, int, int, int, int, int, int, int, int, int)
            PurchaseTerms(CartQueryPurchaseRow row)
            => (row.RowIndex, row.QuantityOrdinal, row.Action, row.DefinitionId, row.Role, row.RequiredUnits,
                row.BasePrice, row.Cost, row.Fee, row.LocalUnits, row.ExpressUnits, row.MarketSourceOrdinal,
                row.AvailableBefore, row.AvailableAfter);

        static bool MatchesPaymentSupply(ScopedCartPayment payment, CartQueryPurchaseRow[] terms)
        {
            if (payment.Supply.Count != (terms?.Length ?? 0)) return false;
            int index = 0;
            foreach (var effect in payment.Changes.Effects)
            {
                if (effect.Quote == null) continue;
                if (index >= payment.Supply.Count) return false;
                var paid = payment.Supply[index];
                var quoted = terms[index++];
                if (paid.RowIndex != quoted.RowIndex || paid.QuantityOrdinal != quoted.QuantityOrdinal ||
                    paid.StockSourceOrdinal != quoted.MarketSourceOrdinal || paid.LocalUnits + paid.HeldUnits != quoted.LocalUnits ||
                    paid.ExpressUnits != quoted.ExpressUnits || paid.Fee != quoted.Fee ||
                    effect.Quote.LocalUnits + effect.Quote.ExpressUnits != quoted.RequiredUnits ||
                    effect.Quote.Cost != quoted.Cost || effect.Quote.Cost - effect.Quote.Fee != quoted.BasePrice ||
                    effect.PaidAmount != quoted.Cost) return false;
            }
            return index == payment.Supply.Count;
        }

        static bool SameRows<T>(T[] left, T[] right, Func<T, T, bool> same)
        {
            if (left == null) return right == null;
            if (right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!same(left[i], right[i])) return false;
            return true;
        }
    }
}
