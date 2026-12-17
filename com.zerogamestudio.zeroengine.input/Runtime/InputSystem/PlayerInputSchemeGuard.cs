using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Users;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.InputSystem
{
    /// <summary>
    /// Guards single-player PlayerInput control-scheme switching against mouse/touchpad/gyro drift,
    /// resting stick drift, and Steam Input mirrored-controller takeover.
    /// Disables Unity's built-in auto-switch while active and restores it on Dispose.
    /// </summary>
    public sealed class PlayerInputSchemeGuard : IDisposable
    {
        public const double DefaultMirroredGamepadSuppressionWindowSeconds = 0.5;
        public const float DefaultDeliberateGamepadThreshold = 0.5f;
        public const float DefaultPairedGamepadActiveThreshold = 0.25f;

        private sealed class GamepadActivityStamp
        {
            public bool HasValue;
            public double Time;
        }

        private struct PendingGamepadTakeover
        {
            public Gamepad PairedGamepad;
            public Gamepad CandidateGamepad;
            public InputControl CandidateControl;
            public float CandidateMagnitude;
            public double EventTime;
        }

        private static readonly ConditionalWeakTable<Gamepad, GamepadActivityStamp>.CreateValueCallback CreateStamp =
            static _ => new GamepadActivityStamp();

        private readonly PlayerInput playerInput;
        private readonly PlayerInputSession session;
        private readonly ConditionalWeakTable<Gamepad, GamepadActivityStamp> meaningfulGamepadInputTime = new();
        private readonly bool restoreAutoSwitch;
        private PendingGamepadTakeover? pendingGamepadTakeover;
        private bool disposed;

        public double MirroredGamepadSuppressionWindowSeconds { get; set; } = DefaultMirroredGamepadSuppressionWindowSeconds;
        public float DeliberateGamepadThreshold { get; set; } = DefaultDeliberateGamepadThreshold;
        public float PairedGamepadActiveThreshold { get; set; } = DefaultPairedGamepadActiveThreshold;
        public event Action<InputDevice> SchemeSwitched;

        public PlayerInputSchemeGuard(PlayerInput playerInput, PlayerInputSession session = null)
        {
            this.playerInput = playerInput ? playerInput : throw new ArgumentNullException(nameof(playerInput));
            this.session = session;
            restoreAutoSwitch = !playerInput.neverAutoSwitchControlSchemes;
            playerInput.neverAutoSwitchControlSchemes = true;

            InputUser.onUnpairedDeviceUsed += OnUnpairedDeviceUsed;
            NativeInput.onEvent += OnInputEvent;
            NativeInput.onAfterUpdate += ResolvePendingGamepadTakeover;
            InputUser.listenForUnpairedDeviceActivity++;
        }

        public void RecordMeaningfulGamepadInput(Gamepad gamepad, double eventTime)
        {
            if (gamepad == null) return;
            var stamp = meaningfulGamepadInputTime.GetValue(gamepad, CreateStamp);
            if (stamp.HasValue && stamp.Time >= eventTime) return;
            stamp.HasValue = true;
            stamp.Time = eventTime;
        }

        public bool ShouldSuppressGamepadTakeover(
            Gamepad pairedGamepad,
            InputControl incomingControl,
            InputEventPtr eventPtr)
        {
            if (pairedGamepad == null || incomingControl == null) return false;

            float incomingMagnitude = ReadIncomingMagnitude(incomingControl, eventPtr);
            if (incomingMagnitude < DeliberateGamepadThreshold)
                return true;

            double eventTime = eventPtr.valid ? eventPtr.time : InputState.currentTime;
            if (HasActiveGamepadInput(pairedGamepad, PairedGamepadActiveThreshold))
            {
                RecordMeaningfulGamepadInput(pairedGamepad, eventTime);
                return true;
            }

            return IsWithinPairedSuppressionWindow(pairedGamepad, eventTime);
        }

        public static Gamepad FindActivePairedGamepad(PlayerInput input)
        {
            if (!input) return null;
            foreach (var pairedDevice in input.devices)
            {
                if (pairedDevice is Gamepad { added: true, enabled: true } paired)
                    return paired;
            }
            return null;
        }

        public static bool IsDeliberateMouseControl(InputControl control, Mouse mouse)
        {
            if (control == null || mouse == null) return false;
            return control == mouse.leftButton ||
                   control == mouse.rightButton ||
                   control == mouse.middleButton ||
                   control == mouse.forwardButton ||
                   control == mouse.backButton ||
                   control == mouse.scroll || control.parent == mouse.scroll;
        }

        public static bool HasActiveGamepadInput(Gamepad gamepad, float activeThreshold = DefaultPairedGamepadActiveThreshold)
        {
            if (gamepad == null) return false;
            float sqThreshold = activeThreshold * activeThreshold;
            return gamepad.buttonSouth.isPressed || gamepad.buttonNorth.isPressed ||
                   gamepad.buttonEast.isPressed || gamepad.buttonWest.isPressed ||
                   gamepad.leftShoulder.isPressed || gamepad.rightShoulder.isPressed ||
                   gamepad.startButton.isPressed || gamepad.selectButton.isPressed ||
                   gamepad.leftStickButton.isPressed || gamepad.rightStickButton.isPressed ||
                   gamepad.dpad.up.isPressed || gamepad.dpad.down.isPressed ||
                   gamepad.dpad.left.isPressed || gamepad.dpad.right.isPressed ||
                   gamepad.leftTrigger.ReadValue() >= activeThreshold ||
                   gamepad.rightTrigger.ReadValue() >= activeThreshold ||
                   gamepad.leftStick.ReadValue().sqrMagnitude >= sqThreshold ||
                   gamepad.rightStick.ReadValue().sqrMagnitude >= sqThreshold;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            pendingGamepadTakeover = null;
            InputUser.onUnpairedDeviceUsed -= OnUnpairedDeviceUsed;
            NativeInput.onEvent -= OnInputEvent;
            NativeInput.onAfterUpdate -= ResolvePendingGamepadTakeover;
            InputUser.listenForUnpairedDeviceActivity--;
            if (restoreAutoSwitch && playerInput)
                playerInput.neverAutoSwitchControlSchemes = false;
            SchemeSwitched = null;
        }

        private void OnInputEvent(InputEventPtr evt, InputDevice device)
        {
            if (disposed || device is not Gamepad pad || !playerInput || !evt.valid ||
                (!evt.IsA<StateEvent>() && !evt.IsA<DeltaStateEvent>()))
                return;

            var paired = FindActivePairedGamepad(playerInput);
            if (!ReferenceEquals(paired, pad)) return;

            double eventTime = evt.time > 0 ? evt.time : InputState.currentTime;
            foreach (var control in evt.EnumerateChangedControls(pad, 0.0001f))
            {
                if (control.noisy) continue;
                float magnitude = control.parent is StickControl parentStick && !parentStick.noisy &&
                                  parentStick.ReadValueFromEvent(evt, out Vector2 stickValue)
                    ? stickValue.magnitude
                    : ReadIncomingMagnitude(control, evt);
                if (magnitude >= PairedGamepadActiveThreshold)
                {
                    RecordMeaningfulGamepadInput(pad, eventTime);
                    return;
                }
            }
        }

        private void OnUnpairedDeviceUsed(InputControl control, InputEventPtr eventPtr)
        {
            if (disposed || !playerInput || !playerInput.actions || !playerInput.inputIsActive || !PlayerInput.isSinglePlayer)
                return;
            if (session != null && session.Bindings.IsCapturing)
                return;

            switch (control.device)
            {
                case Gamepad gamepad:
                    float padMagnitude = ReadIncomingMagnitude(control, eventPtr);
                    if (padMagnitude < DeliberateGamepadThreshold)
                        return;

                    Gamepad activePairedGamepad = FindActivePairedGamepad(playerInput);
                    double eventTime = eventPtr.valid ? eventPtr.time : InputState.currentTime;
                    if (activePairedGamepad != null)
                    {
                        if (ShouldSuppressGamepadTakeover(activePairedGamepad, control, eventPtr))
                            return;

                        pendingGamepadTakeover = new PendingGamepadTakeover
                        {
                            PairedGamepad = activePairedGamepad,
                            CandidateGamepad = gamepad,
                            CandidateControl = control,
                            CandidateMagnitude = padMagnitude,
                            EventTime = eventTime
                        };
                        return;
                    }

                    CommitGamepadTakeover(gamepad, activePairedGamepad: null, eventTime, control, padMagnitude);
                    break;

                case Keyboard keyboard:
                    pendingGamepadTakeover = null;
                    if (Mouse.current != null)
                        playerInput.SwitchCurrentControlScheme(keyboard, Mouse.current);
                    else if (SupportsDeviceScheme(keyboard))
                        playerInput.SwitchCurrentControlScheme(keyboard);
                    else
                        return;
                    session?.RecordIntent(control, Mathf.Max(1f, ReadIncomingMagnitude(control, eventPtr)));
                    SchemeSwitched?.Invoke(keyboard);
                    break;

                case Mouse mouse when Keyboard.current != null && IsDeliberateMouseControl(control, mouse):
                    pendingGamepadTakeover = null;
                    playerInput.SwitchCurrentControlScheme(Keyboard.current, mouse);
                    session?.RecordIntent(control, Mathf.Max(1f, ReadIncomingMagnitude(control, eventPtr)));
                    SchemeSwitched?.Invoke(mouse);
                    break;
            }
        }

        private bool SupportsDeviceScheme(InputDevice device)
        {
            if (!playerInput || !playerInput.actions || device == null) return false;
            var matched = InputControlScheme.FindControlSchemeForDevices(
                new[] { device },
                playerInput.actions.controlSchemes,
                mustIncludeDevice: device);
            return matched.HasValue;
        }

        private void ResolvePendingGamepadTakeover()
        {
            if (disposed || !pendingGamepadTakeover.HasValue) return;
            var pending = pendingGamepadTakeover.Value;
            pendingGamepadTakeover = null;

            if (!playerInput || !playerInput.actions || !playerInput.inputIsActive || !PlayerInput.isSinglePlayer)
                return;
            if (session != null && session.Bindings.IsCapturing)
                return;
            if (pending.CandidateGamepad == null || !pending.CandidateGamepad.added || !pending.CandidateGamepad.enabled)
                return;

            Gamepad currentPaired = FindActivePairedGamepad(playerInput);
            if (currentPaired != pending.PairedGamepad)
                return;

            if (currentPaired != null)
            {
                if (HasActiveGamepadInput(currentPaired, PairedGamepadActiveThreshold))
                {
                    RecordMeaningfulGamepadInput(currentPaired, pending.EventTime);
                    return;
                }
                if (IsWithinPairedSuppressionWindow(currentPaired, pending.EventTime))
                    return;
            }

            CommitGamepadTakeover(pending.CandidateGamepad, currentPaired, pending.EventTime,
                pending.CandidateControl, pending.CandidateMagnitude);
        }

        private void CommitGamepadTakeover(Gamepad gamepad, Gamepad activePairedGamepad, double eventTime,
            InputControl control, float magnitude)
        {
            var user = playerInput.user;
            if (user.valid && (activePairedGamepad != null || user.lostDevices.Count > 0))
            {
                if (activePairedGamepad != null)
                    meaningfulGamepadInputTime.Remove(activePairedGamepad);
                user.UnpairDevices();
            }

            playerInput.SwitchCurrentControlScheme(gamepad);
            RecordMeaningfulGamepadInput(gamepad, eventTime);
            if (control != null)
                session?.RecordIntent(control, Mathf.Max(DeliberateGamepadThreshold, magnitude));
            else
                session?.Devices.RecordIntent(gamepad);
            SchemeSwitched?.Invoke(gamepad);
        }

        private bool IsWithinPairedSuppressionWindow(Gamepad pairedGamepad, double eventTime)
        {
            if (pairedGamepad == null) return false;
            if (meaningfulGamepadInputTime.TryGetValue(pairedGamepad, out var stamp) && stamp.HasValue)
            {
                double elapsed = eventTime - stamp.Time;
                if (elapsed <= MirroredGamepadSuppressionWindowSeconds)
                    return true;
            }
            return false;
        }

        private static float ReadIncomingMagnitude(InputControl control, InputEventPtr eventPtr)
        {
            if (control == null) return 0f;
            if (eventPtr.valid)
            {
                if (control is InputControl<float> floatControl &&
                    floatControl.ReadValueFromEvent(eventPtr, out float floatValue))
                    return Mathf.Abs(floatValue);
                if (control is InputControl<Vector2> vectorControl &&
                    vectorControl.ReadValueFromEvent(eventPtr, out Vector2 vectorValue))
                    return vectorValue.magnitude;
            }
            return control.EvaluateMagnitude();
        }
    }
}
