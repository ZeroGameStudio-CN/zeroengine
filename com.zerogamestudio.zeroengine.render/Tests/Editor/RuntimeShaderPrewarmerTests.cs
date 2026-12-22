using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render.Warmup;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class RuntimeShaderPrewarmerTests
    {
        [Test]
        public void ParallelFullscreenWarmup_MatchesPlatformAndBackendMatrix()
        {
            foreach (var (platform, api) in new[]
            {
                (RuntimePlatform.Android, GraphicsDeviceType.Vulkan),
                (RuntimePlatform.WindowsPlayer, GraphicsDeviceType.Direct3D12),
                (RuntimePlatform.WindowsPlayer, GraphicsDeviceType.Vulkan),
                (RuntimePlatform.LinuxPlayer, GraphicsDeviceType.Vulkan),
                (RuntimePlatform.OSXPlayer, GraphicsDeviceType.Metal),
                (RuntimePlatform.IPhonePlayer, GraphicsDeviceType.Metal),
            })
            {
                Assert.That(GraphicsStateWarmupBackend.UseParallelFullscreenWarmup(platform, api, true), Is.True, $"{platform} {api}");
                Assert.That(GraphicsStateWarmupBackend.UseParallelFullscreenWarmup(platform, api, false), Is.False, $"{platform} {api} no parallel PSO");
            }

            foreach (var (platform, api) in new[]
            {
                (RuntimePlatform.WindowsPlayer, GraphicsDeviceType.Direct3D11),
                (RuntimePlatform.LinuxPlayer, GraphicsDeviceType.OpenGLCore),
                (RuntimePlatform.Android, GraphicsDeviceType.OpenGLES3),
                (RuntimePlatform.OSXPlayer, GraphicsDeviceType.Null),
                (RuntimePlatform.WindowsEditor, GraphicsDeviceType.Direct3D12),
                (RuntimePlatform.OSXEditor, GraphicsDeviceType.Metal),
                (RuntimePlatform.LinuxEditor, GraphicsDeviceType.Vulkan),
            })
            {
                Assert.That(GraphicsStateWarmupBackend.UseParallelFullscreenWarmup(platform, api, true), Is.False, $"{platform} {api}");
            }
        }

        [Test]
        public void DefaultFullscreenTriangle_HasExpectedVertexLayout()
        {
            Mesh tri = GraphicsStateWarmupBackend.CreateDefaultFullscreenTriangle();
            try
            {
                Assert.That(tri.vertexCount, Is.EqualTo(3));
                Assert.That(tri.GetTopology(0), Is.EqualTo(MeshTopology.Triangles));
                Assert.That(tri.HasVertexAttribute(VertexAttribute.Position), Is.True);
                Assert.That(tri.HasVertexAttribute(VertexAttribute.TexCoord0), Is.True);
                Assert.That(tri.HasVertexAttribute(VertexAttribute.Color), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(tri);
            }
        }

        [Test]
        public void RuntimeShaderPrewarmer_ResetReleasesExternalCollectionAndClearsState()
        {
            bool released = false;
            using var prewarmer = new RuntimeShaderPrewarmer();
            prewarmer.BeginBootWarmup(
                new RuntimeShaderPrewarmerHooks
                {
                    IsBootGateReleased = () => false,
                    DidExternalCollectionFail = () => true,
                    ReleaseExternalCollection = () => released = true
                },
                preloadTextureResources: null,
                fullscreenShaderSpecs: null,
                coreShaderNames: new[] { "Hidden/InternalErrorShader" },
                hasBootGate: true,
                hasExternalCollection: true);

            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                Assert.That(prewarmer.GetProgress().BootWarmupQueued, Is.True);
                prewarmer.UpdateStep(1);
                Assert.That(prewarmer.GetProgress().CollectionStatus, Is.EqualTo(WarmupCollectionStatus.Failed));
            }

            prewarmer.Reset();
            WarmupProgress after = prewarmer.GetProgress();
            Assert.That(after.BootWarmupQueued, Is.False);
            Assert.That(after.IsBootGraphicsPending, Is.False);
            Assert.That(after.PendingJobCount, Is.EqualTo(0));
            Assert.That(after.WarmedJobCount, Is.EqualTo(0));
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                Assert.That(released, Is.True);
        }

#if UNITY_6000_0_OR_NEWER
        [Test]
        public void CollectFullscreenStates_InvokesConsumerPostProcessor()
        {
            Shader shader = Shader.Find("Sprites/Default");
            Assert.That(shader, Is.Not.Null);
            var material = new Material(shader);
            var mesh = GraphicsStateWarmupBackend.CreateDefaultFullscreenTriangle();
            var states = new GraphicsStateCollection
            {
                graphicsDeviceType = SystemInfo.graphicsDeviceType,
                runtimePlatform = Application.platform,
                qualityLevelName = QualitySettings.names[QualitySettings.GetQualityLevel()],
            };
            bool postProcessed = false;
            try
            {
                GraphicsStateWarmupBackend.CollectFullscreenStates(states, mesh, material, (_, _) => postProcessed = true);
                var variants = new List<GraphicsStateCollection.ShaderVariant>();
                states.GetVariants(variants);
                Assert.That(variants.Any(v => v.shader == shader), Is.True);
                Assert.That(postProcessed, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(states);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }
        }
#endif
    }
}
