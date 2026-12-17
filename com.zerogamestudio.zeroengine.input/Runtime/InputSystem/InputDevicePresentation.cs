using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.DualShock;
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX || UNITY_WSA || PACKAGE_DOCS_GENERATION
using UnityEngine.InputSystem.Switch;
#endif
using UnityEngine.InputSystem.XInput;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.InputSystem
{
    public enum InputDeviceFamily
    {
        KeyboardMouse,
        Gamepad,
        Touch
    }

    public enum GamepadGlyphStyle
    {
        Auto,
        Xbox,
        PlayStation,
        Nintendo
    }

    public readonly struct InputDevicePresentation : IEquatable<InputDevicePresentation>
    {
        public InputDevicePresentation(InputDeviceFamily family, GamepadGlyphStyle glyphStyle)
        {
            Family = family;
            GlyphStyle = glyphStyle;
        }

        public InputDeviceFamily Family { get; }
        public GamepadGlyphStyle GlyphStyle { get; }
        public bool Equals(InputDevicePresentation other) => Family == other.Family && GlyphStyle == other.GlyphStyle;
        public override bool Equals(object obj) => obj is InputDevicePresentation other && Equals(other);
        public override int GetHashCode() => HashCode.Combine((int)Family, (int)GlyphStyle);
    }

    public sealed class InputDevicePresentationTracker
    {
        private bool hasIntent;
        private double lastIntentTime = double.NegativeInfinity;

        public InputDevicePresentation Current { get; private set; } =
            new(InputDeviceFamily.KeyboardMouse, GamepadGlyphStyle.Auto);

        public event Action<InputDevicePresentation> Changed;

        public InputDevice Device { get; private set; }
        public Predicate<InputDevice> AcceptDevice { get; set; }
        public Func<string, InputDevice> ResolveDeviceForLayout { get; set; }
        public GamepadGlyphStyle GlyphOverride { get; private set; }
        public bool HasIntent => hasIntent;
        public double LastIntentTime => lastIntentTime;

        /// <summary>Sets the initial presentation before any live player intent arrives (e.g. Touch on mobile boot).</summary>
        public bool SetInitialPresentation(InputDeviceFamily family, GamepadGlyphStyle glyphStyle = GamepadGlyphStyle.Auto)
        {
            if (hasIntent) return false;
            var style = family == InputDeviceFamily.Gamepad
                ? (GlyphOverride != GamepadGlyphStyle.Auto ? GlyphOverride : glyphStyle)
                : GamepadGlyphStyle.Auto;
            var next = new InputDevicePresentation(family, style);
            if (next.Equals(Current)) return false;
            Current = next;
            Changed?.Invoke(Current);
            return true;
        }

        public void SetGlyphStyle(GamepadGlyphStyle style)
        {
            if (GlyphOverride == style) return;
            GlyphOverride = style;
            if (Device is Gamepad or Joystick)
            {
                RecordIntent(Device);
            }
            else if (Current.Family == InputDeviceFamily.Gamepad)
            {
                var next = new InputDevicePresentation(InputDeviceFamily.Gamepad, style);
                if (!next.Equals(Current))
                {
                    Current = next;
                    Changed?.Invoke(Current);
                }
            }
        }

        private bool IsEligible(InputDevice device) =>
            device != null && device.added && device.enabled && AcceptDevice?.Invoke(device) != false;

        /// <summary>Records explicit touch intent, including UGUI virtual buttons/joysticks without an InputControl.</summary>
        public bool RecordTouchIntent(InputDevice touchDevice = null) =>
            RecordTouchIntent(touchDevice, double.NaN);

        /// <summary>Records explicit touch intent with an optional monotonic event timestamp for hardware arbitration.</summary>
        public bool RecordTouchIntent(InputDevice touchDevice, double eventTime)
        {
            if (touchDevice != null && !IsEligible(touchDevice))
                return false;
            if (!double.IsNaN(eventTime))
            {
                if (eventTime < lastIntentTime)
                    return false;
                lastIntentTime = eventTime;
            }

            hasIntent = true;
            var next = new InputDevicePresentation(InputDeviceFamily.Touch, GamepadGlyphStyle.Auto);
            if (!next.Equals(Current) || !ReferenceEquals(Device, touchDevice))
            {
                Device = touchDevice;
                Current = next;
                Changed?.Invoke(Current);
            }
            return true;
        }

        /// <summary>Resolves the active or paired device matching the requested Input System layout (e.g. Keyboard, Mouse, Gamepad).</summary>
        public InputDevice ResolveDevice(string layout)
        {
            if (Device != null && !IsEligible(Device))
                Device = null;

            if (string.IsNullOrWhiteSpace(layout))
                return Device;

            if (Device != null && MatchesLayout(Device, layout))
                return Device;

            if (ResolveDeviceForLayout != null)
            {
                var provided = ResolveDeviceForLayout(layout);
                if (IsEligible(provided) && MatchesLayout(provided, layout))
                    return provided;
            }

            InputDevice preferred = layout.Equals("Keyboard", StringComparison.OrdinalIgnoreCase) ? Keyboard.current
                : layout.Equals("Mouse", StringComparison.OrdinalIgnoreCase) ? Mouse.current
                : layout.Equals("Gamepad", StringComparison.OrdinalIgnoreCase) ? Gamepad.current
                : layout.Equals("Touchscreen", StringComparison.OrdinalIgnoreCase) ? Touchscreen.current
                : null;
            if (IsEligible(preferred) && MatchesLayout(preferred, layout))
                return preferred;

            foreach (var candidate in NativeInput.devices)
            {
                if (IsEligible(candidate) && MatchesLayout(candidate, layout))
                    return candidate;
            }
            return null;
        }

        /// <summary>Forward performed controls from the owning player. Releases, pointer motion and stick drift are passive.</summary>
        public bool TryRecordIntent(InputControl control, float magnitude, float stickThreshold = .5f) =>
            TryRecordIntent(control, magnitude, double.NaN, stickThreshold);

        /// <summary>Forward performed controls with an optional monotonic event timestamp for cross-device arbitration.</summary>
        public bool TryRecordIntent(InputControl control, float magnitude, double eventTime, float stickThreshold = .5f)
        {
            if (control == null || float.IsNaN(magnitude) || float.IsInfinity(magnitude) ||
                control.noisy || !IsDeliberatePointerIntent(control) || !IsEligible(control.device))
                return false;
            float threshold = control is ButtonControl button
                ? (control.parent is StickControl ? Mathf.Max(.5f, button.pressPointOrDefault) : button.pressPointOrDefault)
                : control.device is Gamepad or Joystick ? Mathf.Max(.01f, stickThreshold) : .001f;
            if (Mathf.Abs(magnitude) < threshold) return false;
            if (!double.IsNaN(eventTime))
            {
                if (eventTime < lastIntentTime) return false;
                lastIntentTime = eventTime;
            }
            RecordIntent(control.device);
            return ReferenceEquals(Device, control.device);
        }

        /// <summary>Keep the chosen presentation on removal until the host supplies a fallback or new intent.</summary>
        public void DeviceRemoved(InputDevice device, InputDevice fallback = null)
        {
            if (!ReferenceEquals(Device, device)) return;
            Device = null;
            if (fallback != null && fallback != device && IsEligible(fallback)) RecordIntent(fallback);
            else Changed?.Invoke(Current);
        }

        public void RecordIntent(InputDevice device)
        {
            if (!IsEligible(device))
            {
                return;
            }

            InputDevicePresentation next;
            if (device is Gamepad gamepad)
            {
                next = new InputDevicePresentation(InputDeviceFamily.Gamepad, GlyphOverride == GamepadGlyphStyle.Auto ? DetectGlyphStyle(gamepad) : GlyphOverride);
            }
            else if (device is Joystick)
            {
                next = new InputDevicePresentation(InputDeviceFamily.Gamepad, GlyphOverride);
            }
            else if (device is Touchscreen)
            {
                next = new InputDevicePresentation(InputDeviceFamily.Touch, GamepadGlyphStyle.Auto);
            }
            else if (device is Keyboard or Mouse or Pen)
            {
                next = new InputDevicePresentation(InputDeviceFamily.KeyboardMouse, GamepadGlyphStyle.Auto);
            }
            else
            {
                return;
            }

            hasIntent = true;
            if (!next.Equals(Current) || !ReferenceEquals(Device, device))
            {
                Device = device;
                Current = next;
                Changed?.Invoke(Current);
            }
        }

        public static bool IsDeliberatePointerIntent(InputControl control)
        {
            if (control == null)
            {
                return false;
            }

            if (control.device is Mouse mouse)
            {
                return control is ButtonControl || control == mouse.scroll || control.parent == mouse.scroll;
            }

            var path = control.path;
            return path.IndexOf("/delta", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/position", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/radius", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/pressure", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/displayIndex", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/clickCount", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/pointerId", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/phase", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/touchId", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/startPosition", StringComparison.OrdinalIgnoreCase) < 0 &&
                   path.IndexOf("/tapCount", StringComparison.OrdinalIgnoreCase) < 0;
        }

        internal static bool MatchesLayout(InputDevice device, string layout)
        {
            if (device == null || string.IsNullOrEmpty(layout))
                return false;
            return string.Equals(device.layout, layout, StringComparison.OrdinalIgnoreCase) ||
                   NativeInput.IsFirstLayoutBasedOnSecond(device.layout, layout);
        }

        private static GamepadGlyphStyle DetectGlyphStyle(Gamepad gamepad)
        {
            if (gamepad is DualShockGamepad)
            {
                return GamepadGlyphStyle.PlayStation;
            }

            // Match the platforms that compile the Input System's Switch HID backend.
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX || UNITY_WSA || PACKAGE_DOCS_GENERATION
            if (gamepad is SwitchProControllerHID)
            {
                return GamepadGlyphStyle.Nintendo;
            }
#endif

            return gamepad is XInputController
                ? GamepadGlyphStyle.Xbox
                : GamepadGlyphStyle.Auto;
        }
    }
}
