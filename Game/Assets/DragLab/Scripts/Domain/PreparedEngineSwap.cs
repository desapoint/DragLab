using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    /// <summary>
    /// Detached intent for a reviewed engine swap. It captures only the owner, target,
    /// donor, outgoing assembly and physical descendants that the transition can touch.
    /// </summary>
    internal sealed class PreparedEngineSwap
    {
        readonly string selectedCarId;
        readonly EngineRebuildCarState selectedCar;
        readonly EngineRebuildCarState targetCar;
        readonly EngineRebuildEngineFacts donor;
        readonly EngineRebuildEngineFacts outgoing;
        readonly string donorName, outgoingName;
        readonly string[] affectedPartIds;
        readonly PartInstance[] affectedParts;

        internal string EngineId { get; }
        internal string TargetCarId { get; }
        internal string ExpectedOutgoingId { get; }

        PreparedEngineSwap(string engineId, string targetCarId, string selectedCarId,
            EngineRebuildCarState selectedCar, EngineRebuildCarState targetCar,
            EngineRebuildEngineFacts donor, EngineRebuildEngineFacts outgoing,
            string donorName, string outgoingName, string[] affectedPartIds, PartInstance[] affectedParts)
        {
            EngineId = engineId;
            TargetCarId = targetCarId;
            this.selectedCarId = selectedCarId;
            this.selectedCar = selectedCar;
            this.targetCar = targetCar;
            this.donor = donor;
            this.outgoing = outgoing;
            this.donorName = donorName;
            this.outgoingName = outgoingName;
            this.affectedPartIds = affectedPartIds ?? Array.Empty<string>();
            this.affectedParts = affectedParts ?? Array.Empty<PartInstance>();
            ExpectedOutgoingId = outgoing?.EngineId;
        }

        internal static PreparedEngineSwap Capture(PlayerProfile owner, string engineId, string targetCarId)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (string.IsNullOrEmpty(engineId)) throw new ArgumentException("Engine identity is required.", nameof(engineId));
            if (string.IsNullOrEmpty(targetCarId)) throw new ArgumentException("Target car identity is required.", nameof(targetCarId));

            // These existing guards reject active runs/rebuild reservations and require a
            // genuinely stored donor without repairing or normalizing any source records.
            var incoming = AssemblyOperations.Stored(owner, engineId);
            var target = AssemblyOperations.MutableCar(owner, targetCarId);
            if (!AssemblyOperations.Fits(incoming, target))
                throw new InvalidOperationException("Engine mounts are incompatible with this chassis.");

            string selectedId = owner.selectedOwnedVehicleId;
            var selected = owner.cars.Find(car => car.instanceId == selectedId)
                ?? throw new InvalidOperationException("Selected cart owner no longer exists.");
            var outgoingEngine = string.IsNullOrEmpty(target.engineAssemblyId)
                ? null : owner.engines.Find(engine => engine.instanceId == target.engineAssemblyId)
                    ?? throw new InvalidOperationException("Target engine no longer exists.");
            if (outgoingEngine != null && outgoingEngine.parentVehicleId != targetCarId)
                throw new InvalidOperationException("Target engine ownership changed. Reopen swap preview.");

            var selectedSnapshot = selectedId == targetCarId ? null :
                new EngineRebuildCarState(selected);
            var targetSnapshot = new EngineRebuildCarState(target);
            var donorSnapshot = new EngineRebuildEngineFacts(incoming);
            var outgoingSnapshot = outgoingEngine == null ? null : new EngineRebuildEngineFacts(outgoingEngine);

            string[] partIds = AffectedPartIds(target, incoming, outgoingEngine);
            PartInstance[] partSnapshots = CaptureParts(owner, partIds);

            return new PreparedEngineSwap(engineId, targetCarId, selectedId,
                selectedSnapshot, targetSnapshot, donorSnapshot, outgoingSnapshot,
                incoming.customName, outgoingEngine?.customName, partIds, partSnapshots);
        }

        internal void VerifyOwner(PlayerProfile owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (owner.selectedOwnedVehicleId != selectedCarId)
                throw new InvalidOperationException("Cart owner changed. Reopen swap preview.");

            var selected = owner.cars.Find(car => car.instanceId == selectedCarId);
            var target = owner.cars.Find(car => car.instanceId == TargetCarId);
            var incoming = owner.engines.Find(engine => engine.instanceId == EngineId);
            if (selected == null || target == null || incoming == null ||
                (selectedCar != null && !selectedCar.Matches(selected)) ||
                !targetCar.Matches(target) || incoming.customName != donorName ||
                !donor.Matches(owner, donor.ParentVehicleId))
                throw new InvalidOperationException("Engine owner changed. Reopen swap preview.");

            var outgoingNow = string.IsNullOrEmpty(target.engineAssemblyId)
                ? null : owner.engines.Find(engine => engine.instanceId == target.engineAssemblyId);
            if (outgoing == null ? outgoingNow != null : outgoingNow == null ||
                outgoingNow.customName != outgoingName || !outgoing.Matches(owner, TargetCarId))
                throw new InvalidOperationException("Target engine changed. Reopen swap preview.");

            string[] currentPartIds = AffectedPartIds(target, incoming, outgoingNow);
            if (!currentPartIds.SequenceEqual(affectedPartIds, StringComparer.Ordinal))
                throw new InvalidOperationException("Engine assembly members changed. Reopen swap preview.");
            var currentParts = CaptureParts(owner, currentPartIds);
            for (int i = 0; i < currentParts.Length; i++)
            {
                if (!EngineRebuildQuote.SamePart(affectedParts[i], currentParts[i]))
                    throw new InvalidOperationException("Engine component changed. Reopen swap preview.");
            }
        }

        internal PreparedEngineSwapResult Apply(CartApplyWorkingSet state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var requested = state.FindEngine(EngineId)
                ?? throw new InvalidOperationException("Engine no longer exists.");
            string retainedId;
            if (requested.ParentVehicleId == TargetCarId)
            {
                // An accepted ordered cart row may already have moved this exact donor
                // onto the reviewed destination. Preserve that row's effect as the swap.
                var initiallyOutgoing = string.IsNullOrEmpty(ExpectedOutgoingId)
                    ? null : state.FindEngine(ExpectedOutgoingId);
                retainedId = initiallyOutgoing != null && string.IsNullOrEmpty(initiallyOutgoing.ParentVehicleId)
                    ? ExpectedOutgoingId : null;
            }
            else
            {
                if (!string.IsNullOrEmpty(requested.ParentVehicleId))
                    throw new InvalidOperationException("Prepared engine moved to another destination.");
                retainedId = InstalledEngineTransition.SwapStored(state, EngineId, TargetCarId, state.Catalog);
            }
            return new PreparedEngineSwapResult(EngineId, TargetCarId,
                ExpectedOutgoingId, retainedId, affectedPartIds);
        }

        static string[] AffectedPartIds(OwnedCar target,
            EngineAssemblyInstance incoming, EngineAssemblyInstance outgoing)
        {
            var ids = new List<string>();
            AddEngineParts(target.installed?.slots, ids);
            AddEngineParts(incoming.slots, ids);
            AddEngineParts(outgoing?.slots, ids);
            return ids.ToArray();
        }

        static void AddEngineParts(IList<SlotBinding> bindings, List<string> ids)
        {
            if (bindings == null) return;
            foreach (var binding in bindings)
            {
                if (binding == null || !AssemblyOperations.TryGetNamedSlot(binding.slot, out var category) ||
                    !MechanicalCatalog.EngineSlot(category)) continue;
                if (string.IsNullOrEmpty(binding.partInstanceId))
                    throw new InvalidOperationException("Engine assembly member has no identity.");
                if (!ids.Contains(binding.partInstanceId, StringComparer.Ordinal)) ids.Add(binding.partInstanceId);
            }
        }

        static PartInstance[] CaptureParts(PlayerProfile owner, string[] orderedIds)
        {
            var result = new PartInstance[orderedIds.Length];
            using (var index = OwnedPartIdentityIndex.BuildRequested(owner.parts, orderedIds))
            {
                for (int i = 0; i < orderedIds.Length; i++)
                {
                    if (!index.TryGetPosition(orderedIds[i], out int position))
                        throw new InvalidOperationException("Engine assembly member no longer exists.");
                    result[i] = owner.parts[position].Copy();
                }
            }
            return result;
        }
    }

    /// <summary>Detached receipt facts for the swap portion of a scoped payment.</summary>
    internal sealed class PreparedEngineSwapResult
    {
        internal readonly string EngineId, TargetCarId, ExpectedOutgoingEngineId, OutgoingEngineId;
        internal readonly IReadOnlyList<string> AffectedPartIds;
        internal string ExpectedOutgoingId => ExpectedOutgoingEngineId;
        internal PreparedEngineSwapResult(string engineId, string targetCarId,
            string expectedOutgoingEngineId, string outgoingEngineId, IEnumerable<string> affectedPartIds)
        {
            EngineId = engineId;
            TargetCarId = targetCarId;
            ExpectedOutgoingEngineId = expectedOutgoingEngineId;
            OutgoingEngineId = outgoingEngineId;
            AffectedPartIds = Array.AsReadOnly((affectedPartIds ?? Enumerable.Empty<string>()).ToArray());
        }
    }
}
