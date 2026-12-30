using System;
using System.Runtime.InteropServices;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>GPU 实例化单角色数据块（严格 64 字节对齐）：同时支持直传 UV 与 GPU Frame-LUT 模式。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CrowdGpuInstanceData
    {
        public Vector4 PosAndScale;      // xyz=脚底世界坐标, w=高度缩放
        public Vector4 UvRect;           // 直传模式=xy(u0,v0)+zw(du,dv); GPU LUT 模式=x(trackIndex), y(phaseSeconds), z(cols), w(rows)
        public Vector4 ColorAndFade;     // rgb=染色, a=LOD/淡入淡出透明度
        public Vector4 FlipAndMeta;      // x=flipX(0/1), y=yawRad, z=aspectWidthOverHeight, w=paletteRow(<0 关闭)
    }

    /// <summary>
    /// 高密度像素人群 GPU Instancing 批渲染器（DrawMeshInstancedProcedural）：
    /// 支持经典 UV 直传与 GPU Frame-LUT 零 CPU 帧表采样双模式，零每帧 GC。
    /// </summary>
    public sealed class CrowdGpuAnimBatcher : IDisposable
    {
        private static readonly int InstancesId = Shader.PropertyToID("_ZeroCrowdInstances");
        private static readonly int TracksId = Shader.PropertyToID("_ZeroAnimTracks");
        private static readonly int FramesId = Shader.PropertyToID("_ZeroAnimFrames");
        private static readonly int UseGpuLutId = Shader.PropertyToID("_ZeroUseGpuFrameLut");

        private readonly MaterialPropertyBlock _mpb = new();
        private Mesh _quadMesh;
        private GraphicsBuffer _instanceBuffer, _gpuTracksBuffer, _gpuFramesBuffer;
        private CrowdGpuInstanceData[] _cpuStaging;
        private int _capacity, _count;
        private bool _hasGpuLut, _disposed;

        public int Capacity => _capacity;
        public int Count => _count;
        public bool HasGpuFrameLut => _hasGpuLut;
        public static int InstanceStrideBytes => Marshal.SizeOf<CrowdGpuInstanceData>();

        public CrowdGpuAnimBatcher(int initialCapacity = 256)
        {
            EnsureCapacity(Mathf.Max(16, initialCapacity));
            _quadMesh = BuildFootPivotedQuad();
        }

        /// <summary>将扁平 AnimLibraryBlob 帧表一次上传至 GPU StructuredBuffer（开启 GPU 帧表 LUT 模式）。</summary>
        public void BindGpuFrameLut(AnimLibraryBlob library)
        {
            ReleaseLutBuffers();
            if (library == null) return;
            library.BuildGpuFrameLut(out AnimGpuTrackDesc[] tracks, out AnimGpuFrameEntry[] frames);
            if (tracks.Length == 0 || frames.Length == 0) return;

            _gpuTracksBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, tracks.Length, Marshal.SizeOf<AnimGpuTrackDesc>());
            _gpuTracksBuffer.SetData(tracks);
            _gpuFramesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, frames.Length, Marshal.SizeOf<AnimGpuFrameEntry>());
            _gpuFramesBuffer.SetData(frames);
            _hasGpuLut = true;
        }

        public void BeginFrame() => _count = 0;

        public void AddInstance(in CrowdGpuInstanceData data)
        {
            if (_disposed) return;
            if (_count >= _capacity) EnsureCapacity(_capacity * 2);
            _cpuStaging[_count++] = data;
        }

        /// <summary>GPU Frame-LUT 快速写入：CPU 只写位置与相位，零帧表二分查表。</summary>
        public void AddGpuLutInstance(
            Vector3 footWorldPos, float worldHeight, float aspectWidthOverHeight,
            int trackIndex, float phaseSeconds, int atlasCols, int atlasRows,
            bool flipX, float yawRad, Color tint, float alpha = 1f, float paletteRow = -1f)
        {
            AddInstance(new CrowdGpuInstanceData
            {
                PosAndScale = new Vector4(footWorldPos.x, footWorldPos.y, footWorldPos.z, worldHeight),
                UvRect = new Vector4(trackIndex, phaseSeconds, Mathf.Max(1, atlasCols), Mathf.Max(1, atlasRows)),
                ColorAndFade = new Vector4(tint.r, tint.g, tint.b, Mathf.Clamp01(alpha)),
                FlipAndMeta = new Vector4(flipX ? 1f : 0f, yawRad, aspectWidthOverHeight, paletteRow)
            });
        }

        public void Submit(Material material, Bounds worldBounds, Camera targetCamera = null, int layer = 0,
            UnityEngine.Rendering.ShadowCastingMode castShadows = UnityEngine.Rendering.ShadowCastingMode.On,
            bool receiveShadows = true, bool useGpuFrameLut = false)
        {
            if (_disposed || _count <= 0 || material == null || _quadMesh == null) return;
            _instanceBuffer.SetData(_cpuStaging, 0, 0, _count);
            _mpb.Clear();
            _mpb.SetBuffer(InstancesId, _instanceBuffer);
            bool lutOn = useGpuFrameLut && _hasGpuLut && _gpuTracksBuffer != null && _gpuFramesBuffer != null;
            _mpb.SetFloat(UseGpuLutId, lutOn ? 1f : 0f);
            if (lutOn)
            {
                _mpb.SetBuffer(TracksId, _gpuTracksBuffer);
                _mpb.SetBuffer(FramesId, _gpuFramesBuffer);
            }
            Graphics.DrawMeshInstancedProcedural(_quadMesh, 0, material, worldBounds, _count, _mpb,
                castShadows, receiveShadows, layer, targetCamera);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _instanceBuffer?.Release(); _instanceBuffer = null;
            ReleaseLutBuffers();
            if (_quadMesh != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_quadMesh);
                else UnityEngine.Object.DestroyImmediate(_quadMesh);
                _quadMesh = null;
            }
        }

        private void ReleaseLutBuffers()
        {
            _gpuTracksBuffer?.Release(); _gpuTracksBuffer = null;
            _gpuFramesBuffer?.Release(); _gpuFramesBuffer = null;
            _hasGpuLut = false;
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

        private static Mesh BuildFootPivotedQuad()
        {
            var mesh = new Mesh { name = "ZeroCrowdFootQuad", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 1f, 0f), new Vector3(-0.5f, 1f, 0f) });
            mesh.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
            mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0, false);
            mesh.bounds = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(1f, 1f, 0.1f));
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
