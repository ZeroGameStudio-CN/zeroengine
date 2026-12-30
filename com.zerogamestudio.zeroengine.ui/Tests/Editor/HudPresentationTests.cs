using NUnit.Framework;
using TMPro;
using UnityEngine;
using ZeroEngine.UI.Hud;
using ZeroEngine.UI.Toast;
using Object = UnityEngine.Object;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class HudPresentationTests
    {
        [Test]
        public void AsymmetricInsetsSupportNonCentralPivotsAndSmallWindows()
        {
            var view = new HudViewport(new Rect(-500, -250, 1000, 500),
                new Rect(100, 60, 1800, 900), new Vector2(2000, 1000));
            Assert.AreEqual(new Rect(-450, -220, 900, 450), view.Safe);
            var map = view.Place(Vector2.one, Vector2.one, new Vector2(-10, -20), new Vector2(160, 160));
            Assert.AreEqual(new Rect(280, 50, 160, 160), map);
            Assert.AreEqual(view.Safe, view.Place(Vector2.zero, Vector2.one, -Vector2.one, Vector2.one * 10000));
            Assert.AreEqual(default(Rect), view.NormalizedInset(Vector4.one * 1000));
            Assert.AreEqual(default(Rect), HudViewport.Expand(default, 20));
        }

        [Test]
        public void LabelsAvoidTheMapWithoutDisplacingTheTarget()
        {
            var view = new HudViewport(new Rect(-400, -200, 800, 400), default, Vector2.zero);
            var obstacles = new[] { default(Rect), new Rect(120, -90, 240, 240) };
            Assert.True(view.TrySideLabel(Vector2.zero, new Vector2(200, 30), 15, obstacles, out var label));
            Assert.AreEqual(-15f, label.xMax);
            Assert.False(view.TrySideLabel(Vector2.zero, new Vector2(410, 30), 10, default, out _));
            Assert.True(view.TrySideLabel(new Vector2(-300, 195), new Vector2(90, 40), 12, obstacles, out label));
            Assert.AreEqual(200, label.yMax);
        }

        [Test]
        public void SeparateRegionsCanProtectBothSidesWithoutBlockingThePoint()
        {
            var view = new HudViewport(new Rect(-300, -100, 600, 200), default, Vector2.zero);
            var obstacles = new[] { new Rect(-120, -80, 50, 160), default, new Rect(70, -90, 60, 180) };
            Assert.False(HudViewport.IsObscured(Vector2.zero, obstacles));
            Assert.True(HudViewport.IsObscured(new Vector2(-90, 0), obstacles));
            Assert.False(view.TrySideLabel(Vector2.zero, new Vector2(140, 40), 10, obstacles, out _));
            obstacles[0] = default;
            Assert.True(view.TrySideLabel(Vector2.zero, new Vector2(140, 40), 10, obstacles, out var label));
            Assert.AreEqual(-10, label.xMax);
        }

        [Test]
        public void ApplyingPlacementPreservesStretchedAnchors()
        {
            var parent = new GameObject("HUD canvas", typeof(RectTransform));
            var child = new GameObject("Panel", typeof(RectTransform));
            try
            {
                var canvas = (RectTransform)parent.transform;
                canvas.sizeDelta = new Vector2(400, 300);
                var target = (RectTransform)child.transform;
                target.SetParent(canvas, false);
                target.anchorMin = Vector2.zero;
                target.anchorMax = Vector2.one;
                target.pivot = new Vector2(1, .5f);
                var area = new HudViewport(canvas.rect, default, Vector2.zero);
                var box = area.Place(Vector2.one, Vector2.one, Vector2.zero, new Vector2(50, 60));
                area.Apply(target, box);
                Assert.AreEqual(Vector2.zero, target.anchorMin);
                Assert.AreEqual(Vector2.one, target.anchorMax);
                Assert.AreEqual(box.size, target.rect.size);
                Assert.AreEqual(box.center, (Vector2)target.localPosition + target.rect.center);
            }
            finally { Object.DestroyImmediate(parent); }
        }

        [Test]
        public void SingleLaneAggregatesQueuedAndVisibleCountsAndReleasesDroppedKeys()
        {
            var root = new GameObject("Single lane", typeof(RectTransform), typeof(CanvasGroup), typeof(ToastItemView));
            var text = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            text.transform.SetParent(root.transform, false);
            var config = ScriptableObject.CreateInstance<ToastSettings>();
            try
            {
                var label = text.GetComponent<TextMeshProUGUI>();
                var item = root.GetComponent<ToastItemView>();
                item.Configure(root.GetComponent<CanvasGroup>(), null, null, null, label, null);
                config.ConfigureRuntime(1, 1, 0, 1, ToastOverflowPolicy.Queue,
                    ToastDuplicatePolicy.RefreshExisting, ToastAnchor.BottomLeft, default);
                string shown = null;
                using var lane = new CountedToastLane(config, item, label, (name, count) => name + count, key => shown = key);
                Assert.IsNull(lane.Add("bad", "empty", 0));
                var a = lane.Add("a", "coin", 2);
                Assert.AreSame(a, lane.Add("a", "coin", 5));
                Assert.AreEqual("coin7", a.Request.Message);
                Assert.AreEqual(ToastAnchor.BottomLeft, a.Request.Anchor);
                var b = lane.Add("b", "leaf", 3);
                Assert.AreSame(b, lane.Add("b", "leaf", 1));
                Assert.AreEqual("leaf4", b.Request.Message);
                var c = lane.Add("c", "bark", 4);
                Assert.AreEqual(1, lane.Queued);
                Assert.True(b.IsDismissed);
                a.Dismiss();
                Assert.AreEqual("c", shown);
                Assert.AreEqual(1, lane.Visible);
                c.Dismiss();
                Assert.False(root.activeSelf);
                Assert.AreEqual("leaf2", lane.Add("b", "leaf", 2).Request.Message);
                lane.Clear();
                Assert.AreEqual(0, lane.Visible + lane.Queued);
                Assert.False(root.activeSelf);
                lane.Dispose();
                Assert.True(config);
                Assert.Throws<System.ObjectDisposedException>(() => lane.Add("c", "bark", 5));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(config);
            }
        }
    }
}
