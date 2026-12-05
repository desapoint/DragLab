using System;
using System.IO;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Lossless typed storage for one of the fourteen physical member types.</summary>
    internal static class TypedPartMemberRecord
    {
        internal const string Table = "part_members";
        internal const int TireTypeTag = 14;

        static readonly string[] Columns =
        {
            "member_id", "part_id", "member_order", "type_tag", "element_definition_id", "role",
            "cylinder", "valve", "health_bits", "severity_bits", "wear_remainder_bits", "fault",
            "tire_failed", "tire_failure_reason", "tire_temperature_c_bits", "tire_slip_energy_j_bits",
            "tire_distance_m_bits", "tire_last_contact_work_j_bits", "tire_consumed_life_bits", "tire_running_seconds_bits"
        };

        internal static TypedStateRecord Capture(EngineElement member, string partId, long? memberOrder)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            ValidateParent(partId, memberOrder);
            int tag = TypeTag(member);
            ValidateCommon(member);

            var tire = member as TireCondition;
            return new TypedStateRecord(Table, member.id, new[]
            {
                TypedStateField.Text("member_id", member.id),
                SqlitePhysicalPartRow.TextField("part_id", partId),
                SqlitePhysicalPartRow.OptionalInteger("member_order", memberOrder),
                TypedStateField.Int64("type_tag", tag),
                SqlitePhysicalPartRow.TextField("element_definition_id", member.definitionId),
                TypedStateField.Text("role", member.role),
                TypedStateField.Int64("cylinder", member.cylinder),
                TypedStateField.Int64("valve", member.valve),
                SqlitePhysicalPartRow.FloatField("health_bits", member.health),
                SqlitePhysicalPartRow.FloatField("severity_bits", member.severity),
                SqlitePhysicalPartRow.DoubleField("wear_remainder_bits", member.wearRemainder),
                TypedStateField.Int64("fault", (int)member.fault),
                tire == null ? TypedStateField.Null("tire_failed") : SqlitePhysicalPartRow.BoolField("tire_failed", tire.failed),
                SqlitePhysicalPartRow.TextField("tire_failure_reason", tire == null ? null : tire.failureReason),
                tire == null ? TypedStateField.Null("tire_temperature_c_bits") : SqlitePhysicalPartRow.DoubleField("tire_temperature_c_bits", tire.temperatureC),
                tire == null ? TypedStateField.Null("tire_slip_energy_j_bits") : SqlitePhysicalPartRow.DoubleField("tire_slip_energy_j_bits", tire.slipEnergyJ),
                tire == null ? TypedStateField.Null("tire_distance_m_bits") : SqlitePhysicalPartRow.DoubleField("tire_distance_m_bits", tire.distanceM),
                tire == null ? TypedStateField.Null("tire_last_contact_work_j_bits") : SqlitePhysicalPartRow.DoubleField("tire_last_contact_work_j_bits", tire.lastContactWorkJ),
                tire == null ? TypedStateField.Null("tire_consumed_life_bits") : SqlitePhysicalPartRow.DoubleField("tire_consumed_life_bits", tire.consumedLife),
                tire == null ? TypedStateField.Null("tire_running_seconds_bits") : SqlitePhysicalPartRow.DoubleField("tire_running_seconds_bits", tire.runningSeconds)
            });
        }

        internal static string ParentId(TypedStateRecord row) => new SqlitePhysicalPartRow(row, Table, Columns).Text(1, true);

        internal static EngineElement Restore(TypedStateRecord row, out string partId, out long? memberOrder)
        {
            var data = new SqlitePhysicalPartRow(row, Table, Columns);
            partId = data.Text(1, true);
            memberOrder = data.OptionalLong(2);
            ValidateParent(partId, memberOrder);

            int tag = data.Int(3);
            EngineElement member = Create(tag);
            member.id = data.Text(0);
            member.definitionId = data.Text(4, true);
            member.role = data.Text(5);
            member.cylinder = data.Int(6);
            member.valve = data.Int(7);
            member.health = data.Float(8);
            member.severity = data.Float(9);
            member.wearRemainder = data.Double(10);
            member.fault = (ElementFault)data.Int(11);
            ValidateCommon(member);

            if (member is TireCondition tire)
            {
                tire.failed = data.Flag(12);
                tire.failureReason = data.Text(13, true);
                tire.temperatureC = data.Double(14);
                tire.slipEnergyJ = data.Double(15);
                tire.distanceM = data.Double(16);
                tire.lastContactWorkJ = data.Double(17);
                tire.consumedLife = data.Double(18);
                tire.runningSeconds = data.Double(19);
            }
            else
            {
                for (int i = 12; i < Columns.Length; i++)
                    if (!data.IsNull(i))
                        throw new InvalidDataException("Non-tire physical member contains tire state.");
            }
            return member;
        }

        static void ValidateParent(string partId, long? memberOrder)
        {
            if (partId == null && !memberOrder.HasValue) return;
            if (string.IsNullOrEmpty(partId) || !memberOrder.HasValue || memberOrder.Value < 0)
                throw new InvalidDataException("Physical member parent and order must both be absent or both be valid.");
        }

        static void ValidateCommon(EngineElement member)
        {
            if (string.IsNullOrEmpty(member.id) || string.IsNullOrEmpty(member.role) || member.cylinder < -1 || member.cylinder > 15 ||
                member.valve < -1 || member.valve > 7 || (int)member.fault < (int)ElementFault.None || (int)member.fault > (int)ElementFault.Seized ||
                !EngineElements.FaultAllowed(member))
                throw new InvalidDataException("Invalid physical member identity, role, position, or fault.");
        }

        static int TypeTag(EngineElement member)
        {
            Type type = member.GetType();
            if (type == typeof(PistonElement)) return 1;
            if (type == typeof(ConnectingRodElement)) return 2;
            if (type == typeof(PistonRingElement)) return 3;
            if (type == typeof(BearingElement)) return 4;
            if (type == typeof(ValveElement)) return 5;
            if (type == typeof(ValveSpringElement)) return 6;
            if (type == typeof(ValveSealElement)) return 7;
            if (type == typeof(FollowerElement)) return 8;
            if (type == typeof(WheelElement)) return 9;
            if (type == typeof(IgnitionElement)) return 10;
            if (type == typeof(SparkPlugElement)) return 11;
            if (type == typeof(GlowPlugElement)) return 12;
            if (type == typeof(FuelSystemElement)) return 13;
            if (type == typeof(TireCondition)) return TireTypeTag;
            throw new InvalidDataException("Unsupported physical member concrete type.");
        }

        static EngineElement Create(int tag)
        {
            switch (tag)
            {
                case 1: return new PistonElement();
                case 2: return new ConnectingRodElement();
                case 3: return new PistonRingElement();
                case 4: return new BearingElement();
                case 5: return new ValveElement();
                case 6: return new ValveSpringElement();
                case 7: return new ValveSealElement();
                case 8: return new FollowerElement();
                case 9: return new WheelElement();
                case 10: return new IgnitionElement();
                case 11: return new SparkPlugElement();
                case 12: return new GlowPlugElement();
                case 13: return new FuelSystemElement();
                case 14: return new TireCondition();
                default: throw new InvalidDataException("Unknown physical member type tag.");
            }
        }
    }
}
