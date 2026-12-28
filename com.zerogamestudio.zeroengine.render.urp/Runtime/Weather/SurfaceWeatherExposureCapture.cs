using System;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render.Weather;

namespace ZeroEngine.Render.Urp.Weather
{
    internal sealed class SurfaceWeatherExposureCapture : IDisposable
    {
        private static readonly int DepthTestId = Shader.PropertyToID("_ZeroDepthTest");
        private static readonly int RainExposureId = Shader.PropertyToID("_ZeroWeatherRainExposure");
        private static readonly int SnowExposureId = Shader.PropertyToID("_ZeroWeatherSnowExposure");
        private static readonly int ExposureUId = Shader.PropertyToID("_ZeroWeatherExposureU");
        private static readonly int ExposureVId = Shader.PropertyToID("_ZeroWeatherExposureV");
        private static readonly int ExposureAxisId = Shader.PropertyToID("_ZeroWeatherExposureAxis");
        private static readonly int ExposureSizeId = Shader.PropertyToID("_ZeroWeatherExposureSize");
        private static readonly int ExposureReadyId = Shader.PropertyToID("_ZeroWeatherExposureReady");
        private static readonly int CaptureUId = Shader.PropertyToID("_ZeroCaptureU");
        private static readonly int CaptureVId = Shader.PropertyToID("_ZeroCaptureV");
        private static readonly int CaptureAxisId = Shader.PropertyToID("_ZeroCaptureAxis");
        private static readonly int CaptureParamsId = Shader.PropertyToID("_ZeroCaptureParams");
        private static readonly int CaptureBaseMapId = Shader.PropertyToID("_ZeroCaptureBaseMap");
        private static readonly int CaptureBaseSTId = Shader.PropertyToID("_ZeroCaptureBaseST");
        private static readonly int CaptureAlphaClipId = Shader.PropertyToID("_ZeroCaptureAlphaClip");
        private static readonly int CaptureCutoffId = Shader.PropertyToID("_ZeroCaptureCutoff");
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseMapSTId = Shader.PropertyToID("_BaseMap_ST");
        private static readonly int AlphaClipId = Shader.PropertyToID("_AlphaClip");
        private static readonly int CutoffId = Shader.PropertyToID("_Cutoff");

        private sealed class Map
        {
            public RenderTexture Published, Staging;
            public float[] PublishedPixels, StagingPixels;
            public SurfaceWeatherProjection Projection, PendingProjection;
            public bool HasPublished;
            public AsyncGPUReadbackRequest Request;
            public Action<AsyncGPUReadbackRequest> ReceiveCallback;
            public bool HasRequest;
            public bool Copied;
        }
        private readonly Map[] _maps = { new(), new() };
        private readonly SurfaceWeatherSceneProfileSO _profile;
        private readonly Material _capture;
        private readonly MaterialPropertyBlock _sourceProperties = new();
        private readonly Vector4[] _u = new Vector4[2], _v = new Vector4[2], _axes = new Vector4[2];
        private CommandBuffer _command;
        private bool _pending;
        private bool _disposed;
        private int _capturedVersion = -1;
        private float _nextCapture;
        public bool Ready { get; private set; }
        public int PublishedGeneration { get; private set; }
        public string Failure { get; private set; }

        public SurfaceWeatherExposureCapture(SurfaceWeatherSceneProfileSO profile)
        {
            if (!SystemInfo.supportsAsyncGPUReadback || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat))
                throw new NotSupportedException("Scene exposure requires RFloat rendering and async GPU readback.");
            _profile = profile;
            _capture = new Material(profile.ExposureShader) { hideFlags = HideFlags.DontSave };
            // ShaderLab translates its logical depth comparison for a reversed-Z device.
            // Reversing the comparison here a second time selects the bottom of the scene.
            _capture.SetFloat(DepthTestId, (float)CompareFunction.LessEqual);
            _command = new CommandBuffer { name = "Zero scene weather geometry exposure" };
            int size = profile.ExposureResolution;
            try
            {
                for (int i = 0; i < _maps.Length; i++)
                {
                    Map map = _maps[i];
                    map.Published = Allocate(size, "Published", i);
                    map.Staging = Allocate(size, "Staging", i);
                    map.PublishedPixels = new float[size * size];
                    map.StagingPixels = new float[size * size];
                    map.ReceiveCallback = request => Receive(map, request);
                }
            }
            catch { Dispose(); throw; }
        }

