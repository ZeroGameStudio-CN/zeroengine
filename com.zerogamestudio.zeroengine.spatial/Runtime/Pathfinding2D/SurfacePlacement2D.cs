using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>
    /// Main-thread, allocation-free 2D surface, offset, and ground-seating placement solver.
    /// Complements <see cref="TeleportLanding2D"/> by operating on authored body footprints and
    /// connected platform geometry without requiring an active moved collider.
    /// </summary>
    public static partial class SurfacePlacement2D
    {
        private static readonly ObjectPool<PhysicsShapeGroup2D> ShapeScratch = new(
            () => new PhysicsShapeGroup2D(),
            actionOnRelease: shapes => shapes.Clear(),
            defaultCapacity: 1,
            maxSize: 2);

        /// <summary>
        /// Resolves a grounded root position for a box footprint on the same standable floor as <paramref name="origin"/>.
        /// Handles flat floors, slopes, composite multi-story colliders, low ceilings, embedded markers, and room scoping.
        /// </summary>
        public static bool TryResolveSurface(
            PhysicsScene2D physics,
            Vector3 origin,
            SurfaceBodyFootprint2D footprint,
            SurfacePlacementOptions2D options,
            out Vector3 resolvedPosition,
            Predicate<Vector2> candidateValidator = null) =>
            TryResolveSurface(physics, origin, footprint, options, out resolvedPosition, out _, candidateValidator);

        /// <summary>
        /// Resolves a grounded root position for a box footprint on the same standable floor as <paramref name="origin"/>,
        /// returning diagnostic details in <paramref name="report"/>.
        /// </summary>
        public static bool TryResolveSurface(
            PhysicsScene2D physics,
            Vector3 origin,
            SurfaceBodyFootprint2D footprint,
            SurfacePlacementOptions2D options,
            out Vector3 resolvedPosition,
            out SurfacePlacementReport2D report,
            Predicate<Vector2> candidateValidator = null)
        {
            resolvedPosition = origin;
            report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.InvalidInput, 0, false, false, 0f);

            if (!ValidateCommonInputs(physics, origin, options) ||
                options.GroundMask.value == 0 ||
                footprint.IsPointProbe ||
                !IsFinite(footprint.Size) ||
                !IsFinite(footprint.Offset))
            {
                return false;
            }

            Bounds roomBounds = options.SearchBounds ?? BuildDefaultBounds(origin, Mathf.Max(16f, footprint.Size.x * 4f), Mathf.Max(16f, footprint.Size.y * 4f));
            if (!IsValidBounds(roomBounds))
                return false;

            float skin = options.Skin;
            float minNormal = options.MinimumGroundNormal;
            float seatSkin = skin + options.ResolvedContactOffset;
            Vector2 size = footprint.Size;
            Vector2 offset = footprint.Offset;
            Vector2 half = size * 0.5f;
            float footInset = Mathf.Min(skin * 4f, size.y * 0.18f);
            Vector2 clearanceSize = size - Vector2.up * footInset;
            Vector2 clearanceLift = Vector2.up * (footInset * 0.5f);
            int maxSamplesPerEdge = Mathf.Max(1, options.MaximumSamplesPerEdge);

            float markerX = Mathf.Clamp(origin.x, roomBounds.min.x, roomBounds.max.x);
            float preferredX = Mathf.Clamp(origin.x + offset.x, roomBounds.min.x, roomBounds.max.x);
            float markerY = origin.y + skin;

            BuildTerrainFilters(options, minNormal, out var terrain, out var ground, out var underside);
            bool checkClearance = options.ClearanceMask.value != 0;
            var clearance = new ContactFilter2D { useTriggers = false };
            if (checkClearance)
                clearance.SetLayerMask(options.ClearanceMask);

            int candidatesTested = 0;
            bool sawValidatorRejection = false;

            using var hitBuffer = ListPool<RaycastHit2D>.Get(out var hits);
            using var overlapBuffer = ListPool<Collider2D>.Get(out var overlaps);
            using var edgeBuffer = ListPool<SurfaceEdge>.Get(out var surfaces);

            // A marker inside a solid deck belongs to that deck. A marker in the air underneath
            // it still belongs to the ground below. Read the marker before considering body size.
            RaycastHit2D below = FindBelowMarker(physics, markerX, markerY, roomBounds.min.y - skin * 2f,
                ground, minNormal, options.ScopeRoot, hits);
            RaycastHit2D anchor = FindEmbeddedSupport(physics, markerX, origin.y, roomBounds.min.y - skin * 2f,
                terrain, ground, underside, minNormal, skin, options.ScopeRoot, ref below, hits, overlaps, surfaces);
            if (!anchor.collider)
                anchor = below;

            if (anchor.collider && anchor.point.x == preferredX)
            {
                candidatesTested++;
                if (TrySeatBox(physics, anchor, size, half, seatSkin, skin, minNormal, options.ScopeRoot,
                        ground, checkClearance, clearance, clearanceSize, clearanceLift, overlaps, out var fastCenter))
                {
                    Vector2 fastRoot = fastCenter - offset;
                    if (candidateValidator == null || candidateValidator(fastRoot))
                    {
                        resolvedPosition = new Vector3(fastRoot.x, fastRoot.y, origin.z);
                        report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.None, candidatesTested, true, true, anchor.point.y);
                        return true;
                    }
                    sawValidatorRejection = true;
                }
            }

            // Scan collider geometry only for a blocked or unsupported marker. A single composite
            // collider can contain multiple stories, so collider identity alone cannot lock a floor.
            Bounds terrainBounds = roomBounds;
            terrainBounds.Expand(new Vector3(skin * 4f, skin * 4f, 0f));
            overlaps.Clear();
            physics.OverlapBox(terrainBounds.center, terrainBounds.size, 0f, terrain, overlaps);
            surfaces.Clear();
            ReadSurfaces(overlaps, options.ScopeRoot, skin, minNormal, surfaces, upwards: true);

            if (!anchor.collider && options.AllowNearbyFloorRecovery)
            {
                anchor = FindNearbySupport(physics, markerX, origin.y, markerY, surfaces, ground, minNormal,
                    options.AllowOverheadFloorRecovery, hits);
            }

            if (!anchor.collider)
            {
                report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.NoFloorFound, candidatesTested, false, false, 0f);
                return false;
            }

            using var floorBuffer = ListPool<SurfaceEdge>.Get(out var floor);
            CollectConnectedFloor(physics, anchor, surfaces, floor, ground, minNormal, skin, hits);

            float bestDistance = float.PositiveInfinity;
            Vector2 bestCenter = default;

            foreach (var surface in floor)
            {
                float min = Mathf.Max(roomBounds.min.x, surface.MinX);
                float max = Mathf.Min(roomBounds.max.x, surface.MaxX);
                if (min > max) continue;

                float start = Mathf.Clamp(preferredX, min, max);
                if (TryAt(surface, start, out var center))
                {
                    Consider(center);
                    continue;
                }

                float step = Mathf.Max(Mathf.Clamp(size.x * 0.25f, 0.15f, 0.75f), (max - min) / maxSamplesPerEdge);
                SearchToward(surface, start, min, step);
                SearchToward(surface, start, max, step);
            }

            if (float.IsPositiveInfinity(bestDistance))
            {
                var reason = sawValidatorRejection
                    ? SurfacePlacementFailureReason.RejectedByValidator
                    : SurfacePlacementFailureReason.NoClearanceOnFloor;
                report = new SurfacePlacementReport2D(reason, candidatesTested, false, true, anchor.point.y);
                return false;
            }

            Vector2 resolvedRoot = bestCenter - offset;
            resolvedPosition = new Vector3(resolvedRoot.x, resolvedRoot.y, origin.z);
            report = new SurfacePlacementReport2D(SurfacePlacementFailureReason.None, candidatesTested, false, true, anchor.point.y);
            return true;

            bool TryAt(SurfaceEdge surface, float x, out Vector2 bodyCenter)
            {
                bodyCenter = default;
                candidatesTested++;
                if (!TryReadSurface(physics, surface, x, ground, underside, minNormal, hits, out var support, upwards: true))
                    return false;
                if (!TrySeatBox(physics, support, size, half, seatSkin, skin, minNormal, options.ScopeRoot,
                        ground, checkClearance, clearance, clearanceSize, clearanceLift, overlaps, out bodyCenter))
                    return false;
                if (candidateValidator != null && !candidateValidator(bodyCenter - offset))
                {
                    sawValidatorRejection = true;
                    return false;
                }
                return true;
            }

            void Consider(Vector2 bodyCenter)
            {
                float distance = Mathf.Abs(bodyCenter.x - preferredX);
                if (distance > bestDistance || (distance == bestDistance && bodyCenter.x >= bestCenter.x))
                    return;
                bestDistance = distance;
                bestCenter = bodyCenter;
            }

            void SearchToward(SurfaceEdge surface, float start, float end, float step)
            {
                float length = Mathf.Abs(end - start);
                if (length <= 0f) return;
                float direction = Mathf.Sign(end - start);
                float failed = start;
                int sampleCount = Mathf.CeilToInt(length / step);
                for (int i = 1; i <= sampleCount; i++)
                {
                    float x = start + direction * Mathf.Min(i * step, length);
                    if (Mathf.Abs(failed - preferredX) > bestDistance)
                        break;
                    if (TryAt(surface, x, out var bodyCenter))
                    {
                        // Binary search toward the clearance boundary to preserve authored X as closely as possible.
                        while (Mathf.Abs(x - failed) > skin)
                        {
                            float mid = (failed + x) * 0.5f;
                            if (mid == failed || mid == x) break;
                            if (TryAt(surface, mid, out var closer))
                            {
                                x = mid;
                                bodyCenter = closer;
                            }
                            else
                            {
                                failed = mid;
                            }
                        }
                        Consider(bodyCenter);
                        break;
                    }
                    failed = x;
                }
            }
        }

        private static bool ValidateCommonInputs(PhysicsScene2D physics, Vector3 origin, SurfacePlacementOptions2D options)
        {
            if (!physics.IsValid() || !IsFinite(origin))
                return false;
            if (!float.IsFinite(options.Skin) || options.Skin <= 0f)
                return false;
            if (!float.IsFinite(options.MinimumGroundNormal) || options.MinimumGroundNormal <= 0f || options.MinimumGroundNormal > 1f)
                return false;
            if (!float.IsFinite(options.ContactOffset))
                return false;
            if (options.SearchBounds.HasValue && !IsValidBounds(options.SearchBounds.Value))
                return false;
            return true;
        }

        private static bool IsValidBounds(Bounds bounds) =>
            IsFinite(bounds.center) && IsFinite(bounds.size) && bounds.size.x > 0f && bounds.size.y > 0f;

        private static Bounds BuildDefaultBounds(Vector3 origin, float halfWidth, float halfHeight) =>
            new(new Vector3(origin.x, origin.y, 0f), new Vector3(Mathf.Max(1f, halfWidth * 2f), Mathf.Max(1f, halfHeight * 2f), 0f));

        private static bool IsFinite(Vector2 value) => float.IsFinite(value.x) && float.IsFinite(value.y);
        private static bool IsFinite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

        private static bool MatchesScope(Collider2D collider, Transform scopeRoot) =>
            collider && (!scopeRoot || collider.transform.IsChildOf(scopeRoot));

        private static bool IsValidSupportHit(RaycastHit2D hit, float minNormal, Transform scopeRoot) =>
            hit.collider && hit.distance > 0f && hit.normal.y >= minNormal && MatchesScope(hit.collider, scopeRoot);

        private static void BuildTerrainFilters(
            SurfacePlacementOptions2D options,
            float minNormal,
            out ContactFilter2D terrain,
            out ContactFilter2D ground,
            out ContactFilter2D underside)
        {
            float maxSlopeDeg = Mathf.Acos(Mathf.Clamp(minNormal, 0f, 1f)) * Mathf.Rad2Deg;
            terrain = new ContactFilter2D { useTriggers = false };
            terrain.SetLayerMask(options.GroundMask);
            ground = terrain;
            ground.SetNormalAngle(90f - maxSlopeDeg, 90f + maxSlopeDeg);
            underside = terrain;
            underside.SetNormalAngle(270f - maxSlopeDeg, 270f + maxSlopeDeg);
        }

        private static RaycastHit2D FindBelowMarker(
            PhysicsScene2D physics,
            float markerX,
            float markerY,
            float bottomY,
            ContactFilter2D ground,
            float minNormal,
            Transform scopeRoot,
            List<RaycastHit2D> hits)
        {
            if (markerY <= bottomY)
                return default;

            hits.Clear();
            physics.Raycast(new Vector2(markerX, markerY), Vector2.down, markerY - bottomY, ground, hits);
            RaycastHit2D result = default;
            for (int i = 0; i < hits.Count; i++)
            {
                var hit = hits[i];
                if (IsValidSupportHit(hit, minNormal, scopeRoot) && (!result.collider || hit.point.y > result.point.y))
                    result = hit;
            }
            hits.Clear();
            return result;
        }

        private static RaycastHit2D FindEmbeddedSupport(
            PhysicsScene2D physics,
            float markerX,
            float originY,
            float bottomY,
            ContactFilter2D terrain,
            ContactFilter2D ground,
            ContactFilter2D underside,
            float minNormal,
            float skin,
            Transform scopeRoot,
            ref RaycastHit2D below,
            List<RaycastHit2D> hits,
            List<Collider2D> overlaps,
            List<SurfaceEdge> surfaces)
        {
            overlaps.Clear();
            if (physics.OverlapPoint(new Vector2(markerX, originY), terrain, overlaps) == 0)
                return default;

            surfaces.Clear();
            ReadSurfaces(overlaps, scopeRoot, skin, minNormal, surfaces, upwards: true);
            RaycastHit2D result = default;
            for (int i = 0; i < surfaces.Count; i++)
            {
                var surface = surfaces[i];
                if (!surface.ContainsX(markerX, skin) || surface.HeightAt(markerX) + surface.Margin < originY ||
                    !TryReadSurface(physics, surface, markerX, ground, underside, minNormal, hits, out var hit, upwards: true) ||
                    hit.point.y < originY)
                {
                    continue;
                }
                if (!result.collider || hit.point.y < result.point.y)
                    result = hit;
            }

            if (!result.collider)
                return default;

            // When the marker is closer to the underside of the containing slab than to its top,
            // it belongs to the lower floor (not the ceiling deck). Re-probe below the underside when
            // needed because starting inside a CompositeCollider2D masks lower polygons of the same composite.
            surfaces.Clear();
            ReadSurfaces(overlaps, scopeRoot, skin, minNormal, surfaces, upwards: false);
            for (int i = 0; i < surfaces.Count; i++)
            {
                var surface = surfaces[i];
                if (surface.Collider == result.collider &&
                    surface.ContainsX(markerX, skin) &&
                    TryReadSurface(physics, surface, markerX, ground, underside, minNormal, hits, out var hit, upwards: false) &&
                    hit.point.y <= originY &&
                    originY - hit.point.y < result.point.y - originY)
                {
                    if (!below.collider)
                    {
                        below = FindBelowMarker(physics, markerX, hit.point.y - skin, bottomY,
                            ground, minNormal, scopeRoot, hits);
                    }
                    if (below.collider)
                        return default;
                }
            }

            return result;
        }

        private static RaycastHit2D FindNearbySupport(
            PhysicsScene2D physics,
            float markerX,
            float originY,
            float markerY,
            List<SurfaceEdge> surfaces,
            ContactFilter2D ground,
            float minNormal,
            bool allowOverhead,
            List<RaycastHit2D> hits)
        {
            RaycastHit2D lower = default;
            RaycastHit2D upper = default;
            for (int i = 0; i < surfaces.Count; i++)
            {
                var surface = surfaces[i];
                float x = surface.InsetX(markerX, surface.Skin);
                if (!TryReadSurface(physics, surface, x, ground, ground, minNormal, hits, out var hit, upwards: true))
                    continue;
                if (hit.point.y <= markerY)
                    lower = CloserSupport(hit, lower, markerX, originY);
                else if (allowOverhead)
                    upper = CloserSupport(hit, upper, markerX, originY);
            }
            return lower.collider ? lower : upper;
        }

        private static RaycastHit2D CloserSupport(RaycastHit2D candidate, RaycastHit2D current, float markerX, float originY)
        {
            if (!current.collider) return candidate;
            float dx = Mathf.Abs(candidate.point.x - markerX);
            float oldDx = Mathf.Abs(current.point.x - markerX);
            if (dx < oldDx || (dx == oldDx && Mathf.Abs(candidate.point.y - originY) < Mathf.Abs(current.point.y - originY)))
                return candidate;
            return current;
        }

        private static bool TryReadSurface(
            PhysicsScene2D physics,
            SurfaceEdge surface,
            float x,
            ContactFilter2D ground,
            ContactFilter2D underside,
            float minNormal,
            List<RaycastHit2D> hits,
            out RaycastHit2D support,
            bool upwards)
        {
            float y = surface.HeightAt(x);
            float margin = surface.Margin;
            float sign = upwards ? 1f : -1f;
            support = default;
            float best = float.PositiveInfinity;
            hits.Clear();
            physics.Raycast(
                new Vector2(x, y + sign * margin),
                Vector2.down * sign,
                margin * 2f,
                upwards ? ground : underside,
                hits);

            for (int i = 0; i < hits.Count; i++)
            {
                var hit = hits[i];
                if (hit.collider != surface.Collider || hit.distance <= 0f || hit.normal.y * sign < minNormal)
                    continue;
                float error = Mathf.Abs(hit.point.y - y);
                if (error < best)
                {
                    best = error;
                    support = hit;
                }
            }
            hits.Clear();
            return support.collider;
        }

        private static void CollectConnectedFloor(
            PhysicsScene2D physics,
            RaycastHit2D support,
            List<SurfaceEdge> surfaces,
            List<SurfaceEdge> connected,
            ContactFilter2D ground,
            float minNormal,
            float skin,
            List<RaycastHit2D> hits)
        {
            connected.Clear();
            int seed = -1;
            float best = float.PositiveInfinity;
            for (int i = 0; i < surfaces.Count; i++)
            {
                var surface = surfaces[i];
                if (surface.Collider != support.collider || !surface.ContainsX(support.point.x, skin))
                    continue;
                float error = Mathf.Abs(support.point.y - surface.HeightAt(support.point.x));
                if (error >= surface.Margin || error >= best)
                    continue;
                seed = i;
                best = error;
            }
            if (seed < 0)
                return;

            connected.Add(surfaces[seed]);
            surfaces.RemoveAt(seed);

            for (int i = 0; i < connected.Count; i++)
            {
                var current = connected[i];
                for (int j = surfaces.Count - 1; j >= 0; j--)
                {
                    var next = surfaces[j];
                    if (!current.TryJoin(next, skin, out float joinX) ||
                        !TryReadSurface(physics, current, current.InsetX(joinX, skin), ground, ground, minNormal, hits, out _, upwards: true) ||
                        !TryReadSurface(physics, next, next.InsetX(joinX, skin), ground, ground, minNormal, hits, out _, upwards: true))
                    {
                        continue;
                    }
                    connected.Add(next);
                    surfaces.RemoveAt(j);
                }
            }
        }

        private static bool TrySeatBox(
            PhysicsScene2D physics,
            RaycastHit2D support,
            Vector2 size,
            Vector2 half,
            float seatSkin,
            float skin,
            float minNormal,
            Transform scopeRoot,
            ContactFilter2D ground,
            bool checkClearance,
            ContactFilter2D clearance,
            Vector2 clearanceSize,
            Vector2 clearanceLift,
            List<Collider2D> overlaps,
            out Vector2 bodyCenter)
        {
            bodyCenter = support.point + Vector2.up * (half.y + seatSkin);
            float slope = -support.normal.x / support.normal.y;
            float rise = Mathf.Abs(slope) * half.x;
            if (rise > skin)
            {
                Vector2 start = bodyCenter + Vector2.up * (rise + skin * 2f);
                var contact = physics.BoxCast(start, size, 0f, Vector2.down, rise + skin * 4f, ground);
                if (!IsValidSupportHit(contact, minNormal, scopeRoot) ||
                    contact.collider != support.collider ||
                    Mathf.Abs(contact.point.y - support.point.y - slope * (contact.point.x - support.point.x)) > skin * 2f)
                {
                    return false;
                }
                bodyCenter.y = start.y - contact.distance + seatSkin;
            }

            if (!checkClearance)
                return true;

            overlaps.Clear();
            int count = physics.OverlapBox(bodyCenter + clearanceLift, clearanceSize, 0f, clearance, overlaps);
            overlaps.Clear();
            return count == 0;
        }

        private static void ReadSurfaces(
            List<Collider2D> colliders,
            Transform scopeRoot,
            float skin,
            float minNormal,
            List<SurfaceEdge> surfaces,
            bool upwards)
        {
            float maxSlopeTan = Mathf.Sqrt(Mathf.Max(0f, 1f - minNormal * minNormal)) / minNormal;
            using var shapeBuffer = ShapeScratch.Get(out var shapes);
            for (int c = 0; c < colliders.Count; c++)
            {
                var collider = colliders[c];
                if (!MatchesScope(collider, scopeRoot))
                    continue;
                shapes.Clear();
                collider.GetShapes(shapes);
                var matrix = shapes.localToWorldMatrix;
                for (int i = 0; i < shapes.shapeCount; i++)
                {
                    var shape = shapes.GetShape(i);
                    bool polygon = shape.shapeType == PhysicsShapeType2D.Polygon;
                    if ((!polygon && shape.shapeType != PhysicsShapeType2D.Edges) || shape.vertexCount < 2)
                        continue;

                    // With counter-clockwise polygon winding, right-to-left edges face upward.
                    int count = polygon ? shape.vertexCount : shape.vertexCount - 1;
                    Vector2 a = matrix.MultiplyPoint3x4(shapes.GetShapeVertex(i, 0));
                    for (int edge = 0; edge < count; edge++)
                    {
                        Vector2 b = matrix.MultiplyPoint3x4(shapes.GetShapeVertex(i, (edge + 1) % shape.vertexCount));
                        float dx = b.x - a.x;
                        float absDx = Mathf.Abs(dx);
                        if ((!polygon || (upwards ? dx < 0f : dx > 0f)) &&
                            absDx > 1e-6f &&
                            Mathf.Abs(b.y - a.y) <= absDx * maxSlopeTan + 1e-5f)
                        {
                            surfaces.Add(new SurfaceEdge(collider, a, b, shape.radius, skin, minNormal));
                        }
                        a = b;
                    }
                }
            }
        }

        private readonly struct SurfaceEdge
        {
            internal readonly Collider2D Collider;
            private readonly Vector2 left;
            private readonly Vector2 right;
            internal readonly float Margin;
            internal readonly float Skin;

            internal float MinX => left.x;
            internal float MaxX => right.x;

            internal SurfaceEdge(Collider2D collider, Vector2 a, Vector2 b, float radius, float skin, float minNormal)
            {
                Collider = collider;
                left = a.x <= b.x ? a : b;
                right = a.x <= b.x ? b : a;
                Skin = skin;
                Margin = skin * 2f + radius / minNormal;
            }

            internal bool ContainsX(float x, float tolerance) => x >= MinX - tolerance && x <= MaxX + tolerance;

            internal float HeightAt(float x)
            {
                float span = MaxX - MinX;
                if (span <= 1e-6f) return left.y;
                return Mathf.Lerp(left.y, right.y, (x - MinX) / span);
            }

            internal float InsetX(float x, float tolerance)
            {
                float inset = Mathf.Min(tolerance, (MaxX - MinX) * 0.25f);
                return Mathf.Clamp(x, MinX + inset, MaxX - inset);
            }

            internal bool TryJoin(SurfaceEdge other, float tolerance, out float x)
            {
                x = Mathf.Max(MinX, other.MinX);
                float max = Mathf.Min(MaxX, other.MaxX);
                if (x > max + tolerance) return false;
                float delta = HeightAt(x) - other.HeightAt(x);
                if (Mathf.Abs(delta) <= tolerance) return true;
                float endDelta = HeightAt(max) - other.HeightAt(max);
                if (Mathf.Abs(endDelta) <= tolerance) { x = max; return true; }
                if (x >= max || Mathf.Sign(delta) == Mathf.Sign(endDelta)) return false;
                x = Mathf.Lerp(x, max, delta / (delta - endDelta));
                return true;
            }
        }
    }
}
