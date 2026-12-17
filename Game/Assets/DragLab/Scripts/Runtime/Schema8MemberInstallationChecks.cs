#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema8MemberInstallationChecks
    {
        const long FixtureTime = 638000000000000000L;

        public static void RunStandalone()
        {
            const string flag = "--draglab-s10c-schema8-member-run", prefix = "schema8-member-";
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, flag);
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run the member installation fixture in batch Editor outside play mode.");
            if (!run.StartsWith(prefix, StringComparison.Ordinal) || run.Length <= prefix.Length || run.Length > 64 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide " + flag + " " + prefix + "<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new member installation output directory.");
            Directory.CreateDirectory(root);
            var log = new StringBuilder("S10C_SCHEMA8_MEMBER_INSTALLATION\nUnity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version + "\n");
            int count = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidDataException(label);
                count++;
                log.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                VerifyCurrent(root, Check);
                VerifyHandoff(root, Check);
                log.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                log.AppendLine("RESULT|FAIL|assertions=" + count);
                log.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), log.ToString(), new UTF8Encoding(false, true));
            }
        }

        sealed class Fixture
        {
            internal readonly string Path, CarId, EngineId, PackId, PistonId, TirePackId;
            internal readonly TireSwapAssignment[] TireSwap;
            internal readonly MechanicalCatalog Catalog;

            internal Fixture(string path, bool includeTires)
            {
                Path = path;
                CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string selected, 20261217u);
                Catalog = owner.catalog;
                CarId = selected;
                var model = Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Single(v => v.spec.id == owner.SelectedCar.vehicleId);
                string donor = VehicleCollection.Buy(owner, Catalog, new VehicleOffer
                {
                    model = model.spec.id, price = 1, stock = model.CreateStockTune(), paint = "#FFFFFF"
                });
                var engine = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(owner, donor);
                engine.customName = "Member fixture engine";
                EngineId = engine.instanceId;
                PackId = engine.slots.Single(slot => slot.slot == PartCategory.Pistons.ToString()).partInstanceId;
                var pack = Part(owner, PackId);
                PistonId = pack.condition.elements[0].id;
                foreach (var member in pack.condition.elements)
                {
                    member.health = .42f;
                    member.fault = ElementFault.Disabled;
                }
                pack.condition.elements[0].fault = ElementFault.CompressionLeak;
                pack.condition.elements[0].severity = .23f;
                EngineElementService.RefreshAggregate(pack.condition);
                VehicleCollection.Select(owner, CarId);

                TirePackId = owner.SelectedCar.installed.slots.Single(slot => slot.slot == PartCategory.Tires.ToString()).partInstanceId;
                if (includeTires)
                {
                    string tires = Part(owner, TirePackId).definitionId;
                    var front = InventoryUnits.Buy(owner, CarId, tires, "tire");
                    front.tire.health = .73f;
                    front.tire.consumedLife = .27;
                    front.tire.distanceM = 12345;
                    var rear = InventoryUnits.Buy(owner, CarId, tires, "tire");
                    rear.tire.health = .68f;
                    rear.tire.consumedLife = .32;
                    rear.tire.distanceM = 23456;
                    TireSwap = new[] { new TireSwapAssignment(front.element.id, 0), new TireSwapAssignment(rear.element.id, 3) };
                }

                var market = owner.inventory.market;
                var shelf = PartsMarket.Stock(owner, Catalog.Find(pack.definitionId));
                if (shelf == null)
                {
                    shelf = new NewPartStock { definitions = { pack.definitionId }, discovered = true };
                    market.parts.Add(shelf);
                    market.index = null;
                }
                shelf.initialUnits = Math.Max(shelf.initialUnits, 2);
                shelf.units = 2;
                shelf.deliveryPercent = 7;
                CartReservations.Capture(owner, donor, new[] { new PartCartLine
                {
                    action = CartAction.NewUnits, definitionId = pack.definitionId, role = pack.condition.elements[0].role
                } });
                SqliteStateStore.WriteSelectedSchema4(Path, SqliteStateStore.CaptureSchema4Legacy(owner, Application.version,
                    null, SqliteStateStore.SelectedSchema7Version));
                SqliteStateStore.DrainBackups();
            }

            internal void Migrate()
            {
                SqliteStateStore.DrainBackups();
                SqliteStateStore.InstallSelectedSchema8(Path, Catalog);
            }

            internal SqliteStateLoadResult Load(bool predecessor = false)
            {
                var loaded = predecessor ? SqliteStateStore.ReadSelectedSchema7(Path, Catalog) :
                    SqliteStateStore.ReadSelectedSchema8Primary(Path, Catalog);
                loaded.LoadedProfile.catalog = Catalog;
                return loaded;
            }

            internal TypedMemberInstallationWrite Tires(SqliteStateLoadResult loaded, string operation)
            {
                var move = IndividualMemberInstallation.PrepareTires(loaded.LoadedProfile, CarId, TireSwap);
                return Prepare(loaded, move, operation, false);
            }

            internal TypedMemberInstallationWrite Piston(SqliteStateLoadResult loaded, string memberId,
                string operation, bool predecessor = false, string savePath = null)
            {
                var owner = loaded.LoadedProfile;
                var pack = Part(owner, PackId);
                var quote = PartsMarket.Quote(owner, Catalog.Find(pack.definitionId), pack.condition.elements.Length, true);
                var move = IndividualMemberInstallation.PrepareStoredPurchase(owner, EngineId, PackId, memberId, quote.cost);
                return Prepare(loaded, move, operation, predecessor, savePath);
            }

            internal TypedMemberInstallationWrite ReusePiston(SqliteStateLoadResult loaded, string memberId, string unitId)
                => Prepare(loaded, IndividualMemberInstallation.PrepareStored(loaded.LoadedProfile, EngineId, PackId, memberId, unitId),
                    "reuse-stored", false);

            TypedMemberInstallationWrite Prepare(SqliteStateLoadResult loaded, IndividualMemberInstallation move,
                string operation, bool predecessor, string savePath = null)
                => PrototypeGame.CaptureMemberInstallationForVerification(loaded.LoadedProfile, move,
                    new TypedSaveSlotBinding(savePath ?? Path, "s10c-member", loaded.Generation), loaded.OwnerReceipt,
                    operation, FixtureTime, predecessor);
        }

        static void VerifyCurrent(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "members.sqlite3"), includeTires: true);
            f.Migrate();
            var initial = f.Load();
            var live = initial.LoadedProfile;
            string original = Digest(f.Path), retained = RetainedRows(f.Path);
            var beforeTires = Part(live, f.TirePackId).condition.tires;
            string[] tireIds = beforeTires.Select(tire => tire.id).ToArray();
            string stockTire = Part(live, f.TirePackId).definitionId;
            check(string.IsNullOrEmpty(beforeTires[0].definitionId) && string.IsNullOrEmpty(beforeTires[3].definitionId),
                "Original fitted tires inherit their pack specification");
            var fuel = live.SelectedCar.fuel;
            double litres = fuel.litres;
            fuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(litres) ^ 1L);
            var staleFuel = f.Tires(initial, "stale-fuel");
            fuel.litres = litres;
            check(SqliteStateStore.CommitMemberInstallation(staleFuel).Status == TypedInventoryMoveStatus.Stale &&
                original == Digest(f.Path), "One-bit selected fuel mismatch refuses the tire write");

            long json = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            var tires = f.Tires(initial, "mount-two-tires");
            check(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == json && live.looseEngineElements.Count >= 2 &&
                Part(live, f.TirePackId).condition.tires.Select(tire => tire.id).SequenceEqual(tireIds),
                "Swap preparation preserves the live tire rows without runtime JSON");
            var failed = Inject(tires, "after-state-rows");
            check(failed.Status == TypedInventoryMoveStatus.RolledBack && original == Digest(f.Path) &&
                SqliteStateStore.ReconcileMemberInstallation(tires, Unknown(failed)).Status == TypedInventoryMoveStatus.RolledBack,
                "Tire rollback preserves the typed owner and reconciles the unchanged baseline");
            var lostTires = Inject(tires, "after-commit");
            check(lostTires.Status == TypedInventoryMoveStatus.Unknown, "Tire write can lose acknowledgement after commit");
            var confirmedTires = SqliteStateStore.ReconcileMemberInstallation(tires, lostTires);
            var mounted = f.Load();
            check(confirmedTires.Status == TypedInventoryMoveStatus.Committed &&
                SqliteStateStore.VerifyRecoveredMemberInstallation(tires, confirmedTires, mounted.OwnerReceipt),
                "Tire recovery authenticates the receipt and exact reopened owner / " + confirmedTires.Error);
            var afterTires = Part(mounted.LoadedProfile, f.TirePackId).condition.tires;
            check(afterTires[0].id == f.TireSwap[0].unitId && afterTires[3].id == f.TireSwap[1].unitId &&
                afterTires[1].id == tireIds[1] && afterTires[2].id == tireIds[2] &&
                afterTires[0].distanceM == 12345 && afterTires[3].distanceM == 23456 &&
                mounted.LoadedProfile.looseEngineElements.Any(u => u.element.id == tireIds[0] && u.definitionId == stockTire) &&
                mounted.LoadedProfile.looseEngineElements.Any(u => u.element.id == tireIds[3] && u.definitionId == stockTire),
                "Mounted tire swap preserves independent corners, incoming wear mileage and both displaced IDs");
            check(RetainedRows(f.Path) == retained && mounted.LoadedProfile.cash == live.cash &&
                mounted.Commit == initial.Commit + 1, "Tire write preserves cash, garage cores and reservations in one commit");

            var storedEngine = mounted.LoadedProfile.engines.Single(engine => engine.instanceId == f.EngineId);
            storedEngine.customName = "Unstored name";
            var staleEngine = f.Piston(mounted, f.PistonId, "stale-stored-name");
            storedEngine.customName = "Member fixture engine";
            string beforePurchase = Digest(f.Path);
            check(SqliteStateStore.CommitMemberInstallation(staleEngine).Status == TypedInventoryMoveStatus.Stale &&
                beforePurchase == Digest(f.Path), "An unstored detached engine rename refuses paid installation");
            var local = f.Piston(mounted, f.PistonId, "buy-local");
            check(local.Purchase.Quote.LocalUnits == 1 && local.Purchase.Quote.Fee == 0 &&
                local.Purchase.ActiveHolds.Sum(row => row.Units) == 1, "Stocked quote protects the matching reserved unit");
            var collision = SqliteStateStore.CommitMemberInstallation(WithPurchasedId(local, f.TirePackId));
            check(collision.Status == TypedInventoryMoveStatus.Stale && collision.Error.Contains("identity") &&
                beforePurchase == Digest(f.Path), "A generated member identity already used by owned hardware cannot charge or fit");
            var paidRollback = Inject(local, "before-commit");
            check(paidRollback.Status == TypedInventoryMoveStatus.RolledBack && beforePurchase == Digest(f.Path) &&
                SqliteStateStore.ReconcileMemberInstallation(local, Unknown(paidRollback)).Status == TypedInventoryMoveStatus.RolledBack,
                "A paid write interrupted before commit rolls back its exchange, cash, stock and receipt");
            var lostLocal = Inject(local, "after-commit");
            var confirmedLocal = SqliteStateStore.ReconcileMemberInstallation(local, lostLocal);
            var installedLocal = f.Load();
            check(lostLocal.Status == TypedInventoryMoveStatus.Unknown && confirmedLocal.Status == TypedInventoryMoveStatus.Committed &&
                SqliteStateStore.VerifyRecoveredMemberInstallation(local, confirmedLocal, installedLocal.OwnerReceipt),
                "A paid stocked installation recovers the committed receipt once / " + confirmedLocal.Error);
            CheckPiston(f, mounted, installedLocal, local, f.PistonId, 1, check);
            string afterLocal = Digest(f.Path);
            check(SqliteStateStore.CommitMemberInstallation(local).Status == TypedInventoryMoveStatus.Committed &&
                afterLocal == Digest(f.Path), "Replaying the paid installation has no second cash or stock debit");

            var express = f.Piston(installedLocal, local.Purchase.NewMemberId, "buy-express");
            check(express.Purchase.Quote.ExpressUnits == 1 && express.Purchase.Quote.LocalUnits == 0 &&
                express.Purchase.Quote.Fee > 0, "Express quote charges a fee while the last unit remains reserved");
            var expressSaved = SqliteStateStore.CommitMemberInstallation(express);
            check(expressSaved.Status == TypedInventoryMoveStatus.Committed, "Express installation commits / " + expressSaved.Error);
            var installedExpress = f.Load();
            CheckPiston(f, installedLocal, installedExpress, express, local.Purchase.NewMemberId, 0, check);
            var reuse = f.ReusePiston(installedExpress, express.Purchase.NewMemberId, f.PistonId);
            var reused = SqliteStateStore.CommitMemberInstallation(reuse);
            check(reused.Status == TypedInventoryMoveStatus.Committed, "Owned piston reuse commits / " + reused.Error);
            var final = f.Load();
            var restoredPiston = Part(final.LoadedProfile, f.PackId).condition.elements[0];
            check(restoredPiston.id == f.PistonId && restoredPiston.health == .42f &&
                restoredPiston.fault == ElementFault.CompressionLeak && restoredPiston.severity == .23f &&
                final.LoadedProfile.looseEngineElements.Last().element.id == express.Purchase.NewMemberId &&
                final.LoadedProfile.cash == installedExpress.LoadedProfile.cash,
                "Reusing the worn piston retains the original wear and returns the paid member without a charge");
            check(RetainedRows(f.Path) == retained && ReceiptVersions(f.Path) == "2,2,2,2" &&
                final.Commit == initial.Commit + 4 && final.LoadedProfile.lastEconomyUtcTicks == live.lastEconomyUtcTicks,
                "Four version-2 operations retain exact garage, economy time and cart rows");
            var advanced = SqliteStateStore.ReconcileMemberInstallation(tires, lostTires);
            check(advanced.Status == TypedInventoryMoveStatus.Committed && advanced.RequiresRecovery &&
                SqliteStateStore.VerifyRecoveredMemberInstallation(tires, advanced, final.OwnerReceipt) &&
                !SqliteStateStore.VerifyRecoveredMemberInstallation(tires, advanced, mounted.OwnerReceipt),
                "Earlier receipt confirms a newer verified owner and refuses a stale reopened owner");

            SqliteStateStore.DrainBackups();
            string reset = Path.Combine(root, "member-reset-fenced.sqlite3");
            File.Copy(f.Path + ".bak", reset);
            string authority = SqliteStateStore.SelectedSchema8AuthoritySuffix;
            File.Copy(f.Path + authority, reset + authority);
            var resetOwner = SqliteStateStore.ReadSelectedSchema8Primary(reset, f.Catalog);
            resetOwner.LoadedProfile.catalog = f.Catalog;
            var fenced = f.Piston(resetOwner, f.PistonId, "fenced-paid-install", savePath: reset);
            string resetBefore = Digest(reset);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "member-install:before-commit")
                    File.WriteAllText(reset + ".reset-generation", (resetOwner.Generation + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        new UTF8Encoding(false));
            };
            try
            {
                var resetResult = SqliteStateStore.CommitMemberInstallation(fenced);
                check(resetResult.Status == TypedInventoryMoveStatus.RolledBack && resetResult.Error.Contains("reset") &&
                    Digest(reset) == resetBefore, "A newer reset at the final payment fence rolls back all pending rows");
            }
            finally { SqliteStateStore.FailureInjection = null; }
        }

        static void CheckPiston(Fixture f, SqliteStateLoadResult before, SqliteStateLoadResult after,
            TypedMemberInstallationWrite write, string outgoingId, int debit, Action<bool, string> check)
        {
            var originalPack = Part(before.LoadedProfile, f.PackId);
            var savedPack = Part(after.LoadedProfile, f.PackId);
            int position = Array.FindIndex(originalPack.condition.elements, item => item.id == outgoingId);
            var returned = after.LoadedProfile.looseEngineElements.Last();
            check(savedPack.condition.elements[position].id == write.Purchase.NewMemberId && returned.element.id == outgoingId &&
                MemberCondition(returned.element) == MemberCondition(originalPack.condition.elements[position]) &&
                savedPack.condition.elements.Where((_, i) => i != position).Select(MemberCondition)
                    .SequenceEqual(originalPack.condition.elements.Where((_, i) => i != position).Select(MemberCondition)),
                "Paid replacement preserves the position, exact returned piston and every sibling condition");
            var definition = f.Catalog.Find(savedPack.definitionId);
            check(after.LoadedProfile.cash == before.LoadedProfile.cash - write.Purchase.Quote.Cost &&
                PartsMarket.Stock(after.LoadedProfile, definition).units == PartsMarket.Stock(before.LoadedProfile, definition).units - debit &&
                after.LoadedProfile.inventory.cart.supply.Single().units == 1 &&
                after.Commit == before.Commit + 1, "Paid replacement charges and debits exactly once while retaining the stock hold");
        }

        static void VerifyHandoff(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "member-handoff.sqlite3"), includeTires: false);
            var initial = f.Load(predecessor: true);
            var local = f.Piston(initial, f.PistonId, "v7-local", predecessor: true);
            var lost = Inject(local, "after-commit");
            check(lost.Status == TypedInventoryMoveStatus.Unknown && ReceiptVersions(f.Path) == "1",
                "Schema 7 paid installation writes its original version-1 receipt");
            var predecessor = f.Load(predecessor: true);
            var pending = f.Piston(predecessor, local.Purchase.NewMemberId, "v7-express", predecessor: true);
            var rolled = Inject(pending, "before-commit");
            check(rolled.Status == TypedInventoryMoveStatus.RolledBack, "Interrupted predecessor express installation rolls back");
            f.Migrate();
            string afterMigration = Digest(f.Path);
            var migrated = f.Load();
            var reconciled = SqliteStateStore.ReconcileMemberInstallation(local, lost);
            check(reconciled.Status == TypedInventoryMoveStatus.Committed &&
                SqliteStateStore.VerifyRecoveredMemberInstallation(local, reconciled, migrated.OwnerReceipt),
                "Migrated paid write verifies the archive and exact reopened receipt / " + reconciled.Error);
            string archive = f.Path + ".schema-7.bak";
            string unavailable = archive + ".fixture-unavailable";
            SqliteStateStore.DrainBackups();
            File.Move(archive, unavailable);
            try
            {
                check(SqliteStateStore.CommitMemberInstallation(local).Status != TypedInventoryMoveStatus.Committed &&
                    !SqliteStateStore.VerifyRecoveredMemberInstallation(local, reconciled, migrated.OwnerReceipt),
                    "Without the predecessor archive the retained version-1 receipt cannot confirm a migrated purchase");
            }
            finally { File.Move(unavailable, archive); }
            CheckPiston(f, initial, migrated, local, f.PistonId, 1, check);
            check(SqliteStateStore.ReconcileMemberInstallation(pending, Unknown(rolled)).Status == TypedInventoryMoveStatus.RolledBack &&
                SqliteStateStore.CommitMemberInstallation(pending).Status == TypedInventoryMoveStatus.Stale &&
                Digest(f.Path) == afterMigration && ReceiptVersions(f.Path) == "1",
                "Migrated rollback leaves no extra debit and an old pending command needs a fresh review");
        }

        static TypedInventoryMoveOutcome Inject(TypedMemberInstallationWrite command, string phase)
        {
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "member-install:" + phase) throw new IOException("Member fixture " + phase);
            };
            try { return SqliteStateStore.CommitMemberInstallation(command); }
            finally { SqliteStateStore.FailureInjection = null; }
        }

        static TypedInventoryMoveOutcome Unknown(TypedInventoryMoveOutcome prior)
            => new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, prior.ExpectedOwner, prior.NextOwner,
                prior.Error, prior.BeforeDigest, prior.AfterDigest);

        static TypedMemberInstallationWrite WithPurchasedId(TypedMemberInstallationWrite source, string id)
        {
            var original = source.Purchase;
            var evidence = new IndividualMemberPurchaseEvidence(original.DefinitionId, id, original.MemberCount, original.BasePrice,
                original.CashBefore, original.CashAfter, original.Quote, original.StockDeltas, original.HoldDeltas,
                original.MarketGeneration, original.VehicleStockGeneration, original.ShelfOrdinal, original.ShelfUnits,
                original.ShelfDeliveryPercent, original.ShelfDefinitions, original.EffectiveAvailableUnits, original.ActiveHolds, false);
            var rows = source.Rows.Select(row => row.Key.TableName == "part_members" && row.Key.RecordKey == original.NewMemberId
                ? new CheckoutRowDelta(null, new TypedStateRecord(row.After.TableName, id, row.After.Fields().Select(field =>
                    field.Name == "member_id" ? TypedStateField.Text("member_id", id) : field)))
                : row).ToArray();
            return new TypedMemberInstallationWrite(source.ExpectedBinding, source.ExpectedOwner, source.CarId,
                source.TargetPlacement, source.TargetBinding, rows, "colliding-member-id", FixtureTime,
                TypedMemberPurchase.Capture(evidence), source.OwnerFacts);
        }

        static PartInstance Part(PlayerProfile owner, string id) => owner.parts.Single(part => part.instanceId == id);

        static string MemberCondition(EngineElement member) => TypedPartMemberRecord.Capture(member, null, null).HashHex();

        static string Digest(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            return string.Join("|", db.Query("SELECT value FROM state_meta WHERE name IN ('commit_id','ledger_revision','records_digest') ORDER BY name")
                .Select(row => row[0]));
        }

        static string RetainedRows(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            return string.Join("\n", db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE " +
                "family NOT IN ('part_conditions','part_members','loose_part_units','profile_economy','operation_receipts','new_part_stock') " +
                "ORDER BY family,record_key").Select(row => string.Join("|", row)));
        }

        static string ReceiptVersions(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            return db.Scalar("SELECT group_concat(intent_version) FROM (SELECT intent_version FROM operation_receipts ORDER BY storage_commit_after)");
        }
    }
}
#endif
