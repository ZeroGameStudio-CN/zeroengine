using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Pure UI Toolkit Painter2D 2D coordinate pad for Vector2 offsets, aim bias, or recoil vectors.
    /// Defaults to isotropic aspect-locked plotting (<see cref="PreserveAspectRatio"/> = true) so
    /// spatial angles render without distortion, and implements <see cref="IZeEditableControl{T}"/>.
    /// </summary>
    public sealed class ZePad2D : VisualElement, IZeEditableControl<Vector2>
    {
        private readonly VisualElement _canvas;
        private readonly FloatField _xField;
        private readonly FloatField _yField;
        private readonly Vector2 _min;
        private readonly Vector2 _max;
        private Vector2 _value;
        private bool _dragging;
        private int _dragPointerId = -1;
        private Vector2 _dragStartValue;

        public event Action<Vector2> EditStarted;
        public event Action<Vector2> ValueChanged;
        public event Action<Vector2> ValueCommitted;
        public event Action<Vector2> EditCancelled;

        public bool IsEditing => _dragging;
        public bool PreserveAspectRatio { get; set; }

        public Vector2 Value
        {
            get => _value;
            set => ApplyValue(value, notifyChange: true, commit: false);
        }

        public ZePad2D(
            string label,
            Vector2? min = null,
            Vector2? max = null,
            Vector2? initialValue = null,
            string unit = null,
            bool preserveAspectRatio = true)
        {
            _min = min ?? new Vector2(-1f, -1f);
            _max = max ?? new Vector2(1f, 1f);
            if (_max.x <= _min.x) _max.x = _min.x + 1f;
            if (_max.y <= _min.y) _max.y = _min.y + 1f;
            _value = initialValue ?? Vector2.zero;
            PreserveAspectRatio = preserveAspectRatio;

            AddToClassList("ze-pad2d");

            var header = new VisualElement();
            header.AddToClassList("ze-pad2d__header");

            var title = new Label(label ?? "2D 坐标") { enableRichText = false };
            title.AddToClassList("ze-pad2d__title");
            header.Add(title);

            var coords = new VisualElement();
            coords.AddToClassList("ze-pad2d__coords");

            var xLbl = new Label("X") { enableRichText = false };
            xLbl.AddToClassList("ze-pad2d__axis-label");
            coords.Add(xLbl);

            _xField = new FloatField { value = _value.x, isDelayed = true };
            _xField.AddToClassList("ze-slider-numeric");
            _xField.style.width = 56;
            _xField.RegisterValueChangedCallback(evt => CommitDiscrete(new Vector2(evt.newValue, _value.y)));
            coords.Add(_xField);

            var yLbl = new Label("Y") { enableRichText = false };
            yLbl.AddToClassList("ze-pad2d__axis-label");
            coords.Add(yLbl);

            _yField = new FloatField { value = _value.y, isDelayed = true };
            _yField.AddToClassList("ze-slider-numeric");
            _yField.style.width = 56;
            _yField.RegisterValueChangedCallback(evt => CommitDiscrete(new Vector2(_value.x, evt.newValue)));
            coords.Add(_yField);

            header.Add(coords);
            Add(header);

            _canvas = new VisualElement { focusable = true };
            _canvas.AddToClassList("ze-pad2d__canvas");
            _canvas.generateVisualContent += OnPaintCanvas;
            _canvas.RegisterCallback<PointerDownEvent>(OnPointerDown);
            _canvas.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            _canvas.RegisterCallback<PointerUpEvent>(OnPointerUp);
            _canvas.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
            _canvas.RegisterCallback<KeyDownEvent>(OnKeyDown);
            Add(_canvas);

            var footer = new VisualElement();
            footer.AddToClassList("ze-pad2d__footer");
            string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            string aspectTag = preserveAspectRatio ? " · 等比例 1:1" : " · 自由比例";
            footer.Add(new Label($"X [{F(_min.x)}, {F(_max.x)}]  Y [{F(_min.y)}, {F(_max.y)}]" +
                (string.IsNullOrEmpty(unit) ? string.Empty : $" {unit}") + aspectTag) { enableRichText = false });
            footer.Add(new Label("方向键微调 · Shift 10× · Esc 取消") { enableRichText = false });
            Add(footer);

            RegisterCallback<DetachFromPanelEvent>(_ => CancelActiveDrag());
        }

        public void SetValueWithoutNotify(Vector2 value) => ApplyValue(value, notifyChange: false, commit: false);

        public void SetValue(Vector2 value, bool notify = true) => ApplyValue(value, notifyChange: notify, commit: false);

        public bool CancelActiveDrag()
        {
            if (!_dragging) return false;
            _dragging = false;
            if (_dragPointerId >= 0 && _canvas.HasPointerCapture(_dragPointerId))
                _canvas.ReleasePointer(_dragPointerId);
            _dragPointerId = -1;

            bool changedBack = _value != _dragStartValue;
            _value = _dragStartValue;
            SyncFields();
            if (changedBack) ValueChanged?.Invoke(_value);
            EditCancelled?.Invoke(_value);
            return true;
        }

        /// <summary>Computes the effective plot rect inside <paramref name="canvasRect"/> respecting <see cref="PreserveAspectRatio"/>.</summary>
        public Rect ResolvePlotRect(Rect canvasRect)
        {
            const float pad = 6f;
            float availW = Mathf.Max(4f, canvasRect.width - pad * 2f);
            float availH = Mathf.Max(4f, canvasRect.height - pad * 2f);
            if (!PreserveAspectRatio)
                return new Rect(canvasRect.x + pad, canvasRect.y + pad, availW, availH);

            float domainAspect = (_max.x - _min.x) / Mathf.Max(0.0001f, _max.y - _min.y);
            float w = availW;
            float h = w / domainAspect;
            if (h > availH)
            {
                h = availH;
                w = h * domainAspect;
            }
            float x = canvasRect.x + (canvasRect.width - w) * 0.5f;
            float y = canvasRect.y + (canvasRect.height - h) * 0.5f;
            return new Rect(x, y, w, h);
        }

        public Vector2 PixelToValue(Vector2 localPixel, Rect canvasRect)
        {
            Rect plot = ResolvePlotRect(canvasRect);
            float tx = Mathf.Clamp01(Mathf.InverseLerp(plot.xMin, plot.xMax, localPixel.x));
            float ty = Mathf.Clamp01(Mathf.InverseLerp(plot.yMax, plot.yMin, localPixel.y));
            return new Vector2(Mathf.Lerp(_min.x, _max.x, tx), Mathf.Lerp(_min.y, _max.y, ty));
        }

        public Vector2 ValueToPixel(Vector2 value, Rect canvasRect)
        {
            Rect plot = ResolvePlotRect(canvasRect);
            float tx = Mathf.Clamp01(Mathf.InverseLerp(_min.x, _max.x, value.x));
            float ty = Mathf.Clamp01(Mathf.InverseLerp(_min.y, _max.y, value.y));
            return new Vector2(Mathf.Lerp(plot.xMin, plot.xMax, tx), Mathf.Lerp(plot.yMax, plot.yMin, ty));
        }

        private void CommitDiscrete(Vector2 candidate)
        {
            if (float.IsNaN(candidate.x) || float.IsInfinity(candidate.x)) candidate.x = 0f;
            if (float.IsNaN(candidate.y) || float.IsInfinity(candidate.y)) candidate.y = 0f;
            if (_value == candidate)
            {
                SyncFields();
                return;
            }
            EditStarted?.Invoke(_value);
            ApplyValue(candidate, notifyChange: true, commit: true);
        }

        private void ApplyValue(Vector2 value, bool notifyChange, bool commit)
        {
            if (float.IsNaN(value.x) || float.IsInfinity(value.x)) value.x = 0f;
            if (float.IsNaN(value.y) || float.IsInfinity(value.y)) value.y = 0f;
            if (_value == value)
            {
                SyncFields();
                return;
            }
            _value = value;
            SyncFields();
            if (notifyChange) ValueChanged?.Invoke(_value);
            if (commit) ValueCommitted?.Invoke(_value);
        }

        private void SyncFields()
        {
            _xField.SetValueWithoutNotify(_value.x);
            _yField.SetValueWithoutNotify(_value.y);
            _canvas.MarkDirtyRepaint();
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            _canvas.Focus();
            _dragging = true;
            _dragPointerId = evt.pointerId;
            _dragStartValue = _value;
            _canvas.CapturePointer(evt.pointerId);
            EditStarted?.Invoke(_dragStartValue);
            ApplyValue(PixelToValue(evt.localPosition, _canvas.contentRect), notifyChange: true, commit: false);
            evt.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (!_dragging || evt.pointerId != _dragPointerId) return;
            ApplyValue(PixelToValue(evt.localPosition, _canvas.contentRect), notifyChange: true, commit: false);
            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (!_dragging || evt.pointerId != _dragPointerId) return;
            _dragging = false;
            _dragPointerId = -1;
            if (_canvas.HasPointerCapture(evt.pointerId))
                _canvas.ReleasePointer(evt.pointerId);
            _canvas.MarkDirtyRepaint();
            if (_value != _dragStartValue)
                ValueCommitted?.Invoke(_value);
            evt.StopPropagation();
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (!_dragging) return;
            _dragging = false;
            _dragPointerId = -1;
            _canvas.MarkDirtyRepaint();
            if (_value != _dragStartValue)
                ValueCommitted?.Invoke(_value);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape && CancelActiveDrag())
            {
                evt.StopPropagation();
                return;
            }
            if (_dragging) return;

            Vector2 dir = evt.keyCode switch
            {
                KeyCode.LeftArrow => Vector2.left,
                KeyCode.RightArrow => Vector2.right,
                KeyCode.UpArrow => Vector2.up,
                KeyCode.DownArrow => Vector2.down,
                _ => Vector2.zero
            };
            if (dir == Vector2.zero) return;

            float step = evt.shiftKey ? 0.1f : 0.01f;
            var next = new Vector2(
                Mathf.Clamp(_value.x + dir.x * step * (_max.x - _min.x), _min.x, _max.x),
                Mathf.Clamp(_value.y + dir.y * step * (_max.y - _min.y), _min.y, _max.y));
            CommitDiscrete(next);
            evt.StopPropagation();
        }

        private void OnPaintCanvas(MeshGenerationContext ctx)
        {
            Rect canvasRect = _canvas.contentRect;
            if (canvasRect.width <= 12f || canvasRect.height <= 12f) return;

            Rect plot = ResolvePlotRect(canvasRect);
            var p = ctx.painter2D;
            var pal = ZeTheme.GetPalette(_canvas);

            // Distinct elevated frame for the active isotropic plot plane
            p.fillColor = pal.Surface;
            p.strokeColor = pal.AxisLine;
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(plot.xMin, plot.yMin));
            p.LineTo(new Vector2(plot.xMax, plot.yMin));
            p.LineTo(new Vector2(plot.xMax, plot.yMax));
            p.LineTo(new Vector2(plot.xMin, plot.yMax));
            p.ClosePath();
            p.Fill();
            p.Stroke();

            // 4x4 grid inside plot
            p.strokeColor = pal.GridLine;
            p.lineWidth = 1f;
            for (int i = 1; i < 4; i++)
            {
                float gx = plot.x + plot.width * i / 4f;
                p.BeginPath();
                p.MoveTo(new Vector2(gx, plot.yMin));
                p.LineTo(new Vector2(gx, plot.yMax));
                p.Stroke();

                float gy = plot.y + plot.height * i / 4f;
                p.BeginPath();
                p.MoveTo(new Vector2(plot.xMin, gy));
                p.LineTo(new Vector2(plot.xMax, gy));
                p.Stroke();
            }

            // Origin axes
            Vector2 origin = ValueToPixel(Vector2.zero, canvasRect);
            p.strokeColor = pal.AxisLine;
            p.lineWidth = 1.2f;
            if (_min.x <= 0f && _max.x >= 0f)
            {
                p.BeginPath();
                p.MoveTo(new Vector2(origin.x, plot.yMin));
                p.LineTo(new Vector2(origin.x, plot.yMax));
                p.Stroke();
            }
            if (_min.y <= 0f && _max.y >= 0f)
            {
                p.BeginPath();
                p.MoveTo(new Vector2(plot.xMin, origin.y));
                p.LineTo(new Vector2(plot.xMax, origin.y));
                p.Stroke();
            }

            Vector2 cursor = ValueToPixel(_value, canvasRect);

            // Quadrant tint box
            Color fill = pal.Accent;
            fill.a = 0.16f;
            p.fillColor = fill;
            float x0 = Mathf.Min(origin.x, cursor.x);
            float y0 = Mathf.Min(origin.y, cursor.y);
            float x1 = Mathf.Max(origin.x, cursor.x);
            float y1 = Mathf.Max(origin.y, cursor.y);
            p.BeginPath();
            p.MoveTo(new Vector2(x0, y0));
            p.LineTo(new Vector2(x1, y0));
            p.LineTo(new Vector2(x1, y1));
            p.LineTo(new Vector2(x0, y1));
            p.ClosePath();
            p.Fill();

            // Crosshair + direction vector
            Color cross = pal.AccentText;
            cross.a = 0.45f;
            p.strokeColor = cross;
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(cursor.x, plot.yMin));
            p.LineTo(new Vector2(cursor.x, plot.yMax));
            p.MoveTo(new Vector2(plot.xMin, cursor.y));
            p.LineTo(new Vector2(plot.xMax, cursor.y));
            p.Stroke();

            p.strokeColor = pal.Accent;
            p.lineWidth = 2f;
            p.BeginPath();
            p.MoveTo(origin);
            p.LineTo(cursor);
            p.Stroke();

            Color halo = pal.Accent;
            halo.a = _dragging ? 0.30f : 0.18f;
            p.fillColor = halo;
            p.BeginPath();
            p.Arc(cursor, _dragging ? 10.5f : 8.5f, Angle.Degrees(0f), Angle.Degrees(360f));
            p.ClosePath();
            p.Fill();

            p.fillColor = pal.ThumbFill;
            p.strokeColor = _dragging ? pal.Accent : pal.ThumbBorder;
            p.lineWidth = 1.8f;
            p.BeginPath();
            p.Arc(cursor, 5.2f, Angle.Degrees(0f), Angle.Degrees(360f));
            p.ClosePath();
            p.Fill();
            p.Stroke();
        }
    }
}
