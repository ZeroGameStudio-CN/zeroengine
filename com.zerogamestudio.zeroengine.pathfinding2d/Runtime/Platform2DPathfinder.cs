// Platform2DPathfinder.cs
// 2D 平台寻路器
// 使用生成的平台图进行路径查找，输出 MoveCommand 序列

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>
    /// 寻路器配置
    /// </summary>
    [System.Serializable]
    public class PathfinderConfig
    {
        [Header("路径请求")]
        [Tooltip("路径请求间隔（秒）")]
        public float PathRequestInterval = 0.3f;

        [Tooltip("路径过期时间（秒）")]
        public float PathExpireTime = 2f;

        [Tooltip("到达目标的判定距离（高速移动时需要更大值避免过冲）")]
        public float ArriveDistance = 1.0f;

        [Tooltip("行走指令到达判定距离。应小于 ArriveDistance，避免短距离起跳点被第一帧跳过。")]
        public float WalkCommandArriveDistance = 0.25f;

        [Tooltip("衔接 Jump/Fall/DropDown 前的行走到达距离；使用更小值避免提前切换后越过合法起跳点。")]
        public float TraversalApproachArriveDistance = 0.05f;

        [Tooltip("行走指令允许的最大高度差。更大的垂直移动必须由 Jump/Fall/DropDown 表达。")]
        public float WalkCommandVerticalTolerance = 0.5f;

        [Header("节点查找")]
        [Tooltip("查找起点/终点节点的最大距离")]
        public float MaxNodeSearchRadius = 8f;

        [Tooltip("行走速度（用于时间估算）")]
        public float WalkSpeed = 5f;

        [Header("路径验证")]
        [Tooltip("目标移动多远后需要重新寻路")]
        public float TargetMoveThreshold = 2f;

        [Tooltip("偏离路径多远后需要重新寻路")]
        public float PathDeviationThreshold = 3f;

        [Tooltip("启用自动路径验证")]
        public bool AutoValidatePath = true;

        [Header("回退策略")]
        [Tooltip("找不到完整路径时，返回部分路径")]
        public bool AllowPartialPath = true;

        [Tooltip("同平台直接行走的最大高度差")]
        public float SamePlatformMaxHeightDiff = 0.5f;
    }

    /// <summary>
    /// 路径验证结果
    /// </summary>
    public enum PathValidationResult
    {
        /// <summary>路径有效</summary>
        Valid,
        /// <summary>路径已过期</summary>
        Expired,
        /// <summary>目标已移动</summary>
        TargetMoved,
        /// <summary>偏离路径</summary>
        Deviated,
        /// <summary>路径不存在</summary>
        NoPath
    }

    /// <summary>
    /// 2D 平台寻路器
    /// 基于平台图进行 A* 寻路，生成 MoveCommand 序列
    /// </summary>
    public partial class Platform2DPathfinder : MonoBehaviour
    {
        [SerializeField]
        private PathfinderConfig config = new PathfinderConfig();

        [SerializeField]
        private PlatformGraphGenerator graphGenerator;

        /// <summary>配置</summary>
        public PathfinderConfig Config => config;

        /// <summary>平台图生成器</summary>
        public PlatformGraphGenerator GraphGenerator => graphGenerator;

        /// <summary>当前路径</summary>
        public Platform2DPath CurrentPath { get; private set; }

        /// <summary>是否有有效路径</summary>
        public bool HasValidPath => CurrentPath != null &&
                                    CurrentPath.Status == PathStatus.Valid &&
                                    !CurrentPath.IsComplete;

        /// <summary>是否有完整或已到达路径。部分路径不代表导航成功。</summary>
        public bool HasCompletePath => CurrentPath != null &&
                                       CurrentPath.Status == PathStatus.Valid &&
                                       CurrentPath.CompletionKind != PlatformPathCompletionKind.Partial;

        /// <summary>上一次寻路失败原因</summary>
        public PlatformPathFailureReason LastFailureReason { get; private set; }

        private float lastPathRequestTime = -999f;
        private readonly ManagedPlatformPathSearchBackend managedSearchBackend = new ManagedPlatformPathSearchBackend();
        private IPlatformPathSearchBackend searchBackend;
        private PlatformPathSearchHandle pendingSearchHandle;
        private long nextSearchRequestRevision;
        private long latestSubmittedRequestRevision;
        private long nextRouteBatchRevision;

        private void Awake()
        {
            if (graphGenerator == null)
            {
                graphGenerator = FindObjectOfType<PlatformGraphGenerator>();
            }

            EnsureSearchBackend();
            PrepareSearchBackend();
        }

        private void OnDisable()
        {
            CancelPendingPathQuery();
        }

        private void OnDestroy()
        {
            CancelPendingPathQuery();
            DisposeSearchBackend(searchBackend);
            searchBackend = null;
        }

        /// <summary>
        /// 绑定平台图生成器。
        /// </summary>
        public void SetGraphGenerator(PlatformGraphGenerator generator)
        {
            CancelPendingPathQuery();
            graphGenerator = generator;
            PrepareSearchBackend();
        }

        public IPlatformPathSearchBackend SearchBackend
        {
            get
            {
                EnsureSearchBackend();
                return searchBackend;
            }
        }

        /// <summary>
        /// Selects a runtime-only search backend. Passing null restores the package-owned managed backend.
        /// Existing serialized fields and synchronous APIs are unaffected.
        /// </summary>
        public void SetSearchBackend(IPlatformPathSearchBackend backend)
        {
            IPlatformPathSearchBackend nextBackend = backend ?? managedSearchBackend;
            if (object.ReferenceEquals(searchBackend, nextBackend))
            {
                PrepareSearchBackend();
                return;
            }

            CancelPendingPathQuery();
            IPlatformPathSearchBackend previousBackend = searchBackend;
            searchBackend = nextBackend;
            DisposeSearchBackend(previousBackend);
            PrepareSearchBackend();
        }

        public PlatformSearchGraphPreparation PrepareSearchBackend()
        {
            EnsureSearchBackend();
            PlatformSearchGraphSnapshot snapshot = graphGenerator != null
                ? graphGenerator.SearchSnapshot
                : null;
            return snapshot != null
                ? searchBackend.PrepareGraph(snapshot)
                : PlatformSearchGraphPreparation.Failed(null, PlatformSearchFailureReason.GraphUnavailable);
        }

        /// <summary>
        /// Submits a backend-neutral semantic path query without changing CurrentPath.
        /// Pending callbacks are delivered only by the selected backend after this method returns.
        /// </summary>
        public PlatformPathQuerySubmission SubmitPathQuery(
            PlatformPathRequest request,
            System.Action<PlatformPathQueryResult> completed = null)
        {
            EnsureSearchBackend();
            pendingSearchHandle?.Cancel();
            pendingSearchHandle = null;

            long requestRevision = ++nextSearchRequestRevision;
            latestSubmittedRequestRevision = requestRevision;
            PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.RequestSubmitted);

            if (!request.ForceRequest && Time.time - lastPathRequestTime < config.PathRequestInterval)
            {
                PlatformPathResult throttled = PlatformPathResult.Failed(
                    PlatformPathFailureReason.Throttled,
                    request.Start,
                    request.Target,
                    request.Target,
                    CurrentPath,
                    requestStarted: false);
                PlatformPathfindingDiagnostics.RecordPathResult(throttled);
                return PlatformPathQuerySubmission.Rejected(CreatePathQueryResult(requestRevision, throttled));
            }

            if (graphGenerator == null)
            {
                PlatformPathResult missingGraph = PlatformPathResult.Failed(
                    PlatformPathFailureReason.MissingGraphGenerator,
                    request.Start,
                    request.Target,
                    request.Target,
                    requestStarted: false);
                PlatformPathfindingDiagnostics.RecordPathResult(missingGraph);
                return PlatformPathQuerySubmission.Rejected(CreatePathQueryResult(requestRevision, missingGraph));
            }

            if (!graphGenerator.IsGenerated)
            {
                Platform2DPath notFound = Platform2DPath.NotFound(request.Start, request.Target);
                PlatformPathResult graphNotGenerated = PlatformPathResult.Failed(
                    PlatformPathFailureReason.GraphNotGenerated,
                    request.Start,
                    request.Target,
                    request.Target,
                    notFound,
                    requestStarted: false);
                PlatformPathfindingDiagnostics.RecordPathResult(graphNotGenerated);
                return PlatformPathQuerySubmission.Rejected(CreatePathQueryResult(requestRevision, graphNotGenerated));
            }

            PlatformSearchGraphSnapshot snapshot = graphGenerator.SearchSnapshot;
            if (snapshot == null)
            {
                PlatformPathResult unavailable = PlatformPathResult.Failed(
                    PlatformPathFailureReason.BackendUnavailable,
                    request.Start,
                    request.Target,
                    request.Target,
                    CurrentPath,
                    requestStarted: false);
                PlatformPathfindingDiagnostics.RecordPathResult(unavailable);
                return PlatformPathQuerySubmission.Rejected(CreatePathQueryResult(requestRevision, unavailable));
            }

            lastPathRequestTime = Time.time;
            Vector3 resolvedTarget = request.Target;
            if (request.ProjectTargetToGround)
            {
                resolvedTarget = PlatformTargetProjection.ProjectTargetToGround(
                    request.Target,
                    graphGenerator.Config.AllPlatformLayers,
                    request.ProjectionDistance);
            }

            if (Vector2.Distance(request.Start, resolvedTarget) <= config.ArriveDistance)
            {
                Platform2DPath arrived = Platform2DPath.Arrived(request.Start, resolvedTarget);
                ApplyRouteDiagnostics(arrived, commandsValidated: true);
                PlatformPathResult arrivedResult = PlatformPathResult.Succeeded(
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    arrived,
                    null);
                PlatformPathfindingDiagnostics.RecordPathResult(arrivedResult);
                return PlatformPathQuerySubmission.Immediate(CreatePathQueryResult(requestRevision, arrivedResult));
            }

            Platform2DPath samePlatformPath = TryCreateSamePlatformPath(request.Start, resolvedTarget);
            if (samePlatformPath != null)
            {
                ApplyRouteDiagnostics(samePlatformPath, commandsValidated: true);
                PlatformPathResult samePlatformResult = PlatformPathResult.Succeeded(
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    samePlatformPath,
                    samePlatformPath.GetCurrentCommand());
                PlatformPathfindingDiagnostics.RecordPathResult(samePlatformResult);
                return PlatformPathQuerySubmission.Immediate(CreatePathQueryResult(requestRevision, samePlatformResult));
            }

            Collider2D endPlatform = DetectPlatformBelow(resolvedTarget);
            PlatformNodeData? startNode = ResolveStartNode(request.Start);
            PlatformNodeData? endNode = graphGenerator.FindNearestNodeOnPlatform(
                resolvedTarget,
                endPlatform,
                config.MaxNodeSearchRadius);
            if (!startNode.HasValue)
            {
                PlatformPathResult noStart = PlatformPathResult.Failed(
                    PlatformPathFailureReason.StartNodeNotFound,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    Platform2DPath.NotFound(request.Start, resolvedTarget));
                PlatformPathfindingDiagnostics.RecordPathResult(noStart);
                return PlatformPathQuerySubmission.Immediate(CreatePathQueryResult(requestRevision, noStart));
            }

            if (!endNode.HasValue)
            {
                PlatformPathResult noEnd = PlatformPathResult.Failed(
                    PlatformPathFailureReason.EndNodeNotFound,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    Platform2DPath.NotFound(request.Start, resolvedTarget));
                PlatformPathfindingDiagnostics.RecordPathResult(noEnd);
                return PlatformPathQuerySubmission.Immediate(CreatePathQueryResult(requestRevision, noEnd));
            }

            List<PlatformNodeData> candidates = BuildTargetNodeCandidates(endNode.Value, resolvedTarget);
            var targetNodeIds = new int[candidates.Count];
            for (int i = 0; i < candidates.Count; i++)
                targetNodeIds[i] = candidates[i].NodeId;

            bool targetIsElevated = resolvedTarget.y >
                                    startNode.Value.Position.y + config.WalkCommandVerticalTolerance;
            var costContext = new PlatformPathSearchCostContext(
                targetIsElevated,
                startNode.Value.Position.y,
                config.WalkCommandVerticalTolerance);
            var searchRequest = new PlatformSearchRequest(
                requestRevision,
                snapshot,
                startNode.Value.NodeId,
                targetNodeIds,
                costContext,
                request.ShouldAllowPartialPath(config.AllowPartialPath));

            if (!searchBackend.IsGraphReady(snapshot.GraphIdentity, snapshot.GraphRevision))
            {
                PlatformSearchGraphPreparation preparation = searchBackend.PrepareGraph(snapshot);
                if (preparation.Kind != PlatformSearchGraphPreparationKind.Ready)
                {
                    PlatformPathResult unavailable = PlatformPathResult.Failed(
                        PlatformPathFailureReason.BackendUnavailable,
                        request.Start,
                        request.Target,
                        resolvedTarget,
                        CurrentPath,
                        requestStarted: false);
                    PlatformPathfindingDiagnostics.RecordPathResult(unavailable);
                    return PlatformPathQuerySubmission.Rejected(CreatePathQueryResult(requestRevision, unavailable));
                }
            }

            PlatformSearchSubmission backendSubmission = searchBackend.Submit(
                searchRequest,
                searchResult =>
                {
                    PlatformPathQueryResult queryResult = ConvertSearchResult(
                        requestRevision,
                        request,
                        resolvedTarget,
                        startNode.Value,
                        searchResult);
                    if (pendingSearchHandle != null &&
                        pendingSearchHandle.RequestRevision == searchResult.RequestRevision)
                    {
                        pendingSearchHandle = null;
                    }
                    completed?.Invoke(queryResult);
                });

            switch (backendSubmission.Kind)
            {
                case PlatformSearchSubmissionKind.Immediate:
                {
                    PlatformPathQueryResult queryResult = ConvertSearchResult(
                        requestRevision,
                        request,
                        resolvedTarget,
                        startNode.Value,
                        backendSubmission.ImmediateResult);
                    return PlatformPathQuerySubmission.Immediate(queryResult);
                }
                case PlatformSearchSubmissionKind.Pending:
                    pendingSearchHandle = backendSubmission.Handle;
                    return PlatformPathQuerySubmission.Pending(backendSubmission.Handle);
                default:
                {
                    PlatformPathQueryResult queryResult = ConvertSearchResult(
                        requestRevision,
                        request,
                        resolvedTarget,
                        startNode.Value,
                        backendSubmission.ImmediateResult);
                    return PlatformPathQuerySubmission.Rejected(queryResult);
                }
            }
        }

        /// <summary>
        /// Commits a completed query only when it still belongs to the latest request, graph and backend.
        /// The caller chooses the gameplay-safe commit boundary.
        /// </summary>
        public bool TryCommitPathQueryResult(PlatformPathQueryResult queryResult)
        {
            if (queryResult == null ||
                graphGenerator == null ||
                !graphGenerator.IsGenerated ||
                graphGenerator.IsBuildInProgress ||
                graphGenerator.SearchSnapshot == null)
                return false;

            EnsureSearchBackend();
            if (queryResult.RequestRevision != latestSubmittedRequestRevision ||
                queryResult.GraphIdentity != graphGenerator.GraphIdentity ||
                queryResult.GraphRevision != graphGenerator.GraphRevision ||
                queryResult.BackendId != searchBackend.BackendId ||
                queryResult.BackendRevision != searchBackend.BackendRevision)
            {
                return false;
            }

            Platform2DPath committedPath = queryResult.PathResult.CompletionKind ==
                                           PlatformPathCompletionKind.Failed
                ? null
                : queryResult.PathResult.Path;
            CommitPathState(
                committedPath,
                queryResult.PathResult.FailureReason,
                mutateCurrentPath: true);
            return true;
        }

        public bool CancelPendingPathQuery()
        {
            PlatformPathSearchHandle handle = pendingSearchHandle;
            pendingSearchHandle = null;
            if (handle == null)
                return false;

            latestSubmittedRequestRevision = ++nextSearchRequestRevision;
            return handle.Cancel();
        }

        private void EnsureSearchBackend()
        {
            if (searchBackend == null)
                searchBackend = managedSearchBackend;
        }

        private static void DisposeSearchBackend(IPlatformPathSearchBackend backend)
        {
            if (backend is System.IDisposable disposable)
                disposable.Dispose();
        }

        private PlatformPathQueryResult CreatePathQueryResult(
            long requestRevision,
            PlatformPathResult pathResult,
            long expandedNodes = 0,
            long openSetPeak = 0)
        {
            PlatformSearchGraphSnapshot snapshot = graphGenerator != null
                ? graphGenerator.SearchSnapshot
                : null;
            return new PlatformPathQueryResult(
                requestRevision,
                snapshot?.GraphIdentity ?? 0,
                snapshot?.GraphRevision ?? 0,
                searchBackend?.BackendId ?? string.Empty,
                searchBackend?.BackendRevision ?? 0,
                pathResult,
                expandedNodes,
                openSetPeak);
        }
    }
}
