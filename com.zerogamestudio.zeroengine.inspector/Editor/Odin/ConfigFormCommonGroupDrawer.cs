using System;
using System.Collections.Generic;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using UnityEngine;
using UnityEditor;

namespace ZeroEngine.Inspector
{
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    internal sealed class ConfigFormCommonGroupAttribute : PropertyGroupAttribute
    {
        internal const string Id = "__ZEInspectorCommon";

        internal ConfigFormCommonGroupAttribute() : base(Id, -1100f) { }
    }

    internal sealed class ConfigFormCommonGroupDrawer : OdinGroupDrawer<ConfigFormCommonGroupAttribute>
    {
        internal static readonly GUIStyle Panel = new()
        {
            margin = new RectOffset(4, 4, 6, 6),
            padding = new RectOffset(10, 9, 6, 7)
        };

        protected override void DrawPropertyLayout(GUIContent label)
        {
            var focus = ConfigFormInspectorFind.For(Property.Tree);
            if (focus?.Active == true)
            {
                int count = 0;
                foreach (var field in Property.Children) if (focus.Matches(field)) count++;
                if (count == 0) return;
                InspectorSection.Heading("常用参数", count, InspectorSectionRole.General, true, false);
                using var selected = new EditorGUILayout.VerticalScope(Panel);
                foreach (var field in Property.Children)
                    if (focus.Matches(field)) field.Draw(field.Label);
                return;
            }
            if (ConfigFormAssetSummary.IsDisplayed(Property)) return;
            OdinConfigFormBridge.DrawComponentOverview(Property);

            using (var panel = new EditorGUILayout.VerticalScope(Panel))
            {
                var heading = EditorGUILayout.GetControlRect(false, 28f);
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(panel.rect, ConfigFormPalette.CommonBody);
                    EditorGUI.DrawRect(new Rect(panel.rect.x, panel.rect.y, 3f, panel.rect.height), ConfigFormPalette.Accent);
                    EditorGUI.DrawRect(heading, ConfigFormPalette.CommonHeader);
                }
                var title = new Rect(heading.x + 7f, heading.y, heading.width - 7f, heading.height);
                var oldColor = GUI.contentColor;
                GUI.contentColor = ConfigFormPalette.Heading;
                EditorGUI.LabelField(title, "常用参数", EditorStyles.boldLabel);
                GUI.contentColor = oldColor;
                EditorGUILayout.Space(6);

                DrawFields(Property);
                EditorGUILayout.Space(3);
            }
        }

