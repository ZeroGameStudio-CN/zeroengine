using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    public static class InspectorChoiceGrid
    {
        private const float CellHeight = 27f;
        private const float Gap = 4f;

        internal readonly struct Layout
        {
            internal readonly int Columns, Rows, VisibleRows;
            internal bool Scrolls => Rows > VisibleRows;
            internal float Height => Extent(VisibleRows);
            internal float FullHeight => Extent(Rows);

            internal Layout(int count, float width, float minimumCell, int rowLimit, float scrollbar)
            {
                int ColumnsFor(float w) => Mathf.Clamp(Mathf.FloorToInt((Mathf.Max(0, w) + Gap) / (Mathf.Max(1, minimumCell) + Gap)), 1, 4);
                int columns = ColumnsFor(width);
                int rows = count > 0 ? 1 + (count - 1) / columns : 0;
                if (rowLimit > 0 && rows > rowLimit)
                {
                    columns = ColumnsFor(width - scrollbar);
                    rows = 1 + (count - 1) / columns;
                }
                Columns = Math.Min(columns, Math.Max(1, count));
                Rows = rows;
                VisibleRows = rowLimit > 0 ? Math.Min(rowLimit, rows) : rows;
            }

            private static float Extent(int rows) => rows == 0 ? 0 : rows * CellHeight + (rows - 1) * Gap;
        }

        // State is local to this control in this GUI view. A locked second Inspector has its own scroll position.
        private sealed class GridState
        {
            public float measuredWidth;
            public float layoutWidth;
            public Vector2 scroll;
            public string filter;
        }

        public static int DrawSelection(IReadOnlyList<GUIContent> options, int selected, string controlGroup)
            => Draw(options, selected, controlGroup, null, 0, false);

        /// <summary>Returns the pressed option, or -1. The host owns adding the item and its Undo transaction.</summary>
        public static int DrawAddButtons(IReadOnlyList<GUIContent> options, string controlGroup, string filter, int maxRows = 4)
            => Draw(options, -1, controlGroup, filter, Mathf.Max(1, maxRows), true);

        /// <summary>
        /// Draws a single compact IMGUI action trigger that opens the pure UI Toolkit
        /// <see cref="ZeTypePickerPopup"/> (fuzzy search, Chinese aliases, categories and keyboard nav).
        /// Ideal for Odin/custom editors replacing hand-rolled IMGUI component add lists.
        /// </summary>
        public static bool DrawTypePickerButton(
            string label,
            IReadOnlyList<ZePickerOption> options,
            Action<ZePickerOption> onSelected,
            string placeholder = "搜索类型、中文别名或缩写…",
            float popupWidth = 340f,
            float popupHeight = 380f)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var rect = EditorGUILayout.GetControlRect(false, 26f);
            bool enabled = GUI.enabled && options.Count > 0;
            using (new EditorGUI.DisabledScope(!enabled))
            {
                bool clicked = Cell(rect, new GUIContent(string.IsNullOrEmpty(label) ? "添加组件…" : label),
                    "ze-picker-" + (label ?? string.Empty), current: false, adding: true);
                if (clicked)
                {
                    var screenRect = new Rect(GUIUtility.GUIToScreenPoint(rect.position), rect.size);
                    ZeTypePickerPopup.OpenDropdown(screenRect, options, onSelected, placeholder, popupWidth, popupHeight);
                    GUIUtility.ExitGUI();
                    return true;
                }
            }
            return false;
        }

        private static int Draw(IReadOnlyList<GUIContent> options, int selected, string controlGroup, string filter, int rowLimit, bool adding)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (controlGroup == null) throw new ArgumentNullException(nameof(controlGroup));
            if (options.Count == 0) return adding ? -1 : selected;
            int id = GUIUtility.GetControlID(controlGroup.GetHashCode(), FocusType.Passive);
            var state = (GridState)GUIUtility.GetStateObject(typeof(GridState), id);
            if (state.filter != filter) { state.scroll = Vector2.zero; state.filter = filter; }
            if (Event.current.type == EventType.Layout || state.layoutWidth <= 0)
            {
                float view = Mathf.Max(1, EditorGUIUtility.currentViewWidth);
                state.layoutWidth = state.measuredWidth > 0 ? Mathf.Min(state.measuredWidth, view) : Mathf.Max(1, view - 42f);
            }
            float minimum = 93f;
            foreach (var option in options)
                minimum = Mathf.Max(minimum, Mathf.Min(212f, EditorStyles.label.CalcSize(option).x + 34f));
            float scrollbar = Mathf.Max(15, GUI.skin.verticalScrollbar.fixedWidth + GUI.skin.verticalScrollbar.margin.horizontal);
            var layout = new Layout(options.Count, state.layoutWidth, minimum, rowLimit, scrollbar);
            var bounds = EditorGUILayout.GetControlRect(false, layout.Height);
            if (Event.current.type == EventType.Repaint && bounds.width > 1) state.measuredWidth = bounds.width;
            var area = bounds;
            if (layout.Scrolls)
            {
                area = new Rect(0, 0, Mathf.Max(1, bounds.width - scrollbar), layout.FullHeight);
                state.scroll.y = Mathf.Clamp(state.scroll.y, 0, layout.FullHeight - layout.Height);
                state.scroll = GUI.BeginScrollView(bounds, state.scroll, area, false, true);
            }
            else state.scroll = Vector2.zero;
            int result = adding ? -1 : selected;
            try
            {
                float width = Mathf.Max(1, (area.width - (layout.Columns - 1) * Gap) / layout.Columns);
                for (int i = 0; i < options.Count; i++)
                {
                    var cell = new Rect(area.x + i % layout.Columns * (width + Gap),
                        area.y + i / layout.Columns * (CellHeight + Gap), width, CellHeight);
                    if (Cell(cell,options[i],controlGroup + i,!adding && selected == i,adding)) result = i;
                }
            }
            finally { if (layout.Scrolls) GUI.EndScrollView(); }
            return result;
        }

        private static bool Cell(Rect rect, GUIContent option, string key, bool current, bool adding)
        {
            Color tone = ConfigFormPalette.WindowInk;
            GUI.SetNextControlName(key);
            string tooltip = adding ? "添加 " + (string.IsNullOrEmpty(option.tooltip) ? option.text : option.tooltip) : option.tooltip;
            bool clicked = GUI.Button(rect, new GUIContent("",tooltip), GUIStyle.none);
            if (Event.current.type != EventType.Repaint) return clicked;
            bool hover = rect.Contains(Event.current.mousePosition);
            var edge = current || GUI.GetNameOfFocusedControl() == key || (adding && hover) ? tone : ConfigFormPalette.Divider;
            InspectorSection.Fill(rect,edge,4);
            var inner = new Rect(rect.x+1,rect.y+1,rect.width-2,rect.height-2);
            InspectorSection.Fill(inner,current ? Color.Lerp(InspectorSection.Surface,tone,.22f) :
                hover ? InspectorSection.Alternate : InspectorSection.Surface,3);
            var marker = new Rect(rect.x+7,rect.center.y-5,10,10);
            if (adding)
            {
                var tile = new Rect(marker.center.x-8, marker.center.y-8, 16, 16);
                InspectorSection.Fill(tile, Color.Lerp(InspectorSection.Surface, tone, hover ? .34f : .18f), 3);
                InspectorSection.Fill(new Rect(marker.x, marker.center.y-1, 10, 2), tone);
                InspectorSection.Fill(new Rect(marker.center.x-1, marker.y, 2, 10), tone);
            }
            else
            {
                InspectorSection.Fill(marker,current ? tone : ConfigFormPalette.Divider,5);
                if (current)
                {
                    using var stroke = new Handles.DrawingScope(InspectorSection.Surface);
                    Handles.DrawAAPolyLine(1.7f,new Vector3(marker.x+2,marker.y+5),new Vector3(marker.x+4,marker.y+7),new Vector3(marker.x+8,marker.y+3));
                }
                else InspectorSection.Fill(new Rect(marker.x+1,marker.y+1,8,8),InspectorSection.Surface,4);
            }
            InspectorSection.Text(new Rect(marker.xMax+6,rect.y,Mathf.Max(0,rect.xMax-marker.xMax-9),rect.height),
                option,12,current,current ? tone : InspectorSection.Ink);
            return clicked;
        }
    }
}
