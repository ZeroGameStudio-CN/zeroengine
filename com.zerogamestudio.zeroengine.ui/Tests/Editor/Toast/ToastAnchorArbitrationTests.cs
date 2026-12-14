using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.Toast;
using ToastApi = ZeroEngine.UI.Toast.Toast;

namespace ZeroEngine.UI.Tests.Editor.Toast
{
    public sealed class ToastAnchorArbitrationTests
    {
        [TearDown]
        public void TearDown()
        {
            ToastApi.ClearAllHolds();
            ToastApi.ClearAll();
        }

        [Test]
        public void HoldAnchor_DeferLatest_ReplaysLatestFreshRequestOnDispose_AndDropsStale()
        {
            float now = 10f;
            var manager = new ToastManager(() => now);
            var settings = CreateSettings(showInterval: 0f);
            var presenter = new RecordingPresenter();
            manager.Configure(settings, null, presenter);

            using (manager.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.DeferLatest,
                DeferredFreshnessSeconds = 6f,
                HideNonPiercingVisible = true
            }))
            {
                Assert.IsTrue(manager.IsAnchorHeld(ToastAnchor.TopCenter));
                Assert.IsFalse(manager.IsAnchorHeld(ToastAnchor.TopRight));

                var first = manager.Show(ToastRequest.Text("older").At(ToastAnchor.TopCenter));
                var second = manager.Show(ToastRequest.Text("latest").At(ToastAnchor.TopCenter));
                var otherAnchor = manager.Show(ToastRequest.Text("side").At(ToastAnchor.TopRight));

                Assert.IsNull(first);
                Assert.IsNull(second);
                Assert.IsNotNull(otherAnchor);
                Assert.AreEqual(1, manager.DeferredCount);
                Assert.AreEqual(1, presenter.ShownTexts.Count);
                Assert.AreEqual("side", presenter.ShownTexts[0]);

                now = 14f;
            }

            Assert.IsFalse(manager.IsAnchorHeld(ToastAnchor.TopCenter));
            Assert.AreEqual(0, manager.DeferredCount);
            Assert.AreEqual(2, presenter.ShownTexts.Count);
            Assert.AreEqual("latest", presenter.ShownTexts[1]);