        internal static void DrawFields(InspectorProperty group, InspectorProperty artwork = null)
        {
            float availableWidth = EditorGUIUtility.currentViewWidth;
            var children = group.Children;
            for (int index = 0; index < children.Count; index++)
            {
                var current = children[index];
                if (ReferenceEquals(current, artwork)) continue;
                if (availableWidth >= 360f && index + 1 < children.Count &&
                    IsCompact(current) && IsCompact(children[index + 1]))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        float width = (availableWidth - 62f) / 2f;
                        DrawCell(current, width);
                        GUILayout.Space(8);
                        DrawCell(children[++index], width);
                    }
                    EditorGUILayout.Space(4);
                }
                else
                {
                    DrawField(current, Mathf.Clamp(availableWidth * 0.41f, 82f, 140f));
                }
            }
            if (artwork == null) return;
            EditorGUILayout.Space(4f);
            artwork.Draw(artwork.Label);
        }

        private static bool IsCompact(InspectorProperty property)
        {
            var type = property.ValueEntry?.TypeOfValue;
            return type != null && (type.IsEnum || (type.IsPrimitive && type != typeof(bool)));
        }

        private static void DrawCell(InspectorProperty property, float width)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(width)))
                DrawField(property, Mathf.Clamp(width * 0.58f, 80f, 110f));
        }

        private static void DrawField(InspectorProperty property, float labelWidth)
        {
            GUIHelper.PushLabelWidth(labelWidth);
            try
            {
                property.Draw(property.Label);
            }
            finally
            {
                GUIHelper.PopLabelWidth();
            }
        }
    }

    internal sealed class ConfigFormInlineOdinScope : IDisposable
    {
        private readonly PropertyTree tree;
        private readonly bool previousScriptField;

        internal ConfigFormInlineOdinScope(PropertyTree tree)
        {
            this.tree = tree;
            previousScriptField = tree.DrawMonoScriptObjectField;
            tree.DrawMonoScriptObjectField = false;
            try
            {
                tree.BeginDraw(true);
            }
            catch
            {
                tree.DrawMonoScriptObjectField = previousScriptField;
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                tree.EndDraw();
            }
            finally
            {
                tree.DrawMonoScriptObjectField = previousScriptField;
            }
        }
    }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    internal sealed class ConfigFormSectionAttribute : PropertyGroupAttribute
    {
        internal bool StartExpanded { get; }
        internal string Caption { get; }
        internal InspectorSectionRole Role { get; }
        internal bool PairShortFields { get; }

        internal ConfigFormSectionAttribute(string name, bool startExpanded, float order, int automaticIndex = -1, InspectorSectionRole role = InspectorSectionRole.General, bool pairShortFields = false)
            : base(automaticIndex < 0 ? name : "__ZEInspectorAuto" + automaticIndex, order)
        {
            StartExpanded = startExpanded;
            Caption = name;
            Role = role;
            PairShortFields = pairShortFields;
        }
    }

    public static class ConfigFormInspectorAppearance
    {
        public static bool IsAppliedTo(OdinEditor editor) => ConfigFormOdinInspector.UsesSharedLayout(editor);
        /// <summary>Draw the current template field filter in a custom Odin editor, including an optional active component.</summary>
        public static bool TryDrawFieldFocus(OdinEditor editor, Func<(InspectorProperty root, string caption)> activeBranch = null)
        {
            if (!editor || ConfigFormInspectorFind.For(editor.Tree) is not { Active: true } focus) return false;
            using var inline = new ConfigFormInlineOdinScope(editor.Tree);
            var branch = editor.targets.Length == 1 ? activeBranch?.Invoke() ?? default : default;
            focus.DrawBody(branch.root, branch.caption);
            return true;
        }

        public static float FieldLabelWidth => Mathf.Clamp(EditorGUIUtility.currentViewWidth * .32f, 95f, 150f);

        public static int DrawOptions(IReadOnlyList<GUIContent> options, int selected, string controlGroup)
            => InspectorChoiceGrid.DrawSelection(options, selected, controlGroup);

        public static bool DrawAction(GUIContent action, bool primary, bool selected = false)
        {
            float minimum = Mathf.Max(69, EditorStyles.label.CalcSize(action).x + 18);
            var rect = GUILayoutUtility.GetRect(minimum, 28, GUILayout.ExpandWidth(true), GUILayout.Height(28));
            bool clicked = GUI.Button(rect,new GUIContent("",action.tooltip),GUIStyle.none);
            if (Event.current.type != EventType.Repaint) return clicked;
            Color accent = ConfigFormPalette.WindowInk;
            bool hover = GUI.enabled && rect.Contains(Event.current.mousePosition);
            Color edge = ConfigFormPalette.Divider;
            Color background = hover ? InspectorSection.Alternate : InspectorSection.Surface;
            Color text = InspectorSection.Ink;
            if (GUI.enabled && (primary || selected))
            {
                edge = accent;
                if (primary && !selected)
                {
                    background = hover ? Color.Lerp(accent, InspectorSection.Ink, .12f) : accent;
                    text = EditorGUIUtility.isProSkin ? InspectorSection.Surface : Color.white;
                }
                else
                {
                    background = Color.Lerp(InspectorSection.Surface, accent, hover ? .32f : .16f);
                    text = accent;
                }
            }
            if (!GUI.enabled) text = ConfigFormPalette.PreviewEdge;
            InspectorSection.Fill(rect, edge, 4);
            InspectorSection.Fill(new Rect(rect.x+1, rect.y+1, rect.width-2, rect.height-2), background, 3);
            InspectorSection.Text(rect, action, 12, primary || selected, text, TextAnchor.MiddleCenter);
            return clicked;
        }

        public static void DrawSectionHeading(string title, int count) =>
            InspectorSection.Heading(title, count, InspectorSectionRole.Equipment, true, false);

        internal static bool DrawSectionFoldout(string title, int count, bool expanded, InspectorSectionRole role)
        {
            var header = InspectorSection.Heading(title,count,role,expanded,true);
            var hit = new Rect(header.x+16,header.y,Mathf.Max(0,header.width-16),header.height);
            return EditorGUI.Foldout(hit,expanded,GUIContent.none,true);
        }
    }

    internal sealed class ConfigFormSectionDrawer : OdinGroupDrawer<ConfigFormSectionAttribute>
    {
        private static readonly GUIStyle Body = new()
        {
            margin = new RectOffset(3, 3, 0, 0),
            padding = new RectOffset(2, 2, 1, 2)
        };

        private static readonly GUIStyle Row = new()
        {
            padding = new RectOffset(8, 6, 1, 1),
            margin = new RectOffset(0,0,0,0)
        };

        private bool initialized;
        private string expansionKey;
        private float measuredBody, layoutWidth;
        private readonly Dictionary<InspectorProperty, (ShortFieldKind Kind, GUIContent Caption)> shortFields = new();

        private (ShortFieldKind Kind, GUIContent Caption) ShortField(InspectorProperty field)
        {
            if (shortFields.TryGetValue(field, out var cached)) return cached;

            var member = field.Info.GetMemberInfo() as System.Reflection.FieldInfo;
            var widget = field.GetAttribute<InspectorWidgetAttribute>()?.Binding.Display.widget ?? InspectorWidget.Default;
            var kind = InspectorFieldPacking.Classify(member, widget);
            var alias = field.GetAttribute<LabelTextAttribute>()?.Text;
            GUIContent caption = null;
            if (!string.IsNullOrWhiteSpace(alias))
            {
                // Odin evaluates expressions while drawing. Give variable-length labels a full row.
                if (alias[0] is '$' or '@') kind = ShortFieldKind.FullRow;
                else caption = new GUIContent(alias);
            }
            return shortFields[field] = (kind, caption);
        }

        private bool Pair(InspectorProperty first, InspectorProperty next, out float labelWidth)
        {
            labelWidth = 0;
            if (!Attribute.PairShortFields || Property.Tree.WeakTargets.Count != 1 || next == null || !next.State.Visible ||
                first.Label == null || next.Label == null) return false;
            var left = ShortField(first);
            if (left.Kind == ShortFieldKind.FullRow) return false;
            var right = ShortField(next);
            if (left.Kind != right.Kind) return false;
            labelWidth = Mathf.Max(EditorStyles.label.CalcSize(left.Caption ?? first.Label).x,
                EditorStyles.label.CalcSize(right.Caption ?? next.Label).x);
            return InspectorFieldPacking.Fits(layoutWidth, labelWidth, left.Kind);
        }

        private void DrawPair(InspectorProperty first, InspectorProperty second, int row, float labelWidth)
        {
            using var line = new EditorGUILayout.HorizontalScope(Row);
            if (Event.current.type == EventType.Repaint)
            {
                InspectorSection.FieldRow(line.rect, Attribute.Role, row);
                InspectorSection.Fill(new Rect(line.rect.center.x, line.rect.y+3, 1, Mathf.Max(0,line.rect.height-6)), ConfigFormPalette.Divider);
            }
            float cell = Mathf.Floor((layoutWidth - InspectorFieldPacking.Gap) / 2);
            GUIHelper.PushLabelWidth(Mathf.Clamp(labelWidth + 7, 54, cell - 58));
            try
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(cell))) first.Draw(first.Label);
                GUILayout.Space(InspectorFieldPacking.Gap);
                using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true))) second.Draw(second.Label);
            }
            finally { GUIHelper.PopLabelWidth(); }
        }

        protected override void DrawPropertyLayout(GUIContent label)
        {
            if (!initialized)
            {
                expansionKey = "ZeroEngine.Inspector.Foldout." + Property.Tree.TargetType.AssemblyQualifiedName + "." + Attribute.Caption;
                Property.State.Expanded = SessionState.GetBool(expansionKey, Attribute.StartExpanded);
                initialized = true;
            }

            var automatic = ConfigFormAutomaticOdin.For(Property.Tree);
            if (automatic != null && automatic.DrawsComponentToolbar(Property)) automatic.DrawToolbar(null);
            var focus = ConfigFormInspectorFind.For(Property.Tree);
            bool filtering = focus?.Active == true;
            bool searching = automatic?.Searching == true || filtering;
            bool Matches(InspectorProperty field) =>
                !searching || (filtering ? focus.Matches(field) : automatic.Matches(field));
            int count = 0;
            foreach (var child in Property.Children)
                if (child.State.Visible && Matches(child)) count++;
            if (count == 0) return;
            OdinConfigFormBridge.DrawComponentOverview(Property);
            EditorGUILayout.Space(3f);
            bool expanded;
            if (filtering)
            {
                InspectorSection.Heading(Attribute.Caption, count, Attribute.Role, true, false);
                expanded = true;
            }
            else expanded = ConfigFormInspectorAppearance.DrawSectionFoldout(
                Attribute.Caption, count, searching || Property.State.Expanded, Attribute.Role);
            if (!searching && Property.State.Expanded != expanded)
            {
                Property.State.Expanded = expanded;
                SessionState.SetBool(expansionKey, expanded);
            }
            if (!searching && !expanded) return;

            using var body = new EditorGUILayout.VerticalScope(Body);
            if (Event.current.type == EventType.Layout || layoutWidth <= 0)
            {
                float view = Mathf.Max(1,EditorGUIUtility.currentViewWidth - 38);
                float outer = measuredBody > 0 ? Mathf.Min(measuredBody,view) : view;
                layoutWidth = Mathf.Max(1,outer - Body.padding.horizontal - Row.padding.horizontal);
            }
            if (Event.current.type == EventType.Repaint)
            {
                measuredBody = body.rect.width;
                EditorGUI.DrawRect(body.rect, ConfigFormPalette.SectionBody);
                InspectorSection.Rail(body.rect, Attribute.Role);
            }
            GUIHelper.PushLabelWidth(automatic == null ? ConfigFormInspectorAppearance.FieldLabelWidth : ConfigFormAutomaticOdin.LabelWidth(Property));
            try
            {
                int index = 0;
                var children = Property.Children;
                for (int i = 0; i < children.Count; i++)
                {
                    var child = children[i];
                    if (!child.State.Visible || !Matches(child)) continue;
                    var next = i + 1 < children.Count ? children[i+1] : null;
                    if (next != null && Matches(next) && Pair(child,next,out float labelWidth))
                    {
                        DrawPair(child,next,index++,labelWidth);
                        i++;
                        continue;
                    }
                    using var line = new EditorGUILayout.VerticalScope(Row);
                    if (Event.current.type == EventType.Repaint)
                        InspectorSection.FieldRow(line.rect, Attribute.Role, index);
                    child.Draw(child.Label);
                    index++;
                }
            }
            finally
            {
                GUIHelper.PopLabelWidth();
            }
        }
    }
}
