using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static TypedCheckoutWriteOutcome CommitInventorySale(TypedInventorySaleReceipt command,
            Func<long> executionClock = null) => ExecuteInventorySale(command, true, executionClock);

        internal static TypedCheckoutWriteOutcome ReconcileInventorySale(TypedInventorySaleReceipt command)
            => ExecuteInventorySale(command, false, null);

        static TypedCheckoutWriteOutcome ExecuteInventorySale(TypedInventorySaleReceipt command, bool write,
            Func<long> executionClock)
        {
            if (command == null)
                return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Inventory sale command is missing.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, "Selected inventory sale database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, readOnly: !write, create: false);
                    db.Exec(write ? "BEGIN IMMEDIATE" : "BEGIN DEFERRED");
                    bool verifiedBefore = false;
                    long generation = -1;
                    try
                    {
                        FailureInjection?.Invoke(write ? "inventory-sale:after-begin" : "inventory-sale:reconcile");
                        int schema = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
                        if (schema == SelectedSchema8Version) ValidateSelectedLogicalContract(db);
                        generation = VerifyMigrationClock(db, "reset_generation", true);
                        long commit = VerifyMigrationClock(db, "commit_id", true);
                        long ledger = VerifyMigrationClock(db, "ledger_revision", true);
                        if (write) ResolveResetIntent(path, generation, commit);
                        if (generation != command.ExpectedBinding.ResetGeneration || generation < ResetFloor(path))
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Inventory sale save generation changed.");

                        var actual = new SqliteStateOwnerReceipt(commit, generation, ledger,
                            VerifyMigrationClock(db, "content_revision", true), Meta(db, "physics_identity"));
                        byte[] aggregate = ReadCheckoutAggregate(db);
                        var savedReceipt = ReadInventorySaleOperation(db, command);
                        if (savedReceipt != null)
                        {
                            if (!command.MatchesOperationReceipt(savedReceipt))
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.IntentMismatch, "This inventory sale operation ID has a different receipt.");
                            VerifyInventorySaleReplay(db, command, actual, schema);
                            if (generation < ResetFloor(path))
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "A newer reset fenced inventory sale recovery.");
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, commit);
                            ScheduleBackup(path, schema);
                            return InventorySaleOutcome(TypedCheckoutCommitStatus.Replayed, null, commit);
                        }

                        if (!SameInventoryMoveOwner(actual, command.ExpectedOwner))
                            return InventorySaleOutcome(TypedCheckoutCommitStatus.OutcomeUnknown,
                                "Save owner advanced without the exact inventory sale receipt.", commit);

                        var shell = VerifyInventorySaleBefore(db, command, schema);
                        verifiedBefore = true;
                        if (!write)
                        {
                            if (generation < ResetFloor(path))
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "A newer reset fenced inventory sale recovery.");
                            db.Exec("COMMIT");
                            return InventorySaleOutcome(TypedCheckoutCommitStatus.Rejected,
                                "The inventory sale did not commit.", commit, ownerUnchanged: true);
                        }

                        VerifyInventorySaleHold(db, command);
                        long now = executionClock?.Invoke() ?? RuntimeEntropy.UtcNow.Ticks;
                        if (now < command.Transition.AcceptedUtcTicks || now >= command.Transition.ExpiresUtcTicks)
                            throw new InvalidDataException("Inventory sale quote is outside its accepted execution window.");

                        Schema4CheckoutTables.ApplyScopedRows(db, command.Rows, command.Transition.RetiredEngineId);
                        ApplyCheckoutIntegrity(db, command.Rows, aggregate);
                        if (shell != null) RemoveInventorySaleShell(db, shell, aggregate);
                        VerifyInventorySaleRowsAfter(db, command, schema);
                        UpsertTypedRecord(db, command.EconomyAfter);
                        ReplaceCheckoutIntegrity(db, command.EconomyBefore, command.EconomyAfter, aggregate);
                        FailureInjection?.Invoke("inventory-sale:after-state-rows");

                        if (command.ReceiptCount == FluidReceiptLimit)
                            EvictCheckoutEconomyReceipt(db, command.OldestReceiptId, aggregate);
                        InsertCheckoutEconomyReceipt(db, command.EconomyReceipt, aggregate);
                        InsertTypedRecords(db, new[] { command.OperationReceipt });
                        ReplaceCheckoutIntegrity(db, null, command.OperationReceipt, aggregate);
                        SetMeta(db, "records_digest", Hex(aggregate));
                        SetMeta(db, "commit_id", command.NextOwner.CommitId.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", command.NextOwner.LedgerRevision.ToString(CultureInfo.InvariantCulture));
                        FailureInjection?.Invoke("inventory-sale:before-commit");
                        if (generation < ResetFloor(path)) throw new InvalidDataException("Inventory sale was fenced by a newer reset.");
                        db.Exec("COMMIT");
                        InvalidateRowsAfterTypedCommit(path, command.NextOwner.CommitId);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("inventory-sale:after-commit");
                        return InventorySaleOutcome(TypedCheckoutCommitStatus.Committed, null, command.NextOwner.CommitId);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            db.Exec("ROLLBACK");
                            if (verifiedBefore && generation >= ResetFloor(path))
                                return InventorySaleOutcome(TypedCheckoutCommitStatus.Rejected, error.Message,
                                    command.ExpectedOwner.CommitId, ownerUnchanged: true);
                        }
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
        }

        static TypedCheckoutWriteOutcome InventorySaleOutcome(TypedCheckoutCommitStatus status, string error,
            long commit, bool ownerUnchanged = false)
            => new TypedCheckoutWriteOutcome(status, null, error, commit, ownerUnchanged);

        static StateRows.Row VerifyInventorySaleBefore(SqliteNative db, TypedInventorySaleReceipt command, int schema)
        {
            VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner,
                command.Transition.MountedCarId, allowNoCar: true);
            VerifyCheckoutRows(db, command.Rows);
            VerifyInventorySaleGroups(db, command, after: false);
            VerifyCheckoutRow(db, command.EconomyBefore, ReadCheckoutEconomy(db), true);
            VerifyCheckoutReceiptWindow(db, command.ReceiptCount, command.OldestReceiptId,
                command.EconomyReceipt.ReceiptOrder - 1, command.EconomyReceipt.Id);
            string engineId = command.Transition.RetiredEngineId;
            if (engineId == null) return null;
            if (schema == SelectedSchema8Version)
            {
                if (command.RetiredEngineShellHash != null || !command.Rows.Any(delta => delta.Key.TableName == TypedGarageRecords.EngineTable &&
                    delta.Key.RecordKey == engineId && delta.Before != null && delta.After == null))
                    throw new InvalidDataException("Inventory sale requires a new quote against the typed retired engine.");
                return null;
            }
            var shell = ReadInventorySaleEngineShell(db, engineId);
            if (shell.Hash != command.RetiredEngineShellHash)
                throw new InvalidDataException("Retired engine identity header changed after sale preparation.");
            return shell.Row;
        }

        static TypedStateRecord ReadInventorySaleOperation(SqliteNative db, TypedInventorySaleReceipt command)
        {
            const string table = TypedCheckoutReceiptRecords.OperationTable;
            var rows = db.Query("SELECT " + TypedCheckoutReceiptRecords.Columns(table) + " FROM " + table +
                " WHERE save_slot=? AND reset_generation=? AND operation_id=? LIMIT 2",
                command.ExpectedBinding.SaveSlot, command.ExpectedBinding.ResetGeneration, command.OperationId);
            if (rows.Count > 1) throw new InvalidDataException("Inventory sale operation identity is ambiguous.");
            var actual = rows.Count == 0 ? null : CreateTypedRecord(table, rows[0]);
            VerifyCheckoutRow(db, command.OperationReceipt, actual, true, actual);
            return actual;
        }

        static void VerifyInventorySaleHold(SqliteNative db, TypedInventorySaleReceipt command)
        {
            var rows = ReadCartHoldRows(db);
            if (!VerifyCheckoutHoldState(db, rows, out var hold)) return;
            if (command.Transition.ConflictsWithCart(hold.carId, hold.lines, Definition))
                throw new InvalidDataException("The sale affects an asset reserved in a cart. Remove its cart row first.");

            string Definition(string id)
            {
                if (string.IsNullOrEmpty(id)) return null;
                var row = Schema4CheckoutTables.ReadScopedTextKey(db, "part_hardware", id) ??
                    Schema4CheckoutTables.ReadScopedTextKey(db, "loose_part_units", id);
                if (row == null) return null;
                VerifyCheckoutRow(db, row, row, true);
                return row.ReadText("definition_id");
            }
        }

        static void RemoveInventorySaleShell(SqliteNative db, StateRows.Row shell, byte[] aggregate)
        {
            using (var remove = db.Prepare("DELETE FROM state_records WHERE collection=? AND record_key=?"))
                remove.Execute(shell.path, shell.key);
            using (var remove = db.Prepare("DELETE FROM record_integrity WHERE family='legacy' AND record_key=?"))
                remove.Execute(shell.Id);
            Xor(aggregate, LegacyHash(shell));
        }

        static void VerifyInventorySaleRowsAfter(SqliteNative db, TypedInventorySaleReceipt command, int schema)
        {
            var sale = command.Transition;
            VerifyCheckoutProjections(db, command.Rows, sale.RetiredEngineId);
            foreach (var delta in command.Rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.After);
            VerifyInventorySaleGroups(db, command, after: true);
            if (sale.RetiredEngineId == null) return;

            string id = sale.RetiredEngineId;
            if (schema == SelectedSchema8Version)
            {
                if (sale.MountedCarId != null)
                    ReadScopedGarageCore(db, TypedGarageRecords.CarTable, sale.MountedCarId, "car");
                if (db.Scalar("SELECT 1 FROM owners WHERE id=? UNION ALL SELECT 1 FROM owned_engine_core WHERE engine_id=? " +
                    "UNION ALL SELECT 1 FROM record_integrity WHERE family=? AND record_key=? " +
                    "UNION ALL SELECT 1 FROM car_engine_links WHERE engine_assembly_id=? LIMIT 1",
                    id, id, TypedGarageRecords.EngineTable, id, id) != null)
                    throw new InvalidDataException("Inventory sale left a retired engine core or surviving attachment.");
                return;
            }

            const string collection = "$/engines";
            string headerKey = "id:" + id;
            if (db.Scalar("SELECT 1 FROM owners WHERE id=? UNION ALL SELECT 1 FROM state_records WHERE collection=? AND record_key=? " +
                "UNION ALL SELECT 1 FROM record_integrity WHERE family='legacy' AND record_key=? " +
                "UNION ALL SELECT 1 FROM car_engine_links WHERE engine_assembly_id=? LIMIT 1",
                id, collection, headerKey, new StateRows.Row { path = collection, key = headerKey }.Id, id) != null)
                throw new InvalidDataException("Inventory sale left a retired engine or surviving attachment.");
        }

        static void VerifyInventorySaleGroups(SqliteNative db, TypedInventorySaleReceipt command, bool after)
        {
            var rows = command.Rows.Select(delta => after ? delta.After : delta.Before).Where(row => row != null)
                .ToLookup(row => row.TableName, StringComparer.Ordinal);
            foreach (var part in command.Transition.PartsBefore)
            {
                string id = part.InstanceId.ExistingId;
                int count = rows["part_members"].Count(row => TypedPartMemberRecord.ParentId(row) == id);
                if (db.Scalar("SELECT COUNT(*) FROM part_members WHERE part_id=?", id) != count.ToString(CultureInfo.InvariantCulture))
                    throw new InvalidDataException("Inventory sale member count differs from its exact affected pack.");
            }
            foreach (string owner in new[] { command.Transition.MountedCarId, command.Transition.RetiredEngineId }.Where(id => id != null))
            {
                int count = rows["owner_slot_bindings"].Count(row => row.ReadText("owner_id") == owner);
                string expected = count.ToString(CultureInfo.InvariantCulture);
                if (db.Scalar("SELECT COUNT(*) FROM owner_slot_bindings WHERE owner_id=?", owner) != expected ||
                    db.Scalar("SELECT COUNT(*) FROM installed_slots WHERE owner_id=?", owner) != expected)
                    throw new InvalidDataException("Inventory sale binding count differs from its exact affected owner.");
            }
        }

        static void VerifyInventorySaleReplay(SqliteNative db, TypedInventorySaleReceipt command, SqliteStateOwnerReceipt actual, int schema)
        {
            var next = command.NextOwner;
            if (actual.CommitId < next.CommitId || actual.LedgerRevision < next.LedgerRevision ||
                actual.ContentRevision != next.ContentRevision || actual.PhysicsIdentity != next.PhysicsIdentity)
                throw new InvalidDataException("Inventory sale receipt is outside the selected owner versions.");
            bool exactVersion = actual.CommitId == next.CommitId;
            if (exactVersion)
            {
                VerifyCheckoutBaselineFence(db, command.ExpectedBinding, next, command.Transition.MountedCarId, allowNoCar: true);
                VerifyInventorySaleRowsAfter(db, command, schema);
                VerifyCheckoutRow(db, command.EconomyAfter, ReadCheckoutEconomy(db), true);
            }

            var receipt = ReadOptionalBusinessReceipt(db, command.EconomyReceipt.Id);
            if (receipt == null)
            {
                var window = db.Query("SELECT receipt_order FROM economy_receipts ORDER BY receipt_order LIMIT 257");
                if (exactVersion || window.Count != FluidReceiptLimit ||
                    long.Parse(window[0][0], CultureInfo.InvariantCulture) <= command.EconomyReceipt.ReceiptOrder)
                    throw new InvalidDataException("Inventory sale economy receipt is missing.");
            }
            else if (!command.MatchesEconomyReceipt(receipt))
            {
                throw new InvalidDataException("Inventory sale economy receipt differs from the prepared payout and assets.");
            }
        }
    }
}
