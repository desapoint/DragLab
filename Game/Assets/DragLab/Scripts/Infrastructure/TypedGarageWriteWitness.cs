using System;
using System.Collections.Generic;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal sealed class TypedGarageWriteWitness
    {
        internal readonly string EngineId, EngineModel, EngineName;
        internal readonly CheckoutCarCoreWitness Car;
        internal readonly int Cash;
        internal readonly long LastEconomyTicks;

        internal TypedGarageWriteWitness(EngineAssemblyInstance engine, OwnedCar car, int cash, long lastEconomyUtcTicks)
        {
            if (cash < 0 || lastEconomyUtcTicks < 0) throw new ArgumentOutOfRangeException(nameof(cash));
            EngineId = engine?.instanceId;
            EngineModel = engine?.vehicleDefinitionId;
            EngineName = engine?.customName;
            Car = car == null ? null : new CheckoutCarCoreWitness(car);
            Cash = cash;
            LastEconomyTicks = lastEconomyUtcTicks;
        }

        internal bool Matches(PlayerProfile owner, EngineAssemblyInstance engine, int? expectedCash = null)
            => owner.cash == (expectedCash ?? Cash) && owner.lastEconomyUtcTicks == LastEconomyTicks &&
                (Car == null ? owner.SelectedCar == null : Car.Matches(owner.SelectedCar)) &&
                (EngineId == null ? engine == null : engine != null && engine.instanceId == EngineId &&
                    engine.vehicleDefinitionId == EngineModel && engine.customName == EngineName);

        internal byte[] BindIntent(string table, byte[] original)
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Blob("original_intent", original),
                Text("engine_model", EngineModel),
                Text("engine_name", EngineName),
                TypedStateField.Int64("cash", Cash),
                TypedStateField.Int64("economy_ticks", LastEconomyTicks)
            };
            if (Car != null)
            {
                fields.Add(TypedStateField.Text("car_model", Car.VehicleId));
                fields.Add(TypedStateField.Text("chassis_id", Car.ChassisId));
                fields.Add(Text("garage_job_id", Car.GarageJobId));
                fields.Add(Text("mounted_engine_id", Car.EngineId));
                fields.Add(TypedStateField.Int64("installed_version", Car.InstalledVersion));
                fields.Add(TypedStateField.Int64("fuel_initialized", Car.FuelInitialized ? 1 : 0));
                if (Car.Fuel != null)
                {
                    fields.Add(TypedStateField.Int64("fuel_litres_bits", BitConverter.DoubleToInt64Bits(Car.Fuel.Litres)));
                    fields.Add(TypedStateField.Int64("fuel_cumulative_used_bits", BitConverter.DoubleToInt64Bits(Car.Fuel.CumulativeUsedLitres)));
                    fields.Add(TypedStateField.Int64("fuel_flow_bits", BitConverter.DoubleToInt64Bits(Car.Fuel.FlowLitresPerSecond)));
                }
            }
            return new TypedStateRecord(table, "v2", fields).HashBytes();

            TypedStateField Text(string key, string value)
                => value == null ? TypedStateField.Null(key) : TypedStateField.Text(key, value);
        }
    }
}
