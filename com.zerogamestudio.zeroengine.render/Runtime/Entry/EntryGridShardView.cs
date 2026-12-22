using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Zero-CPU-cut, zero-vertex-upload GPU entry VFX view paired with EntryGridBodyDriver.
    /// Reuses a single static resident Mesh (32x32 or 48x48 grid cell shards + 48 procedural GPU particle quads
    /// ordered back-to-front: back ground rift/embers -> grid cell shards -> front ground rift/embers/crown sparks),
    /// eliminating CPU ParticleSystem.Simulate overhead while keeping 1 draw call per active actor.
    /// </summary>
    public sealed class EntryGridShardView : IDisposable
    {
        public const string ViewName = "ZeroEngine entry grid shards";

        private const int StandardGridTier = 32;
        private const int LargeGridTier = 48;
        public const int ProceduralParticleQuadCount = 48;

        private static Mesh standardGridMesh;
        private static Mesh largeGridMesh;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetSharedMeshes()
        {
            ReleaseMesh(ref standardGridMesh);
            ReleaseMesh(ref largeGridMesh);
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

        private static Mesh GetSharedGridMesh(int cols, int rows)
        {
            int maxDim = Mathf.Max(cols, rows);
            if (maxDim <= StandardGridTier)
                return standardGridMesh ? standardGridMesh : standardGridMesh = BuildSharedGridMesh(StandardGridTier);
            if (maxDim <= LargeGridTier)
                return largeGridMesh ? largeGridMesh : largeGridMesh = BuildSharedGridMesh(LargeGridTier);
            return null;
        }

        private static Mesh BuildSharedGridMesh(int dimension)
        {
            int gridQuadCount = dimension * dimension;
            int totalQuadCount = gridQuadCount + ProceduralParticleQuadCount;
            int vertCount = totalQuadCount * 4;
            int idxCount = totalQuadCount * 6;
            var positions = new Vector3[vertCount];
            var pieces = new Vector4[vertCount];
            var corners = new Vector2[vertCount];
            var indices = new int[idxCount];

            int v = 0;
            int t = 0;

            void EmitQuad(Vector3 center, Vector4 piece)
            {
                positions[v] = center; pieces[v] = piece; corners[v] = new Vector2(0f, 0f);
                positions[v + 1] = center; pieces[v + 1] = piece; corners[v + 1] = new Vector2(1f, 0f);
                positions[v + 2] = center; pieces[v + 2] = piece; corners[v + 2] = new Vector2(1f, 1f);
                positions[v + 3] = center; pieces[v + 3] = piece; corners[v + 3] = new Vector2(0f, 1f);

                indices[t] = v;
                indices[t + 1] = v + 2;
                indices[t + 2] = v + 1;
                indices[t + 3] = v;
                indices[t + 4] = v + 3;
                indices[t + 5] = v + 2;
                v += 4;
                t += 6;
            }

            // Deterministic transparent index order:
            // 1) Back-layer ground rift / rising embers / crown sparks (front = 0)
            // 2) Original silhouette cell shards (piece.z = 0, drawn at zBack)
            // 3) Front-layer ground rift / rising embers / crown sparks (front = 1, drawn at zFront)
            for (int front = 0; front <= 1; front++)
            {
                if (front == 1)
                {
                    for (int y = 0; y < dimension; y++)
                    {
                        for (int x = 0; x < dimension; x++)
                        {
                            EmitQuad(new Vector3(x + 0.5f, y + 0.5f, 0f), new Vector4(x, y, 0f, 0f));
                        }
                    }
                }

                for (int role = 1; role <= 3; role++)
                {
                    int pairs = role == 1 ? 2 : role == 2 ? 16 : 6;
                    for (int j = 0; j < pairs; j++)
                    {
                        for (int side = 0; side < 2; side++)
                        {
                            int b = j % 8;
                            bool fg = role == 1
                                ? j == 1
                                : role == 2
                                    ? b < 6 && (b + side + j / 8) % 3 == 0
                                    : j == 0 || j == 3;
                            if (fg != (front == 1)) continue;
                            EmitQuad(new Vector3(dimension * 0.5f, dimension * 0.5f, 0f),
                                new Vector4(j, side * 2 - 1, role, front));
                        }
                    }
                }
            }

            var mesh = new Mesh
            {
                name = "ZeroEngine Entry Grid Shards " + dimension + "x" + dimension,
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(positions);
            mesh.SetUVs(2, pieces);
            mesh.SetUVs(5, corners);
            mesh.SetTriangles(indices, 0, false);
            // Generous local bounds (in cell units; Z spans thick multi-layer models) prevent frustum culling.
            mesh.bounds = new Bounds(
                new Vector3(dimension * 0.5f, dimension * 0.5f, 0f),
                new Vector3(dimension * 5f, dimension * 4f, 16f));
            mesh.UploadMeshData(markNoLongerReadable: true);
            return mesh;
        }

        private readonly Renderer owner;
        private readonly SpriteRenderer spriteOwner;
        private readonly EntryGridBodyDriver driver;
        private readonly MeshFilter meshFilter;
        private readonly MeshRenderer renderer;
        private readonly MaterialPropertyBlock properties = new();
        private readonly float frozenFxSeed;
        private bool disposed;

        private Texture cachedTexture;
        private Sprite cachedSprite;
        private Vector2 cachedSpriteUvOrigin;
        private Vector2 cachedSpriteDuDx;
        private Vector2 cachedSpriteDuDy;
        private Vector4 cachedSafeUvRect;
        private bool cachedSpriteAffineValid;

        public MeshRenderer ShardRenderer => renderer;

        public static EntryGridShardView TryCreate(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial)
        {
            if (!owner || driver == null || !styleMaterial || !EntryPresentationShaderIds.SupportsFragments(styleMaterial))
                return null;
            if (!driver.HasLockedGeometry) return null;
            var mesh = GetSharedGridMesh(driver.GridCols, driver.GridRows);
            if (!mesh) return null;
            return new EntryGridShardView(owner, driver, styleMaterial, mesh);
        }

        private EntryGridShardView(Renderer owner, EntryGridBodyDriver driver, Material styleMaterial, Mesh sharedMesh)
        {
            this.owner = owner;
            spriteOwner = owner as SpriteRenderer;
            this.driver = driver;
            Vector3 p = owner.transform.position;
            frozenFxSeed = Mathf.Repeat(
                Mathf.Floor(p.x * 16f) * 0.371f + Mathf.Floor(p.y * 16f) * 0.619f + 0.137f,
                1f);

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
        /// Updates shard + procedural GPU particle view transform and MPB from either a live SpriteRenderer
        /// or a GPU-copied MeshPoseProjection snapshot. After ShardCutoff (.68), skips UV/projection work
        /// while keeping rising embers and crown lock-in sparks alive until SettleAt (.94).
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

            var mesh = GetSharedGridMesh(driver.GridCols, driver.GridRows);
            if (!mesh)
            {
                renderer.enabled = false;
                return;
            }
            if (meshFilter.sharedMesh != mesh) meshFilter.sharedMesh = mesh;

            bool needsCellShards = progress < driver.ShardCutoff;
            Texture texture = null;
            Vector2 uvOrigin = default;
            Vector4 uvBasis = default;
            Vector4 safeUvRect = Vector4.zero;
            bool hasShardTexture = needsCellShards &&
                TryBindUvMapping(projection, out texture, out uvOrigin, out uvBasis, out safeUvRect);

            SyncRendererMeta();
            float cell = Mathf.Max(0.0001f, driver.CellWorldSize);
            float sigma = driver.FacingSign;
            Bounds bodyBounds = driver.BodyBoundsWorld;
            float zBack = bodyBounds.max.z + 0.015f;
            float zFront = bodyBounds.min.z - 0.015f;
            float dz = zFront - zBack; // Strictly negative: puts front particles in front of body, back particles behind.

            float anchorCellX = Mathf.Clamp(
                (owner.transform.position.x - driver.OriginWorld.x) * sigma / cell,
                0f,
                driver.GridCols);
            float heightInCells = Mathf.Max(1f, bodyBounds.size.y / cell);

            var viewTransform = renderer.transform;
            viewTransform.SetPositionAndRotation(new Vector3(driver.OriginWorld.x, driver.OriginWorld.y, zBack), Quaternion.identity);
            viewTransform.localScale = new Vector3(sigma * cell, cell, 1f);

            properties.Clear();
            if (hasShardTexture && texture)
                properties.SetTexture(EntryPresentationShaderIds.MainTex, texture);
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
            properties.SetVector(EntryPresentationShaderIds.GridFx, new Vector4(dz, anchorCellX, heightInCells, frozenFxSeed));
            properties.SetVector(EntryPresentationShaderIds.SpriteRect, new Vector4(uvOrigin.x, uvOrigin.y, 0f, 0f));
            properties.SetVector(EntryPresentationShaderIds.UvBasis, uvBasis);
            properties.SetVector(EntryPresentationShaderIds.BodyRect, hasShardTexture ? safeUvRect : Vector4.zero);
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

        private bool TryBindUvMapping(MeshPoseProjection projection, out Texture texture, out Vector2 uvOrigin, out Vector4 uvBasis, out Vector4 safeUvRect)
        {
            texture = null;
            uvOrigin = default;
            uvBasis = default;
            safeUvRect = default;

            if (projection != null)
            {
                var projRenderer = projection.Renderer;
                var projSprite = projRenderer ? projRenderer.sprite : null;
                if (!projSprite || !projSprite.texture) return false;
                texture = projSprite.texture;
                float texW = Mathf.Max(1f, texture.width);
                float texH = Mathf.Max(1f, texture.height);
                float worldW = projSprite.rect.width / Mathf.Max(0.0001f, projSprite.pixelsPerUnit);
                float worldH = projSprite.rect.height / Mathf.Max(0.0001f, projSprite.pixelsPerUnit);
                if (worldW < 0.0001f || worldH < 0.0001f) return false;

                Vector3 center = projection.WorldBounds.center;
                float minX = center.x - worldW * 0.5f;
                float minY = center.y - worldH * 0.5f;
                float cell = driver.CellWorldSize;
                float sigma = driver.FacingSign;
                Vector2 a = driver.OriginWorld;

                uvOrigin = new Vector2((a.x - minX) / worldW, (a.y - minY) / worldH);
                uvBasis = new Vector4(sigma * cell / worldW, 0f, 0f, cell / worldH);
                safeUvRect = new Vector4(0.5f / texW, 0.5f / texH, 1f - 0.5f / texW, 1f - 0.5f / texH);
                return true;
            }

            if (!spriteOwner || !spriteOwner.sprite || !spriteOwner.sprite.texture)
                return false;

            var sprite = spriteOwner.sprite;
            // Tight-packed SpriteAtlases can interleave neighbor sprites inside the UV bounding rectangle;
            // skip cell shards rather than sampling neighbor bleed while keeping procedural particles & grid body intact.
            if (sprite.packed && sprite.packingMode == SpritePackingMode.Tight)
                return false;

            EnsureSpriteAffine(sprite);
            if (!cachedSpriteAffineValid || !cachedTexture) return false;

            texture = cachedTexture;
            safeUvRect = cachedSafeUvRect;

            Transform tr = spriteOwner.transform;
            float z = tr.position.z;
            Vector2 origin = driver.OriginWorld;
            float stepX = driver.FacingSign * driver.CellWorldSize;
            float stepY = driver.CellWorldSize;

            Vector3 l0 = tr.InverseTransformPoint(new Vector3(origin.x, origin.y, z));
            Vector3 l1x = tr.InverseTransformPoint(new Vector3(origin.x + stepX, origin.y, z));
            Vector3 l1y = tr.InverseTransformPoint(new Vector3(origin.x, origin.y + stepY, z));
            if (spriteOwner.flipX) { l0.x = -l0.x; l1x.x = -l1x.x; l1y.x = -l1y.x; }
            if (spriteOwner.flipY) { l0.y = -l0.y; l1x.y = -l1x.y; l1y.y = -l1y.y; }

            uvOrigin = cachedSpriteUvOrigin + cachedSpriteDuDx * l0.x + cachedSpriteDuDy * l0.y;
            Vector2 uvX = cachedSpriteUvOrigin + cachedSpriteDuDx * l1x.x + cachedSpriteDuDy * l1x.y;
            Vector2 uvY = cachedSpriteUvOrigin + cachedSpriteDuDx * l1y.x + cachedSpriteDuDy * l1y.y;
            Vector2 duCellX = uvX - uvOrigin;
            Vector2 duCellY = uvY - uvOrigin;
            uvBasis = new Vector4(duCellX.x, duCellX.y, duCellY.x, duCellY.y);
            return true;
        }

        private void EnsureSpriteAffine(Sprite sprite)
        {
            if (cachedSprite == sprite && cachedTexture == sprite.texture) return;
            cachedSprite = sprite;
            cachedTexture = sprite.texture;
            cachedSpriteAffineValid = false;

            var vertices = sprite.vertices;
            var uvs = sprite.uv;
            var triangles = sprite.triangles;
            if (vertices == null || uvs == null || triangles == null || vertices.Length < 3 || uvs.Length != vertices.Length)
                return;

            float minU = float.PositiveInfinity, minV = float.PositiveInfinity;
            float maxU = float.NegativeInfinity, maxV = float.NegativeInfinity;
            for (int i = 0; i < uvs.Length; i++)
            {
                Vector2 u = uvs[i];
                if (u.x < minU) minU = u.x;
                if (u.y < minV) minV = u.y;
                if (u.x > maxU) maxU = u.x;
                if (u.y > maxV) maxV = u.y;
            }

            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                Vector2 va = vertices[a];
                Vector2 ab = vertices[b] - va;
                Vector2 ac = vertices[c] - va;
                float det = ab.x * ac.y - ab.y * ac.x;
                if (Mathf.Abs(det) < 0.000001f) continue;

                Vector2 ua = uvs[a];
                Vector2 ub = uvs[b] - ua;
                Vector2 uc = uvs[c] - ua;
                cachedSpriteDuDx = (ub * ac.y - uc * ab.y) / det;
                cachedSpriteDuDy = (uc * ab.x - ub * ac.x) / det;
                cachedSpriteUvOrigin = ua - cachedSpriteDuDx * va.x - cachedSpriteDuDy * va.y;

                float halfTexelU = cachedTexture && cachedTexture.width > 0 ? 0.5f / cachedTexture.width : 0f;
                float halfTexelV = cachedTexture && cachedTexture.height > 0 ? 0.5f / cachedTexture.height : 0f;
                cachedSafeUvRect = new Vector4(minU + halfTexelU, minV + halfTexelV, maxU - halfTexelU, maxV - halfTexelV);
                cachedSpriteAffineValid = cachedSafeUvRect.z > cachedSafeUvRect.x && cachedSafeUvRect.w > cachedSafeUvRect.y;
                return;
            }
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
