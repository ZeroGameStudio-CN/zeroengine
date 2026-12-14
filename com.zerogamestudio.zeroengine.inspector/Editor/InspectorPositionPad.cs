using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal static class InspectorPositionPad
    {
        internal const float PanelHeight = 145f;
        private static readonly int ControlHint = "ZeroEngine.Inspector.PositionPad".GetHashCode();
        private sealed class Gesture
        {
            public Gesture() { }
            public Vector2 Preview;
            public bool Dragging;
        }

        internal static Vector2 ToValue(Rect plot, Vector2 pixel, InspectorDisplay display) => new(
            Mathf.Lerp(display.minimum, display.maximum, Mathf.InverseLerp(plot.xMin, plot.xMax, pixel.x)),
            Mathf.Lerp(display.minimumY, display.maximumY, Mathf.InverseLerp(plot.yMax, plot.yMin, pixel.y)));

        internal static Vector2 ToPixel(Rect plot, Vector2 value, InspectorDisplay display) => new(
            Mathf.Lerp(plot.xMin, plot.xMax, Mathf.InverseLerp(display.minimum, display.maximum, value.x)),
            Mathf.Lerp(plot.yMax, plot.yMin, Mathf.InverseLerp(display.minimumY, display.maximumY, value.y)));

        internal static Vector2 Draw(Rect bounds, GUIContent label, InspectorDisplay spec, Vector2 original)
        {
            const float margin = 9;
            var top = new Rect(bounds.x + margin, bounds.y + 5, bounds.width - margin * 2, 18);
            float column = Mathf.Min(69, top.width * .21f);
            var numeric = new Rect(top.xMax - 2 * column - 5, top.y, column, top.height);
            GUI.Label(new Rect(top.x, top.y, numeric.x - top.x - 4, top.height), label, EditorStyles.boldLabel);
            float x = AxisField(numeric, "X", original.x);
            numeric.x += column + 5;
            float y = AxisField(numeric, "Y", original.y);
            var result = new Vector2(x, y);
            var plot = new Rect(top.x + 2, top.yMax + 10, Mathf.Max(1, top.width - 4), 83);
            int id = GUIUtility.GetControlID(ControlHint, FocusType.Keyboard, plot);
            var gesture = (Gesture)GUIUtility.GetStateObject(typeof(Gesture), id);
            if (GUIUtility.hotControl != id) gesture.Dragging = false;
            var evt = Event.current;
            switch (evt.GetTypeForControl(id))
            {
                case EventType.MouseDown when GUI.enabled && evt.button == 0 && plot.Contains(evt.mousePosition):
                    GUIUtility.keyboardControl = id;
                    GUIUtility.hotControl = id;
                    gesture.Dragging = true;
                    gesture.Preview = ToValue(plot, evt.mousePosition, spec);
                    evt.Use();
                    break;
                case EventType.MouseDrag when gesture.Dragging && GUIUtility.hotControl == id:
                    gesture.Preview = ToValue(plot, evt.mousePosition, spec);
                    evt.Use();
                    break;
                case EventType.MouseUp when gesture.Dragging && evt.button == 0:
                    result = ToValue(plot, evt.mousePosition, spec);
                    GUIUtility.hotControl = 0;
                    gesture.Dragging = false;
                    GUI.changed |= result != original;
                    evt.Use();
                    break;
                case EventType.KeyDown when GUI.enabled && GUIUtility.keyboardControl == id:
                    if (evt.keyCode == KeyCode.Escape && gesture.Dragging)
                    {
                        gesture.Dragging = false;
                        GUIUtility.hotControl = 0;
                        evt.Use();
                    }
                    else if (!gesture.Dragging)
                    {
                        Vector2 direction = Direction(evt.keyCode);
                        if (direction == Vector2.zero) break;
                        float step = evt.shift ? .1f : .01f;
                        if (direction.x != 0)
                            result.x = Mathf.Clamp(result.x + direction.x * step * (spec.maximum - spec.minimum), spec.minimum, spec.maximum);
                        if (direction.y != 0)
                            result.y = Mathf.Clamp(result.y + direction.y * step * (spec.maximumY - spec.minimumY), spec.minimumY, spec.maximumY);
                        GUI.changed |= result != original;
                        evt.Use();
                    }
                    break;
            }
            EditorGUIUtility.AddCursorRect(plot, MouseCursor.MoveArrow);
            if (Event.current.type == EventType.Repaint)
                Paint(plot, spec, gesture.Dragging ? gesture.Preview : result, GUIUtility.keyboardControl == id);
            return result;
        }

        private static float AxisField(Rect rect, string axis, float value)
        {
            GUI.Label(new Rect(rect.x, rect.y, 13, rect.height), axis, EditorStyles.miniLabel);
            rect.xMin += 13;
            return EditorGUI.FloatField(rect, value);
        }

        private static Vector2 Direction(KeyCode key) => key switch
        {
            KeyCode.LeftArrow => Vector2.left, KeyCode.RightArrow => Vector2.right,
            KeyCode.UpArrow => Vector2.up, KeyCode.DownArrow => Vector2.down, _ => Vector2.zero
        };

        private static void Paint(Rect plot, InspectorDisplay spec, Vector2 value, bool focused)
        {
            EditorGUI.DrawRect(plot, ConfigFormPalette.SummaryCell);
            for (int i = 1; i < 8; i++)
                EditorGUI.DrawRect(new Rect(plot.x + plot.width * i / 8, plot.y, 1, plot.height), ConfigFormPalette.Grid);
            for (int i = 1; i < 4; i++)
                EditorGUI.DrawRect(new Rect(plot.x, plot.y + plot.height * i / 4, plot.width, 1), ConfigFormPalette.Grid);

            var origin = ToPixel(plot, Vector2.zero, spec);
            if (spec.minimum <= 0 && spec.maximum >= 0)
                EditorGUI.DrawRect(new Rect(origin.x, plot.y, 1, plot.height), ConfigFormPalette.Divider);
            if (spec.minimumY <= 0 && spec.maximumY >= 0)
                EditorGUI.DrawRect(new Rect(plot.x, origin.y, plot.width, 1), ConfigFormPalette.Divider);
            var cursor = ToPixel(plot, value, spec);
            Color ink = GUI.enabled ? spec.Ink : Color.Lerp(spec.Ink, ConfigFormPalette.Grid, .5f);
            var fill = ink;
            fill.a = .18f;
            EditorGUI.DrawRect(Rect.MinMaxRect(Mathf.Min(origin.x, cursor.x), Mathf.Min(origin.y, cursor.y),
                Mathf.Max(origin.x, cursor.x), Mathf.Max(origin.y, cursor.y)), fill);
            EditorGUI.DrawRect(new Rect(cursor.x, plot.y, 1, plot.height), ink);
            EditorGUI.DrawRect(new Rect(plot.x, cursor.y, plot.width, 1), ink);
            Handles.BeginGUI();
            var oldColor = Handles.color;
            try
            {
                Handles.color = ConfigFormPalette.ChartBody;
                Handles.DrawSolidDisc(cursor, Vector3.forward, 6.5f);
                Handles.color = ink;
                Handles.DrawSolidDisc(cursor, Vector3.forward, 4.5f);
            }
            finally { Handles.color = oldColor; Handles.EndGUI(); }
            if (focused) EditorGUI.DrawRect(new Rect(plot.x, plot.yMax, plot.width, 1), ink);
            string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            var foot = new Rect(plot.x, plot.yMax + 6, plot.width, 16);
            GUI.Label(foot, $"X  {F(spec.minimum)} … {F(spec.maximum)}     Y  {F(spec.minimumY)} … {F(spec.maximumY)}   {spec.unit}", EditorStyles.miniLabel);
        }
    }
}
