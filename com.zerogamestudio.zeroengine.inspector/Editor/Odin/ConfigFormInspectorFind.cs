using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    // Stock Odin still owns each draw and its Undo transaction while the visible root groups are filtered.
    [DrawerPriority(DrawerPriorityLevel.SuperPriority)]
    internal sealed class ConfigFormFocusRootDrawer : OdinDrawer
    {
        public override bool CanDrawProperty(InspectorProperty property) =>
            ReferenceEquals(property.Parent, property.Tree.RootProperty) && OdinConfigFormBridge.IsAuthoredTree(property.Tree);

        protected override void DrawPropertyLayout(GUIContent label)
        {
            var view = ConfigFormInspectorFind.For(Property.Tree);
            if (view == null || !view.Active || view.Drawing || view.ShouldDrawRoot(Property))
                CallNextDrawer(label);
        }
    }

    internal sealed class ConfigFormInspectorFind : IDisposable
    {
        private readonly struct Section
        {
            internal readonly InspectorProperty Root;
            internal readonly string Caption;

            internal Section(InspectorProperty root, string caption)
            {
                Root = root;
                Caption = caption;
            }
        }

        private static readonly ConditionalWeakTable<PropertyTree, ConfigFormInspectorFind> Views = new();
        private readonly PropertyTree tree;
        private readonly List<Section> authored = new();
        private readonly List<string> sections = new();
        private readonly HashSet<InspectorProperty> matches = new();
        private readonly List<InspectorProperty> extra = new();
        private readonly List<InspectorProperty> shownGroups = new();
        private string query = "", section = "", appliedQuery = "", appliedSection = "";
        private string[] terms = Array.Empty<string>();
        private bool hasPlan;
        private InspectorProperty plannedBranch;
        private string plannedCaption;

        internal ConfigFormInspectorFind(PropertyTree tree)
        {
            this.tree = tree;
            foreach (var root in tree.RootProperty.Children)
            {
                string caption = root.GetAttribute<ConfigFormSectionAttribute>()?.Caption;
                if (root.GetAttribute<ConfigFormCommonGroupAttribute>() != null) caption = "常用参数";
                if (string.IsNullOrEmpty(caption)) continue;
                authored.Add(new Section(root, caption));
                sections.Add(caption);
            }
            Views.Add(tree, this);
        }

        internal static ConfigFormInspectorFind For(PropertyTree tree) =>
            tree != null && Views.TryGetValue(tree, out var view) ? view : null;
        public void Dispose() => Views.Remove(tree);
        internal bool Drawing { get; private set; }
        internal bool Active => terms.Length > 0 || appliedSection.Length > 0;
        internal int MatchCount => matches.Count + extra.Count;
        internal bool Matches(InspectorProperty field) => matches.Contains(field);

        internal bool ShouldDrawRoot(InspectorProperty root)
        {
            bool first = HostsBody(root);
            if (!hasPlan || plannedBranch != null || (first && Event.current.type == EventType.Layout)) Plan(null, null);
            if (first && MatchCount == 0) EditorGUILayout.HelpBox("没有匹配字段", MessageType.Info);
            return shownGroups.Contains(root);
        }

        private bool HostsBody(InspectorProperty root)
        {
            foreach (var group in authored)
                if (group.Root.State.Visible) return ReferenceEquals(root, group.Root);
            return false;
        }

        internal void SetFilter(string text, string group = "")
        {
            query = text ?? "";
            section = group ?? "";
            if (Event.current == null || Event.current.type == EventType.Layout) Apply();
        }

        private void Apply()
        {
            if (appliedQuery == query && appliedSection == section) return;
            appliedQuery = query;
            appliedSection = section;
            terms = ConfigFormFieldQuery.Terms(query);
            hasPlan = false;
        }

        internal bool Draw(OdinEditor editor, Action drawLayoutActions)
        {
            if (Event.current.type == EventType.Layout) Apply();
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (authored.Count > 0)
                {
                    DrawSearchField();
                    var groupLabel = new GUIContent(section.Length == 0 ? "分组" : section, "筛选字段分组");
                    float width = Mathf.Clamp(EditorStyles.toolbarDropDown.CalcSize(groupLabel).x + 4f, 48f, 100f);
                    if (GUILayout.Button(groupLabel, EditorStyles.toolbarDropDown, GUILayout.Width(width))) ShowGroups(editor);
                    using (new EditorGUI.DisabledScope(!Active))
                        if (GUILayout.Button(new GUIContent("×", "清除查询和分组"), EditorStyles.toolbarButton, GUILayout.Width(20f)))
                            SetFilter("");
                    GUILayout.Space(4f);
                }
                else GUILayout.FlexibleSpace();
                drawLayoutActions();
            }
            return Active;
        }

        private void DrawSearchField()
        {
            const string name = "ConfigFormInspectorQuery";
            var rect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight,
                GUILayout.MinWidth(54f), GUILayout.ExpandWidth(true));
            GUI.SetNextControlName(name);
            string input = EditorGUI.TextField(rect, query, EditorStyles.toolbarSearchField);
            if (input != query) SetFilter(input, section);
            if (query.Length == 0 && Event.current.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != name)
            {
                var hint = new Rect(rect.x + 17f, rect.y, Mathf.Max(0f, rect.width - 20f), rect.height);
                GUI.Label(hint, "查找字段", EditorStyles.miniLabel);
            }
        }

        private void ShowGroups(OdinEditor editor)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("所有分组"), section.Length == 0, () => Apply(""));
            foreach (string name in sections)
                menu.AddItem(new GUIContent(name), section == name, () => Apply(name));
            menu.DropDown(GUILayoutUtility.GetLastRect());

            void Apply(string group)
            {
                SetFilter(query, group);
                if (editor) editor.Repaint();
            }
        }

        internal void DrawBody(InspectorProperty branch, string caption)
        {
            if (!hasPlan || Event.current.type == EventType.Layout || !ReferenceEquals(branch, plannedBranch) || caption != plannedCaption)
                Plan(branch, caption);

            Drawing = true;
            try
            {
                if (MatchCount == 0)
                {
                    EditorGUILayout.HelpBox("没有匹配字段", MessageType.Info);
                    return;
                }
                foreach (var group in shownGroups)
                    group.Draw(group.Label);
                if (extra.Count == 0) return;
                InspectorSection.Heading(string.IsNullOrEmpty(caption) ? "当前组件" : caption, extra.Count, InspectorSectionRole.Equipment, true, false);
                GUIHelper.PushLabelWidth(ConfigFormInspectorAppearance.FieldLabelWidth);
                try
                {
                    foreach (var field in extra)
                    {
                        using var disabled = new EditorGUI.DisabledScope(!ParentsEnabled(field));
                        field.Draw(field.Label);
                    }
                }
                finally { GUIHelper.PopLabelWidth(); }
            }
            finally { Drawing = false; }
        }

        private void Plan(InspectorProperty branch, string caption)
        {
            matches.Clear();
            shownGroups.Clear();
            extra.Clear();
            foreach (var group in authored)
            {
                if (!group.Root.State.Visible || (appliedSection.Length != 0 && group.Caption != appliedSection)) continue;
                int before = matches.Count;
                foreach (var field in group.Root.Children)
                {
                    field.Update();
                    if (field.ValueEntry != null && field.State.Visible && Includes(field, group.Caption)) matches.Add(field);
                }
                if (matches.Count != before) shownGroups.Add(group.Root);
            }
            if (branch != null && ReferenceEquals(branch.Tree, tree) && appliedSection.Length == 0 && terms.Length > 0 && ParentsVisible(branch))
                AddBranch(branch, caption);
            plannedBranch = branch;
            plannedCaption = caption;
            hasPlan = true;
        }

        private bool Includes(InspectorProperty field, string group) =>
            ConfigFormFieldQuery.Matches(terms, ConfigFormAssetSummary.SummaryLabel(field), field.Name, group);

        // Read only this live branch and descend through Odin layout groups, never into object references or collections.
        private void AddBranch(InspectorProperty parent, string caption)
        {
            foreach (var child in parent.Children)
            {
                child.Update();
                if (!child.State.Visible) continue;
                if (child.Info.PropertyType == PropertyType.Group) AddBranch(child, caption);
                else if (child.ValueEntry != null && Includes(child, caption)) extra.Add(child);
            }
        }

        private static bool ParentsVisible(InspectorProperty property)
        {
            for (var p = property; p != null; p = p.Parent)
                if (!p.State.Visible) return false;
            return true;
        }

        internal static bool ParentsEnabled(InspectorProperty property)
        {
            for (var p = property; p != null; p = p.Parent)
                if (!p.State.Enabled) return false;
            return true;
        }
    }
}
