using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Zero-CPU-cut, zero-texture-sample 2-quad (8 vertices, 12 indices, 1 draw call) procedural GPU entry VFX view
    /// paired with EntryGridBodyDriver. Draws one Back plane (zBack) and one Front plane (zFront) ray-aligned to the
    /// actor's center Z plane on the exact 48-PPU art-pixel grid across 4 selectable styles (_GridStyle 1..4):
    /// 1 = RitualPillar, 2 = RiftSlash, 3 = BloodFlame, 4 = MatrixScan.
    /// </summary>
    public sealed class EntryGridShardView : IDisposable
    {
        public const string ViewName = "ZeroEngine entry grid shards";
        public const int OverlayQuadCount = 2;
        public const int OverlayVertexCount = OverlayQuadCount * 4;
        private const float ArtPixelsPerUnit = 48f;

        private static Mesh sharedOverlayMesh;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetSharedMeshes()
        {
            ReleaseMesh(ref sharedOverlayMesh);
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

        private static Mesh GetSharedOverlayMesh() =>
            sharedOverlayMesh ? sharedOverlayMesh : sharedOverlayMesh = BuildSharedOverlayMesh();

        private static Mesh BuildSharedOverlayMesh()
        {
            var positions = new Vector3[OverlayVertexCount];
            var pieces = new Vector4[OverlayVertexCount];
            var corners = new Vector2[OverlayVertexCount];
            var indices = new int[OverlayQuadCount * 6];

            // Deterministic transparent index order: Quad 0 = Back (w = 0), Quad 1 = Front (w = 1).
            for (int front = 0; front <= 1; front++)
            {
                int v = front * 4;
                int t = front * 6;
                var piece = new Vector4(0f, 0f, 1f, front);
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
            }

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

        private readonly Renderer owner;
        private readonly SpriteRenderer spriteOwner;
        private readonly EntryGridBodyDriver driver;
        private readonly MeshFilter meshFilter;
        private readonly MeshRenderer renderer;
        private readonly MaterialPropertyBlock properties = new();
        private bool disposed;

        public MeshRenderer ShardRenderer => renderer;

        public static EntryGridShardView TryCreate(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial)
        {
            if (!owner || driver == null || !styleMaterial || !EntryPresentationShaderIds.SupportsFragments(styleMaterial))
                return null;
            if (!driver.HasLockedGeometry) return null;
            var mesh = GetSharedOverlayMesh();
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
        /// Updates the 2-quad procedural VFX overlay transform, tight local bounds, and MPB on the actor's
        /// exact 48-PPU pixel grid. Runs zero texture reads and zero CPU particle updates.
        /// </summary>
        public void Apply(float progress, VisualPalette palette = default, MeshPoseProjection projection = null)
        {
            if (disposed || !renderer) return;
            if (!owner || !owner.enabled || !owner.gameObject.activeInHierarchy || owner.forceRenderingOff ||
                !driver.HasLockedGeometry || progress >= driver.SettleAt)
            {
                renderer.enabled = false;
                return;
            }

            var mesh = GetSharedOverlayMesh();
            if (!mesh)
            {
                renderer.enabled = false;
                return;
            }
            if (meshFilter.sharedMesh != mesh) meshFilter.sharedMesh = mesh;

            SyncRendererMeta();
            float cell = Mathf.Max(0.0001f, driver.CellWorldSize);
            float sigma = driver.FacingSign;
            Bounds bodyBounds = driver.BodyBoundsWorld;

            int k = Mathf.Max(2, Mathf.RoundToInt(ArtPixelsPerUnit * cell));
            float G = k * driver.GridCols;
            float W = Mathf.Max(8f, ArtPixelsPerUnit * bodyBounds.size.x);
            float H = Mathf.Max(16f, Mathf.Floor(ArtPixelsPerUnit * bodyBounds.size.y));
            float L = Mathf.Ceil((G - W) * 0.5f);
            float U = Mathf.Max(L + 8f, G - 1f - L);

            float rawA = Mathf.Round((owner.transform.position.x - driver.OriginWorld.x) * sigma * ArtPixelsPerUnit - 0.5f);
            float a = Mathf.Clamp(rawA, L, U);

            var mat = renderer.sharedMaterial;
            bool isBoss = mat && mat.HasProperty(EntryPresentationShaderIds.GridBoss) &&
                mat.GetFloat(EntryPresentationShaderIds.GridBoss) > 0.5f;
            float maxR = isBoss ? 30f : 22f;
            float maxTelegraphRx = isBoss ? 42f : 22f;
            float telegraphRx = Mathf.Clamp(Mathf.Round(0.34f * W), 6f, maxTelegraphRx);

            float halfSpan = Mathf.Min(a - L, U - a);
            float R;
            if (halfSpan < 7f)
            {
                a = Mathf.Round((L + U) * 0.5f);
                R = Mathf.Clamp(Mathf.Floor(0.28f * H), 7f, maxR);
            }
            else
            {
                R = Mathf.Clamp(Mathf.Floor(Mathf.Min(halfSpan, 0.30f * H)), 7f, maxR);
            }

            // Depth offsets relative to bodyBounds.center.z (Back behind body, Front in front of body).
            float zBackRel = bodyBounds.extents.z + 0.015f;
            float zFrontRel = -(bodyBounds.extents.z + 0.045f);

            var viewTransform = renderer.transform;
            viewTransform.SetPositionAndRotation(
                new Vector3(driver.OriginWorld.x, driver.OriginWorld.y, bodyBounds.center.z),
                Quaternion.identity);
            viewTransform.localScale = new Vector3(sigma * cell, cell, 1f);

            // Tighten per-instance bounds in local cell units to exact overlay + body-sized telegraph envelope.
            float invK = 1f / k;
            float envR = Mathf.Max(R, telegraphRx) + 5f;
            float minX = (a - envR) * invK;
            float maxX = (a + envR) * invK;
            float minY = -2f * invK;
            float maxY = (H + 6f) * invK;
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
            properties.SetVector(EntryPresentationShaderIds.SpriteRect, new Vector4(W, H, k, telegraphRx));
            EntryPresentationShaderIds.ApplyPaletteWithBlueCap(properties, palette);

            renderer.SetPropertyBlock(properties);
            renderer.enabled = true;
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
            if (renderer)
            {
                if (Application.isPlaying) Object.Destroy(renderer.gameObject);
                else Object.DestroyImmediate(renderer.gameObject);
            }
        }
    }
}
