using System.Collections;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.UI.Danmaku;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.UI.Tests.Runtime
{
    public sealed class DanmakuOverlayRuntimeTests
    {
        private DanmakuOverlay overlay;
        private float originalTimeScale;

        [SetUp]
        public void SetUp()
        {
            originalTimeScale = Time.timeScale;
            Time.timeScale = 1f;

            var settings = new DanmakuSettings
            {
                MaxScrollTracks = 4,
                MaxTopFixedTracks = 2,
                MaxBottomFixedTracks = 2,
                TrackHeight = 40f,
                BaseScrollDurationSeconds = 4f,
                MinDurationMultiplier = 0.75f,
                MaxDurationMultiplier = 1.25f,
                FixedDurationSeconds = 1.5f,
                MinHorizontalGap = 40f,
                ClockMode = DanmakuClockMode.Unscaled,
                UseSafeArea = true
            };

            overlay = DanmakuOverlay.CreateStandalone(settings, "Test_DanmakuOverlay");
            overlay.DeltaTimeProvider = () => 0f; // Driven explicitly in deterministic tests unless overridden.
            overlay.WidthMeasurerOverride = m => Mathf.Max(40f, m.Text.Length * 14f);
            var rt = (RectTransform)overlay.transform;
            rt.sizeDelta = new Vector2(1280f, 720f);
            overlay.SetSafeAreaOverride(new Rect(0f, 0f, 1f, 1f));
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = originalTimeScale;
            if (overlay) Object.DestroyImmediate(overlay.gameObject);
        }

        [UnityTest]
        public IEnumerator PoolLifecycle_OnDisableAndClear_ReturnItemsResetRichTextAndDestroySubMeshes()
        {
            yield return null;

            // Default untrusted message must force richText == false & raycastTarget == false.
            Assert.That(overlay.Enqueue("<size=999>Untrusted</size>", Color.white), Is.True);
            Assert.That(overlay.ActiveCount, Is.EqualTo(1));

            var item = overlay.GetComponentInChildren<DanmakuItemView>(false);
            Assert.IsNotNull(item);
            Assert.That(item.BodyText.richText, Is.False);
            Assert.That(item.BodyText.raycastTarget, Is.False);

            // Simulate a rich-text item with mutated alpha/scale and a dynamic fallback TMP_SubMeshUI child.
            var richMsg = new DanmakuMessage("Trusted", Color.yellow, DanmakuTrackMode.TopFixed, 0f, allowRichText: true);
            Assert.That(overlay.Enqueue(in richMsg), Is.True);
            Assert.That(overlay.ActiveCount, Is.EqualTo(2));

            item.CanvasGroup.alpha = 0.25f;
            item.RectTransform.localScale = new Vector3(2f, 2f, 1f);
            var fakeSubMeshGo = new GameObject("TMP SubMeshUI [Fallback]", typeof(RectTransform), typeof(TMP_SubMeshUI));
            fakeSubMeshGo.transform.SetParent(item.BodyText.transform, false);

            // ClearAll must return every item, reset TMP richText=false/alpha=1/scale=1/empty text, and destroy submesh children.
            overlay.ClearAll();
            yield return null;

            Assert.That(overlay.ActiveCount, Is.EqualTo(0));
            Assert.That(overlay.PendingCount, Is.EqualTo(0));
            Assert.That(overlay.PoolInactiveCount, Is.GreaterThanOrEqualTo(2));
            Assert.That(item.gameObject.activeSelf, Is.False);
            Assert.That(item.BodyText.richText, Is.False);
            Assert.That(item.BodyText.text, Is.EqualTo(string.Empty));
            Assert.That(item.CanvasGroup.alpha, Is.EqualTo(1f).Within(0.001f));
            Assert.That(item.RectTransform.localScale, Is.EqualTo(Vector3.one));
            Assert.That(item.BodyText.GetComponentsInChildren<TMP_SubMeshUI>(true).Length, Is.EqualTo(0));

            // OnDisable must also clear and return active items.
            Assert.That(overlay.Enqueue("BeforeDisable"), Is.True);
            Assert.That(overlay.ActiveCount, Is.EqualTo(1));
            overlay.gameObject.SetActive(false);
            Assert.That(overlay.ActiveCount, Is.EqualTo(0));
            overlay.gameObject.SetActive(true);

            // SetEnabled(false) immediately clears and ignores new enqueues.
            Assert.That(overlay.Enqueue("BeforeTurnOff"), Is.True);
            overlay.SetEnabled(false);
            Assert.That(overlay.ActiveCount, Is.EqualTo(0));
            Assert.That(overlay.Enqueue("WhileDisabled"), Is.False);
            overlay.SetEnabled(true);
            Assert.That(overlay.Enqueue("AfterReEnable"), Is.True);
            Assert.That(overlay.ActiveCount, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator SafeAreaShrink_RetiresOverflowItemsToPoolImmediately()
        {
            yield return null;

            for (int i = 0; i < 4; i++)
                Assert.That(overlay.Enqueue("Track " + i), Is.True);
            Assert.That(overlay.ActiveCount, Is.EqualTo(4));

            // Shrink normalized safe area to a thin 80px band (~1 track with padding) -> retires overflow tracks!
            overlay.SetSafeAreaOverride(new Rect(0f, 0.44f, 1f, 0.12f));
            Assert.That(overlay.Scheduler.ActiveScrollTrackCount, Is.LessThan(4));
            Assert.That(overlay.ActiveCount, Is.EqualTo(overlay.Scheduler.ActiveScrollTrackCount));
            Assert.That(overlay.PoolInactiveCount, Is.GreaterThanOrEqualTo(4 - overlay.ActiveCount));
        }

        [UnityTest]
        public IEnumerator ScaledVsUnscaledClockMode_RespectsTimeScaleZero()
        {
            yield return null;

            overlay.DeltaTimeProvider = null; // Use live Unity Time.deltaTime / Time.unscaledDeltaTime.
            overlay.Settings.ClockMode = DanmakuClockMode.Scaled;
            Assert.That(overlay.Enqueue("ScaledPauseTest"), Is.True);
            float startX = overlay.Scheduler.GetActiveStateAt(0).CurrentX;

            Time.timeScale = 0f;
            yield return null;
            yield return null;
            float afterPausedX = overlay.Scheduler.GetActiveStateAt(0).CurrentX;
            Assert.That(afterPausedX, Is.EqualTo(startX).Within(0.001f),
                "Scaled clock mode must freeze motion when Time.timeScale == 0.");

            overlay.Settings.ClockMode = DanmakuClockMode.Unscaled;
            yield return null;
            yield return null;
            float afterUnscaledX = overlay.Scheduler.GetActiveStateAt(0).CurrentX;
            Assert.That(afterUnscaledX, Is.LessThan(startX),
                "Unscaled clock mode must keep advancing while Time.timeScale == 0.");
        }

        [UnityTest]
        public IEnumerator StandaloneOverlay_RendersSenderPrefixNonOverlappingAndContributesToWidth()
        {
            yield return null;

            // Exercise the real DanmakuItemView measurement & layout path (no WidthMeasurerOverride).
            overlay.WidthMeasurerOverride = null;

            var plainMsg = new DanmakuMessage("Hello World", Color.white);
            var prefixedMsg = new DanmakuMessage(
                "Hello World",
                Color.white,
                DanmakuTrackMode.ScrollRightToLeft,
                0f,
                allowRichText: false,
                durationOverrideSeconds: 0f,
                senderPrefix: "Alice:",
                senderPrefixColor: Color.cyan);

            var probeView = DanmakuItemView.CreateDefault(overlay.transform);
            try
            {
                float plainWidth = probeView.MeasurePreferredWidth(in plainMsg, overlay.Settings.DefaultFontSize);
                float prefixedWidth = probeView.MeasurePreferredWidth(in prefixedMsg, overlay.Settings.DefaultFontSize);
                Assert.That(prefixedWidth, Is.GreaterThan(plainWidth),
                    "SenderPrefix must contribute to measured danmaku width.");
            }
            finally
            {
                Object.DestroyImmediate(probeView.gameObject);
            }

            Assert.That(overlay.Enqueue(in prefixedMsg), Is.True);
            var activeView = overlay.GetComponentInChildren<DanmakuItemView>(false);
            Assert.IsNotNull(activeView);
            Assert.IsNotNull(activeView.PrefixText, "Procedural DanmakuItemView must include a PrefixText child.");
            Assert.That(activeView.PrefixText.gameObject.activeSelf, Is.True);
            Assert.That(activeView.PrefixText.richText, Is.False);
            Assert.That(activeView.PrefixText.raycastTarget, Is.False);
            Assert.That(activeView.PrefixText.text, Is.EqualTo("Alice:"));
            Assert.That(activeView.BodyText.rectTransform.anchoredPosition.x, Is.GreaterThan(0f),
                "BodyText must be offset horizontally past PrefixText so they never overlap.");
        }

        [UnityTest]
        public IEnumerator WarmedHotPathStep_AllocatesZeroManagedBytes()
        {
            yield return null;

            overlay.Prewarm(8);
            for (int i = 0; i < 4; i++)
                Assert.That(overlay.Enqueue("WarmDanmaku_" + i), Is.True);

            // Settle initial TMP mesh & Canvas layout over 2 PlayMode frames.
            overlay.Step(1f / 60f);
            yield return null;
            overlay.Step(1f / 60f);
            yield return null;

            Assert.That(() =>
            {
                var probe = new byte[256];
                System.GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");

            TestDelegate runStep = () => overlay.Step(1f / 60f);
            for (int f = 0; f < 20; f++)
            {
                Assert.That(runStep, AllocIs.Not.AllocatingGCMemory(),
                    $"Warmed DanmakuOverlay.Step hot path allocated managed memory on PlayMode frame {f}.");
                yield return null;
            }
        }
    }
}
