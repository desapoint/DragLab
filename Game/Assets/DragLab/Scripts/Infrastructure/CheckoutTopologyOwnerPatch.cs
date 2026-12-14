using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Prepared sparse publication for checkout-owned topology and authority state.</summary>
    internal sealed class CheckoutTopologyOwnerPatch
    {
        internal sealed class CarEdit
        {
            internal OwnedCar Target;
            internal InstalledBuild Build;
            internal List<SlotBinding> Slots;
            internal bool SetSlots, SetEngine, SetTune, SetFluids;
            internal string Engine;
            internal Tune Tune;
            internal FluidState Fluids;
        }
        internal sealed class EngineEdit
        {
            internal EngineAssemblyInstance Target;
            internal List<SlotBinding> Slots;
            internal bool SetSlots, SetPlacement, SetTune, SetFluids;
            internal string Parent, Storage;
            internal Tune Tune;
            internal FluidState Fluids;
        }

        internal sealed class PreparedValues
        {
            internal readonly Dictionary<(string Table, string Key), TypedStateRecord> Expected;
            internal readonly Dictionary<string, SlotBinding[]> ExpectedBindings;
            internal readonly Dictionary<string, CarEdit> Cars;
            internal readonly Dictionary<string, EngineEdit> Engines;

            internal PreparedValues(Dictionary<(string Table, string Key), TypedStateRecord> expected,
                Dictionary<string, SlotBinding[]> expectedBindings, Dictionary<string, CarEdit> cars,
                Dictionary<string, EngineEdit> engines)
            { Expected = expected; ExpectedBindings = expectedBindings; Cars = cars; Engines = engines; }
        }

        readonly Dictionary<(string Table, string Key), TypedStateRecord> expected;
        readonly Dictionary<string, SlotBinding[]> expectedBindings;
        readonly Dictionary<string, CarEdit> cars = new Dictionary<string, CarEdit>(StringComparer.Ordinal);
        readonly Dictionary<string, EngineEdit> engines = new Dictionary<string, EngineEdit>(StringComparer.Ordinal);
        PlayerProfile sourceOwner;

        CheckoutTopologyOwnerPatch(PreparedValues prepared = null)
        {
            expected = prepared?.Expected ?? new Dictionary<(string, string), TypedStateRecord>();
            expectedBindings = prepared?.ExpectedBindings ?? new Dictionary<string, SlotBinding[]>(StringComparer.Ordinal);
        }

        internal static PreparedValues PrepareValues(CheckoutDurableBaseline baseline, TypedCheckoutWriteCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            return PrepareValues(baseline, command.Rows);
        }

        internal static PreparedValues PrepareValues(CheckoutDurableBaseline baseline, IReadOnlyList<CheckoutRowDelta> deltas)
        {
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            if (deltas == null) throw new ArgumentNullException(nameof(deltas));
            var patch = new CheckoutTopologyOwnerPatch();
            var changedBindingOwners = new HashSet<string>(StringComparer.Ordinal);
            var desired = new Dictionary<(string Table, string Key), TypedStateRecord>();
            var affectedCarIds = new HashSet<string>(StringComparer.Ordinal);
            var affectedEngineIds = new HashSet<string>(StringComparer.Ordinal);
            bool IsCar(string ownerId) => baseline.Find("owners", ownerId)?.ReadText("kind") == "car";
            foreach (string id in baseline.Request.OwnerIds)
            {
                bool isCar = IsCar(id);
                (isCar ? affectedCarIds : affectedEngineIds).Add(id);
                // Attached engines have no independent fluid authority in the baseline.
                string fluidKey = FluidKey(isCar ? "car" : "engine", id);
                patch.expected[(TypedFluidStateRecord.Table, fluidKey)] =
                    baseline.Find(TypedFluidStateRecord.Table, fluidKey);
            }
            foreach (var row in baseline.Rows)
                if (IsTopology(row.TableName) && row.TableName != TypedOwnerPlacementRecords.BindingTable)
                    patch.expected[(row.TableName, row.RecordKey)] = row;

            foreach (CheckoutRowDelta delta in deltas)
            {
                string table = delta.Key.TableName;
                if (!IsTopology(table)) continue;
                TypedStateRecord before = delta.Before, after = delta.After;
                if (table != TypedOwnerPlacementRecords.BindingTable) patch.expected[(table, delta.Key.RecordKey)] = before;
                if (table == TypedOwnerPlacementRecords.BindingTable)
                {
                    string id = (before ?? after).ReadText("owner_id");
                    changedBindingOwners.Add(id);
                    if (after == null) desired.Remove((table, delta.Key.RecordKey)); else desired[(table, delta.Key.RecordKey)] = after;
                    if (IsCar(id)) affectedCarIds.Add(id);
                    else affectedEngineIds.Add(id);
                }
                else if (table == TypedFluidStateRecord.Table)
                {
                    TypedStateRecord identity = before ?? after;
                    var fluid = TypedFluidStateRecord.FromStateRecord(identity);
                    if (fluid.OwnerKind == "car") affectedCarIds.Add(fluid.OwnerId); else affectedEngineIds.Add(fluid.OwnerId);
                    if (after == null) desired.Remove((table, delta.Key.RecordKey)); else desired[(table, delta.Key.RecordKey)] = after;
                }
                else
                {
                    string id = delta.Key.RecordKey;
                    if (table == TypedOwnerPlacementRecords.CarLinkTable ||
                        (table == TypedActiveTuneRecord.Table && IsCar(id))) affectedCarIds.Add(id);
                    else affectedEngineIds.Add(id);
                    if (after == null) desired.Remove((table, id)); else desired[(table, id)] = after;
                }
            }

            foreach (string id in affectedCarIds) patch.cars.Add(id, new CarEdit());
            foreach (string id in affectedEngineIds) patch.engines.Add(id, new EngineEdit());

            // Equal durable values can still be inputs to the operation, so verify the whole
            // scoped binding group. Only changed groups get a replacement list.
            var bindingRows = affectedCarIds.Concat(affectedEngineIds).ToDictionary(id => id,
                _ => new Dictionary<(string Table, string Key), TypedStateRecord>(), StringComparer.Ordinal);
            foreach (var row in baseline.Rows)
                if (row.TableName == TypedOwnerPlacementRecords.BindingTable && bindingRows.TryGetValue(row.ReadText("owner_id"), out var group)) group[(row.TableName, row.RecordKey)] = row;
            foreach (var group in bindingRows)
                patch.expectedBindings[group.Key] = RestoreBindings(group.Value.Values).ToArray();
            foreach (string id in changedBindingOwners)
            {
                var rows = bindingRows[id];
                var keys = deltas.Where(d => d.Key.TableName == TypedOwnerPlacementRecords.BindingTable && (d.Before ?? d.After).ReadText("owner_id") == id);
                foreach (var d in keys) { if (d.After == null) rows.Remove((d.Key.TableName, d.Key.RecordKey)); else rows[(d.Key.TableName, d.Key.RecordKey)] = d.After; }
                var slots = RestoreBindings(rows.Values).ToList();
                if (patch.cars.TryGetValue(id, out CarEdit ce)) { ce.SetSlots = true; ce.Slots = slots; }
                else if (patch.engines.TryGetValue(id, out EngineEdit ee)) { ee.SetSlots = true; ee.Slots = slots; }
                else throw new InvalidDataException("Checkout binding owner is missing.");
            }

            foreach (var row in desired.Values)
            {
                switch (row.TableName)
                {
                    case TypedOwnerPlacementRecords.CarLinkTable:
                        patch.cars[row.RecordKey].SetEngine = true;
                        patch.cars[row.RecordKey].Engine = NullableText(row, "engine_assembly_id");
                        break;
                    case TypedOwnerPlacementRecords.EnginePlacementTable:
                        var placement = patch.engines[row.RecordKey]; placement.SetPlacement = true;
                        placement.Parent = NullableText(row, "parent_vehicle_id"); placement.Storage = NullableText(row, "storage_id");
                        break;
                    case TypedActiveTuneRecord.Table:
                        Tune tune = TypedActiveTuneRecord.Restore(row);
                        if (patch.cars.TryGetValue(row.RecordKey, out CarEdit carEdit)) { carEdit.SetTune = true; carEdit.Tune = tune; }
                        else if (patch.engines.TryGetValue(row.RecordKey, out EngineEdit engineEdit)) { engineEdit.SetTune = true; engineEdit.Tune = tune; }
                        else throw new InvalidDataException("Checkout tune owner is missing.");
                        break;
                    case TypedFluidStateRecord.Table:
                        var fluid = TypedFluidStateRecord.FromStateRecord(row);
                        if (fluid.OwnerKind == "car") { var edit = patch.cars[fluid.OwnerId]; edit.SetFluids = true; edit.Fluids = fluid.Restore(); }
                        else { var edit = patch.engines[fluid.OwnerId]; edit.SetFluids = true; edit.Fluids = fluid.Restore(); }
                        break;
                }
            }
            // Explicit removals are assignments too (notably engine-owned fluids on attachment).
            foreach (CheckoutRowDelta d in deltas.Where(d => d.Key.TableName == TypedFluidStateRecord.Table && d.After == null))
            {
                var fluid = TypedFluidStateRecord.FromStateRecord(d.Before);
                if (fluid.OwnerKind == "engine") { var edit = patch.engines[fluid.OwnerId]; edit.SetFluids = true; edit.Fluids = null; }
                else { var edit = patch.cars[fluid.OwnerId]; edit.SetFluids = true; edit.Fluids = null; }
            }
            return new PreparedValues(patch.expected, patch.expectedBindings, patch.cars, patch.engines);
        }

        internal static CheckoutTopologyOwnerPatch Prepare(PlayerProfile owner, PreparedValues prepared)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (prepared == null) throw new ArgumentNullException(nameof(prepared));
            var patch = new CheckoutTopologyOwnerPatch(prepared) { sourceOwner = owner };
            foreach (var row in prepared.Cars) patch.cars.Add(row.Key, new CarEdit {
                SetSlots = row.Value.SetSlots, Slots = row.Value.Slots, SetEngine = row.Value.SetEngine,
                Engine = row.Value.Engine, SetTune = row.Value.SetTune, Tune = row.Value.Tune,
                SetFluids = row.Value.SetFluids, Fluids = row.Value.Fluids
            });
            foreach (var row in prepared.Engines) patch.engines.Add(row.Key, new EngineEdit {
                SetSlots = row.Value.SetSlots, Slots = row.Value.Slots, SetPlacement = row.Value.SetPlacement,
                Parent = row.Value.Parent, Storage = row.Value.Storage, SetTune = row.Value.SetTune,
                Tune = row.Value.Tune, SetFluids = row.Value.SetFluids, Fluids = row.Value.Fluids
            });
            var carIds = new HashSet<string>(patch.cars.Keys, StringComparer.Ordinal);
            var engineIds = new HashSet<string>(patch.engines.Keys, StringComparer.Ordinal);
            foreach (OwnedCar car in owner.cars ?? new List<OwnedCar>())
                if (car != null && carIds.Remove(car.instanceId)) { var edit = patch.cars[car.instanceId]; edit.Target = car; edit.Build = car.installed; }
            foreach (EngineAssemblyInstance engine in owner.engines ?? new List<EngineAssemblyInstance>())
                if (engine != null && engineIds.Remove(engine.instanceId)) patch.engines[engine.instanceId].Target = engine;
            if (carIds.Count != 0 || engineIds.Count != 0) throw new InvalidDataException("Checkout topology owner target is missing.");
            foreach (CarEdit edit in patch.cars.Values) if (edit.SetSlots && edit.Build == null) throw new InvalidDataException("Checkout car has no installed build.");
            return patch;
        }

        internal bool Matches(PlayerProfile owner)
        {
            if (owner == null || !ReferenceEquals(owner, sourceOwner)) return false;
            if (owner.cars == null || owner.engines == null) return false;
            var matchedCars = new HashSet<string>(StringComparer.Ordinal);
            var matchedEngines = new HashSet<string>(StringComparer.Ordinal);
            foreach (var car in owner.cars)
            {
                if (car?.instanceId == null) continue;
                if (engines.ContainsKey(car.instanceId)) return false;
                if (!cars.TryGetValue(car.instanceId, out var edit)) continue;
                if (!ReferenceEquals(edit.Target, car) || !ReferenceEquals(edit.Build, car.installed) ||
                    !matchedCars.Add(car.instanceId)) return false;
            }
            foreach (var engine in owner.engines)
            {
                if (engine?.instanceId == null) continue;
                if (cars.ContainsKey(engine.instanceId)) return false;
                if (!engines.TryGetValue(engine.instanceId, out var edit)) continue;
                if (!ReferenceEquals(edit.Target, engine) || !matchedEngines.Add(engine.instanceId)) return false;
            }
            if (matchedCars.Count != cars.Count || matchedEngines.Count != engines.Count) return false;
            foreach (var pair in expected)
            {
                TypedStateRecord current = Capture(pair.Key.Table, pair.Key.Key);
                if (!Same(current, pair.Value)) return false;
            }
            foreach (var pair in expectedBindings)
            {
                List<SlotBinding> slots = cars.TryGetValue(pair.Key, out CarEdit ce) ? ce.Build?.slots : engines.TryGetValue(pair.Key, out EngineEdit ee) ? ee.Target.slots : null;
                if (slots == null || slots.Count != pair.Value.Length) return false;
                for (int i = 0; i < slots.Count; i++)
                    if (slots[i]?.slot != pair.Value[i].slot || slots[i].partInstanceId != pair.Value[i].partInstanceId) return false;
            }
            return true;
        }

        internal void Apply()
        {
            foreach (CarEdit e in cars.Values)
            {
                if (e.SetSlots) e.Build.slots = e.Slots;
                if (e.SetEngine) e.Target.engineAssemblyId = e.Engine;
                if (e.SetTune) e.Target.tune = e.Tune;
                if (e.SetFluids) e.Target.fluids = e.Fluids;
            }
            foreach (EngineEdit e in engines.Values)
            {
                if (e.SetSlots) e.Target.slots = e.Slots;
                if (e.SetPlacement) { e.Target.parentVehicleId = e.Parent; e.Target.storageId = e.Storage; }
                if (e.SetTune) e.Target.tune = e.Tune;
                if (e.SetFluids) e.Target.fluids = e.Fluids;
            }
        }

        TypedStateRecord Capture(string table, string key)
        {
            if (table == TypedOwnerPlacementRecords.BindingTable)
            {
                // Binding rows are checked as one ordered group in Matches.
                return expected.TryGetValue((table, key), out var binding) ? binding : null;
            }
            if (table == TypedOwnerPlacementRecords.CarLinkTable) return cars.TryGetValue(key, out var c) ? TypedOwnerPlacementRecords.CaptureCarLink(c.Target) : null;
            if (table == TypedOwnerPlacementRecords.EnginePlacementTable) return engines.TryGetValue(key, out var e) ? TypedOwnerPlacementRecords.CaptureEnginePlacement(e.Target) : null;
            if (table == TypedActiveTuneRecord.Table)
            {
                if (cars.TryGetValue(key, out var tuneCar)) return TypedActiveTuneRecord.Capture(key, tuneCar.Target.tune);
                if (engines.TryGetValue(key, out var tuneEngine)) return TypedActiveTuneRecord.Capture(key, tuneEngine.Target.tune);
            }
            if (table == TypedFluidStateRecord.Table)
            {
                foreach (var fluidCar in cars.Values) if (FluidKey("car", fluidCar.Target.instanceId) == key) return fluidCar.Target.fluids == null ? null : TypedFluidStateRecord.FromFluidState("car", fluidCar.Target.instanceId, fluidCar.Target.fluids).AsStateRecord();
                foreach (var fluidEngine in engines.Values) if (FluidKey("engine", fluidEngine.Target.instanceId) == key) return fluidEngine.Target.fluids == null ? null : TypedFluidStateRecord.FromFluidState("engine", fluidEngine.Target.instanceId, fluidEngine.Target.fluids).AsStateRecord();
                return null;
            }
            return null;
        }

        static string FluidKey(string kind, string id) => TypedStateEncoding.CompositeKey(TypedStateField.Text("owner_kind", kind), TypedStateField.Text("owner_id", id));
        static bool IsTopology(string table) => table == TypedOwnerPlacementRecords.BindingTable || table == TypedOwnerPlacementRecords.CarLinkTable || table == TypedOwnerPlacementRecords.EnginePlacementTable || table == TypedActiveTuneRecord.Table || table == TypedFluidStateRecord.Table;
        static string NullableText(TypedStateRecord row, string field)
        {
            TypedStateField value = row.Fields().Single(f => f.Name == field);
            if (value.Kind == TypedStateValueKind.Null) return null;
            if (value.Kind != TypedStateValueKind.Text) throw new InvalidDataException("Expected nullable text field.");
            return value.TextValue;
        }
        static bool Same(TypedStateRecord a, TypedStateRecord b) => a == null ? b == null : b != null && a.CanonicalBytes().AsSpan().SequenceEqual(b.CanonicalBytes());
        static IEnumerable<SlotBinding> RestoreBindings(IEnumerable<TypedStateRecord> rows)
        {
            int order = 0;
            foreach (var row in rows.OrderBy(value => value.ReadInt64("binding_order")))
            {
                var binding = TypedOwnerPlacementRecords.RestoreBinding(row, out _, out long position);
                if (position != order++) throw new InvalidDataException("Checkout slot order is not dense.");
                yield return binding;
            }
        }
    }
}
