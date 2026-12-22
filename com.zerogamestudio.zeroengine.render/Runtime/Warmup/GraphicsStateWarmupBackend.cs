using System;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Warmup
{
    /// <summary>
    /// Unity 6000.x GraphicsStateCollection parallel PSO warmup backend with strict handle lifecycle:
    /// always completes an active JobHandle before destroying native resources on completion or domain reset.
    /// </summary>
    public sealed class GraphicsStateWarmupBackend : IDisposable
    {
        public static bool UseParallelFullscreenWarmup(
            RuntimePlatform platform,
            GraphicsDeviceType graphicsApi,
            bool supportsParallelPso)
        {
            if (!supportsParallelPso)
                return false;

            switch (platform)
            {
                case RuntimePlatform.Android:
                    return graphicsApi == GraphicsDeviceType.Vulkan;
                case RuntimePlatform.WindowsPlayer:
                    return graphicsApi == GraphicsDeviceType.Direct3D12 || graphicsApi == GraphicsDeviceType.Vulkan;
                case RuntimePlatform.LinuxPlayer:
                    return graphicsApi == GraphicsDeviceType.Vulkan;
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.IPhonePlayer:
                    return graphicsApi == GraphicsDeviceType.Metal;
                default:
                    return false;
            }
        }

#if UNITY_6000_0_OR_NEWER
        private GraphicsStateCollection _activeStates;
        private JobHandle _activeWarmup;

        public bool HasActiveJob => _activeStates != null;
        public bool IsCompleted => _activeStates != null && _activeWarmup.IsCompleted;

        public static void CollectFullscreenStates(
            GraphicsStateCollection states,
            Mesh mesh,
            Material material,
            Action<GraphicsStateCollection, Material> postProcessStates = null)
        {
            if (!states) throw new ArgumentNullException(nameof(states));
            if (!mesh) throw new ArgumentNullException(nameof(mesh));
            if (!material) throw new ArgumentNullException(nameof(material));

            var meshes = new[] { mesh };
            var materials = new[] { material };
            using var subpasses = new NativeArray<SubPassDescriptor>(new[]
            {
                new SubPassDescriptor { colorOutputs = new AttachmentIndexArray(new[] { 0 }) },
            }, Allocator.Temp);

            AddFullscreenStates(states, meshes, materials, subpasses, RenderTextureFormat.ARGB32);
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.DefaultHDR))
                AddFullscreenStates(states, meshes, materials, subpasses, RenderTextureFormat.DefaultHDR);

            postProcessStates?.Invoke(states, material);
        }

        public bool TryStart(
            Material material,
            Func<Mesh> createMesh,
            Action<GraphicsStateCollection, Material> postProcessStates,
            out Exception error)
        {
            error = null;
            if (HasActiveJob)
                throw new InvalidOperationException("A parallel GraphicsStateCollection warmup job is already active.");

            var states = new GraphicsStateCollection
            {
                graphicsDeviceType = SystemInfo.graphicsDeviceType,
                runtimePlatform = Application.platform,
                qualityLevelName = QualitySettings.names[QualitySettings.GetQualityLevel()],
            };
            Mesh mesh = null;
            try
            {
                mesh = createMesh != null ? createMesh() : CreateDefaultFullscreenTriangle();
                CollectFullscreenStates(states, mesh, material, postProcessStates);
                if (states.totalGraphicsStateCount == 0)
                    throw new InvalidOperationException("No fullscreen graphics states were generated.");

                _activeWarmup = states.WarmUp(default);
                _activeStates = states;
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                return false;
            }
            finally
            {
                if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
                if (!_activeStates && states) UnityEngine.Object.DestroyImmediate(states);
            }
        }

        public bool CompleteAndDispose()
        {
            if (!_activeStates)
                return false;

            try
            {
                _activeWarmup.Complete();
                return _activeStates.isWarmedUp;
            }
            finally
            {
                _activeWarmup = default;
                UnityEngine.Object.DestroyImmediate(_activeStates);
                _activeStates = null;
            }
        }

        public void Dispose()
        {
            if (_activeStates)
                CompleteAndDispose();
        }

        private static void AddFullscreenStates(
            GraphicsStateCollection states,
            Mesh[] meshes,
            Material[] materials,
            NativeArray<SubPassDescriptor> subpasses,
            RenderTextureFormat format)
        {
            using var attachments = new NativeArray<AttachmentDescriptor>(
                new[] { new AttachmentDescriptor(format) }, Allocator.Temp);
            states.AddGraphicsStates(meshes, materials, 1, attachments, subpasses);
        }
#else
        public bool HasActiveJob => false;
        public bool IsCompleted => false;

        public bool TryStart(
            Material material,
            Func<Mesh> createMesh,
            Action<GraphicsStateCollection, Material> postProcessStates,
            out Exception error)
        {
            error = new PlatformNotSupportedException("Parallel GraphicsStateCollection warmup requires Unity 6000.0+.");
            return false;
        }

        public bool CompleteAndDispose() => false;
        public void Dispose() { }
#endif

        public static Mesh CreateDefaultFullscreenTriangle()
        {
            var mesh = new Mesh
            {
                name = "ZE Warmup Fullscreen Triangle",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(new[]
            {
                new Vector3(-1f, -1f, 0f),
                new Vector3(3f, -1f, 0f),
                new Vector3(-1f, 3f, 0f),
            });
            mesh.SetUVs(0, new[]
            {
                new Vector2(0f, 0f),
                new Vector2(2f, 0f),
                new Vector2(0f, 2f),
            });
            mesh.SetColors(new[] { Color.white, Color.white, Color.white });
            mesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0, calculateBounds: false);
            return mesh;
        }
    }
}
