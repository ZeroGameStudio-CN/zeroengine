using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.World.WorldGraph
{
    public enum WorldCellKind { Outdoor, Interior, Dungeon, BattleArena, Utility }

    [Flags]
    public enum WorldCellLayer
    {
        None = 0,
        Geometry = 1 << 0,
        Collision = 1 << 1,
        Navigation = 1 << 2,
        GameplayMarkers = 1 << 3,
        LightingAndVolumes = 1 << 4,
        Audio = 1 << 5,
        All = Geometry | Collision | Navigation | GameplayMarkers | LightingAndVolumes | Audio
    }

    public enum WorldAnchorKind { Spawn, Door, Portal, RoadExit, FastTravel, Cutscene, BattleReturn, InteriorEntry, InteriorExit }
    public enum WorldTravelMode { SeamlessWalk, SeamlessInterior, PortalTransition, FastTravel, ScriptedTravel }
    public enum WorldCellOperationStatus { Unknown = -1, Succeeded = 0, Failed = 1, Cancelled = 2 }
    public enum WorldCellReadinessStatus { Unknown = -1, Succeeded = 0, Failed = 1, Cancelled = 2 }
    public enum WorldStreamingResultStatus { Unknown = -1, Succeeded = 0, GraphMissing = 1, CellNotFound = 2, LoaderFailed = 3, ReadinessFailed = 4, BudgetExceeded = 5, Cancelled = 6, Busy = 7, LayerMismatch = 8, RollbackFailed = 9 }
    public enum WorldTravelResultStatus { Succeeded, GraphMissing, LinkNotFound, AnchorNotFound, OriginMismatch, StreamingFailed, Cancelled, Busy }
    public enum WorldNavigationRouteStatus { Succeeded = 0, GraphMissing = 1, LinkNotFound = 2, AnchorNotFound = 3, OriginMismatch = 4, RouteNotConnected = 5, NavigationUnavailable = 6 }

    public enum WorldGraphRuntimeSessionStatus
    {
        None = 0, Loaded = 1, Unloaded = 2, GraphMissing = 3, GraphMismatch = 4, StartCellMissing = 5, StartAnchorMissing = 6,
        TargetCellMissing = 7, AnchorNotFound = 8, ActorMissing = 9, StreamingBoundaryMissing = 10, StreamingFailed = 11,
        TravelFailed = 12, UnloadFailed = 13, Cancelled = 14, Failed = 15, Busy = 16, NotLoaded = 17, ActiveCellMismatch = 18,
        Traveled = 19, LinkNotFound = 20, OriginMismatch = 21, HandoffCompleted = 22, HandoffConnectionMissing = 23,
        HandoffConnectionNotWalkable = 24, HandoffTargetLoadFailed = 25, HandoffSwitchFailed = 26
    }

    [Serializable]
    public readonly struct WorldPosition
    {
        public WorldPosition(string worldGraphId, string regionId, string cellId, string anchorId, Vector3 cellLocalPosition, Quaternion cellLocalRotation)
            : this(worldGraphId, regionId, cellId, anchorId, cellLocalPosition, cellLocalRotation, cellLocalPosition, cellLocalRotation) { }

        public WorldPosition(string worldGraphId, string regionId, string cellId, string anchorId,
            Vector3 cellLocalPosition, Quaternion cellLocalRotation, Vector3 worldSpacePosition, Quaternion worldSpaceRotation)
        {
            WorldGraphId = worldGraphId; RegionId = regionId; CellId = cellId; AnchorId = anchorId;
            CellLocalPosition = cellLocalPosition; CellLocalRotation = cellLocalRotation;
            WorldSpacePosition = worldSpacePosition; WorldSpaceRotation = worldSpaceRotation;
        }

        public string WorldGraphId { get; }
        public string RegionId { get; }
        public string CellId { get; }
        public string AnchorId { get; }
        public Vector3 CellLocalPosition { get; }
        public Quaternion CellLocalRotation { get; }
        public Vector3 WorldSpacePosition { get; }
        public Quaternion WorldSpaceRotation { get; }
        public bool HasAnchor => !string.IsNullOrWhiteSpace(AnchorId);
    }

    [Serializable]
    public readonly struct WorldGraphRuntimeLocation
    {
        public WorldGraphRuntimeLocation(string worldGraphId, string regionId, string cellId, string anchorId, string locationName,
            Vector3 cellWorldOrigin, Vector3 cellLocalPosition, Quaternion cellLocalRotation, Vector3 worldPosition, Quaternion worldRotation)
        {
            WorldGraphId = worldGraphId ?? string.Empty; RegionId = regionId ?? string.Empty;
            CellId = cellId ?? string.Empty; AnchorId = anchorId ?? string.Empty; LocationName = locationName ?? string.Empty;
            CellWorldOrigin = cellWorldOrigin; CellLocalPosition = cellLocalPosition; CellLocalRotation = cellLocalRotation;
            WorldPosition = worldPosition; WorldRotation = worldRotation;
        }

        public string WorldGraphId { get; }
        public string RegionId { get; }
        public string CellId { get; }
        public string AnchorId { get; }
        public string LocationName { get; }
        public Vector3 CellWorldOrigin { get; }
        public Vector3 CellLocalPosition { get; }
        public Quaternion CellLocalRotation { get; }
        public Vector3 WorldPosition { get; }
        public Quaternion WorldRotation { get; }
        public bool HasAnchor => !string.IsNullOrWhiteSpace(AnchorId);
        public bool IsValid => !string.IsNullOrWhiteSpace(WorldGraphId) && !string.IsNullOrWhiteSpace(CellId);
    }

    public readonly struct WorldCellOperationResult
    {
        private readonly WorldCellOperationStatus _status;
        private readonly bool _initialized;

        private WorldCellOperationResult(WorldCellOperationStatus status, string cellId, string message)
        {
            _status = status; _initialized = true; CellId = cellId; Message = message;
        }

        public WorldCellOperationStatus Status => _initialized ? _status : WorldCellOperationStatus.Unknown;
        public string CellId { get; }
        public string Message { get; }
        public bool IsSuccess => Status == WorldCellOperationStatus.Succeeded;

        public static WorldCellOperationResult SucceededResult(string cellId) => new(WorldCellOperationStatus.Succeeded, cellId, null);
        public static WorldCellOperationResult Failed(string cellId, string message) => new(WorldCellOperationStatus.Failed, cellId, message);
        public static WorldCellOperationResult Cancelled(string cellId, string message = null) => new(WorldCellOperationStatus.Cancelled, cellId, message);
    }

    public readonly struct WorldCellReadinessResult
    {
        private readonly WorldCellReadinessStatus _status;
        private readonly bool _initialized;

        public WorldCellReadinessResult(WorldCellReadinessStatus status, string cellId, string message = null)
        {
            _status = status; _initialized = true; CellId = cellId; Message = message;
        }

        public WorldCellReadinessStatus Status => _initialized ? _status : WorldCellReadinessStatus.Unknown;
        public string CellId { get; }
        public string Message { get; }
        public bool IsSuccess => Status == WorldCellReadinessStatus.Succeeded;

        public static WorldCellReadinessResult SucceededResult(string cellId) => new(WorldCellReadinessStatus.Succeeded, cellId);
        public static WorldCellReadinessResult Failed(string cellId, string message) => new(WorldCellReadinessStatus.Failed, cellId, message);
        public static WorldCellReadinessResult Cancelled(string cellId, string message) => new(WorldCellReadinessStatus.Cancelled, cellId, message);
    }

    public readonly struct WorldStreamingResult
    {
        private readonly WorldStreamingResultStatus _status;
        private readonly bool _initialized;

        public WorldStreamingResult(WorldStreamingResultStatus status, string activeCellId, IReadOnlyList<string> loadedCellIds, string message = null)
        {
            _status = status; _initialized = true; ActiveCellId = activeCellId;
            LoadedCellIds = loadedCellIds ?? Array.Empty<string>(); Message = message;
        }

        public WorldStreamingResultStatus Status => _initialized ? _status : WorldStreamingResultStatus.Unknown;
        public string ActiveCellId { get; }
        public IReadOnlyList<string> LoadedCellIds { get; }
        public string Message { get; }
        public bool Succeeded => Status == WorldStreamingResultStatus.Succeeded;
    }

    public readonly struct WorldTravelRequest
    {
        public WorldTravelRequest(string linkId) : this(linkId, null) { }
        public WorldTravelRequest(string linkId, string fromAnchorId) { LinkId = linkId; FromAnchorId = fromAnchorId; }
        public string LinkId { get; }
        public string FromAnchorId { get; }
    }

    public readonly struct WorldTravelResult
    {
        public WorldTravelResult(WorldTravelResultStatus status, WorldPosition destination, string message = null)
        {
            Status = status; Destination = destination; Message = message;
        }

        public WorldTravelResultStatus Status { get; }
        public WorldPosition Destination { get; }
        public string Message { get; }
        public bool Succeeded => Status == WorldTravelResultStatus.Succeeded;
    }

    public readonly struct WorldNavigationRouteResult
    {
        public WorldNavigationRouteResult(WorldNavigationRouteStatus status, WorldPosition from, WorldPosition to, string linkId = null, string message = null)
        {
            Status = status; From = from; To = to; LinkId = linkId; Message = message;
        }

        public WorldNavigationRouteStatus Status { get; }
        public WorldPosition From { get; }
        public WorldPosition To { get; }
        public string LinkId { get; }
        public string Message { get; }
        public bool Succeeded => Status == WorldNavigationRouteStatus.Succeeded;
    }

    public readonly struct WorldGraphHandoffRequest
    {
        public WorldGraphHandoffRequest(string sourceWorldGraphId, string sourceCellId, string sourceBoundaryId)
        {
            SourceWorldGraphId = sourceWorldGraphId ?? string.Empty;
            SourceCellId = sourceCellId ?? string.Empty;
            SourceBoundaryId = sourceBoundaryId ?? string.Empty;
        }

        public string SourceWorldGraphId { get; }
        public string SourceCellId { get; }
        public string SourceBoundaryId { get; }
    }

    public readonly struct WorldGraphHandoffResult
    {
        public WorldGraphHandoffResult(WorldGraphRuntimeSessionStatus status, WorldGraphConnectionDefinition connection = null,
            WorldGraphRuntimeSessionResult targetLoadResult = default, WorldGraphRuntimeSessionResult sourceUnloadResult = default, Exception exception = null)
        {
            Status = status; Connection = connection; TargetLoadResult = targetLoadResult;
            SourceUnloadResult = sourceUnloadResult; Exception = exception;
        }

        public WorldGraphRuntimeSessionStatus Status { get; }
        public WorldGraphConnectionDefinition Connection { get; }
        public WorldGraphRuntimeSessionResult TargetLoadResult { get; }
        public WorldGraphRuntimeSessionResult SourceUnloadResult { get; }
        public Exception Exception { get; }
        public bool Succeeded => Status == WorldGraphRuntimeSessionStatus.HandoffCompleted;
    }

    public readonly struct WorldGraphRuntimeSessionOptions
    {
        public WorldGraphRuntimeSessionOptions(string expectedWorldGraphId, string startCellId, string startAnchorId,
            int maxLoadedBudgetWeight, TimeSpan minimumCellResidency, bool loadBoundaryCells = true)
        {
            ExpectedWorldGraphId = expectedWorldGraphId ?? string.Empty;
            StartCellId = startCellId ?? string.Empty;
            StartAnchorId = startAnchorId ?? string.Empty;
            MaxLoadedBudgetWeight = maxLoadedBudgetWeight <= 0 ? int.MaxValue : maxLoadedBudgetWeight;
            MinimumCellResidency = minimumCellResidency <= TimeSpan.Zero ? TimeSpan.Zero : minimumCellResidency;
            LoadBoundaryCells = loadBoundaryCells;
        }

        public string ExpectedWorldGraphId { get; }
        public string StartCellId { get; }
        public string StartAnchorId { get; }
        public int MaxLoadedBudgetWeight { get; }
        public TimeSpan MinimumCellResidency { get; }
        public bool LoadBoundaryCells { get; }
    }

    public readonly struct WorldGraphRuntimeSessionResult
    {
        public WorldGraphRuntimeSessionResult(WorldGraphRuntimeSessionStatus status, WorldStreamingResult streamingResult = default,
            WorldTravelResult travelResult = default, WorldGraphRuntimeLocation location = default, Exception exception = null)
        {
            Status = status; StreamingResult = streamingResult; TravelResult = travelResult; Location = location; Exception = exception;
        }

        public WorldGraphRuntimeSessionStatus Status { get; }
        public WorldStreamingResult StreamingResult { get; }
        public WorldTravelResult TravelResult { get; }
        public WorldGraphRuntimeLocation Location { get; }
        public Exception Exception { get; }
        public bool Succeeded => Status == WorldGraphRuntimeSessionStatus.Loaded
            || Status == WorldGraphRuntimeSessionStatus.Unloaded
            || Status == WorldGraphRuntimeSessionStatus.Traveled;
    }

    public readonly struct WorldGraphRuntimeSnapshot
    {
        public WorldGraphRuntimeSnapshot(string worldGraphId, string activeCellId, IReadOnlyList<string> loadedCellIds,
            IReadOnlyList<string> pinnedCellSummaries, string runtimeState, string lastFailure)
        {
            WorldGraphId = worldGraphId ?? string.Empty; ActiveCellId = activeCellId ?? string.Empty;
            LoadedCellIds = loadedCellIds ?? Array.Empty<string>(); PinnedCellSummaries = pinnedCellSummaries ?? Array.Empty<string>();
            RuntimeState = runtimeState ?? string.Empty; LastFailure = lastFailure ?? string.Empty;
        }

        public string WorldGraphId { get; }
        public string ActiveCellId { get; }
        public IReadOnlyList<string> LoadedCellIds { get; }
        public IReadOnlyList<string> PinnedCellSummaries { get; }
        public string RuntimeState { get; }
        public string LastFailure { get; }
        public bool HasWorldGraph => !string.IsNullOrWhiteSpace(WorldGraphId);
    }

    /// <summary>同图或跨图快返路由解析结果（3.0 多地图统一快返契约）。</summary>
    public readonly struct WorldGraphFastTravelRoute
    {
        public WorldGraphFastTravelRoute(bool isCrossGraph, string sourceWorldGraphId, string sourceCellId, string sourceAnchorId,
            string targetWorldGraphId, string targetCellId, string targetAnchorId, string linkOrConnectionId, string targetGraphAddress = null)
        {
            IsCrossGraph = isCrossGraph;
            SourceWorldGraphId = sourceWorldGraphId ?? string.Empty;
            SourceCellId = sourceCellId ?? string.Empty;
            SourceAnchorId = sourceAnchorId ?? string.Empty;
            TargetWorldGraphId = targetWorldGraphId ?? string.Empty;
            TargetCellId = targetCellId ?? string.Empty;
            TargetAnchorId = targetAnchorId ?? string.Empty;
            LinkOrConnectionId = linkOrConnectionId ?? string.Empty;
            TargetGraphAddress = targetGraphAddress ?? string.Empty;
        }

        public bool IsCrossGraph { get; }
        public string SourceWorldGraphId { get; }
        public string SourceCellId { get; }
        public string SourceAnchorId { get; }
        public string TargetWorldGraphId { get; }
        public string TargetCellId { get; }
        public string TargetAnchorId { get; }
        public string LinkOrConnectionId { get; }
        public string TargetGraphAddress { get; }
        public bool IsValid => !string.IsNullOrWhiteSpace(TargetWorldGraphId) && !string.IsNullOrWhiteSpace(TargetCellId) && !string.IsNullOrWhiteSpace(TargetAnchorId);
    }

    /// <summary>由游戏的现有时钟发布单调行程时刻。不开第二个计时器，也不读取 Unity 时间。</summary>
    public sealed class WorldTravelTimeline
    {
        public long Now { get; private set; }
        public event Action<long> Advanced;

        public void Publish(long tick)
        {
            if (tick < Now) throw new ArgumentOutOfRangeException(nameof(tick));
            if (tick == Now) return;
            Now = tick;
            Advanced?.Invoke(tick);
        }
    }
}
