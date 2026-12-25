using System;
using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    // One presentation for authored and inferred layouts. All editing still goes through the original Odin property.
    internal sealed class ConfigFormAssetSummary
    {
        private static readonly ConditionalWeakTable<InspectorProperty, ConfigFormAssetSummary> Summaries = new();
        private readonly GUIContent[] labels = { new(), new() };
        private readonly GUIContent[] readouts = { new(), new() };
        private readonly GUIContent title = new();
        private readonly GUIContent context = new();
        private static readonly GUIContent Edit = new("编辑常用参数", "展开常用字段，使用原控件编辑");
        private static readonly GUIContent Close = new("收起常用参数");
        private static readonly GUIContent Locate = new("", "在 Project 中定位图标");
        private Sprite framedSprite;
        private Rect framedSource;
        private bool editing;

        internal static bool IsDisplayed(InspectorProperty group) => Summaries.TryGetValue(group, out _);

        internal static bool DrawHeader(PropertyTree tree, ScriptableObject asset, ConfigFormLayout layout, InspectorAssetOverview overview)
        {
            foreach (var group in tree.RootProperty.Children)
            {
                if (group.Name != "#" + ConfigFormCommonGroupAttribute.Id) continue;
                InspectorProperty artwork = null, first = null, second = null, fallback = null, other = null;
                foreach (var field in group.Children)
                {
                    if (!field.State.Visible) continue;
                    object value = field.ValueEntry?.WeakSmartValue;
                    if (value is Sprite or Texture2D)
                    {
                        if ((Object)value) artwork ??= field;
                    }
                    else if (value is Enum or bool or ICollection)
                    {
                        if (fallback == null) fallback = field;
                        else other ??= field;
                    }
                    else if (value is IFormattable && value.GetType().IsPrimitive && value is not char)
                    {
                        if (first == null) first = field;
                        else second ??= field;
                    }
                }
                second ??= first == null ? other : fallback;
                first ??= fallback;
                if (first == null && artwork == null)
                {
                    Summaries.Remove(group);
                    return false;
                }
                var renderer = Summaries.GetValue(group, _ => new ConfigFormAssetSummary());
                bool showEditor = renderer.editing;
                renderer.Draw(asset, overview, layout, artwork?.ValueEntry.WeakSmartValue as Object, first, second, true);
                if (showEditor)
                {
                    using var panel = new EditorGUILayout.VerticalScope(ConfigFormCommonGroupDrawer.Panel);
                    using var inline = new ConfigFormInlineOdinScope(tree);
                    ConfigFormCommonGroupDrawer.DrawFields(group, artwork);
                }
                return true;
            }
            return false;
        }

        internal void Draw(ScriptableObject asset, InspectorAssetOverview overview, ConfigFormLayout layout, Object artwork,
            InspectorProperty first, InspectorProperty second, bool editable)
        {
            int count = second != null ? 2 : first != null ? 1 : 0;
            var ink = new InspectorDisplay { tone = layout ? layout.coverTone : InspectorTone.Blue }.Ink;
            EditorGUILayout.Space(4);
            bool wrap = InspectorHeaderLayout.ShouldStack(EditorGUIUtility.currentViewWidth - 28, artwork, count);
            var bounds = EditorGUILayout.GetControlRect(false, InspectorHeaderLayout.Height(wrap, count));
            var slots = new InspectorHeaderLayout(bounds, artwork, count, wrap);
            if (Event.current.type == EventType.Repaint)
            {
                InspectorSection.Fill(bounds, Color.Lerp(InspectorSection.Surface, ink, .065f), 4);
                InspectorSection.Fill(new Rect(bounds.x, bounds.y + 3, 3, bounds.height - 6), ink, 1);
                if (artwork)
                {
                    var tile = slots.Artwork;
                    InspectorSection.Fill(tile, Color.Lerp(InspectorSection.Surface, ink, .14f), 4);
                    DrawArt(new Rect(tile.x+5, tile.y+5, tile.width-10, tile.height-10), artwork);
                }
                title.text = overview.Title ?? asset.name;
                title.tooltip = asset.name;
                context.text = !string.IsNullOrWhiteSpace(overview.Caption.Context) ? overview.Caption.Context :
                    layout && !string.IsNullOrWhiteSpace(layout.assetKind) ? layout.assetKind : ObjectNames.NicifyVariableName(asset.GetType().Name);
                context.tooltip = context.text;
                int size = wrap ? 17 : 19;
                var area = slots.Identity;
                InspectorSection.Text(new Rect(area.x, area.y + (editable ? 3 : 9), area.width, 17),
                    context, 11, false, ink);
                InspectorSection.Text(new Rect(area.x, area.y + (editable ? 20 : 25), area.width, 25),
                    title, size, true, InspectorSection.Ink);
            }
            if (artwork)
            {
                EditorGUIUtility.AddCursorRect(slots.Artwork, MouseCursor.Link);
                if (GUI.Button(slots.Artwork, Locate, GUIStyle.none)) EditorGUIUtility.PingObject(artwork);
            }
            bool toggle = editable && Toggle(slots.Editor, ink);
            if (first != null) toggle |= Metric(slots.First, first, 0, ink, wrap, editable);
            if (second != null) toggle |= Metric(slots.Second, second, 1, ink, wrap, editable);
            if (toggle) editing = !editing;
        }

        private bool Toggle(Rect rect, Color ink)
        {
            var content = editing ? Close : Edit;
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            bool clicked = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            if (Event.current.type == EventType.Repaint)
            {
                bool hot = rect.Contains(Event.current.mousePosition);
                InspectorSection.Text(rect, content, 11, false, hot ? InspectorSection.Ink : ink);
                var p = new Vector3(rect.xMax-8, rect.center.y);
                float dy = editing ? -3 : 3;
                using var scope = new Handles.DrawingScope(ink);
                Handles.DrawAAPolyLine(2, p + new Vector3(-3, -dy/2), p + new Vector3(0, dy/2), p + new Vector3(3, -dy/2));
            }
            return clicked;
        }

        private bool Metric(Rect rect, InspectorProperty property, int index, Color ink, bool stack, bool editable)
        {
            bool clicked = false;
            if (editable)
            {
                EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
                clicked = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            }
            if (Event.current.type != EventType.Repaint) return clicked;
            var label = labels[index];
            var value = readouts[index];
            label.text = SummaryLabel(property);
            value.text = property.ValueEntry.WeakSmartValue switch
            {
                bool enabled => enabled ? "开" : "关",
                Enum choice => ObjectNames.NicifyVariableName(choice.ToString()),
                ICollection collection => collection.Count + " 项",
                IFormattable number => number.ToString(null, CultureInfo.CurrentCulture),
                _ => "—"
            };
            label.tooltip = value.tooltip = label.text + "   " + value.text;
            if (editable && rect.Contains(Event.current.mousePosition))
                InspectorSection.Fill(rect, Color.Lerp(InspectorSection.Surface, ink, .14f), 3);
            if (index > 0 || !stack)
                InspectorSection.Fill(new Rect(rect.x, rect.y+5, 1, rect.height-10), Color.Lerp(ConfigFormPalette.Divider, ink, .2f));
            if (stack)
            {
                float width = Mathf.Min(rect.width*.43f, Mathf.Max(29, EditorStyles.boldLabel.CalcSize(value).x+9));
                InspectorSection.Text(new Rect(rect.x+4, rect.y, width, rect.height), value, 15, true, ink, TextAnchor.MiddleCenter);
                InspectorSection.Text(new Rect(rect.x+width+6, rect.y, rect.width-width-8, rect.height), label, 11, false, InspectorSection.Ink);
            }
            else
            {
                InspectorSection.Text(new Rect(rect.x+3, rect.y+4, rect.width-6, 29), value, 22, true, ink, TextAnchor.MiddleCenter);
                InspectorSection.Text(new Rect(rect.x+3, rect.y+33, rect.width-6, 17), label, 11, false, InspectorSection.Ink, TextAnchor.MiddleCenter);
            }
            return clicked;
        }

        internal static string SummaryLabel(InspectorProperty field)
        {
            var label = field.GetAttribute<LabelTextAttribute>()?.Text;
            if (!string.IsNullOrWhiteSpace(label) && label[0] is not ('$' or '@')) return label;
            return string.IsNullOrWhiteSpace(field.Label?.text) ? field.NiceName : field.Label.text;
        }

        internal void DrawArt(Rect area, UnityEngine.Object image)
        {
            if (image is Sprite sprite && !sprite.packed && sprite.texture)
            {
                var texture = sprite.texture;
                var source = SpriteFrame(sprite);
                var uv = new Rect(source.x / texture.width, source.y / texture.height,
                    source.width / texture.width, source.height / texture.height);
                float factor = Mathf.Min(area.width / source.width, area.height / source.height);
                var size = source.size * factor;
                var target = new Rect(area.center - size * 0.5f, size);
                GUI.DrawTextureWithTexCoords(target, texture, uv, true);
                return;
            }

            var preview = image as Texture2D;
            if (!preview) preview = AssetPreview.GetAssetPreview(image);
            if (!preview) preview = AssetPreview.GetMiniThumbnail(image);
            if (preview) GUI.DrawTexture(area, preview, ScaleMode.ScaleToFit, true);
        }

        private Rect SpriteFrame(Sprite sprite)
        {
            if (framedSprite == sprite) return framedSource;

            var bounds = sprite.rect;
            var low = bounds.size;
            var high = Vector2.zero;
            foreach (var vertex in sprite.vertices)
            {
                Vector2 point = vertex * sprite.pixelsPerUnit + sprite.pivot;
                low = Vector2.Min(low, point);
                high = Vector2.Max(high, point);
            }

            var inset = new Vector2(Mathf.Max(0f, Mathf.Floor(low.x) - 1f), Mathf.Max(0f, Mathf.Floor(low.y) - 1f));
            var edge = new Vector2(Mathf.Min(bounds.width, Mathf.Ceil(high.x) + 1f),
                Mathf.Min(bounds.height, Mathf.Ceil(high.y) + 1f));
            var size = edge - inset;
            framedSource = size.x > 0f && size.y > 0f ? new Rect(bounds.position + inset, size) : bounds;
            framedSprite = sprite;
            return framedSource;
        }
    }
}
