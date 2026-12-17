using UnityEngine;

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>Reason why a <see cref="SurfacePlacement2D"/> query failed to find a valid position.</summary>
    public enum SurfacePlacementFailureReason
    {
        None = 0,
        InvalidInput = 1,
        NoFloorFound = 2,
        OriginBlocked = 3,
        NoClearanceOnFloor = 4,
        PathBlocked = 5,
        RejectedByValidator = 6,
    }

    /// <summary>Controls how vertical height is resolved when computing offset placements.</summary>
    public enum SurfaceOffsetHeightMode
    {
        /// <summary>
        /// Locks onto the floor below the origin (when present) and preserves the origin's elevation
        /// above that floor, riding upward along slopes without ever stepping downward into thin floors
        /// or off ledges. Falls back to airborne clearance when no floor exists within probe distance.
        /// </summary>
        PreserveOriginElevation = 0,

        /// <summary>
        /// Projects each candidate onto the standable floor surface and seats the footprint on top of it
        /// (or places the root directly on the hit point when using a point footprint).
        /// </summary>
        SnapToSurface = 1,

        /// <summary>
        /// Performs clearance, barrier, bounds, and validator checks without requiring floor support.
        /// Suitable for airborne or floating actors.
        /// </summary>
        FreeClearance = 2,
    }

    /// <summary>2D actor body footprint relative to its root transform.</summary>
    public readonly struct SurfaceBodyFootprint2D
    {
        public SurfaceBodyFootprint2D(Vector2 size, Vector2 offset = default, float probeRadius = 0f)
        {
            Size = size;
            Offset = offset;
            ProbeRadius = probeRadius;
        }

        /// <summary>World-scaled outer box size. Zero width or height selects point-probe semantics.</summary>
        public Vector2 Size { get; }

        /// <summary>Body center offset relative to the actor's root transform.</summary>
        public Vector2 Offset { get; }

        /// <summary>Optional circular clearance radius used when <see cref="IsPointProbe"/> is true.</summary>
        public float ProbeRadius { get; }

        /// <summary>True when no box dimensions were provided and circular/point probing should be used.</summary>
        public bool IsPointProbe => Size.x <= 0f || Size.y <= 0f;

        /// <summary>Point footprint with zero clearance radius (ground-snap / validator only).</summary>
        public static SurfaceBodyFootprint2D Point => new(Vector2.zero, Vector2.zero, 0f);

        /// <summary>Creates a box footprint matching an actor's outer collider envelope.</summary>
        public static SurfaceBodyFootprint2D FromBox(Vector2 size, Vector2 offset = default) =>
            new(size, offset, 0f);

        /// <summary>Creates a point-probe footprint with a circular clearance radius.</summary>
        public static SurfaceBodyFootprint2D FromRadius(float radius, Vector2 offset = default) =>
            new(Vector2.zero, offset, radius);
    }

    /// <summary>Collision layers, room scoping, bounds, and geometric tolerances for surface placement.</summary>
    public readonly struct SurfacePlacementOptions2D
    {
        public const float DefaultSkin = 0.015f;
        public const float DefaultMinimumGroundNormal = 0.7071f;
        public const int DefaultMaximumSamplesPerEdge = 64;

        public SurfacePlacementOptions2D(
            LayerMask groundMask,
            LayerMask clearanceMask = default,
            LayerMask barrierMask = default,
            Transform scopeRoot = null,
            Bounds? searchBounds = null,
            float skin = DefaultSkin,
            float minimumGroundNormal = DefaultMinimumGroundNormal,
            float contactOffset = -1f,
            bool allowNearbyFloorRecovery = true,
            bool allowOverheadFloorRecovery = true,
            int maximumSamplesPerEdge = DefaultMaximumSamplesPerEdge)
        {
            GroundMask = groundMask;
            ClearanceMask = clearanceMask;
            BarrierMask = barrierMask;
            ScopeRoot = scopeRoot;
            SearchBounds = searchBounds;
            Skin = skin;
            MinimumGroundNormal = minimumGroundNormal;
            ContactOffset = contactOffset;
            AllowNearbyFloorRecovery = allowNearbyFloorRecovery;
            AllowOverheadFloorRecovery = allowOverheadFloorRecovery;
            MaximumSamplesPerEdge = maximumSamplesPerEdge;
        }

        /// <summary>Layers that provide standable surfaces.</summary>
        public LayerMask GroundMask { get; }

        /// <summary>Layers that obstruct the actor's body at the resolved position. Zero skips overlap clearance.</summary>
        public LayerMask ClearanceMask { get; }

        /// <summary>Layers that cannot be crossed between origin and an offset candidate. Zero skips barrier checks.</summary>
        public LayerMask BarrierMask { get; }

        /// <summary>Optional transform hierarchy filter; when set, only child colliders count as standable ground.</summary>
        public Transform ScopeRoot { get; }

        /// <summary>Optional world-space bounds confining both terrain scanning and resolved X coordinates.</summary>
        public Bounds? SearchBounds { get; }

        /// <summary>Geometric skin margin used for surface ray offsets and clearance insets.</summary>
        public float Skin { get; }

        /// <summary>Minimum upward surface normal Y component required for standable ground (default cos 45 deg).</summary>
        public float MinimumGroundNormal { get; }

        /// <summary>Physics contact offset added when seating a box body; negative values use <see cref="Physics2D.defaultContactOffset"/>.</summary>
        public float ContactOffset { get; }

        /// <summary>When no surface lies directly below origin, allow locking onto the nearest surface in scan bounds.</summary>
        public bool AllowNearbyFloorRecovery { get; }

        /// <summary>When recovering nearby support and no lower floor exists, allow selecting a surface above origin.</summary>
        public bool AllowOverheadFloorRecovery { get; }

        /// <summary>Maximum number of linear samples evaluated per surface edge during clearance searches.</summary>
        public int MaximumSamplesPerEdge { get; }

        internal float ResolvedContactOffset => ContactOffset >= 0f ? ContactOffset : Physics2D.defaultContactOffset;
    }

    /// <summary>Search policy for deterministic offset and multi-point placement around an origin.</summary>
    public readonly struct SurfaceOffsetPolicy2D
    {
        public const float DefaultFloorProbeDistance = 4f;
        public const float DefaultMaxFloorDropTolerance = 1.5f;
        public const float DefaultUpwardGroundAllowance = 0.5f;
        public const int DefaultMaxAttempts = 8;

        public SurfaceOffsetPolicy2D(
            SurfaceOffsetHeightMode heightMode = SurfaceOffsetHeightMode.PreserveOriginElevation,
            float desiredOffset = 1.5f,
            float minimumOffset = -1f,
            float maximumDistance = -1f,
            float stepSize = 0f,
            int preferredDirection = 1,
            int maxAttempts = DefaultMaxAttempts,
            float floorProbeDistance = DefaultFloorProbeDistance,
            float maxFloorDropTolerance = DefaultMaxFloorDropTolerance,
            float upwardGroundAllowance = DefaultUpwardGroundAllowance,
            bool allowUpperHemisphereFallback = true,
            float minimumSeparation = 0f)
        {
            HeightMode = heightMode;
            DesiredOffset = desiredOffset;
            MinimumOffset = minimumOffset;
            MaximumDistance = maximumDistance;
            StepSize = stepSize;
            PreferredDirection = preferredDirection < 0 ? -1 : 1;
            MaxAttempts = maxAttempts;
            FloorProbeDistance = floorProbeDistance;
            MaxFloorDropTolerance = maxFloorDropTolerance;
            UpwardGroundAllowance = upwardGroundAllowance;
            AllowUpperHemisphereFallback = allowUpperHemisphereFallback;
            MinimumSeparation = minimumSeparation;
        }

        public SurfaceOffsetHeightMode HeightMode { get; }

        /// <summary>Target horizontal/radial offset distance from origin when <see cref="StepSize"/> is zero.</summary>
        public float DesiredOffset { get; }

        /// <summary>Minimum accepted distance from origin. Negative defaults to 0 for step searches or 0.5 * DesiredOffset otherwise.</summary>
        public float MinimumOffset { get; }

        /// <summary>Maximum distance from origin. Negative defaults to <see cref="DesiredOffset"/>.</summary>
        public float MaximumDistance { get; }

        /// <summary>When greater than zero, searches symmetrically outward in increments of StepSize (0, +step, -step, ...).</summary>
        public float StepSize { get; }

        /// <summary>Primary horizontal side (+1 right, -1 left). Supply from deterministic gameplay RNG if desired.</summary>
        public int PreferredDirection { get; }

        /// <summary>Maximum candidate evaluations before stopping.</summary>
        public int MaxAttempts { get; }

        /// <summary>Maximum downward probe distance from origin used to detect floor support.</summary>
        public float FloorProbeDistance { get; }

        /// <summary>Maximum downward floor elevation drop accepted relative to origin's floor.</summary>
        public float MaxFloorDropTolerance { get; }

        /// <summary>Small upward start margin for downward ground projection in <see cref="SurfaceOffsetHeightMode.SnapToSurface"/>.</summary>
        public float UpwardGroundAllowance { get; }

        /// <summary>When true in <see cref="SurfaceOffsetHeightMode.PreserveOriginElevation"/> or <see cref="SurfaceOffsetHeightMode.FreeClearance"/>, falls back to deterministic upper-hemisphere arcs (dy &gt;= 0) if horizontal offsets fail.</summary>
        public bool AllowUpperHemisphereFallback { get; }

        /// <summary>Minimum separation distance between allocated positions in <see cref="SurfacePlacement2D.ResolveMultipleOffsets"/>.</summary>
        public float MinimumSeparation { get; }

        internal float ResolvedMinimumOffset =>
            MinimumOffset >= 0f ? MinimumOffset : (StepSize > 0f ? 0f : DesiredOffset * 0.5f);

        internal float ResolvedMaximumDistance =>
            MaximumDistance >= 0f ? MaximumDistance : Mathf.Max(0f, DesiredOffset);
    }

    /// <summary>Diagnostic summary produced by a <see cref="SurfacePlacement2D"/> query.</summary>
    public readonly struct SurfacePlacementReport2D
    {
        internal SurfacePlacementReport2D(
            SurfacePlacementFailureReason failureReason,
            int candidatesTested,
            bool usedFastPath,
            bool hasLockedFloor,
            float lockedFloorY)
        {
            FailureReason = failureReason;
            CandidatesTested = candidatesTested;
            UsedFastPath = usedFastPath;
            HasLockedFloor = hasLockedFloor;
            LockedFloorY = lockedFloorY;
        }

        public SurfacePlacementFailureReason FailureReason { get; }
        public int CandidatesTested { get; }
        public bool UsedFastPath { get; }
        public bool HasLockedFloor { get; }
        public float LockedFloorY { get; }
    }
}
