using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Domain.Mechanics
{
    internal enum BrowserPositionKind { TireCorner, WheelCorner, EngineMember }

    internal readonly struct BrowserOfferClassification
    {
        internal readonly string Compatibility, Reason;
        internal readonly bool RequiresEstimate;
        internal BrowserOfferClassification(string compatibility, string reason, bool requiresEstimate = false)
        { Compatibility = compatibility; Reason = reason; RequiresEstimate = requiresEstimate; }
    }

    internal readonly struct BrowserPosition : IEquatable<BrowserPosition>
    {
        static readonly string[] CornerLabels = { "Front left", "Front right", "Rear left", "Rear right" };
        internal readonly BrowserPositionKind Kind;
        internal readonly int Corner;
        internal readonly CartApplyIdentityRef Member;
        internal readonly string Label;

        BrowserPosition(BrowserPositionKind kind, int corner, CartApplyIdentityRef member, string label)
        { Kind = kind; Corner = corner; Member = member; Label = label; }

        internal static BrowserPosition ForCorner(PartCategory category, int corner)
        {
            if (category != PartCategory.Tires && category != PartCategory.Wheels)
                throw new ArgumentOutOfRangeException(nameof(category));
            if (corner < 0 || corner >= CornerLabels.Length) throw new ArgumentOutOfRangeException(nameof(corner));
            return new BrowserPosition(category == PartCategory.Tires ? BrowserPositionKind.TireCorner
                : BrowserPositionKind.WheelCorner, corner, default, CornerLabels[corner]);
        }

        internal static BrowserPosition ForMember(CartApplyIdentityRef member, string label)
            => new BrowserPosition(BrowserPositionKind.EngineMember, -1, member, label);

        public bool Equals(BrowserPosition other) => Kind == other.Kind && Corner == other.Corner && Member == other.Member;
        public override bool Equals(object obj) => obj is BrowserPosition other && Equals(other);
        public override int GetHashCode() => unchecked(((int)Kind * 397 ^ Corner) * 397 ^ Member.GetHashCode());

        internal string ReplayField(CartApplyWorkingSet state)
        {
            if (Kind == BrowserPositionKind.EngineMember) return state.OwnedFieldValue(Member);
            return (Kind == BrowserPositionKind.TireCorner ? "tire:" : "wheel:") + Corner;
        }
    }

    internal static partial class OrderedCartQueryProjection
    {
        internal sealed class BrowserPreviewReference
        {
            // The effective inspection owns its build and is used only for stats
            // projection. Only the immutable snapshots leave this reference.
            readonly CarInspection referenceInspection;
            internal readonly string TargetCarId, PlanError;
            internal readonly CartInspectionSnapshot Current, Plan, Reference;
            internal readonly BrowserBuild EffectiveBuild;
            internal readonly bool Unavailable;
            internal bool NoTarget => TargetCarId == null;
            internal string[] FittedDefinitionIds => EffectiveBuild?.Input.CopyDefinitions().Values.ToArray()
                ?? Array.Empty<string>();

            internal BrowserPreviewReference(string carId, BrowserBuild currentBuild, CarInspection current)
                : this(carId, currentBuild, null, CartInspectionSnapshot.Capture(current), null, null, false, current) { }

            BrowserPreviewReference(string carId, BrowserBuild currentBuild, BrowserBuild plannedBuild,
                CartInspectionSnapshot current, CartInspectionSnapshot plan, string planError, bool planned,
                CarInspection effectiveInspection)
            {
                TargetCarId = carId;
                Current = current;
                Plan = plan;
                PlanError = planError;
                EffectiveBuild = planned && plannedBuild != null ? plannedBuild : currentBuild;
                Unavailable = planned && planError != null;
                if (!Unavailable && EffectiveBuild != null && EffectiveBuild.HasEngine)
                {
                    Reference = planned && plannedBuild != null ? plan : current;
                    referenceInspection = effectiveInspection;
                }
            }

            internal BrowserPreviewReference WithPlan(BrowserBuild plannedBuild, CarInspection inspection)
                => new BrowserPreviewReference(TargetCarId, EffectiveBuild, plannedBuild, Current,
                    CartInspectionSnapshot.Capture(inspection), null, plannedBuild != null,
                    plannedBuild != null ? inspection : referenceInspection);

            internal BrowserPreviewReference WithPlanError(string error, bool planned)
                => new BrowserPreviewReference(TargetCarId, EffectiveBuild, null, Current, null, error, planned, referenceInspection);

            internal BrowserOfferStats PreparePartStats(CarInspection proposed, PartCategory category)
                => new BrowserOfferStats(TargetCarId, referenceInspection, proposed, category);
        }

        // Both inspections own their resolved build and condition data and are
        // only read by the stat projection. No reader, scope or owner travels here.
        internal sealed class BrowserOfferStats
        {
            readonly string carId;
            readonly CarInspection reference, proposed;
            readonly PartCategory category;

            internal BrowserOfferStats(string carId, CarInspection reference, CarInspection proposed, PartCategory category)
            {
                this.carId = carId;
                this.reference = reference;
                this.proposed = proposed;
                this.category = category;
            }

            internal InspectionStatPresentation Capture()
            {
                var request = new InspectionStatRequest(InspectionStatViews.PartSummary | InspectionStatViews.PartSpecific
                    | InspectionStatViews.PartEffects, new[] { category });
                return InspectionStatPresentation.Capture(carId, reference, proposed, request);
            }
        }

        // Owns only the selected build and touched inventory records. The caller's
        // existing typed owner fence must precede each use with an actual inventory.
        internal sealed class BrowserBuild
        {
            readonly Dictionary<string, CartApplyIdentityRef> virtualMembers = new Dictionary<string, CartApplyIdentityRef>();
            readonly Dictionary<string, PartInstance> partChanges = new Dictionary<string, PartInstance>();
            readonly Dictionary<string, PartInstance> dealerChanges = new Dictionary<string, PartInstance>();
            readonly VehicleSpec fitSpec;
            internal readonly ConcreteInstalledBuildInput Input;
            internal readonly string VehicleId, GarageJobId;
            internal readonly bool HasEngine, RebuildActive, HasUnsettledRun;

            internal BrowserBuild(ConcreteInstalledBuildInput input, PartMoveCarState car,
                IEnumerable<InstalledBuildComponent> components, CartApplyWorkingSet state,
                ICartCatalogRead catalog, bool afterCart)
            {
                Input = input;
                VehicleId = car.VehicleId;
                GarageJobId = car.GarageJobId;
                HasEngine = !string.IsNullOrEmpty(car.EngineAssemblyId);
                RebuildActive = car.RebuildActive;
                HasUnsettledRun = ((ICartApplyState)state).HasUnsettledRun;
                fitSpec = catalog.Resolve(VehicleId, input.CopyDefinitions(), input.CopyTune()).spec.Copy();
                if (!afterCart) return;
                foreach (var component in components)
                    foreach (var member in component.Part?.condition?.elements ?? Array.Empty<EngineElement>())
                    {
                        var identity = state.IdentityFromOwnedField(member?.id);
                        if (identity.IsVirtual) virtualMembers[member.id] = identity;
                    }
                foreach (var change in state.ChangedPartSnapshots())
                    if (!change.Identity.IsVirtual)
                        partChanges[change.Identity.ExistingId] = change.Deleted ? null
                            : state.FindPartReadOnly(change.Identity.ExistingId)?.Copy();
                foreach (var change in state.ChangedDealerSnapshots())
                    if (!change.Identity.IsVirtual)
                        dealerChanges[change.Identity.ExistingId] = change.Deleted ? null
                            : state.TransferDealerPart(state.FindDealerStockReadOnly(change.Identity.ExistingId));
            }

            internal bool Fits(ICartCatalogRead catalog, PartDefinition definition) => catalog.Fits(fitSpec, definition);
            internal CartApplyIdentityRef MemberIdentity(string id) => virtualMembers.TryGetValue(id, out var value)
                ? value : CartApplyIdentityRef.Existing(id);

            internal PartInstance EffectivePart(PlayerProfile owner, string id)
            {
                if (id == null) return null;
                if (!partChanges.TryGetValue(id, out var owned)) owned = owner.parts.Find(part => part.instanceId == id);
                if (owned != null) return owned;
                return dealerChanges.TryGetValue(id, out var dealer) ? dealer : FindBrowserDealerPart(owner, id);
            }
        }

        internal sealed class BrowserOfferPreview
        {
            readonly double?[] change;
            internal readonly string Compatibility, Reason;
            internal readonly bool RequiresMatchingSet;
            internal readonly BrowserPosition? Position;
            internal readonly CartInspectionSnapshot Proposed;
            internal readonly InspectionStatPresentation Stats;
            internal readonly BrowserOfferStats DeferredStats;
            internal readonly int? Price, SecondaryLocalUnits, SecondaryExpressUnits, SecondaryFee, SecondaryTotal;
            internal readonly CartQueryFailure SecondaryFailure;
            internal double?[] Change => (double?[])change.Clone();

            internal BrowserOfferPreview(string compatibility, string reason, bool matching = false,
                BrowserPosition? position = null, double?[] change = null, CartInspectionSnapshot proposed = null,
                InspectionStatPresentation stats = null, int? price = null, CartQueryFailure secondaryFailure = null,
                CartApplyQuote secondaryQuote = null, BrowserOfferStats deferredStats = null)
            {
                Compatibility = compatibility;
                Reason = reason;
                RequiresMatchingSet = matching;
                Position = position;
                this.change = change ?? new double?[7];
                Proposed = proposed;
                Stats = stats;
                DeferredStats = deferredStats;
                Price = price;
                SecondaryFailure = secondaryFailure;
                SecondaryLocalUnits = secondaryQuote?.LocalUnits;
                SecondaryExpressUnits = secondaryQuote?.ExpressUnits;
                SecondaryFee = secondaryQuote?.Fee;
                SecondaryTotal = secondaryQuote?.Cost;
            }
        }

        internal static BrowserPreviewReference PrepareBrowserPreview(PlayerProfile owner, CartQueryInput input,
            ReservedBuildContext reservations, CartQueryClockInput clock, bool planned)
            => PrepareBrowserPreview(owner, input, reservations, clock, planned, null);

        // These boundaries can run in different owner-thread turns. Each call
        // owns its operation scope, and only detached reference data carries over.
        internal static BrowserPreviewReference PrepareBrowserCurrent(PlayerProfile owner)
        {
            var car = owner.SelectedCar;
            if (car == null) return new BrowserPreviewReference(null, null, null);
            using var scope = new CartQueryOperationScope(owner, includeReadProvenance: false);
            using var state = scope.OpenState();
            return CaptureBrowserCurrent(car.instanceId, state, scope.GetCatalog());
        }

        internal static string PriceBrowserPlan(PlayerProfile owner, BrowserPreviewReference current,
            CartQueryInput input, ReservedBuildContext reservations, CartQueryClockInput clock)
        {
            using var scope = new CartQueryOperationScope(owner, includeReadProvenance: false);
            var total = EvaluateTotal(scope, current.TargetCarId, input, reservations, null, clock,
                validateBlocks: true, includeOwnerReservation: false, useSparseTotalLedger: true);
            return total.Success ? null : total.ErrorMessage;
        }

        internal static BrowserPreviewReference PrepareBrowserPlan(PlayerProfile owner, BrowserPreviewReference current,
            CartQueryInput input, bool planned)
        {
            using var scope = new CartQueryOperationScope(owner, includeReadProvenance: false);
            using var state = scope.OpenState();
            try { return ProjectBrowserPlan(owner, current, input, planned, state, scope.GetCatalog()); }
            catch (Exception error) { return current.WithPlanError(error.Message, planned); }
        }

        static BrowserPreviewReference CaptureBrowserCurrent(string carId, CartApplyWorkingSet state,
            ICartCatalogRead catalog)
        {
            var facts = BuildFacts(state, carId, catalog);
            var current = string.IsNullOrEmpty(facts.Car.EngineAssemblyId) ? null
                : CalculateInspection(state, catalog, false, facts, false, out _);
            var build = new BrowserBuild(facts.Input, facts.Car, facts.Components, state, catalog, false);
            return new BrowserPreviewReference(carId, build, current);
        }

        static BrowserPreviewReference ProjectBrowserPlan(PlayerProfile owner, BrowserPreviewReference current,
            CartQueryInput input, bool planned, CartApplyWorkingSet state, ICartCatalogRead catalog)
        {
            BrowserCartReplay.Apply(owner, state, current.TargetCarId, input);
            var facts = BuildFacts(state, current.TargetCarId, catalog);
            var inspection = CalculateInspection(state, catalog, false, facts, false, out _);
            var build = planned ? new BrowserBuild(facts.Input, facts.Car, facts.Components, state, catalog, true) : null;
            return current.WithPlan(build, inspection);
        }

        static BrowserPreviewReference PrepareBrowserPreview(PlayerProfile owner, CartQueryInput input,
            ReservedBuildContext reservations, CartQueryClockInput clock, bool planned,
            Action<BrowserPreviewReference, CartApplyWorkingSet, ICartCatalogRead> detail)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            var car = owner.SelectedCar;
            if (car == null) return new BrowserPreviewReference(null, null, null);
            using (var scope = new CartQueryOperationScope(owner))
            using (var currentState = scope.OpenState())
            {
                var catalog = scope.GetCatalog();
                var current = CaptureBrowserCurrent(car.instanceId, currentState, catalog);
                if (input == null || input.Count == 0 && !input.HasCaptureError)
                    return Complete(current, currentState);

                var total = EvaluateTotal(scope, car.instanceId, input, reservations, null, clock,
                    validateBlocks: true, includeOwnerReservation: false);
                if (!total.Success) return Complete(current.WithPlanError(total.ErrorMessage, planned), currentState);

                using (var planState = scope.OpenState())
                {
                    BrowserPreviewReference plan;
                    try
                    {
                        plan = ProjectBrowserPlan(owner, current, input, planned, planState, catalog);
                    }
                    catch (Exception error)
                    {
                        return Complete(current.WithPlanError(error.Message, planned), currentState);
                    }
                    return Complete(plan, planned ? planState : currentState);
                }

                BrowserPreviewReference Complete(BrowserPreviewReference result, CartApplyWorkingSet effectiveState)
                {
                    detail?.Invoke(result, effectiveState, catalog);
                    return result;
                }
            }
        }

        internal static CartInspectionSnapshot BrowserCurrentNoWear(PlayerProfile owner, BrowserPreviewReference browser)
        {
            if (browser.Current == null) return null;
            using (var scope = new CartQueryOperationScope(owner))
            using (var state = scope.OpenState())
            {
                var catalog = scope.GetCatalog();
                var facts = BuildFacts(state, browser.TargetCarId, catalog);
                return CaptureHealthyPreview(state, browser.TargetCarId, catalog, false, facts).Inspection;
            }
        }

        internal static BrowserOfferClassification ClassifyBrowserOffer(PlayerProfile owner,
            BrowserPreviewReference browser, string definitionId)
        {
            using (var scope = new CartQueryOperationScope(owner))
            {
                var catalog = scope.GetCatalog();
                return ClassifyBrowserOffer(browser, catalog, catalog.FindDefinition(definitionId), out _);
            }
        }

        static BrowserOfferClassification ClassifyBrowserOffer(BrowserPreviewReference browser,
            ICartCatalogRead catalog, PartDefinition definition, out BuildResolution structural)
        {
            structural = null;
            if (browser.NoTarget) return new BrowserOfferClassification("Unavailable", "No car selected.");
            if (browser.Unavailable) return new BrowserOfferClassification("Unavailable", browser.PlanError);
            var build = browser.EffectiveBuild;
            if (definition == null || !build.Fits(catalog, definition))
                return new BrowserOfferClassification("Incompatible", "Mounting, bore, fuel type or controller interface does not fit this build.");

            string compatibility = "Compatible";
            if (definition.category == PartCategory.Camshaft || definition.category == PartCategory.Followers)
            {
                structural = ResolveBrowserSubstitution(build, catalog, definition);
                if (structural.errors.Any(error => error.Contains("cannot mate")))
                    compatibility = "Requires supporting changes";
            }
            return browser.Reference == null
                ? new BrowserOfferClassification(compatibility, "Attach an engine to compare performance.")
                : new BrowserOfferClassification(compatibility, "", true);
        }

        static BuildResolution ResolveBrowserSubstitution(BrowserBuild build, ICartCatalogRead catalog, PartDefinition definition)
        {
            var map = build.Input.CopyDefinitions();
            map[definition.category] = definition.id;
            return catalog.Resolve(build.VehicleId, map, build.Input.CopyTune());
        }

        internal static BrowserPosition[] BrowserPositions(PlayerProfile owner, BrowserPreviewReference browser,
            string definitionId, string role)
        {
            if (browser.NoTarget) return Array.Empty<BrowserPosition>();
            using (var scope = new CartQueryOperationScope(owner))
            {
                var catalog = scope.GetCatalog();
                var definition = catalog.FindDefinition(definitionId);
                return Positions(browser.EffectiveBuild, catalog, definition, role, out _);
            }
        }

        static BrowserPosition[] Positions(BrowserBuild build, ICartCatalogRead catalog,
            PartDefinition definition, string role, out PartInstance fitted)
        {
            fitted = null;
            if (definition == null || !catalog.Fits(catalog.Spec(build.VehicleId), definition))
                return Array.Empty<BrowserPosition>();
            var category = definition.category;
            bool corner = category == PartCategory.Tires || category == PartCategory.Wheels;
            fitted = build.Input.CopyFittedPart(corner ? category.ToString() : null, definition.id);
            if (fitted == null) return Array.Empty<BrowserPosition>();
            if (corner) return Enumerable.Range(0, 4).Select(index => BrowserPosition.ForCorner(category, index)).ToArray();
            return fitted.condition.elements.Where(member => member.role == role).Select(member =>
                BrowserPosition.ForMember(build.MemberIdentity(member.id), member.cylinder < 0 ? member.role
                    : "Cylinder " + (member.cylinder + 1) + " / " + member.role
                        + (member.valve < 0 ? "" : " " + (member.valve + 1)))).ToArray();
        }

        internal static BrowserOfferPreview EvaluateBrowserOffer(PlayerProfile owner, BrowserPreviewReference browser,
            string definitionId, string assetId = null, bool unit = false, BrowserPosition? position = null,
            bool includeStats = false, bool includeInspection = true, bool deferStats = false)
        {
            using (var scope = new CartQueryOperationScope(owner))
            {
                var catalog = scope.GetCatalog();
                var definition = catalog.FindDefinition(definitionId);
                var actualPart = !unit && assetId != null ? owner.parts.Find(part => part.instanceId == assetId)
                    ?? FindBrowserDealerPart(owner, assetId) : null;
                var actualUnit = unit && assetId != null ? owner.looseEngineElements.Find(value => value.element.id == assetId)
                    ?? owner.inventory.dealer.Find(stock => stock.IsUnit && stock.Id == assetId)?.unit : null;
                if (!browser.NoTarget && !browser.Unavailable && assetId != null
                    && (unit ? actualUnit == null : actualPart == null))
                    return new BrowserOfferPreview("Unavailable", "Part no longer exists.");
                return EvaluateBrowserOffer(owner, browser, catalog, definition, actualPart, actualUnit,
                    position, includeStats, null, null, includeInspection: includeInspection, deferStats: deferStats);
            }
        }

        static PartInstance FindBrowserDealerPart(PlayerProfile owner, string id)
            => owner.inventory.dealer.Find(stock => stock.IsPart && stock.Id == id)?.part;

        internal static BrowserOfferPreview PreviewBrowserNewUnit(PlayerProfile owner, CartQueryInput input,
            ReservedBuildContext reservations, CartQueryClockInput clock, bool planned, string definitionId,
            string role, IEnumerable<BrowserPosition> positions, bool includeStats = false, bool deferStats = false)
        {
            BrowserOfferPreview result = null;
            PrepareBrowserPreview(owner, input, reservations, clock, planned, (browser, state, catalog) =>
            {
                var definition = catalog.FindDefinition(definitionId);
                if (definition == null)
                {
                    result = new BrowserOfferPreview("Unavailable", "Part no longer exists.");
                    return;
                }
                var count = InventoryUnits.Count(owner, owner.SelectedCar, definition);
                using (var shelf = ScopedMarketReadSet.OpenBorrowed(owner, catalog))
                {
                    var price = shelf.Quote(definition, count, unit: true).Cost;
                    var member = EngineElements.Create(definition.category);
                    member.id = "native-offer-unit";
                    member.definitionId = definition.id;
                    member.role = role;
                    member.cylinder = -1;
                    member.valve = -1;
                    var unit = new LooseEngineElement
                    { definitionId = definition.id, element = member, tireUnit = definition.category == PartCategory.Tires };
                    var available = Positions(browser.EffectiveBuild, catalog, definition, role, out _);
                    var selected = (positions ?? Enumerable.Empty<BrowserPosition>()).Where(available.Contains).Distinct().ToArray();
                    if (selected.Length == 0 && available.Length > 0) selected = new[] { available[0] };
                    BrowserPosition? first = selected.Length == 0 ? (BrowserPosition?)null : selected[0];
                    result = EvaluateBrowserOffer(owner, browser, catalog, definition, null, unit, first,
                        includeStats, price, selected.Length <= 1 ? null : (Func<CarInspection>)(() =>
                        {
                            var row = new PartCartLine
                            {
                                action = CartAction.NewUnits, definitionId = definition.id, role = role,
                                quantity = selected.Length, install = true,
                                positions = selected.Select(value => value.ReplayField(state)).ToList()
                            };
                            BrowserCartReplay.Apply(owner, state, browser.TargetCarId, CartQueryInput.Capture(new[] { row }), true);
                            return CalculateInspection(state, catalog, false, BuildFacts(state, browser.TargetCarId, catalog), false, out _);
                        }), state, deferStats: deferStats);
                }
            });
            return result ?? new BrowserOfferPreview("Unavailable", "No car selected.");
        }

        static BrowserOfferPreview EvaluateBrowserOffer(PlayerProfile owner, BrowserPreviewReference browser,
            ICartCatalogRead catalog, PartDefinition definition, PartInstance actualPart, LooseEngineElement unit,
            BrowserPosition? position, bool includeStats, int? price, Func<CarInspection> secondary,
            CartApplyWorkingSet secondaryState = null, bool includeInspection = true, bool deferStats = false)
        {
            using var coreTiming = CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.BrowserOfferCore);
            var classification = ClassifyBrowserOffer(browser, catalog, definition, out var structural);
            if (!classification.RequiresEstimate)
                return new BrowserOfferPreview(classification.Compatibility, classification.Reason, price: price);
            var build = browser.EffectiveBuild;
            var category = definition.category;
            string compatibility = classification.Compatibility;
            string slot = category.ToString();
            bool matching = false;
            var change = new double?[7];
            CarInspection proposed;
            string reason;
            try
            {
                InspectionBuild candidate;
                if (unit == null)
                {
                    var effective = build.EffectivePart(owner, actualPart?.instanceId);
                    var replacementDefinition = effective == null ? definition : catalog.FindDefinition(effective.definitionId);
                    RequireBrowserBaseFit(catalog, build, replacementDefinition);
                    candidate = build.Input.InspectReplacement(catalog, replacementDefinition, effective, false);
                    if (effective != null) RequireExistingBrowserReplacement(effective, replacementDefinition, candidate.build.spec);
                }
                else
                {
                    var available = Positions(build, catalog, definition, unit.element.role, out var pack);
                    matching = available.Length == 0;
                    if (matching)
                    {
                        position = null;
                        RequireBrowserBaseFit(catalog, build, definition);
                        candidate = build.Input.InspectReplacement(catalog, definition, null, false);
                        var replacement = candidate.components.Single(part => part.slot == slot);
                        EngineElements.Ensure(candidate.build.spec, definition, replacement);
                        int index = Array.FindIndex(replacement.condition.elements, member => member.role == unit.element.role);
                        if (index < 0) throw new InvalidOperationException("This unit has no matching position in the proposed set.");
                        var target = replacement.condition.elements[index];
                        var incoming = unit.element.Copy();
                        incoming.cylinder = target.cylinder;
                        incoming.valve = target.valve;
                        replacement.condition.elements[index] = incoming;
                        EngineElementService.RefreshAggregate(replacement.condition);
                    }
                    else
                    {
                        if (!position.HasValue || !available.Contains(position.Value)) position = available[0];
                        var selected = position.Value;
                        int index = selected.Kind == BrowserPositionKind.EngineMember
                            ? Array.FindIndex(pack.condition.elements, member => build.MemberIdentity(member.id) == selected.Member)
                            : selected.Corner;
                        var installed = BrowserUnitInspection.Apply(pack, unit, index, build.GarageJobId,
                            build.RebuildActive, build.HasUnsettledRun, catalog, catalog.Spec(build.VehicleId));
                        candidate = build.Input.InspectReplacement(catalog, definition, installed, true);
                    }
                }
                structural ??= ResolveBrowserSubstitution(build, catalog, definition);
                if (candidate.build.errors.Any(error => !error.StartsWith("Failed ", StringComparison.Ordinal)))
                    return new BrowserOfferPreview(compatibility, string.Join("\n", candidate.build.errors.Concat(structural.warnings)),
                        matching, position, price: price);

                proposed = CalculateBrowserInspection(candidate);
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.BrowserOfferChanges))
                {
                    reason = string.Join("\n", structural.errors.Concat(structural.warnings).Concat(proposed.warnings
                        .Select(warning => warning.title + ": " + warning.explanation + " " + warning.suggestion)).Distinct());
                    var prior = build.Input.CopyFittedPart(slot);
                    CaptureBrowserChanges(browser.Reference, proposed, candidate, definition, catalog, prior,
                        actualPart, unit, matching, position, build, change);
                }
            }
            catch (Exception error)
            {
                return new BrowserOfferPreview(compatibility, "Performance estimate unavailable: " + error.Message,
                    matching, position, change, price: price);
            }

            CartQueryFailure secondaryFailure = null;
            CartApplyQuote secondaryQuote = null;
            if (secondary != null)
            {
                int firstEffect = secondaryState.Effects.Count;
                try
                {
                    proposed = secondary();
                    var quotes = secondaryState.Effects.Skip(firstEffect).Select(effect => effect.Quote).ToArray();
                    secondaryQuote = new CartApplyQuote(quotes.Sum(quote => quote.Cost), quotes.Sum(quote => quote.Fee),
                        quotes.Sum(quote => quote.LocalUnits), quotes.Sum(quote => quote.ExpressUnits));
                }
                catch (Exception error)
                {
                    secondaryFailure = Failure(error, CartQueryErrorStage.PhysicalRow, secondaryState.ErrorIndex);
                }
            }

            InspectionStatPresentation stats = null;
            var projection = includeStats ? browser.PreparePartStats(proposed, category) : null;
            if (projection != null && !deferStats)
                using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PhysicalStats))
                    stats = projection.Capture();
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PhysicalSnapshot))
                return new BrowserOfferPreview(compatibility, reason, matching, position, change,
                    includeInspection ? CartInspectionSnapshot.Capture(proposed) : null, stats, price, secondaryFailure, secondaryQuote,
                    deferStats ? projection : null);
        }

        static void RequireBrowserBaseFit(ICartCatalogRead catalog, BrowserBuild build, PartDefinition definition)
        {
            if (!catalog.Fits(catalog.Spec(build.VehicleId), definition))
                throw new ArgumentException("Incompatible preview.");
        }

        static void RequireExistingBrowserReplacement(PartInstance part, PartDefinition definition, VehicleSpec spec)
        {
            var condition = part.condition;
            var invalid = condition == null ? "Condition is missing." : ValidateConditionForQuery(condition);
            if (invalid != null) throw new InvalidOperationException("Invalid offered part condition: " + invalid);
            int expected = definition.category == PartCategory.Tires ? 4 : EngineElements.Count(spec, definition);
            if (expected > 0 && condition.elements.Length != expected)
                throw new InvalidOperationException("Offered " + definition.category + " requires its existing physical members.");
            if (condition.elements.Any(member => !EngineElements.MatchesCategory(definition.category, member)))
                throw new InvalidOperationException("Offered " + definition.category + " has an incompatible member type.");
            if (definition.category == PartCategory.Clutch && definition.clutchEnvironment == ClutchEnvironment.Wet
                && (condition.clutch == null || condition.clutch.version == 0 || condition.clutch.Validate() != null
                    || condition.clutch.oilLitres > definition.clutchOilCapacityLitres))
                throw new InvalidOperationException("Offered wet clutch requires its captured fluid state.");
        }

        static void CaptureBrowserChanges(CartInspectionSnapshot reference, CarInspection proposed,
            InspectionBuild candidate, PartDefinition definition, ICartCatalogRead catalog, PartInstance prior,
            PartInstance actualPart, LooseEngineElement unit, bool matching, BrowserPosition? position,
            BrowserBuild build, double?[] change)
        {
            change[0] = proposed.peakHp - reference.PeakHp;
            change[1] = proposed.peakTorque - reference.PeakTorque;
            change[2] = proposed.vehicleMassKg - reference.VehicleMassKg;
            var category = definition.category;
            if (PartSemantics.Wears(category))
            {
                double health = unit != null ? unit.element.health : actualPart == null ? 1
                    : category == PartCategory.Tires ? LowestBrowserTireHealth(actualPart.condition) : actualPart.condition.health;
                double priorHealth = prior == null ? 0 : category == PartCategory.Tires
                    ? LowestBrowserTireHealth(prior.condition) : prior.condition.health;
                if (matching) health = candidate.components.Single(part => part.slot == category.ToString()).condition.health;
                if (prior != null && position.HasValue && unit != null && !matching)
                {
                    var selected = position.Value;
                    if (unit.tireUnit && selected.Kind == BrowserPositionKind.TireCorner)
                        priorHealth = TireDynamics.RemainingHealth(prior.condition.tires[selected.Corner]);
                    else if (selected.Kind == BrowserPositionKind.EngineMember)
                        priorHealth = prior.condition.elements.FirstOrDefault(member => build.MemberIdentity(member.id) == selected.Member)?.health ?? priorHealth;
                }
                change[3] = (health - priorHealth) * 100;
            }
            var previousDefinition = prior == null ? null : catalog.FindDefinition(prior.definitionId);
            if (previousDefinition != null && PartSemantics.TorqueRated(category)) change[4] = definition.torqueLimitNm - previousDefinition.torqueLimitNm;
            if (previousDefinition != null && PartSemantics.EngineStrengthRated(category)) change[5] = definition.rpmLimit - previousDefinition.rpmLimit;
            change[6] = proposed.radiatorWattsPerC - reference.RadiatorWattsPerC;
        }

        static double LowestBrowserTireHealth(ComponentCondition condition)
        {
            var tires = condition == null ? null : ReadQueryTires(condition);
            return tires?.Length == 4 ? tires.Min(TireDynamics.RemainingHealth) : 1;
        }

        static CarInspection CalculateBrowserInspection(InspectionBuild build)
        {
            CarSimulation simulation;
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PhysicalPrepare))
                simulation = CarInspection.PrepareCar(build);
            CartQueryOperationScope.RecordForChecks(CartQueryCheckOperation.PhysicalCalculation);
            using (CartQueryWorkTiming.Measure(CartQueryWorkTiming.Phase.PhysicalCalculate))
                return CarInspection.CalculatePrepared(build, simulation, false);
        }
    }
}
