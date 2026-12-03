#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Creates disposable schema-4 scaled checkout seeds from the accepted S06 run.</summary>
    public static class Schema4ScaledSeedBuilder
    {
        const string AcceptedManifestSha256 = "DDB3C9ABED5465435B6B9ACFB45D4BB61F2A02967AA83AFDE5407379276F197A";
        sealed class Workload
        {
            internal string Name;
            internal int Cars, Spares;
            internal string AcceptedPrimary, AcceptedBackup, AcceptedSettings;
        }

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Workload[] Workloads =
        {
            new Workload { Name="1cars-0spares", Cars=1, Spares=0, AcceptedPrimary="2e331f9db9a3e237833eca57786237a3be22e267f7d24b431381b38da5491f7d", AcceptedBackup="c344dc702e4f1e9023a0dbd3b49fe8177d1a1f52073aa154e25b2d9357fa4df2", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="1cars-24spares", Cars=1, Spares=24, AcceptedPrimary="3b0b0939110bcf82c729c1ead38175cae902b008fd90327b1849e83b2d0d84d9", AcceptedBackup="01a793ad2abba2ac4576e6b24f970e7dee709cf5b6a287281af088f587f0e2f8", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="1cars-96spares", Cars=1, Spares=96, AcceptedPrimary="b364e4fbe427fb9ee1984804b60d4069d5fac1f0af27dd6351c294642bdc4328", AcceptedBackup="7d31bc76cf43e141089abdd51637ff8d426399aa0232f33bed9408fd098412b4", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="5cars-0spares", Cars=5, Spares=0, AcceptedPrimary="03b6cc474e593eb3e4d8808afaa9dfececfe09a308fc6fc1312931d418279e49", AcceptedBackup="7c65ed8d8b51c96ab25a871784a71c838efe288507be607b736e549c7ebd27dd", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="5cars-24spares", Cars=5, Spares=24, AcceptedPrimary="68ae3f55ab781090f01c952f05595af13a672c7473d8593f8d1a989bb9be503e", AcceptedBackup="5b586262daf7e50658764b057f39eb7029adefe03eb53f78994ac861b0839f17", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="5cars-96spares", Cars=5, Spares=96, AcceptedPrimary="6afa9975ffda0f3144d21fc2a6a18efc95096a5176a302e247f97a8bdc77c402", AcceptedBackup="db56f62b24c4797bdbc9320f82395dab7d2059d407c8ecfd636b2ce5ff2af96c", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="20cars-0spares", Cars=20, Spares=0, AcceptedPrimary="974e659857472bc25ec3eac2607ab92b9b8692e21e90820953ff44c60c30f565", AcceptedBackup="d70fa4f861121f948a0dc15c093e58136afe56ad61809d3690ec0c2592408181", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="20cars-24spares", Cars=20, Spares=24, AcceptedPrimary="ae19146ac84eb8c5428875cef45578a13487fa9f68e460f59da951b911eba39d", AcceptedBackup="82d30eed85db82a03d036f57c1c36c891ce8cb301c9a86a0b78ec63b96dd9b7e", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" },
            new Workload { Name="20cars-96spares", Cars=20, Spares=96, AcceptedPrimary="fba21a05f83e2ac7ecda253265f9afe5321174cee6da32215a9fcb33baf0d0c2", AcceptedBackup="8b34aca8aa206d0fab05def5dbebf076333440eb386618347c7bdaa9a55433bf", AcceptedSettings="ea68c68b70f8be1aaeec81fe1b385ce99b8501e7aee877eb75f7295a41768a98" }
        };

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !Environment.GetCommandLineArgs().Contains("-batchmode"))
                throw new InvalidOperationException("Run scaled schema-4 seed creation in an isolated batch Editor outside play mode.");

            string[] args = Environment.GetCommandLineArgs();
            string acceptedRun = Argument(args, "--draglab-s07-scaled-seed-input");
            string runName = Argument(args, "--draglab-s07-scaled-seed-run");
            if (Path.GetFileName(runName) != runName || !runName.StartsWith("diagnostic-", StringComparison.Ordinal) ||
                runName.Contains("..") || runName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Seed run must be a fresh diagnostic-* directory name.");

            string project = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string expectedInput = Path.GetFullPath(Path.Combine(project,
                "reports/player-fixtures/s06-scaled-20261201-114838920"));
            string inputRoot = Path.GetFullPath(acceptedRun);
            if (!string.Equals(inputRoot, expectedInput, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Input must be the explicitly accepted S06 scaled run: " + expectedInput);
            string outputRoot = Path.Combine(project, "reports/save-refactor/S07SCALED", runName);
            AssertNoReparse(inputRoot, project);
            AssertNoReparse(outputRoot, project);
            if (Directory.Exists(outputRoot) || File.Exists(outputRoot))
                throw new IOException("Seed output already exists: " + outputRoot);
            Directory.CreateDirectory(outputRoot);

            string oldVerificationPath = ProfileStore.VerificationPath;
            var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(v => v.spec));
            const string manifestHeader = "workload,cars,spares,schema,status,sqliteFile,backupFile,settingsFile,sqliteSha256,backupSha256,settingsSha256,sourceDbPath,sourceDbSha256,sourceDbSidecars,sourceBackupPath,sourceBackupSha256,sourceBackupSidecars,sourceSettingsPath,sourceSettingsSha256,sourceAcceptedManifestSha256,sourceAcceptedPrimarySha256,sourceAcceptedBackupSha256,sourceProvenance,selectedCarId,ownedPartCount,memberCount,cartDefinitionId,cartQuantity,cartHeldUnits,cartExpressUnits,cartQuoteTotal,cartDeliveryFee";
            var manifestRows = new List<string>();
            string manifestPath = Path.Combine(outputRoot, "manifest.csv");
            try
            {
                foreach (var workload in Workloads)
                {
                    manifestRows.Add(BuildOne(project, inputRoot, outputRoot, workload, catalog));
                    File.WriteAllText(manifestPath, manifestHeader + Environment.NewLine +
                        string.Join(Environment.NewLine, manifestRows) + Environment.NewLine, Utf8);
                }
                File.WriteAllText(Path.Combine(outputRoot, "seed-status.txt"),
                    "RESULT PASS workloads=" + Workloads.Length.ToString(CultureInfo.InvariantCulture) +
                    " manifest=" + Path.Combine(outputRoot, "manifest.csv") + Environment.NewLine, Utf8);
                Debug.Log("S07 scaled schema-4 seeds RESULT PASS workloads=" + Workloads.Length + " output=" + outputRoot);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(outputRoot, "seed-status.txt"), "RESULT FAIL" + Environment.NewLine + error + Environment.NewLine, Utf8);
                throw;
            }
            finally
            {
                ProfileStore.VerificationPath = oldVerificationPath;
                RaceCheckpointStore.Drain();
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
            }
        }

        static string BuildOne(string project, string inputRoot, string outputRoot, Workload workload, MechanicalCatalog catalog)
        {
            string sourceDir = Path.Combine(inputRoot, workload.Name, "fixture");
            string source = Path.Combine(sourceDir, "save-slot-1.sqlite3");
            string sourceBackup = source + ".bak";
            string sourceSettings = Path.Combine(sourceDir, "driving-settings.json");
            RequireInput(source); RequireInput(sourceBackup); RequireInput(sourceSettings);
            AssertNoReparse(sourceDir, inputRoot);
            string sourceHash = FileHash(source), sourceBackupHash = FileHash(sourceBackup), settingsHash = FileHash(sourceSettings);
            string sourceSidecars = SidecarFingerprint(source);
            string sourceBackupSidecars = SidecarFingerprint(sourceBackup);
            RequireCheckpointedInput(source);
            RequireCheckpointedInput(sourceBackup);

            string outDir = Path.Combine(outputRoot, workload.Name);
            Directory.CreateDirectory(outDir);
            string target = Path.Combine(outDir, "save-slot-1.v4.sqlite3");
            string targetBackup = target + ".bak";
            string targetSettings = Path.Combine(outDir, "driving-settings.json");
            string sourceBackupCopy = Path.Combine(outDir, "source-v3-backup-check.sqlite3");
            // Even a read-only SQLite connection can update read marks in an
            // existing shared-memory sidecar. Open only the disposable copies.
            File.Copy(source, target);
            File.Copy(sourceBackup, sourceBackupCopy);
            if (FileHash(target) != sourceHash || FileHash(sourceBackupCopy) != sourceBackupHash ||
                SidecarFingerprint(source) != sourceSidecars || SidecarFingerprint(sourceBackup) != sourceBackupSidecars)
                throw new IOException("Checkpointed test source changed while it was being copied: " + workload.Name);

            var sourceState = SqliteStateStore.ReadState(target, materializeLoaded: state => MaterializeV3(state, catalog));
            PlayerProfile sourceProfile = sourceState.LoadedProfile;
            ValidateWorkload(sourceProfile, workload);
            var sourceBackupState = SqliteStateStore.ReadState(sourceBackupCopy, materializeLoaded: state => MaterializeV3(state, catalog));
            ValidateWorkload(sourceBackupState.LoadedProfile, workload);
            if (sourceState.Generation < 0 || sourceState.Commit < 0)
                throw new InvalidDataException(workload.Name + " has invalid schema-3 identity metadata.");

            string ddlPath = Path.GetFullPath(Path.Combine(project, "tools/fixtures/save-refactor-s07/004-checkout-authority.sql"));
            string ddl = File.ReadAllText(ddlPath, Utf8);
            SqliteStateStore.Invalidate();
            var installed = SqliteStateStore.InstallSchema4(target, ddl, catalog);
            if (installed == null || installed.LoadedProfile == null)
                throw new InvalidDataException("Authenticated schema-4 installation did not hydrate " + workload.Name);

            ProfileStore.VerificationPath = target;
            ProfileStore.UseSlot("slot-1");
            SqliteStateStore.Invalidate();
            PlayerProfile profile = ProfileStore.Load();
            ValidateWorkload(profile, workload);
            var selected = profile.SelectedCar;
            if (selected == null || selected.instanceId != profile.selectedOwnedVehicleId || selected.vehicleId != profile.selectedVehicleId)
                throw new InvalidDataException(workload.Name + " selected car identity does not resolve in the loaded schema-4 owner.");
            var offer = FindFittingStock(profile, selected);
            if (offer == null) throw new InvalidDataException(workload.Name + " has no authored fitting stocked offer for a mixed local/express checkout.");
            var shelf = PartsMarket.Stock(profile, offer);
            shelf.units = 1;
            shelf.initialUnits = Math.Max(1, shelf.initialUnits);
            shelf.discovered = true;
            profile.cash = Math.Max(profile.cash, 20000);

            var line = new PartCartLine { action = CartAction.NewSet, definitionId = offer.id, quantity = 2, install = false };
            var lines = new[] { line };
            CartReservations.Capture(profile, selected.instanceId, lines);
            if (!CartReservations.Active(profile) || !CartReservations.Matches(profile, selected.instanceId, lines))
                throw new InvalidDataException(workload.Name + " could not create the normal active cart reservation.");
            int held = profile.inventory.cart.supply.Where(row => row.definitionId == offer.id &&
                row.generation == profile.inventory.market.generation).Sum(row => row.units);
            if (held < 1 || PartsMarket.Stock(profile, offer)?.units < 1)
                throw new InvalidDataException(workload.Name + " fitting shelf row cannot supply both one held and one express unit.");
            if (!ProfileStore.TrySaveValidated(profile))
                throw new IOException("Persisting the payable cart failed for " + workload.Name + ": " + ProfileStore.Status);

            SqliteStateStore.DrainBackups();
            SqliteStateStore.Invalidate();
            PlayerProfile reopened = ProfileStore.Load();
            ValidateWorkload(reopened, workload);
            if (!CartReservations.Active(reopened) || !CartReservations.Matches(reopened, reopened.SelectedCar.instanceId, lines))
                throw new InvalidDataException(workload.Name + " persisted cart reservation did not survive strict reload.");
            long now = Math.Max(RuntimeEntropy.UtcNow.Ticks, reopened.lastEconomyUtcTicks);
            var policy = ValuationPolicy.Defaults();
            var quote = TypedCheckoutQuote.Issue(reopened, lines, now, 300, policy);
            var payment = quote.Accept(reopened, lines, now, policy);
            int localHeld = payment.Supply.Sum(row => row.LocalUnits + row.HeldUnits);
            int express = payment.Supply.Sum(row => row.ExpressUnits);
            if (localHeld < 1 || express < 1 || quote.Terms.NetTotal <= 0 || quote.DeliveryFee <= 0)
                throw new InvalidDataException(workload.Name + " normal checkout quote is not both locally supplied and express payable.");
            var strict = SqliteStateStore.ReadSchema4(target, catalog);
            ValidateWorkload(strict.LoadedProfile, workload);
            if (!CartReservations.Matches(strict.LoadedProfile, strict.LoadedProfile.SelectedCar.instanceId, lines))
                throw new InvalidDataException(workload.Name + " strict schema-4 read lost its payable cart.");

            File.Copy(sourceSettings, targetSettings, true);
            using (var db = new SqliteNative(target, true)) db.Backup(targetBackup);
            if (FileHash(source) != sourceHash || FileHash(sourceBackup) != sourceBackupHash || FileHash(sourceSettings) != settingsHash ||
                SidecarFingerprint(source) != sourceSidecars || SidecarFingerprint(sourceBackup) != sourceBackupSidecars)
                throw new IOException("Accepted input bytes changed while building " + workload.Name);
            string finalSha = FileHash(target), finalBackupSha = FileHash(targetBackup), finalSettingsSha = FileHash(targetSettings);
            string acceptedStatus = sourceHash == workload.AcceptedPrimary && sourceBackupHash == workload.AcceptedBackup && settingsHash == workload.AcceptedSettings
                ? "accepted-byte-match" : "reused-post-run-copy";
            var verifiedBackup = SqliteStateStore.ReadSchema4(targetBackup, catalog);
            ValidateWorkload(verifiedBackup.LoadedProfile, workload);
            if (!CartReservations.Matches(verifiedBackup.LoadedProfile, verifiedBackup.LoadedProfile.SelectedCar.instanceId, lines))
                throw new InvalidDataException(workload.Name + " schema-4 backup does not retain the payable reservation.");
            int parts = strict.LoadedProfile.parts.Count;
            int members = strict.LoadedProfile.parts.Sum(part => part.condition?.elements?.Length ?? 0);
            string[] values = {
                workload.Name, I(workload.Cars), I(workload.Spares), "4", "PASS", "save-slot-1.v4.sqlite3", "save-slot-1.v4.sqlite3.bak", "driving-settings.json",
                finalSha, finalBackupSha, finalSettingsSha, Relative(project, source), sourceHash, sourceSidecars,
                Relative(project, sourceBackup), sourceBackupHash, sourceBackupSidecars, Relative(project, sourceSettings), settingsHash,
                AcceptedManifestSha256, workload.AcceptedPrimary, workload.AcceptedBackup, acceptedStatus,
                strict.LoadedProfile.SelectedCar.instanceId, I(parts), I(members), offer.id, "2", I(localHeld), I(express), I(quote.Terms.NetTotal), I(quote.DeliveryFee)
            };
            return string.Join(",", values.Select(Csv));
        }

        static PlayerProfile MaterializeV3(SqliteStateLoadResult state, MechanicalCatalog catalog)
        {
            if (state == null || string.IsNullOrEmpty(state.LegacyJson) || state.TypedData == null)
                throw new InvalidDataException("Schema-3 fixture did not produce an authenticated typed snapshot.");
            var profile = JsonUtility.FromJson<PlayerProfile>(state.LegacyJson);
            if (profile == null) throw new InvalidDataException("Authenticated schema-3 fixture failed to decode.");
            profile.catalog = catalog;
            profile.storageCommit = state.Commit;
            state.TypedData.ApplyTo(profile);
            LegacyProfileDecoder.ValidateLoadedV12(profile, catalog);
            return profile;
        }

        static void ValidateWorkload(PlayerProfile profile, Workload workload)
        {
            if (profile?.cars == null || profile.parts == null || profile.inventory == null || profile.inventory.market == null ||
                profile.cars.Count != workload.Cars || profile.parts.Count(part => part.location == PartLocation.Inventory) != workload.Spares)
                throw new InvalidDataException(workload.Name + " authenticated profile topology does not match the workload's exact cars/spares counts.");
            if (profile.SelectedCar == null || profile.SelectedCar.instanceId != profile.selectedOwnedVehicleId)
                throw new InvalidDataException(workload.Name + " has no exact selected owned car.");
        }

        static PartDefinition FindFittingStock(PlayerProfile profile, OwnedCar car)
        {
            foreach (var stock in profile.inventory.market.parts ?? new List<NewPartStock>())
            {
                if (stock == null || stock.units < 1 || stock.definitions == null) continue;
                foreach (string id in stock.definitions)
                {
                    var definition = profile.catalog.Find(id);
                    if (definition == null || definition.price < 40 || definition.category == PartCategory.CylinderBlock ||
                        definition.reputationRequired > profile.reputation ||
                        !profile.catalog.Fits(profile.catalog.Spec(car.vehicleId), definition) ||
                        PartsMarket.Count(profile, car, definition) != 1 || PartsMarket.Stock(profile, definition) != stock)
                        continue;
                    return definition;
                }
            }
            return null;
        }

        static string SidecarFingerprint(string path) => string.Join("|", new[] { "-wal", "-shm", "-journal" }
            .Select(suffix => FileHash(path + suffix)));

        static void RequireCheckpointedInput(string path)
        {
            var wal = new FileInfo(path + "-wal");
            if (wal.Exists && wal.Length != 0 || File.Exists(path + "-journal"))
                throw new InvalidDataException("The selected historical test database has uncheckpointed changes: " + path);
        }

        static void AssertNoReparse(string path, string root)
        {
            string current = Path.GetFullPath(path);
            string stop = Path.GetFullPath(root);
            string descendants = stop.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            while (string.Equals(current, stop, StringComparison.OrdinalIgnoreCase) ||
                current.StartsWith(descendants, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Scaled checkout seed paths cannot contain a reparse point: " + current);
                }
                catch (FileNotFoundException) { /* A new output directory may not exist yet. */ }
                catch (DirectoryNotFoundException) { /* Its parents are checked separately. */ }
                if (string.Equals(current, stop, StringComparison.OrdinalIgnoreCase)) return;
                current = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(current)) break;
            }
            throw new IOException("Scaled checkout seed path escapes its permitted directory.");
        }

        static void RequireInput(string path)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new FileNotFoundException("Required non-reparse accepted S06 input is missing.", path);
        }

        static string FileHash(string path)
        {
            if (!File.Exists(path)) return "absent";
            using (var sha = SHA256.Create())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return string.Concat(sha.ComputeHash(file).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                throw new ArgumentException("Missing required argument " + name + ".");
            return args[index + 1];
        }

        static string I(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        static string Csv(string value) => "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";
    }
}
#endif
