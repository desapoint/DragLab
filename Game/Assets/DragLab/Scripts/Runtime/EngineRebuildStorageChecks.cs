using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
#if UNITY_EDITOR
    /// <summary>Verification for the selected-save rebuild migration and scoped transactions.</summary>
    public static class EngineRebuildStorageChecks
    {
        const string Slot = "s09c_rebuild";
        const string HandoffSuffix = SqliteStateStore.SelectedSchema5HandoffSuffix;
        const string V4ArchiveSuffix = ".schema-4.bak";
        static StringBuilder report;
        static int checks;
        static string output;

        sealed class SourceFacts
        {
            public string CarId, EngineId, JobId;
            public int Cash, PaidPrice;
            public long Started, Ready, Commit, Revision, Generation;
            public string Digest, ProfileJson;
            public string[] TargetIds, TargetDefinitions;
            public bool[] TargetReplacement;
            public string[] TargetConditions;
        }

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S09c rebuild storage check failed: " + label);
            checks++;
            report.AppendLine("PASS " + label);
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

        static void CheckIntegrity(string path, string label)
        {
            using (var db = new SqliteNative(path, true))
            {
                Check(db.Scalar("PRAGMA integrity_check") == "ok", label + " integrity_check");
                Check(db.Query("PRAGMA foreign_key_check").Count == 0, label + " foreign_key_check");
            }
        }

        static SourceFacts Facts(string path, MechanicalCatalog catalog)
        {
            var state = SqliteStateStore.ReadSchema4(path, catalog);
            var profile = state.LoadedProfile ?? throw new InvalidDataException("Fixture profile did not load.");
            var car = profile.cars.Single(row => row.engineRebuild != null && row.engineRebuild.active);
            var job = car.engineRebuild;
            var slots = car.installed.slots.ToDictionary(row => row.partInstanceId, row => row.slot, StringComparer.Ordinal);
            var targets = job.targets.Select(target =>
            {
                var part = profile.parts.Single(row => row.instanceId == target.partId && row.definitionId == target.definitionId);
                return new
                {
                    target.partId,
                    target.definitionId,
                    target.replace,
                    Slot = slots[target.partId],
                    Condition = JsonUtility.ToJson(part.condition)
                };
            }).ToArray();
            using (var db = new SqliteNative(path, true))
                return new SourceFacts
                {
                    CarId = car.instanceId,
                    EngineId = job.engineId,
                    JobId = job.id,
                    Cash = profile.cash,
                    PaidPrice = job.paidPrice,
                    Started = job.startedUtcTicks,
                    Ready = job.readyUtcTicks,
                    Commit = long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'"), CultureInfo.InvariantCulture),
                    Revision = long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name='ledger_revision'"), CultureInfo.InvariantCulture),
                    Generation = long.Parse(db.Scalar("SELECT value FROM state_meta WHERE name='reset_generation'"), CultureInfo.InvariantCulture),
                    Digest = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'"),
                    ProfileJson = JsonUtility.ToJson(profile),
                    TargetIds = targets.Select(row => row.partId).ToArray(),
                    TargetDefinitions = targets.Select(row => row.definitionId).ToArray(),
                    TargetReplacement = targets.Select(row => row.replace).ToArray(),
                    TargetConditions = targets.Select(row => row.Condition).ToArray()
                };
        }

        static bool SameFacts(SourceFacts left, SourceFacts right)
            => left.CarId == right.CarId && left.EngineId == right.EngineId && left.JobId == right.JobId &&
                left.Cash == right.Cash && left.PaidPrice == right.PaidPrice && left.Started == right.Started &&
                left.Ready == right.Ready && left.Commit == right.Commit && left.Revision == right.Revision &&
                left.Generation == right.Generation && left.Digest == right.Digest && left.ProfileJson == right.ProfileJson &&
                left.TargetIds.SequenceEqual(right.TargetIds) && left.TargetDefinitions.SequenceEqual(right.TargetDefinitions) &&
                left.TargetReplacement.SequenceEqual(right.TargetReplacement) && left.TargetConditions.SequenceEqual(right.TargetConditions);

        static PlayerProfile NewProfile(MechanicalCatalog catalog)
        {
            var profile = PlayerProfile.New(DateTime.UtcNow.Ticks);
            profile.catalog = catalog;
            MechanicsOwnership.Ensure(profile, catalog);
            profile.cash = 1000000;
            profile.reputation = 1000;
            var vehicle = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(row => row.spec.id, StringComparer.Ordinal).First();
            VehicleCollection.Buy(profile, catalog, new VehicleOffer
            {
                model = vehicle.spec.id,
                price = 1,
                reputation = 0,
                stock = vehicle.CreateStockTune(),
                paint = "#FFFFFF"
            });
            MechanicsOwnership.Ensure(profile, catalog);
            return profile;
        }

        static void CreateV4(string path, MechanicalCatalog catalog, bool active)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var sql = Resources.Load<TextAsset>("Persistence/SelectedSave/004-checkout-authority.sql");
            if (sql == null) throw new FileNotFoundException("The exact schema-4 migration resource is missing.");
            SqliteStateStore.Prepare();
            var initial = NewProfile(catalog);
            SqliteStateStore.WriteLegacy(path, SqliteStateStore.LegacyCaptureManaged(initial, Application.version));
            SqliteStateStore.InstallSchema4(path, sql.text, catalog);
            if (!active) return;

            var profile = SqliteStateStore.ReadSchema4(path, catalog).LoadedProfile;
            profile.catalog = catalog;
            var car = profile.SelectedCar;
            var piston = profile.parts.Single(part => part.instanceId == car.installed.slots.Single(slot => slot.slot == PartCategory.Pistons.ToString()).partInstanceId);
            piston.condition.health = .2f;
            foreach (var member in piston.condition.elements) member.health = .2f;
            piston.condition.elements[0].fault = ElementFault.Seized;
            var block = profile.parts.Single(part => part.instanceId == car.installed.slots.Single(slot => slot.slot == PartCategory.CylinderBlock.ToString()).partInstanceId);
            block.condition.health = .6f;
            long now = DateTime.UtcNow.Ticks;
            EngineRebuilds.Start(profile, car.instanceId, now, new OperatingPolicy());
            var job = profile.SelectedCar.engineRebuild;
            if (job == null || !job.targets.Any(target => target.partId == piston.instanceId && target.replace) ||
                !job.targets.Any(target => target.partId == block.instanceId && !target.replace))
                throw new InvalidDataException("The active fixture must include one replacement and one recondition target.");
            SqliteStateStore.WriteSchema4Legacy(path, SqliteStateStore.CaptureSchema4Legacy(profile, Application.version));
        }

        static void Select(string path)
        {
            SqliteStateStore.Invalidate();
            ProfileStore.VerificationPath = path;
            ProfileStore.UseSlot(Slot);
            if (!ProfileStore.TryAcquireSelectedStorage(out string error))
                throw new IOException("Could not acquire the isolated selected-save lease: " + error);
        }

        static PlayerProfile Reload(MechanicalCatalog catalog)
        {
            SqliteStateStore.Invalidate();
            var profile = ProfileStore.Load();
            profile.catalog = catalog;
            return profile;
        }

        static void VerifyTypedRebuildRows(string path, SourceFacts expected)
        {
            using (var db = new SqliteNative(path, true))
            {
                var job = db.Query("SELECT car_id,job_id,engine_id,started_utc_ticks,ready_utc_ticks,paid_price FROM engine_rebuild_jobs WHERE car_id=?", expected.CarId).Single();
                Check(job[0] == expected.CarId && job[1] == expected.JobId && job[2] == expected.EngineId &&
                    job[3] == expected.Started.ToString(CultureInfo.InvariantCulture) && job[4] == expected.Ready.ToString(CultureInfo.InvariantCulture) &&
                    job[5] == expected.PaidPrice.ToString(CultureInfo.InvariantCulture), "typed active rebuild header preserves identity, deadline and paid price");
                var targets = db.Query("SELECT part_id,definition_id,replace_part FROM engine_rebuild_targets WHERE car_id=? ORDER BY target_order", expected.CarId);
                Check(targets.Count == expected.TargetIds.Length &&
                    targets.Select(row => row[0]).SequenceEqual(expected.TargetIds) &&
                    targets.Select(row => row[1]).SequenceEqual(expected.TargetDefinitions) &&
                    targets.Select(row => row[2] == "1").SequenceEqual(expected.TargetReplacement),
                    "typed rebuild targets preserve exact membership, replacement decisions and order");
                Check(db.Scalar("SELECT COUNT(*) FROM engine_rebuild_jobs") == "1" &&
                    db.Scalar("SELECT COUNT(*) FROM engine_rebuild_targets WHERE car_id=?", expected.CarId) == expected.TargetIds.Length.ToString(CultureInfo.InvariantCulture),
                    "typed rebuild family contains no missing or extra rows");
            }
        }

        static void VerifyLoadedJob(PlayerProfile profile, SourceFacts expected)
        {
            var car = profile.cars.Single(row => row.instanceId == expected.CarId);
            var job = car.engineRebuild;
            Check(job != null && job.active && job.id == expected.JobId && job.engineId == expected.EngineId &&
                job.startedUtcTicks == expected.Started && job.readyUtcTicks == expected.Ready && job.paidPrice == expected.PaidPrice,
                "typed hydration reconstructs the exact active paid job");
            Check(job.targets.Select(row => row.partId).SequenceEqual(expected.TargetIds) &&
                job.targets.Select(row => row.definitionId).SequenceEqual(expected.TargetDefinitions) &&
                job.targets.Select(row => row.replace).SequenceEqual(expected.TargetReplacement),
                "hydrated work list retains the accepted target order and frozen replacement decisions");
            foreach (var pair in expected.TargetIds.Select((id, index) => new { id, index }))
            {
                var part = profile.parts.Single(row => row.instanceId == pair.id);
                Check(part.definitionId == expected.TargetDefinitions[pair.index] &&
                    JsonUtility.ToJson(part.condition) == expected.TargetConditions[pair.index],
                    "target condition and physical part reference survive migration: " + pair.id);
            }
            Check(profile.cash == expected.Cash && profile.storageCommit == expected.Commit,
                "schema migration leaves cash and storage commit unchanged");
            Check(JsonUtility.ToJson(profile) == expected.ProfileJson,
                "full reconstructed profile preserves economy, holds, fluids, hardware, condition, tune and other owners");
        }

        static PlayerProfile Copy(PlayerProfile profile, MechanicalCatalog catalog)
        {
            var copy = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(profile));
            if (copy == null) throw new InvalidDataException("Could not clone isolated rebuild verification profile.");
            copy.catalog = catalog;
            return copy;
        }

        static TypedStateRecord ReplaceField(TypedStateRecord row, string name, TypedStateField value, string key = null)
            => new TypedStateRecord(row.TableName, key ?? row.RecordKey,
                row.Fields().Select(field => field.Name == name ? value : field));

        static void ExpectRestoreRejected(PlayerProfile baseline, TypedStateRecord[] rows,
            MechanicalCatalog catalog, string label, bool conflictingBusinessJob = false)
        {
            var attempt = Copy(baseline, catalog);
            // JsonUtility can materialize a null inline job as a blank object.
            // The codec starts from a private shell with no active rebuilds.
            foreach (var car in attempt.cars) car.engineRebuild = null;
            if (conflictingBusinessJob)
                attempt.cars.Single(car => car.instanceId == baseline.SelectedCar.instanceId).garageJobId = "fixture-business-job";
            bool rejected = false;
            try { TypedEngineRebuildRecords.Restore(attempt, rows, catalog); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && attempt.cars.All(car => car.engineRebuild == null),
                label + " is rejected without publishing a partial active job");
        }

        static void VerifyCodecNegatives(PlayerProfile active, MechanicalCatalog catalog)
        {
            var rows = TypedEngineRebuildRecords.Capture(active);
            var targets = rows.Where(row => row.TableName == TypedEngineRebuildRecords.TargetTable)
                .OrderBy(row => row.ReadInt64("target_order")).ToArray();
            if (targets.Length < 2) throw new InvalidDataException("Codec negatives require at least two ordered rebuild targets.");
            var baseline = Copy(active, catalog);
            foreach (var car in baseline.cars) car.engineRebuild = null;

            ExpectRestoreRejected(baseline, rows.Where(row => row.TableName != TypedEngineRebuildRecords.TargetTable || row.RecordKey != targets[targets.Length - 1].RecordKey).ToArray(),
                catalog, "missing rebuild target");

            var reordered = rows.Select(row =>
            {
                if (row.RecordKey != targets[0].RecordKey && row.RecordKey != targets[1].RecordKey) return row;
                long order = row.RecordKey == targets[0].RecordKey ? 1 : 0;
                string carId = row.ReadText("car_id");
                return ReplaceField(row, "target_order", TypedStateField.Int64("target_order", order),
                    TypedStateEncoding.CompositeKey(TypedStateField.Text("car_id", carId), TypedStateField.Int64("target_order", order)));
            }).ToArray();
            ExpectRestoreRejected(baseline, reordered, catalog, "reordered rebuild target");

            var jobRow = rows.Single(row => row.TableName == TypedEngineRebuildRecords.JobTable);
            var wrongEngine = rows.Select(row => row.RecordKey == jobRow.RecordKey
                ? ReplaceField(row, "engine_id", TypedStateField.Text("engine_id", "fixture-mismatched-engine"))
                : row).ToArray();
            ExpectRestoreRejected(baseline, wrongEngine, catalog, "mismatched mounted engine identity");

            string targetId = targets[0].ReadText("part_id");
            string wrongDefinition = active.parts.First(part => part.instanceId != targetId &&
                part.definitionId != targets[0].ReadText("definition_id")).definitionId;
            var wrongPartDefinition = rows.Select(row => row.RecordKey == targets[0].RecordKey
                ? ReplaceField(row, "definition_id", TypedStateField.Text("definition_id", wrongDefinition))
                : row).ToArray();
            ExpectRestoreRejected(baseline, wrongPartDefinition, catalog, "mismatched target part definition");

            ExpectRestoreRejected(baseline, rows, catalog, "conflicting business job", conflictingBusinessJob: true);
        }

        static void CreateStaleOrdinaryBackup(string primary, string backupSource)
        {
            using (var source = new SqliteNative(backupSource, true)) source.Backup(primary + ".bak");
        }

        static void CopyDeleteDatabase(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (var db = new SqliteNative(source, true)) db.Backup(destination);
            using (var copy = new SqliteNative(destination))
                if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("Could not seal the isolated test backup in DELETE mode.");
        }

        static string FixturePath(string scenario) => Path.Combine(output, scenario, "save-" + Slot + ".v4.sqlite3");

        static void VerifyFreshSelectedSave(MechanicalCatalog catalog)
        {
            string path = FixturePath("fresh");
            Select(path);
            var profile = PlayerProfile.NewGame(DateTime.UtcNow.Ticks);
            MechanicsOwnership.Ensure(profile, catalog);
            var capture = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version,
                selectedAuthorityVersion: SqliteStateStore.CurrentSelectedSchemaVersion);
            SqliteStateStore.WriteSelectedSchema4(path, capture);
            Check(File.Exists(path + SqliteStateStore.SelectedSchema7AuthoritySuffix) && capture.committed > 0,
                "fresh selected publication records the current authority fence");
            Check(UserVersion(path) == SqliteStateStore.CurrentSelectedSchemaVersion &&
                UserVersion(path + ".bak") == SqliteStateStore.CurrentSelectedSchemaVersion,
                "fresh primary and its initial backup both use the current schema");
            var reopened = Reload(catalog);
            Check(!ProfileStore.ResetRequired && reopened.storageCommit == capture.committed &&
                reopened.cash == profile.cash && reopened.cars.Count == 0,
                "fresh selected save reopens with the original starting balance and no cars");
            CheckIntegrity(path, "fresh selected primary");
            CheckIntegrity(path + ".bak", "fresh selected backup");
        }

        static void VerifyAdvancedDamagedPrimary(string interrupted, MechanicalCatalog catalog)
        {
            string path = FixturePath("advanced-damaged");
            CopyDeleteDatabase(interrupted, path);
            File.Copy(interrupted + HandoffSuffix, path + HandoffSuffix);
            string candidate = SqliteStateStore.SelectedSchema5CandidateSuffix;
            File.Copy(interrupted + candidate, path + candidate);

            var advanced = SqliteStateStore.ReadSelectedSchema5(path, catalog).LoadedProfile;
            advanced.cash++;
            advanced.revision++;
            var save = SqliteStateStore.CaptureSchema4Legacy(advanced, Application.version,
                selectedAuthorityVersion: SqliteStateStore.SelectedSchema5Version);
            SqliteStateStore.WriteSchema4Legacy(path, save);
            SqliteStateStore.DrainBackups();
            using (var damaged = new SqliteNative(path))
                damaged.Exec("DELETE FROM record_integrity WHERE family='engine_rebuild_jobs'");
            byte[] before = File.ReadAllBytes(path);
            Select(path);
            Reload(catalog);
            Check(ProfileStore.ResetRequired && ProfileStore.Status.Contains("metadata differs"),
                "readable advanced owner metadata blocks the stale candidate despite damaged rows");
            Check(File.Exists(path + HandoffSuffix) && File.ReadAllBytes(path).SequenceEqual(before) &&
                Meta(path, "commit_id") == save.committed.ToString(CultureInfo.InvariantCulture),
                "failed candidate recovery preserves the advanced primary and its marker");
        }

        static void VerifyPredecessorBackupRecovery(string archivedV4, SourceFacts expected, MechanicalCatalog catalog)
        {
            string path = FixturePath("predecessor-recovery");
            CopyDeleteDatabase(archivedV4, path + ".bak");
            // An archive can exist before the migration ever commits.
            File.Copy(archivedV4, path + V4ArchiveSuffix);
            byte[] priorArchive = File.ReadAllBytes(path + V4ArchiveSuffix);
            File.WriteAllText(path, "corrupt predecessor", new UTF8Encoding(false));
            byte[] before = File.ReadAllBytes(path);
            Select(path);
            bool interrupted = false;
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "selected-schema5:staged-recovery:ddl") throw new IOException("Isolated predecessor recovery failure.");
            };
            try { SqliteStateStore.RecoverSelectedSchema4(path, path + ".bak", catalog); }
            catch (IOException) { interrupted = true; }
            finally { SqliteStateStore.FailureInjection = null; }
            Check(interrupted && File.ReadAllBytes(path).SequenceEqual(before) && UserVersion(path + ".bak") == 4,
                "interrupted private recovery does not install a v4 primary or rewrite its backup");

            var recovered = Reload(catalog);
            Check(!ProfileStore.ResetRequired && UserVersion(path) == SqliteStateStore.CurrentSelectedSchemaVersion &&
                UserVersion(path + ".bak") == SqliteStateStore.CurrentSelectedSchemaVersion,
                "eligible predecessor backup is migrated in private and published in the verified current schema");
            Check(File.ReadAllBytes(path + V4ArchiveSuffix).SequenceEqual(priorArchive),
                "pre-handoff archive does not block predecessor recovery and stays intact");
            VerifyTypedRebuildRows(path, expected);
            VerifyLoadedJob(recovered, expected);
            CheckIntegrity(path, "recovered predecessor primary");
            CheckIntegrity(path + ".bak", "recovered predecessor backup");
        }

        static void VerifyCommittedPredecessorReset(string source, MechanicalCatalog catalog)
        {
            string path = FixturePath("predecessor-committed-reset");
            CopyDeleteDatabase(source, path);
            var before = SqliteStateStore.ReadSchema4(path, catalog);
            var reset = before.LoadedProfile.RestartKeepingPreferences(DateTime.UtcNow.Ticks);
            reset.storageCommit = before.Commit;
            MechanicsOwnership.Ensure(reset, catalog);
            var captured = SqliteStateStore.CaptureSchema4Legacy(reset, Application.version);
            SqliteStateStore.WriteSchema4Legacy(path, captured, reset: true);
            string generation = Meta(path, "reset_generation");
            string resetMarker = path + ".reset-generation";
            string resetIntent = path + ".reset-intent";
            File.WriteAllText(resetIntent, generation + "|" + before.Commit.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
            File.Delete(resetMarker);

            Select(path);
            var reopened = Reload(catalog);
            Check(!ProfileStore.ResetRequired && UserVersion(path) == SqliteStateStore.CurrentSelectedSchemaVersion && reopened.cars.Count == 0 &&
                reopened.storageCommit == captured.committed,
                "v4 crash after the reset commit recovers the reset state before upgrading");
            Check(!File.Exists(resetIntent) && File.ReadAllText(resetMarker, Encoding.UTF8) == generation,
                "migration retains the exact committed reset generation and retires the predecessor intent");
        }

        static void VerifySelectedFormatClassification(string schema4Source, string current, MechanicalCatalog catalog)
        {
            string incompatible = FixturePath("incompatible-predecessor");
            CopyDeleteDatabase(schema4Source, incompatible);
            using (var db = new SqliteNative(incompatible))
                db.Exec("UPDATE state_meta SET value='1' WHERE name='profile_contract'");
            byte[] original = File.ReadAllBytes(incompatible);
            Select(incompatible);
            Reload(catalog);
            Check(ProfileStore.ResetRequired && ProfileStore.Status.Contains("incompatible logical profile contract") &&
                File.ReadAllBytes(incompatible).SequenceEqual(original) && !File.Exists(incompatible + V4ArchiveSuffix),
                "incompatible v4 contract is refused before the source is archived or migrated");

            string damaged = FixturePath("damaged-current-digest");
            CopyDeleteDatabase(current + ".bak", damaged);
            CopyDeleteDatabase(current + ".bak", damaged + ".bak");
            File.Copy(current + SqliteStateStore.SelectedSchema7AuthoritySuffix,
                damaged + SqliteStateStore.SelectedSchema7AuthoritySuffix);
            string expectedDigest = Meta(damaged + ".bak", "records_digest");
            using (var db = new SqliteNative(damaged))
                db.Exec("UPDATE state_meta SET value='damaged' WHERE name='digest_algorithm'");
            Select(damaged);
            Reload(catalog);
            Check(!ProfileStore.ResetRequired && UserVersion(damaged) == SqliteStateStore.CurrentSelectedSchemaVersion &&
                Meta(damaged, "records_digest") == expectedDigest &&
                Meta(damaged, "digest_algorithm") == "xor-sha256-records-v2",
                "established current format with damaged integrity metadata recovers from its verified backup");
        }

        static void VerifyScopedQuoteParity(MechanicalCatalog catalog)
        {
            var issued = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);
            var policy = new OperatingPolicy();
            var accepted = issued.AddSeconds(5);
            foreach (var vehicle in Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(row => row.spec.id, StringComparer.Ordinal))
            {
                var profile = PlayerProfile.New(issued.Ticks);
                profile.catalog = catalog;
                MechanicsOwnership.Ensure(profile, catalog);
                profile.cash = 1000000;
                profile.reputation = 1000;
                VehicleCollection.Buy(profile, catalog, new VehicleOffer
                {
                    model = vehicle.spec.id, price = 1, stock = vehicle.CreateStockTune(), paint = "#FFFFFF"
                });
                var car = profile.SelectedCar;
                var pistonsId = car.installed.slots.Single(row => row.slot == nameof(PartCategory.Pistons)).partInstanceId;
                var pistons = profile.parts.Single(part => part.instanceId == pistonsId);
                var tiresId = car.installed.slots.Single(row => row.slot == nameof(PartCategory.Tires)).partInstanceId;
                var tireCondition = profile.parts.Single(part => part.instanceId == tiresId).condition;
                tireCondition.tires = tireCondition.tires;
                pistons.condition.health = .2f;
                pistons.condition.elements[0].fault = ElementFault.Seized;
                var legacy = EngineRebuilds.Preview(profile, car, issued.Ticks, policy);
                var preview = EngineRebuildCommand.PreviewStart(profile, car, issued, policy);
                string label = vehicle.spec.id + " scoped rebuild ";
                var oilCapacity = MechanicsOwnership.Resolve(profile, car, catalog).spec.fluids.oilCapacityLitres;
                Check(preview.Price == PaidEconomy.RebuildCost(legacy.paidPrice, oilCapacity, policy) &&
                    preview.ReadyUtcTicks == legacy.readyUtcTicks && preview.Targets.Select(target =>
                        (target.PartId, target.DefinitionId, target.Replace)).SequenceEqual(legacy.targets.Select(target =>
                        (target.partId, target.definitionId, target.replace))), label + "price, duration and target order match the mechanics reference");

                var start = EngineRebuildCommand.PrepareStart(profile, preview, accepted, policy);
                Check(tireCondition.elements is TireCondition[] && start.MatchesLive(profile),
                    label + "preserves exact tire member values across the snapshot array representation");
                Check(start.AfterJob.startedUtcTicks == accepted.Ticks &&
                    start.AfterJob.readyUtcTicks - accepted.Ticks == legacy.readyUtcTicks - issued.Ticks &&
                    start.AfterJob.paidPrice == preview.Price && profile.cash == preview.Cash && car.engineRebuild == null,
                    label + "full quoted shop time starts on confirmation with no live mutation");

                bool expired = false;
                try { EngineRebuildCommand.PrepareStart(profile, preview, issued.AddSeconds(policy.quoteSeconds), policy); }
                catch (InvalidOperationException) { expired = true; }
                Check(expired, label + "expired quote is rejected");

                var mountedEngine = profile.engines.Single(engine => engine.instanceId == car.engineAssemblyId);
                string mountedParent = mountedEngine.parentVehicleId;
                mountedEngine.parentVehicleId = "different-car";
                Check(!start.MatchesLive(profile), label + "same-revision reciprocal mount change blocks publication");
                mountedEngine.parentVehicleId = mountedParent;

                int pistonOrder = profile.parts.IndexOf(pistons);
                int adjacent = pistonOrder == 0 ? 1 : pistonOrder - 1;
                (profile.parts[pistonOrder], profile.parts[adjacent]) = (profile.parts[adjacent], profile.parts[pistonOrder]);
                Check(!start.MatchesLive(profile), label + "same-revision fitted part reorder blocks publication");
                (profile.parts[pistonOrder], profile.parts[adjacent]) = (profile.parts[adjacent], profile.parts[pistonOrder]);

                pistons.condition.runningSeconds += 1;
                bool changed = false;
                try { EngineRebuildCommand.PrepareStart(profile, preview, accepted, policy); }
                catch (InvalidOperationException) { changed = true; }
                Check(changed && profile.revision == preview.OwnerRevision && !start.MatchesLive(profile),
                    label + "same-revision component history invalidates preview and retained publication");
            }
        }

        static void VerifyScopedRebuildWithoutHold(MechanicalCatalog catalog)
        {
            string path = Path.Combine(output, "scoped-no-hold", "save-" + Slot + ".v4.sqlite3");
            CreateV4(path, catalog, false);
            Select(path);
            Reload(catalog);
            var before = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var owner = before.LoadedProfile;
            var car = owner.SelectedCar;
            var binding = new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation);
            Check(UserVersion(path) == SqliteStateStore.CurrentSelectedSchemaVersion && car.engineRebuild == null && !CartReservations.Active(owner),
                "scoped command fixture has a current-format owner with no active reservation");

            var now = DateTime.UtcNow;
            var policy = new OperatingPolicy();
            var quote = EngineRebuildCommand.PreviewStart(owner, car, now, policy);
            var startPlan = EngineRebuildCommand.PrepareStart(owner, quote, now, policy);
            var start = new TypedEngineRebuildWrite(binding, before.OwnerReceipt, startPlan);
            var started = SqliteStateStore.CommitEngineRebuild(start);
            Check(started.Status == TypedInventoryMoveStatus.Committed,
                "scoped Start commits without a cart reservation" + (started.Error == null ? "" : " · " + started.Error));
            var afterStart = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var reserved = afterStart.LoadedProfile.SelectedCar;
            Check(afterStart.Commit == before.Commit + 1 && reserved.engineRebuild != null &&
                afterStart.LoadedProfile.cash == owner.cash - quote.Price && !CartReservations.Active(afterStart.LoadedProfile),
                "unreserved Start persists one payment and the exact active job");

            var uncertain = new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, started.ExpectedOwner,
                started.NextOwner, "Fixture lost Start acknowledgement.", started.BeforeDigest, started.AfterDigest);
            Check(SqliteStateStore.ReconcileEngineRebuild(start, uncertain).Status == TypedInventoryMoveStatus.Committed,
                "Start receipt and affected rows authenticate an unacknowledged commit");
            string modified = Path.Combine(output, "scoped-modified-job", Path.GetFileName(path));
            Directory.CreateDirectory(Path.GetDirectoryName(modified));
            using (var db = new SqliteNative(path, true)) db.Backup(modified);
            File.Copy(path + SqliteStateStore.SelectedSchema7AuthoritySuffix,
                modified + SqliteStateStore.SelectedSchema7AuthoritySuffix);
            using (var db = new SqliteNative(modified))
            using (var alterDeadline = db.Prepare("UPDATE engine_rebuild_jobs SET ready_utc_ticks=ready_utc_ticks+1 WHERE job_id=?"))
                alterDeadline.Execute(reserved.engineRebuild.id);
            var modifiedCommand = new TypedEngineRebuildWrite(new TypedSaveSlotBinding(modified, Slot, before.OwnerReceipt.Generation),
                before.OwnerReceipt, startPlan);
            Check(SqliteStateStore.ReconcileEngineRebuild(modifiedCommand, uncertain).Status != TypedInventoryMoveStatus.Committed,
                "a valid retained receipt cannot authenticate a changed saved deadline");

            var ready = new DateTime(reserved.engineRebuild.readyUtcTicks, DateTimeKind.Utc);
            var review = EngineRebuildCommand.PreviewCollect(afterStart.LoadedProfile, reserved.instanceId, ready);
            var collect = new TypedEngineRebuildWrite(binding, afterStart.OwnerReceipt,
                EngineRebuildCommand.PrepareCollect(afterStart.LoadedProfile, review, ready));
            var collected = SqliteStateStore.CommitEngineRebuild(collect);
            Check(collected.Status == TypedInventoryMoveStatus.Committed,
                "scoped Collect commits without a cart reservation" + (collected.Error == null ? "" : " · " + collected.Error));
            var final = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            Check(final.Commit == before.Commit + 2 && final.LoadedProfile.SelectedCar.engineRebuild == null &&
                final.LoadedProfile.cash == afterStart.LoadedProfile.cash &&
                final.LoadedProfile.economyReceipts.Count == owner.economyReceipts.Count + 1 &&
                final.LoadedProfile.lastEconomyUtcTicks == afterStart.LoadedProfile.lastEconomyUtcTicks,
                "unreserved Collect clears the job and retains the single payment and its clock");
            CheckIntegrity(path, "unreserved scoped command primary");
        }

        public static void Run()
        {
            if (!Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run S09c rebuild migration checks in a separate batch Editor.");
            string taskRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S09C"));
            string requestedOutput = Environment.GetEnvironmentVariable("DRAGLAB_S09C_RUN");
            string runName = "engine-rebuild-migration-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            output = string.IsNullOrWhiteSpace(requestedOutput) ? Path.Combine(taskRoot, runName) : Path.GetFullPath(requestedOutput);
            if (!output.StartsWith(taskRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The S09c run folder must stay inside reports/save-refactor/S09C.");
            Directory.CreateDirectory(output);
            string resultPath = Path.Combine(output, "checks.txt");
            if (File.Exists(resultPath)) throw new IOException("S09c output already exists: " + output);
            string priorVerification = ProfileStore.VerificationPath;
            report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + Environment.NewLine);
            checks = 0;
            var catalog = MechanicsTransactions.Catalog();
            try
            {
                SqliteStateStore.PrepareSelectedSchema7();
                VerifyFreshSelectedSave(catalog);
                VerifyScopedRebuildWithoutHold(catalog);
                string activePath = Path.Combine(output, "active", "save-" + Slot + ".v4.sqlite3");
                string emptyPath = Path.Combine(output, "empty", "save-" + Slot + ".v4.sqlite3");
                CreateV4(activePath, catalog, true);
                CreateV4(emptyPath, catalog, false);
                var active = Facts(activePath, catalog);
                VerifyCodecNegatives(SqliteStateStore.ReadSchema4(activePath, catalog).LoadedProfile, catalog);
                Check(active.TargetIds.Length > 1 && active.TargetReplacement.Contains(true) && active.TargetReplacement.Contains(false),
                    "authentic v4 fixture contains ordered replacement and recondition targets");
                Check(UserVersion(emptyPath) == 4 && SqliteStateStore.ReadSchema4(emptyPath, catalog).LoadedProfile.cars.All(car => car.engineRebuild == null),
                    "authentic v4 fixture represents absence without an active job");

                string staleBackupSource = Path.Combine(output, "empty", "save-backup.v4.sqlite3");
                CreateV4(staleBackupSource, catalog, false);
                CreateStaleOrdinaryBackup(activePath, staleBackupSource);
                string staleBackupDigest = Meta(activePath + ".bak", "records_digest");
                Check(staleBackupDigest != active.Digest, "ordinary .bak is deliberately stale relative to the active v4 primary");

                Select(activePath);
                SqliteStateStore.PrepareSelectedSchema5();
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "selected-schema5:before-primary-commit") throw new IOException("S09c injected crash before primary commit.");
                };
                try { SqliteStateStore.InstallSelectedSchema5(activePath, catalog); }
                catch (IOException) { }
                SqliteStateStore.FailureInjection = null;
                Check(UserVersion(activePath) == 4 && SameFacts(active, Facts(activePath, catalog)),
                    "pre-commit interruption rolls back without changing the live v4 job");
                Check(File.Exists(activePath + V4ArchiveSuffix) && File.Exists(activePath + HandoffSuffix),
                    "pre-commit interruption leaves exact predecessor evidence and handoff marker");
                var archiveFacts = Facts(activePath + V4ArchiveSuffix, catalog);
                Check(SameFacts(active, archiveFacts), "v4 archive authenticates the exact live job, targets and condition");
                var resumed = Reload(catalog);
                Check(UserVersion(activePath) == SqliteStateStore.CurrentSelectedSchemaVersion && !File.Exists(activePath + HandoffSuffix) &&
                    UserVersion(activePath + ".schema-5.bak") == SqliteStateStore.SelectedSchema5Version,
                    "restart resumes the v5 handoff, archives schema 5 and opens the current save");
                VerifyLoadedJob(resumed, active);
                Check(Meta(activePath + ".bak", "records_digest") != staleBackupDigest,
                    "successful handoff publishes a current recovery copy distinct from the stale ordinary backup");
                VerifyTypedRebuildRows(activePath + ".schema-5.bak", active);
                VerifyTypedRebuildRows(activePath, active);
                CheckIntegrity(activePath, "resumed selected primary");

                string originalEmptyCommit = Meta(emptyPath, "commit_id");
                string resetIntent = emptyPath + ".reset-intent";
                long emptyGen = long.Parse(Meta(emptyPath, "reset_generation"), CultureInfo.InvariantCulture);
                File.WriteAllText(resetIntent, (emptyGen + 1).ToString(CultureInfo.InvariantCulture) + "|" + originalEmptyCommit,
                    new UTF8Encoding(false));
                Select(emptyPath);
                var empty = Reload(catalog);
                Check(UserVersion(emptyPath) == SqliteStateStore.CurrentSelectedSchemaVersion && empty.cars.All(car => car.engineRebuild == null),
                    "empty v4 save migrates and reopens with no fabricated job");
                Check(!File.Exists(resetIntent) && Meta(emptyPath, "commit_id") == originalEmptyCommit,
                    "verified v4 predecessor settles its rolled-back reset before beginning migration");
                using (var db = new SqliteNative(emptyPath, true))
                    Check(db.Scalar("SELECT COUNT(*) FROM engine_rebuild_jobs") == "0" && db.Scalar("SELECT COUNT(*) FROM engine_rebuild_targets") == "0",
                        "empty typed job tables stay empty");
                CheckIntegrity(emptyPath, "empty selected primary");

                string afterCommitPath = Path.Combine(output, "after-commit", "save-" + Slot + ".v4.sqlite3");
                CreateV4(afterCommitPath, catalog, true);
                var afterCommitFacts = Facts(afterCommitPath, catalog);
                CreateStaleOrdinaryBackup(afterCommitPath, staleBackupSource);
                Select(afterCommitPath);
                SqliteStateStore.PrepareSelectedSchema5();
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "selected-schema5:after-primary-commit") throw new IOException("S09c injected crash after primary commit.");
                };
                try { SqliteStateStore.InstallSelectedSchema5(afterCommitPath, catalog); }
                catch (IOException) { }
                SqliteStateStore.FailureInjection = null;
                Check(UserVersion(afterCommitPath) == 5 && File.Exists(afterCommitPath + HandoffSuffix),
                    "post-commit interruption leaves the committed v5 primary fenced by its marker");
                using (var db = new SqliteNative(afterCommitPath, true))
                    Check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") != null,
                        "post-commit candidate remains readable before restart");
                VerifyAdvancedDamagedPrimary(afterCommitPath, catalog);
                Select(afterCommitPath);
                var afterCommit = Reload(catalog);
                VerifyLoadedJob(afterCommit, afterCommitFacts);
                Check(UserVersion(afterCommitPath) == SqliteStateStore.CurrentSelectedSchemaVersion && !File.Exists(afterCommitPath + HandoffSuffix),
                    "restart verifies committed v5 identity and completes the current-format handoff");
                VerifyTypedRebuildRows(afterCommitPath, afterCommitFacts);
                CheckIntegrity(afterCommitPath, "post-commit resumed selected primary");

                string noFallbackPath = Path.Combine(output, "no-fallback", "save-" + Slot + ".v4.sqlite3");
                Directory.CreateDirectory(Path.GetDirectoryName(noFallbackPath));
                using (var current = new SqliteNative(activePath, true)) current.Backup(noFallbackPath);
                CopyDeleteDatabase(staleBackupSource, noFallbackPath + ".bak");
                File.Copy(activePath + V4ArchiveSuffix, noFallbackPath + V4ArchiveSuffix);
                File.Copy(activePath + SqliteStateStore.SelectedSchema7AuthoritySuffix,
                    noFallbackPath + SqliteStateStore.SelectedSchema7AuthoritySuffix);
                Check(UserVersion(noFallbackPath + ".bak") == 4 && Facts(activePath + V4ArchiveSuffix, catalog).JobId == active.JobId,
                    "stale v4 canonical backup is a real database distinct from the exact archive");
                File.WriteAllText(noFallbackPath, "damaged selected primary", new UTF8Encoding(false));
                byte[] damagedPrimary = File.ReadAllBytes(noFallbackPath);
                byte[] oldBackup = File.ReadAllBytes(noFallbackPath + ".bak");
                Select(noFallbackPath);
                var noFallback = Reload(catalog);
                Check(ProfileStore.ResetRequired && noFallback != null,
                    "after handoff, a corrupt current primary rejects the stale v4 backup and archive");
                Check(File.ReadAllBytes(noFallbackPath).SequenceEqual(damagedPrimary) &&
                    File.ReadAllBytes(noFallbackPath + ".bak").SequenceEqual(oldBackup) &&
                    UserVersion(noFallbackPath + V4ArchiveSuffix) == 4,
                    "no-fallback refusal preserves the corrupt source, stale backup and historical archive");

                VerifyPredecessorBackupRecovery(activePath + V4ArchiveSuffix, active, catalog);
                VerifyCommittedPredecessorReset(staleBackupSource, catalog);
                VerifySelectedFormatClassification(staleBackupSource, activePath, catalog);

                string futurePath = Path.Combine(output, "future", "save-" + Slot + ".v4.sqlite3");
                Directory.CreateDirectory(Path.GetDirectoryName(futurePath));
                using (var current = new SqliteNative(activePath, true)) current.Backup(futurePath);
                using (var db = new SqliteNative(futurePath)) db.Exec("PRAGMA user_version=999");
                CopyDeleteDatabase(activePath + ".bak", futurePath + ".bak");
                byte[] futureBytes = File.ReadAllBytes(futurePath);
                Select(futurePath);
                var unsupported = Reload(catalog);
                Check(ProfileStore.ResetRequired && unsupported != null,
                    "unknown future schema is refused and requires explicit reset");
                Check(File.ReadAllBytes(futurePath).SequenceEqual(futureBytes),
                    "future-schema refusal preserves the source bytes without fallback or rewrite");
                Check(!File.Exists(futurePath + HandoffSuffix), "future schema cannot acquire a migration handoff marker");

                VerifyScopedQuoteParity(catalog);
            }
            catch (Exception error)
            {
                report.AppendLine("FAIL " + error.GetType().Name + ": " + error.Message);
                report.Insert(0, "Checks before failure: " + checks.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
                File.WriteAllText(resultPath, report.ToString(), new UTF8Encoding(false));
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                ProfileStore.UseSlot("slot-1");
                ProfileStore.VerificationPath = priorVerification;
            }
            report.Insert(0, "Checks: " + checks.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
            File.WriteAllText(resultPath, report.ToString(), new UTF8Encoding(false));
            Debug.Log("S09c rebuild storage PASS: " + checks + " checks / " + output);
        }
    }
#endif
}
