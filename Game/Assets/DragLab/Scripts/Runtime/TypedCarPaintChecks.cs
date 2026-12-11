#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Focused contract and native SQLite checks for the S10a typed car paint row.</summary>
    public static class TypedCarPaintChecks
    {
        const string RunFlag = "--draglab-s10a-paint-run";
        const string RunPrefix = "paint-record-";
        const string ResourcePath = "Persistence/SelectedSave/006-car-paint.sql";
        const string NullGolden = "dd2b7761fda25bcdf279912ad0c13fd0a65bed549461cca2033679bd4da82725";
        const string EmptyGolden = "8b1c199a6d607d2ae8caada6c382c6f00308716e03eb1ec1a16047b006233bfa";
        const string TextGolden = "c304774cd4374da880fdf3a95acb7ff0b902f7c320b9789da86fdc6e82a49e2c";

        static string SqlResource(string path)
        {
            TextAsset resource = Resources.Load<TextAsset>(path);
            if (resource == null || string.IsNullOrEmpty(resource.text))
                throw new InvalidDataException("Missing SQL resource: " + path);
            return resource.text;
        }

        static void Check(bool condition, string message, ref int count)
        {
            if (!condition) throw new InvalidOperationException("S10a typed car paint check failed: " + message);
            count++;
        }

        static void Throws(Action action, Type expected, ref int count)
        {
            try { action(); }
            catch (Exception error)
            {
                if (!expected.IsInstanceOfType(error)) throw;
                count++;
                return;
            }
            throw new InvalidOperationException("Expected " + expected.Name + ".");
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S10a typed car paint checks require a batch Editor outside Play Mode.");
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, RunFlag);
            string run = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
            if (!run.StartsWith(RunPrefix, StringComparison.Ordinal) || run.Length == RunPrefix.Length ||
                run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10a-paint-run paint-record-<run> in the batch Editor.");

            string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10A", run));
            if (Directory.Exists(directory)) throw new IOException("Typed car paint checks require a new run folder.");
            Directory.CreateDirectory(directory);
            var report = new StringBuilder();
            int count = 0;
            try
            {
                CheckRecordContract(ref count);
                CheckActualMigration(ref count);
                CheckNativeRows(ref count);
                report.AppendLine("S10a typed car paint RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S10a typed car paint RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                report.AppendLine("S10a typed car paint RESULT FAIL count=" + count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                File.WriteAllText(Path.Combine(directory, "typed-car-paint-checks.txt"), report.ToString(), new UTF8Encoding(false));
            }
        }

        static void CheckRecordContract(ref int count)
        {
            Check(TypedCarPaintRecord.Table == "owner_car_paints", "table name", ref count);
            const string exact = "#Aur\u00e9\\\"\0\n";
            var cases = new (string Label, string Value, string Hash)[]
            {
                ("SQL NULL", null, NullGolden),
                ("empty text", "", EmptyGolden),
                ("Unicode, quote, backslash, NUL and newline", exact, TextGolden)
            };
            foreach (var item in cases)
            {
                var row = TypedCarPaintRecord.Capture("car-a", item.Value);
                Check(row.TableName == "owner_car_paints" && row.RecordKey == "car-a" && row.ReadText("car_id") == "car-a",
                    item.Label + " row key and owner field", ref count);
                Check(row.HashHex() == item.Hash, item.Label + " independent canonical row hash", ref count);
                string restored = TypedCarPaintRecord.Restore(row);
                Check(string.Equals(restored, item.Value, StringComparison.Ordinal), item.Label + " exact capture and restore", ref count);
                var fields = row.Fields();
                Check(fields.Length == 2 && fields[0].Name == "car_id" && fields[1].Name == "paint_hex" &&
                    (item.Value == null ? fields[1].Kind == TypedStateValueKind.Null : fields[1].Kind == TypedStateValueKind.Text),
                    item.Label + " exact typed field names, order, and tag", ref count);
            }

            var valid = TypedCarPaintRecord.Capture("car-a", "#A0B1C2");
            Throws(() => TypedCarPaintRecord.Restore(null), typeof(ArgumentNullException), ref count);
            Throws(() => TypedCarPaintRecord.Restore(new TypedStateRecord("wrong_table", valid.RecordKey, valid.Fields())), typeof(InvalidDataException), ref count);
            Throws(() => TypedCarPaintRecord.Restore(new TypedStateRecord(valid.TableName, "other-car", valid.Fields())), typeof(InvalidDataException), ref count);
            Throws(() => TypedCarPaintRecord.Restore(new TypedStateRecord(valid.TableName, valid.RecordKey,
                valid.Fields().Where(field => field.Name != "paint_hex"))), typeof(InvalidDataException), ref count);
            Throws(() => TypedCarPaintRecord.Restore(new TypedStateRecord(valid.TableName, valid.RecordKey,
                valid.Fields().Concat(new[] { TypedStateField.Text("unexpected", "value") }))), typeof(InvalidDataException), ref count);
            Throws(() => TypedCarPaintRecord.Restore(new TypedStateRecord(valid.TableName, valid.RecordKey,
                new[] { TypedStateField.Text("paint_hex", "#A0B1C2"), TypedStateField.Text("car_id", "car-a") })),
                typeof(InvalidDataException), ref count);
            Throws(() => TypedCarPaintRecord.Restore(new TypedStateRecord(valid.TableName, valid.RecordKey,
                new[] { TypedStateField.Text("car_id", "car-a"), TypedStateField.Int64("paint_hex", 1) })),
                typeof(InvalidDataException), ref count);
            Throws(() => TypedCarPaintRecord.Capture("", "#000000"), typeof(ArgumentException), ref count);
            Throws(() => TypedCarPaintRecord.Capture(null, "#000000"), typeof(ArgumentNullException), ref count);
        }

        static void CheckActualMigration(ref int count)
        {
            TextAsset migration = Resources.Load<TextAsset>(ResourcePath);
            Check(migration != null && !string.IsNullOrEmpty(migration.text), "actual 006 SQL resource exists", ref count);
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(migration.text);
            string checksum;
            using (var sha = SHA256.Create()) checksum = Convert.ToBase64String(sha.ComputeHash(bytes));
            Check(checksum == TypedCarPaintRecord.Schema6MigrationChecksum,
                "006 resource bytes match the pinned schema-6 migration checksum", ref count);
            using (var db = new SqliteNative(":memory:"))
            {
                db.Exec("PRAGMA foreign_keys=ON;");
                db.Exec(migration.text);
                string createSql = Convert.ToString(db.Scalar("SELECT sql FROM sqlite_master WHERE type='table' AND name='owner_car_paints'"), CultureInfo.InvariantCulture);
                Check(!string.IsNullOrEmpty(createSql) && createSql.IndexOf("STRICT", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    createSql.IndexOf("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    createSql.IndexOf("DEFERRABLE INITIALLY DEFERRED", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    createSql.IndexOf("ON DELETE CASCADE", StringComparison.OrdinalIgnoreCase) >= 0,
                    "actual DDL is strict, without rowid, deferred, and cascading", ref count);
                var columns = db.QueryValues("PRAGMA table_info(owner_car_paints)", 0);
                Check(columns.Count == 2 && (string)columns[0][1] == "car_id" && (string)columns[0][2] == "TEXT" &&
                    Convert.ToInt64(columns[0][5], CultureInfo.InvariantCulture) == 1 &&
                    (string)columns[1][1] == "paint_hex" && (string)columns[1][2] == "TEXT",
                    "actual SQLite table has exactly its text primary key and nullable text paint column", ref count);
            }
        }

        static void CheckNativeRows(ref int count)
        {
            using (var db = new SqliteNative(":memory:"))
            {
                db.Exec("PRAGMA foreign_keys=ON;");
                foreach (string resource in new[]
                    {
                        "Persistence/Migrations/001-records.sql",
                        "Persistence/Migrations/002-ownership.sql",
                        "Persistence/Migrations/003-typed-economy-fluids-integrity.sql",
                        "Persistence/SelectedSave/004-checkout-authority.sql",
                        "Persistence/SelectedSave/005-engine-rebuild.sql",
                        ResourcePath
                    })
                    db.Exec(SqlResource(resource));
                var expected = new[]
                {
                    TypedCarPaintRecord.Capture("car-null", null),
                    TypedCarPaintRecord.Capture("car-empty", ""),
                    TypedCarPaintRecord.Capture("car-unicode", "#Aur\u00e9\\\"\0\n"),
                    TypedCarPaintRecord.Capture("\0car-nul-key", "#8F354A")
                };
                db.Exec("BEGIN;");
                using (var insert = db.Prepare("INSERT INTO owner_car_paints(car_id,paint_hex) VALUES(?,?)"))
                    foreach (var row in expected) insert.Execute(row.SqlValues());
                using (var owner = db.Prepare("INSERT INTO owners(id,kind,definition_id) VALUES(?,?,?)"))
                    foreach (var row in expected) owner.Execute(row.RecordKey, "car", "vehicle");
                db.Exec("COMMIT;");
                var native = db.QueryValues("SELECT car_id,paint_hex,typeof(paint_hex) FROM owner_car_paints ORDER BY car_id", 0);
                Check(native.Count == expected.Length, "native inserts persist all paint rows", ref count);
                foreach (var row in expected)
                {
                    object[] values = native.Single(item => (string)item[0] == row.RecordKey);
                    string paint = (string)values[1];
                    var reconstructed = TypedCarPaintRecord.Capture((string)values[0], paint);
                    Check(TypedCarPaintRecord.Restore(reconstructed) == TypedCarPaintRecord.Restore(row) &&
                        reconstructed.HashHex() == row.HashHex(), "native read preserves exact paint and canonical row hash for " + row.RecordKey, ref count);
                    Check((paint == null && (string)values[2] == "null") ||
                        (paint != null && (string)values[2] == "text"), "native SQL storage class is exact for " + row.RecordKey, ref count);
                }
                Throws(() =>
                {
                    using (var duplicate = db.Prepare("INSERT INTO owner_car_paints(car_id,paint_hex) VALUES(?,?)"))
                        duplicate.Execute("car-null", "#FFFFFF");
                }, typeof(IOException), ref count);
                db.Exec("BEGIN;");
                try
                {
                    using (var orphan = db.Prepare("INSERT INTO owner_car_paints(car_id,paint_hex) VALUES(?,?)"))
                        orphan.Execute("orphan-car", "#FFFFFF");
                    Throws(() => db.Exec("COMMIT;"), typeof(IOException), ref count);
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK;"); }
                Check(!db.QueryValues("SELECT car_id FROM owner_car_paints WHERE car_id='orphan-car'", 0).Any(),
                    "failed deferred FK commit is rolled back with no orphan", ref count);
                using (var delete = db.Prepare("DELETE FROM owners WHERE id=?")) delete.Execute("car-empty");
                Check(!db.QueryValues("SELECT car_id FROM owner_car_paints WHERE car_id='car-empty'", 0).Any() &&
                    db.QueryValues("SELECT car_id FROM owner_car_paints", 0).Count == expected.Length - 1,
                    "owner deletion cascades only to its corresponding paint row", ref count);
            }
        }
    }
}
#endif
