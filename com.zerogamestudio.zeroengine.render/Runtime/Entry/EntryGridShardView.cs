using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Zero-CPU-cut, zero-texture-sample procedural GPU entry VFX view paired with EntryGridBodyDriver.
    /// Draws either the 2-quad (8 vertices) Ritual/Rift/Flame/Matrix overlay, or when _GridCondense or _GridSparkle is enabled,
    /// a unified 258-quad (1032 vertices, 1548 indices, 1 draw call) static shared Mesh combining up to 200 velocity-aligned
    /// 48-PPU inward-swirling blood condensation droplets (Back + Front layered, scaled continuously by body size), 32 Beat-2
    /// grid-synchronized arterial feed droplets, 24 pure-GPU body-scaled pixel flash/sparkle particles, and the optional 2-quad
    /// Back/Front overlay (skipped in PureBlood style = 0), plus per-camera screen-space neighbor clamping.
    /// </summary>
    public sealed class EntryGridShardView : IDisposable
    {
        public const string ViewName = "ZeroEngine entry grid shards";
        public const int OverlayQuadCount = 2;
        public const int OverlayVertexCount = OverlayQuadCount * 4;
        public const int Beat1BloodQuadCount = 200;
        public const int Beat2BandQuadCount = 32;
        public const int SparkleQuadCount = 24;
        public const int CondenseQuadCount = Beat1BloodQuadCount + Beat2BandQuadCount;
        public const int TotalQuadCount = OverlayQuadCount + CondenseQuadCount + SparkleQuadCount;
        public const int TotalVertexCount = TotalQuadCount * 4;
        public const int TotalIndexCount = TotalQuadCount * 6;
        private const float ArtPixelsPerUnit = 48f;

        private static Mesh sharedOverlayMesh;
        private static Mesh sharedCondenseMesh;
        private static readonly List<EntryGridShardView> activeEntryViews = new(16);
        private static readonly List<ScreenProjection> scratchProjections = new(16);
        private static bool cameraHookRegistered;

        internal static int ActiveEntryViewCount => activeEntryViews.Count;
        internal static int ScratchProjectionCount => scratchProjections.Count;

        private struct ScreenProjection
        {
            public EntryGridShardView View;
            public float MinX, MaxX, MinY, MaxY;
            public float CenterX, AxisScreenX;
            public float MaxPxPerArtX;
            public bool PlusIsScreenRight;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetSharedMeshes()
        {
            UnregisterCameraHook();
            activeEntryViews.Clear();
            scratchProjections.Clear();
            ReleaseMesh(ref sharedOverlayMesh);
            ReleaseMesh(ref sharedCondenseMesh);
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditorCleanup()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ResetSharedMeshes;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ResetSharedMeshes;
            UnityEditor.EditorApplication.playModeStateChanged -= HandlePlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += HandlePlayModeChanged;
        }

        private static void HandlePlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state is UnityEditor.PlayModeStateChange.ExitingEditMode or UnityEditor.PlayModeStateChange.ExitingPlayMode)
                ResetSharedMeshes();
        }