            // Now verify stale deferred entries past freshness window are discarded on release
            using (manager.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.DeferLatest,
                DeferredFreshnessSeconds = 3f,
                HideNonPiercingVisible = true
            }))
            {
                Assert.IsNull(manager.Show(ToastRequest.Text("stale-msg").At(ToastAnchor.TopCenter)));
                now = 20f; // 6s elapsed > 3s freshness
            }

            Assert.AreEqual(0, manager.DeferredCount);
            Assert.AreEqual(2, presenter.ShownTexts.Count);

            Object.DestroyImmediate(settings);
        }

        [Test]
        public void HoldAnchor_DeferAll_Drop_AndCancel_HonorPolicies()
        {
            float now = 1f;
            var manager = new ToastManager(() => now);
            var settings = CreateSettings(showInterval: 0f);
            var presenter = new RecordingPresenter();
            manager.Configure(settings, null, presenter);

            // DeferAll replays FIFO
            using (manager.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.DeferAll,
                DeferredFreshnessSeconds = 10f
            }))
            {
                Assert.IsNull(manager.Show(ToastRequest.Text("first").At(ToastAnchor.TopCenter)));
                Assert.IsNull(manager.Show(ToastRequest.Text("second").At(ToastAnchor.TopCenter)));
                Assert.AreEqual(2, manager.DeferredCount);
            }

            Assert.AreEqual(new[] { "first", "second" }, presenter.ShownTexts.ToArray());

            // Drop discards silently
            using (manager.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.Drop
            }))
            {
                Assert.IsNull(manager.Show(ToastRequest.Text("dropped").At(ToastAnchor.TopCenter)));
                Assert.AreEqual(0, manager.DeferredCount);
            }

            Assert.AreEqual(2, presenter.ShownTexts.Count);

            // Cancel suppresses replay even in DeferLatest
            var hold = manager.HoldAnchor(ToastAnchor.TopCenter);
            Assert.IsNull(manager.Show(ToastRequest.Text("cancelled").At(ToastAnchor.TopCenter)));
            Assert.AreEqual(1, manager.DeferredCount);
            hold.Cancel();

            Assert.IsTrue(hold.IsReleased);
            Assert.AreEqual(0, manager.DeferredCount);
            Assert.AreEqual(2, presenter.ShownTexts.Count);

            Object.DestroyImmediate(settings);
        }

        [Test]
        public void HoldAnchor_AllowsHighPriorityAndErrorToPierce_AndTracksSnapshotTransitions()
        {
            var manager = new ToastManager(() => 0f);
            var settings = CreateSettings(showInterval: 0f);
            var presenter = new RecordingPresenter();
            manager.Configure(settings, null, presenter);

            var snapshots = new List<ToastAnchorHoldSnapshot>();
            manager.AnchorHoldStateChanged += (anchor, snap) =>
            {
                if (anchor == ToastAnchor.TopCenter) snapshots.Add(snap);
            };

            var hold = manager.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.DeferLatest,
                HideNonPiercingVisible = true,
                PiercingOffset = new Vector2(0f, -156f),
                PiercingSortingOrderOverride = 305
            });

            Assert.IsTrue(snapshots[snapshots.Count - 1].ShouldHideContainer);
            Assert.IsFalse(snapshots[snapshots.Count - 1].HasPiercingVisible);

            var errHandle = manager.Show(ToastRequest.Text("sync error").WithSeverity(ToastSeverity.Error).At(ToastAnchor.TopCenter));
            Assert.IsNotNull(errHandle);
            Assert.IsTrue(manager.HasPiercingVisibleToast(ToastAnchor.TopCenter));

            var piercingSnap = manager.GetAnchorHoldSnapshot(ToastAnchor.TopCenter);
            Assert.IsTrue(piercingSnap.ShouldApplyPiercingLayout);
            Assert.IsFalse(piercingSnap.ShouldHideContainer);
            Assert.AreEqual(new Vector2(0f, -156f), piercingSnap.PiercingOffset);
            Assert.AreEqual(305, piercingSnap.PiercingSortingOrderOverride);

            var hiHandle = manager.Show(ToastRequest.Text("urgent info").WithPriority(ToastPriority.High).At(ToastAnchor.TopCenter));
            Assert.IsNotNull(hiHandle);

            errHandle.Dismiss();
            Assert.IsTrue(manager.HasPiercingVisibleToast(ToastAnchor.TopCenter));

            hiHandle.Dismiss();
            Assert.IsFalse(manager.HasPiercingVisibleToast(ToastAnchor.TopCenter));
            Assert.IsTrue(manager.GetAnchorHoldSnapshot(ToastAnchor.TopCenter).ShouldHideContainer);

            hold.Dispose();
            var finalSnap = manager.GetAnchorHoldSnapshot(ToastAnchor.TopCenter);
            Assert.IsFalse(finalSnap.IsHeld);
            Assert.IsFalse(finalSnap.ShouldHideContainer);

            Object.DestroyImmediate(settings);
        }

        [Test]
        public void NestedHolds_AndClearGroup_AndQueueDrain_IsolateHeldAnchor()
        {
            float now = 1f;
            var manager = new ToastManager(() => now);
            var settings = CreateSettings(showInterval: 0.5f);
            var presenter = new RecordingPresenter();
            manager.Configure(settings, null, presenter);

            // Queue two toasts on different anchors before acquiring hold
            manager.Show(ToastRequest.Text("seed").At(ToastAnchor.BottomCenter));
            var queuedTop = manager.Show(ToastRequest.Text("queued-top").At(ToastAnchor.TopCenter));
            var queuedRight = manager.Show(ToastRequest.Text("queued-right").At(ToastAnchor.TopRight));
            Assert.AreEqual(2, manager.QueuedCount);

            var outer = manager.HoldAnchor(ToastAnchor.TopCenter);
            var inner = manager.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.DeferLatest,
                PiercingSortingOrderOverride = 420
            });

            Assert.AreEqual(2, manager.GetAnchorHoldSnapshot(ToastAnchor.TopCenter).ActiveHoldCount);
            Assert.AreEqual(420, manager.GetAnchorHoldSnapshot(ToastAnchor.TopCenter).PiercingSortingOrderOverride);

            // Group-cleared deferred toast must never replay
            Assert.IsNull(manager.Show(ToastRequest.Text("prompt").WithGroup("interaction").At(ToastAnchor.TopCenter)));
            Assert.AreEqual(1, manager.DeferredCount);
            manager.ClearGroup("interaction");
            Assert.AreEqual(0, manager.DeferredCount);

            // Draining queue while TopCenter is held skips TopCenter and drains TopRight cleanly
            now = 2f;
            InvokeTick(manager, now);
            Assert.IsTrue(presenter.ShownTexts.Contains("queued-right"));
            Assert.IsFalse(presenter.ShownTexts.Contains("queued-top"));
            Assert.AreEqual(1, manager.QueuedCount);

            inner.Dispose();
            Assert.IsTrue(manager.IsAnchorHeld(ToastAnchor.TopCenter));
            Assert.IsFalse(presenter.ShownTexts.Contains("queued-top"));

            now = 3f;
            outer.Dispose();
            Assert.IsFalse(manager.IsAnchorHeld(ToastAnchor.TopCenter));
            Assert.IsTrue(presenter.ShownTexts.Contains("queued-top"));
            Assert.IsFalse(presenter.ShownTexts.Contains("prompt"));
            Assert.IsFalse(queuedTop.IsDismissed);
            Assert.IsFalse(queuedRight.IsDismissed);

            Object.DestroyImmediate(settings);
        }

        [Test]
        public void ToastRefreshed_EventFiresWhenDuplicateRefreshesActiveToast()
        {
            var manager = new ToastManager(() => 0f);
            var settings = CreateSettings(showInterval: 0f);
            var presenter = new RecordingPresenter();
            manager.Configure(settings, null, presenter);

            ToastHandle refreshed = null;
            manager.ToastRefreshed += handle => refreshed = handle;

            var first = manager.Show(ToastRequest.Text("A").WithDedupe("same"));
            var second = manager.Show(ToastRequest.Text("B").WithDedupe("same"));

            Assert.AreSame(first, second);
            Assert.AreSame(first, refreshed);
            Assert.AreEqual("B", refreshed.Request.Message);

            Object.DestroyImmediate(settings);
        }

        [Test]
        public void SafeAreaLayout_ComputesInsetsForDesktopAndNotchedMobileAllAnchors()
        {
            var canvasRect = new Rect(-960f, -540f, 1920f, 1080f);
            var screen = new Vector2(2400f, 1080f);
            // Simulate left camera notch (100px), right rounded inset (60px), bottom home bar (40px), top status bar (20px)
            var safe = new Rect(100f, 40f, 2240f, 1020f);
            var margins = new Vector2(24f, 20f);

            // scaleX = 1920 / 2400 = 0.8, scaleY = 1.0
            // leftInset = 80, rightInset = 48, bottomInset = 40, topInset = 20
            var topCenter = ToastSafeAreaLayout.ComputeAnchoredPosition(ToastAnchor.TopCenter, safe, screen, canvasRect, margins, new Vector2(0f, -156f));
            Assert.AreEqual(16f, topCenter.x, 0.01f); // (80 - 48) * 0.5
            Assert.AreEqual(-196f, topCenter.y, 0.01f); // -(20 + 20) - 156

            var topLeft = ToastSafeAreaLayout.ComputeAnchoredPosition(ToastAnchor.TopLeft, safe, screen, canvasRect, margins, Vector2.zero);
            Assert.AreEqual(104f, topLeft.x, 0.01f);
            Assert.AreEqual(-40f, topLeft.y, 0.01f);

            var bottomRight = ToastSafeAreaLayout.ComputeAnchoredPosition(ToastAnchor.BottomRight, safe, screen, canvasRect, margins, Vector2.zero);
            Assert.AreEqual(-72f, bottomRight.x, 0.01f);
            Assert.AreEqual(60f, bottomRight.y, 0.01f);
        }

        [Test]
        public void RootPresenter_AppliesHoldHiding_PiercingOffset_AndSortingOrderElevation()
        {
            var settings = CreateSettings(showInterval: 0f);
            var root = new GameObject("ToastPresenterHost", typeof(RectTransform), typeof(Canvas), typeof(ToastRootPresenter));
            var canvas = root.GetComponent<Canvas>();
            canvas.sortingOrder = 240;

            var prefabObj = new GameObject("Prefab", typeof(RectTransform), typeof(CanvasGroup), typeof(Image), typeof(ToastItemView));
            prefabObj.transform.SetParent(root.transform, false);
            var textObj = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            textObj.transform.SetParent(prefabObj.transform, false);
            var itemPrefab = prefabObj.GetComponent<ToastItemView>();
            itemPrefab.Configure(prefabObj.GetComponent<CanvasGroup>(), prefabObj.GetComponent<Image>(), null, null, textObj.GetComponent<TextMeshProUGUI>(), null);
            prefabObj.SetActive(false);

            var topCenterObj = new GameObject("TopCenter", typeof(RectTransform), typeof(ToastContainer));
            topCenterObj.transform.SetParent(root.transform, false);
            var topRect = topCenterObj.GetComponent<RectTransform>();
            topRect.anchoredPosition = new Vector2(0f, -96f);
            var topContainer = topCenterObj.GetComponent<ToastContainer>();
            topContainer.Configure(ToastAnchor.TopCenter, topRect, itemPrefab);

            var presenter = root.GetComponent<ToastRootPresenter>();
            presenter.Configure(settings, new[] { topContainer });
            presenter.SetBaseSortingOrder(240);

            Assert.IsTrue(presenter.TryGetExactContainer(ToastAnchor.TopCenter, out var resolved));
            Assert.AreSame(topContainer, resolved);

            var hold = ToastApi.HoldAnchor(ToastAnchor.TopCenter, new ToastAnchorHoldOptions
            {
                MaxSuppressedPriority = ToastPriority.Normal,
                MaxSuppressedSeverity = ToastSeverity.Warning,
                Mode = ToastAnchorHoldMode.DeferLatest,
                HideNonPiercingVisible = true,
                PiercingOffset = new Vector2(0f, -156f),
                PiercingSortingOrderOverride = 305
            });

            var group = topContainer.GetComponent<CanvasGroup>();
            Assert.IsNotNull(group);
            Assert.AreEqual(0f, group.alpha, 0.001f);
            Assert.IsFalse(group.blocksRaycasts);
            Assert.AreEqual(240, canvas.sortingOrder);

            var errHandle = ToastApi.Show(ToastRequest.Text("fatal").WithSeverity(ToastSeverity.Error).At(ToastAnchor.TopCenter));
            Assert.IsNotNull(errHandle);
            Assert.IsTrue(topContainer.TryGetView(errHandle, out var view));
            Assert.IsNotNull(view);

            Assert.AreEqual(1f, group.alpha, 0.001f);
            Assert.IsTrue(group.blocksRaycasts);
            Assert.AreEqual(new Vector2(0f, -252f), topRect.anchoredPosition);
            Assert.AreEqual(305, canvas.sortingOrder);

            errHandle.Dismiss();
            Assert.AreEqual(0f, group.alpha, 0.001f);
            Assert.AreEqual(new Vector2(0f, -96f), topRect.anchoredPosition);
            Assert.AreEqual(240, canvas.sortingOrder);

            hold.Dispose();
            Assert.AreEqual(1f, group.alpha, 0.001f);
            Assert.IsTrue(group.blocksRaycasts);
            Assert.AreEqual(new Vector2(0f, -96f), topRect.anchoredPosition);
            Assert.AreEqual(240, canvas.sortingOrder);

            Object.DestroyImmediate(root);
            Object.DestroyImmediate(settings);
        }

        private static void InvokeTick(ToastManager manager, float unscaledTime)
        {
            var method = typeof(ToastManager).GetMethod(
                "Tick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            method.Invoke(manager, new object[] { unscaledTime });
        }

        private static ToastSettings CreateSettings(float showInterval)
        {
            var settings = ScriptableObject.CreateInstance<ToastSettings>();
            settings.ResetToDefaults();
            var serialized = new SerializedObject(settings);
            serialized.FindProperty("showInterval").floatValue = showInterval;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return settings;
        }

        private sealed class RecordingPresenter : IToastPresenter
        {
            public readonly List<string> ShownTexts = new List<string>();

            public void ShowToast(ToastHandle handle, string resolvedText, ToastStyle style, ToastAnimationTimings timings)
            {
                ShownTexts.Add(resolvedText);
            }

            public void RefreshToast(ToastHandle handle, string resolvedText, ToastStyle style, ToastAnimationTimings timings) { }
            public void DismissToast(ToastHandle handle, ToastDismissReason reason) { }
            public void RepositionToast(ToastHandle handle, int index, float spacing) { }
            public void ClearAll() { }
        }
    }
}
