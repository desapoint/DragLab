#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>
    /// Frozen Editor-only copy of the garage-business metadata validation and
    /// reservation matching reached by the pre-query quote validator.
    /// </summary>
    internal static class LegacyCartQueryBusinessReference
    {
        static string Snapshot(PlayerProfile p,OwnedCar c)
        {
            string text=JsonUtility.ToJson(c.fuel)+JsonUtility.ToJson(c.fluids)+JsonUtility.ToJson(c.tune)+c.paintHex;
            foreach(var s in c.installed.slots.OrderBy(s=>s.partInstanceId,StringComparer.Ordinal)){text+=s.slot+JsonUtility.ToJson(p.parts.Find(i=>i.instanceId==s.partInstanceId));}
            using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }
        static ReservedBuildSnapshot Contents(PlayerProfile p,OwnedCar c){return new ReservedBuildSnapshot{fuel=c.fuel,fluids=c.fluids,tune=c.tune,paint=c.paintHex,parts=c.installed.slots.OrderBy(s=>s.partInstanceId,StringComparer.Ordinal).Select(s=>p.parts.Find(i=>i.instanceId==s.partInstanceId)).ToArray()};}
        internal static bool Matches(PlayerProfile p,OwnedCar c,AssignedGarageJob j){return Snapshot(p,c)==j.snapshot||!string.IsNullOrEmpty(j.snapshotJson)&&SnapshotEquality.Serialized(j.snapshotJson,Contents(p,c));}
        internal static string Validate(PlayerProfile p)
        {
            var s=p.business;if(s==null||s.version!=1||s.ratePerHour<1||s.ratePerHour>100000||s.capHours<1||s.capHours>168||s.jobs==null||s.jobs.Count>8||s.accruedThroughUtcTicks<1||s.accruedThroughUtcTicks>DateTime.MaxValue.Ticks||!MechanicsSchema.Finite(s.bank)||s.bank<0||s.bank>100000000)return "Invalid business state.";
            var ids=new HashSet<string>();var cars=new HashSet<string>();foreach(var j in s.jobs){var c=p.cars.Find(v=>v.instanceId==j?.carId);if(j==null||string.IsNullOrEmpty(j.id)||!ids.Add(j.id)||!cars.Add(j.carId)||c==null||c.garageJobId!=j.id||c.engineAssemblyId!=j.engineId||j.partIds==null||!j.partIds.OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(c.installed.slots.Select(b=>b.partInstanceId).OrderBy(v=>v,StringComparer.Ordinal))||j.reward<1||j.startedUtcTicks<1||j.readyUtcTicks<=j.startedUtcTicks||j.readyUtcTicks>DateTime.MaxValue.Ticks||!Matches(p,c,j)||p.economyReceipts.Any(r=>r.id==j.id))return "Invalid/dangling garage reservation.";}
            if(p.cars.Any(c=>!string.IsNullOrEmpty(c.garageJobId)&&!s.jobs.Any(j=>j.id==c.garageJobId&&j.carId==c.instanceId)))return "Missing job reservation.";return null;
        }
    }
}
#endif
