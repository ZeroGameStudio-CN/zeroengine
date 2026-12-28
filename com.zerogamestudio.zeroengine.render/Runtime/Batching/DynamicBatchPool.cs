using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    internal readonly struct DynamicBatchKey : IEquatable<DynamicBatchKey>
    {
        public readonly Material Material;
        public readonly int SortingLayerId;
        public readonly int SortingOrder;
        public readonly int Layer;
        public readonly int ChunkIndex;
        private readonly int hash;

        public DynamicBatchKey(Material material, int sortingLayerId, int sortingOrder, int layer, int chunkIndex)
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

        public bool Equals(DynamicBatchKey other) =>
            ReferenceEquals(Material, other.Material) &&
            SortingLayerId == other.SortingLayerId &&
            SortingOrder == other.SortingOrder &&
            Layer == other.Layer &&
            ChunkIndex == other.ChunkIndex;

        public override bool Equals(object obj) => obj is DynamicBatchKey other && Equals(other);
        public override int GetHashCode() => hash;
    }

    internal abstract class DynamicBatchBucket : IDisposable
    {
        public readonly DynamicBatchKey Key;
        public readonly GameObject Object;
        public readonly MeshFilter Filter;
        public readonly MeshRenderer Renderer;
        public readonly Mesh Mesh;

        public const int MaxIdleFramesBeforePrune = 300;
        protected const MeshUpdateFlags FastMeshFlags =
            MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices |
            MeshUpdateFlags.DontNotifyMeshUsers;

        public Vector3[] Vertices = new Vector3[512];
        public Color32[] Colors = new Color32[512];
        public int[] Indices;
        public int VertexCount;
        public int IndexCount;
        public bool HasUv1;
        public bool HasBounds;
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        private bool uses32BitIndices;
        public bool UploadedNonEmpty;
        public int IdleFrames;

        protected DynamicBatchBucket(Transform parent, DynamicBatchKey key, string name, int indexCapacity)
        {
            Indices = new int[indexCapacity];
            Key = key;
            Object = new GameObject($"{name}_{key.Material.name}_{key.SortingOrder}_{key.ChunkIndex}")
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
                name = "ZeroEngine_" + name,
                hideFlags = HideFlags.HideAndDontSave
            };
            Mesh.MarkDynamic();
            Filter.sharedMesh = Mesh;
        }

        public bool IsHandleValid => Key.Material && HasLiveObjects;
        public bool HasLiveObjects => Object && Filter && Renderer && Mesh;
        public void EnsureCapacity(int addVertices, int addIndices)
        {
            int needed = VertexCount + addVertices;
            if (needed > Vertices.Length)
            {
                int next = Mathf.Max(Vertices.Length * 2, needed);
                Array.Resize(ref Vertices, next);
                Array.Resize(ref Colors, next);
                ResizeChannels(next);
            }
            int indexTotal = IndexCount + addIndices;
            if (indexTotal > Indices.Length)
                Array.Resize(ref Indices, Mathf.Max(Indices.Length * 2, indexTotal));
        }

        protected abstract void ResizeChannels(int size);
        protected abstract void UploadChannels();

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
            }
            else
            {
                IdleFrames = 0;
                bool need32Bit = VertexCount > ushort.MaxValue;
                Mesh.Clear(need32Bit == uses32BitIndices);
                if (need32Bit != uses32BitIndices)
                {
                    Mesh.indexFormat = need32Bit ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    uses32BitIndices = need32Bit;
                }

                Mesh.SetVertices(Vertices, 0, VertexCount, FastMeshFlags);
                UploadChannels();
                Mesh.SetColors(Colors, 0, VertexCount, FastMeshFlags);
                Mesh.SetIndices(Indices, 0, IndexCount, MeshTopology.Triangles, 0, false);
                if (HasBounds)
                    Mesh.bounds = new Bounds((BoundsMin + BoundsMax) * 0.5f,
                        BoundsMax - BoundsMin + new Vector3(0.5f, 0.5f, 1f));
                else
                    Mesh.RecalculateBounds();
                Renderer.enabled = true;
                UploadedNonEmpty = true;
            }
            VertexCount = IndexCount = 0;
            HasUv1 = HasBounds = false;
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

    // Separate owners and execution orders, shared driver lifetime, upload and chunk policy.
    internal sealed class DynamicBatchPool<T, TDriver> where T : DynamicBatchBucket where TDriver : MonoBehaviour
    {
        private const int MaxVerticesPerUInt16Mesh = 65000;
        private const int MaxChunksPerKey = 256;
        private readonly Dictionary<DynamicBatchKey, T> buckets = new(16);
        private readonly List<T> ordered = new(16);
        private readonly Func<Transform, DynamicBatchKey, T> create;
        private T firstInFrame;
        private T recent;
        public int Count => ordered.Count;

        private readonly string driverName;
        private readonly Action dispose;
        private readonly List<Action> submitters;
        private bool sceneHook;
        public TDriver Driver { get; private set; }
        public GameObject DriverObject => Driver ? Driver.gameObject : null;

        public DynamicBatchPool(string name, int capacity, Func<Transform, DynamicBatchKey, T> create, Action dispose)
        {
            driverName = "ZeroEngine_" + name + "Driver";
            submitters = new List<Action>(capacity);
            this.create = create;
            this.dispose = dispose;
        }

        public void Register(Action callback)
        {
            if (callback == null) return;
            EnsureDriver();
            if (!submitters.Contains(callback)) submitters.Add(callback);
        }

        public void Unregister(Action callback) => submitters.Remove(callback);

        public void Reset()
        {
            dispose();
            submitters.Clear();
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= OnSceneUnloaded;
            sceneHook = false;
        }

        private void OnSceneUnloaded(UnityEngine.SceneManagement.Scene _) => Prune(0);

#if UNITY_EDITOR
        private void OnPlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode ||
                state == UnityEditor.PlayModeStateChange.ExitingEditMode)
                dispose();
        }
