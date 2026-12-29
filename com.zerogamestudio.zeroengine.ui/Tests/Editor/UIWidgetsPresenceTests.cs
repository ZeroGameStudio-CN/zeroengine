using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.UI;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class UIWidgetsPresenceTests
    {
        private GameObject rootGo;
        private EventSystem eventSystem;
        private EventSystem previousEventSystem;

        [SetUp]
        public void SetUp()
        {
            previousEventSystem = EventSystem.current;
            rootGo = new GameObject("UIWidgetsPresenceTests_Root", typeof(RectTransform), typeof(Canvas));
            var esGo = new GameObject("TestEventSystem", typeof(EventSystem));
            esGo.transform.SetParent(rootGo.transform, false);
            eventSystem = esGo.GetComponent<EventSystem>();
            if (EventSystem.current != eventSystem)
                typeof(EventSystem).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(eventSystem, null);
            EventSystem.current = eventSystem;
        }

        [TearDown]
        public void TearDown()
        {
            if (eventSystem)
                typeof(EventSystem).GetMethod("OnDisable", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(eventSystem, null);
            if (rootGo) UnityEngine.Object.DestroyImmediate(rootGo);
            if (previousEventSystem) EventSystem.current = previousEventSystem;
        }

        [Test]
        public void UnreadBadgeView_FormatsCountCaps_DotMode_AndSuppression()
        {
            Assert.That(UnreadBadgeView.FormatBadgeCount(-5), Is.EqualTo(string.Empty));
            Assert.That(UnreadBadgeView.FormatBadgeCount(0), Is.EqualTo(string.Empty));
            Assert.That(UnreadBadgeView.FormatBadgeCount(1), Is.EqualTo("1"));
            Assert.That(UnreadBadgeView.FormatBadgeCount(99), Is.EqualTo("99"));
            Assert.That(UnreadBadgeView.FormatBadgeCount(100), Is.EqualTo("99+"));
            Assert.That(UnreadBadgeView.FormatBadgeCount(10, 9), Is.EqualTo("9+"));

            var host = new GameObject("BadgeHost", typeof(RectTransform));
            host.transform.SetParent(rootGo.transform, false);
            var visual = new GameObject("BadgeVisual", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
            visual.transform.SetParent(host.transform, false);
            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(visual.transform, false);

            var badge = host.AddComponent<UnreadBadgeView>();
            badge.Configure(visual, visual.GetComponent<CanvasGroup>(), visual.GetComponent<Image>(), labelGo.GetComponent<TMP_Text>());

            Assert.That(badge.IsVisible, Is.False);
            Assert.That(visual.activeSelf, Is.False);

            badge.SetCount(1);
            Assert.That(badge.IsVisible, Is.True);
            Assert.That(badge.FormattedCount, Is.EqualTo("1"));
            Assert.That(visual.activeSelf, Is.True);
            badge.StepAnimation(0.5f);
            Assert.That(visual.GetComponent<CanvasGroup>().alpha, Is.EqualTo(1f).Within(0.001f));

            badge.SetCount(100);
            Assert.That(badge.FormattedCount, Is.EqualTo("99+"));

            // Panel open suppresses visibility without losing count.
            badge.SetSuppressed(true);
            Assert.That(badge.IsVisible, Is.False);
            badge.StepAnimation(0.5f);
            Assert.That(visual.activeSelf, Is.False);
            Assert.That(badge.Count, Is.EqualTo(100));

            badge.SetSuppressed(false);
            Assert.That(badge.IsVisible, Is.True);
            Assert.That(visual.activeSelf, Is.True);

            // Dot-only mode hides count text while staying visible.
            badge.SetDotVisible(true);
            Assert.That(badge.IsVisible, Is.True);
            Assert.That(badge.DotOnly, Is.True);
            Assert.That(badge.FormattedCount, Is.EqualTo(string.Empty));
            Assert.That(labelGo.activeSelf, Is.False);

            badge.Clear();
            Assert.That(badge.IsVisible, Is.False);
            badge.StepAnimation(0.5f);
            Assert.That(visual.activeSelf, Is.False);

            // Without CanvasGroup, alpha transitions must fade both dotGraphic and countLabel,
            // and Configure() must reflect any already-set count immediately.
            var noCgHost = new GameObject("NoCgBadgeHost", typeof(RectTransform));
            noCgHost.transform.SetParent(rootGo.transform, false);
            var noCgVisual = new GameObject("NoCgVisual", typeof(RectTransform), typeof(Image));
            noCgVisual.transform.SetParent(noCgHost.transform, false);
            var noCgLabel = new GameObject("NoCgLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            noCgLabel.transform.SetParent(noCgVisual.transform, false);

            var noCgBadge = noCgHost.AddComponent<UnreadBadgeView>();
            noCgBadge.SetCount(5);
            noCgBadge.Configure(noCgVisual, null, noCgVisual.GetComponent<Image>(), noCgLabel.GetComponent<TMP_Text>());
            Assert.That(noCgBadge.IsVisible, Is.True);
            Assert.That(noCgLabel.GetComponent<TMP_Text>().color.a, Is.EqualTo(1f).Within(0.001f));

            noCgBadge.Clear();
            noCgBadge.StepAnimation(0.5f);
            Assert.That(noCgVisual.GetComponent<Image>().color.a, Is.EqualTo(0f).Within(0.001f));
            Assert.That(noCgLabel.GetComponent<TMP_Text>().color.a, Is.EqualTo(0f).Within(0.001f));
        }

        [Test]
        public void DragThresholdButton_SuppressesDragOutAndBack_ForwardsParentDrag_AndKeepsSubmit()
        {
            eventSystem.pixelDragThreshold = 10;

            var parentGo = new GameObject("DragParent", typeof(RectTransform), typeof(RecordingDragParent));
            parentGo.transform.SetParent(rootGo.transform, false);
            var parentTracker = parentGo.GetComponent<RecordingDragParent>();

            var buttonGo = new GameObject("SafeButton", typeof(RectTransform), typeof(Image), typeof(DragThresholdButton));
            buttonGo.transform.SetParent(parentGo.transform, false);
            var button = buttonGo.GetComponent<DragThresholdButton>();
            button.UseEventSystemDragThreshold = true;
            button.ForwardDragToParent = true;

            int clicks = 0;
            button.onClick.AddListener(() => clicks++);

            // 1. Clean click within threshold -> fires onClick.
            var smallClick = new PointerEventData(eventSystem) { pointerId = 1, button = PointerEventData.InputButton.Left, position = new Vector2(100f, 100f) };
            button.OnPointerDown(smallClick);
            smallClick.position = new Vector2(104f, 103f); // dist = 5 <= 10
            button.OnPointerMove(smallClick);
            button.OnPointerUp(smallClick);
            button.OnPointerClick(smallClick);
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(button.WasLastClickSuppressed, Is.False);

            // 2. Drag out beyond threshold and return near origin -> MUST suppress click AND forward drag to parent!
            var dragOutAndBack = new PointerEventData(eventSystem) { pointerId = 2, button = PointerEventData.InputButton.Left, position = new Vector2(100f, 100f) };
            button.OnPointerDown(dragOutAndBack);
            dragOutAndBack.position = new Vector2(140f, 100f); // dist = 40 > 10
            button.OnBeginDrag(dragOutAndBack);
            button.OnDrag(dragOutAndBack);
            dragOutAndBack.position = new Vector2(101f, 100f); // returned within 1px of start!
            button.OnEndDrag(dragOutAndBack);
            button.OnPointerUp(dragOutAndBack);
            button.OnPointerClick(dragOutAndBack);

            Assert.That(clicks, Is.EqualTo(1), "Drag-out-and-back must suppress pointer click.");
            Assert.That(button.WasLastClickSuppressed, Is.True);
            Assert.That(parentTracker.BeginCount, Is.EqualTo(1));
            Assert.That(parentTracker.DragCount, Is.EqualTo(1));
            Assert.That(parentTracker.EndCount, Is.EqualTo(1));

            // 3. Multi-touch secondary finger & right-click must NOT clear primary finger's dragged latch!
            var primaryDrag = new PointerEventData(eventSystem) { pointerId = 10, button = PointerEventData.InputButton.Left, position = new Vector2(100f, 100f) };
            var secondaryTap = new PointerEventData(eventSystem) { pointerId = 99, button = PointerEventData.InputButton.Left, position = new Vector2(100f, 100f) };
            var rightClick = new PointerEventData(eventSystem) { pointerId = 11, button = PointerEventData.InputButton.Right, position = new Vector2(100f, 100f) };

            button.OnPointerDown(primaryDrag);
            primaryDrag.position = new Vector2(150f, 100f); // exceeded threshold
            button.OnDrag(primaryDrag);
            button.OnPointerDown(secondaryTap);
            button.OnPointerUp(secondaryTap);
            button.OnPointerDown(rightClick);
            button.OnPointerUp(rightClick);
            button.OnPointerUp(primaryDrag);
            button.OnPointerClick(primaryDrag);
            Assert.That(clicks, Is.EqualTo(1),
                "Secondary touch or right-click must never clear primary pointer's dragged suppression.");
            Assert.That(button.WasLastClickSuppressed, Is.True);

            // 4. Keyboard/gamepad Submit still activates button cleanly.
            button.OnSubmit(new BaseEventData(eventSystem));
            Assert.That(clicks, Is.EqualTo(2));
            Assert.That(button.WasLastClickSuppressed, Is.False);
        }

        [Test]
        public void SavingIndicatorView_RefCountAndMinDisplayDuration_PreventFlickerAndOverlappingHide()
        {
            var host = new GameObject("SavingHost", typeof(RectTransform));
            host.transform.SetParent(rootGo.transform, false);
            var visual = new GameObject("SavingVisual", typeof(RectTransform), typeof(CanvasGroup));
            visual.transform.SetParent(host.transform, false);

            var indicator = host.AddComponent<SavingIndicatorView>();
            indicator.Configure(
                visual.GetComponent<CanvasGroup>(),
                visual,
                targetMinDisplayDuration: 0.25f,
                targetFadeInDuration: 0.05f,
                targetFadeOutDuration: 0.10f);

            Assert.That(indicator.IsShowing, Is.False);
            Assert.That(visual.activeSelf, Is.False);

            // Overlapping saves: Begin(1) + Begin(2) -> End(1) must keep visible indefinitely.
            indicator.BeginSave();
            indicator.BeginSave();
            Assert.That(indicator.ActiveSaveCount, Is.EqualTo(2));
            Assert.That(indicator.IsShowing, Is.True);
            Assert.That(visual.activeSelf, Is.True);

            indicator.Step(0.10f);
            Assert.That(indicator.CurrentAlpha, Is.EqualTo(1f).Within(0.001f));

            indicator.EndSave();
            Assert.That(indicator.ActiveSaveCount, Is.EqualTo(1));
            indicator.Step(1.0f);
            Assert.That(indicator.IsShowing, Is.True, "Active save ref count > 0 must keep indicator visible.");
            Assert.That(indicator.CurrentAlpha, Is.EqualTo(1f).Within(0.001f));

            // Second EndSave -> now elapsed >= minDisplayDuration, fades out over 0.10s.
            indicator.EndSave();
            Assert.That(indicator.ActiveSaveCount, Is.EqualTo(0));
            indicator.Step(0.05f);
            Assert.That(indicator.IsShowing, Is.True);
            Assert.That(indicator.CurrentAlpha, Is.EqualTo(0.5f).Within(0.01f));

            indicator.Step(0.06f);
            Assert.That(indicator.IsShowing, Is.False);
            Assert.That(visual.activeSelf, Is.False);

            // Fast save (Begin + immediate End) still honors MinDisplayDuration (0.25s) before fading out.
            indicator.SetSaving(true);
            indicator.SetSaving(false);
            indicator.SetSaving(false); // spurious extra false must clamp at 0
            Assert.That(indicator.ActiveSaveCount, Is.EqualTo(0));

            indicator.Step(0.15f);
            Assert.That(indicator.IsShowing, Is.True);
            Assert.That(indicator.CurrentAlpha, Is.EqualTo(1f).Within(0.001f));

            // A fresh TriggerPulse near the end of MinDisplayDuration resets elapsed for a full MinDisplayDuration.
            indicator.Step(0.08f); // elapsed 0.23s (still showing, not fading out)
            indicator.TriggerPulse();
            indicator.Step(0.20f); // would be 0.43s without reset, must still be at full alpha!
            Assert.That(indicator.IsShowing, Is.True);
            Assert.That(indicator.CurrentAlpha, Is.EqualTo(1f).Within(0.001f));

            indicator.Step(0.10f); // now past refreshed 0.25s MinDisplayDuration -> fading out
            indicator.Step(0.15f); // fade completes
            Assert.That(indicator.IsShowing, Is.False);
            Assert.That(visual.activeSelf, Is.False);
        }

        [Test]
        public void PresenceUiSources_HaveZeroOdinOrThirdPartyDependencies()
        {
            string pkgRoot = Path.GetFullPath("Packages/com.zerogamestudio.zeroengine.ui");
            if (!Directory.Exists(pkgRoot))
                pkgRoot = Path.GetFullPath("com.zerogamestudio.zeroengine.ui");
            if (!Directory.Exists(pkgRoot))
                Assert.Ignore("Could not resolve package root from current working directory.");

            string[] files =
            {
                "Runtime/UI/Core/UITextInputGuard.cs",
                "Runtime/UI/Danmaku/DanmakuContracts.cs",
                "Runtime/UI/Danmaku/DanmakuTrackScheduler.cs",
                "Runtime/UI/Danmaku/DanmakuItemView.cs",
                "Runtime/UI/Danmaku/DanmakuOverlay.cs",
                "Runtime/UI/Widgets/UnreadBadgeView.cs",
                "Runtime/UI/Widgets/DragThresholdButton.cs",
                "Runtime/UI/Widgets/SavingIndicatorView.cs"
            };

            string[] forbiddenTokens =
            {
                "Sirenix",
                "OdinInspector",
                "DG.Tweening",
                "Cysharp.Threading",
                "TrueShadow",
                "UnityEngine.InputSystem"
            };

            foreach (string rel in files)
            {
                string full = Path.Combine(pkgRoot, rel);
                Assert.That(File.Exists(full), Is.True, "Missing expected source file: " + rel);
                string source = File.ReadAllText(full);
                foreach (string token in forbiddenTokens)
                {
                    Assert.That(source, Does.Not.Contain(token),
                        $"File '{rel}' must not depend on forbidden symbol '{token}'.");
                }
            }
        }

        private sealed class RecordingDragParent : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            public int BeginCount { get; private set; }
            public int DragCount { get; private set; }
            public int EndCount { get; private set; }

            public void OnBeginDrag(PointerEventData eventData) => BeginCount++;
            public void OnDrag(PointerEventData eventData) => DragCount++;
            public void OnEndDrag(PointerEventData eventData) => EndCount++;
        }
    }
}
