using System;
using UnityEngine;

namespace ZeroEngine.Actor.Physics2D
{
    /// <summary>
    /// Bitmask of 2D rectangular arena boundary edges breached by an actor's physics body.
    /// </summary>
    [Flags]
    public enum ContainmentBreachEdges2D
    {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
        Floor = 1 << 2,
        Ceiling = 1 << 3
    }

    /// <summary>
    /// Odin-free serializable configuration for 2D rectangular arena containment bounds and recovery search.
    /// </summary>
    [Serializable]
    public struct ActorContainmentConfig2D
    {
        public Rect LocalPlayableBounds;
        public Vector2 LocalFallbackGroundPoint;
        [Min(0f)] public float SideTolerance;
        [Min(0f)] public float FloorTolerance;
        [Min(0f)] public float CeilingRescueMargin;
        [Min(0.25f)] public float SearchStepX;

        public static ActorContainmentConfig2D Default => new()
        {
            LocalPlayableBounds = new Rect(0f, 0f, 20f, 12f),
            LocalFallbackGroundPoint = new Vector2(10f, 0.05f),
            SideTolerance = ActorContainment2D.DefaultSafeInset,
            FloorTolerance = 0.35f,
            CeilingRescueMargin = 1.5f,
            SearchStepX = 2f
        };

        public ActorContainmentConfig2D Sanitized() => new()
        {
            LocalPlayableBounds = LocalPlayableBounds,
            LocalFallbackGroundPoint = LocalFallbackGroundPoint,
            SideTolerance = SanitizeNonNegative(SideTolerance),
            FloorTolerance = SanitizeNonNegative(FloorTolerance),
            CeilingRescueMargin = SanitizeNonNegative(CeilingRescueMargin),
            SearchStepX = float.IsFinite(SearchStepX) ? Mathf.Max(0.25f, SearchStepX) : 2f
        };

        private static float SanitizeNonNegative(float value) =>
            float.IsFinite(value) && value > 0f ? value : 0f;
    }

    /// <summary>
    /// Generic 2D physics containment helpers: local-to-world bounds projection, edge-accurate breach detection,
    /// outward-only velocity stripping, bounded full-span obstacle-free recovery placement, and overflow-safe
    /// Physics2D overlap filtering.
    /// </summary>
    public static class ActorContainment2D
    {
        public const float DefaultSafeInset = 0.05f;
        public const float DefaultObstacleSkinInset = 0.05f;
        public const float InteriorMargin = 0.02f;
        public const int MaxHorizontalSearchStepsPerRow = 64;
        public const int MaxLiftRows = 8;
        public const float LiftRowStepY = 1.5f;

        private static readonly Collider2D[] OverflowOverlapScratch = new Collider2D[128];

        public static float ComputeEffectiveSafeFloorMargin(float floorTolerance) =>
            float.IsFinite(floorTolerance) && floorTolerance > 0f
                ? Mathf.Min(DefaultSafeInset, floorTolerance)
                : 0f;

