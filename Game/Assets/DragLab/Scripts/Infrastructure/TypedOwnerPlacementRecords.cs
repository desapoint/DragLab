using System;
using System.IO;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Typed codecs for owner bindings and car/engine placement links.</summary>
    internal static class TypedOwnerPlacementRecords
    {
        internal const string BindingTable = "owner_slot_bindings";
        internal const string CarLinkTable = "car_engine_links";
        internal const string EnginePlacementTable = "engine_placements";

        static readonly string[] BindingColumns = { "owner_id", "slot", "part_id", "binding_order" };
        static readonly string[] CarLinkColumns = { "car_id", "engine_assembly_id" };
        static readonly string[] EnginePlacementColumns = { "engine_id", "parent_vehicle_id", "storage_id" };

        internal static TypedStateRecord CaptureBinding(string ownerId, SlotBinding binding, long bindingOrder)
        {
            if (ownerId == null) throw new ArgumentNullException(nameof(ownerId));
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            RequireIdentity(ownerId, "ownerId");
            RequireIdentity(binding.partInstanceId, nameof(binding.partInstanceId));
            RequireIdentity(binding.slot, nameof(binding.slot));
            if (bindingOrder < 0) throw new ArgumentOutOfRangeException(nameof(bindingOrder));

            var owner = TypedStateField.Text("owner_id", ownerId);
            var slot = TypedStateField.Text("slot", binding.slot);
            string key = TypedStateEncoding.CompositeKey(owner, slot);
            return new TypedStateRecord(BindingTable, key, new[]
            {
                owner, slot,
                TypedStateField.Text("part_id", binding.partInstanceId),
                TypedStateField.Int64("binding_order", bindingOrder)
            });
        }

        internal static SlotBinding RestoreBinding(TypedStateRecord row, out string ownerId, out long bindingOrder)
        {
            var read = new SqlitePhysicalPartRow(row, BindingTable, true, BindingColumns);
            ownerId = read.Text(0);
            string slot = read.Text(1);
            string partId = read.Text(2);
            bindingOrder = read.Long(3);
            RequireIdentity(partId, "part_id");
            if (bindingOrder < 0) throw new InvalidDataException("Negative owner slot binding order.");
            return new SlotBinding { slot = slot, partInstanceId = partId };
        }

        internal static TypedStateRecord CaptureCarLink(OwnedCar car)
        {
            if (car == null) throw new ArgumentNullException(nameof(car));
            RequireIdentity(car.instanceId, nameof(car.instanceId));
            return new TypedStateRecord(CarLinkTable, car.instanceId, new[]
            {
                TypedStateField.Text("car_id", car.instanceId),
                SqlitePhysicalPartRow.TextField("engine_assembly_id", car.engineAssemblyId)
            });
        }

        internal static void ApplyCarLink(TypedStateRecord row, OwnedCar car)
        {
            if (car == null) throw new ArgumentNullException(nameof(car));
            var read = new SqlitePhysicalPartRow(row, CarLinkTable, CarLinkColumns);
            string carId = read.Text(0);
            string engineId = read.Text(1, true);
            if (!string.Equals(carId, car.instanceId, StringComparison.Ordinal))
                throw new InvalidDataException("Car engine link does not match its target car.");
            car.engineAssemblyId = engineId;
        }

        internal static TypedStateRecord CaptureEnginePlacement(EngineAssemblyInstance engine)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            RequireIdentity(engine.instanceId, nameof(engine.instanceId));
            return new TypedStateRecord(EnginePlacementTable, engine.instanceId, new[]
            {
                TypedStateField.Text("engine_id", engine.instanceId),
                SqlitePhysicalPartRow.TextField("parent_vehicle_id", engine.parentVehicleId),
                SqlitePhysicalPartRow.TextField("storage_id", engine.storageId)
            });
        }

        internal static void ApplyEnginePlacement(TypedStateRecord row, EngineAssemblyInstance engine)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            var read = new SqlitePhysicalPartRow(row, EnginePlacementTable, EnginePlacementColumns);
            string engineId = read.Text(0);
            string parentVehicleId = read.Text(1, true);
            string storageId = read.Text(2, true);
            if (!string.Equals(engineId, engine.instanceId, StringComparison.Ordinal))
                throw new InvalidDataException("Engine placement does not match its target engine.");
            engine.parentVehicleId = parentVehicleId;
            engine.storageId = storageId;
        }

        static void RequireIdentity(string value, string field)
        {
            if (string.IsNullOrEmpty(value)) throw new InvalidDataException("Missing typed owner placement identity: " + field + ".");
        }
    }
}
