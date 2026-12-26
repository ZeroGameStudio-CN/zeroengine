using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ZeroEngine.Pathfinding2D
{
    public enum TeleportLandingFailure2D
    {
        None = 0,
        InvalidBody,
        InvalidInput,
        InvalidStartPenetration,
        OutsideBoundary,
        NoPlacement,
        TargetSeparated,
        HeightExceeded,
        IntentBlocked,
        TraversalBlocked,
        GeometryOverflow,
        BudgetExhausted,
        CommitRejected
    }

    public readonly struct TeleportLandingQuery2D
    {
        public TeleportLandingQuery2D(
            Vector2 targetPosition,
            Vector2 preferredOffset,
            float maximumDistance,
            float clearance,
            float highestCentreY,
            LayerMask blockingMask,
            LayerMask solidTerrainMask,
            LayerMask nonExemptTerrainMask = default,
            LayerMask triggerBlockingMask = default,
            LayerMask ignoredLayers = default,
            Transform ignoredTargetRoot = null,
            PolygonCollider2D boundary = null,
            bool allowStepSupportTraversal = true,
            bool allowThroughFullHeightWall = true,
            int maximumCandidatesPerSide = 96,
            bool allowMirroredHorizontalSide = true)
        {
            TargetPosition = targetPosition;
            PreferredOffset = preferredOffset;
            MaximumDistance = maximumDistance;
            Clearance = clearance;
            HighestCentreY = highestCentreY;
            BlockingMask = blockingMask;
            SolidTerrainMask = solidTerrainMask;
            NonExemptTerrainMask = nonExemptTerrainMask;
            TriggerBlockingMask = triggerBlockingMask;
            IgnoredLayers = ignoredLayers;
            IgnoredTargetRoot = ignoredTargetRoot;
            Boundary = boundary;
            AllowStepSupportTraversal = allowStepSupportTraversal;
            AllowThroughFullHeightWall = allowThroughFullHeightWall;
            AllowMirroredHorizontalSide = allowMirroredHorizontalSide;
            MaximumCandidatesPerSide = maximumCandidatesPerSide;
        }

        public Vector2 TargetPosition { get; }
        public Vector2 PreferredOffset { get; }
        public float MaximumDistance { get; }
        public float Clearance { get; }
        public float HighestCentreY { get; }
        public LayerMask BlockingMask { get; }
        public LayerMask SolidTerrainMask { get; }
        /// <summary>
        /// Solid terrain layers that are always treated as blocking geometry and are never exempted for
        /// shallow start-penetration recovery, stepped-terrace support traversal, or full-height wall bypasses.
        /// </summary>
        public LayerMask NonExemptTerrainMask { get; }
        internal int EffectiveSolidTerrainMask => SolidTerrainMask.value | NonExemptTerrainMask.value;
        internal int EffectiveTriggerBlockingMask => TriggerBlockingMask.value | NonExemptTerrainMask.value;
        public LayerMask TriggerBlockingMask { get; }
        public LayerMask IgnoredLayers { get; }
        public Transform IgnoredTargetRoot { get; }
        public PolygonCollider2D Boundary { get; }
        public bool AllowStepSupportTraversal { get; }
        public bool AllowThroughFullHeightWall { get; }
        public bool AllowMirroredHorizontalSide { get; }
        public int MaximumCandidatesPerSide { get; }
    }

    public readonly struct TeleportLandingResult2D
    {
        public TeleportLandingResult2D(
            bool succeeded,
            Vector2 rootPosition,
            TeleportLandingFailure2D failure,
            int candidatesTested,
            int geometryFeatures,
            int traversalChecks,
            bool budgetExhausted)
        {
            Succeeded = succeeded;
            RootPosition = rootPosition;
            Failure = failure;
            CandidatesTested = candidatesTested;
            GeometryFeatures = geometryFeatures;
            TraversalChecks = traversalChecks;
            BudgetExhausted = budgetExhausted;
        }

        public bool Succeeded { get; }
        public Vector2 RootPosition { get; }
        public TeleportLandingFailure2D Failure { get; }
        public int CandidatesTested { get; }
        public int GeometryFeatures { get; }
        public int TraversalChecks { get; }
        public bool BudgetExhausted { get; }
    }

    /// <summary>
    /// Exact C-space placement + fixed attack-intent + symmetric monotone traversal solver
    /// for 2D teleports (chases, blinks, dashes, and warps). Zero per-call managed allocations via pre-warmed main-thread workspace.
    /// </summary>
    public static class TeleportLandingModel2D
    {
        private const int MaxOverlapColliders = 256;
        private const int MaxBodyShapes = 64;
        private const int MaxBodyVertices = 128;
        private const int MaxObstaclePrimitives = 512;
        private const int MaxObstacleVertices = 8192;
        private const int MaxCspacePrimitives = 1024;
        private const int MaxCspaceVertices = 16384;
        private const int MaxCandidates = 512;
        private const int MaxRawEdges = 2048;
        private const int MaxOuterEdges = 2048;
        private const int MaxContourEdges = 256;
        private const int MaxSweepEvents = 2048;
        private const int MaxIntervals = 256;
        private const int MaxBoundaryEdges = 512;
        private const int MaxPointBlockers = MaxCspacePrimitives;
        private const int MaxPairwiseChecks = 4096;
        private const int MaxPinchSeals = 128;
        private const int MaxTransformChainDepth = 32;

        private const double TouchEps = 1e-5;
        private const double PinchEps = 2e-3;
        private const double MinFloorNormalY = 0.5;
        private const double MaxFloorSlope = 1.7320508075688772; // sqrt(1 / 0.5^2 - 1) = sqrt(3)
        private const double WallVerticalNormalX = 0.999;

        [Flags]
        private enum ObstacleFlags : byte
        {
            None = 0,
            SolidTerrain = 1 << 0,
            AirPlatform = 1 << 1,
            Trigger = 1 << 2,
            DynamicOrMoving = 1 << 3,
            OutlineEdge = 1 << 4,
            NonTerrainBlocker = 1 << 5,
            PinchSeal = 1 << 6
        }

        private struct ObstacleMeta
        {
            public int ColliderIndex;
            public ObstacleFlags Flags;
            public ConvexPrimitive2D Primitive;
        }

        private struct CspaceItem
        {
            public int ObstacleIndex;
            public int ColliderIndex;
            public ObstacleFlags Flags;
            public ConvexPrimitive2D Primitive;
        }

        private struct DirectedEdge
        {
            public Vec2D A;
            public Vec2D B;
            public Vec2D Normal;
            public Vec2D ArcCenter;
            public double ArcRadius;
            public int ColliderIndex;
            public int ObstacleIndex;
            public bool IsArc;
            public bool Valid;
        }

        private struct CandidateItem
        {
            public Vec2D Centre;
            public double Cost;
        }

        private struct YInterval
        {
            public double Lo;
            public double Hi;
            public double RealLo;
            public double RealHi;
            public int BotK;
            public int TopK;
            public int RealBotK;
            public int RealTopK;
        }

        private struct ReachInterval
        {
            public double Lo;
            public double Hi;
            public double MaxReachY;
        }

        // Dedicated main-thread zero-GC static workspace.
        private static readonly Collider2D[] OverlapHits = new Collider2D[MaxOverlapColliders];
        private static readonly PhysicsShapeGroup2D ShapeGroup = new PhysicsShapeGroup2D(32, 128);
        private static readonly List<Vector2> BoundaryPathPoints = new List<Vector2>(64);

        private static readonly ConvexPrimitive2D[] BodyShapes = new ConvexPrimitive2D[MaxBodyShapes];
        private static readonly ConvexPrimitive2D[] NegatedBodyShapes = new ConvexPrimitive2D[MaxBodyShapes];
        private static readonly Vec2D[] BodyVertices = new Vec2D[MaxBodyVertices];
        private static readonly Vec2D[] NegatedBodyVertices = new Vec2D[MaxBodyVertices];

        private static readonly ObstacleMeta[] Obstacles = new ObstacleMeta[MaxObstaclePrimitives];
        private static readonly Vec2D[] ObstacleVertices = new Vec2D[MaxObstacleVertices];
        private static readonly int[] ObstacleParent = new int[MaxObstaclePrimitives];
        private static readonly int[] ColliderComponentId = new int[MaxOverlapColliders];
        private static readonly Aabb2D[] ColliderSolidAabb = new Aabb2D[MaxOverlapColliders];
        private static readonly bool[] ColliderHasSolid = new bool[MaxOverlapColliders];

        private static readonly ConvexPrimitive2D[] SweptBodyPrims = new ConvexPrimitive2D[MaxBodyShapes];
        private static readonly Vec2D[] SweptBodyVertices = new Vec2D[MaxBodyVertices * 2];
        private static readonly Vec2D[] SegHLVertices = new Vec2D[2];

        private static readonly CspaceItem[] CspaceItems = new CspaceItem[MaxCspacePrimitives + MaxPinchSeals];
        private static readonly Vec2D[] CspaceVertices = new Vec2D[MaxCspaceVertices + MaxPinchSeals * 4];
        private static readonly bool[] CspaceThroughWall = new bool[MaxCspacePrimitives + MaxPinchSeals];
        private static readonly bool[] CspacePenetrated = new bool[MaxCspacePrimitives];
        private static readonly bool[] CspaceExpanded = new bool[MaxCspacePrimitives];

        private static readonly DirectedEdge[] RawEdges = new DirectedEdge[MaxRawEdges];
        private static readonly DirectedEdge[] OuterEdges = new DirectedEdge[MaxOuterEdges];
        private static readonly bool[] OuterEdgeVisited = new bool[MaxOuterEdges];
        private static readonly int[] ContourEdgeIndices = new int[MaxContourEdges];
        private static readonly int[] BfsQueue = new int[MaxObstaclePrimitives];

        private static readonly double[] SweepEvents = new double[MaxSweepEvents];
        private static readonly YInterval[] BlockedScratch = new YInterval[MaxIntervals];
        private static readonly YInterval[] MergedBlocked = new YInterval[MaxIntervals];
        private static readonly YInterval[] FreeMid = new YInterval[MaxIntervals];
        private static readonly YInterval[] FreeNext = new YInterval[MaxIntervals];
        private static readonly ReachInterval[] ReachCur = new ReachInterval[MaxIntervals];
        private static readonly ReachInterval[] ReachNext = new ReachInterval[MaxIntervals];

        private static readonly CandidateItem[] Candidates = new CandidateItem[MaxCandidates];
        private static readonly Vec2D[] BoundarySegA = new Vec2D[MaxBoundaryEdges];
        private static readonly Vec2D[] BoundarySegB = new Vec2D[MaxBoundaryEdges];
        private static readonly Vec2D[] PairSegA0 = new Vec2D[64];
        private static readonly Vec2D[] PairSegA1 = new Vec2D[64];
        private static readonly Vec2D[] PairSegB0 = new Vec2D[64];
        private static readonly Vec2D[] PairSegB1 = new Vec2D[64];
        private static readonly double[] SeamRemLo = new double[64];
        private static readonly double[] SeamRemHi = new double[64];
        private static readonly double[] SeamNextLo = new double[64];
        private static readonly double[] SeamNextHi = new double[64];
        private static readonly double[] ArcSplitAngles = new double[128];
        private static readonly int[] StripStaticObs = new int[MaxObstaclePrimitives];
        private static readonly int[] PointBlockers = new int[MaxPointBlockers];
        private static readonly int[] PointBlockerStamp = new int[MaxCspacePrimitives];
        private static readonly int[] SeparatingObstacles = new int[MaxObstaclePrimitives];
        private static readonly double[] SeparatingObsDists = new double[MaxObstaclePrimitives];
        private static readonly int[] LeftTouchIndices = new int[MaxCspacePrimitives];
        private static readonly int[] RightTouchIndices = new int[MaxCspacePrimitives];
        private static readonly double[] HeightCapEventsX = new double[32];
        private static readonly Transform[] BodyChainScratch = new Transform[MaxTransformChainDepth];
        private static readonly Matrix4x4[] BodyChainLocalMatrices = new Matrix4x4[MaxTransformChainDepth];
        private static readonly Matrix4x4[] ShapeOwnerChainLocalMatrices = new Matrix4x4[MaxTransformChainDepth];
        private static readonly Vector2[] BodyOwnerLocalVertices = new Vector2[MaxBodyVertices];
        private static readonly int[] BodyOwnerShapeOffset = new int[MaxBodyShapes];
        private static readonly int[] BodyOwnerShapeCount = new int[MaxBodyShapes];
        private static readonly List<Vector2> EdgePointsScratch = new List<Vector2>(64);
        private static readonly Vec2D[] TargetBodyVertScratch = new Vec2D[TeleportCspaceGeometry2D.MaxHullInput];
        private static readonly Vec2D[] TargetNegBodyVertScratch = new Vec2D[TeleportCspaceGeometry2D.MaxHullInput];
        private static readonly Vec2D[] TargetMinkowskiVertScratch = new Vec2D[TeleportCspaceGeometry2D.MaxHullInput * 2 + 4];
        private static readonly ConvexPrimitive2D[] TargetNegBodyShapes = new ConvexPrimitive2D[MaxBodyShapes];
        private static readonly Vec2D[] TargetNegBodyPool = new Vec2D[MaxBodyVertices];
        private static readonly ConvexPrimitive2D[] LiveStartNegBodyShapes = new ConvexPrimitive2D[MaxBodyShapes];
        private static readonly Vec2D[] LiveStartNegBodyPool = new Vec2D[MaxBodyVertices];

        private static bool s_inUse;
        private static double s_minDroppedCandidateCost;
        private static int s_phaseExamined;
        private static int s_pointBlockerGen;
        private static int s_pairwiseChecks;
        private static bool s_hardSearchOverflow;
        private static int s_cspaceVertexCount;

        // Precomputed exact float32 hierarchy transform model for root -> body collider centre & shape owner prediction.
        private static Transform s_activeRoot;
        private static Matrix4x4 s_rootBaseLocalToWorld;
        private static float s_rootOriginalZ;
        private static int s_bodyChainLen;
        private static int s_shapeOwnerChainLen;
        private static Transform s_shapeOwnerTransform;
        private static Vector3 s_bodyLocalCentre;
        private static int s_bodyVertexCount;
        private static bool s_bodyCheckVertexDrift;
        private static bool s_bodyHasExactOwnerLocalVerts;
        private static bool s_bodyUsesRbShapeMatrix;
        private static Matrix4x4 s_rbStartShapeToWorld;
        private static int s_liveStartBodyShapeCount;
        private static Aabb2D s_liveStartBodyEnvLocal;
        private static double s_startBodyVertexQuantizationMargin;

        /// <summary>
        /// Resolves a 2D teleport landing using exact C-space placement, fixed structural intent,
        /// and symmetric monotone reachability. Attempts authored side first, then mirrored horizontal side.
        /// </summary>
        public static bool TryResolve(
            Transform root,
            Collider2D body,
            in TeleportLandingQuery2D query,
            out TeleportLandingResult2D result)
        {
            result = new TeleportLandingResult2D(false, default, TeleportLandingFailure2D.InvalidBody, 0, 0, 0, false);
            if (s_inUse)
                return false;

            if (!IsBodyValid(root, body))
                return false;

            if (!IsFinite(query.TargetPosition.x) || !IsFinite(query.TargetPosition.y) ||
                !IsFinite(query.PreferredOffset.x) || !IsFinite(query.PreferredOffset.y) ||
                !IsFinite(query.MaximumDistance) || query.MaximumDistance < 0f ||
                !IsFinite(query.Clearance) || query.Clearance < 0f ||
                float.IsNaN(query.HighestCentreY) || float.IsNegativeInfinity(query.HighestCentreY) ||
                query.BlockingMask.value == 0 || query.EffectiveSolidTerrainMask == 0 ||
                query.MaximumCandidatesPerSide < 1 || query.MaximumCandidatesPerSide > MaxCandidates)
            {
                result = new TeleportLandingResult2D(false, default, TeleportLandingFailure2D.InvalidInput, 0, 0, 0, false);
                return false;
            }

            Scene bodyScene = body.gameObject.scene;
            if (!bodyScene.IsValid() || !bodyScene.isLoaded)
                return false;
            PhysicsScene2D physicsScene = bodyScene.GetPhysicsScene2D();
            if (!physicsScene.IsValid())
                return false;

            s_inUse = true;
            int overlapCount = 0;
            try
            {
                Physics2D.SyncTransforms();
                Bounds bodyBounds = TeleportLanding2D.GetBodyBounds(body);
                if (bodyBounds.size.x <= 0f || bodyBounds.size.y <= 0f)
                    return false;

                Vec2D rootWorld = new Vec2D(root.position.x, root.position.y);
                double bodyHalfX = bodyBounds.extents.x;
                double bodyHalfY = bodyBounds.extents.y;
                double clearance = Math.Max(0.001, query.Clearance);
                double maxDist = query.MaximumDistance;

                // 1. Capture exact float32 Transform hierarchy model first so originWorld matches the exact live
                //    body centre (avoiding float32 AABB (min+max)/2 rounding across power-of-2 coordinate boundaries),
                //    then extract exact body shapes relative to originWorld.
                if (!TryPrepareBodyTransformModel(root, body, bodyBounds, out Vec2D originWorld) ||
                    !TryExtractBodyShapes(body, originWorld, out int bodyShapeCount, out double maxBodyRadius))
                {
                    result = new TeleportLandingResult2D(false, default, TeleportLandingFailure2D.GeometryOverflow, 0, 0, 0, true);
                    return false;
                }
                Vec2D bodyOffset = originWorld - rootWorld;
                {
                    double bMinX = BodyShapes[0].Aabb.MinX, bMaxX = BodyShapes[0].Aabb.MaxX;
                    double bMinY = BodyShapes[0].Aabb.MinY, bMaxY = BodyShapes[0].Aabb.MaxY;
                    for (int bi = 1; bi < bodyShapeCount; bi++)
                    {
                        Aabb2D ba = BodyShapes[bi].Aabb;
                        if (ba.MinX < bMinX) bMinX = ba.MinX;
                        if (ba.MaxX > bMaxX) bMaxX = ba.MaxX;
                        if (ba.MinY < bMinY) bMinY = ba.MinY;
                        if (ba.MaxY > bMaxY) bMaxY = ba.MaxY;
                    }
                    bodyHalfX = Math.Max(bodyHalfX, 0.5 * (bMaxX - bMinX));
                    bodyHalfY = Math.Max(bodyHalfY, 0.5 * (bMaxY - bMinY));
                }

                Vec2D targetLocal = new Vec2D(query.TargetPosition.x, query.TargetPosition.y) - originWorld;
                double highestCentreLocalY = float.IsPositiveInfinity(query.HighestCentreY)
                    ? double.PositiveInfinity
                    : query.HighestCentreY - originWorld.Y;
                double offsetX = query.PreferredOffset.x;
                double offsetY = query.PreferredOffset.y;
                bool hasHorizontalOffset = Math.Abs(offsetX) > 0.0;

                // Preferred body centre on primary and mirrored sides:
                // preferredRoot = targetPos + (sx * offsetX, offsetY), centre = preferredRoot + bodyOffset.
                Vec2D preferredCentrePrimary = targetLocal + new Vec2D(offsetX, offsetY) + bodyOffset;
                Vec2D preferredCentreMirrored = query.AllowMirroredHorizontalSide
                    ? targetLocal + new Vec2D(-offsetX, offsetY) + bodyOffset
                    : preferredCentrePrimary;

                // 2. Single bounded broad-phase OverlapBox covering all candidate placements plus full Clearance.
                double broadPad = Math.Max(1.5, clearance + maxBodyRadius + 0.5);
                double searchMinX = Math.Min(preferredCentrePrimary.X, preferredCentreMirrored.X) - maxDist;
                double searchMaxX = Math.Max(preferredCentrePrimary.X, preferredCentreMirrored.X) + maxDist;
                if (hasHorizontalOffset && !query.AllowMirroredHorizontalSide)
                {
                    double planeX = targetLocal.X + bodyOffset.X;
                    if (offsetX > 0.0) searchMinX = Math.Max(searchMinX, planeX);
                    else searchMaxX = Math.Min(searchMaxX, planeX);
                }
                double winMinX = Math.Min(0.0, Math.Min(targetLocal.X, searchMinX)) - bodyHalfX - broadPad;
                double winMaxX = Math.Max(0.0, Math.Max(targetLocal.X, searchMaxX)) + bodyHalfX + broadPad;
                double winMinY = Math.Min(0.0, Math.Min(targetLocal.Y, Math.Min(preferredCentrePrimary.Y, preferredCentreMirrored.Y) - maxDist)) - bodyHalfY - broadPad;
                double winMaxY = Math.Max(0.0, Math.Max(targetLocal.Y, Math.Max(preferredCentrePrimary.Y, preferredCentreMirrored.Y) + maxDist)) + bodyHalfY + broadPad;
                Aabb2D windowLocal = new Aabb2D(winMinX, winMinY, winMaxX, winMaxY);

                Vector2 winCenterWorld = new Vector2((float)(originWorld.X + 0.5 * (winMinX + winMaxX)),
                    (float)(originWorld.Y + 0.5 * (winMinY + winMaxY)));
                Vector2 winSizeWorld = new Vector2((float)(winMaxX - winMinX), (float)(winMaxY - winMinY));

                int queryMask = query.EffectiveSolidTerrainMask | (query.BlockingMask.value & ~query.IgnoredLayers.value);
                var filter = new ContactFilter2D { useTriggers = true };
                filter.SetLayerMask(queryMask);
                overlapCount = physicsScene.OverlapBox(winCenterWorld, winSizeWorld, 0f, filter, OverlapHits);
                if (overlapCount >= MaxOverlapColliders)
                {
                    result = new TeleportLandingResult2D(false, default, TeleportLandingFailure2D.GeometryOverflow, 0, 0, 0, true);
                    return false;
                }

                // 3. Extract obstacle primitives & exact Minkowski C-space within the local window.
                if (!TryBuildObstacleAndCspaceSnapshot(
                        root, body, query, originWorld, windowLocal,
                        overlapCount, bodyShapeCount,
                        out int obstacleCount, out int cspaceCount, out int validColliderCount))
                {
                    result = new TeleportLandingResult2D(false, default, TeleportLandingFailure2D.GeometryOverflow, 0, cspaceCount, 0, true);
                    return false;
                }

                // 4. Extract room boundary edges in local coordinates (if present); fail closed on capacity overflow.
                if (!TryExtractBoundaryEdges(query.Boundary, originWorld, out int boundaryEdgeCount))
                {
                    result = new TeleportLandingResult2D(false, default, TeleportLandingFailure2D.GeometryOverflow, 0, cspaceCount, 0, true);
                    return false;
                }

                // 5. Recover legal geometric start A* if caster rests with slight Box2D skin/ULP penetration on upper support.
                bool startOverflow = false;
                if (!TryResolveGeometricEndpoint(
                        new Vec2D(0.0, 0.0), cspaceCount, obstacleCount,
                        checkLiveStartShapes: s_bodyHasExactOwnerLocalVerts && s_liveStartBodyShapeCount > 0,
                        ref startOverflow, out Vec2D startA))
                {
                    TeleportLandingFailure2D startFailure = startOverflow
                        ? TeleportLandingFailure2D.BudgetExhausted
                        : TeleportLandingFailure2D.InvalidStartPenetration;
                    result = new TeleportLandingResult2D(false, default, startFailure, 0, cspaceCount, 0, startOverflow);
                    return false;
                }

                // 6. Build outer contour edges lazily (only once per query if any traversal needs support contours).
                //    State: 0 = unbuilt, 1 = built successfully, -1 = overflowed (fail-closed across all sides).
                int outerEdgesState = 0;
                int outerEdgeCount = 0;

                int totalCandidatesTested = 0;
                int totalTraversalChecks = 0;
                bool anyBudgetExhausted = false;
                TeleportLandingFailure2D aggregatedFailure = TeleportLandingFailure2D.None;

                int sideCount = (hasHorizontalOffset && query.AllowMirroredHorizontalSide) ? 2 : 1;
                for (int sideIdx = 0; sideIdx < sideCount; sideIdx++)
                {
                    double sideSign = sideIdx == 0 ? 1.0 : -1.0;
                    double sideOffsetX = offsetX * sideSign;
                    Vec2D halfPlaneNormal = hasHorizontalOffset
                        ? new Vec2D(Math.Sign(sideOffsetX), 0.0)
                        : new Vec2D(0.0, 0.0);
                    // Half-plane on rootPosition: Dot(normal, rootPos) >= Dot(normal, targetPos).
                    // In local centre coordinates: rootLocal = centreLocal - bodyOffset, so
                    // Dot(normal, centreLocal) >= Dot(normal, targetLocal + bodyOffset).
                    double minCentreProjection = Vec2D.Dot(halfPlaneNormal, targetLocal + bodyOffset);
                    Vec2D preferredCentre = sideIdx == 0 ? preferredCentrePrimary : preferredCentreMirrored;
                    Vec2D preferredRootWorld = new Vec2D(query.TargetPosition.x + sideOffsetX, query.TargetPosition.y + offsetY);

                    if (TrySolveSide(
                            query, originWorld, bodyOffset, bodyHalfX, bodyHalfY, clearance, maxDist,
                            targetLocal, preferredCentre, preferredRootWorld, halfPlaneNormal, minCentreProjection, highestCentreLocalY,
                            startA, bodyShapeCount, obstacleCount, cspaceCount, boundaryEdgeCount,
                            ref outerEdgesState, ref outerEdgeCount,
                            ref totalCandidatesTested, ref totalTraversalChecks, ref anyBudgetExhausted,
                            out Vector2 landingRootWorld, out TeleportLandingFailure2D sideFailure))
                    {
                        result = new TeleportLandingResult2D(
                            true, landingRootWorld, TeleportLandingFailure2D.None,
                            totalCandidatesTested, cspaceCount, totalTraversalChecks, false);
                        return true;
                    }

                    // A hard search-cap or geometry overflow on the primary side must fail closed
                    // for the entire request rather than being masked by the mirrored side.
                    if (s_hardSearchOverflow)
                    {
                        TeleportLandingFailure2D hardFailure =
                            sideFailure == TeleportLandingFailure2D.GeometryOverflow
                                ? TeleportLandingFailure2D.GeometryOverflow
                                : TeleportLandingFailure2D.BudgetExhausted;
                        result = new TeleportLandingResult2D(
                            false, default, hardFailure,
                            totalCandidatesTested, cspaceCount, totalTraversalChecks, true);
                        return false;
                    }

                    aggregatedFailure = MergeFailure(aggregatedFailure, sideFailure);
                }

                if (aggregatedFailure == TeleportLandingFailure2D.None)
                    aggregatedFailure = TeleportLandingFailure2D.NoPlacement;

                result = new TeleportLandingResult2D(
                    false, default, aggregatedFailure,
                    totalCandidatesTested, cspaceCount, totalTraversalChecks, anyBudgetExhausted);
                return false;
            }
            finally
            {
                Array.Clear(OverlapHits, 0, Math.Min(overlapCount, OverlapHits.Length));
                Array.Clear(BodyChainScratch, 0, BodyChainScratch.Length);
                EdgePointsScratch.Clear();
                s_activeRoot = null;
                s_shapeOwnerTransform = null;
                ShapeGroup.Clear();
                BoundaryPathPoints.Clear();
                s_inUse = false;
            }
        }

        /// <summary>
        /// Resolves a 2D teleport landing via <see cref="TryResolve"/> and atomically commits the resolved XY position
        /// via <see cref="TeleportLanding2D.TrySet"/> (preserving Z and restoring the original pose on commit rejection).
        /// </summary>
        public static bool TryResolveAndSet(
            Transform root,
            Collider2D body,
            in TeleportLandingQuery2D query,
            out TeleportLandingResult2D result)
        {
            if (!TryResolve(root, body, in query, out result))
                return false;

            LayerMask commitBlockingMask = query.EffectiveSolidTerrainMask | (query.BlockingMask.value & ~query.IgnoredLayers.value);
            LayerMask commitIgnoredLayers = query.IgnoredLayers.value & ~query.EffectiveSolidTerrainMask;
            var options = new TeleportLandingOptions2D(
                blockingMask: commitBlockingMask,
                ignoreTriggers: true,
                boundary: query.Boundary,
                triggerBlockingMask: query.EffectiveTriggerBlockingMask,
                ignoredRoot: query.IgnoredTargetRoot,
                ignoredLayers: commitIgnoredLayers);
            float requiredClearance = Mathf.Max(0.001f, query.Clearance);
            int strictHalfPlaneSign =
                Math.Abs(query.PreferredOffset.x) > 0.0 && !query.AllowMirroredHorizontalSide
                    ? Math.Sign(query.PreferredOffset.x)
                    : 0;

            if (!TeleportLanding2D.TrySetNoAlloc(
                    root, body, result.RootPosition, options, requiredClearance,
                    exactRootMatch: true, strictHalfPlaneSign, query.TargetPosition.x))
            {
                result = new TeleportLandingResult2D(
                    false, default, TeleportLandingFailure2D.CommitRejected,
                    result.CandidatesTested, result.GeometryFeatures, result.TraversalChecks, result.BudgetExhausted);
                return false;
            }

            return true;
        }

        /// <summary>
        /// Evaluates exact symmetric monotone reachability between two world-space body centres for a given body collider.
        /// Satisfies Reachable(A, B) == Reachable(B, A) identically across upward and downward queries.
        /// </summary>
        public static bool IsSymmetricMonotoneReachable(
            Transform root,
            Collider2D body,
            Vector2 centreAWorld,
            Vector2 centreBWorld,
            LayerMask solidTerrainMask,
            LayerMask nonExemptTerrainMask = default,
            Transform ignoredTargetRoot = null,
            bool allowStepSupportTraversal = true,
            bool allowThroughFullHeightWall = true,
            LayerMask triggerBlockingMask = default)
        {
            if (s_inUse || !IsBodyValid(root, body)) return false;
            if (!IsFinite(centreAWorld.x) || !IsFinite(centreAWorld.y) ||
                !IsFinite(centreBWorld.x) || !IsFinite(centreBWorld.y))
                return false;
            Scene bodyScene = body.gameObject.scene;
            if (!bodyScene.IsValid() || !bodyScene.isLoaded) return false;
            PhysicsScene2D physicsScene = bodyScene.GetPhysicsScene2D();
            if (!physicsScene.IsValid()) return false;

            s_inUse = true;
            int overlapCount = 0;
            try
            {
                Physics2D.SyncTransforms();
                Bounds bodyBounds = TeleportLanding2D.GetBodyBounds(body);
                if (bodyBounds.size.x <= 0f || bodyBounds.size.y <= 0f) return false;

                Vec2D originWorld = new Vec2D(bodyBounds.center.x, bodyBounds.center.y);
                Vec2D aLocal = new Vec2D(centreAWorld.x, centreAWorld.y) - originWorld;
                Vec2D bLocal = new Vec2D(centreBWorld.x, centreBWorld.y) - originWorld;
                double bodyHalfX = bodyBounds.extents.x;
                double bodyHalfY = bodyBounds.extents.y;

                if (!TryExtractBodyShapes(body, originWorld, out int bodyShapeCount, out _))
                    return false;

                double minX = Math.Min(aLocal.X, bLocal.X) - bodyHalfX - 2.0;
                double maxX = Math.Max(aLocal.X, bLocal.X) + bodyHalfX + 2.0;
                double minY = Math.Min(aLocal.Y, bLocal.Y) - bodyHalfY - 2.0;
                double maxY = Math.Max(aLocal.Y, bLocal.Y) + bodyHalfY + 2.0;
                Aabb2D windowLocal = new Aabb2D(minX, minY, maxX, maxY);

                Vector2 winCenter = new Vector2((float)(originWorld.X + 0.5 * (minX + maxX)),
                    (float)(originWorld.Y + 0.5 * (minY + maxY)));
                Vector2 winSize = new Vector2((float)(maxX - minX), (float)(maxY - minY));
                int effectiveSolid = solidTerrainMask.value | nonExemptTerrainMask.value;
                if (effectiveSolid == 0) return false;
                var filter = new ContactFilter2D { useTriggers = true };
                filter.SetLayerMask(effectiveSolid);
                overlapCount = physicsScene.OverlapBox(winCenter, winSize, 0f, filter, OverlapHits);
                if (overlapCount >= MaxOverlapColliders) return false;

                var query = new TeleportLandingQuery2D(
                    centreBWorld, Vector2.zero, 9.6f, 0.02f, float.PositiveInfinity,
                    effectiveSolid, solidTerrainMask, nonExemptTerrainMask, triggerBlockingMask,
                    default, ignoredTargetRoot, null,
                    allowStepSupportTraversal, allowThroughFullHeightWall);

                if (!TryBuildObstacleAndCspaceSnapshot(
                        root, body, query, originWorld, windowLocal, overlapCount, bodyShapeCount,
                        out int obstacleCount, out int cspaceCount, out _))
                    return false;

                // Apply identical shallow upper-support contact/float32-ULP recovery symmetrically to both endpoints.
                bool epOverflow = false;
                if (!TryResolveGeometricEndpoint(aLocal, cspaceCount, obstacleCount, checkLiveStartShapes: false, ref epOverflow, out Vec2D resolvedA) ||
                    !TryResolveGeometricEndpoint(bLocal, cspaceCount, obstacleCount, checkLiveStartShapes: false, ref epOverflow, out Vec2D resolvedB))
                    return false;

                int outerEdgesState = 0;
                int outerCount = 0;
                bool overflow = false;
                return EvaluateIntentAndReachability(
                    resolvedA, resolvedB, bodyHalfX, bodyHalfY, bodyShapeCount, query,
                    obstacleCount, cspaceCount, ref outerEdgesState, ref outerCount,
                    ref overflow, out _);
            }
            finally
            {
                Array.Clear(OverlapHits, 0, Math.Min(overlapCount, OverlapHits.Length));
                EdgePointsScratch.Clear();
                ShapeGroup.Clear();
                s_inUse = false;
            }
        }

        private static Vec2D TransformPointDouble(in Matrix4x4 m, Vector2 localPt)
        {
            return new Vec2D(
                (double)m.m00 * localPt.x + (double)m.m01 * localPt.y + (double)m.m03,
                (double)m.m10 * localPt.x + (double)m.m11 * localPt.y + (double)m.m13);
        }

        private static void RecordStartVertexUlpMargin(double worldX, double worldY)
        {
            double halfUlpX = 0.5 * FloatUlpAt(worldX);
            double halfUlpY = 0.5 * FloatUlpAt(worldY);
            double startDrift = Math.Sqrt(halfUlpX * halfUlpX + halfUlpY * halfUlpY);
            if (startDrift > s_startBodyVertexQuantizationMargin)
                s_startBodyVertexQuantizationMargin = startDrift;
        }

        private static bool TryExtractBodyShapes(
            Collider2D body, Vec2D originWorld,
            out int bodyShapeCount, out double maxBodyRadius)
        {
            bodyShapeCount = 0;
            maxBodyRadius = 0.0;
            s_bodyHasExactOwnerLocalVerts = false;
            s_bodyUsesRbShapeMatrix = false;
            s_rbStartShapeToWorld = Matrix4x4.identity;
            s_liveStartBodyShapeCount = 0;
            s_startBodyVertexQuantizationMargin = 0.0;
            ShapeGroup.Clear();
            int count = body.GetShapes(ShapeGroup);
            if (count <= 0 || count > MaxBodyShapes) return false;

            Matrix4x4 toWorld = ShapeGroup.localToWorldMatrix;
            Vector3 ownerStartPos = s_shapeOwnerTransform != null ? s_shapeOwnerTransform.position : Vector3.zero;
            bool toWorldMatchesOwnerPos =
                Mathf.Abs(toWorld.m03 - ownerStartPos.x) <= 1e-3f &&
                Mathf.Abs(toWorld.m13 - ownerStartPos.y) <= 1e-3f;
            bool rbLocalExact =
                body.attachedRigidbody != null &&
                s_shapeOwnerTransform != null &&
                body.attachedRigidbody.transform == s_shapeOwnerTransform &&
                toWorldMatchesOwnerPos;
            s_bodyUsesRbShapeMatrix = rbLocalExact;
            s_rbStartShapeToWorld = toWorld;
            bool allShapesHaveOwnerLocal = rbLocalExact;

            int vOff = 0;
            int negOff = 0;
            int ownerOff = 0;

            for (int s = 0; s < count; s++)
            {
                PhysicsShape2D shape = ShapeGroup.GetShape(s);
                int vc = shape.vertexCount;
                if (vc <= 0)
                    return false;

                double radius = Math.Max(0.0, (double)shape.radius);
                if (radius > maxBodyRadius) maxBodyRadius = radius;

                if (shape.shapeType == PhysicsShapeType2D.Edges)
                {
                    EdgeCollider2D edgeCollider = (!rbLocalExact && count == 1) ? (body as EdgeCollider2D) : null;
                    bool useAnalyticEdge =
                        edgeCollider != null &&
                        edgeCollider.pointCount >= 2 &&
                        edgeCollider.pointCount == vc;

                    if (useAnalyticEdge)
                    {
                        allShapesHaveOwnerLocal = true;
                        EdgePointsScratch.Clear();
                        edgeCollider.GetPoints(EdgePointsScratch);
                        Vector2 eOff = edgeCollider.offset;
                        Matrix4x4 edgeMat = body.transform.localToWorldMatrix;
                        int segPairs = EdgePointsScratch.Count - 1;
                        for (int k = 0; k < segPairs; k++)
                        {
                            Vector2 lv0 = EdgePointsScratch[k] + eOff;
                            Vector2 lv1 = EdgePointsScratch[k + 1] + eOff;
                            Vec2D p0 = TransformPointDouble(edgeMat, lv0) - originWorld;
                            Vec2D p1 = TransformPointDouble(edgeMat, lv1) - originWorld;
                            if (Vec2D.SqrDistance(p0, p1) <= TeleportCspaceGeometry2D.CoincidentSqrEps)
                                continue;

                            if (bodyShapeCount >= MaxBodyShapes ||
                                vOff + 2 > MaxBodyVertices || negOff + 2 > MaxBodyVertices ||
                                ownerOff + 2 > MaxBodyVertices)
                                return false;

                            int startV = vOff;
                            int startNeg = negOff;
                            int startOwner = ownerOff;
                            BodyVertices[vOff++] = p0;
                            BodyVertices[vOff++] = p1;
                            NegatedBodyVertices[negOff++] = -p0;
                            NegatedBodyVertices[negOff++] = -p1;
                            BodyOwnerLocalVertices[ownerOff++] = lv0;
                            BodyOwnerLocalVertices[ownerOff++] = lv1;
                            BodyOwnerShapeOffset[bodyShapeCount] = startOwner;
                            BodyOwnerShapeCount[bodyShapeCount] = 2;

                            BodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                            {
                                VertexOffset = startV,
                                VertexCount = 2,
                                Radius = radius,
                                Aabb = TeleportCspaceGeometry2D.ComputeAabb(BodyVertices, startV, 2, radius)
                            };
                            NegatedBodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                            {
                                VertexOffset = startNeg,
                                VertexCount = 2,
                                Radius = radius,
                                Aabb = TeleportCspaceGeometry2D.ComputeAabb(NegatedBodyVertices, startNeg, 2, radius)
                            };
                            bodyShapeCount++;
                        }
                        EdgePointsScratch.Clear();
                        continue;
                    }

                    if (vc == 1)
                    {
                        if (bodyShapeCount >= MaxBodyShapes || vOff + 1 > MaxBodyVertices || negOff + 1 > MaxBodyVertices ||
                            (rbLocalExact && ownerOff + 1 > MaxBodyVertices))
                            return false;
                        Vector2 raw0 = ShapeGroup.GetShapeVertex(s, 0);
                        Vec2D p0;
                        if (rbLocalExact)
                        {
                            p0 = TransformPointDouble(toWorld, raw0) - originWorld;
                            BodyOwnerShapeOffset[bodyShapeCount] = ownerOff;
                            BodyOwnerShapeCount[bodyShapeCount] = 1;
                            BodyOwnerLocalVertices[ownerOff++] = raw0;
                        }
                        else
                        {
                            allShapesHaveOwnerLocal = false;
                            Vector3 w0 = toWorld.MultiplyPoint3x4(raw0);
                            p0 = new Vec2D(w0.x - originWorld.X, w0.y - originWorld.Y);
                            RecordStartVertexUlpMargin(w0.x, w0.y);
                        }
                        int startV = vOff;
                        int startNeg = negOff;
                        BodyVertices[vOff++] = p0;
                        NegatedBodyVertices[negOff++] = -p0;
                        BodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                        {
                            VertexOffset = startV,
                            VertexCount = 1,
                            Radius = radius,
                            Aabb = TeleportCspaceGeometry2D.ComputeAabb(BodyVertices, startV, 1, radius)
                        };
                        NegatedBodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                        {
                            VertexOffset = startNeg,
                            VertexCount = 1,
                            Radius = radius,
                            Aabb = TeleportCspaceGeometry2D.ComputeAabb(NegatedBodyVertices, startNeg, 1, radius)
                        };
                        bodyShapeCount++;
                        continue;
                    }

                    // PhysicsShapeType2D.Edges encodes vc-1 real consecutive segments; closed outlines explicitly repeat v[0]
                    // at v[vc-1]. useAdjacentStart/useAdjacentEnd only supply ghost normals and never synthesize a closing edge.
                    int segPairsFallback = vc - 1;
                    for (int k = 0; k < segPairsFallback; k++)
                    {
                        Vector2 raw0 = ShapeGroup.GetShapeVertex(s, k);
                        Vector2 raw1 = ShapeGroup.GetShapeVertex(s, k + 1);
                        Vec2D p0, p1;
                        if (rbLocalExact)
                        {
                            p0 = TransformPointDouble(toWorld, raw0) - originWorld;
                            p1 = TransformPointDouble(toWorld, raw1) - originWorld;
                        }
                        else
                        {
                            allShapesHaveOwnerLocal = false;
                            Vector3 w0 = toWorld.MultiplyPoint3x4(raw0);
                            Vector3 w1 = toWorld.MultiplyPoint3x4(raw1);
                            p0 = new Vec2D(w0.x - originWorld.X, w0.y - originWorld.Y);
                            p1 = new Vec2D(w1.x - originWorld.X, w1.y - originWorld.Y);
                            RecordStartVertexUlpMargin(w0.x, w0.y);
                            RecordStartVertexUlpMargin(w1.x, w1.y);
                        }
                        if (Vec2D.SqrDistance(p0, p1) <= TeleportCspaceGeometry2D.CoincidentSqrEps)
                            continue;

                        if (bodyShapeCount >= MaxBodyShapes || vOff + 2 > MaxBodyVertices || negOff + 2 > MaxBodyVertices ||
                            (rbLocalExact && ownerOff + 2 > MaxBodyVertices))
                            return false;

                        int startV = vOff;
                        int startNeg = negOff;
                        BodyVertices[vOff++] = p0;
                        BodyVertices[vOff++] = p1;
                        NegatedBodyVertices[negOff++] = -p0;
                        NegatedBodyVertices[negOff++] = -p1;
                        if (rbLocalExact)
                        {
                            BodyOwnerShapeOffset[bodyShapeCount] = ownerOff;
                            BodyOwnerShapeCount[bodyShapeCount] = 2;
                            BodyOwnerLocalVertices[ownerOff++] = raw0;
                            BodyOwnerLocalVertices[ownerOff++] = raw1;
                        }

                        BodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                        {
                            VertexOffset = startV,
                            VertexCount = 2,
                            Radius = radius,
                            Aabb = TeleportCspaceGeometry2D.ComputeAabb(BodyVertices, startV, 2, radius)
                        };
                        NegatedBodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                        {
                            VertexOffset = startNeg,
                            VertexCount = 2,
                            Radius = radius,
                            Aabb = TeleportCspaceGeometry2D.ComputeAabb(NegatedBodyVertices, startNeg, 2, radius)
                        };
                        bodyShapeCount++;
                    }
                    continue;
                }

                if (bodyShapeCount >= MaxBodyShapes || vc > TeleportCspaceGeometry2D.MaxHullInput ||
                    vOff + vc > MaxBodyVertices || negOff + vc > MaxBodyVertices)
                    return false;

                int startVPoly = vOff;
                int startNegPoly = negOff;
                BoxCollider2D boxCollider = (!rbLocalExact && count == 1) ? (body as BoxCollider2D) : null;
                CircleCollider2D circleCollider = (!rbLocalExact && count == 1) ? (body as CircleCollider2D) : null;
                bool usedAnalyticBox =
                    boxCollider != null &&
                    !boxCollider.autoTiling &&
                    boxCollider.size.x > 0f &&
                    boxCollider.size.y > 0f &&
                    shape.shapeType == PhysicsShapeType2D.Polygon &&
                    vc == 4;
                bool usedAnalyticCircle =
                    circleCollider != null &&
                    shape.shapeType == PhysicsShapeType2D.Circle &&
                    vc == 1;

                if (rbLocalExact)
                {
                    if (ownerOff + vc > MaxBodyVertices) return false;
                    BodyOwnerShapeOffset[bodyShapeCount] = ownerOff;
                    BodyOwnerShapeCount[bodyShapeCount] = vc;
                    for (int i = 0; i < vc; i++)
                    {
                        Vector2 raw = ShapeGroup.GetShapeVertex(s, i);
                        BodyOwnerLocalVertices[ownerOff++] = raw;
                        Vec2D local = TransformPointDouble(toWorld, raw) - originWorld;
                        BodyVertices[vOff++] = local;
                        NegatedBodyVertices[negOff++] = -local;
                    }
                }
                else if (usedAnalyticBox)
                {
                    if (ownerOff + 4 > MaxBodyVertices) return false;
                    allShapesHaveOwnerLocal = true;
                    BodyOwnerShapeOffset[bodyShapeCount] = ownerOff;
                    BodyOwnerShapeCount[bodyShapeCount] = 4;
                    Matrix4x4 bodyMat = body.transform.localToWorldMatrix;
                    Vector2 bOff = boxCollider.offset;
                    float hxF = 0.5f * Mathf.Abs(boxCollider.size.x);
                    float hyF = 0.5f * Mathf.Abs(boxCollider.size.y);
                    for (int cIdx = 0; cIdx < 4; cIdx++)
                    {
                        float lx = (cIdx == 0 || cIdx == 3) ? -hxF : hxF;
                        float ly = (cIdx < 2) ? -hyF : hyF;
                        Vector2 lv = new Vector2(bOff.x + lx, bOff.y + ly);
                        BodyOwnerLocalVertices[ownerOff++] = lv;
                        Vec2D local = TransformPointDouble(bodyMat, lv) - originWorld;
                        BodyVertices[vOff++] = local;
                        NegatedBodyVertices[negOff++] = -local;
                    }
                }
                else if (usedAnalyticCircle)
                {
                    if (ownerOff + 1 > MaxBodyVertices) return false;
                    allShapesHaveOwnerLocal = true;
                    BodyOwnerShapeOffset[bodyShapeCount] = ownerOff;
                    BodyOwnerShapeCount[bodyShapeCount] = 1;
                    Vector2 lv = circleCollider.offset;
                    BodyOwnerLocalVertices[ownerOff++] = lv;
                    Vec2D local = TransformPointDouble(body.transform.localToWorldMatrix, lv) - originWorld;
                    BodyVertices[vOff++] = local;
                    NegatedBodyVertices[negOff++] = -local;
                }
                else
                {
                    allShapesHaveOwnerLocal = false;
                    for (int i = 0; i < vc; i++)
                    {
                        Vector3 w = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, i));
                        Vec2D local = new Vec2D(w.x - originWorld.X, w.y - originWorld.Y);
                        BodyVertices[vOff++] = local;
                        NegatedBodyVertices[negOff++] = -local;
                        if (!(body is CircleCollider2D))
                            RecordStartVertexUlpMargin(w.x, w.y);
                    }
                }

                int normCount = TeleportCspaceGeometry2D.NormalizeConvex(BodyVertices, startVPoly, vc);
                int normNegCount = TeleportCspaceGeometry2D.NormalizeConvex(NegatedBodyVertices, startNegPoly, vc);
                if (normCount <= 0 || normNegCount <= 0)
                    return false;
                vOff = startVPoly + normCount;
                negOff = startNegPoly + normNegCount;

                BodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                {
                    VertexOffset = startVPoly,
                    VertexCount = normCount,
                    Radius = radius,
                    Aabb = TeleportCspaceGeometry2D.ComputeAabb(BodyVertices, startVPoly, normCount, radius)
                };
                NegatedBodyShapes[bodyShapeCount] = new ConvexPrimitive2D
                {
                    VertexOffset = startNegPoly,
                    VertexCount = normNegCount,
                    Radius = radius,
                    Aabb = TeleportCspaceGeometry2D.ComputeAabb(NegatedBodyVertices, startNegPoly, normNegCount, radius)
                };
                bodyShapeCount++;
            }

            s_bodyVertexCount = vOff;
            s_bodyHasExactOwnerLocalVerts = allShapesHaveOwnerLocal && bodyShapeCount > 0 && s_shapeOwnerTransform != null;
            if (s_bodyHasExactOwnerLocalVerts && !TryCaptureLiveStartNegShapes(count, toWorld, originWorld))
                return false;
            return bodyShapeCount > 0;
        }

        private static bool TryCaptureLiveStartNegShapes(int shapeGroupCount, in Matrix4x4 toWorld, Vec2D originWorld)
        {
            s_liveStartBodyShapeCount = 0;
            int poolOff = 0;
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

            for (int s = 0; s < shapeGroupCount; s++)
            {
                PhysicsShape2D shape = ShapeGroup.GetShape(s);
                int vc = shape.vertexCount;
                if (vc <= 0) return false;
                double radius = Math.Max(0.0, (double)shape.radius);

                if (shape.shapeType == PhysicsShapeType2D.Edges && vc >= 2)
                {
                    for (int k = 0; k < vc - 1; k++)
                    {
                        Vector3 w0 = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, k));
                        Vector3 w1 = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, k + 1));
                        Vec2D p0 = new Vec2D(w0.x - originWorld.X, w0.y - originWorld.Y);
                        Vec2D p1 = new Vec2D(w1.x - originWorld.X, w1.y - originWorld.Y);
                        if (Vec2D.SqrDistance(p0, p1) <= TeleportCspaceGeometry2D.CoincidentSqrEps)
                            continue;
                        if (s_liveStartBodyShapeCount >= MaxBodyShapes || poolOff + 2 > LiveStartNegBodyPool.Length)
                            return false;

                        if (p0.X - radius < minX) minX = p0.X - radius;
                        if (p0.X + radius > maxX) maxX = p0.X + radius;
                        if (p0.Y - radius < minY) minY = p0.Y - radius;
                        if (p0.Y + radius > maxY) maxY = p0.Y + radius;
                        if (p1.X - radius < minX) minX = p1.X - radius;
                        if (p1.X + radius > maxX) maxX = p1.X + radius;
                        if (p1.Y - radius < minY) minY = p1.Y - radius;
                        if (p1.Y + radius > maxY) maxY = p1.Y + radius;

                        int startOff = poolOff;
                        LiveStartNegBodyPool[poolOff++] = -p0;
                        LiveStartNegBodyPool[poolOff++] = -p1;
                        LiveStartNegBodyShapes[s_liveStartBodyShapeCount++] = new ConvexPrimitive2D
                        {
                            VertexOffset = startOff,
                            VertexCount = 2,
                            Radius = radius,
                            Aabb = TeleportCspaceGeometry2D.ComputeAabb(LiveStartNegBodyPool, startOff, 2, radius)
                        };
                    }
                    continue;
                }

                if (s_liveStartBodyShapeCount >= MaxBodyShapes || vc > TargetNegBodyVertScratch.Length)
                    return false;
                for (int i = 0; i < vc; i++)
                {
                    Vector3 w = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, i));
                    double lx = w.x - originWorld.X;
                    double ly = w.y - originWorld.Y;
                    if (lx - radius < minX) minX = lx - radius;
                    if (lx + radius > maxX) maxX = lx + radius;
                    if (ly - radius < minY) minY = ly - radius;
                    if (ly + radius > maxY) maxY = ly + radius;
                    TargetNegBodyVertScratch[i] = new Vec2D(-lx, -ly);
                }

                int normNeg = TeleportCspaceGeometry2D.NormalizeConvex(TargetNegBodyVertScratch, 0, vc);
                if (normNeg <= 0 || poolOff + normNeg > LiveStartNegBodyPool.Length)
                    return false;

                int dstOff = poolOff;
                for (int i = 0; i < normNeg; i++)
                    LiveStartNegBodyPool[poolOff++] = TargetNegBodyVertScratch[i];

                LiveStartNegBodyShapes[s_liveStartBodyShapeCount++] = new ConvexPrimitive2D
                {
                    VertexOffset = dstOff,
                    VertexCount = normNeg,
                    Radius = radius,
                    Aabb = TeleportCspaceGeometry2D.ComputeAabb(LiveStartNegBodyPool, dstOff, normNeg, radius)
                };
            }

            if (s_liveStartBodyShapeCount <= 0 || maxX < minX || maxY < minY)
                return false;
            s_liveStartBodyEnvLocal = new Aabb2D(minX, minY, maxX, maxY);
            return true;
        }

        private static bool TryBuildTransformChain(
            Transform root, Transform descendant, Matrix4x4[] dstMatrices, out int chainLen)
        {
            chainLen = 0;
            int depth = 0;
            Transform cur = descendant;
            while (cur != null && cur != root)
            {
                if (depth >= MaxTransformChainDepth)
                    return false;
                BodyChainScratch[depth++] = cur;
                cur = cur.parent;
            }
            if (cur != root)
                return false;

            chainLen = depth;
            for (int i = 0; i < depth; i++)
            {
                Transform t = BodyChainScratch[depth - 1 - i];
                dstMatrices[i] = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);
            }
            return true;
        }

        /// <summary>
        /// Captures the exact float32 Transform hierarchy from <paramref name="root"/> down to both the body-centre
        /// transform and the physics shape-owner transform (Rigidbody2D transform when attached, else collider transform),
        /// returning the exact start body centre <paramref name="startBodyCentreWorld"/> free of AABB rounding drift.
        /// </summary>
        private static bool TryPrepareBodyTransformModel(
            Transform root, Collider2D body, Bounds bodyBounds, out Vec2D startBodyCentreWorld)
        {
            startBodyCentreWorld = new Vec2D(bodyBounds.center.x, bodyBounds.center.y);
            s_activeRoot = root;
            s_rootBaseLocalToWorld = root.localToWorldMatrix;
            s_rootOriginalZ = root.position.z;
            s_bodyChainLen = 0;
            s_shapeOwnerChainLen = 0;
            s_shapeOwnerTransform = body.transform;
            s_bodyLocalCentre = Vector3.zero;
            s_bodyCheckVertexDrift = !(body is CircleCollider2D);
            s_bodyHasExactOwnerLocalVerts = false;
            s_startBodyVertexQuantizationMargin = 0.0;

            bool hasRbInSubtree =
                body.attachedRigidbody != null &&
                (body.attachedRigidbody.transform == root || body.attachedRigidbody.transform.IsChildOf(root));
            s_shapeOwnerTransform = hasRbInSubtree ? body.attachedRigidbody.transform : body.transform;

            Transform centreTransform = body.transform;
            bool primitiveAnalyticCentre =
                body is CircleCollider2D || body is BoxCollider2D || body is CapsuleCollider2D;

            if (primitiveAnalyticCentre)
            {
                Vector2 off = body.offset;
                s_bodyLocalCentre = new Vector3(off.x, off.y, 0f);
            }
            else if (hasRbInSubtree)
            {
                centreTransform = body.attachedRigidbody.transform;
                ShapeGroup.Clear();
                int sc = body.GetShapes(ShapeGroup);
                bool hasLocal = false;
                float minX = 0f, maxX = 0f, minY = 0f, maxY = 0f;
                for (int s = 0; s < sc; s++)
                {
                    PhysicsShape2D sh = ShapeGroup.GetShape(s);
                    float r = Mathf.Max(0f, sh.radius);
                    for (int vi = 0; vi < sh.vertexCount; vi++)
                    {
                        Vector2 v = ShapeGroup.GetShapeVertex(s, vi);
                        float x0 = v.x - r, x1 = v.x + r, y0 = v.y - r, y1 = v.y + r;
                        if (!hasLocal)
                        {
                            minX = x0; maxX = x1; minY = y0; maxY = y1;
                            hasLocal = true;
                        }
                        else
                        {
                            if (x0 < minX) minX = x0;
                            if (x1 > maxX) maxX = x1;
                            if (y0 < minY) minY = y0;
                            if (y1 > maxY) maxY = y1;
                        }
                    }
                }
                Matrix4x4 sgMat = ShapeGroup.localToWorldMatrix;
                bool sgMatchesCentrePos =
                    Mathf.Abs(sgMat.m03 - centreTransform.position.x) <= 1e-3f &&
                    Mathf.Abs(sgMat.m13 - centreTransform.position.y) <= 1e-3f;
                if (hasLocal && sgMatchesCentrePos)
                {
                    // Pure linear basis change (MultiplyVector) avoids adding/subtracting large world translations
                    // (e.g. 65538) while still removing Rigidbody2D scale so startMat/centreMat never double-scales.
                    Vector3 rbCenter = new Vector3(0.5f * (minX + maxX), 0.5f * (minY + maxY), 0f);
                    s_bodyLocalCentre = centreTransform.worldToLocalMatrix.MultiplyVector(sgMat.MultiplyVector(rbCenter));
                }
                else
                {
                    s_bodyLocalCentre = centreTransform.worldToLocalMatrix.MultiplyPoint3x4(bodyBounds.center);
                }
            }
            else
            {
                s_bodyLocalCentre = centreTransform.worldToLocalMatrix.MultiplyPoint3x4(bodyBounds.center);
            }

            if (!TryBuildTransformChain(root, centreTransform, BodyChainLocalMatrices, out s_bodyChainLen) ||
                !TryBuildTransformChain(root, s_shapeOwnerTransform, ShapeOwnerChainLocalMatrices, out s_shapeOwnerChainLen))
                return false;

            // Compute exact double-precision start body centre from startMat so small local offsets survive large coords.
            Matrix4x4 startMat = s_rootBaseLocalToWorld;
            for (int i = 0; i < s_bodyChainLen; i++)
                startMat = startMat * BodyChainLocalMatrices[i];
            Vec2D cStartD = TransformPointDouble(startMat, new Vector2(s_bodyLocalCentre.x, s_bodyLocalCentre.y));
            if (double.IsNaN(cStartD.X) || double.IsInfinity(cStartD.X) ||
                double.IsNaN(cStartD.Y) || double.IsInfinity(cStartD.Y))
                return false;
            startBodyCentreWorld = cStartD;
            return true;
        }

        private static bool TryPredictActualRootPose(
            Vector2 requestedRootWorld,
            out Vector2 actualRootWorld,
            out Vector2 actualCentreWorld,
            out Matrix4x4 targetShapeOwnerMatrix)
        {
            actualRootWorld = default;
            actualCentreWorld = default;
            targetShapeOwnerMatrix = Matrix4x4.identity;

            Matrix4x4 rootMat;
            Transform parent = s_activeRoot != null ? s_activeRoot.parent : null;
            if (parent != null)
            {
                // Model setting root.position = requestedRootWorld and iterate until exact component-wise
                // float32 fixed-point stability (F(w) == w bit-for-bit on both X and Y).
                // Reject non-converging scaled-parent drift instead of returning a coordinate that shifts on commit.
                Vector2 curW = requestedRootWorld;
                Matrix4x4 curMat = default;
                bool converged = false;
                for (int iter = 0; iter < 4; iter++)
                {
                    Vector3 loc = parent.InverseTransformPoint(new Vector3(curW.x, curW.y, s_rootOriginalZ));
                    Matrix4x4 m = parent.localToWorldMatrix * Matrix4x4.TRS(loc, s_activeRoot.localRotation, s_activeRoot.localScale);
                    Vector2 nextW = new Vector2(m.m03, m.m13);
                    if (!IsFinite(nextW.x) || !IsFinite(nextW.y))
                        return false;
                    if (iter > 0 && nextW.x == curW.x && nextW.y == curW.y)
                    {
                        curMat = m;
                        curW = nextW;
                        converged = true;
                        break;
                    }
                    curMat = m;
                    curW = nextW;
                }
                if (!converged)
                {
                    Vector3 confirmLoc = parent.InverseTransformPoint(new Vector3(curW.x, curW.y, s_rootOriginalZ));
                    Matrix4x4 confirmMat = parent.localToWorldMatrix * Matrix4x4.TRS(confirmLoc, s_activeRoot.localRotation, s_activeRoot.localScale);
                    if (confirmMat.m03 != curW.x || confirmMat.m13 != curW.y)
                        return false;
                    curMat = confirmMat;
                }
                rootMat = curMat;
                actualRootWorld = curW;
            }
            else
            {
                rootMat = s_rootBaseLocalToWorld;
                rootMat.m03 = requestedRootWorld.x;
                rootMat.m13 = requestedRootWorld.y;
                rootMat.m23 = s_rootOriginalZ;
                actualRootWorld = requestedRootWorld;
            }

            Matrix4x4 centreMat = rootMat;
            for (int i = 0; i < s_bodyChainLen; i++)
                centreMat = centreMat * BodyChainLocalMatrices[i];
            Vector3 c = centreMat.MultiplyPoint3x4(s_bodyLocalCentre);
            actualCentreWorld = new Vector2(c.x, c.y);

            Matrix4x4 ownerMat = rootMat;
            for (int i = 0; i < s_shapeOwnerChainLen; i++)
                ownerMat = ownerMat * ShapeOwnerChainLocalMatrices[i];
            targetShapeOwnerMatrix = ownerMat;

            return IsFinite(actualRootWorld.x) && IsFinite(actualRootWorld.y) &&
                   IsFinite(actualCentreWorld.x) && IsFinite(actualCentreWorld.y);
        }

        private static bool TryBuildQuantizedTargetBodyShapes(
            in Matrix4x4 targetShapeOwnerMatrix,
            Vec2D originWorld,
            int bodyShapeCount,
            out Aabb2D targetEnvLocal)
        {
            targetEnvLocal = default;
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            int negPoolOff = 0;

            // For Rigidbody2D fixtures, PhysicsShapeGroup2D vertices already bake lossyScale and
            // localToWorldMatrix is pure translation+rotation; update only translation to avoid double-scaling.
            Matrix4x4 evalMat = targetShapeOwnerMatrix;
            if (s_bodyUsesRbShapeMatrix)
            {
                evalMat = s_rbStartShapeToWorld;
                evalMat.m03 = targetShapeOwnerMatrix.m03;
                evalMat.m13 = targetShapeOwnerMatrix.m13;
                evalMat.m23 = targetShapeOwnerMatrix.m23;
            }

            for (int b = 0; b < bodyShapeCount; b++)
            {
                int rawOff = BodyOwnerShapeOffset[b];
                int rawCount = BodyOwnerShapeCount[b];
                double radius = BodyShapes[b].Radius;
                if (rawCount <= 0 || rawCount > TargetBodyVertScratch.Length)
                    return false;

                for (int i = 0; i < rawCount; i++)
                {
                    Vector3 w = evalMat.MultiplyPoint3x4(BodyOwnerLocalVertices[rawOff + i]);
                    double lx = w.x - originWorld.X;
                    double ly = w.y - originWorld.Y;
                    TargetBodyVertScratch[i] = new Vec2D(lx, ly);
                    TargetNegBodyVertScratch[i] = new Vec2D(-lx, -ly);
                    if (lx - radius < minX) minX = lx - radius;
                    if (lx + radius > maxX) maxX = lx + radius;
                    if (ly - radius < minY) minY = ly - radius;
                    if (ly + radius > maxY) maxY = ly + radius;
                }

                int normNeg = TeleportCspaceGeometry2D.NormalizeConvex(TargetNegBodyVertScratch, 0, rawCount);
                if (normNeg <= 0 || negPoolOff + normNeg > TargetNegBodyPool.Length)
                    return false;

                int dstOff = negPoolOff;
                for (int i = 0; i < normNeg; i++)
                    TargetNegBodyPool[negPoolOff++] = TargetNegBodyVertScratch[i];

                TargetNegBodyShapes[b] = new ConvexPrimitive2D
                {
                    VertexOffset = dstOff,
                    VertexCount = normNeg,
                    Radius = radius,
                    Aabb = TeleportCspaceGeometry2D.ComputeAabb(TargetNegBodyPool, dstOff, normNeg, radius)
                };
            }

            if (maxX < minX || maxY < minY)
                return false;
            targetEnvLocal = new Aabb2D(minX, minY, maxX, maxY);
            return true;
        }

        private static bool CheckTargetPoseExactPlacement(
            in Aabb2D targetEnvLocal, int bodyShapeCount, int obstacleCount,
            double clearance, bool includeNonTerrainActors)
        {
            double req = clearance - 1e-4;
            Vec2D zero = new Vec2D(0.0, 0.0);

            for (int i = 0; i < obstacleCount; i++)
            {
                bool isTerrain = (Obstacles[i].Flags & ObstacleFlags.SolidTerrain) != 0;
                if (!includeNonTerrainActors && !isTerrain) continue;

                ConvexPrimitive2D obsPrim = Obstacles[i].Primitive;
                if (!obsPrim.Aabb.Overlaps(targetEnvLocal, clearance + 1e-4)) continue;

                for (int b = 0; b < bodyShapeCount; b++)
                {
                    int mVertCount = 0;
                    if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                            obsPrim, ObstacleVertices,
                            TargetNegBodyShapes[b], TargetNegBodyPool,
                            TargetMinkowskiVertScratch, ref mVertCount,
                            out ConvexPrimitive2D minkowski))
                        return false;

                    double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                        zero, minkowski, TargetMinkowskiVertScratch, out _, out _);
                    if (sd < req)
                        return false;
                }
            }

            return true;
        }

        private static double FloatUlpAt(double value)
        {
            float f = (float)Math.Abs(value);
            if (float.IsNaN(f) || float.IsInfinity(f)) return 0.0;
            float next = NextFloat(f, 1);
            return Math.Abs((double)next - f);
        }

        private static double ComputeStaticBodyVertexQuantizationMargin(Vector2 actualCentreWorld)
        {
            if (s_bodyHasExactOwnerLocalVerts || !s_bodyCheckVertexDrift || s_bodyVertexCount <= 0)
                return 0.0;

            double maxDrift = 0.0;
            double cx = actualCentreWorld.x;
            double cy = actualCentreWorld.y;
            for (int i = 0; i < s_bodyVertexCount; i++)
            {
                Vec2D v = BodyVertices[i];
                double wx = cx + v.X;
                double wy = cy + v.Y;
                double dx = Math.Abs((float)wx - wx);
                double dy = Math.Abs((float)wy - wy);
                double drift = Math.Sqrt(dx * dx + dy * dy);
                if (drift > maxDrift) maxDrift = drift;
            }
            return s_startBodyVertexQuantizationMargin + maxDrift;
        }

        private static bool TryBuildObstacleAndCspaceSnapshot(
            Transform root,
            Collider2D body,
            in TeleportLandingQuery2D query,
            Vec2D originWorld,
            in Aabb2D windowLocal,
            int overlapCount,
            int bodyShapeCount,
            out int obstacleCount,
            out int cspaceCount,
            out int validColliderCount)
        {
            obstacleCount = 0;
            cspaceCount = 0;
            validColliderCount = 0;
            int obsVertexCount = 0;
            int csVertexCount = 0;

            for (int i = 0; i < overlapCount; i++)
            {
                ColliderHasSolid[i] = false;
                ColliderComponentId[i] = i;
            }

            for (int ci = 0; ci < overlapCount; ci++)
            {
                Collider2D col = OverlapHits[ci];
                if (!col || col == body || col.transform == root || col.transform.IsChildOf(root))
                    continue;
                if (query.IgnoredTargetRoot &&
                    (col.transform == query.IgnoredTargetRoot || col.transform.IsChildOf(query.IgnoredTargetRoot)))
                    continue;

                int layerBit = 1 << col.gameObject.layer;
                bool isSolid = (query.EffectiveSolidTerrainMask & layerBit) != 0;
                if (!isSolid && (query.IgnoredLayers.value & layerBit) != 0)
                    continue;

                bool isBlocking = (query.BlockingMask.value & layerBit) != 0;
                if (!isSolid && !isBlocking)
                    continue;

                bool isTrigger = col.isTrigger;
                if (isTrigger && (query.EffectiveTriggerBlockingMask & layerBit) == 0)
                    continue;

                bool isAir = (query.NonExemptTerrainMask.value & layerBit) != 0;
                bool isDynamic = col.attachedRigidbody != null && col.attachedRigidbody.bodyType != RigidbodyType2D.Static;
                ObstacleFlags baseFlags = ObstacleFlags.None;
                if (isSolid) baseFlags |= ObstacleFlags.SolidTerrain;
                else baseFlags |= ObstacleFlags.NonTerrainBlocker;
                if (isAir) baseFlags |= ObstacleFlags.AirPlatform;
                if (isTrigger) baseFlags |= ObstacleFlags.Trigger;
                if (isDynamic) baseFlags |= ObstacleFlags.DynamicOrMoving;

                validColliderCount++;
                ShapeGroup.Clear();
                int shapeCount = col.GetShapes(ShapeGroup);
                if (shapeCount <= 0) continue;

                Matrix4x4 toWorld = ShapeGroup.localToWorldMatrix;
                for (int s = 0; s < shapeCount; s++)
                {
                    PhysicsShape2D shape = ShapeGroup.GetShape(s);
                    int vc = shape.vertexCount;
                    if (vc <= 0) continue;
                    double radius = Math.Max(0.0, (double)shape.radius);

                    if (shape.shapeType == PhysicsShapeType2D.Edges)
                    {
                        ObstacleFlags edgeFlags = baseFlags | ObstacleFlags.OutlineEdge;
                        int segPairs = vc - 1;
                        for (int k = 0; k < segPairs; k++)
                        {
                            int i0 = k;
                            int i1 = k + 1;
                            Vector3 w0 = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, i0));
                            Vector3 w1 = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, i1));
                            Vec2D p0 = new Vec2D(w0.x - originWorld.X, w0.y - originWorld.Y);
                            Vec2D p1 = new Vec2D(w1.x - originWorld.X, w1.y - originWorld.Y);
                            if (Vec2D.SqrDistance(p0, p1) <= TeleportCspaceGeometry2D.CoincidentSqrEps)
                                continue;

                            Aabb2D edgeAabb = new Aabb2D(
                                Math.Min(p0.X, p1.X) - radius, Math.Min(p0.Y, p1.Y) - radius,
                                Math.Max(p0.X, p1.X) + radius, Math.Max(p0.Y, p1.Y) + radius);
                            if (!edgeAabb.Overlaps(windowLocal))
                                continue;

                            if (obstacleCount >= MaxObstaclePrimitives || obsVertexCount + 2 > MaxObstacleVertices)
                                return false;

                            int vStart = obsVertexCount;
                            ObstacleVertices[obsVertexCount++] = p0;
                            ObstacleVertices[obsVertexCount++] = p1;
                            var prim = new ConvexPrimitive2D
                            {
                                VertexOffset = vStart,
                                VertexCount = 2,
                                Radius = radius,
                                Aabb = edgeAabb
                            };
                            int obsIdx = obstacleCount++;
                            Obstacles[obsIdx] = new ObstacleMeta
                            {
                                ColliderIndex = ci,
                                Flags = edgeFlags,
                                Primitive = prim
                            };
                            RecordColliderSolidBounds(ci, isSolid, edgeAabb);

                            if (!TryAppendCspaceForObstacle(
                                    obsIdx, ci, edgeFlags, prim, bodyShapeCount,
                                    ref cspaceCount, ref csVertexCount))
                                return false;
                        }
                    }
                    else
                    {
                        // Circle (1), Capsule (2), or Convex Polygon (>=3).
                        if (obsVertexCount + vc > MaxObstacleVertices) return false;
                        int vStart = obsVertexCount;
                        for (int k = 0; k < vc; k++)
                        {
                            Vector3 w = toWorld.MultiplyPoint3x4(ShapeGroup.GetShapeVertex(s, k));
                            ObstacleVertices[obsVertexCount++] = new Vec2D(w.x - originWorld.X, w.y - originWorld.Y);
                        }

                        int normCount = TeleportCspaceGeometry2D.NormalizeConvex(ObstacleVertices, vStart, vc);
                        if (normCount <= 0) return false;
                        obsVertexCount = vStart + normCount;
                        Aabb2D primAabb = TeleportCspaceGeometry2D.ComputeAabb(ObstacleVertices, vStart, normCount, radius);
                        if (!primAabb.Overlaps(windowLocal))
                        {
                            obsVertexCount = vStart;
                            continue;
                        }

                        if (obstacleCount >= MaxObstaclePrimitives) return false;
                        var prim = new ConvexPrimitive2D
                        {
                            VertexOffset = vStart,
                            VertexCount = normCount,
                            Radius = radius,
                            Aabb = primAabb
                        };
                        int obsIdx = obstacleCount++;
                        Obstacles[obsIdx] = new ObstacleMeta
                        {
                            ColliderIndex = ci,
                            Flags = baseFlags,
                            Primitive = prim
                        };
                        RecordColliderSolidBounds(ci, isSolid, primAabb);

                        if (!TryAppendCspaceForObstacle(
                                obsIdx, ci, baseFlags, prim, bodyShapeCount,
                                ref cspaceCount, ref csVertexCount))
                            return false;
                    }
                }
            }

            s_cspaceVertexCount = csVertexCount;
            return true;
        }

        private static void RecordColliderSolidBounds(int ci, bool isSolid, in Aabb2D aabb)
        {
            if (!isSolid) return;
            if (!ColliderHasSolid[ci])
            {
                ColliderHasSolid[ci] = true;
                ColliderSolidAabb[ci] = aabb;
            }
            else
            {
                Aabb2D prev = ColliderSolidAabb[ci];
                ColliderSolidAabb[ci] = new Aabb2D(
                    Math.Min(prev.MinX, aabb.MinX), Math.Min(prev.MinY, aabb.MinY),
                    Math.Max(prev.MaxX, aabb.MaxX), Math.Max(prev.MaxY, aabb.MaxY));
            }
        }

        private static bool TryAppendCspaceForObstacle(
            int obsIdx, int colliderIndex, ObstacleFlags flags, in ConvexPrimitive2D obsPrim,
            int bodyShapeCount, ref int cspaceCount, ref int csVertexCount)
        {
            for (int b = 0; b < bodyShapeCount; b++)
            {
                if (cspaceCount >= MaxCspacePrimitives) return false;
                if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                        obsPrim, ObstacleVertices,
                        NegatedBodyShapes[b], NegatedBodyVertices,
                        CspaceVertices, ref csVertexCount,
                        out ConvexPrimitive2D csPrim))
                    return false;

                CspaceItems[cspaceCount++] = new CspaceItem
                {
                    ObstacleIndex = obsIdx,
                    ColliderIndex = colliderIndex,
                    Flags = flags,
                    Primitive = csPrim
                };
            }
            return true;
        }

        private static bool TryExtractBoundaryEdges(PolygonCollider2D boundary, Vec2D originWorld, out int edgeCount)
        {
            edgeCount = 0;
            if (!boundary) return true;
            Matrix4x4 bm = boundary.transform.localToWorldMatrix;
            Vector2 bOff = boundary.offset;
            try
            {
                for (int path = 0; path < boundary.pathCount; path++)
                {
                    int count = boundary.GetPath(path, BoundaryPathPoints);
                    if (count < 3) continue;
                    for (int i = 0; i < count; i++)
                    {
                        if (edgeCount >= MaxBoundaryEdges)
                            return false;
                        TeleportLanding2D.TransformLocalPointWithOffsetDouble(bm, BoundaryPathPoints[i], bOff, out double wax, out double way);
                        TeleportLanding2D.TransformLocalPointWithOffsetDouble(bm, BoundaryPathPoints[(i + 1) % count], bOff, out double wbx, out double wby);
                        BoundarySegA[edgeCount] = new Vec2D(wax - originWorld.X, way - originWorld.Y);
                        BoundarySegB[edgeCount] = new Vec2D(wbx - originWorld.X, wby - originWorld.Y);
                        edgeCount++;
                    }
                }
            }
            finally
            {
                BoundaryPathPoints.Clear();
            }
            return true;
        }

        private static bool TryResolveGeometricEndpoint(
            Vec2D point, int cspaceCount, int obstacleCount, bool checkLiveStartShapes,
            ref bool overflow, out Vec2D resolved)
        {
            resolved = point;
            bool penetrated = false;
            double maxAllowedLift = Physics2D.defaultContactOffset * 2.0 + 0.025;
            Aabb2D ptAabb = new Aabb2D(point.X, point.Y, point.X, point.Y);

            // 1. Check whether point strictly penetrates any solid terrain C-space primitive.
            //    Reject immediately if any penetrated primitive is AirPlatform, Trigger, or Dynamic/Moving.
            for (int i = 0; i < cspaceCount; i++)
            {
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (!CspaceItems[i].Primitive.Aabb.Overlaps(ptAabb, TouchEps)) continue;

                double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                    point, CspaceItems[i].Primitive, CspaceVertices, out _, out _);
                if (sd >= -TouchEps) continue;

                if ((CspaceItems[i].Flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0)
                    return false;

                penetrated = true;
            }

            // 1b. Also check actual live float32-quantized GetShapes() start vertices against solid terrain so
            //     analytically extracted shapes never miss a live float32 start-pose side/non-exempt penetration.
            if (checkLiveStartShapes)
            {
                for (int i = 0; i < obstacleCount; i++)
                {
                    ObstacleFlags flags = Obstacles[i].Flags;
                    if ((flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    ConvexPrimitive2D obsPrim = Obstacles[i].Primitive;
                    if (!obsPrim.Aabb.Overlaps(s_liveStartBodyEnvLocal, TouchEps + 1e-4)) continue;

                    for (int b = 0; b < s_liveStartBodyShapeCount; b++)
                    {
                        int mVertCount = 0;
                        if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                                obsPrim, ObstacleVertices,
                                LiveStartNegBodyShapes[b], LiveStartNegBodyPool,
                                TargetMinkowskiVertScratch, ref mVertCount,
                                out ConvexPrimitive2D minkowski))
                        {
                            overflow = true;
                            return false;
                        }

                        double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                            point, minkowski, TargetMinkowskiVertScratch, out _, out _);
                        if (sd >= -TouchEps) continue;

                        if ((flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0)
                            return false;

                        penetrated = true;
                    }
                }
            }

            if (!penetrated) return true;

            // 2. Decomposition-invariant recovery on the merged static solid C-space union at x = point.X:
            //    Find the single merged vertical occupied interval containing point.Y across both analytic
            //    and (when enabled) live float32 start Minkowski primitives, obtaining the exact vertical top Y.
            if (!TryGetUnionSurfaceTopAt(
                    point.X, point.Y, cspaceCount, obstacleCount, checkLiveStartShapes,
                    ref overflow, out double topCenter))
                return false;

            double requiredLift = topCenter - point.Y;
            if (requiredLift < 0.0) requiredLift = 0.0;
            if (requiredLift > maxAllowedLift) return false;

            // 3. Verify the merged union outer surface at (point.X, topCenter) has an upward-facing support slope
            //    (|dy/dx| <= sqrt(3) => normal.Y >= 0.5) using exact analytical Danskin one-sided derivatives of the
            //    union upper envelope U(x) = max_i hi_i(x) (no finite differences across sharp V-valleys or seams!).
            if (!TryGetUnionSurfaceOneSidedSlopesAt(
                    point.X, topCenter, cspaceCount, obstacleCount, checkLiveStartShapes,
                    out bool hasLeftSlope, out double unionLeftSlope,
                    out bool hasRightSlope, out double unionRightSlope))
                return false;

            bool leftSupportOk = hasLeftSlope && Math.Abs(unionLeftSlope) <= MaxFloorSlope + 0.05;
            bool rightSupportOk = hasRightSlope && Math.Abs(unionRightSlope) <= MaxFloorSlope + 0.05;
            if (!leftSupportOk && !rightSupportOk)
                return false;

            Vec2D lifted = new Vec2D(point.X, point.Y + requiredLift + 1e-4);
            Aabb2D liftedAabb = new Aabb2D(lifted.X, lifted.Y, lifted.X, lifted.Y);
            for (int i = 0; i < cspaceCount; i++)
            {
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (!CspaceItems[i].Primitive.Aabb.Overlaps(liftedAabb, TouchEps)) continue;
                double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                    lifted, CspaceItems[i].Primitive, CspaceVertices, out _, out _);
                if (sd < -TouchEps) return false;
            }
            if (checkLiveStartShapes)
            {
                Aabb2D liftedEnv = new Aabb2D(
                    s_liveStartBodyEnvLocal.MinX, s_liveStartBodyEnvLocal.MinY + requiredLift + 1e-4,
                    s_liveStartBodyEnvLocal.MaxX, s_liveStartBodyEnvLocal.MaxY + requiredLift + 1e-4);
                for (int i = 0; i < obstacleCount; i++)
                {
                    if ((Obstacles[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    ConvexPrimitive2D obsPrim = Obstacles[i].Primitive;
                    if (!obsPrim.Aabb.Overlaps(liftedEnv, TouchEps + 1e-4)) continue;
                    for (int b = 0; b < s_liveStartBodyShapeCount; b++)
                    {
                        int mVertCount = 0;
                        if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                                obsPrim, ObstacleVertices,
                                LiveStartNegBodyShapes[b], LiveStartNegBodyPool,
                                TargetMinkowskiVertScratch, ref mVertCount,
                                out ConvexPrimitive2D minkowski))
                        {
                            overflow = true;
                            return false;
                        }
                        double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                            lifted, minkowski, TargetMinkowskiVertScratch, out _, out _);
                        if (sd < -TouchEps) return false;
                    }
                }
            }

            resolved = lifted;
            return true;
        }

        private static bool TryGetUnionSurfaceTopAt(
            double x, double refY, int cspaceCount, int obstacleCount,
            bool includeLiveStartShapes, ref bool overflow, out double surfaceTopY)
        {
            surfaceTopY = double.NegativeInfinity;
            int blkCount = 0;
            for (int i = 0; i < cspaceCount; i++)
            {
                ObstacleFlags flags = CspaceItems[i].Flags;
                if ((flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if ((flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0) continue;
                if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(
                        CspaceItems[i].Primitive, CspaceVertices, x, out double lo, out double hi))
                {
                    // Intervals strictly below refY - 1e-3 cannot raise topCenter or bridge upward across refY.
                    if (hi < refY - 1e-3) continue;
                    if (blkCount >= BlockedScratch.Length)
                    {
                        overflow = true;
                        return false;
                    }
                    BlockedScratch[blkCount++] = new YInterval { Lo = lo, Hi = hi, BotK = i, TopK = i };
                }
            }

            if (includeLiveStartShapes)
            {
                for (int i = 0; i < obstacleCount; i++)
                {
                    ObstacleFlags flags = Obstacles[i].Flags;
                    if ((flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    if ((flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0) continue;
                    ConvexPrimitive2D obsPrim = Obstacles[i].Primitive;
                    if (x < obsPrim.Aabb.MinX - s_liveStartBodyEnvLocal.MaxX - 1e-4 ||
                        x > obsPrim.Aabb.MaxX - s_liveStartBodyEnvLocal.MinX + 1e-4)
                        continue;
                    if (obsPrim.Aabb.MaxY - s_liveStartBodyEnvLocal.MinY < refY - 1e-3)
                        continue;

                    for (int b = 0; b < s_liveStartBodyShapeCount; b++)
                    {
                        int mVertCount = 0;
                        if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                                obsPrim, ObstacleVertices,
                                LiveStartNegBodyShapes[b], LiveStartNegBodyPool,
                                TargetMinkowskiVertScratch, ref mVertCount,
                                out ConvexPrimitive2D minkowski))
                        {
                            overflow = true;
                            return false;
                        }
                        if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(
                                minkowski, TargetMinkowskiVertScratch, x, out double lo, out double hi))
                        {
                            if (hi < refY - 1e-3) continue;
                            if (blkCount >= BlockedScratch.Length)
                            {
                                overflow = true;
                                return false;
                            }
                            BlockedScratch[blkCount++] = new YInterval { Lo = lo, Hi = hi, BotK = -1, TopK = -1 };
                        }
                    }
                }
            }

            if (blkCount == 0) return false;

            int merged = MergeYIntervals(BlockedScratch, blkCount, MergedBlocked, 1e-3);
            for (int i = 0; i < merged; i++)
            {
                if (MergedBlocked[i].Lo <= refY + 1e-3 && MergedBlocked[i].Hi >= refY - 1e-3)
                {
                    surfaceTopY = MergedBlocked[i].Hi;
                    return true;
                }
            }
            return false;
        }

        private static bool TryGetUnionSurfaceOneSidedSlopesAt(
            double x, double surfaceTopY, int cspaceCount, int obstacleCount, bool includeLiveStartShapes,
            out bool hasLeft, out double unionLeftSlope,
            out bool hasRight, out double unionRightSlope)
        {
            hasLeft = false;
            unionLeftSlope = double.PositiveInfinity;
            hasRight = false;
            unionRightSlope = double.NegativeInfinity;

            for (int i = 0; i < cspaceCount; i++)
            {
                ObstacleFlags flags = CspaceItems[i].Flags;
                if ((flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if ((flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0) continue;

                ConvexPrimitive2D prim = CspaceItems[i].Primitive;
                if (x < prim.Aabb.MinX - 1e-7 || x > prim.Aabb.MaxX + 1e-7) continue;
                if (prim.Aabb.MaxY < surfaceTopY - 1e-4) continue;

                if (!TeleportCspaceGeometry2D.TryGetUpperBoundaryOneSidedSlopesAtX(
                        prim, CspaceVertices, x, out double topY,
                        out bool pLeft, out double pLeftSlope, out bool pRight, out double pRightSlope))
                    continue;

                if (topY < surfaceTopY - 1e-4 || topY > surfaceTopY + 1e-4) continue;

                // Pointwise max U(x) = max_i hi_i(x):
                //   U(x + h) = U(x) + h * max_i rightSlope_i  (right-hand derivative = max)
                //   U(x - h) = U(x) - h * min_i leftSlope_i   (left-hand derivative = min)
                if (pLeft)
                {
                    if (!hasLeft || pLeftSlope < unionLeftSlope) unionLeftSlope = pLeftSlope;
                    hasLeft = true;
                }
                if (pRight)
                {
                    if (!hasRight || pRightSlope > unionRightSlope) unionRightSlope = pRightSlope;
                    hasRight = true;
                }
            }

            if (includeLiveStartShapes)
            {
                for (int i = 0; i < obstacleCount; i++)
                {
                    ObstacleFlags flags = Obstacles[i].Flags;
                    if ((flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    if ((flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0) continue;
                    ConvexPrimitive2D obsPrim = Obstacles[i].Primitive;
                    if (x < obsPrim.Aabb.MinX - s_liveStartBodyEnvLocal.MaxX - 1e-4 ||
                        x > obsPrim.Aabb.MaxX - s_liveStartBodyEnvLocal.MinX + 1e-4)
                        continue;
                    if (obsPrim.Aabb.MaxY - s_liveStartBodyEnvLocal.MinY < surfaceTopY - 1e-4)
                        continue;

                    for (int b = 0; b < s_liveStartBodyShapeCount; b++)
                    {
                        int mVertCount = 0;
                        if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                                obsPrim, ObstacleVertices,
                                LiveStartNegBodyShapes[b], LiveStartNegBodyPool,
                                TargetMinkowskiVertScratch, ref mVertCount,
                                out ConvexPrimitive2D minkowski))
                            continue;
                        if (!TeleportCspaceGeometry2D.TryGetUpperBoundaryOneSidedSlopesAtX(
                                minkowski, TargetMinkowskiVertScratch, x, out double topY,
                                out bool pLeft, out double pLeftSlope, out bool pRight, out double pRightSlope))
                            continue;
                        if (topY < surfaceTopY - 1e-4 || topY > surfaceTopY + 1e-4) continue;

                        if (pLeft)
                        {
                            if (!hasLeft || pLeftSlope < unionLeftSlope) unionLeftSlope = pLeftSlope;
                            hasLeft = true;
                        }
                        if (pRight)
                        {
                            if (!hasRight || pRightSlope > unionRightSlope) unionRightSlope = pRightSlope;
                            hasRight = true;
                        }
                    }
                }
            }

            return hasLeft || hasRight;
        }

        private static TeleportLandingFailure2D MergeFailure(
            TeleportLandingFailure2D current, TeleportLandingFailure2D next)
        {
            return FailurePriority(next) > FailurePriority(current) ? next : current;
        }

        private static int FailurePriority(TeleportLandingFailure2D f)
        {
            switch (f)
            {
                case TeleportLandingFailure2D.GeometryOverflow: return 90;
                case TeleportLandingFailure2D.BudgetExhausted: return 80;
                case TeleportLandingFailure2D.InvalidStartPenetration: return 75;
                case TeleportLandingFailure2D.TraversalBlocked: return 60;
                case TeleportLandingFailure2D.IntentBlocked: return 55;
                case TeleportLandingFailure2D.TargetSeparated: return 40;
                case TeleportLandingFailure2D.OutsideBoundary: return 35;
                case TeleportLandingFailure2D.HeightExceeded: return 30;
                case TeleportLandingFailure2D.NoPlacement: return 10;
                default: return 0;
            }
        }

        private static bool TrySolveSide(
            in TeleportLandingQuery2D query,
            Vec2D originWorld,
            Vec2D bodyOffset,
            double bodyHalfX,
            double bodyHalfY,
            double clearance,
            double maxDist,
            Vec2D targetLocal,
            Vec2D preferredCentre,
            Vec2D preferredRootWorld,
            Vec2D halfPlaneNormal,
            double minCentreProjection,
            double highestCentreLocalY,
            Vec2D startA,
            int bodyShapeCount,
            int obstacleCount,
            int cspaceCount,
            int boundaryEdgeCount,
            ref int outerEdgesState,
            ref int outerEdgeCount,
            ref int totalCandidatesTested,
            ref int totalTraversalChecks,
            ref bool anyBudgetExhausted,
            out Vector2 landingRootWorld,
            out TeleportLandingFailure2D failure)
        {
            landingRootWorld = default;
            failure = TeleportLandingFailure2D.NoPlacement;

            double maxDistSqr = maxDist <= 0.0 ? 1e-10 : (maxDist + 1e-5) * (maxDist + 1e-5);
            bool hasHalfPlane = halfPlaneNormal.SqrMagnitude > 1e-6;

            // Phase 1: Find nearest structural landing Q (terrain + boundary + half-plane + height + target visibility;
            // excludes non-terrain actors so attack intent is purely geometric).
            int candidateCount = 0;
            bool overflow = false;
            s_minDroppedCandidateCost = double.PositiveInfinity;
            s_phaseExamined = 0;
            s_pairwiseChecks = 0;
            s_hardSearchOverflow = false;
            Array.Clear(CspaceExpanded, 0, cspaceCount);
            SeedInitialCandidates(
                preferredCentre, targetLocal, halfPlaneNormal, minCentreProjection,
                highestCentreLocalY, maxDistSqr, hasHalfPlane,
                query.Boundary, originWorld, bodyHalfX, bodyHalfY, clearance,
                cspaceCount, boundaryEdgeCount, includeNonTerrainActors: false,
                ref candidateCount, ref overflow);

            bool foundQ = false;
            Vec2D intentQ = default;
            int examined = 0;
            bool fallbackAdded = false;
            int budget = query.MaximumCandidatesPerSide;

            while (examined < candidateCount && examined < budget)
            {
                SelectBestCandidate(examined, candidateCount);
                Vec2D cand = Candidates[examined++].Centre;
                s_phaseExamined = examined;
                totalCandidatesTested++;

                Vec2D evalCand = cand;
                bool boundaryOk;
                bool terrainOk;
                bool heightOk;
                if (maxDist == 0.0 && s_bodyHasExactOwnerLocalVerts &&
                    Vec2D.SqrDistance(cand, preferredCentre) <= 1e-10 &&
                    TryEvaluateExactZeroDistTargetPlacement(
                        preferredRootWorld, originWorld, query, bodyShapeCount, obstacleCount, boundaryEdgeCount,
                        clearance, includeNonTerrainActors: false,
                        out Vec2D zActualCentreLocal, out Aabb2D zTargetEnvLocal,
                        out bool zBoundaryOk, out bool zTerrainOk))
                {
                    evalCand = zActualCentreLocal;
                    boundaryOk = zBoundaryOk;
                    terrainOk = zTerrainOk;
                    double envCenterY = 0.5 * (zTargetEnvLocal.MinY + zTargetEnvLocal.MaxY);
                    heightOk = !IsFinite(highestCentreLocalY) ||
                        (evalCand.Y <= highestCentreLocalY + 5e-4 && envCenterY <= highestCentreLocalY + 5e-4);
                }
                else
                {
                    boundaryOk = IsEnvelopeInsideBoundary(cand, bodyHalfX + clearance, bodyHalfY + clearance, query.Boundary, boundaryEdgeCount);
                    terrainOk = CheckPlacement(cand, cspaceCount, clearance, includeNonTerrainActors: false);
                    heightOk = !IsFinite(highestCentreLocalY) || cand.Y <= highestCentreLocalY + 5e-4;
                }

                if (boundaryOk && heightOk && terrainOk)
                {
                    if (IsSameTargetSpace(evalCand, targetLocal, obstacleCount, out int separatingCount))
                    {
                        foundQ = true;
                        intentQ = evalCand;
                        break;
                    }
                    failure = TeleportLandingFailure2D.TargetSeparated;
                    // Target blocked by terrain between candidate and target: seed target-side points of ALL
                    // separating obstacles in deterministic surface-distance order (input-order invariant).
                    AddCandidate(targetLocal, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    for (int si = 0; si < separatingCount; si++)
                    {
                        SeedSeparatingObstacleTargetSide(cand, targetLocal, SeparatingObstacles[si], cspaceCount, clearance,
                            preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                            ref candidateCount, ref overflow);
                    }
                    GenerateSeparationCandidatesForPoint(cand, cspaceCount, clearance,
                        preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                        includeNonTerrainActors: false, ref candidateCount, ref overflow);
                }
                else
                {
                    if (!boundaryOk)
                    {
                        failure = TeleportLandingFailure2D.OutsideBoundary;
                        AddBoundaryProjectionCandidates(cand, bodyHalfX + clearance, bodyHalfY + clearance, boundaryEdgeCount,
                            preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                            ref candidateCount, ref overflow);
                    }
                    else if (!heightOk)
                    {
                        failure = TeleportLandingFailure2D.HeightExceeded;
                        if (IsFinite(highestCentreLocalY))
                        {
                            AddCandidate(new Vec2D(cand.X, highestCentreLocalY), preferredCentre, halfPlaneNormal, minCentreProjection,
                                highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                        }
                    }
                    if (!terrainOk)
                    {
                        failure = TeleportLandingFailure2D.NoPlacement;
                        GenerateSeparationCandidatesForPoint(cand, cspaceCount, clearance,
                            preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                            includeNonTerrainActors: false, ref candidateCount, ref overflow);
                    }
                }

                if (!fallbackAdded && (examined == candidateCount || examined >= Math.Min(16, Math.Max(1, budget / 2))))
                {
                    AddFallbackRingSeeds(preferredCentre, preferredCentre, targetLocal, bodyHalfX, bodyHalfY, maxDist,
                        halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                        ref candidateCount, ref overflow);
                    fallbackAdded = true;
                }
            }

            // If hard search cap (pairwise / segment buffer) overflowed, or candidate buffer dropped a closer candidate than foundQ, fail closed.
            if (s_hardSearchOverflow ||
                (foundQ && overflow && Vec2D.SqrDistance(intentQ, preferredCentre) > s_minDroppedCandidateCost - 1e-8))
            {
                anyBudgetExhausted = true;
                failure = TeleportLandingFailure2D.BudgetExhausted;
                return false;
            }

            bool phase1BudgetStopped = !foundQ && (overflow || (examined >= budget && examined < candidateCount));
            if (phase1BudgetStopped)
            {
                anyBudgetExhausted = true;
                failure = TeleportLandingFailure2D.BudgetExhausted;
            }
            if (!foundQ) return false;

            // Phase 2: Fixed attack-intent check at structural landing Q.
            // Prevents the search from bypassing separating floors, solid ledge edges, or independent diagonal barriers
            // simply by shifting the landing far away within radius 9.6.
            totalTraversalChecks++;
            bool travOverflow = false;
            if (!EvaluateIntentAndReachability(
                    startA, intentQ, bodyHalfX, bodyHalfY, bodyShapeCount, query,
                    obstacleCount, cspaceCount, ref outerEdgesState, ref outerEdgeCount,
                    ref travOverflow, out TeleportLandingFailure2D intentFailure))
            {
                if (travOverflow)
                {
                    anyBudgetExhausted = true;
                    s_hardSearchOverflow = true;
                }
                failure = intentFailure;
                return false;
            }

            // Phase 3: Quantize to exact float32 Vector2 and verify full placement + constraints + reachability.
            bool phase3PlacementOk =
                (maxDist == 0.0 && s_bodyHasExactOwnerLocalVerts &&
                 TryEvaluateExactZeroDistTargetPlacement(
                     preferredRootWorld, originWorld, query, bodyShapeCount, obstacleCount, boundaryEdgeCount,
                     clearance, includeNonTerrainActors: true,
                     out _, out _, out bool z3BoundaryOk, out bool z3FullOk))
                ? (z3BoundaryOk && z3FullOk)
                : CheckPlacement(intentQ, cspaceCount, clearance, includeNonTerrainActors: true);
            if (phase3PlacementOk)
            {
                if (TryQuantizeAndVerifyRoot(
                        intentQ, originWorld, bodyOffset, query, bodyHalfX, bodyHalfY, clearance,
                        targetLocal, preferredCentre, preferredRootWorld, halfPlaneNormal, minCentreProjection, highestCentreLocalY,
                        maxDistSqr, hasHalfPlane, startA, bodyShapeCount, obstacleCount, cspaceCount, boundaryEdgeCount,
                        ref outerEdgesState, ref outerEdgeCount, ref totalTraversalChecks, ref anyBudgetExhausted,
                        out Vector2 quantizedRoot, out TeleportLandingFailure2D qFailure))
                {
                    landingRootWorld = quantizedRoot;
                    failure = TeleportLandingFailure2D.None;
                    return true;
                }
                if (s_hardSearchOverflow)
                {
                    anyBudgetExhausted = true;
                    failure = qFailure == TeleportLandingFailure2D.GeometryOverflow
                        ? TeleportLandingFailure2D.GeometryOverflow
                        : TeleportLandingFailure2D.BudgetExhausted;
                    return false;
                }
                failure = MergeFailure(failure, qFailure);
            }

            // Q is occupied by a collidable actor (e.g. solid NPC): search nearby full placements within remaining budget
            // while still enforcing ExactPlacement(B) && SameTargetSpace(B, T) && IntentAndReachability(A*, B).
            int remainingBudget = Math.Max(0, budget - examined);
            if (remainingBudget <= 0)
            {
                anyBudgetExhausted = true;
                failure = TeleportLandingFailure2D.BudgetExhausted;
                return false;
            }

            candidateCount = 0;
            overflow = false;
            s_minDroppedCandidateCost = double.PositiveInfinity;
            s_phaseExamined = 0;
            s_pairwiseChecks = 0;
            s_hardSearchOverflow = false;
            Array.Clear(CspaceExpanded, 0, cspaceCount);
            int actorExamined = 0;
            bool actorFallbackAdded = false;
            GenerateSeparationCandidatesForPoint(intentQ, cspaceCount, clearance,
                preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                includeNonTerrainActors: true, ref candidateCount, ref overflow);
            if (s_hardSearchOverflow)
            {
                anyBudgetExhausted = true;
                failure = TeleportLandingFailure2D.BudgetExhausted;
                return false;
            }

            while (actorExamined < candidateCount && actorExamined < remainingBudget)
            {
                SelectBestCandidate(actorExamined, candidateCount);
                Vec2D cand = Candidates[actorExamined++].Centre;
                s_phaseExamined = actorExamined;
                totalCandidatesTested++;

                bool boundaryOk = IsEnvelopeInsideBoundary(cand, bodyHalfX + clearance, bodyHalfY + clearance, query.Boundary, boundaryEdgeCount);
                bool heightOk = !IsFinite(highestCentreLocalY) || cand.Y <= highestCentreLocalY + 5e-4;
                bool fullOk = CheckPlacement(cand, cspaceCount, clearance, includeNonTerrainActors: true);

                if (boundaryOk && heightOk && fullOk && IsSameTargetSpace(cand, targetLocal, obstacleCount, out _))
                {
                    if (s_hardSearchOverflow ||
                        (overflow && Vec2D.SqrDistance(cand, preferredCentre) > s_minDroppedCandidateCost - 1e-8))
                    {
                        anyBudgetExhausted = true;
                        failure = TeleportLandingFailure2D.BudgetExhausted;
                        return false;
                    }
                    if (TryQuantizeAndVerifyRoot(
                            cand, originWorld, bodyOffset, query, bodyHalfX, bodyHalfY, clearance,
                            targetLocal, preferredCentre, preferredRootWorld, halfPlaneNormal, minCentreProjection, highestCentreLocalY,
                            maxDistSqr, hasHalfPlane, startA, bodyShapeCount, obstacleCount, cspaceCount, boundaryEdgeCount,
                            ref outerEdgesState, ref outerEdgeCount, ref totalTraversalChecks, ref anyBudgetExhausted,
                            out Vector2 quantizedRoot, out TeleportLandingFailure2D bFailure))
                    {
                        landingRootWorld = quantizedRoot;
                        failure = TeleportLandingFailure2D.None;
                        return true;
                    }
                    if (s_hardSearchOverflow)
                    {
                        anyBudgetExhausted = true;
                        failure = bFailure == TeleportLandingFailure2D.GeometryOverflow
                            ? TeleportLandingFailure2D.GeometryOverflow
                            : TeleportLandingFailure2D.BudgetExhausted;
                        return false;
                    }
                    failure = MergeFailure(failure, bFailure);
                }
                else
                {
                    if (!boundaryOk)
                        AddBoundaryProjectionCandidates(cand, bodyHalfX + clearance, bodyHalfY + clearance, boundaryEdgeCount,
                            preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                            ref candidateCount, ref overflow);
                    if (!fullOk)
                    {
                        GenerateSeparationCandidatesForPoint(cand, cspaceCount, clearance,
                            preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                            includeNonTerrainActors: true, ref candidateCount, ref overflow);
                        if (s_hardSearchOverflow)
                        {
                            anyBudgetExhausted = true;
                            failure = TeleportLandingFailure2D.BudgetExhausted;
                            return false;
                        }
                    }
                }

                if (!actorFallbackAdded && (actorExamined == candidateCount || actorExamined >= Math.Min(16, Math.Max(1, remainingBudget / 2))))
                {
                    AddFallbackRingSeeds(intentQ, preferredCentre, targetLocal, bodyHalfX, bodyHalfY, maxDist,
                        halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                        ref candidateCount, ref overflow);
                    actorFallbackAdded = true;
                }
            }

            if (s_hardSearchOverflow || overflow || (actorExamined >= remainingBudget && actorExamined < candidateCount))
            {
                anyBudgetExhausted = true;
                failure = MergeFailure(failure, TeleportLandingFailure2D.BudgetExhausted);
            }
            return false;
        }

        private static bool TryEvaluateExactZeroDistTargetPlacement(
            Vec2D preferredRootWorld,
            Vec2D originWorld,
            in TeleportLandingQuery2D query,
            int bodyShapeCount,
            int obstacleCount,
            int boundaryEdgeCount,
            double clearance,
            bool includeNonTerrainActors,
            out Vec2D actualCentreLocal,
            out Aabb2D targetEnvLocal,
            out bool boundaryOk,
            out bool placementOk)
        {
            actualCentreLocal = default;
            targetEnvLocal = default;
            boundaryOk = false;
            placementOk = false;
            Vector2 exactPreferredRoot = new Vector2((float)preferredRootWorld.X, (float)preferredRootWorld.Y);
            if (!IsFinite(exactPreferredRoot.x) || !IsFinite(exactPreferredRoot.y))
                return false;
            if (!TryPredictActualRootPose(exactPreferredRoot, out Vector2 actualRoot, out Vector2 actualCentreWorld, out Matrix4x4 targetShapeOwnerMatrix))
                return false;
            if (actualRoot.x != exactPreferredRoot.x || actualRoot.y != exactPreferredRoot.y)
                return false;
            if (!TryBuildQuantizedTargetBodyShapes(targetShapeOwnerMatrix, originWorld, bodyShapeCount, out targetEnvLocal))
                return false;

            actualCentreLocal = new Vec2D(actualCentreWorld.x, actualCentreWorld.y) - originWorld;
            boundaryOk = !query.Boundary || IsAabbInsideExtractedBoundary(targetEnvLocal.Expanded(clearance), boundaryEdgeCount);
            placementOk = CheckTargetPoseExactPlacement(targetEnvLocal, bodyShapeCount, obstacleCount, clearance, includeNonTerrainActors);
            return true;
        }

        private static bool CheckPlacement(
            Vec2D centre, int cspaceCount, double clearance, bool includeNonTerrainActors)
        {
            double req = clearance - 1e-4;
            Aabb2D ptBox = new Aabb2D(centre.X, centre.Y, centre.X, centre.Y);

            for (int i = 0; i < cspaceCount; i++)
            {
                bool isTerrain = (CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) != 0;
                if (!includeNonTerrainActors && !isTerrain) continue;

                if (!CspaceItems[i].Primitive.Aabb.Overlaps(ptBox, clearance + 1e-4)) continue;

                double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                    centre, CspaceItems[i].Primitive, CspaceVertices, out _, out _);
                if (sd < req)
                    return false;
            }

            return true;
        }

        private static bool IsSameTargetSpace(Vec2D landingCentre, Vec2D targetLocal, int obstacleCount, out int separatingCount)
        {
            separatingCount = 0;
            for (int i = 0; i < obstacleCount; i++)
            {
                if ((Obstacles[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (TeleportCspaceGeometry2D.HalfOpenSegmentBlockedByObstacle(
                        landingCentre, targetLocal, Obstacles[i].Primitive, ObstacleVertices))
                {
                    double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                        targetLocal, Obstacles[i].Primitive, ObstacleVertices, out _, out _);
                    SeparatingObstacles[separatingCount] = i;
                    SeparatingObsDists[separatingCount] = sd;
                    separatingCount++;
                }
            }
            if (separatingCount <= 1)
                return separatingCount == 0;

            // Deterministic insertion sort by true surface distance, breaking ties strictly by geometry (never input index).
            for (int i = 1; i < separatingCount; i++)
            {
                int keyIdx = SeparatingObstacles[i];
                double keyDist = SeparatingObsDists[i];
                Aabb2D keyBox = Obstacles[keyIdx].Primitive.Aabb;
                int j = i - 1;
                while (j >= 0 && CompareSeparatingObstacle(SeparatingObstacles[j], SeparatingObsDists[j], keyBox, keyDist) > 0)
                {
                    SeparatingObstacles[j + 1] = SeparatingObstacles[j];
                    SeparatingObsDists[j + 1] = SeparatingObsDists[j];
                    j--;
                }
                SeparatingObstacles[j + 1] = keyIdx;
                SeparatingObsDists[j + 1] = keyDist;
            }
            return false;
        }

        private static int CompareSeparatingObstacle(int idxA, double distA, in Aabb2D boxB, double distB)
        {
            if (Math.Abs(distA - distB) > 1e-9) return distA < distB ? -1 : 1;
            Aabb2D boxA = Obstacles[idxA].Primitive.Aabb;
            if (Math.Abs(boxA.MinX - boxB.MinX) > 1e-9) return boxA.MinX < boxB.MinX ? -1 : 1;
            if (Math.Abs(boxA.MinY - boxB.MinY) > 1e-9) return boxA.MinY < boxB.MinY ? -1 : 1;
            if (Math.Abs(boxA.MaxX - boxB.MaxX) > 1e-9) return boxA.MaxX < boxB.MaxX ? -1 : 1;
            if (Math.Abs(boxA.MaxY - boxB.MaxY) > 1e-9) return boxA.MaxY < boxB.MaxY ? -1 : 1;
            return 0;
        }

        private static void SeedSeparatingObstacleTargetSide(
            Vec2D cand, Vec2D targetLocal, int obsIdx, int cspaceCount, double clearance,
            Vec2D preferredCentre, Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            double pad = clearance + 2e-4;
            Vec2D dir = cand - targetLocal;
            double len = dir.Magnitude;
            if (len <= 1e-6) return;

            for (int i = 0; i < cspaceCount; i++)
            {
                if (CspaceItems[i].ObstacleIndex != obsIdx) continue;
                Aabb2D aabb = CspaceItems[i].Primitive.Aabb;
                // Project onto the four cardinal clearance faces of the separating obstacle's C-space
                // at both cand's and target's orthogonal coordinates (directly finds wall-facing interior landings).
                AddCandidate(new Vec2D(aabb.MinX - pad, cand.Y), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(aabb.MaxX + pad, cand.Y), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(aabb.MinX - pad, targetLocal.Y), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(aabb.MaxX + pad, targetLocal.Y), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(cand.X, aabb.MaxY + pad), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(cand.X, aabb.MinY - pad), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);

                // Also project targetLocal directly onto the separating obstacle's offset boundary.
                if (TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(
                        CspaceItems[i].Primitive, CspaceVertices, PairSegA0, PairSegA1, out int segCount, pad))
                {
                    for (int s = 0; s < segCount; s++)
                    {
                        Vec2D proj = TeleportCspaceGeometry2D.ClosestPointOnSegment(targetLocal, PairSegA0[s], PairSegA1[s]);
                        AddCandidate(proj, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    }
                }
                else
                {
                    overflow = true;
                    s_hardSearchOverflow = true;
                    s_minDroppedCandidateCost = 0.0;
                }
            }
        }

        private static bool IsEnvelopeInsideBoundary(
            Vec2D centreLocal, double halfX, double halfY, PolygonCollider2D boundary, int boundaryEdgeCount)
        {
            if (!boundary) return true;
            return IsAabbInsideExtractedBoundary(
                new Aabb2D(centreLocal.X - halfX, centreLocal.Y - halfY, centreLocal.X + halfX, centreLocal.Y + halfY),
                boundaryEdgeCount);
        }

        private static bool IsAabbInsideExtractedBoundary(in Aabb2D envLocal, int boundaryEdgeCount)
        {
            if (boundaryEdgeCount <= 0) return false;
            double minX = envLocal.MinX, maxX = envLocal.MaxX;
            double minY = envLocal.MinY, maxY = envLocal.MaxY;
            double cx = 0.5 * (minX + maxX);
            double cy = 0.5 * (minY + maxY);

            bool cIn = false, llIn = false, lrIn = false, urIn = false, ulIn = false;
            bool cOn = false, llOn = false, lrOn = false, urOn = false, ulOn = false;
            double clipMinX = minX + 1e-4, clipMaxX = maxX - 1e-4;
            double clipMinY = minY + 1e-4, clipMaxY = maxY - 1e-4;

            for (int i = 0; i < boundaryEdgeCount; i++)
            {
                Vec2D a = BoundarySegA[i];
                Vec2D b = BoundarySegB[i];

                StepBoundaryRayCast(cx, cy, a.X, a.Y, b.X, b.Y, ref cIn, ref cOn);
                StepBoundaryRayCast(minX, minY, a.X, a.Y, b.X, b.Y, ref llIn, ref llOn);
                StepBoundaryRayCast(maxX, minY, a.X, a.Y, b.X, b.Y, ref lrIn, ref lrOn);
                StepBoundaryRayCast(maxX, maxY, a.X, a.Y, b.X, b.Y, ref urIn, ref urOn);
                StepBoundaryRayCast(minX, maxY, a.X, a.Y, b.X, b.Y, ref ulIn, ref ulOn);

                if (clipMaxX > clipMinX && clipMaxY > clipMinY)
                {
                    double start = 0.0, end = 1.0;
                    if (ClipAxisDouble(a.X, b.X - a.X, clipMinX, clipMaxX, ref start, ref end) &&
                        ClipAxisDouble(a.Y, b.Y - a.Y, clipMinY, clipMaxY, ref start, ref end))
                        return false;
                }
            }

            return (cIn || cOn) && (llIn || llOn) && (lrIn || lrOn) && (urIn || urOn) && (ulIn || ulOn);
        }

        private static void StepBoundaryRayCast(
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

        private static bool ClipAxisDouble(double origin, double delta, double minimum, double maximum, ref double start, ref double end)
        {
            if (Math.Abs(delta) < 1e-9) return origin > minimum && origin < maximum;
            double first = (minimum - origin) / delta;
            double last = (maximum - origin) / delta;
            if (first > last) (first, last) = (last, first);
            if (first > start) start = first;
            if (last < end) end = last;
            return start <= end;
        }

        // =========================================================================
        // Unified Symmetric Intent + Monotone Reachability Model
        // =========================================================================

        private static bool EvaluateIntentAndReachability(
            Vec2D a, Vec2D b, double bodyHalfX, double bodyHalfY, int bodyShapeCount,
            in TeleportLandingQuery2D query,
            int obstacleCount, int cspaceCount,
            ref int outerEdgesState, ref int outerEdgeCount,
            ref bool overflow, out TeleportLandingFailure2D failure)
        {
            failure = TeleportLandingFailure2D.None;

            // Normalize endpoints symmetrically: H = higher endpoint, L = lower endpoint.
            // Guarantees Reachable(A, B) == Reachable(B, A) and identical intent classification in both directions.
            Vec2D H, L;
            if (a.Y > b.Y + 1e-7 || (Math.Abs(a.Y - b.Y) <= 1e-7 && a.X <= b.X))
            {
                H = a;
                L = b;
            }
            else
            {
                H = b;
                L = a;
            }

            Aabb2D sweepAabb = new Aabb2D(
                Math.Min(H.X, L.X), Math.Min(H.Y, L.Y),
                Math.Max(H.X, L.X), Math.Max(H.Y, L.Y));

            int penetratedCount = 0;
            bool anyNearBox = false;
            for (int i = 0; i < cspaceCount; i++)
            {
                CspaceThroughWall[i] = false;
                CspacePenetrated[i] = false;
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (!CspaceItems[i].Primitive.Aabb.Overlaps(sweepAabb, PinchEps)) continue;
                anyNearBox = true;

                double segSd = TeleportCspaceGeometry2D.SegmentSignedDistanceToConvex(
                    H, L, CspaceItems[i].Primitive, CspaceVertices);
                if (segSd < -TouchEps)
                {
                    CspacePenetrated[i] = true;
                    penetratedCount++;
                }
            }

            // Provably equivalent fast path: zero solid terrain obstacles even within PinchEps of the monotone box.
            if (!anyNearBox)
                return true;

            // If direct straight-line sweep penetrates solid terrain, classify penetrated obstacles using the
            // seam-stripped connected outer contour (100% decomposition-invariant):
            //   (1) ThroughWall: static non-trigger Platform component spanning full vertical motion band Y with pure vertical faces.
            //   (2) Continuous Support Contour E_Gamma_H: monotone downward support surface from H toward L.
            if (penetratedCount > 0)
            {
                if (outerEdgesState < 0)
                {
                    overflow = true;
                    failure = TeleportLandingFailure2D.GeometryOverflow;
                    return false;
                }
                if (outerEdgesState == 0)
                {
                    if (!TryBuildOuterContourEdges(obstacleCount, out outerEdgeCount))
                    {
                        outerEdgeCount = 0;
                        outerEdgesState = -1;
                        overflow = true;
                        failure = TeleportLandingFailure2D.GeometryOverflow;
                        return false;
                    }
                    outerEdgesState = 1;
                }

                double bandMinY = L.Y - bodyHalfY;
                double bandMaxY = H.Y + bodyHalfY;

                int nonWallPenetratedCount = 0;
                for (int i = 0; i < cspaceCount; i++)
                {
                    if (!CspacePenetrated[i] || CspaceThroughWall[i]) continue;
                    if (query.AllowThroughFullHeightWall &&
                        TryMarkFullHeightStaticVerticalWallBandComponent(
                            CspaceItems[i].ObstacleIndex, H, L, bodyHalfX, bandMinY, bandMaxY,
                            obstacleCount, outerEdgeCount, cspaceCount))
                    {
                        // Marked all CspaceItems belonging to this band-restricted vertical wall component.
                    }
                    else
                    {
                        nonWallPenetratedCount++;
                    }
                }

                if (nonWallPenetratedCount > 0)
                {
                    if (!query.AllowStepSupportTraversal)
                    {
                        failure = TeleportLandingFailure2D.IntentBlocked;
                        return false;
                    }

                    // Extract monotone downward support contour Gamma_H from H toward L.
                    double signX = L.X >= H.X ? 1.0 : -1.0;
                    int contourCount = ExtractMonotoneSupportContour(
                        H, L, bodyHalfX, bodyHalfY, signX, obstacleCount, outerEdgeCount, ref overflow);

                    if (overflow)
                    {
                        failure = TeleportLandingFailure2D.BudgetExhausted;
                        return false;
                    }
                    if (contourCount <= 0)
                    {
                        failure = TeleportLandingFailure2D.IntentBlocked;
                        return false;
                    }

                    // Build exact swept body convex primitives W_b = Seg(H, L) (+) BodyShapes[b] once for exact penetration proof.
                    if (!TryBuildSweptBodyPrimitives(H, L, bodyShapeCount))
                    {
                        overflow = true;
                        failure = TeleportLandingFailure2D.GeometryOverflow;
                        return false;
                    }

                    // Verify every non-ThroughWall penetrated obstacle is a static non-trigger non-AirPlatform surface
                    // whose actual penetrated region lies strictly inside E_Gamma_H (with exact critical-X solid vertical continuity).
                    for (int i = 0; i < cspaceCount; i++)
                    {
                        if (!CspacePenetrated[i] || CspaceThroughWall[i]) continue;
                        ObstacleFlags flags = CspaceItems[i].Flags;
                        if ((flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0)
                        {
                            failure = TeleportLandingFailure2D.IntentBlocked;
                            return false;
                        }

                        if (!IsPenetratedObstacleUnderSupportContour(
                                CspaceItems[i].ObstacleIndex, H, L, bodyHalfX, bodyShapeCount,
                                contourCount, obstacleCount, ref overflow))
                        {
                            failure = overflow ? TeleportLandingFailure2D.BudgetExhausted : TeleportLandingFailure2D.IntentBlocked;
                            return false;
                        }
                    }

                    // Reject independent intervening shelves above the lower endpoint L when invoking step-support exemption.
                    if (HasIntermediateFloorAtLowerEndpoint(L, H.Y, cspaceCount, ref overflow))
                    {
                        failure = overflow ? TeleportLandingFailure2D.BudgetExhausted : TeleportLandingFailure2D.IntentBlocked;
                        return false;
                    }
                }
            }

            // Unified final reachability & two-obstacle pinch clearance check on ALL paths (direct, ThroughWall, and step-support).
            // Fast skip only when zero non-ThroughWall solid obstacles overlap the monotone box (+ PinchEps).
            bool anyActiveNonWall = false;
            for (int i = 0; i < cspaceCount; i++)
            {
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0 || CspaceThroughWall[i]) continue;
                if (CspaceItems[i].Primitive.Aabb.Overlaps(sweepAabb, PinchEps))
                {
                    anyActiveNonWall = true;
                    break;
                }
            }
            if (!anyActiveNonWall)
                return true;

            if (!IsMonotoneReachable(H, L, cspaceCount, ref overflow))
            {
                failure = overflow ? TeleportLandingFailure2D.BudgetExhausted : TeleportLandingFailure2D.TraversalBlocked;
                return false;
            }

            return true;
        }

        private static bool TryBuildSweptBodyPrimitives(Vec2D H, Vec2D L, int bodyShapeCount)
        {
            SegHLVertices[0] = H;
            SegHLVertices[1] = L;
            int segCount = Vec2D.SqrDistance(H, L) <= TeleportCspaceGeometry2D.CoincidentSqrEps ? 1 : 2;
            var segPrim = new ConvexPrimitive2D
            {
                VertexOffset = 0,
                VertexCount = segCount,
                Radius = 0.0,
                Aabb = TeleportCspaceGeometry2D.ComputeAabb(SegHLVertices, 0, segCount, 0.0)
            };
            int vOff = 0;
            for (int b = 0; b < bodyShapeCount; b++)
            {
                if (!TeleportCspaceGeometry2D.TryComputeMinkowskiSum(
                        segPrim, SegHLVertices,
                        BodyShapes[b], BodyVertices,
                        SweptBodyVertices, ref vOff,
                        out SweptBodyPrims[b]))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Decomposition-invariant full-height static vertical wall test on the band-restricted connected component
        /// of seedObsIdx inside (bandMinY, bandMaxY). Restricting connectivity to obstacles intersecting the open
        /// motion band isolates a wall from a room floor below bandMinY while uniting split wall pieces AND any
        /// flush/overlapping shelves or T-junctions attached inside the motion band.
        /// </summary>
        private static bool TryMarkFullHeightStaticVerticalWallBandComponent(
            int seedObsIdx, Vec2D H, Vec2D L, double bodyHalfX,
            double bandMinY, double bandMaxY, int obstacleCount, int outerEdgeCount, int cspaceCount)
        {
            if (seedObsIdx < 0 || seedObsIdx >= obstacleCount) return false;
            ObstacleMeta seedMeta = Obstacles[seedObsIdx];
            if ((seedMeta.Flags & ObstacleFlags.SolidTerrain) == 0) return false;
            if ((seedMeta.Flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving | ObstacleFlags.OutlineEdge)) != 0)
                return false;
            if (seedMeta.Primitive.VertexCount < 3) return false;
            if (seedMeta.Primitive.Aabb.MaxY <= bandMinY + 1e-4 || seedMeta.Primitive.Aabb.MinY >= bandMaxY - 1e-4)
                return false;

            // 1. BFS connected static solid obstacles touching/overlapping strictly inside the open band (bandMinY, bandMaxY).
            //    Reuse ObstacleParent as membership mark (0 = not in component, 1 = in component) and BfsQueue as queue.
            double openBandLo = bandMinY + 1e-3;
            double openBandHi = bandMaxY - 1e-3;
            for (int o = 0; o < obstacleCount; o++) ObstacleParent[o] = 0;
            int qHead = 0, qTail = 0;
            ObstacleParent[seedObsIdx] = 1;
            BfsQueue[qTail++] = seedObsIdx;

            while (qHead < qTail)
            {
                int cur = BfsQueue[qHead++];
                ConvexPrimitive2D curPrim = Obstacles[cur].Primitive;
                for (int nxt = 0; nxt < obstacleCount; nxt++)
                {
                    if (ObstacleParent[nxt] != 0) continue;
                    ObstacleMeta nm = Obstacles[nxt];
                    if ((nm.Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    if (nm.Primitive.Aabb.MaxY <= openBandLo || nm.Primitive.Aabb.MinY >= openBandHi)
                        continue;
                    if (!curPrim.Aabb.Overlaps(nm.Primitive.Aabb, 1e-3)) continue;
                    if (!AreObstaclesTouchingOrOverlappingInBand(curPrim, nm.Primitive, openBandLo, openBandHi)) continue;

                    // If a connected piece inside the band is non-static/trigger/AirPlatform/outline/non-polygon, reject wall exemption.
                    if ((nm.Flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving | ObstacleFlags.OutlineEdge)) != 0 ||
                        nm.Primitive.VertexCount < 3)
                        return false;

                    ObstacleParent[nxt] = 1;
                    if (qTail >= BfsQueue.Length) return false; // fail-closed
                    BfsQueue[qTail++] = nxt;
                }
            }

            // 2. Two-pass order-independent inspection of ALL outer contour edges intersecting (bandMinY, bandMaxY).
            //    Pass 1 validates verticality and finds deterministic global extreme endpoints on each face (left / right),
            //    so the canonical face line is strictly invariant to edge/collider order and unequal horizontal splits.
            Vec2D leftMinP = default, leftMaxP = default;
            Vec2D rightMinP = default, rightMaxP = default;
            int leftCount = 0;
            int rightCount = 0;

            for (int i = 0; i < outerEdgeCount; i++)
            {
                DirectedEdge e = OuterEdges[i];
                if (ObstacleParent[e.ObstacleIndex] == 0) continue;

                double eMinY = Math.Min(e.A.Y, e.B.Y);
                double eMaxY = Math.Max(e.A.Y, e.B.Y);
                if (eMaxY <= bandMinY + 1e-4 || eMinY >= bandMaxY - 1e-4)
                    continue;

                if (e.IsArc || Math.Abs(e.Normal.X) < WallVerticalNormalX)
                    return false;

                Vec2D loPt = e.A.Y < e.B.Y || (e.A.Y == e.B.Y && e.A.X <= e.B.X) ? e.A : e.B;
                Vec2D hiPt = e.A.Y > e.B.Y || (e.A.Y == e.B.Y && e.A.X >= e.B.X) ? e.A : e.B;

                if (e.Normal.X < 0.0)
                {
                    if (leftCount == 0)
                    {
                        leftMinP = loPt;
                        leftMaxP = hiPt;
                    }
                    else
                    {
                        if (loPt.Y < leftMinP.Y || (loPt.Y == leftMinP.Y && loPt.X < leftMinP.X)) leftMinP = loPt;
                        if (hiPt.Y > leftMaxP.Y || (hiPt.Y == leftMaxP.Y && hiPt.X > leftMaxP.X)) leftMaxP = hiPt;
                    }
                    if (leftCount >= BlockedScratch.Length) return false;
                    BlockedScratch[leftCount++] = new YInterval { Lo = eMinY, Hi = eMaxY };
                }
                else
                {
                    if (rightCount == 0)
                    {
                        rightMinP = loPt;
                        rightMaxP = hiPt;
                    }
                    else
                    {
                        if (loPt.Y < rightMinP.Y || (loPt.Y == rightMinP.Y && loPt.X < rightMinP.X)) rightMinP = loPt;
                        if (hiPt.Y > rightMaxP.Y || (hiPt.Y == rightMaxP.Y && hiPt.X > rightMaxP.X)) rightMaxP = hiPt;
                    }
                    if (rightCount >= FreeMid.Length) return false;
                    FreeMid[rightCount++] = new YInterval { Lo = eMinY, Hi = eMaxY };
                }
            }

            if (leftCount == 0 || rightCount == 0)
                return false;

            Vec2D dL = leftMaxP - leftMinP;
            double lenL = Math.Sqrt(dL.SqrMagnitude);
            Vec2D dR = rightMaxP - rightMinP;
            double lenR = Math.Sqrt(dR.SqrMagnitude);
            if (lenL <= 1e-6 || lenR <= 1e-6)
                return false;

            // Canonical outward unit normals derived from the global bottom-to-top face spans.
            Vec2D leftRefN = new Vec2D(-dL.Y / lenL, dL.X / lenL);
            Vec2D rightRefN = new Vec2D(dR.Y / lenR, -dR.X / lenR);
            if (Math.Abs(leftRefN.X) < WallVerticalNormalX || Math.Abs(rightRefN.X) < WallVerticalNormalX)
                return false;
            double leftRefOffset = Vec2D.Dot(leftRefN, leftMinP);
            double rightRefOffset = Vec2D.Dot(rightRefN, rightMinP);

            // Pass 2: Verify every intersecting face edge lies collinearly within 2mm of its canonical face line.
            for (int i = 0; i < outerEdgeCount; i++)
            {
                DirectedEdge e = OuterEdges[i];
                if (ObstacleParent[e.ObstacleIndex] == 0) continue;

                double eMinY = Math.Min(e.A.Y, e.B.Y);
                double eMaxY = Math.Max(e.A.Y, e.B.Y);
                if (eMaxY <= bandMinY + 1e-4 || eMinY >= bandMaxY - 1e-4)
                    continue;

                if (e.Normal.X < 0.0)
                {
                    if (Vec2D.Dot(e.Normal, leftRefN) < WallVerticalNormalX ||
                        Math.Abs(Vec2D.Dot(leftRefN, e.A) - leftRefOffset) > 2e-3 ||
                        Math.Abs(Vec2D.Dot(leftRefN, e.B) - leftRefOffset) > 2e-3)
                        return false;
                }
                else
                {
                    if (Vec2D.Dot(e.Normal, rightRefN) < WallVerticalNormalX ||
                        Math.Abs(Vec2D.Dot(rightRefN, e.A) - rightRefOffset) > 2e-3 ||
                        Math.Abs(Vec2D.Dot(rightRefN, e.B) - rightRefOffset) > 2e-3)
                        return false;
                }
            }

            double leftAtBandMin = (leftRefOffset - leftRefN.Y * bandMinY) / leftRefN.X;
            double rightAtBandMin = (rightRefOffset - rightRefN.Y * bandMinY) / rightRefN.X;
            double leftAtBandMax = (leftRefOffset - leftRefN.Y * bandMaxY) / leftRefN.X;
            double rightAtBandMax = (rightRefOffset - rightRefN.Y * bandMaxY) / rightRefN.X;
            if (rightAtBandMin < leftAtBandMin - 1e-3 || rightAtBandMax < leftAtBandMax - 1e-3)
                return false;

            // 3. Both left and right outer faces must continuously cover the entire motion band [bandMinY, bandMaxY].
            int mergedLeft = MergeYIntervals(BlockedScratch, leftCount, MergedBlocked, 2e-3);
            bool leftCovers = false;
            for (int i = 0; i < mergedLeft; i++)
                if (MergedBlocked[i].Lo <= bandMinY + 2e-3 && MergedBlocked[i].Hi >= bandMaxY - 2e-3)
                { leftCovers = true; break; }
            if (!leftCovers) return false;

            int mergedRight = MergeYIntervals(FreeMid, rightCount, FreeNext, 2e-3);
            bool rightCovers = false;
            for (int i = 0; i < mergedRight; i++)
                if (FreeNext[i].Lo <= bandMinY + 2e-3 && FreeNext[i].Hi >= bandMaxY - 2e-3)
                { rightCovers = true; break; }
            if (!rightCovers) return false;

            // 4. Endpoints H and L must lie completely on opposite horizontal sides of the wall faces at their respective Y.
            double leftAtH = (leftRefOffset - leftRefN.Y * H.Y) / leftRefN.X;
            double rightAtH = (rightRefOffset - rightRefN.Y * H.Y) / rightRefN.X;
            double leftAtL = (leftRefOffset - leftRefN.Y * L.Y) / leftRefN.X;
            double rightAtL = (rightRefOffset - rightRefN.Y * L.Y) / rightRefN.X;
            bool hLeftLRight = (H.X + bodyHalfX <= leftAtH + 1e-3) && (L.X - bodyHalfX >= rightAtL - 1e-3);
            bool lLeftHRight = (L.X + bodyHalfX <= leftAtL + 1e-3) && (H.X - bodyHalfX >= rightAtH - 1e-3);
            if (!hLeftLRight && !lLeftHRight) return false;

            // 5. Propagate ThroughWall only to CspaceItems belonging to this band-component.
            for (int j = 0; j < cspaceCount; j++)
            {
                if ((CspaceItems[j].Flags & ObstacleFlags.SolidTerrain) != 0 &&
                    ObstacleParent[CspaceItems[j].ObstacleIndex] != 0)
                    CspaceThroughWall[j] = true;
            }
            return true;
        }

        private static bool IsSolidVolumeObstacle(int obsIdx)
        {
            ObstacleMeta m = Obstacles[obsIdx];
            if ((m.Flags & ObstacleFlags.SolidTerrain) == 0) return false;
            if ((m.Flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0)
                return false;
            if ((m.Flags & ObstacleFlags.OutlineEdge) != 0 && m.Primitive.Radius <= TeleportCspaceGeometry2D.GeomEps)
                return false;
            return true;
        }

        private static bool TryBuildOuterContourEdges(int obstacleCount, out int outerEdgeCount)
        {
            outerEdgeCount = 0;
            int rawCount = 0;

            for (int i = 0; i < obstacleCount; i++)
            {
                ObstacleMeta meta = Obstacles[i];
                if ((meta.Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if ((meta.Flags & (ObstacleFlags.AirPlatform | ObstacleFlags.Trigger | ObstacleFlags.DynamicOrMoving)) != 0)
                    continue;

                ConvexPrimitive2D prim = meta.Primitive;
                int off = prim.VertexOffset;
                int n = prim.VertexCount;
                double r = prim.Radius;

                if ((meta.Flags & ObstacleFlags.OutlineEdge) != 0 && n == 2)
                {
                    Vec2D p0 = ObstacleVertices[off];
                    Vec2D p1 = ObstacleVertices[off + 1];
                    Vec2D e = p1 - p0;
                    double el = e.Magnitude;
                    if (el <= TeleportCspaceGeometry2D.GeomEps) continue;
                    Vec2D n1 = new Vec2D(e.Y / el, -e.X / el);
                    Vec2D n2 = -n1;
                    if (rawCount + 2 > MaxRawEdges) return false;
                    RawEdges[rawCount++] = new DirectedEdge { A = p0 + n1 * r, B = p1 + n1 * r, Normal = n1, ColliderIndex = meta.ColliderIndex, ObstacleIndex = i, Valid = true };
                    RawEdges[rawCount++] = new DirectedEdge { A = p1 + n2 * r, B = p0 + n2 * r, Normal = n2, ColliderIndex = meta.ColliderIndex, ObstacleIndex = i, Valid = true };
                    // Positive-radius Edge/Outline segments are capsules: emit exact semicircular endcaps trimmed against siblings.
                    if (r > TeleportCspaceGeometry2D.GeomEps)
                    {
                        if (!TryAppendQuadrantMonotoneCornerArcs(p1, r, n1, n2, meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount) ||
                            !TryAppendQuadrantMonotoneCornerArcs(p0, r, n2, n1, meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount))
                            return false;
                    }
                }
                else if (n >= 3)
                {
                    // Emit exact exterior offset segments (handles both r == 0 sharp polygons and r > 0 rounded obstacles!).
                    for (int k = 0; k < n; k++)
                    {
                        Vec2D a = ObstacleVertices[off + k];
                        Vec2D b = ObstacleVertices[off + (k + 1) % n];
                        Vec2D e = b - a;
                        double el = e.Magnitude;
                        if (el <= TeleportCspaceGeometry2D.GeomEps) continue;
                        Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                        if (rawCount >= MaxRawEdges) return false;
                        RawEdges[rawCount++] = new DirectedEdge
                        {
                            A = a + nrm * r,
                            B = b + nrm * r,
                            Normal = nrm,
                            ColliderIndex = meta.ColliderIndex,
                            ObstacleIndex = i,
                            Valid = true
                        };
                    }

                    // For rounded polygons (r > 0), emit exact quadrant-monotone corner arcs connecting adjacent offset edges.
                    if (r > TeleportCspaceGeometry2D.GeomEps)
                    {
                        for (int k = 0; k < n; k++)
                        {
                            Vec2D vPrev = ObstacleVertices[off + (k + n - 1) % n];
                            Vec2D vCurr = ObstacleVertices[off + k];
                            Vec2D vNext = ObstacleVertices[off + (k + 1) % n];
                            Vec2D ePrev = vCurr - vPrev;
                            Vec2D eNext = vNext - vCurr;
                            double lPrev = ePrev.Magnitude;
                            double lNext = eNext.Magnitude;
                            if (lPrev <= TeleportCspaceGeometry2D.GeomEps || lNext <= TeleportCspaceGeometry2D.GeomEps) continue;
                            Vec2D nPrev = new Vec2D(ePrev.Y / lPrev, -ePrev.X / lPrev);
                            Vec2D nNext = new Vec2D(eNext.Y / lNext, -eNext.X / lNext);
                            if (!TryAppendQuadrantMonotoneCornerArcs(
                                    vCurr, r, nPrev, nNext, meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount))
                                return false;
                        }
                    }
                }
                else if (n == 2 && r > TeleportCspaceGeometry2D.GeomEps)
                {
                    // Capsule obstacle: 2 offset segments + 2 semicircular endcaps split into quadrant-monotone arcs.
                    Vec2D p0 = ObstacleVertices[off];
                    Vec2D p1 = ObstacleVertices[off + 1];
                    Vec2D e = p1 - p0;
                    double el = e.Magnitude;
                    if (el <= TeleportCspaceGeometry2D.GeomEps) continue;
                    Vec2D n1 = new Vec2D(e.Y / el, -e.X / el);
                    Vec2D n2 = -n1;
                    if (rawCount + 2 > MaxRawEdges) return false;
                    RawEdges[rawCount++] = new DirectedEdge { A = p0 + n1 * r, B = p1 + n1 * r, Normal = n1, ColliderIndex = meta.ColliderIndex, ObstacleIndex = i, Valid = true };
                    RawEdges[rawCount++] = new DirectedEdge { A = p1 + n2 * r, B = p0 + n2 * r, Normal = n2, ColliderIndex = meta.ColliderIndex, ObstacleIndex = i, Valid = true };
                    if (!TryAppendQuadrantMonotoneCornerArcs(p1, r, n1, n2, meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount) ||
                        !TryAppendQuadrantMonotoneCornerArcs(p0, r, n2, n1, meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount))
                        return false;
                }
                else if (n == 1 && r > TeleportCspaceGeometry2D.GeomEps)
                {
                    // Circle obstacle: 4 quadrant-monotone arcs.
                    Vec2D c = ObstacleVertices[off];
                    if (!TryAppendQuadrantMonotoneCornerArcs(c, r, new Vec2D(1, 0), new Vec2D(0, 1), meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount) ||
                        !TryAppendQuadrantMonotoneCornerArcs(c, r, new Vec2D(0, 1), new Vec2D(-1, 0), meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount) ||
                        !TryAppendQuadrantMonotoneCornerArcs(c, r, new Vec2D(-1, 0), new Vec2D(0, -1), meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount) ||
                        !TryAppendQuadrantMonotoneCornerArcs(c, r, new Vec2D(0, -1), new Vec2D(1, 0), meta.ColliderIndex, i, obstacleCount, ref outerEdgeCount))
                        return false;
                }
            }

            // Exact Boolean-Union exterior trimming: for every straight edge of a solid-volume static obstacle,
            // subtract sub-segments buried inside int(O_j), opposite-facing flush seams (<= 1e-3), and
            // duplicate same-facing boundary overlaps (tie-broken by obsIdx > j for exact endpoint-to-endpoint joins).
            for (int i = 0; i < rawCount; i++)
            {
                DirectedEdge edge = RawEdges[i];
                if (!IsSolidVolumeObstacle(edge.ObstacleIndex))
                {
                    if (outerEdgeCount >= MaxOuterEdges) return false;
                    OuterEdges[outerEdgeCount++] = edge;
                    continue;
                }

                SeamRemLo[0] = 0.0;
                SeamRemHi[0] = 1.0;
                int remCount = 1;

                Vec2D dir = edge.B - edge.A;
                double len = dir.Magnitude;
                if (len <= TeleportCspaceGeometry2D.GeomEps) continue;
                Vec2D uDir = dir / len;
                Aabb2D edgeAabb = new Aabb2D(
                    Math.Min(edge.A.X, edge.B.X), Math.Min(edge.A.Y, edge.B.Y),
                    Math.Max(edge.A.X, edge.B.X), Math.Max(edge.A.Y, edge.B.Y));

                for (int j = 0; j < obstacleCount && remCount > 0; j++)
                {
                    if (j == edge.ObstacleIndex || !IsSolidVolumeObstacle(j)) continue;
                    ConvexPrimitive2D otherPrim = Obstacles[j].Primitive;
                    if (!otherPrim.Aabb.Overlaps(edgeAabb, 1.5e-3)) continue;

                    // (A) Exact segment vs convex O_j intersection interval (handles buried interior edges,
                    //     overlapping sharp/rounded splits, and exact same-face deduplication without arc bloat).
                    if (!TryIntersectSegmentWithConvexInterval(edge.A, edge.B, otherPrim, out double tLo, out double tHi))
                        return false;
                    if (tHi - tLo > 1e-5)
                    {
                        Vec2D pMid = edge.A + dir * (0.5 * (tLo + tHi));
                        double sdMid = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                            pMid, otherPrim, ObstacleVertices, out Vec2D nOther, out _);
                        bool buried = sdMid < -1e-4;
                        bool flushOpposite = sdMid <= 1e-4 && Vec2D.Dot(edge.Normal, nOther) < -0.5;
                        bool duplicateSameFace = sdMid <= 1e-4 && Vec2D.Dot(edge.Normal, nOther) > 0.999 && edge.ObstacleIndex > j;
                        if (buried || flushOpposite || duplicateSameFace)
                        {
                            if (!SubtractIntervalList(tLo, tHi, ref remCount)) return false;
                            if (remCount == 0) break;
                        }
                    }

                    // (B) Near-flush opposite-facing collinear seam tolerance (<= 1e-3, handles Box2D/float32 micro-gaps).
                    // Analytically clip [oA, oB] to the exact sub-segment where |Dot(q(u) - edge.A, edge.Normal)| <= 1e-3
                    // so a slightly tilted edge touching at one point outside the band never erases an exposed wall face!
                    if (!TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(otherPrim, ObstacleVertices, PairSegA0, PairSegA1, out int oSegCount))
                        return false;
                    for (int s = 0; s < oSegCount && remCount > 0; s++)
                    {
                        Vec2D oA = PairSegA0[s];
                        Vec2D oB = PairSegA1[s];
                        Vec2D oDir = oB - oA;
                        double oLen = oDir.Magnitude;
                        if (oLen <= TeleportCspaceGeometry2D.GeomEps) continue;
                        Vec2D oNrm = new Vec2D(oDir.Y / oLen, -oDir.X / oLen);
                        if (Vec2D.Dot(edge.Normal, oNrm) > -0.999) continue;

                        double dA = Vec2D.Dot(oA - edge.A, edge.Normal);
                        double dB = Vec2D.Dot(oB - edge.A, edge.Normal);
                        double uLo = 0.0;
                        double uHi = 1.0;
                        double dDelta = dB - dA;
                        if (Math.Abs(dDelta) <= 1e-12)
                        {
                            if (Math.Abs(dA) > 1e-3) continue;
                        }
                        else
                        {
                            double u1 = (-1e-3 - dA) / dDelta;
                            double u2 = (1e-3 - dA) / dDelta;
                            if (u1 > u2) (u1, u2) = (u2, u1);
                            uLo = Math.Max(0.0, u1);
                            uHi = Math.Min(1.0, u2);
                            if (uHi <= uLo + 1e-7) continue;
                        }

                        Vec2D q0 = oA + oDir * uLo;
                        Vec2D q1 = oA + oDir * uHi;
                        double c0 = Vec2D.Dot(q1 - edge.A, uDir) / len;
                        double c1 = Vec2D.Dot(q0 - edge.A, uDir) / len;
                        if (c0 > c1) (c0, c1) = (c1, c0);
                        double cutLo = Math.Max(0.0, c0);
                        double cutHi = Math.Min(1.0, c1);
                        if (cutHi - cutLo > 1e-5)
                        {
                            if (!SubtractIntervalList(cutLo, cutHi, ref remCount)) return false;
                        }
                    }
                }

                for (int rIdx = 0; rIdx < remCount; rIdx++)
                {
                    if (SeamRemHi[rIdx] - SeamRemLo[rIdx] <= 1e-4) continue;
                    if (outerEdgeCount >= MaxOuterEdges) return false;
                    OuterEdges[outerEdgeCount++] = new DirectedEdge
                    {
                        A = edge.A + dir * SeamRemLo[rIdx],
                        B = edge.A + dir * SeamRemHi[rIdx],
                        Normal = edge.Normal,
                        ColliderIndex = edge.ColliderIndex,
                        ObstacleIndex = edge.ObstacleIndex,
                        IsArc = false,
                        Valid = true
                    };
                }
            }

            return true;
        }

        /// <summary>
        /// Computes the exact parameter interval [tLo, tHi] in [0, 1] where closed segment [a, b] intersects
        /// convex primitive k = M (+) D(R) (zero radius inflation so tangent rounded corners stay exact).
        /// </summary>
        private static bool TryIntersectSegmentWithConvexInterval(
            Vec2D a, Vec2D b, in ConvexPrimitive2D k, out double tLo, out double tHi)
        {
            tLo = double.PositiveInfinity;
            tHi = double.NegativeInfinity;
            Vec2D dir = b - a;
            double lenSqr = dir.SqrMagnitude;
            if (lenSqr <= TeleportCspaceGeometry2D.CoincidentSqrEps) return true;
            double len = Math.Sqrt(lenSqr);
            Vec2D uDir = dir / len;

            if (TeleportCspaceGeometry2D.SignedDistanceToConvex(a, k, ObstacleVertices, out _, out _) <= 1e-4)
            { tLo = 0.0; tHi = 0.0; }
            if (TeleportCspaceGeometry2D.SignedDistanceToConvex(b, k, ObstacleVertices, out _, out _) <= 1e-4)
            { if (1.0 < tLo) tLo = 1.0; if (1.0 > tHi) tHi = 1.0; }

            if (!TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(k, ObstacleVertices, PairSegA0, PairSegA1, out int segCount))
                return false;

            for (int i = 0; i < segCount; i++)
            {
                Vec2D s0 = PairSegA0[i];
                Vec2D s1 = PairSegA1[i];
                Vec2D sDir = s1 - s0;
                double sLen = sDir.Magnitude;
                if (sLen <= TeleportCspaceGeometry2D.GeomEps) continue;
                Vec2D sNrm = new Vec2D(sDir.Y / sLen, -sDir.X / sLen);

                // Collinear boundary overlap: project both endpoints onto [a, b].
                if (Math.Abs(Vec2D.Cross(uDir, sDir / sLen)) <= 1e-3 &&
                    Math.Abs(Vec2D.Dot(s0 - a, sNrm)) <= 1e-4)
                {
                    double p0 = Vec2D.Dot(s0 - a, uDir) / len;
                    double p1 = Vec2D.Dot(s1 - a, uDir) / len;
                    if (p0 > p1) (p0, p1) = (p1, p0);
                    double c0 = Math.Max(0.0, p0);
                    double c1 = Math.Min(1.0, p1);
                    if (c1 >= c0 - 1e-7)
                    {
                        if (c0 < tLo) tLo = c0;
                        if (c1 > tHi) tHi = c1;
                    }
                    continue;
                }

                if (TeleportCspaceGeometry2D.TrySegmentSegmentIntersection(a, b, s0, s1, out double tA, out _))
                {
                    if (tA < tLo) tLo = tA;
                    if (tA > tHi) tHi = tA;
                }
            }

            if (k.Radius > TeleportCspaceGeometry2D.GeomEps)
            {
                for (int i = 0; i < k.VertexCount; i++)
                {
                    Vec2D c = ObstacleVertices[k.VertexOffset + i];
                    int hits = TeleportCspaceGeometry2D.IntersectSegmentCirclePoints(a, b, c, k.Radius, out Vec2D h0, out Vec2D h1);
                    if (hits >= 1)
                    {
                        double t0 = TeleportCspaceGeometry2D.Clamp01(Vec2D.Dot(h0 - a, uDir) / len);
                        if (t0 < tLo) tLo = t0;
                        if (t0 > tHi) tHi = t0;
                    }
                    if (hits >= 2)
                    {
                        double t1 = TeleportCspaceGeometry2D.Clamp01(Vec2D.Dot(h1 - a, uDir) / len);
                        if (t1 < tLo) tLo = t1;
                        if (t1 > tHi) tHi = t1;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Exact test whether convex primitives a and b touch or overlap (within 1e-3) strictly inside
        /// horizontal slab y in [bandLo, bandHi]. Minimizes convex vertical gap f(x) = max(lo_a', lo_b', bandLo)
        /// - min(hi_a', hi_b', bandHi) via golden-section search (exact for polygons, rounded boxes, capsules, circles).
        /// </summary>
        private static bool AreObstaclesTouchingOrOverlappingInBand(
            in ConvexPrimitive2D a, in ConvexPrimitive2D b, double bandLo, double bandHi)
        {
            if (bandHi <= bandLo) return false;
            const double halfTol = 5e-4;

            double xLo = Math.Max(a.Aabb.MinX - halfTol, b.Aabb.MinX - halfTol);
            double xHi = Math.Min(a.Aabb.MaxX + halfTol, b.Aabb.MaxX + halfTol);
            if (xHi < xLo) return false;

            double yLoMax = Math.Max(Math.Max(a.Aabb.MinY - halfTol, b.Aabb.MinY - halfTol), bandLo);
            double yHiMin = Math.Min(Math.Min(a.Aabb.MaxY + halfTol, b.Aabb.MaxY + halfTol), bandHi);
            if (yHiMin < yLoMax) return false;

            ConvexPrimitive2D aPad = a;
            aPad.Radius = a.Radius + halfTol;
            aPad.Aabb = new Aabb2D(a.Aabb.MinX - halfTol, a.Aabb.MinY - halfTol, a.Aabb.MaxX + halfTol, a.Aabb.MaxY + halfTol);
            ConvexPrimitive2D bPad = b;
            bPad.Radius = b.Radius + halfTol;
            bPad.Aabb = new Aabb2D(b.Aabb.MinX - halfTol, b.Aabb.MinY - halfTol, b.Aabb.MaxX + halfTol, b.Aabb.MaxY + halfTol);

            if (EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, xLo) <= 1e-9 ||
                EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, xHi) <= 1e-9 ||
                EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, 0.5 * (xLo + xHi)) <= 1e-9)
                return true;

            if (xHi - xLo <= 1e-11) return false;

            const double invPhi = 0.6180339887498949;
            double l = xLo;
            double r = xHi;
            double c = r - invPhi * (r - l);
            double d = l + invPhi * (r - l);
            double fc = EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, c);
            double fd = EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, d);

            for (int iter = 0; iter < 48; iter++)
            {
                if (fc <= 1e-9 || fd <= 1e-9) return true;
                if (fc < fd)
                {
                    r = d;
                    d = c;
                    fd = fc;
                    c = r - invPhi * (r - l);
                    fc = EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, c);
                }
                else
                {
                    l = c;
                    c = d;
                    fc = fd;
                    d = l + invPhi * (r - l);
                    fd = EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, d);
                }
            }

            return EvalBandOverlapGap(aPad, bPad, bandLo, bandHi, 0.5 * (l + r)) <= 1e-9;
        }

        private static double EvalBandOverlapGap(
            in ConvexPrimitive2D aPad, in ConvexPrimitive2D bPad, double bandLo, double bandHi, double x)
        {
            double ax = x < aPad.Aabb.MinX ? aPad.Aabb.MinX : (x > aPad.Aabb.MaxX ? aPad.Aabb.MaxX : x);
            double bx = x < bPad.Aabb.MinX ? bPad.Aabb.MinX : (x > bPad.Aabb.MaxX ? bPad.Aabb.MaxX : x);
            if (Math.Abs(ax - x) > 1e-7 || Math.Abs(bx - x) > 1e-7)
                return double.PositiveInfinity;

            if (!TeleportCspaceGeometry2D.TryIntersectVerticalLine(aPad, ObstacleVertices, ax, out double aLo, out double aHi) ||
                !TeleportCspaceGeometry2D.TryIntersectVerticalLine(bPad, ObstacleVertices, bx, out double bLo, out double bHi))
                return double.PositiveInfinity;

            double lo = Math.Max(Math.Max(aLo, bLo), bandLo);
            double hi = Math.Min(Math.Min(aHi, bHi), bandHi);
            return lo - hi;
        }

        private static bool TryAppendQuadrantMonotoneCornerArcs(
            Vec2D center, double radius, Vec2D nStart, Vec2D nEnd,
            int colliderIndex, int obstacleIndex, int obstacleCount, ref int outerEdgeCount)
        {
            // Sweep CCW from angle(nStart) to angle(nEnd), splitting at cardinal angles 0, pi/2, pi, 3pi/2
            // so every emitted arc edge is strictly quadrant-monotone in X and Y, then trim exact exterior
            // sub-arcs against all overlapping static solid-volume obstacles.
            double a0 = Math.Atan2(nStart.Y, nStart.X);
            double a1 = Math.Atan2(nEnd.Y, nEnd.X);
            if (a0 < 0.0) a0 += 2.0 * Math.PI;
            if (a1 < 0.0) a1 += 2.0 * Math.PI;
            double sweep = a1 - a0;
            if (sweep < 0.0) sweep += 2.0 * Math.PI;
            if (sweep <= 1e-4) return true;

            double curA = a0;
            double endA = a0 + sweep;
            const double HalfPi = Math.PI * 0.5;
            const double TwoPi = Math.PI * 2.0;

            for (int step = 0; step < 5 && curA < endA - 1e-4; step++)
            {
                double nextCard = (Math.Floor(curA / HalfPi + 1e-9) + 1.0) * HalfPi;
                double nxtA = Math.Min(endA, nextCard);
                if (nxtA - curA > 1e-4)
                {
                    Vec2D pA0 = center + new Vec2D(Math.Cos(curA) * radius, Math.Sin(curA) * radius);
                    Vec2D pB0 = center + new Vec2D(Math.Cos(nxtA) * radius, Math.Sin(nxtA) * radius);
                    Aabb2D arcAabb = new Aabb2D(
                        Math.Min(pA0.X, pB0.X), Math.Min(pA0.Y, pB0.Y),
                        Math.Max(pA0.X, pB0.X), Math.Max(pA0.Y, pB0.Y));

                    SeamRemLo[0] = curA;
                    SeamRemHi[0] = nxtA;
                    int remCount = 1;

                    for (int o = 0; o < obstacleCount && remCount > 0; o++)
                    {
                        if (o == obstacleIndex || !IsSolidVolumeObstacle(o)) continue;
                        ConvexPrimitive2D otherPrim = Obstacles[o].Primitive;
                        if (!otherPrim.Aabb.Overlaps(arcAabb, 1e-3)) continue;

                        int splitCount = 0;
                        ArcSplitAngles[splitCount++] = curA;
                        ArcSplitAngles[splitCount++] = nxtA;

                        if (!TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(otherPrim, ObstacleVertices, PairSegA0, PairSegA1, out int oSegCount))
                            return false;
                        for (int s = 0; s < oSegCount; s++)
                        {
                            int hits = TeleportCspaceGeometry2D.IntersectSegmentCirclePoints(
                                PairSegA0[s], PairSegA1[s], center, radius, out Vec2D h0, out Vec2D h1);
                            if (hits >= 1 && !TryAddArcAngle(h0, center, curA, nxtA, TwoPi, ref splitCount)) return false;
                            if (hits >= 2 && !TryAddArcAngle(h1, center, curA, nxtA, TwoPi, ref splitCount)) return false;
                        }
                        if (otherPrim.Radius > TeleportCspaceGeometry2D.GeomEps)
                        {
                            for (int v = 0; v < otherPrim.VertexCount; v++)
                            {
                                int hits = TeleportCspaceGeometry2D.IntersectCircleCirclePoints(
                                    center, radius, ObstacleVertices[otherPrim.VertexOffset + v], otherPrim.Radius,
                                    out Vec2D h0, out Vec2D h1);
                                if (hits >= 1 && !TryAddArcAngle(h0, center, curA, nxtA, TwoPi, ref splitCount)) return false;
                                if (hits >= 2 && !TryAddArcAngle(h1, center, curA, nxtA, TwoPi, ref splitCount)) return false;
                            }
                        }

                        int uSplits = TeleportCspaceGeometry2D.SortAndDeduplicate(ArcSplitAngles, splitCount, 1e-6);
                        for (int k = 0; k < uSplits - 1 && remCount > 0; k++)
                        {
                            double aL = ArcSplitAngles[k];
                            double aR = ArcSplitAngles[k + 1];
                            if (aR - aL <= 1e-5) continue;
                            double aMid = 0.5 * (aL + aR);
                            Vec2D nMid = new Vec2D(Math.Cos(aMid), Math.Sin(aMid));
                            Vec2D pMid = center + nMid * radius;
                            double sdMid = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                                pMid, otherPrim, ObstacleVertices, out Vec2D nOther, out _);
                            bool buried = sdMid < -1e-5;
                            bool flushOpposite = sdMid <= 1e-4 && Vec2D.Dot(nMid, nOther) < -0.5;
                            bool duplicateSame = sdMid <= 1e-4 && Vec2D.Dot(nMid, nOther) > 0.999 && obstacleIndex > o;
                            if (buried || flushOpposite || duplicateSame)
                            {
                                if (!SubtractIntervalList(aL, aR, ref remCount)) return false;
                            }
                        }
                    }

                    for (int rIdx = 0; rIdx < remCount; rIdx++)
                    {
                        double sL = SeamRemLo[rIdx];
                        double sR = SeamRemHi[rIdx];
                        if (sR - sL <= 1e-4) continue;
                        if (outerEdgeCount >= MaxOuterEdges) return false;
                        double midA = 0.5 * (sL + sR);
                        OuterEdges[outerEdgeCount++] = new DirectedEdge
                        {
                            A = center + new Vec2D(Math.Cos(sL) * radius, Math.Sin(sL) * radius),
                            B = center + new Vec2D(Math.Cos(sR) * radius, Math.Sin(sR) * radius),
                            Normal = new Vec2D(Math.Cos(midA), Math.Sin(midA)),
                            ArcCenter = center,
                            ArcRadius = radius,
                            ColliderIndex = colliderIndex,
                            ObstacleIndex = obstacleIndex,
                            IsArc = true,
                            Valid = true
                        };
                    }
                }
                curA = nxtA;
            }
            return true;
        }

        private static bool TryAddArcAngle(Vec2D pt, Vec2D center, double curA, double nxtA, double twoPi, ref int splitCount)
        {
            double ang = Math.Atan2(pt.Y - center.Y, pt.X - center.X);
            while (ang < curA - 1e-6) ang += twoPi;
            while (ang > nxtA + 1e-6) ang -= twoPi;
            if (ang <= curA + 1e-6 || ang >= nxtA - 1e-6) return true;
            return TeleportCspaceGeometry2D.TryAddEventX(ang, curA, nxtA, ArcSplitAngles, ref splitCount);
        }

        private static bool SubtractIntervalList(double cutLo, double cutHi, ref int count)
        {
            int nextCount = 0;
            for (int i = 0; i < count; i++)
            {
                double lo = SeamRemLo[i];
                double hi = SeamRemHi[i];
                if (cutHi <= lo + 1e-5 || cutLo >= hi - 1e-5)
                {
                    if (nextCount >= SeamNextLo.Length) return false;
                    SeamNextLo[nextCount] = lo;
                    SeamNextHi[nextCount] = hi;
                    nextCount++;
                    continue;
                }
                if (cutLo > lo + 1e-5)
                {
                    if (nextCount >= SeamNextLo.Length) return false;
                    SeamNextLo[nextCount] = lo;
                    SeamNextHi[nextCount] = cutLo;
                    nextCount++;
                }
                if (cutHi < hi - 1e-5)
                {
                    if (nextCount >= SeamNextLo.Length) return false;
                    SeamNextLo[nextCount] = cutHi;
                    SeamNextHi[nextCount] = hi;
                    nextCount++;
                }
            }
            for (int i = 0; i < nextCount; i++)
            {
                SeamRemLo[i] = SeamNextLo[i];
                SeamRemHi[i] = SeamNextHi[i];
            }
            count = nextCount;
            return true;
        }

        private static int ExtractMonotoneSupportContour(
            Vec2D H, Vec2D L, double bodyHalfX, double bodyHalfY, double signX,
            int obstacleCount, int outerEdgeCount, ref bool overflow)
        {
            // 1. Find the highest unobstructed upward-facing outer edge beneath H's horizontal footprint.
            double footMinX = H.X - bodyHalfX - 0.02;
            double footMaxX = H.X + bodyHalfX + 0.02;
            double maxSupportY = H.Y - bodyHalfY + 0.08;
            double minSupportY = L.Y - bodyHalfY - 0.5;

            int seedEdge = -1;
            double bestSupportY = double.NegativeInfinity;

            for (int i = 0; i < outerEdgeCount; i++)
            {
                DirectedEdge e = OuterEdges[i];
                if (e.Normal.Y <= 0.05) continue;

                // Finding 7: Seed edge MUST also satisfy monotone non-ascending condition along signX (H -> L)!
                GetProgressEndpoints(e, H.X, signX, out Vec2D sBack, out Vec2D sFwd);
                if (sFwd.Y - sBack.Y > 1e-4) continue;

                double eMinX = Math.Min(e.A.X, e.B.X);
                double eMaxX = Math.Max(e.A.X, e.B.X);
                if (eMaxX < footMinX || eMinX > footMaxX) continue;

                double ovLo = Math.Max(footMinX, eMinX);
                double ovHi = Math.Min(footMaxX, eMaxX);
                double sampleX = 0.5 * (ovLo + ovHi);
                double sampleY = InterpolateEdgeY(e, sampleX);
                if (sampleY > maxSupportY || sampleY < minSupportY) continue;
                if (sampleY <= bestSupportY + 1e-6) continue;

                // Ensure no other solid obstacle separates H from this surface point.
                Vec2D aboveSurface = new Vec2D(sampleX, sampleY + 0.002);
                Vec2D dropOrigin = new Vec2D(sampleX, H.Y);
                bool blocked = false;
                for (int o = 0; o < obstacleCount; o++)
                {
                    if (o == e.ObstacleIndex) continue;
                    if ((Obstacles[o].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    if (TeleportCspaceGeometry2D.HalfOpenSegmentBlockedByObstacle(
                            dropOrigin, aboveSurface, Obstacles[o].Primitive, ObstacleVertices))
                    {
                        blocked = true;
                        break;
                    }
                }
                if (blocked) continue;

                bestSupportY = sampleY;
                seedEdge = i;
            }

            if (seedEdge < 0) return 0;

            // 2. Traverse connected monotone-downward outer edges from seedEdge along signX (H -> L).
            Array.Clear(OuterEdgeVisited, 0, outerEdgeCount);
            int contourCount = 0;
            int qHead = 0, qTail = 0;

            OuterEdgeVisited[seedEdge] = true;
            ContourEdgeIndices[contourCount++] = seedEdge;
            BfsQueue[qTail++] = seedEdge;

            double maxU = Math.Abs(L.X - H.X) + bodyHalfX + 0.25;
            double minU = -bodyHalfX - 0.25;
            const double VertexConnectSqrEps = 1e-4 * 1e-4;

            while (qHead < qTail)
            {
                int curIdx = BfsQueue[qHead++];
                DirectedEdge cur = OuterEdges[curIdx];
                GetProgressEndpoints(cur, H.X, signX, out Vec2D curBack, out Vec2D curFwd);
                double curBackU = (curBack.X - H.X) * signX;
                double curFwdU = (curFwd.X - H.X) * signX;

                for (int nxtIdx = 0; nxtIdx < outerEdgeCount; nxtIdx++)
                {
                    if (OuterEdgeVisited[nxtIdx]) continue;
                    DirectedEdge nxt = OuterEdges[nxtIdx];

                    // Forward continuation from curFwd (monotone u >= 0, y <= 0).
                    // Include any monotone edge starting within [minU, maxU] even if its far end extends past maxU
                    // (e.g. a long lower terrace floor); only expand BFS further when its far end is still within maxU.
                    if (curFwdU <= maxU + 1e-3)
                    {
                        bool connectsFwdA = Vec2D.SqrDistance(curFwd, nxt.A) <= VertexConnectSqrEps;
                        bool connectsFwdB = Vec2D.SqrDistance(curFwd, nxt.B) <= VertexConnectSqrEps;
                        if (connectsFwdA || connectsFwdB)
                        {
                            Vec2D pFrom = connectsFwdA ? nxt.A : nxt.B;
                            Vec2D pTo = connectsFwdA ? nxt.B : nxt.A;
                            double du = (pTo.X - pFrom.X) * signX;
                            double dy = pTo.Y - pFrom.Y;
                            double toU = (pTo.X - H.X) * signX;

                            bool validUpperDown = nxt.Normal.Y > 0.05 && du >= -1e-4 && dy <= 1e-4;
                            bool validDropStepWall = Math.Abs(du) <= 1e-3 && dy < -1e-4 && (nxt.Normal.X * signX) > 0.5;
                            if (validUpperDown || validDropStepWall)
                            {
                                if (contourCount >= MaxContourEdges || (toU <= maxU + 1e-3 && qTail >= BfsQueue.Length))
                                {
                                    overflow = true;
                                    return 0;
                                }
                                OuterEdgeVisited[nxtIdx] = true;
                                ContourEdgeIndices[contourCount++] = nxtIdx;
                                if (toU <= maxU + 1e-3) BfsQueue[qTail++] = nxtIdx;
                                continue;
                            }
                        }
                    }

                    // Backward flat continuation within caster footprint only (covers caster heel on the same ledge).
                    if (curBackU > minU - 1e-3 && cur.Normal.Y > 0.05 && nxt.Normal.Y > 0.05)
                    {
                        bool connectsBackA = Vec2D.SqrDistance(curBack, nxt.A) <= VertexConnectSqrEps;
                        bool connectsBackB = Vec2D.SqrDistance(curBack, nxt.B) <= VertexConnectSqrEps;
                        if (connectsBackA || connectsBackB)
                        {
                            Vec2D pFrom = connectsBackA ? nxt.A : nxt.B;
                            Vec2D pTo = connectsBackA ? nxt.B : nxt.A;
                            double dy = Math.Abs(pTo.Y - pFrom.Y);
                            double toU = (pTo.X - H.X) * signX;
                            if (dy <= 1e-3 && toU <= curBackU + 1e-4)
                            {
                                if (contourCount >= MaxContourEdges || (toU >= minU - 1e-3 && qTail >= BfsQueue.Length))
                                {
                                    overflow = true;
                                    return 0;
                                }
                                OuterEdgeVisited[nxtIdx] = true;
                                ContourEdgeIndices[contourCount++] = nxtIdx;
                                if (toU >= minU - 1e-3) BfsQueue[qTail++] = nxtIdx;
                            }
                        }
                    }
                }
            }

            return contourCount;
        }

        private static void GetProgressEndpoints(in DirectedEdge e, double hx, double signX, out Vec2D back, out Vec2D fwd)
        {
            double ua = (e.A.X - hx) * signX;
            double ub = (e.B.X - hx) * signX;
            if (Math.Abs(ua - ub) <= 1e-5)
            {
                // Vertical edge: upper point is back, lower point is forward (monotone downward).
                if (e.A.Y >= e.B.Y) { back = e.A; fwd = e.B; }
                else { back = e.B; fwd = e.A; }
            }
            else if (ua < ub) { back = e.A; fwd = e.B; }
            else { back = e.B; fwd = e.A; }
        }

        private static double InterpolateEdgeY(in DirectedEdge e, double x)
        {
            if (e.IsArc)
            {
                double dxArc = x - e.ArcCenter.X;
                double disc = e.ArcRadius * e.ArcRadius - dxArc * dxArc;
                double dy = disc > 0.0 ? Math.Sqrt(disc) : 0.0;
                return e.Normal.Y >= 0.0 ? (e.ArcCenter.Y + dy) : (e.ArcCenter.Y - dy);
            }
            double dx = e.B.X - e.A.X;
            if (Math.Abs(dx) <= 1e-9) return Math.Max(e.A.Y, e.B.Y);
            double t = TeleportCspaceGeometry2D.Clamp01((x - e.A.X) / dx);
            return e.A.Y + t * (e.B.Y - e.A.Y);
        }

        /// <summary>
        /// Exact elementary-strip verification that the ACTUAL penetrated region of solid obstacle obsIdx
        /// (intersection of O_obsIdx with swept body W_b = Seg(H, L) (+) S_b) lies strictly inside E_Gamma_H:
        /// (1) every penetrated elementary strip has an overlying monotone support contour y_Gamma(xMid) >= obsTopY,
        /// (2) vertical segment [obsTopY, y_Gamma(xMid)] is continuously covered by solid static terrain (rejects all air cavities).
        /// 100% invariant to splitting/merging underlying solid polygons.
        /// </summary>
        private static bool IsPenetratedObstacleUnderSupportContour(
            int obsIdx, Vec2D H, Vec2D L, double bodyHalfX, int bodyShapeCount,
            int contourCount, int obstacleCount, ref bool overflow)
        {
            ObstacleMeta meta = Obstacles[obsIdx];
            ConvexPrimitive2D prim = meta.Primitive;
            bool isZeroThicknessOutline = (meta.Flags & ObstacleFlags.OutlineEdge) != 0 &&
                prim.Radius <= TeleportCspaceGeometry2D.GeomEps;

            bool isDirectContourEdge = false;
            for (int c = 0; c < contourCount; c++)
            {
                if (OuterEdges[ContourEdgeIndices[c]].ObstacleIndex == obsIdx)
                {
                    isDirectContourEdge = true;
                    break;
                }
            }
            if (isZeroThicknessOutline && isDirectContourEdge)
                return true;

            double sweepMinX = Math.Min(H.X, L.X) - bodyHalfX;
            double sweepMaxX = Math.Max(H.X, L.X) + bodyHalfX;
            double ovMinX = Math.Max(prim.Aabb.MinX, sweepMinX);
            double ovMaxX = Math.Min(prim.Aabb.MaxX, sweepMaxX);
            if (ovMaxX < ovMinX - 1e-6) return true;

            // Vertical zero-thickness edge inside sweep X: verify actual penetrated vertical segment against support contour
            // and solid non-outline static terrain (never unconditionally exempt standalone vertical Outline baffles!).
            if (ovMaxX <= ovMinX + 1e-6)
            {
                double x = 0.5 * (ovMinX + ovMaxX);
                if (!TeleportCspaceGeometry2D.TryIntersectVerticalLine(prim, ObstacleVertices, x, out double obsBotY, out double obsTopY))
                    return !isZeroThicknessOutline;

                bool anyPen = false;
                for (int b = 0; b < bodyShapeCount; b++)
                {
                    if (!TeleportCspaceGeometry2D.TryIntersectVerticalLine(SweptBodyPrims[b], SweptBodyVertices, x, out double wLo, out double wHi))
                        continue;
                    double penLo = Math.Max(wLo, obsBotY);
                    double penHi = Math.Min(wHi, obsTopY);
                    bool penetrated = (obsTopY - obsBotY > 2.0 * TouchEps)
                        ? (penHi > penLo + TouchEps)
                        : (obsTopY > wLo + TouchEps && obsBotY < wHi - TouchEps);
                    if (!penetrated) continue;
                    anyPen = true;

                    if (!TryEvaluateContourUpperY(x, contourCount, out double contourTopY, strictDomain: false))
                        return false;
                    if (penHi > contourTopY + 2e-3)
                        return false;
                    if (isZeroThicknessOutline)
                    {
                        if (!IsVerticalSegmentCoveredBySolidStaticTerrain(x, penLo, contourTopY, obstacleCount, ref overflow))
                            return false;
                    }
                    else if (contourTopY - penHi > 1e-3)
                    {
                        if (!IsVerticalSegmentCoveredBySolidStaticTerrain(x, penHi, contourTopY, obstacleCount, ref overflow))
                            return false;
                    }
                }
                return anyPen || !isZeroThicknessOutline;
            }

            // Collect ALL critical X coordinates in [ovMinX, ovMaxX]:
            // obstacle vertices/arcs, swept-body vertices/arcs & pairwise intersections, contour edge endpoints,
            // and all static solid terrain obstacles overlapping [ovMinX, ovMaxX] PLUS their pairwise boundary
            // intersections (catches every sloped-bottom cavity opening regardless of polygon splitting!).
            int ec = 0;
            if (!TeleportCspaceGeometry2D.TryAddEventX(ovMinX, ovMinX, ovMaxX, SweepEvents, ref ec) ||
                !TeleportCspaceGeometry2D.TryAddEventX(ovMaxX, ovMinX, ovMaxX, SweepEvents, ref ec) ||
                !TeleportCspaceGeometry2D.TryCollectSinglePrimitiveEventsX(prim, ObstacleVertices, ovMinX, ovMaxX, SweepEvents, ref ec))
            {
                overflow = true;
                return false;
            }

            for (int b = 0; b < bodyShapeCount; b++)
            {
                if (!TeleportCspaceGeometry2D.TryCollectSinglePrimitiveEventsX(SweptBodyPrims[b], SweptBodyVertices, ovMinX, ovMaxX, SweepEvents, ref ec))
                {
                    overflow = true;
                    return false;
                }
                if (!TryCollectCrossPoolPairwiseEventsX(prim, ObstacleVertices, SweptBodyPrims[b], SweptBodyVertices, ovMinX, ovMaxX, SweepEvents, ref ec))
                {
                    overflow = true;
                    return false;
                }
            }

            for (int c = 0; c < contourCount; c++)
            {
                DirectedEdge ce = OuterEdges[ContourEdgeIndices[c]];
                if (!TeleportCspaceGeometry2D.TryAddEventX(ce.A.X, ovMinX, ovMaxX, SweepEvents, ref ec) ||
                    !TeleportCspaceGeometry2D.TryAddEventX(ce.B.X, ovMinX, ovMaxX, SweepEvents, ref ec))
                {
                    overflow = true;
                    return false;
                }
            }

            int staticObsCount = 0;
            for (int o = 0; o < obstacleCount; o++)
            {
                if (!IsSolidVolumeObstacle(o)) continue;
                Aabb2D oa = Obstacles[o].Primitive.Aabb;
                if (oa.MaxX < ovMinX - 1e-4 || oa.MinX > ovMaxX + 1e-4) continue;
                StripStaticObs[staticObsCount++] = o;
                if (!TeleportCspaceGeometry2D.TryCollectSinglePrimitiveEventsX(Obstacles[o].Primitive, ObstacleVertices, ovMinX, ovMaxX, SweepEvents, ref ec))
                {
                    overflow = true;
                    return false;
                }
            }

            // Pairwise boundary intersections among static solid-volume obstacles overlapping [ovMinX, ovMaxX]
            // split every strip right where any sloped bottom/top crosses another static surface!
            for (int a = 0; a < staticObsCount; a++)
            {
                ConvexPrimitive2D pa = Obstacles[StripStaticObs[a]].Primitive;
                for (int b = a + 1; b < staticObsCount; b++)
                {
                    ConvexPrimitive2D pb = Obstacles[StripStaticObs[b]].Primitive;
                    if (!pa.Aabb.Overlaps(pb.Aabb, 1e-3)) continue;
                    if (!TeleportCspaceGeometry2D.TryCollectPairwiseEventsX(pa, pb, ObstacleVertices, ovMinX, ovMaxX, SweepEvents, ref ec))
                    {
                        overflow = true;
                        return false;
                    }
                }
            }

            int uCount = TeleportCspaceGeometry2D.SortAndDeduplicate(SweepEvents, ec, 1e-6);
            for (int s = 0; s < uCount - 1; s++)
            {
                double x0 = SweepEvents[s];
                double x1 = SweepEvents[s + 1];
                if (x1 - x0 <= 1e-6) continue;
                double xMid = 0.5 * (x0 + x1);

                if (!TeleportCspaceGeometry2D.TryIntersectVerticalLine(prim, ObstacleVertices, xMid, out double obsBotY, out double obsTopY))
                    continue;

                // Only enforce support contour coverage on strips where the swept body ACTUALLY penetrates obsIdx!
                bool stripPenetrated = false;
                bool hasThickness = (obsTopY - obsBotY) > 2.0 * TouchEps;
                double edgeMidY = 0.5 * (obsBotY + obsTopY);
                for (int b = 0; b < bodyShapeCount; b++)
                {
                    if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(SweptBodyPrims[b], SweptBodyVertices, xMid, out double wLo, out double wHi))
                    {
                        bool pen = hasThickness
                            ? (Math.Min(wHi, obsTopY) > Math.Max(wLo, obsBotY) + TouchEps)
                            : (edgeMidY > wLo + TouchEps && edgeMidY < wHi - TouchEps);
                        if (pen)
                        {
                            stripPenetrated = true;
                            break;
                        }
                    }
                }
                if (!stripPenetrated) continue;

                // On an event-free strip [x0, x1], vertical air gap g(x) = lo_upper(x) - hi_lower(x) is CONVEX,
                // so its exact maximum is attained at x0+ or x1-. Sample x0+delta, xMid, x1-delta to guarantee
                // zero cavity escapes even near tolerance transition points!
                double delta = Math.Min(1e-5, 0.25 * (x1 - x0));
                for (int sampleIdx = 0; sampleIdx < 3; sampleIdx++)
                {
                    double xs = sampleIdx == 0 ? (x0 + delta) : (sampleIdx == 1 ? xMid : (x1 - delta));
                    if (!TeleportCspaceGeometry2D.TryIntersectVerticalLine(prim, ObstacleVertices, xs, out double sBotY, out double sTopY))
                        return false;
                    if (!TryEvaluateContourUpperY(xs, contourCount, out double contourTopY, strictDomain: true))
                        return false;
                    if (sTopY > contourTopY + 2e-3)
                        return false;
                    if (isZeroThicknessOutline)
                    {
                        if (!IsVerticalSegmentCoveredBySolidStaticTerrain(xs, sBotY, contourTopY, obstacleCount, ref overflow))
                            return false;
                    }
                    else if (contourTopY - sTopY > 1e-3)
                    {
                        if (!IsVerticalSegmentCoveredBySolidStaticTerrain(xs, sTopY, contourTopY, obstacleCount, ref overflow))
                            return false;
                    }
                }
            }

            return true;
        }

        private static bool TryCollectCrossPoolPairwiseEventsX(
            in ConvexPrimitive2D ka, Vec2D[] poolA,
            in ConvexPrimitive2D kb, Vec2D[] poolB,
            double minX, double maxX, double[] eventsX, ref int eventCount)
        {
            if (!ka.Aabb.Overlaps(kb.Aabb, TeleportCspaceGeometry2D.GeomEps)) return true;
            if (!TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(ka, poolA, PairSegA0, PairSegA1, out int segA) ||
                !TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(kb, poolB, PairSegB0, PairSegB1, out int segB))
                return false;

            for (int i = 0; i < segA; i++)
            {
                for (int j = 0; j < segB; j++)
                {
                    if (TeleportCspaceGeometry2D.TrySegmentSegmentIntersection(
                            PairSegA0[i], PairSegA1[i], PairSegB0[j], PairSegB1[j], out double tA, out _))
                    {
                        double x = PairSegA0[i].X + tA * (PairSegA1[i].X - PairSegA0[i].X);
                        if (!TeleportCspaceGeometry2D.TryAddEventX(x, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }
            if (kb.Radius > TeleportCspaceGeometry2D.GeomEps)
            {
                for (int i = 0; i < segA; i++)
                {
                    for (int j = 0; j < kb.VertexCount; j++)
                    {
                        int hits = TeleportCspaceGeometry2D.IntersectSegmentCircleX(
                            PairSegA0[i], PairSegA1[i], poolB[kb.VertexOffset + j], kb.Radius, out double x0, out double x1);
                        if (hits >= 1 && !TeleportCspaceGeometry2D.TryAddEventX(x0, minX, maxX, eventsX, ref eventCount)) return false;
                        if (hits >= 2 && !TeleportCspaceGeometry2D.TryAddEventX(x1, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }
            if (ka.Radius > TeleportCspaceGeometry2D.GeomEps)
            {
                for (int i = 0; i < segB; i++)
                {
                    for (int j = 0; j < ka.VertexCount; j++)
                    {
                        int hits = TeleportCspaceGeometry2D.IntersectSegmentCircleX(
                            PairSegB0[i], PairSegB1[i], poolA[ka.VertexOffset + j], ka.Radius, out double x0, out double x1);
                        if (hits >= 1 && !TeleportCspaceGeometry2D.TryAddEventX(x0, minX, maxX, eventsX, ref eventCount)) return false;
                        if (hits >= 2 && !TeleportCspaceGeometry2D.TryAddEventX(x1, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }
            if (ka.Radius > TeleportCspaceGeometry2D.GeomEps && kb.Radius > TeleportCspaceGeometry2D.GeomEps)
            {
                for (int i = 0; i < ka.VertexCount; i++)
                {
                    for (int j = 0; j < kb.VertexCount; j++)
                    {
                        int hits = TeleportCspaceGeometry2D.IntersectCircleCircleX(
                            poolA[ka.VertexOffset + i], ka.Radius, poolB[kb.VertexOffset + j], kb.Radius, out double x0, out double x1);
                        if (hits >= 1 && !TeleportCspaceGeometry2D.TryAddEventX(x0, minX, maxX, eventsX, ref eventCount)) return false;
                        if (hits >= 2 && !TeleportCspaceGeometry2D.TryAddEventX(x1, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }
            return true;
        }

        private static bool TryEvaluateContourUpperY(double x, int contourCount, out double upperY, bool strictDomain)
        {
            upperY = double.NegativeInfinity;
            bool found = false;
            double contourMinX = double.PositiveInfinity;
            double contourMaxX = double.NegativeInfinity;

            // Pass 1: Exact true-domain evaluation (skips pure vertical drop risers and NEVER extrapolates
            // an adjacent higher step's top edge past its X domain into a lower step's strip!).
            for (int c = 0; c < contourCount; c++)
            {
                DirectedEdge e = OuterEdges[ContourEdgeIndices[c]];
                double lo = Math.Min(e.A.X, e.B.X);
                double hi = Math.Max(e.A.X, e.B.X);
                if (lo < contourMinX) contourMinX = lo;
                if (hi > contourMaxX) contourMaxX = hi;
                if (hi - lo <= 1e-7) continue;
                if (x < lo - 1e-7 || x > hi + 1e-7) continue;
                double y = InterpolateEdgeY(e, Math.Max(lo, Math.Min(hi, x)));
                if (y > upperY) upperY = y;
                found = true;
            }
            if (found) return true;

            // Pass 2: Micro-seam fallback ONLY when no non-vertical edge covered x directly.
            // In strictDomain mode (open strip interior), restrict fallback to interior micro-seams within [contourMinX, contourMaxX].
            if (strictDomain && (x < contourMinX - 1e-7 || x > contourMaxX + 1e-7))
                return false;

            for (int c = 0; c < contourCount; c++)
            {
                DirectedEdge e = OuterEdges[ContourEdgeIndices[c]];
                double lo = Math.Min(e.A.X, e.B.X);
                double hi = Math.Max(e.A.X, e.B.X);
                if (strictDomain && hi - lo <= 1e-7) continue;
                if (x < lo - 1e-3 || x > hi + 1e-3) continue;
                double y = InterpolateEdgeY(e, Math.Max(lo, Math.Min(hi, x)));
                if (y > upperY) upperY = y;
                found = true;
            }
            return found;
        }

        private static bool IsVerticalSegmentCoveredBySolidStaticTerrain(
            double x, double yLo, double yHi, int obstacleCount, ref bool overflow)
        {
            int blkCount = 0;
            for (int i = 0; i < obstacleCount; i++)
            {
                if (!IsSolidVolumeObstacle(i)) continue;
                if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(
                        Obstacles[i].Primitive, ObstacleVertices, x, out double lo, out double hi))
                {
                    if (hi < yLo - 1e-4 || lo > yHi + 1e-4) continue;
                    if (blkCount >= BlockedScratch.Length)
                    {
                        overflow = true;
                        return false;
                    }
                    BlockedScratch[blkCount++] = new YInterval { Lo = lo, Hi = hi };
                }
            }
            if (blkCount == 0) return false;
            int merged = MergeYIntervals(BlockedScratch, blkCount, MergedBlocked, 1e-3);
            for (int i = 0; i < merged; i++)
            {
                if (MergedBlocked[i].Lo <= yLo + 1e-3 && MergedBlocked[i].Hi >= yHi - 1e-3)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Rejects independent intervening shelves above the lower endpoint L:
        /// any non-ThroughWall solid C-space occupied interval [a, b] at x = L.X with L.Y < a < b <= H.Y + eps.
        /// Low ceilings extending above H.Y (b > H.Y) are NOT rejected here and are resolved by monotone free space.
        /// </summary>
        private static bool HasIntermediateFloorAtLowerEndpoint(Vec2D L, double highY, int cspaceCount, ref bool overflow)
        {
            int blkCount = 0;
            for (int i = 0; i < cspaceCount; i++)
            {
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (CspaceThroughWall[i]) continue;
                if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(
                        CspaceItems[i].Primitive, CspaceVertices, L.X, out double lo, out double hi))
                {
                    // Intervals strictly below L.Y - 1e-4 or strictly above highY + 2e-4 cannot merge with any
                    // intervening shelf in (L.Y + 1e-4, highY + 1e-4] under mergeEps = 1e-6.
                    if (hi < L.Y - 1e-4 || lo > highY + 2e-4) continue;
                    if (blkCount >= BlockedScratch.Length)
                    {
                        overflow = true;
                        return true; // fail-closed with request-level overflow
                    }
                    BlockedScratch[blkCount++] = new YInterval { Lo = lo, Hi = hi, BotK = i, TopK = i };
                }
            }

            if (blkCount == 0) return false;
            int merged = MergeYIntervals(BlockedScratch, blkCount, MergedBlocked, 1e-6);
            for (int i = 0; i < merged; i++)
            {
                double a = MergedBlocked[i].Lo;
                double b = MergedBlocked[i].Hi;
                if (a > L.Y + 1e-4 && b <= highY + 1e-4)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Exact event-driven vertical-decomposition solver for coordinate-monotone collision-free paths
        /// from H to L in [min(H.X, L.X), max(H.X, L.X)] x [L.Y, H.Y]:
        ///   u'(t) >= 0 (from H.X toward L.X), y'(t) <= 0 (non-increasing Y), gamma(t) not in int(K).
        /// Strictly symmetric: Reachable(A, B) == Reachable(B, A).
        /// </summary>
        private static bool IsMonotoneReachable(Vec2D H, Vec2D L, int cspaceCount, ref bool overflow)
        {
            double yLo = L.Y;
            double yHi = H.Y;
            double minX = Math.Min(H.X, L.X);
            double maxX = Math.Max(H.X, L.X);
            double horizontalDist = maxX - minX;

            // Construct exact convex trapezoid pinch seals Q_{L,R} = Conv((x_L(pLo),pLo), (x_R(pLo),pLo), (x_R(pHi),pHi), (x_L(pHi),pHi))
            // for every opposite-side horizontal neck g_H(y) <= PinchEps overlapping [minX, maxX] x [yLo, yHi].
            // By convexity of K_L and K_R, K_L U K_R U Q_{L,R} == K_L U K_R U P_{L,R} identically, so sealing horizontal
            // pinches as explicit convex primitives automatically generates all exact sweep & boundary-intersection events
            // for vertical, diagonal, and reversed queries alike.
            if (!TryBuildHorizontalPinchSeals(minX, maxX, yLo, yHi, cspaceCount, out int totalCspaceCount))
            {
                overflow = true;
                return false;
            }

            // Purely vertical case (D <= 1e-6): vertical segment [yLo, yHi] at x = H.X must stay in open-interior free space
            // and clear both vertical (real floor/ceiling) and horizontal (exact pinch seal) <= PinchEps pinches.
            if (horizontalDist <= 1e-6)
            {
                if (!TryComputeFreeIntervalsAtX(H.X, yLo, yHi, totalCspaceCount, FreeNext, out int vFreeCount, isBoundaryLine: true))
                {
                    overflow = true;
                    return false;
                }
                for (int i = 0; i < vFreeCount; i++)
                {
                    if (FreeNext[i].Lo <= yLo + 1e-5 && FreeNext[i].Hi >= yHi - 1e-5)
                    {
                        if (FreeNext[i].RealBotK >= 0 && FreeNext[i].RealTopK >= 0 &&
                            (FreeNext[i].RealHi - FreeNext[i].RealLo) <= PinchEps)
                            continue;
                        return true;
                    }
                }
                return false;
            }

            // Collect exact X-events from all non-ThroughWall solid C-space primitives (including exact pinch seals).
            Aabb2D box = new Aabb2D(minX, yLo, maxX, yHi);
            int eventCount = 0;
            SweepEvents[eventCount++] = minX;
            SweepEvents[eventCount++] = maxX;

            for (int i = 0; i < totalCspaceCount; i++)
            {
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (CspaceThroughWall[i]) continue;
                if (!CspaceItems[i].Primitive.Aabb.Overlaps(box, PinchEps)) continue;

                if (!TeleportCspaceGeometry2D.TryCollectSinglePrimitiveEventsX(
                        CspaceItems[i].Primitive, CspaceVertices, minX, maxX, SweepEvents, ref eventCount) ||
                    !TeleportCspaceGeometry2D.TryCollectHorizontalLineEventsX(
                        CspaceItems[i].Primitive, CspaceVertices, yLo, minX, maxX, SweepEvents, ref eventCount) ||
                    !TeleportCspaceGeometry2D.TryCollectHorizontalLineEventsX(
                        CspaceItems[i].Primitive, CspaceVertices, yHi, minX, maxX, SweepEvents, ref eventCount) ||
                    !TeleportCspaceGeometry2D.TryCollectHorizontalLineEventsX(
                        CspaceItems[i].Primitive, CspaceVertices, yLo - PinchEps, minX, maxX, SweepEvents, ref eventCount) ||
                    !TeleportCspaceGeometry2D.TryCollectHorizontalLineEventsX(
                        CspaceItems[i].Primitive, CspaceVertices, yHi + PinchEps, minX, maxX, SweepEvents, ref eventCount))
                {
                    overflow = true;
                    return false;
                }

                for (int j = i + 1; j < totalCspaceCount; j++)
                {
                    if ((CspaceItems[j].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                    if (CspaceThroughWall[j]) continue;
                    if (!CspaceItems[j].Primitive.Aabb.Overlaps(box, PinchEps)) continue;

                    if (!TeleportCspaceGeometry2D.TryCollectPairwiseEventsX(
                            CspaceItems[i].Primitive, CspaceItems[j].Primitive, CspaceVertices,
                            minX, maxX, SweepEvents, ref eventCount))
                    {
                        overflow = true;
                        return false;
                    }
                }
            }

            int uniqueEvents = TeleportCspaceGeometry2D.SortAndDeduplicate(SweepEvents, eventCount, 1e-7);
            bool goingRight = L.X >= H.X;

            // Initialize reachable state at x = H.X (boundary event line: tangent single-wall contact is legal,
            // while open-interior int(K) blocks and exact horizontal pinch seals block).
            double startX = goingRight ? SweepEvents[0] : SweepEvents[uniqueEvents - 1];
            if (!TryComputeFreeIntervalsAtX(startX, yLo, yHi, totalCspaceCount, FreeNext, out int startFreeCount, isBoundaryLine: true))
            {
                overflow = true;
                return false;
            }

            int reachCount = 0;
            for (int i = 0; i < startFreeCount; i++)
            {
                if (FreeNext[i].Lo <= yHi + 1e-5 && FreeNext[i].Hi >= yHi - 1e-5)
                {
                    ReachCur[reachCount++] = new ReachInterval
                    {
                        Lo = FreeNext[i].Lo,
                        Hi = FreeNext[i].Hi,
                        MaxReachY = Math.Min(yHi, FreeNext[i].Hi)
                    };
                }
            }
            if (reachCount == 0) return false;

            // Sweep strip by strip from H.X to L.X.
            int stripCount = uniqueEvents - 1;
            for (int step = 0; step < stripCount; step++)
            {
                double xLeft = goingRight ? SweepEvents[step] : SweepEvents[uniqueEvents - 1 - step];
                double xRight = goingRight ? SweepEvents[step + 1] : SweepEvents[uniqueEvents - 2 - step];
                double xMid = 0.5 * (xLeft + xRight);

                if (!TryComputeFreeIntervalsAtX(xMid, yLo, yHi, totalCspaceCount, FreeMid, out int midCount, isBoundaryLine: false))
                {
                    overflow = true;
                    return false;
                }
                if (!TryComputeFreeIntervalsAtX(xRight, yLo, yHi, totalCspaceCount, FreeNext, out int nextCount, isBoundaryLine: true))
                {
                    overflow = true;
                    return false;
                }

                // Clear next reachable states.
                int nextReachCount = 0;
                for (int q = 0; q < nextCount; q++)
                {
                    ReachNext[q] = new ReachInterval
                    {
                        Lo = FreeNext[q].Lo,
                        Hi = FreeNext[q].Hi,
                        MaxReachY = double.NegativeInfinity
                    };
                }

                // Propagate each active reachable interval at xLeft through every strip free band FreeMid[j] to xRight.
                for (int j = 0; j < midCount; j++)
                {
                    YInterval midBand = FreeMid[j];
                    // Evaluate exact continuous unclamped vertical clearance ONLY between two real obstacles
                    // (never treating a synthetic horizontal pinch seal as a physical floor/ceiling).
                    if (midBand.RealBotK >= 0 && midBand.RealTopK >= 0)
                    {
                        double minPhysicalGap = TeleportCspaceGeometry2D.ComputeMinimumStripVerticalGap(
                            CspaceItems[midBand.RealBotK].Primitive, CspaceItems[midBand.RealTopK].Primitive,
                            CspaceVertices, xLeft, xRight);
                        if (minPhysicalGap <= PinchEps)
                            continue;
                    }

                    // Because no boundary intersections occur inside (xLeft, xRight), the exact entrance/exit bounds
                    // of strip band j are determined directly by its bounding primitives BotK and TopK (including pinch seals).
                    double enterLo = midBand.BotK >= 0 ? EvaluateLowerBoundAtX(midBand.BotK, xLeft, yLo) : midBand.Lo;
                    double enterHi = midBand.TopK >= 0 ? EvaluateUpperBoundAtX(midBand.TopK, xLeft, yHi) : midBand.Hi;
                    double exitLo = midBand.BotK >= 0 ? EvaluateLowerBoundAtX(midBand.BotK, xRight, yLo) : midBand.Lo;
                    double exitHi = midBand.TopK >= 0 ? EvaluateUpperBoundAtX(midBand.TopK, xRight, yHi) : midBand.Hi;

                    if (enterHi < enterLo - 1e-5 || exitHi < exitLo - 1e-5)
                        continue;

                    double bestStripOutH = double.NegativeInfinity;
                    for (int r = 0; r < reachCount; r++)
                    {
                        ReachInterval cur = ReachCur[r];
                        // Overlap at xLeft within the shared free vertical interval (must not jump across an obstacle).
                        double ovLo = Math.Max(cur.Lo, enterLo);
                        double ovHi = Math.Min(cur.Hi, enterHi);
                        if (ovHi < ovLo - 1e-5) continue;

                        // Highest Y entering strip j without moving upward.
                        double hIn = Math.Min(cur.MaxReachY, enterHi);
                        if (hIn < enterLo - 1e-5) continue;

                        // Exact necessary & sufficient monotonicity condition across intersection-free strip [xLeft, xRight]:
                        // hOut = min(hIn, exitHi) >= exitLo.
                        double hOut = Math.Min(hIn, exitHi);
                        if (hOut < exitLo - 1e-5) continue;

                        if (hOut > bestStripOutH) bestStripOutH = hOut;
                    }

                    if (bestStripOutH == double.NegativeInfinity) continue;

                    // Map strip exit [exitLo, bestStripOutH] into connected free intervals at xRight.
                    for (int q = 0; q < nextCount; q++)
                    {
                        double ovLo = Math.Max(FreeNext[q].Lo, exitLo);
                        double ovHi = Math.Min(FreeNext[q].Hi, exitHi);
                        if (ovHi < ovLo - 1e-5) continue;

                        double landedH = Math.Min(bestStripOutH, FreeNext[q].Hi);
                        if (landedH < FreeNext[q].Lo - 1e-5) continue;

                        if (landedH > ReachNext[q].MaxReachY)
                            ReachNext[q].MaxReachY = landedH;
                    }
                }

                // Compact active states for next step.
                nextReachCount = 0;
                for (int q = 0; q < nextCount; q++)
                {
                    if (ReachNext[q].MaxReachY != double.NegativeInfinity)
                        ReachCur[nextReachCount++] = ReachNext[q];
                }
                reachCount = nextReachCount;
                if (reachCount == 0) return false;
            }

            // At x = L.X, check whether any reachable interval covers yLo with MaxReachY >= yLo.
            for (int r = 0; r < reachCount; r++)
            {
                if (ReachCur[r].Lo <= yLo + 1e-5 && ReachCur[r].MaxReachY >= yLo - 1e-5)
                    return true;
            }
            return false;
        }

        private static bool TryBuildHorizontalPinchSeals(
            double minX, double maxX, double yLo, double yHi, int realCspaceCount, out int totalCspaceCount)
        {
            totalCspaceCount = realCspaceCount;
            int csVert = s_cspaceVertexCount;
            int leftTouchCount = 0;
            int rightTouchCount = 0;

            for (int i = 0; i < realCspaceCount; i++)
            {
                if ((CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (CspaceThroughWall[i]) continue;
                ConvexPrimitive2D prim = CspaceItems[i].Primitive;

                if (prim.Aabb.MaxY < yLo - PinchEps || prim.Aabb.MinY > yHi + PinchEps)
                    continue;
                if (prim.Aabb.MinX < maxX - 1e-6 && prim.Aabb.MaxX >= minX - PinchEps)
                {
                    if (leftTouchCount >= LeftTouchIndices.Length) return false;
                    LeftTouchIndices[leftTouchCount++] = i;
                }
                if (prim.Aabb.MaxX > minX + 1e-6 && prim.Aabb.MinX <= maxX + PinchEps)
                {
                    if (rightTouchCount >= RightTouchIndices.Length) return false;
                    RightTouchIndices[rightTouchCount++] = i;
                }
            }

            if (leftTouchCount == 0 || rightTouchCount == 0)
                return true;

            for (int li = 0; li < leftTouchCount; li++)
            {
                int lIdx = LeftTouchIndices[li];
                ConvexPrimitive2D lPrim = CspaceItems[lIdx].Primitive;

                for (int ri = 0; ri < rightTouchCount; ri++)
                {
                    int rIdx = RightTouchIndices[ri];
                    if (rIdx == lIdx) continue;
                    ConvexPrimitive2D rPrim = CspaceItems[rIdx].Primitive;
                    if (rPrim.Aabb.MinX - lPrim.Aabb.MaxX > PinchEps) continue;

                    if (!TryAppendHorizontalPinchSealsForPair(
                            lIdx, lPrim, rIdx, rPrim, minX, maxX, yLo, yHi, realCspaceCount,
                            ref totalCspaceCount, ref csVert))
                        return false;
                }
            }

            return true;
        }

        private static bool IsQuadCoveredByRealObstacle(
            Vec2D v0, Vec2D v1, Vec2D v2, Vec2D v3, int lIdx, int rIdx, int realCspaceCount)
        {
            double qMinX = Math.Min(Math.Min(v0.X, v1.X), Math.Min(v2.X, v3.X));
            double qMaxX = Math.Max(Math.Max(v0.X, v1.X), Math.Max(v2.X, v3.X));
            double qMinY = Math.Min(Math.Min(v0.Y, v1.Y), Math.Min(v2.Y, v3.Y));
            double qMaxY = Math.Max(Math.Max(v0.Y, v1.Y), Math.Max(v2.Y, v3.Y));

            for (int m = 0; m < realCspaceCount; m++)
            {
                if (m == lIdx || m == rIdx) continue;
                if ((CspaceItems[m].Flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (CspaceThroughWall[m]) continue;

                ConvexPrimitive2D km = CspaceItems[m].Primitive;
                // Match TryComputeFreeIntervalsAtX open X-interior blocking semantics: K_m only blocks boundary
                // vertical lines strictly inside (MinX + 1e-6, MaxX - 1e-6), so require Q to lie strictly inside
                // K_m's open X-interior AND strictly inside K_m (sd <= -1e-5 on all 4 corners).
                if (qMinX <= km.Aabb.MinX + 1e-5 || qMaxX >= km.Aabb.MaxX - 1e-5 ||
                    qMinY < km.Aabb.MinY - 1e-6 || qMaxY > km.Aabb.MaxY + 1e-6)
                    continue;

                // By convexity of K_m, strict interior containment of all 4 vertices guarantees Q lies strictly inside K_m.
                if (TeleportCspaceGeometry2D.SignedDistanceToConvex(v0, km, CspaceVertices, out _, out _) <= -1e-5 &&
                    TeleportCspaceGeometry2D.SignedDistanceToConvex(v1, km, CspaceVertices, out _, out _) <= -1e-5 &&
                    TeleportCspaceGeometry2D.SignedDistanceToConvex(v2, km, CspaceVertices, out _, out _) <= -1e-5 &&
                    TeleportCspaceGeometry2D.SignedDistanceToConvex(v3, km, CspaceVertices, out _, out _) <= -1e-5)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryEmitPinchSealQuad(
            double aX, double bX, double cX, double dX, double pLo, double pHi,
            int lIdx, int rIdx, int realCspaceCount,
            ref int totalCspaceCount, ref int csVert)
        {
            if (IsQuadCoveredByRealObstacle(
                    new Vec2D(aX, pLo), new Vec2D(bX, pLo), new Vec2D(cX, pHi), new Vec2D(dX, pHi),
                    lIdx, rIdx, realCspaceCount))
                return true;

            if (totalCspaceCount >= CspaceItems.Length || csVert + 4 > CspaceVertices.Length)
                return false;

            int vOff = csVert;
            CspaceVertices[csVert++] = new Vec2D(aX, pLo);
            CspaceVertices[csVert++] = new Vec2D(bX, pLo);
            CspaceVertices[csVert++] = new Vec2D(cX, pHi);
            CspaceVertices[csVert++] = new Vec2D(dX, pHi);
            int normCount = TeleportCspaceGeometry2D.NormalizeConvex(CspaceVertices, vOff, 4);
            if (normCount <= 0)
                return false;
            csVert = vOff + normCount;

            int sealIdx = totalCspaceCount++;
            CspaceThroughWall[sealIdx] = false;
            CspaceItems[sealIdx] = new CspaceItem
            {
                ObstacleIndex = -1,
                ColliderIndex = -1,
                Flags = ObstacleFlags.SolidTerrain | ObstacleFlags.PinchSeal,
                Primitive = new ConvexPrimitive2D
                {
                    VertexOffset = vOff,
                    VertexCount = normCount,
                    Radius = 0.0,
                    Aabb = TeleportCspaceGeometry2D.ComputeAabb(CspaceVertices, vOff, normCount, 0.0)
                }
            };
            return true;
        }

        private static bool TryEmitPositivePinchBand(
            int lIdx, in ConvexPrimitive2D lPrim, int rIdx, in ConvexPrimitive2D rPrim,
            double ovMinY, double ovMaxY, double bLo, double bHi, double yLo, double yHi,
            int realCspaceCount, ref int totalCspaceCount, ref int csVert)
        {
            // Filter against [yLo, yHi] using the TRUE unexpanded pinch range BEFORE any degenerate point expansion.
            if (bHi < yLo - 1e-7 || bLo > yHi + 1e-7)
                return true;

            double evalLo = Math.Max(ovMinY, Math.Min(ovMaxY, bLo));
            double evalHi = Math.Max(ovMinY, Math.Min(ovMaxY, bHi));
            if (!TeleportCspaceGeometry2D.TryIntersectHorizontalLine(lPrim, CspaceVertices, evalLo, out _, out double xLLo) ||
                !TeleportCspaceGeometry2D.TryIntersectHorizontalLine(rPrim, CspaceVertices, evalLo, out double xRLo, out _) ||
                !TeleportCspaceGeometry2D.TryIntersectHorizontalLine(lPrim, CspaceVertices, evalHi, out _, out double xLHi) ||
                !TeleportCspaceGeometry2D.TryIntersectHorizontalLine(rPrim, CspaceVertices, evalHi, out double xRHi, out _))
                return true;

            double aX = Math.Min(xLLo, xRLo);
            double bX = Math.Max(xLLo, xRLo);
            double dX = Math.Min(xLHi, xRHi);
            double cX = Math.Max(xLHi, xRHi);

            // Check exact real-obstacle containment on the unexpanded quad before any point expansion.
            if (IsQuadCoveredByRealObstacle(
                    new Vec2D(aX, bLo), new Vec2D(bX, bLo), new Vec2D(cX, bHi), new Vec2D(dX, bHi),
                    lIdx, rIdx, realCspaceCount))
                return true;

            double sealLo = bLo;
            double sealHi = bHi;
            if (sealHi - sealLo < 1e-4)
            {
                bool oppositeDiagonal =
                    (lPrim.Aabb.MinY < sealLo - 1e-4 && rPrim.Aabb.MaxY > sealHi + 1e-4) ||
                    (rPrim.Aabb.MinY < sealLo - 1e-4 && lPrim.Aabb.MaxY > sealHi + 1e-4);
                if (oppositeDiagonal)
                {
                    sealLo -= 1e-4;
                    sealHi += 1e-4;
                }
            }

            return TryEmitPinchSealQuad(aX, bX, cX, dX, sealLo, sealHi, lIdx, rIdx, realCspaceCount, ref totalCspaceCount, ref csVert);
        }

        private static double EvaluateLowerBoundAtX(int botK, double x, double yLo)
        {
            if (botK < 0) return yLo;
            ConvexPrimitive2D prim = CspaceItems[botK].Primitive;
            double evalX = x;
            if (evalX < prim.Aabb.MinX && prim.Aabb.MinX - evalX <= 2e-6) evalX = prim.Aabb.MinX;
            else if (evalX > prim.Aabb.MaxX && evalX - prim.Aabb.MaxX <= 2e-6) evalX = prim.Aabb.MaxX;
            if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(prim, CspaceVertices, evalX, out _, out double maxY))
                return Math.Max(yLo, maxY);
            return yLo;
        }

        private static double EvaluateUpperBoundAtX(int topK, double x, double yHi)
        {
            if (topK < 0) return yHi;
            ConvexPrimitive2D prim = CspaceItems[topK].Primitive;
            double evalX = x;
            if (evalX < prim.Aabb.MinX && prim.Aabb.MinX - evalX <= 2e-6) evalX = prim.Aabb.MinX;
            else if (evalX > prim.Aabb.MaxX && evalX - prim.Aabb.MaxX <= 2e-6) evalX = prim.Aabb.MaxX;
            if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(prim, CspaceVertices, evalX, out double minY, out _))
                return Math.Min(yHi, minY);
            return yHi;
        }

        private static bool TryComputeFreeIntervalsAtX(
            double x, double yLo, double yHi, int totalCspaceCount,
            YInterval[] dstFree, out int freeCount, bool isBoundaryLine)
        {
            freeCount = 0;
            int blkCount = 0;

            for (int i = 0; i < totalCspaceCount; i++)
            {
                ObstacleFlags flags = CspaceItems[i].Flags;
                if ((flags & ObstacleFlags.SolidTerrain) == 0) continue;
                if (CspaceThroughWall[i]) continue;
                bool isPinchSeal = (flags & ObstacleFlags.PinchSeal) != 0;
                ConvexPrimitive2D prim = CspaceItems[i].Primitive;

                if (isBoundaryLine && !isPinchSeal)
                {
                    // On an event/endpoint vertical line x = x_e, a real convex C-space obstacle K blocks x_e by itself
                    // ONLY when x_e lies strictly in its open X-interior (K.MinX, K.MaxX). A single wall tangent at
                    // K.MaxX == x_e or K.MinX == x_e is on ∂K, NOT in int(K), and is legal unless sealed by a pinch seal.
                    bool strictlyInteriorX = x > prim.Aabb.MinX + 1e-6 && x < prim.Aabb.MaxX - 1e-6;
                    if (!strictlyInteriorX)
                        continue;
                }

                if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(
                        prim, CspaceVertices, x, out double lo, out double hi))
                {
                    if (isPinchSeal)
                    {
                        if (hi < yLo - 1e-7 || lo > yHi + 1e-7) continue;
                    }
                    else
                    {
                        // Include real obstacles within PinchEps of [yLo, yHi] so zero-headroom ceilings/floors at the
                        // box boundary keep their true unclamped RealBotK/RealTopK identity for exact vertical gap checks.
                        if (hi < yLo - PinchEps || lo > yHi + PinchEps) continue;
                    }
                    if (blkCount >= BlockedScratch.Length) return false;
                    BlockedScratch[blkCount++] = new YInterval
                    {
                        Lo = lo,
                        Hi = hi,
                        RealLo = isPinchSeal ? double.PositiveInfinity : lo,
                        RealHi = isPinchSeal ? double.NegativeInfinity : hi,
                        BotK = i,
                        TopK = i,
                        RealBotK = isPinchSeal ? -1 : i,
                        RealTopK = isPinchSeal ? -1 : i
                    };
                }
            }

            if (blkCount == 0)
            {
                dstFree[0] = new YInterval
                {
                    Lo = yLo,
                    Hi = yHi,
                    RealLo = double.NegativeInfinity,
                    RealHi = double.PositiveInfinity,
                    BotK = -1,
                    TopK = -1,
                    RealBotK = -1,
                    RealTopK = -1
                };
                freeCount = 1;
                return true;
            }

            int mergedCount = MergeYIntervals(BlockedScratch, blkCount, MergedBlocked, 1e-5);
            double cursorY = yLo;
            double realCursorY = double.NegativeInfinity;
            int cursorBotK = -1;
            int cursorRealBotK = -1;

            for (int i = 0; i < mergedCount; i++)
            {
                YInterval blk = MergedBlocked[i];
                // Track true unclamped floor height even when blk.Hi <= yLo (e.g. horizontal corridor along a floor!).
                if (blk.Hi <= yLo + 1e-6)
                {
                    if (blk.RealTopK >= 0 && blk.RealHi > realCursorY)
                    {
                        realCursorY = blk.RealHi;
                        cursorRealBotK = blk.RealTopK;
                    }
                    if (blk.Hi >= cursorY - 1e-6)
                        cursorBotK = blk.TopK;
                    continue;
                }

                // True unclamped vertical clearance between two REAL obstacles (never comparing a synthetic pinch seal
                // against a real floor/ceiling).
                bool pinchedBetweenObstacles =
                    cursorRealBotK >= 0 && blk.RealBotK >= 0 && (blk.RealLo - realCursorY) <= PinchEps;
                if (!pinchedBetweenObstacles &&
                    (blk.Lo > cursorY + 1e-6 || (blk.Lo >= cursorY - 1e-6 && blk.Lo >= yLo - 1e-6 && cursorY <= yHi + 1e-6)))
                {
                    double clampedLo = Math.Max(yLo, cursorY);
                    double clampedHi = Math.Min(yHi, blk.Lo);
                    if (clampedHi >= clampedLo - 1e-6)
                    {
                        if (freeCount >= dstFree.Length) return false;
                        dstFree[freeCount++] = new YInterval
                        {
                            Lo = clampedLo,
                            Hi = clampedHi,
                            RealLo = realCursorY,
                            RealHi = blk.RealBotK >= 0 ? blk.RealLo : double.PositiveInfinity,
                            BotK = cursorBotK,
                            TopK = blk.BotK,
                            RealBotK = cursorRealBotK,
                            RealTopK = blk.RealBotK
                        };
                    }
                }
                if (blk.Hi > cursorY)
                {
                    cursorY = blk.Hi;
                    cursorBotK = blk.TopK;
                }
                if (blk.RealTopK >= 0 && blk.RealHi > realCursorY)
                {
                    realCursorY = blk.RealHi;
                    cursorRealBotK = blk.RealTopK;
                }
            }

            if (cursorY <= yHi + 1e-5)
            {
                if (freeCount >= dstFree.Length) return false;
                dstFree[freeCount++] = new YInterval
                {
                    Lo = Math.Max(yLo, Math.Min(yHi, cursorY)),
                    Hi = yHi,
                    RealLo = realCursorY,
                    RealHi = double.PositiveInfinity,
                    BotK = cursorBotK,
                    TopK = -1,
                    RealBotK = cursorRealBotK,
                    RealTopK = -1
                };
            }

            return true;
        }

        /// <summary>
        /// Exact opposite-side horizontal clearance minimizer over y in [yLo - PinchEps, yHi + PinchEps],
        /// returning the exact convex seal trapezoid vertices (aX,pLo)-(bX,pLo)-(cX,pHi)-(dX,pHi).
        /// </summary>
        private static bool IsOrderedPinchSideAtY(
            in ConvexPrimitive2D lPrim, in ConvexPrimitive2D rPrim,
            double stripMinX, double stripMaxX, double y)
        {
            if (!TeleportCspaceGeometry2D.TryIntersectHorizontalLine(lPrim, CspaceVertices, y, out double lMinX, out double lMaxX) ||
                !TeleportCspaceGeometry2D.TryIntersectHorizontalLine(rPrim, CspaceVertices, y, out double rMinX, out double rMaxX))
                return false;
            return lMaxX <= stripMaxX + PinchEps &&
                   rMinX >= stripMinX - PinchEps &&
                   lMinX <= rMinX + 1e-6 &&
                   lMaxX <= rMaxX + 1e-6 &&
                   rMinX - lMaxX <= PinchEps;
        }

        private static bool TryAppendHorizontalPinchSealsForPair(
            int lIdx, in ConvexPrimitive2D lPrim, int rIdx, in ConvexPrimitive2D rPrim,
            double stripMinX, double stripMaxX,
            double yLo, double yHi, int realCspaceCount,
            ref int totalCspaceCount, ref int csVert)
        {
            double ovMinY = Math.Max(Math.Max(lPrim.Aabb.MinY, rPrim.Aabb.MinY), yLo - PinchEps);
            double ovMaxY = Math.Min(Math.Min(lPrim.Aabb.MaxY, rPrim.Aabb.MaxY), yHi + PinchEps);

            // Use exact GeomEps matching TryIntersectHorizontalLine so sub-1e-6 positive corner separations
            // cleanly enter the disjoint corner pinch branch below rather than being dropped.
            if (ovMaxY >= ovMinY - TeleportCspaceGeometry2D.GeomEps)
            {
                if (ovMaxY < ovMinY)
                {
                    double midOvY = 0.5 * (ovMinY + ovMaxY);
                    ovMinY = midOvY;
                    ovMaxY = midOvY;
                }
                double bestY = 0.5 * (ovMinY + ovMaxY);
                double bestGap = EvalHorizontalClearanceAtY(lPrim, rPrim, bestY);

                double gMin = EvalHorizontalClearanceAtY(lPrim, rPrim, ovMinY);
                if (gMin < bestGap) { bestGap = gMin; bestY = ovMinY; }
                double gMax = EvalHorizontalClearanceAtY(lPrim, rPrim, ovMaxY);
                if (gMax < bestGap) { bestGap = gMax; bestY = ovMaxY; }

                if (ovMaxY - ovMinY > 1e-11)
                {
                    const double invPhi = 0.6180339887498949;
                    double lo = ovMinY;
                    double hi = ovMaxY;
                    double c = hi - invPhi * (hi - lo);
                    double d = lo + invPhi * (hi - lo);
                    double fc = EvalHorizontalClearanceAtY(lPrim, rPrim, c);
                    double fd = EvalHorizontalClearanceAtY(lPrim, rPrim, d);
                    if (fc < bestGap) { bestGap = fc; bestY = c; }
                    if (fd < bestGap) { bestGap = fd; bestY = d; }

                    for (int iter = 0; iter < 48; iter++)
                    {
                        if (fc < fd)
                        {
                            hi = d;
                            d = c;
                            fd = fc;
                            c = hi - invPhi * (hi - lo);
                            fc = EvalHorizontalClearanceAtY(lPrim, rPrim, c);
                            if (fc < bestGap) { bestGap = fc; bestY = c; }
                        }
                        else
                        {
                            lo = c;
                            c = d;
                            fc = fd;
                            d = lo + invPhi * (hi - lo);
                            fd = EvalHorizontalClearanceAtY(lPrim, rPrim, d);
                            if (fd < bestGap) { bestGap = fd; bestY = d; }
                        }
                    }
                    double mid = 0.5 * (lo + hi);
                    double fMid = EvalHorizontalClearanceAtY(lPrim, rPrim, mid);
                    if (fMid < bestGap) { bestGap = fMid; bestY = mid; }
                }

                if (bestGap > PinchEps) return true;

                // Monotonic bisection of exact sub-interval {y in [ovMinY, ovMaxY] : g_H(y) <= PinchEps}.
                double pLo, pHi;
                if (gMin <= PinchEps)
                {
                    pLo = ovMinY;
                }
                else
                {
                    double a = ovMinY, b = bestY;
                    for (int iter = 0; iter < 28; iter++)
                    {
                        double m = 0.5 * (a + b);
                        if (EvalHorizontalClearanceAtY(lPrim, rPrim, m) <= PinchEps) b = m;
                        else a = m;
                    }
                    pLo = b;
                }

                if (gMax <= PinchEps)
                {
                    pHi = ovMaxY;
                }
                else
                {
                    double a = bestY, b = ovMaxY;
                    for (int iter = 0; iter < 28; iter++)
                    {
                        double m = 0.5 * (a + b);
                        if (EvalHorizontalClearanceAtY(lPrim, rPrim, m) <= PinchEps) a = m;
                        else b = m;
                    }
                    pHi = a;
                }

                // Verify (lPrim, rPrim) genuinely form a left/right corridor pinch across [stripMinX, stripMaxX].
                if (!IsOrderedPinchSideAtY(lPrim, rPrim, stripMinX, stripMaxX, bestY) &&
                    !IsOrderedPinchSideAtY(lPrim, rPrim, stripMinX, stripMaxX, pLo) &&
                    !IsOrderedPinchSideAtY(lPrim, rPrim, stripMinX, stripMaxX, pHi))
                {
                    return true;
                }

                // TryComputeFreeIntervalsAtX contracts each real obstacle by 1e-6 on each side (2e-6 combined),
                // so only skip sealing when K_L and K_R strictly overlap by MORE than 1e-5 (5x the 2e-6 margin).
                const double OverlapSealThreshold = -1e-5;
                if (bestGap >= OverlapSealThreshold)
                {
                    return TryEmitPositivePinchBand(
                        lIdx, lPrim, rIdx, rPrim, ovMinY, ovMaxY, pLo, pHi, yLo, yHi,
                        realCspaceCount, ref totalCspaceCount, ref csVert);
                }

                // K_L and K_R strictly overlap by > 1e-5 over {g_H(y) <= -1e-5}.
                // Only emit seals for genuine outer cusp bands opening past +1e-5, extending each cusp seal down
                // to g_H(y) <= -1e-5 so zero dead zone exists around the 1e-6 open X-interior boundary.
                double gLo = EvalHorizontalClearanceAtY(lPrim, rPrim, pLo);
                if (gLo > 1e-5)
                {
                    double a = pLo, b = bestY;
                    for (int iter = 0; iter < 28; iter++)
                    {
                        double m = 0.5 * (a + b);
                        if (EvalHorizontalClearanceAtY(lPrim, rPrim, m) <= OverlapSealThreshold) b = m;
                        else a = m;
                    }
                    if (!TryEmitPositivePinchBand(
                            lIdx, lPrim, rIdx, rPrim, ovMinY, ovMaxY, pLo, b, yLo, yHi,
                            realCspaceCount, ref totalCspaceCount, ref csVert))
                        return false;
                }

                double gHi = EvalHorizontalClearanceAtY(lPrim, rPrim, pHi);
                if (gHi > 1e-5)
                {
                    double a = bestY, b = pHi;
                    for (int iter = 0; iter < 28; iter++)
                    {
                        double m = 0.5 * (a + b);
                        if (EvalHorizontalClearanceAtY(lPrim, rPrim, m) <= OverlapSealThreshold) a = m;
                        else b = m;
                    }
                    if (!TryEmitPositivePinchBand(
                            lIdx, lPrim, rIdx, rPrim, ovMinY, ovMaxY, a, pHi, yLo, yHi,
                            realCspaceCount, ref totalCspaceCount, ref csVert))
                        return false;
                }

                return true;
            }

            // Disjoint Y-ranges separated by (GeomEps, PinchEps] vertically (sharp diagonal corner pinch).
            if (rPrim.Aabb.MinY > lPrim.Aabb.MaxY + TeleportCspaceGeometry2D.GeomEps &&
                rPrim.Aabb.MinY - lPrim.Aabb.MaxY <= PinchEps)
            {
                if (rPrim.Aabb.MinY < yLo - 1e-7 || lPrim.Aabb.MaxY > yHi + 1e-7)
                    return true;
                if (TeleportCspaceGeometry2D.TryIntersectHorizontalLine(lPrim, CspaceVertices, lPrim.Aabb.MaxY, out double minXL, out double maxXL) &&
                    TeleportCspaceGeometry2D.TryIntersectHorizontalLine(rPrim, CspaceVertices, rPrim.Aabb.MinY, out double minXR, out double maxXR) &&
                    maxXL <= stripMaxX + PinchEps && minXR >= stripMinX - PinchEps &&
                    minXL <= minXR + 1e-6 && maxXL <= maxXR + 1e-6 &&
                    minXR - maxXL <= PinchEps)
                {
                    double aX = Math.Min(maxXL, minXR);
                    double bX = Math.Max(maxXL, minXR);
                    if (IsQuadCoveredByRealObstacle(
                            new Vec2D(aX, lPrim.Aabb.MaxY), new Vec2D(bX, lPrim.Aabb.MaxY),
                            new Vec2D(bX, rPrim.Aabb.MinY), new Vec2D(aX, rPrim.Aabb.MinY),
                            lIdx, rIdx, realCspaceCount))
                        return true;
                    return TryEmitPinchSealQuad(
                        aX, bX, bX, aX, lPrim.Aabb.MaxY - 1e-4, rPrim.Aabb.MinY + 1e-4,
                        lIdx, rIdx, realCspaceCount, ref totalCspaceCount, ref csVert);
                }
            }
            else if (lPrim.Aabb.MinY > rPrim.Aabb.MaxY + TeleportCspaceGeometry2D.GeomEps &&
                     lPrim.Aabb.MinY - rPrim.Aabb.MaxY <= PinchEps)
            {
                if (lPrim.Aabb.MinY < yLo - 1e-7 || rPrim.Aabb.MaxY > yHi + 1e-7)
                    return true;
                if (TeleportCspaceGeometry2D.TryIntersectHorizontalLine(rPrim, CspaceVertices, rPrim.Aabb.MaxY, out double minXR, out double maxXR) &&
                    TeleportCspaceGeometry2D.TryIntersectHorizontalLine(lPrim, CspaceVertices, lPrim.Aabb.MinY, out double minXL, out double maxXL) &&
                    maxXL <= stripMaxX + PinchEps && minXR >= stripMinX - PinchEps &&
                    minXL <= minXR + 1e-6 && maxXL <= maxXR + 1e-6 &&
                    minXR - maxXL <= PinchEps)
                {
                    double aX = Math.Min(maxXL, minXR);
                    double bX = Math.Max(maxXL, minXR);
                    if (IsQuadCoveredByRealObstacle(
                            new Vec2D(aX, rPrim.Aabb.MaxY), new Vec2D(bX, rPrim.Aabb.MaxY),
                            new Vec2D(bX, lPrim.Aabb.MinY), new Vec2D(aX, lPrim.Aabb.MinY),
                            lIdx, rIdx, realCspaceCount))
                        return true;
                    return TryEmitPinchSealQuad(
                        aX, bX, bX, aX, rPrim.Aabb.MaxY - 1e-4, lPrim.Aabb.MinY + 1e-4,
                        lIdx, rIdx, realCspaceCount, ref totalCspaceCount, ref csVert);
                }
            }

            return true;
        }

        private static double EvalHorizontalClearanceAtY(
            in ConvexPrimitive2D lPrim, in ConvexPrimitive2D rPrim, double y)
        {
            double ly = y < lPrim.Aabb.MinY ? lPrim.Aabb.MinY : (y > lPrim.Aabb.MaxY ? lPrim.Aabb.MaxY : y);
            double ry = y < rPrim.Aabb.MinY ? rPrim.Aabb.MinY : (y > rPrim.Aabb.MaxY ? rPrim.Aabb.MaxY : y);
            if (Math.Abs(ly - y) > 1e-6 || Math.Abs(ry - y) > 1e-6)
                return double.PositiveInfinity;
            if (!TeleportCspaceGeometry2D.TryIntersectHorizontalLine(lPrim, CspaceVertices, ly, out _, out double maxXL) ||
                !TeleportCspaceGeometry2D.TryIntersectHorizontalLine(rPrim, CspaceVertices, ry, out double minXR, out _))
                return double.PositiveInfinity;
            return minXR - maxXL;
        }

        private static int MergeYIntervals(YInterval[] src, int count, YInterval[] dst, double mergeEps)
        {
            if (count <= 0) return 0;

            // Insertion sort by Lo ascending, then Hi ascending.
            for (int i = 1; i < count; i++)
            {
                YInterval key = src[i];
                int j = i - 1;
                while (j >= 0 && (src[j].Lo > key.Lo || (src[j].Lo == key.Lo && src[j].Hi > key.Hi)))
                {
                    src[j + 1] = src[j];
                    j--;
                }
                src[j + 1] = key;
            }

            int merged = 0;
            dst[merged++] = src[0];
            for (int i = 1; i < count; i++)
            {
                YInterval cur = src[i];
                if (cur.Lo <= dst[merged - 1].Hi + mergeEps)
                {
                    if (cur.Hi > dst[merged - 1].Hi)
                    {
                        dst[merged - 1].Hi = cur.Hi;
                        dst[merged - 1].TopK = cur.TopK;
                    }
                    if (cur.RealBotK >= 0 && cur.RealLo < dst[merged - 1].RealLo)
                    {
                        dst[merged - 1].RealLo = cur.RealLo;
                        dst[merged - 1].RealBotK = cur.RealBotK;
                    }
                    if (cur.RealTopK >= 0 && cur.RealHi > dst[merged - 1].RealHi)
                    {
                        dst[merged - 1].RealHi = cur.RealHi;
                        dst[merged - 1].RealTopK = cur.RealTopK;
                    }
                }
                else
                {
                    dst[merged++] = cur;
                }
            }
            return merged;
        }

        // =========================================================================
        // Deterministic Structural Candidate Generation
        // =========================================================================

        private static void SeedInitialCandidates(
            Vec2D preferredCentre, Vec2D targetLocal,
            Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane,
            PolygonCollider2D boundary, Vec2D originWorld, double bodyHalfX, double bodyHalfY, double clearance,
            int cspaceCount, int boundaryEdgeCount, bool includeNonTerrainActors,
            ref int candidateCount, ref bool overflow)
        {
            AddCandidate(preferredCentre, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
            if (hasHalfPlane)
            {
                double deficit = minCentreProjection - Vec2D.Dot(halfPlaneNormal, preferredCentre);
                if (deficit > 0.0)
                    AddCandidate(preferredCentre + halfPlaneNormal * deficit, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
            }
            if (preferredCentre.Y > highestCentreLocalY)
                AddCandidate(new Vec2D(preferredCentre.X, highestCentreLocalY), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
        }

        private static void GenerateSeparationCandidatesForPoint(
            Vec2D pt, int cspaceCount, double clearance,
            Vec2D preferredCentre, Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, bool includeNonTerrainActors,
            ref int candidateCount, ref bool overflow)
        {
            double pad = clearance + 2e-4;
            double minSingleSd = pad - 4e-4;
            Aabb2D ptBox = new Aabb2D(pt.X, pt.Y, pt.X, pt.Y);

            // KKT Active-Set Expansion: collect all active/touching blockers at pt and expand each newly
            // discovered obstacle AT MOST ONCE (1-constraint KKT projections from preferredCentre +
            // 2-constraint exact boundary intersections with all overlapping expanded obstacles).
            // Eliminates infinite alternating-projection ping-pong while remaining 100% input-order invariant!
            int newBlockerCount = 0;
            for (int i = 0; i < cspaceCount; i++)
            {
                bool isTerrain = (CspaceItems[i].Flags & ObstacleFlags.SolidTerrain) != 0;
                if (!includeNonTerrainActors && !isTerrain) continue;
                if (!CspaceItems[i].Primitive.Aabb.Overlaps(ptBox, clearance + 0.01)) continue;

                double sd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                    pt, CspaceItems[i].Primitive, CspaceVertices, out Vec2D normal, out _);
                if (sd >= clearance + 5e-3) continue;

                if (CspaceExpanded[i]) continue;
                if (newBlockerCount >= MaxPointBlockers)
                {
                    overflow = true;
                    s_hardSearchOverflow = true;
                    s_minDroppedCandidateCost = 0.0;
                    continue;
                }
                CspaceExpanded[i] = true;
                PointBlockers[newBlockerCount++] = i;

                bool isStrictBlocker = sd < clearance - 1e-4;
                if (isStrictBlocker)
                {
                    // 1. Outward normal projection from pt and from preferredCentre.
                    double push = (clearance - sd) + 2e-4;
                    AddCandidate(pt + normal * push, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                }

                ConvexPrimitive2D prim = CspaceItems[i].Primitive;
                double prefSd = TeleportCspaceGeometry2D.SignedDistanceToConvex(
                    preferredCentre, prim, CspaceVertices, out Vec2D prefNrm, out _);
                if (prefSd < clearance + 5e-3)
                {
                    double prefPush = (clearance - prefSd) + 2e-4;
                    if (prefPush > 0.0)
                        AddCandidate(preferredCentre + prefNrm * prefPush, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                }

                // 2. Fixed-X exact vertical projections anchored at preferredCentre.X.
                if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(prim, CspaceVertices, preferredCentre.X, out double minY, out double maxY))
                {
                    AddCandidate(new Vec2D(preferredCentre.X, maxY + pad), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    AddCandidate(new Vec2D(preferredCentre.X, minY - pad), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                }

                // 3. Cardinal AABB clearance projections anchored at preferredCentre.
                Aabb2D aabb = prim.Aabb;
                AddCandidate(new Vec2D(aabb.MinX - pad, preferredCentre.Y), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(aabb.MaxX + pad, preferredCentre.Y), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(preferredCentre.X, aabb.MaxY + pad), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(new Vec2D(preferredCentre.X, aabb.MinY - pad), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);

                // 4. Exact 1-constraint KKT projections of preferredCentre onto offset segments AND corner circles of K + pad.
                if (TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(
                        prim, CspaceVertices, PairSegA0, PairSegA1, out int segCount, pad))
                {
                    for (int s = 0; s < segCount; s++)
                    {
                        Vec2D proj = TeleportCspaceGeometry2D.ClosestPointOnSegment(preferredCentre, PairSegA0[s], PairSegA1[s]);
                        if (TeleportCspaceGeometry2D.SignedDistanceToConvex(proj, prim, CspaceVertices, out _, out _) >= minSingleSd)
                            AddCandidate(proj, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    }
                }
                else
                {
                    overflow = true;
                    s_hardSearchOverflow = true;
                    s_minDroppedCandidateCost = 0.0;
                }

                double rPad = prim.Radius + pad;
                if (rPad > TeleportCspaceGeometry2D.GeomEps)
                {
                    for (int v = 0; v < prim.VertexCount; v++)
                    {
                        Vec2D vc = CspaceVertices[prim.VertexOffset + v];
                        Vec2D d = preferredCentre - vc;
                        double dl = d.Magnitude;
                        if (dl > TeleportCspaceGeometry2D.GeomEps)
                        {
                            Vec2D radProj = vc + d * (rPad / dl);
                            if (TeleportCspaceGeometry2D.SignedDistanceToConvex(radProj, prim, CspaceVertices, out _, out _) >= minSingleSd)
                                AddCandidate(radProj, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                        }
                    }
                }

                // 5. Exact intersections with active linear constraints (vertical half-plane line & highestCentreLocalY cap).
                ConvexPrimitive2D paddedPrim = prim;
                paddedPrim.Radius = rPad;
                paddedPrim.Aabb = prim.Aabb.Expanded(pad);
                if (hasHalfPlane && Math.Abs(halfPlaneNormal.X) > 0.5)
                {
                    double planeX = minCentreProjection / halfPlaneNormal.X;
                    if (TeleportCspaceGeometry2D.TryIntersectVerticalLine(paddedPrim, CspaceVertices, planeX, out double hpLo, out double hpHi))
                    {
                        AddCandidate(new Vec2D(planeX, hpLo), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                        AddCandidate(new Vec2D(planeX, hpHi), preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    }
                }
                if (IsFinite(highestCentreLocalY) &&
                highestCentreLocalY >= paddedPrim.Aabb.MinY - 1e-4 && highestCentreLocalY <= paddedPrim.Aabb.MaxY + 1e-4)
                {
                    int hCount = 0;
                    if (TeleportCspaceGeometry2D.TryCollectHorizontalLineEventsX(
                            paddedPrim, CspaceVertices, highestCentreLocalY,
                            paddedPrim.Aabb.MinX - 1e-3, paddedPrim.Aabb.MaxX + 1e-3,
                            HeightCapEventsX, ref hCount))
                    {
                        for (int hi = 0; hi < hCount; hi++)
                        {
                            Vec2D hPt = new Vec2D(HeightCapEventsX[hi], highestCentreLocalY);
                            if (TeleportCspaceGeometry2D.SignedDistanceToConvex(hPt, prim, CspaceVertices, out _, out _) >= minSingleSd)
                                AddCandidate(hPt, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                        }
                    }
                    else
                    {
                        overflow = true;
                        s_hardSearchOverflow = true;
                        s_minDroppedCandidateCost = 0.0;
                    }
                }
            }

            // 6. Exact 2-constraint KKT pairwise boundary intersections between every newly expanded obstacle
            //    and every overlapping already-expanded obstacle (O(1) generation-stamped membership + work cap).
            if (newBlockerCount > 0)
            {
                if (++s_pointBlockerGen == int.MaxValue)
                {
                    Array.Clear(PointBlockerStamp, 0, PointBlockerStamp.Length);
                    s_pointBlockerGen = 1;
                }
                int gen = s_pointBlockerGen;
                for (int k = 0; k < newBlockerCount; k++)
                    PointBlockerStamp[PointBlockers[k]] = gen;

                double pairPad = 2.0 * pad + 0.02;
                for (int p = 0; p < newBlockerCount; p++)
                {
                    int idxP = PointBlockers[p];
                    Aabb2D aabbP = CspaceItems[idxP].Primitive.Aabb;
                    for (int q = 0; q < cspaceCount; q++)
                    {
                        if (!CspaceExpanded[q] || q == idxP) continue;
                        if (PointBlockerStamp[q] == gen && q < idxP) continue;
                        if (!aabbP.Overlaps(CspaceItems[q].Primitive.Aabb, pairPad)) continue;

                        if (++s_pairwiseChecks > MaxPairwiseChecks)
                        {
                            overflow = true;
                            s_hardSearchOverflow = true;
                            s_minDroppedCandidateCost = 0.0;
                            return;
                        }
                        AddPairwiseConstraintIntersections(
                            CspaceItems[idxP].Primitive, CspaceItems[q].Primitive, pad,
                            preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane,
                            ref candidateCount, ref overflow);
                    }
                }
            }
        }

        private static void TryAddPairwiseBoundaryCandidate(
            Vec2D hit, in ConvexPrimitive2D ka, in ConvexPrimitive2D kb, double minSd,
            Vec2D preferredCentre, Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            // Keep ONLY true exterior boundary intersections on ∂(Ka+pad) ∩ ∂(Kb+pad);
            // discard interior circle/segment chord crossings buried inside Ka or Kb so they never consume budget.
            if (TeleportCspaceGeometry2D.SignedDistanceToConvex(hit, ka, CspaceVertices, out _, out _) < minSd ||
                TeleportCspaceGeometry2D.SignedDistanceToConvex(hit, kb, CspaceVertices, out _, out _) < minSd)
                return;

            AddCandidate(hit, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
        }

        private static void AddPairwiseConstraintIntersections(
            in ConvexPrimitive2D ka, in ConvexPrimitive2D kb, double pad,
            Vec2D preferredCentre, Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            if (!TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(ka, CspaceVertices, PairSegA0, PairSegA1, out int segA, pad) ||
                !TeleportCspaceGeometry2D.TryExtractOffsetBoundarySegments(kb, CspaceVertices, PairSegB0, PairSegB1, out int segB, pad))
            {
                overflow = true;
                s_hardSearchOverflow = true;
                s_minDroppedCandidateCost = 0.0;
                return;
            }

            double minSd = pad - 4e-4;

            for (int i = 0; i < segA; i++)
            {
                for (int j = 0; j < segB; j++)
                {
                    if (TeleportCspaceGeometry2D.TrySegmentSegmentIntersection(
                            PairSegA0[i], PairSegA1[i], PairSegB0[j], PairSegB1[j], out double tA, out _))
                    {
                        Vec2D hit = PairSegA0[i] + (PairSegA1[i] - PairSegA0[i]) * tA;
                        TryAddPairwiseBoundaryCandidate(hit, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    }
                }
            }

            double ra = ka.Radius + pad;
            double rb = kb.Radius + pad;
            for (int i = 0; i < segA; i++)
            {
                for (int j = 0; j < kb.VertexCount; j++)
                {
                    int hits = TeleportCspaceGeometry2D.IntersectSegmentCirclePoints(
                        PairSegA0[i], PairSegA1[i], CspaceVertices[kb.VertexOffset + j], rb, out Vec2D p0, out Vec2D p1);
                    if (hits >= 1) TryAddPairwiseBoundaryCandidate(p0, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    if (hits >= 2) TryAddPairwiseBoundaryCandidate(p1, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                }
            }
            for (int i = 0; i < segB; i++)
            {
                for (int j = 0; j < ka.VertexCount; j++)
                {
                    int hits = TeleportCspaceGeometry2D.IntersectSegmentCirclePoints(
                        PairSegB0[i], PairSegB1[i], CspaceVertices[ka.VertexOffset + j], ra, out Vec2D p0, out Vec2D p1);
                    if (hits >= 1) TryAddPairwiseBoundaryCandidate(p0, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    if (hits >= 2) TryAddPairwiseBoundaryCandidate(p1, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                }
            }
            // Finding 11: Include circle-circle boundary intersections between two blocking primitives.
            if (ra > TeleportCspaceGeometry2D.GeomEps && rb > TeleportCspaceGeometry2D.GeomEps)
            {
                for (int i = 0; i < ka.VertexCount; i++)
                {
                    Vec2D ca = CspaceVertices[ka.VertexOffset + i];
                    for (int j = 0; j < kb.VertexCount; j++)
                    {
                        int hits = TeleportCspaceGeometry2D.IntersectCircleCirclePoints(
                            ca, ra, CspaceVertices[kb.VertexOffset + j], rb, out Vec2D p0, out Vec2D p1);
                        if (hits >= 1) TryAddPairwiseBoundaryCandidate(p0, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                        if (hits >= 2) TryAddPairwiseBoundaryCandidate(p1, ka, kb, minSd, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                    }
                }
            }
        }

        private static void AddBoundaryProjectionCandidates(
            Vec2D centre, double halfX, double halfY, int boundaryEdgeCount,
            Vec2D preferredCentre, Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            for (int i = 0; i < boundaryEdgeCount; i++)
            {
                Vec2D a = BoundarySegA[i];
                Vec2D b = BoundarySegB[i];
                Vec2D edge = b - a;
                double lenSqr = edge.SqrMagnitude;
                if (lenSqr <= 1e-12) continue;
                double len = Math.Sqrt(lenSqr);
                Vec2D normal = new Vec2D(-edge.Y / len, edge.X / len);
                double support = Math.Abs(normal.X) * halfX + Math.Abs(normal.Y) * halfY + 0.002;
                double t = TeleportCspaceGeometry2D.Clamp01(Vec2D.Dot(centre - a, edge) / lenSqr);
                Vec2D closest = a + edge * t;
                AddCandidate(closest + normal * support, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
                AddCandidate(closest - normal * support, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
            }
        }

        private static void AddFallbackRingSeeds(
            Vec2D anchor, Vec2D preferredCentre, Vec2D targetLocal, double bodyHalfX, double bodyHalfY, double maxDist,
            Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            AddCandidate(targetLocal, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
            double firstRadius = Math.Max(0.1, Math.Min(bodyHalfX, bodyHalfY));
            for (double radius = firstRadius; radius < maxDist; radius *= 2.0)
                AddRing(anchor, radius, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
            if (maxDist > 0.0)
                AddRing(anchor, maxDist, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
        }

        private static void AddRing(
            Vec2D center, double radius, Vec2D preferredCentre,
            Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            for (int i = 0; i < 8; i++)
            {
                double angle = i * (Math.PI * 0.25);
                Vec2D pt = center + new Vec2D(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
                AddCandidate(pt, preferredCentre, halfPlaneNormal, minCentreProjection, highestCentreLocalY, maxDistSqr, hasHalfPlane, ref candidateCount, ref overflow);
            }
        }

        private static void AddCandidate(
            Vec2D centre, Vec2D preferredCentre,
            Vec2D halfPlaneNormal, double minCentreProjection, double highestCentreLocalY,
            double maxDistSqr, bool hasHalfPlane, ref int candidateCount, ref bool overflow)
        {
            if (double.IsNaN(centre.X) || double.IsInfinity(centre.X) ||
                double.IsNaN(centre.Y) || double.IsInfinity(centre.Y))
                return;
            if (hasHalfPlane)
            {
                double deficit = minCentreProjection - Vec2D.Dot(halfPlaneNormal, centre);
                if (deficit > 1e-4)
                    return;
                if (deficit > 0.0)
                    centre = centre + halfPlaneNormal * deficit;
            }

            double cost = Vec2D.SqrDistance(centre, preferredCentre);
            if (cost > maxDistSqr)
                return;

            // Finding 4: Deduplication threshold (1e-5u) must be far smaller than separation pad (2e-4u)
            // so valid minimal projections near a failed preferred point are never discarded.
            for (int i = 0; i < candidateCount; i++)
                if (Vec2D.SqrDistance(Candidates[i].Centre, centre) < 1e-10)
                    return;

            if (candidateCount >= MaxCandidates)
            {
                overflow = true;
                // Maintain bounded top-K closest unexamined candidates so far-away candidates never evict closer Q!
                int worstIdx = -1;
                double worstCost = double.NegativeInfinity;
                for (int i = s_phaseExamined; i < candidateCount; i++)
                {
                    if (Candidates[i].Cost > worstCost)
                    {
                        worstCost = Candidates[i].Cost;
                        worstIdx = i;
                    }
                }
                if (worstIdx >= 0 && cost < worstCost)
                {
                    if (worstCost < s_minDroppedCandidateCost)
                        s_minDroppedCandidateCost = worstCost;
                    Candidates[worstIdx] = new CandidateItem { Centre = centre, Cost = cost };
                }
                else
                {
                    if (cost < s_minDroppedCandidateCost)
                        s_minDroppedCandidateCost = cost;
                }
                return;
            }

            Candidates[candidateCount++] = new CandidateItem { Centre = centre, Cost = cost };
        }

        private static void SelectBestCandidate(int examined, int count)
        {
            int best = examined;
            for (int i = examined + 1; i < count; i++)
            {
                CandidateItem a = Candidates[i];
                CandidateItem b = Candidates[best];
                if (a.Cost < b.Cost - 1e-9 ||
                    (Math.Abs(a.Cost - b.Cost) <= 1e-9 &&
                     (a.Centre.Y > b.Centre.Y + 1e-9 ||
                      (Math.Abs(a.Centre.Y - b.Centre.Y) <= 1e-9 && a.Centre.X < b.Centre.X))))
                {
                    best = i;
                }
            }
            if (best != examined)
                (Candidates[examined], Candidates[best]) = (Candidates[best], Candidates[examined]);
        }

        private static bool IsBodyValid(Transform root, Collider2D body)
        {
            return root && body && body.isActiveAndEnabled &&
                   (body.transform == root || body.transform.IsChildOf(root)) &&
                   (!body.attachedRigidbody || body.attachedRigidbody.simulated);
        }

        private static bool TryQuantizeAndVerifyRoot(
            Vec2D cand,
            Vec2D originWorld,
            Vec2D bodyOffset,
            in TeleportLandingQuery2D query,
            double bodyHalfX,
            double bodyHalfY,
            double clearance,
            Vec2D targetLocal,
            Vec2D preferredCentre,
            Vec2D preferredRootWorld,
            Vec2D halfPlaneNormal,
            double minCentreProjection,
            double highestCentreLocalY,
            double maxDistSqr,
            bool hasHalfPlane,
            Vec2D startA,
            int bodyShapeCount,
            int obstacleCount,
            int cspaceCount,
            int boundaryEdgeCount,
            ref int outerEdgesState,
            ref int outerEdgeCount,
            ref int totalTraversalChecks,
            ref bool anyBudgetExhausted,
            out Vector2 quantizedRoot,
            out TeleportLandingFailure2D failure)
        {
            quantizedRoot = default;
            failure = TeleportLandingFailure2D.NoPlacement;

            Vector2 baseRoot = query.MaximumDistance == 0f
                ? new Vector2((float)preferredRootWorld.X, (float)preferredRootWorld.Y)
                : (originWorld + cand - bodyOffset).ToVector2();
            if (!IsFinite(baseRoot.x) || !IsFinite(baseRoot.y))
                return false;

            // Clamp onto strict float32 requested half-plane if baseRoot rounded slightly past TargetPosition.x (only when movement is permitted).
            if (query.MaximumDistance > 0f && hasHalfPlane && (baseRoot.x - query.TargetPosition.x) * halfPlaneNormal.X < 0.0)
                baseRoot.x = query.TargetPosition.x;

            // Fast path: check exact rounded float32 Vector2 first (returning exact representable fixed-point root under parent).
            if (TryVerifyQuantizedCandidate(
                    baseRoot, originWorld, query, bodyHalfX, bodyHalfY, clearance,
                    targetLocal, preferredRootWorld, halfPlaneNormal, highestCentreLocalY,
                    maxDistSqr, hasHalfPlane, startA, bodyShapeCount, obstacleCount, cspaceCount, boundaryEdgeCount,
                    ref outerEdgesState, ref outerEdgeCount, ref totalTraversalChecks, ref anyBudgetExhausted,
                    out Vector2 verifiedRoot, out failure))
            {
                quantizedRoot = verifiedRoot;
                return true;
            }

            // MaximumDistance == 0 forbids snapping to any different ULP neighbor.
            if (query.MaximumDistance == 0f || s_hardSearchOverflow)
                return false;

            // Float32 ULP fallback at large world coordinates / exponent boundaries:
            // search immediate 1-ULP ring first, then 2-ULP ring if needed (also stepping parent-local ULP when parented),
            // choosing lowest actual-root cost.
            double bestCost = double.PositiveInfinity;
            bool found = false;
            Vector2 bestRoot = default;
            Transform parent = s_activeRoot != null ? s_activeRoot.parent : null;
            Vector3 baseLocal = parent != null
                ? parent.InverseTransformPoint(new Vector3(baseRoot.x, baseRoot.y, s_rootOriginalZ))
                : default;

            for (int ring = 1; ring <= 2 && !found; ring++)
            {
                for (int dx = -ring; dx <= ring; dx++)
                {
                    float rx = dx == 0 ? baseRoot.x : NextFloat(baseRoot.x, dx);
                    for (int dy = -ring; dy <= ring; dy++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring) continue;
                        float ry = dy == 0 ? baseRoot.y : NextFloat(baseRoot.y, dy);
                        Vector2 probeRoot = new Vector2(rx, ry);

                        if (TryVerifyQuantizedCandidate(
                                probeRoot, originWorld, query, bodyHalfX, bodyHalfY, clearance,
                                targetLocal, preferredRootWorld, halfPlaneNormal, highestCentreLocalY,
                                maxDistSqr, hasHalfPlane, startA, bodyShapeCount, obstacleCount, cspaceCount, boundaryEdgeCount,
                                ref outerEdgesState, ref outerEdgeCount, ref totalTraversalChecks, ref anyBudgetExhausted,
                                out Vector2 actualProbeRoot, out TeleportLandingFailure2D probeFailure))
                        {
                            double cost = Vec2D.SqrDistance(new Vec2D(actualProbeRoot.x, actualProbeRoot.y), preferredRootWorld);
                            if (cost < bestCost)
                            {
                                bestCost = cost;
                                bestRoot = actualProbeRoot;
                                found = true;
                            }
                        }
                        else
                        {
                            failure = MergeFailure(failure, probeFailure);
                            if (s_hardSearchOverflow) return false;
                        }

                        if (parent != null)
                        {
                            float lx = dx == 0 ? baseLocal.x : NextFloat(baseLocal.x, dx);
                            float ly = dy == 0 ? baseLocal.y : NextFloat(baseLocal.y, dy);
                            Vector3 parentWorldPt = parent.TransformPoint(new Vector3(lx, ly, baseLocal.z));
                            Vector2 parentProbeRoot = new Vector2(parentWorldPt.x, parentWorldPt.y);

                            if (TryVerifyQuantizedCandidate(
                                    parentProbeRoot, originWorld, query, bodyHalfX, bodyHalfY, clearance,
                                    targetLocal, preferredRootWorld, halfPlaneNormal, highestCentreLocalY,
                                    maxDistSqr, hasHalfPlane, startA, bodyShapeCount, obstacleCount, cspaceCount, boundaryEdgeCount,
                                    ref outerEdgesState, ref outerEdgeCount, ref totalTraversalChecks, ref anyBudgetExhausted,
                                    out Vector2 actualParentRoot, out TeleportLandingFailure2D parentFailure))
                            {
                                double cost = Vec2D.SqrDistance(new Vec2D(actualParentRoot.x, actualParentRoot.y), preferredRootWorld);
                                if (cost < bestCost)
                                {
                                    bestCost = cost;
                                    bestRoot = actualParentRoot;
                                    found = true;
                                }
                            }
                            else
                            {
                                failure = MergeFailure(failure, parentFailure);
                                if (s_hardSearchOverflow) return false;
                            }
                        }
                    }
                }
            }

            if (found)
            {
                quantizedRoot = bestRoot;
                failure = TeleportLandingFailure2D.None;
                return true;
            }
            return false;
        }

        private static bool TryVerifyQuantizedCandidate(
            Vector2 rootWorld,
            Vec2D originWorld,
            in TeleportLandingQuery2D query,
            double bodyHalfX,
            double bodyHalfY,
            double clearance,
            Vec2D targetLocal,
            Vec2D preferredRootWorld,
            Vec2D halfPlaneNormal,
            double highestCentreLocalY,
            double maxDistSqr,
            bool hasHalfPlane,
            Vec2D startA,
            int bodyShapeCount,
            int obstacleCount,
            int cspaceCount,
            int boundaryEdgeCount,
            ref int outerEdgesState,
            ref int outerEdgeCount,
            ref int totalTraversalChecks,
            ref bool anyBudgetExhausted,
            out Vector2 actualRootWorld,
            out TeleportLandingFailure2D failure)
        {
            actualRootWorld = default;
            failure = TeleportLandingFailure2D.NoPlacement;
            if (!IsFinite(rootWorld.x) || !IsFinite(rootWorld.y))
                return false;

            // Predict BOTH the exact fixed-point live float32 root.position (after parent InverseTransformPoint/TransformPoint
            // quantization) AND the live world-space body centre & shape-owner matrix.
            if (!TryPredictActualRootPose(rootWorld, out actualRootWorld, out Vector2 actualCentreWorld, out Matrix4x4 targetShapeOwnerMatrix))
                return false;

            // Strict float32 half-plane side and exact MaximumDistance enforcement on the actual committed root coordinate.
            if (hasHalfPlane && ((double)actualRootWorld.x - query.TargetPosition.x) * halfPlaneNormal.X < 0.0)
                return false;
            if (query.MaximumDistance == 0f)
            {
                Vector2 exactPreferredRoot = new Vector2((float)preferredRootWorld.X, (float)preferredRootWorld.Y);
                if (actualRootWorld.x != exactPreferredRoot.x || actualRootWorld.y != exactPreferredRoot.y)
                    return false;
            }
            else
            {
                double strictMaxDist = query.MaximumDistance;
                if (Vec2D.SqrDistance(new Vec2D(actualRootWorld.x, actualRootWorld.y), preferredRootWorld) >
                    strictMaxDist * strictMaxDist)
                    return false;
            }

            Vec2D qCentre = new Vec2D(actualCentreWorld.x, actualCentreWorld.y) - originWorld;
            if (IsFinite(highestCentreLocalY) && qCentre.Y > highestCentreLocalY + 5e-4)
            {
                failure = TeleportLandingFailure2D.HeightExceeded;
                return false;
            }

            if (s_bodyHasExactOwnerLocalVerts)
            {
                if (!TryBuildQuantizedTargetBodyShapes(targetShapeOwnerMatrix, originWorld, bodyShapeCount, out Aabb2D targetEnvLocal))
                {
                    failure = TeleportLandingFailure2D.NoPlacement;
                    return false;
                }
                if (IsFinite(highestCentreLocalY) &&
                    0.5 * (targetEnvLocal.MinY + targetEnvLocal.MaxY) > highestCentreLocalY + 5e-4)
                {
                    failure = TeleportLandingFailure2D.HeightExceeded;
                    return false;
                }
                if (query.Boundary && !IsAabbInsideExtractedBoundary(targetEnvLocal.Expanded(clearance), boundaryEdgeCount))
                {
                    failure = TeleportLandingFailure2D.OutsideBoundary;
                    return false;
                }
                if (!CheckTargetPoseExactPlacement(targetEnvLocal, bodyShapeCount, obstacleCount, clearance, includeNonTerrainActors: true))
                {
                    failure = TeleportLandingFailure2D.NoPlacement;
                    return false;
                }
            }
            else
            {
                double effectiveClearance = clearance + ComputeStaticBodyVertexQuantizationMargin(actualCentreWorld);
                if (!IsEnvelopeInsideBoundary(qCentre, bodyHalfX + effectiveClearance, bodyHalfY + effectiveClearance, query.Boundary, boundaryEdgeCount))
                {
                    failure = TeleportLandingFailure2D.OutsideBoundary;
                    return false;
                }
                if (!CheckPlacement(qCentre, cspaceCount, effectiveClearance, includeNonTerrainActors: true))
                {
                    failure = TeleportLandingFailure2D.NoPlacement;
                    return false;
                }
            }

            if (!IsSameTargetSpace(qCentre, targetLocal, obstacleCount, out _))
            {
                failure = TeleportLandingFailure2D.TargetSeparated;
                return false;
            }

            totalTraversalChecks++;
            bool travOverflow = false;
            if (!EvaluateIntentAndReachability(
                    startA, qCentre, bodyHalfX, bodyHalfY, bodyShapeCount, query,
                    obstacleCount, cspaceCount, ref outerEdgesState, ref outerEdgeCount,
                    ref travOverflow, out TeleportLandingFailure2D travFailure))
            {
                if (travOverflow)
                {
                    anyBudgetExhausted = true;
                    s_hardSearchOverflow = true;
                }
                failure = travFailure;
                return false;
            }

            failure = TeleportLandingFailure2D.None;
            return true;
        }

        private static float NextFloat(float value, int step)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || step == 0) return value;
            int absStep = Math.Abs(step);
            float cur = value;
            int dir = step > 0 ? 1 : -1;
            for (int k = 0; k < absStep; k++)
            {
                if (cur == 0f)
                {
                    cur = dir > 0 ? float.Epsilon : -float.Epsilon;
                    continue;
                }
                int bits = BitConverter.SingleToInt32Bits(cur);
                if ((bits >= 0) == (dir > 0)) bits += 1;
                else bits -= 1;
                cur = BitConverter.Int32BitsToSingle(bits);
            }
            return cur;
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
