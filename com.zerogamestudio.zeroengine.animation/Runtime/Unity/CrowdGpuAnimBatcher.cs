using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 64 字节对齐的 Crowd GPU 实例数据（4 × float4），零位运算歧义，
    /// 供 ZeroCrowdGpuInstanced.shader 的全部 4 个 URP Pass 通过 SV_InstanceID 直接读取。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CrowdGpuAnimInstance
    {
        public const int StrideBytes = 64;

        /// <summary>xyz = 世界坐标，w = 统一缩放。</summary>
        public Vector4 PositionScale;

        /// <summary>x = 图集列号，y = 图集行号，z = 遮挡不透明度 [0,1]，w = 拱手弯折度 [0,1]。</summary>
        public Vector4 CellOpacityBend;

        /// <summary>rgb = 染色系数（线性空间），a = 预留/闪白强度。</summary>
        public Vector4 TintFlash;

        /// <summary>x = sin(yaw)，y = cos(yaw)，z = 色板行索引，w = 镜像符号（+1 正常，-1 水平镜像）。</summary>
        public Vector4 FacingPaletteMirror;

        public static CrowdGpuAnimInstance Create(
            Vector3 worldPosition,
            float uniformScale,
            int cellCol,
            int cellRow,
            float opacity,
            float bend,
            Color linearTint,
            float yawRadians,
            int paletteRow,
            bool mirrorX,
            float flash = 0f)
        {
            return new CrowdGpuAnimInstance
            {
                PositionScale = new Vector4(worldPosition.x, worldPosition.y, worldPosition.z, uniformScale),
                CellOpacityBend = new Vector4(cellCol, cellRow, Mathf.Clamp01(opacity), Mathf.Clamp01(bend)),
                TintFlash = new Vector4(linearTint.r, linearTint.g, linearTint.b, Mathf.Clamp01(flash)),
                FacingPaletteMirror = new Vector4(
                    Mathf.Sin(yawRadians),
                    Mathf.Cos(yawRadians),
                    paletteRow,
                    mirrorX ? -1f : 1f)
            };
        }
    }

    /// <summary>
    /// 零 GC Crowd GPU Instancing 批渲染器：
    /// 使用预分配固定数组 + CPU 视锥剔除 + Structured GraphicsBuffer + Graphics.RenderMeshPrimitives，
    /// 绕开 1023/64KB CBUFFER 限制与 SRP Batcher 冲突，把数百名群演实例压成单次 Draw Call。
    /// </summary>
    public sealed class CrowdGpuAnimBatcher : IDisposable
    {
        public static readonly int InstancesBufferId = Shader.PropertyToID("_ZeroCrowdInstances");

        private readonly Plane[] _frustumPlanes = new Plane[6];
        private readonly MaterialPropertyBlock _propertyBlock = new MaterialPropertyBlock();
        private CrowdGpuAnimInstance[] _cpuBuffer;
        private GraphicsBuffer _gpuBuffer;
        private int _count;
        private Vector3 _boundsMin;
        private Vector3 _boundsMax;
        private bool _hasFrustum;
        private bool _disposed;

        public int Capacity => _cpuBuffer.Length;
        public int Count => _count;

        public CrowdGpuAnimBatcher(int initialCapacity = 256)
        {
            int cap = Mathf.Max(16, initialCapacity);
            _cpuBuffer = new CrowdGpuAnimInstance[cap];
        }

        /// <summary>每帧提交前重置计数并可选更新相机视锥平面（零分配）。</summary>
        public void BeginFrame(Camera cullCamera = null)
        {
            _count = 0;
            _boundsMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            _boundsMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

            if (cullCamera != null)
            {
                GeometryUtility.CalculateFrustumPlanes(cullCamera, _frustumPlanes);
                _hasFrustum = true;
            }
            else
            {
                _hasFrustum = false;
            }
        }

        /// <summary>尝试提交一个角色实例（带快速包围球视锥剔除，零 GC）。</summary>
        public bool TryAdd(in CrowdGpuAnimInstance instance, float cullRadius = 1.6f)
        {
            if (_disposed)
            {
                return false;
            }

            Vector3 center = new Vector3(
                instance.PositionScale.x,
                instance.PositionScale.y + Mathf.Max(0.5f, cullRadius * 0.5f),
                instance.PositionScale.z);

            if (_hasFrustum && !IsSphereInsideFrustum(center, cullRadius))
            {
                return false;
            }

            EnsureCpuCapacity(_count + 1);
            _cpuBuffer[_count++] = instance;

            Vector3 pad = new Vector3(cullRadius, cullRadius, cullRadius);
            _boundsMin = Vector3.Min(_boundsMin, center - pad);
            _boundsMax = Vector3.Max(_boundsMax, center + pad);
            return true;
        }

        /// <summary>上传本帧可见实例至 GPU 并以单次过程化合批提交给 URP。</summary>
        public int Submit(
            Mesh quadMesh,
            Material crowdMaterial,
            int layer = 0,
            ShadowCastingMode shadowCastingMode = ShadowCastingMode.TwoSided,
            bool receiveShadows = true,
            Camera targetCamera = null)
        {
            if (_disposed || _count <= 0 || quadMesh == null || crowdMaterial == null)
            {
                return 0;
            }

            EnsureGpuBuffer(_count);
            _gpuBuffer.SetData(_cpuBuffer, 0, 0, _count);
            _propertyBlock.SetBuffer(InstancesBufferId, _gpuBuffer);

            Bounds worldBounds = new Bounds((_boundsMin + _boundsMax) * 0.5f, Vector3.Max(Vector3.one, _boundsMax - _boundsMin));
            Graphics.DrawMeshInstancedProcedural(
                quadMesh,
                0,
                crowdMaterial,
                worldBounds,
                _count,
                _propertyBlock,
                shadowCastingMode,
                receiveShadows,
                layer,
                targetCamera);
            return _count;
        }

        public ReadOnlySpan<CrowdGpuAnimInstance> GetVisibleSlice() => new ReadOnlySpan<CrowdGpuAnimInstance>(_cpuBuffer, 0, _count);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _count = 0;
            _gpuBuffer?.Dispose();
            _gpuBuffer = null;
        }

        private bool IsSphereInsideFrustum(Vector3 center, float radius)
        {
            for (int i = 0; i < 6; i++)
            {
                if (_frustumPlanes[i].GetDistanceToPoint(center) < -radius)
                {
                    return false;
                }
            }

            return true;
        }

        private void EnsureCpuCapacity(int required)
        {
            if (required <= _cpuBuffer.Length)
            {
                return;
            }

            int next = _cpuBuffer.Length;
            while (next < required)
            {
                next <<= 1;
            }

            Array.Resize(ref _cpuBuffer, next);
        }

        private void EnsureGpuBuffer(int required)
        {
            if (_gpuBuffer != null && _gpuBuffer.count >= required)
            {
                return;
            }

            int next = _gpuBuffer != null ? _gpuBuffer.count : 256;
            while (next < required)
            {
                next <<= 1;
            }

            _gpuBuffer?.Dispose();
            _gpuBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, next, CrowdGpuAnimInstance.StrideBytes);
        }
    }
}
