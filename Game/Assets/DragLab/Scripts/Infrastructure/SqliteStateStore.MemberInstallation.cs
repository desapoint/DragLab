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
        internal static TypedInventoryMoveOutcome CommitMemberInstallation(TypedMemberInstallationWrite command)
        {
            if (command == null) return MemberFailure(TypedInventoryMoveStatus.Stale, null, "Member installation command is missing.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path))
                        return MemberFailure(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, "Selected member installation database is unavailable.");
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, create: false);
                    db.Exec("BEGIN IMMEDIATE");
                    string beforeDigest = null, afterDigest = null;
                    SqliteStateOwnerReceipt next = null;
                    bool ownerVerified = false, baselineVerified = false, committed = false, rolledBack = false;
                    try
                    {
                        FailureInjection?.Invoke("member-install:after-begin");
                        int schema = VerifyCheckoutSchema(db, path);
                        var observed = ReadScopedWriteOwner(db);
                        long generation = observed.Generation;
                        ResolveResetIntent(path, generation, observed.CommitId);
                        if (generation == command.ExpectedBinding.ResetGeneration && generation >= ResetFloor(path) &&
                            HasExactMemberReceipt(db, command, schema, out bool predecessor))
                        {
                            var replay = ConfirmMemberReceipt(db, command, observed, null, schema, predecessor);
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            InvalidateRowsAfterTypedCommit(path, observed.CommitId);
                            ScheduleBackup(path, schema);
                            return replay;
                        }
                        if (!SameScopedWriteOwner(observed, command.ExpectedOwner) || generation != command.ExpectedBinding.ResetGeneration || generation < ResetFloor(path))
                        {
                            db.Exec("ROLLBACK");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, command.ExpectedOwner, observed, "Selected member installation owner changed.");
                        }
                        ownerVerified = true;
                        VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId, allowNoCar: command.CarId == null);
                        if (schema == SelectedSchema8Version)
                            VerifyScopedGarageWrite(db, command.CarId, command.DetachedEngineId, command.OwnerFacts, requireReview: true);
                        if (command.Purchase != null)
                            VerifyPurchasedMemberIdentity(db, command.Purchase.NewMemberId, schema);
                        var rows = WithDurableMemberOrders(db, command);
                        rows = WithMemberPurchaseStock(db, command, rows);
                        VerifyMemberInputs(db, command, rows);
                        var economy = ReadCheckoutEconomy(db);
                        var savedEconomy = VerifyMemberEconomy(db, command, economy, schema, observed.LedgerRevision, after: false);
                        byte[] aggregate = ReadCheckoutAggregate(db);
                        beforeDigest = Hex(aggregate);
                        if (MemberInstallationHoldConflict(db, command, rows) is string conflict)
                        {
                            db.Exec("ROLLBACK");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, command.ExpectedOwner, command.ExpectedOwner, conflict, beforeDigest, beforeDigest);
                        }
                        baselineVerified = true;
                        FailureInjection?.Invoke("member-install:after-verify");
                        Schema4CheckoutTables.ApplyScopedRows(db, rows);
                        ApplyCheckoutIntegrity(db, rows, aggregate);
                        VerifyMemberResult(db, command, rows);
                        FailureInjection?.Invoke("member-install:after-state-rows");

                        next = command.NextOwner;
                        long nextCommit = next.CommitId, nextLedger = next.LedgerRevision;
                        int nextCash = command.Purchase == null ? savedEconomy.Cash : command.Purchase.CashAfter;
                        var nextEconomy = new SqliteEconomyState(nextCash, nextLedger, savedEconomy.LastEconomyUtcTicks).AsStateRecord();
                        UpsertTypedRecord(db, nextEconomy);
                        ReplaceCheckoutIntegrity(db, economy, nextEconomy, aggregate);
                        var receipt = schema == SelectedSchema8Version ? command.Schema8OperationReceipt : command.OperationReceipt;
                        InsertTypedRecords(db, new[] { receipt });
                        ReplaceCheckoutIntegrity(db, null, receipt, aggregate);
                        afterDigest = Hex(aggregate);
                        SetMeta(db, "records_digest", afterDigest);
                        SetMeta(db, "commit_id", nextCommit.ToString(CultureInfo.InvariantCulture));
                        SetMeta(db, "ledger_revision", nextLedger.ToString(CultureInfo.InvariantCulture));
                        FailureInjection?.Invoke("member-install:before-commit");
                        VerifyScopedWriteResetFence(path, generation);
                        db.Exec("COMMIT");
                        committed = true;
                        InvalidateRowsAfterTypedCommit(path, nextCommit);
                        ScheduleBackup(path, schema);
                        FailureInjection?.Invoke("member-install:after-commit");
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

        internal static TypedInventoryMoveOutcome ReconcileMemberInstallation(TypedMemberInstallationWrite command, TypedInventoryMoveOutcome prior)
        {
            if (command == null || prior?.Status != TypedInventoryMoveStatus.Unknown || !SameScopedWriteOwner(command.ExpectedOwner, prior.ExpectedOwner))
                return MemberFailure(TypedInventoryMoveStatus.Unknown, command?.ExpectedOwner, "Member installation reconciliation proof is incomplete.");
            string path = command.ExpectedBinding.CanonicalPath;
            try
            {
                lock (gate)
                {
                    if (path != Primary(path) || migrations == null || !IsDatabase(path)) return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, prior.NextOwner, "Selected member installation database is unavailable.", prior.BeforeDigest, prior.AfterDigest);
                    RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                    using var db = new SqliteNative(path, true, create: false);
                    db.Exec("BEGIN DEFERRED");
                    try
                    {
                        FailureInjection?.Invoke("member-install:reconcile");
                        int schema = VerifyCheckoutSchema(db, path);
                        var current = ReadScopedWriteOwner(db);
                        long generation = current.Generation;
                        string digest = Meta(db, "records_digest");
                        if (generation != command.ExpectedBinding.ResetGeneration || generation < ResetFloor(path))
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Stale, command.ExpectedOwner, current, "Save generation changed during member installation.", prior.BeforeDigest, prior.AfterDigest);
                        if (HasExactMemberReceipt(db, command, schema, out bool predecessor))
                        {
                            var recovered = ConfirmMemberReceipt(db, command, current, prior, schema, predecessor);
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT"); InvalidateRowsAfterTypedCommit(path, current.CommitId); ScheduleBackup(path, schema); return recovered;
                        }
                        if (IsMemberBeforeState(db, command, current, digest, prior.BeforeDigest, schema))
                        {
                            VerifyScopedWriteResetFence(path, generation);
                            db.Exec("COMMIT");
                            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.RolledBack, command.ExpectedOwner, current, prior.Error, digest, digest);
                        }
                        db.Exec("COMMIT");
                        bool same = SameScopedWriteOwner(current, command.ExpectedOwner);
                        bool unchanged = same && prior.BeforeDigest != null && digest == prior.BeforeDigest;
                        return new TypedInventoryMoveOutcome(same ? (unchanged ? TypedInventoryMoveStatus.Stale : TypedInventoryMoveStatus.Unknown) : TypedInventoryMoveStatus.Stale,
                            command.ExpectedOwner, current, same ? (unchanged ? "Member installation baseline rows changed." : "Member installation state could not be proven.") : "Selected owner advanced without the exact member installation receipt.", prior.BeforeDigest, prior.AfterDigest);
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch (Exception error) { return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Unknown, command.ExpectedOwner, prior.NextOwner, error.Message, prior.BeforeDigest, prior.AfterDigest); }
        }

        internal static bool VerifyRecoveredMemberInstallation(TypedMemberInstallationWrite command,
            TypedInventoryMoveOutcome outcome, SqliteStateOwnerReceipt recovered)
        {
            if (command == null || outcome?.Status != TypedInventoryMoveStatus.Committed || recovered == null ||
                !SameScopedWriteOwner(outcome.ExpectedOwner, command.ExpectedOwner) ||
                !SameScopedWriteOwner(outcome.NextOwner, command.NextOwner)) return false;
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
                        if (!SameScopedWriteOwner(ReadScopedWriteOwner(db), recovered) ||
                            !HasExactMemberReceipt(db, command, schema, out bool predecessor)) return false;
                        ConfirmMemberReceipt(db, command, recovered, outcome, schema, predecessor);
                        VerifyScopedWriteResetFence(path, recovered.Generation);
                        db.Exec("COMMIT");
                        return true;
                    }
                    finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                }
            }
            catch { return false; }
        }

        static SqliteEconomyState VerifyMemberEconomy(SqliteNative db, TypedMemberInstallationWrite command,
            TypedStateRecord economy, int schema, long revision, bool after)
        {
            VerifyCheckoutRow(db, economy, economy, true);
            var saved = SqliteEconomyState.FromStateRecord(economy);
            var reviewed = schema == SelectedSchema8Version ? command.OwnerFacts : null;
            int? expectedCash = command.Purchase == null ? reviewed?.Cash :
                after ? command.Purchase.CashAfter : command.Purchase.CashBefore;
            if (saved.Revision != revision || expectedCash.HasValue && saved.Cash != expectedCash.Value ||
                reviewed != null && saved.LastEconomyUtcTicks != reviewed.LastEconomyTicks)
                throw new InvalidDataException("Member installation economy differs from the reviewed balance and revision.");
            return saved;
        }

        static void VerifyPurchasedMemberIdentity(SqliteNative db, string id, int schema)
        {
            if (db.Scalar("SELECT 1 FROM owners WHERE id=? " +
                "UNION ALL SELECT 1 FROM part_hardware WHERE part_id=? " +
                "UNION ALL SELECT 1 FROM part_members WHERE member_id=? " +
                "UNION ALL SELECT 1 FROM parts_dealer_listings WHERE listing_id=? LIMIT 1", id, id, id, id) != null)
                throw new InvalidDataException("The purchased member identity is already in use.");
            if (schema == SelectedSchema8Version)
                VerifyCheckoutIndependentIdentity(db, id);
        }

        static CheckoutRowDelta[] WithDurableMemberOrders(SqliteNative db, TypedMemberInstallationWrite command)
        {
            var tailText = db.Scalar("SELECT MAX(owned_order) FROM loose_part_units");
            long tailStart = tailText == null ? 0 : checked(long.Parse(tailText, CultureInfo.InvariantCulture) + 1);
            var result = new List<CheckoutRowDelta>(command.Rows.Count);
            foreach (var delta in command.Rows)
            {
                if (delta.Key.TableName == "part_hardware")
                {
                    var durable = Schema4CheckoutTables.ReadScopedTextKey(db, "part_hardware", delta.Key.RecordKey);
                    result.Add(new CheckoutRowDelta(MemberWithDurableOrder(delta.Before, durable), MemberWithDurableOrder(delta.After, durable)));
                    continue;
                }
                if (delta.Key.TableName != TypedPartInventoryRecords.LooseTable) { result.Add(delta); continue; }
                var existing = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.LooseTable, delta.Key.RecordKey);
                if (delta.Before != null)
                {
                    if (existing == null) throw new InvalidDataException("Consumed member is no longer in owned loose inventory.");
                    result.Add(new CheckoutRowDelta(MemberWithDurableOrder(delta.Before, existing), null));
                }
                else if (existing != null)
                    result.Add(new CheckoutRowDelta(null, MemberWithDurableOrder(delta.After, existing)));
                else
                {
                    long relative = delta.After.ReadInt64("owned_order");
                    result.Add(new CheckoutRowDelta(null, MemberWithOrderField(delta.After, TypedStateField.Int64("owned_order", checked(tailStart + relative)))));
                }
            }
            return result.ToArray();
        }

        static CheckoutRowDelta[] WithMemberPurchaseStock(SqliteNative db, TypedMemberInstallationWrite command, IReadOnlyList<CheckoutRowDelta> rows)
            => WithSingleUnitStock(db, command.Purchase, rows);

        static CheckoutRowDelta[] WithSingleUnitStock(SqliteNative db, TypedMemberPurchase purchase, IReadOnlyList<CheckoutRowDelta> rows)
        {
            if (purchase == null) return rows.ToArray();
            if (purchase.IsPreview) throw new InvalidDataException("Preview member purchases cannot be committed.");
            var epoch = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.EpochTable, ("singleton", 1L)).Single();
            VerifyCheckoutRow(db, epoch, epoch, true);
            if (epoch.ReadInt64("market_generation") != purchase.MarketGeneration || purchase.VehicleStockGeneration != purchase.MarketGeneration)
                throw new InvalidDataException("Member purchase market generation changed.");
            TypedStateRecord stock = null;
            if (purchase.ShelfOrdinal >= 0)
            {
                stock = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.StockTable,
                    ("market_generation", purchase.MarketGeneration), ("stock_order", (long)purchase.ShelfOrdinal)).Single();
                VerifyCheckoutRow(db, stock, stock, true);
                var aliases = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.AliasTable,
                    ("market_generation", purchase.MarketGeneration), ("stock_order", (long)purchase.ShelfOrdinal))
                    .OrderBy(row => row.ReadInt64("alias_order")).ToArray();
                foreach (var alias in aliases) VerifyCheckoutRow(db, alias, alias, true);
                if (stock.ReadInt64("units") != purchase.ShelfUnits || stock.ReadInt64("delivery_percent") != purchase.ShelfDeliveryPercent ||
                    !aliases.Select(row => row.ReadText("definition_id")).SequenceEqual(purchase.ShelfDefinitions, StringComparer.Ordinal))
                    throw new InvalidDataException("Member purchase stock shelf or aliases changed.");
            }
            else if (purchase.ShelfUnits != 0 || purchase.EffectiveAvailableUnits != 0 || purchase.ShelfDefinitions.Length != 0 ||
                purchase.Quote.LocalUnits != 0 || purchase.ShelfDeliveryPercent != 10)
                throw new InvalidDataException("Member purchase without a shelf cannot consume local stock.");

            int held = VerifyMemberPurchaseHolds(db, purchase, epoch);
            int expectedAvailable = stock == null ? 0 : Math.Max(0, checked(purchase.ShelfUnits - held));
            if (purchase.EffectiveAvailableUnits != expectedAvailable)
                throw new InvalidDataException("Member purchase effective local stock differs from authenticated holds.");
            var quote = PartsMarket.Calculate(expectedAvailable, purchase.ShelfDeliveryPercent, 1, purchase.BasePrice, 1);
            if (purchase.Quote.Cost != quote.cost || purchase.Quote.Fee != quote.fee || purchase.Quote.LocalUnits != quote.localUnits ||
                purchase.Quote.ExpressUnits != quote.expressUnits || purchase.CashAfter != purchase.CashBefore - quote.cost)
                throw new InvalidDataException("Member purchase quote or cash debit does not match the authenticated supply calculation.");
            if (purchase.HoldDeltas.Length != 0 || purchase.StockDeltas.Any(delta => delta == null || delta.IsHold))
                throw new InvalidDataException("Paid member installation cannot consume a cart reservation.");
            if (stock == null)
            {
                if (purchase.StockDeltas.Length != 0) throw new InvalidDataException("Express member purchase has an unexpected stock delta.");
                return rows.ToArray();
            }
            if (purchase.Quote.LocalUnits == 0)
            {
                if (purchase.StockDeltas.Length != 0) throw new InvalidDataException("Express member purchase must not debit local stock.");
                return rows.Concat(new[] { new CheckoutRowDelta(stock, stock) }).ToArray();
            }
            if (purchase.StockDeltas.Length != 1 || purchase.StockDeltas[0].Before != purchase.ShelfUnits ||
                purchase.StockDeltas[0].After != purchase.ShelfUnits - purchase.Quote.LocalUnits ||
                !purchase.StockDeltas[0].Positions.Contains(purchase.ShelfOrdinal) ||
                purchase.StockDeltas[0].Positions.Distinct().Count() != purchase.StockDeltas[0].Positions.Length)
                throw new InvalidDataException("Member purchase stock delta differs from the quoted local unit debit.");
            var stockDeltas = new List<CheckoutRowDelta>();
            foreach (int position in purchase.StockDeltas[0].Positions)
            {
                var source = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.StockTable,
                    ("market_generation", purchase.MarketGeneration), ("stock_order", (long)position)).Single();
                VerifyCheckoutRow(db, source, source, true);
                var sourceAliases = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.AliasTable,
                    ("market_generation", purchase.MarketGeneration), ("stock_order", (long)position))
                    .OrderBy(row => row.ReadInt64("alias_order")).ToArray();
                foreach (var alias in sourceAliases) VerifyCheckoutRow(db, alias, alias, true);
                if (source.ReadInt64("units") != purchase.StockDeltas[0].Before || source.ReadInt64("delivery_percent") != purchase.ShelfDeliveryPercent ||
                    !sourceAliases.Select(row => row.ReadText("definition_id")).SequenceEqual(purchase.ShelfDefinitions, StringComparer.Ordinal))
                    throw new InvalidDataException("Member purchase stock identity group changed.");
                var after = new TypedStateRecord(source.TableName, source.RecordKey, source.Fields().Select(field =>
                    field.Name == "units" ? TypedStateField.Int64("units", checked(field.Int64Value - purchase.Quote.LocalUnits)) : field));
                stockDeltas.Add(new CheckoutRowDelta(source, after));
            }
            return rows.Concat(stockDeltas).ToArray();
        }

        static int VerifyMemberPurchaseHolds(SqliteNative db, TypedMemberPurchase purchase, TypedStateRecord epoch)
        {
            int held = 0;
            var holdRows = ReadCartHoldRows(db);
            bool hasActiveHold = VerifyCheckoutHoldState(db, holdRows);
            if (holdRows.Length != 0 && !hasActiveHold)
            {
                var currentEpoch = checked((int)epoch.ReadInt64("completed_runs"));
                var savedHold = TypedCartHoldRecords.Restore(holdRows, checked((int)purchase.MarketGeneration), currentEpoch);
                // Expired reservations are authenticated but do not reduce the available shelf.
                if (savedHold == null) throw new InvalidDataException("Member purchase cart reservation is invalid.");
            }
            if (hasActiveHold)
            {
                var state = TypedCartHoldRecords.Restore(holdRows, checked((int)purchase.MarketGeneration), checked((int)epoch.ReadInt64("completed_runs")));
                var definitions = new HashSet<string>(purchase.ShelfDefinitions, StringComparer.Ordinal) { purchase.DefinitionId };
                var active = state.supply.Select((row, index) => new { Row = row, Index = index })
                    .Where(item => item.Row != null && item.Row.generation == purchase.MarketGeneration && definitions.Contains(item.Row.definitionId)).ToArray();
                if (active.Length != purchase.ActiveHolds.Length || active.Where((item, index) =>
                    item.Index != purchase.ActiveHolds[index].SupplyOrdinal || item.Row.definitionId != purchase.ActiveHolds[index].DefinitionId ||
                    item.Row.generation != purchase.ActiveHolds[index].Generation || item.Row.units != purchase.ActiveHolds[index].Units).Any())
                    throw new InvalidDataException("Member purchase active cart hold witness changed.");
                held = active.Sum(item => item.Row.units);
            }
            else if (purchase.ActiveHolds.Length != 0) throw new InvalidDataException("Member purchase claims cart holds that are no longer active.");
            return held;
        }

        static void VerifyMemberPurchasePostState(SqliteNative db, TypedMemberInstallationWrite command)
            => VerifySingleUnitStockAfter(db, command.Purchase);

        static void VerifySingleUnitStockAfter(SqliteNative db, TypedMemberPurchase purchase)
        {
            if (purchase == null) return;
            var epoch = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.EpochTable, ("singleton", 1L)).Single();
            VerifyCheckoutRow(db, epoch, epoch, true);
            if (epoch.ReadInt64("market_generation") != purchase.MarketGeneration) throw new InvalidDataException("Paid member installation market epoch changed.");
            VerifyMemberPurchaseHolds(db, purchase, epoch);
            if (purchase.ShelfOrdinal >= 0)
            {
                var positions = purchase.StockDeltas.SelectMany(delta => delta.Positions).DefaultIfEmpty(purchase.ShelfOrdinal).Distinct().ToArray();
                foreach (int position in positions)
                {
                    var stock = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.StockTable,
                        ("market_generation", purchase.MarketGeneration), ("stock_order", (long)position)).Single();
                    VerifyCheckoutRow(db, stock, stock, true);
                    if (stock.ReadInt64("units") != purchase.ShelfUnits - purchase.Quote.LocalUnits)
                        throw new InvalidDataException("Paid member installation shelf debit differs from its receipt.");
                    var aliases = Schema4CheckoutTables.ReadScopedGroup(db, TypedMarketRecords.AliasTable,
                        ("market_generation", purchase.MarketGeneration), ("stock_order", (long)position))
                        .OrderBy(row => row.ReadInt64("alias_order")).ToArray();
                    foreach (var alias in aliases) VerifyCheckoutRow(db, alias, alias, true);
                    if (!aliases.Select(row => row.ReadText("definition_id")).SequenceEqual(purchase.ShelfDefinitions, StringComparer.Ordinal))
                        throw new InvalidDataException("Paid member installation shelf aliases changed after commit.");
                }
            }
        }

        static TypedStateRecord MemberWithDurableOrder(TypedStateRecord row, TypedStateRecord durable)
            => row == null ? null : MemberWithOrderField(row, durable?.Fields().SingleOrDefault(field => field.Name == "owned_order"));
        static TypedStateRecord MemberWithOrderField(TypedStateRecord row, TypedStateField order)
            => row == null ? null : new TypedStateRecord(row.TableName, row.RecordKey,
                row.Fields().Select(field => field.Name == "owned_order" ? (order ?? field) : field).ToArray());

        static void VerifyMemberPlacement(SqliteNative db, TypedMemberInstallationWrite command)
        {
            VerifyCheckoutRow(db, command.TargetPlacement, Schema4CheckoutTables.ReadScopedRow(db, command.TargetPlacement), true);
            VerifyCheckoutRow(db, command.TargetBinding, Schema4CheckoutTables.ReadScopedRow(db, command.TargetBinding), true);
            if (command.TargetPlacement.TableName == TypedOwnerPlacementRecords.CarLinkTable)
            {
                var link = command.TargetPlacement;
                if (link.ReadText("car_id") != command.CarId) throw new InvalidDataException("Selected car engine binding changed.");
            }
        }

        static void VerifyMemberInputs(SqliteNative db, TypedMemberInstallationWrite command, IReadOnlyList<CheckoutRowDelta> rows)
        {
            VerifyMemberPlacement(db, command);
            foreach (var delta in rows)
            {
                var actual = Schema4CheckoutTables.ReadScopedRow(db, delta.Key);
                VerifyCheckoutRow(db, delta.Key, actual, Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), delta.Before);
            }
            var hardware = rows.Single(row => row.Key.TableName == "part_hardware").Before;
            var binding = command.TargetBinding;
            if (binding.ReadText("part_id") != hardware.ReadText("part_id") || binding.ReadText("slot") != hardware.ReadText("slot"))
                throw new InvalidDataException("Fitted part hardware does not match its authenticated target slot.");
            string hardwareOwner = OptionalMemberText(hardware, "owner_id");
            long hardwareLocation = hardware.ReadInt64("location");
            if (command.TargetPlacement.TableName == TypedOwnerPlacementRecords.EnginePlacementTable)
            {
                if (hardwareOwner != command.TargetPlacement.ReadText("engine_id") || hardwareLocation != (int)DragLab.Domain.Mechanics.PartLocation.Assembly)
                    throw new InvalidDataException("Detached stored part owner or location differs from its engine binding.");
            }
            else
            {
                string car = command.TargetPlacement.ReadText("car_id");
                string engine = OptionalMemberText(command.TargetPlacement, "engine_assembly_id");
                bool onCar = hardwareOwner == car && hardwareLocation == (int)DragLab.Domain.Mechanics.PartLocation.Vehicle;
                bool onEngine = !string.IsNullOrEmpty(engine) && hardwareOwner == engine && hardwareLocation == (int)DragLab.Domain.Mechanics.PartLocation.Assembly;
                if (!onCar && !onEngine) throw new InvalidDataException("Mounted part owner or location differs from its car and engine binding.");
            }
            string partId = hardware.RecordKey;
            var fitted = Schema4CheckoutTables.ReadScopedGroup(db, "part_members", ("part_id", partId)).OrderBy(row => row.ReadInt64("member_order")).ToArray();
            var supplied = rows.Where(row => row.Key.TableName == "part_members" && OptionalMemberText(row.Before, "part_id") == partId)
                .Select(row => row.Before).OrderBy(row => row.ReadInt64("member_order")).ToArray();
            if (fitted.Length != supplied.Length || fitted.Where((row, index) => !CheckoutRowsEqual(row, supplied[index])).Any())
                throw new InvalidDataException("Member installation does not contain the exact fitted pack before image.");
            if (!rows.Any(row => row.Key.TableName == "part_conditions" && row.Before != null && row.Before.ReadInt64("members_present") == 1))
                throw new InvalidDataException("Member installation requires an existing fitted member collection.");
        }

        static void VerifyMemberResult(SqliteNative db, TypedMemberInstallationWrite command, IReadOnlyList<CheckoutRowDelta> rows, bool allowDurableOrderRebase = false)
        {
            VerifyCheckoutProjections(db, command.Rows);
            foreach (var delta in rows)
            {
                var actual = Schema4CheckoutTables.ReadScopedRow(db, delta.Key);
                var expected = delta.After;
                if (allowDurableOrderRebase && delta.Key.TableName == "part_hardware" && expected != null) expected = MemberWithDurableOrder(expected, actual);
                if (allowDurableOrderRebase && delta.Key.TableName == TypedPartInventoryRecords.LooseTable && expected != null)
                {
                    if (actual == null) throw new InvalidDataException("Returned member is missing from saved loose inventory.");
                    expected = MemberWithDurableOrder(expected, actual);
                }
                VerifyCheckoutRow(db, delta.Key, actual, Schema4CheckoutTables.TracksIntegrity(delta.Key.TableName), expected);
            }
            if (allowDurableOrderRebase)
            {
                var returned = rows.Where(row => row.Key.TableName == TypedPartInventoryRecords.LooseTable && row.After != null)
                    .OrderBy(row => row.After.ReadInt64("owned_order"))
                    .Select(row => Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartInventoryRecords.LooseTable, row.Key.RecordKey))
                    .Select(row => row.ReadInt64("owned_order")).ToArray();
                if (returned.Length != 0)
                {
                    string tailText = db.Scalar("SELECT MAX(owned_order) FROM loose_part_units");
                    long tail = tailText == null ? -1 : long.Parse(tailText, CultureInfo.InvariantCulture);
                    long first = checked(tail - returned.Length + 1);
                    if (first < 0 || returned.Where((order, index) => order != first + index).Any())
                        throw new InvalidDataException("Member installation returned wrappers are not at the exact durable loose tail.");
                }
            }
            var partId = rows.Single(row => row.Key.TableName == "part_hardware").Key.RecordKey;
            var fitted = Schema4CheckoutTables.ReadScopedGroup(db, "part_members", ("part_id", partId));
            var fittedExpected = rows.Where(row => row.Key.TableName == "part_members" && row.After != null && OptionalMemberText(row.After, "part_id") == partId).Select(row => row.After).ToArray();
            if (fitted.Length != fittedExpected.Length || fitted.Any(row => !fittedExpected.Any(item => CheckoutRowsEqual(row, item))))
                throw new InvalidDataException("Persisted fitted member pack differs from the prepared result.");
        }

        static string MemberInstallationHoldConflict(SqliteNative db, TypedMemberInstallationWrite command, IReadOnlyList<CheckoutRowDelta> rows)
        {
            var holds = ReadCartHoldRows(db);
            if (!VerifyCheckoutHoldState(db, holds)) return null;
            var affected = new HashSet<string>(rows.Where(row => (row.Key.TableName == "part_members" || row.Key.TableName == "loose_part_units") && !CheckoutRowsEqual(row.Before, row.After)).Select(row => row.Key.RecordKey), StringComparer.Ordinal);
            string part = rows.Single(row => row.Key.TableName == "part_hardware").Key.RecordKey;
            if (rows.Any(row => row.Key.TableName == "part_conditions" && !CheckoutRowsEqual(row.Before, row.After))) affected.Add(part);
            var hardware = rows.Single(row => row.Key.TableName == "part_hardware").Before;
            string alias = hardware.ReadText("slot") == "Tires" ? "tire:" : hardware.ReadText("slot") == "Wheels" ? "wheel:" : null;
            if (alias != null)
                foreach (var member in rows.Where(row => row.Key.TableName == "part_members" && !CheckoutRowsEqual(row.Before, row.After)))
                    if (OptionalMemberText(member.Before, "part_id") == part && member.Before.Fields().Single(field => field.Name == "member_order").Kind == TypedStateValueKind.Int64)
                        affected.Add(alias + member.Before.ReadInt64("member_order").ToString(CultureInfo.InvariantCulture));
            string holdCar = holds.SingleOrDefault(row => row.TableName == TypedCartHoldRecords.HeaderTable)?.ReadText("car_id");
            foreach (var row in holds.Where(row => row.TableName == TypedCartHoldRecords.LinesTable || row.TableName == TypedCartHoldRecords.PositionsTable))
            {
                var field = row.Fields().FirstOrDefault(value => value.Name == "asset_id" || value.Name == "position_id");
                if (field?.Kind == TypedStateValueKind.Text && affected.Contains(field.TextValue) &&
                    (row.TableName != TypedCartHoldRecords.PositionsTable || command.CarId != null && command.CarId == holdCar))
                    return "A component in this installation is reserved in another cart.";
            }
            return null;
        }

        static bool IsMemberBeforeState(SqliteNative db, TypedMemberInstallationWrite command, SqliteStateOwnerReceipt current,
            string digest, string expected, int schema)
        {
            if (!SameScopedWriteOwner(current, command.ExpectedOwner)) return false;
            try
            {
                VerifyCheckoutBaselineFence(db, command.ExpectedBinding, command.ExpectedOwner, command.CarId, allowNoCar: command.CarId == null);
                if (schema == SelectedSchema8Version)
                    VerifyScopedGarageWrite(db, command.CarId, command.DetachedEngineId, command.OwnerFacts, requireReview: false);
                VerifyMemberInputs(db, command, WithMemberPurchaseStock(db, command, WithDurableMemberOrders(db, command)));
                VerifyMemberEconomy(db, command, ReadCheckoutEconomy(db), schema, current.LedgerRevision, after: false);
                return digest == Hex(ReadCheckoutAggregate(db)) && (expected == null ||
                    ScopedWriteHandoffDigestMatches(db, command.ExpectedBinding.CanonicalPath, current, schema, digest, expected));
            }
            catch (InvalidDataException) { return false; }
        }

        static bool HasExactMemberReceipt(SqliteNative db, TypedMemberInstallationWrite command, int schema, out bool predecessor)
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
                throw new InvalidDataException("The member installation receipt lacks its reviewed garage facts.");
            VerifyCheckoutRow(db, expected, actual, true);
            return true;
        }

        static TypedInventoryMoveOutcome ConfirmMemberReceipt(SqliteNative db, TypedMemberInstallationWrite command,
            SqliteStateOwnerReceipt current, TypedInventoryMoveOutcome prior, int schema, bool predecessor)
        {
            var next = command.NextOwner;
            if (current.Generation != next.Generation || current.CommitId < next.CommitId || current.LedgerRevision < next.LedgerRevision || current.ContentRevision != next.ContentRevision || current.PhysicsIdentity != next.PhysicsIdentity)
                throw new InvalidDataException("Member installation receipt is outside the selected owner versions.");
            string digest = Hex(ReadCheckoutAggregate(db)); bool advanced = current.CommitId > next.CommitId;
            if (predecessor)
                VerifyScopedPredecessorReceipt(db, command.ExpectedBinding.CanonicalPath, command.OperationReceipt,
                    next, current, digest, prior?.AfterDigest, advanced);
            if (!advanced)
            {
                VerifyCheckoutBaselineFence(db, command.ExpectedBinding, next, command.CarId, allowNoCar: command.CarId == null);
                if (schema == SelectedSchema8Version)
                    VerifyScopedGarageWrite(db, command.CarId, command.DetachedEngineId, command.OwnerFacts, requireReview: !predecessor);
                if (!predecessor && prior?.AfterDigest != null && prior.AfterDigest != digest)
                    throw new InvalidDataException("Member installation receipt does not match its committed digest.");
                VerifyMemberPlacement(db, command);
                VerifyMemberResult(db, command, command.Rows, allowDurableOrderRebase: true);
                VerifyMemberEconomy(db, command, ReadCheckoutEconomy(db), schema, next.LedgerRevision, after: true);
                VerifyMemberPurchasePostState(db, command);
            }
            return new TypedInventoryMoveOutcome(TypedInventoryMoveStatus.Committed, command.ExpectedOwner, next, null, prior?.BeforeDigest, advanced ? prior?.AfterDigest : digest, advanced);
        }

        static string OptionalMemberText(TypedStateRecord row, string name)
        {
            if (row == null) return null;
            var field = row.Fields().Single(value => value.Name == name);
            return field.Kind == TypedStateValueKind.Null ? null : row.ReadText(name);
        }
        static TypedInventoryMoveOutcome MemberFailure(TypedInventoryMoveStatus status, SqliteStateOwnerReceipt owner, string error) => new TypedInventoryMoveOutcome(status, owner, null, error);
    }
}
