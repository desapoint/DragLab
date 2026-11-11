#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

// Frozen Editor oracle from 86dd41f. Preserve original rule bodies independently.
// Frozen NativeStatCatalog.cs
namespace DragLab.Runtime.LegacyInspectionStats
{
    internal sealed class NativeStatsSnapshot
    {
        internal CarInspection Inspection { get; }
        internal CarInspection DrivingInspection { get; set; }
        internal CarInspection Driving => DrivingInspection ?? Inspection;
        internal bool DrivingPending;
        internal string DrivingError;
        internal VehicleSpec Spec => Inspection.source.build.spec;
        internal EngineBehaviorProfile Engine { get; }
        internal Tune Tune => Inspection.source.build.tune;
        internal InductionProfile Induction { get; }
        internal TransmissionSpec Transmission { get; }
        internal AwdSpec Awd { get; }
        readonly Dictionary<string,PartInstance> parts;
        readonly Dictionary<PartCategory,PartDefinition> definitions;
        internal NativeStatsSnapshot(CarInspection inspection)
        {
            Inspection=inspection; Engine=new EngineBehaviorProfile(Spec,Tune);
            Induction=new InductionProfile(Spec,Tune);Transmission=TransmissionDynamics.Configuration(Spec,Tune);Awd=AxleDriveDynamics.Configuration(Spec,Tune);
            parts=inspection.source.components.ToDictionary(p=>p.slot);definitions=(Spec.fittedParts??new PartDefinition[0]).ToDictionary(p=>p.category);
        }
        internal PartInstance Part(PartCategory slot)=>parts.TryGetValue(slot.ToString(),out var p)?p:null;
        internal PartDefinition Definition(PartCategory slot)=>Part(slot)!=null&&definitions.TryGetValue(slot,out var p)?p:null;
        internal bool Has(PartCategory slot)=>Part(slot)!=null;
    }

    internal sealed class NativeStatDefinition
    {
        internal string Id, Label, Help, Unit, Format;
        internal double Minimum, Maximum;
        internal int BenefitDirection;
        internal Func<NativeStatsSnapshot,double?> Number;
        internal Func<NativeStatsSnapshot,string> Text;
        internal Func<NativeStatsSnapshot,string> Detail;
        internal string Explanation(NativeStatsSnapshot snapshot)=>Detail==null?Help:Detail(snapshot);
        internal string InfoExplanation(NativeStatsSnapshot current,NativeStatsSnapshot proposed=null)
        {
            if(Number!=null)return NativeStatHelp.Explain(this,current,proposed);
            if(proposed==null)return Explanation(current);
            if(!Id.StartsWith("warning:",StringComparison.Ordinal))return Help;
            return string.Join("\n\n",new[] {Explanation(current),Explanation(proposed)}.Where(text=>!string.IsNullOrWhiteSpace(text)).Distinct());
        }
        internal bool Differs(NativeStatsSnapshot current,NativeStatsSnapshot proposed)
        {
            if(proposed==null)return false;
            if(Text!=null)return !string.Equals(Text(current),Text(proposed),StringComparison.Ordinal);
            var a=Number(current);var b=Number(proposed);
            return a.HasValue!=b.HasValue||a.HasValue&&Math.Abs(a.Value-b.Value)>=.00001;
        }
        internal double Convert(double value,UnitPreferences units)=>Unit=="Nm"?DisplayUnits.Torque(value,units.torque):Unit=="bar"?DisplayUnits.Pressure(value,units.pressure):Unit=="m/s"?DisplayUnits.Speed(value,units.speed):value;
        internal string UnitLabel(UnitPreferences units)=>Unit=="Nm"?DisplayUnits.TorqueLabel(units.torque):Unit=="bar"?DisplayUnits.PressureLabel(units.pressure):Unit=="m/s"?DisplayUnits.SpeedLabel(units.speed):Unit;
        internal string Value(NativeStatsSnapshot snapshot,UnitPreferences units)
        {
            if(Text!=null)return Text(snapshot);
            var number=Number(snapshot);return number.HasValue?Convert(number.Value,units).ToString(Format)+(string.IsNullOrEmpty(Unit)?"":" "+UnitLabel(units)):"—";
        }
    }
    internal sealed class NativeStatGroup
    {
        internal string Id { get; }
        internal string Title { get; }
        internal IReadOnlyList<NativeStatDefinition> Definitions { get; }
        internal IReadOnlyList<NativeStatGroup> Children { get; set; }=Array.AsReadOnly(new NativeStatGroup[0]);
        internal bool InitiallyCollapsed { get; set; }
        internal NativeStatGroup(string id,string title,params NativeStatDefinition[] definitions)
        { Id=id;Title=title;Definitions=Array.AsReadOnly(definitions); }
    }
    internal static partial class NativeStatCatalog
    {
        static NativeStatDefinition N(string id,string label,Func<NativeStatsSnapshot,double?> get,string unit,string format,double min,double max,string help,int benefit=0)
            =>new NativeStatDefinition {Id=id,Label=label,Number=get,Unit=unit,Format=format,Minimum=min,Maximum=max,Help=help,BenefitDirection=benefit};
        static NativeStatDefinition T(string id,string label,Func<NativeStatsSnapshot,string> get,string help)
            =>new NativeStatDefinition {Id=id,Label=label,Text=get,Help=help};
        internal static readonly NativeStatGroup Engine=new NativeStatGroup("Engine","Engine",
            N("peakHp","Peak power",s=>s.Inspection.peakHp,"HP","F0",0,500,"Estimated full-load engine power with applied parts, tune, wear and supply limits; settled boost, not a measured race or transient response.",1),
            N("hpRpm","Power peak",s=>s.Inspection.peakHp>0?(double?)s.Inspection.hpRpm:null,"RPM","F0",0,10000,"RPM at maximum estimated power. A higher peak RPM changes where the engine works best; it is not automatically an improvement."),
            N("peakTorque","Peak torque",s=>s.Inspection.peakTorque,"Nm","F0",0,1000,"Estimated engine torque before gearing and driveline losses, including applied condition. More torque can require stronger components and better traction.",1),
            N("torqueRpm","Torque peak",s=>s.Inspection.peakTorque>0?(double?)s.Inspection.torqueRpm:null,"RPM","F0",0,10000,"RPM at maximum estimated engine torque. Compare the full curve to understand low- and high-RPM delivery."),
            N("cylinders","Cylinders",s=>s.Spec.sound.cylinders,"","F0",1,16,"Installed engine cylinder count; individual cylinder/component faults do not change its physical cylinder count."),
            T("engineLayout","Layout",s=>s.Spec.sound.layout==EngineLayout.Crossplane?"Cross-plane V":s.Spec.sound.layout.ToString(),"Installed engine layout. Cross-plane V engines have different firing-pulse behavior from inline engines."),
            N("displacement","Displacement",s=>s.Spec.DisplacementLitres,"L","F2",0,12,"Total installed engine swept volume. More displacement is a tradeoff involving torque, fuel use and mass."),
            T("fueling","Fueling",s=>s.Engine.data.fueling==FuelSystem.Diesel?"Diesel common rail":s.Engine.data.fueling==FuelSystem.Carburetor?"Carburetor":"Fuel injection","Effective installed fuel system, including an installed injection conversion. This describes hardware, not the player's fuel-consumption difficulty."),
            N("idleRpm","Idle target",s=>s.Spec.idleRpm,"RPM","F0",0,2000,"Authored warm idle target; cold starts, faults and cam behavior can make actual RPM vary."),
            N("redlineRpm","Redline",s=>s.Spec.redlineRpm,"RPM","F0",0,10000,"Installed engine's nominal redline. The limiter may act at a different saved target. This is not a guarantee against damage or mechanical overrev."),
            N("safeOperatingRpm","Safe operating RPM",s=>s.Inspection.safeOperatingRpm,"RPM","F0",0,15000,"Lowest safe speed from the fitted engine internals and valvetrain, including current spring condition and cam demand. The electronic cut target is separate; a higher setting does not strengthen weak parts.",1),
            T("rpmLimitPart","RPM limited by",s=>s.Inspection.rpmLimitPart,"The weakest fitted speed-related component; improving a different part may leave the complete engine limit unchanged."),
            N("engineTorqueHeadroom","Internal torque headroom",s=>s.Inspection.engineTorqueHeadroomNm,"Nm","F0",0,2000,"Lowest comparable engine-internal torque strength with captured condition. Clutch/gearbox/axle ratings belong to their own torque paths.",1),
            T("torqueLimitPart","Torque limited by",s=>s.Inspection.torqueLimitPart,"Weakest fitted engine-internal torque rating, not a sum of strengths."),
            T("limiterStyle","Rev limiter",s=>s.Engine.limiter==LimiterStyle.None?"None":s.Engine.limiter==LimiterStyle.Soft?"Soft cut":"Hard cut","Effective installed limiter behavior. Hard cut cycles combustion; soft cut progressively reduces torque. None leaves combustion without an RPM cut."),
            N("limiterRpm","Limiter target",s=>s.Engine.limiter==LimiterStyle.None?(double?)null:s.Engine.limitRpm,"RPM","F0",0,10000,"Effective saved limiter target after installed hardware permissions. A combustion limiter cannot prevent a bad downshift forcing engine RPM upward."),
            T("limiterCut","Cut method",s=>s.Engine.limiter==LimiterStyle.None?"—":s.Engine.cut==CutMethod.Ignition?"Ignition cut":"Fuel cut","Fuel cut stops injector delivery; ignition cut stops ignition while fuel may continue. The modeled carburetor uses ignition cut. No limiter has no active cut method."),
            N("bore","Bore",s=>s.Spec.engineBoreMm>0?(double?)s.Spec.engineBoreMm:null,"mm","F1",0,160,"Authored cylinder bore used for fitment. A dash means it is not specified; no value is inferred."),
            N("valvesPerCylinder","Valves / cylinder",s=>s.Spec.valvesPerCylinder>0?(double?)s.Spec.valvesPerCylinder:null,"","F0",0,8,"Authored valves per cylinder. A dash means the value is not specified; installed failures do not change the physical design count."),
            N("camLift","Cam lift",s=>s.Spec.valvetrain.liftMm,"mm","F1",0,30,"Installed cam valve lift. More lift can increase airflow demand, spring load and wear; it is not universally better."),
            N("camDuration","Cam duration @ 0.050 in",s=>s.Spec.valvetrain.durationAt050Degrees,"°","F0",80,360,"Crank degrees of valve opening measured at 0.050-inch lift. Longer duration shifts the useful RPM band and changes idle/fuel behavior."),
            N("camOverlap","Valve overlap",s=>s.Spec.valvetrain.overlapDegrees,"°","F0",0,180,"Crank degrees with intake and exhaust valves open together. Overlap affects idle, mixture behavior and the torque curve."),
            N("camSeparation","Lobe separation",s=>s.Spec.valvetrain.lobeSeparationDegrees,"°","F0",60,140,"Angle between cam lobe centers. This is a profile choice with tradeoffs, rather than a higher-is-better rating."),
            N("compression","Compression ratio",s=>s.Spec.combustion.compressionRatio,":1","F2",5,25,"Piston crown volume changes effective compression. Higher compression can improve efficiency but increases petrol knock risk under load/boost."),
            T("crown","Piston crown",s=>s.Spec.combustion.crown.ToString(),"Dish volume lowers compression; dome volume raises it. Diesel bowls support compression ignition."),
            N("valveClearance","Estimated valve clearance",s=>s.Spec.combustion.valveClearanceMm,"mm","F2",-1,5,"Estimated clearance from fitted lift, piston relief depth and cam timing. Low clearance can cause interference contact."),
            N("springTravel","Spring travel",s=>s.Spec.valvetrain.springMaxLiftMm,"mm","F1",5,20,"Maximum fitted spring travel. Greater cam lift causes coil bind; RPM control rating is a separate limit."),
            N("camTiming","Cam timing",s=>s.Spec.valvetrain.camTimingDegrees,"°","F1",-6,6,"Advance (+) favors low-RPM filling; retard (-) shifts filling upward. Offsets reduce estimated valve clearance. Match cam lift, spring travel and piston reliefs; fixed timing hardware remains fixed.")
        );
    }
}

