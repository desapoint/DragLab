using System;
using System.Collections.Generic;
using System.Globalization;
using DragLab.Domain;

namespace DragLab.Domain.Mechanics
{
    // One detached Current and one detached No wear result for the native cart.
    // Planned rows, availability and physical presentation are evaluated afresh.
    internal sealed class CartInspectionMemo
    {
        readonly Entry[] entries = new Entry[2];
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal int Hits { get; private set; }
#endif

        sealed class Entry
        {
            internal WeakReference<MechanicalCatalog> Catalog;
            internal int Revision;
            internal NumberFormatInfo Format;
            internal ConcreteInstalledBuildInput Input;
            internal DefinitionReads Reads;
            internal CarInspection Inspection;
            internal PartCategory[] EngineSlots;
            internal CultureInfo Culture, UICulture;
        }

        // Include lookups performed inside resolution, such as reference OEM
        // mass and individually fitted tire/wheel definitions.
        internal sealed class DefinitionReads
        {
            readonly Dictionary<string, PartDefinition> definitions = new Dictionary<string, PartDefinition>(StringComparer.Ordinal);

            internal void Record(string id, PartDefinition definition)
            {
                if (id != null && !definitions.ContainsKey(id))
                    definitions.Add(id, definition?.Copy());
            }

            internal bool RecordExact(string id, PartDefinition definition, DefinitionReads inspectionReads)
            {
                if (id == null) return definition == null;
                if (!definitions.TryGetValue(id, out var captured))
                {
                    captured = definition?.Copy();
                    definitions.Add(id, captured);
                }
                else if (captured == null ? definition != null : !MarketCatalogLayout.SameAuthoredDefinition(captured, definition))
                    return false;

                // Keep each inspection's key membership, sharing only the private detached value.
                inspectionReads?.definitions.TryAdd(id, captured);
                return true;
            }

            internal bool Matches(ICartCatalogRead reader)
            {
                foreach (var pair in definitions)
                {
                    var current = reader.FindDefinition(pair.Key);
                    if (pair.Value == null ? current != null :
                        !MarketCatalogLayout.SameAuthoredDefinition(current, pair.Value))
                        return false;
                }
                return true;
            }

            internal bool ContainsExact(string id, PartDefinition current)
                => id == null ? current == null : definitions.TryGetValue(id, out var captured) && (captured == null ? current == null :
                    MarketCatalogLayout.SameAuthoredDefinition(captured, current));

            internal bool SameCaptured(DefinitionReads other)
            {
                if (other == null || definitions.Count != other.definitions.Count) return false;
                foreach (var pair in definitions)
                {
                    if (!other.definitions.TryGetValue(pair.Key, out var captured)) return false;
                    if (pair.Value == null ? captured != null :
                        !MarketCatalogLayout.SameAuthoredDefinition(pair.Value, captured)) return false;
                }
                return true;
            }
        }

        internal CarInspection Find(MechanicalCatalog catalog, ICartCatalogRead reader,
            ConcreteInstalledBuildInput input, bool healthy, NumberFormatInfo format)
        {
            var entry = entries[healthy ? 1 : 0];
            if (entry == null || !entry.Catalog.TryGetTarget(out var source) || !ReferenceEquals(source, catalog) ||
                entry.Revision != catalog.AuthoringRevision || !ReferenceEquals(entry.Format, format) ||
                !entry.Input.SameInspectionInputs(input) || !SameSlots(entry.EngineSlots, MechanicalCatalog.EngineSlots) ||
                !ReferenceEquals(entry.Culture, CultureInfo.CurrentCulture) ||
                !ReferenceEquals(entry.UICulture, CultureInfo.CurrentUICulture) ||
                !CultureInfo.CurrentCulture.IsReadOnly || !CultureInfo.CurrentUICulture.IsReadOnly ||
                !entry.Reads.Matches(reader))
                return null;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Hits++;
#endif
            return entry.Inspection;
        }

        internal void Store(MechanicalCatalog catalog, int revision, ConcreteInstalledBuildInput input, bool healthy,
            NumberFormatInfo format, DefinitionReads reads, CarInspection result,
            CultureInfo culture = null, CultureInfo uiCulture = null)
        {
            entries[healthy ? 1 : 0] = new Entry
            {
                Catalog = new WeakReference<MechanicalCatalog>(catalog),
                Revision = revision,
                Format = format,
                Input = input,
                Reads = reads,
                Inspection = result,
                EngineSlots = (PartCategory[])MechanicalCatalog.EngineSlots.Clone(),
                Culture = culture ?? CultureInfo.CurrentCulture,
                UICulture = uiCulture ?? CultureInfo.CurrentUICulture
            };
        }

        static bool SameSlots(PartCategory[] captured, PartCategory[] current)
        {
            if (captured == null || current == null || captured.Length != current.Length) return false;
            for (int i = 0; i < captured.Length; i++) if (captured[i] != current[i]) return false;
            return true;
        }
    }
}
