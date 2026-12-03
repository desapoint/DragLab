#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Production selected-slot activation checks for schema 4.</summary>
    public static class Schema4SelectedSlotChecks
    {
        static int count;
        static StringBuilder report;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S07 selected-slot check failed: " + label);
            count++;
            report.AppendLine("PASS " + label);
        }

        static string Meta(string path, string name)
        {
            using (var db = new SqliteNative(path, true))
                return db.Scalar("SELECT value FROM state_meta WHERE name=?", name);
        }

        static string JournalMode(string path)
        {
            using (var db = new SqliteNative(path, true)) return db.Scalar("PRAGMA journal_mode");
        }

        static string Sha256(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var input = File.OpenRead(path))
                return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static bool CompletePending(PlayerProfile profile, Task<ProfileStore.ValidatedSaveResult> task)
        {
            if (task == null) return false;
            try
            {
                if (!task.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Pending schema 4 write exceeded its bounded wait.");
                ProfileStore.CompleteValidatedSave(profile, task);
                return true;
            }
            catch (AggregateException) { }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (InvalidOperationException) { }
            try { ProfileStore.CompleteValidatedSave(profile, task); }
            catch (Exception) { }
            return false;
        }

        static PlayerProfile Reload(MechanicalCatalog catalog)
        {
            SqliteStateStore.Invalidate();
            var profile = ProfileStore.Load();
            profile.catalog = catalog;
            return profile;
        }

        public static void Run(string folder)
        {
            if (string.IsNullOrEmpty(folder)) throw new ArgumentException("An isolated output folder is required.", nameof(folder));
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
            string resultPath = Path.Combine(folder, "schema4-selected-slot-checks.txt");
            if (File.Exists(resultPath)) throw new IOException("Selected-slot report already exists; use an empty run folder.");

            string oldVerificationPath = ProfileStore.VerificationPath;
            string slot = "s07_selected_schema4";
            string legacyPath = Path.Combine(folder, "save-" + slot + ".sqlite3");
            string schema4Path = Path.Combine(folder, "save-" + slot + ".v4.sqlite3");
            string preferencePath = Path.Combine(folder, "driving-settings.json");
            count = 0;
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + Environment.NewLine);
            SqliteStateStore.FailureInjection = null;
            ProfileStore.UseSlot(slot);
            try
            {
                var catalog = MechanicsTransactions.Catalog();
                ProfileStore.VerificationPath = legacyPath;
                var legacy = ProfileStore.Load();
                legacy.catalog = catalog;
                Check(File.Exists(legacyPath), "historical SQLite path creates a legacy-format fixture");
                Check(ProfileStore.TrySave(legacy), "legacy-format baseline save succeeds");
                SqliteStateStore.DrainBackups();
                string legacyHash = Sha256(legacyPath);

                legacy.difficulty = 2;
                DrivingPreferences.SaveIfChanged(legacy);
                string preferenceBytes = File.ReadAllText(preferencePath, Encoding.UTF8);

                ProfileStore.VerificationPath = schema4Path;
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "selected-schema4:before-publish") throw new IOException("S07 fresh publication failure injection");
                };
                try { ProfileStore.Load(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
                SqliteStateStore.FailureInjection = null;
                Check(!File.Exists(schema4Path) && !File.Exists(schema4Path + ".bak"),
                    "fresh schema 4 creation failure before publish leaves no live database or recovery copy");

                var current = ProfileStore.Load();
                current.catalog = catalog;
                Check(File.Exists(schema4Path) && Meta(schema4Path, "commit_id") != null,
                    "selected v4 slot creates a real committed schema 4 database");
                Check(JournalMode(schema4Path) == "wal" && JournalMode(schema4Path + ".bak") == "delete",
                    "current primary uses WAL and the initial recovery copy is self-contained");
                Check(File.Exists(preferencePath) && File.ReadAllText(preferencePath, Encoding.UTF8) == preferenceBytes && current.difficulty == 2,
                    "selected schema 4 slot shares its separate driving preferences");
                Check(Sha256(legacyPath) == legacyHash, "schema 4 creation leaves the historical profile database byte-identical");
                Check(SqliteStateStore.ReadSchema4(schema4Path, catalog).LoadedProfile.cash == current.cash,
                    "strict schema 4 read returns the selected profile");
                var exported = JsonUtility.FromJson<PlayerProfile>(ProfileSaveCodec.ReadJson(schema4Path));
                Check(exported.cash == current.cash && exported.difficulty == current.difficulty,
                    "explicit JSON export materializes current state and separate preferences");

                bool secondConnectionRefused = false;
                try
                {
                    using var competing = new SqliteNative(Path.Combine(folder, ProfileStore.SelectedStorageLeaseName));
                    competing.Exec("PRAGMA busy_timeout=1");
                    competing.Exec("BEGIN EXCLUSIVE");
                }
                catch (IOException) { secondConnectionRefused = true; }
                Check(secondConnectionRefused, "another connection cannot acquire the selected storage directory");

                int durableCash = current.cash;
                current.cash = checked(durableCash + 17);
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "before-commit") throw new IOException("S07 immediate save failure injection");
                };
                bool immediateFailure = !ProfileStore.TrySave(current);
                SqliteStateStore.FailureInjection = null;
                current = Reload(catalog);
                Check(immediateFailure && current.cash == durableCash,
                    "failed immediate selected-slot save publishes no candidate state");

                current.cash = checked(durableCash + 23);
                Check(ProfileStore.TrySave(current), "immediate selected-slot schema 4 save succeeds");
                var reopened = Reload(catalog);
                Check(reopened.cash == durableCash + 23 && SqliteStateStore.ReadSchema4(schema4Path, catalog).LoadedProfile.cash == reopened.cash,
                    "immediate save reopens with exact committed values");

                var pendingFailure = Reload(catalog);
                int beforePendingFailure = pendingFailure.cash;
                pendingFailure.cash = checked(beforePendingFailure + 31);
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "before-commit") throw new IOException("S07 pending save failure injection");
                };
                Task<ProfileStore.ValidatedSaveResult> pending = ProfileStore.BeginValidatedSave(pendingFailure);
                bool pendingFailureCommitted = CompletePending(pendingFailure, pending);
                SqliteStateStore.FailureInjection = null;
                var afterPendingFailure = Reload(catalog);
                Check(!pendingFailureCommitted && afterPendingFailure.cash == beforePendingFailure,
                    "failed pending selected-slot save retains durable state");

                var pendingSuccess = Reload(catalog);
                int pendingCash = checked(pendingSuccess.cash + 37);
                pendingSuccess.cash = pendingCash;
                pending = ProfileStore.BeginValidatedSave(pendingSuccess);
                bool pendingCommitted = CompletePending(pendingSuccess, pending);
                var afterPendingSuccess = Reload(catalog);
                Check(pendingCommitted && afterPendingSuccess.cash == pendingCash &&
                    SqliteStateStore.ReadSchema4(schema4Path, catalog).LoadedProfile.cash == pendingCash,
                    "successful pending selected-slot save publishes and reopens its exact result");

                string generationBeforeResetText = Meta(schema4Path, "reset_generation");
                long generationBeforeReset = long.Parse(generationBeforeResetText, CultureInfo.InvariantCulture);
                string settingsBeforeReset = File.ReadAllText(preferencePath, Encoding.UTF8);
                SqliteStateStore.DrainBackups();
                byte[] primaryBeforeReset = File.ReadAllBytes(schema4Path);
                string resetIntent = schema4Path + ".reset-intent";
                string intentValue = (generationBeforeReset + 1).ToString(CultureInfo.InvariantCulture) + "|" +
                    Meta(schema4Path, "commit_id");
                File.WriteAllText(resetIntent, intentValue, new UTF8Encoding(false));
                File.WriteAllText(schema4Path, "damaged primary during reset", new UTF8Encoding(false));
                Reload(catalog);
                Check(ProfileStore.ResetRequired && File.ReadAllText(resetIntent, Encoding.UTF8) == intentValue &&
                    !SqliteStateStore.IsDatabase(schema4Path),
                    "an older backup cannot settle a reset intent or replace the damaged primary");
                File.WriteAllBytes(schema4Path, primaryBeforeReset);
                afterPendingSuccess = Reload(catalog);
                Check(!ProfileStore.ResetRequired && !File.Exists(resetIntent),
                    "the authentic pre-reset primary can settle its own uncommitted intent");
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "after-reset-intent") throw new IOException("S07 failure after recording the reset intent");
                };
                bool resetRejected = !ProfileStore.TryReset(afterPendingSuccess, out var unreset);
                SqliteStateStore.FailureInjection = null;
                var afterResetFailure = Reload(catalog);
                Check(resetRejected && ReferenceEquals(afterPendingSuccess, unreset) && afterResetFailure.cash == pendingCash &&
                    Meta(schema4Path, "reset_generation") == generationBeforeResetText && !File.Exists(schema4Path + ".reset-intent"),
                    "startup reconciles a reset intent whose transaction did not commit");
                afterPendingSuccess = afterResetFailure;
                Check(ProfileStore.TryReset(afterPendingSuccess, out var reset), "ordinary schema 4 reset commits");
                Check(long.Parse(Meta(schema4Path, "reset_generation"), CultureInfo.InvariantCulture) > generationBeforeReset &&
                    reset.cars.Count == 0 && reset.parts.Count == 0,
                    "ordinary reset advances generation and clears progression");
                Check(File.ReadAllText(preferencePath, Encoding.UTF8) == settingsBeforeReset,
                    "ordinary schema 4 reset preserves separate settings exactly");

                long committedReset = reset.storageCommit;
                File.WriteAllBytes(schema4Path, primaryBeforeReset);
                reset = Reload(catalog);
                Check(!ProfileStore.ResetRequired && reset.storageCommit == committedReset &&
                    Meta(schema4Path, "reset_generation") != generationBeforeResetText,
                    "a stale primary can recover only from a backup at the committed reset generation");

                reset.cash = checked(reset.cash + 41);
                Check(ProfileStore.TrySave(reset), "post-reset schema 4 save produces a recoverable current commit");
                SqliteStateStore.DrainBackups();
                int expectedBackupCash = SqliteStateStore.ReadSchema4(schema4Path + ".bak", catalog).LoadedProfile.cash;
                File.WriteAllText(schema4Path, "corrupt selected schema 4 primary", new UTF8Encoding(false));
                var recovered = Reload(catalog);
                Check(recovered.cash == expectedBackupCash,
                    "corrupt selected primary is recovered from its authenticated backup");
                Check(SqliteStateStore.ReadSchema4(schema4Path, catalog).LoadedProfile.cash == recovered.cash,
                    "backup recovery republishes a strict schema 4 primary");
                Check(JournalMode(schema4Path) == "wal", "backup recovery restores the selected primary in WAL mode");

                using (var db = new SqliteNative(schema4Path))
                    db.Exec("DELETE FROM state_meta WHERE name='digest_algorithm'");
                recovered = Reload(catalog);
                Check(!ProfileStore.ResetRequired && recovered.cash == expectedBackupCash &&
                    Meta(schema4Path, "digest_algorithm") == "xor-sha256-records-v2",
                    "damaged current-format metadata is restored from the verified backup");

                string futureSource = Path.Combine(folder, "future-source.sqlite3");
                File.Copy(schema4Path + ".bak", futureSource);
                // Clone the files while the writer retains the future commit in WAL.
                // The copied target has no open writer by the time the game opens it.
                using (var futureWriter = new SqliteNative(futureSource))
                {
                    futureWriter.Exec("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; PRAGMA user_version=999");
                    File.Copy(futureSource, schema4Path, true);
                    File.Copy(futureSource + "-wal", schema4Path + "-wal", true);
                    if (File.Exists(schema4Path + "-shm")) File.Delete(schema4Path + "-shm");
                }
                var futureHash = Sha256(schema4Path);
                var futureWalHash = Sha256(schema4Path + "-wal");
                var backupHash = Sha256(schema4Path + ".bak");
                SqliteStateStore.Invalidate();
                var unsupported = ProfileStore.Load();
                Check(ProfileStore.ResetRequired && !ProfileStore.TrySave(unsupported) && !ProfileStore.TryReset(unsupported, out _),
                    "future schema blocks ordinary saves and reset until explicit incompatible reset");
                Check(Sha256(schema4Path) == futureHash && Sha256(schema4Path + ".bak") == backupHash &&
                    Sha256(schema4Path + "-wal") == futureWalHash,
                    "a future WAL is refused without checkpointing, rewriting or replacing the primary");
                string archiveMarker = schema4Path + ProfileStore.IncompatibleResetMarker;
                string interruptedArchive = schema4Path + ".interrupted-archive";
                File.WriteAllText(archiveMarker, ".interrupted-archive", new UTF8Encoding(false));
                File.Move(schema4Path, interruptedArchive);
                ProfileStore.Load();
                Check(ProfileStore.ResetRequired && !File.Exists(schema4Path) && Sha256(schema4Path + ".bak") == backupHash,
                    "an interrupted archive cannot recover from a backup while the primary is absent");
                Check(ProfileStore.TryResetIncompatibleSave(out string resetError),
                    "explicit incompatible reset archives and replaces future schema: " + (resetError ?? "ok"));
                string resetSchema;
                using (var db = new SqliteNative(schema4Path, true)) resetSchema = db.Scalar("PRAGMA user_version");
                Check(File.Exists(schema4Path) && resetSchema == "4", "explicit incompatible reset creates a fresh schema 4 selected database");
                Check(!File.Exists(archiveMarker) && Sha256(interruptedArchive) == futureHash &&
                    File.ReadAllText(preferencePath, Encoding.UTF8) == preferenceBytes,
                    "completed incompatible reset retires its fence and retains the archived future file and preferences");
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                ProfileStore.VerificationPath = oldVerificationPath;
            }

            report.Insert(0, "Assertions: " + count.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
            using (var output = new FileStream(resultPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(output, new UTF8Encoding(false)))
                writer.Write(report.ToString());
        }
    }
}
#endif
