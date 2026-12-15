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
    }
}
