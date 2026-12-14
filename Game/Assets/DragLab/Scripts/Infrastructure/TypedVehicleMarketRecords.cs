using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Dormant v1 codecs for authenticated seller market headers and values.</summary>
    internal static class TypedVehicleMarketRecords
    {
        internal const string OfferKeysTable = "market_offer_keys";
        internal const string VehicleHeaderTable = "vehicle_market_header";
        internal const string VehicleOfferTable = "vehicle_dealer_offers";
        internal const string VehicleNoteTable = "vehicle_offer_history_notes";
        internal const string EngineOfferTable = "prepared_engine_offers";
        internal const string SellerFluidsTable = "seller_offer_fluids";
        internal const int VehicleOfferKind = 0;
        internal const int PreparedEngineOfferKind = 1;

        internal static TypedStateRecord CaptureOfferKey(int kind, string id, long order)
        {
            ValidateOfferKey(kind, id, order);
            var kindField = TypedStateField.Int64("offer_kind", kind);
            var idField = TypedStateField.Text("offer_id", id);
            var orderField = TypedStateField.Int64("offer_order", order);
            return new TypedStateRecord(OfferKeysTable, Key(kindField, idField), new[] { kindField, idField, orderField });
        }

        internal static void RestoreOfferKey(TypedStateRecord row, out int kind, out string id, out long order)
        {
            RequireShape(row, OfferKeysTable, "offer_kind", "offer_id", "offer_order");
            kind = checked((int)row.ReadInt64("offer_kind")); id = row.ReadText("offer_id"); order = row.ReadInt64("offer_order");
            ValidateOfferKey(kind, id, order);
            if (!string.Equals(row.RecordKey, Key(TypedStateField.Int64("offer_kind", kind), TypedStateField.Text("offer_id", id)), StringComparison.Ordinal))
                throw Invalid("Market offer key does not match its fields.");
        }

        internal static TypedStateRecord CaptureVehicleHeader(VehicleStockState stock, bool firstPurchasePending)
        {
            if (stock == null || stock.version != 1 || stock.purchases < 0 || stock.knowledgeRevision < 0)
                throw Invalid("Invalid vehicle market header.");
            return new TypedStateRecord(VehicleHeaderTable, "1", new[]
            {
                TypedStateField.Int64("singleton", 1), TypedStateField.Int64("market_version", stock.version),
                TypedStateField.Int64("purchases", stock.purchases), TypedStateField.Int64("knowledge_revision", stock.knowledgeRevision),
                Flag("first_purchase_pending", firstPurchasePending)
            });
        }

        internal static void RestoreVehicleHeader(TypedStateRecord row, VehicleStockState stock, out bool firstPurchasePending)
        {
            if (stock == null) throw new ArgumentNullException(nameof(stock));
            RequireShape(row, VehicleHeaderTable, "singleton", "market_version", "purchases", "knowledge_revision", "first_purchase_pending");
            if (row.RecordKey != "1" || row.ReadInt64("singleton") != 1 || row.ReadInt64("market_version") != 1)
                throw Invalid("Unsupported or malformed vehicle market header.");
            stock.version = 1; stock.purchases = NonnegativeInt(row, "purchases"); stock.knowledgeRevision = NonnegativeInt(row, "knowledge_revision");
            firstPurchasePending = ReadFlag(row, "first_purchase_pending");
        }

        internal static TypedStateRecord CaptureVehicleOffer(long order, VehicleOffer offer)
        {
            if (offer == null || string.IsNullOrEmpty(offer.listingId) || order < 0 || string.IsNullOrEmpty(offer.model)
                || offer.price <= 0 || offer.reputation < 0 || offer.cataloguePrice < 0
                || !Finite(offer.mileageKm) || offer.mileageKm < 0 || offer.disclosureVersion != 1 ||
                !Finite(offer.reportedCondition) || offer.reportedCondition < 0 || offer.reportedCondition > 1)
                throw Invalid("Invalid vehicle seller offer.");
            var fields = new List<TypedStateField>
            {
                TypedStateField.Int64("offer_kind", VehicleOfferKind), TypedStateField.Text("offer_id", offer.listingId),
                TypedStateField.Text("model", offer.model), NullableText("paint", offer.paint), Flag("used", offer.used),
                Bits("mileage_bits", offer.mileageKm), TypedStateField.Int64("price", offer.price), TypedStateField.Int64("reputation", offer.reputation),
                TypedStateField.Int64("catalogue_price", offer.cataloguePrice), TypedStateField.Int64("disclosure_version", offer.disclosureVersion),
                TypedStateField.Int64("estimate_seed", offer.estimateSeed), Flag("inspected", offer.inspected), Flag("first_starter", offer.firstStarter),
                Flag("engine_runs", offer.engineRuns), Flag("drives", offer.drives), Bits("reported_condition_bits", offer.reportedCondition),
                TypedStateField.Int64("tune_version", TypedActiveTuneRecord.ValueVersion), TypedStateField.Blob("tune_blob", TypedActiveTuneRecord.CaptureValue(offer.stock ?? throw Invalid("Vehicle offer has no tune."))),
                Bits("fuel_litres_bits", offer.fuel?.litres ?? throw Invalid("Vehicle offer has no fuel state.")),
                Bits("fuel_cumulative_used_bits", offer.fuel.cumulativeUsedLitres), Bits("fuel_flow_bits", offer.fuel.flowLitresPerSecond)
            };
            return new TypedStateRecord(VehicleOfferTable, Key(fields[0], fields[1]), fields);
        }

        internal static VehicleOffer RestoreVehicleOffer(TypedStateRecord row, long order)
        {
            RequireShape(row, VehicleOfferTable, "offer_kind", "offer_id", "model", "paint", "used", "mileage_bits", "price", "reputation", "catalogue_price", "disclosure_version", "estimate_seed", "inspected", "first_starter", "engine_runs", "drives", "reported_condition_bits", "tune_version", "tune_blob", "fuel_litres_bits", "fuel_cumulative_used_bits", "fuel_flow_bits");
            string id = row.ReadText("offer_id");
            if (row.ReadInt64("offer_kind") != VehicleOfferKind || string.IsNullOrEmpty(id) || order < 0 || row.RecordKey != Key(TypedStateField.Int64("offer_kind", VehicleOfferKind), TypedStateField.Text("offer_id", id))) throw Invalid("Vehicle seller key/order is invalid.");
            var tune = TypedActiveTuneRecord.RestoreValue(checked((int)row.ReadInt64("tune_version")), row.Fields()[17]);
            var offer = new VehicleOffer
            {
                listingId = id, model = row.ReadText("model"), paint = NullableReadText(row, "paint"), used = ReadFlag(row, "used"), mileageKm = DoubleBits(row, "mileage_bits"),
                price = NonnegativeInt(row, "price"), reputation = NonnegativeInt(row, "reputation"), cataloguePrice = NonnegativeInt(row, "catalogue_price"),
                disclosureVersion = checked((int)row.ReadInt64("disclosure_version")), estimateSeed = checked((int)row.ReadInt64("estimate_seed")),
                inspected = ReadFlag(row, "inspected"), firstStarter = ReadFlag(row, "first_starter"), engineRuns = ReadFlag(row, "engine_runs"), drives = ReadFlag(row, "drives"),
                reportedCondition = DoubleBits(row, "reported_condition_bits"), stock = tune,
                fuel = new FuelState { litres = DoubleBits(row, "fuel_litres_bits"), cumulativeUsedLitres = DoubleBits(row, "fuel_cumulative_used_bits"), flowLitresPerSecond = DoubleBits(row, "fuel_flow_bits") }
            };
            if (string.IsNullOrEmpty(offer.model) || offer.price <= 0 || offer.mileageKm < 0 ||
                offer.disclosureVersion != 1 || offer.reportedCondition < 0 || offer.reportedCondition > 1)
                throw Invalid("Vehicle seller values are invalid.");
            return offer;
        }

        internal static TypedStateRecord CaptureVehicleNote(string listingId, long order, string note)
        {
            if (string.IsNullOrEmpty(listingId) || order < 0 || note == null) throw Invalid("Invalid vehicle seller history note.");
            var kind = TypedStateField.Int64("offer_kind", VehicleOfferKind); var id = TypedStateField.Text("offer_id", listingId); var position = TypedStateField.Int64("note_order", order);
            return new TypedStateRecord(VehicleNoteTable, Key(kind,id, position), new[] { kind,id, position, TypedStateField.Text("note_text", note) });
        }

        internal static void RestoreVehicleNote(TypedStateRecord row, out string listingId, out long order, out string note)
        {
            RequireShape(row, VehicleNoteTable, "offer_kind", "offer_id", "note_order", "note_text");
            listingId = row.ReadText("offer_id"); order = row.ReadInt64("note_order"); note = row.ReadText("note_text");
            if (row.ReadInt64("offer_kind")!=VehicleOfferKind||string.IsNullOrEmpty(listingId) || order < 0 || !string.Equals(row.RecordKey, Key(TypedStateField.Int64("offer_kind",VehicleOfferKind), TypedStateField.Text("offer_id", listingId), TypedStateField.Int64("note_order", order)), StringComparison.Ordinal)) throw Invalid("Invalid vehicle history note key.");
        }

        internal static TypedStateRecord CapturePreparedEngineOffer(long order, EngineOffer offer)
        {
            if (offer?.engine == null || order < 0 || string.IsNullOrEmpty(offer.id)) throw Invalid("Invalid prepared engine seller identity.");
            var engine = offer.engine;
            ValidatePreparedEngine(offer);
            var fields = new List<TypedStateField>
            {
                TypedStateField.Int64("offer_kind", PreparedEngineOfferKind), TypedStateField.Text("offer_id", offer.id), TypedStateField.Text("model", offer.model),
                Flag("used", offer.used), TypedStateField.Int64("price", offer.price), TypedStateField.Int64("quantity", offer.quantity),
                TypedStateField.Text("assembly_instance_id", Required(engine.instanceId, "assembly identity")),
                TypedStateField.Text("vehicle_definition_id", Required(engine.vehicleDefinitionId, "assembly model")),
                NullableText("parent_vehicle_id", engine.parentVehicleId), NullableText("storage_id", engine.storageId), NullableText("custom_name", engine.customName),
                TypedStateField.Int64("tune_version", TypedActiveTuneRecord.ValueVersion), TypedStateField.Blob("tune_blob", TypedActiveTuneRecord.CaptureValue(engine.tune ?? throw Invalid("Prepared engine has no tune.")))
            };
            return new TypedStateRecord(EngineOfferTable, Key(fields[0], fields[1]), fields);
        }

        internal static EngineOffer RestorePreparedEngineOffer(TypedStateRecord row, long order)
        {
            RequireShape(row, EngineOfferTable, "offer_kind", "offer_id", "model", "used", "price", "quantity", "assembly_instance_id", "vehicle_definition_id", "parent_vehicle_id", "storage_id", "custom_name", "tune_version", "tune_blob");
            string id = row.ReadText("offer_id");
            if (row.ReadInt64("offer_kind") != PreparedEngineOfferKind || string.IsNullOrEmpty(id) || order < 0 || row.RecordKey != Key(TypedStateField.Int64("offer_kind", PreparedEngineOfferKind), TypedStateField.Text("offer_id", id))) throw Invalid("Prepared engine seller key/order is invalid.");
            var engine = new EngineAssemblyInstance
            {
                instanceId = row.ReadText("assembly_instance_id"), parentVehicleId = NullableReadText(row, "parent_vehicle_id"),
                vehicleDefinitionId = row.ReadText("vehicle_definition_id"), storageId = NullableReadText(row, "storage_id"), customName = NullableReadText(row, "custom_name"),
                tune = TypedActiveTuneRecord.RestoreValue(checked((int)row.ReadInt64("tune_version")), row.Fields()[12])
            };
            var offer = new EngineOffer { id = id, model = row.ReadText("model"), used = ReadFlag(row, "used"),
                price = PositiveInt(row, "price"), quantity = NonnegativeInt(row, "quantity"), engine = engine };
            ValidatePreparedEngine(offer);
            return offer;
        }

        static void ValidatePreparedEngine(EngineOffer offer)
        {
            if (string.IsNullOrEmpty(offer.model) || string.IsNullOrEmpty(offer.engine.instanceId) ||
                offer.engine.vehicleDefinitionId != offer.model || !string.IsNullOrEmpty(offer.engine.parentVehicleId) ||
                offer.quantity < 0 || offer.quantity > (offer.used ? 1 : 3) || offer.price <= 0)
                throw Invalid("Invalid prepared engine value, stock quantity or placement.");
        }

        internal static TypedStateRecord CaptureSellerFluids(int kind, string id, FluidState state)
        {
            if (state == null) throw Invalid("Seller offers require a fluid row.");
            ValidateOfferKey(kind,id,0);
            var kindField=TypedStateField.Int64("offer_kind",kind);var idField=TypedStateField.Text("offer_id",id);
            var physical = TypedFluidStateRecord.FromFluidState(FluidOwnerKind(kind), id, state).AsStateRecord();
            return new TypedStateRecord(SellerFluidsTable, Key(kindField, idField),
                new[] { kindField, idField }.Concat(physical.Fields().Skip(2)));
        }
        internal static FluidState RestoreSellerFluids(TypedStateRecord row,int expectedKind,string expectedId)
        {
            if (row == null || row.TableName != SellerFluidsTable) throw Invalid("Seller offer is missing its fluid row.");
            ValidateOfferKey(expectedKind, expectedId, 0);
            var fields = row.Fields();
            if (fields.Length < 2 || fields[0].Name != "offer_kind" || fields[1].Name != "offer_id")
                throw Invalid("Invalid seller fluid fields.");
            int kind=checked((int)row.ReadInt64("offer_kind"));string id=row.ReadText("offer_id");
            if (kind != expectedKind || id != expectedId || row.RecordKey != Key(fields[0], fields[1]))
                throw Invalid("Seller fluid identity mismatch.");
            var owner = TypedStateField.Text("owner_kind", FluidOwnerKind(kind));
            var identity = TypedStateField.Text("owner_id", id);
            var physical = new TypedStateRecord(TypedFluidStateRecord.Table, Key(owner, identity),
                new[] { owner, identity }.Concat(fields.Skip(2)));
            return TypedFluidStateRecord.FromStateRecord(physical).Restore();
        }
        static string FluidOwnerKind(int kind) => kind == VehicleOfferKind ? "car" : "engine";
        static void ValidateOfferKey(int kind, string id, long order) { if ((kind != VehicleOfferKind && kind != PreparedEngineOfferKind) || string.IsNullOrEmpty(id) || order < 0) throw Invalid("Invalid market offer key."); TypedStateEncoding.EncodeText(id, new System.Text.UTF8Encoding(false, true)); }
        static TypedStateField Flag(string name, bool value) => TypedStateField.Int64(name, value ? 1 : 0);
        static bool ReadFlag(TypedStateRecord row, string name) { long value = row.ReadInt64(name); if (value != 0 && value != 1) throw Invalid("Invalid boolean field " + name + "."); return value == 1; }
        static TypedStateField Bits(string name, double value) { if (!Finite(value)) throw Invalid("Nonfinite value " + name + "."); return TypedStateField.Int64(name, BitConverter.DoubleToInt64Bits(value)); }
        static double DoubleBits(TypedStateRecord row, string name) { double value = BitConverter.Int64BitsToDouble(row.ReadInt64(name)); if (!Finite(value)) throw Invalid("Nonfinite value " + name + "."); return value; }
        static int NonnegativeInt(TypedStateRecord row, string name) { long n=row.ReadInt64(name); if(n<0||n>int.MaxValue)throw Invalid("Invalid integer field "+name+".");return (int)n; }
        static int PositiveInt(TypedStateRecord row, string name) { int n=NonnegativeInt(row,name);if(n==0)throw Invalid("Invalid positive integer field "+name+".");return n; }
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        static string Required(string value,string label) => string.IsNullOrEmpty(value)?throw Invalid("Missing "+label+"."):value;
        static TypedStateField NullableText(string name,string value) => value==null?TypedStateField.Null(name):TypedStateField.Text(name,value);
        static string NullableReadText(TypedStateRecord row,string name) { foreach(var field in row.Fields())if(field.Name==name){if(field.Kind==TypedStateValueKind.Null)return null;if(field.Kind==TypedStateValueKind.Text)return field.TextValue;throw Invalid("Invalid optional text field "+name+".");}throw Invalid("Missing optional field "+name+"."); }
        static string Key(params TypedStateField[] fields) => TypedStateEncoding.CompositeKey(fields);
        static void RequireShape(TypedStateRecord row,string table,params string[] names)
        {
            if(row==null)throw new ArgumentNullException(nameof(row));if(row.TableName!=table)throw Invalid("Unexpected typed table.");var fields=row.Fields();if(fields.Length!=names.Length)throw Invalid("Unexpected typed row field count.");
            for(int i=0;i<names.Length;i++)if(fields[i].Name!=names[i])throw Invalid("Unexpected typed row field order.");
        }
        static InvalidDataException Invalid(string message)=>new InvalidDataException(message);
    }
}
