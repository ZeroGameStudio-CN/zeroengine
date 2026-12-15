using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using ZeroEngine.InputSystem;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.InputHints.Tests
{
    public sealed class InputHintPresenterTests
    {
        [TestCase("Pixel", "xbox")]
        [TestCase("Pixel", "playstation")]
        [TestCase("Standard", "xbox")]
        [TestCase("Standard", "playstation")]
        [TestCase("Standard", "nintendo")]
        [TestCase("Standard", "steamdeck")]
        public void PresetPreservesSerializedFontKeycapsAndControllerGlyphs(string preset, string variant)
        {
            var style = UnityEditor.AssetDatabase.LoadAssetAtPath<InputHintStyle>(
                $"Packages/com.zerogamestudio.zeroengine.input-hints/Runtime/Presets/ZE {preset} Input Hints.asset");
            Assert.That(style && style.Keycap, Is.True);
            using var data = new UnityEditor.SerializedObject(style);
            Assert.That(data.FindProperty("font").objectReferenceValue, Is.Not.Null);
            var glyphs = data.FindProperty("glyphs");
            Assert.That(glyphs.arraySize, Is.GreaterThan(0));
            for (int index = 0; index < glyphs.arraySize; ++index)
            {
                var entry = glyphs.GetArrayElementAtIndex(index);
                if (entry.FindPropertyRelative("variant").stringValue != variant) continue;
                Assert.That(entry.FindPropertyRelative("sprite").objectReferenceValue, Is.Not.Null,
                    entry.FindPropertyRelative("controlId").stringValue);
            }
            Assert.That(InputHintBinding.TryResolve("<Gamepad>/buttonSouth", out var hint), Is.True);
            Assert.That(style.FindGlyph(hint, variant), Is.Not.Null);
        }

        [Test]
        public void ActiveSchemeAndOverrideRefreshImmediatelyAndTouchClearsGlyph()
        {
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var action = asset.AddActionMap("Play").AddAction("Jump", InputActionType.Button);
            action.AddBinding("<Keyboard>/q", groups: "Keys");
            action.AddBinding("<Gamepad>/buttonSouth", groups: "Pad");
            var image = new GameObject("key", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var pad = NativeInput.AddDevice<Gamepad>();
            var keyboard = NativeInput.AddDevice<Keyboard>();
            var touch = NativeInput.AddDevice<Touchscreen>();
            using var service = new InputBindingService(asset);
            try
            {
                var style = UnityEditor.AssetDatabase.LoadAssetAtPath<InputHintStyle>(
                    "Packages/com.zerogamestudio.zeroengine.input-hints/Runtime/Presets/ZE Pixel Input Hints.asset");
                Assert.That(style, Is.Not.Null);
                var tracker = new InputDevicePresentationTracker();
                tracker.RecordIntent(keyboard);
                using var presenter = new InputHintPresenter(service, tracker, action.id,
                    family => family == InputDeviceFamily.Gamepad ? "Pad" : "Keys", new[] { image }, style);
                var q = image.sprite;
                Assert.That(q, Is.Not.Null);
                Assert.That(service.TryApplyOverride(action.id, action.bindings[0].id, "<Keyboard>/j").Success, Is.True);
                Assert.That(image.sprite, Is.Not.SameAs(q));
                var j = image.sprite;
                tracker.RecordIntent(pad);
                Assert.That(image.enabled && image.sprite && image.sprite != j, Is.True);
                tracker.RecordIntent(touch);
                Assert.That(image.enabled, Is.False);
                tracker.RecordIntent(keyboard);
                Assert.That(image.sprite, Is.SameAs(j));
                presenter.Dispose();
                tracker.RecordIntent(touch);
                Assert.That(image.enabled, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(image.gameObject);
                Object.DestroyImmediate(asset);
                NativeInput.RemoveDevice(pad);
                NativeInput.RemoveDevice(keyboard);
                NativeInput.RemoveDevice(touch);
            }
        }
    }
}
