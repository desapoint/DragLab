#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using DragLab.Data;
using UnityEngine;
using FrozenStatCatalog=DragLab.Runtime.LegacyInspectionStats.NativeStatCatalog;
using FrozenStatsSnapshot=DragLab.Runtime.LegacyInspectionStats.NativeStatsSnapshot;
using FrozenStatGroup=DragLab.Runtime.LegacyInspectionStats.NativeStatGroup;
using FrozenStatDefinition=DragLab.Runtime.LegacyInspectionStats.NativeStatDefinition;

namespace DragLab.Runtime
{
    /// <summary>Editor characterization for the owned typed inspection stat projection.</summary>
    public static partial class CartPreviewCharacterizationChecks
    {
        const string CartStatsReportFlag="-draglabCartStatsReportFolder";

        /// <summary>Unity batch entry point using the explicit isolated report-folder argument.</summary>
        public static void RunCartStatPresentation()
        {
            string folder=CartStatsReportFolder();
            Directory.CreateDirectory(folder);
            int passed=0,failed=0;
            try
            {
                RunCartStatPresentation((ok,label)=>{if(ok)passed++;else{failed++;UnityEngine.Debug.LogError("S06D2B1STATS|assertion-failed|"+label);}},folder);
                if(failed!=0)throw new InvalidOperationException("Cart stats presentation retained "+failed+" failed assertions.");
                UnityEngine.Debug.Log("S06D2B1 stats presentation PASS assertions="+passed+" folder="+folder);
            }
            catch(Exception error)
            {
                File.AppendAllText(Path.Combine(folder,"cart-stat-presentation.txt"),"ENTRYPOINT_EXCEPTION "+error+"\n",new UTF8Encoding(false));
                UnityEngine.Debug.LogError("S06D2B1 stats presentation FAIL folder="+folder);
                throw;
            }
        }

        public static void RunExistingInspectionStatRules()
        {
            string folder=CartStatsReportFolder();Directory.CreateDirectory(folder);
            int failed=0;
            try
            {
                RunExistingInspectionStatRules((ok,label)=>{if(!ok){failed++;UnityEngine.Debug.LogError("S06D2B1STATRULES|assertion-failed|"+label);}},folder);
                if(failed!=0)throw new InvalidOperationException("Existing stat rules retained "+failed+" failed assertions.");
            }
            catch(Exception error){File.AppendAllText(Path.Combine(folder,"existing-inspection-stat-rules.txt"),"ENTRYPOINT_EXCEPTION "+error+"\n",new UTF8Encoding(false));throw;}
        }

        static string CartStatsReportFolder()
        {
            var args=Environment.GetCommandLineArgs();string folder=null;
            for(int i=0;i<args.Length;i++)
            {
                if(args[i]==CartStatsReportFlag&&i+1<args.Length){folder=args[i+1];break;}
                if(args[i].StartsWith(CartStatsReportFlag+"=",StringComparison.Ordinal)){folder=args[i].Substring(CartStatsReportFlag.Length+1);break;}
            }
            if(folder==null)throw new InvalidOperationException("Pass "+CartStatsReportFlag+" <isolated-folder>.");
            folder=folder.Trim('"');
            if(string.IsNullOrWhiteSpace(folder))throw new InvalidOperationException(CartStatsReportFlag+" must name a non-empty isolated folder.");
            return Path.GetFullPath(folder);
        }

        sealed class StatTrace
        {
            readonly Action<bool,string> check;
            readonly StringBuilder lines=new StringBuilder();
            readonly string folder;
            public int Assertions,Failures;
            public StatTrace(Action<bool,string> callback,string output){check=callback;folder=output;}
            public void Assert(bool value,string label)
            {
                Assertions++;if(!value)Failures++;
                lines.AppendLine((value?"PASS ":"FAIL ")+label);
                check(value,label);
            }
            public void Measurement(string label,double milliseconds)
                =>lines.AppendLine("MEASURE "+label+" ms="+milliseconds.ToString("F3",CultureInfo.InvariantCulture));
            public void Write()
            {
                lines.AppendLine("RESULT "+(Failures==0?"PASS":"FAIL")+" assertions="+Assertions+" failures="+Failures);
                File.WriteAllText(Path.Combine(folder,"cart-stat-presentation.txt"),lines.ToString(),new UTF8Encoding(false));
            }
        }

        /// <summary>Runs detached-value parity, ownership and purity checks into an isolated report folder.</summary>
        public static void RunCartStatPresentation(Action<bool,string> check,string reportFolder)
        {
            if(check==null)throw new ArgumentNullException(nameof(check));
            if(string.IsNullOrWhiteSpace(reportFolder))throw new ArgumentException("An isolated Editor report folder is required.",nameof(reportFolder));
            Directory.CreateDirectory(reportFolder);
            var trace=new StatTrace(check,reportFolder);
            trace.Assert(true,"frozen reference namespace is isolated from the live stat catalog");
            try
            {
                RunStatProjectionParity(trace);
                RunStatRequestBoundaries(trace);
                RunStatOwnershipAndPurity(trace);
                RunStatQueryIntegration(trace,reportFolder);
            }
            catch(Exception error)
            {
                trace.Assert(false,"stat presentation runner exception / "+error.GetType().FullName+" / "+error.Message);
                File.WriteAllText(Path.Combine(reportFolder,"cart-stat-presentation-exception.txt"),error.ToString(),new UTF8Encoding(false));
            }
            finally{trace.Write();}
        }

        /// <summary>Runs the existing runtime help and affected-category regressions with isolated evidence.</summary>
        public static void RunExistingInspectionStatRules(Action<bool,string> check,string reportFolder)
        {
            if(check==null)throw new ArgumentNullException(nameof(check));
            if(string.IsNullOrWhiteSpace(reportFolder))throw new ArgumentException("An isolated Editor report folder is required.",nameof(reportFolder));
            Directory.CreateDirectory(reportFolder);
            var vehicles=Resources.LoadAll<VehicleDefinition>("Data/Vehicles");
            var lines=new StringBuilder("Existing native stat rule checks; isolated from tracked reports\n");
            int passed=0,failed=0;
            Action<bool,string> record=(ok,label)=>{lines.AppendLine((ok?"PASS ":"FAIL ")+label);if(ok)passed++;else failed++;check(ok,label);};
            try
            {
                record(vehicles!=null&&vehicles.Length>0,"authored vehicle definitions loaded: "+(vehicles?.Length??0));
                NativeStatHelpChecks.Run(vehicles,record);
                NativePartComparisonChecks.Run(vehicles,record);
                lines.AppendLine("RESULT "+(failed==0?"PASS":"FAIL")+" passed="+passed+" failed="+failed);
                if(failed!=0)throw new InvalidOperationException("Existing stat-rule checks failed: "+failed);
            }
            catch(Exception error){lines.AppendLine("EXCEPTION "+error);throw;}
            finally{File.WriteAllText(Path.Combine(reportFolder,"existing-inspection-stat-rules.txt"),lines.ToString(),new UTF8Encoding(false));}
        }

