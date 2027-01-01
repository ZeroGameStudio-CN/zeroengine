using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using ZeroEngine.Core;
using ZeroEngine.InputSystem;
using NativeInput = UnityEngine.InputSystem.InputSystem;
using Object = UnityEngine.Object;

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
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(InputHintPresenterTests).Assembly);
            Assert.That(pkg, Is.Not.Null);
            string samplesRoot = Path.Combine(pkg.resolvedPath, "Samples~", "PresetStyles");
            string presetPath = Path.Combine(samplesRoot, $"ZE {preset} Input Hints.asset");
            Assert.That(File.Exists(presetPath), Is.True, $"Missing sample preset at {presetPath}");

            string yaml = File.ReadAllText(presetPath);
            var keycapMatch = Regex.Match(yaml, @"keycap:\s*\{[^}]*guid:\s*([0-9a-f]{32})");
            var fontMatch = Regex.Match(yaml, @"font:\s*\{[^}]*guid:\s*([0-9a-f]{32})");
            Assert.That(keycapMatch.Success, Is.True, "Preset keycap GUID missing");
            Assert.That(fontMatch.Success, Is.True, "Preset font GUID missing");

            var sampleGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string metaPath in Directory.GetFiles(samplesRoot, "*.meta", SearchOption.AllDirectories))
            {
                var gm = Regex.Match(File.ReadAllText(metaPath), @"^guid:\s*([0-9a-f]{32})\s*$", RegexOptions.Multiline);
                if (gm.Success) sampleGuids.Add(gm.Groups[1].Value);
            }

            Assert.That(sampleGuids, Does.Contain(keycapMatch.Groups[1].Value), "Keycap atlas GUID missing in Samples~/PresetStyles");
            Assert.That(sampleGuids, Does.Contain(fontMatch.Groups[1].Value), "Font SDF GUID missing in Samples~/PresetStyles");
            Assert.That(yaml, Does.Contain($"variant: {variant}"), $"Missing variant '{variant}' in sample preset");
            Assert.That(InputHintBinding.TryResolve("<Gamepad>/buttonSouth", out var hint), Is.True);
            Assert.That(hint.ControlId, Is.EqualTo("Gamepad/buttonSouth"));
        }

        private static InputHintStyle CreateInMemoryStyle(out List<Object> owned)
        {
            var created = new List<Object>();
            owned = created;
            Sprite MakeSprite(Color c)
            {
                var tex = new Texture2D(4, 4);
                tex.SetPixel(0, 0, c);
                tex.Apply();
                var sp = Sprite.Create(tex, new Rect(0, 0, 4, 4), Vector2.one * 0.5f);
                created.Add(tex);
                created.Add(sp);
                return sp;
            }

            var style = ScriptableObject.CreateInstance<InputHintStyle>();
            created.Add(style);
            using var so = new UnityEditor.SerializedObject(style);
            so.FindProperty("keycap").objectReferenceValue = MakeSprite(Color.white);
            var glyphs = so.FindProperty("glyphs");
            (string id, string variant, Color col)[] entries =
            {
                ("Keyboard/q", "", Color.red),
                ("Keyboard/j", "", Color.green),
                ("Gamepad/buttonSouth", "xbox", Color.blue),
            };
            glyphs.arraySize = entries.Length;
            for (int i = 0; i < entries.Length; i++)
            {
                var el = glyphs.GetArrayElementAtIndex(i);
                el.FindPropertyRelative("controlId").stringValue = entries[i].id;
                el.FindPropertyRelative("variant").stringValue = entries[i].variant;
                el.FindPropertyRelative("sprite").objectReferenceValue = MakeSprite(entries[i].col);
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            return style;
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
            var style = CreateInMemoryStyle(out var ownedStyleAssets);
            using var service = new InputBindingService(asset);
            try
            {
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
                for (int i = ownedStyleAssets.Count - 1; i >= 0; i--)
                    if (ownedStyleAssets[i]) Object.DestroyImmediate(ownedStyleAssets[i]);
                Object.DestroyImmediate(image.gameObject);
                Object.DestroyImmediate(asset);
                NativeInput.RemoveDevice(pad);
                NativeInput.RemoveDevice(keyboard);
                NativeInput.RemoveDevice(touch);
            }
        }

        [Test]
        public void CustomGlyphChordBindingAndMouseActiveKeyboardLookupWork()
        {
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var map = asset.AddActionMap("Play");
            var action = map.AddAction("Combo", InputActionType.Button);
            action.AddCompositeBinding("OneModifier")
                .With("Modifier", "<Keyboard>/leftShift", groups: "Keys")
                .With("Binding", "<Keyboard>/e", groups: "Keys");
            var slot0 = new GameObject("s0", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var slot1 = new GameObject("s1", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var tex = new Texture2D(4, 4);
            var customSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), Vector2.one * 0.5f);
            var keyboard = NativeInput.AddDevice<Keyboard>();
            var mouse = NativeInput.AddDevice<Mouse>();
            using var service = new InputBindingService(asset);
            try
            {
                var tracker = new InputDevicePresentationTracker();
                tracker.RecordIntent(keyboard);
                tracker.RecordIntent(mouse); // Active device is Mouse, Keyboard must still resolve!
                Assert.That(tracker.ResolveDevice("Keyboard"), Is.SameAs(keyboard));

                int rendered = 0;
                using var presenter = new InputHintPresenter(
                    service, tracker, action.id, _ => "Keys", new[] { slot0, slot1 }, style: null)
                {
                    BindingId = action.bindings[1].id,
                    CustomGlyph = (binding, _) => binding.IsDevice("Keyboard") ? customSprite : null,
                    SlotRendered = (_, _, _, has) => { if (has) rendered++; }
                };
                presenter.Refresh();
                Assert.That(slot0.sprite, Is.SameAs(customSprite));
                Assert.That(slot1.sprite, Is.SameAs(customSprite));
                Assert.That(rendered, Is.EqualTo(2));
            }
            finally
            {
                Object.DestroyImmediate(slot0.gameObject);
                Object.DestroyImmediate(slot1.gameObject);
                Object.DestroyImmediate(customSprite);
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(asset);
                NativeInput.RemoveDevice(mouse);
                NativeInput.RemoveDevice(keyboard);
            }
        }

        private sealed class FakeFocusHost : MonoBehaviour, IFocusNavigationHost
        {
            public EventSystem Events;
            public bool Active { get; set; } = true;
            public bool NavigationVisible { get; set; } = true;
            public int Revision { get; set; } = 1;
            public int HoldCount { get; private set; }
            public int RestoreCount { get; private set; }
            public UnityEngine.Object EventSystemObject => Events;

            public IDisposable HoldNavigation()
            {
                HoldCount++;
                return new Lease(this);
            }

            public bool Restore()
            {
                RestoreCount++;
                return true;
            }

            private sealed class Lease : IDisposable
            {
                private FakeFocusHost host;
                public Lease(FakeFocusHost host) => this.host = host;
                public void Dispose()
                {
                    if (host) host.HoldCount--;
                    host = null;
                }
            }
        }

        [Test]
        public void DecoupledRebindRowControllerHoldsAndRestoresFocusHostWithoutSettings()
        {
            var root = new GameObject("Root", typeof(RectTransform));
            var host = root.AddComponent<FakeFocusHost>();
            var ev = new GameObject("Events", typeof(EventSystem)).GetComponent<EventSystem>();
            host.Events = ev;
            var btnGo = new GameObject("RebindBtn", typeof(RectTransform), typeof(Button));
            btnGo.transform.SetParent(root.transform, false);
            var button = btnGo.GetComponent<Button>();
            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(btnGo.transform, false);
            var label = labelGo.GetComponent<TextMeshProUGUI>();
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            var action = asset.AddActionMap("Play").AddAction("Jump", InputActionType.Button, "<Keyboard>/q");
            using var service = new InputBindingService(asset);
            try
            {
                var controller = InputRebindRowController.BindButton(
                    button, service, action.id, action.bindings[0].id, tmpLabel: label);
                action.Enable();
                int cancelled = 0;
                controller.Result += r => { if (r.Status == InputRebindStatus.Cancelled) cancelled++; };
                Assert.That(label.text, Is.Not.Empty);

                controller.Begin();
                Assert.That(controller.Capturing, Is.True);
                Assert.That(ev.sendNavigationEvents, Is.False);
                Assert.That(host.HoldCount, Is.EqualTo(1));

                controller.Cancel();
                Assert.That(controller.Capturing, Is.False);
                Assert.That(cancelled, Is.EqualTo(1));
                Assert.That(ev.sendNavigationEvents, Is.True);
                Assert.That(host.HoldCount, Is.EqualTo(0));
                Assert.That(host.RestoreCount, Is.EqualTo(1));

                // Unbind while parent host changed revision must not call Restore or fire Result.
                controller.Begin();
                host.Revision++;
                controller.Unbind();
                Assert.That(host.HoldCount, Is.EqualTo(0));
                Assert.That(host.RestoreCount, Is.EqualTo(1));
                Assert.That(cancelled, Is.EqualTo(1));
                Assert.That(service.IsCapturing, Is.False);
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

        [Test]
        public void BindingResolutionCache_PreservesExactOutputAndInvalidatesOnDeviceChange()
        {
            var keyboard = NativeInput.AddDevice<Keyboard>();
            var gamepad = NativeInput.AddDevice<Gamepad>();
            try
            {
                var tracker = new InputDevicePresentationTracker();
                tracker.RecordIntent(keyboard);

                Assert.That(InputHintBinding.TryResolve("<Keyboard>/leftShift", out var first, keyboard), Is.True);
                Assert.That(InputHintBinding.TryResolve("<Keyboard>/leftShift", out var second, keyboard), Is.True);
                Assert.That(second.ControlId, Is.EqualTo(first.ControlId));
                Assert.That(second.DisplayName, Is.EqualTo(first.DisplayName));
                Assert.That(second.Label, Is.EqualTo("SHIFT"));

                Assert.That(InputHintPresenter.TryResolveBinding("<Keyboard>/a", tracker, out var fastKb), Is.True);
                Assert.That(InputHintBinding.TryResolve("<Keyboard>/a", out var directKb, keyboard), Is.True);
                Assert.That(fastKb.ControlId, Is.EqualTo(directKb.ControlId));
                Assert.That(fastKb.Label, Is.EqualTo(directKb.Label));

                Assert.That(InputHintPresenter.TryResolveBinding("<Gamepad>/buttonSouth", tracker, out var padBind), Is.True);
                Assert.That(padBind.ControlId, Is.EqualTo("Gamepad/buttonSouth"));
                Assert.That(InputHintBinding.TryResolve("", out _, keyboard), Is.False);
            }
            finally
            {
                NativeInput.RemoveDevice(gamepad);
                NativeInput.RemoveDevice(keyboard);
            }

            // Cache must remain coherent after device removal.
            Assert.That(InputHintBinding.TryResolve("<Keyboard>/leftShift", out var afterRemoval), Is.True);
            Assert.That(afterRemoval.Label, Is.EqualTo("SHIFT"));
        }
    }
}
