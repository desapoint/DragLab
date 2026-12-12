#if UNITY_EDITOR
using System;
using System.Globalization;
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
    /// <summary>Focused selected-slot proof for the schema-5 to schema-6 paint handoff.</summary>
    public static class Schema6PaintMigrationChecks
    {
        const string RunFlag = "--draglab-s10a-paint-migration-run";
        const string RunPrefix = "paint-migration-";
        const string PredecessorFlag = "--draglab-s10a-paint-predecessor";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static int checks;
        static StringBuilder report;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S10a schema-6 paint handoff failed: " + label);
            checks++;
            report.AppendLine("PASS " + label);
        }

        static void Reject(Action action, string reason, string label)
        {
            try { action(); }
            catch (Exception error) when (error is InvalidDataException || error is NotSupportedException)
            {
                Check(error.Message.Contains(reason), label + " with the expected save fence");
                return;
            }
            throw new InvalidDataException("Expected the save to be rejected: " + label);
        }

        static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(path)) return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static string Meta(string path, string key)
        {
            using (var db = new SqliteNative(path, true))
                return db.Scalar("SELECT value FROM state_meta WHERE name=?", key);
        }

        static int UserVersion(string path)
        {
            using (var db = new SqliteNative(path, true))
                return int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
        }

        static void CopyDatabase(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            if (File.Exists(destination)) File.Delete(destination);
            using (var db = new SqliteNative(source, true)) db.Backup(destination);
            using (var copy = new SqliteNative(destination))
                if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete") throw new IOException("Unable to seal disposable fixture.");
        }

        static void Integrity(string path, string label)
        {
            using (var db = new SqliteNative(path, true))
            {
                Check(db.Scalar("PRAGMA integrity_check") == "ok", label + " SQLite integrity");
                Check(db.Query("PRAGMA foreign_key_check").Count == 0, label + " foreign keys");
                Check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") != null,
                    label + " authenticated aggregate digest exists");
            }
        }

        static string[] Paints(PlayerProfile profile)
            => profile.cars.OrderBy(car => car.instanceId, StringComparer.Ordinal).Select(car => car.paintHex).ToArray();

        static string[] CarIds(PlayerProfile profile)
            => profile.cars.OrderBy(car => car.instanceId, StringComparer.Ordinal).Select(car => car.instanceId).ToArray();

        static (string Key, string Hash)[] OperationReceipts(string path)
        {
            using (var db = new SqliteNative(path, true))
                return db.Query("SELECT record_key,row_hash_hex FROM record_integrity WHERE family='operation_receipts' ORDER BY record_key")
                    .Select(row => (row[0], row[1])).ToArray();
        }

        static void AdjustFixtureDigest(SqliteNative db, byte[] before, byte[] after)
        {
            string aggregateHex = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
            var aggregate = new byte[32];
            for (int i = 0; i < aggregate.Length; i++)
                aggregate[i] = (byte)(byte.Parse(aggregateHex.Substring(2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) ^
                    (before?[i] ?? 0) ^ (after?[i] ?? 0));
            using var digest = db.Prepare("UPDATE state_meta SET value=? WHERE name='records_digest'");
            digest.Execute(TypedStateEncoding.ToLowerHex(aggregate));
        }

        static void RewriteFixturePaint(string path, string carId, Func<string, string> rewrite)
        {
            using var db = new SqliteNative(path);
            using var sha = SHA256.Create();
            string key = "id:" + carId;
            string rowId = "$/cars\n" + key;
            var row = db.Query("SELECT ordinal,payload FROM state_records WHERE collection='$/cars' AND record_key=?", key).Single();
            string changed = rewrite(row[1]);
            if (changed == row[1]) throw new InvalidDataException("The fixture is missing the expected cold paint field.");
            byte[] BeforeAfter(string payload) => sha.ComputeHash(Utf8.GetBytes(rowId + "\n" + row[0] + "\n" + payload));
            byte[] before = BeforeAfter(row[1]);
            byte[] after = BeforeAfter(changed);
            db.Exec("BEGIN IMMEDIATE");
            using (var payload = db.Prepare("UPDATE state_records SET payload=? WHERE collection='$/cars' AND record_key=?"))
                payload.Execute(changed, key);
            using (var rowHash = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family='legacy' AND record_key=?"))
                rowHash.Execute(TypedStateEncoding.ToLowerHex(after), rowId);
            AdjustFixtureDigest(db, before, after);
            db.Exec("COMMIT");
            SqliteStateStore.Invalidate();
        }

        static void CheckSameExceptPaint(PlayerProfile before, PlayerProfile after)
        {
            var left = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(before));
            var right = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(after));
            foreach (var car in left.cars) car.paintHex = null;
            foreach (var car in right.cars) car.paintHex = null;
            Check(JsonUtility.ToJson(left) == JsonUtility.ToJson(right),
                "migration preserves profile, installed tune, wear, progression and exact receipt history apart from paint storage");
        }

        static string Argument(string[] args, string flag)
        {
            int at = Array.IndexOf(args, flag);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S10a schema-6 handoff checks require a batch Editor outside Play Mode.");
            string[] args = Environment.GetCommandLineArgs();
            string run = Argument(args, RunFlag);
            if (string.IsNullOrWhiteSpace(run) || !run.StartsWith(RunPrefix, StringComparison.Ordinal) ||
                run.Length == RunPrefix.Length || run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10a-paint-migration-run paint-migration-<run>.");
            string predecessor = Argument(args, PredecessorFlag);
            if (string.IsNullOrWhiteSpace(predecessor) || !File.Exists(predecessor))
                throw new ArgumentException("Provide a verified disposable v5 database with --draglab-s10a-paint-predecessor <v5-copy>.");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10A"));
            string output = Path.GetFullPath(Path.Combine(root, run));
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
                throw new IOException("The paint migration run must be a new child of reports/save-refactor/S10A.");
            Directory.CreateDirectory(output);
            string resultPath = Path.Combine(output, "checks.txt");
            checks = 0;
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + Environment.NewLine);
            string sourceHash = HashFile(predecessor);
            const string slotFile = "save-slot-1.v4.sqlite3";
            string primary = Path.Combine(output, "selected", slotFile);
            Directory.CreateDirectory(Path.GetDirectoryName(primary));
            string active = Path.Combine(output, "active", slotFile);
            string afterCommit = Path.Combine(output, "after-commit", slotFile);
            string future = Path.Combine(output, "future", slotFile);
            string predecessorCopy = Path.Combine(output, "predecessor-v5.sqlite3");
            string priorVerification = ProfileStore.VerificationPath;
            try
            {
                File.Copy(predecessor, predecessorCopy);
                Check(UserVersion(predecessorCopy) == SqliteStateStore.SelectedSchema5Version,
                    "input is an exact schema-5 predecessor database");
                var catalog = MechanicsTransactions.Catalog();
                SqliteStateStore.PrepareSelectedSchema6();

                // Construct a disposable authentic v5 selected save from the supplied
                // receipt-bearing fixture, retaining all unrelated typed history.
                var prior = SqliteStateStore.ReadSelectedSchema5(predecessorCopy, catalog).LoadedProfile;
                if (prior == null) throw new InvalidDataException("The pinned v5 fixture has no selected profile.");
                var operationReceipts = OperationReceipts(predecessorCopy);
                Check(operationReceipts.Length > 0 && prior.economyReceipts.Count > 0,
                    "v5 predecessor contains authenticated operation receipt history");
                Check(prior.cars != null && prior.cars.Count >= 3,
                    "v5 predecessor has enough owned cars for the legacy paint fixture");
                string[] colors = { null, "", "#Auré\\\"line\nnext", "outside-picker-palette" };
                var sourceCars = prior.cars.OrderBy(car => car.instanceId, StringComparer.Ordinal).ToArray();
                for (int i = 0; i < sourceCars.Length; i++) sourceCars[i].paintHex = colors[i % colors.Length];
                var v5Snapshot = SqliteStateStore.CaptureSchema4Legacy(prior, Application.version, null,
                    SqliteStateStore.SelectedSchema5Version);
                CopyDatabase(predecessorCopy, primary);
                SqliteStateStore.WriteSelectedSchema4(primary, v5Snapshot);
                Check(UserVersion(primary) == SqliteStateStore.SelectedSchema5Version,
                    "disposable receipt-bearing source is written through the selected schema-5 writer");
                // JsonUtility writes both null and empty strings as empty. Add an
                // authenticated explicit null to exercise the legacy decoder's behavior.
                RewriteFixturePaint(primary, sourceCars[0].instanceId, row => row.Replace("\"paintHex\":\"\"", "\"paintHex\":null"));
                var exactV5 = SqliteStateStore.ReadSelectedSchema5(primary, catalog).LoadedProfile;
                string[] expectedPaint = Paints(exactV5);
                string[] expectedCars = CarIds(exactV5);
                Check(OperationReceipts(primary).SequenceEqual(operationReceipts), "fixture write retains exact authenticated operation receipts");
                Check(expectedPaint[1] == "" && expectedPaint[2] == colors[2],
                    "authenticated v5 decoder returns exact empty and escaped paint values beside the explicit null fixture");
                Integrity(primary, "schema-5 source");

                CopyDatabase(primary, active);
                string activeDigest = Meta(active, "records_digest");
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "selected-schema6:before-primary-commit") throw new IOException("S10a injected v6 interruption before primary commit.");
                };
                try { SqliteStateStore.InstallSelectedSchema6(active, catalog); }
                catch (IOException) { }
                finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                Check(UserVersion(active) == SqliteStateStore.SelectedSchema5Version && Meta(active, "records_digest") == activeDigest,
                    "pre-commit interruption rolls migration back to exact v5 logical state");
                Check(File.Exists(active + SqliteStateStore.SelectedSchema6HandoffSuffix),
                    "pre-commit interruption retains authenticated v6 handoff marker for retry");
                var archived = SqliteStateStore.ReadSelectedSchema5(active + ".schema-5.bak", catalog).LoadedProfile;
                Check(archived != null && OperationReceipts(active + ".schema-5.bak").SequenceEqual(operationReceipts),
                    "independent predecessor archive retains exact receipt history");
                var resumed = SqliteStateStore.InstallSelectedSchema6(active, catalog);
                Check(UserVersion(active) == SqliteStateStore.SelectedSchema6Version && !File.Exists(active + SqliteStateStore.SelectedSchema6HandoffSuffix),
                    "retry installs v6 and retires the handoff marker");
                Check(CarIds(resumed.LoadedProfile).SequenceEqual(expectedCars) && Paints(resumed.LoadedProfile).SequenceEqual(expectedPaint),
                    "v6 hydration restores exact paint values to their stable car owners");
                Check(OperationReceipts(active).SequenceEqual(operationReceipts) && OperationReceipts(active + ".bak").SequenceEqual(operationReceipts),
                    "v6 primary and backup preserve exact authenticated operation receipt contents");
                CheckSameExceptPaint(exactV5, resumed.LoadedProfile);
                using (var db = new SqliteNative(active, true))
                    Check(db.Scalar("SELECT COUNT(*) FROM owner_car_paints") == expectedCars.Length.ToString(CultureInfo.InvariantCulture),
                        "v6 contains exactly one typed paint row per owned car");
                Integrity(active, "schema-6 migrated primary");

                // Exercise the existing selected reader dispatch, then ordinary write and reopen.
                File.WriteAllText(active + SqliteStateStore.SelectedSchema5HandoffSuffix, "obsolete v5 marker", Utf8);
                var dispatched = SqliteStateStore.ReadSelectedSchema4(active, catalog).LoadedProfile;
                Check(dispatched != null && Paints(dispatched).SequenceEqual(expectedPaint) && !SqliteStateStore.HasSelectedMigrationHandoff(active),
                    "established v6 authority ignores the obsolete v5 marker and hydrates paint");
                dispatched.cash = checked(dispatched.cash + 19);
                dispatched.cars.OrderBy(car => car.instanceId, StringComparer.Ordinal).First().paintHex = colors[3];
                dispatched.cars.OrderBy(car => car.instanceId, StringComparer.Ordinal).Skip(1).First().paintHex = null;
                SqliteStateStore.WriteSelectedSchema4(active,
                    SqliteStateStore.CaptureSchema4Legacy(dispatched, Application.version, null, SqliteStateStore.SelectedSchema6Version));
                var ordinary = SqliteStateStore.ReadSelectedSchema4(active, catalog).LoadedProfile;
                Check(ordinary.cash == dispatched.cash && Paints(ordinary).SequenceEqual(Paints(dispatched)) &&
                    OperationReceipts(active).SequenceEqual(operationReceipts),
                    "selected schema-6 write and reopen preserve routed paint and other values");
                Integrity(active, "schema-6 ordinary write");

                string coldPaint = Path.Combine(output, "cold-paint", slotFile);
                CopyDatabase(active, coldPaint);
                RewriteFixturePaint(coldPaint, expectedCars[0], row => row.Insert(1, "\"paintHex\":\"second-authority\","));
                Reject(() => SqliteStateStore.ReadSelectedSchema6(coldPaint, catalog), "also exists in the cold car row",
                    "authenticated cold paint beside a typed row is rejected");

                string missingPaint = Path.Combine(output, "missing-paint", slotFile);
                CopyDatabase(active, missingPaint);
                using (var db = new SqliteNative(missingPaint))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    string recordHash = db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family=? AND record_key=?",
                        TypedCarPaintRecord.Table, expectedCars[0]);
                    byte[] priorHash = Enumerable.Range(0, 32).Select(i => byte.Parse(recordHash.Substring(i * 2, 2),
                        NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
                    using (var remove = db.Prepare("DELETE FROM owner_car_paints WHERE car_id=?")) remove.Execute(expectedCars[0]);
                    using (var remove = db.Prepare("DELETE FROM record_integrity WHERE family=? AND record_key=?"))
                        remove.Execute(TypedCarPaintRecord.Table, expectedCars[0]);
                    AdjustFixtureDigest(db, priorHash, null);
                    db.Exec("COMMIT");
                }
                Reject(() => SqliteStateStore.ReadSelectedSchema6(missingPaint, catalog), "exactly match owned car IDs",
                    "authenticated schema 6 without a required paint row is rejected");

                string wrongOwner = Path.Combine(output, "engine-paint", slotFile);
                CopyDatabase(active, wrongOwner);
                using (var db = new SqliteNative(wrongOwner))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    string engineId = db.Scalar("SELECT id FROM owners WHERE kind='engine' ORDER BY id LIMIT 1");
                    var record = TypedCarPaintRecord.Capture(engineId, "wrong-owner-kind");
                    Schema4CheckoutTables.Insert(db, new[] { record });
                    using (var insert = db.Prepare("INSERT INTO record_integrity(family,record_key,row_hash_hex) VALUES(?,?,?)"))
                        insert.Execute(record.TableName, record.RecordKey, record.HashHex());
                    AdjustFixtureDigest(db, null, record.HashBytes());
                    db.Exec("COMMIT");
                }
                Reject(() => SqliteStateStore.ReadSelectedSchema6(wrongOwner, catalog), "Engine owner has a typed car paint row",
                    "authenticated paint on an engine owner is rejected");

                CopyDatabase(primary, afterCommit);
                RewriteFixturePaint(afterCommit, sourceCars[0].instanceId, row => row.Replace("\"paintHex\":null,", ""));
                string[] afterCommitPaint = Paints(SqliteStateStore.ReadSelectedSchema5(afterCommit, catalog).LoadedProfile);
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "selected-schema6:after-primary-commit") throw new IOException("S10a injected v6 interruption after primary commit.");
                };
                try { SqliteStateStore.InstallSelectedSchema6(afterCommit, catalog); }
                catch (IOException) { }
                finally { SqliteStateStore.FailureInjection = null; SqliteStateStore.Invalidate(); }
                Check(UserVersion(afterCommit) == SqliteStateStore.SelectedSchema6Version &&
                    File.Exists(afterCommit + SqliteStateStore.SelectedSchema6HandoffSuffix),
                    "post-commit interruption leaves committed v6 fenced by its marker");
                Reject(() => SqliteStateStore.WriteCheckpoint(afterCommit, "unexpected", "{}"), "migration has not finished",
                    "retained schema 6 handoff blocks a pending checkpoint write");

                void CopyMarkedSave(string target)
                {
                    CopyDatabase(afterCommit, target);
                    File.Copy(afterCommit + SqliteStateStore.SelectedSchema6HandoffSuffix, target + SqliteStateStore.SelectedSchema6HandoffSuffix);
                    File.Copy(afterCommit + SqliteStateStore.SelectedSchema6CandidateSuffix, target + SqliteStateStore.SelectedSchema6CandidateSuffix);
                }
                foreach (var unsupported in new[]
                {
                    (Folder: "marked-future", Pragma: "PRAGMA user_version=999", Reason: "future schema"),
                    (Folder: "marked-foreign", Pragma: "PRAGMA application_id=1", Reason: "unknown application format")
                })
                {
                    string target = Path.Combine(output, unsupported.Folder, slotFile);
                    CopyMarkedSave(target);
                    using (var db = new SqliteNative(target)) db.Exec(unsupported.Pragma);
                    string before = HashFile(target);
                    Reject(() => SqliteStateStore.InstallSelectedSchema6(target, catalog), unsupported.Reason,
                        unsupported.Folder + " refuses replacement by the handoff candidate");
                    Check(HashFile(target) == before && File.Exists(target + SqliteStateStore.SelectedSchema6HandoffSuffix),
                        unsupported.Folder + " leaves the primary and pending marker intact");
                }

                string advanced = Path.Combine(output, "advanced-backup", slotFile);
                CopyMarkedSave(advanced);
                File.WriteAllText(advanced, "damaged primary", Utf8);
                CopyDatabase(active, advanced + ".bak");
                string advancedBackup = HashFile(advanced + ".bak");
                Reject(() => SqliteStateStore.InstallSelectedSchema6(advanced, catalog), "advanced recovery copy",
                    "stale handoff stops before restoring its candidate when a newer backup exists");
                Check(File.ReadAllText(advanced, Utf8) == "damaged primary" && HashFile(advanced + ".bak") == advancedBackup,
                    "newer backup and displaced primary evidence remain untouched");

                string advancedDamaged = Path.Combine(output, "advanced-damaged", slotFile);
                Directory.CreateDirectory(Path.GetDirectoryName(advancedDamaged));
                CopyDatabase(active, advancedDamaged);
                File.Copy(afterCommit + SqliteStateStore.SelectedSchema6HandoffSuffix, advancedDamaged + SqliteStateStore.SelectedSchema6HandoffSuffix);
                File.Copy(afterCommit + SqliteStateStore.SelectedSchema6CandidateSuffix, advancedDamaged + SqliteStateStore.SelectedSchema6CandidateSuffix);
                using (var db = new SqliteNative(advancedDamaged)) db.Exec("DELETE FROM schema_migrations WHERE version=6");
                string damagedBefore = HashFile(advancedDamaged);
                Reject(() => SqliteStateStore.InstallSelectedSchema6(advancedDamaged, catalog), "metadata differs",
                    "a newer readable primary with damaged migration history fences the older candidate");
                Check(HashFile(advancedDamaged) == damagedBefore, "advanced damaged primary stays byte-identical");

                var completed = SqliteStateStore.InstallSelectedSchema6(afterCommit, catalog);
                Check(completed.LoadedProfile != null && Paints(completed.LoadedProfile).SequenceEqual(afterCommitPaint) &&
                    !File.Exists(afterCommit + SqliteStateStore.SelectedSchema6HandoffSuffix),
                    "post-commit retry preserves the effective value of an absent v5 paint field and completes handoff cleanup");
                Integrity(afterCommit, "post-commit resumed primary");

                CopyDatabase(primary, future);
                using (var db = new SqliteNative(future)) db.Exec("PRAGMA user_version=999");
                byte[] futureBytes = File.ReadAllBytes(future);
                Reject(() => SqliteStateStore.InstallSelectedSchema6(future, catalog), "future schema", "direct future schema refusal");
                Check(File.ReadAllBytes(future).SequenceEqual(futureBytes) &&
                    !File.Exists(future + SqliteStateStore.SelectedSchema6HandoffSuffix),
                    "unknown future schema is fenced without mutation or a migration marker");

                // A fresh direct-v6 bootstrap and reset generation use the same writer dispatcher.
                var freshProfile = PlayerProfile.NewGame(DateTime.UtcNow.Ticks);
                MechanicsOwnership.Ensure(freshProfile, catalog);
                var freshSnapshot = SqliteStateStore.CaptureSchema4Legacy(freshProfile, Application.version, null,
                    SqliteStateStore.SelectedSchema6Version);
                string fresh = Path.Combine(output, "fresh", "save-s10a_fresh.v4.sqlite3");
                Directory.CreateDirectory(Path.GetDirectoryName(fresh));
                SqliteStateStore.WriteSelectedSchema4(fresh, freshSnapshot);
                Check(UserVersion(fresh) == SqliteStateStore.SelectedSchema6Version,
                    "fresh selected save is created directly in schema 6");
                Integrity(fresh, "fresh schema-6 save");
                long generation = long.Parse(Meta(fresh, "reset_generation"), CultureInfo.InvariantCulture);
                var openedFresh = SqliteStateStore.ReadSelectedSchema6(fresh, catalog);
                var resetProfile = openedFresh.LoadedProfile.RestartKeepingPreferences(DateTime.UtcNow.Ticks);
                resetProfile.storageCommit = openedFresh.Commit;
                MechanicsOwnership.Ensure(resetProfile, catalog);
                var resetSnapshot = SqliteStateStore.CaptureSchema4Legacy(resetProfile, Application.version, null,
                    SqliteStateStore.SelectedSchema6Version);
                SqliteStateStore.WriteSelectedSchema4(fresh, resetSnapshot, true);
                Check(UserVersion(fresh) == SqliteStateStore.SelectedSchema6Version &&
                    long.Parse(Meta(fresh, "reset_generation"), CultureInfo.InvariantCulture) > generation,
                    "selected reset remains in schema 6 and advances its generation fence");
                Integrity(fresh, "reset schema-6 save");
                string regressed = Path.Combine(output, "regressed", slotFile);
                CopyDatabase(primary, regressed);
                CopyDatabase(fresh, regressed + ".bak");
                File.Copy(fresh + SqliteStateStore.SelectedSchema6AuthoritySuffix, regressed + SqliteStateStore.SelectedSchema6AuthoritySuffix);
                File.Copy(fresh + ".reset-generation", regressed + ".reset-generation");
                Reject(() => SqliteStateStore.ReadPrimaryForControlledRecovery(regressed, catalog), "established save authority",
                    "retained command recovery refuses to decode the regressed v5 primary");
                Reject(() => SqliteStateStore.WriteCheckpoint(regressed, "unexpected", "{}"), "established save authority",
                    "pending checkpoint refuses to write to the regressed v5 primary");
                var restoredReset = SqliteStateStore.ReadSelectedSchema4(regressed, catalog);
                Check(restoredReset.LoadedProfile.cars.Count == 0 && restoredReset.Generation > generation && UserVersion(regressed) == 6,
                    "ordinary load restores the newer v6 backup and retains the committed reset");

                foreach (string rawCars in new[] { "[{\"paintHex\":\"hidden\"}]", "{\"$draglabRows\":\"$/aliased-cars\"}" })
                    Reject(() => Schema4ColdProjection.VerifyNoCarPaint(new[] { new StateRows.Row { path = "$", key = "cars", json = rawCars } }),
                        "canonical cold cars collection", "typed paint rejects an alternative source of cold car data");
                Check(HashFile(predecessor) == sourceHash, "provided predecessor fixture remains byte-identical");
                report.AppendLine("S10a schema-6 paint migration RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture));
                Debug.Log("S10a schema-6 paint migration RESULT PASS count=" + checks + " / " + output);
            }
            catch (Exception error)
            {
                report.AppendLine("S10a schema-6 paint migration RESULT FAIL count=" + checks.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                ProfileStore.VerificationPath = priorVerification;
                File.WriteAllText(resultPath, report.ToString(), Utf8);
            }
        }
    }
}
#endif
