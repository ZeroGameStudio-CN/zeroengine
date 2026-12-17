using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.InputSystem
{
    /// <summary>
    /// One observer per player's existing runtime asset. Never enables maps, changes pairings,
    /// or dispatches a second move. Dispose when the player leaves or replaces their asset.
    /// </summary>
    public sealed class PlayerInputSession : IDisposable
    {
        private readonly InputActionAsset actions;
        private readonly Predicate<InputDevice> paired;
        private readonly List<InputActionMap> maps = new();
        private readonly List<InputDevice> recent = new();
        private bool disposed;

        public InputBindingService Bindings { get; }
        public InputDevicePresentationTracker Devices { get; }
        public bool PointerMode { get; private set; }
        /// <summary>When true, observes deliberate button/key/scroll/stick events on paired devices even when unbound.</summary>
        public bool ObserveUnboundHardwareIntent { get; set; } = true;
        public event Action<bool> PointerModeChanged;

        public PlayerInputSession(InputActionAsset runtimeActions, Predicate<InputDevice> paired = null)
        {
            actions = runtimeActions ? runtimeActions : throw new ArgumentNullException(nameof(runtimeActions));
            this.paired = paired;
            Bindings = new InputBindingService(actions, Accepts);
            Devices = new InputDevicePresentationTracker
            {
                AcceptDevice = Accepts,
                ResolveDeviceForLayout = GetDeviceForLayout
            };
            foreach (var map in actions.actionMaps)
            {
                maps.Add(map);
                map.actionTriggered += OnAction;
            }
            NativeInput.onEvent += OnInputEvent;
            NativeInput.onDeviceChange += OnDeviceChange;
        }

        private bool Accepts(InputDevice device)
        {
            if (disposed || !actions || device == null || !device.added || !device.enabled || paired?.Invoke(device) == false) return false;
            var filter = actions.devices;
            if (!filter.HasValue) return true;
            foreach (var candidate in filter.Value)
                if (candidate == device) return true;
            return false;
        }

        /// <summary>Configures initial platform presentation before any player input arrives (e.g. Touch on mobile).</summary>
        public bool SetInitialPresentation(InputDeviceFamily family, GamepadGlyphStyle glyphStyle = GamepadGlyphStyle.Auto)
        {
            if (disposed || Devices.HasIntent) return false;
            bool changed = Devices.SetInitialPresentation(family, glyphStyle);
            if (family == InputDeviceFamily.Touch)
                SetPointerMode(true);
            return changed;
        }

        /// <summary>Records explicit touch intent, including UGUI virtual sticks/buttons without an InputControl.</summary>
        public bool RecordTouchIntent(InputDevice touchDevice = null) =>
            RecordTouchIntent(touchDevice, double.NaN);

        /// <summary>Records explicit touch intent with an optional monotonic event timestamp for hardware arbitration.</summary>
        public bool RecordTouchIntent(InputDevice touchDevice, double eventTime)
        {
            if (disposed || Bindings.IsCapturing) return false;
            if (touchDevice != null && !Accepts(touchDevice)) return false;
            if (!Devices.RecordTouchIntent(touchDevice, eventTime)) return false;
            if (touchDevice != null) RememberRecent(touchDevice);
            SetPointerMode(true);
            return true;
        }

        /// <summary>Returns the most recently used or paired device matching the requested Input System layout.</summary>
        public InputDevice GetDeviceForLayout(string layout)
        {
            if (disposed || string.IsNullOrWhiteSpace(layout)) return null;
            for (int i = recent.Count - 1; i >= 0; --i)
            {
                var candidate = recent[i];
                if (Accepts(candidate) && InputDevicePresentationTracker.MatchesLayout(candidate, layout))
                    return candidate;
            }
            var filter = actions ? actions.devices : null;
            if (filter.HasValue)
            {
                foreach (var candidate in filter.Value)
                    if (Accepts(candidate) && InputDevicePresentationTracker.MatchesLayout(candidate, layout))
                        return candidate;
                return null;
            }
            foreach (var candidate in NativeInput.devices)
                if (Accepts(candidate) && InputDevicePresentationTracker.MatchesLayout(candidate, layout))
                    return candidate;
            return null;
        }

        public bool TryGetRecentDevice<T>(out T device) where T : InputDevice
        {
            device = null;
            if (disposed) return false;
            for (int i = recent.Count - 1; i >= 0; --i)
            {
                if (recent[i] is T typed && Accepts(typed))
                {
                    device = typed;
                    return true;
                }
            }
            foreach (var candidate in NativeInput.devices)
            {
                if (candidate is T typed && Accepts(typed))
                {
                    device = typed;
                    return true;
                }
            }
            return false;
        }

        private void OnInputEvent(InputEventPtr evt, InputDevice device)
        {
            if (disposed || !ObserveUnboundHardwareIntent || Bindings.IsCapturing || device == null ||
                !evt.valid || evt.handled || !Accepts(device) ||
                (!evt.IsA<StateEvent>() && !evt.IsA<DeltaStateEvent>()))
                return;

            double eventTime = evt.time > 0 ? evt.time : InputState.currentTime;
            if (device is Keyboard keyboard)
            {
                foreach (var control in evt.EnumerateChangedControls(device, 0.0001f))
                {
                    if (control is ButtonControl button && button != keyboard.anyKey && !button.synthetic && !button.noisy &&
                        button.ReadValueFromEvent(evt, out float value) && value >= button.pressPointOrDefault)
                    {
                        RecordIntent(button, value, eventTime);
                        return;
                    }
                }
                return;
            }

            if (device is Mouse mouse)
            {
                foreach (var control in evt.EnumerateChangedControls(device, 0.0001f))
                {
                    if (control is ButtonControl button && !button.synthetic && !button.noisy &&
                        button.ReadValueFromEvent(evt, out float value) && value >= button.pressPointOrDefault)
                    {
                        RecordIntent(button, value, eventTime);
                        return;
                    }
                    if (control == mouse.scroll && mouse.scroll.ReadValueFromEvent(evt, out Vector2 scroll) &&
                        scroll.sqrMagnitude >= 0.0001f)
                    {
                        RecordIntent(mouse.scroll, scroll.magnitude, eventTime);
                        return;
                    }
                    if (control.parent == mouse.scroll && control is AxisControl scrollAxis &&
                        scrollAxis.ReadValueFromEvent(evt, out float scrollValue) && Mathf.Abs(scrollValue) >= 0.01f)
                    {
                        RecordIntent(scrollAxis, Mathf.Abs(scrollValue), eventTime);
                        return;
                    }
                }
                return;
            }

            if (device is Gamepad or Joystick)
            {
                foreach (var control in evt.EnumerateChangedControls(device, 0.0001f))
                {
                    if (control.noisy) continue;
                    if (control.parent is StickControl parentStick && !parentStick.noisy &&
                        parentStick.ReadValueFromEvent(evt, out Vector2 parentStickValue) &&
                        parentStickValue.magnitude >= 0.5f)
                    {
                        RecordIntent(parentStick, parentStickValue.magnitude, eventTime);
                        return;
                    }
                    if (control is ButtonControl button && !button.synthetic && control.parent is not StickControl &&
                        button.ReadValueFromEvent(evt, out float value) && value >= button.pressPointOrDefault)
                    {
                        RecordIntent(button, value, eventTime);
                        return;
                    }
                    if (control is StickControl stick &&
                        stick.ReadValueFromEvent(evt, out Vector2 stickValue) && stickValue.magnitude >= 0.5f)
                    {
                        RecordIntent(stick, stickValue.magnitude, eventTime);
                        return;
                    }
                    if (control is AxisControl axis && !axis.synthetic && control.parent is not (StickControl or DpadControl) &&
                        axis.ReadValueFromEvent(evt, out float axisValue) && Mathf.Abs(axisValue) >= 0.5f)
                    {
                        RecordIntent(axis, Mathf.Abs(axisValue), eventTime);
                        return;
                    }
                }
                return;
            }

            if (device is Touchscreen)
            {
                foreach (var control in evt.EnumerateChangedControls(device, 0.0001f))
                {
                    if (control is ButtonControl button && !button.noisy &&
                        InputDevicePresentationTracker.IsDeliberatePointerIntent(button) &&
                        button.ReadValueFromEvent(evt, out float value) && value >= button.pressPointOrDefault)
                    {
                        RecordIntent(button, value, eventTime);
                        return;
                    }
                }
            }
        }

        private void OnAction(InputAction.CallbackContext context)
        {
            if (!context.performed || context.control == null) return;
            var magnitude = context.control.EvaluateMagnitude();
            if (magnitude > 0) RecordIntent(context.control, magnitude, context.time > 0 ? context.time : double.NaN);
        }

        /// <summary>For controls handled outside the asset, e.g. an explicit virtual button.</summary>
        public bool RecordIntent(InputControl control, float magnitude) =>
            RecordIntent(control, magnitude, double.NaN);

        /// <summary>For controls handled outside the asset with an optional monotonic event timestamp.</summary>
        public bool RecordIntent(InputControl control, float magnitude, double eventTime)
        {
            if (disposed || Bindings.IsCapturing || !Devices.TryRecordIntent(control, magnitude, eventTime)) return false;
            var device = control.device;
            RememberRecent(device);
            SetPointerMode(device is Pointer);
            return true;
        }

        private void RememberRecent(InputDevice device)
        {
            if (recent.Count == 0 || recent[recent.Count - 1] != device)
            {
                recent.Remove(device);
                recent.Add(device);
            }
        }

        private void SetPointerMode(bool pointer)
        {
            if (pointer == PointerMode) return;
            PointerMode = pointer;
            PointerModeChanged?.Invoke(pointer);
        }

        private void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (disposed || change is not (InputDeviceChange.Disconnected or InputDeviceChange.Removed or InputDeviceChange.Disabled)) return;
            recent.Remove(device);
            if (device != Devices.Device) return;
            var fallback = recent.FindLast(Accepts);
            Devices.DeviceRemoved(device, fallback);
            if (fallback != null) SetPointerMode(fallback is Pointer);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            NativeInput.onEvent -= OnInputEvent;
            NativeInput.onDeviceChange -= OnDeviceChange;
            foreach (var map in maps) map.actionTriggered -= OnAction;
            maps.Clear();
            recent.Clear();
            PointerModeChanged = null;
            Bindings.Dispose();
        }
    }
}
