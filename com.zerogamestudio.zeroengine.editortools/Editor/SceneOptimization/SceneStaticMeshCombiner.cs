using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ZeroEngine.EditorTools.SceneOptimization
{
    /// <summary>
    /// Describes a combined or optimized static mesh batch created by <see cref="SceneStaticMeshCombiner"/>.
    /// </summary>
    public readonly struct SceneStaticMeshBatchInfo
    {
        public string GroupKey { get; }
        public string BucketTag { get; }
        public int SourceRendererCount { get; }
        public int SourceTriangles { get; }
        public int Lod1Triangles { get; }
        public int Lod2Triangles { get; }
        public bool HasShadowProxy { get; }
        public int ShadowProxyTriangles { get; }

        public SceneStaticMeshBatchInfo(
            string groupKey,
            string bucketTag,
            int sourceRendererCount,
            int sourceTriangles,
            int lod1Triangles,
            int lod2Triangles,
            bool hasShadowProxy,
            int shadowProxyTriangles)
        {
            GroupKey = groupKey ?? string.Empty;
            BucketTag = bucketTag ?? string.Empty;
            SourceRendererCount = sourceRendererCount;
            SourceTriangles = sourceTriangles;
            Lod1Triangles = lod1Triangles;
            Lod2Triangles = lod2Triangles;
            HasShadowProxy = hasShadowProxy;
            ShadowProxyTriangles = shadowProxyTriangles;
        }
    }

    /// <summary>
    /// Structured summary produced by <see cref="SceneStaticMeshCombiner"/>.
    /// </summary>
    public sealed class SceneStaticMeshCombineReport
    {
        public int SourceRendererCount { get; internal set; }
        public int ExcludedRendererCount { get; internal set; }
        public int CombinedSourceRendererCount { get; internal set; }
        public int CombinedBatchCount { get; internal set; }
        public int ClearedSourceMeshFilterCount { get; internal set; }
        public int FallbackRendererCount { get; internal set; }
        public int SkippedInvalidMeshCount { get; internal set; }
        public int SourceTriangles { get; internal set; }
        public int LodGroupCount { get; internal set; }
        public int Lod1Triangles { get; internal set; }
        public int Lod2Triangles { get; internal set; }
        public int ShadowProxyCount { get; internal set; }
        public int ShadowProxySourceTriangles { get; internal set; }
        public int ShadowProxyTriangles { get; internal set; }

        public void AccumulateFrom(SceneStaticMeshCombineReport other)
        {
            if (other == null)
                return;
            SourceRendererCount += other.SourceRendererCount;
            ExcludedRendererCount += other.ExcludedRendererCount;
            CombinedSourceRendererCount += other.CombinedSourceRendererCount;
            CombinedBatchCount += other.CombinedBatchCount;
            ClearedSourceMeshFilterCount += other.ClearedSourceMeshFilterCount;
            FallbackRendererCount += other.FallbackRendererCount;
            SkippedInvalidMeshCount += other.SkippedInvalidMeshCount;
            SourceTriangles += other.SourceTriangles;
            LodGroupCount += other.LodGroupCount;
            Lod1Triangles += other.Lod1Triangles;
            Lod2Triangles += other.Lod2Triangles;
            ShadowProxyCount += other.ShadowProxyCount;
            ShadowProxySourceTriangles += other.ShadowProxySourceTriangles;
            ShadowProxyTriangles += other.ShadowProxyTriangles;
        }

        public string ToSummaryString() =>
            $"sources={SourceRendererCount}, excluded={ExcludedRendererCount}, combined={CombinedSourceRendererCount}->{CombinedBatchCount}, " +
            $"clearedFilters={ClearedSourceMeshFilterCount}, fallback={FallbackRendererCount}, " +
            $"lodGroups={LodGroupCount} (tris {SourceTriangles}->L1:{Lod1Triangles}/L2:{Lod2Triangles}), " +
            $"shadowProxies={ShadowProxyCount} (tris {ShadowProxySourceTriangles}->{ShadowProxyTriangles})";
    }

    /// <summary>
    /// Project-agnostic configuration for <see cref="SceneStaticMeshCombiner"/>.
    /// </summary>
    public sealed class SceneStaticMeshCombineOptions
    {
        /// <summary>Spatial grid cell size (meters) for renderers without an explicit group key.</summary>
        public float SpatialCellSize { get; set; } = 40f;

        /// <summary>Maximum vertices per combined mesh chunk (default 60000 keeps 16-bit indices).</summary>
        public int MaxVerticesPerMesh { get; set; } = 60000;

        /// <summary>Minimum source renderers required before merging into a combined mesh.</summary>
        public int MinRenderersPerBatch { get; set; } = 2;

        /// <summary>Allow combining renderers with negative-determinant mirrored scale via winding flip.</summary>
        public bool AllowNegativeScale { get; set; } = true;

        /// <summary>Disable source MeshRenderers after combining while preserving Transforms and Colliders.</summary>
        public bool DisableSourceRenderers { get; set; } = true;

        /// <summary>
        /// When <c>true</c> alongside <see cref="DisableSourceRenderers"/>, clears <c>MeshFilter.sharedMesh</c>
        /// on combined pure-visual source GameObjects (no <see cref="MonoBehaviour"/> attached) so built bundles
        /// do not serialize duplicate unused source meshes. 100% lossless; Colliders remain untouched.
        /// </summary>
        public bool ClearSourceMeshFilters { get; set; } = true;

        /// <summary>
        /// Runs Unity's lossless <see cref="Mesh.Optimize"/> (vertex/index cache reordering) on generated
        /// combined, LOD, and shadow-proxy meshes for better GPU throughput and tighter bundle compression.
        /// </summary>
        public bool OptimizeGeneratedMeshes { get; set; } = true;

        /// <summary>Mark uncombined fallback renderers with <see cref="StaticEditorFlags.BatchingStatic"/>.</summary>
        public bool MarkFallbackRenderersBatchingStatic { get; set; } = true;

        /// <summary>
        /// When <c>true</c>, generates a <see cref="LODGroup"/> (LOD0 100%, LOD1 simplified, LOD2 simplified)
        /// for spatially-bucketed combined meshes above <see cref="MinTrianglesForLod"/>.
        /// </summary>
        public bool GenerateLodGroup { get; set; }

        /// <summary>
        /// When <c>true</c>, also attaches <see cref="LODGroup"/> to batches with a non-empty custom group key.
        /// Default <c>false</c> keeps foreground/interactive grouped batches permanently at LOD0.
        /// </summary>
        public bool ApplyLodGroupToGroupedBatches { get; set; }

        public float Lod0ScreenRelativeHeight { get; set; } = 0.14f;
        public float Lod1TriangleRatio { get; set; } = 0.42f;
        public float Lod1ScreenRelativeHeight { get; set; } = 0.045f;
        public float Lod2TriangleRatio { get; set; } = 0.16f;
        public float Lod2ScreenRelativeHeight { get; set; } = 0.001f;
        public int MinTrianglesForLod { get; set; } = 300;

        /// <summary>
        /// When <c>true</c>, moves shadow casting off high-detail visual meshes onto a simplified
        /// <see cref="ShadowCastingMode.ShadowsOnly"/> sibling mesh using the same material.
        /// </summary>
        public bool GenerateSimplifiedShadowProxy { get; set; }

        /// <summary>
        /// When <c>true</c> and <see cref="GenerateSimplifiedShadowProxy"/> is enabled, also creates
        /// simplified shadow proxies for uncombined fallback renderers with at least
        /// <see cref="MinTrianglesForSingletonShadowProxy"/> triangles.
        /// </summary>
        public bool GenerateShadowProxyForSingletons { get; set; }

        public float ShadowProxyTriangleRatio { get; set; } = 0.28f;
        public int MinTrianglesForShadowProxy { get; set; } = 200;
        public int MinTrianglesForSingletonShadowProxy { get; set; } = 600;
        public float ShadowProxyMaxRetainedRatio { get; set; } = 0.80f;

        /// <summary>Optional predicate returning <c>true</c> to exclude a renderer from processing.</summary>
        public Func<MeshRenderer, bool> ExcludePredicate { get; set; }

        /// <summary>
        /// Optional hook returning a non-empty group key to keep related renderers isolated from
        /// spatial buckets (for example, cutaway/occlusion groups). Return empty/null for spatial bucketing.
        /// </summary>
        public Func<MeshRenderer, string> GroupKeyResolver { get; set; }

        /// <summary>
        /// Optional hook returning an auxiliary bucket tag (for example, distinguishing small decor from large structures).
        /// </summary>
        public Func<MeshRenderer, string> BucketTagResolver { get; set; }

        /// <summary>Optional predicate controlling whether a renderer is eligible for simplified shadow-proxy splitting.</summary>
        public Func<MeshRenderer, bool> AllowShadowProxyPredicate { get; set; }

        /// <summary>Optional naming formatter receiving <c>(groupKey, bucketTag, sequenceIndex)</c>.</summary>
        public Func<string, string, int, string> CombinedObjectNameFormatter { get; set; }

        /// <summary>Optional callback invoked after each combined batch is created.</summary>
        public Action<GameObject, MeshRenderer, SceneStaticMeshBatchInfo> OnBatchCreated { get; set; }
    }

    /// <summary>
    /// Scene-agnostic build-time / authoring-time static mesh combiner with safe non-readable FBX readback,
    /// spatial bucketing, automatic LODGroup generation, and simplified <c>ShadowsOnly</c> shadow proxies.
    /// Designed for use inside <c>IProcessSceneWithReport</c> (Player and Addressables SBP builds) or
    /// Editor authoring pipelines without mutating source scene or model assets.
    /// </summary>
    public static class SceneStaticMeshCombiner
    {
        private readonly struct BucketKey : IEquatable<BucketKey>
        {
            public readonly string GroupKey;
            public readonly string BucketTag;
            public readonly int CellX;
            public readonly int CellZ;
            public readonly Material Material;
            public readonly ShadowCastingMode ShadowMode;
            public readonly bool ReceiveShadows;
            public readonly int Layer;
            public readonly uint RenderingLayerMask;
            public readonly bool AllowShadowProxy;

            public BucketKey(
                string groupKey,
                string bucketTag,
                int cellX,
                int cellZ,
                Material material,
                ShadowCastingMode shadowMode,
                bool receiveShadows,
                int layer,
                uint renderingLayerMask,
                bool allowShadowProxy)
            {
                GroupKey = groupKey ?? string.Empty;
                BucketTag = bucketTag ?? string.Empty;
                CellX = cellX;
                CellZ = cellZ;
                Material = material;
                ShadowMode = shadowMode;
                ReceiveShadows = receiveShadows;
                Layer = layer;
                RenderingLayerMask = renderingLayerMask;
                AllowShadowProxy = allowShadowProxy;
            }

            public bool Equals(BucketKey other) =>
                string.Equals(GroupKey, other.GroupKey, StringComparison.Ordinal)
                && string.Equals(BucketTag, other.BucketTag, StringComparison.Ordinal)
                && CellX == other.CellX
                && CellZ == other.CellZ
                && ReferenceEquals(Material, other.Material)
                && ShadowMode == other.ShadowMode
                && ReceiveShadows == other.ReceiveShadows
                && Layer == other.Layer
                && RenderingLayerMask == other.RenderingLayerMask
                && AllowShadowProxy == other.AllowShadowProxy;

            public override bool Equals(object obj) => obj is BucketKey other && Equals(other);

            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.Add(GroupKey, StringComparer.Ordinal);
                hash.Add(BucketTag, StringComparer.Ordinal);
                hash.Add(CellX);
                hash.Add(CellZ);
                hash.Add(Material != null ? RuntimeHelpers.GetHashCode(Material) : 0);
                hash.Add((int)ShadowMode);
                hash.Add(ReceiveShadows);
                hash.Add(Layer);
                hash.Add(RenderingLayerMask);
                hash.Add(AllowShadowProxy);
                return hash.ToHashCode();
            }
        }

        private readonly struct CombineEntry
        {
            public readonly MeshRenderer Renderer;
            public readonly Mesh SourceMesh;
            public readonly int VertexCount;

            public CombineEntry(MeshRenderer renderer, Mesh sourceMesh, int vertexCount)
            {
                Renderer = renderer;
                SourceMesh = sourceMesh;
                VertexCount = vertexCount;
            }
        }

        private sealed class CombineContext
        {
            public Transform OutputParent;
            public Matrix4x4 ParentWorldToLocal;
            public SceneStaticMeshCombineOptions Options;
            public SceneStaticMeshCombineReport Report;
            public int MaxVertices;
            public int MinPerBatch;
            public int BatchSequence;
            public readonly List<(MeshRenderer Renderer, bool AllowShadowProxy)> Fallbacks = new();
            public readonly Dictionary<Mesh, Mesh> ReadableCache = new();
            public readonly List<Mesh> TempClones = new();
        }

        /// <summary>
        /// Combines eligible <see cref="StaticEditorFlags.BatchingStatic"/> pure-visual <see cref="MeshRenderer"/>
        /// components across an entire <paramref name="scene"/> (grouped per active root GameObject), skipping any
        /// GameObject with attached <see cref="MonoBehaviour"/>, <see cref="Animator"/>, or <see cref="LODGroup"/>.
        /// Designed as a zero-config lossless build-time optimizer for any present or future scene.
        /// </summary>
        public static SceneStaticMeshCombineReport CombineStaticScene(Scene scene, SceneStaticMeshCombineOptions options = null)
        {
            var aggregate = new SceneStaticMeshCombineReport();
            if (!scene.IsValid())
                return aggregate;

            options ??= new SceneStaticMeshCombineOptions();
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                GameObject root = roots[i];
                if (root == null || !root.activeInHierarchy)
                    continue;

                List<MeshRenderer> candidates = CollectStaticSceneCandidates(root.transform);
                if (candidates.Count < Mathf.Max(2, options.MinRenderersPerBatch))
                    continue;

                SceneStaticMeshCombineReport part = CombineRenderers(root.transform, candidates, options);
                aggregate.AccumulateFrom(part);
            }

            return aggregate;
        }

        private static List<MeshRenderer> CollectStaticSceneCandidates(Transform root)
        {
            var candidates = new List<MeshRenderer>();
            foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!IsGenericStaticSceneCandidate(renderer))
                    continue;
                candidates.Add(renderer);
            }
            return candidates;
        }

        private static bool IsGenericStaticSceneCandidate(MeshRenderer renderer)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                return false;

            StaticEditorFlags flags = GameObjectUtility.GetStaticEditorFlags(renderer.gameObject);
            if ((flags & StaticEditorFlags.BatchingStatic) == 0)
                return false;

            if (renderer.GetComponent<MonoBehaviour>() != null)
                return false;
            if (renderer.GetComponentInParent<LODGroup>() != null)
                return false;

            return true;
        }

        /// <summary>
        /// Combines eligible static <see cref="MeshRenderer"/> components under <paramref name="root"/>
        /// and parents generated combined meshes under <paramref name="root"/>.
        /// </summary>
        public static SceneStaticMeshCombineReport CombineHierarchy(Transform root, SceneStaticMeshCombineOptions options = null)
        {
            if (root == null)
                throw new ArgumentNullException(nameof(root));

            return CombineRenderers(root, root.GetComponentsInChildren<MeshRenderer>(true), options);
        }

        /// <summary>
        /// Combines eligible static <see cref="MeshRenderer"/> components from <paramref name="renderers"/>
        /// and parents generated combined meshes under <paramref name="outputParent"/>.
        /// </summary>
        public static SceneStaticMeshCombineReport CombineRenderers(
            Transform outputParent,
            IEnumerable<MeshRenderer> renderers,
            SceneStaticMeshCombineOptions options = null)
        {
            if (outputParent == null)
                throw new ArgumentNullException(nameof(outputParent));
            if (renderers == null)
                throw new ArgumentNullException(nameof(renderers));

            options ??= new SceneStaticMeshCombineOptions();
            var ctx = new CombineContext
            {
                OutputParent = outputParent,
                ParentWorldToLocal = outputParent.worldToLocalMatrix,
                Options = options,
                Report = new SceneStaticMeshCombineReport(),
                MaxVertices = Mathf.Clamp(options.MaxVerticesPerMesh, 1024, 500000),
                MinPerBatch = Mathf.Max(2, options.MinRenderersPerBatch)
            };

            Dictionary<BucketKey, List<CombineEntry>> buckets = CollectBuckets(renderers, ctx);

            try
            {
                foreach (KeyValuePair<BucketKey, List<CombineEntry>> pair in buckets)
                    ProcessBucket(pair.Key, pair.Value, ctx);

                ProcessFallbacks(ctx);
            }
            finally
            {
                CleanupTempClones(ctx.TempClones);
            }

            return ctx.Report;
        }

        private static Dictionary<BucketKey, List<CombineEntry>> CollectBuckets(IEnumerable<MeshRenderer> renderers, CombineContext ctx)
        {
            float cellSize = Mathf.Max(1f, ctx.Options.SpatialCellSize);
            var buckets = new Dictionary<BucketKey, List<CombineEntry>>();
            var visited = new HashSet<MeshRenderer>();

            foreach (MeshRenderer renderer in renderers)
            {
                if (renderer == null || !visited.Add(renderer))
                    continue;
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                ctx.Report.SourceRendererCount++;

                if (ctx.Options.ExcludePredicate != null && ctx.Options.ExcludePredicate(renderer))
                {
                    ctx.Report.ExcludedRendererCount++;
                    continue;
                }

                bool allowShadowProxy = ctx.Options.AllowShadowProxyPredicate == null || ctx.Options.AllowShadowProxyPredicate(renderer);
                if (!TryBuildCombineEntry(renderer, ctx.Options.AllowNegativeScale, out CombineEntry entry))
                {
                    ctx.Report.SkippedInvalidMeshCount++;
                    ctx.Fallbacks.Add((renderer, allowShadowProxy));
                    continue;
                }

                BucketKey key = BuildBucketKey(renderer, cellSize, allowShadowProxy, ctx.Options);
                if (!buckets.TryGetValue(key, out List<CombineEntry> list))
                {
                    list = new List<CombineEntry>();
                    buckets.Add(key, list);
                }
                list.Add(entry);
            }

            return buckets;
        }

        private static BucketKey BuildBucketKey(MeshRenderer renderer, float cellSize, bool allowShadowProxy, SceneStaticMeshCombineOptions options)
        {
            string groupKey = options.GroupKeyResolver?.Invoke(renderer) ?? string.Empty;
            string bucketTag = options.BucketTagResolver?.Invoke(renderer) ?? string.Empty;
            int cellX = 0;
            int cellZ = 0;
            if (string.IsNullOrEmpty(groupKey))
            {
                Vector3 center = renderer.bounds.center;
                cellX = Mathf.FloorToInt(center.x / cellSize);
                cellZ = Mathf.FloorToInt(center.z / cellSize);
            }

            return new BucketKey(
                groupKey,
                bucketTag,
                cellX,
                cellZ,
                renderer.sharedMaterial,
                renderer.shadowCastingMode,
                renderer.receiveShadows,
                renderer.gameObject.layer,
                renderer.renderingLayerMask,
                allowShadowProxy);
        }

        private static void ProcessBucket(BucketKey key, List<CombineEntry> entries, CombineContext ctx)
        {
            if (entries.Count < ctx.MinPerBatch)
            {
                AddEntriesAsFallback(entries, 0, entries.Count, key.AllowShadowProxy, ctx);
                return;
            }

            int cursor = 0;
            while (cursor < entries.Count)
            {
                int chunkStart = cursor;
                int chunkVerts = 0;
                while (cursor < entries.Count)
                {
                    int nextVerts = entries[cursor].VertexCount;
                    if (cursor > chunkStart && chunkVerts + nextVerts > ctx.MaxVertices)
                        break;
                    chunkVerts += nextVerts;
                    cursor++;
                }

                int count = cursor - chunkStart;
                if (count < ctx.MinPerBatch || !TryCombineChunk(key, entries, chunkStart, count, chunkVerts, ctx))
                    AddEntriesAsFallback(entries, chunkStart, count, key.AllowShadowProxy, ctx);
            }
        }

        private static bool TryCombineChunk(BucketKey key, List<CombineEntry> entries, int start, int count, int chunkVerts, CombineContext ctx)
        {
            var instances = new CombineInstance[count];
            for (int i = 0; i < count; i++)
            {
                CombineEntry e = entries[start + i];
                // Unity's Mesh.CombineMeshes natively corrects triangle winding for negative-determinant transforms.
                Mesh readable = ResolveReadableMesh(e.SourceMesh, ctx.ReadableCache, ctx.TempClones);
                if (readable == null)
                    return false;

                instances[i] = new CombineInstance
                {
                    mesh = readable,
                    subMeshIndex = 0,
                    transform = ctx.ParentWorldToLocal * e.Renderer.transform.localToWorldMatrix
                };
            }

            string batchName = FormatBatchName(ctx.Options, key.GroupKey, key.BucketTag, ctx.BatchSequence++);
            var combinedMesh = new Mesh
            {
                name = batchName + "_Mesh",
                indexFormat = chunkVerts > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            combinedMesh.CombineMeshes(instances, mergeSubMeshes: true, useMatrices: true, hasLightmapData: false);
            if (ctx.Options.OptimizeGeneratedMeshes)
                combinedMesh.Optimize();
            combinedMesh.RecalculateBounds();
            if (combinedMesh.vertexCount <= 0)
            {
                Object.DestroyImmediate(combinedMesh);
                return false;
            }

            EmitCombinedBatch(key, entries, start, count, batchName, combinedMesh, ctx);
            return true;
        }

        private static void EmitCombinedBatch(
            BucketKey key,
            List<CombineEntry> entries,
            int start,
            int count,
            string batchName,
            Mesh combinedMesh,
            CombineContext ctx)
        {
            int sourceTriangles = CountTriangles(combinedMesh);
            ctx.Report.SourceTriangles += sourceTriangles;

            var batchGo = new GameObject(batchName);
            batchGo.transform.SetParent(ctx.OutputParent, false);
            batchGo.layer = key.Layer;

            batchGo.AddComponent<MeshFilter>().sharedMesh = combinedMesh;
            var mr = batchGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = key.Material;
            mr.shadowCastingMode = key.ShadowMode;
            mr.receiveShadows = key.ReceiveShadows;
            mr.renderingLayerMask = key.RenderingLayerMask;

            bool hasShadowProxy = TrySetupBatchShadowProxy(batchGo.transform, batchName, combinedMesh, key, sourceTriangles, mr, ctx, out int shadowProxyTris);
            TrySetupBatchLod(batchGo, mr, combinedMesh, key, hasShadowProxy, sourceTriangles, ctx, out int lod1Tris, out int lod2Tris);

            if (ctx.Options.DisableSourceRenderers)
            {
                DisableAndOptionallyClearSources(entries, start, count, ctx);
            }

            ctx.Report.CombinedSourceRendererCount += count;
            ctx.Report.CombinedBatchCount++;
            ctx.Options.OnBatchCreated?.Invoke(
                batchGo,
                mr,
                new SceneStaticMeshBatchInfo(key.GroupKey, key.BucketTag, count, sourceTriangles, lod1Tris, lod2Tris, hasShadowProxy, shadowProxyTris));
        }

        private static void DisableAndOptionallyClearSources(List<CombineEntry> entries, int start, int count, CombineContext ctx)
        {
            bool clearFilters = ctx.Options.ClearSourceMeshFilters;
            for (int i = 0; i < count; i++)
            {
                MeshRenderer sourceRenderer = entries[start + i].Renderer;
                sourceRenderer.enabled = false;
                if (!clearFilters || sourceRenderer.GetComponent<MonoBehaviour>() != null)
                    continue;

                MeshFilter mf = sourceRenderer.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    mf.sharedMesh = null;
                    ctx.Report.ClearedSourceMeshFilterCount++;
                }
            }
        }

        private static bool TrySetupBatchShadowProxy(
            Transform parent,
            string batchName,
            Mesh combinedMesh,
            BucketKey key,
            int sourceTriangles,
            MeshRenderer visualRenderer,
            CombineContext ctx,
            out int shadowProxyTris)
        {
            shadowProxyTris = 0;
            if (!ctx.Options.GenerateSimplifiedShadowProxy
                || !key.AllowShadowProxy
                || key.ShadowMode == ShadowCastingMode.Off
                || key.ShadowMode == ShadowCastingMode.ShadowsOnly
                || sourceTriangles < ctx.Options.MinTrianglesForShadowProxy)
            {
                return false;
            }

            if (!TryAttachShadowProxy(parent, batchName, combinedMesh, key.Material, key.Layer, key.RenderingLayerMask, sourceTriangles, ctx.Options, out shadowProxyTris))
                return false;

            visualRenderer.shadowCastingMode = ShadowCastingMode.Off;
            ctx.Report.ShadowProxyCount++;
            ctx.Report.ShadowProxySourceTriangles += sourceTriangles;
            ctx.Report.ShadowProxyTriangles += shadowProxyTris;
            return true;
        }

        private static void TrySetupBatchLod(
            GameObject batchGo,
            MeshRenderer lod0Renderer,
            Mesh combinedMesh,
            BucketKey key,
            bool hasShadowProxy,
            int sourceTriangles,
            CombineContext ctx,
            out int lod1Tris,
            out int lod2Tris)
        {
            lod1Tris = 0;
            lod2Tris = 0;
            bool allowLod = ctx.Options.GenerateLodGroup
                && (string.IsNullOrEmpty(key.GroupKey) || ctx.Options.ApplyLodGroupToGroupedBatches)
                && sourceTriangles >= ctx.Options.MinTrianglesForLod;
            if (!allowLod)
                return;

            ShadowCastingMode lodShadowMode = hasShadowProxy ? ShadowCastingMode.Off : key.ShadowMode;
            if (TryAttachLodGroup(batchGo, lod0Renderer, combinedMesh, key.Material, lodShadowMode, key.ReceiveShadows, key.Layer, key.RenderingLayerMask, sourceTriangles, ctx.Options, out lod1Tris, out lod2Tris))
            {
                ctx.Report.LodGroupCount++;
                ctx.Report.Lod1Triangles += lod1Tris;
                ctx.Report.Lod2Triangles += lod2Tris;
            }
        }

        private static void ProcessFallbacks(CombineContext ctx)
        {
            for (int i = 0; i < ctx.Fallbacks.Count; i++)
            {
                (MeshRenderer fallback, bool allowShadowProxy) = ctx.Fallbacks[i];
                if (fallback == null)
                    continue;

                if (ctx.Options.MarkFallbackRenderersBatchingStatic)
                {
                    StaticEditorFlags flags = GameObjectUtility.GetStaticEditorFlags(fallback.gameObject);
                    if ((flags & StaticEditorFlags.BatchingStatic) == 0)
                        GameObjectUtility.SetStaticEditorFlags(fallback.gameObject, flags | StaticEditorFlags.BatchingStatic);
                }

                if (allowShadowProxy)
                    TryAttachSingletonShadowProxy(fallback, ctx);

                ctx.Report.FallbackRendererCount++;
            }
        }

        private static void TryAttachSingletonShadowProxy(MeshRenderer fallback, CombineContext ctx)
        {
            if (!ctx.Options.GenerateSimplifiedShadowProxy
                || !ctx.Options.GenerateShadowProxyForSingletons
                || fallback.shadowCastingMode == ShadowCastingMode.Off
                || fallback.shadowCastingMode == ShadowCastingMode.ShadowsOnly
                || fallback.sharedMaterials == null
                || fallback.sharedMaterials.Length != 1
                || fallback.sharedMaterial == null)
            {
                return;
            }

            var mf = fallback.GetComponent<MeshFilter>();
            Mesh sourceMesh = mf != null ? mf.sharedMesh : null;
            if (sourceMesh == null || sourceMesh.subMeshCount != 1 || sourceMesh.GetTopology(0) != MeshTopology.Triangles)
                return;

            int tris = CountTriangles(sourceMesh);
            if (tris < ctx.Options.MinTrianglesForSingletonShadowProxy)
                return;

            if (TryAttachShadowProxy(
                    fallback.transform,
                    fallback.gameObject.name,
                    sourceMesh,
                    fallback.sharedMaterial,
                    fallback.gameObject.layer,
                    fallback.renderingLayerMask,
                    tris,
                    ctx.Options,
                    out int proxyTris))
            {
                fallback.shadowCastingMode = ShadowCastingMode.Off;
                ctx.Report.ShadowProxyCount++;
                ctx.Report.ShadowProxySourceTriangles += tris;
                ctx.Report.ShadowProxyTriangles += proxyTris;
            }
        }

        private static void AddEntriesAsFallback(List<CombineEntry> entries, int start, int count, bool allowShadowProxy, CombineContext ctx)
        {
            for (int i = 0; i < count; i++)
                ctx.Fallbacks.Add((entries[start + i].Renderer, allowShadowProxy));
        }

        private static void CleanupTempClones(List<Mesh> tempClones)
        {
            for (int i = 0; i < tempClones.Count; i++)
            {
                if (tempClones[i] != null)
                    Object.DestroyImmediate(tempClones[i]);
            }
        }

        private static bool TryAttachShadowProxy(
            Transform parent,
            string baseName,
            Mesh sourceMesh,
            Material material,
            int layer,
            uint renderingLayerMask,
            int sourceTriangles,
            SceneStaticMeshCombineOptions options,
            out int proxyTriangles)
        {
            proxyTriangles = 0;
            var simplifyOptions = new SceneMeshSimplifyOptions
            {
                PreserveVisualAttributes = false,
                MinOutputTriangles = 12,
                MaxIterations = 3,
                DeduplicateTriangles = true
            };

            Mesh proxyMesh = SceneMeshSimplifier.Simplify(sourceMesh, options.ShadowProxyTriangleRatio, simplifyOptions);
            if (proxyMesh == null)
                return false;

            int tris = CountTriangles(proxyMesh);
            if (tris <= 0 || tris >= sourceTriangles * Mathf.Clamp(options.ShadowProxyMaxRetainedRatio, 0.25f, 0.98f))
            {
                Object.DestroyImmediate(proxyMesh);
                return false;
            }

            if (options.OptimizeGeneratedMeshes)
                proxyMesh.Optimize();
            proxyMesh.name = baseName + "_ShadowProxyMesh";
            var proxyGo = new GameObject(baseName + "_ShadowProxy");
            proxyGo.transform.SetParent(parent, false);
            proxyGo.layer = layer;
            proxyGo.AddComponent<MeshFilter>().sharedMesh = proxyMesh;

            var mr = proxyGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            mr.receiveShadows = false;
            mr.renderingLayerMask = renderingLayerMask;

            proxyTriangles = tris;
            return true;
        }

        private static bool TryAttachLodGroup(
            GameObject batchGo,
            MeshRenderer lod0Renderer,
            Mesh lod0Mesh,
            Material material,
            ShadowCastingMode shadowMode,
            bool receiveShadows,
            int layer,
            uint renderingLayerMask,
            int sourceTriangles,
            SceneStaticMeshCombineOptions options,
            out int lod1Triangles,
            out int lod2Triangles)
        {
            lod1Triangles = 0;
            lod2Triangles = 0;

            var visualOpts = new SceneMeshSimplifyOptions
            {
                PreserveVisualAttributes = true,
                MinOutputTriangles = 16,
                MaxIterations = 3,
                DeduplicateTriangles = true
            };

            Mesh lod1Mesh = TrySimplifyChecked(lod0Mesh, options.Lod1TriangleRatio, visualOpts, sourceTriangles * 0.85f, out lod1Triangles);
            if (lod1Mesh == null)
                return false;

            Mesh lod2Mesh = sourceTriangles >= options.MinTrianglesForLod * 2
                ? TrySimplifyChecked(lod0Mesh, options.Lod2TriangleRatio, visualOpts, lod1Triangles * 0.80f, out lod2Triangles)
                : null;

            if (options.OptimizeGeneratedMeshes)
                lod1Mesh.Optimize();
            if (lod2Mesh != null && options.OptimizeGeneratedMeshes)
                lod2Mesh.Optimize();

            float h0 = Mathf.Clamp(options.Lod0ScreenRelativeHeight, 0.02f, 0.90f);
            float h1 = Mathf.Clamp(options.Lod1ScreenRelativeHeight, 0.005f, h0 - 0.005f);
            float h2 = Mathf.Clamp(options.Lod2ScreenRelativeHeight, 0.0005f, h1 - 0.001f);

            var lodList = new List<LOD>(3) { new(h0, new Renderer[] { lod0Renderer }) };
            MeshRenderer lod1Renderer = CreateLodChild(batchGo.transform, batchGo.name + "_LOD1", lod1Mesh, material, shadowMode, receiveShadows, layer, renderingLayerMask);

            if (lod2Mesh != null)
            {
                lodList.Add(new LOD(h1, new Renderer[] { lod1Renderer }));
                MeshRenderer lod2Renderer = CreateLodChild(batchGo.transform, batchGo.name + "_LOD2", lod2Mesh, material, shadowMode, receiveShadows, layer, renderingLayerMask);
                lodList.Add(new LOD(h2, new Renderer[] { lod2Renderer }));
            }
            else
            {
                lodList.Add(new LOD(h2, new Renderer[] { lod1Renderer }));
            }

            var lodGroup = batchGo.AddComponent<LODGroup>();
            lodGroup.SetLODs(lodList.ToArray());
            lodGroup.RecalculateBounds();
            return true;
        }

        private static Mesh TrySimplifyChecked(Mesh source, float ratio, SceneMeshSimplifyOptions options, float maxAllowedTriangles, out int triangles)
        {
            triangles = 0;
            Mesh simplified = SceneMeshSimplifier.Simplify(source, ratio, options);
            if (simplified == null)
                return null;

            int tris = CountTriangles(simplified);
            if (tris <= 0 || tris >= maxAllowedTriangles)
            {
                Object.DestroyImmediate(simplified);
                return null;
            }

            triangles = tris;
            return simplified;
        }

        private static MeshRenderer CreateLodChild(
            Transform parent,
            string name,
            Mesh mesh,
            Material material,
            ShadowCastingMode shadowMode,
            bool receiveShadows,
            int layer,
            uint renderingLayerMask)
        {
            mesh.name = name + "_Mesh";
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.layer = layer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = shadowMode;
            mr.receiveShadows = receiveShadows;
            mr.renderingLayerMask = renderingLayerMask;
            return mr;
        }

        private static Mesh ResolveReadableMesh(
            Mesh source,
            Dictionary<Mesh, Mesh> readableCache,
            List<Mesh> tempClones)
        {
            if (source == null)
                return null;
            if (source.isReadable)
                return source;

            if (readableCache.TryGetValue(source, out Mesh cached))
                return cached;

            Mesh clone = EditorMeshReadbackUtility.CreateReadableClone(source);
            readableCache[source] = clone;
            if (clone != null)
                tempClones.Add(clone);
            return clone;
        }

        private static bool TryBuildCombineEntry(MeshRenderer renderer, bool allowNegativeScale, out CombineEntry entry)
        {
            entry = default;
            if (renderer.sharedMaterials == null || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial == null)
                return false;
            if (renderer.GetComponent<Animator>() != null || renderer.GetComponentInParent<Animator>() != null)
                return false;

            var filter = renderer.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null || mesh.subMeshCount != 1 || mesh.vertexCount <= 0 || mesh.GetTopology(0) != MeshTopology.Triangles)
                return false;

            Vector3 lossy = renderer.transform.lossyScale;
            float det = lossy.x * lossy.y * lossy.z;
            if (Mathf.Abs(det) <= 1e-6f || (det < 0f && !allowNegativeScale))
                return false;

            entry = new CombineEntry(renderer, mesh, mesh.vertexCount);
            return true;
        }

        private static string FormatBatchName(SceneStaticMeshCombineOptions options, string groupKey, string bucketTag, int sequence)
        {
            if (options.CombinedObjectNameFormatter != null)
            {
                string custom = options.CombinedObjectNameFormatter(groupKey, bucketTag, sequence);
                if (!string.IsNullOrWhiteSpace(custom))
                    return custom;
            }

            if (!string.IsNullOrEmpty(groupKey))
                return $"Combined_Group_{groupKey}_{sequence}";
            if (!string.IsNullOrEmpty(bucketTag))
                return $"Combined_{bucketTag}_{sequence}";
            return $"Combined_Static_{sequence}";
        }

        private static int CountTriangles(Mesh mesh)
        {
            if (mesh == null || mesh.subMeshCount <= 0)
                return 0;

            int total = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) == MeshTopology.Triangles)
                    total += (int)(mesh.GetIndexCount(s) / 3u);
            }
            return total;
        }
    }
}