        public static Rect TransformRectToWorld(Transform space, Rect localRect)
        {
            if (!space) return localRect;
            Vector3 p00 = space.TransformPoint(new Vector3(localRect.xMin, localRect.yMin, 0f));
            Vector3 p10 = space.TransformPoint(new Vector3(localRect.xMax, localRect.yMin, 0f));
            Vector3 p01 = space.TransformPoint(new Vector3(localRect.xMin, localRect.yMax, 0f));
            Vector3 p11 = space.TransformPoint(new Vector3(localRect.xMax, localRect.yMax, 0f));
            float minX = Mathf.Min(Mathf.Min(p00.x, p10.x), Mathf.Min(p01.x, p11.x));
            float maxX = Mathf.Max(Mathf.Max(p00.x, p10.x), Mathf.Max(p01.x, p11.x));
            float minY = Mathf.Min(Mathf.Min(p00.y, p10.y), Mathf.Min(p01.y, p11.y));
            float maxY = Mathf.Max(Mathf.Max(p00.y, p10.y), Mathf.Max(p01.y, p11.y));
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        public static Vector2 TransformPointToWorld(Transform space, Vector2 localPoint)
        {
            if (!space) return localPoint;
            Vector3 world = space.TransformPoint(new Vector3(localPoint.x, localPoint.y, 0f));
            return new Vector2(world.x, world.y);
        }

        public static bool IsOutsideBounds(
            in Bounds actorBounds,
            in Rect worldBounds,
            float sideTolerance,
            float floorTolerance,
            float ceilingRescueMargin,
            out Vector2 outwardNormal)
        {
            return IsOutsideBounds(
                in actorBounds,
                in worldBounds,
                sideTolerance,
                floorTolerance,
                ceilingRescueMargin,
                out outwardNormal,
                out _);
        }

        public static bool IsOutsideBounds(
            in Bounds actorBounds,
            in Rect worldBounds,
            float sideTolerance,
            float floorTolerance,
            float ceilingRescueMargin,
            out Vector2 outwardNormal,
            out ContainmentBreachEdges2D breachedEdges)
        {
            breachedEdges = ContainmentBreachEdges2D.None;
            outwardNormal = Vector2.zero;
            if (!IsFiniteRect(worldBounds) || !IsFiniteBounds(actorBounds))
                return false;

            float sideTol = SanitizeNonNegative(sideTolerance);
            float floorTol = SanitizeNonNegative(floorTolerance);
            float ceilingMargin = SanitizeNonNegative(ceilingRescueMargin);

            bool outLeft = actorBounds.min.x < worldBounds.xMin - sideTol;
            bool outRight = actorBounds.max.x > worldBounds.xMax + sideTol;
            bool outFloor = actorBounds.min.y < worldBounds.yMin - floorTol;
            bool outCeiling = actorBounds.max.y > worldBounds.yMax + ceilingMargin;

            Vector2 dir = Vector2.zero;
            if (outLeft) { breachedEdges |= ContainmentBreachEdges2D.Left; dir.x -= 1f; }
            if (outRight) { breachedEdges |= ContainmentBreachEdges2D.Right; dir.x += 1f; }
            if (outFloor) { breachedEdges |= ContainmentBreachEdges2D.Floor; dir.y -= 1f; }
            if (outCeiling) { breachedEdges |= ContainmentBreachEdges2D.Ceiling; dir.y += 1f; }

            outwardNormal = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector2.zero;
            return breachedEdges != ContainmentBreachEdges2D.None;
        }

        /// <summary>
        /// Returns true when <paramref name="actorBounds"/> sits comfortably inside <paramref name="worldBounds"/>
        /// for safe-history recording, honoring strict <paramref name="floorTolerance"/> values narrower than
        /// <see cref="DefaultSafeInset"/>.
        /// </summary>
        public static bool IsBoundsSafelyInside(
            in Bounds actorBounds,
            in Rect worldBounds,
            float sideInset = DefaultSafeInset,
            float floorTolerance = DefaultSafeInset)
        {
            if (!IsFiniteRect(worldBounds) || !IsFiniteBounds(actorBounds))
                return false;

            float safeSide = SanitizeNonNegative(sideInset);
            float effectiveFloorMargin = ComputeEffectiveSafeFloorMargin(floorTolerance);
            return actorBounds.min.x >= worldBounds.xMin + safeSide
                && actorBounds.max.x <= worldBounds.xMax - safeSide
                && actorBounds.min.y >= worldBounds.yMin - effectiveFloorMargin
                && actorBounds.max.y <= worldBounds.yMax - safeSide;
        }

        public static Vector2 StripOutwardVelocity(Vector2 velocity, Vector2 outwardNormal)
        {
            if (outwardNormal.x < -0.1f && velocity.x < 0f) velocity.x = 0f;
            if (outwardNormal.x > 0.1f && velocity.x > 0f) velocity.x = 0f;
            if (outwardNormal.y < -0.1f && velocity.y < 0f) velocity.y = 0f;
            if (outwardNormal.y > 0.1f && velocity.y > 0f) velocity.y = 0f;
            return velocity;
        }

        public static Vector2 StripOutwardVelocity(Vector2 velocity, ContainmentBreachEdges2D breachedEdges)
        {
            if ((breachedEdges & ContainmentBreachEdges2D.Left) != 0 && velocity.x < 0f) velocity.x = 0f;
            if ((breachedEdges & ContainmentBreachEdges2D.Right) != 0 && velocity.x > 0f) velocity.x = 0f;
            if ((breachedEdges & ContainmentBreachEdges2D.Floor) != 0 && velocity.y < 0f) velocity.y = 0f;
            if ((breachedEdges & ContainmentBreachEdges2D.Ceiling) != 0 && velocity.y > 0f) velocity.y = 0f;
            return velocity;
        }

        public static Vector2 ComputeRootPositionForFeet(Vector2 feetWorldPos, Vector2 offsetFromRoot, Vector2 outerSize)
        {
            float centerX = feetWorldPos.x - offsetFromRoot.x;
            float centerY = feetWorldPos.y + outerSize.y * 0.5f - offsetFromRoot.y;
            return new Vector2(centerX, centerY);
        }

        /// <summary>
        /// Pure bounded search for a valid obstacle-free root position inside <paramref name="worldBounds"/>:
        /// prefers <paramref name="lastSafeRoot"/>, then widens horizontal stride across the full valid arena span
        /// (at most <see cref="MaxHorizontalSearchStepsPerRow"/> pairs + exact edges per row) across base, lift,
        /// and ceiling-clamped rows. Fails closed (returns false) when oversized or fully blocked.
        /// </summary>
        public static bool TryResolveSafeRootPositionPure(
            Vector2 offsetFromRoot,
            Vector2 outerSize,
            Rect worldBounds,
            bool hasLastSafeRoot,
            Vector2 lastSafeRoot,
            Vector2 worldFallbackGroundPoint,
            float searchStepX,
            float floorTolerance,
            Func<Vector2, Vector2, bool> isCenterSizeBlocked,
            out Vector2 safeRoot)
        {
            if (!IsFiniteVector(offsetFromRoot) || !IsFiniteVector(outerSize)
                || !IsFiniteRect(worldBounds) || !IsFiniteVector(worldFallbackGroundPoint)
                || outerSize.x <= 0f || outerSize.y <= 0f
                || outerSize.x > worldBounds.width - InteriorMargin * 2f
                || outerSize.y > worldBounds.height - InteriorMargin * 2f)
            {
                safeRoot = default;
                return false;
            }

            Vector2 half = outerSize * 0.5f;
            float effectiveFloorMargin = ComputeEffectiveSafeFloorMargin(floorTolerance);
            float minCenterX = worldBounds.xMin + half.x + InteriorMargin;
            float maxCenterX = worldBounds.xMax - half.x - InteriorMargin;
            float minCenterY = worldBounds.yMin + half.y - effectiveFloorMargin;
            float maxCenterY = worldBounds.yMax - half.y - InteriorMargin;
            if (minCenterX > maxCenterX || minCenterY > maxCenterY)
            {
                safeRoot = default;
                return false;
            }

            bool IsCandidateValid(Vector2 candidateRoot)
            {
                if (!IsFiniteVector(candidateRoot)) return false;
                Vector2 center = candidateRoot + offsetFromRoot;
                if (center.x < minCenterX || center.x > maxCenterX
                    || center.y < minCenterY || center.y > maxCenterY)
                {
                    return false;
                }
                return isCenterSizeBlocked == null || !isCenterSizeBlocked(center, outerSize);
            }

            if (hasLastSafeRoot && IsCandidateValid(lastSafeRoot))
            {
                safeRoot = lastSafeRoot;
                return true;
            }

            Vector2 fallbackRoot = ComputeRootPositionForFeet(worldFallbackGroundPoint, offsetFromRoot, outerSize);
            float minRootX = minCenterX - offsetFromRoot.x;
            float maxRootX = maxCenterX - offsetFromRoot.x;
            float minRootY = minCenterY - offsetFromRoot.y;
            float maxRootY = maxCenterY - offsetFromRoot.y;
            fallbackRoot.x = Mathf.Clamp(fallbackRoot.x, minRootX, maxRootX);
            fallbackRoot.y = Mathf.Clamp(fallbackRoot.y, minRootY, maxRootY);

            float step = float.IsFinite(searchStepX) ? Mathf.Max(0.25f, searchStepX) : 2f;
            float leftSpan = Mathf.Max(0f, fallbackRoot.x - minRootX);
            float rightSpan = Mathf.Max(0f, maxRootX - fallbackRoot.x);
            float maxSpanX = Mathf.Max(leftSpan, rightSpan);
            float effectiveStep = maxSpanX > step * MaxHorizontalSearchStepsPerRow
                ? maxSpanX / MaxHorizontalSearchStepsPerRow
                : step;
            int rowSteps = maxSpanX <= 1e-4f
                ? 0
                : Mathf.Min(MaxHorizontalSearchStepsPerRow, Mathf.CeilToInt(maxSpanX / effectiveStep));

            bool TrySearchRow(float rowRootY, out Vector2 resolved)
            {
                Vector2 centerCand = new(fallbackRoot.x, rowRootY);
                if (IsCandidateValid(centerCand))
                {
                    resolved = centerCand;
                    return true;
                }

                for (int i = 1; i <= rowSteps; i++)
                {
                    float dx = i * effectiveStep;
                    float leftX = fallbackRoot.x - dx;
                    if (leftX >= minRootX)
                    {
                        Vector2 leftCand = new(leftX, rowRootY);
                        if (IsCandidateValid(leftCand))
                        {
                            resolved = leftCand;
                            return true;
                        }
                    }

                    float rightX = fallbackRoot.x + dx;
                    if (rightX <= maxRootX)
                    {
                        Vector2 rightCand = new(rightX, rowRootY);
                        if (IsCandidateValid(rightCand))
                        {
                            resolved = rightCand;
                            return true;
                        }
                    }
                }

                Vector2 leftEdgeCand = new(minRootX, rowRootY);
                if (IsCandidateValid(leftEdgeCand))
                {
                    resolved = leftEdgeCand;
                    return true;
                }

                Vector2 rightEdgeCand = new(maxRootX, rowRootY);
                if (IsCandidateValid(rightEdgeCand))
                {
                    resolved = rightEdgeCand;
                    return true;
                }

                resolved = default;
                return false;
            }

            if (TrySearchRow(fallbackRoot.y, out safeRoot))
                return true;

            for (int lift = 1; lift <= MaxLiftRows; lift++)
            {
                float elevatedY = fallbackRoot.y + lift * LiftRowStepY;
                if (elevatedY > maxRootY)
                    break;
                if (TrySearchRow(elevatedY, out safeRoot))
                    return true;
            }

            if (maxRootY > fallbackRoot.y + 0.25f && TrySearchRow(maxRootY, out safeRoot))
                return true;

            safeRoot = default;
            return false;
        }

        /// <summary>
        /// Physics2D-backed wrapper over <see cref="TryResolveSafeRootPositionPure"/> using <paramref name="obstacleMask"/>,
        /// skipping self, ignored collisions/layers, and optionally dynamic bodies, retrying on a larger overflow scratch
        /// buffer and failing closed when saturated.
        /// </summary>
        public static bool TryResolveSafeRootPositionPhysics(
            Collider2D actorCollider,
            Vector2 offsetFromRoot,
            Vector2 outerSize,
            Rect worldBounds,
            LayerMask obstacleMask,
            bool hasLastSafeRoot,
            Vector2 lastSafeRoot,
            Vector2 worldFallbackGroundPoint,
            float searchStepX,
            float floorTolerance,
            Collider2D[] overlapScratch,
            out Vector2 safeRoot,
            bool ignoreDynamicBodies = true)
        {
            if (!actorCollider)
            {
                safeRoot = default;
                return false;
            }

            overlapScratch = overlapScratch != null && overlapScratch.Length > 0
                ? overlapScratch
                : OverflowOverlapScratch;
            PhysicsScene2D physicsScene = actorCollider.gameObject.scene.GetPhysicsScene2D();
            int actorLayer = actorCollider.gameObject.layer;
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(obstacleMask);

            bool ScanOverlapBuffer(Vector2 center, Vector2 querySize, Collider2D[] buffer, out bool truncated)
            {
                int count = physicsScene.OverlapBox(center, querySize, 0f, filter, buffer);
                bool blocked = false;
                for (int i = 0; i < count; i++)
                {
                    Collider2D hit = buffer[i];
                    buffer[i] = null;
                    if (blocked || !hit || hit == actorCollider) continue;
                    if (UnityEngine.Physics2D.GetIgnoreCollision(actorCollider, hit)
                        || UnityEngine.Physics2D.GetIgnoreLayerCollision(actorLayer, hit.gameObject.layer))
                    {
                        continue;
                    }
                    if (ignoreDynamicBodies)
                    {
                        Rigidbody2D hitBody = hit.attachedRigidbody;
                        if (hitBody && hitBody.bodyType == RigidbodyType2D.Dynamic) continue;
                    }
                    blocked = true;
                }
                truncated = count >= buffer.Length;
                return blocked;
            }

            bool IsBlocked(Vector2 center, Vector2 size)
            {
                Vector2 querySize = new(
                    Mathf.Max(0.05f, size.x - DefaultObstacleSkinInset * 2f),
                    Mathf.Max(0.05f, size.y - DefaultObstacleSkinInset * 2f));
                if (ScanOverlapBuffer(center, querySize, overlapScratch, out bool truncated))
                    return true;
                if (!truncated)
                    return false;

                if (!ReferenceEquals(overlapScratch, OverflowOverlapScratch)
                    && overlapScratch.Length < OverflowOverlapScratch.Length)
                {
                    if (ScanOverlapBuffer(center, querySize, OverflowOverlapScratch, out bool overflowTruncated))
                        return true;
                    return overflowTruncated;
                }

                // Buffer saturated without finding a blocker: fail closed so we never place into an unseen obstacle.
                return true;
            }

            return TryResolveSafeRootPositionPure(
                offsetFromRoot,
                outerSize,
                worldBounds,
                hasLastSafeRoot,
                lastSafeRoot,
                worldFallbackGroundPoint,
                searchStepX,
                floorTolerance,
                IsBlocked,
                out safeRoot);
        }

        private static float SanitizeNonNegative(float value) =>
            float.IsFinite(value) && value > 0f ? value : 0f;

        private static bool IsFiniteVector(Vector2 v) => float.IsFinite(v.x) && float.IsFinite(v.y);

        private static bool IsFiniteRect(Rect r) =>
            float.IsFinite(r.xMin) && float.IsFinite(r.xMax)
            && float.IsFinite(r.yMin) && float.IsFinite(r.yMax)
            && r.width > 0f && r.height > 0f;

        private static bool IsFiniteBounds(in Bounds b) =>
            float.IsFinite(b.min.x) && float.IsFinite(b.max.x)
            && float.IsFinite(b.min.y) && float.IsFinite(b.max.y);
    }
}
