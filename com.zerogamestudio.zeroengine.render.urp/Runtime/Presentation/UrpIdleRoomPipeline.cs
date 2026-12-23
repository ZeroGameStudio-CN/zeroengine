using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Declarative gate rule for a ScriptableRendererFeature during stationary/idle/wallpaper sessions.
    /// Games register project-specific features once; built-in rules automatically handle universal URP features.
    /// </summary>
    public sealed class UrpFeatureGateRule
    {
        public UrpFeatureGateRule(
            string name,
            Func<ScriptableRendererFeature, bool> matches,
            Func<GameObject, ScriptableRendererFeature, bool> shouldKeepActive,
            Action<GameObject, ScriptableRendererFeature> onKeptActive = null,
            Action onRestore = null)
        {
            Name = name ?? string.Empty;
            Matches = matches ?? throw new ArgumentNullException(nameof(matches));
            ShouldKeepActive = shouldKeepActive ?? ((_, _) => true);
            OnKeptActive = onKeptActive;
            OnRestore = onRestore;
        }

        public string Name { get; }
        public Func<ScriptableRendererFeature, bool> Matches { get; }
        public Func<GameObject, ScriptableRendererFeature, bool> ShouldKeepActive { get; }
        public Action<GameObject, ScriptableRendererFeature> OnKeptActive { get; }
        public Action OnRestore { get; }
    }

    /// <summary>
    /// Generic, zero-config URP optimization pipeline for any stationary/idle/wallpaper room prefab.
    /// Simply attach any new room GameObject: it automatically scans exact Depth/Opaque demand,
    /// gates unused RendererFeatures (via built-in + game-registered rules), disables Depth/Opaque/Post/Shadows/MSAA
    /// on offscreen auxiliary reflection cameras, paces auxiliary cameras at half rate when stationary,
    /// statically batches eligible readable non-animated meshes, pauses/resumes Particles &amp; Animators when hidden,
    /// and optionally manages FixedCameraStaticBackdropSession.
    /// Optional UrpIdleRoomHint on the prefab overrides defaults with zero C# changes.
    /// </summary>
    public sealed class UrpIdleRoomPipeline : IDisposable
    {
        private static readonly string[] DefaultAnimatedShaderTokens =
        {
            "Water", "Grass", "Wind", "Sand", "Scroll", "Flutter", "Glitch", "GodRay",
            "SkyStar", "Seaweed", "Vegitation", "Vegetation", "Cloud", "Particle", "Spine"
        };

        private readonly UrpRenderScaleScope _renderScaleScope = new();
        private readonly UrpCameraOptimizationScope _cameraOptScope = new();
        private readonly UrpRendererFeatureGateScope _featureGateScope = new();
        private readonly List<UrpFeatureGateRule> _customRules = new();
        private readonly List<Camera> _roomCameras = new(4);
        private readonly List<Camera> _auxCameras = new(2);
        private readonly List<Volume> _extraVolumeScratch = new(4);
        private readonly List<ParticleSystem> _pausedParticles = new(32);
        private readonly List<Animator> _pausedAnimators = new(32);
        private readonly List<string> _animatedTokens = new(DefaultAnimatedShaderTokens.Length + 4);

        private FixedCameraStaticBackdropSession _staticBackdrop;
        private GameObject _activeRoot;
        private Camera _primaryCamera;
        private UrpIdleRoomHint _activeHint;
        private bool _isTransitioning;
        private bool _disposed;
        private int _auxPacingCounter;

        public UrpIdleRoomPipeline()
        {
            _animatedTokens.AddRange(DefaultAnimatedShaderTokens);
        }

        public bool EnableStaticBackdropCache { get; set; } = true;
        public bool EnableAuxiliaryCameraHalfRatePacing { get; set; } = true;
        public bool EnableRuntimeStaticBatching { get; set; } = true;
        public Func<Material, bool> ExtraDepthMaterialCheck { get; set; }
        public Func<Material, bool> ExtraOpaqueMaterialCheck { get; set; }
        public Action<GameObject, List<Volume>> ExtraVolumeCollector { get; set; }
        public Func<GameObject, bool> AdditionalDepthDemandCheck { get; set; }
        public Func<GameObject, bool> DisableBackdropSkyboxCheck { get; set; }
        public Func<int, int, bool> AllowStaticBackdropByBudget { get; set; }

        public GameObject ActiveRoot => _activeRoot;
        public Camera PrimaryCamera => _primaryCamera;
        public UrpIdleRoomHint ActiveRoomHint => _activeHint;
        public IReadOnlyList<Camera> RoomCameras => _roomCameras;
        public IReadOnlyList<Camera> AuxiliaryCameras => _auxCameras;
        public UrpSceneRenderDemand LastSceneDemand { get; private set; }
        public StaticBackdropDiagnostics LastBackdropDiagnostics =>
            _staticBackdrop != null ? _staticBackdrop.GetDiagnostics() : default;
        public float AppliedRenderScale { get; private set; } = 1.0f;

        public void RegisterFeatureGateRule(UrpFeatureGateRule rule)
        {
            if (rule != null)
                _customRules.Add(rule);
        }

        public void ClearCustomFeatureGateRules() => _customRules.Clear();

        public float ApplyRenderScale(float scale)
        {
            AppliedRenderScale = _renderScaleScope.Apply(scale);
            return AppliedRenderScale;
        }

        public void RestoreRenderScale()
        {
            _renderScaleScope.Restore();
            AppliedRenderScale = 1.0f;
        }

        public void SetTransitioning(bool transitioning)
        {
            if (_isTransitioning == transitioning)
                return;

            _isTransitioning = transitioning;
            if (transitioning)
            {
                RestoreAuxiliaryCameraPacingNow();
                _staticBackdrop?.InvalidateCache("Transitioning");
                RestoreFeatureGatesAndRules();
            }
            else if (_activeRoot)
            {
                ApplyFeatureGates(_activeRoot);
            }
        }

        public void AttachRoom(GameObject root, bool forceRebuildBackdrop = true)
        {
            ResumeRoomSimulation();
            RestoreAuxiliaryCameraPacingNow();
            DisposeStaticBackdrop();
            _cameraOptScope.RestoreAll();
            RestoreFeatureGatesAndRules();

            _activeRoot = root;
            _activeHint = root ? root.GetComponent<UrpIdleRoomHint>() : null;
            _roomCameras.Clear();
            _auxCameras.Clear();
            _primaryCamera = null;
            _auxPacingCounter = 0;

            RebuildAnimatedTokenList();

            if (!root)
                return;

            Camera[] cameras = root.GetComponentsInChildren<Camera>(includeInactive: true);
            for (int i = 0; i < cameras.Length; i++)
            {
                Camera cam = cameras[i];
                if (!cam) continue;
                _roomCameras.Add(cam);
                if (cam.targetTexture != null && cam.enabled)
                    _auxCameras.Add(cam);
                if (_primaryCamera == null && cam.targetTexture == null && cam.isActiveAndEnabled)
                    _primaryCamera = cam;
            }
            if (_primaryCamera == null && _roomCameras.Count > 0)
                _primaryCamera = _roomCameras[0];

            if (EnableRuntimeStaticBatching && (_activeHint == null || !_activeHint.disableRuntimeStaticBatching))
                TryStaticBatchEligibleMeshes(root, _animatedTokens);

            RefreshVisionAndFeatureGates(forceRebuildBackdrop);
        }

        public void RefreshVisionAndFeatureGates(bool forceRebuildBackdrop = true)
        {
            GameObject root = _activeRoot;
            if (!root)
                return;

            _cameraOptScope.RestoreAll();
            RestoreFeatureGatesAndRules();

            _extraVolumeScratch.Clear();
            ExtraVolumeCollector?.Invoke(root, _extraVolumeScratch);

            UrpSceneRenderDemand scanned = UrpSceneDemandScanner.ScanRoot(
                root.transform,
                extraDepthCheck: ExtraDepthMaterialCheck,
                extraOpaqueCheck: ExtraOpaqueMaterialCheck,
                extraVolumes: _extraVolumeScratch);

            bool extraDepth = (AdditionalDepthDemandCheck != null && AdditionalDepthDemandCheck(root))
                || (_activeHint != null && _activeHint.forceDepthTexture)
                || HasActiveVolumeComponentNamed(root, _extraVolumeScratch, "VolumetricClouds")
                || HasActiveVolumeComponentNamed(root, _extraVolumeScratch, "DepthOfField");
            bool extraOpaque = _activeHint != null && _activeHint.forceOpaqueTexture;

            LastSceneDemand = new UrpSceneRenderDemand(
                scanned.RequiresDepthTexture || extraDepth,
                scanned.RequiresOpaqueTexture || extraOpaque,
                scanned.ScannedRendererCount,
                scanned.ScannedVolumeCount);

            ApplyPerRoomCameraOptimizations();

            if (!_isTransitioning)
                ApplyFeatureGates(root);

            ConfigureStaticBackdropIfAllowed(forceRebuildBackdrop);
        }

        public void ConfigureStaticBackdropIfAllowed(bool forceRebuild)
        {
            if (!_activeRoot || !_primaryCamera)
            {
                DisposeStaticBackdrop();
                return;
            }

            bool roomAllows = _activeHint == null
                ? EnableStaticBackdropCache
                : _activeHint.staticBackdropMode switch
                {
                    UrpIdleBackdropMode.ForceEnable => true,
                    UrpIdleBackdropMode.Disable => false,
                    _ => EnableStaticBackdropCache
                };

            int width = _primaryCamera.pixelWidth > 0 ? _primaryCamera.pixelWidth : Screen.width;
            int height = _primaryCamera.pixelHeight > 0 ? _primaryCamera.pixelHeight : Screen.height;
            bool budgetAllows = AllowStaticBackdropByBudget == null || AllowStaticBackdropByBudget(width, height);

            if (!roomAllows || !budgetAllows)
            {
                DisposeStaticBackdrop();
                return;
            }

            if (forceRebuild || _staticBackdrop == null)
            {
                DisposeStaticBackdrop();
                bool bakeSkybox = DisableBackdropSkyboxCheck == null || !DisableBackdropSkyboxCheck(_activeRoot);
                var cfg = new FixedCameraStaticBackdropConfig(
                    minStaticRendererCount: 12,
                    minStaticTriangleEstimate: 1500,
                    positionTolerance: 0.0005f,
                    rotationToleranceDegrees: 0.01f,
                    projectionTolerance: 0.0005f,
                    settleFramesBeforeCapture: 2,
                    bakeStaticSkybox: bakeSkybox,
                    disableShadowsWhenDynamicShadowless: true,
                    includeStaticBackgroundSprites: true,
                    captureDepthForConsumers: LastSceneDemand.RequiresDepthTexture);

                _staticBackdrop = new FixedCameraStaticBackdropSession(
                    _primaryCamera,
                    _activeRoot.transform,
                    cfg,
                    allowCacheByBudget: AllowStaticBackdropByBudget);
            }
        }

        public void TickAuxCameras(bool sceneRenderSuspended)
        {
            if (_auxCameras.Count == 0 || sceneRenderSuspended)
                return;

            bool roomFullRate = _activeHint != null && _activeHint.auxiliaryCameraMode == UrpIdleAuxCameraMode.FullRate;
            bool shouldHalfRate = EnableAuxiliaryCameraHalfRatePacing && !roomFullRate && !_isTransitioning && Time.timeScale > 0.001f;
            bool enableThisFrame = !shouldHalfRate || ((_auxPacingCounter++ & 1) == 0);
            for (int i = 0; i < _auxCameras.Count; i++)
            {
                Camera aux = _auxCameras[i];
                if (aux && aux.enabled != enableThisFrame)
                    aux.enabled = enableThisFrame;
            }
        }

        public void RestoreAuxiliaryCameraPacingNow()
        {
            _auxPacingCounter = 0;
            for (int i = 0; i < _auxCameras.Count; i++)
            {
                Camera aux = _auxCameras[i];
                if (aux)
                    aux.enabled = true;
            }
        }

        public void TickLateUpdate(bool sceneRenderSuspended)
        {
            if (_isTransitioning || sceneRenderSuspended)
                return;
            _staticBackdrop?.TickLateUpdate();
        }

        public void PauseRoomSimulation()
        {
            if (!_activeRoot || _pausedParticles.Count > 0 || _pausedAnimators.Count > 0)
                return;

            ParticleSystem[] particles = _activeRoot.GetComponentsInChildren<ParticleSystem>(includeInactive: false);
            for (int i = 0; i < particles.Length; i++)
            {
                ParticleSystem ps = particles[i];
                if (ps && ps.isPlaying)
                {
                    ps.Pause(withChildren: false);
                    _pausedParticles.Add(ps);
                }
            }

            Animator[] animators = _activeRoot.GetComponentsInChildren<Animator>(includeInactive: false);
            for (int i = 0; i < animators.Length; i++)
            {
                Animator anim = animators[i];
                if (anim && anim.enabled)
                {
                    anim.enabled = false;
                    _pausedAnimators.Add(anim);
                }
            }
        }

        public void ResumeRoomSimulation()
        {
            for (int i = 0; i < _pausedParticles.Count; i++)
            {
                ParticleSystem ps = _pausedParticles[i];
                if (ps) ps.Play(withChildren: false);
            }
            _pausedParticles.Clear();

            for (int i = 0; i < _pausedAnimators.Count; i++)
            {
                Animator anim = _pausedAnimators[i];
                if (anim) anim.enabled = true;
            }
            _pausedAnimators.Clear();
        }

        public void ReapplyFeatureGatesIfNotTransitioning()
        {
            if (_activeRoot && !_isTransitioning)
                ApplyFeatureGates(_activeRoot);
        }

        public void DetachRoom()
        {
            ResumeRoomSimulation();
            RestoreAuxiliaryCameraPacingNow();
            DisposeStaticBackdrop();
            _cameraOptScope.RestoreAll();
            RestoreFeatureGatesAndRules();
            _activeRoot = null;
            _activeHint = null;
            _primaryCamera = null;
            _roomCameras.Clear();
            _auxCameras.Clear();
            _extraVolumeScratch.Clear();
        }

        public void RestoreAll()
        {
            _isTransitioning = false;
            DetachRoom();
            RestoreRenderScale();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            RestoreAll();
        }

        public void DisposeStaticBackdrop()
        {
            if (_staticBackdrop == null)
                return;
            _staticBackdrop.Dispose();
            _staticBackdrop = null;
        }

        private void ApplyPerRoomCameraOptimizations()
        {
            CameraOverrideOption depthOpt = LastSceneDemand.RequiresDepthTexture
                ? CameraOverrideOption.On
                : CameraOverrideOption.Off;
            CameraOverrideOption opaqueOpt = LastSceneDemand.RequiresOpaqueTexture
                ? CameraOverrideOption.On
                : CameraOverrideOption.Off;

            for (int i = 0; i < _roomCameras.Count; i++)
            {
                Camera cam = _roomCameras[i];
                if (!cam) continue;

                if (cam.targetTexture != null)
                {
                    _cameraOptScope.Apply(cam, new UrpCameraOptimizationOptions(
                        requiresDepthOption: CameraOverrideOption.Off,
                        requiresOpaqueOption: CameraOverrideOption.Off,
                        renderPostProcessing: false,
                        renderShadows: false,
                        antialiasing: AntialiasingMode.None,
                        allowMsaa: false));
                }
                else
                {
                    _cameraOptScope.Apply(cam, new UrpCameraOptimizationOptions(
                        requiresDepthOption: depthOpt,
                        requiresOpaqueOption: opaqueOpt));
                }
            }
        }

        private void ApplyFeatureGates(GameObject root)
        {
            UniversalRenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset
                ?? QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            if (!pipeline || !root || pipeline.rendererDataList == null)
                return;

            bool hasDecals = root.GetComponentInChildren<DecalProjector>(includeInactive: false) != null;
            bool hasHighlightGuard = HasComponentNamed(root, "CharacterHighlightGuardBinding");
            bool hasOutlineConsumer = HasComponentNamed(root, "RendererOutline") || HasShaderPassNamed(root, "OutlinePass");
            bool hasSpriteRimConsumer = HasComponentNamed(root, "SpriteRimLight") || HasComponentNamed(root, "SpriteRim");

            var rendererDataList = pipeline.rendererDataList;
            for (int r = 0; r < rendererDataList.Length; r++)
            {
                ScriptableRendererData rendererData = rendererDataList[r];
                if (!rendererData) continue;

                List<ScriptableRendererFeature> features = rendererData.rendererFeatures;
                for (int f = 0; f < features.Count; f++)
                {
                    ScriptableRendererFeature feature = features[f];
                    if (!feature) continue;

                    // Custom game-registered rules take precedence over universal defaults.
                    bool handled = false;
                    for (int i = 0; i < _customRules.Count; i++)
                    {
                        UrpFeatureGateRule rule = _customRules[i];
                        if (!rule.Matches(feature))
                            continue;

                        bool keep = rule.ShouldKeepActive(root, feature);
                        if (!keep)
                            _featureGateScope.SetFeatureActive(feature, false);
                        else
                            rule.OnKeptActive?.Invoke(root, feature);
                        handled = true;
                        break;
                    }
                    if (handled)
                        continue;

                    string typeName = feature.GetType().Name;
                    string featName = feature.name ?? string.Empty;

                    if (feature is DecalRendererFeature)
                    {
                        if (!hasDecals) _featureGateScope.SetFeatureActive(feature, false);
                    }
                    else if (typeName.IndexOf("CharacterHighlightGuard", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (!hasHighlightGuard) _featureGateScope.SetFeatureActive(feature, false);
                    }
                    else if (typeName.IndexOf("RendererOutline", StringComparison.OrdinalIgnoreCase) >= 0
                        || (typeName.IndexOf("RenderObjects", StringComparison.OrdinalIgnoreCase) >= 0
                            && featName.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        if (!hasOutlineConsumer) _featureGateScope.SetFeatureActive(feature, false);
                    }
                    else if (typeName.IndexOf("SpriteRim", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (!hasSpriteRimConsumer) _featureGateScope.SetFeatureActive(feature, false);
                    }
                    else if (typeName.IndexOf("CinematicImpact", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _featureGateScope.SetFeatureActive(feature, false);
                    }
                }
            }
        }

        private void RestoreFeatureGatesAndRules()
        {
            _featureGateScope.RestoreAll();
            for (int i = 0; i < _customRules.Count; i++)
                _customRules[i].OnRestore?.Invoke();
        }

        private void RebuildAnimatedTokenList()
        {
            _animatedTokens.Clear();
            _animatedTokens.AddRange(DefaultAnimatedShaderTokens);
            if (_activeHint?.extraAnimatedShaderTokens != null)
            {
                for (int i = 0; i < _activeHint.extraAnimatedShaderTokens.Length; i++)
                {
                    string tok = _activeHint.extraAnimatedShaderTokens[i];
                    if (!string.IsNullOrEmpty(tok))
                        _animatedTokens.Add(tok);
                }
            }
        }

        private static void TryStaticBatchEligibleMeshes(GameObject root, List<string> animatedTokens)
        {
            MeshRenderer[] renderers = root.GetComponentsInChildren<MeshRenderer>(includeInactive: false);
            if (renderers.Length < 8)
                return;

            var eligible = new List<GameObject>(renderers.Length);
            var mats = new List<Material>(4);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (!mr || !mr.enabled || mr.isPartOfStaticBatch)
                    continue;
                if (!mr.TryGetComponent(out MeshFilter mf) || !mf.sharedMesh || !mf.sharedMesh.isReadable)
                    continue;
                if (mr.GetComponentInParent<Animator>() != null || mr.GetComponentInParent<Animation>() != null)
                    continue;

                mats.Clear();
                mr.GetSharedMaterials(mats);
                bool dynamicShader = false;
                for (int m = 0; m < mats.Count; m++)
                {
                    Material mat = mats[m];
                    if (!mat || !mat.shader) { dynamicShader = true; break; }
                    string sName = mat.shader.name ?? string.Empty;
                    for (int t = 0; t < animatedTokens.Count; t++)
                    {
                        if (sName.IndexOf(animatedTokens[t], StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            dynamicShader = true;
                            break;
                        }
                    }
                    if (dynamicShader) break;
                }
                if (!dynamicShader)
                    eligible.Add(mr.gameObject);
            }

            if (eligible.Count >= 8)
                StaticBatchingUtility.Combine(eligible.ToArray(), root);
        }

        public static bool HasActiveVolumeComponentNamed(GameObject root, IReadOnlyList<Volume> extraVolumes, string typeNameToken)
        {
            if (root)
            {
                Volume[] local = root.GetComponentsInChildren<Volume>(includeInactive: false);
                for (int i = 0; i < local.Length; i++)
                {
                    if (local[i] && local[i].isActiveAndEnabled && VolumeContains(local[i], typeNameToken))
                        return true;
                }
            }

            if (extraVolumes != null)
            {
                for (int i = 0; i < extraVolumes.Count; i++)
                {
                    Volume v = extraVolumes[i];
                    if (v && v.isActiveAndEnabled && VolumeContains(v, typeNameToken))
                        return true;
                }
            }

            return false;
        }

        private static bool VolumeContains(Volume vol, string typeNameToken)
        {
            VolumeProfile profile = vol.HasInstantiatedProfile() ? vol.profile : vol.sharedProfile;
            if (!profile) return false;
            List<VolumeComponent> comps = profile.components;
            for (int i = 0; i < comps.Count; i++)
            {
                VolumeComponent c = comps[i];
                if (!c || !c.active)
                    continue;
                if (c.GetType().Name.IndexOf(typeNameToken, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (c is IPostProcessComponent pp && !pp.IsActive())
                    continue;
                return true;
            }
            return false;
        }

        public static bool HasComponentNamed(GameObject root, string typeNameToken)
        {
            Component[] comps = root.GetComponentsInChildren<Component>(includeInactive: false);
            for (int i = 0; i < comps.Length; i++)
            {
                Component c = comps[i];
                if (c && c.GetType().Name.IndexOf(typeNameToken, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public static bool HasShaderPassNamed(GameObject root, string passName)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: false);
            var mats = new List<Material>(4);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (!r || !r.enabled) continue;
                mats.Clear();
                r.GetSharedMaterials(mats);
                for (int m = 0; m < mats.Count; m++)
                {
                    Material mat = mats[m];
                    if (mat && mat.FindPass(passName) >= 0)
                        return true;
                }
            }
            return false;
        }

        public static bool HasRenderersOnLayers(GameObject root, int layerMask)
        {
            if (!root)
                return false;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: false);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r && r.enabled && ((1 << r.gameObject.layer) & layerMask) != 0)
                    return true;
            }
            return false;
        }

        public static void CollectGlobalVolumes(GameObject excludeRoot, List<Volume> target)
        {
            if (target == null)
                return;

            Volume[] allVolumes = UnityEngine.Object.FindObjectsByType<Volume>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allVolumes.Length; i++)
            {
                Volume v = allVolumes[i];
                if (!v || !v.isActiveAndEnabled || !v.isGlobal)
                    continue;
                if (excludeRoot && v.transform.IsChildOf(excludeRoot.transform))
                    continue;
                if (!target.Contains(v))
                    target.Add(v);
            }
        }

        /// <summary>
        /// Snapshots the active primary camera's render target characteristics for VRAM budget evaluation.
        /// </summary>
        public void CaptureRenderTargetBudgetInputs(
            out int width,
            out int height,
            out int msaaSamples,
            out bool hdrEnabled,
            out long extraKnownRtBytes)
        {
            Camera primary = _primaryCamera;
            width = primary && primary.pixelWidth > 0 ? primary.pixelWidth : (Screen.width > 0 ? Screen.width : 1920);
            height = primary && primary.pixelHeight > 0 ? primary.pixelHeight : (Screen.height > 0 ? Screen.height : 1080);

            UniversalRenderPipelineAsset urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset
                ?? QualitySettings.renderPipeline as UniversalRenderPipelineAsset;

            msaaSamples = urp ? Math.Max(1, urp.msaaSampleCount) : 1;
            if (primary && !primary.allowMSAA)
                msaaSamples = 1;
            hdrEnabled = urp && urp.supportsHDR && (!primary || primary.allowHDR);

            extraKnownRtBytes = 0L;
            for (int i = 0; i < _roomCameras.Count; i++)
            {
                Camera cam = _roomCameras[i];
                if (cam && cam.targetTexture)
                    extraKnownRtBytes += (long)cam.targetTexture.width * cam.targetTexture.height * 12L;
            }
        }
    }
}
