using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.UI;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class UIWidgetsTests
    {
        private GameObject canvasGo;

        [TearDown]
        public void TearDown()
        {
            if (canvasGo) Object.DestroyImmediate(canvasGo);
        }

        [Test]
        public void DragAndResize_ResolveTheNewParentAfterReparenting()
        {
            canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            var a = new GameObject("A", typeof(RectTransform)).GetComponent<RectTransform>();
            var b = new GameObject("B", typeof(RectTransform)).GetComponent<RectTransform>();
            a.SetParent(canvasGo.transform, false);
            b.SetParent(canvasGo.transform, false);
            var handle = new GameObject("Handle", typeof(RectTransform), typeof(UIDragHandler), typeof(UIResizeHandle));
            foreach (var parent in new[] { a, b })
            {
                handle.transform.SetParent(parent, false);
                Assert.IsTrue(UIClampBase.TryResolveWindow(handle.transform, out var window, out var bounds));
                Assert.AreEqual(parent, window);
                Assert.AreEqual(canvasGo.transform, bounds);
            }
        }

        [Test]
        public void ScrollFocus_BindScrollbars_SyncsScrollbarInteractabilityWithEnabledAxes()
        {
            var go = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect), typeof(ScrollFocus));
            try
            {
                var scroll = go.GetComponent<ScrollRect>();
                var vBar = new GameObject("VBar", typeof(RectTransform), typeof(Scrollbar)).GetComponent<Scrollbar>();
                var hBar = new GameObject("HBar", typeof(RectTransform), typeof(Scrollbar)).GetComponent<Scrollbar>();
                vBar.transform.SetParent(go.transform, false);
                hBar.transform.SetParent(go.transform, false);
                scroll.vertical = true;
                scroll.horizontal = false;
                scroll.verticalScrollbar = vBar;
                scroll.horizontalScrollbar = hBar;
                vBar.interactable = false;
                hBar.interactable = true;

                go.GetComponent<ScrollFocus>().BindScrollbars();

                Assert.That(vBar.interactable, Is.True);
                Assert.That(hBar.interactable, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void UIClampBase_ClampInsideParent_ClampsTargetWithinParentBounds()
        {
            var parentGo = new GameObject("Parent", typeof(RectTransform));
            var childGo = new GameObject("Child", typeof(RectTransform));
            try
            {
                var parent = parentGo.GetComponent<RectTransform>();
                parent.sizeDelta = new Vector2(400f, 300f);
                var child = childGo.GetComponent<RectTransform>();
                child.SetParent(parent, false);
                child.pivot = new Vector2(0.5f, 0.5f);
                child.sizeDelta = new Vector2(100f, 100f);

                var clamped = UIClampBase.ClampInsideParent(new Vector3(500f, -500f, 2f), child, parent);

                Assert.That(clamped.x, Is.EqualTo(150f).Within(0.01f));
                Assert.That(clamped.y, Is.EqualTo(-100f).Within(0.01f));
                Assert.That(clamped.z, Is.EqualTo(2f).Within(0.01f));
            }
            finally
            {
                Object.DestroyImmediate(parentGo);
            }
        }

        [Test]
        public void UIZoomController_ApplyZoom_ClampsScaleWithinMinAndMax()
        {
            canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            var targetGo = new GameObject("ZoomTarget", typeof(RectTransform), typeof(UIZoomController));
            targetGo.transform.SetParent(canvasGo.transform, false);
            var rect = targetGo.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(200f, 200f);
            var zoom = targetGo.GetComponent<UIZoomController>();
            zoom.MinScale = 0.5f;
            zoom.MaxScale = 2f;

            zoom.ApplyZoom(10f, Vector2.zero);
            Assert.That(rect.localScale.x, Is.EqualTo(2f).Within(0.001f));

            zoom.ApplyZoom(-0.99f, Vector2.zero);
            Assert.That(rect.localScale.x, Is.EqualTo(0.5f).Within(0.001f));
        }

        [Test]
        public void UITiltEffect_OverlayCanvasClearsCamera_AndRespondsToPointerMove()
        {
            canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            canvasGo.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var cardGo = new GameObject("Card", typeof(RectTransform), typeof(UITiltEffect));
            cardGo.transform.SetParent(canvasGo.transform, false);
            var rect = cardGo.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(200f, 300f);
            var tilt = cardGo.GetComponent<UITiltEffect>();

            typeof(UITiltEffect).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tilt, null);
            var uiCam = (Camera)typeof(UITiltEffect).GetField("uiCamera", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tilt);
            Assert.That(uiCam, Is.Null);

            tilt.OnPointerEnter(new PointerEventData(null) { position = new Vector2(80f, 120f) });
            tilt.OnPointerMove(new PointerEventData(null) { position = new Vector2(100f, 150f) });
            Assert.DoesNotThrow(() =>
                typeof(UITiltEffect).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tilt, null));
            tilt.OnPointerExit(new PointerEventData(null));
        }

        [Test]
        public void UIZoomController_OffCenterPivotZoom_KeepsPivotWorldPointStationary()
        {
            canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            var canvasRect = canvasGo.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(2000f, 2000f);
            var targetGo = new GameObject("ZoomTarget", typeof(RectTransform), typeof(UIZoomController));
            targetGo.transform.SetParent(canvasGo.transform, false);
            var rect = targetGo.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(200f, 200f);
            rect.localPosition = Vector3.zero;
            var zoom = targetGo.GetComponent<UIZoomController>();
            zoom.MinScale = 0.5f;
            zoom.MaxScale = 3f;

            var pivotLocal = new Vector2(50f, 25f);
            Vector3 worldBefore = rect.TransformPoint(pivotLocal);
            zoom.ApplyZoom(1.0f, pivotLocal); // 1x -> 2x
            Vector3 worldAfter = rect.TransformPoint(pivotLocal);

            Assert.That(rect.localScale.x, Is.EqualTo(2f).Within(0.001f));
            Assert.That(worldAfter.x, Is.EqualTo(worldBefore.x).Within(0.01f));
            Assert.That(worldAfter.y, Is.EqualTo(worldBefore.y).Within(0.01f));
        }

        [Test]
        public void UITiltEffect_PreservesBaseZRotation_AndResetsOnDisable()
        {
            canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            var cardGo = new GameObject("Card", typeof(RectTransform), typeof(UITiltEffect));
            cardGo.transform.SetParent(canvasGo.transform, false);
            var rect = cardGo.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(200f, 300f);
            var baseRot = Quaternion.Euler(0f, 0f, 15f);
            rect.localRotation = baseRot;
            var tilt = cardGo.GetComponent<UITiltEffect>();

            typeof(UITiltEffect).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tilt, null);
            tilt.SetHover(true);
            tilt.SetPointerPosition(new Vector2(180f, 260f));
            rect.localRotation = Quaternion.Euler(8f, -6f, 15f);

            typeof(UITiltEffect).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tilt, null);

            Assert.That(Quaternion.Angle(rect.localRotation, baseRot), Is.LessThan(0.01f));
        }

        [Test]
        public void ScrollFocus_ZeroHeightViewport_DoesNotReportOverflow()
        {
            var go = new GameObject("CollapsedScroll", typeof(RectTransform), typeof(ScrollRect));
            try
            {
                var scroll = go.GetComponent<ScrollRect>();
                var viewport = go.GetComponent<RectTransform>();
                viewport.sizeDelta = new Vector2(200f, 0f);
                scroll.viewport = viewport;
                scroll.vertical = true;
                scroll.horizontal = false;
                var content = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
                content.SetParent(viewport, false);
                content.sizeDelta = new Vector2(200f, 400f);
                scroll.content = content;

                Assert.That(ScrollFocus.HasOverflow(scroll, out bool v, out bool h), Is.False);
                Assert.That(v, Is.False);
                Assert.That(h, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
