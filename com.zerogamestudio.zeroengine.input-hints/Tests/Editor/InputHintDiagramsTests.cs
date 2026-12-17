using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.InputHints;

namespace ZeroEngine.InputHints.Tests.Editor
{
    public sealed class InputHintDiagramsTests
    {
        private readonly List<Object> created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = created.Count - 1; i >= 0; i--)
                if (created[i]) Object.DestroyImmediate(created[i]);
            created.Clear();
        }

        [Test]
        public void KeyboardMouseDiagram_Initialize_CreatesAll110KeyAndMouseControls()
        {
            var root = new GameObject("DiagramHost", typeof(RectTransform), typeof(KeyboardMouseDiagram));
            created.Add(root);
            var diagram = root.GetComponent<KeyboardMouseDiagram>();
            int bindingRenders = 0;
            int labelRenders = 0;

            diagram.Initialize(
                renderBinding: (img, path) => bindingRenders++,
                renderLabel: (img, path, legend) => labelRenders++);

            var board = root.transform.Find("Keyboard and Mouse Guide");
            Assert.That(board, Is.Not.Null);
            Assert.That(board.childCount, Is.EqualTo(110));
            Assert.That(board.Find("Mouse M1"), Is.Not.Null);
            Assert.That(board.Find("Mouse M5"), Is.Not.Null);
            Assert.That(bindingRenders, Is.GreaterThan(0));
            Assert.That(labelRenders, Is.GreaterThan(0));

            // Simulate close -> parent resize -> reopen -> RefreshHints lifecycle.
            root.SetActive(false);
            ((RectTransform)root.transform).sizeDelta = new Vector2(1200f, 360f);
            root.SetActive(true);
            int beforeRefresh = labelRenders;
            diagram.RefreshHints();
            Assert.That(labelRenders, Is.GreaterThan(beforeRefresh));
            var m1 = (RectTransform)board.Find("Mouse M1");
            Assert.That(m1.sizeDelta.x, Is.GreaterThan(0f));
            Assert.That(m1.sizeDelta.y, Is.GreaterThan(0f));
        }

        [Test]
        public void GamepadDiagramController_DetectsDirectionArtworkAndRendersIdleStates()
        {
            Assert.That(GamepadDiagramController.HasDirectionArtwork("<Gamepad>/dpad/up"), Is.True);
            Assert.That(GamepadDiagramController.HasDirectionArtwork("<Gamepad>/rightStick/left"), Is.True);
            Assert.That(GamepadDiagramController.HasDirectionArtwork("<Gamepad>/buttonSouth"), Is.False);
            Assert.That(GamepadDiagramController.Direction(new Vector2(0f, 0.9f)), Is.EqualTo("/up"));
            Assert.That(GamepadDiagramController.Direction(new Vector2(-0.8f, 0.1f)), Is.EqualTo("/left"));
            Assert.That(GamepadDiagramController.Direction(Vector2.zero), Is.EqualTo(string.Empty));

            var root = new GameObject("PadDiagram", typeof(RectTransform), typeof(GamepadDiagramController));
            var dpad = new GameObject("Dpad", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var stick = new GameObject("Stick", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            dpad.transform.SetParent(root.transform, false);
            stick.transform.SetParent(root.transform, false);
            created.Add(root);

            var rendered = new List<string>();
            root.GetComponent<GamepadDiagramController>().Configure(
                dpad, stick,
                deviceProvider: () => null,
                renderHint: (_, path) => rendered.Add(path));

            Assert.That(rendered, Contains.Item(GamepadDiagramController.DpadPath));
            Assert.That(rendered, Contains.Item(GamepadDiagramController.RightStickPath));
        }

        [Test]
        public void NavigationHintWrapLayout_TryConfigure_AttachesLayoutAndSizesIcon()
        {
            var container = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            var item = new GameObject("Item", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            var icon = new GameObject("Icon", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            created.Add(container);
            item.transform.SetParent(container.transform, false);
            icon.transform.SetParent(item.transform, false);
            label.transform.SetParent(item.transform, false);

            var entry = NavigationHintWrapLayout.TryConfigure(icon, label);

            Assert.That(entry, Is.Not.Null);
            Assert.That(container.GetComponent<NavigationHintWrapLayout>(), Is.Not.Null);
            Assert.That(container.GetComponent<HorizontalLayoutGroup>().enabled, Is.False);
            Assert.That(icon.GetComponent<LayoutElement>().minWidth, Is.GreaterThanOrEqualTo(NavigationHintWrapLayout.UnifiedIconSize));
            Assert.That(label.fontSize, Is.GreaterThanOrEqualTo(NavigationHintWrapLayout.UnifiedLabelFontSize));
        }

        [Test]
        public void NavigationHintWrapLayout_PreAttachedOnPrefab_ComputesNonZeroHeight()
        {
            var container = new GameObject("Row", typeof(RectTransform), typeof(NavigationHintWrapLayout));
            var item = new GameObject("Item", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            var icon = new GameObject("Icon", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            created.Add(container);
            ((RectTransform)container.transform).sizeDelta = new Vector2(800f, 0f);
            item.transform.SetParent(container.transform, false);
            icon.transform.SetParent(item.transform, false);
            label.transform.SetParent(item.transform, false);

            var entry = NavigationHintWrapLayout.TryConfigure(icon, label);
            Assert.That(entry, Is.Not.Null);
            var wrap = container.GetComponent<NavigationHintWrapLayout>();
            wrap.CalculateLayoutInputHorizontal();
            wrap.SetLayoutHorizontal();
            wrap.CalculateLayoutInputVertical();
            wrap.SetLayoutVertical();
            Assert.That(wrap.preferredHeight, Is.GreaterThan(0f));
        }

        [Test]
        public void KeyboardMouseDiagram_OnDisable_RestoresOriginalHostChildren()
        {
            var root = new GameObject("DiagramHost", typeof(RectTransform), typeof(KeyboardMouseDiagram));
            var hostChild = new GameObject("LegacyChild", typeof(RectTransform));
            hostChild.transform.SetParent(root.transform, false);
            created.Add(root);

            var diagram = root.GetComponent<KeyboardMouseDiagram>();
            diagram.Initialize((img, path) => { }, (img, path, legend) => { });
            Assert.That(hostChild.activeSelf, Is.False);

            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(KeyboardMouseDiagram).GetMethod("OnDisable", flags).Invoke(diagram, null);
            Assert.That(hostChild.activeSelf, Is.True);

            typeof(KeyboardMouseDiagram).GetMethod("OnEnable", flags).Invoke(diagram, null);
            Assert.That(hostChild.activeSelf, Is.False);
        }
    }
}
