using System;
using UnityEngine.InputSystem;

namespace ZeroEngine.InputHints
{
    /// <summary>Identifies a control independently of its device-specific display text.</summary>
    public readonly struct InputHintBinding
    {
        private const InputControlPath.HumanReadableStringOptions OmitDevice =
            InputControlPath.HumanReadableStringOptions.OmitDevice;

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