#endif

        private static void ReleaseMesh(ref Mesh mesh)
        {
            if (!mesh) return;
            if (Application.isPlaying) Object.Destroy(mesh);
            else Object.DestroyImmediate(mesh);
            mesh = null;
        }

        private static void RegisterCameraHookIfNeeded()
        {
            if (cameraHookRegistered) return;
            RenderPipelineManager.beginCameraRendering += HandleBeginCameraRendering;
            cameraHookRegistered = true;
        }

        private static void UnregisterCameraHook()
        {
            if (!cameraHookRegistered) return;
            RenderPipelineManager.beginCameraRendering -= HandleBeginCameraRendering;
            cameraHookRegistered = false;
        }

        private static void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            ApplyNeighborClampForCamera(camera);
        }

        /// <summary>
        /// Computes camera-isolated pairwise screen-space horizontal safe bounds across all active entry views
        /// for the given camera so shards, pillar, and floor sigil stay strictly inside each actor's safe lane
        /// without bleeding onto neighbors or mutating other cameras' state.
        /// </summary>
        public static void ApplyNeighborClampForCamera(Camera camera)
        {
            if (activeEntryViews.Count == 0 || !camera) return;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;

            for (int i = activeEntryViews.Count - 1; i >= 0; i--)
            {
                var v = activeEntryViews[i];
                if (v == null || v.disposed || !v.renderer || !v.owner || !v.entryRegistered)
                {
                    if (v != null) v.entryRegistered = false;
                    activeEntryViews.RemoveAt(i);
                }
            }
            if (activeEntryViews.Count == 0)
            {
                scratchProjections.Clear();
                UnregisterCameraHook();
                return;
            }

            scratchProjections.Clear();
            try
            {
                int mask = camera.cullingMask;
                float nearClip = camera.nearClipPlane;
                float targetWidth = camera.targetTexture
                    ? camera.targetTexture.width
                    : Mathf.Max(1f, camera.pixelWidth / Mathf.Max(0.0001f, camera.rect.width));

                for (int i = 0; i < activeEntryViews.Count; i++)
                {
                    var v = activeEntryViews[i];
                    if (!v.renderer.enabled) continue;
                    if ((mask & (1 << v.renderer.gameObject.layer)) == 0) continue;
                    if (!TryProjectView(camera, nearClip, v, out var proj))
                    {
                        // Visible view partially behind nearClip: reset to camera-local safe fallback so it never inherits a prior camera's clamp.
                        v.WriteCameraClamp(v.currentGatherR, v.currentGatherR, 0f, 1f, false);
                        continue;
                    }
                    scratchProjections.Add(proj);
                }

                int count = scratchProjections.Count;
                if (count == 0) return;

                for (int i = 0; i < count; i++)
                {
                    var pI = scratchProjections[i];
                    var v = pI.View;
                    float maxRightDist = float.PositiveInfinity;
                    float maxLeftDist = float.PositiveInfinity;
                    bool axisOverlapped = false;

                    for (int j = 0; j < count; j++)
                    {
                        if (i == j) continue;
                        var pJ = scratchProjections[j];
                        if (pI.MinY > pJ.MaxY || pJ.MinY > pI.MaxY) continue;

                        if (pJ.MinX <= pI.AxisScreenX && pI.AxisScreenX <= pJ.MaxX)
                        {
                            // Axis falls inside a neighbor's body lane: disable external procedural VFX on both sides.
                            axisOverlapped = true;
                            maxLeftDist = 0f;
                            maxRightDist = 0f;
                            break;
                        }
                        if (pJ.CenterX > pI.AxisScreenX)
                        {
                            float limitRight = Mathf.Min(0.5f * (pI.AxisScreenX + pJ.CenterX), pJ.MinX) - 1f;
                            maxRightDist = Mathf.Min(maxRightDist, Mathf.Max(0f, limitRight - pI.AxisScreenX));
                        }
                        else
                        {
                            float limitLeft = Mathf.Max(0.5f * (pI.AxisScreenX + pJ.CenterX), pJ.MaxX) + 1f;
                            maxLeftDist = Mathf.Min(maxLeftDist, Mathf.Max(0f, pI.AxisScreenX - limitLeft));
                        }
                    }

                    // Conservative frontal-ortho half-art-pixel margin so outermost stroke pixels stay strictly inside safe lane.
                    float rRightArt = axisOverlapped
                        ? 0f
                        : float.IsPositiveInfinity(maxRightDist)
                            ? v.currentGatherR
                            : Mathf.Max(0f, Mathf.Floor(maxRightDist / pI.MaxPxPerArtX - 0.5f));
                    float rLeftArt = axisOverlapped
                        ? 0f
                        : float.IsPositiveInfinity(maxLeftDist)
                            ? v.currentGatherR
                            : Mathf.Max(0f, Mathf.Floor(maxLeftDist / pI.MaxPxPerArtX - 0.5f));

                    float effPlus = Mathf.Clamp(pI.PlusIsScreenRight ? rRightArt : rLeftArt, 0f, v.currentGatherR);
                    float effMinus = Mathf.Clamp(pI.PlusIsScreenRight ? rLeftArt : rRightArt, 0f, v.currentGatherR);

                    bool clipActive = axisOverlapped
                        || !float.IsPositiveInfinity(maxLeftDist)
                        || !float.IsPositiveInfinity(maxRightDist);
                    float clipMinNormX = 0f;
                    float clipMaxNormX = 1f;
                    if (axisOverlapped)
                    {
                        clipMinNormX = 1f;
                        clipMaxNormX = 0f;
                    }
                    else if (clipActive)
                    {
                        clipMinNormX = float.IsPositiveInfinity(maxLeftDist)
                            ? 0f
                            : Mathf.Clamp01((pI.AxisScreenX - maxLeftDist) / targetWidth);
                        clipMaxNormX = float.IsPositiveInfinity(maxRightDist)
                            ? 1f
                            : Mathf.Clamp01((pI.AxisScreenX + maxRightDist) / targetWidth);
                    }

                    v.WriteCameraClamp(effMinus, effPlus, clipMinNormX, clipMaxNormX, clipActive);
                }
            }
            finally
            {
                scratchProjections.Clear();
            }
        }

        private static bool TryProjectView(Camera camera, float nearClip, EntryGridShardView v, out ScreenProjection proj)
        {
            proj = default;
            float invPpu = 1f / ArtPixelsPerUnit;
            float sigma = v.currentSigma;
            float originX = v.currentOriginWorld.x;
            float botY = v.currentOriginWorld.y;
            float topY = botY + v.currentTrueH * invPpu;
            float z = v.currentCenterZ;

            // Project continuous true body left/right edges rather than discrete pixel column indices.
            float worldLeftEdge = originX + sigma * (v.currentLeftEdge * invPpu);
            float worldRightEdge = originX + sigma * (v.currentRightEdge * invPpu);
            float worldAxis = originX + sigma * ((v.currentA + 0.5f) * invPpu);
            float worldPlus = originX + sigma * ((v.currentA + 1.5f) * invPpu);

            Vector3 sLB = camera.WorldToScreenPoint(new Vector3(worldLeftEdge, botY, z));
            Vector3 sLT = camera.WorldToScreenPoint(new Vector3(worldLeftEdge, topY, z));
            Vector3 sRB = camera.WorldToScreenPoint(new Vector3(worldRightEdge, botY, z));
            Vector3 sRT = camera.WorldToScreenPoint(new Vector3(worldRightEdge, topY, z));
            if (sLB.z <= nearClip || sLT.z <= nearClip || sRB.z <= nearClip || sRT.z <= nearClip)
                return false;

            Vector3 sAB = camera.WorldToScreenPoint(new Vector3(worldAxis, botY, z));
            Vector3 sAT = camera.WorldToScreenPoint(new Vector3(worldAxis, topY, z));
            Vector3 sPB = camera.WorldToScreenPoint(new Vector3(worldPlus, botY, z));
            Vector3 sPT = camera.WorldToScreenPoint(new Vector3(worldPlus, topY, z));

            float minX = Mathf.Min(Mathf.Min(sLB.x, sLT.x), Mathf.Min(sRB.x, sRT.x));
            float maxX = Mathf.Max(Mathf.Max(sLB.x, sLT.x), Mathf.Max(sRB.x, sRT.x));
            float minY = Mathf.Min(Mathf.Min(sLB.y, sLT.y), Mathf.Min(sRB.y, sRT.y));
            float maxY = Mathf.Max(Mathf.Max(sLB.y, sLT.y), Mathf.Max(sRB.y, sRT.y));

            float dxBot = sPB.x - sAB.x;
            float dxTop = sPT.x - sAT.x;

            proj.View = v;
            proj.MinX = minX;
            proj.MaxX = maxX;
            proj.MinY = minY;
            proj.MaxY = maxY;
            proj.CenterX = 0.5f * (minX + maxX);
            proj.AxisScreenX = 0.5f * (sAB.x + sAT.x);
            proj.PlusIsScreenRight = (dxBot + dxTop) >= 0f;
            proj.MaxPxPerArtX = Mathf.Max(0.001f, Mathf.Max(Mathf.Abs(dxBot), Mathf.Abs(dxTop)));
            return true;
        }

        private static Mesh GetSharedMesh(bool includeCondense) =>
            includeCondense
                ? (sharedCondenseMesh ? sharedCondenseMesh : sharedCondenseMesh = BuildSharedCondenseMesh())
                : (sharedOverlayMesh ? sharedOverlayMesh : sharedOverlayMesh = BuildSharedOverlayMesh());

        private static void EmitQuad(
            Vector3[] positions, Vector4[] pieces, Vector2[] corners, int[] indices,
            ref int v, ref int t, Vector4 piece)
        {
            positions[v] = Vector3.zero; pieces[v] = piece; corners[v] = new Vector2(0f, 0f);
            positions[v + 1] = Vector3.zero; pieces[v + 1] = piece; corners[v + 1] = new Vector2(1f, 0f);
            positions[v + 2] = Vector3.zero; pieces[v + 2] = piece; corners[v + 2] = new Vector2(1f, 1f);
            positions[v + 3] = Vector3.zero; pieces[v + 3] = piece; corners[v + 3] = new Vector2(0f, 1f);

            indices[t] = v;
            indices[t + 1] = v + 2;
            indices[t + 2] = v + 1;
            indices[t + 3] = v;
            indices[t + 4] = v + 3;
            indices[t + 5] = v + 2;
            v += 4;
            t += 6;
        }

        private static Mesh BuildSharedOverlayMesh()
        {
            var positions = new Vector3[OverlayVertexCount];
            var pieces = new Vector4[OverlayVertexCount];
            var corners = new Vector2[OverlayVertexCount];
            var indices = new int[OverlayQuadCount * 6];

            int v = 0, t = 0;
            // Deterministic transparent index order: Quad 0 = Back (w = 0), Quad 1 = Front (w = 1).
            EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(0f, 0f, 1f, 0f));
            EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(0f, 0f, 1f, 1f));

            var mesh = new Mesh
            {
                name = "ZeroEngine Entry Grid Procedural Overlay (2-Quad)",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(positions);
            mesh.SetUVs(2, pieces);
            mesh.SetUVs(5, corners);
            mesh.SetTriangles(indices, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(64f, 64f, 16f));
            mesh.UploadMeshData(markNoLongerReadable: true);
            return mesh;
        }

        private static bool IsFrontBloodDroplet(int idx)
        {
            if (idx < 52) return (idx % 3) == 0;       // 18 front + 34 back large blood teardrops
            if (idx < 144) return ((idx - 52) % 3) == 0; // 31 front + 61 back mid blood droplets
            return ((idx - 144) % 2) == 0;             // 28 front + 28 back fine blood spray
        }

        private static float BloodDropletTier(int idx) => idx < 52 ? 2f : (idx < 144 ? 1f : 0f);

        private static Mesh BuildSharedCondenseMesh()
        {
            var positions = new Vector3[TotalVertexCount];
            var pieces = new Vector4[TotalVertexCount];
            var corners = new Vector2[TotalVertexCount];
            var indices = new int[TotalIndexCount];

            int v = 0, t = 0;
            // Deterministic transparent index order:
            // Back Beat-1 blood droplets (w = 2) -> Back Beat-2 band droplets (w = 2) -> Optional Overlay Back (w = 0)
            // -> Optional Overlay Front (w = 1) -> Front Beat-1 blood droplets (w = 3).
            for (int idx = 0; idx < Beat1BloodQuadCount; idx++)
            {
                if (!IsFrontBloodDroplet(idx))
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(idx, BloodDropletTier(idx), 0f, 2f));
            }

            // Beat 2: 8-band grid-synchronized arterial feed droplets (32 quads: band in 0..7, lane in 0..3)
            for (int band = 0; band < 8; band++)
            {
                for (int lane = 0; lane < 4; lane++)
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(band, lane, 1f, 2f));
            }

            // Optional RitualPillar/Sigil Back & Front overlays (culled in vertex shader when _GridStyle == 0 PureBlood)
            EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(0f, 0f, 1f, 0f));
            EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(0f, 0f, 1f, 1f));

            // Front-layered Beat-1 blood droplets wrapping across the converging silhouette
            for (int idx = 0; idx < Beat1BloodQuadCount; idx++)
            {
                if (IsFrontBloodDroplet(idx))
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(idx, BloodDropletTier(idx), 0f, 3f));
            }

            // Foreground pure-GPU body-scaled pixel flash/sparkle particles (w = 4, drawn last over blood & body)
            for (int idx = 0; idx < SparkleQuadCount; idx++)
                EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(idx, 0f, 0f, 4f));

            var mesh = new Mesh
            {
                name = "ZeroEngine Entry Grid Blood Condense + Sparkles (258-Quad)",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(positions);
            mesh.SetUVs(2, pieces);
            mesh.SetUVs(5, corners);
            mesh.SetTriangles(indices, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(64f, 64f, 16f));
            mesh.UploadMeshData(markNoLongerReadable: true);
            return mesh;
        }

        private readonly Renderer owner;
        private readonly SpriteRenderer spriteOwner;
        private readonly EntryGridBodyDriver driver;
        private readonly MeshFilter meshFilter;
        private readonly MeshRenderer renderer;
        private readonly MaterialPropertyBlock properties = new();
        private bool seedLocked;
        private int frozenSeed;
        private float lastAppliedRMinus;
        private float lastAppliedRPlus;
        private Vector4 lastScreenClip;
        private float currentLeftEdge;
        private float currentRightEdge;
        private float currentTrueH;
        private float currentA;
        private float currentR;
        private float currentGatherR;
        private float currentSigma = 1f;
        private float currentCenterZ;
        private Vector2 currentOriginWorld;
        private bool entryRegistered;
        private bool disposed;

        public MeshRenderer ShardRenderer => renderer;
        public float EffectiveRMinus => lastAppliedRMinus;
        public float EffectiveRPlus => lastAppliedRPlus;
        public Vector4 EffectiveScreenClip => lastScreenClip;

        public static EntryGridShardView TryCreate(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial)
        {
            if (!owner || driver == null || !styleMaterial || !EntryPresentationShaderIds.SupportsFragments(styleMaterial))
                return null;
            if (!driver.HasLockedGeometry) return null;
            bool includeCondense = EntryPresentationShaderIds.UsesGridCondense(styleMaterial)
                || EntryPresentationShaderIds.ReadGridSparkle(styleMaterial) > EntryPresentationShaderIds.GridSparkleOff;
            var mesh = GetSharedMesh(includeCondense);
            if (!mesh) return null;
            return new EntryGridShardView(owner, driver, styleMaterial, mesh);
        }

        private EntryGridShardView(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial, Mesh sharedMesh)
        {
            this.owner = owner;
            spriteOwner = owner as SpriteRenderer;
            this.driver = driver;

            var host = new GameObject(ViewName) { hideFlags = HideFlags.DontSave };
            meshFilter = host.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = sharedMesh;
            renderer = host.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = styleMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            SyncRendererMeta();
        }

        /// <summary>
        /// Updates the procedural VFX overlay (and optional 32-quad pre-grid condensation shards) transform,
        /// tight local bounds, and MPB on the actor's exact 48-PPU art-pixel grid. Runs zero texture reads
        /// and zero CPU particle updates.
        /// </summary>
        public void Apply(float progress, VisualPalette palette = default, MeshPoseProjection projection = null)
        {
            if (disposed || !renderer) return;
            if (!owner || !owner.enabled || !owner.gameObject.activeInHierarchy || owner.forceRenderingOff ||
                !driver.HasLockedGeometry || progress >= driver.SettleAt)
            {
                DisableView();
                return;
            }

            var mat = renderer.sharedMaterial;
            int condenseTier = EntryPresentationShaderIds.ReadGridCondenseTier(mat);
            int sparkleMode = EntryPresentationShaderIds.ReadGridSparkle(mat);
            bool includeCondense = condenseTier > EntryPresentationShaderIds.GridCondenseOff
                || sparkleMode > EntryPresentationShaderIds.GridSparkleOff;
            var mesh = GetSharedMesh(includeCondense);
            if (!mesh)
            {
                DisableView();
                return;
            }
            if (meshFilter.sharedMesh != mesh) meshFilter.sharedMesh = mesh;

            SyncRendererMeta();
            float cell = Mathf.Max(0.0001f, driver.CellWorldSize);
            float sigma = driver.FacingSign;
            Bounds bodyBounds = driver.BodyBoundsWorld;

            int k = Mathf.Max(2, Mathf.RoundToInt(ArtPixelsPerUnit * cell));
            int cols = driver.GridCols;
            int rows = driver.GridRows;
            float G = k * cols;
            float W = Mathf.Max(0f, ArtPixelsPerUnit * bodyBounds.size.x);
            float H = Mathf.Floor(ArtPixelsPerUnit * bodyBounds.size.y);
            float L = Mathf.Max(0f, Mathf.Ceil((G - W) * 0.5f));
            float U = G - 1f - L;
            float M = Mathf.Floor((U - L) * 0.5f);

            // Gracefully degrade tiny sub-parts to body-grid only so small attachments never get an oversized sigil.
            if (M < 6f || H < 16f)
            {
                DisableView();
                return;
            }

            bool isBoss = mat && mat.HasProperty(EntryPresentationShaderIds.GridBoss) &&
                mat.GetFloat(EntryPresentationShaderIds.GridBoss) > 0.5f;
            float maxR = isBoss ? 30f : 22f;

            float margin = Mathf.Min(7f, M);
            float rawA = Mathf.Round((owner.transform.position.x - driver.OriginWorld.x) * sigma * ArtPixelsPerUnit - 0.5f);
            float a = Mathf.Clamp(rawA, L + margin, U - margin);
            float R = Mathf.Min(
                Mathf.Min(a - L, U - a),
                Mathf.Min(Mathf.Max(7f, Mathf.Floor(0.30f * H)), maxR));
            float maxGatherR = condenseTier >= EntryPresentationShaderIds.GridCondenseBloodVortexBurst
                ? (isBoss ? 68f : 52f)
                : condenseTier == EntryPresentationShaderIds.GridCondenseBloodSurge
                    ? (isBoss ? 62f : 46f)
                    : (isBoss ? 50f : 36f);
            float gatherScale = condenseTier >= EntryPresentationShaderIds.GridCondenseBloodVortexBurst
                ? 0.98f
                : condenseTier == EntryPresentationShaderIds.GridCondenseBloodSurge
                    ? 0.86f
                    : 0.62f;
            float gatherMin = condenseTier >= EntryPresentationShaderIds.GridCondenseBloodVortexBurst
                ? Mathf.Max(26f, R + 10f)
                : condenseTier == EntryPresentationShaderIds.GridCondenseBloodSurge
                    ? Mathf.Max(24f, R + 8f)
                    : Mathf.Max(18f, R + 4f);
            float gatherR = includeCondense
                ? Mathf.Clamp(Mathf.Floor(Mathf.Max(gatherScale * W, gatherScale * H) + 0.5f), gatherMin, maxGatherR)
                : R;

            if (!seedLocked)
            {
                Vector3 root = owner.transform.position;
                int raw = Mathf.RoundToInt(root.x * ArtPixelsPerUnit)
                        + 3 * Mathf.RoundToInt(root.y * ArtPixelsPerUnit)
                        + cols
                        + 5 * rows;
                frozenSeed = ((raw % 7) + 7) % 7;
                seedLocked = true;
            }

            currentLeftEdge = (G - W) * 0.5f;
            currentRightEdge = (G + W) * 0.5f;
            currentTrueH = Mathf.Max(0f, ArtPixelsPerUnit * bodyBounds.size.y);
            currentA = a;
            currentR = R;
            currentGatherR = gatherR;
            currentSigma = sigma;
            currentCenterZ = bodyBounds.center.z;
            currentOriginWorld = driver.OriginWorld;
            lastAppliedRMinus = gatherR;
            lastAppliedRPlus = gatherR;
            lastScreenClip = new Vector4(0f, 1f, 0f, 0f);

            RegisterEntryView();

            // Depth offsets relative to bodyBounds.center.z (Back behind body, Front in front of body).
            float zBackRel = bodyBounds.extents.z + 0.015f;
            float zFrontRel = -(bodyBounds.extents.z + 0.045f);

            var viewTransform = renderer.transform;
            viewTransform.SetPositionAndRotation(
                new Vector3(driver.OriginWorld.x, driver.OriginWorld.y, bodyBounds.center.z),
                Quaternion.identity);
            viewTransform.localScale = new Vector3(sigma * cell, cell, 1f);

            // Tighten per-instance bounds in local cell units to exact overlay + blood condense envelope.
            float invK = 1f / k;
            float boundR = includeCondense ? gatherR : R;
            float minX = (a - boundR - 10f) * invK;
            float maxX = (a + boundR + 10f) * invK;
            float minY = -2f * invK;
            float maxY = (H + (includeCondense ? 20f : 3f)) * invK;
            float depthSpan = (bodyBounds.extents.z + 0.15f) * 2f;
            renderer.localBounds = new Bounds(
                new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, 0f),
                new Vector3(Mathf.Max(0.5f, maxX - minX), Mathf.Max(0.5f, maxY - minY), Mathf.Max(0.5f, depthSpan)));

            properties.Clear();
            properties.SetFloat(EntryPresentationShaderIds.ChunkMode, 1f);
            properties.SetFloat(EntryPresentationShaderIds.TechStyle, 1f);
            properties.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            properties.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            properties.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);
            properties.SetFloat(EntryPresentationShaderIds.Progress, progress);
            properties.SetColor(EntryPresentationShaderIds.Tint, spriteOwner ? spriteOwner.color : Color.white);
            properties.SetVector(EntryPresentationShaderIds.EntryGridState, driver.CurrentState);
            properties.SetVector(EntryPresentationShaderIds.EntryGridBounds, driver.CurrentBounds);
            properties.SetVector(EntryPresentationShaderIds.EntryGridTiming, driver.CurrentTiming);
            properties.SetVector(EntryPresentationShaderIds.GridFx, new Vector4(zBackRel, zFrontRel, a, R));
            properties.SetVector(EntryPresentationShaderIds.SpriteRect, new Vector4(W, H, k, gatherR));
            properties.SetVector(EntryPresentationShaderIds.BodyRect, new Vector4(lastAppliedRMinus, lastAppliedRPlus, frozenSeed, 1f));
            properties.SetVector(EntryPresentationShaderIds.UvBasis, lastScreenClip);
            EntryPresentationShaderIds.ApplyPaletteWithBlueCap(properties, palette);

            renderer.SetPropertyBlock(properties);
            renderer.enabled = true;
        }

        private void WriteCameraClamp(float rMinus, float rPlus, float clipMinNormX, float clipMaxNormX, bool clipActive)
        {
            if (disposed || !renderer) return;
            lastAppliedRMinus = rMinus;
            lastAppliedRPlus = rPlus;
            lastScreenClip = new Vector4(clipMinNormX, clipMaxNormX, clipActive ? 1f : 0f, 0f);
            properties.SetVector(EntryPresentationShaderIds.BodyRect, new Vector4(rMinus, rPlus, frozenSeed, 1f));
            properties.SetVector(EntryPresentationShaderIds.UvBasis, lastScreenClip);
            renderer.SetPropertyBlock(properties);
        }

        private void RegisterEntryView()
        {
            if (entryRegistered) return;
            activeEntryViews.Add(this);
            entryRegistered = true;
            RegisterCameraHookIfNeeded();
        }

        private void UnregisterEntryView()
        {
            if (!entryRegistered) return;
            entryRegistered = false;
            activeEntryViews.Remove(this);
            if (activeEntryViews.Count == 0)
            {
                scratchProjections.Clear();
                UnregisterCameraHook();
            }
        }

        private void DisableView()
        {
            UnregisterEntryView();
            if (renderer) renderer.enabled = false;
        }

        private void SyncRendererMeta()
        {
            renderer.gameObject.layer = owner.gameObject.layer;
            renderer.sortingLayerID = owner.sortingLayerID;
            bool pureBloodForeground = renderer.sharedMaterial
                && EntryPresentationShaderIds.ReadGridStyle(renderer.sharedMaterial) == EntryPresentationShaderIds.GridStylePureBlood;
            renderer.sortingOrder = pureBloodForeground ? owner.sortingOrder + 1 : owner.sortingOrder - 1;
            renderer.renderingLayerMask = owner.renderingLayerMask;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            UnregisterEntryView();
            if (renderer)
            {
                if (Application.isPlaying) Object.Destroy(renderer.gameObject);
                else Object.DestroyImmediate(renderer.gameObject);
            }
        }
    }
}
