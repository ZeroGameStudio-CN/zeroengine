using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Batches transient 2D polyline ribbons that share the same material and sorting state
    /// into one dynamic MeshRenderer per batch key, collapsing hundreds of LineRenderers into
    /// a handful of draw calls with zero per-frame allocations after warmup.
    /// </summary>
    public static class DynamicRibbonBatch
    {
        private const int MaxVerticesPerUInt16Mesh = 65000;
        private const int MaxChunksPerKey = 256;
        internal const int MaxIdleFramesBeforePrune = 300;
        private const MeshUpdateFlags FastMeshFlags =
            MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices |
            MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly struct BatchKey : IEquatable<BatchKey>
        {
            public readonly Material Material;
            public readonly int SortingLayerId;
            public readonly int SortingOrder;
            public readonly int Layer;
            public readonly int ChunkIndex;
            private readonly int hash;

            public BatchKey(Material material, int sortingLayerId, int sortingOrder, int layer, int chunkIndex)
            {
                Material = material;
                SortingLayerId = sortingLayerId;
                SortingOrder = sortingOrder;
                Layer = layer;
                ChunkIndex = chunkIndex;
                unchecked
                {
                    int h = material is null ? 0 : RuntimeHelpers.GetHashCode(material);
                    h = (h * 397) ^ sortingLayerId;
                    h = (h * 397) ^ sortingOrder;
                    h = (h * 397) ^ layer;
                    h = (h * 397) ^ chunkIndex;
                    hash = h;
                }
            }

            public bool Equals(BatchKey other) =>
                ReferenceEquals(Material, other.Material) &&
                SortingLayerId == other.SortingLayerId &&
                SortingOrder == other.SortingOrder &&
                Layer == other.Layer &&
                ChunkIndex == other.ChunkIndex;

            public override bool Equals(object obj) => obj is BatchKey other && Equals(other);
            public override int GetHashCode() => hash;
        }

        private sealed class BatchBucket : IDisposable
        {
            public readonly BatchKey Key;
            public readonly GameObject Object;
            public readonly MeshFilter Filter;
            public readonly MeshRenderer Renderer;
            public readonly Mesh Mesh;

            public Vector3[] Vertices = new Vector3[512];
            public Vector2[] Uv0 = new Vector2[512];
            public Vector4[] Uv1 = new Vector4[512];
            public Color32[] Colors = new Color32[512];
            public int[] Indices = new int[1536];
            public int VertexCount;
            public int IndexCount;
            public bool HasUv1;
            public bool HasBounds;
            public Vector3 BoundsMin;
            public Vector3 BoundsMax;
            public bool UploadedNonEmpty;
            public int IdleFrames;
            public bool Uses32BitIndices;

            public BatchBucket(Transform parent, BatchKey key)
            {
                Key = key;
                Object = new GameObject($"DynamicRibbonBatch_{key.Material.name}_{key.SortingOrder}_{key.ChunkIndex}")
                {
                    hideFlags = Application.isPlaying
                        ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                        : HideFlags.HideAndDontSave,
                    layer = key.Layer
                };
                Object.transform.SetParent(parent, false);
                Filter = Object.AddComponent<MeshFilter>();
                Renderer = Object.AddComponent<MeshRenderer>();
                Renderer.sharedMaterial = key.Material;
                Renderer.sortingLayerID = key.SortingLayerId;
                Renderer.sortingOrder = key.SortingOrder;
                Renderer.shadowCastingMode = ShadowCastingMode.Off;
                Renderer.receiveShadows = false;
                Renderer.lightProbeUsage = LightProbeUsage.Off;
                Renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                Renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                Renderer.enabled = false;

                Mesh = new Mesh
                {
                    name = "ZeroEngine_DynamicRibbonBatch",
                    hideFlags = HideFlags.HideAndDontSave
                };
                Mesh.MarkDynamic();
                Filter.sharedMesh = Mesh;
            }

            public void EnsureCapacity(int addVertices, int addIndices)
            {
                int neededVerts = VertexCount + addVertices;
                if (neededVerts > Vertices.Length)
                {
                    int next = Mathf.Max(Vertices.Length * 2, neededVerts);
                    Array.Resize(ref Vertices, next);
                    Array.Resize(ref Uv0, next);
                    Array.Resize(ref Uv1, next);
                    Array.Resize(ref Colors, next);
                }

                int neededIndices = IndexCount + addIndices;
                if (neededIndices > Indices.Length)
                {
                    int next = Mathf.Max(Indices.Length * 2, neededIndices);
                    Array.Resize(ref Indices, next);
                }
            }

            public bool IsHandleValid => Key.Material && Object && Filter && Renderer && Mesh;

            public void Flush()
            {
                if (VertexCount == 0 || IndexCount == 0)
                {
                    if (UploadedNonEmpty)
                    {
                        Mesh.Clear(true);
                        Renderer.enabled = false;
                        UploadedNonEmpty = false;
                    }
                    IdleFrames++;
                    ResetFrame();
                    return;
                }

                IdleFrames = 0;
                bool need32Bit = VertexCount > 65535;
                if (need32Bit != Uses32BitIndices)
                {
                    Mesh.Clear(false);
                    Mesh.indexFormat = need32Bit ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    Uses32BitIndices = need32Bit;
                }
                else
                {
                    Mesh.Clear(true);
                }

                Mesh.SetVertices(Vertices, 0, VertexCount, FastMeshFlags);
                Mesh.SetUVs(0, Uv0, 0, VertexCount, FastMeshFlags);
                if (HasUv1)
                    Mesh.SetUVs(1, Uv1, 0, VertexCount, FastMeshFlags);
                Mesh.SetColors(Colors, 0, VertexCount, FastMeshFlags);
                Mesh.SetIndices(Indices, 0, IndexCount, MeshTopology.Triangles, 0, false);

                if (HasBounds)
                {
                    Vector3 center = (BoundsMin + BoundsMax) * 0.5f;
                    Vector3 size = (BoundsMax - BoundsMin) + new Vector3(0.5f, 0.5f, 1f);
                    Mesh.bounds = new Bounds(center, size);
                }
                else
                {
                    Mesh.RecalculateBounds();
                }

                Renderer.enabled = true;
                UploadedNonEmpty = true;
                ResetFrame();
            }

            private void ResetFrame()
            {
                VertexCount = 0;
                IndexCount = 0;
                HasUv1 = false;
                HasBounds = false;
            }

            public void Dispose()
            {
                if (Filter) Filter.sharedMesh = null;
                if (Mesh)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(Mesh);
                    else UnityEngine.Object.DestroyImmediate(Mesh);
                }
                if (Object)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(Object);
                    else UnityEngine.Object.DestroyImmediate(Object);
                }
            }
        }

        [DefaultExecutionOrder(31850)]
        private sealed class BatchDriver : MonoBehaviour
        {
            private void LateUpdate()
            {
                FlushAll();
            }

            private void OnDestroy()
            {
                if (ReferenceEquals(driver, this))
                    DisposeAll();
            }
        }

        private static readonly Dictionary<BatchKey, BatchBucket> Buckets = new(16);
        private static readonly List<BatchBucket> BucketList = new(16);
        private static readonly List<Action> FrameSubmitters = new(32);
        private static BatchDriver driver;
        private static bool sceneUnloadHookRegistered;
        private static float[] arcLengthScratch = new float[64];
        private static float[] segDirXScratch = new float[64];
        private static float[] segDirYScratch = new float[64];

        public static int ActiveBucketCount => BucketList.Count;
        internal static GameObject DriverObject => driver ? driver.gameObject : null;

        private static void EnsureScratchCapacity(int pointCount)
        {
            if (arcLengthScratch.Length >= pointCount &&
                segDirXScratch.Length >= pointCount &&
                segDirYScratch.Length >= pointCount)
            {
                return;
            }
            int current = Mathf.Max(arcLengthScratch.Length, Mathf.Max(segDirXScratch.Length, segDirYScratch.Length));
            int cap = Mathf.Max(current * 2, pointCount);
            if (arcLengthScratch.Length < cap) arcLengthScratch = new float[cap];
            if (segDirXScratch.Length < cap) segDirXScratch = new float[cap];
            if (segDirYScratch.Length < cap) segDirYScratch = new float[cap];
        }

