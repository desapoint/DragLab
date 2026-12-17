#if UNITY_EDITOR
using System;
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
    public static class Schema8InventoryMoveChecks
    {
        public static void RunStandalone()
        {
            const string flag = "--draglab-s10c-schema8-move-run", prefix = "schema8-move-";
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, flag);
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run inventory move checks in batch Editor outside play mode.");
            if (!run.StartsWith(prefix, StringComparison.Ordinal) || run.Length <= prefix.Length || run.Length > 64 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide " + flag + " " + prefix + "<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new inventory move output directory.");
            Directory.CreateDirectory(root);

            int count = 0;
            var log = new StringBuilder("S10C_SCHEMA8_INVENTORY_MOVE\nUnity=" + Application.unityVersion + " SQLite=" + SqliteNative.Version + "\n");
            void Check(bool passes, string label)
            {
                if (!passes) throw new InvalidDataException(label);
                count++;
                log.AppendLine("PASS|" + label);
            }

            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                VerifyMoves(root, Check);
                VerifyHandoff(root, Check);
                VerifyReservedPart(root, Check);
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
            internal readonly string Path, EngineId, IncomingId, OutgoingId;
            internal readonly MechanicalCatalog Catalog;

            internal Fixture(string path, bool reserved)
            {
                Path = path;
                CartPreviewCharacterizationFixtures.CreateNormalized(out var p, out string selected, 20261216u);
                Catalog = p.catalog;
                var donor = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(p);
                var engine = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(p, donor.instanceId);
                engine.customName = "Stored build";
                EngineId = engine.instanceId;
                OutgoingId = engine.slots.Single(row => row.slot == PartCategory.Pistons.ToString()).partInstanceId;
                var outgoing = Part(p, OutgoingId);
                IncomingId = PartOperations.Buy(p, Catalog, donor.instanceId, outgoing.definitionId, install: false);
                var incoming = Part(p, IncomingId);
                incoming.condition.health = .72f;
                incoming.condition.elements[0].health = .64f;
                outgoing.condition.health = .82f;
                outgoing.condition.elements[0].health = .79f;
                VehicleCollection.Select(p, selected);
                CartReservations.Capture(p, selected, new[]
                {
                    reserved
                        ? new PartCartLine { action = CartAction.SellPart, assetId = IncomingId, quantity = 1 }
                        : new PartCartLine { action = CartAction.BuyUsed, assetId = p.inventory.dealer.First().Id, quantity = 1 }
                });
                SqliteStateStore.WriteSelectedSchema4(Path, SqliteStateStore.CaptureSchema4Legacy(p, Application.version,
                    null, SqliteStateStore.SelectedSchema7Version));
                SqliteStateStore.DrainBackups();
            }

            internal SqliteStateLoadResult Load(bool predecessor = false)
            {
                var loaded = predecessor ? SqliteStateStore.ReadSelectedSchema7(Path, Catalog) :
                    SqliteStateStore.ReadSelectedSchema8Primary(Path, Catalog);
                loaded.LoadedProfile.catalog = Catalog;
                return loaded;
            }

            internal void Install()
            {
                SqliteStateStore.DrainBackups();
                SqliteStateStore.InstallSelectedSchema8(Path, Catalog);
            }

            internal TypedInventoryMoveWrite Prepare(SqliteStateLoadResult loaded, string operation, bool install, bool legacy = false)
            {
                var owner = loaded.LoadedProfile;
                var move = StoredEnginePartMove.Prepare(owner, EngineId, IncomingId, install);
                var facts = legacy ? null : new TypedInventoryMoveOwnerFacts(move.Engine, owner.SelectedCar,
                    owner.cash, owner.lastEconomyUtcTicks);
                return new TypedInventoryMoveWrite(new TypedSaveSlotBinding(Path, "s10c-move", loaded.Generation),
                    loaded.OwnerReceipt, owner.SelectedCar?.instanceId, TypedOwnerPlacementRecords.CaptureEnginePlacement(move.Engine),
                    TypedInventoryMoveWrite.CaptureRows(move), operation, 638000000000000000L, facts);
            }
        }

        static void VerifyMoves(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "moves.sqlite3"), reserved: false);
            f.Install();
            var initial = f.Load();
            var p = initial.LoadedProfile;
            string before = Digest(f.Path), retained = RetainedRows(f.Path);
            string incoming = Condition(Part(p, f.IncomingId)), outgoing = Condition(Part(p, f.OutgoingId));
            check(Part(p, f.IncomingId).condition.elements.Length > 1, "Fixture includes individual piston member records");
            check(!string.IsNullOrEmpty(p.SelectedCar.engineAssemblyId) && p.SelectedCar.engineAssemblyId != f.EngineId &&
                string.IsNullOrEmpty(p.engines.Single(e => e.instanceId == f.EngineId).parentVehicleId),
                "Selected car remains mounted while the tested engine is detached");

            long jsonCalls = RuntimeDataEncodingProbe.CurrentThreadJsonCallCount;
            var fit = f.Prepare(initial, "fit-current", install: true);
            check(RuntimeDataEncodingProbe.CurrentThreadJsonCallCount == jsonCalls &&
                Part(p, f.IncomingId).location == PartLocation.Inventory, "Preparing fit uses scoped rows and leaves the owner untouched");
            var fuel = p.SelectedCar.fuel;
            double original = fuel.litres;
            fuel.litres = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(original) ^ 1L);
            var staleFuel = f.Prepare(initial, "fit-stale-fuel", install: true);
            fuel.litres = original;
            check(SqliteStateStore.CommitInventoryMove(staleFuel).Status == TypedInventoryMoveStatus.Stale &&
                Digest(f.Path) == before, "One-bit fuel change refuses the write at the original commit");
            var engine = p.engines.Single(e => e.instanceId == f.EngineId);
            engine.customName = "Unstored rename";
            var staleEngine = f.Prepare(initial, "fit-stale-engine", install: true);
            engine.customName = "Stored build";
            check(SqliteStateStore.CommitInventoryMove(staleEngine).Status == TypedInventoryMoveStatus.Stale &&
                Digest(f.Path) == before, "An unstored rename cannot authorize a move at the original commit");
            string selected = p.SelectedCar.instanceId;
            VehicleCollection.Select(p, p.cars.Single(car => car.instanceId != selected).instanceId);
            var staleSelection = f.Prepare(initial, "fit-stale-selection", install: true);
            VehicleCollection.Select(p, selected);
            check(SqliteStateStore.CommitInventoryMove(staleSelection).Status == TypedInventoryMoveStatus.Stale &&
                Digest(f.Path) == before, "Changing the live selection cannot authorize a move at the original commit");
            check(SqliteStateStore.CommitInventoryMove(f.Prepare(initial, "legacy-pending", true, legacy: true)).Status ==
                TypedInventoryMoveStatus.Stale && Digest(f.Path) == before, "A fresh schema-8 write requires typed review facts");

            var rolledBack = Inject(fit, "before-commit");
            check(rolledBack.Status == TypedInventoryMoveStatus.RolledBack && Digest(f.Path) == before,
                "Fit rollback preserves the owner clock and aggregate");
            check(SqliteStateStore.ReconcileInventoryMove(fit, AsUnknown(rolledBack)).Status == TypedInventoryMoveStatus.RolledBack,
                "Rollback proof matches the unchanged profile");
            var lost = Inject(fit, "after-commit");
            check(lost.Status == TypedInventoryMoveStatus.Unknown, "Committed fit loses its acknowledgement");
            var confirmed = SqliteStateStore.ReconcileInventoryMove(fit, lost);
            check(confirmed.Status == TypedInventoryMoveStatus.Committed, "Recovered fit has the exact committed proof / " + confirmed.Error);
            var fitted = f.Load();
            check(SqliteStateStore.VerifyRecoveredInventoryMove(fit, confirmed, fitted.OwnerReceipt),
                "Controlled reload confirms the durable receipt at the exact owner");
            var assembly = fitted.LoadedProfile.engines.Single(e => e.instanceId == f.EngineId);
            check(assembly.slots.Single(s => s.slot == PartCategory.Pistons.ToString()).partInstanceId == f.IncomingId &&
                Part(fitted.LoadedProfile, f.IncomingId).ownerId == f.EngineId &&
                Part(fitted.LoadedProfile, f.OutgoingId).location == PartLocation.Inventory,
                "Fit persists the original incoming ID and displaces the original installed set");
            check(Condition(Part(fitted.LoadedProfile, f.IncomingId)) == incoming &&
                Condition(Part(fitted.LoadedProfile, f.OutgoingId)) == outgoing,
                "Both physical sets retain exact conditions and member identities");
            check(fitted.Commit == initial.Commit + 1 && RetainedRows(f.Path) == retained &&
                ReceiptVersions(f.Path) == "2", "Fit leaves fuel, cash, dealer stock and hold rows exact, with one version-2 receipt");

            string committed = Digest(f.Path);
            check(SqliteStateStore.CommitInventoryMove(fit).Status == TypedInventoryMoveStatus.Committed &&
                Digest(f.Path) == committed && ReceiptVersions(f.Path) == "2", "Fit replay changes no clock or receipt");
            var remove = f.Prepare(fitted, "remove-current", install: false);
            var removed = SqliteStateStore.CommitInventoryMove(remove);
            check(removed.Status == TypedInventoryMoveStatus.Committed, "Remove commits / " + removed.Error);
            var final = f.Load();
            check(Part(final.LoadedProfile, f.IncomingId).location == PartLocation.Inventory &&
                final.LoadedProfile.engines.Single(e => e.instanceId == f.EngineId).slots.All(s => s.slot != PartCategory.Pistons.ToString()) &&
                Condition(Part(final.LoadedProfile, f.IncomingId)) == incoming && RetainedRows(f.Path) == retained &&
                final.Commit == initial.Commit + 2 && ReceiptVersions(f.Path) == "2,2", "Remove clears the slot without changing condition or resources");
            var advanced = SqliteStateStore.ReconcileInventoryMove(fit, lost);
            check(advanced.Status == TypedInventoryMoveStatus.Committed && advanced.RequiresRecovery &&
                SqliteStateStore.VerifyRecoveredInventoryMove(fit, advanced, final.OwnerReceipt),
                "Advanced recovery proves the original receipt without publishing superseded bindings");
            check(!SqliteStateStore.VerifyRecoveredInventoryMove(fit, advanced, fitted.OwnerReceipt),
                "Recovery refuses a stale reopened owner after a later commit");

            // The marker models a reset published after the command was
            // reviewed. Use a separate disposable save to keep the successful
            // move family openable for independent verification.
            SqliteStateStore.DrainBackups();
            string reset = Path.Combine(root, "reset-fenced.sqlite3");
            File.Copy(f.Path + ".bak", reset);
            string authority = SqliteStateStore.SelectedSchema8AuthoritySuffix;
            File.Copy(f.Path + authority, reset + authority);
            var resetOwner = SqliteStateStore.ReadSelectedSchema8Primary(reset, f.Catalog);
            resetOwner.LoadedProfile.catalog = f.Catalog;
            var resetFixture = StoredEnginePartMove.Prepare(resetOwner.LoadedProfile, f.EngineId, f.IncomingId, install: true);
            var resetWrite = new TypedInventoryMoveWrite(new TypedSaveSlotBinding(reset, "s10c-move", resetOwner.Generation),
                resetOwner.OwnerReceipt, resetOwner.LoadedProfile.SelectedCar.instanceId,
                TypedOwnerPlacementRecords.CaptureEnginePlacement(resetFixture.Engine), TypedInventoryMoveWrite.CaptureRows(resetFixture),
                "reset-fenced-fit", 638000000000000000L, new TypedInventoryMoveOwnerFacts(resetFixture.Engine,
                    resetOwner.LoadedProfile.SelectedCar, resetOwner.LoadedProfile.cash, resetOwner.LoadedProfile.lastEconomyUtcTicks));
            string resetBefore = Digest(reset);
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "inventory-move:before-commit")
                    File.WriteAllText(reset + ".reset-generation", (resetOwner.Generation + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        new UTF8Encoding(false));
            };
            try
            {
                var fenced = SqliteStateStore.CommitInventoryMove(resetWrite);
                check(fenced.Status == TypedInventoryMoveStatus.RolledBack && fenced.Error.Contains("reset") && Digest(reset) == resetBefore,
                    "A newer reset arriving before commit rolls back the entire move");
            }
            finally { SqliteStateStore.FailureInjection = null; }
        }

        static void VerifyHandoff(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "handoff.sqlite3"), reserved: false);
            var initial = f.Load(predecessor: true);
            var fit = f.Prepare(initial, "fit-predecessor", true, legacy: true);
            var lost = Inject(fit, "after-commit");
            check(lost.Status == TypedInventoryMoveStatus.Unknown && ReceiptVersions(f.Path) == "1",
                "Predecessor commits version-1 receipt before losing its acknowledgement");
            var remove = f.Prepare(f.Load(predecessor: true), "remove-predecessor", false, legacy: true);
            var rollback = Inject(remove, "before-commit");
            check(rollback.Status == TypedInventoryMoveStatus.RolledBack, "Predecessor rolls a remove back before migration");
            f.Install();
            string installed = Digest(f.Path);
            check(SqliteStateStore.ReconcileInventoryMove(fit, AsUnknown(lost, new string('0', 64))).Status !=
                TypedInventoryMoveStatus.Committed, "Handoff refuses a fabricated original digest");
            var acknowledged = SqliteStateStore.ReconcileInventoryMove(fit, lost);
            check(acknowledged.Status == TypedInventoryMoveStatus.Committed &&
                SqliteStateStore.VerifyRecoveredInventoryMove(fit, acknowledged, f.Load().OwnerReceipt),
                "Handoff confirms the committed predecessor fit / " + acknowledged.Error);
            string archive = f.Path + ".schema-7.bak";
            string unavailable = archive + ".fixture-unavailable";
            SqliteStateStore.DrainBackups();
            File.Move(archive, unavailable);
            try
            {
                check(SqliteStateStore.CommitInventoryMove(fit).Status != TypedInventoryMoveStatus.Committed &&
                    !SqliteStateStore.VerifyRecoveredInventoryMove(fit, acknowledged, f.Load().OwnerReceipt) &&
                    Digest(f.Path) == installed, "A version-1 receipt alone cannot confirm a migrated move without the authenticated archive");
            }
            finally { File.Move(unavailable, archive); }
            var rolledBack = SqliteStateStore.ReconcileInventoryMove(remove, AsUnknown(rollback));
            check(rolledBack.Status == TypedInventoryMoveStatus.RolledBack, "Handoff proves predecessor remove rolled back / " + rolledBack.Error);
            check(SqliteStateStore.CommitInventoryMove(remove).Status == TypedInventoryMoveStatus.Stale &&
                Digest(f.Path) == installed && ReceiptVersions(f.Path) == "1" &&
                Part(f.Load().LoadedProfile, f.IncomingId).ownerId == f.EngineId,
                "An uncommitted predecessor command cannot replay as a new write after handoff");
        }

        static void VerifyReservedPart(string root, Action<bool, string> check)
        {
            var f = new Fixture(Path.Combine(root, "reserved.sqlite3"), reserved: true);
            f.Install();
            string before = Digest(f.Path), retained = RetainedRows(f.Path);
            var outcome = SqliteStateStore.CommitInventoryMove(f.Prepare(f.Load(), "reserved-fit", true));
            check(outcome.Status == TypedInventoryMoveStatus.RolledBack && outcome.Error.Contains("reserved") &&
                before == Digest(f.Path) && retained == RetainedRows(f.Path) && ReceiptVersions(f.Path) == null &&
                Part(f.Load().LoadedProfile, f.IncomingId).location == PartLocation.Inventory,
                "A cart with the incoming set blocks the move and keeps the saved reservation");
        }

        static TypedInventoryMoveOutcome Inject(TypedInventoryMoveWrite command, string phase)
        {
            SqliteStateStore.FailureInjection = stage =>
            {
                if (stage == "inventory-move:" + phase) throw new IOException("Inventory move fixture " + phase);
            };
            try { return SqliteStateStore.CommitInventoryMove(command); }
            finally { SqliteStateStore.FailureInjection = null; }
        }

        static TypedInventoryMoveOutcome AsUnknown(TypedInventoryMoveOutcome prior, string after = null)
            => new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, prior.ExpectedOwner, prior.NextOwner,
                prior.Error, prior.BeforeDigest, after ?? prior.AfterDigest);

        static PartInstance Part(PlayerProfile p, string id) => p.parts.Single(part => part.instanceId == id);

        static string Condition(PartInstance part)
            => TypedPartRecord.CaptureCondition(part.instanceId, part.condition).HashHex() + "|" +
                string.Join("|", TypedPartRecord.CaptureMembers(part).Select(row => row.HashHex()));

        static string Digest(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            return string.Join("|", db.Query("SELECT value FROM state_meta WHERE name IN ('commit_id','ledger_revision','records_digest') ORDER BY name")
                .Select(row => row[0]));
        }

        static string RetainedRows(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            string economy = string.Join("|", db.Query("SELECT cash,last_economy_utc_ticks FROM profile_economy").Single());
            return economy + "\n" + string.Join("\n", db.Query("SELECT family,record_key,row_hash_hex FROM record_integrity WHERE " +
                "family NOT IN ('part_hardware','owner_slot_bindings','profile_economy','operation_receipts') ORDER BY family,record_key")
                .Select(row => string.Join("|", row)));
        }

        static string ReceiptVersions(string path)
        {
            using var db = new SqliteNative(path, true, create: false);
            return db.Scalar("SELECT group_concat(intent_version) FROM (SELECT intent_version FROM operation_receipts ORDER BY storage_commit_after)");
        }
    }
}
#endif