// Frozen NativeStatCatalog.Groups.cs
namespace DragLab.Runtime.LegacyInspectionStats
{
    internal static partial class NativeStatCatalog
    {
        static NativeStatGroup Group(string id,string title,params NativeStatDefinition[] rows)
            =>new NativeStatGroup(id,title,rows) {InitiallyCollapsed=true};
        static string Nice(object value)=>CultureInfo.CurrentCulture.TextInfo.ToTitleCase(PartSemantics.Friendly(value.ToString()));
        static string State(bool value)=>value?"On":"Off";
        static bool Friction(NativeStatsSnapshot s)=>s.Transmission.type==TransmissionType.Manual||s.Transmission.type==TransmissionType.DCT;
        static bool Converter(NativeStatsSnapshot s)=>!Friction(s);
        static string Differential(NativeStatsSnapshot s,bool front)
        {
            if(front&&s.Spec.drive==DriveType.RWD||!front&&s.Spec.drive==DriveType.FWD)return "—";
            var slot=front?PartCategory.FrontDifferential:PartCategory.RearDifferential;
            if(!s.Has(slot)&&!(s.Spec.drive!=DriveType.AWD&&s.Has(PartCategory.Differential)))return "Missing";
            return Nice((front?s.Spec.frontDifferential:s.Spec.rearDifferential).kind);
        }
        static string WheelDescription(NativeStatsSnapshot s){var parts=s.Spec.cornerWheelDefinitions;return parts!=null&&parts.Length==4?(parts.Select(p=>p.id).Distinct().Count()>1?"Mixed wheels":parts[0].name):s.Definition(PartCategory.Wheels)?.name??"Missing";}
        static string TireDescription(NativeStatsSnapshot s){var parts=s.Spec.cornerTireDefinitions;return parts!=null&&parts.Length==4?(parts.Select(p=>p.id).Distinct().Count()>1?"Mixed tires":parts[0].name):s.Definition(PartCategory.Tires)?.name??"Missing";}
        static readonly NativeStatGroup InductionGroup=Group("Induction","Induction / exhaust",
            T("inductionType","Induction",s=>Nice(s.Induction.type),"Effective installed induction topology. Twincharging combines turbo and supercharger operation; removing the kit returns naturally aspirated operation."),
            N("turboCount","Turbochargers",s=>s.Induction.turboCount,"","F0",0,2,"Number of installed turbo units, not the number of exhaust outlets."),
            N("superchargerCount","Superchargers",s=>s.Induction.superchargerCount,"","F0",0,2,"Number of installed mechanically driven compressor units."),
            N("boostBar","Settled boost",s=>s.Inspection.boostBar,"bar","F2",0,3,"Maximum modeled full-load gauge boost on the settled dyno. Launch preload, transient lag and cut events can produce different live boost."),
            N("turboSize","Turbo size / unit",s=>s.Induction.turboCount>0?(double?)s.Induction.size:null,"× reference","F2",.5,2,"Relative hardware size per turbo. Larger units can support airflow but take longer to spool; it is not a physical diameter."),
            N("turboSpool","Turbo response constant",s=>s.Induction.turboCount>0?(double?)s.Inspection.turboSpoolSeconds:null,"s","F2",0,4,"Modeled rotor response constant including hardware size and twin-turbo factor. Actual boost arrival also depends on RPM, throttle, exhaust energy and load.",-1),
            N("pulleyRatio","Blower drive ratio",s=>s.Induction.superchargerCount>0?(double?)s.Induction.pulley:null,"× reference","F2",.5,2,"Effective supercharger pulley ratio after installed tuning permissions. More boost also consumes engine power."),
            T("blowOffValve","Pressure release valve",s=>s.Induction.turboCount>0?Nice(s.Induction.valve):"—","Effective turbo release-valve configuration. Recirculation retains more rotor energy; atmospheric release changes the sound and pressure decay."),
            N("intercooler","Intercooler effectiveness",s=>s.Induction.turboCount+s.Induction.superchargerCount>0?(double?)(s.Spec.induction.intercoolerEffectiveness*100):null,"%","F0",0,100,"Fraction of modeled charge heat removed by the induction system; this is separate from engine cooling.",1),
            N("turboFlow","Turbo flow / unit",s=>s.Induction.turboCount>0?(double?)s.Spec.induction.turboUnitFlowKgS:null,"kg/s","F3",0,2,"Authored per-unit compressor airflow before the modeled hardware-size envelope."),
            N("turboEfficiency","Turbo compressor efficiency",s=>s.Induction.turboCount>0?(double?)(s.Spec.induction.turboEfficiency*100):null,"%","F0",0,100,"Authored compressor efficiency influencing charge heat and parasitic loss.",1),
            N("blowerFlow","Blower flow / unit",s=>s.Induction.superchargerCount>0?(double?)s.Spec.induction.superchargerUnitFlowKgS:null,"kg/s","F3",0,2,"Authored airflow per installed supercharger before pulley scaling."),
            N("blowerEfficiency","Blower compressor efficiency",s=>s.Induction.superchargerCount>0?(double?)(s.Spec.induction.superchargerEfficiency*100):null,"%","F0",0,100,"Authored mechanically driven compressor efficiency.",1),
            N("boostLimit","Hardware boost ceiling",s=>s.Induction.turboCount+s.Induction.superchargerCount>0?(double?)s.Spec.induction.maxBoostBar:null,"bar","F2",0,3,"Installed induction pressure ceiling; the applied tune and current operating state may produce less."),
            T("exhaustPath","Exhaust path",s=>!s.Has(PartCategory.Exhaust)?"Removed / open":s.Spec.sound.exhaustSystem.parts.Length==0?"Open":string.Join(" / ",s.Spec.sound.exhaustSystem.parts.Select(p=>Nice(p.kind)).Distinct()),"Installed acoustic path. Expand Exhaust sections for continuous silencer, catalyst and resonator settings; these are not boolean presence controls.")
        );
        static readonly NativeStatGroup TransmissionGroup=Group("Transmission","Transmission / drivetrain",
            T("transmission","Gearbox",s=>s.Inspection.transmissionName,"Effective installed gearbox including H-pattern versus sequential manual selection. Driver shifting assists do not change this hardware."),
            T("driveType","Driven axles",s=>s.Spec.drive.ToString(),"FWD drives the front axle, RWD the rear, and AWD follows its installed center/coupling topology."),
            T("downshiftProtection","Downshift protection",s=>State(s.Transmission.ProtectsDownshift),"Hardware protection against unsafe downshifts. A manual without an interlock permits a mechanical overrev even with an electronic limiter."),
            N("finalDrive","Final drive",s=>s.Tune.finalDrive,":1","F2",2,6,"Applied final-drive ratio. A higher number increases wheel leverage but reduces speed per engine revolution."),
            N("shiftSeconds","Shift handover",s=>s.Transmission.type!=TransmissionType.CVT?(double?)s.Inspection.shiftSeconds:null,"s","F3",0,1,"Calculated handover duration for this gearbox and tune, including sequential selector speed. A CVT changes ratio continuously.",-1),
            N("shiftRetention","Handover torque retention",s=>s.Transmission.type==TransmissionType.DCT||s.Transmission.type==TransmissionType.Automatic?(double?)(TransmissionDynamics.Retention(s.Transmission)*100):null,"%","F0",0,100,"Authored retention during DCT/automatic handover before capacity, slip and other live losses; not guaranteed tire torque."),
            T("clutchType","Clutch",s=>Friction(s)&&s.Definition(PartCategory.Clutch)!=null?Nice(s.Definition(PartCategory.Clutch).clutchEnvironment)+" / "+Nice(s.Definition(PartCategory.Clutch).clutchMaterial)+" / "+Nice(s.Definition(PartCategory.Clutch).clutchActuation):Friction(s)?"Missing":"Torque converter","Friction clutch construction applies to manual/DCT hardware. Automatic/CVT hydraulic coupling follows converter behavior instead."),
            N("clutchCapacity","Effective clutch capacity",s=>Friction(s)&&s.Has(PartCategory.Clutch)?(double?)s.Inspection.clutchCapacityNm:null,"Nm","F0",0,2000,"Installed friction-clutch capacity with captured condition/temperature. Slipping limits transmitted torque and converts lost work to heat.",1),
            N("converterStall","Converter stall rating",s=>Converter(s)?(double?)s.Transmission.converterStallRpm:null,"RPM","F0",0,7000,"Authored converter stall calibration; actual live stall is also limited by the effective engine limiter and load."),
            N("converterMultiply","Converter multiplication",s=>Converter(s)?(double?)s.Transmission.converterMultiplication:null,"×","F2",1,3,"Low-speed converter torque multiplication, which decreases as turbine speed approaches pump speed."),
            N("converterLock","Converter lock speed",s=>Converter(s)?(double?)s.Transmission.converterLockSpeedMps:null,"m/s","F1",0,50,"Authored lock-up speed; throttle, handover and hysteresis also govern live lock-up."),
            N("cvtMinimum","CVT tallest ratio",s=>s.Transmission.type==TransmissionType.CVT?(double?)s.Transmission.cvtMinRatio:null,":1","F2",.3,6,"Lowest CVT ratio gives the greatest theoretical speed per engine revolution."),
            N("cvtMaximum","CVT shortest ratio",s=>s.Transmission.type==TransmissionType.CVT?(double?)s.Transmission.cvtMaxRatio:null,":1","F2",.3,6,"Highest CVT ratio gives launch leverage. It does not represent a numbered gear."),
            N("cvtTarget","CVT target",s=>s.Transmission.type==TransmissionType.CVT?(double?)Math.Min(s.Tune.shiftRpm,s.Transmission.cvtTargetRpm):null,"RPM","F0",0,10000,"Effective CVT working target bounded by the saved shift target; road speed and ratio range still constrain actual RPM."),
            T("frontDifferential","Front differential",s=>Differential(s,true),"Open follows the weaker side's resistance; limited-slip adds bounded bias/preload; welded/spool locks the two wheel paths. Detailed ratings are in Components."),
            T("rearDifferential","Rear differential",s=>Differential(s,false),"Open, limited-slip, welded and spool hardware allocate wheel torque differently. This describes installed hardware, not a generic grip bonus."),
            T("awdMode","AWD coupling",s=>s.Spec.drive==DriveType.AWD?Nice(s.Awd.mode):"—","Effective fixed/open/locked/on-demand/active/limited-slip center configuration, including applied hardware permissions."),
            N("awdFrontBias","AWD front target",s=>s.Spec.drive==DriveType.AWD?(double?)(s.Awd.frontBias*100):null,"%","F0",0,100,"Configured front share. On-demand and active systems vary live allocation; an open center cannot force this share through a disconnected low-resistance branch."),
            N("centerSpeedRatio","Locked center speed ratio",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.LockedCenter?(double?)s.Awd.LockedRatio:null,":1","F3",.5,2,"Front wheel speed / rear wheel speed, separate from torque bias. Match rear radius / front radius to avoid straight-line scrub."),
            T("awdPrimary","On-demand primary axle",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.OnDemand?s.Awd.primaryFront?"Front":"Rear":"—","On-demand drive starts at the primary axle; secondary capacity and response determine engagement."),
            N("awdMinimumFront","Minimum front share",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.ActiveBias?(double?)(s.Awd.minimumFront*100):null,"%","F0",0,100,"Lower front-allocation bound for active-bias AWD."),
            N("awdMaximumFront","Maximum front share",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.ActiveBias?(double?)(s.Awd.maximumFront*100):null,"%","F0",0,100,"Upper front-allocation bound for active-bias AWD."),
            N("awdSecondary","Secondary-axle ceiling",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.OnDemand?(double?)(s.Awd.maximumSecondary*100):null,"%","F0",0,100,"Maximum available secondary-axle torque share in on-demand operation."),
            N("awdResponse","AWD response constant",s=>s.Spec.drive==DriveType.AWD?(double?)s.Awd.responseSeconds:null,"s","F2",0,5,"Configured coupling response constant; only responsive coupling topologies use it dynamically."),
            N("awdSlipThreshold","AWD slip trigger",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.OnDemand?(double?)(s.Awd.slipThreshold*100):null,"%","F1",0,50,"Primary axle slip threshold for on-demand engagement."),
            N("awdPreload","On-demand preload",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.OnDemand?(double?)(s.Awd.preload*100):null,"%","F0",0,100,"Configured baseline engagement before the slip trigger."),
            N("centerBias","Center torque bias",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.LimitedSlipCenter?(double?)s.Awd.torqueBiasRatio:null,":1","F2",1,10,"Limited-slip center's bounded torque-bias ratio. It cannot supply unlimited torque to a healthy axle if the other path has no resistance."),
            N("centerPreload","Center preload",s=>s.Spec.drive==DriveType.AWD&&s.Awd.mode==AwdMode.LimitedSlipCenter?(double?)s.Awd.centerPreloadNm:null,"Nm","F0",0,1000,"Limited-slip center coupling torque available at low branch resistance."),
            T("awdIsolation","Failed-axle isolation",s=>s.Spec.drive==DriveType.AWD?State(s.Awd.isolateFailedAxle):"—","Whether installed coupling hardware can isolate a failed branch. Open-center resistance and surviving-axle availability still determine drive."),
            N("brakeG","Effective brake rating",s=>s.Inspection.brakeG,"g","F2",0,2,"Captured stopping capacity before tire-grip limits. Brake failures do not automatically disable the engine.",1)
        );
        static readonly NativeStatGroup TiresGroup=Group("Tires","Tires / wheels",
            T("tireCompound","Tire compound",s=>TireDescription(s),"Four independently fitted tire specifications. Each corner has its own wear, temperature, distance and accumulated sliding work."),
            N("wheelRadius","Driven rolling radius",s=>s.Has(PartCategory.Tires)&&s.Has(PartCategory.Wheels)?(double?)s.Inspection.wheelRadiusIn:null,"in","F2",8,24,"External tire radius, including sidewall. This is not the rim diameter. A taller tire changes gearing and rotating load."),
            N("wheelDiameter","Driven outer diameter",s=>s.Has(PartCategory.Tires)&&s.Has(PartCategory.Wheels)?(double?)s.Inspection.wheelDiameterIn:null,"in","F2",16,48,"Twice the external radius, not a wheel-rim size."),
            N("wheelWidth","Legacy all-wheel width",s=>s.Has(PartCategory.Tires)?(double?)s.Tune.WheelWidth:null,"× reference","F2",.5,2,"Applied width relative to this model's reference. The current model has no authored absolute section width, so millimeters are not invented."),
            N("tirePressure","Legacy all-wheel pressure",s=>s.Has(PartCategory.Tires)?(double?)(s.Tune.tirePressurePsi/DisplayUnits.PsiPerBar):null,"bar","F2",0,60/DisplayUnits.PsiPerBar,"Applied tire pressure in the selected pressure unit. Grip/life depend on pressure; higher is not always better."),
            N("wheelMass","Average assembly mass / wheel",s=>s.Has(PartCategory.Wheels)&&s.Has(PartCategory.Tires)?(double?)s.Inspection.wheelMassKg:null,"kg","F2",0,60,"Mass of one modeled wheel plus tire after geometry/material scaling. Four assemblies contribute to vehicle weight.",-1),
            N("wheelInertia","All-wheel inertia",s=>s.Inspection.wheelInertia,"kg m²","F2",0,30,"Total resistance to changing wheel rotation. Inertia affects acceleration and synchronization but is not an additional gravitational mass."),
            N("tireGrip","Lowest captured compound grip",s=>s.Has(PartCategory.Tires)?(double?)s.Inspection.tireGripFactor:null,"×","F2",0,4,"Installed compound friction factor after captured tire condition/temperature; live grip also depends on contact, load, pressure and width.",1),
            N("tireHealth","Lowest tire condition",s=>s.Has(PartCategory.Tires)?(double?)(s.Inspection.lowestTireHealth*100):null,"%","F0",0,100,"Worst individual tire condition, not average life. Expand Components → Tires for each corner's condition, heat and sliding work.",1),
            N("rollingLife","Lowest reference rolling life",s=>s.Has(PartCategory.Tires)?(double?)s.Inspection.tireRollingLifeKm:null,"km","F0",0,300,"Game-calibrated life at reference load, not road-car mileage or remaining distance. Pressure, load and driving behavior alter wear.",1),
            N("slidingLife","Lowest sliding-work budget",s=>s.Has(PartCategory.Tires)?(double?)s.Inspection.tireSlidingLifeMj:null,"MJ","F1",0,100,"Authored friction-work life per tire. A grippier compound does not necessarily have a larger life budget.",1)
        );
        static NativeStatGroup AxleWheels(bool front)
        {
            int i=front?0:2;string id="axle:"+(front?"Front":"Rear");
            return Group(front?"FrontWheels":"RearWheels",front?"Front wheels":"Rear wheels",
                N(id+":wheelRadius","Tire outer radius",s=>s.Has(PartCategory.Tires)&&s.Has(PartCategory.Wheels)?(double?)s.Inspection.wheelRadiiIn[i]:null,"in","F2",8,24,"Outer radius including rubber on this axle. Taller driven tires change gearing."),
                N(id+":wheelWidth","Width",s=>s.Has(PartCategory.Tires)?(double?)s.Tune.AxleWidth(front):null,"× reference","F2",.45,1.6,"Width on this axle relative to the authored reference; no absolute millimeters are invented."),
                N(id+":tirePressure","Pressure",s=>s.Has(PartCategory.Tires)?(double?)(s.Tune.AxlePressure(front)/DisplayUnits.PsiPerBar):null,"bar","F2",18/DisplayUnits.PsiPerBar,42/DisplayUnits.PsiPerBar,"Actual axle pressure, in the selected unit."),
                N(id+":wheelMass","Assembly mass / wheel",s=>s.Has(PartCategory.Wheels)?(double?)s.Inspection.wheelMassesKg[i]:null,"kg","F2",0,60,"Actual rotating assembly mass on this axle.",-1),
                N(id+":wheelInertia","Axle rotating inertia",s=>s.Inspection.wheelInertias[i]+s.Inspection.wheelInertias[i+1],"kg m²","F3",0,20,"Actual resistance to spinning both wheels on this axle."),
                N(id+":tireGrip","Lowest contact grip",s=>s.Has(PartCategory.Tires)?(double?)Math.Min(s.Inspection.wheelGripFactors[i],s.Inspection.wheelGripFactors[i+1]):null,"×","F2",0,4,"This axle's lower corner friction factor including compound, condition, pressure, width and captured temperature; surface and load still affect live grip.",1));
        }
        static readonly NativeStatGroup WeightGroup=Group("Weight","Weight / balance",
            N("vehicleMass","Translating mass",s=>s.Inspection.vehicleMassKg,"kg","F1",0,3500,"Current physical vehicle mass including driver, payload, actual fuel/fluids and installed hardware. Used for load and grip.",-1),
            N("effectiveMass","Acceleration-equivalent mass",s=>s.Inspection.effectiveMassKg,"kg","F1",0,4000,"Translating mass plus the equivalent wheel rotational load; this is not a scale weight.",-1),
            N("chassisMass","Chassis / body mass",s=>s.Inspection.mass.chassisKg,"kg","F1",0,2000,"Resolved structural body mass with its applied reduction. Removing optional trim is different from removing the required chassis.",-1),
            N("installedMass","Installed component mass",s=>s.Inspection.mass.installedComponentKg,"kg","F1",0,2500,"Mass breakdown's installed hardware/retained liquid contribution. Do not add fluid quantities again to the translating mass."),
            N("dryInstalledMass","Mass excluding tank / occupants",s=>s.Inspection.mass.dryInstalledKg,"kg","F1",0,3500,"Model mass excluding fuel, driver and payload. Current engine/coolant/clutch liquids are already accounted for; this is not fully dry shipping mass."),
            N("driverMass","Driver mass",s=>s.Inspection.mass.driverKg,"kg","F0",0,200,"Applied driver mass. This moves the center of gravity as well as adding weight."),
            N("payloadMass","Payload mass",s=>s.Inspection.mass.payloadKg,"kg","F0",0,1000,"Applied additional payload; its position affects axle loading."),
            N("fuelMass","Fuel mass",s=>s.Inspection.mass.fuelKg,"kg","F2",0,150,"Actual stored tank quantity times fuel density, independently of fuel-consumption assistance."),
            N("frontWeight","Static front weight",s=>s.Inspection.mass.frontWeightFraction*100,"%","F1",0,100,"Static share on the front axle. Acceleration shifts live load; more front weight is not always beneficial."),
            N("frontLoad","Static front axle load",s=>s.Inspection.mass.frontNormalLoadN,"N","F0",0,40000,"Front normal force from current mass/placement before acceleration load transfer."),
            N("rearLoad","Static rear axle load",s=>s.Inspection.mass.rearNormalLoadN,"N","F0",0,40000,"Rear normal force before acceleration load transfer; tire grip is load-sensitive."),
            N("cgPosition","CG from front axle",s=>s.Inspection.mass.centerOfGravityFromFrontM,"m","F2",0,4,"Longitudinal center of gravity calculated from components, occupants, payload and actual liquids."),
            N("cgHeight","CG height",s=>s.Inspection.mass.centerOfGravityHeightM,"m","F2",0,2,"Height affects acceleration weight transfer; changing it is a traction/stability tradeoff."),
            N("wheelbase","Wheelbase",s=>s.Spec.wheelbaseM,"m","F2",0,5,"Axle separation used for weight transfer and component placement."),
            N("dragArea","Aerodynamic drag area",s=>s.Spec.dragAreaM2,"m²","F2",0,2,"Effective drag coefficient times frontal area, not frontal area alone. Higher increases aerodynamic resistance.",-1),
            N("rollingResistance","Rolling resistance",s=>s.Spec.rollingResistance,"×","F3",0,.1,"Authored rolling-resistance coefficient; separate from aerodynamic drag and tire slipping.",-1),
            N("drivetrainEfficiency","Drivetrain efficiency",s=>s.Spec.drivetrainEfficiency*100,"%","F0",0,100,"Authored driveline efficiency before additional live clutch/converter slip and faults.",1),
            N("flywheelMass","Flywheel mass",s=>s.Inspection.flywheelMassKg,"kg","F2",0,25,"Applied installed flywheel mass. Heavier stores more energy and drops neutral RPM more slowly."),
            N("flywheelInertia","Flywheel inertia",s=>s.Inspection.flywheelInertia,"kg m²","F3",0,.8,"Calculated mass/geometry resistance to RPM changes; shared with neutral revving, shifts and clutch dynamics."),
            N("engineInertia","Total engine inertia",s=>s.Inspection.mass.engineInertiaKgM2,"kg m²","F3",0,1,"Engine/core plus flywheel inertia in the authoritative mass model; do not add the flywheel twice.")
        );
        static readonly NativeStatGroup CoolingGroup=Group("Cooling","Cooling / fluids",
            N("coolingTransfer","Effective engine heat transfer",s=>s.Inspection.coolingTransferPercent,"%","F0",0,300,"Captured heat-transfer factor after hardware and condition; more conductance moves heat out of the engine.",1),
            N("radiatorRejection","Effective radiator rejection",s=>s.Inspection.radiatorWattsPerC,"W/°C","F0",0,3000,"Captured radiator heat rejection per degree above ambient before live road-airflow effects. Failed/missing radiator contributes zero.",1),
            N("fuelLitres","Fuel quantity",s=>s.Inspection.source.startingFuel?.litres,"L","F2",0,100,"Actual retained fuel at inspection; viewing this does not refill or consume it."),
            N("tankCapacity","Fuel tank capacity",s=>s.Spec.fuel.capacityLitres,"L","F1",0,100,"Installed model's tank capacity; larger fills add physical mass."),
            N("fuelDensity","Fuel density",s=>s.Spec.fuel.densityKgPerLitre,"kg/L","F3",0,1,"Authored fuel density used for weight and consumption calculations."),
            N("idleFuelRate","Reference idle consumption",s=>s.Spec.fuel.IdleLitresPerHour,"L/h","F2",0,10,"Baseline warm-idle calibration before wear, engine behavior and consumption difficulty; not a live measured rate.",-1),
            N("fuelEfficiency","Reference specific consumption",s=>s.Spec.fuel.BsfcKgPerKwh,"kg/kWh","F3",0,1,"Base fuel mass per engine energy output. Operating state, fueling hardware, wear and difficulty change actual use.",-1),
            N("oilLitres","Oil quantity",s=>s.Inspection.source.startingFluids?.oilLitres,"L","F2",0,30,"Actual retained oil. Top-up does not restore its condition or repair a leak."),
            N("oilCapacity","Oil capacity",s=>s.Has(PartCategory.OilPan)?(double?)s.Spec.fluids.oilCapacityLitres:null,"L","F1",0,30,"Capacity of the installed pan; changing hardware never automatically refills the engine."),
            N("oilMinimum","Oil pickup minimum",s=>s.Has(PartCategory.OilPan)?(double?)s.Spec.fluids.oilMinimumLitres:null,"L","F2",0,15,"Modeled minimum pickup quantity. Acceleration/baffling and oil condition also affect lubrication."),
            N("oilCondition","Oil condition",s=>s.Inspection.source.startingFluids==null?(double?)null:s.Inspection.source.startingFluids.oilCondition*100,"%","F0",0,100,"Retained lubricant condition. Oil/filter changes renew it; topping up alone retains the aging oil.",1),
            N("oilTemperature","Stored oil temperature",s=>s.Inspection.source.startingFluids?.oilTemperatureC,"°C","F1",-50,250,"Temperature captured from the owned fluid state, not a live-running reading or an automatic race-start cooldown."),
            N("oilPressure","Stored oil pressure",s=>s.Inspection.source.startingFluids?.oilPressureBar,"bar","F2",0,10,"Last retained pressure state; a stopped inspection does not represent current running pressure."),
            N("coolantLitres","Coolant quantity",s=>s.Inspection.source.startingFluids?.coolantLitres,"L","F2",0,40,"Retained coolant quantity. Boiling can vent liquid without breaking the radiator."),
            N("coolantCapacity","Coolant capacity",s=>s.Spec.fluids.coolantCapacityLitres,"L","F1",0,40,"Installed cooling-circuit capacity; hardware swaps preserve current liquid."),
            N("coolingCap","Coolant cap rating",s=>s.Has(PartCategory.CoolingCap)?(double?)s.Spec.fluids.capPressureBar:null,"bar","F2",0,3,"Installed pressure-cap rating controlling boiling/venting; not a live coolant-pressure measurement."),
            N("oilBurned","Oil consumed",s=>s.Inspection.source.startingFluids?.oilConsumedLitres,"L","F2",0,30,"Retained cumulative burned oil; inspect rings, valve seals and forced induction for causes."),
            N("oilLost","Oil leaked",s=>s.Inspection.source.startingFluids?.oilLeakedLitres,"L","F2",0,30,"Retained cumulative external oil loss; resealing does not replenish the sump."),
            N("coolantLost","Coolant lost",s=>s.Inspection.source.startingFluids?.coolantLostLitres,"L","F2",0,40,"Retained cumulative coolant loss from leaks or venting; topping up does not repair damage.")
        );
        static readonly NativeStatDefinition[] SavedTuneRows={
            N("launchTarget","Launch target",s=>s.Tune.launchRpm,"RPM","F0",0,10000,"Applied driver's launch target. The effective two-step target can be fixed by installed hardware."),
            N("shiftTarget","Shift target",s=>s.Tune.shiftRpm,"RPM","F0",0,10000,"Saved shift target, not a guaranteed shift RPM; actual automatic shifting also uses engine/gear calculations."),
            T("twoStepEnabled","Two-step",s=>State(s.Engine.twoStep),"Effective installed launch controller state; an uninstalled module cannot be enabled through this read-only view."),
            N("twoStepTarget","Two-step target",s=>s.Engine.twoStep?(double?)s.Engine.launchRpm:null,"RPM","F0",0,10000,"Effective launch-cut target after fixed/programmable hardware permissions."),
            T("twoStepStyle","Two-step cut",s=>s.Engine.twoStep?Nice(s.Engine.launchLimiter)+" / "+Nice(s.Engine.launchCut):"—","Effective launch-cut behavior and fuel/ignition method; carburetors use ignition cut."),
            T("preloadEnabled","Launch preload",s=>s.Engine.turboEquipped?State(s.Engine.preload):"—","Effective turbo preload setting. Turbo-equipped hardware and controller support are required."),
            T("antiLagEnabled","Anti-lag",s=>s.Engine.turboEquipped?State(s.Engine.antiLag):"—","Effective controller anti-lag setting; it preserves exhaust energy with heat/wear consequences."),
            T("coldStart","Cold-start simulation",s=>State(s.Tune.coldStart),"Saved cold-start behavior; this does not override the selected race-start thermal policy."),
            T("shiftLight","Shift light",s=>s.Tune.partShiftLight?"Installed":"Not installed","Installed shift alert is separate from gearbox and engine performance. Its threshold does not command a shift."),
            N("shiftLightTarget","Shift-light threshold",s=>s.Tune.partShiftLight?(double?)s.Tune.ShiftLightRpm(s.Spec):null,"RPM","F0",0,10000,"Effective fixed/programmable shift-light threshold from the installed module."),
            N("boostSetting","Boost setting",s=>s.Induction.turboCount+s.Induction.superchargerCount>0?(double?)s.Tune.BoostSetting:null,"× reference","F2",0,2,"Applied tune multiplier after fixed/adjustable hardware permissions; actual gauge pressure is in Induction."),
            N("payloadPosition","Payload from front axle",s=>s.Tune.payloadPositionM,"m","F2",-.5,5,"Applied payload position, including when payload mass is zero. The Weight group shows its actual combined effect."),
            N("payloadHeight","Payload height",s=>s.Tune.payloadHeightM,"m","F2",0,2,"Applied height for the additional payload; matters when payload mass is nonzero."),
            N("frontLeftGrip","Front-left surface factor",s=>s.Tune.frontLeftGrip,"×","F2",0,2,"Applied per-wheel surface test factor; not a tire upgrade."),
            N("frontRightGrip","Front-right surface factor",s=>s.Tune.frontRightGrip,"×","F2",0,2,"Applied per-wheel surface factor used by differential/contact calculations."),
            N("rearLeftGrip","Rear-left surface factor",s=>s.Tune.rearLeftGrip,"×","F2",0,2,"Applied rear-left surface factor; a differential may limit drive on split grip."),
            N("rearRightGrip","Rear-right surface factor",s=>s.Tune.rearRightGrip,"×","F2",0,2,"Applied rear-right surface factor, independent of tire condition.")
        };
        static NativeStatGroup Gearing(CarInspection current,CarInspection proposed)
        {
            var rows=new List<NativeStatDefinition>();
            int Count(CarInspection s)=>s==null||s.transmission==TransmissionType.CVT?0:s.gearRedlineMps.Length;
            int count=Math.Max(Count(current),Count(proposed));
            for(int i=0;i<count;i++) {
                int gear=i;
                rows.Add(N("gearRatio:"+i,"Gear / ratio "+(i+1),s=>s.Transmission.type!=TransmissionType.CVT&&gear<s.Spec.gears.Length?(double?)s.Spec.gears[gear]:null,":1","F2",0,6,"Installed numbered gear ratio. CVT shortest/tallest ratios appear separately; changing wheel size changes road speed without changing this ratio."));
                rows.Add(N("gearSpeed:"+i,"Gear "+(i+1)+" redline speed",s=>s.Transmission.type!=TransmissionType.CVT&&gear<s.Inspection.gearRedlineMps.Length?(double?)s.Inspection.gearRedlineMps[gear]:null,"m/s","F1",0,120,"Theoretical speed at engine redline, not a drag-limited top speed or a prediction that the engine can pull this ratio."));
                if(i<count-1)rows.Add(N("shiftLanding:"+i,"Upshift "+(i+1)+" → "+(i+2),s=>s.Transmission.type!=TransmissionType.CVT&&gear<s.Inspection.rpmAfterUpshift.Length?(double?)s.Inspection.rpmAfterUpshift[gear]:null,"RPM","F0",0,10000,"Calculated engagement RPM using the automatic shift point and adjacent ratios. A manually chosen shift RPM can produce a different landing."));
            }
            if(current.transmission==TransmissionType.CVT||proposed?.transmission==TransmissionType.CVT)for(int i=0;i<2;i++) {
                int ratio=i;rows.Add(N("cvtSpeed:"+i,i==0?"CVT shortest-ratio speed":"CVT tallest-ratio speed",s=>s.Transmission.type==TransmissionType.CVT?(double?)s.Inspection.gearRedlineMps[ratio]:null,"m/s","F1",0,120,"Theoretical speed at engine redline at this CVT ratio endpoint; not a numbered gear or attainable top speed."));
            }
            return Group("Gearing","Gearing",rows.ToArray());
        }
        static NativeStatGroup Exhaust(CarInspection current,CarInspection proposed)
        {
            int count=Math.Max(current.source.build.spec.sound.exhaustSystem.parts.Length,proposed?.source.build.spec.sound.exhaustSystem.parts.Length??0);var children=new List<NativeStatGroup>();
            for(int i=0;i<count;i++) {
                int index=i;ExhaustPart Part(NativeStatsSnapshot s)=>index<s.Spec.sound.exhaustSystem.parts.Length?s.Spec.sound.exhaustSystem.parts[index]:null;
                string id="exhaust:"+i;
                children.Add(Group(id,"Exhaust section "+(i+1),
                    T(id+":type","Type",s=>Part(s)==null?"Absent":Nice(Part(s).kind),"Exact acoustic-path element; changing the sequence changes filtering. Removed sections are absent, not healed."),
                    N(id+":amount","Active amount",s=>Part(s)==null?(double?)null:Part(s).amount*100,"%","F0",0,100,"Continuous contribution of this acoustic element, rather than a silencer/catalyst boolean."),
                    N(id+":attenuation","Attenuation",s=>Part(s)?.attenuationDb,"dB","F1",0,30,"Authored attenuation before active-amount scaling. More reduces sound level, not engine power."),
                    N(id+":cutoff","Low-pass cutoff",s=>Part(s)?.lowPassHz,"Hz","F0",100,18000,"Acoustic high-frequency filtering; lower makes this section duller."),
                    N(id+":pulse","Pulse softening",s=>Part(s)==null?(double?)null:Part(s).pulseSoftening*100,"%","F0",0,100,"Continuous smoothing of combustion pulses."),
                    N(id+":resonance","Resonance frequency",s=>Part(s)?.resonanceHz,"Hz","F0",40,5000,"Center frequency of the section's acoustic resonance or notch."),
                    N(id+":gain","Resonance gain",s=>Part(s)?.resonanceGainDb,"dB","F1",-24,12,"Positive boosts and negative attenuates the resonance band; this is a sound-shaping tradeoff."),
                    N(id+":q","Resonance Q",s=>Part(s)?.resonanceQ,"","F2",.25,8,"Bandwidth/sharpness of the section resonance.")));
            }
            var group=Group("ExhaustSections","Exhaust sections");group.Children=children.AsReadOnly();return group;
        }
        static NativeStatGroup Components(CarInspection current,CarInspection proposed)
        {
            var children=new List<NativeStatGroup> {Group("SavedTuning","Saved tuning",SavedTuneRows)};
            var a=new NativeStatsSnapshot(current);var b=proposed==null?null:new NativeStatsSnapshot(proposed);
            foreach(var slot in Enum.GetValues(typeof(PartCategory)).Cast<PartCategory>().Where(slot=>a.Has(slot)||b!=null&&b.Has(slot))) {
                string id="part:"+slot;var rows=new List<NativeStatDefinition>();
                var hardware=T(id+":hardware","Hardware",s=>slot==PartCategory.Wheels&&s.Has(slot)?WheelDescription(s):slot==PartCategory.Tires&&s.Has(slot)?TireDescription(s):s.Definition(slot)?.name??"Not installed","Installed component, not a replacement recommendation.");
                hardware.Detail=s=>s.Definition(slot)==null?"No component installed in this slot.":s.Definition(slot).description+"\nDefinition: "+s.Definition(slot).id+"\nOwned instance: "+s.Part(slot).instanceId;rows.Add(hardware);
                rows.Add(T(id+":quality","Quality",s=>slot==PartCategory.Wheels&&s.Spec.cornerWheelDefinitions.Length==4?(s.Spec.cornerWheelDefinitions.Select(d=>d.quality).Distinct().Count()==1?s.Spec.cornerWheelDefinitions[0].quality:"Mixed"):slot==PartCategory.Tires&&s.Spec.cornerTireDefinitions.Length==4?(s.Spec.cornerTireDefinitions.Select(d=>d.quality).Distinct().Count()==1?s.Spec.cornerTireDefinitions[0].quality:"Mixed"):s.Definition(slot)?.quality??"—","Actual construction quality from the installed definition; quality is separate from remaining condition."));
                if(slot!=PartCategory.Tires)rows.Add(T(id+":status","Status",s=>s.Part(slot)==null?"Not installed":LegacyPartFailure.Failed(s.Part(slot))?"Failed":EngineElements.NeedsService(s.Part(slot).condition)?"Element fault":"Installed","A failed brake or drive branch does not imply a failed engine. Inspect the component's failure reason and the Performance warnings."));
                var reason=T(id+":fault","Failure reason",s=>s.Part(slot)==null?"—":string.IsNullOrEmpty(s.Part(slot).condition.failureReason)?"None":s.Part(slot).condition.failureReason,"Stored component failure explanation. Replacing or repairing requires an explicit maintenance action.");if(slot!=PartCategory.Tires)rows.Add(reason);
                rows.Add(T(id+":tuning","Hardware adjustment",s=>s.Definition(slot)==null?"—":s.Definition(slot).tuning==PartTuningOptions.None?"Fixed":Nice(s.Definition(slot).tuning),"Installed part's declared adjustment permissions; viewing stats does not unlock tuning. Effective applied settings are shown in their relevant groups."));
                if(slot!=PartCategory.Tires)rows.Add(N(id+":health","Condition",s=>s.Part(slot)!=null&&PartSemantics.Wears(slot)?(double?)(s.Part(slot).condition.health*100):null,"%","F0",0,100,"Retained component health; non-wearing parts have no artificial wear percentage.",1));
                if(slot!=PartCategory.Tires)rows.Add(N(id+":temperature","Stored temperature",s=>s.Part(slot)!=null&&PartSemantics.Wears(slot)?(double?)s.Part(slot).condition.temperatureC:null,"°C","F1",-50,300,"Owned component's retained temperature, before race-start assistance or elapsed-time cooldown is applied."));
                if(PartSemantics.Wears(slot)) {
                    if(slot==PartCategory.FuelSystem||slot==PartCategory.Ignition||slot==PartCategory.HeadIntake||slot==PartCategory.OilFilter)rows.Add(N(id+":deposits","Deposits",s=>s.Part(slot)==null?(double?)null:s.Part(slot).condition.deposits*100,"%","F0",0,100,"Retained metering/breathing/filter deposits. Cleaning applies only to supported categories; changing oil retains the removed filter.",-1));
                    if(slot==PartCategory.FuelSystem||slot==PartCategory.Induction||slot==PartCategory.Cooling||slot==PartCategory.CoolingHoses||slot==PartCategory.OilPan||slot==PartCategory.OilCooler)rows.Add(N(id+":leak","Leak severity",s=>s.Part(slot)==null?(double?)null:s.Part(slot).condition.leakSeverity*100,"%","F0",0,100,"Retained metering/fluid-leak severity; top-up does not reseal it.",-1));
                    if(slot==PartCategory.Followers||slot==PartCategory.TimingDrive)rows.Add(N(id+":adjustment","Adjustment error",s=>s.Part(slot)==null?(double?)null:s.Part(slot).condition.adjustmentError*100,"%","F0",0,100,"Retained clearance/timing error; a service adjustment differs from changing a saved tune.",-1));
                    if(slot==PartCategory.Clutch)rows.Add(N(id+":work","Accumulated slip work",s=>s.Part(slot)==null?(double?)null:s.Part(slot).condition.slipEnergyJ/1e6,"MJ","F2",0,100,"Stored component friction work, separate from RPM slip and the authored life budget."));
                }
                if(a.Definition(slot)?.awdHardware?.version==1||b?.Definition(slot)?.awdHardware?.version==1){
                    rows.Add(T(id+":awdHardware","AWD hardware",s=>s.Definition(slot)?.awdHardware==null?"—":slot==PartCategory.TransferCase&&!s.Definition(slot).awdHardware.integratedCenter?"Pass-through transfer housing":string.Join(" / ",Enum.GetValues(typeof(AwdMode)).Cast<AwdMode>().Where(s.Definition(slot).awdHardware.Supports).Select(AwdHardware.Name)),"Modes supported by the actual center assembly. Engine ECU software cannot change its mechanical system."));
                    rows.Add(T(id+":awdIsolation","Failed-branch isolation",s=>s.Definition(slot)?.awdHardware==null?"—":s.Definition(slot).awdHardware.calibration.isolateFailedAxle?"Supported":"Not provided","Physical disconnect capability in this component. The complete build combines its center assembly and transfer housing."));
                    rows.Add(T(id+":awdAdjustment","AWD adjustments",s=>AwdHardware.Summary(s.Definition(slot)),"Only the installed hardware/controller's supported calibration is editable; primary axle, fixed geometry and failure-isolation hardware remain specifications."));
                }
                var metrics=slot==PartCategory.Tires||slot==PartCategory.Wheels?Enumerable.Empty<PartStat>():PartSemantics.Stats(a.Definition(slot)).Concat(PartSemantics.Stats(b?.Definition(slot))).GroupBy(m=>m.key).Select(g=>g.First());
                foreach(var metric in metrics) {
                    var key=metric.key;
                    rows.Add(N(id+":rating:"+key,metric.label,s=> {
                        var found=PartSemantics.Stats(s.Definition(slot)).Where(m=>m.key==key).ToArray();return found.Length==0?(double?)null:found[0].value;
                    },metric.unit,"0.##",Math.Min(0,PartSemantics.Stats(a.Definition(slot)).Concat(PartSemantics.Stats(b?.Definition(slot))).Where(m=>m.key==key).Min(m=>m.value)*1.25),Math.Max(1,PartSemantics.Stats(a.Definition(slot)).Concat(PartSemantics.Stats(b?.Definition(slot))).Where(m=>m.key==key).Max(m=>m.value)*1.25),metric.explanation,metric.direction));
                }
                if(slot==PartCategory.Clutch) {
                    rows.Add(N(id+":oil","Clutch oil quantity",s=>s.Definition(slot)?.clutchEnvironment==ClutchEnvironment.Wet?(double?)s.Part(slot).condition.clutchOilLitres:null,"L","F2",0,10,"Actual dedicated wet-clutch oil bath; dry clutches do not receive a fabricated fluid level."));
                    rows.Add(N(id+":oilCondition","Clutch oil condition",s=>s.Definition(slot)?.clutchEnvironment==ClutchEnvironment.Wet?(double?)(s.Part(slot).condition.clutchOilCondition*100):null,"%","F0",0,100,"Retained wet-clutch lubricant quality. Service renews the bath while retaining friction wear.",1));
                }
                var partGroup=Group(id,Nice(slot),rows.ToArray());partGroup.Children=ElementGroups(id,slot,a,b);children.Add(partGroup);
            }
            var group=Group("Components","Components / saved tuning",
                N("componentCount","Installed components",s=>s.Inspection.source.components.Count,"","F0",0,60,"Actual installed component packs, not loose inventory or assumed OEM parts."),
                N("componentCondition","Lowest part condition",s=>s.Inspection.condition*100,"%","F0",0,100,"Worst installed wearing-part condition, not a weighted car average.",1));group.Children=children.AsReadOnly();return group;
        }
        static IReadOnlyList<NativeStatGroup> ElementGroups(string prefix,PartCategory slot,NativeStatsSnapshot a,NativeStatsSnapshot b)
        {
            var groups=new List<NativeStatGroup>();
            var elements=(slot==PartCategory.Tires?Enumerable.Empty<EngineElement>():(a.Part(slot)?.condition.elements??new EngineElement[0]).Concat(b?.Part(slot)?.condition.elements??new EngineElement[0])).GroupBy(e=>e.role+":"+e.cylinder+":"+e.valve).Select(g=>g.First()).ToArray();
            foreach(var element in elements) {
                string key=element.role+":"+element.cylinder+":"+element.valve,id=prefix+":element:"+key;
                EngineElement Find(NativeStatsSnapshot s)=>s.Part(slot)?.condition.elements.FirstOrDefault(e=>e.role+":"+e.cylinder+":"+e.valve==key);
                groups.Add(Group(id,slot==PartCategory.Wheels?new[]{"Front left wheel","Front right wheel","Rear left wheel","Rear right wheel"}[element.cylinder]:Nice(element.role)+(element.cylinder>=0?" · cylinder "+(element.cylinder+1):"")+(element.valve>=0?" · valve "+(element.valve+1):""),
                    N(id+":health","Condition",s=>Find(s)==null?(double?)null:Find(s).health*100,"%","F0",0,100,"Condition of this individual owned element, rather than the whole engine/set.",1),
                    T(id+":fault","Fault",s=>Find(s)==null?"Not installed":Nice(Find(s).fault),"Exact retained single-element fault; a failed cylinder/valve can coexist with other working cylinders."),
                    N(id+":severity","Fault severity",s=>Find(s)==null?(double?)null:Find(s).severity*100,"%","F0",0,100,"Stored severity for the individual retained fault.",-1),
                    T(id+":spec","Specification",s=>Find(s)==null?"Not installed":s.Spec.cornerWheelDefinitions.Length==4&&slot==PartCategory.Wheels?s.Spec.cornerWheelDefinitions[Find(s).cylinder].name:s.Definition(slot)?.name??"Not installed","Actual retained member specification.")));
            }
            if(slot==PartCategory.Wheels)for(int corner=0;corner<4;corner++){
                int index=corner;var member=groups.FirstOrDefault(g=>g.Id.Contains(":element:wheel:"+index+":"));if(member==null)continue;
                var rows=member.Definitions.ToList();rows.Add(N(prefix+":rimMass:"+index,"Actual rim mass",s=>s.Spec.cornerWheelDefinitions.Length==4?(double?)(s.Spec.cornerWheelDefinitions[index].massKg*.25*Math.Pow(s.Tune.AxleDiameter(index<2),3)*s.Tune.AxleWidth(index<2)):null,"kg","F2",0,60,"This fitted rim's actual mass with axle geometry; rubber is separate.",-1));
                groups[groups.IndexOf(member)]=Group(member.Id,member.Title,rows.ToArray());
            }
            int tires=Math.Max(a.Part(slot)?.condition.tires.Length??0,b?.Part(slot)?.condition.tires.Length??0);
            string[] corners={"Front left","Front right","Rear left","Rear right"};
            for(int i=0;i<tires;i++) {
                int corner=i;string id=prefix+":tire:"+i;TireCondition Find(NativeStatsSnapshot s)=>corner<(s.Part(slot)?.condition.tires.Length??0)?s.Part(slot).condition.tires[corner]:null;
                groups.Add(Group(id,corner<4?corners[corner]:"Tire "+(corner+1),
                    N(id+":heat","Heat tolerance",s=>Find(s)==null?(double?)null:(s.Spec.cornerTireDefinitions.Length==4?s.Spec.cornerTireDefinitions[corner]:s.Definition(PartCategory.Tires)).thermalLimitC,"°C","F0",0,200,"This corner compound's actual thermal limit.",1),
                    N(id+":tireoptimal","Best-grip temperature",s=>Find(s)==null?(double?)null:(s.Spec.cornerTireDefinitions.Length==4?s.Spec.cornerTireDefinitions[corner]:s.Definition(PartCategory.Tires)).tireOptimalC,"°C","F0",0,120,"Preferred operating temperature for this corner's actual compound."),
                    T(id+":hardware","Specification",s=>s.Spec.cornerTireDefinitions!=null&&s.Spec.cornerTireDefinitions.Length==4?s.Spec.cornerTireDefinitions[corner].name:s.Definition(PartCategory.Tires)?.name??"Not installed","Actual fitted tire specification at this corner; compatible compounds may differ between wheels."),
                    N(id+":health","Condition",s=>Find(s)==null?(double?)null:TireDynamics.RemainingHealth(Find(s))*100,"%","F0",0,100,"Retained condition for this tire corner.",1),
                    N(id+":grip","Contact grip",s=>Find(s)==null?(double?)null:s.Inspection.wheelGripFactors[corner],"×","F2",0,4,"Actual corner friction factor including compound, geometry, pressure and captured condition.",1),
                    N(id+":rollinglife","Reference rolling life",s=>Find(s)==null?(double?)null:s.Inspection.wheelRollingLifeKm[corner],"km","F0",0,300,"This corner's compound reference life, not guaranteed remaining distance.",1),
                    N(id+":slidinglife","Sliding-work life",s=>Find(s)==null?(double?)null:s.Inspection.wheelSlidingLifeMj[corner],"MJ","F1",0,100,"This corner's own compound friction-work budget.",1),
                    T(id+":failed","Status",s=>Find(s)==null?"Not installed":Find(s).failed?"Failed":"Installed","A failed tire's condition is retained until an explicit repair/replacement transaction."),
                    N(id+":temperature","Stored temperature",s=>Find(s)?.temperatureC,"°C","F1",-50,200,"Captured corner temperature before race-start cooling or tire warm-up."),
                    N(id+":work","Sliding work",s=>Find(s)==null?(double?)null:Find(s).slipEnergyJ/1e6,"MJ","F2",0,100,"Accumulated friction work for this tire; not the whole axle."),
                    N(id+":distance","Rolling distance",s=>Find(s)==null?(double?)null:Find(s).distanceM/1000,"km","F1",0,80000,"Retained traveled distance for this owned tire.")));
            }
            return groups.AsReadOnly();
        }
        internal static NativeStatGroup Performance(CarInspection current,CarInspection proposed)
        {
            var rows=new List<NativeStatDefinition> {
                T("buildStatus","Build",s=>s.Driving.source.build.Drivable?"Hardware complete":"Blocked","Resolved required hardware/engine blockers. Separate brake or branch failures may still allow the engine to run; inspect warnings."),
                T("probeStatus","Driving estimate",s=>s.DrivingError!=null?"Unavailable":s.DrivingPending?"Calculating…":!s.Driving.probeComplete?"Not run":s.Driving.completed?"Completed":s.Driving.probeFailed?"Failed":"Incomplete","Standard copied-build automatic quarter-mile estimate with traction assist off and full wear, using the authoritative race simulation. Runs in the background on demand; never consumes player fuel, wears owned parts, changes cash or records a race."),
                N("quarterTime","Quarter-mile estimate",s=>s.Driving.probeComplete&&s.Driving.completed?(double?)s.Driving.elapsed:null,"s","F2",0,30,"Completed copied-build automatic quarter-mile result; unavailable without a completed probe.",-1),
                N("trapSpeed","Probe final speed",s=>s.Driving.probeComplete?(double?)s.Driving.trapMps:null,"m/s","F1",0,120,"Final speed of the supplied probe; only a completed pass reaches the trap distance."),
                N("maxWheelSlip","Probe peak wheel slip",s=>s.Driving.probeComplete&&s.Driving.source.build.Drivable?(double?)(s.Driving.maxSlip*100):null,"%","F0",0,100,"Measured tire/contact slip from the supplied standard probe, excluding very low speed. No run means unavailable, not zero.",-1),
                N("maxClutchSlip","Probe peak clutch slip",s=>s.Driving.probeComplete&&Friction(s)&&s.Driving.source.build.Drivable?(double?)s.Driving.maxClutchSlip:null,"RPM","F0",0,10000,"Measured engine/coupling speed mismatch from the supplied friction-clutch probe; it is not tire slip.",-1),
                N("warningCount","Warnings",s=>s.Driving.warnings.Count,"","F0",0,30,"Authoritative inspection warnings from hardware, captured condition, fluids and any supplied driving estimate.",-1)
            };
            foreach(string title in current.warnings.Select(w=>w.title).Concat(proposed?.warnings.Select(w=>w.title)??Enumerable.Empty<string>()).Distinct()) {
                var row=T("warning:"+rows.Count,title,s=>s.Driving.warnings.Any(w=>w.title==title)?s.Driving.warnings.First(w=>w.title==title).critical?"Critical":"Attention":"Clear","Inspection warning.");
                row.Detail=s=>string.Join("\n\n",s.Driving.warnings.Where(w=>w.title==title).Select(w=>w.explanation+"\n"+w.suggestion));rows.Add(row);
            }
            return Group("Performance","Performance / warnings",rows.ToArray());
        }
        internal static IReadOnlyList<NativeStatGroup> Groups(CarInspection current,CarInspection proposed=null)
        {
            var induction=Group(InductionGroup.Id,InductionGroup.Title,InductionGroup.Definitions.ToArray());induction.Children=Array.AsReadOnly(new[] {Exhaust(current,proposed)});
            var transmission=Group(TransmissionGroup.Id,TransmissionGroup.Title,TransmissionGroup.Definitions.ToArray());transmission.Children=Array.AsReadOnly(new[] {Gearing(current,proposed)});
            var tires=Group(TiresGroup.Id,TiresGroup.Title,TiresGroup.Definitions.Where(d=>d.Id!="wheelWidth"&&d.Id!="tirePressure").ToArray());tires.Children=Array.AsReadOnly(new[]{AxleWheels(true),AxleWheels(false)});
            return Array.AsReadOnly(new[] {Engine,induction,transmission,tires,WeightGroup,CoolingGroup,Components(current,proposed),Performance(current,proposed)});
        }
        internal static NativeStatGroup TuningSummary()=>new NativeStatGroup("TuneSummary","Changes",
            N("tuningHp","HP",s=>s.Inspection.peakHp,"HP","F0",0,500,"Estimated full-load power with the captured tune, installed hardware, wear and supplies.",1),
            N("tuningTorque","Torque",s=>s.Inspection.peakTorque,"Nm","F0",0,1000,"Engine torque before gearing. Higher torque can need stronger components and better traction.",1),
            N("tuningWeight","Weight",s=>s.Inspection.vehicleMassKg,"kg","F1",0,3500,"Physical vehicle mass, including driver, payload, fitted hardware and retained fuel/fluids.",-1),
            N("tuningCondition","Condition",s=>s.Inspection.condition*100,"%","F0",0,100,"Captured fitted-part condition. Previewing a tune does not repair components.",1));
    }
}

