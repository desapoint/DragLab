using System;
using System.IO;

namespace DragLab.Infrastructure
{
    /// <summary>Strict positional reads for physical part and ownership rows.</summary>
    internal readonly struct SqlitePhysicalPartRow
    {
        readonly TypedStateField[] fields;

        internal SqlitePhysicalPartRow(TypedStateRecord row, string table, params string[] columns)
            : this(row, table, false, columns) { }

        internal SqlitePhysicalPartRow(TypedStateRecord row, string table, bool keyIncludesSlot, params string[] columns)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (!string.Equals(row.TableName, table, StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected physical part table.");
            fields = row.Fields();
            if (fields.Length != columns.Length)
                throw new InvalidDataException("Unexpected field count in " + table + ".");
            for (int i = 0; i < fields.Length; i++)
                if (!string.Equals(fields[i].Name, columns[i], StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected field order in " + table + ".");
            string id = Text(0);
            if (string.IsNullOrEmpty(id))
                throw new InvalidDataException("Missing physical part row identity.");
            string key = id;
            if (keyIncludesSlot)
            {
                if (string.IsNullOrEmpty(Text(1)))
                    throw new InvalidDataException("Missing physical part row slot.");
                key = TypedStateEncoding.CompositeKey(fields[0], fields[1]);
            }
            if (!string.Equals(key, row.RecordKey, StringComparison.Ordinal))
                throw new InvalidDataException("Physical part row key does not match its identity.");
        }

        internal string Text(int index, bool nullable = false)
        {
            var field = fields[index];
            if (field.Kind == TypedStateValueKind.Text) return field.TextValue;
            if (nullable && field.Kind == TypedStateValueKind.Null) return null;
            throw InvalidType(index, "TEXT");
        }

        internal long Long(int index)
        {
            var field = fields[index];
            if (field.Kind != TypedStateValueKind.Int64) throw InvalidType(index, "INTEGER");
            return field.Int64Value;
        }

        internal long? OptionalLong(int index)
            => IsNull(index) ? (long?)null : Long(index);

        internal bool IsNull(int index) => fields[index].Kind == TypedStateValueKind.Null;

        internal int Int(int index)
        {
            long value = Long(index);
            if (value < int.MinValue || value > int.MaxValue)
                throw new InvalidDataException("Physical part INTEGER is outside signed 32-bit range: " + fields[index].Name);
            return (int)value;
        }

        internal bool Flag(int index)
        {
            long tag = Long(index);
            if (tag != 0 && tag != 1)
                throw new InvalidDataException("Invalid physical part flag: " + fields[index].Name);
            return tag == 1;
        }

        internal float Float(int index) => BitConverter.Int32BitsToSingle(Int(index));
        internal double Double(int index) => BitConverter.Int64BitsToDouble(Long(index));

        InvalidDataException InvalidType(int index, string type)
            => new InvalidDataException("Expected " + type + " in physical part field " + fields[index].Name + ".");

        internal static TypedStateField TextField(string name, string value)
            => value == null ? TypedStateField.Null(name) : TypedStateField.Text(name, value);

        internal static TypedStateField OptionalInteger(string name, long? value)
            => value.HasValue ? TypedStateField.Int64(name, value.Value) : TypedStateField.Null(name);

        internal static TypedStateField BoolField(string name, bool value)
            => TypedStateField.Int64(name, value ? 1 : 0);

        internal static TypedStateField FloatField(string name, float value)
            => TypedStateField.Int64(name, BitConverter.SingleToInt32Bits(value));

        internal static TypedStateField DoubleField(string name, double value)
            => TypedStateField.Int64(name, BitConverter.DoubleToInt64Bits(value));
    }
}
