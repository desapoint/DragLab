using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Typed durable authority for the active timed engine rebuild and its frozen work list.</summary>
    internal static class TypedEngineRebuildRecords
    {
        internal const string JobTable = "engine_rebuild_jobs";
        internal const string TargetTable = "engine_rebuild_targets";
        internal const string Schema5MigrationName = "005-engine-rebuild.sql";
        internal const string Schema5MigrationChecksum = "BCLZYqxv4ombwJUmXhFyaqNGOEQlG8rWFa3Ul8l1qeI=";
        static readonly string[] JobColumns = { "car_id", "job_id", "engine_id", "started_utc_ticks", "ready_utc_ticks", "paid_price" };
        static readonly string[] TargetColumns = { "car_id", "target_order", "part_id", "definition_id", "replace_part" };

        internal static bool IsEngineRebuildTable(string name)
            => name == JobTable || name == TargetTable;

        internal static TypedStateRecord[] Capture(PlayerProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var catalog = profile.catalog ?? throw new InvalidDataException("Rebuild capture requires the active mechanical catalog.");
            if (profile.cars == null) throw new InvalidDataException("Rebuild capture requires the owned-car collection.");
            var rows = new List<TypedStateRecord>();
            var jobIds = new HashSet<string>(StringComparer.Ordinal);
            var engineIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var car in profile.cars)
            {
                if (car == null) throw new InvalidDataException("Rebuild capture found a null owned car.");
                var job = car.engineRebuild;
                if (IsEmptyPlaceholder(job)) continue;
                if (job == null) continue;
                ValidateJob(profile, car, job, catalog);
                if (!jobIds.Add(job.id) || !engineIds.Add(job.engineId))
                    throw new InvalidDataException("Rebuild IDs must be unique across active jobs.");
                rows.Add(JobRow(car.instanceId, job));
                for (int i = 0; i < job.targets.Count; i++) rows.Add(TargetRow(car.instanceId, i, job.targets[i]));
            }
            return rows.ToArray();
        }

        /// <summary>Restores this record family from a full selected-authority row set after placements are hydrated.</summary>
        internal static void Restore(PlayerProfile profile, IReadOnlyList<TypedStateRecord> allRows, MechanicalCatalog catalog)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (allRows == null) throw new ArgumentNullException(nameof(allRows));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (profile.cars == null) throw new InvalidDataException("Rebuild restore requires the owned-car collection.");
            if (profile.cars.Any(car => car == null || string.IsNullOrWhiteSpace(car.instanceId)))
                throw new InvalidDataException("Rebuild restore requires nonempty unique car identities.");

            var jobs = new Dictionary<string, EngineRebuildJob>(StringComparer.Ordinal);
            var targetGroups = new Dictionary<string, SortedDictionary<int, EngineRebuildTarget>>(StringComparer.Ordinal);
            foreach (var row in allRows)
            {
                if (row == null) throw new InvalidDataException("Null selected-authority record.");
                if (!IsEngineRebuildTable(row.TableName)) continue;
                if (row.TableName == JobTable)
                {
                    ValidateShape(row, JobTable, JobColumns, new[] { 'T', 'T', 'T', 'I', 'I', 'I' });
                    string carId = row.ReadText("car_id");
                    var job = new EngineRebuildJob
                    {
                        active = true,
                        id = row.ReadText("job_id"),
                        engineId = row.ReadText("engine_id"),
                        startedUtcTicks = row.ReadInt64("started_utc_ticks"),
                        readyUtcTicks = row.ReadInt64("ready_utc_ticks"),
                        paidPrice = checked((int)row.ReadInt64("paid_price")),
                        targets = new List<EngineRebuildTarget>()
                    };
                    if (!jobs.TryAdd(carId, job)) throw new InvalidDataException("Duplicate active rebuild job for a car.");
                }
                else
                {
                    ValidateShape(row, TargetTable, TargetColumns, new[] { 'T', 'I', 'T', 'T', 'I' });
                    string carId = row.ReadText("car_id");
                    long orderValue = row.ReadInt64("target_order");
                    long replaceValue = row.ReadInt64("replace_part");
                    if (orderValue < 0 || orderValue > int.MaxValue || (replaceValue != 0 && replaceValue != 1))
                        throw new InvalidDataException("Invalid rebuild target order or replacement decision.");
                    if (!targetGroups.TryGetValue(carId, out var ordered)) targetGroups.Add(carId, ordered = new SortedDictionary<int, EngineRebuildTarget>());
                    if (!ordered.TryAdd((int)orderValue, new EngineRebuildTarget
                    {
                        partId = row.ReadText("part_id"),
                        definitionId = row.ReadText("definition_id"),
                        replace = replaceValue == 1
                    })) throw new InvalidDataException("Duplicate rebuild target order.");
                }
            }

            if (targetGroups.Keys.Any(carId => !jobs.ContainsKey(carId)))
                throw new InvalidDataException("Rebuild targets exist without their active job.");
            if (profile.cars.Any(car => car != null && car.engineRebuild != null && !IsEmptyPlaceholder(car.engineRebuild)))
                throw new InvalidDataException("Legacy profile payload contains rebuild state beside typed authority.");
            var cars = profile.cars.ToDictionary(car => car.instanceId, StringComparer.Ordinal);
            var restored = new Dictionary<OwnedCar, EngineRebuildJob>();
            var globalJobIds = new HashSet<string>(StringComparer.Ordinal);
            var globalEngineIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in jobs)
            {
                if (!cars.TryGetValue(pair.Key, out var car)) throw new InvalidDataException("Rebuild job refers to a missing car.");
                if (!targetGroups.TryGetValue(pair.Key, out var ordered) || ordered.Count == 0)
                    throw new InvalidDataException("Active rebuild job has no ordered targets.");
                int expectedOrder = 0;
                foreach (var target in ordered)
                {
                    if (target.Key != expectedOrder++) throw new InvalidDataException("Rebuild target order must be dense and start at zero.");
                    pair.Value.targets.Add(target.Value);
                }
                ValidateJob(profile, car, pair.Value, catalog);
                if (!globalJobIds.Add(pair.Value.id) || !globalEngineIds.Add(pair.Value.engineId))
                    throw new InvalidDataException("Rebuild IDs must be unique across active jobs.");
                restored.Add(car, pair.Value);
            }

            // Apply only after every row and cross-reference is valid.
            foreach (var car in profile.cars) car.engineRebuild = null;
            foreach (var pair in restored) pair.Key.engineRebuild = pair.Value;
        }

        internal static TypedStateRecord JobRow(string carId, EngineRebuildJob job)
        {
            ValidateText(carId, "car ID");
            return new TypedStateRecord(JobTable, TypedStateEncoding.SingleTextKey(carId), new[]
            {
                TypedStateField.Text("car_id", carId),
                TypedStateField.Text("job_id", job.id),
                TypedStateField.Text("engine_id", job.engineId),
                TypedStateField.Int64("started_utc_ticks", job.startedUtcTicks),
                TypedStateField.Int64("ready_utc_ticks", job.readyUtcTicks),
                TypedStateField.Int64("paid_price", job.paidPrice)
            });
        }

        internal static TypedStateRecord TargetRow(string carId, int order, EngineRebuildTarget target)
        {
            if (target == null) throw new InvalidDataException("Null rebuild target.");
            var car = TypedStateField.Text("car_id", carId);
            var index = TypedStateField.Int64("target_order", order);
            return new TypedStateRecord(TargetTable, TypedStateEncoding.CompositeKey(car, index), new[]
            {
                car, index,
                TypedStateField.Text("part_id", target.partId),
                TypedStateField.Text("definition_id", target.definitionId),
                TypedStateField.Int64("replace_part", target.replace ? 1 : 0)
            });
        }

        static void ValidateJob(PlayerProfile profile, OwnedCar car, EngineRebuildJob job, MechanicalCatalog catalog)
        {
            if (car == null || job == null || !job.active) throw new InvalidDataException("Only active rebuild jobs can be stored.");
            ValidateText(car.instanceId, "car ID");
            ValidateText(job.id, "job ID");
            ValidateText(job.engineId, "engine ID");
            if (job.startedUtcTicks <= 0 || job.startedUtcTicks > DateTime.MaxValue.Ticks ||
                job.readyUtcTicks <= job.startedUtcTicks || job.readyUtcTicks > DateTime.MaxValue.Ticks || job.paidPrice < 0)
                throw new InvalidDataException("Rebuild job timing or paid price is invalid.");
            if (!string.IsNullOrEmpty(car.garageJobId)) throw new InvalidDataException("An active garage job conflicts with engine rebuild.");
            if (car.engineAssemblyId != job.engineId || profile.engines == null ||
                profile.engines.Count(engine => engine != null && engine.instanceId == job.engineId) != 1 ||
                profile.cars.Count(owner => owner != null && owner.engineAssemblyId == job.engineId) != 1)
                throw new InvalidDataException("Rebuild job does not identify the car's unique mounted engine.");
            var engine = profile.engines.Single(engine => engine != null && engine.instanceId == job.engineId);
            if (engine.parentVehicleId != car.instanceId) throw new InvalidDataException("Rebuild engine placement is not reciprocal with its car.");
            if (car.installed == null || car.installed.slots == null || job.targets == null || job.targets.Count == 0)
                throw new InvalidDataException("Rebuild job requires installed bindings and a nonempty work list.");

            var spec = catalog.Spec(car.vehicleId);
            var required = MechanicalCatalog.Slots(spec).Where(EngineRebuilds.Scope).ToArray();
            foreach (var category in required)
                if (car.installed.slots.Count(binding => binding != null && binding.slot == category.ToString()) != 1)
                    throw new InvalidDataException("Rebuild is missing a required fitted engine slot: " + category + ".");

            var expected = new List<(string PartId, string DefinitionId)>();
            var seenParts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in car.installed.slots)
            {
                if (binding == null) throw new InvalidDataException("Rebuild owner has a null fitted binding.");
                var part = profile.parts?.SingleOrDefault(item => item != null && item.instanceId == binding.partInstanceId);
                if (part == null) throw new InvalidDataException("Rebuild fitted component is missing or duplicated.");
                if (!seenParts.Add(part.instanceId)) throw new InvalidDataException("Rebuild fitted part is bound more than once.");
                var definition = catalog.Find(part.definitionId);
                if (definition == null) throw new InvalidDataException("Rebuild component definition is missing.");
                if (!EngineRebuilds.Scope(definition.category)) continue;
                if (part.ownerId != car.instanceId && part.ownerId != car.engineAssemblyId ||
                    part.slot != binding.slot || part.location != PartLocation.Assembly)
                    throw new InvalidDataException("Rebuild target placement does not match its car binding.");
                expected.Add((part.instanceId, part.definitionId));
            }
            if (job.targets.Count != expected.Count) throw new InvalidDataException("Rebuild target list is incomplete or has extra entries.");
            for (int i = 0; i < expected.Count; i++)
            {
                var actual = job.targets[i];
                if (actual == null || string.IsNullOrEmpty(actual.partId) || string.IsNullOrEmpty(actual.definitionId) ||
                    actual.partId != expected[i].PartId || actual.definitionId != expected[i].DefinitionId)
                    throw new InvalidDataException("Rebuild target order, identity or definition differs from the fitted scope.");
            }
            string semanticError = EngineRebuilds.Validate(profile, car);
            if (semanticError != null) throw new InvalidDataException(semanticError);
        }

        static bool IsEmptyPlaceholder(EngineRebuildJob job)
            => job != null && !job.active && string.IsNullOrEmpty(job.id) && string.IsNullOrEmpty(job.engineId) &&
                job.startedUtcTicks == 0 && job.readyUtcTicks == 0 && job.paidPrice == 0 && (job.targets == null || job.targets.Count == 0);

        static void ValidateText(string value, string label)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Rebuild " + label + " must be nonempty.");
            TypedStateEncoding.EncodeText(value, new System.Text.UTF8Encoding(false, true));
        }

        static void ValidateShape(TypedStateRecord row, string table, string[] columns, char[] kinds)
        {
            var fields = row.Fields();
            if (row.TableName != table || fields.Length != columns.Length)
                throw new InvalidDataException("Unexpected typed rebuild row shape.");
            for (int i = 0; i < fields.Length; i++)
            {
                char actual = fields[i].Kind == TypedStateValueKind.Text ? 'T' : fields[i].Kind == TypedStateValueKind.Int64 ? 'I' : '?';
                if (fields[i].Name != columns[i] || actual != kinds[i])
                    throw new InvalidDataException("Unexpected typed rebuild field: " + fields[i].Name + ".");
            }
            if (table == JobTable && row.RecordKey != row.ReadText("car_id") || table == TargetTable && row.RecordKey != TypedStateEncoding.CompositeKey(fields[0], fields[1]))
                throw new InvalidDataException("Typed rebuild primary key does not match its fields.");
        }
    }
}
