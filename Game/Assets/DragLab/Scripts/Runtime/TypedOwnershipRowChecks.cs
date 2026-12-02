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
    /// <summary>Focused Editor checks for S07 inventory, dealer and placement rows.</summary>
    public static class TypedOwnershipRowChecks
    {
        static int count;
        static readonly StringBuilder report = new StringBuilder();
        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("S07 ownership row check failed: " + message);
            count++;
            report.AppendLine("PASS: " + message);
        }
        static void Throws<T>(Action action, string message) where T : Exception
        {
            try { action(); } catch (T) { count++; report.AppendLine("PASS: " + message); return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name + ": " + message);
        }
        static TypedStateRecord Replace(TypedStateRecord row, string name, TypedStateField replacement)
            => new TypedStateRecord(row.TableName, row.RecordKey, row.Fields().Select(f => f.Name == name ? replacement : f));
        static TireCondition Tire(string id, string definition)
            => new TireCondition { id=id, definitionId=definition, role="tire", cylinder=-1, valve=-1, health=.7f,
                temperatureC=24, slipEnergyJ=12, distanceM=30, lastContactWorkJ=40, consumedLife=.2, runningSeconds=50 };
        static LooseEngineElement Loose(string id, string wrapperDef, string memberDef, int price, bool tire)
            => new LooseEngineElement { definitionId=wrapperDef, storageId="", unitPrice=price, tireUnit=tire,
                element=tire ? (EngineElement)Tire(id,memberDef) : new WheelElement { id=id, definitionId=memberDef, role="wheel", cylinder=2, valve=-1, health=.8f } };

        static void RowsAndGoldens()
        {
            var unit = Loose("member\0\u00e9", "def-tire", "def-tire", 321, true);
            var wrapper = TypedPartInventoryRecords.CaptureLoose(unit, null);
            var member = TypedPartMemberRecord.Capture(unit.element, null, null);
            Check(wrapper.HashHex()=="2e652b302178f91d9bfe659dca5c319df160e5a42f7ec8fb3346f8b898d791b4", "loose wrapper matches independent canonical SHA-256");
            long? owned;
            var restored = TypedPartInventoryRecords.RestoreLoose(wrapper, member, out owned);
            Check(!owned.HasValue && restored.element.id==unit.element.id && restored.definitionId=="def-tire" && restored.element.definitionId=="def-tire" && restored.storageId=="" && restored.tireUnit && restored.element is TireCondition,
                "parentless tire unit restores independently persisted wrapper and member definitions");
            var alteredMember = TypedPartMemberRecord.Capture(Tire("member\0\u00e9",null),null,null);
            var distinctDefinitions = TypedPartInventoryRecords.RestoreLoose(wrapper,alteredMember,out owned);
            Check(distinctDefinitions.definitionId=="def-tire" && distinctDefinitions.element.definitionId==null, "wrapper definition persists independently of nullable member definition");
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreLoose(wrapper,TypedPartMemberRecord.Capture(Tire("wrong","def-tire"),null,null),out owned), "loose wrapper/member key mismatch rejected");
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreLoose(wrapper,TypedPartMemberRecord.Capture(Tire("member\0\u00e9","def-tire"),"parent",0),out owned), "loose member with a parent rejected");
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreLoose(Replace(wrapper,"tire_unit",TypedStateField.Int64("tire_unit",0)),member,out owned), "loose tire subtype flag contradiction rejected");
            var conflictingDefinition = TypedPartMemberRecord.Capture(Tire(unit.element.id, "other-def"), null, null);
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreLoose(wrapper,conflictingDefinition,out owned), "conflicting member definition rejected");
            Throws<ArgumentException>(()=>TypedPartInventoryRecords.CaptureLoose(Loose("", "def-tire", null, 321, true), null), "blank member key cannot be captured");
            Throws<ArgumentException>(()=>TypedPartInventoryRecords.CaptureLoose(Loose("wheel-fault","d","d",1,false),-1), "negative loose ownership order rejected");
            var maxOrder = TypedPartInventoryRecords.CaptureLoose(unit,long.MaxValue);
            TypedPartInventoryRecords.RestoreLoose(maxOrder,member,out owned);
            Check(owned==long.MaxValue, "loose owned order preserves signed 64-bit maximum");
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreLoose(Replace(wrapper,"unit_price",TypedStateField.Int64("unit_price",long.MaxValue)),member,out owned), "32-bit domain price overflow rejected");

            var stock = new DealerStock { isUnit=true, unit=unit, paidPrice=123 };
            var listing = TypedPartInventoryRecords.CaptureDealer(stock,long.MaxValue-1);
            Check(listing.HashHex()=="91f39a6927a756e3ce905e0fb31ba8e3d20869648079a445bee8a82301a13d02", "dealer unit listing matches independent canonical SHA-256");
            long listingOrder;
            var roundTrip = TypedPartInventoryRecords.RestoreDealer(listing,null,null,unit,null,out listingOrder);
            Check(listingOrder==long.MaxValue-1 && roundTrip.unit==unit && roundTrip.isUnit && roundTrip.paidPrice==123, "dealer restore preserves selected unit object identity and int64 listing order");
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreDealer(listing,null,null,unit,0,out listingOrder), "dealer listing contradicting owned order rejected");
            Throws<ArgumentException>(()=>TypedPartInventoryRecords.CaptureDealer(new DealerStock{isUnit=true,unit=unit,part=new PartInstance{instanceId="shadow"},paidPrice=1},0), "dealer part/unit discriminator ambiguity rejected");
            Throws<ArgumentException>(()=>TypedPartInventoryRecords.CaptureDealer(new DealerStock{isUnit=false,unit=unit,paidPrice=1},0), "dealer discriminator mismatch rejected");
            var whitespaceUnit = Loose("   ", "def-tire", null, 321, true);
            var whitespaceListing = Replace(Replace(listing, "listing_id", TypedStateField.Text("listing_id", "   ")),
                "member_id", TypedStateField.Text("member_id", "   "));
            var whitespaceKey = new TypedStateRecord(listing.TableName, "   ", whitespaceListing.Fields());
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreDealer(whitespaceKey,null,null,whitespaceUnit,null,out listingOrder),
                "dealer reconstruction rejects identities that do not designate merchandise");

            var binding = new SlotBinding {slot="Tires",partInstanceId="p\0"};
            var bound = TypedOwnerPlacementRecords.CaptureBinding("car\0\u00e9",binding,42);
            Check(bound.HashHex()=="d126b917f8c495e1699a86c97328c9c0a24781fb67a2193a4d2291f29364ddd9", "slot binding matches independent canonical SHA-256");
            string owner; long bindingOrder;
            var bindingRestored=TypedOwnerPlacementRecords.RestoreBinding(bound,out owner,out bindingOrder);
            Check(owner=="car\0\u00e9" && bindingOrder==42 && bindingRestored.slot=="Tires" && bindingRestored.partInstanceId=="p\0", "slot binding preserves raw strings and signed 64-bit order");
            Check(bound.RecordKey=="080000006f776e65725f6964010600000063617200c3a904000000736c6f7401050000005469726573", "binding key uses collision-safe canonical field framing");
            var collisionA=TypedOwnerPlacementRecords.CaptureBinding("a\0b",new SlotBinding{slot="c",partInstanceId="x"},0);
            var collisionB=TypedOwnerPlacementRecords.CaptureBinding("a",new SlotBinding{slot="b\0c",partInstanceId="x"},0);
            Check(collisionA.RecordKey!=collisionB.RecordKey, "composite owner and slot delimiter collision cannot alias");
            Throws<InvalidDataException>(()=>TypedOwnerPlacementRecords.RestoreBinding(Replace(bound,"binding_order",TypedStateField.Int64("binding_order",-1)),out owner,out bindingOrder), "negative binding order rejected");

            var car=new OwnedCar{instanceId="car\0\u00e9",engineAssemblyId=null};
            var link=TypedOwnerPlacementRecords.CaptureCarLink(car);
            Check(link.HashHex()=="32ff7d7942e2569a27240b1fd1e23c54668d202ab9eee9ba06c98bc1c2f324e2", "car link preserves null and matches independent canonical SHA-256");
            car.engineAssemblyId="stale"; TypedOwnerPlacementRecords.ApplyCarLink(link,car);
            Check(car.engineAssemblyId==null, "car link applies to exact target car");
            var otherCar=new OwnedCar{instanceId="other",engineAssemblyId="untouched"};
            Throws<InvalidDataException>(()=>TypedOwnerPlacementRecords.ApplyCarLink(link,otherCar), "car link rejects wrong target");
            Check(otherCar.engineAssemblyId=="untouched", "failed car link application performs no assignment");
            var emptyLink=TypedOwnerPlacementRecords.CaptureCarLink(new OwnedCar{instanceId="empty",engineAssemblyId=""});
            Check(emptyLink.ReadText("engine_assembly_id")=="", "car link preserves empty text distinct from SQL NULL");

            var engine=new EngineAssemblyInstance{instanceId="engine\0\u00e9",parentVehicleId="",storageId=null};
            var placement=TypedOwnerPlacementRecords.CaptureEnginePlacement(engine);
            Check(placement.HashHex()=="879a778bec9289e6bb605ff18fa60314ce0316adb2b494a82639cb1ce98e91a9", "engine placement matches independent canonical SHA-256");
            engine.parentVehicleId="old"; engine.storageId="old"; TypedOwnerPlacementRecords.ApplyEnginePlacement(placement,engine);
            Check(engine.parentVehicleId=="" && engine.storageId==null, "engine placement preserves raw empty and null on exact target");
            var otherEngine=new EngineAssemblyInstance{instanceId="wrong",parentVehicleId="keep",storageId="keep"};
            Throws<InvalidDataException>(()=>TypedOwnerPlacementRecords.ApplyEnginePlacement(placement,otherEngine), "engine placement rejects wrong target");
            Check(otherEngine.parentVehicleId=="keep" && otherEngine.storageId=="keep", "failed engine placement application performs no assignment");
            Throws<InvalidDataException>(()=>TypedOwnerPlacementRecords.ApplyEnginePlacement(Replace(placement,"engine_id",TypedStateField.Text("engine_id","bad")),engine), "corrupt engine placement key rejected");
            engine.parentVehicleId = "keep-parent";
            engine.storageId = "keep-storage";
            var malformedStorage = Replace(placement, "storage_id", TypedStateField.Int64("storage_id", 42));
            Throws<InvalidDataException>(()=>TypedOwnerPlacementRecords.ApplyEnginePlacement(malformedStorage,engine), "malformed storage type rejected");
            Check(engine.parentVehicleId == "keep-parent" && engine.storageId == "keep-storage",
                "valid parent and invalid storage fail without altering either placement field");
        }

        static void Insert(SqliteNative db, TypedStateRecord row)
        {
            var fields = row.Fields();
            string columns = string.Join(",", fields.Select(field => field.Name));
            string parameters = string.Join(",", fields.Select(_ => "?"));
            using (var command = db.Prepare("INSERT INTO " + row.TableName + "(" + columns + ") VALUES(" + parameters + ")"))
                command.Execute(row.SqlValues());
        }

        static void Execute(SqliteNative db, string sql, params object[] values)
        {
            using (var command = db.Prepare(sql)) command.Execute(values);
        }

        static TypedStateRecord ReadExact(SqliteNative db, TypedStateRecord expected)
        {
            var layout = expected.Fields();
            string select = "SELECT " + string.Join(",", layout.Select(field => field.Name))
                + " FROM " + expected.TableName + " WHERE " + layout[0].Name + "=?";
            bool binding = expected.TableName == TypedOwnerPlacementRecords.BindingTable;
            var rows = binding
                ? db.QueryValues(select + " AND slot=?", 0, layout[0].TextValue, layout[1].TextValue)
                : db.QueryValues(select, 0, layout[0].TextValue);
            var values = rows.Single();
            var fields = new TypedStateField[layout.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                string name = layout[i].Name;
                switch (values[i])
                {
                    case string text: fields[i] = TypedStateField.Text(name, text); break;
                    case long number: fields[i] = TypedStateField.Int64(name, number); break;
                    case null: fields[i] = TypedStateField.Null(name); break;
                    default: throw new InvalidDataException("Unsupported ownership value from SQLite: " + name);
                }
            }
            var actual = new TypedStateRecord(expected.TableName, expected.RecordKey, fields);
            Check(actual.HashHex() == expected.HashHex(), "native typed read matches canonical row in " + expected.TableName);
            return actual;
        }

        static void SchemaAndTransition(string root)
        {
            string migration=Path.Combine(root,"Game/Assets/DragLab/Resources/Persistence/Migrations");
            using(var db=new SqliteNative(":memory:"))
            {
                foreach(string name in new[]{"001-records.sql.txt","002-ownership.sql.txt","003-typed-economy-fluids-integrity.sql.txt"}) db.Exec(File.ReadAllText(Path.Combine(migration,name),Encoding.UTF8));
                db.Exec(File.ReadAllText(Path.Combine(root,"tools/fixtures/save-refactor-s07/004-checkout-authority.sql"),Encoding.UTF8));
                string[][] expected={
                    new[]{"loose_part_units","member_id:TEXT:1,owned_order:INTEGER:0,definition_id:TEXT:1,storage_id:TEXT:0,unit_price:INTEGER:1,tire_unit:INTEGER:1"},
                    new[]{"parts_dealer_listings","listing_id:TEXT:1,listing_order:INTEGER:1,paid_price:INTEGER:1,part_id:TEXT:0,member_id:TEXT:0"},
                    new[]{"owner_slot_bindings","owner_id:TEXT:1,slot:TEXT:1,part_id:TEXT:1,binding_order:INTEGER:1"},
                    new[]{"car_engine_links","car_id:TEXT:1,engine_assembly_id:TEXT:0"},
                    new[]{"engine_placements","engine_id:TEXT:1,parent_vehicle_id:TEXT:0,storage_id:TEXT:0"}
                };
                foreach(var table in expected)
                {
                    var columns=db.Query("PRAGMA table_info("+table[0]+")");
                    string actual=string.Join(",",columns.Select(c=>c[1]+":"+c[2]+":"+c[3]));
                    Check(actual==table[1],"exact schema 4 columns, types and nullability for "+table[0]);
                }
                TestNativeMerchandise(db);
                TestNativePlacement(db);
                Check(db.QueryValues("PRAGMA foreign_key_check", 0).Count == 0, "native transition fixtures satisfy SQLite foreign keys");
            }
        }

        static void TestNativeMerchandise(SqliteNative db)
        {
            var detached = Loose("unit\0\u00e9", "tires", "", 300, true);
            detached.storageId = null;
            var tire = (TireCondition)detached.element;
            tire.failureReason = "sidewall\0\u00e9";
            tire.failed = true;
            var member = TypedPartMemberRecord.Capture(tire, null, null);
            var owned = TypedPartInventoryRecords.CaptureLoose(detached, 19);
            Insert(db, member);
            Insert(db, owned);
            var offer = TypedPartInventoryRecords.CaptureDealer(new DealerStock { isUnit = true, unit = detached, paidPrice = 95 }, 31);
            var offerWrapper = TypedPartInventoryRecords.CaptureLoose(detached, null);
            db.Exec("BEGIN IMMEDIATE");
            Execute(db, "UPDATE loose_part_units SET owned_order=NULL WHERE member_id=?", detached.element.id);
            Insert(db, offer);
            db.Exec("COMMIT");

            var dealerUnit = TypedPartInventoryRecords.RestoreLoose(ReadExact(db, offerWrapper), ReadExact(db, member), out long? offerOrder);
            var offerStock = TypedPartInventoryRecords.RestoreDealer(ReadExact(db, offer), null, null, dealerUnit, offerOrder, out long listingOrder);
            Check(offerStock.isUnit && ReferenceEquals(offerStock.unit, dealerUnit) && listingOrder == 31
                && ((TireCondition)dealerUnit.element).failureReason == tire.failureReason
                && dealerUnit.element.definitionId == "" && dealerUnit.storageId == null,
                "sold unit retains its ID, condition and wrapper after native hydration");

            var other = new PartInstance { instanceId = "pack\0\u00e9", definitionId = "def-pack", ownerId = "", slot = null };
            var hardware = TypedPartRecord.CaptureHardware(other, null);
            var condition = TypedPartRecord.CaptureCondition(other.instanceId, other.condition);
            var partListing = TypedPartInventoryRecords.CaptureDealer(new DealerStock { part = other, paidPrice = 212 }, 39);
            Insert(db, hardware);
            Insert(db, condition);
            Insert(db, partListing);
            var dealerPart = TypedPartRecord.Restore(ReadExact(db, hardware), ReadExact(db, condition), Array.Empty<TypedStateRecord>(), out long? partOrder);
            var packStock = TypedPartInventoryRecords.RestoreDealer(ReadExact(db, partListing), dealerPart, partOrder, null, null, out listingOrder);
            Check(!packStock.isUnit && ReferenceEquals(packStock.part, dealerPart) && listingOrder == 39 && packStock.paidPrice == 212,
                "native whole-part listing restores the original merchandise ID and detached object");
            Throws<InvalidDataException>(()=>TypedPartInventoryRecords.RestoreDealer(partListing,dealerPart,12,null,null,out _),
                "dealer part cannot be owned at the same time");

            db.Exec("BEGIN IMMEDIATE");
            Execute(db, "DELETE FROM parts_dealer_listings WHERE listing_id=?", detached.element.id);
            Execute(db, "UPDATE loose_part_units SET owned_order=22 WHERE member_id=?", detached.element.id);
            db.Exec("ROLLBACK");
            ReadExact(db, offer);
            ReadExact(db, offerWrapper);

            db.Exec("BEGIN IMMEDIATE");
            Execute(db, "DELETE FROM parts_dealer_listings WHERE listing_id=?", detached.element.id);
            Execute(db, "UPDATE loose_part_units SET owned_order=22 WHERE member_id=?", detached.element.id);
            db.Exec("COMMIT");
            var bought = TypedPartInventoryRecords.RestoreLoose(ReadExact(db, TypedPartInventoryRecords.CaptureLoose(detached, 22)),
                ReadExact(db, member), out long? boughtOrder);
            Check(boughtOrder == 22 && bought.element.id == detached.element.id
                && db.QueryValues("SELECT listing_id FROM parts_dealer_listings WHERE listing_id=?", 0, detached.element.id).Count == 0,
                "buy transition removes the listing and retains the exact physical ID in inventory");
        }

        static void TestNativePlacement(SqliteNative db)
        {
            var car = new OwnedCar { instanceId = "car\0\u00e9", engineAssemblyId = "engine\0\u00e9" };
            var engine = new EngineAssemblyInstance { instanceId = car.engineAssemblyId, parentVehicleId = car.instanceId, storageId = "" };
            var part = new PartInstance
            {
                instanceId = "attached-part",
                definitionId = "def-piston",
                location = PartLocation.Assembly,
                ownerId = engine.instanceId,
                slot = "Pistons"
            };
            var binding = TypedOwnerPlacementRecords.CaptureBinding(car.instanceId,
                new SlotBinding { slot = part.slot, partInstanceId = part.instanceId }, long.MaxValue);
            var carLink = TypedOwnerPlacementRecords.CaptureCarLink(car);
            var enginePlacement = TypedOwnerPlacementRecords.CaptureEnginePlacement(engine);
            db.Exec("BEGIN IMMEDIATE");
            Insert(db, binding);
            Insert(db, carLink);
            Insert(db, enginePlacement);
            Insert(db, TypedPartRecord.CaptureHardware(part, 55));
            Execute(db, "INSERT INTO owners(id,kind,definition_id) VALUES(?,?,?)", car.instanceId, "car", "test");
            Execute(db, "INSERT INTO owners(id,kind,definition_id) VALUES(?,?,?)", engine.instanceId, "engine", "test");
            db.Exec("COMMIT");

            var newBinding = TypedOwnerPlacementRecords.RestoreBinding(ReadExact(db, binding), out string owner, out long order);
            Check(owner == car.instanceId && owner != part.ownerId && newBinding.partInstanceId == part.instanceId && order == long.MaxValue,
                "car binding owner and physical engine owner remain independent through native storage");
            var readCar = new OwnedCar { instanceId = car.instanceId };
            var readEngine = new EngineAssemblyInstance { instanceId = engine.instanceId, storageId = "wrong" };
            TypedOwnerPlacementRecords.ApplyCarLink(ReadExact(db, carLink), readCar);
            TypedOwnerPlacementRecords.ApplyEnginePlacement(ReadExact(db, enginePlacement), readEngine);
            Check(readCar.engineAssemblyId == readEngine.instanceId && readEngine.parentVehicleId == readCar.instanceId && readEngine.storageId == "",
                "both stored placement rows hydrate reciprocal links without rewriting the raw storage ID");
        }

        public static void RunStandalone()
        {
            if(!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("S07 ownership checks require an Editor batch outside Play Mode.");
            string[] args=Environment.GetCommandLineArgs(); int at=Array.IndexOf(args,"--draglab-s07-ownership-run");
            string run=at>=0&&at+1<args.Length?args[at+1]:"";
            if(!run.StartsWith("diagnostic-",StringComparison.Ordinal)||run.Length=="diagnostic-".Length||run!=Path.GetFileName(run)||run.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new ArgumentException("Provide --draglab-s07-ownership-run diagnostic-<name>.");
            count=0; report.Length=0;
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string folder=Path.Combine(root,"reports/save-refactor/S07OWNERSHIP",run); Directory.CreateDirectory(folder);
            try { RowsAndGoldens(); SchemaAndTransition(root); report.AppendLine("S07 ownership rows RESULT PASS count="+count.ToString(CultureInfo.InvariantCulture)); Debug.Log("S07 ownership rows RESULT PASS count="+count.ToString(CultureInfo.InvariantCulture)); }
            catch(Exception e) { report.AppendLine("S07 ownership rows RESULT FAIL count="+count.ToString(CultureInfo.InvariantCulture)); report.AppendLine(e.ToString()); throw; }
            finally { File.WriteAllText(Path.Combine(folder,"ownership-row-checks.txt"),report.ToString(),new UTF8Encoding(false)); }
        }
    }
}
#endif
