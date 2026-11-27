using System;
using System.Diagnostics;

namespace DragLab.Domain.Mechanics
{
    // Opt-in timing on the synchronous owner thread. The observer owns only ticks.
    internal static class CartQueryWorkTiming
    {
        internal enum Phase
        {
            TotalMarketSetup, QuoteValidation, VehicleListings, VehicleListingCore, PartsMarketValidation, TotalSupplyPrice,
            MarketStockFallback, LedgerStockFallback, PhysicalBuildFacts, PhysicalResolve, PhysicalPrepare,
            PhysicalCalculate, PhysicalTransition, PhysicalSnapshot, PhysicalStats,
            SourceHeader, SourceAssets, SourceBuilds, SourceDefinitions, SourceStock, SourceJobs, SourceQueryInput,
            PhysicalApplySnapshot, PhysicalBuildSnapshot, PhysicalHealthySnapshot,
            PartsMarketShelfValidation, PartsMarketReservationValidation, PartsMarketIdentityValidation,
            PartsMarketEngineValidation, PartsMarketShelfIndexed, TotalReservationCapture,
            MarketFenceCapture, MarketFenceVerify, LooseSaleCatalogWrapper, LooseSaleRows, ListingProofStore,
            BrowserOffer, BrowserOfferCore, BrowserOfferChanges, BrowserPurchaseDraft, Count
        }

        [ThreadStatic] static long[] current;

        internal static Attachment Attach(long[] ticks) => new Attachment(ticks);
        internal readonly struct Attachment : IDisposable
        {
            readonly long[] previous;
            internal Attachment(long[] ticks)
            {
                previous = current;
                current = ticks;
            }
            public void Dispose() => current = previous;
        }

        internal static Sample Measure(Phase phase) => new Sample(current, (int)phase);
        internal readonly struct Sample : IDisposable
        {
            readonly long[] ticks;
            readonly int phase;
            readonly long start;
            internal Sample(long[] ticks, int phase)
            {
                this.ticks = ticks;
                this.phase = phase;
                start = ticks == null ? 0 : Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (ticks != null) ticks[phase] += Stopwatch.GetTimestamp() - start;
            }
        }
    }
}
