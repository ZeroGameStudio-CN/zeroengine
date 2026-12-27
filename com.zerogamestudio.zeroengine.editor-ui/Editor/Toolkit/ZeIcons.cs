using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>Vector icon catalog rendered via Painter2D (DPI-independent, zero bitmap dependencies).</summary>
    public enum ZeIconType
    {
        None = 0,
        Sliders,
        Search,
        Close,
        ChevronRight,
        ChevronDown,
        Compare,
        Info,
        Success,
        Warning,
        Error,
        Plus,
        Undo,
        Layers,
        Sparkles,
        Filter,
        ShapeDiamond,
        ShapeTriangle,
        ShapeCircle,
        ShapeSquare,
        Star,
        StarFilled,
        Refresh,
        SidebarCollapse,
        SidebarExpand,
        ExternalLink,
        Clock,
        Folder,
        Database,
        Activity
    }

    /// <summary>
    /// Crisp Painter2D vector icon that automatically inherits USS <c>color</c>.
    /// </summary>
    public sealed class ZeIcon : VisualElement
    {
        private ZeIconType _icon;

        public ZeIconType Icon
        {
            get => _icon;
            set
            {
                if (_icon == value) return;
                _icon = value;
                MarkDirtyRepaint();
            }
        }

        public ZeIcon(ZeIconType icon = ZeIconType.Sliders, float size = 16f)
        {
            _icon = icon;
            pickingMode = PickingMode.Ignore;
            style.width = size;
            style.height = size;
            style.flexShrink = 0;
            generateVisualContent += OnGenerateVisualContent;
        }

        private void OnGenerateVisualContent(MeshGenerationContext ctx)
        {
            if (_icon == ZeIconType.None) return;

            Rect rect = contentRect;
            float size = Mathf.Min(rect.width, rect.height);
            if (size <= 1f) return;

            var p = ctx.painter2D;
            Color ink = resolvedStyle.color;
            if (ink.a <= 0.001f) ink = EditorUiPalette.IconFallback;

            float ox = rect.x + (rect.width - size) * 0.5f;
            float oy = rect.y + (rect.height - size) * 0.5f;
            float s = size / 24f;

            p.strokeColor = ink;
            p.fillColor = ink;
            p.lineCap = LineCap.Round;
            p.lineJoin = LineJoin.Round;

            Vector2 Pt(float x, float y) => new(ox + x * s, oy + y * s);

            void Line(float x1, float y1, float x2, float y2, float w = 1.9f)
            {
                p.lineWidth = w * s;
                p.BeginPath();
                p.MoveTo(Pt(x1, y1));
                p.LineTo(Pt(x2, y2));
                p.Stroke();
            }

            void Circle(float cx, float cy, float r, bool fill, float w = 1.8f)
            {
                p.lineWidth = w * s;
                p.BeginPath();
                p.Arc(Pt(cx, cy), r * s, Angle.Degrees(0f), Angle.Degrees(360f));
                p.ClosePath();
                if (fill) p.Fill();
                else p.Stroke();
            }

            switch (_icon)
            {
                case ZeIconType.Sliders:
                    Line(3, 6, 21, 6, 1.7f);
                    Circle(9, 6, 2.3f, true);
                    Line(3, 12, 21, 12, 1.7f);
                    Circle(16, 12, 2.3f, true);
                    Line(3, 18, 21, 18, 1.7f);
                    Circle(11, 18, 2.3f, true);
                    break;

                case ZeIconType.Search:
                    Circle(10.5f, 10.5f, 6.2f, false, 2.0f);
                    Line(15.2f, 15.2f, 20.5f, 20.5f, 2.2f);
                    break;

                case ZeIconType.Close:
                    Line(6, 6, 18, 18, 2.1f);
                    Line(18, 6, 6, 18, 2.1f);
                    break;

                case ZeIconType.ChevronRight:
                    p.lineWidth = 2.1f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(9, 6));
                    p.LineTo(Pt(15, 12));
                    p.LineTo(Pt(9, 18));
                    p.Stroke();
                    break;

                case ZeIconType.ChevronDown:
                    p.lineWidth = 2.1f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(6, 9));
                    p.LineTo(Pt(12, 15));
                    p.LineTo(Pt(18, 9));
                    p.Stroke();
                    break;

                case ZeIconType.Compare:
                    Line(4, 8, 19, 8, 1.9f);
                    Line(15.5f, 4.5f, 19.5f, 8f, 1.9f);
                    Line(15.5f, 11.5f, 19.5f, 8f, 1.9f);
                    Line(5, 16, 20, 16, 1.9f);
                    Line(8.5f, 12.5f, 4.5f, 16f, 1.9f);
                    Line(8.5f, 19.5f, 4.5f, 16f, 1.9f);
                    break;

                case ZeIconType.Info:
                    Circle(12, 12, 9f, false, 1.8f);
                    Circle(12, 8, 1.1f, true);
                    Line(12, 11.5f, 12, 16.8f, 2.0f);
                    break;

                case ZeIconType.Success:
                    Circle(12, 12, 9f, false, 1.8f);
                    p.lineWidth = 2.1f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(8, 12.2f));
                    p.LineTo(Pt(10.8f, 15f));
                    p.LineTo(Pt(16.5f, 9.2f));
                    p.Stroke();
                    break;

                case ZeIconType.Warning:
                    p.lineWidth = 1.9f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12, 3.5f));
                    p.LineTo(Pt(21, 19.5f));
                    p.LineTo(Pt(3, 19.5f));
                    p.ClosePath();
                    p.Stroke();
                    Line(12, 9.5f, 12, 14f, 2.0f);
                    Circle(12, 16.8f, 1.05f, true);
                    break;

                case ZeIconType.Error:
                    Circle(12, 12, 9f, false, 1.8f);
                    Line(8.5f, 8.5f, 15.5f, 15.5f, 2.0f);
                    Line(15.5f, 8.5f, 8.5f, 15.5f, 2.0f);
                    break;

                case ZeIconType.Plus:
                    Line(12, 5, 12, 19, 2.1f);
                    Line(5, 12, 19, 12, 2.1f);
                    break;

                case ZeIconType.Undo:
                    p.lineWidth = 2.0f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(9, 5.5f));
                    p.LineTo(Pt(4.5f, 9.5f));
                    p.LineTo(Pt(9, 13.5f));
                    p.Stroke();
                    p.BeginPath();
                    p.MoveTo(Pt(5.5f, 9.5f));
                    p.LineTo(Pt(14.5f, 9.5f));
                    p.Arc(Pt(14.5f, 14f), 4.5f * s, Angle.Degrees(-90f), Angle.Degrees(90f));
                    p.LineTo(Pt(10, 18.5f));
                    p.Stroke();
                    break;

                case ZeIconType.Layers:
                    p.lineWidth = 1.8f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12, 4));
                    p.LineTo(Pt(21, 8.5f));
                    p.LineTo(Pt(12, 13));
                    p.LineTo(Pt(3, 8.5f));
                    p.ClosePath();
                    p.Stroke();
                    p.BeginPath();
                    p.MoveTo(Pt(3, 13));
                    p.LineTo(Pt(12, 17.5f));
                    p.LineTo(Pt(21, 13));
                    p.Stroke();
                    p.BeginPath();
                    p.MoveTo(Pt(3, 17));
                    p.LineTo(Pt(12, 21.5f));
                    p.LineTo(Pt(21, 17));
                    p.Stroke();
                    break;

                case ZeIconType.Sparkles:
                    p.lineWidth = 1.7f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12, 3));
                    p.LineTo(Pt(14.2f, 9.8f));
                    p.LineTo(Pt(21, 12));
                    p.LineTo(Pt(14.2f, 14.2f));
                    p.LineTo(Pt(12, 21));
                    p.LineTo(Pt(9.8f, 14.2f));
                    p.LineTo(Pt(3, 12));
                    p.LineTo(Pt(9.8f, 9.8f));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case ZeIconType.Filter:
                    p.lineWidth = 1.9f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(3.5f, 5));
                    p.LineTo(Pt(20.5f, 5));
                    p.LineTo(Pt(14, 12.5f));
                    p.LineTo(Pt(14, 18.5f));
                    p.LineTo(Pt(10, 20.5f));
                    p.LineTo(Pt(10, 12.5f));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case ZeIconType.ShapeDiamond:
                    p.lineWidth = 1.85f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12, 4.2f));
                    p.LineTo(Pt(19.8f, 12));
                    p.LineTo(Pt(12, 19.8f));
                    p.LineTo(Pt(4.2f, 12));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case ZeIconType.ShapeTriangle:
                    p.lineWidth = 1.85f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12, 4.5f));
                    p.LineTo(Pt(19.8f, 18.6f));
                    p.LineTo(Pt(4.2f, 18.6f));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case ZeIconType.ShapeCircle:
                    Circle(12, 12, 7.2f, false, 1.85f);
                    break;

                case ZeIconType.ShapeSquare:
                    p.lineWidth = 1.85f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(5.5f, 5.5f));
                    p.LineTo(Pt(18.5f, 5.5f));
                    p.LineTo(Pt(18.5f, 18.5f));
                    p.LineTo(Pt(5.5f, 18.5f));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case ZeIconType.Star:
                case ZeIconType.StarFilled:
                    p.lineWidth = 1.75f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12f, 3.2f));
                    p.LineTo(Pt(14.7f, 8.7f));
                    p.LineTo(Pt(20.8f, 9.6f));
                    p.LineTo(Pt(16.4f, 13.9f));
                    p.LineTo(Pt(17.4f, 20.0f));
                    p.LineTo(Pt(12f, 17.1f));
                    p.LineTo(Pt(6.6f, 20.0f));
                    p.LineTo(Pt(7.6f, 13.9f));
                    p.LineTo(Pt(3.2f, 9.6f));
                    p.LineTo(Pt(9.3f, 8.7f));
                    p.ClosePath();
                    if (_icon == ZeIconType.StarFilled) p.Fill();
                    p.Stroke();
                    break;

                case ZeIconType.Refresh:
                    p.lineWidth = 1.9f * s;
                    p.BeginPath();
                    p.Arc(Pt(12f, 12f), 7.4f * s, Angle.Degrees(-35f), Angle.Degrees(255f));
                    p.Stroke();
                    p.BeginPath();
                    p.MoveTo(Pt(16.2f, 4.4f));
                    p.LineTo(Pt(19.2f, 7.8f));
                    p.LineTo(Pt(14.8f, 8.5f));
                    p.Stroke();
                    break;

                case ZeIconType.SidebarCollapse:
                case ZeIconType.SidebarExpand:
                    p.lineWidth = 1.8f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(4.5f, 5f));
                    p.LineTo(Pt(19.5f, 5f));
                    p.LineTo(Pt(19.5f, 19f));
                    p.LineTo(Pt(4.5f, 19f));
                    p.ClosePath();
                    p.Stroke();
                    Line(9.5f, 5f, 9.5f, 19f, 1.6f);
                    p.lineWidth = 1.85f * s;
                    p.BeginPath();
                    if (_icon == ZeIconType.SidebarCollapse)
                    {
                        p.MoveTo(Pt(15.6f, 9.2f));
                        p.LineTo(Pt(12.6f, 12f));
                        p.LineTo(Pt(15.6f, 14.8f));
                    }
                    else
                    {
                        p.MoveTo(Pt(12.8f, 9.2f));
                        p.LineTo(Pt(15.8f, 12f));
                        p.LineTo(Pt(12.8f, 14.8f));
                    }
                    p.Stroke();
                    break;

                case ZeIconType.ExternalLink:
                    p.lineWidth = 1.85f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(14f, 5f));
                    p.LineTo(Pt(19f, 5f));
                    p.LineTo(Pt(19f, 10f));
                    p.Stroke();
                    Line(11f, 13f, 19f, 5f, 1.85f);
                    p.BeginPath();
                    p.MoveTo(Pt(18f, 13.5f));
                    p.LineTo(Pt(18f, 18.5f));
                    p.LineTo(Pt(5.5f, 18.5f));
                    p.LineTo(Pt(5.5f, 6f));
                    p.LineTo(Pt(10.5f, 6f));
                    p.Stroke();
                    break;

                case ZeIconType.Clock:
                    Circle(12f, 12f, 8.2f, false, 1.85f);
                    p.lineWidth = 1.85f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(12f, 7.2f));
                    p.LineTo(Pt(12f, 12.2f));
                    p.LineTo(Pt(15.8f, 14.2f));
                    p.Stroke();
                    break;

                case ZeIconType.Folder:
                    p.lineWidth = 1.8f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(3.8f, 6.5f));
                    p.LineTo(Pt(9.8f, 6.5f));
                    p.LineTo(Pt(11.8f, 8.8f));
                    p.LineTo(Pt(20.2f, 8.8f));
                    p.LineTo(Pt(20.2f, 18.2f));
                    p.LineTo(Pt(3.8f, 18.2f));
                    p.ClosePath();
                    p.Stroke();
                    break;

                case ZeIconType.Database:
                    p.lineWidth = 1.75f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(5.5f, 7.2f));
                    p.LineTo(Pt(12f, 4.6f));
                    p.LineTo(Pt(18.5f, 7.2f));
                    p.LineTo(Pt(12f, 9.8f));
                    p.ClosePath();
                    p.Stroke();
                    Line(5.5f, 7.2f, 5.5f, 16.8f, 1.75f);
                    Line(18.5f, 7.2f, 18.5f, 16.8f, 1.75f);
                    p.BeginPath();
                    p.MoveTo(Pt(5.5f, 12f));
                    p.LineTo(Pt(12f, 14.5f));
                    p.LineTo(Pt(18.5f, 12f));
                    p.Stroke();
                    p.BeginPath();
                    p.MoveTo(Pt(5.5f, 16.8f));
                    p.LineTo(Pt(12f, 19.3f));
                    p.LineTo(Pt(18.5f, 16.8f));
                    p.Stroke();
                    break;

                case ZeIconType.Activity:
                    p.lineWidth = 1.9f * s;
                    p.BeginPath();
                    p.MoveTo(Pt(3.5f, 12.5f));
                    p.LineTo(Pt(7.5f, 12.5f));
                    p.LineTo(Pt(10.2f, 6.5f));
                    p.LineTo(Pt(13.8f, 17.8f));
                    p.LineTo(Pt(16.5f, 12.5f));
                    p.LineTo(Pt(20.5f, 12.5f));
                    p.Stroke();
                    break;
            }
        }
    }
}
