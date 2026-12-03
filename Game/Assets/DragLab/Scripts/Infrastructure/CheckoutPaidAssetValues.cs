using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Builds immutable schema-4 rows for the physical assets touched by a payable checkout.</summary>
    internal static class CheckoutPaidAssetValues
    {
        internal static IReadOnlyList<CheckoutRowDelta> PrepareDeltas(ScopedCartPayment payment, CheckoutDurableBaseline baseline)
        {
            if (payment == null) throw new ArgumentNullException(nameof(payment));
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            var parts = payment.Changes.Parts;
            var units = payment.Changes.Units;
            var listings = payment.Changes.Dealer;
            var candidateRoots = parts.Cast<CartApplyRecordSnapshot>().Concat(units).Concat(listings)
                .Select(entry => payment.ResolveIdentity(entry.Identity)).ToHashSet(StringComparer.Ordinal);
            var requested = baseline.Request.AssetIds.ToHashSet(StringComparer.Ordinal);
            if (!candidateRoots.IsSubsetOf(requested))
                throw Invalid("Durable checkout baseline is missing a changed asset key.");
            foreach (var generated in payment.Changes.Identities)
            {
                string id = payment.ResolveIdentity(CartApplyIdentityRef.Virtual(generated.TokenOrdinal));
                if (!requested.Contains(id) || baseline.Find("owners", id) != null ||
                    baseline.Find(TypedPartRecord.HardwareTable, id) != null || baseline.Find(TypedPartMemberRecord.Table, id) != null)
                    throw Invalid("A newly allocated checkout identity is missing its durable absence proof.");
            }

            var partOrders = PlanOrders(payment, baseline, parts, TypedPartRecord.HardwareTable, "owned_order", baseline.PartOrderTail);
            var unitOrders = PlanOrders(payment, baseline, units, TypedPartInventoryRecords.LooseTable, "owned_order", baseline.UnitOrderTail);
            var dealerOrders = PlanOrders(payment, baseline, listings, TypedPartInventoryRecords.DealerTable, "listing_order", baseline.DealerOrderTail);
            var after = Capture(payment, id => Order(partOrders, id), id => Order(unitOrders, id), id => Order(dealerOrders, id))
                .ToDictionary(row => (row.TableName, row.RecordKey));

            var before = new Dictionary<(string Table, string Key), TypedStateRecord>();
            foreach (var row in baseline.Rows)
                if (IsAffectedAsset(row, candidateRoots)) before.Add((row.TableName, row.RecordKey), row);
            var deltas = new List<CheckoutRowDelta>(before.Count + after.Count);
            foreach (var key in before.Keys.Union(after.Keys))
            {
                before.TryGetValue(key, out var prior);
                after.TryGetValue(key, out var next);
                if (prior == null || next == null || !prior.CanonicalBytes().AsSpan().SequenceEqual(next.CanonicalBytes()))
                    deltas.Add(new CheckoutRowDelta(prior, next));
            }
            return deltas.AsReadOnly();
        }

        static bool IsAffectedAsset(TypedStateRecord row, HashSet<string> roots)
        {
            switch (row.TableName)
            {
                case TypedPartRecord.HardwareTable:
                case TypedPartRecord.ConditionTable:
                case TypedPartInventoryRecords.LooseTable:
                case TypedPartInventoryRecords.DealerTable:
                case "components": return roots.Contains(row.RecordKey);
                case TypedPartMemberRecord.Table:
                    return roots.Contains(row.RecordKey) || roots.Contains(TypedPartMemberRecord.ParentId(row));
                default: return false;
            }
        }

        static Dictionary<string, long> PlanOrders(ScopedCartPayment payment, CheckoutDurableBaseline baseline,
            IEnumerable<CartApplyRecordSnapshot> snapshots, string table, string field, long tail)
        {
            var values = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var snapshot in snapshots.Where(row => !row.Deleted).OrderBy(row => row.InsertionOrdinal))
            {
                string id = payment.ResolveIdentity(snapshot.Identity);
                var prior = baseline.Find(table, id)?.Fields().Single(value => value.Name == field);
                bool retained = snapshot.InsertionOrdinal < 0 && prior?.Kind == TypedStateValueKind.Int64;
                if (snapshot.InsertionOrdinal < 0 && !retained)
                    throw Invalid("A retained checkout asset is missing its durable order.");
                values.Add(id, retained ? prior.Int64Value : checked(++tail));
            }
            return values;
        }

        static long? Order(Dictionary<string, long> values, string id)
            => values.TryGetValue(id, out long value) ? value : (long?)null;

        internal static IReadOnlyList<TypedStateRecord> Capture(ScopedCartPayment payment,
            Func<string, long?> ownedPartOrdinal, Func<string, long?> ownedUnitOrdinal,
            Func<string, long?> dealerOrdinal)
        {
            if (payment == null) throw new ArgumentNullException(nameof(payment));
            if (ownedPartOrdinal == null) throw new ArgumentNullException(nameof(ownedPartOrdinal));
            if (ownedUnitOrdinal == null) throw new ArgumentNullException(nameof(ownedUnitOrdinal));
            if (dealerOrdinal == null) throw new ArgumentNullException(nameof(dealerOrdinal));

            var rows = new List<TypedStateRecord>();
            var parts = new Dictionary<string, CartApplyPartSnapshot>(StringComparer.Ordinal);
            var units = new Dictionary<string, CartApplyUnitSnapshot>(StringComparer.Ordinal);
            var dealer = payment.Changes.Dealer ?? Array.Empty<CartApplyDealerSnapshot>();

            foreach (CartApplyPartSnapshot part in payment.Changes.Parts ?? Array.Empty<CartApplyPartSnapshot>())
                if (!part.Deleted) AddPart(parts, payment.ResolveIdentity(part.InstanceId), part);
            foreach (CartApplyUnitSnapshot unit in payment.Changes.Units ?? Array.Empty<CartApplyUnitSnapshot>())
                if (!unit.Deleted) AddUnit(units, payment.ResolveIdentity(unit.Identity), unit);
            foreach (CartApplyDealerSnapshot listing in dealer)
            {
                if (listing.Deleted) continue;
                if (listing.IsUnit)
                {
                    if (listing.Unit == null) throw Invalid("Dealer unit is missing its physical snapshot.");
                    AddUnit(units, payment.ResolveIdentity(listing.Identity), listing.Unit);
                }
                else
                {
                    if (listing.Part == null) throw Invalid("Dealer part is missing its physical snapshot.");
                    AddPart(parts, payment.ResolveIdentity(listing.Identity), listing.Part);
                }
            }

            foreach (var pair in parts)
            {
                string id = pair.Key;
                PartInstance value = RestorePart(pair.Value, payment);
                long? ownedOrder = ownedPartOrdinal(id);
                rows.Add(TypedPartRecord.CaptureHardware(value, ownedOrder));
                rows.Add(TypedPartRecord.CaptureCondition(id, value.condition));
                rows.AddRange(TypedPartRecord.CaptureMembers(value));
                if (ownedOrder.HasValue)
                    rows.Add(new TypedStateRecord("components", id, new[]
                    {
                        TypedStateField.Text("id", id),
                        TypedStateField.Text("definition_id", value.definitionId),
                        SqlitePhysicalPartRow.TextField("owner_id", string.IsNullOrEmpty(value.ownerId) ? null : value.ownerId),
                        TypedStateField.Int64("location", (int)value.location)
                    }));
            }

            foreach (var pair in units)
            {
                LooseEngineElement value = RestoreUnit(pair.Value, payment);
                rows.Add(TypedPartInventoryRecords.CaptureLoose(value, ownedUnitOrdinal(pair.Key)));
                rows.Add(TypedPartMemberRecord.Capture(value.element, null, null));
            }

            foreach (CartApplyDealerSnapshot listing in dealer)
                if (!listing.Deleted)
                {
                    DealerStock value = listing.IsUnit
                        ? new DealerStock { isUnit = true, unit = RestoreUnit(listing.Unit, payment), paidPrice = listing.PaidPrice }
                        : new DealerStock { part = RestorePart(listing.Part, payment), paidPrice = listing.PaidPrice };
                    string id = payment.ResolveIdentity(listing.Identity);
                    long? order = dealerOrdinal(id);
                    if (!order.HasValue) throw Invalid("A surviving dealer listing requires its caller-supplied ordinal.");
                    rows.Add(TypedPartInventoryRecords.CaptureDealer(value, order.Value));
                }
            return rows.AsReadOnly();
        }

        static void AddPart(Dictionary<string, CartApplyPartSnapshot> values, string id, CartApplyPartSnapshot value)
        {
            if (string.IsNullOrEmpty(id) || value == null) throw Invalid("Missing paid part identity or snapshot.");
            if (!values.ContainsKey(id)) values.Add(id, value);
        }

        static void AddUnit(Dictionary<string, CartApplyUnitSnapshot> values, string id, CartApplyUnitSnapshot value)
        {
            if (string.IsNullOrEmpty(id) || value == null) throw Invalid("Missing paid loose-unit identity or snapshot.");
            if (!values.ContainsKey(id)) values.Add(id, value);
        }

        static PartInstance RestorePart(CartApplyPartSnapshot source, ScopedCartPayment payment)
        {
            if (source == null || source.Deleted || source.Condition == null) throw Invalid("Paid part has no surviving condition snapshot.");
            string id = payment.ResolveIdentity(source.InstanceId);
            var condition = source.Condition;
            var elements = condition.Elements;
            EngineElement[] restored = elements == null ? null : elements.Select(x => RestoreElement(x, payment)).ToArray();
            ClutchConditionState clutch = condition.Clutch == null ? null : new ClutchConditionState
            {
                version = condition.Clutch.Version, oilLitres = condition.Clutch.OilLitres,
                oilCondition = condition.Clutch.OilCondition
            };
            return new PartInstance
            {
                version = source.Version, instanceId = id, definitionId = source.DefinitionId,
                storageId = source.StorageId, location = source.Location,
                ownerId = payment.ResolveIdentity(source.OwnerId), slot = source.Slot,
                condition = new ComponentCondition
                {
                    health = condition.Health, failed = condition.Failed, failureReason = condition.FailureReason,
                    runningSeconds = condition.RunningSeconds, distanceM = condition.DistanceM,
                    stressExposure = condition.StressExposure, temperatureC = condition.TemperatureC,
                    slipEnergyJ = condition.SlipEnergyJ, deposits = condition.Deposits,
                    leakSeverity = condition.LeakSeverity, adjustmentError = condition.AdjustmentError,
                    serviceWearRemainder = condition.ServiceWearRemainder, serviceCount = condition.ServiceCount,
                    reconditionCount = condition.ReconditionCount, lastService = condition.LastService,
                    elements = restored, clutch = clutch
                }
            };
        }

        static LooseEngineElement RestoreUnit(CartApplyUnitSnapshot source, ScopedCartPayment payment)
        {
            if (source == null || source.Deleted || source.Element == null) throw Invalid("Paid loose unit has no surviving member snapshot.");
            return new LooseEngineElement
            {
                definitionId = source.DefinitionId, storageId = source.StorageId, unitPrice = source.UnitPrice,
                tireUnit = source.TireUnit, element = RestoreElement(source.Element, payment)
            };
        }

        static EngineElement RestoreElement(CartApplyElementSnapshot source, ScopedCartPayment payment)
        {
            if (source == null) throw Invalid("Paid physical member is missing.");
            EngineElement value;
            string type = source.TypeName;
            if (type == typeof(PistonElement).FullName) value = new PistonElement();
            else if (type == typeof(ConnectingRodElement).FullName) value = new ConnectingRodElement();
            else if (type == typeof(PistonRingElement).FullName) value = new PistonRingElement();
            else if (type == typeof(BearingElement).FullName) value = new BearingElement();
            else if (type == typeof(ValveElement).FullName) value = new ValveElement();
            else if (type == typeof(ValveSpringElement).FullName) value = new ValveSpringElement();
            else if (type == typeof(ValveSealElement).FullName) value = new ValveSealElement();
            else if (type == typeof(FollowerElement).FullName) value = new FollowerElement();
            else if (type == typeof(WheelElement).FullName) value = new WheelElement();
            else if (type == typeof(IgnitionElement).FullName) value = new IgnitionElement();
            else if (type == typeof(SparkPlugElement).FullName) value = new SparkPlugElement();
            else if (type == typeof(GlowPlugElement).FullName) value = new GlowPlugElement();
            else if (type == typeof(FuelSystemElement).FullName) value = new FuelSystemElement();
            else if (type == typeof(TireCondition).FullName) value = new TireCondition();
            else throw Invalid("Unsupported paid physical member type.");

            value.id = payment.ResolveIdentity(source.Id);
            value.definitionId = source.DefinitionId; value.role = source.Role;
            value.cylinder = source.Cylinder; value.valve = source.Valve;
            value.health = source.Health; value.severity = source.Severity;
            value.wearRemainder = source.WearRemainder; value.fault = source.Fault;
            if (value is TireCondition tire)
            {
                tire.failed = source.TireFailed; tire.failureReason = source.FailureReason;
                tire.temperatureC = source.TemperatureC; tire.slipEnergyJ = source.SlipEnergyJ;
                tire.distanceM = source.DistanceM; tire.lastContactWorkJ = source.LastContactWorkJ;
                tire.consumedLife = source.ConsumedLife; tire.runningSeconds = source.RunningSeconds;
            }
            return value;
        }

        static InvalidOperationException Invalid(string message) => new InvalidOperationException(message);
    }
}
