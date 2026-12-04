using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    // A narrow, copy-on-read plan for installing or removing a part on a detached
    // engine. The plan retains only the affected engine bindings and part roots.
    internal sealed class StoredEnginePartMove
    {
        readonly PlayerProfile owner;
        readonly EngineAssemblyInstance engine;
        readonly List<SlotBinding> liveBindings;
        readonly string engineId,engineParentVehicleId,engineVehicleDefinitionId,engineStorageId;
        readonly StoredEnginePartRoot[] parts;
        readonly SlotBinding[] publishedBindings;
        readonly int expectedEngineOrder;
        bool applied;

        internal EngineAssemblyInstance Engine=>engine;
        internal SlotBinding[] BeforeBindings {get;}
        internal SlotBinding[] AfterBindings {get;}
        internal IReadOnlyList<(int Order,PartInstance Live,PartInstance Before,PartInstance After)> Parts {get;}

        sealed class StoredEnginePartRoot
        {
            internal int Order;
            internal PartInstance Live;
            internal PartInstance Before,After;
            internal PartLocation Location;
            internal string OwnerId,Slot,StorageId;
        }

        StoredEnginePartMove(PlayerProfile owner,EngineAssemblyInstance engine,List<SlotBinding> liveBindings,
            int engineOrder,SlotBinding[] beforeBindings,SlotBinding[] afterBindings,StoredEnginePartRoot[] parts)
        {
            this.owner=owner;this.engine=engine;this.liveBindings=liveBindings;expectedEngineOrder=engineOrder;
            engineId=engine.instanceId;engineParentVehicleId=engine.parentVehicleId;
            engineVehicleDefinitionId=engine.vehicleDefinitionId;engineStorageId=engine.storageId;
            BeforeBindings=beforeBindings;AfterBindings=afterBindings;this.parts=parts;
            Parts=Array.AsReadOnly(parts.Select(part=>(part.Order,part.Live,part.Before,part.After)).ToArray());
            var existing = liveBindings.ToDictionary(binding => binding.slot, StringComparer.Ordinal);
            publishedBindings = afterBindings.Select(binding =>
                existing.TryGetValue(binding.slot, out var live) && live.partInstanceId == binding.partInstanceId
                    ? live : new SlotBinding { slot = binding.slot, partInstanceId = binding.partInstanceId }).ToArray();
        }

        internal static StoredEnginePartMove Prepare(PlayerProfile owner,string engineId,string partId,bool install)
        {
            if(owner==null)throw new ArgumentNullException(nameof(owner));
            if(owner.catalog==null)throw new InvalidOperationException("Mechanical catalogue is unavailable.");
            if(owner.parts==null||owner.engines==null||owner.runCheckpoints==null)
                throw new InvalidOperationException("Stored engine inventory is unavailable.");

            var liveEngine=owner.engines.Find(item=>item!=null&&item.instanceId==engineId)
                ??throw new InvalidOperationException("Engine no longer exists.");
            var liveBindings=liveEngine.slots;
            if(liveBindings==null)throw new InvalidOperationException("Stored engine bindings are unavailable.");

            var state=new ProfileInstalledPartTransitionState(owner,true);
            using(var catalog=CartApplyCatalogReaders.Scoped(owner.catalog))
            try
            {
                var targetEngine=InstalledPartTransition.Stored(state,engineId);
                var targetPart=state.FindPart(partId)
                    ??throw new InvalidOperationException("Part no longer exists.");
                var beforeBindings=CloneBindings(targetEngine.BindingCopies);
                if(install)
                {
                    if(targetPart.location!=PartLocation.Inventory||!string.IsNullOrEmpty(targetPart.ownerId)||!string.IsNullOrEmpty(targetPart.slot))
                        throw new InvalidOperationException("Select a loose part to install.");
                    var definition=catalog.FindDefinition(targetPart.definitionId)
                        ??throw new InvalidOperationException("Part definition is unavailable.");
                    var existing=targetEngine.Bindings.FirstOrDefault(binding=>binding?.slot==definition.category.ToString());
                    if(existing!=null)
                        _=state.FindPart(existing.partInstanceId)
                            ??throw new InvalidOperationException("Stored engine contains an unresolved installed-part binding.");
                    InstalledPartTransition.InstallEnginePartAfterStored(state,catalog,targetEngine,targetPart,
                        PartMoveMemberPolicy.ProjectionRequireExisting);
                }
                else
                {
                    var binding=targetEngine.Bindings.FirstOrDefault(row=>row!=null&&row.partInstanceId==partId)
                        ??throw new InvalidOperationException("Part is not installed on this stored engine.");
                    if(!Enum.TryParse(binding.slot,out PartCategory category)||category.ToString()!=binding.slot||
                        !MechanicalCatalog.EngineSlot(category)||targetPart.location!=PartLocation.Assembly||
                        targetPart.ownerId!=engineId||targetPart.slot!=binding.slot)
                        throw new InvalidOperationException("Stored engine part placement is inconsistent.");
                    var categoryBinding=targetEngine.Bindings.FirstOrDefault(row=>row?.slot==binding.slot);
                    if(categoryBinding?.partInstanceId!=partId)
                        throw new InvalidOperationException("Stored engine part binding order is inconsistent.");
                    InstalledPartTransition.RemoveEnginePart(state,engineId,category);
                }

                var changed=state.ChangedParts;
                var roots=new StoredEnginePartRoot[changed.Count];
                for(int i=0;i<changed.Count;i++)
                {
                    var after=changed[i];
                    int order=owner.parts.FindIndex(item=>item!=null&&item.instanceId==after.instanceId);
                    if(order<0)throw new InvalidOperationException("Changed engine part is no longer in inventory.");
                    var live=owner.parts[order];
                    roots[i]=new StoredEnginePartRoot
                    {
                        Order=order,Live=live,Before=live.Copy(),After=after.Copy(),
                        Location=live.location,OwnerId=live.ownerId,Slot=live.slot,StorageId=live.storageId
                    };
                }
                var afterBindings=CloneBindings(targetEngine.BindingCopies);
                return new StoredEnginePartMove(owner,liveEngine,liveBindings,
                    owner.engines.FindIndex(item=>ReferenceEquals(item,liveEngine)),beforeBindings,afterBindings,roots);
            }
            finally{state.Dispose();}
        }

        internal bool MatchesTopology(PlayerProfile candidate)
        {
            if(applied||!ReferenceEquals(candidate,owner)||candidate?.engines==null||candidate.parts==null||
                candidate.runCheckpoints==null||candidate.runCheckpoints.Any(run=>run==null||!run.settled))return false;
            int engineOrder=candidate.engines.FindIndex(item=>ReferenceEquals(item,engine));
            if(engineOrder!=expectedEngineOrder||engineOrder<0||engineOrder>=candidate.engines.Count||!ReferenceEquals(candidate.engines[engineOrder],engine)||
                engine.instanceId!=engineId||engine.parentVehicleId!=engineParentVehicleId||
                engine.vehicleDefinitionId!=engineVehicleDefinitionId||engine.storageId!=engineStorageId||
                !string.IsNullOrEmpty(engine.parentVehicleId)||!ReferenceEquals(engine.slots,liveBindings)||
                !BindingsEqual(engine.slots,BeforeBindings))return false;
            foreach(var part in parts)
            {
                if(part.Order<0||part.Order>=candidate.parts.Count||!ReferenceEquals(candidate.parts[part.Order],part.Live)||
                    part.Live.location!=part.Location||part.Live.ownerId!=part.OwnerId||
                    part.Live.slot!=part.Slot||part.Live.storageId!=part.StorageId||
                    part.Live.instanceId!=part.Before.instanceId||part.Live.definitionId!=part.Before.definitionId)return false;
            }
            return true;
        }

        internal void Apply()
        {
            if(!MatchesTopology(owner))throw new InvalidOperationException("Stored engine or part placement changed before the move could be applied.");
            if (liveBindings.Capacity < publishedBindings.Length) liveBindings.Capacity = publishedBindings.Length;
            foreach(var part in parts)
            {
                part.Live.location=part.After.location;
                part.Live.ownerId=part.After.ownerId;
                part.Live.slot=part.After.slot;
                part.Live.storageId=part.After.storageId;
            }
            liveBindings.Clear();
            liveBindings.AddRange(publishedBindings);
            applied=true;
        }

        static SlotBinding[] CloneBindings(SlotBinding[] bindings)
            =>bindings?.Select(binding=>binding==null?null:new SlotBinding{slot=binding.slot,partInstanceId=binding.partInstanceId}).ToArray();

        static bool BindingsEqual(IList<SlotBinding> actual,SlotBinding[] expected)
        {
            if(actual==null||expected==null||actual.Count!=expected.Length)return false;
            for(int i=0;i<expected.Length;i++)
                if(actual[i]?.slot!=expected[i]?.slot||actual[i]?.partInstanceId!=expected[i]?.partInstanceId)return false;
            return true;
        }
    }
}
