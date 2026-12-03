#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Isolated read-contract checks for typed checkout before-images.</summary>
    public static class CheckoutBaselineReadChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run checkout baseline checks in a batch Editor outside play mode.");
            string run = Argument(args, "--draglab-s07-baseline-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= 11 ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide an isolated diagnostic name.");
            string source = Path.GetFullPath(Argument(args, "--draglab-s07-baseline-source"));
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07BASELINE", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new checkout baseline output directory.");
            Directory.CreateDirectory(root);
            string save = Path.Combine(root, "checkout-baseline.sqlite3");
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int checks = 0;
            void Check(bool passed, string label)
            {
                if (!passed) throw new InvalidDataException(label);
                checks++;
                report.AppendLine("PASS " + label);
            }
            try
            {
                using (var original = new SqliteNative(source, true)) original.Backup(save);
                var catalog = new MechanicalCatalog(Resources.LoadAll<VehicleDefinition>("Data/Vehicles").Select(vehicle => vehicle.spec));
                string ddl = File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql")), Utf8);
                var migrated = SqliteStateStore.InstallSchema4(save, ddl, catalog);
                var profile = migrated.LoadedProfile;
                var hold = profile.inventory.cart;
                Check(hold != null && hold.lines.Count > 0 && hold.supply.Count > 0,
                    "schema 4 fixture retains a durable cart hold with stock reservation");

                string carId = hold.carId;
                string[] assets = profile.parts.Take(3).Select(part => part.instanceId).ToArray();
                string[] owners = profile.engines.Select(engine => engine.instanceId).Take(1).ToArray();
                int[] stockOrders;
                using (var db = new SqliteNative(save, true))
                {
                    stockOrders = db.Query("SELECT stock_order FROM new_part_aliases WHERE market_generation=? ORDER BY stock_order LIMIT 2",
                        (long)profile.inventory.market.generation)
                        .Select(row => int.Parse(row[0], CultureInfo.InvariantCulture)).ToArray();
                }
                Check(stockOrders.Length > 0, "fixture exposes a current-generation stock row and alias");
                var assetInput = assets.ToList();
                var ownerInput = owners.ToList();
                var orderInput = stockOrders.ToList();
                var request = new CheckoutBaselineRequest(carId, assetInput, ownerInput, orderInput);
                assetInput.Clear(); ownerInput.Clear(); orderInput.Clear();
                Check(request.AssetIds.Count == assets.Length && request.OwnerIds.Contains(carId) &&
                    request.StockOrders.Count == stockOrders.Length,
                    "request copies caller collections and adds the selected car to owner roots");

                string slot;
                using (var db = new SqliteNative(save, true)) slot = db.Scalar("SELECT save_slot FROM operation_receipts LIMIT 1");
                string digest;
                using (var db = new SqliteNative(save, true)) digest = db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'");
                var binding = new TypedSaveSlotBinding(save, slot, migrated.Generation);
                var baseline = SqliteStateStore.ReadCheckoutBaseline(binding, migrated.OwnerReceipt, request);
                Check(baseline.Binding.Matches(binding) && ReferenceEquals(baseline.OwnerReceipt, migrated.OwnerReceipt),
                    "baseline retains the exact selected save binding and verified owner clocks");
                Check(baseline.Economy != null && baseline.Economy.TableName == "profile_economy" &&
                    baseline.ReceiptCount > 0 && baseline.OldestReceiptId != null && baseline.LatestReceiptOrder >= 0,
                    "baseline returns authenticated economy and bounded receipt window facts");
                using (var db = new SqliteNative(save, true))
                {
                    long Tail(string sql) => long.Parse(db.Scalar(sql), CultureInfo.InvariantCulture);
                    Check(baseline.PartOrderTail == Tail("SELECT COALESCE(MAX(owned_order),-1) FROM part_hardware") &&
                        baseline.UnitOrderTail == Tail("SELECT COALESCE(MAX(owned_order),-1) FROM loose_part_units") &&
                        baseline.DealerOrderTail == Tail("SELECT COALESCE(MAX(listing_order),-1) FROM parts_dealer_listings"),
                        "baseline returns each allocation high-water mark, including empty collections");
                }
                Check(baseline.Find("owners", carId) != null && baseline.Find("car_engine_links", carId) != null &&
                    baseline.Find("owner_active_tunes", carId) != null && baseline.Rows.Any(row => row.TableName == "installed_slots" && row.ReadText("owner_id") == carId),
                    "selected car root includes link, tune, binding and installed projection before-images");
                Check(baseline.Rows.Any(row => row.TableName == "installed_slots" && row.ReadText("owner_id") == carId &&
                    row.ReadText("slot") == "Brakes"), "selected car brakes are present in the installed projection");
                foreach (string asset in assets)
                    Check(baseline.Find("part_hardware", asset) != null && baseline.Find("part_conditions", asset) != null,
                        "explicit asset root and condition are selected: " + asset);
                var expectedHold = TypedCartHoldRecords.Capture(hold).Select(row => row.HashHex()).OrderBy(value => value);
                Check(expectedHold.SequenceEqual(baseline.Rows.Where(row => row.TableName.StartsWith("parts_cart_", StringComparison.Ordinal))
                    .Select(row => row.HashHex()).OrderBy(value => value)), "durable hold rows match the exact ordered facts and optional positions");
                int selectedOrder = stockOrders[0];
                Check(baseline.Rows.Any(row => row.TableName == "new_part_stock" && row.ReadInt64("stock_order") == selectedOrder) &&
                    baseline.Rows.Any(row => row.TableName == "new_part_aliases" && row.ReadInt64("stock_order") == selectedOrder),
                    "requested current stock and its definition alias are selected");
                string unrelatedAsset = profile.parts.Skip(assets.Length).First().instanceId;
                Check(baseline.Find("part_hardware", unrelatedAsset) == null &&
                    baseline.Rows.Count(row => row.TableName == "new_part_stock") == request.StockOrders.Count,
                    "before images omit real unrequested asset roots and stock rows");
                bool immutableRows = false, immutableRequest = false;
                try { ((IList<TypedStateRecord>)baseline.Rows).Add(baseline.Economy); } catch (NotSupportedException) { immutableRows = true; }
                try { ((IList<string>)request.AssetIds).Add("mutation"); } catch (NotSupportedException) { immutableRequest = true; }
                Check(immutableRows && immutableRequest, "baseline rows and request roots are immutable");

                using (var db = new SqliteNative(save, true))
                    Check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == digest &&
                        db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == migrated.Commit.ToString(CultureInfo.InvariantCulture),
                        "successful baseline read leaves selected save unchanged");
                void Unchanged(string label)
                {
                    using var db = new SqliteNative(save, true);
                    Check(db.Scalar("SELECT value FROM state_meta WHERE name='records_digest'") == digest &&
                        db.Scalar("SELECT value FROM state_meta WHERE name='commit_id'") == migrated.Commit.ToString(CultureInfo.InvariantCulture), label);
                }
                bool futureRejected = false;
                try
                {
                    var future = new SqliteStateOwnerReceipt(migrated.Commit + 1, migrated.Generation,
                        migrated.OwnerReceipt.LedgerRevision, migrated.OwnerReceipt.ContentRevision, migrated.OwnerReceipt.PhysicsIdentity);
                    SqliteStateStore.ReadCheckoutBaseline(binding, future, request);
                }
                catch (InvalidDataException) { futureRejected = true; }
                Check(futureRejected, "future owner fence is rejected");
                Unchanged("future fence rejection leaves database unchanged");
                bool staleRejected = false;
                try { SqliteStateStore.ReadCheckoutBaseline(new TypedSaveSlotBinding(save, slot, migrated.Generation + 1), migrated.OwnerReceipt, request); }
                catch (InvalidDataException) { staleRejected = true; }
                Check(staleRejected, "stale/reset-generation fence is rejected");
                Unchanged("stale fence rejection leaves database unchanged");

                var checkedRow = baseline.Rows.First(row => row.TableName == "part_hardware");
                CheckAssetChanges(profile, hold.lines.ToArray(), carId, binding, migrated.OwnerReceipt, Check);
                var tire = catalog.parts.First(part => part.category == PartCategory.Tires &&
                    part.reputationRequired <= profile.reputation && catalog.Fits(catalog.Spec(profile.SelectedCar.vehicleId), part));
                var tireLines = new[] { new PartCartLine { action = CartAction.NewSet, definitionId = tire.id } };
                CartReservations.Capture(profile, carId, tireLines);
                var afterLiveEdit = SqliteStateStore.ReadCheckoutBaseline(binding, migrated.OwnerReceipt, request);
                Check(profile.inventory.cart.lines[0].definitionId == tire.id && afterLiveEdit.Rows.Single(row =>
                    row.TableName == TypedCartHoldRecords.LinesTable).ReadText("definition_id") == hold.lines[0].definitionId,
                    "edited live cart and previously saved hold remain separate at the same ledger revision");
                CheckAssetChanges(profile, tireLines, carId, binding, migrated.OwnerReceipt, Check);
                Unchanged("scoped payment and worker before-image capture leave the save unchanged");

                using (var db = new SqliteNative(save))
                using (var update = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family=? AND record_key=?"))
                    update.Execute(new string('0', 64), checkedRow.TableName, checkedRow.RecordKey);
                bool hashRejected = false;
                try { SqliteStateStore.ReadCheckoutBaseline(binding, migrated.OwnerReceipt, request); }
                catch (InvalidDataException) { hashRejected = true; }
                Check(hashRejected, "same-version selected row hash mismatch is rejected");
                using (var db = new SqliteNative(save))
                using (var update = db.Prepare("UPDATE record_integrity SET row_hash_hex=? WHERE family=? AND record_key=?"))
                    update.Execute(checkedRow.HashHex(), checkedRow.TableName, checkedRow.RecordKey);
                var component = baseline.Rows.First(row => row.TableName == "components");
                void SetComponentDefinition(string definition)
                {
                    using var db = new SqliteNative(save);
                    using var update = db.Prepare("UPDATE components SET definition_id=? WHERE id=?");
                    update.Execute(definition, component.RecordKey);
                }
                SetComponentDefinition("mismatched-projection");
                bool projectionRejected = false;
                try { SqliteStateStore.ReadCheckoutBaseline(binding, migrated.OwnerReceipt, request); }
                catch (InvalidDataException) { projectionRejected = true; }
                finally { SetComponentDefinition(component.ReadText("definition_id")); }
                Check(projectionRejected, "same-version component projection drift is rejected");
                Check(SqliteStateStore.ReadSchema4(save, catalog).Commit == migrated.Commit, "strict reopen is intact after restoring the test corruption");
                CheckDetachedOwnerAndDraft(save, Path.Combine(root, "detached-owner.sqlite3"), catalog, slot, carId, Check);

                string marker = "S07 checkout baseline read RESULT PASS count=" + checks.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 checkout baseline read RESULT FAIL").AppendLine(error.ToString());
                throw;
            }
            finally
            {
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "checkout-baseline-read-checks.txt"), report.ToString(), Utf8);
            }
        }

        static void CheckDetachedOwnerAndDraft(string source, string copy, MechanicalCatalog catalog, string slot,
            string carId, Action<bool, string> check)
        {
            using (var original = new SqliteNative(source, true)) original.Backup(copy);
            var loaded = SqliteStateStore.ReadSchema4(copy, catalog);
            var profile = loaded.LoadedProfile;
            var engine = CartPreviewCharacterizationFixtures.DetachOwnedEngineToStorage(profile, carId);
            engine.parentVehicleId = "";
            var usedLine = new PartCartLine { action = CartAction.BuyUsed, definitionId = profile.inventory.cart.lines[0].definitionId };
            CartReservations.Capture(profile, carId, new[] { usedLine });
            SqliteStateStore.WriteSchema4Legacy(copy, SqliteStateStore.CaptureSchema4Legacy(profile, Application.version));
            SqliteStateStore.DrainBackups();
            var edited = SqliteStateStore.ReadSchema4(copy, catalog);
            var binding = new TypedSaveSlotBinding(copy, slot, edited.Generation);
            var request = new CheckoutBaselineRequest(carId, Array.Empty<string>(), new[] { engine.instanceId }, Array.Empty<int>());
            var before = SqliteStateStore.ReadCheckoutBaseline(binding, edited.OwnerReceipt, request);
            check(before.Find("engine_placements", engine.instanceId).ReadText("parent_vehicle_id") == "" &&
                before.Rows.Any(row => row.TableName == TypedFluidStateRecord.Table && row.ReadText("owner_id") == engine.instanceId && row.ReadText("owner_kind") == "engine"),
                "detached engine with an empty parent retains its exact placement and separate fluids");
            var savedLine = before.Rows.Single(row => row.TableName == TypedCartHoldRecords.LinesTable);
            check(savedLine.ReadInt64("action") == (int)CartAction.BuyUsed &&
                savedLine.Fields().Single(field => field.Name == "asset_id").Kind == TypedStateValueKind.Null,
                "a saved used draft without an asset identity stays visible without requesting a dealer root");
        }

        static void CheckAssetChanges(PlayerProfile profile, PartCartLine[] lines, string carId,
            TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected, Action<bool, string> check)
        {
            long now = checked(profile.lastEconomyUtcTicks + 1024);
            var input = CartQueryInput.Capture(lines);
            var policy = ValuationPolicy.Defaults();
            var query = OrderedCartQueryProjection.Evaluate(profile, carId, input, ReservedBuildContext.FromImportedResults(null),
                CartQueryPurpose.TotalOnly, CartQueryOutputRequest.None, policy, new CartQueryClockInput(now),
                true, false, includeReadProvenance: false).TotalResult;
            var payment = ScopedCartPayment.Apply(profile, carId, input, query, policy, now, now + 1);
            var request = CheckoutBaselineRequest.FromPayment(carId, payment);
            var before = Task.Run(() => SqliteStateStore.ReadCheckoutBaseline(binding, expected, request)).GetAwaiter().GetResult();
            var deltas = CheckoutPaidAssetValues.PrepareDeltas(payment, before);
            string definition = lines[0].definitionId;
            var root = deltas.Single(delta => delta.Key.TableName == TypedPartRecord.HardwareTable && delta.Before == null).After;
            string id = root.RecordKey;
            var condition = deltas.Single(delta => delta.Key.TableName == TypedPartRecord.ConditionTable && delta.Key.RecordKey == id).After;
            var children = deltas.Where(delta => delta.After?.TableName == TypedPartMemberRecord.Table &&
                TypedPartMemberRecord.ParentId(delta.After) == id).Select(delta => delta.After).ToArray();
            var restored = TypedPartRecord.Restore(root, condition, children, out long? order);
            check(order == before.PartOrderTail + 1 && restored.definitionId == definition && !profile.parts.Any(part => part.instanceId == id),
                "typed checkout appends the exact new " + definition + " at its durable allocation tail");
            var component = deltas.Single(delta => delta.After?.TableName == "components" && delta.After.RecordKey == id).After;
            check(component.ReadText("definition_id") == definition,
                "new owned part includes its relational component projection");
            if (lines[0].install)
            {
                string old = profile.SelectedCar.installed.slots.Single(slot => slot.slot == "Brakes").partInstanceId;
                var retained = deltas.Single(delta => delta.Key.TableName == TypedPartRecord.HardwareTable && delta.Key.RecordKey == old);
                check(retained.Before != null && retained.After.ReadInt64("location") == (int)PartLocation.Inventory &&
                    retained.Before.ReadInt64("owned_order") == retained.After.ReadInt64("owned_order") &&
                    !deltas.Any(delta => delta.Key.TableName == TypedPartRecord.ConditionTable && delta.Key.RecordKey == old),
                    "replaced brakes keep their original identity, order and condition");
            }
            else
            {
                check(restored.condition.tires.Length == 4 && children.All(row => row.ReadInt64("type_tag") == 14) &&
                    restored.condition.tires.Select(tire => tire.id).Distinct(StringComparer.Ordinal).Count() == 4,
                    "the paid tire set round-trips all four exact typed members");
                check(root.ReadText("owner_id") == "" && component.Fields().Single(field => field.Name == "owner_id").Kind == TypedStateValueKind.Null,
                    "storage hardware preserves the empty owner while the inventory projection uses SQL NULL");
            }
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name + ".");
            return args[index + 1];
        }
    }
}
#endif
