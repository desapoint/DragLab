using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Domain
{
    [Flags]
    internal enum InspectionStatViews
    {
        None = 0,
        Full = 1,
        TuningSummary = 2,
        PartSummary = 4,
        PartSpecific = 8,
        PartEffects = 16,
        Performance = 32,
        All = Full | TuningSummary | PartSummary | PartSpecific | PartEffects | Performance
    }

    internal sealed class InspectionStatRequest
    {
        readonly PartCategory[] categories;
        internal InspectionStatViews Views { get; }
        internal PartCategory[] Categories => categories == null ? null : (PartCategory[])categories.Clone();
        internal bool IsEmpty => Views == InspectionStatViews.None;
        internal InspectionStatRequest(InspectionStatViews views, PartCategory[] categories = null)
        {
            Views = views;
            this.categories = categories == null ? null : (PartCategory[])categories.Clone();
        }
    }

    // Borrowed only for the duration of Capture. No instance escapes through the result.
    internal readonly struct InspectionStatDrivingInput
    {
        internal CarInspection Inspection { get; }
        internal bool Pending { get; }
        internal string Error { get; }
        internal InspectionStatDrivingInput(CarInspection inspection, bool pending = false, string error = null)
        {
            Inspection = inspection;
            Pending = pending;
            Error = error;
        }
    }

    internal sealed class InspectionStatPresentation
    {
        readonly InspectionStatSection[] sections;
        internal string TargetCarId { get; }
        internal bool HasProposed { get; }
        internal InspectionStatSection[] Sections => (InspectionStatSection[])sections.Clone();
        InspectionStatPresentation(string targetCarId, bool hasProposed, IEnumerable<InspectionStatSection> sections)
        {
            TargetCarId = targetCarId;
            HasProposed = hasProposed;
            this.sections = sections.ToArray();
        }

        internal static InspectionStatPresentation Capture(string targetCarId, CarInspection current, CarInspection proposed,
            InspectionStatRequest request, InspectionStatDrivingInput currentDriving = default, InspectionStatDrivingInput proposedDriving = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (current == null) throw new ArgumentNullException(nameof(current));
            if ((request.Views & ~InspectionStatViews.All) != 0)
                throw new ArgumentException("Stats request contains unsupported views.", nameof(request));
            if (request.IsEmpty)
                return new InspectionStatPresentation(targetCarId, proposed != null, Array.Empty<InspectionStatSection>());
            var selected = new List<InspectionStatSection>();
            var categories = request.Categories ?? Array.Empty<PartCategory>();
            var views = request.Views;
            var currentSnapshot = new NativeStatsSnapshot(current)
            {
                DrivingInspection = currentDriving.Inspection, DrivingPending = currentDriving.Pending, DrivingError = currentDriving.Error
            };
            var proposedSnapshot = proposed == null ? null : new NativeStatsSnapshot(proposed)
            {
                DrivingInspection = proposedDriving.Inspection, DrivingPending = proposedDriving.Pending, DrivingError = proposedDriving.Error
            };
            bool full = (views & InspectionStatViews.Full) != 0;
            bool effects = (views & InspectionStatViews.PartEffects) != 0;
            bool partSpecific = (views & InspectionStatViews.PartSpecific) != 0;
            bool selectComponents = !full && (effects || partSpecific) &&
                NativeStatCatalog.CanSelectComponents(currentSnapshot) &&
                NativeStatCatalog.CanSelectComponents(proposedSnapshot);

            IReadOnlyList<NativeStatGroup> groups = null;
            if (full || effects)
            {
                Func<NativeStatGroup> selectedComponents = partSpecific
                    ? () => NativeStatCatalog.Components(currentSnapshot, proposedSnapshot, categories)
                    : null;
                groups = selectComponents
                    ? NativeStatCatalog.Groups(current, proposed, selectedComponents)
                    : NativeStatCatalog.Groups(current, proposed);
            }
            NativeStatGroup performance = null;
            bool drivingChanged = currentSnapshot.DrivingInspection != null || proposedSnapshot?.DrivingInspection != null;
            if (drivingChanged && (views & (InspectionStatViews.Full | InspectionStatViews.Performance)) != 0)
                performance = NativeStatCatalog.Performance(currentSnapshot.Driving, proposedSnapshot?.Driving);
            if (full)
                selected.Add(Section(InspectionStatViews.Full,
                    performance == null ? groups : groups.Select(group => group.Id == "Performance" ? performance : group),
                    currentSnapshot, proposedSnapshot));
            if ((views & InspectionStatViews.TuningSummary) != 0)
                selected.Add(Section(InspectionStatViews.TuningSummary, new[] { NativeStatCatalog.TuningSummary() }, currentSnapshot, proposedSnapshot));
            if ((views & InspectionStatViews.PartSummary) != 0)
                selected.Add(Section(InspectionStatViews.PartSummary, new[] { NativeStatCatalog.PartSummary(current, proposed, categories) }, currentSnapshot, proposedSnapshot));
            if (partSpecific)
            {
                var components = groups?.Single(group => group.Id == "Components");
                if (components == null && selectComponents)
                    components = NativeStatCatalog.Components(currentSnapshot, proposedSnapshot, categories);
                var specific = components == null ? NativeStatCatalog.PartSpecific(current, proposed, categories)
                    : NativeStatCatalog.PartSpecificFromComponents(components, categories);
                selected.Add(Section(InspectionStatViews.PartSpecific, specific, currentSnapshot, proposedSnapshot));
            }
            if (effects)
                selected.Add(Section(InspectionStatViews.PartEffects, NativeStatCatalog.PartEffectsFromGroups(current, groups, categories), currentSnapshot, proposedSnapshot));
            if ((views & InspectionStatViews.Performance) != 0)
            {
                performance ??= groups?.Single(group => group.Id == "Performance") ?? NativeStatCatalog.Performance(current, proposed);
                selected.Add(Section(InspectionStatViews.Performance, new[] { performance }, currentSnapshot, proposedSnapshot));
            }
            return new InspectionStatPresentation(targetCarId, proposed != null, selected);
        }

        static InspectionStatSection Section(InspectionStatViews view, IEnumerable<NativeStatGroup> groups,
            NativeStatsSnapshot current, NativeStatsSnapshot proposed)
        {
            return new InspectionStatSection(view, groups.Select(group => CopyGroup(group, current, proposed)).ToArray());
        }

        static InspectionStatGroup CopyGroup(NativeStatGroup group, NativeStatsSnapshot current, NativeStatsSnapshot proposed)
        {
            var rows = group.Definitions.Select(definition => CaptureRow(definition, current, proposed)).ToArray();
            var children = group.Children.Select(child => CopyGroup(child, current, proposed)).ToArray();
            return new InspectionStatGroup(group.Id, group.Title, group.InitiallyCollapsed, rows, children);
        }

        static InspectionStatRow CaptureRow(NativeStatDefinition definition, NativeStatsSnapshot current, NativeStatsSnapshot proposed)
        {
            bool numeric = definition.Number != null;
            double? currentNumber = numeric ? definition.Number(current) : null;
            double? proposedNumber = numeric && proposed != null ? definition.Number(proposed) : null;
            string currentText = !numeric ? definition.Text(current) : null;
            string proposedText = !numeric && proposed != null && definition.Text != null ? definition.Text(proposed) : null;
            string information = numeric
                ? NativeStatHelp.Explain(definition, current, proposed, currentNumber, proposedNumber)
                : definition.InfoExplanation(current, proposed);
            return new InspectionStatRow(definition.Id, definition.Label, numeric, currentNumber, proposedNumber,
                currentText, proposedText, definition.Minimum, definition.Maximum, definition.BenefitDirection,
                definition.Unit, definition.Format, information,
                definition.Differs(current, proposed, currentNumber, proposedNumber));
        }
    }

    internal sealed class InspectionStatSection
    {
        readonly InspectionStatGroup[] groups;
        internal InspectionStatViews View { get; }
        internal InspectionStatGroup[] Groups => (InspectionStatGroup[])groups.Clone();
        internal InspectionStatSection(InspectionStatViews view, InspectionStatGroup[] groups)
        {
            View = view;
            this.groups = (InspectionStatGroup[])groups.Clone();
        }
    }

    internal sealed class InspectionStatGroup
    {
        readonly InspectionStatRow[] rows;
        readonly InspectionStatGroup[] children;
        internal string Id { get; }
        internal string Title { get; }
        internal bool InitiallyCollapsed { get; }
        internal InspectionStatRow[] Rows => (InspectionStatRow[])rows.Clone();
        internal InspectionStatGroup[] Children => (InspectionStatGroup[])children.Clone();
        internal InspectionStatGroup(string id, string title, bool initiallyCollapsed, InspectionStatRow[] rows, InspectionStatGroup[] children)
        {
            Id = id;
            Title = title;
            InitiallyCollapsed = initiallyCollapsed;
            this.rows = (InspectionStatRow[])rows.Clone();
            this.children = (InspectionStatGroup[])children.Clone();
        }
    }

    internal sealed class InspectionStatRow
    {
        internal string Id { get; }
        internal string Label { get; }
        internal bool IsNumeric { get; }
        internal double? CurrentNumber { get; }
        internal double? ProposedNumber { get; }
        internal string CurrentText { get; }
        internal string ProposedText { get; }
        internal double Minimum { get; }
        internal double Maximum { get; }
        internal int BenefitDirection { get; }
        internal string Unit { get; }
        internal string Format { get; }
        internal string Information { get; }
        internal bool Differs { get; }
        internal InspectionStatRow(string id, string label, bool isNumeric, double? currentNumber, double? proposedNumber,
            string currentText, string proposedText, double minimum, double maximum, int benefitDirection,
            string unit, string format, string information, bool differs)
        {
            Id = id;
            Label = label;
            IsNumeric = isNumeric;
            CurrentNumber = currentNumber;
            ProposedNumber = proposedNumber;
            CurrentText = currentText;
            ProposedText = proposedText;
            Minimum = minimum;
            Maximum = maximum;
            BenefitDirection = benefitDirection;
            Unit = unit;
            Format = format;
            Information = information;
            Differs = differs;
        }
        internal string FormatValue(double value, UnitPreferences units) => NativeStatFormatting.FormatValue(value, Unit, Format, units);
    }
}
