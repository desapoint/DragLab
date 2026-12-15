using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class Schema4CheckoutTables
    {
        // Fluids share typed integrity with schema 3. The base ownership tables
        // are checked as exact relational projections of the typed authority.
        static readonly Table[] ScopedAuxiliaryTables =
        {
            new Table("owners", "id,kind,definition_id", "TTT", 0),
            new Table("components", "id,definition_id,owner_id,location", "TTtI", 0),
            new Table("installed_slots", "owner_id,slot,part_id", "TTT", 0, 1),
            new Table("fluid_states", "owner_kind,owner_id,value_version,oil_litres_bits,coolant_litres_bits,oil_temperature_c_bits,oil_pressure_bar_bits,coolant_pressure_bar_bits,oil_condition_bits,oil_consumed_litres_bits,oil_leaked_litres_bits,coolant_lost_litres_bits,service_elapsed_seconds_bits,oil_burn_lps_bits,oil_leak_lps_bits,coolant_leak_lps_bits,coolant_vent_lps_bits", "TTIIIIIIIIIIIIIII", 0, 1)
        };

        internal static bool TracksIntegrity(string table)
            => table != null && (ByName.ContainsKey(table) || IsVehiclePurchaseTable(table) || table == TypedFluidStateRecord.Table);

        static Table ScopedTable(string name)
        {
            if (name != null && ByName.TryGetValue(name, out var table)) return table;
            if (name != null && VehiclePurchaseByName.TryGetValue(name, out var vehicleTable)) return vehicleTable;
            if (name != null)
                foreach (var auxiliary in ScopedAuxiliaryTables)
                    if (auxiliary.Name == name) return auxiliary;
            throw new InvalidDataException("Unknown scoped checkout table.");
        }

        internal static void ValidateScopedRow(TypedStateRecord row)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            Validate(ScopedTable(row.TableName), row);
            if (row.TableName == TypedFluidStateRecord.Table) TypedFluidStateRecord.FromStateRecord(row);
            if (row.TableName == TypedActiveTuneRecord.Table) TypedActiveTuneRecord.Restore(row);
            if (row.TableName == TypedCarPaintRecord.Table) TypedCarPaintRecord.Restore(row);
        }

        internal static TypedStateRecord ReadScopedRow(SqliteNative db, TypedStateRecord key)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (!db.IsInTransaction) throw new InvalidOperationException("Scoped checkout reads require a caller-owned transaction.");
            Table table = ScopedTable(key.TableName);
            Validate(table, key);
            return ReadScopedRow(db, table, KeyValues(table, key));
        }

        internal static TypedStateRecord ReadScopedTextKey(SqliteNative db, string name, string key)
        {
            var table = ScopedTable(name);
            if (!db.IsInTransaction || table.Key.Length != 1 || table.Kinds[table.Key[0]] != 'T')
                throw new InvalidOperationException("Scoped text lookup requires a single text key and a caller-owned transaction.");
            return ReadScopedRow(db, table, new object[] { key });
        }

        internal static TypedStateRecord ReadScopedIntegerKey(SqliteNative db, string name, long key)
        {
            var table = ScopedTable(name);
            if (!db.IsInTransaction || table.Key.Length != 1 || table.Kinds[table.Key[0]] != 'I')
                throw new InvalidOperationException("Scoped integer lookup requires a single integer key and a caller-owned transaction.");
            return ReadScopedRow(db, table, new object[] { key });
        }

        internal static TypedStateRecord[] ReadScopedGroup(SqliteNative db, string name,
            params (string Column, object Value)[] scope)
        {
            var table = ScopedTable(name);
            if (!db.IsInTransaction || scope.Length == 0 || scope.Any(key => !table.Columns.Contains(key.Column)))
                throw new InvalidOperationException("Checkout groups require scoped keys and a caller-owned transaction.");
            string columns = string.Join(",", table.Columns);
            string where = string.Join(" AND ", scope.Select(key => key.Column + "=?"));
            string order = string.Join(",", table.Key.Select(key => table.Columns[key]));
            return db.QueryValues("SELECT " + columns + " FROM " + table.Name + " WHERE " + where + " ORDER BY " + order,
                    BlobByteLimit(table.Name),
                    scope.Select(key => key.Value).ToArray())
                .Select(row => MaterializeScoped(table, row)).ToArray();
        }

        static TypedStateRecord ReadScopedRow(SqliteNative db, Table table, object[] keyValues)
        {
            string sql = "SELECT " + string.Join(",", table.Columns) + " FROM " + table.Name + " WHERE " +
                string.Join(" AND ", table.Key.Select((column, i) => table.Columns[column] + "=?" + (i + 1).ToString(CultureInfo.InvariantCulture))) +
                " LIMIT 2";
            var rows = db.QueryValues(sql, BlobByteLimit(table.Name), keyValues);
            if (rows.Count > 1) throw new InvalidDataException("Scoped primary-key lookup returned multiple rows.");
            if (rows.Count == 0) return null;
            return MaterializeScoped(table, rows[0]);
        }

        static TypedStateRecord MaterializeScoped(Table table, object[] row)
        {
            if (row.Length != table.Columns.Length) throw new InvalidDataException("Unexpected scoped row shape.");
            var fields = new TypedStateField[row.Length];
            for (int i = 0; i < fields.Length; i++) fields[i] = FromSql(table, i, row[i]);
            var result = new TypedStateRecord(table.Name, MakeKey(table, fields), fields);
            Validate(table, result);
            return result;
        }

        internal static PartInstance ReadScopedPart(SqliteNative db, string id, out long? ownedOrder)
        {
            var hardware = ReadScopedTextKey(db, TypedPartRecord.HardwareTable, id);
            ownedOrder = null;
            if (hardware == null) return null;
            var members = ScopedTable("part_members");
            var group = db.QueryValues("SELECT " + string.Join(",", members.Columns) +
                " FROM part_members WHERE part_id=? ORDER BY member_order LIMIT 129", 0, id)
                .Select(row => MaterializeScoped(members, row)).ToArray();
            return TypedPartRecord.Restore(hardware, ReadScopedTextKey(db, "part_conditions", id), group, out ownedOrder);
        }

        internal static void ApplyScopedRows(SqliteNative db, IReadOnlyList<CheckoutRowDelta> deltas, string retiredEngineId = null)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (deltas == null) throw new ArgumentNullException(nameof(deltas));
            if (!db.IsInTransaction) throw new InvalidOperationException("Scoped checkout writes require a caller-owned transaction.");
            var before = new Dictionary<(string Table, string Key), TypedStateRecord>();
            var after = new Dictionary<(string Table, string Key), TypedStateRecord>();
            var physicalTables = new HashSet<string>(StringComparer.Ordinal);
            var deletions = new HashSet<(string Table, string Key)>();
            foreach (var delta in deltas)
            {
                if (delta == null || (delta.Before == null && delta.After == null)) throw new InvalidDataException("Invalid scoped checkout delta.");
                var identity = delta.Key;
                Table table = ScopedTable(identity.TableName);
                if (delta.Before != null) Validate(table, delta.Before);
                if (delta.After != null) Validate(table, delta.After);
                if (delta.Before != null && delta.After != null &&
                    (!string.Equals(delta.Before.TableName, delta.After.TableName, StringComparison.Ordinal) ||
                     !string.Equals(delta.Before.RecordKey, delta.After.RecordKey, StringComparison.Ordinal)))
                    throw new InvalidDataException("Scoped row delta changes its primary key.");
                var key = (identity.TableName, identity.RecordKey);
                if (delta.Before != null) before.Add(key, delta.Before);
                if (delta.After != null) after.Add(key, delta.After);
                bool retiringEngineRow = retiredEngineId != null && identity.RecordKey == retiredEngineId &&
                    delta.Before != null && delta.After == null;
                if (table.Name == "owners" || table.Name == "parts_commerce_epoch" || table.Name == "new_part_aliases")
                    if (!(table.Name == "owners" && retiringEngineRow && delta.Before.ReadText("kind") == "engine") &&
                        (delta.Before == null || delta.After == null || !Same(delta.Before, delta.After)))
                        throw new InvalidDataException("Invariant checkout market rows are read-only.");
                if (table.Name == TypedActiveTuneRecord.Table && (delta.Before == null || delta.After == null) && !retiringEngineRow)
                    throw new InvalidDataException("Checkout can only update an existing owner's active tune.");
                if (delta.Before != null && delta.After != null && Same(delta.Before, delta.After)) continue;
                physicalTables.Add(table.Name);
                if (delta.After == null) deletions.Add(key);
            }

            var applicableTables = TablesFor(db);
            var ordered = ScopedAuxiliaryTables.Take(1).Concat(applicableTables).Concat(ScopedAuxiliaryTables.Skip(1)).ToArray();
            var affected = ordered.Where(table => physicalTables.Contains(table.Name));
            deletions.UnionWith(FindUniqueHoldersToStage(before, after, ReadUniqueIndexes(db, affected)));
            if (deletions.Count != 0) ExpandCascadeClosure(before, deletions, ReadCascadeForeignKeys(db, applicableTables));

            // Release old keys and declared cascade children before inserting new
            // claimants. A cascade into any omitted key aborts this transaction.
            foreach (var table in ordered.Reverse())
            {
                var deletes = deletions.Where(key => key.Table == table.Name).ToArray();
                if (deletes.Length == 0) continue;
                using var delete = db.Prepare(DeleteSql(table));
                foreach (var key in deletes)
                {
                    long beforeChanges = TotalChanges(db);
                    delete.Execute(KeyValues(table, before[key]));
                    EnsureOneChange(db, beforeChanges, "delete");
                }
            }
            foreach (var table in ordered)
            {
                var changes = after.Where(row => row.Key.Table == table.Name &&
                    (deletions.Contains(row.Key) || !before.TryGetValue(row.Key, out var old) || !Same(row.Value, old))).ToArray();
                if (changes.Length == 0) continue;
                using var insert = db.Prepare(table.InsertSql);
                using var update = db.Prepare(UpdateSql(table));
                foreach (var row in changes)
                {
                    long beforeChanges = TotalChanges(db);
                    if (!before.ContainsKey(row.Key) || deletions.Contains(row.Key))
                        insert.Execute(row.Value.SqlValues());
                    else
                    {
                        var values = row.Value.SqlValues();
                        update.Execute(values.Where((_, index) => !table.Key.Contains(index))
                            .Concat(table.Key.Select(index => values[index])).ToArray());
                    }
                    EnsureOneChange(db, beforeChanges, "write");
                }
            }
        }

        static long TotalChanges(SqliteNative db) => long.Parse(db.Scalar("SELECT total_changes()"), CultureInfo.InvariantCulture);

        static void EnsureOneChange(SqliteNative db, long before, string operation)
        {
            long count = TotalChanges(db) - before;
            if (count != 1) throw new InvalidDataException("Scoped checkout " + operation + " had undeclared dependent writes; planner closure is required.");
        }

    }
}