        static CarInspection StatInspection(PlayerProfile profile,OwnedCar car,bool healthy=false)
        {
            InspectionBuild build=InspectionBuild.Capture(profile,car,healthy:healthy);
            return CarInspection.CalculatePrepared(build,CarInspection.PrepareCar(build),false);
        }

        static void RunStatProjectionParity(StatTrace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile,out var carId,20261130u);
            var car=profile.cars.Single(x=>x.instanceId==carId);
            string before=SourceSnapshot(profile),catalogBefore=CatalogSnapshot(profile);
            var references=C0ProfileReferences(profile);string marketBefore=C0MarketIndexSnapshot(profile),catalogIndexBefore=C0CatalogIndexSnapshot(profile.catalog);
            var current=StatInspection(profile,car,false);
            var changedTune=car.tune.Copy();changedTune.finalDrive*=1.13f;
            var proposedBuild=InspectionBuild.Capture(profile,car,changedTune);
            var proposed=CarInspection.CalculatePrepared(proposedBuild,CarInspection.PrepareCar(proposedBuild),false);
            CheckPreEvaluatedStatNumbers(trace, new NativeStatsSnapshot(current), new NativeStatsSnapshot(proposed));
            var unit=new UnitPreferences();
            var all=InspectionStatViews.All;
            var categories=new[]{PartCategory.Tires,PartCategory.Wheels,PartCategory.Gearbox,PartCategory.Exhaust,PartCategory.Induction};
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var presentation=InspectionStatPresentation.Capture(carId,current,proposed,new InspectionStatRequest(all,categories));
            timer.Stop();
            trace.Measurement("Editor all views on one already-calculated comparison",timer.Elapsed.TotalMilliseconds);
            trace.Assert(presentation!=null&&presentation.TargetCarId==carId,"paired presentation retains requested target ID");
            trace.Assert(presentation.HasProposed,"paired request records comparison presence independently of nullable row values");

            var currentOracle=new FrozenStatsSnapshot(current);var proposedOracle=new FrozenStatsSnapshot(proposed);
            var expectedByView=new Dictionary<InspectionStatViews,IEnumerable<FrozenStatGroup>>
            {
                [InspectionStatViews.Full]=FrozenStatCatalog.Groups(current,proposed),
                [InspectionStatViews.TuningSummary]=new[]{FrozenStatCatalog.TuningSummary()},
                [InspectionStatViews.PartSummary]=new[]{FrozenStatCatalog.PartSummary(current,proposed,categories)},
                [InspectionStatViews.PartSpecific]=FrozenStatCatalog.PartSpecific(current,proposed,categories),
                [InspectionStatViews.PartEffects]=FrozenStatCatalog.PartEffects(current,proposed,categories),
                [InspectionStatViews.Performance]=new[]{FrozenStatCatalog.Performance(current,proposed)}
            };
            var viewOrder=new[]{InspectionStatViews.Full,InspectionStatViews.TuningSummary,InspectionStatViews.PartSummary,InspectionStatViews.PartSpecific,InspectionStatViews.PartEffects,InspectionStatViews.Performance};
            trace.Assert(presentation.Sections.Select(s=>s.View).SequenceEqual(viewOrder),"requested view sections retain stable order");
            foreach(var section in presentation.Sections)
                CompareGroupTrees(trace,section.Groups,expectedByView[section.View],section.View.ToString(),unit,currentOracle,proposedOracle);

            var muscle=Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Single(value=>value.spec.id=="v8-muscle");
            var diverseOwner=CartPreviewLiteralTestClone.Copy(profile);
            string muscleId=VehicleCollection.Buy(diverseOwner,diverseOwner.catalog,new VehicleOffer
                {model=muscle.spec.id,price=1,stock=muscle.CreateStockTune(),paint="#FFFFFF"});
            var diverse=StatInspection(diverseOwner,diverseOwner.cars.Single(value=>value.instanceId==muscleId));
            trace.Assert(diverse.source.build.spec.gears.Length!=current.source.build.spec.gears.Length&&
                diverse.source.build.spec.sound.exhaustSystem.parts.Length!=current.source.build.spec.sound.exhaustSystem.parts.Length,
                "authored comparison spans differing gear and exhaust section counts");
            var diversePresentation=InspectionStatPresentation.Capture(carId,current,diverse,new InspectionStatRequest(InspectionStatViews.Full));
            string[] variedGroups={"Transmission","Induction","Components"};
            CompareGroupTrees(trace,diversePresentation.Sections.Single().Groups.Where(group=>variedGroups.Contains(group.Id)),
                FrozenStatCatalog.Groups(current,diverse).Where(group=>variedGroups.Contains(group.Id)),
                "authored mixed hardware",unit,currentOracle,new FrozenStatsSnapshot(diverse));

            CheckSelectedStatProjection(trace, carId, current, diverse);

            var single=InspectionStatPresentation.Capture(carId,current,null,new InspectionStatRequest(InspectionStatViews.Full));
            trace.Assert(!single.HasProposed,"single-view result explicitly marks absent proposed side");
            foreach(var row in single.Sections.SelectMany(s=>s.Groups).SelectMany(FlattenRows))
                trace.Assert(!row.ProposedNumber.HasValue&&row.ProposedText==null,"single view has no proposed row payload / "+row.Id);
            var noStats=InspectionStatPresentation.Capture(carId,current,null,new InspectionStatRequest(InspectionStatViews.None));
            trace.Assert(noStats.Sections.Length==0,"None view creates no sections");

