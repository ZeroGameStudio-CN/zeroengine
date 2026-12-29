using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UI;
using ZeroEngine.UI.Offscreen;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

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
            // Flood queue beyond MaxQueuedRequests (2048) with low-priority doors first
            for (int i = 1; i <= 2100; i++)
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

        [UnityTest]
        public IEnumerator SameHorizontalPlane_MultipleEnemiesWithSubtleReferenceDrift_NeverSwapPositions()
        {
            yield return null;

            overlay.SetReservedViewportRects(
                new Rect(0f, 0f, 0.30f, 0.19f),
                new Rect(0f, 0.85f, 0.11f, 0.15f),
                new Rect(0.90f, 0.90f, 0.10f, 0.10f));

            int[] targetIds = { 500, 517, 534, 551, 568 };
            float expectedSpacing = overlay.ActiveTheme.GuidanceProjection.SeparationSpacingPx;

            foreach (float sideSign in new[] { 1f, -1f })
            {
                overlay.ClearFrameAndSlots();
                int[] baselineOrder = null;

                for (int frame = 0; frame < 180; frame++)
                {
                    float refY = 0.25f
                        + 0.002f * Mathf.Sin(frame * 0.18f)
                        - 0.003f * (1f - Mathf.Exp(-frame / 12f));
                    overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, refY), horizontalSnapHalfHeight: 0.045f);

                    overlay.BeginFrame();
                    for (int i = 0; i < targetIds.Length; i++)
                    {
                        overlay.Submit(new OffscreenMarkerRequest(
                            targetId: targetIds[i],
                            worldPosition: new Vector3(sideSign * (18f + i * 4f), -2.5f, 0f),
                            kind: OffscreenMarkerKind.EnemyIdle,
                            priority: 100,
                            ignoreViewportOnScreenTest: true));
                    }
                    overlay.EndFrameAndRender(testCamera);

                    Assert.AreEqual(targetIds.Length, overlay.CurrentVisibleCount);
                    Vector2[] positions = CapturePositionsByTargetId(targetIds);
                    AssertMinimumPairwiseSpacing(positions, expectedSpacing - 0.5f, frame, sideSign);

                    int[] currentOrder = ComputeVerticalOrderByTargetId(targetIds, positions);
                    if (baselineOrder == null)
                        baselineOrder = currentOrder;
                    else
                        CollectionAssert.AreEqual(baselineOrder, currentOrder, $"Same-floor enemies swapped order on frame {frame} (side={sideSign}).");
                }
            }
        }

        [UnityTest]
        public IEnumerator SameHorizontalPlane_SameSideGapOscillation_NeverSwapsAcrossFrames()
        {
            yield return null;

            // Runtime C1 regression: three same-level off-screen enemies with 0.2px refY oscillation.
            overlay.SetReservedViewportRects(new Rect(0f, 0f, 0.30f, 0.19f));
            float canvasH = GetCanvasHeight();
            int[] targetIds = { 601, 602, 603 };
            float[] vpXs = { -0.075f, -2.375f, -0.21875f };
            int[] baselineOrder = null;

            for (int frame = 0; frame < 120; frame++)
            {
                float refCanvasY = (frame % 2 == 0) ? -120.1f : -119.9f;
                overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, 0.5f + refCanvasY / canvasH), horizontalSnapHalfHeight: 0.045f);

                overlay.BeginFrame();
                for (int i = 0; i < targetIds.Length; i++)
                {
                    Vector3 worldPos = testCamera.ViewportToWorldPoint(new Vector3(vpXs[i], 0.20f, 10f));
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: targetIds[i],
                        worldPosition: worldPos,
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                overlay.EndFrameAndRender(testCamera);

                Vector2[] positions = CapturePositionsByTargetId(targetIds);
                AssertMinimumPairwiseSpacing(positions, overlay.ActiveTheme.GuidanceProjection.SeparationSpacingPx - 0.5f, frame, -1f);
                int[] order = ComputeVerticalOrderByTargetId(targetIds, positions);
                if (baselineOrder == null) baselineOrder = order;
                else CollectionAssert.AreEqual(baselineOrder, order, $"C1 runtime swapped on frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator SameHorizontalPlane_NearCoplanarVerticalWobble_PreservesStableOrder()
        {
            yield return null;

            int[] targetIds = { 800, 801, 802 };
            float expectedSpacing = overlay.ActiveTheme.GuidanceProjection.SeparationSpacingPx;
            int[] baselineOrder = null;

            for (int frame = 0; frame < 180; frame++)
            {
                overlay.BeginFrame();
                for (int i = 0; i < targetIds.Length; i++)
                {
                    float worldY = 0.22f * Mathf.Sin(frame * 0.11f + i * 2.1f);
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: targetIds[i],
                        worldPosition: new Vector3(24f + i * 2f, worldY, 0f),
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                overlay.EndFrameAndRender(testCamera);

                Vector2[] positions = CapturePositionsByTargetId(targetIds);
                AssertMinimumPairwiseSpacing(positions, expectedSpacing - 1.0f, frame, 1f);

                int[] currentOrder = ComputeVerticalOrderByTargetId(targetIds, positions);
                if (baselineOrder == null) baselineOrder = currentOrder;
                else CollectionAssert.AreEqual(baselineOrder, currentOrder, $"Near-coplanar wobble swapped order on frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator SameHorizontalPlane_LeftEdgeHudWallSlowCycles_ZeroSwapsAcrossEntireRun()
        {
            yield return null;

            // Runtime C2 regression: slow full-amplitude cycle between -245 and -220 next to bottom-left HUD.
            overlay.SetReservedViewportRects(
                new Rect(0f, 0f, 0.30f, 0.19f),
                new Rect(0f, 0.85f, 0.11f, 0.15f),
                new Rect(0.90f, 0.90f, 0.10f, 0.10f));

            int[] targetIds = { 900, 901, 902, 903, 904 };
            float expectedSpacing = overlay.ActiveTheme.GuidanceProjection.SeparationSpacingPx;
            float canvasH = GetCanvasHeight();
            float bottomHudTopY = (0.19f - 0.5f) * canvasH + 22f;
            int[] baselineOrder = null;

            for (int frame = 0; frame < 180; frame++)
            {
                float offsetFromHud = Mathf.Lerp(expectedSpacing - 12f, expectedSpacing + 35f, 0.5f + 0.5f * Mathf.Sin(frame * 0.10f));
                float refY = 0.5f + (bottomHudTopY + offsetFromHud) / canvasH;
                overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, refY), horizontalSnapHalfHeight: 0.045f);

                overlay.BeginFrame();
                for (int i = 0; i < targetIds.Length; i++)
                {
                    Vector3 worldPos = testCamera.ViewportToWorldPoint(new Vector3(-0.25f - i * 0.15f, refY, 10f));
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: targetIds[i],
                        worldPosition: worldPos,
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                overlay.EndFrameAndRender(testCamera);

                Vector2[] positions = CapturePositionsByTargetId(targetIds);
                for (int i = 0; i < targetIds.Length; i++)
                    Assert.GreaterOrEqual(positions[i].y, bottomHudTopY - 0.5f, $"Marker {i} entered bottom-left HUD on frame {frame}.");
                AssertMinimumPairwiseSpacing(positions, expectedSpacing - 0.5f, frame, -1f);

                int[] currentOrder = ComputeVerticalOrderByTargetId(targetIds, positions);
                if (baselineOrder == null) baselineOrder = currentOrder;
                else CollectionAssert.AreEqual(baselineOrder, currentOrder, $"C2 HUD wall slow cycle swapped order on frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator SameHorizontalPlane_SixAlertsThreeIdlesOverflow_NeverCrossesScreen()
        {
            yield return null;

            // Runtime C3 regression: 6 Alerts + 3 Idles overflowing Left edge with HUD rects.
            overlay.SetReservedViewportRects(
                new Rect(0f, 0f, 0.30f, 0.19f),
                new Rect(0f, 0.85f, 0.11f, 0.15f));

            float canvasH = GetCanvasHeight();
            int[] targetIds = { 701, 702, 703, 704, 705, 706, 707, 708, 709 };
            int[] baselineOrder = null;
            Vector2[] prevPositions = null;

            for (int frame = 0; frame < 90; frame++)
            {
                float refCanvasY = (frame % 2 == 0) ? -249.50f : -249.25f;
                float refY = Mathf.Clamp(0.5f + refCanvasY / canvasH, 0.20f, 0.48f);
                overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, refY), horizontalSnapHalfHeight: 0.045f);

                overlay.BeginFrame();
                for (int i = 0; i < targetIds.Length; i++)
                {
                    bool isAlert = i < 6;
                    Vector3 worldPos = testCamera.ViewportToWorldPoint(new Vector3(-0.30f - i * 0.10f, refY, 10f));
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: targetIds[i],
                        worldPosition: worldPos,
                        kind: isAlert ? OffscreenMarkerKind.AlertUnparryable : OffscreenMarkerKind.EnemyIdle,
                        priority: isAlert ? 320 : 100,
                        ignoreViewportOnScreenTest: true,
                        urgency: isAlert ? 0.6f : 0f));
                }
                overlay.EndFrameAndRender(testCamera);

                Assert.AreEqual(targetIds.Length, overlay.CurrentVisibleCount);
                Vector2[] positions = CapturePositionsByTargetId(targetIds);
                int[] order = ComputeVerticalOrderByTargetId(targetIds, positions);
                if (baselineOrder == null)
                {
                    baselineOrder = order;
                }
                else
                {
                    CollectionAssert.AreEqual(baselineOrder, order, $"C3 overflow swapped order on frame {frame}.");
                    for (int i = 0; i < positions.Length; i++)
                        Assert.Less(Mathf.Abs(positions[i].y - prevPositions[i].y), 5f, $"C3 overflow leaped on frame {frame} for target {targetIds[i]}.");
                }
                prevPositions = positions;
            }
        }

        [UnityTest]
        public IEnumerator MidEdgeHudObstacle_CrossingDisconnectedSegment_NeverDeadlocksOrOverlaps()
        {
            yield return null;

            // Runtime I1 regression: mid-edge HUD rect splitting Left edge into two disconnected segments.
            overlay.SetReservedViewportRects(new Rect(0f, 0.25f, 0.30f, 0.10f));
            float canvasH = GetCanvasHeight();
            float hudBottomY = (0.25f - 0.5f) * canvasH - 22f;
            float hudTopY = (0.35f - 0.5f) * canvasH + 22f;
            int[] targetIds = { 1101, 1102 };

            // In LegacyCenter mode, ray from (0.5, 0.5) to (-0.25, 0.05) hits Left edge around Y ~ -310.5
            // (clearly below the mid-edge HUD [0.25, 0.35] -> both markers start cleanly in lower segment).
            for (int frame = 0; frame < 15; frame++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1101, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.05f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.Submit(new OffscreenMarkerRequest(1102, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.05f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.EndFrameAndRender(testCamera);
            }

            Vector2[] phase1Pos = CapturePositionsByTargetId(targetIds);
            Assert.LessOrEqual(phase1Pos[0].y, hudBottomY + 0.5f, "Phase 1 target 1101 must start in lower segment below mid-edge HUD.");
            Assert.LessOrEqual(phase1Pos[1].y, hudBottomY + 0.5f, "Phase 1 target 1102 must start in lower segment below mid-edge HUD.");
            Assert.GreaterOrEqual(Vector2.Distance(phase1Pos[0], phase1Pos[1]), 67f, "Phase 1 targets must separate cleanly in lower segment.");

            // Phase 2: Target 1101 moves above HUD midpoint into upper segment (vpY = 0.40 -> Left edge 0.433 > 0.35)
            // while Target 1102 stays below HUD (vpY = 0.10 -> Left edge 0.233 < 0.25).
            for (int frame = 0; frame < 30; frame++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1101, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.40f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.Submit(new OffscreenMarkerRequest(1102, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.10f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.EndFrameAndRender(testCamera);

                Vector2[] pos = CapturePositionsByTargetId(targetIds);
                Assert.GreaterOrEqual(pos[0].y, hudTopY - 0.5f, $"Target 1101 deadlocked below mid-edge HUD on frame {frame}.");
                Assert.LessOrEqual(pos[1].y, hudBottomY + 0.5f, $"Target 1102 entered mid-edge HUD on frame {frame}.");
                Assert.GreaterOrEqual(Vector2.Distance(pos[0], pos[1]), 67f, $"Targets overlapped across mid-edge HUD on frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator SameHorizontalPlane_RepeatedAlertUpgradeDowngrade_PreservesOrderAndSpacingEveryFrame()
        {
            yield return null;

            // Runtime I2 + R2B-I2 regression: check EVERY single frame including upgrade frame 1 with exact category spacing.
            int[] targetIds = { 1001, 1002, 1003 };
            float idleSpacing = overlay.ActiveTheme.GuidanceProjection.SeparationSpacingPx;
            float alertSpacing = overlay.ActiveTheme.AlertProjection.SeparationSpacingPx;
            float alertIdleSpacing = 0.5f * (idleSpacing + alertSpacing);
            int[] baselineOrder = null;

            for (int frame = 0; frame < 150; frame++)
            {
                bool thirdIsAlert = ((frame / 25) % 2) == 1;
                float refY = 0.25f + 0.0015f * Mathf.Sin(frame * 0.2f);
                overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, refY), horizontalSnapHalfHeight: 0.045f);

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1001, new Vector3(18f, -2.5f, 0f), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.Submit(new OffscreenMarkerRequest(1002, new Vector3(22f, -2.5f, 0f), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                if (thirdIsAlert)
                    overlay.Submit(new OffscreenMarkerRequest(1003, new Vector3(26f, -2.5f, 0f), OffscreenMarkerKind.AlertUnparryable, 320, urgency: 0.7f));
                else
                    overlay.Submit(new OffscreenMarkerRequest(1003, new Vector3(26f, -2.5f, 0f), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.EndFrameAndRender(testCamera);

                Vector2[] pos = CapturePositionsByTargetId(targetIds);
                AssertMinimumPairwiseSpacing(pos, idleSpacing - 0.5f, frame, 1f);
                if (thirdIsAlert)
                {
                    Assert.GreaterOrEqual(Mathf.Abs(pos[2].y - pos[1].y), alertIdleSpacing - 0.5f,
                        $"Alert-Idle axial spacing fell short on frame {frame} (expected >= {alertIdleSpacing - 0.5f:F1}px).");
                    Assert.GreaterOrEqual(Mathf.Abs(pos[2].y - pos[0].y), alertIdleSpacing - 0.5f,
                        $"Alert-Idle axial spacing fell short vs target 1001 on frame {frame}.");
                }

                int[] order = ComputeVerticalOrderByTargetId(targetIds, pos);
                if (baselineOrder == null) baselineOrder = order;
                else CollectionAssert.AreEqual(baselineOrder, order, $"Repeated Alert upgrade/downgrade inverted order on frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator QueueOverflow_AlternatingSubmissionOrder_ProducesIdenticalVisibleSet()
        {
            yield return null;

            // Runtime I4 regression: 33 equal-priority Idle targets submitted in alternating forward/reverse order
            // must admit and display the exact same deterministic TargetId subset (1..8) every frame.
            int maxGuidance = overlay.ActiveTheme.GuidanceProjection.MaxVisibleMarkers;
            for (int frame = 0; frame < 20; frame++)
            {
                bool reverse = (frame % 2) == 1;
                overlay.BeginFrame();
                for (int k = 0; k < 33; k++)
                {
                    int id = reverse ? (33 - k) : (1 + k);
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: id,
                        worldPosition: new Vector3(24f, 0f, 0f),
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                overlay.EndFrameAndRender(testCamera);

                Assert.AreEqual(maxGuidance, overlay.CurrentVisibleGuidanceCount);
                for (int expectedId = 1; expectedId <= maxGuidance; expectedId++)
                {
                    Assert.IsTrue(overlay.TryGetVisibleMarkerState(expectedId, out _, out _),
                        $"TargetId {expectedId} missing on frame {frame} (reverse={reverse}).");
                }
                Assert.IsFalse(overlay.TryGetVisibleMarkerState(maxGuidance + 1, out _, out _),
                    $"TargetId {maxGuidance + 1} should not displace lower TargetIds on frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator MidEdgeHudObstacle_ConvergingIntoSameSegment_NeverInvertsOrOverlaps()
        {
            yield return null;

            // Runtime R2B-I1 regression: two Idles on opposite sides of mid-edge HUD [0.25, 0.35]
            // converging simultaneously into the upper segment must never invert or overlap on frame 1.
            overlay.SetReservedViewportRects(new Rect(0f, 0.25f, 0.30f, 0.10f));
            float canvasH = GetCanvasHeight();
            float hudBottomY = (0.25f - 0.5f) * canvasH - 22f;
            float hudTopY = (0.35f - 0.5f) * canvasH + 22f;
            int[] targetIds = { 1201, 1202 };

            for (int frame = 0; frame < 15; frame++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1201, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.15f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.Submit(new OffscreenMarkerRequest(1202, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.29f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.EndFrameAndRender(testCamera);
            }

            Vector2[] startPos = CapturePositionsByTargetId(targetIds);
            Assert.LessOrEqual(startPos[0].y, hudBottomY + 0.5f, "Target 1201 must begin below mid-edge HUD.");
            Assert.GreaterOrEqual(startPos[1].y, hudTopY - 0.5f, "Target 1202 must begin above mid-edge HUD.");

            // Both converge simultaneously to (-0.25, 0.40) in upper segment.
            for (int frame = 0; frame < 30; frame++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1201, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.40f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.Submit(new OffscreenMarkerRequest(1202, testCamera.ViewportToWorldPoint(new Vector3(-0.25f, 0.40f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.EndFrameAndRender(testCamera);

                Vector2[] pos = CapturePositionsByTargetId(targetIds);
                Assert.GreaterOrEqual(pos[0].y, hudTopY - 0.5f, $"Target 1201 entered HUD on convergence frame {frame}.");
                Assert.GreaterOrEqual(pos[1].y, hudTopY - 0.5f, $"Target 1202 entered HUD on convergence frame {frame}.");
                Assert.Less(pos[0].y, pos[1].y, $"Targets inverted vertical order on convergence frame {frame}.");
                Assert.GreaterOrEqual(pos[1].y - pos[0].y, 67.5f,
                    $"Targets overlapped ({pos[1].y - pos[0].y:F2}px) on convergence frame {frame}.");
            }
        }

        [UnityTest]
        public IEnumerator DynamicSafeViewportRect_ShrinksBounds_ClampsPerpendicularCoordinateOnFrameOne()
        {
            yield return null;

            // Runtime R2B-I3b regression: shrinking safeViewportRect bottom from 0.0 -> 0.2 while a marker sits
            // on the Bottom edge must clamp the perpendicular Y coordinate inside safe area immediately on frame 1.
            float canvasH = GetCanvasHeight();
            float edgeMargin = overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float shrunkMinY = (0.2f - 0.5f) * canvasH + edgeMargin;

            overlay.SetSafeViewportRect(new Rect(0f, 0f, 1f, 1f));
            for (int frame = 0; frame < 10; frame++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(1301, testCamera.ViewportToWorldPoint(new Vector3(0.5f, -0.35f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
                overlay.EndFrameAndRender(testCamera);
            }

            Assert.IsTrue(overlay.TryGetVisibleMarkerState(1301, out Vector2 beforePos, out OffscreenEdge beforeEdge));
            Assert.AreEqual(OffscreenEdge.Bottom, beforeEdge);
            Assert.Less(beforePos.y, shrunkMinY - 50f);

            // Shrink safe area and verify IMMEDIATE frame-1 compliance.
            overlay.SetSafeViewportRect(new Rect(0f, 0.2f, 1f, 0.8f));
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(1301, testCamera.ViewportToWorldPoint(new Vector3(0.5f, -0.35f, 10f)), OffscreenMarkerKind.EnemyIdle, 100, ignoreViewportOnScreenTest: true));
            overlay.EndFrameAndRender(testCamera);

            Assert.IsTrue(overlay.TryGetVisibleMarkerState(1301, out Vector2 frame1Pos, out OffscreenEdge frame1Edge));
            Assert.AreEqual(OffscreenEdge.Bottom, frame1Edge);
            Assert.GreaterOrEqual(frame1Pos.y, shrunkMinY - 0.5f,
                $"Dynamic SetSafeViewportRect allowed Bottom marker Y={frame1Pos.y:F2} below safe minY={shrunkMinY:F2} on frame 1.");
        }

        [UnityTest]
        public IEnumerator SameTargetIdDeduplication_FullQueue_AlertAlwaysBeatsSamePriorityIdleRegardlessOfOrder()
        {
            yield return null;

            // Runtime R2B-I4 regression: with 32 equal-priority Idles filling the queue, submitting same-ID (99)
            // Alert + Idle with identical priority 100 must yield visible Alert in BOTH submission orders.
            for (int orderMode = 0; orderMode < 2; orderMode++)
            {
                bool alertFirst = orderMode == 0;
                overlay.BeginFrame();
                for (int id = 1; id <= 32; id++)
                {
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: id,
                        worldPosition: new Vector3(24f, 0f, 0f),
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }

                var alertReq = new OffscreenMarkerRequest(
                    targetId: 99,
                    worldPosition: new Vector3(24f, 0f, 0f),
                    kind: OffscreenMarkerKind.AlertParryable,
                    priority: 100,
                    ignoreViewportOnScreenTest: true,
                    urgency: 0.7f);
                var idleReq = new OffscreenMarkerRequest(
                    targetId: 99,
                    worldPosition: new Vector3(24f, 0f, 0f),
                    kind: OffscreenMarkerKind.EnemyIdle,
                    priority: 100,
                    ignoreViewportOnScreenTest: true);

                if (alertFirst)
                {
                    overlay.Submit(in alertReq);
                    overlay.Submit(in idleReq);
                }
                else
                {
                    overlay.Submit(in idleReq);
                    overlay.Submit(in alertReq);
                }

                overlay.EndFrameAndRender(testCamera);

                Assert.AreEqual(1, overlay.CurrentVisibleAlertCount,
                    $"Same-ID Alert was overwritten by same-priority Idle (alertFirst={alertFirst}).");
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(99, out _, out _),
                    $"TargetId 99 Alert missing from visible set (alertFirst={alertFirst}).");
            }
        }

        [UnityTest]
        public IEnumerator WarmRenderLoop_ZeroGcAllocationPerFrame()
        {
            yield return null;

            // Runtime R2B-I5 regression: 30 real PlayMode frames with 20 (>16) reserved rects and rotating TargetIds
            // must allocate zero managed bytes inside the offscreen render loop.
            overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, 0.25f), horizontalSnapHalfHeight: 0.045f);
            var twentyRects = new Rect[20];
            twentyRects[0] = new Rect(0f, 0f, 0.30f, 0.19f);
            twentyRects[1] = new Rect(0f, 0.85f, 0.11f, 0.15f);
            for (int r = 2; r < 20; r++)
                twentyRects[r] = new Rect(0.35f + (r % 5) * 0.06f, 0.40f + (r / 5) * 0.05f, 0.04f, 0.03f);
            overlay.SetReservedViewportRects(twentyRects);

            void RenderStep(int f)
            {
                float refY = 0.25f + 0.002f * Mathf.Sin(f * 0.2f);
                overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, refY), horizontalSnapHalfHeight: 0.045f);
                int idWaveBase = 2000 + (f / 3) * 10;
                overlay.BeginFrame();
                for (int i = 0; i < 6; i++)
                {
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: idWaveBase + i,
                        worldPosition: new Vector3(-20f - i * 3f, -2.5f, 0f),
                        kind: i < 2 ? OffscreenMarkerKind.AlertParryable : OffscreenMarkerKind.EnemyIdle,
                        priority: i < 2 ? 240 : 100,
                        ignoreViewportOnScreenTest: true,
                        urgency: i < 2 ? 0.5f : 0f));
                }
                overlay.EndFrameAndRender(testCamera);
            }

            // Warm up caches, dictionaries, and Canvas mesh state across 10 real PlayMode frames.
            for (int f = 0; f < 10; f++)
            {
                RenderStep(f);
                yield return null;
            }

            Assert.That(() =>
            {
                var probe = new byte[256];
                System.GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");

            int currentFrame = 0;
            TestDelegate runRenderStep = () => RenderStep(currentFrame);
            for (int f = 10; f < 40; f++)
            {
                currentFrame = f;
                Assert.That(runRenderStep, AllocIs.Not.AllocatingGCMemory(),
                    $"Warm offscreen render loop allocated on PlayMode frame {f} (20 reserved rects + ID rotation).");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator TrackedStateBudget_MixedOldAndNewIdsAtCapacity_NeverExceedsCapOrAllocates()
        {
            yield return null;

            // Runtime R3B-I5 regression: fill trackedStates to exact capacity 64 (4 + 7*8 + 4 distinct IDs within 0.35s),
            // then repeatedly submit the 4 oldest active IDs mixed with 4 brand-new IDs.
            // Budget eviction must exclude active current-frame IDs so count never exceeds 64 and GC remains 0 B.
            var trackedField = typeof(OffscreenMarkerOverlay).GetField(
                "trackedStates",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(trackedField);
            var trackedStatesCollection = (System.Collections.ICollection)trackedField.GetValue(overlay);

            overlay.ConfigureSideScrollerProjection(new Vector2(0.5f, 0.25f), horizontalSnapHalfHeight: 0.045f);
            int[] waveSizes = { 4, 8, 8, 8, 8, 8, 8, 8, 4 }; // sum == 64
            int nextId = 5000;
            for (int w = 0; w < waveSizes.Length; w++)
            {
                overlay.BeginFrame();
                for (int i = 0; i < waveSizes[w]; i++)
                {
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: nextId++,
                        worldPosition: new Vector3(-20f - i * 2f, -2.5f, 0f),
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                overlay.EndFrameAndRender(testCamera);
                Assert.LessOrEqual(trackedStatesCollection.Count, 64, $"TrackedStateCount exceeded 64 during fill wave {w}.");
                yield return null;
            }
            Assert.AreEqual(64, trackedStatesCollection.Count, "Setup should reach exact TrackedStateCapacity (64).");

            // Warm 1 mixed eviction frame so Canvas/material state is settled, then verify 20 real frames at 0 B GC.
            void SubmitMixedChurn(int step)
            {
                overlay.BeginFrame();
                // 4 oldest active IDs (5000..5003) that must NOT be evicted while active this frame:
                for (int i = 0; i < 4; i++)
                {
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: 5000 + i,
                        worldPosition: new Vector3(-20f - i * 2f, -2.5f, 0f),
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                // 4 brand-new IDs forcing budget eviction of 4 INACTIVE entries:
                for (int i = 0; i < 4; i++)
                {
                    overlay.Submit(new OffscreenMarkerRequest(
                        targetId: 6000 + step * 4 + i,
                        worldPosition: new Vector3(-30f - i * 2f, -2.5f, 0f),
                        kind: OffscreenMarkerKind.EnemyIdle,
                        priority: 100,
                        ignoreViewportOnScreenTest: true));
                }
                overlay.EndFrameAndRender(testCamera);
            }

            SubmitMixedChurn(0);
            Assert.LessOrEqual(trackedStatesCollection.Count, 64, "TrackedStateCount exceeded 64 on first mixed churn frame (expected <= 64, not 68).");
            yield return null;

            Assert.That(() =>
            {
                var probe = new byte[256];
                System.GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");

            int currentChurnStep = 0;
            TestDelegate runMixedChurn = () => SubmitMixedChurn(currentChurnStep);
            for (int f = 1; f <= 20; f++)
            {
                currentChurnStep = f;
                Assert.That(runMixedChurn, AllocIs.Not.AllocatingGCMemory(),
                    $"Mixed active/new ID budget churn allocated on PlayMode frame {f}.");
                Assert.LessOrEqual(trackedStatesCollection.Count, 64, $"TrackedStateCount exceeded 64 on churn frame {f}.");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator DefaultThemeIconMarker_ClearsInnerHudAndAdjacentCornerIcon()
        {
            yield return null;

            var tex = new Texture2D(8, 8);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            try
            {
                // A2-HUD: Left Guidance marker with icon vs inner HUD starting at x=80px.
                var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
                if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
                float hudX0 = 80f / canvasSize.x;
                float hudW = 220f / canvasSize.x;
                overlay.SetReservedViewportRects(new Rect(hudX0, 0.40f, hudW, 0.20f));
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(
                    targetId: 7101,
                    worldPosition: new Vector3(-24f, 0f, 0f),
                    kind: OffscreenMarkerKind.Guidance,
                    priority: 120,
                    icon: sprite));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7101, out Vector2 iconMarkerPos, out OffscreenEdge iconEdge));
                Assert.AreEqual(OffscreenEdge.Left, iconEdge);
                float hudMinY = (0.40f - 0.5f) * canvasSize.y - 34f;
                float hudMaxY = (0.60f - 0.5f) * canvasSize.y + 34f;
                Assert.IsTrue(iconMarkerPos.y <= hudMinY + 0.5f || iconMarkerPos.y >= hudMaxY - 0.5f,
                    $"Default-theme icon marker penetrated inner HUD at x=80px (Y={iconMarkerPos.y:F2}, blocked [{hudMinY:F1},{hudMaxY:F1}]).");

                // A2-Corner: Right + Top icon markers near top-right corner must keep rendered IconRoot centers separated.
                overlay.SetReservedViewportRects();
                overlay.ResetSmoothing();
                float zDist = Mathf.Abs(testCamera.transform.position.z);
                float maxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
                float maxY = canvasSize.y * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
                float rightDyVp = (maxY - 48f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
                float topDxVp = (maxX - 48f) / maxY * (0.6f * canvasSize.y / canvasSize.x);
                Vector3 rightCornerWorld = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + rightDyVp, zDist));
                Vector3 topCornerWorld = testCamera.ViewportToWorldPoint(new Vector3(0.5f + topDxVp, 0.5f + 0.6f, zDist));
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(7102, rightCornerWorld, OffscreenMarkerKind.Guidance, 120, icon: sprite));
                overlay.Submit(new OffscreenMarkerRequest(7103, topCornerWorld, OffscreenMarkerKind.Guidance, 120, icon: sprite));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7102, out Vector2 rightPos, out OffscreenEdge eR));
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7103, out Vector2 topPos, out OffscreenEdge eT));
                Assert.AreEqual(OffscreenEdge.Right, eR);
                Assert.AreEqual(OffscreenEdge.Top, eT);
                float inwardOffset = overlay.ActiveTheme.ResolveIconInwardOffsetPx(OffscreenMarkerKind.Guidance);
                Vector2 rightIconCenter = rightPos + Vector2.left * inwardOffset;
                Vector2 topIconCenter = topPos + Vector2.down * inwardOffset;
                float iconDist = Vector2.Distance(rightIconCenter, topIconCenter);
                Assert.GreaterOrEqual(iconDist, 43.0f,
                    $"Adjacent corner icons collided (iconDist={iconDist:F2}px, expected >= 43px).");
            }
            finally
            {
                Object.Destroy(sprite);
                Object.Destroy(tex);
            }
        }

        [UnityTest]
        public IEnumerator Stage3b_DampingVerticalMarkerAndTopNewcomer_MaintainsVisualCornerSpacing()
        {
            yield return null;

            // Regression A3: Right marker settles near top-right corner (maxX, maxY-1), then moves downward to (maxX, maxY-70)
            // so Stage 3a visually damps slowly while a Top newcomer spawns at (maxX-1, maxY). Stage 3b must keep live visual spacing >= 68px.
            overlay.DeltaTimeProvider = () => 1f / 60f;
            var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
            float maxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float maxY = canvasSize.y * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float zDist = Mathf.Abs(testCamera.transform.position.z);
            float highDyVp = (maxY - 1f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float lowDyVp = (maxY - 70f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float topDxVp = (maxX - 1f) / maxY * (0.6f * canvasSize.y / canvasSize.x);
            Vector3 rightHigh = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + highDyVp, zDist));
            Vector3 rightLower = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + lowDyVp, zDist));
            Vector3 topCorner = testCamera.ViewportToWorldPoint(new Vector3(0.5f + topDxVp, 0.5f + 0.6f, zDist));

            // Frame 0: settle Right marker near the top-right corner.
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(7201, rightHigh, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);
            Assert.IsTrue(overlay.TryGetVisibleMarkerState(7201, out _, out OffscreenEdge rEdge0));
            Assert.AreEqual(OffscreenEdge.Right, rEdge0);

            // Frames 1..20: Right moves down (visually lagging near corner), Top newcomer enters right at corner.
            for (int f = 1; f <= 20; f++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(7201, rightLower, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(7202, topCorner, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7201, out Vector2 posR, out OffscreenEdge eR));
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7202, out Vector2 posT, out OffscreenEdge eT));
                Assert.AreEqual(OffscreenEdge.Right, eR);
                Assert.AreEqual(OffscreenEdge.Top, eT);
                float visualDist = Vector2.Distance(posR, posT);
                Assert.GreaterOrEqual(visualDist, 67.5f,
                    $"Stage 3b corner visual collision on frame {f}: Right={posR}, Top={posT}, dist={visualDist:F2}px < 68px.");
            }
        }

        [UnityTest]
        public IEnumerator UniversalOptions_SafeAreaEdgeGlowSortingOrderAndHighDensityOnScreenNoStarvation()
        {
            yield return null;

            // 1) Configurable SortingOrder & SafeViewportRect + ConstrainEdgeGlowToSafeArea.
            overlay.SetSortingOrder(215);
            Assert.AreEqual(215, overlay.SortingOrder);
            Assert.AreEqual(215, overlay.GetComponent<Canvas>().sortingOrder);

            var leftHalf = new Rect(0f, 0f, 0.5f, 1f);
            overlay.SetSafeViewportRect(leftHalf);
            overlay.SetConstrainEdgeGlowToSafeArea(true);
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(7301, new Vector3(24f, 0f, 0f), OffscreenMarkerKind.AlertUnparryable, 320, urgency: 0.8f));
            overlay.EndFrameAndRender(testCamera);

            Assert.IsTrue(overlay.TryGetVisibleMarkerState(7301, out Vector2 pos, out OffscreenEdge edge));
            Assert.AreEqual(OffscreenEdge.Right, edge);
            Assert.LessOrEqual(pos.x, -33.5f, $"Half-screen safe viewport leaked marker past X=0 (X={pos.x:F2}).");

            var glowRect = overlay.transform.Find("OffscreenEdgeGlow_0").GetComponent<RectTransform>();
            Assert.LessOrEqual(glowRect.anchoredPosition.x, 0.5f,
                $"ConstrainEdgeGlowToSafeArea failed to align glow arc inside [0, 0.5] (glow X={glowRect.anchoredPosition.x:F2}).");

            // 2) 300 same-priority ON-SCREEN enemies must NOT starve a 301st OFF-SCREEN enemy before visibility culling (I2).
            overlay.SetSafeViewportRect(new Rect(0f, 0f, 1f, 1f));
            overlay.SetConstrainEdgeGlowToSafeArea(false);
            overlay.ResetSmoothing();
            overlay.BeginFrame();
            for (int i = 1; i <= 300; i++)
            {
                overlay.Submit(new OffscreenMarkerRequest(
                    targetId: 7400 + i,
                    worldPosition: new Vector3((i % 5) - 2f, 0f, 0f),
                    kind: OffscreenMarkerKind.EnemyIdle,
                    priority: 100));
            }
            overlay.Submit(new OffscreenMarkerRequest(
                targetId: 7999,
                worldPosition: new Vector3(-24f, 0f, 0f),
                kind: OffscreenMarkerKind.EnemyIdle,
                priority: 100));
            overlay.EndFrameAndRender(testCamera);

            Assert.AreEqual(1, overlay.CurrentVisibleCount, "300 on-screen targets starved the off-screen target before visibility culling.");
            Assert.IsTrue(overlay.TryGetVisibleMarkerState(7999, out _, out OffscreenEdge offEdge));
            Assert.AreEqual(OffscreenEdge.Left, offEdge);

            // 3) Left-half SafeViewportRect Top alert EdgeGlow must stay completely inside X <= 0 (I3).
            overlay.ResetSmoothing();
            overlay.SetSafeViewportRect(leftHalf);
            overlay.SetConstrainEdgeGlowToSafeArea(true);
            float zDist = Mathf.Abs(testCamera.transform.position.z);
            Vector3 topRightOfLeftHalf = testCamera.ViewportToWorldPoint(new Vector3(0.49f, 1.35f, zDist));
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(7801, topRightOfLeftHalf, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 0.5f));
            overlay.EndFrameAndRender(testCamera);
            float glowRightEdge = glowRect.anchoredPosition.x + glowRect.sizeDelta.x * 0.5f;
            Assert.LessOrEqual(glowRightEdge, 0.5f,
                $"Top EdgeGlow intruded past left-half safe boundary X=0 (center={glowRect.anchoredPosition.x:F2}, width={glowRect.sizeDelta.x:F2}, right={glowRightEdge:F2}).");
        }

        [UnityTest]
        public IEnumerator Stage3b_CornerDampingConflictsWithNarrowHudSegment_FallsBackWithoutSpacingCollapse()
        {
            yield return null;

            // Regression C2 Counterexample 1: Right lags (maxY-1 -> maxY-70) while Top sits in narrow HUD segment near corner.
            // Stage 3b must snap lagging Right to its feasible Stage 2 target rather than collapsing corner spacing to ~20px.
            overlay.DeltaTimeProvider = () => 1f / 60f;
            var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
            float maxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float maxY = canvasSize.y * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float zDist = Mathf.Abs(testCamera.transform.position.z);

            float hudMinX = (maxX - 220f) / canvasSize.x + 0.5f;
            float hudMaxX = (maxX - 30f) / canvasSize.x + 0.5f;
            float hudMinY = (maxY + 14f) / canvasSize.y + 0.5f;
            overlay.SetReservedViewportRects(new Rect(hudMinX, hudMinY, hudMaxX - hudMinX, 21f / canvasSize.y));

            float highDyVp = (maxY - 1f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float lowDyVp = (maxY - 70f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float topDxVp = (maxX - 1f) / maxY * (0.6f * canvasSize.y / canvasSize.x);
            Vector3 rightHigh = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + highDyVp, zDist));
            Vector3 rightLower = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + lowDyVp, zDist));
            Vector3 topCorner = testCamera.ViewportToWorldPoint(new Vector3(0.5f + topDxVp, 0.5f + 0.6f, zDist));

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(7501, rightHigh, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(7501, rightLower, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.Submit(new OffscreenMarkerRequest(7502, topCorner, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);

            Assert.IsTrue(overlay.TryGetVisibleMarkerState(7501, out Vector2 posR, out OffscreenEdge eR));
            Assert.IsTrue(overlay.TryGetVisibleMarkerState(7502, out Vector2 posT, out OffscreenEdge eT));
            Assert.AreEqual(OffscreenEdge.Right, eR);
            Assert.AreEqual(OffscreenEdge.Top, eT);
            float dist1 = Vector2.Distance(posR, posT);
            Assert.GreaterOrEqual(dist1, 67.5f,
                $"C2 Counterexample 1 collapsed corner visual spacing to {dist1:F2}px (R={posR}, T={posT}).");

            // Regression C2 Counterexample 2: Two Top markers (Alert + Icon Guidance) behind HUD while Right Icon lags.
            var tex = new Texture2D(8, 8);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            try
            {
                overlay.ResetSmoothing();
                float hud2MinX = (maxX - 220f) / canvasSize.x + 0.5f;
                float hud2MaxX = (maxX - 126f) / canvasSize.x + 0.5f;
                float hud2MinY = (maxY + 25f) / canvasSize.y + 0.5f;
                overlay.SetReservedViewportRects(new Rect(hud2MinX, hud2MinY, hud2MaxX - hud2MinX, 6f / canvasSize.y));

                float low2DyVp = (maxY - 155f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
                float alertMaxY = canvasSize.y * 0.5f - overlay.ActiveTheme.AlertProjection.EdgeMarginPx;
                float topAlertDxVp = (maxX - 99f) / alertMaxY * (0.6f * canvasSize.y / canvasSize.x);
                Vector3 rightLower2 = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + low2DyVp, zDist));
                Vector3 topAlertWorld = testCamera.ViewportToWorldPoint(new Vector3(0.5f + topAlertDxVp, 0.5f + 0.6f, zDist));

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(7601, rightHigh, OffscreenMarkerKind.Guidance, 100, icon: sprite, scaleMultiplier: 1.5f));
                overlay.EndFrameAndRender(testCamera);

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(7601, rightLower2, OffscreenMarkerKind.Guidance, 100, icon: sprite, scaleMultiplier: 1.5f));
                overlay.Submit(new OffscreenMarkerRequest(7602, topAlertWorld, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 0.6f));
                overlay.Submit(new OffscreenMarkerRequest(7603, topCorner, OffscreenMarkerKind.Guidance, 100, icon: sprite));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7602, out Vector2 topA, out _));
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7603, out Vector2 topG, out _));
                float topPairDist = Vector2.Distance(topA, topG);
                Assert.GreaterOrEqual(topPairDist, 88.5f,
                    $"C2 Counterexample 2 collapsed Top Alert/Guidance pair spacing to {topPairDist:F2}px (A={topA}, G={topG}).");
            }
            finally
            {
                Object.Destroy(sprite);
                Object.Destroy(tex);
            }
        }

        [UnityTest]
        public IEnumerator ShowIconFrame_OversizedIconAnd2xAlertPop_NeverPenetrateHudOrCorner()
        {
            yield return null;

            // Regression I1: ShowIconFrame=true with IconSizePx=92 > IconFrameSizePx=54 must use max(54,92)=92 for HUD clearance,
            // and 2x peak-urgency Alert pop must account for 1.26x pop scale.
            var tex = new Texture2D(8, 8);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            try
            {
                var customTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
                customTheme.ShowIconFrame = true;
                customTheme.IconFrameSizePx = 54f;
                customTheme.IconSizePx = 92f;
                overlay.ApplyTheme(customTheme);

                var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
                if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
                // Inner HUD starting at X=123px from left bezel.
                overlay.SetReservedViewportRects(new Rect(123f / canvasSize.x, 0.40f, 200f / canvasSize.x, 0.20f));
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(7701, new Vector3(-24f, 0f, 0f), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7701, out Vector2 pos, out OffscreenEdge edge));
                Assert.AreEqual(OffscreenEdge.Left, edge);
                float hudTopY = (0.60f - 0.5f) * canvasSize.y + 46f;
                float hudBotY = (0.40f - 0.5f) * canvasSize.y - 46f;
                Assert.IsTrue(pos.y >= hudTopY - 0.5f || pos.y <= hudBotY + 0.5f,
                    $"Oversized 92px icon inside 54px frame penetrated inner HUD at X=123px (Y={pos.y:F2}).");

                // Part 2: 2x peak-urgency Alert initial pop (1.26x * 1.12x * 2x) must neither overlap a corner Icon
                // nor penetrate a nearby HUD rect on frame 0.
                overlay.ApplyTheme(OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical));
                overlay.SetReservedViewportRects(System.Array.Empty<Rect>());
                overlay.ResetSmoothing();
                float zDist = Mathf.Abs(testCamera.transform.position.z);
                float maxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
                float maxY = canvasSize.y * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
                float alertMaxX = canvasSize.x * 0.5f - overlay.ActiveTheme.AlertProjection.EdgeMarginPx;
                float alertMaxY = canvasSize.y * 0.5f - overlay.ActiveTheme.AlertProjection.EdgeMarginPx;
                float rightTopDyVp = (alertMaxY - 1f) / alertMaxX * (0.6f * canvasSize.x / canvasSize.y);
                float topRightDxVp = (maxX - 1f) / maxY * (0.6f * canvasSize.y / canvasSize.x);
                Vector3 rightCornerAlert = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + rightTopDyVp, zDist));
                Vector3 topCornerIcon = testCamera.ViewportToWorldPoint(new Vector3(0.5f + topRightDxVp, 0.5f + 0.6f, zDist));

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(7702, rightCornerAlert, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 1f, scaleMultiplier: 2f));
                overlay.Submit(new OffscreenMarkerRequest(7703, topCornerIcon, OffscreenMarkerKind.Guidance, 120, icon: sprite, scaleMultiplier: 1f));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7702, out Vector2 alertPos, out OffscreenEdge alertEdge));
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(7703, out Vector2 guidePos, out OffscreenEdge guideEdge));
                Assert.AreEqual(OffscreenEdge.Right, alertEdge);
                Assert.AreEqual(OffscreenEdge.Top, guideEdge);

                float renderedAlertHalf = overlay.ActiveTheme.ResolveArrowSize(OffscreenMarkerKind.AlertUnparryable) * 0.5f * 2f * 1.12f * 1.26f;
                float guideIconHalf = overlay.ActiveTheme.IconSizePx * 0.5f;
                Vector2 guideIconCenter = guidePos + Vector2.down * overlay.ActiveTheme.ResolveIconInwardOffsetPx(OffscreenMarkerKind.Guidance);
                bool aabbSeparated = Mathf.Abs(alertPos.x - guideIconCenter.x) >= renderedAlertHalf + guideIconHalf - 0.1f
                    || Mathf.Abs(alertPos.y - guideIconCenter.y) >= renderedAlertHalf + guideIconHalf - 0.1f;
                Assert.IsTrue(aabbSeparated,
                    $"2x peak-pop Alert ({alertPos}, half={renderedAlertHalf:F2}) overlapped Top corner icon ({guideIconCenter}, half={guideIconHalf:F2}).");
            }
            finally
            {
                Object.Destroy(sprite);
                Object.Destroy(tex);
            }
        }

        [UnityTest]
        public IEnumerator RealOverlay_MultiAnonymousSlitAndSixMarkerAlerts_ZeroOscillationAndZeroAlertCollapse()
        {
            yield return null;

            overlay.DeltaTimeProvider = () => 1f / 60f;
            var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
            float zDist = Mathf.Abs(testCamera.transform.position.z);
            float alertMaxX = canvasSize.x * 0.5f - overlay.ActiveTheme.AlertProjection.EdgeMarginPx;
            float guideMaxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;

            Vector3 LeftWorldForY(float targetY, float maxX)
            {
                float dyVp = targetY / maxX * (0.6f * canvasSize.x / canvasSize.y);
                return testCamera.ViewportToWorldPoint(new Vector3(0.5f - 0.6f, 0.5f + dyVp, zDist));
            }

            // Part 1 (R3-C1): 3-marker, 2-HUD live Overlay repro (2 anonymous TargetId==0 + 1 persistent TargetId==3).
            overlay.SetReservedViewportRects(
                new Rect(0f, (45f + canvasSize.y * 0.5f) / canvasSize.y, 160f / canvasSize.x, 80f / canvasSize.y),
                new Rect(0f, (170f + canvasSize.y * 0.5f) / canvasSize.y, 160f / canvasSize.x, 40f / canvasSize.y));

            Vector3 wAnonIdle = LeftWorldForY(90f, guideMaxX);
            Vector3 wAnonAlert = LeftWorldForY(117f, alertMaxX);
            Vector3 wPersistent = LeftWorldForY(149f, guideMaxX);

            float settledId3Y = 0f;
            for (int f = 0; f < 60; f++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(0, wAnonIdle, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(0, wAnonAlert, OffscreenMarkerKind.AlertUnparryable, 320));
                overlay.Submit(new OffscreenMarkerRequest(8103, wPersistent, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(8103, out Vector2 p3, out OffscreenEdge e3));
                Assert.AreEqual(OffscreenEdge.Left, e3);
                if (f == 2) settledId3Y = p3.y;
                else if (f > 2)
                {
                    Assert.AreEqual(settledId3Y, p3.y, 0.05f,
                        $"Live Overlay R3-C1 oscillated on frame {f}: ID 8103 Y={p3.y:F2} vs {settledId3Y:F2}.");
                }
            }

            // Part 2 (R3-C2): 6-marker live Overlay with HUD #3 at 27px inward of Alert center (61px from left edge)
            // must NOT collapse the 4 Alerts onto a single Y coordinate.
            overlay.ResetSmoothing();
            overlay.SetReservedViewportRects(
                new Rect(0f, 0f, 160f / canvasSize.x, (canvasSize.y * 0.5f - 220f) / canvasSize.y),
                new Rect(0f, (canvasSize.y * 0.5f + 220f) / canvasSize.y, 160f / canvasSize.x, (canvasSize.y * 0.5f - 220f) / canvasSize.y),
                new Rect(61f / canvasSize.x, 0f, 200f / canvasSize.x, 1f));

            Vector3 wA1 = LeftWorldForY(-170f, alertMaxX);
            Vector3 wA2 = LeftWorldForY(-50f, alertMaxX);
            Vector3 wA3 = LeftWorldForY(60f, alertMaxX);
            Vector3 wA4 = LeftWorldForY(170f, alertMaxX);
            Vector3 wI1 = LeftWorldForY(-250f, guideMaxX);
            Vector3 wI2 = LeftWorldForY(250f, guideMaxX);

            for (int f = 0; f < 10; f++)
            {
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8201, wA1, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 1f));
                overlay.Submit(new OffscreenMarkerRequest(8202, wA2, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 1f));
                overlay.Submit(new OffscreenMarkerRequest(8203, wA3, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 1f));
                overlay.Submit(new OffscreenMarkerRequest(8204, wA4, OffscreenMarkerKind.AlertUnparryable, 320, urgency: 1f));
                overlay.Submit(new OffscreenMarkerRequest(8205, wI1, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8206, wI2, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                var alertPositions = CapturePositionsByTargetId(new[] { 8201, 8202, 8203, 8204 });
                AssertMinimumPairwiseSpacing(alertPositions, 109.5f, f, -1f);
            }
        }

        [UnityTest]
        public IEnumerator Stage3b_RightTopConflict_DoesNotTeleportUnrelatedLeftMarker()
        {
            yield return null;

            // Regression R3-I2: a Right-Top corner damping conflict must only accelerate the conflicting Right marker,
            // leaving an unrelated Left marker smoothly damping along its own edge.
            overlay.DeltaTimeProvider = () => 1f / 60f;
            var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
            float maxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float maxY = canvasSize.y * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float zDist = Mathf.Abs(testCamera.transform.position.z);

            float hudMinX = (maxX - 220f) / canvasSize.x + 0.5f;
            float hudMaxX = (maxX - 30f) / canvasSize.x + 0.5f;
            float hudMinY = (maxY + 14f) / canvasSize.y + 0.5f;
            overlay.SetReservedViewportRects(new Rect(hudMinX, hudMinY, hudMaxX - hudMinX, 21f / canvasSize.y));

            float highDyVp = (maxY - 1f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float lowDyVp = (maxY - 70f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float topDxVp = (maxX - 1f) / maxY * (0.6f * canvasSize.y / canvasSize.x);
            float leftLowDyVp = -200f / maxX * (0.6f * canvasSize.x / canvasSize.y);
            float leftHighDyVp = 200f / maxX * (0.6f * canvasSize.x / canvasSize.y);

            Vector3 rightHigh = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + highDyVp, zDist));
            Vector3 rightLower = testCamera.ViewportToWorldPoint(new Vector3(0.5f + 0.6f, 0.5f + lowDyVp, zDist));
            Vector3 topCorner = testCamera.ViewportToWorldPoint(new Vector3(0.5f + topDxVp, 0.5f + 0.6f, zDist));
            Vector3 leftStart = testCamera.ViewportToWorldPoint(new Vector3(0.5f - 0.6f, 0.5f + leftLowDyVp, zDist));
            Vector3 leftTarget = testCamera.ViewportToWorldPoint(new Vector3(0.5f - 0.6f, 0.5f + leftHighDyVp, zDist));

            // Baseline: Left marker moving -200 -> 200 without Right-Top conflict.
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(8300, leftStart, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(8300, leftTarget, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);
            Assert.IsTrue(overlay.TryGetVisibleMarkerState(8300, out Vector2 baselineLeftPos, out _));
            Assert.Less(baselineLeftPos.y, 100f, "Expected smooth damping on baseline Left marker.");

            // With simultaneous Right-Top corner conflict: Left must damp identically and NOT teleport to Y=200.
            overlay.ResetSmoothing();
            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(8301, rightHigh, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.Submit(new OffscreenMarkerRequest(8300, leftStart, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);

            overlay.BeginFrame();
            overlay.Submit(new OffscreenMarkerRequest(8301, rightLower, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.Submit(new OffscreenMarkerRequest(8302, topCorner, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.Submit(new OffscreenMarkerRequest(8300, leftTarget, OffscreenMarkerKind.EnemyIdle, 100));
            overlay.EndFrameAndRender(testCamera);

            Assert.IsTrue(overlay.TryGetVisibleMarkerState(8300, out Vector2 conflictLeftPos, out _));
            Assert.IsTrue(overlay.TryGetVisibleMarkerState(8301, out Vector2 posR, out _));
            Assert.IsTrue(overlay.TryGetVisibleMarkerState(8302, out Vector2 posT, out _));
            Assert.AreEqual(baselineLeftPos.y, conflictLeftPos.y, 0.1f,
                $"Right-Top Stage 3b conflict teleported unrelated Left marker (got Y={conflictLeftPos.y:F2} vs baseline {baselineLeftPos.y:F2}).");
            Assert.GreaterOrEqual(Vector2.Distance(posR, posT), 67.5f,
                "Right-Top corner spacing must still hold when Left is preserved.");

            // Part 2 (R4-I2): 4-corner mirrored multi-segment horizontal edge (Right+Left both near corner,
            // plus a Center horizontal marker in a separate HUD segment whose far bound is touched by the opposite vertical edge).
            // The unrelated opposite vertical marker must keep smooth damping and never teleport.
            for (int corner = 0; corner < 4; corner++)
            {
                float sx = (corner == 0 || corner == 2) ? 1f : -1f;   // conflict vertical side (+1=Right, -1=Left)
                float sy = (corner == 0 || corner == 1) ? 1f : -1f;   // horizontal edge (+1=Top, -1=Bottom)

                float cHudMinX = sx > 0f ? (maxX - 220f) : -(maxX - 30f);
                float cHudMaxX = sx > 0f ? (maxX - 30f) : -(maxX - 220f);
                float cHudMinY = sy > 0f ? (maxY + 14f) : -(maxY + 35f);
                float cHudMaxY = sy > 0f ? (maxY + 35f) : -(maxY + 14f);
                overlay.SetReservedViewportRects(new Rect(
                    cHudMinX / canvasSize.x + 0.5f,
                    cHudMinY / canvasSize.y + 0.5f,
                    (cHudMaxX - cHudMinX) / canvasSize.x,
                    (cHudMaxY - cHudMinY) / canvasSize.y));

                float oppStartDy = (sy * (maxY - 1f)) / maxX * (0.6f * canvasSize.x / canvasSize.y);
                float oppEndDy = (sy * 250f) / maxX * (0.6f * canvasSize.x / canvasSize.y);
                float confStartDy = (sy * (maxY - 1f)) / maxX * (0.6f * canvasSize.x / canvasSize.y);
                float confEndDy = (sy * (maxY - 70f)) / maxX * (0.6f * canvasSize.x / canvasSize.y);
                float hCornerDx = (sx * (maxX - 1f)) / maxY * (0.6f * canvasSize.y / canvasSize.x);

                Vector3 oppStart = testCamera.ViewportToWorldPoint(new Vector3(0.5f - sx * 0.6f, 0.5f + oppStartDy, zDist));
                Vector3 oppEnd = testCamera.ViewportToWorldPoint(new Vector3(0.5f - sx * 0.6f, 0.5f + oppEndDy, zDist));
                Vector3 confStart = testCamera.ViewportToWorldPoint(new Vector3(0.5f + sx * 0.6f, 0.5f + confStartDy, zDist));
                Vector3 confEnd = testCamera.ViewportToWorldPoint(new Vector3(0.5f + sx * 0.6f, 0.5f + confEndDy, zDist));
                Vector3 hCorner = testCamera.ViewportToWorldPoint(new Vector3(0.5f + hCornerDx, 0.5f + sy * 0.6f, zDist));
                Vector3 hCenter = testCamera.ViewportToWorldPoint(new Vector3(0.5f, 0.5f + sy * 0.6f, zDist));

                // Baseline for opposite vertical marker alone.
                overlay.ResetSmoothing();
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8350 + corner, oppStart, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8350 + corner, oppEnd, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(8350 + corner, out Vector2 oppBase, out _));

                // Simultaneous conflict corner + center marker on same horizontal edge.
                overlay.ResetSmoothing();
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8360 + corner, confStart, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8350 + corner, oppStart, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8360 + corner, confEnd, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8350 + corner, oppEnd, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8370 + corner, hCorner, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8380 + corner, hCenter, OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                Assert.IsTrue(overlay.TryGetVisibleMarkerState(8350 + corner, out Vector2 oppActual, out _));
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(8360 + corner, out Vector2 confActual, out _));
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(8370 + corner, out Vector2 hCornerActual, out _));
                Assert.AreEqual(oppBase.y, oppActual.y, 0.1f,
                    $"R4-I2 corner {corner}: multi-segment horizontal conflict teleported unrelated opposite vertical marker (Y={oppActual.y:F2} vs baseline {oppBase.y:F2}).");
                Assert.GreaterOrEqual(Vector2.Distance(confActual, hCornerActual), 67.5f,
                    $"R4-I2 corner {corner}: conflicting corner spacing collapsed.");
            }
        }

        [UnityTest]
        public IEnumerator Stage3b_DualCornerCoupledConflictAndOrderIndependentSameEdgeMask_PreserveSpacingAndDamping()
        {
            yield return null;

            overlay.DeltaTimeProvider = () => 1f / 60f;
            var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);
            float maxX = canvasSize.x * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float maxY = canvasSize.y * 0.5f - overlay.ActiveTheme.GuidanceProjection.EdgeMarginPx;
            float zDist = Mathf.Abs(testCamera.transform.position.z);

            Vector3 WorldOnVert(float sideSign, float targetY)
            {
                float dyVp = targetY / maxX * (0.6f * canvasSize.x / canvasSize.y);
                return testCamera.ViewportToWorldPoint(new Vector3(0.5f + sideSign * 0.6f, 0.5f + dyVp, zDist));
            }

            Vector3 WorldOnHoriz(float vertSign, float targetX)
            {
                float dxVp = targetX / maxY * (0.6f * canvasSize.y / canvasSize.x);
                return testCamera.ViewportToWorldPoint(new Vector3(0.5f + dxVp, 0.5f + vertSign * 0.6f, zDist));
            }

            // Part 1 (R5-Critical): Dual-corner simultaneous conflict across all 4 mirrored orientations where
            // 2 coupled vertical markers on one side require edge-level snap before the opposite corner's
            // compression conflict is exposed. Final spacing on BOTH corners must stay >= 67.5px.
            for (int mirror = 0; mirror < 4; mirror++)
            {
                float sx = (mirror == 0 || mirror == 2) ? 1f : -1f; // coupled 2-marker vertical side
                float sy = (mirror == 0 || mirror == 1) ? 1f : -1f; // horizontal edge (+1=Top, -1=Bottom)

                float hudAMinX = sx > 0f ? (maxX - 220f) : -(maxX - 30f);
                float hudAMaxX = sx > 0f ? (maxX - 30f) : -(maxX - 220f);
                float hudBMinX = sx > 0f ? -(maxX - 90f) : (maxX - 220f);
                float hudBMaxX = sx > 0f ? -(maxX - 220f) : (maxX - 90f);
                float hudMinY = sy > 0f ? (maxY + 14f) : -(maxY + 35f);
                float hudMaxY = sy > 0f ? (maxY + 35f) : -(maxY + 14f);

                overlay.ResetSmoothing();
                overlay.SetReservedViewportRects(
                    new Rect(hudAMinX / canvasSize.x + 0.5f, hudMinY / canvasSize.y + 0.5f, (hudAMaxX - hudAMinX) / canvasSize.x, (hudMaxY - hudMinY) / canvasSize.y),
                    new Rect(hudBMinX / canvasSize.x + 0.5f, hudMinY / canvasSize.y + 0.5f, (hudBMaxX - hudBMinX) / canvasSize.x, (hudMaxY - hudMinY) / canvasSize.y));

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8501, WorldOnVert(sx, sy * (maxY - 1f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8502, WorldOnVert(sx, sy * (maxY - 69f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8503, WorldOnVert(-sx, sy * (maxY - 1f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8501, WorldOnVert(sx, sy * (maxY - 70f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8502, WorldOnVert(sx, sy * (maxY - 138f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8503, WorldOnVert(-sx, sy * (maxY - 70f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8504, WorldOnHoriz(sy, sx * (maxX - 1f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8505, WorldOnHoriz(sy, -sx * (maxX - 1f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.Submit(new OffscreenMarkerRequest(8506, WorldOnHoriz(sy, -sx * (maxX - 69f)), OffscreenMarkerKind.EnemyIdle, 100));
                overlay.EndFrameAndRender(testCamera);

                var pts = CapturePositionsByTargetId(new[] { 8501, 8502, 8503, 8504, 8505, 8506 });
                for (int i = 0; i < pts.Length; i++)
                {
                    for (int j = i + 1; j < pts.Length; j++)
                    {
                        float d = Vector2.Distance(pts[i], pts[j]);
                        Assert.GreaterOrEqual(d, 67.5f,
                            $"R5-Critical mirror {mirror}: pair ({i},{j}) collapsed to {d:F2}px ({pts[i]} vs {pts[j]}).");
                    }
                }
            }

            // Part 2 (R5-Important): Same vertical edge with a weaker non-blocking obstacle (maxY-91 -> maxY-260) and a
            // tighter blocking obstacle (maxY-20 -> maxY-1) vs Top/Bottom 2x icon must ONLY snap the tighter blocker,
            // keeping the weaker vertical marker smoothly damped in both Top and Bottom mirrored orientations.
            var tex = new Texture2D(8, 8);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            try
            {
                for (int signIdx = 0; signIdx < 2; signIdx++)
                {
                    float sy = signIdx == 0 ? 1f : -1f;
                    float hudMinY = sy > 0f ? (maxY + 14f) : -(maxY + 35f);
                    float hudMaxY = sy > 0f ? (maxY + 35f) : -(maxY + 14f);
                    overlay.SetReservedViewportRects(new Rect(
                        (maxX - 220f) / canvasSize.x + 0.5f,
                        hudMinY / canvasSize.y + 0.5f,
                        75.5f / canvasSize.x,
                        (hudMaxY - hudMinY) / canvasSize.y));

                    // Baseline: weaker marker alone moving maxY-91 -> maxY-260.
                    overlay.ResetSmoothing();
                    overlay.BeginFrame();
                    overlay.Submit(new OffscreenMarkerRequest(8601, WorldOnVert(1f, sy * (maxY - 91f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite));
                    overlay.EndFrameAndRender(testCamera);
                    overlay.BeginFrame();
                    overlay.Submit(new OffscreenMarkerRequest(8601, WorldOnVert(1f, sy * (maxY - 260f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite));
                    overlay.EndFrameAndRender(testCamera);
                    Assert.IsTrue(overlay.TryGetVisibleMarkerState(8601, out Vector2 baseWeak, out _));

                    // With tighter blocker (maxY-20 -> maxY-1) + Top/Bottom 2x icon at maxX-102.
                    overlay.ResetSmoothing();
                    overlay.BeginFrame();
                    overlay.Submit(new OffscreenMarkerRequest(8601, WorldOnVert(1f, sy * (maxY - 91f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite));
                    overlay.Submit(new OffscreenMarkerRequest(8602, WorldOnVert(1f, sy * (maxY - 20f)), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                    overlay.EndFrameAndRender(testCamera);

                    overlay.BeginFrame();
                    overlay.Submit(new OffscreenMarkerRequest(8601, WorldOnVert(1f, sy * (maxY - 260f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite));
                    overlay.Submit(new OffscreenMarkerRequest(8602, WorldOnVert(1f, sy * (maxY - 1f)), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                    overlay.Submit(new OffscreenMarkerRequest(8603, WorldOnHoriz(sy, maxX - 102f), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite, scaleMultiplier: 2f));
                    overlay.EndFrameAndRender(testCamera);

                    Assert.IsTrue(overlay.TryGetVisibleMarkerState(8601, out Vector2 actualWeak, out _));
                    Assert.IsTrue(overlay.TryGetVisibleMarkerState(8603, out _, out OffscreenEdge hEdge2));
                    Assert.AreEqual(sy > 0f ? OffscreenEdge.Top : OffscreenEdge.Bottom, hEdge2);
                    Assert.AreEqual(baseWeak.y, actualWeak.y, 0.1f,
                        $"R5-Important (sy={sy}): weaker same-edge marker was over-snapped (Y={actualWeak.y:F2} vs baseline {baseWeak.y:F2}).");
                }

                // Part 3 (R6-Critical): Sub-pixel (< 0.05px) AABB boundary straddling obstacle (maxY-5.43 -> maxY-5.39) must
                // snap exactly so it never masks a secondary same-edge obstacle causing square icon AABB overlap.
                var customTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
                customTheme.IconSizePx = 54f;
                overlay.ApplyTheme(customTheme);
                float[] testFps = { 30f, 60f, 90f, 120f, 144f };
                float iconOffset = customTheme.ResolveIconInwardOffsetPx(OffscreenMarkerKind.EnemyIdle);
                float iconHalf = customTheme.IconSizePx * 0.5f;
                float guideOffset = customTheme.ResolveIconInwardOffsetPx(OffscreenMarkerKind.Guidance);

                foreach (float fps in testFps)
                {
                    overlay.DeltaTimeProvider = () => 1f / fps;
                    for (int mirror = 0; mirror < 4; mirror++)
                    {
                        float sx = (mirror == 0 || mirror == 2) ? 1f : -1f;
                        float sy = (mirror == 0 || mirror == 1) ? 1f : -1f;
                        float hMinX = sx > 0f ? (maxX - 220f) : -(maxX - 187.5f);
                        float hMaxX = sx > 0f ? (maxX - 187.5f) : -(maxX - 220f);
                        float hMinY = sy > 0f ? (maxY + 14f) : -(maxY + 35f);
                        float hMaxY = sy > 0f ? (maxY + 35f) : -(maxY + 14f);

                        overlay.ResetSmoothing();
                        overlay.SetReservedViewportRects(new Rect(
                            hMinX / canvasSize.x + 0.5f,
                            hMinY / canvasSize.y + 0.5f,
                            (hMaxX - hMinX) / canvasSize.x,
                            (hMaxY - hMinY) / canvasSize.y));

                        overlay.BeginFrame();
                        overlay.Submit(new OffscreenMarkerRequest(8701, WorldOnVert(sx, sy * (maxY - 91f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite));
                        overlay.Submit(new OffscreenMarkerRequest(8702, WorldOnVert(sx, sy * (maxY - 5.43f)), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                        overlay.EndFrameAndRender(testCamera);

                        overlay.BeginFrame();
                        overlay.Submit(new OffscreenMarkerRequest(8701, WorldOnVert(sx, sy * (maxY - 260f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite));
                        overlay.Submit(new OffscreenMarkerRequest(8702, WorldOnVert(sx, sy * (maxY - 5.39f)), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                        overlay.Submit(new OffscreenMarkerRequest(8703, WorldOnHoriz(sy, sx * (maxX - 115f)), OffscreenMarkerKind.EnemyIdle, 100, icon: sprite, scaleMultiplier: 2f));
                        overlay.EndFrameAndRender(testCamera);

                        Assert.IsTrue(overlay.TryGetVisibleMarkerState(8701, out Vector2 v1Pos, out OffscreenEdge v1Edge));
                        Assert.IsTrue(overlay.TryGetVisibleMarkerState(8702, out Vector2 v2Pos, out OffscreenEdge v2Edge));
                        Assert.IsTrue(overlay.TryGetVisibleMarkerState(8703, out Vector2 hPos, out OffscreenEdge hEdge));
                        Assert.AreEqual(sx > 0f ? OffscreenEdge.Right : OffscreenEdge.Left, v1Edge);
                        Assert.AreEqual(sx > 0f ? OffscreenEdge.Right : OffscreenEdge.Left, v2Edge);
                        Assert.AreEqual(sy > 0f ? OffscreenEdge.Top : OffscreenEdge.Bottom, hEdge);

                        Vector2 hIcon = hPos + new Vector2(0f, -sy * iconOffset * 2f);
                        float hHalf = iconHalf * 2f;
                        Vector2 v1Icon = v1Pos + new Vector2(-sx * iconOffset, 0f);
                        Vector2 v2Icon = v2Pos + new Vector2(-sx * guideOffset, 0f);

                        float ov1X = (hHalf + iconHalf) - Mathf.Abs(hIcon.x - v1Icon.x);
                        float ov1Y = (hHalf + iconHalf) - Mathf.Abs(hIcon.y - v1Icon.y);
                        Assert.IsFalse(ov1X > 0.05f && ov1Y > 0.05f,
                            $"R6-Critical ({fps}fps mirror {mirror}): sub-pixel blocker masked v1 icon overlap {ov1X:F2}x{ov1Y:F2}px " +
                            $"(canvas={canvasSize}, v1={v1Pos}, v2={v2Pos}, h={hPos}, v1Icon={v1Icon}, hIcon={hIcon}).");

                        float ov2X = (hHalf + iconHalf) - Mathf.Abs(hIcon.x - v2Icon.x);
                        float ov2Y = (hHalf + iconHalf) - Mathf.Abs(hIcon.y - v2Icon.y);
                        Assert.IsFalse(ov2X > 0.05f && ov2Y > 0.05f,
                            $"R6-Critical ({fps}fps mirror {mirror}): v2 icon overlapped hIcon {ov2X:F2}x{ov2Y:F2}px.");
                    }
                }
            }
            finally
            {
                Object.Destroy(sprite);
                Object.Destroy(tex);
            }
        }

        [UnityTest]
        public IEnumerator DynamicSafeViewportInsetShrink_ZeroHudPenetrationOnFrameOne()
        {
            yield return null;

            // Regression R3-I3: shrinking Left safe-area inset from 10px to 0px beside an inner HUD at X=105px
            // must lock the perpendicular edge rail immediately so the Guidance icon never penetrates the HUD.
            var tex = new Texture2D(8, 8);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            try
            {
                overlay.DeltaTimeProvider = () => 1f / 60f;
                var canvasSize = overlay.GetComponent<RectTransform>().rect.size;
                if (canvasSize.x < 64f || canvasSize.y < 64f) canvasSize = new Vector2(1920f, 1080f);

                float hudLeftX = -canvasSize.x * 0.5f + 105f;
                float hudMinY = -100f;
                float hudMaxY = 100f;
                overlay.SetReservedViewportRects(new Rect(
                    105f / canvasSize.x,
                    (hudMinY + canvasSize.y * 0.5f) / canvasSize.y,
                    200f / canvasSize.x,
                    (hudMaxY - hudMinY) / canvasSize.y));

                // Frame 0: 10px left safe inset pushes icon right edge into HUD X band, so marker avoids HUD along Y.
                overlay.SetSafeViewportRect(new Rect(10f / canvasSize.x, 0f, 1f - 10f / canvasSize.x, 1f));
                overlay.BeginFrame();
                overlay.Submit(new OffscreenMarkerRequest(8401, new Vector3(-24f, 0f, 0f), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                overlay.EndFrameAndRender(testCamera);

                // Frames 1..3: shrink left safe inset to 0px -> icon must immediately sit at X=0 inset rail with 0 HUD overlap.
                overlay.SetSafeViewportRect(new Rect(0f, 0f, 1f, 1f));
                float iconOffset = overlay.ActiveTheme.ResolveIconInwardOffsetPx(OffscreenMarkerKind.Guidance);
                float iconHalf = overlay.ActiveTheme.IconSizePx * 0.5f;

                for (int f = 1; f <= 3; f++)
                {
                    overlay.BeginFrame();
                    overlay.Submit(new OffscreenMarkerRequest(8401, new Vector3(-24f, 0f, 0f), OffscreenMarkerKind.Guidance, 120, icon: sprite));
                    overlay.EndFrameAndRender(testCamera);

                    Assert.IsTrue(overlay.TryGetVisibleMarkerState(8401, out Vector2 pos, out OffscreenEdge edge));
                    Assert.AreEqual(OffscreenEdge.Left, edge);
                    float iconRightEdge = pos.x + iconOffset + iconHalf;
                    bool overlapsY = pos.y + iconHalf > hudMinY + 0.05f && pos.y - iconHalf < hudMaxY - 0.05f;
                    Assert.IsFalse(overlapsY && iconRightEdge > hudLeftX + 0.05f,
                        $"Dynamic safe-area shrink penetrated HUD on frame {f}: pos={pos}, iconRight={iconRightEdge:F2} > hudLeft={hudLeftX:F2}.");
                }
            }
            finally
            {
                Object.Destroy(sprite);
                Object.Destroy(tex);
            }
        }

        private float GetCanvasHeight()
        {
            Vector2 rectSize = overlay.GetComponent<RectTransform>().rect.size;
            return rectSize.y >= 64f ? rectSize.y : 1080f;
        }

        private Vector2[] CapturePositionsByTargetId(int[] targetIds)
        {
            var positions = new Vector2[targetIds.Length];
            for (int i = 0; i < targetIds.Length; i++)
            {
                Assert.IsTrue(overlay.TryGetVisibleMarkerState(targetIds[i], out positions[i], out _),
                    $"Expected visible marker for TargetId {targetIds[i]}.");
            }
            return positions;
        }

        private static void AssertMinimumPairwiseSpacing(Vector2[] positions, float minSpacing, int frame, float sideSign)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                for (int j = i + 1; j < positions.Length; j++)
                {
                    float dist = Vector2.Distance(positions[i], positions[j]);
                    Assert.GreaterOrEqual(dist, minSpacing,
                        $"Markers {i} and {j} overlapped ({dist:F2}px < {minSpacing:F2}px) on frame {frame} (sideSign={sideSign}).");
                }
            }
        }

        private static int[] ComputeVerticalOrderByTargetId(int[] targetIds, Vector2[] positions)
        {
            int[] indices = new int[targetIds.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            System.Array.Sort(indices, (a, b) => positions[a].y.CompareTo(positions[b].y));
            int[] orderedIds = new int[targetIds.Length];
            for (int i = 0; i < indices.Length; i++) orderedIds[i] = targetIds[indices[i]];
            return orderedIds;
        }
    }
}
