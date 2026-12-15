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
        public readonly List<Rect> ReservedViewportRects = new(4);

        public void Reset()
        {
            ProjectionMode = OffscreenProjectionMode.LegacyCenter;
            ReferenceViewportPoint = new Vector2(0.5f, 0.5f);
            HorizontalSnapHalfHeight = 0f;
            SafeViewportRect = new Rect(0f, 0f, 1f, 1f);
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
    /// Pure, deterministic, scene-free aspect-corrected projection, HUD exclusion, edge anti-overlap separation,
    /// and local additive-glow attenuation math for off-screen HUD markers.
    /// </summary>
    public static class OffscreenMarkerProjector
    {
        public static bool IsAlertKind(OffscreenMarkerKind kind)
            => kind == OffscreenMarkerKind.AlertParryable
               || kind == OffscreenMarkerKind.AlertUnparryable
               || kind == OffscreenMarkerKind.AlertRanged;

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

            float safeW = Mathf.Max(128f, canvasSize.x);
            float safeH = Mathf.Max(128f, canvasSize.y);
            float halfW = safeW * 0.5f;
            float halfH = safeH * 0.5f;

            Rect safeVp = safeViewportRect ?? new Rect(0f, 0f, 1f, 1f);
            float edgeMargin = Mathf.Clamp(settings.EdgeMarginPx, 8f, Mathf.Min(halfW, halfH) * 0.45f);
            float minX = (Mathf.Clamp(safeVp.xMin, 0f, 0.4f) - 0.5f) * safeW + edgeMargin;
            float maxX = (Mathf.Clamp(safeVp.xMax, 0.6f, 1f) - 0.5f) * safeW - edgeMargin;
            float minY = (Mathf.Clamp(safeVp.yMin, 0f, 0.4f) - 0.5f) * safeH + edgeMargin;
            float maxY = (Mathf.Clamp(safeVp.yMax, 0.6f, 1f) - 0.5f) * safeH - edgeMargin;
            if (maxX <= minX + 16f) { minX = -halfW + edgeMargin; maxX = halfW - edgeMargin; }
            if (maxY <= minY + 16f) { minY = -halfH + edgeMargin; maxY = halfH - edgeMargin; }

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

            // 3) Optional smooth horizontal snap band for side-scrollers (only for left/right off-screen targets
            //    within HorizontalSnapHalfHeight of the reference horizon; outside the band tilts smoothly).
            float effectiveDyVp = rawDyVp;
            bool horizontallyOffscreen = vp.x < vpMargin || vp.x > (1f - vpMargin);
            float snapBand = useReference ? Mathf.Clamp(settings.HorizontalSnapHalfHeight, 0f, 0.25f) : 0f;
            if (snapBand > 0.0001f && horizontallyOffscreen)
            {
                float absDy = Mathf.Abs(rawDyVp);
                if (absDy <= snapBand)
                {
                    effectiveDyVp = 0f;
                }
                else
                {
                    // Smooth ramp across [snapBand .. snapBand * 2.2] so crossing platforms never pops angle abruptly.
                    float ramp = Mathf.Clamp01((absDy - snapBand) / Mathf.Max(0.001f, snapBand * 1.2f));
                    float smoothRamp = ramp * ramp * (3f - 2f * ramp);
                    effectiveDyVp = rawDyVp * smoothRamp;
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

            Vector2 pos = origin + dir * tBest;
            pos.x = Mathf.Clamp(pos.x, minX, maxX);
            pos.y = Mathf.Clamp(pos.y, minY, maxY);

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

            float angleDeg = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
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
            if (reservedViewportRects == null || reservedViewportRects.Count == 0)
                return position;

            float safeW = Mathf.Max(128f, canvasSize.x);
            float safeH = Mathf.Max(128f, canvasSize.y);
            float halfW = safeW * 0.5f;
            float halfH = safeH * 0.5f;
            float margin = Mathf.Clamp(edgeMarginPx, 8f, Mathf.Min(halfW, halfH) * 0.45f);
            float minX = -halfW + margin;
            float maxX = halfW - margin;
            float minY = -halfH + margin;
            float maxY = halfH - margin;
            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;

            Vector2 current = position;
            for (int i = 0; i < reservedViewportRects.Count; i++)
            {
                Rect vpRect = reservedViewportRects[i];
                float rMinX = (vpRect.xMin - 0.5f) * safeW - clearancePx;
                float rMaxX = (vpRect.xMax - 0.5f) * safeW + clearancePx;
                float rMinY = (vpRect.yMin - 0.5f) * safeH - clearancePx;
                float rMaxY = (vpRect.yMax - 0.5f) * safeH + clearancePx;

                if (current.x < rMinX || current.x > rMaxX || current.y < rMinY || current.y > rMaxY)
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
        /// Deterministically separates co-edge markers symmetrically without leaving the clamped canvas border
        /// or entering host-reserved HUD exclusion rectangles.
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
            if (existingPositions == null || existingPositions.Count == 0 || spacingPx <= 1f)
                return position;

            float halfW = Mathf.Max(64f, canvasSize.x * 0.5f);
            float halfH = Mathf.Max(64f, canvasSize.y * 0.5f);
            float margin = Mathf.Clamp(edgeMarginPx, 8f, Mathf.Min(halfW, halfH) * 0.45f);
            float boundX = Mathf.Max(16f, halfW - margin);
            float boundY = Mathf.Max(16f, halfH - margin);
            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;

            float minSqrDist = spacingPx * spacingPx;
            if (!HasOverlap(position, existingPositions, minSqrDist))
                return position;

            for (int step = 1; step <= 10; step++)
            {
                float offset = step * spacingPx;
                // Prefer nudging upward/inward first on side edges so markers stay clear of bottom HUD corners.
                for (int i = 0; i < 2; i++)
                {
                    int dir = i == 0 ? 1 : -1;
                    Vector2 candidate = verticalEdge
                        ? new Vector2(position.x, Mathf.Clamp(position.y + dir * offset, -boundY, boundY))
                        : new Vector2(Mathf.Clamp(position.x + dir * offset, -boundX, boundX), position.y);

                    if (reservedViewportRects != null && reservedViewportRects.Count > 0)
                    {
                        Vector2 adjusted = AvoidReservedViewportRects(candidate, edge, canvasSize, edgeMarginPx, reservedClearancePx, reservedViewportRects);
                        if ((adjusted - candidate).sqrMagnitude > 1f)
                            continue;
                    }

                    if (!HasOverlap(candidate, existingPositions, minSqrDist))
                        return candidate;
                }
            }

            return position;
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
