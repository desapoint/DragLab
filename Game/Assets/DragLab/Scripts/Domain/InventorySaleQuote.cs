using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    /// <summary>
    /// Read-only, owner-scoped terms for a direct inventory sale. The legacy
    /// ValuationQuote remains the oracle and UI contract; this quote keeps typed
    /// witnesses instead of serializing the complete player profile.
    /// </summary>
    internal sealed class InventorySaleQuote
    {
        readonly CheckoutValuationPolicySnapshot policy;
        readonly PartInstance[] parts;
        readonly PartProductValue[] definitions;
        readonly ReservedBuildContext reservations;
        readonly MechanicalCatalog engineCatalog;
        readonly EngineRebuildEngineFacts engine;
        readonly string engineName;
        readonly EngineRebuildCarState attachedCar;
        readonly LooseElementWitness looseElement;
        readonly ValuationQuote terms;

        internal string Id => terms.Id;
        internal ValuationKind Kind => terms.Kind;
        internal string AssetId => terms.AssetId;
        internal string BuyerId => terms.BuyerId;
        internal string BuyerName => terms.BuyerName;
        internal ValuationQuote Terms => terms;
        internal long Revision => terms.Revision;
        internal long IssuedUtcTicks => terms.IssuedUtcTicks;
        internal long ExpiresUtcTicks => terms.ExpiresUtcTicks;
        internal long OwnerLastEconomyUtcTicks { get; }
        internal int OwnerCash { get; }
        internal int Total => terms.Total;
        internal double LoosePartTotal => terms.LoosePartTotal;
        internal bool Complete => terms.Complete;
        internal bool Faulty => terms.Faulty;
        internal bool Reserved => terms.Reserved;
        internal ReadOnlyCollection<string> IncludedIds => terms.IncludedIds;
        internal ReadOnlyCollection<string> RetainedIds => terms.RetainedIds;
        internal ReadOnlyCollection<string> Warnings => terms.Warnings;
        internal ReadOnlyCollection<ValuationLine> Lines => terms.Lines;
        internal EngineRebuildEngineFacts EngineBefore => engine;
        internal string EngineNameBefore => engineName;
        internal EngineRebuildCarState MountedCarBefore => attachedCar;

        internal CartApplyPartSnapshot[] CapturePartsBefore()
        {
            var capture = new CartApplyCaptureContext();
            return parts.Select(part => new CartApplyPartSnapshot(CartApplyIdentityRef.Existing(part.instanceId),
                false, -1, -1, part, CartApplyIdentityRef.Existing, capture)).ToArray();
        }

        internal CartApplyUnitSnapshot CaptureLooseUnitBefore() => looseElement?.CaptureBefore();

        InventorySaleQuote(PlayerProfile owner, MechanicalCatalog catalog, ICartCatalogRead reads,
            ValuationPolicy valuationPolicy, ValuationQuote captured, ReservedBuildContext reservations)
        {
            terms = captured;
            this.reservations = reservations;
            policy = CheckoutValuationPolicySnapshot.Capture(valuationPolicy);
            OwnerLastEconomyUtcTicks = owner.lastEconomyUtcTicks;
            OwnerCash = owner.cash;

            var included = new HashSet<string>(captured.IncludedIds.Concat(captured.RetainedIds), StringComparer.Ordinal);
            parts = owner.parts.Where(part => part != null && included.Contains(part.instanceId))
                .Select(part => part.Copy()).ToArray();
            if (captured.Kind == ValuationKind.Engine)
            {
                var source = owner.engines.Single(item => item != null && item.instanceId == captured.AssetId);
                engine = new EngineRebuildEngineFacts(source);
                engineName = source.customName;
                // Authored vehicle specs are owned by the catalogue and exposed as copies.
                engineCatalog = catalog;
                if (!string.IsNullOrEmpty(source.parentVehicleId))
                    attachedCar = new EngineRebuildCarState(owner.cars.Single(item => item != null && item.instanceId == source.parentVehicleId));
            }
            if (captured.Kind == ValuationKind.LooseElement)
                looseElement = new LooseElementWitness(owner.looseEngineElements.Single(item => item?.element?.id == captured.AssetId));

            definitions = ReadDefinitions(reads).ToArray();
        }

        internal static InventorySaleQuote Capture(PlayerProfile owner, MechanicalCatalog catalog,
            ValuationPolicy policy, ValuationKind kind, string assetId, string buyerId,
            long nowTicks, IEnumerable<string> retain = null, ReservedBuildContext reservations = null)
        {
            if (owner == null || catalog == null || policy == null)
                throw new InvalidOperationException("Sale owner, catalogue or policy is unavailable.");
            using var reads = CartApplyCatalogReaders.Scoped(catalog);
            reservations ??= ReservedBuildContext.FromImportedResults(null);
            ValidateOwner(owner, catalog, reads, policy, reservations);
            var terms = Valuations.CaptureInventorySaleTerms(owner, catalog, reads, policy,
                kind, assetId, buyerId, nowTicks, retain);
            return new InventorySaleQuote(owner, catalog, reads, policy, terms, reservations);
        }

        /// <summary>Returns null when the owner still matches the accepted sale terms.</summary>
        internal string VerifyOwner(PlayerProfile owner, MechanicalCatalog catalog,
            ValuationPolicy valuationPolicy, long nowTicks)
        {
            if (owner == null || catalog == null || valuationPolicy == null)
                return "Sale owner, catalogue or policy is unavailable.";
            try { PaidEconomy.Guard(owner, nowTicks, Id); }
            catch (InvalidOperationException error) { return error.Message; }
            if (nowTicks < IssuedUtcTicks || nowTicks >= ExpiresUtcTicks || nowTicks < OwnerLastEconomyUtcTicks)
                return "Quote expired or the saved clock moved backwards. Refresh.";
            if (owner.revision != Revision || owner.lastEconomyUtcTicks != OwnerLastEconomyUtcTicks || owner.cash != OwnerCash)
                return "Owner revision, cash or economy clock changed. Refresh.";
            try
            {
                if (!policy.Matches(valuationPolicy)) return "Valuation policy changed. Refresh.";
                if (engineCatalog != null && !ReferenceEquals(engineCatalog, catalog))
                    return "The engine's authored catalogue changed. Refresh.";
                using var reads = CartApplyCatalogReaders.Scoped(catalog);
                ValidateOwner(owner, catalog, reads, valuationPolicy, reservations);
                if (!PartsMatch(owner) || !EngineMatches(owner) || !LooseElementMatches(owner) || !DefinitionsMatch(reads))
                    return "Sale asset, condition or catalogue changed. Refresh.";

                var current = Valuations.CaptureInventorySaleTerms(owner, catalog, reads, valuationPolicy,
                    Kind, AssetId, BuyerId, IssuedUtcTicks, RetainedIds, Id);
                if (current.Reserved) return "Asset reserved by a rebuild or unsettled run. Inspection only.";
                if (current.Total != Total || current.Complete != Complete || current.Faulty != Faulty ||
                    current.Reserved != Reserved || !current.IncludedIds.SequenceEqual(IncludedIds) ||
                    !current.RetainedIds.SequenceEqual(RetainedIds) || !current.Warnings.SequenceEqual(Warnings) ||
                    current.LoosePartTotal != LoosePartTotal || current.Lines.Count != Lines.Count ||
                    !current.Lines.Zip(Lines, SameLine).All(match => match))
                    return "Quote contents changed. Refresh.";
            }
            catch (Exception error) { return "Quote unavailable: " + error.Message; }
            return Reserved ? "Asset reserved by a rebuild or unsettled run. Inspection only." : null;
        }

        static void ValidateOwner(PlayerProfile owner, MechanicalCatalog catalog, ICartCatalogRead reads,
            ValuationPolicy policy, ReservedBuildContext reservations)
        {
            policy.Validate();
            using var ownedReads = ReferenceEquals(owner.catalog, catalog) ? null : CartApplyCatalogReaders.Scoped(owner.catalog);
            string invalid = MechanicsOwnership.ValidateForQuoteTyped(owner, reads, ownedReads ?? reads, reservations);
            if (invalid != null) throw new InvalidOperationException(invalid);
        }

        static bool SameLine(ValuationLine a, ValuationLine b) => a.AssetId == b.AssetId && a.Label == b.Label &&
            a.Before == b.Before && a.After == b.After && a.Explanation == b.Explanation;

        bool PartsMatch(PlayerProfile owner)
        {
            var ids = new HashSet<string>(terms.IncludedIds.Concat(terms.RetainedIds), StringComparer.Ordinal);
            if (Kind == ValuationKind.Engine) ids.Remove(AssetId);
            var current = owner.parts.Where(part => part != null && ids.Contains(part.instanceId)).ToArray();
            if (current.Length != parts.Length) return false;
            for (int i = 0; i < parts.Length; i++)
                if (!EngineRebuildQuote.SamePart(parts[i], current[i])) return false;
            return true;
        }

        bool EngineMatches(PlayerProfile owner)
        {
            if (engine == null) return true;
            var current = owner.engines?.SingleOrDefault(item => item?.instanceId == AssetId);
            if (current == null || current.customName != engineName || !engine.Same(new EngineRebuildEngineFacts(current))) return false;
            if (attachedCar == null) return string.IsNullOrEmpty(current.parentVehicleId);
            var car = owner.cars?.SingleOrDefault(item => item?.instanceId == current.parentVehicleId);
            return attachedCar.Matches(car);
        }

        bool LooseElementMatches(PlayerProfile owner)
        {
            if (looseElement == null) return true;
            var current = owner.looseEngineElements?.SingleOrDefault(item => item?.element?.id == AssetId);
            return looseElement.Matches(current);
        }

        bool DefinitionsMatch(ICartCatalogRead reads)
        {
            int index = 0;
            foreach (var definition in ReadDefinitions(reads))
                if (index >= definitions.Length || !definitions[index++].RawEquals(definition)) return false;
            return index == definitions.Length;
        }

        IEnumerable<PartProductValue> ReadDefinitions(ICartCatalogRead reads)
        {
            var ids = parts.SelectMany(PartDefinitionIds);
            if (looseElement != null) ids = ids.Append(looseElement.DefinitionId);
            return ids.Distinct().OrderBy(id => id, StringComparer.Ordinal)
                .Select(id => PartProductValue.Capture(reads.FindDefinition(id)));
        }

        static IEnumerable<string> PartDefinitionIds(PartInstance part)
        {
            yield return part.definitionId;
            var members = part.condition?.elements;
            if (members?.Length != 4 || !(members[0] is TireCondition || members[0] is WheelElement))
                yield break;
            foreach (var member in members)
                if (!string.IsNullOrEmpty(member?.definitionId)) yield return member.definitionId;
        }

        sealed class LooseElementWitness
        {
            readonly LooseEngineElement value;
            internal string DefinitionId => value.definitionId;
            internal CartApplyUnitSnapshot CaptureBefore() => new CartApplyUnitSnapshot(
                CartApplyIdentityRef.Existing(value.element.id), false, -1, -1, value,
                CartApplyIdentityRef.Existing, new CartApplyCaptureContext());
            internal LooseElementWitness(LooseEngineElement source)
            {
                value = new LooseEngineElement { definitionId = source.definitionId, storageId = source.storageId,
                    unitPrice = source.unitPrice, tireUnit = source.tireUnit, element = source.element?.Copy() };
            }
            internal bool Matches(LooseEngineElement current)
            {
                if (current == null || value.definitionId != current.definitionId || value.storageId != current.storageId ||
                    value.unitPrice != current.unitPrice || value.tireUnit != current.tireUnit) return false;
                var a = value.element; var b = current.element;
                if (a == null || b == null) return a == b;
                if (a.GetType() != b.GetType() || a.id != b.id || a.definitionId != b.definitionId || a.health != b.health ||
                    a.role != b.role || a.cylinder != b.cylinder || a.valve != b.valve || a.severity != b.severity ||
                    a.wearRemainder != b.wearRemainder || a.fault != b.fault) return false;
                if (a is TireCondition ta && b is TireCondition tb)
                    return ta.failed == tb.failed && ta.failureReason == tb.failureReason && ta.temperatureC == tb.temperatureC &&
                        ta.slipEnergyJ == tb.slipEnergyJ && ta.distanceM == tb.distanceM && ta.lastContactWorkJ == tb.lastContactWorkJ &&
                        ta.consumedLife == tb.consumedLife && ta.runningSeconds == tb.runningSeconds;
                return true;
            }
        }
    }
}
