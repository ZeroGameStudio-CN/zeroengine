using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using ZeroEngine.InputSystem;

namespace ZeroEngine.InputHints
{
    /// <summary>Own for the lifetime of a hint row. Call Refresh after changing language, theme or touch artwork.</summary>
    public sealed class InputHintPresenter : IDisposable
    {
        private readonly InputBindingService bindings;
        private readonly InputDevicePresentationTracker devices;
        private readonly Guid actionId;
        private readonly Func<InputDeviceFamily, string> groupFor;
        private readonly IReadOnlyList<Image> slots;
        private readonly List<InputBinding> resolved = new();
        private bool disposed;

        public InputHintStyle Style { get; set; }
        public Sprite TouchIcon { get; set; }
        public Sprite Fallback { get; set; }
        public string Part { get; set; }
        public int Alternative { get; set; }
        /// <summary>Optional specific binding ID to display (resolving its single binding or owning modifier chord).</summary>
        public Guid BindingId { get; set; }
        public bool AutoHideEmptySlots { get; set; } = true;
        public Func<InputDevicePresentation, string> Variant { get; set; }
        /// <summary>Optional custom glyph override (e.g. game-specific hand-drawn sprites), passed as existingGlyph to InputHintView.</summary>
        public Func<InputHintBinding, InputDevicePresentation, Sprite> CustomGlyph { get; set; }
        /// <summary>Optional callback invoked after each slot is painted (slotIndex, image, binding, hasBinding).</summary>
        public Action<int, Image, InputHintBinding, bool> SlotRendered { get; set; }

        public InputHintPresenter(InputBindingService bindings, InputDevicePresentationTracker devices,
            Guid actionId, Func<InputDeviceFamily, string> groupFor, IReadOnlyList<Image> slots,
            InputHintStyle style, string part = null, Sprite touchIcon = null)
        {
            this.bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
            this.devices = devices ?? throw new ArgumentNullException(nameof(devices));
            this.groupFor = groupFor ?? throw new ArgumentNullException(nameof(groupFor));
            this.slots = slots ?? throw new ArgumentNullException(nameof(slots));
            this.actionId = actionId;
            Style = style;
            Part = part;
            TouchIcon = touchIcon;
            Refresh();
            bindings.Changed += Refresh;
            devices.Changed += OnPresentationChanged;
        }

        private void OnPresentationChanged(InputDevicePresentation _) => Refresh();

        /// <summary>Resolves a binding path against the layout-matched device from the tracker (e.g. Keyboard even while Mouse is active).</summary>
        public static bool TryResolveBinding(string effectivePath, InputDevicePresentationTracker devices, out InputHintBinding binding)
        {
            if (devices != null && TryInferPrimaryDeviceLayout(effectivePath, out string fastLayout))
            {
                var fastDevice = devices.ResolveDevice(fastLayout);
                if (fastDevice != null && InputHintBinding.TryResolve(effectivePath, out binding, fastDevice))
                    return true;
            }

            if (!InputHintBinding.TryResolve(effectivePath, out binding))
                return false;

            if (devices == null)
                return true;

            string layout = binding.IsDevice("Keyboard") ? "Keyboard"
                : binding.IsDevice("Gamepad") ? "Gamepad"
                : binding.IsDevice("Mouse") ? "Mouse"
                : binding.Layout;
            var device = devices.ResolveDevice(layout);
            if (device != null && InputHintBinding.TryResolve(effectivePath, out var localized, device))
                binding = localized;
            return true;
        }

        private static bool TryInferPrimaryDeviceLayout(string path, out string layout)
        {
            layout = null;
            if (string.IsNullOrWhiteSpace(path) || path[0] != '<' || path.IndexOf('<', 1) >= 0)
                return false;
            if (path.StartsWith("<Keyboard>/", StringComparison.OrdinalIgnoreCase)) { layout = "Keyboard"; return true; }
            if (path.StartsWith("<Mouse>/", StringComparison.OrdinalIgnoreCase)) { layout = "Mouse"; return true; }
            if (path.StartsWith("<Gamepad>/", StringComparison.OrdinalIgnoreCase)) { layout = "Gamepad"; return true; }
            return false;
        }

        public void Refresh()
        {
            if (disposed) return;
            var display = devices.Current;
            bool touch = display.Family == InputDeviceFamily.Touch;
            resolved.Clear();
            if (!touch)
            {
                string group = groupFor(display.Family);
                if (BindingId != Guid.Empty)
                    bindings.ResolveBindingGroup(actionId, BindingId, group, resolved);
                else
                    bindings.ResolveHint(actionId, group, resolved, Part, Alternative);
            }
            string variant = Variant?.Invoke(display) ?? display.GlyphStyle switch
            {
                GamepadGlyphStyle.PlayStation => "playstation",
                GamepadGlyphStyle.Nintendo => "nintendo",
                GamepadGlyphStyle.Xbox => "xbox",
                _ => null
            };

            for (int i = 0; i < slots.Count; ++i)
            {
                var image = slots[i];
                if (!image) continue;
                InputHintBinding hint = default;
                bool hasBinding = false;
                if (touch)
                {
                    InputHintView.SetSprite(image, i == 0 ? TouchIcon : null);
                }
                else if (i < resolved.Count && TryResolveBinding(resolved[i].effectivePath, devices, out hint))
                {
                    hasBinding = true;
                    Sprite custom = CustomGlyph?.Invoke(hint, display);
                    InputHintView.SetBinding(image, hint, Style, variant, existingGlyph: custom, empty: Fallback);
                }
                else
                {
                    InputHintView.SetSprite(image, i == 0 ? Fallback : null);
                }

                if (AutoHideEmptySlots)
                    InputHintView.SetVisible(image, image.sprite != null);
                SlotRendered?.Invoke(i, image, hint, hasBinding);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            bindings.Changed -= Refresh;
            devices.Changed -= OnPresentationChanged;
            SlotRendered = null;
            CustomGlyph = null;
        }
    }
}
