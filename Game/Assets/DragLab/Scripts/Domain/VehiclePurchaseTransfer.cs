using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    // Detached acquired-owner projection for one complete dealer listing.
    // It contains no profile, market, payment, or Unity object references.
    internal sealed class VehiclePurchaseTransfer
    {
        internal OwnedCar Car { get; }
        internal EngineAssemblyInstance Engine { get; }
        internal IReadOnlyList<PartInstance> Parts { get; }

        VehiclePurchaseTransfer(OwnedCar car, EngineAssemblyInstance engine, PartInstance[] parts)
        {
            Car = car;
            Engine = engine;
            Parts = new ReadOnlyCollection<PartInstance>(parts);
        }

        internal static VehiclePurchaseTransfer Prepare(MechanicalCatalog catalog, VehicleOffer offer,
            string carId, string chassisId, string engineId)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            using (var reader = CartApplyCatalogReaders.Scoped(catalog))
                return Prepare(reader, offer, carId, chassisId, engineId);
        }

        internal static VehiclePurchaseTransfer Prepare(ICartCatalogRead catalog, VehicleOffer offer,
            string carId, string chassisId, string engineId)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (offer?.parts == null || offer.parts.Count == 0)
                throw new InvalidOperationException("Vehicle purchase transfer requires a complete seller listing.");
            var transfer = Create(catalog, offer, carId, chassisId, engineId);
            var authoredSpec = catalog.Spec(offer.model);
            var resolved = ValidateAcquiredValues(catalog, authoredSpec, transfer);
            NormalizeAcquiredParts(catalog, transfer, resolved);
            ValidateNormalizedWheelMembers(catalog, authoredSpec, transfer);
            ValidateTransferredIdentities(transfer);
            return transfer;
        }

        // Existing purchase and preview paths retain their historic sequence:
        // construct the owner, publish it to a candidate, then let Ensure normalize it.
        internal static VehiclePurchaseTransfer Create(MechanicalCatalog catalog, VehicleOffer offer,
            string carId, string chassisId, string engineId)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            using (var reader = CartApplyCatalogReaders.Live(catalog))
                return Create(reader, offer, carId, chassisId, engineId);
        }

        static VehiclePurchaseTransfer Create(ICartCatalogRead catalog, VehicleOffer offer,
            string carId, string chassisId, string engineId)
        {
            if (offer == null) throw new ArgumentNullException(nameof(offer));
            if (string.IsNullOrWhiteSpace(carId)) throw new ArgumentException("Car identity is required.", nameof(carId));
            if (string.IsNullOrWhiteSpace(chassisId)) throw new ArgumentException("Chassis identity is required.", nameof(chassisId));
            if (string.IsNullOrWhiteSpace(engineId)) throw new ArgumentException("Engine identity is required.", nameof(engineId));

            var car = new OwnedCar
            {
                instanceId = carId,
                chassisId = chassisId,
                engineAssemblyId = engineId,
                vehicleId = offer.model,
                tune = offer.stock.Copy(),
                paintHex = offer.paint,
                mileageKm = offer.mileageKm,
                usedHistory = new List<string>(offer.historyNotes ?? new List<string>()),
                fuel = offer.fuel.Copy(),
                fluids = offer.fluids.Copy(),
                fuelInitialized = true,
                massVersion = 1,
                serviceHardwareVersion = 1
            };
            car.installed = new InstalledBuild { instanceId = car.instanceId, vehicleDefinitionId = car.vehicleId };
            var engine = new EngineAssemblyInstance
            {
                instanceId = car.engineAssemblyId,
                parentVehicleId = car.instanceId,
                vehicleDefinitionId = car.vehicleId
            };

            var parts = new List<PartInstance>(offer.parts.Count);
            foreach (var source in offer.parts)
            {
                var part = source.Copy();
                var definition = catalog.FindDefinition(part.definitionId);
                part.location = MechanicalCatalog.EngineSlot(definition.category)
                    ? PartLocation.Assembly
                    : PartLocation.Vehicle;
                part.ownerId = MechanicalCatalog.EngineSlot(definition.category) ? car.engineAssemblyId : car.instanceId;
                part.slot = definition.category.ToString();
                part.storageId = "";
                parts.Add(part);
                car.installed.slots.Add(new SlotBinding { slot = part.slot, partInstanceId = part.instanceId });
            }
            return new VehiclePurchaseTransfer(car, engine, parts.ToArray());
        }

        static void NormalizeAcquiredParts(ICartCatalogRead catalog, VehiclePurchaseTransfer transfer,
            BuildResolution resolved)
        {
            foreach (var part in transfer.Parts)
            {
                var definition = catalog.FindDefinition(part.definitionId);
                if (definition.category != PartCategory.Wheels && EngineElements.Count(resolved.spec, definition) > 0 &&
                    (part.condition.elements == null || part.condition.elements.Length == 0))
                    throw new InvalidOperationException("Dealer component member records are missing.");
                EngineElements.Ensure(resolved.spec, definition, part);
                ClutchHardware.Ensure(definition, part.condition);
                if (definition.category == PartCategory.Tires)
                {
                    TireDynamics.Ensure(part.condition);
                    foreach (var tire in part.condition.tires)
                        if (string.IsNullOrWhiteSpace(tire.id))
                            throw new InvalidOperationException("Dealer tire member identity is missing.");
                }
                else if (definition.category == PartCategory.Wheels)
                {
                    WheelFitments.Ensure(part);
                }
            }
        }

        static BuildResolution ValidateAcquiredValues(ICartCatalogRead catalog, VehicleSpec authoredSpec,
            VehiclePurchaseTransfer transfer)
        {
            var car = transfer.Car;
            if (!MechanicsSchema.Finite(car.mileageKm) || car.mileageKm < 0 ||
                car.usedHistory == null || car.usedHistory.Count > 16 || car.usedHistory.Any(note =>
                    string.IsNullOrWhiteSpace(note) || note.Length > 160 || note.Any(char.IsControl)) ||
                MassDynamics.ValidateInputs(authoredSpec, car.tune) != null ||
                car.serviceHardwareVersion != 1 || car.fluids == null ||
                car.fluids.Validate(authoredSpec.fluids) != null || car.fuel == null ||
                car.fuel.Validate(authoredSpec.fuel) != null || !car.fuelInitialized || car.massVersion != 1 ||
                car.installed == null || car.installed.version != MechanicsSchema.Version ||
                car.installed.slots == null ||
                car.installed.instanceId != car.instanceId || car.installed.vehicleDefinitionId != car.vehicleId ||
                transfer.Engine.instanceId != car.engineAssemblyId || transfer.Engine.parentVehicleId != car.instanceId ||
                transfer.Engine.vehicleDefinitionId != car.vehicleId || transfer.Engine.slots == null ||
                transfer.Engine.slots.Count != 0)
                throw new InvalidOperationException("Dealer vehicle transfer contains invalid acquired-car values.");

            var resolvedParts = new Dictionary<PartCategory, string>();
            foreach (var part in transfer.Parts)
            {
                var definition = part == null ? null : catalog.FindDefinition(part.definitionId);
                if (definition == null || !catalog.Fits(authoredSpec, definition) || part.ValidateReadOnly() != null ||
                    part.slot != definition.category.ToString() ||
                    part.location != (MechanicalCatalog.EngineSlot(definition.category) ? PartLocation.Assembly : PartLocation.Vehicle) ||
                    part.ownerId != (MechanicalCatalog.EngineSlot(definition.category) ? car.engineAssemblyId : car.instanceId) ||
                    resolvedParts.ContainsKey(definition.category) ||
                    definition.category != PartCategory.Clutch && part.condition.clutch != null)
                    throw new InvalidOperationException("Dealer component does not fit its acquired owner slot.");

                resolvedParts.Add(definition.category, definition.id);
                foreach (var element in part.condition.elements ?? Array.Empty<EngineElement>())
                    if (element == null || !EngineElements.FaultAllowed(definition.category, element))
                        throw new InvalidOperationException("Dealer component has an invalid typed member.");

                if (definition.category == PartCategory.Tires)
                {
                    if (part.condition.elements == null || part.condition.elements.Length != 4 ||
                        part.condition.elements.Any(element => !(element is TireCondition)))
                        throw new InvalidOperationException("Dealer tire assembly must contain four tire members.");
                    foreach (var tire in part.condition.elements.Cast<TireCondition>())
                    {
                        var tireDefinition = catalog.FindDefinition(string.IsNullOrEmpty(tire.definitionId)
                            ? part.definitionId : tire.definitionId);
                        if (tireDefinition == null || tireDefinition.category != PartCategory.Tires ||
                            !catalog.Fits(authoredSpec, tireDefinition))
                            throw new InvalidOperationException("Dealer tire specification does not fit the acquired vehicle.");
                    }
                }

                var binding = car.installed.slots.SingleOrDefault(candidate => candidate.partInstanceId == part.instanceId);
                if (binding == null || binding.slot != part.slot)
                    throw new InvalidOperationException("Dealer component binding does not match its acquired slot.");
            }

            var resolved = catalog.Resolve(car.vehicleId, resolvedParts, car.tune);
            if (!resolved.Drivable)
                throw new InvalidOperationException("Dealer vehicle transfer is not a drivable authored build.");
            if (car.installed.slots.Count != transfer.Parts.Count)
                throw new InvalidOperationException("Dealer vehicle transfer has an incomplete installed build.");
            return resolved;
        }

        static void ValidateTransferredIdentities(VehiclePurchaseTransfer transfer)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            AddIdentity(ids, transfer.Car.instanceId);
            AddIdentity(ids, transfer.Car.chassisId);
            AddIdentity(ids, transfer.Engine.instanceId);
            foreach (var part in transfer.Parts)
            {
                if (part == null)
                    throw new InvalidOperationException("Dealer component identity is missing or duplicated.");
                AddIdentity(ids, part.instanceId);
                foreach (var element in part.condition.elements ?? Array.Empty<EngineElement>())
                    if (element == null) throw new InvalidOperationException("Dealer component member identity is missing or duplicated.");
                    else AddIdentity(ids, element.id);
            }
        }

        static void ValidateNormalizedWheelMembers(ICartCatalogRead catalog, VehicleSpec authoredSpec,
            VehiclePurchaseTransfer transfer)
        {
            foreach (var part in transfer.Parts)
            {
                var definition = catalog.FindDefinition(part.definitionId);
                if (definition.category != PartCategory.Wheels) continue;
                if (part.ValidateReadOnly() != null || part.condition.elements == null ||
                    part.condition.elements.Length != 4)
                    throw new InvalidOperationException("Dealer wheel assembly must contain four valid wheel members.");
                var positions = new HashSet<int>();
                foreach (var element in part.condition.elements)
                {
                    var wheel = element as WheelElement;
                    var wheelDefinition = wheel == null ? null : catalog.FindDefinition(
                        string.IsNullOrEmpty(wheel.definitionId) ? part.definitionId : wheel.definitionId);
                    if (wheel == null || wheel.Validate() != null || string.IsNullOrWhiteSpace(wheel.id) ||
                        wheel.role != "wheel" || wheel.cylinder < 0 || wheel.cylinder > 3 ||
                        !positions.Add(wheel.cylinder) || wheelDefinition == null ||
                        wheelDefinition.category != PartCategory.Wheels || !catalog.Fits(authoredSpec, wheelDefinition))
                        throw new InvalidOperationException("Dealer wheel member has an invalid position or fitment.");
                }
            }
        }

        static void AddIdentity(HashSet<string> ids, string value)
        {
            if (string.IsNullOrWhiteSpace(value) || !ids.Add(value))
            {
                throw new InvalidOperationException("Dealer component identity is missing or duplicated.");
            }
        }
    }
}