        private static RenderTexture Allocate(int size, string role, int index)
        {
            var texture = new RenderTexture(size, size, 24, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
            {
                name = $"ZeroSurfaceWeather_{role}_{index}", hideFlags = HideFlags.DontSave,
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, useMipMap = false, autoGenerateMips = false
            };
            if (!texture.Create())
            {
                SurfaceWeatherMaterialCache.DestroyOwned(texture);
                throw new InvalidOperationException("Could not create the bounded scene exposure target.");
            }
            return texture;
        }

        public void Tick(SurfaceWeatherSceneRegistry registry)
        {
            if (Failure != null) return;
            if (_pending)
            {
                if (!_maps[0].Copied || !_maps[1].Copied) return;
                for (int i = 0; i < _maps.Length; i++)
                {
                    Map map = _maps[i];
                    (map.Published, map.Staging) = (map.Staging, map.Published);
                    (map.PublishedPixels, map.StagingPixels) = (map.StagingPixels, map.PublishedPixels);
                    map.Projection = map.PendingProjection;
                    map.HasPublished = true;
                    _u[i] = map.Projection.U; _v[i] = map.Projection.V;
                    _axes[i] = new Vector4(map.Projection.Axis.x, map.Projection.Axis.y, map.Projection.Axis.z, map.Projection.Bias);
                }
                Shader.SetGlobalTexture(RainExposureId, _maps[0].Published);
                Shader.SetGlobalTexture(SnowExposureId, _maps[1].Published);
                Shader.SetGlobalVectorArray(ExposureUId, _u);
                Shader.SetGlobalVectorArray(ExposureVId, _v);
                Shader.SetGlobalVectorArray(ExposureAxisId, _axes);
                Shader.SetGlobalVector(ExposureSizeId, new Vector4(1f / _profile.ExposureResolution, _profile.ExposureResolution, 0, 0));
                Shader.SetGlobalFloat(ExposureReadyId, 1f);
                Ready = true; PublishedGeneration++; _pending = false;
            }
            if (registry.Pending != 0 || registry.Version == _capturedVersion || Time.unscaledTime < _nextCapture) return;
            if (!registry.TryGetCasterBounds(out Bounds bounds)) bounds = new Bounds(Vector3.zero, Vector3.one * 10f);
            try { Capture(registry, bounds); }
            catch (Exception error) { Failure = "Scene exposure capture failed: " + error.Message; return; }
            _capturedVersion = registry.Version;
            _nextCapture = Time.unscaledTime + _profile.ExposureInterval;
        }

        private void Capture(SurfaceWeatherSceneRegistry registry, Bounds bounds)
        {
            RenderTexture previous = RenderTexture.active;
            CommandBuffer command = _command;
            command.Clear();
            for (int i = 0; i < _maps.Length; i++)
            {
                Map map = _maps[i];
                map.PendingProjection = new SurfaceWeatherProjection(bounds, i == 0 ? _profile.RainSkyDirection : Vector3.up,
                    _profile.ExposureResolution, _profile.SurfaceBias);
                SurfaceWeatherProjection p = map.PendingProjection;
                command.SetRenderTarget(map.Staging);
                command.SetViewport(new Rect(0, 0, _profile.ExposureResolution, _profile.ExposureResolution));
                command.ClearRenderTarget(true, true, new Color(-1000000f, 0, 0, 0), 1f);
                command.SetGlobalVector(CaptureUId, p.U); command.SetGlobalVector(CaptureVId, p.V);
                command.SetGlobalVector(CaptureAxisId, p.Depth);
                command.SetGlobalVector(CaptureParamsId, new Vector4(p.DepthSpan, SystemInfo.graphicsUVStartsAtTop ? -1f : 1f, 0, 0));
                foreach (SurfaceWeatherSceneRegistry.Entry entry in registry.Entries)
                {
                    if (!entry.Active || !entry.Casts || entry.Mesh == null) continue;
                    // A static-batched MeshFilter refers to the whole combined mesh, while
                    // its Renderer still owns only its material slots and batch slice.
                    int slots = entry.Renderer != null ? entry.Before.Length : entry.Mesh.subMeshCount;
                    for (int sub = 0; sub < slots; sub++)
                    {
                        Material source = entry.Before != null && entry.Before.Length > 0 ? entry.Before[Mathf.Min(sub, entry.Before.Length - 1)] : null;
                        if (entry.Terrain == null && !_profile.CanOcclude(source)) continue;
                        _sourceProperties.Clear();
                        if (entry.Renderer != null)
                        {
                            entry.Renderer.GetPropertyBlock(_sourceProperties, sub);
                            if (_sourceProperties.isEmpty) entry.Renderer.GetPropertyBlock(_sourceProperties);
                        }
                        bool sourceHasBaseMap = source != null && source.HasProperty(BaseMapId);
                        Texture texture = _sourceProperties.HasTexture(BaseMapId)
                            ? _sourceProperties.GetTexture(BaseMapId)
                            : sourceHasBaseMap ? source.GetTexture(BaseMapId) : null;
                        bool clip = source != null && (source.IsKeywordEnabled("_ALPHATEST_ON")
                            || source.HasProperty(AlphaClipId) && source.GetFloat(AlphaClipId) > .5f);
                        bool softCutout = source != null && source.renderQueue > 2500 && texture != null;
                        command.SetGlobalTexture(CaptureBaseMapId, texture != null ? texture : Texture2D.whiteTexture);
                        Vector2 scale = sourceHasBaseMap ? source.GetTextureScale(BaseMapId) : Vector2.one;
                        Vector2 offset = sourceHasBaseMap ? source.GetTextureOffset(BaseMapId) : Vector2.zero;
                        Vector4 st = _sourceProperties.HasVector(BaseMapSTId)
                            ? _sourceProperties.GetVector(BaseMapSTId) : new Vector4(scale.x, scale.y, offset.x, offset.y);
                        command.SetGlobalVector(CaptureBaseSTId, st);
                        command.SetGlobalFloat(CaptureAlphaClipId, clip || softCutout ? 1f : 0f);
                        command.SetGlobalFloat(CaptureCutoffId, softCutout && !clip ? .05f
                            : _sourceProperties.HasFloat(CutoffId) ? _sourceProperties.GetFloat(CutoffId)
                            : source != null && source.HasProperty(CutoffId) ? source.GetFloat(CutoffId) : .5f);
                        if (entry.Renderer != null) command.DrawRenderer(entry.Renderer, _capture, sub, 0);
                        else command.DrawMesh(entry.Mesh, entry.Matrix, _capture, sub, 0);
                    }
                }
            }
            if (previous != null) command.SetRenderTarget(previous);
            else command.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            command.SetViewport(new Rect(0, 0, Screen.width, Screen.height));
            Graphics.ExecuteCommandBuffer(command);
            RenderTexture.active = previous;
            for (int i = 0; i < _maps.Length; i++)
            {
                Map map = _maps[i];
                map.Copied = false;
                map.Request = AsyncGPUReadback.Request(map.Staging, 0, TextureFormat.RFloat, map.ReceiveCallback);
                map.HasRequest = true;
            }
            _pending = true;
        }

        private void Receive(Map map, AsyncGPUReadbackRequest request)
        {
            map.HasRequest = false;
            if (_disposed) return;
            if (request.hasError) { Failure = "Scene exposure readback failed; no CPU/GPU generation was published."; return; }
            // A completed readback is only valid for its serviced frame. The two maps
            // may finish on different frames, so copy each in its own completion callback.
            try { request.GetData<float>().CopyTo(map.StagingPixels); map.Copied = true; }
            catch (Exception error) { Failure = "Scene exposure data reception failed: " + error.Message; }
        }

        public float Sample(Vector3 point, bool snow)
        {
            Map map = _maps[snow ? 1 : 0];
            return map.HasPublished ? SurfaceWeatherExposureFrame.Sample(in map.Projection, map.PublishedPixels, point) : 1f;
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (Map map in _maps)
            {
                if (map.HasRequest && !map.Request.done) map.Request.WaitForCompletion();
                if (map.Published != null) { map.Published.Release(); SurfaceWeatherMaterialCache.DestroyOwned(map.Published); }
                if (map.Staging != null) { map.Staging.Release(); SurfaceWeatherMaterialCache.DestroyOwned(map.Staging); }
            }
            _command?.Dispose();
            _command = null;
            SurfaceWeatherMaterialCache.DestroyOwned(_capture);
            Shader.SetGlobalFloat(ExposureReadyId, 0f);
            Shader.SetGlobalTexture(RainExposureId, null);
            Shader.SetGlobalTexture(SnowExposureId, null);
        }
    }
}
