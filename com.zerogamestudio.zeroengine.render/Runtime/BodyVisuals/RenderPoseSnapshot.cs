using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>Caller-timed visual values. Owns copied meshes; borrowed sprites/textures are never destroyed.</summary>
    public sealed class RenderPoseSnapshot : IDisposable
    {
        private const int MaxPooledMeshes = 16;
        private const int MaxPooledTextureArrays = 16;
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

        private readonly List<RenderPoseLayer> layers = new();
        private readonly Stack<Mesh> meshPool = new(4);
        private readonly List<Texture[]> textureArrayPool = new(4);
        private readonly List<Material> reusableMaterials = new(4);
        private int sortingOrigin;
        public IReadOnlyList<RenderPoseLayer> Layers => layers;

        public void Clear(int sortingOrderOrigin = 0)
        {
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer.CanRecycleMesh) RecycleMesh(layer.Mesh);
                else DestroyOwnedMesh(layer.Mesh);
                RecycleTextureArray(layer.OwnedTextureArray);
            }
            layers.Clear();
            sortingOrigin = sortingOrderOrigin;
        }

        public bool TryCapture(Renderer source, Transform origin, Sprite spriteOverride = null)
        {
            if (!source || !origin) return false;
            if (source is not SpriteRenderer && source is not MeshRenderer && source is not SkinnedMeshRenderer)
                return false;
            if (!source.enabled || !source.gameObject.activeInHierarchy) return true;
            if (source is SpriteRenderer spriteRenderer)
            {
                var sprite = spriteOverride ? spriteOverride : spriteRenderer.sprite;
                if (sprite) layers.Add(new RenderPoseLayer(spriteRenderer, origin, sprite, sortingOrigin));
                return true;
            }

            Mesh copy = null;
            bool canRecycleMesh = false;
            Texture[] textures = null;
            try
            {
                if (source is SkinnedMeshRenderer skinned)
                {
                    if (!skinned.sharedMesh) return true;
                    copy = RentMesh();
                    canRecycleMesh = true;
                    try { skinned.BakeMesh(copy); }
                    catch (UnityException) { RecycleMesh(copy); copy = null; return false; }
                }
                else
                {
                    var filter = source.GetComponent<MeshFilter>();
                    if (!filter || !filter.sharedMesh) return true;
                    var srcMesh = filter.sharedMesh;
                    // Spine mutates/reuses its live meshes. Copy readable meshes directly into a pooled Mesh
                    // without Object.Instantiate / Mesh.CreateMesh churn; fall back to Instantiate for non-readable meshes.
                    if (srcMesh.isReadable)
                    {
                        copy = RentMesh();
                        canRecycleMesh = true;
                        if (!TryCopyReadableMeshInto(srcMesh, copy))
                        {
                            RecycleMesh(copy);
                            copy = null;
                            canRecycleMesh = false;
                            copy = UnityEngine.Object.Instantiate(srcMesh);
                            copy.name = "ShadowVisualPose";
                        }
                    }
                    else
                    {
                        copy = UnityEngine.Object.Instantiate(srcMesh);
                        copy.name = "ShadowVisualPose";
                        canRecycleMesh = false;
                    }
                }

                textures = CaptureLayerTextures(source, copy);
                layers.Add(new RenderPoseLayer(source, origin, copy, canRecycleMesh, textures, sortingOrigin));
                return true;
            }
            catch
            {
                reusableMaterials.Clear();
                RecycleTextureArray(textures);
                if (copy)
                {
                    if (canRecycleMesh) RecycleMesh(copy);
                    else DestroyOwnedMesh(copy);
                }
                throw;
            }
        }

        public void Dispose()
        {
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                DestroyOwnedMesh(layer.Mesh);
                ClearTextureArray(layer.OwnedTextureArray);
            }
            layers.Clear();
            while (meshPool.Count > 0)
                DestroyOwnedMesh(meshPool.Pop());
            textureArrayPool.Clear();
            reusableMaterials.Clear();
        }

        private Mesh RentMesh()
        {
            while (meshPool.Count > 0)
            {
                var pooled = meshPool.Pop();
                if (pooled)
                {
                    pooled.Clear(false);
                    return pooled;
                }
            }
            var mesh = new Mesh { name = "ShadowVisualPose" };
            mesh.MarkDynamic();
            return mesh;
        }

        private void RecycleMesh(Mesh mesh)
        {
            if (!mesh) return;
            if (meshPool.Count < MaxPooledMeshes)
            {
                mesh.Clear(false);
                meshPool.Push(mesh);
            }
            else
            {
                DestroyOwnedMesh(mesh);
            }
        }

        private Texture[] RentTextureArray(int length)
        {
            for (int i = textureArrayPool.Count - 1; i >= 0; i--)
            {
                var arr = textureArrayPool[i];
                if (arr.Length == length)
                {
                    textureArrayPool.RemoveAt(i);
                    return arr;
                }
            }
            return new Texture[length];
        }

        private void RecycleTextureArray(Texture[] array)
        {
            if (array == null || array.Length == 0) return;
            ClearTextureArray(array);
            if (textureArrayPool.Count >= MaxPooledTextureArrays)
                textureArrayPool.RemoveAt(0);
            textureArrayPool.Add(array);
        }

        private static void ClearTextureArray(Texture[] array)
        {
            if (array != null) Array.Clear(array, 0, array.Length);
        }

        private Texture[] CaptureLayerTextures(Renderer source, Mesh mesh)
        {
            reusableMaterials.Clear();
            source.GetSharedMaterials(reusableMaterials);
            int matCount = reusableMaterials.Count;
            int count = Mathf.Max(1, Mathf.Max(mesh.subMeshCount, matCount));
            var textures = RentTextureArray(count);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var material = matCount > 0 ? reusableMaterials[Mathf.Min(i, matCount - 1)] : null;
                    textures[i] = material && material.HasProperty(MainTexId) ? material.GetTexture(MainTexId) :
                        material && material.HasProperty(BaseMapId) ? material.GetTexture(BaseMapId) : null;
                }
                return textures;
            }
            catch
            {
                RecycleTextureArray(textures);
                throw;
            }
            finally
            {
                reusableMaterials.Clear();
            }
        }

        internal static bool TryCopyReadableMeshInto(Mesh source, Mesh target)
        {
            if (!source || !target || !source.isReadable)
                return false;
            int vertexCount = source.vertexCount;
            int subMeshCount = source.subMeshCount;
            if (vertexCount <= 0 && subMeshCount <= 0)
            {
                target.Clear(false);
                target.bounds = source.bounds;
                return true;
            }
            if (vertexCount <= 0 || subMeshCount <= 0)
                return false;

            int attrCount = source.vertexAttributeCount;
            if (attrCount <= 0)
                return false;

            Mesh.MeshDataArray srcArray = default;
            NativeArray<VertexAttributeDescriptor> attrs = default;
            Mesh.MeshDataArray dstArray = default;
            bool srcAcquired = false;
            bool attrsAllocated = false;
            bool dstAllocated = false;
            bool dstApplied = false;
            try
            {
                srcArray = Mesh.AcquireReadOnlyMeshData(source);
                srcAcquired = true;
                var src = srcArray[0];

                attrs = new NativeArray<VertexAttributeDescriptor>(attrCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                attrsAllocated = true;
                dstArray = Mesh.AllocateWritableMeshData(1);
                dstAllocated = true;

                int maxStream = 0;
                uint usedStreamsMask = 0;
                for (int i = 0; i < attrCount; i++)
                {
                    var desc = source.GetVertexAttribute(i);
                    attrs[i] = desc;
                    if (desc.stream > maxStream) maxStream = desc.stream;
                    if ((uint)desc.stream < 32u) usedStreamsMask |= 1u << desc.stream;
                }

                var dst = dstArray[0];
                dst.SetVertexBufferParams(vertexCount, attrs);
                for (int stream = 0; stream <= maxStream; stream++)
                {
                    if ((uint)stream < 32u && (usedStreamsMask & (1u << stream)) == 0) continue;
                    var srcVerts = src.GetVertexData<byte>(stream);
                    if (srcVerts.Length == 0) continue;
                    var dstVerts = dst.GetVertexData<byte>(stream);
                    if (srcVerts.Length != dstVerts.Length) return false;
                    NativeArray<byte>.Copy(srcVerts, dstVerts, srcVerts.Length);
                }

                var indexFormat = src.indexFormat;
                int indexStride = indexFormat == IndexFormat.UInt32 ? 4 : 2;
                var srcIdxBytes = src.GetIndexData<byte>();
                int indexCount = srcIdxBytes.Length / indexStride;
                dst.SetIndexBufferParams(indexCount, indexFormat);
                if (srcIdxBytes.Length > 0)
                {
                    var dstIdxBytes = dst.GetIndexData<byte>();
                    if (srcIdxBytes.Length != dstIdxBytes.Length) return false;
                    NativeArray<byte>.Copy(srcIdxBytes, dstIdxBytes, srcIdxBytes.Length);
                }

                dst.subMeshCount = subMeshCount;
                for (int s = 0; s < subMeshCount; s++)
                    dst.SetSubMesh(s, src.GetSubMesh(s), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);

                Mesh.ApplyAndDisposeWritableMeshData(dstArray, target, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                dstApplied = true;
                target.bounds = source.bounds;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (attrsAllocated)
                    attrs.Dispose();
                if (dstAllocated && !dstApplied)
                    dstArray.Dispose();
                if (srcAcquired)
                    srcArray.Dispose();
            }
        }

        internal static void DestroyOwnedMesh(Mesh mesh)
        {
            if (!mesh) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
            else UnityEngine.Object.DestroyImmediate(mesh);
        }
    }

    /// <summary>No live Renderer, Animator, skeleton or gameplay object is retained.</summary>
    public readonly struct RenderPoseLayer
    {
        internal readonly Texture[] OwnedTextureArray;
        internal readonly bool CanRecycleMesh;
        public Sprite Sprite { get; }
        public Mesh Mesh { get; }
        public IReadOnlyList<Texture> Textures { get; }
        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
        public Vector3 Scale { get; }
        public bool FlipX { get; }
        public bool FlipY { get; }
        public int SortingOffset { get; }
        public SpriteDrawMode DrawMode { get; }
        public Vector2 Size { get; }

        private RenderPoseLayer(Renderer source, Transform origin, int sortingOrigin) : this()
        {
            Position = origin.InverseTransformPoint(source.transform.position);
            var relative = origin.worldToLocalMatrix * source.transform.localToWorldMatrix;
            Vector3 x = relative.GetColumn(0);
            Vector3 y = relative.GetColumn(1);
            Vector3 z = relative.GetColumn(2);
            // Quaternion subtraction loses reflected ancestry. Reconstruct the signed relative basis.
            Rotation = y.sqrMagnitude > 0f && z.sqrMagnitude > 0f
                ? Quaternion.LookRotation(z, y) : Quaternion.identity;
            Scale = new Vector3(Vector3.Dot(x, Rotation * Vector3.right), y.magnitude, z.magnitude);
            SortingOffset = source.sortingOrder - sortingOrigin;
        }

        internal RenderPoseLayer(SpriteRenderer source, Transform origin, Sprite sprite, int sortingOrigin)
            : this(source, origin, sortingOrigin)
        {
            Sprite = sprite;
            FlipX = source.flipX;
            FlipY = source.flipY;
            DrawMode = source.drawMode;
            Size = source.size;
        }

        internal RenderPoseLayer(Renderer source, Transform origin, Mesh mesh, bool canRecycleMesh, Texture[] textures, int sortingOrigin)
            : this(source, origin, sortingOrigin)
        {
            Mesh = mesh;
            CanRecycleMesh = canRecycleMesh;
            OwnedTextureArray = textures;
            Textures = textures;
        }
    }
}
