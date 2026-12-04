// PlatformGraphGenerator.cs
// 平台图生成器
// 扫描场景中的平台碰撞体，生成用于寻路的节点网络

using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Tilemaps;
#if ODIN_INSPECTOR
using Sirenix.OdinInspector;
#endif

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>
    /// 平台图生成配置
    /// </summary>
    [System.Serializable]
    public class PlatformGraphConfig
    {
        [Header("扫描范围")]
        [Tooltip("扫描区域中心")]
        public Vector2 ScanCenter = Vector2.zero;

        [Tooltip("扫描区域尺寸")]
        public Vector2 ScanSize = new Vector2(100f, 50f);

        [Header("节点生成")]
        [Tooltip("平台表面节点间距")]
        public float NodeSpacing = 1.5f;

        [Tooltip("边缘节点内缩距离")]
        public float EdgeInset = 0.3f;

        [Tooltip("最小平台宽度（小于此值的平台只生成中心节点）")]
        public float MinPlatformWidth = 1f;

        [Header("密集节点模式")]
        [Tooltip("启用密集节点生成（用于更精确的寻路）")]
        public bool UseDenseNodes = false;

        [Tooltip("密集模式节点间距")]
        public float DenseNodeSpacing = 0.75f;

        [Header("空间索引")]
        [Tooltip("空间网格单元尺寸（用于加速节点查询）")]
        public float SpatialGridCellSize = 3f;

        [Header("层级配置")]
        [Tooltip("地面层")]
        public LayerMask GroundLayer;

        [Tooltip("单向平台层")]
        public LayerMask OneWayPlatformLayer;

        [Tooltip("障碍物层（用于碰撞检测）")]
        public LayerMask ObstacleLayer;

        [Header("角色参数")]
        [Tooltip("角色碰撞体半径")]
        public float CharacterRadius = 0.4f;

        [Tooltip("角色高度")]
        public float CharacterHeight = 1.8f;

        /// <summary>
        /// 所有平台层的组合
        /// </summary>
        public LayerMask AllPlatformLayers => GroundLayer | OneWayPlatformLayer;

        /// <summary>
        /// 获取实际使用的节点间距
        /// </summary>
        public float ActualNodeSpacing => UseDenseNodes ? DenseNodeSpacing : NodeSpacing;
    }

    /// <summary>
    /// 平台图生成器
    /// 扫描场景中的 Collider2D 并生成平台节点网络
    /// </summary>
    public partial class PlatformGraphGenerator : MonoBehaviour
    {
        private const int SearchCostPolicyRevision = PlatformPathSearchCostContext.CurrentPolicyRevision;
        private static long nextGraphIdentity;

        [SerializeField]
        private PlatformGraphConfig config = new PlatformGraphConfig();

        /// <summary>配置</summary>
        public PlatformGraphConfig Config => config;

        /// <summary>生成的节点列表</summary>
        public List<PlatformNodeData> Nodes { get; private set; } = new List<PlatformNodeData>();

        /// <summary>节点 ID 到索引的映射</summary>
        public Dictionary<int, int> NodeIdToIndex { get; private set; } = new Dictionary<int, int>();

        /// <summary>生成的链接列表</summary>
        public List<PlatformLinkData> Links { get; private set; } = new List<PlatformLinkData>();

        /// <summary>连续可站立平台段。一个 Collider 可以包含多个平台段。</summary>
        public List<PlatformSurfaceSegment> SurfaceSegments { get; private set; } = new List<PlatformSurfaceSegment>();

        /// <summary>邻接表：节点ID -> 出边链接列表（性能优化）</summary>
        public Dictionary<int, List<PlatformLinkData>> AdjacencyList { get; private set; } = new Dictionary<int, List<PlatformLinkData>>();

        /// <summary>是否已生成</summary>
        public bool IsGenerated { get; private set; }

        /// <summary>上次生成时间</summary>
        public float LastGenerateTime { get; private set; }

        /// <summary>空间索引</summary>
        public SpatialGrid2D SpatialGrid { get; private set; }

        /// <summary>当前生成器实例的运行时搜索图身份。</summary>
        public long GraphIdentity
        {
            get
            {
                EnsureGraphIdentity();
                return graphIdentity;
            }
        }

        /// <summary>最近一次成功提交的不可变搜索图修订号。</summary>
        public long GraphRevision => graphRevision;

        /// <summary>最近一次成功提交的不可变搜索快照。</summary>
        public PlatformSearchGraphSnapshot SearchSnapshot => committedSearchSnapshot;

        public bool IsBuildInProgress => buildInProgress;

        public bool HasCommittedSearchSnapshot => committedSearchSnapshot != null;

        private int nextNodeId = 0;
        private int nextSurfaceGroupId = 0;
        private long graphIdentity;
        private long graphRevision;
        private bool buildInProgress;
        private PlatformSearchGraphSnapshot committedSearchSnapshot;
        private PlatformLinkData[] committedLinkBindings = Array.Empty<PlatformLinkData>();
        private readonly Dictionary<int, PlatformSurfaceSegment> surfaceSegmentsById = new Dictionary<int, PlatformSurfaceSegment>();

        // 缓存所有边缘数据，用于全局转换节点生成
        private readonly List<(float left, float right, float y, Collider2D collider, bool isOneWay, int surfaceGroupId)> _allEdgesCache
            = new List<(float, float, float, Collider2D, bool, int)>();

        private const float HeightTransitionMinimumDifference = 0.5f;
        private const float HeightTransitionNodeDedupTolerance = 0.3f;
        private const float HeightTransitionNodeBucketSize = HeightTransitionNodeDedupTolerance;
        private const float HeightTransitionSafeLandingContactTolerance = 0.1f;
        private const float HeightTransitionIndexCoordinateEpsilon = 0.00001f;
        private const int HeightTransitionSurfaceSide = 0;
        private const int HeightTransitionLeftSide = 1;
        private const int HeightTransitionRightSide = 2;
        private const float SurfaceNodeDedupTolerance = 0.05f;
        private const float SurfaceNodeBucketSize = SurfaceNodeDedupTolerance;

        private int heightTransitionCandidateChecks;
        private int heightTransitionIntervalQueryCount;

        /// <summary>
        /// Number of interval hits examined by the most recent graph build.
        /// This is a deterministic performance seam; it is not a gameplay limit.
        /// </summary>
        public int HeightTransitionCandidateChecks => heightTransitionCandidateChecks;

        /// <summary>
        /// Number of X-point interval queries issued by the most recent graph build.
        /// </summary>
        public int HeightTransitionIntervalQueryCount => heightTransitionIntervalQueryCount;

        private readonly Dictionary<HeightTransitionNodeBucketKey, List<float>> _heightTransitionNodeBuckets
            = new Dictionary<HeightTransitionNodeBucketKey, List<float>>();
        private bool heightTransitionNodeBucketsBuilt;

        private readonly Dictionary<SurfaceNodeBucketKey, List<Vector2>> _surfaceNodeBuckets
            = new Dictionary<SurfaceNodeBucketKey, List<Vector2>>();
        private bool surfaceNodeBucketsBuilt;

        private readonly List<int> _heightTransitionCandidatesCache = new List<int>(32);

        private readonly struct SurfaceNodeBucketKey : IEquatable<SurfaceNodeBucketKey>
        {
            private readonly int surfaceGroupId;
            private readonly int xBucket;
            private readonly int yBucket;

            public SurfaceNodeBucketKey(int surfaceGroupId, int xBucket, int yBucket)
            {
                this.surfaceGroupId = surfaceGroupId;
                this.xBucket = xBucket;
                this.yBucket = yBucket;
            }

            public bool Equals(SurfaceNodeBucketKey other)
            {
                return surfaceGroupId == other.surfaceGroupId &&
                       xBucket == other.xBucket &&
                       yBucket == other.yBucket;
            }

            public override bool Equals(object obj)
            {
                return obj is SurfaceNodeBucketKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = surfaceGroupId;
                    hash = (hash * 397) ^ xBucket;
                    return (hash * 397) ^ yBucket;
                }
            }
        }

        private struct HeightTransitionEdge
        {
            public float Left;
            public float Right;
            public float Y;
            public Collider2D Collider;
            public bool IsOneWay;
            public int SurfaceGroupId;

            public HeightTransitionEdge(
                float left,
                float right,
                float y,
                Collider2D collider,
                bool isOneWay,
                int surfaceGroupId)
            {
                Left = left;
                Right = right;
                Y = y;
                Collider = collider;
                IsOneWay = isOneWay;
                SurfaceGroupId = surfaceGroupId;
            }
        }

        private readonly struct HeightTransitionNodeBucketKey : IEquatable<HeightTransitionNodeBucketKey>
        {
            private readonly int surfaceGroupId;
            private readonly int side;
            private readonly int xBucket;

            public HeightTransitionNodeBucketKey(int surfaceGroupId, int side, int xBucket)
            {
                this.surfaceGroupId = surfaceGroupId;
                this.side = side;
                this.xBucket = xBucket;
            }

            public bool Equals(HeightTransitionNodeBucketKey other)
            {
                return surfaceGroupId == other.surfaceGroupId &&
                       side == other.side &&
                       xBucket == other.xBucket;
            }

            public override bool Equals(object obj)
            {
                return obj is HeightTransitionNodeBucketKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = surfaceGroupId;
                    hash = (hash * 397) ^ side;
                    return (hash * 397) ^ xBucket;
                }
            }
        }

        /// <summary>
        /// Static X-coordinate interval index used while a Y sweep activates edges.
        /// Intervals are decomposed into a segment tree over all query coordinates,
        /// so a point query visits O(log m + matches) entries without scanning all
        /// active intervals.
        /// </summary>
        private sealed class HeightTransitionIntervalIndex
        {
            private readonly float[] queryCoordinates;
            private readonly List<int>[] segmentTree;

            public HeightTransitionIntervalIndex(List<float> queryPoints)
            {
                if (queryPoints == null || queryPoints.Count == 0)
                {
                    queryCoordinates = Array.Empty<float>();
                    segmentTree = Array.Empty<List<int>>();
                    return;
                }

                var sorted = new List<float>(queryPoints);
                sorted.Sort();
                var unique = new List<float>(sorted.Count);
                for (int i = 0; i < sorted.Count; i++)
                {
                    if (i == 0 || sorted[i] != sorted[i - 1])
                        unique.Add(sorted[i]);
                }

                queryCoordinates = unique.ToArray();
                segmentTree = new List<int>[queryCoordinates.Length * 4];
            }

            public void AddInterval(int edgeIndex, float left, float right)
            {
                if (queryCoordinates.Length == 0 ||
                    float.IsNaN(left) || float.IsNaN(right) ||
                    left >= right)
                {
                    return;
                }

                // The old transition tests use strict X bounds. Convert the
                // continuous interval to the query coordinates that satisfy
                // left < x < right.
                int first = UpperBound(queryCoordinates, left);
                int last = LowerBound(queryCoordinates, right) - 1;
                if (first > last)
                    return;

                AddRange(1, 0, queryCoordinates.Length - 1, first, last, edgeIndex);
            }

            public void Query(float x, List<int> results)
            {
                if (queryCoordinates.Length == 0 || results == null)
                    return;

                int index = FindCoordinate(x);
                if (index < 0)
                    return;

                QueryPoint(1, 0, queryCoordinates.Length - 1, index, results);
            }

            private void AddRange(
                int treeIndex,
                int rangeStart,
                int rangeEnd,
                int intervalStart,
                int intervalEnd,
                int edgeIndex)
            {
                if (intervalStart <= rangeStart && rangeEnd <= intervalEnd)
                {
                    List<int> entries = segmentTree[treeIndex];
                    if (entries == null)
                    {
                        entries = new List<int>();
                        segmentTree[treeIndex] = entries;
                    }

                    entries.Add(edgeIndex);
                    return;
                }

                int midpoint = rangeStart + ((rangeEnd - rangeStart) / 2);
                if (intervalStart <= midpoint)
                {
                    AddRange(
                        treeIndex * 2,
                        rangeStart,
                        midpoint,
                        intervalStart,
                        intervalEnd,
                        edgeIndex);
                }

                if (intervalEnd > midpoint)
                {
                    AddRange(
                        treeIndex * 2 + 1,
                        midpoint + 1,
                        rangeEnd,
                        intervalStart,
                        intervalEnd,
                        edgeIndex);
                }
            }

            private void QueryPoint(
                int treeIndex,
                int rangeStart,
                int rangeEnd,
                int queryIndex,
                List<int> results)
            {
                List<int> entries = segmentTree[treeIndex];
                if (entries != null)
                    results.AddRange(entries);

                if (rangeStart == rangeEnd)
                    return;

                int midpoint = rangeStart + ((rangeEnd - rangeStart) / 2);
                if (queryIndex <= midpoint)
                {
                    QueryPoint(treeIndex * 2, rangeStart, midpoint, queryIndex, results);
                }
                else
                {
                    QueryPoint(treeIndex * 2 + 1, midpoint + 1, rangeEnd, queryIndex, results);
                }
            }

            private int FindCoordinate(float value)
            {
                int index = LowerBound(queryCoordinates, value);
                if (index < queryCoordinates.Length && queryCoordinates[index] == value)
                    return index;

                if (index > 0 &&
                    Mathf.Abs(queryCoordinates[index - 1] - value) <= HeightTransitionIndexCoordinateEpsilon)
                {
                    return index - 1;
                }

                if (index < queryCoordinates.Length &&
                    Mathf.Abs(queryCoordinates[index] - value) <= HeightTransitionIndexCoordinateEpsilon)
                {
                    return index;
                }

                return -1;
            }

            private static int LowerBound(float[] values, float value)
            {
                int start = 0;
                int end = values.Length;
                while (start < end)
                {
                    int midpoint = start + ((end - start) / 2);
                    if (values[midpoint] < value)
                        start = midpoint + 1;
                    else
                        end = midpoint;
                }

                return start;
            }

            private static int UpperBound(float[] values, float value)
            {
                int start = 0;
                int end = values.Length;
                while (start < end)
                {
                    int midpoint = start + ((end - start) / 2);
                    if (values[midpoint] <= value)
                        start = midpoint + 1;
                    else
                        end = midpoint;
                }

                return start;
            }
        }

        // 复用 List 避免 GC
        private readonly List<Vector2> _pathPointsCache = new List<Vector2>(64);
        private readonly List<PlatformNodeData> _nodesInRangeCache = new List<PlatformNodeData>(32);

        /// <summary>
        /// 生成平台图
        /// </summary>
        public void GeneratePlatformGraph()
        {
            bool ownsTransaction = !buildInProgress;
            if (ownsTransaction)
                BeginBuild();

            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.GraphBuild))
            {
                try
                {
                    GeneratePlatformGraphCore();
                    if (ownsTransaction && !TryCommitBuild(out _, out string error))
                        throw new InvalidOperationException(error);
                }
                catch
                {
                    if (ownsTransaction && buildInProgress)
                        CancelBuild();
                    throw;
                }
                finally
                {
                    PlatformPathfindingDiagnostics.Add(
                        PlatformPathfindingCounterKind.GraphNodes,
                        Nodes.Count);
                    PlatformPathfindingDiagnostics.Add(
                        PlatformPathfindingCounterKind.GraphLinks,
                        Links.Count);
                }
            }
        }

        /// <summary>
        /// Reuses another compatible generator's platform scan and base walk topology.
        /// Profile-specific jump/fall/drop links are intentionally excluded and must be generated afterwards.
        /// </summary>
        public void GeneratePlatformGraphFromBase(PlatformGraphGenerator source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            if (!source.IsGenerated)
                throw new InvalidOperationException("The source platform graph has not been generated.");
            if (source.Config.GroundLayer.value != config.GroundLayer.value ||
                source.Config.OneWayPlatformLayer.value != config.OneWayPlatformLayer.value ||
                source.Config.ScanCenter != config.ScanCenter ||
                source.Config.ScanSize != config.ScanSize)
            {
                throw new InvalidOperationException(
                    "Base platform graphs can only be shared by profiles with the same scan and platform layers.");
            }

            bool ownsTransaction = !buildInProgress;
            if (ownsTransaction)
                BeginBuild();

            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.GraphBuild))
            {
                try
                {
                    CopyBaseGraphCore(source);
                    if (ownsTransaction && !TryCommitBuild(out _, out string error))
                        throw new InvalidOperationException(error);
                }
                catch
                {
                    if (ownsTransaction && buildInProgress)
                        CancelBuild();
                    throw;
                }
                finally
                {
                    PlatformPathfindingDiagnostics.Add(
                        PlatformPathfindingCounterKind.GraphNodes,
                        Nodes.Count);
                    PlatformPathfindingDiagnostics.Add(
                        PlatformPathfindingCounterKind.GraphLinks,
                        Links.Count);
                }
            }
        }

        /// <summary>
        /// Starts an atomic search-snapshot build. Mutable legacy collections remain available,
        /// while search backends continue to observe the previously committed snapshot.
        /// </summary>
        public void BeginBuild()
        {
            if (buildInProgress)
                throw new InvalidOperationException("A platform graph build transaction is already active.");

            EnsureGraphIdentity();
            buildInProgress = true;
        }

        /// <summary>
        /// Commits the current mutable graph as one immutable search snapshot and advances one revision.
        /// </summary>
        public bool TryCommitBuild(out PlatformSearchGraphSnapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;
            if (!buildInProgress)
            {
                error = "No platform graph build transaction is active.";
                return false;
            }

            if (!IsGenerated)
            {
                error = "The mutable platform graph has not completed generation.";
                return false;
            }

            BuildAdjacencyList();
            long nextRevision = graphRevision + 1;
            if (!PlatformSearchGraphSnapshot.TryCreate(
                    GraphIdentity,
                    nextRevision,
                    SearchCostPolicyRevision,
                    Nodes,
                    Links,
                    out snapshot,
                    out error))
            {
                return false;
            }

            committedLinkBindings = Links.ToArray();
            committedSearchSnapshot = snapshot;
            graphRevision = nextRevision;
            buildInProgress = false;
            return true;
        }

        public PlatformSearchGraphSnapshot CommitBuild()
        {
            if (!TryCommitBuild(out PlatformSearchGraphSnapshot snapshot, out string error))
                throw new InvalidOperationException(error);

            return snapshot;
        }

        /// <summary>
        /// Ends a failed build without publishing partially generated data to search backends.
        /// The legacy mutable collections are not rolled back.
        /// </summary>
        public void CancelBuild()
        {
            buildInProgress = false;
        }

        public bool TryGetCommittedLink(
            long expectedGraphRevision,
            int linkId,
            out PlatformLinkData link)
        {
            if (committedSearchSnapshot != null &&
                graphRevision == expectedGraphRevision &&
                (uint)linkId < (uint)committedLinkBindings.Length)
            {
                link = committedLinkBindings[linkId];
                return true;
            }

            link = default;
            return false;
        }
    }
}
