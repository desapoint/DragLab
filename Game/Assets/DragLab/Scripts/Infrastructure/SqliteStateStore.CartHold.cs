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
        internal static TypedCartHoldWriteOutcome CommitCartHold(TypedCartHoldWrite command)
        {
            if (command == null) return HoldFailure(TypedCartHoldWriteStatus.Stale, null, "Cart hold command is missing.");
            try
            {
                lock (gate)
                {
                    string path = command.ExpectedBinding.CanonicalPath;
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return HoldFailure(TypedCartHoldWriteStatus.Unknown, command.ExpectedOwner, "Selected cart hold database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, create: false);
                    db.Exec("BEGIN IMMEDIATE");
                    byte[] beforeAggregate = null;
                    TypedStateRecord[] beforeHold = Array.Empty<TypedStateRecord>();
                    string beforeDigest = null, nextDigest = null;
                    SqliteStateOwnerReceipt nextOwner = null;
                    bool verifiedOwner = false, verifiedBefore = false, committed = false;
                    try
                    {
                        FailureInjection?.Invoke("cart-hold:after-begin");
                        int schema = VerifyCheckoutSchema(db, path);
                        long generation = VerifyMigrationClock(db, "reset_generation", true);
                        long commit = VerifyMigrationClock(db, "commit_id", true);
                        long ledger = VerifyMigrationClock(db, "ledger_revision", true);
                        long content = VerifyMigrationClock(db, "content_revision", true);
                        string physics = Meta(db, "physics_identity");
                        ResolveResetIntent(path, generation, commit);
                        var observed = HoldOwner(generation, commit, ledger, content, physics);
                        if (!SameHoldOwner(observed, command.ExpectedOwner) || generation != command.ExpectedBinding.ResetGeneration ||
                            generation < ResetFloor(path))
                        {
                            db.Exec("ROLLBACK");
                            return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Stale, command.ExpectedOwner,
                                observed, "Selected cart hold owner changed.");
                        }
                        verifiedOwner = true;
                        VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId);
                        if (schema == SelectedSchema8Version) VerifyCartHoldGarage(db, command, requireReview: true);
                        var economy = ReadCheckoutEconomy(db);
                        VerifyCheckoutRow(db, economy, economy, true);
                        if (economy.ReadInt64("cash") != command.Cash || economy.ReadInt64("last_economy_utc_ticks") != command.LastEconomyTicks ||
                            economy.ReadInt64("revision") != ledger)
                            throw new HoldStaleException("Selected cash or economy clock changed.");

                        var epoch = Schema4CheckoutTables.ReadScopedGroup(db, "parts_commerce_epoch", ("singleton", 1L)).Single();
                        VerifyCheckoutRow(db, epoch, epoch, true);
                        if (epoch.ReadInt64("market_generation") != command.MarketGeneration ||
                            epoch.ReadInt64("completed_runs") != command.CompletedRuns)
                            throw new HoldStaleException("The cart commerce epoch changed.");

                        VerifyCartHoldStockDependencies(db, command.StockDependencies, command.MarketGeneration);
                        beforeHold = ReadCartHoldRows(db);
                        foreach (var row in beforeHold) VerifyCheckoutRow(db, row, row, true);
                        var beforeState = beforeHold.Length == 0 ? null : TypedCartHoldRecords.Restore(beforeHold,
                            command.MarketGeneration, command.CompletedRuns);
                        TypedCartHoldWrite.ValidateHoldRows(command.HoldRows, command.MarketGeneration,
                            command.CompletedRuns, command.CarId);
                        VerifyCartHoldUsedReferences(db, command.HoldRows, command.AvailableUsedIds);

                        beforeAggregate = ReadCheckoutAggregate(db);
                        beforeDigest = Hex(beforeAggregate);
                        var deltas = BuildCartHoldDeltas(db, beforeHold, command, beforeState, command.MarketGeneration);
                        verifiedBefore = true;
                        if (deltas.Count == 0)
                        {
                            VerifyCartHoldStockAvailability(db, command);
                            if (generation < ResetFloor(path)) throw new HoldStaleException("Cart hold review was fenced by a newer reset.");
                            db.Exec("ROLLBACK");
                            return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Committed,
                                command.ExpectedOwner, command.ExpectedOwner, null, beforeDigest, beforeDigest, beforeHold, command.HoldRows);
                        }

                        FailureInjection?.Invoke("cart-hold:after-verify");
                        Schema4CheckoutTables.ApplyScopedRows(db, deltas);
                        ApplyCheckoutIntegrity(db, deltas, beforeAggregate);
                        foreach (var delta in deltas)
                            if (!CheckoutRowsEqual(delta.After, Schema4CheckoutTables.ReadScopedRow(db, delta.Key)))
                                throw new InvalidDataException("Persisted cart hold row differs from its prepared effect.");
                        VerifyCartHoldStockAvailability(db, command);
                        FailureInjection?.Invoke("cart-hold:after-state-rows");

                        long nextCommit = checked(commit + 1), nextLedger = checked(ledger + 1);
                        var economyAfter = new SqliteEconomyState(command.Cash, nextLedger, command.LastEconomyTicks).AsStateRecord();
                        UpsertTypedRecord(db, economyAfter);
                        ReplaceCheckoutIntegrity(db, economy, economyAfter, beforeAggregate);
                        nextOwner = HoldOwner(generation, nextCommit, nextLedger, content, physics);
                        nextDigest = Hex(beforeAggregate);
                        SetMeta(db, "records_digest", nextDigest);
                        SetMeta(db, "commit_id", nextCommit.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", nextLedger.ToString(CultureInfo.InvariantCulture));
                        FailureInjection?.Invoke("cart-hold:before-commit");
                        if (generation < ResetFloor(path)) throw new HoldStaleException("Cart hold stage was fenced by a newer reset.");
                        db.Exec("COMMIT");
                        committed = true;
                        InvalidateRowsAfterTypedCommit(path, nextCommit);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("cart-hold:after-commit");
                        return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Committed,
                            command.ExpectedOwner, nextOwner, null, beforeDigest, nextDigest, beforeHold, command.HoldRows);
                    }
                    catch (Exception error)
                    {
                        if (db.IsInTransaction)
                        {
                            try { db.Exec("ROLLBACK"); }
                            catch { return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                                command.ExpectedOwner, nextOwner, error.Message, beforeDigest, nextDigest, beforeHold, command.HoldRows); }
                            if (error is HoldStaleException)
                                return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Stale, command.ExpectedOwner,
                                    verifiedOwner ? command.ExpectedOwner : null, error.Message, beforeDigest, nextDigest, beforeHold, command.HoldRows);
                            if (verifiedBefore && verifiedOwner && !committed && BeforeHoldStillExpected(path, command.ExpectedOwner, beforeDigest))
                                return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.RolledBack,
                                    command.ExpectedOwner, command.ExpectedOwner, error.Message, beforeDigest, beforeDigest, beforeHold, command.HoldRows);
                        }
                        return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown,
                            command.ExpectedOwner, nextOwner, error.Message, beforeDigest, nextDigest, beforeHold, command.HoldRows);
                    }
                }
            }
            catch (Exception error)
            {
                return HoldFailure(TypedCartHoldWriteStatus.Unknown, command.ExpectedOwner, error.Message);
            }
        }

        internal static TypedCartHoldWriteOutcome ReconcileCartHold(TypedCartHoldWrite command, TypedCartHoldWriteOutcome prior)
        {
            if (command == null || prior?.Status != TypedCartHoldWriteStatus.Unknown ||
                !SameHoldOwner(command.ExpectedOwner, prior.ExpectedOwner) ||
                prior.NextOwner != null && !HoldRowsEqual(command.HoldRows, prior.NextHoldRows))
                return HoldFailure(TypedCartHoldWriteStatus.Unknown, command?.ExpectedOwner, "Cart hold reconciliation proof is incomplete.");
            try
            {
                lock (gate)
                {
                    string path = command.ExpectedBinding.CanonicalPath;
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return UnknownCartHoldCheck(prior, "Selected cart hold database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, true, create: false);
                    db.Exec("BEGIN DEFERRED");
                    try
                    {
                        FailureInjection?.Invoke("cart-hold:reconcile");
                        int schema = VerifyCheckoutSchema(db, path);
                        VerifySelectedPrimaryRows(db, schema);
                        long generation = VerifyMigrationClock(db, "reset_generation", true);
                        long commit = VerifyMigrationClock(db, "commit_id", true);
                        long ledger = VerifyMigrationClock(db, "ledger_revision", true);
                        long content = VerifyMigrationClock(db, "content_revision", true);
                        var current = HoldOwner(generation, commit, ledger, content, Meta(db, "physics_identity"));
                        var rows = ReadCartHoldRows(db);
                        foreach (var row in rows) VerifyCheckoutRow(db, row, row, true);
                        string digest = Meta(db, "records_digest");
                        if (SameHoldOwner(current, prior.NextOwner) &&
                            current.CommitId != command.ExpectedOwner.CommitId &&
                            HoldRowsEqual(rows, prior.NextHoldRows) &&
                            SelectedHandoffDigestMatches(db, path, schema, current, digest, prior.NextDigest))
                        {
                            if (schema == SelectedSchema8Version) VerifyCartHoldGarage(db, command, requireReview: false);
                            return FinishHoldReconcile(db, new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Committed,
                                command.ExpectedOwner, current, null, prior.BeforeDigest, digest, prior.BeforeHoldRows, rows), path, generation, schema);
                        }
                        if (SameHoldOwner(current, command.ExpectedOwner))
                        {
                            if (HoldRowsEqual(rows, prior.BeforeHoldRows) &&
                                SelectedHandoffDigestMatches(db, path, schema, current, digest, prior.BeforeDigest) || prior.NextOwner == null &&
                                prior.BeforeDigest == null && OriginalCartHoldInputsMatch(db, command))
                            {
                                if (schema == SelectedSchema8Version) VerifyCartHoldGarage(db, command, requireReview: false);
                                return FinishHoldReconcile(db, new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.RolledBack,
                                    command.ExpectedOwner, current, prior.Error, digest, digest, rows, command.HoldRows), path, generation, schema);
                            }
                        }
                        db.Exec("COMMIT");
                        return new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Stale, command.ExpectedOwner,
                            current, "Selected owner advanced without the exact cart hold proof.");
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return UnknownCartHoldCheck(prior, error.Message); }
        }

        static TypedCartHoldWriteOutcome UnknownCartHoldCheck(TypedCartHoldWriteOutcome prior, string error)
            => new TypedCartHoldWriteOutcome(TypedCartHoldWriteStatus.Unknown, prior.ExpectedOwner, prior.NextOwner,
                error, prior.BeforeDigest, prior.NextDigest, prior.BeforeHoldRows, prior.NextHoldRows);

        static void VerifyCartHoldGarage(SqliteNative db, TypedCartHoldWrite command, bool requireReview)
        {
            string selected = ReadScopedGarageSelection(db);
            if (selected == null || command.SelectedCarId != null && selected != command.SelectedCarId ||
                requireReview && command.ReviewedCar == null)
                throw new HoldStaleException("The cart hold no longer matches the reviewed garage selection.");
            var core = ReadScopedGarageCore(db, TypedGarageRecords.CarTable, command.CarId, "car");
            if (command.ReviewedCar != null && !TypedGarageRecords.MatchesCartCore(core, command.ReviewedCar))
                throw new HoldStaleException("The cart hold car identity or fuel changed after review.");
            var link = Schema4CheckoutTables.ReadScopedTextKey(db, TypedOwnerPlacementRecords.CarLinkTable, command.CarId);
            if (link == null) throw new HoldStaleException("The cart hold car no longer has its durable engine link.");
            VerifyCheckoutRow(db, link, link, true);
            string engine = link.Fields().Single(field => field.Name == "engine_assembly_id").TextValue;
            if (command.ReviewedCar != null && (engine ?? "") != (command.ReviewedCar.EngineId ?? ""))
                throw new HoldStaleException("The mounted engine changed after cart hold review.");
            if (!string.IsNullOrEmpty(engine))
                VerifyCheckoutMountedGarageEngine(db, command.CarId, core.ReadText("definition_id"), link);
        }

        // The caller must have authenticated the current typed rows before using
        // the predecessor archive to explain a changed digest.
        static bool SelectedHandoffDigestMatches(SqliteNative db, string path, int schema, SqliteStateOwnerReceipt current,
            string digest, string expected)
        {
            if (digest == expected) return true;
            if (schema != SelectedSchema8Version || string.IsNullOrEmpty(expected)) return false;
            string archive = path + SelectedSchema7RollbackSuffix;
            if (!IsDatabase(archive) || !IsSelfContainedBackup(archive) || current.Generation < ResetFloor(path))
                return false;

            // A handoff changes the aggregate. Match the authenticated original
            // clock and digest, and prove that the migrated typed rows agree.
            using var predecessor = new SqliteNative(archive, true, create: false);
            predecessor.Exec("BEGIN DEFERRED");
            var owner = HoldOwner(VerifyMigrationClock(predecessor, "reset_generation", true),
                VerifyMigrationClock(predecessor, "commit_id", true), VerifyMigrationClock(predecessor, "ledger_revision", true),
                VerifyMigrationClock(predecessor, "content_revision", true), Meta(predecessor, "physics_identity"));
            if (!SameHoldOwner(owner, current) || Hex(ReadCheckoutAggregate(predecessor)) != expected) return false;
            ValidateSelectedLogicalContract(predecessor);
            VerifySelectedPrimaryRows(predecessor, SelectedSchema7Version);
            return SelectedHandoffRetainedRowsMatch(db, predecessor) && current.Generation >= ResetFloor(path);
        }

        static bool SelectedHandoffRetainedRowsMatch(SqliteNative db, SqliteNative predecessor)
        {
            const string integrity = "SELECT family,record_key,row_hash_hex FROM record_integrity WHERE family<>'legacy' ORDER BY family,record_key";
            return RowsEqual(predecessor.Query(integrity), db.Query(integrity)
                .Where(row => !Schema4CheckoutTables.IsVehiclePurchaseTable(row[0])).ToList());
        }

        static bool OriginalCartHoldInputsMatch(SqliteNative db, TypedCartHoldWrite command)
        {
            VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId);
            var economy = SqliteEconomyState.FromStateRecord(ReadCheckoutEconomy(db));
            if (economy.Cash != command.Cash || economy.Revision != command.ExpectedOwner.LedgerRevision ||
                economy.LastEconomyUtcTicks != command.LastEconomyTicks) return false;
            var epoch = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.EpochTable, ("singleton", 1L)).Single();
            if (epoch.ReadInt64("market_generation") != command.MarketGeneration || epoch.ReadInt64("completed_runs") != command.CompletedRuns)
                return false;
            VerifyCartHoldStockDependencies(db, command.StockDependencies, command.MarketGeneration);
            return true;
        }

        static TypedCartHoldWriteOutcome FinishHoldReconcile(SqliteNative db, TypedCartHoldWriteOutcome outcome,
            string path, long generation, int schema)
        {
            if (generation < ResetFloor(path)) throw new InvalidDataException("Cart hold reconciliation was fenced by reset.");
            db.Exec("COMMIT");
            if (outcome.Status == TypedCartHoldWriteStatus.Committed && outcome.NextOwner != null &&
                outcome.NextOwner.CommitId != outcome.ExpectedOwner.CommitId)
            {
                InvalidateRowsAfterTypedCommit(path, outcome.NextOwner.CommitId);
                ScheduleBackup(path, schema);
            }
            return outcome;
        }

        static List<CheckoutRowDelta> BuildCartHoldDeltas(SqliteNative db, TypedStateRecord[] beforeHold,
            TypedCartHoldWrite command, CartReservationState priorState, int currentGeneration)
        {
            var before = beforeHold.ToDictionary(row => (row.TableName, row.RecordKey));
            var after = command.HoldRows.ToDictionary(row => (row.TableName, row.RecordKey));
            var deltas = new List<CheckoutRowDelta>();
            foreach (var key in before.Keys.Union(after.Keys))
            {
                before.TryGetValue(key, out var oldRow);
                after.TryGetValue(key, out var newRow);
                if (!CheckoutRowsEqual(oldRow, newRow)) deltas.Add(new CheckoutRowDelta(oldRow, newRow));
            }

            if (priorState != null)
            {
                var released = new HashSet<string>(command.ReleasedUsedIds, StringComparer.Ordinal);
                var available = new HashSet<string>(command.AvailableUsedIds, StringComparer.Ordinal);
                string[] used = priorState.lines.Where(line => line.action == CartAction.BuyUsed &&
                    !string.IsNullOrWhiteSpace(line.assetId)).Select(line => line.assetId).Distinct(StringComparer.Ordinal).ToArray();
                var header = beforeHold.Single(row => row.TableName == TypedCartHoldRecords.HeaderTable);
                bool oldGeneration = header.ReadInt64("market_generation") < currentGeneration;
                foreach (string id in used)
                {
                    if (available.Contains(id) && !released.Contains(id)) continue;
                    var listing = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.DealerTable, id);
                    if (listing == null) continue;
                    if (!oldGeneration)
                        throw new HoldStaleException("A current-generation held dealer listing disappeared from the live owner.");
                    AddCartHoldDealerRelease(db, deltas, listing);
                }
            }
            var duplicate = deltas.GroupBy(delta => (delta.Key.TableName, delta.Key.RecordKey)).FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null) throw new InvalidDataException("Cart hold planner produced duplicate row deltas.");
            return deltas;
        }

        static void AddCartHoldDealerRelease(SqliteNative db, List<CheckoutRowDelta> deltas, TypedStateRecord listing)
        {
            void Add(TypedStateRecord row)
            {
                if (row == null || deltas.Any(delta => delta.Key.TableName == row.TableName && delta.Key.RecordKey == row.RecordKey)) return;
                VerifyCheckoutRow(db, row, row, Schema4CheckoutTables.TracksIntegrity(row.TableName));
                deltas.Add(new CheckoutRowDelta(row, null));
            }
            string id = listing.RecordKey;
            Add(listing);
            var partId = listing.Fields().Single(field => field.Name == "part_id").TextValue;
            if (partId != null)
            {
                var hardware = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartRecord.HardwareTable, id);
                var condition = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartRecord.ConditionTable, id);
                var members = Schema4CheckoutTables.ReadScopedGroup(db, TypedPartMemberRecord.Table, ("part_id", id));
                var part = TypedPartRecord.Restore(hardware, condition, members, out long? ownedOrder);
                TypedPartInventoryRecords.RestoreDealer(listing, part, ownedOrder, null, null, out _);
                if (Schema4CheckoutTables.ReadScopedTextKey(db, "components", id) != null)
                    throw new InvalidDataException("A released dealer part also belongs to owned inventory.");
                Add(hardware);
                Add(condition);
                foreach (var member in members) Add(member);
            }
            else
            {
                var member = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartMemberRecord.Table, id);
                var wrapper = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.LooseTable, id);
                var unit = TypedPartInventoryRecords.RestoreLoose(wrapper, member, out long? ownedOrder);
                TypedPartInventoryRecords.RestoreDealer(listing, null, null, unit, ownedOrder, out _);
                Add(member);
                Add(wrapper);
            }
        }

        static TypedStateRecord[] ReadCartHoldRows(SqliteNative db)
            => CheckoutHoldTables.SelectMany(table => Schema4CheckoutTables.ReadScopedGroup(db, table, ("singleton", 1L))).ToArray();

        static void VerifyCartHoldStockDependencies(SqliteNative db, IReadOnlyList<TypedStateRecord> dependencies, int generation)
        {
            var rows = dependencies.ToDictionary(row => (row.TableName, row.RecordKey));
            var stock = dependencies.Where(row => row.TableName == "new_part_stock").ToArray();
            foreach (var row in dependencies)
            {
                var actual = Schema4CheckoutTables.ReadScopedRow(db, row);
                VerifyCheckoutRow(db, row, actual, true);
                if (row.TableName == "new_part_stock" && row.ReadInt64("market_generation") != generation)
                    throw new HoldStaleException("Captured cart stock belongs to a different market generation.");
            }
            foreach (var shelf in stock)
            {
                var aliases = Schema4CheckoutTables.ReadScopedGroup(db, "new_part_aliases",
                    ("market_generation", shelf.ReadInt64("market_generation")), ("stock_order", shelf.ReadInt64("stock_order")));
                foreach (var alias in aliases)
                {
                    if (!rows.TryGetValue((alias.TableName, alias.RecordKey), out var captured) || !CheckoutRowsEqual(alias, captured))
                        throw new HoldStaleException("Captured cart stock is missing a shelf alias.");
                    VerifyCheckoutRow(db, alias, alias, true);
                }
                if (aliases.Length != rows.Values.Count(row => row.TableName == "new_part_aliases" &&
                    row.ReadInt64("market_generation") == shelf.ReadInt64("market_generation") &&
                    row.ReadInt64("stock_order") == shelf.ReadInt64("stock_order")))
                    throw new HoldStaleException("Captured cart stock has an incomplete alias set.");
            }
        }

        static void VerifyCartHoldUsedReferences(SqliteNative db, IReadOnlyList<TypedStateRecord> holdRows,
            IReadOnlyList<string> availableIds)
        {
            var available = new HashSet<string>(availableIds, StringComparer.Ordinal);
            foreach (var row in holdRows.Where(row => row.TableName == TypedCartHoldRecords.LinesTable &&
                row.ReadInt64("action") == (int)CartAction.BuyUsed))
            {
                string id = row.ReadText("asset_id");
                if (string.IsNullOrWhiteSpace(id) || !available.Contains(id))
                    throw new HoldStaleException("Prepared cart hold refers to a used listing absent from the live dealer.");
                var listing = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.DealerTable, id);
                if (listing == null) throw new HoldStaleException("Prepared cart hold refers to a missing durable dealer listing.");
                VerifyCheckoutRow(db, listing, listing, true);
            }
        }

        static void VerifyCartHoldStockAvailability(SqliteNative db, TypedCartHoldWrite command)
        {
            var currentSupply = command.HoldRows.Where(row => row.TableName == TypedCartHoldRecords.SupplyTable &&
                row.ReadInt64("market_generation") == command.MarketGeneration).ToArray();
            if (currentSupply.Length == 0) return;
            var stock = command.StockDependencies.Where(row => row.TableName == TypedMarketRecords.StockTable)
                .ToDictionary(row => checked((int)row.ReadInt64("stock_order")), row => row.ReadInt64("units"));
            var totals = new Dictionary<int, long>();
            foreach (var supply in currentSupply.GroupBy(row => row.ReadText("definition_id"), StringComparer.Ordinal))
            {
                if (!command.HeldStockOrders.TryGetValue(supply.Key, out int order) || !stock.TryGetValue(order, out long available))
                    throw new HoldStaleException("Prepared cart hold references missing current stock.");
                string exact = db.Scalar("SELECT stock_order FROM new_part_aliases WHERE market_generation=? AND definition_id=?",
                    (long)command.MarketGeneration, supply.Key);
                if (exact != null && exact != order.ToString(CultureInfo.InvariantCulture))
                    throw new HoldStaleException("Prepared cart hold identified a different stock source.");
                totals.TryGetValue(order, out long earlier);
                long held = checked(earlier + supply.Sum(row => row.ReadInt64("units")));
                if (held > available) throw new HoldStaleException("Prepared cart hold exceeds current stock.");
                totals[order] = held;
            }
        }

        static bool HoldRowsEqual(IReadOnlyList<TypedStateRecord> left, IReadOnlyList<TypedStateRecord> right)
        {
            if (left == null || right == null || left.Count != right.Count) return false;
            var rows = left.ToDictionary(row => (row.TableName, row.RecordKey));
            return right.All(row => rows.TryGetValue((row.TableName, row.RecordKey), out var other) && CheckoutRowsEqual(row, other));
        }

        static SqliteStateOwnerReceipt HoldOwner(long generation, long commit, long ledger, long content, string physics)
            => new SqliteStateOwnerReceipt(commit, generation, ledger, content, physics);

        static bool SameHoldOwner(SqliteStateOwnerReceipt left, SqliteStateOwnerReceipt right)
            => left != null && right != null && left.CommitId == right.CommitId && left.Generation == right.Generation &&
                left.LedgerRevision == right.LedgerRevision && left.ContentRevision == right.ContentRevision &&
                string.Equals(left.PhysicsIdentity, right.PhysicsIdentity, StringComparison.Ordinal);

        static bool BeforeHoldStillExpected(string path, SqliteStateOwnerReceipt expected, string digest)
        {
            try
            {
                using var db = new SqliteNative(path, true, create: false);
                db.Exec("BEGIN");
                VerifyCheckoutSchema(db, path);
                return SameHoldOwner(HoldOwner(VerifyMigrationClock(db, "reset_generation", true),
                    VerifyMigrationClock(db, "commit_id", true), VerifyMigrationClock(db, "ledger_revision", true),
                    VerifyMigrationClock(db, "content_revision", true), Meta(db, "physics_identity")), expected) &&
                    Meta(db, "records_digest") == digest && expected.Generation >= ResetFloor(path);
            }
            catch { return false; }
        }

        static TypedCartHoldWriteOutcome HoldFailure(TypedCartHoldWriteStatus status,
            SqliteStateOwnerReceipt expected, string error)
            => new TypedCartHoldWriteOutcome(status, expected, null, error);

        sealed class HoldStaleException : IOException
        {
            internal HoldStaleException(string message) : base(message) { }
        }
    }
}
