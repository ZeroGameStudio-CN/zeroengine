using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ZeroEngine.InputHints
{
    /// <summary>Identifies a control independently of its device-specific display text.</summary>
    public readonly struct InputHintBinding
    {
        private const int MaxResolveCacheEntries = 512;
        private const InputControlPath.HumanReadableStringOptions OmitDevice =
            InputControlPath.HumanReadableStringOptions.OmitDevice;

        private readonly struct ResolveCacheKey : IEquatable<ResolveCacheKey>
        {
            private readonly string bindingPath;
            private readonly int deviceId;
            private readonly string deviceLayout;
            private readonly string keyboardLayout;

            public ResolveCacheKey(string bindingPath, int deviceId, string deviceLayout, string keyboardLayout)
            {
                this.bindingPath = bindingPath;
                this.deviceId = deviceId;
                this.deviceLayout = deviceLayout;
                this.keyboardLayout = keyboardLayout;
            }

            public bool Equals(ResolveCacheKey other) =>
                deviceId == other.deviceId &&
                string.Equals(bindingPath, other.bindingPath, StringComparison.Ordinal) &&
                string.Equals(deviceLayout, other.deviceLayout, StringComparison.Ordinal) &&
                string.Equals(keyboardLayout, other.keyboardLayout, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is ResolveCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = StringComparer.Ordinal.GetHashCode(bindingPath ?? string.Empty);
                    h = (h * 397) ^ deviceId;
                    h = (h * 397) ^ StringComparer.Ordinal.GetHashCode(deviceLayout ?? string.Empty);
                    h = (h * 397) ^ StringComparer.Ordinal.GetHashCode(keyboardLayout ?? string.Empty);
                    return h;
                }
            }
        }

        private readonly struct CachedResolveEntry
        {
            public readonly bool Found;
            public readonly InputHintBinding Binding;

            public CachedResolveEntry(bool found, InputHintBinding binding)
            {
                Found = found;
                Binding = binding;
            }
        }

        private static readonly object ResolveCacheLock = new();
        private static readonly Dictionary<ResolveCacheKey, CachedResolveEntry> ResolveCache = new();
        private static bool hooksRegistered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetResolveCache()
        {
            lock (ResolveCacheLock)
            {
                ResolveCache.Clear();
                if (hooksRegistered)
                {
                    UnityEngine.InputSystem.InputSystem.onDeviceChange -= OnInputDeviceChanged;
                    UnityEngine.InputSystem.InputSystem.onLayoutChange -= OnInputLayoutChanged;
                    hooksRegistered = false;
                }
            }
        }

        private static void EnsureCacheInvalidationHooks()
        {
            if (hooksRegistered) return;
            hooksRegistered = true;
            UnityEngine.InputSystem.InputSystem.onDeviceChange += OnInputDeviceChanged;
            UnityEngine.InputSystem.InputSystem.onLayoutChange += OnInputLayoutChanged;
        }

        private static void OnInputDeviceChanged(InputDevice _, InputDeviceChange __) => ResetResolveCache();
        private static void OnInputLayoutChanged(string _, InputControlLayoutChange __) => ResetResolveCache();

        private InputHintBinding(string layout, string controlPath, string displayName, string label)
        {
            Layout = layout;
            ControlPath = controlPath;
            DisplayName = displayName;
            Label = label;
        }

        public string Layout { get; }
        public string ControlPath { get; }
        public string DisplayName { get; }
        public string Label { get; }

        public string ControlId
        {
            get
            {
                if (string.IsNullOrEmpty(Layout) || string.IsNullOrEmpty(ControlPath))
                    return string.Empty;

                var layout = Layout;
                if (IsDevice("Keyboard")) layout = "Keyboard";
                else if (IsDevice("Mouse")) layout = "Mouse";
                else if (IsDevice("Gamepad")) layout = "Gamepad";
                return layout + "/" + ControlPath;
            }
        }

        public bool IsDevice(string layout)
        {
            return !string.IsNullOrEmpty(Layout) &&
                   (string.Equals(Layout, layout, StringComparison.OrdinalIgnoreCase) ||
                    UnityEngine.InputSystem.InputSystem.IsFirstLayoutBasedOnSecond(Layout, layout));
        }

        public static bool TryResolve(string bindingPath, out InputHintBinding binding, InputDevice device = null)
        {
            binding = default;
            if (string.IsNullOrWhiteSpace(bindingPath)) return false;

            bool cacheable = device == null || device.added;
            ResolveCacheKey cacheKey = default;
            if (cacheable)
            {
                string kbLayout = device is Keyboard kb ? (kb.keyboardLayout ?? string.Empty) : string.Empty;
                cacheKey = new ResolveCacheKey(
                    bindingPath,
                    device != null ? device.deviceId : 0,
                    device != null ? (device.layout ?? string.Empty) : string.Empty,
                    kbLayout);
                lock (ResolveCacheLock)
                {
                    EnsureCacheInvalidationHooks();
                    if (ResolveCache.TryGetValue(cacheKey, out var cached))
                    {
                        binding = cached.Binding;
                        return cached.Found;
                    }
                }
            }

            bool found = TryResolveUncached(bindingPath, out binding, device);
            if (cacheable)
            {
                lock (ResolveCacheLock)
                {
                    if (ResolveCache.Count >= MaxResolveCacheEntries)
                        ResolveCache.Clear();
                    ResolveCache[cacheKey] = new CachedResolveEntry(found, binding);
                }
            }
            return found;
        }

        private static bool TryResolveUncached(string bindingPath, out InputHintBinding binding, InputDevice device)
        {
            binding = default;
            string display = InputControlPath.ToHumanReadableString(
                bindingPath, out var layout, out var path, OmitDevice, device);

            if (string.IsNullOrEmpty(layout) || string.IsNullOrEmpty(path))
                return false;

            string label = InputControlPath.ToHumanReadableString(
                bindingPath, OmitDevice | InputControlPath.HumanReadableStringOptions.UseShortNames, device);
            var descriptor = new InputHintBinding(layout, path, display, display);
            binding = new InputHintBinding(layout, path, display, descriptor.FormatLabel(label));
            return true;
        }

        private string FormatLabel(string shortName)
        {
            if (IsDevice("Keyboard"))
            {
                return ControlPath.ToLowerInvariant() switch
                {
                    "leftalt" or "rightalt" or "alt" => "ALT",
                    "leftctrl" or "rightctrl" or "ctrl" => "CTRL",
                    "leftshift" or "rightshift" or "shift" => "SHIFT",
                    "printscreen" => "PrtSc",
                    "scrolllock" => "ScrLk",
                    "rightmeta" => "R Meta",
                    "leftmeta" => "L Meta",
                    "numpadenter" => "NumEnt",
                    "numpadperiod" => "Num.",
                    "numpaddivide" => "Num/",
                    "numpadmultiply" => "Num*",
                    "numpadminus" => "Num-",
                    "numpadplus" => "Num+",
                    _ when ControlPath.Length == 7 &&
                           ControlPath.StartsWith("numpad", StringComparison.OrdinalIgnoreCase) => "Num" + ControlPath[6],
                    _ => PreferLabel(shortName)
                };
            }

            if (IsDevice("Mouse"))
            {
                return ControlPath.ToLowerInvariant() switch
                {
                    "leftbutton" => "M1",
                    "rightbutton" => "M2",
                    "middlebutton" => "M3",
                    "backbutton" => "M4",
                    "forwardbutton" => "M5",
                    _ => PreferLabel(shortName)
                };
            }

            return PreferLabel(shortName);
        }

        private string PreferLabel(string shortName)
        {
            if (!string.IsNullOrWhiteSpace(shortName)) return shortName;
            return string.IsNullOrWhiteSpace(DisplayName) ? ControlPath : DisplayName;
        }
    }
}
