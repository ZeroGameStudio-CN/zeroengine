using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

namespace ZeroEngine.Console.UI
{
    internal static class InputSystemConsoleBackend
    {
        private static Keyboard activationKeyboard;
        private static readonly System.Text.StringBuilder activationText = new System.Text.StringBuilder(128);
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Initialize()
        {
            if (activationKeyboard != null)
            {
                activationKeyboard.onTextInput -= ReceiveText;
                activationKeyboard = null;
            }
            activationText.Clear();
            ConsoleInputBackend.Configure(Pressed,
                owner => owner.AddComponent<InputSystemUIInputModule>().AssignDefaultActions(),
                owner => owner.AddComponent<InputSystemConsoleInput>(),
#if ENABLE_LEGACY_INPUT_MANAGER
                false
#else
                true
#endif
            );
            ConsoleInputBackend.ConfigureModifiers(Held, ReadActiveTouchCount);
            ConsoleInputBackend.ConfigureActivationInput(ReadText, PointerDown, ClearText);
            ConsoleInputBackend.ConfigureActivationKeyInput(ReadPressedActivationKey);
            ConsoleInputBackend.ConfigureActivationKeysInput(ReadPressedActivationKeys);
        }
#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void InitializeEditor() => Initialize();
#endif

        private static bool Pressed(KeyCode key)
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return false;
            if (key == KeyCode.Return)
                return keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
            var control = MapKey(keyboard, key);
            return control != null && control.wasPressedThisFrame;
        }

