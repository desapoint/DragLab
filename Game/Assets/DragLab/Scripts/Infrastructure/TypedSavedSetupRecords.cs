using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Typed durable value rows for saved setup blueprints and ordered fitments.</summary>
    internal static class TypedSavedSetupRecords
    {
        internal const string BlueprintTable = "saved_setup_blueprints";
        internal const string PartTable = "saved_setup_parts";
        internal const string FitmentTable = "saved_setup_fitments";

        sealed class PartRows
        {
            internal string SetupId;
            internal int Ordinal;
            internal SetupPart Part;
            internal int? WheelCount, TireCount;
        }

        sealed class FitmentRow
        {
            internal string SetupId, DefinitionId;
            internal int PartOrdinal, Kind, Corner;
        }

        sealed class SetupRows
        {
            internal long Ordinal;
            internal SavedVehicleSetup Setup;
            internal readonly Dictionary<int, PartRows> Parts = new Dictionary<int, PartRows>();
        }

        internal static TypedStateRecord[] Capture(SavedVehicleSetup setup, int ordinal)
        {
            ValidateCapture(setup, ordinal);
            var rows = new List<TypedStateRecord>();
            rows.Add(new TypedStateRecord(BlueprintTable, setup.id, new[]
            {
                TypedStateField.Text("setup_id", setup.id),
                TypedStateField.Int64("setup_ordinal", ordinal),
                TypedStateField.Text("name", setup.name),
                TypedStateField.Text("vehicle_definition_id", setup.vehicleDefinitionId),
                TypedStateField.Int64("scope", (int)setup.scope),
                TypedStateField.Int64("tune_value_version", TypedActiveTuneRecord.ValueVersion),
                TypedStateField.Blob("tune_value_blob", TypedActiveTuneRecord.CaptureValue(setup.tune))
            }));

            for (int partOrdinal = 0; partOrdinal < setup.parts.Count; partOrdinal++)
            {
                var part = setup.parts[partOrdinal];
                int? wheelCount = part.wheelDefinitions == null ? (int?)null : part.wheelDefinitions.Length;
                int? tireCount = part.tireDefinitions == null ? (int?)null : part.tireDefinitions.Length;
                rows.Add(new TypedStateRecord(PartTable, PartKey(setup.id, partOrdinal), new[]
                {
                    TypedStateField.Text("setup_id", setup.id),
                    TypedStateField.Int64("part_ordinal", partOrdinal),
                    TypedStateField.Text("slot", part.slot),
                    TypedStateField.Text("definition_id", part.definitionId),
                    wheelCount.HasValue ? TypedStateField.Int64("wheel_count", wheelCount.Value) : TypedStateField.Null("wheel_count"),
                    tireCount.HasValue ? TypedStateField.Int64("tire_count", tireCount.Value) : TypedStateField.Null("tire_count")
                }));
                CaptureFitments(rows, setup.id, partOrdinal, 0, part.wheelDefinitions);
                CaptureFitments(rows, setup.id, partOrdinal, 1, part.tireDefinitions);
            }
            return rows.ToArray();
        }

        /// <summary>Restore a complete setup library using its contiguous stored ordinals.</summary>
        internal static SavedVehicleSetup[] Restore(IEnumerable<TypedStateRecord> rows, MechanicalCatalog catalog)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            var setups = new Dictionary<string, SetupRows>(StringComparer.Ordinal);
            var setupOrdinals = new HashSet<long>();
            var partRows = new Dictionary<string, PartRows>(StringComparer.Ordinal);
            var fitmentKeys = new HashSet<string>(StringComparer.Ordinal);
            var fitmentRows = new List<FitmentRow>();

            foreach (var row in rows)
            {
                if (row == null) throw Invalid("Saved setup family contains a null row.");
                if (!IsSavedSetupTable(row.TableName)) continue;
                switch (row.TableName)
                {
                    case BlueprintTable:
                    {
                        var fields = RequireFields(row,
                            ("setup_id", TypedStateValueKind.Text),
                            ("setup_ordinal", TypedStateValueKind.Int64),
                            ("name", TypedStateValueKind.Text),
                            ("vehicle_definition_id", TypedStateValueKind.Text),
                            ("scope", TypedStateValueKind.Int64),
                            ("tune_value_version", TypedStateValueKind.Int64),
                            ("tune_value_blob", TypedStateValueKind.Blob));
                        string id = row.ReadText("setup_id");
                        long ordinal = row.ReadInt64("setup_ordinal");
                        if (string.IsNullOrEmpty(id) || row.RecordKey != id) throw Invalid("Saved setup ID does not match its row key.");
                        if (ordinal < 0 || ordinal > int.MaxValue || !setupOrdinals.Add(ordinal)) throw Invalid("Saved setup ordinal is invalid or duplicated.");
                        int scopeValue = ToInt32(row.ReadInt64("scope"), "Saved setup scope is outside the supported range.");
                        if (!Enum.IsDefined(typeof(SetupScope), scopeValue)) throw Invalid("Saved setup scope is invalid.");
                        int tuneVersion = ToInt32(row.ReadInt64("tune_value_version"), "Saved setup tune version is outside the supported range.");
                        Tune tune = TypedActiveTuneRecord.RestoreValue(tuneVersion, fields[6]);
                        var setup = new SavedVehicleSetup
                        {
                            id = id,
                            name = row.ReadText("name"),
                            vehicleDefinitionId = row.ReadText("vehicle_definition_id"),
                            scope = (SetupScope)scopeValue,
                            tune = tune,
                            parts = new List<SetupPart>()
                        };
                        if (!setups.TryAdd(id, new SetupRows { Ordinal = ordinal, Setup = setup }))
                            throw Invalid("Duplicate saved setup ID.");
                        break;
                    }
                    case PartTable:
                    {
                        var fields = RequireFields(row,
                            ("setup_id", TypedStateValueKind.Text),
                            ("part_ordinal", TypedStateValueKind.Int64),
                            ("slot", TypedStateValueKind.Text),
                            ("definition_id", TypedStateValueKind.Text),
                            ("wheel_count", null),
                            ("tire_count", null));
                        string setupId = row.ReadText("setup_id");
                        int ordinal = ToOrdinal(row.ReadInt64("part_ordinal"), "Saved setup part ordinal is invalid.");
                        if (row.RecordKey != PartKey(setupId, ordinal)) throw Invalid("Saved setup part key does not match its columns.");
                        int? wheelCount = ReadCount(fields[4], "wheel_count");
                        int? tireCount = ReadCount(fields[5], "tire_count");
                        var part = new PartRows
                        {
                            SetupId = setupId,
                            Ordinal = ordinal,
                            WheelCount = wheelCount,
                            TireCount = tireCount,
                            Part = new SetupPart
                            {
                                slot = row.ReadText("slot"),
                                definitionId = row.ReadText("definition_id"),
                                wheelDefinitions = NewDefinitions(wheelCount),
                                tireDefinitions = NewDefinitions(tireCount)
                            }
                        };
                        if (!partRows.TryAdd(row.RecordKey, part)) throw Invalid("Duplicate saved setup part.");
                        break;
                    }
                    case FitmentTable:
                    {
                        RequireFields(row,
                            ("setup_id", TypedStateValueKind.Text),
                            ("part_ordinal", TypedStateValueKind.Int64),
                            ("kind", TypedStateValueKind.Int64),
                            ("corner", TypedStateValueKind.Int64),
                            ("definition_id", TypedStateValueKind.Text));
                        string setupId = row.ReadText("setup_id");
                        int partOrdinal = ToOrdinal(row.ReadInt64("part_ordinal"), "Saved setup fitment part ordinal is invalid.");
                        int kind = ToInt32(row.ReadInt64("kind"), "Saved setup fitment kind is invalid.");
                        int corner = ToInt32(row.ReadInt64("corner"), "Saved setup fitment corner is invalid.");
                        if ((kind != 0 && kind != 1) || corner < 0 || corner > 3) throw Invalid("Saved setup fitment kind or corner is invalid.");
                        if (row.RecordKey != FitmentKey(setupId, partOrdinal, kind, corner)) throw Invalid("Saved setup fitment key does not match its columns.");
                        if (!fitmentKeys.Add(row.RecordKey)) throw Invalid("Duplicate saved setup fitment.");
                        fitmentRows.Add(new FitmentRow
                        {
                            SetupId = setupId,
                            PartOrdinal = partOrdinal,
                            Kind = kind,
                            Corner = corner,
                            DefinitionId = row.ReadText("definition_id")
                        });
                        break;
                    }
                }
            }

            foreach (var pair in partRows)
            {
                var part = pair.Value;
                if (!setups.TryGetValue(part.SetupId, out var setup)) throw Invalid("Orphan saved setup part.");
                AddOrdinal(setup.Parts, part.Ordinal, part);
            }
            foreach (var fitment in fitmentRows)
            {
                string partKey = PartKey(fitment.SetupId, fitment.PartOrdinal);
                if (!partRows.TryGetValue(partKey, out var part)) throw Invalid("Orphan saved setup fitment.");
                int? count = fitment.Kind == 0 ? part.WheelCount : part.TireCount;
                if (count != 4) throw Invalid("Saved setup fitment conflicts with its optional corner count.");
                string[] definitions = fitment.Kind == 0 ? part.Part.wheelDefinitions : part.Part.tireDefinitions;
                if (definitions[fitment.Corner] != null) throw Invalid("Duplicate saved setup fitment corner.");
                definitions[fitment.Corner] = fitment.DefinitionId;
            }

            var orderedSetups = setups.Values.OrderBy(value => value.Ordinal).ToArray();
            for (int i = 0; i < orderedSetups.Length; i++)
            {
                var entry = orderedSetups[i];
                if (entry.Ordinal != i) throw Invalid("Saved setup ordinals have a gap.");
                var orderedParts = entry.Parts.OrderBy(value => value.Key).ToArray();
                for (int partIndex = 0; partIndex < orderedParts.Length; partIndex++)
                {
                    var part = orderedParts[partIndex];
                    if (part.Key != partIndex) throw Invalid("Saved setup part ordinals have a gap.");
                    ValidateFitmentCount(part.Value.WheelCount, part.Value.Part.wheelDefinitions);
                    ValidateFitmentCount(part.Value.TireCount, part.Value.Part.tireDefinitions);
                    entry.Setup.parts.Add(part.Value.Part);
                }
                string validation;
                try { validation = SavedSetups.Validate(entry.Setup, catalog); }
                catch (KeyNotFoundException error) { throw new InvalidDataException("Saved setup refers to an unknown vehicle or catalog definition.", error); }
                if (validation != null) throw Invalid("Invalid saved setup: " + validation);
            }
            return orderedSetups.Select(value => value.Setup).ToArray();
        }

        static void ValidateCapture(SavedVehicleSetup setup, int ordinal)
        {
            if (setup == null) throw new ArgumentNullException(nameof(setup));
            if (ordinal < 0) throw new ArgumentOutOfRangeException(nameof(ordinal));
            if (string.IsNullOrWhiteSpace(setup.id)) throw new ArgumentException("Saved setup ID must be nonempty.", nameof(setup));
            if (string.IsNullOrEmpty(setup.vehicleDefinitionId)) throw new ArgumentException("Saved setup vehicle definition must be nonempty.", nameof(setup));
            if (!Enum.IsDefined(typeof(SetupScope), setup.scope)) throw new InvalidDataException("Saved setup scope is invalid.");
            if (string.IsNullOrWhiteSpace(setup.name) || setup.name.Length > SavedSetups.NameLimit) throw new InvalidDataException("Saved setup name is invalid.");
            if (setup.tune == null) throw new InvalidDataException("Saved setup tune is missing.");
            foreach (var field in typeof(Tune).GetFields())
                if (field.FieldType == typeof(float) && !MechanicsSchema.Finite((float)field.GetValue(setup.tune)))
                    throw new InvalidDataException("Saved setup contains a nonfinite tuning value.");
            if (setup.tune.awdConfigured && (setup.tune.awd == null || setup.tune.awd.Validate() != null))
                throw new InvalidDataException("Saved setup has invalid configured AWD tuning.");
            if (setup.parts == null) throw new InvalidDataException("Saved setup parts are missing.");
            var slots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in setup.parts)
            {
                ValidateCapturePart(part);
                if (!Enum.TryParse(part.slot, out PartCategory category) || !SavedSetups.InScope(setup.scope, category) || !slots.Add(part.slot))
                    throw new InvalidDataException("Saved setup has an invalid or duplicate slot.");
                if (part.wheelDefinitions != null && part.wheelDefinitions.Length > 0 && category != PartCategory.Wheels)
                    throw new InvalidDataException("Wheel corner definitions require a Wheels slot.");
                if (part.tireDefinitions != null && part.tireDefinitions.Length > 0 && category != PartCategory.Tires)
                    throw new InvalidDataException("Tire corner definitions require a Tires slot.");
            }
        }

        static void ValidateCapturePart(SetupPart part)
        {
            if (part == null || string.IsNullOrEmpty(part.slot) || string.IsNullOrEmpty(part.definitionId))
                throw new InvalidDataException("Saved setup part is missing its slot or definition.");
            ValidateFitmentCount(part.wheelDefinitions == null ? (int?)null : part.wheelDefinitions.Length, part.wheelDefinitions);
            ValidateFitmentCount(part.tireDefinitions == null ? (int?)null : part.tireDefinitions.Length, part.tireDefinitions);
        }

        static void CaptureFitments(List<TypedStateRecord> rows, string setupId, int partOrdinal, int kind, string[] definitions)
        {
            if (definitions == null || definitions.Length == 0) return;
            for (int corner = 0; corner < 4; corner++)
                rows.Add(new TypedStateRecord(FitmentTable, FitmentKey(setupId, partOrdinal, kind, corner), new[]
                {
                    TypedStateField.Text("setup_id", setupId),
                    TypedStateField.Int64("part_ordinal", partOrdinal),
                    TypedStateField.Int64("kind", kind),
                    TypedStateField.Int64("corner", corner),
                    TypedStateField.Text("definition_id", definitions[corner])
                }));
        }

        static TypedStateField[] RequireFields(TypedStateRecord row, params (string Name, TypedStateValueKind? Kind)[] expected)
        {
            var fields = row.Fields();
            if (fields.Length != expected.Length) throw Invalid("Saved setup row has an unexpected field count.");
            for (int i = 0; i < expected.Length; i++)
            {
                if (fields[i].Name != expected[i].Name || expected[i].Kind.HasValue && fields[i].Kind != expected[i].Kind.Value)
                    throw Invalid("Saved setup row has an unexpected field shape.");
            }
            return fields;
        }

        static int? ReadCount(TypedStateField field, string name)
        {
            if (field.Kind == TypedStateValueKind.Null) return null;
            if (field.Kind != TypedStateValueKind.Int64) throw Invalid("Saved setup " + name + " is not nullable integer.");
            long value = field.Int64Value;
            if (value != 0 && value != 4) throw Invalid("Saved setup " + name + " must be null, zero or four.");
            return (int)value;
        }

        static string[] NewDefinitions(int? count)
            => !count.HasValue ? null : count.Value == 0 ? Array.Empty<string>() : new string[4];

        static void ValidateFitmentCount(int? count, string[] definitions)
        {
            if (!count.HasValue)
            {
                if (definitions != null) throw Invalid("Null fitment count did not restore a null corner collection.");
                return;
            }
            if (count.Value != 0 && count.Value != 4) throw Invalid("Saved setup corner count must be null, zero or four.");
            if (definitions == null || definitions.Length != count.Value) throw Invalid("Saved setup corner collection does not match its count.");
            if (count.Value == 4 && definitions.Any(string.IsNullOrEmpty)) throw Invalid("Saved setup has a missing corner fitment.");
        }

        static void AddOrdinal(Dictionary<int, PartRows> rows, int ordinal, PartRows part)
        {
            if (!rows.TryAdd(ordinal, part)) throw Invalid("Duplicate saved setup part ordinal.");
        }

        static int ToOrdinal(long value, string message)
        {
            if (value < 0 || value > int.MaxValue) throw Invalid(message);
            return (int)value;
        }

        static int ToInt32(long value, string message)
        {
            if (value < int.MinValue || value > int.MaxValue) throw Invalid(message);
            return (int)value;
        }

        static string PartKey(string setupId, int ordinal)
            => TypedStateEncoding.CompositeKey(TypedStateField.Text("setup_id", setupId), TypedStateField.Int64("part_ordinal", ordinal));

        static string FitmentKey(string setupId, int partOrdinal, int kind, int corner)
            => TypedStateEncoding.CompositeKey(TypedStateField.Text("setup_id", setupId),
                TypedStateField.Int64("part_ordinal", partOrdinal), TypedStateField.Int64("kind", kind), TypedStateField.Int64("corner", corner));

        internal static bool IsSavedSetupTable(string tableName)
            => tableName == BlueprintTable || tableName == PartTable || tableName == FitmentTable;

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
