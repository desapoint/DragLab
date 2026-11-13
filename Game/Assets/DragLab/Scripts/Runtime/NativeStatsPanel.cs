using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;

namespace DragLab.Runtime
{
    internal sealed class NativeStatsPanel : VisualElement
    {
        internal NativeStatsSnapshot Current { get; }
        internal NativeStatsSnapshot Proposed { get; }
        readonly VisualElement helpBubble;
        readonly Label helpText;
        Rect helpAnchor;
        readonly NativeStatGroup[] groups;
        readonly Dictionary<NativeStatGroup,VisualElement> groupFrames=new Dictionary<NativeStatGroup,VisualElement>();
        readonly Button differencesButton;
        readonly Label noDifferences;
        readonly bool comparison;
        readonly bool drivingPending;
        readonly List<(VisualElement Element, Func<bool> Differs)> filteredGroups =
            new List<(VisualElement, Func<bool>)>();
        internal bool DifferencesOnly { get; private set; }
        internal Action<bool> DifferencesOnlyChanged;
        internal Action<string> GroupOpened;

        internal NativeStatsPanel(InspectionStatSection section, bool hasProposed, UnitPreferences units,
            IDictionary<string,bool> collapsed, Action<InspectionStatRow> info,
            Action<VisualElement,RacingSurface.Kind> decorate, bool differencesOnly = false, bool drivingPending = false)
            : this(hasProposed, drivingPending, differencesOnly, decorate)
        {
            if (section == null) throw new ArgumentNullException(nameof(section));
            foreach (var group in section.Groups)
                AddTypedGroup(this, group, units, collapsed, info, decorate);
            FinishPanel();
        }

        internal NativeStatsPanel(CarInspection current, UnitPreferences units, IEnumerable<NativeStatGroup> groups,
            IDictionary<string,bool> collapsed, Action<NativeStatDefinition> info,
            Action<VisualElement,RacingSurface.Kind> decorate, CarInspection proposed = null, bool differencesOnly = false)
            : this(proposed != null, false, differencesOnly, decorate)
        {
            Current = new NativeStatsSnapshot(current);
            Proposed = proposed == null ? null : new NativeStatsSnapshot(proposed);
            this.groups = groups.ToArray();
            foreach (var group in this.groups) AddLegacyGroup(this, group, units, collapsed, info, decorate);
            FinishPanel();
        }

        NativeStatsPanel(bool comparison, bool drivingPending, bool differencesOnly, Action<VisualElement,RacingSurface.Kind> decorate)
        {
            this.comparison = comparison;
            this.drivingPending = drivingPending;
            DifferencesOnly = comparison && differencesOnly;
            AddToClassList("native-stats");
            if (comparison)
            {
                AddToClassList("native-stats-comparison");
                differencesButton = new Button(() => SetDifferencesOnly(!DifferencesOnly))
                    { name = "statsDifferencesOnly", text = "Differences only", tabIndex = -1, focusable = false };
                differencesButton.AddToClassList("action-button");
                differencesButton.AddToClassList("stat-filter");
                Add(differencesButton);
                decorate(differencesButton, RacingSurface.Kind.SecondaryAction);
                noDifferences = new Label("No differing stats") { name = "statsNoDifferences", enableRichText = false };
                noDifferences.AddToClassList("hidden");
                Add(noDifferences);
            }
            helpBubble = new VisualElement { name = "statHelpBubble", pickingMode = PickingMode.Ignore };
            helpBubble.AddToClassList("stat-help-bubble");
            helpBubble.AddToClassList("hidden");
            helpText = new Label { name = "statHelpText", enableRichText = false, pickingMode = PickingMode.Ignore };
            helpBubble.Add(helpText);
            decorate(helpBubble, RacingSurface.Kind.Panel);
            helpBubble.RegisterCallback<GeometryChangedEvent>(_ => PositionHelp());
            RegisterCallback<GeometryChangedEvent>(_ => HideHelp());
            RegisterCallback<WheelEvent>(_ => HideHelp());
        }

