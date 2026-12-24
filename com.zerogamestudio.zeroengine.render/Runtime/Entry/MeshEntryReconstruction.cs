using System;
using System.Buffers;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Pool = UnityEngine.Pool;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Reveals live MeshRenderer or SkinnedMeshRenderer geometry with its original materials and vertex channels.
    /// In fast-reveal mode (overlay / shell entry VFX), skips triangle cell-cutting and per-frame CPU vertex uploads
    /// completely, switching directly to the authored mesh at the material's configured reveal threshold.
    /// </summary>
    public sealed class MeshEntryReconstruction : IDisposable
    {
        public const string ViewName = "ZeroEngine reconstituting mesh body";
        private const int MaximumCells = 2048;
        private const int MaximumVertices = 65532;
        private const int MaximumReusableCuts = 8;
        private const int MaximumPersistentTemplates = 16;
        private const int MaximumPersistentTemplateVertices = 262144;
        private const int MaximumPooledSurfacesPerTemplate = 8;
        private const MeshUpdateFlags FastMeshUpdateFlags =
            MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices |
            MeshUpdateFlags.DontResetBoneBounds;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public interface ICutAudit
        {
            bool TrySelect(Renderer renderer, out bool reuseColumns);
            void Record(Renderer renderer, bool reusedColumns, long elapsedTicks);
        }
        public static ICutAudit ActiveCutAudit { get; set; }
#endif

        private struct ColumnSlice
        {
            public int Count;
            public float MinY, MaxY;
        }

        private sealed class CutTemplate
        {
            public ulong Fingerprint;
            public int Layout;
            public Bounds CutBounds;
            public Vertex[] SourceVertices;
            public int[][] SourceIndices;
            public Vector3[] RestPositions;
            public Vector3[] CellCenters;
            public int[] CellVertexEnds;
            public Mesh TemplateMesh;
            public readonly Queue<(Mesh Mesh, int Vertices)> PooledSurfaces = new();
            public int TrackedVertices;
            public bool Evicted;

            public void DisposeAll()
            {
                Evicted = true;
                TrackedVertices = 0;
                while (PooledSurfaces.Count > 0) Release(PooledSurfaces.Dequeue().Mesh);
                Release(TemplateMesh);
                TemplateMesh = null;
            }
        }

        private static readonly ProfilerMarker CutTiming = new("ZeroEngine.Entry.MeshCut");
        private static readonly ProfilerMarker ReuseTiming = new("ZeroEngine.Entry.MeshCutReuse");
        private static readonly List<MeshEntryReconstruction> cutsThisFrame = new(MaximumReusableCuts);
        private static readonly List<CutTemplate> persistentTemplates = new(MaximumPersistentTemplates);
        private static int persistentTemplateVertices;
        private static int cutFrame = -1;
        private static bool persistentTemplateCacheEnabled = true;
        private static bool allowPersistentCacheInEditModeForTests;

        public static bool PersistentTemplateCacheEnabled
        {
            get => persistentTemplateCacheEnabled;
            set
            {
                if (persistentTemplateCacheEnabled == value) return;
                persistentTemplateCacheEnabled = value;
                if (!value) ClearPersistentTemplates();
            }
        }

        static MeshEntryReconstruction() => RegisterCacheEvictionHooks();

        private static void RegisterCacheEvictionHooks()
        {
            Application.lowMemory -= ClearPersistentTemplates;
            Application.lowMemory += ClearPersistentTemplates;
            SceneManager.sceneUnloaded -= HandleSceneUnloaded;
            SceneManager.sceneUnloaded += HandleSceneUnloaded;
        }

        private static void HandleSceneUnloaded(Scene scene) => ClearPersistentTemplates();

        public static void ClearPersistentCache() => ClearPersistentTemplates();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCuts()
        {
            allowPersistentCacheInEditModeForTests = false;
            persistentTemplateCacheEnabled = true;
            cutsThisFrame.Clear();
            cutFrame = -1;
            ClearPersistentTemplates();
            RegisterCacheEvictionHooks();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            ActiveCutAudit = null;
#endif
        }

        private static void EvictTemplateAt(int index)
        {
            var template = persistentTemplates[index];
            persistentTemplates.RemoveAt(index);
            persistentTemplateVertices = Mathf.Max(0, persistentTemplateVertices - template.TrackedVertices);
            template.DisposeAll();
        }

        private static void ClearPersistentTemplates()
        {
            for (int i = persistentTemplates.Count - 1; i >= 0; i--)
                persistentTemplates[i].DisposeAll();
            persistentTemplates.Clear();
            persistentTemplateVertices = 0;
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditorCutCleanup()
        {
            RegisterCacheEvictionHooks();
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ClearPersistentTemplates;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ClearPersistentTemplates;
            UnityEditor.EditorApplication.playModeStateChanged -= HandleCutPlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += HandleCutPlayModeChanged;
        }

        private static void HandleCutPlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state is UnityEditor.PlayModeStateChange.ExitingEditMode or UnityEditor.PlayModeStateChange.ExitingPlayMode)
                ClearPersistentTemplates();
        }
