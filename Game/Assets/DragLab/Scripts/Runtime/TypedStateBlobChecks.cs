#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class TypedStateBlobChecks
    {
        const string CanonicalPrefix = "11000000647261676c61622d7265636f72642f76310500000070726f6265030000006b657901000000070000007061796c6f6164";
        readonly struct Vector
        {
            internal readonly TypedStateField Field;
            internal readonly string Bytes;
            internal readonly string Hash;

            internal Vector(TypedStateField field, string bytes, string hash)
            {
                Field = field;
                Bytes = bytes;
                Hash = hash;
            }
        }

        sealed class Checks
        {
            internal readonly StringBuilder Report = new StringBuilder();
            internal int Passed { get; private set; }

            internal void Check(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException("S07 BLOB check failed: " + message);
                Passed++;
                Report.AppendLine("PASS " + message);
            }

            internal void Throws<T>(Action action, string message) where T : Exception
            {
                try { action(); }
                catch (T) { Check(true, message); return; }
                Check(false, message + " (expected " + typeof(T).Name + ")");
            }
        }

        static TypedStateRecord Record(TypedStateField value)
            => new TypedStateRecord("probe", "key", new[] { value });

        static void CheckFraming(Checks checks)
        {
            // Independently generated binary framing and SHA-256 vectors.
            var vectors = new[]
            {
                new Vector(TypedStateField.Blob("payload", new byte[] { 0, 0x80, 0xff, 0 }),
                    "03040000000080ff00", "9aaf32173013fe6314797ae49f3c9f9e80323c6d072c9c7b67f37bb3b361b976"),
                new Vector(TypedStateField.Blob("payload", Array.Empty<byte>()),
                    "0300000000", "2ea8f7a577b66bd265805c6b7dbb07f3e1509d329e6f8afb5d127076b202d926"),
                new Vector(TypedStateField.Null("payload"),
                    "00", "e9baf53fdf0c9de4c2e843fecb53438d8f647eb668a2494fe4b56e287b31891b"),
                new Vector(TypedStateField.Text("payload", ""),
                    "0100000000", "39a5c6e95f6fbf6ee9b811d4b7d753e5d290c1703aa27d7cf40ffa340cf93bda")
            };
            foreach (var vector in vectors)
            {
                var record = Record(vector.Field);
                checks.Check(TypedStateEncoding.ToLowerHex(record.CanonicalBytes()) == CanonicalPrefix + vector.Bytes
                    && record.HashHex() == vector.Hash, "Exact canonical bytes and SHA-256 for " + vector.Bytes);
            }

            var scalar = new TypedStateRecord("probe", "key", new[]
            {
                TypedStateField.Null("text"), TypedStateField.Text("empty", ""), TypedStateField.Int64("count", -1),
                TypedStateField.Text("unicode", "\u00e9\u00b7\U0001f697"), TypedStateField.Int64("zero", long.MinValue)
            });
            checks.Check(scalar.HashHex() == "5b66c53abb3159ed49ed2295f6094fc9e47dfc86cbb09434efbf19ede7ff7f93",
                "Previously pinned scalar record SHA-256 is unchanged");
            checks.Check(TypedStateEncoding.CompositeKey(TypedStateField.Null("a"), TypedStateField.Text("b", ""),
                TypedStateField.Int64("c", long.MinValue)) == "010000006100010000006201000000000100000063020000000000000080",
                "NULL, text and Int64 composite key framing is unchanged");
        }

        static void CheckOwnership(Checks checks)
        {
            byte[] source = Enumerable.Range(0, 5120).Select(index => (byte)(index & 255)).ToArray();
            byte[] expected = (byte[])source.Clone();
            var field = TypedStateField.Blob("payload", source);
            var record = Record(field);
            var copy = Record(field.Copy());
            string hash = record.HashHex();
            source[0] = 127;
            record.ReadBlob("payload")[1] = 128;
            ((byte[])record.SqlValues()[0])[2] = 129;
            record.CanonicalBytes()[3] = 130;
            record.HashBytes()[4] = 131;
            ((byte[])copy.SqlValues()[0])[5] = 132;
            checks.Check(record.ReadBlob("payload").SequenceEqual(expected) && copy.ReadBlob("payload").SequenceEqual(expected)
                && copy.HashHex() == hash && record.HashHex() == hash && copy.CanonicalBytes().SequenceEqual(record.CanonicalBytes()),
                "Field, record and copy own payloads across all public result mutations");
            expected[expected.Length - 1] ^= 1;
            checks.Check(Record(TypedStateField.Blob("payload", expected)).HashHex() != hash,
                "Changing the last byte of a large BLOB changes its row digest");
            checks.Throws<ArgumentException>(() => TypedStateField.Blob("payload", null), "BLOB requires a nonnull byte array");
            checks.Throws<InvalidOperationException>(() => Record(TypedStateField.Null("payload")).ReadBlob("payload"),
                "NULL is rejected by the typed BLOB reader");
            checks.Throws<InvalidOperationException>(() => record.ReadText("payload"), "BLOB is rejected by the typed text reader");
            checks.Throws<KeyNotFoundException>(() => record.ReadBlob("missing"), "Missing BLOB field is rejected");
            checks.Throws<ArgumentException>(() => TypedStateEncoding.CompositeKey(field), "A BLOB is rejected as a key field");
        }

        static void CheckNative(Checks checks)
        {
            using (var database = new SqliteNative(":memory:"))
            {
                checks.Report.AppendLine("Bundled SQLite " + SqliteNative.Version);
                database.Exec("CREATE TABLE payloads (slot INTEGER PRIMARY KEY, payload BLOB) STRICT");
                byte[] original = { 0, 0x80, 0xff, 0 };
                using (var insert = database.Prepare("INSERT INTO payloads VALUES (?, ?)"))
                {
                    insert.Execute(1L, original);
                    insert.Execute(2L, Array.Empty<byte>());
                    insert.Execute(3L, null);
                }
                var rows = database.QueryValues("SELECT slot, payload FROM payloads ORDER BY slot", original.Length);
                checks.Check(rows.Count == 3 && (long)rows[0][0] == 1 && ((byte[])rows[0][1]).SequenceEqual(original)
                    && (long)rows[1][0] == 2 && rows[1][1] is byte[] empty && empty.Length == 0
                    && (long)rows[2][0] == 3 && rows[2][1] == null, "BLOB, empty BLOB and SQL NULL survive STRICT storage and repeated binds");
                ((byte[])rows[0][1])[0] = 255;
                checks.Check(((byte[])database.QueryValues("SELECT payload FROM payloads WHERE slot=1", original.Length)[0][0]).SequenceEqual(original),
                    "Reading and mutating a BLOB cannot alter native storage");

                using (var statement = database.Prepare("SELECT ?1, ?2, ?3, ?4, ?5, ?6"))
                {
                    const string text = "\0\u00e9\U0001f697";
                    byte[] source = (byte[])original.Clone();
                    statement.Bind(source, text, long.MinValue, long.MaxValue, null, "");
                    source[0] = 32;
                    var mixed = statement.ReadValues(original.Length).Single();
                    checks.Check(((byte[])mixed[0]).SequenceEqual(original) && (string)mixed[1] == text
                        && (long)mixed[2] == long.MinValue && (long)mixed[3] == long.MaxValue && mixed[4] == null && (string)mixed[5] == "",
                        "Mixed native row preserves transient BLOB copy, NUL and UTF-8 text, Int64 extrema and NULL");
                    statement.Bind(Array.Empty<byte>(), "", -1L, 0L, "", null);
                    var rebound = statement.ReadValues(0).Single();
                    checks.Check(((byte[])rebound[0]).Length == 0 && (string)rebound[1] == "" && (long)rebound[2] == -1
                        && (long)rebound[3] == 0 && (string)rebound[4] == "" && rebound[5] == null,
                        "A reused statement binds new values and a zero bound permits a zero-length BLOB");
                    statement.Bind(Array.Empty<byte>());
                    var partial = statement.ReadValues(0).Single();
                    checks.Check(((byte[])partial[0]).Length == 0 && partial.Skip(1).All(value => value == null),
                        "Rebinding fewer parameters clears values from omitted positions");
                }

                var bound = (byte[])database.QueryValues("SELECT zeroblob(5120)", 5120).Single()[0];
                checks.Check(bound.Length == 5120 && Array.TrueForAll(bound, value => value == 0),
                    "Native zeroblob exactly at the maximum is read in full");
                checks.Throws<InvalidDataException>(() => database.QueryValues("SELECT zeroblob(5120)", 5119),
                    "BLOB one byte over the maximum is rejected");
                checks.Throws<InvalidDataException>(() => database.QueryValues("SELECT x'00'", 0),
                    "Bound zero rejects a nonempty BLOB");
                checks.Throws<InvalidDataException>(() => database.QueryValues("SELECT 1.25", 0),
                    "Mixed reader rejects REAL instead of coercing it");
                checks.Throws<DecoderFallbackException>(() => database.QueryValues("SELECT CAST(x'ff' AS TEXT)", 0),
                    "Mixed reader rejects malformed UTF-8 TEXT");
                checks.Throws<ArgumentOutOfRangeException>(() => database.QueryValues("SELECT NULL", -1),
                    "QueryValues rejects a negative bound");
                using (var write = database.Prepare("INSERT INTO payloads VALUES(4, x'00') RETURNING payload"))
                    checks.Throws<ArgumentOutOfRangeException>(() => write.ReadValues(-1), "Prepared reader rejects a negative bound");
                checks.Check(database.Scalar("SELECT count(*) FROM payloads") == "3",
                    "Negative read bound is rejected before an SQL statement can step");
                var legacy = database.Query("SELECT ?1, ?2, NULL", 7L, "\0\u00e9").Single();
                checks.Check(legacy[0] == "7" && legacy[1] == "\0\u00e9" && legacy[2] == null,
                    "Legacy text Query continues to preserve scalar coercion, embedded NUL and SQL NULL");
            }
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S07 BLOB checks require an Editor batch outside Play Mode.");
            string[] arguments = Environment.GetCommandLineArgs();
            int runIndex = Array.IndexOf(arguments, "--draglab-s07-blob-run");
            string run = runIndex >= 0 && runIndex + 1 < arguments.Length ? arguments[runIndex + 1] : "";
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length == "diagnostic-".Length
                || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || run != Path.GetFileName(run))
                throw new ArgumentException("Provide a diagnostic run name with --draglab-s07-blob-run.");
            string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07BLOB", run));
            Directory.CreateDirectory(directory);

            var checks = new Checks();
            checks.Report.AppendLine("S07 typed storage BLOB verification");
            checks.Report.AppendLine("Unity " + Application.unityVersion);
            try
            {
                CheckFraming(checks);
                CheckOwnership(checks);
                CheckNative(checks);
                string result = "RESULT PASS count=" + checks.Passed.ToString(CultureInfo.InvariantCulture);
                checks.Report.AppendLine(result);
                Debug.Log("S07 typed storage BLOB " + result);
            }
            catch (Exception error)
            {
                checks.Report.AppendLine("RESULT FAIL count=" + checks.Passed.ToString(CultureInfo.InvariantCulture));
                checks.Report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                File.WriteAllText(Path.Combine(directory, "typed-blob-checks.txt"), checks.Report.ToString(), new UTF8Encoding(false));
            }
        }
    }
}
#endif