        void FinishPanel()
        {
            Add(helpBubble);
            ApplyDifferenceFilter();
        }

        internal void SetDrivingInspection(CarInspection inspection, UnitPreferences units,
            Action<NativeStatDefinition> info, CarInspection proposed = null)
        {
            HideHelp();
            Current.DrivingInspection = inspection;
            if (Proposed != null && proposed != null) Proposed.DrivingInspection = proposed;
            var body = this.Q("statsBody:Performance");
            if (body != null && body.childCount > 0)
            {
                body.Clear();
                foreach (var definition in LegacyRowsForPerformance())
                    body.Add(LegacyRow(definition, units, info));
            }
            ApplyDifferenceFilter();
        }

        internal void SetDifferencesOnly(bool value)
        {
            DifferencesOnly = comparison && value;
            HideHelp();
            ApplyDifferenceFilter();
            DifferencesOnlyChanged?.Invoke(DifferencesOnly);
        }

        IEnumerable<NativeStatDefinition> LegacyRowsForPerformance()
            => NativeStatCatalog.Performance(Current.Driving, Proposed?.Driving).Definitions;

        IEnumerable<NativeStatDefinition> LegacyRows(NativeStatGroup group)
            => group.Id == "Performance" ? LegacyRowsForPerformance() : group.Definitions;

        bool LegacyGroupDiffers(NativeStatGroup group)
            => LegacyRows(group).Any(d => d.Differs(Current, Proposed)) || group.Children.Any(LegacyGroupDiffers);

        static bool TypedGroupDiffers(InspectionStatGroup group)
            => group.Rows.Any(row => row.Differs) || group.Children.Any(TypedGroupDiffers);

        void ApplyDifferenceFilter()
        {
            if (!comparison) return;
            differencesButton.EnableInClassList("selected", DifferencesOnly);
            differencesButton.tooltip = DifferencesOnly ? "Show all comparison stats" : "Hide unchanged comparison stats";
            foreach (var row in this.Query<VisualElement>(className:"stat-row").ToList())
            {
                bool differs = row.userData is InspectionStatRow captured ? captured.Differs
                    : ((NativeStatDefinition)row.userData).Differs(Current, Proposed);
                row.EnableInClassList("hidden", DifferencesOnly && !differs);
            }
            bool any = false;
            foreach (var group in filteredGroups)
            {
                bool differs = group.Differs();
                group.Element.EnableInClassList("hidden", DifferencesOnly && !differs);
                any |= differs;
            }
            bool pending = drivingPending || Current?.DrivingPending == true || Proposed?.DrivingPending == true;
            noDifferences.text = pending ? "Comparing performance…" : "No differing stats";
            noDifferences.EnableInClassList("hidden", !DifferencesOnly || any);
        }
        void HideHelp()=>helpBubble?.AddToClassList("hidden");
        void PositionHelp()
        {
            if(helpBubble.ClassListContains("hidden"))return;
            var viewport=this.GetFirstAncestorOfType<ScrollView>()?.contentViewport.worldBound??worldBound;
            float width=float.IsNaN(helpBubble.resolvedStyle.width)?360:helpBubble.resolvedStyle.width;
            float height=float.IsNaN(helpBubble.resolvedStyle.height)?0:helpBubble.resolvedStyle.height;
            float left=Mathf.Max(worldBound.xMin,viewport.xMin),right=Mathf.Min(worldBound.xMax,viewport.xMax);
            float top=helpAnchor.yMax+6;
            if(top+height>viewport.yMax)top=helpAnchor.yMin-height-6;
            var point=this.WorldToLocal(new Vector2(Mathf.Clamp(helpAnchor.xMin,left,Mathf.Max(left,right-width)),
                Mathf.Clamp(top,viewport.yMin,Mathf.Max(viewport.yMin,viewport.yMax-height))));
            helpBubble.style.left=point.x;helpBubble.style.top=point.y;
        }
        void HelpHint(VisualElement target,string text)
        {
            target.tooltip=text;
            target.RegisterCallback<PointerEnterEvent>(_=>{
                helpText.text=text;helpAnchor=target.worldBound;
                helpBubble.RemoveFromClassList("hidden");helpBubble.BringToFront();PositionHelp();
            });
            target.RegisterCallback<PointerLeaveEvent>(_=>HideHelp());target.RegisterCallback<DetachFromPanelEvent>(_=>HideHelp());
        }
        void AddLegacyGroup(VisualElement parent, NativeStatGroup group, UnitPreferences units, IDictionary<string,bool> collapsed,
            Action<NativeStatDefinition> info, Action<VisualElement,RacingSurface.Kind> decorate)
        {
            AddGroup(parent, group.Id, group.Title, group.InitiallyCollapsed, collapsed, decorate,
                () => LegacyGroupDiffers(group), body =>
                {
                    foreach (var row in LegacyRows(group)) body.Add(LegacyRow(row, units, info));
                    foreach (var child in group.Children) AddLegacyGroup(body, child, units, collapsed, info, decorate);
                });
        }

