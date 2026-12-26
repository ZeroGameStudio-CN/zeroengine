using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>Collision layers, optional room boundary and shapes to ignore at the destination.</summary>
    public readonly struct TeleportLandingOptions2D
    {
        public TeleportLandingOptions2D(LayerMask blockingMask, bool ignoreTriggers = true,
            PolygonCollider2D boundary = null, LayerMask triggerBlockingMask = default,
            Transform ignoredRoot = null, LayerMask ignoredLayers = default)
        {
            BlockingMask = blockingMask;
            IgnoreTriggers = ignoreTriggers;
            Boundary = boundary;
            TriggerBlockingMask = triggerBlockingMask;
            IgnoredRoot = ignoredRoot;
            IgnoredLayers = ignoredLayers;
        }

        public LayerMask BlockingMask { get; }
        public bool IgnoreTriggers { get; }
        public PolygonCollider2D Boundary { get; }
        public LayerMask TriggerBlockingMask { get; }
        public Transform IgnoredRoot { get; }
        public LayerMask IgnoredLayers { get; }

        internal LayerMask QueryBlockingMask => BlockingMask.value & ~IgnoredLayers.value;

        internal bool IsIgnored(Collider2D collider)
        {
            if ((IgnoredLayers.value & (1 << collider.gameObject.layer)) != 0) return true;
            return IgnoredRoot && (collider.transform == IgnoredRoot || collider.transform.IsChildOf(IgnoredRoot));
        }
    }

    /// <summary>Call-site policy for a bounded search around a preferred root position.</summary>
    public readonly struct TeleportLandingSearchPolicy
    {
        public TeleportLandingSearchPolicy(float maximumDistance, int maximumCandidates = 96, float clearance = .02f,
            Vector2 halfPlaneNormal = default, float minimumProjection = 0f, LayerMask downwardFloorMask = default,
            LayerMask terrainMask = default, bool requiresLineOfSight = false)
        {
            MaximumDistance = maximumDistance;
            MaximumCandidates = maximumCandidates;
            Clearance = clearance;
            HalfPlaneNormal = halfPlaneNormal;
            MinimumProjection = minimumProjection;
            DownwardFloorMask = downwardFloorMask;
            TerrainMask = terrainMask;
            RequiresLineOfSight = requiresLineOfSight;
        }

        public float MaximumDistance { get; }
        public int MaximumCandidates { get; }
        public float Clearance { get; }
        // Optional caller region: Dot(normal, rootPosition) >= minimumProjection. Zero disables it.
        public Vector2 HalfPlaneNormal { get; }
        public float MinimumProjection { get; }
        /// <summary>Floor layers that can veto downward travel from the current body position.</summary>
        public LayerMask DownwardFloorMask { get; }
        /// <summary>Layers that bound corrections to the requested space.</summary>
        public LayerMask TerrainMask { get; }
        /// <summary>Also requires an unobstructed route from the current position to the destination.</summary>
        public bool RequiresLineOfSight { get; }
    }

    public readonly struct TeleportLandingSearchReport
    {
        internal TeleportLandingSearchReport(int candidates, int queries, bool limited)
        {
            CandidatesTested = candidates;
            DistanceQueries = queries;
            BudgetExhausted = limited;
        }

        public int CandidatesTested { get; }
        public int DistanceQueries { get; }
        public bool BudgetExhausted { get; }
    }

    /// <summary>Main-thread placement queries for an existing 2D physics body.</summary>
    public static class TeleportLanding2D
    {
        // Synchronous main-thread scratch. Candidate order is independent of Unity's random state.
        private const int LandingCandidateCapacity = 256;
        private const int LandingOverlapCapacity = 128;
        private static readonly Vector2[] LandingCandidates = new Vector2[LandingCandidateCapacity];
        private static readonly float[] LandingCandidateCosts = new float[LandingCandidateCapacity];
        private static readonly Collider2D[] SearchOverlaps = new Collider2D[LandingOverlapCapacity];
        private static readonly RaycastHit2D[] PathHits = new RaycastHit2D[LandingOverlapCapacity];
        private static readonly Collider2D[] LandingOverlaps = new Collider2D[64];
        private static readonly List<Bounds> BodyShapeBounds = new(4);
        private static readonly List<Vector2> BoundaryPathPoints = new(8);
        private static readonly PhysicsShapeGroup2D LandingProbeShapes = new(4, 16);
        private static readonly PhysicsShapeGroup2D CommitBodyShapes = new(16, 128);
        private static readonly PhysicsShapeGroup2D CommitHitShapes = new(16, 128);
        private static readonly Vec2D[] CommitShapeVertsA = new Vec2D[TeleportCspaceGeometry2D.MaxHullInput];
        private static readonly Vec2D[] CommitShapeVertsB = new Vec2D[TeleportCspaceGeometry2D.MaxHullInput];
        private static readonly Vec2D[] CommitMinkowskiVerts = new Vec2D[TeleportCspaceGeometry2D.MaxHullInput * 2 + 4];

        /// <summary>
        /// Finds a nearby root position that fits the live collider in its physics scene.
        /// The search restores the actor's original pose. The caller supplies the requested point,
        /// the search budget and any terrain or room constraints.
        /// </summary>
        public static bool TryFind(Transform root, Collider2D body, Vector2 preferred,
            TeleportLandingOptions2D options, TeleportLandingSearchPolicy policy,
            out Vector2 safePosition, out TeleportLandingSearchReport report)
        {
            safePosition = preferred;
            report = default;
            if (!root || !body || !body.isActiveAndEnabled || options.BlockingMask.value == 0 ||
                body.transform != root && !body.transform.IsChildOf(root) ||
                body.attachedRigidbody && !body.attachedRigidbody.simulated ||
                !IsFinite(preferred.x) || !IsFinite(preferred.y) ||
                !IsFinite(policy.MaximumDistance) || policy.MaximumDistance < 0f ||
                !IsFinite(policy.Clearance) || policy.Clearance < 0f ||
                !IsFinite(policy.HalfPlaneNormal.x) || !IsFinite(policy.HalfPlaneNormal.y) ||
                !IsFinite(policy.HalfPlaneNormal.sqrMagnitude) || !IsFinite(policy.MinimumProjection) ||
                policy.MaximumCandidates < 1 || policy.MaximumCandidates > LandingCandidateCapacity ||
                policy.RequiresLineOfSight && policy.TerrainMask.value == 0)
                return false;

            Scene bodyScene = body.gameObject.scene;
            if (!bodyScene.IsValid() || !bodyScene.isLoaded) return false;
            PhysicsScene2D physicsScene = bodyScene.GetPhysicsScene2D();
            if (!physicsScene.IsValid()) return false;

            Physics2D.SyncTransforms();
            Bounds originalBounds = GetBodyBounds(body);
            if (originalBounds.size.x <= 0f || originalBounds.size.y <= 0f) return false;
            Vector2 originalRoot = root.position;
            Vector2 envelopeOffset = (Vector2)originalBounds.center - originalRoot;
            Vector2 envelopeSize = (Vector2)originalBounds.size;
            float clearance = Mathf.Max(.001f, policy.Clearance);
            float positionTolerance = Mathf.Max(.0001f, Mathf.Max(Mathf.Abs(preferred.x), Mathf.Abs(preferred.y)) * .0000001f);
            float maxDistanceSq = (policy.MaximumDistance + positionTolerance) * (policy.MaximumDistance + positionTolerance);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(options.QueryBlockingMask);
            filter.useTriggers = true;
            bool constrainDownwardLandings = policy.DownwardFloorMask.value != 0;
            var floorFilter = new ContactFilter2D { useTriggers = false };
            floorFilter.SetLayerMask(policy.DownwardFloorMask);
            floorFilter.SetNormalAngle(45f, 135f);
            bool constrainCorrections = policy.TerrainMask.value != 0;
            var terrainFilter = new ContactFilter2D { useTriggers = true };
            terrainFilter.SetLayerMask(policy.TerrainMask);
            Vector2 originalCentre = originalBounds.center;
            Vector2 requestedCentre = preferred + envelopeOffset;
            int candidateCount = 0, examined = 0, queries = 0;
            bool limited = false, seedsAdded = false;
            float planeLength = policy.HalfPlaneNormal.magnitude;
            Vector2 planeNormal = planeLength > .000001f ? policy.HalfPlaneNormal / planeLength : Vector2.zero;
            float minimumProjection = planeLength > .000001f ? policy.MinimumProjection / planeLength : 0f;
            GameObject probeObject = null;
            Rigidbody2D probeBody = null;
            CustomCollider2D probe = null;
            if (constrainCorrections)
            {
                int hits = physicsScene.OverlapPoint(requestedCentre, terrainFilter, SearchOverlaps);
                bool insideTerrain = hits == SearchOverlaps.Length;
                for (int i = 0; i < hits && !insideTerrain; i++)
                    insideTerrain = IsObstacle(SearchOverlaps[i]);
                System.Array.Clear(SearchOverlaps, 0, hits);
                if (insideTerrain || policy.RequiresLineOfSight && HasObstruction(originalCentre, requestedCentre, terrainFilter))
                    return false;
            }

            AddCandidate(preferred);
            if (planeLength > .000001f)
            {
                float deficit = minimumProjection - Vector2.Dot(planeNormal, preferred);
                if (deficit > 0f) AddCandidate(preferred + planeNormal * deficit);
            }

            try
            {
                while (examined < candidateCount && examined < policy.MaximumCandidates)
                {
                    int nearest = examined;
                    for (int i = examined + 1; i < candidateCount; i++)
                        if (LandingCandidateCosts[i] < LandingCandidateCosts[nearest] ||
                            LandingCandidateCosts[i] == LandingCandidateCosts[nearest] &&
                            (LandingCandidates[i].y > LandingCandidates[nearest].y ||
                             LandingCandidates[i].y == LandingCandidates[nearest].y &&
                             LandingCandidates[i].x < LandingCandidates[nearest].x)) nearest = i;
                    Swap(examined, nearest);
                    Vector2 candidate = LandingCandidates[examined++];
                    Vector2 centre = candidate + envelopeOffset;
                    Vector2 half = envelopeSize * .5f + Vector2.one * clearance;
                    bool clear = IsLandingEnvelopeInsideBoundary(centre, half, options.Boundary);
                    if (!clear) AddBoundaryCandidates(centre, half);

                    int count = physicsScene.OverlapBox(centre, half * 2f, 0f, filter, SearchOverlaps);
                    if (count == SearchOverlaps.Length)
                    {
                        // A truncated broad phase cannot establish a clear landing.
                        limited = true;
                        clear = false;
                        System.Array.Clear(SearchOverlaps, 0, count);
                        count = 0;
                    }

                    bool probePositioned = false;
                    for (int i = 0; i < count; i++)
                    {
                        var obstacle = SearchOverlaps[i];
                        if (!IsObstacle(obstacle) || options.IgnoreTriggers && obstacle.isTrigger &&
                            !IsLayerInMask(obstacle.gameObject.layer, options.TriggerBlockingMask)) continue;

                        // Pose-override Distance requires Rigidbody2D on BOTH inputs. Use a
                        // short-lived exact-shape probe so static walls and bodies work too.
                        if (!probe && !PrepareProbe())
                        {
                            report = new TeleportLandingSearchReport(examined, queries, limited);
                            return false;
                        }
                        if (!probePositioned) { probeBody.position = candidate; probePositioned = true; }
                        var separation = Physics2D.Distance(probe, obstacle);
                        queries++;
                        if (!separation.isValid) { clear = false; continue; }
                        if (separation.distance >= clearance - .0001f) continue;
                        clear = false;
                        // A signed distance/normal alone can be uninformative for deeply
                        // overlapping polygon cores. Generate fully separated candidates,
                        // instead of repeatedly pushing in both directions inside a wall.
                        var obstacleBounds = GetBodyBounds(obstacle);
                        AddSeparatedProjection(candidate, obstacle, obstacleBounds, separation.normal);
                        AddSeparatedProjection(candidate, obstacle, obstacleBounds, -separation.normal);
                        float padding = clearance + Physics2D.defaultContactOffset * 2f + .002f;
                        Vector2 bodyHalf = envelopeSize * .5f;
                        AddCandidate(new Vector2(obstacleBounds.min.x - bodyHalf.x - padding - envelopeOffset.x, candidate.y));
                        AddCandidate(new Vector2(obstacleBounds.max.x + bodyHalf.x + padding - envelopeOffset.x, candidate.y));
                        AddCandidate(new Vector2(candidate.x, obstacleBounds.min.y - bodyHalf.y - padding - envelopeOffset.y));
                        AddCandidate(new Vector2(candidate.x, obstacleBounds.max.y + bodyHalf.y + padding - envelopeOffset.y));
                    }
                    System.Array.Clear(SearchOverlaps, 0, count);
                    if (clear && constrainDownwardLandings && centre.y < originalCentre.y - positionTolerance)
                        clear = !HasObstruction(originalCentre, centre, floorFilter);

                    if (clear && constrainCorrections)
                    {
                        clear = !HasObstruction(requestedCentre, centre, terrainFilter) &&
                            (!policy.RequiresLineOfSight || !HasObstruction(originalCentre, centre, terrainFilter));
                    }

                    if (clear)
                        clear = TryCheckPosition(root, body, candidate, options, commit: false, out _);
                    if (!clear)
                    {
                        // Prefer geometric correction before spending the remaining budget on ring seeds.
                        if (!seedsAdded && (examined == candidateCount || examined >= Mathf.Min(16, Mathf.Max(1, policy.MaximumCandidates / 2))))
                        { AddFallbackSeeds(); seedsAdded = true; }
                        continue;
                    }

                    safePosition = candidate;
                    report = new TeleportLandingSearchReport(examined, queries, limited);
                    return true;
                }

                report = new TeleportLandingSearchReport(examined, queries,
                    limited || examined < candidateCount);
                return false;
            }
            finally
            {
                System.Array.Clear(SearchOverlaps, 0, SearchOverlaps.Length);
                LandingProbeShapes.Clear();
                if (probeObject)
                {
                    if (probe) probe.enabled = false;
                    if (probeBody) probeBody.simulated = false;
                    probeObject.SetActive(false);
                    if (Application.isPlaying) Object.Destroy(probeObject);
                    else Object.DestroyImmediate(probeObject);
                }
            }

            bool IsObstacle(Collider2D collider) =>
                collider && collider != body && collider != probe && collider.transform != root &&
                !collider.transform.IsChildOf(root) && !options.IsIgnored(collider);

            bool HasObstruction(Vector2 from, Vector2 to, ContactFilter2D pathFilter)
            {
                Vector2 displacement = to - from;
                float distance = displacement.magnitude;
                if (distance <= positionTolerance) return false;

                int count = physicsScene.Raycast(from, displacement / distance, distance, pathFilter, PathHits);
                try
                {
                    if (count == PathHits.Length) return true;
                    for (int i = 0; i < count; i++)
                        if (IsObstacle(PathHits[i].collider)) return true;
                    return false;
                }
                finally
                {
                    System.Array.Clear(PathHits, 0, count);
                }
            }

            bool PrepareProbe()
            {
                if (body.GetShapes(LandingProbeShapes) == 0) return false;
                // Physics shapes are in their attached rigid body's local coordinates
                // (world coordinates for a static collider). Preserve all baked scale,
                // rotation, offsets and radii, expressing vertices relative to the root.
                var toWorld = LandingProbeShapes.localToWorldMatrix;
                for (int shapeIndex = 0; shapeIndex < LandingProbeShapes.shapeCount; shapeIndex++)
                {
                    var shape = LandingProbeShapes.GetShape(shapeIndex);
                    for (int vertex = 0; vertex < shape.vertexCount; vertex++)
                        LandingProbeShapes.SetShapeVertex(shapeIndex, vertex,
                            (Vector2)toWorld.MultiplyPoint3x4(LandingProbeShapes.GetShapeVertex(shapeIndex, vertex)) - originalRoot);
                    if (shape.useAdjacentStart || shape.useAdjacentEnd)
                        LandingProbeShapes.SetShapeAdjacentVertices(shapeIndex, shape.useAdjacentStart, shape.useAdjacentEnd,
                            (Vector2)toWorld.MultiplyPoint3x4(shape.adjacentStart) - originalRoot,
                            (Vector2)toWorld.MultiplyPoint3x4(shape.adjacentEnd) - originalRoot);
                }
                LandingProbeShapes.localToWorldMatrix = Matrix4x4.identity;
                probeObject = new GameObject("TeleportLandingProbe") { hideFlags = HideFlags.HideAndDontSave, layer = 2 };
                probeObject.SetActive(false);
                if (physicsScene != Physics2D.defaultPhysicsScene)
                    SceneManager.MoveGameObjectToScene(probeObject, bodyScene);
                probeObject.transform.position = originalRoot;
                probeBody = probeObject.AddComponent<Rigidbody2D>();
                probeBody.bodyType = RigidbodyType2D.Kinematic;
                probeBody.gravityScale = 0f;
                probe = probeObject.AddComponent<CustomCollider2D>();
                probe.isTrigger = true;
                probe.excludeLayers = ~0;
                probe.layerOverridePriority = int.MaxValue;
                probe.callbackLayers = 0;
                probe.contactCaptureLayers = 0;
                probe.SetCustomShapes(LandingProbeShapes);
                probeObject.SetActive(true);
                Physics2D.SyncTransforms();
                var copiedBounds = GetBodyBounds(probe);
                // Fail closed if an engine/API change cannot preserve the source shape.
                return ((Vector2)copiedBounds.center - (Vector2)originalBounds.center).sqrMagnitude < .000025f &&
                       ((Vector2)copiedBounds.size - (Vector2)originalBounds.size).sqrMagnitude < .000025f;
            }

            void AddSeparatedProjection(Vector2 from, Collider2D obstacle, Bounds bounds, Vector2 direction)
            {
                if (direction.sqrMagnitude < .000001f) return;
                direction.Normalize();
                Vector2 relative = from - preferred;
                float along = Vector2.Dot(relative, direction);
                float available = -along + Mathf.Sqrt(Mathf.Max(0f, along * along + maxDistanceSq - relative.sqrMagnitude));
                float acrossPlane = Vector2.Dot(planeNormal, direction);
                if (planeLength > .000001f && acrossPlane < -.000001f)
                    available = Mathf.Min(available, Mathf.Max(0f,
                        (Vector2.Dot(planeNormal, from) - minimumProjection) / -acrossPlane));
                if (available <= positionTolerance) return;
                Vector2 combinedHalf = (Vector2)bounds.extents + envelopeSize * .5f;
                float upper = Vector2.Dot((Vector2)bounds.center - (from + envelopeOffset), direction)
                    + Mathf.Abs(direction.x) * combinedHalf.x + Mathf.Abs(direction.y) * combinedHalf.y
                    + clearance + Physics2D.defaultContactOffset * 2f + .002f;
                upper = Mathf.Min(upper, available);
                if (upper <= positionTolerance) return;
                try
                {
                    if (!Clears(upper)) return;
                    float lower = 0f;
                    // A bounded line search refines an actually clear endpoint. Concave
                    // geometry may have earlier free intervals; global optimality is not assumed.
                    for (int step = 0; step < 10 && upper - lower > positionTolerance; step++)
                    {
                        float middle = (lower + upper) * .5f;
                        if (Clears(middle)) upper = middle; else lower = middle;
                    }
                    AddCandidate(from + direction * upper);
                }
                finally { probeBody.position = from; }

                bool Clears(float distance)
                {
                    probeBody.position = from + direction * distance;
                    var separation = Physics2D.Distance(probe, obstacle);
                    queries++;
                    return separation.isValid && separation.distance >= clearance - .0001f;
                }
            }

            void AddCandidate(Vector2 position)
            {
                if (!IsFinite(position.x) || !IsFinite(position.y) ||
                    planeLength > .000001f && Vector2.Dot(planeNormal, position) < minimumProjection - .0001f) return;
                if (policy.MaximumDistance == 0f && position != preferred) return;
                float cost = (position - preferred).sqrMagnitude;
                if (cost > maxDistanceSq + .00001f) return;
                for (int i = 0; i < candidateCount; i++)
                    if ((LandingCandidates[i] - position).sqrMagnitude < .000001f) return;
                if (candidateCount == LandingCandidateCapacity) { limited = true; return; }
                LandingCandidates[candidateCount] = position;
                LandingCandidateCosts[candidateCount++] = cost;
            }

            void AddFallbackSeeds()
            {
                float firstRadius = Mathf.Max(.1f, Mathf.Min(envelopeSize.x, envelopeSize.y) * .5f);
                for (float radius = firstRadius; radius < policy.MaximumDistance; radius *= 2f) AddRing(radius);
                if (policy.MaximumDistance > 0f) AddRing(policy.MaximumDistance);
            }

            void AddRing(float radius)
            {
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * (Mathf.PI * .25f);
                    AddCandidate(preferred + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
                }
            }

            void AddBoundaryCandidates(Vector2 centre, Vector2 half)
            {
                var boundary = options.Boundary;
                if (!boundary) return;
                try
                {
                    for (int path = 0; path < boundary.pathCount; path++)
                    {
                        int count = boundary.GetPath(path, BoundaryPathPoints);
                        for (int i = 0; i < count; i++)
                        {
                            Vector2 a = boundary.transform.TransformPoint(BoundaryPathPoints[i] + boundary.offset);
                            Vector2 b = boundary.transform.TransformPoint(BoundaryPathPoints[(i + 1) % count] + boundary.offset);
                            Vector2 edge = b - a;
                            if (edge.sqrMagnitude < .000001f) continue;
                            Vector2 normal = new Vector2(-edge.y, edge.x).normalized;
                            float support = Mathf.Abs(normal.x) * half.x + Mathf.Abs(normal.y) * half.y + .001f;
                            Vector2 closest = a + edge * Mathf.Clamp01(Vector2.Dot(centre - a, edge) / edge.sqrMagnitude);
                            AddCandidate(closest + normal * support - envelopeOffset);
                            AddCandidate(closest - normal * support - envelopeOffset);
                        }
                    }
                }
                finally { BoundaryPathPoints.Clear(); }
            }
        }

        private static void Swap(int a, int b)
        {
            (LandingCandidates[a], LandingCandidates[b]) = (LandingCandidates[b], LandingCandidates[a]);
            (LandingCandidateCosts[a], LandingCandidateCosts[b]) = (LandingCandidateCosts[b], LandingCandidateCosts[a]);
        }

        private static bool IsLandingEnvelopeInsideBoundary(Vector2 centre, Vector2 half, PolygonCollider2D boundary)
        {
            if (!boundary) return true;
            if (!ContainsBoundaryPoint(boundary, centre) ||
                !ContainsBoundaryPoint(boundary, centre + half) || !ContainsBoundaryPoint(boundary, centre - half) ||
                !ContainsBoundaryPoint(boundary, centre + new Vector2(half.x, -half.y)) ||
                !ContainsBoundaryPoint(boundary, centre + new Vector2(-half.x, half.y))) return false;

            // Corners alone miss concave notches and holes enclosed by the body envelope.
            Vector2 minimum = centre - half + Vector2.one * .0001f;
            Vector2 maximum = centre + half - Vector2.one * .0001f;
            try
            {
                for (int path = 0; path < boundary.pathCount; path++)
                {
                    int count = boundary.GetPath(path, BoundaryPathPoints);
                    for (int i = 0; i < count; i++)
                    {
                        Vector2 a = boundary.transform.TransformPoint(BoundaryPathPoints[i] + boundary.offset);
                        Vector2 b = boundary.transform.TransformPoint(BoundaryPathPoints[(i + 1) % count] + boundary.offset);
                        float start = 0f, end = 1f;
                        Vector2 delta = b - a;
                        if (Clip(a.x, delta.x, minimum.x, maximum.x, ref start, ref end) &&
                            Clip(a.y, delta.y, minimum.y, maximum.y, ref start, ref end)) return false;
                    }
                }
                return true;
            }
            finally { BoundaryPathPoints.Clear(); }
        }

        private static bool Clip(float origin, float delta, float minimum, float maximum, ref float start, ref float end)
        {
            if (Mathf.Abs(delta) < .000001f) return origin > minimum && origin < maximum;
            float first = (minimum - origin) / delta, last = (maximum - origin) / delta;
            if (first > last) (first, last) = (last, first);
            start = Mathf.Max(start, first);
            end = Mathf.Min(end, last);
            return start <= end;
        }

        /// <summary>Gets the complete world-space physical shape envelope, including edge radii.</summary>
        public static Bounds GetBodyBounds(Collider2D body)
        {
            if (!body || !body.isActiveAndEnabled) return default;
            try
            {
                return body.GetShapeBounds(BodyShapeBounds, useRadii: true, useWorldSpace: true);
            }
            finally
            {
                BodyShapeBounds.Clear();
            }
        }

        /// <summary>
        /// Commits an instant position only when the live body clears the requested blockers
        /// and active boundary. Failed validation restores the exact pose before simulation.
        /// </summary>
        public static bool TrySet(
            Transform root,
            Collider2D body,
            Vector2 position,
            TeleportLandingOptions2D options,
            out string failureReason) =>
            TryCheckPosition(root, body, position, options, commit: true, captureFailureReason: true, out failureReason);

        internal static int LiveGeometricClearanceCallCount;

        internal static void TransformLocalPointWithOffsetDouble(
            in Matrix4x4 matrix, Vector2 localPoint, Vector2 offset, out double worldX, out double worldY)
        {
            double lx = (double)localPoint.x + offset.x;
            double ly = (double)localPoint.y + offset.y;
            worldX = (double)matrix.m00 * lx + (double)matrix.m01 * ly + matrix.m03;
            worldY = (double)matrix.m10 * lx + (double)matrix.m11 * ly + matrix.m13;
        }

        internal static bool TrySetNoAlloc(
            Transform root,
            Collider2D body,
            Vector2 position,
            TeleportLandingOptions2D options,
            float requiredClearance = 0f,
            bool exactRootMatch = false,
            int strictHalfPlaneSign = 0,
            float halfPlaneOriginX = 0f) =>
            TryCheckPosition(root, body, position, options, commit: true, captureFailureReason: false,
                requiredClearance, exactRootMatch, strictHalfPlaneSign, halfPlaneOriginX, out _);

        private static bool TryCheckPosition(Transform root, Collider2D body, Vector2 position,
            TeleportLandingOptions2D options, bool commit, out string failureReason) =>
            TryCheckPosition(root, body, position, options, commit, captureFailureReason: true, 0f, false, 0, 0f, out failureReason);

        private static bool TryCheckPosition(Transform root, Collider2D body, Vector2 position,
            TeleportLandingOptions2D options, bool commit, bool captureFailureReason, out string failureReason) =>
            TryCheckPosition(root, body, position, options, commit, captureFailureReason, 0f, false, 0, 0f, out failureReason);

        private static bool TryCheckPosition(Transform root, Collider2D body, Vector2 position,
            TeleportLandingOptions2D options, bool commit, bool captureFailureReason, float requiredClearance,
            bool exactRootMatch, int strictHalfPlaneSign, float halfPlaneOriginX, out string failureReason)
        {
            failureReason = captureFailureReason ? "body_unavailable" : string.Empty;
            if (!root || !body || !body.isActiveAndEnabled ||
                body.transform != root && !body.transform.IsChildOf(root) ||
                body.attachedRigidbody && !body.attachedRigidbody.simulated)
                return false;
            if (captureFailureReason) failureReason = "invalid_position";
            if (!IsFinite(position.x) || !IsFinite(position.y)) return false;
            if (!IsFinite(requiredClearance) || requiredClearance < 0f) return false;
            Vector3 originalPosition = root.position;
            Vector3 originalLocalPosition = root.localPosition;
            Transform originalParent = root.parent;
            if (!IsFinite(originalPosition.x) || !IsFinite(originalPosition.y) || !IsFinite(originalPosition.z))
                return false;
            if (captureFailureReason) failureReason = "missing_blocking_mask";
            if (options.BlockingMask.value == 0) return false;

            Scene bodyScene = body.gameObject.scene;
            if (!bodyScene.IsValid() || !bodyScene.isLoaded) return false;
            PhysicsScene2D physicsScene = bodyScene.GetPhysicsScene2D();
            if (!physicsScene.IsValid()) return false;

            bool committed = false;
            try
            {
                var finalPosition = originalPosition;
                finalPosition.x = position.x;
                finalPosition.y = position.y;
                root.position = finalPosition;
                Physics2D.SyncTransforms();

                if (exactRootMatch && (root.position.x != position.x || root.position.y != position.y))
                {
                    if (captureFailureReason) failureReason = "root_quantization_drift";
                    return false;
                }
                if (strictHalfPlaneSign != 0 &&
                    ((double)root.position.x - halfPlaneOriginX) * strictHalfPlaneSign < 0.0)
                {
                    if (captureFailureReason) failureReason = "half_plane_violated";
                    return false;
                }
                if (requiredClearance > 0f &&
                    (Mathf.Abs(root.position.x - position.x) > 1e-5f || Mathf.Abs(root.position.y - position.y) > 1e-5f))
                {
                    if (captureFailureReason) failureReason = "root_quantization_drift";
                    return false;
                }

                Bounds bounds = GetBodyBounds(body);
                if (captureFailureReason) failureReason = "invalid_body_bounds";
                if (bounds.size.x <= 0f || bounds.size.y <= 0f) return false;
                if (captureFailureReason) failureReason = "outside_active_boundary";
                if (requiredClearance > 0f)
                {
                    if (options.Boundary && !IsLiveBodyInsideBoundaryDouble(body, requiredClearance, options.Boundary))
                        return false;
                }
                else
                {
                    if (!IsLandingEnvelopeInsideBoundary(bounds.center, bounds.extents, options.Boundary))
                        return false;
                }

                var filter = new ContactFilter2D();
                filter.SetLayerMask(options.QueryBlockingMask);
                filter.useTriggers = true;
                int count = requiredClearance > 0f
                    ? physicsScene.OverlapBox(bounds.center, (Vector2)bounds.size + Vector2.one * (requiredClearance * 2f + 0.002f), 0f, filter, LandingOverlaps)
                    : body.Overlap(filter, LandingOverlaps);
                if (captureFailureReason) failureReason = "landing_overlap_limit";
                if (count >= LandingOverlaps.Length) return false;
                float minAllowedDistance = requiredClearance > 0f ? requiredClearance - 1e-4f : 0f;
                for (int i = 0; i < count; i++)
                {
                    var hit = LandingOverlaps[i];
                    if (!hit || hit == body || hit.transform == root || hit.transform.IsChildOf(root)) continue;
                    if (options.IsIgnored(hit)) continue;
                    if (options.IgnoreTriggers && hit.isTrigger && !IsLayerInMask(hit.gameObject.layer, options.TriggerBlockingMask)) continue;
                    var separation = body.Distance(hit);
                    if (!separation.isValid)
                    {
                        if (captureFailureReason) failureReason = "blocked_by:" + hit.name;
                        return false;
                    }
                    if (requiredClearance > 0f)
                    {
                        if ((separation.isOverlapped || separation.distance < minAllowedDistance) &&
                            !HasLiveGeometricClearance(body, hit, minAllowedDistance))
                        {
                            if (captureFailureReason) failureReason = "blocked_by:" + hit.name;
                            return false;
                        }
                    }
                    else if (separation.isOverlapped)
                    {
                        if (captureFailureReason) failureReason = "blocked_by:" + hit.name;
                        return false;
                    }
                }

                committed = commit;
                failureReason = string.Empty;
                return true;
            }
            catch (System.Exception exception)
            {
                if (captureFailureReason) failureReason = "landing_validation_failed:" + exception.Message;
                return false;
            }
            finally
            {
                System.Array.Clear(LandingOverlaps, 0, LandingOverlaps.Length);
                CommitBodyShapes.Clear();
                CommitHitShapes.Clear();
                if (!committed && root)
                {
                    if (root.parent == originalParent)
                        root.localPosition = originalLocalPosition;
                    else
                        root.position = originalPosition;
                    Physics2D.SyncTransforms();
                }
            }
        }

        private static bool IsLiveBodyInsideBoundaryDouble(Collider2D body, double requiredClearance, PolygonCollider2D boundary)
        {
            CommitBodyShapes.Clear();
            int sc = body.GetShapes(CommitBodyShapes);
            if (sc <= 0) return false;

            Matrix4x4 bodyToWorld = CommitBodyShapes.localToWorldMatrix;
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            for (int s = 0; s < sc; s++)
            {
                PhysicsShape2D sh = CommitBodyShapes.GetShape(s);
                double r = System.Math.Max(0.0, (double)sh.radius);
                for (int vi = 0; vi < sh.vertexCount; vi++)
                {
                    Vector3 w = bodyToWorld.MultiplyPoint3x4(CommitBodyShapes.GetShapeVertex(s, vi));
                    double x0 = w.x - r, x1 = w.x + r;
                    double y0 = w.y - r, y1 = w.y + r;
                    if (x0 < minX) minX = x0;
                    if (x1 > maxX) maxX = x1;
                    if (y0 < minY) minY = y0;
                    if (y1 > maxY) maxY = y1;
                }
            }
            if (maxX < minX || maxY < minY) return false;

            double pad = System.Math.Max(0.0, requiredClearance - 1e-5);
            double eMinX = minX - pad, eMaxX = maxX + pad;
            double eMinY = minY - pad, eMaxY = maxY + pad;
            double eCx = 0.5 * (eMinX + eMaxX);
            double eCy = 0.5 * (eMinY + eMaxY);

            Matrix4x4 bm = boundary.transform.localToWorldMatrix;
            Vector2 bOff = boundary.offset;

            bool cIn = false, llIn = false, lrIn = false, urIn = false, ulIn = false;
            bool cOn = false, llOn = false, lrOn = false, urOn = false, ulOn = false;
            double clipMinX = eMinX + 1e-4, clipMaxX = eMaxX - 1e-4;
            double clipMinY = eMinY + 1e-4, clipMaxY = eMaxY - 1e-4;

            try
            {
                for (int path = 0; path < boundary.pathCount; path++)
                {
                    int count = boundary.GetPath(path, BoundaryPathPoints);
                    if (count < 3) continue;
                    for (int i = 0, j = count - 1; i < count; j = i++)
                    {
                        TransformLocalPointWithOffsetDouble(bm, BoundaryPathPoints[j], bOff, out double ax, out double ay);
                        TransformLocalPointWithOffsetDouble(bm, BoundaryPathPoints[i], bOff, out double bx, out double by);

                        StepRayCastDouble(eCx, eCy, ax, ay, bx, by, ref cIn, ref cOn);
                        StepRayCastDouble(eMinX, eMinY, ax, ay, bx, by, ref llIn, ref llOn);
                        StepRayCastDouble(eMaxX, eMinY, ax, ay, bx, by, ref lrIn, ref lrOn);
                        StepRayCastDouble(eMaxX, eMaxY, ax, ay, bx, by, ref urIn, ref urOn);
                        StepRayCastDouble(eMinX, eMaxY, ax, ay, bx, by, ref ulIn, ref ulOn);

                        if (clipMaxX > clipMinX && clipMaxY > clipMinY)
                        {
                            double start = 0.0, end = 1.0;
                            if (ClipDouble(ax, bx - ax, clipMinX, clipMaxX, ref start, ref end) &&
                                ClipDouble(ay, by - ay, clipMinY, clipMaxY, ref start, ref end))
                                return false;
                        }
                    }
                }
                return (cIn || cOn) && (llIn || llOn) && (lrIn || lrOn) && (urIn || urOn) && (ulIn || ulOn);
            }
            finally
            {
                BoundaryPathPoints.Clear();
            }
        }

        private static void StepRayCastDouble(
            double px, double py, double ax, double ay, double bx, double by,
            ref bool inside, ref bool onEdge)
        {
            double ex = bx - ax, ey = by - ay;
            double rx = px - ax, ry = py - ay;
            double cross = ex * ry - ey * rx;
            double lenSqr = ex * ex + ey * ey;
            if (lenSqr > 1e-18 && cross * cross <= 1e-18 * lenSqr)
            {
                double dot = (px - ax) * (px - bx) + (py - ay) * (py - by);
                if (dot <= 1e-12)
                {
                    onEdge = true;
                    return;
                }
            }
            if ((ay > py) != (by > py) && px < ax + (py - ay) * ex / ey)
                inside = !inside;
        }

        private static bool ClipDouble(double origin, double delta, double minimum, double maximum, ref double start, ref double end)
        {
            if (System.Math.Abs(delta) < 1e-9) return origin > minimum && origin < maximum;
            double first = (minimum - origin) / delta, last = (maximum - origin) / delta;
            if (first > last) (first, last) = (last, first);
            if (first > start) start = first;
            if (last < end) end = last;
            return start <= end;
        }

        private static bool HasLiveGeometricClearance(Collider2D body, Collider2D hit, double minAllowedDistance)
        {
            LiveGeometricClearanceCallCount++;
            CommitBodyShapes.Clear();
            CommitHitShapes.Clear();
            int bodyCount = body.GetShapes(CommitBodyShapes);
            int hitCount = hit.GetShapes(CommitHitShapes);
            if (bodyCount <= 0 || hitCount <= 0) return false;

            Matrix4x4 bodyToWorld = CommitBodyShapes.localToWorldMatrix;
            Matrix4x4 hitToWorld = CommitHitShapes.localToWorldMatrix;
            Vec2D origin = new Vec2D(body.bounds.center.x, body.bounds.center.y);

            for (int bs = 0; bs < bodyCount; bs++)
            {
                PhysicsShape2D bShape = CommitBodyShapes.GetShape(bs);
                int bVc = bShape.vertexCount;
                if (bVc <= 0) return false;
                double bRad = System.Math.Max(0.0, (double)bShape.radius);

                int bSubCount = bShape.shapeType == PhysicsShapeType2D.Edges && bVc >= 2 ? bVc - 1 : 1;
                for (int bSub = 0; bSub < bSubCount; bSub++)
                {
                    if (!TryBuildCommitPrimitive(CommitBodyShapes, bs, bShape, bSub, bodyToWorld, origin, negate: true,
                            CommitShapeVertsA, bRad, out ConvexPrimitive2D negBodyPrim))
                        return false;

                    for (int hs = 0; hs < hitCount; hs++)
                    {
                        PhysicsShape2D hShape = CommitHitShapes.GetShape(hs);
                        int hVc = hShape.vertexCount;
                        if (hVc <= 0) return false;
                        double hRad = System.Math.Max(0.0, (double)hShape.radius);

                        int hSubCount = hShape.shapeType == PhysicsShapeType2D.Edges && hVc >= 2 ? hVc - 1 : 1;
                        for (int hSub = 0; hSub < hSubCount; hSub++)
                        {
                            if (!TryBuildCommitPrimitive(CommitHitShapes, hs, hShape, hSub, hitToWorld, origin, negate: false,
                                    CommitShapeVertsB, hRad, out ConvexPrimitive2D hitPrim))
                                return false;

                            int mVertCount = 0;
                            if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                                    hitPrim, CommitShapeVertsB, negBodyPrim, CommitShapeVertsA,
                                    CommitMinkowskiVerts, ref mVertCount, out ConvexPrimitive2D minkowski))
                                return false;

                            double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                                new Vec2D(0.0, 0.0), minkowski, CommitMinkowskiVerts, out _, out _);
                            if (sd < minAllowedDistance)
                                return false;
                        }
                    }
                }
            }

            return true;
        }

        private static bool TryBuildCommitPrimitive(
            PhysicsShapeGroup2D group, int shapeIndex, in PhysicsShape2D shape, int subIndex,
            in Matrix4x4 toWorld, Vec2D origin, bool negate, Vec2D[] dstVerts, double radius,
            out ConvexPrimitive2D primitive)
        {
            primitive = default;
            int vc = shape.vertexCount;
            if (shape.shapeType == PhysicsShapeType2D.Edges && vc >= 2)
            {
                Vector3 w0 = toWorld.MultiplyPoint3x4(group.GetShapeVertex(shapeIndex, subIndex));
                Vector3 w1 = toWorld.MultiplyPoint3x4(group.GetShapeVertex(shapeIndex, subIndex + 1));
                Vec2D p0 = new Vec2D(w0.x - origin.X, w0.y - origin.Y);
                Vec2D p1 = new Vec2D(w1.x - origin.X, w1.y - origin.Y);
                if (negate) { p0 = -p0; p1 = -p1; }
                dstVerts[0] = p0;
                dstVerts[1] = p1;
                int n = Vec2D.SqrDistance(p0, p1) <= TeleportCspaceGeometry2D.CoincidentSqrEps ? 1 : 2;
                primitive = new ConvexPrimitive2D
                {
                    VertexOffset = 0,
                    VertexCount = n,
                    Radius = radius,
                    Aabb = TeleportCspaceGeometry2D.ComputeAabb(dstVerts, 0, n, radius)
                };
                return true;
            }

            if (vc > dstVerts.Length) return false;
            for (int i = 0; i < vc; i++)
            {
                Vector3 w = toWorld.MultiplyPoint3x4(group.GetShapeVertex(shapeIndex, i));
                Vec2D p = new Vec2D(w.x - origin.X, w.y - origin.Y);
                dstVerts[i] = negate ? -p : p;
            }
            int norm = TeleportCspaceGeometry2D.NormalizeConvex(dstVerts, 0, vc);
            if (norm <= 0) return false;
            primitive = new ConvexPrimitive2D
            {
                VertexOffset = 0,
                VertexCount = norm,
                Radius = radius,
                Aabb = TeleportCspaceGeometry2D.ComputeAabb(dstVerts, 0, norm, radius)
            };
            return true;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool ContainsBoundaryPoint(PolygonCollider2D boundary, Vector2 point)
        {
            if (boundary.isActiveAndEnabled) return boundary.OverlapPoint(point);

            // Disabled boundaries still contribute their authored paths.
            Vector2 localPoint = (Vector2)boundary.transform.InverseTransformPoint(point) - boundary.offset;
            bool inside = false;
            try
            {
                for (int path = 0; path < boundary.pathCount; path++)
                {
                    int count = boundary.GetPath(path, BoundaryPathPoints);
                    if (count < 3) continue;
                    for (int i = 0, j = count - 1; i < count; j = i++)
                    {
                        Vector2 a = BoundaryPathPoints[j];
                        Vector2 b = BoundaryPathPoints[i];
                        Vector2 edge = b - a;
                        Vector2 relative = localPoint - a;
                        float cross = edge.x * relative.y - edge.y * relative.x;
                        if (cross == 0f && Vector2.Dot(localPoint - a, localPoint - b) <= 0f)
                            return true;
                        if ((a.y > localPoint.y) != (b.y > localPoint.y) &&
                            localPoint.x < a.x + (localPoint.y - a.y) * edge.x / edge.y)
                            inside = !inside;
                    }
                }
                return inside;
            }
            finally
            {
                BoundaryPathPoints.Clear();
            }
        }

        private static bool IsLayerInMask(int layer, LayerMask mask)
        {
            return (mask.value & (1 << layer)) != 0;
        }
    }
}
