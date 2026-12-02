using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Projects schema-4 typed physical records onto the cold profile graph.</summary>
    internal static class TypedCheckoutPhysicalProjection
    {
        static readonly string[] Tables =
        {
            TypedPartRecord.HardwareTable, TypedPartRecord.ConditionTable, TypedPartMemberRecord.Table,
            TypedPartInventoryRecords.LooseTable, TypedPartInventoryRecords.DealerTable,
            TypedOwnerPlacementRecords.CarLinkTable, TypedOwnerPlacementRecords.EnginePlacementTable,
            TypedOwnerPlacementRecords.BindingTable, TypedActiveTuneRecord.Table
        };

        internal static void Capture(PlayerProfile source, List<TypedStateRecord> output)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (output == null) throw new ArgumentNullException(nameof(output));
            var captured = new List<TypedStateRecord>();
            Require(source.cars, "cars"); Require(source.engines, "engines");
            Require(source.parts, "parts"); Require(source.looseEngineElements, "looseEngineElements");
            if (source.inventory == null || source.inventory.dealer == null) throw Invalid("Missing inventory or dealer list.");

            var physicalIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < source.parts.Count; i++)
            {
                PartInstance part = source.parts[i];
                if (part == null || string.IsNullOrEmpty(part.instanceId) || !physicalIds.Add(part.instanceId)) throw Invalid("Duplicate or missing physical part root.");
                captured.Add(TypedPartRecord.CaptureHardware(part, i));
                captured.Add(TypedPartRecord.CaptureCondition(part.instanceId, part.condition));
                captured.AddRange(TypedPartRecord.CaptureMembers(part));
                foreach (EngineElement member in part.condition.elements ?? Array.Empty<EngineElement>())
                    if (member == null || string.IsNullOrEmpty(member.id) || !physicalIds.Add(member.id)) throw Invalid("Duplicate physical member identity.");
            }

            for (int i = 0; i < source.looseEngineElements.Count; i++)
            {
                LooseEngineElement unit = source.looseEngineElements[i];
                if (string.IsNullOrEmpty(unit?.element?.id) || !physicalIds.Add(unit.element.id))
                    throw Invalid("Duplicate or missing loose-unit root.");
                captured.Add(TypedPartInventoryRecords.CaptureLoose(unit, i));
                captured.Add(TypedPartMemberRecord.Capture(unit.element, null, null));
            }
            for (int i = 0; i < source.inventory.dealer.Count; i++)
            {
                DealerStock stock = source.inventory.dealer[i];
                if (stock == null || stock.HasPart == stock.HasUnit) throw Invalid("Dealer listing must identify exactly one merchandise root.");
                string id = stock.HasPart ? stock.part.instanceId : stock.unit.element.id;
                if (string.IsNullOrEmpty(id) || !physicalIds.Add(id))
                    throw Invalid("Dealer root is missing, duplicated, or cross-used as owned inventory.");
                if (stock.HasPart)
                {
                    captured.Add(TypedPartRecord.CaptureHardware(stock.part, null));
                    captured.Add(TypedPartRecord.CaptureCondition(id, stock.part.condition));
                    captured.AddRange(TypedPartRecord.CaptureMembers(stock.part));
                    foreach (EngineElement member in stock.part.condition.elements ?? Array.Empty<EngineElement>())
                        if (member == null || string.IsNullOrEmpty(member.id) || !physicalIds.Add(member.id)) throw Invalid("Duplicate physical member identity.");
                }
                else
                {
                    captured.Add(TypedPartInventoryRecords.CaptureLoose(stock.unit, null));
                    captured.Add(TypedPartMemberRecord.Capture(stock.unit.element, null, null));
                }
                captured.Add(TypedPartInventoryRecords.CaptureDealer(stock, i));
            }

            var owners = new Dictionary<string, List<SlotBinding>>(StringComparer.Ordinal);
            var carIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (OwnedCar car in source.cars)
            {
                if (car == null || string.IsNullOrEmpty(car.instanceId) || !carIds.Add(car.instanceId)) throw Invalid("Missing or duplicate car owner header.");
                if (car.installed == null || car.installed.slots == null || car.tune == null) throw Invalid("Car requires installed-build and tune headers.");
                owners.Add(car.instanceId, car.installed.slots);
                captured.Add(TypedOwnerPlacementRecords.CaptureCarLink(car));
                captured.Add(TypedActiveTuneRecord.Capture(car.instanceId, car.tune));
            }
            var engineIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (EngineAssemblyInstance engine in source.engines)
            {
                if (engine == null || string.IsNullOrEmpty(engine.instanceId) || !engineIds.Add(engine.instanceId) || carIds.Contains(engine.instanceId)) throw Invalid("Missing or duplicate engine owner header.");
                if (engine.slots == null || engine.tune == null) throw Invalid("Engine requires slot and tune headers.");
                owners.Add(engine.instanceId, engine.slots);
                captured.Add(TypedOwnerPlacementRecords.CaptureEnginePlacement(engine));
                captured.Add(TypedActiveTuneRecord.Capture(engine.instanceId, engine.tune));
            }

            var seenBindingParts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in owners)
                for (int i = 0; i < pair.Value.Count; i++)
                {
                    SlotBinding binding = pair.Value[i];
                    if (binding == null || !seenBindingParts.Add(binding.partInstanceId)) throw Invalid("Duplicate or missing owner binding.");
                    captured.Add(TypedOwnerPlacementRecords.CaptureBinding(pair.Key, binding, i));
                }

            ValidateCapturedGraph(source, owners, seenBindingParts);
            output.AddRange(captured);
        }

        internal static void Restore(PlayerProfile target, ILookup<string, TypedStateRecord> rows)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            Require(target.cars, "cold cars"); Require(target.engines, "cold engines");
            if (target.inventory == null || target.inventory.storage == null) throw Invalid("Cold inventory and storage headers are required.");

            var tableRows = new Dictionary<string, List<TypedStateRecord>>(StringComparer.Ordinal);
            foreach (string table in Tables) tableRows.Add(table, rows[table].ToList());
            var partsById = new Dictionary<string, PartInstance>(StringComparer.Ordinal);
            var hardware = Index(tableRows[TypedPartRecord.HardwareTable], TypedPartRecord.HardwareTable);
            var conditions = Index(tableRows[TypedPartRecord.ConditionTable], TypedPartRecord.ConditionTable);
            var members = Index(tableRows[TypedPartMemberRecord.Table], TypedPartMemberRecord.Table);
            if (hardware.Count != conditions.Count || hardware.Keys.Any(id => !conditions.ContainsKey(id)) || conditions.Keys.Any(id => !hardware.ContainsKey(id))) throw Invalid("Missing or orphan part condition row.");

            var memberParents = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string id in members.Keys)
                if (hardware.ContainsKey(id)) throw Invalid("Physical part and member identities overlap.");
            foreach (var pair in members)
            {
                string parent = TypedPartMemberRecord.ParentId(pair.Value);
                if (parent != null)
                {
                    if (!hardware.ContainsKey(parent)) throw Invalid("Orphan member child row.");
                    memberParents.Add(pair.Key, parent);
                }
            }
            var membersByPart = new Dictionary<string, List<TypedStateRecord>>(StringComparer.Ordinal);
            foreach (var pair in memberParents)
            {
                if (!membersByPart.TryGetValue(pair.Value, out List<TypedStateRecord> group)) membersByPart[pair.Value] = group = new List<TypedStateRecord>();
                group.Add(members[pair.Key]);
            }
            foreach (var pair in hardware)
            {
                List<TypedStateRecord> children = membersByPart.TryGetValue(pair.Key, out List<TypedStateRecord> group) ? group : new List<TypedStateRecord>();
                PartInstance part = TypedPartRecord.Restore(pair.Value, conditions[pair.Key], children, out long? order);
                partsById.Add(pair.Key, part);
            }

            var looseRows = Index(tableRows[TypedPartInventoryRecords.LooseTable], TypedPartInventoryRecords.LooseTable);
            var loose = new Dictionary<string, LooseEngineElement>(StringComparer.Ordinal);
            foreach (var pair in looseRows)
            {
                if (!members.TryGetValue(pair.Key, out TypedStateRecord memberRow) || memberParents.ContainsKey(pair.Key)) throw Invalid("Missing or parented loose-unit member.");
                loose.Add(pair.Key, TypedPartInventoryRecords.RestoreLoose(pair.Value, memberRow, out long? ignored));
            }
            var looseMemberIds = new HashSet<string>(loose.Keys, StringComparer.Ordinal);
            foreach (var pair in members)
                if (!memberParents.ContainsKey(pair.Key) && !looseMemberIds.Contains(pair.Key)) throw Invalid("Orphan unparented physical member.");
            if (memberParents.Count + looseMemberIds.Count != members.Count) throw Invalid("Physical member rows are cross-used by multiple roots.");

            var partOrder = ReadOrderedRootRows(hardware, TypedPartRecord.HardwareTable);
            var looseOrder = ReadOrderedRootRows(looseRows, TypedPartInventoryRecords.LooseTable);
            List<PartInstance> stagedParts = partOrder.Select(id => partsById[id]).ToList();
            List<LooseEngineElement> stagedLoose = looseOrder.Select(id => loose[id]).ToList();

            var dealerRows = tableRows[TypedPartInventoryRecords.DealerTable];
            var dealer = new List<(long order, DealerStock stock)>();
            var listingIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (TypedStateRecord row in dealerRows)
            {
                string id = row.RecordKey;
                if (!listingIds.Add(id)) throw Invalid("Duplicate dealer listing.");
                PartInstance part = partsById.TryGetValue(id, out PartInstance p) ? p : null;
                long? partOrdinal = hardware.TryGetValue(id, out TypedStateRecord partRow) ? FindNullableOrder(partRow, 1) : null;
                LooseEngineElement unit = loose.TryGetValue(id, out LooseEngineElement u) ? u : null;
                long? unitOrdinal = looseRows.ContainsKey(id) ? FindNullableOrder(looseRows[id], 1) : null;
                DealerStock stock = TypedPartInventoryRecords.RestoreDealer(row, part, partOrdinal, unit, unitOrdinal, out long order);
                dealer.Add((order, stock));
            }
            EnsureDealerCoverage(hardware, looseRows, listingIds);
            dealer.Sort((a, b) => a.order.CompareTo(b.order));
            EnsureStrictlyIncreasing(dealer.Select(x => x.order), "dealer listing");
            List<DealerStock> stagedDealer = dealer.Select(x => x.stock).ToList();

            var stagedCars = target.cars.ToList();
            var stagedEngines = target.engines.ToList();
            var ownerHeaders = new Dictionary<string, List<SlotBinding>>(StringComparer.Ordinal);
            var carIds = new HashSet<string>(StringComparer.Ordinal);
            var engineIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (OwnedCar car in stagedCars)
            {
                if (car == null || string.IsNullOrEmpty(car.instanceId) || !carIds.Add(car.instanceId) || car.installed == null) throw Invalid("Cold car owner/build header is missing or duplicated.");
                ownerHeaders.Add(car.instanceId, new List<SlotBinding>());
            }
            foreach (EngineAssemblyInstance engine in stagedEngines)
            {
                if (engine == null || string.IsNullOrEmpty(engine.instanceId) || carIds.Contains(engine.instanceId) || !engineIds.Add(engine.instanceId)) throw Invalid("Cold engine owner header is missing or duplicated.");
                ownerHeaders.Add(engine.instanceId, new List<SlotBinding>());
            }

            var linkRows = Index(tableRows[TypedOwnerPlacementRecords.CarLinkTable], TypedOwnerPlacementRecords.CarLinkTable);
            var placementRows = Index(tableRows[TypedOwnerPlacementRecords.EnginePlacementTable], TypedOwnerPlacementRecords.EnginePlacementTable);
            if (linkRows.Count != carIds.Count || carIds.Any(id => !linkRows.ContainsKey(id)) || placementRows.Count != engineIds.Count || engineIds.Any(id => !placementRows.ContainsKey(id))) throw Invalid("Missing, unknown, or orphan car/engine owner link.");
            var carLinks = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (OwnedCar car in stagedCars)
            {
                var linkTarget = new OwnedCar { instanceId = car.instanceId };
                TypedOwnerPlacementRecords.ApplyCarLink(linkRows[car.instanceId], linkTarget);
                carLinks.Add(car.instanceId, linkTarget.engineAssemblyId);
            }
            var enginePlacements = new Dictionary<string, EngineAssemblyInstance>(StringComparer.Ordinal);
            foreach (EngineAssemblyInstance engine in stagedEngines)
            {
                var placementTarget = new EngineAssemblyInstance { instanceId = engine.instanceId };
                TypedOwnerPlacementRecords.ApplyEnginePlacement(placementRows[engine.instanceId], placementTarget);
                enginePlacements.Add(engine.instanceId, placementTarget);
            }
            ValidateReciprocalLinks(stagedCars, carLinks, enginePlacements);

            var bindingRows = tableRows[TypedOwnerPlacementRecords.BindingTable];
            var bindingOrders = new Dictionary<string, SortedDictionary<long, SlotBinding>>(StringComparer.Ordinal);
            var boundParts = new HashSet<string>(StringComparer.Ordinal);
            foreach (TypedStateRecord row in bindingRows)
            {
                SlotBinding binding = TypedOwnerPlacementRecords.RestoreBinding(row, out string ownerId, out long order);
                if (!ownerHeaders.ContainsKey(ownerId)) throw Invalid("Owner binding references an unknown owner.");
                if (!bindingOrders.TryGetValue(ownerId, out SortedDictionary<long, SlotBinding> ordered)) bindingOrders[ownerId] = ordered = new SortedDictionary<long, SlotBinding>();
                if (ordered.ContainsKey(order) || !boundParts.Add(binding.partInstanceId)) throw Invalid("Duplicate binding order or part binding.");
                ordered.Add(order, binding);
            }
            foreach (var pair in bindingOrders)
            {
                EnsureDense(pair.Value.Keys, "owner binding");
                ownerHeaders[pair.Key].AddRange(pair.Value.Values);
            }
            ValidateOwnership(partsById, stagedCars, stagedEngines, ownerHeaders, boundParts, enginePlacements);

            var tuneRows = Index(tableRows[TypedActiveTuneRecord.Table], TypedActiveTuneRecord.Table);
            if (tuneRows.Count != ownerHeaders.Count || ownerHeaders.Keys.Any(id => !tuneRows.ContainsKey(id))) throw Invalid("Missing, unknown, or orphan active tune.");
            var tunes = tuneRows.ToDictionary(pair => pair.Key, pair => TypedActiveTuneRecord.Restore(pair.Value), StringComparer.Ordinal);

            foreach (OwnedCar car in stagedCars)
            {
                car.engineAssemblyId = carLinks[car.instanceId];
                car.installed.slots = ownerHeaders[car.instanceId];
                car.tune = tunes[car.instanceId];
            }
            foreach (EngineAssemblyInstance engine in stagedEngines)
            {
                engine.parentVehicleId = enginePlacements[engine.instanceId].parentVehicleId;
                engine.storageId = enginePlacements[engine.instanceId].storageId;
                engine.slots = ownerHeaders[engine.instanceId];
                engine.tune = tunes[engine.instanceId];
            }

            // Commit staged converted fields only after every row and relationship has passed.
            target.parts = stagedParts;
            target.looseEngineElements = stagedLoose;
            target.inventory.dealer = stagedDealer;
        }

        static void ValidateCapturedGraph(PlayerProfile p, Dictionary<string, List<SlotBinding>> owners, HashSet<string> bound)
        {
            var parts = p.parts.ToDictionary(x => x.instanceId, StringComparer.Ordinal);
            var links = p.cars.ToDictionary(c => c.instanceId, c => c.engineAssemblyId, StringComparer.Ordinal);
            var placements = p.engines.ToDictionary(e => e.instanceId, e => e, StringComparer.Ordinal);
            ValidateReciprocalLinks(p.cars, links, placements);
            ValidateOwnership(parts, p.cars, p.engines, owners, bound, placements);
        }

        static void ValidateOwnership(Dictionary<string, PartInstance> parts, IList<OwnedCar> cars, IList<EngineAssemblyInstance> engines,
            Dictionary<string, List<SlotBinding>> bindings, HashSet<string> bound,
            Dictionary<string, EngineAssemblyInstance> placements)
        {
            if (bound.Count != parts.Values.Count(p => p.location != PartLocation.Inventory)) throw Invalid("Installed part is missing or has an extra owner binding.");
            foreach (PartInstance part in parts.Values)
            {
                if (part.location == PartLocation.Inventory) { if (bound.Contains(part.instanceId)) throw Invalid("Inventory part appears in an owner binding."); continue; }
                string bindingOwner = part.ownerId;
                if (part.location == PartLocation.Assembly)
                {
                    if (!placements.TryGetValue(part.ownerId, out EngineAssemblyInstance assembly)) throw Invalid("Assembly part references an unknown engine owner.");
                    if (!string.IsNullOrEmpty(assembly.parentVehicleId)) bindingOwner = assembly.parentVehicleId;
                }
                if (!bound.Contains(part.instanceId) || !bindings.TryGetValue(bindingOwner, out List<SlotBinding> ownerBindings)) throw Invalid("Installed part references an unknown or missing owner.");
                SlotBinding binding = ownerBindings.SingleOrDefault(b => b.partInstanceId == part.instanceId);
                if (binding == null || binding.slot != part.slot) throw Invalid("Part owner binding does not match its hardware slot.");
                bool carOwner = cars.Any(c => c.instanceId == part.ownerId);
                bool engineOwner = placements.ContainsKey(part.ownerId);
                if (!carOwner && !engineOwner) throw Invalid("Unknown installed part owner.");
                if (part.location == PartLocation.Vehicle && !carOwner) throw Invalid("Vehicle part is not bound to a car.");
                if (part.location == PartLocation.Assembly && !engineOwner) throw Invalid("Assembly part is not owned by an engine.");
            }
        }

        static void ValidateReciprocalLinks(IList<OwnedCar> cars, Dictionary<string, string> links,
            Dictionary<string, EngineAssemblyInstance> placements)
        {
            foreach (OwnedCar car in cars)
            {
                string id = links[car.instanceId];
                if (!string.IsNullOrEmpty(id) && (!placements.TryGetValue(id, out EngineAssemblyInstance engine) || engine.parentVehicleId != car.instanceId)) throw Invalid("Car engine link is unknown or not reciprocal.");
            }
            foreach (EngineAssemblyInstance engine in placements.Values)
                if (!string.IsNullOrEmpty(engine.parentVehicleId) && (!links.TryGetValue(engine.parentVehicleId, out string id) || id != engine.instanceId)) throw Invalid("Engine placement link is unknown or not reciprocal.");
        }

        static void EnsureStrictlyIncreasing(IEnumerable<long> values, string name)
        {
            long previous = -1;
            foreach (long value in values) { if (value < 0 || value <= previous) throw Invalid("Invalid " + name + " ordering."); previous = value; }
        }

        static void EnsureDealerCoverage(Dictionary<string, TypedStateRecord> hardware,
            Dictionary<string, TypedStateRecord> wrappers, HashSet<string> listingIds)
        {
            foreach (var pair in hardware)
                if (FindNullableOrder(pair.Value, 1) == null && !listingIds.Contains(pair.Key)) throw Invalid("Dealer part is missing its listing.");
            foreach (var pair in wrappers)
                if (FindNullableOrder(pair.Value, 1) == null && !listingIds.Contains(pair.Key)) throw Invalid("Dealer loose unit is missing its listing.");
            foreach (string id in listingIds)
                if ((!hardware.ContainsKey(id) || FindNullableOrder(hardware[id], 1) != null) && (!wrappers.ContainsKey(id) || FindNullableOrder(wrappers[id], 1) != null)) throw Invalid("Dealer listing is not a dealer root.");
        }

        static List<string> ReadOrderedRootRows(Dictionary<string, TypedStateRecord> rows, string table)
        {
            var ordered = new SortedDictionary<long, string>();
            foreach (var pair in rows)
            {
                long? ordinal = FindNullableOrder(pair.Value, 1);
                if (!ordinal.HasValue) continue;
                if (ordered.ContainsKey(ordinal.Value)) throw Invalid("Duplicate owned root ordinal in " + table + ".");
                ordered.Add(ordinal.Value, pair.Key);
            }
            return ordered.Values.ToList();
        }

        static long? FindNullableOrder(TypedStateRecord row, int fieldIndex)
        {
            TypedStateField field = row.Fields()[fieldIndex];
            return field.Kind == TypedStateValueKind.Null ? (long?)null : row.ReadInt64(field.Name);
        }

        static Dictionary<string, TypedStateRecord> Index(IEnumerable<TypedStateRecord> source, string table)
        {
            var result = new Dictionary<string, TypedStateRecord>(StringComparer.Ordinal);
            foreach (TypedStateRecord row in source)
            {
                if (row == null || row.TableName != table || string.IsNullOrEmpty(row.RecordKey) || result.ContainsKey(row.RecordKey)) throw Invalid("Duplicate, missing, or cross-table row in " + table + ".");
                result.Add(row.RecordKey, row);
            }
            return result;
        }

        static void EnsureDense(IEnumerable<long> values, string name)
        {
            long expected = 0;
            foreach (long value in values) if (value != expected++) throw Invalid("Non-dense " + name + " ordering.");
        }
        static void Require<T>(ICollection<T> list, string field) { if (list == null) throw Invalid("Missing " + field + " header."); }
        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