        void AddTypedGroup(VisualElement parent, InspectionStatGroup group, UnitPreferences units, IDictionary<string,bool> collapsed,
            Action<InspectionStatRow> info, Action<VisualElement,RacingSurface.Kind> decorate)
        {
            AddGroup(parent, group.Id, group.Title, group.InitiallyCollapsed, collapsed, decorate,
                () => TypedGroupDiffers(group), body =>
                {
                    foreach (var row in group.Rows) body.Add(TypedRow(row, units, info));
                    foreach (var child in group.Children) AddTypedGroup(body, child, units, collapsed, info, decorate);
                });
        }

        void AddGroup(VisualElement parent, string id, string title, bool initiallyCollapsed,
            IDictionary<string,bool> collapsed, Action<VisualElement,RacingSurface.Kind> decorate,
            Func<bool> differs, Action<VisualElement> buildRows)
        {
            var container = new VisualElement { name = "statsGroupFrame:" + id };
            container.AddToClassList("stat-group");
            parent.Add(container);
            filteredGroups.Add((container, differs));
            decorate(container, RacingSurface.Kind.Panel);
            var body = new VisualElement { name = "statsBody:" + id };
            body.AddToClassList("stat-grid");
            bool closed = collapsed != null && collapsed.TryGetValue(id, out var saved) ? saved : initiallyCollapsed;
            bool built = false;
            var toggle = new Button { name = "statsGroup:" + id, text = title, tabIndex = -1, focusable = false };
            toggle.AddToClassList("action-button");
            toggle.AddToClassList("stat-group-toggle");
            var arrow = new FilledMenuIcon("Expand");
            arrow.AddToClassList("stat-chevron");
            toggle.Add(arrow);
            container.Add(toggle);
            decorate(toggle, RacingSurface.Kind.Button);
            void UpdateGroup()
            {
                if (!closed && !built)
                {
                    built = true;
                    buildRows(body);
                }
                body.EnableInClassList("hidden", closed);
                arrow.EnableInClassList("collapsed", closed);
                toggle.tooltip = closed ? "Expand " + title : "Collapse " + title;
            }
            toggle.clicked += () =>
            {
                closed = !closed;
                if (collapsed != null) collapsed[id] = closed;
                UpdateGroup();
                ApplyDifferenceFilter();
                if (!closed) GroupOpened?.Invoke(id);
            };
            UpdateGroup();
            container.Add(body);
        }

        VisualElement LegacyRow(NativeStatDefinition definition, UnitPreferences units, Action<NativeStatDefinition> info)
        {
            double? previous = definition.Number?.Invoke(Current);
            return StatRow(definition, definition.Id, definition.Label, definition.Value(Current, units),
                comparison ? definition.Value(Proposed, units) : null, definition.Text != null,
                previous, comparison ? definition.Number?.Invoke(Proposed) : previous,
                definition.Minimum, definition.Maximum, definition.BenefitDirection, definition.Unit,
                definition.InfoExplanation(Current, Proposed), units, () => info(definition));
        }

