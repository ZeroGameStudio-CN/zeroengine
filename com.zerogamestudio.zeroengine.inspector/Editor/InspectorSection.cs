using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal enum InspectorSectionRole { General, Timing, Action, Resource, Motion, Identity, Media, Equipment }

    // IMGUI and UI Toolkit share the same authored section identity. Existing templates default to General.
    internal static class InspectorSection
    {
        private static readonly Dictionary<(int, bool, TextAnchor), GUIStyle> TextStyles = new();
        internal static Color Surface => EditorGUIUtility.isProSkin ? new Color32(43, 45, 49, 255) : new Color32(222, 224, 228, 255);
        internal static Color Row => EditorGUIUtility.isProSkin ? new Color32(53, 55, 59, 255) : new Color32(211, 213, 217, 255);
        internal static Color Alternate => EditorGUIUtility.isProSkin ? new Color32(58, 60, 64, 255) : new Color32(218, 220, 224, 255);
        internal static Color Ink => ConfigFormPalette.Heading;
        internal static Color Muted => ConfigFormPalette.SummaryCaption;

        internal static string Caption(InspectorSectionRole role) => role switch
        {
            InspectorSectionRole.Timing => "时间", InspectorSectionRole.Action => "动作",
            InspectorSectionRole.Resource => "资源", InspectorSectionRole.Motion => "位移",
            InspectorSectionRole.Identity => "标识", InspectorSectionRole.Media => "表现",
            InspectorSectionRole.Equipment => "装备", _ => "常规"
        };

        internal static Color Tint(InspectorSectionRole role) => role switch
        {
            InspectorSectionRole.Timing or InspectorSectionRole.Motion => new InspectorDisplay { tone = InspectorTone.Violet }.Ink,
            InspectorSectionRole.Equipment or InspectorSectionRole.Resource => ConfigFormPalette.WindowInk,
            InspectorSectionRole.Media => ConfigFormPalette.AudioInk,
            InspectorSectionRole.Action => ConfigFormPalette.Accent,
            _ => Muted
        };

        internal static void Text(Rect rect, GUIContent content, int size, bool bold, Color ink, TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var key = (size, bold, alignment);
            if (!TextStyles.TryGetValue(key, out var style))
                TextStyles[key] = style = new GUIStyle(EditorStyles.label)
                {
                    fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, alignment = alignment,
                    clipping = TextClipping.Clip, padding = new RectOffset(), margin = new RectOffset()
                };
            style.normal.textColor = ink;
            GUI.Label(rect, content, style);
        }

        internal static void Fill(Rect rect, Color ink, float radius = 0f)
        {
            if (rect.width <= 0f || rect.height <= 0f) return;
            if (radius <= 0f) EditorGUI.DrawRect(rect, ink);
            else GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, ink, 0f, radius);
        }

        internal static void Glyph(Rect rect, InspectorSectionRole role, Color ink)
        {
            Vector2 center = rect.center;
            using var scope = new Handles.DrawingScope(ink);
            Vector3 Point(float x, float y) => new(center.x + x, center.y + y, 0);
            void Stroke(params Vector3[] points) => Handles.DrawAAPolyLine(1.7f, points);
            switch (role)
            {
                case InspectorSectionRole.Timing:
                    Handles.DrawWireDisc(center, Vector3.forward, 5.2f);
                    Stroke(Point(0,-3), Point(0,0), Point(3,1)); break;
                case InspectorSectionRole.Action:
                    Stroke(Point(-2,-6),Point(-5,1),Point(-1,1),Point(-2,6),Point(5,-2),Point(1,-2),Point(3,-6)); break;
                case InspectorSectionRole.Resource:
                    Stroke(Point(-6,-2),Point(0,-5),Point(6,-2),Point(0,1),Point(-6,-2));
                    Stroke(Point(-6,1),Point(0,4),Point(6,1)); break;
                case InspectorSectionRole.Motion:
                    Stroke(Point(-6,4),Point(-2,0),Point(1,2),Point(6,-5));
                    Stroke(Point(1,-5),Point(6,-5),Point(6,0)); break;
                case InspectorSectionRole.Media:
                    Stroke(Point(-6,0),Point(-4,0),Point(-2,-5),Point(0,5),Point(2,-3),Point(4,0),Point(6,0)); break;
                case InspectorSectionRole.Equipment:
                    Stroke(Point(-5,4),Point(2,-3),Point(5,-5),Point(4,-1),Point(-3,6));
                    Stroke(Point(-6,1),Point(-1,6)); break;
                case InspectorSectionRole.Identity:
                    Stroke(Point(-5,-5),Point(0,-5),Point(6,1),Point(1,6),Point(-5,0),Point(-5,-5)); break;
                default:
                    Stroke(Point(-5,-3),Point(5,-3)); Stroke(Point(-5,1),Point(3,1)); Stroke(Point(-5,5),Point(1,5)); break;
            }
        }

        internal static Rect Heading(string title, int count, InspectorSectionRole role, bool expanded, bool foldout)
        {
            var bar = EditorGUILayout.GetControlRect(false, 25f);
            if (Event.current.type != EventType.Repaint) return bar;
            var tint = Tint(role);
            bool hover = foldout && bar.Contains(Event.current.mousePosition);
            Fill(bar, Color.Lerp(Surface, tint, hover ? .23f : expanded ? .155f : .075f), 3);
            Rail(bar, role);
            var icon = new Rect(bar.x + (foldout ? 18 : 8), bar.center.y - 9, 18, 18);
            Glyph(icon, role, tint);
            var heading = new Rect(icon.xMax+7, bar.y, Mathf.Max(1, bar.xMax-icon.xMax-61), bar.height);
            Text(heading, new GUIContent(title, title), 13, true, Ink);
            Text(new Rect(bar.xMax-50, bar.y, 41, bar.height), new GUIContent(count+" 项"), 11, false,
                Muted, TextAnchor.MiddleRight);
            return bar;
        }

        internal static void Rail(Rect rect, InspectorSectionRole role)
        {
            Fill(new Rect(rect.x, rect.y, 2, rect.height), Tint(role));
        }

        internal static void FieldRow(Rect rect, InspectorSectionRole role, int row)
        {
            Color ground = row % 2 == 0 ? Row : Alternate;
            float tint = rect.Contains(Event.current.mousePosition) ? .085f : .02f;
            Fill(rect, Color.Lerp(ground, Tint(role), tint));
        }

        internal static void Subheading(string title)
        {
            var rect = EditorGUILayout.GetControlRect(false, 23);
            if (Event.current.type != EventType.Repaint) return;
            Color ink = ConfigFormPalette.Accent;
            Fill(rect, Color.Lerp(Surface, ink, .12f), 2);
            Fill(new Rect(rect.x, rect.y, 2, rect.height), ink);
            Text(new Rect(rect.x+9, rect.y, Mathf.Max(1, rect.width-16), rect.height),
                new GUIContent(title, title), 12, true, Ink);
        }
    }
}
