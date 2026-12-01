#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Editor-only contract checks for the dormant active-tune codec.</summary>
    public static class TypedActiveTuneChecks
    {
        const string GoldenWithoutAwd = "b2aba68d360ff25299b52b56291a157abc0d77dc841bec2d9e6f1e7ca48c0ada";
        const string GoldenWithAwd = "1c966c82830defe96d686b4a65b475fe31b6031c076b01f7a6eab75cfc0bd2da";
        const string GoldenNullOwnerRow = "fc28ffb88e46644d3b3b21e040a901de5ac52b1fd04eb7c23bd37643c086e054";
        const string GoldenAwdOwnerRow = "f8da5d8324e781df37a7c3879c28fe639f6370660afe13aec205ff1995a119ed";

        static void Check(bool condition, string message, ref int count)
        {
            if (!condition) throw new InvalidOperationException("S07 active tune check failed: " + message);
            count++;
        }

        static Tune GoldenTune(bool awd)
        {
            var tune = new Tune();
            SetGoldenFields(tune);
            if (awd)
            {
                tune.awd = new AwdSpec();
                SetGoldenFields(tune.awd);
            }
            return tune;
        }

        static FieldInfo[] Scalars(Type type) => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(field => field.FieldType != typeof(AwdSpec))
            .OrderBy(field => field.MetadataToken)
            .ToArray();

        static void SetGoldenFields(object target)
        {
            var fields = Scalars(target.GetType());
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                int ordinal = i + 1;
                if (field.FieldType == typeof(float))
                {
                    int bits = ordinal == 1 ? unchecked((int)0x80000000) : ordinal == 2 ? 1 : ordinal == 3 ? unchecked((int)0x7fc12345) : 0x3f000000 + ordinal;
                    field.SetValue(target, BitConverter.Int32BitsToSingle(bits));
                }
                else if (field.FieldType == typeof(bool)) field.SetValue(target, ordinal % 2 != 0);
                else if (field.FieldType.IsEnum) field.SetValue(target, Enum.ToObject(field.FieldType, 0x1100 + ordinal));
                else if (field.FieldType == typeof(int)) field.SetValue(target, -1000 - ordinal);
                else throw new InvalidOperationException("Unexpected tune field type " + field.FieldType.FullName + ".");
            }
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S07 active tune checks require an Editor batch outside Play Mode.");
            string[] args = Environment.GetCommandLineArgs();
            int arg = Array.IndexOf(args, "--draglab-s07-tune-run");
            string run = arg >= 0 && arg + 1 < args.Length ? args[arg + 1] : "";
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length == "diagnostic-".Length || run != Path.GetFileName(run)
                || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a diagnostic run name with --draglab-s07-tune-run.");
            string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07TUNE", run));
            Directory.CreateDirectory(directory);
            var report = new StringBuilder();
            int count = 0;
            try
            {
                report.AppendLine("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version);
                Check(TypedActiveTuneRecord.Table == "owner_active_tunes" && TypedActiveTuneRecord.ValueVersion == 1, "v1 table contract", ref count);
                Check(TypedActiveTuneRecord.BasePayloadBytes == 261 && TypedActiveTuneRecord.MaximumPayloadBytes == 319, "pinned payload bounds", ref count);
                foreach (bool hasAwd in new[] { false, true })
                {
                    var typed = TypedActiveTuneRecord.Capture("owner", GoldenTune(hasAwd));
                    Check(typed.ReadText("owner_id") == "owner" && typed.ReadInt64("value_version") == 1, "owner and version row fields", ref count);
                    byte[] payload = (byte[])typed.SqlValues()[2];
                    string expected = hasAwd ? GoldenWithAwd : GoldenWithoutAwd;
                    using (var sha = SHA256.Create())
                        Check(TypedStateEncoding.ToLowerHex(sha.ComputeHash(payload)) == expected, "independent canonical golden payload " + (hasAwd ? "AWD" : "null AWD"), ref count);
                    var restored = TypedActiveTuneRecord.Restore(typed);
                    Check(EqualTune(GoldenTune(hasAwd), restored), "round-trip preserves every tune value", ref count);
                }
                Check(TypedActiveTuneRecord.Capture("car:tune\0\u00e9", GoldenTune(false)).HashHex() == GoldenNullOwnerRow,
                    "pinned canonical row hash includes embedded-NUL UTF-8 owner", ref count);
                Check(TypedActiveTuneRecord.Capture("engine:tune\0\u00e9", GoldenTune(true)).HashHex() == GoldenAwdOwnerRow,
                    "pinned canonical AWD row hash includes embedded-NUL UTF-8 owner", ref count);
                CheckFieldSensitivity(ref count);
                report.AppendLine("PASS complete scalar and AWD field sensitivity on owned records");
                CheckMalformed(ref count);
                CheckOwnership(ref count);
                report.AppendLine("PASS malformed input guards and independent AWD presence and ownership");
                CheckNative(ref count);
                report.AppendLine("PASS exact 001–003 and isolated 004 DDL, native typed row lookup and bound");
                CheckThrows(() => TypedActiveTuneRecord.Capture("", new Tune()), typeof(ArgumentException), ref count);
                CheckThrows(() => TypedActiveTuneRecord.Capture(null, new Tune()), typeof(ArgumentNullException), ref count);
                CheckThrows(() => TypedActiveTuneRecord.Capture("owner", null), typeof(ArgumentNullException), ref count);
                report.AppendLine("S07 active tune RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S07 active tune RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                report.AppendLine("S07 active tune RESULT FAIL count=" + count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(Path.Combine(directory, "active-tune-checks.txt"), report.ToString(), new UTF8Encoding(false)); }
        }

        static TypedStateRecord Replace(TypedStateRecord source, string name, TypedStateField replacement)
        {
            return new TypedStateRecord(source.TableName, source.RecordKey,
                source.Fields().Select(field => field.Name == name ? replacement : field));
        }

        static void CheckFieldSensitivity(ref int count)
        {
            var tuneFields = Scalars(typeof(Tune));
            var awdFields = Scalars(typeof(AwdSpec));
            Check(tuneFields.Length == 74 && awdFields.Length == 16, "version 1 covers the pinned 74 scalar and 16 AWD fields", ref count);

            var original = GoldenTune(true);
            string originalHash = TypedActiveTuneRecord.Capture("sensitivity", original).HashHex();
            foreach (var field in tuneFields.Concat(awdFields))
            {
                var changed = original.Copy();
                object target = field.DeclaringType == typeof(Tune) ? (object)changed : changed.awd;
                if (field.FieldType == typeof(bool)) field.SetValue(target, !(bool)field.GetValue(target));
                else if (field.FieldType == typeof(float)) field.SetValue(target, float.NegativeInfinity);
                else if (field.FieldType == typeof(int)) field.SetValue(target, int.MinValue);
                else field.SetValue(target, Enum.ToObject(field.FieldType, int.MaxValue));
                var record = TypedActiveTuneRecord.Capture("sensitivity", changed);
                Check(record.HashHex() != originalHash && EqualTune(changed, TypedActiveTuneRecord.Restore(record)),
                    "single field perturbation survives capture and hydrate for " + field.Name, ref count);
            }
        }

        static void CheckMalformed(ref int count)
        {
            var basic = TypedActiveTuneRecord.Capture("malformed", GoldenTune(false));
            byte[] source = basic.ReadBlob("value_blob");
            CheckThrows(() => TypedActiveTuneRecord.Restore(null), typeof(ArgumentNullException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(new TypedStateRecord("other", basic.RecordKey, basic.Fields())), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "owner_id", TypedStateField.Int64("owner_id", 1))), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "value_version", TypedStateField.Int64("value_version", 2))), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "value_version", TypedStateField.Text("value_version", "1"))), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "value_blob", TypedStateField.Null("value_blob"))), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(new TypedStateRecord(basic.TableName, basic.RecordKey,
                basic.Fields().Take(2))), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(new TypedStateRecord(basic.TableName, basic.RecordKey,
                basic.Fields().Reverse())), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(new TypedStateRecord(basic.TableName, "",
                Replace(basic, "owner_id", TypedStateField.Text("owner_id", "")).Fields())), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "owner_id", TypedStateField.Text("owner_id", "wrong"))), typeof(InvalidDataException), ref count);
            byte[] undersized = source.Take(source.Length - 1).ToArray();
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "value_blob", TypedStateField.Blob("value_blob", undersized))), typeof(InvalidDataException), ref count);
            byte[] oversized = new byte[TypedActiveTuneRecord.MaximumPayloadBytes + 1];
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "value_blob", TypedStateField.Blob("value_blob", oversized))), typeof(InvalidDataException), ref count);
            byte[] invalidSize = new byte[TypedActiveTuneRecord.BasePayloadBytes + 1];
            CheckThrows(() => TypedActiveTuneRecord.Restore(Replace(basic, "value_blob", TypedStateField.Blob("value_blob", invalidSize))), typeof(InvalidDataException), ref count);
            foreach (int offset in new[] { 148, 157, 174, 175, 176, 177, 178, 179, 180, 181, 182, 183, 260 })
            {
                byte[] invalid = (byte[])source.Clone(); invalid[offset] = 2;
                var row = Replace(basic, "value_blob", TypedStateField.Blob("value_blob", invalid));
                CheckThrows(() => TypedActiveTuneRecord.Restore(row), typeof(InvalidDataException), ref count);
            }
            var withAwd = TypedActiveTuneRecord.Capture("malformed-awd", GoldenTune(true));
            byte[] awdBytes = withAwd.ReadBlob("value_blob");
            foreach (int offset in new[] { 289, 290 })
            {
                byte[] invalid = (byte[])awdBytes.Clone(); invalid[offset] = 2;
                var row = Replace(withAwd, "value_blob", TypedStateField.Blob("value_blob", invalid));
                CheckThrows(() => TypedActiveTuneRecord.Restore(row), typeof(InvalidDataException), ref count);
            }
            source[260] = 1;
            awdBytes[260] = 0;
            var shortWithTag = Replace(basic, "value_blob", TypedStateField.Blob("value_blob", source));
            var longWithoutTag = Replace(withAwd, "value_blob", TypedStateField.Blob("value_blob", awdBytes));
            CheckThrows(() => TypedActiveTuneRecord.Restore(shortWithTag), typeof(InvalidDataException), ref count);
            CheckThrows(() => TypedActiveTuneRecord.Restore(longWithoutTag), typeof(InvalidDataException), ref count);
        }

        static void CheckOwnership(ref int count)
        {
            var source = GoldenTune(true);
            var captured = TypedActiveTuneRecord.Capture("aliased", source);
            source.awd.mode = AwdMode.OnDemand;
            source.camTimingDegrees = 888;
            ((byte[])captured.SqlValues()[2])[0] = 255;
            var first = TypedActiveTuneRecord.Restore(captured);
            var second = TypedActiveTuneRecord.Restore(captured);
            first.awd.mode = AwdMode.OpenCenter;
            first.camTimingDegrees = 1;
            Check(EqualTune(second, GoldenTune(true)) && EqualTune(TypedActiveTuneRecord.Restore(captured), GoldenTune(true)),
                "original objects, native values and restored objects are detached from the captured payload", ref count);

            foreach (bool hasAwd in new[] { false, true })
                foreach (bool configured in new[] { false, true })
                {
                    var tune = GoldenTune(hasAwd);
                    tune.awdConfigured = configured;
                    Check(EqualTune(tune, TypedActiveTuneRecord.Restore(TypedActiveTuneRecord.Capture("awd-presence", tune))),
                        "AWD object presence remains independent of configured flag", ref count);
                }
        }

        static void CheckNative(ref int count)
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string migrationDir = Path.Combine(Application.dataPath, "DragLab/Resources/Persistence/Migrations");
            using (var db = new SqliteNative(":memory:"))
            {
                var utf8 = new UTF8Encoding(false, true);
                foreach (string script in new[] { "001-records.sql.txt", "002-ownership.sql.txt", "003-typed-economy-fluids-integrity.sql.txt" })
                    db.Exec(File.ReadAllText(Path.Combine(migrationDir, script), utf8));
                db.Exec(File.ReadAllText(Path.Combine(root, "tools/fixtures/save-refactor-s07/004-checkout-authority.sql"), utf8));
                var expected = new[]
                {
                    TypedActiveTuneRecord.Capture("car:tune\0\u00e9", GoldenTune(false)),
                    TypedActiveTuneRecord.Capture("engine:tune\0\u00e9", GoldenTune(true))
                };
                using (var insertOwner = db.Prepare("INSERT INTO owners(id,kind,definition_id) VALUES(?,?,?)"))
                {
                    insertOwner.Execute(expected[0].RecordKey, "car", "example");
                    insertOwner.Execute(expected[1].RecordKey, "engine", "example");
                }
                using (var insert = db.Prepare("INSERT INTO owner_active_tunes(owner_id,value_version,value_blob) VALUES(?,?,?)"))
                    foreach (var row in expected) insert.Execute(row.SqlValues());
                var rows = db.QueryValues("SELECT owner_id,value_version,value_blob FROM owner_active_tunes ORDER BY owner_id", TypedActiveTuneRecord.MaximumPayloadBytes);
                Check(rows.Count == 2, "migrations 001-004 create the active tune table for two owners", ref count);
                for (int i = 0; i < expected.Length; i++)
                {
                    Check(rows[i][0] is string && (string)rows[i][0] == expected[i].ReadText("owner_id")
                        && rows[i][1] is long && (long)rows[i][1] == 1 && rows[i][2] is byte[],
                        "native query retains exact active tune SQL types for owner " + i.ToString(CultureInfo.InvariantCulture), ref count);
                    var reconstructed = new TypedStateRecord(TypedActiveTuneRecord.Table, (string)rows[i][0], new[]
                    {
                        TypedStateField.Text("owner_id", (string)rows[i][0]), TypedStateField.Int64("value_version", (long)rows[i][1]),
                        TypedStateField.Blob("value_blob", (byte[])rows[i][2])
                    });
                    Check(reconstructed.HashHex() == expected[i].HashHex()
                        && EqualTune(GoldenTune(i == 1), TypedActiveTuneRecord.Restore(reconstructed)),
                        "native active tune row reconstructs canonical hash and all tune fields", ref count);
                }
                var mixed = db.QueryValues("SELECT owner_id,value_version,typeof(value_blob),length(value_blob) FROM owner_active_tunes ORDER BY owner_id", 0);
                Check(mixed.Count == 2 && mixed.All(row => (string)row[2] == "blob")
                    && ((long)mixed[0][3]) == TypedActiveTuneRecord.BasePayloadBytes
                    && ((long)mixed[1][3]) == TypedActiveTuneRecord.MaximumPayloadBytes,
                    "native mixed typed query confirms BLOB storage without text coercion", ref count);
                CheckThrows(() => db.QueryValues("SELECT value_blob FROM owner_active_tunes WHERE owner_id=?",
                    TypedActiveTuneRecord.MaximumPayloadBytes - 1, expected[1].RecordKey), typeof(InvalidDataException), ref count);
                using (var corrupt = db.Prepare("UPDATE owner_active_tunes SET value_blob=zeroblob(?) WHERE owner_id=?"))
                    corrupt.Execute(TypedActiveTuneRecord.MaximumPayloadBytes + 1L, expected[1].RecordKey);
                CheckThrows(() => db.QueryValues("SELECT value_blob FROM owner_active_tunes WHERE owner_id=?",
                    TypedActiveTuneRecord.MaximumPayloadBytes, expected[1].RecordKey), typeof(InvalidDataException), ref count);
                using (var deleteOwner = db.Prepare("DELETE FROM owners WHERE id=?"))
                    deleteOwner.Execute(expected[1].RecordKey);
                Check(db.QueryValues("SELECT owner_id FROM owner_active_tunes", 0).Single()[0] as string == expected[0].RecordKey,
                    "deleting one owner cascades to its active tune only", ref count);
            }
        }

        static bool EqualTune(Tune a, Tune b)
        {
            foreach (var f in typeof(Tune).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                object x = f.GetValue(a), y = f.GetValue(b);
                if (f.Name == "awd")
                {
                    if ((x == null) != (y == null)) return false;
                    if (x == null) continue;
                    foreach (var af in typeof(AwdSpec).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                        if (!Same(af.FieldType, af.GetValue(x), af.GetValue(y))) return false;
                }
                else if (!Same(f.FieldType, x, y)) return false;
            }
            return true;
        }

        static bool Same(Type type, object x, object y)
        {
            if (type == typeof(float)) return BitConverter.SingleToInt32Bits((float)x) == BitConverter.SingleToInt32Bits((float)y);
            return Equals(x, y);
        }

        static void CheckThrows(Action action, Type exceptionType, ref int count)
        {
            try { action(); } catch (Exception error) { if (exceptionType.IsInstanceOfType(error)) { count++; return; } throw; }
            throw new InvalidOperationException("Expected " + exceptionType.Name + ".");
        }
    }
}
#endif
