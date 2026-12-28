using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.UI.Offscreen
{
    /// <summary>
    /// Semantic visual category for a unified off-screen edge marker.
    /// Project-agnostic so any game can map doors, waypoints, neutral targets, and combat alerts
    /// onto one consistent projection, separation, and skinning pipeline.
    /// </summary>
    public enum OffscreenMarkerKind
    {
        Guidance = 0,
        Door = 1,
        EnemyIdle = 2,
        AlertParryable = 3,
        AlertUnparryable = 4,
        AlertRanged = 5,
        Teammate = 6,
        TeammateDowned = 7,
    }

    /// <summary>
    /// Built-in high-craft visual presets shipped with ZeroEngine.UI. Both presets share the sculpted
    /// swept twin-wing arrow language while projects can inject bespoke Sprites/Themes for custom art styles.
    /// </summary>
    public enum OffscreenMarkerPreset
    {
        /// <summary>Sculpted swept twin-wing arrow, frameless enlarged target icon with soft dark shadow backing, and scanline bezel alert glow.</summary>
        SciFiTactical = 0,
        /// <summary>Same sleek swept twin-wing arrow language with frameless target icon and velvety smooth bezel alert glow.</summary>
        CleanMinimal = 1,
    }

    /// <summary>
    /// Shader rendering style for flush screen-bezel directional alert arcs.
    /// </summary>
    public enum OffscreenEdgeGlowStyle
    {
        Smooth = 0,
        SciFiScanline = 1,
    }

    /// <summary>
    /// Projection origin strategy. Use <see cref="LegacyCenter"/> for top-down/3D games where the player sits
    /// near screen center, or <see cref="ReferenceRay"/> for 2D/2.5D side-scrollers where the ground plane sits
    /// below viewport center so same-floor targets point dead-horizontally left/right instead of downward.
    /// </summary>
    public enum OffscreenProjectionMode
    {
        LegacyCenter = 0,
        ReferenceRay = 1,
    }

    public enum OffscreenEdge
    {
        Left = 0,
        Right = 1,
        Bottom = 2,
        Top = 3,
    }

    /// <summary>
    /// Immutable per-frame marker submission passed to <see cref="OffscreenMarkerOverlay"/>.
    /// </summary>
    public readonly struct OffscreenMarkerRequest
    {
        public readonly int TargetId;
        public readonly Vector3 WorldPosition;
        public readonly OffscreenMarkerKind Kind;
        public readonly int Priority;
        public readonly float Alpha;
        public readonly Sprite Icon;
        public readonly float PulseAge;
        public readonly float ScaleMultiplier;
        public readonly bool IgnoreViewportOnScreenTest;
        public readonly float Urgency;
        public readonly float DistanceNormalized;
        public readonly Color? ColorOverride;

        public OffscreenMarkerRequest(
            int targetId,
            Vector3 worldPosition,
            OffscreenMarkerKind kind,
            int priority,
            float alpha = 1f,
            Sprite icon = null,
            float pulseAge = 0f,
            float scaleMultiplier = 1f,
            bool ignoreViewportOnScreenTest = false,
            float urgency = 0f,
            float distanceNormalized = -1f,
            Color? colorOverride = null)
        {
            TargetId = targetId;
            WorldPosition = worldPosition;
            Kind = kind;
            Priority = priority;
            Alpha = Mathf.Clamp01(alpha);
            Icon = icon;
            PulseAge = Mathf.Max(0f, pulseAge);
            ScaleMultiplier = Mathf.Clamp(scaleMultiplier, 0.5f, 2f);
            IgnoreViewportOnScreenTest = ignoreViewportOnScreenTest;
            Urgency = Mathf.Clamp01(urgency);
            DistanceNormalized = distanceNormalized < 0f ? -1f : Mathf.Clamp01(distanceNormalized);
            ColorOverride = colorOverride;
        }
    }

    [Serializable]
    public struct OffscreenProjectionSettings
    {
        public OffscreenProjectionMode ProjectionMode;

        /// <summary>
        /// Reference anchor in normalized viewport coordinates (0..1) when <see cref="ProjectionMode"/> is
        /// <see cref="OffscreenProjectionMode.ReferenceRay"/> (e.g. player chest/ground level at (0.5, 0.24)).
        /// </summary>
        public Vector2 ReferenceViewportPoint;

        /// <summary>
        /// Normalized viewport vertical tolerance around <see cref="ReferenceViewportPoint"/>.y within which
        /// left/right off-screen targets smoothly snap to horizontal (0 / 180 deg) so same-floor targets
        /// never aim downward into empty floor.
        /// </summary>
        [Range(0f, 0.2f)]
        public float HorizontalSnapHalfHeight;

        [Range(0f, 0.2f)]
        public float ViewportMargin;

        [Range(0f, 0.15f)]
        public float ScreenEntryFadeMargin;

        [Min(0f)]
        public float EdgeMarginPx;

        [Min(0f)]
        public float SeparationSpacingPx;

        [Range(1, 16)]
        public int MaxVisibleMarkers;

        public static OffscreenProjectionSettings DefaultGuidance => new()
        {
            ProjectionMode = OffscreenProjectionMode.LegacyCenter,
            ReferenceViewportPoint = new Vector2(0.5f, 0.5f),
            HorizontalSnapHalfHeight = 0f,
            ViewportMargin = 0.022f,
            ScreenEntryFadeMargin = 0.045f,
            EdgeMarginPx = 38f,
            SeparationSpacingPx = 62f,
            MaxVisibleMarkers = 8,
        };

        public static OffscreenProjectionSettings DefaultAlert => new()
        {
            ProjectionMode = OffscreenProjectionMode.LegacyCenter,
            ReferenceViewportPoint = new Vector2(0.5f, 0.5f),
            HorizontalSnapHalfHeight = 0f,
            ViewportMargin = 0.022f,
            ScreenEntryFadeMargin = 0.035f,
            EdgeMarginPx = 30f,
            SeparationSpacingPx = 104f,
            MaxVisibleMarkers = 6,
        };
    }

    /// <summary>
    /// Host-level projection and HUD safe-area configuration kept independent of visual theme/preset switching
    /// so swapping presets never resets side-scroller anchor heights or HUD exclusion rectangles.
    /// </summary>
    public sealed class OffscreenLayoutContext
    {
        public OffscreenProjectionMode ProjectionMode = OffscreenProjectionMode.LegacyCenter;
        public Vector2 ReferenceViewportPoint = new(0.5f, 0.5f);
        public float HorizontalSnapHalfHeight;
        public Rect SafeViewportRect = new(0f, 0f, 1f, 1f);
        public bool ConstrainEdgeGlowToSafeArea;
        public readonly List<Rect> ReservedViewportRects = new(4);

        public void Reset()
        {
            ProjectionMode = OffscreenProjectionMode.LegacyCenter;
            ReferenceViewportPoint = new Vector2(0.5f, 0.5f);
            HorizontalSnapHalfHeight = 0f;
            SafeViewportRect = new Rect(0f, 0f, 1f, 1f);
            ConstrainEdgeGlowToSafeArea = false;
            ReservedViewportRects.Clear();
        }
    }

    public readonly struct OffscreenProjectionResult
    {
        public readonly bool IsOffscreen;
        public readonly OffscreenEdge Edge;
        public readonly Vector2 CanvasPosition;
        public readonly float PointerAngleDegrees;
        public readonly Vector2 InwardNormal;
        public readonly float EdgeFade;
        public readonly Vector2 ViewportPoint;

        public OffscreenProjectionResult(
            bool isOffscreen,
            OffscreenEdge edge,
            Vector2 canvasPosition,
            float pointerAngleDegrees,
            Vector2 inwardNormal,
            float edgeFade,
            Vector2 viewportPoint)
        {
            IsOffscreen = isOffscreen;
            Edge = edge;
            CanvasPosition = canvasPosition;
            PointerAngleDegrees = pointerAngleDegrees;
            InwardNormal = inwardNormal;
            EdgeFade = edgeFade;
            ViewportPoint = viewportPoint;
        }
    }

    /// <summary>
    /// Per-marker layout descriptor used by <see cref="OffscreenMarkerProjector.ResolveCoEdgeLayout"/>.
    /// Caller populates input fields; the solver writes resolved position, stable rank, and convex HUD-free bounds.
    /// </summary>
    public struct OffscreenEdgeLayoutEntry
    {
        public int TargetId;
        public int SubmissionSequence;
        public float FixedCoord;
        public float DesiredCoord;
        public float EdgeMarginPx;
        public float SpacingPx;
        public float HudClearancePx;
        public float HudInwardClearancePx;
        public float HudOutwardClearancePx;
        public float ArrowRadiusPx;
        public float IconInwardOffsetPx;
        public float IconRadiusPx;
        public float Weight;
        public bool HasPriorSameEdge;
        public int PriorOrderRank;
        public float PriorTargetCoord;

        public Vector2 ResolvedPosition;
        public int AssignedOrderRank;
        public float SegmentMinCoord;
        public float SegmentMaxCoord;
    }

    /// <summary>
    /// Full geometric footprint of a marker already resolved on a perpendicular edge,
    /// used to prevent arrow-arrow, icon-icon, and arrow-icon corner overlaps across edges.
    /// </summary>
    public readonly struct OffscreenCornerObstacle
    {
        public readonly Vector2 Position;
        public readonly Vector2 InwardNormal;
        public readonly float SpacingPx;
        public readonly float ArrowRadiusPx;
        public readonly float IconInwardOffsetPx;
        public readonly float IconRadiusPx;

        public OffscreenCornerObstacle(
            Vector2 position,
            Vector2 inwardNormal,
            float spacingPx,
            float arrowRadiusPx = 0f,
            float iconInwardOffsetPx = 0f,
            float iconRadiusPx = 0f)
        {
            Position = position;
            InwardNormal = inwardNormal;
            SpacingPx = spacingPx;
            ArrowRadiusPx = arrowRadiusPx;
            IconInwardOffsetPx = iconInwardOffsetPx;
            IconRadiusPx = iconRadiusPx;
        }
    }

    /// <summary>
    /// Pure, deterministic, scene-free aspect-corrected projection, HUD exclusion, order-preserving edge layout,
    /// and local additive-glow attenuation math for off-screen HUD markers.
    /// </summary>
    public static class OffscreenMarkerProjector
    {
        private const float CornerEdgeHysteresisDegrees = 3.0f;
        private const float CornerPositionHysteresisPx = 48.0f;
        private const float SeparationExactFitEpsilon = 0.02f;
        private const float HudBoundaryEpsilonPx = 0.001f;
        private const float OrderTieEpsilonPx = 1.0f;
        private const float OrderSwapHysteresisRatio = 1.25f;
        private const float SegmentSwitchHysteresisRatio = 0.25f;
        private const float IconCornerGapPx = 6.0f;
        private const float CornerBoxReleaseHysteresisPx = 16.0f;
        private const double CompressionPenaltyFactor = 1000.0;

        private sealed class LayoutScratchBuffers
        {
            public float[] EntryMin;
            public float[] EntryMax;
            public float[] Desired;
            public float[] DesiredDown;
            public float[] DesiredUp;
            public float[] Weight;
            public float[] Spacing;
            public float[] SegL;
            public float[] SegU;
            public float[] YBest;
            public float[] PavaNomGap;
            public float[] PavaGap;
            public float[] PavaOffset;
            public float[] PavaLb;
            public float[] PavaUb;
            public float[] Reach;
            public float[] RightMinU;
            public float[] WorkL;
            public float[] WorkU;
            public float[] YWork;
            public float[] YTrial;
            public int[] Order;
            public int[] CandOrder;
            public int[] BestOrder;
            public int[] Newcomers;
            public int[] EntryFreeOffset;
            public int[] EntryFreeCount;
            public int[] FreeOffset;
            public int[] FreeCount;
            public int[] CurSeg;
            public int[] PriorOrigSeg;
            public int[] CandPriorSeg;
            public int[] CandSeg;
            public int[] BestCandSeg;
            public int[] TrialSeg;
            public int[] BestLocalSeg;
            public bool[] HasPrior;
            public AxisInterval[] BlockedRaw;
            public AxisInterval[] Blocked;
            public AxisInterval[] AllFree;
            public AxisInterval[] SeparateForbidden;
            public PavaBlock[] PavaBlocks;
        }

        [ThreadStatic] private static LayoutScratchBuffers threadScratch;

        private static LayoutScratchBuffers GetThreadScratch() => threadScratch ??= new LayoutScratchBuffers();

        private struct AxisInterval
        {
            public float Min;
            public float Max;
        }

        private struct PavaBlock
        {
            public int Start;
            public int End;
            public double SumWeight;
            public double SumWeightedTarget;
            public double Value;
        }

        private struct OverflowChoice
        {
            public bool Valid;
            public float Coord;
            public float MinSqrDist;
            public float DesiredDist;
        }

        public static bool IsAlertKind(OffscreenMarkerKind kind)
            => kind == OffscreenMarkerKind.AlertParryable
               || kind == OffscreenMarkerKind.AlertUnparryable
               || kind == OffscreenMarkerKind.AlertRanged;

        public static bool IsTeammateKind(OffscreenMarkerKind kind)
            => kind == OffscreenMarkerKind.Teammate
               || kind == OffscreenMarkerKind.TeammateDowned;

        internal static void ComputeEdgeBounds(
            Vector2 canvasSize,
            float edgeMarginPx,
            Rect? safeViewportRect,
            out float safeW,
            out float safeH,
            out float minX,
            out float maxX,
            out float minY,
            out float maxY)
        {
            safeW = Mathf.Max(128f, canvasSize.x);
            safeH = Mathf.Max(128f, canvasSize.y);
            float halfW = safeW * 0.5f;
            float halfH = safeH * 0.5f;
            float margin = Mathf.Clamp(edgeMarginPx, 8f, Mathf.Min(halfW, halfH) * 0.45f);

            Rect safeVp = safeViewportRect ?? new Rect(0f, 0f, 1f, 1f);
            float clampedXMin = Mathf.Clamp01(safeVp.xMin);
            float clampedXMax = Mathf.Clamp01(safeVp.xMax);
            float clampedYMin = Mathf.Clamp01(safeVp.yMin);
            float clampedYMax = Mathf.Clamp01(safeVp.yMax);
            minX = (clampedXMin - 0.5f) * safeW + margin;
            maxX = (clampedXMax - 0.5f) * safeW - margin;
            minY = (clampedYMin - 0.5f) * safeH + margin;
            maxY = (clampedYMax - 0.5f) * safeH - margin;
            if (maxX <= minX + 16f) { minX = -halfW + margin; maxX = halfW - margin; }
            if (maxY <= minY + 16f) { minY = -halfH + margin; maxY = halfH - margin; }
        }

        /// <summary>
        /// Projects a camera viewport point onto the aspect-exact clamped canvas border.
        /// Visibility uses raw viewport bounds; ray direction &amp; pointer angle convert to canvas-pixel units
        /// so widescreen 16:9 / 21:9 aspect ratios never exaggerate vertical tilt.
        /// </summary>
        public static bool TryProject(
            Vector2 viewportPoint,
            bool isBehindCamera,
            Vector2 canvasSize,
            in OffscreenProjectionSettings settings,
            out OffscreenProjectionResult result,
            bool ignoreOnScreenCheck = false,
            Rect? safeViewportRect = null)
        {
            return TryProjectCore(
                viewportPoint,
                isBehindCamera,
                canvasSize,
                in settings,
                out result,
                ignoreOnScreenCheck,
                safeViewportRect,
                hasPreviousEdge: false,
                previousEdge: OffscreenEdge.Right);
        }

        internal static bool TryProjectCore(
            Vector2 viewportPoint,
            bool isBehindCamera,
            Vector2 canvasSize,
            in OffscreenProjectionSettings settings,
            out OffscreenProjectionResult result,
            bool ignoreOnScreenCheck,
            Rect? safeViewportRect,
            bool hasPreviousEdge,
            OffscreenEdge previousEdge)
        {
            if (!IsFinite(viewportPoint.x) || !IsFinite(viewportPoint.y)
                || !IsFinite(canvasSize.x) || !IsFinite(canvasSize.y))
            {
                result = default;
                return false;
            }

            float vpMargin = Mathf.Clamp(settings.ViewportMargin, 0f, 0.25f);
            float fadeBand = Mathf.Max(0f, settings.ScreenEntryFadeMargin);

            Vector2 vp = viewportPoint;
            if (isBehindCamera)
            {
                vp.x = 1f - vp.x;
                vp.y = 1f - vp.y;
                if (Mathf.Abs(vp.x - 0.5f) < 0.0001f && Mathf.Abs(vp.y - 0.5f) < 0.0001f)
                    vp = new Vector2(0.5f, -0.5f);
            }

            // 1) Visibility strictly checks raw viewport bounds so on-screen/off-screen handoff stays exact.
            float outX = Mathf.Abs(vp.x - 0.5f) - (0.5f - vpMargin);
            float outY = Mathf.Abs(vp.y - 0.5f) - (0.5f - vpMargin);
            float outsideDistance = Mathf.Max(outX, outY);

            bool onScreen = !isBehindCamera && outsideDistance <= 0f;
            if (onScreen && !ignoreOnScreenCheck)
            {
                result = default;
                return false;
            }

            ComputeEdgeBounds(
                canvasSize,
                settings.EdgeMarginPx,
                safeViewportRect,
                out float safeW,
                out float safeH,
                out float minX,
                out float maxX,
                out float minY,
                out float maxY);

            // 2) Reference anchor: behind-camera targets always reflect around optical center (0.5, 0.5);
            //    ReferenceRay mode anchors rays at the host's configured reference height (e.g. player floor/chest).
            bool useReference = settings.ProjectionMode == OffscreenProjectionMode.ReferenceRay && !isBehindCamera;
            Vector2 refVp = useReference
                ? new Vector2(
                    Mathf.Clamp(settings.ReferenceViewportPoint.x, 0.08f, 0.92f),
                    Mathf.Clamp(settings.ReferenceViewportPoint.y, 0.08f, 0.92f))
                : new Vector2(0.5f, 0.5f);

            float rawDyVp = vp.y - refVp.y;
            float dxVp = vp.x - refVp.x;

            // 3) Smooth horizontal snap band for side-scrollers. Uses a C1 horizontal blend inside vpMargin
            //    so ignoreOnScreenCheck fade-outs never suffer a hard vertical discontinuity at vpMargin.
            float effectiveDyVp = rawDyVp;
            float snapBand = useReference ? Mathf.Clamp(settings.HorizontalSnapHalfHeight, 0f, 0.25f) : 0f;
            if (snapBand > 0.0001f)
            {
                float absDxCenter = Mathf.Abs(vp.x - 0.5f);
                float edgeHalf = Mathf.Max(0.05f, 0.5f - vpMargin);
                float innerBlendWidth = Mathf.Clamp(vpMargin * 2f, 0.04f, 0.10f);
                float horizT = Mathf.Clamp01((absDxCenter - (edgeHalf - innerBlendWidth)) / innerBlendWidth);
                float horizBlend = horizT * horizT * (3f - 2f * horizT);

                if (horizBlend > 0.0001f)
                {
                    float absDy = Mathf.Abs(rawDyVp);
                    float snappedDy;
                    if (absDy <= snapBand)
                    {
                        snappedDy = 0f;
                    }
                    else
                    {
                        float ramp = Mathf.Clamp01((absDy - snapBand) / Mathf.Max(0.001f, snapBand * 1.2f));
                        float smoothRamp = ramp * ramp * (3f - 2f * ramp);
                        snappedDy = rawDyVp * smoothRamp;
                    }

                    effectiveDyVp = Mathf.Lerp(rawDyVp, snappedDy, horizBlend);
                }
            }

            // 4) Aspect-exact direction in canvas pixels + asymmetric ray-box intersection from origin O.
            Vector2 origin = new Vector2((refVp.x - 0.5f) * safeW, (refVp.y - 0.5f) * safeH);
            origin.x = Mathf.Clamp(origin.x, minX + 1f, maxX - 1f);
            origin.y = Mathf.Clamp(origin.y, minY + 1f, maxY - 1f);

            Vector2 dir = new Vector2(dxVp * safeW, effectiveDyVp * safeH);
            if (dir.sqrMagnitude < 1e-4f)
                dir = new Vector2(1f, 0f);

            float tRight = dir.x > 1e-4f ? (maxX - origin.x) / dir.x : float.PositiveInfinity;
            float tLeft = dir.x < -1e-4f ? (minX - origin.x) / dir.x : float.PositiveInfinity;
            float tTop = dir.y > 1e-4f ? (maxY - origin.y) / dir.y : float.PositiveInfinity;
            float tBottom = dir.y < -1e-4f ? (minY - origin.y) / dir.y : float.PositiveInfinity;

            float tBest = tRight;
            OffscreenEdge edge = OffscreenEdge.Right;
            if (tLeft < tBest) { tBest = tLeft; edge = OffscreenEdge.Left; }
            if (tTop < tBest) { tBest = tTop; edge = OffscreenEdge.Top; }
            if (tBottom < tBest) { tBest = tBottom; edge = OffscreenEdge.Bottom; }

            float angleDeg = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;

            // Corner hysteresis: stay on the prior perpendicular edge only when BOTH angular offset from the
            // corner diagonal (<= 3 deg) AND spatial separation between the two edge points (<= 48 px) are small.
            // This eliminates corner flapping near tight safeViewportRect bounds while capping any release jump.
            if (hasPreviousEdge && previousEdge != edge)
            {
                bool edgeVertical = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;
                bool prevVertical = previousEdge == OffscreenEdge.Left || previousEdge == OffscreenEdge.Right;
                if (edgeVertical != prevVertical)
                {
                    float tPrev = previousEdge switch
                    {
                        OffscreenEdge.Right => tRight,
                        OffscreenEdge.Left => tLeft,
                        OffscreenEdge.Top => tTop,
                        _ => tBottom,
                    };
                    if (!float.IsPositiveInfinity(tPrev))
                    {
                        OffscreenEdge horizEdge = edgeVertical ? edge : previousEdge;
                        OffscreenEdge vertEdge = edgeVertical ? previousEdge : edge;
                        float cornerX = horizEdge == OffscreenEdge.Right ? maxX : minX;
                        float cornerY = vertEdge == OffscreenEdge.Top ? maxY : minY;
                        float cornerAngle = Mathf.Atan2(cornerY - origin.y, cornerX - origin.x) * Mathf.Rad2Deg;
                        if (Mathf.Abs(Mathf.DeltaAngle(angleDeg, cornerAngle)) <= CornerEdgeHysteresisDegrees)
                        {
                            Vector2 bestPos = ClampAndSnapToEdge(origin + dir * tBest, edge, minX, maxX, minY, maxY);
                            Vector2 prevPos = ClampAndSnapToEdge(origin + dir * tPrev, previousEdge, minX, maxX, minY, maxY);
                            if ((bestPos - prevPos).sqrMagnitude <= CornerPositionHysteresisPx * CornerPositionHysteresisPx)
                            {
                                tBest = tPrev;
                                edge = previousEdge;
                            }
                        }
                    }
                }
            }

            Vector2 pos = ClampAndSnapToEdge(origin + dir * tBest, edge, minX, maxX, minY, maxY);

            Vector2 inward = edge switch
            {
                OffscreenEdge.Left => Vector2.right,
                OffscreenEdge.Right => Vector2.left,
                OffscreenEdge.Bottom => Vector2.up,
                _ => Vector2.down,
            };

            float edgeFade = 1f;
            if (!isBehindCamera && !ignoreOnScreenCheck && fadeBand > 0.0001f)
            {
                edgeFade = Mathf.Clamp01(outsideDistance / fadeBand);
                edgeFade = edgeFade * edgeFade * (3f - 2f * edgeFade);
            }

            result = new OffscreenProjectionResult(true, edge, pos, angleDeg, inward, edgeFade, vp);
            return true;
        }

        /// <summary>
        /// Shifts a clamped marker along its active edge to avoid host-declared HUD reserved regions
        /// (such as bottom-left portrait/HP bars or top-left counters) without altering the true target direction angle.
        /// </summary>
        public static Vector2 AvoidReservedViewportRects(
            Vector2 position,
            OffscreenEdge edge,
            Vector2 canvasSize,
            float edgeMarginPx,
            float clearancePx,
            IReadOnlyList<Rect> reservedViewportRects)
        {
            return AvoidReservedViewportRectsInBounds(
                position,
                edge,
                canvasSize,
                edgeMarginPx,
                clearancePx,
                reservedViewportRects,
                safeViewportRect: null);
        }

        internal static Vector2 AvoidReservedViewportRectsInBounds(
            Vector2 position,
            OffscreenEdge edge,
            Vector2 canvasSize,
            float edgeMarginPx,
            float clearancePx,
            IReadOnlyList<Rect> reservedViewportRects,
            Rect? safeViewportRect)
        {
            if (reservedViewportRects == null || reservedViewportRects.Count == 0)
                return position;

            ComputeEdgeBounds(
                canvasSize,
                edgeMarginPx,
                safeViewportRect,
                out float safeW,
                out float safeH,
                out float minX,
                out float maxX,
                out float minY,
                out float maxY);
            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;

            Vector2 current = position;
            for (int i = 0; i < reservedViewportRects.Count; i++)
            {
                Rect vpRect = reservedViewportRects[i];
                float rMinX = (vpRect.xMin - 0.5f) * safeW - clearancePx;
                float rMaxX = (vpRect.xMax - 0.5f) * safeW + clearancePx;
                float rMinY = (vpRect.yMin - 0.5f) * safeH - clearancePx;
                float rMaxY = (vpRect.yMax - 0.5f) * safeH + clearancePx;

                if (current.x < rMinX - HudBoundaryEpsilonPx
                    || current.x > rMaxX + HudBoundaryEpsilonPx
                    || current.y < rMinY - HudBoundaryEpsilonPx
                    || current.y > rMaxY + HudBoundaryEpsilonPx)
                    continue;

                if (verticalEdge)
                {
                    float pushUp = Mathf.Clamp(rMaxY, minY, maxY);
                    float pushDown = Mathf.Clamp(rMinY, minY, maxY);
                    bool canUp = pushUp >= rMaxY - 0.5f;
                    bool canDown = pushDown <= rMinY + 0.5f;
                    if (canUp && (!canDown || Mathf.Abs(pushUp - current.y) <= Mathf.Abs(pushDown - current.y)))
                        current.y = pushUp;
                    else if (canDown)
                        current.y = pushDown;
                }
                else
                {
                    float pushRight = Mathf.Clamp(rMaxX, minX, maxX);
                    float pushLeft = Mathf.Clamp(rMinX, minX, maxX);
                    bool canRight = pushRight >= rMaxX - 0.5f;
                    bool canLeft = pushLeft <= rMinX + 0.5f;
                    if (canRight && (!canLeft || Mathf.Abs(pushRight - current.x) <= Mathf.Abs(pushLeft - current.x)))
                        current.x = pushRight;
                    else if (canLeft)
                        current.x = pushLeft;
                }
            }

            return current;
        }

        /// <summary>
        /// Deterministically separates a single marker from already-placed markers along the active clamped edge
        /// without entering host-reserved HUD exclusion rectangles.
        /// </summary>
        public static Vector2 SeparateAlongEdge(
            Vector2 position,
            OffscreenEdge edge,
            Vector2 canvasSize,
            float edgeMarginPx,
            float spacingPx,
            IReadOnlyList<Vector2> existingPositions,
            IReadOnlyList<Rect> reservedViewportRects = null,
            float reservedClearancePx = 22f)
        {
            if (existingPositions == null || existingPositions.Count == 0
                || float.IsNaN(spacingPx) || float.IsInfinity(spacingPx) || spacingPx <= 1f)
            {
                return position;
            }

            float effectiveSpacing = Mathf.Max(0f, spacingPx - SeparationExactFitEpsilon);
            if (!HasOverlap(position, existingPositions, effectiveSpacing * effectiveSpacing))
                return position;

            ComputeEdgeBounds(
                canvasSize,
                edgeMarginPx,
                safeViewportRect: null,
                out float safeW,
                out float safeH,
                out float minX,
                out float maxX,
                out float minY,
                out float maxY);

            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;
            float minCoord = verticalEdge ? minY : minX;
            float maxCoord = verticalEdge ? maxY : maxX;
            float fixedCoord = verticalEdge ? position.x : position.y;
            float desiredCoord = Mathf.Clamp(verticalEdge ? position.y : position.x, minCoord, maxCoord);

            int reservedCount = reservedViewportRects != null ? reservedViewportRects.Count : 0;
            int capacity = existingPositions.Count + reservedCount;
            Span<AxisInterval> forbidden = capacity <= 128
                ? stackalloc AxisInterval[128]
                : EnsureThreadStaticBuffer(ref GetThreadScratch().SeparateForbidden, capacity);
            int forbiddenCount = 0;

            for (int i = 0; i < existingPositions.Count; i++)
            {
                Vector2 existing = existingPositions[i];
                float exFixed = verticalEdge ? existing.x : existing.y;
                float exAxis = verticalEdge ? existing.y : existing.x;
                float perpDist = Mathf.Abs(fixedCoord - exFixed);
                if (perpDist >= spacingPx) continue;

                float halfSpan = perpDist <= 1e-4f
                    ? spacingPx
                    : Mathf.Sqrt(Mathf.Max(0f, spacingPx * spacingPx - perpDist * perpDist));
                forbidden[forbiddenCount++] = new AxisInterval { Min = exAxis - halfSpan, Max = exAxis + halfSpan };
            }

            AppendReservedAxisIntervals(forbidden, ref forbiddenCount, verticalEdge, fixedCoord, safeW, safeH, reservedViewportRects, reservedClearancePx);
            SortAndMergeIntervals(forbidden, ref forbiddenCount, SeparationExactFitEpsilon);

            bool hasBest = false;
            float bestCoord = desiredCoord;
            float bestDist = float.PositiveInfinity;

            float cursor = minCoord;
            for (int i = 0; i <= forbiddenCount; i++)
            {
                float gapEnd = i < forbiddenCount ? Mathf.Min(maxCoord, forbidden[i].Min) : maxCoord;
                if (cursor <= gapEnd + SeparationExactFitEpsilon
                    && gapEnd >= minCoord - SeparationExactFitEpsilon
                    && cursor <= maxCoord + SeparationExactFitEpsilon)
                {
                    float freeMin, freeMax;
                    if (cursor > gapEnd)
                    {
                        float mid = Mathf.Clamp(0.5f * (cursor + gapEnd), minCoord, maxCoord);
                        freeMin = mid;
                        freeMax = mid;
                    }
                    else
                    {
                        freeMin = Mathf.Clamp(cursor, minCoord, maxCoord);
                        freeMax = Mathf.Clamp(gapEnd, minCoord, maxCoord);
                    }

                    float cand = Mathf.Clamp(desiredCoord, freeMin, freeMax);
                    float dist = Mathf.Abs(cand - desiredCoord);
                    bool better = !hasBest
                        || (Mathf.Abs(dist - bestDist) > 0.5f ? dist < bestDist : (cand > desiredCoord && bestCoord <= desiredCoord));
                    if (better)
                    {
                        hasBest = true;
                        bestCoord = cand;
                        bestDist = dist;
                    }
                }

                if (i < forbiddenCount && forbidden[i].Max > cursor)
                    cursor = forbidden[i].Max;
            }

            if (hasBest)
                return verticalEdge ? new Vector2(fixedCoord, bestCoord) : new Vector2(bestCoord, fixedCoord);

            return ResolveOverflowPosition(position, verticalEdge, fixedCoord, desiredCoord, minCoord, maxCoord, safeW, safeH, existingPositions, reservedViewportRects, reservedClearancePx);
        }

        /// <summary>
        /// Jointly resolves all markers sharing one screen edge via sticky spatial ordering, feasibility-preserving
        /// newcomer insertion, feasibility-gated hysteresis elevation swaps, directional per-marker HUD-free interval
        /// partitioning with shifted-target anti-oscillation hysteresis, and KKT-exact varying-bound weighted
        /// isotonic regression (PAVA) with local span overflow compression.
        /// Guarantees fixed-point convergence under static inputs (including mixed persistent and anonymous
        /// <c>TargetId == 0</c> markers), 1-Lipschitz continuity within a fixed order/segment partition, HUD/safe-area
        /// avoidance (using minimum-penetration fallback for a lone fully covered marker, full-edge readable spread
        /// when multiple markers share a 100%-HUD-covered edge, and proportional compression when markers exceed
        /// available edge span), and zero steady-state heap allocations.
        /// </summary>
        public static void ResolveCoEdgeLayout(
            OffscreenEdge edge,
            Vector2 canvasSize,
            Rect? safeViewportRect,
            IReadOnlyList<Rect> reservedViewportRects,
            Span<OffscreenEdgeLayoutEntry> entries,
            IReadOnlyList<Vector2> cornerObstacles = null)
        {
            ResolveCoEdgeLayoutCore(
                edge,
                canvasSize,
                safeViewportRect,
                reservedViewportRects,
                entries,
                pointObstacles: cornerObstacles,
                footprintObstacles: null);
        }

        /// <summary>
        /// Full-footprint variant of <see cref="ResolveCoEdgeLayout"/> accepting perpendicular-edge marker footprints
        /// (<see cref="OffscreenCornerObstacle"/>) so both arrows and axis-aligned inward-offset icons maintain clean
        /// clearance at screen corners without introducing overload ambiguity for existing callers.
        /// </summary>
        public static void ResolveCoEdgeLayoutWithFootprints(
            OffscreenEdge edge,
            Vector2 canvasSize,
            Rect? safeViewportRect,
            IReadOnlyList<Rect> reservedViewportRects,
            Span<OffscreenEdgeLayoutEntry> entries,
            IReadOnlyList<OffscreenCornerObstacle> cornerObstacles = null)
        {
            ResolveCoEdgeLayoutCore(
                edge,
                canvasSize,
                safeViewportRect,
                reservedViewportRects,
                entries,
                pointObstacles: null,
                footprintObstacles: cornerObstacles);
        }

        internal static void ApplyCornerObstacleYield(
            OffscreenEdge edge,
            float fixedCoord,
            float entrySpacingPx,
            float entryArrowRadiusPx,
            float entryIconInwardOffsetPx,
            float entryIconRadiusPx,
            float midC,
            IReadOnlyList<OffscreenCornerObstacle> obstacles,
            ref float lo,
            ref float hi,
            bool hasPriorSameEdge = false,
            float priorTargetCoord = 0f)
        {
            ApplyCornerObstacleYieldWithMasks(
                edge,
                fixedCoord,
                entrySpacingPx,
                entryArrowRadiusPx,
                entryIconInwardOffsetPx,
                entryIconRadiusPx,
                midC,
                obstacles,
                ref lo,
                ref hi,
                out _,
                out _,
                hasPriorSameEdge,
                priorTargetCoord);
        }

        internal static void ApplyCornerObstacleYieldWithMasks(
            OffscreenEdge edge,
            float fixedCoord,
            float entrySpacingPx,
            float entryArrowRadiusPx,
            float entryIconInwardOffsetPx,
            float entryIconRadiusPx,
            float midC,
            IReadOnlyList<OffscreenCornerObstacle> obstacles,
            ref float lo,
            ref float hi,
            out uint lowTouchMask,
            out uint highTouchMask,
            bool hasPriorSameEdge = false,
            float priorTargetCoord = 0f)
        {
            lowTouchMask = 0u;
            highTouchMask = 0u;
            if (obstacles == null || obstacles.Count == 0)
                return;

            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;
            float inwardSign = (edge == OffscreenEdge.Left || edge == OffscreenEdge.Bottom) ? 1f : -1f;
            float spacing = Mathf.Max(1f, entrySpacingPx);
            bool entryHasIcon = entryIconRadiusPx > 0.01f && entryIconInwardOffsetPx > 0.01f;
            float entryIconFixed = fixedCoord + inwardSign * entryIconInwardOffsetPx;
            float origLo = lo;
            float origHi = hi;

            for (int c = 0; c < obstacles.Count; c++)
            {
                float candLo = origLo;
                float candHi = origHi;

                OffscreenCornerObstacle obs = obstacles[c];
                float obsArrowAxis = verticalEdge ? obs.Position.y : obs.Position.x;
                bool pushLow = obsArrowAxis <= midC;

                float pairSpacing = obs.SpacingPx > 0.01f
                    ? 0.5f * (spacing + obs.SpacingPx)
                    : spacing;
                TightenAxisForCircleObstacle(fixedCoord, obs.Position, pairSpacing, verticalEdge, pushLow, ref candLo, ref candHi);

                bool obsHasIcon = obs.IconRadiusPx > 0.01f && obs.IconInwardOffsetPx > 0.01f;
                Vector2 obsIconPos = obsHasIcon ? obs.Position + obs.InwardNormal * obs.IconInwardOffsetPx : obs.Position;

                // UGUI icons are non-rotated axis-aligned squares; enforce exact AABB box clearance with 1-way
                // self-locking release hysteresis so opaque square icons and scaled/popping arrows never overlap
                // at corners and sub-pixel movement across the exact box boundary never induces step-jitter.
                if (entryHasIcon && obsHasIcon)
                {
                    float iconPairClearance = entryIconRadiusPx + obs.IconRadiusPx + IconCornerGapPx;
                    TightenAxisForBoxObstacle(
                        entryIconFixed, obsIconPos, iconPairClearance, verticalEdge, pushLow,
                        hasPriorSameEdge, priorTargetCoord, ref candLo, ref candHi);
                }

                if (entryHasIcon && obs.ArrowRadiusPx > 0.01f)
                {
                    float iconArrowClearance = entryIconRadiusPx + obs.ArrowRadiusPx + IconCornerGapPx;
                    TightenAxisForBoxObstacle(
                        entryIconFixed, obs.Position, iconArrowClearance, verticalEdge, pushLow,
                        hasPriorSameEdge, priorTargetCoord, ref candLo, ref candHi);
                }

                if (entryArrowRadiusPx > 0.01f && obsHasIcon)
                {
                    float arrowIconClearance = entryArrowRadiusPx + obs.IconRadiusPx + IconCornerGapPx;
                    TightenAxisForBoxObstacle(
                        fixedCoord, obsIconPos, arrowIconClearance, verticalEdge, pushLow,
                        hasPriorSameEdge, priorTargetCoord, ref candLo, ref candHi);
                }

                // Order-independent tightest-bound attribution: only the obstacle(s) realizing the active
                // tightened bound are blamed (strictly tighter replaces the mask; exact ties union).
                if (candLo > origLo + 1e-5f)
                {
                    if (candLo > lo + 1e-5f)
                    {
                        lo = candLo;
                        lowTouchMask = c < 32 ? (1u << c) : 0u;
                    }
                    else if (candLo >= lo - 1e-5f && c < 32)
                    {
                        lowTouchMask |= 1u << c;
                    }
                }

                if (candHi < origHi - 1e-5f)
                {
                    if (candHi < hi - 1e-5f)
                    {
                        hi = candHi;
                        highTouchMask = c < 32 ? (1u << c) : 0u;
                    }
                    else if (candHi <= hi + 1e-5f && c < 32)
                    {
                        highTouchMask |= 1u << c;
                    }
                }
            }
        }

        private static void TightenAxisForBoxObstacle(
            float bodyFixed,
            Vector2 obsPoint,
            float requiredClearance,
            bool verticalEdge,
            bool pushLow,
            bool hasPriorSameEdge,
            float priorTargetCoord,
            ref float lo,
            ref float hi)
        {
            float obsFixed = verticalEdge ? obsPoint.x : obsPoint.y;
            float obsAxis = verticalEdge ? obsPoint.y : obsPoint.x;
            float perp = Mathf.Abs(bodyFixed - obsFixed);
            if (perp >= requiredClearance)
            {
                if (!hasPriorSameEdge || perp >= requiredClearance + CornerBoxReleaseHysteresisPx)
                    return;

                bool alreadyYielded = pushLow
                    ? priorTargetCoord >= obsAxis + requiredClearance - 1.0f
                    : priorTargetCoord <= obsAxis - requiredClearance + 1.0f;
                if (!alreadyYielded)
                    return;
            }

            if (pushLow)
                lo = Mathf.Max(lo, obsAxis + requiredClearance);
            else
                hi = Mathf.Min(hi, obsAxis - requiredClearance);
        }

        private static void TightenAxisForCircleObstacle(
            float bodyFixed,
            Vector2 obsPoint,
            float requiredClearance,
            bool verticalEdge,
            bool pushLow,
            ref float lo,
            ref float hi)
        {
            float obsFixed = verticalEdge ? obsPoint.x : obsPoint.y;
            float obsAxis = verticalEdge ? obsPoint.y : obsPoint.x;
            float perp = Mathf.Abs(bodyFixed - obsFixed);
            if (perp >= requiredClearance)
                return;

            float halfSpan = Mathf.Sqrt(Mathf.Max(0f, requiredClearance * requiredClearance - perp * perp));
            if (pushLow)
                lo = Mathf.Max(lo, obsAxis + halfSpan);
            else
                hi = Mathf.Min(hi, obsAxis - halfSpan);
        }

        private static void ResolveCoEdgeLayoutCore(
            OffscreenEdge edge,
            Vector2 canvasSize,
            Rect? safeViewportRect,
            IReadOnlyList<Rect> reservedViewportRects,
            Span<OffscreenEdgeLayoutEntry> entries,
            IReadOnlyList<Vector2> pointObstacles,
            IReadOnlyList<OffscreenCornerObstacle> footprintObstacles)
        {
            int count = entries.Length;
            if (count == 0) return;

            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;
            bool positiveInward = edge == OffscreenEdge.Left || edge == OffscreenEdge.Bottom;
            LayoutScratchBuffers scratch = count > 32 ? GetThreadScratch() : null;

            // 1) Compute per-entry clamped axis bounds honoring safeViewportRect, EdgeMarginPx, and corner obstacles.
            Span<float> entryMin = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.EntryMin, count);
            Span<float> entryMax = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.EntryMax, count);
            float safeW = Mathf.Max(128f, canvasSize.x);
            float safeH = Mathf.Max(128f, canvasSize.y);

            for (int i = 0; i < count; i++)
            {
                ComputeEdgeBounds(
                    canvasSize,
                    entries[i].EdgeMarginPx,
                    safeViewportRect,
                    out _,
                    out _,
                    out float minX,
                    out float maxX,
                    out float minY,
                    out float maxY);

                float lo = verticalEdge ? minY : minX;
                float hi = verticalEdge ? maxY : maxX;
                float midC = 0.5f * (lo + hi);

                // Corner yield against markers already resolved on perpendicular edges (e.g. Top/Bottom yield to Left/Right).
                if (footprintObstacles != null && footprintObstacles.Count > 0)
                {
                    ApplyCornerObstacleYield(
                        edge,
                        entries[i].FixedCoord,
                        entries[i].SpacingPx,
                        entries[i].ArrowRadiusPx,
                        entries[i].IconInwardOffsetPx,
                        entries[i].IconRadiusPx,
                        midC,
                        footprintObstacles,
                        ref lo,
                        ref hi,
                        entries[i].HasPriorSameEdge,
                        entries[i].PriorTargetCoord);
                    if (lo > hi)
                    {
                        float center = 0.5f * (lo + hi);
                        lo = center;
                        hi = center;
                    }
                }
                else if (pointObstacles != null && pointObstacles.Count > 0)
                {
                    float spacing = Mathf.Max(1f, entries[i].SpacingPx);
                    float fixedC = entries[i].FixedCoord;
                    for (int c = 0; c < pointObstacles.Count; c++)
                    {
                        Vector2 obs = pointObstacles[c];
                        float obsAxis = verticalEdge ? obs.y : obs.x;
                        TightenAxisForCircleObstacle(fixedC, obs, spacing, verticalEdge, obsAxis <= midC, ref lo, ref hi);
                    }
                    if (lo > hi)
                    {
                        float center = 0.5f * (lo + hi);
                        lo = center;
                        hi = center;
                    }
                }

                entryMin[i] = lo;
                entryMax[i] = hi;
            }

            // 2) Build per-entry directional HUD-free intervals BEFORE ordering so every candidate swap
            //    can be strictly feasibility-gated against the true personal HUD domains.
            int reservedCount = reservedViewportRects != null ? reservedViewportRects.Count : 0;
            if (reservedCount > 64 || count * (reservedCount + 1) > 512)
                scratch ??= GetThreadScratch();

            Span<AxisInterval> blockedRawScratch = reservedCount <= 64
                ? stackalloc AxisInterval[64]
                : EnsureThreadStaticBuffer(ref scratch.BlockedRaw, reservedCount);
            Span<AxisInterval> blockedScratch = reservedCount <= 64
                ? stackalloc AxisInterval[64]
                : EnsureThreadStaticBuffer(ref scratch.Blocked, reservedCount);

            int maxAllFree = count * (reservedCount + 1);
            Span<AxisInterval> allFree = maxAllFree <= 512
                ? stackalloc AxisInterval[512]
                : EnsureThreadStaticBuffer(ref scratch.AllFree, maxAllFree);
            Span<int> entryFreeOffset = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.EntryFreeOffset, count);
            Span<int> entryFreeCount = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.EntryFreeCount, count);
            int freeWrite = 0;
            bool anyMultiSegment = false;

            for (int entryIndex = 0; entryIndex < count; entryIndex++)
            {
                float lo = entryMin[entryIndex];
                float hi = entryMax[entryIndex];
                float fixedC = entries[entryIndex].FixedCoord;
                float alongClr = Mathf.Max(0f, entries[entryIndex].HudClearancePx);
                float inwardClr = entries[entryIndex].HudInwardClearancePx > 0f
                    ? entries[entryIndex].HudInwardClearancePx
                    : alongClr;
                float outwardClr = entries[entryIndex].HudOutwardClearancePx > 0f
                    ? entries[entryIndex].HudOutwardClearancePx
                    : alongClr;
                float negFixedClr = positiveInward ? outwardClr : inwardClr;
                float posFixedClr = positiveInward ? inwardClr : outwardClr;

                int rawBlockedCount = 0;
                for (int r = 0; r < reservedCount; r++)
                {
                    Rect vpRect = reservedViewportRects[r];
                    float rawMinX = (vpRect.xMin - 0.5f) * safeW;
                    float rawMaxX = (vpRect.xMax - 0.5f) * safeW;
                    float rawMinY = (vpRect.yMin - 0.5f) * safeH;
                    float rawMaxY = (vpRect.yMax - 0.5f) * safeH;

                    if (verticalEdge)
                    {
                        if (fixedC + posFixedClr >= rawMinX - HudBoundaryEpsilonPx
                            && fixedC - negFixedClr <= rawMaxX + HudBoundaryEpsilonPx)
                        {
                            var span = new AxisInterval { Min = rawMinY - alongClr, Max = rawMaxY + alongClr };
                            blockedRawScratch[rawBlockedCount] = span;
                            blockedScratch[rawBlockedCount] = span;
                            rawBlockedCount++;
                        }
                    }
                    else if (fixedC + posFixedClr >= rawMinY - HudBoundaryEpsilonPx
                        && fixedC - negFixedClr <= rawMaxY + HudBoundaryEpsilonPx)
                    {
                        var span = new AxisInterval { Min = rawMinX - alongClr, Max = rawMaxX + alongClr };
                        blockedRawScratch[rawBlockedCount] = span;
                        blockedScratch[rawBlockedCount] = span;
                        rawBlockedCount++;
                    }
                }

                int blockedCount = rawBlockedCount;
                if (blockedCount > 1)
                    SortAndMergeIntervals(blockedScratch, ref blockedCount, exactFitEpsilon: HudBoundaryEpsilonPx);

                entryFreeOffset[entryIndex] = freeWrite;
                float cursor = lo;
                for (int b = 0; b < blockedCount; b++)
                {
                    if (blockedScratch[b].Max <= blockedScratch[b].Min + HudBoundaryEpsilonPx)
                        continue;
                    float segEnd = Mathf.Min(hi, blockedScratch[b].Min);
                    if (cursor <= segEnd + HudBoundaryEpsilonPx
                        && segEnd >= lo - HudBoundaryEpsilonPx
                        && cursor <= hi + HudBoundaryEpsilonPx)
                    {
                        if (cursor <= segEnd)
                        {
                            allFree[freeWrite++] = new AxisInterval
                            {
                                Min = Mathf.Clamp(cursor, lo, hi),
                                Max = Mathf.Clamp(segEnd, lo, hi),
                            };
                        }
                        else
                        {
                            float seam = Mathf.Clamp(0.5f * (cursor + segEnd), lo, hi);
                            allFree[freeWrite++] = new AxisInterval { Min = seam, Max = seam };
                        }
                    }
                    if (blockedScratch[b].Max > cursor)
                        cursor = blockedScratch[b].Max;
                }
                if (cursor <= hi + HudBoundaryEpsilonPx)
                {
                    allFree[freeWrite++] = new AxisInterval
                    {
                        Min = Mathf.Clamp(cursor, lo, hi),
                        Max = hi,
                    };
                }

                int fc = freeWrite - entryFreeOffset[entryIndex];
                if (fc == 0)
                {
                    if (count == 1)
                    {
                        // Lone marker on a 100%-HUD-covered edge hugs the shallowest minimum-penetration coordinate.
                        float bestPoint = FindMinimumPenetrationCoordinate(lo, hi, blockedRawScratch.Slice(0, rawBlockedCount));
                        allFree[freeWrite++] = new AxisInterval { Min = bestPoint, Max = bestPoint };
                    }
                    else
                    {
                        // Multiple markers on a 100%-HUD-covered edge retain the full edge span so PAVA preserves
                        // readable pairwise separation rather than collapsing every marker onto a single point.
                        allFree[freeWrite++] = new AxisInterval { Min = lo, Max = hi };
                    }
                    fc = 1;
                }
                entryFreeCount[entryIndex] = fc;
                if (fc > 1)
                    anyMultiSegment = true;
            }

            // 3) Build sticky spatial order: preserve prior same-edge order, insert newcomers, establish exact
            //    non-contiguous domain feasibility, then apply strictly feasibility-preserving hysteresis swaps
            //    and unanimous block-jumps. Because every accepted move preserves domain feasibility and strictly
            //    reduces DesiredCoord inversions, static inputs are mathematically guaranteed to converge to a
            //    fixed point with zero period-2 oscillation.
            Span<int> order = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.Order, count);
            Span<int> newcomers = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.Newcomers, count);
            int existingCount = 0;
            int newcomerCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (entries[i].HasPriorSameEdge)
                    order[existingCount++] = i;
                else
                    newcomers[newcomerCount++] = i;
            }

            // Insertion-sort existing entries strictly by prior order (strict total order).
            for (int i = 1; i < existingCount; i++)
            {
                int key = order[i];
                int j = i - 1;
                while (j >= 0 && ComparePriorOrder(in entries[order[j]], in entries[key]) > 0)
                {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = key;
            }

            // Insertion-sort newcomers by strict total order (DesiredCoord, TargetId, SubmissionSequence).
            for (int i = 1; i < newcomerCount; i++)
            {
                int key = newcomers[i];
                int j = i - 1;
                while (j >= 0 && CompareNewcomerOrder(in entries[newcomers[j]], in entries[key]) > 0)
                {
                    newcomers[j + 1] = newcomers[j];
                    j--;
                }
                newcomers[j + 1] = key;
            }

            // 3a) Ensure prior persistent markers form a feasible chain BEFORE inserting any newcomers
            //     (no-op whenever prior frame's relative order remains feasible under current HUD rects).
            Span<float> reachBuf = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.Reach, count);
            Span<int> candOrderBuf = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.CandOrder, count);
            Span<int> bestOrderBuf = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.BestOrder, count);
            if (existingCount > 1)
            {
                RepairOrderDomainFeasibility(
                    order.Slice(0, existingCount),
                    entryFreeOffset,
                    entryFreeCount,
                    allFree,
                    reachBuf.Slice(0, existingCount),
                    candOrderBuf.Slice(0, existingCount),
                    bestOrderBuf.Slice(0, existingCount));
            }

            // 3b) Insert each newcomer (including anonymous TargetId==0 markers) into the closest domain-feasible
            //     slot WITHOUT disturbing the relative order of already-placed priors. By the monotone-realization
            //     theorem, a feasible insertion slot always exists into any feasible chain.
            int orderedCount = existingCount;
            for (int n = 0; n < newcomerCount; n++)
            {
                int incoming = newcomers[n];
                float inDesired = entries[incoming].DesiredCoord;
                int naturalSlot = 0;
                while (naturalSlot < orderedCount)
                {
                    int curIdx = order[naturalSlot];
                    float curDesired = entries[curIdx].DesiredCoord;
                    bool curHasPrior = entries[curIdx].HasPriorSameEdge;
                    if (curHasPrior)
                    {
                        if (curDesired <= inDesired + OrderTieEpsilonPx)
                            naturalSlot++;
                        else
                            break;
                    }
                    else
                    {
                        if (CompareNewcomerOrder(in entries[curIdx], in entries[incoming]) <= 0)
                            naturalSlot++;
                        else
                            break;
                    }
                }

                int chosenSlot = naturalSlot;
                int newLen = orderedCount + 1;
                InsertIntoCandidateOrder(order.Slice(0, orderedCount), naturalSlot, incoming, candOrderBuf.Slice(0, newLen));
                if (FindFirstNonContiguousChainFailure(candOrderBuf.Slice(0, newLen), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) >= 0)
                {
                    for (int delta = 1; delta <= orderedCount; delta++)
                    {
                        int rightSlot = naturalSlot + delta;
                        if (rightSlot <= orderedCount)
                        {
                            InsertIntoCandidateOrder(order.Slice(0, orderedCount), rightSlot, incoming, candOrderBuf.Slice(0, newLen));
                            if (FindFirstNonContiguousChainFailure(candOrderBuf.Slice(0, newLen), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) < 0)
                            {
                                chosenSlot = rightSlot;
                                break;
                            }
                        }

                        int leftSlot = naturalSlot - delta;
                        if (leftSlot >= 0)
                        {
                            InsertIntoCandidateOrder(order.Slice(0, orderedCount), leftSlot, incoming, candOrderBuf.Slice(0, newLen));
                            if (FindFirstNonContiguousChainFailure(candOrderBuf.Slice(0, newLen), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) < 0)
                            {
                                chosenSlot = leftSlot;
                                break;
                            }
                        }
                    }
                }

                for (int s = orderedCount; s > chosenSlot; s--)
                    order[s] = order[s - 1];
                order[chosenSlot] = incoming;
                orderedCount++;
            }

            if (FindFirstNonContiguousChainFailure(order.Slice(0, count), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) >= 0)
            {
                RepairOrderDomainFeasibility(
                    order.Slice(0, count),
                    entryFreeOffset,
                    entryFreeCount,
                    allFree,
                    reachBuf.Slice(0, count),
                    candOrderBuf.Slice(0, count),
                    bestOrderBuf.Slice(0, count));
            }

            // 3c) Strictly feasibility-preserving hysteresis-gated adjacent swaps + unanimous single-element block-jumps.
            //     Every accepted move strictly reduces DesiredCoord inversions while remaining inside the feasible domain set.
            int maxSwapPasses = count * count;
            for (int pass = 0; pass < maxSwapPasses; pass++)
            {
                bool moved = false;
                for (int k = 0; k < orderedCount - 1; k++)
                {
                    int idxA = order[k];
                    int idxB = order[k + 1];
                    float pairSpacing = 0.5f * (Mathf.Max(1f, entries[idxA].SpacingPx) + Mathf.Max(1f, entries[idxB].SpacingPx));
                    float threshold = pairSpacing * OrderSwapHysteresisRatio;
                    if (entries[idxA].DesiredCoord > entries[idxB].DesiredCoord + threshold)
                    {
                        order[k] = idxB;
                        order[k + 1] = idxA;
                        if (FindFirstNonContiguousChainFailure(order.Slice(0, count), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) < 0)
                        {
                            moved = true;
                        }
                        else
                        {
                            order[k] = idxA;
                            order[k + 1] = idxB;
                        }
                    }
                }

                if (!moved)
                {
                    for (int m = 0; m < orderedCount && !moved; m++)
                    {
                        int idxM = order[m];
                        float desiredM = entries[idxM].DesiredCoord;
                        float spacingM = Mathf.Max(1f, entries[idxM].SpacingPx);

                        for (int j = m - 1; j >= 0; j--)
                        {
                            int idxP = order[j];
                            float threshold = 0.5f * (Mathf.Max(1f, entries[idxP].SpacingPx) + spacingM) * OrderSwapHysteresisRatio;
                            if (!(entries[idxP].DesiredCoord > desiredM + threshold))
                                break;

                            if (m - j >= 2)
                            {
                                BuildMovedOrder(order.Slice(0, count), m, j, candOrderBuf.Slice(0, count));
                                if (FindFirstNonContiguousChainFailure(candOrderBuf.Slice(0, count), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) < 0)
                                {
                                    candOrderBuf.Slice(0, count).CopyTo(order.Slice(0, count));
                                    moved = true;
                                    break;
                                }
                            }
                        }
                        if (moved) break;

                        for (int j = m + 1; j < orderedCount; j++)
                        {
                            int idxP = order[j];
                            float threshold = 0.5f * (spacingM + Mathf.Max(1f, entries[idxP].SpacingPx)) * OrderSwapHysteresisRatio;
                            if (!(desiredM > entries[idxP].DesiredCoord + threshold))
                                break;

                            if (j - m >= 2)
                            {
                                BuildMovedOrder(order.Slice(0, count), m, j, candOrderBuf.Slice(0, count));
                                if (FindFirstNonContiguousChainFailure(candOrderBuf.Slice(0, count), entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty) < 0)
                                {
                                    candOrderBuf.Slice(0, count).CopyTo(order.Slice(0, count));
                                    moved = true;
                                    break;
                                }
                            }
                        }
                    }
                }

                if (!moved) break;
            }

            // 4) Prepare ordered parameter arrays and select a globally feasible, anti-oscillating interval per entry.
            Span<int> freeOffset = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.FreeOffset, count);
            Span<int> freeCount = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.FreeCount, count);
            Span<float> desiredArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.Desired, count);
            Span<float> desiredDownArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.DesiredDown, count);
            Span<float> desiredUpArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.DesiredUp, count);
            Span<float> weightArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.Weight, count);
            Span<float> spacingArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.Spacing, count);
            Span<bool> hasPriorArr = count <= 32 ? stackalloc bool[32] : EnsureThreadStaticBuffer(ref scratch.HasPrior, count);
            Span<int> curSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.CurSeg, count);
            Span<int> priorOrigSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.PriorOrigSeg, count);
            Span<int> candPriorSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.CandPriorSeg, count);
            Span<int> candSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.CandSeg, count);
            Span<int> bestCandSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.BestCandSeg, count);
            Span<int> trialSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.TrialSeg, count);
            Span<int> bestLocalSeg = count <= 32 ? stackalloc int[32] : EnsureThreadStaticBuffer(ref scratch.BestLocalSeg, count);
            Span<float> rightMinU = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.RightMinU, count);
            Span<float> segLArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.SegL, count);
            Span<float> segUArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.SegU, count);
            Span<float> workLArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.WorkL, count);
            Span<float> workUArr = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.WorkU, count);
            Span<float> yBest = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.YBest, count);
            Span<float> yWork = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.YWork, count);
            Span<float> yTrial = count <= 32 ? stackalloc float[32] : EnsureThreadStaticBuffer(ref scratch.YTrial, count);

            for (int k = 0; k < count; k++)
            {
                int entryIndex = order[k];
                ref readonly OffscreenEdgeLayoutEntry e = ref entries[entryIndex];
                freeOffset[k] = entryFreeOffset[entryIndex];
                freeCount[k] = entryFreeCount[entryIndex];
                desiredArr[k] = e.DesiredCoord;
                float sp = Mathf.Max(0f, e.SpacingPx);
                float delta = SegmentSwitchHysteresisRatio * Mathf.Max(1f, sp);
                desiredDownArr[k] = e.DesiredCoord - delta;
                desiredUpArr[k] = e.DesiredCoord + delta;
                weightArr[k] = Mathf.Max(0.001f, e.Weight);
                spacingArr[k] = sp;
                hasPriorArr[k] = e.HasPriorSameEdge;
                curSeg[k] = 0;
                priorOrigSeg[k] = -1;
            }

            var layout = new EdgeLayout(freeOffset, freeCount, allFree, hasPriorArr,
                desiredArr.Slice(0, count), weightArr, spacingArr);
            bool hasNewcomers = newcomerCount > 0;
            bool priorMoved = false;
            bool settled = false;
            double bestObj = 0, bestDeficit = 0;
            if (anyMultiSegment)
            {
                // A newcomer must not displace a prior until its own reachable intervals
                // have been exhausted. Ties always prefer the higher segment index.
                for (int k = 0; k < count; k++)
                {
                    if (!hasPriorArr[k]) continue;
                    int nearest = layout.Closest(k, entries[order[k]].PriorTargetCoord);
                    curSeg[k] = priorOrigSeg[k] = nearest;
                }
                layout.Repair(curSeg, priorsOnly: true);
                if (hasNewcomers)
                {
                    settled = TrySettleNonPriorsForFixedPriors(layout, curSeg, rightMinU,
                        trialSeg, bestLocalSeg, segLArr, segUArr, yBest, yTrial, candSeg, out bestObj, out bestDeficit);
                    if (!settled)
                    {
                        // Dynamic HUD motion can make the old prior chain infeasible.
                        for (int k = 0; k < count; k++)
                            if (!hasPriorArr[k]) curSeg[k] = layout.Closest(k, desiredArr[k]);
                        layout.Repair(curSeg, priorsOnly: false);
                        settled = TrySettleNonPriorsForFixedPriors(layout, curSeg, rightMinU,
                            trialSeg, bestLocalSeg, segLArr, segUArr, yBest, yTrial, candSeg, out bestObj, out bestDeficit);
                    }
                    if (settled) candSeg.Slice(0, count).CopyTo(curSeg);
                }
                for (int k = 0; k < count; k++)
                    if (hasPriorArr[k] && curSeg[k] != priorOrigSeg[k]) priorMoved = true;
            }

            // A successful newcomer solve already produced these bounds, positions and cost.
            if (!settled)
            {
                layout.Bounds(curSeg, segLArr, segUArr);
                bestObj = layout.Score(segLArr, segUArr, yBest, out bestDeficit);
            }

            // Both modes allow one prior move per frame. With no newcomers every move
            // touches a prior, so a second descent iteration cannot accept another move.
            if (anyMultiSegment && existingCount > 0 && !priorMoved)
            {
                double baseDown = double.NaN, baseUp = double.NaN;
                double bestMove = bestObj - LayoutImprovement;
                bool found = false;
                for (int pass = 0; pass < 2 && !found; pass++)
                {
                    bool block = pass == 1;
                    if (block && !(bestDeficit > CompressionReliefPx)) break;
                    for (int k = 0; k < count; k++)
                    {
                        if (!hasPriorArr[k] || freeCount[k] < 2) continue;
                        for (int next = 0; next < freeCount[k]; next++)
                        {
                            if (next == curSeg[k]) continue;
                            bool forward = next > curSeg[k];
                            Span<int> proposed = hasNewcomers ? candPriorSeg : candSeg;
                            curSeg.Slice(0, count).CopyTo(proposed);
                            proposed[k] = next;
                            if (block) layout.Cascade(proposed, k, forward, movePriors: true);

                            double score, deficit;
                            if (hasNewcomers)
                            {
                                // Evaluate the exact re-settled cost for each prior partition.
                                if (!TrySettleNonPriorsForFixedPriors(layout, proposed, rightMinU,
                                        trialSeg, bestLocalSeg, workLArr, workUArr, yWork, yTrial, candSeg,
                                        out score, out deficit)) continue;
                            }
                            else
                            {
                                if (!layout.Bounds(candSeg, workLArr, workUArr)) continue;
                                score = layout.Score(workLArr, workUArr, yWork, out deficit);
                            }
                            if (!(score < bestMove) || (block && deficit >= bestDeficit - CompressionReliefPx))
                                continue;

                            // The unshifted improvement and the directional hysteresis check
                            // must both pass. Each baseline is constant for this entire frame.
                            ref double baseline = ref (forward ? ref baseDown : ref baseUp);
                            var shifted = forward ? desiredDownArr : desiredUpArr;
                            if (double.IsNaN(baseline))
                                baseline = layout.ShiftedScore(shifted, segLArr, segUArr, yTrial);
                            double challenger = layout.ShiftedScore(shifted, workLArr, workUArr, yTrial);
                            if (!(challenger < baseline - LayoutImprovement)) continue;

                            found = true;
                            bestMove = score;
                            candSeg.Slice(0, count).CopyTo(bestCandSeg);
                            yWork.Slice(0, count).CopyTo(yBest);
                        }
                    }
                }
                if (found) layout.Bounds(bestCandSeg, segLArr, segUArr);
            }

            // 5) Commit resolved positions, stable order ranks, and personal convex HUD-free segment bounds.
            for (int k = 0; k < count; k++)
            {
                int entryIndex = order[k];
                float resolvedAxis = yBest[k];
                float fixedC = entries[entryIndex].FixedCoord;
                entries[entryIndex].ResolvedPosition = verticalEdge
                    ? new Vector2(fixedC, resolvedAxis)
                    : new Vector2(resolvedAxis, fixedC);
                entries[entryIndex].AssignedOrderRank = k;
                entries[entryIndex].SegmentMinCoord = segLArr[k];
                entries[entryIndex].SegmentMaxCoord = segUArr[k];
            }
        }

        /// <summary>
        /// Projects raw damped visual coordinates onto the exact order-preserving, non-overlapping, HUD-free
        /// feasible polytope produced by Stage 2 (<see cref="ResolveCoEdgeLayout"/>), guaranteeing zero visual
        /// inversion, zero convergence overlap, and immediate category spacing compliance on Alert upgrades.
        /// </summary>
        internal static void ConstrainVisualPositionsAlongEdge(
            ReadOnlySpan<float> rawAxisCoords,
            ReadOnlySpan<float> weights,
            ReadOnlySpan<float> spacings,
            ReadOnlySpan<float> segMinCoords,
            ReadOnlySpan<float> segMaxCoords,
            Span<float> constrainedAxisCoords)
        {
            int count = rawAxisCoords.Length;
            if (count == 0) return;
            if (count == 1)
            {
                constrainedAxisCoords[0] = Mathf.Clamp(rawAxisCoords[0], segMinCoords[0], segMaxCoords[0]);
                return;
            }

            SolveUnifiedWeightedPava(
                rawAxisCoords,
                weights,
                spacings,
                segMinCoords,
                segMaxCoords,
                constrainedAxisCoords,
                includeCompressionPenalty: false,
                out _);
        }

        private static double SolveUnifiedWeightedPava(
            ReadOnlySpan<float> desired,
            ReadOnlySpan<float> weights,
            ReadOnlySpan<float> spacings,
            ReadOnlySpan<float> segL,
            ReadOnlySpan<float> segU,
            Span<float> outPositions,
            bool includeCompressionPenalty,
            out double totalCompressionDeficit)
        {
            totalCompressionDeficit = 0.0;
            int n = desired.Length;
            if (n == 0) return 0.0;

            LayoutScratchBuffers scratch = n > 32 ? GetThreadScratch() : null;
            Span<float> nomGap = n <= 32
                ? stackalloc float[32]
                : EnsureThreadStaticBuffer(ref scratch.PavaNomGap, n);
            Span<float> gap = n <= 32
                ? stackalloc float[32]
                : EnsureThreadStaticBuffer(ref scratch.PavaGap, n);
            Span<float> offsets = n <= 32
                ? stackalloc float[32]
                : EnsureThreadStaticBuffer(ref scratch.PavaOffset, n);
            Span<float> lBounds = n <= 32
                ? stackalloc float[32]
                : EnsureThreadStaticBuffer(ref scratch.PavaLb, n);
            Span<float> uBounds = n <= 32
                ? stackalloc float[32]
                : EnsureThreadStaticBuffer(ref scratch.PavaUb, n);
            Span<PavaBlock> blocks = n <= 32
                ? stackalloc PavaBlock[32]
                : EnsureThreadStaticBuffer(ref scratch.PavaBlocks, n);

            nomGap[0] = 0f;
            gap[0] = 0f;
            for (int j = 1; j < n; j++)
            {
                float ng = 0.5f * (Mathf.Max(0f, spacings[j - 1]) + Mathf.Max(0f, spacings[j]));
                nomGap[j] = ng;
                gap[j] = ng;
            }

            // Local span overflow compression: scales only congested sub-spans so free segments retain full spacing.
            offsets[0] = 0f;
            for (int pass = 0; pass < n; pass++)
            {
                for (int j = 1; j < n; j++)
                    offsets[j] = offsets[j - 1] + gap[j];

                float bestRatio = 1f;
                int bestA = -1;
                int bestB = -1;
                for (int a = 0; a < n; a++)
                {
                    for (int b = a + 1; b < n; b++)
                    {
                        float need = offsets[b] - offsets[a];
                        if (need <= 1e-4f) continue;
                        float avail = Mathf.Max(0f, segU[b] - segL[a]);
                        if (avail < need - 1e-4f)
                        {
                            float ratio = avail / need;
                            if (ratio < bestRatio - 1e-6f
                                || (Mathf.Abs(ratio - bestRatio) <= 1e-6f && bestA >= 0 && (b - a) < (bestB - bestA)))
                            {
                                bestRatio = ratio;
                                bestA = a;
                                bestB = b;
                            }
                        }
                    }
                }

                if (bestA < 0)
                    break;

                for (int j = bestA + 1; j <= bestB; j++)
                    gap[j] *= bestRatio;
            }

            for (int j = 1; j < n; j++)
                offsets[j] = offsets[j - 1] + gap[j];

            // Monotone tightened box bounds in shifted z-space: z_j = y_j - offsets[j].
            for (int j = 0; j < n; j++)
            {
                float lb = segL[j] - offsets[j];
                lBounds[j] = j == 0 ? lb : Mathf.Max(lBounds[j - 1], lb);
            }
            for (int j = n - 1; j >= 0; j--)
            {
                float ub = segU[j] - offsets[j];
                uBounds[j] = j == n - 1 ? ub : Mathf.Min(uBounds[j + 1], ub);
                if (lBounds[j] > uBounds[j])
                {
                    float mid = 0.5f * (lBounds[j] + uBounds[j]);
                    lBounds[j] = mid;
                    uBounds[j] = mid;
                }
            }
            for (int j = 1; j < n; j++)
            {
                if (lBounds[j] < lBounds[j - 1]) lBounds[j] = lBounds[j - 1];
                if (uBounds[j] < lBounds[j]) uBounds[j] = lBounds[j];
            }

            // KKT-exact varying-bound weighted PAVA using double accumulators to avoid mixed-weight cancellation.
            int blockCount = 0;
            for (int j = 0; j < n; j++)
            {
                double w = weights[j] > 0.001f ? weights[j] : 0.001;
                double t = (double)desired[j] - offsets[j];
                double val = ClampDouble(t, lBounds[j], uBounds[j]);
                blocks[blockCount++] = new PavaBlock
                {
                    Start = j,
                    End = j,
                    SumWeight = w,
                    SumWeightedTarget = w * t,
                    Value = val,
                };

                while (blockCount >= 2 && blocks[blockCount - 2].Value > blocks[blockCount - 1].Value)
                {
                    PavaBlock top = blocks[--blockCount];
                    ref PavaBlock prev = ref blocks[blockCount - 1];
                    prev.End = top.End;
                    prev.SumWeight += top.SumWeight;
                    prev.SumWeightedTarget += top.SumWeightedTarget;
                    double mean = prev.SumWeightedTarget / prev.SumWeight;
                    double blockLb = lBounds[prev.End];
                    double blockUb = uBounds[prev.Start];
                    prev.Value = blockLb <= blockUb ? ClampDouble(mean, blockLb, blockUb) : 0.5 * (blockLb + blockUb);
                }
            }

            double totalLoss = 0.0;
            for (int b = 0; b < blockCount; b++)
            {
                double blockVal = blocks[b].Value;
                for (int j = blocks[b].Start; j <= blocks[b].End; j++)
                {
                    float resolved = Mathf.Clamp((float)(blockVal + offsets[j]), segL[j], segU[j]);
                    outPositions[j] = resolved;
                    double w = weights[j] > 0.001f ? weights[j] : 0.001;
                    double diff = resolved - desired[j];
                    totalLoss += w * diff * diff;
                }
            }

            // Add d-independent compression deficit penalty so uncompressed full-spacing partitions strictly beat
            // severely compressed alternatives (e.g. 2 Alerts packed into a 1px sliver) without breaking anti-oscillation.
            for (int j = 1; j < n; j++)
            {
                double deficit = (double)nomGap[j] - gap[j];
                if (deficit > 1e-4)
                {
                    totalCompressionDeficit += deficit;
                    if (includeCompressionPenalty)
                    {
                        double wPrev = weights[j - 1] > 0.001f ? weights[j - 1] : 0.001;
                        double wCurr = weights[j] > 0.001f ? weights[j] : 0.001;
                        double pairW = wPrev > wCurr ? wPrev : wCurr;
                        totalLoss += pairW * CompressionPenaltyFactor * deficit * deficit;
                    }
                }
            }

            return totalLoss;
        }

        private static int FindFirstNonContiguousChainFailure(
            ReadOnlySpan<int> order,
            ReadOnlySpan<int> entryFreeOffset,
            ReadOnlySpan<int> entryFreeCount,
            ReadOnlySpan<AxisInterval> allFree,
            Span<float> reachOut)
        {
            float r = float.NegativeInfinity;
            for (int k = 0; k < order.Length; k++)
            {
                int ei = order[k];
                int off = entryFreeOffset[ei];
                int cnt = entryFreeCount[ei];
                bool found = false;
                for (int s = 0; s < cnt; s++)
                {
                    AxisInterval seg = allFree[off + s];
                    if (seg.Max >= r - HudBoundaryEpsilonPx)
                    {
                        if (seg.Min > r) r = seg.Min;
                        found = true;
                        break;
                    }
                }
                if (!found)
                    return k;
                if (!reachOut.IsEmpty)
                    reachOut[k] = r;
            }
            return -1;
        }

        private static void RepairOrderDomainFeasibility(
            Span<int> order,
            ReadOnlySpan<int> entryFreeOffset,
            ReadOnlySpan<int> entryFreeCount,
            ReadOnlySpan<AxisInterval> allFree,
            Span<float> reachBuf,
            Span<int> candOrder,
            Span<int> bestOrder)
        {
            int n = order.Length;
            if (n <= 1) return;

            int maxMoves = n * n;
            for (int iter = 0; iter < maxMoves; iter++)
            {
                int failB = FindFirstNonContiguousChainFailure(order, entryFreeOffset, entryFreeCount, allFree, reachBuf);
                if (failB < 0)
                    return;

                int failEntry = order[failB];
                float maxB = allFree[entryFreeOffset[failEntry] + entryFreeCount[failEntry] - 1].Max;

                // Earliest blocker index a < failB whose forced reach exceeds maxB.
                int blockerA = 0;
                while (blockerA < failB && reachBuf[blockerA] <= maxB + HudBoundaryEpsilonPx)
                    blockerA++;

                int bestProg = -1;
                int bestDist = int.MaxValue;
                int bestTie = int.MaxValue;

                // Candidate 1: move blockerA left to earliest position where blockerA can take a lower interval (Min <= maxB).
                int blockerEntry = order[blockerA];
                int bOff = entryFreeOffset[blockerEntry];
                int bCnt = entryFreeCount[blockerEntry];
                bool hasLower = false;
                float lowerMaxU = float.NegativeInfinity;
                for (int s = 0; s < bCnt; s++)
                {
                    if (allFree[bOff + s].Min <= maxB + HudBoundaryEpsilonPx)
                    {
                        hasLower = true;
                        lowerMaxU = allFree[bOff + s].Max;
                    }
                }
                if (hasLower)
                {
                    int targetP = 0;
                    while (targetP < blockerA && reachBuf[targetP] <= lowerMaxU + HudBoundaryEpsilonPx)
                        targetP++;
                    if (targetP < blockerA)
                    {
                        BuildMovedOrder(order, blockerA, targetP, candOrder);
                        int fb = FindFirstNonContiguousChainFailure(candOrder, entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty);
                        int prog = fb < 0 ? n : fb;
                        int dist = blockerA - targetP;
                        if (IsBetterRepairCandidate(prog, dist, 0, bestProg, bestDist, bestTie))
                        {
                            bestProg = prog; bestDist = dist; bestTie = 0;
                            candOrder.CopyTo(bestOrder);
                        }
                    }
                }

                // Candidate 2: move blockerA immediately after failB.
                {
                    BuildMovedOrder(order, blockerA, failB, candOrder);
                    int fb = FindFirstNonContiguousChainFailure(candOrder, entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty);
                    int prog = fb < 0 ? n : fb;
                    int dist = failB - blockerA;
                    if (IsBetterRepairCandidate(prog, dist, 1, bestProg, bestDist, bestTie))
                    {
                        bestProg = prog; bestDist = dist; bestTie = 1;
                        candOrder.CopyTo(bestOrder);
                    }
                }

                // Candidate 3: move failB immediately before blockerA.
                {
                    BuildMovedOrder(order, failB, blockerA, candOrder);
                    int fb = FindFirstNonContiguousChainFailure(candOrder, entryFreeOffset, entryFreeCount, allFree, Span<float>.Empty);
                    int prog = fb < 0 ? n : fb;
                    int dist = failB - blockerA;
                    if (IsBetterRepairCandidate(prog, dist, 2, bestProg, bestDist, bestTie))
                    {
                        bestProg = prog; bestDist = dist; bestTie = 2;
                        candOrder.CopyTo(bestOrder);
                    }
                }

                if (bestProg <= failB)
                    break;

                bestOrder.CopyTo(order);
            }

            // Mathematically guaranteed-feasible fallback: stable insertion-sort by each entry's lowest free-interval Min.
            for (int i = 1; i < n; i++)
            {
                int key = order[i];
                AxisInterval keyFirst = allFree[entryFreeOffset[key]];
                int j = i - 1;
                while (j >= 0)
                {
                    AxisInterval prevFirst = allFree[entryFreeOffset[order[j]]];
                    if (prevFirst.Min > keyFirst.Min || (prevFirst.Min == keyFirst.Min && prevFirst.Max > keyFirst.Max))
                    {
                        order[j + 1] = order[j];
                        j--;
                    }
                    else
                    {
                        break;
                    }
                }
                order[j + 1] = key;
            }
        }

        private static void InsertIntoCandidateOrder(ReadOnlySpan<int> source, int insertIndex, int value, Span<int> dest)
        {
            for (int i = 0; i < insertIndex; i++)
                dest[i] = source[i];
            dest[insertIndex] = value;
            for (int i = insertIndex; i < source.Length; i++)
                dest[i + 1] = source[i];
        }

        private static void BuildMovedOrder(ReadOnlySpan<int> source, int fromIndex, int toIndex, Span<int> dest)
        {
            source.CopyTo(dest);
            int val = dest[fromIndex];
            if (fromIndex < toIndex)
            {
                for (int i = fromIndex; i < toIndex; i++)
                    dest[i] = dest[i + 1];
            }
            else if (fromIndex > toIndex)
            {
                for (int i = fromIndex; i > toIndex; i--)
                    dest[i] = dest[i - 1];
            }
            dest[toIndex] = val;
        }

        private static bool IsBetterRepairCandidate(
            int prog, int dist, int tie,
            int bestProg, int bestDist, int bestTie)
        {
            if (prog != bestProg) return prog > bestProg;
            if (dist != bestDist) return dist < bestDist;
            return tie < bestTie;
        }

        private static float FindMinimumPenetrationCoordinate(
            float lo,
            float hi,
            ReadOnlySpan<AxisInterval> rawBlocked)
        {
            if (rawBlocked.Length == 0)
                return 0.5f * (lo + hi);

            float bestCoord = lo;
            float bestPen = ComputeMaxPenetration(lo, rawBlocked);

            EvaluatePenetrationCandidate(hi, rawBlocked, ref bestCoord, ref bestPen);
            for (int i = 0; i < rawBlocked.Length; i++)
            {
                EvaluatePenetrationCandidate(Mathf.Clamp(rawBlocked[i].Min, lo, hi), rawBlocked, ref bestCoord, ref bestPen);
                EvaluatePenetrationCandidate(Mathf.Clamp(rawBlocked[i].Max, lo, hi), rawBlocked, ref bestCoord, ref bestPen);
                for (int j = i + 1; j < rawBlocked.Length; j++)
                {
                    float m1 = Mathf.Clamp(0.5f * (rawBlocked[i].Max + rawBlocked[j].Min), lo, hi);
                    float m2 = Mathf.Clamp(0.5f * (rawBlocked[j].Max + rawBlocked[i].Min), lo, hi);
                    EvaluatePenetrationCandidate(m1, rawBlocked, ref bestCoord, ref bestPen);
                    EvaluatePenetrationCandidate(m2, rawBlocked, ref bestCoord, ref bestPen);
                }
            }
            return bestCoord;
        }

        private static void EvaluatePenetrationCandidate(
            float coord,
            ReadOnlySpan<AxisInterval> rawBlocked,
            ref float bestCoord,
            ref float bestPen)
        {
            float pen = ComputeMaxPenetration(coord, rawBlocked);
            if (pen < bestPen - 1e-5f)
            {
                bestPen = pen;
                bestCoord = coord;
            }
        }

        private static float ComputeMaxPenetration(float coord, ReadOnlySpan<AxisInterval> rawBlocked)
        {
            float maxPen = 0f;
            for (int i = 0; i < rawBlocked.Length; i++)
            {
                if (coord > rawBlocked[i].Min && coord < rawBlocked[i].Max)
                {
                    float pen = Mathf.Min(coord - rawBlocked[i].Min, rawBlocked[i].Max - coord);
                    if (pen > maxPen) maxPen = pen;
                }
            }
            return maxPen;
        }

        private const double LayoutImprovement = 1e-3;
        private const double CompressionReliefPx = .5;

        // A view over one edge's caller-owned scratch. No heap allocation or capture,
        // including for edges that outgrow the small stack buffers.
        private readonly ref struct EdgeLayout
        {
            public readonly ReadOnlySpan<int> Offsets, Counts;
            public readonly ReadOnlySpan<AxisInterval> Intervals;
            public readonly ReadOnlySpan<bool> Prior;
            public readonly ReadOnlySpan<float> Desired;
            private readonly ReadOnlySpan<float> weights, spacings;
            public int Count => Desired.Length;

            public EdgeLayout(ReadOnlySpan<int> offsets, ReadOnlySpan<int> counts,
                ReadOnlySpan<AxisInterval> intervals, ReadOnlySpan<bool> prior, ReadOnlySpan<float> desired,
                ReadOnlySpan<float> weights, ReadOnlySpan<float> spacings)
            {
                Offsets = offsets;
                Counts = counts;
                Intervals = intervals;
                Prior = prior;
                Desired = desired;
                this.weights = weights;
                this.spacings = spacings;
            }

            public double Score(ReadOnlySpan<float> lo, ReadOnlySpan<float> hi,
                Span<float> positions, out double deficit) =>
                SolveUnifiedWeightedPava(Desired, weights, spacings, lo, hi, positions, true, out deficit);

            public double ShiftedScore(ReadOnlySpan<float> shifted, ReadOnlySpan<float> lo,
                ReadOnlySpan<float> hi, Span<float> positions) =>
                SolveUnifiedWeightedPava(shifted.Slice(0, Count), weights, spacings, lo, hi, positions, true, out _);

            public int Closest(int index, float target, float min = float.NegativeInfinity,
                float max = float.PositiveInfinity)
            {
                int best = -1;
                float distance = float.PositiveInfinity;
                for (int s = 0; s < Counts[index]; s++)
                {
                    var seg = Intervals[Offsets[index] + s];
                    if (seg.Max < min || seg.Min > max) continue;
                    float d = Mathf.Abs(target - Mathf.Clamp(target, seg.Min, seg.Max));
                    if (best < 0 || d < distance - .0001f || Mathf.Abs(d - distance) <= .0001f)
                    {
                        best = s;
                        distance = d;
                    }
                }
                return best;
            }

            // Always fill all endpoints: when the HUD leaves no feasible chain the
            // current partition still needs a bounded fallback for the final projection.
            public bool Bounds(ReadOnlySpan<int> chosen, Span<float> lo, Span<float> hi)
            {
                bool feasible = true;
                float left = float.NegativeInfinity;
                for (int k = 0; k < Count; k++)
                {
                    var interval = Intervals[Offsets[k] + chosen[k]];
                    lo[k] = interval.Min;
                    hi[k] = interval.Max;
                    if (interval.Max < left - HudBoundaryEpsilonPx) feasible = false;
                    if (interval.Min > left) left = interval.Min;
                }
                return feasible;
            }

            public void Repair(Span<int> chosen, bool priorsOnly)
            {
                float left = float.NegativeInfinity;
                for (int k = 0; k < Count; k++)
                    if (!priorsOnly || Prior[k]) Advance(chosen, k, ref left);
                float right = float.PositiveInfinity;
                for (int k = Count - 1; k >= 0; k--)
                    if (!priorsOnly || Prior[k]) Retreat(chosen, k, ref right);
            }

            private void Advance(Span<int> chosen, int k, ref float left)
            {
                int offset = Offsets[k];
                while (chosen[k] + 1 < Counts[k] && Intervals[offset + chosen[k]].Max < left - HudBoundaryEpsilonPx)
                    chosen[k]++;
                float min = Intervals[offset + chosen[k]].Min;
                if (min > left) left = min;
            }

            private void Retreat(Span<int> chosen, int k, ref float right)
            {
                int offset = Offsets[k];
                while (chosen[k] > 0 && Intervals[offset + chosen[k]].Min > right + HudBoundaryEpsilonPx)
                    chosen[k]--;
                float max = Intervals[offset + chosen[k]].Max;
                if (max < right) right = max;
            }

            // When moving priors, skip newcomers because they will be re-settled.
            // When moving newcomers, priors are fixed barriers, never pushable entries.
            public bool Cascade(Span<int> chosen, int pivot, bool forward, bool movePriors)
            {
                var seed = Intervals[Offsets[pivot] + chosen[pivot]];
                float limit = forward ? seed.Min : seed.Max;
                int step = forward ? 1 : -1;
                for (int k = pivot + step; k >= 0 && k < Count; k += step)
                {
                    if (movePriors && !Prior[k]) continue;
                    if (!movePriors && Prior[k])
                    {
                        var fixedSegment = Intervals[Offsets[k] + chosen[k]];
                        if (forward)
                        {
                            if (fixedSegment.Max < limit - HudBoundaryEpsilonPx) return false;
                            if (fixedSegment.Min > limit) limit = fixedSegment.Min;
                        }
                        else
                        {
                            if (fixedSegment.Min > limit + HudBoundaryEpsilonPx) return false;
                            if (fixedSegment.Max < limit) limit = fixedSegment.Max;
                        }
                    }
                    else if (forward) Advance(chosen, k, ref limit);
                    else Retreat(chosen, k, ref limit);
                }
                return true;
            }
        }

        private static bool TrySettleNonPriorsForFixedPriors(
            in EdgeLayout layout, ReadOnlySpan<int> priorTemplate, Span<float> maxReach,
            Span<int> trial, Span<int> winner, Span<float> lo, Span<float> hi,
            Span<float> positions, Span<float> trialPositions, Span<int> chosen,
            out double objective, out double deficit)
        {
            const float reachEpsilon = 1e-5f;
            objective = double.PositiveInfinity;
            deficit = 0;
            int count = layout.Count;

            // Find each suffix's upper reach, keeping the proposed prior positions fixed.
            float right = float.PositiveInfinity;
            for (int k = count - 1; k >= 0; k--)
            {
                int offset = layout.Offsets[k];
                int s = layout.Prior[k] ? priorTemplate[k] : layout.Counts[k] - 1;
                while (s >= 0 && layout.Intervals[offset + s].Min > right + reachEpsilon)
                {
                    if (layout.Prior[k]) return false;
                    s--;
                }
                if (s < 0) return false;
                float bound = layout.Intervals[offset + s].Max;
                if (bound < right) right = bound;
                maxReach[k] = right;
            }

            float left = float.NegativeInfinity;
            for (int k = 0; k < count; k++)
            {
                float limit = k + 1 < count ? maxReach[k + 1] : float.PositiveInfinity;
                int s = layout.Prior[k] ? priorTemplate[k]
                    : layout.Closest(k, layout.Desired[k], left - reachEpsilon, limit + reachEpsilon);
                if (s < 0) return false;
                var interval = layout.Intervals[layout.Offsets[k] + s];
                if (interval.Max < left - HudBoundaryEpsilonPx) return false;
                chosen[k] = s;
                if (interval.Min > left) left = interval.Min;
                lo[k] = interval.Min;
                hi[k] = interval.Max;
            }

            objective = layout.Score(lo, hi, positions, out deficit);
            for (int iter = 0; iter < count * 2; iter++)
            {
                bool improved = false;
                double best = objective - LayoutImprovement;
                // Prefer a single-segment improvement. Only try pushing a whole block
                // if no single move can improve the current assignment.
                for (int pass = 0; pass < 2 && !improved; pass++)
                {
                    for (int k = 0; k < count; k++)
                    {
                        if (layout.Prior[k] || layout.Counts[k] < 2) continue;
                        for (int next = 0; next < layout.Counts[k]; next++)
                        {
                            if (next == chosen[k]) continue;
                            chosen.Slice(0, count).CopyTo(trial);
                            trial[k] = next;
                            if (pass == 1 && !layout.Cascade(trial, k, next > chosen[k], movePriors: false))
                                continue;
                            if (!layout.Bounds(trial, lo, hi)) continue;
                            double candidate = layout.Score(lo, hi, trialPositions, out double trialDeficit);
                            if (!(candidate < best)) continue;
                            improved = true;
                            best = candidate;
                            deficit = trialDeficit;
                            trial.Slice(0, count).CopyTo(winner);
                            trialPositions.Slice(0, count).CopyTo(positions);
                        }
                    }
                }
                if (!improved) break;
                winner.Slice(0, count).CopyTo(chosen);
                objective = best;
            }
            // The last attempted trial need not have won. Hysteresis must use the winner's bounds.
            layout.Bounds(chosen, lo, hi);
            return true;
        }

        private static Vector2 ClampAndSnapToEdge(
            Vector2 position,
            OffscreenEdge edge,
            float minX,
            float maxX,
            float minY,
            float maxY)
        {
            position.x = Mathf.Clamp(position.x, minX, maxX);
            position.y = Mathf.Clamp(position.y, minY, maxY);
            switch (edge)
            {
                case OffscreenEdge.Left:
                    position.x = minX;
                    break;
                case OffscreenEdge.Right:
                    position.x = maxX;
                    break;
                case OffscreenEdge.Bottom:
                    position.y = minY;
                    break;
                default:
                    position.y = maxY;
                    break;
            }
            return position;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static double ClampDouble(double value, double min, double max)
            => value < min ? min : (value > max ? max : value);

        private static Span<T> EnsureThreadStaticBuffer<T>(ref T[] buffer, int required)
        {
            if (buffer == null || buffer.Length < required)
                buffer = new T[Math.Max(required, 64)];
            return buffer.AsSpan(0, required);
        }

        private static int ComparePriorOrder(in OffscreenEdgeLayoutEntry a, in OffscreenEdgeLayoutEntry b)
        {
            int cmp = a.PriorOrderRank.CompareTo(b.PriorOrderRank);
            if (cmp != 0) return cmp;
            cmp = a.PriorTargetCoord.CompareTo(b.PriorTargetCoord);
            if (cmp != 0) return cmp;
            cmp = a.TargetId.CompareTo(b.TargetId);
            return cmp != 0 ? cmp : a.SubmissionSequence.CompareTo(b.SubmissionSequence);
        }

        private static int CompareNewcomerOrder(in OffscreenEdgeLayoutEntry a, in OffscreenEdgeLayoutEntry b)
        {
            int cmp = a.DesiredCoord.CompareTo(b.DesiredCoord);
            if (cmp != 0) return cmp;
            cmp = a.TargetId.CompareTo(b.TargetId);
            return cmp != 0 ? cmp : a.SubmissionSequence.CompareTo(b.SubmissionSequence);
        }

        private static void AppendReservedAxisIntervals(
            Span<AxisInterval> destination,
            ref int count,
            bool verticalEdge,
            float fixedCoord,
            float safeW,
            float safeH,
            IReadOnlyList<Rect> reservedViewportRects,
            float clearancePx)
        {
            if (reservedViewportRects == null) return;
            for (int i = 0; i < reservedViewportRects.Count; i++)
            {
                Rect vpRect = reservedViewportRects[i];
                float rMinX = (vpRect.xMin - 0.5f) * safeW - clearancePx;
                float rMaxX = (vpRect.xMax - 0.5f) * safeW + clearancePx;
                float rMinY = (vpRect.yMin - 0.5f) * safeH - clearancePx;
                float rMaxY = (vpRect.yMax - 0.5f) * safeH + clearancePx;

                if (verticalEdge)
                {
                    if (fixedCoord >= rMinX - HudBoundaryEpsilonPx && fixedCoord <= rMaxX + HudBoundaryEpsilonPx)
                        destination[count++] = new AxisInterval { Min = rMinY, Max = rMaxY };
                }
                else if (fixedCoord >= rMinY - HudBoundaryEpsilonPx && fixedCoord <= rMaxY + HudBoundaryEpsilonPx)
                {
                    destination[count++] = new AxisInterval { Min = rMinX, Max = rMaxX };
                }
            }
        }

        private static void SortAndMergeIntervals(Span<AxisInterval> intervals, ref int count, float exactFitEpsilon)
        {
            if (count <= 1) return;
            for (int i = 1; i < count; i++)
            {
                AxisInterval key = intervals[i];
                int j = i - 1;
                while (j >= 0 && (intervals[j].Min > key.Min || (intervals[j].Min == key.Min && intervals[j].Max > key.Max)))
                {
                    intervals[j + 1] = intervals[j];
                    j--;
                }
                intervals[j + 1] = key;
            }

            int writeIdx = 0;
            for (int i = 1; i < count; i++)
            {
                AxisInterval next = intervals[i];
                if (next.Min < intervals[writeIdx].Max - exactFitEpsilon)
                {
                    if (next.Max > intervals[writeIdx].Max)
                        intervals[writeIdx].Max = next.Max;
                }
                else
                {
                    intervals[++writeIdx] = next;
                }
            }
            count = writeIdx + 1;
        }

        private static Vector2 ResolveOverflowPosition(
            Vector2 fallbackPosition,
            bool verticalEdge,
            float fixedCoord,
            float desiredCoord,
            float minCoord,
            float maxCoord,
            float safeW,
            float safeH,
            IReadOnlyList<Vector2> existingPositions,
            IReadOnlyList<Rect> reservedViewportRects,
            float reservedClearancePx)
        {
            int reservedCount = reservedViewportRects != null ? reservedViewportRects.Count : 0;
            Span<AxisInterval> hudBlocked = reservedCount <= 64
                ? stackalloc AxisInterval[64]
                : EnsureThreadStaticBuffer(ref GetThreadScratch().Blocked, reservedCount);
            int hudCount = 0;
            AppendReservedAxisIntervals(hudBlocked, ref hudCount, verticalEdge, fixedCoord, safeW, safeH, reservedViewportRects, reservedClearancePx);
            SortAndMergeIntervals(hudBlocked, ref hudCount, 0f);

            var best = new OverflowChoice { Coord = desiredCoord, MinSqrDist = -1f, DesiredDist = float.PositiveInfinity };
            float cursor = minCoord;
            for (int i = 0; i <= hudCount; i++)
            {
                float segEnd = i < hudCount ? Mathf.Min(maxCoord, hudBlocked[i].Min) : maxCoord;
                if (cursor <= segEnd)
                {
                    float segMin = Mathf.Clamp(cursor, minCoord, maxCoord);
                    float segMax = Mathf.Clamp(segEnd, minCoord, maxCoord);
                    EvaluateOverflowCandidate(Mathf.Clamp(desiredCoord, segMin, segMax), verticalEdge, fixedCoord, desiredCoord, existingPositions, ref best);
                    const int InteriorSteps = 8;
                    for (int step = 0; step <= InteriorSteps; step++)
                        EvaluateOverflowCandidate(Mathf.Lerp(segMin, segMax, step / (float)InteriorSteps), verticalEdge, fixedCoord, desiredCoord, existingPositions, ref best);
                }

                if (i < hudCount && hudBlocked[i].Max > cursor)
                    cursor = hudBlocked[i].Max;
            }

            if (!best.Valid)
                return fallbackPosition;

            return verticalEdge ? new Vector2(fixedCoord, best.Coord) : new Vector2(best.Coord, fixedCoord);
        }

        private static void EvaluateOverflowCandidate(
            float candidateCoord,
            bool verticalEdge,
            float fixedCoord,
            float desiredCoord,
            IReadOnlyList<Vector2> existingPositions,
            ref OverflowChoice best)
        {
            float minSqrDist = float.PositiveInfinity;
            for (int i = 0; i < existingPositions.Count; i++)
            {
                Vector2 existing = existingPositions[i];
                float dx = verticalEdge ? (fixedCoord - existing.x) : (candidateCoord - existing.x);
                float dy = verticalEdge ? (candidateCoord - existing.y) : (fixedCoord - existing.y);
                float sqr = dx * dx + dy * dy;
                if (sqr < minSqrDist) minSqrDist = sqr;
            }

            float desiredDist = Mathf.Abs(candidateCoord - desiredCoord);
            bool isBetter;
            if (!best.Valid)
                isBetter = true;
            else if (Mathf.Abs(minSqrDist - best.MinSqrDist) > 1f)
                isBetter = minSqrDist > best.MinSqrDist;
            else if (Mathf.Abs(desiredDist - best.DesiredDist) > 0.5f)
                isBetter = desiredDist < best.DesiredDist;
            else
                isBetter = candidateCoord > best.Coord;

            if (isBetter)
            {
                best = new OverflowChoice
                {
                    Valid = true,
                    Coord = candidateCoord,
                    MinSqrDist = minSqrDist,
                    DesiredDist = desiredDist,
                };
            }
        }

        /// <summary>
        /// Computes local additive-glow attenuation based strictly on nearby overlapping alerts on the same bezel.
        /// Distant alerts on the same edge keep full vivid intensity; overlapping neighbors share a bounded light budget.
        /// </summary>
        public static float ComputeLocalOverlapAttenuation(
            Vector2 alertPosition,
            OffscreenEdge edge,
            float arcLengthPx,
            IReadOnlyList<(Vector2 pos, OffscreenEdge edge)> visibleAlerts)
        {
            if (visibleAlerts == null || visibleAlerts.Count <= 1)
                return 1f;

            float overlapRadius = Mathf.Max(48f, arcLengthPx * 0.65f);
            float neighborEnergy = 0f;
            for (int i = 0; i < visibleAlerts.Count; i++)
            {
                if (visibleAlerts[i].edge != edge) continue;
                float dist = Vector2.Distance(alertPosition, visibleAlerts[i].pos);
                if (dist >= overlapRadius) continue;
                float overlapWeight = 1f - dist / overlapRadius;
                neighborEnergy += overlapWeight * overlapWeight;
            }

            // Includes self (weight 1.0); gracefully caps combined additive luminance well below white blowout.
            float total = Mathf.Max(1f, neighborEnergy);
            return Mathf.Clamp(1f / Mathf.Pow(total, 0.58f), 0.42f, 1f);
        }

        /// <summary>Backwards-compatible uniform attenuation helper for same-edge alert counts.</summary>
        public static float ComputeOverlapAttenuation(int sameEdgeAlertCount)
        {
            if (sameEdgeAlertCount <= 1) return 1f;
            return Mathf.Clamp(1f / Mathf.Pow(sameEdgeAlertCount, 0.58f), 0.42f, 1f);
        }

        /// <summary>
        /// Maps normalized distance (0 = close, 1 = far; &lt; 0 = unspecified) into a subtle scale factor.
        /// </summary>
        public static float ComputeDistanceScale(float distanceNormalized, float minScale, float maxScale)
        {
            if (distanceNormalized < 0f) return 1f;
            float clampedMin = Mathf.Clamp(minScale, 0.5f, 1.5f);
            float clampedMax = Mathf.Clamp(maxScale, clampedMin, 1.8f);
            return Mathf.Lerp(clampedMax, clampedMin, Mathf.Clamp01(distanceNormalized));
        }

        private static bool HasOverlap(Vector2 candidate, IReadOnlyList<Vector2> existing, float minSqrDist)
        {
            for (int i = 0; i < existing.Count; i++)
            {
                if ((candidate - existing[i]).sqrMagnitude < minSqrDist)
                    return true;
            }
            return false;
        }
    }
}
