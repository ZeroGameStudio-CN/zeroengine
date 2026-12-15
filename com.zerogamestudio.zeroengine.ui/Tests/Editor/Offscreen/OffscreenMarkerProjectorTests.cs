using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.UI.Offscreen;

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
    }
}
