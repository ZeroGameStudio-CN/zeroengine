using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.UI.Offscreen;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.UI.Tests.Editor.Offscreen
{
    public sealed class OffscreenMarkerProjectorTests
    {
        private static readonly Vector2 Canvas16x9 = new(1920f, 1080f);
        private static readonly Vector2 Canvas21x9 = new(2560f, 1080f);

        [Test]
        public void TryProject_OnScreenTarget_ReturnsFalseUnlessIgnored()
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            bool projected = OffscreenMarkerProjector.TryProject(
                new Vector2(0.5f, 0.5f),
                isBehindCamera: false,
                Canvas16x9,
                in settings,
                out _);
            Assert.IsFalse(projected);

            bool forced = OffscreenMarkerProjector.TryProject(
                new Vector2(0.75f, 0.5f),
                isBehindCamera: false,
                Canvas16x9,
                in settings,
                out var result,
                ignoreOnScreenCheck: true);
            Assert.IsTrue(forced);
            Assert.AreEqual(OffscreenEdge.Right, result.Edge);
            Assert.AreEqual(1f, result.EdgeFade, 0.001f);
        }

        [TestCase(1.35f, 0.5f, OffscreenEdge.Right, 0f, -1f, 0f)]
        [TestCase(-0.35f, 0.5f, OffscreenEdge.Left, 180f, 1f, 0f)]
        [TestCase(0.5f, 1.35f, OffscreenEdge.Top, 90f, 0f, -1f)]
        [TestCase(0.5f, -0.35f, OffscreenEdge.Bottom, -90f, 0f, 1f)]
        public void TryProject_AllFourEdges_ClassifyEdgeAngleAndInwardNormal(
            float vpX,
            float vpY,
            OffscreenEdge expectedEdge,
            float expectedAngleDeg,
            float expectedNormalX,
            float expectedNormalY)
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            bool ok = OffscreenMarkerProjector.TryProject(
                new Vector2(vpX, vpY),
                isBehindCamera: false,
                Canvas16x9,
                in settings,
                out var result);

            Assert.IsTrue(ok);
            Assert.AreEqual(expectedEdge, result.Edge);
            Assert.AreEqual(expectedAngleDeg, result.PointerAngleDegrees, 0.5f);
            Assert.AreEqual(expectedNormalX, result.InwardNormal.x, 0.001f);
            Assert.AreEqual(expectedNormalY, result.InwardNormal.y, 0.001f);
            Assert.AreEqual(1f, result.EdgeFade, 0.001f);
        }

        [Test]
        public void TryProject_SideScrollerReferenceRay_SameFloorPointsDeadHorizontalNotDownward()
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            settings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
            settings.ReferenceViewportPoint = new Vector2(0.5f, 0.18f);
            settings.HorizontalSnapHalfHeight = 0.035f;

            // Exact same floor height off-screen right (previously landed on Bottom edge at -30.2 deg!).
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.05f, 0.18f), false, Canvas16x9, in settings, out var rightFloor));
            Assert.AreEqual(OffscreenEdge.Right, rightFloor.Edge);
            Assert.AreEqual(0f, rightFloor.PointerAngleDegrees, 0.05f);

            // Minor vertical jitter within snap band stays cleanly horizontal on Left edge.
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(-0.12f, 0.205f), false, Canvas16x9, in settings, out var leftFloor));
            Assert.AreEqual(OffscreenEdge.Left, leftFloor.Edge);
            Assert.AreEqual(180f, Mathf.Abs(leftFloor.PointerAngleDegrees), 0.05f);

            // Genuine elevated aerial threat tilts upward smoothly without clamping away vertical direction.
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.25f, 0.72f), false, Canvas16x9, in settings, out var aerial));
            Assert.AreEqual(OffscreenEdge.Right, aerial.Edge);
            Assert.Greater(aerial.PointerAngleDegrees, 15f);

            // Ultrawide 21:9 aspect correction keeps same-floor horizontal accuracy intact.
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.10f, 0.18f), false, Canvas21x9, in settings, out var ultraWide));
            Assert.AreEqual(OffscreenEdge.Right, ultraWide.Edge);
            Assert.AreEqual(0f, ultraWide.PointerAngleDegrees, 0.05f);
        }

        [Test]
        public void TryProject_AspectCorrection_DoesNotExaggerateVerticalAngleOnWidescreen()
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            // vp=(1.05, 0.18) from (0.5, 0.5) on 1920x1080:
            // D = (0.55*1920, -0.32*1080) = (1056, -345.6) => ~-18.12 deg on Right edge (not Bottom edge!).
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.05f, 0.18f), false, Canvas16x9, in settings, out var result));
            Assert.AreEqual(OffscreenEdge.Right, result.Edge);
            Assert.AreEqual(-18.12f, result.PointerAngleDegrees, 0.3f);
        }

        [Test]
        public void TryProject_BehindCamera_FlipsDirectionOntoOppositeEdge()
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            bool ok = OffscreenMarkerProjector.TryProject(
                new Vector2(0.8f, 0.5f),
                isBehindCamera: true,
                Canvas16x9,
                in settings,
                out var result);

            Assert.IsTrue(ok);
            Assert.AreEqual(OffscreenEdge.Left, result.Edge);
            Assert.Less(result.CanvasPosition.x, 0f);
            Assert.AreEqual(1f, result.EdgeFade, 0.001f);
        }

        [Test]
        public void TryProject_JustOutsideScreen_SmoothlyTapersEdgeFade()
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            settings.ViewportMargin = 0.02f;
            settings.ScreenEntryFadeMargin = 0.05f;

            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.005f, 0.5f), false, Canvas16x9, in settings, out var halfResult));
            Assert.Greater(halfResult.EdgeFade, 0.2f);
            Assert.Less(halfResult.EdgeFade, 0.8f);

            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.25f, 0.5f), false, Canvas16x9, in settings, out var farResult));
            Assert.AreEqual(1f, farResult.EdgeFade, 0.001f);
        }

        [Test]
        public void AvoidReservedViewportRects_PushesBottomLeftMarkerClearOfHudPortrait()
        {
            var reserved = new List<Rect> { new(0f, 0f, 0.28f, 0.19f) };
            // Position inside bottom-left HUD portrait zone on Left edge
            var insideHud = new Vector2(-922f, -440f);
            Vector2 cleared = OffscreenMarkerProjector.AvoidReservedViewportRects(
                insideHud,
                OffscreenEdge.Left,
                Canvas16x9,
                edgeMarginPx: 38f,
                clearancePx: 24f,
                reserved);

            float hudTopCanvasY = (0.19f - 0.5f) * 1080f + 24f;
            Assert.GreaterOrEqual(cleared.y, hudTopCanvasY - 0.5f);
            Assert.AreEqual(-922f, cleared.x, 0.01f);
        }

        [Test]
        public void SeparateAlongEdge_CoEdgeStacking_SeparatesSymmetricallyWithinBounds()
        {
            var existing = new List<Vector2> { new(920f, 0f) };
            Vector2 second = OffscreenMarkerProjector.SeparateAlongEdge(
                new Vector2(920f, 4f),
                OffscreenEdge.Right,
                Canvas16x9,
                edgeMarginPx: 38f,
                spacingPx: 64f,
                existing);

            Assert.AreEqual(920f, second.x, 0.001f);
            Assert.GreaterOrEqual(Mathf.Abs(second.y - 0f), 60f);

            existing.Add(second);
            Vector2 third = OffscreenMarkerProjector.SeparateAlongEdge(
                new Vector2(920f, 4f),
                OffscreenEdge.Right,
                Canvas16x9,
                edgeMarginPx: 38f,
                spacingPx: 64f,
                existing);
            Assert.GreaterOrEqual(Vector2.Distance(third, existing[0]), 60f);
            Assert.GreaterOrEqual(Vector2.Distance(third, existing[1]), 60f);
        }

        [Test]
        public void ComputeLocalOverlapAttenuation_OnlyAttenuatesNearbyOverlappingAlerts()
        {
            var distant = new List<(Vector2 pos, OffscreenEdge edge)>
            {
                (new Vector2(930f, -350f), OffscreenEdge.Right),
                (new Vector2(930f, 350f), OffscreenEdge.Right),
            };
            float distantAtten = OffscreenMarkerProjector.ComputeLocalOverlapAttenuation(
                distant[0].pos, OffscreenEdge.Right, 360f, distant);
            Assert.AreEqual(1f, distantAtten, 0.001f, "Distant alerts on the same edge should keep full brightness.");

            var clustered = new List<(Vector2 pos, OffscreenEdge edge)>
            {
                (new Vector2(930f, 0f), OffscreenEdge.Right),
                (new Vector2(930f, 45f), OffscreenEdge.Right),
                (new Vector2(930f, -45f), OffscreenEdge.Right),
            };
            float clusteredAtten = OffscreenMarkerProjector.ComputeLocalOverlapAttenuation(
                clustered[0].pos, OffscreenEdge.Right, 360f, clustered);
            Assert.Less(clusteredAtten, 0.85f);
            Assert.GreaterOrEqual(clusteredAtten, 0.42f);
        }

        [Test]
        public void ThemePresets_BothPresetsRespectHierarchyAndDistinctStyles()
        {
            var scifi = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
            var clean = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.CleanMinimal);

            // Enlarged confident 1080p proportions: frameless enlarged door icon + crisp arrows above idle enemies
            Assert.GreaterOrEqual(scifi.GuidanceArrowSizePx, 36f);
            Assert.Greater(scifi.AlertArrowSizePx, scifi.EnemyIdleArrowSizePx);
            Assert.AreEqual(OffscreenEdgeGlowStyle.SciFiScanline, scifi.EdgeGlowStyle);
            Assert.IsFalse(scifi.ShowIconFrame);
            Assert.GreaterOrEqual(scifi.IconSizePx, 36f);

            Assert.AreEqual(OffscreenEdgeGlowStyle.Smooth, clean.EdgeGlowStyle);
            Assert.IsFalse(clean.ShowIconFrame);
            Assert.GreaterOrEqual(clean.IconSizePx, 34f);
            Assert.GreaterOrEqual(clean.AlertArrowSizePx, 32f);

            // Default pop-out color discipline: passive indicators stay neutral monochrome, active alerts unify onto one alert red.
            Assert.Less(Mathf.Abs(scifi.EnemyIdleColor.r - scifi.EnemyIdleColor.b), 0.15f);
            Assert.AreEqual(scifi.AlertParryableColor, scifi.AlertUnparryableColor);
            Assert.AreEqual(scifi.AlertUnparryableColor, scifi.AlertRangedColor);
            Assert.Greater(scifi.AlertUnparryableColor.r - scifi.AlertUnparryableColor.g, 0.7f);

            // Projects can still inject arbitrary custom per-request colors when needed.
            var customGold = new Color(1f, 0.8f, 0.2f, 1f);
            Assert.AreEqual(customGold, scifi.ResolveColor(OffscreenMarkerKind.AlertParryable, customGold));
        }

        [Test]
        public void OffscreenMarkerSprites_GeneratesBothPresetsAndAllVariantsAndDisposesCleanly()
        {
            using var sprites = new OffscreenMarkerSprites();
            foreach (OffscreenMarkerPreset preset in Enum.GetValues(typeof(OffscreenMarkerPreset)))
            {
                sprites.PrewarmPreset(preset);
                foreach (OffscreenArrowVariant variant in Enum.GetValues(typeof(OffscreenArrowVariant)))
                {
                    Sprite sp = sprites.GetOrCreateArrow(preset, variant);
                    Assert.IsNotNull(sp, $"Missing arrow {preset}/{variant}");
                    Assert.AreEqual(FilterMode.Bilinear, sp.texture.filterMode);
                }

                Sprite frame = sprites.GetOrCreateIconFrame(preset);
                Assert.IsNotNull(frame, $"Missing icon frame for {preset}");
            }

            Assert.GreaterOrEqual(sprites.CachedAssetCount, 9);
            sprites.Dispose();
            Assert.Throws<ObjectDisposedException>(() => sprites.GetOrCreateSolidWhite());
        }

        [Test]
        public void EdgeGlowShader_IsLoadableAndHasNeutralWhiteTintDefault()
        {
            Shader shader = Resources.Load<Shader>(OffscreenMarkerOverlay.DefaultEdgeGlowShaderResourcePath)
                ?? Shader.Find(OffscreenMarkerOverlay.DefaultEdgeGlowShaderName);
            Assert.IsNotNull(shader, "ZeroEngine/UI/OffscreenEdgeGlow shader must be present in package Resources.");
            Assert.IsTrue(shader.isSupported);

            var mat = new Material(shader);
            try
            {
                // Critical regression guard: shader default _Color must be pure white so Image vertex color
                // produces true Amber-Gold instead of tinting Gold into Red-Orange.
                Color tint = mat.GetColor("_Color");
                Assert.AreEqual(1f, tint.r, 0.001f);
                Assert.AreEqual(1f, tint.g, 0.001f);
                Assert.AreEqual(1f, tint.b, 0.001f);
                Assert.AreEqual(1f, tint.a, 0.001f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void SeparateAlongEdge_ExactIntervalSolver_PreservesTightFitBetweenSpacedNeighbors()
        {
            const float spacing = 68f;
            var spacedNeighbors = new List<Vector2>
            {
                new(920f, 0f),
                new(920f, spacing * 2f),
            };

            Vector2 exactFit = OffscreenMarkerProjector.SeparateAlongEdge(
                new Vector2(920f, 0f),
                OffscreenEdge.Right,
                Canvas16x9,
                edgeMarginPx: 40f,
                spacingPx: spacing,
                spacedNeighbors);

            Assert.AreEqual(920f, exactFit.x, 0.001f);
            Assert.AreEqual(spacing, exactFit.y, 0.05f, "Exact 2*spacing gap between placed markers must be occupied cleanly.");

            var singleAnchor = new List<Vector2> { new(920f, -270f) };
            Vector2 nearTie = OffscreenMarkerProjector.SeparateAlongEdge(
                new Vector2(920f, -270.2f),
                OffscreenEdge.Right,
                Canvas16x9,
                edgeMarginPx: 40f,
                spacingPx: spacing,
                singleAnchor);

            Assert.AreEqual(-270f + spacing, nearTie.y, 0.05f, "Sub-pixel drift below anchor must stay on preferred +side via tie tolerance.");
        }

        [Test]
        public void SeparateAlongEdge_OverflowFallback_AvoidsReservedRectsAndRemainsFinite()
        {
            const float spacing = 68f;
            const float clearance = 22f;
            var reserved = new List<Rect>
            {
                new(0f, 0f, 0.30f, 0.19f),
                new(0f, 0.85f, 0.11f, 0.15f),
            };
            float bottomHudTopY = (0.19f - 0.5f) * Canvas16x9.y + clearance;
            float topHudBottomY = (0.85f - 0.5f) * Canvas16x9.y - clearance;

            var placed = new List<Vector2>();
            for (int i = 0; i < 16; i++)
            {
                Vector2 pos = OffscreenMarkerProjector.SeparateAlongEdge(
                    new Vector2(-920f, -200f),
                    OffscreenEdge.Left,
                    Canvas16x9,
                    edgeMarginPx: 40f,
                    spacingPx: spacing,
                    placed,
                    reserved,
                    clearance);

                Assert.IsFalse(float.IsNaN(pos.x) || float.IsNaN(pos.y));
                Assert.GreaterOrEqual(pos.y, bottomHudTopY - 0.05f, "Overflow fallback must stay clear of bottom-left HUD.");
                Assert.LessOrEqual(pos.y, topHudBottomY + 0.05f, "Overflow fallback must stay clear of top-left HUD.");
                placed.Add(pos);
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_SameSideGapOscillation_NeverSwapsOrJumps()
        {
            // Regression C1: three same-level off-screen Idle targets whose projected gap crosses 2*spacing
            // across a 0.2px reference-height oscillation must never jump into/out of the middle gap.
            var reserved = new List<Rect> { new(0f, 0f, 0.30f, 0.19f) };
            float[] vpXs = { -0.075f, -2.375f, -0.21875f };
            var entries = new OffscreenEdgeLayoutEntry[3];
            var prevY = new float[3];
            var prevRank = new int[3];

            for (int frame = 0; frame < 60; frame++)
            {
                float refCanvasY = (frame % 2 == 0) ? -120.1f : -119.9f;
                var projSettings = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical).GuidanceProjection;
                projSettings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
                projSettings.ReferenceViewportPoint = new Vector2(0.5f, 0.5f + refCanvasY / Canvas16x9.y);
                projSettings.HorizontalSnapHalfHeight = 0.045f;

                for (int i = 0; i < 3; i++)
                {
                    Assert.IsTrue(OffscreenMarkerProjector.TryProject(
                        new Vector2(vpXs[i], 0.20f), false, Canvas16x9, in projSettings, out var proj, ignoreOnScreenCheck: true));
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 100 + i,
                        SubmissionSequence = i,
                        FixedCoord = proj.CanvasPosition.x,
                        DesiredCoord = proj.CanvasPosition.y,
                        EdgeMarginPx = projSettings.EdgeMarginPx,
                        SpacingPx = projSettings.SeparationSpacingPx,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = prevRank[i],
                        PriorTargetCoord = prevY[i],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);

                for (int i = 0; i < 3; i++)
                {
                    if (frame > 0)
                    {
                        Assert.AreEqual(prevRank[i], entries[i].AssignedOrderRank, $"C1 order swapped on frame {frame} for target {i}.");
                        Assert.Less(Mathf.Abs(entries[i].ResolvedPosition.y - prevY[i]), 2f, $"C1 jumped on frame {frame} for target {i}.");
                    }
                    prevRank[i] = entries[i].AssignedOrderRank;
                    prevY[i] = entries[i].ResolvedPosition.y;
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_HudWallSlowCycle_PreservesOrderAndMovesContinuously()
        {
            // Regression C2: three horizontally-snapped targets oscillating slowly between Y=-245 and Y=-220
            // next to the bottom-left HUD must glide monotonically without ever flipping order across the stack.
            var reserved = new List<Rect> { new(0f, 0f, 0.30f, 0.19f) };
            float hudTopY = (0.19f - 0.5f) * Canvas16x9.y + 22f;
            var entries = new OffscreenEdgeLayoutEntry[3];
            var prevY = new float[3];
            var prevRank = new int[3];

            for (int frame = 0; frame < 120; frame++)
            {
                float desiredY = Mathf.Lerp(-245f, -220f, 0.5f + 0.5f * Mathf.Sin(frame * 0.12f));
                for (int i = 0; i < 3; i++)
                {
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 200 + i,
                        SubmissionSequence = i,
                        FixedCoord = -920f,
                        DesiredCoord = desiredY,
                        EdgeMarginPx = 40f,
                        SpacingPx = 68f,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = prevRank[i],
                        PriorTargetCoord = prevY[i],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);

                for (int i = 0; i < 3; i++)
                {
                    Assert.GreaterOrEqual(entries[i].ResolvedPosition.y, hudTopY - 0.05f);
                    if (frame > 0)
                    {
                        Assert.AreEqual(prevRank[i], entries[i].AssignedOrderRank, $"C2 flipped order on frame {frame}.");
                        Assert.Less(Mathf.Abs(entries[i].ResolvedPosition.y - prevY[i]), 5f, $"C2 discontinuous jump on frame {frame}.");
                    }
                    prevRank[i] = entries[i].AssignedOrderRank;
                    prevY[i] = entries[i].ResolvedPosition.y;
                }

                Assert.GreaterOrEqual(entries[1].ResolvedPosition.y - entries[0].ResolvedPosition.y, 67.9f);
                Assert.GreaterOrEqual(entries[2].ResolvedPosition.y - entries[1].ResolvedPosition.y, 67.9f);
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_OverflowNineMarkersWithHud_CompressesStablyWithoutJumping()
        {
            // Regression C3: 6 Alerts (110px) + 3 Idles (68px) exceeding HUD-free span must compress proportionally
            // in locked order instead of leaping 800+ px across the screen on a 0.25px drift.
            var reserved = new List<Rect>
            {
                new(0f, 0f, 0.30f, 0.19f),
                new(0f, 0.85f, 0.11f, 0.15f),
            };
            var entries = new OffscreenEdgeLayoutEntry[9];
            var prevY = new float[9];
            var prevRank = new int[9];

            for (int frame = 0; frame < 40; frame++)
            {
                float desiredY = (frame % 2 == 0) ? -249.50f : -249.25f;
                for (int i = 0; i < 9; i++)
                {
                    bool isAlert = i < 6;
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 300 + i,
                        SubmissionSequence = i,
                        FixedCoord = isAlert ? -926f : -920f,
                        DesiredCoord = desiredY,
                        EdgeMarginPx = isAlert ? 34f : 40f,
                        SpacingPx = isAlert ? 110f : 68f,
                        HudClearancePx = isAlert ? 26f : 22f,
                        Weight = isAlert ? 10000f : 1f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = prevRank[i],
                        PriorTargetCoord = prevY[i],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);

                for (int i = 0; i < 9; i++)
                {
                    Assert.IsFalse(float.IsNaN(entries[i].ResolvedPosition.y));
                    if (frame > 0)
                    {
                        Assert.AreEqual(prevRank[i], entries[i].AssignedOrderRank, $"C3 overflow swapped order on frame {frame}.");
                        Assert.Less(Mathf.Abs(entries[i].ResolvedPosition.y - prevY[i]), 1f, $"C3 overflow jumped on frame {frame}.");
                    }
                    prevRank[i] = entries[i].AssignedOrderRank;
                    prevY[i] = entries[i].ResolvedPosition.y;
                }
            }
        }

        [Test]
        public void TryProject_HorizontalSnapEntryIsSmoothAndCornerHysteresisPreventsEdgeFlapping()
        {
            // Regression I3a: crossing vpMargin with ignoreOnScreenCheck=true must be C1 continuous (no 43px step).
            var settings = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical).GuidanceProjection;
            settings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
            settings.ReferenceViewportPoint = new Vector2(0.5f, 0.25f);
            settings.HorizontalSnapHalfHeight = 0.045f;

            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(0.0219f, 0.29f), false, Canvas16x9, in settings, out var pOut, ignoreOnScreenCheck: true));
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(0.0221f, 0.29f), false, Canvas16x9, in settings, out var pIn, ignoreOnScreenCheck: true));
            Assert.Less(Mathf.Abs(pOut.CanvasPosition.y - pIn.CanvasPosition.y), 0.5f,
                "Horizontal snap entry at vpMargin must transition smoothly without a step discontinuity.");

            // Regression I3b: alternating refY at a safeViewportRect corner must not flap Left <-> Bottom.
            var safeVp = new Rect(0f, 0.2f, 1f, 0.8f);
            OffscreenEdge activeEdge = OffscreenEdge.Right;
            bool hasEdge = false;
            for (int frame = 0; frame < 20; frame++)
            {
                settings.ReferenceViewportPoint = new Vector2(0.5f, (frame % 2 == 0) ? 0.2000f : 0.2002f);
                Assert.IsTrue(OffscreenMarkerProjector.TryProjectCore(
                    new Vector2(-0.05f, 0.1504f), false, Canvas16x9, in settings, out var cornerProj,
                    ignoreOnScreenCheck: true, safeViewportRect: safeVp, hasPreviousEdge: hasEdge, previousEdge: activeEdge));

                if (!hasEdge)
                {
                    activeEdge = cornerProj.Edge;
                    hasEdge = true;
                }
                else
                {
                    Assert.AreEqual(activeEdge, cornerProj.Edge, $"Corner edge flapped on frame {frame}.");
                }
            }

            // Regression I3c: safeViewportRect-aware HUD avoidance never pushes a marker below safeVp minY.
            var midHud = new List<Rect> { new(0f, 0.2f, 0.3f, 0.1f) };
            Vector2 safeCleared = OffscreenMarkerProjector.AvoidReservedViewportRectsInBounds(
                new Vector2(-920f, -283f), OffscreenEdge.Left, Canvas16x9, 40f, 22f, midHud, safeVp);
            float safeMinY = (0.2f - 0.5f) * Canvas16x9.y + 40f; // -284
            Assert.GreaterOrEqual(safeCleared.y, safeMinY - 0.05f, "HUD avoidance must respect safeViewportRect lower bound.");
        }

        [Test]
        public void PublicProjectorOverloads_PreserveUniqueReflectionNames()
        {
            // Regression I5: keep SeparateAlongEdge and AvoidReservedViewportRects unambiguous for reflection callers.
            Assert.IsNotNull(typeof(OffscreenMarkerProjector).GetMethod(nameof(OffscreenMarkerProjector.SeparateAlongEdge)));
            Assert.IsNotNull(typeof(OffscreenMarkerProjector).GetMethod(nameof(OffscreenMarkerProjector.AvoidReservedViewportRects)));
        }

        [Test]
        public void ResolveCoEdgeLayout_SameFloorRefYSweep_NeverSwapsAcrossNormalJump()
        {
            // Regression R2A-C1: sweeping refY from -324 up to -200 (124px jump) with three same-floor targets
            // at vpY=0.20 must never swap ranks 101 <-> 102 or jump 68px across the sweep.
            var reserved = new List<Rect> { new(0f, 0f, 0.30f, 0.19f) };
            float[] vpXs = { -0.075f, -2.375f, -0.21875f };
            var entries = new OffscreenEdgeLayoutEntry[3];
            var prevY = new float[3];
            var prevRank = new int[3];

            int steps = Mathf.RoundToInt((200f - 324f) / -0.2f); // 620 steps: -324 -> -200
            for (int frame = 0; frame <= steps; frame++)
            {
                float refCanvasY = -324f + frame * 0.2f;
                var projSettings = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical).GuidanceProjection;
                projSettings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
                projSettings.ReferenceViewportPoint = new Vector2(0.5f, 0.5f + refCanvasY / Canvas16x9.y);
                projSettings.HorizontalSnapHalfHeight = 0.045f;

                for (int i = 0; i < 3; i++)
                {
                    Assert.IsTrue(OffscreenMarkerProjector.TryProject(
                        new Vector2(vpXs[i], 0.20f), false, Canvas16x9, in projSettings, out var proj, ignoreOnScreenCheck: true));
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 100 + i,
                        SubmissionSequence = i,
                        FixedCoord = proj.CanvasPosition.x,
                        DesiredCoord = proj.CanvasPosition.y,
                        EdgeMarginPx = projSettings.EdgeMarginPx,
                        SpacingPx = projSettings.SeparationSpacingPx,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = prevRank[i],
                        PriorTargetCoord = prevY[i],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);

                for (int i = 0; i < 3; i++)
                {
                    if (frame > 0)
                    {
                        Assert.AreEqual(prevRank[i], entries[i].AssignedOrderRank,
                            $"R2A-C1 swapped rank at refY={refCanvasY:F1} for target {100 + i}.");
                        Assert.Less(Mathf.Abs(entries[i].ResolvedPosition.y - prevY[i]), 2f,
                            $"R2A-C1 jumped at refY={refCanvasY:F1} for target {100 + i}.");
                    }
                    prevRank[i] = entries[i].AssignedOrderRank;
                    prevY[i] = entries[i].ResolvedPosition.y;
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_MidEdgeHud_NoWholeGroupJumpOrAlertJump()
        {
            // Regression R2A-C2: mid-edge HUD [-108, 108] on Left edge must split cleanly without whole-group 630px/640px jumps.
            var midHud = new List<Rect> { new(0f, 0.40f, 0.30f, 0.20f) };

            // Case A: 8 Idles around mid-edge HUD [-108, 108]: newcomer frame splits cleanly 4+4 at full 68px spacing,
            // and nudging rank 4 from 8.49 -> 8.51 causes zero jump.
            var idles = new OffscreenEdgeLayoutEntry[8];
            var prevIdleY = new float[8];
            for (int i = 0; i < 8; i++)
            {
                idles[i] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = 400 + i,
                    SubmissionSequence = i,
                    FixedCoord = -920f,
                    DesiredCoord = 8.50f,
                    EdgeMarginPx = 40f,
                    SpacingPx = 68f,
                    HudClearancePx = 22f,
                    Weight = 1f,
                };
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, idles);
            for (int i = 0; i < 8; i++) prevIdleY[i] = idles[i].ResolvedPosition.y;

            // Verify clean 4+4 split at full 68px spacing.
            for (int i = 0; i < 4; i++) Assert.LessOrEqual(idles[i].ResolvedPosition.y, -130f + 0.05f);
            for (int i = 4; i < 8; i++) Assert.GreaterOrEqual(idles[i].ResolvedPosition.y, 130f - 0.05f);
            for (int i = 1; i < 8; i++)
                Assert.GreaterOrEqual(idles[i].ResolvedPosition.y - idles[i - 1].ResolvedPosition.y, 67.9f);

            // Apply inverted [8.51]*4 + [8.49]*4 then nudge rank 4 from 8.49 -> 8.51: zero group jump!
            for (int i = 0; i < 8; i++)
            {
                idles[i].DesiredCoord = i < 4 ? 8.51f : 8.49f;
                idles[i].HasPriorSameEdge = true;
                idles[i].PriorOrderRank = idles[i].AssignedOrderRank;
                idles[i].PriorTargetCoord = prevIdleY[i];
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, idles);
            for (int i = 0; i < 8; i++) prevIdleY[i] = idles[i].ResolvedPosition.y;

            for (int i = 0; i < 8; i++)
            {
                idles[i].DesiredCoord = i < 5 ? 8.51f : 8.49f;
                idles[i].PriorOrderRank = idles[i].AssignedOrderRank;
                idles[i].PriorTargetCoord = prevIdleY[i];
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, idles);
            for (int i = 0; i < 8; i++)
                Assert.Less(Mathf.Abs(idles[i].ResolvedPosition.y - prevIdleY[i]), 0.5f, $"R2A-C2 8-Idle jumped at index {i}.");

            // Also verify forced all-lower prior: [8.51]*4+[8.49]*4 vs [8.51]*5+[8.49]*3 never triggers 8-marker 630px jump.
            var forcedA = new OffscreenEdgeLayoutEntry[8];
            var forcedB = new OffscreenEdgeLayoutEntry[8];
            for (int i = 0; i < 8; i++)
            {
                forcedA[i] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = 400 + i, SubmissionSequence = i, FixedCoord = -920f,
                    DesiredCoord = i < 4 ? 8.51f : 8.49f, EdgeMarginPx = 40f, SpacingPx = 68f,
                    HudClearancePx = 22f, Weight = 1f, HasPriorSameEdge = true, PriorOrderRank = i, PriorTargetCoord = -300f,
                };
                forcedB[i] = forcedA[i];
                forcedB[i].DesiredCoord = i < 5 ? 8.51f : 8.49f;
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, forcedA);
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, forcedB);
            for (int i = 0; i < 8; i++)
                Assert.Less(Mathf.Abs(forcedA[i].ResolvedPosition.y - forcedB[i].ResolvedPosition.y), 0.5f,
                    $"R2A-C2 forced-prior 8-Idle diverged at index {i}.");

            // Case A2 (R3A-#1b): 8 Idles sweeping at fine 0.02px steps across -92 -> -84 (covering -87.72 -> -87.70)
            // plus coarse -300 -> +300 must peel at most one prior marker per frame (max jump <= 260.1px, never 328px).
            for (int step = 0; step <= 600; step++)
            {
                float d = -300f + step * 1.0f;
                for (int i = 0; i < 8; i++)
                {
                    idles[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 400 + i,
                        SubmissionSequence = i,
                        FixedCoord = -920f,
                        DesiredCoord = d,
                        EdgeMarginPx = 40f,
                        SpacingPx = 68f,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = step > 0,
                        PriorOrderRank = i,
                        PriorTargetCoord = prevIdleY[i],
                    };
                }
                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, idles);
                if (step > 0)
                {
                    for (int i = 0; i < 8; i++)
                        Assert.LessOrEqual(Mathf.Abs(idles[i].ResolvedPosition.y - prevIdleY[i]), 260.1f,
                            $"R3A-1b 8-Idle double-crossed at d={d:F1}, idx={i}.");
                }
                for (int i = 0; i < 8; i++) prevIdleY[i] = idles[i].ResolvedPosition.y;
            }

            // Fine 0.02px sweep specifically across -90 -> -85 (crossing -87.72 -> -87.70).
            for (int step = 0; step <= 250; step++)
            {
                float d = -90f + step * 0.02f;
                for (int i = 0; i < 8; i++)
                {
                    idles[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 400 + i,
                        SubmissionSequence = i,
                        FixedCoord = -920f,
                        DesiredCoord = d,
                        EdgeMarginPx = 40f,
                        SpacingPx = 68f,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = step > 0,
                        PriorOrderRank = i,
                        PriorTargetCoord = prevIdleY[i],
                    };
                }
                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, idles);
                if (step > 0)
                {
                    for (int i = 0; i < 8; i++)
                        Assert.LessOrEqual(Mathf.Abs(idles[i].ResolvedPosition.y - prevIdleY[i]), 260.1f,
                            $"R3A-1b fine 0.02px sweep double-crossed at d={d:F2}, idx={i}.");
                }
                for (int i = 0; i < 8; i++) prevIdleY[i] = idles[i].ResolvedPosition.y;
            }

            // Case B (R2A-C2 + R3A-#2b): 6 Alerts + 3 Idles at 13.74 must pick full uncompressed 4+5 spacing
            // (110px Alert-Alert, 89px Alert-Idle, 68px Idle-Idle) and stay continuous across 13.74 -> 13.76 and sweep.
            var mixed = new OffscreenEdgeLayoutEntry[9];
            var prevMixedY = new float[9];
            for (int i = 0; i < 9; i++)
            {
                bool isAlert = i < 6;
                mixed[i] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = 500 + i,
                    SubmissionSequence = i,
                    FixedCoord = isAlert ? -926f : -920f,
                    DesiredCoord = 13.74f,
                    EdgeMarginPx = isAlert ? 34f : 40f,
                    SpacingPx = isAlert ? 110f : 68f,
                    HudClearancePx = isAlert ? 26f : 22f,
                    Weight = isAlert ? 10000f : 1f,
                };
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, mixed);
            for (int i = 1; i < 9; i++)
            {
                float reqGap = 0.5f * (mixed[i - 1].SpacingPx + mixed[i].SpacingPx);
                Assert.GreaterOrEqual(mixed[i].ResolvedPosition.y - mixed[i - 1].ResolvedPosition.y, reqGap - 0.1f,
                    $"R3A-2b 6A+3I compressed pair ({i - 1},{i}) despite uncompressed 4+5 solution existing.");
            }
            for (int i = 0; i < 9; i++) prevMixedY[i] = mixed[i].ResolvedPosition.y;

            for (int i = 0; i < 9; i++)
            {
                mixed[i].DesiredCoord = 13.76f;
                mixed[i].HasPriorSameEdge = true;
                mixed[i].PriorOrderRank = mixed[i].AssignedOrderRank;
                mixed[i].PriorTargetCoord = prevMixedY[i];
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, mixed);
            for (int i = 0; i < 9; i++)
                Assert.Less(Mathf.Abs(mixed[i].ResolvedPosition.y - prevMixedY[i]), 0.5f,
                    $"R2A-C2 13.74->13.76 jumped for index {i}.");

            for (int step = 0; step <= 600; step++)
            {
                float d = -300f + step * 1.0f;
                for (int i = 0; i < 9; i++)
                {
                    bool isAlert = i < 6;
                    mixed[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 500 + i,
                        SubmissionSequence = i,
                        FixedCoord = isAlert ? -926f : -920f,
                        DesiredCoord = d,
                        EdgeMarginPx = isAlert ? 34f : 40f,
                        SpacingPx = isAlert ? 110f : 68f,
                        HudClearancePx = isAlert ? 26f : 22f,
                        Weight = isAlert ? 10000f : 1f,
                        HasPriorSameEdge = step > 0,
                        PriorOrderRank = i,
                        PriorTargetCoord = prevMixedY[i],
                    };
                }
                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, mixed);
                if (step > 0)
                {
                    for (int i = 0; i < 9; i++)
                        Assert.LessOrEqual(Mathf.Abs(mixed[i].ResolvedPosition.y - prevMixedY[i]), 275f,
                            $"R2A-C2 Alert/Idle jump exceeded single HUD crossing at d={d:F1}, idx={i}.");
                }
                for (int i = 0; i < 9; i++) prevMixedY[i] = mixed[i].ResolvedPosition.y;
            }
        }

        [Test]
        public void TryProject_FixedEdgeSnapping_EliminatesFloat32HudBoundaryFlicker()
        {
            // Regression R2A-C3: HUD boundary exactly at X=-920 (18/1920 + 22px clearance) must never flicker
            // due to 1-ULP float32 rounding (-920 vs -919.99994) during tiny vpX shifts.
            var edgeHud = new List<Rect> { new(0f, 0f, 18f / 1920f, 0.19f) };
            var settings = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical).GuidanceProjection;
            settings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
            settings.ReferenceViewportPoint = new Vector2(0.5f, 0.5f - 400f / Canvas16x9.y);
            settings.HorizontalSnapHalfHeight = 0.045f;

            float[] baseVpXs = { -0.07597f, -0.07739f, -0.07856f };
            var entries = new OffscreenEdgeLayoutEntry[3];
            var prevY = new float[3];

            for (int frame = 0; frame < 10; frame++)
            {
                float deltaX = (frame % 2 == 1) ? -0.00001f : 0f;
                for (int i = 0; i < 3; i++)
                {
                    Assert.IsTrue(OffscreenMarkerProjector.TryProject(
                        new Vector2(baseVpXs[i] + deltaX, settings.ReferenceViewportPoint.y),
                        false, Canvas16x9, in settings, out var proj, ignoreOnScreenCheck: true));
                    Assert.AreEqual(-920f, proj.CanvasPosition.x, 0f,
                        "Left-edge projection must snap FixedCoord strictly to minX (-920).");
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 600 + i,
                        SubmissionSequence = i,
                        FixedCoord = proj.CanvasPosition.x,
                        DesiredCoord = proj.CanvasPosition.y,
                        EdgeMarginPx = settings.EdgeMarginPx,
                        SpacingPx = settings.SeparationSpacingPx,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = i,
                        PriorTargetCoord = prevY[i],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, edgeHud, entries);
                for (int i = 0; i < 3; i++)
                {
                    if (frame > 0)
                        Assert.Less(Mathf.Abs(entries[i].ResolvedPosition.y - prevY[i]), 0.05f,
                            $"R2A-C3 HUD edge flickered on frame {frame} for target {i}.");
                    prevY[i] = entries[i].ResolvedPosition.y;
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_EmptyPersonalSegment_PreservesOrderAndHudClearance()
        {
            // Regression R2A-C4: HUD Y=[-479,-300] leaves no room below for Idle (minY=-500, clr=22 -> -501 < -500)
            // while Alert (minY=-506, clr=26 -> [-506,-505]) has a 1px sliver. Neither ordering may invert or enter HUD.
            var lowHud = new List<Rect> { new(0f, (540f - 479f) / 1080f, 0.30f, 179f / 1080f) };

            // Order 1: Idle (ID 1) rank 0, Alert (ID 2) rank 1.
            var idleFirst = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -920f, DesiredCoord = -445f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = -445f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, lowHud, idleFirst);
            Assert.Less(idleFirst[0].ResolvedPosition.y, idleFirst[1].ResolvedPosition.y, "R2A-C4 inverted order (Idle first).");
            Assert.GreaterOrEqual(idleFirst[0].ResolvedPosition.y, -300f + 22f - 0.05f, "Idle intruded into HUD.");
            Assert.GreaterOrEqual(idleFirst[1].ResolvedPosition.y, -300f + 26f - 0.05f, "Alert intruded into HUD.");
            Assert.GreaterOrEqual(idleFirst[1].ResolvedPosition.y - idleFirst[0].ResolvedPosition.y, 88.9f);

            // Order 2: Alert (ID 1) rank 0, Idle (ID 2) rank 1.
            var alertFirst = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = -445f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -920f, DesiredCoord = -445f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, lowHud, alertFirst);
            Assert.Less(alertFirst[0].ResolvedPosition.y, alertFirst[1].ResolvedPosition.y, "R2A-C4 inverted order (Alert first).");
            bool alertClear = alertFirst[0].ResolvedPosition.y <= -479f - 26f + 0.05f || alertFirst[0].ResolvedPosition.y >= -300f + 26f - 0.05f;
            Assert.IsTrue(alertClear, $"Alert intruded into HUD at Y={alertFirst[0].ResolvedPosition.y:F2}.");
            Assert.GreaterOrEqual(alertFirst[1].ResolvedPosition.y, -300f + 22f - 0.05f, "Idle intruded into HUD.");
            Assert.GreaterOrEqual(alertFirst[1].ResolvedPosition.y - alertFirst[0].ResolvedPosition.y, 88.9f);
        }

        [Test]
        public void ResolveCoEdgeLayout_UnrelatedHudRect_NeverCancelsUpperHudExclusion()
        {
            // Regression R2A-C5: Rect0 X=[-896,-512], Y=[-540,0] misses both Idle (-920, clr=22 -> -918)
            // and Alert (-926, clr=26 -> -922). It must not merge with upper Rect1 Y=[48,540].
            var rects = new List<Rect>
            {
                new(64f / 1920f, 0f, 384f / 1920f, 0.5f),
                new(0f, (48f + 540f) / 1080f, 0.30f, (540f - 48f) / 1080f),
            };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -920f, DesiredCoord = 200f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = 200f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, rects, entries);
            Assert.LessOrEqual(entries[0].ResolvedPosition.y, 48f - 22f + 0.05f, "Idle entered upper HUD after unrelated rect.");
            Assert.LessOrEqual(entries[1].ResolvedPosition.y, 48f - 26f + 0.05f, "Alert entered upper HUD after unrelated rect.");
        }

        [Test]
        public void ResolveCoEdgeLayout_VaryingLowerBounds_MatchesExactKktOptimum()
        {
            // Regression R2A-I1: two equal-weight targets at Y=28, spacing=8, HUD top=0, personal clearances 22 and 34.
            // Exact KKT optimum is [26, 34] (squared loss 40), not post-clamped [24, 34] (loss 52).
            var bottomHalfHud = new List<Rect> { new(0f, 0f, 0.30f, 0.5f) };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -920f, DesiredCoord = 28f,
                    EdgeMarginPx = 40f, SpacingPx = 8f, HudClearancePx = 22f, Weight = 1f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -920f, DesiredCoord = 28f,
                    EdgeMarginPx = 40f, SpacingPx = 8f, HudClearancePx = 34f, Weight = 1f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, bottomHalfHud, entries);
            Assert.AreEqual(26f, entries[0].ResolvedPosition.y, 0.05f, "R2A-I1 first marker must match exact KKT optimum (26).");
            Assert.AreEqual(34f, entries[1].ResolvedPosition.y, 0.05f, "R2A-I1 second marker must match exact KKT optimum (34).");
        }

        [Test]
        public void ResolveCoEdgeLayout_NewcomerOrdering_IsStrictlyTransitiveAndPermutationInvariant()
        {
            // Regression R2A-I2: (ID, Y) = (3, 0), (2, 0.75), (1, 1.5) must rank identically under all 6 permutations.
            var items = new[]
            {
                (id: 3, y: 0.00f),
                (id: 2, y: 0.75f),
                (id: 1, y: 1.50f),
            };
            int[][] perms =
            {
                new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 },
                new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 },
            };

            foreach (int[] p in perms)
            {
                var entries = new OffscreenEdgeLayoutEntry[3];
                for (int i = 0; i < 3; i++)
                {
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = items[p[i]].id,
                        SubmissionSequence = i,
                        FixedCoord = -920f,
                        DesiredCoord = items[p[i]].y,
                        EdgeMarginPx = 40f,
                        SpacingPx = 68f,
                        HudClearancePx = 22f,
                        Weight = 1f,
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, null, entries);
                for (int i = 0; i < 3; i++)
                {
                    int expectedRank = entries[i].TargetId == 3 ? 0 : (entries[i].TargetId == 2 ? 1 : 2);
                    Assert.AreEqual(expectedRank, entries[i].AssignedOrderRank,
                        $"Permutation [{p[0]},{p[1]},{p[2]}] produced non-transitive rank for ID {entries[i].TargetId}.");
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_ThinMidEdgeHud_EnforcesCrossSegmentSpacing()
        {
            // Regression R2A-I3: thin HUD Y=[-5,5] with 2 Alerts converging from (-0.1, +0.1) to (0, 0)
            // must maintain full 110px spacing across the HUD ([-55, +55], never 62px).
            var thinHud = new List<Rect> { new(0f, 535f / 1080f, 0.30f, 10f / 1080f) };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = -0.1f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = 0.1f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, thinHud, entries);
            for (int i = 0; i < 2; i++)
            {
                entries[i].DesiredCoord = 0f;
                entries[i].HasPriorSameEdge = true;
                entries[i].PriorOrderRank = entries[i].AssignedOrderRank;
                entries[i].PriorTargetCoord = entries[i].ResolvedPosition.y;
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, thinHud, entries);

            Assert.LessOrEqual(entries[0].ResolvedPosition.y, -5f - 26f + 0.05f);
            Assert.GreaterOrEqual(entries[1].ResolvedPosition.y, 5f + 26f - 0.05f);
            Assert.GreaterOrEqual(entries[1].ResolvedPosition.y - entries[0].ResolvedPosition.y, 109.9f,
                "Cross-segment Alerts across thin HUD must preserve full 110px spacing.");
        }

        [Test]
        public void TryProject_CornerHysteresisRelease_CapsSpatialJump()
        {
            // Regression R2B-I3a: with origin 1px above safeViewportRect minY, target (-0.05, 0.122)
            // must not be held 901px away on Left edge and snap 901px on refY 0.2000 -> 0.2002.
            var settings = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical).GuidanceProjection;
            settings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
            settings.HorizontalSnapHalfHeight = 0.045f;
            var safeVp = new Rect(0f, 0.2f, 1f, 0.8f);

            settings.ReferenceViewportPoint = new Vector2(0.5f, 0.2000f);
            Assert.IsTrue(OffscreenMarkerProjector.TryProjectCore(
                new Vector2(-0.05f, 0.122f), false, Canvas16x9, in settings, out var p1,
                ignoreOnScreenCheck: true, safeViewportRect: safeVp, hasPreviousEdge: true, previousEdge: OffscreenEdge.Left));

            settings.ReferenceViewportPoint = new Vector2(0.5f, 0.2002f);
            Assert.IsTrue(OffscreenMarkerProjector.TryProjectCore(
                new Vector2(-0.05f, 0.122f), false, Canvas16x9, in settings, out var p2,
                ignoreOnScreenCheck: true, safeViewportRect: safeVp, hasPreviousEdge: true, previousEdge: p1.Edge));

            Assert.Less(Vector2.Distance(p1.CanvasPosition, p2.CanvasPosition), 2f,
                "R2B-I3a corner hysteresis must not hold a 901px-offset point and snap on release.");

            // Continuous corner sweep: worst-case single-step release jump must stay <= 50px.
            OffscreenEdge activeEdge = OffscreenEdge.Left;
            Vector2 prevPos = default;
            bool hasPrev = false;
            settings.ReferenceViewportPoint = new Vector2(0.5f, 0.5f);
            for (int step = 0; step <= 100; step++)
            {
                float vpY = Mathf.Lerp(0.10f, -0.25f, step / 100f);
                Assert.IsTrue(OffscreenMarkerProjector.TryProjectCore(
                    new Vector2(-0.05f, vpY), false, Canvas16x9, in settings, out var proj,
                    ignoreOnScreenCheck: true, safeViewportRect: null, hasPreviousEdge: hasPrev, previousEdge: activeEdge));
                if (hasPrev)
                {
                    Assert.LessOrEqual(Vector2.Distance(prevPos, proj.CanvasPosition), 50f,
                        $"Corner release jump exceeded 50px at step {step} (vpY={vpY:F3}).");
                }
                prevPos = proj.CanvasPosition;
                activeEdge = proj.Edge;
                hasPrev = true;
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_AlertIdleNonlinearConstraintOscillation_ZeroFlips()
        {
            // Regression R3A-#1a: mid HUD Y=[-108,108] + thin Alert-only HUD X=[-960,-948], Y=[0,189].
            // Idle fixed at Y=20, Alert alternating 188 <-> 220 (+/-16px) for 120 frames must produce 0 segment flips.
            var rects = new List<Rect>
            {
                new(0f, 0.40f, 0.30f, 0.20f),
                new(0f, 0.50f, 12f / 1920f, 189f / 1080f),
            };
            var entries = new OffscreenEdgeLayoutEntry[2];
            float prevIdleY = 0f;
            float prevAlertY = 0f;
            int idleFlips = 0;
            bool prevIdleUpper = false;

            for (int frame = 0; frame < 120; frame++)
            {
                float alertDesired = (frame % 2 == 0) ? 188f : 220f;
                entries[0] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -920f, DesiredCoord = 20f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                    HasPriorSameEdge = frame > 0, PriorOrderRank = 0, PriorTargetCoord = prevIdleY,
                };
                entries[1] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = alertDesired,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                    HasPriorSameEdge = frame > 0, PriorOrderRank = 1, PriorTargetCoord = prevAlertY,
                };

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, rects, entries);
                bool idleUpper = entries[0].ResolvedPosition.y > 0f;
                if (frame > 0 && idleUpper != prevIdleUpper)
                    idleFlips++;
                prevIdleUpper = idleUpper;
                prevIdleY = entries[0].ResolvedPosition.y;
                prevAlertY = entries[1].ResolvedPosition.y;
            }

            Assert.AreEqual(0, idleFlips, "R3A-#1a Idle oscillated across HUD under +/-16px Alert oscillation.");
        }

        [Test]
        public void ResolveCoEdgeLayout_TwoAlertsNarrowSliverHud_PrefersUncompressedSplit()
        {
            // Regression R3A-#2a: HUD Y=[-479,-300] leaves only a 1px sliver [-506,-505] below for Alert.
            // Two Alerts desiring -445 must split [-505, -274] (231px spacing) rather than crushing into 1px [-506,-505].
            var lowHud = new List<Rect> { new(0f, (540f - 479f) / 1080f, 0.30f, 179f / 1080f) };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = -445f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = -445f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, lowHud, entries);
            Assert.AreEqual(-505f, entries[0].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-274f, entries[1].ResolvedPosition.y, 0.1f);
            Assert.GreaterOrEqual(entries[1].ResolvedPosition.y - entries[0].ResolvedPosition.y, 230f);
        }

        [Test]
        public void ResolveCoEdgeLayout_DisjointHeterogeneousHuds_RepairsOrderWithoutInversion()
        {
            // Regression R3A-#3: Alert-only lower HUD [-540,0] and Idle-only upper HUD [0,540] leave Alert in [26,506]
            // and Idle in [-500,-22]. Even if Alert enters at rank 0 and Idle at rank 1, domain repair reorders to [-63, 26].
            var rects = new List<Rect>
            {
                new(0f, 0f, 12f / 1920f, 0.5f),
                new((960f - 899f) / 1920f, 0.5f, (899f - 512f) / 1920f, 0.5f),
            };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = 0f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                    HasPriorSameEdge = true, PriorOrderRank = 0, PriorTargetCoord = 26f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -920f, DesiredCoord = 0f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                    HasPriorSameEdge = true, PriorOrderRank = 1, PriorTargetCoord = -22f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, rects, entries);
            Assert.AreEqual(1, entries[0].AssignedOrderRank, "Alert must be reordered above Idle when domains are disjoint.");
            Assert.AreEqual(0, entries[1].AssignedOrderRank, "Idle must be reordered below Alert when domains are disjoint.");
            Assert.AreEqual(26f, entries[0].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-63f, entries[1].ResolvedPosition.y, 0.1f);
            Assert.GreaterOrEqual(entries[0].ResolvedPosition.y - entries[1].ResolvedPosition.y, 88.9f);
        }

        [Test]
        public void ResolveCoEdgeLayout_Float32BoundarySeamAndRightEdgeMirror_NeverIntrudesOrMisses()
        {
            // Regression R3A-#4a: HUDs Y=[-540,0] and Y=[44,540] leave exact theoretical point Y=22 for Idle (clr=22),
            // even though float32 (584f/1080f - 0.5f)*1080f - 22f == 21.999985f < 22f. Must land at ~22, never -300.
            var seamHuds = new List<Rect>
            {
                new(0f, 0f, 0.30f, 0.5f),
                new(0f, (44f + 540f) / 1080f, 0.30f, (540f - 44f) / 1080f),
            };
            var seamEntry = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -920f, DesiredCoord = -300f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, seamHuds, seamEntry);
            Assert.AreEqual(22f, seamEntry[0].ResolvedPosition.y, 0.05f,
                "R3A-#4a float32 seam point Y=22 must be preserved instead of falling back to -300 inside HUD.");

            // Regression R3A-#4b: Right-edge mirror Rect(1f - 18f/1920f, 0, 18f/1920f, 0.19f) has float32 rawMinX-22 = 920.00006.
            // Must still intersect fixedCoord=920 and push Idle above -312.8 without 1-ULP jump.
            var rightEdgeHud = new List<Rect> { new(1f - 18f / 1920f, 0f, 18f / 1920f, 0.19f) };
            var rightEntry = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 0, FixedCoord = 920f, DesiredCoord = -400f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Right, Canvas16x9, null, rightEdgeHud, rightEntry);
            float expectedHudTop = (0.19f - 0.5f) * Canvas16x9.y + 22f; // -312.8
            Assert.GreaterOrEqual(rightEntry[0].ResolvedPosition.y, expectedHudTop - 0.05f,
                "R3A-#4b right-edge HUD at 1 - 18/1920 must not be missed due to float32 rounding.");
        }

        [Test]
        public void ResolveCoEdgeLayout_Over32Entries_ZeroSteadyStateGcAllocations()
        {
            // Regression R3A-#5: public ResolveCoEdgeLayout must allocate 0 steady-state managed bytes for 33 and 64 entries.
            int[] testCounts = { 33, 64 };
            var rects = new List<Rect>(20);
            rects.Add(new Rect(0f, 0f, 0.30f, 0.19f));
            rects.Add(new Rect(0f, 0.45f, 0.30f, 0.10f));
            for (int r = 2; r < 20; r++)
                rects.Add(new Rect(0.4f, 0.05f * (r % 10), 0.05f, 0.03f));

            foreach (int entryCount in testCounts)
            {
                var entries = new OffscreenEdgeLayoutEntry[entryCount];
                void RunBatch(int frame)
                {
                    for (int i = 0; i < entryCount; i++)
                    {
                        entries[i] = new OffscreenEdgeLayoutEntry
                        {
                            TargetId = 700 + i,
                            SubmissionSequence = i,
                            FixedCoord = -920f,
                            DesiredCoord = -400f + i * 12f + (frame % 2) * 0.1f,
                            EdgeMarginPx = 40f,
                            SpacingPx = 68f,
                            HudClearancePx = 22f,
                            Weight = i < 4 ? 10000f : 1f,
                            HasPriorSameEdge = frame > 0,
                            PriorOrderRank = i,
                            PriorTargetCoord = entries[i].ResolvedPosition.y,
                        };
                    }
                    OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, rects, entries);
                }

                // Warm up thread-static scratch arrays.
                RunBatch(0);
                RunBatch(1);

                Assert.That(() =>
                {
                    var probe = new byte[256];
                    GC.KeepAlive(probe);
                }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");

                Assert.That(() =>
                {
                    for (int f = 2; f < 22; f++)
                        RunBatch(f);
                }, AllocIs.Not.AllocatingGCMemory(),
                    $"R3A-#5 ResolveCoEdgeLayout must allocate 0 managed bytes across 20 steady-state {entryCount}-entry calls.");
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_NewcomerInsertedBeforeSplitPriorStack_NeverShovesPriorMarkersAcrossHud()
        {
            // Regression R4A-C1: 7 Idles split cleanly around mid-edge HUD [-108,108] at d=8.50.
            // Next frame adds a newcomer at d=7.49 inserted at rank 0; existing prior markers must stay put (0px jump, not 328px).
            var midHud = new List<Rect> { new(0f, 0.40f, 0.30f, 0.20f) };
            var frame0 = new OffscreenEdgeLayoutEntry[7];
            for (int i = 0; i < 7; i++)
            {
                frame0[i] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = 800 + i, SubmissionSequence = i, FixedCoord = -920f, DesiredCoord = 8.50f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                };
            }
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, frame0);

            var frame1 = new OffscreenEdgeLayoutEntry[8];
            for (int i = 0; i < 7; i++)
            {
                frame1[i] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = frame0[i].TargetId, SubmissionSequence = i, FixedCoord = -920f, DesiredCoord = 8.50f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                    HasPriorSameEdge = true, PriorOrderRank = frame0[i].AssignedOrderRank, PriorTargetCoord = frame0[i].ResolvedPosition.y,
                };
            }
            frame1[7] = new OffscreenEdgeLayoutEntry
            {
                TargetId = 899, SubmissionSequence = 7, FixedCoord = -920f, DesiredCoord = 7.49f,
                EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                HasPriorSameEdge = false,
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, midHud, frame1);

            for (int i = 0; i < 7; i++)
            {
                float jump = Mathf.Abs(frame1[i].ResolvedPosition.y - frame0[i].ResolvedPosition.y);
                Assert.Less(jump, 1f, $"R4A-C1 newcomer shoved prior marker {i} across HUD by {jump:F1}px.");
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_JointBlockShift_EscapesTwoAlertOneIdleCompressionDeadlock()
        {
            // Regression R4A-C2: HUDs Y=[-479,-300] and Y=[-255,-245], 2 Alerts + 1 Idle all at d=-445.
            // Joint block move must escape the 1px sliver deadlock [-506,-505,-278] into uncompressed [-505,-219,-130].
            var huds = new List<Rect>
            {
                new(0f, (540f - 479f) / 1080f, 0.30f, 179f / 1080f),
                new(0f, (540f - 255f) / 1080f, 0.30f, 10f / 1080f),
            };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = -445f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = -445f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 3, SubmissionSequence = 2, FixedCoord = -920f, DesiredCoord = -445f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, huds, entries);
            Assert.AreEqual(-505f, entries[0].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-219f, entries[1].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-130f, entries[2].ResolvedPosition.y, 0.1f);
            Assert.GreaterOrEqual(entries[1].ResolvedPosition.y - entries[0].ResolvedPosition.y, 280f);
            Assert.GreaterOrEqual(entries[2].ResolvedPosition.y - entries[1].ResolvedPosition.y, 88.9f);

            // Also verify escape even when forcefully initialized inside the deadlocked prior segments [-506,-505,-278].
            entries[0].HasPriorSameEdge = true; entries[0].PriorOrderRank = 0; entries[0].PriorTargetCoord = -506f;
            entries[1].HasPriorSameEdge = true; entries[1].PriorOrderRank = 1; entries[1].PriorTargetCoord = -505f;
            entries[2].HasPriorSameEdge = true; entries[2].PriorOrderRank = 2; entries[2].PriorTargetCoord = -278f;
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, huds, entries);
            Assert.AreEqual(-505f, entries[0].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-219f, entries[1].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-130f, entries[2].ResolvedPosition.y, 0.1f);
        }

        [Test]
        public void ResolveCoEdgeLayout_NonContiguousMultiHoleDomains_RepairsOrderWithoutInversion()
        {
            // Regression R4A-C3: Alert-only HUDs [-540,-126] & [126,540] -> Alert domain [-100,100];
            // Idle-only HUD [-178,178] -> Idle domain [-500,-200] U [200,500].
            // [Alert, Idle, Alert] at d=0 is impossible in that order; exact chain repair yields [Idle, Alert, Alert] = [-200,-55,55].
            var rects = new List<Rect>
            {
                new(0f, 0f, 12f / 1920f, (540f - 126f) / 1080f),
                new(0f, (540f + 126f) / 1080f, 12f / 1920f, (540f - 126f) / 1080f),
                new((960f - 899f) / 1920f, (540f - 178f) / 1080f, (899f - 512f) / 1920f, 356f / 1080f),
            };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = 0f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                    HasPriorSameEdge = true, PriorOrderRank = 0, PriorTargetCoord = -55f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2, SubmissionSequence = 1, FixedCoord = -920f, DesiredCoord = 0f,
                    EdgeMarginPx = 40f, SpacingPx = 68f, HudClearancePx = 22f, Weight = 1f,
                    HasPriorSameEdge = true, PriorOrderRank = 1, PriorTargetCoord = 0f,
                },
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 3, SubmissionSequence = 2, FixedCoord = -926f, DesiredCoord = 0f,
                    EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f,
                    HasPriorSameEdge = true, PriorOrderRank = 2, PriorTargetCoord = 55f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, rects, entries);

            var byRank = new OffscreenEdgeLayoutEntry[3];
            for (int i = 0; i < 3; i++) byRank[entries[i].AssignedOrderRank] = entries[i];

            Assert.Less(byRank[0].ResolvedPosition.y, byRank[1].ResolvedPosition.y, "R4A-C3 inverted rank 0 and 1.");
            Assert.Less(byRank[1].ResolvedPosition.y, byRank[2].ResolvedPosition.y, "R4A-C3 inverted rank 1 and 2.");
            Assert.AreEqual(2, byRank[0].TargetId, "Idle should move to rank 0 ([-200,-55,55]).");
            Assert.AreEqual(-200f, byRank[0].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(-55f, byRank[1].ResolvedPosition.y, 0.1f);
            Assert.AreEqual(55f, byRank[2].ResolvedPosition.y, 0.1f);
        }

        [Test]
        public void ResolveCoEdgeLayout_StaticMultiHudSlit_ZeroOscillationAcross120Frames()
        {
            // Regression A1 (Astra static 2-cycle oscillation counterexample):
            // 3 HUD rects on Left edge give 4 Alerts domain [-170, 170] and 2 Idles domain [-500, -270] U [270, 500].
            // Fixed stationary desired Ys must converge to an exact fixed point with 0px oscillation across 120 frames.
            var reserved = new List<Rect>
            {
                new(0f, 0f, 12f / 1920f, (540f - 196f) / 1080f),
                new(0f, (540f + 196f) / 1080f, 12f / 1920f, (540f - 196f) / 1080f),
                new(61f / 1920f, (540f - 248f) / 1080f, (448f - 61f) / 1920f, 496f / 1080f),
            };

            float[] alertDesired = { -400f, 50f, 250f, 450f };
            float[] idleDesired = { -200f, 0f };
            int[] prevRanks = new int[6];
            float[] prevTargets = new float[6];
            float[] frame0Y = new float[6];

            for (int frame = 0; frame < 120; frame++)
            {
                var entries = new OffscreenEdgeLayoutEntry[6];
                for (int i = 0; i < 4; i++)
                {
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 100 + i,
                        SubmissionSequence = i,
                        FixedCoord = -926f,
                        DesiredCoord = alertDesired[i],
                        EdgeMarginPx = 34f,
                        SpacingPx = 110f,
                        HudClearancePx = 26f,
                        Weight = 10000f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = prevRanks[i],
                        PriorTargetCoord = prevTargets[i],
                    };
                }
                for (int j = 0; j < 2; j++)
                {
                    int idx = 4 + j;
                    entries[idx] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 200 + j,
                        SubmissionSequence = idx,
                        FixedCoord = -920f,
                        DesiredCoord = idleDesired[j],
                        EdgeMarginPx = 40f,
                        SpacingPx = 68f,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = frame > 0,
                        PriorOrderRank = prevRanks[idx],
                        PriorTargetCoord = prevTargets[idx],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(
                    OffscreenEdge.Left,
                    Canvas16x9,
                    null,
                    reserved,
                    entries);

                for (int i = 0; i < 6; i++)
                {
                    prevRanks[i] = entries[i].AssignedOrderRank;
                    prevTargets[i] = entries[i].ResolvedPosition.y;
                    if (frame == 0)
                    {
                        frame0Y[i] = entries[i].ResolvedPosition.y;
                    }
                    else
                    {
                        Assert.AreEqual(frame0Y[i], entries[i].ResolvedPosition.y, 0.01f,
                            $"Static multi-HUD slit oscillated on frame {frame} for entry {i} (got {entries[i].ResolvedPosition.y:F2}, expected {frame0Y[i]:F2}).");
                    }
                }

                // Verify Alerts stay strictly inside [-170, 170] and Idles stay strictly outside [-270, 270].
                for (int i = 0; i < 4; i++)
                {
                    Assert.GreaterOrEqual(entries[i].ResolvedPosition.y, -170.05f);
                    Assert.LessOrEqual(entries[i].ResolvedPosition.y, 170.05f);
                }
                for (int i = 4; i < 6; i++)
                {
                    Assert.GreaterOrEqual(Mathf.Abs(entries[i].ResolvedPosition.y), 269.95f);
                }
            }

            // Now move Idle 1 far below ALL Alerts (desired = -520 < -400 - 111.25 threshold): unanimous feasible block-jump
            // must relocate Idle 1 to the lower free interval [-500, -270] and remain stationary afterward.
            idleDesired[0] = -520f;
            float jumpedY = 0f;
            for (int frame = 0; frame < 10; frame++)
            {
                var entries = new OffscreenEdgeLayoutEntry[6];
                for (int i = 0; i < 4; i++)
                {
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 100 + i,
                        SubmissionSequence = i,
                        FixedCoord = -926f,
                        DesiredCoord = alertDesired[i],
                        EdgeMarginPx = 34f,
                        SpacingPx = 110f,
                        HudClearancePx = 26f,
                        Weight = 10000f,
                        HasPriorSameEdge = true,
                        PriorOrderRank = prevRanks[i],
                        PriorTargetCoord = prevTargets[i],
                    };
                }
                for (int j = 0; j < 2; j++)
                {
                    int idx = 4 + j;
                    entries[idx] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 200 + j,
                        SubmissionSequence = idx,
                        FixedCoord = -920f,
                        DesiredCoord = idleDesired[j],
                        EdgeMarginPx = 40f,
                        SpacingPx = 68f,
                        HudClearancePx = 22f,
                        Weight = 1f,
                        HasPriorSameEdge = true,
                        PriorOrderRank = prevRanks[idx],
                        PriorTargetCoord = prevTargets[idx],
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);
                for (int i = 0; i < 6; i++)
                {
                    prevRanks[i] = entries[i].AssignedOrderRank;
                    prevTargets[i] = entries[i].ResolvedPosition.y;
                }
                if (frame == 0)
                {
                    jumpedY = entries[4].ResolvedPosition.y;
                    Assert.LessOrEqual(jumpedY, -269.95f, "Unanimous feasible block-jump failed to move Idle 1 below Alerts.");
                }
                else
                {
                    Assert.AreEqual(jumpedY, entries[4].ResolvedPosition.y, 0.01f, "Post-jump Idle 1 oscillated.");
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_DirectionalInwardClearance_PreventsIconHudPenetration()
        {
            // Regression A2-HUD: Left marker at x=40px (-920) with inward-offset icon reaching x=100.72px
            // must detect a HUD starting at x=80px (which scalar 34px clearance previously missed).
            var reserved = new List<Rect>
            {
                new(80f / 1920f, (540f - 100f) / 1080f, 220f / 1920f, 200f / 1080f),
            };
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1,
                    SubmissionSequence = 0,
                    FixedCoord = -920f,
                    DesiredCoord = 0f,
                    EdgeMarginPx = 40f,
                    SpacingPx = 68f,
                    HudClearancePx = 34f,
                    HudInwardClearancePx = 64.22f,
                    HudOutwardClearancePx = 22.5f,
                    Weight = 10f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);
            Assert.GreaterOrEqual(Mathf.Abs(entries[0].ResolvedPosition.y), 133.9f,
                $"Icon marker failed to clear inner HUD starting at x=80px (landed at Y={entries[0].ResolvedPosition.y:F2}).");
        }

        [Test]
        public void ResolveCoEdgeLayout_CornerIconFootprints_PreventAdjacentEdgeIconOverlap()
        {
            // Regression A2-Corner: Right marker (920, 452) and Top marker (872, 500) both carry 38px icons at 41.72px inward.
            // Arrow centers satisfy 68px, yet without icon footprints their two icons overlap at 8.9px distance.
            const float iconOffset = 41.72f;
            const float iconRadius = 19f;
            const float arrowRadius = 19f;
            var rightObs = new List<OffscreenCornerObstacle>
            {
                new(new Vector2(920f, 452f), Vector2.left, spacingPx: 68f, arrowRadiusPx: arrowRadius, iconInwardOffsetPx: iconOffset, iconRadiusPx: iconRadius),
            };
            var topEntries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 2,
                    SubmissionSequence = 0,
                    FixedCoord = 500f,
                    DesiredCoord = 872f,
                    EdgeMarginPx = 40f,
                    SpacingPx = 68f,
                    HudClearancePx = 34f,
                    ArrowRadiusPx = arrowRadius,
                    IconInwardOffsetPx = iconOffset,
                    IconRadiusPx = iconRadius,
                    Weight = 10f,
                },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayoutWithFootprints(OffscreenEdge.Top, Canvas16x9, null, null, topEntries, rightObs);

            Vector2 rightIcon = new Vector2(920f, 452f) + Vector2.left * iconOffset;
            Vector2 topIcon = topEntries[0].ResolvedPosition + Vector2.down * iconOffset;
            float iconDist = Vector2.Distance(rightIcon, topIcon);
            float arrowDist = Vector2.Distance(new Vector2(920f, 452f), topEntries[0].ResolvedPosition);
            Assert.GreaterOrEqual(iconDist, 43.9f, $"Corner icons overlapped (iconDist={iconDist:F2}px, expected >= 44px).");
            Assert.GreaterOrEqual(arrowDist, 67.9f, $"Corner arrows overlapped (arrowDist={arrowDist:F2}px, expected >= 68px).");
        }

        [Test]
        public void ResolveCoEdgeLayout_NullCornerObstaclesOverload_CompilesUnambiguously()
        {
            // Regression C3: explicit cornerObstacles: null must resolve unambiguously to the legacy Vector2 signature (no CS0121).
            var entries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 1,
                    SubmissionSequence = 0,
                    FixedCoord = -920f,
                    DesiredCoord = 0f,
                    EdgeMarginPx = 40f,
                    SpacingPx = 68f,
                    HudClearancePx = 22f,
                    Weight = 1f,
                },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(
                OffscreenEdge.Left,
                Canvas16x9,
                null,
                null,
                entries,
                cornerObstacles: null);
            Assert.AreEqual(0f, entries[0].ResolvedPosition.y, 0.01f);
        }

        [Test]
        public void ResolveCoEdgeLayout_MixedAnonymousAndPersistentIdsStaticMultiHud_ZeroOscillationAcross120Frames()
        {
            // Regression C1 (Astra mixed TargetId==0 + persistent ID static counterexample):
            // 4 anonymous (TargetId==0) + 2 persistent (TargetId==1, 4) across 3 HUD rects must converge and never oscillate.
            var reserved = new List<Rect>
            {
                new(0f, 0f, 12f / 1920f, (540f - 196f) / 1080f),
                new(0f, (540f + 196f) / 1080f, 12f / 1920f, (540f - 196f) / 1080f),
                new(61f / 1920f, (540f - 248f) / 1080f, (448f - 61f) / 1920f, 496f / 1080f),
            };

            (int id, bool isAlert, float desired)[] spec =
            {
                (1, true, 260f),
                (0, true, 460f),
                (4, false, 430f),
                (0, false, -80f),
                (0, true, 440f),
                (0, true, -240f),
            };

            var priorRanks = new Dictionary<int, int>();
            var priorTargets = new Dictionary<int, float>();
            float settledId4Y = 0f;

            for (int frame = 0; frame < 120; frame++)
            {
                var entries = new OffscreenEdgeLayoutEntry[spec.Length];
                for (int i = 0; i < spec.Length; i++)
                {
                    int id = spec[i].id;
                    bool isAlert = spec[i].isAlert;
                    bool hasPrior = id != 0 && priorRanks.ContainsKey(id);
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = id,
                        SubmissionSequence = i,
                        FixedCoord = isAlert ? -926f : -920f,
                        DesiredCoord = spec[i].desired,
                        EdgeMarginPx = isAlert ? 34f : 40f,
                        SpacingPx = isAlert ? 110f : 68f,
                        HudClearancePx = isAlert ? 26f : 22f,
                        Weight = isAlert ? 10000f : 1f,
                        HasPriorSameEdge = hasPrior,
                        PriorOrderRank = hasPrior ? priorRanks[id] : 0,
                        PriorTargetCoord = hasPrior ? priorTargets[id] : 0f,
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reserved, entries);

                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i].TargetId != 0)
                    {
                        priorRanks[entries[i].TargetId] = entries[i].AssignedOrderRank;
                        priorTargets[entries[i].TargetId] = entries[i].ResolvedPosition.y;
                    }
                }

                float id4Y = entries[2].ResolvedPosition.y;
                if (frame == 1)
                {
                    settledId4Y = id4Y;
                }
                else if (frame > 1)
                {
                    Assert.AreEqual(settledId4Y, id4Y, 0.01f,
                        $"Mixed anonymous/persistent static input oscillated on frame {frame}: TargetId=4 Y={id4Y:F2} vs settled {settledId4Y:F2}.");
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayoutWithFootprints_SquareCornerIcons_ZeroAabbOverlapAt1xAnd2x()
        {
            // Regression I1: Right (920, 427) vs Top (872, 500) square UGUI icons must have zero AABB rectangle overlap.
            float[] scales = { 1f, 1.5f, 2f };
            foreach (float scale in scales)
            {
                float iconOffset = 41.72f * scale;
                float iconRadius = 19f * scale;
                float arrowRadius = 19f * scale;
                float spacing = Mathf.Max(68f, 2f * iconRadius + 8f);
                var rightObs = new List<OffscreenCornerObstacle>
                {
                    new(new Vector2(920f, 427f), Vector2.left, spacing, arrowRadius, iconOffset, iconRadius),
                };
                var topEntries = new[]
                {
                    new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 2,
                        SubmissionSequence = 0,
                        FixedCoord = 500f,
                        DesiredCoord = 872f,
                        EdgeMarginPx = 40f,
                        SpacingPx = spacing,
                        HudClearancePx = Mathf.Max(34f, iconRadius + 3.5f),
                        ArrowRadiusPx = arrowRadius,
                        IconInwardOffsetPx = iconOffset,
                        IconRadiusPx = iconRadius,
                        Weight = 10f,
                    },
                };

                OffscreenMarkerProjector.ResolveCoEdgeLayoutWithFootprints(OffscreenEdge.Top, Canvas16x9, null, null, topEntries, rightObs);

                Vector2 rIcon = new Vector2(920f, 427f) + Vector2.left * iconOffset;
                Vector2 tIcon = topEntries[0].ResolvedPosition + Vector2.down * iconOffset;
                float overlapX = (iconRadius * 2f) - Mathf.Abs(rIcon.x - tIcon.x);
                float overlapY = (iconRadius * 2f) - Mathf.Abs(rIcon.y - tIcon.y);
                Assert.IsFalse(overlapX > 0.05f && overlapY > 0.05f,
                    $"Square corner icons overlapped at scale {scale}x by {overlapX:F2}x{overlapY:F2}px (R={rIcon}, T={tIcon}).");
            }
        }

        [Test]
        public void TryProject_NonFiniteInputsAndHalfScreenSafeViewport_AreHandledCleanly()
        {
            var settings = OffscreenProjectionSettings.DefaultGuidance;
            Assert.IsFalse(OffscreenMarkerProjector.TryProject(new Vector2(float.NaN, 0.5f), false, Canvas16x9, in settings, out _));
            Assert.IsFalse(OffscreenMarkerProjector.TryProject(new Vector2(float.PositiveInfinity, 0.5f), false, Canvas16x9, in settings, out _));
            Assert.IsFalse(OffscreenMarkerProjector.TryProject(new Vector2(1.5f, 0.5f), false, new Vector2(float.NaN, 1080f), in settings, out _));

            // Foldable / split-screen left-half safe viewport [0, 0.5] must keep right-side markers inside x <= 0 - margin (-38).
            var leftHalfSafe = new Rect(0f, 0f, 0.5f, 1f);
            Assert.IsTrue(OffscreenMarkerProjector.TryProject(new Vector2(1.5f, 0.5f), false, Canvas16x9, in settings, out var res, safeViewportRect: leftHalfSafe));
            Assert.AreEqual(OffscreenEdge.Right, res.Edge);
            Assert.LessOrEqual(res.CanvasPosition.x, -settings.EdgeMarginPx + 0.05f,
                $"Half-screen safe viewport [0,0.5] leaked right marker past X=0 (got X={res.CanvasPosition.x:F2}).");
        }

        [Test]
        public void ResolveCoEdgeLayout_MultiAnonymousAndPersistentStaticFuzz_ZeroOscillationAcrossSeeds()
        {
            // Regression R3-C1 exact 3-marker, 2-HUD repro: two anonymous markers (Idle + Alert) + one persistent Idle.
            var reproHuds = new List<Rect>
            {
                new(0f, (45f + 540f) / 1080f, 160f / 1920f, 80f / 1080f),
                new(0f, (170f + 540f) / 1080f, 160f / 1920f, 40f / 1080f),
            };
            var reproSpec = new (int id, bool isAlert, float desired)[]
            {
                (0, false, 90f),
                (0, true, 117f),
                (3, false, 149f),
            };

            var priorRanks = new Dictionary<int, int>();
            var priorTargets = new Dictionary<int, float>();
            float settledId3Y = 0f;
            for (int frame = 0; frame < 120; frame++)
            {
                var entries = new OffscreenEdgeLayoutEntry[reproSpec.Length];
                for (int i = 0; i < reproSpec.Length; i++)
                {
                    int id = reproSpec[i].id;
                    bool isAlert = reproSpec[i].isAlert;
                    bool hasPrior = id != 0 && priorRanks.ContainsKey(id);
                    entries[i] = new OffscreenEdgeLayoutEntry
                    {
                        TargetId = id,
                        SubmissionSequence = i,
                        FixedCoord = isAlert ? -926f : -920f,
                        DesiredCoord = reproSpec[i].desired,
                        EdgeMarginPx = isAlert ? 34f : 40f,
                        SpacingPx = isAlert ? 110f : 68f,
                        HudClearancePx = isAlert ? 26f : 22f,
                        Weight = isAlert ? 10000f : 1f,
                        HasPriorSameEdge = hasPrior,
                        PriorOrderRank = hasPrior ? priorRanks[id] : 0,
                        PriorTargetCoord = hasPrior ? priorTargets[id] : 0f,
                    };
                }

                OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, reproHuds, entries);
                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i].TargetId != 0)
                    {
                        priorRanks[entries[i].TargetId] = entries[i].AssignedOrderRank;
                        priorTargets[entries[i].TargetId] = entries[i].ResolvedPosition.y;
                    }
                }

                if (frame == 2) settledId3Y = entries[2].ResolvedPosition.y;
                else if (frame > 2)
                {
                    Assert.AreEqual(settledId3Y, entries[2].ResolvedPosition.y, 0.01f,
                        $"R3-C1 3-marker multi-anonymous repro oscillated on frame {frame}: Y={entries[2].ResolvedPosition.y:F2} vs {settledId3Y:F2}.");
                }
            }

            // Deterministic 500-case mixed multi-anonymous + persistent multi-HUD fuzz across fixed seed.
            var rng = new System.Random(6401);
            for (int tc = 0; tc < 500; tc++)
            {
                int hudCount = rng.Next(2, 5);
                var huds = new List<Rect>(hudCount);
                for (int h = 0; h < hudCount; h++)
                {
                    float yMin = (float)(rng.NextDouble() * 0.72 + 0.08);
                    float yH = (float)(rng.NextDouble() * 0.14 + 0.03);
                    float xMaxPx = rng.Next(55, 190);
                    huds.Add(new Rect(0f, yMin, xMaxPx / 1920f, yH));
                }

                int count = rng.Next(3, 7);
                int[] ids = new int[count];
                bool[] alerts = new bool[count];
                float[] desired = new float[count];
                for (int i = 0; i < count; i++)
                {
                    // Force >= 2 anonymous markers and >= 1 persistent marker.
                    ids[i] = i < 2 ? 0 : (i == 2 ? 100 + i : (rng.NextDouble() < 0.45 ? 0 : 100 + i));
                    alerts[i] = rng.NextDouble() < 0.45;
                    desired[i] = (float)(rng.NextDouble() * 880.0 - 440.0);
                }

                priorRanks.Clear();
                priorTargets.Clear();
                float[] prevY = new float[count];
                for (int frame = 0; frame < 40; frame++)
                {
                    var entries = new OffscreenEdgeLayoutEntry[count];
                    for (int i = 0; i < count; i++)
                    {
                        int id = ids[i];
                        bool isAlert = alerts[i];
                        bool hasPrior = id != 0 && priorRanks.ContainsKey(id);
                        entries[i] = new OffscreenEdgeLayoutEntry
                        {
                            TargetId = id,
                            SubmissionSequence = i,
                            FixedCoord = isAlert ? -926f : -920f,
                            DesiredCoord = desired[i],
                            EdgeMarginPx = isAlert ? 34f : 40f,
                            SpacingPx = isAlert ? 110f : 68f,
                            HudClearancePx = isAlert ? 26f : 22f,
                            Weight = isAlert ? 10000f : 1f,
                            HasPriorSameEdge = hasPrior,
                            PriorOrderRank = hasPrior ? priorRanks[id] : 0,
                            PriorTargetCoord = hasPrior ? priorTargets[id] : 0f,
                        };
                    }

                    OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, huds, entries);
                    for (int i = 0; i < count; i++)
                    {
                        if (entries[i].TargetId != 0)
                        {
                            priorRanks[entries[i].TargetId] = entries[i].AssignedOrderRank;
                            priorTargets[entries[i].TargetId] = entries[i].ResolvedPosition.y;
                        }
                    }

                    if (frame >= 25)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            Assert.AreEqual(prevY[i], entries[i].ResolvedPosition.y, 0.01f,
                                $"Multi-anonymous fuzz case {tc} failed to converge by frame {frame}: marker {i} moved {prevY[i]:F2} -> {entries[i].ResolvedPosition.y:F2}.");
                        }
                    }

                    for (int i = 0; i < count; i++)
                        prevY[i] = entries[i].ResolvedPosition.y;
                }
            }
        }

        [Test]
        public void ResolveCoEdgeLayout_FullEdgeCoveredByHud_MultipleMarkersPreserveSpacingAndLoneMarkerMinimizesPenetration()
        {
            // Regression R3-C2: when HUD covers 100% of an edge, multiple markers must keep full readable separation
            // instead of collapsing onto a single minimum-penetration point, while a lone marker minimizes penetration.
            var fullEdgeHud = new List<Rect>
            {
                new(0f, 0f, 160f / 1920f, 1f),
            };

            var multiEntries = new[]
            {
                new OffscreenEdgeLayoutEntry { TargetId = 1, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = -170f, EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f },
                new OffscreenEdgeLayoutEntry { TargetId = 2, SubmissionSequence = 1, FixedCoord = -926f, DesiredCoord = -50f, EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f },
                new OffscreenEdgeLayoutEntry { TargetId = 3, SubmissionSequence = 2, FixedCoord = -926f, DesiredCoord = 60f, EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f },
                new OffscreenEdgeLayoutEntry { TargetId = 4, SubmissionSequence = 3, FixedCoord = -926f, DesiredCoord = 170f, EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f },
            };

            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, fullEdgeHud, multiEntries);
            for (int i = 1; i < multiEntries.Length; i++)
            {
                float gap = multiEntries[i].ResolvedPosition.y - multiEntries[i - 1].ResolvedPosition.y;
                Assert.GreaterOrEqual(gap, 109.5f,
                    $"Full-edge HUD collapsed multiple Alerts (pair {i - 1}-{i} gap={gap:F2}px).");
            }

            // Lone marker with two overlapping HUD bands leaving a shallow seam at Y=0 must choose the shallowest point.
            var seamHuds = new List<Rect>
            {
                new(0f, 0f, 160f / 1920f, 0.51f),
                new(0f, 0.49f, 160f / 1920f, 0.51f),
            };
            var loneEntry = new[]
            {
                new OffscreenEdgeLayoutEntry { TargetId = 9, SubmissionSequence = 0, FixedCoord = -926f, DesiredCoord = -250f, EdgeMarginPx = 34f, SpacingPx = 110f, HudClearancePx = 26f, Weight = 10000f },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayout(OffscreenEdge.Left, Canvas16x9, null, seamHuds, loneEntry);
            Assert.LessOrEqual(Mathf.Abs(loneEntry[0].ResolvedPosition.y), 20f,
                $"Lone marker failed to pick shallowest seam penetration point (got Y={loneEntry[0].ResolvedPosition.y:F2}).");
        }

        [Test]
        public void ResolveCoEdgeLayoutWithFootprints_CornerAabbReleaseHysteresis_EliminatesSubPixelBoundaryJitter()
        {
            // Regression R3-I1: sub-pixel oscillation of a Right icon across the exact 44px AABB threshold
            // (Y = 414.27 <-> 414.29) must not cause Top icon to step-oscillate every frame.
            var theme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
            float iconOffset = theme.ResolveIconInwardOffsetPx(OffscreenMarkerKind.Guidance);
            float iconRadius = theme.IconSizePx * 0.5f;
            float arrowRadius = theme.ResolveArrowSize(OffscreenMarkerKind.Guidance) * 0.5f;
            float spacing = Mathf.Max(theme.GuidanceProjection.SeparationSpacingPx, 2f * Mathf.Max(arrowRadius, iconRadius) + 8f);
            float margin = theme.GuidanceProjection.EdgeMarginPx;
            float maxX = 960f - margin;
            float maxY = 540f - margin;

            bool hasPrior = false;
            int priorRank = 0;
            float priorTarget = 0f;
            float heldX = 0f;

            for (int frame = 0; frame < 60; frame++)
            {
                float rightY = (frame % 2 == 0) ? 414.27f : 414.29f;
                var rightObs = new List<OffscreenCornerObstacle>
                {
                    new(new Vector2(maxX, rightY), Vector2.left, spacing, arrowRadius, iconOffset, iconRadius),
                };
                var topEntries = new[]
                {
                    new OffscreenEdgeLayoutEntry
                    {
                        TargetId = 20,
                        SubmissionSequence = 0,
                        FixedCoord = maxY,
                        DesiredCoord = maxX - 1f,
                        EdgeMarginPx = margin,
                        SpacingPx = spacing,
                        HudClearancePx = Mathf.Max(34f, iconRadius + 3.5f),
                        ArrowRadiusPx = arrowRadius,
                        IconInwardOffsetPx = iconOffset,
                        IconRadiusPx = iconRadius,
                        Weight = 10f,
                        HasPriorSameEdge = hasPrior,
                        PriorOrderRank = priorRank,
                        PriorTargetCoord = priorTarget,
                    },
                };

                OffscreenMarkerProjector.ResolveCoEdgeLayoutWithFootprints(OffscreenEdge.Top, Canvas16x9, null, null, topEntries, rightObs);
                hasPrior = true;
                priorRank = topEntries[0].AssignedOrderRank;
                priorTarget = topEntries[0].ResolvedPosition.x;

                if (frame == 1)
                {
                    heldX = priorTarget;
                    Assert.Less(heldX, maxX - 20f, "Frame 1 crossing inside box threshold must yield clear of corner.");
                }
                else if (frame > 1)
                {
                    Assert.AreEqual(heldX, priorTarget, 0.001f,
                        $"Corner AABB boundary jittered on frame {frame} (X={priorTarget:F3} vs held {heldX:F3}).");
                }
            }

            // Once Right clears past the 16px release hysteresis band, Top cleanly releases back to desired corner.
            var clearRightObs = new List<OffscreenCornerObstacle>
            {
                new(new Vector2(maxX, 385f), Vector2.left, spacing, arrowRadius, iconOffset, iconRadius),
            };
            var releaseEntries = new[]
            {
                new OffscreenEdgeLayoutEntry
                {
                    TargetId = 20,
                    SubmissionSequence = 0,
                    FixedCoord = maxY,
                    DesiredCoord = maxX - 1f,
                    EdgeMarginPx = margin,
                    SpacingPx = spacing,
                    HudClearancePx = Mathf.Max(34f, iconRadius + 3.5f),
                    ArrowRadiusPx = arrowRadius,
                    IconInwardOffsetPx = iconOffset,
                    IconRadiusPx = iconRadius,
                    Weight = 10f,
                    HasPriorSameEdge = true,
                    PriorOrderRank = priorRank,
                    PriorTargetCoord = priorTarget,
                },
            };
            OffscreenMarkerProjector.ResolveCoEdgeLayoutWithFootprints(OffscreenEdge.Top, Canvas16x9, null, null, releaseEntries, clearRightObs);
            Assert.AreEqual(maxX - 1f, releaseEntries[0].ResolvedPosition.x, 0.05f,
                "Top marker did not release after Right cleared the 16px hysteresis band.");
        }

        [Test]
        public void TeammateKinds_HaveDistinctColorsAndSizes_AndStayOutOfEnemyAlertLane()
        {
            Assert.IsTrue(OffscreenMarkerProjector.IsTeammateKind(OffscreenMarkerKind.Teammate));
            Assert.IsTrue(OffscreenMarkerProjector.IsTeammateKind(OffscreenMarkerKind.TeammateDowned));
            Assert.IsFalse(OffscreenMarkerProjector.IsAlertKind(OffscreenMarkerKind.Teammate));
            Assert.IsFalse(OffscreenMarkerProjector.IsAlertKind(OffscreenMarkerKind.TeammateDowned));

            var scifi = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
            var clean = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.CleanMinimal);

            Assert.AreEqual(scifi.TeammateColor, scifi.ResolveColor(OffscreenMarkerKind.Teammate));
            Assert.AreEqual(scifi.TeammateDownedColor, scifi.ResolveColor(OffscreenMarkerKind.TeammateDowned));
            Assert.Greater(scifi.TeammateColor.b, scifi.TeammateColor.r, "Teammate default should be distinct cool cyan/blue.");
            Assert.Greater(scifi.TeammateDownedColor.r, scifi.TeammateDownedColor.g, "Downed teammate should be vivid red/coral.");
            Assert.Greater(scifi.ResolveArrowSize(OffscreenMarkerKind.TeammateDowned), scifi.ResolveArrowSize(OffscreenMarkerKind.Teammate));
            Assert.Greater(clean.ResolveArrowSize(OffscreenMarkerKind.TeammateDowned), clean.ResolveArrowSize(OffscreenMarkerKind.Teammate));
        }

        [Test]
        public void StandaloneOverlay_DoesNotInvokeSharedContributors_WhileRegisterAndUnregisterStaySafe()
        {
            int calls = 0;
            Action<OffscreenMarkerOverlay, Camera> contributor = (_, __) => calls++;
            OffscreenMarkerOverlay.RegisterSharedContributor(contributor);

            var camGo = new GameObject("OffscreenTestCam");
            var overlay = OffscreenMarkerOverlay.CreateStandalone();
            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.orthographic = true;
                cam.orthographicSize = 5f;
                cam.transform.position = new Vector3(0f, 0f, -10f);

                overlay.BeginFrame();
                overlay.EndFrameAndRender(cam);
                Assert.AreEqual(0, calls, "Standalone overlay must remain isolated from shared singleton contributors.");
            }
            finally
            {
                OffscreenMarkerOverlay.UnregisterSharedContributor(contributor);
                UnityEngine.Object.DestroyImmediate(overlay.gameObject);
                UnityEngine.Object.DestroyImmediate(camGo);
            }
        }
    }
}