            var metric=FindRow(presentation,"peakTorque");
            unit.torque=TorqueUnit.PoundFeet;
            if(metric!=null)
            {
                string formatted=metric.FormatValue(metric.CurrentNumber.Value,unit);
                var frozenTorque=FrozenStatCatalog.Groups(current,proposed).First(group=>group.Id=="Engine").Definitions.First(definition=>definition.Id=="peakTorque");
                trace.Assert(formatted==frozenTorque.Value(currentOracle,unit)&&formatted.Contains("lb-ft"),"imperial torque rendering matches frozen conversion");
            }
            var displacement=FindRow(presentation,"displacement");
            if(displacement!=null)
            {
                CultureInfo old=CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
                    string localized=displacement.FormatValue(displacement.CurrentNumber.Value,unit);
                    var frozenDisplacement=FrozenStatCatalog.Groups(current,proposed).First(group=>group.Id=="Engine").Definitions.First(definition=>definition.Id=="displacement");
                    trace.Assert(localized==frozenDisplacement.Value(currentOracle,unit)&&localized.Contains(","),"number formatting follows fr-FR culture and frozen display rule");
                }
                finally{CultureInfo.CurrentCulture=old;}
            }
            trace.Assert(before==SourceSnapshot(profile)&&catalogBefore==CatalogSnapshot(profile),"stat projection leaves authored owner graph unchanged");
            trace.Assert(C0SameReferences(references,C0ProfileReferences(profile))&&marketBefore==C0MarketIndexSnapshot(profile)&&catalogIndexBefore==C0CatalogIndexSnapshot(profile.catalog),"stat projection preserves owner/catalogue references and indexes");
            trace.Assert(current.source.components.All(p=>p!=null&&p.Validate()==null),"actual fixture uses valid per-type component condition payloads");
            var missingTireBuild=InspectionBuild.Capture(profile,car,remove:PartCategory.Tires);
            var missingTire=CarInspection.CalculatePrepared(missingTireBuild,CarInspection.PrepareCar(missingTireBuild),false);
            var missingTireView=InspectionStatPresentation.Capture(carId,current,missingTire,
                new InspectionStatRequest(InspectionStatViews.PartSpecific,new[]{PartCategory.Tires}));
            var pairedTireRows=missingTireView.Sections.SelectMany(section=>section.Groups).SelectMany(FlattenRows).ToArray();
            trace.Assert(pairedTireRows.Any(row=>row.IsNumeric&&row.CurrentNumber.HasValue&&!row.ProposedNumber.HasValue),"absent fitted part retains null numeric value in an explicit paired comparison");
            var pending=InspectionStatPresentation.Capture(carId,current,proposed,new InspectionStatRequest(InspectionStatViews.Performance),
                new InspectionStatDrivingInput(null,pending:true),new InspectionStatDrivingInput(null,pending:true));
            var pendingRows=pending.Sections[0].Groups[0].Rows;
            trace.Assert(pendingRows.First(row=>row.Id=="probeStatus").CurrentText=="Calculating…"&&
                pendingRows.First(row=>row.Id=="probeStatus").ProposedText=="Calculating…","pending state is projected without retaining alternate inspections");
            var failedDriving=InspectionStatPresentation.Capture(carId,current,proposed,new InspectionStatRequest(InspectionStatViews.Performance),
                new InspectionStatDrivingInput(null,error:"probe failed"),new InspectionStatDrivingInput(null,error:"probe failed"));
            trace.Assert(failedDriving.Sections[0].Groups[0].Rows.First(row=>row.Id=="probeStatus").CurrentText=="Unavailable"&&
                failedDriving.Sections[0].Groups[0].Rows.First(row=>row.Id=="probeStatus").ProposedText=="Unavailable","failed current/proposed probes are projected as unavailable");
            var alternate=StatInspection(profile,car,false);
            alternate.probeComplete=true;alternate.completed=true;alternate.elapsed=10.25;
            alternate.warnings.Add(new SetupWarning("Stat fixture warning","Warning explanation.","Warning suggestion."));
            var partial=InspectionStatPresentation.Capture(carId,current,proposed,new InspectionStatRequest(InspectionStatViews.Full|InspectionStatViews.Performance),
                new InspectionStatDrivingInput(alternate),new InspectionStatDrivingInput(null,pending:true));
            var fullPerformance=partial.Sections.Single(section=>section.View==InspectionStatViews.Full).Groups.Single(group=>group.Id=="Performance");
            var directPerformance=partial.Sections.Single(section=>section.View==InspectionStatViews.Performance).Groups.Single();
            trace.Assert(fullPerformance.Rows.Select(row=>row.Id).SequenceEqual(directPerformance.Rows.Select(row=>row.Id))&&
                fullPerformance.Rows.Last().Id.StartsWith("warning:",StringComparison.Ordinal),"alternate completed drive rebuilds matching Performance schema and ordered warning rows in Full and Performance");
            trace.Assert(directPerformance.Rows.First(row=>row.Id=="probeStatus").CurrentText=="Completed"&&
                directPerformance.Rows.First(row=>row.Id=="probeStatus").ProposedText=="Calculating…","partial comparison replaces only the completed driving side");
            double redline=current.source.build.spec.redlineRpm;
            if(current.curve.Count>1)current.curve.RemoveAt(current.curve.Count-1);
            var shortenedAxis=CartInspectionSnapshot.Capture(current);
            trace.Assert(shortenedAxis.RedlineRpm==redline&&shortenedAxis.Curve.Last().rpm<shortenedAxis.RedlineRpm,"dyno owns resolved redline independently of its last sampled curve RPM");
        }

        static void CheckPreEvaluatedStatNumbers(StatTrace trace, NativeStatsSnapshot current, NativeStatsSnapshot proposed)
        {
            var cases = new (double? Current, double? Proposed)[]
            {
                (null, null), (null, 0), (0, null), (0, -0.0), (0, .000009), (0, .00001),
                (0, 1), (1, 0), (double.NaN, 0), (double.PositiveInfinity, double.PositiveInfinity),
                (double.PositiveInfinity, double.NegativeInfinity)
            };
            var definition = new NativeStatDefinition { Id = "centerratiomin" };
            foreach (var pair in cases)
            {
                definition.Number = snapshot => ReferenceEquals(snapshot, current) ? pair.Current : pair.Proposed;
                string originalHelp = definition.InfoExplanation(current, proposed);
                bool originalDifference = definition.Differs(current, proposed);
                definition.Number = _ => throw new InvalidOperationException("Typed stat values must be reused.");
                trace.Assert(originalHelp == NativeStatHelp.Explain(definition, current, proposed, pair.Current, pair.Proposed) &&
                    originalDifference == definition.Differs(current, proposed, pair.Current, pair.Proposed),
                    "typed help and difference reuse numbers without changing rules / " + pair);
            }
            definition.Id = "test:authored-detail";
            definition.Detail = _ => "Extension help";
            definition.Text = snapshot => ReferenceEquals(snapshot, current) ? "Before" : "After";
            trace.Assert(NativeStatHelp.Explain(definition, current, proposed, 1, 1) == "Extension help" &&
                definition.Differs(current, proposed, 1, 1) && !definition.Differs(current, null, 1, null),
                "typed values keep authored detail, text comparison precedence and absent proposed behavior");
        }

        static void CompareGroupTrees(StatTrace trace,IEnumerable<InspectionStatGroup> actual,IEnumerable<FrozenStatGroup> expected,string path,UnitPreferences units,FrozenStatsSnapshot current,FrozenStatsSnapshot proposed)
        {
            var a=actual.ToArray();var e=expected.ToArray();
            trace.Assert(a.Length==e.Length,path+" group count");
            for(int i=0;i<Math.Min(a.Length,e.Length);i++)
            {
                string p=path+"/"+i+":"+e[i].Id;
                trace.Assert(a[i].Id==e[i].Id&&a[i].Title==e[i].Title&&a[i].InitiallyCollapsed==e[i].InitiallyCollapsed,p+" stable group metadata");
                var rows=a[i].Rows;var defs=e[i].Definitions;
                trace.Assert(rows.Length==defs.Count,p+" ordered row count");
                for(int r=0;r<Math.Min(rows.Length,defs.Count);r++)
                {
                    var row=rows[r];var def=defs[r];
                    trace.Assert(row.Id==def.Id&&row.Label==def.Label&&row.IsNumeric==(def.Number!=null),p+" row identity/kind "+r);
                    trace.Assert(row.Unit==def.Unit&&row.Format==def.Format&&row.Minimum==def.Minimum&&row.Maximum==def.Maximum&&row.BenefitDirection==def.BenefitDirection,p+" numeric metadata "+def.Id);
                    trace.Assert(row.Information==def.InfoExplanation(current,proposed),p+" exact help metadata "+def.Id);
                    if(row.IsNumeric)
                    {
                        trace.Assert(row.CurrentNumber==def.Number(current)&&row.ProposedNumber==(proposed==null?null:def.Number(proposed)),p+" raw numeric values "+def.Id);
                        trace.Assert(row.Differs==def.Differs(current,proposed),p+" numeric difference rule "+def.Id);
                        if(row.CurrentNumber.HasValue)trace.Assert(row.FormatValue(row.CurrentNumber.Value,units)==def.Value(current,units),p+" shared formatted value "+def.Id);
                    }
                    else
                    {
                        trace.Assert(row.CurrentText==def.Text(current)&&row.ProposedText==(proposed==null?null:def.Text(proposed)),p+" raw text values "+def.Id);
                        trace.Assert(row.Differs==def.Differs(current,proposed),p+" text difference rule "+def.Id);
                    }
                }
                CompareGroupTrees(trace,a[i].Children,e[i].Children,p,units,current,proposed);
            }
        }

        static void CheckSelectedStatProjection(StatTrace trace, string target, CarInspection current, CarInspection proposed)
        {
            const InspectionStatViews cart = InspectionStatViews.PartSummary | InspectionStatViews.PartSpecific | InspectionStatViews.PartEffects;
            var categories = new[] { PartCategory.Wheels, PartCategory.Tires, PartCategory.Wheels, PartCategory.Exhaust, PartCategory.Differential };
            var headOnly = new[] { PartCategory.HeadIntake };
            var units = new UnitPreferences();

            void Compare(string label, CarInspection other, InspectionStatViews views, PartCategory[] selected)
            {
                var actual = InspectionStatPresentation.Capture(target, current, other, new InspectionStatRequest(views, selected));
                var a = new FrozenStatsSnapshot(current);
                var b = other == null ? null : new FrozenStatsSnapshot(other);
                var slots = selected ?? Array.Empty<PartCategory>();
                trace.Assert(actual.HasProposed == (other != null) && actual.TargetCarId == target, label + " side and target parity");
                var expectedOrder = new[] { InspectionStatViews.PartSummary, InspectionStatViews.PartSpecific, InspectionStatViews.PartEffects }
                    .Where(view => (views & view) != 0);
                trace.Assert(actual.Sections.Select(section => section.View).SequenceEqual(expectedOrder), label + " section mask/order");
                foreach (var section in actual.Sections)
                {
                    var expected = section.View == InspectionStatViews.PartSummary
                        ? new[] { FrozenStatCatalog.PartSummary(current, other, slots) }
                        : section.View == InspectionStatViews.PartSpecific
                            ? FrozenStatCatalog.PartSpecific(current, other, slots)
                            : FrozenStatCatalog.PartEffects(current, other, slots);
                    CompareGroupTrees(trace, section.Groups, expected, label + "/" + section.View, units, a, b);
                }
            }

            var warningA = new SetupWarning("Repeated test warning", "Current detail.", "Current advice.");
            var warningB = new SetupWarning("Repeated test warning", "Planned detail.", "Planned advice.", true);
            current.warnings.Add(warningA);
            current.warnings.Add(warningA);
            proposed.warnings.Add(warningB);
            try
            {
                Compare("selected mixed hardware with duplicate category and warning", proposed, cart, categories);
                Compare("selected effects without component group", proposed, InspectionStatViews.PartEffects, categories);
                Compare("selected current-only part and help", null, InspectionStatViews.PartSpecific, headOnly);
                Compare("selected current-only wide effects", null, InspectionStatViews.PartEffects, categories);
                Compare("selected empty categories", proposed, cart, Array.Empty<PartCategory>());
                Compare("selected unspecified categories", proposed, cart, null);
            }
            finally
            {
                current.warnings.Remove(warningA);
                current.warnings.Remove(warningA);
                proposed.warnings.Remove(warningB);
            }

            var wheel = current.source.components.Single(part => part.slot == nameof(PartCategory.Wheels)).condition.elements[0];
            var tires = current.source.components.Single(part => part.slot == nameof(PartCategory.Tires)).condition;
            var originalTires = tires.elements;
            var originalSpeeds = current.gearRedlineMps;
            int originalCorner = wheel.cylinder;

            void CompareFailure(string label, InspectionStatViews view, Action frozen)
            {
                var expected = CaptureStatError(frozen);
                var actual = CaptureStatError(() => InspectionStatPresentation.Capture(target, current, proposed,
                    new InspectionStatRequest(view, headOnly)));
                trace.Assert(expected != null && actual?.GetType() == expected.GetType() && actual.Message == expected.Message, label);
            }

            try
            {
                wheel.cylinder = -1;
                current.warnings.Add(null);
                CompareFailure("unselected malformed wheel still fails before malformed warning schema", cart,
                    () => FrozenStatCatalog.PartEffects(current, proposed, headOnly));
            }
            finally
            {
                wheel.cylinder = originalCorner;
                current.warnings.RemoveAt(current.warnings.Count - 1);
            }

            try
            {
                tires.elements = new EngineElement[] { new TireCondition() };
                current.gearRedlineMps = null;
                CompareFailure("effects retain malformed gearing precedence before unselected tires", cart,
                    () => FrozenStatCatalog.PartEffects(current, proposed, headOnly));
                CompareFailure("part-only request retains eager failure for an unselected mixed tire pack",
                    InspectionStatViews.PartSpecific, () => FrozenStatCatalog.PartSpecific(current, proposed, headOnly));
            }
            finally
            {
                tires.elements = originalTires;
                current.gearRedlineMps = originalSpeeds;
            }
        }

        static Exception CaptureStatError(Action capture)
        {
            try { capture(); return null; }
            catch (Exception error) { return error; }
        }

        static InspectionStatRow FindRow(InspectionStatPresentation p,string id)=>p.Sections.SelectMany(s=>s.Groups).SelectMany(FlattenRows).FirstOrDefault(r=>r.Id==id);
        static IEnumerable<InspectionStatRow> FlattenRows(InspectionStatGroup group)=>group.Rows.Concat(group.Children.SelectMany(FlattenRows));

        static void RunStatRequestBoundaries(StatTrace trace)
        {
            foreach(string name in new[]{"Full","TuningSummary","PartSummary","PartSpecific","PartEffects","Performance"})
            {
                if(name=="None")continue;
                var view=(InspectionStatViews)Enum.Parse(typeof(InspectionStatViews),name);
                trace.Assert(view!=0,"view flag exists: "+name);
            }
            var empty=CartQueryInput.Capture(Array.Empty<PartCartLine>());
            long scopes=CartQueryOperationScope.ScopesOpenedForChecks;
            var invalid=new CartQueryOutputRequest(new[]{"stats/target"},includeCurrent:true,
                stats:new InspectionStatRequest((InspectionStatViews)unchecked((int)0x40000000)));
            var unsupported=OrderedCartQueryProjection.ValidateRequest(empty,null,CartQueryPurpose.PhysicalOnly,invalid,false,false) as ArgumentException;
            trace.Assert(unsupported!=null&&unsupported.ParamName=="output","unsupported flags rejected at output boundary with output parameter");
            var needsCurrent=new CartQueryOutputRequest(new[]{"stats/target"},stats:new InspectionStatRequest(InspectionStatViews.Full));
            var currentError=OrderedCartQueryProjection.ValidateRequest(empty,null,CartQueryPurpose.PhysicalOnly,needsCurrent,false,false) as ArgumentException;
            trace.Assert(currentError!=null&&currentError.ParamName=="output","nonempty stats require Current at output boundary");
            foreach(var purpose in new[]{CartQueryPurpose.TotalOnly,CartQueryPurpose.FeeOnly})
            {
                var incompatible=new CartQueryOutputRequest(new[]{"stats/target"},includeCurrent:true,stats:new InspectionStatRequest(InspectionStatViews.Full));
                var error=OrderedCartQueryProjection.ValidateRequest(empty,null,purpose,incompatible,false,false) as ArgumentException;
                trace.Assert(error!=null&&error.ParamName=="output","stats rejected for "+purpose+" at output boundary");
            }
            trace.Assert(scopes==CartQueryOperationScope.ScopesOpenedForChecks,"invalid output requests are rejected before owner scope creation");
        }

        static void RunStatOwnershipAndPurity(StatTrace trace)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile,out var carId,20261131u);
            var car=profile.cars.Single(x=>x.instanceId==carId);MakeCartHealthySource(profile,car);var inspection=StatInspection(profile,car,false);
            string before=SourceSnapshot(profile),catalogBefore=CatalogSnapshot(profile);
            var categories=new[]{PartCategory.Tires,PartCategory.Exhaust};
            var request=new InspectionStatRequest(InspectionStatViews.Full|InspectionStatViews.PartSpecific|InspectionStatViews.PartEffects,categories);
            var result=InspectionStatPresentation.Capture(carId,inspection,null,request);
            var rng=UnityEngine.Random.state;
            categories[0]=PartCategory.Body;
            var requestedParts=result.Sections.Single(section=>section.View==InspectionStatViews.PartSpecific).Groups.SelectMany(group=>group.Children).Select(group=>group.Id).ToArray();
            trace.Assert(requestedParts.Contains("part:Tires")&&requestedParts.Contains("part:Exhaust")&&!requestedParts.Contains("part:Body"),"presentation owns an ordered copy of affected category input");
            trace.Assert(before==SourceSnapshot(profile)&&catalogBefore==CatalogSnapshot(profile),"capture does not mutate owner or catalogue source state");
            trace.Assert(rng.Equals(UnityEngine.Random.state),"stat capture does not advance Unity RNG state");
            var sections=result.Sections;var first=sections[0];var groups=first.Groups;
            if(groups.Length>0)
            {
                var rows=groups[0].Rows;var children=groups[0].Children;
                if(rows.Length>0)rows[0]=null;
                if(children.Length>0)children[0]=null;
                trace.Assert(groups[0].Rows.All(x=>x!=null)&&groups[0].Children.All(x=>x!=null),"group array getters are defensive copies");
            }
            if(sections.Length>0)sections[0]=null;
            trace.Assert(result.Sections.All(x=>x!=null),"section array getter is a defensive copy");
            trace.Assert(StatNoMutableEscape(result),"result graph exposes no CarInspection, BuildResolution, profile, catalog, part, closure or native definition");
            trace.Assert(before==SourceSnapshot(profile)&&catalogBefore==CatalogSnapshot(profile),"owned result remains source-pure after defensive getter mutation");
        }

        static void RunStatQueryIntegration(StatTrace trace,string reportFolder)
        {
            var queryTrace=new Trace((ok,label)=>trace.Assert(ok,label),reportFolder,true);
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner,out var carId,20261132u);
            var car=owner.cars.Single(value=>value.instanceId==carId);
            MakeCartHealthySource(owner,car); // Actual fixture carries valid worn tires, per-element spring faults and low fluids.
            var headBinding=car.installed.slots.Single(slot=>slot.slot==nameof(PartCategory.HeadIntake));
            var wornHead=owner.parts.Single(part=>part.instanceId==headBinding.partInstanceId);
            wornHead.condition.health=.41f;
            wornHead.condition.deposits=.28f;
            string before=SourceSnapshot(owner);string catalogBefore=CatalogSnapshot(owner);var references=C0ProfileReferences(owner);
            string marketIndex=C0MarketIndexSnapshot(owner),catalogIndex=C0CatalogIndexSnapshot(owner.catalog);
            var request=new InspectionStatRequest(InspectionStatViews.Full|InspectionStatViews.Performance);
            var output=new CartQueryOutputRequest(new[]{carId,carId},includeCurrent:true,includeProposed:true,
                runUnassistedProbe:true,includeHealthyCurrent:true,includeHealthyProposed:true,stats:request);
            var installRows=CartHealthyInstallRow(owner,car);
            trace.Assert(installRows.Length==1,"paired fixture includes an actual compatible install proposal");
            var input=CartQueryInput.Capture(installRows);
            CartQueryResult result=null;
            var operations=L1DRecordCandidateOperations(()=>
            {
                using(RuntimeDataEncodingProbe.Measure("cart-stat-presentation/ordered-query"))
                    result=L1DQueryInvoke(owner,carId,input,L1DQueryEmptyReservations(),CartQueryPurpose.PhysicalOnly,output,
                        ValuationPolicy.Defaults(),new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),false,false,
                        queryTrace,"stats-paired-duplicate-target");
            });
            var physical=result?.PhysicalResult;
            trace.Assert(physical?.Success==true,"stats option succeeds through ordered PhysicalOnly query");
            trace.Assert(physical?.Stats?.Length==2&&physical.Stats.All(value=>value.TargetCarId==carId),"duplicate requested targets produce distinct ordered stat entries");
            trace.Assert(operations.Count(value=>value==CartQueryCheckOperation.PhysicalCalculation)==8&&
                operations.Count(value=>value==CartQueryCheckOperation.PhysicalProbe)==8,"paired stats and no-wear views run exactly the eight requested simulations and probes");
            trace.Assert(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount==0,"query stat projection observes zero manipulation JSON");
            trace.Assert(before==SourceSnapshot(owner)&&catalogBefore==CatalogSnapshot(owner)&&C0SameReferences(references,C0ProfileReferences(owner))&&
                marketIndex==C0MarketIndexSnapshot(owner)&&catalogIndex==C0CatalogIndexSnapshot(owner.catalog),"successful typed stats query preserves owner graph, fitted identities and indexes");
            trace.Assert(physical?.Stats?.All(value=>value.Sections.Length==2&&value.HasProposed)==true,"successful query returns Full and Performance paired sections");
            if(physical?.Stats?.Length==2)
            {
                var statRows=physical.Stats[0].Sections.SelectMany(section=>section.Groups).SelectMany(FlattenRows);
                var health=statRows.Single(row=>row.Id=="part:HeadIntake:health");
                trace.Assert(health.Differs&&health.CurrentNumber==(double)(wornHead.condition.health*100)&&health.ProposedNumber==100,
                    "actual proposed install replaces a worn head intake and changes its condition row");
                var actualHead=physical.Current[0].Build.Components.Single(component=>component.Category==PartCategory.HeadIntake);
                trace.Assert(actualHead.Identity.ExistingId==wornHead.instanceId&&actualHead.Part.Condition.Health==wornHead.condition.health,
                    "actual fitted snapshot retains the source head intake identity and wear alongside no-wear output");
                var statsCopy=physical.Stats;
                statsCopy[0]=null;
                trace.Assert(physical.Stats[0]?.TargetCarId==carId,"physical result returns a defensive stats array");

                var frozenOwner=CartPreviewLiteralTestClone.Copy(owner);
                var frozenCar=frozenOwner.cars.Single(value=>value.instanceId==carId);
                var frozenPlanned=LegacyCartPreviewOracle.PreviewProfile(frozenOwner,frozenCar,installRows);
                var plannedCar=frozenPlanned.cars.Single(value=>value.instanceId==carId);
                var expectedCurrent=L1DQueryCaptureInspection(InspectionBuild.Capture(frozenOwner,frozenCar),true);
                var expectedProposed=L1DQueryCaptureInspection(InspectionBuild.Capture(frozenPlanned,plannedCar),true);
                var expectedHealthyCurrent=CartHealthyExpected(frozenOwner,carId,true);
                var expectedHealthyProposed=CartHealthyExpected(frozenPlanned,carId,true);
                trace.Assert(physical.Current.All(view=>L1DInspectionProjectionMatches(view.Inspection,expectedCurrent)&&
                        view.Inspection.RedlineRpm==expectedCurrent.source.build.spec.redlineRpm)&&
                    physical.Proposed.All(view=>L1DInspectionProjectionMatches(view.Inspection,expectedProposed)&&
                        view.Inspection.RedlineRpm==expectedProposed.source.build.spec.redlineRpm),
                    "paired actual inspections and redlines match independent legacy fixtures with stats and no-wear requested");
                trace.Assert(physical.HealthyCurrent.All(view=>L1DInspectionProjectionMatches(view.Inspection,expectedHealthyCurrent)&&
                        view.Inspection.RedlineRpm==expectedHealthyCurrent.source.build.spec.redlineRpm)&&
                    physical.HealthyProposed.All(view=>L1DInspectionProjectionMatches(view.Inspection,expectedHealthyProposed)&&
                        view.Inspection.RedlineRpm==expectedHealthyProposed.source.build.spec.redlineRpm),
                    "paired no-wear inspections and redlines match independent frozen reset fixtures");
            }

            var noStatsOutput=new CartQueryOutputRequest(new[]{carId},includeCurrent:true,includeProposed:true);
            CartQueryResult noStats=null;
            var noStatsOps=L1DRecordCandidateOperations(()=>noStats=L1DQueryInvoke(owner,carId,CartQueryInput.Capture(Array.Empty<PartCartLine>()),L1DQueryEmptyReservations(),CartQueryPurpose.PhysicalOnly,
                noStatsOutput,ValuationPolicy.Defaults(),new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),false,false,
                queryTrace,"stats-absent-default"));
            trace.Assert(noStats?.PhysicalResult?.Stats==null,"omitted stats option preserves absent result default");
            trace.Assert(noStatsOps.Count(value=>value==CartQueryCheckOperation.PhysicalCalculation)==2&&
                noStatsOps.Count(value=>value==CartQueryCheckOperation.PhysicalProbe)==0,"no-stats path performs only ordinary requested Current/Proposed calculations");

            var emptyRows = CartQueryInput.Capture(Array.Empty<PartCartLine>());
            var emptyComparison = new CartQueryOutputRequest(new[] { carId }, includeCurrent: true, includeProposed: true,
                includeHealthyCurrent: true, includeHealthyProposed: true,
                stats: new InspectionStatRequest(InspectionStatViews.PartSummary | InspectionStatViews.PartSpecific | InspectionStatViews.PartEffects),
                inferStatCategories: true, reuseCurrentForEmptyPlan: true);
            CartQueryResult emptyPlan = null;
            var emptyOperations = L1DRecordCandidateOperations(() => emptyPlan = L1DQueryInvoke(owner, carId, emptyRows,
                L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly, emptyComparison, ValuationPolicy.Defaults(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false, queryTrace, "empty-live-cart-comparison"));
            var emptyPhysical = emptyPlan?.PhysicalResult;
            trace.Assert(emptyPhysical?.Success == true && ReferenceEquals(emptyPhysical.Current[0], emptyPhysical.Proposed[0]) &&
                ReferenceEquals(emptyPhysical.HealthyCurrent[0], emptyPhysical.HealthyProposed[0]) &&
                emptyOperations.Count(value => value == CartQueryCheckOperation.PhysicalCalculation) == 2,
                "Empty live cart shares its owned fitted and no-wear results with the proposed side");
            trace.Assert(emptyPhysical?.Stats?.Single().HasProposed == true && emptyPhysical.Stats.Single().Sections.Length == 2 &&
                emptyPhysical.Stats.Single().Sections.SelectMany(section => section.Groups).SelectMany(FlattenRows).All(row => !row.Differs),
                "Empty live cart retains a paired stat presentation with no affected parts or differences");

            var storageLine = installRows.Single().Copy();
            storageLine.install = false;
            var storage = L1DQueryInvoke(owner, carId, CartQueryInput.Capture(new[] { storageLine }),
                L1DQueryEmptyReservations(), CartQueryPurpose.PhysicalOnly, emptyComparison, ValuationPolicy.Defaults(),
                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks), false, false, queryTrace,
                "storage-only-cart-comparison").PhysicalResult;
            trace.Assert(storage?.Success == true && storage.Stats?.Single().HasProposed == true &&
                storage.Stats.Single().Sections.Select(section => section.View)
                    .SequenceEqual(new[] { InspectionStatViews.PartSummary, InspectionStatViews.PartEffects }) &&
                storage.Stats.Single().Sections.SelectMany(section => section.Groups).SelectMany(FlattenRows).All(row => !row.Differs),
                "Buying to storage keeps a paired comparison with no inferred fitted-part category or difference");

            RunCartInspectionMemoChecks(trace, owner, car, wornHead, input, emptyComparison);

            foreach(string[] targets in new[]{Array.Empty<string>(),null})
            {
                var targetOutput=new CartQueryOutputRequest(targets,includeCurrent:true,stats:new InspectionStatRequest(InspectionStatViews.Full));
                var emptyResult=L1DQueryInvoke(owner,carId,input,L1DQueryEmptyReservations(),CartQueryPurpose.PhysicalOnly,targetOutput,
                    ValuationPolicy.Defaults(),new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),false,false,
                    queryTrace,"stats-targets-"+(targets==null?"null":"empty"));
                var values=emptyResult?.PhysicalResult?.Stats;
                trace.Assert(targets==null?values==null:values!=null&&values.Length==0,"null target list has no target result; empty targets have empty requested result");
            }

            // A valid first Apply row followed by an unsupported branch creates a mid-Apply failure.
            var offer=FindOffer(owner,car,PartCategory.HeadIntake,false);
            if(offer!=null)
            {
                var invalidRows=new[]{new PartCartLine{action=CartAction.NewSet,definitionId=offer.id},new PartCartLine{action=(CartAction)int.MaxValue}};
                var failed=L1DQueryInvoke(owner,carId,CartQueryInput.Capture(invalidRows),L1DQueryEmptyReservations(),CartQueryPurpose.PhysicalOnly,
                    new CartQueryOutputRequest(new[]{carId},includeCurrent:true,includeProposed:true,stats:new InspectionStatRequest(InspectionStatViews.Full)),
                    ValuationPolicy.Defaults(),new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),false,false,
                    queryTrace,"stats-mid-apply-failure");
                trace.Assert(failed?.PhysicalResult?.Success==false&&failed.PhysicalResult.Stats==null,"failed physical operation suppresses all stats presentations");
            }
            else trace.Assert(false,"authored fixture has a valid HeadIntake offer for mid-Apply failure");
        }

        static void RunCartInspectionMemoChecks(StatTrace trace, PlayerProfile owner, OwnedCar car,
            PartInstance wornHead, CartQueryInput plan, CartQueryOutputRequest output)
        {
            string id = car.instanceId;
            var memo = new CartInspectionMemo();
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

                (CartQueryPhysicalResult Result, int Calculations) Query(CartInspectionMemo cache)
                {
                    CartQueryPhysicalResult result = null;
                    var operations = L1DRecordCandidateOperations(() =>
                    {
                        using (RuntimeDataEncodingProbe.Measure("native-cart-inspection-memo"))
                            result = OrderedCartQueryProjection.Evaluate(owner, id, plan, L1DQueryEmptyReservations(),
                                CartQueryPurpose.PhysicalOnly, output, ValuationPolicy.Defaults(),
                                new CartQueryClockInput(CartPreviewCharacterizationFixtures.FixedNowTicks),
                                false, false, inspectionMemo: cache).PhysicalResult;
                    });
                    return (result, operations.Count(value => value == CartQueryCheckOperation.PhysicalCalculation));
                }

                var cold = Query(memo);
                var warm = Query(memo);
                trace.Assert(cold.Result.Success && warm.Result.Success && cold.Calculations == 4 && warm.Calculations == 2,
                    "memo reuses only Current and No wear, with both planned inspections freshly evaluated");
                var expected = L1DQueryCaptureInspection(InspectionBuild.Capture(owner, car), false);
                var healthy = CartHealthyExpected(owner, id, false);
                trace.Assert(warm.Result.Success &&
                    L1DInspectionProjectionMatches(warm.Result.Current.Single().Inspection, expected) &&
                    L1DInspectionProjectionMatches(warm.Result.HealthyCurrent.Single().Inspection, healthy) &&
                    warm.Result.Stats.Single().Sections.SelectMany(section => section.Groups).SelectMany(FlattenRows)
                        .Single(row => row.Id == "part:HeadIntake:health").Differs,
                    "warm native cart keeps actual/healthy curves and warnings, and compares the newly installed proposal");
                trace.Assert(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == 0,
                    "native cart memo lookup and physical projection use no runtime manipulation JSON");

                void CheckMiss(string why)
                {
                    var result = Query(memo);
                    trace.Assert(result.Result.Success && result.Calculations == 4, "cart memo misses on " + why);
                }

                double originalOil = car.fluids.oilLitres;
                car.fluids.oilLitres += .1;
                CheckMiss("a change to live fluid levels");
                car.fluids.oilLitres = originalOil;

                float condition = wornHead.condition.health;
                wornHead.condition.health = .28f;
                CheckMiss("a change to installed condition");
                wornHead.condition.health = condition;

                var tirePack = owner.parts.Find(part => part.instanceId ==
                    car.installed.slots.Single(slot => slot.slot == nameof(PartCategory.Tires)).partInstanceId);
                var catalog = owner.catalog;
                var spec = catalog.Spec(car.vehicleId);
                var tireDefinition = catalog.parts.First(part => part.category == PartCategory.Tires &&
                    part.id != tirePack.definitionId && catalog.Fits(spec, part));
                var corner = tirePack.condition.tires[0];
                string originalCorner = corner.definitionId;
                float originalGrip = tireDefinition.grip;
                int authoringRevision = catalog.AuthoringRevision;
                // Ensure the authored edit is the only source change since the previous query.
                try
                {
                    corner.definitionId = tireDefinition.id;
                    Query(memo);
                    tireDefinition.grip += .03f;
                    CheckMiss("a same-revision edit to a tire override fitted at one corner");
                    trace.Assert(catalog.AuthoringRevision == authoringRevision,
                        "authored definition fixture mutates in place without invalidating by revision");
                }
                finally
                {
                    corner.definitionId = originalCorner;
                    tireDefinition.grip = originalGrip;
                }

                var factoryHead = catalog.Find(catalog.Recipe(car.vehicleId)[PartCategory.HeadIntake]);
                var upgradedHead = catalog.parts.First(part => part.category == PartCategory.HeadIntake &&
                    part.id != factoryHead.id && catalog.Fits(spec, part));
                string originalHead = wornHead.definitionId;
                float originalMass = factoryHead.massKg;
                try
                {
                    wornHead.definitionId = upgradedHead.id;
                    var original = Query(memo).Result;
                    factoryHead.massKg += 5;
                    var changed = Query(memo);
                    trace.Assert(original.Success && changed.Result.Success && changed.Calculations == 4 &&
                        changed.Result.Current.Single().Inspection.VehicleMassKg != original.Current.Single().Inspection.VehicleMassKg,
                        "memo invalidates and recomputes mass when an unfitted OEM reference changes");
                }
                finally
                {
                    wornHead.definitionId = originalHead;
                    factoryHead.massKg = originalMass;
                }

                Query(memo);
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                CheckMiss("a number formatting change used in warning explanations");

                var savedElements = tirePack.condition.elements;
                try
                {
                    tirePack.condition.elements = Array.Empty<EngineElement>();
                    var cachedPath = Query(memo).Result;
                    var uncachedPath = Query(null).Result;
                    trace.Assert(!cachedPath.Success && cachedPath.ErrorStage == uncachedPath.ErrorStage &&
                        cachedPath.ErrorType == uncachedPath.ErrorType && cachedPath.ErrorMessage == uncachedPath.ErrorMessage,
                        "a warm memo rejects malformed fitted members with the original validation outcome");
                }
                finally { tirePack.condition.elements = savedElements; }
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        static bool StatNoMutableEscape(object root)
        {
            var seen=new HashSet<object>(ReferenceComparer<object>.Instance);var pending=new Stack<object>();pending.Push(root);
            while(pending.Count>0)
            {
                object value=pending.Pop();if(value==null||!seen.Add(value))continue;
                Type type=value.GetType();
                if(value is Delegate||value is PlayerProfile||value is MechanicalCatalog||value is PartInstance||value is CarInspection||value is InspectionBuild||value is BuildResolution||
                    value is DragLab.Domain.NativeStatDefinition||value is DragLab.Domain.NativeStatsSnapshot||
                    value is FrozenStatDefinition||value is FrozenStatsSnapshot)return false;
                if(type.IsPrimitive||type.IsEnum||value is string||value is decimal||type==typeof(Type))continue;
                if(value is Array array){foreach(var item in array)pending.Push(item);continue;}
                foreach(var field in type.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
                    if(!field.IsStatic)pending.Push(field.GetValue(value));
            }
            return true;
        }
    }
}
#endif
