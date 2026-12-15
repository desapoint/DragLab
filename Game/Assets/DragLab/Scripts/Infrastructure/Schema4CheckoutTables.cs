using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DragLab.Infrastructure
{
    /// <summary>Typed transport for the sixteen profile-owned schema 4 tables.</summary>
    internal static partial class Schema4CheckoutTables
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

        sealed class UniqueIndex
        {
            internal readonly string[] Columns;
            internal UniqueIndex(string[] columns) { Columns = columns; }
        }

        sealed class ForeignKey
        {
            internal readonly string ChildTable;
            internal readonly string ParentTable;
            internal readonly string[] ChildColumns;
            internal readonly string[] ParentColumns;
            internal ForeignKey(string childTable, string parentTable, string[] childColumns, string[] parentColumns)
            { ChildTable = childTable; ParentTable = parentTable; ChildColumns = childColumns; ParentColumns = parentColumns; }
        }

        // Kind codes: T=text, I=64-bit INTEGER, B=bounded BLOB; lowercase is nullable.
        static readonly Table[] Tables =
        {
            // Keep the job before its ordered targets for parent-first insertion.
            // Reverse deletion then removes targets before their job.
            new Table("engine_rebuild_jobs", "car_id,job_id,engine_id,started_utc_ticks,ready_utc_ticks,paid_price", "TTTIII", 0),
            new Table("engine_rebuild_targets", "car_id,target_order,part_id,definition_id,replace_part", "TITTI", 0, 1),
            new Table("part_hardware", "part_id,owned_order,definition_id,value_version,location,owner_id,slot,storage_id", "TiTIIttt", 0),
            new Table("part_conditions", "part_id,health_bits,failed,failure_reason,running_seconds_bits,distance_m_bits,stress_exposure_bits,temperature_c_bits,slip_energy_j_bits,deposits_bits,leak_severity_bits,adjustment_error_bits,service_wear_remainder_bits,service_count,recondition_count,last_service,members_present,clutch_version,clutch_oil_litres_bits,clutch_oil_condition_bits", "TIItIIIIIIIIIIItIiii", 0),
            new Table("part_members", "member_id,part_id,member_order,type_tag,element_definition_id,role,cylinder,valve,health_bits,severity_bits,wear_remainder_bits,fault,tire_failed,tire_failure_reason,tire_temperature_c_bits,tire_slip_energy_j_bits,tire_distance_m_bits,tire_last_contact_work_j_bits,tire_consumed_life_bits,tire_running_seconds_bits", "TtiItTIIIIIIitiiiiii", 0),
            new Table("loose_part_units", "member_id,owned_order,definition_id,storage_id,unit_price,tire_unit", "TiTtII", 0),
            new Table("parts_dealer_listings", "listing_id,listing_order,paid_price,part_id,member_id", "TIItt", 0),
            new Table("owner_slot_bindings", "owner_id,slot,part_id,binding_order", "TTTI", 0, 1),
            new Table("car_engine_links", "car_id,engine_assembly_id", "Tt", 0),
            new Table("engine_placements", "engine_id,parent_vehicle_id,storage_id", "Ttt", 0),
            new Table("owner_active_tunes", "owner_id,value_version,value_blob", "TIB", 0),
            new Table(TypedCarPaintRecord.Table, "car_id,paint_hex", "Tt", 0),
            new Table("parts_commerce_epoch", "singleton,market_version,market_seed,market_generation,guarantee_at_refresh,completed_runs", "IIIIII", 0),
            new Table("new_part_stock", "market_generation,stock_order,units,initial_units,delivery_percent,discovered", "IIIIII", 0, 1),
            new Table("new_part_aliases", "market_generation,stock_order,alias_order,definition_id", "IIIT", 0, 1, 2),
            new Table("parts_cart_hold", "singleton,car_id,hold_version,created_run,expires_run,market_generation", "ITIIII", 0),
            new Table("parts_cart_lines", "singleton,line_order,action,quantity,install,prepared_block,preparation_owner,definition_id,asset_id,role,destination,destination_id", "IIIIIIttttIt", 0, 1),
            new Table("parts_cart_positions", "singleton,line_order,position_order,position_id", "IIIt", 0, 1, 2),
            new Table("parts_cart_supply", "singleton,supply_order,definition_id,units,market_generation", "IITII", 0, 1)
        };

        static readonly Table[] Schema4Tables = Tables.Where(table => !TypedEngineRebuildRecords.IsEngineRebuildTable(table.Name) && table.Name != TypedCarPaintRecord.Table).ToArray();
        static readonly Table[] Schema5Tables = Tables.Where(table => table.Name != TypedCarPaintRecord.Table).ToArray();
        static readonly Table[] Schema7OnlyTables =
        {
            new Table(TypedSavedSetupRecords.BlueprintTable,
                "setup_id,setup_ordinal,name,vehicle_definition_id,scope,tune_value_version,tune_value_blob", "TITTIIB", 0),
            new Table(TypedSavedSetupRecords.PartTable,
                "setup_id,part_ordinal,slot,definition_id,wheel_count,tire_count", "TITTii", 0, 1),
            new Table(TypedSavedSetupRecords.FitmentTable,
                "setup_id,part_ordinal,kind,corner,definition_id", "TIIIT", 0, 1, 2, 3)
        };
        static readonly Table[] Schema7Tables = Tables.Concat(Schema7OnlyTables).ToArray();
        static readonly Dictionary<string, Table> ByName = Schema7Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);

        static Table[] TablesFor(SqliteNative db)
        {
            int version = int.TryParse(db.Scalar("PRAGMA user_version"), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
            if (version == SqliteStateStore.SelectedSchema8Version) return Schema8Tables.Value;
            if (version == SqliteStateStore.SelectedSchema7Version) return Schema7Tables;
            if (version == SqliteStateStore.SelectedSchema6Version) return Tables;
            return version == SqliteStateStore.SelectedSchema5Version ? Schema5Tables : Schema4Tables;
        }

        internal static bool Contains(string table) => table != null && ByName.ContainsKey(table);

        internal static TypedStateRecord[] Read(SqliteNative db)
            => ReadTables(db, null);

        static TypedStateRecord[] ReadTables(SqliteNative db, IReadOnlyList<Table> tables)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 4 checkout reads require a caller-owned transaction.");
            var result = new List<TypedStateRecord>();
            foreach (var table in tables ?? TablesFor(db))
            {
                var rows = db.QueryValues(table.SelectSql, BlobByteLimit(table.Name));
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
            => InsertTables(db, rows, Schema7Tables, ByName);

        static void InsertTables(SqliteNative db, IReadOnlyList<TypedStateRecord> rows,
            IReadOnlyList<Table> tables, IReadOnlyDictionary<string, Table> byName)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 4 checkout inserts require a caller-owned transaction.");
            var validated = new Dictionary<Table, List<TypedStateRecord>>();
            var keys = new HashSet<(string Table, string Key)>();
            foreach (var row in rows)
            {
                if (row == null) throw new ArgumentException("Rows cannot contain null.", nameof(rows));
                if (!byName.TryGetValue(row.TableName, out var table)) throw new InvalidDataException("Unknown schema 4 profile table: " + row.TableName);
                Validate(table, row);
                if (!keys.Add((table.Name, row.RecordKey))) throw new InvalidDataException("Duplicate schema 4 row key: " + table.Name + ".");
                if (!validated.TryGetValue(table, out var group)) validated.Add(table, group = new List<TypedStateRecord>());
                group.Add(row);
            }
            foreach (var table in tables)
            {
                if (!validated.TryGetValue(table, out var group)) continue;
                using (var statement = db.Prepare(table.InsertSql))
                    foreach (var row in group) statement.Execute(row.SqlValues());
            }
        }

        /// <summary>Reconcile these profile tables in-place. The caller owns the transaction.</summary>
        internal static void Reconcile(SqliteNative db, IReadOnlyList<TypedStateRecord> prior, IReadOnlyList<TypedStateRecord> desired)
            => Reconcile(db, prior, desired, null, ByName);

        static void Reconcile(SqliteNative db, IReadOnlyList<TypedStateRecord> prior, IReadOnlyList<TypedStateRecord> desired,
            Table[] tables, IReadOnlyDictionary<string, Table> byName)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (prior == null) throw new ArgumentNullException(nameof(prior));
            if (desired == null) throw new ArgumentNullException(nameof(desired));
            if (!db.IsInTransaction) throw new InvalidOperationException("Schema 4 checkout reconciliation requires a caller-owned transaction.");

            var oldRows = IndexRows(prior, "prior", byName);
            var newRows = IndexRows(desired, "desired", byName);
            var applicableTables = tables ?? TablesFor(db);
            var uniqueIndexes = ReadUniqueIndexes(db, applicableTables);
            // Free unique tuples before moving rows or inserting their new claimants.
            var deleteSet = FindUniqueHoldersToStage(oldRows, newRows, uniqueIndexes);
            foreach (var key in oldRows.Keys)
                if (!newRows.ContainsKey(key)) deleteSet.Add(key);
            if (deleteSet.Count != 0) ExpandCascadeClosure(oldRows, deleteSet, ReadCascadeForeignKeys(db, applicableTables, byName));

            // Delete the explicit affected closure child-first. Foreign keys stay ON;
            // deferred constraints permit owner/parent swaps within this transaction.
            foreach (var table in applicableTables.Reverse())
                using (var statement = db.Prepare(DeleteSql(table)))
                    foreach (var key in deleteSet.Where(k => k.Table == table.Name))
                        if (oldRows.TryGetValue(key, out var row)) statement.Execute(KeyValues(table, row));

            // Apply non-staged changes by key, then reinsert only additions and rows
            // removed as part of the cascade closure. Table order is parent-first.
            foreach (var table in applicableTables)
            {
                string updateSql = UpdateSql(table);
                using (var update = db.Prepare(updateSql))
                using (var insert = db.Prepare(table.InsertSql))
                {
                    foreach (var pair in newRows.Where(p => p.Key.Table == table.Name))
                    {
                        if (!oldRows.TryGetValue(pair.Key, out var before) || deleteSet.Contains(pair.Key))
                            insert.Execute(pair.Value.SqlValues());
                        else if (!Same(before, pair.Value))
                        {
                            var values = pair.Value.SqlValues();
                            var args = new object[values.Length];
                            int n = 0;
                            for (int i = 0; i < values.Length; i++) if (!table.Key.Contains(i)) args[n++] = values[i];
                            foreach (int index in table.Key) args[n++] = values[index];
                            update.Execute(args);
                        }
                    }
                }
            }
        }

        static Dictionary<(string Table, string Key), TypedStateRecord> IndexRows(IReadOnlyList<TypedStateRecord> rows, string label,
            IReadOnlyDictionary<string, Table> byName)
        {
            var result = new Dictionary<(string Table, string Key), TypedStateRecord>();
            foreach (var row in rows)
            {
                if (row == null || !byName.TryGetValue(row.TableName, out var table)) throw new InvalidDataException("Invalid " + label + " checkout authority row.");
                Validate(table, row);
                var key = (row.TableName, row.RecordKey);
                if (result.ContainsKey(key)) throw new InvalidDataException("Duplicate " + label + " schema 4 row key: " + row.TableName + ".");
                result.Add(key, row);
            }
            return result;
        }

        static bool Same(TypedStateRecord left, TypedStateRecord right) =>
            string.Equals(left.HashHex(), right.HashHex(), StringComparison.Ordinal);

        static string DeleteSql(Table table) => "DELETE FROM " + table.Name + " WHERE " +
            string.Join(" AND ", table.Key.Select((column, i) => table.Columns[column] + "=?" + (i + 1).ToString(CultureInfo.InvariantCulture)));

        static object[] KeyValues(Table table, TypedStateRecord row)
        {
            var fields = row.Fields();
            return table.Key.Select(index => fields[index].SqlValue()).ToArray();
        }

        static string UpdateSql(Table table)
        {
            var updates = Enumerable.Range(0, table.Columns.Length).Where(i => !table.Key.Contains(i)).ToArray();
            return "UPDATE " + table.Name + " SET " + string.Join(",", updates.Select((column, i) => table.Columns[column] + "=?" + (i + 1).ToString(CultureInfo.InvariantCulture))) +
                " WHERE " + string.Join(" AND ", table.Key.Select((column, i) => table.Columns[column] + "=?" + (updates.Length + i + 1).ToString(CultureInfo.InvariantCulture)));
        }

        static Dictionary<string, UniqueIndex[]> ReadUniqueIndexes(SqliteNative db, IEnumerable<Table> selected = null)
        {
            var result = new Dictionary<string, UniqueIndex[]>(StringComparer.Ordinal);
            foreach (var table in selected ?? Tables)
            {
                var indexes = new List<UniqueIndex>();
                foreach (var index in db.Query("PRAGMA index_list('" + table.Name + "')"))
                {
                    if (index.Length < 4 || index[2] != "1" || index[3] == "pk") continue;
                    var columns = db.Query("PRAGMA index_info('" + index[1].Replace("'", "''") + "')").OrderBy(r => int.Parse(r[0], CultureInfo.InvariantCulture)).Select(r => r[2]).ToArray();
                    if (columns.Length > 0) indexes.Add(new UniqueIndex(columns));
                }
                result.Add(table.Name, indexes.ToArray());
            }
            return result;
        }

        static HashSet<(string Table, string Key)> FindUniqueHoldersToStage(
            Dictionary<(string Table, string Key), TypedStateRecord> oldRows,
            Dictionary<(string Table, string Key), TypedStateRecord> newRows,
            Dictionary<string, UniqueIndex[]> uniqueIndexes)
        {
            var staged = new HashSet<(string Table, string Key)>();
            foreach (var table in uniqueIndexes)
            foreach (var index in table.Value)
            {
                var holders = new Dictionary<string, (string Table, string Key)> (StringComparer.Ordinal);
                foreach (var old in oldRows.Where(p => p.Key.Table == table.Key))
                {
                    var signature = UniqueSignature(old.Value, index.Columns);
                    if (signature != null) holders[signature] = old.Key;
                }
                foreach (var incoming in newRows.Where(p => p.Key.Table == table.Key))
                {
                    var signature = UniqueSignature(incoming.Value, index.Columns);
                    if (signature == null || !holders.TryGetValue(signature, out var holder) || holder == incoming.Key) continue;
                    // The current holder must be removed before an incoming row can
                    // claim its tuple, including when that incoming row has a new PK.
                    if (!newRows.TryGetValue(holder, out var final) || UniqueSignature(final, index.Columns) != signature)
                        staged.Add(holder);
                }
            }
            return staged;
        }

        static string UniqueSignature(TypedStateRecord row, string[] columns)
        {
            var fields = row.Fields();
            var signature = new StringBuilder();
            foreach (string name in columns)
            {
                object value = fields.First(f => f.Name == name).SqlValue();
                if (value == null) return null;
                string text;
                char kind;
                if (value is string stringValue) { kind = 'T'; text = stringValue; }
                else if (value is long integer) { kind = 'I'; text = integer.ToString(CultureInfo.InvariantCulture); }
                else if (value is byte[] bytes) { kind = 'B'; text = Convert.ToBase64String(bytes); }
                else throw new InvalidDataException("Unsupported unique index value.");
                signature.Append(kind).Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
            }
            return signature.ToString();
        }

        static List<ForeignKey> ReadCascadeForeignKeys(SqliteNative db, IEnumerable<Table> selected,
            IReadOnlyDictionary<string, Table> byName = null)
        {
            byName ??= ByName;
            var result = new List<ForeignKey>();
            foreach (var child in selected)
            {
                var rows = db.Query("PRAGMA foreign_key_list('" + child.Name + "')");
                foreach (var group in rows.Where(r => r.Length >= 7 && string.Equals(r[6], "CASCADE", StringComparison.OrdinalIgnoreCase)).GroupBy(r => r[0]))
                {
                    var ordered = group.OrderBy(r => int.Parse(r[1], CultureInfo.InvariantCulture)).ToArray();
                    string parentTable = ordered[0][2];
                    if (!byName.TryGetValue(parentTable, out var parent)) continue;
                    var parentColumns = ordered.Select((row, i) => string.IsNullOrEmpty(row[4])
                        ? parent.Columns[parent.Key[i]] : row[4]).ToArray();
                    result.Add(new ForeignKey(child.Name, parentTable, ordered.Select(row => row[3]).ToArray(), parentColumns));
                }
            }
            return result;
        }

        static void ExpandCascadeClosure(Dictionary<(string Table, string Key), TypedStateRecord> oldRows,
            HashSet<(string Table, string Key)> deleteSet, List<ForeignKey> foreignKeys)
        {
            var byParent = foreignKeys.ToLookup(fk => fk.ParentTable, StringComparer.Ordinal);
            var children = foreignKeys.ToDictionary(fk => fk,
                fk => oldRows.Where(pair => pair.Key.Table == fk.ChildTable)
                    .ToLookup(pair => UniqueSignature(pair.Value, fk.ChildColumns), pair => pair.Key));
            var queue = new Queue<(string Table, string Key)>(deleteSet);
            while (queue.Count > 0)
            {
                var parentKey = queue.Dequeue();
                if (!oldRows.TryGetValue(parentKey, out var parent)) continue;
                foreach (var foreignKey in byParent[parentKey.Table])
                {
                    string signature = UniqueSignature(parent, foreignKey.ParentColumns);
                    if (signature == null) continue;
                    foreach (var child in children[foreignKey][signature])
                        if (deleteSet.Add(child)) queue.Enqueue(child);
                }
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

        static int BlobByteLimit(string table) => table == TypedActiveTuneRecord.Table || table == TypedSavedSetupRecords.BlueprintTable ||
            table == "vehicle_dealer_offers" || table == "prepared_engine_offers"
            ? TypedActiveTuneRecord.MaximumPayloadBytes : 0;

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
                if (BlobByteLimit(table.Name) > 0 && fields[i].Kind == TypedStateValueKind.Blob &&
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
