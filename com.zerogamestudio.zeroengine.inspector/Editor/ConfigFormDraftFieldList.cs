using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace ZeroEngine.Inspector
{
    internal sealed class ConfigFormDraftFieldList : VisualElement
    {
        private sealed class Row
        {
            internal string Path;
            internal string[] Search;
            internal VisualElement Container;
            internal Label Baseline;
        }

        private sealed class Section
        {
            internal VisualElement Container;
            internal readonly List<Row> Rows = new();
            internal bool? PreviousExpansion;
        }

        private readonly List<Section> sections = new();
        private readonly Dictionary<string, ConfigFormValueDraft.Change> changesByPath = new(StringComparer.Ordinal);
        private string[] terms = Array.Empty<string>();
        private Label empty;

        // Index the generated root fields before Unity binds nested drawers. Updating a draft
        // then changes only the markers and visibility, leaving the focused input bound.
        internal void SetQuery(string query) => terms = ConfigFormFieldQuery.Terms(query);

        internal void IndexRows(IReadOnlyList<ConfigFormGroup> layout, ConfigFormResolution resolution)
        {
            sections.Clear();
            var slots = new Dictionary<string, (string label, string group)>(StringComparer.Ordinal);
            foreach (var group in layout)
                if (group?.fields != null)
                    foreach (var slot in group.fields)
                        if (!string.IsNullOrEmpty(slot?.path)) slots[slot.path] = (slot.label, group.label);
            foreach (var group in Children().ToList())
            {
                var section = new Section { Container = group };
                foreach (var control in group.Query<VisualElement>(className: "cfg-property").ToList())
                {
                    var row = control.parent;
                    while (row != group && !row.ClassListContains("cfg-common-cell") && !row.ClassListContains("cfg-field-cell"))
                        row = row.parent;
                    if (row == group)
                    {
                        var parent = control.parent;
                        int index = parent.IndexOf(control);
                        row = new VisualElement();
                        parent.Insert(index, row);
                        row.Add(control);
                    }
                    row.AddToClassList("cfg-track-row");
                    var baseline = new Label { name = "draft-original-value", pickingMode = PickingMode.Ignore };
                    baseline.AddToClassList("cfg-original-value");
                    baseline.style.display = DisplayStyle.None;
                    row.Add(baseline);
                    string path = control is PropertyField native ? native.bindingPath : control.userData as string;
                    if (string.IsNullOrEmpty(path)) continue;
                    slots.TryGetValue(path, out var slot);
                    resolution.Fields.TryGetValue(path, out var field);
                    section.Rows.Add(new Row { Path = path, Container = row, Baseline = baseline,
                        Search = new[] { path, field.Label, slot.label, slot.group ?? "未分组", control.tooltip,
                            group.ClassListContains("cfg-common-fields") ? "常用参数" : null } });
                }
                if (section.Rows.Count > 0) sections.Add(section);
            }
            empty = new Label();
            empty.AddToClassList("cfg-no-draft-matches");
            empty.style.display = DisplayStyle.None;
            Add(empty);
        }

        internal void RevealMovedField(string path, ScrollView viewport)
        {
            foreach (var section in sections)
            {
                var row = section.Rows.Find(entry => entry.Path == path)?.Container;
                if (row == null) continue;
                if (row.style.display.value == DisplayStyle.None || section.Container.style.display.value == DisplayStyle.None) return;
                if (section.Container is Foldout group) group.SetValueWithoutNotify(true);

                void Show()
                {
                    if (row.panel == null || !viewport.Contains(row) || row.resolvedStyle.display == DisplayStyle.None) return;
                    var bounds = viewport.contentViewport.worldBound;
                    if (row.worldBound.yMin < bounds.yMin || row.worldBound.yMax > bounds.yMax) viewport.ScrollTo(row);
                    row.AddToClassList("cfg-row-moved");
                    row.schedule.Execute(() => row.RemoveFromClassList("cfg-row-moved")).StartingIn(1500);
                }

                if (row.layout.height > 0) row.schedule.Execute(Show);
                else
                {
                    // Unity 2022 has no RegisterCallbackOnce. Unregister before scheduling, including
                    // when the row has already been removed from this viewport.
                    void AfterLayout(GeometryChangedEvent evt)
                    {
                        row.UnregisterCallback<GeometryChangedEvent>(AfterLayout);
                        if (row.panel != null && viewport.Contains(row)) row.schedule.Execute(Show);
                    }
                    row.RegisterCallback<GeometryChangedEvent>(AfterLayout);
                }
                return;
            }
        }

        internal void ShowChanges(IReadOnlyList<ConfigFormValueDraft.Change> changes, bool changedOnly)
        {
            changesByPath.Clear();
            if (changes != null)
                foreach (var change in changes) changesByPath[change.Path] = change;
            int visible = 0;
            bool expand = terms.Length > 0 || changedOnly;
            foreach (var section in sections)
            {
                int sectionCount = 0;
                foreach (var row in section.Rows)
                {
                    bool changed = changesByPath.TryGetValue(row.Path, out var change);
                    bool show = (changed || !changedOnly) && ConfigFormFieldQuery.Matches(terms, row.Search);
                    row.Container.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                    row.Container.EnableInClassList("cfg-row-edited", changed);
                    row.Baseline.style.display = changed ? DisplayStyle.Flex : DisplayStyle.None;
                    if (changed)
                    {
                        row.Baseline.text = change.Structured && change.Before == change.After
                            ? "内容已变更" : $"原值  {change.Before}";
                        row.Baseline.tooltip = row.Baseline.text;
                    }
                    if (show) sectionCount++;
                }
                section.Container.style.display = sectionCount == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                if (section.Container is Foldout foldout)
                {
                    if (expand && sectionCount > 0 && !section.PreviousExpansion.HasValue)
                    {
                        section.PreviousExpansion = foldout.value;
                        foldout.SetValueWithoutNotify(true);
                    }
                    else if (!expand && section.PreviousExpansion.HasValue)
                    {
                        foldout.SetValueWithoutNotify(section.PreviousExpansion.Value);
                        section.PreviousExpansion = null;
                    }
                }
                visible += sectionCount;
            }
            empty.text = !changedOnly ? "没有匹配字段。" : changesByPath.Count == 0 ? "当前没有待审改动。" : "当前搜索范围内没有已改字段。";
            empty.style.display = expand && visible == 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
