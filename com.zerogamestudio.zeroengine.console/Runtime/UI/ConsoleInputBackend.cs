using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.Console.UI
{
    // The optional integration assembly registers public input APIs here.
    // The native view itself keeps no reference to an input-system package.
    public static class ConsoleInputBackend
    {
        private static Func<KeyCode, bool> pressed;
        private static Func<KeyCode, bool> held;
        private static Func<int> activeTouchCount;
        private static Action<GameObject> addModule;
        private static Func<GameObject, BaseInput> createInput;
        private static Func<string> activationText;
        private static Action clearActivationText;
        private static Func<KeyCode?> activationKey;
        private static Action<List<KeyCode>> activationKeys;
        private static Func<Vector2?> activationPointer;
        public static bool NeedsInputOverride { get; private set; }

        public static void Configure(Func<KeyCode, bool> readKey, Action<GameObject> addInputModule,
            Func<GameObject, BaseInput> createInputSource, bool needsInputOverride)
        {
            pressed = readKey ?? throw new ArgumentNullException(nameof(readKey));
            addModule = addInputModule ?? throw new ArgumentNullException(nameof(addInputModule));
            createInput = createInputSource ?? throw new ArgumentNullException(nameof(createInputSource));
            NeedsInputOverride = needsInputOverride;
        }

        public static void ConfigureModifiers(Func<KeyCode, bool> readHeld, Func<int> readActiveTouchCount = null)
        {
            held = readHeld;
            activeTouchCount = readActiveTouchCount;
        }

        internal static bool Pressed(KeyCode key)
        {
            if (pressed != null) return pressed(key);
            try { return Input.GetKeyDown(key); }
            catch (InvalidOperationException) { return false; }
        }

        internal static bool Held(KeyCode key)
        {
            if (held != null) return held(key);
            try { return Input.GetKey(key); }
            catch (InvalidOperationException) { return false; }
        }

        internal static int ReadActiveTouchCount()
        {
            if (activeTouchCount != null) return Math.Max(0, activeTouchCount());
            try { return Input.touchCount; }
            catch (InvalidOperationException) { return 0; }
        }
        internal static void AddInputModule(GameObject owner)
        {
            if (addModule != null) addModule(owner);
            else owner.AddComponent<StandaloneInputModule>();
        }
        internal static BaseInput CreateInputSource(GameObject owner) => createInput?.Invoke(owner);

        internal static float CompletionDelay(string text)
        {
            // Command names can be looked up locally. Coalesce edits that may reach an argument provider.
            foreach (char character in text)
                if (!char.IsLetterOrDigit(character) && character != '-' && character != '_' && character != '.')
                    return .04f;
            return text.Length == 0 ? .04f : 0f;
        }

        public static void ConfigureActivationInput(Func<string> readText, Func<Vector2?> readPointerDown, Action clearText = null)
        { activationText = readText; activationPointer = readPointerDown; clearActivationText = clearText; }

        public static void ConfigureActivationKeyInput(Func<KeyCode?> readKeyDown)
        { activationKey = readKeyDown; }

        public static void ConfigureActivationKeysInput(Action<List<KeyCode>> readKeysDown)
        { activationKeys = readKeysDown; }

        internal static string ReadActivationText()
        {
            if (activationText != null) return activationText() ?? string.Empty;
            try { return Input.inputString; } catch (InvalidOperationException) { return string.Empty; }
        }

        internal static void ClearActivationText()
        {
            if (clearActivationText != null)
            {
                clearActivationText();
                return;
            }
            if (activationText != null) _ = activationText();
        }

        internal static bool TryReadActivationKey(out KeyCode key)
        {
            if (activationKey != null)
            {
                var value = activationKey();
                if (value.HasValue && value.Value != KeyCode.None)
                {
                    key = value.Value;
                    return true;
                }
                key = KeyCode.None;
                return false;
            }

            try
            {
                if (!Input.anyKeyDown)
                {
                    key = KeyCode.None;
                    return false;
                }

                for (int i = 0; i < LegacyActivationKeys.Length; i++)
                {
                    if (Input.GetKeyDown(LegacyActivationKeys[i]))
                    {
                        key = LegacyActivationKeys[i];
                        return true;
                    }
                }
            }
            catch (InvalidOperationException) { }

            key = KeyCode.None;
            return false;
        }

        internal static void ReadActivationKeys(List<KeyCode> destination)
        {
            if (destination == null) return;
            destination.Clear();

            if (activationKeys != null)
            {
                activationKeys(destination);
                return;
            }

            if (activationKey != null)
            {
                var value = activationKey();
                if (value.HasValue && value.Value != KeyCode.None)
                    destination.Add(value.Value);
                return;
            }

            try
            {
                if (!Input.anyKeyDown)
                    return;

                for (int i = 0; i < LegacyActivationKeys.Length; i++)
                {
                    if (Input.GetKeyDown(LegacyActivationKeys[i]))
                        destination.Add(LegacyActivationKeys[i]);
                }
            }
            catch (InvalidOperationException) { }
        }

        private static readonly KeyCode[] LegacyActivationKeys =
        {
            KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.LeftArrow, KeyCode.RightArrow,
            KeyCode.A, KeyCode.B, KeyCode.C, KeyCode.D, KeyCode.E, KeyCode.F, KeyCode.G, KeyCode.H, KeyCode.I,
            KeyCode.J, KeyCode.K, KeyCode.L, KeyCode.M, KeyCode.N, KeyCode.O, KeyCode.P, KeyCode.Q, KeyCode.R,
            KeyCode.S, KeyCode.T, KeyCode.U, KeyCode.V, KeyCode.W, KeyCode.X, KeyCode.Y, KeyCode.Z,
            KeyCode.Alpha0, KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4,
            KeyCode.Alpha5, KeyCode.Alpha6, KeyCode.Alpha7, KeyCode.Alpha8, KeyCode.Alpha9,
            KeyCode.Space, KeyCode.Return, KeyCode.KeypadEnter, KeyCode.Tab, KeyCode.Backspace, KeyCode.Escape, KeyCode.BackQuote,
            KeyCode.F1, KeyCode.F2, KeyCode.F3, KeyCode.F4, KeyCode.F5, KeyCode.F6,
            KeyCode.F7, KeyCode.F8, KeyCode.F9, KeyCode.F10, KeyCode.F11, KeyCode.F12
        };

        internal static bool TryReadActivationPointer(out Vector2 point)
        {
            if (activationPointer != null)
            {
                var value = activationPointer(); point = value ?? Vector2.zero; return value.HasValue;
            }
            try { point = Input.mousePosition; return Input.GetMouseButtonDown(0); }
            catch (InvalidOperationException) { point = Vector2.zero; return false; }
        }
    }
}
