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
        public Func<InputDevicePresentation, string> Variant { get; set; }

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

        public void Refresh()
        {
            if (disposed) return;
            var display = devices.Current;
            bool touch = display.Family == InputDeviceFamily.Touch;
            resolved.Clear();
            if (!touch) bindings.ResolveHint(actionId, groupFor(display.Family), resolved, Part, Alternative);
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
                if (touch)
                    InputHintView.SetSprite(image, i == 0 ? TouchIcon : null);
                else if (i < resolved.Count && InputHintBinding.TryResolve(resolved[i].effectivePath, out var hint, devices.Device))
                    InputHintView.SetBinding(image, hint, Style, variant, empty: Fallback);
                else
                    InputHintView.SetSprite(image, i == 0 ? Fallback : null);
                InputHintView.SetVisible(image, image.sprite != null);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            bindings.Changed -= Refresh;
            devices.Changed -= OnPresentationChanged;
        }
    }
}
