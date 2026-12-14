using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    // Owner-thread projection of the current stock/reservation algorithms.
    // It borrows the source graph only while open and never publishes mutations.
    internal sealed class ScopedMarketReadSet : IDisposable
    {
        PlayerProfile owner;
        Dictionary<string, NewPartStock> stockIndex;
        ArgumentException coldStockIndexFailure;
        Dictionary<string, NewPartStock> stockAliases;
        readonly Dictionary<NewPartStock, int> stockOverlay = new Dictionary<NewPartStock, int>(ReferenceComparer<NewPartStock>.Instance);
        readonly Dictionary<ReservedPartSupply, int> holdOverlay = new Dictionary<ReservedPartSupply, int>(ReferenceComparer<ReservedPartSupply>.Instance);
        readonly Dictionary<NewPartStock, int> stockGroups = new Dictionary<NewPartStock, int>(ReferenceComparer<NewPartStock>.Instance);
        readonly List<NewPartStock> stockGroupRows = new List<NewPartStock>();
        readonly Dictionary<ReservedPartSupply, int> holdGroups = new Dictionary<ReservedPartSupply, int>(ReferenceComparer<ReservedPartSupply>.Instance);
        readonly HashSet<ScopedSupplyLedger> ledgers = new HashSet<ScopedSupplyLedger>();
        MechanicalCatalog.LookupScope catalog;
        ICartCatalogRead sharedCatalog;
        CheckoutAliasRead checkoutAliases;
        bool forceCheckoutAliases;
        int nextHoldGroup;
        bool disposed;
        bool? usingCartReservationOverride;
        bool browserReservationCleared;

        ScopedMarketReadSet(PlayerProfile value,ICartCatalogRead reader=null, CheckoutAliasRead aliases=null)
        {
            owner = value;
            sharedCatalog=reader;
            checkoutAliases=aliases;
        }

        internal static ScopedMarketReadSet OpenBorrowed(PlayerProfile owner) => new ScopedMarketReadSet(owner);
        internal static ScopedMarketReadSet OpenBorrowed(PlayerProfile owner,ICartCatalogRead reader) => new ScopedMarketReadSet(owner,reader);
        internal static ScopedMarketReadSet OpenBorrowedForCheckout(PlayerProfile owner, CheckoutAliasRead aliases)
        {
            aliases?.Validate(owner);
            return new ScopedMarketReadSet(owner, null, aliases);
        }
        internal static ScopedMarketReadSet OpenBorrowedForCheckout(PlayerProfile owner, ICartCatalogRead reader,
            CheckoutAliasRead aliases)
        {
            aliases?.Validate(owner);
            return new ScopedMarketReadSet(owner, reader, aliases);
        }
        internal bool IsDisposed => disposed;

        // Immutable raw alias lookup shared by the checkout owner turn. Every
        // market scope keeps its own quantity, hold and fallback overlays.
        internal sealed class CheckoutAliasRead : IDisposable
        {
            readonly PlayerProfile owner;
            readonly PartsStockState market;
            Dictionary<string, NewPartStock> aliases;
            bool disposed;
#if UNITY_EDITOR
            internal int BuildCount { get; private set; }
#endif

            internal CheckoutAliasRead(PlayerProfile owner)
            {
                this.owner = owner;
                market = owner?.inventory?.market;
            }

            void Check()
            {
                if (disposed) throw new ObjectDisposedException(nameof(CheckoutAliasRead));
                if (owner == null || !ReferenceEquals(owner.inventory?.market, market))
                    throw new InvalidOperationException("Checkout market changed during alias read.");
            }

            internal void ThrowIfDisposed()
            {
                if (disposed) throw new ObjectDisposedException(nameof(CheckoutAliasRead));
            }

            internal void Validate(PlayerProfile candidate)
            {
                Check();
                if (!ReferenceEquals(owner, candidate))
                    throw new InvalidOperationException("Checkout alias read belongs to another owner.");
            }

            internal void EnsureForScope(PlayerProfile candidate)
            {
                Validate(candidate);
                EnsureBuilt();
            }

            internal bool TryGetForScope(PlayerProfile candidate, string id, out NewPartStock row)
            {
                ThrowIfDisposed();
                if (!ReferenceEquals(owner, candidate))
                    throw new InvalidOperationException("Checkout alias read belongs to another owner.");
                return aliases.TryGetValue(id, out row);
            }

            void EnsureBuilt()
            {
                Check();
                if (aliases != null) return;
                var built = new Dictionary<string, NewPartStock>(market.parts?.Count ?? 0, StringComparer.Ordinal);
                foreach (var row in market.parts)
                    foreach (string id in row.definitions)
                        built.Add(id, row);
                aliases = built;
#if UNITY_EDITOR
                BuildCount++;
#endif
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                aliases = null;
            }
        }

        internal void SetUsingCartReservation(bool value)
        {
            Check();
            usingCartReservationOverride = value;
        }

        // Browser's explicit follow-up replay has the post-clear reservation
        // view while retaining the stock overlay accumulated by earlier rows.
        internal void ClearCartReservationForBrowser()
        {
            Check();
            browserReservationCleared = true;
        }

        bool UsingCartReservation
        {
            get { Check(); return usingCartReservationOverride ?? owner.inventory.usingCartReservation; }
        }

        internal StockResolution Stock(PartDefinition request)
        {
            return ResolveStock(request).Snapshot;
        }

        internal void InspectLiveAliases()
        {
            Check();
            forceCheckoutAliases = true;
        }

        // The Cart source fence needs the first shelf position and source
        // values. It does not consume stock or track all aliased positions.
        internal bool TryReadStockSource(PartDefinition request, out (int Ordinal, int Units, int DeliveryPercent) source,
            bool inspectLiveAliases = false)
        {
            Check();
            var market = owner.inventory.market;
            if (inspectLiveAliases) InspectLiveAliases();
            if (stockIndex == null && (market.index == null || forceCheckoutAliases))
            {
                try { EnsureColdStockIndex(market, forceCheckoutAliases); }
                catch (ArgumentException)
                {
                    // A malformed cold index cannot prove a missing or resolved
                    // row. The Cart view keeps a shelf snapshot for this case.
                    stockIndex = null;
                    source = default;
                    return false;
                }
            }
            var row = ResolveStockRow(request);
            source = row == null ? (-1, 0, 10) : (market.parts?.IndexOf(row) ?? -1, row.units, row.deliveryPercent);
            return true;
        }

        internal bool CausedColdStockIndexFailure(Exception error) => ReferenceEquals(error, coldStockIndexFailure);

        internal int Available(PartDefinition request)
        {
            Check();
            var stock = ResolveStock(request).Snapshot;
            int held = Held(request, true);
            return Math.Max(0, (stock.Found ? CurrentStock(stock.IdentityGroup) : 0) - held);
        }

        internal int Held(PartDefinition request, bool currentOnly = false)
        {
            Check();
            var p = owner;
            if (browserReservationCleared || !CartReservations.Active(p)) return 0;
            var row = ResolveStockRow(request);
            RegisterStockReferenceGroup(row);
            var supply = p.inventory.cart.supply;
            return supply.Where(hold => (!currentOnly || hold.generation == p.inventory.market.generation) &&
                    (hold.definitionId == request.id || row != null && row.definitions.Contains(hold.definitionId)))
                .Sum(hold => CurrentHold(hold));
        }

        internal ScopedSupplyQuote Quote(PartDefinition request, int count, bool unit = false, int quantity = 1)
        {
            Check();
            var stock = Stock(request);
            int available = Available(request) + (UsingCartReservation ? Held(request) : 0);
            int units = unit ? 1 : count;
            int price = unit ? InventoryPricing.NewUnit(request, count) : request.price;
            return ScopedSupplyQuote.From(PartsMarket.Calculate(available, stock.Found ? stock.DeliveryPercent : 10, units, price, quantity));
        }

        internal ConsumeResult Consume(PartDefinition request, int count, bool unit = false)
        {
            Check();
            var quote = Quote(request, count, unit);
            var stock = ResolveStock(request);
            int left = quote.LocalUnits;
            var holdBefore = new Dictionary<ReservedPartSupply,int>(ReferenceComparer<ReservedPartSupply>.Instance);
            var stockBefore = new Dictionary<NewPartStock,int>(ReferenceComparer<NewPartStock>.Instance);
            if (!browserReservationCleared && UsingCartReservation && CartReservations.Active(owner))
            {
                var matching = owner.inventory.cart.supply.Where(hold => hold.definitionId == request.id || stock.Snapshot.Found && StockContains(stock.Snapshot.IdentityGroup, hold.definitionId)).OrderBy(value => value.generation);
                foreach (var hold in matching)
                {
                    int before = CurrentHold(hold);
                    int take = Math.Min(left, before);
                    if(!holdBefore.ContainsKey(hold))holdBefore.Add(hold,before);
                    SetHold(hold, before - take);
                    left -= take;
                    if (stock.Snapshot.Found && hold.generation == owner.inventory.market.generation)
                    {
                        if(!stockBefore.ContainsKey(stock.Source))stockBefore.Add(stock.Source,CurrentStock(stock.Snapshot.IdentityGroup));
                        SetStockByGroup(stock.Snapshot.IdentityGroup, CurrentStock(stock.Snapshot.IdentityGroup) - take);
                    }
                }
            }
            if (stock.Snapshot.Found)
            {
                if(!stockBefore.ContainsKey(stock.Source))stockBefore.Add(stock.Source,CurrentStock(stock.Snapshot.IdentityGroup));
                SetStockByGroup(stock.Snapshot.IdentityGroup, CurrentStock(stock.Snapshot.IdentityGroup) - left);
            }
            var holdDeltas=new List<ScopedQuantityDelta>();foreach(var pair in holdBefore)if(pair.Value!=CurrentHold(pair.Key))holdDeltas.Add(Delta(pair.Key,pair.Value,CurrentHold(pair.Key)));
            var stockDeltas=new List<ScopedQuantityDelta>();foreach(var pair in stockBefore)if(pair.Value!=CurrentStock(stockGroups[pair.Key]))stockDeltas.Add(Delta(pair.Key,pair.Value,CurrentStock(stockGroups[pair.Key])));
            return new ConsumeResult(quote, stockDeltas, holdDeltas);
        }

        internal ScopedSupplyLedger OpenDefaultLedger(bool includeReserved = false)
            => OpenLedger(includeReserved, null);

        internal ScopedSupplyLedger OpenTotalLedger(CartQueryInput input, bool includeReserved, bool includeHeldWithoutShelf = false)
        {
            var directAliases = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < input.Count; i++)
            {
                var line = input.RowAt(i);
                if (!line.IsNull && line.DefinitionId != null &&
                    (line.Action == CartAction.NewSet || line.Action == CartAction.NewUnits))
                    directAliases.Add(line.DefinitionId);
            }
            return OpenLedger(includeReserved, directAliases, includeHeldWithoutShelf);
        }

        ScopedSupplyLedger OpenLedger(bool includeReserved, HashSet<string> directAliases, bool includeHeldWithoutShelf = false)
        {
            Check();
            var ledger = new ScopedSupplyLedger(this, owner, includeReserved, directAliases, includeHeldWithoutShelf);
            ledgers.Add(ledger);
            return ledger;
        }

        PartProductValue CatalogProduct(string id)
        {
            var definition = FindDefinitionValue(id);
            return definition == null ? null : PartProductValue.Capture(definition);
        }

        PartDefinition FindDefinitionValue(string id)
        {
            Check();
            if (sharedCatalog != null) return sharedCatalog.FindDefinition(id);
            if (catalog == null) catalog = owner.catalog.OpenLookupScope();
            return catalog.FindDefinitionValue(id);
        }

        bool ProductEquivalent(PartProductValue left, PartProductValue right) => Equivalent(left, right);

        void Check()
        {
            if (disposed) throw new ObjectDisposedException(nameof(ScopedMarketReadSet));
            checkoutAliases?.ThrowIfDisposed();
        }

        NewPartStock StockReferenceForGroup(int group)
        {
            Check();
            return group >= 0 && group < stockGroupRows.Count ? stockGroupRows[group] : null;
        }

        int CurrentStock(int group)
        {
            Check();
            var row = StockReferenceForGroup(group);
            if (row == null) return 0;
            return stockOverlay.TryGetValue(row, out var value) ? value : row.units;
        }
        int RegisterAndReadSourceStockUnits(NewPartStock stock, out int group)
        {
            // Preserve the original eager null-row dereference before registering
            // the stock reference group.
            Check();
            int sourceUnits = stock.units;
            group = RegisterStockReferenceGroup(stock);
            return stockOverlay.TryGetValue(stock, out var overlayUnits) ? overlayUnits : sourceUnits;
        }

        int RegisterStockReferenceGroup(NewPartStock stock)
        {
            if (stock == null) return -1;
            if (stockGroups.TryGetValue(stock, out var group)) return group;
            group = stockGroupRows.Count;
            stockGroupRows.Add(stock);
            stockGroups.Add(stock, group);
            return group;
        }

        int CurrentHold(ReservedPartSupply hold)
        {
            Check();
            return holdOverlay.TryGetValue(hold, out var value) ? value : hold.units;
        }

        void SetHold(ReservedPartSupply hold, int units)
        {
            Check(); holdOverlay[hold] = units;
        }

        StockResolution StockByReference(NewPartStock stock)=>SnapshotStock(stock);
        void SetStockGroup(int group,int units)=>SetStockByGroup(group,units);
        static int ProductHash(PartProductValue value){if(!value.TryGetProductHashCode(out var hash))throw new InvalidOperationException("Unsupported product value in scoped market lookup.");return hash;}
        static bool Equivalent(PartProductValue left, PartProductValue right)
        {
            if (!left.TryProductEquivalent(right, out var same)) throw new InvalidOperationException("Unsupported product value in scoped market lookup.");
            return same;
        }

        void EnsureColdStockIndex(PartsStockState market, bool inspectLiveAliases = false)
        {
            if(stockIndex!=null||market.index!=null&&!inspectLiveAliases)return;
            if (checkoutAliases != null)
            {
                try { checkoutAliases.EnsureForScope(owner); }
                catch (ArgumentException error)
                {
                    coldStockIndexFailure = error;
                    throw;
                }
                return;
            }
            stockIndex=new Dictionary<string,NewPartStock>(StringComparer.Ordinal);
            try
            {
                foreach(var row in market.parts)foreach(string definitionId in row.definitions)stockIndex.Add(definitionId,row);
            }
            catch (ArgumentException error)
            {
                coldStockIndexFailure=error;
                throw;
            }
        }
        bool TryIndexedStock(PartsStockState market,string id,out NewPartStock stock)
        {
            if(stockIndex!=null)return stockIndex.TryGetValue(id,out stock);
            if(stockAliases!=null&&stockAliases.TryGetValue(id,out stock))return true;
            if (checkoutAliases != null && (forceCheckoutAliases || market.index == null))
                return checkoutAliases.TryGetForScope(owner, id, out stock);
            return market.index.TryGetValue(id,out stock);
        }
        void CacheStockAlias(PartsStockState market,string id,NewPartStock row)
        {
            if(stockIndex!=null)stockIndex[id]=row;
            else {if(stockAliases==null)stockAliases=new Dictionary<string,NewPartStock>(market.index?.Comparer ?? StringComparer.Ordinal);stockAliases[id]=row;}
        }

        StockResolution SnapshotStock(NewPartStock row)
        {
            if(row==null)return StockResolution.Missing;
            int ordinal = -1;
            var rows = owner.inventory.market.parts;
            var positions = new List<int>();
            for (int i = 0; rows!=null && i < rows.Count; i++)
                if (ReferenceEquals(rows[i], row)) { positions.Add(i); if (ordinal < 0) ordinal = i; }
            int group = RegisterStockReferenceGroup(row);
            return new StockResolution(true, ordinal, group, CurrentStock(group), row.initialUnits, row.deliveryPercent, positions);
        }

        ResolvedStock ResolveStock(PartDefinition request)
        {
            var row = ResolveStockRow(request);
            return new ResolvedStock(row, SnapshotStock(row));
        }

        NewPartStock ResolveStockRow(PartDefinition request)
        {
            Check();var market=owner.inventory.market;EnsureColdStockIndex(market, forceCheckoutAliases);
            if(TryIndexedStock(market,request.id,out var stock))return stock;
            using var measure=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.MarketStockFallback);
            var product=PartProductValue.Capture(request);
            if(market.parts==null)throw new ArgumentNullException("source");
            for(int rowIndex=0;rowIndex<market.parts.Count;rowIndex++)
            {
                var row=market.parts[rowIndex];
                if(row.definitions==null)throw new ArgumentNullException("source");
                foreach(string id in row.definitions)
                {
                    var existing=CatalogProduct(id);
                    if(existing!=null&&Equivalent(product,existing)){CacheStockAlias(market,request.id,row);return row;}
                }
            }
            return null;
        }
        readonly struct ResolvedStock{internal readonly NewPartStock Source;internal readonly StockResolution Snapshot;internal ResolvedStock(NewPartStock source,StockResolution snapshot){Source=source;Snapshot=snapshot;}}

        int GroupForHold(ReservedPartSupply hold)
        {
            if (!holdGroups.TryGetValue(hold, out var group)) holdGroups[hold] = group = nextHoldGroup++;
            return group;
        }

        ScopedQuantityDelta Delta(NewPartStock row, int before, int after)
        {
            int group = stockGroups[row];
            var positions = new List<int>(); var rows = owner.inventory.market.parts;
            for (int i = 0; rows!=null && i < rows.Count; i++) if (ReferenceEquals(rows[i], row)) positions.Add(i);
            return new ScopedQuantityDelta(group, before, after, positions);
        }

        ScopedQuantityDelta Delta(ReservedPartSupply hold, int before, int after)
        {
            int group = GroupForHold(hold);
            var positions = new List<int>(); var rows = owner.inventory.cart.supply;
            for (int i = 0; rows!=null && i < rows.Count; i++) if (ReferenceEquals(rows[i], hold)) positions.Add(i);
            return new ScopedQuantityDelta(group, before, after, positions);
        }

        bool StockContains(int group, string id)
        {
            var stock = StockReferenceForGroup(group);
            return stock != null && stock.definitions.Contains(id);
        }

        void SetStockByGroup(int group, int value)
        {
            var stock = StockReferenceForGroup(group);
            if (stock != null) stockOverlay[stock] = value;
        }

        public void Dispose()
        {
            if (disposed) return;
            foreach (var ledger in ledgers.ToArray()) ledger.CloseFromOwner();
            ledgers.Clear();
            stockIndex = null;
            stockAliases = null;
            stockOverlay.Clear(); holdOverlay.Clear(); stockGroups.Clear(); stockGroupRows.Clear(); holdGroups.Clear();
            catalog?.Dispose(); catalog=null; sharedCatalog=null; checkoutAliases=null; usingCartReservationOverride=null; owner = null; disposed = true;
        }

    internal sealed class ScopedSupplyLedger
    {
        ScopedMarketReadSet parent;
        PlayerProfile owner;
        readonly Dictionary<string, NewPartStock> stocks = new Dictionary<string, NewPartStock>(StringComparer.Ordinal);
        readonly Dictionary<int, int> remaining = new Dictionary<int, int>();
        int[] denseRemaining;
        bool[] denseRemainingInitialized;
        readonly HashSet<string> directAliases;
        readonly bool includeHeldWithoutShelf;
        Dictionary<string, int> heldWithoutShelf;
        Dictionary<int,List<ProductStock>> products;
        readonly struct ProductStock{internal readonly NewPartStock Stock;internal readonly PartProductValue Product;internal ProductStock(NewPartStock stock,PartProductValue product){Stock=stock;Product=product;}}

        internal ScopedSupplyLedger(ScopedMarketReadSet scope, PlayerProfile profile, bool includeReserved,
            HashSet<string> directAliases, bool includeHeldWithoutShelf)
        {
            parent = scope; owner = profile;
            this.directAliases = directAliases;
            bool reserved = CartReservations.Active(profile);
            this.includeHeldWithoutShelf = includeHeldWithoutShelf && includeReserved && reserved;
            if (directAliases != null && !reserved)
            {
                int shelfCount = profile.inventory.market.parts.Count;
                int capacity = checked(scope.stockGroupRows.Count + shelfCount);
                denseRemaining = new int[capacity];
                denseRemainingInitialized = new bool[capacity];
            }
            bool captureHolds = reserved && directAliases != null;
            Dictionary<string, (int Current, int All)> heldByAlias = null;
            foreach (var stock in profile.inventory.market.parts)
            {
                int initialUnits=scope.RegisterAndReadSourceStockUnits(stock,out int group);
                SetRemaining(group, initialUnits);
                if (reserved)
                {
                    var definition = scope.FindDefinitionValue(stock.definitions[0]);
                    if (captureHolds)
                    {
                        captureHolds = false;
                        if (definition != null) heldByAlias = CaptureLedgerHolds();
                    }
                    if (heldByAlias != null && definition != null && TryReadLedgerHolds(definition, heldByAlias, includeReserved, out var held))
                        SetRemaining(group, Math.Max(0, initialUnits - held.Current) + (includeReserved ? held.All : 0));
                    else
                    {
                        var heldNow = Held(definition, true);
                        SetRemaining(group, Math.Max(0, initialUnits - heldNow) + (includeReserved ? Held(definition) : 0));
                    }
                }
                // Preserve the whole ordered shelf scan and the dictionary's
                // null-key failure, even for rows Total does not price.
                foreach (string id in stock.definitions)
                    if (directAliases == null || id == null || directAliases.Contains(id)) stocks[id] = stock;
            }
        }

        Dictionary<string, (int Current, int All)> CaptureLedgerHolds()
        {
            // This optimization requires the owner-thread Total reader without a
            // definition observer. Leave custom readers on the ordered reads.
            if (parent.browserReservationCleared || parent.sharedCatalog is not CartQueryDeferredCatalogRead reader ||
                !reader.TryBorrowDefinitionOrdinals(out _, out _)) return null;
            var supply = owner.inventory.cart.supply;
            if (supply == null) return null;
            using var timing = CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.TotalReservationCapture);
            var totals = new Dictionary<string, (int Current, int All)>(StringComparer.Ordinal);
            int generation = owner.inventory.market.generation;
            int allUnits = 0;
            foreach (var hold in supply)
            {
                if (hold?.definitionId == null) return null;
                int units = parent.CurrentHold(hold);
                // Stay within the entire domain of the original checked sums.
                // Malformed or unbounded input follows their exact error order.
                if (units < 0 || units > int.MaxValue - allUnits) return null;
                allUnits += units;
                totals.TryGetValue(hold.definitionId, out var prior);
                totals[hold.definitionId] = (prior.Current + (hold.generation == generation ? units : 0), prior.All + units);
            }
            return totals;
        }

        bool TryReadLedgerHolds(PartDefinition request, Dictionary<string, (int Current, int All)> totals, bool includeReserved,
            out (int Current, int All) held)
        {
            // Resolve through the same market index and product fallback as Held.
            // The ledger's separate alias map can select a different source row.
            var row = parent.ResolveStockRow(request);
            parent.RegisterStockReferenceGroup(row);
            totals.TryGetValue(request.id, out held);
            if (row == null)
            {
                // A miss is not cached. The first product search may repair its
                // private catalogue index before the second legacy stock read.
                if (includeReserved) held.All = Held(request);
                return true;
            }
            var aliases = row.definitions;
            if (aliases == null) return false;
            for (int index = 0; index < aliases.Count; index++)
            {
                string alias = aliases[index];
                if (alias == null || alias == request.id || !totals.TryGetValue(alias, out var value) ||
                    aliases.IndexOf(alias) != index) continue;
                held.Current += value.Current;
                held.All += value.All;
            }
            return true;
        }

        internal int Held(PartDefinition request, bool currentOnly = false)
        {
            Check();
            return parent.Held(request,currentOnly);
        }

        internal int Available(PartDefinition request)
        {
            Check();
            var stock = Find(request);
            return stock.Found ? GetRemaining(stock.IdentityGroup) : AvailableHeldWithoutShelf(request);
        }

        internal ScopedSupplyQuote Quote(PartDefinition request, int units, int basePrice, int quantity = 1)
        {
            Check();
            var stock = Find(request);
            int available = stock.Found ? GetRemaining(stock.IdentityGroup) : AvailableHeldWithoutShelf(request);
            return ScopedSupplyQuote.From(PartsMarket.Calculate(available, stock.Found ? stock.DeliveryPercent : 10, units, basePrice, quantity));
        }

        internal SupplyTakeResult Take(PartDefinition request, int units, int basePrice, int quantity = 1, bool consume = false)
        {
            Check();
            var stock = Find(request);
            int available = stock.Found ? GetRemaining(stock.IdentityGroup) : AvailableHeldWithoutShelf(request);
            var quote = ScopedSupplyQuote.From(PartsMarket.Calculate(available, stock.Found ? stock.DeliveryPercent : 10, units, basePrice, quantity));
            if (!stock.Found)
            {
                if (available > 0) heldWithoutShelf[request.id] = available - quote.LocalUnits;
                return new SupplyTakeResult(quote, null);
            }
            int before = available;
            int after = available - quote.LocalUnits;
            SetRemaining(stock.IdentityGroup, after);
            if(!consume)return new SupplyTakeResult(quote,null);
            before=parent.CurrentStock(stock.IdentityGroup);
            parent.SetStockGroup(stock.IdentityGroup,after);
            return new SupplyTakeResult(quote, new ScopedQuantityDelta(stock.IdentityGroup, before, after, stock.Positions));
        }

        int AvailableHeldWithoutShelf(PartDefinition request)
        {
            if (!includeHeldWithoutShelf) return 0;
            heldWithoutShelf ??= new Dictionary<string, int>(StringComparer.Ordinal);
            if (!heldWithoutShelf.TryGetValue(request.id, out int units))
            {
                units = Held(request);
                heldWithoutShelf.Add(request.id, units);
            }
            return units;
        }

        StockResolution Find(PartDefinition request)
        {
            Check();
            if (stocks.TryGetValue(request.id, out var stock)) return stock==null?StockResolution.Missing:Resolve(stock);
            if (directAliases != null && !directAliases.Contains(request.id))
            {
                foreach (var row in owner.inventory.market.parts)
                    if (row.definitions.Contains(request.id)) stock = row;
                if (stock != null)
                {
                    stocks[request.id] = stock;
                    return Resolve(stock);
                }
            }
            using var measure=CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.LedgerStockFallback);
            if (products == null)
            {
                products = new Dictionary<int,List<ProductStock>>();
                foreach (var row in owner.inventory.market.parts)
                    foreach (string id in row.definitions)
                    {
                        var productValue = parent.CatalogProduct(id);
                        if (productValue != null)
                        {
                            int key=ScopedMarketReadSet.ProductHash(productValue);
                            if(!products.TryGetValue(key,out var bucket))products[key]=bucket=new List<ProductStock>();
                            bool equal=false;foreach(var known in bucket)if(parent.ProductEquivalent(known.Product,productValue)){equal=true;break;}
                            if(!equal)bucket.Add(new ProductStock(row,productValue));
                        }
                    }
            }
            var product = PartProductValue.Capture(request);
            int productKey=ScopedMarketReadSet.ProductHash(product);stock=null;
            if(products.TryGetValue(productKey,out var candidates))foreach(var candidate in candidates)if(parent.ProductEquivalent(product,candidate.Product)){stock=candidate.Stock;break;}
            stocks[request.id] = stock;
            return stock == null ? StockResolution.Missing : Resolve(stock);
        }

        StockResolution Resolve(NewPartStock stock)
        {
            var snapshot = parent.StockByReference(stock);
            return snapshot.WithUnits(GetRemaining(snapshot.IdentityGroup));
        }

        int GetRemaining(int group)
        {
            if (denseRemaining != null && (uint)group < (uint)denseRemaining.Length &&
                denseRemainingInitialized[group]) return denseRemaining[group];
            // Use the original dictionary lookup for groups the scan never reached.
            return remaining[group];
        }

        void SetRemaining(int group, int value)
        {
            if (denseRemaining == null)
            {
                remaining[group] = value;
                return;
            }
            // Dense storage is sized for every pre-existing group plus every
            // shelf row registered by this ordered constructor pass.
            denseRemaining[group] = value;
            denseRemainingInitialized[group] = true;
        }

        void Check()
        {
            if (parent == null || owner == null) throw new ObjectDisposedException(nameof(ScopedSupplyLedger));
            parent.Check();
        }

        internal void CloseFromOwner()
        {
            parent = null; owner = null; stocks.Clear(); remaining.Clear(); products?.Clear(); products = null;
            heldWithoutShelf = null;
            denseRemaining = null;
            denseRemainingInitialized = null;
        }
    }
    }

    internal sealed class StockResolution
    {
        internal static readonly StockResolution Missing = new StockResolution(false, -1, -1, 0, 0, 10, Array.Empty<int>());
        readonly int[] positions;
        internal readonly bool Found;
        internal readonly int RowOrdinal, IdentityGroup, Units, InitialUnits, DeliveryPercent;
        internal int[] Positions => (int[])positions.Clone();
        internal StockResolution(bool found, int row, int group, int units, int initial, int delivery, IEnumerable<int> positions)
        { Found = found; RowOrdinal = row; IdentityGroup = group; Units = units; InitialUnits = initial; DeliveryPercent = delivery; this.positions = positions == null ? Array.Empty<int>() : new List<int>(positions).ToArray(); }
        internal StockResolution WithUnits(int units) => new StockResolution(Found, RowOrdinal, IdentityGroup, units, InitialUnits, DeliveryPercent, positions);
    }

    internal sealed class ScopedSupplyQuote
    {
        internal readonly int Cost, Fee, LocalUnits, ExpressUnits;
        internal ScopedSupplyQuote(int cost, int fee, int local, int express) { Cost = cost; Fee = fee; LocalUnits = local; ExpressUnits = express; }
        internal static ScopedSupplyQuote From(SupplyQuote quote) => new ScopedSupplyQuote(quote.cost, quote.fee, quote.localUnits, quote.expressUnits);
    }

    internal sealed class ScopedQuantityDelta
    {
        readonly int[] positions;
        internal readonly int IdentityGroup, Before, After;
        internal int[] Positions => (int[])positions.Clone();
        internal ScopedQuantityDelta(int group, int before, int after, IEnumerable<int> positions)
        { IdentityGroup = group; Before = before; After = after; this.positions = positions == null ? Array.Empty<int>() : new List<int>(positions).ToArray(); }
    }

    internal sealed class ConsumeResult
    {
        readonly ScopedQuantityDelta[] stockDeltas, holdDeltas;
        internal readonly ScopedSupplyQuote Quote;
        internal ScopedQuantityDelta[] StockDeltas => (ScopedQuantityDelta[])stockDeltas.Clone();
        internal ScopedQuantityDelta[] HoldDeltas => (ScopedQuantityDelta[])holdDeltas.Clone();
        internal ConsumeResult(ScopedSupplyQuote quote, IEnumerable<ScopedQuantityDelta> stocks, IEnumerable<ScopedQuantityDelta> holds)
        { Quote = quote; stockDeltas = stocks == null ? Array.Empty<ScopedQuantityDelta>() : new List<ScopedQuantityDelta>(stocks).ToArray(); holdDeltas = holds == null ? Array.Empty<ScopedQuantityDelta>() : new List<ScopedQuantityDelta>(holds).ToArray(); }
    }

    internal sealed class SupplyTakeResult
    {
        internal readonly ScopedSupplyQuote Quote;
        internal readonly ScopedQuantityDelta StockDelta;
        internal SupplyTakeResult(ScopedSupplyQuote quote, ScopedQuantityDelta delta) { Quote = quote; StockDelta = delta; }
    }

    internal sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();
        public bool Equals(T left, T right) => ReferenceEquals(left, right);
        public int GetHashCode(T value) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
    }
}
