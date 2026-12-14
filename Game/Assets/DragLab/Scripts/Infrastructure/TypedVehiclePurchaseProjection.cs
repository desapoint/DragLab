using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using Garage = DragLab.Infrastructure.TypedGarageRecords;
using Market = DragLab.Infrastructure.TypedVehicleMarketRecords;
using Seller = DragLab.Infrastructure.TypedSellerComponentRecords;

namespace DragLab.Infrastructure
{
    internal static class TypedVehiclePurchaseProjection
    {
        internal static TypedStateRecord[] Capture(PlayerProfile source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            string invalid = VehicleListings.ValidateMarketHeader(source.vehicleStock, source.firstPurchasePending);
            if (invalid != null) throw new InvalidDataException(invalid);
            var rows = new List<TypedStateRecord>();
            for (int i = 0; i < source.cars.Count; i++)
            {
                var car = source.cars[i];
                rows.Add(Garage.CaptureCar(car, i));
                for (int note = 0; note < car.usedHistory.Count; note++)
                    rows.Add(Garage.CaptureCarHistory(car.instanceId, note, car.usedHistory[note]));
            }
            for (int i = 0; i < source.engines.Count; i++) rows.Add(Garage.CaptureEngine(source.engines[i], i));
            rows.Add(Garage.CaptureSelection(source));
            rows.Add(Market.CaptureVehicleHeader(source.vehicleStock, source.firstPurchasePending));
            for (int i = 0; i < source.vehicleStock.listings.Count; i++)
            {
                int kind = Market.VehicleOfferKind;
                var offer = source.vehicleStock.listings[i];
                rows.Add(Market.CaptureOfferKey(kind, offer.listingId, i));
                rows.Add(Market.CaptureVehicleOffer(i, offer));
                rows.Add(Market.CaptureSellerFluids(kind, offer.listingId, offer.fluids));
                for (int note = 0; note < offer.historyNotes.Count; note++)
                    rows.Add(Market.CaptureVehicleNote(offer.listingId, note, offer.historyNotes[note]));
                CaptureParts(rows, kind, offer.listingId, offer.parts);
            }
            for (int i = 0; i < source.inventory.market.engines.Count; i++)
            {
                int kind = Market.PreparedEngineOfferKind;
                var offer = source.inventory.market.engines[i];
                rows.Add(Market.CaptureOfferKey(kind, offer.id, i));
                rows.Add(Market.CapturePreparedEngineOffer(i, offer));
                rows.Add(Market.CaptureSellerFluids(kind, offer.id, offer.engine.fluids));
                CaptureParts(rows, kind, offer.id, offer.parts);
                for (int slot = 0; slot < offer.engine.slots.Count; slot++)
                {
                    var binding = offer.engine.slots[slot];
                    rows.Add(Seller.CaptureBinding(kind, offer.id, slot, binding.slot, binding.partInstanceId));
                }
            }
            return rows.ToArray();
        }

        static void CaptureParts(List<TypedStateRecord> rows, int kind, string offerId, IReadOnlyList<PartInstance> parts)
        {
            for (int i = 0; i < parts.Count; i++) rows.AddRange(Seller.CapturePart(kind, offerId, i, parts[i]));
        }