        VisualElement TypedRow(InspectionStatRow row, UnitPreferences units, Action<InspectionStatRow> info)
        {
            string Value(double? number, string text)
                => row.IsNumeric ? number.HasValue ? row.FormatValue(number.Value, units) : "—" : text;
            return StatRow(row, row.Id, row.Label, Value(row.CurrentNumber, row.CurrentText),
                comparison ? Value(row.ProposedNumber, row.ProposedText) : null, !row.IsNumeric,
                row.CurrentNumber, comparison ? row.ProposedNumber : row.CurrentNumber,
                row.Minimum, row.Maximum, row.BenefitDirection, row.Unit, row.Information, units, () => info?.Invoke(row));
        }

        VisualElement StatRow(object data, string id, string labelText, string current, string proposed, bool isText,
            double? previous, double? next, double lowerBound, double upperBound, int direction, string unit,
            string explanation, UnitPreferences units, Action info)
        {
            var row=new VisualElement {name="stat:"+id,userData=data};row.AddToClassList("stat-row");
            var line=new VisualElement();line.AddToClassList("stat-line");row.Add(line);
            var caption=new VisualElement();caption.AddToClassList("stat-caption");line.Add(caption);
            var label=new Label(labelText) {enableRichText=false};caption.Add(label);
            var help=new Button(()=>{HideHelp();info();}) {name="statInfo:"+id,text="i",tooltip=labelText,tabIndex=-1,focusable=false};help.AddToClassList("info-button");caption.Add(help);
            if(comparison)HelpHint(help,explanation);
            string value=comparison?current+" → "+proposed:current;
            var number=new Label(value) {name="statValue:"+id,enableRichText=false,tooltip=value};number.AddToClassList("stat-value");line.Add(number);
            if(isText)row.AddToClassList("stat-text-row");
            if(!previous.HasValue||!next.HasValue)return row;
            double minimum=Math.Min(lowerBound,Math.Min(previous.Value,next.Value)),maximum=Math.Max(upperBound,Math.Max(previous.Value,next.Value));
            double range=Math.Max(.001,maximum-minimum),a=(previous.Value-minimum)/range,b=(next.Value-minimum)/range,delta=next.Value-previous.Value;
            var bar=new VisualElement();bar.AddToClassList("stat-bar");row.Add(bar);
            var fill=new VisualElement();fill.AddToClassList("stat-bar-fill");fill.style.width=Length.Percent((float)a*100);bar.Add(fill);
            string effect=Math.Abs(delta)<.00001?"Unchanged":direction==0?"Tradeoff":delta*direction>0?"Better":"Worse";
            if(comparison) {
                var change=new VisualElement();change.AddToClassList("stat-bar-change");change.AddToClassList("stat-"+effect.ToLowerInvariant());
                change.style.left=Length.Percent((float)Math.Min(a,b)*100);change.style.width=Length.Percent((float)Math.Abs(b-a)*100);bar.Add(change);
                if(effect=="Tradeoff")HelpHint(change,explanation);
            }
            var bounds=new VisualElement();bounds.AddToClassList("stat-range");row.Add(bounds);
            bounds.Add(new Label(NativeStatFormatting.Convert(unit,minimum,units).ToString("0.##")+" "+NativeStatFormatting.UnitLabel(unit,units)));
            if(comparison) {
                var difference=new Label(NativeStatFormatting.Convert(unit,delta,units).ToString("+0.##;-0.##;0")+" "+NativeStatFormatting.UnitLabel(unit,units)+" · "+effect) {name="statDelta:"+id};difference.AddToClassList("stat-delta");difference.AddToClassList("stat-"+effect.ToLowerInvariant());bounds.Add(difference);
                if(effect=="Tradeoff")HelpHint(difference,explanation);
            }
            bounds.Add(new Label(NativeStatFormatting.Convert(unit,maximum,units).ToString("0.##")+" "+NativeStatFormatting.UnitLabel(unit,units)));
            return row;
        }
    }
}