#endif

        private static bool UsePersistentTemplateCache
        {
            get
            {
                if (!Application.isPlaying && !allowPersistentCacheInEditModeForTests) return false;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (ActiveCutAudit != null) return false;
#endif
                return persistentTemplateCacheEnabled;
            }
        }

        private readonly Renderer source;
        private readonly MeshRenderer view;
        private readonly MeshFilter filter;
        private readonly bool prepareCellCutOnCapture;
        private Mesh surface;
        private CutTemplate ownedSurfaceTemplate;
        private readonly Mesh baked;
        private readonly MaterialPropertyBlock block = new();
        private readonly List<Vector3> sourcePositions = new(), sourceNormals = new();
        private readonly List<Vector4> sourceTangents = new();
        private readonly List<Color> sourceColors = new();
        private readonly List<Vector4>[] uv = new List<Vector4>[8];
        private readonly int[] uvChannels = new int[8];
        private int uvChannelCount;
        private readonly List<Vertex> sourceVertices = new(), previousVertices = new();
        private readonly List<Vector3> restPositions = new(), cellCenters = new();
        private NativeArray<Vector3> uploadPositions;
        private List<List<int>> previousIndices = new(), currentIndices = new();
        private readonly List<Material> observedMaterials = new();
        private readonly List<float> cellArrivals = new(), prefixMaxArrival = new(), suffixMinArrival = new();
        private Vector3[] boundsVertices = Array.Empty<Vector3>();
        private Matrix4x4 boundsTransform, arrivalTransform;
        private Bounds arrivalBounds;
        private Vector4 arrivalTiming;
        private float firstArrival, lastArrival;
        private int boundsRevision = -1, arrivalRevision = -1, arrivalStyle;
        private bool sweepInitialized;
        private float sweepLastProgress;
        private int sweepDoneCell, sweepStartedCell;
        private readonly List<int> cellVertexEnds = new();
        private readonly Vertex[] clipA = new Vertex[8], clipB = new Vertex[8];
        private Material[] materials = Array.Empty<Material>();
        private Mesh currentMesh;
        private Bounds bounds, worldBounds, cutBounds;
        private bool surfaceAtRest;
        private bool cellsPreparedForCurrentMesh;
        private bool hasNormals, hasTangents, hasColors, disposed;
        private int previousLayout = -1;

        public MeshRenderer Renderer => view;
        public int Revision { get; private set; }
        public Bounds WorldBounds => worldBounds;
        public bool BodySettled => filter && currentMesh && filter.sharedMesh == currentMesh;
        public int CellCount => cellCenters.Count;
        public int VisibleCells { get; private set; }

        private struct Vertex : IEquatable<Vertex>
        {
            public Vector3 Position, Normal;
            public Vector4 Tangent, Uv0, Uv1, Uv2, Uv3, Uv4, Uv5, Uv6, Uv7;
            public Color Color;

            public readonly Vector4 GetUv(int channel) => channel switch
            {
                0 => Uv0, 1 => Uv1, 2 => Uv2, 3 => Uv3, 4 => Uv4, 5 => Uv5, 6 => Uv6, _ => Uv7
            };

            public void SetUv(int channel, Vector4 value)
            {
                switch (channel)
                {
                    case 0: Uv0 = value; break; case 1: Uv1 = value; break;
                    case 2: Uv2 = value; break; case 3: Uv3 = value; break;
                    case 4: Uv4 = value; break; case 5: Uv5 = value; break;
                    case 6: Uv6 = value; break; default: Uv7 = value; break;
                }
            }

            public bool Equals(Vertex other) =>
                Position.Equals(other.Position) && Normal.Equals(other.Normal) && Tangent.Equals(other.Tangent) &&
                Color.Equals(other.Color) && Uv0.Equals(other.Uv0) && Uv1.Equals(other.Uv1) && Uv2.Equals(other.Uv2) &&
                Uv3.Equals(other.Uv3) && Uv4.Equals(other.Uv4) && Uv5.Equals(other.Uv5) && Uv6.Equals(other.Uv6) &&
                Uv7.Equals(other.Uv7);
        }

        private MeshEntryReconstruction(Renderer source, bool prepareCellCut)
        {
            this.source = source;
            prepareCellCutOnCapture = prepareCellCut;
            for (int i = 0; i < uv.Length; i++) uv[i] = new List<Vector4>();
            if (source is SkinnedMeshRenderer)
                baked = new Mesh { name = "ZeroEngine skin geometry", hideFlags = HideFlags.HideAndDontSave };
            var host = new GameObject(ViewName) { hideFlags = HideFlags.HideAndDontSave };
            filter = host.AddComponent<MeshFilter>();
            view = host.AddComponent<MeshRenderer>();
            view.enabled = false;
        }

        public static MeshEntryReconstruction TryCreate(Renderer source, bool prepareCellCut = true)
        {
            if (!source || source is not (MeshRenderer or SkinnedMeshRenderer)) return null;
            var result = new MeshEntryReconstruction(source, prepareCellCut);
            try
            {
                if (result.Capture()) return result;
                result.Dispose();
                return null;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        public bool Capture()
        {
            if (disposed || !source || !source.enabled || !source.gameObject.activeInHierarchy)
            {
                if (view) view.enabled = false;
                return false;
            }
            if (source is MeshRenderer meshRenderer && meshRenderer.additionalVertexStreams) return false;
            if (source is SkinnedMeshRenderer skinned)
            {
                if (!skinned.sharedMesh) return false;
                skinned.BakeMesh(baked);
                baked.RecalculateBounds();
                currentMesh = baked;
            }
            else
            {
                currentMesh = source.GetComponent<MeshFilter>()?.sharedMesh;
            }
            if (!currentMesh || currentMesh.vertexCount == 0) return false;

            bounds = currentMesh.bounds;
            cellsPreparedForCurrentMesh = false;

            if (prepareCellCutOnCapture)
            {
                if (!EnsureCellSurfaceBuilt()) return false;
            }
            else
            {
                if (currentMesh.isReadable) currentMesh.GetVertices(sourcePositions);
                else sourcePositions.Clear();
                Revision++;
            }

            SyncAppearance();
            return true;
        }

        private bool EnsureCellSurfaceBuilt()
        {
            if (cellsPreparedForCurrentMesh && surface) return true;
            if (!currentMesh || !currentMesh.isReadable || currentMesh.vertexCount == 0) return false;
            for (int i = 0; i < currentMesh.subMeshCount; i++)
                if (currentMesh.GetTopology(i) != MeshTopology.Triangles) return false;

            currentMesh.GetVertices(sourcePositions);
            currentMesh.GetNormals(sourceNormals);
            currentMesh.GetTangents(sourceTangents);
            currentMesh.GetColors(sourceColors);
            int count = sourcePositions.Count;
            hasNormals = sourceNormals.Count == count;
            hasTangents = sourceTangents.Count == count;
            hasColors = sourceColors.Count == count;
            int layout = (hasNormals ? 1 : 0) | (hasTangents ? 2 : 0) | (hasColors ? 4 : 0);

            uvChannelCount = 0;
            for (int channel = 0; channel < uv.Length; channel++)
            {
                if (!currentMesh.HasVertexAttribute(VertexAttribute.TexCoord0 + channel)) continue;
                layout |= 1 << (channel + 3);
                uv[channel].Clear();
                currentMesh.GetUVs(channel, uv[channel]);
                uvChannels[uvChannelCount++] = channel;
            }

            sourceVertices.Clear();
            for (int i = 0; i < count; i++)
            {
                var vertex = new Vertex
                {
                    Position = sourcePositions[i],
                    Normal = hasNormals ? sourceNormals[i] : default,
                    Tangent = hasTangents ? sourceTangents[i] : default,
                    Color = hasColors ? sourceColors[i] : Color.white
                };
                for (int u = 0; u < uvChannelCount; u++)
                {
                    int channel = uvChannels[u];
                    vertex.SetUv(channel, uv[channel][i]);
                }
                sourceVertices.Add(vertex);
            }

            bool changed = previousLayout != layout || previousVertices.Count != count || previousIndices.Count != currentMesh.subMeshCount;
            if (!changed)
                for (int i = 0; i < count; i++)
                    if (!sourceVertices[i].Equals(previousVertices[i])) { changed = true; break; }

            int parts = currentMesh.subMeshCount;
            while (currentIndices.Count < parts) currentIndices.Add(new List<int>());
            if (currentIndices.Count > parts) currentIndices.RemoveRange(parts, currentIndices.Count - parts);
            for (int submesh = 0; submesh < parts; submesh++)
            {
                var indices = currentIndices[submesh];
                currentMesh.GetTriangles(indices, submesh);
                if (changed) continue;
                var previous = previousIndices[submesh];
                if (indices.Count != previous.Count) { changed = true; continue; }
                for (int i = 0; i < indices.Count; i++)
                    if (indices[i] != previous[i]) { changed = true; break; }
            }

            bounds = currentMesh.bounds;
            if (changed || !surface)
            {
                if (cutFrame != Time.frameCount)
                {
                    cutsThisFrame.Clear();
                    cutFrame = Time.frameCount;
                }
                cutsThisFrame.Remove(this);
                bool usePersistent = UsePersistentTemplateCache;
                ulong fingerprint = usePersistent ? ComputeCutFingerprint(layout) : 0ul;
                bool reused = usePersistent && TryReusePersistentTemplate(layout, fingerprint);
                if (!reused) reused = TryReuseCut(layout);
                if (!reused)
                {
                    ReturnOrReleaseSurface();
                    if (!Build(currentIndices)) return false;
                    if (usePersistent) CachePersistentTemplate(layout, fingerprint);
                }

                previousVertices.Clear();
                previousVertices.AddRange(sourceVertices);
                (previousIndices, currentIndices) = (currentIndices, previousIndices);
                previousLayout = layout;
                cutBounds = bounds;
                Revision++;
                if (!reused && cutsThisFrame.Count < MaximumReusableCuts) cutsThisFrame.Add(this);
            }

            cellsPreparedForCurrentMesh = true;
            return true;
        }

        private void ReturnOrReleaseSurface()
        {
            if (!surface)
            {
                ownedSurfaceTemplate = null;
                return;
            }
            if (ownedSurfaceTemplate != null && !ownedSurfaceTemplate.Evicted &&
                ownedSurfaceTemplate.TemplateMesh && UsePersistentTemplateCache &&
                ownedSurfaceTemplate.PooledSurfaces.Count < MaximumPooledSurfacesPerTemplate)
            {
                int surfaceVertices = surface.vertexCount > 0
                    ? surface.vertexCount
                    : ownedSurfaceTemplate.RestPositions.Length;
                while (persistentTemplates.Count > 1 &&
                       persistentTemplateVertices + surfaceVertices > MaximumPersistentTemplateVertices)
                {
                    int victimIndex = ReferenceEquals(persistentTemplates[0], ownedSurfaceTemplate) ? 1 : 0;
                    EvictTemplateAt(victimIndex);
                }
                if (persistentTemplateVertices + surfaceVertices <= MaximumPersistentTemplateVertices)
                {
                    ownedSurfaceTemplate.PooledSurfaces.Enqueue((surface, surfaceVertices));
                    ownedSurfaceTemplate.TrackedVertices += surfaceVertices;
                    persistentTemplateVertices += surfaceVertices;
                    surface = null;
                    ownedSurfaceTemplate = null;
                    return;
                }
            }
            Release(surface);
            surface = null;
            ownedSurfaceTemplate = null;
        }

        private ulong ComputeCutFingerprint(int layout)
        {
            unchecked
            {
                ulong hash = 14695981039346656037ul;
                hash = (hash ^ (ulong)layout) * 1099511628211ul;
                hash = (hash ^ (ulong)sourceVertices.Count) * 1099511628211ul;
                hash = (hash ^ (ulong)currentIndices.Count) * 1099511628211ul;
                hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(bounds.center.x)) * 1099511628211ul;
                hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(bounds.center.y)) * 1099511628211ul;
                hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(bounds.size.x)) * 1099511628211ul;
                hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(bounds.size.y)) * 1099511628211ul;
                int step = Mathf.Max(1, sourceVertices.Count / 16);
                for (int i = 0; i < sourceVertices.Count; i += step)
                {
                    var v = sourceVertices[i];
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(v.Position.x)) * 1099511628211ul;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(v.Position.y)) * 1099511628211ul;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(v.Color.r)) * 1099511628211ul;
                    hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(v.Color.a)) * 1099511628211ul;
                }
                for (int part = 0; part < currentIndices.Count; part++)
                {
                    var indices = currentIndices[part];
                    hash = (hash ^ (ulong)indices.Count) * 1099511628211ul;
                    if (indices.Count > 0)
                        hash = (hash ^ (ulong)indices[0] ^ ((ulong)indices[indices.Count - 1] << 16)) * 1099511628211ul;
                }
                return hash;
            }
        }

        private bool TryReusePersistentTemplate(int layout, ulong fingerprint)
        {
            for (int i = persistentTemplates.Count - 1; i >= 0; i--)
            {
                var template = persistentTemplates[i];
                if (template.Evicted || !template.TemplateMesh)
                {
                    EvictTemplateAt(i);
                    continue;
                }
                if (template.Fingerprint != fingerprint || template.Layout != layout ||
                    !template.CutBounds.Equals(bounds) ||
                    template.SourceVertices.Length != sourceVertices.Count ||
                    template.SourceIndices.Length != currentIndices.Count)
                    continue;
                if (!MatchesTemplate(template)) continue;

                using var sample = ReuseTiming.Auto();
                if (i != persistentTemplates.Count - 1)
                {
                    persistentTemplates.RemoveAt(i);
                    persistentTemplates.Add(template);
                }

                Mesh copy = null;
                while (template.PooledSurfaces.Count > 0 && !copy)
                {
                    var pooled = template.PooledSurfaces.Dequeue();
                    template.TrackedVertices = Mathf.Max(0, template.TrackedVertices - pooled.Vertices);
                    persistentTemplateVertices = Mathf.Max(0, persistentTemplateVertices - pooled.Vertices);
                    copy = pooled.Mesh;
                }
                bool fromPool = copy != null;
                if (!fromPool) copy = CreateSurface(template.TemplateMesh);
                copy.bounds = bounds;

                ReturnOrReleaseSurface();
                surface = copy;
                ownedSurfaceTemplate = template.Evicted ? null : template;
                surfaceAtRest = !fromPool;
                sweepInitialized = false;

                restPositions.Clear();
                if (restPositions.Capacity < template.RestPositions.Length) restPositions.Capacity = template.RestPositions.Length;
                restPositions.AddRange(template.RestPositions);
                EnsureUploadPositions(template.RestPositions.Length);

                cellCenters.Clear();
                if (cellCenters.Capacity < template.CellCenters.Length) cellCenters.Capacity = template.CellCenters.Length;
                cellCenters.AddRange(template.CellCenters);

                cellVertexEnds.Clear();
                if (cellVertexEnds.Capacity < template.CellVertexEnds.Length) cellVertexEnds.Capacity = template.CellVertexEnds.Length;
                cellVertexEnds.AddRange(template.CellVertexEnds);

                return true;
            }
            return false;
        }

        private bool MatchesTemplate(CutTemplate template)
        {
            for (int i = 0; i < sourceVertices.Count; i++)
                if (!sourceVertices[i].Equals(template.SourceVertices[i])) return false;
            for (int part = 0; part < currentIndices.Count; part++)
            {
                var indices = currentIndices[part];
                var cached = template.SourceIndices[part];
                if (indices.Count != cached.Length) return false;
                for (int i = 0; i < indices.Count; i++)
                    if (indices[i] != cached[i]) return false;
            }
            return true;
        }

        private void CachePersistentTemplate(int layout, ulong fingerprint)
        {
            int templateVertices = restPositions.Count;
            if (!surface || templateVertices == 0 || templateVertices > MaximumPersistentTemplateVertices) return;

            while (persistentTemplates.Count > 0 &&
                   (persistentTemplates.Count >= MaximumPersistentTemplates ||
                    persistentTemplateVertices + templateVertices > MaximumPersistentTemplateVertices))
            {
                EvictTemplateAt(0);
            }

            var indicesCopy = new int[currentIndices.Count][];
            for (int i = 0; i < currentIndices.Count; i++) indicesCopy[i] = currentIndices[i].ToArray();

            var template = new CutTemplate
            {
                Fingerprint = fingerprint,
                Layout = layout,
                CutBounds = bounds,
                SourceVertices = sourceVertices.ToArray(),
                SourceIndices = indicesCopy,
                RestPositions = restPositions.ToArray(),
                CellCenters = cellCenters.ToArray(),
                CellVertexEnds = cellVertexEnds.ToArray(),
                TemplateMesh = CreateSurface(surface),
                TrackedVertices = templateVertices
            };
            template.TemplateMesh.bounds = bounds;
            persistentTemplates.Add(template);
            persistentTemplateVertices += templateVertices;
            ownedSurfaceTemplate = template;
        }

        private bool TryReuseCut(int layout)
        {
            for (int d = 0; d < cutsThisFrame.Count; d++)
            {
                var donor = cutsThisFrame[d];
                if (!donor.surface || donor.previousLayout != layout || !donor.cutBounds.Equals(bounds) ||
                    donor.previousVertices.Count != sourceVertices.Count ||
                    donor.previousIndices.Count != currentIndices.Count) continue;
                if (!MatchesCut(donor)) continue;

                using var sample = ReuseTiming.Auto();
                var copy = CreateSurface(donor.surface);
                restPositions.Clear();
                if (restPositions.Capacity < donor.restPositions.Count) restPositions.Capacity = donor.restPositions.Count;
                restPositions.AddRange(donor.restPositions);
                EnsureUploadPositions(restPositions.Count);
                if (!donor.surfaceAtRest)
                {
                    for (int i = 0; i < restPositions.Count; i++) uploadPositions[i] = restPositions[i];
                    copy.SetVertexBufferData(uploadPositions, 0, 0, restPositions.Count, 0, FastMeshUpdateFlags);
                }
                copy.bounds = bounds;
                ReturnOrReleaseSurface();
                surface = copy;
                ownedSurfaceTemplate = null;
                surfaceAtRest = true;
                sweepInitialized = false;
                cellCenters.Clear();
                cellCenters.AddRange(donor.cellCenters);
                cellVertexEnds.Clear();
                cellVertexEnds.AddRange(donor.cellVertexEnds);
                return true;
            }
            return false;
        }

        private bool MatchesCut(MeshEntryReconstruction donor)
        {
            for (int i = 0; i < sourceVertices.Count; i++)
                if (!sourceVertices[i].Equals(donor.previousVertices[i])) return false;
            for (int part = 0; part < currentIndices.Count; part++)
            {
                var indices = currentIndices[part];
                var previous = donor.previousIndices[part];
                if (indices.Count != previous.Count) return false;
                for (int i = 0; i < indices.Count; i++)
                    if (indices[i] != previous[i]) return false;
            }
            return true;
        }

        private static Mesh CreateSurface(Mesh original = null)
        {
            var mesh = original ? UnityEngine.Object.Instantiate(original) : new Mesh();
            mesh.name = ViewName;
            mesh.hideFlags = HideFlags.HideAndDontSave;
            mesh.MarkDynamic();
            return mesh;
        }

        private bool Build(List<List<int>> triangles)
        {
            using var sample = CutTiming.Auto();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var audit = ActiveCutAudit;
            if (audit != null && audit.TrySelect(source, out bool reuseColumns))
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                try { return BuildCells(triangles, reuseColumns); }
                finally { audit.Record(source, reuseColumns, System.Diagnostics.Stopwatch.GetTimestamp() - start); }
            }
