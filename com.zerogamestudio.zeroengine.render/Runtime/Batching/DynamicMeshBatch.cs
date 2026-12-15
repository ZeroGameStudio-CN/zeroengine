using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

[assembly: InternalsVisibleTo("ZeroEngine.Render.Tests.Editor")]

namespace ZeroEngine.Render
{
    /// <summary>
    /// Batches small transient dynamic meshes (such as floating damage numbers or world badges)
    /// sharing the same material and sorting state into a single MeshRenderer per batch key,
    /// applying per-instance local-to-world transforms and alpha scaling in one CPU pass.
    /// </summary>
    public static class DynamicMeshBatch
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
            public Vector3[] Normals = new Vector3[512];
            public Vector4[] Uv0 = new Vector4[512];
            public Vector2[] Uv1 = new Vector2[512];
            public Color32[] Colors = new Color32[512];
            public int[] Indices = new int[1024];
            public int VertexCount;
            public int IndexCount;
            public bool HasNormals;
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
                Object = new GameObject($"DynamicMeshBatch_{key.Material.name}_{key.SortingOrder}_{key.ChunkIndex}")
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
                    name = "ZeroEngine_DynamicMeshBatch",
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
                    Array.Resize(ref Normals, next);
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
                if (HasNormals)
                    Mesh.SetNormals(Normals, 0, VertexCount, FastMeshFlags);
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
                HasNormals = false;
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

        [DefaultExecutionOrder(31860)]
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

        private readonly struct BucketSnapshot
        {
            public readonly BatchBucket Bucket;
            public readonly int VertexCount;
            public readonly int IndexCount;
            public readonly bool HasNormals;
            public readonly bool HasUv1;
            public readonly bool HasBounds;
            public readonly Vector3 BoundsMin;
            public readonly Vector3 BoundsMax;

            public BucketSnapshot(BatchBucket bucket)
            {
                Bucket = bucket;
                VertexCount = bucket.VertexCount;
                IndexCount = bucket.IndexCount;
                HasNormals = bucket.HasNormals;
                HasUv1 = bucket.HasUv1;
                HasBounds = bucket.HasBounds;
                BoundsMin = bucket.BoundsMin;
                BoundsMax = bucket.BoundsMax;
            }

            public void Restore()
            {
                Bucket.VertexCount = VertexCount;
                Bucket.IndexCount = IndexCount;
                Bucket.HasNormals = HasNormals;
                Bucket.HasUv1 = HasUv1;
                Bucket.HasBounds = HasBounds;
                Bucket.BoundsMin = BoundsMin;
                Bucket.BoundsMax = BoundsMax;
            }
        }

        private static readonly Dictionary<BatchKey, BatchBucket> Buckets = new(16);
        private static readonly List<BatchBucket> BucketList = new(16);
        private static readonly List<Action> FrameSubmitters = new(16);
        private static readonly List<BucketSnapshot> GroupSnapshots = new(8);
        private static BatchDriver driver;
        private static bool sceneUnloadHookRegistered;
        private static bool groupActive;

        public static int ActiveBucketCount => BucketList.Count;
        internal static GameObject DriverObject => driver ? driver.gameObject : null;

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

        public static void BeginGroup()
        {
            GroupSnapshots.Clear();
            groupActive = true;
        }

        public static void EndGroup(bool commit)
        {
            if (!groupActive) return;
            if (!commit)
            {
                for (int i = GroupSnapshots.Count - 1; i >= 0; i--)
                    GroupSnapshots[i].Restore();
            }
            GroupSnapshots.Clear();
            groupActive = false;
        }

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

