#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema8OilChangeChecks
    {
        const string Slot = "s10c-oil";

        public static void RunStandalone()
        {
            const string flag = "--draglab-s10c-oil-run";
            var arguments = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(arguments, flag);
            string run = at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !System.Text.RegularExpressions.Regex.IsMatch(run, @"\Aschema8-oil-[a-z0-9-]{1,42}\z"))
                throw new ArgumentException("Use the batch Editor with " + flag + " schema8-oil-<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a fresh oil service fixture path.");
            Directory.CreateDirectory(root);

            int count = 0;
            var report = new StringBuilder("S10C_SCHEMA8_OIL_CHANGE\n");
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                count++;
                report.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                Verify(Path.Combine(root, "oil.sqlite3"), Check);
                report.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + count).AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), report.ToString(), new UTF8Encoding(false, true));
            }
        }

        static void Verify(string path, Action<bool, string> check)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile, out var selected, 20261217u);
            var target = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(profile);
            string carId = target.instanceId;
            var catalog = profile.catalog;
            var policy = new OperatingPolicy { oilPerLitre = 6.125, oilChangeLabour = 27 };
            var original = target.installed.slots.Single(s => s.slot == nameof(PartCategory.OilFilter));
            string oldId = original.partInstanceId;
            var oldFilter = profile.parts.Single(p => p.instanceId == oldId);
            oldFilter.condition.health = .56f;
            oldFilter.condition.deposits = .32;
            target.fluids.oilLitres = .5;
            target.fluids.oilCondition = .45;
            target.fluids.oilConsumedLitres = .39;
            target.fluids.oilLeakedLitres = .125;
            target.fuel.cumulativeUsedLitres = 1.125;
            VehicleCollection.Select(profile, selected);
            var definition = catalog.Find(oldFilter.definitionId);
            var shelf = PartsMarket.Stock(profile, definition);
            if (shelf == null)
            {
                shelf = new NewPartStock { definitions = { definition.id }, discovered = true };
                profile.inventory.market.parts.Add(shelf);
                profile.inventory.market.index = null;
            }
            shelf.initialUnits = Math.Max(2, shelf.initialUnits);
            shelf.units = 2;
            shelf.deliveryPercent = 7;
            CartReservations.Capture(profile, carId, new[] { new PartCartLine
                { action = CartAction.NewSet, definitionId = definition.id, quantity = 1 } });
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(profile, Application.version,
                null, SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();

            SqliteStateLoadResult Load(string file = null)
            {
                var loaded = SqliteStateStore.ReadSelectedSchema8Primary(file ?? path, catalog);
                loaded.LoadedProfile.catalog = catalog;
                return loaded;
            }
            TypedOilChangeWrite Quote(SqliteStateLoadResult source, string id, string destination = null)
            {
                var owner = source.LoadedProfile;
                long now = Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks, owner.lastEconomyUtcTicks) + 100;
                return TypedOilChangeWrite.Prepare(owner, policy, new TypedSaveSlotBinding(destination ?? path, Slot, source.Generation),
                    source.OwnerReceipt, id, carId, now - 1, now);
            }
            string CopySave(string suffix)
            {
                SqliteStateStore.DrainBackups();
                string destination = Path.Combine(Path.GetDirectoryName(path), "oil-" + suffix + ".sqlite3");
                File.Copy(path + ".bak", destination);
                string marker = SqliteStateStore.SelectedSchema8AuthoritySuffix;
                File.Copy(path + marker, destination + marker);
                return destination;
            }
            OwnedCar Car(PlayerProfile p) => p.cars.Single(c => c.instanceId == carId);
            PartInstance Filter(PlayerProfile p) => p.parts.Single(item => item.instanceId ==
                Car(p).installed.slots.Single(b => b.slot == nameof(PartCategory.OilFilter)).partInstanceId);
            int Stock(PlayerProfile p) => PartsMarket.Stock(p, definition).units;
            var predecessor = SqliteStateStore.ReadSelectedSchema7(path, catalog);
            predecessor.LoadedProfile.catalog = catalog;
            check(Commit(Quote(predecessor, "unsupported")).Status == TypedCheckoutCommitStatus.Rejected,
                "The predecessor cannot process a scoped oil service");
            SqliteStateStore.InstallSelectedSchema8(path, catalog);
            var before = Load();
            var source = before.LoadedProfile;
            var command = Quote(before, "oil-stock");
            var ordinary = PaidEconomy.Preview(source, catalog, policy, ValuationPolicy.Defaults(),
                new PaymentRequest { kind = PaymentKind.OilChange, carId = carId }, command.AcceptedUtcTicks);
            check(command.Cost == ordinary.cost && command.Litres == ordinary.oil && command.Filter.Quote.LocalUnits == 1 &&
                command.Filter.Quote.Fee == 0 && command.Filter.ActiveHolds.Sum(h => h.Units) == 1,
                "Full oil volume, labour and one unreserved filter match the existing service quote");
            check(Stock(source) == 2 && Filter(source).instanceId == oldId && Car(source).fluids.oilLitres == .5 &&
                Car(source).fluids.oilCondition == .45 && source.cash == profile.cash,
                "Planning leaves the source hardware, balance, fluid and market intact");
            check(SqliteStateStore.CommitOilChange(command, command.ExpiresUtcTicks).Status == TypedCheckoutCommitStatus.Rejected,
                "The worker rejects expired oil service");
            var staleOwner = Load();
            Filter(staleOwner.LoadedProfile).condition.health = .3f;
            var stale = Quote(staleOwner, "stale-filter");
            check(Commit(stale).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                SqliteStateStore.ReconcileOilChange(stale).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "A different filter condition at equal revisions cannot prove the reviewed state");
            var staleStock = Load();
            PartsMarket.Stock(staleStock.LoadedProfile, definition).units = 1;
            check(Commit(Quote(staleStock, "stale-stock")).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "The worker refuses an unreviewed stock change");
            foreach (string stage in new[] { "after-state-rows", "before-commit" })
            {
                var result = Commit(command, stage);
                var rolled = Load();
                check(result.Status == TypedCheckoutCommitStatus.Rejected && result.Error == "Injected at " + stage &&
                    rolled.Commit == before.Commit && rolled.LoadedProfile.cash == source.cash && Stock(rolled.LoadedProfile) == 2 &&
                    Filter(rolled.LoadedProfile).instanceId == oldId && Car(rolled.LoadedProfile).fluids.oilCondition == .45 &&
                    rolled.LoadedProfile.parts.Count == source.parts.Count &&
                    SqliteStateStore.ReconcileOilChange(command).Status == TypedCheckoutCommitStatus.NotCommitted,
                    "Rollback retains the whole original state at " + stage + " / " + result.Error);
            }
            var lost = Commit(command, "after-commit");
            var recovered = SqliteStateStore.ReconcileOilChange(command);
            check(lost.Status == TypedCheckoutCommitStatus.OutcomeUnknown && lost.Error == "Injected at after-commit" &&
                recovered.Status == TypedCheckoutCommitStatus.Replayed, "Lost acknowledgement / " + lost.Error + " / " + recovered.Error);
            var after = Load();
            var paid = after.LoadedProfile;
            var fresh = Filter(paid);
            var removed = paid.parts.Single(p => p.instanceId == oldId);
            check(removed.location == PartLocation.Inventory && string.IsNullOrEmpty(removed.ownerId) &&
                TypedPartRecord.CaptureCondition(oldId, removed.condition).HashHex() ==
                TypedPartRecord.CaptureCondition(oldId, Filter(source).condition).HashHex() &&
                fresh.instanceId == command.Filter.NewMemberId && fresh.definitionId == definition.id &&
                fresh.ownerId == target.engineAssemblyId && fresh.condition.health == 1 && fresh.condition.deposits == 0 &&
                paid.parts.Count == source.parts.Count + 1, "The new filter is fitted and the original retains every condition field");
            var expectedFluids = Car(source).fluids.Copy();
            expectedFluids.oilLitres = command.Litres;
            expectedFluids.oilCondition = 1;
            check(new FluidRefillFluidValues(Car(paid).fluids).Equals(new FluidRefillFluidValues(expectedFluids)) &&
                command.Car.Matches(Car(paid)) && paid.selectedOwnedVehicleId == selected && carId != selected,
                "Oil condition and volume change without disturbing fuel, fluid history or vehicle selection");
            check(TypedActiveTuneRecord.Capture(carId, Car(source).tune).HashHex() ==
                TypedActiveTuneRecord.Capture(carId, Car(paid).tune).HashHex(), "Service preserves the exact active tune");
            var receipt = paid.economyReceipts.Single(r => r.id == command.Identity.OperationId);
            check(receipt.operation == "OilChange" && receipt.target == carId && receipt.oilAdded == command.Litres &&
                paid.cash == source.cash - ordinary.cost && paid.revision == source.revision + 1 && after.Commit == before.Commit + 1 &&
                Stock(paid) == 1 && paid.inventory.cart.supply.Sum(s => s.units) == 1,
                "One receipt and one charge consume only free shelf stock");
            check(Commit(command).Status == TypedCheckoutCommitStatus.Replayed && Load().Commit == after.Commit &&
                Commit(Quote(before, command.Identity.OperationId)).Status == TypedCheckoutCommitStatus.IntentMismatch,
                "Retry never purchases a second filter or accepts a different physical identity");
            var express = Quote(after, "oil-express");
            var expressQuote = PaidEconomy.Preview(paid, catalog, policy, ValuationPolicy.Defaults(),
                new PaymentRequest { kind = PaymentKind.OilChange, carId = carId }, express.AcceptedUtcTicks);
            check(express.Filter.Quote.ExpressUnits == 1 && express.Filter.Quote.Fee == Math.Ceiling(definition.price * .07) &&
                express.Cost == expressQuote.cost && express.Litres == command.Litres &&
                Commit(express).Status == TypedCheckoutCommitStatus.Committed, "A full sump still incurs full service and the reserved last filter forces express");
            var final = Load();
            check(Stock(final.LoadedProfile) == 1 && final.LoadedProfile.inventory.cart.supply.Sum(h => h.units) == 1 &&
                final.LoadedProfile.cash == paid.cash - express.Cost && Filter(final.LoadedProfile).instanceId == express.Filter.NewMemberId &&
                SqliteStateStore.ReconcileOilChange(command).DurableCommit == final.Commit &&
                SqliteStateStore.ReconcileOilChange(express).Status == TypedCheckoutCommitStatus.Replayed,
                "The second replacement preserves the reserved unit and both payments reconcile");
            SqliteStateStore.DrainBackups();
            check(Load(CopySave("reopened")).Commit == final.Commit, "The durable backup reopens at the latest service");
            string reset = CopySave("reset");
            var fenced = Quote(final, "oil-reset", reset);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "oil-change:before-commit")
                    File.WriteAllText(reset + ".reset-generation", (final.Generation + 1).ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
            };
            var resetResult = Commit(fenced);
            using (var db = new SqliteNative(reset, true, create: false))
                check(resetResult.Status != TypedCheckoutCommitStatus.Committed && File.Exists(reset + ".reset-generation") &&
                    db.Scalar("SELECT 1 FROM economy_receipts WHERE id='oil-reset'") == null &&
                    db.Scalar("SELECT 1 FROM part_hardware WHERE part_id=?", fenced.Filter.NewMemberId) == null,
                    "A reset before commit leaves no receipt or replacement hardware");
            var advanced = Load().LoadedProfile;
            for (int j = 0; j < PaidEconomy.ReceiptLimit; j++)
            {
                PaidEconomy.Record(advanced, "later-" + j, "History", carId, advanced.cash, advanced.lastEconomyUtcTicks + 1);
                advanced.revision++;
            }
            SqliteStateStore.WriteSchema4Legacy(path, SqliteStateStore.CaptureSchema4Legacy(advanced, Application.version,
                null, SqliteStateStore.SelectedSchema8Version));
            var evicted = Load();
            check(evicted.LoadedProfile.economyReceipts.All(r => r.revision > express.NextOwner.LedgerRevision) &&
                Commit(command).Status == TypedCheckoutCommitStatus.Replayed && Commit(express).Status == TypedCheckoutCommitStatus.Replayed &&
                evicted.Commit == Load().Commit && Filter(evicted.LoadedProfile).instanceId == express.Filter.NewMemberId,
                "Both operations survive payment eviction and the schema 8 bridge without another replacement");

            // Use the existing profile bridge to exercise whole-save carry-forward and an
            // alternate shelf identity with no direct alias. Keep the main fixture untouched.
            string alternate = CopySave("alternate");
            var variant = Load(alternate).LoadedProfile;
            CartReservations.Clear(variant);
            var filter = Filter(variant);
            var slot = Car(variant).installed.slots.Single(b => b.partInstanceId == filter.instanceId);
            string upgraded = catalog.Id(Car(variant).vehicleId, PartCategory.OilFilter, 1);
            filter.definitionId = upgraded;
            filter.slot = slot.slot = ((int)PartCategory.OilFilter).ToString(CultureInfo.InvariantCulture);
            var upgradedShelf = PartsMarket.Stock(variant, catalog.Find(upgraded));
            upgradedShelf.definitions.Remove(upgraded);
            upgradedShelf.initialUnits = Math.Max(2, upgradedShelf.initialUnits);
            upgradedShelf.units = 2;
            variant.inventory.market.index = null;
            void SaveVariant(PlayerProfile p)
            {
                SqliteStateStore.WriteSchema4Legacy(alternate, SqliteStateStore.CaptureSchema4Legacy(p, Application.version,
                    null, SqliteStateStore.SelectedSchema8Version));
                SqliteStateStore.DrainBackups();
            }
            SaveVariant(variant);
            var aliasSource = Load(alternate);
            var alias = Quote(aliasSource, "alias", alternate);
            check(alias.Filter.DefinitionId == upgraded && alias.Filter.Quote.LocalUnits == 1 &&
                !alias.Filter.ShelfDefinitions.Contains(upgraded) && alias.FilterCandidates.Length > 1,
                "Numeric slot uses the installed upgrade and its equivalent local filter shelf");
            var omitted = Load(alternate);
            omitted.LoadedProfile.inventory.market.parts.RemoveAt(alias.Filter.ShelfOrdinal);
            omitted.LoadedProfile.inventory.market.index = null;
            var missing = Quote(omitted, "missing-alias", alternate);
            check(missing.Filter.Quote.ExpressUnits == 1 && Commit(missing).Status == TypedCheckoutCommitStatus.OutcomeUnknown &&
                SqliteStateStore.ReconcileOilChange(missing).Status == TypedCheckoutCommitStatus.OutcomeUnknown,
                "An omitted equivalent shelf cannot turn available stock into an express purchase");
            var resultAlias = Commit(alias);
            var served = Load(alternate).LoadedProfile;
            check(resultAlias.Status == TypedCheckoutCommitStatus.Committed && Filter(served).definitionId == upgraded &&
                served.parts.Single(p => p.instanceId == filter.instanceId).location == PartLocation.Inventory &&
                PartsMarket.Stock(served, catalog.Find(upgraded)).units == 1 &&
                SqliteStateStore.ReconcileOilChange(alias).Status == TypedCheckoutCommitStatus.Replayed,
                "One upgraded filter displaces the original on the equivalent shelf / " + resultAlias.Error);

            string removedId = Filter(served).instanceId;
            PartOperations.Remove(served, carId, PartCategory.OilFilter);
            SaveVariant(served);
            var emptySource = Load(alternate);
            var purchase = Quote(emptySource, "empty-slot", alternate);
            var quote = PaidEconomy.Preview(emptySource.LoadedProfile, catalog, policy, ValuationPolicy.Defaults(),
                new PaymentRequest { kind = PaymentKind.OilChange, carId = carId }, purchase.AcceptedUtcTicks);
            var installed = Commit(purchase);
            var restored = Load(alternate).LoadedProfile;
            check(installed.Status == TypedCheckoutCommitStatus.Committed && purchase.Cost == quote.cost &&
                restored.cash == served.cash - quote.cost && Filter(restored).definitionId == definition.id &&
                restored.parts.Single(p => p.instanceId == removedId).location == PartLocation.Inventory &&
                restored.parts.Count == served.parts.Count + 1,
                "An empty slot buys a default filter, retaining the removed one / " + installed.Error);
        }

        static TypedCheckoutWriteOutcome Commit(TypedOilChangeWrite command, string failure = null)
        {
            if (failure != null)
                SqliteStateStore.FailureInjection = stage =>
                {
                    if (stage == "oil-change:" + failure) throw new IOException("Injected at " + failure);
                };
            try { return SqliteStateStore.CommitOilChange(command, command.AcceptedUtcTicks); }
            finally { SqliteStateStore.FailureInjection = null; }
        }
    }
}
#endif
