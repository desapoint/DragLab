using System;
using System.IO;

namespace DragLab.Infrastructure
{
    /// <summary>Typed durable row codec for the exact paint string owned by one car.</summary>
    internal static class TypedCarPaintRecord
    {
        internal const string Table = "owner_car_paints";
        internal const string Schema6MigrationName = "006-car-paint.sql";
        internal const string Schema6MigrationChecksum = "8QbQt+jHTWsHs82Wxs9nITR1cYeJNSN+5/YJvYcWHds=";

        internal static TypedStateRecord Capture(string carId, string paintHex)
        {
            if (carId == null) throw new ArgumentNullException(nameof(carId));
            if (carId.Length == 0) throw new ArgumentException("Car ID must be nonempty.", nameof(carId));
            return new TypedStateRecord(Table, carId, new[]
            {
                TypedStateField.Text("car_id", carId),
                paintHex == null ? TypedStateField.Null("paint_hex") : TypedStateField.Text("paint_hex", paintHex)
            });
        }

        internal static string Restore(TypedStateRecord row)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (row.TableName != Table)
                throw new InvalidDataException("Unexpected car paint table.");
            TypedStateField[] fields = row.Fields();
            if (fields.Length != 2 || fields[0].Name != "car_id" || fields[0].Kind != TypedStateValueKind.Text ||
                fields[1].Name != "paint_hex" || (fields[1].Kind != TypedStateValueKind.Null && fields[1].Kind != TypedStateValueKind.Text))
                throw new InvalidDataException("Car paint row has an unexpected field shape.");
            string carId = fields[0].TextValue;
            if (string.IsNullOrEmpty(carId) || carId != row.RecordKey)
                throw new InvalidDataException("Car paint owner key is missing or differs from its row key.");
            return fields[1].TextValue;
        }
    }
}
