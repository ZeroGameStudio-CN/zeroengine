using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Timing;
using ZeroEngine.Tweening;
using ZeroEngine.Utils;

namespace ZeroEngine.Tests.Editor.Tween
{
    [TestFixture]
    public sealed class ZeroTweenTests
    {
        [SetUp]
        public void SetUp()
        {
            ZeroTweenScheduler.ResetAll(destroyDriver: false);
            TimeControlLocator.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            ZeroTweenScheduler.ResetAll(destroyDriver: false);
            TimeControlLocator.ResetForTests();
        }

        [Test]
        public void ZeroEaseEvaluator_CoversAllCurvesWithExpectedEndpoints()
        {
            foreach (ZeroEase ease in Enum.GetValues(typeof(ZeroEase)))
            {
                Assert.That(ZeroEaseEvaluator.Evaluate(ease, 0f), Is.EqualTo(0f).Within(1e-4f), $"Start mismatch for {ease}");
                float mid = ZeroEaseEvaluator.Evaluate(ease, 0.5f);
                Assert.That(float.IsFinite(mid), Is.True, $"Non-finite midpoint for {ease}");

                bool isFlash = ease == ZeroEase.Flash || ease == ZeroEase.InFlash || ease == ZeroEase.OutFlash || ease == ZeroEase.InOutFlash;
                float expectedEnd = isFlash ? 0f : 1f;
                Assert.That(ZeroEaseEvaluator.Evaluate(ease, 1f), Is.EqualTo(expectedEnd).Within(1e-4f), $"End mismatch for {ease}");
            }

            Assert.That(ZeroEaseEvaluator.Evaluate(ZeroEase.OutBack, 0.5f), Is.GreaterThan(0.5f));
            Assert.That(ZeroEaseEvaluator.EvaluatePunch(0f, 3, 0.5f), Is.EqualTo(0f));
            Assert.That(ZeroEaseEvaluator.EvaluatePunch(1f, 3, 0.5f), Is.EqualTo(0f));
            Assert.That(ZeroEaseEvaluator.EvaluatePunch(0.15f, 2, 0.5f), Is.GreaterThan(0f));
        }

