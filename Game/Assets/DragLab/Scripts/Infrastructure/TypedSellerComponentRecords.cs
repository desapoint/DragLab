using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Schema-8 seller-only physical records; these never imply ownership or placement.</summary>
    internal static class TypedSellerComponentRecords
    {
        internal const string HardwareTable = "seller_part_hardware";
        internal const string ConditionTable = "seller_part_conditions";
        internal const string MemberTable = "seller_part_members";
        internal const string BindingTable = "seller_engine_bindings";
        internal const int VehicleOfferKind = 0;
        internal const int PreparedEngineOfferKind = 1;

        static readonly string[] ConditionColumns =
        {
            "part_id", "health_bits", "failed", "failure_reason", "running_seconds_bits", "distance_m_bits",
            "stress_exposure_bits", "temperature_c_bits", "slip_energy_j_bits", "deposits_bits", "leak_severity_bits",
            "adjustment_error_bits", "service_wear_remainder_bits", "service_count", "recondition_count", "last_service",
            "members_present", "clutch_version", "clutch_oil_litres_bits", "clutch_oil_condition_bits"
        };
        static readonly string[] SellerConditionColumns = new[] { "offer_kind", "offer_id", "part_id", "member_array_kind" }
            .Concat(ConditionColumns.Where(name => name != "part_id" && name != "members_present")).ToArray();

        internal static IReadOnlyList<TypedStateRecord> CapturePart(int offerKind, string offerId, long partOrder, PartInstance part)
        {
            ValidateOffer(offerKind, offerId);
            if (part == null) throw new ArgumentNullException(nameof(part));
            if (partOrder < 0) throw new ArgumentOutOfRangeException(nameof(partOrder));
            if (string.IsNullOrEmpty(part.instanceId) || string.IsNullOrEmpty(part.definitionId) || part.condition == null)
                throw new ArgumentException("Seller part identity and condition are required.", nameof(part));
            if (part.version != 1 || (int)part.location < 0 || (int)part.location > 2)
                throw new ArgumentException("Unsupported seller hardware version or location.", nameof(part));
            if (part.condition.elements != null && part.condition.elements.Length > 128)
                throw new ArgumentException("Seller part may contain at most 128 members.", nameof(part));

            var rows = new List<TypedStateRecord>();
            rows.Add(new TypedStateRecord(HardwareTable, PartKey(offerKind, offerId, part.instanceId), new[]
            {
                TypedStateField.Int64("offer_kind", offerKind), TypedStateField.Text("offer_id", offerId),
                TypedStateField.Int64("part_order", partOrder), TypedStateField.Text("part_id", part.instanceId),
                TypedStateField.Text("definition_id", part.definitionId), TypedStateField.Int64("value_version", part.version),
                TypedStateField.Int64("location", (int)part.location), NullableText("owner_id", part.ownerId),
                NullableText("slot", part.slot), NullableText("storage_id", part.storageId)
            }));

            var sourceCondition = TypedPartRecord.CaptureCondition(part.instanceId, part.condition);
            var cf = sourceCondition.Fields();
            int arrayKind = part.condition.elements == null ? 0 : part.condition.elements.GetType() == typeof(TireCondition[]) ? 2 :
                part.condition.elements.GetType() == typeof(EngineElement[]) ? 1 : -1;
            if (arrayKind < 0) throw new InvalidDataException("Unsupported seller member-array runtime type.");
            var conditionFields = new List<TypedStateField>
            {
                TypedStateField.Int64("offer_kind", offerKind), TypedStateField.Text("offer_id", offerId),
                TypedStateField.Text("part_id", part.instanceId), TypedStateField.Int64("member_array_kind", arrayKind)
            };
            conditionFields.AddRange(cf.Skip(1).Where(field => field.Name != "members_present"));
            rows.Add(new TypedStateRecord(ConditionTable, PartKey(offerKind, offerId, part.instanceId), conditionFields));

            EngineElement[] elements = part.condition.elements;
            if (elements != null)
            {
                var ids = new HashSet<string>(StringComparer.Ordinal) { part.instanceId };
                for (int i = 0; i < elements.Length; i++)
                {
                    if (elements[i] == null || string.IsNullOrEmpty(elements[i].id) || !ids.Add(elements[i].id))
                        throw new ArgumentException("Seller members need unique, nonempty identities.", nameof(part));
                    var source = TypedPartMemberRecord.Capture(elements[i], part.instanceId, i);
                    var mf = source.Fields();
                    var translated = new[]
                    {
                        TypedStateField.Int64("offer_kind", offerKind), TypedStateField.Text("offer_id", offerId),
                        TypedStateField.Text("part_id", part.instanceId), Copy(mf, "member_id"), Copy(mf, "member_order")
                    }.Concat(mf.Skip(3)).ToArray();
                    rows.Add(new TypedStateRecord(MemberTable, MemberKey(offerKind, offerId, part.instanceId, elements[i].id), translated));
                }
            }
            return rows.AsReadOnly();
        }

        internal static PartInstance RestorePart(TypedStateRecord hardware, TypedStateRecord condition,
            IReadOnlyList<TypedStateRecord> members, out long offerOrder)
        {
            if (hardware == null || condition == null || members == null) throw new ArgumentNullException();
            var h = new SellerRow(hardware, HardwareTable, "offer_kind", "offer_id", "part_order", "part_id",
                "definition_id", "value_version", "location", "owner_id", "slot", "storage_id");
            int kind = h.Int("offer_kind"); string offerId = h.Text("offer_id"), partId = h.Text("part_id");
            ValidateOffer(kind, offerId); offerOrder = h.Long("part_order");
            if (offerOrder < 0 || string.IsNullOrEmpty(partId)) throw Invalid("Invalid seller part identity or order.");
            if (hardware.RecordKey != PartKey(kind, offerId, partId)) throw Invalid("Seller hardware key does not match its identity fields.");
            var c = new SellerRow(condition, ConditionTable, SellerConditionColumns);
            if (c.Int("offer_kind") != kind || c.Text("offer_id") != offerId || c.Text("part_id") != partId)
                throw Invalid("Seller condition parent does not match hardware.");
            if (condition.RecordKey != PartKey(kind, offerId, partId)) throw Invalid("Seller condition key does not match hardware.");
            int arrayKind = c.Int("member_array_kind");
            if (arrayKind < 0 || arrayKind > 2) throw Invalid("Invalid seller member-array kind.");

            long rawLocation = h.Long("location");
            if (rawLocation < 0 || rawLocation > 2) throw Invalid("Invalid seller part location.");
            bool inventory = rawLocation == (int)PartLocation.Inventory;
            string rawOwner = h.NullableText("owner_id"), rawSlot = h.NullableText("slot");
            var physicalHardware = new TypedStateRecord(TypedPartRecord.HardwareTable, partId, new[]
            {
                TypedStateField.Text("part_id", partId), inventory ? TypedStateField.Null("owned_order") : TypedStateField.Int64("owned_order", 0),
                TypedStateField.Text("definition_id", h.Text("definition_id")), TypedStateField.Int64("value_version", h.Long("value_version")),
                TypedStateField.Int64("location", rawLocation),
                inventory ? TypedStateField.Text("owner_id", "") : TypedStateField.Text("owner_id", string.IsNullOrEmpty(rawOwner) ? "seller-placement" : rawOwner),
                TypedStateField.Text("slot", inventory ? "" : string.IsNullOrEmpty(rawSlot) ? "seller-slot" : rawSlot), h.Field("storage_id")
            });
            var sellerConditionFields = condition.Fields().Skip(4).ToArray();
            var physicalConditionFields = new List<TypedStateField> { TypedStateField.Text("part_id", partId) };
            physicalConditionFields.AddRange(sellerConditionFields.Take(15));
            physicalConditionFields.Add(SqlitePhysicalPartRow.BoolField("members_present", arrayKind != 0));
            physicalConditionFields.AddRange(sellerConditionFields.Skip(15));
            var physicalCondition = new TypedStateRecord(TypedPartRecord.ConditionTable, partId,
                physicalConditionFields);
            var memberRows = members.OrderBy(row => row.ReadInt64("member_order")).ToArray();
            var memberIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < memberRows.Length; i++)
            {
                var row = memberRows[i];
                var m = new SellerRow(row, MemberTable, "offer_kind", "offer_id", "part_id", "member_id", "member_order",
                    "type_tag", "element_definition_id", "role", "cylinder", "valve", "health_bits", "severity_bits", "wear_remainder_bits", "fault",
                    "tire_failed", "tire_failure_reason", "tire_temperature_c_bits", "tire_slip_energy_j_bits", "tire_distance_m_bits",
                    "tire_last_contact_work_j_bits", "tire_consumed_life_bits", "tire_running_seconds_bits");
                string memberId = m.Text("member_id");
                if (m.Int("offer_kind") != kind || m.Text("offer_id") != offerId || m.Text("part_id") != partId ||
                    m.Long("member_order") != i || !memberIds.Add(memberId) || row.RecordKey != MemberKey(kind, offerId, partId, memberId))
                    throw Invalid("Seller member parent, identity, key or order is invalid.");
            }
            var orderedMembers = memberRows.Select(row =>
            {
                var values = row.Fields();
                return new TypedStateRecord(TypedPartMemberRecord.Table, row.ReadText("member_id"), new[]
                {
                    Copy(values, "member_id"), Copy(values, "part_id"), Copy(values, "member_order")
                }.Concat(values.Skip(5)));
            }).ToArray();
            var restored = TypedPartRecord.Restore(physicalHardware, physicalCondition, orderedMembers, out _);
            if (restored.instanceId != partId) throw Invalid("Seller part identity changed during restore.");
            restored.ownerId = rawOwner;
            restored.slot = rawSlot;
            if (arrayKind == 0 && orderedMembers.Length != 0)
                throw Invalid("Seller array discriminator disagrees with member rows.");
            if (arrayKind == 2)
            {
                var tires = restored.condition.elements?.Select(item => item as TireCondition).ToArray();
                if (tires != null && tires.Any(item => item == null)) throw Invalid("Tire array contains a non-tire member.");
                restored.condition.elements = tires;
            }
            return restored;
        }

        internal static TypedStateRecord CaptureBinding(int offerKind, string offerId, long order, string slot, string partId)
        {
            ValidateOffer(offerKind, offerId);
            if (offerKind != PreparedEngineOfferKind) throw new ArgumentException("Only prepared engines have seller bindings.", nameof(offerKind));
            if (order < 0 || string.IsNullOrEmpty(slot) || string.IsNullOrEmpty(partId)) throw new ArgumentException("Binding order, slot and part reference are required.");
            return new TypedStateRecord(BindingTable, BindingKey(offerKind, offerId, order), new[]
            {
                TypedStateField.Int64("offer_kind", offerKind), TypedStateField.Text("offer_id", offerId),
                TypedStateField.Int64("binding_order", order), TypedStateField.Text("slot", slot), TypedStateField.Text("part_id", partId)
            });
        }

        internal static void RestoreBinding(TypedStateRecord row, out long order, out string slot, out string partId)
        {
            var binding = new SellerRow(row, BindingTable, "offer_kind", "offer_id", "binding_order", "slot", "part_id");
            int kind = binding.Int("offer_kind");
            string offerId = binding.Text("offer_id");
            ValidateOffer(kind, offerId);
            order = binding.Long("binding_order");
            slot = binding.Text("slot");
            partId = binding.Text("part_id");
            if (kind != PreparedEngineOfferKind || order < 0 || string.IsNullOrEmpty(slot) || string.IsNullOrEmpty(partId) ||
                row.RecordKey != BindingKey(kind, offerId, order))
                throw Invalid("Prepared-engine seller binding has an invalid kind, identity, order, slot or part reference.");
        }

        internal static string PartKey(int kind, string offerId, string partId)
            => TypedStateEncoding.CompositeKey(TypedStateField.Int64("offer_kind", kind), TypedStateField.Text("offer_id", offerId), TypedStateField.Text("part_id", partId));
        internal static string MemberKey(int kind, string offerId, string partId, string memberId)
            => TypedStateEncoding.CompositeKey(TypedStateField.Int64("offer_kind", kind), TypedStateField.Text("offer_id", offerId), TypedStateField.Text("part_id", partId), TypedStateField.Text("member_id", memberId));
        internal static string BindingKey(int kind, string offerId, long order)
            => TypedStateEncoding.CompositeKey(TypedStateField.Int64("offer_kind", kind), TypedStateField.Text("offer_id", offerId), TypedStateField.Int64("binding_order", order));

        static TypedStateField Copy(TypedStateField[] fields, string name)
            => fields.Single(field => field.Name == name);
        static TypedStateField NullableText(string name, string value)
            => value == null ? TypedStateField.Null(name) : TypedStateField.Text(name, value);
        static void ValidateOffer(int kind, string id)
        {
            if (kind != VehicleOfferKind && kind != PreparedEngineOfferKind) throw new ArgumentOutOfRangeException(nameof(kind));
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("Seller offer ID must be nonempty.", nameof(id));
            TypedStateEncoding.EncodeText(id, new System.Text.UTF8Encoding(false, true));
        }
        static InvalidDataException Invalid(string message) => new InvalidDataException(message);

        sealed class SellerRow
        {
            readonly TypedStateField[] fields;
            internal SellerRow(TypedStateRecord value, string table, params string[] names)
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                if (value.TableName != table) throw Invalid("Unexpected seller component table.");
                fields = value.Fields();
                if (fields.Length != names.Length) throw Invalid("Seller component row field count is invalid.");
                for (int i = 0; i < fields.Length; i++)
                    if (fields[i].Name != names[i]) throw Invalid("Seller component row field order is invalid.");
            }
            internal TypedStateField Field(string name) => fields.Single(field => field.Name == name);
            internal string Text(string name) { var field = Field(name); if (field.Kind != TypedStateValueKind.Text) throw Invalid("Seller text field is missing."); return field.TextValue; }
            internal string NullableText(string name) { var field = Field(name); if (field.Kind == TypedStateValueKind.Null) return null; if (field.Kind != TypedStateValueKind.Text) throw Invalid("Seller nullable text field is invalid."); return field.TextValue; }
            internal int Int(string name) => checked((int)Long(name));
            internal long Long(string name) { var field = Field(name); if (field.Kind != TypedStateValueKind.Int64) throw Invalid("Seller integer field is missing."); return field.Int64Value; }
        }
    }
}
