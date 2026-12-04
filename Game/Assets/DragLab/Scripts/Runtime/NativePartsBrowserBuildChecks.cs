using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>Managed parity and lifecycle checks for bounded Parts browser builds.</summary>
    public static class NativePartsBrowserBuildChecks
    {
        sealed class FixtureState
        {
            internal PlayerProfile profile;
            internal MechanicalCatalog catalog;
            internal VehicleDefinition vehicle;
            internal string pistonUnitId,tireUnitId,ownedPartId,usedPartId,usedUnitId,usedTireId;
        }

        sealed class ReferenceComparer:IEqualityComparer<object>
        {
            internal static readonly ReferenceComparer Instance=new ReferenceComparer();
            public new bool Equals(object a,object b)=>ReferenceEquals(a,b);
            public int GetHashCode(object value)=>RuntimeHelpers.GetHashCode(value);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FloatBits
        {
            [System.Runtime.InteropServices.FieldOffset(0)] internal float value;
            [System.Runtime.InteropServices.FieldOffset(0)] internal int bits;
        }

        readonly struct EncoderCounts
        {
            internal readonly long canonical,keyRequests;
            internal readonly int plan,ownedCar,cartPreview,cacheCar,cacheEntry;
            internal EncoderCounts(bool _)
            {
                canonical=MarketCatalogLayout.CanonicalJsonEncodeCount;
                keyRequests=MarketCatalogLayout.CanonicalKeyRequestCount;
                plan=NativePartBrowser.LegacyPlanJsonCount;
                ownedCar=NativePartBrowser.LegacyOwnedCarJsonCount;
                cartPreview=NativePartBrowser.LegacyCartPreviewCount;
                cacheCar=NativePartPreviewCache.LegacyCarSignatureJsonCount;
                cacheEntry=NativePartPreviewCache.LegacyEntryKeyJsonCount;
            }
            internal bool Same(EncoderCounts other)=>canonical==other.canonical&&keyRequests==other.keyRequests&&plan==other.plan&&
                ownedCar==other.ownedCar&&cartPreview==other.cartPreview&&cacheCar==other.cacheCar&&cacheEntry==other.cacheEntry;
            public override string ToString()=>$"canonical={canonical}, keyRequests={keyRequests}, plan={plan}, ownedCar={ownedCar}, cart={cartPreview}, cacheCar={cacheCar}, cacheEntry={cacheEntry}";
        }

        static EncoderCounts Encoders()=>new EncoderCounts(true);

        static void Check(Action<bool,string> check,bool value,string label)
        {check(value,label);if(!value)throw new InvalidOperationException(label);}

        static FixtureState Fixture()
        {
            var vehicles=Resources.LoadAll<VehicleDefinition>("Data/Vehicles");
            var vehicle=vehicles.Single(v=>v.spec.id=="starter-hatch");
            var catalog=new MechanicalCatalog(vehicles.Select(v=>v.spec));
            var profile=PlayerProfile.New(25102026);
            profile.cars.Clear();profile.selectedOwnedVehicleId="";profile.selectedVehicleId="";
            // Keep vehicle offers isolated from Resources enumeration; this fixture
            // may also be reused with intentionally restricted authored catalogs.
            profile.vehicleStock=new VehicleStockState{version=1,seed=25102026,listings=new List<VehicleOffer>()};
            MechanicsOwnership.Ensure(profile,catalog);
            profile.cash=1000000;profile.reputation=1000;
            VehicleCollection.Buy(profile,catalog,new VehicleOffer{model=vehicle.spec.id,price=1,reputation=0,
                stock=vehicle.CreateStockTune(),paint="#FFFFFF"});
            var car=profile.SelectedCar;

            // A real fitted-spec loose member exercises Inventory's unit path.
            var pistonPack=profile.componentsPart(PartCategory.Pistons);
            string pistonRole=InventoryUnits.Roles(profile,car,catalog.Find(pistonPack.definitionId))[0];
            var pistonUnit=InventoryUnits.Buy(profile,car.instanceId,pistonPack.definitionId,pistonRole);

            // Preserve an actual tire condition and identity shape as a separate
            // used inventory tire; no fresh/healed member is synthesized.
            var tirePack=profile.componentsPart(PartCategory.Tires);
            var tire= tirePack.condition.tires[0].Copy();
            string tireDefinition=TireFitments.DefinitionId(tirePack,0);
            tire.id=MechanicsOwnership.NewId("tire");tire.definitionId=tireDefinition;
            tire.health=.78f;tire.consumedLife=.17;tire.temperatureC=64;tire.distanceM=12800;
            tire.slipEnergyJ=2400;tire.lastContactWorkJ=510;tire.runningSeconds=3300;
            var tireUnit=new LooseEngineElement{definitionId=tireDefinition,storageId=SharedInventory.Garage,
                unitPrice=InventoryPricing.NewUnit(catalog.Find(tireDefinition),4),tireUnit=true,
                element=tire.Copy(),tire=tire};
            profile.looseEngineElements.Add(tireUnit);
            var usedTire=tire.Copy();usedTire.id=MechanicsOwnership.NewId("tire");
            usedTire.health=.63f;usedTire.consumedLife=.29;usedTire.temperatureC=48;usedTire.distanceM=35400;
            usedTire.slipEnergyJ=7100;usedTire.lastContactWorkJ=1820;usedTire.runningSeconds=9420;
            var usedTireUnit=new LooseEngineElement{definitionId=tireDefinition,storageId=SharedInventory.Garage,
                unitPrice=InventoryPricing.NewUnit(catalog.Find(tireDefinition),4),tireUnit=true,
                element=usedTire.Copy(),tire=usedTire};
            profile.inventory.dealer.Add(new DealerStock{isUnit=true,unit=usedTireUnit,paidPrice=58});

            // A used uninstalled part and second used member exercise the Shop
            // used-offer rows independently from the player's owned inventory.
            var fitted=profile.componentsPart(PartCategory.HeadIntake);
            var ownedPart=fitted.Copy();ownedPart.instanceId=MechanicsOwnership.NewId("part");
            ownedPart.location=PartLocation.Inventory;ownedPart.ownerId="";ownedPart.slot="";
            ownedPart.storageId=SharedInventory.Garage;ownedPart.condition.health=.82f;
            ownedPart.condition.lastService="retained owned fixture history";
            foreach(var member in ownedPart.condition.elements??Array.Empty<EngineElement>())member.id=MechanicsOwnership.NewId("element");
            profile.parts.Add(ownedPart);
            var usedPart=fitted.Copy();usedPart.instanceId=MechanicsOwnership.NewId("part");
            usedPart.location=PartLocation.Inventory;usedPart.ownerId="";usedPart.slot="";
            usedPart.storageId=SharedInventory.Garage;usedPart.condition.health=.73f;
            usedPart.condition.lastService="retained used fixture history";
            foreach(var member in usedPart.condition.elements??Array.Empty<EngineElement>())member.id=MechanicsOwnership.NewId("element");
            profile.inventory.dealer.Add(new DealerStock{part=usedPart,paidPrice=73});
            var pistonDefinition=catalog.Find(pistonPack.definitionId);
            var usedMember=EngineElements.Create(pistonDefinition.category);
            usedMember.id=MechanicsOwnership.NewId("element");usedMember.definitionId=pistonPack.definitionId;
            usedMember.role=pistonRole;usedMember.health=.61f;usedMember.cylinder=-1;usedMember.valve=-1;
            var usedUnit=new LooseEngineElement{definitionId=pistonPack.definitionId,storageId=SharedInventory.Garage,
                unitPrice=InventoryPricing.NewUnit(catalog.Find(pistonPack.definitionId),
                    InventoryUnits.Count(profile,car,catalog.Find(pistonPack.definitionId))),element=usedMember};
            profile.inventory.dealer.Add(new DealerStock{isUnit=true,unit=usedUnit,paidPrice=41});

            string validation=MechanicsOwnership.Validate(profile,catalog);
            if(validation!=null)throw new InvalidOperationException("Browser fixture failed mechanics ownership validation: "+validation);
            return new FixtureState{profile=profile,catalog=catalog,vehicle=vehicle,ownedPartId=ownedPart.instanceId,
                pistonUnitId=pistonUnit.element.id,tireUnitId=tireUnit.element.id,
                usedPartId=usedPart.instanceId,usedUnitId=usedMember.id,usedTireId=usedTire.id};
        }

        static NativePartsOwnerContext Owner()=>NativePartsOwnerContext.Capture();

        static int UsedPrice(DealerStock row)=>Math.Max(1,row.paidPrice+19);
        static int SalePrice(string id,bool unit)=>Math.Max(1,(unit?37:59)+Math.Abs((id??"").GetHashCode()%17));

        static NativePartsPriceFact[] Prices(PlayerProfile profile,string page)
        {
            if(page=="Shop")return profile.inventory.dealer.Where(d=>d!=null&&(d.IsPart||d.IsUnit))
                .Select(d=>new NativePartsPriceFact("Used",d.Id,UsedPrice(d))).ToArray();
            if(page!="Inventory")return Array.Empty<NativePartsPriceFact>();
            var car=profile.SelectedCar;var fitted=new HashSet<string>(car.installed.slots.Select(s=>s.partInstanceId),StringComparer.Ordinal);
            var prices=new List<NativePartsPriceFact>();
            foreach(var part in profile.parts.Where(p=>p!=null&&!fitted.Contains(p.instanceId)))
                prices.Add(new NativePartsPriceFact("OwnedPart",part.instanceId,SalePrice(part.instanceId,false)));
            foreach(var unit in profile.looseEngineElements.Where(u=>u?.element!=null))
                prices.Add(new NativePartsPriceFact("OwnedUnit",unit.element.id,SalePrice(unit.element.id,true)));
            return prices.ToArray();
        }

        static NativePartsBaseReadInputs Inputs(PlayerProfile profile,string page,bool planned=false,
            IEnumerable<PartCartLine> lines=null,UnitPreferences units=null,NativePartsOwnerContext owner=null,
            IEnumerable<NativePartsPriceFact> prices=null)
            =>new NativePartsBaseReadInputs(profile,page,planned,lines,units??new UnitPreferences(),
                owner??Owner(),prices??Prices(profile,page));

        static void AppendValue(StringBuilder output,object value,HashSet<object> active)
        {
            if(value==null){output.Append("NULL;");return;}
            var type=value.GetType();
            if(value is string text){output.Append('S').Append(text.Length).Append(':').Append(text).Append(';');return;}
            if(type.IsEnum||type.IsPrimitive||type==typeof(decimal))
            {
                if(type==typeof(float)){var bits=new FloatBits{value=(float)value};output.Append("F32:").Append(bits.bits).Append(';');}
                else if(type==typeof(double))output.Append("F64:").Append(BitConverter.DoubleToInt64Bits((double)value)).Append(';');
                else if(type==typeof(decimal))foreach(int bits in decimal.GetBits((decimal)value))output.Append("D:").Append(bits).Append(';');
                else output.Append(type.FullName).Append(':').Append(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)).Append(';');
                return;
            }
            bool reference=!type.IsValueType;
            if(reference&&!active.Add(value)){output.Append("CYCLE:").Append(type.FullName).Append(';');return;}
            if(value is IList list)
            {
                output.Append("LIST:").Append(type.FullName).Append(':').Append(list.Count).Append('{');
                for(int i=0;i<list.Count;i++)AppendValue(output,list[i],active);
                output.Append("}ENDLIST;");
            }
            else if(typeof(UnityEngine.Object).IsAssignableFrom(type))output.Append("UNITY:").Append(type.FullName).Append(';');
            else
            {
                var fields=new List<FieldInfo>();
                for(var current=type;current!=null&&current!=typeof(object);current=current.BaseType)
                    fields.AddRange(current.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly)
                        .Where(f=>!f.IsNotSerialized));
                output.Append("OBJ:").Append(type.FullName).Append('{');
                foreach(var field in fields.OrderBy(f=>f.DeclaringType.FullName,StringComparer.Ordinal).ThenBy(f=>f.Name,StringComparer.Ordinal))
                {output.Append(field.DeclaringType.FullName).Append('.').Append(field.Name).Append('=');AppendValue(output,field.GetValue(value),active);}
                output.Append("}ENDOBJ;");
            }
            if(reference)active.Remove(value);
        }

        static string TypedOutput(object value)
        {var output=new StringBuilder(2048);AppendValue(output,value,new HashSet<object>(ReferenceComparer.Instance));return output.ToString();}

        static void CompareEntry(NativePartEntry expected,NativePartEntry actual,Action<bool,string> check,string label)
        {
            Check(check,expected!=null&&actual!=null,"Entry exists / "+label);
            Check(check,expected.Id==actual.Id&&expected.AssetId==actual.AssetId&&expected.Source==actual.Source&&
                expected.Location==actual.Location&&expected.Compatibility==actual.Compatibility&&expected.Reason==actual.Reason&&
                expected.Position==actual.Position&&expected.DisplayName==actual.DisplayName&&
                expected.SearchExtra==actual.SearchExtra&&expected.Owned==actual.Owned&&expected.Ready==actual.Ready&&
                expected.RequiresMatchingSet==actual.RequiresMatchingSet&&expected.Price==actual.Price&&
                expected.StockUnits==actual.StockUnits&&expected.RequiresExpress==actual.RequiresExpress,
                "Entry scalar and status parity / "+label);
            Check(check,TypedOutput(expected.Definition)==TypedOutput(actual.Definition)&&
                TypedOutput(expected.Part)==TypedOutput(actual.Part)&&TypedOutput(expected.Unit)==TypedOutput(actual.Unit),
                "Entry preserves exact definition and owned DTO facts / "+label);
            Check(check,expected.Part==null||!ReferenceEquals(expected.Part,actual.Part),
                "Bounded browser row does not retain its source owned-part object / "+label);
            Check(check,expected.Unit==null||!ReferenceEquals(expected.Unit,actual.Unit),
                "Bounded browser row does not retain its source loose-unit object / "+label);
            Check(check,TypedOutput(expected.FittedBrands)==TypedOutput(actual.FittedBrands)&&
                TypedOutput(expected.Change)==TypedOutput(actual.Change)&&
                TypedOutput(expected.Proposed==null?null:CartInspectionSnapshot.Capture(expected.Proposed))==TypedOutput(actual.TypedProposed??(actual.Proposed==null?null:CartInspectionSnapshot.Capture(actual.Proposed))),
                "Entry brands, exact seven deltas and full inspection/curve/warning payload parity / "+label);
        }

        static void CompareModels(NativePartBrowser expected,NativePartBrowser actual,Action<bool,string> check,string page)
        {
            Check(check,expected.Entries.Count==actual.Entries.Count,"Entry count parity / "+page);
            for(int i=0;i<expected.Entries.Count;i++)CompareEntry(expected.Entries[i],actual.Entries[i],check,page+" index="+i);
            Check(check,TypedOutput(expected.Current==null?null:CartInspectionSnapshot.Capture(expected.Current))==TypedOutput(actual.TypedCurrent??(actual.Current==null?null:CartInspectionSnapshot.Capture(actual.Current)))&&
                TypedOutput(expected.Reference==null?null:CartInspectionSnapshot.Capture(expected.Reference))==TypedOutput(actual.TypedBrowser?.Reference??(actual.Reference==null?null:CartInspectionSnapshot.Capture(actual.Reference)))&&
                TypedOutput(expected.Plan==null?null:CartInspectionSnapshot.Capture(expected.Plan))==TypedOutput(actual.TypedPlan??(actual.Plan==null?null:CartInspectionSnapshot.Capture(actual.Plan)))&&
                expected.PlanError==actual.PlanError,"Current/reference/plan inspection and warning parity / "+page);
            Check(check,actual.TypedBrowser!=null&&actual.Current==null&&actual.Reference==null&&actual.Plan==null,
                "Bounded live model publishes typed projections without retaining legacy inspection graphs / "+page);
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            Check(check,typeof(NativePartBrowser).GetField("actual",flags)?.GetValue(actual)==null&&
                typeof(NativePartBrowser).GetField("reference",flags)?.GetValue(actual)==null&&
                typeof(NativePartBrowser).GetField("actualCar",flags)?.GetValue(actual)==null&&
                typeof(NativePartBrowser).GetField("referenceCar",flags)?.GetValue(actual)==null,
                "Completed bounded model releases live profile/car references / "+page);
        }

        static void EvaluateAndCompare(PlayerProfile owner,NativePartBrowser expected,NativePartBrowser actual,string id,
            Action<bool,string> check,string label)
        {
            var left=expected.Entries.FirstOrDefault(e=>e.Id==id);
            var right=actual.Entries.FirstOrDefault(e=>e.Id==id);
            Check(check,left!=null&&right!=null,"Comparison fixture entry exists / "+label);
            expected.Evaluate(left);
            var encodersBefore=Encoders();
            actual.Evaluate(owner,right);
            var encodersAfter=Encoders();
            Check(check,encodersBefore.Same(encodersAfter),"Converted browser entry evaluation uses no legacy JSON encoder / "+label+
                " / before="+encodersBefore+" after="+encodersAfter);
            CompareEntry(left,right,check,label);
        }

        static void CompareNewUnitDraftIsolation(PlayerProfile profile,NativePartBrowser expected,
            NativePartBrowser actual,string id,Action<bool,string> check,string label)
        {
            var legacyOffer=expected.Entries.Single(entry=>entry.Id==id);
            var typedOffer=actual.Entries.Single(entry=>entry.Id==id);
            var roles=InventoryUnits.Roles(profile,profile.SelectedCar,typedOffer.Definition);
            Check(check,roles.Length>0,"New unit preview fixture has a supported role / "+label);
            var positions=InventoryUnits.Positions(profile,profile.SelectedCar,typedOffer.Definition.id,roles[0]);
            Check(check,positions.Length>=2,"New unit preview fixture has multiple physical positions / "+label);
            string ownerBefore=TypedOutput(profile),entryBefore=TypedOutput(typedOffer);
            var legacyFirst=expected.PreviewNewUnit(legacyOffer,roles[0],new[]{positions[0]});
            var legacySecond=expected.PreviewNewUnit(legacyOffer,roles[0],new[]{positions[positions.Length-1]});
            long jsonBefore=RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            var typedFirst=actual.PreviewNewUnit(profile,typedOffer,roles[0],new[]{positions[0]});
            var typedSecond=actual.PreviewNewUnit(profile,typedOffer,roles[0],new[]{positions[positions.Length-1]});
            long jsonAfter=RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            Check(check,TypedOutput(legacyFirst.Proposed==null?null:CartInspectionSnapshot.Capture(legacyFirst.Proposed))==TypedOutput(typedFirst.TypedProposed)&&
                legacyFirst.Compatibility==typedFirst.Compatibility&&legacyFirst.Reason==typedFirst.Reason&&
                legacyFirst.RequiresMatchingSet==typedFirst.RequiresMatchingSet&&legacyFirst.Position==typedFirst.Position&&
                TypedOutput(legacyFirst.Change)==TypedOutput(typedFirst.Change),
                "Single-position typed New unit preview matches independent legacy output / "+label);
            Check(check,TypedOutput(legacySecond.Proposed==null?null:CartInspectionSnapshot.Capture(legacySecond.Proposed))==TypedOutput(typedSecond.TypedProposed)&&
                legacySecond.Compatibility==typedSecond.Compatibility&&legacySecond.Reason==typedSecond.Reason&&
                legacySecond.RequiresMatchingSet==typedSecond.RequiresMatchingSet&&legacySecond.Position==typedSecond.Position&&
                TypedOutput(legacySecond.Change)==TypedOutput(typedSecond.Change),
                "Reopened New unit preview with another position matches independent legacy output / "+label);
            var display=typedOffer.CopyForPresentation(typedSecond);
            Check(check,!ReferenceEquals(display,typedOffer)&&TypedOutput(display.TypedProposed)==TypedOutput(typedSecond.TypedProposed)&&
                TypedOutput(display.Change)==TypedOutput(typedSecond.Change)&&entryBefore==TypedOutput(typedOffer),
                "Detail-only preview copy isolates repeated draft stats from the canonical cached row / "+label);
            Check(check,entryBefore==TypedOutput(typedOffer)&&ownerBefore==TypedOutput(profile),
                "Repeated New unit previews leave the cached offer row and source owner unchanged / "+label);
            Check(check,jsonBefore==jsonAfter,"Typed New unit preview performs no legacy JSON work / "+label);
        }

        static NativePartBrowser SynchronousReference(PlayerProfile profile,string page,PartCartLine[] lines,
            bool planned,NativePartPreviewCache cache)
            =>new NativePartBrowser(profile,lines,planned,page,UsedPrice,SalePrice,cache);

        // Test-only independent full fixture copy. Reflection is confined to this
        // opt-in verifier; neither this copier nor a whole profile reaches gameplay
        // previews/saves. JSON is unsuitable here: it materializes null Tune.awd.
        static object CopyOracleFixture(object source,Dictionary<object,object> seen)
        {
            if(source==null)return null;
            var type=source.GetType();
            if(type.IsPrimitive||type.IsEnum||source is string||source is decimal||source is UnityEngine.Object)return source;
            if(seen.TryGetValue(source,out var known))return known;
            if(source is Array array)
            {
                if(array.Rank!=1)throw new InvalidOperationException("Oracle fixture requires an explicit multidimensional array copier.");
                var result=Array.CreateInstance(type.GetElementType(),array.Length);seen.Add(source,result);
                for(int i=0;i<array.Length;i++)result.SetValue(CopyOracleFixture(array.GetValue(i),seen),i);
                return result;
            }
            if(source is IDictionary dictionary)
            {
                var result=(IDictionary)Activator.CreateInstance(type,true);seen.Add(source,result);
                foreach(DictionaryEntry pair in dictionary)result.Add(CopyOracleFixture(pair.Key,seen),CopyOracleFixture(pair.Value,seen));
                return result;
            }
            if(source is IList list)
            {
                var result=(IList)Activator.CreateInstance(type,true);seen.Add(source,result);
                foreach(var item in list)result.Add(CopyOracleFixture(item,seen));
                return result;
            }
            var copy=Activator.CreateInstance(type,true);seen.Add(source,copy);
            for(var current=type;current!=null&&current!=typeof(object);current=current.BaseType)
                foreach(var field in current.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
                    if(!field.IsNotSerialized)field.SetValue(copy,CopyOracleFixture(field.GetValue(source),seen));
            return copy;
        }

        // The independent complete input is never a production projection.
        static void CompareUnitWithFullFixtureOracle(PlayerProfile profile,NativePartBrowser model,string entryId,
            Action<bool,string> check,string label)
        {
            var entry=model.Entries.Single(e=>e.Id==entryId);
            Check(check,entry.Unit!=null,"Independent unit oracle has a physical incoming unit / "+label);
            string originalState=TypedOutput(profile);
            var copy=(PlayerProfile)CopyOracleFixture(profile,new Dictionary<object,object>(ReferenceComparer.Instance));
            copy.catalog=profile.catalog;
            Check(check,TypedOutput(copy)==originalState&&(copy.SelectedCar.tune.awd==null)==(profile.SelectedCar.tune.awd==null)&&
                !ReferenceEquals(copy.SelectedCar,profile.SelectedCar)&&!ReferenceEquals(copy.parts[0],profile.parts[0]),
                "Independent full fixture copy preserves exact state, nested nulls and detached owned records / "+label);
            var unit=copy.looseEngineElements.FirstOrDefault(u=>u.element.id==entry.Unit.element.id);
            if(unit==null)
            {
                unit=new LooseEngineElement{definitionId=entry.Unit.definitionId,storageId=entry.Unit.storageId,
                    unitPrice=entry.Unit.unitPrice,tireUnit=entry.Unit.tireUnit,element=entry.Unit.element.Copy()};
                copy.looseEngineElements.Add(unit);
            }
            var before=Encoders();
            entry.Ready=false;entry.Proposed=null;entry.Change=new double?[7];
            model.Evaluate(profile,entry);
            Check(check,before.Same(Encoders()),"Independent unit oracle comparison retains the converted zero-encoder path / "+label);
            Check(check,!entry.RequiresMatchingSet&&entry.TypedProposed!=null&&!string.IsNullOrEmpty(entry.Position),
                "Independent unit oracle exercises a fitted physical position / "+label);
            InventoryUnits.Install(copy,copy.SelectedCar.instanceId,unit.element.id,entry.Position);
            var expected=NativePartBrowser.Inspect(InspectionBuild.Capture(copy,copy.SelectedCar));
            string expectedOutput=TypedOutput(CartInspectionSnapshot.Capture(expected)),actualOutput=TypedOutput(entry.TypedProposed);
            if(expectedOutput!=actualOutput)
            {
                int first=0;while(first<expectedOutput.Length&&first<actualOutput.Length&&expectedOutput[first]==actualOutput[first])first++;
                int start=Math.Max(0,first-240);
                UnityEngine.Debug.Log("UNIT ORACLE FIRST DIFFERENCE "+label+" at "+first+
                    "\nEXPECTED "+expectedOutput.Substring(start,Math.Min(650,expectedOutput.Length-start))+
                    "\nACTUAL "+actualOutput.Substring(start,Math.Min(650,actualOutput.Length-start)));
            }
            Check(check,expectedOutput==actualOutput,
                "Scoped unit projection equals full-fixture authoritative install: complete inspection, curves and warnings / "+label);

            var category=entry.Definition.category;
            var prior=profile.componentsPart(category);
            var priorDefinition=prior==null?null:profile.catalog.Find(prior.definitionId);
            double incoming=entry.Unit.element.health;
            double outgoing=prior==null?0:category==PartCategory.Tires?TireDynamics.LowestHealth(prior.condition):prior.condition.health;
            if(prior!=null)
            {
                if(entry.Unit.tireUnit&&entry.Position.StartsWith("tire:",StringComparison.Ordinal))
                    outgoing=TireDynamics.RemainingHealth(prior.condition.tires[int.Parse(entry.Position.Substring(5))]);
                else outgoing=prior.condition.elements.FirstOrDefault(e=>e.id==entry.Position)?.health??outgoing;
            }
            var changes=new double?[7];
            changes[0]=expected.peakHp-model.TypedBrowser.Reference.PeakHp;
            changes[1]=expected.peakTorque-model.TypedBrowser.Reference.PeakTorque;
            changes[2]=expected.vehicleMassKg-model.TypedBrowser.Reference.VehicleMassKg;
            if(PartSemantics.Wears(category))changes[3]=(incoming-outgoing)*100;
            if(PartSemantics.TorqueRated(category)&&priorDefinition!=null)
                changes[4]=entry.Definition.torqueLimitNm-priorDefinition.torqueLimitNm;
            if(PartSemantics.EngineStrengthRated(category)&&priorDefinition!=null)
                changes[5]=entry.Definition.rpmLimit-priorDefinition.rpmLimit;
            changes[6]=expected.radiatorWattsPerC-model.TypedBrowser.Reference.RadiatorWattsPerC;
            Check(check,TypedOutput(changes)==TypedOutput(entry.Change),
                "All seven changes equal the full-fixture authoritative unit oracle / "+label);
            Check(check,TypedOutput(profile)==originalState,
                "Unit preview and independent oracle leave every live fixture field unchanged / "+label);
        }

        static NativePartBrowserBuild CompleteBuild(PlayerProfile profile,string page,PartCartLine[] lines,
            bool planned,Action<bool,string> check,string label,out double elapsed,out int steps,out int largestStep,int itemCap=32)
        {
            UnityEngine.Debug.Log("Bounded browser check: "+label+" / item cap "+itemCap);
            var owner=Owner();var facts=Prices(profile,page);
            var encodersBefore=Encoders();
            var builder=NativePartBrowserBuild.Begin(Inputs(profile,page,planned,lines,new UnitPreferences(),owner,facts),
                new NativePartPreviewCache());
            var clock=Stopwatch.StartNew();steps=0;largestStep=0;int prior=builder.PreparationItems;
            while(!builder.Complete&&!builder.Failed)
            {
                if(++steps>100000)throw new InvalidOperationException("Browser build failed to terminate: "+label);
                bool capturing=builder.State.ToString()=="Capturing";
                int captureBefore=builder.CaptureItems;
                int before=builder.PreparationItems;
                builder.Advance(Inputs(profile,page,planned,lines,new UnitPreferences(),owner,facts),itemCap,2.0);
                int delta=builder.PreparationItems-before;
                if(delta<0||delta>itemCap)throw new InvalidOperationException("Browser item cap exceeded: "+label+" / "+delta);
                int captured=builder.CaptureItems-captureBefore;
                if(capturing&&(captured<0||captured>itemCap))throw new InvalidOperationException("Browser capture item cap exceeded: "+label+" / "+captured);
                if(builder.PreparationItems<prior)throw new InvalidOperationException("Browser progress moved backwards: "+label);
                prior=builder.PreparationItems;largestStep=Math.Max(largestStep,delta);
                Check(check,builder.Complete||builder.Model==null,"Pending browser work has no published model / "+label);
                if(builder.Failed)break;
            }
            clock.Stop();elapsed=clock.Elapsed.TotalMilliseconds;
            Check(check,builder.Complete&&!builder.Failed&&builder.Model!=null,
                "Fresh bounded browser build completes with a model / "+label+" / "+builder.FailureReason);
            Check(check,builder.ItemsPrepared>0||steps==0,"Completed build reports bounded work / "+label);
            var encodersAfter=Encoders();
            Check(check,encodersBefore.Same(encodersAfter),"Converted bounded browser build uses no legacy JSON encoder / "+label+
                " / before="+encodersBefore+" after="+encodersAfter);
            return builder;
        }

        static NativePartBrowserBuild BeginShop(PlayerProfile profile)
            =>NativePartBrowserBuild.Begin(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),
                new UnitPreferences(),Owner(),Prices(profile,"Shop")),new NativePartPreviewCache());

        static NativePartBrowserBuild HoldUntilPrepared(PlayerProfile profile,Action<bool,string> check,string label)
        {
            var builder=BeginShop(profile);int calls=0;
            while((builder.State.ToString()=="Capturing"||builder.ItemsPrepared==0)&&!builder.Failed)
            {
                if(++calls>100000)throw new InvalidOperationException("Browser never reached a real held preparation step: "+label);
                builder.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),
                    new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
                Check(check,!builder.Complete||builder.Model!=null,
                    "A completed model is visible only after its final fence / "+label);
                Check(check,builder.Complete||builder.Model==null,
                    "A held or pending builder does not expose a model / "+label);
            }
            Check(check,!builder.Failed&&builder.State.ToString()=="Preparing"&&builder.ItemsPrepared>0&&builder.Model==null,
                "Stopped between calls after actual model preparation starts / "+label);
            return builder;
        }

        static NativePartBrowserBuild HoldAtState(PlayerProfile profile,NativePartBrowserBuildState target,Action<bool,string> check,
            PartCartLine[] cart=null,bool planned=false,string page="Shop")
        {
            cart??=Array.Empty<PartCartLine>();
            var builder=NativePartBrowserBuild.Begin(Inputs(profile,page,planned,cart),new NativePartPreviewCache());
            int calls=0;
            while(builder.State!=target&&!builder.Failed&&!builder.Complete)
            {
                if(++calls>100000)throw new InvalidOperationException("Browser never reached phase "+target+".");
                builder.Advance(Inputs(profile,page,planned,cart,prices:builder.NeedsFreshDisplayPrices
                    ?Prices(profile,page):Array.Empty<NativePartsPriceFact>()),8,2.0);
            }
            Check(check,!builder.Failed&&!builder.Complete&&builder.State==target&&builder.Model==null&&
                builder.CompletedReadSet==null&&builder.CacheBinding==null,
                "Requested pending phase keeps all outputs private / "+target);
            return builder;
        }

        static void StagedPlanFences(PlayerProfile profile,PartCartLine[] cart,Action<bool,string> check)
        {
            foreach(var phase in new[]{NativePartBrowserBuildState.PricingPlan,NativePartBrowserBuildState.ProjectingPlan,
                NativePartBrowserBuildState.ConstructingModel})
            {
                var builder=HoldAtState(profile,phase,check,cart);
                var fuel=profile.SelectedCar.fuel;
                double original=fuel.litres;
                try
                {
                    fuel.litres=original+.25;
                    builder.Advance(Inputs(profile,"Shop",lines:cart,prices:Array.Empty<NativePartsPriceFact>()),8,2.0);
                    Check(check,builder.Failed&&builder.InputsChanged&&builder.Model==null&&builder.CompletedReadSet==null,
                        "A same-revision fuel edit rejects the detached pending plan at "+phase);
                }
                finally { fuel.litres=original; }
                var cancelled=HoldAtState(profile,phase,check,cart,planned:true);
                cancelled.Cancel();
                cancelled.Advance(Inputs(profile,"Shop",true,cart),8,2.0);
                Check(check,cancelled.State==NativePartBrowserBuildState.Cancelled&&cancelled.Model==null&&
                    cancelled.CompletedReadSet==null&&cancelled.CacheBinding==null,"Cancellation drops the private reference at "+phase);
            }

            var awaitingPrices=HoldAtState(profile,NativePartBrowserBuildState.ConstructingModel,check,cart,planned:true);
            var noPrices=Inputs(profile,"Shop",true,cart,prices:Array.Empty<NativePartsPriceFact>());
            Check(check,!awaitingPrices.NeedsFreshDisplayPrices&&Prices(profile,"Shop").Length>0,
                "The private construction stage can omit available display prices");
            awaitingPrices.Advance(noPrices,8,2.0);
            Check(check,awaitingPrices.State==NativePartBrowserBuildState.ValidatingSetup&&
                awaitingPrices.NeedsFreshDisplayPrices&&awaitingPrices.Model==null,
                "Private construction still requires a full price check before preparation");
            awaitingPrices.Advance(noPrices,8,2.0);
            Check(check,awaitingPrices.InputsChanged&&awaitingPrices.Model==null&&
                awaitingPrices.FailureReason.Contains("price facts changed"),"Missing display prices reject the private model at the full fence");

            var invalid=new[]{new PartCartLine{definitionId="missing-product",install=true}};
            var invalidQuote=HoldAtState(profile,NativePartBrowserBuildState.PricingPlan,check,invalid);
            invalidQuote.Advance(Inputs(profile,"Shop",lines:invalid,prices:Array.Empty<NativePartsPriceFact>()),8,2.0);
            Check(check,invalidQuote.State==NativePartBrowserBuildState.ConstructingModel&&invalidQuote.Model==null,
                "A failed purchase quote skips projection and keeps the current reference private");
            HoldAtState(profile,NativePartBrowserBuildState.ValidatingSetup,check,cart,page:"Inventory").Cancel();
            var sale=new[]{new PartCartLine{action=CartAction.SellUnit,assetId=profile.looseEngineElements.First().element.id}};
            var saleSetup=HoldAtState(profile,NativePartBrowserBuildState.SettingUp,check,sale);
            saleSetup.Advance(Inputs(profile,"Shop",lines:sale),8,2.0);
            Check(check,saleSetup.State==NativePartBrowserBuildState.ValidatingSetup&&saleSetup.Model==null,
                "A sale keeps its quote and projection in one owner turn");
            saleSetup.Cancel();
        }

        static void StagedInventoryPurchaseFences(FixtureState fixture,Action<bool,string> check)
        {
            var profile=fixture.profile;
            var stocked=profile.inventory.market.parts.FirstOrDefault(row=>row!=null&&row.units>0&&row.definitions!=null&&
                row.definitions.Any(id=>profile.catalog.Find(id)!=null));
            Check(check,stocked!=null,"Inventory purchase fixture has live new stock");
            string definitionId=stocked.definitions.First(id=>profile.catalog.Find(id)!=null);
            var dealer=profile.inventory.dealer.FirstOrDefault(row=>row!=null&&row.Id==fixture.usedPartId&&row.IsPart);
            Check(check,dealer!=null,"Inventory purchase fixture has a real used dealer part");
            var inventoryCart=new[]
            {
                new PartCartLine{action=CartAction.NewSet,definitionId=definitionId,quantity=1,install=false},
                new PartCartLine{action=CartAction.BuyUsed,assetId=dealer.Id,definitionId=dealer.DefinitionId,quantity=1,install=false}
            };
            foreach(var mutation in new[]{"new stock","used dealer"})
            {
                PartCartLine[] cart=mutation=="new stock"
                    ?new[]{inventoryCart[0]}
                    :new[]{inventoryCart[1]};
                var held=HoldAtState(profile,NativePartBrowserBuildState.ProjectingPlan,check,cart,
                    planned:true,page:"Inventory");
                long revision=profile.revision;
                int units=stocked.units;float health=dealer.part.condition.health;
                try
                {
                    if(mutation=="new stock")stocked.units=units+1;
                    else dealer.part.condition.health=health-.01f;
                    held.Advance(Inputs(profile,"Inventory",true,cart,
                        prices:Prices(profile,"Inventory")),8,2.0);
                    Check(check,profile.revision==revision&&held.Failed&&held.InputsChanged&&held.Model==null&&
                        held.CompletedReadSet==null&&held.CacheBinding==null,
                        "Same-revision "+mutation+" mutation after PricingPlan rejects before ProjectingPlan publishes");
                }
                finally
                {
                    if(mutation=="new stock")stocked.units=units;
                    else dealer.part.condition.health=health;
                }
            }

            var usedOnly=new[]{inventoryCart[1]};
            var heldUsedOnly=HoldAtState(profile,NativePartBrowserBuildState.ProjectingPlan,check,usedOnly,
                planned:true,page:"Inventory");
            var originalDefinitions=stocked.definitions;
            long usedOnlyRevision=profile.revision;
            try
            {
                stocked.definitions=null;
                heldUsedOnly.Advance(Inputs(profile,"Inventory",true,usedOnly,
                    prices:Array.Empty<NativePartsPriceFact>()),8,2.0);
                Check(check,profile.revision==usedOnlyRevision&&heldUsedOnly.Failed&&heldUsedOnly.InputsChanged&&
                    heldUsedOnly.Model==null&&heldUsedOnly.CompletedReadSet==null&&heldUsedOnly.CacheBinding==null,
                    "BuyUsed-only Inventory plan rejects an aliased market product change after PricingPlan");
            }
            finally{stocked.definitions=originalDefinitions;}

            var installUsed=new[]{new PartCartLine{action=CartAction.BuyUsed,assetId=dealer.Id,
                definitionId=dealer.DefinitionId,quantity=1,install=true}};
            var heldInstall=HoldAtState(profile,NativePartBrowserBuildState.ProjectingPlan,check,installUsed,
                planned:true,page:"Inventory");
            var installInputs=Inputs(profile,"Inventory",true,installUsed,prices:Array.Empty<NativePartsPriceFact>());
            heldInstall.Advance(installInputs,8,2.0);
            Check(check,heldInstall.State==NativePartBrowserBuildState.ConstructingModel&&heldInstall.Model==null,
                "The used-part install projection finishes before construction publishes any output");
            // The move preamble scans engine identities even for a whole used
            // part. A malformed row introduced after projection must invalidate it.
            profile.engines.Add(null);
            try
            {
                heldInstall.Advance(installInputs,8,2.0);
                Check(check,heldInstall.Failed&&heldInstall.InputsChanged&&heldInstall.Model==null,
                    "A same-revision malformed engine row invalidates the pending used-part install plan");
            }
            finally{profile.engines.RemoveAt(profile.engines.Count-1);}

            var cancelled=HoldAtState(profile,NativePartBrowserBuildState.ProjectingPlan,check,inventoryCart,
                planned:true,page:"Inventory");
            cancelled.Cancel();
            cancelled.Advance(Inputs(profile,"Inventory",true,inventoryCart,prices:Prices(profile,"Inventory")),8,2.0);
            Check(check,cancelled.State==NativePartBrowserBuildState.Cancelled&&cancelled.Model==null&&
                cancelled.CompletedReadSet==null&&cancelled.CacheBinding==null,
                "Cancelling a staged sale-free Inventory purchase projection drops all private outputs");

            var constructionFence=HoldAtState(profile,NativePartBrowserBuildState.ConstructingModel,check,
                inventoryCart,planned:true,page:"Inventory");
            Check(check,!constructionFence.NeedsFreshDisplayPrices&&Prices(profile,"Inventory").Length>0,
                "Staged Inventory construction defers display prices until its full setup fence");
            var noPrices=Inputs(profile,"Inventory",true,inventoryCart,prices:Array.Empty<NativePartsPriceFact>());
            constructionFence.Advance(noPrices,8,2.0);
            Check(check,constructionFence.State==NativePartBrowserBuildState.ValidatingSetup&&
                constructionFence.NeedsFreshDisplayPrices&&constructionFence.Model==null,
                "Staged Inventory construction remains private while requesting fresh display prices");
            var changedPrices=Prices(profile,"Inventory");
            changedPrices[0]=new NativePartsPriceFact(changedPrices[0].Source,changedPrices[0].AssetKey,
                changedPrices[0].Price.GetValueOrDefault()+1);
            constructionFence.Advance(Inputs(profile,"Inventory",true,inventoryCart,prices:changedPrices),8,2.0);
            Check(check,constructionFence.Failed&&constructionFence.InputsChanged&&constructionFence.Model==null&&
                constructionFence.FailureReason.Contains("price facts changed"),
                "A changed Inventory display price rejects staged output at the post-construction fence");

            var expected=SynchronousReference(profile,"Inventory",inventoryCart,true,new NativePartPreviewCache());
            var actual=CompleteBuild(profile,"Inventory",inventoryCart,true,check,
                "frozen purchase-only new plus used Inventory projection",out _,out _,out _);
            CompareModels(expected,actual.Model,check,"Inventory purchase-only staged preview against synchronous source");

            var installedCart=new[]{inventoryCart[0]};
            var installedHeld=HoldAtState(profile,NativePartBrowserBuildState.PricingPlan,check,installedCart,
                planned:true,page:"Installed");
            Check(check,installedHeld.State==NativePartBrowserBuildState.PricingPlan&&installedHeld.Model==null,
                "Installed purchase-only basket also enters the staged projection path");
            var installedExpected=SynchronousReference(profile,"Installed",installedCart,true,new NativePartPreviewCache());
            var installedActual=CompleteBuild(profile,"Installed",installedCart,true,check,
                "frozen purchase-only Installed projection",out _,out _,out _);
            CompareModels(installedExpected,installedActual.Model,check,
                "Installed purchase-only staged preview against synchronous source");
            installedHeld.Cancel();

            var mixed=new[]{inventoryCart[0],new PartCartLine{action=CartAction.SellUnit,
                assetId=profile.looseEngineElements.First().element.id}};
            var mixedHeld=HoldAtState(profile,NativePartBrowserBuildState.SettingUp,check,mixed,
                planned:true,page:"Inventory");
            mixedHeld.Advance(Inputs(profile,"Inventory",true,mixed,prices:Prices(profile,"Inventory")),8,2.0);
            Check(check,mixedHeld.State==NativePartBrowserBuildState.ValidatingSetup&&mixedHeld.Model==null,
                "Mixed purchase-and-sale Inventory baskets retain their atomic owner-turn preview path");
            mixedHeld.Cancel();
        }

        static void SetupPhaseFences(PlayerProfile profile,Action<bool,string> check)
        {
            var sequence=BeginShop(profile);int captureCalls=0;
            while(sequence.State==NativePartBrowserBuildState.Capturing&&!sequence.Failed)
            {
                if(++captureCalls>100000)throw new InvalidOperationException("Capture did not yield into typed binding.");
                sequence.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),32,2.0);
            }
            Check(check,sequence.State==NativePartBrowserBuildState.Binding&&sequence.Model==null,"Capture completion yields exactly into Binding");
            sequence.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),32,2.0);
            Check(check,sequence.State==NativePartBrowserBuildState.SettingUp&&sequence.Model==null,"Typed binding yields exactly into SettingUp");
            sequence.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),32,2.0);
            Check(check,sequence.State==NativePartBrowserBuildState.ValidatingSetup&&sequence.Model==null,"Constructor work yields exactly into ValidatingSetup");
            sequence.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),32,2.0);
            Check(check,sequence.State==NativePartBrowserBuildState.Preparing&&sequence.Model==null,"Post-setup fence yields exactly into Preparing");
            int prepareCalls=0;
            while(sequence.State==NativePartBrowserBuildState.Preparing&&!sequence.Failed)
            {
                if(++prepareCalls>100000)throw new InvalidOperationException("Bounded preparation did not reach Publishing.");
                sequence.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),64,2.0);
                Check(check,sequence.Complete||sequence.Model==null,"Preparation output stays private through its yielded chunks");
            }
            Check(check,sequence.State==NativePartBrowserBuildState.Publishing&&sequence.Model==null,"Finished preparation yields exactly into Publishing");
            sequence.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),64,2.0);
            Check(check,sequence.Complete&&sequence.Model!=null,"Publication fence is the only transition that exposes the model");
            var exactReference=SynchronousReference(profile,"Shop",Array.Empty<PartCartLine>(),false,new NativePartPreviewCache());
            CompareModels(exactReference,sequence.Model,check,"six-phase Shop build source parity");

            int boundaryIndex=0;var fuel=profile.SelectedCar.fuel;
            foreach(var boundary in new[]{NativePartBrowserBuildState.Binding,NativePartBrowserBuildState.SettingUp,
                NativePartBrowserBuildState.ValidatingSetup,NativePartBrowserBuildState.Preparing,NativePartBrowserBuildState.Publishing})
            {
                bool editCash=(boundaryIndex++%2)==0;int originalCash=profile.cash;double originalFuel=fuel.litres;
                var builder=HoldAtState(profile,boundary,check);int priorPrepared=builder.ItemsPrepared;
                try
                {
                    if(editCash)profile.cash=checked(originalCash+1);else fuel.litres=originalFuel+.5;
                    builder.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
                    Check(check,builder.Failed&&builder.InputsChanged&&builder.State==NativePartBrowserBuildState.Failed&&builder.Model==null&&
                        builder.CompletedReadSet==null&&builder.CacheBinding==null&&builder.ItemsPrepared==priorPrepared,
                        "Same-revision A-to-B "+(editCash?"cash":"physical fuel")+" mutation at "+boundary+" is rejected at its next full fence before further work or publication");
                }
                finally{profile.cash=originalCash;fuel.litres=originalFuel;}
                builder.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
                Check(check,builder.Failed&&builder.Model==null,"Restoring A after "+boundary+" failure cannot revive private work");
            }
        }

        static void DeferredInventoryPriceFence(PlayerProfile profile,Action<bool,string> check)
        {
            foreach (bool changedPrice in new[] { false, true })
            {
                const string page = "Inventory";
                var builder = NativePartBrowserBuild.Begin(Inputs(profile,page),new NativePartPreviewCache());
                Check(check,!builder.AdvanceCapture(1,2.0)&&builder.CaptureItems==1&&builder.Model==null,
                    "Private Inventory capture advances one item without fresh prices or a visible model");
                int chunks = 0;
                while (!builder.AdvanceCapture(8,2.0))
                    if (builder.Failed || ++chunks > 10000)
                        throw new InvalidOperationException("Inventory capture did not finish: "+builder.FailureReason);
                Check(check,builder.State==NativePartBrowserBuildState.Capturing && builder.Model==null &&
                    builder.CompletedReadSet==null && builder.CacheBinding==null,
                    "Finished Inventory capture exposes neither the model nor its bindings");

                var sources=Inputs(profile,page,prices:Array.Empty<NativePartsPriceFact>());
                while(builder.State!=NativePartBrowserBuildState.Publishing)
                {
                    Check(check,!builder.NeedsFreshDisplayPrices&&builder.Model==null&&
                        builder.CompletedReadSet==null&&builder.CacheBinding==null,
                        "Empty-cart Inventory keeps initial prices private through "+builder.State);
                    builder.Advance(sources,8,2.0);
                    if(builder.Failed||++chunks>10000)
                        throw new InvalidOperationException("Inventory preparation did not finish: "+builder.FailureReason);
                }
                Check(check,builder.NeedsFreshDisplayPrices&&builder.Model==null&&builder.CacheBinding==null,
                    "Publishing needs fresh prices before exposing the prepared Inventory model");

                var prices = Prices(profile,page);
                if (changedPrice)
                {
                    var first = prices[0];
                    prices[0] = new NativePartsPriceFact(first.Source,first.AssetKey,first.Price+1);
                }
                builder.Advance(Inputs(profile,page,prices:prices),8,2.0);
                Check(check,changedPrice
                    ? builder.Failed && builder.InputsChanged && builder.Model==null && builder.FailureReason.Contains("price facts changed")
                    : builder.Complete&&builder.Model!=null&&builder.CompletedReadSet!=null&&builder.CacheBinding!=null,
                    changedPrice ? "A changed external price rejects the Inventory before publication" :
                        "Matching fresh prices publish the complete Inventory model and bindings");
            }

            var held=HoldAtState(profile,NativePartBrowserBuildState.Preparing,check,page:"Inventory");
            var fuel=profile.SelectedCar.fuel;
            double litres=fuel.litres;
            try
            {
                fuel.litres=litres+.25;
                held.Advance(Inputs(profile,"Inventory",prices:Array.Empty<NativePartsPriceFact>()),8,2.0);
                Check(check,held.InputsChanged&&held.Model==null&&held.CacheBinding==null,
                    "Private Inventory preparation still rejects a same-revision source edit without publishing");
            }
            finally { fuel.litres=litres; }

            var cart=new[]{new PartCartLine{action=CartAction.SellUnit,assetId=profile.looseEngineElements.First().element.id}};
            var cartBacked=HoldAtState(profile,NativePartBrowserBuildState.Binding,check,cart,page:"Inventory");
            Check(check,cartBacked.NeedsFreshDisplayPrices,"Cart-backed Inventory retains fresh prices at its private binding boundary");
            cartBacked.Cancel();
        }

        static void ObservedMutationRejectsAndRetry(PlayerProfile profile,Action<bool,string> check,string label,
            Action mutate,Action restore)
        {
            var builder=HoldUntilPrepared(profile,check,label);
            mutate();
            try
            {
                builder.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),
                    new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
                Check(check,builder.Failed&&builder.InputsChanged&&builder.State.ToString()=="Failed"&&builder.Model==null&&
                    !string.IsNullOrEmpty(builder.FailureReason),
                    "Observed same-revision change permanently rejects held private work / "+label);
            }
            finally{restore();}
            builder.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),
                new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
            Check(check,builder.Failed&&builder.Model==null,
                "Restoring A after observing B cannot revive a failed builder / "+label);
            var retry=CompleteBuild(profile,"Shop",Array.Empty<PartCartLine>(),false,check,"fresh retry after "+label,
                out _,out _,out _);
            Check(check,retry.Complete&&retry.Model!=null,"Fresh builder recovers latest state after "+label);
        }

        static void CapturedBThenRestoreARejects(PlayerProfile profile,Action<bool,string> check)
        {
            var fuel=profile.SelectedCar.fuel;double original=fuel.litres;fuel.litres=original+.75;
            NativePartBrowserBuild builder;
            try{builder=BeginShop(profile);}
            finally{fuel.litres=original;}
            int calls=0;
            while(!builder.Complete&&!builder.Failed)
            {
                if(++calls>100000)throw new InvalidOperationException("Capture of B snapshot failed to terminate.");
                builder.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),
                    new UnitPreferences(),Owner(),Prices(profile,"Shop")),8,2.0);
                Check(check,builder.Complete||builder.Model==null,"B snapshot remains private until finish fence");
            }
            Check(check,builder.Failed&&builder.InputsChanged&&builder.Model==null&&!string.IsNullOrEmpty(builder.FailureReason),
                "Facts captured while B was present reject after A is restored before final publication");
            var retry=CompleteBuild(profile,"Shop",Array.Empty<PartCartLine>(),false,check,
                "capture-B restore-A retry",out _,out _,out _);
            Check(check,retry.Complete,"A fresh capture after the B mismatch succeeds");
        }

        static string BuildTiming(NativePartBrowserBuild builder,string page,int steps,double wall)
            =>$"page={page} state={builder.State} captureItems={builder.CaptureItems}/{builder.CaptureTotal} visibleEntries={builder.ItemsPrepared} preparationItems={builder.PreparationItems} calls={steps} capture={builder.CaptureMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms captureMax={builder.LargestCaptureStepMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms validation={builder.ValidationMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms validationMax={builder.LargestValidationMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms modelSetup={builder.ModelSetupMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms prep={builder.PreparationMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms prepMax={builder.LargestPreparationStepMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms publishValidation={builder.PublishValidationMilliseconds.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms wall={wall.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)}ms; descriptive only, wall includes check callbacks, no threshold";

        static NewPartStock FindHeldAliasFixture(PlayerProfile profile,Action<bool,string> check,out string alias)
        {
            var row=profile.inventory.market.parts.FirstOrDefault(s=>s!=null&&s.units>1&&s.definitions!=null&&s.definitions.Count>1);
            Check(check,row!=null,"Fixture has a stocked multi-alias market row for held-supply coverage");
            alias=row.definitions.First(id=>profile.catalog.Find(id)!=null);
            return row;
        }

        static void SetHeldAliasFixture(PlayerProfile profile,string alias,Action<bool,string> check)
        {
            profile.inventory.cart=new CartReservationState{version=1,createdRun=profile.vehicleStock.completedRuns,
                expiresRun=profile.vehicleStock.completedRuns+CartReservations.LifetimeRaces,
                generation=profile.inventory.market.generation,carId=profile.SelectedCar.instanceId,
                lines=new List<PartCartLine>{new PartCartLine{action=CartAction.NewUnits,definitionId=alias,quantity=1}},
                supply=new List<ReservedPartSupply>{new ReservedPartSupply{definitionId=alias,units=1,
                    generation=profile.inventory.market.generation}}};
            profile.inventory.usingCartReservation=false;
            Check(check,CartReservations.Active(profile)&&CartReservations.Held(profile,profile.catalog.Find(alias))==1,
                "Alias reservation is live and held by the selected product group");
        }

        public static void RunUnitProjectionOracle(Action<bool,string> check,string fixtureDirectory)
        {
            var fixture=Fixture();
            foreach(var unused in MarketCatalogLayout.WarmSteps(fixture.catalog)){}
            var builder=CompleteBuild(fixture.profile,"Shop",Array.Empty<PartCartLine>(),false,check,
                "focused independent unit oracle",out _,out _,out _);
            CompareUnitWithFullFixtureOracle(fixture.profile,builder.Model,"used:"+fixture.usedUnitId,check,"focused dealer engine member");
            CompareUnitWithFullFixtureOracle(fixture.profile,builder.Model,"used:"+fixture.usedTireId,check,"focused dealer tire");
        }

        public static void RunReadyConstructorOracle(Action<bool,string> check,string fixtureDirectory)
        {
            var fixture=Fixture();var profile=fixture.profile;
            foreach(var unused in MarketCatalogLayout.WarmSteps(fixture.catalog)){}
            Check(check,MarketCatalogLayout.TryCaptureReadyContentToken(fixture.catalog,out var token)&&token.MatchesCurrent(fixture.catalog),
                "Ready constructor oracle borrows validated authored groups");
            var group=token.ShopGroups.First(g=>g.DefinitionIds.Count>=3);
            var a=fixture.catalog.Find(group.DefinitionIds[0]);
            var b=fixture.catalog.Find(group.DefinitionIds[1]);
            var c=fixture.catalog.Find(group.DefinitionIds[2]);
            var absent=fixture.catalog.Find(token.ShopGroups.First(g=>!ReferenceEquals(g,group)).DefinitionIds[0]);
            var definitions=new[]{a,b,c,absent};
            var priorMarket=profile.inventory.market;var priorCart=profile.inventory.cart;
            int priorGeneration=profile.vehicleStock.generation,priorRuns=profile.vehicleStock.completedRuns;
            string beforeProfile=TypedOutput(profile);
            try
            {
                profile.vehicleStock.generation=1;profile.vehicleStock.completedRuns=3;
                var first=new NewPartStock{definitions=new List<string>{a.id},units=5,initialUnits=5,deliveryPercent=5};
                var direct=new NewPartStock{definitions=new List<string>{b.id},units=7,initialUnits=7,deliveryPercent=10};
                profile.inventory.market=new PartsStockState{version=2,seed=priorMarket.seed,generation=1,
                    guaranteeAtRefresh=priorMarket.guaranteeAtRefresh,parts=new List<NewPartStock>{first,direct}};
                profile.inventory.cart=new CartReservationState{version=1,carId=profile.SelectedCar.instanceId,
                    createdRun=3,expiresRun=3+CartReservations.LifetimeRaces,generation=1,
                    lines=new List<PartCartLine>{new PartCartLine{action=CartAction.NewUnits,definitionId=b.id,quantity=3}},
                    supply=new List<ReservedPartSupply>{new ReservedPartSupply{definitionId=a.id,units=1,generation=0},
                        new ReservedPartSupply{definitionId=b.id,units=2,generation=1}}};
                Check(check,CartReservations.Active(profile),"Ready constructor oracle has an actual active mixed-generation hold");
                foreach(bool includeReserved in new[]{false,true})
                {
                    // The independent public constructor may warm its legacy index;
                    // reset it before the exact constructor under test and counters.
                    profile.inventory.market.index=null;
                    var legacy=new PartsMarket.Ledger(profile,includeReserved);
                    var legacyAvailable=definitions.Select(legacy.Available).ToArray();
                    var legacyQuotes=definitions.Select(d=>legacy.Quote(d,3,125,2)).ToArray();
                    profile.inventory.market.index=null;
                    string heldState=TypedOutput(profile.inventory.cart);
                    var encoders=Encoders();
                    var ready=new PartsMarket.Ledger(profile,includeReserved,token.ShopGroups,token.ShopGroupById);
                    var available=definitions.Select(ready.Available).ToArray();
                    var quotes=definitions.Select(d=>ready.Quote(d,3,125,2)).ToArray();
                    var currentHeld=definitions.Select(d=>ready.Held(d,true)).ToArray();
                    var allHeld=definitions.Select(d=>ready.Held(d)).ToArray();
                    Check(check,encoders.Same(Encoders())&&profile.inventory.market.index==null,
                        "Ready constructor and every lookup keep a cold market index and use zero key/encoder calls / reserved="+includeReserved);
                    int[] expectedAvailable=includeReserved?new[]{6,7,6,0}:new[]{5,5,5,0};
                    int[] expectedCost=includeReserved?new[]{250,250,250,276}:new[]{253,255,253,276};
                    int[] expectedLocal=includeReserved?new[]{6,6,6,0}:new[]{5,5,5,0};
                    for(int i=0;i<definitions.Length;i++)
                    {
                        var actual=quotes[i];var expected=legacyQuotes[i];
                        Check(check,available[i]==legacyAvailable[i]&&available[i]==expectedAvailable[i],
                            "Ready-before-holds exact quantity, direct-ID precedence, first-alias fallback or missing stock / reserved="+includeReserved+" index="+i);
                        Check(check,actual.cost==expected.cost&&actual.fee==expected.fee&&actual.localUnits==expected.localUnits&&
                            actual.expressUnits==expected.expressUnits&&actual.cost==expectedCost[i]&&
                            actual.fee==expectedCost[i]-250&&actual.localUnits==expectedLocal[i]&&actual.expressUnits==6-expectedLocal[i],
                            "Ready-before-holds quote equals legacy and independent fixed arithmetic / reserved="+includeReserved+" index="+i);
                    }
                    Check(check,TypedOutput(currentHeld)==TypedOutput(new[]{0,2,0,0})&&TypedOutput(allHeld)==TypedOutput(new[]{1,2,1,0}),
                        "Ready constructor filters current holds and retains prior-generation holds exactly / reserved="+includeReserved);
                    Check(check,first.units==5&&direct.units==7&&TypedOutput(profile.inventory.cart)==heldState,
                        "Ready constructor quotes never consume stock or reservations / reserved="+includeReserved);
                }
            }
            finally
            {
                profile.inventory.market=priorMarket;profile.inventory.cart=priorCart;
                profile.vehicleStock.generation=priorGeneration;profile.vehicleStock.completedRuns=priorRuns;
            }
            Check(check,TypedOutput(profile)==beforeProfile,"Ready constructor oracle restores the exact isolated fixture");
            int cash=profile.cash;
            ObservedMutationRejectsAndRetry(profile,check,"focused one-item held preparation",
                ()=>profile.cash=cash+1,()=>profile.cash=cash);
        }

        public static void Run(Action<bool,string> check,string fixtureDirectory)
        {
            if(check==null)throw new ArgumentNullException(nameof(check));
            if(string.IsNullOrWhiteSpace(fixtureDirectory))throw new ArgumentException("Isolated fixture directory is required.",nameof(fixtureDirectory));
            var fixture=Fixture();var profile=fixture.profile;var catalog=fixture.catalog;
            foreach(var unused in MarketCatalogLayout.WarmSteps(catalog)){}
            foreach(string page in new[]{"Shop","Inventory","Installed"})
            {
                var lines=Array.Empty<PartCartLine>();
                var oracleCache=new NativePartPreviewCache();
                var expected=SynchronousReference(profile,page,lines,false,oracleCache);
                var builder=CompleteBuild(profile,page,lines,false,check,"empty cart / "+page,
                    out double elapsed,out int steps,out int largestStep,page=="Shop"?1:32);
                CompareModels(expected,builder.Model,check,page);
                if(page=="Shop")
                {
                    EvaluateAndCompare(profile,expected,builder.Model,"used:"+fixture.usedUnitId,check,"used engine member comparison / Shop");
                    EvaluateAndCompare(profile,expected,builder.Model,"used:"+fixture.usedTireId,check,"used tire comparison / Shop");
                    CompareUnitWithFullFixtureOracle(profile,builder.Model,"used:"+fixture.usedUnitId,check,"dealer engine member");
                    CompareUnitWithFullFixtureOracle(profile,builder.Model,"used:"+fixture.usedTireId,check,"dealer retained-condition tire");
                    var newPiston=expected.Entries.First(e=>e.Source=="New"&&e.Definition.category==PartCategory.Pistons);
                    EvaluateAndCompare(profile,expected,builder.Model,newPiston.Id,check,"new fitted-spec comparison / Shop");
                    var fittedPistonId=profile.componentsPart(PartCategory.Pistons).definitionId;
                    var fittedPiston=expected.Entries.First(e=>e.Source=="New"&&e.Definition.id==fittedPistonId);
                    CompareNewUnitDraftIsolation(profile,expected,builder.Model,fittedPiston.Id,check,
                        "reopened individual piston detail preview / Shop");
                }
                else if(page=="Inventory")
                {
                    EvaluateAndCompare(profile,expected,builder.Model,fixture.pistonUnitId,check,"owned engine member comparison / Inventory");
                    EvaluateAndCompare(profile,expected,builder.Model,fixture.tireUnitId,check,"owned used tire comparison / Inventory");
                    EvaluateAndCompare(profile,expected,builder.Model,fixture.ownedPartId,check,"owned part sale comparison / Inventory");
                    CompareUnitWithFullFixtureOracle(profile,builder.Model,fixture.pistonUnitId,check,"owned engine member");
                    CompareUnitWithFullFixtureOracle(profile,builder.Model,fixture.tireUnitId,check,"owned retained-condition tire");
                }
                else
                {
                    var fitted=expected.Entries.First(e=>e.Source=="Installed"&&e.Definition.category==PartCategory.Pistons);
                    EvaluateAndCompare(profile,expected,builder.Model,fitted.Id,check,"installed physical part comparison / Installed");
                }
                check(true,"Bounded build timing / "+BuildTiming(builder,page,steps,elapsed)+
                    " entries="+builder.Model.Entries.Count+" max-visible-entries-per-call="+largestStep);
            }

            var plannedReference=SynchronousReference(profile,"Shop",Array.Empty<PartCartLine>(),true,new NativePartPreviewCache());
            var plannedBuild=CompleteBuild(profile,"Shop",Array.Empty<PartCartLine>(),true,check,
                "empty cart planned reference / Shop",out _,out _,out _);
            CompareModels(plannedReference,plannedBuild.Model,check,"Shop empty cart planned reference");
            var modeFence=HoldUntilPrepared(profile,check,"planned reference mode");
            modeFence.Advance(Inputs(profile,"Shop",true,Array.Empty<PartCartLine>(),
                new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
            Check(check,modeFence.Failed&&modeFence.Model==null,
                "Changing planned/current mode rejects held browser preparation");

            SetupPhaseFences(profile,check);
            DeferredInventoryPriceFence(profile,check);

            int cash=profile.cash;
            ObservedMutationRejectsAndRetry(profile,check,"same-revision cash A-B-A",
                ()=>profile.cash=cash+1,()=>profile.cash=cash);
            var marketRow=profile.inventory.market.parts.First(row=>row!=null);
            int marketUnits=marketRow.units;
            ObservedMutationRejectsAndRetry(profile,check,"direct market units A-B-A",
                ()=>marketRow.units=marketUnits+1,()=>marketRow.units=marketUnits);
            var authored=catalog.parts[0];int authoredPrice=authored.price;
            ObservedMutationRejectsAndRetry(profile,check,"direct authored price A-B-A",
                ()=>authored.price=authoredPrice+1,()=>authored.price=authoredPrice);
            CapturedBThenRestoreARejects(profile,check);

            var checkpoint=new RunCheckpoint{settled=false};profile.runCheckpoints.Add(checkpoint);
            var unsettledReference=SynchronousReference(profile,"Inventory",Array.Empty<PartCartLine>(),false,new NativePartPreviewCache());
            var unsettledBuild=CompleteBuild(profile,"Inventory",Array.Empty<PartCartLine>(),false,check,
                "unsettled run blocks unit preview / Inventory",out _,out _,out _);
            CompareModels(unsettledReference,unsettledBuild.Model,check,"Inventory with unsettled run");
            string runBlockedProfile=TypedOutput(profile);
            EvaluateAndCompare(profile,unsettledReference,unsettledBuild.Model,fixture.pistonUnitId,check,
                "unsettled run blocks unit preview / Inventory");
            var blockedUnit=unsettledBuild.Model.Entries.First(e=>e.Id==fixture.pistonUnitId);
            Check(check,blockedUnit.Proposed==null&&blockedUnit.Reason.Contains("Close the active run")&&
                TypedOutput(profile)==runBlockedProfile,
                "Unsettled run forbids typed used-unit preview without healing or changing any live profile data");
            var staleCheckpoint=HoldUntilPrepared(profile,check,"run checkpoint settled scope");
            // This is a same-revision mutation of the only run-checkpoint field
            // consumed by the exact typed unit-install preview guard.
            checkpoint.settled=true;
            try
            {
                staleCheckpoint.Advance(Inputs(profile,"Shop",false,Array.Empty<PartCartLine>(),
                    new UnitPreferences(),Owner(),Prices(profile,"Shop")),1,2.0);
                Check(check,staleCheckpoint.Failed&&staleCheckpoint.Model==null,
                    "Changing the held-run checkpoint settled value rejects browser work");
            }
            finally{checkpoint.settled=false;profile.runCheckpoints.Remove(checkpoint);}

            var holdRow=FindHeldAliasFixture(profile,check,out _);
            int availableBeforeHold=holdRow.units;
            var noHoldReference=SynchronousReference(profile,"Shop",Array.Empty<PartCartLine>(),false,new NativePartPreviewCache());
            var noHoldBuild=CompleteBuild(profile,"Shop",Array.Empty<PartCartLine>(),false,check,
                "empty cart with independent active hold / Shop",out _,out _,out _);
            CompareModels(noHoldReference,noHoldBuild.Model,check,"Shop active alias hold");
            var beforeHoldEntry=noHoldBuild.Model.Entries.FirstOrDefault(e=>e.Source=="New"&&holdRow.definitions.Contains(e.Definition.id));
            Check(check,beforeHoldEntry!=null&&holdRow.definitions.Any(id=>id!=beforeHoldEntry.Definition.id),
                "Held-stock fixture has a distinct alias from the live product representative");
            string heldAlias=holdRow.definitions.First(id=>id!=beforeHoldEntry.Definition.id);
            var priorHold=profile.inventory.cart;bool priorUsingReservation=profile.inventory.usingCartReservation;
            IReadOnlyList<MarketCatalogLayout.ReadyProductGroup> readyGroups;
            IReadOnlyDictionary<string,MarketCatalogLayout.ReadyProductGroup> readyGroupById;
            Check(check,MarketCatalogLayout.TryReadyShopProductGroups(catalog,out readyGroups,out readyGroupById),
                "Fixture has a complete immutable ready Shop alias snapshot");
            var invalidBindProbe=new PartsMarket.Ledger(profile,false);
            try
            {
                SetHeldAliasFixture(profile,heldAlias,check);
                var holdReference=SynchronousReference(profile,"Shop",Array.Empty<PartCartLine>(),false,new NativePartPreviewCache());
                var savedMarketIndex=profile.inventory.market.index;
                try
                {
                    // The public held-stock oracle above may have warmed this
                    // legacy index. Clear it only during the converted path so
                    // the ready-ledger test proves it needs no fallback lookup.
                    profile.inventory.market.index=null;
                    var noKeyBefore=Encoders();bool rejectedPartialReady=false;
                    try{_ = new PartsMarket.Ledger(profile,false,readyGroups,null);}
                    catch(InvalidOperationException){rejectedPartialReady=true;}
                    bool rejectedInvalidBind=!invalidBindProbe.BindReadyProductGroups(null,readyGroupById);
                    var noKeyAfter=Encoders();
                    Check(check,rejectedPartialReady&&rejectedInvalidBind&&noKeyBefore.Same(noKeyAfter)&&profile.inventory.market.index==null,
                        "Partial ready-ledger arguments and invalid binding fail closed without key lookup, encoding or market-index mutation");
                    var holdBuild=CompleteBuild(profile,"Shop",Array.Empty<PartCartLine>(),false,check,
                        "empty cart with active alias hold / cold legacy index / Shop",out _,out _,out _);
                    Check(check,profile.inventory.market.index==null,
                        "Ready alias binding resolves active holds without warming the legacy market index");
                    CompareModels(holdReference,holdBuild.Model,check,"Shop active alias hold");
                    var heldEntry=holdBuild.Model.Entries.FirstOrDefault(e=>e.Source=="New"&&holdRow.definitions.Contains(e.Definition.id));
                    Check(check,beforeHoldEntry!=null&&heldEntry!=null&&beforeHoldEntry.StockUnits==availableBeforeHold&&
                        heldEntry.StockUnits==Math.Max(0,availableBeforeHold-1),
                        "An active alias hold reduces the matching empty-cart browser offer exactly once");
                }
                finally{profile.inventory.market.index=savedMarketIndex;}
            }
            finally{profile.inventory.cart=priorHold;profile.inventory.usingCartReservation=priorUsingReservation;}

            var legacyLines=new[]{new PartCartLine{definitionId=catalog.Id(profile.SelectedCar.vehicleId,PartCategory.HeadIntake,1),install=true}};
            StagedPlanFences(profile,legacyLines,check);
            StagedInventoryPurchaseFences(fixture,check);
            var legacy=SynchronousReference(profile,"Shop",legacyLines,true,new NativePartPreviewCache());
            var livePlan=CompleteBuild(profile,"Shop",legacyLines,true,check,"nonempty cart planned reference / Shop",out _,out _,out _);
            Check(check,livePlan.Model.TypedPlan!=null&&livePlan.Model.PlanError==null,"Bounded live browser publishes a valid nonempty planned reference");
            CompareModels(legacy,livePlan.Model,check,"Shop nonempty cart planned reference");
            var missingOffer=new[]{new PartCartLine{definitionId="missing-offer",install=true}};
            var invalidLegacy=SynchronousReference(profile,"Shop",missingOffer,true,new NativePartPreviewCache());
            var invalidPlan=CompleteBuild(profile,"Shop",missingOffer,true,check,"invalid cart planned reference / Shop",out _,out _,out _);
            Check(check,invalidPlan.Model.TypedPlan==null&&invalidPlan.Model.TypedBrowser.Reference==null&&invalidPlan.Model.PlanError==invalidLegacy.PlanError,
                "Bounded live browser reports an invalid plan and keeps its proposed reference unavailable");

            var availableTire=profile.looseEngineElements.First(u=>u.element.id==fixture.tireUnitId);
            var availablePiston=profile.looseEngineElements.First(u=>u.element.id==fixture.pistonUnitId);
            Check(check,availableTire.tire!=null&&availableTire.tireUnit&&availablePiston.element!=null,
                "Fixture has real used tire condition and fitted-spec engine member unit");

            // Keep the legacy multi-position path as an independent fixture oracle.
            var pistonDefinition=catalog.Find(availablePiston.definitionId);
            var availablePositions=InventoryUnits.Positions(profile,profile.SelectedCar,pistonDefinition.id,availablePiston.element.role);
            if(availablePositions.Length>1)
            {
                var legacyModel=SynchronousReference(profile,"Shop",Array.Empty<PartCartLine>(),false,new NativePartPreviewCache());
                var offer=legacyModel.Entries.First(e=>e.Source=="New"&&e.Definition.id==pistonDefinition.id);
                int before=NativePartBrowser.LegacyCartPreviewCount;
                var preview=legacyModel.PreviewNewUnit(offer,availablePiston.element.role,availablePositions.Take(2));
                Check(check,preview.Proposed!=null&&NativePartBrowser.LegacyCartPreviewCount==before+1,
                    "Independent multi-position reference executes its legacy behavior outside the live encoder gate");
            }
            else check(true,"Multi-position PreviewNewUnit legacy case unavailable for this authored vehicle; converted-path encoder checks remain independent");
        }
    }
#endif
}
