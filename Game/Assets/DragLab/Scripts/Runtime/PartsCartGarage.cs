using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    public sealed partial class PrototypeGame
    {
        string partsPage="Shop",cartOwner,inventoryStorage=SharedInventory.Garage;
        readonly List<PartCartLine> cart=new List<PartCartLine>();
        readonly Dictionary<string,string> unitOffers=new Dictionary<string,string>();
        readonly Dictionary<string,PartInstance> offerTemplates=new Dictionary<string,PartInstance>();
        CartRowsSnapshot pricedRows;
        CartPreviewSources pricedSources;
        int?[] cartRowPrices=Array.Empty<int?>();
        string offerTemplateKey,cartPriceKey,cartError;
        int cartTotal,moveDestination;
        bool previewCart,inventoryAllCategories,inventoryCompatibleOnly;
        internal sealed class CartPreviewSources
        {
            readonly NativePartsOwnerContext context;
            readonly WeakReference<PlayerProfile> owner;
            readonly WeakReference<MechanicalCatalog> catalog;
            readonly ReservedBuildContext reservations;
            readonly WeakReference<CartReservationState> hold;
            readonly CartRowsSnapshot heldRows;
            readonly (string Id, int Units, int Generation)[] heldSupply;
            readonly (int Version, int Start, int Generation, string Car) holdHeader;
            readonly (string Id, InventoryKind Kind, string Name)[] storage;
            readonly (WeakReference<OwnedCar> Car, string Id, string Model, string Engine, string Job, bool Rebuild, ReservedBuildValues Build)[] cars;
            readonly (string Id, WeakReference<EngineAssemblyInstance> Engine, string Parent, string Model, string Storage, Tune Tune, (string Slot, string PartId)[] Slots, PartInstance[] Parts, string CustomName, FluidState Fluids)[] engines;
            readonly (string Id, WeakReference<OwnedCar> Car, string Name)[] checkoutCarNames;
            readonly (string Id, PartInstance Part, LooseEngineElement Unit, PartInstance DealerPart, LooseEngineElement DealerUnit, int? DealerPrice)[] assets;
            readonly (string Id, PartDefinition Definition)[] definitions;
            readonly (string Id, PartDefinition Definition)[] checkoutAliasDefinitions;
            readonly (string Id, WeakReference<NewPartStock> Row, int Units, int Initial, int Delivery, int Generation, bool Discovered, int Source, string[] Aliases)[] stock;
            readonly (WeakReference<NewPartStock> Row, int Units, int Initial, int Delivery, bool Discovered, string[] Aliases)[] unreadableShelf;
            readonly (WeakReference<AssignedGarageJob> Job, string Id, string Car, string Engine, string Hash, string Payload, string[] PartIds)[] jobs;
            readonly int stockCount;
            readonly int catalogRevision, marketGeneration, completedRuns, reputation, expires, cash;
            readonly long storageCommit, revision, economyClock;
            readonly bool unsettled, usesHold;
            readonly bool forCheckout;
            readonly string selectedOwnedVehicleId, selectedVehicleId;

            internal CartPreviewSources(PlayerProfile owner, OwnedCar selected, IReadOnlyList<PartCartLine> lines,
                bool forCheckout = false, ScopedMarketReadSet.CheckoutAliasRead checkoutAliases = null)
            {
                this.forCheckout = forCheckout;
                MechanicalCatalog authored = owner.catalog;
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceHeader))
                {
                    this.owner = Weak(owner);
                    context = NativePartsOwnerContext.Capture();
                    catalog = Weak(authored);
                    catalogRevision = authored.AuthoringRevision;
                    reservations = CartReservationsForQuery(owner);
                    var currentHold = owner.inventory.cart;
                    hold = Weak(currentHold);
                    holdHeader = (currentHold?.version ?? 0, currentHold?.createdRun ?? 0, currentHold?.generation ?? 0, currentHold?.carId);
                    heldRows = currentHold?.lines == null ? null : CartRowsSnapshot.Capture(currentHold.lines);
                    heldSupply = HoldSupply(currentHold);
                    expires = currentHold?.expiresRun ?? -1;
                    marketGeneration = owner.inventory.market?.generation ?? -1;
                    completedRuns = owner.vehicleStock.completedRuns;
                    reputation = owner.reputation;
                    cash = owner.cash;
                    storageCommit = owner.storageCommit;
                    revision = owner.revision;
                    economyClock = owner.lastEconomyUtcTicks;
                    unsettled = owner.runCheckpoints.Any(run => run == null || !run.settled);
                    usesHold = owner.inventory.usingCartReservation;
                    storage = owner.inventory.storage.Select(s => (s.id, s.kind, s.name)).ToArray();
                    if (forCheckout)
                    {
                        selectedOwnedVehicleId = owner.selectedOwnedVehicleId;
                        selectedVehicleId = owner.selectedVehicleId;
                        checkoutCarNames = owner.cars.Select(car => (car.instanceId, Weak(car), car.customName)).ToArray();
                    }
                }
                string[] assetIds;
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceAssets))
                {
                    assetIds = lines.Select(line => line.assetId).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToArray();
                    assets = assetIds.Select(id =>
                    {
                        var part = owner.parts.Find(p => p.instanceId == id);
                        var unit = owner.looseEngineElements.Find(u => u.element.id == id);
                        var dealer = owner.inventory.dealer.Find(s => s.Id == id);
                        return (id, part?.Copy(), NativePartsBaseReadSet.CopyUnitExact(unit), dealer?.part?.Copy(),
                            NativePartsBaseReadSet.CopyUnitExact(dealer?.unit), dealer?.paidPrice);
                    }).ToArray();
                }
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceBuilds))
                {
                    var capturedCars = new List<(WeakReference<OwnedCar>, string, string, string, string, bool, ReservedBuildValues)>();
                    var seenCars = new HashSet<OwnedCar>();
                    foreach (var car in owner.cars)
                    {
                        var slots = car.installed?.slots;
                        if (slots == null) continue;
                        foreach (var slot in slots)
                        {
                            if (Array.IndexOf(assetIds, slot?.partInstanceId) < 0) continue;
                            CaptureCar(car);
                            break;
                        }
                    }
                    foreach (var line in lines)
                        if (line.action == CartAction.Move && line.destination == InventoryKind.Car)
                            CaptureCar(owner.cars.Find(car => car.instanceId == line.destinationId));
                    CaptureCar(selected);

                    var capturedEngines = new List<(string, WeakReference<EngineAssemblyInstance>, string, string, string, Tune,
                        (string, string)[], PartInstance[], string, FluidState)>();
                    var seenEngines = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var line in lines)
                        if (line.action == CartAction.Move && line.destination == InventoryKind.Engine)
                            CaptureEngine(line.destinationId);
                    foreach (var asset in assets) CaptureEngine(asset.Part?.ownerId);
                    foreach (string id in assetIds) CaptureEngine(id);
                    engines = capturedEngines.ToArray();
                    cars = capturedCars.ToArray();

                    void CaptureCar(OwnedCar car)
                    {
                        if (car?.installed?.slots == null || !seenCars.Add(car)) return;
                        capturedCars.Add((Weak(car), car.instanceId, car.vehicleId, car.engineAssemblyId, car.garageJobId,
                            car.engineRebuild?.active == true, ReservedBuildValues.CaptureInspection(owner, car)));
                    }

                    void CaptureEngine(string id)
                    {
                        if (id == null || !seenEngines.Add(id)) return;
                        var engine = owner.engines.Find(value => value.instanceId == id);
                        if (forCheckout && engine != null && !string.IsNullOrEmpty(engine.parentVehicleId))
                            CaptureCar(owner.cars.Find(car => car.instanceId == engine.parentVehicleId));
                        var tune = engine?.tune?.Copy();
                        var slots = engine?.slots;
                        (string, string)[] bindings = null;
                        PartInstance[] parts = null;
                        if (slots != null)
                        {
                            bindings = new (string, string)[slots.Count];
                            parts = new PartInstance[slots.Count];
                            for (int i = 0; i < slots.Count; i++)
                            {
                                var slot = slots[i];
                                string partId = slot?.partInstanceId;
                                bindings[i] = (slot?.slot, partId);
                                parts[i] = owner.parts.Find(part => part.instanceId == partId)?.Copy();
                            }
                        }
                        capturedEngines.Add((id, Weak(engine), engine?.parentVehicleId, engine?.vehicleDefinitionId,
                            engine?.storageId, tune, bindings, parts,
                            forCheckout ? engine?.customName : null,
                            forCheckout ? engine?.fluids?.Copy() : null));
                    }
                }
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceDefinitions))
                {
                    var captured = new List<(string, PartDefinition)>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var line in lines) CaptureDefinition(line.definitionId);
                    foreach (var car in cars)
                        foreach (string id in car.Build.DefinitionIds()) CaptureDefinition(id);
                    foreach (var engine in engines)
                        if (engine.Parts != null)
                            foreach (var part in engine.Parts) CaptureDefinition(part?.definitionId);
                    foreach (var asset in assets)
                    {
                        CaptureDefinition(asset.Part?.definitionId);
                        CaptureDefinition(asset.Unit?.definitionId);
                        CaptureDefinition(asset.DealerPart?.definitionId);
                        CaptureDefinition(asset.DealerUnit?.definitionId);
                    }
                    definitions = captured.ToArray();

                    void CaptureDefinition(string id)
                    {
                        if (!string.IsNullOrEmpty(id) && seen.Add(id)) captured.Add((id, authored.Find(id)?.Copy()));
                    }
                }
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceStock))
                {
                    var stockIds = new List<string>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var line in lines)
                        if ((line.action == CartAction.NewSet || line.action == CartAction.NewUnits) && seen.Add(line.definitionId))
                            stockIds.Add(line.definitionId);
                    stock = CaptureStock(owner, stockIds, forCheckout, checkoutAliases);
                    checkoutAliasDefinitions = forCheckout && stock != null
                        ? stock.SelectMany(row => row.Aliases ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal)
                            .Select(id => (id, authored.Find(id)?.Copy())).ToArray()
                        : Array.Empty<(string Id, PartDefinition Definition)>();
                    var shelf = owner.inventory.market?.parts;
                    stockCount = shelf?.Count ?? 0;
                    if (stock == null)
                        unreadableShelf = shelf.Select(row => (Weak(row), row?.units ?? 0, row?.initialUnits ?? 0,
                            row?.deliveryPercent ?? 0, row?.discovered ?? false, row?.definitions?.ToArray())).ToArray();
                }
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceJobs))
                    jobs = owner.business?.jobs?.Select(job => (Weak(job), job?.id, job?.carId, job?.engineId, job?.snapshot,
                        job?.snapshotJson, job?.partIds?.ToArray())).ToArray();
            }

            static WeakReference<T> Weak<T>(T value) where T : class => value == null ? null : new WeakReference<T>(value);

            static bool SameSource<T>(WeakReference<T> captured, T current) where T : class
                => captured == null ? current == null : captured.TryGetTarget(out var target) && ReferenceEquals(target, current);

            static (string Id, int Units, int Generation)[] HoldSupply(CartReservationState state)
                => state?.supply?.Select(s => (s?.definitionId, s?.units ?? -1, s?.generation ?? -1)).ToArray();

            static (string Id, WeakReference<NewPartStock> Row, int Units, int Initial, int Delivery, int Generation, bool Discovered, int Source, string[] Aliases)[] CaptureStock(PlayerProfile owner, IEnumerable<string> ids, bool forCheckout,
                ScopedMarketReadSet.CheckoutAliasRead checkoutAliases = null)
            {
                using var shelf = checkoutAliases == null ? ScopedMarketReadSet.OpenBorrowed(owner) :
                    ScopedMarketReadSet.OpenBorrowedForCheckout(owner, checkoutAliases);
                var captured = new List<(string, WeakReference<NewPartStock>, int, int, int, int, bool, int, string[])>();
                foreach (string id in ids)
                {
                    var definition = owner.catalog.Find(id);
                    (int Ordinal, int Units, int DeliveryPercent) resolved = (-1, 0, 10);
                    if (definition != null && !shelf.TryReadStockSource(definition, out resolved,
                        inspectLiveAliases: forCheckout)) return null;
                    var source = resolved.Ordinal >= 0 ? owner.inventory.market.parts[resolved.Ordinal] : null;
                    captured.Add((id, Weak(source), resolved.Units,
                        forCheckout ? source?.initialUnits ?? 0 : 0,
                        resolved.DeliveryPercent,
                        forCheckout ? owner.inventory.market.generation : 0,
                        forCheckout && source?.discovered == true,
                        resolved.Ordinal, source?.definitions?.ToArray()));
                }
                return captured.ToArray();
            }

            internal bool Matches(PlayerProfile current, ScopedMarketReadSet.CheckoutAliasRead checkoutAliases = null)
            {
                if (!SameSource(owner, current) || !context.IsCurrent() || !SameSource(catalog, current.catalog) ||
                    current.catalog.AuthoringRevision != catalogRevision || current.revision != revision || current.storageCommit != storageCommit ||
                    current.inventory.market?.generation != marketGeneration || current.vehicleStock.completedRuns != completedRuns ||
                    current.cash != cash || current.reputation != reputation || current.lastEconomyUtcTicks != economyClock ||
                    current.inventory.usingCartReservation != usesHold || !ReferenceEquals(reservations, CartReservationsForQuery(current)) ||
                    current.runCheckpoints.Any(run => run == null || !run.settled) != unsettled) return false;
                if (forCheckout && (current.selectedOwnedVehicleId != selectedOwnedVehicleId ||
                    current.selectedVehicleId != selectedVehicleId || current.cars.Count != checkoutCarNames.Length)) return false;
                if (forCheckout)
                    for (int i = 0; i < checkoutCarNames.Length; i++)
                    {
                        var item = checkoutCarNames[i];
                        var live = current.cars[i];
                        if (item.Id != live?.instanceId || item.Name != live?.customName ||
                            !SameSource(item.Car, live)) return false;
                    }
                var currentHold = current.inventory.cart;
                if (!SameSource(hold, currentHold) || currentHold != null &&
                    (holdHeader != (currentHold.version, currentHold.createdRun, currentHold.generation, currentHold.carId) || currentHold.expiresRun != expires ||
                        !HeldRowsMatch(currentHold) || !HeldSupplyMatches(currentHold))) return false;
                if (!storage.SequenceEqual(current.inventory.storage.Select(s => (s.id, s.kind, s.name)))) return false;
                var activeJobs = current.business?.jobs;
                if (jobs?.Length != activeJobs?.Count) return false;
                for (int i = 0; i < (jobs?.Length ?? 0); i++)
                {
                    var captured = jobs[i];
                    var live = activeJobs[i];
                    if (!SameSource(captured.Job, live) || captured.Id != live?.id || captured.Car != live?.carId ||
                        captured.Engine != live?.engineId || captured.Hash != live?.snapshot || captured.Payload != live?.snapshotJson ||
                        captured.PartIds?.Length != live?.partIds?.Length ||
                        captured.PartIds != null && !captured.PartIds.SequenceEqual(live.partIds)) return false;
                }
                foreach (var item in cars)
                {
                    var car = current.cars.Find(c => c.instanceId == item.Id);
                    if (!SameSource(item.Car, car) || car.vehicleId != item.Model || car.engineAssemblyId != item.Engine ||
                        car.garageJobId != item.Job || (car.engineRebuild?.active == true) != item.Rebuild ||
                        !item.Build.MatchesInspection(current, car)) return false;
                }
                foreach (var item in assets)
                {
                    var dealer = current.inventory.dealer.Find(s => s.Id == item.Id);
                    if (!ReservedBuildValues.SamePartValues(item.Part, current.parts.Find(p => p.instanceId == item.Id)) ||
                        !NativePartsBaseReadSet.SameUnitExact(item.Unit, current.looseEngineElements.Find(u => u.element.id == item.Id)) ||
                        !ReservedBuildValues.SamePartValues(item.DealerPart, dealer?.part) ||
                        !NativePartsBaseReadSet.SameUnitExact(item.DealerUnit, dealer?.unit) || item.DealerPrice != dealer?.paidPrice) return false;
                }
                foreach (var item in engines)
                {
                    var engine = current.engines.Find(value => value.instanceId == item.Id);
                    if (!SameSource(item.Engine, engine)) return false;
                    if (engine == null) continue;
                    if (engine.parentVehicleId != item.Parent || engine.vehicleDefinitionId != item.Model || engine.storageId != item.Storage ||
                        !ReservedBuildValues.SameTuneValues(item.Tune, engine.tune) || engine.slots?.Count != item.Slots?.Length ||
                        forCheckout && (engine.customName != item.CustomName ||
                            !ReservedBuildValues.SameFluidValues(item.Fluids, engine.fluids))) return false;
                    for (int i = 0; i < (item.Slots?.Length ?? 0); i++)
                    {
                        var binding = engine.slots[i];
                        if (item.Slots[i] != (binding?.slot, binding?.partInstanceId) || !ReservedBuildValues.SamePartValues(item.Parts[i],
                            current.parts.Find(part => part.instanceId == binding?.partInstanceId))) return false;
                    }
                }
                foreach (var item in definitions)
                {
                    var definition = current.catalog.Find(item.Id);
                    if (item.Definition == null ? definition != null : !MarketCatalogLayout.SameAuthoredDefinition(definition, item.Definition)) return false;
                }
                foreach (var item in checkoutAliasDefinitions)
                {
                    var definition = current.catalog.Find(item.Id);
                    if (item.Definition == null ? definition != null : !MarketCatalogLayout.SameAuthoredDefinition(definition, item.Definition)) return false;
                }
                var stockRows = current.inventory.market?.parts;
                if ((stockRows?.Count ?? 0) != stockCount) return false;
                if (unreadableShelf != null)
                {
                    // Keep the unavailable quote stable until its raw shelf
                    // changes, including repair without a revision bump.
                    for (int index = 0; index < unreadableShelf.Length; index++)
                    {
                        var item = unreadableShelf[index];
                        var row = stockRows[index];
                        if (!SameSource(item.Row, row)) return false;
                        if (row != null && (row.units != item.Units || row.initialUnits != item.Initial ||
                            row.deliveryPercent != item.Delivery || row.discovered != item.Discovered ||
                            (item.Aliases == null ? row.definitions != null : row.definitions == null || !item.Aliases.SequenceEqual(row.definitions)))) return false;
                    }
                    return !forCheckout;
                }
                // Checkout quotes authenticate the source selected now, even if
                // the previously resolved row is still present in the shelf.
                if (forCheckout)
                {
                    if (stock == null) return false;
                    return CheckoutStockMatches(current, checkoutAliases);
                }
                bool hasMissingStock = false;
                foreach (var item in stock)
                {
                    if (item.Row == null || item.Source < 0) { hasMissingStock = true; continue; }
                    var row = stockRows[item.Source];
                    if (!SameSource(item.Row, row) || row.units != item.Units ||
                        row.deliveryPercent != item.Delivery || !item.Aliases.SequenceEqual(row.definitions)) return false;
                }
                if (hasMissingStock && stockRows != null)
                {
                    var resolved = CaptureStock(current, stock.Where(row => row.Row == null || row.Source < 0).Select(row => row.Id), false);
                    if (resolved == null) return false;
                    foreach (var item in resolved)
                        if (item.Row != null) return false;
                }
                return true;
            }

            bool CheckoutStockMatches(PlayerProfile current, ScopedMarketReadSet.CheckoutAliasRead checkoutAliases)
            {
                using var measure = CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.SourceStock);
                var shelfRows = current.inventory.market.parts;
                using var shelf = checkoutAliases == null ? ScopedMarketReadSet.OpenBorrowed(current) :
                    ScopedMarketReadSet.OpenBorrowedForCheckout(current, checkoutAliases);
                // Resolve all requested IDs before reporting a mismatch, as the
                // old shelf capture did. Later invalid stock must still surface.
                bool matches = true;
                foreach (var before in stock)
                {
                    var definition = current.catalog.Find(before.Id);
                    (int Ordinal, int Units, int DeliveryPercent) after = (-1, 0, 10);
                    if (definition != null && !shelf.TryReadStockSource(definition, out after, inspectLiveAliases: true)) return false;
                    var source = after.Ordinal >= 0 ? shelfRows[after.Ordinal] : null;
                    if (before.Source != after.Ordinal || before.Units != after.Units ||
                        before.Initial != (source?.initialUnits ?? 0) || before.Delivery != after.DeliveryPercent ||
                        before.Generation != current.inventory.market.generation || before.Discovered != (source?.discovered == true) ||
                        !SameSource(before.Row, source)) matches = false;
                    var beforeAliases = before.Aliases;
                    var afterAliases = source?.definitions;
                    int aliases = beforeAliases?.Length ?? 0;
                    if (aliases != (afterAliases?.Count ?? 0)) matches = false;
                    else for (int i = 0; i < aliases; i++) if (beforeAliases[i] != afterAliases[i]) matches = false;
                }
                return matches;
            }

            internal bool MatchesCheckoutStock(CartQueryPurchaseRow[] purchases)
            {
                if (!forCheckout || stock == null) return false;
                if (purchases == null) return stock.Length == 0;
                var sources = stock.ToDictionary(row => row.Id, row => row.Source, StringComparer.Ordinal);
                foreach (var purchase in purchases)
                    if (!sources.TryGetValue(purchase.DefinitionId, out int ordinal) || ordinal != purchase.MarketSourceOrdinal)
                        return false;
                return true;
            }

            bool HeldRowsMatch(CartReservationState current)
                => heldRows == null ? current.lines == null : heldRows.MatchesRows(current.lines);

            bool HeldSupplyMatches(CartReservationState current)
            {
                if (heldSupply == null || current.supply == null) return heldSupply == null && current.supply == null;
                if (heldSupply.Length != current.supply.Count) return false;
                for (int i = 0; i < heldSupply.Length; i++)
                {
                    var live = current.supply[i];
                    if (heldSupply[i] != (live?.definitionId, live?.units ?? -1, live?.generation ?? -1)) return false;
                }
                return true;
            }
        }
        internal string PartsPage=>partsPage;
        internal int CartCount=>cart.Sum(l=>l.quantity);
        internal IReadOnlyList<PartCartLine> CartLines=>cart;
        internal void SelectPartsPage(string page){partsPage=page;scroll=Vector2.zero;partRects.Clear();PreviewPart();previewCart=cart.Count>0;statsKey=null;}
        void EnsureCartOwner(){if(cartOwner==Build.instanceId)return;cartOwner=Build.instanceId;cart.Clear();var saved=profile.inventory.cart;if(saved!=null&&saved.carId==cartOwner)cart.AddRange(saved.lines.Select(l=>l.Copy()));unitOffers.Clear();inventoryStorage=SharedInventory.Garage;moveDestination=0;previewCart=false;statsKey=null;cartPriceKey=null;}
        PartInstance OfferTemplate(PartDefinition d){string key=Build.instanceId+"/"+profile.revision;if(offerTemplateKey!=key){offerTemplates.Clear();offerTemplateKey=key;}if(!offerTemplates.TryGetValue(d.id,out var pack)){pack=InventoryUnits.Template(profile,Build,d);offerTemplates[d.id]=pack;}return pack;}
        int OfferCount(PartDefinition d){var pack=OfferTemplate(d);return pack.condition.elements.Length>0?pack.condition.elements.Length:d.category==PartCategory.Tires||d.category==PartCategory.Wheels||d.category==PartCategory.Brakes?4:1;}
        internal void AddToCart(string id,bool install=false)
        {
            if(BlockForPendingSave())return;
            EnsureCartOwner();var d=profile.catalog.Find(id);
            if(d==null||install&&!profile.catalog.Fits(Selected.spec,d)||profile.reputation<d.reputationRequired){notice="Offer incompatible or locked by reputation.";return;}
            string role=unitOffers.TryGetValue(id,out var chosen)?chosen:null;var action=role==null?CartAction.NewSet:CartAction.NewUnits;
            var line=cart.Find(l=>l.definitionId==id&&l.action==action&&(action==CartAction.NewSet||l.role==role));
            if(line==null){if(cart.Count>=100){notice="Cart holds at most 100 distinct lines.";return;}line=new PartCartLine{definitionId=id,action=action,role=role};cart.Add(line);}else line.quantity=Math.Min(99,line.quantity+1);
            if(install)SetCartInstallation(line,true);CartChanged();
        }
        internal void StageInventory(PartCartLine line){if(BlockForPendingSave())return;EnsureCartOwner();if(cart.Count>=100&&!cart.Any(l=>l.assetId==line.assetId)){notice="Cart holds at most 100 lines.";return;}cart.RemoveAll(l=>!string.IsNullOrEmpty(line.assetId)&&l.assetId==line.assetId);cart.Add(line);CartChanged();}
        void PersistNativeCartReservation()
        {
            if (PendingSaveBlocksMutation || cartOwner == null) return;
            if (cart.Count == 0 && profile.inventory.cart?.carId != cartOwner) return;
            CartReservations.Capture(profile,cartOwner,cart);
        }
        void CartChanged(){if(profile.inventory.cart!=null&&cartOwner!=null)PersistNativeCartReservation();InvalidateCartPreview();}
        void InvalidateCartPreview(){previewCart=true;previewDefinitionId=previewInstanceId=null;previewRemoval=null;statsKey=null;cartPriceKey=null;}
        bool IsUnit(PartCartLine line)=>line.action==CartAction.NewUnits||line.action==CartAction.BuyUsed&&profile.inventory.dealer.Any(s=>s.Id==line.assetId&&s.IsUnit);
        void SetCartInstallation(PartCartLine line,bool value)
        {
            if(BlockForPendingSave())return;
            if(value&&!IsUnit(line)){var slot=profile.catalog.Find(line.definitionId).category;foreach(var other in cart)if(other!=line&&other.definitionId!=null&&profile.catalog.Find(other.definitionId).category==slot)other.install=false;}
            if(value&&IsUnit(line)&&line.positions.Count==0){var positions=InventoryUnits.Positions(profile,Build,line.definitionId,line.role);if(positions.Length>0)line.positions.Add(positions[0]);}
            line.install=value;CartChanged();
        }
        void RefreshCartPrice()
        {
            string key = profile.revision + "/" + Build.instanceId + "/" + profile.cash + "/" + profile.vehicleStock.completedRuns;
            if (cartPriceKey == key && pricedRows?.MatchesRows(cart) == true && pricedSources?.Matches(profile) == true) return;
            var rows = CartRowsSnapshot.Capture(cart);
            cartPriceKey = key;
            pricedRows = rows;
            pricedSources = new CartPreviewSources(profile, Build, cart);
            cartError = null;
            cartTotal = 0;
            cartRowPrices = Array.Empty<int?>();
            if (rows.Count == 0) return;
            var input = CartQueryInput.Capture(cart);
            var total = QueryCartTotal(Build.instanceId, input);
            int?[] fallbackPurchasePrices = null;
            var fee = total.Success ? null : QueryCartFeeForDisplay(Build.instanceId, input, out fallbackPurchasePrices);
            cartRowPrices = NativeCartRowPrices(cart, total, fee, fallbackPurchasePrices, out var rowError);
            cartError = total.ErrorMessage ?? rowError;
            cartTotal = total.Total;
        }
        internal bool CheckoutCartNow()
        {
            if(BlockForPendingSave())return false;
            if(UsesTypedNativeCheckout){notice="Review this cart in the current checkout dialog.";return false;}
            try{var quote=PartCart.Quote(profile,Build.instanceId,cart,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks,Costs.quoteSeconds,PricingPolicy);if(!CommitParts(quote.revision,p=>PartCart.Checkout(p,quote,DragLab.Domain.RuntimeEntropy.UtcNow.Ticks,PricingPolicy)))return false;cart.Clear();previewCart=false;statsKey=null;cartPriceKey=null;notice="Complete basket saved once: purchases, sales and moves. Original condition and identities retained.";return true;}catch(Exception e){notice=e.Message;return false;}
        }
        string CartKey(PartCartLine line)=>line.action==CartAction.NewSet?line.definitionId:line.action+"/"+(line.assetId??line.definitionId)+"/"+line.role;
        void CartGUI()
        {
            bool previousEnabled=GUI.enabled;
            GUI.enabled=previousEnabled&&!PendingSaveBlocksMutation;
            try {
            RefreshCartPrice();GUILayout.BeginVertical(GUI.skin.box);GUILayout.Label("TRANSACTION CART / "+CartCount+" entries / preview only",stat);
            int rowIndex=0;
            foreach(var line in cart){
                var captured=line;string key=CartKey(line);var d=profile.catalog.Find(line.definitionId);string detail=d==null?line.assetId:d.name;
                if(line.action==CartAction.NewSet)detail+=" / complete set of "+OfferCount(d)+" units";
                if(IsUnit(line))detail+=" / individual "+line.role;
                if(line.action==CartAction.Move)detail+=" → "+line.destination+" / "+line.destinationId;
                long? price=cartRowPrices[rowIndex++];
                detail+=" / "+(!price.HasValue?"price unavailable":price<0?"credit " + DisplayUnits.Money(-price.Value):"charge " + DisplayUnits.Money(price.Value));
                GUILayout.Label(line.action+" / "+detail+" × "+line.quantity,partProse);GUILayout.BeginHorizontal();
                if(line.action==CartAction.NewSet||line.action==CartAction.NewUnits||line.action==CartAction.BuyUsed){bool install=GUILayout.Toggle(line.install,IsUnit(line)?"Install selected units":"Install one complete set");if(install!=line.install)SetCartInstallation(line,install);}
                if(line.action==CartAction.NewSet||line.action==CartAction.NewUnits){if(PartButton("cart-minus:"+key,"−")&&line.quantity>1){line.quantity--;if(line.positions.Count>line.quantity)line.positions.RemoveRange(line.quantity,line.positions.Count-line.quantity);CartChanged();}if(PartButton("cart-plus:"+key,"+")&&line.quantity<99){line.quantity++;CartChanged();}}
                if(PartButton("cart-remove:"+key,"Remove"))pendingAction=()=>{cart.Remove(captured);CartChanged();};GUILayout.EndHorizontal();
                if(IsUnit(line)&&line.install){foreach(var position in InventoryUnits.Positions(profile,Build,line.definitionId,line.role)){bool was=line.positions.Contains(position),chosen=GUILayout.Toggle(was,InventoryUnits.PositionLabel(profile,Build,line.definitionId,position));if(Event.current.type==EventType.Repaint)partRects["cart-position:"+position]=RuntimeGuiRect.ToClient(GUILayoutUtility.GetLastRect());if(chosen!=was){if(chosen)line.positions.Add(position);else line.positions.Remove(position);CartChanged();}}GUILayout.Label(line.positions.Count+" installed / "+Math.Max(0,line.quantity-line.positions.Count)+" loose. Match the fitted specification; full sets change specification.",partProse);}
            }
            if(cart.Count>0){
                GUILayout.Label(cartError??("Net "+(cartTotal<0?"receive " + DisplayUnits.Money((-(long)cartTotal)):"pay " + DisplayUnits.Money(cartTotal))+" / cash after " + DisplayUnits.Money(((long)profile.cash-cartTotal))));
                GUILayout.Label("Combined stats include checked installations and moves affecting this car. Sales use the wholesaler's condition-based quote. Confirm saves the whole basket once.",partProse);
                GUILayout.BeginHorizontal();if(PartButton("cart-preview","Preview combined changes"))CartChanged();bool enabled=GUI.enabled;GUI.enabled=enabled&&cartError==null&&profile.cash>=cartTotal;if(PartButton("cart-checkout","Confirm all / buy, sell, move"))pendingAction=()=>CheckoutCartNow();GUI.enabled=enabled;if(PartButton("cart-clear","Clear cart"))pendingAction=()=>{cart.Clear();CartChanged();};GUILayout.EndHorizontal();
            }else GUILayout.Label("Add complete sets (default), individual units, retained items or dealer stock. Nothing changes until confirmation.",partProse);
            GUILayout.EndVertical();
            } finally { GUI.enabled=previousEnabled; }
        }
        void OfferModeGUI(PartDefinition d)
        {
            var pack=OfferTemplate(d);int count=OfferCount(d);GUILayout.Label("Price buys "+(count>1?"a complete set of "+count+" units":"one component")+" / " + DisplayUnits.Money(PartsMarket.Quote(profile,d,count).cost));
            var roles=d.category==PartCategory.Tires?new[]{"tire"}:pack.condition.elements.Select(e=>e.role).Distinct().ToArray();if(roles.Length==0)return;
            GUILayout.BeginHorizontal();if(PartButton("offer-set:"+d.id,unitOffers.ContainsKey(d.id)?"Complete set / default":"[Complete set / "+count+" units]"))unitOffers.Remove(d.id);
            foreach(var role in roles){bool selected=unitOffers.TryGetValue(d.id,out var value)&&value==role;if(PartButton("offer-unit:"+d.id+":"+role,(selected?"[Individual ":"Individual ")+role+" / " + DisplayUnits.Money(PartsMarket.Quote(profile,d,count,true).cost)+(selected?"]":"")))unitOffers[d.id]=role;}GUILayout.EndHorizontal();
        }
        InventoryContainer[] MoveTargets()=>SharedInventory.Containers(profile).Where(c=>c.kind==InventoryKind.Storage||c.kind==InventoryKind.Car||c.kind==InventoryKind.Engine&&profile.engines.Any(e=>e.instanceId==c.id&&string.IsNullOrEmpty(e.parentVehicleId))).ToArray();
        void InventoryDestinationGUI(){GUILayout.BeginHorizontal();foreach(var s in profile.inventory.storage)if(PartButton("inventory-storage:"+s.id,(inventoryStorage==s.id?"[":"")+s.name+(inventoryStorage==s.id?"]":"")))inventoryStorage=s.id;GUILayout.EndHorizontal();var choices=MoveTargets();moveDestination=Math.Min(moveDestination,choices.Length-1);GUILayout.Label("Move / install destination");for(int i=0;i<choices.Length;i++){if(i%2==0)GUILayout.BeginHorizontal();if(PartButton("move-target:"+choices[i].kind+":"+choices[i].id,(moveDestination==i?"[":"")+choices[i].name+(moveDestination==i?"]":"")))moveDestination=i;if(i%2==1||i==choices.Length-1)GUILayout.EndHorizontal();}}
        void StageMoveButton(string id,string definitionId){if(!PartButton("stage-move:"+id,"Add move / install to cart"))return;var choices=MoveTargets();var target=choices[Math.Min(moveDestination,choices.Length-1)];StageInventory(new PartCartLine{action=CartAction.Move,assetId=id,definitionId=definitionId,destination=target.kind,destinationId=target.id});}
        void DealerGUI()
        {
            GUILayout.Label("DEALER USED STOCK / retained condition / buyback adds "+PricingPolicy.dealerResaleMarkup.ToString("P0")+" margin + " + DisplayUnits.Money(PricingPolicy.dealerHandlingFee),stat);
            foreach(var stock in profile.inventory.dealer.Where(s=>(s.IsPart||s.IsUnit)&&profile.catalog.Find(s.DefinitionId)?.category==partCategory)){var d=profile.catalog.Find(stock.DefinitionId);GUILayout.Label(d.name+" / "+(stock.IsPart?Condition(stock.part):stock.unit.element.role+" / "+stock.unit.element.health.ToString("P0"))+" / " + DisplayUnits.Money(InventoryPricing.BuyUsed(stock,PricingPolicy)),partProse);bool enabled=GUI.enabled;GUI.enabled=enabled&&profile.catalog.Fits(Selected.spec,d)&&profile.reputation>=d.reputationRequired;
                if(stock.IsPart&&PartButton("dealer-preview:"+stock.Id,"Inspect used hardware / dyno"))PreviewPart(instanceId:stock.Id);
                if(PartButton("dealer-cart:"+stock.Id,"Add used item to cart"))StageInventory(new PartCartLine{action=CartAction.BuyUsed,assetId=stock.Id,definitionId=d.id,role=stock.IsUnit?stock.unit.element.role:null});GUI.enabled=enabled;}
        }
        void InventoryUnitsGUI()
        {
            foreach(var entry in SharedInventory.Entries(profile,InventoryKind.Storage,inventoryStorage).Where(e=>e.unit!=null&&(inventoryAllCategories||profile.catalog.Find(e.definitionId).category==partCategory)&&(!inventoryCompatibleOnly||profile.catalog.Fits(Selected.spec,profile.catalog.Find(e.definitionId))))) {
                var unit=entry.unit;var d=profile.catalog.Find(unit.definitionId);GUILayout.Label(d.name+" / individual "+unit.element.role+" / "+unit.element.health.ToString("P0")+" / "+unit.element.fault+" / "+unit.element.id,partProse);
                StageMoveButton(entry.id,d.id);
                if(PartButton("cart-sell-unit:"+entry.id,"Add individual sale to cart"))StageInventory(new PartCartLine{action=CartAction.SellUnit,assetId=entry.id,definitionId=d.id});
                foreach(var position in InventoryUnits.Positions(profile,Build,d.id,unit.element.role)){string target=position,id=entry.id;if(PartButton("reuse-unit:"+id+":"+position,"Reuse in "+InventoryUnits.PositionLabel(profile,Build,d.id,position)))QueuePartAction(p=>InventoryUnits.Install(p,Build.instanceId,id,target));}
            }
            foreach(var entry in SharedInventory.Entries(profile,InventoryKind.Storage,inventoryStorage).Where(e=>e.engine!=null)){GUILayout.Label(entry.label+" / "+entry.engine.slots.Count+" attached component sets / "+entry.id,partProse);StageMoveButton(entry.id,null);if(PartButton("inspect-engine:"+entry.id,"Inspect engine tree / assembly valuation"))pendingAction=OpenAssemblies;}
        }
    }
}
