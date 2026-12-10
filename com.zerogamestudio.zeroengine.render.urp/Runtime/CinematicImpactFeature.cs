using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    public readonly struct CinematicImpactShaderPropertyIds
    {
        public static readonly CinematicImpactShaderPropertyIds Default = FromNames(
            "_ZECinematicWave",
            "_ZECinematicOptics",
            "_ZECinematicTint",
            "_ZECinematicDomain");

        public CinematicImpactShaderPropertyIds(int waveId, int opticsId, int tintId, int domainId)
        {
            WaveId = waveId;
            OpticsId = opticsId;
            TintId = tintId;
            DomainId = domainId;
        }

        public int WaveId { get; }
        public int OpticsId { get; }
        public int TintId { get; }
        public int DomainId { get; }

        public static CinematicImpactShaderPropertyIds FromNames(
            string wavePropertyName,
            string opticsPropertyName,
            string tintPropertyName,
            string domainPropertyName)
        {
            return new CinematicImpactShaderPropertyIds(
                Shader.PropertyToID(wavePropertyName),
                Shader.PropertyToID(opticsPropertyName),
                Shader.PropertyToID(tintPropertyName),
                Shader.PropertyToID(domainPropertyName));
        }
    }

    public class CinematicImpactFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader _shader;
        private Material _material;
        private ImpactPass _pass;

        protected virtual string PassName => "ZeroEngine Cinematic Impact";
        protected virtual string TempColorTextureName => "ZeroEngine Cinematic Impact Color";
        protected virtual CinematicImpactShaderPropertyIds ShaderProperties => CinematicImpactShaderPropertyIds.Default;

        public override void Create()
        {
            CoreUtils.Destroy(_material);
            _material = _shader != null ? CoreUtils.CreateEngineMaterial(_shader) : null;
            _pass = _material != null
                ? new ImpactPass(_material, PassName, TempColorTextureName, ShaderProperties)
                : null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            if (_pass != null && renderingData.cameraData.renderType == CameraRenderType.Base
                && Pulse.TryGet(camera, out _))
            {
                renderer.EnqueuePass(_pass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_material);
            _material = null;
            _pass = null;
        }

        private sealed class ImpactPass : ScriptableRenderPass
        {
            private readonly Material _material;
            private readonly string _passName;
            private readonly string _tempColorTextureName;
            private readonly CinematicImpactShaderPropertyIds _shaderProperties;

            public ImpactPass(
                Material material,
                string passName,
                string tempColorTextureName,
                CinematicImpactShaderPropertyIds shaderProperties)
            {
                _material = material;
                _passName = passName;
                _tempColorTextureName = tempColorTextureName;
                _shaderProperties = shaderProperties;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var camera = frameData.Get<UniversalCameraData>().camera;
                var source = resources.activeColorTexture;
                if (resources.isActiveTargetBackBuffer || !source.IsValid() || !Pulse.TryGet(camera, out var pulse))
                {
                    return;
                }

                var descriptor = graph.GetTextureDesc(source);
                descriptor.name = _tempColorTextureName;
                descriptor.clearBuffer = false;
                var output = graph.CreateTexture(descriptor);
                var parameters = new RenderGraphUtils.BlitMaterialParameters(source, output, _material, 0)
                {
                    propertyBlock = pulse.BuildProperties(camera.aspect, _shaderProperties)
                };
                graph.AddBlitPass(parameters, passName: _passName);
                resources.cameraColor = output;
            }
        }

        public enum ImpactShape { Shockwave, BladeCut }

        public sealed class Pulse : IDisposable
        {
            private static readonly Dictionary<Camera, Pulse> Cameras = new();
            private readonly Camera _camera;
            private readonly MaterialPropertyBlock _properties = new();
            private Vector4 _wave;
            private Vector4 _domain;
            private float _radius;
            private ImpactShape _shape;
            private float _bladeAngle;
            private Color _tint;

            public Pulse(Camera camera)
            {
                _camera = camera;
                if (!ReferenceEquals(_camera, null))
                {
                    Cameras[_camera] = this;
                }
            }

            public bool IsActive => _wave.w > 0f;
            public bool HasDomain => _domain.y > .001f;

            public void SampleDomain(float phase, float weight) =>
                _domain = new Vector4(Mathf.Clamp01(phase), Mathf.Clamp01(weight), 0f, 0f);

            public void Sample(Vector3 worldCenter, float progress, float strength, float radius, Color tint,
                ImpactShape shape = ImpactShape.Shockwave, float bladeAngle = 24f)
            {
                _wave = Vector4.zero;
                if (_camera == null || progress <= 0f || progress >= 1f || strength <= 0f || radius <= 0f)
                {
                    return;
                }

                var center = _camera.WorldToViewportPoint(worldCenter);
                if (center.z <= 0f || center.x < -.1f || center.x > 1.1f || center.y < -.1f || center.y > 1.1f)
                {
                    return;
                }

                _wave = new Vector4(center.x, center.y, progress, strength);
                _radius = radius;
                _tint = tint;
                _shape = shape;
                _bladeAngle = bladeAngle;
            }

            internal static bool TryGet(Camera camera, out Pulse pulse)
            {
                pulse = null;
                return camera != null && Cameras.TryGetValue(camera, out pulse)
                    && pulse._camera == camera && (pulse.IsActive || pulse.HasDomain);
            }

            internal MaterialPropertyBlock BuildProperties(float aspect, CinematicImpactShaderPropertyIds propertyIds)
            {
                _properties.SetVector(propertyIds.WaveId, _wave);
                _properties.SetVector(propertyIds.OpticsId, new Vector4(Mathf.Max(.1f, aspect), _radius, (float)_shape, _bladeAngle));
                _properties.SetColor(propertyIds.TintId, _tint);
                _properties.SetVector(propertyIds.DomainId, _domain);
                return _properties;
            }

            public void Dispose()
            {
                _wave = Vector4.zero;
                _domain = Vector4.zero;
                if (!ReferenceEquals(_camera, null) && Cameras.TryGetValue(_camera, out var current) && ReferenceEquals(current, this))
                {
                    Cameras.Remove(_camera);
                }
            }
        }
    }
}
