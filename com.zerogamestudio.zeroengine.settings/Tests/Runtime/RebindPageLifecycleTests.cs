using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using ZeroEngine.InputSystem;
using ZeroEngine.PlayerSettings.UI;
using ZeroEngine.UI;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.PlayerSettings.Tests
{
    public sealed class RebindPageLifecycleTests : InputTestFixture
    {
        [UnityTest]
        public IEnumerator CaptureSwapCancelReloadThenDisableReturnsControlToPlayer()
        {
            var root = new GameObject("Controls", typeof(RectTransform));
            var ev = new GameObject("Events", typeof(EventSystem)).GetComponent<EventSystem>();
            var keys = NativeInput.AddDevice<Keyboard>();
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Play");
            var jump = map.AddAction("Jump", InputActionType.Button, "<Keyboard>/q");
            var dash = map.AddAction("Dash", InputActionType.Button, "<Keyboard>/e");
            using var service = new InputBindingService(asset);
            try
            {
                var scope = UIFocusScope.For(root.transform);
                scope.Configure(ev);
                var layout = new SettingsRebindUiLayoutBuilder((RectTransform)root.transform);
                var shell = layout.BuildShell("Controls", "Bind");
                var row = layout.CreateBindingRow(shell, "Jump", "Jump", "Reset");
                var other = layout.CreateBindingRow(shell, "Dash", "Dash", "Reset");
                int saves = 0, leaked = 0;
                string snapshot = null;
                var options = new InputRebindOptions
                {
                    AcceptDevice = d => d == keys,
                    RequireSwapConfirmation = true,
                    TrySave = edits =>
                    {
                        ++saves;
                        snapshot = service.SaveOverrides();
                        return edits.Count == 2;
                    }
                };
                var target = SettingsRebindRowController.Bind(row, service, jump.id, jump.bindings[0].id, options);
                SettingsRebindRowController.Bind(other, service, dash.id, dash.bindings[0].id, options);
                dash.performed += _ => ++leaked;
                map.Enable();
                yield return null;
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.E));
                yield return null;
                Assert.That(leaked, Is.EqualTo(1), "the same key triggers the player outside capture");
                NativeInput.QueueStateEvent(keys, new KeyboardState());
                yield return null;
                leaked = 0;
                string oldText = row.BindingText.text;
                string originalPeer = other.BindingText.text;
                row.BindingButton.onClick.Invoke();
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.E));
                yield return null;
                Assert.That(target.AwaitingConfirmation, Is.True);
                Assert.That(saves, Is.Zero);
                Assert.That(row.BindingText.text, Is.EqualTo(oldText));
                Assert.That(leaked, Is.Zero, "the capture key must not execute gameplay");
                NativeInput.QueueStateEvent(keys, new KeyboardState());
                yield return null;
                target.Cancel();
                Assert.That(service.HasPendingSwap, Is.False);
                Assert.That(ev.currentSelectedGameObject, Is.SameAs(row.BindingButton.gameObject));
                target.Begin();
                Assert.That(target.Capturing && service.IsCapturing, Is.True, "the second operation must be armed");
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.E));
                yield return null;
                Assert.That(target.AwaitingConfirmation, Is.True,
                    $"second capture pending={service.HasPendingSwap}, capturing={service.IsCapturing}, leaked={leaked}, saves={saves}");
                Assert.That(leaked, Is.Zero);
                target.ConfirmSwap();
                Assert.That(saves, Is.EqualTo(1));
                Assert.That(row.BindingText.text, Is.EqualTo(originalPeer));
                Assert.That(other.BindingText.text, Is.EqualTo(oldText));
                service.ResetAll();
                Assert.That(service.TryLoadOverrides(snapshot), Is.True);
                Assert.That(row.BindingText.text, Is.EqualTo(originalPeer));
                Assert.That(other.BindingText.text, Is.EqualTo(oldText));
                target.Begin();
                Assert.That(scope.Active || ev.sendNavigationEvents, Is.False);
                root.SetActive(false);
                yield return null;
                Assert.That(service.IsCapturing, Is.False);
                Assert.That(jump.enabled && ev.sendNavigationEvents, Is.True);
                root.SetActive(true);
                yield return null;
                Assert.That(scope.Active, Is.True);
                Assert.That(service.SaveOverrides(), Is.EqualTo(snapshot));
            }
            finally
            {
                root.SetActive(false);
                asset.Disable();
                NativeInput.RemoveDevice(keys);
                Object.Destroy(root);
                Object.Destroy(ev.gameObject);
                Object.Destroy(asset);
            }
            yield return null;
        }
    }
}
