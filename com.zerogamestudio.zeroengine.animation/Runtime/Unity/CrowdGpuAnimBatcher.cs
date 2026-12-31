using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    [StructLayout(LayoutKind.Sequential)]
    public struct CrowdGpuInstanceData
    {
        public Vector4 PosAndScale;  // xyz=脚底世界坐标, w=高度缩放
        public Vector4 UvRect;       // 直传=(u0,v0,du,dv); GPU LUT=(trackIndex,phaseSec,cols,rows)
        public Vector4 ColorAndFade; // rgb=染色, a=透明度
        public Vector4 FlipAndMeta;  // x=flipX, y=yawRad, z=aspect, w=paletteRow(<0关闭)
    }

    /// <summary>高密度像素人群 GPU Instancing 批渲染器（DrawMeshInstancedProcedural + GPU Frame-LUT + 视锥裁剪 + Texture2DArray）。</summary>
    public sealed class CrowdGpuAnimBatcher : IDisposable
    {
        private static readonly int InstancesId = Shader.PropertyToID("_ZeroCrowdInstances");
        private static readonly int TracksId = Shader.PropertyToID("_ZeroAnimTracks");
        private static readonly int FramesId = Shader.PropertyToID("_ZeroAnimFrames");
        private static readonly int UseGpuLutId = Shader.PropertyToID("_ZeroUseGpuFrameLut");
        private static readonly int BaseMapArrayId = Shader.PropertyToID("_BaseMapArray");
        private static readonly int UseTexArrayId = Shader.PropertyToID("_UseTextureArray");

        private readonly MaterialPropertyBlock _mpb = new();
        private readonly Plane[] _frustumPlanes = new Plane[6];
        private Mesh _quadMesh;
        private GraphicsBuffer _instanceBuffer, _gpuTracksBuffer, _gpuFramesBuffer, _dummyTracksBuffer, _dummyFramesBuffer;
        private CrowdGpuInstanceData[] _cpuStaging;
        private Texture2DArray _atlasArray;
        private Vector3 _cullOrigin;
        private float _maxDistanceSqr;
        private int _capacity, _count, _culledCount;
        private bool _hasFrustumCull, _hasGpuLut, _hasGpuLutInstances, _disposed;

        public int Capacity => _capacity;
        public int Count => _count;
        public int CulledCount => _culledCount;
        public bool HasGpuFrameLut => _hasGpuLut;
        public int LastSubmittedCount { get; private set; }
        public static int InstanceStrideBytes => Marshal.SizeOf<CrowdGpuInstanceData>();

        public CrowdGpuAnimBatcher(int initialCapacity = 256)
        {
            EnsureCapacity(Mathf.Max(16, initialCapacity));
            _quadMesh = CreateFootPivotedQuad("ZeroCrowdFootQuad");
        }

        public void BindGpuFrameLut(AnimLibraryBlob library) => TryBindGpuFrameLut(library, out _);

        public bool TryBindGpuFrameLut(AnimLibraryBlob library, out string failureReason)
        {
            failureReason = string.Empty;
            if (_disposed) { failureReason = "CrowdGpuAnimBatcher 已释放。"; return false; }
            ReleaseLutBuffers();
            if (library == null) { failureReason = "动画库为空。"; return false; }
            if (!library.IsGpuLutCompatible(out failureReason)) return false;
            library.BuildGpuFrameLut(out AnimGpuTrackDesc[] tracks, out AnimGpuFrameEntry[] frames);
            if (tracks.Length == 0 || frames.Length == 0) { failureReason = "GPU Frame-LUT 轨道或帧数据为空。"; return false; }
            _gpuTracksBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, tracks.Length, Marshal.SizeOf<AnimGpuTrackDesc>());
            _gpuTracksBuffer.SetData(tracks);
            _gpuFramesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, frames.Length, Marshal.SizeOf<AnimGpuFrameEntry>());
            _gpuFramesBuffer.SetData(frames);
            _hasGpuLut = true;
            return true;
        }

        public void BindAtlasTextureArray(Texture2DArray atlasArray) => _atlasArray = atlasArray;
        public void BeginFrame() { _count = _culledCount = 0; _hasGpuLutInstances = false; _hasFrustumCull = false; _maxDistanceSqr = 0f; }

        public void BeginFrame(Camera cullCamera, float maxDistance = 0f)
        {
            _count = _culledCount = 0;
            _hasGpuLutInstances = false;
            _hasFrustumCull = cullCamera != null;
            if (_hasFrustumCull) { GeometryUtility.CalculateFrustumPlanes(cullCamera, _frustumPlanes); _cullOrigin = cullCamera.transform.position; }
            _maxDistanceSqr = maxDistance > 0f ? maxDistance * maxDistance : 0f;
        }

        public void AddInstance(in CrowdGpuInstanceData data)
        {
            if (_disposed) return;
            if (_count >= _capacity) EnsureCapacity(_capacity * 2);
            _cpuStaging[_count++] = data;
        }

        public bool TryAddInstance(in CrowdGpuInstanceData data, float cullRadius = 2.5f)
        {
            if (_disposed) return false;
            if (_hasFrustumCull)
            {
                Vector3 center = new Vector3(data.PosAndScale.x, data.PosAndScale.y + data.PosAndScale.w * 0.5f, data.PosAndScale.z);
                if (_maxDistanceSqr > 0f && (center - _cullOrigin).sqrMagnitude > _maxDistanceSqr) { _culledCount++; return false; }
                for (int p = 0; p < 6; p++) if (_frustumPlanes[p].GetDistanceToPoint(center) < -cullRadius) { _culledCount++; return false; }
            }
            AddInstance(in data);
            return true;
        }

        public void AddGpuLutInstance(Vector3 footWorldPos, float worldHeight, float aspectWidthOverHeight, int trackIndex, float phaseSeconds,
            int atlasCols, int atlasRows, bool flipX, float yawRad, Color tint, float alpha = 1f, float paletteRow = -1f)
        {
            _hasGpuLutInstances = true;
            AddInstance(new CrowdGpuInstanceData
            {
                PosAndScale = new Vector4(footWorldPos.x, footWorldPos.y, footWorldPos.z, worldHeight),
                UvRect = new Vector4(trackIndex, phaseSeconds, Mathf.Max(1, atlasCols), Mathf.Max(1, atlasRows)),
                ColorAndFade = new Vector4(tint.r, tint.g, tint.b, Mathf.Clamp01(alpha)),
                FlipAndMeta = new Vector4(flipX ? 1f : 0f, yawRad, aspectWidthOverHeight, paletteRow)
            });
        }

        public void Submit(Material material, Bounds worldBounds, Camera targetCamera = null, int layer = 0,
            ShadowCastingMode castShadows = ShadowCastingMode.On, bool receiveShadows = true, bool useGpuFrameLut = false)
        {
            LastSubmittedCount = 0;
            if (_disposed || _count <= 0 || material == null || _quadMesh == null) return;
            bool lutReady = _hasGpuLut && _gpuTracksBuffer != null && _gpuFramesBuffer != null;
            if ((useGpuFrameLut || _hasGpuLutInstances) && !lutReady) return;
            _instanceBuffer.SetData(_cpuStaging, 0, 0, _count);
            _mpb.Clear();
            _mpb.SetBuffer(InstancesId, _instanceBuffer);
            bool lutOn = (useGpuFrameLut || _hasGpuLutInstances) && lutReady;
            _mpb.SetFloat(UseGpuLutId, lutOn ? 1f : 0f);
            if (lutOn) { _mpb.SetBuffer(TracksId, _gpuTracksBuffer); _mpb.SetBuffer(FramesId, _gpuFramesBuffer); }
            else
            {
                EnsureDummyLutBuffers();
                _mpb.SetBuffer(TracksId, _dummyTracksBuffer);
                _mpb.SetBuffer(FramesId, _dummyFramesBuffer);
            }
            if (_atlasArray != null) { _mpb.SetTexture(BaseMapArrayId, _atlasArray); _mpb.SetFloat(UseTexArrayId, 1f); }
            Graphics.DrawMeshInstancedProcedural(_quadMesh, 0, material, worldBounds, _count, _mpb, castShadows, receiveShadows, layer, targetCamera);
            LastSubmittedCount = _count;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _instanceBuffer?.Release(); _instanceBuffer = null;
            ReleaseLutBuffers();
            _dummyTracksBuffer?.Release(); _dummyTracksBuffer = null;
            _dummyFramesBuffer?.Release(); _dummyFramesBuffer = null;
            if (_quadMesh != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(_quadMesh); else UnityEngine.Object.DestroyImmediate(_quadMesh); _quadMesh = null; }
        }

        private void ReleaseLutBuffers() { _gpuTracksBuffer?.Release(); _gpuTracksBuffer = null; _gpuFramesBuffer?.Release(); _gpuFramesBuffer = null; _hasGpuLut = false; }

        private void EnsureDummyLutBuffers()
        {
            if (_dummyTracksBuffer == null)
            {
                _dummyTracksBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, Marshal.SizeOf<AnimGpuTrackDesc>());
                _dummyTracksBuffer.SetData(new[] { new AnimGpuTrackDesc { FrameCount = 1u, TotalDurationSeconds = 1f } });
            }
            if (_dummyFramesBuffer == null)
            {
                _dummyFramesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, Marshal.SizeOf<AnimGpuFrameEntry>());
                _dummyFramesBuffer.SetData(new[] { new AnimGpuFrameEntry { EndTimeSeconds = 1f } });
            }
        }

        private void EnsureCapacity(int required)
        {
            if (required <= _capacity && _instanceBuffer != null) return;
            int next = Math.Max(16, required);
            var arr = new CrowdGpuInstanceData[next];
            if (_cpuStaging != null && _count > 0) Array.Copy(_cpuStaging, arr, _count);
            _cpuStaging = arr;
            _instanceBuffer?.Release();
            _instanceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, next, InstanceStrideBytes);
            _capacity = next;
        }

        internal static Mesh CreateFootPivotedQuad(string meshName)
        {
            var m = new Mesh { name = meshName, hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 1f, 0f), new Vector3(-0.5f, 1f, 0f) });
            m.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
            m.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0, false);
            m.bounds = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(1f, 1f, 0.1f));
            m.UploadMeshData(true);
            return m;
        }
    }
}
