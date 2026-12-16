using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Projects only payable checkout's affected owner topology and resources.</summary>
    internal static class CheckoutOwnerDeltas
    {
        internal static IReadOnlyList<CheckoutRowDelta> Prepare(ScopedCartPayment payment, CheckoutDurableBaseline baseline)
        {
            if (payment == null) throw new ArgumentNullException(nameof(payment));
            return Prepare(payment.Changes, payment.ResolveIdentity, baseline, null);
        }

        internal static IReadOnlyList<CheckoutRowDelta> PrepareSale(InventorySaleTransition sale, CheckoutDurableBaseline baseline)
        {
            VerifySaleSource(sale, baseline);
            return Prepare(sale.Changes, InventorySaleCommandAssembly.ExistingIdentity, baseline,
                sale.RetiredEngineId, sale.MountedCarId);
        }

        internal static IReadOnlyList<CheckoutRowDelta> Prepare(OrderedCartApplyResult changes,
            Func<CartApplyIdentityRef, string> resolve, CheckoutDurableBaseline baseline, string retiredEngineId,
            string saleCarId = null)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));

            var after = new Dictionary<(string Table, string Key), TypedStateRecord>();
            var before = new Dictionary<(string Table, string Key), TypedStateRecord>();
            var changedParts = (changes.Parts ?? Array.Empty<CartApplyPartSnapshot>())
                .Where(row => !row.Deleted)
                .ToDictionary(row => resolve(row.InstanceId), StringComparer.Ordinal);
            var cars = (changes.Cars ?? Array.Empty<CartApplyCarSnapshot>())
                .Where(row => !row.Deleted)
                .ToDictionary(row => resolve(row.InstanceId), StringComparer.Ordinal);
            var engines = (changes.Engines ?? Array.Empty<CartApplyEngineSnapshot>())
                .Where(row => !row.Deleted && resolve(row.InstanceId) != retiredEngineId)
                .ToDictionary(row => resolve(row.InstanceId), StringComparer.Ordinal);
            var snapshotSlots = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (CartApplyBindingSnapshot binding in cars.Values.SelectMany(car => car.Bindings ?? Array.Empty<CartApplyBindingSnapshot>())
                .Concat(engines.Values.SelectMany(engine => engine.Slots ?? Array.Empty<CartApplyBindingSnapshot>())))
            {
                if (binding == null) throw Invalid("Changed owner snapshot contains a null binding.");
                string partId = resolve(binding.PartId);
                if (string.IsNullOrEmpty(partId)) throw Invalid("Changed owner snapshot contains a binding without a part identity.");
                if (snapshotSlots.TryGetValue(partId, out string priorSlot) && priorSlot != binding.Slot)
                    throw Invalid("Changed owner snapshots disagree on an assembly member slot.");
                snapshotSlots[partId] = binding.Slot;
            }
            var durableSlots = baseline.Rows
                .Where(row => row.TableName == TypedOwnerPlacementRecords.BindingTable)
                .ToDictionary(row => row.ReadText("part_id"), row => row.ReadText("slot"), StringComparer.Ordinal);

            foreach (CartApplyCarSnapshot car in cars.Values)
            {
                string id = resolve(car.InstanceId);
                if (id == saleCarId)
                {
                    Add(after, baseline.Find("owners", id));
                    Add(after, baseline.Find(TypedGarageRecords.CarTable, id));
                }
                Add(after, TypedOwnerPlacementRecords.CaptureCarLink(new OwnedCar
                {
                    instanceId = id,
                    engineAssemblyId = resolve(car.EngineAssemblyId)
                }));
                if (car.Tune == null) throw Invalid("Changed car has no active tune snapshot.");
                Add(after, TypedActiveTuneRecord.Capture(id, RestoreTune(car.Tune)));
                if (car.Fluids == null) throw Invalid("Changed car has no fluid snapshot.");
                Add(after, Fluid("car", id, car.Fluids));

                // Supported payable transitions do not modify fuel. Fuel has no schema-4
                // typed row or authenticated before-image in CheckoutDurableBaseline.
                // If a future checkout transition changes fuel, this projection must be
                // extended with an owned durable before-image and typed fuel authority.
            }

            foreach (CartApplyEngineSnapshot engine in engines.Values)
            {
                string id = resolve(engine.InstanceId);
                string parentId = resolve(engine.ParentVehicleId);
                bool attached = !string.IsNullOrEmpty(parentId);
                if (attached == (engine.Fluids != null))
                    throw Invalid("Engine placement and fluid-owner presence disagree.");
                Add(after, TypedOwnerPlacementRecords.CaptureEnginePlacement(new EngineAssemblyInstance
                {
                    instanceId = id,
                    parentVehicleId = parentId,
                    storageId = engine.StorageId
                }));
                if (engine.Tune == null) throw Invalid("Changed engine has no active tune snapshot.");
                Add(after, TypedActiveTuneRecord.Capture(id, RestoreTune(engine.Tune)));
                if (engine.Fluids != null) Add(after, Fluid("engine", id, engine.Fluids));
            }

            var owners = (changes.Owners ?? Array.Empty<CartApplyOwnerSnapshot>())
                .Where(row => !row.Deleted && resolve(row.Identity) != retiredEngineId)
                .ToDictionary(row => resolve(row.Identity), StringComparer.Ordinal);
            foreach (CartApplyOwnerSnapshot owner in owners.Values)
            {
                string ownerId = resolve(owner.Identity);
                if (owner.PartIds == null)
                {
                    // A null binding collection and an empty collection both project to no
                    // relational rows; the typed schema has no separate collection-presence bit.
                    RemoveOwnerBindings(ownerId, baseline, before, after);
                    continue;
                }

                for (int order = 0; order < owner.PartIds.Length; order++)
                {
                    if (!owner.PartIds[order].HasValue) throw Invalid("Changed owner binding contains a null part identity.");
                    string partId = resolve(owner.PartIds[order].Value);
                    string slot;
                    if (snapshotSlots.TryGetValue(partId, out string snapshotSlot))
                        slot = snapshotSlot;
                    else if (changedParts.TryGetValue(partId, out CartApplyPartSnapshot part))
                        slot = part.Slot;
                    else if (durableSlots.TryGetValue(partId, out string durableSlot))
                        slot = durableSlot;
                    else
                    {
                        throw Invalid("Changed owner binding is missing its source or candidate slot.");
                    }
                    var binding = new SlotBinding { slot = slot, partInstanceId = partId };
                    Add(after, TypedOwnerPlacementRecords.CaptureBinding(ownerId, binding, order));
                    Add(after, InstalledSlot(ownerId, slot, partId));
                }
                RemoveOwnerBindings(ownerId, baseline, before, after, retainAfterKeys: true);
            }

            // The car and engine snapshots are the actual owners touched by this transition.
            // Attached-engine bindings are intentionally emitted under their car owner as
            // represented by Changes.Owners; engine placement/tune/fluid stay engine-keyed.
            foreach (var row in after.Values.ToArray())
            {
                if (row == null) continue;
                var key = (row.TableName, row.RecordKey);
                var prior = baseline.Find(key.TableName, key.RecordKey);
                if (prior != null) before[key] = prior;
            }

            // A changed engine becoming attached can lose its owner-level fluid row.
            foreach (CartApplyEngineSnapshot engine in engines.Values)
            {
                string id = resolve(engine.InstanceId);
                var key = (TypedFluidStateRecord.Table,
                    TypedStateEncoding.CompositeKey(TypedStateField.Text("owner_kind", "engine"), TypedStateField.Text("owner_id", id)));
                var prior = baseline.Find(key.Item1, key.Item2);
                if (engine.Fluids == null && prior != null)
                {
                    before[key] = prior;
                    after.Remove(key);
                }
            }

            if (retiredEngineId != null)
                CaptureRetiredEngineRows(baseline, retiredEngineId, before, after);

            var deltas = new List<CheckoutRowDelta>();
            foreach (var key in before.Keys.Union(after.Keys))
            {
                before.TryGetValue(key, out TypedStateRecord prior);
                after.TryGetValue(key, out TypedStateRecord next);
                if (retiredEngineId != null || prior == null || next == null || !prior.CanonicalBytes().AsSpan().SequenceEqual(next.CanonicalBytes()))
                    deltas.Add(new CheckoutRowDelta(prior, next));
            }
            return deltas.AsReadOnly();
        }

        static void VerifySaleSource(InventorySaleTransition sale, CheckoutDurableBaseline baseline)
        {
            var engine = sale.EngineBefore;
            if (engine == null) return;
            var engineOwner = baseline.Find("owners", engine.EngineId);
            if (engineOwner?.ReadText("kind") != "engine" ||
                engineOwner.ReadText("definition_id") != engine.VehicleDefinitionId)
                throw Invalid("The retired engine differs from its durable owner row.");
            var engineCore = baseline.Find(TypedGarageRecords.EngineTable, engine.EngineId);
            if (engineCore != null && engineCore.Fields().Single(field => field.Name == "custom_name").TextValue != sale.EngineNameBefore)
                throw Invalid("The retired engine name differs from its durable core.");
            InventorySaleCommandAssembly.RequireSaved(baseline, TypedOwnerPlacementRecords.CaptureEnginePlacement(new EngineAssemblyInstance
            {
                instanceId = engine.EngineId, parentVehicleId = engine.ParentVehicleId, storageId = engine.StorageId
            }));
            VerifySaleOwnerState(baseline, "engine", engine.EngineId, engine.Tune, engine.Fluids, engine.Bindings);

            var car = sale.MountedCarBefore;
            if (car == null) return;
            var carOwner = baseline.Find("owners", car.CarId);
            if (carOwner?.ReadText("kind") != "car" || carOwner.ReadText("definition_id") != car.VehicleId)
                throw Invalid("The retained chassis differs from its durable owner row.");
            var carCore = baseline.Find(TypedGarageRecords.CarTable, car.CarId);
            if (carCore != null && (car.VehicleId != engine.VehicleDefinitionId ||
                carCore.Fields().Single(field => field.Name == "garage_job_id").TextValue != car.GarageJobId ||
                car.Fuel == null || carCore.ReadInt64("fuel_litres_bits") != BitConverter.DoubleToInt64Bits(car.Fuel.litres) ||
                carCore.ReadInt64("fuel_cumulative_used_bits") != BitConverter.DoubleToInt64Bits(car.Fuel.cumulativeUsedLitres) ||
                carCore.ReadInt64("fuel_flow_bits") != BitConverter.DoubleToInt64Bits(car.Fuel.flowLitresPerSecond)))
                throw Invalid("The retained chassis model, fuel or garage assignment differs from the accepted sale.");
            InventorySaleCommandAssembly.RequireSaved(baseline, TypedOwnerPlacementRecords.CaptureCarLink(new OwnedCar
            {
                instanceId = car.CarId, engineAssemblyId = car.EngineId
            }));
            VerifySaleOwnerState(baseline, "car", car.CarId, car.Tune, car.Fluids, car.Bindings);
        }

        static void VerifySaleOwnerState(CheckoutDurableBaseline baseline, string kind, string id, Tune tune,
            FluidState fluids, IReadOnlyList<SlotBinding> bindings)
        {
            InventorySaleCommandAssembly.RequireSaved(baseline, TypedActiveTuneRecord.Capture(id, tune));
            if (fluids != null)
                InventorySaleCommandAssembly.RequireSaved(baseline, TypedFluidStateRecord.FromFluidState(kind, id, fluids).AsStateRecord());
            if (baseline.Rows.Count(row => row.TableName == TypedOwnerPlacementRecords.BindingTable &&
                row.ReadText("owner_id") == id) != bindings.Count)
                throw Invalid("The quoted owner has a different durable fitted set.");
            for (int i = 0; i < bindings.Count; i++)
                InventorySaleCommandAssembly.RequireSaved(baseline, TypedOwnerPlacementRecords.CaptureBinding(id, bindings[i], i));
        }

        static void CaptureRetiredEngineRows(CheckoutDurableBaseline baseline, string engineId,
            Dictionary<(string Table, string Key), TypedStateRecord> before,
            Dictionary<(string Table, string Key), TypedStateRecord> after)
        {
            foreach (string table in new[] { "owners", TypedOwnerPlacementRecords.EnginePlacementTable, TypedActiveTuneRecord.Table })
            {
                var row = baseline.Find(table, engineId) ?? throw Invalid("The retired engine is missing a durable " + table + " row.");
                before[(table, engineId)] = row;
            }
            var core = baseline.Find(TypedGarageRecords.EngineTable, engineId);
            if (core != null) before[(core.TableName, core.RecordKey)] = core;
            foreach (var row in baseline.Rows.Where(value => value.TableName == TypedFluidStateRecord.Table &&
                value.ReadText("owner_kind") == "engine" && value.ReadText("owner_id") == engineId))
                before[(row.TableName, row.RecordKey)] = row;
            RemoveOwnerBindings(engineId, baseline, before, after);
        }

        static void RemoveOwnerBindings(string ownerId, CheckoutDurableBaseline baseline,
            Dictionary<(string Table, string Key), TypedStateRecord> before,
            Dictionary<(string Table, string Key), TypedStateRecord> after, bool retainAfterKeys = false)
        {
            foreach (TypedStateRecord row in baseline.Rows.Where(row =>
                (row.TableName == TypedOwnerPlacementRecords.BindingTable || row.TableName == "installed_slots") &&
                row.ReadText("owner_id") == ownerId))
            {
                var key = (row.TableName, row.RecordKey);
                if (!after.ContainsKey(key)) before[key] = row;
                else if (retainAfterKeys) before[key] = row;
            }
        }

        static TypedStateRecord InstalledSlot(string ownerId, string slot, string partId)
        {
            if (ownerId == null || slot == null || partId == null) throw Invalid("Installed slot requires non-null owner, slot and part identities.");
            var owner = TypedStateField.Text("owner_id", ownerId);
            var name = TypedStateField.Text("slot", slot);
            return new TypedStateRecord("installed_slots", TypedStateEncoding.CompositeKey(owner, name), new[]
            {
                owner, name, TypedStateField.Text("part_id", partId)
            });
        }

        static TypedStateRecord Fluid(string kind, string id, CartApplyFluidSnapshot value)
            => TypedFluidStateRecord.FromFluidState(kind, id, new FluidState
            {
                oilLitres = value.OilLitres, coolantLitres = value.CoolantLitres,
                oilTemperatureC = value.OilTemperatureC, oilPressureBar = value.OilPressureBar,
                coolantPressureBar = value.CoolantPressureBar, oilCondition = value.OilCondition,
                oilConsumedLitres = value.OilConsumedLitres, oilLeakedLitres = value.OilLeakedLitres,
                coolantLostLitres = value.CoolantLostLitres, serviceElapsedSeconds = value.ServiceElapsedSeconds,
                oilBurnLps = value.OilBurnLps, oilLeakLps = value.OilLeakLps,
                coolantLeakLps = value.CoolantLeakLps, coolantVentLps = value.CoolantVentLps
            }).AsStateRecord();

        internal static Tune RestoreTune(CartApplyTuneSnapshot v)
        {
            var t = new Tune
            {
                camTimingDegrees=v.CamTimingDegrees, driverMassKg=v.DriverMassKg, payloadMassKg=v.PayloadMassKg,
                payloadPositionM=v.PayloadPositionM, payloadHeightM=v.PayloadHeightM, launchRpm=v.LaunchRpm,
                finalDrive=v.FinalDrive, tirePressurePsi=v.TirePressurePsi, shiftRpm=v.ShiftRpm,
                engineLevel=v.EngineLevel, tireLevel=v.TireLevel, weightLevel=v.WeightLevel, gearboxLevel=v.GearboxLevel,
                exhaustLevel=v.ExhaustLevel, inductionUpgrade=v.InductionUpgrade, blowOffValve=v.BlowOffValve,
                turboSize=v.TurboSize, boostSetting=v.BoostSetting, superchargerPulley=v.SuperchargerPulley,
                controlLevel=v.ControlLevel, twoStep=v.TwoStep, launchPreload=v.LaunchPreload, antiLag=v.AntiLag,
                limiter=v.Limiter, twoStepStyle=v.TwoStepStyle, limiterCut=v.LimiterCut, twoStepCut=v.TwoStepCut,
                revLimitRpm=v.RevLimitRpm, wheelDiameter=v.WheelDiameter, wheelWidth=v.WheelWidth, wheelMass=v.WheelMass,
                frontWheelDiameter=v.FrontWheelDiameter, rearWheelDiameter=v.RearWheelDiameter,
                frontWheelWidth=v.FrontWheelWidth, rearWheelWidth=v.RearWheelWidth,
                frontTirePressurePsi=v.FrontTirePressurePsi, rearTirePressurePsi=v.RearTirePressurePsi,
                coldStart=v.ColdStart, transmissionUpgrade=v.TransmissionUpgrade, flywheelMass=v.FlywheelMass,
                awdConfigured=v.AwdConfigured, frontLeftGrip=v.FrontLeftGrip, frontRightGrip=v.FrontRightGrip,
                rearLeftGrip=v.RearLeftGrip, rearRightGrip=v.RearRightGrip, partsResolved=v.PartsResolved,
                partLimiterAdjustable=v.PartLimiterAdjustable, partTwoStepAdjustable=v.PartTwoStepAdjustable,
                partShiftLight=v.PartShiftLight, partShiftLightAdjustable=v.PartShiftLightAdjustable,
                partTuningConfigured=v.PartTuningConfigured, partBoostAdjustable=v.PartBoostAdjustable,
                partPulleyAdjustable=v.PartPulleyAdjustable, partValveAdjustable=v.PartValveAdjustable,
                partFinalDriveAdjustable=v.PartFinalDriveAdjustable, partTurboSize=v.PartTurboSize,
                partFixedBoost=v.PartFixedBoost, partBoostMin=v.PartBoostMin, partBoostMax=v.PartBoostMax,
                partFixedPulley=v.PartFixedPulley, partPulleyMin=v.PartPulleyMin, partPulleyMax=v.PartPulleyMax,
                partFixedFinalDrive=v.PartFixedFinalDrive, partFinalDriveMin=v.PartFinalDriveMin,
                partFinalDriveMax=v.PartFinalDriveMax, partFixedValve=v.PartFixedValve, shiftLightRpm=v.ShiftLightRpm,
                partGearCapacity=v.PartGearCapacity, partPower=v.PartPower, partGrip=v.PartGrip,
                partMass=v.PartMass, partShift=v.PartShift, partCapacity=v.PartCapacity, partBoost=v.PartBoost
            };
            if (v.Awd != null) t.awd = new AwdSpec
            {
                mode=v.Awd.Mode, centerSpeedRatio=v.Awd.CenterSpeedRatio, torqueBiasRatio=v.Awd.TorqueBiasRatio,
                centerPreloadNm=v.Awd.CenterPreloadNm, frontBias=v.Awd.FrontBias, minimumFront=v.Awd.MinimumFront,
                maximumFront=v.Awd.MaximumFront, primaryFront=v.Awd.PrimaryFront, isolateFailedAxle=v.Awd.IsolateFailedAxle,
                maximumSecondary=v.Awd.MaximumSecondary, responseSeconds=v.Awd.ResponseSeconds,
                slipThreshold=v.Awd.SlipThreshold, preload=v.Awd.Preload, freeShaftInertiaKgM2=v.Awd.FreeShaftInertiaKgM2,
                freeShaftDragNm=v.Awd.FreeShaftDragNm, freeShaftViscousDrag=v.Awd.FreeShaftViscousDrag
            };
            return t;
        }

        static void Add(Dictionary<(string Table, string Key), TypedStateRecord> rows, TypedStateRecord row)
        {
            if (row == null) return;
            var key = (row.TableName, row.RecordKey);
            if (rows.TryGetValue(key, out TypedStateRecord prior) && !prior.CanonicalBytes().AsSpan().SequenceEqual(row.CanonicalBytes()))
                throw Invalid("Checkout produced conflicting typed owner values.");
            rows[key] = row;
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
