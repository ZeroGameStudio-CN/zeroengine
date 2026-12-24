using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Optional host interface enabling pooled actors to retain prepared SpriteEntryFragments across spawns
    /// without coupling ZeroEngine.Render to gameplay components.
    /// </summary>
    public interface ISpriteEntryFragmentHost
    {
        SpriteEntryFragments RetainedEntryFragments { get; set; }
    }

    /// <summary>
    /// Hidden lifecycle bridge releasing retained fragment resources when a host GameObject is destroyed.
    /// Avoids third-party async/cancellation dependencies.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class SpriteEntryFragmentDestroyHook : MonoBehaviour
    {
        private Action onDestroyed;

        internal void Register(Action callback)
        {
            if (callback == null) return;
            onDestroyed -= callback;
            onDestroyed += callback;
        }

        internal void Unregister(Action callback)
        {
            if (callback == null) return;
            onDestroyed -= callback;
        }

        private void OnDestroy()
        {
            var handler = onDestroyed;
            onDestroyed = null;
            handler?.Invoke();
        }
    }

    /// <summary>
    /// One transient mesh of sprite pieces attached to an existing SpriteRenderer presentation.
    /// In fast-reveal mode (_EntryMode > 0), keeps the real authored SpriteRenderer hidden until the material's
    /// _BodyRevealAt threshold and reveals the original sprite directly with zero per-frame CPU geometry uploads
    /// and zero lighting/fog color mismatch.
    /// </summary>
    public sealed class SpriteEntryFragments : IDisposable
    {
        public const string ViewName = "ZeroEngine sprite entry fragments";
        public const string NativeBodyName = "ZeroEngine reconstituting sprite body";

        private const int FineTilePixels = 1;
        private const int CoarseTilePixels = 2;
        private const int MaximumCells = 2048;
        private const int MaximumVertices = 16384;
        private const int MaximumPreparedVertices = 65536;
        private const int MaximumCachedSprites = 16;
        private const int MaximumCachedVertices = 65536;

        private static readonly List<PreparedCells> preparedCache = new();
        private static int preparedVertices;
        private static readonly List<Geometry> geometryCache = new();
        private static int cachedVertices;
        private static readonly List<SpriteEntryFragments> preparedInstances = new();

        private static readonly ProfilerMarker FragmentCreateMarker = new("ZeroEngine.Entry.FragmentCreate");
        private static readonly ProfilerMarker FragmentSetupMarker = new("ZeroEngine.Entry.FragmentSetup");
        private static readonly ProfilerMarker MeshLookupMarker = new("ZeroEngine.Entry.MeshLookup");
        private static readonly ProfilerMarker MeshUploadMarker = new("ZeroEngine.Entry.MeshUpload");
        private static readonly ProfilerMarker LitSetupMarker = new("ZeroEngine.Entry.LitSetup");
        private static readonly ProfilerMarker NativeSetupMarker = new("ZeroEngine.Entry.NativeSetup");
        private static readonly ProfilerMarker ApplyMarker = new("ZeroEngine.Entry.Apply");
        private static readonly ProfilerMarker NativeUploadMarker = new("ZeroEngine.Entry.NativeUpload");

        public static bool NativeBodyWorkReductionEnabled { get; set; } = true;

        /// <summary>
        /// Optional predicate identifying legacy sprite body materials safe for compacted row-merged native geometry.
        /// Consumers with custom lit shaders can plug in their own check without hardcoding shader names in ZE.
        /// </summary>
        public static Func<Material, bool> MergeNativeRowsPredicate { get; set; } = DefaultMergeNativeRows;

        private static bool DefaultMergeNativeRows(Material material) =>
            material && material.shader &&
            material.shader.name == "Universal Render Pipeline/2D/Sprite-Unlit-Default";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetGeometryCache()
        {
            while (preparedInstances.Count > 0) preparedInstances[preparedInstances.Count - 1].ReleaseResources();
            foreach (var geometry in geometryCache) DiscardPrepared(geometry);
            preparedCache.Clear();
            preparedVertices = 0;
            geometryCache.Clear();
            cachedVertices = 0;
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditorGeometryCleanup()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ResetGeometryCache;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ResetGeometryCache;
            UnityEditor.EditorApplication.playModeStateChanged -= ClearEditorGeometry;
            UnityEditor.EditorApplication.playModeStateChanged += ClearEditorGeometry;
        }

        private static void ClearEditorGeometry(UnityEditor.PlayModeStateChange state)
        {
            if (state is UnityEditor.PlayModeStateChange.ExitingEditMode or UnityEditor.PlayModeStateChange.ExitingPlayMode)
                ResetGeometryCache();
        }
#endif

        private bool disposed;
        private bool resourcesReleased;
        private ISpriteEntryFragmentHost cacheOwner;
        private SpriteEntryFragmentDestroyHook destroyHook;
        private readonly Geometry geometry;
        private readonly Material styleMaterial;
        private readonly Material originalBodyMaterial;
        private readonly int reconstructionStyle;
        private readonly int entryMode;
        private readonly bool usesFastBodyReveal;
        private readonly bool flowCraft;
        private readonly Vector4 flowTiming;
        private readonly float bodyRevealAt;
        private readonly float settleAt;
        private float depthOffset;
        private readonly SpriteRenderer source;
        private readonly MeshRenderer renderer;
        private readonly Mesh mesh;
        private readonly MaterialPropertyBlock properties = new();
        private readonly MaterialPropertyBlock bodyProperties = new();
        private readonly LitCells litCells;
        private readonly PreparedCells sharedMeshOwner;
        private readonly SpriteRenderer nativeBody;
        private readonly Sprite nativeSprite;
        private readonly Sprite settledSprite;
        private readonly bool mergesNativeRows;

        public MeshRenderer FragmentRenderer => renderer;
        public SpriteRenderer NativeBodyRenderer => nativeBody;
        public bool UsesLitBody => litCells?.DrawsBody == true;
        public bool UsesFastBodyReveal => usesFastBodyReveal;
        public int EntryMode => entryMode;
        public float BodyRevealAt => bodyRevealAt;
        public float SettleAt => settleAt;

        public bool BodySettled(float progress) =>
            usesFastBodyReveal
                ? progress >= settleAt
                : UsesLitBody && progress >= litCells.LastLanding;

        private SpriteEntryFragments(SpriteRenderer source, Material material, Geometry geometry, Material originalBody)
        {
            using var profilerSample = FragmentSetupMarker.Auto();
            this.source = source;
            this.geometry = geometry;
            styleMaterial = material;
            originalBodyMaterial = originalBody;
            int style = EntryPresentationShaderIds.ReadTechStyle(material);
            reconstructionStyle = style;
            entryMode = EntryPresentationShaderIds.ReadEntryMode(material);
            usesFastBodyReveal = style == 1 && entryMode > EntryPresentationShaderIds.ModeLegacy;
            flowCraft = EntryPresentationShaderIds.UsesFlowCraft(material);
            flowTiming = EntryPresentationShaderIds.ReadFlowTiming(material);
            bodyRevealAt = EntryPresentationShaderIds.ReadBodyRevealAt(material);
            settleAt = EntryPresentationShaderIds.ReadSettleAt(material);

            PreparedCells prepared = style is 1 or 2 ? GetPreparedCells(geometry, source.sprite, style, originalBody, flowCraft, flowTiming) : null;
            bool needsNativeBody = prepared?.DrawsBody == true && !originalBody.HasProperty(EntryPresentationShaderIds.BodyMesh);
            bool sharesMesh = prepared != null && (needsNativeBody || !prepared.DrawsBody);
            var rentedMesh = mesh = sharesMesh
                ? prepared.RentNativeMesh()
                : prepared != null ? prepared.CreateMesh(false) : geometry.CreateMesh();
            if (sharesMesh) sharedMeshOwner = prepared;

            try
            {
                if (prepared != null) litCells = new LitCells(rentedMesh, prepared, needsNativeBody);
                else style = 0;

                var view = new GameObject(ViewName) { hideFlags = HideFlags.DontSave };
                view.transform.SetParent(source.transform, false);
                view.AddComponent<MeshFilter>().sharedMesh = rentedMesh;
                renderer = view.AddComponent<MeshRenderer>();

                if (UsesLitBody && !originalBody.HasProperty(EntryPresentationShaderIds.BodyMesh))
                {
                    settledSprite = source.sprite;
                    if (!usesFastBodyReveal)
                    {
                        var mergeCheck = MergeNativeRowsPredicate ?? DefaultMergeNativeRows;
                        mergesNativeRows = mergeCheck(originalBody);
                        nativeSprite = Object.Instantiate(source.sprite);
                        nativeSprite.name = NativeBodyName;
                        nativeSprite.hideFlags = HideFlags.DontSave;
                        litCells.InitializeNativeSprite(nativeSprite);
                    }

                    var bodyView = new GameObject(NativeBodyName) { hideFlags = HideFlags.DontSave };
                    bodyView.transform.SetParent(source.transform, false);
                    nativeBody = bodyView.AddComponent<SpriteRenderer>();
                    nativeBody.enabled = false;
                    nativeBody.sprite = usesFastBodyReveal ? settledSprite : nativeSprite;
                    nativeBody.sharedMaterial = originalBody;
                    if (rentedMesh.subMeshCount != 1) rentedMesh.subMeshCount = 1;
                }

                if (UsesLitBody && !nativeBody) renderer.sharedMaterials = new[] { material, originalBody };
                else renderer.sharedMaterial = material;

                RefreshRendererBindings();
                properties.SetTexture(EntryPresentationShaderIds.MainTex, source.sprite.texture);
                properties.SetFloat(EntryPresentationShaderIds.ChunkMode, 1f);
                properties.SetFloat(EntryPresentationShaderIds.TechStyle, style);
                BindSpriteCoordinates(source.sprite, style == 0);
                if (prepared != null) properties.SetVector(EntryPresentationShaderIds.BodyRect, prepared.OpaqueBodyRect);
            }
            catch
            {
                ReleaseResources();
                throw;
            }
        }

        private void RefreshRendererBindings()
        {
            renderer.gameObject.layer = source.gameObject.layer;
            if (nativeBody) nativeBody.gameObject.layer = source.gameObject.layer;
            renderer.sortingLayerID = source.sortingLayerID;
            renderer.sortingOrder = usesFastBodyReveal ? source.sortingOrder + 1 : source.sortingOrder;
            renderer.renderingLayerMask = source.renderingLayerMask;
            renderer.shadowCastingMode = UsesLitBody ? source.shadowCastingMode : ShadowCastingMode.Off;
            renderer.receiveShadows = UsesLitBody && source.receiveShadows;
            renderer.lightProbeUsage = source.lightProbeUsage;
            renderer.reflectionProbeUsage = source.reflectionProbeUsage;
            renderer.probeAnchor = source.probeAnchor;
            ApplyDepthOffset();
        }

        public void SetDepthOffset(float worldZOffset)
        {
            depthOffset = worldZOffset;
            ApplyDepthOffset();
        }

        private void ApplyDepthOffset()
        {
            if (!renderer) return;
            if (!usesFastBodyReveal)
            {
                renderer.transform.localPosition = Vector3.zero;
                return;
            }
            float worldDeltaZ = Mathf.Min(-0.01f, depthOffset);
            float parentZ = source ? source.transform.lossyScale.z : 1f;
            renderer.transform.localPosition = new Vector3(0f, 0f,
                Mathf.Abs(parentZ) > 0.0001f ? worldDeltaZ / parentZ : worldDeltaZ);
        }

        private void BindSpriteCoordinates(Sprite sprite, bool needsContourBasis)
        {
            float unit = 1f / sprite.pixelsPerUnit;
            Vector2 min = -sprite.pivot * unit;
            Vector2 max = min + sprite.rect.size * unit;
            properties.SetVector(EntryPresentationShaderIds.SpriteRect, new Vector4(min.x, min.y, max.x, max.y));
            properties.SetFloat(EntryPresentationShaderIds.PixelUnit, unit);
            if (!needsContourBasis) return;

            var vertices = sprite.vertices;
            var uv = sprite.uv;
            var triangles = sprite.triangles;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                Vector2 ab = vertices[b] - vertices[a];
                Vector2 ac = vertices[c] - vertices[a];
                float determinant = ab.x * ac.y - ab.y * ac.x;
                if (Mathf.Abs(determinant) < 0.000001f) continue;
                Vector2 ub = uv[b] - uv[a];
                Vector2 uc = uv[c] - uv[a];
                Vector2 x = (ub * ac.y - uc * ab.y) / determinant;
                Vector2 y = (uc * ab.x - ub * ac.x) / determinant;
                properties.SetVector(EntryPresentationShaderIds.UvBasis, new Vector4(x.x, x.y, y.x, y.y));
                break;
            }
        }

        public static void Prewarm(SpriteRenderer source, Material material)
        {
            if (!source || !source.sprite || !source.sprite.texture || source.drawMode != SpriteDrawMode.Simple ||
                !EntryPresentationShaderIds.SupportsFragments(material)) return;
            var geometry = GetGeometry(source.sprite);
            if (geometry == null) return;
            int style = EntryPresentationShaderIds.ReadTechStyle(material);
            if (style is not (1 or 2)) return;
            bool prewarmFlowCraft = EntryPresentationShaderIds.UsesFlowCraft(material);
            Vector4 prewarmFlowTiming = EntryPresentationShaderIds.ReadFlowTiming(material);
            var prepared = GetPreparedCells(geometry, source.sprite, style, source.sharedMaterial, prewarmFlowCraft, prewarmFlowTiming);
            if (prepared.DrawsBody && !EntryPresentationShaderIds.UsesFastBodyReveal(material) &&
                !source.sharedMaterial.HasProperty(EntryPresentationShaderIds.BodyMesh))
            {
                var rented = prepared.RentNativeMesh();
                try
                {
                    rented.UploadMeshData(false);
                    prepared.NativeUpload(prepared.FirstLanding, compact: false);
                    prepared.CompactNativeLayout(prepared.FirstLanding, mergeRows: true);
                }
                finally { prepared.ReleaseNativeMesh(); }
            }
        }

        public static SpriteEntryFragments TryCreate(SpriteRenderer source, Material material, Material originalBody = null, ISpriteEntryFragmentHost cacheHost = null)
        {
            using var profilerSample = FragmentCreateMarker.Auto();
            if (preparedInstances.Count > 0) PruneDestroyedPrepared();
            if (!source || !material) return null;
            Sprite sprite = source.sprite;
            if (!sprite || !sprite.texture || source.drawMode != SpriteDrawMode.Simple) return null;
            var geometry = GetGeometry(sprite, allowSharedLayout: !originalBody);
            if (geometry == null) return null;

            var cached = cacheHost?.RetainedEntryFragments;
            if (cached != null && cached.disposed)
            {
                if (cached.Matches(source, material, originalBody, geometry))
                {
                    cached.RefreshRendererBindings();
                    cached.disposed = false;
                    return cached;
                }
                cached.ReleaseResources();
                var replacement = new SpriteEntryFragments(source, material, geometry, originalBody);
                if (replacement.nativeBody) replacement.RetainFor(cacheHost);
                return replacement;
            }
            return new SpriteEntryFragments(source, material, geometry, originalBody);
        }

        public static bool PrepareInstance(SpriteRenderer source, Material material, ISpriteEntryFragmentHost cacheHost)
        {
            if (preparedInstances.Count > 0) PruneDestroyedPrepared();
            if (cacheHost == null || !source || source.gameObject.activeInHierarchy ||
                !source.gameObject.scene.IsValid() || !source.sprite || !source.sprite.texture ||
                source.drawMode != SpriteDrawMode.Simple ||
                !EntryPresentationShaderIds.SupportsFragments(material) ||
                !source.sharedMaterial || source.sharedMaterial.HasProperty(EntryPresentationShaderIds.BodyMesh))
                return false;

            int style = EntryPresentationShaderIds.ReadTechStyle(material);
            if (style is not (1 or 2)) return false;
            var geometry = GetGeometry(source.sprite);
            if (geometry == null) return false;

            var cached = cacheHost.RetainedEntryFragments;
            if (cached != null)
            {
                if (!cached.disposed || cached.Matches(source, material, source.sharedMaterial, geometry)) return false;
                cached.ReleaseResources();
            }

            var view = new SpriteEntryFragments(source, material, geometry, source.sharedMaterial);
            view.RetainFor(cacheHost);
            view.Dispose();
            return true;
        }

        private bool Matches(SpriteRenderer target, Material material, Material body, Geometry shape) =>
            !resourcesReleased && source == target && geometry == shape && styleMaterial == material &&
            originalBodyMaterial == body && renderer && nativeBody && settledSprite == target.sprite &&
            (!nativeSprite || nativeSprite.texture == target.sprite.texture) &&
            reconstructionStyle == EntryPresentationShaderIds.ReadTechStyle(material) &&
            entryMode == EntryPresentationShaderIds.ReadEntryMode(material) &&
            flowCraft == EntryPresentationShaderIds.UsesFlowCraft(material) &&
            flowTiming.Equals(EntryPresentationShaderIds.ReadFlowTiming(material)) &&
            Mathf.Approximately(bodyRevealAt, EntryPresentationShaderIds.ReadBodyRevealAt(material)) &&
            Mathf.Approximately(settleAt, EntryPresentationShaderIds.ReadSettleAt(material)) &&
            body && !body.HasProperty(EntryPresentationShaderIds.BodyMesh);

        private void RetainFor(ISpriteEntryFragmentHost owner)
        {
            cacheOwner = owner;
            owner.RetainedEntryFragments = this;
            preparedInstances.Add(this);
            try
            {
                if (!source.TryGetComponent(out destroyHook))
                {
                    destroyHook = source.gameObject.AddComponent<SpriteEntryFragmentDestroyHook>();
                    destroyHook.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
                }
                destroyHook.Register(ReleaseResources);
            }
            catch
            {
                ReleaseResources();
                throw;
            }
        }

        public bool IsInactiveOwnedRenderer(Renderer candidate) =>
            !resourcesReleased && disposed && (ReferenceEquals(candidate, renderer) || ReferenceEquals(candidate, nativeBody));

        public void Apply(float progress, VisualPalette palette = default)
        {
            using var profilerSample = ApplyMarker.Auto();
            if (resourcesReleased || !renderer) return;
            renderer.enabled = source && source.enabled && !source.forceRenderingOff;
            if (nativeBody) nativeBody.enabled = renderer.enabled;
            if (!renderer.enabled) return;

            ApplyDepthOffset();
            renderer.transform.localScale = new Vector3(source.flipX ? -1f : 1f, source.flipY ? -1f : 1f, 1f);
            properties.SetColor(EntryPresentationShaderIds.Tint, source.color);
            properties.SetFloat(EntryPresentationShaderIds.Progress, progress);
            var scale = source.transform.lossyScale;
            properties.SetFloat(EntryPresentationShaderIds.WorldScale, Mathf.Max(0.0001f, Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y))));
            palette.Apply(properties);
            renderer.SetPropertyBlock(properties);

            if (UsesLitBody)
            {
                if (!usesFastBodyReveal) litCells.Apply(progress, source.color);
                source.GetPropertyBlock(bodyProperties);
                bodyProperties.SetTexture(EntryPresentationShaderIds.MainTex, source.sprite.texture);
                bodyProperties.SetFloat(EntryPresentationShaderIds.Fade, 1f);
                bodyProperties.SetFloat(EntryPresentationShaderIds.ChunkMode, 0f);
                bodyProperties.SetFloat(EntryPresentationShaderIds.BodyMesh, nativeBody ? 0f : 1f);
                bodyProperties.SetFloat(EntryPresentationShaderIds.TechStyle, 0f);

                if (nativeBody)
                {
                    if (usesFastBodyReveal)
                    {
                        // Fast zero-CPU-upload path: reveal the authored sprite directly underneath the impact flash.
                        nativeBody.enabled = renderer.enabled && progress >= bodyRevealAt;
                        nativeBody.sprite = settledSprite;
                    }
                    else
                    {
                        bool compact = NativeBodyWorkReductionEnabled && mergesNativeRows;
                        nativeBody.enabled = renderer.enabled && (!compact || progress > litCells.FirstLanding);
                        bool settled = compact && progress >= litCells.LastLanding;
                        nativeBody.sprite = settled ? settledSprite : nativeSprite;
                        if (!settled) litCells.ApplyNativeGeometry(nativeSprite, compact, mergesNativeRows);
                    }

                    nativeBody.color = source.color;
                    nativeBody.flipX = source.flipX;
                    nativeBody.flipY = source.flipY;
                    nativeBody.maskInteraction = source.maskInteraction;
                    nativeBody.spriteSortPoint = source.spriteSortPoint;
                    nativeBody.sortingLayerID = source.sortingLayerID;
                    nativeBody.sortingOrder = source.sortingOrder;
                    nativeBody.renderingLayerMask = source.renderingLayerMask;
                    nativeBody.shadowCastingMode = source.shadowCastingMode;
                    nativeBody.receiveShadows = source.receiveShadows;
                    nativeBody.lightProbeUsage = source.lightProbeUsage;
                    nativeBody.reflectionProbeUsage = source.reflectionProbeUsage;
                    nativeBody.probeAnchor = source.probeAnchor;
                    nativeBody.SetPropertyBlock(bodyProperties);
                }
                else
                {
                    bodyProperties.SetColor(EntryPresentationShaderIds.RendererColor, Color.white);
                    bodyProperties.SetVector(EntryPresentationShaderIds.Flip, new Vector4(1f, 1f, 0f, 0f));
                    renderer.SetPropertyBlock(bodyProperties, 1);
                }
            }
        }

        private readonly struct PreparedKey : IEquatable<PreparedKey>
        {
            internal readonly int Style;
            internal readonly bool DrawsBody;
            internal readonly bool FlowCraft;
            internal readonly Vector4 FlowTiming;

            internal PreparedKey(int style, bool drawsBody, bool flowCraft, Vector4 flowTiming)
            {
                Style = style;
                DrawsBody = drawsBody;
                FlowCraft = flowCraft;
                FlowTiming = flowTiming;
            }

            public bool Equals(PreparedKey other) =>
                Style == other.Style && DrawsBody == other.DrawsBody &&
                FlowCraft == other.FlowCraft && FlowTiming.Equals(other.FlowTiming);

            public override bool Equals(object obj) => obj is PreparedKey other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(Style, DrawsBody, FlowCraft, FlowTiming);
        }

        private sealed class PreparedCells
        {
            internal readonly Geometry Owner;
            internal readonly PreparedKey Key;
            internal readonly bool DrawsBody;
            internal readonly Vector3[] Targets, Positions, Centers, Normals;
            internal readonly Vector4[] Tangents;
            internal readonly float[] Arrivals;
            internal readonly int[] GroupStarts, GroupEnds, SortedGroupOrder, Indices, BodyIndices;
            internal readonly float[] SortedGroupArrivals;
            internal readonly Color[] Colors;
            internal readonly List<Vector2> Samples, Contours, Corners;
            internal readonly List<Vector4> Paths, Cells, Timing;
            internal readonly Vector2[] NativeUvs;
            internal readonly Vector3[] NativeNormals;
            internal readonly Vector4[] NativeTangents;
            internal readonly ushort[] NativeIndices;
            internal readonly ushort[] SortedNativeIndices;
            internal readonly float[] SortedTriArrivals, SortedTriRowY;
            internal readonly int[] MinTriIndexAfterRow;
            internal readonly Vector3[] NativeInitialPositions;
            internal readonly float FirstLanding, LastLanding;
            internal readonly Vector4 OpaqueBodyRect;
            private Mesh nativeMesh;
            private int nativeUsers;
            private bool cacheOwned = true;
            private NativeArray<ushort> visibleNativeIndices, compactNativeIndices;
            private int[] nativeRemap;
            internal int[] CompactNativeSources;
            internal NativeArray<Vector2> CompactNativeUvs;
            internal NativeArray<Vector3> CompactNativeNormals;
            internal NativeArray<Vector4> CompactNativeTangents;
            internal int CompactNativeVertexCount;
            private int compactIndexCount = -1, compactMergedRow = -2;
            private float visibleNativePhase = float.NaN;
            private int visibleNativeCount;
            private bool visibleMergesRows;
            private readonly float[] mergedRowCenters = Array.Empty<float>(), mergedRowArrivals = Array.Empty<float>();
            private readonly ushort[][] mergedRowIndices = Array.Empty<ushort[]>();
            private readonly int maximumMergedIndices;
            internal int MergedRow { get; private set; } = -1;
            private Vector3[] nativePose;
            private float nativePosePhase = float.NaN;
            private NativeArray<Vector3> nativeUploadPositions;
            private float nativeUploadPhase = float.NaN;
            private bool nativeUploadCompact;
            private uint compactRevision, nativeUploadRevision;

            internal PreparedCells(Geometry geometry, Sprite sprite, int style, bool drawsBody, bool flowCraft, Vector4 flowTiming, PreparedKey key)
            {
                Owner = geometry;
                Key = key;
                DrawsBody = drawsBody;
                Targets = geometry.Points.ToArray();
                int count = Targets.Length;
                Positions = new Vector3[count * (drawsBody ? 2 : 1)];
                Centers = new Vector3[count];
                Arrivals = new float[count];
                Colors = new Color[Positions.Length];
                Array.Fill(Colors, Color.white);
                Array.Copy(Targets, Positions, count);
                Cells = new List<Vector4>(geometry.Pieces);

                float unit = 1f / sprite.pixelsPerUnit;
                float tile = TilePixels(sprite.rect.size) * unit;
                float bottom = -sprite.pivot.y * unit;
                float height = sprite.rect.height * unit;
                Timing = new List<Vector4>(Positions.Length);
                Corners = new List<Vector2>(Positions.Length);

                float first = float.PositiveInfinity, last = float.NegativeInfinity;
                float bodyMinX = float.PositiveInfinity, bodyMinY = float.PositiveInfinity;
                float bodyMaxX = float.NegativeInfinity, bodyMaxY = float.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    var cell = Cells[i];
                    var pt = Targets[i];
                    if (pt.x < bodyMinX) bodyMinX = pt.x;
                    if (pt.y < bodyMinY) bodyMinY = pt.y;
                    if (pt.x > bodyMaxX) bodyMaxX = pt.x;
                    if (pt.y > bodyMaxY) bodyMaxY = pt.y;
                    float row = Mathf.Clamp01((cell.y - bottom) / height);
                    float seed = cell.w;
                    float secondary = Mathf.Repeat(seed * 15.31f + 0.17f, 1f);
                    float arrival = style == 1
                        ? EntryPresentationShaderIds.ComputeFlowArrival(row, seed, flowTiming)
                        : 0.40f + Mathf.Floor(row * 7f) / 7f * 0.34f + secondary * 0.12f + seed * 0.06f;
                    float launch = style == 1
                        ? EntryPresentationShaderIds.ComputeFlowLaunch(arrival, row, seed, secondary, flowCraft, flowTiming)
                        : 0.015f + secondary * 0.12f;
                    Centers[i] = new Vector3(cell.x, cell.y);
                    Arrivals[i] = arrival;
                    if (drawsBody) Positions[i + count] = Centers[i];
                    first = Mathf.Min(first, arrival - 0.02f);
                    last = Mathf.Max(last, arrival + 0.025f);
                    Timing.Add(new Vector4(arrival, launch, secondary, row));
                    Corners.Add(((Vector2)Targets[i] - (Vector2)Centers[i]) / tile + Vector2.one * 0.5f);
                }

                FirstLanding = first;
                LastLanding = last;
                Vector2 fallbackMin = -sprite.pivot * unit;
                Vector2 fallbackMax = fallbackMin + sprite.rect.size * unit;
                OpaqueBodyRect = bodyMaxX > bodyMinX && bodyMaxY > bodyMinY
                    ? new Vector4(bodyMinX, bodyMinY, bodyMaxX, bodyMaxY)
                    : new Vector4(fallbackMin.x, fallbackMin.y, fallbackMax.x, fallbackMax.y);

                var groupStarts = new List<int>();
                var groups = new List<int>();
                for (int start = 0; start < count;)
                {
                    int end = start + 1;
                    while (end < count && Centers[end].Equals(Centers[start]) && Arrivals[end].Equals(Arrivals[start])) end++;
                    groupStarts.Add(start);
                    groups.Add(end);
                    start = end;
                }
                GroupStarts = groupStarts.ToArray();
                GroupEnds = groups.ToArray();
                SortedGroupOrder = new int[GroupEnds.Length];
                SortedGroupArrivals = new float[GroupEnds.Length];
                for (int g = 0; g < GroupEnds.Length; g++)
                {
                    SortedGroupOrder[g] = g;
                    SortedGroupArrivals[g] = Arrivals[GroupStarts[g]];
                }
                Array.Sort(SortedGroupArrivals, SortedGroupOrder);

                Indices = geometry.Indices.ToArray();
                BodyIndices = new int[Indices.Length];
                NativeIndices = new ushort[Indices.Length];
                for (int i = 0; i < Indices.Length; i++)
                {
                    BodyIndices[i] = Indices[i] + count;
                    NativeIndices[i] = checked((ushort)Indices[i]);
                }

                int triCount = NativeIndices.Length / 3;
                var triOrder = new int[triCount];
                SortedTriArrivals = new float[triCount];
                for (int t = 0; t < triCount; t++)
                {
                    triOrder[t] = t;
                    SortedTriArrivals[t] = Arrivals[NativeIndices[t * 3]];
                }
                Array.Sort(SortedTriArrivals, triOrder);
                SortedNativeIndices = new ushort[NativeIndices.Length];
                SortedTriRowY = new float[triCount];
                for (int t = 0; t < triCount; t++)
                {
                    int srcBase = triOrder[t] * 3;
                    int dstBase = t * 3;
                    ushort i0 = NativeIndices[srcBase];
                    SortedNativeIndices[dstBase] = i0;
                    SortedNativeIndices[dstBase + 1] = NativeIndices[srcBase + 1];
                    SortedNativeIndices[dstBase + 2] = NativeIndices[srcBase + 2];
                    SortedTriRowY[t] = Centers[i0].y;
                }

                Samples = new List<Vector2>(geometry.Samples);
                NativeUvs = Samples.ToArray();
                Paths = new List<Vector4>(geometry.Paths);
                Contours = new List<Vector2>(geometry.Waypoints);
                if (drawsBody)
                {
                    Samples.AddRange(NativeUvs);
                    Paths.AddRange(new Vector4[count]);
                    Cells.AddRange(new Vector4[count]);
                    Contours.AddRange(new Vector2[count]);
                    Timing.AddRange(new Vector4[count]);
                    Corners.AddRange(new Vector2[count]);
                }

                Normals = new Vector3[Positions.Length];
                Tangents = new Vector4[Positions.Length];
                for (int i = 0; i < Positions.Length; i++)
                {
                    Normals[i] = Vector3.back;
                    Tangents[i] = new Vector4(1f, 0f, 0f, -1f);
                }
                NativeNormals = new Vector3[count];
                NativeTangents = new Vector4[count];
                Array.Copy(Normals, NativeNormals, count);
                Array.Copy(Tangents, NativeTangents, count);
                NativeInitialPositions = (Vector3[])Centers.Clone();

                var minimum = -sprite.pivot * unit;
                var maximum = minimum + sprite.rect.size * unit;
                var rows = new SortedDictionary<float, float>();
                for (int i = 0; i < count; i++)
                    rows[Centers[i].y] = rows.TryGetValue(Centers[i].y, out float end)
                        ? Mathf.Max(end, Arrivals[i] + 0.025f)
                        : Arrivals[i] + 0.025f;

                var rowCenters = new List<float>();
                var rowArrivals = new List<float>();
                var rowIndices = new List<ushort[]>();
                var mergedPositions = new List<Vector3>(NativeInitialPositions);
                var mergedUvs = new List<Vector2>(NativeUvs);
                var input = new Vertex[8];
                var clipped = new Vertex[8];
                float ready = 0f;
                int largest = 0;

                foreach (var row in rows)
                {
                    var indicesForRow = new List<ushort>();
                    bool tooLarge = false;
                    float top = Mathf.Min(maximum.y, (minimum.y + Mathf.RoundToInt((row.Key - minimum.y) / tile - 0.5f) * tile) + tile);
                    for (int i = 0; i < geometry.SourceTriangles.Length; i += 3)
                    {
                        for (int k = 0; k < 3; k++)
                        {
                            int vertex = geometry.SourceTriangles[i + k];
                            input[k] = new Vertex(geometry.SourceVertices[vertex], geometry.SourceUvs[vertex]);
                        }
                        int n = Clip(input, 3, clipped, 1, top, -1f);
                        if (n < 3) continue;
                        if (mergedPositions.Count + n > MaximumVertices * 2) { tooLarge = true; break; }
                        int start = mergedPositions.Count;
                        for (int k = 0; k < n; k++)
                        {
                            mergedPositions.Add(clipped[k].Position);
                            mergedUvs.Add(clipped[k].Uv);
                        }
                        for (int k = 1; k < n - 1; k++)
                        {
                            indicesForRow.Add((ushort)start);
                            indicesForRow.Add((ushort)(start + k));
                            indicesForRow.Add((ushort)(start + k + 1));
                        }
                    }
                    if (tooLarge) break;
                    rowCenters.Add(row.Key);
                    rowArrivals.Add(ready = Mathf.Max(ready, row.Value));
                    rowIndices.Add(indicesForRow.ToArray());
                    largest = Mathf.Max(largest, indicesForRow.Count);
                }

                if (rowIndices.Count == rows.Count)
                {
                    mergedRowCenters = rowCenters.ToArray();
                    mergedRowArrivals = rowArrivals.ToArray();
                    mergedRowIndices = rowIndices.ToArray();
                    maximumMergedIndices = largest;
                    NativeInitialPositions = mergedPositions.ToArray();
                    NativeUvs = mergedUvs.ToArray();
                    Array.Resize(ref NativeNormals, NativeInitialPositions.Length);
                    Array.Resize(ref NativeTangents, NativeInitialPositions.Length);
                    for (int i = count; i < NativeInitialPositions.Length; i++)
                    {
                        NativeNormals[i] = Vector3.back;
                        NativeTangents[i] = new Vector4(1f, 0f, 0f, -1f);
                    }
                    MinTriIndexAfterRow = new int[mergedRowCenters.Length];
                    int scanStart = 0;
                    for (int r = 0; r < mergedRowCenters.Length; r++)
                    {
                        float cutoffY = mergedRowCenters[r];
                        while (scanStart < triCount && SortedTriRowY[scanStart] <= cutoffY) scanStart++;
                        MinTriIndexAfterRow[r] = scanStart;
                    }
                }
                else
                {
                    MinTriIndexAfterRow = Array.Empty<int>();
                }
            }

            internal Mesh RentNativeMesh()
            {
                if (!nativeMesh) nativeMesh = CreateMesh(true);
                nativeUsers++;
                return nativeMesh;
            }

            internal void ReleaseNativeMesh()
            {
                if (nativeUsers <= 0) throw new InvalidOperationException("A native fragment mesh lease was returned twice.");
                nativeUsers--;
                ReleaseEvictedMesh();
            }

            internal void Evict()
            {
                cacheOwned = false;
                ReleaseEvictedMesh();
            }

            private void ReleaseEvictedMesh()
            {
                if (cacheOwned || nativeUsers != 0) return;
                if (nativeMesh) { Destroy(nativeMesh); nativeMesh = null; }
                if (nativeUploadPositions.IsCreated) nativeUploadPositions.Dispose();
                if (visibleNativeIndices.IsCreated) visibleNativeIndices.Dispose();
                if (compactNativeIndices.IsCreated) compactNativeIndices.Dispose();
                if (CompactNativeUvs.IsCreated) CompactNativeUvs.Dispose();
                if (CompactNativeNormals.IsCreated) CompactNativeNormals.Dispose();
                if (CompactNativeTangents.IsCreated) CompactNativeTangents.Dispose();
            }

            private int FirstSortedTriNotStarted(float progress)
            {
                int lo = 0, hi = SortedTriArrivals.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (progress > SortedTriArrivals[mid] - 0.02f) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }

            private int FirstSortedGroupNotSettled(float phase)
            {
                int lo = 0, hi = SortedGroupArrivals.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (phase >= SortedGroupArrivals[mid] + 0.025f) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }

            private int FirstSortedGroupNotStarted(float phase)
            {
                int lo = 0, hi = SortedGroupArrivals.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (phase > SortedGroupArrivals[mid] - 0.02f) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }

            internal bool HasDirtyGroupsBetween(float previousPhase, float currentPhase)
            {
                float minPhase = Mathf.Min(previousPhase, currentPhase);
                float maxPhase = Mathf.Max(previousPhase, currentPhase);
                return FirstSortedGroupNotSettled(minPhase) < FirstSortedGroupNotStarted(maxPhase);
            }

            internal NativeArray<ushort> VisibleNativeIndices(float progress, bool mergeRows = false)
            {
                if (!visibleNativeIndices.IsCreated)
                    visibleNativeIndices = new NativeArray<ushort>(NativeIndices.Length + maximumMergedIndices, Allocator.Persistent);
                if (progress != visibleNativePhase || mergeRows != visibleMergesRows)
                {
                    visibleNativePhase = progress;
                    visibleMergesRows = mergeRows;
                    visibleNativeCount = 0;
                    MergedRow = -1;
                    if (mergeRows)
                        while (MergedRow + 1 < mergedRowArrivals.Length && progress >= mergedRowArrivals[MergedRow + 1]) MergedRow++;
                    if (MergedRow >= 0)
                        foreach (var index in mergedRowIndices[MergedRow]) visibleNativeIndices[visibleNativeCount++] = index;
                    int startTri = MergedRow >= 0 && MergedRow < MinTriIndexAfterRow.Length ? MinTriIndexAfterRow[MergedRow] : 0;
                    int endTri = FirstSortedTriNotStarted(progress);
                    float mergedY = MergedRow >= 0 ? mergedRowCenters[MergedRow] : float.NegativeInfinity;
                    for (int t = startTri; t < endTri; t++)
                    {
                        if (MergedRow >= 0 && SortedTriRowY[t] <= mergedY) continue;
                        int baseIdx = t * 3;
                        visibleNativeIndices[visibleNativeCount++] = SortedNativeIndices[baseIdx];
                        visibleNativeIndices[visibleNativeCount++] = SortedNativeIndices[baseIdx + 1];
                        visibleNativeIndices[visibleNativeCount++] = SortedNativeIndices[baseIdx + 2];
                    }
                }
                return visibleNativeIndices.GetSubArray(0, visibleNativeCount);
            }

            internal NativeArray<ushort> CompactNativeLayout(float progress, bool mergeRows)
            {
                var visible = VisibleNativeIndices(progress, mergeRows);
                if (!compactNativeIndices.IsCreated)
                {
                    int count = NativeInitialPositions.Length;
                    compactNativeIndices = new NativeArray<ushort>(visibleNativeIndices.Length, Allocator.Persistent);
                    nativeRemap = new int[count];
                    CompactNativeSources = new int[count];
                    CompactNativeUvs = new NativeArray<Vector2>(count, Allocator.Persistent);
                    CompactNativeNormals = new NativeArray<Vector3>(NativeNormals, Allocator.Persistent);
                    CompactNativeTangents = new NativeArray<Vector4>(NativeTangents, Allocator.Persistent);
                }
                if (compactIndexCount != visible.Length || compactMergedRow != MergedRow)
                {
                    Array.Fill(nativeRemap, -1);
                    CompactNativeVertexCount = 0;
                    for (int i = 0; i < visible.Length; i++)
                    {
                        int src = visible[i], index = nativeRemap[src];
                        if (index < 0)
                        {
                            index = nativeRemap[src] = CompactNativeVertexCount++;
                            CompactNativeSources[index] = src;
                            CompactNativeUvs[index] = NativeUvs[src];
                        }
                        compactNativeIndices[i] = checked((ushort)index);
                    }
                    compactIndexCount = visible.Length;
                    compactMergedRow = MergedRow;
                    compactRevision++;
                }
                return compactNativeIndices.GetSubArray(0, visible.Length);
            }

            internal Vector3[] NativePose(float phase)
            {
                nativePose ??= (Vector3[])NativeInitialPositions.Clone();
                if (phase != nativePosePhase)
                {
                    int lo = float.IsNaN(nativePosePhase) ? 0 : FirstSortedGroupNotSettled(Mathf.Min(nativePosePhase, phase));
                    int hi = FirstSortedGroupNotStarted(float.IsNaN(nativePosePhase) ? phase : Mathf.Max(nativePosePhase, phase));
                    for (int k = lo; k < hi; k++)
                    {
                        int g = SortedGroupOrder[k];
                        int start = GroupStarts[g];
                        int end = GroupEnds[g];
                        float arrival = SortedGroupArrivals[k];
                        float landed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(arrival - 0.02f, arrival + 0.025f, phase));
                        if (landed >= 1f)
                        {
                            for (int i = start; i < end; i++) nativePose[i] = Targets[i];
                        }
                        else if (landed <= 0f)
                        {
                            for (int i = start; i < end; i++) nativePose[i] = Centers[i];
                        }
                        else
                        {
                            for (int i = start; i < end; i++) nativePose[i] = Vector3.LerpUnclamped(Centers[i], Targets[i], landed);
                        }
                    }
                    nativePosePhase = phase;
                }
                return nativePose;
            }

            internal NativeArray<Vector3> NativeUpload(float phase, bool compact)
            {
                if (!nativeUploadPositions.IsCreated)
                {
                    nativeUploadPositions = new NativeArray<Vector3>(NativeInitialPositions.Length, Allocator.Persistent);
                    nativeUploadPhase = float.NaN;
                }
                int count = compact ? CompactNativeVertexCount : NativeInitialPositions.Length;
                if (nativeUploadPhase != phase || nativeUploadCompact != compact || (compact && nativeUploadRevision != compactRevision))
                {
                    var pose = NativePose(phase);
                    if (compact)
                        for (int i = 0; i < count; i++) nativeUploadPositions[i] = pose[CompactNativeSources[i]];
                    else
                        NativeArray<Vector3>.Copy(pose, 0, nativeUploadPositions, 0, count);
                    nativeUploadPhase = phase;
                    nativeUploadCompact = compact;
                    nativeUploadRevision = compactRevision;
                }
                return nativeUploadPositions.GetSubArray(0, count);
            }

            internal void ApplyLanding(Vector3[] vertices, int offset, float phase)
            {
                int start = 0;
                foreach (int end in GroupEnds)
                {
                    float arrival = Arrivals[start];
                    float landed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(arrival - 0.02f, arrival + 0.025f, phase));
                    for (int i = start; i < end; i++)
                        vertices[i + offset] = landed >= 1f ? Targets[i] : Vector3.LerpUnclamped(Centers[i], Targets[i], landed);
                    start = end;
                }
            }

            internal Mesh CreateMesh(bool nativeBody)
            {
                using var profilerSample = MeshUploadMarker.Auto();
                var created = new Mesh { name = ViewName, hideFlags = HideFlags.DontSave };
                int count = nativeBody ? Targets.Length : Positions.Length;
                created.SetVertices(Positions, 0, count);
                created.SetUVs(0, Samples, 0, count);
                created.SetUVs(1, Paths, 0, count);
                created.SetUVs(2, Cells, 0, count);
                created.SetUVs(3, Contours, 0, count);
                created.SetUVs(4, Timing, 0, count);
                created.SetUVs(5, Corners, 0, count);
                created.SetNormals(Normals, 0, count);
                created.SetTangents(Tangents, 0, count);
                created.SetColors(Colors, 0, count);
                created.subMeshCount = DrawsBody && !nativeBody ? 2 : 1;
                created.SetTriangles(Indices, 0, true);
                if (DrawsBody && !nativeBody) created.SetTriangles(BodyIndices, 1, false);
                var meshBounds = created.bounds;
                meshBounds.Expand(new Vector3(3.4f, 3.4f, 0.1f));
                created.bounds = meshBounds;
                created.MarkDynamic();
                return created;
            }
        }

        private sealed class LitCells
        {
            private readonly Mesh mesh;
            private readonly PreparedCells prepared;
            public bool DrawsBody => prepared.DrawsBody;
            internal float FirstLanding => prepared.FirstLanding;
            internal float LastLanding => prepared.LastLanding;
            private readonly Vector3[] positions;
            private Color[] colors;
            private readonly bool nativeBody;
            private readonly Bounds bounds;
            private Color lastColor = Color.clear;
            private float lastProgress = float.NaN;
            private float lastUploadedProgress = float.NaN;
            private bool nativeDirty = true;
            private int nativeIndexCount = -1, nativeVertexCount;
            private int nativeMergedRow = -1;
            private bool compactNativeIndices;

            internal LitCells(Mesh mesh, PreparedCells prepared, bool nativeBody)
            {
                using var profilerSample = LitSetupMarker.Auto();
                this.mesh = mesh;
                this.prepared = prepared;
                bounds = mesh.bounds;
                this.nativeBody = nativeBody;
                positions = nativeBody ? null : (Vector3[])prepared.Positions.Clone();
                lastProgress = prepared.FirstLanding;
            }

            internal void InitializeNativeSprite(Sprite sprite)
            {
                using var profilerSample = NativeSetupMarker.Auto();
                BindFullNativeLayout(sprite);
            }

            private void BindFullNativeLayout(Sprite sprite)
            {
                int count = prepared.NativeInitialPositions.Length;
                sprite.SetVertexCount(count);
                nativeVertexCount = count;
                using var uv = new NativeArray<Vector2>(prepared.NativeUvs, Allocator.Temp);
                sprite.SetVertexAttribute(VertexAttribute.TexCoord0, uv);
                using var indices = new NativeArray<ushort>(prepared.NativeIndices, Allocator.Temp);
                sprite.SetIndices(indices);
                using var normals = new NativeArray<Vector3>(prepared.NativeNormals, Allocator.Temp);
                using var tangents = new NativeArray<Vector4>(prepared.NativeTangents, Allocator.Temp);
                if (sprite.HasVertexAttribute(VertexAttribute.Normal)) sprite.SetVertexAttribute(VertexAttribute.Normal, normals);
                if (sprite.HasVertexAttribute(VertexAttribute.Tangent)) sprite.SetVertexAttribute(VertexAttribute.Tangent, tangents);
            }

            internal void ResetNativeGeometry(Sprite sprite)
            {
                if (!sprite || !nativeBody || (lastProgress == prepared.FirstLanding && !nativeDirty)) return;
                lastProgress = prepared.FirstLanding;
                lastUploadedProgress = float.NaN;
                nativeDirty = true;
                ApplyNativeGeometry(sprite);
            }

            internal void ApplyNativeGeometry(Sprite sprite, bool compact = false, bool mergeRows = false)
            {
                using var profilerSample = NativeUploadMarker.Auto();
                bool layoutChanged = false;
                int count;
                var indices = compact ? prepared.CompactNativeLayout(lastProgress, mergeRows) : default;
                compact &= indices.Length > 0;
                if (compact)
                {
                    count = prepared.CompactNativeVertexCount;
                    layoutChanged = !compactNativeIndices || nativeIndexCount != indices.Length || nativeMergedRow != prepared.MergedRow;
                    if (layoutChanged)
                    {
                        sprite.SetVertexCount(count);
                        nativeVertexCount = count;
                        sprite.SetVertexAttribute(VertexAttribute.TexCoord0, prepared.CompactNativeUvs.GetSubArray(0, count));
                        if (sprite.HasVertexAttribute(VertexAttribute.Normal))
                            sprite.SetVertexAttribute(VertexAttribute.Normal, prepared.CompactNativeNormals.GetSubArray(0, count));
                        if (sprite.HasVertexAttribute(VertexAttribute.Tangent))
                            sprite.SetVertexAttribute(VertexAttribute.Tangent, prepared.CompactNativeTangents.GetSubArray(0, count));
                        sprite.SetIndices(indices);
                        nativeIndexCount = indices.Length;
                        nativeMergedRow = prepared.MergedRow;
                        compactNativeIndices = true;
                    }
                    if (!nativeDirty && !layoutChanged) return;
                }
                else
                {
                    count = prepared.NativeInitialPositions.Length;
                    if (nativeVertexCount != count || compactNativeIndices || nativeIndexCount != prepared.NativeIndices.Length)
                    {
                        BindFullNativeLayout(sprite);
                        layoutChanged = true;
                        nativeIndexCount = prepared.NativeIndices.Length;
                        compactNativeIndices = false;
                        nativeMergedRow = -1;
                    }
                    if (!nativeDirty && !layoutChanged) return;
                }
                if (!layoutChanged && !float.IsNaN(lastUploadedProgress) &&
                    !prepared.HasDirtyGroupsBetween(lastUploadedProgress, lastProgress))
                {
                    nativeDirty = false;
                    return;
                }
                sprite.SetVertexAttribute(VertexAttribute.Position, prepared.NativeUpload(lastProgress, compact));
                lastUploadedProgress = lastProgress;
                nativeDirty = false;
            }

            internal void Apply(float progress, Color tint)
            {
                int count = prepared.Targets.Length;
                float phase = Mathf.Clamp(progress, prepared.FirstLanding, prepared.LastLanding);
                if (phase != lastProgress)
                {
                    if (!nativeBody)
                    {
                        prepared.ApplyLanding(positions, count, phase);
                        mesh.SetVertices(positions);
                        mesh.bounds = bounds;
                    }
                    nativeDirty = true;
                    lastProgress = phase;
                }
                if (tint == lastColor) return;
                lastColor = tint;
                if (nativeBody) return;
                colors ??= (Color[])prepared.Colors.Clone();
                for (int i = count; i < colors.Length; i++) colors[i] = tint;
                mesh.colors = colors;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (cacheOwner != null && ReferenceEquals(cacheOwner.RetainedEntryFragments, this))
            {
                depthOffset = 0f;
                if (renderer) renderer.enabled = false;
                if (nativeBody) nativeBody.enabled = false;
                if (nativeSprite) litCells?.ResetNativeGeometry(nativeSprite);
                return;
            }
            ReleaseResources();
        }

        /// <summary>
        /// Proactively releases a retained fragment cache (including while parked/disposed),
        /// destroying hidden views, any cloned native sprite, and shared mesh leases. Idempotent.
        /// </summary>
        public void ReleaseRetained() => ReleaseResources();

        /// <summary>
        /// Releases any retained fragment instances whose host SpriteRenderer was destroyed without firing
        /// MonoBehaviour.OnDestroy (for example, an inactive pooled GameObject destroyed before first activation).
        /// </summary>
        public static int PruneDestroyedPrepared()
        {
            int pruned = 0;
            for (int i = preparedInstances.Count - 1; i >= 0; i--)
            {
                var entry = preparedInstances[i];
                if (!entry.source)
                {
                    entry.ReleaseResources();
                    pruned++;
                }
            }
            return pruned;
        }

        private void ReleaseResources()
        {
            if (resourcesReleased) return;
            resourcesReleased = true;
            disposed = true;
            if (destroyHook)
            {
                destroyHook.Unregister(ReleaseResources);
                destroyHook = null;
            }
            preparedInstances.Remove(this);
            if (cacheOwner != null && ReferenceEquals(cacheOwner.RetainedEntryFragments, this))
                cacheOwner.RetainedEntryFragments = null;
            cacheOwner = null;

            if (renderer)
            {
                renderer.enabled = false;
                Destroy(renderer.gameObject);
            }
            if (nativeBody)
            {
                nativeBody.enabled = false;
                Destroy(nativeBody.gameObject);
            }
            if (nativeSprite) Destroy(nativeSprite);
            if (sharedMeshOwner != null) sharedMeshOwner.ReleaseNativeMesh();
            else if (mesh) Destroy(mesh);
        }

        private static void Destroy(Object item)
        {
            if (!item) return;
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }

        private readonly struct Vertex
        {
            internal readonly Vector2 Position, Uv;
            internal Vertex(Vector2 position, Vector2 uv) { Position = position; Uv = uv; }
        }

        public readonly struct OutlineEdge
        {
            public readonly Vector2 Start, End, Outward;
            public OutlineEdge(Vector2 start, Vector2 end, Vector2 inside)
            {
                Start = start;
                End = end;
                Vector2 edge = end - start;
                var normal = new Vector2(edge.y, -edge.x).normalized;
                Outward = Vector2.Dot(normal, inside - start) > 0f ? -normal : normal;
            }
        }

        public static List<OutlineEdge> BuildOutline(Vector2[] vertices, ushort[] triangles)
        {
            var edges = new Dictionary<int, (OutlineEdge Edge, int Count)>();
            void Add(int first, int second, int inside)
            {
                int key = (Mathf.Min(first, second) << 16) | Mathf.Max(first, second);
                if (edges.TryGetValue(key, out var existing)) edges[key] = (existing.Edge, existing.Count + 1);
                else edges.Add(key, (new OutlineEdge(vertices[first], vertices[second], vertices[inside]), 1));
            }
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Add(triangles[i], triangles[i + 1], triangles[i + 2]);
                Add(triangles[i + 1], triangles[i + 2], triangles[i]);
                Add(triangles[i + 2], triangles[i], triangles[i + 1]);
            }
            var outline = new List<OutlineEdge>();
            foreach (var edge in edges.Values)
                if (edge.Count == 1 && edge.Edge.Outward.sqrMagnitude > 0.5f) outline.Add(edge.Edge);
            return outline;
        }

        public static Vector2 NearestOutline(Vector2 point, List<OutlineEdge> edges, out Vector2 outward)
        {
            Vector2 nearest = point;
            outward = Vector2.up;
            float distance = float.PositiveInfinity;
            foreach (var edge in edges)
            {
                Vector2 segment = edge.End - edge.Start;
                float t = Mathf.Clamp01(Vector2.Dot(point - edge.Start, segment) / segment.sqrMagnitude);
                Vector2 candidate = edge.Start + segment * t;
                float next = (candidate - point).sqrMagnitude;
                if (next >= distance) continue;
                distance = next;
                nearest = candidate;
                outward = edge.Outward;
            }
            return nearest;
        }

        private static int TilePixels(Vector2 size)
        {
            int pixels = FineTilePixels;
            while (Mathf.CeilToInt(size.x / pixels) * (long)Mathf.CeilToInt(size.y / pixels) > MaximumCells)
                pixels *= CoarseTilePixels;
            return pixels;
        }

        private sealed class Geometry
        {
            internal readonly Dictionary<PreparedKey, PreparedCells> Prepared = new();
            internal EntityId SpriteId;
            internal Vector2 Size, Pivot;
            internal float PixelsPerUnit;
            internal Vector2[] SourceVertices, SourceUvs;
            internal ushort[] SourceTriangles;
            internal List<Vector3> Points;
            internal List<Vector2> Samples, Waypoints;
            internal List<Vector4> Paths, Pieces;
            internal List<int> Indices;

            internal bool Matches(Sprite sprite, Vector2[] vertices, Vector2[] uv, ushort[] triangles) =>
                Size == sprite.rect.size && Pivot == sprite.pivot && PixelsPerUnit == sprite.pixelsPerUnit &&
                SourceVertices.AsSpan().SequenceEqual(vertices) && SourceUvs.AsSpan().SequenceEqual(uv) &&
                SourceTriangles.AsSpan().SequenceEqual(triangles);

            internal Mesh CreateMesh()
            {
                using var profilerSample = MeshUploadMarker.Auto();
                var created = new Mesh { name = ViewName, hideFlags = HideFlags.DontSave };
                created.SetVertices(Points);
                created.SetUVs(0, Samples);
                created.SetUVs(1, Paths);
                created.SetUVs(2, Pieces);
                created.SetUVs(3, Waypoints);
                created.SetTriangles(Indices, 0);
                var meshBounds = created.bounds;
                meshBounds.Expand(new Vector3(3.4f, 3.4f, 0.1f));
                created.bounds = meshBounds;
                return created;
            }
        }

        private static PreparedCells GetPreparedCells(Geometry geometry, Sprite sprite, int style, bool drawsBody, bool flowCraft, Vector4 flowTiming)
        {
            var key = new PreparedKey(style, drawsBody, flowCraft, flowTiming);
            if (geometry.Prepared.TryGetValue(key, out var cached))
            {
                preparedCache.Remove(cached);
                preparedCache.Add(cached);
                return cached;
            }
            var prepared = new PreparedCells(geometry, sprite, style, drawsBody, flowCraft, flowTiming, key);
            while (preparedVertices + prepared.Positions.Length > MaximumPreparedVertices)
            {
                var oldest = preparedCache[0];
                preparedCache.RemoveAt(0);
                oldest.Owner.Prepared.Remove(oldest.Key);
                preparedVertices -= oldest.Positions.Length;
                oldest.Evict();
            }
            geometry.Prepared.Add(key, prepared);
            preparedCache.Add(prepared);
            preparedVertices += prepared.Positions.Length;
            return prepared;
        }

        private static void DiscardPrepared(Geometry geometry)
        {
            foreach (var prepared in geometry.Prepared.Values)
            {
                preparedCache.Remove(prepared);
                preparedVertices -= prepared.Positions.Length;
                prepared.Evict();
            }
            geometry.Prepared.Clear();
        }

        private static Geometry GetGeometry(Sprite sprite, bool allowSharedLayout = false)
        {
            using var profilerSample = MeshLookupMarker.Auto();
            var vertices = sprite.vertices;
            var uv = sprite.uv;
            var triangles = sprite.triangles;
            var id = sprite.GetEntityId();
            for (int i = 0; i < geometryCache.Count; i++)
            {
                var cached = geometryCache[i];
                if (!cached.SpriteId.Equals(id))
                {
                    if (!allowSharedLayout || !cached.Matches(sprite, vertices, uv, triangles)) continue;
                    geometryCache.RemoveAt(i);
                    geometryCache.Add(cached);
                    return cached;
                }
                geometryCache.RemoveAt(i);
                if (cached.Matches(sprite, vertices, uv, triangles))
                {
                    geometryCache.Add(cached);
                    return cached;
                }
                DiscardPrepared(cached);
                cachedVertices -= cached.Points.Count;
                break;
            }

            var geometry = BuildGeometry(sprite, vertices, uv, triangles);
            if (geometry == null) return null;
            while (geometryCache.Count >= MaximumCachedSprites ||
                   cachedVertices + geometry.Points.Count > MaximumCachedVertices)
            {
                DiscardPrepared(geometryCache[0]);
                cachedVertices -= geometryCache[0].Points.Count;
                geometryCache.RemoveAt(0);
            }
            geometryCache.Add(geometry);
            cachedVertices += geometry.Points.Count;
            return geometry;
        }

        private static Geometry BuildGeometry(Sprite sprite, Vector2[] vertices, Vector2[] uv, ushort[] triangles)
        {
            var size = sprite.rect.size;
            int tilePixels = TilePixels(size);
            int columns = Mathf.CeilToInt(size.x / tilePixels);
            int rows = Mathf.CeilToInt(size.y / tilePixels);
            if (columns <= 0 || rows <= 0 || columns * (long)rows > MaximumCells) return null;
            if (vertices.Length > 512 || uv.Length != vertices.Length || triangles.Length < 3) return null;

            var outline = BuildOutline(vertices, triangles);
            if (outline.Count == 0) return null;

            float units = 1f / sprite.pixelsPerUnit;
            float tile = tilePixels * units;
            Vector2 min = -sprite.pivot * units;
            var points = new List<Vector3>();
            var samples = new List<Vector2>();
            var paths = new List<Vector4>();
            var pieces = new List<Vector4>();
            var waypoints = new List<Vector2>();
            float maximumDepth = 0f;
            var indices = new List<int>();
            var a = new Vertex[8];
            var b = new Vertex[8];

            for (int i = 0; i < triangles.Length; i += 3)
            {
                var i0 = triangles[i];
                var i1 = triangles[i + 1];
                var i2 = triangles[i + 2];
                Vector2 p0 = vertices[i0], p1 = vertices[i1], p2 = vertices[i2];
                Vector2 low = (Vector2.Min(p0, Vector2.Min(p1, p2)) - min) / tile;
                Vector2 high = (Vector2.Max(p0, Vector2.Max(p1, p2)) - min) / tile;
                for (int y = Mathf.Max(0, Mathf.FloorToInt(low.y)); y <= Mathf.Min(rows - 1, Mathf.FloorToInt(high.y)); y++)
                for (int x = Mathf.Max(0, Mathf.FloorToInt(low.x)); x <= Mathf.Min(columns - 1, Mathf.FloorToInt(high.x)); x++)
                {
                    Vector2 corner = min + new Vector2(x * tile, y * tile);
                    a[0] = new Vertex(p0, uv[i0]);
                    a[1] = new Vertex(p1, uv[i1]);
                    a[2] = new Vertex(p2, uv[i2]);
                    int count = Clip(a, 3, b, 0, corner.x, 1f);
                    count = Clip(b, count, a, 0, corner.x + tile, -1f);
                    count = Clip(a, count, b, 1, corner.y, 1f);
                    count = Clip(b, count, a, 1, corner.y + tile, -1f);
                    if (count < 3) continue;
                    if (points.Count + count > MaximumVertices) return null;

                    float h = Hash(x, y, 0);
                    Vector2 pieceCenter = corner + Vector2.one * (tile * 0.5f);
                    Vector2 contour = NearestOutline(pieceCenter, outline, out var outward);
                    Vector2 toContour = contour - pieceCenter;
                    float depth = toContour.magnitude;
                    Vector2 direction = depth > 0.0001f && Vector2.Dot(toContour, outward) > 0f
                        ? toContour / depth : outward;
                    Vector2 tangent = new Vector2(-direction.y, direction.x);
                    Vector2 origin = contour + direction * (Mathf.Lerp(4f, 8f, h) * units)
                        + tangent * (Mathf.Lerp(-0.35f, 0.35f, Hash(x, y, 3)) * tile);
                    Vector2 start = origin - pieceCenter;
                    var path = new Vector4(start.x, start.y, Mathf.Lerp(-1.4f, 1.4f, Hash(x, y, 1)) * units, depth);
                    maximumDepth = Mathf.Max(maximumDepth, depth);
                    var piece = new Vector4(pieceCenter.x, pieceCenter.y,
                        Mathf.Lerp(0.55f, 0.95f, Hash(x, y, 4)), Hash(x, y, 5));
                    int first = points.Count;
                    for (int k = 0; k < count; k++)
                    {
                        points.Add(a[k].Position);
                        samples.Add(a[k].Uv);
                        paths.Add(path);
                        pieces.Add(piece);
                        waypoints.Add(toContour);
                    }
                    for (int k = 1; k < count - 1; k++)
                    {
                        indices.Add(first);
                        indices.Add(first + k);
                        indices.Add(first + k + 1);
                    }
                }
            }

            if (indices.Count == 0) return null;
            for (int i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                path.w /= Mathf.Max(0.0001f, maximumDepth);
                paths[i] = path;
            }
            return new Geometry
            {
                SpriteId = sprite.GetEntityId(),
                Size = size,
                Pivot = sprite.pivot,
                PixelsPerUnit = sprite.pixelsPerUnit,
                SourceVertices = vertices,
                SourceUvs = uv,
                SourceTriangles = triangles,
                Points = points,
                Samples = samples,
                Paths = paths,
                Pieces = pieces,
                Waypoints = waypoints,
                Indices = indices
            };
        }

        private static int Clip(Vertex[] input, int count, Vertex[] output, int axis, float edge, float sign)
        {
            if (count == 0) return 0;
            int written = 0;
            var previous = input[count - 1];
            float before = (previous.Position[axis] - edge) * sign;
            for (int i = 0; i < count; i++)
            {
                var current = input[i];
                float after = (current.Position[axis] - edge) * sign;
                if ((before < 0f && after > 0f) || (before > 0f && after < 0f))
                {
                    float fraction = before / (before - after);
                    output[written++] = new Vertex(
                        Vector2.LerpUnclamped(previous.Position, current.Position, fraction),
                        Vector2.LerpUnclamped(previous.Uv, current.Uv, fraction));
                }
                if (after >= 0f) output[written++] = current;
                previous = current;
                before = after;
            }
            return written;
        }

        private static float Hash(int x, int y, int salt)
        {
            uint value = (uint)(x * 73856093 ^ y * 19349663 ^ (salt + 1) * 83492791);
            value = (value ^ (value >> 16)) * 0x45d9f3bu;
            value ^= value >> 16;
            return (value & 0xffffu) / 65535f;
        }
    }
}
