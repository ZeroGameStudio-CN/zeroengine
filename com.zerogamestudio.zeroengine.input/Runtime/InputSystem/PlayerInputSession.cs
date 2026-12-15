using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;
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
        public event Action<bool> PointerModeChanged;

        public PlayerInputSession(InputActionAsset runtimeActions, Predicate<InputDevice> paired = null)
        {
            actions = runtimeActions ? runtimeActions : throw new ArgumentNullException(nameof(runtimeActions));
            this.paired = paired;
            Bindings = new InputBindingService(actions, Accepts);
            Devices = new InputDevicePresentationTracker { AcceptDevice = Accepts };
            foreach (var map in actions.actionMaps)
            {
                maps.Add(map);
                map.actionTriggered += OnAction;
            }
            NativeInput.onDeviceChange += OnDeviceChange;
        }

        private bool Accepts(InputDevice device)
        {
            if (disposed || !actions || device == null || !device.added || paired?.Invoke(device) == false) return false;
            var filter = actions.devices;
            if (!filter.HasValue) return true;
            foreach (var candidate in filter.Value)
                if (candidate == device) return true;
            return false;
        }

        private void OnAction(InputAction.CallbackContext context)
        {
            if (!context.performed || context.control == null) return;
            var magnitude = context.control.EvaluateMagnitude();
            if (magnitude > 0) RecordIntent(context.control, magnitude);
        }

        /// <summary>For controls handled outside the asset, e.g. an explicit virtual button.</summary>
        public bool RecordIntent(InputControl control, float magnitude)
        {
            if (disposed || Bindings.IsCapturing || !Devices.TryRecordIntent(control, magnitude)) return false;
            var device = control.device;
            if (recent.Count == 0 || recent[recent.Count - 1] != device)
            {
                recent.Remove(device);
                recent.Add(device);
            }
            SetPointerMode(device);
            return true;
        }

        private void SetPointerMode(InputDevice device)
        {
            bool pointer = device is Pointer;
            if (pointer == PointerMode) return;
            PointerMode = pointer;
            PointerModeChanged?.Invoke(pointer);
        }

        private void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (disposed || change is not (InputDeviceChange.Disconnected or InputDeviceChange.Removed)) return;
            recent.Remove(device);
            if (device != Devices.Device) return;
            var fallback = recent.FindLast(Accepts);
            Devices.DeviceRemoved(device, fallback);
            if (fallback != null) SetPointerMode(fallback);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            NativeInput.onDeviceChange -= OnDeviceChange;
            foreach (var map in maps) map.actionTriggered -= OnAction;
            maps.Clear();
            recent.Clear();
            PointerModeChanged = null;
            Bindings.Dispose();
        }
    }
}
