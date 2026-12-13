using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>Real Windows input and durable proof for S09e direct inventory sales.</summary>
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        sealed class InventorySaleFixture
        {
            internal string MountedEngineId, StoredEngineId, LoosePartId, LooseUnitId;
            internal string MountedCarId, StoredCarId, LooseDefinitionId, UnitDefinitionId;
            internal string RetainedMountedPartId, RetainedStoredPartId;
            internal string HoldOwnerCarId, HoldDefinitionId;
            internal string HoldJson;
        }

        IEnumerator InventorySaleOnlyChecks(WindowsKeyboardProbe input)
        {
            if (!game.UsesTypedNativeCheckout || game.Profile?.SelectedCar == null)
                throw new InvalidOperationException("S09e direct sale requires the selected current-format save.");

            var fixture = PrepareInventorySaleFixture();
            Check(ProfileStore.FilePath == Path.Combine(folder, "save-slot-1.v4.sqlite3"),
                "Direct inventory sale uses the isolated current save slot.");
            using (var db = new SqliteNative(ProfileStore.FilePath, true))
                Check(db.Scalar("PRAGMA user_version") == SqliteStateStore.CurrentSelectedSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Direct inventory sale fixture uses the current selected schema.");

            yield return InventorySaleCancelAndCommitEngine(input, fixture, fixture.MountedEngineId, true);
            yield return InventorySaleCancelAndCommitEngine(input, fixture, fixture.StoredEngineId, false);
            yield return InventorySaleDirectLooseActions(input, fixture);
        }

        InventorySaleFixture PrepareInventorySaleFixture()
        {
            if (game.CartCount != 0) game.ClearNativeCart();
            var profile = game.Profile;
            var selected = profile.SelectedCar ?? throw new InvalidOperationException("S09e needs the selected player car.");
            var selectedVehicle = game.vehicles.First(item => item.spec.id == selected.vehicleId);
            var fixture = new InventorySaleFixture();

            fixture.MountedCarId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
            {
                model = selected.vehicleId, price = 1, reputation = 0,
                stock = selectedVehicle.CreateStockTune(), paint = "#FFFFFF"
            });
            fixture.StoredCarId = VehicleCollection.Buy(profile, profile.catalog, new VehicleOffer
            {
                model = selected.vehicleId, price = 1, reputation = 0,
                stock = selectedVehicle.CreateStockTune(), paint = "#FFFFFF"
            });
            var mountedCar = profile.cars.Single(car => car.instanceId == fixture.MountedCarId);
            var storedCar = profile.cars.Single(car => car.instanceId == fixture.StoredCarId);
            fixture.MountedEngineId = mountedCar.engineAssemblyId;
            fixture.StoredEngineId = storedCar.engineAssemblyId;
            fixture.RetainedMountedPartId = mountedCar.installed.slots
                .Single(binding => binding.slot == PartCategory.Pistons.ToString()).partInstanceId;
            fixture.RetainedStoredPartId = storedCar.installed.slots
                .Single(binding => binding.slot == PartCategory.Pistons.ToString()).partInstanceId;
            foreach (string partId in new[] { fixture.RetainedMountedPartId, fixture.RetainedStoredPartId })
            {
                var retained = profile.parts.Single(part => part.instanceId == partId);
                var member = retained.condition.elements.First();
                member.health = .58f;
                member.fault = ElementFault.CompressionLeak;
                member.severity = .23f;
                EngineElementService.RefreshAggregate(retained.condition);
            }

            var loosePack = selected.installed.slots.FirstOrDefault(binding => binding.slot == PartCategory.Tires.ToString());
            if (loosePack == null) throw new InvalidOperationException("S09e fixture needs a fitted tire pack to move into storage.");
            fixture.LoosePartId = loosePack.partInstanceId;
            fixture.LooseDefinitionId = profile.parts.Single(part => part.instanceId == fixture.LoosePartId).definitionId;
            PartOperations.Remove(profile, selected.instanceId, PartCategory.Tires);
            var tireDefinition = profile.catalog.Find(fixture.LooseDefinitionId);
            fixture.UnitDefinitionId = tireDefinition.id;
            string role = InventoryUnits.Roles(profile, selected, tireDefinition).First();
            fixture.LooseUnitId = InventoryUnits.Buy(profile, selected.instanceId, tireDefinition.id, role).element.id;

            AssemblyOperations.Detach(profile, fixture.StoredCarId);
            var unrelatedStock = profile.inventory.market.parts
                .SelectMany(stock => stock.definitions.Select(id => new { Stock = stock, Definition = profile.catalog.Find(id) }))
                .FirstOrDefault(row => row.Definition != null && row.Stock.units >= 0 &&
                    row.Definition.reputationRequired <= profile.reputation &&
                    profile.catalog.Fits(profile.catalog.Spec(selected.vehicleId), row.Definition) &&
                    row.Definition.id != fixture.LooseDefinitionId && PartsMarket.Count(profile, selected, row.Definition) == 1);
            if (unrelatedStock == null)
                throw new InvalidOperationException("S09e fixture needs an unrelated fitting stock hold.");
            unrelatedStock.Stock.units = Math.Max(1, unrelatedStock.Stock.units);
            unrelatedStock.Stock.initialUnits = Math.Max(unrelatedStock.Stock.units, unrelatedStock.Stock.initialUnits);
            unrelatedStock.Stock.discovered = true;
            fixture.HoldOwnerCarId = selected.instanceId;
            fixture.HoldDefinitionId = unrelatedStock.Definition.id;
            profile.selectedOwnedVehicleId = selected.instanceId;
            game.StageInventory(new PartCartLine
            {
                action = CartAction.NewSet, definitionId = fixture.HoldDefinitionId, quantity = 1
            });
            CartReservations.Capture(profile, fixture.HoldOwnerCarId, game.CartLines);
            profile.cash = Math.Max(profile.cash, 100000);
            profile.revision++;
            MechanicsOwnership.Ensure(profile, profile.catalog);
            fixture.HoldJson = JsonUtility.ToJson(profile.inventory.cart);
            Check(CartReservations.Active(profile) && profile.inventory.cart.carId == fixture.HoldOwnerCarId &&
                game.CartCount == 1 && game.CartLines.Single().definitionId == fixture.HoldDefinitionId,
                "Fixture carries one unrelated held part row in both the session cart and selected save.");
            Check(ProfileStore.TrySave(profile), "Native direct-sale fixture saved before the first UI action / " + ProfileStore.Status);
            var reopened = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, profile.catalog).LoadedProfile;
            Check(reopened != null && reopened.engines.Single(engine => engine.instanceId == fixture.MountedEngineId).parentVehicleId == fixture.MountedCarId &&
                string.IsNullOrEmpty(reopened.engines.Single(engine => engine.instanceId == fixture.StoredEngineId).parentVehicleId) &&
                reopened.parts.Any(part => part.instanceId == fixture.LoosePartId && part.location == PartLocation.Inventory) &&
                reopened.looseEngineElements.Any(unit => unit.element.id == fixture.LooseUnitId) &&
                JsonUtility.ToJson(reopened.inventory.cart) == fixture.HoldJson,
                "Fixture reopens with mounted/stored engines, a loose pack/unit and the exact unrelated saved hold.");
            return fixture;
        }

        IEnumerator InventorySaleCancelAndCommitEngine(WindowsKeyboardProbe input, InventorySaleFixture fixture,
            string engineId, bool mounted)
        {
            var before = game.Profile;
            string beforeFacts = InventorySaleFacts(before, engineId, mounted ? fixture.MountedCarId : null,
                mounted ? fixture.RetainedMountedPartId : fixture.RetainedStoredPartId);
            int cashBefore = before.cash;
            long revisionBefore = before.revision;
            long commitBefore = before.storageCommit;
            long clockBefore = before.lastEconomyUtcTicks;
            int economyBefore = before.economyReceipts.Count;
            int typedBefore = InventorySaleTypedReceiptCount();
            var sessionCartBefore = CartRowsSnapshot.Capture(game.CartLines);
            yield return OpenDirectEngineSale(input, engineId);
            string retainedId = mounted ? fixture.RetainedMountedPartId : fixture.RetainedStoredPartId;
            var retain = shell.Root.Q<Toggle>("inventorySaleRetain:" + retainedId);
            Check(retain != null && !retain.value, "Engine sale starts with physical part identities unretained: " + retainedId);
            var retainedRow = shell.Root.Q("inventorySalePart:" + retainedId);
            string retainedHealth = before.parts.Single(part => part.instanceId == retainedId).condition.health.ToString("P0");
            Check(retainedRow != null && retainedRow.Query<Label>().ToList().Any(label => label.text == retainedHealth),
                "Native engine sale visibly lists the exact worn component condition offered for retention.");
            var firstQuote = NativeDisplayedInventorySaleQuote();
            Check(shell.Root.Q<Label>("inventorySalePayout").text.Contains(DisplayUnits.Money(firstQuote.Total)) &&
                !shell.Root.Q<Label>("inventorySaleSummary").text.Contains("retained"),
                "Native engine dialog shows the selected buyer's exact initial payout and retained count.");

            yield return Click(input, "inventorySaleBuyer:" + game.PricingPolicy.buyers.Last().id);
            yield return ClickInventorySaleRetention(input, retainedId);
            var retainedQuote = NativeDisplayedInventorySaleQuote();
            Check(shell.Root.Q<Toggle>("inventorySaleRetain:" + retainedId).value &&
                shell.Root.Q<Label>("inventorySaleSummary").text.Contains("1 retained") &&
                shell.Root.Q<Label>("inventorySalePayout").text.Contains(DisplayUnits.Money(retainedQuote.Total)),
                "Native buyer and retain controls recalculate the exact engine payout.");
            var retainSurface = retain.Q<SwitchSurface>();
            yield return WaitPurchaseState(() => retainSurface.Progress >= .99f,
                "The retained component uses the shared animated switch in its on state.");
            Check(shell.Root.Q<Label>("inventorySaleIdentity").text.Contains(mounted ? "Sale detaches it from the car" : "Storage"),
                "Engine sale review identifies its mounted or stored source before confirmation.");
            var reviewBounds = shell.Root.Q("inventorySaleReview").worldBound;
            Check(shell.Root.Q("modalContent").worldBound.yMax <= reviewBounds.yMin &&
                reviewBounds.yMax <= shell.Root.Q("modalActions").worldBound.yMin,
                "Engine payout and save feedback stay visible above confirmation while retention rows scroll.");
            DialogScrollBounds(mounted ? "mounted engine sale" : "stored engine sale");
            yield return Capture(mounted ? "direct-sale-mounted-engine" : "direct-sale-stored-engine");
            yield return Click(input, "dialogCancel");
            Check(ReferenceEquals(game.Profile, before) && game.Profile.cash == cashBefore &&
                game.Profile.revision == revisionBefore && game.Profile.storageCommit == commitBefore &&
                InventorySaleFacts(game.Profile, engineId, mounted ? fixture.MountedCarId : null, retainedId) == beforeFacts,
                "Cancel leaves the exact engine, mounted target and retained part untouched.");

            yield return OpenDirectEngineSale(input, engineId);
            var chosenBuyer = game.PricingPolicy.buyers.Last().id;
            yield return Click(input, "inventorySaleBuyer:" + chosenBuyer);
            yield return ClickInventorySaleRetention(input, retainedId);
            var expected = NativeDisplayedInventorySaleQuote();
            int rollbackFaults = 0;
            var oldFailure = SqliteStateStore.FailureInjection;
            try
            {
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "inventory-sale:after-state-rows" && Interlocked.Increment(ref rollbackFaults) == 1)
                        throw new IOException("S09e injected rollback after sale rows.");
                };
                yield return Click(input, "dialogSellitem");
                yield return InventorySaleWaitForState("Failed", 20f, "direct engine sale reports rollback and remains retryable");
            }
            finally { SqliteStateStore.FailureInjection = oldFailure; }

            var rollback = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            Check(rollbackFaults == 1 && ReferenceEquals(game.Profile, before) && rollback.Commit == commitBefore &&
                rollback.LoadedProfile.cash == cashBefore && InventorySaleTypedReceiptCount() == typedBefore &&
                JsonUtility.ToJson(rollback.LoadedProfile.inventory.cart) == fixture.HoldJson &&
                sessionCartBefore.MatchesRows(game.CartLines),
                "Pre-commit rollback preserves both save owner, payout history and unrelated saved hold.");
            using (var transactionEntered = new ManualResetEventSlim())
            using (var releaseTransaction = new ManualResetEventSlim())
            {
                var gateFailure = SqliteStateStore.FailureInjection;
                try
                {
                    SqliteStateStore.FailureInjection = stage =>
                    {
                        if (stage == "inventory-sale:after-begin")
                        {
                            transactionEntered.Set();
                            if (!releaseTransaction.Wait(TimeSpan.FromSeconds(10)))
                                throw new TimeoutException("S09e native sale worker was not released.");
                        }
                    };
                    yield return Click(input, "dialogSellitem");
                    float enteredDeadline = Time.realtimeSinceStartup + 10f;
                    while (!transactionEntered.IsSet && Time.realtimeSinceStartup < enteredDeadline) yield return null;
                    Check(transactionEntered.IsSet && game.NativeInventoryMoveState == NativeInventoryMoveState.Pending &&
                        sessionCartBefore.MatchesRows(game.CartLines) && game.Profile.cash == cashBefore,
                        "While the sale transaction holds its owner lease, the unrelated session cart and cash stay unchanged.");
                }
                finally
                {
                    releaseTransaction.Set();
                    SqliteStateStore.FailureInjection = gateFailure;
                }
            }
            yield return InventorySaleWaitForState("Succeeded", 20f, "direct engine sale retry commits once");
            if (shell.ModalOpen) yield return Click(input, "dialogCancel");

            var saved = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            var soldOwner = saved.LoadedProfile;
            Check(soldOwner.cash == cashBefore + expected.Total && soldOwner.revision == revisionBefore + 1 &&
                soldOwner.storageCommit == commitBefore + 1 && soldOwner.lastEconomyUtcTicks > clockBefore &&
                soldOwner.economyReceipts.Count == economyBefore + 1 && InventorySaleTypedReceiptCount() == typedBefore + 1,
                "Direct engine sale credits the accepted payout and records one economy and operation receipt.");
            Check(soldOwner.engines.All(engine => engine.instanceId != engineId) &&
                (!mounted || string.IsNullOrEmpty(soldOwner.cars.Single(car => car.instanceId == fixture.MountedCarId).engineAssemblyId)),
                "Direct engine sale retires its exact root and detaches the mounted owner.");
            Check(soldOwner.parts.Any(part => part.instanceId == retainedId && part.location == PartLocation.Inventory &&
                    SharedInventory.StorageOf(part.storageId) == SharedInventory.Garage &&
                    part.condition.elements.Any(member => member.health == .58f &&
                        member.fault == ElementFault.CompressionLeak && member.severity == .23f)),
                "Direct engine sale preserves the retained part and exact member condition in garage inventory.");
            Check(JsonUtility.ToJson(soldOwner.inventory.cart) == fixture.HoldJson &&
                sessionCartBefore.MatchesRows(game.CartLines) &&
                CartReservations.Matches(soldOwner, fixture.HoldOwnerCarId, new[]
                { new PartCartLine { action = CartAction.NewSet, definitionId = fixture.HoldDefinitionId, quantity = 1 } }),
                "Direct engine sale preserves the unrelated saved part hold byte-for-byte.");
            CheckInventorySaleReopenAndBackup(soldOwner, saved.Commit, "engine " + engineId);
        }

        IEnumerator InventorySaleDirectLooseActions(WindowsKeyboardProbe input, InventorySaleFixture fixture)
        {
            yield return OpenDirectLooseSale(input, fixture.LoosePartId, unit: false);
            yield return InventorySaleCancelAndCommitLoose(input, fixture, fixture.LoosePartId, ValuationKind.LoosePart,
                fixture.LooseDefinitionId, injectAfterCommit: false);
            yield return OpenDirectLooseSale(input, fixture.LooseUnitId, unit: true);
            yield return InventorySaleCancelAndCommitLoose(input, fixture, fixture.LooseUnitId, ValuationKind.LooseElement,
                fixture.UnitDefinitionId, injectAfterCommit: true);
        }

        IEnumerator InventorySaleCancelAndCommitLoose(WindowsKeyboardProbe input, InventorySaleFixture fixture, string assetId,
            ValuationKind kind, string definitionId, bool injectAfterCommit)
        {
            var before = game.Profile;
            int cashBefore = before.cash;
            long revisionBefore = before.revision;
            long commitBefore = before.storageCommit;
            long clockBefore = before.lastEconomyUtcTicks;
            int economyBefore = before.economyReceipts.Count;
            int typedBefore = InventorySaleTypedReceiptCount();
            var sessionCartBefore = CartRowsSnapshot.Capture(game.CartLines);
            string factsBefore = InventorySaleLooseFacts(before, assetId, kind);
            var quote = NativeDisplayedInventorySaleQuote();
            Check(shell.Root.Q<Label>("inventorySalePayout").text.Contains(DisplayUnits.Money(quote.Total)),
                "Native loose " + kind + " route shows its exact buyer payout.");
            yield return Capture(kind == ValuationKind.LoosePart ? "direct-sale-loose-pack" : "direct-sale-loose-unit");
            yield return Click(input, "dialogCancel");
            Check(ReferenceEquals(game.Profile, before) && game.Profile.cash == cashBefore &&
                InventorySaleLooseFacts(game.Profile, assetId, kind) == factsBefore,
                "Cancel keeps the actual loose " + kind + " identity and cash.");

            yield return OpenDirectLooseSale(input, assetId, kind == ValuationKind.LooseElement);
            quote = NativeDisplayedInventorySaleQuote();
            int afterCommitFaults = 0;
            var oldFailure = SqliteStateStore.FailureInjection;
            try
            {
                if (injectAfterCommit)
                    SqliteStateStore.FailureInjection = stage =>
                    {
                        if (stage == "inventory-sale:after-commit" && Interlocked.Increment(ref afterCommitFaults) == 1)
                            throw new IOException("S09e injected lost sale acknowledgement.");
                    };
                yield return Click(input, "dialogSellitem");
                if (injectAfterCommit)
                {
                    yield return InventorySaleWaitForState("CheckSave", 20f, "post-commit acknowledgement loss asks the player to check save");
                    Check(ReferenceEquals(game.Profile, before) && InventorySaleTypedReceiptCount() == typedBefore + 1,
                        "Check save keeps the live owner fenced beside exactly one durable sale operation.");
                    before.looseEngineElements.Single(unit => unit.element.id == assetId).unitPrice++;
                    yield return Click(input, "dialogSellitem");
                    yield return InventorySaleWaitForState("Recover", 20f, "a same-revision live edit requires validated sale recovery");
                    var confirm = shell.Root.Q<Button>("dialogSellitem");
                    Check(ReferenceEquals(game.Profile, before) && game.Profile.cash == cashBefore &&
                        (confirm?.Q<Label>()?.text ?? confirm?.text) == "Recover save",
                        "Sale reconciliation keeps the changed live owner fenced until explicit recovery.");
                    yield return Click(input, "dialogSellitem");
                }
                yield return InventorySaleWaitForState("Succeeded", 20f, "direct loose sale resolves and publishes exactly once");
                if (injectAfterCommit)
                    Check(!ReferenceEquals(game.Profile, before), "Sale recovery publishes the reopened owner with the authenticated receipt.");
            }
            finally { SqliteStateStore.FailureInjection = oldFailure; }
            if (shell.ModalOpen) yield return Click(input, "dialogCancel");

            var saved = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, game.Profile.catalog);
            Check(saved.LoadedProfile.cash == cashBefore + quote.Total && saved.LoadedProfile.revision == revisionBefore + 1 &&
                saved.Commit == commitBefore + 1 && saved.LoadedProfile.lastEconomyUtcTicks > clockBefore &&
                saved.LoadedProfile.economyReceipts.Count == economyBefore + 1 && InventorySaleTypedReceiptCount() == typedBefore + 1 &&
                afterCommitFaults == (injectAfterCommit ? 1 : 0) && InventorySaleLooseFacts(saved.LoadedProfile, assetId, kind) == null,
                "Direct loose " + kind + " sale records exactly one accepted payout, removes only its physical identity and commits once.");
            Check(JsonUtility.ToJson(saved.LoadedProfile.inventory.cart) == fixture.HoldJson &&
                sessionCartBefore.MatchesRows(game.CartLines) &&
                CartReservations.Matches(saved.LoadedProfile, fixture.HoldOwnerCarId, new[]
                { new PartCartLine { action = CartAction.NewSet, definitionId = fixture.HoldDefinitionId, quantity = 1 } }),
                "Direct loose sale leaves the unrelated held part row available for its owner.");
            CheckInventorySaleReopenAndBackup(saved.LoadedProfile, saved.Commit, "loose " + kind + " " + definitionId);
        }

        IEnumerator OpenDirectEngineSale(WindowsKeyboardProbe input, string engineId)
        {
            if (game.ScreenName != "Parts" || shell.Root.Q("enginePage")?.ClassListContains("hidden") == false)
                yield return Click(input, "navBuild");
            yield return Click(input, "partsEngines");
            yield return PartEngineClick(input, "engineCard:" + engineId);
            yield return InventorySaleWaitForElement("engineDirectSale", 15f, "direct engine sale action appears in native Build");
            yield return Click(input, "engineDirectSale");
            Check(shell.ModalOpen && shell.Root.Q<Label>("modalTitle").text == "Sell engine" &&
                shell.Root.Q("inventorySalePayout") != null && shell.Root.Q<Button>("dialogSellitem") != null,
                "Native engine sale opens the shared buyer/retain/payout confirmation.");
        }

        IEnumerator ClickInventorySaleRetention(WindowsKeyboardProbe input, string partId)
        {
            yield return PartDialogClick(input, "inventorySaleRetain:" + partId);
        }

        IEnumerator OpenDirectLooseSale(WindowsKeyboardProbe input, string assetId, bool unit)
        {
            yield return Click(input, "navBuild");
            yield return Click(input, "partsSource:Inventory");
            yield return Click(input, "partsTab3");
            yield return WaitParts();
            yield return ClickPartCard(input, assetId);
            yield return InventorySaleWaitForElement("partDirectSale", 15f, "direct loose sale action appears in native Build");
            yield return Click(input, "partDirectSale");
            Check(shell.ModalOpen && shell.Root.Q<Label>("modalTitle").text == "Sell inventory item" &&
                shell.Root.Q("inventorySalePayout") != null && shell.Root.Q<Button>("dialogSellitem") != null,
                "Native " + (unit ? "individual unit" : "loose pack") + " route opens direct-sale quote.");
            Check(shell.Root.Q<Label>("inventorySaleIdentity").text.Contains(" · Storage · "),
                "The loose inventory sale shows its current storage location.");
        }

        void CheckInventorySaleReopenAndBackup(PlayerProfile expected, long commit, string label)
        {
            ProfileStore.Flush();
            var reopened = SqliteStateStore.ReadSelectedAuthority(ProfileStore.FilePath, expected.catalog);
            Check(reopened.LoadedProfile != null && reopened.Commit == commit &&
                reopened.LoadedProfile.cash == expected.cash && reopened.LoadedProfile.revision == expected.revision &&
                reopened.LoadedProfile.lastEconomyUtcTicks == expected.lastEconomyUtcTicks &&
                JsonUtility.ToJson(reopened.LoadedProfile.inventory.cart) == JsonUtility.ToJson(expected.inventory.cart),
                "Direct-sale durable owner reopens with exact payout, revision, clock and hold: " + label);
            using (var primary = new SqliteNative(ProfileStore.FilePath, true))
            using (var backup = new SqliteNative(ProfileStore.FilePath + ".bak", true))
                Check(primary.Scalar("PRAGMA integrity_check") == "ok" && backup.Scalar("PRAGMA integrity_check") == "ok" &&
                    primary.Query("PRAGMA foreign_key_check").Count == 0 && backup.Query("PRAGMA foreign_key_check").Count == 0 &&
                    primary.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == commit.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                    backup.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == commit.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                    primary.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == backup.Scalar("SELECT value FROM state_meta WHERE name='records_digest'"),
                    "Direct-sale primary and recovery copy reopen at matching authenticated commit: " + label);
        }

        IEnumerator InventorySaleWaitForState(string state, float seconds, string label)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (game.NativeInventoryMoveState.ToString() != state && Time.realtimeSinceStartup < deadline)
                yield return new WaitForSecondsRealtime(.05f);
            Check(game.NativeInventoryMoveState.ToString() == state,
                label + " · actual=" + game.NativeInventoryMoveState + " · " + game.NativeInventoryMoveStatus);
        }

        IEnumerator InventorySaleWaitForElement(string id, float seconds, string label)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (shell.Root.Q(id) == null && Time.realtimeSinceStartup < deadline) yield return null;
            Check(shell.Root.Q(id) != null, label);
        }

        int InventorySaleTypedReceiptCount()
        {
            using var db = new SqliteNative(ProfileStore.FilePath, true);
            return int.Parse(db.Scalar("SELECT COUNT(*) FROM operation_receipts WHERE command_kind='InventorySale'"),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        InventorySaleQuote NativeDisplayedInventorySaleQuote()
        {
            var field = typeof(NativeMenuShell).GetField("inventorySaleQuote", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(typeof(NativeMenuShell).FullName, "inventorySaleQuote");
            return field.GetValue(shell) as InventorySaleQuote ??
                throw new InvalidOperationException("The native direct-sale dialog has no active quote.");
        }

        static string InventorySaleFacts(PlayerProfile profile, string engineId, string mountedCarId, string retainedId)
        {
            var engine = profile.engines.SingleOrDefault(item => item.instanceId == engineId);
            var retained = profile.parts.SingleOrDefault(item => item.instanceId == retainedId);
            var car = mountedCarId == null ? null : profile.cars.SingleOrDefault(item => item.instanceId == mountedCarId);
            return JsonUtility.ToJson(engine) + "|" + JsonUtility.ToJson(retained) + "|" + JsonUtility.ToJson(car);
        }

        static string InventorySaleLooseFacts(PlayerProfile profile, string assetId, ValuationKind kind)
        {
            if (kind == ValuationKind.LoosePart)
            {
                var part = profile.parts.SingleOrDefault(item => item.instanceId == assetId);
                return part == null ? null : JsonUtility.ToJson(part);
            }
            var unit = profile.looseEngineElements.SingleOrDefault(item => item.element?.id == assetId);
            return unit == null ? null : JsonUtility.ToJson(unit);
        }
#endif
    }
}
