#if ZE_MULTIPLAYER_HAS_UI
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using ZeroEngine.Multiplayer.Presence;

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Zero-InputSystem fallback pointer sampler supporting legacy mouse/touch input (with multi-finger cancel and
    /// focus/pause Hide) plus EventSystem gamepad-focus screen-center sampling for consoles and controllers.
    /// </summary>
    public sealed class LegacyPointerInputSampler : IPointerInputSampler
    {
        private readonly EventSystem _eventSystemOverride;
#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
        private int _activeTouchFingerId = -1;
        private bool _touchWasVisible;
#endif
        private bool _hasFocus = true;
        private bool _isPaused;
        private bool _pendingHideEmission;
        private PointerInputSourceKind _lastActiveSource = PointerInputSourceKind.Mouse;

        public LegacyPointerInputSampler(EventSystem eventSystem = null)
        {
            _eventSystemOverride = eventSystem;
        }

        /// <summary>Optional deterministic test hook overriding live hardware sampling.</summary>
        public Func<PointerInputSample?> SampleOverride { get; set; }

        public bool IsAvailable => true;

        public void NotifyApplicationFocus(bool hasFocus)
        {
            _hasFocus = hasFocus;
            if (!hasFocus)
            {
#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
                _activeTouchFingerId = -1;
                _touchWasVisible = false;
#endif
                _pendingHideEmission = true;
            }
        }

        public void NotifyApplicationPause(bool paused)
        {
            _isPaused = paused;
            if (paused)
            {
#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
                _activeTouchFingerId = -1;
                _touchWasVisible = false;
#endif
                _pendingHideEmission = true;
            }
        }

        public bool TrySample(out PointerInputSample sample)
        {
            if (_pendingHideEmission)
            {
                _pendingHideEmission = false;
                sample = PointerInputSample.Hidden(_lastActiveSource);
                return true;
            }

            if (!_hasFocus || _isPaused)
            {
                sample = default(PointerInputSample);
                return false;
            }

            Func<PointerInputSample?> custom = SampleOverride;
            if (custom != null)
            {
                PointerInputSample? overrideSample = custom();
                if (overrideSample.HasValue)
                {
                    sample = overrideSample.Value;
                    _lastActiveSource = sample.SourceKind;
                    return true;
                }

                sample = default(PointerInputSample);
                return false;
            }

#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
            if (TrySampleLegacyTouch(out sample))
            {
                _lastActiveSource = sample.SourceKind;
                return true;
            }

            if (TrySampleLegacyMouse(out sample))
            {
                _lastActiveSource = sample.SourceKind;
                return true;
            }
#endif

            if (TrySampleEventSystemFocus(_eventSystemOverride != null ? _eventSystemOverride : EventSystem.current, out sample))
            {
                _lastActiveSource = sample.SourceKind;
                return true;
            }

            sample = default(PointerInputSample);
            return false;
        }

        internal static bool TrySampleEventSystemFocus(EventSystem eventSystem, out PointerInputSample sample)
        {
            sample = default(PointerInputSample);
            if (eventSystem == null)
            {
                return false;
            }

            GameObject selected = eventSystem.currentSelectedGameObject;
            if (selected == null || !selected.activeInHierarchy)
            {
                return false;
            }

            RectTransform rect = selected.transform as RectTransform;
            if (rect == null)
            {
                return false;
            }

            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;
            Vector3 worldCenter = rect.TransformPoint(rect.rect.center);
            Vector2 screenPos = RectTransformUtility.WorldToScreenPoint(cam, worldCenter);
            if (!float.IsFinite(screenPos.x) || !float.IsFinite(screenPos.y))
            {
                return false;
            }

            sample = PointerInputSample.Active(PointerInputSourceKind.GamepadFocus, screenPos);
            return true;
        }

#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
        private bool TrySampleLegacyTouch(out PointerInputSample sample)
        {
            sample = default(PointerInputSample);
            try
            {
                int touchCount = Input.touchCount;
                if (touchCount == 0)
                {
                    if (_touchWasVisible)
                    {
                        _activeTouchFingerId = -1;
                        _touchWasVisible = false;
                        sample = PointerInputSample.Hidden(PointerInputSourceKind.Touch);
                        return true;
                    }

                    return false;
                }

                // Multi-touch cancels single-finger pointer presence immediately.
                if (touchCount > 1)
                {
                    _activeTouchFingerId = -1;
                    if (_touchWasVisible)
                    {
                        _touchWasVisible = false;
                        sample = PointerInputSample.Hidden(PointerInputSourceKind.Touch);
                        return true;
                    }

                    return false;
                }

                Touch primary = Input.GetTouch(0);
                if (_activeTouchFingerId < 0)
                {
                    _activeTouchFingerId = primary.fingerId;
                }

                if (primary.fingerId != _activeTouchFingerId ||
                    primary.phase == TouchPhase.Canceled ||
                    primary.phase == TouchPhase.Ended)
                {
                    _activeTouchFingerId = -1;
                    if (_touchWasVisible)
                    {
                        _touchWasVisible = false;
                        sample = PointerInputSample.Hidden(PointerInputSourceKind.Touch);
                        return true;
                    }

                    return false;
                }

                _touchWasVisible = true;
                sample = PointerInputSample.Active(
                    PointerInputSourceKind.Touch,
                    primary.position,
                    primaryActionPressed: primary.phase == TouchPhase.Began);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static bool TrySampleLegacyMouse(out PointerInputSample sample)
        {
            sample = default(PointerInputSample);
            try
            {
                if (!Input.mousePresent)
                {
                    return false;
                }

                Vector3 pos = Input.mousePosition;
                if (!float.IsFinite(pos.x) || !float.IsFinite(pos.y))
                {
                    return false;
                }

                sample = PointerInputSample.Active(
                    PointerInputSourceKind.Mouse,
                    new Vector2(pos.x, pos.y),
                    primaryActionPressed: Input.GetMouseButtonDown(0),
                    secondaryActionPressed: Input.GetMouseButtonDown(1));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
#endif
    }
}
#endif
