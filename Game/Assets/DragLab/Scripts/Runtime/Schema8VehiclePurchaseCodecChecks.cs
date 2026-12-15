#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Isolated codec, SQLite, and owner-projection checks for dormant schema 8.</summary>
    public static class Schema8VehiclePurchaseCodecChecks
    {
        const int Seed = 20261214;
        const long Now = 638000000000000000L;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone(string outputFolder, StringBuilder report)
        {
            if (string.IsNullOrWhiteSpace(outputFolder)) throw new ArgumentException("A unique schema-8 codec output folder is required.", nameof(outputFolder));
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (File.Exists(Path.Combine(outputFolder, "verification.txt"))) throw new IOException("Refusing to overwrite schema-8 codec evidence.");
            Directory.CreateDirectory(outputFolder);
            string database = Path.Combine(outputFolder, "schema8-codec.sqlite3");
            if (File.Exists(database)) throw new IOException("Refusing to overwrite the schema-8 codec database.");
            int assertions = 0;
            void Check(bool pass, string message)
            {
                assertions++;
                report.AppendLine((pass ? "PASS " : "FAIL ") + message);
                if (!pass) throw new InvalidDataException("Schema-8 vehicle codec: " + message);
            }

            report.AppendLine("S10C_SCHEMA8_VEHICLE_PURCHASE_CODEC_V1");
            report.AppendLine("Unity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version);
            try
            {
                var catalog = MechanicsTransactions.Catalog();
                if (catalog == null || catalog.parts == null || catalog.parts.Count == 0)
                    throw new InvalidOperationException("Authored mechanics catalogue is unavailable.");

                var empty = NewProfile(catalog);
                var emptyRows = TypedVehiclePurchaseProjection.Capture(empty);
                CheckRoundTrip(empty, emptyRows, catalog, outputFolder, "first-purchase-empty", Check);
                Check(!emptyRows.Any(row => row.TableName == "owned_car_core") && empty.firstPurchasePending,
                    "First-purchase profile keeps empty garage and pending flag");

                var owner = NewProfile(catalog);
                var starter = owner.vehicleStock.listings.FirstOrDefault(item => item.firstStarter)
                    ?? throw new InvalidDataException("Seeded market has no starter listing.");
                string carId = VehicleCollection.Buy(owner, catalog, starter);
                owner.revision++;
                var car = owner.cars.Single(item => item.instanceId == carId);
                car.customName = "Équipe Juniper 漢";
                car.usedHistory.Add("Dealer record — naïve café 漢");
                owner.engines.Single(item => item.instanceId == car.engineAssemblyId).customName = "Moteur 夜";
                var holdItem = owner.inventory.dealer.First(item => item.Id != null);
                CartReservations.Capture(owner, car.instanceId, new[]
                {
                    new PartCartLine { action = CartAction.BuyUsed, assetId = holdItem.Id }
                });
                Check(CartReservations.HoldsUsed(owner, holdItem.Id), "Owned test profile has an active used stock reservation");

                var used = owner.vehicleStock.listings.FirstOrDefault(item => item.used)
                    ?? throw new InvalidDataException("Seeded post-purchase market has no used listing.");
                if (!used.inspected) VehicleInspection.Reveal(owner, used);
                used.historyNotes.Add("Inspection — très propre 漢");
                // IEEE negative zero is a valid zero fuel sentinel in the value codec.
                used.fuel.litres = BitConverter.Int64BitsToDouble(long.MinValue);

                if (owner.inventory.market.engines.Count == 0)
                {
                    uint random = 0x51A8C0DE;
                    owner.inventory.market.engines.Add(PartsMarket.CreateEngineOffer(owner, car.vehicleId, false,
                        "schema8-engine-offer", ref random));
                }
                var engineOffer = owner.inventory.market.engines[0];
                Check(engineOffer.engine != null && engineOffer.parts.Count > 0,
                    "Prepared engine offer includes its exact assembly and fitted hardware");

                var rows = TypedVehiclePurchaseProjection.Capture(owner);
                Check(rows.Any(row => row.TableName == "vehicle_dealer_offers" && row.ReadInt64("used") == 1 && row.ReadInt64("inspected") == 1),
                    "Inspected used seller offer is included");
                Check(rows.Any(row => row.TableName == "prepared_engine_offers"), "Prepared engine offer is included");
                Check(rows.Any(row => row.TableName == "owned_car_history_notes" && row.ReadText("note").Contains("漢")),
                    "Owned-car Unicode history is captured exactly");
                Check(rows.Any(row => row.TableName == "vehicle_offer_history_notes" && row.ReadText("note_text").Contains("漢")),
                    "Seller Unicode history is captured exactly");
                var negativeZero = rows.Single(row => row.TableName == "vehicle_dealer_offers"
                    && row.ReadText("offer_id") == used.listingId);
                Check(negativeZero.ReadInt64("fuel_litres_bits") == long.MinValue,
                    "Negative-zero seller fuel sentinel retains its IEEE bits");
                CheckSellerPhysicalShape(owner, Check);

                CheckSchema7Effective(owner, catalog, outputFolder, Check);
                CheckRoundTrip(owner, rows, catalog, outputFolder, "purchased-garage", Check);
                CheckRejected(owner, catalog, "duplicate row", rows.Concat(new[] { rows[0] }).ToArray(), Check);
                var core = rows.First(row => row.TableName == "owned_car_core");
                var damagedCore = ReplaceField(core, TypedStateField.Text("definition_id", "corrupt-model"));
                CheckRejected(owner, catalog, "corrupt authenticated core row",
                    rows.Select(row => ReferenceEquals(row, core) ? damagedCore : row).ToArray(), Check);
                var ownerProjection = Owners(owner);
                var wrongModel = ownerProjection.ToArray();
                int carOwner = Array.FindIndex(wrongModel, item => item.Kind == "car");
                wrongModel[carOwner] = (wrongModel[carOwner].Id, "car", "compatible-but-wrong-model");
                CheckRestoreRejected(owner, rows, wrongModel, "owner definition substitution", Check);
                var wrongKind = ownerProjection.ToArray();
                wrongKind[carOwner] = (wrongKind[carOwner].Id, "engine", wrongKind[carOwner].Definition);
                CheckRestoreRejected(owner, rows, wrongKind, "owner kind substitution", Check);

                CheckSqlite(database, rows, owner, catalog, Check);
                CheckWriterBackupAndReset(outputFolder, catalog, Check);
                report.AppendLine("RESULT PASS assertions=" + assertions.ToString(CultureInfo.InvariantCulture));
                Debug.Log("Schema-8 vehicle purchase codec checks passed: " + outputFolder);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT FAIL assertions=" + assertions.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                File.WriteAllText(Path.Combine(outputFolder, "verification.txt"), report.ToString(), Utf8);
            }
        }

        static PlayerProfile NewProfile(MechanicalCatalog catalog)
        {
            var profile = PlayerProfile.NewGame(Now);
            profile.catalog = catalog;
            profile.cash = 100000000;
            profile.reputation = 100000;
            VehicleListings.Initialize(profile, catalog, Seed);
            MechanicsOwnership.Ensure(profile, catalog);
            return profile;
        }

        static void CheckWriterBackupAndReset(string output, MechanicalCatalog catalog, Action<bool, string> check)
        {
            string primary = Path.Combine(output, "schema8-writer-bootstrap.sqlite3");
            string backup = primary + ".bak";
            SqliteStateStore.CreateSchema8CodecStage(primary);
            var first = CaptureWriterProfile(NewProfile(catalog));
            SqliteStateStore.WriteSchema8Candidate(primary, first);
            var boot = SqliteStateStore.ReadSelectedSchema8(primary, catalog);
            check(boot.Commit == 1 && boot.Generation == 0 && boot.LoadedProfile.firstPurchasePending &&
                SqliteStateStore.ReadSelectedSchema8(backup, catalog).Commit == 1,
                "The schema 8 writer bootstraps an ownerless save and a verified synchronous recovery copy");

            var profile = boot.LoadedProfile;
            VehicleCollection.Buy(profile, catalog, profile.vehicleStock.listings.First(offer => offer.firstStarter));
            profile.revision++;
            profile.SelectedCar.presets = new List<Tune> { profile.SelectedCar.tune.Copy(), null };
            profile.SelectedCar.lastPass = null;
            var liveAuthority = TypedVehiclePurchaseProjection.Capture(profile);
            var purchase = CaptureWriterProfile(profile);
            check(profile.SelectedCar.presets[1] == null && profile.SelectedCar.lastPass == null,
                "Owner capture leaves the live preset gap and absent last pass intact");
            check(SameRecordHashes(liveAuthority, purchase.Schema4Rows.Where(row =>
                    Schema4CheckoutTables.IsVehiclePurchaseTable(row.TableName)).ToArray()),
                "Owner capture retains the live typed garage and seller values before Unity serialization");
            System.Threading.Tasks.Task.Run(() => SqliteStateStore.WriteSchema8Candidate(primary, purchase))
                .GetAwaiter().GetResult();
            SqliteStateStore.DrainBackups();
            var bought = SqliteStateStore.ReadSelectedSchema8(primary, catalog);
            var reloaded = bought.LoadedProfile.SelectedCar;
            var savedBackup = SqliteStateStore.ReadSelectedSchema8(backup, catalog);
            check(bought.Commit == 2 && reloaded?.presets?.Count == 2 && reloaded.presets[1] == null &&
                reloaded.lastPass == null && savedBackup.Commit == bought.Commit &&
                savedBackup.LoadedProfile.SelectedCar.instanceId == reloaded.instanceId,
                "Fallback purchase persists the owned build and actual null detail slots, including in the queued backup");

            string alternate = Path.Combine(output, "schema8-writer-alternate.sqlite3");
            File.Copy(primary, alternate);
            reloaded.presets.Clear();
            reloaded.customName = "Alternate verified backup";
            SqliteStateStore.WriteSchema8Candidate(alternate, CaptureWriterProfile(bought.LoadedProfile));
            SqliteStateStore.DrainBackups();
            string tampered = Path.Combine(output, "schema8-writer-projection-tamper.sqlite3");
            File.Copy(alternate, tampered);
            var tamperedSnapshot = CaptureWriterProfile(SqliteStateStore.ReadSelectedSchema8(tampered, catalog).LoadedProfile);
            using (var db = new SqliteNative(tampered, create: false))
                db.Exec("UPDATE components SET definition_id='tampered-projection' WHERE id=(SELECT MIN(id) FROM components)");
            string tamperedHash = FileDigest(tampered);
            bool projectionRejected = false;
            try { SqliteStateStore.WriteSchema8Candidate(tampered, tamperedSnapshot); }
            catch (InvalidDataException error) when (error.Message.Contains("authenticated owned hardware", StringComparison.Ordinal))
            { projectionRejected = true; }
            check(projectionRejected && FileDigest(tampered) == tamperedHash && !File.Exists(tampered + ".bak"),
                "The fallback writer refuses physical index tampering before publishing a commit or backup");

            File.Copy(alternate, backup, true);
            string divergentHash = FileDigest(backup);

            reloaded.customName = "Primary only";
            SqliteStateStore.WriteSchema8Candidate(primary, CaptureWriterProfile(bought.LoadedProfile));
            SqliteStateStore.DrainBackups();
            var primaryOnly = SqliteStateStore.ReadSelectedSchema8(primary, catalog);
            check(primaryOnly.Commit == 3 && primaryOnly.LoadedProfile.SelectedCar.customName == "Primary only" &&
                FileDigest(backup) == divergentHash &&
                SqliteStateStore.ReadSelectedSchema8(backup, catalog).LoadedProfile.SelectedCar.customName == "Alternate verified backup" &&
                SqliteStateStore.BackupWarning?.Contains("different recovery file at the same commit", StringComparison.Ordinal) == true,
                "Queued backup preserves a verified divergent recovery copy at the same commit");
            using (var db = new SqliteNative(primary, true, create: false))
                check(db.Scalar("SELECT COUNT(*) FROM state_records WHERE record_key='ownedCarDetails' OR collection='$/ownedCarDetails'") == "0",
                    "Clearing the last optional car details removes the authenticated extension and its root");

            using (var db = new SqliteNative(backup, create: false)) db.Exec("PRAGMA user_version=9");
            string futureHash = FileDigest(backup);
            SqliteStateStore.WriteSchema8Candidate(primary, CaptureWriterProfile(primaryOnly.LoadedProfile));
            SqliteStateStore.DrainBackups();
            var beforeReset = SqliteStateStore.ReadSelectedSchema8(primary, catalog);
            check(beforeReset.Commit == 4 && FileDigest(backup) == futureHash &&
                SqliteStateStore.BackupWarning?.Contains("canonical recovery format", StringComparison.Ordinal) == true,
                "Queued schema 8 backup refresh preserves the bytes of a future recovery format");

            var reset = CaptureWriterProfile(ResetWriterProfile(beforeReset, catalog));
            SqliteStateStore.WriteSchema8Candidate(primary, reset, reset: true);
            var afterReset = SqliteStateStore.ReadSelectedSchema8(primary, catalog);
            check(afterReset.Commit == 5 && afterReset.Generation == 1 && afterReset.LoadedProfile.cars.Count == 0 &&
                File.ReadAllText(primary + ".reset-generation", Utf8) == "1" && !File.Exists(primary + ".reset-intent") &&
                FileDigest(backup) == futureHash &&
                SqliteStateStore.BackupWarning?.Contains("canonical recovery format", StringComparison.Ordinal) == true,
                "Synchronous reset commits the new floor and preserves the future canonical recovery bytes");

            var alternateBefore = SqliteStateStore.ReadSelectedSchema8(alternate, catalog);
            var alternateReset = CaptureWriterProfile(ResetWriterProfile(alternateBefore, catalog));
            var previous = SqliteStateStore.FailureInjection;
            bool injected = false;
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "before-commit") throw new IOException("schema 8 reset rollback fixture");
                };
                SqliteStateStore.WriteSchema8Candidate(alternate, alternateReset, reset: true);
            }
            catch (IOException error) when (error.Message == "schema 8 reset rollback fixture") { injected = true; }
            finally { SqliteStateStore.FailureInjection = previous; }
            var rolledBack = SqliteStateStore.ReadSelectedSchema8(alternate, catalog);
            check(injected && alternateReset.OwnerReceipt == null && rolledBack.Commit == alternateBefore.Commit &&
                rolledBack.Generation == alternateBefore.Generation && rolledBack.LoadedProfile.SelectedCar != null &&
                !File.Exists(alternate + ".reset-intent") && !File.Exists(alternate + ".reset-generation"),
                "Failed schema 8 reset rolls back ownership and removes its uncommitted intent");
            SqliteStateStore.WriteSchema8Candidate(alternate, alternateReset, reset: true);
            var alternateBackup = SqliteStateStore.ReadSelectedSchema8(alternate + ".bak", catalog);
            check(alternateBackup.Generation == 1 && alternateBackup.Commit == 4 &&
                alternateBackup.LoadedProfile.firstPurchasePending && alternateBackup.LoadedProfile.cars.Count == 0 &&
                alternateBackup.LoadedProfile.economyReceipts.Count == 0,
                "Successful reset republishes an authenticated recovery copy at the new commit and generation");
        }

        static SqliteStateStore.Snapshot CaptureWriterProfile(PlayerProfile profile)
            => SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null, SqliteStateStore.SelectedSchema8Version);

        static PlayerProfile ResetWriterProfile(SqliteStateLoadResult before, MechanicalCatalog catalog)
        {
            var profile = before.LoadedProfile.RestartKeepingPreferences(Now + TimeSpan.TicksPerDay);
            profile.storageCommit = before.Commit;
            MechanicsOwnership.Ensure(profile, catalog);
            return profile;
        }

        static string FileDigest(string path)
        {
            using var file = File.OpenRead(path);
            using var hash = SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(file));
        }

        static (string Id, string Kind, string Definition)[] Owners(PlayerProfile profile)
            => profile.cars.Select(car => (car.instanceId, "car", car.vehicleId))
                .Concat(profile.engines.Select(engine => (engine.instanceId, "engine", engine.vehicleDefinitionId))).ToArray();

        static void CheckRoundTrip(PlayerProfile source, TypedStateRecord[] rows, MechanicalCatalog catalog,
            string outputFolder, string label, Action<bool, string> check)
        {
            var shell = PlayerProfile.NewGame(Now);
            shell.catalog = catalog;
            shell.business = source.business;
            var hold = shell.inventory.cart = source.inventory.cart?.Copy();
            TypedVehiclePurchaseProjection.Restore(shell, rows.Reverse().ToArray(), Owners(source),
                TypedMarketRecords.CaptureEpoch(source.inventory.market, source.vehicleStock));
            var recaptured = TypedVehiclePurchaseProjection.Capture(shell);
            check(rows.Select(row => row.HashHex()).OrderBy(hash => hash, StringComparer.Ordinal)
                .SequenceEqual(recaptured.Select(row => row.HashHex()).OrderBy(hash => hash, StringComparer.Ordinal)),
                label + " canonical row hashes survive capture, reverse-order restore, and recapture");
            check(source.cars.Select(car => car.instanceId).SequenceEqual(shell.cars.Select(car => car.instanceId))
                && source.engines.Select(engine => engine.instanceId).SequenceEqual(shell.engines.Select(engine => engine.instanceId)),
                label + " owner list order is restored from authenticated core ordinals");
            check(source.vehicleStock.listings.Select(offer => offer.listingId).SequenceEqual(shell.vehicleStock.listings.Select(offer => offer.listingId))
                && source.inventory.market.engines.Select(offer => offer.id).SequenceEqual(shell.inventory.market.engines.Select(offer => offer.id)),
                label + " vehicle and prepared-engine offer ordering survives");
            if (hold != null)
                check(ReferenceEquals(hold, shell.inventory.cart) && CartReservations.Active(shell) &&
                    hold.lines.All(line => CartReservations.HoldsUsed(shell, line.assetId)),
                    label + " preserves the existing reservation against the restored market clock");
            foreach (var sourceOffer in source.vehicleStock.listings)
            {
                var restoredOffer = shell.vehicleStock.listings.Single(offer => offer.listingId == sourceOffer.listingId);
                check(SamePhysicalParts(sourceOffer.parts, restoredOffer.parts),
                    label + " seller physical member bits, array shapes, and order survive for " + sourceOffer.listingId);
            }
            foreach (var sourceOffer in source.inventory.market.engines)
            {
                var restoredOffer = shell.inventory.market.engines.Single(offer => offer.id == sourceOffer.id);
                check(SamePhysicalParts(sourceOffer.parts, restoredOffer.parts),
                    label + " prepared-engine physical member bits, array shapes, and order survive for " + sourceOffer.id);
            }
        }

        static void CheckRejected(PlayerProfile owner, MechanicalCatalog catalog,
            string label, IReadOnlyList<TypedStateRecord> corrupt, Action<bool, string> check)
        {
            bool rejected = false;
            try
            {
                var shell = PlayerProfile.NewGame(Now); shell.catalog = catalog;
                TypedVehiclePurchaseProjection.Restore(shell, corrupt, Owners(owner),
                    TypedMarketRecords.CaptureEpoch(owner.inventory.market, owner.vehicleStock));
            }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, label + " rejected before publication");
        }

        static void CheckRestoreRejected(PlayerProfile owner, IReadOnlyList<TypedStateRecord> rows,
            IReadOnlyList<(string Id, string Kind, string Definition)> owners, string label, Action<bool, string> check)
        {
            bool rejected = false;
            try
            {
                var shell = PlayerProfile.NewGame(Now); shell.catalog = owner.catalog;
                TypedVehiclePurchaseProjection.Restore(shell, rows, owners,
                    TypedMarketRecords.CaptureEpoch(owner.inventory.market, owner.vehicleStock));
            }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, label + " rejected against authenticated cores");
        }

        static void CheckSchema7Effective(PlayerProfile owner, MechanicalCatalog catalog, string outputFolder,
            Action<bool, string> check)
        {
            string path = Path.Combine(outputFolder, "schema7-effective-predecessor.sqlite3");
            if (File.Exists(path)) throw new IOException("Refusing to overwrite the schema-7 codec predecessor.");
            SqliteStateStore.PrepareSelectedSchema7();
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(owner, Application.version, null,
                SqliteStateStore.SelectedSchema7Version);
            SqliteStateStore.WriteSelectedSchema4(path, snapshot);
            var loaded = SqliteStateStore.ReadSelectedSchema7(path, catalog).LoadedProfile
                ?? throw new InvalidDataException("Authenticated schema-7 effective predecessor did not load a profile.");
            loaded.catalog = catalog;
            check(SqliteStateStore.CurrentSelectedSchemaVersion == SqliteStateStore.SelectedSchema7Version,
                "Schema-8 codec checkpoint keeps selected routing active on authenticated schema 7");
            var effectiveRows = TypedVehiclePurchaseProjection.Capture(loaded);
            CheckRoundTrip(loaded, effectiveRows, catalog, outputFolder, "schema7-authenticated-effective", check);
        }

        static void CheckSellerPhysicalShape(PlayerProfile source, Action<bool, string> check)
        {
            var rows = TypedVehiclePurchaseProjection.Capture(source);
            foreach (var offer in source.vehicleStock.listings)
            {
                var ordered = offer.parts.Select((part, index) => PhysicalShape(part, index)).ToArray();
                check(ordered.Select(item => item.Order).SequenceEqual(Enumerable.Range(0, ordered.Length)),
                    "Seller part order is explicit for " + offer.listingId);
                foreach (var part in offer.parts)
                {
                    var condition = part.condition;
                    int expectedArrayKind = condition.elements == null ? 0
                        : condition.elements.GetType() == typeof(TireCondition[]) ? 2 : 1;
                    var conditionRow = rows.Single(row => row.TableName == "seller_part_conditions"
                        && row.ReadText("part_id") == part.instanceId);
                    check(conditionRow.ReadInt64("member_array_kind") == expectedArrayKind,
                        "Seller null/engine/tire member-array discriminator is explicit for " + part.instanceId);
                    check(condition.elements == null || condition.elements.Select(member => member.id).Distinct(StringComparer.Ordinal).Count() == condition.elements.Length,
                        "Seller element identities are distinct and ordered for " + part.instanceId);
                    check(condition.tires == null || condition.tires.Select(member => member.id).Distinct(StringComparer.Ordinal).Count() == condition.tires.Length,
                        "Seller tire identities are distinct and ordered for " + part.instanceId);
                }
            }
        }

        static (int Order, string Id) PhysicalShape(PartInstance part, int order) => (order, part.instanceId);

        static bool SamePhysicalParts(IReadOnlyList<PartInstance> left, IReadOnlyList<PartInstance> right)
        {
            if (left == null || right == null || left.Count != right.Count) return left == null && right == null;
            for (int i = 0; i < left.Count; i++)
            {
                var a = left[i]; var b = right[i];
                if (a == null || b == null || a.instanceId != b.instanceId || a.definitionId != b.definitionId || a.slot != b.slot
                    || a.location != b.location || a.ownerId != b.ownerId || a.storageId != b.storageId
                    || !SameCondition(a.condition, b.condition)
                    || !SameMembers(a.condition.elements, b.condition.elements) || !SameMembers(a.condition.tires, b.condition.tires)) return false;
            }
            return true;
        }

        static bool SameMembers(EngineElement[] left, EngineElement[] right)
        {
            if (left == null || right == null) return left == null && right == null;
            if (left.GetType() != right.GetType() || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i] == null || right[i] == null || left[i].id != right[i].id || left[i].definitionId != right[i].definitionId
                    || left[i].role != right[i].role || left[i].cylinder != right[i].cylinder || left[i].valve != right[i].valve
                    || left[i].fault != right[i].fault || BitConverter.SingleToInt32Bits(left[i].severity) != BitConverter.SingleToInt32Bits(right[i].severity)
                    || !SameDouble(left[i].health, right[i].health)
                    || !SameDouble(left[i].wearRemainder, right[i].wearRemainder)) return false;
            return true;
        }

        static bool SameMembers(TireCondition[] left, TireCondition[] right)
        {
            if (left == null || right == null) return left == null && right == null;
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i] == null || right[i] == null || left[i].id != right[i].id || left[i].definitionId != right[i].definitionId
                    || left[i].failed != right[i].failed || left[i].failureReason != right[i].failureReason
                    || !SameDouble(left[i].health, right[i].health) || !SameDouble(left[i].consumedLife, right[i].consumedLife)
                    || !SameDouble(left[i].temperatureC, right[i].temperatureC) || !SameDouble(left[i].slipEnergyJ, right[i].slipEnergyJ)
                    || !SameDouble(left[i].distanceM, right[i].distanceM) || !SameDouble(left[i].lastContactWorkJ, right[i].lastContactWorkJ)
                    || !SameDouble(left[i].runningSeconds, right[i].runningSeconds)
                    || left[i].role != right[i].role || left[i].cylinder != right[i].cylinder || left[i].valve != right[i].valve
                    || left[i].fault != right[i].fault || BitConverter.SingleToInt32Bits(left[i].severity) != BitConverter.SingleToInt32Bits(right[i].severity)
                    || !SameDouble(left[i].wearRemainder, right[i].wearRemainder)) return false;
            return true;
        }

        static bool SameCondition(ComponentCondition left, ComponentCondition right)
            => left != null && right != null && BitConverter.SingleToInt32Bits(left.health) == BitConverter.SingleToInt32Bits(right.health)
                && left.failed == right.failed && left.failureReason == right.failureReason
                && SameDouble(left.runningSeconds, right.runningSeconds) && SameDouble(left.distanceM, right.distanceM)
                && SameDouble(left.stressExposure, right.stressExposure) && SameDouble(left.temperatureC, right.temperatureC)
                && SameDouble(left.slipEnergyJ, right.slipEnergyJ) && SameDouble(left.deposits, right.deposits)
                && SameDouble(left.leakSeverity, right.leakSeverity) && SameDouble(left.adjustmentError, right.adjustmentError)
                && SameDouble(left.serviceWearRemainder, right.serviceWearRemainder) && left.serviceCount == right.serviceCount
                && left.reconditionCount == right.reconditionCount && left.lastService == right.lastService
                && ((left.clutch == null && right.clutch == null) || (left.clutch != null && right.clutch != null
                    && left.clutch.version == right.clutch.version && SameDouble(left.clutch.oilLitres, right.clutch.oilLitres)
                    && SameDouble(left.clutch.oilCondition, right.clutch.oilCondition)));

        static bool SameDouble(double left, double right)
            => BitConverter.DoubleToInt64Bits(left) == BitConverter.DoubleToInt64Bits(right);

        static void CheckSqlite(string path, TypedStateRecord[] rows, PlayerProfile owner, MechanicalCatalog catalog,
            Action<bool, string> check)
        {
            SqliteStateStore.CreateSchema8CodecStage(path);
            using (var db = new SqliteNative(path, create: false))
            {
                check(db.Scalar("PRAGMA user_version") == "8"
                    && db.Scalar("SELECT COUNT(*) FROM owned_car_core") == "0",
                    "Disposable verified schema-7 predecessor migrates to an empty schema-8 codec stage");
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    InsertOwners(db, owner);
                    Schema4CheckoutTables.InsertVehiclePurchaseRows(db, rows.Reverse().ToArray());
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                db.Exec("BEGIN");
                var stored = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                var storedOwners = db.Query("SELECT id,kind,definition_id FROM owners ORDER BY id")
                    .Select(row => (Id: row[0], Kind: row[1], Definition: row[2])).ToArray();
                db.Exec("COMMIT");
                check(rows.Select(row => row.HashHex()).OrderBy(hash => hash, StringComparer.Ordinal)
                    .SequenceEqual(stored.Select(row => row.HashHex()).OrderBy(hash => hash, StringComparer.Ordinal)),
                    "Schema-8 SQL stores and reads every typed row with stable canonical hashes");
                var restored = PlayerProfile.NewGame(Now); restored.catalog = catalog;
                TypedVehiclePurchaseProjection.Restore(restored, stored, storedOwners,
                    TypedMarketRecords.CaptureEpoch(owner.inventory.market, owner.vehicleStock));
                check(TypedVehiclePurchaseProjection.Capture(restored).Select(row => row.HashHex()).OrderBy(hash => hash, StringComparer.Ordinal)
                    .SequenceEqual(rows.Select(row => row.HashHex()).OrderBy(hash => hash, StringComparer.Ordinal)),
                    "SQL read composes with owner projection and typed market epoch");
                CheckSqlRejectsOwnerSubstitution(db, owner, check);
                CheckNativeTuneReadBound(db, check);
            }
            CheckSchema8Reconcile(Path.Combine(Path.GetDirectoryName(path), "schema8-reconcile.sqlite3"), rows, owner, check);
            CheckSqlRejectsMissingOwner(Path.Combine(Path.GetDirectoryName(path), "schema8-fk.sqlite3"), rows, check);
            CheckSqlRejectsOversizedBlob(Path.Combine(Path.GetDirectoryName(path), "schema8-blob.sqlite3"), rows, owner, catalog, check);
        }

        static void CheckSchema8Reconcile(string path, TypedStateRecord[] rows, PlayerProfile owner,
            Action<bool, string> check)
        {
            var priorProfileRows = Schema4CheckoutProfile.Capture(owner);
            SqliteStateStore.CreateSchema8CodecStage(path);
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    InsertOwners(db, owner);
                    Schema4CheckoutTables.Insert(db, priorProfileRows);
                    Schema4CheckoutTables.InsertVehiclePurchaseRows(db, rows);
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }

                TypedStateRecord[] prior;
                db.Exec("BEGIN");
                try { prior = Schema4CheckoutTables.ReadSchema8RetainedRows(db).Concat(Schema4CheckoutTables.ReadVehiclePurchaseRows(db)).ToArray(); }
                finally { db.Exec("ROLLBACK"); }

                var used = owner.vehicleStock.listings.First(offer => offer.used);
                int vehicleKind = TypedVehicleMarketRecords.VehicleOfferKind;
                string deletedId = used.listingId;
                var usedRows = rows.Where(row => IsOfferRow(row, vehicleKind, deletedId)).ToArray();
                check(usedRows.Any(row => row.TableName == "seller_part_hardware")
                    && usedRows.Any(row => row.TableName == "seller_part_conditions")
                    && usedRows.Any(row => row.TableName == "seller_part_members"),
                    "Reconciliation fixture deletes a used offer with hardware, condition, and member descendants");

                var originalListings = owner.vehicleStock.listings.ToArray();
                var originalPreparedOffers = owner.inventory.market.engines.ToArray();
                EngineOffer appendedOffer;
                TypedStateRecord[] desiredVehicleRows;
                try
                {
                    owner.vehicleStock.listings.RemoveAll(offer => offer.listingId == deletedId);
                    uint appendSeed = 0x810C2026;
                    appendedOffer = PartsMarket.CreateEngineOffer(owner, owner.SelectedCar.vehicleId,
                        false, "schema8-reconcile-appended-engine", ref appendSeed);
                    owner.inventory.market.engines.Add(appendedOffer);
                    desiredVehicleRows = TypedVehiclePurchaseProjection.Capture(owner)
                        .Where(row => !IsOfferRow(row, vehicleKind, deletedId)).ToArray();
                }
                finally
                {
                    owner.vehicleStock.listings.Clear(); owner.vehicleStock.listings.AddRange(originalListings);
                    owner.inventory.market.engines.Clear(); owner.inventory.market.engines.AddRange(originalPreparedOffers);
                }
                var retainedBefore = prior.Where(row => row.TableName == "part_hardware" || row.TableName == "part_conditions" ||
                    row.TableName == "part_members").ToArray();
                var normalized = Schema4CheckoutOrder.PreserveSchema8(prior,
                    priorProfileRows.Concat(desiredVehicleRows.Reverse()).ToArray());

                var baselineVehicleKeys = prior.Where(row => row.TableName == "market_offer_keys").ToArray();
                var vehicleGapKeys = baselineVehicleKeys.Where(row => row.ReadInt64("offer_kind") == vehicleKind &&
                    row.ReadText("offer_id") != deletedId).ToDictionary(row => row.ReadText("offer_id"), row => row.ReadInt64("offer_order"), StringComparer.Ordinal);
                var preparedKeys = baselineVehicleKeys.Where(row => row.ReadInt64("offer_kind") == TypedVehicleMarketRecords.PreparedEngineOfferKind)
                    .ToDictionary(row => row.ReadText("offer_id"), row => row.ReadInt64("offer_order"), StringComparer.Ordinal);
                long expectedAppendedOrder = preparedKeys.Values.DefaultIfEmpty(-1).Max() + 1;
                var normalizedAppended = normalized.Single(row => row.TableName == "market_offer_keys"
                    && row.ReadInt64("offer_kind") == TypedVehicleMarketRecords.PreparedEngineOfferKind
                    && row.ReadText("offer_id") == appendedOffer.id);
                check(baselineVehicleKeys.Any(row => row.ReadInt64("offer_kind") == vehicleKind && row.ReadInt64("offer_order") == 0)
                    && baselineVehicleKeys.Any(row => row.ReadInt64("offer_kind") == TypedVehicleMarketRecords.PreparedEngineOfferKind
                        && row.ReadInt64("offer_order") == 0)
                    && normalizedAppended.ReadInt64("offer_order") == expectedAppendedOrder,
                    "Vehicle and prepared-engine offer kinds keep independent overlapping ordinals and append at the prepared tail");

                // First run the exact reconciliation and inspect its cascades, then roll it back.
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    Schema4CheckoutTables.ReconcileSchema8(db, prior, normalized);
                    var staged = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                    check(!staged.Any(row => IsOfferRow(row, vehicleKind, deletedId)),
                        "Reconcile deletes the sold vehicle offer and its nonempty cascade closure");
                    var stagedKeys = staged.Where(row => row.TableName == "market_offer_keys").ToArray();
                    check(vehicleGapKeys.All(pair => stagedKeys.Single(row => row.ReadInt64("offer_kind") == vehicleKind
                        && row.ReadText("offer_id") == pair.Key).ReadInt64("offer_order") == pair.Value),
                        "Retained vehicle offers keep their original sparse ordinals after a deleted slot");
                    check(preparedKeys.All(pair => stagedKeys.Single(row => row.ReadInt64("offer_kind") == TypedVehicleMarketRecords.PreparedEngineOfferKind
                        && row.ReadText("offer_id") == pair.Key).ReadInt64("offer_order") == pair.Value)
                        && stagedKeys.Single(row => row.TableName == "market_offer_keys" && row.ReadText("offer_id") == appendedOffer.id)
                            .ReadInt64("offer_order") == expectedAppendedOrder,
                        "Existing prepared-engine ordinals survive while the appended engine offer receives its next ordinal");
                    var stagedRetained = Schema4CheckoutTables.ReadSchema8RetainedRows(db);
                    check(retainedBefore.Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal)
                        .SequenceEqual(stagedRetained.Where(row => row.TableName == "part_hardware" || row.TableName == "part_conditions" ||
                            row.TableName == "part_members").Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal)),
                        "Owned part hardware, condition, and member rows remain byte-exact through seller reconciliation");
                    check(db.Query("PRAGMA foreign_key_check").Count == 0,
                        "Reconciled seller and prepared-engine rows satisfy all deferred foreign keys");
                }
                finally { db.Exec("ROLLBACK"); }
                db.Exec("BEGIN");
                var rolledBack = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                db.Exec("COMMIT");
                check(SameRecordHashes(rows, rolledBack), "Rollback restores the exact original vehicle and seller rows");

                // A holder swap exercises the unique (kind, ordinal) staging path without deleting children.
                var firstTwo = baselineVehicleKeys.Where(row => row.ReadInt64("offer_kind") == vehicleKind)
                    .OrderBy(row => row.ReadInt64("offer_order")).Take(2).ToArray();
                if (firstTwo.Length < 2) throw new InvalidDataException("Reconciliation fixture needs two vehicle offer keys.");
                var swapped = prior.Select(row => row).ToArray();
                int firstIndex = Array.FindIndex(swapped, row => row.TableName == "market_offer_keys" && row.RecordKey == firstTwo[0].RecordKey);
                int secondIndex = Array.FindIndex(swapped, row => row.TableName == "market_offer_keys" && row.RecordKey == firstTwo[1].RecordKey);
                swapped[firstIndex] = ReplaceField(swapped[firstIndex], TypedStateField.Int64("offer_order", firstTwo[1].ReadInt64("offer_order")));
                swapped[secondIndex] = ReplaceField(swapped[secondIndex], TypedStateField.Int64("offer_order", firstTwo[0].ReadInt64("offer_order")));
                var childrenBeforeSwap = rows.Where(row => row.TableName.StartsWith("seller_", StringComparison.Ordinal)
                    || row.TableName == "vehicle_offer_history_notes").Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    Schema4CheckoutTables.ReconcileSchema8(db, prior, swapped);
                    var swappedRows = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                    var swappedKeys = swappedRows.Where(row => row.TableName == "market_offer_keys").ToArray();
                    check(swappedKeys.Single(row => row.RecordKey == firstTwo[0].RecordKey).ReadInt64("offer_order")
                            == firstTwo[1].ReadInt64("offer_order")
                        && swappedKeys.Single(row => row.RecordKey == firstTwo[1].RecordKey).ReadInt64("offer_order")
                            == firstTwo[0].ReadInt64("offer_order"),
                        "Reconcile applies the incoming per-kind ordinal swap exactly");
                    var childHashes = swappedRows.Where(row => row.TableName.StartsWith("seller_", StringComparison.Ordinal)
                        || row.TableName == "vehicle_offer_history_notes").Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    check(childrenBeforeSwap.SequenceEqual(childHashes),
                        "Unique-order holder swap updates offer keys without disturbing seller parts, condition, member, or history rows");
                }
                finally { db.Exec("ROLLBACK"); }
                db.Exec("BEGIN");
                var afterSwapRollback = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                db.Exec("COMMIT");
                check(SameRecordHashes(rows, afterSwapRollback),
                    "Holder-swap transaction rollback restores all original typed seller hashes");

                // Commit the sale closure once and verify deterministic readback.
                db.Exec("BEGIN IMMEDIATE");
                try { Schema4CheckoutTables.ReconcileSchema8(db, prior, normalized); db.Exec("COMMIT"); }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                db.Exec("BEGIN");
                var committed = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                db.Exec("COMMIT");
                check(!committed.Any(row => IsOfferRow(row, vehicleKind, deletedId))
                    && committed.Any(row => row.TableName == "prepared_engine_offers" && row.ReadText("offer_id") == appendedOffer.id)
                    && db.Query("PRAGMA foreign_key_check").Count == 0,
                    "Committed reconciliation persists the seller deletion and prepared offer with valid relations");
            }
        }

        static bool IsOfferRow(TypedStateRecord row, int kind, string offerId)
        {
            var fields = row.Fields();
            var offerKind = fields.FirstOrDefault(field => field.Name == "offer_kind");
            var offerKey = fields.FirstOrDefault(field => field.Name == "offer_id");
            return offerKind != null && offerKey != null
                && offerKind.Kind == TypedStateValueKind.Int64 && offerKind.Int64Value == kind
                && offerKey.Kind == TypedStateValueKind.Text && offerKey.TextValue == offerId;
        }

        static bool SameRecordHashes(IReadOnlyList<TypedStateRecord> left, IReadOnlyList<TypedStateRecord> right)
            => left.Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal)
                .SequenceEqual(right.Select(row => row.HashHex()).OrderBy(value => value, StringComparer.Ordinal));

        static void CheckSqlRejectsOwnerSubstitution(SqliteNative db, PlayerProfile owner, Action<bool, string> check)
        {
            bool rejected = false;
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                var car = owner.SelectedCar;
                string otherModel = owner.vehicleStock.listings.First(offer => offer.model != car.vehicleId).model;
                using (var update = db.Prepare("UPDATE owners SET definition_id=? WHERE id=?"))
                    update.Execute(otherModel, car.instanceId);
                var projection = db.Query("SELECT id,kind,definition_id FROM owners ORDER BY id")
                    .Select(row => (Id: row[0], Kind: row[1], Definition: row[2])).ToArray();
                var privateShell = PlayerProfile.NewGame(Now);
                privateShell.catalog = owner.catalog;
                var stored = Schema4CheckoutTables.ReadVehiclePurchaseRows(db);
                try
                {
                    TypedVehiclePurchaseProjection.Restore(privateShell, stored, projection,
                        TypedMarketRecords.CaptureEpoch(owner.inventory.market, owner.vehicleStock));
                }
                catch (InvalidDataException) { rejected = true; }
            }
            finally { db.Exec("ROLLBACK"); }
            check(rejected, "A substituted SQL owner model is rejected against its unchanged typed core");
        }

        static void CheckNativeTuneReadBound(SqliteNative db, Action<bool, string> check)
        {
            bool rejected = false;
            db.Exec("PRAGMA ignore_check_constraints=ON");
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                using (var update = db.Prepare("UPDATE vehicle_dealer_offers SET tune_blob=zeroblob(?)"))
                    update.Execute(TypedActiveTuneRecord.MaximumPayloadBytes + 1);
                try { Schema4CheckoutTables.ReadVehiclePurchaseRows(db); }
                catch (InvalidDataException error) { rejected = error.Message.Contains("configured byte limit", StringComparison.Ordinal); }
            }
            finally
            {
                db.Exec("ROLLBACK");
                db.Exec("PRAGMA ignore_check_constraints=OFF");
            }
            check(rejected, "SQLite native read rejects an oversized tune before materializing its bytes");
        }

        static void CheckSqlRejectsMissingOwner(string path, TypedStateRecord[] rows, Action<bool, string> check)
        {
            SqliteStateStore.CreateSchema8CodecStage(path);
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                bool rejected = false;
                try
                {
                    Schema4CheckoutTables.InsertVehiclePurchaseRows(db, rows);
                    try { db.Exec("COMMIT"); } catch (IOException) { rejected = true; }
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                check(rejected, "Deferred foreign key rejects an owner row without its explicit owners projection");
                check(db.Scalar("SELECT COUNT(*) FROM owned_car_core") == "0"
                    && db.Scalar("SELECT COUNT(*) FROM vehicle_dealer_offers") == "0",
                    "Failed foreign-key transaction rolls back all inserted typed records");
            }
        }

        static void CheckSqlRejectsOversizedBlob(string path, TypedStateRecord[] rows, PlayerProfile owner,
            MechanicalCatalog catalog, Action<bool, string> check)
        {
            SqliteStateStore.CreateSchema8CodecStage(path);
            var victim = rows.First(row => row.TableName == "vehicle_dealer_offers");
            var invalid = ReplaceField(victim, TypedStateField.Blob("tune_blob", new byte[TypedActiveTuneRecord.MaximumPayloadBytes + 1]));
            var badRows = rows.Select(row => ReferenceEquals(row, victim) ? invalid : row).ToArray();
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                bool rejected = false;
                try
                {
                    InsertOwners(db, owner);
                    try { Schema4CheckoutTables.InsertVehiclePurchaseRows(db, badRows); }
                    catch (Exception error) when (error is IOException || error is InvalidDataException) { rejected = true; }
                    if (!rejected) db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                check(rejected, "Schema-8 typed writer and SQL tune blob bound reject an oversized payload before commit");
                check(db.Scalar("SELECT COUNT(*) FROM owned_car_core") == "0",
                    "Oversized blob rejection leaves no owner core rows after rollback");
            }
            bool codecRejected = false;
            try
            {
                var shell = PlayerProfile.NewGame(Now); shell.catalog = catalog;
                TypedVehiclePurchaseProjection.Restore(shell, badRows, Owners(owner),
                    TypedMarketRecords.CaptureEpoch(owner.inventory.market, owner.vehicleStock));
            }
            catch (InvalidDataException) { codecRejected = true; }
            check(codecRejected, "Typed active-tune codec rejects an oversized materialized seller blob");
        }

        static TypedStateRecord ReplaceField(TypedStateRecord source, TypedStateField replacement)
            => new TypedStateRecord(source.TableName, source.RecordKey,
                source.Fields().Select(field => field.Name == replacement.Name ? replacement : field));

        static void InsertOwners(SqliteNative db, PlayerProfile profile)
        {
            using (var insert = db.Prepare("INSERT INTO owners(id,kind,definition_id) VALUES(?,?,?)"))
            {
                foreach (var owner in Owners(profile)) insert.Execute(owner.Id, owner.Kind, owner.Definition);
            }
        }
    }
}
#endif