        [Test]
        public void FloatTween_AppliesValuesAndCompletesOnce()
        {
            float latest = -1f;
            int valueCalls = 0;
            int completeCalls = 0;

            var handle = ZeroTween.To(0f, 10f, 1f, v => { latest = v; valueCalls++; })
                .SetEase(ZeroEase.Linear)
                .OnComplete(() => completeCalls++);

            Assert.That(handle.IsActive, Is.True);
            ZeroTweenScheduler.Tick(0.5f, 0.5f);
            Assert.That(latest, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(completeCalls, Is.EqualTo(0));

            ZeroTweenScheduler.Tick(0.5f, 0.5f);
            Assert.That(latest, Is.EqualTo(10f).Within(1e-4f));
            Assert.That(valueCalls, Is.EqualTo(2));
            Assert.That(completeCalls, Is.EqualTo(1));
            Assert.That(handle.IsActive, Is.False);
            Assert.That(ZeroTween.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void YoyoLoops_EvenLoopCountReturnsToStartValue()
        {
            float latest = -1f;
            int completed = 0;

            ZeroTween.To(0f, 1f, 0.5f, v => latest = v)
                .SetEase(ZeroEase.Linear)
                .SetLoops(2, ZeroTweenLoopType.Yoyo)
                .OnComplete(() => completed++);

            ZeroTweenScheduler.Tick(0.25f, 0.25f);
            Assert.That(latest, Is.EqualTo(0.5f).Within(1e-4f));

            ZeroTweenScheduler.Tick(0.5f, 0.5f); // halfway back on cycle 2
            Assert.That(latest, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(completed, Is.EqualTo(0));

            ZeroTweenScheduler.Tick(0.25f, 0.25f);
            Assert.That(latest, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(completed, Is.EqualTo(1));
        }

        [Test]
        public void SetTimeDomain_ScalesByTimeControlLocatorAndRespectsFreeze()
        {
            float latest = 0f;
            var domain = TimeDomainIds.Gameplay;
            TimeControlLocator.Service.SetBaseScale(domain, 2f);

            ZeroTween.To(0f, 10f, 1f, v => latest = v)
                .SetEase(ZeroEase.Linear)
                .SetTimeDomain(domain);

            ZeroTweenScheduler.Tick(0f, 0.25f); // 0.25 * 2.0 = 0.5
            Assert.That(latest, Is.EqualTo(5f).Within(1e-4f));

            var token = new object();
            TimeControlLocator.Service.Freeze(token, domain);
            ZeroTweenScheduler.Tick(0f, 0.5f); // frozen
            Assert.That(latest, Is.EqualTo(5f).Within(1e-4f));

            TimeControlLocator.Service.Release(token, domain);
            ZeroTweenScheduler.Tick(0f, 0.25f); // finishes
            Assert.That(latest, Is.EqualTo(10f).Within(1e-4f));
            Assert.That(ZeroTween.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void SetUpdateUnscaled_AdvancesWhenScaledDeltaTimeIsZero()
        {
            float scaledVal = 0f;
            float unscaledVal = 0f;

            ZeroTween.To(0f, 1f, 1f, v => scaledVal = v).SetEase(ZeroEase.Linear);
            ZeroTween.To(0f, 1f, 1f, v => unscaledVal = v).SetEase(ZeroEase.Linear).SetUpdate(true);

            ZeroTweenScheduler.Tick(0f, 0.5f);
            Assert.That(scaledVal, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(unscaledVal, Is.EqualTo(0.5f).Within(1e-4f));
        }

        [Test]
        public void ComponentExtensions_DriveTransformCanvasGroupRectAndGraphicZeroDrift()
        {
            var go = new GameObject("TweenTarget", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
            try
            {
                var rt = go.GetComponent<RectTransform>();
                var cg = go.GetComponent<CanvasGroup>();
                var img = go.GetComponent<Image>();

                cg.alpha = 0f;
                rt.anchoredPosition = Vector2.zero;
                rt.localScale = Vector3.one;
                img.color = Color.white;

                cg.ZeroFade(1f, 0.5f).SetEase(ZeroEase.Linear).SetUpdate(true);
                rt.ZeroAnchorPos(new Vector2(20f, -10f), 0.5f).SetEase(ZeroEase.Linear).SetUpdate(true);
                img.ZeroColor(Color.red, 0.5f).SetEase(ZeroEase.Linear).SetUpdate(true);

                ZeroTweenScheduler.Tick(0f, 0.25f);
                Assert.That(cg.alpha, Is.EqualTo(0.5f).Within(1e-3f));
                Assert.That(rt.anchoredPosition.x, Is.EqualTo(10f).Within(1e-3f));
                Assert.That(img.color.g, Is.EqualTo(0.5f).Within(1e-3f));

                ZeroTweenScheduler.Tick(0f, 0.25f);
                Assert.That(cg.alpha, Is.EqualTo(1f).Within(1e-3f));
                Assert.That(rt.anchoredPosition, Is.EqualTo(new Vector2(20f, -10f)));
                Assert.That(img.color, Is.EqualTo(Color.red));

                // Repeated punch scale must never permanently drift localScale.
                rt.ZeroPunchScale(Vector3.one * 0.2f, 0.4f, 2, 0.5f).SetUpdate(true);
                ZeroTweenScheduler.Tick(0f, 0.08f);
                Assert.That(rt.localScale.x, Is.GreaterThan(1f));

                // Re-trigger mid-punch: must restore base scale (1,1,1) before starting second punch.
                rt.ZeroPunchScale(Vector3.one * 0.2f, 0.4f, 2, 0.5f).SetUpdate(true);
                ZeroTweenScheduler.Tick(0f, 0.4f);
                Assert.That(rt.localScale, Is.EqualTo(Vector3.one));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void DestroyedUnityTarget_CancelsCleanlyWithoutThrowing()
        {
            var go = new GameObject("TempTweenTarget", typeof(CanvasGroup));
            var cg = go.GetComponent<CanvasGroup>();
            var handle = cg.ZeroFade(0.2f, 1f).SetUpdate(true);

            UnityEngine.Object.DestroyImmediate(go);
            Assert.DoesNotThrow(() => ZeroTweenScheduler.Tick(0.25f, 0.25f));
            Assert.That(handle.IsActive, Is.False);
            Assert.That(ZeroTween.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void UIUtils_ShowAndHideCanvasGroup_UseNativeZeroTweenAndDeactivateOnHideComplete()
        {
            var go = new GameObject("Panel", typeof(CanvasGroup));
            try
            {
                var cg = go.GetComponent<CanvasGroup>();
                UIUtils.InitCanvasGroup(cg);
                Assert.That(go.activeSelf, Is.False);
                Assert.That(cg.alpha, Is.EqualTo(0f));

                UIUtils.ShowCanvasGroup(cg, 0.2f);
                Assert.That(go.activeSelf, Is.True);
                ZeroTweenScheduler.Tick(0f, 0.2f);
                Assert.That(cg.alpha, Is.EqualTo(1f).Within(1e-4f));

                UIUtils.HideCanvasGroup(cg, 0.2f);
                ZeroTweenScheduler.Tick(0f, 0.1f);
                Assert.That(go.activeSelf, Is.True);
                Assert.That(cg.alpha, Is.LessThan(1f));

                ZeroTweenScheduler.Tick(0f, 0.1f);
                Assert.That(cg.alpha, Is.EqualTo(0f).Within(1e-4f));
                Assert.That(go.activeSelf, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ReentrantOnComplete_CanScheduleNextTweenSafely()
        {
            int step = 0;
            ZeroTween.Delay(0.1f, () =>
            {
                step = 1;
                ZeroTween.Delay(0.1f, () => step = 2);
            });

            ZeroTweenScheduler.Tick(0.1f, 0.1f);
            Assert.That(step, Is.EqualTo(1));
            Assert.That(ZeroTween.ActiveCount, Is.EqualTo(1));

            ZeroTweenScheduler.Tick(0.1f, 0.1f);
            Assert.That(step, Is.EqualTo(2));
            Assert.That(ZeroTween.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void AwaitAsync_CompletesAndSupportsCancellation()
        {
            var h1 = ZeroTween.Delay(0.2f, null);
            var t1 = h1.AwaitAsync();
            Assert.That(t1.IsCompleted, Is.False);
            ZeroTweenScheduler.Tick(0.2f, 0.2f);
            Assert.That(t1.Wait(TimeSpan.FromSeconds(1)), Is.True);

            using var cts = new CancellationTokenSource();
            var h2 = ZeroTween.Delay(1f, null);
            var t2 = h2.AwaitAsync(cts.Token);
            cts.Cancel();
            Assert.That(h2.IsActive, Is.False);
            Assert.Throws<AggregateException>(() => t2.Wait(TimeSpan.FromSeconds(1)));
            Assert.That(t2.IsCanceled, Is.True);
        }

        [Test]
        public void OrphanTweenDriver_UpdateDoesNotTickAndSelfDestructs_AndResetAllPurgesStrays()
        {
            var driverType = typeof(ZeroTweenScheduler).GetNestedType("ZeroTweenDriver", System.Reflection.BindingFlags.NonPublic);
            Assert.That(driverType, Is.Not.Null);
            var updateMethod = driverType.GetMethod("Update", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(updateMethod, Is.Not.Null);

            int completed = 0;
            // Use 0f duration so even Time.deltaTime == 0f in EditMode would complete if Tick() ran unguarded.
            ZeroTween.Delay(0f, () => completed++);
            var orphanGo = new GameObject("OrphanTweenDriverTest");
            try
            {
                var orphan = orphanGo.AddComponent(driverType);
                updateMethod.Invoke(orphan, null);
                Assert.That(completed, Is.EqualTo(0));
                Assert.That(ZeroTween.ActiveCount, Is.EqualTo(1));
                Assert.That(orphanGo == null, Is.True);
            }
            finally
            {
                if (orphanGo != null)
                    UnityEngine.Object.DestroyImmediate(orphanGo);
            }

            var strayGo = new GameObject("StrayTweenDriverTest");
            try
            {
                strayGo.AddComponent(driverType);
                ZeroTweenScheduler.ResetAll(destroyDriver: true);
                Assert.That(strayGo == null, Is.True);
            }
            finally
            {
                if (strayGo != null)
                    UnityEngine.Object.DestroyImmediate(strayGo);
            }
        }
    }
}
