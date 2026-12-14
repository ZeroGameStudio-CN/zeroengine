using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
    internal sealed class ConfigFormSearchMemberAttribute : Attribute { }

    [DrawerPriority(DrawerPriorityLevel.SuperPriority)]
    internal sealed class ConfigFormSearchMemberDrawer : OdinAttributeDrawer<ConfigFormSearchMemberAttribute>
    {
        protected override void DrawPropertyLayout(GUIContent label)
        {
            var view = ConfigFormAutomaticOdin.For(Property.Tree);
            if (view != null && view.DrawsComponentToolbar(Property)) view.DrawToolbar(null);
            if (view == null || !view.Searching || view.Matches(Property)) CallNextDrawer(label);
        }
    }

    [DrawerPriority(DrawerPriorityLevel.SuperPriority)]
    internal sealed class ConfigFormSearchGroupDrawer : OdinDrawer
    {
        public override bool CanDrawProperty(InspectorProperty property) => property.Info.PropertyType == PropertyType.Group &&
            OdinConfigFormBridge.IsAutomaticTree(property.Tree) && property.GetAttribute<ConfigFormSectionAttribute>() == null;

        protected override void DrawPropertyLayout(GUIContent label)
        {
            var view = ConfigFormAutomaticOdin.For(Property.Tree);
            if (view != null && view.DrawsComponentToolbar(Property)) view.DrawToolbar(null);
            if (view == null || !view.Searching || view.HasMatchingChild(Property)) CallNextDrawer(label);
        }
    }

    internal sealed class ConfigFormAutomaticOdin : IDisposable
    {
        private static readonly ConditionalWeakTable<PropertyTree, ConfigFormAutomaticOdin> Views = new();
        private readonly OdinEditor editor;
        private readonly PropertyTree tree;
        private readonly List<InspectorProperty> members = new();
        private readonly List<InspectorProperty> summary = new();
        private readonly List<InspectorProperty> collections = new();
        private readonly ConfigFormAssetSummary artRenderer = new();
        private readonly string controlName;
        private string query = "";
        private string appliedQuery = "";
        private string[] terms = Array.Empty<string>();

        internal ConfigFormAutomaticOdin(OdinEditor editor, ConfigFormInspectorPlan plan)
        {
            this.editor = editor;
            tree = editor.Tree;
#if UNITY_6000_3_OR_NEWER
            controlName = "ConfigForms.AutoSearch." + editor.GetEntityId();
#else
            controlName = "ConfigForms.AutoSearch." + editor.GetInstanceID();
#endif
            var named = new Dictionary<string, InspectorProperty>(StringComparer.Ordinal);
            Collect(tree.RootProperty);
            foreach (var group in plan.Groups)
                foreach (var slot in group.fields)
                    if (named.TryGetValue(ConfigFormLayout.MemberName(slot.path), out var field))
                    {
                        if (slot.pinned) summary.Add(field);
                        else if (field.ValueEntry != null && typeof(IList).IsAssignableFrom(field.ValueEntry.TypeOfValue))
                            collections.Add(field);
                    }
            Views.Add(tree, this);

            void Collect(InspectorProperty parent)
            {
                foreach (var field in parent.Children)
                {
                    if (field.Info.PropertyType == PropertyType.Group) { Collect(field); continue; }
                    if (field.GetAttribute<ConfigFormSearchMemberAttribute>() == null) continue;
                    members.Add(field);
                    named[ConfigFormLayout.MemberName(field.Name)] = field;
                }
            }
        }

        internal static ConfigFormAutomaticOdin For(PropertyTree tree) => Views.TryGetValue(tree, out var view) ? view : null;
        internal bool Searching => terms.Length != 0;
        internal bool DrawsComponentToolbar(InspectorProperty property)
        {
            if (editor.target is not MonoBehaviour || members.Count <= 4 || !ReferenceEquals(property.Parent, tree.RootProperty)) return false;
            foreach (var child in tree.RootProperty.Children)
                if (child.State.Visible && (child.Info.PropertyType == PropertyType.Group || child.GetAttribute<ConfigFormSearchMemberAttribute>() != null))
                    return ReferenceEquals(property, child);
            return false;
        }
        public void Dispose() => Views.Remove(tree);

        internal void SetFilter(string value)
        {
            if (query == value) return;
            query = value ?? "";
            if (Event.current == null || Event.current.type == EventType.Layout) ApplyQuery();
            editor.Repaint();
        }

        private void ApplyQuery()
        {
            if (appliedQuery == query) return;
            appliedQuery = query;
            terms = ConfigFormFieldQuery.Terms(query);
        }

        internal bool Matches(InspectorProperty property)
        {
            if (!Searching) return true;
            var group = property.Parent;
            string name = group?.GetAttribute<ConfigFormSectionAttribute>()?.Caption ?? group?.NiceName;
            return ConfigFormFieldQuery.Matches(terms, ConfigFormAssetSummary.SummaryLabel(property), property.Name, name);
        }

        private static bool Visible(InspectorProperty property)
        {
            for (var p = property; p != null; p = p.Parent)
                if (!p.State.Visible) return false;
            return true;
        }

        internal bool HasMatchingChild(InspectorProperty group)
        {
            foreach (var child in group.Children)
                if (child.State.Visible && (child.Info.PropertyType == PropertyType.Group ? HasMatchingChild(child) : Matches(child))) return true;
            return false;
        }

        internal static float LabelWidth(InspectorProperty group)
        {
            float extent = 82f;
            foreach (var child in group.Children)
                if (child.State.Visible && child.Label != null)
                    extent = Mathf.Max(extent, EditorStyles.label.CalcSize(child.Label).x + 9f);
            return Mathf.Min(extent, Mathf.Min(200f, EditorGUIUtility.currentViewWidth * .46f));
        }

        internal void DrawToolbar(Action actions)
        {
            if (Event.current.type == EventType.Layout) ApplyQuery();
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (members.Count > 4)
                {
                    var rect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight, GUILayout.MinWidth(50f));
                    GUI.SetNextControlName(controlName);
                    SetFilter(EditorGUI.TextField(rect, query, EditorStyles.toolbarSearchField));
                    if (query.Length == 0 && Event.current.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != controlName)
                        GUI.Label(new Rect(rect.x + 17, rect.y, Mathf.Max(0, rect.width - 19), rect.height), "查找字段或分组", EditorStyles.miniLabel);
                    if (Searching)
                    {
                        int matches = 0;
                        foreach (var field in members) if (Visible(field) && Matches(field)) matches++;
                        GUILayout.Label($"{matches} 项", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                        if (GUILayout.Button(new GUIContent("×", "清除查找"), EditorStyles.toolbarButton, GUILayout.Width(22))) SetFilter("");
                    }
                }
                else GUILayout.FlexibleSpace();
                if (actions != null) actions();
                else if (editor.target is MonoBehaviour component && GUILayout.Button("编排类型布局", EditorStyles.toolbarButton))
                    EditorApplication.delayCall += () => { if (component) InspectorWorkbench.OpenLayout(component); };
            }
        }

        internal void DrawAssetHeader(InspectorAssetOverview overview)
        {
            if (Searching || editor.targets.Length != 1 || editor.target is not ScriptableObject asset) return;
            Object art = null;
            InspectorProperty first = null, second = null, zero = null;
            foreach (var field in summary)
            {
                if (!Visible(field)) continue;
                var value = field.ValueEntry?.WeakSmartValue;
                if (value is Sprite or Texture2D) { art = (Object)value; continue; }
                if (value is not IFormattable && value is not bool) continue;
                if (value is not Enum && value is IConvertible number && number.ToDouble(CultureInfo.InvariantCulture) == 0)
                { zero ??= field; continue; }
                if (first == null) first = field;
                else if (second == null) second = field;
            }
            if (art && second == null)
                foreach (var list in collections)
                {
                    if (!Visible(list) || list.ValueEntry.WeakSmartValue is not IList { Count: > 0 }) continue;
                    if (first == null) first = list; else { second = list; break; }
                }
            if (first == null) first = zero;
            else second ??= zero;
            if (!art && first == null)
            {
                overview.DrawCompactCaption();
                return;
            }
            artRenderer.Draw(asset, overview, null, art, first, second, false);
        }
    }
}
