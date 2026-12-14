using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Commercial-grade pure UI Toolkit meter slider pairing a Painter2D vector track,
    /// synced exact numeric input, optional unit label, keyboard arrows, and full
    /// <see cref="IZeEditableControl{T}"/> transaction semantics (1 Undo step per drag, Esc cancel).
    /// </summary>
    public sealed class ZeMeterSlider : VisualElement, IZeEditableControl<float>
    {
        public const float StackedThresholdWidth = 320f;

        private readonly VisualElement _track;
        private readonly FloatField _numericField;

        private float _value;
        private float _min;
        private float _max;
        private readonly bool _wholeNumbers;
        private bool _clampNumericInput;
        private bool _dragging;
        private int _dragPointerId = -1;
        private float _dragStartValue;
        private bool _hovering;

        public event Action<float> EditStarted;
        public event Action<float> ValueChanged;
        public event Action<float> ValueCommitted;
        public event Action<float> EditCancelled;

        public bool IsEditing => _dragging;

        public float Value
        {
            get => _value;
            set => ApplyValue(Normalize(value, fromTrack: false), notifyChange: true, commit: false);
        }

        public float Min
        {
            get => _min;
            set
            {
                _min = value;
                if (_max < _min) _max = _min;
                _track.MarkDirtyRepaint();
            }
        }

        public float Max
        {
            get => _max;
            set
            {
                _max = value;
                if (_min > _max) _min = _max;
                _track.MarkDirtyRepaint();
            }
        }

        public bool ClampNumericInput
        {
            get => _clampNumericInput;
            set => _clampNumericInput = value;
        }

        public ZeMeterSlider(
            string label,
            float min = 0f,
            float max = 1f,
            float initialValue = 0f,
            string unit = null,
            bool wholeNumbers = false,
            bool clampNumericInput = false)
        {
            _min = min;
            _max = max < min ? min : max;
            _wholeNumbers = wholeNumbers;
            _clampNumericInput = clampNumericInput;
            _value = Normalize(initialValue, fromTrack: false);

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

            _track = new VisualElement { focusable = true };
            _track.AddToClassList("ze-slider-track");
            _track.generateVisualContent += OnPaintTrack;
            _track.RegisterCallback<PointerDownEvent>(OnPointerDown);
            _track.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            _track.RegisterCallback<PointerUpEvent>(OnPointerUp);
            _track.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
            _track.RegisterCallback<PointerEnterEvent>(_ => { _hovering = true; _track.MarkDirtyRepaint(); });
            _track.RegisterCallback<PointerLeaveEvent>(_ => { _hovering = false; _track.MarkDirtyRepaint(); });
            _track.RegisterCallback<KeyDownEvent>(OnKeyDown);
            control.Add(_track);

            _numericField = new FloatField { value = _value, isDelayed = true };
            _numericField.AddToClassList("ze-slider-numeric");
            _numericField.RegisterValueChangedCallback(evt =>
            {
                float normalized = Normalize(evt.newValue, fromTrack: false);
                if (ValuesEqual(_value, normalized))
                {
                    _numericField.SetValueWithoutNotify(_value);
                    return;
                }
                EditStarted?.Invoke(_value);
                ApplyValue(normalized, notifyChange: true, commit: true);
            });
            control.Add(_numericField);

            if (!string.IsNullOrEmpty(unit))
            {
                var unitLabel = new Label(unit) { enableRichText = false };
                unitLabel.AddToClassList("ze-slider-unit");
                control.Add(unitLabel);
            }

            Add(control);

            RegisterCallback<DetachFromPanelEvent>(_ => CancelActiveDrag());
        }

        public void SetValueWithoutNotify(float value) => ApplyValue(Normalize(value, fromTrack: false), notifyChange: false, commit: false);

        public void SetValue(float value, bool notify = true) => ApplyValue(Normalize(value, fromTrack: false), notifyChange: notify, commit: false);

        /// <summary>Programmatic drag begin helper (also used for deterministic transaction testing).</summary>
        public void BeginExternalDrag()
        {
            if (_dragging) return;
            _dragging = true;
            _dragStartValue = _value;
            EditStarted?.Invoke(_dragStartValue);
            _track.MarkDirtyRepaint();
        }

        /// <summary>Programmatic drag preview helper.</summary>
        public void UpdateExternalDrag(float previewValue)
        {
            if (!_dragging) BeginExternalDrag();
            ApplyValue(Normalize(previewValue, fromTrack: true), notifyChange: true, commit: false);
        }

        /// <summary>Programmatic drag commit helper.</summary>
        public void EndExternalDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            _dragPointerId = -1;
            _track.MarkDirtyRepaint();
            if (!ValuesEqual(_value, _dragStartValue))
                ValueCommitted?.Invoke(_value);
        }

        public bool CancelActiveDrag()
        {
            if (!_dragging) return false;
            _dragging = false;
            if (_dragPointerId >= 0 && _track.HasPointerCapture(_dragPointerId))
                _track.ReleasePointer(_dragPointerId);
            _dragPointerId = -1;

            bool changedBack = !ValuesEqual(_value, _dragStartValue);
            _value = _dragStartValue;
            _numericField.SetValueWithoutNotify(_value);
            _track.MarkDirtyRepaint();
            if (changedBack) ValueChanged?.Invoke(_value);
            EditCancelled?.Invoke(_value);
            return true;
        }

        private void ApplyValue(float normalized, bool notifyChange, bool commit)
        {
            if (ValuesEqual(_value, normalized))
            {
                _numericField.SetValueWithoutNotify(_value);
                _track.MarkDirtyRepaint();
                return;
            }
            _value = normalized;
            _numericField.SetValueWithoutNotify(_value);
            _track.MarkDirtyRepaint();
            if (notifyChange) ValueChanged?.Invoke(_value);
            if (commit) ValueCommitted?.Invoke(_value);
        }

        private static bool ValuesEqual(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

        private float Normalize(float raw, bool fromTrack)
        {
            if (float.IsNaN(raw) || float.IsInfinity(raw)) raw = _min;
            if (fromTrack || _clampNumericInput) raw = Mathf.Clamp(raw, _min, _max);
            if (_wholeNumbers) raw = Mathf.Round(raw);
            return raw;
        }

        private float PixelToValue(float localX)
        {
            float pad = 7f;
            float span = Mathf.Max(1f, _track.contentRect.width - pad * 2f);
            float t = Mathf.Clamp01((localX - pad) / span);
            return Normalize(Mathf.Lerp(_min, _max, t), fromTrack: true);
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;
            _track.Focus();
            _dragging = true;
            _dragPointerId = evt.pointerId;
            _dragStartValue = _value;
            _track.CapturePointer(evt.pointerId);
            EditStarted?.Invoke(_dragStartValue);
            ApplyValue(PixelToValue(evt.localPosition.x), notifyChange: true, commit: false);
            evt.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (!_dragging || evt.pointerId != _dragPointerId) return;
            ApplyValue(PixelToValue(evt.localPosition.x), notifyChange: true, commit: false);
            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (!_dragging || evt.pointerId != _dragPointerId) return;
            _dragging = false;
            _dragPointerId = -1;
            if (_track.HasPointerCapture(evt.pointerId))
                _track.ReleasePointer(evt.pointerId);
            _track.MarkDirtyRepaint();
            if (!ValuesEqual(_value, _dragStartValue))
                ValueCommitted?.Invoke(_value);
            evt.StopPropagation();
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (!_dragging) return;
            // Unexpected focus steal / window interruption: finalize cleanly if changed, otherwise stop cleanly.
            _dragging = false;
            _dragPointerId = -1;
            _track.MarkDirtyRepaint();
            if (!ValuesEqual(_value, _dragStartValue))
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

            float delta = 0f;
            if (evt.keyCode == KeyCode.LeftArrow || evt.keyCode == KeyCode.DownArrow) delta = -1f;
            else if (evt.keyCode == KeyCode.RightArrow || evt.keyCode == KeyCode.UpArrow) delta = 1f;
            if (delta == 0f) return;

            float span = Mathf.Max(0.0001f, _max - _min);
            float step = _wholeNumbers ? (evt.shiftKey ? 10f : 1f) : span * (evt.shiftKey ? 0.1f : 0.01f);
            float next = Normalize(_value + delta * step, fromTrack: true);
            if (!ValuesEqual(_value, next))
            {
                EditStarted?.Invoke(_value);
                ApplyValue(next, notifyChange: true, commit: true);
            }
            evt.StopPropagation();
        }

        private void OnPaintTrack(MeshGenerationContext ctx)
        {
            Rect r = _track.contentRect;
            if (r.width <= 12f || r.height <= 4f) return;

            var p = ctx.painter2D;
            float pad = 7f;
            float trackW = Mathf.Max(1f, r.width - pad * 2f);
            float cy = r.height * 0.5f;
            float trackH = 5f;
            float t = _max > _min ? Mathf.Clamp01((_value - _min) / (_max - _min)) : 0f;
            float knobX = pad + trackW * t;
            bool outOfRange = _value < _min || _value > _max;

            var pal = ZeTheme.GetPalette(_track);
            Color accent = outOfRange ? pal.Warning : pal.Accent;
            if (!enabledInHierarchy) accent.a *= 0.45f;

            p.strokeColor = pal.Track;
            p.lineWidth = trackH;
            p.lineCap = LineCap.Round;
            p.BeginPath();
            p.MoveTo(new Vector2(pad, cy));
            p.LineTo(new Vector2(pad + trackW, cy));
            p.Stroke();

            if (knobX > pad + 0.5f)
            {
                p.strokeColor = accent;
                p.lineWidth = trackH;
                p.BeginPath();
                p.MoveTo(new Vector2(pad, cy));
                p.LineTo(new Vector2(knobX, cy));
                p.Stroke();
            }

            if (_dragging || _hovering)
            {
                var halo = accent;
                halo.a = _dragging ? 0.30f : 0.18f;
                p.fillColor = halo;
                p.BeginPath();
                p.Arc(new Vector2(knobX, cy), _dragging ? 9.5f : 8.5f, Angle.Degrees(0f), Angle.Degrees(360f));
                p.ClosePath();
                p.Fill();
            }

            float radius = _dragging ? 6.4f : 5.8f;
            p.fillColor = pal.ThumbFill;
            p.strokeColor = _dragging || outOfRange ? accent : pal.ThumbBorder;
            p.lineWidth = _dragging || outOfRange ? 1.8f : 1.3f;
            p.BeginPath();
            p.Arc(new Vector2(knobX, cy), radius, Angle.Degrees(0f), Angle.Degrees(360f));
            p.ClosePath();
            p.Fill();
            p.Stroke();
        }
    }
}
