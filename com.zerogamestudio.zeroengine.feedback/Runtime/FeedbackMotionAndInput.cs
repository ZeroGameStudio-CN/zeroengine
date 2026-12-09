using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Cross-input-system keyboard shortcut polling (Escape to close, Ctrl/Cmd+Enter to send).
    /// Supports both Legacy Input Manager and Unity.InputSystem via cached reflection with zero
    /// hard asmdef dependency on Unity.InputSystem.
    /// </summary>
    internal static class FeedbackShortcutInput
    {
        private static int _lastConsumedEscapeFrame = -1;

#if ENABLE_INPUT_SYSTEM
        private enum InputSystemKey
        {
            Escape,
            Enter,
            NumpadEnter
        }

        private static bool _reflectionInitialized;
        private static PropertyInfo _keyboardCurrentProp;
        private static PropertyInfo _escapeKeyProp;
        private static PropertyInfo _enterKeyProp;
        private static PropertyInfo _numpadEnterKeyProp;
        private static PropertyInfo _leftCtrlKeyProp;
        private static PropertyInfo _rightCtrlKeyProp;
        private static PropertyInfo _leftMetaKeyProp;
        private static PropertyInfo _rightMetaKeyProp;
        private static PropertyInfo _wasPressedThisFrameProp;
        private static PropertyInfo _isPressedProp;
#endif

        internal static bool TryConsumeEscape()
        {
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
#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(KeyCode.Escape))
                return true;
#endif
#if ENABLE_INPUT_SYSTEM
            if (WasInputSystemKeyPressed(InputSystemKey.Escape))
                return true;
#endif
            return false;
        }

        internal static bool WasQuickSubmitPressed()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            bool legacyMod = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                             Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
            if (legacyMod && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                return true;
#endif
#if ENABLE_INPUT_SYSTEM
            if (IsInputSystemModifierHeld() &&
                (WasInputSystemKeyPressed(InputSystemKey.Enter) || WasInputSystemKeyPressed(InputSystemKey.NumpadEnter)))
                return true;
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

                _keyboardCurrentProp = keyboardType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                _escapeKeyProp = keyboardType.GetProperty("escapeKey", BindingFlags.Public | BindingFlags.Instance);
                _enterKeyProp = keyboardType.GetProperty("enterKey", BindingFlags.Public | BindingFlags.Instance);
                _numpadEnterKeyProp = keyboardType.GetProperty("numpadEnterKey", BindingFlags.Public | BindingFlags.Instance);
                _leftCtrlKeyProp = keyboardType.GetProperty("leftCtrlKey", BindingFlags.Public | BindingFlags.Instance);
                _rightCtrlKeyProp = keyboardType.GetProperty("rightCtrlKey", BindingFlags.Public | BindingFlags.Instance);
                _leftMetaKeyProp = keyboardType.GetProperty("leftMetaKey", BindingFlags.Public | BindingFlags.Instance);
                _rightMetaKeyProp = keyboardType.GetProperty("rightMetaKey", BindingFlags.Public | BindingFlags.Instance);
                _wasPressedThisFrameProp = keyControlType.GetProperty("wasPressedThisFrame", BindingFlags.Public | BindingFlags.Instance);
                _isPressedProp = keyControlType.GetProperty("isPressed", BindingFlags.Public | BindingFlags.Instance);
            }
            catch
            {
                _keyboardCurrentProp = null;
            }
        }

        private static bool WasInputSystemKeyPressed(InputSystemKey targetKey)
        {
            // Initialize reflection BEFORE resolving the key property so the very first poll works.
            EnsureInputSystemReflection();
            PropertyInfo keyProp = targetKey switch
            {
                InputSystemKey.Escape => _escapeKeyProp,
                InputSystemKey.Enter => _enterKeyProp,
                InputSystemKey.NumpadEnter => _numpadEnterKeyProp,
                _ => null
            };
            if (_keyboardCurrentProp == null || keyProp == null || _wasPressedThisFrameProp == null)
                return false;

            object keyboard = _keyboardCurrentProp.GetValue(null);
            if (keyboard == null)
                return false;
            object key = keyProp.GetValue(keyboard);
            return key != null && _wasPressedThisFrameProp.GetValue(key) is bool pressed && pressed;
        }

        private static bool IsInputSystemModifierHeld()
        {
            EnsureInputSystemReflection();
            if (_keyboardCurrentProp == null || _isPressedProp == null)
                return false;

            object keyboard = _keyboardCurrentProp.GetValue(null);
            if (keyboard == null)
                return false;

            return IsHeld(keyboard, _leftCtrlKeyProp) ||
                   IsHeld(keyboard, _rightCtrlKeyProp) ||
                   IsHeld(keyboard, _leftMetaKeyProp) ||
                   IsHeld(keyboard, _rightMetaKeyProp);
        }

        private static bool IsHeld(object keyboard, PropertyInfo keyProp)
        {
            if (keyProp == null)
                return false;
            object key = keyProp.GetValue(keyboard);
            return key != null && _isPressedProp.GetValue(key) is bool held && held;
        }
#endif
    }

    /// <summary>
    /// Unscaled-time fade-in transition and clamped mobile virtual-keyboard shift controller.
    /// Uses TouchScreenKeyboard.visible (never TouchScreenKeyboard.area) and preserves authored base Y.
    /// </summary>
    internal sealed class FeedbackPanelAnimator : MonoBehaviour
    {
        private const float EnterDuration = 0.12f;

        private CanvasGroup _canvasGroup;
        private RectTransform _panel;
        private float _basePanelY;
        private bool _hasBasePanelY;
        private float _elapsed;
        private bool _playingEnter;
        private float _keyboardShiftCurrent;

        internal void Configure(CanvasGroup canvasGroup, RectTransform panel, RectTransform _ = null)
        {
            _canvasGroup = canvasGroup;
            _panel = panel;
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
