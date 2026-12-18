using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Dormant schema-8 codecs for authenticated owned cores and garage selection.</summary>
    internal static class TypedGarageRecords
    {
        internal const string CarTable = "owned_car_core";
        internal const string CarHistoryTable = "owned_car_history_notes";
        internal const string EngineTable = "owned_engine_core";
        internal const string SelectionTable = "garage_selection";
        internal const string SelectionKey = "1";

        static readonly string[] CarColumns = { "car_id", "definition_id", "car_order", "chassis_id", "custom_name", "garage_job_id", "installed_version", "fuel_initialized", "fuel_litres_bits", "fuel_cumulative_used_bits", "fuel_flow_bits", "mass_version", "service_version", "thermal_utc_ticks", "mileage_bits", "best_quarter_bits", "best_sixty_foot_bits", "best_eighth_bits", "best_trap_bits", "best_reaction_bits", "completed_runs" };
        static readonly string[] HistoryColumns = { "car_id", "note_order", "note" };
        static readonly string[] EngineColumns = { "engine_id", "definition_id", "engine_order", "custom_name" };
        static readonly string[] SelectionColumns = { "singleton", "car_id" };

        internal static TypedStateRecord CaptureCar(OwnedCar car, long order)
        {
            if (car == null) throw new ArgumentNullException(nameof(car));
            RequireId(car.instanceId, "car_id"); RequireId(car.vehicleId, "definition_id"); RequireId(car.chassisId, "chassis_id");
            RequireOrder(order, "car_order");
            if (car.installed == null || car.installed.version != MechanicsSchema.Version || car.installed.instanceId != car.instanceId || car.installed.vehicleDefinitionId != car.vehicleId)
                throw Invalid("Owned car installed build does not match its core.");
            if (car.massVersion != 1 || car.serviceHardwareVersion != 1 || !car.fuelInitialized || car.fuel == null) throw Invalid("Owned car fuel, mass or service state is invalid.");
            return new TypedStateRecord(CarTable, car.instanceId, new[] {
                TypedStateField.Text("car_id", car.instanceId), TypedStateField.Text("definition_id", car.vehicleId),
                TypedStateField.Int64("car_order", order), TypedStateField.Text("chassis_id", car.chassisId),
                NullableText("custom_name", car.customName), NullableText("garage_job_id", car.garageJobId),
                TypedStateField.Int64("installed_version", car.installed == null ? 0 : car.installed.version),
                TypedStateField.Int64("fuel_initialized", car.fuelInitialized ? 1 : 0),
                Bits("fuel_litres_bits", car.fuel.litres), Bits("fuel_cumulative_used_bits", car.fuel.cumulativeUsedLitres), Bits("fuel_flow_bits", car.fuel.flowLitresPerSecond),
                TypedStateField.Int64("mass_version", car.massVersion), TypedStateField.Int64("service_version", car.serviceHardwareVersion),
                TypedStateField.Int64("thermal_utc_ticks", car.thermalUtcTicks), Bits("mileage_bits", car.mileageKm),
                Bits("best_quarter_bits", car.bestQuarterSeconds), Bits("best_sixty_foot_bits", car.bestSixtyFootSeconds),
                Bits("best_eighth_bits", car.bestEighthSeconds), Bits("best_trap_bits", car.bestTrapKmh),
                Bits("best_reaction_bits", car.bestReactionSeconds), TypedStateField.Int64("completed_runs", car.completedRuns)
            });
        }

        internal static OwnedCar RestoreCar(TypedStateRecord row, string authenticatedDefinitionId, out long order)
        {
            var read = new SqlitePhysicalPartRow(row, CarTable, CarColumns);
            string id = read.Text(0), definition = read.Text(1);
            RequireId(id, "car_id"); RequireId(definition, "definition_id"); RequireId(read.Text(3), "chassis_id");
            if (!string.Equals(definition, authenticatedDefinitionId, StringComparison.Ordinal)) throw Invalid("Owned car model differs from its authenticated core.");
            if (!string.Equals(id, row.RecordKey, StringComparison.Ordinal)) throw Invalid("Owned car key differs from car_id.");
            order = read.Long(2); RequireOrder(order, "car_order");
            var customName = read.Text(4, true); var garageJob = read.Text(5, true);
            long installedVersion = read.Long(6); if (installedVersion != MechanicsSchema.Version) throw Invalid("Unsupported installed build version.");
            long initialized = read.Long(7); if (initialized != 0 && initialized != 1) throw Invalid("Invalid fuel initialization flag.");
            long mass = read.Long(11), service = read.Long(12), thermal = read.Long(13), completed = read.Long(20);
            if (mass != 1 || service != 1 || initialized != 1 || thermal < 0 || thermal > DateTime.MaxValue.Ticks || completed < 0 || completed > int.MaxValue) throw Invalid("Owned car core integer is out of range.");
            return new OwnedCar { instanceId = id, vehicleId = definition, chassisId = read.Text(3), customName = customName,
                garageJobId = garageJob, installed = new InstalledBuild { version = (int)installedVersion, instanceId = id, vehicleDefinitionId = definition },
                fuelInitialized = initialized == 1, fuel = new FuelState { litres = Unbits(read.Long(8)), cumulativeUsedLitres = Unbits(read.Long(9)), flowLitresPerSecond = Unbits(read.Long(10)) },
                massVersion = (int)mass, serviceHardwareVersion = (int)service, thermalUtcTicks = thermal,
                mileageKm = Unbits(read.Long(14)), bestQuarterSeconds = Unbits(read.Long(15)), bestSixtyFootSeconds = Unbits(read.Long(16)),
                bestEighthSeconds = Unbits(read.Long(17)), bestTrapKmh = Unbits(read.Long(18)), bestReactionSeconds = Unbits(read.Long(19)), completedRuns = (int)completed };
        }

        internal static bool MatchesCartCore(TypedStateRecord core, CheckoutCarCoreWitness car,
            CartApplyFuelSnapshot expectedFuel = null)
        {
            if (core == null || car == null) return false;
            expectedFuel ??= car.Fuel;
            return core.ReadText("car_id") == car.CarId &&
                core.ReadText("definition_id") == car.VehicleId && core.ReadText("chassis_id") == car.ChassisId &&
                core.Fields().Single(field => field.Name == "garage_job_id").TextValue == car.GarageJobId &&
                core.ReadInt64("installed_version") == car.InstalledVersion &&
                core.ReadInt64("fuel_initialized") == (car.FuelInitialized ? 1 : 0) && expectedFuel != null &&
                core.ReadInt64("fuel_litres_bits") == BitConverter.DoubleToInt64Bits(expectedFuel.Litres) &&
                core.ReadInt64("fuel_cumulative_used_bits") == BitConverter.DoubleToInt64Bits(expectedFuel.CumulativeUsedLitres) &&
                core.ReadInt64("fuel_flow_bits") == BitConverter.DoubleToInt64Bits(expectedFuel.FlowLitresPerSecond);
        }

        internal static TypedStateRecord WithFuel(TypedStateRecord core, CartApplyFuelSnapshot fuel)
        {
            if (core == null || core.TableName != CarTable || fuel == null)
                throw new ArgumentException("An owned car core and exact fuel values are required.");
            var fields = core.Fields();
            for (int i = 0; i < fields.Length; i++)
            {
                switch (fields[i].Name)
                {
                    case "fuel_litres_bits": fields[i] = Bits(fields[i].Name, fuel.Litres); break;
                    case "fuel_cumulative_used_bits": fields[i] = Bits(fields[i].Name, fuel.CumulativeUsedLitres); break;
                    case "fuel_flow_bits": fields[i] = Bits(fields[i].Name, fuel.FlowLitresPerSecond); break;
                }
            }
            return new TypedStateRecord(CarTable, core.RecordKey, fields);
        }

        internal static TypedStateRecord CaptureCarHistory(string carId, long noteOrder, string note)
        {
            RequireId(carId, "car_id"); RequireOrder(noteOrder, "note_order"); if (note == null) throw new ArgumentNullException(nameof(note));
            ValidateHistory(noteOrder, note);
            var id = TypedStateField.Text("car_id", carId); var position = TypedStateField.Int64("note_order", noteOrder);
            return new TypedStateRecord(CarHistoryTable, TypedStateEncoding.CompositeKey(id, position), new[] { id, position, TypedStateField.Text("note", note) });
        }

        internal static string RestoreCarHistory(TypedStateRecord row, string expectedCarId, out long noteOrder)
        {
            if (row == null || row.TableName != CarHistoryTable) throw Invalid("Unexpected car history table.");
            var fields = row.Fields(); if (fields.Length != HistoryColumns.Length) throw Invalid("Unexpected car history field count.");
            for (int i = 0; i < fields.Length; i++) if (fields[i].Name != HistoryColumns[i]) throw Invalid("Unexpected car history field order.");
            if (fields[0].Kind != TypedStateValueKind.Text || fields[1].Kind != TypedStateValueKind.Int64 || fields[2].Kind != TypedStateValueKind.Text) throw Invalid("Unexpected car history value kind.");
            string carId = fields[0].TextValue; noteOrder = fields[1].Int64Value; RequireId(carId, "car_id"); RequireOrder(noteOrder, "note_order"); ValidateHistory(noteOrder, fields[2].TextValue);
            if (!string.Equals(carId, expectedCarId, StringComparison.Ordinal) || !string.Equals(row.RecordKey, TypedStateEncoding.CompositeKey(TypedStateField.Text("car_id", carId), TypedStateField.Int64("note_order", noteOrder)), StringComparison.Ordinal)) throw Invalid("Car history key or owner is inconsistent.");
            return fields[2].TextValue;
        }

        internal static TypedStateRecord CaptureEngine(EngineAssemblyInstance engine, long order)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine)); RequireId(engine.instanceId, "engine_id"); RequireId(engine.vehicleDefinitionId, "definition_id"); RequireOrder(order, "engine_order"); ValidateName(engine.customName);
            return new TypedStateRecord(EngineTable, engine.instanceId, new[] { TypedStateField.Text("engine_id", engine.instanceId), TypedStateField.Text("definition_id", engine.vehicleDefinitionId), TypedStateField.Int64("engine_order", order), NullableText("custom_name", engine.customName) });
        }

        internal static EngineAssemblyInstance RestoreEngine(TypedStateRecord row, string authenticatedDefinitionId, out long order)
        {
            var read = new SqlitePhysicalPartRow(row, EngineTable, EngineColumns); string id = read.Text(0), definition = read.Text(1);
            RequireId(id, "engine_id"); RequireId(definition, "definition_id"); if (!string.Equals(id, row.RecordKey, StringComparison.Ordinal)) throw Invalid("Owned engine key differs from engine_id.");
            if (!string.Equals(definition, authenticatedDefinitionId, StringComparison.Ordinal)) throw Invalid("Owned engine model differs from its authenticated core.");
            order = read.Long(2); RequireOrder(order, "engine_order"); string customName = read.Text(3, true); ValidateName(customName);
            return new EngineAssemblyInstance { instanceId = id, vehicleDefinitionId = definition, customName = customName };
        }

        internal static TypedStateRecord CaptureSelection(PlayerProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            string selected = profile.selectedOwnedVehicleId;
            if (string.IsNullOrEmpty(selected)) selected = null;
            if (selected == null)
            {
                if (!string.IsNullOrEmpty(profile.selectedVehicleId) || profile.cars?.Count > 0)
                    throw Invalid("Garage selection is missing or has a model without a car.");
            }
            else
            {
                OwnedCar selectedCar = profile.cars == null ? null : profile.cars.Find(car => car != null && car.instanceId == selected);
                if (selectedCar == null || string.IsNullOrEmpty(selectedCar.vehicleId) || !string.Equals(profile.selectedVehicleId, selectedCar.vehicleId, StringComparison.Ordinal)) throw Invalid("Garage selection does not match its owner core.");
            }
            return new TypedStateRecord(SelectionTable, SelectionKey, new[] { TypedStateField.Int64("singleton", 1), NullableText("car_id", selected) });
        }

        internal static void RestoreSelection(TypedStateRecord row, PlayerProfile target, IDictionary<string, OwnedCar> authenticatedCars)
        {
            if (target == null) throw new ArgumentNullException(nameof(target)); if (authenticatedCars == null) throw new ArgumentNullException(nameof(authenticatedCars));
            string carId = ReadSelectionCarId(row);
            if (carId == null)
            {
                if (authenticatedCars.Count != 0) throw Invalid("A populated garage needs a selected car.");
                target.selectedOwnedVehicleId = "";
                target.selectedVehicleId = "";
                return;
            }
            if (!authenticatedCars.TryGetValue(carId, out var car) || car == null || !string.Equals(car.instanceId, carId, StringComparison.Ordinal) || string.IsNullOrEmpty(car.vehicleId)) throw Invalid("Selected car is not an authenticated owner core.");
            target.selectedOwnedVehicleId = carId; target.selectedVehicleId = car.vehicleId;
        }

        internal static string ReadSelectionCarId(TypedStateRecord row)
        {
            var read = SqlitePhysicalPartRow.IntegerKey(row, SelectionTable, 1, SelectionColumns);
            if (!string.Equals(row.RecordKey, SelectionKey, StringComparison.Ordinal) || read.Long(0) != 1)
                throw Invalid("Garage selection singleton is invalid.");
            return read.Text(1, true);
        }

        static TypedStateField Bits(string name, double value)
        {
            if (!MechanicsSchema.Finite(value)) throw Invalid("Nonfinite owned vehicle value: " + name + ".");
            return TypedStateField.Int64(name, BitConverter.DoubleToInt64Bits(value));
        }

        static double Unbits(long value)
        {
            double number = BitConverter.Int64BitsToDouble(value);
            return MechanicsSchema.Finite(number) ? number : throw Invalid("Nonfinite owned vehicle value.");
        }
        static TypedStateField NullableText(string name, string value) => value == null ? TypedStateField.Null(name) : TypedStateField.Text(name, value);
        static void RequireId(string value, string field) { if (string.IsNullOrEmpty(value)) throw Invalid("Missing typed garage identity: " + field + "."); }
        static void RequireOrder(long value, string field) { if (value < 0) throw Invalid("Negative typed garage order: " + field + "."); }
        static void ValidateHistory(long order, string note)
        {
            if (order > 15 || string.IsNullOrWhiteSpace(note) || note.Length > 160) throw Invalid("Invalid owned car history note.");
            foreach (char value in note) if (char.IsControl(value)) throw Invalid("Invalid owned car history note.");
        }
        static void ValidateName(string value)
        {
            if (value == null) return;
            if (value.Length > VehicleCollection.NameLimit) throw Invalid("Invalid owned engine name.");
            foreach (char item in value) if (char.IsControl(item)) throw Invalid("Invalid owned engine name.");
        }
        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