        // Restore into a private shell. The established typed part, mount, tune,
        // fluid and paint projections apply after this owner-core reconstruction.
        internal static void Restore(PlayerProfile staged, IReadOnlyList<TypedStateRecord> rows,
            IReadOnlyList<(string Id, string Kind, string Definition)> ownerProjection, TypedStateRecord epoch,
            bool awaitingPhysicalAuthority = false)
        {
            if (staged?.inventory == null || staged.catalog == null)
                throw new ArgumentException("A private profile with an inventory and authored catalog is required.", nameof(staged));
            if (ownerProjection == null) throw new ArgumentNullException(nameof(ownerProjection));
            var input = new SourceRows(rows);
            var owners = new Dictionary<string, (string Kind, string Definition)>(StringComparer.Ordinal);
            foreach (var owner in ownerProjection)
                if (string.IsNullOrEmpty(owner.Id) || !owners.TryAdd(owner.Id, (owner.Kind, owner.Definition)))
                    throw new InvalidDataException("Invalid owner identity in the SQL projection.");

            var restored = new PlayerProfile { catalog = staged.catalog, parts = staged.parts };
            RestoreGarage(input, owners, restored);
            var partsMarket = restored.inventory.market = new PartsStockState();
            if (staged.inventory.market?.parts != null) partsMarket.parts = staged.inventory.market.parts;
            var stock = restored.vehicleStock = new VehicleStockState();
            Market.RestoreVehicleHeader(input.Take(Market.VehicleHeaderTable, "1"), stock, out bool firstPurchase);
            TypedMarketRecords.ApplyEpoch(epoch, partsMarket, stock, vehicleClockFromEpoch: true);
            RestoreOffers(input, stock.listings, partsMarket.engines);
            input.RequireConsumed();
            restored.firstPurchasePending = firstPurchase;
            ValidateGarageJobs(restored.cars, staged.business);
            if (!awaitingPhysicalAuthority) ValidateCatalogAndIdentities(restored, staged);

            staged.cars = restored.cars;
            staged.engines = restored.engines;
            staged.selectedOwnedVehicleId = restored.selectedOwnedVehicleId;
            staged.selectedVehicleId = restored.selectedVehicleId;
            staged.vehicleStock = stock;
            staged.firstPurchasePending = firstPurchase;
            staged.inventory.market = partsMarket;
        }

        internal static void ValidateMaterializedAuthority(PlayerProfile profile) => ValidateCatalogAndIdentities(profile, profile);

        static void ValidateCatalogAndIdentities(PlayerProfile restored, PlayerProfile staged)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            void AddId(string id)
            {
                if (string.IsNullOrEmpty(id) || !ids.Add(id)) throw new InvalidDataException("Invalid or repeated purchase authority identity.");
            }
            void AddPart(PartInstance part)
            {
                AddId(part.instanceId);
                foreach (var member in part.condition.elements ?? Array.Empty<EngineElement>()) AddId(member.id);
            }

            using var catalog = CartApplyCatalogReaders.Scoped(staged.catalog);
            foreach (var car in restored.cars)
            {
                AddId(car.instanceId);
                AddId(car.chassisId);
                if (car.mileageKm < 0 || car.fuel.Validate(catalog.Spec(car.vehicleId).fuel) != null)
                    throw new InvalidDataException("Invalid owned vehicle mileage or fuel.");
            }
            foreach (var engine in restored.engines) AddId(engine.instanceId);
            foreach (var part in staged.parts) AddPart(part);
            foreach (var unit in staged.looseEngineElements) AddId(unit.element.id);
            foreach (var offer in staged.inventory.dealer)
            {
                if (offer.IsPart) AddPart(offer.part);
                else AddId(offer.Id);
            }
            foreach (var offer in restored.vehicleStock.listings)
            {
                AddId(offer.listingId);
                foreach (var part in offer.parts) AddPart(part);
            }

            string invalid = VehicleListings.ValidateForQuery(restored, catalog) ??
                PartsMarket.ValidatePreparedEngineOffers(restored.inventory.market.engines, catalog, ids, part => part.ValidateReadOnly());
            if (invalid != null) throw new InvalidDataException(invalid);
        }

        static void ValidateGarageJobs(List<OwnedCar> cars, GarageBusinessState business)
        {
            var jobByCar = new Dictionary<string, string>(StringComparer.Ordinal);
            var jobIds = new HashSet<string>(StringComparer.Ordinal);
            if (business?.jobs != null)
                foreach (var job in business.jobs)
                    if (job == null || string.IsNullOrEmpty(job.carId) || string.IsNullOrEmpty(job.id) ||
                        !jobIds.Add(job.id) || !jobByCar.TryAdd(job.carId, job.id))
                        throw new InvalidDataException("Invalid garage job identity or car assignment.");
            foreach (var car in cars)
            {
                jobByCar.TryGetValue(car.instanceId, out string job);
                if (!string.Equals(car.garageJobId ?? "", job ?? "", StringComparison.Ordinal))
                    throw new InvalidDataException("Owner garage job does not match its reciprocal assignment.");
                jobByCar.Remove(car.instanceId);
            }
            if (jobByCar.Count != 0) throw new InvalidDataException("Garage job has no authenticated vehicle.");
        }