#if UNITY_EDITOR
        private static bool playModeHookRegistered;

        private static void EnsureEditorPlayModeHook()
        {
            if (playModeHookRegistered) return;
            playModeHookRegistered = true;
            UnityEditor.EditorApplication.playModeStateChanged += state =>
            {
                if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode ||
                    state == UnityEditor.PlayModeStateChange.ExitingEditMode)
                {
                    DisposeAll();
                }
            };
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            DisposeAll();
            FrameSubmitters.Clear();
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= OnSceneUnloaded;
            sceneUnloadHookRegistered = false;
        }

        private static void EnsureSceneUnloadHook()
        {
            if (sceneUnloadHookRegistered) return;
            sceneUnloadHookRegistered = true;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= OnSceneUnloaded;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        private static void OnSceneUnloaded(UnityEngine.SceneManagement.Scene _)
        {
            PruneIdleBuckets(0);
        }

        public static void PruneIdleBuckets(int minIdleFrames = 0)
        {
            for (int i = BucketList.Count - 1; i >= 0; i--)
            {
                var bucket = BucketList[i];
                if (!bucket.IsHandleValid || (!bucket.UploadedNonEmpty && bucket.VertexCount == 0 && bucket.IdleFrames >= minIdleFrames))
                {
                    Buckets.Remove(bucket.Key);
                    bucket.Dispose();
                    BucketList.RemoveAt(i);
                }
            }
        }

        /// <summary>Registers a callback invoked right before ribbon meshes are built each LateUpdate.</summary>
        public static void RegisterSubmitter(Action callback)
        {
            if (callback == null) return;
            EnsureDriver();
            if (!FrameSubmitters.Contains(callback))
                FrameSubmitters.Add(callback);
        }

        public static void UnregisterSubmitter(Action callback)
        {
            if (callback == null) return;
            FrameSubmitters.Remove(callback);
        }

        /// <summary>Submits a 2D XY-plane polyline ribbon with linear start/end width, linear start/end color (interpolated by cumulative arc length matching SubmitPolyline), optional per-point alpha multipliers, and optional custom UV1.</summary>
        public static bool SubmitLinearPolyline(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Vector3[] points,
            int pointCount,
            float startWidth,
            float endWidth,
            Color startColor,
            Color endColor,
            Vector4 customUv1 = default,
            bool writeUv1 = false,
            float[] perPointAlphaScales = null)
        {
            if (!material || points == null || pointCount < 2 || pointCount > points.Length)
                return false;
            if (startWidth <= 0f && endWidth <= 0f)
                return false;
            if (startColor.a <= 0.0005f && endColor.a <= 0.0005f)
                return false;

            int addVerts = pointCount * 2;
            int addIndices = (pointCount - 1) * 6;
            var bucket = GetOrCreateBucket(material, sortingLayerId, sortingOrder, layer, addVerts);
            if (bucket == null) return false;

            bucket.EnsureCapacity(addVerts, addIndices);
            EnsureScratchCapacity(pointCount);

            float totalLen = 0f;
            arcLengthScratch[0] = 0f;
            float lastDirX = 1f;
            float lastDirY = 0f;
            for (int i = 1; i < pointCount; i++)
            {
                float dx = points[i].x - points[i - 1].x;
                float dy = points[i].y - points[i - 1].y;
                float dz = points[i].z - points[i - 1].z;
                float sqr2D = dx * dx + dy * dy;
                if (sqr2D > 1e-10f)
                {
                    float inv2D = 1f / Mathf.Sqrt(sqr2D);
                    lastDirX = dx * inv2D;
                    lastDirY = dy * inv2D;
                }
                float sqr3D = sqr2D + dz * dz;
                if (sqr3D > 1e-12f)
                    totalLen += Mathf.Sqrt(sqr3D);
                segDirXScratch[i - 1] = lastDirX;
                segDirYScratch[i - 1] = lastDirY;
                arcLengthScratch[i] = totalLen;
            }
            float invTotalLen = totalLen > 1e-6f ? 1f / totalLen : 0f;
            float invCountMinus1 = 1f / (pointCount - 1);

            int baseVert = bucket.VertexCount;
            var verts = bucket.Vertices;
            var uv0 = bucket.Uv0;
            var uv1 = bucket.Uv1;
            var colors = bucket.Colors;
            var indices = bucket.Indices;

            Vector3 minB = bucket.HasBounds ? bucket.BoundsMin : points[0];
            Vector3 maxB = bucket.HasBounds ? bucket.BoundsMax : points[0];

            float sr = startColor.r * 255f, sg = startColor.g * 255f, sb = startColor.b * 255f, sa = startColor.a * 255f;
            float dr = (endColor.r - startColor.r) * 255f;
            float dg = (endColor.g - startColor.g) * 255f;
            float db = (endColor.b - startColor.b) * 255f;
            float da = (endColor.a - startColor.a) * 255f;
            float dw = endWidth - startWidth;
            bool hasAlphaScales = perPointAlphaScales != null && perPointAlphaScales.Length >= pointCount;
            int lastPoint = pointCount - 1;

            for (int i = 0; i < pointCount; i++)
            {
                Vector3 p = points[i];
                float tx, ty;
                if (i == 0)
                {
                    tx = segDirXScratch[0];
                    ty = segDirYScratch[0];
                }
                else if (i == lastPoint)
                {
                    tx = segDirXScratch[lastPoint - 1];
                    ty = segDirYScratch[lastPoint - 1];
                }
                else
                {
                    tx = segDirXScratch[i - 1] + segDirXScratch[i];
                    ty = segDirYScratch[i - 1] + segDirYScratch[i];
                    float sqr = tx * tx + ty * ty;
                    if (sqr > 1e-8f)
                    {
                        float inv = 1f / Mathf.Sqrt(sqr);
                        tx *= inv;
                        ty *= inv;
                    }
                    else
                    {
                        tx = segDirXScratch[i - 1];
                        ty = segDirYScratch[i - 1];
                    }
                }

                float u = invTotalLen > 0f ? arcLengthScratch[i] * invTotalLen : i * invCountMinus1;
                float halfW = 0.5f * (startWidth + dw * u);
                float nx = -ty * halfW;
                float ny = tx * halfW;

                float lx = p.x + nx, ly = p.y + ny, lz = p.z;
                float rx = p.x - nx, ry = p.y - ny;

                int vi = baseVert + (i << 1);
                verts[vi] = new Vector3(lx, ly, lz);
                verts[vi + 1] = new Vector3(rx, ry, lz);
                uv0[vi] = new Vector2(u, 0f);
                uv0[vi + 1] = new Vector2(u, 1f);
                if (writeUv1)
                {
                    uv1[vi] = customUv1;
                    uv1[vi + 1] = customUv1;
                }
                else
                {
                    uv1[vi] = default;
                    uv1[vi + 1] = default;
                }

                float rf = sr + dr * u;
                float gf = sg + dg * u;
                float bf = sb + db * u;
                float af = sa + da * u;
                if (hasAlphaScales) af *= perPointAlphaScales[i];
                Color32 c32 = new Color32(
                    (byte)(rf <= 0f ? 0 : rf >= 255f ? 255 : (int)(rf + 0.5f)),
                    (byte)(gf <= 0f ? 0 : gf >= 255f ? 255 : (int)(gf + 0.5f)),
                    (byte)(bf <= 0f ? 0 : bf >= 255f ? 255 : (int)(bf + 0.5f)),
                    (byte)(af <= 0f ? 0 : af >= 255f ? 255 : (int)(af + 0.5f)));
                colors[vi] = c32;
                colors[vi + 1] = c32;

                if (lx < minB.x) minB.x = lx; else if (lx > maxB.x) maxB.x = lx;
                if (ly < minB.y) minB.y = ly; else if (ly > maxB.y) maxB.y = ly;
                if (lz < minB.z) minB.z = lz; else if (lz > maxB.z) maxB.z = lz;
                if (rx < minB.x) minB.x = rx; else if (rx > maxB.x) maxB.x = rx;
                if (ry < minB.y) minB.y = ry; else if (ry > maxB.y) maxB.y = ry;
            }

            int ii = bucket.IndexCount;
            for (int i = 0; i < lastPoint; i++)
            {
                int v0 = baseVert + (i << 1);
                int v1 = v0 + 1;
                int v2 = v0 + 2;
                int v3 = v0 + 3;
                indices[ii++] = v0;
                indices[ii++] = v2;
                indices[ii++] = v1;
                indices[ii++] = v1;
                indices[ii++] = v2;
                indices[ii++] = v3;
            }

            bucket.VertexCount += addVerts;
            bucket.IndexCount = ii;
            bucket.HasUv1 |= writeUv1;
            bucket.HasBounds = true;
            bucket.BoundsMin = minB;
            bucket.BoundsMax = maxB;
            return true;
        }

        /// <summary>Submits a 2D XY-plane polyline ribbon with linear start/end color and optional custom UV1.</summary>
        public static bool SubmitPolyline(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Vector3[] points,
            int pointCount,
            float width,
            Color startColor,
            Color endColor,
            Vector4 customUv1 = default,
            bool writeUv1 = false)
        {
            return SubmitPolyline(material, sortingLayerId, sortingOrder, layer, points, pointCount, width,
                null, null, startColor, endColor, customUv1, writeUv1);
        }

        /// <summary>
        /// Submits a 2D XY-plane polyline ribbon supporting optional width curve and color gradient
        /// matching Unity's LineRenderer stretch UV layout (u in [0,1] by arc length, v in {0,1}).
        /// </summary>
        public static bool SubmitPolyline(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Vector3[] points,
            int pointCount,
            float widthMultiplier,
            AnimationCurve widthCurve,
            Gradient colorGradient,
            Color fallbackStartColor,
            Color fallbackEndColor,
            Vector4 customUv1 = default,
            bool writeUv1 = false)
        {
            if (!material || points == null || pointCount < 2 || pointCount > points.Length || widthMultiplier <= 0f)
                return false;

            int addVerts = pointCount * 2;
            int addIndices = (pointCount - 1) * 6;
            var bucket = GetOrCreateBucket(material, sortingLayerId, sortingOrder, layer, addVerts);
            if (bucket == null) return false;

            bucket.EnsureCapacity(addVerts, addIndices);
            EnsureScratchCapacity(pointCount);

            float totalLen = 0f;
            arcLengthScratch[0] = 0f;
            for (int i = 1; i < pointCount; i++)
            {
                Vector3 d = points[i] - points[i - 1];
                totalLen += Mathf.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z);
                arcLengthScratch[i] = totalLen;
            }
            float invTotalLen = totalLen > 1e-6f ? 1f / totalLen : 0f;

            int baseVert = bucket.VertexCount;
            var verts = bucket.Vertices;
            var uv0 = bucket.Uv0;
            var uv1 = bucket.Uv1;
            var colors = bucket.Colors;
            var indices = bucket.Indices;

            Vector3 minB = bucket.HasBounds ? bucket.BoundsMin : points[0];
            Vector3 maxB = bucket.HasBounds ? bucket.BoundsMax : points[0];
            bool hasBounds = true;

            Vector2 prevTangent = Vector2.right;
            for (int i = 0; i < pointCount; i++)
            {
                Vector3 p = points[i];
                Vector2 tangent;
                if (i == 0)
                {
                    tangent = SafeNormalize2D(points[1] - p, prevTangent);
                }
                else if (i == pointCount - 1)
                {
                    tangent = SafeNormalize2D(p - points[i - 1], prevTangent);
                }
                else
                {
                    Vector2 tIn = SafeNormalize2D(p - points[i - 1], prevTangent);
                    Vector2 tOut = SafeNormalize2D(points[i + 1] - p, tIn);
                    Vector2 avg = tIn + tOut;
                    float sqr = avg.x * avg.x + avg.y * avg.y;
                    tangent = sqr > 1e-8f ? avg * (1f / Mathf.Sqrt(sqr)) : tIn;
                }
                prevTangent = tangent;

                float u = invTotalLen > 0f ? arcLengthScratch[i] * invTotalLen : (float)i / (pointCount - 1);
                float halfW = 0.5f * widthMultiplier * (widthCurve != null ? widthCurve.Evaluate(u) : 1f);
                float nx = -tangent.y * halfW;
                float ny = tangent.x * halfW;

                Vector3 vL = new Vector3(p.x + nx, p.y + ny, p.z);
                Vector3 vR = new Vector3(p.x - nx, p.y - ny, p.z);

                int vi = baseVert + i * 2;
                verts[vi] = vL;
                verts[vi + 1] = vR;
                uv0[vi] = new Vector2(u, 0f);
                uv0[vi + 1] = new Vector2(u, 1f);

                if (writeUv1)
                {
                    uv1[vi] = customUv1;
                    uv1[vi + 1] = customUv1;
                }
                else
                {
                    uv1[vi] = default;
                    uv1[vi + 1] = default;
                }

                Color c = colorGradient != null
                    ? colorGradient.Evaluate(u)
                    : Color.LerpUnclamped(fallbackStartColor, fallbackEndColor, u);
                Color32 c32 = c;
                colors[vi] = c32;
                colors[vi + 1] = c32;

                if (vL.x < minB.x) minB.x = vL.x; else if (vL.x > maxB.x) maxB.x = vL.x;
                if (vL.y < minB.y) minB.y = vL.y; else if (vL.y > maxB.y) maxB.y = vL.y;
                if (vL.z < minB.z) minB.z = vL.z; else if (vL.z > maxB.z) maxB.z = vL.z;
                if (vR.x < minB.x) minB.x = vR.x; else if (vR.x > maxB.x) maxB.x = vR.x;
                if (vR.y < minB.y) minB.y = vR.y; else if (vR.y > maxB.y) maxB.y = vR.y;
                if (vR.z < minB.z) minB.z = vR.z; else if (vR.z > maxB.z) maxB.z = vR.z;
            }

            int ii = bucket.IndexCount;
            for (int i = 0; i < pointCount - 1; i++)
            {
                int v0 = baseVert + i * 2;
                int v1 = v0 + 1;
                int v2 = v0 + 2;
                int v3 = v0 + 3;
                indices[ii++] = v0;
                indices[ii++] = v2;
                indices[ii++] = v1;
                indices[ii++] = v1;
                indices[ii++] = v2;
                indices[ii++] = v3;
            }

            bucket.VertexCount += addVerts;
            bucket.IndexCount = ii;
            bucket.HasUv1 |= writeUv1;
            bucket.HasBounds = hasBounds;
            bucket.BoundsMin = minB;
            bucket.BoundsMax = maxB;
            return true;
        }

        public static void FlushAll()
        {
            for (int i = 0; i < FrameSubmitters.Count; i++)
                FrameSubmitters[i]?.Invoke();

            for (int i = BucketList.Count - 1; i >= 0; i--)
            {
                var bucket = BucketList[i];
                if (!bucket.IsHandleValid)
                {
                    Buckets.Remove(bucket.Key);
                    bucket.Dispose();
                    BucketList.RemoveAt(i);
                    continue;
                }
                bucket.Flush();
                if (!bucket.UploadedNonEmpty && bucket.IdleFrames >= MaxIdleFramesBeforePrune)
                {
                    Buckets.Remove(bucket.Key);
                    bucket.Dispose();
                    BucketList.RemoveAt(i);
                }
            }
        }

        public static void DisposeAll()
        {
            for (int i = 0; i < BucketList.Count; i++)
                BucketList[i].Dispose();
            BucketList.Clear();
            Buckets.Clear();
            if (driver)
            {
                var go = driver.gameObject;
                driver = null;
                if (Application.isPlaying) UnityEngine.Object.Destroy(go);
                else UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static BatchBucket GetOrCreateBucket(Material material, int sortingLayerId, int sortingOrder, int layer, int requiredVertices)
        {
            if (requiredVertices <= 0) return null;
            bool requires32Bit = requiredVertices > 65535;
            if (requires32Bit && !SystemInfo.supports32bitsIndexBuffer)
                return null;

            EnsureDriver();
            if (!driver) return null;

            for (int chunk = 0; chunk < MaxChunksPerKey; chunk++)
            {
                var key = new BatchKey(material, sortingLayerId, sortingOrder, layer, chunk);
                if (!Buckets.TryGetValue(key, out var bucket))
                {
                    bucket = new BatchBucket(driver.transform, key);
                    Buckets.Add(key, bucket);
                    BucketList.Add(bucket);
                    return bucket;
                }
                if (!bucket.IsHandleValid)
                {
                    Buckets.Remove(key);
                    BucketList.Remove(bucket);
                    bucket.Dispose();
                    bucket = new BatchBucket(driver.transform, key);
                    Buckets.Add(key, bucket);
                    BucketList.Add(bucket);
                    return bucket;
                }
                if (bucket.VertexCount == 0 || (!requires32Bit && bucket.VertexCount + requiredVertices <= MaxVerticesPerUInt16Mesh))
                {
                    return bucket;
                }
            }
            return null;
        }

        private static void EnsureDriver()
        {
            if (driver) return;
#if UNITY_EDITOR
            EnsureEditorPlayModeHook();
#endif
            EnsureSceneUnloadHook();
            var go = new GameObject("ZeroEngine_DynamicRibbonBatchDriver")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                UnityEngine.Object.DontDestroyOnLoad(go);
            driver = go.AddComponent<BatchDriver>();
        }

        private static Vector2 SafeNormalize2D(Vector3 delta, Vector2 fallback)
        {
            float sqr = delta.x * delta.x + delta.y * delta.y;
            if (sqr <= 1e-10f) return fallback;
            float inv = 1f / Mathf.Sqrt(sqr);
            return new Vector2(delta.x * inv, delta.y * inv);
        }
    }
}
