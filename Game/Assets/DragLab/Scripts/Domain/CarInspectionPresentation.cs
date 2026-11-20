using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    // A display-only, owner-thread snapshot. It intentionally contains no source build,
    // tune, catalog, definition, or mutable part references.
    public sealed class CarInspectionPresentation
    {
        public struct CurveSample { public double rpm, hp, torque; }
        public sealed class Component
        {
            public string slot, definitionId, name, quality, description;
            public PartCategory category;
            public bool wears;
            public double health, temperatureC;
            public PartStat[] ratings;
        }
        public sealed class CarFacts
        {
            public DriveType drive;
            public AwdMode awdMode;
            public double frontBias, maximumSecondary, responseSeconds;
            public bool primaryFront;
            public int cylinders;
            public double displacementLitres, redlineRpm;
            public double fuelPowerCapacityHp, ignitionPowerCapacityHp;
            public double oilCapacityLitres, coolantCapacityLitres, springSafeRpm, camDuration;
            public double idleControl, mixtureVariation, hesitationSeconds;
            public string frontDifferential, rearDifferential;
            public double tirePressurePsi, finalDrive, launchRpm, shiftRpm, payloadPositionM, payloadHeightM;
            public bool partShiftLight, hasTurbo, twoStep;
            public LimiterStyle limiter, launchLimiter;
            public double shiftLightRpm, limitRpm, twoStepRpm;
            public double oilLitres, coolantLitres, oilCondition;
            public bool drivable;
            internal double buildSafeRpm, buildSafeTorqueNm;
            internal string[] buildErrors;
        }

        public readonly List<CurveSample> curve = new List<CurveSample>();
        public readonly List<SetupWarning> warnings = new List<SetupWarning>();
        public readonly List<Component> components = new List<Component>();
        public readonly CarFacts car = new CarFacts();
        public int componentCount;
        public MassBreakdown mass;
        public double peakHp, hpRpm, peakTorque, torqueRpm, boostBar, wheelRadiusIn, wheelDiameterIn, wheelMassKg, vehicleMassKg, effectiveMassKg, wheelInertia, flywheelMassKg, flywheelInertia, clutchCapacityNm, shiftSeconds, brakeG, condition, turboSpoolSeconds;
        public double coolingTransferPercent, radiatorWattsPerC, tireRollingLifeKm, tireSlidingLifeMj, tireGripFactor, lowestTireHealth;
        public double safeOperatingRpm, engineTorqueHeadroomNm;
        public double[] wheelRadiiIn, wheelMassesKg, wheelInertias, wheelGripFactors, wheelRollingLifeKm, wheelSlidingLifeMj, gearRedlineMps, rpmAfterUpshift;
        public double elapsed, trapMps, maxSlip, maxClutchSlip, slippingSeconds;
        public bool completed, probeFailed, probeComplete;
        public TransmissionType transmission;
        public string induction, fueling, transmissionName;

        public static CarInspectionPresentation Capture(CarInspection inspection)
        {
            if (inspection == null) return null;
            var p = new CarInspectionPresentation {
                peakHp=inspection.peakHp, hpRpm=inspection.hpRpm, peakTorque=inspection.peakTorque, torqueRpm=inspection.torqueRpm,
                boostBar=inspection.boostBar, wheelRadiusIn=inspection.wheelRadiusIn, wheelDiameterIn=inspection.wheelDiameterIn,
                wheelMassKg=inspection.wheelMassKg, vehicleMassKg=inspection.vehicleMassKg, effectiveMassKg=inspection.effectiveMassKg,
                wheelInertia=inspection.wheelInertia, flywheelMassKg=inspection.flywheelMassKg, flywheelInertia=inspection.flywheelInertia,
                clutchCapacityNm=inspection.clutchCapacityNm, shiftSeconds=inspection.shiftSeconds, brakeG=inspection.brakeG, condition=inspection.condition,
                turboSpoolSeconds=inspection.turboSpoolSeconds, coolingTransferPercent=inspection.coolingTransferPercent, radiatorWattsPerC=inspection.radiatorWattsPerC,
                tireRollingLifeKm=inspection.tireRollingLifeKm, tireSlidingLifeMj=inspection.tireSlidingLifeMj, tireGripFactor=inspection.tireGripFactor,
                lowestTireHealth=inspection.lowestTireHealth, safeOperatingRpm=inspection.safeOperatingRpm, engineTorqueHeadroomNm=inspection.engineTorqueHeadroomNm,
                mass=Copy(inspection.mass), wheelRadiiIn=Copy(inspection.wheelRadiiIn), wheelMassesKg=Copy(inspection.wheelMassesKg),
                wheelInertias=Copy(inspection.wheelInertias), wheelGripFactors=Copy(inspection.wheelGripFactors), wheelRollingLifeKm=Copy(inspection.wheelRollingLifeKm),
                wheelSlidingLifeMj=Copy(inspection.wheelSlidingLifeMj), gearRedlineMps=Copy(inspection.gearRedlineMps), rpmAfterUpshift=Copy(inspection.rpmAfterUpshift),
                elapsed=inspection.elapsed, trapMps=inspection.trapMps, maxSlip=inspection.maxSlip, maxClutchSlip=inspection.maxClutchSlip,
                slippingSeconds=inspection.slippingSeconds, completed=inspection.completed, probeFailed=inspection.probeFailed, probeComplete=inspection.probeComplete,
                transmission=inspection.transmission, induction=inspection.induction, fueling=inspection.fueling, transmissionName=inspection.transmissionName
            };
            foreach(var point in inspection.curve) p.curve.Add(new CurveSample{rpm=point.rpm,hp=point.hp,torque=point.torque});
            foreach(var warning in inspection.warnings) p.warnings.Add(new SetupWarning(warning.title,warning.explanation,warning.suggestion,warning.critical));
            var source=inspection.source;
            if(source==null || source.build==null || source.build.spec==null) return p;
            var spec=source.build.spec; var tune=source.build.tune;
            p.car.drive=spec.drive; p.car.cylinders=spec.sound.cylinders; p.car.displacementLitres=spec.DisplacementLitres; p.car.redlineRpm=spec.redlineRpm;
            p.car.fuelPowerCapacityHp=spec.fuelPowerCapacityHp; p.car.ignitionPowerCapacityHp=spec.ignitionPowerCapacityHp;
            p.car.oilCapacityLitres=spec.fluids.oilCapacityLitres; p.car.coolantCapacityLitres=spec.fluids.coolantCapacityLitres;
            p.car.springSafeRpm=spec.valvetrain.springSafeRpm; p.car.camDuration=spec.valvetrain.durationAt050Degrees;
            p.car.idleControl=spec.engineBehavior.idleControl; p.car.mixtureVariation=spec.engineBehavior.mixtureVariation; p.car.hesitationSeconds=spec.engineBehavior.hesitationSeconds;
            p.car.frontDifferential=spec.frontDifferential.kind.ToString(); p.car.rearDifferential=spec.rearDifferential.kind.ToString();
            p.car.tirePressurePsi=tune.tirePressurePsi; p.car.finalDrive=tune.finalDrive; p.car.launchRpm=tune.launchRpm; p.car.shiftRpm=tune.shiftRpm;
            p.car.payloadPositionM=tune.payloadPositionM; p.car.payloadHeightM=tune.payloadHeightM; p.car.partShiftLight=tune.partShiftLight;
            p.car.shiftLightRpm=tune.partShiftLight?tune.ShiftLightRpm(spec):0; p.car.drivable=source.build.Drivable;
            p.car.buildSafeRpm = source.build.safeRpm;
            p.car.buildSafeTorqueNm = source.build.safeTorqueNm;
            p.car.buildErrors = source.build.errors.ToArray();
            p.car.hasTurbo=new InductionProfile(spec,tune).turboCount>0;
            var control=new EngineBehaviorProfile(spec,tune);
            p.car.limiter=control.limiter;p.car.limitRpm=control.limitRpm;p.car.twoStep=control.twoStep;
            p.car.launchLimiter=control.launchLimiter;p.car.twoStepRpm=control.launchRpm;
            var awd=AxleDriveDynamics.Configuration(spec,tune); p.car.awdMode=awd.mode; p.car.frontBias=awd.frontBias;
            p.car.maximumSecondary=awd.maximumSecondary; p.car.responseSeconds=awd.responseSeconds; p.car.primaryFront=awd.primaryFront;
            var fluid=source.startingFluids??FluidState.Full(spec.fluids); p.car.oilLitres=fluid.oilLitres; p.car.coolantLitres=fluid.coolantLitres; p.car.oilCondition=fluid.oilCondition;
            p.componentCount=source.components?.Count??0;
            foreach(var part in source.components ?? new List<PartInstance>()) {
                var definition=Array.Find(spec.fittedParts, d=>d.id==part.definitionId); if(definition==null) continue;
                p.components.Add(new Component{slot=part.slot,definitionId=definition.id,name=definition.name,quality=definition.quality,description=definition.description,
                    category=definition.category,wears=PartSemantics.Wears(definition.category),health=part.condition.health,temperatureC=part.condition.temperatureC,
                    ratings=PartSemantics.Stats(definition).ToArray()});
            }
            return p;
        }
        static double[] Copy(double[] values)=>values==null?Array.Empty<double>():(double[])values.Clone();
        static MassBreakdown Copy(MassBreakdown value)
        {
            if(value==null)return new MassBreakdown();
            return new MassBreakdown{chassisKg=value.chassisKg,installedComponentKg=value.installedComponentKg,clutchFluidDeltaKg=value.clutchFluidDeltaKg,
                dryInstalledKg=value.dryInstalledKg,driverKg=value.driverKg,payloadKg=value.payloadKg,fuelKg=value.fuelKg,frontNormalLoadN=value.frontNormalLoadN,
                rearNormalLoadN=value.rearNormalLoadN,engineInertiaKgM2=value.engineInertiaKgM2,wheelInertiaKgM2=value.wheelInertiaKgM2,
                centerOfGravityFromFrontM=value.centerOfGravityFromFrontM,centerOfGravityHeightM=value.centerOfGravityHeightM,frontWeightFraction=value.frontWeightFraction};
        }
    }

    internal readonly struct CarVisualSetup
    {
        internal readonly DriveType Drive;
        internal readonly float NominalWheelRadiusM;
        internal readonly double FrontDiameterMultiplier, RearDiameterMultiplier;
        internal readonly bool ShowWheels, ShowBrakes, ShowBody;

        CarVisualSetup(VehicleSpec spec, Tune tune)
        {
            Drive = spec.drive;
            NominalWheelRadiusM = spec.wheelRadiusM;
            FrontDiameterMultiplier = tune.AxleDiameter(true);
            RearDiameterMultiplier = tune.AxleDiameter(false);
            ShowWheels = !tune.partsResolved || Has(spec, PartCategory.Wheels) && Has(spec, PartCategory.Tires);
            ShowBrakes = !tune.partsResolved || Has(spec, PartCategory.Brakes);
            ShowBody = !tune.partsResolved || Has(spec, PartCategory.Body);
        }
        internal static CarVisualSetup Capture(VehicleSpec spec, Tune tune) => new CarVisualSetup(spec, tune);
        static bool Has(VehicleSpec spec, PartCategory category)=>spec.fittedParts!=null&&Array.Exists(spec.fittedParts,p=>p.category==category);
    }
}
