using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Dual-handle interval slider (Vector2 min..max) rendered via Painter2D with full
    /// <see cref="IZeEditableControl{T}"/> transaction semantics and container-scoped responsiveness.
    /// </summary>
    public sealed class ZeRangeSlider : VisualElement, IZeEditableControl<Vector2>
    {
        public const float StackedThresholdWidth = 380f;

        private enum DragTarget { None, Low, High, Span }

        private readonly VisualElement _track;
        private readonly FloatField _lowField;
        private readonly FloatField _highField;
        private Vector2 _value;
        private readonly float _minLimit;
        private readonly float _maxLimit;
        private DragTarget _dragTarget;
        private int _dragPointerId = -1;
        private Vector2 _dragStartValue;
        private float _dragStartCursorValue;

        public event Action<Vector2> EditStarted;
        public event Action<Vector2> ValueChanged;
        public event Action<Vector2> ValueCommitted;
        public event Action<Vector2> EditCancelled;

        public bool IsEditing => _dragTarget != DragTarget.None;

        public Vector2 Value
        {
            get => _value;
            set => ApplyValue(value, notifyChange: true, commit: false);
        }

        public ZeRangeSlider(
            string label,
            float minLimit = 0f,
            float maxLimit = 100f,
            Vector2? initialValue = null,
            string unit = null)
        {
            _minLimit = minLimit;
            _maxLimit = maxLimit < minLimit ? minLimit : maxLimit;
            Vector2 start = initialValue ?? new Vector2(_minLimit, _maxLimit);
            _value = Normalize(start, clamp: false);

            AddToClassList("ze-field");
            ZeTheme.AttachContainerScope(this, StackedThresholdWidth, "ze-field--stacked");

            if (!string.IsNullOrEmpty(label))
            {
                var labelElement = new Label(label) { enableRichText = false };
                labelElement.AddToClassList("ze-field__label");
                Add(labelElement);
            }

            var control = new VisualElement();
            control.AddToClassList("ze-field__control");

            _lowField = new FloatField { value = _value.x, isDelayed = true };
            _lowField.AddToClassList("ze-slider-numeric");
            _lowField.style.width = 52;
            _lowField.RegisterValueChangedCallback(evt =>
            {
                float lo = evt.newValue;
                float hi = Mathf.Max(lo, _value.y);
                CommitDiscrete(new Vector2(lo, hi));
            });
            control.Add(_lowField);

            var sep = new Label("–") { enableRichText = false };
            sep.AddToClassList("ze-slider-sep");
            control.Add(sep);

            _highField = new FloatField { value = _value.y, isDelayed = true };
            _highField.AddToClassList("ze-slider-numeric");
            _highField.style.width = 52;
            _highField.style.marginRight = 8;
            _highField.RegisterValueChangedCallback(evt =>
            {
                float hi = evt.newValue;
                float lo = Mathf.Min(_value.x, hi);
                CommitDiscrete(new Vector2(lo, hi));
            });
            control.Add(_highField);

            _track = new VisualElement { focusable = true };
            _track.AddToClassList("ze-slider-track");
            _track.style.marginRight = 0;
            _track.generateVisualContent += OnPaintTrack;
            _track.RegisterCallback<PointerDownEvent>(OnPointerDown);
            _track.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            _track.RegisterCallback<PointerUpEvent>(OnPointerUp);
            _track.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
            _track.RegisterCallback<KeyDownEvent>(OnKeyDown);
            control.Add(_track);

            if (!string.IsNullOrEmpty(unit))
            {
                var unitLabel = new Label(unit) { enableRichText = false };
                unitLabel.AddToClassList("ze-slider-unit");
                control.Add(unitLabel);
            }

            Add(control);
            RegisterCallback<DetachFromPanelEvent>(_ => CancelActiveDrag());
        }

        public void SetValueWithoutNotify(Vector2 value) => ApplyValue(value, notifyChange: false, commit: false);

        public void SetValue(Vector2 value, bool notify = true) => ApplyValue(value, notifyChange: notify, commit: false);

        public bool CancelActiveDrag()
        {
            if (_dragTarget == DragTarget.None) return false;
            _dragTarget = DragTarget.None;
            if (_dragPointerId >= 0 && _track.HasPointerCapture(_dragPointerId))
                _track.ReleasePointer(_dragPointerId);
            _dragPointerId = -1;

            bool changedBack = _value != _dragStartValue;
            _value = _dragStartValue;
            SyncFields();
            if (changedBack) ValueChanged?.Invoke(_value);
            EditCancelled?.Invoke(_value);
            return true;
        }

        private void CommitDiscrete(Vector2 candidate)
        {
            Vector2 normalized = Normalize(candidate, clamp: false);
            if (_value == normalized)
            {
                SyncFields();
                return;
            }
            EditStarted?.Invoke(_value);
            ApplyValue(normalized, notifyChange: true, commit: true);
        }

        private void ApplyValue(Vector2 value, bool notifyChange, bool commit)
        {
            Vector2 normalized = Normalize(value, clamp: false);
            if (_value == normalized)
            {
                SyncFields();
                return;
            }
            _value = normalized;
            SyncFields();
            if (notifyChange) ValueChanged?.Invoke(_value);
            if (commit) ValueCommitted?.Invoke(_value);
        }

        private Vector2 Normalize(Vector2 raw, bool clamp)
        {
            float a = float.IsNaN(raw.x) || float.IsInfinity(raw.x) ? _minLimit : raw.x;
            float b = float.IsNaN(raw.y) || float.IsInfinity(raw.y) ? _maxLimit : raw.y;
            if (a > b) (a, b) = (b, a);
            if (clamp)
            {
                a = Mathf.Clamp(a, _minLimit, _maxLimit);
                b = Mathf.Clamp(b, _minLimit, _maxLimit);
            }
            return new Vector2(a, b);
        }

        private void SyncFields()
        {
            _lowField.SetValueWithoutNotify(_value.x);
            _highField.SetValueWithoutNotify(_value.y);
            _track.MarkDirtyRepaint();
        }

        private float ValueToPixel(float val)
        {
            float pad = 7f;
            float trackW = Mathf.Max(1f, _track.contentRect.width - pad * 2f);
            float t = _maxLimit > _minLimit ? Mathf.Clamp01((val - _minLimit) / (_maxLimit - _minLimit)) : 0f;
            return pad + trackW * t;
        }

        private float PixelToValue(float localX)
        {
            float pad = 7f;
            float trackW = Mathf.Max(1f, _track.contentRect.width - pad * 2f);
            float t = Mathf.Clamp01((localX - pad) / trackW);
            return Mathf.Lerp(_minLimit, _maxLimit, t);
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            _track.Focus();
            float x = evt.localPosition.x;
            float loPx = ValueToPixel(_value.x);
            float hiPx = ValueToPixel(_value.y);

            if (x > loPx + 7f && x < hiPx - 7f)
                _dragTarget = DragTarget.Span;
            else if (Mathf.Abs(x - loPx) <= Mathf.Abs(x - hiPx))
                _dragTarget = DragTarget.Low;
            else
                _dragTarget = DragTarget.High;

            _dragPointerId = evt.pointerId;
            _dragStartValue = _value;
            _dragStartCursorValue = PixelToValue(x);
            _track.CapturePointer(evt.pointerId);
            EditStarted?.Invoke(_dragStartValue);

            if (_dragTarget != DragTarget.Span)
                ApplyDrag(x);
            evt.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (_dragTarget == DragTarget.None || evt.pointerId != _dragPointerId) return;
            ApplyDrag(evt.localPosition.x);
            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (_dragTarget == DragTarget.None || evt.pointerId != _dragPointerId) return;
            _dragTarget = DragTarget.None;
            _dragPointerId = -1;
            if (_track.HasPointerCapture(evt.pointerId))
                _track.ReleasePointer(evt.pointerId);
            _track.MarkDirtyRepaint();
            if (_value != _dragStartValue)
                ValueCommitted?.Invoke(_value);
            evt.StopPropagation();
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (_dragTarget == DragTarget.None) return;
            _dragTarget = DragTarget.None;
            _dragPointerId = -1;
            _track.MarkDirtyRepaint();
            if (_value != _dragStartValue)
                ValueCommitted?.Invoke(_value);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape && CancelActiveDrag())
                evt.StopPropagation();
        }

        private void ApplyDrag(float localX)
        {
            float cursor = PixelToValue(localX);
            switch (_dragTarget)
            {
                case DragTarget.Low:
                    ApplyValue(new Vector2(Mathf.Min(cursor, _value.y), _value.y), notifyChange: true, commit: false);
                    break;
                case DragTarget.High:
                    ApplyValue(new Vector2(_value.x, Mathf.Max(cursor, _value.x)), notifyChange: true, commit: false);
                    break;
                case DragTarget.Span:
                    float span = _dragStartValue.y - _dragStartValue.x;
                    float delta = cursor - _dragStartCursorValue;
                    float lo = Mathf.Clamp(_dragStartValue.x + delta, _minLimit, Mathf.Max(_minLimit, _maxLimit - span));
                    ApplyValue(new Vector2(lo, lo + span), notifyChange: true, commit: false);
                    break;
            }
        }

        private void OnPaintTrack(MeshGenerationContext ctx)
        {
            Rect r = _track.contentRect;
            if (r.width <= 14f || r.height <= 4f) return;

            var p = ctx.painter2D;
            float pad = 7f;
            float cy = r.height * 0.5f;
            float loPx = ValueToPixel(_value.x);
            float hiPx = ValueToPixel(_value.y);

            var pal = ZeTheme.GetPalette(_track);

            p.strokeColor = pal.Track;
            p.lineWidth = 5f;
            p.lineCap = LineCap.Round;
            p.BeginPath();
            p.MoveTo(new Vector2(pad, cy));
            p.LineTo(new Vector2(r.width - pad, cy));
            p.Stroke();

            p.strokeColor = pal.Accent;
            p.lineWidth = 6f;
            p.BeginPath();
            p.MoveTo(new Vector2(loPx, cy));
            p.LineTo(new Vector2(Mathf.Max(loPx + 1f, hiPx), cy));
            p.Stroke();

            DrawHandle(loPx, _dragTarget == DragTarget.Low);
            DrawHandle(hiPx, _dragTarget == DragTarget.High);

            void DrawHandle(float cx, bool active)
            {
                p.fillColor = pal.ThumbFill;
                p.strokeColor = active ? pal.Accent : pal.ThumbBorder;
                p.lineWidth = active ? 1.8f : 1.3f;
                p.BeginPath();
                p.Arc(new Vector2(cx, cy), active ? 6.2f : 5.4f, Angle.Degrees(0f), Angle.Degrees(360f));
                p.ClosePath();
                p.Fill();
                p.Stroke();
            }
        }
    }
}
