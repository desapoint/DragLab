using System;
using System.Collections.Generic;
using DragLab.Data;
using DragLab.Domain;
using UnityEngine;

namespace DragLab.Presentation
{
    public static class VehicleArt
    {
        static readonly Dictionary<string, string> families = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly Dictionary<string, string> resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        public static string Resolve(VehicleSpec spec)
            => Resolve(spec.id,spec.modelFamily,spec.artId);

        internal static string Resolve(string modelId,string family,string fallbackArtId)
        {
            if (string.IsNullOrEmpty(family)) {
                if (families.Count == 0) foreach (var asset in Resources.LoadAll<VehicleDefinition>("Data/Vehicles")) families[asset.spec.id] = asset.spec.modelFamily;
                families.TryGetValue(modelId, out family);
            }
            if (string.IsNullOrEmpty(family)) return fallbackArtId;
            if (!resolved.TryGetValue(family, out string id)) {
                string candidate = "roster/" + family.ToLowerInvariant();
                resolved[family] = id = Resources.Load<TextAsset>("Sprites/Vehicles/" + candidate + "/car-sprite") == null ? null : candidate;
            }
            return id ?? fallbackArtId;
        }
    }
}
