using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Zero-CPU-cut, zero-texture-sample procedural GPU blood-condensation VFX view paired with EntryGridBodyDriver.
    /// Draws a unified 232-quad (928 vertices, 1392 indices, 1 draw call) static shared Mesh combining up to 200
    /// velocity-aligned 48-PPU inward-swirling blood droplets (Back + Front layered, scaled continuously by body size)
    /// and 32 Beat-2 grid-synchronized arterial feed droplets, with per-camera screen-space neighbor clamping.
    /// </summary>
    public sealed class EntryGridShardView : IDisposable
    {
        public const string ViewName = "ZeroEngine entry grid shards";
        public const int Beat1BloodQuadCount = 200;
        public const int Beat2BandQuadCount = 32;
        public const int TotalQuadCount = Beat1BloodQuadCount + Beat2BandQuadCount;
        public const int TotalVertexCount = TotalQuadCount * 4;
        public const int TotalIndexCount = TotalQuadCount * 6;
        private const float ArtPixelsPerUnit = 48f;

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
            for (int i = activeEntryViews.Count - 1; i >= 0; i--)
                activeEntryViews[i]?.Dispose();
            activeEntryViews.Clear();
            scratchProjections.Clear();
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

        private static void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera) =>
            ApplyNeighborClampForCamera(camera);

        /// <summary>
        /// Computes camera-isolated pairwise screen-space horizontal safe bounds across all active entry views
        /// for the given camera so droplets stay strictly inside each actor's safe lane without bleeding onto
        /// neighbors or mutating other cameras' state.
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
                    if (!v.isOccluding) continue;
                    if ((mask & (1 << v.owner.gameObject.layer)) == 0) continue;
                    if (!TryProjectView(camera, nearClip, v, out var proj))
                    {
                        v.WriteCameraClamp(v.currentGatherR, v.currentGatherR, 0f, 1f, false);
                        continue;
                    }
                    scratchProjections.Add(proj);
                }

                int count = scratchProjections.Count;
                for (int i = 0; i < count; i++)
                    ApplyClampForProjectedView(i, targetWidth);
            }
            finally
            {
                scratchProjections.Clear();
            }
        }

        private static void ApplyClampForProjectedView(int index, float targetWidth)
        {
            var pI = scratchProjections[index];
            var v = pI.View;
            if (!v.renderer.enabled) return;

            float maxRightDist = float.PositiveInfinity;
            float maxLeftDist = float.PositiveInfinity;
            bool axisOverlapped = false;

            for (int j = 0; j < scratchProjections.Count; j++)
            {
                if (index == j) continue;
                var pJ = scratchProjections[j];
                if (pI.MinY > pJ.MaxY || pJ.MinY > pI.MaxY) continue;

                if (pJ.MinX <= pI.AxisScreenX && pI.AxisScreenX <= pJ.MaxX)
                {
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

            float rRightArt = ComputeArtRadius(maxRightDist, axisOverlapped, pI.MaxPxPerArtX, v.currentGatherR);
            float rLeftArt = ComputeArtRadius(maxLeftDist, axisOverlapped, pI.MaxPxPerArtX, v.currentGatherR);
            float effPlus = Mathf.Clamp(pI.PlusIsScreenRight ? rRightArt : rLeftArt, 0f, v.currentGatherR);
            float effMinus = Mathf.Clamp(pI.PlusIsScreenRight ? rLeftArt : rRightArt, 0f, v.currentGatherR);

            bool clipActive = axisOverlapped
                || !float.IsPositiveInfinity(maxLeftDist)
                || !float.IsPositiveInfinity(maxRightDist);
            float clipMinNormX = axisOverlapped
                ? 1f
                : (!clipActive || float.IsPositiveInfinity(maxLeftDist) ? 0f : Mathf.Clamp01((pI.AxisScreenX - maxLeftDist) / targetWidth));
            float clipMaxNormX = axisOverlapped
                ? 0f
                : (!clipActive || float.IsPositiveInfinity(maxRightDist) ? 1f : Mathf.Clamp01((pI.AxisScreenX + maxRightDist) / targetWidth));

            v.WriteCameraClamp(effMinus, effPlus, clipMinNormX, clipMaxNormX, clipActive);
        }

        private static float ComputeArtRadius(float maxDist, bool axisOverlapped, float maxPxPerArtX, float gatherR) =>
            axisOverlapped
                ? 0f
                : float.IsPositiveInfinity(maxDist)
                    ? gatherR
                    : Mathf.Max(0f, Mathf.Floor(maxDist / maxPxPerArtX - 0.5f));

        private static bool TryProjectView(Camera camera, float nearClip, EntryGridShardView v, out ScreenProjection proj)
        {
            proj = default;
            float invPpu = 1f / ArtPixelsPerUnit;
            float sigma = v.currentSigma;
            float originX = v.currentOriginWorld.x;
            float botY = v.currentOriginWorld.y;
            float topY = botY + v.currentTrueH * invPpu;
            float z = v.currentCenterZ;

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

        private static Mesh GetSharedMesh() =>
            sharedCondenseMesh ? sharedCondenseMesh : sharedCondenseMesh = BuildSharedCondenseMesh();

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
            // Back Beat-1 blood droplets (w = 2) -> Back Beat-2 band droplets (w = 2) -> Front Beat-1 blood droplets (w = 3).
            for (int idx = 0; idx < Beat1BloodQuadCount; idx++)
                if (!IsFrontBloodDroplet(idx))
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(idx, BloodDropletTier(idx), 0f, 2f));

            for (int band = 0; band < 8; band++)
                for (int lane = 0; lane < 4; lane++)
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(band, lane, 1f, 2f));

            for (int idx = 0; idx < Beat1BloodQuadCount; idx++)
                if (IsFrontBloodDroplet(idx))
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(idx, BloodDropletTier(idx), 0f, 3f));

            var mesh = new Mesh
            {
                name = "ZeroEngine Entry Grid Blood Condense (232-Quad)",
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
        private readonly EntryGridBodyDriver driver;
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
        private float currentGatherR;
        private float currentSigma = 1f;
        private float currentCenterZ;
        private Vector2 currentOriginWorld;
        private bool isOccluding;
        private bool entryRegistered;
        private bool disposed;

        public MeshRenderer ShardRenderer => renderer;
        public float EffectiveRMinus => lastAppliedRMinus;
        public float EffectiveRPlus => lastAppliedRPlus;
        public Vector4 EffectiveScreenClip => lastScreenClip;

        public static EntryGridShardView TryCreate(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial)
        {
            if (!owner || driver == null || !EntryPresentationShaderIds.SupportsGpuEntryStyle(styleMaterial))
                return null;
            if (!driver.HasLockedGeometry || !EntryPresentationShaderIds.UsesGridCondense(styleMaterial))
                return null;
            var mesh = GetSharedMesh();
            return mesh ? new EntryGridShardView(owner, driver, styleMaterial, mesh) : null;
        }

        private EntryGridShardView(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial, Mesh sharedMesh)
        {
            this.owner = owner;
            this.driver = driver;

            var host = new GameObject(ViewName)
            {
                hideFlags = Application.isPlaying ? HideFlags.DontSaveInBuild : HideFlags.DontSave
            };
            host.AddComponent<MeshFilter>().sharedMesh = sharedMesh;
            renderer = host.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = styleMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            SyncRendererMeta();
        }

        /// <summary>
        /// Updates the procedural blood-condensation transform, tight local bounds, and MPB on the actor's
        /// exact 48-PPU art-pixel grid. Disables the MeshRenderer after ShardCutoff while keeping the actor
        /// registered as a neighbor occluder until SettleAt.
        /// </summary>
        public void Apply(float progress, VisualPalette palette = default)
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
            if (condenseTier <= EntryPresentationShaderIds.GridCondenseOff)
            {
                DisableView();
                return;
            }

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
            float maxGatherR = condenseTier >= EntryPresentationShaderIds.GridCondenseBloodSurge
                ? (isBoss ? 62f : 46f)
                : (isBoss ? 50f : 36f);
            float gatherScale = condenseTier >= EntryPresentationShaderIds.GridCondenseBloodSurge ? 0.86f : 0.62f;
            float gatherMin = condenseTier >= EntryPresentationShaderIds.GridCondenseBloodSurge
                ? Mathf.Max(24f, R + 8f)
                : Mathf.Max(18f, R + 4f);
            float gatherR = Mathf.Clamp(Mathf.Floor(Mathf.Max(gatherScale * W, gatherScale * H) + 0.5f), gatherMin, maxGatherR);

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
            currentGatherR = gatherR;
            currentSigma = sigma;
            currentCenterZ = bodyBounds.center.z;
            currentOriginWorld = driver.OriginWorld;
            lastAppliedRMinus = gatherR;
            lastAppliedRPlus = gatherR;
            lastScreenClip = new Vector4(0f, 1f, 0f, 0f);
            isOccluding = true;

            RegisterEntryView();

            if (progress >= driver.ShardCutoff)
            {
                renderer.enabled = false;
                return;
            }

            float zBackRel = bodyBounds.extents.z + 0.015f;
            float zFrontRel = -(bodyBounds.extents.z + 0.045f);

            var viewTransform = renderer.transform;
            viewTransform.SetPositionAndRotation(
                new Vector3(driver.OriginWorld.x, driver.OriginWorld.y, bodyBounds.center.z),
                Quaternion.identity);
            viewTransform.localScale = new Vector3(sigma * cell, cell, 1f);

            float invK = 1f / k;
            float minX = (a - gatherR - 10f) * invK;
            float maxX = (a + gatherR + 10f) * invK;
            float minY = -2f * invK;
            float maxY = (H + 20f) * invK;
            float depthSpan = (bodyBounds.extents.z + 0.15f) * 2f;
            renderer.localBounds = new Bounds(
                new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, 0f),
                new Vector3(Mathf.Max(0.5f, maxX - minX), Mathf.Max(0.5f, maxY - minY), Mathf.Max(0.5f, depthSpan)));

            properties.Clear();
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
            isOccluding = false;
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
            renderer.sortingOrder = owner.sortingOrder + 1;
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
