using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Detached, single-pack member exchange between fitted and loose ownership.</summary>
    internal sealed class TypedMemberInstallationWrite
    {
        internal const string CommandKind = "MemberInstallation";
        const int MaximumExchanges = 4;
        static readonly HashSet<string> AllowedTables = new HashSet<string>(StringComparer.Ordinal)
        {
            "part_hardware", "part_conditions", "part_members", "loose_part_units"
        };

        internal TypedSaveSlotBinding ExpectedBinding { get; }
        internal SqliteStateOwnerReceipt ExpectedOwner { get; }
        internal string CarId { get; }
        internal TypedStateRecord TargetPlacement { get; }
        internal TypedStateRecord TargetBinding { get; }
        internal IReadOnlyList<CheckoutRowDelta> Rows { get; }
        internal string OperationId { get; }
        internal TypedStateRecord OperationReceipt { get; }
        internal TypedStateRecord Schema8OperationReceipt { get; }
        internal SqliteStateOwnerReceipt NextOwner { get; }
        internal TypedMemberPurchase Purchase { get; }
        internal TypedGarageWriteWitness OwnerFacts { get; }
        internal string DetachedEngineId => TargetPlacement.TableName == TypedOwnerPlacementRecords.EnginePlacementTable
            ? TargetPlacement.RecordKey : null;

        internal TypedMemberInstallationWrite(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expectedOwner,
            string carId, TypedStateRecord targetPlacement, TypedStateRecord targetBinding,
            IReadOnlyList<CheckoutRowDelta> rows, string operationId, long acceptedTick, TypedMemberPurchase purchase = null,
            TypedGarageWriteWitness ownerFacts = null)
        {
            ExpectedBinding = binding ?? throw new ArgumentNullException(nameof(binding));
            ExpectedOwner = expectedOwner ?? throw new ArgumentNullException(nameof(expectedOwner));
            Purchase = purchase;
            if (binding.ResetGeneration != expectedOwner.Generation)
                throw new ArgumentException("Selected save binding does not match the expected owner.", nameof(binding));
            if (carId != null && string.IsNullOrWhiteSpace(carId)) throw new ArgumentException("Selected car identity must be null or nonblank.", nameof(carId));
            if (acceptedTick <= 0 || acceptedTick > DateTime.MaxValue.Ticks) throw new ArgumentOutOfRangeException(nameof(acceptedTick));
            var identity = new StateCommandIdentity(binding.SaveSlot, binding.ResetGeneration, operationId);

            TargetPlacement = targetPlacement ?? throw new ArgumentNullException(nameof(targetPlacement));
            TargetBinding = targetBinding ?? throw new ArgumentNullException(nameof(targetBinding));
            Schema4CheckoutTables.ValidateScopedRow(TargetPlacement);
            Schema4CheckoutTables.ValidateScopedRow(TargetBinding);
            if (TargetBinding.TableName != TypedOwnerPlacementRecords.BindingTable ||
                TargetPlacement.TableName != TypedOwnerPlacementRecords.CarLinkTable && TargetPlacement.TableName != TypedOwnerPlacementRecords.EnginePlacementTable)
                throw new ArgumentException("Member installation requires one exact fitted-pack binding and its owning placement.");
            string ownerId = TargetBinding.ReadText("owner_id");
            string partId = TargetBinding.ReadText("part_id");
            string placementCar = TargetPlacement.TableName == TypedOwnerPlacementRecords.CarLinkTable
                ? TargetPlacement.ReadText("car_id") : OptionalText(TargetPlacement, "parent_vehicle_id");
            string placementOwner = TargetPlacement.TableName == TypedOwnerPlacementRecords.CarLinkTable
                ? OptionalText(TargetPlacement, "engine_assembly_id") : TargetPlacement.ReadText("engine_id");
            bool placementMatchesCar = TargetPlacement.TableName == TypedOwnerPlacementRecords.CarLinkTable
                ? carId != null && placementCar == carId : string.IsNullOrEmpty(placementCar);
            if (TargetBinding.RecordKey != TypedStateEncoding.CompositeKey(
                    TypedStateField.Text("owner_id", ownerId), TypedStateField.Text("slot", TargetBinding.ReadText("slot"))) ||
                string.IsNullOrEmpty(ownerId) || string.IsNullOrEmpty(partId) || !placementMatchesCar ||
                (TargetPlacement.TableName == TypedOwnerPlacementRecords.CarLinkTable && ownerId != carId && ownerId != placementOwner) ||
                (TargetPlacement.TableName == TypedOwnerPlacementRecords.EnginePlacementTable && ownerId != placementOwner))
                throw new ArgumentException("Member installation placement and fitted-pack binding do not identify the selected car.");
            if (TargetPlacement.TableName == TypedOwnerPlacementRecords.EnginePlacementTable &&
                (string.IsNullOrEmpty(TargetPlacement.ReadText("engine_id")) || !string.IsNullOrEmpty(placementCar)))
                throw new ArgumentException("Engine placement must identify one detached engine.");
            if (Purchase != null && TargetPlacement.TableName != TypedOwnerPlacementRecords.EnginePlacementTable)
                throw new ArgumentException("Paid individual member purchase is limited to a detached stored engine.", nameof(purchase));
            if (ownerFacts != null && (ownerFacts.Car?.CarId != carId || ownerFacts.EngineId != DetachedEngineId ||
                purchase != null && purchase.CashBefore != ownerFacts.Cash))
                throw new ArgumentException("Reviewed garage facts do not match the selected car, target engine, or purchase balance.", nameof(ownerFacts));
            if (rows == null || rows.Count == 0) throw new ArgumentException("Member installation rows are required.", nameof(rows));

            var owned = new List<CheckoutRowDelta>(rows.Count);
            var keys = new HashSet<(string Table, string Key)>();
            foreach (var delta in rows)
            {
                if (delta == null) throw new ArgumentException("Member installation rows cannot contain null.", nameof(rows));
                var key = delta.Key;
                if (!AllowedTables.Contains(key.TableName) || !keys.Add((key.TableName, key.RecordKey)))
                    throw new ArgumentException("Member installation contains an out-of-scope or duplicate row.", nameof(rows));
                if (delta.Before != null) Schema4CheckoutTables.ValidateScopedRow(delta.Before);
                if (delta.After != null) Schema4CheckoutTables.ValidateScopedRow(delta.After);
                if (key.TableName == "part_hardware" && (delta.Before == null || delta.After == null || !Same(delta.Before, delta.After)))
                    throw new ArgumentException("Member installation must retain the exact hardware root.", nameof(rows));
                if (key.TableName == "part_conditions" && (delta.Before == null || delta.After == null))
                    throw new ArgumentException("Member installation requires before and after condition rows.", nameof(rows));
                owned.Add(delta);
            }

            var hardware = owned.Where(row => row.Key.TableName == "part_hardware").ToArray();
            var conditions = owned.Where(row => row.Key.TableName == "part_conditions").ToArray();
            if (hardware.Length != 1 || hardware[0].Key.RecordKey != partId || conditions.Length != 1 || conditions[0].Key.RecordKey != partId)
                throw new ArgumentException("Member installation is scoped to exactly one existing fitted part.", nameof(rows));
            string fittedDefinition = hardware[0].Before.ReadText("definition_id");
            string fittedSlot = hardware[0].Before.ReadText("slot");
            if (!SameConditionExceptServiceAggregate(conditions[0].Before, conditions[0].After))
                throw new ArgumentException("Member installation may update only the pack's aggregate condition and service note.", nameof(rows));
            if (OptionalInt(conditions[0].Before, "members_present") != 1 || OptionalInt(conditions[0].After, "members_present") != 1)
                throw new ArgumentException("Member installation requires a present, non-null fitted member collection.", nameof(rows));

            var memberRows = owned.Where(row => row.Key.TableName == "part_members").ToArray();
            var looseRows = owned.Where(row => row.Key.TableName == TypedPartInventoryRecords.LooseTable).ToArray();
            bool paidPurchase = Purchase != null;
            if (memberRows.Length < 2 || memberRows.Length > 132 ||
                (!paidPurchase && (looseRows.Length < 2 || looseRows.Length > MaximumExchanges * 2)) ||
                (paidPurchase && looseRows.Length != 1))
                throw new ArgumentException("Member installation requires complete pack rows and up to four loose-member exchanges.", nameof(rows));
            if (!paidPurchase && looseRows.Length % 2 != 0) throw new ArgumentException("Each exchange consumes and returns one loose member.", nameof(rows));
            int exchanges = paidPurchase ? 1 : looseRows.Length / 2;

            var beforeFitted = new HashSet<string>(StringComparer.Ordinal);
            var afterFitted = new HashSet<string>(StringComparer.Ordinal);
            var incomingIds = new HashSet<string>(StringComparer.Ordinal);
            var outgoingIds = new HashSet<string>(StringComparer.Ordinal);
            var incomingPositions = new HashSet<long>();
            var outgoingPositions = new HashSet<long>();
            var incomingByPosition = new Dictionary<long, TypedStateRecord>();
            var outgoingByPosition = new Dictionary<long, TypedStateRecord>();
            var purchasedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var delta in memberRows)
            {
                if (delta.After == null || delta.After.ReadText("member_id") != delta.Key.RecordKey ||
                    delta.Before != null && (delta.Before.RecordKey != delta.Key.RecordKey || delta.Before.ReadText("member_id") != delta.Key.RecordKey))
                    throw new ArgumentException("Member rows must preserve each physical member identity.", nameof(rows));
                string beforeParent = delta.Before == null ? null : OptionalText(delta.Before, "part_id");
                string afterParent = OptionalText(delta.After, "part_id");
                long? beforeOrder = delta.Before == null ? null : OptionalLong(delta.Before, "member_order");
                long? afterOrder = OptionalLong(delta.After, "member_order");
                if (paidPurchase && delta.Before == null && afterParent == partId && afterOrder.HasValue)
                {
                    if (delta.Key.RecordKey != Purchase.NewMemberId || OptionalText(delta.After, "element_definition_id") != Purchase.DefinitionId ||
                        !incomingPositions.Add(afterOrder.Value) || !incomingByPosition.TryAdd(afterOrder.Value, delta.After))
                        throw new ArgumentException("Purchased member identity, definition or fitted position differs from the purchase evidence.", nameof(rows));
                    purchasedIds.Add(delta.Key.RecordKey);
                    afterFitted.Add(delta.Key.RecordKey);
                }
                else if (beforeParent == null && beforeOrder == null && afterParent == partId && afterOrder.HasValue)
                {
                    incomingIds.Add(delta.Key.RecordKey);
                    if (!SameMemberExceptPlacement(delta.Before, delta.After, allowTireContactReset: true, allowDefinitionChange: true) ||
                        !incomingPositions.Add(afterOrder.Value) || !incomingByPosition.TryAdd(afterOrder.Value, delta.After))
                        throw new ArgumentException("Incoming member identity, condition and tire history must be preserved while assigning a unique fitted position.", nameof(rows));
                    if (delta.Before.ReadInt64("type_tag") == TypedPartMemberRecord.TireTypeTag && delta.After.ReadInt64("tire_last_contact_work_j_bits") != BitConverter.DoubleToInt64Bits(0d))
                        throw new ArgumentException("Installing a stored tire must reset only its last-contact-work accumulator.", nameof(rows));
                }
                else if (beforeParent == partId && beforeOrder.HasValue && afterParent == null && afterOrder == null)
                {
                    outgoingIds.Add(delta.Key.RecordKey);
                    // A stock tire may inherit the pack definition while fitted.
                    // Its loose wrapper records that same effective definition.
                    bool materializedTireDefinition = fittedSlot == "Tires" &&
                        delta.Before.ReadInt64("type_tag") == TypedPartMemberRecord.TireTypeTag &&
                        string.IsNullOrEmpty(OptionalText(delta.Before, "element_definition_id")) &&
                        OptionalText(delta.After, "element_definition_id") == fittedDefinition;
                    if (!SameMemberExceptPlacement(delta.Before, delta.After, allowTireContactReset: false, allowDefinitionChange: materializedTireDefinition) ||
                        delta.Before.ReadInt64("cylinder") != delta.After.ReadInt64("cylinder") || delta.Before.ReadInt64("valve") != delta.After.ReadInt64("valve") ||
                        !outgoingPositions.Add(beforeOrder.Value) || !outgoingByPosition.TryAdd(beforeOrder.Value, delta.Before))
                        throw new ArgumentException("Returned member identity, condition, type and physical position must be preserved.", nameof(rows));
                }
                else if (beforeParent == partId && beforeOrder.HasValue && afterParent == partId && afterOrder.HasValue)
                {
                    if (!Same(delta.Before, delta.After)) throw new ArgumentException("Unchanged fitted members must retain their exact physical row.", nameof(rows));
                    beforeFitted.Add(delta.Key.RecordKey); afterFitted.Add(delta.Key.RecordKey);
                }
                else throw new ArgumentException("Member rows must exchange fitted ownership with loose ownership on this one pack.", nameof(rows));
                if (beforeParent == partId) beforeFitted.Add(delta.Key.RecordKey);
                if (afterParent == partId) afterFitted.Add(delta.Key.RecordKey);
            }
            if ((!paidPurchase && incomingIds.Count != exchanges) || (paidPurchase && (incomingIds.Count != 0 || purchasedIds.Count != 1 || Purchase.NewMemberId == null)) ||
                outgoingIds.Count != exchanges || beforeFitted.Count != afterFitted.Count ||
                incomingIds.Intersect(outgoingIds, StringComparer.Ordinal).Any() || !incomingPositions.SetEquals(outgoingPositions))
                throw new ArgumentException("Member installation must include the complete before and after fitted member groups.", nameof(rows));
            foreach (long position in incomingPositions)
            {
                var incoming = incomingByPosition[position];
                var outgoing = outgoingByPosition[position];
                if (incoming.ReadInt64("type_tag") != outgoing.ReadInt64("type_tag") || incoming.ReadText("role") != outgoing.ReadText("role") ||
                    incoming.ReadInt64("type_tag") != TypedPartMemberRecord.TireTypeTag &&
                    (incoming.ReadInt64("cylinder") != outgoing.ReadInt64("cylinder") || incoming.ReadInt64("valve") != outgoing.ReadInt64("valve")))
                    throw new ArgumentException("Incoming member does not match the displaced fitted position and concrete role.", nameof(rows));
            }

            foreach (var delta in looseRows)
            {
                bool consumed = !paidPurchase && delta.Before != null && delta.After == null && incomingIds.Contains(delta.Key.RecordKey);
                bool returned = delta.Before == null && delta.After != null && outgoingIds.Contains(delta.Key.RecordKey);
                if (!consumed && !returned)
                    throw new ArgumentException("Loose-unit changes must consume incoming members and return displaced members only.", nameof(rows));
                if (delta.Before != null && delta.Before.ReadText("member_id") != delta.Key.RecordKey ||
                    delta.After != null && delta.After.ReadText("member_id") != delta.Key.RecordKey)
                    throw new ArgumentException("Loose-unit wrapper identity must match its physical member.", nameof(rows));
                var pairedMember = memberRows.Single(row => row.Key.RecordKey == delta.Key.RecordKey);
                var physical = pairedMember.Before;
                TypedStateRecord wrapper = consumed ? delta.Before : delta.After;
                string memberDefinition = OptionalText(physical, "element_definition_id");
                if (returned && string.IsNullOrEmpty(memberDefinition) && (fittedSlot == "Tires" || fittedSlot == "Wheels"))
                    memberDefinition = fittedDefinition;
                if (!string.IsNullOrEmpty(memberDefinition) && wrapper.ReadText("definition_id") != memberDefinition ||
                    wrapper.ReadInt64("tire_unit") != (physical.ReadInt64("type_tag") == TypedPartMemberRecord.TireTypeTag ? 1 : 0))
                    throw new ArgumentException("Loose wrapper definition and tire subtype must match the member being exchanged.", nameof(rows));
                if (consumed)
                {
                    string installedDefinition = OptionalText(pairedMember.After, "element_definition_id");
                    bool definitionIsAssigned = fittedSlot == "Tires" || fittedSlot == "Wheels";
                    if (definitionIsAssigned && installedDefinition != wrapper.ReadText("definition_id") ||
                        !definitionIsAssigned && !string.IsNullOrEmpty(installedDefinition) && installedDefinition != wrapper.ReadText("definition_id"))
                        throw new ArgumentException("Incoming member definition does not match its fitted specification and loose wrapper.", nameof(rows));
                }
                long? returnedOrder = returned ? OptionalLong(delta.After, "owned_order") : null;
                if (returned && (!returnedOrder.HasValue || returnedOrder.Value < 0))
                    throw new ArgumentException("Returned loose members require an append ownership order.", nameof(rows));
                if (consumed && OptionalLong(delta.Before, "owned_order") == null)
                    throw new ArgumentException("Consumed loose members must be owned inventory, not dealer stock.", nameof(rows));
            }
            if (looseRows.Select(row => row.Key.RecordKey).Distinct(StringComparer.Ordinal).Count() != looseRows.Length ||
                incomingIds.Intersect(outgoingIds, StringComparer.Ordinal).Any())
                throw new ArgumentException("Member identities cannot occupy both fitted and loose ownership in one command.", nameof(rows));
            var returnedOrders = looseRows.Where(row => row.After != null).Select(row => OptionalLong(row.After, "owned_order").Value).OrderBy(value => value).ToArray();
            if (returnedOrders.Where((value, index) => value != index).Any())
                throw new ArgumentException("Returned loose members require contiguous relative append ordinals starting at zero.", nameof(rows));
            if (Purchase != null && (Purchase.DefinitionId != fittedDefinition ||
                Purchase.MemberCount != beforeFitted.Count ||
                Purchase.Quote.Cost != checked(Purchase.BasePrice + Purchase.Quote.Fee) ||
                Purchase.Quote.LocalUnits + Purchase.Quote.ExpressUnits != 1 || Purchase.CashAfter != Purchase.CashBefore - Purchase.Quote.Cost ||
                Purchase.MarketGeneration != Purchase.VehicleStockGeneration))
                throw new ArgumentException("Paid member purchase pack, quote, cash, or market source is inconsistent.", nameof(purchase));

            CarId = carId;
            Rows = owned.AsReadOnly();
            OwnerFacts = ownerFacts;
            OperationId = identity.OperationId;
            NextOwner = new SqliteStateOwnerReceipt(checked(expectedOwner.CommitId + 1), expectedOwner.Generation,
                checked(expectedOwner.LedgerRevision + 1), expectedOwner.ContentRevision, expectedOwner.PhysicsIdentity);
            using var sha = SHA256.Create();
            byte[] original = sha.ComputeHash(CanonicalIntent(identity, TargetPlacement, TargetBinding, Rows, Purchase));
            OperationReceipt = CreateReceipt(identity, acceptedTick, sha, original, 1);
            if (OwnerFacts != null)
            {
                var context = new TypedStateRecord("member_installation_garage_base", "v2", new[]
                {
                    TypedStateField.Blob("original_intent", original),
                    CarId == null ? TypedStateField.Null("selected_car_id") : TypedStateField.Text("selected_car_id", CarId)
                });
                Schema8OperationReceipt = CreateReceipt(identity, acceptedTick, sha,
                    OwnerFacts.BindIntent("member_installation_garage_intent", context.HashBytes()), 2);
            }
        }

        TypedStateRecord CreateReceipt(StateCommandIdentity identity, long acceptedTick, SHA256 sha, byte[] intent, int version)
        {
            return new TypedStateRecord(TypedCheckoutReceiptRecords.OperationTable,
                TypedCheckoutReceiptRecords.Key(identity), new[]
                {
                    TypedStateField.Text("save_slot", identity.SaveSlot),
                    TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                    TypedStateField.Text("operation_id", identity.OperationId),
                    TypedStateField.Text("command_kind", CommandKind),
                    TypedStateField.Int64("intent_version", version),
                    TypedStateField.Text("intent_hex", TypedStateEncoding.ToLowerHex(intent)),
                    TypedStateField.Text("intent_sha256_hex", TypedStateEncoding.ToLowerHex(sha.ComputeHash(intent))),
                    TypedStateField.Int64("ledger_revision_before", ExpectedOwner.LedgerRevision),
                    TypedStateField.Int64("ledger_revision_after", NextOwner.LedgerRevision),
                    TypedStateField.Int64("storage_commit_before", ExpectedOwner.CommitId),
                    TypedStateField.Int64("storage_commit_after", NextOwner.CommitId),
                    TypedStateField.Int64("content_revision", ExpectedOwner.ContentRevision),
                    TypedStateField.Text("physics_identity", ExpectedOwner.PhysicsIdentity),
                    TypedStateField.Int64("committed_utc_ticks", acceptedTick),
                    TypedStateField.Null("domain_receipt_id")
                });
        }

        static byte[] CanonicalIntent(StateCommandIdentity identity, TypedStateRecord placement,
            TypedStateRecord binding, IReadOnlyList<CheckoutRowDelta> rows, TypedMemberPurchase purchase)
        {
            var fields = new List<TypedStateField>
            {
                TypedStateField.Text("save_slot", identity.SaveSlot),
                TypedStateField.Int64("reset_generation", identity.ResetGeneration),
                TypedStateField.Text("operation_id", identity.OperationId),
                TypedStateField.Blob("target_placement", placement.CanonicalBytes()),
                TypedStateField.Blob("target_binding", binding.CanonicalBytes()),
                TypedStateField.Int64("row_count", rows.Count)
            };
            if (purchase != null) fields.AddRange(purchase.CanonicalFields());
            int index = 0;
            foreach (var delta in rows.OrderBy(row => row.Key.TableName, StringComparer.Ordinal).ThenBy(row => row.Key.RecordKey, StringComparer.Ordinal))
            {
                var key = new[] { TypedStateField.Text("table", delta.Key.TableName), TypedStateField.Text("record_key", delta.Key.RecordKey) };
                string composite = TypedStateEncoding.CompositeKey(key);
                var row = new TypedStateRecord("member_installation_intent_row", composite, new[]
                {
                    delta.Before == null ? TypedStateField.Null("before") : TypedStateField.Blob("before", delta.Before.CanonicalBytes()),
                    delta.After == null ? TypedStateField.Null("after") : TypedStateField.Blob("after", delta.After.CanonicalBytes())
                });
                fields.Add(TypedStateField.Blob("row_" + index.ToString("D4", CultureInfo.InvariantCulture), row.CanonicalBytes()));
                index++;
            }
            return new TypedStateRecord("member_installation_intent", "v1", fields).CanonicalBytes();
        }

        static int? OptionalInt(TypedStateRecord row, string name)
        {
            var field = row.Fields().Single(value => value.Name == name);
            if (field.Kind == TypedStateValueKind.Null) return null;
            if (field.Kind != TypedStateValueKind.Int64 || field.Int64Value < int.MinValue || field.Int64Value > int.MaxValue)
                throw new InvalidDataException("Invalid optional integer field " + name + ".");
            return (int)field.Int64Value;
        }

        static long? OptionalLong(TypedStateRecord row, string name)
        {
            var field = row.Fields().Single(value => value.Name == name);
            if (field.Kind == TypedStateValueKind.Null) return null;
            if (field.Kind != TypedStateValueKind.Int64) throw new InvalidDataException("Invalid optional integer field " + name + ".");
            return field.Int64Value;
        }

        static string OptionalText(TypedStateRecord row, string name)
        {
            var field = row.Fields().Single(value => value.Name == name);
            return field.Kind == TypedStateValueKind.Null ? null : row.ReadText(name);
        }

        static bool Same(TypedStateRecord left, TypedStateRecord right)
            => left != null && right != null && left.CanonicalBytes().AsSpan().SequenceEqual(right.CanonicalBytes());

        static bool SameMemberExceptPlacement(TypedStateRecord left, TypedStateRecord right, bool allowTireContactReset, bool allowDefinitionChange)
        {
            var ignored = new HashSet<string>(StringComparer.Ordinal) { "part_id", "member_order", "cylinder", "valve" };
            if (allowTireContactReset && left.ReadInt64("type_tag") == TypedPartMemberRecord.TireTypeTag) ignored.Add("tire_last_contact_work_j_bits");
            if (allowDefinitionChange) ignored.Add("element_definition_id");
            var a = left.Fields().Where(field => !ignored.Contains(field.Name)).ToArray();
            var b = right.Fields().Where(field => !ignored.Contains(field.Name)).ToArray();
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].Name != b[i].Name || a[i].Kind != b[i].Kind) return false;
                switch (a[i].Kind)
                {
                    case TypedStateValueKind.Null: break;
                    case TypedStateValueKind.Text: if (!string.Equals(a[i].TextValue, b[i].TextValue, StringComparison.Ordinal)) return false; break;
                    case TypedStateValueKind.Int64: if (a[i].Int64Value != b[i].Int64Value) return false; break;
                    case TypedStateValueKind.Blob: if (!a[i].BlobCopy().AsSpan().SequenceEqual(b[i].BlobCopy())) return false; break;
                    default: return false;
                }
            }
            return true;
        }

        static bool SameConditionExceptServiceAggregate(TypedStateRecord left, TypedStateRecord right)
        {
            var allowed = new HashSet<string>(StringComparer.Ordinal) { "health_bits", "failed", "failure_reason", "service_count", "last_service" };
            var a = left.Fields().Where(field => !allowed.Contains(field.Name)).ToArray();
            var b = right.Fields().Where(field => !allowed.Contains(field.Name)).ToArray();
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].Name != b[i].Name || a[i].Kind != b[i].Kind) return false;
                switch (a[i].Kind)
                {
                    case TypedStateValueKind.Null: break;
                    case TypedStateValueKind.Text: if (!string.Equals(a[i].TextValue, b[i].TextValue, StringComparison.Ordinal)) return false; break;
                    case TypedStateValueKind.Int64: if (a[i].Int64Value != b[i].Int64Value) return false; break;
                    case TypedStateValueKind.Blob: if (!a[i].BlobCopy().AsSpan().SequenceEqual(b[i].BlobCopy())) return false; break;
                    default: return false;
                }
            }
            return true;
        }
    }

    /// <summary>Detached immutable payment and market witness for one purchased fitted member.</summary>
    internal sealed class TypedMemberPurchase
    {
        internal readonly string DefinitionId, NewMemberId;
        internal readonly bool IsPreview;
        internal readonly CartApplyQuote Quote;
        internal readonly CartApplySupplyDelta[] StockDeltas, HoldDeltas;
        internal readonly IndividualMemberActiveHoldWitness[] ActiveHolds;
        internal readonly int CashBefore, CashAfter, BasePrice;
        internal readonly int MemberCount, ShelfOrdinal, ShelfUnits, ShelfDeliveryPercent;
        internal readonly long MarketGeneration, VehicleStockGeneration;
        internal readonly int EffectiveAvailableUnits;
        internal readonly string[] ShelfDefinitions;

        TypedMemberPurchase(IndividualMemberPurchaseEvidence evidence)
        {
            if (evidence == null) throw new ArgumentNullException(nameof(evidence));
            DefinitionId = evidence.DefinitionId;
            NewMemberId = evidence.NewMemberId;
            IsPreview = evidence.IsPreview;
            Quote = evidence.Quote ?? throw new ArgumentException("Paid member installation quote is missing.", nameof(evidence));
            StockDeltas = evidence.StockDeltas == null ? Array.Empty<CartApplySupplyDelta>() : (CartApplySupplyDelta[])evidence.StockDeltas.Clone();
            HoldDeltas = evidence.HoldDeltas == null ? Array.Empty<CartApplySupplyDelta>() : (CartApplySupplyDelta[])evidence.HoldDeltas.Clone();
            ActiveHolds = evidence.ActiveHolds == null ? Array.Empty<IndividualMemberActiveHoldWitness>() : (IndividualMemberActiveHoldWitness[])evidence.ActiveHolds.Clone();
            CashBefore = evidence.CashBefore;
            CashAfter = evidence.CashAfter;
            BasePrice = evidence.BasePrice;
            MemberCount = evidence.MemberCount;
            MarketGeneration = evidence.MarketGeneration;
            VehicleStockGeneration = evidence.VehicleStockGeneration;
            ShelfOrdinal = evidence.ShelfOrdinal;
            ShelfUnits = evidence.ShelfUnits;
            ShelfDeliveryPercent = evidence.ShelfDeliveryPercent;
            EffectiveAvailableUnits = evidence.EffectiveAvailableUnits;
            ShelfDefinitions = evidence.ShelfDefinitions == null ? Array.Empty<string>() : (string[])evidence.ShelfDefinitions.Clone();
            if (IsPreview || string.IsNullOrEmpty(DefinitionId) || string.IsNullOrEmpty(NewMemberId) || BasePrice < 0 || MemberCount < 1 || CashBefore < 0 || CashAfter < 0 ||
                MarketGeneration < 0 || VehicleStockGeneration < 0 || ShelfOrdinal < -1 || ShelfUnits < 0 ||
                ShelfDeliveryPercent < 5 || ShelfDeliveryPercent > 10 || EffectiveAvailableUnits < 0 || ShelfDefinitions.Any(string.IsNullOrEmpty) ||
                ActiveHolds.Any(hold => hold == null || string.IsNullOrEmpty(hold.DefinitionId) || hold.SupplyOrdinal < 0 || hold.Units < 0) ||
                ActiveHolds.Select(hold => hold.SupplyOrdinal).Distinct().Count() != ActiveHolds.Length)
                throw new ArgumentException("Paid member installation evidence is invalid.", nameof(evidence));
        }

        internal static TypedMemberPurchase Capture(IndividualMemberPurchaseEvidence evidence) => new TypedMemberPurchase(evidence);

        internal IEnumerable<TypedStateField> CanonicalFields()
        {
            yield return TypedStateField.Text("purchase_definition_id", DefinitionId);
            yield return TypedStateField.Text("purchase_member_id", NewMemberId);
            yield return TypedStateField.Int64("purchase_is_preview", IsPreview ? 1 : 0);
            yield return TypedStateField.Int64("purchase_base_price", BasePrice);
            yield return TypedStateField.Int64("purchase_member_count", MemberCount);
            yield return TypedStateField.Int64("purchase_cost", Quote.Cost);
            yield return TypedStateField.Int64("purchase_fee", Quote.Fee);
            yield return TypedStateField.Int64("purchase_local_units", Quote.LocalUnits);
            yield return TypedStateField.Int64("purchase_express_units", Quote.ExpressUnits);
            yield return TypedStateField.Int64("purchase_cash_before", CashBefore);
            yield return TypedStateField.Int64("purchase_cash_after", CashAfter);
            yield return TypedStateField.Int64("purchase_market_generation", MarketGeneration);
            yield return TypedStateField.Int64("purchase_vehicle_stock_generation", VehicleStockGeneration);
            yield return TypedStateField.Int64("purchase_shelf_ordinal", ShelfOrdinal);
            yield return TypedStateField.Int64("purchase_shelf_units", ShelfUnits);
            yield return TypedStateField.Int64("purchase_shelf_delivery_percent", ShelfDeliveryPercent);
            yield return TypedStateField.Int64("purchase_effective_available_units", EffectiveAvailableUnits);
            yield return TypedStateField.Int64("purchase_shelf_definition_count", ShelfDefinitions.Length);
            for (int i = 0; i < ShelfDefinitions.Length; i++) yield return TypedStateField.Text("purchase_shelf_definition_" + i.ToString("D3", CultureInfo.InvariantCulture), ShelfDefinitions[i]);
            yield return TypedStateField.Int64("purchase_active_hold_count", ActiveHolds.Length);
            for (int i = 0; i < ActiveHolds.Length; i++)
            {
                string key = "purchase_active_hold_" + i.ToString("D3", CultureInfo.InvariantCulture);
                yield return TypedStateField.Int64(key + "_supply_ordinal", ActiveHolds[i].SupplyOrdinal);
                yield return TypedStateField.Text(key + "_definition_id", ActiveHolds[i].DefinitionId);
                yield return TypedStateField.Int64(key + "_generation", ActiveHolds[i].Generation);
                yield return TypedStateField.Int64(key + "_units", ActiveHolds[i].Units);
            }
            foreach (var field in AddDeltas("purchase_stock_delta", StockDeltas)) yield return field;
            foreach (var field in AddDeltas("purchase_hold_delta", HoldDeltas)) yield return field;

            IEnumerable<TypedStateField> AddDeltas(string prefix, CartApplySupplyDelta[] deltas)
            {
                yield return TypedStateField.Int64(prefix + "_count", deltas.Length);
                for (int i = 0; i < deltas.Length; i++)
                {
                    var delta = deltas[i];
                    string key = prefix + "_" + i.ToString("D3", CultureInfo.InvariantCulture);
                    yield return TypedStateField.Int64(key + "_group", delta.IdentityGroup);
                    yield return TypedStateField.Int64(key + "_before", delta.Before);
                    yield return TypedStateField.Int64(key + "_after", delta.After);
                    yield return TypedStateField.Int64(key + "_is_hold", delta.IsHold ? 1 : 0);
                    yield return TypedStateField.Int64(key + "_position_count", delta.Positions.Length);
                    for (int j = 0; j < delta.Positions.Length; j++) yield return TypedStateField.Int64(key + "_position_" + j.ToString("D3", CultureInfo.InvariantCulture), delta.Positions[j]);
                }
            }
        }
    }
}