        static void RestoreGarage(SourceRows input, Dictionary<string, (string Kind, string Definition)> owners,
            PlayerProfile restored)
        {
            var cars = new SortedDictionary<long, OwnedCar>();
            var engines = new SortedDictionary<long, EngineAssemblyInstance>();
            var byId = new Dictionary<string, OwnedCar>(StringComparer.Ordinal);
            var chassis = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in input.TakeGroup(Garage.CarTable))
            {
                string id = row.ReadText("car_id");
                var car = Garage.RestoreCar(row, TakeOwnerModel(owners, id, "car"), out long order);
                if (!chassis.Add(car.chassisId) || cars.ContainsKey(order))
                    throw new InvalidDataException("Duplicate car order or chassis identity.");
                cars.Add(order, car);
                byId.Add(id, car);
            }
            foreach (var notes in input.TakeGroup(Garage.CarHistoryTable).GroupBy(row => row.ReadText("car_id")))
            {
                if (!byId.TryGetValue(notes.Key, out var car)) throw new InvalidDataException("A car history row has no owner.");
                var ordered = new SortedDictionary<long, string>();
                foreach (var row in notes)
                {
                    string note = Garage.RestoreCarHistory(row, car.instanceId, out long order);
                    if (ordered.ContainsKey(order)) throw new InvalidDataException("Duplicate car history position.");
                    ordered.Add(order, note);
                }
                RequireContiguous(ordered.Keys);
                car.usedHistory.AddRange(ordered.Values);
            }
            foreach (var row in input.TakeGroup(Garage.EngineTable))
            {
                string id = row.ReadText("engine_id");
                var engine = Garage.RestoreEngine(row, TakeOwnerModel(owners, id, "engine"), out long order);
                if (engines.ContainsKey(order)) throw new InvalidDataException("Duplicate engine order.");
                engines.Add(order, engine);
            }
            if (owners.Count != 0) throw new InvalidDataException("The SQL owner projection names an unauthenticated owner.");
            restored.cars.AddRange(cars.Values);
            restored.engines.AddRange(engines.Values);
            Garage.RestoreSelection(input.Take(Garage.SelectionTable, Garage.SelectionKey), restored, byId);
        }

        static string TakeOwnerModel(Dictionary<string, (string Kind, string Definition)> owners, string id, string kind)
        {
            if (!owners.TryGetValue(id, out var owner) || owner.Kind != kind || string.IsNullOrEmpty(owner.Definition))
                throw new InvalidDataException("The SQL owner identity or kind disagrees with its authenticated record.");
            owners.Remove(id);
            return owner.Definition;
        }

        static void RestoreOffers(SourceRows input, List<VehicleOffer> vehicles, List<EngineOffer> engines)
        {
            var hardware = input.TakeGroup(Seller.HardwareTable).ToLookup(OfferIdentity);
            var members = input.TakeGroup(Seller.MemberTable).ToLookup(row => (OfferIdentity(row), row.ReadText("part_id")));
            var notes = input.TakeGroup(Market.VehicleNoteTable).ToLookup(OfferIdentity);
            var bindings = input.TakeGroup(Seller.BindingTable).ToLookup(OfferIdentity);
            var vehicleOrder = new SortedDictionary<long, VehicleOffer>();
            var engineOrder = new SortedDictionary<long, EngineOffer>();
            int partCount = 0, memberCount = 0, noteCount = 0, bindingCount = 0;

            foreach (var root in input.TakeGroup(Market.OfferKeysTable))
            {
                Market.RestoreOfferKey(root, out int kind, out string id, out long order);
                var fluids = Market.RestoreSellerFluids(input.Take(Market.SellerFluidsTable, root.RecordKey), kind, id);
                var parts = new SortedDictionary<long, PartInstance>();
                foreach (var row in hardware[(kind, id)])
                {
                    var childRows = members[((kind, id), row.ReadText("part_id"))].ToArray();
                    var part = Seller.RestorePart(row, input.Take(Seller.ConditionTable, row.RecordKey), childRows, out long position);
                    if (parts.ContainsKey(position)) throw new InvalidDataException("Duplicate offer component order.");
                    parts.Add(position, part);
                    partCount++;
                    memberCount += childRows.Length;
                }
                RequireContiguous(parts.Keys);
                if (kind == Market.VehicleOfferKind)
                {
                    var offer = Market.RestoreVehicleOffer(input.Take(Market.VehicleOfferTable, root.RecordKey), order);
                    offer.fluids = fluids;
                    offer.parts = parts.Values.ToList();
                    var history = new SortedDictionary<long, string>();
                    foreach (var row in notes[(kind, id)])
                    {
                        Market.RestoreVehicleNote(row, out string listing, out long position, out string text);
                        if (listing != id || history.ContainsKey(position)) throw new InvalidDataException("Invalid offer history position.");
                        history.Add(position, text);
                        noteCount++;
                    }
                    RequireContiguous(history.Keys);
                    offer.historyNotes.AddRange(history.Values);
                    if (vehicleOrder.ContainsKey(order)) throw new InvalidDataException("Duplicate vehicle offer order.");
                    vehicleOrder.Add(order, offer);
                }
                else
                {
                    var offer = Market.RestorePreparedEngineOffer(input.Take(Market.EngineOfferTable, root.RecordKey), order);
                    offer.engine.fluids = fluids;
                    offer.parts.AddRange(parts.Values);
                    var fitted = new SortedDictionary<long, SlotBinding>();
                    var expected = new HashSet<string>(offer.parts.Select(part => part.instanceId), StringComparer.Ordinal);
                    var slots = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var row in bindings[(kind, id)])
                    {
                        Seller.RestoreBinding(row, out long position, out string slot, out string part);
                        if (fitted.ContainsKey(position) || !slots.Add(slot) || !expected.Remove(part))
                            throw new InvalidDataException("Invalid prepared engine binding.");
                        fitted.Add(position, new SlotBinding { slot = slot, partInstanceId = part });
                        bindingCount++;
                    }
                    RequireContiguous(fitted.Keys);
                    if (expected.Count != 0 || offer.parts.Count == 0 || engineOrder.ContainsKey(order))
                        throw new InvalidDataException("Incomplete prepared engine or duplicate listing order.");
                    offer.engine.slots.AddRange(fitted.Values);
                    engineOrder.Add(order, offer);
                }
            }
            if (partCount != hardware.Sum(group => group.Count()) || memberCount != members.Sum(group => group.Count()) ||
                noteCount != notes.Sum(group => group.Count()) || bindingCount != bindings.Sum(group => group.Count()))
                throw new InvalidDataException("Market records contain orphaned components, notes or bindings.");
            vehicles.AddRange(vehicleOrder.Values);
            engines.AddRange(engineOrder.Values);
        }

        static void RequireContiguous(IEnumerable<long> orders)
        {
            long expected = 0;
            foreach (long position in orders)
                if (position != expected++) throw new InvalidDataException("Missing ordered vehicle authority record.");
        }

        static (int Kind, string Id) OfferIdentity(TypedStateRecord row)
            => (checked((int)row.ReadInt64("offer_kind")), row.ReadText("offer_id"));

        sealed class SourceRows
        {
            readonly Dictionary<string, Dictionary<string, TypedStateRecord>> tables =
                new Dictionary<string, Dictionary<string, TypedStateRecord>>(StringComparer.Ordinal);

            internal SourceRows(IReadOnlyList<TypedStateRecord> rows)
            {
                if (rows == null) throw new ArgumentNullException(nameof(rows));
                foreach (var row in rows)
                {
                    if (row == null) throw new InvalidDataException("Missing typed purchase row.");
                    if (!tables.TryGetValue(row.TableName, out var entries))
                        tables.Add(row.TableName, entries = new Dictionary<string, TypedStateRecord>(StringComparer.Ordinal));
                    if (!entries.TryAdd(row.RecordKey, row)) throw new InvalidDataException("Duplicate typed purchase row.");
                }
            }

            internal TypedStateRecord Take(string table, string key)
            {
                if (!tables.TryGetValue(table, out var entries) || !entries.TryGetValue(key, out var row))
                    throw new InvalidDataException("Missing required record in " + table + ".");
                entries.Remove(key);
                return row;
            }

            internal IEnumerable<TypedStateRecord> TakeGroup(string table)
            {
                if (!tables.TryGetValue(table, out var entries)) return Array.Empty<TypedStateRecord>();
                tables.Remove(table);
                return entries.Values;
            }

            internal void RequireConsumed()
            {
                if (tables.Any(table => table.Value.Count != 0)) throw new InvalidDataException("Unclaimed typed purchase row.");
            }
        }
    }
}
