#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Focused Editor-only checks for the S07 physical part codecs.</summary>
    public static class TypedPhysicalPartChecks
    {
        static int count;
        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("S07 physical part check failed: " + message);
            count++;
        }

        static void Throws<T>(Action action) where T : Exception
        {
            try { action(); } catch (T) { count++; return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name + ".");
        }

        static string[] Tags = { "Piston", "ConnectingRod", "PistonRing", "Bearing", "Valve", "ValveSpring", "ValveSeal", "Follower", "Wheel", "Ignition", "SparkPlug", "GlowPlug", "FuelSystem", "Tire" };
        static EngineElement Member(int tag, string id)
        {
            EngineElement e;
            switch (tag)
            {
                case 1:e=new PistonElement();break; case 2:e=new ConnectingRodElement();break;
                case 3:e=new PistonRingElement();break; case 4:e=new BearingElement();break;
                case 5:e=new ValveElement();break; case 6:e=new ValveSpringElement();break;
                case 7:e=new ValveSealElement();break; case 8:e=new FollowerElement();break;
                case 9:e=new WheelElement();break; case 10:e=new IgnitionElement();break;
                case 11:e=new SparkPlugElement();break; case 12:e=new GlowPlugElement();break;
                case 13:e=new FuelSystemElement();break; default:e=new TireCondition();break;
            }
            e.id=id; e.definitionId="member-def-"+tag; e.role=tag==9?"wheel":tag==14?"tire":Tags[tag-1].ToLowerInvariant();
            e.cylinder=tag==9?2:tag==14?-1:3; e.valve=tag==5||tag==6||tag==7||tag==8?1:-1;
            e.health=BitConverter.Int32BitsToSingle(unchecked((int)0x3f000001));
            e.severity=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
            e.wearRemainder=BitConverter.Int64BitsToDouble(long.MinValue);
            if(e is TireCondition tire)
            {
                tire.failed=true; tire.failureReason=""; tire.temperatureC=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000011));
                tire.slipEnergyJ=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000012));
                tire.distanceM=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000013));
                tire.lastContactWorkJ=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000014));
                tire.consumedLife=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000015));
                tire.runningSeconds=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000016));
            }
            return e;
        }

        static bool SameMember(EngineElement a, EngineElement b)
        {
            if(a==null||b==null||a.GetType()!=b.GetType())return false;
            if(a.id!=b.id||a.definitionId!=b.definitionId||a.role!=b.role||a.cylinder!=b.cylinder||a.valve!=b.valve||a.fault!=b.fault||
                BitConverter.SingleToInt32Bits(a.health)!=BitConverter.SingleToInt32Bits(b.health)||BitConverter.SingleToInt32Bits(a.severity)!=BitConverter.SingleToInt32Bits(b.severity)||BitConverter.DoubleToInt64Bits(a.wearRemainder)!=BitConverter.DoubleToInt64Bits(b.wearRemainder))return false;
            if(a is TireCondition x&&b is TireCondition y)return x.failed==y.failed&&x.failureReason==y.failureReason&&
                BitConverter.DoubleToInt64Bits(x.temperatureC)==BitConverter.DoubleToInt64Bits(y.temperatureC)&&BitConverter.DoubleToInt64Bits(x.slipEnergyJ)==BitConverter.DoubleToInt64Bits(y.slipEnergyJ)&&
                BitConverter.DoubleToInt64Bits(x.distanceM)==BitConverter.DoubleToInt64Bits(y.distanceM)&&BitConverter.DoubleToInt64Bits(x.lastContactWorkJ)==BitConverter.DoubleToInt64Bits(y.lastContactWorkJ)&&
                BitConverter.DoubleToInt64Bits(x.consumedLife)==BitConverter.DoubleToInt64Bits(y.consumedLife)&&BitConverter.DoubleToInt64Bits(x.runningSeconds)==BitConverter.DoubleToInt64Bits(y.runningSeconds);
            return !(a is TireCondition)&&!(b is TireCondition);
        }

        static TypedStateRecord Replace(TypedStateRecord r,string name,TypedStateField field)
            =>new TypedStateRecord(r.TableName,r.RecordKey,r.Fields().Select(f=>f.Name==name?field:f));

        static void MemberRoundTrips()
        {
            for(int tag=1;tag<=14;tag++)
            {
                var source=Member(tag,"member-"+tag);
                if (tag == 1) source.fault = ElementFault.CompressionLeak;
                if (tag == 2) source.fault = ElementFault.Seized;
                if (tag == 5) source.fault = ElementFault.DroppedValve;
                if (tag == 6) source.fault = ElementFault.WeakSpring;
                var row=TypedPartMemberRecord.Capture(source,"part-owner",tag-1);
                string parent;long? order;
                var restored=TypedPartMemberRecord.Restore(row,out parent,out order);
                Check(row.ReadInt64("type_tag") == tag && SameMember(source,restored)
                    && parent == "part-owner" && order == tag - 1, "concrete tag " + tag + " preserves identity and condition");
            }
            var loose=Member(9,"loose-wheel");loose.cylinder=-1;
            string looseParent;long? looseOrder;
            var looseRestored=TypedPartMemberRecord.Restore(TypedPartMemberRecord.Capture(loose,null,null),out looseParent,out looseOrder);
            Check(looseParent==null&&!looseOrder.HasValue&&SameMember(loose,looseRestored),"loose wheel position and nullable parent/order remain distinct");
            var invalid=Member(9,"bad-wheel");invalid.fault=ElementFault.Seized;
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Capture(invalid,"p",0));
            var valid=TypedPartMemberRecord.Capture(Member(1,"bad-key"),"p",0);
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(new TypedStateRecord(valid.TableName,"wrong",valid.Fields()),out looseParent,out looseOrder));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Capture(Member(1,"bad-parent"),null,0));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Capture(Member(1,"bad-order"),"p",-1));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(valid,"type_tag",TypedStateField.Int64("type_tag",99)),out looseParent,out looseOrder));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(valid,"type_tag",TypedStateField.Text("type_tag","1")),out looseParent,out looseOrder));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(valid,"fault",TypedStateField.Int64("fault",1L<<40)),out looseParent,out looseOrder));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(valid,"health_bits",TypedStateField.Int64("health_bits",1L<<40)),out looseParent,out looseOrder));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(valid,"tire_failed",TypedStateField.Int64("tire_failed",0)),out looseParent,out looseOrder));
            var tire=TypedPartMemberRecord.Capture(Member(14,"tire-bad-shape"),"p",0);
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(tire,"tire_failed",TypedStateField.Null("tire_failed")),out looseParent,out looseOrder));
            Throws<InvalidDataException>(()=>TypedPartMemberRecord.Restore(Replace(tire,"fault",TypedStateField.Int64("fault",(long)ElementFault.Seized)),out looseParent,out looseOrder));
        }

        static void PartRoundTrips()
        {
            var p=new PartInstance{instanceId="part\0é",definitionId="def-1",storageId="bay\0",location=PartLocation.Inventory,ownerId=null,slot="",condition=new ComponentCondition()};
            p.condition.health=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));p.condition.failed=true;p.condition.failureReason="fault\0é";
            p.condition.runningSeconds=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000002));
            p.condition.distanceM=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000003));
            p.condition.stressExposure=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000004));
            p.condition.temperatureC=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000005));
            p.condition.slipEnergyJ=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000006));
            p.condition.deposits=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000007));
            p.condition.leakSeverity=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000008));
            p.condition.adjustmentError=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000009));
            p.condition.serviceWearRemainder=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe000000000000a));p.condition.serviceCount=2;p.condition.reconditionCount=3;p.condition.lastService=null;
            p.condition.clutch=new ClutchConditionState{version=1,oilLitres=BitConverter.Int64BitsToDouble(long.MinValue),oilCondition=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000001))};
            p.condition.elements=new EngineElement[0];
            var hw=TypedPartRecord.CaptureHardware(p,17);
            var condition=TypedPartRecord.CaptureCondition(p.instanceId,p.condition);
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(new TypedStateRecord(hw.TableName,"wrong",hw.Fields()),condition,Array.Empty<TypedStateRecord>(),out _));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(hw,new TypedStateRecord(condition.TableName,"other",condition.Fields()),Array.Empty<TypedStateRecord>(),out _));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(Replace(hw,"location",TypedStateField.Text("location","0")),condition,Array.Empty<TypedStateRecord>(),out _));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(hw,Replace(condition,"failed",TypedStateField.Int64("failed",2)),Array.Empty<TypedStateRecord>(),out _));
            Check(hw.ReadText("part_id")==p.instanceId&&hw.ReadInt64("owned_order")==17,"hardware preserves embedded NUL, UTF-8 identity and ownership order");
            var restored=TypedPartRecord.Restore(hw,condition,Array.Empty<TypedStateRecord>(),out long? ownedOrder);
            Check(ownedOrder==17&&restored.instanceId==p.instanceId&&restored.definitionId==p.definitionId&&restored.storageId==p.storageId&&restored.ownerId==null&&restored.slot=="","part hardware round trips nullable and empty location fields");
            Check(BitConverter.SingleToInt32Bits(restored.condition.health)==BitConverter.SingleToInt32Bits(p.condition.health)&&restored.condition.failed&&restored.condition.failureReason==p.condition.failureReason&&
                BitConverter.DoubleToInt64Bits(restored.condition.temperatureC)==BitConverter.DoubleToInt64Bits(p.condition.temperatureC)&&restored.condition.lastService==null,"component condition preserves exact float/double bits, faults and null text");
            Check(restored.condition.clutch!=null&&BitConverter.DoubleToInt64Bits(restored.condition.clutch.oilLitres)==long.MinValue&&restored.condition.clutch.version==1,"clutch row restores all-or-none fields including negative zero");
            var absent=new ComponentCondition{elements=null};
            var absentRow=TypedPartRecord.CaptureCondition("absent",absent);
            var absentPart=TypedPartRecord.Restore(TypedPartRecord.CaptureHardware(new PartInstance{instanceId="absent",definitionId="d",location=PartLocation.Inventory,condition=absent},null),absentRow,Array.Empty<TypedStateRecord>(),out _);
            Check(absentPart.condition.elements==null,"members absent remains SQL NULL state rather than empty list");
            var noClutch=new ComponentCondition{elements=Array.Empty<EngineElement>()};
            var noClutchRow=TypedPartRecord.CaptureCondition("no-clutch",noClutch);
            Check(TypedPartRecord.Restore(TypedPartRecord.CaptureHardware(new PartInstance{instanceId="no-clutch",definitionId="d",location=PartLocation.Inventory,condition=noClutch},null),noClutchRow,Array.Empty<TypedStateRecord>(),out _).condition.clutch==null,"absent clutch remains absent");
            var partial=Replace(noClutchRow,"clutch_version",TypedStateField.Int64("clutch_version",1));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(TypedPartRecord.CaptureHardware(new PartInstance{instanceId="no-clutch",definitionId="d",location=PartLocation.Inventory,condition=noClutch},null),partial,Array.Empty<TypedStateRecord>(),out _));
            var emptyMembers=new ComponentCondition{elements=Array.Empty<EngineElement>()};
            var emptyRows=TypedPartRecord.CaptureCondition("empty-members",emptyMembers);
            var emptyRestored=TypedPartRecord.Restore(TypedPartRecord.CaptureHardware(new PartInstance{instanceId="empty-members",definitionId="d",location=PartLocation.Inventory,condition=emptyMembers},null),emptyRows,Array.Empty<TypedStateRecord>(),out _);
            Check(emptyRestored.condition.elements!=null&&emptyRestored.condition.elements.Length==0,"present but empty member collection remains distinct from absent members");
            var orderedPart=new PartInstance{instanceId="ordinal",definitionId="d",location=PartLocation.Inventory,condition=new ComponentCondition{elements=new EngineElement[]{Member(1,"ord-a"),Member(2,"ord-b")}}};
            var orderedHardware=TypedPartRecord.CaptureHardware(orderedPart,null);var orderedCondition=TypedPartRecord.CaptureCondition(orderedPart.instanceId,orderedPart.condition);
            var ord0=TypedPartMemberRecord.Capture(orderedPart.condition.elements[0],orderedPart.instanceId,0);
            var ord1=TypedPartMemberRecord.Capture(orderedPart.condition.elements[1],orderedPart.instanceId,1);
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(orderedHardware,orderedCondition,new[]{ord0,Replace(ord1,"member_order",TypedStateField.Int64("member_order",0))},out _));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(orderedHardware,orderedCondition,new[]{ord0,Replace(ord1,"member_order",TypedStateField.Int64("member_order",2))},out _));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(orderedHardware,orderedCondition,new[]{ord0,Replace(ord1,"part_id",TypedStateField.Text("part_id","wrong-parent"))},out _));
            var rootCollision = TypedPartMemberRecord.Capture(Member(2, orderedPart.instanceId), orderedPart.instanceId, 1);
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(orderedHardware,orderedCondition,new[]{ord0,rootCollision},out _));
            var repeatedIdentity = TypedPartMemberRecord.Capture(Member(2, ord0.RecordKey), orderedPart.instanceId, 1);
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(orderedHardware,orderedCondition,new[]{ord0,repeatedIdentity},out _));
            var missingArray = Replace(orderedCondition,"members_present",TypedStateField.Int64("members_present",0));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(orderedHardware,missingArray,new[]{ord0,ord1},out _));
            var unknownVersion = Replace(orderedHardware,"value_version",TypedStateField.Int64("value_version",2));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(unknownVersion,orderedCondition,new[]{ord0,ord1},out _));
            var invalidClutch = Replace(condition,"clutch_version",TypedStateField.Int64("clutch_version",2));
            Throws<InvalidDataException>(()=>TypedPartRecord.Restore(hw,invalidClutch,Array.Empty<TypedStateRecord>(),out _));

            orderedPart.location = PartLocation.Assembly;
            orderedPart.ownerId = "engine\0\u00e9";
            orderedPart.slot = "Pistons";
            Throws<ArgumentException>(()=>TypedPartRecord.CaptureHardware(orderedPart,null));
            var installed = TypedPartRecord.CaptureHardware(orderedPart, long.MaxValue);
            var assembly = TypedPartRecord.Restore(installed, orderedCondition, new[]{ord1,ord0}, out long? installOrder);
            Check(installOrder == long.MaxValue && assembly.location == PartLocation.Assembly
                && assembly.ownerId == orderedPart.ownerId && assembly.slot == orderedPart.slot,
                "installed hardware retains its exact assembly owner, slot and signed 64-bit order");
            var four=new PartInstance{instanceId="four-tire",definitionId="tire-pack",location=PartLocation.Inventory,condition=new ComponentCondition()};
            var tires=new TireCondition[4];
            for(int i=0;i<4;i++)tires[i]=new TireCondition{id="corner-"+i,definitionId="tire-def-"+i,health=.2f+i*.1f,failed=i==2,failureReason=i==2?"sidewall":"",temperatureC=10+i*23,slipEnergyJ=100+i*11,distanceM=200+i*19,lastContactWorkJ=300+i*29,consumedLife=.1+i*.1,runningSeconds=400+i*31};
            four.condition.tires=tires;
            var tireRows=TypedPartRecord.CaptureMembers(four);
            var tireRoundTrip=TypedPartRecord.Restore(TypedPartRecord.CaptureHardware(four,null),TypedPartRecord.CaptureCondition(four.instanceId,four.condition),tireRows.Reverse().ToArray(),out _);
            Check(tireRoundTrip.condition.tires.Length==4&&Enumerable.Range(0,4).All(i=>SameMember(tires[i],tireRoundTrip.condition.tires[i]))&&tireRoundTrip.condition.health==1&&!tireRoundTrip.condition.failed,"all four tire identities and independent wear survive without deriving aggregate container health");
            var mutated=TypedPartRecord.CaptureHardware(p,17);p.definitionId="mutated";
            Check(mutated.ReadText("definition_id")=="def-1","capture detached from source object mutation");
        }

        static void CanonicalHashes()
        {
            var p=new PartInstance{instanceId="p\0é",definitionId="def-1",location=PartLocation.Inventory,ownerId=null,slot="",storageId="bay\0",condition=new ComponentCondition()};
            var hardware=TypedPartRecord.CaptureHardware(p,17);
            Check(hardware.HashHex()=="7ba8d2c0b2a7241edafba66a3dd16f78e567a07f466f9c48dd3014012b2ee352","hardware matches pinned independent canonical digest");
            p.condition.health=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));p.condition.failed=true;p.condition.failureReason="fault\0é";
            double[] values=Enumerable.Range(1,9).Select(i=>BitConverter.Int64BitsToDouble(unchecked((long)(0x3fe0000000000000UL+(ulong)i)))).ToArray();
            p.condition.runningSeconds=values[0];p.condition.distanceM=values[1];p.condition.stressExposure=values[2];p.condition.temperatureC=values[3];p.condition.slipEnergyJ=values[4];
            p.condition.deposits=values[5];p.condition.leakSeverity=values[6];p.condition.adjustmentError=values[7];p.condition.serviceWearRemainder=values[8];
            p.condition.serviceCount=2;p.condition.reconditionCount=3;p.condition.lastService=null;p.condition.elements=Array.Empty<EngineElement>();
            p.condition.clutch=new ClutchConditionState{version=1,oilLitres=BitConverter.Int64BitsToDouble(long.MinValue),oilCondition=BitConverter.Int64BitsToDouble(unchecked((long)0x3fe0000000000001))};
            Check(TypedPartRecord.CaptureCondition(p.instanceId,p.condition).HashHex()=="3351f7ddc5931b98c0d073bcdfc8ad51f9866ac55b33ac3d3bdd3f3df96871f2","condition and partial-state markers match pinned independent canonical digest");
            var t=new TireCondition{id="tire\0é",role="tire",definitionId=null,cylinder=-1,valve=-1,health=BitConverter.Int32BitsToSingle(unchecked((int)0x3f000001)),severity=BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)),wearRemainder=BitConverter.Int64BitsToDouble(long.MinValue),fault=ElementFault.None,failed=true,failureReason=""};
            double[] tireValues=Enumerable.Range(1,6).Select(i=>BitConverter.Int64BitsToDouble(unchecked((long)(0x3fe0000000000010UL+(ulong)i)))).ToArray();
            t.temperatureC=tireValues[0];t.slipEnergyJ=tireValues[1];t.distanceM=tireValues[2];t.lastContactWorkJ=tireValues[3];t.consumedLife=tireValues[4];t.runningSeconds=tireValues[5];
            Check(TypedPartMemberRecord.Capture(t,null,null).HashHex()=="e65cf8f4aa5ec713398a41aa7dd07b221bdcc652b3ebddd892517de93150ebdc","nullable loose tire row matches pinned independent canonical digest");
        }

        static void Insert(SqliteNative db,TypedStateRecord row)
        {
            var fields=row.Fields();
            string names=string.Join(",",fields.Select(f=>"\""+f.Name+"\""));
            string marks=string.Join(",",fields.Select(_=>"?"));
            using(var insert=db.Prepare("INSERT INTO \""+row.TableName+"\"("+names+") VALUES("+marks+")"))insert.Execute(row.SqlValues());
        }

        static TypedStateRecord Read(SqliteNative db,string table,string key,string[] columns)
        {
            string select=string.Join(",",columns.Select(c=>"\""+c+"\""));
            var rows=db.QueryValues("SELECT "+select+" FROM \""+table+"\" WHERE \""+columns[0]+"\"=?",0,key);
            if(rows.Count!=1)throw new InvalidDataException("Expected one native row from "+table+".");
            var fields=new TypedStateField[columns.Length];
            for(int i=0;i<fields.Length;i++)
            {
                object v=rows[0][i];
                fields[i]=v==null?TypedStateField.Null(columns[i]):v is string s?TypedStateField.Text(columns[i],s):v is long n?TypedStateField.Int64(columns[i],n):v is byte[] b?TypedStateField.Blob(columns[i],b):throw new InvalidDataException("Unexpected SQLite storage type.");
            }
            return new TypedStateRecord(table,key,fields);
        }

        static readonly string[] HardwareColumns={"part_id","owned_order","definition_id","value_version","location","owner_id","slot","storage_id"};
        static readonly string[] ConditionColumns={"part_id","health_bits","failed","failure_reason","running_seconds_bits","distance_m_bits","stress_exposure_bits","temperature_c_bits","slip_energy_j_bits","deposits_bits","leak_severity_bits","adjustment_error_bits","service_wear_remainder_bits","service_count","recondition_count","last_service","members_present","clutch_version","clutch_oil_litres_bits","clutch_oil_condition_bits"};
        static readonly string[] MemberColumns={"member_id","part_id","member_order","type_tag","element_definition_id","role","cylinder","valve","health_bits","severity_bits","wear_remainder_bits","fault","tire_failed","tire_failure_reason","tire_temperature_c_bits","tire_slip_energy_j_bits","tire_distance_m_bits","tire_last_contact_work_j_bits","tire_consumed_life_bits","tire_running_seconds_bits"};

        static void NativeRoundTrip()
        {
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string migrations=Path.Combine(Application.dataPath,"DragLab/Resources/Persistence/Migrations");
            using(var db=new SqliteNative(":memory:"))
            {
                var utf8=new UTF8Encoding(false,true);
                foreach(string file in new[]{"001-records.sql.txt","002-ownership.sql.txt","003-typed-economy-fluids-integrity.sql.txt"})db.Exec(File.ReadAllText(Path.Combine(migrations,file),utf8));
                db.Exec(File.ReadAllText(Path.Combine(root,"tools/fixtures/save-refactor-s07/004-checkout-authority.sql"),utf8));
                var p = new PartInstance
                {
                    instanceId = "native-part\0\u00e9",
                    definitionId = "tire-set",
                    location = PartLocation.Inventory,
                    condition = new ComponentCondition { lastService = null }
                };
                p.condition.elements = Enumerable.Range(0, 4).Select(corner => Member(14, "test-tire\0" + corner)).ToArray();
                for (int i = 0; i < p.condition.elements.Length; i++) p.condition.elements[i].cylinder = i;
                var hw = TypedPartRecord.CaptureHardware(p, null);
                var cond = TypedPartRecord.CaptureCondition(p.instanceId, p.condition);
                var members = TypedPartRecord.CaptureMembers(p);
                Insert(db, hw);
                Insert(db, cond);
                foreach (var row in members.Reverse()) Insert(db, row);
                var hr = Read(db, TypedPartRecord.HardwareTable, p.instanceId, HardwareColumns);
                var cr = Read(db, TypedPartRecord.ConditionTable, p.instanceId, ConditionColumns);
                var ids = db.Query("SELECT member_id FROM part_members WHERE part_id=? ORDER BY member_order DESC", p.instanceId);
                var rows = ids.Select(row => Read(db, TypedPartMemberRecord.Table, row[0], MemberColumns)).ToArray();
                var restored = TypedPartRecord.Restore(hr, cr, rows, out long? order);
                Check(order == null && restored.condition.tires.Select(tire => tire.id).SequenceEqual(members.Select(row => row.RecordKey)),
                    "native DDL round trip reconstructs reversed member query into canonical order");
                Check(hr.HashHex() == hw.HashHex() && cr.HashHex() == cond.HashHex()
                    && rows.Reverse().Select(row => row.HashHex()).SequenceEqual(members.Select(row => row.HashHex())),
                    "native bind/read reconstructs identical canonical rows with embedded NUL");
                var types=db.Query("SELECT typeof(part_hardware.part_id),typeof(part_hardware.owned_order),typeof(part_conditions.health_bits),typeof(part_conditions.members_present) FROM part_hardware JOIN part_conditions USING(part_id) WHERE part_hardware.part_id=?",p.instanceId);
                Check(types.Count==1&&types[0][0]=="text"&&types[0][1]=="null","native strict schema retains text identities and SQL NULL owned order");
                var standalone=db.Query("SELECT typeof(part_conditions.health_bits),typeof(failed),typeof(last_service),typeof(tire_failed) FROM part_conditions JOIN part_members ON part_conditions.part_id=part_members.part_id WHERE member_id=?", members[1].RecordKey);
                Check(standalone.Count==1&&standalone[0][0]=="integer"&&standalone[0][1]=="integer"&&standalone[0][2]=="null"&&standalone[0][3]=="integer","native DDL stores bit fields/flags as INTEGER and tire fields as INTEGER");
                var duplicate=TypedPartMemberRecord.Capture(Member(2,"native-dup"),p.instanceId,1);
                Throws<IOException>(()=>Insert(db,duplicate));
                using(var delete=db.Prepare("DELETE FROM part_hardware WHERE part_id=?"))delete.Execute(p.instanceId);
                Check(db.Scalar("SELECT count(*) FROM part_conditions WHERE part_id=?",p.instanceId)=="0"&&db.Scalar("SELECT count(*) FROM part_members WHERE part_id=?",p.instanceId)=="0","deleting hardware cascades condition and member rows");
            }
        }

        public static void RunStandalone()
        {
            if(!Application.isBatchMode||EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("S07 physical part checks require Editor batch outside Play Mode.");
            string[] args=Environment.GetCommandLineArgs();int at=Array.IndexOf(args,"--draglab-s07-physical-run");
            if(at<0||at+1>=args.Length)throw new InvalidOperationException("Provide --draglab-s07-physical-run diagnostic-<name>.");
            string run=args[at+1];if(string.IsNullOrWhiteSpace(run)||run.Any(c=>!char.IsLetterOrDigit(c)&&c!='-'&&c!='_'))throw new InvalidOperationException("Run name must be simple alphanumeric text, dash or underscore.");
            string dir=Path.GetFullPath(Path.Combine(Application.dataPath,"../../reports/save-refactor/S07PHYSICAL",run));Directory.CreateDirectory(dir);
            var report=new StringBuilder();count=0;
            try
            {
                report.AppendLine("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version);
                MemberRoundTrips();
                report.AppendLine("PASS explicit member tags, allowable faults and exact individual state");
                PartRoundTrips();
                report.AppendLine("PASS physical histories, restored ownership, shapes and dense member order");
                CanonicalHashes();
                NativeRoundTrip();
                report.AppendLine("PASS independent canonical hashes and exact SQLite fixture round trips");
                report.AppendLine("S07 physical part RESULT PASS count="+count.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S07 physical part RESULT PASS count="+count.ToString(CultureInfo.InvariantCulture));
            }
            catch(Exception e){report.AppendLine("S07 physical part RESULT FAIL count="+count.ToString(CultureInfo.InvariantCulture));report.AppendLine(e.ToString());throw;}
            finally{File.WriteAllText(Path.Combine(dir,"physical-part-checks.txt"),report.ToString(),new UTF8Encoding(false));}
        }
    }
}
#endif
