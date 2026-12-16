using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Detached keys for reading the saved records a payable cart may change.</summary>
    internal sealed class CheckoutBaselineRequest
    {
        internal readonly string CarId, RetiredEngineId;
        internal readonly bool IsInventorySale;
        internal readonly IReadOnlyList<string> AssetIds, OwnerIds;
        internal readonly IReadOnlyList<int> StockOrders;

        internal CheckoutBaselineRequest(string carId, IEnumerable<string> assetIds, IEnumerable<string> ownerIds,
            IEnumerable<int> stockOrders) : this(carId, assetIds, ownerIds, stockOrders, false, null) { }

        CheckoutBaselineRequest(string carId, IEnumerable<string> assetIds, IEnumerable<string> ownerIds,
            IEnumerable<int> stockOrders, bool isInventorySale, string retiredEngineId)
        {
            if (string.IsNullOrWhiteSpace(carId) && !(isInventorySale && carId == null))
                throw new ArgumentException("A selected car is required.", nameof(carId));
            CarId = carId;
            IsInventorySale = isInventorySale;
            RetiredEngineId = retiredEngineId;
            AssetIds = CopyIds(assetIds, nameof(assetIds));
            OwnerIds = CopyIds(carId == null ? ownerIds : ownerIds?.Append(carId), nameof(ownerIds));
            if (stockOrders == null) throw new ArgumentNullException(nameof(stockOrders));
            var orders = stockOrders.Distinct().ToArray();
            if (orders.Any(order => order < 0)) throw new ArgumentOutOfRangeException(nameof(stockOrders));
            StockOrders = Array.AsReadOnly(orders);
        }

        internal static CheckoutBaselineRequest FromInventorySale(InventorySaleTransition sale)
        {
            if (sale == null) throw new ArgumentNullException(nameof(sale));
            var changes = sale.Changes;
            var assets = changes.Parts.Cast<CartApplyRecordSnapshot>().Concat(changes.Units).Concat(changes.Dealer)
                .Select(row => row.Identity.ExistingId);
            var owners = sale.RetiredEngineId == null ? Array.Empty<string>() : new[] { sale.RetiredEngineId };
            return new CheckoutBaselineRequest(sale.MountedCarId, assets, owners, Array.Empty<int>(), true, sale.RetiredEngineId);
        }

        internal static CheckoutBaselineRequest FromPayment(string carId, ScopedCartPayment payment)
        {
            if (payment == null) throw new ArgumentNullException(nameof(payment));
            var changes = payment.Changes;
            var assets = changes.Parts.Cast<CartApplyRecordSnapshot>().Concat(changes.Units).Concat(changes.Dealer)
                .Select(row => payment.ResolveIdentity(row.Identity));
            var newIds = changes.Identities.Select(id => payment.ResolveIdentity(CartApplyIdentityRef.Virtual(id.TokenOrdinal)));
            var owners = changes.Cars.Cast<CartApplyRecordSnapshot>().Concat(changes.Engines).Concat(changes.Owners)
                .Select(row => payment.ResolveIdentity(row.Identity));
            var swap = payment.Swap;
            if (swap != null)
            {
                owners = owners.Append(swap.TargetCarId).Append(swap.EngineId);
                if (swap.ExpectedOutgoingEngineId != null) owners = owners.Append(swap.ExpectedOutgoingEngineId);
            }
            var swapParts = swap?.AffectedPartIds ?? Array.Empty<string>();
            return new CheckoutBaselineRequest(carId, assets.Concat(newIds).Concat(swapParts), owners,
                payment.Supply.Where(row => row.StockSourceOrdinal >= 0).Select(row => row.StockSourceOrdinal));
        }

        static IReadOnlyList<string> CopyIds(IEnumerable<string> values, string parameterName)
        {
            if (values == null) throw new ArgumentNullException(parameterName);
            var ids = values.Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Checkout keys require a physical identity.", parameterName);
            return Array.AsReadOnly(ids);
        }
    }

    /// <summary>Authenticated before-images from one SQLite view, independent of the live cart and dealer.</summary>
    internal sealed class CheckoutDurableBaseline
    {
        readonly Dictionary<(string Table, string Key), TypedStateRecord> byKey;
        internal readonly IReadOnlyList<TypedStateRecord> Rows;
        internal readonly TypedStateRecord Economy;
        internal readonly CheckoutBaselineRequest Request;
        internal readonly TypedSaveSlotBinding Binding;
        internal readonly SqliteStateOwnerReceipt OwnerReceipt;
        internal readonly int ReceiptCount;
        internal readonly string OldestReceiptId;
        internal readonly string RetiredEngineShellHash;
        internal readonly long LatestReceiptOrder, PartOrderTail, UnitOrderTail, DealerOrderTail;

        internal CheckoutDurableBaseline(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt ownerReceipt,
            CheckoutBaselineRequest request, Dictionary<(string Table, string Key), TypedStateRecord> rows,
            TypedStateRecord economy, int receiptCount, string oldestReceiptId, long latestReceiptOrder,
            long partOrderTail, long unitOrderTail, long dealerOrderTail, string retiredEngineShellHash = null)
        {
            Binding = binding;
            OwnerReceipt = ownerReceipt;
            Request = request;
            Rows = Array.AsReadOnly(rows.Values.ToArray());
            byKey = new Dictionary<(string Table, string Key), TypedStateRecord>(rows);
            Economy = economy;
            ReceiptCount = receiptCount;
            OldestReceiptId = oldestReceiptId;
            RetiredEngineShellHash = retiredEngineShellHash;
            LatestReceiptOrder = latestReceiptOrder;
            PartOrderTail = partOrderTail;
            UnitOrderTail = unitOrderTail;
            DealerOrderTail = dealerOrderTail;
        }

        internal TypedStateRecord Find(string table, string key)
            => byKey.TryGetValue((table, key), out var record) ? record : null;
    }

    internal static partial class SqliteStateStore
    {
        internal static CheckoutDurableBaseline ReadCheckoutBaseline(TypedSaveSlotBinding binding,
            SqliteStateOwnerReceipt expected, CheckoutBaselineRequest request)
        {
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            if (request == null) throw new ArgumentNullException(nameof(request));
            lock (gate)
            {
                string path = binding.CanonicalPath;
                if (path != Primary(path) || migrations == null || !IsDatabase(path))
                    throw new InvalidDataException("Selected checkout database is unavailable.");
                RequireStableSelectedAuthority(path, SelectedAuthorityFloor(path));
                using var db = new SqliteNative(path, true);
                db.Exec("BEGIN");
                try
                {
                    int schema = VerifySelectedCommandAuthority(db, path, allowSchema8: true);
                    VerifyCheckoutBaselineFence(db, binding, expected, request.CarId, request.IsInventorySale);
                    bool typedGarage = schema == SelectedSchema8Version;
                    if (typedGarage && !request.IsInventorySale && ReadScopedGarageSelection(db) != request.CarId)
                        throw new InvalidDataException("The durable selected car differs from the checkout quote.");
                    var reader = new CheckoutBaselineReader(db);
                    var result = reader.Read(binding, expected, request, typedGarage);
                    if (binding.ResetGeneration < ResetFloor(path))
                        throw new InvalidDataException("Checkout baseline was fenced by a newer reset.");
                    db.Exec("COMMIT");
                    return result;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void VerifyCheckoutBaselineFence(SqliteNative db, TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected,
            string carId, bool allowNoCar = false)
        {
            long generation = VerifyMigrationClock(db, "reset_generation", true);
            if (generation != binding.ResetGeneration || generation != expected.Generation || generation < ResetFloor(binding.CanonicalPath) ||
                VerifyMigrationClock(db, "commit_id", true) != expected.CommitId ||
                VerifyMigrationClock(db, "ledger_revision", true) != expected.LedgerRevision ||
                VerifyMigrationClock(db, "content_revision", true) != expected.ContentRevision ||
                Meta(db, "physics_identity") != expected.PhysicsIdentity ||
                Meta(db, "profile_contract") != MechanicsOwnership.SaveVersion.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Checkout baseline owner versions changed.");
            if ((!allowNoCar || carId != null) && db.Scalar("SELECT 1 FROM owners WHERE id=? AND kind='car'", carId) == null ||
                db.Scalar("SELECT 1 FROM pending_checkpoints LIMIT 1") != null)
                throw new InvalidDataException("Reconcile the current vehicle and race checkpoint before checking out.");
        }

        static (StateRows.Row Row, string Hash) ReadInventorySaleEngineShell(SqliteNative db, string engineId)
        {
            const string collection = "$/engines";
            string key = "id:" + engineId;
            var rows = db.Query("SELECT ordinal,payload FROM state_records WHERE collection=? AND record_key=? LIMIT 2", collection, key);
            if (rows.Count != 1 || !int.TryParse(rows[0][0], NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal))
                throw new InvalidDataException("The saved engine identity header is missing.");
            var row = new StateRows.Row { path = collection, key = key, order = ordinal, json = rows[0][1] };
            string hash = Hex(LegacyHash(row));
            if (db.Scalar("SELECT row_hash_hex FROM record_integrity WHERE family='legacy' AND record_key=?", row.Id) != hash)
                throw new InvalidDataException("The saved engine identity header failed authentication.");

            // Current engine headers have only scalar fields. Fail closed if an unexpected
            // split child would be left behind by deleting the header.
            string child = collection + "/" + Uri.EscapeDataString(key);
            if (db.Scalar("SELECT 1 FROM state_records WHERE collection>=? AND collection<? LIMIT 1", child + "/", child + "0") != null)
                throw new InvalidDataException("The saved engine identity header has unexpected child records.");
            return (row, hash);
        }

        sealed class CheckoutBaselineReader
        {
            readonly SqliteNative db;
            readonly Dictionary<(string Table, string Key), TypedStateRecord> rows = new Dictionary<(string Table, string Key), TypedStateRecord>();

            internal CheckoutBaselineReader(SqliteNative db) => this.db = db;

            internal CheckoutDurableBaseline Read(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected,
                CheckoutBaselineRequest request, bool typedGarage = false)
            {
                var economy = ReadCheckoutEconomy(db);
                VerifyCheckoutRow(db, economy, economy, true);
                if (SqliteEconomyState.FromStateRecord(economy).Revision != expected.LedgerRevision)
                    throw new InvalidDataException("Checkout economy disagrees with the selected ledger.");
                var receipts = db.Query("SELECT id,receipt_order FROM economy_receipts ORDER BY receipt_order LIMIT 257");
                if (receipts.Count > FluidReceiptLimit) throw new InvalidDataException("Checkout receipt window exceeds its bound.");

                var epoch = Group("parts_commerce_epoch", ("singleton", 1L)).Single();
                long currentGeneration = epoch.ReadInt64("market_generation");
                var holdRows = CheckoutHoldTables.SelectMany(table => Group(table, ("singleton", 1L))).ToArray();
                var hold = TypedCartHoldRecords.Restore(holdRows, checked((int)currentGeneration),
                    checked((int)epoch.ReadInt64("completed_runs")));
                // The persisted hold can name a listing that was released by an in-memory edit.
                // Include those exact roots so the planner can remove the saved listing and its members.
                var heldUsed = hold?.lines.Where(line => line.action == CartAction.BuyUsed && !string.IsNullOrWhiteSpace(line.assetId))
                    .Select(line => line.assetId) ??
                    Enumerable.Empty<string>();
                foreach (string id in request.AssetIds.Concat(heldUsed).Distinct(StringComparer.Ordinal))
                    ReadAsset(id, typedGarage && !request.IsInventorySale);
                foreach (string id in request.OwnerIds) ReadOwner(id, typedGarage, verifyMount: !request.IsInventorySale);
                string retiredEngineShellHash = !typedGarage && request.RetiredEngineId != null
                    ? ReadInventorySaleEngineShell(db, request.RetiredEngineId).Hash : null;
                foreach (int stockOrder in request.StockOrders)
                {
                    var stock = Group("new_part_stock", ("market_generation", currentGeneration), ("stock_order", (long)stockOrder));
                    var aliases = Group("new_part_aliases", ("market_generation", currentGeneration), ("stock_order", (long)stockOrder));
                    if (stock.Length != 1 || aliases.Length == 0)
                        throw new InvalidDataException("Checkout current-generation stock key or its aliases are missing.");
                }

                return new CheckoutDurableBaseline(binding, expected, request, rows, economy, receipts.Count, receipts.FirstOrDefault()?[0],
                    receipts.Count == 0 ? -1L : ParseOrder(receipts[receipts.Count - 1][1]),
                    Tail("part_hardware", "owned_order", "part_id"), Tail("loose_part_units", "owned_order", "member_id"),
                    Tail("parts_dealer_listings", "listing_order", "listing_id"),
                    retiredEngineShellHash);
            }

            void ReadAsset(string id, bool checkSellerIdentity)
            {
                if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("Checkout asset root has no identity.");
                Row("owners", id);
                var hardware = Row("part_hardware", id);
                var condition = Row("part_conditions", id);
                var member = Row("part_members", id);
                var loose = Row("loose_part_units", id);
                var listing = Row("parts_dealer_listings", id);
                var component = Row("components", id);
                if (checkSellerIdentity && hardware == null && member == null)
                    VerifyCheckoutIndependentIdentity(db, id);
                if ((hardware == null) != (condition == null) || hardware != null && member != null || loose != null && member == null)
                    throw new InvalidDataException("Checkout physical asset closure is inconsistent.");
                long? partOrder = null, unitOrder = null;
                var part = hardware == null ? null : TypedPartRecord.Restore(hardware, condition,
                    Group("part_members", ("part_id", id)), out partOrder);
                var unit = loose == null ? null : TypedPartInventoryRecords.RestoreLoose(loose, member, out unitOrder);
                if (member != null && TypedPartMemberRecord.ParentId(member) == null && unit == null)
                    throw new InvalidDataException("Checkout loose member is missing its wrapper.");
                if ((component != null) != partOrder.HasValue)
                    throw new InvalidDataException("Checkout durable component projection is incomplete.");
                if (component != null)
                {
                    var owner = component.Fields().Single(field => field.Name == "owner_id");
                    string ownerId = owner.Kind == TypedStateValueKind.Null ? null : owner.TextValue;
                    if (component.ReadText("definition_id") != part.definitionId || component.ReadInt64("location") != (int)part.location ||
                        ownerId != (string.IsNullOrEmpty(part.ownerId) ? null : part.ownerId))
                        throw new InvalidDataException("Checkout durable component projection differs from its physical root.");
                }
                if (listing != null) TypedPartInventoryRecords.RestoreDealer(listing, part, partOrder, unit, unitOrder, out _);
                else if (part != null && !partOrder.HasValue || unit != null && !unitOrder.HasValue)
                    throw new InvalidDataException("Checkout dealer asset is missing its listing.");
            }

            void ReadOwner(string id, bool typedGarage, bool verifyMount)
            {
                var owner = Row("owners", id);
                string kind = owner?.ReadText("kind");
                if (kind != "car" && kind != "engine") throw new InvalidDataException("Checkout fit owner is missing.");
                if (typedGarage)
                {
                    var core = Row(kind == "car" ? TypedGarageRecords.CarTable : TypedGarageRecords.EngineTable, id);
                    if (core == null || core.ReadText("definition_id") != owner.ReadText("definition_id"))
                        throw new InvalidDataException("Checkout fit owner disagrees with its typed core.");
                }
                var placement = Row(kind == "car" ? "car_engine_links" : "engine_placements", id);
                var tune = Row("owner_active_tunes", id);
                if (placement == null || tune == null)
                    throw new InvalidDataException("Checkout fit owner has incomplete placement or tune data.");
                if (typedGarage && verifyMount && kind == "car" && !string.IsNullOrEmpty(
                    placement.Fields().Single(field => field.Name == "engine_assembly_id").TextValue))
                {
                    var engine = VerifyCheckoutMountedGarageEngine(db, id, owner.ReadText("definition_id"), placement);
                    Add(engine);
                }
                Schema4CheckoutTables.ValidateScopedRow(tune);
                var fluids = Group("fluid_states", ("owner_kind", kind), ("owner_id", id));
                bool expectsFluid = kind == "car" || string.IsNullOrEmpty(placement.Fields().Single(field => field.Name == "parent_vehicle_id").TextValue);
                if (fluids.Length != (expectsFluid ? 1 : 0)) throw new InvalidDataException("Checkout fluid owner is inconsistent.");
                var bindings = Group("owner_slot_bindings", ("owner_id", id));
                var installed = Group("installed_slots", ("owner_id", id));
                if (bindings.Length != installed.Length || bindings.Where((bind, index) => bind.RecordKey != installed[index].RecordKey ||
                    bind.ReadText("part_id") != installed[index].ReadText("part_id")).Any())
                    throw new InvalidDataException("Checkout durable installed projection differs from the slot bindings.");
            }

            long Tail(string table, string order, string id)
            {
                var tail = db.Query("SELECT " + id + "," + order + " FROM " + table + " WHERE " + order +
                    " IS NOT NULL ORDER BY " + order + " DESC LIMIT 1").SingleOrDefault();
                if (tail == null) return -1;
                var row = Schema4CheckoutTables.ReadScopedTextKey(db, table, tail[0]);
                VerifyCheckoutRow(db, row, row, true);
                return ParseOrder(tail[1]);
            }

            TypedStateRecord Row(string table, string id)
            {
                if (rows.TryGetValue((table, id), out var captured)) return captured;
                var row = Schema4CheckoutTables.ReadScopedTextKey(db, table, id);
                if (row != null) Add(row);
                else if (Schema4CheckoutTables.TracksIntegrity(table) &&
                    db.Scalar("SELECT 1 FROM record_integrity WHERE family=? AND record_key=?", table, id) != null)
                    throw new InvalidDataException("Checkout baseline has integrity for a missing " + table + " row.");
                return row;
            }

            TypedStateRecord[] Group(string table, params (string Column, object Value)[] scope)
            {
                var group = Schema4CheckoutTables.ReadScopedGroup(db, table, scope);
                foreach (var row in group) Add(row);
                return group;
            }

            void Add(TypedStateRecord row)
            {
                VerifyCheckoutRow(db, row, row, Schema4CheckoutTables.TracksIntegrity(row.TableName));
                rows[(row.TableName, row.RecordKey)] = row;
            }

            static long ParseOrder(string value) => long.Parse(value, CultureInfo.InvariantCulture);
        }
    }
}