// Frozen NativeStatHelp.cs
namespace DragLab.Runtime.LegacyInspectionStats
{
    // Shared plain-language help for inspection, shop, tuning and setup comparisons.
    // These describe tendencies, not a promise that changing one number fixes a build.
    internal static class NativeStatHelp
    {
        internal sealed class Directions
        {
            internal readonly string More,Less,HigherDrawback,LowerDrawback;
            internal Directions(string more,string less,string higher,string lower)
            {More=more;Less=less;HigherDrawback=higher;LowerDrawback=lower;}
        }
        static readonly Dictionary<string,Directions> entries=new Dictionary<string,Directions>(StringComparer.Ordinal);
        static void Add(string ids,string more,string less,string higher=null,string lower=null)
        {foreach(string id in ids.Split('|'))entries.Add(id,new Directions(more,less,higher,lower));}
        static NativeStatHelp()
        {
            Add("centerSpeedRatio|centerratiomin|centerratiomax|awdfixedratio","The front wheels turn faster relative to the rear wheels. This can match smaller front tires to larger rear tires.","The front wheels turn more slowly relative to the rear wheels. This can match larger front tires to smaller rear tires.","A ratio that does not match the tire sizes makes a locked center scrub the tires, heating and wearing them.","A mismatched ratio makes the tires scrub. This is a speed ratio, not a setting that adds grip.");
            Add("awdfreeinertia","A disconnected output takes more effort to spin up, so its speed rises more slowly.","The disconnected output can spin up more quickly.","More rotating load does not reconnect a broken shaft or restore normal road drive.","An unloaded output can accelerate faster and let the engine overrev without a suitable limiter.");
            Add("awdfreedrag|awdfreeviscous","A disconnected output resists rotation more strongly. Viscous drag rises with its speed.","The disconnected output turns more freely.","More resistance wastes engine power and can create heat; it does not act like a locked differential.","An open center can lose more useful drive toward the freer output; check the actual hardware and remaining branches.");
            Add("engineTorqueHeadroom","The weakest engine internal can withstand more twisting force. Every relevant internal still needs enough strength.","The weakest internal tolerates less engine force, even if the other parts are strong.","A higher internal rating does not strengthen the clutch, gearbox or axles; check those separate limits.","The engine can overload its weakest internal sooner. Lower torque or replace the limiting part.");
            Add("peakHp|tuningHp","More engine power helps the car keep accelerating as speed rises, if the tires and drivetrain can use it.","Less power generally means slower acceleration at speed, but gives the drivetrain less work to handle.","The extra power can increase fuel use, heat and wheelspin. Check grip and component strength; more power alone does not guarantee a quicker run.","Lower power can cost acceleration and finishing speed.");
            Add("peakTorque|tuningTorque","More twisting force from the engine can give a stronger pull. Gears multiply this force before it reaches the tires.","Less twisting force usually gives a gentler pull and puts less strain on the drivetrain.","The stronger pull can overwhelm the clutch, drivetrain or tires, depending on gearing and grip.","Less engine force can make the car slower to pick up speed.");
            Add("hpRpm|torqueRpm","The strongest part of the engine's pull happens later in the rev range. Gearing and shift timing need to keep the engine near that range.","The strongest pull arrives at lower revs, which can help launch and recovery after a shift.","Reaching the useful power band may require more revs or shorter gearing.","The engine may run past its strongest range earlier; check the whole curve before choosing shift points.");
            Add("cylinders","More cylinders divide combustion into more firing events. Count describes the engine design, not how many cylinders are currently healthy.","Fewer cylinders change the firing rhythm and engine character. Count alone does not tell you power, efficiency or durability.","More cylinders mean more individual components to maintain; power still depends on the rest of the engine.","Fewer cylinders do not automatically mean a weaker engine. Compare power and condition separately.");
            Add("displacement","A larger engine moves more air each cycle and can produce more pulling force. The fitted parts still determine the actual power curve.","A smaller engine moves less air each cycle, so it may need more revs or boost to make similar power.","A larger engine can use more fuel and add weight; check those figures separately.","Matching the same output may require more revs or boost, increasing demands elsewhere.");
            Add("idleRpm","A higher warm-idle target keeps the engine turning faster while waiting. Actual idle can still vary with cold starts, cams and faults.","A lower target keeps waiting revs down, but must still be high enough for the engine to run steadily.","Higher idle can use more fuel and sound busier while waiting.","Too low a target can make a difficult engine stumble or stall.");
            Add("redlineRpm|limiterRpm|safeOperatingRpm|rpm","A higher RPM limit leaves more room to rev. Redline, the electronic cut target and individual part strength are different limits.","A lower limit reduces available revs. An electronic cut can stop acceleration earlier, even if the engine could safely rev higher.","Extra revs can exceed another part's safe speed. An electronic limiter cannot stop the wheels forcing the engine too fast after a bad downshift.","A lower limit can shorten each gear's usable speed range or cut off useful power.");
            Add("bore","A wider cylinder needs a correctly sized piston and matching engine hardware. This is a fitment dimension, not a power rating.","A narrower cylinder needs correspondingly sized parts; smaller is not automatically weaker.","Parts sized for a different bore may not fit. Compare the complete engine, not bore alone.","Parts sized for a different bore may not fit. No power change is guaranteed by bore alone.");
            Add("valvesPerCylinder","More valves describe more openings per cylinder for air to enter and exhaust to leave. Cam and head design determine how well they work.","Fewer valves describe a different head design, rather than a condition or power score.","There are more individual valves and springs to service; count alone does not guarantee extra power.","Airflow may be more limited, but the actual head and power curve decide the result.");
            Add("camLift|camlift","The cam opens each valve farther, which can let the engine breathe more freely when the head supports it.","The valve opens less far, reducing the space and spring travel needed.","The springs need enough travel, and the piston needs room below the valve. A bad match can cause contact and damage.","Reduced valve opening can limit breathing and power.");
            Add("camDuration|duration","The valves stay open for more crankshaft rotation. This tends to move the useful pull toward higher revs.","The valves stay open for less rotation, usually favoring lower-rev operation and a steadier idle.","A longer opening can weaken low-rev pull and make idle rougher; match the gearing and springs.","A shorter opening can limit high-rev breathing and peak power.");
            Add("camOverlap|overlap","Intake and exhaust valves are open together for longer. This changes breathing, especially at higher revs.","They spend less time open together, usually giving a calmer idle and cleaner low-rev operation.","Extra overlap can cause rough idle and mixture problems at low revs; it is not a universal power gain.","Less overlap can reduce high-rev breathing with an aggressive engine setup.");
            Add("camSeparation|lsa","The intake and exhaust cam peaks are farther apart. With the same duration this generally reduces the time both valves are open together.","The peaks are closer together. With the same duration this generally increases that shared opening time.","A wider spacing can reduce the high-rev benefit of overlap; check the full cam profile.","A narrower spacing can make idle rougher and low-rev running less clean.");
            Add("compression","The engine squeezes the air and fuel more tightly before burning it. This can improve efficiency and response when fuel and engine design support it.","The air and fuel are squeezed less tightly, giving petrol engines more room for boost before harmful uncontrolled burning, called knocking.","Petrol can burn too early or unevenly under heavy load or boost, causing damaging knock. Diesel uses a different combustion system, so compare compatible engine parts.","Lower compression can weaken response and efficiency; too little is especially unsuitable for compression-ignition diesel engines.");
            Add("valveClearance|relief","More space between valve and piston, or a deeper piston valve recess, gives the valve more room to move.","Less space leaves less room for cam lift and timing changes.","Extra clearance is safety room, not free power. Check compression and the rest of the piston design separately.","Insufficient clearance can make valves strike pistons and damage the engine.");
            Add("springTravel|springlift","The spring allows the valve to move farther before its coils close together. Its safe RPM rating is a separate requirement.","The spring permits less valve movement, so it needs a lower-lift cam.","Extra travel does not guarantee control at high revs; the spring's control rating must also match the cam.","Too little travel for the cam can jam the spring and damage the valve mechanism.");
            Add("camTiming","A more positive setting opens the valves earlier, tending to favor lower-rev pull.","A more negative setting opens them later, tending to favor higher-rev pull.","Moving timing away from its base position reduces the modeled valve clearance; too much advance can also weaken high-rev pull.","Retarding timing can weaken low-rev pull. Moving away from the base position also reduces modeled valve clearance.");
            Add("turboCount","More turbo units change how the engine divides airflow and exhaust flow. Two units are not automatically twice as powerful.","Fewer units simplify the layout; their size and flow still determine boost and response.","Extra units add complexity; compare boost, response and weight rather than assuming extra power.","The remaining turbo layout may support less flow or respond differently.");
            Add("superchargerCount","More engine-driven compressors change the available airflow. The engine spends some of its own power driving them.","Fewer compressors reduce the number of driven units, with flow depending on their size and drive ratio.","More compressor drive can consume engine power and increase charge heat.","The smaller compressor arrangement may provide less airflow.");
            Add("boostBar|boostLimit|boostSetting|boost|boostfloor","More boost pressure or a higher boost target can push more air into the engine. Actual power depends on airflow, fuel delivery and temperature.","Less boost reduces the pressure demand and usually reduces heat and engine stress.","The higher boost demand can increase heat, fuel use and knock or component stress. A hardware ceiling is permission, not actual boost; a spring floor cannot be tuned below its fixed value.","Less boost can reduce power; a lower hardware ceiling limits what a future tune can request.");
            Add("turboSize|turbohardware","A larger turbo can support more airflow, but usually needs more exhaust energy and time to build boost. Size is relative to reference hardware, not a diameter.","A smaller turbo usually responds sooner, but has a lower airflow ceiling.","The larger unit may feel weak before it has built boost and may not help a low-flow engine.","A smaller unit can run out of airflow before the engine reaches its desired power.");
            Add("turboSpool|spoolscale","A larger response time means boost takes longer to catch up when throttle or engine load changes.","A smaller response time means boost responds sooner. Actual response still depends on revs, exhaust energy and load.","Slower boost arrival can weaken launches and recovery after lifting off.","Quicker boost can arrive more abruptly, so check available grip.");
            Add("pulleyRatio|pulley","A larger drive ratio spins the supercharger faster for the same engine revs, potentially increasing boost.","A smaller ratio spins it more slowly and reduces its drive demand.","Faster compressor drive consumes more engine power and produces more heat.","Slower drive can reduce boost and power.");
            Add("intercooler","More cooling of compressed intake air keeps the charge cooler under boost. This is separate from cooling the engine itself.","Less charge cooling leaves hotter air entering the engine under boost.",null,"Hotter intake air can reduce useful power and increase petrol knock risk.");
            Add("turboFlow|blowerFlow","A higher airflow rating gives the compressor more room to feed a demanding engine. The rating is per unit, before size or drive-ratio effects.","A lower rating can become a bottleneck at high engine demand.","Unused flow capacity does not add power by itself; size, response and heat may change with the chosen hardware.","Insufficient flow can limit boost-supported power.");
            Add("turboEfficiency|blowerEfficiency","The compressor turns more of its input energy into useful compression rather than heat and losses.","More energy is lost heating the intake air or driving the compressor.",null,"Lower efficiency can mean hotter intake air and less useful engine output.");
            Add("finalDrive|fixedratio|gearRatio|cvtMinimum|cvtMaximum","A higher ratio gives the wheels more leverage from the engine, but less road speed at the same revs.","A lower ratio gives more road speed per engine revolution, but less leverage for acceleration.","The car reaches its RPM limit sooner and may need more shifts; extra wheel torque can exceed grip.","The engine may struggle to pull the taller gearing, especially at launch.");
            Add("shiftSeconds|shift|selector","A longer handover keeps the transmission changing gears for longer. The selector multiplier changes time, not engine power.","A shorter handover restores the next gear's drive sooner, subject to the installed clutch or converter.","Longer shifts interrupt acceleration for longer.","A faster handover can load the drivetrain more abruptly; it does not remove clutch or tire limits.");
            Add("shiftRetention","More engine torque is kept during the gear handover, before live clutch or converter losses.","Less torque is kept during handover, giving a gentler but more interrupted shift.","Keeping more torque can increase post-shift wheelspin or component load.","Less retained torque can cost acceleration during the shift.");
            Add("clutchCapacity|torque|capacity","The component can transfer or withstand more force. A stronger clutch slips less under the same demand; brakes can stop harder only while tires retain grip.","There is less force headroom before slip, a stopping limit or damage, depending on the component.","Capacity alone creates no engine power or tire grip. A stronger clutch may pass more load to weaker drivetrain parts.","Lower capacity may cause clutch slip, weaker braking or overload of a torque-bearing part.");
            Add("converterStall","A higher stall calibration lets the engine reach higher revs while the car is held still against the torque converter.","A lower calibration couples at lower revs, which can feel gentler but may put the engine below its strongest pull.","Higher stall can create more converter slip and heat while held or launching.","Lower stall can make launch sluggish if the engine needs higher revs to pull well.");
            Add("converterMultiply","More low-speed torque multiplication increases launch force; it fades as the converter's output catches up to engine speed.","Less multiplication gives less launch leverage.","Extra launch force can exceed tire grip or drivetrain strength.","Less launch leverage can slow the start.");
            Add("converterLock","A higher lock-up speed keeps the converter unlocked until later. Live throttle and shift conditions also affect lock-up.","A lower speed allows lock-up earlier, reducing slip when conditions permit.","Later lock-up can mean more heat and power lost through slip.","Earlier lock-up can pull engine revs down sooner, weakening acceleration if the engine is below its useful range.");
            Add("cvtTarget|shiftTarget|shiftLightTarget","A higher working or shift target uses more revs before changing ratio or asking the driver to shift. The light is only an alert.","A lower target shifts or alerts earlier, using the lower part of the engine's pull.","Waiting too long can run past useful power or safe RPM. The light itself adds no protection.","Shifting too early can drop the engine below its useful power or boost range.");
            Add("launchTarget|twoStepTarget","A higher launch target holds more engine speed before launch. The actual cut depends on the installed controller.","A lower launch target starts with less engine speed and stored rotating energy.","Launching at higher revs can create wheelspin, clutch heat and a harsher drivetrain load.","Too few revs can make the engine bog down or build boost slowly.");
            Add("awdFrontBias|frontWeight|awdfront","More of the configured torque share or static weight is toward the front axle. Torque allocation and weight are different things; live behavior also depends on the AWD hardware.","The balance moves toward the rear axle. Acceleration also moves weight rearward.","More front drive can overwhelm front tires as weight moves backward; extra front weight can leave less static load at the rear.","More rear drive can overwhelm rear tires; less front weight can reduce grip available to a front-driven car.");
            Add("awdMinimumFront|awdmin","The system must keep a larger minimum share of engine force at the front axle.","It can move more of the engine force toward the rear axle when needed.","The system has less freedom to move drive rearward when the front tires struggle for grip.","More force can be sent rearward, where the rear tires may become the grip limit.");
            Add("awdMaximumFront|awdmax","The system is allowed to send a larger share of engine force to the front axle. It does not always use that maximum.","The maximum allowed front share is lower, leaving more drive at the rear.","The front tires may receive more load than they can use when the controller reaches this limit.","The system has less freedom to help through the front axle if rear grip is poor.");
            Add("awdSecondary|awdPreload|awdsecondary","More secondary-axle involvement makes more drive available at the other axle, within the coupling's capacity.","Less involvement leaves more work to the primary axle.","A stronger coupling can load both branches more; it does not create extra tire grip.","The primary axle may spin before enough help arrives from the other axle.");
            Add("awdResponse|awdresponse","A longer response time brings in the other axle's drive more slowly.","A shorter time lets the coupling respond sooner to changing grip.","The primary axle can keep slipping longer before assistance builds.","A quicker coupling can transfer load more abruptly.");
            Add("awdSlipThreshold|awdthreshold","More primary-axle slip is allowed before on-demand AWD brings in the other axle.","The other axle is called in after a smaller amount of slip.","More wheelspin can occur before help arrives.","Earlier engagement may load the secondary branch more often; this does not increase tire grip.");
            Add("centerBias|bias","More torque can be directed to the side with more resistance, within this limited-slip differential's limit.","Less bias gives less help to the side with better grip when the other side slips.","A higher ratio still needs some resistance on the weaker side; it cannot guarantee drive through a disconnected branch.","On uneven grip, the weaker side can limit usable drive more strongly.");
            Add("centerPreload|preload","More baseline coupling force helps share drive even when one side has very little resistance.","Less baseline coupling allows the two sides to act more freely.","Extra coupling can send more load through the linked drivetrain; it cannot repair a broken branch.","A nearly unloaded or disconnected side may leave little useful drive at the other side.");
            Add("brakeG","A higher brake rating can produce stronger stopping force, until the tires' grip becomes the limit.","A lower brake rating means less available stopping force. Brake failure does not stop the engine running.",null,"Stopping distances can grow; tire grip is still a separate limit.");
            Add("wheelRadius|wheelDiameter|gearSpeed|cvtSpeed","A taller tire or higher theoretical redline speed covers more road distance at the same engine revs. Tire radius includes the sidewall, not just the rim.","A shorter tire or lower redline speed gives more engine revs per road speed and can improve leverage at launch.","Taller effective gearing can weaken launch. Larger tires can also add rotating load. A theoretical speed does not guarantee the engine can reach it.","The engine hits its RPM limit at a lower road speed and may need more shifts.");
            Add("wheelWidth","A wider modeled tire can improve available contact grip, with pressure and axle load still important. This number is relative width, not millimeters.","A narrower tire can reduce assembly mass but provides less width-based grip.","Greater width can add tire mass and rotating load; compare the resulting grip and inertia together.","Reduced contact grip may increase wheelspin.");
            Add("tirePressure","More pressure makes the tire firmer. Grip and life depend on staying near the setup's suitable pressure, not simply maximizing it.","Less pressure makes the tire softer; lowering it too far also hurts grip and life.","Too much pressure can reduce modeled grip and speed up tire wear.","Too little pressure can also reduce grip and speed up wear.");
            Add("wheelMass|vehicleMass|tuningWeight|effectiveMass|chassisMass|installedMass|dryInstalledMass|driverMass|payloadMass|mass|massscale","A heavier car needs more force to pick up speed. Heavier wheels also take more effort to spin, so they can slow acceleration more than the same weight elsewhere.","A lighter car picks up speed more easily. Where that weight sits still affects which tires have enough grip to put the power down.","Extra weight can slow acceleration and put more load on tires. Any added grip may not make up for the slower acceleration.","Removing mass can change axle loading and grip; compare balance as well as total weight.");
            Add("wheelInertia","The wheels take more effort to spin up or slow down, leaving less engine effort to move the car forward.","The wheels spin up and slow down more easily. This describes how hard they are to spin, rather than how much the whole car weighs.","Extra rotating load can slow acceleration and make the engine bog under a difficult launch.","Lighter rotating load changes how quickly wheel speed responds; available grip still limits acceleration.");
            Add("tireGrip|grip|frontLeftGrip|frontRightGrip|rearLeftGrip|rearRightGrip","More friction lets the contact patch carry more driving or braking force before sliding. Surface factors describe the road, not a tire upgrade.","Less friction makes it easier for the tire to slide under the same force.","Better grip can pass more load to the drivetrain. A grippier compound is not automatically longer-lived.","More of the engine's force may be lost to wheelspin, and braking grip can fall.");
            Add("tireHealth|componentCondition|tuningCondition|health|oilCondition|oilConditionClutch","A higher condition percentage means less wear or aging. Health is separate from a stored fault, leak or deposit problem.","Lower condition means more wear or aging and can reduce the affected component's performance before it fails.",null,"Performance or protection can be reduced and failures become more likely. Inspect individual parts and faults, not just the lowest percentage.");
            Add("rollingLife|rollinglife|slidingLife|slidinglife|life|servicelife","A larger life budget tolerates more equal use before wearing out. Reference mileage and sliding-work budgets are not a promise of remaining distance.","A smaller budget wears out sooner under the same loads, heat and driving behavior.",null,"Replacement may be needed sooner. More grip and more lifespan are separate properties.");
            Add("fuelMass|fuelLitres","More fuel gives more running time but also adds weight, even when fuel-consumption assistance is enabled.","Less fuel lightens the car but leaves less range before refueling.","The additional fuel adds mass and can slow acceleration.","The car can run out of fuel sooner.");
            Add("frontLoad|rearLoad","More resting force on this axle can increase its available tire force, but tire grip does not rise perfectly in proportion to load.","Less load gives that axle less force to work with. Live acceleration also transfers weight between axles.","If the added load comes from extra weight, the car is also harder to accelerate; compare total mass.","A driven axle with less load may spin more easily.");
            Add("cgPosition|payloadPosition","A larger distance from the front axle places the balance or payload farther toward the rear.","A smaller distance places it farther forward. Payload placement only matters when payload is present.","Rearward weight can reduce the grip available to front-driven tires.","Forward weight can reduce the load available to rear-driven tires.");
            Add("cgHeight|payloadHeight","A higher weight position causes more weight to transfer rearward during acceleration.","A lower position reduces that transfer. Payload height only matters when payload is present.","Front tires can lose more load during launch, which can hurt front-wheel drive grip.","Rear-wheel drive may get less extra rear load during launch.");
            Add("wheelbase","A longer distance between axles reduces weight transfer for the same mass, height and acceleration.","A shorter distance increases that transfer. Wheelbase is chassis geometry, not a standalone speed upgrade.","Rear-driven tires may gain less extra launch load.","Front-driven tires may lose more launch load.");
            Add("dragArea","The car has to push harder through the air, especially at high speed. This rating includes both its shape and how much area faces the air.","A lower drag area reduces that air resistance.","More power is spent pushing through air, reducing high-speed acceleration.",null);
            Add("rollingResistance","More rolling resistance uses more force simply to roll the tires, separate from air drag or wheelspin.","Less rolling resistance leaves more force available to accelerate the car.","Acceleration and fuel efficiency can worsen.",null);
            Add("drivetrainEfficiency","A larger share of engine power survives normal drivetrain losses. Additional live clutch or converter slip still loses power.","More engine power is lost before reaching the wheels.",null,"Less power reaches the tires despite unchanged engine dyno figures.");
            Add("flywheelMass|flywheelInertia|engineInertia|inertia","More rotating resistance stores more energy at the same revs. RPM changes more slowly, including falling more slowly in neutral.","Less rotating resistance lets the engine gain and lose revs faster, including between shifts.","The engine takes more work to rev up and can synchronize more slowly during a shift.","There is less stored energy to help engagement; a difficult launch can bog more easily and revs fall faster while disconnected.");
            Add("coolingTransfer|transfer|radiatorRejection|radiator|oilcooling","More heat can move out of the engine or oil and through the cooling system. Radiator ratings are heat removed per degree above outside temperature, before live airflow.","Less heat is removed, so heavy use raises temperatures faster. Fluid quantity and condition still matter.",null,"Sustained load is more likely to overheat the engine or oil.");
            Add("tankCapacity|oilCapacity|coolantCapacity|fluidcapacity|clutch-oil","The system has room for more liquid. A larger quantity can give more running range or thermal reserve, depending on the liquid.","There is room for less liquid, so there is less available range or thermal reserve.","Filling the extra space adds weight. Buying larger hardware does not automatically refill it.","A smaller capacity leaves less margin before fuel runs out or fluids become too low.");
            Add("fuelDensity","Each liter of fuel weighs more; this is a fuel property used in mass and consumption calculations.","Each liter weighs less. Density alone does not say which fuel makes more power.","The same tank volume adds more weight.","The same fuel mass represents more liters; compare consumption separately.");
            Add("idleFuelRate|fuelEfficiency","More fuel is used for the same idle time or energy output. Specific consumption means fuel used per unit of engine work, so a higher number is worse efficiency.","Less fuel is used for the same idle time or engine work. Live use also changes with load, wear and difficulty settings.","Fuel runs out sooner and refueling costs more for equal use.",null);
            Add("oilLitres|oil","More oil, up to the system's capacity, gives lubrication and cooling more reserve. Wet-clutch oil is a separate bath from engine oil.","Less oil leaves less reserve; going below the required level reduces protection or clutch cooling.","Extra oil adds weight. Topping up does not repair leaks or renew all old oil.","Low oil can reduce pressure or clutch capacity and cause heat, wear or damage.");
            Add("oilMinimum|fluidminimum","The oil pickup needs more liquid to remain reliable under the modeled loads.","The pickup can remain reliable with less liquid, although condition and acceleration still matter.","A higher minimum gives less margin before the current fill becomes unsafe.","A lower minimum is not a reason to ignore oil condition, leaks or acceleration-induced loss of supply.");
            Add("oilTemperature|temperature","Higher stored temperature means the fluid, part or tire was hotter when captured. Each has a useful temperature range.","Lower stored temperature means it was cooler. Cold tires and cold oil are not automatically at their best.","Too much heat can reduce grip, protection or component life; compare the part's temperature limits.","Too cold can reduce tire grip or oil performance. Race-start thermal assistance is applied separately.");
            Add("oilPressure","Higher retained oil pressure means a stronger recorded oil supply pressure, not a live reading while the engine is stopped.","Lower retained pressure can mean the recorded supply was weak; engine speed, oil quantity and faults matter.","A higher stored reading alone does not guarantee healthy lubrication on the next run.","Insufficient running pressure can damage the engine; inspect oil supply and pump condition.");
            Add("coolantLitres","More coolant, within capacity, gives the circuit more heat-carrying reserve.","Less coolant leaves less reserve before cooling becomes ineffective.","Extra coolant adds weight. Top-up does not reseal a leak or repair a radiator.","A low level can make temperatures rise and cause overheating.");
            Add("coolingCap|cappressure","A higher cap pressure lets the coolant resist boiling to a higher temperature.","A lower cap pressure allows earlier boiling and venting.","More pressure can increase leakage through damaged cooling hardware.","Earlier boiling can vent coolant and leave less liquid for the next run.");
            Add("oilBurned|oilLost|coolantLost","A larger total means more liquid has already been consumed, leaked or vented. This is past loss, not a current leak rate.","A smaller total means less recorded loss, not proof that every seal or component is healthy.","The recorded loss calls for checking present levels and its cause; topping up alone may not fix it.","Lower recorded loss does not rule out an existing fault.");
            Add("componentCount","More component packs are fitted. Individual pistons, valves and tire corners have their own condition within those packs.","Fewer packs are fitted. Some optional parts can be removed, while required missing hardware can block operation.","More fitted parts can add mass and maintenance; the count itself adds no power.","Check required hardware: missing parts may stop combustion, drive or braking.");
            Add("deposits","More dirt or residue can restrict the affected filter, airflow or fuel delivery.","Less buildup lets the component work closer to its clean condition.","Performance or protection may fall; clean or replace the affected component where supported.",null);
            Add("leak","A larger leak fault can lose more liquid or weaken the affected air/fuel system.","A smaller fault loses less through that component. Remaining leaks can still matter.","Top-ups may be used up sooner and cooling, lubrication or engine output can suffer.",null);
            Add("adjustment","A larger adjustment error means the mechanism is farther from its intended clearance or timing.","A smaller error means it is closer to its intended setting. This is a service fault, not the saved tune.","Poor adjustment can reduce running quality or damage matching parts; use the appropriate service action.",null);
            Add("work|distance","More accumulated sliding work or traveled distance records greater past use of this owned component.","Less accumulated use means less recorded history; current condition and faults still decide how well it works.","More use can mean less life left; check current health rather than treating the counter as remaining lifespan.","A low usage counter does not guarantee a healthy component.");
            Add("severity","A larger individual fault has a stronger effect on its cylinder, valve or other element.","A smaller fault has a weaker effect, but may still need service.","Running quality or protection can worsen even while other cylinders still work.",null);
            Add("heat","A higher heat-tolerance rating lets this part withstand hotter operation before modeled thermal damage accumulates.","A lower tolerance leaves less headroom for heavy use.","Tolerance is not cooling ability; the part can still overheat or fail under other loads.","The same sustained use may reach the damage range sooner.");
            Add("plates","More friction plates provide a different complete clutch assembly. Count alone does not specify its transferable torque.","Fewer plates describe a different assembly, not individual plate health.","Changing plate count requires matching whole hardware; compare actual capacity and mass.","Check complete-assembly capacity; fewer plates cannot be assumed sufficient for the same load.");
            Add("thermalmass","More heat energy is needed to raise the coolant temperature by one degree, slowing temperature changes.","The coolant temperature changes more quickly for the same added or removed heat.","The stored heat can also take longer to cool away; thermal reserve does not replace heat rejection.","Temperature can rise faster under heavy load.");
            Add("crownvolume","A more positive piston volume means a deeper dish, which lowers compression. Negative values describe a raised dome.","A lower or more negative value means less dish or more dome, which raises compression.","Reduced compression can weaken response; check effective compression on the whole engine.","Increased compression can raise petrol knock risk under boost; check valve clearance too.");
            Add("powerlimit","The fuel or ignition system can support a higher power demand before becoming a bottleneck.","It supports less demand before limiting engine output.","Unused capacity creates no horsepower by itself.","The system may cap power if the engine asks for more than it supports.");
            Add("injectorcylinders","The controller can support a larger compatible engine's cylinder count. This is calibration support, not physical injector count.","The controller supports fewer cylinders.","Extra supported cylinders add no power to the current engine and do not unlock unrelated controls.","A controller may no longer support the engine's actual cylinder count.");
            Add("idlecontrol","Stronger injection idle control helps hold idle steady while retaining the cam's natural roughness.","Weaker control allows more idle variation.","This does not repair worn or faulty engine hardware.","Idle may be less steady, especially with a rough cam or cold start.");
            Add("mixturevariation","More fuel-metering variation makes throttle transitions less consistent.","Less variation makes mixture transitions smoother; it is not a direct power multiplier.","The engine can stumble more during throttle changes.",null);
            Add("airflow","Better head or intake breathing can increase the engine's pulling force across the modeled power curve, within fuel and ignition limits.","More restricted breathing can reduce engine output.","Extra output can raise heat, fuel use and clutch or tire load.","Restricted airflow can limit power even with stronger internals.");
            Add("tireoptimal","This compound reaches its best grip at a higher tire temperature.","Its preferred temperature is lower, so less warming may be needed.","More warm-up may be needed before launch; colder-than-ideal tires can have less grip.","The tire can move above its ideal temperature sooner during a hot burnout or sustained slip.");
            Add("valvetrainrpm","Springs or other valve-control hardware can control motion at higher revs. For a cam, this is the control rating it requires from its springs.","Control hardware has a lower safe-speed rating, or the cam asks less of its springs.","A cam with a higher requirement needs matching springs; a stronger spring rating alone creates no power.","Lower-rated control hardware can lose valve control if engine speed exceeds its rating.");
            Add("camcontrolrequirement","This cam needs springs capable of controlling valve movement at a higher speed.","This cam needs less high-speed control from its springs. This is a requirement, not the engine's redline.","The fitted springs may no longer be strong enough for the cam's requirement; check their control rating.",null);
            Add("filtercapacity","The filter can handle more contamination before buildup harms its effectiveness.","It has less room to handle contamination under the same use.","The rating does not clean existing deposits or renew old oil.","Service may be needed sooner to retain protection.");
            Add("baffling","Better oil-pan barriers help keep oil around the pickup during acceleration.","Oil moves away from the pickup more easily under acceleration.","Baffling cannot replace missing oil or fix a failed pump.","Low oil plus hard acceleration can interrupt lubrication and damage the engine.");
            Add("pumpflow","The pump can circulate more fluid when supply, condition and restrictions permit.","Less fluid can circulate under the same demand.","Extra capability cannot make up for an empty reservoir or a blocked system.","Cooling or oil supply can become insufficient under heavy demand.");
            Add("quarterTime","A longer quarter-mile time means the copied test run took longer to finish.","A shorter time means a quicker copied run under the same test rules. Driver choices in a real race can differ.","The compared build finishes more slowly in this test.",null);
            Add("trapSpeed","A higher final probe speed means the copied test ended at a greater speed. Only a completed pass reaches the finish distance.","A lower final speed can indicate less acceleration, but an incomplete run ends at a different distance.","Higher finishing speed alone does not guarantee a quicker pass; check completion and elapsed time.","A completed pass at lower speed generally has less finishing pace; check whether the probe actually completed.");
            Add("maxWheelSlip","More measured tire slip means wheel rotation differs more from road travel in the copied driving test.","Less measured slip means the tires stayed closer to road speed. Some slip is normal when using available grip.","Excess spin wastes acceleration and heats or wears tires.","Less slip alone does not guarantee speed; a weak engine can also produce little spin.");
            Add("maxClutchSlip","A larger measured RPM gap means the engine and gearbox were turning at more different speeds during the copied test.","A smaller gap means the clutch kept their speeds closer together.","Excess sustained slip loses wheel power and builds clutch heat and wear; brief shift slip can be normal.","Closer coupling can pass more load to tires or weaker drivetrain parts; it is not extra engine power.");
            Add("warningCount","More inspection warnings mean more issues or limits deserve attention. Their severity matters more than count alone.","Fewer warnings mean fewer reported concerns, not a guarantee that abuse cannot break the car.","Review the warnings for causes and suggested fixes; do not treat them as an automatic race result.","Remaining critical warnings still matter, even with a lower total.");
            Add("attenuation","More sound attenuation makes this exhaust section quieter before its active amount is applied.","Less attenuation leaves a louder exhaust sound. This setting changes sound, not engine power.","The exhaust may be harder to hear.","The exhaust may be louder than desired; no power gain is implied.");
            Add("amount","This exhaust element contributes more strongly to the sound filtering for its type.","It contributes less strongly, moving the sound closer to the unfiltered path.","Stronger filtering can soften or reduce the sound, depending on the section.","Reduced filtering can sound louder or harsher; it does not create horsepower.");
            Add("cutoff","A higher cutoff lets more high-frequency sound through the exhaust section, making it brighter.","A lower cutoff removes more high-frequency detail, making it duller or deeper.","Extra high-frequency content can sound harsh.","Too much filtering can make the engine sound muffled.");
            Add("pulse","More pulse smoothing blends individual combustion beats together.","Less smoothing leaves the individual beats more raw and distinct.","Too much smoothing can hide the engine's character.","Sharper pulses can sound harsher.");
            Add("resonance","The exhaust emphasis or dip is centered on a higher sound frequency.","It is centered on a lower frequency. This shifts tone rather than overall power or loudness.","The emphasis may become more piercing, depending on gain and width.","Low-frequency emphasis can make the sound boomy, depending on gain and width.");
            Add("gain","A higher value boosts this sound band more, or cuts it less if the value is negative.","A lower value reduces this band more, or boosts it less.","A boosted band can become too prominent or harsh.","A stronger cut can remove useful engine character.");
            Add("q","A higher Q focuses the sound boost or cut on a narrower band of frequencies.","A lower Q spreads it over a wider band.","A narrow boost can produce an overly ringing tone.","A broad cut or boost can change more of the engine's sound than intended.");
            Add("shiftLanding","The engine lands at higher revs when the next gear engages, using the calculated shift point and ratios.","The engine lands at lower revs after that shift.","Closely spaced gears can keep the engine high in its range but require more shifts over a given speed gain.","A large RPM drop can put the engine below its useful pull or boost range.");
        }
        internal static Directions Find(string id)
        {
            if(id==null)return null;
            if(id.Contains(":rimMass:"))id="wheelMass";
            else if(id=="part:Clutch:oilCondition")id="oilConditionClutch";
            else if(id=="part:Camshaft:rating:valvetrainrpm")id="camcontrolrequirement";
            else if(id.StartsWith("part:",StringComparison.Ordinal)||id.StartsWith("exhaust:",StringComparison.Ordinal)||id.StartsWith("axle:",StringComparison.Ordinal))id=id.Substring(id.LastIndexOf(':')+1);
            else if(id.IndexOf(':')>=0)id=id.Substring(0,id.IndexOf(':'));
            return entries.TryGetValue(id,out var value)?value:null;
        }
        internal static string Explain(NativeStatDefinition definition,NativeStatsSnapshot current,NativeStatsSnapshot proposed)
        {
            var directions=Find(definition.Id);
            if(directions==null)return definition.Explanation(current); // Unrecognized extension retains its authored help.
            string text="More: "+directions.More+"\n\nLess: "+directions.Less;
            if(proposed==null)return text;
            var a=definition.Number(current);var b=definition.Number(proposed);string drawback;
            if(!a.HasValue||!b.HasValue)drawback="This value is unavailable on one or both builds, so a higher/lower effect cannot be established. Check fitted hardware and completed test results.";
            else if(Math.Abs(b.Value-a.Value)<.00001)drawback="This stat is unchanged. It adds no new drawback to this comparison; other changed stats can still matter.";
            else {
                bool higher=b.Value>a.Value;
                string risk=higher?directions.HigherDrawback:directions.LowerDrawback;
                drawback="The compared value is "+(higher?"higher. ":"lower. ")+(risk??"There is no direct drawback from this change alone. Check other changed stats and build warnings.");
            }
            return text+"\n\nDrawbacks in this comparison: "+drawback;
        }
    }
}

