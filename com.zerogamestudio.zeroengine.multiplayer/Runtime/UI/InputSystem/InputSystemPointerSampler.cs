#if ZE_MULTIPLAYER_HAS_UI && ZE_MULTIPLAYER_HAS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using ZeroEngine.Multiplayer.Presence;
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
using ZeroEngine.UI;
#endif

namespace ZeroEngine.Multiplayer.UI.InputSystem
{
    /// <summary>
    /// <c>Unity.InputSystem</c>-backed pointer input sampler supporting Mouse, primary Touch (with immediate
    /// multi-finger cancel and focus/pause Hide), and Gamepad focus / virtual cursor fallback.
    /// </summary>
    public sealed class InputSystemPointerSampler : IPointerInputSampler
    {
        private readonly EventSystem _eventSystemOverride;
        private readonly float _virtualCursorSpeedPixelsPerSecond;
        private readonly bool _enableGamepadVirtualCursor;

        private int _activeTouchId = -1;
        private bool _touchWasVisible;
        private bool _hasFocus = true;
        private bool _isPaused;
        private bool _pendingHideEmission;
        private bool _virtualCursorInitialized;
        private Vector2 _virtualCursorScreenPosition;
        private PointerInputSourceKind _lastActiveSource = PointerInputSourceKind.Mouse;

        public InputSystemPointerSampler(
            EventSystem eventSystem = null,
            bool enableGamepadVirtualCursor = false,
            float virtualCursorSpeedPixelsPerSecond = 900f)
        {
            _eventSystemOverride = eventSystem;
            _enableGamepadVirtualCursor = enableGamepadVirtualCursor;
            _virtualCursorSpeedPixelsPerSecond = virtualCursorSpeedPixelsPerSecond > 0f
                ? virtualCursorSpeedPixelsPerSecond
                : 900f;
        }

        // Assembly is already define-constrained to ENABLE_INPUT_SYSTEM; remain selected even if Bound in Awake()
        // before devices or EventSystem.current have activated.
        public bool IsAvailable => true;

        public void NotifyApplicationFocus(bool hasFocus)
        {
            _hasFocus = hasFocus;
            if (!hasFocus)
            {
                _activeTouchId = -1;
                _touchWasVisible = false;
                _pendingHideEmission = true;
            }
        }

        public void NotifyApplicationPause(bool paused)
        {
            _isPaused = paused;
            if (paused)
            {
                _activeTouchId = -1;
                _touchWasVisible = false;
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

            if (TrySampleTouch(out sample))
            {
                _lastActiveSource = sample.SourceKind;
                return true;
            }

            if (TrySampleMouse(out sample))
            {
                _lastActiveSource = sample.SourceKind;
                return true;
            }

            if (TrySampleGamepadOrFocus(out sample))
            {
                _lastActiveSource = sample.SourceKind;
                return true;
            }

            sample = default(PointerInputSample);
            return false;
        }

        private bool TrySampleTouch(out PointerInputSample sample)
        {
            sample = default(PointerInputSample);
            Touchscreen touchscreen = Touchscreen.current;
            if (touchscreen == null)
            {
                return false;
            }

            int activeCount = 0;
            TouchControl singleTouch = null;
            var touches = touchscreen.touches;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchControl touch = touches[i];
                UnityEngine.InputSystem.TouchPhase phase = touch.phase.ReadValue();
                bool isActive = phase == UnityEngine.InputSystem.TouchPhase.Began ||
                                phase == UnityEngine.InputSystem.TouchPhase.Moved ||
                                phase == UnityEngine.InputSystem.TouchPhase.Stationary;
                if (isActive)
                {
                    activeCount++;
                    if (singleTouch == null)
                    {
                        singleTouch = touch;
                    }
                }
            }

            if (activeCount == 0)
            {
                if (_touchWasVisible)
                {
                    _activeTouchId = -1;
                    _touchWasVisible = false;
                    sample = PointerInputSample.Hidden(PointerInputSourceKind.Touch);
                    return true;
                }

                return false;
            }

            // Multi-finger touch immediately cancels single-finger pointer presence.
            if (activeCount > 1)
            {
                _activeTouchId = -1;
                if (_touchWasVisible)
                {
                    _touchWasVisible = false;
                    sample = PointerInputSample.Hidden(PointerInputSourceKind.Touch);
                    return true;
                }

                return false;
            }

            int touchId = singleTouch.touchId.ReadValue();
            UnityEngine.InputSystem.TouchPhase singlePhase = singleTouch.phase.ReadValue();
            if (_activeTouchId < 0)
            {
                _activeTouchId = touchId;
            }

            if (touchId != _activeTouchId)
            {
                _activeTouchId = -1;
                if (_touchWasVisible)
                {
                    _touchWasVisible = false;
                    sample = PointerInputSample.Hidden(PointerInputSourceKind.Touch);
                    return true;
                }

                return false;
            }

            Vector2 pos = singleTouch.position.ReadValue();
            if (!float.IsFinite(pos.x) || !float.IsFinite(pos.y))
            {
                return false;
            }

            _touchWasVisible = true;
            sample = PointerInputSample.Active(
                PointerInputSourceKind.Touch,
                pos,
                primaryActionPressed: singlePhase == UnityEngine.InputSystem.TouchPhase.Began);
            return true;
        }

