using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DragLab.Infrastructure
{
    /// <summary>Typed transport for the sixteen profile-owned schema 4 tables.</summary>
    internal static class Schema4CheckoutTables
    {
        sealed class Table
        {
            internal readonly string Name;
            internal readonly string[] Columns;
            internal readonly char[] Kinds;
            internal readonly int[] Key;
            internal readonly string SelectSql;
            internal readonly string InsertSql;

            internal Table(string name, string columns, string kinds, params int[] key)
            {
                Name = name;
                Columns = columns.Split(',');
                Kinds = kinds.ToCharArray();
                Key = key;
                if (Columns.Length != Kinds.Length || Key.Length == 0) throw new InvalidOperationException("Invalid schema 4 table declaration: " + name);
                string list = string.Join(",", Columns);
                SelectSql = "SELECT " + list + " FROM " + name + " ORDER BY " + string.Join(",", Key.Select(i => Columns[i]));
                InsertSql = "INSERT INTO " + name + "(" + list + ") VALUES(" + string.Join(",", Columns.Select(_ => "?")) + ")";
            }
        }

        // Kind codes: T=text, I=64-bit INTEGER, B=bounded BLOB; lowercase is nullable.
        static readonly Table[] Tables =
        {
            new Table("part_hardware", "part_id,owned_order,definition_id,value_version,location,owner_id,slot,storage_id", "TiTIIttt", 0),
            new Table("part_conditions", "part_id,health_bits,failed,failure_reason,running_seconds_bits,distance_m_bits,stress_exposure_bits,temperature_c_bits,slip_energy_j_bits,deposits_bits,leak_severity_bits,adjustment_error_bits,service_wear_remainder_bits,service_count,recondition_count,last_service,members_present,clutch_version,clutch_oil_litres_bits,clutch_oil_condition_bits", "TIItIIIIIIIIIIItIiii", 0),
            new Table("part_members", "member_id,part_id,member_order,type_tag,element_definition_id,role,cylinder,valve,health_bits,severity_bits,wear_remainder_bits,fault,tire_failed,tire_failure_reason,tire_temperature_c_bits,tire_slip_energy_j_bits,tire_distance_m_bits,tire_last_contact_work_j_bits,tire_consumed_life_bits,tire_running_seconds_bits", "TtiItTIIIIIIitiiiiii", 0),
            new Table("loose_part_units", "member_id,owned_order,definition_id,storage_id,unit_price,tire_unit", "TiTtII", 0),
            new Table("parts_dealer_listings", "listing_id,listing_order,paid_price,part_id,member_id", "TIItt", 0),
            new Table("owner_slot_bindings", "owner_id,slot,part_id,binding_order", "TTTI", 0, 1),
            new Table("car_engine_links", "car_id,engine_assembly_id", "Tt", 0),
            new Table("engine_placements", "engine_id,parent_vehicle_id,storage_id", "Ttt", 0),
            new Table("owner_active_tunes", "owner_id,value_version,value_blob", "TIB", 0),
            new Table("parts_commerce_epoch", "singleton,market_version,market_seed,market_generation,guarantee_at_refresh,completed_runs", "IIIIII", 0),
            new Table("new_part_stock", "market_generation,stock_order,units,initial_units,delivery_percent,discovered", "IIIIII", 0, 1),
            new Table("new_part_aliases", "market_generation,stock_order,alias_order,definition_id", "IIIT", 0, 1, 2),
            new Table("parts_cart_hold", "singleton,car_id,hold_version,created_run,expires_run,market_generation", "ITIIII", 0),
            new Table("parts_cart_lines", "singleton,line_order,action,quantity,install,prepared_block,preparation_owner,definition_id,asset_id,role,destination,destination_id", "IIIIIIttttIt", 0, 1),
            new Table("parts_cart_positions", "singleton,line_order,position_order,position_id", "IIIt", 0, 1, 2),
            new Table("parts_cart_supply", "singleton,supply_order,definition_id,units,market_generation", "IITII", 0, 1)
        };

        static readonly Dictionary<string, Table> ByName = Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);

        internal static bool Contains(string table) => table != null && ByName.ContainsKey(table);

        internal static TypedStateRecord[] Read(SqliteNative db)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 4 checkout reads require a caller-owned transaction.");
            var result = new List<TypedStateRecord>();
            foreach (var table in Tables)
            {
                var rows = db.QueryValues(table.SelectSql, table.Name == TypedActiveTuneRecord.Table ? TypedActiveTuneRecord.MaximumPayloadBytes : 0);
                foreach (var values in rows)
                {
                    if (values.Length != table.Columns.Length) throw new InvalidDataException("Unexpected schema 4 column count in " + table.Name + ".");
                    var fields = new TypedStateField[values.Length];
                    for (int i = 0; i < values.Length; i++) fields[i] = FromSql(table, i, values[i]);
                    var row = new TypedStateRecord(table.Name, MakeKey(table, fields), fields);
                    Validate(table, row);
                    result.Add(row);
                }
            }
            return result.ToArray();
        }

        internal static void Insert(SqliteNative db, IReadOnlyList<TypedStateRecord> rows)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 4 checkout inserts require a caller-owned transaction.");
            var validated = new Dictionary<Table, List<TypedStateRecord>>();
            var keys = new HashSet<(string Table, string Key)>();
            foreach (var row in rows)
            {
                if (row == null) throw new ArgumentException("Rows cannot contain null.", nameof(rows));
                if (!ByName.TryGetValue(row.TableName, out var table)) throw new InvalidDataException("Unknown schema 4 profile table: " + row.TableName);
                Validate(table, row);
                if (!keys.Add((table.Name, row.RecordKey))) throw new InvalidDataException("Duplicate schema 4 row key: " + table.Name + ".");
                if (!validated.TryGetValue(table, out var group)) validated.Add(table, group = new List<TypedStateRecord>());
                group.Add(row);
            }
            foreach (var table in Tables)
            {
                if (!validated.TryGetValue(table, out var group)) continue;
                using (var statement = db.Prepare(table.InsertSql))
                    foreach (var row in group) statement.Execute(row.SqlValues());
            }
        }

        static TypedStateField FromSql(Table table, int index, object value)
        {
            string name = table.Columns[index];
            char kind = table.Kinds[index];
            if (value == null)
            {
                if (char.IsUpper(kind)) throw new InvalidDataException("Unexpected SQL NULL in " + table.Name + "." + name + ".");
                return TypedStateField.Null(name);
            }
            switch (char.ToUpperInvariant(kind))
            {
                case 'T': if (value is string text) return TypedStateField.Text(name, text); break;
                case 'I': if (value is long integer) return TypedStateField.Int64(name, integer); break;
                case 'B': if (value is byte[] blob) return TypedStateField.Blob(name, blob); break;
            }
            throw new InvalidDataException("Unexpected SQLite storage class in " + table.Name + "." + name + ".");
        }

        static string MakeKey(Table table, TypedStateField[] fields)
        {
            if (table.Key.Length == 1 && char.ToUpperInvariant(table.Kinds[table.Key[0]]) == 'T')
            {
                var field = fields[table.Key[0]];
                if (field.Kind != TypedStateValueKind.Text) throw new InvalidDataException("Invalid text primary key in " + table.Name + ".");
                return TypedStateEncoding.SingleTextKey(field.TextValue);
            }
            if (table.Key.Length == 1 && char.ToUpperInvariant(table.Kinds[table.Key[0]]) == 'I')
            {
                if (fields[table.Key[0]].Kind != TypedStateValueKind.Int64) throw new InvalidDataException("Invalid integer primary key in " + table.Name + ".");
                return fields[table.Key[0]].Int64Value.ToString(CultureInfo.InvariantCulture);
            }
            return TypedStateEncoding.CompositeKey(table.Key.Select(index => fields[index]).ToArray());
        }

        static void Validate(Table table, TypedStateRecord row)
        {
            if (!string.Equals(row.TableName, table.Name, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected schema 4 table identity.");
            var fields = row.Fields();
            if (fields.Length != table.Columns.Length) throw new InvalidDataException("Unexpected schema 4 field count in " + table.Name + ".");
            for (int i = 0; i < fields.Length; i++)
            {
                char kind = table.Kinds[i];
                if (!string.Equals(fields[i].Name, table.Columns[i], StringComparison.Ordinal) ||
                    (fields[i].Kind == TypedStateValueKind.Null ? char.IsUpper(kind) : char.ToUpperInvariant(kind) != KindChar(fields[i].Kind)))
                    throw new InvalidDataException("Unexpected schema 4 field shape in " + table.Name + ".");
                if (table.Name == TypedActiveTuneRecord.Table && fields[i].Kind == TypedStateValueKind.Blob &&
                    (fields[i].BlobBytes.Length < TypedActiveTuneRecord.BasePayloadBytes || fields[i].BlobBytes.Length > TypedActiveTuneRecord.MaximumPayloadBytes))
                    throw new InvalidDataException("Active tune BLOB is outside its versioned bounds.");
            }
            string expected = MakeKey(table, fields);
            if (!string.Equals(expected, row.RecordKey, StringComparison.Ordinal)) throw new InvalidDataException("Schema 4 record key does not match its primary key fields in " + table.Name + ".");
        }

        static char KindChar(TypedStateValueKind kind)
        {
            switch (kind)
            {
                case TypedStateValueKind.Text: return 'T';
                case TypedStateValueKind.Int64: return 'I';
                case TypedStateValueKind.Blob: return 'B';
                default: return '?';
            }
        }
    }
}
