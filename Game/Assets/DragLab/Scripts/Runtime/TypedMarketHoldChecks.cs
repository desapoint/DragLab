#if UNITY_EDITOR
using System;
using System.Collections.Generic;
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
    /// <summary>Isolated Editor verification for dormant typed market and cart-hold rows.</summary>
    public static class TypedMarketHoldChecks
    {
        const string EpochGolden = "fec0228f669b9a5509b8eb63174b679e9c0e6035f64507d10af49ff5dcec9840";
        const string StockGolden = "7034ad23ade0fac051bd669d2f2255998d77bbeb7d58f66d5fbae4f5ed5f83e3";
        const string AliasGolden = "1d5c2a76df09df1c2b91f8528ee6987d8f89281e89741c922cf77ac2c8fb7de3";
        const string HoldGolden = "12eeb84cccf263ac57c468fbf8c99a8be75d225609607041d9d8d0694ed2f6b1";
        const string LineGolden = "b9145cb58fa414a288a8dedbf42afd557444b2bcaa9d3e3ed375e2c7a8f7a2cf";
        const string PositionGolden = "a5c026a066186ea3cd96e41d246b3272e3bdd97fa5e7373cc8c1559ce14b79e5";
        const string SupplyGolden = "ca57fa020aa69dad6360a46a554fed7447446aca050ba02f6c41190fcf67311c";
        static int count;
        static readonly StringBuilder report = new StringBuilder();

        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("S07 market/hold check failed: " + message);
            count++; report.AppendLine("PASS: " + message);
        }
        static void Throws<T>(Action action, string message) where T : Exception
        {
            try { action(); } catch (T) { count++; report.AppendLine("PASS: " + message); return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name + ": " + message);
        }
        static TypedStateRecord Replace(TypedStateRecord row, string name, TypedStateField value)
            => new TypedStateRecord(row.TableName, row.RecordKey, row.Fields().Select(f => f.Name == name ? value : f));

        static PartsStockState Market(int seed = int.MinValue, int generation = 4)
            => new PartsStockState { version = 2, seed = seed, generation = generation, guaranteeAtRefresh = 5,
                parts = new List<NewPartStock>(), engines = new List<EngineOffer>() };
        static VehicleStockState Vehicles(int seed = int.MinValue, int generation = 4, int runs = 7)
            => new VehicleStockState { version = 1, seed = seed, generation = generation, completedRuns = runs,
                listings = new List<VehicleOffer>() };
        static PartCartLine Line(CartAction action, int quantity = 1)
            => new PartCartLine { action = action, quantity = quantity, positions = new List<string>() };
        static void MarketCodec()
        {
            var epoch = TypedMarketRecords.CaptureEpoch(Market(), Vehicles());
            Check(epoch.HashHex() == EpochGolden, "independent epoch canonical digest including signed seed");
            var target = Market(9, 0);
            var vehicleTarget = Vehicles(runs: -1);
            var originalOffers = target.engines;
            var originalParts = target.parts;
            TypedMarketRecords.ApplyEpoch(epoch, target, vehicleTarget);
            Check(target.seed == int.MinValue && target.generation == 4 && vehicleTarget.completedRuns == 7
                && ReferenceEquals(originalOffers, target.engines) && ReferenceEquals(originalParts, target.parts),
                "epoch restores the stored counter and retains unrelated market state");
            var mismatch = Vehicles(8, 4, 33); var untouched = Market(8, 4);
            Throws<InvalidDataException>(() => TypedMarketRecords.ApplyEpoch(epoch, untouched, mismatch), "epoch mismatch rejected");
            Check(untouched.seed == 8 && mismatch.completedRuns == 33, "rejected epoch leaves both target objects unchanged");
            var badRuns = Replace(epoch, "completed_runs", TypedStateField.Int64("completed_runs", -1));
            Throws<InvalidDataException>(() => TypedMarketRecords.ApplyEpoch(badRuns, target, vehicleTarget), "negative stored counter rejected");
            Check(target.seed == int.MinValue && target.generation == 4 && vehicleTarget.completedRuns == 7,
                "corrupt stored epoch leaves both targets intact");
            Throws<InvalidDataException>(() => TypedMarketRecords.ApplyEpoch(new TypedStateRecord(epoch.TableName, "01", epoch.Fields()), target, vehicleTarget),
                "noncanonical singleton key rejected");

            var empty = new NewPartStock { units = 0, initialUnits = 0, deliveryPercent = 5, discovered = false };
            var stock = TypedMarketRecords.CaptureStock(4, 0, new NewPartStock { units = 2, initialUnits = 5, deliveryPercent = 10, discovered = true });
            Check(stock.HashHex() == StockGolden, "independent stock canonical digest");
            var restored = TypedMarketRecords.RestoreStock(TypedMarketRecords.CaptureStock(4, long.MaxValue, empty), out int generation, out long order);
            Check(generation == 4 && order == long.MaxValue && restored.units == 0 && restored.initialUnits == 0,
                "zero stock and signed 64-bit scoped stock key survive round trip");
            var stockRows = new[] { TypedMarketRecords.CaptureStock(4, 0, empty), TypedMarketRecords.CaptureStock(4, 1,
                new NewPartStock { units=1, initialUnits=2, deliveryPercent=6, discovered=true }) };
            var aliases = new[] { TypedMarketRecords.CaptureAlias(4,0,0,"first"), TypedMarketRecords.CaptureAlias(4,0,1,"alias\0\u00e9"),
                TypedMarketRecords.CaptureAlias(4,1,0,"last") };
            Check(aliases[1].HashHex() == AliasGolden, "independent alias canonical digest with embedded NUL UTF-8");
            var shelf = TypedMarketRecords.RestoreShelf(4, stockRows.Reverse().ToArray(), aliases.Reverse().ToArray());
            Check(shelf.Count == 2 && shelf[0].definitions.SequenceEqual(new[]{"first","alias\0\u00e9"})
                && shelf[1].definitions.SequenceEqual(new[]{"last"}), "alias ordering reconstructed from unordered rows");
            Throws<InvalidDataException>(()=>TypedMarketRecords.RestoreShelf(4,stockRows,new[]{aliases[0],aliases[1],aliases[1],aliases[2]}),"duplicate alias rejected");
            var repeatedDefinition = TypedMarketRecords.CaptureAlias(4, 1, 0, "first");
            Throws<InvalidDataException>(()=>TypedMarketRecords.RestoreShelf(4,stockRows,new[]{aliases[0],aliases[1],repeatedDefinition}),
                "the same definition with distinct valid ordinal keys cannot belong to two stock rows");
            var repeatedOrdinal = TypedMarketRecords.CaptureAlias(4, 0, 1, "different-definition");
            Throws<InvalidDataException>(()=>TypedMarketRecords.RestoreShelf(4,stockRows,aliases.Append(repeatedOrdinal).ToArray()),
                "a repeated ordinal is rejected even with a different definition");
            Throws<InvalidDataException>(()=>TypedMarketRecords.RestoreShelf(4,stockRows,new[]{aliases[0],TypedMarketRecords.CaptureAlias(4,0,2,"gap"),aliases[2]}),"alias ordinal gap rejected");
            Throws<InvalidDataException>(()=>TypedMarketRecords.RestoreShelf(4,new[]{Replace(stockRows[0],"units",TypedStateField.Int64("units",3))},new[]{aliases[0]}),"stock range violation rejected");
            Throws<InvalidDataException>(()=>TypedMarketRecords.RestoreStock(new TypedStateRecord("wrong",stock.RecordKey,stock.Fields()),out _,out _),"malformed stock row kind rejected");
        }

        static CartReservationState Hold()
        {
            var goldenLine=Line(CartAction.Move); goldenLine.assetId="\0asset"; goldenLine.role=""; goldenLine.destination=(InventoryKind)777;
            return new CartReservationState { version=1, carId="car\0\u00e9", createdRun=2, expiresRun=11, generation=1,
                lines=new List<PartCartLine>{ goldenLine }, supply=new List<ReservedPartSupply>{
                    new ReservedPartSupply{definitionId="alias",units=0,generation=0} } };
        }
        static void HoldCodec()
        {
            var h=Hold(); var rows=TypedCartHoldRecords.Capture(h);
            Check(rows.Single(r=>r.TableName=="parts_cart_hold").HashHex()==HoldGolden,"independent hold header digest");
            Check(rows.Single(r=>r.TableName=="parts_cart_lines").HashHex()==LineGolden,"independent hold line digest");
            Check(rows.Single(r=>r.TableName=="parts_cart_supply").HashHex()==SupplyGolden,"independent supply digest including zero units");
            var lines=h.lines.ToList(); foreach(CartAction a in Enum.GetValues(typeof(CartAction))) lines.Add(Line(a));
            lines[1].destination=(InventoryKind)int.MinValue; lines[1].destinationId=null;
            lines[2].positions=new List<string>(); lines[3].positions=new List<string>{null,"", "\0"};
            var all=new CartReservationState{version=1,carId="x",createdRun=0,expiresRun=9,generation=0,lines=lines,
                supply=new List<ReservedPartSupply>{new ReservedPartSupply{definitionId="d",units=0,generation=0},new ReservedPartSupply{definitionId="d",units=2,generation=0},new ReservedPartSupply{definitionId="historic",units=3,generation=1}}};
            var allRows=TypedCartHoldRecords.Capture(all);
            var restored=TypedCartHoldRecords.Restore(allRows.Reverse().ToArray(),2,9);
            Check(restored.lines.Select(l=>l.action).SequenceEqual(lines.Select(l=>l.action)),"all six cart actions round trip");
            Check((int)restored.lines[1].destination==int.MinValue && restored.lines[1].destinationId==null
                && restored.lines[1].positions.Count==0 && restored.lines[2].positions.Count==0
                && restored.lines[3].positions.SequenceEqual(new string[]{null,"","\0"}),"raw destination and null/empty/NUL positions preserved");
            Check(restored.supply.Count==3 && restored.supply[0].units==0 && restored.supply[1].units==2
                && restored.supply[2].definitionId=="historic" && restored.supply[2].generation==1,"duplicate, zero and historical supply remain ordered");
            var ninth=TypedCartHoldRecords.Restore(rows,1,11); var tenth=TypedCartHoldRecords.Restore(rows,1,12);
            var profile = new PlayerProfile { inventory = new InventoryState { cart = ninth }, vehicleStock = Vehicles(runs: 11) };
            bool ninthActive = CartReservations.Active(profile);
            profile.inventory.cart = tenth;
            profile.vehicleStock.completedRuns = 12;
            Check(ninth.expiresRun==11 && ninthActive && tenth.expiresRun==11 && !CartReservations.Active(profile)
                && rows.Select(r=>r.HashHex()).SequenceEqual(TypedCartHoldRecords.Capture(tenth).Select(r=>r.HashHex())),
                "hold is active through inclusive ninth race and expired restores retain the same stored representation");
            Check(TypedCartHoldRecords.Restore(Array.Empty<TypedStateRecord>(),1,0)==null,"absent hold remains null");
            Check(TypedCartHoldRecords.Capture(null).Length==0,"null hold captures no rows");
            var position=TypedCartHoldRecords.CapturePosition(0,0,null);
            Check(position.HashHex()==PositionGolden,"independent null position digest");
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Where(r=>r.TableName!="parts_cart_lines").ToArray(),1,7),"missing child line rejected");
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Concat(rows.Take(1)).ToArray(),1,7),"duplicate header rejected");
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Concat(new[]{rows.Single(r=>r.TableName=="parts_cart_supply")}).ToArray(),1,7),"duplicate child key rejected");
            var gap=TypedCartHoldRecords.CaptureLine(2,Line(CartAction.Move));
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Concat(new[]{gap}).ToArray(),1,7),"line ordinal gap rejected");
            var wrongKey=new TypedStateRecord("parts_cart_lines","wrong",rows.Single(r=>r.TableName=="parts_cart_lines").Fields());
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Select(r=>r.TableName=="parts_cart_lines"?wrongKey:r).ToArray(),1,7),"malformed child key rejected");
            var future=TypedCartHoldRecords.CaptureSupply(1,new ReservedPartSupply{definitionId="future",units=1,generation=2});
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Concat(new[]{future}).ToArray(),1,7),"future supply generation rejected");
            var orphanPosition = TypedCartHoldRecords.CapturePosition(1, 0, null);
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows.Append(orphanPosition).ToArray(),1,7),"orphan position rejected");
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(rows,1,1),"future creation race rejected");
            var noPositions = Hold();
            noPositions.lines[0].positions = null;
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Capture(noPositions),"missing position list rejected instead of restored as empty");
            Throws<InvalidDataException>(()=>TypedCartHoldRecords.Restore(new[]{Replace(rows[0],"hold_version",TypedStateField.Int64("hold_version",long.MaxValue))}.Concat(rows.Skip(1)).ToArray(),1,7),"out-of-range header rejected");
            var detached=TypedCartHoldRecords.Restore(allRows,1,9); detached.lines[0].assetId="changed"; detached.supply[0].units=99;
            Check(all.lines[0].assetId=="\0asset" && all.supply[0].units==0 && TypedCartHoldRecords.Restore(allRows,1,9).supply[0].units==0,
                "captured and restored hold children are detachable values");
        }

        static void Insert(SqliteNative db, TypedStateRecord row)
        {
            var fields=row.Fields();
            using(var cmd=db.Prepare("INSERT INTO \""+row.TableName+"\"("+string.Join(",",fields.Select(f=>"\""+f.Name+"\""))+") VALUES("+string.Join(",",fields.Select(_=>"?"))+")")) cmd.Execute(row.SqlValues());
        }
        static TypedStateRecord Read(SqliteNative db,TypedStateRecord expected)
        {
            var f=expected.Fields();
            var keyFields=expected.TableName=="parts_commerce_epoch"||expected.TableName=="parts_cart_hold"?new[]{f[0]}:
                expected.TableName=="new_part_stock"||expected.TableName=="parts_cart_lines"||expected.TableName=="parts_cart_supply"?f.Take(2).ToArray():f.Take(3).ToArray();
            string where=string.Join(" AND ",keyFields.Select(k=>"\""+k.Name+"\"=?"));
            var values=db.QueryValues("SELECT "+string.Join(",",f.Select(x=>"\""+x.Name+"\""))+" FROM \""+expected.TableName+"\" WHERE "+where,0,keyFields.Select(k=>k.SqlValue()).ToArray());
            if(values.Count!=1)throw new InvalidDataException("Expected exactly one persisted row in "+expected.TableName);
            var result=new TypedStateField[f.Length];
            for(int i=0;i<f.Length;i++){object v=values[0][i];result[i]=v==null?TypedStateField.Null(f[i].Name):v is string s?TypedStateField.Text(f[i].Name,s):v is long n?TypedStateField.Int64(f[i].Name,n):throw new InvalidDataException("Unexpected SQL value type.");}
            var actual=new TypedStateRecord(expected.TableName,expected.RecordKey,result);
            Check(actual.HashHex()==expected.HashHex(),"native prepared bind and QueryValues preserve canonical row "+expected.TableName);
            return actual;
        }
        static void NativeRoundTrip()
        {
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string migration=Path.Combine(Application.dataPath,"DragLab/Resources/Persistence/Migrations");
            var utf8=new UTF8Encoding(false,true);
            using(var db=new SqliteNative(":memory:"))
            {
                foreach(string name in new[]{"001-records.sql.txt","002-ownership.sql.txt","003-typed-economy-fluids-integrity.sql.txt"})db.Exec(File.ReadAllText(Path.Combine(migration,name),utf8));
                db.Exec(File.ReadAllText(Path.Combine(root,"tools/fixtures/save-refactor-s07/004-checkout-authority.sql"),utf8));
                var epoch=TypedMarketRecords.CaptureEpoch(Market(),Vehicles());
                var stock=TypedMarketRecords.CaptureStock(4,0,new NewPartStock{units=2,initialUnits=5,deliveryPercent=10,discovered=true});
                var aliasZero=TypedMarketRecords.CaptureAlias(4,0,0,"first");
                var alias=TypedMarketRecords.CaptureAlias(4,0,1,"alias\0\u00e9");
                var hold=TypedCartHoldRecords.CaptureHeader(Hold()); var lineState=Line(CartAction.Move);
                lineState.destination=(InventoryKind)777; lineState.assetId="\0asset"; lineState.role="";
                var line=TypedCartHoldRecords.CaptureLine(0,lineState);
                var pos=TypedCartHoldRecords.CapturePosition(0,0,null); var supply=TypedCartHoldRecords.CaptureSupply(0,Hold().supply[0]);
                db.Exec("BEGIN IMMEDIATE");
                foreach(var row in new[]{epoch,stock,aliasZero,alias,hold,line,pos,supply})Insert(db,row);
                db.Exec("COMMIT");
                var persisted=new[]{Read(db,epoch),Read(db,stock),Read(db,aliasZero),Read(db,alias),Read(db,hold),Read(db,line),Read(db,pos),Read(db,supply)};
                Check(persisted.Select(r=>r.TableName).Distinct().Count()==7,"exact 001–003 plus fixture 004 persists and reads all seven row kinds in memory");
                var restoredMarket=TypedMarketRecords.RestoreStock(persisted[1],out int gen,out long order);
                var shelf=TypedMarketRecords.RestoreShelf(4,new[]{persisted[1]},new[]{persisted[2],persisted[3]});
                var restoredHold=TypedCartHoldRecords.Restore(persisted.Skip(4).ToArray(),1,7);
                Check(gen == 4 && order == 0 && restoredMarket.units == 2
                    && shelf[0].definitions.SequenceEqual(new[] { "first", "alias\0\u00e9" })
                    && restoredHold.lines.Single().positions.Single() == null
                    && (int)restoredHold.lines[0].destination == 777 && restoredHold.supply[0].units == 0,
                    "native persisted children rehydrate through codecs");
                Check(db.QueryValues("PRAGMA foreign_key_check",0).Count==0,"native fixture rows satisfy exact 004 foreign keys");
            }
        }
        public static void RunStandalone()
        {
            if(!Application.isBatchMode||EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("S07 market/hold checks require Editor batch outside Play Mode.");
            var args=Environment.GetCommandLineArgs();int at=Array.IndexOf(args,"--draglab-s07-market-hold-run");
            string run=at>=0&&at+1<args.Length?args[at+1]:"";
            if(!run.StartsWith("diagnostic-",StringComparison.Ordinal)||run.Length=="diagnostic-".Length||run!=Path.GetFileName(run)||run.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new ArgumentException("Provide --draglab-s07-market-hold-run diagnostic-<name>.");
            string dir=Path.GetFullPath(Path.Combine(Application.dataPath,"../../reports/save-refactor/S07MARKETHOLD",run));Directory.CreateDirectory(dir);
            count=0;report.Length=0;
            try
            {
                report.AppendLine("Unity "+Application.unityVersion+", SQLite "+SqliteNative.Version);
                MarketCodec(); HoldCodec(); NativeRoundTrip();
                report.AppendLine("S07 market hold RESULT PASS count="+count.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S07 market hold RESULT PASS count="+count.ToString(CultureInfo.InvariantCulture));
            }
            catch(Exception e){report.AppendLine("S07 market hold RESULT FAIL count="+count.ToString(CultureInfo.InvariantCulture));report.AppendLine(e.ToString());throw;}
            finally{File.WriteAllText(Path.Combine(dir,"market-hold-checks.txt"),report.ToString(),new UTF8Encoding(false));}
        }
    }
}
#endif
