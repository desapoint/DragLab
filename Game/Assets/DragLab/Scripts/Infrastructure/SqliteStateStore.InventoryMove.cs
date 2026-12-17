using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static TypedInventoryMoveOutcome CommitInventoryMove(TypedInventoryMoveWrite command)
        {
            if (command == null) return MoveFailure(TypedInventoryMoveStatus.Stale, null, "Inventory move command is missing.");
            if (command.ExpectedBinding.ResetGeneration != command.ExpectedOwner.Generation)
                return MoveFailure(TypedInventoryMoveStatus.Stale, command.ExpectedOwner, "Selected inventory move save changed.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return MoveFailure(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, "Selected inventory move database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, create: false);
                    db.Exec("BEGIN IMMEDIATE");
                    string beforeDigest = null;
                    string afterDigest = null;
                    SqliteStateOwnerReceipt nextOwner = null;
                    bool verifiedOwner = false;
                    bool verifiedBefore = false;
                    bool committed = false;
                    bool rolledBack = false;
                    try
                    {
                        FailureInjection?.Invoke("inventory-move:after-begin");
                        int schema = VerifyCheckoutSchema(db, path);
                        var observed = ReadScopedWriteOwner(db);
                        long generation = observed.Generation;
                        ResolveResetIntent(path, generation, observed.CommitId);
                        if (generation == command.ExpectedBinding.ResetGeneration && generation >= ResetFloor(path) &&
                            HasExactInventoryMoveReceipt(db, command, schema, out bool predecessor))
                        {
                            var replay = ConfirmInventoryMoveReceipt(db, command, observed, null, schema, predecessor);
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, observed.CommitId);
                            ScheduleBackup(path, schema);
                            return replay;
                        }
                        if (!SameScopedWriteOwner(observed, command.ExpectedOwner) || generation != command.ExpectedBinding.ResetGeneration ||
                            generation < ResetFloor(path))
                        {
                            db.Exec("ROLLBACK");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, command.ExpectedOwner,
                                observed, "Selected inventory move owner changed.");
                        }
                        verifiedOwner = true;
                        VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId, allowNoCar: true);
                        if (schema == SelectedSchema8Version) VerifyInventoryMoveGarage(db, command, requireReview: true);
                        var rows = WithDurableInventoryMoveOrders(db, command);
                        VerifyInventoryMoveInputs(db, command, rows);

                        var economy = ReadCheckoutEconomy(db);
                        var savedEconomy = VerifyInventoryMoveEconomy(db, command, economy, schema, observed.LedgerRevision);

                        byte[] aggregate = ReadCheckoutAggregate(db);
                        beforeDigest = Hex(aggregate);
                        if (InventoryMoveHoldConflict(db, command) is string conflict)
                        {
                            db.Exec("ROLLBACK");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack,
                                command.ExpectedOwner, command.ExpectedOwner, conflict, beforeDigest, beforeDigest);
                        }
                        verifiedBefore = true;

                        Schema4CheckoutTables.ApplyScopedRows(db, rows);
                        ApplyCheckoutIntegrity(db, rows, aggregate);
                        VerifyInventoryMoveResult(db, command, rows);

                        nextOwner = command.NextOwner;
                        long nextCommit = nextOwner.CommitId;
                        long nextLedger = nextOwner.LedgerRevision;
                        var nextEconomy = new SqliteEconomyState(savedEconomy.Cash, nextLedger,
                            savedEconomy.LastEconomyUtcTicks).AsStateRecord();
                        UpsertTypedRecord(db, nextEconomy);
                        ReplaceCheckoutIntegrity(db, economy, nextEconomy, aggregate);
                        var operationReceipt = schema == SelectedSchema8Version ? command.Schema8OperationReceipt : command.OperationReceipt;
                        InsertTypedRecords(db, new[] { operationReceipt });
                        ReplaceCheckoutIntegrity(db, null, operationReceipt, aggregate);
                        afterDigest = Hex(aggregate);
                        SetMeta(db, "records_digest", afterDigest);
                        SetMeta(db, "commit_id", nextCommit.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", nextLedger.ToString(CultureInfo.InvariantCulture));
                        FailureInjection?.Invoke("inventory-move:before-commit");
                        VerifyScopedWriteResetFence(path, generation);
                        db.Exec("COMMIT");
                        committed = true;
                        InvalidateRowsAfterTypedCommit(path, nextCommit);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("inventory-move:after-commit");
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed,
                            command.ExpectedOwner, nextOwner, null, beforeDigest, afterDigest);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            try { db.Exec("ROLLBACK"); rolledBack = true; }
                            catch { return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                                command.ExpectedOwner, nextOwner, error.Message, beforeDigest, afterDigest); }
                        }
                        if (committed || nextOwner != null && !rolledBack)
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                                command.ExpectedOwner, nextOwner, error.Message, beforeDigest, afterDigest);
                        if (!verifiedOwner)
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                                command.ExpectedOwner, null, error.Message, beforeDigest, afterDigest);
                        if (!rolledBack)
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                                command.ExpectedOwner, nextOwner, error.Message, beforeDigest, afterDigest);
                        if (!verifiedBefore)
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale,
                                command.ExpectedOwner, command.ExpectedOwner, error.Message, beforeDigest, beforeDigest);
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack,
                            command.ExpectedOwner, command.ExpectedOwner, error.Message, beforeDigest, beforeDigest);
                    }
                }
            }
            catch (Exception error)
            {
                return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                    command.ExpectedOwner, null, error.Message);
            }
        }

        internal static TypedInventoryMoveOutcome ReconcileInventoryMove(TypedInventoryMoveWrite command,
            TypedInventoryMoveOutcome prior)
        {
            if (command == null || prior?.Status != TypedInventoryMoveStatus.Unknown ||
                !SameScopedWriteOwner(command.ExpectedOwner, prior.ExpectedOwner))
                return MoveFailure(TypedInventoryMoveStatus.Unknown, command?.ExpectedOwner,
                    "Inventory move reconciliation proof is incomplete.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                            command.ExpectedOwner, prior.NextOwner, "Selected inventory move database is unavailable.",
                            prior.BeforeDigest, prior.AfterDigest);
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, true, create: false);
                    db.Exec("BEGIN DEFERRED");
                    try
                    {
                        FailureInjection?.Invoke("inventory-move:reconcile");
                        int schema = VerifyCheckoutSchema(db, path);
                        var current = ReadScopedWriteOwner(db);
                        long generation = current.Generation;
                        string digest = Meta(db, "records_digest");
                        if (generation != command.ExpectedBinding.ResetGeneration || generation < ResetFloor(path))
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale,
                                command.ExpectedOwner, current, "Save generation changed during inventory move.",
                                prior.BeforeDigest, prior.AfterDigest);
                        if (HasExactInventoryMoveReceipt(db, command, schema, out bool predecessor))
                        {
                            var recovered = ConfirmInventoryMoveReceipt(db, command, current, prior, schema, predecessor);
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, current.CommitId);
                            ScheduleBackup(path, schema);
                            return recovered;
                        }
                        if (IsInventoryMoveBeforeState(db, command, current, digest, prior.BeforeDigest, schema))
                        {
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack,
                                command.ExpectedOwner, current, prior.Error, digest, digest);
                        }
                        db.Exec("COMMIT");
                        bool sameOwner = SameScopedWriteOwner(current, command.ExpectedOwner);
                        bool unchangedDigest = sameOwner && prior.BeforeDigest != null && digest == prior.BeforeDigest;
                        return new TypedInventoryMoveOutcome(sameOwner ? (unchangedDigest ? TypedInventoryMoveStatus.Stale : TypedInventoryMoveStatus.Unknown) : TypedInventoryMoveStatus.Stale,
                            command.ExpectedOwner, current, sameOwner ? (unchangedDigest ? "Inventory move baseline rows changed." : "Inventory move state could not be proven.") : "Selected owner advanced without the exact inventory move proof.",
                            prior.BeforeDigest, prior.AfterDigest);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error)
            {
                return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown,
                    command.ExpectedOwner, prior.NextOwner, error.Message, prior.BeforeDigest, prior.AfterDigest);
            }
        }

        internal static bool VerifyRecoveredInventoryMove(TypedInventoryMoveWrite command,
            TypedInventoryMoveOutcome outcome, SqliteStateOwnerReceipt recovered)
        {
            if (command == null || outcome?.Status != TypedInventoryMoveStatus.Committed ||
                !SameScopedWriteOwner(outcome.ExpectedOwner, command.ExpectedOwner) ||
                !SameScopedWriteOwner(outcome.NextOwner, command.NextOwner) || recovered == null)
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
                        int schema = VerifyCheckoutSchema(db, path);
                        VerifyScopedWriteResetFence(path, recovered.Generation);
                        if (!SameScopedWriteOwner(ReadScopedWriteOwner(db), recovered) ||
                            !HasExactInventoryMoveReceipt(db, command, schema, out bool predecessor)) return false;
                        var verified = ConfirmInventoryMoveReceipt(db, command, recovered, outcome, schema, predecessor);
                        VerifyScopedWriteResetFence(path, recovered.Generation);
                        db.Exec("COMMIT");
                        return verified.Status == TypedInventoryMoveStatus.Committed;
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch { return false; }
        }

        static SqliteStateOwnerReceipt ReadScopedWriteOwner(SqliteNative db)
            => new SqliteStateOwnerReceipt(VerifyMigrationClock(db, "commit_id", true),
                VerifyMigrationClock(db, "reset_generation", true), VerifyMigrationClock(db, "ledger_revision", true),
                VerifyMigrationClock(db, "content_revision", true), Meta(db, "physics_identity"));

        static void VerifyScopedWriteResetFence(string path, long generation)
        {
            if (generation < ResetFloor(path))
                throw new InvalidDataException("Scoped command was fenced by a newer reset.");
        }

        static void VerifyInventoryMoveGarage(SqliteNative db, TypedInventoryMoveWrite command, bool requireReview)
            => VerifyScopedGarageWrite(db, command.CarId, command.EnginePlacement.RecordKey, command.OwnerFacts, requireReview);

        static SqliteEconomyState VerifyInventoryMoveEconomy(SqliteNative db, TypedInventoryMoveWrite command,
            TypedStateRecord economy, int schema, long revision)
        {
            VerifyCheckoutRow(db, economy, economy, true);
            var saved = SqliteEconomyState.FromStateRecord(economy);
            var facts = command.OwnerFacts;
            if (saved.Revision != revision || schema == SelectedSchema8Version && facts != null &&
                (saved.Cash != facts.Cash || saved.LastEconomyUtcTicks != facts.LastEconomyTicks))
                throw new InvalidDataException("The inventory move economy changed after review.");
            return saved;
        }

        // Typed sales can leave gaps in durable order. List positions belong to
        // the live review, so carry each authenticated durable position forward.
        static CheckoutRowDelta[] WithDurableInventoryMoveOrders(SqliteNative db, TypedInventoryMoveWrite command)
        {
            return command.Rows.Select(delta =>
            {
                if (delta.Key.TableName != TypedPartRecord.HardwareTable) return delta;
                var durable = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartRecord.HardwareTable, delta.Key.RecordKey);
                var order = durable?.Fields().Single(field => field.Name == "owned_order");
                if (order?.Kind != TypedStateValueKind.Int64 || order.Int64Value < 0)
                    throw new InvalidDataException("The inventory move no longer names an owned whole part.");
                VerifyCheckoutRow(db, durable, durable, true);
                return new CheckoutRowDelta(WithOrder(delta.Before), WithOrder(delta.After));

                TypedStateRecord WithOrder(TypedStateRecord row) => new TypedStateRecord(row.TableName, row.RecordKey,
                    row.Fields().Select(field => field.Name == "owned_order" ? order : field).ToArray());
            }).ToArray();
        }

        static void VerifyInventoryMoveInputs(SqliteNative db, TypedInventoryMoveWrite command, IReadOnlyList<CheckoutRowDelta> rows)
        {
            VerifyCheckoutRow(db, command.EnginePlacement, Schema4CheckoutTables.ReadScopedRow(db, command.EnginePlacement), true);
            if (db.Scalar("SELECT kind FROM owners WHERE id=?", command.EnginePlacement.ReadText("engine_id")) != "engine")
                throw new InvalidDataException("Inventory move detached engine owner is missing.");
            VerifyInventoryMoveBindings(db, command, after: false);
            var suppliedConditions = rows.Where(delta => delta.Key.TableName == "part_conditions")
                .ToDictionary(delta => delta.Key.RecordKey, delta => delta.Before, StringComparer.Ordinal);
            var suppliedMembers = rows.Where(delta => delta.Key.TableName == "part_members")
                .GroupBy(delta => delta.Before.ReadText("part_id"), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(delta => delta.Before).OrderBy(row => row.ReadInt64("member_order")).ToArray(), StringComparer.Ordinal);
            var partIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var delta in rows)
            {
                if (delta.Key.TableName == "part_hardware" || delta.Key.TableName == "components") partIds.Add(delta.Key.RecordKey);
                var actual = Schema4CheckoutTables.ReadScopedRow(db, delta.Key);
                bool authenticated = Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName);
                VerifyCheckoutRow(db, delta.Key, actual, authenticated, delta.Before);
            }
            foreach (string id in partIds)
            {
                var hardware = Schema4CheckoutTables.ReadScopedTextKey(db, "part_hardware", id);
                if (hardware == null) throw new InvalidDataException("Inventory move part hardware is missing.");
                var condition = Schema4CheckoutTables.ReadScopedTextKey(db, "part_conditions", id);
                if (condition == null) throw new InvalidDataException("Inventory move part condition is missing.");
                VerifyCheckoutRow(db, condition, condition, true);
                if (!suppliedConditions.TryGetValue(id, out var suppliedCondition) || !CheckoutRowsEqual(condition, suppliedCondition))
                    throw new InvalidDataException("Inventory move command lacks exact immutable part condition evidence.");
                var members = Schema4CheckoutTables.ReadScopedGroup(db, "part_members", ("part_id", id))
                    .OrderBy(row => row.ReadInt64("member_order")).ToArray();
                foreach (var member in members) VerifyCheckoutRow(db, member, member, true);
                var supplied = suppliedMembers.TryGetValue(id, out var memberRows) ? memberRows : Array.Empty<TypedStateRecord>();
                if (members.Length != supplied.Length || members.Where((member, index) => !CheckoutRowsEqual(member, supplied[index])).Any())
                    throw new InvalidDataException("Inventory move command lacks exact immutable part member evidence.");
                Schema4CheckoutTables.ReadScopedPart(db, id, out _);
            }
        }

        static string InventoryMoveHoldConflict(SqliteNative db, TypedInventoryMoveWrite command)
        {
            var holdRows = ReadCartHoldRows(db);
            if (!VerifyCheckoutHoldState(db, holdRows)) return null;
            var affected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var delta in command.Rows)
            {
                if (delta.Key.TableName == TypedPartRecord.HardwareTable || delta.Key.TableName == "part_members")
                    affected.Add(delta.Key.RecordKey);
            }
            var lines = holdRows.Where(row => row.TableName == TypedCartHoldRecords.LinesTable).ToArray();
            var positions = holdRows.Where(row => row.TableName == TypedCartHoldRecords.PositionsTable).ToArray();
            foreach (var line in lines)
            {
                string asset = OptionalInventoryMoveText(line, "asset_id");
                if (!string.IsNullOrEmpty(asset) && affected.Contains(asset))
                    return "This part is reserved in another cart. Remove its cart row before moving it.";
            }
            foreach (var position in positions)
            {
                string positionId = OptionalInventoryMoveText(position, "position_id");
                if (!string.IsNullOrEmpty(positionId) && affected.Contains(positionId))
                    return "A member of this part is reserved in another cart. Remove its cart row before moving it.";
            }
            return null;
        }

        static void VerifyInventoryMoveResult(SqliteNative db, TypedInventoryMoveWrite command, IReadOnlyList<CheckoutRowDelta> rows)
        {
            VerifyInventoryMoveBindings(db, command, after: true);
            VerifyCheckoutProjections(db, rows);
            foreach (var delta in rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.After);
        }

        static void VerifyInventoryMoveBindings(SqliteNative db, TypedInventoryMoveWrite command, bool after)
        {
            foreach (string table in new[] { TypedOwnerPlacementRecords.BindingTable, "installed_slots" })
            {
                var expected = command.Rows.Where(delta => delta.Key.TableName == table)
                    .Select(delta => after ? delta.After : delta.Before).Where(row => row != null)
                    .ToDictionary(row => row.RecordKey, StringComparer.Ordinal);
                var actual = Schema4CheckoutTables.ReadScopedGroup(db, table,
                    ("owner_id", command.EnginePlacement.ReadText("engine_id")));
                if (expected.Count != actual.Length || actual.Any(row =>
                    !expected.TryGetValue(row.RecordKey, out var prior) || !CheckoutRowsEqual(prior, row)))
                    throw new InvalidDataException("The complete detached-engine binding set differs from the move.");
            }
        }

        static bool IsInventoryMoveBeforeState(SqliteNative db, TypedInventoryMoveWrite command,
            SqliteStateOwnerReceipt current, string digest, string expectedDigest, int schema)
        {
            if (!SameScopedWriteOwner(current, command.ExpectedOwner)) return false;
            try
            {
                VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId, allowNoCar: true);
                if (schema == SelectedSchema8Version) VerifyInventoryMoveGarage(db, command, requireReview: false);
                VerifyInventoryMoveInputs(db, command, WithDurableInventoryMoveOrders(db, command));
                InventoryMoveHoldConflict(db, command);
                VerifyInventoryMoveEconomy(db, command, ReadCheckoutEconomy(db), schema, current.LedgerRevision);
                return digest == Hex(ReadCheckoutAggregate(db)) && (expectedDigest == null ||
                    ScopedWriteHandoffDigestMatches(db, command.ExpectedBinding.CanonicalPath, current, schema, digest, expectedDigest));
            }
            catch (InvalidDataException) { return false; }
        }

        static bool ScopedWriteHandoffDigestMatches(SqliteNative db, string path,
            SqliteStateOwnerReceipt current, int schema, string digest, string expectedDigest)
        {
            if (digest == expectedDigest) return true;
            if (schema != SelectedSchema8Version || string.IsNullOrEmpty(expectedDigest)) return false;
            VerifySelectedPrimaryRows(db, schema);
            return SelectedHandoffDigestMatches(db, path, schema, current, digest, expectedDigest);
        }

        static bool HasExactInventoryMoveReceipt(SqliteNative db, TypedInventoryMoveWrite command, int schema, out bool predecessor)
        {
            predecessor = false;
            var actual = ReadScopedOperationReceipt(db, command.OperationReceipt);
            if (actual == null)
            {
                VerifyCheckoutRow(db, command.OperationReceipt, null, true, null);
                return false;
            }
            predecessor = schema == SelectedSchema8Version && actual.ReadInt64("intent_version") == 1;
            var expected = schema == SelectedSchema8Version && !predecessor ? command.Schema8OperationReceipt : command.OperationReceipt;
            if (expected == null)
                throw new InvalidDataException("The inventory move receipt lacks its reviewed garage facts.");
            VerifyCheckoutRow(db, expected, actual, true);
            return true;
        }

        static TypedInventoryMoveOutcome ConfirmInventoryMoveReceipt(SqliteNative db, TypedInventoryMoveWrite command,
            SqliteStateOwnerReceipt current, TypedInventoryMoveOutcome prior, int schema, bool predecessor)
        {
            var next = command.NextOwner;
            if (current.Generation != next.Generation || current.CommitId < next.CommitId ||
                current.LedgerRevision < next.LedgerRevision || current.ContentRevision != next.ContentRevision ||
                current.PhysicsIdentity != next.PhysicsIdentity)
                throw new InvalidDataException("The inventory move receipt is outside the selected owner versions.");
            string digest = Hex(ReadCheckoutAggregate(db));
            bool advanced = current.CommitId > next.CommitId;
            if (predecessor)
                VerifyScopedPredecessorReceipt(db, command.ExpectedBinding.CanonicalPath, command.OperationReceipt,
                    next, current, digest, prior?.AfterDigest, advanced);
            if (!advanced)
            {
                VerifyCheckoutBaselineFence(db, command.ExpectedBinding, next, command.CarId, allowNoCar: true);
                if (schema == SelectedSchema8Version) VerifyInventoryMoveGarage(db, command, requireReview: !predecessor);
                if (!predecessor && prior?.AfterDigest != null && prior.AfterDigest != digest)
                    throw new InvalidDataException("The inventory move receipt does not match its committed digest.");
                VerifyInventoryMoveResult(db, command, WithDurableInventoryMoveOrders(db, command));
                VerifyCheckoutRow(db, command.EnginePlacement, Schema4CheckoutTables.ReadScopedRow(db, command.EnginePlacement), true);
                VerifyInventoryMoveEconomy(db, command, ReadCheckoutEconomy(db), schema, next.LedgerRevision);
            }
            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, command.ExpectedOwner,
                next, null, prior?.BeforeDigest, advanced ? prior?.AfterDigest : digest, requiresRecovery: advanced);
        }

        static TypedStateRecord ReadScopedOperationReceipt(SqliteNative db, TypedStateRecord expected)
        {
            const string table = TypedCheckoutReceiptRecords.OperationTable;
            var rows = db.Query("SELECT " + TypedCheckoutReceiptRecords.Columns(table) + " FROM " + table +
                " WHERE save_slot=? AND reset_generation=? AND operation_id=? LIMIT 2",
                expected.ReadText("save_slot"), expected.ReadInt64("reset_generation"), expected.ReadText("operation_id"));
            if (rows.Count > 1) throw new InvalidDataException("Scoped operation receipt identity is ambiguous.");
            return rows.Count == 0 ? null : CreateTypedRecord(table, rows[0]);
        }

        static void VerifyScopedPredecessorReceipt(SqliteNative db, string path, TypedStateRecord expected,
            SqliteStateOwnerReceipt next, SqliteStateOwnerReceipt current, string digest, string reported, bool advanced,
            Action<SqliteNative> verifyEffect = null)
        {
            string archive = path + SelectedSchema7RollbackSuffix;
            if (!IsDatabase(archive) || !IsSelfContainedBackup(archive))
                throw new InvalidDataException("The original command receipt archive is unavailable.");
            using var predecessor = new SqliteNative(archive, true, create: false);
            predecessor.Exec("BEGIN DEFERRED");
            ValidateSelectedLogicalContract(predecessor);
            VerifySelectedPrimaryRows(predecessor, SelectedSchema7Version);
            var archived = ReadScopedWriteOwner(predecessor);
            if (archived.Generation != current.Generation || archived.ContentRevision != current.ContentRevision ||
                archived.PhysicsIdentity != current.PhysicsIdentity || archived.CommitId < next.CommitId ||
                archived.CommitId > current.CommitId || archived.LedgerRevision < next.LedgerRevision ||
                archived.LedgerRevision > current.LedgerRevision)
                throw new InvalidDataException("The command receipt is outside its authenticated predecessor's owner versions.");
            VerifyCheckoutRow(predecessor, expected, ReadScopedOperationReceipt(predecessor, expected), true);
            verifyEffect?.Invoke(predecessor);
            if (advanced) return;

            VerifySelectedPrimaryRows(db, SelectedSchema8Version);
            string archiveDigest = Hex(ReadCheckoutAggregate(predecessor));
            if (!SameScopedWriteOwner(archived, current) || !SelectedHandoffRetainedRowsMatch(db, predecessor) ||
                reported != null && reported != digest && reported != archiveDigest)
                throw new InvalidDataException("The migrated command does not match its original committed state.");
        }

        static bool SameScopedWriteOwner(SqliteStateOwnerReceipt left, SqliteStateOwnerReceipt right)
            => left != null && right != null && left.CommitId == right.CommitId && left.Generation == right.Generation &&
                left.LedgerRevision == right.LedgerRevision && left.ContentRevision == right.ContentRevision &&
                string.Equals(left.PhysicsIdentity, right.PhysicsIdentity, StringComparison.Ordinal);

        static string OptionalInventoryMoveText(TypedStateRecord row, string name)
        {
            var field = row.Fields().Single(value => value.Name == name);
            return field.Kind == TypedStateValueKind.Null ? null : row.ReadText(name);
        }

        static TypedInventoryMoveOutcome MoveFailure(TypedInventoryMoveStatus status,
            SqliteStateOwnerReceipt owner, string error)
            => new TypedInventoryMoveOutcome(status, owner, null, error);
    }
}