// Frozen NativePartComparisons.cs
namespace DragLab.Runtime.LegacyInspectionStats
{
    internal static partial class NativeStatCatalog
    {
        // Explicit potential effects for every category. Changed values alone must never admit unrelated rows.
        static readonly Dictionary<PartCategory,HashSet<string>> influence=CreateInfluence();
        static Dictionary<PartCategory,HashSet<string>> CreateInfluence()
        {
            var map=Enum.GetValues(typeof(PartCategory)).Cast<PartCategory>().ToDictionary(c=>c,c=>new HashSet<string>(new[]{"vehicleMass","tuningWeight","installedMass","dryInstalledMass","cgPosition","cgHeight","frontWeight","frontLoad","rearLoad","warningCount","buildStatus","probeStatus","quarterTime","trapSpeed","maxWheelSlip","maxClutchSlip"}));
            void Add(string ids,params PartCategory[] categories){foreach(var c in categories)foreach(string id in ids.Split('|'))map[c].Add(id);}
            foreach(var c in map.Keys.Where(PartSemantics.Wears).ToArray())Add("tuningCondition",c);
            Add("peakHp|hpRpm|peakTorque|torqueRpm|tuningHp|tuningTorque",PartCategory.Pistons,PartCategory.Rods,PartCategory.Crankshaft,PartCategory.HeadIntake,PartCategory.FuelSystem,PartCategory.Ignition,PartCategory.SparkPlugs,PartCategory.GlowPlugs,PartCategory.Controls,PartCategory.Induction,PartCategory.Exhaust,PartCategory.Camshaft,PartCategory.ValveSprings,PartCategory.Valves,PartCategory.Followers,PartCategory.TimingDrive,PartCategory.PistonRings,PartCategory.CylinderBlock,PartCategory.Bearings,PartCategory.ValveSeals,PartCategory.Cooling,PartCategory.OilPump,PartCategory.OilFilter,PartCategory.CoolantPump,PartCategory.CoolingCap,PartCategory.CoolingHoses,PartCategory.OilCooler);
            Add("cylinders|engineLayout|displacement|bore|valvesPerCylinder|idleRpm|redlineRpm|fueling",PartCategory.CylinderBlock);
            Add("fueling|idleRpm",PartCategory.FuelSystem,PartCategory.Controls);Add("idleRpm",PartCategory.Camshaft);
            Add("safeOperatingRpm|rpmLimitPart|limiterRpm|engineTorqueHeadroom|torqueLimitPart",PartCategory.Pistons,PartCategory.Rods,PartCategory.Crankshaft,PartCategory.CylinderBlock);
            Add("safeOperatingRpm|rpmLimitPart",PartCategory.Camshaft,PartCategory.ValveSprings,PartCategory.Valves,PartCategory.Followers,PartCategory.TimingDrive,PartCategory.CylinderBlock);
            Add("limiterStyle|limiterRpm|limiterCut",PartCategory.RevLimiter,PartCategory.Controls);
            Add("camLift|camDuration|camOverlap|camSeparation|camTiming|valveClearance",PartCategory.Camshaft);Add("springTravel",PartCategory.ValveSprings);Add("camTiming|valveClearance",PartCategory.TimingDrive,PartCategory.Followers);
            Add("compression|crown|valveClearance",PartCategory.Pistons);Add("compression|valveClearance",PartCategory.CylinderBlock,PartCategory.HeadIntake);
            Add("boostSetting|inductionType|turboCount|superchargerCount|boostBar|turboSize|turboSpool|pulleyRatio|blowOffValve|intercooler|turboFlow|turboEfficiency|blowerFlow|blowerEfficiency|boostLimit",PartCategory.Induction);
            Add("exhaustPath",PartCategory.Exhaust);
            Add("transmission|downshiftProtection|finalDrive|shiftSeconds|shiftRetention|clutchType|clutchCapacity|converterStall|converterMultiply|converterLock|cvtMinimum|cvtMaximum|cvtTarget|gearRatio|gearSpeed|shiftLanding|cvtSpeed",PartCategory.Gearbox);
            Add("clutchType|clutchCapacity|shiftSeconds",PartCategory.Clutch);Add("flywheelMass|flywheelInertia|engineInertia",PartCategory.Flywheel);Add("engineInertia",PartCategory.CylinderBlock);
            Add("awdMode|awdFrontBias|awdPrimary|awdMinimumFront|awdMaximumFront|awdSecondary|awdResponse|awdPreload|awdSlipThreshold|awdIsolation|centerSpeedRatio|centerBias|centerPreload|gearSpeed|cvtSpeed",PartCategory.Differential,PartCategory.TransferCase);
            Add("frontDifferential|rearDifferential",PartCategory.Differential);
            Add("frontDifferential",PartCategory.FrontDifferential);Add("rearDifferential",PartCategory.RearDifferential);
            Add("wheelRadius|wheelDiameter|wheelMass|wheelInertia|effectiveMass|wheelWidth|tirePressure|gearSpeed|cvtSpeed",PartCategory.Wheels,PartCategory.Tires);
            Add("tireCompound|tireGrip|tireHealth|rollingLife|slidingLife",PartCategory.Tires);
            Add("brakeG",PartCategory.Brakes);
            Add("chassisMass",PartCategory.Body);
            Add("coolingTransfer|radiatorRejection",PartCategory.Cooling,PartCategory.CoolantPump);
            Add("coolantCapacity",PartCategory.Cooling);Add("coolingCap",PartCategory.CoolingCap);
            Add("oilCapacity|oilMinimum",PartCategory.OilPan,PartCategory.CylinderBlock);
            Add("fuelDensity|fuelLitres|tankCapacity",PartCategory.FuelSystem,PartCategory.CylinderBlock);
            Add("launchTarget|twoStepEnabled|twoStepTarget|twoStepStyle|preloadEnabled|antiLagEnabled",PartCategory.TwoStep,PartCategory.Controls);
            Add("shiftLight|shiftLightTarget",PartCategory.ShiftLight);Add("shiftTarget",PartCategory.Gearbox,PartCategory.Pistons,PartCategory.Rods,PartCategory.Crankshaft,PartCategory.CylinderBlock);
            return map;
        }
        internal static bool CanAffect(PartCategory category,string id)
        {
            if(id.StartsWith("warning:",StringComparison.Ordinal))return true;
            if(id.StartsWith("axle:",StringComparison.Ordinal))return category==PartCategory.Wheels||category==PartCategory.Tires;
            if(id.StartsWith("exhaust:",StringComparison.Ordinal))return category==PartCategory.Exhaust;
            string key=id.Contains(":")?id.Substring(0,id.IndexOf(':')):id;
            return influence.TryGetValue(category,out var rows)&&rows.Contains(key);
        }
        internal static IReadOnlyList<NativeStatGroup> PartSpecific(CarInspection current,CarInspection proposed,IEnumerable<PartCategory> categories)
        {
            var selected=new HashSet<string>(categories.Select(c=>"part:"+c));
            var own=Components(current,proposed).Children.Where(g=>selected.Contains(g.Id)).Select(g=>{
                var category=(PartCategory)Enum.Parse(typeof(PartCategory),g.Id.Substring(5));
                return new NativeStatGroup(g.Id,g.Title,g.Definitions.Concat(SavedTuneRows.Where(d=>CanAffect(category,d.Id))).ToArray()){Children=g.Children};
            }).ToArray();
            if(own.Length==1)return new[]{new NativeStatGroup("PartChanges","Part changes",own[0].Definitions.ToArray()){InitiallyCollapsed=false,Children=own[0].Children}};
            return new[]{new NativeStatGroup("PartChanges","Part changes"){InitiallyCollapsed=false,Children=Array.AsReadOnly(own)}};
        }
        internal static IReadOnlyList<NativeStatGroup> PartEffects(CarInspection current,CarInspection proposed,IEnumerable<PartCategory> categories)
        {
            var set=categories.Distinct().ToArray();
            NativeStatGroup Filter(NativeStatGroup group){
                if(group.Id=="Components")return null; // Actual selected hardware/members belong in Part changes.
                var rows=group.Definitions.Where(d=>set.Any(c=>CanAffect(c,d.Id)&&!(current.source.build.spec.drive==DriveType.AWD&&c==PartCategory.Differential&&(d.Id=="frontDifferential"||d.Id=="rearDifferential")))).ToArray();
                var children=group.Children.Select(Filter).Where(g=>g!=null).ToArray();
                return rows.Length==0&&children.Length==0?null:new NativeStatGroup(group.Id=="Performance"?"PartPerformance":group.Id,group.Title,rows){InitiallyCollapsed=true,Children=Array.AsReadOnly(children)};
            }
            return Groups(current,proposed).Select(Filter).Where(g=>g!=null).ToArray();
        }
        internal static NativeStatGroup PartSummary(CarInspection current,CarInspection proposed,IEnumerable<PartCategory> categories)
        {
            var set=categories.ToArray();
            return new NativeStatGroup("BuildEffects","Build effects",TuningSummary().Definitions.Where(d=>set.Any(c=>CanAffect(c,d.Id))).ToArray());
        }
    }
}

namespace DragLab.Runtime.LegacyInspectionStats
{
    internal static class LegacyPartFailure
    {
        internal static bool Failed(PartInstance part) { return part.condition.tires!=null&&part.condition.tires.Length==4?TireDynamics.AnyFailed(part.condition):part.condition.failed||part.condition.health<=0; }
    }
}
#endif