        /// <summary>
        /// Submits an indexed quad/triangle mesh transformed by localToWorld with per-vertex alpha scaling.
        /// Accepts TMP-style buffers (vertices, Vector4 uv0, optional Vector2 uv1 with Y scale, normals, base colors, and triangles).
        /// </summary>
        public static bool Submit(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Matrix4x4 localToWorld,
            Vector3[] srcVertices,
            Vector4[] srcUv0,
            Vector2[] srcUv1,
            Vector3[] srcNormals,
            Color32[] srcColors,
            int srcVertexCount,
            int[] srcTriangles,
            int srcIndexCount,
            float alphaMultiplier,
            float uv1YScale = 1f)
        {
            if (!material || srcVertices == null || srcUv0 == null || srcColors == null || srcTriangles == null)
                return false;
            if (srcVertexCount <= 0 || srcIndexCount <= 0 || alphaMultiplier <= 0.0001f)
                return false;
            if (srcVertexCount > srcVertices.Length || srcVertexCount > srcUv0.Length || srcVertexCount > srcColors.Length || srcIndexCount > srcTriangles.Length)
                return false;

            var bucket = GetOrCreateBucket(material, sortingLayerId, sortingOrder, layer, srcVertexCount);
            if (bucket == null)
                return false;

            if (groupActive)
                GroupSnapshots.Add(new BucketSnapshot(bucket));

            bucket.EnsureCapacity(srcVertexCount, srcIndexCount);

            int baseVert = bucket.VertexCount;
            var dstVerts = bucket.Vertices;
            var dstNormals = bucket.Normals;
            var dstUv0 = bucket.Uv0;
            var dstUv1 = bucket.Uv1;
            var dstColors = bucket.Colors;
            var dstIndices = bucket.Indices;

            bool copyNormals = srcNormals != null && srcNormals.Length >= srcVertexCount;
            bool copyUv1 = srcUv1 != null && srcUv1.Length >= srcVertexCount;
            float clampedAlpha = Mathf.Clamp01(alphaMultiplier);
            int alphaMul256 = Mathf.RoundToInt(clampedAlpha * 256f);
            bool fullAlpha = alphaMul256 >= 256;

            float m00 = localToWorld.m00, m01 = localToWorld.m01, m02 = localToWorld.m02, m03 = localToWorld.m03;
            float m10 = localToWorld.m10, m11 = localToWorld.m11, m12 = localToWorld.m12, m13 = localToWorld.m13;
            float m20 = localToWorld.m20, m21 = localToWorld.m21, m22 = localToWorld.m22, m23 = localToWorld.m23;

            Vector3 minB, maxB;
            if (bucket.HasBounds)
            {
                minB = bucket.BoundsMin;
                maxB = bucket.BoundsMax;
            }
            else
            {
                Vector3 v0 = srcVertices[0];
                minB = maxB = new Vector3(
                    m00 * v0.x + m01 * v0.y + m02 * v0.z + m03,
                    m10 * v0.x + m11 * v0.y + m12 * v0.z + m13,
                    m20 * v0.x + m21 * v0.y + m22 * v0.z + m23);
            }

            for (int i = 0; i < srcVertexCount; i++)
            {
                Vector3 v = srcVertices[i];
                float wx = m00 * v.x + m01 * v.y + m02 * v.z + m03;
                float wy = m10 * v.x + m11 * v.y + m12 * v.z + m13;
                float wz = m20 * v.x + m21 * v.y + m22 * v.z + m23;
                int di = baseVert + i;
                dstVerts[di] = new Vector3(wx, wy, wz);
                dstUv0[di] = srcUv0[i];

                Color32 c = srcColors[i];
                if (!fullAlpha)
                    c.a = (byte)((c.a * alphaMul256 + 128) >> 8);
                dstColors[di] = c;

                if (wx < minB.x) minB.x = wx; else if (wx > maxB.x) maxB.x = wx;
                if (wy < minB.y) minB.y = wy; else if (wy > maxB.y) maxB.y = wy;
                if (wz < minB.z) minB.z = wz; else if (wz > maxB.z) maxB.z = wz;
            }

            if (copyUv1)
            {
                if (!bucket.HasUv1 && baseVert > 0)
                    Array.Clear(dstUv1, 0, baseVert);
                if (uv1YScale == 1f)
                {
                    Array.Copy(srcUv1, 0, dstUv1, baseVert, srcVertexCount);
                }
                else
                {
                    for (int i = 0; i < srcVertexCount; i++)
                    {
                        Vector2 u1 = srcUv1[i];
                        dstUv1[baseVert + i] = new Vector2(u1.x, u1.y * uv1YScale);
                    }
                }
            }
            else if (bucket.HasUv1)
            {
                Array.Clear(dstUv1, baseVert, srcVertexCount);
            }

            if (copyNormals)
            {
                if (!bucket.HasNormals && baseVert > 0)
                {
                    for (int i = 0; i < baseVert; i++)
                        dstNormals[i] = Vector3.back;
                }
                for (int i = 0; i < srcVertexCount; i++)
                    dstNormals[baseVert + i] = localToWorld.MultiplyVector(srcNormals[i]).normalized;
            }
            else if (bucket.HasNormals)
            {
                for (int i = 0; i < srcVertexCount; i++)
                    dstNormals[baseVert + i] = Vector3.back;
            }

            int ii = bucket.IndexCount;
            for (int i = 0; i < srcIndexCount; i++)
                dstIndices[ii++] = baseVert + srcTriangles[i];

            bucket.VertexCount += srcVertexCount;
            bucket.IndexCount = ii;
            bucket.HasNormals |= copyNormals;
            bucket.HasUv1 |= copyUv1;
            bucket.HasBounds = true;
            bucket.BoundsMin = minB;
            bucket.BoundsMax = maxB;
            return true;
        }

