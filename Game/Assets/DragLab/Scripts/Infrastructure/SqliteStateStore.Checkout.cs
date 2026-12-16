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
        const int CheckoutSchema = 4;

        internal static TypedCheckoutWriteOutcome CommitCheckout(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command,
            Func<long> executionClock = null)
        {
            if (command == null || !command.ExpectedBinding.Matches(binding))
                return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Selected checkout save changed.");
            try
            {
                lock (gate)
                {
                    string path = binding.CanonicalPath;
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, "Selected checkout database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, create: false);
                    db.Exec("BEGIN IMMEDIATE");
                    bool verifiedAbsent = false;
                    long? verifiedRollbackCommit = null;
                    long verifiedGeneration = -1;
                    try
                    {
                        FailureInjection?.Invoke("checkout:after-begin");
                        int schema = VerifyCheckoutSchema(db, path);
                        long generation = VerifyMigrationClock(db, "reset_generation", true);
                        long commit = VerifyMigrationClock(db, "commit_id", true);
                        ResolveResetIntent(path, generation, commit);
                        if (generation != binding.ResetGeneration || generation < ResetFloor(path))
                            return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Checkout save generation changed.");

                        var observed = TypedCheckoutReceiptStorage.ReadCanonical(db, command.Intent);
                        VerifyCheckoutReceiptFence(db, observed, commit);
                        TypedStateRecord economy;
                        switch (observed.Status)
                        {
                            case CheckoutReceiptStatus.Replayed:
                                VerifySchema8CheckoutReplay(db, command, observed, commit, schema);
                                if (generation < ResetFloor(path))
                                    throw new InvalidDataException("Checkout replay was fenced by a newer reset.");
                                var replay = CheckoutReplayOutcome(observed, commit);
                                db.Exec("ROLLBACK");
                                InvalidateRowsAfterTypedCommit(path, commit);
                                return replay;
                            case CheckoutReceiptStatus.Conflict:
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.IntentMismatch, observed.Error);
                            case CheckoutReceiptStatus.OutcomeUnknown:
                                return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, observed.Error);
                            case CheckoutReceiptStatus.Absent:
                                economy = ReadVerifiedCheckoutAbsence(db, command, commit);
                                verifiedAbsent = true;
                                break;
                            default:
                                throw new InvalidDataException("Unsupported checkout receipt observation.");
                        }

                        if (schema == SelectedSchema8Version) VerifySchema8CheckoutInputs(db, command);
                        VerifyCheckoutRows(db, command.Rows);
                        VerifyCheckoutCommerce(db, command);
                        if (command.HasPayment && command.Intent.AcceptedTick < SqliteEconomyState.FromStateRecord(economy).LastEconomyUtcTicks)
                            throw new InvalidDataException("Checkout was accepted before the economy clock.");
                        VerifyCheckoutReceiptWindow(db, command);
                        byte[] aggregate = ReadCheckoutAggregate(db);
                        verifiedRollbackCommit = commit;
                        verifiedGeneration = generation;
                        var intent = CheckoutReceiptIntentCodec.Decode(TypedCheckoutReceiptRecords.Body(command.Intent.IntentRecord));
                        long executionTick = command.HasPayment
                            ? executionClock?.Invoke() ?? RuntimeEntropy.UtcNow.Ticks
                            : command.Intent.AcceptedTick;
                        if (command.HasPayment && (executionTick < command.Intent.AcceptedTick || executionTick >= intent.ExpiresTick))
                            throw new InvalidDataException("Checkout quote is outside its accepted execution window.");
                        FailureInjection?.Invoke("checkout:after-verify");

                        Schema4CheckoutTables.ApplyScopedRows(db, command.Rows);
                        ApplyCheckoutIntegrity(db, command.Rows, aggregate);
                        VerifyCheckoutProjections(db, command.Rows);
                        if (schema == SelectedSchema8Version) VerifyCheckoutGarage(db, command, requireCoreWitnesses: true);
                        VerifyPreparedSwapRetainedEngine(db, command.Result.Swap);
                        VerifyCheckoutHoldState(db);
                        VerifyCheckoutAssets(db, command);
                        var nextEconomy = command.CaptureEconomyAfter();
                        UpsertTypedRecord(db, nextEconomy);
                        ReplaceCheckoutIntegrity(db, economy, nextEconomy, aggregate);
                        FailureInjection?.Invoke("checkout:after-state-rows");

                        if (command.HasPayment)
                        {
                            if (command.ReceiptCount == FluidReceiptLimit)
                                EvictCheckoutEconomyReceipt(db, command.OldestReceiptId, aggregate);
                            InsertCheckoutEconomyReceipt(db, command.CreateEconomyReceipt(intent), aggregate);
                        }
                        aggregate = TypedCheckoutReceiptStorage.InsertCanonical(db, command.Intent, command.Result, aggregate);
                        SetMeta(db, "records_digest", Hex(aggregate));
                        SetMeta(db, "commit_id", command.Result.CommitAfter.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", command.Result.LedgerAfter.ToString(CultureInfo.InvariantCulture));
                        FailureInjection?.Invoke("checkout:after-receipts");
                        FailureInjection?.Invoke("checkout:before-commit");
                        if (generation < ResetFloor(path))
                            throw new InvalidDataException("Checkout was fenced by a newer reset.");
                        db.Exec("COMMIT");
                        InvalidateRowsAfterTypedCommit(path, command.Result.CommitAfter);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("checkout:after-commit");
                        return new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Committed, command.Result, null, command.Result.CommitAfter);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            try { db.Exec("ROLLBACK"); }
                            catch { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
                            if (verifiedAbsent)
                            {
                                if (verifiedRollbackCommit.HasValue && verifiedGeneration < ResetFloor(path))
                                    verifiedRollbackCommit = null;
                                return new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Rejected, null,
                                    error.Message, verifiedRollbackCommit, ownerUnchanged: verifiedRollbackCommit.HasValue);
                            }
                        }
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message);
                    }
                }
            }
            catch (Exception error) { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
        }

        static TypedCheckoutWriteOutcome CheckoutWriteFailure(TypedCheckoutCommitStatus status, string message)
            => new TypedCheckoutWriteOutcome(status, null, message);

        static int VerifyCheckoutSchema(SqliteNative db, string path)
        {
            int schema = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
            if (schema == SelectedSchema8Version) ValidateSelectedLogicalContract(db);
            return schema;
        }

        static void VerifySchema8CheckoutReplay(SqliteNative db, TypedCheckoutWriteCommand command,
            CheckoutReceiptObservation observed, long commit, int schema)
        {
            if (schema != SelectedSchema8Version) return;
            if (!TypedCheckoutReceiptRecords.Body(observed.Result).SequenceEqual(CheckoutReceiptResultCodec.Encode(command.Result)))
                throw new InvalidDataException("Checkout replay differs from the retained result.");
            if (commit != command.Result.CommitAfter) return;
            VerifyCheckoutGarage(db, command, requireCoreWitnesses: false);
            VerifyCheckoutCommittedRows(db, command);
            var saved = ReadOptionalBusinessReceipt(db, command.Result.ReceiptId);
            if (command.HasPayment)
                VerifySavedCheckoutPayment(command, saved);
            else if (saved != null)
                throw new InvalidDataException("The no-cart swap unexpectedly changed paid receipt history.");
            else
                VerifyCheckoutReceiptWindow(db, command);
        }

        static void VerifyCheckoutReceiptFence(SqliteNative db, CheckoutReceiptObservation observed, long commit)
        {
            if (observed.Envelope != null && (observed.Envelope.CommitAfter > commit ||
                observed.Envelope.LedgerAfter > VerifyMigrationClock(db, "ledger_revision", true)))
                throw new InvalidDataException("Checkout receipt is ahead of the durable owner.");
        }

        static TypedCheckoutWriteOutcome CheckoutReplayOutcome(CheckoutReceiptObservation observed, long commit)
        {
            var result = CheckoutReceiptResultCodec.Decode(TypedCheckoutReceiptRecords.Body(observed.Result));
            return new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Replayed, result, null, commit);
        }

        static void VerifyCheckoutRecovery(SqliteNative db, SqliteStateLoadResult state, TypedCheckoutWriteCommand command)
        {
            if (state.Generation != command.ExpectedBinding.ResetGeneration || state.Commit < command.Result.CommitAfter ||
                state.OwnerReceipt == null || state.OwnerReceipt.LedgerRevision < command.Result.LedgerAfter)
                throw new InvalidDataException("The recovery save predates this checkout.");

            var observed = TypedCheckoutReceiptStorage.ReadCanonical(db, command.Intent);
            VerifyCheckoutReceiptFence(db, observed, state.Commit);
            if (observed.Status != CheckoutReceiptStatus.Replayed ||
                !TypedCheckoutReceiptRecords.Body(observed.Result).SequenceEqual(CheckoutReceiptResultCodec.Encode(command.Result)))
                throw new InvalidDataException("The recovery save does not contain the exact checkout receipt.");

            var receipts = state.TypedData.Receipts;
            if (command.HasPayment)
            {
                var expected = command.CreateEconomyReceipt(CheckoutReceiptIntentCodec.Decode(
                    TypedCheckoutReceiptRecords.Body(command.Intent.IntentRecord)));
                var saved = receipts.SingleOrDefault(value => value.Id == expected.Id);
                if (saved == null)
                {
                    if (state.Commit == command.Result.CommitAfter || receipts.Length != FluidReceiptLimit ||
                        receipts[0].ReceiptOrder <= expected.ReceiptOrder)
                        throw new InvalidDataException("The recovery save is missing checkout economy evidence.");
                }
                else VerifySavedCheckoutPayment(expected, saved);
            }
            else if (receipts.Any(value => value.Id == command.Result.ReceiptId))
            {
                throw new InvalidDataException("The no-cart swap unexpectedly changed paid receipt history.");
            }
            else if (state.Commit == command.Result.CommitAfter)
            {
                VerifyCheckoutReceiptWindow(db, command);
            }

            if (state.Commit != command.Result.CommitAfter) return;
            if (db.Scalar("PRAGMA user_version") == SelectedSchema8Version.ToString(CultureInfo.InvariantCulture))
                VerifyCheckoutGarage(db, command, requireCoreWitnesses: false);
            VerifyCheckoutCommittedRows(db, command);
        }

        static void VerifySavedCheckoutPayment(TypedCheckoutWriteCommand command, SqliteEconomyReceipt saved)
        {
            var expected = command.CreateEconomyReceipt(CheckoutReceiptIntentCodec.Decode(
                TypedCheckoutReceiptRecords.Body(command.Intent.IntentRecord)));
            VerifySavedCheckoutPayment(expected, saved);
        }

        static void VerifySavedCheckoutPayment(SqliteEconomyReceipt expected, SqliteEconomyReceipt saved)
        {
            if (saved == null || !CheckoutRowsEqual(expected.AsStateRecord(), saved.AsStateRecord()) ||
                !expected.DisposedIds().SequenceEqual(saved.DisposedIds(), StringComparer.Ordinal) ||
                !expected.RetainedIds().SequenceEqual(saved.RetainedIds(), StringComparer.Ordinal))
                throw new InvalidDataException("Checkout paid receipt or its asset identities do not match the prepared payment.");
        }

        static void VerifyCheckoutCommittedRows(SqliteNative db, TypedCheckoutWriteCommand command)
        {
            VerifyPreparedSwapRetainedEngine(db, command.Result.Swap);
            var expectedEconomy = command.CaptureEconomyAfter();
            VerifyCheckoutRow(db, expectedEconomy, ReadCheckoutEconomy(db), true);
            foreach (var delta in command.Rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.After);
        }

        static void VerifyCheckoutGarage(SqliteNative db, TypedCheckoutWriteCommand command, bool requireCoreWitnesses)
        {
            string carId = command.Result.CarId;
            if (ReadScopedGarageSelection(db) != carId)
                throw new InvalidDataException("The durable selected car changed after checkout review.");

            var carIds = command.GarageCores.Where(row => row.TableName == TypedGarageRecords.CarTable)
                .Select(row => row.RecordKey).ToHashSet(StringComparer.Ordinal);
            var engineIds = command.GarageCores.Where(row => row.TableName == TypedGarageRecords.EngineTable)
                .Select(row => row.RecordKey).ToHashSet(StringComparer.Ordinal);
            var swap = command.Result.Swap;
            if (requireCoreWitnesses && (!carIds.Contains(carId) || swap != null &&
                (!carIds.Contains(swap.TargetCarId) || !engineIds.Contains(swap.EngineId) ||
                 swap.ExpectedOutgoingEngineId != null && !engineIds.Contains(swap.ExpectedOutgoingEngineId))))
                throw new InvalidDataException("Checkout lacks reviewed typed garage cores. Review the cart again.");

            foreach (var expected in command.GarageCores)
            {
                bool car = expected.TableName == TypedGarageRecords.CarTable;
                var current = ReadScopedGarageCore(db, expected.TableName, expected.RecordKey, car ? "car" : "engine");
                if (!CheckoutRowsEqual(expected, current))
                    throw new InvalidDataException("The authenticated checkout car or engine core changed after review.");
            }
            carIds.Add(carId);
            if (swap != null)
            {
                carIds.Add(swap.TargetCarId);
                ReadScopedGarageCore(db, TypedGarageRecords.EngineTable, swap.EngineId, "engine");
                if (swap.ExpectedOutgoingEngineId != null)
                    ReadScopedGarageCore(db, TypedGarageRecords.EngineTable, swap.ExpectedOutgoingEngineId, "engine");
            }
            foreach (string id in carIds)
            {
                var core = ReadScopedGarageCore(db, TypedGarageRecords.CarTable, id, "car");
                var link = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.CarLinkTable, id);
                if (link == null) throw new InvalidDataException("A checkout car has no durable engine link.");
                VerifyCheckoutRow(db, link, link, true);
                if (!string.IsNullOrEmpty(link.Fields().Single(field => field.Name == "engine_assembly_id").TextValue))
                    VerifyCheckoutMountedGarageEngine(db, id, core.ReadText("definition_id"), link);
            }
        }

        static void VerifySchema8CheckoutInputs(SqliteNative db, TypedCheckoutWriteCommand command)
        {
            VerifyCheckoutGarage(db, command, requireCoreWitnesses: true);
            foreach (var delta in command.Rows)
                if (delta.Before == null && (delta.Key.TableName == "part_hardware" || delta.Key.TableName == "part_members"))
                    VerifyCheckoutIndependentIdentity(db, delta.Key.RecordKey);
        }

        static void VerifyCheckoutIndependentIdentity(SqliteNative db, string id)
        {
            if (db.Scalar("SELECT 1 FROM owned_car_core WHERE chassis_id=? " +
                "UNION ALL SELECT 1 FROM market_offer_keys WHERE offer_kind IN (0,1) AND offer_id=? " +
                "UNION ALL SELECT 1 FROM prepared_engine_offers WHERE assembly_instance_id=? " +
                "UNION ALL SELECT 1 FROM seller_part_hardware WHERE part_id=? " +
                "UNION ALL SELECT 1 FROM seller_part_members WHERE member_id=? LIMIT 1", id, id, id, id, id) != null)
                throw new InvalidDataException("Checkout acquisition identity already belongs to the garage or dealer stock.");
        }

        static TypedStateRecord VerifyCheckoutMountedGarageEngine(SqliteNative db, string carId, string model, TypedStateRecord link)
        {
            string engineId = link.ReadText("engine_assembly_id");
            var engine = ReadScopedGarageCore(db, TypedGarageRecords.EngineTable, engineId, "engine");
            var placement = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.EnginePlacementTable, engineId);
            if (engine.ReadText("definition_id") != model || placement == null ||
                placement.Fields().Single(field => field.Name == "parent_vehicle_id").TextValue != carId)
                throw new InvalidDataException("Checkout engine model or reciprocal mount differs from the selected chassis.");
            VerifyCheckoutRow(db, placement, placement, true);
            return engine;
        }

        static void VerifyPreparedSwapRetainedEngine(SqliteNative db, CheckoutEngineSwap swap)
        {
            if (swap?.OutgoingEngineId == null) return;
            var row = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.EnginePlacementTable, swap.OutgoingEngineId);
            if (row == null || !string.IsNullOrEmpty(row.Fields().Single(field => field.Name == "parent_vehicle_id").TextValue))
                throw new InvalidDataException("Prepared engine swap did not retain the outgoing engine in storage.");
            VerifyCheckoutRow(db, row, row, true);
        }

        static TypedStateRecord ReadVerifiedCheckoutAbsence(SqliteNative db, TypedCheckoutWriteCommand command, long commit)
        {
            long ledger = VerifyMigrationClock(db, "ledger_revision", true);
            var fence = command.Intent.Versions;
            // An advanced owner can have aged its economy receipt out of the bounded window.
            // A stale primary can predate the operation. Only the original baseline proves absence here.
            if (commit != fence.ExpectedStorageCommit || ledger != fence.ExpectedLedgerRevision)
                throw new InvalidDataException("Checkout receipt absence requires the original durable baseline.");
            if (VerifyMigrationClock(db, "content_revision", true) != fence.ExpectedContentVersion ||
                Meta(db, "physics_identity") != command.Intent.PhysicsIdentity ||
                Meta(db, "profile_contract") != MechanicsOwnership.SaveVersion.ToString(CultureInfo.InvariantCulture) ||
                db.Scalar("SELECT 1 FROM owners WHERE id=? AND kind='car'", command.Result.CarId) == null ||
                db.Scalar("SELECT 1 FROM pending_checkpoints LIMIT 1") != null)
                throw new InvalidDataException("Checkout receipt absence requires the original selected owner and a clean checkpoint.");
            if (db.Scalar("SELECT 1 FROM economy_receipts WHERE id=? LIMIT 1", command.Result.ReceiptId) != null)
                throw new InvalidDataException("Checkout receipt is missing but its economy debit evidence remains.");
            TypedStateRecord economy = ReadCheckoutEconomy(db);
            VerifyCheckoutRow(db, command.ExpectedEconomy, economy, true);
            return economy;
        }

        internal static TypedCheckoutWriteOutcome ReconcileCheckout(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
        {
            if (binding == null || command == null || !command.ExpectedBinding.Matches(binding))
                return CheckoutWriteFailure(TypedCheckoutCommitStatus.Rejected, "Selected checkout binding does not match the command.");
            try
            {
                lock (gate)
                {
                    string path = binding.CanonicalPath;
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, "Selected checkout primary is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    long initialFloor = ResetFloor(path);
                    using var db = new SqliteNative(path, true);
                    db.Exec("BEGIN DEFERRED");
                    try
                    {
                        int schema = VerifyCheckoutSchema(db, path);
                        long generation = VerifyMigrationClock(db, "reset_generation", true);
                        long commit = VerifyMigrationClock(db, "commit_id", true);
                        if (generation != binding.ResetGeneration || generation < initialFloor)
                            throw new InvalidDataException("Checkout primary is behind the selected reset generation.");
                        var observed = TypedCheckoutReceiptStorage.ReadCanonical(db, command.Intent);
                        VerifyCheckoutReceiptFence(db, observed, commit);
                        TypedCheckoutWriteOutcome outcome;
                        switch (observed.Status)
                        {
                            case CheckoutReceiptStatus.Replayed:
                                VerifySchema8CheckoutReplay(db, command, observed, commit, schema);
                                outcome = CheckoutReplayOutcome(observed, commit);
                                break;
                            case CheckoutReceiptStatus.Conflict:
                                outcome = CheckoutWriteFailure(TypedCheckoutCommitStatus.IntentMismatch, observed.Error);
                                break;
                            case CheckoutReceiptStatus.Absent:
                                ReadVerifiedCheckoutAbsence(db, command, commit);
                                bool unchanged = true;
                                try
                                {
                                    if (schema == SelectedSchema8Version) VerifySchema8CheckoutInputs(db, command);
                                    VerifyCheckoutRows(db, command.Rows);
                                    VerifyCheckoutCommerce(db, command);
                                    VerifyCheckoutReceiptWindow(db, command);
                                }
                                catch (InvalidDataException) { unchanged = false; }
                                outcome = new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.NotCommitted, null,
                                    "No checkout receipt exists in the authenticated primary.", commit, ownerUnchanged: unchanged);
                                break;
                            default:
                                outcome = CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, observed.Error);
                                break;
                        }
                        if (generation < ResetFloor(path))
                            throw new InvalidDataException("Checkout reconciliation was fenced by a newer reset.");
                        db.Exec("COMMIT");
                        return outcome;
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return CheckoutWriteFailure(TypedCheckoutCommitStatus.OutcomeUnknown, error.Message); }
        }

        static readonly string[] CheckoutHoldTables = { "parts_cart_hold", "parts_cart_lines", "parts_cart_positions", "parts_cart_supply" };

        static void VerifyCheckoutCommerce(SqliteNative db, TypedCheckoutWriteCommand command)
        {
            bool hasHold = db.Scalar("SELECT 1 FROM parts_cart_hold WHERE singleton=1") != null;
            var header = command.Rows.SingleOrDefault(delta => delta.Key.TableName == TypedCartHoldRecords.HeaderTable);
            bool keepsHold = header == null ? hasHold : header.After != null;
            var disposition = keepsHold ? CheckoutReceiptHoldDisposition.Retained :
                hasHold ? CheckoutReceiptHoldDisposition.Released : CheckoutReceiptHoldDisposition.None;
            if (disposition != command.Result.HoldDisposition)
                throw new InvalidDataException("Checkout disposition disagrees with the durable reservation.");
            var expectedDebits = new Dictionary<(long Generation, long Order), long>();
            if (command.StockAllocations.Count != 0)
            {
                long epoch = long.Parse(db.Scalar("SELECT market_generation FROM parts_commerce_epoch WHERE singleton=1"), CultureInfo.InvariantCulture);
                foreach (var allocation in command.StockAllocations)
                {
                    var alias = allocation.Alias;
                    if (alias == null) continue;
                    VerifyCheckoutRow(db, alias, Schema4CheckoutTables.ReadScopedRow(db, alias), true);
                    var key = (alias.ReadInt64("market_generation"), alias.ReadInt64("stock_order"));
                    if (key.Item1 != epoch) throw new InvalidDataException("Checkout stock allocation targets a stale epoch.");
                    long debit = (long)command.Result.Lines[allocation.LineIndex].LocalUnits + allocation.CurrentGenerationHeldUnits;
                    if (debit == 0) continue;
                    expectedDebits.TryGetValue(key, out long prior);
                    expectedDebits[key] = checked(prior + debit);
                }
            }
            foreach (var delta in command.Rows)
            {
                if (CheckoutRowsEqual(delta.Before, delta.After)) continue;
                if (delta.Key.TableName == "owners" || delta.Key.TableName == "parts_commerce_epoch" || delta.Key.TableName == "new_part_aliases" ||
                    Schema4CheckoutTables.IsVehiclePurchaseTable(delta.Key.TableName))
                    throw new InvalidDataException("Checkout cannot change owner roots, market epochs or stock aliases.");
                if (delta.Key.TableName == "new_part_stock")
                {
                    var key = (delta.Key.ReadInt64("market_generation"), delta.Key.ReadInt64("stock_order"));
                    if (delta.Before == null || delta.After == null || !expectedDebits.TryGetValue(key, out long expectedDebit) ||
                        delta.Before.ReadInt64("initial_units") != delta.After.ReadInt64("initial_units") ||
                        delta.Before.ReadInt64("delivery_percent") != delta.After.ReadInt64("delivery_percent") ||
                        delta.Before.ReadInt64("discovered") != delta.After.ReadInt64("discovered") ||
                        checked(delta.Before.ReadInt64("units") - delta.After.ReadInt64("units")) != expectedDebit)
                        throw new InvalidDataException("Checkout stock change is outside the accepted products and supply policy.");
                    expectedDebits.Remove(key);
                }
            }
            if (expectedDebits.Count != 0)
                throw new InvalidDataException("Checkout stock debit disagrees with its supply receipt.");
        }

        static bool VerifyCheckoutHoldState(SqliteNative db, IReadOnlyList<TypedStateRecord> holdRows = null)
            => VerifyCheckoutHoldState(db, holdRows, out _);

        static bool VerifyCheckoutHoldState(SqliteNative db, IReadOnlyList<TypedStateRecord> holdRows, out CartReservationState hold)
        {
            hold = null;
            holdRows ??= ReadCartHoldRows(db);
            if (holdRows.Count == 0) return false;
            var epoch = Schema4CheckoutTables.ReadScopedGroup(db, "parts_commerce_epoch", ("singleton", 1L)).Single();
            VerifyCheckoutRow(db, epoch, epoch, true);
            var generation = checked((int)epoch.ReadInt64("market_generation"));
            var completedRuns = checked((int)epoch.ReadInt64("completed_runs"));
            hold = TypedCartHoldRecords.Restore(holdRows, generation, completedRuns);
            foreach (var row in holdRows) VerifyCheckoutRow(db, row, row, true);
            bool active = completedRuns <= hold.expiresRun;
            if (active && db.Scalar("SELECT 1 FROM parts_cart_supply h " +
                "JOIN new_part_aliases a ON a.market_generation=h.market_generation AND a.definition_id=h.definition_id " +
                "JOIN new_part_stock s ON s.market_generation=a.market_generation AND s.stock_order=a.stock_order " +
                "WHERE h.singleton=1 AND h.market_generation=? GROUP BY s.stock_order HAVING SUM(h.units)>s.units LIMIT 1", (long)generation) != null)
                throw new InvalidDataException("Checkout would leave a reservation beyond its current stock.");
            return active;
        }

        static bool CheckoutRowsEqual(TypedStateRecord before, TypedStateRecord after)
            => ReferenceEquals(before, after) || before != null && after != null &&
                before.CanonicalBytes().AsSpan().SequenceEqual(after.CanonicalBytes());

        static void VerifyCheckoutRows(SqliteNative db, IReadOnlyList<CheckoutRowDelta> rows)
        {
            foreach (var delta in rows)
                VerifyCheckoutRow(db, delta.Key, Schema4CheckoutTables.ReadScopedRow(db, delta.Key),
                    Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.Before);
        }

        static void VerifyCheckoutRow(SqliteNative db, TypedStateRecord expected, TypedStateRecord actual, bool authenticated)
            => VerifyCheckoutRow(db, expected, actual, authenticated, expected);

        static void VerifyCheckoutRow(SqliteNative db, TypedStateRecord key, TypedStateRecord actual,
            bool authenticated, TypedStateRecord expected)
        {
            if (!CheckoutRowsEqual(expected, actual))
                throw new InvalidDataException("Checkout dependency changed: " + key.TableName + ".");
            if (authenticated && db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family=? AND record_key=?",
                key.TableName, key.RecordKey) != actual?.HashHex())
                throw new InvalidDataException("Checkout dependency integrity changed: " + key.TableName + ".");
        }

        static TypedStateRecord ReadCheckoutEconomy(SqliteNative db)
        {
            var rows = db.Query("SELECT singleton,cash,revision,last_economy_utc_ticks FROM profile_economy WHERE singleton=1");
            if (rows.Count != 1) throw new InvalidDataException("Checkout economy singleton is missing.");
            return CreateTypedRecord(SqliteEconomyState.Table, rows[0]);
        }

        static void VerifyCheckoutReceiptWindow(SqliteNative db, TypedCheckoutWriteCommand command)
            => VerifyCheckoutReceiptWindow(db, command.ReceiptCount, command.OldestReceiptId,
                command.LatestReceiptOrder, command.Result.ReceiptId);

        static void VerifyCheckoutReceiptWindow(SqliteNative db, int count, string oldestId, long latestOrder, string incomingId)
        {
            var rows = db.Query("SELECT id,receipt_order FROM economy_receipts ORDER BY receipt_order LIMIT 257");
            if (rows.Count != count || (rows.Count == 0 ? null : rows[0][0]) != oldestId ||
                (rows.Count == 0 ? -1L : long.Parse(rows[rows.Count - 1][1], CultureInfo.InvariantCulture)) != latestOrder ||
                rows.Any(row => row[0] == incomingId))
                throw new InvalidDataException("Checkout economy receipt window changed.");
        }

        static byte[] ReadCheckoutAggregate(SqliteNative db)
        {
            if (Meta(db, "digest_algorithm") != "xor-sha256-records-v2")
                throw new InvalidDataException("Unsupported checkout integrity aggregate.");
            string text = Meta(db, "records_digest");
            byte[] value = FromHex(text);
            if (Hex(value) != text) throw new InvalidDataException("Noncanonical checkout integrity aggregate.");
            return value;
        }

        static void ApplyCheckoutIntegrity(SqliteNative db, IReadOnlyList<CheckoutRowDelta> rows, byte[] aggregate)
        {
            foreach (var delta in rows)
            {
                if (!CheckoutRowsEqual(delta.After, Schema4CheckoutTables.ReadScopedRow(db, delta.Key)))
                    throw new InvalidDataException("Persisted checkout row differs from the prepared effect.");
                if (Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName) && !CheckoutRowsEqual(delta.Before, delta.After))
                    ReplaceCheckoutIntegrity(db, delta.Before, delta.After, aggregate);
            }
        }

        static void ReplaceCheckoutIntegrity(SqliteNative db, TypedStateRecord before, TypedStateRecord after, byte[] aggregate)
        {
            if (before != null) Xor(aggregate, before.HashBytes());
            if (after != null)
            {
                Xor(aggregate, after.HashBytes());
                using var write = db.Prepare("INSERT INTO record_integrity(family,record_key,row_hash_hex) VALUES(?,?,?) " +
                    "ON CONFLICT(family,record_key) DO UPDATE SET row_hash_hex=excluded.row_hash_hex");
                write.Execute(after.TableName, after.RecordKey, after.HashHex());
            }
            else
            {
                using var remove = db.Prepare("DELETE FROM record_integrity WHERE family=? AND record_key=?");
                remove.Execute(before.TableName, before.RecordKey);
            }
        }

        static void EvictCheckoutEconomyReceipt(SqliteNative db, string id, byte[] aggregate)
        {
            var parentRows = db.Query("SELECT " + string.Join(",", TableColumns(SqliteEconomyReceipt.Table)) + " FROM economy_receipts WHERE id=?", id);
            if (parentRows.Count != 1) throw new InvalidDataException("Checkout eviction receipt is missing.");
            var parent = CreateTypedRecord(SqliteEconomyReceipt.Table, parentRows[0]);
            var items = db.Query("SELECT receipt_id,item_kind,item_order,item_id FROM economy_receipt_items WHERE receipt_id=?", id)
                .Select(row => CreateTypedRecord("economy_receipt_items", row)).ToArray();
            VerifyCheckoutRow(db, parent, parent, true);
            foreach (var item in items) VerifyCheckoutRow(db, item, item, true);
            using var delete = db.Prepare("DELETE FROM economy_receipts WHERE id=?");
            delete.Execute(id); // The foreign key deletes the already authenticated item rows.
            foreach (var item in items) ReplaceCheckoutIntegrity(db, item, null, aggregate);
            ReplaceCheckoutIntegrity(db, parent, null, aggregate);
        }

        static void InsertCheckoutEconomyReceipt(SqliteNative db, SqliteEconomyReceipt receipt, byte[] aggregate)
        {
            var rows = new[] { receipt.AsStateRecord() }.Concat(receipt.ItemStateRecords()).ToArray();
            foreach (var row in rows) VerifyCheckoutRow(db, row, null, true, null);
            InsertTypedRecords(db, rows);
            foreach (var row in rows) ReplaceCheckoutIntegrity(db, null, row, aggregate);
        }

        static void VerifyCheckoutProjections(SqliteNative db, IReadOnlyList<CheckoutRowDelta> rows, string retiredEngineId = null)
        {
            var changed = rows.Where(delta => !CheckoutRowsEqual(delta.Before, delta.After));
            var parts = new HashSet<string>(StringComparer.Ordinal);
            var members = new HashSet<string>(StringComparer.Ordinal);
            var slots = new HashSet<(string Owner, string Slot)>();
            var engines = new HashSet<string>(StringComparer.Ordinal);
            var cars = new HashSet<string>(StringComparer.Ordinal);
            void Add(HashSet<string> set, TypedStateRecord row, string name)
            {
                var field = row?.Fields().Single(value => value.Name == name);
                if (field != null && field.Kind == TypedStateValueKind.Text && !string.IsNullOrEmpty(field.TextValue))
                    set.Add(field.TextValue);
            }
            foreach (var delta in changed)
            {
                var row = delta.Key;
                switch (row.TableName)
                {
                    case "part_hardware":
                    case "part_conditions": parts.Add(row.ReadText("part_id")); break;
                    case "part_members":
                        members.Add(row.ReadText("member_id"));
                        Add(parts, delta.Before, "part_id"); Add(parts, delta.After, "part_id"); break;
                    case "loose_part_units": members.Add(row.ReadText("member_id")); break;
                    case "parts_dealer_listings":
                        Add(parts, delta.Before, "part_id"); Add(parts, delta.After, "part_id");
                        Add(members, delta.Before, "member_id"); Add(members, delta.After, "member_id"); break;
                    case "components": parts.Add(row.ReadText("id")); break;
                    case "owner_slot_bindings":
                    case "installed_slots":
                        slots.Add((row.ReadText("owner_id"), row.ReadText("slot")));
                        Add(parts, delta.Before, "part_id"); Add(parts, delta.After, "part_id"); break;
                    case "engine_placements":
                        engines.Add(row.ReadText("engine_id"));
                        Add(cars, delta.Before, "parent_vehicle_id"); Add(cars, delta.After, "parent_vehicle_id"); break;
                    case "car_engine_links":
                        cars.Add(row.ReadText("car_id"));
                        Add(engines, delta.Before, "engine_assembly_id"); Add(engines, delta.After, "engine_assembly_id"); break;
                    case TypedActiveTuneRecord.Table:
                        string tuneOwner = row.ReadText("owner_id");
                        if ((delta.After != null || tuneOwner != retiredEngineId) &&
                            db.Scalar("SELECT 1 FROM owners WHERE id=? AND kind IN ('car','engine')", tuneOwner) == null)
                            throw new InvalidDataException("Checkout tune refers to an invalid owner.");
                        break;
                    case "fluid_states":
                        var owners = row.ReadText("owner_kind") == "car" ? cars : engines;
                        owners.Add(row.ReadText("owner_id"));
                        break;
                }
            }
            foreach (string car in cars)
            {
                var links = db.Query("SELECT engine_assembly_id FROM car_engine_links WHERE car_id=?", car);
                if (links.Count != 1 || db.Scalar("SELECT kind FROM owners WHERE id=?", car) != "car" ||
                    db.Scalar("SELECT 1 FROM fluid_states WHERE owner_kind='car' AND owner_id=?", car) == null ||
                    !string.IsNullOrEmpty(links[0][0]) && db.Scalar("SELECT parent_vehicle_id FROM engine_placements WHERE engine_id=?", links[0][0]) != car)
                    throw new InvalidDataException("Checkout car engine link or fluid owner is incomplete.");
            }
            foreach (string engine in engines)
            {
                if (engine == retiredEngineId) continue;
                var placements = db.Query("SELECT parent_vehicle_id FROM engine_placements WHERE engine_id=?", engine);
                if (placements.Count != 1 || db.Scalar("SELECT kind FROM owners WHERE id=?", engine) != "engine")
                    throw new InvalidDataException("Checkout engine placement or owner is missing.");
                string parent = placements[0][0];
                bool attached = !string.IsNullOrEmpty(parent);
                bool hasFluid = db.Scalar("SELECT 1 FROM fluid_states WHERE owner_kind='engine' AND owner_id=?", engine) != null;
                if (hasFluid == attached ||
                    attached && db.Scalar("SELECT engine_assembly_id FROM car_engine_links WHERE car_id=?", parent) != engine)
                    throw new InvalidDataException("Checkout engine placement or fluid owner is incomplete.");
                foreach (var owned in db.Query("SELECT id FROM components WHERE owner_id=?", engine)) parts.Add(owned[0]);
            }
            foreach (string id in parts)
            {
                var hardware = Schema4CheckoutTables.ReadScopedPart(db, id, out long? order);
                VerifyCheckoutPartListing(db, id, hardware, order);
                var active = order.HasValue ? hardware : null;
                var expected = new List<string[]>();
                if (active != null) expected.Add(new[] { active.definitionId, string.IsNullOrEmpty(active.ownerId) ? null : active.ownerId,
                    ((int)active.location).ToString(CultureInfo.InvariantCulture) });
                var projection = db.Query("SELECT definition_id,owner_id,location FROM components WHERE id=?", id);
                if (!RowsEqual(expected, projection))
                    throw new InvalidDataException("Checkout component projection differs from part ownership.");
                var bindings = db.Query("SELECT owner_id,slot FROM owner_slot_bindings WHERE part_id=?", id);
                var fitted = db.Query("SELECT owner_id,slot FROM installed_slots WHERE part_id=?", id);
                bool needsBinding = active != null && active.location != PartLocation.Inventory;
                if (!RowsEqual(bindings, fitted) || bindings.Count != (needsBinding ? 1 : 0))
                    throw new InvalidDataException("Checkout fitted ownership is missing its declared binding.");
                if (needsBinding)
                {
                    bool assembly = active.location == PartLocation.Assembly;
                    string kind = assembly ? "engine" : "car";
                    string owner = active.ownerId;
                    if (db.Scalar("SELECT kind FROM owners WHERE id=?", owner) != kind)
                        throw new InvalidDataException("Checkout part refers to the wrong owner kind.");
                    if (assembly)
                    {
                        string parent = db.Scalar("SELECT parent_vehicle_id FROM engine_placements WHERE engine_id=?", owner);
                        if (!string.IsNullOrEmpty(parent)) owner = parent;
                    }
                    if (bindings[0][0] != owner || bindings[0][1] != active.slot)
                        throw new InvalidDataException("Checkout slot differs from its part hardware binding.");
                }
            }
            foreach (string member in members) VerifyCheckoutLooseMember(db, member);
            foreach (var key in slots)
            {
                var binding = db.Scalar("SELECT part_id FROM owner_slot_bindings WHERE owner_id=? AND slot=?", key.Owner, key.Slot);
                var projection = db.Scalar("SELECT part_id FROM installed_slots WHERE owner_id=? AND slot=?", key.Owner, key.Slot);
                if (binding != projection)
                    throw new InvalidDataException("Checkout installation projection differs from slot authority.");
            }
            foreach (string owner in slots.Select(key => key.Owner).Distinct(StringComparer.Ordinal))
                if (db.Scalar("SELECT CASE WHEN COUNT(*)=0 OR (MIN(binding_order)=0 AND MAX(binding_order)=COUNT(*)-1) " +
                    "THEN 1 ELSE 0 END FROM owner_slot_bindings WHERE owner_id=?", owner) != "1")
                    throw new InvalidDataException("Checkout slot orders must be dense for an affected owner.");
        }

        static void VerifyCheckoutPartListing(SqliteNative db, string id, PartInstance hardware, long? ownedOrder)
        {
            var listing = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.DealerTable, id);
            if (hardware != null && !ownedOrder.HasValue)
            {
                if (listing == null) throw new InvalidDataException("Checkout dealer hardware is missing its listing.");
                TypedPartInventoryRecords.RestoreDealer(listing, hardware, null, null, null, out _);
            }
            else if (listing != null && (hardware != null || listing.Fields().Any(field =>
                field.Name == "part_id" && field.Kind != TypedStateValueKind.Null)))
                throw new InvalidDataException("Checkout dealer listing has no unowned hardware.");
        }

        static void VerifyCheckoutLooseMember(SqliteNative db, string id)
        {
            var member = Schema4CheckoutTables.ReadScopedTextKey(db, "part_members", id);
            var wrapper = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.LooseTable, id);
            var listing = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.DealerTable, id);
            bool attached = member != null && member.Fields().Any(field =>
                field.Name == "part_id" && field.Kind != TypedStateValueKind.Null);
            if (member == null || attached)
            {
                if (wrapper != null || listing != null && listing.Fields().Any(field =>
                    field.Name == "member_id" && field.Kind != TypedStateValueKind.Null))
                    throw new InvalidDataException("Checkout loose unit requires an unparented member.");
                return;
            }
            if (wrapper == null) throw new InvalidDataException("Checkout detached member is missing its loose inventory wrapper.");
            var unit = TypedPartInventoryRecords.RestoreLoose(wrapper, member, out long? ownedOrder);
            if (ownedOrder.HasValue != (listing == null))
                throw new InvalidDataException("Checkout loose unit must belong to inventory or the dealer.");
            if (listing != null) TypedPartInventoryRecords.RestoreDealer(listing, null, null, unit, ownedOrder, out _);
        }

        static void VerifyCheckoutAssets(SqliteNative db, TypedCheckoutWriteCommand command)
        {
            var changed = command.Rows.Where(delta => !CheckoutRowsEqual(delta.Before, delta.After))
                .ToDictionary(delta => (delta.Key.TableName, delta.Key.RecordKey));
            static bool HasOwner(TypedStateRecord row, string column) =>
                row != null && row.Fields().Single(field => field.Name == column).Kind != TypedStateValueKind.Null;
            bool Acquired(string id)
            {
                if (changed.TryGetValue(("part_hardware", id), out var part) &&
                    HasOwner(part.After, "owned_order") && !HasOwner(part.Before, "owned_order")) return true;
                if (changed.TryGetValue(("loose_part_units", id), out var unit) &&
                    HasOwner(unit.After, "owned_order") && !HasOwner(unit.Before, "owned_order")) return true;
                return changed.TryGetValue(("part_members", id), out var member) &&
                    HasOwner(member.After, "part_id") && !HasOwner(member.Before, "part_id");
            }
            foreach (var line in command.Result.Lines)
            {
                if (line.Acquired.Any(id => !Acquired(id)))
                    throw new InvalidDataException("Checkout result lacks an affected-row acquisition.");
                foreach (string id in line.Acquired.Concat(line.Retained))
                    if (db.Scalar("SELECT EXISTS(SELECT 1 FROM components WHERE id=?1) OR " +
                        "EXISTS(SELECT 1 FROM loose_part_units WHERE member_id=?1 AND owned_order IS NOT NULL) OR " +
                        "EXISTS(SELECT 1 FROM part_members m JOIN part_hardware p ON p.part_id=m.part_id WHERE m.member_id=?1 AND p.owned_order IS NOT NULL) OR " +
                        "EXISTS(SELECT 1 FROM owners WHERE id=?1 AND kind='engine')", id) != "1")
                        throw new InvalidDataException("Checkout result identifies an asset that is not owned after purchase.");
                for (int i = 0; i < line.Disposed.Count; i++)
                {
                    string id = line.Disposed[i];
                    string root = line.Disposed[0];
                    if (i == 0 && (!changed.TryGetValue(("parts_dealer_listings", root), out var listing) ||
                        listing.Before != null || listing.After == null))
                        throw new InvalidDataException("Checkout sale lacks a new dealer listing.");
                    string exists = i == 0
                        ? db.Scalar("SELECT 1 FROM parts_dealer_listings WHERE listing_id=?", id)
                        : db.Scalar("SELECT 1 FROM part_members WHERE member_id=? AND part_id=?", id, root);
                    if (exists == null) throw new InvalidDataException("Checkout result identifies a missing dealer asset.");
                }
            }
        }
    }
}
