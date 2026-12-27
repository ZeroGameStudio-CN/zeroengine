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

        public int VertexCount;
        public bool UploadedNonEmpty;
        public int IdleFrames;

        protected DynamicBatchBucket(Transform parent, DynamicBatchKey key, string name)
        {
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
        public abstract void Flush();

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

    // Each renderer owns its buckets. Only handle lifetime and chunk selection are shared.
    internal sealed class DynamicBatchPool<T> where T : DynamicBatchBucket
    {
        private const int MaxVerticesPerUInt16Mesh = 65000;
        private const int MaxChunksPerKey = 256;
        private readonly Dictionary<DynamicBatchKey, T> buckets = new(16);
        private readonly List<T> ordered = new(16);
        private readonly Func<Transform, DynamicBatchKey, T> create;
        private T firstInFrame;
        private T recent;
        public int Count => ordered.Count;

        public DynamicBatchPool(Func<Transform, DynamicBatchKey, T> create) => this.create = create;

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
        public T GetOrCreate(Component driver, Material material, int sortingLayer, int order, int layer, int vertices)
        {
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
                    bucket = create(driver.transform, key);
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

        public void Flush(int maxIdleFrames)
        {
            firstInFrame = recent = null;
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                var bucket = ordered[i];
                if (bucket.IsHandleValid)
                {
                    bucket.Flush();
                    if (bucket.UploadedNonEmpty || bucket.IdleFrames < maxIdleFrames) continue;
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
        }
    }
}
