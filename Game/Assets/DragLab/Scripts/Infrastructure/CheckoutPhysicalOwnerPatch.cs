using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Prevalidated sparse publication of checkout physical asset roots.</summary>
    internal sealed class CheckoutPhysicalOwnerPatch
    {
        internal sealed class PreparedValues
        {
            internal readonly CheckoutDurableBaseline Baseline;
            internal readonly HashSet<string> Touched;
            internal readonly HashSet<string> ChangedRoots;
            internal readonly Dictionary<string, PartInstance> DesiredParts;
            internal readonly Dictionary<string, LooseEngineElement> DesiredUnits;
            internal readonly Dictionary<string, long?> PartOrders, UnitOrders;
            internal readonly Dictionary<string, (DealerStock Stock, long Order)> DesiredDealer;
            internal readonly Dictionary<string, int> MemberCounts;

            internal PreparedValues(CheckoutDurableBaseline baseline, HashSet<string> touched,
                HashSet<string> changedRoots, Dictionary<string, PartInstance> desiredParts,
                Dictionary<string, LooseEngineElement> desiredUnits, Dictionary<string, long?> partOrders,
                Dictionary<string, long?> unitOrders, Dictionary<string, (DealerStock, long)> desiredDealer,
                Dictionary<string, int> memberCounts)
            {
                Baseline = baseline; Touched = touched; ChangedRoots = changedRoots;
                DesiredParts = desiredParts; DesiredUnits = desiredUnits; PartOrders = partOrders; UnitOrders = unitOrders;
                DesiredDealer = desiredDealer; MemberCounts = memberCounts;
            }
        }

        sealed class ListEdit<T> where T : class
        {
            internal readonly List<T> List;
            internal readonly int Count;
            internal readonly Dictionary<string, (int Index, T Value, TypedStateRecord[] Rows)> Expected =
                new Dictionary<string, (int, T, TypedStateRecord[])>(StringComparer.Ordinal);
            internal readonly HashSet<string> Absent = new HashSet<string>(StringComparer.Ordinal);
            internal readonly List<(int Index, T Value)> Replacements = new List<(int, T)>();
            internal readonly List<(int Index, T Value)> Removals = new List<(int, T)>();
            internal readonly List<(long Order, T Value)> Appends = new List<(long, T)>();
            internal ListEdit(List<T> list) { List = list; Count = list.Count; }
            internal bool Matches(Func<T, string> identity, Func<T, TypedStateRecord[]> capture)
            {
                if (List.Count != Count) return false;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (T item in List)
                {
                    string id = item == null ? null : identity(item);
                    if (!string.IsNullOrEmpty(id) && (Absent.Contains(id) || (Expected.ContainsKey(id) && !seen.Add(id)))) return false;
                }
                foreach (var pair in Expected)
                {
                    var saved = pair.Value;
                    if (saved.Index >= List.Count || !ReferenceEquals(List[saved.Index], saved.Value) || !seen.Contains(pair.Key)) return false;
                    try
                    {
                        if (!string.Equals(identity(saved.Value), pair.Key, StringComparison.Ordinal) ||
                            !RowsEqual(saved.Rows, capture(saved.Value))) return false;
                    }
                    catch { return false; }
                }
                return true;
            }
            internal void Reserve()
            {
                if (Appends.Count > 0) List.Capacity = Math.Max(List.Capacity, checked(List.Count + Appends.Count));
            }
            internal void Apply()
            {
                foreach (var e in Replacements) List[e.Index] = e.Value;
                foreach (var e in Removals) List.RemoveAt(e.Index);
                foreach (var e in Appends) List.Add(e.Value);
            }
        }

        readonly PlayerProfile owner;
        readonly ListEdit<PartInstance> parts;
        readonly ListEdit<LooseEngineElement> units;
        readonly ListEdit<DealerStock> dealer;
        bool applied;

        CheckoutPhysicalOwnerPatch(PlayerProfile owner)
        {
            this.owner = owner;
            parts = new ListEdit<PartInstance>(owner.parts);
            units = new ListEdit<LooseEngineElement>(owner.looseEngineElements);
            dealer = new ListEdit<DealerStock>(owner.inventory.dealer);
        }

        internal static PreparedValues PrepareValues(CheckoutDurableBaseline baseline, TypedCheckoutWriteCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            return PrepareValues(baseline, command.Rows);
        }

        internal static PreparedValues PrepareValues(CheckoutDurableBaseline baseline, IReadOnlyList<CheckoutRowDelta> deltas)
        {
            if (baseline == null || deltas == null) throw new ArgumentNullException();

            var rows = baseline.Rows.ToDictionary(row => (row.TableName, row.RecordKey));
            var touched = baseline.Request.AssetIds.ToHashSet(StringComparer.Ordinal);
            var changedRoots = new HashSet<string>(StringComparer.Ordinal);
            foreach (CheckoutRowDelta delta in deltas)
            {
                string table = delta.Key.TableName;
                if (table == TypedPartRecord.HardwareTable || table == TypedPartRecord.ConditionTable ||
                    table == TypedPartInventoryRecords.LooseTable || table == TypedPartInventoryRecords.DealerTable ||
                    table == TypedPartMemberRecord.Table)
                {
                    touched.Add(delta.Key.RecordKey);
                    changedRoots.Add(delta.Key.RecordKey);
                    if (table == TypedPartMemberRecord.Table)
                    {
                        if (delta.Before != null && TypedPartMemberRecord.ParentId(delta.Before) is string beforeParent) { touched.Add(beforeParent); changedRoots.Add(beforeParent); }
                        if (delta.After != null && TypedPartMemberRecord.ParentId(delta.After) is string afterParent) { touched.Add(afterParent); changedRoots.Add(afterParent); }
                    }
                }
                ApplyOverlay(rows, delta);
            }

            var desiredParts = new Dictionary<string, PartInstance>(StringComparer.Ordinal);
            var desiredUnits = new Dictionary<string, LooseEngineElement>(StringComparer.Ordinal);
            var partOrders = new Dictionary<string, long?>(StringComparer.Ordinal);
            var unitOrders = new Dictionary<string, long?>(StringComparer.Ordinal);
            var membersByPart = new Dictionary<string, List<TypedStateRecord>>(StringComparer.Ordinal);
            foreach (var row in rows.Values.Where(row => row.TableName == TypedPartMemberRecord.Table))
            {
                string parent = TypedPartMemberRecord.ParentId(row);
                if (parent != null)
                {
                    if (!membersByPart.TryGetValue(parent, out var group)) membersByPart[parent] = group = new List<TypedStateRecord>();
                    group.Add(row);
                }
            }
            foreach (string id in changedRoots)
            {
                rows.TryGetValue((TypedPartRecord.HardwareTable, id), out var hardware);
                rows.TryGetValue((TypedPartRecord.ConditionTable, id), out var condition);
                if (hardware != null || condition != null)
                {
                    if (hardware == null || condition == null) throw new InvalidOperationException("Checkout part root is incomplete.");
                    var members = membersByPart.TryGetValue(id, out var group)
                        ? group.OrderBy(row => row.ReadInt64("member_order")).ToArray() : Array.Empty<TypedStateRecord>();
                    desiredParts[id] = TypedPartRecord.Restore(hardware, condition, members, out long? order);
                    partOrders[id] = order;
                }
                rows.TryGetValue((TypedPartInventoryRecords.LooseTable, id), out var loose);
                if (loose != null)
                {
                    if (!rows.TryGetValue((TypedPartMemberRecord.Table, id), out var member))
                        throw new InvalidOperationException("Checkout loose unit is missing its member row.");
                    desiredUnits[id] = TypedPartInventoryRecords.RestoreLoose(loose, member, out long? order);
                    unitOrders[id] = order;
                }
            }

            var desiredDealer = new Dictionary<string, (DealerStock, long)>(StringComparer.Ordinal);
            foreach (string id in changedRoots)
                if (rows.TryGetValue((TypedPartInventoryRecords.DealerTable, id), out var listing))
                {
                    desiredParts.TryGetValue(id, out var part);
                    desiredUnits.TryGetValue(id, out var unit);
                    partOrders.TryGetValue(id, out var partOrder);
                    unitOrders.TryGetValue(id, out var unitOrder);
                    var stock = TypedPartInventoryRecords.RestoreDealer(listing, part, partOrder, unit, unitOrder, out long order);
                    desiredDealer.Add(id, (stock, order));
                }
            var memberCounts = baseline.Rows.Where(row => row.TableName == TypedPartMemberRecord.Table)
                .Select(TypedPartMemberRecord.ParentId).Where(id => id != null).GroupBy(id => id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            return new PreparedValues(baseline, touched, changedRoots, desiredParts, desiredUnits,
                partOrders, unitOrders, desiredDealer, memberCounts);
        }

        internal static CheckoutPhysicalOwnerPatch Prepare(PlayerProfile owner, PreparedValues prepared)
        {
            if (owner == null || prepared == null) throw new ArgumentNullException();
            var baseline = prepared.Baseline;
            var touched = prepared.Touched;
            var changedRoots = prepared.ChangedRoots;
            var desiredParts = prepared.DesiredParts;
            var desiredUnits = prepared.DesiredUnits;
            var partOrders = prepared.PartOrders;
            var unitOrders = prepared.UnitOrders;
            var originalMemberCounts = prepared.MemberCounts;
            if (owner.parts == null || owner.looseEngineElements == null || owner.inventory?.dealer == null)
                throw new InvalidOperationException("Physical checkout owner lists are unavailable.");

            var result = new CheckoutPhysicalOwnerPatch(owner);
            var partMap = Index(owner.parts, part => part?.instanceId, touched, result.parts, (id, value) =>
                PartRows(id, value, RequireOwnedOrder(baseline.Find(TypedPartRecord.HardwareTable, id))));
            var unitMap = Index(owner.looseEngineElements, unit => unit?.element?.id, touched, result.units, (id, value) =>
                UnitRows(id, value, RequireOwnedOrder(baseline.Find(TypedPartInventoryRecords.LooseTable, id))));
            var dealerMap = Index(owner.inventory.dealer, stock => stock?.Id, touched, result.dealer, (id, value) =>
            {
                var row = baseline.Find(TypedPartInventoryRecords.DealerTable, id);
                if (row == null) throw new InvalidOperationException("Touched live dealer identity has no authenticated before-image.");
                return DealerRows(id, value, row.ReadInt64("listing_order"));
            });
            VerifyBeforeImages(result.parts, baseline, originalMemberCounts);
            VerifyBeforeImages(result.units, baseline, originalMemberCounts);
            VerifyBeforeImages(result.dealer, baseline, originalMemberCounts);
            foreach (string id in touched)
            {
                if ((!partMap.ContainsKey(id) && NullableOrder(baseline.Find(TypedPartRecord.HardwareTable, id), "owned_order").HasValue) ||
                    (!unitMap.ContainsKey(id) && NullableOrder(baseline.Find(TypedPartInventoryRecords.LooseTable, id), "owned_order").HasValue))
                    throw new InvalidOperationException("An affected owned checkout asset disappeared from the live owner.");
                if (!partMap.ContainsKey(id)) result.parts.Absent.Add(id);
                if (!unitMap.ContainsKey(id)) result.units.Absent.Add(id);
                if (!dealerMap.ContainsKey(id)) result.dealer.Absent.Add(id);
            }

            Plan(result.parts, changedRoots, desiredParts, partOrders, partMap);
            Plan(result.units, changedRoots, desiredUnits, unitOrders, unitMap);
            foreach (string id in changedRoots)
            {
                bool exists = dealerMap.TryGetValue(id, out int index);
                DealerStock current = exists ? owner.inventory.dealer[index] : null;
                var priorListing = baseline.Find(TypedPartInventoryRecords.DealerTable, id);
                if (!prepared.DesiredDealer.TryGetValue(id, out var next))
                {
                    if (!exists) continue; // saved stale release was already absent in live state
                    if (priorListing == null || !CurrentDealerMatches(current, priorListing))
                        throw new InvalidOperationException("Conflicting or reused live dealer identity during checkout.");
                    result.dealer.Removals.Add((index, current));
                    continue;
                }
                if (exists)
                {
                    if (priorListing == null || !CurrentDealerMatches(current, priorListing))
                        throw new InvalidOperationException("Conflicting or reused live dealer identity during checkout.");
                    if (priorListing.ReadInt64("listing_order") != next.Order)
                    {
                        result.dealer.Removals.Add((index, current));
                        result.dealer.Appends.Add((next.Order, next.Stock));
                    }
                    else result.dealer.Replacements.Add((index, next.Stock));
                }
                else
                {
                    if (priorListing != null) throw new InvalidOperationException("An existing dealer identity disappeared before checkout publication.");
                    result.dealer.Appends.Add((next.Order, next.Stock));
                }
            }
            result.parts.Reserve(); result.units.Reserve(); result.dealer.Reserve();
            OrderActions(result.parts); OrderActions(result.units); OrderActions(result.dealer);
            return result;
        }

        static Dictionary<string, int> Index<T>(List<T> list, Func<T, string> identity, HashSet<string> touched,
            ListEdit<T> edit, Func<string, T, TypedStateRecord[]> capture) where T : class
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                T item = list[i]; string id = item == null ? null : identity(item);
                if (string.IsNullOrEmpty(id) || !touched.Contains(id)) continue;
                if (map.ContainsKey(id)) throw new InvalidOperationException("Duplicate live physical identity in checkout owner.");
                map.Add(id, i);
                edit.Expected.Add(id, (i, item, capture(id, item)));
            }
            return map;
        }

        static TypedStateRecord[] PartRows(string id, PartInstance item, long? order)
        {
            var rows = new List<TypedStateRecord> { TypedPartRecord.CaptureHardware(item, order), TypedPartRecord.CaptureCondition(id, item.condition) };
            rows.AddRange(TypedPartRecord.CaptureMembers(item));
            return rows.ToArray();
        }

        static TypedStateRecord[] UnitRows(string id, LooseEngineElement item, long? order)
        {
            return new[] { TypedPartInventoryRecords.CaptureLoose(item, order), TypedPartMemberRecord.Capture(item.element, null, null) };
        }

        static TypedStateRecord[] DealerRows(string id, DealerStock item, long order)
        {
            var listing = TypedPartInventoryRecords.CaptureDealer(item, order);
            return new[] { listing }.Concat(item.IsPart ? PartRows(id, item.part, null) : UnitRows(id, item.unit, null)).ToArray();
        }

        static void VerifyBeforeImages<T>(ListEdit<T> edit, CheckoutDurableBaseline baseline,
            Dictionary<string, int> memberCounts) where T : class
        {
            foreach (var value in edit.Expected.Values)
            {
                var hardware = value.Rows.SingleOrDefault(row => row.TableName == TypedPartRecord.HardwareTable);
                if (hardware != null &&
                    value.Rows.Count(row => row.TableName == TypedPartMemberRecord.Table) != memberCounts.GetValueOrDefault(hardware.RecordKey))
                    throw new InvalidOperationException("Checkout live assembly members differ from the selected durable baseline.");
                foreach (var row in value.Rows)
                    if (!RowEqual(row, baseline.Find(row.TableName, row.RecordKey)))
                        throw new InvalidOperationException("Checkout live physical values differ from the selected durable baseline.");
            }
        }

        static void Plan<T>(ListEdit<T> edit, HashSet<string> touched, Dictionary<string, T> desired,
            Dictionary<string, long?> orders, Dictionary<string, int> indices) where T : class
        {
            foreach (string id in touched)
            {
                orders.TryGetValue(id, out long? order);
                bool remains = desired.TryGetValue(id, out T value) && order.HasValue;
                bool exists = indices.TryGetValue(id, out int index);
                if (!remains) { if (exists) edit.Removals.Add((index, edit.List[index])); }
                else if (!exists) edit.Appends.Add((order.Value, value));
                else if (RowOrder(edit.Expected[id].Rows[0], "owned_order") != order.Value) // durable order changes append in typed order
                {
                    edit.Removals.Add((index, edit.List[index]));
                    edit.Appends.Add((order.Value, value));
                }
                else edit.Replacements.Add((index, value));
            }
        }

        static void OrderActions<T>(ListEdit<T> edit) where T : class
        {
            edit.Removals.Sort((a, b) => b.Index.CompareTo(a.Index));
            edit.Appends.Sort((a, b) => a.Order.CompareTo(b.Order));
        }

        static bool CurrentDealerMatches(DealerStock stock, TypedStateRecord row)
        {
            try { return RowEqual(TypedPartInventoryRecords.CaptureDealer(stock, row.ReadInt64("listing_order")), row); }
            catch { return false; }
        }

        static void ApplyOverlay(Dictionary<(string Table, string Key), TypedStateRecord> rows, CheckoutRowDelta delta)
        {
            var key = (delta.Key.TableName, delta.Key.RecordKey);
            if (delta.After == null) rows.Remove(key); else rows[key] = delta.After;
        }
        static bool RowEqual(TypedStateRecord a, TypedStateRecord b)
            => a != null && b != null && a.CanonicalBytes().AsSpan().SequenceEqual(b.CanonicalBytes());
        static bool RowsEqual(TypedStateRecord[] a, TypedStateRecord[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!RowEqual(a[i], b[i])) return false;
            return true;
        }

        internal bool Matches(PlayerProfile candidate)
            => !applied && ReferenceEquals(candidate, owner) &&
                ReferenceEquals(candidate.parts, parts.List) && ReferenceEquals(candidate.looseEngineElements, units.List) &&
                ReferenceEquals(candidate.inventory?.dealer, dealer.List) &&
                parts.Matches(part => part?.instanceId, part => PartRows(part.instanceId, part, RowOrder(parts.Expected[part.instanceId].Rows[0], "owned_order"))) &&
                units.Matches(unit => unit?.element?.id, unit => UnitRows(unit.element.id, unit, RowOrder(units.Expected[unit.element.id].Rows[0], "owned_order"))) &&
                dealer.Matches(stock => stock?.Id, stock => DealerRows(stock.Id, stock, RowOrder(dealer.Expected[stock.Id].Rows[0], "listing_order").Value));

        static long? RowOrder(TypedStateRecord row, string field)
        {
            TypedStateField value = row.Fields().Single(item => item.Name == field);
            return value.Kind == TypedStateValueKind.Null ? (long?)null : value.Int64Value;
        }

        static long? NullableOrder(TypedStateRecord row, string field) => row == null ? null : RowOrder(row, field);

        static long RequireOwnedOrder(TypedStateRecord row) => NullableOrder(row, "owned_order") ??
            throw new InvalidOperationException("Affected live asset has no durable owned position.");

        internal void Apply()
        {
            if (applied) throw new InvalidOperationException("Checkout physical patch was already applied.");
            parts.Apply(); units.Apply(); dealer.Apply(); applied = true;
        }
    }
}
