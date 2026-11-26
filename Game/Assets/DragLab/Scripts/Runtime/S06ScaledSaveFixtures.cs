using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
#if UNITY_EDITOR
    /// <summary>Creates isolated current-format native replay save fixtures for S06d.</summary>
    public static class S06ScaledSaveFixtures
    {
        const int Seed = 731942;
        const long Clock = 638650000000000000L;
        const int Cash = 100000000;
        const int Reputation = 1000000;

        sealed class FixtureEvidence
        {
            internal int Cars, Spares, Cash, OwnedParts, Engines, MemberRows, MarketSeed, MarketGeneration;
            internal double OilCapacity, OilLitres, CoolantCapacity, CoolantLitres;
            internal string SelectedCarId, SelectedModel, CompatibleDefinitionId, StockDefinitions;
            internal int CompatibleStockRow, CompatibleStockUnits, CompatibleSetUnits, CompatibleQuote;
            internal readonly List<string> CarIds = new List<string>();
            internal readonly List<string> EngineIds = new List<string>();
            internal readonly List<string> PartIds = new List<string>();
            internal readonly List<string> SpareIds = new List<string>();
            internal readonly List<string> MemberIds = new List<string>();
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static string ArgRoot(string[] args)
        {
            int at = Array.IndexOf(args, "--garage-business-report");
            if (at < 0 || at + 1 >= args.Length || string.IsNullOrWhiteSpace(args[at + 1]))
                throw new InvalidOperationException("S06 scaled fixtures require --garage-business-report <isolated reports folder>.");
            string workspace = Directory.GetParent(Application.dataPath).Parent.FullName;
            string reports = Path.GetFullPath(Path.Combine(workspace, "reports"));
            string root = Path.GetFullPath(args[at + 1]);
            string prefix = reports.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Require(root.StartsWith(prefix, StringComparison.OrdinalIgnoreCase), "Fixture output must be isolated under the workspace reports directory.");
            return root;
        }

        static void WriteUtf8Lf(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text.Replace("\r\n", "\n").Replace('\r', '\n'), new UTF8Encoding(false));
        }

        static PlayerProfile CreateProfile(MechanicalCatalog catalog, VehicleDefinition[] authored, int carCount, int spareCount)
        {
            var profile = PlayerProfile.NewGame(Clock);
            profile.catalog = catalog;
            profile.cash = Cash;
            profile.reputation = Reputation;
            profile.driving = StartingPreferences.Create();
            profile.lastEconomyUtcTicks = Clock;
            profile.idleClaimUtcTicks = Clock;
            profile.firstPurchasePending = true;
            VehicleListings.Initialize(profile, catalog, Seed);

            // Buy an actual seeded starter listing first. Its model is identical in all nine cases.
            var starter = profile.vehicleStock.listings
                .Where(offer => offer.firstStarter && offer.model == "starter-hatch")
                .OrderBy(offer => offer.listingId, StringComparer.Ordinal).FirstOrDefault();
            if (starter == null)
                starter = profile.vehicleStock.listings.Where(offer => offer.firstStarter)
                    .OrderBy(offer => offer.model, StringComparer.Ordinal).FirstOrDefault();
            Require(starter != null, "Seeded opening shortlist has no buyable starter offer.");
            string selectedId = VehicleCollection.Buy(profile, catalog, starter);

            // Use one deterministic authored model order, excluding the selected model.
            var models = authored.Select(v => v.spec.id).Where(id => id != profile.SelectedCar.vehicleId)
                .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            Require(models.Length > 0 || carCount == 1, "No authored models are available for the requested physical roster.");
            for (int i = 0; i < carCount - 1; i++)
            {
                string model = models[i % models.Length];
                var offer = profile.vehicleStock.listings.FirstOrDefault(item => !item.used && item.model == model);
                Require(offer != null, "Seeded current vehicle market lacks authored new-car offer " + model + ".");
                VehicleCollection.Buy(profile, catalog, offer);
            }
            VehicleCollection.Select(profile, selectedId);

            var selected = profile.SelectedCar;
            var selectedSpec = catalog.Spec(selected.vehicleId);
            selected.fluids.oilLitres = Math.Max(0, selectedSpec.fluids.oilCapacityLitres - 2.0);
            selected.fluids.coolantLitres = Math.Max(0, selectedSpec.fluids.coolantCapacityLitres - 2.0);
            Require(selectedSpec.fluids.oilCapacityLitres - selected.fluids.oilLitres >= 1.0 &&
                selectedSpec.fluids.coolantCapacityLitres - selected.fluids.coolantLitres >= 1.0,
                "Selected car does not have room for the upcoming oil and coolant refill replay.");

            if (spareCount > 0)
            {
                var body = selected.installed.slots.Select(binding => profile.parts.First(part => part.instanceId == binding.partInstanceId))
                    .FirstOrDefault(part => catalog.Find(part.definitionId).category == PartCategory.Body ||
                        catalog.Find(part.definitionId).category == PartCategory.Accessories);
                Require(body != null, "Selected authored build has no complete body/accessory instance for spares.");
                for (int i = 0; i < spareCount; i++)
                {
                    var spare = body.Copy();
                    spare.instanceId = "s06-scaled/" + carCount.ToString(CultureInfo.InvariantCulture) + "/" + spareCount.ToString(CultureInfo.InvariantCulture) + "/spare/" + i.ToString("D3", CultureInfo.InvariantCulture);
                    spare.location = PartLocation.Inventory;
                    spare.ownerId = "";
                    spare.slot = "";
                    spare.storageId = SharedInventory.Garage;
                    if (spare.condition.elements != null)
                        for (int member = 0; member < spare.condition.elements.Length; member++)
                            if (spare.condition.elements[member] != null)
                                spare.condition.elements[member].id = spare.instanceId + "/member/" + member.ToString("D3", CultureInfo.InvariantCulture);
                    profile.parts.Add(spare);
                }
            }

            Require(profile.cars.Count == carCount, "Purchased roster count differs from workload key.");
            Require(profile.parts.Count(part => part.location == PartLocation.Inventory) == spareCount, "Typed spare count differs from workload key.");
            Require(MechanicsOwnership.Validate(profile, catalog) == null, "Current typed ownership validation rejected workload " + carCount + "/" + spareCount + ".");
            return profile;
        }

        static FixtureEvidence VerifyProfile(PlayerProfile profile, int carCount, int spareCount, MechanicalCatalog catalog)
        {
            Require(profile != null && profile.catalog != null, "Loaded fixture is missing its current catalog binding.");
            Require(profile.revision >= 0 && profile.storageCommit > 0, "Fixture is not bound to a durable SQLite commit.");
            Require(profile.vehicleStock != null && profile.vehicleStock.seed == Seed && profile.inventory.market != null &&
                profile.inventory.market.seed == Seed && profile.inventory.market.seed == profile.vehicleStock.seed &&
                profile.inventory.market.generation == profile.vehicleStock.generation,
                "Reloaded vehicle and parts stock epochs do not match the pinned seed/generation.");
            Require(profile.lastEconomyUtcTicks == Clock && profile.idleClaimUtcTicks == Clock &&
                profile.business != null && profile.business.accruedThroughUtcTicks == Clock,
                "Reloaded economy clock differs from the pinned fixture clock.");
            Require(profile.cars.Count == carCount && profile.parts.Count(item => item.location == PartLocation.Inventory) == spareCount,
                "Reloaded roster/spare counts do not match workload key.");
            Require(MechanicsOwnership.Validate(profile, catalog) == null, "Reloaded fixture failed current ownership validation.");
            Require(profile.cars.Select(car => car.instanceId).Distinct(StringComparer.Ordinal).Count() == carCount,
                "Reloaded car identities are not unique.");
            Require(profile.engines.Select(engine => engine.instanceId).Distinct(StringComparer.Ordinal).Count() == profile.engines.Count &&
                profile.parts.Select(part => part.instanceId).Distinct(StringComparer.Ordinal).Count() == profile.parts.Count,
                "Reloaded engine/part identities are not unique.");
            var memberIds = profile.parts.SelectMany(part => part.condition?.elements ?? Array.Empty<EngineElement>())
                .Where(member => member != null).Select(member => member.id).ToArray();
            Require(memberIds.All(id => !string.IsNullOrWhiteSpace(id)) && memberIds.Distinct(StringComparer.Ordinal).Count() == memberIds.Length,
                "Reloaded physical member identities are missing or duplicated.");

            var selected = profile.SelectedCar;
            Require(selected != null && selected.instanceId == profile.selectedOwnedVehicleId,
                "Selected replay car identity is missing or inconsistent.");
            var spec = catalog.Spec(selected.vehicleId);
            Require(spec.fluids.oilCapacityLitres - selected.fluids.oilLitres >= 1.0 &&
                spec.fluids.coolantCapacityLitres - selected.fluids.coolantLitres >= 1.0,
                "Reloaded selected car has insufficient oil/coolant refill capacity.");

            PartDefinition compatible = null;
            NewPartStock stock = null;
            int needed = 0, quote = 0;
            foreach (var row in profile.inventory.market.parts.Where(item => item != null && item.units > 0))
            {
                foreach (string id in row.definitions)
                {
                    var definition = catalog.Find(id);
                    if (definition == null || !catalog.Fits(spec, definition) || definition.price <= 0) continue;
                    int count = PartsMarket.Count(profile, selected, definition);
                    if (count > row.units) continue;
                    var line = new PartCartLine { definitionId = definition.id, quantity = 1, install = true, action = CartAction.NewSet };
                    try
                    {
                        int candidate = PartCart.Total(profile, selected.instanceId, new[] { line }, ValuationPolicy.Defaults(), Clock + 1);
                        if (candidate <= 0 || candidate > profile.cash) continue;
                        compatible = definition; stock = row; needed = count; quote = candidate; break;
                    }
                    catch (InvalidOperationException) { }
                }
                if (compatible != null) break;
            }
            Require(compatible != null && stock != null, "Generated live market has no positive-stock, selected-car-compatible, nonempty cart-ready product.");

            return new FixtureEvidence
            {
                Cars = carCount,
                Spares = spareCount,
                OwnedParts = profile.parts.Count,
                Engines = profile.engines.Count,
                MemberRows = profile.parts.Sum(part => part.condition?.elements?.Length ?? 0),
                MarketSeed = profile.inventory.market.seed,
                MarketGeneration = profile.inventory.market.generation,
                OilCapacity = spec.fluids.oilCapacityLitres,
                OilLitres = selected.fluids.oilLitres,
                CoolantCapacity = spec.fluids.coolantCapacityLitres,
                CoolantLitres = selected.fluids.coolantLitres,
                Cash = profile.cash,
                SelectedCarId = selected.instanceId,
                SelectedModel = selected.vehicleId,
                CompatibleDefinitionId = compatible.id,
                CompatibleStockRow = profile.inventory.market.parts.IndexOf(stock),
                StockDefinitions = string.Join("|", stock.definitions),
                CompatibleStockUnits = stock.units,
                CompatibleSetUnits = needed,
                CompatibleQuote = quote,
            }.With(profile);
        }

        static FixtureEvidence With(this FixtureEvidence evidence, PlayerProfile profile)
        {
            evidence.CarIds.AddRange(profile.cars.Select(car => car.instanceId));
            evidence.EngineIds.AddRange(profile.engines.Select(engine => engine.instanceId));
            evidence.PartIds.AddRange(profile.parts.Select(part => part.instanceId));
            evidence.SpareIds.AddRange(profile.parts.Where(part => part.location == PartLocation.Inventory).Select(part => part.instanceId));
            foreach (var part in profile.parts)
            {
                evidence.MemberIds.AddRange((part.condition?.elements ?? Array.Empty<EngineElement>()).Where(member => member != null).Select(member => member.id));
            }
            return evidence;
        }

        static string Csv(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

        static string Sha256File(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        static string SettingsSummary(DriverSettings settings)
            => "shift=" + settings.shifting + ";launch=" + settings.launch + ";simulation=" + settings.simulationDifficulty +
                ";wear=" + settings.wearMode + ";fuel=" + settings.fuelUsage + ";fluidDepletion=" + settings.fluidDepletion +
                ";fluidAging=" + settings.fluidAging + ";condition=" + settings.conditionEffects + ";service=" + settings.serviceAssist +
                ";guaranteedParts=" + settings.guaranteedFittingParts;

        public static void RunStandalone()
        {
            var args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("--garage-business-report"))
                throw new InvalidOperationException("S06 scaled fixtures run only in an isolated Unity batch Editor with --garage-business-report.");

            string root = ArgRoot(args);
            string fixtureRoot = Path.Combine(root, "s06-scaled-save-fixtures");
            Require(!Directory.Exists(fixtureRoot), "Refusing to overwrite an existing fixture archive. Choose a new isolated report folder.");
            Directory.CreateDirectory(fixtureRoot);
            var oldPath = ProfileStore.VerificationPath;
            string manifest = "cars,spares,caseDirectory,sqliteFile,backupFile,settingsFile,schema,seed,clockTicks,settings,selectedCarId,selectedModel,carIds,engineIds,partIds,spareIds,memberIds,ownedPartCount,engineCount,memberCount,marketSeed,marketGeneration,oilCapacity,oilLitres,coolantCapacity,coolantLitres,compatibleDefinition,stockRowIndex,stockUnits,compatibleSetUnits,stockDefinitions,cartQuote,cash,sqliteSha256,backupSha256,settingsSha256\n";
            string expectedSelectedModel = null;
            try
            {
                var authored = Resources.LoadAll<VehicleDefinition>("Data/Vehicles");
                Require(authored != null && authored.Length > 0, "No authored vehicle definitions are available.");
                var catalog = MechanicsTransactions.Catalog();
                foreach (int cars in new[] { 1, 5, 20 })
                foreach (int spares in new[] { 0, 24, 96 })
                {
                    string caseName = cars.ToString(CultureInfo.InvariantCulture) + "cars-" + spares.ToString(CultureInfo.InvariantCulture) + "spares";
                    string caseDirectory = Path.Combine(fixtureRoot, caseName);
                    Directory.CreateDirectory(caseDirectory);
                    string name = "save-slot-1.sqlite3";
                    string path = Path.Combine(caseDirectory, name);
                    string backupPath = path + ".bak";
                    string settingsPath = Path.Combine(caseDirectory, "driving-settings.json");
                    Require(!File.Exists(path), "Refusing to overwrite archived fixture " + path + ". Choose a new isolated report folder.");

                    var created = CreateProfile(catalog, authored, cars, spares);
                    string expectedSelectedId = created.SelectedCar.instanceId;
                    string selectedModel = created.SelectedCar.vehicleId;
                    ProfileStore.VerificationPath = path;
                    Require(ProfileStore.TrySave(created), "Current SQLite save failed: " + ProfileStore.Status);
                    ProfileStore.Flush();
                    Require(File.Exists(path), "Current SQLite save did not create the expected fixture file.");
                    Require(File.Exists(backupPath), "Current SQLite save did not create its required recovery backup.");
                    Require(File.Exists(settingsPath), "Current SQLite save did not create its driving-settings sibling.");
                    using (var db = new SqliteNative(path, true))
                    {
                        Require(db.Scalar("PRAGMA user_version") == SqliteStateStore.SchemaVersion.ToString(CultureInfo.InvariantCulture), "Fixture is not on the current SQLite schema.");
                        Require(db.Scalar("PRAGMA application_id") == SqliteStateStore.ApplicationId.ToString(CultureInfo.InvariantCulture), "Fixture is not a DragLab SQLite save.");
                        Require(db.Scalar("PRAGMA quick_check") == "ok", "SQLite quick_check rejected the fixture.");
                    }
                    SqliteStateStore.Invalidate();
                    var loaded = ProfileStore.Load();
                    var evidence = VerifyProfile(loaded, cars, spares, loaded.catalog);
                    Require(loaded.SelectedCar.instanceId == expectedSelectedId && loaded.SelectedCar.vehicleId == selectedModel,
                        "Reload changed the selected car identity or model.");
                    Require(loaded.driving.HasSameValues(created.driving) && loaded.difficulty == created.difficulty,
                        "Reload changed the exact driving/simulation settings from the persisted sibling.");
                    Require(evidence.CarIds.SequenceEqual(created.cars.Select(car => car.instanceId)) &&
                        evidence.EngineIds.SequenceEqual(created.engines.Select(engine => engine.instanceId)) &&
                        evidence.PartIds.SequenceEqual(created.parts.Select(part => part.instanceId)) &&
                        evidence.MemberIds.SequenceEqual(created.parts.SelectMany(part => part.condition?.elements ?? Array.Empty<EngineElement>())
                            .Where(member => member != null).Select(member => member.id)),
                        "Reload changed one or more car, engine, part, or member identities.");
                    if (expectedSelectedModel == null) expectedSelectedModel = selectedModel;
                    else Require(string.Equals(expectedSelectedModel, selectedModel, StringComparison.Ordinal),
                        "Fixed market seed selected a different starter model across workload sizes.");
                    ProfileStore.Flush();

                    manifest += string.Join(",", new[]
                    {
                        cars.ToString(CultureInfo.InvariantCulture), spares.ToString(CultureInfo.InvariantCulture), Csv(caseName), Csv(name),
                        Csv(Path.GetFileName(backupPath)), Csv(Path.GetFileName(settingsPath)),
                        SqliteStateStore.SchemaVersion.ToString(CultureInfo.InvariantCulture), Seed.ToString(CultureInfo.InvariantCulture),
                        Clock.ToString(CultureInfo.InvariantCulture), Csv(SettingsSummary(loaded.driving)), Csv(evidence.SelectedCarId),
                        Csv(evidence.SelectedModel), Csv(string.Join("|", evidence.CarIds)), Csv(string.Join("|", evidence.EngineIds)),
                        Csv(string.Join("|", evidence.PartIds)), Csv(string.Join("|", evidence.SpareIds)), Csv(string.Join("|", evidence.MemberIds)),
                        evidence.OwnedParts.ToString(CultureInfo.InvariantCulture), evidence.Engines.ToString(CultureInfo.InvariantCulture),
                        evidence.MemberRows.ToString(CultureInfo.InvariantCulture), evidence.MarketSeed.ToString(CultureInfo.InvariantCulture),
                        evidence.MarketGeneration.ToString(CultureInfo.InvariantCulture),
                        evidence.OilCapacity.ToString("R", CultureInfo.InvariantCulture), evidence.OilLitres.ToString("R", CultureInfo.InvariantCulture),
                        evidence.CoolantCapacity.ToString("R", CultureInfo.InvariantCulture), evidence.CoolantLitres.ToString("R", CultureInfo.InvariantCulture),
                        Csv(evidence.CompatibleDefinitionId), evidence.CompatibleStockRow.ToString(CultureInfo.InvariantCulture),
                        evidence.CompatibleStockUnits.ToString(CultureInfo.InvariantCulture), evidence.CompatibleSetUnits.ToString(CultureInfo.InvariantCulture),
                        Csv(evidence.StockDefinitions), evidence.CompatibleQuote.ToString(CultureInfo.InvariantCulture), evidence.Cash.ToString(CultureInfo.InvariantCulture),
                        Sha256File(path), Sha256File(backupPath), Sha256File(settingsPath)
                    }) + "\n";
                }
                WriteUtf8Lf(Path.Combine(fixtureRoot, "manifest.csv"), manifest);
                WriteUtf8Lf(Path.Combine(fixtureRoot, "verification.txt"),
                    "S06 scaled native replay fixtures\n" +
                    "format=current SQLite only\n" +
                    "schema=" + SqliteStateStore.SchemaVersion.ToString(CultureInfo.InvariantCulture) + "\n" +
                    "seed=" + Seed.ToString(CultureInfo.InvariantCulture) + "\n" +
                    "clockTicks=" + Clock.ToString(CultureInfo.InvariantCulture) + "\n" +
                    "cases=1,5,20 cars x 0,24,96 complete inventory parts\n" +
                    "creation=VehicleCollection.Buy + typed PartInstance.Copy spare creation\n" +
                    "persistence=ProfileStore.TrySave / Flush / current-schema SQLite / ProfileStore.Load\n" +
                    "simulation=" + Csv(SettingsSummary(StartingPreferences.Create())) + "\n" +
                    "replay=not run by fixture generator\n");
                Debug.Log("S06 scaled fixtures written to " + fixtureRoot);
            }
            finally
            {
                ProfileStore.Flush();
                SqliteStateStore.Invalidate();
                if (ProfileStore.VerificationPath != oldPath) ProfileStore.VerificationPath = oldPath;
            }
        }
    }
#endif
}
