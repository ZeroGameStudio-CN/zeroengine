using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render.Weather;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// Pairs a visible cutaway shell <see cref="Renderer"/> with its permanent shadow-only proxy
    /// and declares whether it responds to the optional secondary visibility channel (e.g., camera occlusion).
    /// </summary>
    public readonly struct CutawayRendererPair
    {
        public Renderer VisibleRenderer { get; }
        public Renderer ShadowProxyRenderer { get; }
        public bool RespondsToSecondaryChannel { get; }

        public CutawayRendererPair(
            Renderer visibleRenderer,
            Renderer shadowProxyRenderer,
            bool respondsToSecondaryChannel = true)
        {
            VisibleRenderer = visibleRenderer;
            ShadowProxyRenderer = shadowProxyRenderer;
            RespondsToSecondaryChannel = respondsToSecondaryChannel;
        }
    }

    /// <summary>
    /// Configuration passed to <see cref="CutawayRendererPipeline.Initialize"/>.
    /// </summary>
    public readonly struct CutawayPipelineOptions
    {
        public CutawayShaderProfile ShaderProfile { get; }
        public Shader ShellShader { get; }
        public bool PreserveDepthDuringFade { get; }
        public uint ShellRenderingLayerMask { get; }
        public int ForegroundStencilBit { get; }
        public CutawayRenderRegistry Registry { get; }
        public string MaterialNameSuffix { get; }

        public CutawayPipelineOptions(
            CutawayShaderProfile shaderProfile,
            Shader shellShader,
            bool preserveDepthDuringFade,
            uint shellRenderingLayerMask = 1u << 31,
            int foregroundStencilBit = 2,
            CutawayRenderRegistry registry = null,
            string materialNameSuffix = " [Cutaway Runtime]")
        {
            ShaderProfile = shaderProfile ?? throw new ArgumentNullException(nameof(shaderProfile));
            ShellShader = shellShader;
            PreserveDepthDuringFade = preserveDepthDuringFade;
            ShellRenderingLayerMask = shellRenderingLayerMask;
            ForegroundStencilBit = foregroundStencilBit;
            Registry = registry;
            MaterialNameSuffix = materialNameSuffix;
        }
    }

    /// <summary>
    /// Reusable, project-agnostic URP cutaway renderer pipeline. Manages original opaque material validation,
    /// deduplicated runtime fade material creation, dual-channel <see cref="CutawayTransitionKernel"/> animation,
    /// <see cref="MaterialPropertyBlock"/> visibility updates, stencil read-mask toggling,
    /// <see cref="SurfaceWeatherMaterialSources"/> interop, and zero-residue state restoration on <see cref="Dispose"/>.
    /// </summary>
    public sealed class CutawayRendererPipeline : IDisposable
    {
        private readonly List<RendererState> _rendererStates = new();
        private readonly Dictionary<Material, Material> _transparentByOpaque = new();
        private readonly CutawayTransitionKernel _primaryKernel = new();
        private readonly CutawayTransitionKernel _secondaryKernel = new();

        private CutawayPipelineOptions _options;
        private float _lastAppliedPrimaryVisibility = float.NaN;
        private float _lastAppliedSecondaryVisibility = float.NaN;
        private bool _initialized;
        private bool _disposing;
        private bool _registeredAsTransitioning;
        private bool _registeredForDepthPreservingDraws;

        public bool IsInitialized => _initialized;
        public bool PreserveDepthDuringFade => _initialized && _options.PreserveDepthDuringFade;
        public float CurrentPrimaryVisibility => _primaryKernel.CurrentVisibility;
        public float CurrentSecondaryVisibility => _secondaryKernel.CurrentVisibility;
        public float CurrentVisibility => _primaryKernel.CurrentVisibility * _secondaryKernel.CurrentVisibility;
        public bool IsTransitioning => _primaryKernel.IsTransitioning || _secondaryKernel.IsTransitioning;
        public int StableMaterialInstanceCount => _transparentByOpaque.Count;
        public int BoundRendererCount => _rendererStates.Count;

        public bool RequiresForegroundOcclusionProtection =>
            _initialized
            && _options.PreserveDepthDuringFade
            && (IsTransitioning || (_primaryKernel.CurrentVisibility > 0f && _secondaryKernel.CurrentVisibility < 1f));

        public bool IsActiveDepthPreservingCutawayTransition =>
            _initialized
            && _options.PreserveDepthDuringFade
            && _primaryKernel.IsTransitioning
            && _primaryKernel.TargetVisibility < _primaryKernel.CurrentVisibility;

        /// <summary>
        /// Validates that every visible renderer and shadow proxy pair shares valid, matching original
        /// opaque materials (resolving borrowed surface-weather wrappers transparently).
        /// </summary>
        public static bool ValidateOriginalMaterialPairs(
            IReadOnlyList<CutawayRendererPair> pairs,
            CutawayShaderProfile shaderProfile,
            out string error)
        {
            if (shaderProfile == null) throw new ArgumentNullException(nameof(shaderProfile));
            if (pairs == null || pairs.Count == 0)
                return Fail("Cutaway rendering requires at least one explicit visible/shadow-proxy renderer pair.", out error);

            for (int i = 0; i < pairs.Count; i++)
            {
                CutawayRendererPair pair = pairs[i];
                if (pair.VisibleRenderer == null || pair.ShadowProxyRenderer == null)
                    return Fail("Cutaway renderer pairs must contain non-null visible and shadow-proxy renderers.", out error);

                Material[] visibleMaterials = pair.VisibleRenderer.sharedMaterials;
                Material[] proxyMaterials = pair.ShadowProxyRenderer.sharedMaterials;
                if (visibleMaterials.Length == 0 || proxyMaterials.Length != visibleMaterials.Length)
                    return Fail("A permanent shadow proxy must preserve every original opaque material slot.", out error);

                for (int m = 0; m < visibleMaterials.Length; m++)
                {
                    Material opaque = SurfaceWeatherMaterialSources.Resolve(visibleMaterials[m]);
                    if (!CutawayShaderContract.ValidateOriginalOpaqueMaterial(opaque, shaderProfile, out error))
                        return false;
                    if (!ReferenceEquals(opaque, SurfaceWeatherMaterialSources.Resolve(proxyMaterials[m])))
                        return Fail("A permanent shadow proxy must use the same original opaque material in every slot.", out error);
                }
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Validates live initialized renderer state against the expected pairs and shader profile.
        /// </summary>
        public bool ValidateInitializedState(
            IReadOnlyList<CutawayRendererPair> pairs,
            CutawayShaderProfile shaderProfile,
            out string error)
        {
            if (shaderProfile == null) throw new ArgumentNullException(nameof(shaderProfile));
            if (pairs == null || _rendererStates.Count != pairs.Count)
                return Fail("The initialized cutaway renderer set no longer matches its authoring binding.", out error);

            for (int i = 0; i < _rendererStates.Count; i++)
            {
                RendererState state = _rendererStates[i];
                CutawayRendererPair pair = pairs[i];
                if (state.VisibleRenderer == null || state.ProxyRenderer == null
                    || pair.VisibleRenderer == null || pair.ShadowProxyRenderer == null
                    || !ReferenceEquals(state.VisibleRenderer, pair.VisibleRenderer)
                    || !ReferenceEquals(state.ProxyRenderer, pair.ShadowProxyRenderer))
                {
                    return Fail("The initialized cutaway renderer pair no longer matches its binding.", out error);
                }

                Material[] currentVisible = state.VisibleRenderer.sharedMaterials;
                Material[] currentProxy = state.ProxyRenderer.sharedMaterials;
                if (currentVisible.Length != state.OriginalOpaqueMaterials.Length
                    || currentProxy.Length != state.OriginalOpaqueMaterials.Length
                    || state.OriginalProxyMaterials.Length != state.OriginalOpaqueMaterials.Length)
                {
                    return Fail("An initialized cutaway renderer changed its stable material slot layout.", out error);
                }

                for (int m = 0; m < state.OriginalOpaqueMaterials.Length; m++)
                {
                    Material originalOpaque = state.OriginalOpaqueMaterials[m];
                    if (!CutawayShaderContract.ValidateOriginalOpaqueMaterial(originalOpaque, shaderProfile, out error))
                        return false;
                    if (!_transparentByOpaque.TryGetValue(originalOpaque, out Material stableTransparent)
                        || stableTransparent == null
                        || !ReferenceEquals(
                            SurfaceWeatherMaterialSources.Resolve(currentVisible[m]),
                            state.UsesOriginalOpaqueMaterials ? originalOpaque : stableTransparent))
                    {
                        return Fail("A visible shell slot no longer uses its owned opaque or cached fade material.", out error);
                    }

                    if (!ReferenceEquals(originalOpaque, state.OriginalProxyMaterials[m])
                        || !ReferenceEquals(originalOpaque, SurfaceWeatherMaterialSources.Resolve(currentProxy[m])))
                    {
                        return Fail("A permanent shadow proxy changed its cached original opaque material.", out error);
                    }
                }

                if (state.VisibleRenderer.shadowCastingMode != ShadowCastingMode.Off)
                    return Fail("A visible cutaway shell must not cast shadows.", out error);
                if (!state.ProxyRenderer.enabled || state.ProxyRenderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    return Fail("A permanent shadow proxy must remain enabled and ShadowsOnly.", out error);
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Validates and binds all renderer pairs, creates deduplicated fade materials, applies the stable
        /// transparent pipeline, and sets initial dual-channel visibility. Rolls back cleanly on any error.
        /// </summary>
        public void Initialize(
            IReadOnlyList<CutawayRendererPair> pairs,
            CutawayPipelineOptions options,
            float initialPrimaryVisibility = 1f,
            float initialSecondaryVisibility = 1f)
        {
            if (_initialized) return;
            if (options.ShaderProfile == null)
                throw new ArgumentException("CutawayPipelineOptions requires a valid ShaderProfile.", nameof(options));
            if (!CutawayShaderContract.ValidateShellShader(options.ShellShader, options.ShaderProfile, options.PreserveDepthDuringFade, out string error))
                throw new InvalidOperationException(error);
            if (!ValidateOriginalMaterialPairs(pairs, options.ShaderProfile, out error))
                throw new InvalidOperationException(error);

            _options = options;
            try
            {
                CacheOriginalState(pairs);
                CreateStableTransparentMaterials();
                ApplyStableTransparentPipeline();
                if (!ValidateInitializedState(pairs, options.ShaderProfile, out error))
                    throw new InvalidOperationException(error);

                _initialized = true;
                SetDepthPreservingDrawRegistration(true);
                ResetVisibility(initialPrimaryVisibility, initialSecondaryVisibility);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// Returns <c>true</c> while every bound visible renderer and shadow proxy remains alive.
        /// </summary>
        public bool AreRenderersAlive()
        {
            for (int i = 0; i < _rendererStates.Count; i++)
            {
                RendererState state = _rendererStates[i];
                if (state.VisibleRenderer == null || state.ProxyRenderer == null)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Immediately sets and commits both visibility channels without transitioning.
        /// </summary>
        public void ResetVisibility(float primaryVisibility, float secondaryVisibility = 1f)
        {
            if (!_initialized) return;
            _primaryKernel.Reset(primaryVisibility);
            _secondaryKernel.Reset(secondaryVisibility);
            EnsureVisibleRenderersEnabled();
            ApplyVisibility(primaryVisibility, secondaryVisibility, force: true);
            UpdateStableRendererEnabledState();
            UpdateTransitionRegistration();
        }

        /// <summary>
        /// Retargets both visibility channels smoothly from their current values.
        /// Returns <c>true</c> if the target change completed immediately (no ongoing transition).
        /// </summary>
        public bool RetargetVisibility(
            float primaryTarget,
            float primaryDuration,
            CutawayTransitionStyle primaryStyle,
            float secondaryTarget,
            float secondaryDuration,
            CutawayTransitionStyle secondaryStyle)
        {
            if (!_initialized) return false;
            if (_primaryKernel.TargetVisibility.Equals(primaryTarget)
                && _secondaryKernel.TargetVisibility.Equals(secondaryTarget))
                return false;

            if (primaryTarget > 0f)
                EnsureVisibleRenderersEnabled();

            if (!_primaryKernel.TargetVisibility.Equals(primaryTarget))
                _primaryKernel.Retarget(primaryTarget, primaryDuration, primaryStyle);
            if (!_secondaryKernel.TargetVisibility.Equals(secondaryTarget))
                _secondaryKernel.Retarget(secondaryTarget, secondaryDuration, secondaryStyle);

            UpdateTransitionRegistration();
            if (IsTransitioning)
                return false;

            ApplyVisibility(_primaryKernel.CurrentVisibility, _secondaryKernel.CurrentVisibility, force: true);
            UpdateStableRendererEnabledState();
            return true;
        }

        /// <summary>
        /// Advances active transitions by <paramref name="deltaTime"/> and commits material/property changes.
        /// Returns <c>true</c> if an active transition finished on this step.
        /// </summary>
        public bool Advance(float deltaTime)
        {
            if (!_initialized || !IsTransitioning) return false;

            float primary = _primaryKernel.IsTransitioning
                ? _primaryKernel.Advance(deltaTime)
                : _primaryKernel.CurrentVisibility;
            float secondary = _secondaryKernel.IsTransitioning
                ? _secondaryKernel.Advance(deltaTime)
                : _secondaryKernel.CurrentVisibility;

            bool finished = !IsTransitioning;
            ApplyVisibility(primary, secondary, force: finished);
            UpdateTransitionRegistration();
            if (!finished) return false;

            UpdateStableRendererEnabledState();
            return true;
        }

        /// <summary>
        /// Appends active submesh draw commands for depth-preserving shell passes.
        /// </summary>
        public void AppendDepthPreservingDrawCommands(ICollection<CutawayDepthPreservingDrawCommand> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (!_initialized || !_options.PreserveDepthDuringFade) return;

            for (int s = 0; s < _rendererStates.Count; s++)
            {
                RendererState state = _rendererStates[s];
                Renderer r = state.VisibleRenderer;
                if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy)
                    continue;

                Material[] mats = state.StableTransparentMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != null)
                        destination.Add(new CutawayDepthPreservingDrawCommand(r, mats[i], i));
                }
            }
        }

        public void Dispose()
        {
            if (_disposing) return;
            _disposing = true;
            try
            {
                SetTransitionRegistration(false);
                SetDepthPreservingDrawRegistration(false);
                RestoreAuthoredRendererState();
                DestroyStableTransparentMaterials();
                _rendererStates.Clear();
                _primaryKernel.Reset(1f);
                _secondaryKernel.Reset(1f);
                _lastAppliedPrimaryVisibility = float.NaN;
                _lastAppliedSecondaryVisibility = float.NaN;
                _initialized = false;
            }
            finally
            {
                _disposing = false;
            }
        }

        private void CacheOriginalState(IReadOnlyList<CutawayRendererPair> pairs)
        {
            _rendererStates.Clear();
            for (int i = 0; i < pairs.Count; i++)
            {
                CutawayRendererPair pair = pairs[i];
                Renderer visible = pair.VisibleRenderer;
                Renderer proxy = pair.ShadowProxyRenderer;

                Material[] opaqueMaterials = visible.sharedMaterials;
                Material[] proxyMaterials = proxy.sharedMaterials;
                for (int slot = 0; slot < opaqueMaterials.Length; slot++)
                    opaqueMaterials[slot] = SurfaceWeatherMaterialSources.Resolve(opaqueMaterials[slot]);
                for (int slot = 0; slot < proxyMaterials.Length; slot++)
                    proxyMaterials[slot] = SurfaceWeatherMaterialSources.Resolve(proxyMaterials[slot]);

                var originalBlocks = new MaterialPropertyBlock[opaqueMaterials.Length];
                var activeBlocks = new MaterialPropertyBlock[opaqueMaterials.Length];
                for (int m = 0; m < opaqueMaterials.Length; m++)
                {
                    originalBlocks[m] = new MaterialPropertyBlock();
                    visible.GetPropertyBlock(originalBlocks[m], m);
                    activeBlocks[m] = new MaterialPropertyBlock();
                    visible.GetPropertyBlock(activeBlocks[m], m);
                }

                _rendererStates.Add(new RendererState(
                    visible,
                    proxy,
                    opaqueMaterials,
                    proxyMaterials,
                    originalBlocks,
                    activeBlocks,
                    visible.shadowCastingMode,
                    visible.enabled,
                    pair.RespondsToSecondaryChannel));
            }
        }

        private void CreateStableTransparentMaterials()
        {
            for (int s = 0; s < _rendererStates.Count; s++)
            {
                Material[] originals = _rendererStates[s].OriginalOpaqueMaterials;
                for (int i = 0; i < originals.Length; i++)
                {
                    Material opaque = originals[i];
                    if (!_transparentByOpaque.ContainsKey(opaque))
                    {
                        _transparentByOpaque.Add(
                            opaque,
                            CutawayMaterialFactory.CreateShellMaterial(
                                opaque,
                                _options.ShellShader,
                                _options.PreserveDepthDuringFade,
                                _options.MaterialNameSuffix));
                    }
                }
            }
        }

        private void ApplyStableTransparentPipeline()
        {
            for (int s = 0; s < _rendererStates.Count; s++)
            {
                RendererState state = _rendererStates[s];
                var transparentMaterials = new Material[state.OriginalOpaqueMaterials.Length];
                for (int i = 0; i < state.OriginalOpaqueMaterials.Length; i++)
                    transparentMaterials[i] = _transparentByOpaque[state.OriginalOpaqueMaterials[i]];

                if (_options.PreserveDepthDuringFade && _options.ShellRenderingLayerMask != 0u)
                {
                    state.VisibleRenderer.renderingLayerMask |= _options.ShellRenderingLayerMask;
                    state.ProxyRenderer.renderingLayerMask |= _options.ShellRenderingLayerMask;
                }

                state.VisibleRenderer.sharedMaterials = transparentMaterials;
                state.StableTransparentMaterials = transparentMaterials;
                state.VisibleRenderer.shadowCastingMode = ShadowCastingMode.Off;
                SurfaceWeatherMaterialSources.NotifyRendererMaterialsChanged(state.VisibleRenderer);
            }
        }

        private void ApplyVisibility(float primaryVisibility, float secondaryVisibility, bool force)
        {
            if (!force
                && Mathf.Approximately(_lastAppliedPrimaryVisibility, primaryVisibility)
                && Mathf.Approximately(_lastAppliedSecondaryVisibility, secondaryVisibility))
                return;

            for (int s = 0; s < _rendererStates.Count; s++)
            {
                RendererState state = _rendererStates[s];
                if (state.VisibleRenderer == null) continue;

                float visibility = primaryVisibility * (state.RespondsToSecondaryChannel ? secondaryVisibility : 1f);
                bool useOpaque = !_options.PreserveDepthDuringFade && visibility >= 1f;
                if (state.UsesOriginalOpaqueMaterials != useOpaque)
                {
                    state.VisibleRenderer.sharedMaterials = useOpaque
                        ? state.OriginalOpaqueMaterials
                        : state.StableTransparentMaterials;
                    state.UsesOriginalOpaqueMaterials = useOpaque;
                    SurfaceWeatherMaterialSources.NotifyRendererMaterialsChanged(state.VisibleRenderer);
                }

                for (int i = 0; i < state.ActivePropertyBlocks.Length; i++)
                {
                    MaterialPropertyBlock block = state.ActivePropertyBlocks[i];
                    block.SetFloat(CutawayShaderContract.VisibilityPropertyId, visibility);
                    state.VisibleRenderer.SetPropertyBlock(block, i);
                }
            }

            _lastAppliedPrimaryVisibility = primaryVisibility;
            _lastAppliedSecondaryVisibility = secondaryVisibility;
        }

        private void EnsureVisibleRenderersEnabled()
        {
            for (int i = 0; i < _rendererStates.Count; i++)
            {
                RendererState state = _rendererStates[i];
                if (state.VisibleRenderer != null)
                    state.VisibleRenderer.enabled = state.OriginalEnabled;
            }
        }

        private void UpdateStableRendererEnabledState()
        {
            if (IsTransitioning) return;
            bool showVisibleShell = _primaryKernel.CurrentVisibility > 0f;
            for (int i = 0; i < _rendererStates.Count; i++)
            {
                RendererState state = _rendererStates[i];
                if (state.VisibleRenderer != null)
                    state.VisibleRenderer.enabled = state.OriginalEnabled && showVisibleShell;
            }
        }

        private void UpdateTransitionRegistration() =>
            SetTransitionRegistration(RequiresForegroundOcclusionProtection);

        private void SetTransitionRegistration(bool active)
        {
            _options.Registry?.SetTransitionState(
                this,
                active,
                _options.PreserveDepthDuringFade,
                IsActiveDepthPreservingCutawayTransition);

            if (_registeredAsTransitioning != active)
            {
                _registeredAsTransitioning = active;
                ApplyStencilReadMask(active);
            }
        }

        private void ApplyStencilReadMask(bool transitionActive)
        {
            if (!_options.PreserveDepthDuringFade) return;
            int readMask = transitionActive ? _options.ForegroundStencilBit : 0;
            foreach (Material material in _transparentByOpaque.Values)
            {
                if (material != null && material.HasProperty(CutawayShaderContract.StencilReadMaskPropertyId))
                    material.SetFloat(CutawayShaderContract.StencilReadMaskPropertyId, readMask);
            }
        }

        private void SetDepthPreservingDrawRegistration(bool active)
        {
            active &= _options.PreserveDepthDuringFade;
            if (_registeredForDepthPreservingDraws == active) return;
            _options.Registry?.SetDepthPreservingRegistration(this, active);
            _registeredForDepthPreservingDraws = active;
        }

        private void RestoreAuthoredRendererState()
        {
            uint ownedMask = _options.ShellRenderingLayerMask;
            for (int s = 0; s < _rendererStates.Count; s++)
            {
                RendererState state = _rendererStates[s];
                if (state.VisibleRenderer == null) continue;

                state.VisibleRenderer.sharedMaterials = state.OriginalOpaqueMaterials;
                state.VisibleRenderer.shadowCastingMode = state.OriginalShadowCastingMode;
                if (ownedMask != 0u)
                {
                    state.VisibleRenderer.renderingLayerMask =
                        (state.VisibleRenderer.renderingLayerMask & ~ownedMask)
                        | (state.OriginalRenderingLayerMask & ownedMask);
                    if (state.ProxyRenderer != null)
                    {
                        state.ProxyRenderer.renderingLayerMask =
                            (state.ProxyRenderer.renderingLayerMask & ~ownedMask)
                            | (state.OriginalProxyRenderingLayerMask & ownedMask);
                    }
                }

                state.VisibleRenderer.enabled = state.OriginalEnabled;
                for (int i = 0; i < state.OriginalPropertyBlocks.Length; i++)
                    state.VisibleRenderer.SetPropertyBlock(state.OriginalPropertyBlocks[i], i);

                SurfaceWeatherMaterialSources.NotifyRendererMaterialsChanged(state.VisibleRenderer);
            }
        }

        private void DestroyStableTransparentMaterials()
        {
            foreach (Material material in _transparentByOpaque.Values)
            {
                if (material == null) continue;
                if (Application.isPlaying) UnityEngine.Object.Destroy(material);
                else UnityEngine.Object.DestroyImmediate(material);
            }

            _transparentByOpaque.Clear();
        }

        private static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }

        private sealed class RendererState
        {
            public Renderer VisibleRenderer { get; }
            public Renderer ProxyRenderer { get; }
            public uint OriginalRenderingLayerMask { get; }
            public uint OriginalProxyRenderingLayerMask { get; }
            public Material[] OriginalOpaqueMaterials { get; }
            public Material[] OriginalProxyMaterials { get; }
            public Material[] StableTransparentMaterials { get; set; } = Array.Empty<Material>();
            public bool UsesOriginalOpaqueMaterials { get; set; }
            public MaterialPropertyBlock[] OriginalPropertyBlocks { get; }
            public MaterialPropertyBlock[] ActivePropertyBlocks { get; }
            public ShadowCastingMode OriginalShadowCastingMode { get; }
            public bool OriginalEnabled { get; }
            public bool RespondsToSecondaryChannel { get; }

            public RendererState(
                Renderer visibleRenderer,
                Renderer proxyRenderer,
                Material[] originalOpaqueMaterials,
                Material[] originalProxyMaterials,
                MaterialPropertyBlock[] originalPropertyBlocks,
                MaterialPropertyBlock[] activePropertyBlocks,
                ShadowCastingMode originalShadowCastingMode,
                bool originalEnabled,
                bool respondsToSecondaryChannel)
            {
                VisibleRenderer = visibleRenderer;
                ProxyRenderer = proxyRenderer;
                OriginalRenderingLayerMask = visibleRenderer.renderingLayerMask;
                OriginalProxyRenderingLayerMask = proxyRenderer.renderingLayerMask;
                OriginalOpaqueMaterials = originalOpaqueMaterials;
                OriginalProxyMaterials = originalProxyMaterials;
                OriginalPropertyBlocks = originalPropertyBlocks;
                ActivePropertyBlocks = activePropertyBlocks;
                OriginalShadowCastingMode = originalShadowCastingMode;
                OriginalEnabled = originalEnabled;
                RespondsToSecondaryChannel = respondsToSecondaryChannel;
            }
        }
    }
}
