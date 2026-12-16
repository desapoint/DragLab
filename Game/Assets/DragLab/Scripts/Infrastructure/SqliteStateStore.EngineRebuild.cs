using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static TypedInventoryMoveOutcome CommitEngineRebuild(TypedEngineRebuildWrite command)
        {
            if (command == null) return EngineRebuildFailure(TypedInventoryMoveStatus.Stale, null, "Engine rebuild command is missing.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return EngineRebuildFailure(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, "Selected rebuild database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, create: false);
                    db.Exec("BEGIN IMMEDIATE");
                    string beforeDigest = null, afterDigest = null;
                    SqliteStateOwnerReceipt next = null;
                    bool ownerVerified = false, baselineVerified = false, committed = false, rolledBack = false;
                    try
                    {
                        FailureInjection?.Invoke(EngineRebuildStage(command, "after-begin"));
                        int schema = VerifyEngineRebuildSchema(db, path);
                        long generation = VerifyMigrationClock(db, "reset_generation", true);
                        long commit = VerifyMigrationClock(db, "commit_id", true);
                        long ledger = VerifyMigrationClock(db, "ledger_revision", true);
                        long content = VerifyMigrationClock(db, "content_revision", true);
                        string physics = Meta(db, "physics_identity");
                        ResolveResetIntent(path, generation, commit);
                        var observed = new SqliteStateOwnerReceipt(commit, generation, ledger, content, physics);
                        if (generation == command.ExpectedBinding.ResetGeneration && generation >= ResetFloor(path) &&
                            HasExactEngineRebuildReceipt(db, command, schema, out bool predecessor))
                        {
                            var replay = ConfirmEngineRebuildReceipt(db, command, observed, null, schema, predecessor);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, observed.CommitId);
                            ScheduleBackup(path, schema);
                            return replay;
                        }
                        if (!SameEngineRebuildOwner(observed, command.ExpectedOwner) || generation != command.ExpectedBinding.ResetGeneration || generation < ResetFloor(path))
                        {
                            db.Exec("ROLLBACK");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, command.ExpectedOwner, observed, "Selected rebuild owner changed.");
                        }
                        ownerVerified = true;
                        VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId);
                        var rows = WithDurableEngineRebuildOrders(db, command);
                        VerifyEngineRebuildInputs(db, command, rows, schema);
                        var economy = ReadCheckoutEconomy(db);
                        VerifyCheckoutRow(db, command.ExpectedEconomy, economy, true);
                        if (!CheckoutRowsEqual(command.ExpectedEconomy, economy)) throw new InvalidDataException("Rebuild economy changed before confirmation.");
                        VerifyEngineRebuildReceiptWindow(db, command, after: false);
                        byte[] aggregate = ReadCheckoutAggregate(db);
                        beforeDigest = Hex(aggregate);
                        baselineVerified = true;
                        FailureInjection?.Invoke(EngineRebuildStage(command, "after-verify"));

                        Schema4CheckoutTables.ApplyScopedRows(db, rows);
                        ApplyCheckoutIntegrity(db, rows, aggregate);
                        VerifyCheckoutProjections(db, rows);
                        VerifyEngineRebuildResult(db, command, rows);
                        if (schema == SelectedSchema8Version)
                            VerifyEngineRebuildCarCore(db, command, after: true);
                        FailureInjection?.Invoke(EngineRebuildStage(command, "after-state-rows"));

                        long nextCommit = checked(commit + 1), nextLedger = checked(ledger + 1);
                        var nextEconomy = new SqliteEconomyState(command.CashAfter, nextLedger, command.LastEconomyUtcTicksAfter).AsStateRecord();
                        UpsertTypedRecord(db, nextEconomy);
                        ReplaceCheckoutIntegrity(db, economy, nextEconomy, aggregate);
                        if (command.IsStart)
                        {
                            if (command.ReceiptCountBefore == 256) EvictCheckoutEconomyReceipt(db, command.OldestReceiptIdBefore, aggregate);
                            var receipt = EngineRebuildPaidReceipt(db, command);
                            InsertCheckoutEconomyReceipt(db, receipt, aggregate);
                        }
                        var operation = schema == SelectedSchema8Version ? command.Schema8OperationReceipt : command.OperationReceipt;
                        InsertTypedRecords(db, new[] { operation });
                        ReplaceCheckoutIntegrity(db, null, operation, aggregate);
                        afterDigest = Hex(aggregate);
                        SetMeta(db, "records_digest", afterDigest);
                        SetMeta(db, "commit_id", nextCommit.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", nextLedger.ToString(CultureInfo.InvariantCulture));
                        next = command.NextOwner;
                        FailureInjection?.Invoke(EngineRebuildStage(command, "before-commit"));
                        if (generation < ResetFloor(path)) throw new InvalidDataException("Rebuild was fenced by a newer reset.");
                        db.Exec("COMMIT");
                        committed = true;
                        InvalidateRowsAfterTypedCommit(path, nextCommit);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke(EngineRebuildStage(command, "after-commit"));
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, command.ExpectedOwner, next, null, beforeDigest, afterDigest);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            try { db.Exec("ROLLBACK"); rolledBack = true; }
                            catch { return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, next, error.Message, beforeDigest, afterDigest); }
                        }
                        if (committed || next != null && !rolledBack || !ownerVerified || !rolledBack)
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, next, error.Message, beforeDigest, afterDigest);
                        if (!baselineVerified) return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, command.ExpectedOwner, command.ExpectedOwner, error.Message, beforeDigest, beforeDigest);
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, command.ExpectedOwner, command.ExpectedOwner, error.Message, beforeDigest, beforeDigest);
                    }
                }
            }
            catch (Exception error) { return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, null, error.Message); }
        }

        internal static TypedInventoryMoveOutcome ReconcileEngineRebuild(TypedEngineRebuildWrite command, TypedInventoryMoveOutcome prior)
        {
            if (command == null || prior?.Status != TypedInventoryMoveStatus.Unknown || !SameEngineRebuildOwner(command.ExpectedOwner, prior.ExpectedOwner))
                return EngineRebuildFailure(TypedInventoryMoveStatus.Unknown, command?.ExpectedOwner, "Engine rebuild reconciliation proof is incomplete.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, prior.NextOwner,
                            "Selected rebuild database is unavailable.", prior.BeforeDigest, prior.AfterDigest);
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, true, create: false);
                    db.Exec("BEGIN DEFERRED");
                    try
                    {
                        FailureInjection?.Invoke("engine-rebuild:reconcile");
                        int schema = VerifyEngineRebuildSchema(db, path);
                        long generation = VerifyMigrationClock(db, "reset_generation", true), commit = VerifyMigrationClock(db, "commit_id", true);
                        long ledger = VerifyMigrationClock(db, "ledger_revision", true), content = VerifyMigrationClock(db, "content_revision", true);
                        var current = new SqliteStateOwnerReceipt(commit, generation, ledger, content, Meta(db, "physics_identity"));
                        string digest = Meta(db, "records_digest");
                        if (generation != command.ExpectedBinding.ResetGeneration || generation < ResetFloor(path))
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, command.ExpectedOwner, current,
                                "Save generation changed during engine rebuild.", prior.BeforeDigest, prior.AfterDigest);
                        if (HasExactEngineRebuildReceipt(db, command, schema, out bool predecessor))
                        {
                            var recovered = ConfirmEngineRebuildReceipt(db, command, current, prior, schema, predecessor);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, current.CommitId);
                            ScheduleBackup(path, schema);
                            return recovered;
                        }
                        if (IsEngineRebuildBeforeState(db, command, current, digest, prior.BeforeDigest, schema))
                        {
                            db.Exec("COMMIT");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, command.ExpectedOwner, current, prior.Error, digest, digest);
                        }
                        db.Exec("COMMIT");
                        bool same = SameEngineRebuildOwner(current, command.ExpectedOwner);
                        bool unchanged = same && prior.BeforeDigest != null && digest == prior.BeforeDigest;
                        return new TypedInventoryMoveOutcome(same ? (unchanged ? TypedInventoryMoveStatus.Stale : TypedInventoryMoveStatus.Unknown) : TypedInventoryMoveStatus.Stale,
                            command.ExpectedOwner, current, same ? (unchanged ? "Rebuild baseline changed." : "Rebuild state could not be proven.") :
                            "Selected owner advanced without the exact engine rebuild receipt.", prior.BeforeDigest, prior.AfterDigest);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, prior.NextOwner, error.Message, prior.BeforeDigest, prior.AfterDigest); }
        }

        internal static bool VerifyRecoveredEngineRebuild(TypedEngineRebuildWrite command,
            TypedInventoryMoveOutcome outcome, SqliteStateOwnerReceipt recovered)
        {
            if (command == null || outcome?.Status != TypedInventoryMoveStatus.Committed || recovered == null ||
                !SameEngineRebuildOwner(outcome.ExpectedOwner, command.ExpectedOwner) || outcome.NextOwner == null ||
                recovered.Generation != command.ExpectedBinding.ResetGeneration || recovered.Generation < ResetFloor(command.ExpectedBinding.CanonicalPath) ||
                recovered.CommitId < outcome.NextOwner.CommitId || recovered.LedgerRevision < outcome.NextOwner.LedgerRevision ||
                recovered.ContentRevision != outcome.NextOwner.ContentRevision || recovered.PhysicsIdentity != outcome.NextOwner.PhysicsIdentity)
                return false;
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path)) return false;
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, true, create: false);
                    db.Exec("BEGIN DEFERRED");
                    try
                    {
                        int schema = VerifyEngineRebuildSchema(db, path);
                        if (!SameEngineRebuildOwner(ReadEngineOwner(db), recovered) ||
                            !HasExactEngineRebuildReceipt(db, command, schema, out bool predecessor)) return false;
                        var verified = ConfirmEngineRebuildReceipt(db, command, recovered, outcome, schema, predecessor);
                        db.Exec("COMMIT");
                        return verified.Status == TypedInventoryMoveStatus.Committed;
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch { return false; }
        }

        static int VerifyEngineRebuildSchema(SqliteNative db, string path)
        {
            int schema = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
            if (schema < SelectedSchema5Version)
                throw new InvalidDataException("Scoped engine rebuild requires typed rebuild storage.");
            if (schema == SelectedSchema8Version) ValidateSelectedLogicalContract(db);
            return schema;
        }

        static CheckoutRowDelta[] WithDurableEngineRebuildOrders(SqliteNative db, TypedEngineRebuildWrite command)
        {
            var rows = new List<CheckoutRowDelta>(command.Rows.Count);
            var tailText = db.Scalar("SELECT MAX(owned_order) FROM part_hardware");
            long tailStart = tailText == null ? 0 : checked(ParseSqlLong(tailText) + 1);
            foreach (var delta in command.Rows)
            {
                if (delta.Key.TableName == TypedPartRecord.HardwareTable)
                {
                    var actual = Schema4CheckoutTables.ReadScopedRow(db, delta.Key);
                    if (delta.Before != null) VerifyEngineRebuildPhysicalBaseline(db, delta.Before, actual, "owned_order");
                    else if (actual != null) throw new InvalidDataException("New rebuild part identity already exists.");
                    var order = actual?.Fields().SingleOrDefault(field => field.Name == "owned_order");
                    if (actual == null && delta.After != null)
                        order = TypedStateField.Int64("owned_order", checked(tailStart + delta.After.ReadInt64("owned_order")));
                    rows.Add(new CheckoutRowDelta(WithOrder(delta.Before, order), WithOrder(delta.After, order)));
                    continue;
                }
                if (delta.Key.TableName == TypedOwnerPlacementRecords.BindingTable && delta.Before != null && delta.After != null)
                {
                    var actual = Schema4CheckoutTables.ReadScopedRow(db, delta.Key);
                    VerifyEngineRebuildPhysicalBaseline(db, delta.Before, actual, "binding_order");
                    rows.Add(new CheckoutRowDelta(delta.Before, delta.After));
                    continue;
                }
                rows.Add(delta);
            }
            if (command.IsStart)
            {
                var epoch = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.EpochTable, ("singleton", 1L)).Single();
                long generation = epoch.ReadInt64("market_generation");
                foreach (var debit in CoalesceEngineRebuildSupplyDeltas(command.SupplyDeltas.Where(value => !value.IsHold).ToArray()))
                {
                    if (debit.Positions.Length != 1) throw new InvalidDataException("Rebuild stock shelf position is invalid.");
                    var found = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.StockTable,
                        ("market_generation", generation), ("stock_order", (long)debit.Positions[0]));
                    if (found.Length != 1)
                        throw new InvalidDataException("Rebuild stock shelf position is invalid.");
                    var before = found[0];
                    var after = new TypedStateRecord(before.TableName, before.RecordKey, before.Fields().Select(field =>
                        field.Name == "units" ? TypedStateField.Int64("units", debit.After) : field));
                    rows.Add(new CheckoutRowDelta(before, after));
                }
            }
            rows.AddRange(BuildDurableRebuildBindings(db, command));
            return MergeEngineRebuildDeltas(rows);

            static TypedStateRecord WithOrder(TypedStateRecord row, TypedStateField order)
                => row == null ? null : new TypedStateRecord(row.TableName, row.RecordKey,
                    row.Fields().Select(field => field.Name == "owned_order" ? (order ?? field) : field).ToArray());
        }

        static IReadOnlyList<CheckoutRowDelta> BuildDurableRebuildBindings(SqliteNative db, TypedEngineRebuildWrite command)
        {
            if (command.CarBeforeFacts == null || command.CarAfterFacts == null || command.EngineFacts == null) throw new InvalidDataException("Rebuild car or engine binding witnesses are missing.");
            var beforeRows = Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", command.CarId))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", command.EngineId))).ToArray();
            foreach (var row in beforeRows) VerifyCheckoutRow(db, row, row, true);
            var beforeExpected = RebuildBindingFacts(command, command.CarBeforeFacts);
            if (!SameBindingSet(beforeRows, beforeExpected)) throw new InvalidDataException("Rebuild before binding rows differ from the accepted car and engine facts.");
            var afterRows = RebuildBindingFacts(command, command.CarAfterFacts);
            var allKeys = beforeRows.Select(row => row.RecordKey).Union(afterRows.Select(row => row.RecordKey), StringComparer.Ordinal);
            var transitions = new List<CheckoutRowDelta>();
            foreach (string key in allKeys)
            {
                var oldRow = beforeRows.SingleOrDefault(row => row.RecordKey == key);
                var newRow = afterRows.SingleOrDefault(row => row.RecordKey == key);
                if (oldRow != null || newRow != null) transitions.Add(new CheckoutRowDelta(oldRow, newRow));
            }
            var oldInstalled = Schema4CheckoutTables.ReadScopedGroup(db, "installed_slots", ("owner_id", command.CarId))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, "installed_slots", ("owner_id", command.EngineId))).ToArray();
            var oldProjection = beforeRows.Select(InstalledSlotFromBinding).ToArray();
            if (!SameInstalledProjection(oldInstalled, oldProjection)) throw new InvalidDataException("Rebuild before installed-slot projection differs from authenticated bindings.");
            var newInstalled = afterRows.Select(row => new TypedStateRecord("installed_slots",
                TypedStateEncoding.CompositeKey(TypedStateField.Text("owner_id", row.ReadText("owner_id")), TypedStateField.Text("slot", row.ReadText("slot"))),
                new[] { TypedStateField.Text("owner_id", row.ReadText("owner_id")), TypedStateField.Text("slot", row.ReadText("slot")), TypedStateField.Text("part_id", row.ReadText("part_id")) })).ToArray();
            foreach (string key in oldInstalled.Select(row => row.RecordKey).Union(newInstalled.Select(row => row.RecordKey), StringComparer.Ordinal))
                transitions.Add(new CheckoutRowDelta(oldInstalled.SingleOrDefault(row => row.RecordKey == key), newInstalled.SingleOrDefault(row => row.RecordKey == key)));
            return transitions;
        }

        static List<TypedStateRecord> RebuildBindingFacts(TypedEngineRebuildWrite command, TypedStateRecord carFacts)
        {
            var engineSlots = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < command.EngineFacts.ReadInt64("binding_count"); i++)
                engineSlots.Add(command.EngineFacts.ReadText("binding_" + i.ToString("D3", CultureInfo.InvariantCulture) + "_slot"));
            var orders = new Dictionary<string, long>(StringComparer.Ordinal);
            var rows = new List<TypedStateRecord>();
            for (int i = 0; i < carFacts.ReadInt64("binding_count"); i++)
            {
                string prefix = "binding_" + i.ToString("D3", CultureInfo.InvariantCulture);
                string slot = carFacts.ReadText(prefix + "_slot"), part = carFacts.ReadText(prefix + "_part_id");
                string owner = engineSlots.Contains(slot) ? command.EngineId : command.CarId;
                orders.TryGetValue(owner, out long order);
                rows.Add(TypedOwnerPlacementRecords.CaptureBinding(owner, new SlotBinding { slot = slot, partInstanceId = part }, order));
                orders[owner] = order + 1;
            }
            return rows;
        }

        static bool SameBindingSet(IReadOnlyList<TypedStateRecord> actual, IReadOnlyList<TypedStateRecord> expected)
        {
            if (actual.Count != expected.Count) return false;
            var byKey = expected.ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
            foreach (var row in actual)
                if (!byKey.TryGetValue(row.RecordKey, out var wanted) || !CheckoutRowsEqual(row, wanted)) return false;
            return true;
        }

        static TypedStateRecord InstalledSlotFromBinding(TypedStateRecord binding)
        {
            var owner = TypedStateField.Text("owner_id", binding.ReadText("owner_id"));
            var slot = TypedStateField.Text("slot", binding.ReadText("slot"));
            return new TypedStateRecord("installed_slots", TypedStateEncoding.CompositeKey(owner, slot),
                new[] { owner, slot, TypedStateField.Text("part_id", binding.ReadText("part_id")) });
        }

        static bool SameInstalledProjection(IReadOnlyList<TypedStateRecord> actual, IReadOnlyList<TypedStateRecord> expected)
        {
            if (actual.Count != expected.Count) return false;
            var byKey = expected.ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
            foreach (var row in actual)
                if (!byKey.TryGetValue(row.RecordKey, out var wanted) || !CheckoutRowsEqual(row, wanted)) return false;
            return true;
        }

        static void VerifyEngineRebuildPhysicalBaseline(SqliteNative db, TypedStateRecord expected, TypedStateRecord actual, string ignoredField)
        {
            if (expected == null || actual == null || expected.TableName != actual.TableName || expected.RecordKey != actual.RecordKey)
                throw new InvalidDataException("Engine rebuild physical row identity changed.");
            var left = expected.Fields().Where(field => field.Name != ignoredField).ToArray();
            var right = actual.Fields().Where(field => field.Name != ignoredField).ToArray();
            if (left.Length != right.Length || left.Where((field, index) => !EngineRebuildFieldEqual(field, right[index])).Any() ||
                db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family=? AND record_key=?", actual.TableName, actual.RecordKey) != actual.HashHex())
                throw new InvalidDataException("Engine rebuild physical row changed or failed integrity verification.");
        }

        static bool EngineRebuildFieldEqual(TypedStateField left, TypedStateField right)
        {
            if (left.Name != right.Name || left.Kind != right.Kind) return false;
            switch (left.Kind)
            {
                case TypedStateValueKind.Null: return true;
                case TypedStateValueKind.Text: return left.TextValue == right.TextValue;
                case TypedStateValueKind.Int64: return left.Int64Value == right.Int64Value;
                case TypedStateValueKind.Blob: return left.BlobBytes.SequenceEqual(right.BlobBytes);
                default: return false;
            }
        }

        static CheckoutRowDelta[] MergeEngineRebuildDeltas(IReadOnlyList<CheckoutRowDelta> rows)
        {
            var merged = new Dictionary<(string Table, string Key), CheckoutRowDelta>();
            foreach (var delta in rows)
            {
                var key = (delta.Key.TableName, delta.Key.RecordKey);
                if (!merged.TryGetValue(key, out var prior)) { merged.Add(key, delta); continue; }
                if (prior.After != null && delta.Before != null && !CheckoutRowsEqual(prior.After, delta.Before))
                    throw new InvalidDataException("Engine rebuild contains a discontinuous row transition: " + key.TableName + ".");
                merged[key] = new CheckoutRowDelta(prior.Before ?? delta.Before, delta.After ?? prior.After);
            }
            return merged.Values.ToArray();
        }

        static void VerifyEngineRebuildInputs(SqliteNative db, TypedEngineRebuildWrite command, IReadOnlyList<CheckoutRowDelta> rows, int schema)
        {
            var jobs = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", command.CarId));
            if (command.IsStart)
            {
                if (jobs.Length != 0 || db.Scalar("SELECT 1 FROM engine_rebuild_jobs WHERE engine_id=? LIMIT 1", command.EngineId) != null)
                    throw new InvalidDataException("Car or engine already has an active rebuild job.");
            }
            else
            {
                if (jobs.Length != 1 || !CheckoutRowsEqual(command.ExpectedJob, jobs[0])) throw new InvalidDataException("The active rebuild job changed before collection.");
                if (jobs[0].ReadInt64("ready_utc_ticks") > command.AcceptedUtcTicks) throw new InvalidDataException("The engine rebuild is not ready for collection.");
                var targets = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.TargetTable, ("car_id", command.CarId))
                    .OrderBy(row => row.ReadInt64("target_order")).ToArray();
                var expectedTargets = rows.Where(row => row.Key.TableName == TypedEngineRebuildRecords.TargetTable)
                    .Select(row => row.Before).Where(row => row != null).OrderBy(row => row.ReadInt64("target_order")).ToArray();
                if (targets.Length != expectedTargets.Length || targets.Where((row, index) => !CheckoutRowsEqual(row, expectedTargets[index])).Any())
                    throw new InvalidDataException("The ordered rebuild target rows changed before collection.");
            }

            VerifyEngineRebuildCarAndTargets(db, command, rows, schema);
            foreach (var delta in rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.Before);
            var holds = ReadCartHoldRows(db);
            VerifyCheckoutHoldState(db, holds); // False means there is no active hold; malformed rows throw.
            VerifyEngineRebuildCartFacts(db, command, holds);
            if (command.SupplyDeltas.Any(delta => delta.IsHold)) throw new InvalidDataException("Engine rebuild cannot consume or change a cart reservation.");
            VerifyEngineRebuildSupply(db, command, rows);
            VerifyEngineRebuildReceiptWindow(db, command, after: false);
        }

        static void VerifyEngineRebuildCartFacts(SqliteNative db, TypedEngineRebuildWrite command, IReadOnlyList<TypedStateRecord> holds)
        {
            if (command.CartFacts == null) throw new InvalidDataException("Rebuild cart facts are missing.");
            var epoch = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.EpochTable, ("singleton", 1L)).Single();
            var persisted = TypedCartHoldRecords.Restore(holds, checked((int)epoch.ReadInt64("market_generation")),
                checked((int)epoch.ReadInt64("completed_runs")));
            var profile = new PlayerProfile
            {
                inventory = new InventoryState { cart = persisted },
                vehicleStock = new VehicleStockState { completedRuns = checked((int)epoch.ReadInt64("completed_runs")) }
            };
            var actual = TypedEngineRebuildWrite.CartRecord(new EngineRebuildCartFacts(profile));
            if (!CheckoutRowsEqual(command.CartFacts, actual))
                throw new InvalidDataException("Saved cart identity, lines, positions, holds or expiry changed during rebuild review.");
        }

        static void VerifyEngineRebuildCarAndTargets(SqliteNative db, TypedEngineRebuildWrite command, IReadOnlyList<CheckoutRowDelta> rows, int schema)
        {
            if (command.CarBeforeFacts == null || command.CarBeforeFacts.ReadText("car_id") != command.CarId ||
                command.CarBeforeFacts.ReadText("garage_job_id") != "")
                throw new InvalidDataException("Rebuild owner has a conflicting business job or car identity.");
            if (schema == SelectedSchema8Version)
                VerifyEngineRebuildCarCore(db, command, after: false);
            else
                VerifyEngineRebuildPredecessorCar(db, command);

            string engineId = command.EngineId;
            var targetJob = command.IsStart ? command.AfterJob : command.ExpectedJob;
            if (targetJob == null || targetJob.ReadText("engine_id") != engineId) throw new InvalidDataException("Rebuild job engine differs from the mounted engine.");
            var bindings = Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", command.CarId))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", engineId))).ToArray();
            foreach (var binding in bindings) VerifyCheckoutRow(db, binding, binding, true);
            if (!SameBindingSet(bindings, RebuildBindingFacts(command, command.CarBeforeFacts)))
                throw new InvalidDataException("Rebuild mounted slot binding identity or order changed.");
            var plannedTargets = rows.Where(row => row.Key.TableName == "part_hardware" && row.Before != null)
                .Select(row => row.Before).ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
            var targetRows = command.IsStart
                ? rows.Where(row => row.Key.TableName == "engine_rebuild_targets" && row.After != null).Select(row => row.After).OrderBy(row => row.ReadInt64("target_order")).ToArray()
                : Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.TargetTable, ("car_id", command.CarId)).OrderBy(row => row.ReadInt64("target_order")).ToArray();
            if (targetRows.Length == 0) throw new InvalidDataException("Rebuild target list is empty.");
            for (int index = 0; index < targetRows.Length; index++)
            {
                var target = targetRows[index];
                if (target.ReadInt64("target_order") != index || !plannedTargets.TryGetValue(target.ReadText("part_id"), out var hardware) ||
                    hardware.ReadText("definition_id") != target.ReadText("definition_id") || hardware.ReadInt64("location") != (long)PartLocation.Assembly ||
                    hardware.ReadText("slot") == null || hardware.ReadText("owner_id") != command.CarId && hardware.ReadText("owner_id") != engineId)
                    throw new InvalidDataException("Rebuild target order, mounted part identity or definition changed.");
                VerifyCheckoutRow(db, hardware, hardware, true);
                var memberRows = Schema4CheckoutTables.ReadScopedGroup(db, "part_members", ("part_id", target.ReadText("part_id")));
                foreach (var member in memberRows) VerifyCheckoutRow(db, member, member, true);
            }
            if (command.IsStart && !string.IsNullOrEmpty(command.FilterPartId))
            {
                if (!plannedTargets.TryGetValue(command.FilterPartId, out var filter) || filter.ReadText("definition_id") != command.FilterDefinitionId)
                    throw new InvalidDataException("The installed oil filter changed after rebuild review.");
            }
        }

        static void VerifyEngineRebuildCarCore(SqliteNative db, TypedEngineRebuildWrite command, bool after)
        {
            var expected = after ? command.CarAfterFacts : command.CarBeforeFacts;
            var fuel = after ? command.AfterFuel : command.BeforeFuel;
            string model = expected.ReadText("vehicle_id");
            var core = ReadScopedGarageCore(db, TypedGarageRecords.CarTable, command.CarId, "car");
            if (core.ReadText("definition_id") != model || expected.ReadText("car_id") != command.CarId ||
                expected.ReadText("engine_id") != command.EngineId ||
                (core.Fields().Single(field => field.Name == "garage_job_id").TextValue ?? "") != expected.ReadText("garage_job_id"))
                throw new InvalidDataException("Rebuild car identity or business availability changed.");
            if (fuel == null || fuel.Fields().Any(field => core.ReadInt64(field.Name) != field.Int64Value))
                throw new InvalidDataException("Rebuild car fuel changed after review.");

            VerifyScopedMountedEngineModel(db, command.EngineId, model);
            var placement = VerifyEngineRebuildMount(db, command);
            if (command.EngineFacts.ReadText("vehicle_definition_id") != model ||
                (placement.Fields().Single(field => field.Name == "storage_id").TextValue ?? "") != command.EngineFacts.ReadText("storage_id"))
                throw new InvalidDataException("Rebuild engine model or storage placement changed.");
        }

        static void VerifyEngineRebuildPredecessorCar(SqliteNative db, TypedEngineRebuildWrite command)
        {
            string coldKey = "id:" + command.CarId;
            var coldCar = db.Query("SELECT record_key,ordinal,payload FROM state_records WHERE collection='$/cars' AND record_key=? LIMIT 2", coldKey);
            if (coldCar.Count != 1 || coldCar[0][0] != coldKey || string.IsNullOrEmpty(coldCar[0][1]) || string.IsNullOrEmpty(coldCar[0][2]))
                throw new InvalidDataException("Rebuild car cold owner payload is missing or ambiguous.");
            var legacy = new StateRows.Row { path = "$/cars", key = coldCar[0][0],
                order = int.Parse(coldCar[0][1], CultureInfo.InvariantCulture), json = coldCar[0][2] };
            string coldHash = Hex(LegacyHash(legacy));
            if (db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family='legacy' AND record_key=?", legacy.Id) != coldHash)
                throw new InvalidDataException("Rebuild car cold owner payload failed its legacy row hash.");
            var coldFields = db.Query("SELECT json_extract(?, '$.instanceId'),json_extract(?, '$.garageJobId')", legacy.json, legacy.json);
            if (coldFields.Count != 1 || coldFields[0][0] != command.CarId || !string.IsNullOrEmpty(coldFields[0][1]))
                throw new InvalidDataException("Rebuild car cold owner payload is missing or has an active business job.");
            if (string.IsNullOrEmpty(command.EngineId) || db.Scalar("SELECT kind FROM owners WHERE id=?", command.CarId) != "car" ||
                db.Scalar("SELECT kind FROM owners WHERE id=?", command.EngineId) != "engine")
                throw new InvalidDataException("Rebuild car or engine owner is missing.");
            VerifyEngineRebuildMount(db, command);
        }

        static TypedStateRecord VerifyEngineRebuildMount(SqliteNative db, TypedEngineRebuildWrite command)
        {
            var link = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.CarLinkTable, command.CarId);
            var placement = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.EnginePlacementTable, command.EngineId);
            if (link == null || link.ReadText("engine_assembly_id") != command.EngineId ||
                placement == null || placement.ReadText("parent_vehicle_id") != command.CarId)
                throw new InvalidDataException("Rebuild engine mount is not reciprocal with the inspected car.");
            VerifyCheckoutRow(db, link, link, true);
            VerifyCheckoutRow(db, placement, placement, true);
            return placement;
        }

        static void VerifyEngineRebuildSupply(SqliteNative db, TypedEngineRebuildWrite command, IReadOnlyList<CheckoutRowDelta> rows)
        {
            if (!command.IsStart)
            {
                if (rows.Any(row => row.Key.TableName == "new_part_stock" || row.Key.TableName == TypedCartHoldRecords.SupplyTable))
                    throw new InvalidDataException("Collection cannot change stock or reservations.");
                return;
            }
            var epochRows = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.EpochTable, ("singleton", 1L));
            if (epochRows.Length != 1) throw new InvalidDataException("Rebuild supply market epoch is missing.");
            var epoch = epochRows[0]; VerifyCheckoutRow(db, epoch, epoch, true);
            long generation = epoch.ReadInt64("market_generation");
            var holds = ReadCartHoldRows(db);
            bool activeHold = VerifyCheckoutHoldState(db, holds);
            var held = activeHold ? TypedCartHoldRecords.Restore(holds, checked((int)generation), checked((int)epoch.ReadInt64("completed_runs"))) : null;
            var supplyRows = rows.Where(row => row.Key.TableName == "new_part_stock").ToDictionary(row => row.Key.RecordKey, row => row);
            var requiredDebits = new Dictionary<long, int>();
            var shelfOverlay = new Dictionary<long, int>();
            var stocksByPosition = new Dictionary<long, TypedStateRecord>();
            int totalFee = 0;
            foreach (var requirement in command.SupplyRequirements.OrderBy(value => value.Order))
            {
                if (string.IsNullOrWhiteSpace(requirement.DefinitionId) || requirement.Units < 1 || requirement.Quantity < 1 ||
                    requirement.BasePrice < 0 || requirement.LocalUnits < 0 || requirement.ExpressUnits < 0)
                    throw new InvalidDataException("Rebuild supply requirement is invalid.");
                var witness = requirement.Stock;
                if (witness.Generation != generation || witness.Position < -1 || witness.DefinitionId != requirement.DefinitionId)
                    throw new InvalidDataException("Rebuild shelf witness belongs to another market generation.");
                int resolvedPosition = ResolveRebuildShelfPosition(db, generation, requirement.DefinitionId, witness.SourceCandidateDefinitionIds);
                if (resolvedPosition != witness.Position) throw new InvalidDataException("Rebuild source shelf selection differs from the ordered product alias proof.");
                TypedStateRecord selectedStock = null;
                if (witness.Position == -1)
                {
                    if (witness.Units != 0 || witness.InitialUnits != 0 || witness.DeliveryPercent != 10 || witness.Discovered || witness.Aliases.Length != 0 ||
                        resolvedPosition != -1)
                        throw new InvalidDataException("Rebuild express-only source absence witness changed.");
                }
                else
                {
                    var stockRowsAtPosition = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.StockTable,
                        ("market_generation", generation), ("stock_order", (long)witness.Position));
                    if (stockRowsAtPosition.Length != 1) throw new InvalidDataException("Rebuild shelf witness is missing.");
                    selectedStock = stockRowsAtPosition[0]; VerifyCheckoutRow(db, selectedStock, selectedStock, true);
                    stocksByPosition[witness.Position] = selectedStock;
                    var aliasRows = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.AliasTable,
                        ("market_generation", generation), ("stock_order", (long)witness.Position));
                    foreach (var alias in aliasRows) VerifyCheckoutRow(db, alias, alias, true);
                    var storedAliases = aliasRows.OrderBy(row => row.ReadInt64("alias_order")).Select(row => row.ReadText("definition_id")).ToArray();
                    if (!storedAliases.SequenceEqual(witness.Aliases, StringComparer.Ordinal) ||
                        selectedStock.ReadInt64("units") != witness.Units || selectedStock.ReadInt64("initial_units") != witness.InitialUnits ||
                        selectedStock.ReadInt64("delivery_percent") != witness.DeliveryPercent ||
                        selectedStock.ReadInt64("discovered") != (witness.Discovered ? 1 : 0))
                        throw new InvalidDataException("Rebuild source shelf or ordered aliases changed.");
                }
                long sourceOrder = witness.Position;
                int reserved = 0;
                if (held != null)
                    reserved = held.supply.Where(item => item != null && item.generation == generation &&
                        (witness.Position == -1 ? item.definitionId == requirement.DefinitionId : witness.Aliases.Contains(item.definitionId))).Sum(item => item.units);
                shelfOverlay.TryGetValue(sourceOrder, out int priorDebit);
                int units = selectedStock == null ? 0 : checked((int)selectedStock.ReadInt64("units"));
                int available = Math.Max(0, units - reserved - priorDebit);
                int delivery = selectedStock == null ? 10 : checked((int)selectedStock.ReadInt64("delivery_percent"));
                var quote = PartsMarket.Calculate(available, delivery, requirement.Units, requirement.BasePrice, requirement.Quantity);
                if (quote.cost != requirement.Cost || quote.fee != requirement.Fee || quote.localUnits != requirement.LocalUnits ||
                    quote.expressUnits != requirement.ExpressUnits)
                    throw new InvalidDataException("Rebuild stock, alias reservations or express quote changed.");
                totalFee = checked(totalFee + requirement.Fee);
                if (requirement.LocalUnits > 0)
                {
                    if (sourceOrder < 0) throw new InvalidDataException("Express-only rebuild quote consumes unavailable local stock.");
                    requiredDebits.TryGetValue(sourceOrder, out int prior);
                    requiredDebits[sourceOrder] = checked(prior + requirement.LocalUnits);
                    shelfOverlay[sourceOrder] = checked(priorDebit + requirement.LocalUnits);
                }
            }
            if (command.SupplyRequirements.Length == 0 || totalFee < 0) throw new InvalidDataException("Rebuild supply requirements are missing.");

            var plannedStock = CoalesceEngineRebuildSupplyDeltas(command.SupplyDeltas.Where(delta => !delta.IsHold).ToArray());
            if (plannedStock.Length != requiredDebits.Count) throw new InvalidDataException("Rebuild stock witnesses do not cover the accepted local supply.");
            foreach (var debit in requiredDebits)
            {
                var planned = plannedStock.SingleOrDefault(delta => delta.Positions.Length == 1 && delta.Positions[0] == debit.Key);
                stocksByPosition.TryGetValue(debit.Key, out var stock);
                if (planned == null || stock == null || planned.Before != stock.ReadInt64("units") || planned.After != planned.Before - debit.Value)
                    throw new InvalidDataException("Rebuild stock debit differs from the authenticated shelf.");
                var after = new TypedStateRecord(stock.TableName, stock.RecordKey, stock.Fields().Select(field =>
                    field.Name == "units" ? TypedStateField.Int64("units", planned.After) : field));
                if (!supplyRows.TryGetValue(stock.RecordKey, out var row) || !CheckoutRowsEqual(row.Before, stock) || !CheckoutRowsEqual(row.After, after))
                    throw new InvalidDataException("Rebuild stock row projection differs from the reviewed debit.");
            }
            if (supplyRows.Count != requiredDebits.Count) throw new InvalidDataException("Rebuild stock write contains an unrelated shelf.");
            if (rows.Any(row => row.Key.TableName == TypedCartHoldRecords.SupplyTable))
                throw new InvalidDataException("Engine rebuild cannot mutate active reservations.");
        }

        static int ResolveRebuildShelfPosition(SqliteNative db, long generation, string requestedDefinitionId, string[] candidates)
        {
            if (candidates == null || candidates.Length == 0 || candidates.Any(string.IsNullOrWhiteSpace) ||
                candidates.Distinct(StringComparer.Ordinal).Count() != candidates.Length || !candidates.Contains(requestedDefinitionId, StringComparer.Ordinal))
                throw new InvalidDataException("Rebuild source candidate aliases are missing, duplicated or omit the requested definition.");
            var direct = db.Query("SELECT stock_order FROM new_part_aliases WHERE market_generation=? AND definition_id=? ORDER BY stock_order",
                generation, requestedDefinitionId);
            if (direct.Count > 0)
            {
                if (candidates.Length != 1 || candidates[0] != requestedDefinitionId)
                    throw new InvalidDataException("Direct rebuild alias did not retain precedence over product fallback.");
                return checked((int)ParseSqlLong(direct[direct.Count - 1][0]));
            }
            int? first = null;
            foreach (string candidate in candidates)
            {
                var matches = db.Query("SELECT stock_order FROM new_part_aliases WHERE market_generation=? AND definition_id=? ORDER BY stock_order",
                    generation, candidate);
                if (matches.Count == 0) continue;
                int position = checked((int)ParseSqlLong(matches[0][0]));
                if (!first.HasValue || position < first.Value) first = position;
            }
            return first ?? -1;
        }

        static TypedEngineRebuildSupplyDelta[] CoalesceEngineRebuildSupplyDeltas(TypedEngineRebuildSupplyDelta[] values)
        {
            var result = new List<TypedEngineRebuildSupplyDelta>();
            foreach (var group in values.GroupBy(value => string.Join(",", value.Positions)))
            {
                var sequence = group.ToArray();
                if (sequence.Length == 0 || sequence.Any(value => value.IsHold != sequence[0].IsHold || value.IdentityGroup != sequence[0].IdentityGroup ||
                    !value.Positions.SequenceEqual(sequence[0].Positions)) || sequence.Where((value, index) => index > 0 && sequence[index - 1].After != value.Before).Any())
                    throw new InvalidDataException("Rebuild supply delta sequence is inconsistent.");
                result.Add(new TypedEngineRebuildSupplyDelta(sequence[0].IdentityGroup, sequence[0].Before,
                    sequence[sequence.Length - 1].After, sequence[0].IsHold, sequence[0].Positions));
            }
            return result.ToArray();
        }

        static void VerifyEngineRebuildResult(SqliteNative db, TypedEngineRebuildWrite command, IReadOnlyList<CheckoutRowDelta> rows)
        {
            foreach (var delta in rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.After);
            if (command.IsStart)
            {
                var job = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", command.CarId));
                if (job.Length != 1 || !CheckoutRowsEqual(job[0], command.AfterJob)) throw new InvalidDataException("Started rebuild job did not persist exactly.");
            }
            else if (Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", command.CarId)).Length != 0)
                throw new InvalidDataException("Collected rebuild job remains active.");
        }

        static bool IsEngineRebuildBeforeState(SqliteNative db, TypedEngineRebuildWrite command, SqliteStateOwnerReceipt current,
            string digest, string expectedDigest, int schema)
        {
            if (!SameEngineRebuildOwner(current, command.ExpectedOwner)) return false;
            try
            {
                VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId);
                var rows = WithDurableEngineRebuildOrders(db, command);
                VerifyEngineRebuildInputs(db, command, rows, schema);
                var economy = ReadCheckoutEconomy(db);
                VerifyCheckoutRow(db, command.ExpectedEconomy, economy, true);
                VerifyEngineRebuildReceiptWindow(db, command, after: false);
                if (digest != Hex(ReadCheckoutAggregate(db))) return false;
                return expectedDigest == null || expectedDigest == digest ||
                    schema == SelectedSchema8Version && VerifyEngineRebuildHandoffDigest(command, current, expectedDigest, hasReceipt: false);
            }
            catch (InvalidDataException) { return false; }
        }

        static bool HasExactEngineRebuildReceipt(SqliteNative db, TypedEngineRebuildWrite command, int schema, out bool predecessor)
        {
            predecessor = false;
            var identity = new StateCommandIdentity(command.ExpectedBinding.SaveSlot, command.ExpectedBinding.ResetGeneration, command.OperationId);
            var rows = db.QueryValues("SELECT " + TypedCheckoutReceiptRecords.Columns(TypedCheckoutReceiptRecords.OperationTable) +
                " FROM operation_receipts WHERE save_slot=? AND reset_generation=? AND operation_id=? LIMIT 2", 0,
                identity.SaveSlot, identity.ResetGeneration, identity.OperationId);
            if (rows.Count == 0) { VerifyCheckoutRow(db, command.OperationReceipt, null, true, null); return false; }
            if (rows.Count != 1) throw new InvalidDataException("Engine rebuild operation identity is ambiguous.");
            var actual = TypedCheckoutReceiptRecords.Materialize(TypedCheckoutReceiptRecords.OperationTable, identity, rows[0]);
            // Migration retains paid receipts verbatim. New schema-8 receipts
            // must match version 2, including the accepted fuel witness.
            predecessor = schema == SelectedSchema8Version && actual.ReadInt64("intent_version") == 1;
            var expected = schema == SelectedSchema8Version && !predecessor
                ? command.Schema8OperationReceipt : command.OperationReceipt;
            VerifyCheckoutRow(db, expected, actual, true);
            return true;
        }

        static TypedInventoryMoveOutcome ConfirmEngineRebuildReceipt(SqliteNative db, TypedEngineRebuildWrite command,
            SqliteStateOwnerReceipt current, TypedInventoryMoveOutcome prior, int schema, bool predecessor)
        {
            var next = command.NextOwner;
            if (current.Generation != next.Generation || current.CommitId < next.CommitId || current.LedgerRevision < next.LedgerRevision ||
                current.ContentRevision != next.ContentRevision || current.PhysicsIdentity != next.PhysicsIdentity)
                throw new InvalidDataException("Engine rebuild receipt is outside the selected owner versions.");
            bool advanced = current.CommitId > next.CommitId;
            string digest = Hex(ReadCheckoutAggregate(db));
            if (!advanced)
            {
                if (schema == SelectedSchema8Version)
                    VerifyEngineRebuildCarCore(db, command, after: true);
                var economy = ReadCheckoutEconomy(db);
                VerifyCheckoutRow(db, command.NextEconomy, economy, true);
                if (!CheckoutRowsEqual(command.NextEconomy, economy)) throw new InvalidDataException("Rebuild result economy differs from its saved receipt.");
                VerifyEngineRebuildCommittedScope(db, command);
                if (command.IsStart) VerifyEngineRebuildPaidReceipt(db, command, requireLatest: true);
                VerifyEngineRebuildReceiptWindow(db, command, after: true);
                if (prior?.AfterDigest != null && prior.AfterDigest != digest &&
                    (!predecessor || !VerifyEngineRebuildHandoffDigest(command, current, prior.AfterDigest, hasReceipt: true)))
                    throw new InvalidDataException("Engine rebuild receipt digest changed.");
            }
            else if (prior?.AfterDigest == null || prior.AfterDigest == prior.BeforeDigest)
                throw new InvalidDataException("Advanced rebuild recovery lacks a retained committed digest.");
            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, command.ExpectedOwner, next, null,
                prior?.BeforeDigest, advanced ? prior?.AfterDigest : digest, requiresRecovery: advanced);
        }

        static bool VerifyEngineRebuildHandoffDigest(TypedEngineRebuildWrite command, SqliteStateOwnerReceipt current,
            string expectedDigest, bool hasReceipt)
        {
            string primary = command.ExpectedBinding.CanonicalPath;
            string archive = primary + SelectedSchema7RollbackSuffix;
            var expectedOwner = hasReceipt ? command.NextOwner : command.ExpectedOwner;
            if (!SameEngineRebuildOwner(current, expectedOwner) || current.Generation < ResetFloor(primary) ||
                !IsDatabase(archive) || !IsSelfContainedBackup(archive))
                return false;
            // A handoff changes the integrity digest without advancing the
            // owner. Only the exact authenticated predecessor can account for it.
            using var db = new SqliteNative(archive, true, create: false);
            db.Exec("BEGIN DEFERRED");
            if (!SameEngineRebuildOwner(ReadEngineOwner(db), current) || Hex(ReadCheckoutAggregate(db)) != expectedDigest)
                return false;
            ValidateSelectedLogicalContract(db);
            VerifySelectedPrimaryRows(db, SelectedSchema7Version);
            return HasExactEngineRebuildReceipt(db, command, SelectedSchema7Version, out _) == hasReceipt &&
                current.Generation >= ResetFloor(primary);
        }

        static void VerifyEngineRebuildCommittedScope(SqliteNative db, TypedEngineRebuildWrite command)
        {
            foreach (var delta in command.Rows)
            {
                var actual = Schema4CheckoutTables.ReadScopedRow(db, delta.Key);
                if (delta.Key.TableName == TypedPartRecord.HardwareTable && delta.After != null)
                    VerifyEngineRebuildPhysicalBaseline(db, delta.After, actual, "owned_order");
                else VerifyCheckoutRow(db, delta.Key, actual, Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.After);
            }
            var appendedParts = command.Rows.Where(row => row.Key.TableName == TypedPartRecord.HardwareTable && row.Before == null && row.After != null)
                .OrderBy(row => row.After.ReadInt64("owned_order")).ToArray();
            if (appendedParts.Length > 0)
            {
                var maxOrder = db.Scalar("SELECT MAX(owned_order) FROM part_hardware");
                if (maxOrder == null) throw new InvalidDataException("Committed rebuild owned-part order is missing.");
                long first = checked(ParseSqlLong(maxOrder) - appendedParts.Length + 1);
                for (int i = 0; i < appendedParts.Length; i++)
                {
                    var actual = Schema4CheckoutTables.ReadScopedRow(db, appendedParts[i].Key);
                    if (actual == null || actual.ReadInt64("owned_order") != checked(first + i) ||
                        appendedParts[i].After.ReadInt64("owned_order") != i)
                        throw new InvalidDataException("Committed rebuild roots were not appended with zero-based new ordinals.");
                }
            }
            if (command.IsStart)
            {
                var job = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", command.CarId));
                if (job.Length != 1 || !CheckoutRowsEqual(job[0], command.AfterJob)) throw new InvalidDataException("Committed rebuild job differs from its paid receipt.");
                var targets = Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.TargetTable, ("car_id", command.CarId))
                    .OrderBy(row => row.ReadInt64("target_order")).ToArray();
                var expected = command.Rows.Where(row => row.Key.TableName == TypedEngineRebuildRecords.TargetTable && row.After != null)
                    .Select(row => row.After).OrderBy(row => row.ReadInt64("target_order")).ToArray();
                if (targets.Length != expected.Length || targets.Where((row, index) => !CheckoutRowsEqual(row, expected[index])).Any())
                    throw new InvalidDataException("Committed rebuild target rows differ from their ordered receipt.");
            }
            else if (Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.JobTable, ("car_id", command.CarId)).Length != 0 ||
                Schema4CheckoutTables.ReadScopedGroup(db, TypedEngineRebuildRecords.TargetTable, ("car_id", command.CarId)).Length != 0)
                throw new InvalidDataException("Collected rebuild rows remain in the committed scope.");

            var expectedBindings = RebuildBindingFacts(command, command.CarAfterFacts);
            var actualBindings = Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", command.CarId))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, TypedOwnerPlacementRecords.BindingTable, ("owner_id", command.EngineId))).ToArray();
            foreach (var row in actualBindings) VerifyCheckoutRow(db, row, row, true);
            if (!SameBindingSet(actualBindings, expectedBindings))
                throw new InvalidDataException("Committed rebuild owner bindings differ from the exact car and engine witnesses.");
            var installed = Schema4CheckoutTables.ReadScopedGroup(db, "installed_slots", ("owner_id", command.CarId))
                .Concat(Schema4CheckoutTables.ReadScopedGroup(db, "installed_slots", ("owner_id", command.EngineId))).ToArray();
            var expectedInstalled = expectedBindings.Select(InstalledSlotFromBinding).ToArray();
            if (!SameInstalledProjection(installed, expectedInstalled))
                throw new InvalidDataException("Committed rebuild installed-slot projection differs from its owner bindings.");

            if (command.IsStart)
            {
                var plannedStock = CoalesceEngineRebuildSupplyDeltas(command.SupplyDeltas.Where(value => !value.IsHold).ToArray());
                foreach (var debit in plannedStock)
                {
                    if (debit.Positions.Length != 1) throw new InvalidDataException("Committed rebuild stock shelf key is ambiguous.");
                    var rows = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.StockTable,
                        ("market_generation", (long)command.SupplyRequirements[0].Stock.Generation), ("stock_order", (long)debit.Positions[0]));
                    if (rows.Length != 1 || rows[0].ReadInt64("units") != debit.After) throw new InvalidDataException("Committed rebuild stock debit differs from its receipt.");
                    VerifyCheckoutRow(db, rows[0], rows[0], true);
                }
            }

        }

        static void VerifyEngineRebuildReceiptWindow(SqliteNative db, TypedEngineRebuildWrite command, bool after)
        {
            var rows = db.Query("SELECT id,receipt_order,revision FROM economy_receipts ORDER BY receipt_order LIMIT 257");
            int expectedCount = after && command.IsStart ? Math.Min(256, command.ReceiptCountBefore + 1) : command.ReceiptCountBefore;
            if (rows.Count != expectedCount) throw new InvalidDataException("Rebuild economy receipt retention window changed.");
            string expectedFirst = command.ReceiptCountBefore == 0 ? (after && command.IsStart ? command.PaidReceipt.Id : null) :
                after && command.IsStart && command.ReceiptCountBefore == 256 ? command.NextOldestReceiptIdBefore : command.OldestReceiptIdBefore;
            if (rows.Count > 0 && rows[0][0] != expectedFirst) throw new InvalidDataException("Rebuild economy receipt eviction order changed.");
            if (command.ReceiptCountBefore > 0)
            {
                int priorTail = rows.Count - (after && command.IsStart ? 2 : 1);
                if (priorTail < 0 || rows[priorTail][0] == null || ParseSqlLong(rows[priorTail][2]) != command.LatestReceiptRevisionBefore)
                    throw new InvalidDataException("Rebuild latest economy receipt changed.");
            }
            if (after && command.IsStart && (rows.Count == 0 || rows[rows.Count - 1][0] != command.PaidReceipt.Id ||
                rows[rows.Count - 1][2] != command.PaidReceipt.Revision.ToString(CultureInfo.InvariantCulture)))
                throw new InvalidDataException("Paid rebuild receipt is not the last retained economy receipt.");
        }

        static void VerifyEngineRebuildPaidReceipt(SqliteNative db, TypedEngineRebuildWrite command, bool requireLatest)
        {
            if (command.PaidReceipt == null) throw new InvalidDataException("Paid rebuild receipt is missing.");
            var rows = db.Query("SELECT id,receipt_order,operation,target,revision,utc_ticks,cash_before,cash_after,fuel_added_bits,oil_added_bits,coolant_added_bits FROM economy_receipts WHERE id=?", command.PaidReceipt.Id);
            if (rows.Count != 1) throw new InvalidDataException("Paid rebuild receipt is missing or ambiguous.");
            var actual = CreateTypedRecord(SqliteEconomyReceipt.Table, rows[0]);
            var order = actual.ReadInt64("receipt_order");
            var expected = command.PaidReceipt.WithOrder(order);
            VerifyCheckoutRow(db, expected.AsStateRecord(), actual, true);
            var items = db.Query("SELECT receipt_id,item_kind,item_order,item_id FROM economy_receipt_items WHERE receipt_id=? ORDER BY item_kind,item_order", expected.Id)
                .Select(row => CreateTypedRecord("economy_receipt_items", row)).ToArray();
            foreach (var item in items) VerifyCheckoutRow(db, item, item, true);
            if (items.Length != expected.ItemStateRecords().Length || expected.ItemStateRecords().Where((row, index) => !CheckoutRowsEqual(row, items[index])).Any())
                throw new InvalidDataException("Paid rebuild receipt items changed.");
            if (requireLatest)
            {
                var max = db.Scalar("SELECT MAX(receipt_order) FROM economy_receipts");
                if (max == null || ParseSqlLong(max) != order) throw new InvalidDataException("Paid rebuild receipt order is not the current tail.");
            }
        }

        static SqliteEconomyReceipt EngineRebuildPaidReceipt(SqliteNative db, TypedEngineRebuildWrite command)
        {
            var existing = db.Query("SELECT MAX(receipt_order) FROM economy_receipts");
            long order = existing.Count == 0 || existing[0][0] == null ? 0 : checked(ParseSqlLong(existing[0][0]) + 1);
            if (command.PaidReceipt == null || command.PaidReceipt.Revision != command.NextOwner.LedgerRevision ||
                command.PaidReceipt.UtcTicks != command.AcceptedUtcTicks || command.PaidReceipt.CashBefore != command.CashBefore ||
                command.PaidReceipt.CashAfter != command.CashAfter)
                throw new InvalidDataException("Paid rebuild receipt does not match the accepted transaction.");
            return command.PaidReceipt.WithOrder(order);
        }

        static long ParseSqlLong(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        static SqliteStateOwnerReceipt ReadEngineOwner(SqliteNative db)
            => new SqliteStateOwnerReceipt(VerifyMigrationClock(db, "commit_id", true), VerifyMigrationClock(db, "reset_generation", true),
                VerifyMigrationClock(db, "ledger_revision", true), VerifyMigrationClock(db, "content_revision", true), Meta(db, "physics_identity"));
        static bool SameEngineRebuildOwner(SqliteStateOwnerReceipt a, SqliteStateOwnerReceipt b)
            => a != null && b != null && a.CommitId == b.CommitId && a.Generation == b.Generation && a.LedgerRevision == b.LedgerRevision &&
                a.ContentRevision == b.ContentRevision && string.Equals(a.PhysicsIdentity, b.PhysicsIdentity, StringComparison.Ordinal);
        static string EngineRebuildStage(TypedEngineRebuildWrite command, string stage)
            => "engine-rebuild:" + (command.IsStart ? "start" : "collect") + ":" + stage;
        static TypedInventoryMoveOutcome EngineRebuildFailure(TypedInventoryMoveStatus status, SqliteStateOwnerReceipt owner, string error)
            => new TypedInventoryMoveOutcome(status, owner, null, error);
    }
}
