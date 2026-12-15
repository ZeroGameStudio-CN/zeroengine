using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using ZeroEngine.UI.Offscreen;

namespace ZeroEngine.UI.Tests.Runtime.Offscreen
{
    public sealed class OffscreenMarkerOverlayRuntimeTests
    {
        private GameObject cameraGo;
        private Camera testCamera;
        private OffscreenMarkerOverlay overlay;

        [SetUp]
        public void SetUp()
        {
            cameraGo = new GameObject("ZE_OffscreenTestCamera");
            cameraGo.transform.position = new Vector3(0f, 0f, -10f);
            testCamera = cameraGo.AddComponent<Camera>();
            testCamera.orthographic = true;
            testCamera.orthographicSize = 5f;
            testCamera.aspect = 16f / 9f;

            overlay = OffscreenMarkerOverlay.CreateStandalone(
                OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical),
                "ZE_TestOffscreenOverlay");
            overlay.DeltaTimeProvider = () => 1f / 60f;
        }

        [TearDown]
        public void TearDown()
        {
            OffscreenMarkerOverlay.SetSuppressedPredicate(null);
            if (overlay) Object.DestroyImmediate(overlay.gameObject);
            if (cameraGo) Object.DestroyImmediate(cameraGo);
        }

        [UnityTest]
        public IEnumerator TargetIdUpgrade_AlertReplacesGuidanceInPlaceWithoutDuplicates()
        {
            yield return null;

            const int sharedTargetId = 777;
            Vector3 offscreenRight = new(24f, 0f, 0f);

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(sharedTargetId, offscreenRight, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);

            Assert.AreEqual(1, overlay.CurrentVisibleCount);
            Assert.AreEqual(1, overlay.CurrentVisibleGuidanceCount);
            Assert.AreEqual(0, overlay.CurrentVisibleAlertCount);

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(sharedTargetId, offscreenRight, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.Submit(new OffscreenMarkerRequest(sharedTargetId, offscreenRight, OffscreenMarkerKind.AlertUnparryable, 320, pulseAge: 0.25f, urgency: 0.75f));
            overlay.EndFrameAndRender(testCamera);

            Assert.AreEqual(1, overlay.CurrentVisibleCount, "Alert must replace passive marker for identical TargetId.");
            Assert.AreEqual(0, overlay.CurrentVisibleGuidanceCount);
            Assert.AreEqual(1, overlay.CurrentVisibleAlertCount);
        }

        [UnityTest]
        public IEnumerator QueueOverflow_HighPriorityAlertEvictsLowPriorityAndIsNeverDropped()
        {
            yield return null;

            overlay.BeginFrame();
            // Flood queue beyond MaxQueuedRequests (32) with low-priority doors first
            for (int i = 1; i <= 40; i++)
            {
                overlay.Submit(new OffscreenMarkerRequest(
                    targetId: 1000 + i,
                    worldPosition: new Vector3(24f, (i % 7) - 3f, 0f),
                    kind: OffscreenMarkerKind.Door,
                    priority: 50));
            }

            // Now submit a fatal high-priority alert AFTER the flood
            overlay.Submit(new OffscreenMarkerRequest(
                targetId: 9999,
                worldPosition: new Vector3(-24f, 0f, 0f),
                kind: OffscreenMarkerKind.AlertUnparryable,
                priority: 320,
                urgency: 0.9f));
            overlay.EndFrameAndRender(testCamera);

            Assert.AreEqual(1, overlay.CurrentVisibleAlertCount, "High-priority combat alert must never be dropped when queue overflows.");
        }

        [UnityTest]
        public IEnumerator PresetSwitching_PreservesHostLayoutContextAndReusesSlotMaterials()
        {
            yield return null;

            overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, 0.20f), 0.04f);
            overlay.SetReservedViewportRects(new Rect(0f, 0f, 0.28f, 0.18f));

            var glowSlot0 = overlay.transform.Find("OffscreenEdgeGlow_0").GetComponent<Image>();
            Material initialMat = glowSlot0.material;
            Assert.IsNotNull(initialMat);

            OffscreenMarkerPreset[] presets =
            {
                OffscreenMarkerPreset.SciFiTactical,
                OffscreenMarkerPreset.CleanMinimal,
            };

            foreach (var preset in presets)
            {
                overlay.ApplyPreset(preset);
                Assert.AreEqual(preset, overlay.ActivePreset);
                Assert.AreEqual(OffscreenProjectionMode.ReferenceRay, overlay.LayoutContext.ProjectionMode);
                Assert.AreEqual(1, overlay.LayoutContext.ReservedViewportRects.Count);
                Assert.AreSame(initialMat, glowSlot0.material, "Switching built-in presets must reuse existing slot materials.");

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1, new Vector3(24f, 0f, 0f), OffscreenMarkerKind.Door, 120));
                overlay.Submit(new OffscreenMarkerRequest(2, new Vector3(-24f, 0f, 0f), OffscreenMarkerKind.AlertParryable, 240, urgency: 0.8f));
                overlay.EndFrameAndRender(testCamera);

                Assert.AreEqual(2, overlay.CurrentVisibleCount);
            }
        }

        [UnityTest]
        public IEnumerator UnifiedAntiOverlap_AlertAndDoorAtIdenticalPositionSeparateCleanly()
        {
            yield return null;

            Vector3 samePos = new(24f, 0f, 0f);
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(101, samePos, OffscreenMarkerKind.Door, 80));
            overlay.Submit(new OffscreenMarkerRequest(202, samePos, OffscreenMarkerKind.AlertParryable, 240, urgency: 0.5f));
            overlay.EndFrameAndRender(testCamera);

            Assert.AreEqual(2, overlay.CurrentVisibleCount);
            var p0 = ((RectTransform)overlay.transform.Find("OffscreenPointer_0")).anchoredPosition;
            var p1 = ((RectTransform)overlay.transform.Find("OffscreenPointer_1")).anchoredPosition;
            Assert.GreaterOrEqual(Vector2.Distance(p0, p1), 50f, "Door must yield away from Alert placed at the exact same position.");
        }

        [UnityTest]
        public IEnumerator StandaloneSuppression_IsIsolatedFromGlobalSingletonPredicate()
        {
            yield return null;

            bool globalSuppressed = true;
            bool localSuppressed = false;
            OffscreenMarkerOverlay.SetSuppressedPredicate(() => globalSuppressed);
            overlay.InstanceSuppressedPredicate = () => localSuppressed;

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(10, new Vector3(24f, 0f, 0f), OffscreenMarkerKind.AlertRanged, 280, urgency: 0.6f));
            overlay.EndFrameAndRender(testCamera);
            Assert.IsTrue(overlay.IsCanvasEnabled, "Standalone overlay must ignore global singleton suppression.");
            Assert.AreEqual(1, overlay.CurrentVisibleAlertCount);

            localSuppressed = true;
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(10, new Vector3(24f, 0f, 0f), OffscreenMarkerKind.AlertRanged, 280, urgency: 0.6f));
            overlay.EndFrameAndRender(testCamera);
            Assert.IsFalse(overlay.IsCanvasEnabled);
            Assert.AreEqual(0, overlay.CurrentVisibleCount);

            localSuppressed = false;
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(10, new Vector3(24f, 0f, 0f), OffscreenMarkerKind.AlertRanged, 280, urgency: 0.6f));
            overlay.EndFrameAndRender(testCamera);
            Assert.IsTrue(overlay.IsCanvasEnabled);
            Assert.AreEqual(1, overlay.CurrentVisibleAlertCount);
        }
    }
}