        /// <summary>Convenience overload accepting Vector2[] UV0.</summary>
        public static bool Submit(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Matrix4x4 localToWorld,
            Vector3[] srcVertices,
            Vector2[] srcUv0,
            Vector2[] srcUv1,
            Vector3[] srcNormals,
            Color32[] srcColors,
            int srcVertexCount,
            int[] srcTriangles,
            int srcIndexCount,
            float alphaMultiplier,
            float uv1YScale = 1f)
        {
            if (!material || srcVertices == null || srcUv0 == null || srcColors == null || srcTriangles == null)
                return false;
            if (srcVertexCount <= 0 || srcIndexCount <= 0 || alphaMultiplier <= 0.0001f)
                return false;
            if (srcVertexCount > srcVertices.Length || srcVertexCount > srcUv0.Length || srcVertexCount > srcColors.Length || srcIndexCount > srcTriangles.Length)
                return false;

            var bucket = GetOrCreateBucket(material, sortingLayerId, sortingOrder, layer, srcVertexCount);
            if (bucket == null)
                return false;

            if (groupActive)
                GroupSnapshots.Add(new BucketSnapshot(bucket));

            bucket.EnsureCapacity(srcVertexCount, srcIndexCount);

            int baseVert = bucket.VertexCount;
            var dstVerts = bucket.Vertices;
            var dstNormals = bucket.Normals;
            var dstUv0 = bucket.Uv0;
            var dstUv1 = bucket.Uv1;
            var dstColors = bucket.Colors;
            var dstIndices = bucket.Indices;

            bool copyNormals = srcNormals != null && srcNormals.Length >= srcVertexCount;
            bool copyUv1 = srcUv1 != null && srcUv1.Length >= srcVertexCount;
            float clampedAlpha = Mathf.Clamp01(alphaMultiplier);

            Vector3 minB = bucket.HasBounds ? bucket.BoundsMin : Vector3.zero;
            Vector3 maxB = bucket.HasBounds ? bucket.BoundsMax : Vector3.zero;
            bool hasBounds = bucket.HasBounds;

            for (int i = 0; i < srcVertexCount; i++)
            {
                Vector3 wp = localToWorld.MultiplyPoint3x4(srcVertices[i]);
                int di = baseVert + i;
                dstVerts[di] = wp;
                Vector2 u0 = srcUv0[i];
                dstUv0[di] = new Vector4(u0.x, u0.y, 0f, 0f);
                if (copyUv1)
                {
                    Vector2 u1 = srcUv1[i];
                    u1.y *= uv1YScale;
                    dstUv1[di] = u1;
                }
                else
                {
                    dstUv1[di] = default;
                }
                dstNormals[di] = copyNormals ? localToWorld.MultiplyVector(srcNormals[i]).normalized : Vector3.back;

                Color32 c = srcColors[i];
                c.a = (byte)Mathf.Clamp(Mathf.RoundToInt(c.a * clampedAlpha), 0, 255);
                dstColors[di] = c;

                if (!hasBounds)
                {
                    minB = wp;
                    maxB = wp;
                    hasBounds = true;
                }
                else
                {
                    if (wp.x < minB.x) minB.x = wp.x; else if (wp.x > maxB.x) maxB.x = wp.x;
                    if (wp.y < minB.y) minB.y = wp.y; else if (wp.y > maxB.y) maxB.y = wp.y;
                    if (wp.z < minB.z) minB.z = wp.z; else if (wp.z > maxB.z) maxB.z = wp.z;
                }
            }

            int ii = bucket.IndexCount;
            for (int i = 0; i < srcIndexCount; i++)
                dstIndices[ii++] = baseVert + srcTriangles[i];

            bucket.VertexCount += srcVertexCount;
            bucket.IndexCount = ii;
            bucket.HasNormals |= copyNormals;
            bucket.HasUv1 |= copyUv1;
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
            GroupSnapshots.Clear();
            groupActive = false;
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

        public static bool CanSubmit(Material material, int sortingLayerId, int sortingOrder, int layer, int requiredVertices)
        {
            if (!material || requiredVertices <= 0) return false;
            bool requires32Bit = requiredVertices > 65535;
            if (requires32Bit && !SystemInfo.supports32bitsIndexBuffer)
                return false;

            for (int chunk = 0; chunk < MaxChunksPerKey; chunk++)
            {
                var key = new BatchKey(material, sortingLayerId, sortingOrder, layer, chunk);
                if (!Buckets.TryGetValue(key, out var bucket) || !bucket.IsHandleValid)
                    return true;
                if (bucket.VertexCount == 0 || (!requires32Bit && bucket.VertexCount + requiredVertices <= MaxVerticesPerUInt16Mesh))
                    return true;
            }
            return false;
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
            var go = new GameObject("ZeroEngine_DynamicMeshBatchDriver")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                UnityEngine.Object.DontDestroyOnLoad(go);
            driver = go.AddComponent<BatchDriver>();
        }
    }
}
