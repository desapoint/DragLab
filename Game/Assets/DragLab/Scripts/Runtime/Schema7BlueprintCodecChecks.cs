#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Checks the isolated blueprint codec before selected schema 7 is wired.</summary>
    public static class Schema7BlueprintCodecChecks
    {
        const string BlueprintTable = "saved_setup_blueprints";
        const string PartTable = "saved_setup_parts";
        const string FitmentTable = "saved_setup_fitments";
        const string RunFlag = "--draglab-s10b-blueprint-codec-run";
        const string RunPrefix = "blueprint-codec-";
        const string PredecessorFlag = "--draglab-s10b-blueprint-predecessor";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Blueprint codec checks require an Editor batch outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            string run = Argument(args, RunFlag);
            if (!run.StartsWith(RunPrefix, StringComparison.Ordinal) || run.Length <= RunPrefix.Length
                || run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a named disposable run with " + RunFlag + ".");

            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10B", run));
            Directory.CreateDirectory(output);
            string database = Path.Combine(output, "blueprint-fixture.sqlite3");
            string verification = Path.Combine(output, "verification.txt");
            if (File.Exists(database) || File.Exists(verification)) throw new IOException("Use a new run name to retain existing evidence.");
            var report = new StringBuilder();
            int count = 0;
            void Check(bool success, string label)
            {
                if (!success) throw new InvalidDataException("Blueprint codec: " + label);
                count++;
                report.AppendLine("PASS " + label);
            }

            try
            {
                report.AppendLine($"Unity {Application.unityVersion}, SQLite {SqliteNative.Version}");
                var catalog = MechanicsTransactions.Catalog();
                var source = Fixtures(catalog, leadingNulId: true);
                var rows = Capture(source);
                CheckRoundTrip(source, rows, catalog, Check);
                CheckInvalidRows(rows, catalog, Check);

                const string resource = "Persistence/SelectedSave/007-saved-setup-blueprints.sql";
                var sql = Resources.Load<TextAsset>(resource);
                Check(sql != null, "Blueprint SQL is an imported TextAsset");
                using (var hash = SHA256.Create())
                    report.AppendLine("SQL UTF-8 SHA-256 " + TypedStateEncoding.ToLowerHex(hash.ComputeHash(Utf8.GetBytes(sql.text))));
                CheckSql(database, sql.text, rows, catalog, Check);
                CheckColdRows(Fixtures(catalog), catalog, Check);
                string predecessor = Argument(args, PredecessorFlag);
                if (predecessor.Length != 0) CheckPredecessor(predecessor, catalog, Check);
                else report.AppendLine("No named schema-6 predecessor supplied.");
                report.AppendLine($"S10b blueprint codec RESULT PASS count={count}");
                Debug.Log($"S10b blueprint codec RESULT PASS count={count}");
            }
            catch (Exception error)
            {
                report.AppendLine($"S10b blueprint codec RESULT FAIL count={count}");
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(verification, report.ToString(), Utf8); }
        }

        static string Argument(string[] args, string flag)
        {
            int index = Array.IndexOf(args, flag);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
        }

        static SavedVehicleSetup[] Fixtures(MechanicalCatalog catalog, bool leadingNulId = false)
        {
            const string vehicle = "starter-hatch";
            var spec = catalog.Spec(vehicle);
            string[] Options(PartCategory category) => catalog.parts
                .Where(part => part.category == category && catalog.Fits(spec, part))
                .Select(part => part.id).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var wheels = Options(PartCategory.Wheels);
            var tires = Options(PartCategory.Tires);
            var engine = Options(PartCategory.Pistons).First();
            const string sameName = "  Équipe \"Juniper\\夜\"  ";
            return new[]
            {
                new SavedVehicleSetup
                {
                    id = leadingNulId ? "\0setup-z-first" : "setup-z-first", name = sameName,
                    vehicleDefinitionId = vehicle, scope = SetupScope.WholeCar,
                    tune = new Tune { revLimitRpm = 0, frontTirePressurePsi = 0, rearTirePressurePsi = 22.375f,
                        awd = new AwdSpec { mode = AwdMode.OnDemand, primaryFront = false, preload = .1875f }, awdConfigured = true },
                    parts = new List<SetupPart>
                    {
                        new SetupPart { slot = PartCategory.Tires.ToString("D"), definitionId = tires[0], wheelDefinitions = null,
                            tireDefinitions = new[] { tires[1], tires[0], tires[0], tires[1] } },
                        new SetupPart { slot = "Pistons", definitionId = engine, wheelDefinitions = Array.Empty<string>(), tireDefinitions = null },
                        new SetupPart { slot = "Wheels", definitionId = wheels[0], tireDefinitions = Array.Empty<string>(),
                            wheelDefinitions = new[] { wheels[0], wheels[1], wheels[1], wheels[0] } }
                    }
                },
                new SavedVehicleSetup
                {
                    id = "setup-a-second", name = sameName, vehicleDefinitionId = vehicle, scope = SetupScope.Engine,
                    tune = new Tune { camTimingDegrees = -2.125f, awd = new AwdSpec { frontBias = .625f } },
                    parts = new List<SetupPart> { new SetupPart { slot = "Pistons", definitionId = engine } }
                },
                new SavedVehicleSetup
                {
                    id = "setup-middle-third", name = "Old\tTune", vehicleDefinitionId = vehicle, scope = SetupScope.TuneOnly,
                    tune = new Tune { awd = null, launchRpm = 0 }
                }
            };
        }

        static TypedStateRecord[] Capture(IEnumerable<SavedVehicleSetup> source) => source
            .SelectMany((setup, ordinal) => TypedSavedSetupRecords.Capture(setup, ordinal)).ToArray();

        static void CheckRoundTrip(SavedVehicleSetup[] source, TypedStateRecord[] rows, MechanicalCatalog catalog,
            Action<bool, string> check)
        {
            var restored = TypedSavedSetupRecords.Restore(rows.Reverse(), catalog);
            check(restored.Select(setup => setup.id).SequenceEqual(source.Select(setup => setup.id)), "Setup list order comes from stored ordinals");
            check(restored.Select(setup => setup.scope).SequenceEqual(source.Select(setup => setup.scope)), "All three scopes round trip");
            check(restored[0].name == source[0].name && restored[1].name == source[0].name,
                "Duplicate titles retain Unicode, escaping and surrounding whitespace");
            check(restored[2].name == source[2].name, "A title accepted by the legacy validator retains its interior tab");
            check(restored[0].parts.Select(part => part.slot).SequenceEqual(source[0].parts.Select(part => part.slot)),
                "Part order and numeric slot token survive");
            check(restored[0].parts[0].tireDefinitions.SequenceEqual(source[0].parts[0].tireDefinitions)
                && restored[0].parts[2].wheelDefinitions.SequenceEqual(source[0].parts[2].wheelDefinitions),
                "Distinct wheel and tire corner sequences survive");
            check(restored[0].parts[0].wheelDefinitions == null && restored[0].parts[1].wheelDefinitions.Length == 0
                && restored[0].parts[1].tireDefinitions == null && restored[0].parts[2].tireDefinitions.Length == 0,
                "Null and empty member arrays are independently preserved");
            check(restored[2].parts.Count == 0 && restored[2].tune.launchRpm == 0 && restored[0].tune.frontTirePressurePsi == 0,
                "Tuning-only setup, empty parts and inherited zero sentinels survive");
            check(restored[0].tune.awdConfigured && restored[0].tune.awd.mode == AwdMode.OnDemand
                && !restored[1].tune.awdConfigured && restored[1].tune.awd.frontBias == .625f && restored[2].tune.awd == null,
                "Configured, present unconfigured and absent AWD survive");
            foreach (var setup in source)
            {
                var row = rows.Single(item => item.TableName == BlueprintTable && item.ReadText("setup_id") == setup.id);
                check(row.ReadBlob("tune_value_blob").SequenceEqual(TypedActiveTuneRecord.Capture(setup.id, setup.tune).ReadBlob("value_blob")),
                    $"Blueprint and active tune use the same value bytes for {setup.scope}");
            }
            check(Capture(restored).Select(row => row.HashHex()).SequenceEqual(rows.Select(row => row.HashHex())), "Canonical row hashes are stable");
            restored[0].tune.awd.preload = .5f;
            restored[0].parts[0].tireDefinitions[0] = "detached";
            check(TypedSavedSetupRecords.Restore(rows, catalog)[0].tune.awd.preload == .1875f
                && TypedSavedSetupRecords.Restore(rows, catalog)[0].parts[0].tireDefinitions[0] != "detached", "Restored values own independent state");
        }

        static TypedStateRecord Change(TypedStateRecord row, TypedStateField field) => new TypedStateRecord(row.TableName,
            row.RecordKey, row.Fields().Select(existing => existing.Name == field.Name ? field : existing));

        static void CheckInvalidRows(TypedStateRecord[] rows, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var header = rows.First(row => row.TableName == BlueprintTable);
            var part = rows.First(row => row.TableName == PartTable);
            var corner = rows.First(row => row.TableName == FitmentTable);
            IEnumerable<TypedStateRecord> Without(TypedStateRecord removed) => rows.Where(row => row != removed);
            IEnumerable<TypedStateRecord> Replaced(TypedStateRecord original, TypedStateRecord replacement) => Without(original).Append(replacement);
            void Bad(IEnumerable<TypedStateRecord> invalid, string label)
                => Reject<InvalidDataException>(() => TypedSavedSetupRecords.Restore(invalid, catalog), label, check);

            Bad(rows.Append(header), "Duplicate setup rejected");
            Bad(rows.Append(part), "Duplicate part rejected");
            Bad(rows.Append(corner), "Duplicate corner rejected");
            Bad(Without(header), "Orphan parts rejected");
            Bad(Without(part), "Missing part and orphan corners rejected");
            Bad(Without(corner), "Missing member rejected");
            Bad(Replaced(header, Change(header, TypedStateField.Int64("setup_ordinal", 12))), "Setup order gap rejected");
            Bad(Replaced(header, Change(header, TypedStateField.Int64("scope", 3))), "Unknown scope rejected");
            Bad(Replaced(header, Change(header, TypedStateField.Text("vehicle_definition_id", "missing"))), "Unknown vehicle rejected");
            Bad(Replaced(part, Change(part, TypedStateField.Int64("tire_count", 3))), "Invalid member count rejected");
            Bad(Replaced(part, Change(part, TypedStateField.Int64("tire_count", 0))), "Undeclared child rows rejected");
            Bad(Replaced(header, Change(header, TypedStateField.Int64("tune_value_version", 2))), "Unknown tune version rejected");
            Bad(Replaced(header, Change(header, TypedStateField.Blob("tune_value_blob", new byte[320]))), "Oversized tune rejected");
            Bad(Replaced(header, Change(header, TypedStateField.Blob("tune_value_blob", new byte[319]))),
                "Tune payload with the wrong AWD presence rejected");
            Bad(Replaced(part, new TypedStateRecord(part.TableName, "wrong-key", part.Fields())), "Wrong canonical key rejected");
            Bad(Replaced(part, Change(part, TypedStateField.Text("definition_id", "missing"))), "Incompatible blueprint shape rejected");
        }

        static void Reject<T>(Action action, string label, Action<bool, string> check) where T : Exception
        {
            try { action(); }
            catch (T) { check(true, label); return; }
            check(false, label);
        }

        static void CheckSql(string path, string sql, TypedStateRecord[] rows, MechanicalCatalog catalog, Action<bool, string> check)
        {
            using (var db = new SqliteNative(path))
            {
                db.Exec(sql);
                db.Exec("BEGIN");
                foreach (var row in rows.Reverse())
                {
                    var fields = row.Fields();
                    string names = string.Join(",", fields.Select(field => field.Name));
                    string parameters = string.Join(",", fields.Select(field => "?"));
                    using (var insert = db.Prepare($"INSERT INTO {row.TableName} ({names}) VALUES ({parameters})"))
                        insert.Execute(row.SqlValues());
                }
                db.Exec("COMMIT");
                check(db.Query("PRAGMA foreign_key_check").Count == 0 && db.Scalar("PRAGMA integrity_check") == "ok",
                    "SQLite supports deferred child-first inserts with intact foreign keys and integrity");
                var read = new List<TypedStateRecord>();
                foreach (var table in new[] { BlueprintTable, PartTable, FitmentTable })
                {
                    var typed = rows.Where(row => row.TableName == table).ToArray();
                    var firstFields = typed[0].Fields();
                    var columns = db.Query($"PRAGMA table_info({table})").Select(column => column[1]);
                    check(columns.SequenceEqual(firstFields.Select(field => field.Name)), "SQL and codec column order agree for " + table);
                    var sqlRows = db.QueryValues($"SELECT * FROM {table}", TypedActiveTuneRecord.MaximumPayloadBytes);
                    check(sqlRows.Count == typed.Length, "SQLite row count agrees for " + table);
                    foreach (var values in sqlRows)
                    {
                        var keyRow = typed.Single(row => SameValues(row.SqlValues(), values));
                        read.Add(new TypedStateRecord(table, keyRow.RecordKey,
                            values.Select((value, index) => FromSql(firstFields[index].Name, value))));
                    }
                }
                check(Capture(TypedSavedSetupRecords.Restore(read, catalog)).Select(row => row.HashHex())
                    .SequenceEqual(rows.Select(row => row.HashHex())), "SQLite storage classes reproduce canonical hashes");
                check(db.Scalar("SELECT COUNT(*) FROM saved_setup_parts WHERE setup_id=?", "\0setup-z-first") == "3"
                    && db.Scalar("SELECT COUNT(*) FROM saved_setup_fitments WHERE setup_id=?", "\0setup-z-first") == "8",
                    "Leading NUL in an otherwise valid blueprint ID survives SQLite foreign keys and scoped lookup");
                Reject<IOException>(() => db.Exec("UPDATE saved_setup_blueprints SET tune_value_blob=zeroblob(320)"),
                    "SQL rejects an oversized version-one tune value", check);
                Reject<IOException>(() => db.Exec("UPDATE saved_setup_parts SET wheel_count=2"), "SQL rejects an invalid count", check);
                Reject<IOException>(() => db.Exec("UPDATE saved_setup_fitments SET corner=4"), "SQL rejects an invalid corner", check);
                db.Exec("DELETE FROM saved_setup_blueprints");
                check(db.Scalar("SELECT COUNT(*) FROM saved_setup_parts") == "0" && db.Scalar("SELECT COUNT(*) FROM saved_setup_fitments") == "0",
                    "Deleting blueprint headers cascades through both child tables");
                db.Exec("BEGIN; INSERT INTO saved_setup_parts VALUES('missing',0,'Pistons','test',0,0)");
                Reject<IOException>(() => db.Exec("COMMIT"), "SQL rejects an orphan part at commit", check);
                db.Exec("ROLLBACK");
                check(db.Scalar("SELECT COUNT(*) FROM saved_setup_parts") == "0", "Orphan transaction rollback leaves no rows behind");
            }
        }

        static TypedStateField FromSql(string name, object value)
        {
            if (value is string text) return TypedStateField.Text(name, text);
            if (value is long integer) return TypedStateField.Int64(name, integer);
            if (value is byte[] blob) return TypedStateField.Blob(name, blob);
            if (value == null) return TypedStateField.Null(name);
            throw new InvalidDataException("Unexpected SQLite value for " + name);
        }

        static bool SameValues(object[] expected, object[] actual) => expected.Length == actual.Length
            && expected.Select((value, i) => value is byte[] blob
                ? actual[i] is byte[] payload && blob.SequenceEqual(payload)
                : Equals(value, actual[i])).All(same => same);

        static void CheckColdRows(SavedVehicleSetup[] source, MechanicalCatalog catalog, Action<bool, string> check)
        {
            var legacy = StateRows.Capture(new PlayerProfile { savedSetups = source.ToList() });
            check(legacy.Any(row => row.path.StartsWith("$/savedSetups/", StringComparison.Ordinal)),
                "Populated schema-6 shape exercises split part rows");
            var decoded = JsonUtility.FromJson<PlayerProfile>(StateRows.Restore(legacy)).savedSetups;
            CheckEffectiveLegacy(decoded, catalog, check, "populated schema-6 cold records");
        }

        static void CheckPredecessor(string path, MechanicalCatalog catalog, Action<bool, string> check)
        {
            byte[] before = File.ReadAllBytes(path);
            SqliteStateStore.PrepareSelectedSchema6();
            var loaded = SqliteStateStore.ReadSelectedSchema6(path, catalog);
            var decoded = loaded.LoadedProfile.savedSetups;
            check(decoded.Count > 0, "Named authenticated schema-6 predecessor has saved setups");
            CheckEffectiveLegacy(decoded, catalog, check, "authenticated schema-6 predecessor");
            check(before.SequenceEqual(File.ReadAllBytes(path)), "Reading the schema-6 predecessor preserves exact database bytes");
        }

        static void CheckEffectiveLegacy(List<SavedVehicleSetup> decoded, MechanicalCatalog catalog, Action<bool, string> check, string label)
        {
            var rows = Capture(decoded);
            var roundTrip = TypedSavedSetupRecords.Restore(rows, catalog);
            check(roundTrip.Select(setup => JsonUtility.ToJson(setup)).SequenceEqual(decoded.Select(setup => JsonUtility.ToJson(setup))),
                "Typed round trip preserves effective values from " + label);
            check(Capture(roundTrip).Select(row => row.HashHex()).SequenceEqual(rows.Select(row => row.HashHex())),
                "Canonical hashes stay stable for " + label);
        }
    }
}
#endif