#endif

        private void EnsureDriver()
        {
            if (Driver) return;
            if (!sceneHook)
            {
                sceneHook = true;
                UnityEngine.SceneManagement.SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
                UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChanged;
                UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChanged;
#endif
            }
            var go = new GameObject(driverName)
            {
                hideFlags = Application.isPlaying
                    ? HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying) UnityEngine.Object.DontDestroyOnLoad(go);
            Driver = go.AddComponent<TDriver>();
        }

        public static bool Supports(int vertices) =>
            vertices > 0 && (vertices <= 65535 || SystemInfo.supports32bitsIndexBuffer);

        private static bool Fits(T bucket, int vertices) =>
            bucket.VertexCount == 0 || (vertices <= 65535 && bucket.VertexCount + vertices <= MaxVerticesPerUInt16Mesh);

        public bool CanSubmit(Material material, int sortingLayer, int order, int layer, int vertices)
        {
            if (!material || !Supports(vertices)) return false;
            for (int chunk = 0; chunk < MaxChunksPerKey; chunk++)
            {
                var key = new DynamicBatchKey(material, sortingLayer, order, layer, chunk);
                if (!buckets.TryGetValue(key, out var bucket) || !bucket.IsHandleValid || Fits(bucket, vertices))
                    return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Matches(T bucket, Material material, int sortingLayer, int order, int layer, int vertices) =>
            bucket != null && ReferenceEquals(bucket.Key.Material, material) && bucket.Key.SortingLayerId == sortingLayer &&
            bucket.Key.SortingOrder == order && bucket.Key.Layer == layer && Fits(bucket, vertices) && bucket.HasLiveObjects;

        // Submit validated the material. Cache only chunk zero so flush and rollback preserve first-fit order.
        public T GetOrCreate(Material material, int sortingLayer, int order, int layer, int vertices)
        {
            if (!Supports(vertices)) return null;
            if (!Driver)
            {
                EnsureDriver();
                if (!Driver) return null;
            }
            if (Matches(firstInFrame, material, sortingLayer, order, layer, vertices)) return firstInFrame;
            if (Matches(recent, material, sortingLayer, order, layer, vertices)) return recent;

            for (int chunk = 0; chunk < MaxChunksPerKey; chunk++)
            {
                var key = new DynamicBatchKey(material, sortingLayer, order, layer, chunk);
                if (buckets.TryGetValue(key, out var bucket) && bucket.HasLiveObjects)
                {
                    if (!Fits(bucket, vertices)) continue;
                }
                else
                {
                    if (bucket != null) RemoveAt(ordered.IndexOf(bucket));
                    bucket = create(Driver.transform, key);
                    buckets.Add(key, bucket);
                    ordered.Add(bucket);
                }

                if (chunk == 0)
                {
                    // Pin one entry for the frame so cycling keys cannot evict both entries on every miss.
                    if (firstInFrame == null) firstInFrame = bucket;
                    else recent = bucket;
                }
                return bucket;
            }
            return null;
        }

        public void Prune(int minIdleFrames)
        {
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                var bucket = ordered[i];
                if (!bucket.IsHandleValid || (!bucket.UploadedNonEmpty && bucket.VertexCount == 0 && bucket.IdleFrames >= minIdleFrames))
                    RemoveAt(i);
            }
        }

        public void Flush()
        {
            for (int i = 0; i < submitters.Count; i++)
                submitters[i].Invoke();

            firstInFrame = recent = null;
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                var bucket = ordered[i];
                if (bucket.IsHandleValid)
                {
                    bucket.Flush();
                    if (bucket.UploadedNonEmpty || bucket.IdleFrames < DynamicBatchBucket.MaxIdleFramesBeforePrune) continue;
                }
                RemoveAt(i);
            }
        }

        private void RemoveAt(int index)
        {
            var bucket = ordered[index];
            if (ReferenceEquals(firstInFrame, bucket)) firstInFrame = null;
            if (ReferenceEquals(recent, bucket)) recent = null;
            buckets.Remove(bucket.Key);
            ordered.RemoveAt(index);
            bucket.Dispose();
        }

        public void Clear()
        {
            for (int i = 0; i < ordered.Count; i++) ordered[i].Dispose();
            firstInFrame = recent = null;
            ordered.Clear();
            buckets.Clear();
            if (!Driver) return;
            var go = Driver.gameObject;
            Driver = null;
            if (Application.isPlaying) UnityEngine.Object.Destroy(go);
            else UnityEngine.Object.DestroyImmediate(go);
        }
    }
}
