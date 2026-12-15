using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static CheckoutDurableBaseline ReadSetupLoadBaseline(TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt owner, CheckoutBaselineRequest request, TypedSetupLoadInputs inputs)
        {
            string path = binding.CanonicalPath;
            lock (gate)
            {
                using var view = OpenSetupLoadView(path, write: false);
                try
                {
                    int schema = VerifySetupLoadSchema(view, path);
                    VerifyCheckoutBaselineFence(view, binding, owner, inputs.CarId);
                    VerifySetupLoadInputs(view, inputs, schema);
                    var baseline = new CheckoutBaselineReader(view).Read(binding, owner, request);
                    RequireSetupLoadGeneration(path, owner.Generation);
                    view.Exec("COMMIT");
                    return baseline;
                }
                finally { if (view.IsInTransaction) view.Exec("ROLLBACK"); }
            }
        }

        internal static TypedCheckoutWriteOutcome CommitSetupLoad(TypedSetupLoadCommand command)
            => ExecuteSetupLoad(command, write: true);

        internal static TypedCheckoutWriteOutcome ReconcileSetupLoad(TypedSetupLoadCommand command)
            => ExecuteSetupLoad(command, write: false);

        internal static bool VerifySetupLoadOriginalInputs(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt owner,
            TypedSetupLoadInputs inputs)
        {
            try
            {
                lock (gate)
                {
                    using var db = OpenSetupLoadView(binding.CanonicalPath, write: false);
                    int schema = VerifySetupLoadSchema(db, binding.CanonicalPath);
                    VerifyCheckoutBaselineFence(db, binding, owner, inputs.CarId);
                    VerifySetupLoadInputs(db, inputs, schema);
                    RequireSetupLoadGeneration(binding.CanonicalPath, owner.Generation);
                    db.Exec("COMMIT");
                    return true;
                }
            }
            catch { return false; }
        }

        static TypedCheckoutWriteOutcome ExecuteSetupLoad(TypedSetupLoadCommand command, bool write)
        {
            if (command == null)
                return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "The accepted setup load is missing.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    using var db = OpenSetupLoadView(path, write);
                    bool beforeVerified = false;
                    try
                    {
                        FailureInjection?.Invoke(write ? "setup-load:after-begin" : "setup-load:reconcile");
                        int schema = VerifySetupLoadSchema(db, path);
                        var observed = ReadEngineOwner(db);
                        if (write) ResolveResetIntent(path, observed.Generation, observed.CommitId);
                        if (observed.Generation != command.ExpectedBinding.ResetGeneration || observed.Generation < ResetFloor(path))
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "A reset changed the selected setup save.");

                        byte[] aggregate = ReadCheckoutAggregate(db);
                        var receipt = ReadSetupLoadOperation(db, command);
                        if (receipt != null)
                        {
                            if (!CheckoutRowsEqual(command.OperationReceipt, receipt))
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.IntentMismatch, "This setup operation ID has a different accepted receipt.");
                            VerifySetupLoadReplay(db, command, observed, schema);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, observed.CommitId);
                            ScheduleBackup(path, schema);
                            return SetupLoadOutcome(TypedCheckoutCommitStatus.Replayed, observed.CommitId);
                        }

                        if (!SameEngineRebuildOwner(observed, command.ExpectedOwner))
                            return SetupLoadOutcome(TypedCheckoutCommitStatus.OutcomeUnknown, observed.CommitId,
                                "The save advanced without the exact setup load receipt.");
                        try
                        {
                            VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId);
                            VerifySetupLoadInputs(db, command.Inputs, schema, command.Rows);
                            VerifyCheckoutRows(db, command.Rows);
                            VerifyGeneratedSetupIds(db, command.GeneratedIds);
                        }
                        catch (InvalidDataException error) when (write)
                        {
                            return SetupLoadOutcome(TypedCheckoutCommitStatus.Rejected, observed.CommitId, error.Message);
                        }
                        beforeVerified = true;
                        if (!write)
                        {
                            RequireSetupLoadGeneration(path, observed.Generation);
                            db.Exec("COMMIT");
                            return SetupLoadOutcome(TypedCheckoutCommitStatus.NotCommitted, observed.CommitId,
                                "The setup load did not commit. Your review is still available.", ownerUnchanged: true);
                        }

                        Schema4CheckoutTables.ApplyScopedRows(db, command.Rows);
                        ApplyCheckoutIntegrity(db, command.Rows, aggregate);
                        UpsertTypedRecord(db, command.EconomyAfter);
                        ReplaceCheckoutIntegrity(db, command.EconomyBefore, command.EconomyAfter, aggregate);
                        FailureInjection?.Invoke("setup-load:after-state-rows");
                        InsertTypedRecords(db, new[] { command.OperationReceipt });
                        ReplaceCheckoutIntegrity(db, null, command.OperationReceipt, aggregate);
                        SetMeta(db, "records_digest", Hex(aggregate));
                        SetMeta(db, "commit_id", command.NextOwner.CommitId.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", command.NextOwner.LedgerRevision.ToString(CultureInfo.InvariantCulture));
                        VerifySetupLoadAfter(db, command);
                        FailureInjection?.Invoke("setup-load:before-commit");
                        RequireSetupLoadGeneration(path, observed.Generation);
                        db.Exec("COMMIT");
                        InvalidateRowsAfterTypedCommit(path, command.NextOwner.CommitId);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("setup-load:after-commit");
                        return SetupLoadOutcome(TypedCheckoutCommitStatus.Committed, command.NextOwner.CommitId);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            db.Exec("ROLLBACK");
                            if (write && beforeVerified && command.ExpectedOwner.Generation >= ResetFloor(path))
                                return SetupLoadOutcome(TypedCheckoutCommitStatus.Rejected, command.ExpectedOwner.CommitId,
                                    error.Message, ownerUnchanged: true);
                        }
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
        }

        internal static bool VerifyRecoveredSetupLoad(TypedSetupLoadCommand command, SqliteStateOwnerReceipt recovered)
        {
            if (command == null || recovered == null) return false;
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    using var db = OpenSetupLoadView(path, write: false);
                    int schema = VerifySetupLoadSchema(db, path);
                    var actual = ReadEngineOwner(db);
                    if (!SameEngineRebuildOwner(actual, recovered) ||
                        !CheckoutRowsEqual(command.OperationReceipt, ReadSetupLoadOperation(db, command))) return false;
                    ReadCheckoutAggregate(db);
                    VerifySetupLoadReplay(db, command, actual, schema);
                    db.Exec("COMMIT");
                    return true;
                }
            }
            catch { return false; }
        }

        static SqliteNative OpenSetupLoadView(string path, bool write)
        {
            if (path != Primary(path) || migrations == null || !IsDatabase(path))
                throw new InvalidDataException("The selected setup save is unavailable.");
            RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
            var view = new SqliteNative(path, readOnly: !write, create: false);
            try
            {
                view.Exec(write ? "BEGIN IMMEDIATE" : "BEGIN DEFERRED");
                return view;
            }
            catch { view.Dispose(); throw; }
        }

        static int VerifySetupLoadSchema(SqliteNative db, string path)
        {
            int schema = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
            if (schema < SelectedSchema7Version) throw new InvalidDataException("Setup load requires typed blueprint storage.");
            ValidateSelectedLogicalContract(db);
            return schema;
        }

        static void RequireSetupLoadGeneration(string path, long generation)
        {
            if (generation < ResetFloor(path)) throw new InvalidDataException("A newer reset fenced setup load.");
        }

        static TypedStateRecord ReadSetupLoadOperation(SqliteNative db, TypedSetupLoadCommand command)
        {
            const string table = TypedCheckoutReceiptRecords.OperationTable;
            var rows = db.Query("SELECT " + TypedCheckoutReceiptRecords.Columns(table) + " FROM " + table +
                " WHERE save_slot=? AND reset_generation=? AND operation_id=? LIMIT 2",
                command.ExpectedBinding.SaveSlot, command.ExpectedBinding.ResetGeneration, command.OperationId);
            if (rows.Count > 1) throw new InvalidDataException("The setup load operation identity is ambiguous.");
            var actual = rows.Count == 0 ? null : CreateTypedRecord(table, rows[0]);
            VerifyCheckoutRow(db, command.OperationReceipt, actual, true, actual);
            if (actual != null) TypedCheckoutReceiptRecords.ReadOperation(actual);
            return actual;
        }

        static void VerifySetupLoadReplay(SqliteNative db, TypedSetupLoadCommand command, SqliteStateOwnerReceipt actual, int schema)
        {
            var next = command.NextOwner;
            if (actual.Generation != next.Generation || actual.CommitId < next.CommitId || actual.LedgerRevision < next.LedgerRevision ||
                actual.ContentRevision != next.ContentRevision || actual.PhysicsIdentity != next.PhysicsIdentity)
                throw new InvalidDataException("The setup load receipt is outside the authenticated save versions.");
            if (actual.CommitId == next.CommitId)
            {
                if (actual.LedgerRevision != next.LedgerRevision)
                    throw new InvalidDataException("The setup receipt does not match the exact committed revision.");
                if (schema == SelectedSchema8Version)
                {
                    VerifySetupLoadSchema8Car(db, command.Inputs);
                    VerifySetupLoadMount(db, command.Inputs, schema);
                }
                VerifySetupLoadAfter(db, command);
            }
            RequireSetupLoadGeneration(command.ExpectedBinding.CanonicalPath, actual.Generation);
        }

        static void VerifySetupLoadAfter(SqliteNative db, TypedSetupLoadCommand command)
        {
            foreach (var delta in command.Rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.After);
            VerifyCheckoutProjections(db, command.Rows);
            VerifyCheckoutRow(db, command.EconomyAfter, ReadCheckoutEconomy(db), true);
            VerifyCheckoutHoldState(db, ReadCartHoldRows(db));
        }

        static void VerifyGeneratedSetupIds(SqliteNative db, IReadOnlyList<string> ids)
        {
            foreach (string id in ids)
                if (db.Scalar("SELECT id FROM owners WHERE id=? UNION ALL SELECT part_id FROM part_hardware WHERE part_id=? " +
                    "UNION ALL SELECT member_id FROM part_members WHERE member_id=? LIMIT 1", id, id, id) != null)
                    throw new InvalidDataException("A generated setup identity is already in use.");
        }

        static TypedCheckoutWriteOutcome SetupLoadOutcome(TypedCheckoutCommitStatus status, long commit,
            string error = null, bool ownerUnchanged = false)
            => new TypedCheckoutWriteOutcome(status, null, error, commit, ownerUnchanged);
    }
}
