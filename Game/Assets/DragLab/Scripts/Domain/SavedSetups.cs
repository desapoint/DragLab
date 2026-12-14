using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    public enum SetupScope { Engine, WholeCar, TuneOnly }
    [Serializable] public sealed class SetupPart { public string slot, definitionId;public string[] wheelDefinitions=new string[0];public string[] tireDefinitions=new string[0]; }
    [Serializable] public sealed class SavedVehicleSetup
    {
        public string id, name, vehicleDefinitionId;
        public SetupScope scope;
        public Tune tune = new Tune();
        public List<SetupPart> parts = new List<SetupPart>();
    }
    public sealed class SetupPlanLine
    {
        public PartCategory category;
        public string definitionId, itemId;
        public bool purchase, installed;
        public int cost;
        internal SupplyQuote supply;
    }
    public sealed class SetupPlan
    {
        public long revision;
        public string carId, setupId;
        public int cost, deliveryFee;
        public readonly List<SetupPlanLine> lines = new List<SetupPlanLine>();
        public readonly List<string> errors = new List<string>(), warnings = new List<string>();
        public Tune tune;
        public BuildResolution resolution;
        public readonly List<SetupTireLine> tires=new List<SetupTireLine>();
        public int Missing { get { return lines.Count(l => l.purchase)+tires.Count(t=>t.purchase); } }
    }
    public static class SavedSetups
    {
        public const int NameLimit=64;
        public static string NormalizeName(string name)
        {
            name=(name??"").Trim();
            if(name.Length<1||name.Length>NameLimit||name.Any(char.IsControl))throw new InvalidOperationException("Use 1–64 characters on one line.");
            return name;
        }
        public static bool InScope(SetupScope scope, PartCategory category)
        { return scope == SetupScope.WholeCar || scope == SetupScope.Engine && (MechanicalCatalog.EngineSlot(category) || category == PartCategory.Controls || category == PartCategory.RevLimiter || category == PartCategory.TwoStep || category == PartCategory.ShiftLight); }
        public static string Save(PlayerProfile p, string carId, string name, SetupScope scope)
        {
            var car = AssemblyOperations.MutableCar(p, carId);
            name = NormalizeName(name);
            if (!Enum.IsDefined(typeof(SetupScope), scope)) throw new InvalidOperationException("Choose an available setup scope.");
            var setup = new SavedVehicleSetup { id = MechanicsOwnership.NewId("setup"), name = name, vehicleDefinitionId = car.vehicleId, scope = scope, tune = car.tune.Copy() };
            foreach (var slot in car.installed.slots.Where(s => InScope(scope, AssemblyOperations.Parse(s.slot))))
                {var item=p.parts.Find(i=>i.instanceId==slot.partInstanceId);setup.parts.Add(new SetupPart {slot=slot.slot,definitionId=item.definitionId,wheelDefinitions=slot.slot=="Wheels"?Enumerable.Range(0,4).Select(i=>item.condition.elements.Length==4?WheelFitments.DefinitionId(item,i):item.definitionId).ToArray():new string[0],tireDefinitions=slot.slot=="Tires"?Enumerable.Range(0,4).Select(i=>item.condition.tires.Length==4?TireFitments.DefinitionId(item,i):item.definitionId).ToArray():new string[0]});}
            p.savedSetups.Add(setup); return setup.id;
        }
        public static void Rename(PlayerProfile p,string id,string name)
        { Find(p,id).name=NormalizeName(name); }
        public static void Delete(PlayerProfile p, string id)
        { var setup = Find(p, id); p.savedSetups.Remove(setup); }
        static SavedVehicleSetup Find(PlayerProfile p, string id)
        { return p.savedSetups.Find(s => s.id == id) ?? throw new InvalidOperationException("Saved setup no longer exists."); }
        static float Health(PartInstance item)
        {
            var tires = item.condition.ReadTires(false);
            return tires.Length == 4 ? tires.Min(TireDynamics.RemainingHealth) : item.condition.health;
        }
        static bool Usable(PartInstance item)
        { return !item.condition.failed && item.condition.health > 0 && !(item.condition.elements ?? new EngineElement[0]).Any(e => e.Failed || e.fault != ElementFault.None); }
        public static SetupPlan Preview(PlayerProfile p, string carId, string setupId)
            => Preview(p, carId, setupId, null);

        internal static SetupPlan Preview(PlayerProfile p, string carId, string setupId, CartApplyWorkingSet projectedSupply)
        {
            var car = p.cars.Find(c => c.instanceId == carId) ?? throw new InvalidOperationException("Car no longer exists.");
            var setup = Find(p, setupId);
            var plan = new SetupPlan { revision = p.revision, carId = carId, setupId = setupId };
            if (setup.vehicleDefinitionId != car.vehicleId) { plan.errors.Add("This setup uses another platform. Select a matching owned car."); return plan; }
            if (car.engineRebuild != null || p.runCheckpoints.Any(r => !r.settled)) plan.errors.Add("Close the run / collect the rebuilt engine before applying a setup.");
            if (setup.scope != SetupScope.TuneOnly && setup.parts.Any(s => MechanicalCatalog.EngineSlot(AssemblyOperations.Parse(s.slot))) && string.IsNullOrEmpty(car.engineAssemblyId)) plan.errors.Add("Attach a stored engine first. A blueprint does not create an engine assembly.");
            using var liveCatalog = projectedSupply == null ? CartApplyCatalogReaders.Live(p.catalog) : null;
            var catalog = projectedSupply?.Catalog ?? liveCatalog;
            var spec = catalog.Spec(car.vehicleId);
            var map = MechanicsOwnership.Definitions(p, car);
            foreach (var key in map.Keys.Where(c => InScope(setup.scope, c)).ToArray()) map.Remove(key);
            foreach (var desired in setup.parts)
            {
                var d = catalog.FindDefinition(desired.definitionId);
                if (d == null || !catalog.Fits(spec, d)) { plan.errors.Add("Unavailable or incompatible part: " + desired.definitionId); continue; }
                map[d.category] = d.id;
                var binding = car.installed.slots.Find(s => s.slot == desired.slot);
                var fitted = binding == null ? null : p.parts.Find(i => i.instanceId == binding.partInstanceId);
                var owned = fitted != null && fitted.definitionId == d.id && Usable(fitted) ? fitted :
                    p.parts.Where(i => i.location == PartLocation.Inventory && i.definitionId == d.id && Usable(i)).OrderByDescending(Health).ThenBy(i => i.instanceId, StringComparer.Ordinal).FirstOrDefault();
                var line = new SetupPlanLine { category = d.category, definitionId = d.id, itemId = owned == null ? null : owned.instanceId, installed = owned != null && owned == fitted, purchase = owned == null, cost = owned == null ? d.price : 0 };
                if(line.purchase && p.reputation<d.reputationRequired)plan.errors.Add(d.name+": requires REP "+d.reputationRequired);
                plan.cost = checked(plan.cost + line.cost); plan.lines.Add(line);
                if(d.category==PartCategory.Tires||d.category==PartCategory.Wheels)SavedTireFitments.Plan(p,catalog,desired,line,plan);
                if (owned != null && Health(owned) < .95) plan.warnings.Add(d.name + ": reuse at " + Health(owned).ToString("P0") + " health; wear is retained.");
            }
            var requested = car.tune.Copy();
            if (setup.scope == SetupScope.Engine) AssemblyOperations.EngineAdjustments(requested, setup.tune); else requested.ApplyAdjustments(setup.tune);
            plan.resolution = catalog.Resolve(car.vehicleId, map, requested); plan.tune = plan.resolution.tune.Copy();
            plan.errors.AddRange(plan.resolution.errors); plan.warnings.AddRange(plan.resolution.warnings);
            if (setup.scope == SetupScope.TuneOnly) {
                // Tuning snapshots can never grant hardware; use the live installed resolver.
                plan.warnings.Add("Tuning only: installed hardware permissions/clamps remain in effect.");
                plan.errors.Clear();
                plan.warnings.AddRange(CurrentBuildErrors(p, car, projectedSupply).Select(e => "Build remains unavailable: " + e));
                if (car.engineRebuild != null) plan.errors.Add("Collect the reserved rebuilt engine first.");
                if(!string.IsNullOrEmpty(car.garageJobId))plan.errors.Add("Claim or cancel the assigned garage job first.");
                if (p.runCheckpoints.Any(r => !r.settled)) plan.errors.Add("Close the active run first.");
            }
            PricePlan(p, car, plan, catalog, projectedSupply);
            if(plan.deliveryFee>0)plan.warnings.Add("Express delivery included: "+DisplayUnits.Money(plan.deliveryFee)+" (5–10% on out-of-stock parts).");
            if (p.cash < plan.cost) plan.errors.Add("Insufficient cash: need " + DisplayUnits.Money(plan.cost) + ". No parts or tune will change.");
            return plan;
        }

        static List<string> CurrentBuildErrors(PlayerProfile owner, OwnedCar car, CartApplyWorkingSet projected)
        {
            if (projected == null) return MechanicsOwnership.Resolve(owner, car, owner.catalog).errors;
            // The installed resolver may cache a typed tire view on each part it sees.
            // Use the detached fitted records for the staged tune-only review.
            var stagedCar = projected.FindCarState(car.instanceId);
            var fitted = stagedCar.Bindings.Select(binding => new InstalledBuildComponent(binding.slot,
                projected.FindPart(CartApplyIdentityRef.Existing(binding.partInstanceId)))).ToArray();
            return InstalledBuildResolution.Resolve(projected.Catalog, stagedCar.VehicleId, projected.CarDefinitions(stagedCar),
                stagedCar.Tune, fitted, !string.IsNullOrEmpty(stagedCar.EngineAssemblyId), stagedCar.HasRebuildJob,
                !string.IsNullOrEmpty(stagedCar.GarageJobId), "No engine attached. Attach a stored engine in Assemblies.",
                "Engine is reserved at the rebuild shop. Collect it after the quoted time.",
                "Car and installed components are reserved by a garage job. Claim or cancel to release.", false).errors;
        }

        static void PricePlan(PlayerProfile owner, OwnedCar car, SetupPlan plan, ICartCatalogRead catalog, CartApplyWorkingSet projected)
        {
            var legacy = projected == null ? new PartsMarket.Ledger(owner) : null;
            plan.cost = 0;
            SupplyQuote Take(PartDefinition definition, int count, bool unit)
            {
                SupplyQuote quote;
                if (legacy != null) quote = legacy.Take(definition, unit ? 1 : count,
                    unit ? InventoryPricing.NewUnit(definition, count) : definition.price);
                else
                {
                    var scoped = projected.Supply.Consume(definition, count, unit).Quote;
                    quote = new SupplyQuote { cost = scoped.Cost, fee = scoped.Fee,
                        localUnits = scoped.LocalUnits, expressUnits = scoped.ExpressUnits };
                }
                plan.cost = checked(plan.cost + quote.cost);
                plan.deliveryFee = checked(plan.deliveryFee + quote.fee);
                return quote;
            }
            foreach (var line in plan.lines.Where(line => line.purchase))
            {
                var definition = catalog.FindDefinition(line.definitionId);
                int count = projected == null ? InventoryUnits.Count(owner, car, definition) :
                    InventoryUnits.Count(projected, projected.FindCarState(car.instanceId), definition);
                line.supply = Take(definition, count, false);
                line.cost = line.supply.cost;
            }
            foreach (var line in plan.tires.Where(line => line.purchase))
            {
                line.supply = Take(catalog.FindDefinition(line.definitionId), 4, true);
                line.cost = line.supply.cost;
            }
        }

        static (OwnedCar Car, SavedVehicleSetup Setup, SetupPlan Plan) PrepareApply(PlayerProfile p, string carId,
            string setupId, long quotedRevision, bool buyMissing, int quotedCost, CartApplyWorkingSet projectedSupply = null)
        {
            if (p.revision != quotedRevision) throw new InvalidOperationException("Setup preview is stale. Preview again.");
            var car = AssemblyOperations.MutableCar(p, carId); var setup = Find(p, setupId);
            var plan = Preview(p, carId, setupId, projectedSupply);
            if (quotedCost >= 0 && plan.cost != quotedCost) throw new InvalidOperationException("Catalog prices changed. Preview the setup again.");
            if (plan.errors.Count > 0) throw new InvalidOperationException(string.Join("; ", plan.errors));
            if (plan.Missing > 0 && !buyMissing) throw new InvalidOperationException("Missing parts: preview and use Buy missing + apply.");
            return (car, setup, plan);
        }

        // Recompute inside the existing atomic transaction; never trust UI prices or retained object references.
        public static void Apply(PlayerProfile p, string carId, string setupId, long quotedRevision, bool buyMissing, int quotedCost = -1)
        {
            var (car, setup, plan) = PrepareApply(p, carId, setupId, quotedRevision, buyMissing, quotedCost);
            foreach (var binding in car.installed.slots.Where(s => InScope(setup.scope, AssemblyOperations.Parse(s.slot)) && !setup.parts.Any(d => d.slot == s.slot)).ToArray()) MechanicsOwnership.Remove(p, car, binding.slot);
            foreach (var line in plan.lines.Where(l => !l.installed))
            {
                string id = line.purchase ? PartOperations.Buy(p, p.catalog, carId, line.definitionId, false) : line.itemId;
                PartOperations.Install(p, p.catalog, carId, id);
            }
            SavedTireFitments.Apply(p,car,plan);
            // Resolve after all hardware is present, rather than copying intermediate per-part clamps.
            var requested = car.tune.Copy();
            if (setup.scope == SetupScope.Engine) AssemblyOperations.EngineAdjustments(requested, setup.tune); else requested.ApplyAdjustments(setup.tune);
            var resolved = p.catalog.Resolve(car.vehicleId, MechanicsOwnership.Definitions(p, car), requested);
            car.tune.ApplyAdjustments(resolved.tune); car.tune.ClampTo(resolved.spec); MechanicsOwnership.ProjectRanks(p, car, p.catalog);
            foreach (var binding in car.installed.slots) { var item = p.parts.Find(i => i.instanceId == binding.partInstanceId); EngineElements.Ensure(resolved.spec, p.catalog.Find(item.definitionId), item); }
        }

        // Use one copy-on-write working set so a later corner fit sees a set
        // fitted earlier in the same operation. No owner rows are published here.
        internal static OrderedCartApplyResult StageApply(PlayerProfile owner, string carId, string setupId,
            long quotedRevision, bool buyMissing, out string[] generatedIds, int quotedCost = -1)
        {
            var setup = Find(owner, setupId);
            SetupPlan plan;
            using (var pricing = OpenSetupWorkingSet(owner))
            {
                (_, _, plan) = PrepareApply(owner, carId, setupId, quotedRevision, buyMissing, quotedCost, pricing);
            }
            return StageApply(owner, carId, setup, plan, out generatedIds);
        }

        static OrderedCartApplyResult StageApply(PlayerProfile owner, string carId, SavedVehicleSetup setup, SetupPlan plan,
            out string[] generatedIds, ICartCatalogRead reader = null, ScopedMarketReadSet.CheckoutAliasRead aliases = null)
        {
            using var state = OpenSetupWorkingSet(owner, reader, aliases);
            var car = InstalledPartTransition.MutableCar(state, carId);
            var catalog = state.Catalog;
            int cash = state.Cash;
            int row = 0;

            foreach (var binding in car.Bindings.Where(binding => InScope(setup.scope, AssemblyOperations.Parse(binding.slot)) &&
                !setup.parts.Any(part => part.slot == binding.slot)).ToArray())
            {
                state.BeginRow(row++);
                var removed = InstalledPartTransition.RemoveCarPart(state, car, binding.slot);
                CartApplyWorkingSet.RecordPayableDisplacement(state, removed.instanceId);
            }
            foreach (var line in plan.lines.Where(line => !line.installed))
            {
                state.BeginRow(row);
                PartInstance part;
                if (line.purchase)
                {
                    part = PartOperations.BuyPart(state, carId, line.definitionId, false, row, 0, out var receipt);
                    RecordSetupPurchase(state, carId, row, CartApplyBranch.NewSet, line.supply, receipt);
                    ScopedCartPayment.InitializePurchasedHardware(state, part, catalog.FindDefinition(part.definitionId), row, 0);
                }
                else part = state.FindPart(CartApplyIdentityRef.Existing(line.itemId)) ??
                    throw new InvalidOperationException("Part no longer exists.");
                InstalledPartTransition.InstallCarPart(state, catalog, car, part, state.MemberPolicy);
                row++;
            }
            foreach (var line in plan.tires)
            {
                state.BeginRow(row);
                string role = line.wheel ? "wheel" : "tire";
                var identity = CartApplyIdentityRef.Existing(line.itemId);
                LooseEngineElement unit;
                if (line.purchase)
                {
                    unit = InventoryUnits.BuyUnit(state, carId, line.definitionId, role, row, 0, out identity, out var receipt);
                    RecordSetupPurchase(state, carId, row, CartApplyBranch.NewUnits, line.supply, receipt);
                }
                else unit = state.FindUnit(identity);
                InventoryUnits.InstallUnit(state, carId, unit, identity, role + ":" + line.corner, row, 0, state.MemberPolicy);
                row++;
            }

            var requested = car.Tune.Copy();
            if (setup.scope == SetupScope.Engine) AssemblyOperations.EngineAdjustments(requested, setup.tune);
            else requested.ApplyAdjustments(setup.tune);
            var resolved = catalog.Resolve(car.VehicleId, state.CarDefinitions(car), requested);
            car.Tune.ApplyAdjustments(resolved.tune);
            car.Tune.ClampTo(resolved.spec);
            InstalledPartTransition.ProjectRanks(state, catalog, car);
            foreach (var binding in car.Bindings)
            {
                var identity = state.IdentityFromOwnedField(binding.partInstanceId);
                var part = identity.IsVirtual ? state.FindPart(identity) : state.FindPartReadOnly(binding.partInstanceId);
                EngineElements.Ensure(resolved.spec, catalog.FindDefinition(part.definitionId), part, state.MemberPolicy,
                    state.IsCandidateCreated(part));
            }
            state.MarkAffectedCar(car);
            if (state.Cash != checked(cash - plan.cost)) throw new InvalidOperationException("Setup price and actual purchases differ.");
            generatedIds = state.CapturePayableIds();
            return state.CaptureChanges();
        }

        internal static OrderedCartApplyResult StageApply(PlayerProfile owner, SetupLoadAcceptance acceptance,
            out string[] generatedIds)
        {
            if (acceptance == null) throw new ArgumentNullException(nameof(acceptance));
            using var catalog = new CartApplyWorkingSet.ScopedCartCatalogRead(owner.catalog);
            using var aliases = new ScopedMarketReadSet.CheckoutAliasRead(owner);
            SetupPlan plan;
            using (var pricing = OpenSetupWorkingSet(owner, catalog, aliases))
                plan = acceptance.ValidateForStage(owner, pricing);
            return StageApply(owner, acceptance.CarId, Find(owner, acceptance.SetupId), plan, out generatedIds, catalog, aliases);
        }

        internal static CartApplyWorkingSet OpenSetupWorkingSet(PlayerProfile owner, ICartCatalogRead catalog = null,
            ScopedMarketReadSet.CheckoutAliasRead aliases = null)
        {
            var state = CartApplyWorkingSet.OpenPayment(owner, catalog, aliases);
            try
            {
                state.SetUsingCartReservation(false);
                state.InspectLiveStockAliases();
                return state;
            }
            catch { state.Dispose(); throw; }
        }

        static void RecordSetupPurchase<T>(CartApplyWorkingSet state, string carId, int row, CartApplyBranch branch,
            SupplyQuote accepted, CartApplyAcquisitionReceipt<T> receipt)
        {
            var actual = receipt.Quote;
            if (receipt.PaidAmount != accepted.cost || actual.Fee != accepted.fee ||
                actual.LocalUnits != accepted.localUnits || actual.ExpressUnits != accepted.expressUnits)
                throw new InvalidOperationException("Setup supply changed. Preview the setup again.");
            var action = branch == CartApplyBranch.NewSet ? CartAction.NewSet : CartAction.NewUnits;
            state.RecordEffect(new CartApplyRowEffect(row, 0, action, branch, receipt.DefinitionId,
                null, receipt.Identity, carId, receipt.PaidAmount, actual, receipt.SupplyDeltas));
        }
        public static string Validate(SavedVehicleSetup setup, MechanicalCatalog catalog)
            =>ValidateCore(setup,CartApplyCatalogReaders.Live(catalog));
        internal static string Validate(SavedVehicleSetup setup,ICartCatalogRead explicitCatalog)
            =>ValidateCore(setup,explicitCatalog);
        private static string ValidateCore(SavedVehicleSetup setup,ICartCatalogRead explicitCatalog)
        {
            if (setup == null || string.IsNullOrWhiteSpace(setup.id) || string.IsNullOrWhiteSpace(setup.name) || setup.name.Length > 64 || setup.tune == null || setup.parts == null || !Enum.IsDefined(typeof(SetupScope), setup.scope)) return "Invalid saved setup.";
            var spec = explicitCatalog.Spec(setup.vehicleDefinitionId); var slots = new HashSet<string>();
            foreach (var s in setup.parts) {
                PartCategory category;
                if (s == null || !Enum.TryParse(s.slot, out category) || !InScope(setup.scope, category) || !slots.Add(s.slot)) return "Invalid saved setup slot.";
                if(s.wheelDefinitions!=null&&s.wheelDefinitions.Length>0&&(category!=PartCategory.Wheels||s.wheelDefinitions.Length!=4||s.wheelDefinitions.Any(id=>explicitCatalog.FindDefinition(id)==null||explicitCatalog.FindDefinition(id).category!=PartCategory.Wheels||!explicitCatalog.Fits(spec,explicitCatalog.FindDefinition(id)))))return "Invalid saved wheel fitment.";
                if(s.tireDefinitions!=null&&s.tireDefinitions.Length>0&&(category!=PartCategory.Tires||s.tireDefinitions.Length!=4||s.tireDefinitions.Any(id=>explicitCatalog.FindDefinition(id)==null||explicitCatalog.FindDefinition(id).category!=PartCategory.Tires||!explicitCatalog.Fits(spec,explicitCatalog.FindDefinition(id)))))return "Invalid saved tire fitment.";
                var d = explicitCatalog.FindDefinition(s.definitionId); if (d == null || d.category != category || !explicitCatalog.Fits(spec, d)) return "Invalid saved setup part fitment.";
            }
            foreach (var f in typeof(Tune).GetFields()) if (f.FieldType == typeof(float) && !MechanicsSchema.Finite((float)f.GetValue(setup.tune))) return "Nonfinite saved tuning.";
            if (setup.tune.awdConfigured && (setup.tune.awd == null || setup.tune.awd.Validate() != null)) return "Invalid saved AWD tuning.";
            return null;
        }
    }
}
