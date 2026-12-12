using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Captures and restores the exact per-car paint authority in schema 6.</summary>
    internal static class TypedCarPaintProjection
    {
        internal static TypedStateRecord[] Capture(PlayerProfile source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.cars == null) throw Invalid("Missing car ownership list.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<TypedStateRecord>(source.cars.Count);
            foreach (OwnedCar car in source.cars)
            {
                if (car == null || string.IsNullOrEmpty(car.instanceId) || !ids.Add(car.instanceId))
                    throw Invalid("Car paint capture found a missing or duplicate car owner.");
                rows.Add(TypedCarPaintRecord.Capture(car.instanceId, car.paintHex));
            }
            return rows.ToArray();
        }

        internal static void VerifyOwners(SqliteNative db, IReadOnlyList<TypedStateRecord> rows)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (!db.IsInTransaction) throw new InvalidOperationException("Car paint ownership checks require a caller-owned transaction.");

            var paintOwners = new HashSet<string>(StringComparer.Ordinal);
            foreach (TypedStateRecord row in rows)
            {
                if (row == null || row.TableName != TypedCarPaintRecord.Table) continue;
                TypedCarPaintRecord.Restore(row);
                if (!paintOwners.Add(row.RecordKey)) throw Invalid("Duplicate typed car paint owner.");
            }

            var expected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string[] owner in db.Query("SELECT id,kind FROM owners ORDER BY id"))
            {
                if (owner.Length != 2 || string.IsNullOrEmpty(owner[0]) || (owner[1] != "car" && owner[1] != "engine"))
                    throw Invalid("Invalid owner kind while checking typed car paint.");
                if (owner[1] == "car") expected.Add(owner[0]);
                else if (paintOwners.Contains(owner[0])) throw Invalid("Engine owner has a typed car paint row.");
            }
            if (!expected.SetEquals(paintOwners))
                throw Invalid("Typed car paint rows do not exactly match owned car IDs.");
        }

        internal static void Restore(PlayerProfile target, IReadOnlyList<TypedStateRecord> rows)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (target.cars == null || target.engines == null) throw Invalid("Missing decoded owner lists for car paint.");

            var cars = new Dictionary<string, OwnedCar>(StringComparer.Ordinal);
            foreach (OwnedCar car in target.cars)
                if (car == null || string.IsNullOrEmpty(car.instanceId) || !cars.TryAdd(car.instanceId, car))
                    throw Invalid("Decoded profile has a missing or duplicate car owner.");
            var engines = new HashSet<string>(StringComparer.Ordinal);
            foreach (EngineAssemblyInstance engine in target.engines)
                if (engine == null || string.IsNullOrEmpty(engine.instanceId) || !engines.Add(engine.instanceId))
                    throw Invalid("Decoded profile has a missing or duplicate engine owner.");

            var paint = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (TypedStateRecord row in rows)
            {
                if (row == null || row.TableName != TypedCarPaintRecord.Table) continue;
                string value = TypedCarPaintRecord.Restore(row);
                if (engines.Contains(row.RecordKey) || !paint.TryAdd(row.RecordKey, value))
                    throw Invalid("Typed paint row has a wrong-kind or duplicate owner.");
            }
            if (paint.Count != cars.Count || cars.Keys.Any(id => !paint.ContainsKey(id)) || paint.Keys.Any(id => !cars.ContainsKey(id)))
                throw Invalid("Typed car paint rows do not exactly match decoded car IDs.");
            foreach (var pair in paint) cars[pair.Key].paintHex = pair.Value;
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
