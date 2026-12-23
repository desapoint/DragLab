#if UNITY_EDITOR
using System;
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
    public static class Schema8GarageMetadataChecks
    {
        public static void RunStandalone() =>
            Schema8IsolatedChecks.Run("garage", "GARAGE_METADATA", "garage.sqlite3", Verify);

        // Each edit starts on an unpublished owner read from this disposable slot.
        // Exercise the existing fallback writer until the scoped commands replace it.
        static void Verify(string path, Action<bool, string> check)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var initial, out string first, 20261221u);
            var second = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(initial);
            // Use a real second name so clearing a different owner cannot pass as a default.
            VehicleCollection.Rename(initial, second.instanceId, "Night shift");
            string engine = initial.cars.Single(c => c.instanceId == first).engineAssemblyId;
            string held = initial.inventory.dealer.First(s => s.Id != null).Id;
            CartReservations.Capture(initial, second.instanceId, new[] { new PartCartLine { action = CartAction.BuyUsed, assetId = held } });
            var slot = new Schema8GarageSlot(path, initial, check, (p, _) =>
                p.cash == initial.cash && p.reputation == initial.reputation &&
                p.lastEconomyUtcTicks == initial.lastEconomyUtcTicks && CartReservations.HoldsUsed(p, held));
            var current = slot.Current;
            void Commit(string label, Action<PlayerProfile> edit, bool interruptions = false)
            {
                slot.Commit(label, edit, interruptions);
                current = slot.Current;
            }
            check(current.selectedOwnedVehicleId == second.instanceId && current.SelectedCar.vehicleId == second.vehicleId &&
                current.SelectedCar.customName == "Night shift" && current.cars.Count == 2 &&
                current.savedSetups.Count == 0 && CartReservations.HoldsUsed(current, held),
                "Authenticated predecessor has two cars, the second selected and an active used reservation");

            Commit("Rename unselected car", p => VehicleCollection.Rename(p, first, "  Caf\u00e9 sprint  "));
            Commit("Rename mounted engine", p => AssemblyOperations.Rename(p, engine, "  S\u00e9rie 2  "));
            check(current.cars.Single(c => c.instanceId == first).customName == "Caf\u00e9 sprint" &&
                current.engines.Single(e => e.instanceId == engine).customName == "S\u00e9rie 2" &&
                current.selectedOwnedVehicleId == second.instanceId && current.SelectedCar.customName == "Night shift",
                "Normalized names follow physical identities and do not switch the selected car");
            Commit("Select first car", p => VehicleCollection.Select(p, first), true);
            check(current.selectedOwnedVehicleId == first && current.selectedVehicleId == initial.cars.Single(c => c.instanceId == first).vehicleId &&
                current.SelectedCar.engineAssemblyId == engine, "Selection restores the corresponding model and mounted engine");
            Commit("Apply paint", p => new TuneDraft(p.SelectedCar, p.revision) { paint = "#154A72" }.Prepare(p).ApplyTo(p));
            check(current.SelectedCar.paintHex == "#154A72" && current.cars.Single(c => c.instanceId == second.instanceId).paintHex == second.paintHex,
                "Only the selected car was painted");

            string whole = null, tune = null, motor = null;
            Commit("Save full setup", p => whole = SavedSetups.Save(p, first, "Street", SetupScope.WholeCar));
            Commit("Save tune only", p => tune = SavedSetups.Save(p, first, "Launch", SetupScope.TuneOnly));
            Commit("Save engine setup", p => motor = SavedSetups.Save(p, first, "Engine", SetupScope.Engine));
            var reviewed = SetupLoadAcceptance.SetupValue.Capture(current.savedSetups.Single(s => s.id == whole));
            var probe = slot.Read().savedSetups.Single(s => s.id == whole);
            check(reviewed.Matches(probe) && !reviewed.Matches(null), "Reopening retains the exact reviewed setup");
            foreach (var category in new[] { "Wheels", "Tires" })
            {
                var part = probe.parts.Single(x => x.slot == category);
                string[] corners = category == "Wheels" ? part.wheelDefinitions : part.tireDefinitions;
                string old = corners[3];
                corners[3] = old + "-changed";
                check(!reviewed.Matches(probe), category + " single-corner edit invalidates the open review");
                corners[3] = old;
            }
            probe.tune.driverMassKg++;
            check(!reviewed.Matches(probe), "Uncommitted tune mutation invalidates the open review");
            probe.tune.driverMassKg--;
            check(reviewed.Matches(probe), "Restored values match without comparing object references");

            Commit("Rename full setup", p => SavedSetups.Rename(p, whole, "  D\u00e9part  "));
            check(!reviewed.Matches(current.savedSetups[0]) && current.savedSetups[0].name == "D\u00e9part",
                "Renaming invalidates a stale delete confirmation");
            var kept = SetupLoadAcceptance.SetupValue.Capture(current.savedSetups[0]);
            Commit("Delete middle setup", p => SavedSetups.Delete(p, tune), true);
            check(current.savedSetups.Select(s => s.id).SequenceEqual(new[] { whole, motor }) &&
                kept.Matches(current.savedSetups[0]) && current.savedSetups[1].scope == SetupScope.Engine,
                "Deletion compacts order without changing the retained whole-car blueprint or engine setup");
            Commit("Return to second car", p => VehicleCollection.Select(p, second.instanceId));
            check(current.SelectedCar.instanceId == second.instanceId && current.selectedVehicleId == second.vehicleId &&
                current.cars.Single(c => c.instanceId == first).paintHex == "#154A72" && kept.Matches(current.savedSetups[0]),
                "Switching back retains the other car's saved paint and setup");
        }
    }

    // Isolated schema 8 fallback command fixture. Never opens or publishes a player slot.
    internal sealed class Schema8GarageSlot
    {
        readonly string path, build;
        readonly Action<bool, string> check;
        readonly MechanicalCatalog catalog;
        readonly Func<PlayerProfile, PlayerProfile, bool> same;
        internal PlayerProfile Current { get; private set; }

        internal Schema8GarageSlot(string path, PlayerProfile initial, Action<bool, string> check,
            Func<PlayerProfile, PlayerProfile, bool> same)
        {
            this.path = path;
            this.check = check;
            this.same = same;
            build = Application.version;
            catalog = initial.catalog;
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(initial, build,
                null, SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            Current = Read();
        }

        internal void Reload() => Current = Read();

        internal PlayerProfile Read(bool backup = false)
        {
            var state = backup ? SqliteStateStore.ReadSelectedSchema8(path + ".bak", catalog)
                : SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
            var owner = state.LoadedProfile;
            owner.catalog = catalog;
            return owner;
        }
        SqliteStateStore.Snapshot Prepare(PlayerProfile p)
        {
            string error = MechanicsOwnership.Validate(p, catalog);
            if (error != null) throw new InvalidDataException(error);
            var save = SqliteStateStore.CaptureSchema4Legacy(p, build, null, SqliteStateStore.SelectedSchema8Version);
            Schema4ColdProjection.VerifyNoSchema8PurchaseState(save.rows);
            return save;
        }
        void Write(SqliteStateStore.Snapshot save, bool disconnect = false)
        {
            Task.Run(() =>
            {
                SqliteStateStore.WriteSchema4Legacy(path, save);
                if (disconnect) throw new IOException("Lost garage reply");
            }).GetAwaiter().GetResult();
        }
        string[] Facts(PlayerProfile p) => Schema4CheckoutProfile.Capture(p)
            .Concat(TypedVehiclePurchaseProjection.Capture(p))
            .Concat(TypedCarPaintProjection.Capture(p))
            .Concat(p.economyReceipts.Select((receipt, index) => SqliteEconomyReceipt.Capture(receipt, index).AsStateRecord()))
            .Concat(p.savedSetups.SelectMany((s, index) => TypedSavedSetupRecords.Capture(s, index)))
            .Concat(p.cars.Select(c => TypedFluidStateRecord.FromFluidState("car", c.instanceId, c.fluids).AsStateRecord()))
            .Select(row => row.HashHex()).ToArray();

        internal void Commit(string label, Action<PlayerProfile> edit, bool interruptions = false)
        {
            var current = Current;
            var candidate = Read();
            edit(candidate);
            candidate.revision++;
            var expected = Facts(candidate);
            var save = Prepare(candidate);
            bool Matches(PlayerProfile p, PlayerProfile source, long commit, string[] rows) =>
                p.storageCommit == commit && p.revision == source.revision &&
                p.cash == source.cash && p.reputation == source.reputation &&
                p.lastEconomyUtcTicks == source.lastEconomyUtcTicks && same(p, source) &&
                rows.SequenceEqual(Facts(p));

            if (interruptions)
            {
                var before = Facts(current);
                bool Unchanged() => Matches(Read(), current, current.storageCommit, before) &&
                    Matches(Read(true), current, current.storageCommit, before);
                bool failed = false;
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "before-commit") throw new IOException("Garage rollback");
                };
                try { Write(save); }
                catch (IOException e) when (e.Message == "Garage rollback") { failed = true; }
                finally { SqliteStateStore.FailureInjection = null; }
                check(failed && Unchanged(), label + " failed commit leaves both copies unchanged");

                string floor = path + ".reset-generation";
                var old = File.Exists(floor) ? File.ReadAllBytes(floor) : null;
                bool fenced = false;
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "before-commit") File.WriteAllText(floor, "1", new UTF8Encoding(false));
                };
                try { Write(Prepare(candidate)); }
                catch (NotSupportedException e) when (e.Message.Contains("reset floor")) { fenced = true; }
                finally
                {
                    SqliteStateStore.FailureInjection = null;
                    if (old == null) File.Delete(floor); else File.WriteAllBytes(floor, old);
                }
                check(fenced && Unchanged(), label + " reset during commit rolls back the edit");
                save = Prepare(candidate);
            }

            bool lost = false;
            try { Write(save, interruptions); }
            catch (IOException e) when (e.Message == "Lost garage reply") { lost = true; }
            SqliteStateStore.DrainBackups();
            SqliteStateStore.Invalidate();
            var result = Read();
            check(lost == interruptions && Matches(result, candidate, current.storageCommit + 1, expected) &&
                Matches(Read(true), candidate, current.storageCommit + 1, expected),
                label + " exact primary and backup including resources, blueprint order, sellers, inventory and holds");
            if (interruptions)
            {
                bool stale = false;
                try { Write(save); }
                catch (InvalidOperationException e) when (e.Message.Contains("another writer")) { stale = true; }
                check(stale && Matches(Read(), candidate, result.storageCommit, expected),
                    label + " retry after a lost acknowledgement cannot repeat the edit");
            }
            Current = result;
        }
    }
}
#endif
