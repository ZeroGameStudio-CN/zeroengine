using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using ZeroEngine.InputSystem;
using ZeroEngine.PlayerSettings.UI;
using ZeroEngine.UI;

namespace ZeroEngine.PlayerSettings.Tests
{
    public sealed class SettingsRebindRowControllerTests
    {
        [Test]
        public void CancelAndRecycleReleaseOriginalInputAndFocusOnce()
        {
            var root = new GameObject("Controls", typeof(RectTransform));
            var ev = new GameObject("events", typeof(EventSystem)).GetComponent<EventSystem>();
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Test");
            var action = map.AddAction("Jump", InputActionType.Button);
            action.AddBinding("<Keyboard>/q", groups: "Keyboard");
            using var service = new InputBindingService(asset);
            try
            {
                var scope = UIFocusScope.For(root.transform);
                scope.Configure(ev);
                var builder = new SettingsRebindUiLayoutBuilder((RectTransform)root.transform);
                var shell = builder.BuildShell("Controls", "Choose");
                var row = builder.CreateBindingRow(shell, "Jump", "Jump", "Default");
                var controller = SettingsRebindRowController.Bind(row, service, action.id, action.bindings[0].id);
                action.Enable();
                int cancelled = 0;
                controller.Result += r => { if (r.Status == InputRebindStatus.Cancelled) ++cancelled; };
                controller.Begin();
                Assert.That(controller.Capturing, Is.True);
                Assert.That(ev.sendNavigationEvents, Is.False);
                Assert.That(action.enabled, Is.False);
                controller.Cancel();
                Assert.That(cancelled, Is.EqualTo(1));
                Assert.That(action.enabled && ev.sendNavigationEvents && scope.Active, Is.True);
                Assert.That(ev.currentSelectedGameObject, Is.SameAs(row.BindingButton.gameObject));
                controller.Begin();
                scope.Suspend();
                controller.Unbind();
                Assert.That(scope.Active, Is.False, "a modal still owns the parent pause");
                scope.Resume();
                Assert.That(scope.Active, Is.True);
                Assert.That(cancelled, Is.EqualTo(1), "no callback to a released row");
                Assert.That(service.IsCapturing, Is.False);
                Assert.That(action.enabled && ev.sendNavigationEvents, Is.True);
                Assert.That(service.SaveOverrides(), Is.Empty);
                string text = row.BindingText.text;
                var attached = SettingsRebindRowController.BindButton(row.BindingButton, service, action.id, action.bindings[0].id);
                row.BindingButton.onClick.Invoke();
                Assert.That(attached.Capturing, Is.True);
                attached.Cancel();
                attached.Unbind();
                row.BindingButton.onClick.Invoke();
                Assert.That(service.IsCapturing, Is.False);
                Assert.That(row.BindingText.text, Is.EqualTo(text));
            }
            finally
            {
                service.CancelCapture();
                asset.Disable();
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(ev.gameObject);
            }
        }
    }
}
