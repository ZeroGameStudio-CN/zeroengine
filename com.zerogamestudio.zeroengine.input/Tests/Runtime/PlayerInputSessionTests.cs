using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.InputSystem.Tests
{
    public sealed class PlayerInputSessionTests : InputTestFixture
    {
        [UnityTest]
        public IEnumerator PlayerSessionTracksRuntimeInputsWithoutChangingMapsAndFallsBackAfterRemoval()
        {
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Player");
            var jump = map.AddAction("Jump", InputActionType.Button, "<Keyboard>/space");
            var dash = map.AddAction("Dash", InputActionType.Button, "<Keyboard>/e");
            var keys = NativeInput.AddDevice<Keyboard>();
            var pad = NativeInput.AddDevice<Gamepad>();
            var otherPad = NativeInput.AddDevice<Gamepad>();
            var mouse = NativeInput.AddDevice<Mouse>();
            try
            {
                jump.AddBinding("<Gamepad>/buttonSouth", groups: "Pad");
                dash.AddBinding("<Mouse>/leftButton", groups: "Keys");
                asset.devices = new InputDevice[] { keys, mouse, pad };
                using var player = new PlayerInputSession(asset);
                Assert.That(map.enabled, Is.False);
                var modes = new List<bool>();
                player.PointerModeChanged += modes.Add;
                int performed = 0;
                jump.performed += _ => ++performed;
                map.Enable();
                yield return null;
                Assert.That(jump.controls, Does.Contain(keys.spaceKey));
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.Space));
                yield return null;
                Assert.That(performed, Is.EqualTo(1), "a runtime action performed");
                Assert.That(player.Devices.Device, Is.SameAs(keys));
                Assert.That(player.RecordIntent(mouse.delta, 32), Is.False);
                Assert.That(player.RecordIntent(otherPad.buttonSouth, 1), Is.False);
                NativeInput.QueueStateEvent(keys, new KeyboardState());
                NativeInput.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
                yield return null;
                Assert.That(player.PointerMode, Is.True);
                NativeInput.QueueStateEvent(mouse, new MouseState());
                NativeInput.QueueStateEvent(pad, new GamepadState().WithButton(GamepadButton.South));
                yield return null;
                Assert.That(player.Devices.Device, Is.SameAs(pad));
                NativeInput.RemoveDevice(pad);
                Assert.That(player.Devices.Device, Is.SameAs(mouse));
                Assert.That(modes, Is.EqualTo(new[] { true, false, true }));
                var results = new List<InputRebindResult>();
                player.Bindings.BeginCapture(jump.id, jump.bindings[0].id, null, results.Add);
                NativeInput.QueueStateEvent(otherPad, new GamepadState().WithButton(GamepadButton.North));
                yield return null;
                Assert.That(results, Is.Empty);
                player.Dispose();
                Assert.That(results[0].Status, Is.EqualTo(InputRebindStatus.Cancelled));
                Assert.That(jump.enabled && dash.enabled, Is.True);
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.E));
                yield return null;
                Assert.That(modes.Count, Is.EqualTo(3));
            }
            finally
            {
                map.Disable();
                Object.Destroy(asset);
                NativeInput.RemoveDevice(otherPad);
                if (pad.added) NativeInput.RemoveDevice(pad);
                NativeInput.RemoveDevice(mouse);
                NativeInput.RemoveDevice(keys);
            }
        }

        [UnityTest]
        public IEnumerator SessionSupportsInitialTouchExplicitTouchUnboundHardwareAndLayoutLookup()
        {
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Player");
            var jump = map.AddAction("Jump", InputActionType.Button, "<Keyboard>/space");
            var chord = map.AddAction("Inventory", InputActionType.Button);
            chord.AddCompositeBinding("OneModifier")
                .With("Modifier", "<Gamepad>/leftShoulder", groups: "Pad")
                .With("Binding", "<Gamepad>/buttonNorth", groups: "Pad");
            var keys = NativeInput.AddDevice<Keyboard>();
            var mouse = NativeInput.AddDevice<Mouse>();
            var pad = NativeInput.AddDevice<Gamepad>();
            try
            {
                asset.devices = new InputDevice[] { keys, mouse, pad };
                using var session = new PlayerInputSession(asset);
                Assert.That(session.SetInitialPresentation(InputDeviceFamily.Touch), Is.True);
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.Touch));
                Assert.That(session.PointerMode, Is.True);

                // Mouse movement drift must not leave Touch.
                NativeInput.QueueStateEvent(mouse, new MouseState { delta = new Vector2(24f, -12f), position = new Vector2(120f, 80f) });
                yield return null;
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.Touch));

                // Unbound keyboard key switches cleanly via event-driven observer.
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.F));
                yield return null;
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.KeyboardMouse));
                Assert.That(session.Devices.Device, Is.SameAs(keys));
                Assert.That(session.PointerMode, Is.False);

                // Unbound mouse scroll switches to PointerMode while Keyboard lookup still finds paired Keyboard.
                NativeInput.QueueStateEvent(keys, new KeyboardState());
                NativeInput.QueueStateEvent(mouse, new MouseState { scroll = new Vector2(0f, 120f) });
                yield return null;
                Assert.That(session.Devices.Device, Is.SameAs(mouse));
                Assert.That(session.PointerMode, Is.True);
                Assert.That(session.Devices.ResolveDevice("Keyboard"), Is.SameAs(keys));

                // Sub-threshold stick drift must not steal presentation.
                NativeInput.QueueStateEvent(mouse, new MouseState());
                NativeInput.QueueStateEvent(pad, new GamepadState { leftStick = new Vector2(0.2f, 0f) });
                yield return null;
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.KeyboardMouse));

                // Deliberate stick input switches to Gamepad.
                NativeInput.QueueStateEvent(pad, new GamepadState { leftStick = new Vector2(0.85f, 0f) });
                yield return null;
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.Gamepad));
                Assert.That(session.PointerMode, Is.False);

                // Explicit UGUI virtual touch (no InputDevice) switches back to Touch + PointerMode.
                Assert.That(session.RecordTouchIntent(), Is.True);
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.Touch));
                Assert.That(session.PointerMode, Is.True);

                // ResolveBindingGroup resolves OneModifier chord parts cleanly.
                var resolved = new List<InputBinding>();
                Assert.That(session.Bindings.ResolveBindingGroup(chord.id, chord.bindings[1].id, "Pad", resolved), Is.True);
                Assert.That(resolved.Count, Is.EqualTo(2));
                Assert.That(InputBindingService.IsModifierComposite(chord, 1, out int headerIndex), Is.True);
                Assert.That(headerIndex, Is.EqualTo(0));
            }
            finally
            {
                Object.Destroy(asset);
                if (pad.added) NativeInput.RemoveDevice(pad);
                if (mouse.added) NativeInput.RemoveDevice(mouse);
                if (keys.added) NativeInput.RemoveDevice(keys);
            }
        }

        [UnityTest]
        public IEnumerator SchemeGuardSuppressesDriftAndMirroredGamepadTakeover()
        {
            var host = new GameObject("GuardPlayer");
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Player");
            map.AddAction("Jump", InputActionType.Button, "<Keyboard>/space");
            asset.AddControlScheme(new InputControlScheme("Keyboard", new[]
            {
                new InputControlScheme.DeviceRequirement { controlPath = "<Keyboard>" },
                new InputControlScheme.DeviceRequirement { controlPath = "<Mouse>" }
            }));
            asset.AddControlScheme(new InputControlScheme("Gamepad", new[]
            {
                new InputControlScheme.DeviceRequirement { controlPath = "<Gamepad>" }
            }));
            var keys = NativeInput.AddDevice<Keyboard>();
            var mouse = NativeInput.AddDevice<Mouse>();
            var padA = NativeInput.AddDevice<Gamepad>();
            var padB = NativeInput.AddDevice<Gamepad>();
            try
            {
                var playerInput = host.AddComponent<PlayerInput>();
                playerInput.actions = asset;
                playerInput.defaultControlScheme = "Gamepad";
                playerInput.SwitchCurrentControlScheme(padA);
                using var session = new PlayerInputSession(playerInput.actions);
                using var guard = new PlayerInputSchemeGuard(playerInput, session);
                Assert.That(playerInput.neverAutoSwitchControlSchemes, Is.True);

                // Sub-threshold stick drift on padB is suppressed.
                NativeInput.QueueStateEvent(padB, new GamepadState { leftStick = new Vector2(0.2f, 0f) });
                yield return null;
                Assert.That(PlayerInputSchemeGuard.FindActivePairedGamepad(playerInput), Is.SameAs(padA));

                // Active paired padA suppresses mirror takeover within suppression window.
                guard.RecordMeaningfulGamepadInput(padA, InputState.currentTime);
                Assert.That(guard.ShouldSuppressGamepadTakeover(padA, padB.buttonSouth, default), Is.True);

                // Mouse movement drift must not switch away from Gamepad.
                NativeInput.QueueStateEvent(mouse, new MouseState { delta = new Vector2(50f, 50f), position = new Vector2(400f, 300f) });
                yield return null;
                Assert.That(playerInput.currentControlScheme, Is.EqualTo("Gamepad"));

                // Deliberate mouse click switches to Keyboard/Mouse and immediately notifies session.
                NativeInput.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
                yield return null;
                Assert.That(playerInput.currentControlScheme, Is.EqualTo("Keyboard"));
                Assert.That(session.Devices.Current.Family, Is.EqualTo(InputDeviceFamily.KeyboardMouse));
                Assert.That(session.PointerMode, Is.True);

                guard.Dispose();
                Assert.That(playerInput.neverAutoSwitchControlSchemes, Is.False);
            }
            finally
            {
                Object.Destroy(host);
                Object.Destroy(asset);
                if (padB.added) NativeInput.RemoveDevice(padB);
                if (padA.added) NativeInput.RemoveDevice(padA);
                if (mouse.added) NativeInput.RemoveDevice(mouse);
                if (keys.added) NativeInput.RemoveDevice(keys);
            }
        }
    }
}
