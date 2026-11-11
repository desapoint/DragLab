#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Runtime
{
    // Frozen EngineWorkshop preview orchestration from cb55eba. The editor reference retains the legacy copy boundary.
    internal static class LegacyEngineWorkshopPreviewReference
    {
        static PlayerProfile Copy(PlayerProfile p){var copy=JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(p));copy.storageCommit=p.storageCommit;MechanicsOwnership.Ensure(copy,p.catalog);return copy;}
        static void Swap(PlayerProfile p,string engineId,string carId)
        {
            var engine=LegacyC1WholePartMoveReference.Stored(p,engineId);var car=LegacyC1WholePartMoveReference.MutableCar(p,carId);
            if(!LegacyC1WholeEngineMoveReference.Fits(engine,car))throw new InvalidOperationException("Engine mounts are incompatible with this chassis.");
            if(!string.IsNullOrEmpty(car.engineAssemblyId))LegacyC1WholeEngineMoveReference.Detach(p,carId);
            LegacyC1WholeEngineMoveReference.Attach(p,engineId,carId);
        }
        internal static PlayerProfile Preview(PlayerProfile p,string engineId,string carId,IEnumerable<PartCartLine> lines=null,long nowUtcTicks=0)
        {
            var pending=(lines??Enumerable.Empty<PartCartLine>()).ToArray();if(pending.Length>0)LegacyCartPreviewOracle.Total(p,p.SelectedCar.instanceId,pending,now:nowUtcTicks);var copy=pending.Length==0?Copy(p):LegacyCartPreviewOracle.PreviewProfile(p,p.SelectedCar,pending);
            var engine=copy.engines.Find(e=>e.instanceId==engineId)??throw new InvalidOperationException("Engine no longer exists.");
            if(engine.parentVehicleId!=carId)Swap(copy,engineId,carId);copy.storageCommit=p.storageCommit;MechanicsOwnership.Ensure(copy,p.catalog);return copy;
        }
    }
}
#endif
