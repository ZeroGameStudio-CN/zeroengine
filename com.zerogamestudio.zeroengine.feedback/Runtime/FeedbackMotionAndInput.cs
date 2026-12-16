using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Cross-input-system keyboard shortcut polling (Escape to close, Ctrl/Cmd+Enter to send).
    /// Supports both Legacy Input Manager and Unity.InputSystem via cached, zero-allocation bound
    /// delegates with zero hard asmdef dependency on Unity.InputSystem, plus IME composition guards.
    /// </summary>
    internal static class FeedbackShortcutInput
    {
        private static int _lastConsumedEscapeFrame = -1;
        private static int _lastImeCompositionFrame = -1;
        internal static Func<bool> ImeComposingOverrideForTests;
        internal static Func<bool> RawEscapeOverrideForTests;
        internal static Func<bool> RawQuickSubmitOverrideForTests;

#if ENABLE_INPUT_SYSTEM
        private static bool _reflectionInitialized;
        private static Func<object> _getKeyboardCurrent;
        private static PropertyInfo _escapeKeyProp;
        private static PropertyInfo _enterKeyProp;
        private static PropertyInfo _numpadEnterKeyProp;
        private static PropertyInfo _leftCtrlKeyProp;
        private static PropertyInfo _rightCtrlKeyProp;
        private static PropertyInfo _leftMetaKeyProp;
        private static PropertyInfo _rightMetaKeyProp;
        private static MethodInfo _wasPressedGetter;
        private static MethodInfo _isPressedGetter;

        private static object _boundKeyboard;
        private static Func<bool> _escapePressed;
        private static Func<bool> _enterPressed;
        private static Func<bool> _numpadEnterPressed;
        private static Func<bool> _leftCtrlHeld;
        private static Func<bool> _rightCtrlHeld;
        private static Func<bool> _leftMetaHeld;
        private static Func<bool> _rightMetaHeld;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetRuntimeState()
        {
            _lastConsumedEscapeFrame = -1;
            _lastImeCompositionFrame = -1;
            ImeComposingOverrideForTests = null;
            RawEscapeOverrideForTests = null;
            RawQuickSubmitOverrideForTests = null;
#if ENABLE_INPUT_SYSTEM
            _boundKeyboard = null;
            _escapePressed = null;
            _enterPressed = null;
            _numpadEnterPressed = null;
            _leftCtrlHeld = null;
            _rightCtrlHeld = null;
            _leftMetaHeld = null;
            _rightMetaHeld = null;
#endif
        }

        internal static void MarkConsumedThisFrame()
        {
            _lastConsumedEscapeFrame = Time.frameCount;
        }

        internal static void TrackImeComposition()
        {
            if (IsCurrentlyComposingIme())
                _lastImeCompositionFrame = Time.frameCount;
        }

        internal static bool IsImeCompositionBlockingShortcuts()
        {
            if (IsCurrentlyComposingIme())
            {
                _lastImeCompositionFrame = Time.frameCount;
                return true;
            }

            // Also guard the immediate exit frame where OS IME clears compositionString upon Escape/Enter.
            return _lastImeCompositionFrame >= 0 && Time.frameCount - _lastImeCompositionFrame <= 1;
        }

        private static bool IsCurrentlyComposingIme()
        {
            if (ImeComposingOverrideForTests != null)
                return ImeComposingOverrideForTests();

            try
            {
                if (!string.IsNullOrEmpty(Input.compositionString))
                    return true;
            }
            catch
            {
                // Legacy Input API may throw when only the new Input System is enabled.
            }

            EventSystem es = EventSystem.current;
            if (es != null && es.currentInputModule != null && es.currentInputModule.input != null)
            {
                try
                {
                    if (!string.IsNullOrEmpty(es.currentInputModule.input.compositionString))
                        return true;
                }
                catch
                {
                    // Ignore input module backends without IME compositionString.
                }
            }

            return false;
        }

        internal static bool TryConsumeEscape()
        {
            if (IsImeCompositionBlockingShortcuts())
                return false;

            if (_lastConsumedEscapeFrame == Time.frameCount)
                return false;

            if (!WasEscapePressedRaw())
                return false;

            _lastConsumedEscapeFrame = Time.frameCount;
            return true;
        }

        internal static bool WasEscapePressed() => TryConsumeEscape();

        private static bool WasEscapePressedRaw()
        {
            if (RawEscapeOverrideForTests != null)
                return RawEscapeOverrideForTests();

#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(KeyCode.Escape))
                return true;
#endif
#if ENABLE_INPUT_SYSTEM
            if (EnsureBoundKeyboard() && _escapePressed != null && _escapePressed())
                return true;
#endif
            return false;
        }

        internal static bool WasQuickSubmitPressed()
        {
            if (IsImeCompositionBlockingShortcuts())
                return false;

            if (RawQuickSubmitOverrideForTests != null)
                return RawQuickSubmitOverrideForTests();

#if ENABLE_LEGACY_INPUT_MANAGER
            bool legacyMod = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                             Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
            if (legacyMod && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                return true;
#endif
#if ENABLE_INPUT_SYSTEM
            if (EnsureBoundKeyboard() && IsInputSystemModifierHeld() &&
                ((_enterPressed != null && _enterPressed()) ||
                 (_numpadEnterPressed != null && _numpadEnterPressed())))
            {
                return true;
            }
#endif
            return false;
        }

#if ENABLE_INPUT_SYSTEM
        private static void EnsureInputSystemReflection()
        {
            if (_reflectionInitialized)
                return;
            _reflectionInitialized = true;

            try
            {
                Type keyboardType = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
                Type keyControlType = Type.GetType("UnityEngine.InputSystem.Controls.KeyControl, Unity.InputSystem");
                if (keyboardType == null || keyControlType == null)
                    return;

                PropertyInfo currentProp = keyboardType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                MethodInfo currentGetter = currentProp?.GetMethod;
                if (currentGetter != null)
                {
                    // Static getter returns a reference type (Keyboard), assignable to Func<object> in .NET/IL2CPP.
                    _getKeyboardCurrent = Delegate.CreateDelegate(typeof(Func<object>), currentGetter, throwOnBindFailure: false) as Func<object>;
                    if (_getKeyboardCurrent == null)
                        _getKeyboardCurrent = () => currentProp.GetValue(null);
                }

                _escapeKeyProp = keyboardType.GetProperty("escapeKey", BindingFlags.Public | BindingFlags.Instance);
                _enterKeyProp = keyboardType.GetProperty("enterKey", BindingFlags.Public | BindingFlags.Instance);
                _numpadEnterKeyProp = keyboardType.GetProperty("numpadEnterKey", BindingFlags.Public | BindingFlags.Instance);
                _leftCtrlKeyProp = keyboardType.GetProperty("leftCtrlKey", BindingFlags.Public | BindingFlags.Instance);
                _rightCtrlKeyProp = keyboardType.GetProperty("rightCtrlKey", BindingFlags.Public | BindingFlags.Instance);
                _leftMetaKeyProp = keyboardType.GetProperty("leftMetaKey", BindingFlags.Public | BindingFlags.Instance);
                _rightMetaKeyProp = keyboardType.GetProperty("rightMetaKey", BindingFlags.Public | BindingFlags.Instance);
                _wasPressedGetter = keyControlType.GetProperty("wasPressedThisFrame", BindingFlags.Public | BindingFlags.Instance)?.GetMethod;
                _isPressedGetter = keyControlType.GetProperty("isPressed", BindingFlags.Public | BindingFlags.Instance)?.GetMethod;
            }
            catch
            {
                _getKeyboardCurrent = null;
            }
        }

        private static bool EnsureBoundKeyboard()
        {
            EnsureInputSystemReflection();
            if (_getKeyboardCurrent == null)
                return false;

            object keyboard = _getKeyboardCurrent();
            if (keyboard == null)
            {
                _boundKeyboard = null;
                return false;
            }

            if (ReferenceEquals(keyboard, _boundKeyboard))
                return true;

            _boundKeyboard = keyboard;
            _escapePressed = BindKeyBoolGetter(keyboard, _escapeKeyProp, _wasPressedGetter);
            _enterPressed = BindKeyBoolGetter(keyboard, _enterKeyProp, _wasPressedGetter);
            _numpadEnterPressed = BindKeyBoolGetter(keyboard, _numpadEnterKeyProp, _wasPressedGetter);
            _leftCtrlHeld = BindKeyBoolGetter(keyboard, _leftCtrlKeyProp, _isPressedGetter);
            _rightCtrlHeld = BindKeyBoolGetter(keyboard, _rightCtrlKeyProp, _isPressedGetter);
            _leftMetaHeld = BindKeyBoolGetter(keyboard, _leftMetaKeyProp, _isPressedGetter);
            _rightMetaHeld = BindKeyBoolGetter(keyboard, _rightMetaKeyProp, _isPressedGetter);
            return true;
        }

        private static Func<bool> BindKeyBoolGetter(object keyboard, PropertyInfo keyProp, MethodInfo boolGetter)
        {
            if (keyboard == null || keyProp == null || boolGetter == null)
                return null;

            object keyControl = keyProp.GetValue(keyboard);
            if (keyControl == null)
                return null;

            // Concrete closed Func<bool> bound to keyControl avoids per-frame boxing and generic AOT expansion.
            if (Delegate.CreateDelegate(typeof(Func<bool>), keyControl, boolGetter, throwOnBindFailure: false) is Func<bool> direct)
                return direct;

            return () => boolGetter.Invoke(keyControl, null) is bool value && value;
        }

        private static bool IsInputSystemModifierHeld()
        {
            return (_leftCtrlHeld != null && _leftCtrlHeld()) ||
                   (_rightCtrlHeld != null && _rightCtrlHeld()) ||
                   (_leftMetaHeld != null && _leftMetaHeld()) ||
                   (_rightMetaHeld != null && _rightMetaHeld());
        }
#endif
    }

    /// <summary>
    /// Unscaled-time fade-in transition and clamped mobile virtual-keyboard shift controller.
    /// Uses TouchScreenKeyboard.visible (never TouchScreenKeyboard.area) and preserves authored base Y,
    /// while scrolling the active TMP_InputField into view when vertical headroom is tight.
    /// </summary>
    internal sealed class FeedbackPanelAnimator : MonoBehaviour
    {
        private const float EnterDuration = 0.12f;

        private CanvasGroup _canvasGroup;
        private RectTransform _panel;
        private ScrollRect _formScroll;
        private float _basePanelY;
        private bool _hasBasePanelY;
        private float _elapsed;
        private bool _playingEnter;
        private float _keyboardShiftCurrent;

        internal void Configure(CanvasGroup canvasGroup, RectTransform panel, ScrollRect formScroll = null)
        {
            _canvasGroup = canvasGroup;
            _panel = panel;
            _formScroll = formScroll;
            if (_panel != null)
            {
                _basePanelY = _panel.anchoredPosition.y;
                _hasBasePanelY = true;
                _keyboardShiftCurrent = 0f;
            }
        }

        internal void PlayEnter()
        {
            if (_panel != null)
                _panel.localScale = Vector3.one;

            if (!Application.isPlaying || _canvasGroup == null)
            {
                if (_canvasGroup != null) _canvasGroup.alpha = 1f;
                _playingEnter = false;
                return;
            }

            _elapsed = 0f;
            _playingEnter = true;
            _canvasGroup.alpha = 0f;
        }

        internal bool IsPlayingEnter => _playingEnter;

        internal void CancelEnter()
        {
            _playingEnter = false;
        }

        private void Update()
        {
            if (_playingEnter && _canvasGroup != null)
            {
                _elapsed += Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                float t = Mathf.Clamp01(_elapsed / EnterDuration);
                _canvasGroup.alpha = 1f - Mathf.Pow(1f - t, 3f);
                if (t >= 1f)
                    _playingEnter = false;
            }

            UpdateMobileKeyboardShift();
        }

        private void UpdateMobileKeyboardShift()
        {
            if (_panel == null || !_hasBasePanelY)
                return;

            float targetShift = 0f;
#if UNITY_ANDROID || UNITY_IOS
            if (TouchScreenKeyboard.visible)
            {
                var parentRect = _panel.parent as RectTransform;
                float availableHeight = parentRect != null && parentRect.rect.height > 0f
                    ? parentRect.rect.height
                    : 1080f;
                float topHeadroom = Mathf.Max(0f, (availableHeight - _panel.rect.height) * 0.5f - _basePanelY - 12f);
                targetShift = Mathf.Min(topHeadroom, Mathf.Clamp(availableHeight * 0.12f, 40f, 140f));
                EnsureFocusedInputVisibleInScroll();
            }
#endif
            if (Mathf.Approximately(_keyboardShiftCurrent, targetShift))
                return;

            _keyboardShiftCurrent = Mathf.MoveTowards(
                _keyboardShiftCurrent,
                targetShift,
                900f * Mathf.Min(Time.unscaledDeltaTime, 0.05f));
            Vector2 pos = _panel.anchoredPosition;
            pos.y = _basePanelY + _keyboardShiftCurrent;
            _panel.anchoredPosition = pos;
        }

#if UNITY_ANDROID || UNITY_IOS
        private void EnsureFocusedInputVisibleInScroll()
        {
            if (_formScroll == null || _formScroll.viewport == null || _formScroll.content == null)
                return;

            EventSystem es = EventSystem.current;
            GameObject selected = es != null ? es.currentSelectedGameObject : null;
            if (selected == null || !selected.TryGetComponent<TMP_InputField>(out var field) || !field.isFocused)
                return;

            var fieldRect = field.GetComponent<RectTransform>();
            if (fieldRect == null || !fieldRect.IsChildOf(_formScroll.content))
                return;

            float contentHeight = _formScroll.content.rect.height;
            float viewportHeight = _formScroll.viewport.rect.height;
            if (contentHeight <= viewportHeight + 1f)
                return;

            Bounds fieldBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(_formScroll.viewport, fieldRect);
            float minSafeY = _formScroll.viewport.rect.yMin + viewportHeight * 0.25f;
            if (fieldBounds.min.y < minSafeY)
            {
                float delta = minSafeY - fieldBounds.min.y;
                float normalizedDelta = delta / (contentHeight - viewportHeight);
                _formScroll.verticalNormalizedPosition = Mathf.Clamp01(_formScroll.verticalNormalizedPosition - normalizedDelta);
            }
        }
#endif
    }

    /// <summary>
    /// Updates a rounded border Image's color cleanly when a TMP_InputField gains or loses focus.
    /// </summary>
    internal sealed class FeedbackInputFocusRing : MonoBehaviour
    {
        private Image _borderImage;
        private Color _normalColor;
        private Color _focusColor;
        private bool _focused;

        internal void Configure(Image borderImage, Color normalColor, Color focusColor)
        {
            _borderImage = borderImage;
            _normalColor = normalColor;
            _focusColor = focusColor;
            Apply();
        }

        internal void SetFocused(bool focused)
        {
            _focused = focused;
            Apply();
        }

        private void Apply()
        {
            if (_borderImage != null)
                _borderImage.color = _focused ? _focusColor : _normalColor;
        }
    }
}
