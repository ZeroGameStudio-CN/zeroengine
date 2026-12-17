using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ZeroEngine.InputHints
{
    /// <summary>
    /// Updates live directional D-pad and right-stick artwork on a gamepad diagram based on active gamepad input.
    /// </summary>
    public sealed class GamepadDiagramController : MonoBehaviour
    {
        public const string DpadPath = "<Gamepad>/dpad";
        public const string RightStickPath = "<Gamepad>/rightStick";

        private Image dpadImage;
        private Image stickImage;
        private Gamepad device;
        private Func<Gamepad> deviceProvider;
        private Action<Image, string> renderHint;
        private Func<(Color idle, Color active, Color directionAccent)> paletteProvider;
        private Func<object> hintSourceVersionProvider;
        private object lastHintSourceVersion;
        private string dpadState;
        private string stickState;

        public void Configure(
            Image dpadImage,
            Image stickImage,
            Func<Gamepad> deviceProvider,
            Action<Image, string> renderHint,
            Func<(Color idle, Color active, Color directionAccent)> paletteProvider = null,
            Func<object> hintSourceVersionProvider = null)
        {
            this.dpadImage = dpadImage;
            this.stickImage = stickImage;
            this.deviceProvider = deviceProvider;
            this.renderHint = renderHint ?? throw new ArgumentNullException(nameof(renderHint));
            this.paletteProvider = paletteProvider;
            this.hintSourceVersionProvider = hintSourceVersionProvider;
            dpadState = null;
            stickState = null;
            if (isActiveAndEnabled)
                Refresh();
        }

        private void OnEnable()
        {
            dpadState = null;
            stickState = null;
            Refresh();
        }

        private void Update() => Refresh();

        public void Refresh()
        {
            if (renderHint == null) return;
            var currentVersion = hintSourceVersionProvider?.Invoke();
            var currentDevice = deviceProvider?.Invoke();
            if (currentDevice != null && (!currentDevice.added || !currentDevice.enabled))
                currentDevice = null;
            if (currentDevice != device || !Equals(currentVersion, lastHintSourceVersion))
            {
                device = currentDevice;
                lastHintSourceVersion = currentVersion;
                dpadState = null;
                stickState = null;
            }

            var activeDevice = device != null && device.added && device.enabled ? device : null;
            Draw(dpadImage, DpadPath, Direction(activeDevice?.dpad.ReadValue() ?? Vector2.zero), ref dpadState);
            var stick = activeDevice?.rightStickButton.isPressed == true
                ? "Press"
                : Direction(activeDevice?.rightStick.ReadValue() ?? Vector2.zero);
            Draw(stickImage, RightStickPath, stick, ref stickState);
        }

        private void Draw(Image image, string path, string state, ref string previous)
        {
            if (!image || state == previous) return;
            previous = state;
            renderHint(image, path + state);
            var (idle, active, directionAccent) = paletteProvider != null
                ? paletteProvider()
                : (Color.black, Color.white, Color.white);
            var tint = state.Length > 0 ? active : idle;
            image.color = state.StartsWith("/", StringComparison.Ordinal)
                ? DirectionTint(tint, directionAccent)
                : tint;
        }

        public static bool HasDirectionArtwork(string path) => path != null &&
            (path.IndexOf("/dpad/", StringComparison.OrdinalIgnoreCase) >= 0 ||
             path.IndexOf("/leftStick/", StringComparison.OrdinalIgnoreCase) >= 0 ||
             path.IndexOf("/rightStick/", StringComparison.OrdinalIgnoreCase) >= 0);

        public static Color DirectionTint(Color stateColor, Color accentColor)
        {
            accentColor.a = stateColor.a;
            return accentColor;
        }

        public static string Direction(Vector2 value)
        {
            if (value.sqrMagnitude < .25f) return string.Empty;
            if (Mathf.Abs(value.x) > Mathf.Abs(value.y))
                return value.x > 0f ? "/right" : "/left";
            return value.y > 0f ? "/up" : "/down";
        }
    }
}
