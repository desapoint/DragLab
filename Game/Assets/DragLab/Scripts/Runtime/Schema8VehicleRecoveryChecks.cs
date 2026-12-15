#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Disposable recovery checks for an established schema-8 selected save.</summary>
    public static class Schema8VehicleRecoveryChecks
    {
        const string RunFlag = "--draglab-s10c-schema8-recovery-run";
        const string SourceFlag = "--draglab-s10c-schema8-recovery-source";
        const string Prefix = "schema8-recovery-";
        const string AuthoritySuffix = ".schema-8-authority";
        const string RecoverySuffix = ".schema-8-recovery";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static StringBuilder report;
        static int checks;

        static void Check(bool pass, string label)
        {
            if (!pass) throw new InvalidDataException("Schema-8 selected recovery: " + label);
            checks++;
            report.AppendLine("PASS " + label);
        }

        static void Reject(Action action, string label, bool injectedInterruption = false)
        {
            try { action(); }
            catch (Exception error) when (error is InvalidDataException || error is NotSupportedException ||
                injectedInterruption && error is IOException && error.Message.StartsWith("recovery interruption at ", StringComparison.Ordinal))
            {
                Check(true, label + " is rejected");
                return;
            }
            throw new InvalidDataException("Expected recovery refusal: " + label);
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Schema-8 recovery checks require a batch Editor outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            string run = Argument(args, RunFlag), source = Path.GetFullPath(Argument(args, SourceFlag));
            if (!run.StartsWith(Prefix, StringComparison.Ordinal) || run.Length <= Prefix.Length || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique " + RunFlag + " " + Prefix + "<id>.");
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source) || !source.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Provide the exact self-contained authenticated schema-8 backup with " + SourceFlag + ".");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string reportRoot = Path.GetFullPath(Path.Combine(root, "reports/save-refactor/S10C"));
            string output = Path.GetFullPath(Path.Combine(reportRoot, run));
            if (!output.StartsWith(reportRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Recovery output escaped reports/save-refactor/S10C.");
            if (Directory.Exists(output)) throw new IOException("Refusing to reuse an existing schema-8 recovery run.");
            Directory.CreateDirectory(output);
            report = new StringBuilder();
            checks = 0;
            report.AppendLine("S10C_SCHEMA8_SELECTED_RECOVERY_V1");
            report.AppendLine("source=" + source);
            report.AppendLine("source-sha256=" + HashFile(source));
            report.AppendLine("Unity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version);
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                var catalog = MechanicsTransactions.Catalog();
                var sourceSave = SqliteStateStore.ReadSelectedSchema8(source, catalog);
                Check(sourceSave.LoadedProfile != null && sourceSave.Commit > 0,
                    "Pinned source is a populated authenticated schema-8 save");
                var auxiliary = ReadAuxiliaryRows(source);
                Check(auxiliary.All(rows => rows.Length > 0), "Pinned source has pending work and paired operation, economy, and refill receipts");
                CheckHealthyAndIdempotent(source, output, catalog, sourceSave);
                CheckMissingAndDamagedPrimary(source, output, catalog, sourceSave);
                string rowDamage = CasePath(output, "damaged-rows"); PrepareFamily(source, rowDamage);
                using (var db = new SqliteNative(rowDamage, create: false)) db.Exec("DELETE FROM record_integrity");
                byte[] damagedRows = File.ReadAllBytes(rowDamage);
                var restored = SqliteStateStore.RecoverSelectedSchema8(rowDamage, rowDamage + ".bak", catalog);
                CheckSame(sourceSave, restored, "Primary with damaged row authentication is restored");
                using (var db = new SqliteNative(rowDamage, true, create: false))
                    Check(db.Scalar("PRAGMA quick_check") == "ok", "Restored SQLite integrity passes quick_check");
                Check(ReadAuxiliaryRows(rowDamage).Zip(auxiliary, (actual, expected) => actual.SequenceEqual(expected)).All(equal => equal),
                    "Recovered pending checkpoint and all three receipt rows match the trusted source exactly");
                Check(Directory.GetFiles(Path.GetDirectoryName(rowDamage), Path.GetFileName(rowDamage) + ".corrupt-*")
                    .Any(file => File.ReadAllBytes(file).SequenceEqual(damagedRows)), "Damaged authenticated database is archived exactly");
                CheckInterruptionRecovery(source, output, catalog, sourceSave);
                CheckAuthorityGuards(source, output, catalog, sourceSave);
                report.AppendLine("RESULT PASS checks=" + checks.ToString(CultureInfo.InvariantCulture));
                Debug.Log("Schema-8 selected recovery passed: " + output);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT FAIL checks=" + checks.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(Path.Combine(output, "verification.txt"), report.ToString(), Utf8); }
        }

        static string[][] ReadAuxiliaryRows(string source)
        {
            using var db = new SqliteNative(source, true, create: false);
            return new[] { "pending_checkpoints", "operation_receipts", "economy_receipts", "fluid_refill_results" }
                .Select(table => db.Query("SELECT * FROM " + table).Single()).ToArray();
        }

        static void CheckHealthyAndIdempotent(string source, string output, MechanicalCatalog catalog, SqliteStateLoadResult expected)
        {
            string path = CasePath(output, "healthy-idempotent"); PrepareFamily(source, path);
            byte[] original = File.ReadAllBytes(path), backup = File.ReadAllBytes(path + ".bak");
            File.WriteAllText(path + AuthoritySuffix, "8", Utf8);
            var recovered = SqliteStateStore.RecoverSelectedSchema8(path, path + ".bak", catalog);
            CheckSame(expected, recovered, "Healthy selected primary is accepted");
            Check(File.ReadAllBytes(path).SequenceEqual(original) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup),
                "Healthy recovery leaves exact main and backup bytes unchanged");
            Check(!File.Exists(path + RecoverySuffix), "Healthy load creates no recovery intent");
            var again = SqliteStateStore.RecoverSelectedSchema8(path, path + ".bak", catalog);
            CheckSame(expected, again, "Healthy recovery is idempotent");
            Check(File.ReadAllBytes(path).SequenceEqual(original) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup),
                "Repeated healthy recovery leaves both authorities unchanged");
        }

        static void CheckMissingAndDamagedPrimary(string source, string output, MechanicalCatalog catalog, SqliteStateLoadResult expected)
        {
            string missing = CasePath(output, "missing-primary"); PrepareFamily(source, missing);
            File.Delete(missing);
            var restored = SqliteStateStore.RecoverSelectedSchema8(missing, missing + ".bak", catalog);
            CheckSame(expected, restored, "Missing primary is restored from exact authorized backup");
            Check(File.Exists(missing) && SqliteStateStore.ReadSelectedSchema8(missing, catalog).Commit == expected.Commit,
                "Missing-primary recovery publishes a readable selected database");

            string damaged = CasePath(output, "damaged-primary"); PrepareFamily(source, damaged);
            var damagedBytes = Encoding.ASCII.GetBytes("not a sqlite database; preserve me\0\xff");
            File.WriteAllBytes(damaged, damagedBytes);
            var expectedHashes = SeedFamily(damaged, damagedBytes);
            restored = SqliteStateStore.RecoverSelectedSchema8(damaged, damaged + ".bak", catalog);
            CheckSame(expected, restored, "Damaged primary is restored from exact authorized backup");
            CheckArchiveHashes(damaged, expectedHashes, "Corrupt main and every sidecar are archived byte-for-byte");
        }

        static void CheckInterruptionRecovery(string source, string output, MechanicalCatalog catalog, SqliteStateLoadResult expected)
        {
            foreach (string hook in new[] { "selected-schema8:recovery-intent-durable", "recovery-sidecars-archived",
                "recovery-main-archived", "candidate-restored", "recovery-before-retire" })
            {
                string name = hook.Substring(hook.LastIndexOf(':') + 1).Replace('-', '_');
                string path = CasePath(output, "interrupt-" + name); PrepareFamily(source, path);
                byte[] corrupt = Encoding.ASCII.GetBytes("interrupted recovery bytes " + hook);
                File.WriteAllBytes(path, corrupt);
                var hashes = SeedFamily(path, corrupt);
                var prior = SqliteStateStore.FailureInjection;
                bool reached = false;
                try
                {
                    SqliteStateStore.FailureInjection = step =>
                    {
                        if (step != hook) return;
                        reached = true;
                        throw new IOException("recovery interruption at " + hook);
                    };
                    Reject(() => SqliteStateStore.RecoverSelectedSchema8(path, path + ".bak", catalog),
                        "Injected interruption at " + hook, injectedInterruption: true);
                }
                finally { SqliteStateStore.FailureInjection = prior; }
                Check(reached, "Recovery hook runs at " + hook);
                Check(File.Exists(path + RecoverySuffix), "Interruption leaves the durable intent at " + hook);
                if (hook == "selected-schema8:recovery-intent-durable")
                {
                    using (var db = new SqliteNative(path + ".bak", create: false))
                        db.Exec("UPDATE pending_checkpoints SET payload=payload||' '");
                    GuardPrepared(catalog, path, "Pending backup substitution is fenced after authorization");
                    File.Copy(source, path + ".bak", true);
                }
                if (hook == "recovery-main-archived")
                    Check(!File.Exists(path), "Interrupted main quarantine leaves the primary name available for resume");
                CheckSame(expected, SqliteStateStore.InstallSelectedSchema8(path, catalog), "Install dispatch completes " + hook);
                Check(!File.Exists(path + RecoverySuffix), "Completed restore retires the recovery intent at " + hook);
                CheckArchiveHashes(path, hashes, "Interrupted recovery retains exact quarantined bytes at " + hook);
            }
        }

        static void CheckAuthorityGuards(string source, string output, MechanicalCatalog catalog, SqliteStateLoadResult expected)
        {
            Guard(source, output, catalog, "future-primary", path => MarkVersion(path, 9), "Future primary is untouched");
            Guard(source, output, catalog, "future-primary-damaged-magic", path =>
            {
                MarkVersion(path, 9);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Write);
                file.WriteByte(0);
            }, "Future primary with damaged magic is untouched");
            Guard(source, output, catalog, "future-backup", path => MarkVersion(path + ".bak", 9), "Future backup is untouched");
            Guard(source, output, catalog, "wrong-version-primary", path => MarkVersion(path, 7), "Wrong-version primary is untouched");
            Guard(source, output, catalog, "wrong-version-backup", path => MarkVersion(path + ".bak", 7), "Wrong-version backup is untouched");

            string futureWal = CasePath(output, "future-primary-wal"); PrepareFamily(source, futureWal);
            using (var db = new SqliteNative(futureWal, create: false))
            {
                db.Exec("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; PRAGMA user_version=9");
                Check(File.Exists(futureWal + "-wal") && File.Exists(futureWal + "-shm"), "Future revision is committed in WAL");
                GuardPrepared(catalog, futureWal, "Future WAL primary is untouched");
            }

            string floor = CasePath(output, "below-reset-floor"); PrepareFamily(source, floor);
            File.WriteAllText(floor + ".reset-generation", (expected.Generation + 1).ToString(CultureInfo.InvariantCulture), Utf8);
            GuardPrepared(catalog, floor, "Below-floor primary and backup are untouched");
            Guard(source, output, catalog, "invalid-reset-floor",
                path => File.WriteAllText(path + ".reset-generation", "-1", Utf8), "Malformed reset floor is untouched");
            Guard(source, output, catalog, "invalid-reset-intent",
                path => File.WriteAllText(path + ".reset-intent", "1", Utf8), "Malformed reset intent is untouched");

            string divergent = CasePath(output, "divergent-same-commit"); PrepareFamily(source, divergent);
            string branchA = Path.Combine(Path.GetDirectoryName(divergent), "verified-branch-a.sqlite3");
            string branchB = Path.Combine(Path.GetDirectoryName(divergent), "verified-branch-b.sqlite3");
            CreateVerifiedBranch(source, branchA, catalog, "Authenticated branch A");
            CreateVerifiedBranch(source, branchB, catalog, "Authenticated branch B");
            var a = SqliteStateStore.ReadSelectedSchema8(branchA, catalog);
            var b = SqliteStateStore.ReadSelectedSchema8(branchB, catalog);
            Check(a.Commit == b.Commit && a.Generation == b.Generation && a.LoadedProfile.SelectedCar.customName != b.LoadedProfile.SelectedCar.customName,
                "Backup conflict fixtures are both authenticated, same-commit divergent schema-8 saves");
            File.Copy(branchA, divergent, true);
            File.Copy(branchB, divergent + ".bak", true);
            GuardPrepared(catalog, divergent, "Divergent verified same-commit backup is untouched");
            File.Copy(source, divergent + ".bak", true);
            using (var db = new SqliteNative(divergent, create: false)) db.Exec("DELETE FROM record_integrity");
            GuardPrepared(catalog, divergent, "Older current-format backup cannot replace a damaged newer primary");
            using (var db = new SqliteNative(divergent, create: false)) db.Exec("DELETE FROM state_meta WHERE name='records_digest'");
            GuardPrepared(catalog, divergent, "Older backup remains fenced when the newer primary loses its digest");

            Guard(source, output, catalog, "missing-same-commit-identity", path =>
            {
                using var db = new SqliteNative(path, create: false);
                db.Exec("DELETE FROM state_meta WHERE name='records_digest'");
            }, "Same-commit backup cannot replace an unproven primary identity");

            string pending = CasePath(output, "divergent-pending"); PrepareFamily(source, pending);
            using (var db = new SqliteNative(pending, create: false))
                db.Exec("UPDATE pending_checkpoints SET payload=payload||' '; DELETE FROM record_integrity");
            GuardPrepared(catalog, pending, "Conflicting pending work cannot be replaced by a same-commit backup");

            string cleared = CasePath(output, "cleared-pending"); PrepareFamily(source, cleared);
            using (var db = new SqliteNative(cleared, create: false))
                db.Exec("DELETE FROM pending_checkpoints; DELETE FROM record_integrity");
            GuardPrepared(catalog, cleared, "Same-commit restore cannot revive cleared pending work");

            string incompatible = CasePath(output, "incompatible-logical-contract"); PrepareFamily(source, incompatible);
            using (var db = new SqliteNative(incompatible + ".bak", create: false))
                db.Exec("UPDATE state_meta SET value='" + (MechanicsOwnership.SaveVersion + 1).ToString(CultureInfo.InvariantCulture) +
                    "' WHERE name='profile_contract'");
            GuardPrepared(catalog, incompatible, "Backup with incompatible logical contract is untouched");
        }

        static void Guard(string source, string output, MechanicalCatalog catalog, string name, Action<string> mutate, string label)
        {
            string path = CasePath(output, name); PrepareFamily(source, path); mutate(path); GuardPrepared(catalog, path, label);
        }

        static void GuardPrepared(MechanicalCatalog catalog, string path, string label)
        {
            var paths = FamilyPaths(path);
            var hashes = paths.ToDictionary(value => value, value => File.Exists(value) ? HashFile(value) : "<absent>", StringComparer.Ordinal);
            Reject(() => SqliteStateStore.RecoverSelectedSchema8(path, path + ".bak", catalog), label);
            Check(hashes.All(pair => (File.Exists(pair.Key) ? HashFile(pair.Key) : "<absent>") == pair.Value),
                label + " preserves every present recovery input byte-for-byte");
        }

        static string[] SeedFamily(string path, byte[] main)
        {
            File.WriteAllBytes(path, main);
            string[] suffixes = { "-wal", "-shm", "-journal" };
            var hashes = new string[suffixes.Length + 1];
            hashes[0] = HashBytes(main);
            for (int i = 0; i < suffixes.Length; i++)
            {
                byte[] bytes = Encoding.ASCII.GetBytes("synthetic sidecar " + suffixes[i] + "\0" + i.ToString(CultureInfo.InvariantCulture));
                File.WriteAllBytes(path + suffixes[i], bytes);
                hashes[i + 1] = HashBytes(bytes);
            }
            return hashes;
        }

        static void CheckArchiveHashes(string path, string[] expected, string label)
        {
            string archivedMain = Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + ".corrupt-*")
                .FirstOrDefault(candidate => !candidate.EndsWith("-wal", StringComparison.Ordinal) &&
                    !candidate.EndsWith("-shm", StringComparison.Ordinal) && !candidate.EndsWith("-journal", StringComparison.Ordinal));
            Check(archivedMain != null && HashFile(archivedMain) == expected[0] &&
                HashFile(archivedMain + "-wal") == expected[1] && HashFile(archivedMain + "-shm") == expected[2] &&
                HashFile(archivedMain + "-journal") == expected[3], label);
        }

        static string CasePath(string output, string name)
        {
            string directory = Path.Combine(output, name); Directory.CreateDirectory(directory);
            return Path.Combine(directory, "save-slot-1.v4.sqlite3");
        }

        static void PrepareFamily(string source, string path)
        {
            File.Copy(source, path, true);
            File.Copy(source, path + ".bak", true);
            File.WriteAllText(path + AuthoritySuffix, "8", Utf8);
        }

        static string[] FamilyPaths(string path) => new[] { path, path + "-wal", path + "-shm", path + "-journal",
            path + ".bak", path + AuthoritySuffix, path + RecoverySuffix, path + ".reset-generation", path + ".reset-intent" };

        static void MarkVersion(string path, int version)
        {
            using (var db = new SqliteNative(path, create: false)) db.Exec("PRAGMA user_version=" + version.ToString(CultureInfo.InvariantCulture));
        }

        static void CreateVerifiedBranch(string source, string destination, MechanicalCatalog catalog, string name)
        {
            File.Copy(source, destination, true);
            var profile = SqliteStateStore.ReadSelectedSchema8(destination, catalog).LoadedProfile;
            if (profile.SelectedCar == null) throw new InvalidDataException("Divergent branch fixture requires an owned car.");
            profile.SelectedCar.customName = name;
            profile.revision++;
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null,
                SqliteStateStore.SelectedSchema8Version);
            SqliteStateStore.WriteSchema8Candidate(destination, snapshot);
            SqliteStateStore.DrainBackups();
        }

        static void CheckSame(SqliteStateLoadResult expected, SqliteStateLoadResult actual, string label)
            => Check(actual != null && actual.Commit == expected.Commit && actual.Generation == expected.Generation &&
                actual.LoadedProfile != null && actual.LoadedProfile.revision == expected.LoadedProfile.revision,
                label + " preserves authenticated commit, generation, and profile revision");

        static string HashFile(string path)
        {
            using (var sha = SHA256.Create()) using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static string HashBytes(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty;
        }
    }
}
#endif