        private static bool Held(KeyCode key)
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return false;
            if (key == KeyCode.Return)
                return keyboard.enterKey.isPressed || keyboard.numpadEnterKey.isPressed;
            var control = MapKey(keyboard, key);
            return control != null && control.isPressed;
        }

        private static int ReadActiveTouchCount()
        {
            var touch = Touchscreen.current;
            if (touch == null) return 0;
            int active = 0;
            var touches = touch.touches;
            for (int i = 0; i < touches.Count; i++)
                if (touches[i].press.isPressed) active++;
            return active;
        }

        private static UnityEngine.InputSystem.Controls.KeyControl MapKey(Keyboard keyboard, KeyCode key)
        {
            switch (key)
            {
                case KeyCode.BackQuote: return keyboard.backquoteKey;
                case KeyCode.KeypadEnter: return keyboard.numpadEnterKey;
                case KeyCode.Escape: return keyboard.escapeKey;
                case KeyCode.Tab: return keyboard.tabKey;
                case KeyCode.UpArrow: return keyboard.upArrowKey;
                case KeyCode.DownArrow: return keyboard.downArrowKey;
                case KeyCode.LeftArrow: return keyboard.leftArrowKey;
                case KeyCode.RightArrow: return keyboard.rightArrowKey;
                case KeyCode.LeftShift: return keyboard.leftShiftKey;
                case KeyCode.RightShift: return keyboard.rightShiftKey;
                case KeyCode.LeftControl: return keyboard.leftCtrlKey;
                case KeyCode.RightControl: return keyboard.rightCtrlKey;
                case KeyCode.LeftAlt: return keyboard.leftAltKey;
                case KeyCode.RightAlt: return keyboard.rightAltKey;
                case KeyCode.LeftCommand: return keyboard.leftMetaKey;
                case KeyCode.RightCommand: return keyboard.rightMetaKey;
                case KeyCode.Slash: return keyboard.slashKey;
                case KeyCode.Backslash: return keyboard.backslashKey;
                case KeyCode.Minus: return keyboard.minusKey;
                case KeyCode.Equals: return keyboard.equalsKey;
                case KeyCode.LeftBracket: return keyboard.leftBracketKey;
                case KeyCode.RightBracket: return keyboard.rightBracketKey;
                case KeyCode.Semicolon: return keyboard.semicolonKey;
                case KeyCode.Quote: return keyboard.quoteKey;
                case KeyCode.Comma: return keyboard.commaKey;
                case KeyCode.Period: return keyboard.periodKey;
                case KeyCode.Space: return keyboard.spaceKey;
                case KeyCode.Backspace: return keyboard.backspaceKey;
                case KeyCode.Insert: return keyboard.insertKey;
                case KeyCode.Delete: return keyboard.deleteKey;
                case KeyCode.Home: return keyboard.homeKey;
                case KeyCode.End: return keyboard.endKey;
                case KeyCode.PageUp: return keyboard.pageUpKey;
                case KeyCode.PageDown: return keyboard.pageDownKey;
                case KeyCode.Pause: return keyboard.pauseKey;
                case KeyCode.ScrollLock: return keyboard.scrollLockKey;
                case KeyCode.F1: return keyboard.f1Key;
                case KeyCode.F2: return keyboard.f2Key;
                case KeyCode.F3: return keyboard.f3Key;
                case KeyCode.F4: return keyboard.f4Key;
                case KeyCode.F5: return keyboard.f5Key;
                case KeyCode.F6: return keyboard.f6Key;
                case KeyCode.F7: return keyboard.f7Key;
                case KeyCode.F8: return keyboard.f8Key;
                case KeyCode.F9: return keyboard.f9Key;
                case KeyCode.F10: return keyboard.f10Key;
                case KeyCode.F11: return keyboard.f11Key;
                case KeyCode.F12: return keyboard.f12Key;
                case KeyCode.A: return keyboard.aKey;
                case KeyCode.B: return keyboard.bKey;
                case KeyCode.C: return keyboard.cKey;
                case KeyCode.D: return keyboard.dKey;
                case KeyCode.E: return keyboard.eKey;
                case KeyCode.F: return keyboard.fKey;
                case KeyCode.G: return keyboard.gKey;
                case KeyCode.H: return keyboard.hKey;
                case KeyCode.I: return keyboard.iKey;
                case KeyCode.J: return keyboard.jKey;
                case KeyCode.K: return keyboard.kKey;
                case KeyCode.L: return keyboard.lKey;
                case KeyCode.M: return keyboard.mKey;
                case KeyCode.N: return keyboard.nKey;
                case KeyCode.O: return keyboard.oKey;
                case KeyCode.P: return keyboard.pKey;
                case KeyCode.Q: return keyboard.qKey;
                case KeyCode.R: return keyboard.rKey;
                case KeyCode.S: return keyboard.sKey;
                case KeyCode.T: return keyboard.tKey;
                case KeyCode.U: return keyboard.uKey;
                case KeyCode.V: return keyboard.vKey;
                case KeyCode.W: return keyboard.wKey;
                case KeyCode.X: return keyboard.xKey;
                case KeyCode.Y: return keyboard.yKey;
                case KeyCode.Z: return keyboard.zKey;
                case KeyCode.Alpha0: return keyboard.digit0Key;
                case KeyCode.Alpha1: return keyboard.digit1Key;
                case KeyCode.Alpha2: return keyboard.digit2Key;
                case KeyCode.Alpha3: return keyboard.digit3Key;
                case KeyCode.Alpha4: return keyboard.digit4Key;
                case KeyCode.Alpha5: return keyboard.digit5Key;
                case KeyCode.Alpha6: return keyboard.digit6Key;
                case KeyCode.Alpha7: return keyboard.digit7Key;
                case KeyCode.Alpha8: return keyboard.digit8Key;
                case KeyCode.Alpha9: return keyboard.digit9Key;
                default: return null;
            }
        }

        private static void ReadPressedActivationKeys(List<KeyCode> destination)
        {
            var keyboard = Keyboard.current;
            if (keyboard == null || !keyboard.anyKey.wasPressedThisFrame)
                return;

            var allKeys = keyboard.allKeys;
            for (int i = 0; i < allKeys.Count; i++)
            {
                var control = allKeys[i];
                if (control == null || !control.wasPressedThisFrame)
                    continue;
                KeyCode mapped = MapToKeyCode(control.keyCode);
                if (mapped != KeyCode.None)
                    destination.Add(mapped);
            }
        }

        private static KeyCode? ReadPressedActivationKey()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null || !keyboard.anyKey.wasPressedThisFrame)
                return null;

            var allKeys = keyboard.allKeys;
            for (int i = 0; i < allKeys.Count; i++)
            {
                var control = allKeys[i];
                if (control == null || !control.wasPressedThisFrame)
                    continue;
                KeyCode mapped = MapToKeyCode(control.keyCode);
                if (mapped != KeyCode.None)
                    return mapped;
            }
            return null;
        }

        private static KeyCode MapToKeyCode(Key key)
        {
            switch (key)
            {
                case Key.UpArrow: return KeyCode.UpArrow;
                case Key.DownArrow: return KeyCode.DownArrow;
                case Key.LeftArrow: return KeyCode.LeftArrow;
                case Key.RightArrow: return KeyCode.RightArrow;
                case Key.Space: return KeyCode.Space;
                case Key.Enter: return KeyCode.Return;
                case Key.NumpadEnter: return KeyCode.KeypadEnter;
                case Key.Tab: return KeyCode.Tab;
                case Key.Backspace: return KeyCode.Backspace;
                case Key.Escape: return KeyCode.Escape;
                case Key.Backquote: return KeyCode.BackQuote;
                case Key.A: return KeyCode.A;
                case Key.B: return KeyCode.B;
                case Key.C: return KeyCode.C;
                case Key.D: return KeyCode.D;
                case Key.E: return KeyCode.E;
                case Key.F: return KeyCode.F;
                case Key.G: return KeyCode.G;
                case Key.H: return KeyCode.H;
                case Key.I: return KeyCode.I;
                case Key.J: return KeyCode.J;
                case Key.K: return KeyCode.K;
                case Key.L: return KeyCode.L;
                case Key.M: return KeyCode.M;
                case Key.N: return KeyCode.N;
                case Key.O: return KeyCode.O;
                case Key.P: return KeyCode.P;
                case Key.Q: return KeyCode.Q;
                case Key.R: return KeyCode.R;
                case Key.S: return KeyCode.S;
                case Key.T: return KeyCode.T;
                case Key.U: return KeyCode.U;
                case Key.V: return KeyCode.V;
                case Key.W: return KeyCode.W;
                case Key.X: return KeyCode.X;
                case Key.Y: return KeyCode.Y;
                case Key.Z: return KeyCode.Z;
                case Key.Digit0: return KeyCode.Alpha0;
                case Key.Digit1: return KeyCode.Alpha1;
                case Key.Digit2: return KeyCode.Alpha2;
                case Key.Digit3: return KeyCode.Alpha3;
                case Key.Digit4: return KeyCode.Alpha4;
                case Key.Digit5: return KeyCode.Alpha5;
                case Key.Digit6: return KeyCode.Alpha6;
                case Key.Digit7: return KeyCode.Alpha7;
                case Key.Digit8: return KeyCode.Alpha8;
                case Key.Digit9: return KeyCode.Alpha9;
                case Key.F1: return KeyCode.F1;
                case Key.F2: return KeyCode.F2;
                case Key.F3: return KeyCode.F3;
                case Key.F4: return KeyCode.F4;
                case Key.F5: return KeyCode.F5;
                case Key.F6: return KeyCode.F6;
                case Key.F7: return KeyCode.F7;
                case Key.F8: return KeyCode.F8;
                case Key.F9: return KeyCode.F9;
                case Key.F10: return KeyCode.F10;
                case Key.F11: return KeyCode.F11;
                case Key.F12: return KeyCode.F12;
                default: return KeyCode.None;
            }
        }

        private static void ClearText()
        {
            if (activationKeyboard != null)
            {
                activationKeyboard.onTextInput -= ReceiveText;
                activationKeyboard = null;
            }
            activationText.Clear();
        }

        private static string ReadText()
        {
            if (activationKeyboard != Keyboard.current)
            {
                if (activationKeyboard != null) activationKeyboard.onTextInput -= ReceiveText;
                activationKeyboard = Keyboard.current; activationText.Clear();
                if (activationKeyboard != null) activationKeyboard.onTextInput += ReceiveText;
            }
            if (activationText.Length == 0) return string.Empty;
            string value = activationText.ToString(); activationText.Clear(); return value;
        }

        private static void ReceiveText(char value)
        {
            if (activationText.Length == 128) activationText.Clear();
            activationText.Append(value);
        }

        private static Vector2? PointerDown()
        {
            var touch = Touchscreen.current;
            if (touch != null && touch.primaryTouch.press.wasPressedThisFrame) return touch.primaryTouch.position.ReadValue();
            var mouse = Mouse.current;
            return mouse != null && mouse.leftButton.wasPressedThisFrame ? mouse.position.ReadValue() : (Vector2?)null;
        }
    }
}
