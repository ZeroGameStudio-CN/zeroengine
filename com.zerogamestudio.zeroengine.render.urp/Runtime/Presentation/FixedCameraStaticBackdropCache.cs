using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    public readonly struct FixedCameraStaticBackdropConfig
    {
        public FixedCameraStaticBackdropConfig(
            int minStaticRendererCount = 12,
            int minStaticTriangleEstimate = 1500,
            float positionTolerance = 0.0005f,
            float rotationToleranceDegrees = 0.01f,
            float projectionTolerance = 0.0005f,
            int settleFramesBeforeCapture = 2,
            bool bakeStaticSkybox = true,
            bool disableShadowsWhenDynamicShadowless = true,
            bool includeStaticBackgroundSprites = true,
            bool captureDepthForConsumers = false)
        {
            MinStaticRendererCount = minStaticRendererCount < 1 ? 1 : minStaticRendererCount;
            MinStaticTriangleEstimate = minStaticTriangleEstimate < 0 ? 0 : minStaticTriangleEstimate;
            PositionTolerance = positionTolerance < 0.00001f ? 0.00001f : positionTolerance;
            RotationToleranceDegrees = rotationToleranceDegrees < 0.001f ? 0.001f : rotationToleranceDegrees;
            ProjectionTolerance = projectionTolerance < 0.00001f ? 0.00001f : projectionTolerance;
            SettleFramesBeforeCapture = settleFramesBeforeCapture < 1 ? 1 : settleFramesBeforeCapture;
            BakeStaticSkybox = bakeStaticSkybox;
            DisableShadowsWhenDynamicShadowless = disableShadowsWhenDynamicShadowless;
            IncludeStaticBackgroundSprites = includeStaticBackgroundSprites;
            CaptureDepthForConsumers = captureDepthForConsumers;
        }

        public int MinStaticRendererCount { get; }
        public int MinStaticTriangleEstimate { get; }
        public float PositionTolerance { get; }
        public float RotationToleranceDegrees { get; }
        public float ProjectionTolerance { get; }
        public int SettleFramesBeforeCapture { get; }
        public bool BakeStaticSkybox { get; }
        public bool DisableShadowsWhenDynamicShadowless { get; }
        public bool IncludeStaticBackgroundSprites { get; }
        public bool CaptureDepthForConsumers { get; }

        public static FixedCameraStaticBackdropConfig CreateDefault() => new(
            minStaticRendererCount: 12,
            minStaticTriangleEstimate: 1500,
            positionTolerance: 0.0005f,
            rotationToleranceDegrees: 0.01f,
            projectionTolerance: 0.0005f,
            settleFramesBeforeCapture: 2,
            bakeStaticSkybox: true,
            disableShadowsWhenDynamicShadowless: true,
            includeStaticBackgroundSprites: true,
            captureDepthForConsumers: false);
    }

    public readonly struct StaticBackdropDiagnostics
    {
        public StaticBackdropDiagnostics(
            bool isCacheActive,
            bool isCaptured,
            int staticRendererCount,
            int dynamicRendererCount,
            int cachedWidth,
            int cachedHeight,
            long allocatedRtBytes,
            int captureCount,
            string bypassReason)
        {
            IsCacheActive = isCacheActive;
            IsCaptured = isCaptured;
            StaticRendererCount = staticRendererCount;
            DynamicRendererCount = dynamicRendererCount;
            CachedWidth = cachedWidth;
            CachedHeight = cachedHeight;
            AllocatedRtBytes = allocatedRtBytes;
            CaptureCount = captureCount;
            BypassReason = bypassReason ?? string.Empty;
        }

        public bool IsCacheActive { get; }
        public bool IsCaptured { get; }
        public int StaticRendererCount { get; }
        public int DynamicRendererCount { get; }
        public int CachedWidth { get; }
        public int CachedHeight { get; }
        public long AllocatedRtBytes { get; }
        public int CaptureCount { get; }
        public string BypassReason { get; }
    }

    /// <summary>
    /// Generic URP RenderGraph 100% native-resolution Color-only static backdrop cache for stationary fixed-camera scenes.
    /// Allocates ONLY a single native Color RT (zero depth RT, zero SV_Depth, zero AddUnsafePass, 100% NativeRenderPass & Hi-Z preserved).
    /// Automatically bypasses scenes that require _CameraDepthTexture for Water/Clouds/DoF (where copying depth would offset GPU gains),
    /// partitions static geometry strictly behind or disjoint from non-particle dynamic renderers (ignoring loose transparent particle bounds),
    /// bakes 100% native lighting, static shadows, static sprites, and static skybox in 1 offscreen pass without flicker,
    /// skips redundant live shadow map passes and Skybox draws when all static geometry is cached, and auto-invalidates on any change.
    /// </summary>
    public sealed class FixedCameraStaticBackdropSession : IDisposable
    {
        private const string CompositeShaderPath = "ZeroEngine/StaticBackdropComposite";
        private static readonly int SourceColorPropId = Shader.PropertyToID("_ZEStaticSourceColor");
        private static readonly int BackdropColorPropId = Shader.PropertyToID("_ZEStaticBackdropColor");

        private static readonly string[] DynamicShaderTokens =
        {
            "Water", "Grass", "Wind", "Sand", "Scroll", "Flutter", "Glitch", "GodRay",
            "SkyStar", "Seaweed", "Vegitation", "Vegetation", "Cloud", "Particle",
            "Trail", "Beam", "Wave", "Flow", "Spine", "Skeleton"
        };

        private static readonly string[] DepthReadingShaderTokens =
        {
            "Water", "Depth", "Refract", "Grab", "SoftParticle"
        };

        private readonly struct RendererScreenBounds
        {
            public RendererScreenBounds(Rect viewportRect, float minCamDepth, float maxCamDepth, Bounds worldBounds, bool readsDepth)
            {
                ViewportRect = viewportRect;
                MinCamDepth = minCamDepth;
                MaxCamDepth = maxCamDepth;
                WorldBounds = worldBounds;
                ReadsDepth = readsDepth;
            }

            public Rect ViewportRect { get; }
            public float MinCamDepth { get; }
            public float MaxCamDepth { get; }
            public Bounds WorldBounds { get; }
            public bool ReadsDepth { get; }
        }

        private readonly Camera _camera;
        private readonly Transform _sceneRoot;
        private readonly FixedCameraStaticBackdropConfig _config;
        private readonly Func<Renderer, bool> _extraDynamicPredicate;
        private readonly Func<int, int, bool> _allowCacheByBudget;

        private readonly List<Renderer> _staticBackgroundRenderers = new(256);
        private readonly List<Renderer> _staticForegroundRenderers = new(64);
        private readonly List<Renderer> _dynamicRenderers = new(128);
        private readonly List<Light> _sceneLights = new(16);
        private readonly List<Material> _materialScratch = new(4);

        private Material _compositeMaterial;
        private RTHandle _cachedColorRt;
        private GraphicsFormat _cachedColorFormat;
        private int _cachedWidth;
        private int _cachedHeight;

        private CaptureStaticBackdropPass _capturePass;
        private RestoreStaticBackdropPass _restorePass;

        private bool _isAttachedToSrp;
        private bool _isDisposed;
        private bool _isEligible;
        private bool _isCaptured;
        private bool _captureInFlight;
        private bool _staticHiddenForCurrentRender;
        private bool _anyDynamicShadowCaster;
        private bool _overrodeLiveShadows;
        private bool _prevLiveRenderShadows;
        private bool _overrodeLiveClearFlags;
        private CameraClearFlags _prevLiveClearFlags;
        private int _stationaryFrameCount;
        private int _captureCount;
        private string _bypassReason = "Initializing";

        private Vector3 _lastCamPos;
        private Quaternion _lastCamRot;
        private float _lastCamFov;
        private float _lastCamOrthoSize;
        private bool _lastCamOrtho;
        private int _lastPixelWidth;
        private int _lastPixelHeight;
        private float _lastRenderScale;
        private int _lastLightsHash;
        private bool _hasCameraSnapshot;

        public FixedCameraStaticBackdropSession(
            Camera camera,
            Transform sceneRoot,
            FixedCameraStaticBackdropConfig? config = null,
            Func<Renderer, bool> extraDynamicPredicate = null,
            Func<int, int, bool> allowCacheByBudget = null)
        {
            _camera = camera;
            _sceneRoot = sceneRoot;
            _config = config ?? FixedCameraStaticBackdropConfig.CreateDefault();
            _extraDynamicPredicate = extraDynamicPredicate;
            _allowCacheByBudget = allowCacheByBudget;

            Shader shader = Resources.Load<Shader>(CompositeShaderPath);
            if (shader != null)
            {
                _compositeMaterial = CoreUtils.CreateEngineMaterial(shader);
                _capturePass = new CaptureStaticBackdropPass(_compositeMaterial);
                _restorePass = new RestoreStaticBackdropPass(_compositeMaterial);
            }
            else
            {
                _bypassReason = "CompositeShaderMissing";
            }

            RebuildPartition();
            AttachToSrp();
        }

        public bool IsCacheActive => !_isDisposed && _isEligible && _isCaptured && _cachedColorRt != null;
        public bool IsCaptured => _isCaptured;
        public int StaticRendererCount => _staticBackgroundRenderers.Count;
        public int DynamicRendererCount => _dynamicRenderers.Count + _staticForegroundRenderers.Count;

        public StaticBackdropDiagnostics GetDiagnostics()
        {
            long bytes = 0L;
            if (_cachedColorRt != null && _cachedWidth > 0 && _cachedHeight > 0)
            {
                long bpp = GraphicsFormatUtility.GetBlockSize(_cachedColorFormat);
                if (bpp <= 0) bpp = 4;
                bytes += (long)_cachedWidth * _cachedHeight * bpp;
            }

            return new StaticBackdropDiagnostics(
                IsCacheActive,
                _isCaptured,
                _staticBackgroundRenderers.Count,
                _dynamicRenderers.Count + _staticForegroundRenderers.Count,
                _cachedWidth,
                _cachedHeight,
                bytes,
                _captureCount,
                _bypassReason);
        }

        public void RebuildPartition()
        {
            InvalidateCache("PartitionRebuilt");
            _staticBackgroundRenderers.Clear();
            _staticForegroundRenderers.Clear();
            _dynamicRenderers.Clear();
            _sceneLights.Clear();
            _anyDynamicShadowCaster = false;

            if (!_camera || !_sceneRoot || _compositeMaterial == null)
            {
                _isEligible = false;
                if (_compositeMaterial != null)
                    _bypassReason = "InvalidCameraOrRoot";
                return;
            }

            // Empirical URP/D3D11 guard: scenes requiring live _CameraDepthTexture (Water/Clouds/DoF) or live Skybox/Clouds
            // would incur a full-res depth buffer copy that offsets static-geometry savings; bypass cleanly at 0 VRAM cost.
            if (_config.CaptureDepthForConsumers || !_config.BakeStaticSkybox)
            {
                _isEligible = false;
                _bypassReason = _config.CaptureDepthForConsumers ? "DepthConsumersRequireLiveDepth" : "DynamicSkyboxBypass";
                return;
            }

            _sceneRoot.GetComponentsInChildren(includeInactive: false, _sceneLights);

            var allRenderers = new List<Renderer>(256);
            _sceneRoot.GetComponentsInChildren(includeInactive: false, allRenderers);

            var staticCandidates = new List<Renderer>(allRenderers.Count);
            var dynamicBounds = new List<RendererScreenBounds>(32);

            for (int i = 0; i < allRenderers.Count; i++)
            {
                Renderer r = allRenderers[i];
                if (!r || !r.enabled)
                    continue;

                if (IsRendererDynamic(r, out bool readsDepth))
                {
                    _dynamicRenderers.Add(r);
                    if (r.shadowCastingMode != ShadowCastingMode.Off)
                        _anyDynamicShadowCaster = true;

                    // Transparent ParticleSystemRenderers (ambient dust/embers/snow) have loose room-wide AABBs
                    // and draw with ZWrite Off on top of static geometry; do not let them block static walls/floors.
                    if (r is not ParticleSystemRenderer
                        && TryComputeScreenBounds(_camera, r.bounds, readsDepth, out RendererScreenBounds sb))
                    {
                        dynamicBounds.Add(sb);
                    }
                }
                else
                {
                    staticCandidates.Add(r);
                }
            }

            if (_anyDynamicShadowCaster && HasAnyShadowCastingLight(_sceneLights))
            {
                _isEligible = false;
                _bypassReason = "DynamicShadowCastersPresent";
                return;
            }

            bool cameraLooksDownOrLevel = _camera.transform.forward.y <= 0.15f;
            var bgEntries = new List<(Renderer renderer, RendererScreenBounds bounds)>(staticCandidates.Count);
            var fgBounds = new List<RendererScreenBounds>(staticCandidates.Count);

            for (int i = 0; i < staticCandidates.Count; i++)
            {
                Renderer r = staticCandidates[i];
                if (IsStrictlyBehindAllDynamic(r, dynamicBounds, cameraLooksDownOrLevel, out RendererScreenBounds sb))
                {
                    bgEntries.Add((r, sb));
                }
                else
                {
                    _staticForegroundRenderers.Add(r);
                    if (TryComputeScreenBounds(_camera, r.bounds, false, out RendererScreenBounds fgb))
                        fgBounds.Add(fgb);
                }
            }

                // Fixed-point occlusion closure: no live StaticForeground renderer may ever sit behind a cached
            // StaticBackground renderer (otherwise fg walls draw over bg foreground structures like overpasses/AC units!).
            // Skip ground/floor fg blockers strictly below a candidate's bounds (they cannot draw over elevated geometry).
            bool demoted;
            int safetyPasses = 0;
            do
            {
                demoted = false;
                safetyPasses++;
                for (int i = bgEntries.Count - 1; i >= 0; i--)
                {
                    var entry = bgEntries[i];
                    if (!IsBoundsStrictlyBehindAll(entry.bounds, fgBounds, cameraLooksDownOrLevel, allowBlockerBelowCandidate: true))
                    {
                        _staticForegroundRenderers.Add(entry.renderer);
                        fgBounds.Add(entry.bounds);
                        bgEntries.RemoveAt(i);
                        demoted = true;
                    }
                }
            } while (demoted && safetyPasses < 8);

            int staticTriangleEstimate = 0;
            for (int i = 0; i < bgEntries.Count; i++)
            {
                _staticBackgroundRenderers.Add(bgEntries[i].renderer);
                staticTriangleEstimate += EstimateRendererTriangles(bgEntries[i].renderer);
            }

            // Require static background to dominate the room so Color-only copy genuinely reduces GPU cost.
            if (_staticBackgroundRenderers.Count < _config.MinStaticRendererCount
                || staticTriangleEstimate < _config.MinStaticTriangleEstimate
                || _staticBackgroundRenderers.Count < _staticForegroundRenderers.Count)
            {
                _isEligible = false;
                _bypassReason = $"BelowStaticThreshold(bg={_staticBackgroundRenderers.Count},fg={_staticForegroundRenderers.Count},tris={staticTriangleEstimate})";
                return;
            }

            _isEligible = true;
            _bypassReason = "PendingCapture";
        }

        public void InvalidateCache(string reason = "Invalidated")
        {
            _isCaptured = false;
            _stationaryFrameCount = 0;
            _hasCameraSnapshot = false;
            _bypassReason = reason ?? "Invalidated";
            RestoreLiveRenderOverridesNow();
        }

        public void ReleaseCachedRenderTargets()
        {
            InvalidateCache("ReleasedRT");
            if (_cachedColorRt != null)
            {
                RTHandles.Release(_cachedColorRt);
                _cachedColorRt = null;
            }
            _cachedWidth = 0;
            _cachedHeight = 0;
        }

        public void TickLateUpdate()
        {
            if (_isDisposed || !_isEligible || !_camera || !_camera.isActiveAndEnabled || !_sceneRoot)
                return;

            int width = _camera.pixelWidth;
            int height = _camera.pixelHeight;
            if (width <= 0 || height <= 0)
                return;

            if (_allowCacheByBudget != null && !_allowCacheByBudget(width, height))
            {
                if (_cachedColorRt != null || _isCaptured)
                    ReleaseCachedRenderTargets();
                _bypassReason = "VramBudgetDisabled";
                return;
            }

            if (HasSceneOrCameraDrifted(width, height))
            {
                InvalidateCache("CameraOrLightChanged");
                CaptureCameraSnapshot(width, height);
                return;
            }

            if (_isCaptured)
                return;

            _stationaryFrameCount++;
            if (_stationaryFrameCount < _config.SettleFramesBeforeCapture)
            {
                _bypassReason = "Settling";
                return;
            }

            PerformOneShotStaticCapture(width, height);
        }

        public void Dispose()
        {
            if (_isDisposed)
                return;
            _isDisposed = true;

            DetachFromSrp();
            ReleaseCachedRenderTargets();

            CoreUtils.Destroy(_compositeMaterial);
            _compositeMaterial = null;
            _capturePass = null;
            _restorePass = null;
            _staticBackgroundRenderers.Clear();
            _staticForegroundRenderers.Clear();
            _dynamicRenderers.Clear();
            _sceneLights.Clear();
        }

        private void AttachToSrp()
        {
            if (_isAttachedToSrp) return;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            _isAttachedToSrp = true;
        }

        private void DetachFromSrp()
        {
            if (!_isAttachedToSrp) return;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            _isAttachedToSrp = false;
            RestoreLiveRenderOverridesNow();
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            if (_isDisposed || cam != _camera || !_isEligible)
                return;

            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            if (!data || data.scriptableRenderer == null)
                return;

            if (_captureInFlight)
            {
                if (_capturePass != null && _cachedColorRt != null)
                {
                    _capturePass.ConfigureTarget(_cachedColorRt);
                    data.scriptableRenderer.EnqueuePass(_capturePass);
                }
                return;
            }

            if (!_isCaptured || _cachedColorRt == null)
                return;

            int width = cam.pixelWidth;
            int height = cam.pixelHeight;
            if (width != _cachedWidth || height != _cachedHeight || HasSceneOrCameraDrifted(width, height))
            {
                InvalidateCache("LiveFrameDrift");
                return;
            }

            if (_allowCacheByBudget != null && !_allowCacheByBudget(width, height))
            {
                ReleaseCachedRenderTargets();
                _bypassReason = "VramBudgetDisabled";
                return;
            }

            // Hide cached static background ONLY for this camera's draw; restored immediately in OnEndCameraRendering.
            SetStaticBackgroundHidden(true);

            // When no dynamic object casts shadows and no static foreground needs live shadows,
            // skip all shadow map passes on live frames (100% static shadows are already baked in _cachedColorRt!).
            if (_config.DisableShadowsWhenDynamicShadowless
                && !_anyDynamicShadowCaster
                && _staticForegroundRenderers.Count == 0
                && data.renderShadows)
            {
                _prevLiveRenderShadows = data.renderShadows;
                _overrodeLiveShadows = true;
                data.renderShadows = false;
            }

            // Static skybox is already baked in _cachedColorRt; skip redundant Color clear & DrawSkybox!
            if (cam.clearFlags != CameraClearFlags.Depth)
            {
                _prevLiveClearFlags = cam.clearFlags;
                _overrodeLiveClearFlags = true;
                cam.clearFlags = CameraClearFlags.Depth;
            }

            _restorePass.ConfigureTarget(_cachedColorRt);
            data.scriptableRenderer.EnqueuePass(_restorePass);
            _bypassReason = string.Empty;
        }

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            if (cam == _camera)
                RestoreLiveRenderOverridesNow();
        }

        private void PerformOneShotStaticCapture(int width, int height)
        {
            if (!_camera || _captureInFlight)
                return;

            UniversalAdditionalCameraData data = _camera.GetUniversalAdditionalCameraData();
            if (!data)
                return;

            bool useHdr = _camera.allowHDR
                && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp
                && urp.supportsHDR;

            GraphicsFormat desiredColorFormat = useHdr
                ? (SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Render)
                    ? GraphicsFormat.B10G11R11_UFloatPack32
                    : GraphicsFormat.R16G16B16A16_SFloat)
                : SystemInfo.GetGraphicsFormat(DefaultFormat.LDR);

            if (desiredColorFormat == GraphicsFormat.None)
                desiredColorFormat = GraphicsFormat.R8G8B8A8_SRGB;

            EnsureCacheRenderTarget(width, height, desiredColorFormat);
            if (_cachedColorRt == null)
            {
                _bypassReason = "RtAllocationFailed";
                return;
            }

            bool prevPost = data.renderPostProcessing;
            AntialiasingMode prevAa = data.antialiasing;
            bool prevMsaa = _camera.allowMSAA;
            RenderTexture prevTarget = _camera.targetTexture;

            var scratchDesc = new RenderTextureDescriptor(width, height)
            {
                graphicsFormat = desiredColorFormat,
                depthBufferBits = 24,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            RenderTexture tempTarget = RenderTexture.GetTemporary(scratchDesc);

            int hideCount = _dynamicRenderers.Count + _staticForegroundRenderers.Count;
            var prevHidden = new bool[hideCount];
            for (int i = 0; i < _dynamicRenderers.Count; i++)
            {
                Renderer r = _dynamicRenderers[i];
                if (r)
                {
                    prevHidden[i] = r.forceRenderingOff;
                    r.forceRenderingOff = true;
                }
            }
            for (int i = 0; i < _staticForegroundRenderers.Count; i++)
            {
                Renderer r = _staticForegroundRenderers[i];
                if (r)
                {
                    prevHidden[_dynamicRenderers.Count + i] = r.forceRenderingOff;
                    r.forceRenderingOff = true;
                }
            }

            RestoreLiveRenderOverridesNow();
            _captureInFlight = true;
            _capturePass.DidCapture = false;

            try
            {
                _camera.targetTexture = tempTarget;
                data.renderPostProcessing = false;
                data.antialiasing = AntialiasingMode.None;
                _camera.allowMSAA = false;

                _camera.Render();

                if (_capturePass.DidCapture)
                {
                    _isCaptured = true;
                    _captureCount++;
                    _bypassReason = string.Empty;
                    CaptureCameraSnapshot(width, height);
                }
                else
                {
                    _bypassReason = "CapturePassSkipped";
                }
            }
            catch (Exception ex)
            {
                _isCaptured = false;
                _bypassReason = $"CaptureException:{ex.GetType().Name}";
                Debug.LogWarning($"[ZeroEngine.Render.Urp][StaticBackdrop] Capture failed cleanly; falling back to live render: {ex.Message}");
            }
            finally
            {
                _captureInFlight = false;
                _camera.targetTexture = prevTarget;
                RenderTexture.ReleaseTemporary(tempTarget);
                data.renderPostProcessing = prevPost;
                data.antialiasing = prevAa;
                _camera.allowMSAA = prevMsaa;

                for (int i = 0; i < _dynamicRenderers.Count; i++)
                {
                    Renderer r = _dynamicRenderers[i];
                    if (r) r.forceRenderingOff = prevHidden[i];
                }
                for (int i = 0; i < _staticForegroundRenderers.Count; i++)
                {
                    Renderer r = _staticForegroundRenderers[i];
                    if (r) r.forceRenderingOff = prevHidden[_dynamicRenderers.Count + i];
                }
            }
        }

        private void EnsureCacheRenderTarget(int width, int height, GraphicsFormat colorFormat)
        {
            if (_cachedColorRt != null
                && _cachedWidth == width && _cachedHeight == height
                && _cachedColorFormat == colorFormat)
            {
                return;
            }

            if (_cachedColorRt != null)
            {
                RTHandles.Release(_cachedColorRt);
                _cachedColorRt = null;
            }

            _cachedWidth = width;
            _cachedHeight = height;
            _cachedColorFormat = colorFormat;

            _cachedColorRt = RTHandles.Alloc(
                width,
                height,
                slices: 1,
                depthBufferBits: DepthBits.None,
                colorFormat: colorFormat,
                filterMode: FilterMode.Point,
                wrapMode: TextureWrapMode.Clamp,
                dimension: TextureDimension.Tex2D,
                enableRandomWrite: false,
                useMipMap: false,
                autoGenerateMips: false,
                msaaSamples: MSAASamples.None,
                name: "_ZEStaticBackdropColorRT");
        }

        private void SetStaticBackgroundHidden(bool hidden)
        {
            _staticHiddenForCurrentRender = hidden;
            for (int i = 0; i < _staticBackgroundRenderers.Count; i++)
            {
                Renderer r = _staticBackgroundRenderers[i];
                if (r)
                    r.forceRenderingOff = hidden;
            }
        }

        private void RestoreLiveRenderOverridesNow()
        {
            if (_staticHiddenForCurrentRender)
                SetStaticBackgroundHidden(false);

            if (_overrodeLiveShadows)
            {
                _overrodeLiveShadows = false;
                if (_camera && _camera.TryGetComponent(out UniversalAdditionalCameraData data))
                    data.renderShadows = _prevLiveRenderShadows;
            }

            if (_overrodeLiveClearFlags)
            {
                _overrodeLiveClearFlags = false;
                if (_camera)
                    _camera.clearFlags = _prevLiveClearFlags;
            }
        }

        private bool IsStrictlyBehindAllDynamic(
            Renderer candidate,
            List<RendererScreenBounds> dynamicBounds,
            bool cameraLooksDownOrLevel,
            out RendererScreenBounds candidateBounds)
        {
            if (!TryComputeScreenBounds(_camera, candidate.bounds, false, out candidateBounds))
                return false;

            if (dynamicBounds.Count == 0)
                return true;

            return IsBoundsStrictlyBehindAll(candidateBounds, dynamicBounds, cameraLooksDownOrLevel);
        }

        private static bool IsBoundsStrictlyBehindAll(
            RendererScreenBounds sb,
            List<RendererScreenBounds> blockers,
            bool cameraLooksDownOrLevel,
            bool allowBlockerBelowCandidate = false)
        {
            if (blockers.Count == 0)
                return true;

            const float viewportPad = 0.015f;
            Rect expandedStatic = new Rect(
                sb.ViewportRect.xMin - viewportPad,
                sb.ViewportRect.yMin - viewportPad,
                sb.ViewportRect.width + viewportPad * 2f,
                sb.ViewportRect.height + viewportPad * 2f);

            for (int i = 0; i < blockers.Count; i++)
            {
                RendererScreenBounds dyn = blockers[i];
                if (!expandedStatic.Overlaps(dyn.ViewportRect))
                    continue;

                if (sb.MinCamDepth >= dyn.MaxCamDepth - 0.05f)
                    continue;

                // Allow supporting ground/floor strictly beneath standing sprites/characters
                // (never applied against depth-reading water/refraction surfaces).
                if (!dyn.ReadsDepth && cameraLooksDownOrLevel
                    && sb.WorldBounds.max.y <= dyn.WorldBounds.min.y + 0.35f)
                {
                    continue;
                }

                // For static-foreground blockers, a flat floor strictly below an elevated background prop cannot overwrite it.
                if (allowBlockerBelowCandidate && !dyn.ReadsDepth
                    && dyn.WorldBounds.max.y <= sb.WorldBounds.min.y + 0.05f)
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        private static bool TryComputeScreenBounds(Camera cam, Bounds worldBounds, bool readsDepth, out RendererScreenBounds result)
        {
            Vector3 c = worldBounds.center;
            Vector3 e = worldBounds.extents;
            Matrix4x4 w2c = cam.worldToCameraMatrix;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minDepth = float.MaxValue, maxDepth = float.MinValue;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 pt = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                        float depth = -w2c.MultiplyPoint3x4(pt).z;
                        if (depth < minDepth) minDepth = depth;
                        if (depth > maxDepth) maxDepth = depth;

                        Vector3 vp = cam.WorldToViewportPoint(pt);
                        if (vp.x < minX) minX = vp.x;
                        if (vp.x > maxX) maxX = vp.x;
                        if (vp.y < minY) minY = vp.y;
                        if (vp.y > maxY) maxY = vp.y;
                    }
                }
            }

            if (maxDepth <= 0.01f)
            {
                result = default;
                return false;
            }

            result = new RendererScreenBounds(
                Rect.MinMaxRect(minX, minY, maxX, maxY),
                minDepth,
                maxDepth,
                worldBounds,
                readsDepth);
            return true;
        }

        private bool HasSceneOrCameraDrifted(int width, int height)
        {
            if (!_hasCameraSnapshot)
                return true;

            Transform t = _camera.transform;
            if ((t.position - _lastCamPos).sqrMagnitude > _config.PositionTolerance * _config.PositionTolerance)
                return true;
            if (Quaternion.Angle(t.rotation, _lastCamRot) > _config.RotationToleranceDegrees)
                return true;
            if (_camera.orthographic != _lastCamOrtho)
                return true;
            if (_camera.orthographic
                ? Mathf.Abs(_camera.orthographicSize - _lastCamOrthoSize) > _config.ProjectionTolerance
                : Mathf.Abs(_camera.fieldOfView - _lastCamFov) > _config.ProjectionTolerance)
                return true;
            if (width != _lastPixelWidth || height != _lastPixelHeight)
                return true;

            float scale = GetCurrentRenderScale();
            if (Mathf.Abs(scale - _lastRenderScale) > 0.001f)
                return true;

            if (ComputeLightsHash() != _lastLightsHash)
                return true;

            return false;
        }

        private void CaptureCameraSnapshot(int width, int height)
        {
            Transform t = _camera.transform;
            _lastCamPos = t.position;
            _lastCamRot = t.rotation;
            _lastCamOrtho = _camera.orthographic;
            _lastCamFov = _camera.fieldOfView;
            _lastCamOrthoSize = _camera.orthographicSize;
            _lastPixelWidth = width;
            _lastPixelHeight = height;
            _lastRenderScale = GetCurrentRenderScale();
            _lastLightsHash = ComputeLightsHash();
            _hasCameraSnapshot = true;
        }

        private int ComputeLightsHash()
        {
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < _sceneLights.Count; i++)
                {
                    Light l = _sceneLights[i];
                    if (!l) continue;
                    hash = hash * 31 + (l.isActiveAndEnabled ? 1 : 0);
                    hash = hash * 31 + Mathf.RoundToInt(l.intensity * 100f);
                    hash = hash * 31 + Mathf.RoundToInt(l.range * 10f);
                    hash = hash * 31 + l.color.GetHashCode();
                    hash = hash * 31 + l.transform.position.GetHashCode();
                    hash = hash * 31 + l.transform.rotation.GetHashCode();
                }
                return hash;
            }
        }

        private static float GetCurrentRenderScale()
        {
            UniversalRenderPipelineAsset urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset
                ?? QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            return urp ? urp.renderScale : 1f;
        }

        private bool IsRendererDynamic(Renderer r, out bool readsDepth)
        {
            readsDepth = false;

            if (r is SkinnedMeshRenderer || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer)
                return true;

            if (r is not MeshRenderer && r is not SpriteRenderer)
                return true;

            if (r is SpriteRenderer && !_config.IncludeStaticBackgroundSprites)
                return true;

            if (_extraDynamicPredicate != null && _extraDynamicPredicate(r))
                return true;

            if (HasDynamicAncestorComponent(r.transform, _sceneRoot))
                return true;

            _materialScratch.Clear();
            r.GetSharedMaterials(_materialScratch);
            if (_materialScratch.Count == 0)
                return true;

            bool isDynamic = false;
            for (int i = 0; i < _materialScratch.Count; i++)
            {
                Material mat = _materialScratch[i];
                if (!mat || !mat.shader)
                {
                    isDynamic = true;
                    continue;
                }

                string shaderName = mat.shader.name ?? string.Empty;
                for (int d = 0; d < DepthReadingShaderTokens.Length; d++)
                {
                    if (shaderName.IndexOf(DepthReadingShaderTokens[d], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        readsDepth = true;
                        break;
                    }
                }

                for (int t = 0; t < DynamicShaderTokens.Length; t++)
                {
                    if (shaderName.IndexOf(DynamicShaderTokens[t], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isDynamic = true;
                        break;
                    }
                }
            }

            return isDynamic;
        }

        private static bool HasDynamicAncestorComponent(Transform t, Transform stopRoot)
        {
            Transform cur = t;
            while (cur != null)
            {
                if (cur.GetComponent<Animator>() != null || cur.GetComponent<Animation>() != null)
                    return true;

                Component[] comps = cur.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    Component c = comps[i];
                    if (!c) continue;
                    string typeName = c.GetType().Name;
                    if (typeName.IndexOf("Skeleton", StringComparison.OrdinalIgnoreCase) >= 0
                        || typeName.IndexOf("Animator", StringComparison.OrdinalIgnoreCase) >= 0
                        || typeName.IndexOf("DOTween", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }

                if (cur == stopRoot)
                    break;
                cur = cur.parent;
            }
            return false;
        }

        private static int EstimateRendererTriangles(Renderer r)
        {
            if (r is MeshRenderer && r.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
            {
                int indices = 0;
                Mesh mesh = mf.sharedMesh;
                for (int s = 0; s < mesh.subMeshCount; s++)
                    indices += (int)mesh.GetIndexCount(s);
                return indices / 3;
            }
            return 2;
        }

        private static bool HasAnyShadowCastingLight(List<Light> lights)
        {
            if (QualitySettings.shadows == UnityEngine.ShadowQuality.Disable)
                return false;

            for (int i = 0; i < lights.Count; i++)
            {
                Light l = lights[i];
                if (l && l.isActiveAndEnabled && l.shadows != LightShadows.None)
                    return true;
            }
            return false;
        }

        private sealed class CaptureStaticBackdropPass : ScriptableRenderPass
        {
            private readonly Material _material;
            private RTHandle _dstColor;

            public bool DidCapture { get; set; }

            public CaptureStaticBackdropPass(Material material)
            {
                _material = material;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public void ConfigureTarget(RTHandle dstColor) => _dstColor = dstColor;

            private sealed class ColorCopyPassData
            {
                public TextureHandle SourceColor;
                public Material Material;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (_material == null || _dstColor == null)
                    return;

                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                TextureHandle srcColor = resources.activeColorTexture;
                if (!srcColor.IsValid() || resources.isActiveTargetBackBuffer)
                    return;

                TextureHandle importedColor = renderGraph.ImportTexture(_dstColor);

                // Always use explicit UseTexture + LOAD_TEXTURE2D_X raster pass (AllowPassCulling=false):
                // avoids RenderGraph AddCopyPass subpass input-attachment culling on imported external RTHandles.
                using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<ColorCopyPassData>(
                    "ZE Static Backdrop Capture Color", out ColorCopyPassData passData))
                {
                    passData.SourceColor = srcColor;
                    passData.Material = _material;
                    builder.UseTexture(srcColor, AccessFlags.Read);
                    builder.SetRenderAttachment(importedColor, 0, AccessFlags.Write);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (ColorCopyPassData data, RasterGraphContext ctx) =>
                    {
                        RTHandle srcHandle = data.SourceColor;
                        MaterialPropertyBlock mpb = ctx.renderGraphPool.GetTempMaterialPropertyBlock();
                        mpb.SetTexture(SourceColorPropId, srcHandle);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, data.Material, 0, MeshTopology.Triangles, 3, 1, mpb);
                    });
                }

                DidCapture = true;
            }
        }

        private sealed class RestoreStaticBackdropPass : ScriptableRenderPass
        {
            private readonly Material _material;
            private RTHandle _srcColor;

            public RestoreStaticBackdropPass(Material material)
            {
                _material = material;
                renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;
                requiresIntermediateTexture = true;
            }

            public void ConfigureTarget(RTHandle srcColor) => _srcColor = srcColor;

            private sealed class RestoreColorPassData
            {
                public TextureHandle CachedColor;
                public Material Material;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (_material == null || _srcColor == null)
                    return;

                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                TextureHandle activeColor = resources.activeColorTexture;
                if (!activeColor.IsValid() || resources.isActiveTargetBackBuffer)
                    return;

                TextureHandle importedColor = renderGraph.ImportTexture(_srcColor);

                // Pure Color-only NativeRenderPass-compatible raster restore (Pass 4: ZWrite Off, NO SV_Depth, AllowPassCulling=false).
                using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<RestoreColorPassData>(
                    "ZE Static Backdrop Restore Color", out RestoreColorPassData passData))
                {
                    passData.CachedColor = importedColor;
                    passData.Material = _material;
                    builder.UseTexture(importedColor, AccessFlags.Read);
                    builder.SetRenderAttachment(activeColor, 0, AccessFlags.Write);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (RestoreColorPassData data, RasterGraphContext ctx) =>
                    {
                        RTHandle colorHandle = data.CachedColor;
                        MaterialPropertyBlock mpb = ctx.renderGraphPool.GetTempMaterialPropertyBlock();
                        mpb.SetTexture(BackdropColorPropId, colorHandle);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, data.Material, 4, MeshTopology.Triangles, 3, 1, mpb);
                    });
                }
            }
        }
    }
}
