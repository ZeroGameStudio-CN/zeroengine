using System;
using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    // Shared presentation. The host owns the serialized property, callbacks and Undo.
    internal sealed class InspectorWidgetGUI
    {
        private sealed class RowState
        {
            internal float Width;
            internal InspectorWidgetRow Row;
        }

        private readonly InspectorDisplay display;
        private readonly Type valueType;
        private readonly string[] names;
        private readonly GUIContent[] options;
        private readonly float[] optionWidths;
        private readonly GUIContent unit, minimum, maximum;
        private float optionsWidth, minimumWidth, maximumWidth;
        private GUIStyle measuredStyle;

        internal InspectorWidgetGUI(InspectorDisplay display, Type valueType, string[] enumNames, string[] captions)
        {
            this.display = display;
            this.valueType = valueType;
            names = enumNames;
            var labels = valueType == typeof(bool) ? new[] { "关", "开" } : captions ?? Array.Empty<string>();
            options = Array.ConvertAll(labels, text => new GUIContent(text, text));
            optionWidths = new float[options.Length];
            unit = new GUIContent(display.unit ?? "");
            minimum = Bound(display.minimum);
            maximum = Bound(display.maximum);
        }

        private static GUIContent Bound(float value) => new(value.ToString("G4", CultureInfo.InvariantCulture),
            value.ToString("R", CultureInfo.InvariantCulture));

        internal float MinimumHeight => display.widget switch
        {
            InspectorWidget.Switch => 22f, InspectorWidget.Position => InspectorPositionPad.PanelHeight, _ => 26f
        };

        internal Rect Allocate(GUIContent label, float widthHint, out InspectorWidgetRow row)
        {
            if (display.widget is InspectorWidget.Switch or InspectorWidget.Position)
            {
                row = default;
                return EditorGUILayout.GetControlRect(false, MinimumHeight);
            }
            var state = (RowState)GUIUtility.GetStateObject(typeof(RowState), GUIUtility.GetControlID(FocusType.Passive));
            if (Event.current.type == EventType.Layout || state.Row.Height <= 0)
            {
                var style = EditorStyles.miniBoldLabel;
                if (measuredStyle != style)
                {
                    optionsWidth = 0;
                    for (int i = 0; i < options.Length; i++)
                    {
                        optionWidths[i] = Mathf.Max(24, Mathf.Ceil(style.CalcSize(options[i]).x) + 12);
                        optionsWidth += optionWidths[i];
                    }
                    minimumWidth = EditorStyles.miniLabel.CalcSize(minimum).x + 4;
                    maximumWidth = EditorStyles.miniLabel.CalcSize(maximum).x + 4;
                    measuredStyle = style;
                }
                float view = Mathf.Max(1, EditorGUIUtility.currentViewWidth - 30);
                float width = widthHint > 1 ? widthHint : state.Width > 1 ? Mathf.Min(view, state.Width) : view;
                state.Row = new InspectorWidgetRow(display.widget, width, EditorStyles.label.CalcSize(label ?? GUIContent.none).x,
                    optionsWidth, unit.text.Length == 0 ? 0 : EditorStyles.miniLabel.CalcSize(unit).x, minimumWidth, maximumWidth);
            }
            row = state.Row;
            var rect = EditorGUILayout.GetControlRect(false, row.Height);
            if (Event.current.type == EventType.Repaint && rect.width > 1) state.Width = rect.width;
            return rect;
        }

        internal bool Draw(Rect box, InspectorWidgetRow row, GUIContent label, object value, out object edited)
        {
            switch (display.widget)
            {
                case InspectorWidget.Switch:
                    edited = DrawSwitch(box, label, display.Ink, (bool)value);
                    break;
                case InspectorWidget.Position:
                    if (Event.current.type == EventType.Repaint)
                    {
                        InspectorSection.Fill(box, ConfigFormPalette.ChartBody, 3);
                        EditorGUI.DrawRect(new Rect(box.x, box.y, 2, box.height), display.Ink);
                    }
                    edited = InspectorPositionPad.Draw(box, label, display, (Vector2)value);
                    break;
                default:
                    GUI.Label(row.Caption(box), label, EditorStyles.label);
                    edited = display.widget switch
                    {
                        InspectorWidget.Segments => DrawSegments(row.Controls(box), row.Flow, value),
                        InspectorWidget.Interval => DrawInterval(box, row, (Vector2)value),
                        _ => DrawMeter(box, row, value)
                    };
                    break;
            }
            return !Equals(value, edited);
        }

        internal static bool DrawSwitch(Rect rect, GUIContent label, Color ink, bool value)
        {
            bool next = GUI.Toggle(rect, value, new GUIContent("", label.tooltip), GUIStyle.none);
            if (Event.current.type != EventType.Repaint) return next;
            var pill = new Rect(rect.xMax - 45, rect.center.y - 8.5f, 42, 17);
            InspectorSection.Text(new Rect(rect.x + 2, rect.y, Mathf.Max(1, pill.x - rect.x - 7), rect.height),
                label, 12, false, InspectorSection.Ink);
            InspectorSection.Fill(pill, value ? ink : ConfigFormPalette.PreviewEdge, 8);
            InspectorSection.Fill(new Rect(pill.x+1, pill.y+1, pill.width-2, pill.height-2),
                value ? Color.Lerp(InspectorSection.Surface, ink, .34f) : InspectorSection.Surface, 7);
            var dot = new Rect(value ? pill.xMax-14 : pill.x+3, pill.center.y-5.5f, 11, 11);
            InspectorSection.Fill(dot, value ? ink : InspectorSection.Muted, 6);
            var state = new Rect(value ? pill.x+2 : dot.xMax+1, pill.y, 24, pill.height);
            InspectorSection.Text(state, value ? On : Off, 10, value,
                value ? InspectorSection.Ink : InspectorSection.Muted, TextAnchor.MiddleCenter);
            return next;
        }

        private static readonly GUIContent On = new("开"), Off = new("关");

        private object DrawSegments(Rect rect, InspectorWidgetFlow flow, object value)
        {
            bool boolean = valueType == typeof(bool);
            int selected = boolean ? ((bool)value ? 1 : 0) : Array.IndexOf(names, Enum.GetName(valueType, value));
            int next = selected;
            if (flow == InspectorWidgetFlow.Menu) next = EditorGUI.Popup(rect, selected, options);
            else
            {
                float x = rect.x;
                float spare = Mathf.Max(0, rect.width - optionsWidth) / options.Length;
                for (int i = 0; i < options.Length; i++)
                {
                    float width = i == options.Length-1 ? rect.xMax-x : Mathf.Min(rect.xMax-x, optionWidths[i]+spare);
                    var cell = new Rect(x, rect.y, Mathf.Max(0, width-1), rect.height);
                    if (GUI.Button(cell, new GUIContent("", options[i].tooltip), GUIStyle.none)) next = i;
                    if (Event.current.type == EventType.Repaint)
                    {
                        bool active = i == selected;
                        Color ground = cell.Contains(Event.current.mousePosition) ? InspectorSection.Alternate : InspectorSection.Surface;
                        InspectorSection.Fill(cell, active ? display.Ink : ground, 2);
                        var labelColor = EditorGUIUtility.isProSkin ? InspectorSection.Surface : Color.white;
                        InspectorSection.Text(cell, options[i], 11, active, active ? labelColor : InspectorSection.Muted, TextAnchor.MiddleCenter);
                    }
                    x += width;
                }
            }
            if (next == selected || next < 0 || next >= options.Length) return value;
            GUI.changed = true;
            return boolean ? (object)(next == 1) : Enum.Parse(valueType, names[next]);
        }

        private object DrawMeter(Rect box, InspectorWidgetRow row, object value)
        {
            var numeric = row.Number(box);
            EditorGUI.BeginChangeCheck();
            object typed = valueType == typeof(int) ? (object)EditorGUI.IntField(numeric, (int)value) : EditorGUI.FloatField(numeric, (float)value);
            object result = EditorGUI.EndChangeCheck() ? typed : value;
            DrawUnit(row.Unit(box));
            var rail = Scale(row.Scale(box));
            float initial = Mathf.Clamp(Convert.ToSingle(value, CultureInfo.InvariantCulture), display.minimum, display.maximum);
            EditorGUI.BeginChangeCheck();
            float moved = GUI.HorizontalSlider(rail, initial, display.minimum, display.maximum, GUIStyle.none, GUIStyle.none);
            if (EditorGUI.EndChangeCheck()) result = valueType == typeof(int)
                ? (object)(int)Math.Clamp(Math.Round((double)moved), int.MinValue, int.MaxValue) : moved;
            DrawTrack(rail, display.minimum, initial, false);
            return result;
        }

        private object DrawInterval(Rect box, InspectorWidgetRow row, Vector2 value)
        {
            var numeric = row.Number(box);
            var left = new Rect(numeric.x, numeric.y, Mathf.Max(1, (numeric.width-12)/2), numeric.height);
            var right = new Rect(left.xMax+12, left.y, left.width, left.height);
            var edited = new Vector2(EditorGUI.FloatField(left, value.x), EditorGUI.FloatField(right, value.y));
            GUI.Label(new Rect(left.xMax+2, left.y, 10, left.height), "–", EditorStyles.miniLabel);
            DrawUnit(row.Unit(box));
            var rail = Scale(row.Scale(box));
            float low = Mathf.Clamp(Mathf.Min(value.x, value.y), display.minimum, display.maximum);
            float high = Mathf.Clamp(Mathf.Max(value.x, value.y), display.minimum, display.maximum);
            EditorGUI.BeginChangeCheck();
            EditorGUI.MinMaxSlider(rail, ref low, ref high, display.minimum, display.maximum);
            if (EditorGUI.EndChangeCheck()) edited = new Vector2(low, high);
            DrawTrack(rail, low, high, true);
            return edited;
        }

        private void DrawUnit(Rect rect)
        {
            if (unit.text.Length > 0) GUI.Label(rect, unit, EditorStyles.miniLabel);
        }

        private Rect Scale(Rect rect)
        {
            float left = Mathf.Min(minimumWidth, rect.width * .23f), right = Mathf.Min(maximumWidth, rect.width * .23f);
            if (Event.current.type == EventType.Repaint)
            {
                InspectorSection.Text(new Rect(rect.x, rect.y, left, rect.height), minimum, 10, false, InspectorSection.Muted, TextAnchor.MiddleLeft);
                InspectorSection.Text(new Rect(rect.xMax-right, rect.y, right, rect.height), maximum, 10, false, InspectorSection.Muted, TextAnchor.MiddleRight);
            }
            rect.xMin += left;
            rect.xMax -= right;
            return rect;
        }

        private void DrawTrack(Rect rect, float low, float high, bool interval)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (interval) InspectorSection.Fill(rect, InspectorSection.Row, 2);
            var track = new Rect(rect.x+3, rect.center.y-6, Mathf.Max(1,rect.width-6), 12);
            InspectorSection.Fill(track, Color.Lerp(InspectorSection.Surface, display.Ink, .15f), 3);
            float start = track.x + Mathf.InverseLerp(display.minimum, display.maximum, low)*track.width;
            float end = track.x + Mathf.InverseLerp(display.minimum, display.maximum, high)*track.width;
            InspectorSection.Fill(new Rect(start, track.y, end-start, track.height), display.Ink, 3);
            if (interval) Handle(start);
            Handle(end);

            void Handle(float x)
            {
                var handle = new Rect(x-3f, track.center.y-8, 6, 16);
                InspectorSection.Fill(handle, InspectorSection.Ink, 2);
                InspectorSection.Fill(new Rect(x-.5f, handle.y+3, 1, 10), InspectorSection.Surface);
            }
        }
    }
}