#endif
            return BuildCells(triangles, true);
        }

        private bool BuildCells(List<List<int>> triangles, bool reuseColumns)
        {
            if (bounds.size.x <= 0.0001f || bounds.size.y <= 0.0001f) return false;

            float tile = 1f / 48f;
            while (Mathf.CeilToInt(bounds.size.x / tile) * (long)Mathf.CeilToInt(bounds.size.y / tile) > MaximumCells)
                tile *= 2f;
            int columns = Mathf.CeilToInt(bounds.size.x / tile);
            int rows = Mathf.CeilToInt(bounds.size.y / tile);

            using var rawRestLease = Pool.ListPool<Vector3>.Get(out var rawRestPositions);
            using var rawCenterLease = Pool.ListPool<Vector3>.Get(out var rawCellCenters);
            using var rawEndLease = Pool.ListPool<int>.Get(out var rawCellVertexEnds);
            using var normalLease = Pool.ListPool<Vector3>.Get(out var normals);
            using var tangentLease = Pool.ListPool<Vector4>.Get(out var tangents);
            using var colorLease = Pool.ListPool<Color>.Get(out var colors);
            var clippedUvs = new List<Vector4>[uv.Length];
            var output = new List<int>[triangles.Count];
            Vector3 meshMin = bounds.min;

            restPositions.Clear();
            cellCenters.Clear();
            cellVertexEnds.Clear();
            sweepInitialized = false;
            Vertex[] columnVertices = null;
            ColumnSlice[] columnSlices = null;
            try
            {
                if (reuseColumns && rows > 1 && columns > 0 && columns <= MaximumCells)
                {
                    columnVertices = ArrayPool<Vertex>.Shared.Rent(columns * clipA.Length);
                    columnSlices = ArrayPool<ColumnSlice>.Shared.Rent(columns);
                }
                for (int u = 0; u < uvChannelCount; u++)
                    clippedUvs[uvChannels[u]] = Pool.ListPool<Vector4>.Get();

                for (int submesh = 0; submesh < triangles.Count; submesh++)
                {
                    var result = output[submesh] = Pool.ListPool<int>.Get();
                    var input = triangles[submesh];
                    for (int i = 0; i < input.Count; i += 3)
                    {
                        var a = sourceVertices[input[i]];
                        var b = sourceVertices[input[i + 1]];
                        var c = sourceVertices[input[i + 2]];
                        var min = Vector3.Min(a.Position, Vector3.Min(b.Position, c.Position));
                        var max = Vector3.Max(a.Position, Vector3.Max(b.Position, c.Position));
                        int x0 = Mathf.Max(0, Mathf.FloorToInt((min.x - meshMin.x) / tile));
                        int x1 = Mathf.Min(columns - 1, Mathf.FloorToInt((max.x - meshMin.x) / tile));
                        int y0 = Mathf.Max(0, Mathf.FloorToInt((min.y - meshMin.y) / tile));
                        int y1 = Mathf.Min(rows - 1, Mathf.FloorToInt((max.y - meshMin.y) / tile));
                        bool cacheTriangle = columnSlices != null && y0 < y1;
                        if (cacheTriangle)
                        {
                            for (int x = x0; x <= x1; x++)
                            {
                                int count = ClipColumn(a, b, c, meshMin.x + x * tile, tile);
                                columnSlices[x - x0] = StoreColumn(columnVertices, (x - x0) * clipA.Length, count);
                            }
                        }
                        for (int y = y0; y <= y1; y++)
                        for (int x = x0; x <= x1; x++)
                        {
                            float bottom = meshMin.y + y * tile;
                            int count;
                            if (cacheTriangle)
                            {
                                var slice = columnSlices[x - x0];
                                if (slice.Count == 0 || slice.MaxY < bottom || slice.MinY > bottom + tile) continue;
                                count = Clip(columnVertices, slice.Count, clipB, 1, bottom, 1, (x - x0) * clipA.Length);
                            }
                            else
                            {
                                count = ClipColumn(a, b, c, meshMin.x + x * tile, tile);
                                count = Clip(clipA, count, clipB, 1, bottom, 1);
                            }
                            count = Clip(clipB, count, clipA, 1, bottom + tile, -1);
                            if (count < 3) continue;
                            if (rawRestPositions.Count + count > MaximumVertices) return false;

                            int first = rawRestPositions.Count;
                            Vector3 center = Vector3.zero;
                            for (int k = 0; k < count; k++)
                            {
                                ref var vertex = ref clipA[k];
                                center += vertex.Position;
                                rawRestPositions.Add(vertex.Position);
                                if (hasNormals) normals.Add(vertex.Normal);
                                if (hasTangents) tangents.Add(vertex.Tangent);
                                if (hasColors) colors.Add(vertex.Color);
                                for (int u = 0; u < uvChannelCount; u++)
                                {
                                    int channel = uvChannels[u];
                                    clippedUvs[channel].Add(vertex.GetUv(channel));
                                }
                            }
                            rawCellCenters.Add(center / count);
                            rawCellVertexEnds.Add(rawRestPositions.Count);
                            for (int k = 1; k < count - 1; k++)
                            {
                                result.Add(first);
                                result.Add(first + k);
                                result.Add(first + k + 1);
                            }
                        }
                    }
                }

                int vertexCount = rawRestPositions.Count;
                int cellCount = rawCellCenters.Count;
                if (vertexCount == 0 || cellCount == 0) return false;

                // Order vertex storage by canonical upright arrival while keeping original submesh triangle draw order intact.
                int[] cellOrder = ArrayPool<int>.Shared.Rent(cellCount);
                float[] cellSortKeys = ArrayPool<float>.Shared.Rent(cellCount);
                int[] vertexRemap = ArrayPool<int>.Shared.Rent(vertexCount);
                try
                {
                    float localBottom = bounds.min.y;
                    float localHeight = Mathf.Max(0.001f, bounds.size.y);
                    for (int c = 0; c < cellCount; c++)
                    {
                        Vector3 ctr = rawCellCenters[c];
                        float rowLocal = Mathf.Clamp01((ctr.y - localBottom) / localHeight);
                        float seed = Mathf.Repeat(Mathf.Sin(ctr.x * 127.1f + ctr.y * 311.7f) * 43758.5453f, 1f);
                        cellOrder[c] = c;
                        cellSortKeys[c] = rowLocal * 0.56f + seed * 0.06f;
                    }
                    Array.Sort(cellSortKeys, cellOrder, 0, cellCount);

                    if (restPositions.Capacity < vertexCount) restPositions.Capacity = vertexCount;
                    if (cellCenters.Capacity < cellCount) cellCenters.Capacity = cellCount;
                    if (cellVertexEnds.Capacity < cellCount) cellVertexEnds.Capacity = cellCount;
                    EnsureUploadPositions(vertexCount);

                    int floatsPerVertex = (hasNormals ? 3 : 0) + (hasTangents ? 4 : 0) + (hasColors ? 4 : 0) + uvChannelCount * 4;
                    NativeArray<float> staticFloats = floatsPerVertex > 0
                        ? new NativeArray<float>(vertexCount * floatsPerVertex, Allocator.Temp, NativeArrayOptions.UninitializedMemory)
                        : default;
                    try
                    {
                        int outV = 0;
                        int floatCursor = 0;
                        for (int sortedIdx = 0; sortedIdx < cellCount; sortedIdx++)
                        {
                            int srcCell = cellOrder[sortedIdx];
                            int srcStart = srcCell == 0 ? 0 : rawCellVertexEnds[srcCell - 1];
                            int srcEnd = rawCellVertexEnds[srcCell];
                            cellCenters.Add(rawCellCenters[srcCell]);
                            for (int srcV = srcStart; srcV < srcEnd; srcV++)
                            {
                                vertexRemap[srcV] = outV;
                                Vector3 pos = rawRestPositions[srcV];
                                restPositions.Add(pos);
                                uploadPositions[outV] = pos;
                                if (hasNormals)
                                {
                                    Vector3 n = normals[srcV];
                                    staticFloats[floatCursor++] = n.x;
                                    staticFloats[floatCursor++] = n.y;
                                    staticFloats[floatCursor++] = n.z;
                                }
                                if (hasTangents)
                                {
                                    Vector4 tg = tangents[srcV];
                                    staticFloats[floatCursor++] = tg.x;
                                    staticFloats[floatCursor++] = tg.y;
                                    staticFloats[floatCursor++] = tg.z;
                                    staticFloats[floatCursor++] = tg.w;
                                }
                                if (hasColors)
                                {
                                    Color col = colors[srcV];
                                    staticFloats[floatCursor++] = col.r;
                                    staticFloats[floatCursor++] = col.g;
                                    staticFloats[floatCursor++] = col.b;
                                    staticFloats[floatCursor++] = col.a;
                                }
                                for (int u = 0; u < uvChannelCount; u++)
                                {
                                    Vector4 sampleUv = clippedUvs[uvChannels[u]][srcV];
                                    staticFloats[floatCursor++] = sampleUv.x;
                                    staticFloats[floatCursor++] = sampleUv.y;
                                    staticFloats[floatCursor++] = sampleUv.z;
                                    staticFloats[floatCursor++] = sampleUv.w;
                                }
                                outV++;
                            }
                            cellVertexEnds.Add(outV);
                        }

                        for (int sub = 0; sub < output.Length; sub++)
                        {
                            var idxList = output[sub];
                            for (int k = 0; k < idxList.Count; k++)
                                idxList[k] = vertexRemap[idxList[k]];
                        }

                        if (!surface) surface = CreateSurface();
                        surface.Clear();
                        int descriptorCount = 1 + (hasNormals ? 1 : 0) + (hasTangents ? 1 : 0) + (hasColors ? 1 : 0) + uvChannelCount;
                        var descriptors = new NativeArray<VertexAttributeDescriptor>(descriptorCount, Allocator.Temp);
                        try
                        {
                            int d = 0;
                            descriptors[d++] = new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0);
                            if (hasNormals) descriptors[d++] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 1);
                            if (hasTangents) descriptors[d++] = new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 1);
                            if (hasColors) descriptors[d++] = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4, 1);
                            for (int u = 0; u < uvChannelCount; u++)
                                descriptors[d++] = new VertexAttributeDescriptor(
                                    (VertexAttribute)((int)VertexAttribute.TexCoord0 + uvChannels[u]),
                                    VertexAttributeFormat.Float32, 4, 1);

                            surface.SetVertexBufferParams(vertexCount, descriptors);
                        }
                        finally { descriptors.Dispose(); }

                        surface.SetVertexBufferData(uploadPositions, 0, 0, vertexCount, 0, FastMeshUpdateFlags);
                        if (floatsPerVertex > 0)
                        {
                            var staticBytes = staticFloats.Reinterpret<byte>(sizeof(float));
                            surface.SetVertexBufferData(staticBytes, 0, 0, staticBytes.Length, 1, FastMeshUpdateFlags);
                        }
                        surfaceAtRest = true;

                        surface.subMeshCount = output.Length;
                        for (int i = 0; i < output.Length; i++) surface.SetTriangles(output[i], i, false);
                        surface.bounds = bounds;
                        return true;
                    }
                    finally
                    {
                        if (staticFloats.IsCreated) staticFloats.Dispose();
                    }
                }
                finally
                {
                    ArrayPool<int>.Shared.Return(cellOrder);
                    ArrayPool<float>.Shared.Return(cellSortKeys);
                    ArrayPool<int>.Shared.Return(vertexRemap);
                }
            }
            finally
            {
                if (columnVertices != null) ArrayPool<Vertex>.Shared.Return(columnVertices);
                if (columnSlices != null) ArrayPool<ColumnSlice>.Shared.Return(columnSlices);
                foreach (var buffer in clippedUvs)
                    if (buffer != null) Pool.ListPool<Vector4>.Release(buffer);
                foreach (var buffer in output)
                    if (buffer != null) Pool.ListPool<int>.Release(buffer);
            }
        }

        private int ClipColumn(in Vertex a, in Vertex b, in Vertex c, float left, float tile)
        {
            clipA[0] = a;
            clipA[1] = b;
            clipA[2] = c;
            int count = Clip(clipA, 3, clipB, 0, left, 1);
            return Clip(clipB, count, clipA, 0, left + tile, -1);
        }

        private ColumnSlice StoreColumn(Vertex[] destination, int offset, int count)
        {
            if (count == 0) return default;
            var slice = new ColumnSlice { Count = count, MinY = clipA[0].Position.y, MaxY = clipA[0].Position.y };
            for (int i = 0; i < count; i++)
            {
                ref var point = ref clipA[i];
                destination[offset + i] = point;
                slice.MinY = Mathf.Min(slice.MinY, point.Position.y);
                slice.MaxY = Mathf.Max(slice.MaxY, point.Position.y);
            }
            return slice;
        }

        private Vertex Interpolate(in Vertex a, in Vertex b, float t)
        {
            var vertex = new Vertex
            {
                Position = Vector3.LerpUnclamped(a.Position, b.Position, t),
                Normal = hasNormals ? Vector3.LerpUnclamped(a.Normal, b.Normal, t) : default,
                Tangent = hasTangents ? Vector4.LerpUnclamped(a.Tangent, b.Tangent, t) : default,
                Color = hasColors ? Color.LerpUnclamped(a.Color, b.Color, t) : Color.white
            };
            for (int u = 0; u < uvChannelCount; u++)
            {
                int channel = uvChannels[u];
                vertex.SetUv(channel, Vector4.LerpUnclamped(a.GetUv(channel), b.GetUv(channel), t));
            }
            return vertex;
        }

        private int Clip(Vertex[] input, int count, Vertex[] output, int axis, float edge, float sign, int offset = 0)
        {
            if (count == 0) return 0;
            int written = 0;
            var previous = input[offset + count - 1];
            float oldDistance = (previous.Position[axis] - edge) * sign;
            for (int i = 0; i < count; i++)
            {
                ref var current = ref input[offset + i];
                float distance = (current.Position[axis] - edge) * sign;
                if ((distance >= 0f) != (oldDistance >= 0f))
                    output[written++] = Interpolate(previous, current, oldDistance / (oldDistance - distance));
                if (distance >= 0f) output[written++] = current;
                previous = current;
                oldDistance = distance;
            }
            return written;
        }

        private void SyncAppearance()
        {
            view.transform.SetParent(source.transform.parent, false);
            view.transform.localPosition = source.transform.localPosition;
            view.transform.localRotation = source.transform.localRotation;
            view.transform.localScale = source.transform.localScale;
            view.gameObject.layer = source.gameObject.layer;
            view.sortingLayerID = source.sortingLayerID;
            view.sortingOrder = source.sortingOrder;
            view.renderingLayerMask = source.renderingLayerMask;
            view.shadowCastingMode = source.shadowCastingMode;
            view.receiveShadows = source.receiveShadows;
            view.lightProbeUsage = source.lightProbeUsage;
            view.reflectionProbeUsage = source.reflectionProbeUsage;
            view.probeAnchor = source.probeAnchor;
            view.lightmapIndex = source.lightmapIndex;
            view.lightmapScaleOffset = source.lightmapScaleOffset;
            view.localBounds = source.localBounds;
#if UNITY_EDITOR
            if (source is MeshRenderer meshRenderer) view.receiveGI = meshRenderer.receiveGI;
#endif
            source.GetSharedMaterials(observedMaterials);
            bool changed = observedMaterials.Count != materials.Length;
            if (!changed)
                for (int i = 0; i < materials.Length; i++)
                    if (observedMaterials[i] != materials[i]) { changed = true; break; }
            if (changed)
            {
                materials = observedMaterials.ToArray();
                view.sharedMaterials = materials;
            }
            source.GetPropertyBlock(block);
            view.SetPropertyBlock(block);
            for (int i = 0; i < materials.Length; i++)
            {
                block.Clear();
                source.GetPropertyBlock(block, i);
                view.SetPropertyBlock(block, i);
            }

            var model = source.transform.localToWorldMatrix;
            if (boundsRevision == Revision && boundsTransform.Equals(model)) return;
            if (sourcePositions.Count > 0)
            {
                if (boundsVertices.Length != sourcePositions.Count) boundsVertices = new Vector3[sourcePositions.Count];
                sourcePositions.CopyTo(boundsVertices);
                worldBounds = GeometryUtility.CalculateBounds(boundsVertices, model);
            }
            else
            {
                var x = model.MultiplyVector(Vector3.right * bounds.extents.x);
                var y = model.MultiplyVector(Vector3.up * bounds.extents.y);
                var z = model.MultiplyVector(Vector3.forward * bounds.extents.z);
                var size = new Vector3(
                    Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                    Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                    Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 2f;
                worldBounds = new Bounds(model.MultiplyPoint3x4(bounds.center), size);
            }
            boundsTransform = model;
            boundsRevision = Revision;
        }

        private void EnsureUploadPositions(int vertexCount)
        {
            if (uploadPositions.IsCreated && uploadPositions.Length >= vertexCount) return;
            if (uploadPositions.IsCreated) uploadPositions.Dispose();
            uploadPositions = new NativeArray<Vector3>(Mathf.Max(1, vertexCount), Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        public void Apply(float progress, int style = 1, bool fastReveal = false, float revealAt = EntryPresentationShaderIds.DefaultOverlayRevealAt) =>
            Apply(progress, style, fastReveal, revealAt, EntryPresentationShaderIds.DefaultLegacyFlowTiming);

        public void Apply(float progress, int style, bool fastReveal, float revealAt, Vector4 flowTiming)
        {
            if (disposed || !source || !currentMesh || !view) return;
            bool visible = source.enabled && source.gameObject.activeInHierarchy;
            if (fastReveal)
            {
                float threshold = float.IsFinite(revealAt) ? Mathf.Clamp(revealAt, 0.05f, 0.95f) : EntryPresentationShaderIds.DefaultOverlayRevealAt;
                if (progress < threshold)
                {
                    view.enabled = false;
                    return;
                }
                filter.sharedMesh = currentMesh;
                view.enabled = visible;
                return;
            }

            if (progress >= 0.94f || !EnsureCellSurfaceBuilt())
            {
                filter.sharedMesh = currentMesh;
                view.enabled = visible;
                return;
            }

            UpdateCellArrivals(style, flowTiming);
            if (progress <= firstArrival)
            {
                view.enabled = false;
                filter.sharedMesh = surface;
                return;
            }
            view.enabled = visible;
            if (progress >= lastArrival)
            {
                filter.sharedMesh = currentMesh;
                return;
            }

            int cellCount = cellCenters.Count;
            int vertexCount = restPositions.Count;
            EnsureUploadPositions(vertexCount);

            int doneCell = FindFirstNotSettledCell(progress);
            if (doneCell >= cellCount)
            {
                filter.sharedMesh = currentMesh;
                return;
            }
            int startedCell = FindFirstNotStartedCell(progress);

            filter.sharedMesh = surface;
            if (!sweepInitialized)
            {
                int firstVertex = 0;
                bool settled = true;
                for (int cell = 0; cell < cellCount; cell++)
                {
                    Vector3 center = cellCenters[cell];
                    float arrival = cellArrivals[cell];
                    float landed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(arrival - 0.02f, arrival + 0.025f, progress));
                    settled &= landed >= 1f;
                    int endVertex = cellVertexEnds[cell];
                    for (int i = firstVertex; i < endVertex; i++)
                        uploadPositions[i] = Vector3.LerpUnclamped(center, restPositions[i], landed);
                    firstVertex = endVertex;
                }
                if (settled)
                {
                    filter.sharedMesh = currentMesh;
                    return;
                }
                surface.SetVertexBufferData(uploadPositions, 0, 0, vertexCount, 0, FastMeshUpdateFlags);
                surfaceAtRest = false;
                surface.bounds = bounds;
                sweepInitialized = true;
                sweepLastProgress = progress;
                sweepDoneCell = doneCell;
                sweepStartedCell = startedCell;
                return;
            }

            if (progress == sweepLastProgress) return;

            int dirtyStart = progress > sweepLastProgress ? sweepDoneCell : doneCell;
            int dirtyEnd = progress > sweepLastProgress ? startedCell : sweepStartedCell;
            dirtyStart = Mathf.Clamp(dirtyStart, 0, cellCount);
            dirtyEnd = Mathf.Clamp(dirtyEnd, 0, cellCount);

            if (dirtyStart < dirtyEnd)
            {
                int firstVertex = dirtyStart == 0 ? 0 : cellVertexEnds[dirtyStart - 1];
                int uploadStart = firstVertex;
                for (int cell = dirtyStart; cell < dirtyEnd; cell++)
                {
                    Vector3 center = cellCenters[cell];
                    float arrival = cellArrivals[cell];
                    float landed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(arrival - 0.02f, arrival + 0.025f, progress));
                    int endVertex = cellVertexEnds[cell];
                    for (int i = firstVertex; i < endVertex; i++)
                        uploadPositions[i] = Vector3.LerpUnclamped(center, restPositions[i], landed);
                    firstVertex = endVertex;
                }
                int uploadCount = firstVertex - uploadStart;
                if (uploadCount > 0)
                {
                    surface.SetVertexBufferData(uploadPositions, uploadStart, uploadStart, uploadCount, 0, FastMeshUpdateFlags);
                    surfaceAtRest = false;
                }
            }

            sweepLastProgress = progress;
            sweepDoneCell = doneCell;
            sweepStartedCell = startedCell;
        }

        private int FindFirstNotSettledCell(float progress)
        {
            int lo = 0, hi = prefixMaxArrival.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                float a = prefixMaxArrival[mid];
                if (Mathf.InverseLerp(a - 0.02f, a + 0.025f, progress) >= 1f) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private int FindFirstNotStartedCell(float progress)
        {
            int lo = 0, hi = suffixMinArrival.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                float a = suffixMinArrival[mid];
                if (Mathf.InverseLerp(a - 0.02f, a + 0.025f, progress) <= 0f) hi = mid;
                else lo = mid + 1;
            }
            return lo;
        }

        private void UpdateCellArrivals(int style, Vector4 flowTiming)
        {
            var model = source.transform.localToWorldMatrix;
            if (arrivalRevision == Revision && arrivalStyle == style && arrivalTiming.Equals(flowTiming) &&
                arrivalTransform.Equals(model) && arrivalBounds.Equals(worldBounds)) return;

            int count = cellCenters.Count;
            cellArrivals.Clear();
            if (cellArrivals.Capacity < count) cellArrivals.Capacity = count;
            prefixMaxArrival.Clear();
            if (prefixMaxArrival.Capacity < count) prefixMaxArrival.Capacity = count;
            suffixMinArrival.Clear();
            if (suffixMinArrival.Capacity < count) suffixMinArrival.Capacity = count;

            float bottom = worldBounds.min.y;
            float height = Mathf.Max(0.001f, worldBounds.size.y);
            firstArrival = float.PositiveInfinity;
            lastArrival = float.NegativeInfinity;
            float runningMax = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                var center = cellCenters[i];
                float row = Mathf.Clamp01((source.transform.TransformPoint(center).y - bottom) / height);
                float seed = Mathf.Repeat(Mathf.Sin(center.x * 127.1f + center.y * 311.7f) * 43758.5453f, 1f);
                float arrival = style == 2
                    ? 0.40f + Mathf.Floor(row * 7f) / 7f * 0.34f + Mathf.Repeat(seed * 15.31f + 0.17f, 1f) * 0.12f + seed * 0.06f
                    : flowTiming.x + row * flowTiming.y + seed * flowTiming.z;
                cellArrivals.Add(arrival);
                runningMax = Mathf.Max(runningMax, arrival);
                prefixMaxArrival.Add(runningMax);
                suffixMinArrival.Add(arrival);
                firstArrival = Mathf.Min(firstArrival, arrival - 0.02f);
                lastArrival = Mathf.Max(lastArrival, arrival + 0.025f);
            }
            float runningMin = float.PositiveInfinity;
            for (int i = count - 1; i >= 0; i--)
            {
                runningMin = Mathf.Min(runningMin, suffixMinArrival[i]);
                suffixMinArrival[i] = runningMin;
            }
            arrivalStyle = style;
            arrivalTiming = flowTiming;
            arrivalTransform = model;
            arrivalBounds = worldBounds;
            arrivalRevision = Revision;
            sweepInitialized = false;
        }

        public void Hide()
        {
            if (view) view.enabled = false;
        }

        /// <summary>
        /// Drives per-cell reveal using caller-provided world-space coverage and optional ceiling clamp callbacks,
        /// allowing consumer liquid/front animations without coupling this package to consumer types.
        /// </summary>
        public void ApplyCellFront(float phase, Func<Vector3, float> coverageAtWorldPoint, Func<float, float> ceilingYAtWorldX = null)
        {
            if (disposed || !source || !currentMesh || !view) return;
            view.enabled = source.enabled && source.gameObject.activeInHierarchy;
            if (phase >= 0.99f || coverageAtWorldPoint == null || !EnsureCellSurfaceBuilt())
            {
                filter.sharedMesh = currentMesh;
                VisibleCells = CellCount;
                return;
            }
            filter.sharedMesh = surface;
            EnsureUploadPositions(restPositions.Count);
            VisibleCells = 0;
            int firstVertex = 0;
            for (int cell = 0; cell < cellCenters.Count; cell++)
            {
                Vector3 center = cellCenters[cell];
                float fill = coverageAtWorldPoint(source.transform.TransformPoint(center));
                if (fill > 0f) VisibleCells++;
                int endVertex = cellVertexEnds[cell];
                for (int i = firstVertex; i < endVertex; i++)
                {
                    Vector3 point = Vector3.LerpUnclamped(center, restPositions[i], fill);
                    if (fill > 0f && ceilingYAtWorldX != null)
                    {
                        Vector3 world = source.transform.TransformPoint(point);
                        world.y = Mathf.Min(world.y, ceilingYAtWorldX(world.x));
                        point = source.transform.InverseTransformPoint(world);
                    }
                    uploadPositions[i] = point;
                }
                firstVertex = endVertex;
            }
            surface.SetVertexBufferData(uploadPositions, 0, 0, restPositions.Count, 0, FastMeshUpdateFlags);
            surfaceAtRest = false;
            sweepInitialized = false;
            surface.bounds = bounds;
        }

        public void ApplyCoverage(float coverage)
        {
            if (disposed || !source || !currentMesh || !view) return;
            coverage = Mathf.Clamp01(coverage);
            view.enabled = source.enabled && source.gameObject.activeInHierarchy;
            if (coverage >= 1f || !EnsureCellSurfaceBuilt())
            {
                filter.sharedMesh = currentMesh;
                VisibleCells = coverage > 0f ? CellCount : 0;
                return;
            }
            VisibleCells = coverage > 0f ? CellCount : 0;
            filter.sharedMesh = surface;
            EnsureUploadPositions(restPositions.Count);
            int firstVertex = 0;
            for (int cell = 0; cell < cellCenters.Count; cell++)
            {
                Vector3 center = cellCenters[cell];
                int endVertex = cellVertexEnds[cell];
                for (int i = firstVertex; i < endVertex; i++)
                    uploadPositions[i] = Vector3.LerpUnclamped(center, restPositions[i], coverage);
                firstVertex = endVertex;
            }
            surface.SetVertexBufferData(uploadPositions, 0, 0, restPositions.Count, 0, FastMeshUpdateFlags);
            surfaceAtRest = false;
            sweepInitialized = false;
            surface.bounds = bounds;
        }

        private static void Release(UnityEngine.Object value)
        {
            if (!value) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(value);
            else UnityEngine.Object.DestroyImmediate(value);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            cutsThisFrame.Remove(this);
            if (view)
            {
                view.enabled = false;
                view.gameObject.SetActive(false);
                Release(view.gameObject);
            }
            ReturnOrReleaseSurface();
            if (uploadPositions.IsCreated) uploadPositions.Dispose();
            Release(baked);
        }
    }
}
