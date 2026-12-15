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
    /// <summary>Focused selected-owner storage checks for the S10b saved setup load transaction.</summary>
    public static class SetupLoadStorageChecks
    {
        const string Slot = "s10b_setup_load_storage";
        static int checks;
        static StringBuilder report;

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S10b setup-load storage check failed: " + label);
            checks++;
            report.AppendLine("PASS|" + label);
        }

        static string Meta(string path, string key)
        {
            using (var db = new SqliteNative(path, true)) return db.Scalar("SELECT value FROM state_meta WHERE name=?", key);
        }

        static PlayerProfile NewProfile(MechanicalCatalog catalog)
        {
            var profile = PlayerProfile.New(DateTime.UtcNow.Ticks);
            profile.catalog = catalog;
            MechanicsOwnership.Ensure(profile, catalog);
            profile.cash = 987654;
            profile.reputation = 1000;
            var vehicle = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(row => row.spec.id, StringComparer.Ordinal).First();
            VehicleCollection.Buy(profile, catalog, new VehicleOffer { model = vehicle.spec.id, price = 1, reputation = 0,
                stock = vehicle.CreateStockTune(), paint = "#FFFFFF" });
            MechanicsOwnership.Ensure(profile, catalog);

            // Save a blueprint that needs a part the owner no longer has. The
            // accepted review must purchase it while preserving the other car's hold.
            var car = profile.SelectedCar;
            string owned = profile.componentsPart(PartCategory.HeadIntake).instanceId;
            string upgraded = PartOperations.Buy(profile, catalog, car.instanceId,
                catalog.Id(car.vehicleId, PartCategory.HeadIntake, 1), true);
            string purchasedDefinition = profile.parts.Single(part => part.instanceId == upgraded).definitionId;
            string ownedExhaust = profile.componentsPart(PartCategory.Exhaust).instanceId;
            string exhaustDefinition = null;
            string upgradedExhaust = null;
            var exhaust = Enumerable.Range(1, 4).Select(stage => catalog.Find(catalog.Id(car.vehicleId, PartCategory.Exhaust, stage)))
                .FirstOrDefault(definition => definition != null && definition.id != profile.parts.Single(part => part.instanceId == ownedExhaust).definitionId &&
                    definition.reputationRequired <= profile.reputation && catalog.Fits(catalog.Spec(car.vehicleId), definition));
            if (exhaust != null)
            {
                upgradedExhaust = PartOperations.Buy(profile, catalog, car.instanceId, exhaust.id, true);
                exhaustDefinition = profile.parts.Single(part => part.instanceId == upgradedExhaust).definitionId;
            }
            string setupId = SavedSetups.Save(profile, car.instanceId, "Storage load purchase", SetupScope.WholeCar);
            PartOperations.Install(profile, catalog, car.instanceId, owned);
            if (upgradedExhaust != null) PartOperations.Install(profile, catalog, car.instanceId, ownedExhaust);
            PartOperations.Sell(profile, catalog, upgraded);
            if (upgradedExhaust != null) PartOperations.Sell(profile, catalog, upgradedExhaust);
            foreach (var row in profile.inventory.market.parts.Where(row => row.definitions.Contains(purchasedDefinition, StringComparer.Ordinal)))
                row.units = 0;
            foreach (var row in profile.inventory.market.parts.Where(row => exhaustDefinition != null && row.definitions.Contains(exhaustDefinition, StringComparer.Ordinal)))
            {
                row.units = 2;
                row.initialUnits = Math.Max(2, row.initialUnits);
                row.discovered = true;
            }

            var heldFor = profile.cars.FirstOrDefault(candidate => candidate.instanceId != car.instanceId);
            if (heldFor != null)
            {
                var supply = profile.inventory.market.parts
                    .SelectMany(stock => stock.definitions.Select(id => (Stock: stock, Definition: catalog.Find(id))))
                    .FirstOrDefault(row => row.Definition != null && row.Definition.id != purchasedDefinition && row.Definition.id != exhaustDefinition &&
                        row.Definition.reputationRequired <= profile.reputation &&
                        catalog.Fits(catalog.Spec(heldFor.vehicleId), row.Definition));
                if (supply.Definition != null)
                {
                    supply.Stock.units = Math.Max(1, supply.Stock.units);
                    supply.Stock.initialUnits = Math.Max(supply.Stock.units, supply.Stock.initialUnits);
                    supply.Stock.discovered = true;
                    CartReservations.Capture(profile, heldFor.instanceId,
                        new[] { new PartCartLine { action = CartAction.NewSet, definitionId = supply.Definition.id, quantity = 1 } });
                }
            }
            if (profile.savedSetups.All(setup => setup.id != setupId)) throw new InvalidDataException("Setup fixture was not retained.");
            if (profile.inventory.cart == null || profile.inventory.cart.lines == null || profile.inventory.cart.lines.Count == 0)
                throw new InvalidDataException("Setup fixture requires an unrelated durable stock hold.");
            return profile;
        }

        static TypedSetupLoadCommand Command(PlayerProfile profile, TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt owner, string operationId)
        {
            var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId,
                profile.savedSetups.Last().id, true);
            return TypedSetupLoadCommand.Prepare(profile, acceptance, binding, owner, operationId, DateTime.UtcNow.Ticks);
        }

        static void CopyDatabase(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (var db = new SqliteNative(source, true)) db.Backup(destination);
            using var copy = new SqliteNative(destination);
            if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete") throw new IOException("The setup-load fixture could not be sealed.");
            string authoritySource = source + SqliteStateStore.SelectedSchema7AuthoritySuffix;
            if (!File.Exists(authoritySource)) throw new IOException("The source setup-load fixture has no established schema-7 authority marker.");
            File.Copy(authoritySource, destination + SqliteStateStore.SelectedSchema7AuthoritySuffix, true);
        }

        static (string Family, string Key, string Hash)[] UnchangedRows(string path, TypedSetupLoadCommand command)
        {
            var changed = command.Rows.Select(row => row.Key.TableName + "\u001f" + row.Key.RecordKey)
                .Append(command.OperationReceipt.TableName + "\u001f" + command.OperationReceipt.RecordKey).ToArray();
            using (var db = new SqliteNative(path, true))
            return db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family<>'profile_economy' ORDER BY family,record_key")
                    .Where(row => !changed.Contains(row[0] + "\u001f" + row[1], StringComparer.Ordinal))
                    .Select(row => (row[0], row[1], row[2])).ToArray();
        }

        static void VerifySuccessAndReplay(string path, MechanicalCatalog catalog)
        {
            var state = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var profile = state.LoadedProfile;
            var car = profile.SelectedCar;
            string carId = car.instanceId;
            var engine = profile.engines.Single(row => row.instanceId == car.engineAssemblyId);
            var engineTune = engine.tune.Copy();
            var fluids = car.fluids.Copy();
            var fuel = car.fuel.Copy();
            long paidClock = profile.lastEconomyUtcTicks;
            int cash = profile.cash;
            string economyHistoryBefore;
            using (var db = new SqliteNative(path, true)) economyHistoryBefore = db.Scalar("SELECT COUNT(*) FROM economy_receipts");
            string holdBefore = JsonUtility.ToJson(profile.inventory.cart);
            Check(profile.inventory.cart != null && profile.inventory.cart.lines != null && profile.inventory.cart.lines.Count > 0,
                "paid setup fixture contains an unrelated car's persisted hold before acceptance");
            string[] retainedPartIds = profile.parts.Select(row => row.instanceId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            string setupId = profile.savedSetups.Last().id;
            var acceptance = SetupLoadAcceptance.Capture(profile, carId, setupId, true);
            var preview = SavedSetups.Preview(profile, carId, setupId);
            var binding = new TypedSaveSlotBinding(path, Slot, state.OwnerReceipt.Generation);
            var command = TypedSetupLoadCommand.Prepare(profile, acceptance, binding, state.OwnerReceipt,
                "s10b-success", DateTime.UtcNow.Ticks);
            var mismatchedReplay = TypedSetupLoadCommand.Prepare(profile, acceptance, binding, state.OwnerReceipt,
                "s10b-success", DateTime.UtcNow.Ticks + 100);
            Check(command.Rows.Count > 0 && command.EconomyBefore.HashHex() != command.EconomyAfter.HashHex() &&
                command.OperationReceipt != null && command.GeneratedIds.All(id => !string.IsNullOrWhiteSpace(id)) &&
                command.GeneratedIds.Distinct(StringComparer.Ordinal).Count() == command.GeneratedIds.Count,
                "prepared setup load has typed row deltas, cash post-image and operation receipt");
            int quotedLocal = preview.lines.Where(line => line.purchase && line.supply != null).Sum(line => line.supply.localUnits) +
                preview.tires.Where(line => line.purchase && line.supply != null).Sum(line => line.supply.localUnits);
            int quotedExpress = preview.lines.Where(line => line.purchase && line.supply != null).Sum(line => line.supply.expressUnits) +
                preview.tires.Where(line => line.purchase && line.supply != null).Sum(line => line.supply.expressUnits);
            Check(acceptance.TotalCost > 0 && preview.deliveryFee > 0 && quotedLocal > 0 && quotedExpress > 0,
                "accepted buy and load quote combines stocked units with priced express delivery");
            var expressOnly = command.Inputs.Supply.First(supply => supply.Quote.LocalUnits == 0 && supply.Quote.ExpressUnits > 0);
            var shelf = profile.inventory.market.parts[expressOnly.Position];
            int originalRate = shelf.deliveryPercent;
            bool changedExpressStale = false;
            try
            {
                shelf.deliveryPercent = originalRate == 10 ? 9 : originalRate + 1;
                try { acceptance.ValidateBeforePublication(profile); }
                catch (InvalidOperationException) { changedExpressStale = true; }
            }
            finally { shelf.deliveryPercent = originalRate; }
            Check(changedExpressStale, "a same-revision express-only shelf change blocks live publication even without a stock debit");
            Check(SqliteStateStore.VerifySetupLoadOriginalInputs(binding, state.OwnerReceipt, command.Inputs),
                "the exact durable owner and inputs can be verified without a setup write");
            var preserved = UnchangedRows(path, command);
            var committed = SqliteStateStore.CommitSetupLoad(command);
            Check(committed.Status == TypedCheckoutCommitStatus.Committed && committed.DurableCommit == state.Commit + 1,
                "scoped setup load commits exactly one selected-owner revision / " + committed.Status + " " + committed.Error);

            var after = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var applied = after.LoadedProfile;
            Check(applied.cash == cash - acceptance.TotalCost && applied.lastEconomyUtcTicks == paidClock,
                "buy and load debits the accepted total without advancing the paid clock");
            Check(applied.SelectedCar.instanceId == carId && applied.SelectedCar.fuel.litres == fuel.litres &&
                applied.SelectedCar.fluids.oilLitres == fluids.oilLitres && applied.SelectedCar.fluids.coolantLitres == fluids.coolantLitres,
                "selected car identity, fuel and fluids survive the setup load");
            Check(ReservedBuildValues.SameTuneValues(applied.engines.Single(row => row.instanceId == engine.instanceId).tune, engineTune),
                "mounted engine assembly tune remains unchanged");
            Check(JsonUtility.ToJson(applied.inventory.cart) == holdBefore,
                "another car's durable cart hold and reservation survive setup load");
            Check(retainedPartIds.All(id => applied.parts.Any(row => row.instanceId == id)) &&
                applied.parts.Any(row => row.location == PartLocation.Inventory),
                "existing part identities remain owned, including displaced fitted hardware");
            Check(preserved.SequenceEqual(UnchangedRows(path, command)),
                "all authenticated rows outside setup ownership, stock, economy and receipt deltas are unchanged");
            using (var db = new SqliteNative(path, true))
                Check(db.Scalar("SELECT COUNT(*) FROM economy_receipts") == economyHistoryBefore,
                    "setup purchase creates no paid economy-history entry");

            SqliteStateStore.DrainBackups();
            var backup = SqliteStateStore.ReadSelectedAuthority(path + ".bak", catalog);
            Check(backup.Commit == after.Commit && backup.LoadedProfile.cash == applied.cash &&
                Meta(path, "records_digest") == Meta(path + ".bak", "records_digest"),
                "recovery copy retains the exact setup-load owner commit and digest");
            var replay = SqliteStateStore.CommitSetupLoad(command);
            Check(replay.Status == TypedCheckoutCommitStatus.Replayed && replay.DurableCommit == after.Commit,
                "same operation identity returns the retained setup receipt without a second revision");
            Check(SqliteStateStore.CommitSetupLoad(mismatchedReplay).Status == TypedCheckoutCommitStatus.IntentMismatch,
                "same operation identity with a different accepted timestamp fails intent matching");
            Check(SqliteStateStore.VerifyRecoveredSetupLoad(command, after.OwnerReceipt),
                "recovery verifier authenticates setup ownership, stock and receipt post-images");
        }

        static void VerifyRollbackAndLostAck(string source, string parent, MechanicalCatalog catalog)
        {
            foreach (string stage in new[] { "setup-load:after-begin", "setup-load:after-state-rows", "setup-load:before-commit" })
            {
                string path = Path.Combine(parent, "rollback-" + stage.Substring(stage.LastIndexOf(':') + 1), "save-" + Slot + ".v4.sqlite3");
                CopyDatabase(source, path);
                var before = SqliteStateStore.ReadSelectedAuthority(path, catalog);
                var command = Command(before.LoadedProfile,
                    new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation), before.OwnerReceipt, "s10b-rollback-" + stage);
                string digest = Meta(path, "records_digest");
                SqliteStateStore.FailureInjection = label => { if (label == stage) throw new IOException("Injected setup-load boundary " + stage); };
                TypedCheckoutWriteOutcome outcome;
                try { outcome = SqliteStateStore.CommitSetupLoad(command); }
                finally { SqliteStateStore.FailureInjection = null; }
                SqliteStateStore.Invalidate();
                var after = SqliteStateStore.ReadSelectedAuthority(path, catalog);
                Check(after.Commit == before.Commit && after.OwnerReceipt.LedgerRevision == before.OwnerReceipt.LedgerRevision &&
                    Meta(path, "records_digest") == digest && after.LoadedProfile.cash == before.LoadedProfile.cash,
                    stage + " rolls back setup, stock, cash and authenticated owner rows");
                var rolledBack = SqliteStateStore.ReconcileSetupLoad(command);
                Check(rolledBack.Status == TypedCheckoutCommitStatus.NotCommitted && rolledBack.OwnerUnchanged,
                    stage + " reconciles to the exact unchanged owner before-image");
                if (stage != "setup-load:after-begin")
                    Check(outcome.Status == TypedCheckoutCommitStatus.Rejected && outcome.OwnerUnchanged,
                        stage + " reports a verified atomic rollback");
            }

            string lostPath = Path.Combine(parent, "lost-ack", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, lostPath);
            var owner = SqliteStateStore.ReadSelectedAuthority(lostPath, catalog);
            var lost = Command(owner.LoadedProfile, new TypedSaveSlotBinding(lostPath, Slot, owner.OwnerReceipt.Generation),
                owner.OwnerReceipt, "s10b-lost-ack");
            SqliteStateStore.FailureInjection = label => { if (label == "setup-load:after-commit") throw new IOException("Injected lost acknowledgement"); };
            TypedCheckoutWriteOutcome uncertain;
            try { uncertain = SqliteStateStore.CommitSetupLoad(lost); }
            finally { SqliteStateStore.FailureInjection = null; }
            SqliteStateStore.Invalidate();
            var reconciled = SqliteStateStore.ReconcileSetupLoad(lost);
            Check(uncertain.Status == TypedCheckoutCommitStatus.OutcomeUnknown && reconciled.Status == TypedCheckoutCommitStatus.Replayed,
                "lost acknowledgement is reconciled from the committed setup receipt");
            var recovered = SqliteStateStore.ReadSelectedAuthority(lostPath, catalog);
            Check(SqliteStateStore.VerifyRecoveredSetupLoad(lost, recovered.OwnerReceipt),
                "lost-ack recovery authenticates the exact committed owner and setup post-images");
        }

        static void VerifyStaleReview(string source, string parent, MechanicalCatalog catalog)
        {
            string path = Path.Combine(parent, "stale-review", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, path);
            var state = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var profile = state.LoadedProfile;
            string setupId = profile.savedSetups.Last().id;
            var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId, setupId, true);
            profile.savedSetups.Last().tune.launchRpm += 100;
            bool stale = false;
            try
            {
                TypedSetupLoadCommand.Capture(profile, acceptance,
                    new TypedSaveSlotBinding(path, Slot, state.OwnerReceipt.Generation), state.OwnerReceipt,
                    "s10b-stale-blueprint", DateTime.UtcNow.Ticks);
            }
            catch (InvalidOperationException) { stale = true; }
            Check(stale, "same-revision blueprint edits invalidate the captured setup acceptance");
        }

        static void VerifyWinnerAndUnitStaleness(string source, MechanicalCatalog catalog)
        {
            var state = SqliteStateStore.ReadSelectedAuthority(source, catalog);
            string setupId = state.LoadedProfile.savedSetups.Last().id;
            string carId = state.LoadedProfile.SelectedCar.instanceId;
            string headDefinition = state.LoadedProfile.savedSetups.Last().parts
                .Single(part => part.slot == "HeadIntake").definitionId;
            var binding = new TypedSaveSlotBinding(source, Slot, state.OwnerReceipt.Generation);

            var owner = SqliteStateStore.ReadSelectedAuthority(source, catalog).LoadedProfile;
            if (owner.inventory.cart != null) CartReservations.Clear(owner);
            var candidates = owner.parts.Where(part => part.definitionId == headDefinition && part.location == PartLocation.Inventory).ToList();
            while (candidates.Count < 2)
            {
                string id = PartOperations.Buy(owner, catalog, carId, headDefinition, false);
                candidates.Add(owner.parts.Single(part => part.instanceId == id));
            }
            for (int index = 0; index < candidates.Count; index++)
                candidates[index].condition.health = index == 0 ? .4f : index == 1 ? .7f : .3f;
            owner.revision = state.OwnerReceipt.LedgerRevision;
            owner.storageCommit = state.OwnerReceipt.CommitId;
            string winnerBefore = SavedSetups.Preview(owner, carId, setupId).lines
                .Single(line => line.category == PartCategory.HeadIntake).itemId;
            var acceptance = SetupLoadAcceptance.Capture(owner, carId, setupId, true);
            candidates[0].condition.health = .9f;
            string winnerAfter = SavedSetups.Preview(owner, carId, setupId).lines
                .Single(line => line.category == PartCategory.HeadIntake).itemId;
            bool staleWinner = false;
            try { TypedSetupLoadCommand.Capture(owner, acceptance, binding, state.OwnerReceipt,
                "s10b-runner-up-stale", DateTime.UtcNow.Ticks); }
            catch (InvalidOperationException) { staleWinner = true; }
            Check(winnerBefore == candidates[1].instanceId && winnerAfter == candidates[0].instanceId && staleWinner &&
                owner.revision == state.OwnerReceipt.LedgerRevision,
                "same-revision health gain by a non-winning owned part changes the winner and invalidates acceptance before storage");

            owner = SqliteStateStore.ReadSelectedAuthority(source, catalog).LoadedProfile;
            if (owner.inventory.cart != null) CartReservations.Clear(owner);
            var blueprint = owner.savedSetups.Last();
            var wheelPart = blueprint.parts.Single(part => part.slot == "Wheels");
            var mountedWheels = owner.componentsPart(PartCategory.Wheels);
            int corner = Enumerable.Range(0, 4).First(index => WheelFitments.DefinitionId(mountedWheels, index) == wheelPart.wheelDefinitions[index]);
            string currentWheel = wheelPart.wheelDefinitions[corner];
            var alternate = Enumerable.Range(0, 8).Select(stage => catalog.Find(catalog.Id(owner.SelectedCar.vehicleId, PartCategory.Wheels, stage)))
                .FirstOrDefault(definition => definition != null && definition.id != currentWheel &&
                    definition.reputationRequired <= owner.reputation && catalog.Fits(catalog.Spec(owner.SelectedCar.vehicleId), definition));
            if (alternate == null) throw new InvalidDataException("The unit staleness fixture needs an alternate compatible wheel definition.");
            wheelPart.wheelDefinitions[corner] = alternate.id;
            owner.revision = state.OwnerReceipt.LedgerRevision;
            owner.storageCommit = state.OwnerReceipt.CommitId;
            var wheelPlan = SavedSetups.Preview(owner, carId, setupId);
            if (wheelPlan.errors.Count != 0 || !wheelPlan.tires.Any(line => line.wheel && line.corner == corner && line.purchase))
                throw new InvalidDataException("The unit staleness fixture did not create a pending wheel purchase.");
            var wheelAcceptance = SetupLoadAcceptance.Capture(owner, carId, setupId, true);
            var element = new WheelElement { id = "s10b-loose-wheel-stale", definitionId = alternate.id,
                role = "wheel", cylinder = -1, valve = -1, health = .95f };
            owner.looseEngineElements.Add(new LooseEngineElement { definitionId = alternate.id,
                storageId = SharedInventory.Garage, unitPrice = InventoryPricing.NewUnit(alternate, 4), element = element });
            var suppliedPlan = SavedSetups.Preview(owner, carId, setupId);
            bool nowOwned = suppliedPlan.tires.Any(line => line.wheel && line.corner == corner && !line.purchase && line.itemId == element.id);
            bool staleUnit = false;
            try { TypedSetupLoadCommand.Capture(owner, wheelAcceptance, binding, state.OwnerReceipt,
                "s10b-new-wheel-unit", DateTime.UtcNow.Ticks); }
            catch (InvalidOperationException) { staleUnit = true; }
            Check(nowOwned && staleUnit && owner.revision == state.OwnerReceipt.LedgerRevision,
                "adding the exact loose wheel for a quoted corner at the same revision invalidates acceptance before storage");
        }

        static void SaveProfile(string path, PlayerProfile profile, bool reset = false)
        {
            SqliteStateStore.Invalidate();
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null,
                SqliteStateStore.CurrentSelectedSchemaVersion);
            SqliteStateStore.WriteSelectedSchema4(path, snapshot, reset);
            SqliteStateStore.DrainBackups();
        }

        static void VerifyBadBinding(string source, string parent, MechanicalCatalog catalog)
        {
            string path = Path.Combine(parent, "bad-slot", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, path);
            var state = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var profile = state.LoadedProfile;
            var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId,
                profile.savedSetups.Last().id, true);
            bool rejected = false;
            try
            {
                TypedSetupLoadCommand.Capture(profile, acceptance,
                    new TypedSaveSlotBinding(path, "different-slot", state.OwnerReceipt.Generation), state.OwnerReceipt,
                    "s10b-bad-binding", DateTime.UtcNow.Ticks);
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "binding rejects a slot whose path basename names a different selected save");
        }

        static void VerifyDurableStaleAndReset(string source, string parent, MechanicalCatalog catalog)
        {
            string sameOwnerPath = Path.Combine(parent, "same-owner-stale-blueprint", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, sameOwnerPath);
            var sameOwnerBefore = SqliteStateStore.ReadSelectedAuthority(sameOwnerPath, catalog);
            var sameOwnerProfile = sameOwnerBefore.LoadedProfile;
            var sameOwnerCommand = Command(sameOwnerProfile,
                new TypedSaveSlotBinding(sameOwnerPath, Slot, sameOwnerBefore.OwnerReceipt.Generation),
                sameOwnerBefore.OwnerReceipt, "s10b-same-owner-stale-blueprint");
            MutateDurableBlueprintSameOwner(sameOwnerPath, sameOwnerProfile);
            SqliteStateStore.Invalidate();
            var sameOwnerAfter = SqliteStateStore.ReadSelectedAuthority(sameOwnerPath, catalog);
            var sameOwnerRejected = SqliteStateStore.CommitSetupLoad(sameOwnerCommand);
            Check(sameOwnerAfter.OwnerReceipt.CommitId == sameOwnerBefore.OwnerReceipt.CommitId &&
                sameOwnerAfter.OwnerReceipt.LedgerRevision == sameOwnerBefore.OwnerReceipt.LedgerRevision &&
                !SqliteStateStore.VerifySetupLoadOriginalInputs(sameOwnerCommand.ExpectedBinding,
                    sameOwnerBefore.OwnerReceipt, sameOwnerCommand.Inputs) &&
                sameOwnerRejected.Status == TypedCheckoutCommitStatus.Rejected,
                "an authenticated durable blueprint change at the exact same owner revision rejects the accepted command");

            string path = Path.Combine(parent, "durable-stale-blueprint", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, path);
            var before = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var profile = before.LoadedProfile;
            var binding = new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation);
            var command = Command(profile, binding, before.OwnerReceipt, "s10b-durable-stale-blueprint");
            profile.savedSetups.Last().tune.launchRpm += 100;
            SaveProfile(path, profile);
            var changed = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            bool sameRevision = changed.OwnerReceipt.LedgerRevision == before.OwnerReceipt.LedgerRevision;
            var stale = SqliteStateStore.CommitSetupLoad(command);
            var unchanged = SqliteStateStore.ReadSelectedAuthority(path, catalog);
            var staleReconcile = SqliteStateStore.ReconcileSetupLoad(command);
            Check(sameRevision && changed.Commit > before.Commit && stale.Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                staleReconcile.Status == TypedCheckoutCommitStatus.OutcomeUnknown && unchanged.LoadedProfile.cash == changed.LoadedProfile.cash,
                "an advanced storage owner with a same-revision blueprint edit and no receipt remains ambiguous");

            string resetPath = Path.Combine(parent, "reset-fence", "save-" + Slot + ".v4.sqlite3");
            CopyDatabase(source, resetPath);
            var resetBefore = SqliteStateStore.ReadSelectedAuthority(resetPath, catalog);
            var resetBinding = new TypedSaveSlotBinding(resetPath, Slot, resetBefore.OwnerReceipt.Generation);
            var fenced = Command(resetBefore.LoadedProfile, resetBinding, resetBefore.OwnerReceipt, "s10b-reset-fenced");
            var reset = resetBefore.LoadedProfile.RestartKeepingPreferences(DateTime.UtcNow.Ticks);
            reset.storageCommit = resetBefore.Commit;
            MechanicsOwnership.Ensure(reset, catalog);
            SaveProfile(resetPath, reset, reset: true);
            var afterReset = SqliteStateStore.ReadSelectedAuthority(resetPath, catalog);
            Check(SqliteStateStore.CommitSetupLoad(fenced).Status == TypedCheckoutCommitStatus.Rejected &&
                !SqliteStateStore.VerifyRecoveredSetupLoad(fenced, afterReset.OwnerReceipt),
                "reset generation fences a setup command accepted by the previous owner");
        }

        static void MutateDurableBlueprintSameOwner(string path, PlayerProfile source)
        {
            int ordinal = source.savedSetups.Count - 1;
            var setup = source.savedSetups[ordinal];
            var before = TypedSavedSetupRecords.Capture(setup, ordinal)
                .Single(row => row.TableName == TypedSavedSetupRecords.BlueprintTable);
            setup.tune.launchRpm += 100;
            var after = TypedSavedSetupRecords.Capture(setup, ordinal)
                .Single(row => row.TableName == TypedSavedSetupRecords.BlueprintTable);
            var tuneBlob = after.Fields().Single(field => field.Name == "tune_value_blob").BlobCopy();
            byte[] aggregate;
            using (var db = new SqliteNative(path, readOnly: false, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    string existingHash = db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family=? AND record_key=?",
                        before.TableName, before.RecordKey);
                    if (existingHash != before.HashHex()) throw new InvalidDataException("Blueprint integrity before-image differs from the typed fixture.");
                    aggregate = ParseHex(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'"));
                    var previousHash = before.HashBytes();
                    var nextHash = after.HashBytes();
                    for (int index = 0; index < aggregate.Length; index++) aggregate[index] ^= (byte)(previousHash[index] ^ nextHash[index]);
                    using (var update = db.Prepare("UPDATE saved_setup_blueprints SET tune_value_blob=? WHERE setup_id=?"))
                        update.Execute(tuneBlob, setup.id);
                    using (var integrity = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family=? AND record_key=?"))
                        integrity.Execute(after.HashHex(), after.TableName, after.RecordKey);
                    using (var digest = db.Prepare("UPDATE state_meta SET value=? WHERE name='records_digest'"))
                        digest.Execute(TypedStateEncoding.ToLowerHex(aggregate));
                    db.Exec("COMMIT");
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static byte[] ParseHex(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length % 2 != 0) throw new InvalidDataException("Invalid records digest.");
            var bytes = new byte[value.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = byte.Parse(value.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }

        static void VerifyZeroCostTuneOnly(string output, MechanicalCatalog catalog)
        {
            string path = Path.Combine(output, "zero-cost-tune-only", "save-" + Slot + ".v4.sqlite3");
            var profile = PlayerProfile.New(DateTime.UtcNow.Ticks);
            profile.catalog = catalog;
            MechanicsOwnership.Ensure(profile, catalog);
            profile.cash = 456789;
            profile.reputation = 1000;
            var vehicle = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").OrderBy(row => row.spec.id, StringComparer.Ordinal).First();
            VehicleCollection.Buy(profile, catalog, new VehicleOffer { model = vehicle.spec.id, price = 1, reputation = 0,
                stock = vehicle.CreateStockTune(), paint = "#FFFFFF" });
            MechanicsOwnership.Ensure(profile, catalog);
            string setupId = SavedSetups.Save(profile, profile.SelectedCar.instanceId, "Storage free tune", SetupScope.TuneOnly);
            if (profile.inventory.cart != null && profile.inventory.cart.lines != null && profile.inventory.cart.lines.Count > 0)
                CartReservations.Clear(profile);

            string oldPath = ProfileStore.VerificationPath;
            try
            {
                ProfileStore.VerificationPath = path;
                ProfileStore.UseSlot(Slot);
                if (!ProfileStore.TrySave(profile)) throw new IOException("Could not initialize zero-cost setup fixture: " + ProfileStore.Status);
                SqliteStateStore.Invalidate();
                var before = SqliteStateStore.ReadSelectedAuthority(path, catalog);
                profile = before.LoadedProfile;
                var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId, setupId, false);
                var command = TypedSetupLoadCommand.Prepare(profile, acceptance,
                    new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation), before.OwnerReceipt,
                    "s10b-zero-cost-tune-only", DateTime.UtcNow.Ticks);
                Check(acceptance.TotalCost == 0 && (profile.inventory.cart?.lines?.Count ?? 0) == 0 &&
                    command.EconomyBefore.ReadInt64("cash") == command.EconomyAfter.ReadInt64("cash") &&
                    command.EconomyBefore.ReadInt64("last_economy_utc_ticks") == command.EconomyAfter.ReadInt64("last_economy_utc_ticks"),
                    "TuneOnly fixture has no cart hold and preserves the exact economy row at zero cost");
                var committed = SqliteStateStore.CommitSetupLoad(command);
                var after = SqliteStateStore.ReadSelectedAuthority(path, catalog);
                Check(committed.Status == TypedCheckoutCommitStatus.Committed && after.Commit == before.Commit + 1 &&
                    after.LoadedProfile.cash == before.LoadedProfile.cash && after.LoadedProfile.lastEconomyUtcTicks == before.LoadedProfile.lastEconomyUtcTicks,
                    "zero-cost TuneOnly load commits one owner revision without money or paid-clock changes");
            }
            finally
            {
                SqliteStateStore.Invalidate();
                ProfileStore.VerificationPath = oldPath;
            }
        }

        public static void RunStandalone(string output, StringBuilder outputReport)
        {
            if (!Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S10b storage checks require a batch Editor outside play mode.");
            report = outputReport;
            checks = 0;
            var catalog = MechanicsTransactions.Catalog();
            string primary = Path.Combine(output, "source", "save-" + Slot + ".v4.sqlite3");
            string oldPath = ProfileStore.VerificationPath;
            try
            {
                SqliteStateStore.PrepareSelectedSchema7();
                ProfileStore.VerificationPath = primary;
                ProfileStore.UseSlot(Slot);
                if (!ProfileStore.TrySave(NewProfile(catalog)))
                    throw new IOException("Could not initialize the S10b selected schema 7 fixture: " + ProfileStore.Status);
                SqliteStateStore.Invalidate();
                var initial = SqliteStateStore.ReadSelectedAuthority(primary, catalog);
                Check(initial.OwnerReceipt != null && initial.Commit > 0, "fresh selected schema-7 fixture has authenticated owner fences");
                string successPath = Path.Combine(output, "success", "save-" + Slot + ".v4.sqlite3");
                CopyDatabase(primary, successPath);
                VerifySuccessAndReplay(successPath, catalog);
                VerifyRollbackAndLostAck(primary, output, catalog);
                VerifyStaleReview(primary, output, catalog);
                VerifyWinnerAndUnitStaleness(primary, catalog);
                VerifyBadBinding(primary, output, catalog);
                VerifyDurableStaleAndReset(primary, output, catalog);
                VerifyZeroCostTuneOnly(output, catalog);
                report.AppendLine("RESULT|PASS|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                report.AppendLine("RESULT|FAIL|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.Invalidate();
                ProfileStore.VerificationPath = oldPath;
            }
        }

        static string CopySchema8Database(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (var db = new SqliteNative(source, true)) db.Backup(destination);
            using (var copy = new SqliteNative(destination))
                if (copy.Scalar("PRAGMA journal_mode=DELETE") != "delete")
                    throw new IOException("The schema-8 setup fixture could not be sealed.");
            File.WriteAllText(destination + SqliteStateStore.SelectedSchema8AuthoritySuffix, "8", new UTF8Encoding(false));
            return destination;
        }

        static SqliteStateLoadResult ReadSchema8(string path, MechanicalCatalog catalog)
            => SqliteStateStore.ReadSelectedSchema8(path, catalog);

        static TypedSetupLoadCommand Schema8Command(string path, SqliteStateLoadResult state, string operationId, bool buy)
        {
            var profile = state.LoadedProfile;
            var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId,
                profile.savedSetups.Last().id, buy);
            return TypedSetupLoadCommand.Prepare(profile, acceptance,
                new TypedSaveSlotBinding(path, Slot, state.OwnerReceipt.Generation), state.OwnerReceipt,
                operationId, DateTime.UtcNow.Ticks);
        }

        static void VerifySchema8Dependency(string source, string output, MechanicalCatalog catalog, string key,
            Action<SqliteNative> alter, string errorText)
        {
            string path = Path.Combine(output, key, "save-" + Slot + ".v4.sqlite3");
            CopySchema8Database(source, path);
            var before = ReadSchema8(path, catalog);
            var command = Schema8Command(path, before, "s10c-setup-dependency-" + key, true);
            using (var db = new SqliteNative(path, readOnly: false, create: false)) alter(db);
            var outcome = SqliteStateStore.CommitSetupLoad(command);
            Check(outcome.Status == TypedCheckoutCommitStatus.Rejected &&
                (string.IsNullOrEmpty(errorText) || outcome.Error.IndexOf(errorText, StringComparison.OrdinalIgnoreCase) >= 0) &&
                Meta(path, "commit_id") == before.Commit.ToString(CultureInfo.InvariantCulture),
                "schema-8 setup load refuses changed " + key + " before publication / " + outcome.Status + " " + outcome.Error);
        }

        static void VerifySchema8Success(string path, MechanicalCatalog catalog)
        {
            var before = ReadSchema8(path, catalog);
            var profile = before.LoadedProfile;
            string carId = profile.SelectedCar.instanceId;
            double fuel = profile.SelectedCar.fuel.litres;
            double fuelUsed = profile.SelectedCar.fuel.cumulativeUsedLitres;
            double fuelFlow = profile.SelectedCar.fuel.flowLitresPerSecond;
            var tune = profile.engines.Single(row => row.instanceId == profile.SelectedCar.engineAssemblyId).tune.Copy();
            string cart = JsonUtility.ToJson(profile.inventory.cart);
            int cash = profile.cash;
            var command = Schema8Command(path, before, "s10c-schema8-setup-success", true);
            var preserved = UnchangedRows(path, command);
            Check(command.EconomyBefore.HashHex() != command.EconomyAfter.HashHex() && command.EconomyBefore.ReadInt64("cash") > command.EconomyAfter.ReadInt64("cash"),
                "schema-8 Buy & Load prepares a paid economy post-image");
            SqliteStateStore.FailureInjection = label =>
            {
                if (label == "setup-load:after-commit") throw new IOException("Injected schema-8 setup lost acknowledgement");
            };
            TypedCheckoutWriteOutcome uncertain;
            try { uncertain = SqliteStateStore.CommitSetupLoad(command); }
            finally { SqliteStateStore.FailureInjection = null; }
            var reconciled = SqliteStateStore.ReconcileSetupLoad(command);
            Check(uncertain.Status == TypedCheckoutCommitStatus.OutcomeUnknown && reconciled.Status == TypedCheckoutCommitStatus.Replayed &&
                reconciled.DurableCommit == before.Commit + 1,
                "schema-8 Buy & Load recovers a lost acknowledgement from its exact receipt / " + uncertain.Error + " / " + reconciled.Error);
            var after = ReadSchema8(path, catalog);
            Check(after.Commit == before.Commit + 1 && after.LoadedProfile.cash == command.EconomyAfter.ReadInt64("cash") &&
                after.LoadedProfile.cash < cash && after.LoadedProfile.SelectedCar.instanceId == carId &&
                BitConverter.DoubleToInt64Bits(after.LoadedProfile.SelectedCar.fuel.litres) == BitConverter.DoubleToInt64Bits(fuel) &&
                BitConverter.DoubleToInt64Bits(after.LoadedProfile.SelectedCar.fuel.cumulativeUsedLitres) == BitConverter.DoubleToInt64Bits(fuelUsed) &&
                BitConverter.DoubleToInt64Bits(after.LoadedProfile.SelectedCar.fuel.flowLitresPerSecond) == BitConverter.DoubleToInt64Bits(fuelFlow),
                "schema-8 Buy & Load commits once while retaining selected identity and bit-exact authored fuel fields");
            Check(ReservedBuildValues.SameTuneValues(after.LoadedProfile.engines.Single(row =>
                    row.instanceId == after.LoadedProfile.SelectedCar.engineAssemblyId).tune, tune),
                "schema-8 setup load preserves the mounted engine tune");
            Check(JsonUtility.ToJson(after.LoadedProfile.inventory.cart) == cart,
                "schema-8 setup load preserves the unrelated durable market hold");
            Check(SqliteStateStore.CommitSetupLoad(command).Status == TypedCheckoutCommitStatus.Replayed &&
                SqliteStateStore.VerifyRecoveredSetupLoad(command, after.OwnerReceipt),
                "schema-8 setup receipt replays and authenticates its exact post-image");
            Check(preserved.SequenceEqual(UnchangedRows(path, command)),
                "schema-8 Buy & Load changes only the accepted typed rows, economy and receipt");
            SqliteStateStore.DrainBackups();
            Check(ReadSchema8(path + ".bak", catalog).Commit == after.Commit && Meta(path, "records_digest") == Meta(path + ".bak", "records_digest"),
                "schema-8 Buy & Load backup matches the committed owner and digest");
        }

        static void VerifySchema8Rollback(string source, string output, MechanicalCatalog catalog)
        {
            string path = Path.Combine(output, "rollback", "save-" + Slot + ".v4.sqlite3");
            CopySchema8Database(source, path);
            var before = ReadSchema8(path, catalog);
            var command = Schema8Command(path, before, "s10c-schema8-setup-rollback", true);
            string digest = Meta(path, "records_digest");
            SqliteStateStore.FailureInjection = label =>
            {
                if (label == "setup-load:before-commit") throw new IOException("Injected schema-8 setup rollback");
            };
            TypedCheckoutWriteOutcome outcome;
            try { outcome = SqliteStateStore.CommitSetupLoad(command); }
            finally { SqliteStateStore.FailureInjection = null; }
            SqliteStateStore.Invalidate();
            var after = ReadSchema8(path, catalog);
            Check(outcome.Status == TypedCheckoutCommitStatus.Rejected && after.Commit == before.Commit &&
                after.LoadedProfile.cash == before.LoadedProfile.cash && Meta(path, "records_digest") == digest,
                "schema-8 injected setup failure rolls back cash, typed rows and owner commit");
            Check(SqliteStateStore.ReconcileSetupLoad(command).Status == TypedCheckoutCommitStatus.NotCommitted,
                "schema-8 rollback reconciles as an unchanged owner");
        }

        static void VerifySchema8FreeTune(string source, string output, MechanicalCatalog catalog)
        {
            string path = Path.Combine(output, "free-tune", "save-" + Slot + ".v4.sqlite3");
            CopySchema8Database(source, path);
            var before = ReadSchema8(path, catalog);
            var profile = before.LoadedProfile;
            string setupId = SavedSetups.Save(profile, profile.SelectedCar.instanceId, "Schema-8 free tune", SetupScope.TuneOnly);
            CartReservations.Clear(profile);
            // Persist the fixture as an authenticated v8 candidate before preparing the scoped command.
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(profile, Application.version, null,
                SqliteStateStore.SelectedSchema8Version);
            SqliteStateStore.WriteSchema8Candidate(path, snapshot);
            SqliteStateStore.Invalidate();
            before = ReadSchema8(path, catalog);
            profile = before.LoadedProfile;
            var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId, setupId, false);
            var command = TypedSetupLoadCommand.Prepare(profile, acceptance,
                new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation), before.OwnerReceipt,
                "s10c-schema8-free-tune", DateTime.UtcNow.Ticks);
            var outcome = SqliteStateStore.CommitSetupLoad(command);
            var after = ReadSchema8(path, catalog);
            Check(acceptance.TotalCost == 0 &&
                command.EconomyBefore.ReadInt64("cash") == command.EconomyAfter.ReadInt64("cash") &&
                command.EconomyBefore.ReadInt64("last_economy_utc_ticks") == command.EconomyAfter.ReadInt64("last_economy_utc_ticks") &&
                outcome.Status == TypedCheckoutCommitStatus.Committed && after.Commit == before.Commit + 1 &&
                after.LoadedProfile.cash == before.LoadedProfile.cash &&
                after.LoadedProfile.lastEconomyUtcTicks == before.LoadedProfile.lastEconomyUtcTicks,
                "schema-8 free TuneOnly commits without a cash or paid-clock change");
        }

        static void VerifySchema8LiveFuelMismatch(string source, string output, MechanicalCatalog catalog)
        {
            string path = Path.Combine(output, "live-fuel-mismatch", "save-" + Slot + ".v4.sqlite3");
            CopySchema8Database(source, path);
            var before = ReadSchema8(path, catalog);
            var profile = before.LoadedProfile;
            // Keep the authenticated SQL core untouched. Change only the live in-memory
            // image by one representable bit so original-input verification must compare
            // exact fuel bits against the durable owner.
            profile.SelectedCar.fuel.flowLitresPerSecond = BitConverter.Int64BitsToDouble(
                BitConverter.DoubleToInt64Bits(profile.SelectedCar.fuel.flowLitresPerSecond) ^ 1L);
            var acceptance = SetupLoadAcceptance.Capture(profile, profile.SelectedCar.instanceId,
                profile.savedSetups.Last().id, true);
            var binding = new TypedSaveSlotBinding(path, Slot, before.OwnerReceipt.Generation);
            bool rejected = false;
            try
            {
                TypedSetupLoadCommand.Prepare(profile, acceptance, binding, before.OwnerReceipt,
                    "s10c-schema8-live-fuel-mismatch", DateTime.UtcNow.Ticks);
            }
            catch (InvalidDataException error) when (error.Message.IndexOf("fuel", StringComparison.OrdinalIgnoreCase) >= 0)
            { rejected = true; }
            Check(rejected && ReadSchema8(path, catalog).Commit == before.Commit,
                "schema-8 original-input proof rejects a one-bit live fuel-flow mismatch during preparation while authenticated core remains intact");
        }

        static void SubstituteSchema8MountedEngineModel(SqliteNative db)
        {
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                string id = db.Scalar("SELECT links.engine_assembly_id FROM garage_selection selection " +
                    "JOIN car_engine_links links ON links.car_id=selection.car_id WHERE selection.singleton=1");
                var core = Schema4CheckoutTables.ReadScopedTextKey(db, TypedGarageRecords.EngineTable, id);
                string model = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec.id)
                    .First(value => value != core.ReadText("definition_id"));
                var changed = new TypedStateRecord(core.TableName, core.RecordKey, core.Fields().Select(field =>
                    field.Name == "definition_id" ? TypedStateField.Text(field.Name, model) : field));
                byte[] digest = ParseHex(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'"));
                byte[] previousHash = core.HashBytes(), changedHash = changed.HashBytes();
                for (int i = 0; i < digest.Length; i++) digest[i] ^= (byte)(previousHash[i] ^ changedHash[i]);
                using (var updateCore = db.Prepare("UPDATE owned_engine_core SET definition_id=? WHERE engine_id=?")) updateCore.Execute(model, id);
                using (var updateOwner = db.Prepare("UPDATE owners SET definition_id=? WHERE id=?")) updateOwner.Execute(model, id);
                using (var updateHash = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family=? AND record_key=?"))
                    updateHash.Execute(changed.HashHex(), changed.TableName, changed.RecordKey);
                using (var updateDigest = db.Prepare("UPDATE state_meta SET value=? WHERE name='records_digest'"))
                    updateDigest.Execute(TypedStateEncoding.ToLowerHex(digest));
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        public static void RunSchema8(string output, StringBuilder outputReport)
        {
            if (!Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode ||
                string.IsNullOrWhiteSpace(output) || outputReport == null)
                throw new InvalidOperationException("Schema-8 setup-load checks require an output folder and batch Editor outside play mode.");
            report = outputReport;
            checks = 0;
            var catalog = MechanicsTransactions.Catalog();
            string predecessor = Path.Combine(output, "schema7-predecessor", "save-" + Slot + ".v4.sqlite3");
            string oldPath = ProfileStore.VerificationPath;
            try
            {
                SqliteStateStore.PrepareSelectedSchema7();
                SqliteStateStore.PrepareSelectedSchema8();
                ProfileStore.VerificationPath = predecessor;
                ProfileStore.UseSlot(Slot);
                if (!ProfileStore.TrySave(NewProfile(catalog)))
                    throw new IOException("Could not initialize the setup-bearing schema-7 predecessor: " + ProfileStore.Status);
                SqliteStateStore.Invalidate();
                var source7 = SqliteStateStore.ReadSelectedSchema7(predecessor, catalog);
                string source8 = Path.Combine(output, "schema8-source", "save-" + Slot + ".v4.sqlite3");
                CopyDatabase(predecessor, source8);
                SqliteStateStore.MigrateSchema7Copy(source8, catalog, "setup-load-schema8-migration");
                File.WriteAllText(source8 + SqliteStateStore.SelectedSchema8AuthoritySuffix, "8", new UTF8Encoding(false));
                var schema8 = ReadSchema8(source8, catalog);
                Check(source7.Commit == schema8.Commit && schema8.LoadedProfile.savedSetups.Count > 0 &&
                    schema8.LoadedProfile.savedSetups.Last().scope == SetupScope.WholeCar,
                    "schema-8 fixture is migrated from the authenticated setup-bearing schema-7 predecessor");

                string success = CopySchema8Database(source8, Path.Combine(output, "success", "save-" + Slot + ".v4.sqlite3"));
                VerifySchema8Success(success, catalog);
                VerifySchema8Rollback(source8, output, catalog);
                VerifySchema8FreeTune(source8, output, catalog);
                VerifySchema8Dependency(source8, output, catalog, "garage-selection",
                    db => db.Exec("UPDATE garage_selection SET car_id=NULL"), "garage_selection");
                VerifySchema8Dependency(source8, output, catalog, "owned-car-core",
                    db => db.Exec("UPDATE owned_car_core SET chassis_id=chassis_id||'-tampered'"), "owned_car_core");
                VerifySchema8Dependency(source8, output, catalog, "exact-fuel",
                    db => db.Exec("UPDATE owned_car_core SET fuel_litres_bits=fuel_litres_bits+1"), "owned_car_core");
                VerifySchema8Dependency(source8, output, catalog, "mounted-engine-model",
                    SubstituteSchema8MountedEngineModel, "mounted engine model");
                VerifySchema8LiveFuelMismatch(source8, output, catalog);
                report.AppendLine("RESULT|PASS|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + checks.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                ProfileStore.VerificationPath = oldPath;
            }
        }
    }
#endif
}
