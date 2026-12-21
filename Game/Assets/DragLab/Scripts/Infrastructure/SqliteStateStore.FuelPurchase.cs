using System;
using System.Globalization;
using System.IO;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static TypedCheckoutWriteOutcome CommitFuelPurchase(TypedFuelPurchaseWrite command, long executionTicks)
            => RunServicePurchase(command, executionTicks, write: true);

        internal static TypedCheckoutWriteOutcome ReconcileFuelPurchase(TypedFuelPurchaseWrite command)
            => RunServicePurchase(command, 0, write: false);

        static TypedCheckoutWriteOutcome RunServicePurchase(TypedServiceWrite command, long executionTicks, bool write)
        {
            if (command == null) return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Service purchase command is missing.");
            string path = command.Binding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, "The selected service purchase save is unavailable.");
                    using var db = new SqliteNative(path, readOnly: !write, create: false);
                    db.Exec(write ? "BEGIN IMMEDIATE" : "BEGIN DEFERRED");
                    bool knownOriginal = false, commitAttempted = false;
                    long generation = command.Binding.ResetGeneration;
                    try
                    {
                        if (VerifyCheckoutSchema(db, path) != SelectedSchema8Version)
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "This save has not enabled scoped service purchases.");
                        var current = ReadScopedWriteOwner(db);
                        if (write) ResolveResetIntent(path, current.Generation, current.CommitId);
                        if (current.Generation != generation || generation < ResetFloor(path))
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Service purchase save generation changed.");

                        var expected = command.OperationReceipt;
                        var receipt = ReadScopedOperationReceipt(db, expected);
                        if (receipt != null)
                        {
                            VerifyCheckoutRow(db, receipt, receipt, true);
                            if (!CheckoutRowsEqual(expected, receipt))
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.IntentMismatch, "The service purchase operation ID is already in use.");
                            VerifyServicePurchaseReplay(db, command, current);
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            if (write) InvalidateRowsAfterTypedCommit(path, current.CommitId);
                            return ServicePurchaseOutcome(TypedCheckoutCommitStatus.Replayed, current.CommitId);
                        }

                        VerifyCheckoutRow(db, expected, null, true, null);
                        if (!SameScopedWriteOwner(current, command.ExpectedOwner) ||
                            db.Scalar("SELECT 1 FROM economy_receipts WHERE id=?", command.Identity.OperationId) != null)
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, "The save cannot prove that the service purchase rolled back.");
                        VerifyServicePaymentAbsent(db, command.Identity.OperationId);
                        var car = VerifyScopedCarWrite(db, command.Car.CarId, command.Car, requireMountedEngine: command is TypedOilChangeWrite);
                        var deltas = command is TypedOilChangeWrite oil
                            ? PrepareOilChangeRows(db, oil, after: false)
                            : new[] { new CheckoutRowDelta(car, TypedGarageRecords.WithFuel(car, ((TypedFuelPurchaseWrite)command).Plan.AfterFuel)) };
                        VerifyCheckoutRow(db, command.BeforeEconomy, ReadCheckoutEconomy(db), true);
                        long latestOrder = ReadServiceReceiptOrder(db);
                        VerifyCheckoutReceiptWindow(db, command.ReceiptCount, command.OldestReceiptId, latestOrder, command.Identity.OperationId);
                        knownOriginal = true;
                        if (!write)
                        {
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            return ServicePurchaseOutcome(TypedCheckoutCommitStatus.NotCommitted, current.CommitId, ownerUnchanged: true);
                        }

                        if (executionTicks < command.AcceptedUtcTicks || executionTicks >= command.ExpiresUtcTicks)
                            throw new InvalidDataException("Service purchase quote stale/expired.");
                        if (db.Scalar("SELECT 1 FROM pending_checkpoints LIMIT 1") != null ||
                            db.Scalar("SELECT 1 FROM engine_rebuild_jobs WHERE car_id=? LIMIT 1", command.Car.CarId) != null ||
                            !string.IsNullOrEmpty(command.Car.GarageJobId))
                            throw new InvalidDataException("Close the race or service job before servicing.");

                        byte[] aggregate = ReadCheckoutAggregate(db);
                        Schema4CheckoutTables.ApplyScopedRows(db, deltas);
                        ApplyCheckoutIntegrity(db, deltas, aggregate);
                        if (command is TypedOilChangeWrite) VerifyCheckoutProjections(db, deltas);
                        UpsertTypedRecord(db, command.AfterEconomy);
                        ReplaceCheckoutIntegrity(db, command.BeforeEconomy, command.AfterEconomy, aggregate);
                        FailureInjection?.Invoke(command.InjectionPrefix + ":after-state-rows");

                        if (command.ReceiptCount == PaidEconomy.ReceiptLimit)
                            EvictCheckoutEconomyReceipt(db, command.OldestReceiptId, aggregate);
                        InsertCheckoutEconomyReceipt(db, command.EconomyReceipt(checked(latestOrder + 1)), aggregate);
                        InsertTypedRecords(db, new[] { expected });
                        ReplaceCheckoutIntegrity(db, null, expected, aggregate);
                        SetMeta(db, "records_digest", Hex(aggregate));
                        SetMeta(db, "commit_id", command.NextOwner.CommitId.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", command.NextOwner.LedgerRevision.ToString(CultureInfo.InvariantCulture));
                        FailureInjection?.Invoke(command.InjectionPrefix + ":before-commit");
                        VerifyScopedWriteResetFence(path, generation);
                        commitAttempted = true;
                        db.Exec("COMMIT");
                        ScheduleBackup(path, SelectedSchema8Version);
                        InvalidateRowsAfterTypedCommit(path, command.NextOwner.CommitId);
                        FailureInjection?.Invoke(command.InjectionPrefix + ":after-commit");
                        return ServicePurchaseOutcome(TypedCheckoutCommitStatus.Committed, command.NextOwner.CommitId);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            db.Exec("ROLLBACK");
                            if (knownOriginal && !commitAttempted && generation >= ResetFloor(path))
                                return ServicePurchaseOutcome(TypedCheckoutCommitStatus.Rejected, command.ExpectedOwner.CommitId, error.Message, ownerUnchanged: true);
                        }
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
        }

        static long ReadServiceReceiptOrder(SqliteNative db)
            => long.Parse(db.Scalar("SELECT COALESCE(MAX(receipt_order),-1) FROM economy_receipts"), CultureInfo.InvariantCulture);

        static TypedCheckoutWriteOutcome ServicePurchaseOutcome(TypedCheckoutCommitStatus status, long commit,
            string error = null, bool ownerUnchanged = false)
            => new TypedCheckoutWriteOutcome(status, null, error, commit, ownerUnchanged);

        static void VerifyServicePurchaseReplay(SqliteNative db, TypedServiceWrite command, SqliteStateOwnerReceipt current)
        {
            var next = command.NextOwner;
            bool advanced = current.CommitId > next.CommitId;
            if (current.Generation != next.Generation || current.ContentRevision != next.ContentRevision ||
                current.PhysicsIdentity != next.PhysicsIdentity || current.CommitId < next.CommitId ||
                current.LedgerRevision < next.LedgerRevision || (!advanced && !SameScopedWriteOwner(current, next)))
                throw new InvalidDataException("The service purchase receipt is outside the current owner versions.");

            var business = ReadOptionalBusinessReceipt(db, command.Identity.OperationId);
            if (business != null && (!CheckoutRowsEqual(business.AsStateRecord(), command.EconomyReceipt(business.ReceiptOrder).AsStateRecord()) ||
                business.DisposedIds().Length != 0 || business.RetainedIds().Length != 0))
                throw new InvalidDataException("The service payment differs from the committed receipt.");
            if (business == null)
            {
                VerifyServicePaymentAbsent(db, command.Identity.OperationId);
                // The worker assigns receipt order, so use the committed ledger revision
                // to prove the entire retained FIFO window postdates this payment.
                if (!advanced || !ServicePaymentAgedOut(db, next.LedgerRevision, current.LedgerRevision))
                    throw new InvalidDataException("The committed service payment is missing without evidence of eviction.");
            }
            if (advanced) return;
            if (business.ReceiptOrder != ReadServiceReceiptOrder(db))
                throw new InvalidDataException("The service payment is not the latest receipt on the committed owner.");
            VerifyScopedCarWrite(db, command.Car.CarId, command.Car, requireMountedEngine: command is TypedOilChangeWrite,
                expectedFuel: (command as TypedFuelPurchaseWrite)?.Plan.AfterFuel);
            if (command is TypedOilChangeWrite oil) PrepareOilChangeRows(db, oil, after: true);
            VerifyCheckoutRow(db, command.AfterEconomy, ReadCheckoutEconomy(db), true);
        }

        static void VerifyServicePaymentAbsent(SqliteNative db, string operationId)
        {
            if (db.Scalar("SELECT 1 FROM record_integrity WHERE family='economy_receipts' AND record_key=?", operationId) != null ||
                db.Scalar("SELECT 1 FROM economy_receipt_items WHERE receipt_id=? LIMIT 1", operationId) != null)
                throw new InvalidDataException("An integrity row or orphaned items remain for a missing service payment.");
        }

        static bool ServicePaymentAgedOut(SqliteNative db, long paidRevision, long currentRevision)
        {
            var window = db.Query(@"SELECT r.id,r.receipt_order,r.operation,r.target,r.revision,r.utc_ticks,
                r.cash_before,r.cash_after,r.fuel_added_bits,r.oil_added_bits,r.coolant_added_bits,i.row_hash_hex
                FROM economy_receipts r LEFT JOIN record_integrity i
                ON i.family='economy_receipts' AND i.record_key=r.id ORDER BY r.receipt_order LIMIT 257");
            if (window.Count != PaidEconomy.ReceiptLimit) return false;
            var values = new string[11];
            foreach (var row in window)
            {
                Array.Copy(row, values, values.Length);
                var payment = CreateTypedRecord(SqliteEconomyReceipt.Table, values);
                long revision = payment.ReadInt64("revision");
                if (revision <= paidRevision || revision > currentRevision || payment.HashHex() != row[11]) return false;
            }
            return true;
        }
    }
}
