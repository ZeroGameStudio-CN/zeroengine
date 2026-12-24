using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Zero-CPU-cut, zero-texture-sample procedural GPU entry VFX view paired with EntryGridBodyDriver.
    /// Draws either the 2-quad (8 vertices) Ritual/Rift/Flame/Matrix overlay, or when _GridCondense is enabled,
    /// a unified 34-quad (136 vertices, 204 indices, 1 draw call) static shared Mesh combining 32 handcrafted
    /// 48-PPU inward-converging pixel shards (8 Beat-1 opening + 24 Beat-2 grid-synchronized) with the 2-quad
    /// Back/Front RitualPillar overlay, plus lightweight per-camera screen-space neighbor clamping to prevent
    /// cross-actor bleed in dense waves.
    /// </summary>
    public sealed class EntryGridShardView : IDisposable
    {
        public const string ViewName = "ZeroEngine entry grid shards";
        public const int OverlayQuadCount = 2;
        public const int OverlayVertexCount = OverlayQuadCount * 4;
        public const int CondenseQuadCount = 32;
        public const int TotalQuadCount = OverlayQuadCount + CondenseQuadCount;
        public const int TotalVertexCount = TotalQuadCount * 4;
        public const int TotalIndexCount = TotalQuadCount * 6;
        private const float ArtPixelsPerUnit = 48f;

        private static Mesh sharedOverlayMesh;
        private static Mesh sharedCondenseMesh;
        private static readonly List<EntryGridShardView> activeCondenseViews = new(16);
        private static readonly List<ScreenProjection> scratchProjections = new(16);
        private static bool cameraHookRegistered;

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
            activeCondenseViews.Clear();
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
        /// Computes pairwise screen-space horizontal bounds across active condensing entry views for the given
        /// camera so shards stay strictly within each actor's silhouette lane and never bleed onto neighbors.
        /// </summary>
        public static void ApplyNeighborClampForCamera(Camera camera)
        {
            if (activeCondenseViews.Count == 0 || !camera) return;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;

            for (int i = activeCondenseViews.Count - 1; i >= 0; i--)
            {
                var v = activeCondenseViews[i];
                if (v == null || v.disposed || !v.renderer || !v.owner || !v.condenseRegistered)
                {
                    if (v != null) v.condenseRegistered = false;
                    activeCondenseViews.RemoveAt(i);
                }
            }
            if (activeCondenseViews.Count == 0)
            {
                UnregisterCameraHook();
                return;
            }

            scratchProjections.Clear();
            int mask = camera.cullingMask;
            float nearClip = camera.nearClipPlane;

            for (int i = 0; i < activeCondenseViews.Count; i++)
            {
                var v = activeCondenseViews[i];
                if (!v.renderer.enabled || !v.currentCondenseActive) continue;
                if ((mask & (1 << v.renderer.gameObject.layer)) == 0) continue;
                if (!TryProjectView(camera, nearClip, v, out var proj)) continue;
                scratchProjections.Add(proj);
            }

            int count = scratchProjections.Count;
            if (count == 0) return;

            bool isPrimary = camera.cameraType == CameraType.Game;

            for (int i = 0; i < count; i++)
            {
                var pI = scratchProjections[i];
                var v = pI.View;
                float maxRightDist = float.PositiveInfinity;
                float maxLeftDist = float.PositiveInfinity;

                for (int j = 0; j < count; j++)
                {
                    if (i == j) continue;
                    var pJ = scratchProjections[j];
                    if (pI.MinY > pJ.MaxY || pJ.MinY > pI.MaxY) continue;

                    if (pJ.MinX <= pI.AxisScreenX && pI.AxisScreenX <= pJ.MaxX)
                    {
                        if (pJ.CenterX > pI.AxisScreenX + 0.001f) maxRightDist = 0f;
                        else if (pJ.CenterX < pI.AxisScreenX - 0.001f) maxLeftDist = 0f;
                        else { maxRightDist = 0f; maxLeftDist = 0f; }
                    }
                    else if (pJ.CenterX > pI.AxisScreenX)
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

                float rRightArt = float.IsPositiveInfinity(maxRightDist)
                    ? v.currentR
                    : Mathf.Floor(maxRightDist / pI.MaxPxPerArtX);
                float rLeftArt = float.IsPositiveInfinity(maxLeftDist)
                    ? v.currentR
                    : Mathf.Floor(maxLeftDist / pI.MaxPxPerArtX);

                float candPlus = Mathf.Clamp(pI.PlusIsScreenRight ? rRightArt : rLeftArt, 0f, v.currentR);
                float candMinus = Mathf.Clamp(pI.PlusIsScreenRight ? rLeftArt : rRightArt, 0f, v.currentR);

                float effMinus, effPlus;
                if (isPrimary)
                {
                    v.tightenedRMinus = Mathf.Min(v.tightenedRMinus, candMinus);
                    v.tightenedRPlus = Mathf.Min(v.tightenedRPlus, candPlus);
                    effMinus = v.tightenedRMinus;
                    effPlus = v.tightenedRPlus;
                }
                else
                {
                    effMinus = Mathf.Min(v.tightenedRMinus, candMinus);
                    effPlus = Mathf.Min(v.tightenedRPlus, candPlus);
                }

                v.WriteCondenseBounds(effMinus, effPlus);
            }
        }

        private static bool TryProjectView(Camera camera, float nearClip, EntryGridShardView v, out ScreenProjection proj)
        {
            proj = default;
            float invPpu = 1f / ArtPixelsPerUnit;
            float sigma = v.currentSigma;
            float originX = v.currentOriginWorld.x;
            float botY = v.currentOriginWorld.y;
            float topY = botY + v.currentH * invPpu;
            float z = v.currentCenterZ;

            float worldL = originX + sigma * (v.currentL * invPpu);
            float worldU = originX + sigma * (v.currentU * invPpu);
            float worldAxis = originX + sigma * ((v.currentA + 0.5f) * invPpu);
            float worldPlus = originX + sigma * ((v.currentA + 1.5f) * invPpu);

            Vector3 sLB = camera.WorldToScreenPoint(new Vector3(worldL, botY, z));
            Vector3 sLT = camera.WorldToScreenPoint(new Vector3(worldL, topY, z));
            Vector3 sUB = camera.WorldToScreenPoint(new Vector3(worldU, botY, z));
            Vector3 sUT = camera.WorldToScreenPoint(new Vector3(worldU, topY, z));
            if (sLB.z <= nearClip || sLT.z <= nearClip || sUB.z <= nearClip || sUT.z <= nearClip)
                return false;

            Vector3 sAB = camera.WorldToScreenPoint(new Vector3(worldAxis, botY, z));
            Vector3 sAT = camera.WorldToScreenPoint(new Vector3(worldAxis, topY, z));
            Vector3 sPB = camera.WorldToScreenPoint(new Vector3(worldPlus, botY, z));
            Vector3 sPT = camera.WorldToScreenPoint(new Vector3(worldPlus, topY, z));

            float minX = Mathf.Min(Mathf.Min(sLB.x, sLT.x), Mathf.Min(sUB.x, sUT.x));
            float maxX = Mathf.Max(Mathf.Max(sLB.x, sLT.x), Mathf.Max(sUB.x, sUT.x));
            float minY = Mathf.Min(Mathf.Min(sLB.y, sLT.y), Mathf.Min(sUB.y, sUT.y));
            float maxY = Mathf.Max(Mathf.Max(sLB.y, sLT.y), Mathf.Max(sUB.y, sUT.y));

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

        private static Mesh BuildSharedCondenseMesh()
        {
            var positions = new Vector3[TotalVertexCount];
            var pieces = new Vector4[TotalVertexCount];
            var corners = new Vector2[TotalVertexCount];
            var indices = new int[TotalIndexCount];

            int v = 0, t = 0;
            // Deterministic transparent index order: Condense shards (w = 2) -> RitualPillar Back (w = 0) -> Front (w = 1).
            // 1) Beat 1 opening gather (8 quads: j in 0..3, side in {-1, +1})
            for (int j = 0; j < 4; j++)
            {
                EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(j, -1f, 0f, 2f));
                EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(j, 1f, 0f, 2f));
            }

            // 2) Beat 2 8-band grid-synchronized gather (24 quads: band in 0..7, lane in 0..2)
            for (int band = 0; band < 8; band++)
            {
                for (int lane = 0; lane < 3; lane++)
                    EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(band, lane, 1f, 2f));
            }

            // 3) RitualPillar Back & Front overlays
            EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(0f, 0f, 1f, 0f));
            EmitQuad(positions, pieces, corners, indices, ref v, ref t, new Vector4(0f, 0f, 1f, 1f));

            var mesh = new Mesh
            {
                name = "ZeroEngine Entry Grid Condense + Overlay (34-Quad)",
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
        private bool clampInitialized;
        private float tightenedRMinus;
        private float tightenedRPlus;
        private float currentL;
        private float currentU;
        private float currentA;
        private float currentR;
        private float currentH;
        private float currentSigma = 1f;
        private float currentCenterZ;
        private Vector2 currentOriginWorld;
        private bool currentCondenseActive;
        private bool condenseRegistered;
        private bool disposed;

        public MeshRenderer ShardRenderer => renderer;
        public float EffectiveRMinus => tightenedRMinus;
        public float EffectiveRPlus => tightenedRPlus;

        public static EntryGridShardView TryCreate(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial)
        {
            if (!owner || driver == null || !styleMaterial || !EntryPresentationShaderIds.SupportsFragments(styleMaterial))
                return null;
            if (!driver.HasLockedGeometry) return null;
            bool includeCondense = EntryPresentationShaderIds.UsesGridCondense(styleMaterial);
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
            bool includeCondense = EntryPresentationShaderIds.UsesGridCondense(mat);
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

            if (!clampInitialized)
            {
                tightenedRMinus = R;
                tightenedRPlus = R;
                clampInitialized = true;
            }
            else
            {
                tightenedRMinus = Mathf.Min(tightenedRMinus, R);
                tightenedRPlus = Mathf.Min(tightenedRPlus, R);
            }

            currentL = L;
            currentU = U;
            currentA = a;
            currentR = R;
            currentH = H;
            currentSigma = sigma;
            currentCenterZ = bodyBounds.center.z;
            currentOriginWorld = driver.OriginWorld;
            currentCondenseActive = includeCondense && progress < driver.ShardCutoff;

            if (currentCondenseActive) RegisterCondenseView();
            else UnregisterCondenseView();

            // Depth offsets relative to bodyBounds.center.z (Back behind body, Front in front of body).
            float zBackRel = bodyBounds.extents.z + 0.015f;
            float zFrontRel = -(bodyBounds.extents.z + 0.045f);

            var viewTransform = renderer.transform;
            viewTransform.SetPositionAndRotation(
                new Vector3(driver.OriginWorld.x, driver.OriginWorld.y, bodyBounds.center.z),
                Quaternion.identity);
            viewTransform.localScale = new Vector3(sigma * cell, cell, 1f);

            // Tighten per-instance bounds in local cell units to exact overlay + condense envelope.
            float invK = 1f / k;
            float minX = (a - R - 2f) * invK;
            float maxX = (a + R + 2f) * invK;
            float minY = -2f * invK;
            float maxY = (H + 3f) * invK;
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
            properties.SetVector(EntryPresentationShaderIds.SpriteRect, new Vector4(W, H, k, 0f));
            properties.SetVector(EntryPresentationShaderIds.BodyRect, new Vector4(tightenedRMinus, tightenedRPlus, frozenSeed, 1f));
            EntryPresentationShaderIds.ApplyPaletteWithBlueCap(properties, palette);

            renderer.SetPropertyBlock(properties);
            renderer.enabled = true;
        }

        private void WriteCondenseBounds(float rMinus, float rPlus)
        {
            if (disposed || !renderer) return;
            properties.SetVector(EntryPresentationShaderIds.BodyRect, new Vector4(rMinus, rPlus, frozenSeed, 1f));
            renderer.SetPropertyBlock(properties);
        }

        private void RegisterCondenseView()
        {
            if (condenseRegistered) return;
            activeCondenseViews.Add(this);
            condenseRegistered = true;
            RegisterCameraHookIfNeeded();
        }

        private void UnregisterCondenseView()
        {
            if (!condenseRegistered) return;
            condenseRegistered = false;
            activeCondenseViews.Remove(this);
            if (activeCondenseViews.Count == 0) UnregisterCameraHook();
        }

        private void DisableView()
        {
            currentCondenseActive = false;
            UnregisterCondenseView();
            if (renderer) renderer.enabled = false;
        }

        private void SyncRendererMeta()
        {
            renderer.gameObject.layer = owner.gameObject.layer;
            renderer.sortingLayerID = owner.sortingLayerID;
            renderer.sortingOrder = owner.sortingOrder - 1;
            renderer.renderingLayerMask = owner.renderingLayerMask;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            currentCondenseActive = false;
            UnregisterCondenseView();
            if (renderer)
            {
                if (Application.isPlaying) Object.Destroy(renderer.gameObject);
                else Object.DestroyImmediate(renderer.gameObject);
            }
        }
    }
}
