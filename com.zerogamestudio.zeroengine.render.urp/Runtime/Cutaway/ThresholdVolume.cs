using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// 为已有的 URP 相机借用一个临时后处理层。两段镜头不叠画，过门顶点以低对比度颜色查找表收束亮度。
    /// 使用相机本来的调色管线，URP 的像素角色补画也能采样相同的曝光和颜色表。
    /// </summary>
    public sealed class ThresholdVolume : IDisposable
    {
        private readonly UniversalAdditionalCameraData _camera;
        private readonly FocusPass _pass;
        private readonly Camera _lens;
        private readonly int _bit;
        private readonly bool _added;
        private readonly GameObject _host;
        private readonly VolumeProfile _profile;
        private readonly Volume _volume;
        private readonly ColorAdjustments _grade;
        private readonly WhiteBalance _balance;
        private readonly Vignette _vignette;
        private readonly ColorLookup _lookup;
        private readonly Texture2D _shade;
        private readonly Texture2D _light;
        private bool _disposed;
        public bool Active => !_disposed && _volume && _volume.enabled;
        public float Exposure => Active ? _grade.postExposure.value : 0f;
        public float Compression => Active ? _lookup.contribution.value : 0f;

        public int FocusFrames => _pass?.Frames ?? 0;

        private sealed class FocusPass : ScriptableRenderPass, IDisposable
        {
            private readonly Material _material;
            private readonly MaterialPropertyBlock _sample = new MaterialPropertyBlock();
            private static readonly int Lens = Shader.PropertyToID("_ThresholdLens");
            public int Frames { get; private set; }
            public bool Active { get; private set; }

            public FocusPass(Shader shader)
            {
                _material = CoreUtils.CreateEngineMaterial(shader);
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public void Sample(float strength, bool bright)
            {
                Active = strength > .001f;
                if (!Active) return;
                _sample.SetVector(Lens, new Vector4(strength * strength * 1.57f, strength, bright ? 1f : 0f, 0));
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var input = resources.activeColorTexture;
                if (!Active || resources.isActiveTargetBackBuffer || !input.IsValid()) return;
                var desc = graph.GetTextureDesc(input);
                desc.clearBuffer = false;
                desc.name = "Threshold focus X";
                var temp = graph.CreateTexture(desc);
                desc.name = "Threshold focus Y";
                var output = graph.CreateTexture(desc);
                graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(input, temp, _material, 0)
                    { propertyBlock = _sample }, passName: "Threshold · horizontal");
                graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(temp, output, _material, 1)
                    { propertyBlock = _sample }, passName: "Threshold · vertical");
                resources.cameraColor = output;
                Frames++;
            }

            public void Dispose() => CoreUtils.Destroy(_material);
        }

        private void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera == _lens && _pass != null && _pass.Active && _camera && _camera.renderPostProcessing)
                _camera.scriptableRenderer.EnqueuePass(_pass);
        }

        public ThresholdVolume(Camera camera, int layer, Shader focusShader = null, float priority = 195f)
        {
            if (!camera || !camera.TryGetComponent(out UniversalAdditionalCameraData data)
                || !data.renderPostProcessing || !UniversalRenderPipeline.asset)
                throw new ArgumentException("ThresholdVolume needs an existing camera with URP post-processing.", nameof(camera));
            if (layer < 0 || layer > 31) throw new ArgumentOutOfRangeException(nameof(layer));
            if (!float.IsFinite(priority)) throw new ArgumentOutOfRangeException(nameof(priority));
            if (focusShader && (!focusShader.isSupported || focusShader.passCount < 2))
                throw new ArgumentException("Threshold focus needs two supported passes.", nameof(focusShader));
            _lens = camera;
            _camera = data;
            _bit = 1 << layer;
            _added = (_camera.volumeLayerMask.value & _bit) == 0;
            _host = new GameObject("Threshold exposure") { hideFlags = HideFlags.HideAndDontSave, layer = layer };
            _host.SetActive(false);
            try
            {
                _host.transform.SetParent(camera.transform, false);
                _profile = ScriptableObject.CreateInstance<VolumeProfile>();
                _profile.hideFlags = HideFlags.HideAndDontSave;
                _volume = _host.AddComponent<Volume>();
                _volume.enabled = false;
                _volume.isGlobal = true;
                _volume.priority = priority;
                _volume.weight = 1f;
                _volume.sharedProfile = _profile;
                _grade = _profile.Add<ColorAdjustments>(false);
                _balance = _profile.Add<WhiteBalance>(false);
                _vignette = _profile.Add<Vignette>(false);
                _lookup = _profile.Add<ColorLookup>(false);
                int size = UniversalRenderPipeline.asset.colorGradingLutSize;
                _shade = Stock(size, false);
                _light = Stock(size, true);
                _lookup.texture.Override(_shade);
                _lookup.contribution.Override(0);
                if (_added) _camera.volumeLayerMask = _camera.volumeLayerMask.value | _bit;
                if (focusShader)
                {
                    _pass = new FocusPass(focusShader);
                    RenderPipelineManager.beginCameraRendering += BeginCamera;
                }
                _host.SetActive(true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // 查找表在进入预览时创建两次。过门逐帧只调节参数，不抓屏、不分配临时相机。
        private static Texture2D Stock(int size, bool daylight)
        {
            var texture = new Texture2D(size * size, size, TextureFormat.RGBA32, false, true)
            {
                name = daylight ? "Threshold · daylight" : "Threshold · shade",
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            var pixels = new Color32[size * size * size];
            var bias = daylight ? new Color(.345f, .361f, .373f) : new Color(.048f, .036f, .052f);
            float headroom = daylight ? .428f : .323f;
            float d = 1f / (size - 1);
            for (int g = 0; g < size; g++)
            for (int b = 0; b < size; b++)
            for (int r = 0; r < size; r++)
            {
                float y = (.235f * r + .677f * g + .088f * b) * d;
                float value = headroom * (daylight ? Mathf.SmoothStep(0f, 1f, y) : Mathf.Sqrt(y));
                pixels[(g * size + b) * size + r] = new Color(bias.r + value,
                    bias.g + .925f * value, bias.b + .817f * value, 1f);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        public void Present(ThresholdExposure exposure, float baseExposure, float interiorWarmth)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ThresholdVolume));
            if (exposure == null) throw new ArgumentNullException(nameof(exposure));
            if (!float.IsFinite(baseExposure) || !float.IsFinite(interiorWarmth))
                throw new ArgumentException("Invalid grading inputs.");
            bool active = exposure.Switching || exposure.Inside;
            _pass?.Sample(exposure.Weight, exposure.Highlight);
            if (_volume.enabled != active) _volume.enabled = active;
            if (!active) return;
            float w = exposure.Weight;
            float warm = exposure.Inside ? Mathf.Clamp(interiorWarmth, -1f, 1f) : 0f;
            _grade.postExposure.Override(baseExposure + exposure.Exposure);
            _grade.contrast.Override(Mathf.Lerp(9.2f, -12, w));
            _balance.temperature.Override(6.4f * warm + (exposure.Highlight ? 5f : -1.85f) * w);
            _vignette.intensity.Override(Mathf.Lerp(exposure.Inside ? .333f : .282f, exposure.Highlight ? .399f : .595f, w));
            _vignette.smoothness.Override(Mathf.Lerp(.53f, .71f, w));
            _lookup.texture.Override(exposure.Highlight ? _light : _shade);
            _lookup.contribution.Override(exposure.Compression);
        }

        private static void Retire(Object item)
        {
            if (!item) return;
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_pass != null)
            {
                RenderPipelineManager.beginCameraRendering -= BeginCamera;
                _pass.Dispose();
            }
            if (_camera && _added) _camera.volumeLayerMask = _camera.volumeLayerMask.value & ~_bit;
            if (_volume)
            {
                _volume.enabled = false;
                _volume.sharedProfile = null;
            }
            if (_profile)
            {
                foreach (var component in _profile.components) Retire(component);
                Retire(_profile);
            }
            Retire(_light);
            Retire(_shade);
            Retire(_host);
        }
    }
}
