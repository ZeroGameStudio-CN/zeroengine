using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal enum InspectorWidgetFlow { Inline, Stacked, SeparateScale, Menu }

    // Geometry is in Unity points. Hosts supply the width of the actual property, including narrow workbench panes.
    internal readonly struct InspectorWidgetRow
    {
        private const float Inset = 4f, Gap = 6f, Line = 19f;
        internal readonly InspectorWidgetFlow Flow;
        internal readonly float Height;
        private readonly float captionWidth, numberWidth, unitWidth;
        private readonly bool inlineNumber;

        internal InspectorWidgetRow(InspectorWidget kind, float availableWidth, float caption, float options,
            float unit, float minimumLegend, float maximumLegend)
        {
            inlineNumber = kind == InspectorWidget.Meter || kind == InspectorWidget.Interval;
            float inner = Mathf.Max(1, availableWidth - 2 * Inset);
            captionWidth = Mathf.Max(caption + 4, Mathf.Clamp(inner * .28f, 64, 116));
            numberWidth = kind == InspectorWidget.Interval ? 108f : 62f;
            unitWidth = unit > 0 ? unit + 3f : 0;
            float needed = kind == InspectorWidget.Segments ? options :
                numberWidth + unitWidth + minimumLegend + maximumLegend + 76f + Gap;
            bool fitsInline = inner >= captionWidth + Gap + needed;
            if (kind == InspectorWidget.Meter && inner < 285) fitsInline = false;
            Flow = fitsInline ? InspectorWidgetFlow.Inline :
                inner >= needed ? InspectorWidgetFlow.Stacked :
                kind == InspectorWidget.Segments ? InspectorWidgetFlow.Menu : InspectorWidgetFlow.SeparateScale;
            Height = kind == InspectorWidget.Switch ? 22f : kind == InspectorWidget.Position ? InspectorPositionPad.PanelHeight :
                Flow == InspectorWidgetFlow.Inline ? 26f : Flow == InspectorWidgetFlow.SeparateScale ? 65f : 46f;
        }

        private static Rect Inner(Rect box, float y) =>
            new(box.x + Inset, y, Mathf.Max(1, box.width - 2 * Inset), Line);

        internal Rect Caption(Rect box)
        {
            var rect = Inner(box, Flow == InspectorWidgetFlow.Inline ? box.center.y - Line / 2 : box.y + 2);
            if (Flow == InspectorWidgetFlow.Inline) rect.width = Mathf.Min(captionWidth, rect.width);
            else if (Flow == InspectorWidgetFlow.Stacked && CanShareCaption(box))
                rect.xMax = Number(box).xMin - Gap;
            return rect;
        }

        private bool CanShareCaption(Rect box) => inlineNumber &&
            box.width - Inset * 2 >= captionWidth + Gap + numberWidth + unitWidth;

        internal Rect Controls(Rect box)
        {
            var rect = Inner(box, Flow == InspectorWidgetFlow.Inline ? box.center.y - Line / 2 : box.yMax - Line - 3);
            if (Flow == InspectorWidgetFlow.Inline) rect.xMin = Mathf.Min(rect.xMax, rect.x + captionWidth + Gap);
            return rect;
        }

        internal Rect Number(Rect box)
        {
            var rect = Controls(box);
            if (Flow == InspectorWidgetFlow.Stacked && CanShareCaption(box)) rect.y = box.y + 2;
            rect.xMax -= Mathf.Min(rect.width * .3f, unitWidth);
            rect.xMin = Mathf.Max(rect.xMin, rect.xMax - numberWidth);
            return rect;
        }

        internal Rect Unit(Rect box)
        {
            var rect = Controls(box);
            var number = Number(box);
            rect.xMin = number.xMax;
            rect.y = number.y;
            return rect;
        }

        internal Rect Scale(Rect box)
        {
            if (Flow == InspectorWidgetFlow.SeparateScale) return Inner(box, box.y + 23);
            var rect = Controls(box);
            if (Flow == InspectorWidgetFlow.Stacked && CanShareCaption(box)) return rect;
            rect.xMax = Mathf.Max(rect.xMin, Number(box).xMin - Gap);
            return rect;
        }
    }
}
