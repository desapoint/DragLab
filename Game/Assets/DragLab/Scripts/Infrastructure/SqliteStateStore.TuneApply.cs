using System;
using System.Globalization;
using System.IO;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static TypedCheckoutWriteOutcome CommitTuneApply(TypedTuneApplyCommand command)
            => ExecuteTuneApply(command, write: true);

        internal static TypedCheckoutWriteOutcome ReconcileTuneApply(TypedTuneApplyCommand command)
            => ExecuteTuneApply(command, write: false);

        static TypedCheckoutWriteOutcome ExecuteTuneApply(TypedTuneApplyCommand command, bool write)
        {
            if (command == null) return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "The accepted tune is missing.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, "The selected tune save is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, readOnly: !write, create: false);
                    db.Exec(write ? "BEGIN IMMEDIATE" : "BEGIN DEFERRED");
                    bool beforeVerified = false;
                    try
                    {
                        FailureInjection?.Invoke(write ? "tune-apply:after-begin" : "tune-apply:reconcile");
                        int schema = VerifyTuneApplySchema(db, path);
                        var observed = ReadEngineOwner(db);
                        if (write) ResolveResetIntent(path, observed.Generation, observed.CommitId);
                        if (observed.Generation != command.ExpectedBinding.ResetGeneration || observed.Generation < ResetFloor(path))
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "A newer reset changed the selected tune save.");

                        byte[] aggregate = ReadCheckoutAggregate(db);
                        var receipt = ReadTuneApplyOperation(db, command);
                        if (receipt != null)
                        {
                            if (!CheckoutRowsEqual(command.OperationReceipt, receipt))
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.IntentMismatch, "This tune operation ID has a different accepted receipt.");
                            VerifyTuneApplyReplay(db, command, observed, schema);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, observed.CommitId);
                            ScheduleBackup(path, schema);
                            return TuneApplyOutcome(TypedCheckoutCommitStatus.Replayed, observed.CommitId);
                        }

                        if (!SameEngineRebuildOwner(observed, command.ExpectedOwner))
                            return TuneApplyOutcome(TypedCheckoutCommitStatus.OutcomeUnknown, observed.CommitId,
                                "The save advanced without the exact tune receipt.");

                        try
                        {
                            VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId);
                            VerifyCheckoutRows(db, command.Rows);
                            VerifyCheckoutRow(db, command.EconomyBefore, ReadCheckoutEconomy(db), true);
                            VerifyTuneApplyBuild(db, command, schema);
                        }
                        catch (InvalidDataException error) when (write)
                        {
                            return TuneApplyOutcome(TypedCheckoutCommitStatus.Rejected, observed.CommitId, error.Message);
                        }
                        beforeVerified = true;
                        if (!write)
                        {
                            VerifyTuneApplyResetFloor(path, observed.Generation);
                            db.Exec("COMMIT");
                            return TuneApplyOutcome(TypedCheckoutCommitStatus.NotCommitted, observed.CommitId,
                                "The tune was not saved. Your draft is still available.", ownerUnchanged: true);
                        }

                        Schema4CheckoutTables.ApplyScopedRows(db, command.Rows);
                        ApplyCheckoutIntegrity(db, command.Rows, aggregate);
                        UpsertTypedRecord(db, command.EconomyAfter);
                        ReplaceCheckoutIntegrity(db, command.EconomyBefore, command.EconomyAfter, aggregate);
                        FailureInjection?.Invoke("tune-apply:after-state-rows");
                        InsertTypedRecords(db, new[] { command.OperationReceipt });
                        ReplaceCheckoutIntegrity(db, null, command.OperationReceipt, aggregate);
                        SetMeta(db, "records_digest", Hex(aggregate));
                        SetMeta(db, "commit_id", command.NextOwner.CommitId.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", command.NextOwner.LedgerRevision.ToString(CultureInfo.InvariantCulture));
                        VerifyTuneApplyAfter(db, command);
                        FailureInjection?.Invoke("tune-apply:before-commit");
                        VerifyTuneApplyResetFloor(path, observed.Generation);
                        db.Exec("COMMIT");
                        InvalidateRowsAfterTypedCommit(path, command.NextOwner.CommitId);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("tune-apply:after-commit");
                        return TuneApplyOutcome(TypedCheckoutCommitStatus.Committed, command.NextOwner.CommitId);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            db.Exec("ROLLBACK");
                            if (write && beforeVerified && command.ExpectedOwner.Generation >= ResetFloor(path))
                                return TuneApplyOutcome(TypedCheckoutCommitStatus.Rejected, command.ExpectedOwner.CommitId,
                                    error.Message, ownerUnchanged: true);
                        }
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
        }

        internal static bool VerifyRecoveredTuneApply(TypedTuneApplyCommand command, SqliteStateOwnerReceipt recovered)
        {
            if (command == null || recovered == null) return false;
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
                        int schema = VerifyTuneApplySchema(db, path);
                        var observed = ReadEngineOwner(db);
                        if (!SameEngineRebuildOwner(observed, recovered) ||
                            !CheckoutRowsEqual(command.OperationReceipt, ReadTuneApplyOperation(db, command))) return false;
                        ReadCheckoutAggregate(db);
                        VerifyTuneApplyReplay(db, command, observed, schema);
                        db.Exec("COMMIT");
                        return true;
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch { return false; }
        }

        static int VerifyTuneApplySchema(SqliteNative db, string path)
        {
            int schema = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
            if (schema < SelectedSchema6Version)
                throw new InvalidDataException("Tune Apply requires the selected schema with separate paint storage.");
            ValidateSelectedLogicalContract(db);
            return schema;
        }

        static void VerifyTuneApplyResetFloor(string path, long generation)
        {
            if (generation < ResetFloor(path)) throw new InvalidDataException("A newer reset fenced Tune Apply.");
        }

        static TypedStateRecord ReadTuneApplyOperation(SqliteNative db, TypedTuneApplyCommand command)
        {
            const string table = TypedCheckoutReceiptRecords.OperationTable;
            var identity = new StateCommandIdentity(command.ExpectedBinding.SaveSlot, command.ExpectedBinding.ResetGeneration, command.OperationId);
            var rows = db.QueryValues("SELECT " + TypedCheckoutReceiptRecords.Columns(table) + " FROM " + table +
                " WHERE save_slot=? AND reset_generation=? AND operation_id=? LIMIT 2", 0,
                identity.SaveSlot, identity.ResetGeneration, identity.OperationId);
            if (rows.Count > 1) throw new InvalidDataException("The tune operation receipt is ambiguous.");
            var receipt = rows.Count == 0 ? null : TypedCheckoutReceiptRecords.Materialize(table, identity, rows[0]);
            VerifyCheckoutRow(db, command.OperationReceipt, receipt, true, receipt);
            if (receipt != null) TypedCheckoutReceiptRecords.ReadOperation(receipt);
            return receipt;
        }

        static void VerifyTuneApplyReplay(SqliteNative db, TypedTuneApplyCommand command, SqliteStateOwnerReceipt observed, int schema)
        {
            var next = command.NextOwner;
            if (observed.Generation != next.Generation || observed.CommitId < next.CommitId || observed.LedgerRevision < next.LedgerRevision ||
                observed.ContentRevision != next.ContentRevision || observed.PhysicsIdentity != next.PhysicsIdentity)
                throw new InvalidDataException("The tune receipt is outside the authenticated save versions.");
            if (observed.CommitId == next.CommitId)
            {
                if (observed.LedgerRevision != next.LedgerRevision)
                    throw new InvalidDataException("The tune receipt revision differs from the exact committed save.");
                if (schema == SelectedSchema8Version)
                {
                    VerifyTuneApplyGarageCore(db, command);
                    VerifyTuneApplyMount(db, command.CarId, command.Plan.MountedEngineId, schema);
                }
                VerifyTuneApplyAfter(db, command);
            }
            VerifyTuneApplyResetFloor(command.ExpectedBinding.CanonicalPath, observed.Generation);
        }

        static void VerifyTuneApplyAfter(SqliteNative db, TypedTuneApplyCommand command)
        {
            foreach (var delta in command.Rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key), true, delta.After);
            VerifyCheckoutRow(db, command.EconomyAfter, ReadCheckoutEconomy(db), true);
        }

        static TypedCheckoutWriteOutcome TuneApplyOutcome(TypedCheckoutCommitStatus status, long commit,
            string error = null, bool ownerUnchanged = false)
            => new TypedCheckoutWriteOutcome(status, null, error, commit, ownerUnchanged);
    }
}
