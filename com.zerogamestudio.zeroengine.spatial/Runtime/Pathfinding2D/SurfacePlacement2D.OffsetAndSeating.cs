using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    public static partial class SurfacePlacement2D
    {
        // Deterministic well-spaced fractions of (0, pi) for upper-hemisphere fallback (never horizontal 0 or pi, never below origin).
        private static readonly float[] UpperHemisphereFractions =
        {
            0.5f,
            0.25f, 0.75f,
            0.375f, 0.625f,
            0.125f, 0.875f,
            0.4375f, 0.5625f,
            0.1875f, 0.8125f,
            0.3125f, 0.6875f,
        };

        /// <summary>
        /// Deterministically finds a safe offset position around <paramref name="origin"/> according to
        /// <paramref name="policy"/>, respecting connected floor support, wall clearance, barrier line-of-sight,
        /// optional search bounds, and an optional caller validator.
        /// </summary>
        public static bool TryResolveOffset(
            PhysicsScene2D physics,
            Vector3 origin,
            SurfaceBodyFootprint2D footprint,
            SurfacePlacementOptions2D options,
            SurfaceOffsetPolicy2D policy,
            out Vector3 resolvedPosition,
            Predicate<Vector2> candidateValidator = null) =>
            TryResolveOffset(physics, origin, footprint, options, policy, out resolvedPosition, out _, candidateValidator);

        /// <summary>
        /// Deterministically finds a safe offset position around <paramref name="origin"/>, returning diagnostics in
        /// <paramref name="report"/>.
        /// </summary>
        public static bool TryResolveOffset(
            PhysicsScene2D physics,
            Vector3 origin,
            SurfaceBodyFootprint2D footprint,
            SurfacePlacementOptions2D options,
            SurfaceOffsetPolicy2D policy,
            out Vector3 resolvedPosition,
            out SurfacePlacementReport2D report,
            Predicate<Vector2> candidateValidator = null)
        {
            resolvedPosition = origin;
            report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.InvalidInput, 0, false, false, 0f);

            if (!ValidateCommonInputs(physics, origin, options) ||
                !ValidateOffsetPolicy(footprint, policy))
            {
                return false;
            }

            float skin = options.Skin;
            float minNormal = options.MinimumGroundNormal;
            float seatSkin = skin + options.ResolvedContactOffset;
            float minOffset = policy.ResolvedMinimumOffset;
            float maxDistance = policy.ResolvedMaximumDistance;
            float stepSize = policy.StepSize;
            int preferredDir = policy.PreferredDirection;
            int maxAttempts = policy.MaxAttempts;

            Vector2 origin2D = new(origin.x, origin.y);
            bool isPointProbe = footprint.IsPointProbe;
            float probeRadius = isPointProbe ? Mathf.Max(0f, footprint.ProbeRadius) : 0f;
            Vector2 boxSize = isPointProbe ? Vector2.zero : footprint.Size;
            Vector2 boxHalf = boxSize * 0.5f;
            float footInset = isPointProbe ? 0f : Mathf.Min(skin * 4f, boxSize.y * 0.18f);
            Vector2 clearanceSize = isPointProbe ? Vector2.zero : boxSize - Vector2.up * footInset;
            Vector2 clearanceLift = isPointProbe ? Vector2.zero : Vector2.up * (footInset * 0.5f);

            bool usesGround = policy.HeightMode != SurfaceOffsetHeightMode.FreeClearance && options.GroundMask.value != 0;
            bool checkClearance = options.ClearanceMask.value != 0 && (!isPointProbe || probeRadius > 0f);
            bool checkBarrier = options.BarrierMask.value != 0;

            ContactFilter2D terrainFilter = default;
            ContactFilter2D groundFilter = default;
            ContactFilter2D undersideFilter = default;
            if (usesGround)
                BuildTerrainFilters(options, minNormal, out terrainFilter, out groundFilter, out undersideFilter);

            var clearanceFilter = new ContactFilter2D { useTriggers = false };
            if (checkClearance)
                clearanceFilter.SetLayerMask(options.ClearanceMask);

            var barrierFilter = new ContactFilter2D { useTriggers = false };
            if (checkBarrier)
                barrierFilter.SetLayerMask(options.BarrierMask);

            using var hitBuffer = ListPool<RaycastHit2D>.Get(out var hits);
            using var overlapBuffer = ListPool<Collider2D>.Get(out var overlaps);
            using var surfaceBuffer = ListPool<SurfaceEdge>.Get(out var surfaces);
            using var floorBuffer = ListPool<SurfaceEdge>.Get(out var connectedFloor);

            bool hasOriginFloor = false;
            RaycastHit2D originFloorHit = default;
            float originFloorY = 0f;
            float originFloorDistance = 0f;
            float originElevation = 0f;

            if (usesGround)
            {
                float probeStartY = policy.HeightMode == SurfaceOffsetHeightMode.SnapToSurface
                    ? origin2D.y + policy.UpwardGroundAllowance
                    : origin2D.y + skin;
                float probeDepth = policy.HeightMode == SurfaceOffsetHeightMode.SnapToSurface
                    ? Mathf.Max(policy.FloorProbeDistance, maxDistance) + policy.UpwardGroundAllowance
                    : policy.FloorProbeDistance + skin;

                originFloorHit = FindBelowMarker(physics, origin2D.x, probeStartY, probeStartY - probeDepth,
                    groundFilter, minNormal, options.ScopeRoot, hits);
                if (originFloorHit.collider)
                {
                    hasOriginFloor = true;
                    originFloorY = originFloorHit.point.y;
                    originFloorDistance = Mathf.Max(0f, origin2D.y - originFloorY);
                    originElevation = origin2D.y - originFloorY;
                }
            }

            float probeLift = 0f;
            if (isPointProbe)
            {
                if (hasOriginFloor && probeRadius > 0f && originFloorDistance < probeRadius + skin)
                    probeLift = (probeRadius + skin) - originFloorDistance;
            }
            else if (hasOriginFloor)
            {
                float currentBodyCenterY = origin2D.y + footprint.Offset.y;
                float minBodyCenterY = originFloorY + boxHalf.y + seatSkin;
                if (currentBodyCenterY < minBodyCenterY)
                    probeLift = minBodyCenterY - currentBodyCenterY;
            }

            Vector2 probeOrigin = origin2D + footprint.Offset + Vector2.up * probeLift;
            bool originProbeClear = true;
            if (checkBarrier)
            {
                if (OverlapPointCount(physics, probeOrigin, barrierFilter, overlaps) > 0)
                {
                    report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.OriginBlocked, 0, false, hasOriginFloor, originFloorY);
                    return false;
                }

                originProbeClear = isPointProbe
                    ? (probeRadius <= 0f || OverlapCircleCount(physics, probeOrigin, probeRadius, barrierFilter, overlaps) == 0)
                    : OverlapBoxCount(physics, probeOrigin + clearanceLift, clearanceSize, barrierFilter, overlaps) == 0;
            }

            // Build connected same-floor surface graph once when grounded in PreserveOriginElevation mode,
            // so horizontal offsets stay strictly on the origin's continuous floor and never jump pits or stories.
            if (hasOriginFloor && policy.HeightMode == SurfaceOffsetHeightMode.PreserveOriginElevation)
            {
                float reach = Mathf.Max(maxDistance, policy.DesiredOffset);
                float padX = reach + (isPointProbe ? probeRadius : boxHalf.x) + 2f;
                float padY = Mathf.Max(policy.FloorProbeDistance, reach) + (isPointProbe ? probeRadius : boxHalf.y) + 2f;
                Bounds scanBounds = options.SearchBounds ?? BuildDefaultBounds(origin, padX, padY);
                scanBounds.Expand(new Vector3(skin * 4f, skin * 4f, 0f));

                overlaps.Clear();
                physics.OverlapBox(scanBounds.center, scanBounds.size, 0f, terrainFilter, overlaps);
                surfaces.Clear();
                ReadSurfaces(overlaps, options.ScopeRoot, skin, minNormal, surfaces, upwards: true);
                CollectConnectedFloor(physics, originFloorHit, surfaces, connectedFloor, groundFilter, minNormal, skin, hits);
            }

            int attempted = 0;
            SurfacePlacementFailureReason lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;

            if (stepSize > 0f)
            {
                int sideStepCount = maxDistance > 0f ? Mathf.CeilToInt(maxDistance / stepSize) : 0;
                int totalSteps = sideStepCount * 2 + 1;
                for (int i = 0; i < totalSteps && attempted < maxAttempts; i++)
                {
                    float dx = ResolveSteppedHorizontalOffset(i, stepSize, preferredDir);
                    float absDx = Mathf.Abs(dx);
                    if (absDx > maxDistance + 1e-4f || absDx < minOffset - 1e-4f)
                        continue;

                    if (TryEvaluateCandidate(origin2D + Vector2.right * dx, isHorizontal: true, out var found))
                    {
                        resolvedPosition = new Vector3(found.x, found.y, origin.z);
                        report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.None, attempted, i == 0 && absDx == 0f, hasOriginFloor, originFloorY);
                        return true;
                    }
                }
            }
            else
            {
                float targetOffset = policy.DesiredOffset;
                float halfOffset = targetOffset * 0.5f;

                if (minOffset <= 0f && targetOffset == 0f)
                {
                    if (TryEvaluateCandidate(origin2D, isHorizontal: true, out var found))
                    {
                        resolvedPosition = new Vector3(found.x, found.y, origin.z);
                        report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.None, attempted, true, hasOriginFloor, originFloorY);
                        return true;
                    }
                }
                else
                {
                    if (TryHorizontalOffset(preferredDir * targetOffset, out var found) ||
                        TryHorizontalOffset(-preferredDir * targetOffset, out found) ||
                        TryHorizontalOffset(preferredDir * halfOffset, out found) ||
                        TryHorizontalOffset(-preferredDir * halfOffset, out found))
                    {
                        resolvedPosition = new Vector3(found.x, found.y, origin.z);
                        report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.None, attempted, false, hasOriginFloor, originFloorY);
                        return true;
                    }
                }

                // Upper-hemisphere fallback (sin >= 0, never below origin.y) when horizontal offsets are blocked.
                if (policy.AllowUpperHemisphereFallback &&
                    policy.HeightMode != SurfaceOffsetHeightMode.SnapToSurface &&
                    targetOffset > 0f &&
                    targetOffset >= minOffset - 1e-4f)
                {
                    int fallbackIndex = 0;
                    while (attempted < maxAttempts)
                    {
                        float fraction = GetUpperHemisphereFraction(fallbackIndex, preferredDir);
                        fallbackIndex++;
                        float angle = fraction * Mathf.PI;
                        Vector2 candidate = origin2D + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * targetOffset;
                        if (TryEvaluateCandidate(candidate, isHorizontal: false, out var found))
                        {
                            resolvedPosition = new Vector3(found.x, found.y, origin.z);
                            report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.None, attempted, false, hasOriginFloor, originFloorY);
                            return true;
                        }
                    }
                }
            }

            report = new SurfacePlacementReport2D(lastFailure, attempted, false, hasOriginFloor, originFloorY);
            return false;

            bool TryHorizontalOffset(float signedOffset, out Vector2 resolved)
            {
                resolved = default;
                float abs = Mathf.Abs(signedOffset);
                if (abs < minOffset - 1e-4f || abs > maxDistance + 1e-4f)
                    return false;
                return TryEvaluateCandidate(origin2D + Vector2.right * signedOffset, isHorizontal: true, out resolved);
            }

            bool TryEvaluateCandidate(Vector2 candidate, bool isHorizontal, out Vector2 resolved)
            {
                resolved = origin2D;
                if (attempted >= maxAttempts)
                    return false;
                attempted++;

                if (options.SearchBounds.HasValue)
                {
                    var bounds = options.SearchBounds.Value;
                    if (candidate.x < bounds.min.x || candidate.x > bounds.max.x)
                    {
                        lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;
                        return false;
                    }
                    if (policy.HeightMode != SurfaceOffsetHeightMode.SnapToSurface &&
                        (candidate.y < bounds.min.y || candidate.y > bounds.max.y))
                    {
                        lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;
                        return false;
                    }
                }

                Vector2 probeCandidate;

                if (policy.HeightMode == SurfaceOffsetHeightMode.SnapToSurface && options.GroundMask.value != 0)
                {
                    float startY = candidate.y + policy.UpwardGroundAllowance;
                    float searchDepth = Mathf.Max(policy.FloorProbeDistance, maxDistance) + policy.UpwardGroundAllowance;
                    RaycastHit2D support = FindBelowMarker(physics, candidate.x, startY, startY - searchDepth,
                        groundFilter, minNormal, options.ScopeRoot, hits);
                    if (!support.collider)
                    {
                        lastFailure = SurfacePlacementFailureReason.NoFloorFound;
                        return false;
                    }

                    if (isPointProbe)
                    {
                        resolved = new Vector2(candidate.x, support.point.y);
                        probeCandidate = resolved + footprint.Offset + Vector2.up * (probeRadius > 0f ? probeRadius + skin : skin);
                        if (checkClearance && OverlapCircleCount(physics, probeCandidate, probeRadius, clearanceFilter, overlaps) > 0)
                        {
                            lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;
                            return false;
                        }
                    }
                    else
                    {
                        if (!TrySeatBox(physics, support, boxSize, boxHalf, seatSkin, skin, minNormal, options.ScopeRoot,
                                groundFilter, checkClearance, clearanceFilter, clearanceSize, clearanceLift, overlaps, out var bodyCenter))
                        {
                            lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;
                            return false;
                        }
                        resolved = bodyCenter - footprint.Offset;
                        probeCandidate = bodyCenter;
                    }
                }
                else
                {
                    if (policy.HeightMode == SurfaceOffsetHeightMode.PreserveOriginElevation && candidate.y < origin2D.y - 0.0001f)
                    {
                        lastFailure = SurfacePlacementFailureReason.NoFloorFound;
                        return false;
                    }

                    float resolvedY = candidate.y;
                    if (policy.HeightMode == SurfaceOffsetHeightMode.PreserveOriginElevation && hasOriginFloor)
                    {
                        if (!TryFindCandidateFloorSupport(candidate.x, resolvedY, isHorizontal, out float candidateFloorY))
                        {
                            lastFailure = SurfacePlacementFailureReason.NoFloorFound;
                            return false;
                        }

                        if (candidateFloorY < originFloorY - policy.MaxFloorDropTolerance)
                        {
                            lastFailure = SurfacePlacementFailureReason.NoFloorFound;
                            return false;
                        }

                        if (isHorizontal)
                        {
                            // Keep authored elevation on flat floors; ride upward smoothly along rising slopes.
                            resolvedY = Mathf.Max(origin2D.y, candidateFloorY + originElevation);
                        }

                        if (!isPointProbe)
                        {
                            float minBodyCenterY = candidateFloorY + boxHalf.y + seatSkin;
                            float minRootY = minBodyCenterY - footprint.Offset.y;
                            if (resolvedY < minRootY)
                                resolvedY = minRootY;
                        }
                    }

                    resolved = new Vector2(candidate.x, resolvedY);
                    probeCandidate = isPointProbe
                        ? resolved + footprint.Offset + Vector2.up * probeLift
                        : resolved + footprint.Offset;

                    if (options.SearchBounds.HasValue)
                    {
                        var bounds = options.SearchBounds.Value;
                        if (resolved.y < bounds.min.y || resolved.y > bounds.max.y)
                        {
                            lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;
                            return false;
                        }
                    }

                    if (checkClearance)
                    {
                        bool blocked = isPointProbe
                            ? OverlapCircleCount(physics, probeCandidate, probeRadius, clearanceFilter, overlaps) > 0
                            : OverlapBoxCount(physics, probeCandidate + clearanceLift, clearanceSize, clearanceFilter, overlaps) > 0;
                        if (blocked)
                        {
                            lastFailure = SurfacePlacementFailureReason.NoClearanceOnFloor;
                            return false;
                        }
                    }
                }

                if (checkBarrier)
                {
                    if (HasBlockingLineHit(physics, probeOrigin, probeCandidate, barrierFilter, hits))
                    {
                        lastFailure = SurfacePlacementFailureReason.PathBlocked;
                        return false;
                    }

                    if (originProbeClear)
                    {
                        bool castBlocked = isPointProbe
                            ? (probeRadius > 0f && HasBlockingCircleCastHit(physics, probeOrigin, probeCandidate, probeRadius, barrierFilter, hits))
                            : HasBlockingBoxCastHit(physics, probeOrigin + clearanceLift, probeCandidate + clearanceLift, clearanceSize, barrierFilter, hits);
                        if (castBlocked)
                        {
                            lastFailure = SurfacePlacementFailureReason.PathBlocked;
                            return false;
                        }
                    }
                }

                if (candidateValidator != null && !candidateValidator(resolved))
                {
                    lastFailure = SurfacePlacementFailureReason.RejectedByValidator;
                    return false;
                }

                return true;
            }

            bool TryFindCandidateFloorSupport(float candidateX, float candidateY, bool isHorizontal, out float floorY)
            {
                floorY = 0f;
                if (connectedFloor.Count > 0)
                {
                    float bestDelta = float.PositiveInfinity;
                    bool foundConnected = false;
                    for (int i = 0; i < connectedFloor.Count; i++)
                    {
                        var edge = connectedFloor[i];
                        if (!edge.ContainsX(candidateX, skin))
                            continue;
                        if (!TryReadSurface(physics, edge, edge.InsetX(candidateX, skin), groundFilter, undersideFilter,
                                minNormal, hits, out var support, upwards: true))
                        {
                            continue;
                        }
                        if (!isHorizontal && support.point.y > candidateY + skin)
                            continue;
                        float delta = Mathf.Abs(support.point.y - originFloorY);
                        if (delta < bestDelta)
                        {
                            bestDelta = delta;
                            floorY = support.point.y;
                            foundConnected = true;
                        }
                    }
                    return foundConnected;
                }

                float requiredProbe = Mathf.Max(
                    policy.FloorProbeDistance,
                    (candidateY - originFloorY) + policy.MaxFloorDropTolerance + skin);
                var hit = FindBelowMarker(physics, candidateX, candidateY + skin, candidateY - requiredProbe,
                    groundFilter, minNormal, options.ScopeRoot, hits);
                if (!hit.collider)
                    return false;
                floorY = hit.point.y;
                return true;
            }
        }

        /// <summary>
        /// Allocates up to <paramref name="desiredCount"/> mutually separated, safe offset positions around
        /// <paramref name="origin"/>, preserving floor lock, wall clearance, and barrier line-of-sight.
        /// </summary>
        public static int ResolveMultipleOffsets(
            PhysicsScene2D physics,
            Vector3 origin,
            int desiredCount,
            SurfaceBodyFootprint2D footprint,
            SurfacePlacementOptions2D options,
            SurfaceOffsetPolicy2D policy,
            List<Vector3> results,
            IReadOnlyList<Vector2> occupiedPositions = null,
            Predicate<Vector2> candidateValidator = null)
        {
            if (results == null || desiredCount <= 0)
                return 0;

            float minSep = Mathf.Max(0f, policy.MinimumSeparation);
            float minSepSq = minSep * minSep;
            float baseOffset = policy.StepSize > 0f ? policy.StepSize : Mathf.Max(0.5f, policy.DesiredOffset);
            float maxSearch = policy.MaximumDistance > 0f
                ? policy.MaximumDistance
                : Mathf.Max(baseOffset * desiredCount, baseOffset);
            float step = policy.StepSize > 0f
                ? policy.StepSize
                : Mathf.Max(0.25f, minSep > 0f ? Mathf.Min(minSep, baseOffset * 0.5f) : baseOffset * 0.5f);

            using var takenBuffer = ListPool<Vector2>.Get(out var taken);
            if (occupiedPositions != null)
            {
                for (int i = 0; i < occupiedPositions.Count; i++)
                    taken.Add(occupiedPositions[i]);
            }
            if (policy.ResolvedMinimumOffset > 0f || minSep > 0f)
                taken.Add(new Vector2(origin.x, origin.y));

            int added = 0;
            for (int slot = 0; slot < desiredCount; slot++)
            {
                int direction = (slot & 1) == 0 ? policy.PreferredDirection : -policy.PreferredDirection;
                float slotTarget = Mathf.Min(baseOffset * (slot / 2 + 1), maxSearch);
                float slotMinOffset = Mathf.Max(policy.ResolvedMinimumOffset, minSep);

                bool Validator(Vector2 candidate)
                {
                    if (minSepSq > 0f)
                    {
                        for (int t = 0; t < taken.Count; t++)
                        {
                            if ((candidate - taken[t]).sqrMagnitude < minSepSq)
                                return false;
                        }
                    }
                    return candidateValidator == null || candidateValidator(candidate);
                }

                bool found = false;
                Vector3 position = origin;

                if (policy.StepSize <= 0f)
                {
                    var directPolicy = new SurfaceOffsetPolicy2D(
                        heightMode: policy.HeightMode,
                        desiredOffset: slotTarget,
                        minimumOffset: slotMinOffset,
                        maximumDistance: maxSearch,
                        stepSize: 0f,
                        preferredDirection: direction,
                        maxAttempts: policy.MaxAttempts,
                        floorProbeDistance: policy.FloorProbeDistance,
                        maxFloorDropTolerance: policy.MaxFloorDropTolerance,
                        upwardGroundAllowance: policy.UpwardGroundAllowance,
                        allowUpperHemisphereFallback: false,
                        minimumSeparation: minSep);

                    found = TryResolveOffset(physics, origin, footprint, options, directPolicy, out position, out _, Validator);
                }

                if (!found)
                {
                    var steppedPolicy = new SurfaceOffsetPolicy2D(
                        heightMode: policy.HeightMode,
                        desiredOffset: slotTarget,
                        minimumOffset: slotMinOffset,
                        maximumDistance: maxSearch,
                        stepSize: step,
                        preferredDirection: direction,
                        maxAttempts: Mathf.Max(policy.MaxAttempts, Mathf.CeilToInt(maxSearch / step) * 2 + 4),
                        floorProbeDistance: policy.FloorProbeDistance,
                        maxFloorDropTolerance: policy.MaxFloorDropTolerance,
                        upwardGroundAllowance: policy.UpwardGroundAllowance,
                        allowUpperHemisphereFallback: policy.AllowUpperHemisphereFallback,
                        minimumSeparation: minSep);

                    found = TryResolveOffset(physics, origin, footprint, options, steppedPolicy, out position, out _, Validator);
                }

                if (!found)
                    break;

                results.Add(position);
                taken.Add(new Vector2(position.x, position.y));
                added++;
            }

            return added;
        }

        /// <summary>
        /// Computes the vertical root offset required to seat a live <see cref="BoxCollider2D"/> cleanly
        /// onto nearby ground below it, or lift it out of a floor collider it is currently overlapping.
        /// Allocation-free on the main thread.
        /// </summary>
        public static bool TrySeatBoxOnSurface(
            PhysicsScene2D physics,
            BoxCollider2D shape,
            LayerMask groundMask,
            float maxDropDistance,
            out float verticalOffset,
            float skin = SurfacePlacementOptions2D.DefaultSkin,
            float minimumGroundNormal = 0.6f)
        {
            verticalOffset = 0f;
            if (!physics.IsValid() || !shape || !shape.enabled || shape.isTrigger ||
                groundMask.value == 0 || !float.IsFinite(maxDropDistance) || maxDropDistance <= 0f ||
                !float.IsFinite(skin) || skin <= 0f ||
                !float.IsFinite(minimumGroundNormal) || minimumGroundNormal <= 0f || minimumGroundNormal > 1f)
            {
                return false;
            }

            Vector3 scale = shape.transform.lossyScale;
            Vector2 absScale = new(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
            Vector2 size = Vector2.Scale(shape.size, absScale) +
                Vector2.one * (2f * shape.edgeRadius * Mathf.Max(absScale.x, absScale.y));
            if (size.x <= 0f || size.y <= 0f || !IsFinite(size))
                return false;

            float maxSlopeDeg = Mathf.Acos(Mathf.Clamp(minimumGroundNormal, 0f, 1f)) * Mathf.Rad2Deg;
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(groundMask);
            filter.SetNormalAngle(90f - maxSlopeDeg, 90f + maxSlopeDeg);

            Vector2 center = shape.transform.TransformPoint(shape.offset);
            float angle = shape.transform.eulerAngles.z;
            var hit = physics.BoxCast(center, size, angle, Vector2.down, maxDropDistance, filter);

            if (!hit.collider || hit.distance <= skin)
            {
                // A body already intersecting a floor cannot be measured by BoxCast; separate upward cleanly.
                using var overlapBuffer = ListPool<Collider2D>.Get(out var overlaps);
                shape.Overlap(filter, overlaps);
                float lift = 0f;
                for (int i = 0; i < overlaps.Count; i++)
                {
                    var platform = overlaps[i];
                    if (!platform) continue;
                    var separation = shape.Distance(platform);
                    if (!separation.isValid || !separation.isOverlapped || separation.normal.y > -minimumGroundNormal)
                        continue;
                    lift = Mathf.Max(lift, separation.distance / separation.normal.y + skin);
                }

                if (lift <= 0f)
                    return false;

                verticalOffset = lift;
                return true;
            }

            if (hit.normal.y < minimumGroundNormal)
                return false;

            verticalOffset = skin - hit.distance;
            return true;
        }

        private static bool ValidateOffsetPolicy(SurfaceBodyFootprint2D footprint, SurfaceOffsetPolicy2D policy)
        {
            if (!IsFinite(footprint.Size) || !IsFinite(footprint.Offset) ||
                !float.IsFinite(footprint.ProbeRadius) || footprint.ProbeRadius < 0f)
                return false;
            if (!float.IsFinite(policy.DesiredOffset) || policy.DesiredOffset < 0f)
                return false;
            if (!float.IsFinite(policy.MinimumOffset) || !float.IsFinite(policy.MaximumDistance))
                return false;
            if (!float.IsFinite(policy.StepSize) || policy.StepSize < 0f)
                return false;
            if (policy.MaxAttempts <= 0)
                return false;
            if (!float.IsFinite(policy.FloorProbeDistance) || policy.FloorProbeDistance < 0f)
                return false;
            if (!float.IsFinite(policy.MaxFloorDropTolerance) || policy.MaxFloorDropTolerance < 0f)
                return false;
            if (!float.IsFinite(policy.UpwardGroundAllowance) || policy.UpwardGroundAllowance < 0f)
                return false;
            if (!float.IsFinite(policy.MinimumSeparation) || policy.MinimumSeparation < 0f)
                return false;
            if (policy.StepSize == 0f && policy.DesiredOffset == 0f && policy.ResolvedMinimumOffset > 0f)
                return false;
            return true;
        }

        private static float ResolveSteppedHorizontalOffset(int index, float step, int preferredDir)
        {
            if (index == 0)
                return 0f;
            int magnitude = (index + 1) / 2;
            int sign = (index & 1) == 1 ? preferredDir : -preferredDir;
            return magnitude * step * sign;
        }

        private static float GetUpperHemisphereFraction(int fallbackIndex, int preferredDir)
        {
            float baseFraction = fallbackIndex < UpperHemisphereFractions.Length
                ? UpperHemisphereFractions[fallbackIndex]
                : ((fallbackIndex - UpperHemisphereFractions.Length + 1f) / (UpperHemisphereFractions.Length + 2f)) % 0.9f + 0.05f;

            // Bias angles toward preferredDir (+1 favors right quadrant < 0.5, -1 mirrors to left > 0.5).
            return preferredDir >= 0 ? baseFraction : 1f - baseFraction;
        }

        private static int OverlapPointCount(PhysicsScene2D physics, Vector2 point, ContactFilter2D filter, List<Collider2D> scratch)
        {
            scratch.Clear();
            try { return physics.OverlapPoint(point, filter, scratch); }
            finally { scratch.Clear(); }
        }

        private static int OverlapCircleCount(PhysicsScene2D physics, Vector2 center, float radius, ContactFilter2D filter, List<Collider2D> scratch)
        {
            scratch.Clear();
            try { return physics.OverlapCircle(center, radius, filter, scratch); }
            finally { scratch.Clear(); }
        }

        private static int OverlapBoxCount(PhysicsScene2D physics, Vector2 center, Vector2 size, ContactFilter2D filter, List<Collider2D> scratch)
        {
            scratch.Clear();
            try { return physics.OverlapBox(center, size, 0f, filter, scratch); }
            finally { scratch.Clear(); }
        }

        private static bool HasBlockingLineHit(PhysicsScene2D physics, Vector2 from, Vector2 to, ContactFilter2D filter, List<RaycastHit2D> scratch)
        {
            Vector2 delta = to - from;
            float distance = delta.magnitude;
            if (distance <= 1e-5f) return false;
            scratch.Clear();
            try { return physics.Raycast(from, delta / distance, distance, filter, scratch) > 0; }
            finally { scratch.Clear(); }
        }

        private static bool HasBlockingCircleCastHit(PhysicsScene2D physics, Vector2 from, Vector2 to, float radius, ContactFilter2D filter, List<RaycastHit2D> scratch)
        {
            Vector2 delta = to - from;
            float distance = delta.magnitude;
            if (distance <= 1e-5f) return false;
            scratch.Clear();
            try { return physics.CircleCast(from, radius, delta / distance, distance, filter, scratch) > 0; }
            finally { scratch.Clear(); }
        }

        private static bool HasBlockingBoxCastHit(PhysicsScene2D physics, Vector2 from, Vector2 to, Vector2 size, ContactFilter2D filter, List<RaycastHit2D> scratch)
        {
            Vector2 delta = to - from;
            float distance = delta.magnitude;
            if (distance <= 1e-5f) return false;
            scratch.Clear();
            try { return physics.BoxCast(from, size, 0f, delta / distance, distance, filter, scratch) > 0; }
            finally { scratch.Clear(); }
        }
    }
}