        private static bool TrySampleMouse(out PointerInputSample sample)
        {
            sample = default(PointerInputSample);
            Mouse mouse = Mouse.current;
            if (mouse == null)
            {
                return false;
            }

            Vector2 pos = mouse.position.ReadValue();
            if (!float.IsFinite(pos.x) || !float.IsFinite(pos.y))
            {
                return false;
            }

            sample = PointerInputSample.Active(
                PointerInputSourceKind.Mouse,
                pos,
                primaryActionPressed: mouse.leftButton.wasPressedThisFrame,
                secondaryActionPressed: mouse.rightButton.wasPressedThisFrame);
            return true;
        }

        private bool TrySampleGamepadOrFocus(out PointerInputSample sample)
        {
            sample = default(PointerInputSample);
            Gamepad gamepad = Gamepad.current;
            if (_enableGamepadVirtualCursor && gamepad != null)
            {
                if (!_virtualCursorInitialized)
                {
                    _virtualCursorScreenPosition = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                    _virtualCursorInitialized = true;
                }

                Vector2 stick = gamepad.rightStick.ReadValue();
                if (stick.sqrMagnitude > 0.02f)
                {
                    float dt = Time.unscaledDeltaTime;
                    _virtualCursorScreenPosition.x = Mathf.Clamp(
                        _virtualCursorScreenPosition.x + stick.x * _virtualCursorSpeedPixelsPerSecond * dt,
                        0f,
                        Mathf.Max(1f, Screen.width));
                    _virtualCursorScreenPosition.y = Mathf.Clamp(
                        _virtualCursorScreenPosition.y + stick.y * _virtualCursorSpeedPixelsPerSecond * dt,
                        0f,
                        Mathf.Max(1f, Screen.height));
                }

                sample = PointerInputSample.Active(
                    PointerInputSourceKind.VirtualCursor,
                    _virtualCursorScreenPosition,
                    primaryActionPressed: gamepad.buttonSouth.wasPressedThisFrame,
                    secondaryActionPressed: gamepad.buttonEast.wasPressedThisFrame);
                return true;
            }

            EventSystem es = _eventSystemOverride != null ? _eventSystemOverride : EventSystem.current;
            if (es == null)
            {
                return false;
            }

            GameObject selected = es.currentSelectedGameObject;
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

            bool primary = gamepad != null && gamepad.buttonSouth.wasPressedThisFrame;
            bool secondary = gamepad != null && gamepad.buttonEast.wasPressedThisFrame;
            sample = PointerInputSample.Active(PointerInputSourceKind.GamepadFocus, screenPos, primary, secondary);
            return true;
        }
    }

    /// <summary>
    /// Automatically wires <see cref="InputSystemPointerSampler"/> into <see cref="PointerInputSamplerRegistry"/>
    /// and connects live <see cref="Keyboard.onIMECompositionChange"/> to <see cref="UITextInputGuard.CompositionStringProvider"/>
    /// (when <c>ZeroEngine.UI >= 2.17.0</c>), with full cleanup on domain reload and quit.
    /// </summary>
    internal static class InputSystemPresenceBootstrap
    {
        private static Keyboard _subscribedKeyboard;
        private static string _latestImeComposition = string.Empty;
        private static bool _quittingSubscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            CleanupImeHook();
            _quittingSubscribed = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            PointerInputSamplerRegistry.RegisterDefaultFactory(() => new InputSystemPointerSampler());

            if (!_quittingSubscribed)
            {
                _quittingSubscribed = true;
                Application.quitting += HandleApplicationQuitting;
            }

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            RefreshKeyboardSubscription();
            if (UITextInputGuard.CompositionStringProvider == null)
            {
                UITextInputGuard.CompositionStringProvider = ReadImeCompositionString;
            }
#endif
        }

        private static void HandleApplicationQuitting()
        {
            Application.quitting -= HandleApplicationQuitting;
            _quittingSubscribed = false;
            CleanupImeHook();
        }

        private static string ReadImeCompositionString(EventSystem _)
        {
            RefreshKeyboardSubscription();
            return _latestImeComposition ?? string.Empty;
        }

        private static void RefreshKeyboardSubscription()
        {
            Keyboard current = Keyboard.current;
            if (ReferenceEquals(_subscribedKeyboard, current))
            {
                return;
            }

            if (_subscribedKeyboard != null)
            {
                _subscribedKeyboard.onIMECompositionChange -= HandleImeCompositionChanged;
            }

            _subscribedKeyboard = current;
            _latestImeComposition = string.Empty;

            if (_subscribedKeyboard != null)
            {
                _subscribedKeyboard.onIMECompositionChange += HandleImeCompositionChanged;
            }
        }

        private static void HandleImeCompositionChanged(IMECompositionString composition)
        {
            _latestImeComposition = composition.ToString() ?? string.Empty;
        }

        private static void CleanupImeHook()
        {
            if (_subscribedKeyboard != null)
            {
                _subscribedKeyboard.onIMECompositionChange -= HandleImeCompositionChanged;
                _subscribedKeyboard = null;
            }

            _latestImeComposition = string.Empty;

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (UITextInputGuard.CompositionStringProvider == ReadImeCompositionString)
            {
                UITextInputGuard.CompositionStringProvider = null;
            }
#endif
        }
    }
}
#endif
