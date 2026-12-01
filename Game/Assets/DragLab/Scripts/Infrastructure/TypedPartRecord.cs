using System;
using System.Collections.Generic;
using System.IO;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Exact scalar codecs for the dormant schema 4 physical part rows.</summary>
    internal static class TypedPartRecord
    {
        internal const string HardwareTable = "part_hardware";
        internal const string ConditionTable = "part_conditions";
        const int ValueVersion = 1;
        const int MaximumMembers = 128;
        static readonly string[] HardwareColumns =
        {
            "part_id", "owned_order", "definition_id", "value_version", "location", "owner_id", "slot", "storage_id"
        };
        static readonly string[] ConditionColumns =
        {
            "part_id", "health_bits", "failed", "failure_reason", "running_seconds_bits", "distance_m_bits",
            "stress_exposure_bits", "temperature_c_bits", "slip_energy_j_bits", "deposits_bits", "leak_severity_bits",
            "adjustment_error_bits", "service_wear_remainder_bits", "service_count", "recondition_count", "last_service",
            "members_present", "clutch_version", "clutch_oil_litres_bits", "clutch_oil_condition_bits"
        };

        internal static TypedStateRecord CaptureHardware(PartInstance part, long? ownedOrder)
        {
            if (part == null) throw new ArgumentNullException(nameof(part));
            ValidatePart(part, ownedOrder);
            return new TypedStateRecord(HardwareTable, part.instanceId, new[]
            {
                TypedStateField.Text("part_id", part.instanceId),
                SqlitePhysicalPartRow.OptionalInteger("owned_order", ownedOrder),
                TypedStateField.Text("definition_id", part.definitionId),
                TypedStateField.Int64("value_version", part.version),
                TypedStateField.Int64("location", (int)part.location),
                SqlitePhysicalPartRow.TextField("owner_id", part.ownerId),
                SqlitePhysicalPartRow.TextField("slot", part.slot),
                SqlitePhysicalPartRow.TextField("storage_id", part.storageId)
            });
        }

        internal static TypedStateRecord CaptureCondition(string partId, ComponentCondition condition)
        {
            if (partId == null) throw new ArgumentNullException(nameof(partId));
            if (partId.Length == 0) throw new ArgumentException("Part identity must be nonempty.", nameof(partId));
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            ValidateCondition(condition);
            ClutchConditionState clutch = condition.clutch;
            return new TypedStateRecord(ConditionTable, partId, new[]
            {
                TypedStateField.Text("part_id", partId),
                SqlitePhysicalPartRow.FloatField("health_bits", condition.health),
                SqlitePhysicalPartRow.BoolField("failed", condition.failed),
                SqlitePhysicalPartRow.TextField("failure_reason", condition.failureReason),
                SqlitePhysicalPartRow.DoubleField("running_seconds_bits", condition.runningSeconds),
                SqlitePhysicalPartRow.DoubleField("distance_m_bits", condition.distanceM),
                SqlitePhysicalPartRow.DoubleField("stress_exposure_bits", condition.stressExposure),
                SqlitePhysicalPartRow.DoubleField("temperature_c_bits", condition.temperatureC),
                SqlitePhysicalPartRow.DoubleField("slip_energy_j_bits", condition.slipEnergyJ),
                SqlitePhysicalPartRow.DoubleField("deposits_bits", condition.deposits),
                SqlitePhysicalPartRow.DoubleField("leak_severity_bits", condition.leakSeverity),
                SqlitePhysicalPartRow.DoubleField("adjustment_error_bits", condition.adjustmentError),
                SqlitePhysicalPartRow.DoubleField("service_wear_remainder_bits", condition.serviceWearRemainder),
                TypedStateField.Int64("service_count", condition.serviceCount),
                TypedStateField.Int64("recondition_count", condition.reconditionCount),
                SqlitePhysicalPartRow.TextField("last_service", condition.lastService),
                SqlitePhysicalPartRow.BoolField("members_present", condition.elements != null),
                clutch == null ? TypedStateField.Null("clutch_version") : TypedStateField.Int64("clutch_version", clutch.version),
                clutch == null ? TypedStateField.Null("clutch_oil_litres_bits") : SqlitePhysicalPartRow.DoubleField("clutch_oil_litres_bits", clutch.oilLitres),
                clutch == null ? TypedStateField.Null("clutch_oil_condition_bits") : SqlitePhysicalPartRow.DoubleField("clutch_oil_condition_bits", clutch.oilCondition)
            });
        }

        internal static TypedStateRecord[] CaptureMembers(PartInstance part)
        {
            if (part == null) throw new ArgumentNullException(nameof(part));
            if (string.IsNullOrEmpty(part.instanceId)) throw new ArgumentException("Part identity must be nonempty.", nameof(part));
            if (part.condition == null) throw new ArgumentException("Part condition is required.", nameof(part));
            EngineElement[] elements = part.condition.elements;
            if (elements == null || elements.Length == 0) return Array.Empty<TypedStateRecord>();
            if (elements.Length > MaximumMembers) throw new ArgumentException("A physical part may contain at most 128 members.", nameof(part));
            var rows = new TypedStateRecord[elements.Length];
            var ids = new HashSet<string>(StringComparer.Ordinal) { part.instanceId };
            for (int i = 0; i < elements.Length; i++)
            {
                EngineElement member = elements[i];
                if (member == null || string.IsNullOrEmpty(member.id) || !ids.Add(member.id))
                    throw new ArgumentException("Member rows require unique, nonempty identities.", nameof(part));
                rows[i] = TypedPartMemberRecord.Capture(member, part.instanceId, i);
            }
            return rows;
        }

        internal static PartInstance Restore(TypedStateRecord hardware, TypedStateRecord condition,
            IReadOnlyList<TypedStateRecord> members, out long? ownedOrder)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            if (members == null) throw new ArgumentNullException(nameof(members));
            var h = new SqlitePhysicalPartRow(hardware, HardwareTable, HardwareColumns);
            string partId = h.Text(0);
            ownedOrder = h.OptionalLong(1);
            string definitionId = h.Text(2);
            long version = h.Long(3);
            long rawLocation = h.Long(4);
            string ownerId = h.Text(5, true);
            string slot = h.Text(6, true);
            string storageId = h.Text(7, true);
            if (string.IsNullOrEmpty(definitionId) || version != ValueVersion || rawLocation < 0 || rawLocation > 2 || ownedOrder < 0)
                throw Corrupt("Invalid hardware identity, version, location or order.");
            PartLocation location = (PartLocation)rawLocation;
            if (!PlacementMatches(location, ownerId, slot, ownedOrder))
                throw Corrupt("Hardware owner and slot do not agree with its location.");

            var c = new SqlitePhysicalPartRow(condition, ConditionTable, ConditionColumns);
            if (c.Text(0) != partId) throw Corrupt("Condition root does not match hardware.");
            return new PartInstance
            {
                version = (int)version,
                instanceId = partId,
                definitionId = definitionId,
                storageId = storageId,
                location = location,
                ownerId = ownerId,
                slot = slot,
                condition = new ComponentCondition
                {
                    health = c.Float(1),
                    failed = c.Flag(2),
                    failureReason = c.Text(3, true),
                    runningSeconds = c.Double(4),
                    distanceM = c.Double(5),
                    stressExposure = c.Double(6),
                    temperatureC = c.Double(7),
                    slipEnergyJ = c.Double(8),
                    deposits = c.Double(9),
                    leakSeverity = c.Double(10),
                    adjustmentError = c.Double(11),
                    serviceWearRemainder = c.Double(12),
                    serviceCount = c.Int(13),
                    reconditionCount = c.Int(14),
                    lastService = c.Text(15, true),
                    elements = RestoreMembers(partId, c.Flag(16), members),
                    clutch = RestoreClutch(c)
                }
            };
        }

        static EngineElement[] RestoreMembers(string partId, bool present, IReadOnlyList<TypedStateRecord> members)
        {
            if (!present && members.Count != 0) throw Corrupt("Null member collection has member rows.");
            if (members.Count == 0) return present ? Array.Empty<EngineElement>() : null;
            if (members.Count > MaximumMembers) throw Corrupt("Too many physical members.");

            var ordered = new EngineElement[members.Count];
            var ids = new HashSet<string>(StringComparer.Ordinal) { partId };
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i] == null) throw Corrupt("Null member row.");
                var member = TypedPartMemberRecord.Restore(members[i], out string memberPartId, out long? memberOrder);
                if (memberPartId != partId || !memberOrder.HasValue || memberOrder.Value < 0 || memberOrder.Value >= members.Count)
                    throw Corrupt("Orphaned or out-of-range member ordinal.");
                int ordinal = (int)memberOrder.Value;
                if (ordered[ordinal] != null || !ids.Add(member.id)) throw Corrupt("Duplicate member ordinal or identity.");
                ordered[ordinal] = member;
            }
            return ordered;
        }

        static ClutchConditionState RestoreClutch(SqlitePhysicalPartRow row)
        {
            bool versionNull = row.IsNull(17), litresNull = row.IsNull(18), qualityNull = row.IsNull(19);
            if (versionNull || litresNull || qualityNull)
            {
                if (versionNull && litresNull && qualityNull) return null;
                throw Corrupt("Clutch fields must be all NULL or all present.");
            }
            int version = row.Int(17);
            if (version < 0 || version > 1) throw Corrupt("Unsupported clutch state version.");
            return new ClutchConditionState { version = version, oilLitres = row.Double(18), oilCondition = row.Double(19) };
        }

        static void ValidatePart(PartInstance part, long? ownedOrder)
        {
            if (string.IsNullOrEmpty(part.instanceId) || string.IsNullOrEmpty(part.definitionId)) throw new ArgumentException("Part identities must be nonempty.", nameof(part));
            if (part.version != ValueVersion || (int)part.location < 0 || (int)part.location > 2)
                throw new ArgumentException("Unsupported part version or location.", nameof(part));
            if (ownedOrder < 0) throw new ArgumentException("Owned order cannot be negative.", nameof(ownedOrder));
            if (!PlacementMatches(part.location, part.ownerId, part.slot, ownedOrder))
                throw new ArgumentException("Owner, slot and order do not agree with part location.", nameof(part));
        }

        static bool PlacementMatches(PartLocation location, string ownerId, string slot, long? ownedOrder)
        {
            if (location == PartLocation.Inventory) return string.IsNullOrEmpty(ownerId) && string.IsNullOrEmpty(slot);
            return ownedOrder.HasValue && !string.IsNullOrEmpty(ownerId) && !string.IsNullOrEmpty(slot);
        }

        static void ValidateCondition(ComponentCondition condition)
        {
            if (condition.elements != null && condition.elements.Length > MaximumMembers) throw new ArgumentException("A physical part may contain at most 128 members.", nameof(condition));
            if (condition.clutch != null && (condition.clutch.version < 0 || condition.clutch.version > 1)) throw new ArgumentException("Unsupported clutch state version.", nameof(condition));
        }
        static InvalidDataException Corrupt(string message) => new InvalidDataException(message);
    }
}
