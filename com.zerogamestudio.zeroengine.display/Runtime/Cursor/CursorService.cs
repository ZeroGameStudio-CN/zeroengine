using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Host-agnostic cursor presentation service managing independent cursor styles, independent particle presets,
    /// semantic state overrides, unlock evaluation, persistence, async frame loading, and safe system cursor restoration.
    /// </summary>
    public sealed class CursorService : IDisposable
    {
        private readonly IHardwareCursorBackend _hardwareBackend;
        private readonly ICursorAssetProvider _assetProvider;
        private readonly ICursorSettingsStore _settingsStore;
        private readonly ICursorUnlockEvaluator _unlockEvaluator;
        private readonly ICursorParticlePresenter _particlePresenter;
        private readonly Action<string> _logWarning;
        private readonly CursorStateStack _stateStack = new CursorStateStack();

        private CursorCatalogAsset _catalog;
        private bool _enabledByDefault;
        private bool? _featureEnabledOverride;
        private bool _initialized;
        private bool _quitting;
        private bool _disposed;

        private string _selectedStyleId = string.Empty;
        private string _selectedParticlePresetId = string.Empty;
        private string _effectiveStyleId = string.Empty;
        private string _effectiveParticlePresetId = string.Empty;

        // Hardware cursor runtime state
        private int _styleLoadVersion;
        private CancellationTokenSource _styleLoadCts;
        private CursorLoadedFramesResult _activeFramesLease;
        private string _loadedStyleCacheKey = string.Empty;
        private string _loadingStyleCacheKey = string.Empty;
        private Texture2D[] _activeFrames = Array.Empty<Texture2D>();
        private Vector2 _activeHotspot;
        private float _activeFrameInterval;
        private int _activeFrameIndex;
        private float _animationTimer;
        private bool _isAnimating;
        private bool _hardwareStyleApplied;

        // Particle runtime state
        private int _particleLoadVersion;
        private CancellationTokenSource _particleLoadCts;
        private CursorLoadedSpriteResult _activeParticleSpriteLease;
        private string _loadedParticleSpriteKey = string.Empty;
        private Sprite _loadedParticleSprite;
        private bool _ownsVisibilityHidden;

        // One-shot diagnostic latches
        private bool _catalogFailureLogged;
        private bool _applyFailureLogged;
        private bool _animationFallbackLogged;
        private bool _particleFailureLogged;

        public CursorService(
            IHardwareCursorBackend hardwareBackend = null,
            ICursorAssetProvider assetProvider = null,
            ICursorSettingsStore settingsStore = null,
            ICursorUnlockEvaluator unlockEvaluator = null,
            ICursorParticlePresenter particlePresenter = null,
            bool enabledByDefault = true,
            Action<string> logWarning = null)
        {
            _hardwareBackend = hardwareBackend ?? new UnityHardwareCursorBackend();
            _assetProvider = assetProvider;
            _settingsStore = settingsStore;
            _unlockEvaluator = unlockEvaluator ?? AlwaysUnlockedCursorEvaluator.Instance;
            _particlePresenter = particlePresenter;
            _enabledByDefault = enabledByDefault;
            _logWarning = logWarning ?? Debug.LogWarning;
        }

        public event Action Changed;
        public event Action<bool> FeatureAvailabilityChanged;

        public CursorStateStack StateStack => _stateStack;
        public CursorCatalogAsset Catalog => _catalog;
        public bool IsDesktopSupported => _hardwareBackend.IsSupported;
        public bool EnabledByDefault => _enabledByDefault;
        public bool? FeatureEnabledOverride => _featureEnabledOverride;

        public bool IsFeatureEnabled =>
            !_disposed &&
            !_quitting &&
            TryGetValidatedCatalog(out _, logFailure: false) &&
            ResolveFeatureEnabled(_hardwareBackend.IsSupported, _enabledByDefault, _featureEnabledOverride);

        public string SelectedStyleId => _selectedStyleId;
        public string SelectedParticlePresetId => _selectedParticlePresetId;
        public string EffectiveStyleId => _effectiveStyleId;
        public string EffectiveParticlePresetId => _effectiveParticlePresetId;
        public bool IsAnimating => _isAnimating;
        public int ActiveFrameIndex => _activeFrameIndex;
        public bool AreParticlesPlaying => _particlePresenter != null && _particlePresenter.IsPlaying;

        public static bool ResolveFeatureEnabled(
            bool desktopSupported,
            bool enabledByDefault,
            bool? sessionOverride)
        {
            return desktopSupported && (sessionOverride ?? enabledByDefault);
        }

        public void Initialize(CursorCatalogAsset catalog, bool? enabledByDefault = null)
        {
            if (_disposed)
                return;

            bool previousAvailable = IsFeatureEnabled;
            _catalog = catalog;
            if (enabledByDefault.HasValue)
                _enabledByDefault = enabledByDefault.Value;

            if (!_initialized)
            {
                _initialized = true;
                if (_settingsStore != null && _settingsStore.TryLoad(out CursorPreferences saved))
                {
                    if (!string.IsNullOrWhiteSpace(saved.StyleId))
                        _selectedStyleId = saved.StyleId;
                    if (!string.IsNullOrWhiteSpace(saved.ParticlePresetId))
                        _selectedParticlePresetId = saved.ParticlePresetId;
                }
            }

            EnsureDefaultsAssigned();
            Reconcile();
            NotifyAvailabilityIfChanged(previousAvailable);
        }

        public void SetEnabledByDefault(bool enabled)
        {
            if (_enabledByDefault == enabled)
                return;

            bool previousAvailable = IsFeatureEnabled;
            _enabledByDefault = enabled;
            Reconcile();
            NotifyAvailabilityIfChanged(previousAvailable);
        }

        public void SetFeatureEnabledOverride(bool? enabledOverride)
        {
            if (_featureEnabledOverride == enabledOverride)
                return;

            bool previousAvailable = IsFeatureEnabled;
            _featureEnabledOverride = enabledOverride;
            Reconcile();
            NotifyAvailabilityIfChanged(previousAvailable);
        }

        /// <summary>
        /// Selects a cursor visual style independently of particle preset selection.
        /// Returns false if the style does not exist or is locked (unless <paramref name="allowLocked"/> is true).
        /// </summary>
        public bool SelectStyle(string styleId, bool persist = true, bool allowLocked = false)
        {
            if (_disposed || !TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: true))
                return false;

            if (!catalog.TryGetStyle(styleId, out CursorStyleEntry entry))
                return false;

            if (!allowLocked && !IsStyleUnlocked(entry, string.Empty))
                return false;

            _selectedStyleId = entry.Id;
            if (persist)
                SavePreferences();

            Reconcile();
            return true;
        }

        /// <summary>
        /// Selects a cursor particle preset independently of cursor visual style selection.
        /// Returns false if the preset does not exist or is locked (unless <paramref name="allowLocked"/> is true).
        /// </summary>
        public bool SelectParticlePreset(string presetId, bool persist = true, bool allowLocked = false)
        {
            if (_disposed || !TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: true))
                return false;

            if (!catalog.TryGetParticlePreset(presetId, out CursorParticleEntry entry))
                return false;

            if (!allowLocked && !IsParticleUnlocked(entry, string.Empty))
                return false;

            _selectedParticlePresetId = entry.Id;
            if (persist)
                SavePreferences();

            Reconcile();
            return true;
        }

        /// <summary>
        /// Re-evaluates unlock status (call after save slot switch, affinity gain, or difficulty clear).
        /// Preserves stored preferences even if temporarily locked on another save slot.
        /// </summary>
        public void RefreshUnlockState()
        {
            if (_disposed)
                return;

            EnsureDefaultsAssigned();
            Reconcile();
        }

        public void SetSemanticState(string scopeKey, CursorSemanticState state, int priority = 0)
        {
            if (_disposed)
                return;

            if (_stateStack.SetScopeState(scopeKey, state, priority))
                Reconcile();
        }

        public void ClearSemanticState(string scopeKey)
        {
            if (_disposed)
                return;

            if (_stateStack.ClearScope(scopeKey))
                Reconcile();
        }

        public void SetHiddenByGamepad(bool hidden)
        {
            if (_disposed)
                return;

            if (_stateStack.SetHiddenByGamepad(hidden))
                Reconcile();
        }

        public void OnApplicationFocus(bool focused)
        {
            if (_disposed)
                return;

            if (_stateStack.SetFocused(focused))
                Reconcile();
        }

        public void SetWallpaperSuspended(bool suspended)
        {
            if (_disposed)
                return;

            if (_stateStack.SetWallpaperSuspended(suspended))
                Reconcile();
        }

        public void OnApplicationQuit()
        {
            if (_quitting)
                return;

            bool previousAvailable = IsFeatureEnabled;
            _quitting = true;
            ResetToSystemCursorAndStopParticles();
            NotifyAvailabilityIfChanged(previousAvailable);
        }

        /// <summary>
        /// Advances multi-frame hardware cursor animation using unscaled realtime delta.
        /// Call from the host's Update loop.
        /// </summary>
        public void Tick(float unscaledDeltaTime)
        {
            if (_disposed || _quitting || !_isAnimating)
                return;

            if (float.IsNaN(unscaledDeltaTime) || float.IsInfinity(unscaledDeltaTime) || unscaledDeltaTime <= 0f)
                return;

            if (_activeFrames == null || _activeFrames.Length < 2 ||
                _activeFrameInterval < CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)
            {
                _isAnimating = false;
                return;
            }

            _animationTimer += unscaledDeltaTime;
            if (_animationTimer < _activeFrameInterval)
                return;

            int steps = (int)(_animationTimer / _activeFrameInterval);
            _animationTimer -= steps * _activeFrameInterval;
            _activeFrameIndex = (_activeFrameIndex + steps) % _activeFrames.Length;

            Texture2D frame = _activeFrames[_activeFrameIndex];
            if (frame == null)
            {
                _isAnimating = false;
                LogAnimationFallbackOnce(_effectiveStyleId);
                return;
            }

            try
            {
                _hardwareBackend.SetCursor(frame, _activeHotspot, CursorMode.Auto);
            }
            catch (Exception ex)
            {
                _isAnimating = false;
                ResetHardwareCursorOnly();
                LogApplyFailureOnce(ex.Message);
            }
        }

        /// <summary>
        /// Triggers radial particle click burst if particles are active.
        /// </summary>
        public void NotifyPrimaryClick(Vector2 screenPosition)
        {
            if (_disposed || _quitting || !IsFeatureEnabled || _stateStack.ShouldSuspendCustomCursor)
                return;

            if (_particlePresenter != null && _particlePresenter.IsPlaying)
                _particlePresenter.TriggerClickBurst(screenPosition);
        }

        public IReadOnlyList<CursorOptionView> GetStyleOptions(string languageCode, bool includeLocked = true)
        {
            if (!TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false))
                return Array.Empty<CursorOptionView>();

            var result = new List<CursorOptionView>(catalog.Styles.Count);
            for (int i = 0; i < catalog.Styles.Count; i++)
            {
                CursorStyleEntry entry = catalog.Styles[i];
                CursorUnlockStatus unlock = EvaluateStyleUnlock(entry, languageCode);
                if (!includeLocked && !unlock.IsUnlocked)
                    continue;

                result.Add(new CursorOptionView(
                    entry.Id,
                    entry.GetDisplayName(languageCode),
                    unlock.IsUnlocked,
                    unlock.LockReason,
                    entry.UseSystemCursor,
                    entry.Category,
                    entry.PreviewAssetKey));
            }

            return result;
        }

        public IReadOnlyList<CursorOptionView> GetParticleOptions(string languageCode, bool includeLocked = true)
        {
            if (!TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false) ||
                catalog.ParticlePresets.Count == 0)
            {
                return Array.Empty<CursorOptionView>();
            }

            var result = new List<CursorOptionView>(catalog.ParticlePresets.Count);
            for (int i = 0; i < catalog.ParticlePresets.Count; i++)
            {
                CursorParticleEntry entry = catalog.ParticlePresets[i];
                CursorUnlockStatus unlock = EvaluateParticleUnlock(entry, languageCode);
                if (!includeLocked && !unlock.IsUnlocked)
                    continue;

                result.Add(new CursorOptionView(
                    entry.Id,
                    entry.GetDisplayName(languageCode),
                    unlock.IsUnlocked,
                    unlock.LockReason,
                    entry.IsDisabledPreset || entry.FollowActiveCursorStyle,
                    entry.Category,
                    entry.SpriteAssetKey));
            }

            return result;
        }

        public string GetEffectiveStyleDisplayName(string languageCode)
        {
            if (TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false) &&
                catalog.TryGetStyle(_effectiveStyleId, out CursorStyleEntry entry))
            {
                return entry.GetDisplayName(languageCode);
            }

            return _effectiveStyleId ?? string.Empty;
        }

        public string GetEffectiveParticleDisplayName(string languageCode)
        {
            if (TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false) &&
                catalog.TryGetParticlePreset(_effectiveParticlePresetId, out CursorParticleEntry entry))
            {
                return entry.GetDisplayName(languageCode);
            }

            return _effectiveParticlePresetId ?? string.Empty;
        }

        public string GetStyleSettingTitle(string languageCode)
        {
            return TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false)
                ? catalog.GetStyleSettingTitle(languageCode)
                : "Cursor Style";
        }

        public string GetParticleSettingTitle(string languageCode)
        {
            return TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false)
                ? catalog.GetParticleSettingTitle(languageCode)
                : "Cursor Particles";
        }

        public string GetDiagnosticStatus()
        {
            string overrideText = _featureEnabledOverride.HasValue
                ? _featureEnabledOverride.Value.ToString()
                : "unset";
            string catalogText = TryGetValidatedCatalog(out _, logFailure: false) ? "ready" : "unavailable";
            return $"[ZeroEngine.Display.Cursor] supported={IsDesktopSupported}, catalog={catalogText}, " +
                   $"default={_enabledByDefault}, override={overrideText}, effective={IsFeatureEnabled}, " +
                   $"style={_effectiveStyleId} (selected={_selectedStyleId}), " +
                   $"particle={_effectiveParticlePresetId} (selected={_selectedParticlePresetId}), " +
                   $"state={_stateStack.ActiveState}, particlesPlaying={AreParticlesPlaying}.";
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            bool previousAvailable = IsFeatureEnabled;
            _disposed = true;
            ResetToSystemCursorAndStopParticles();
            NotifyAvailabilityIfChanged(previousAvailable);
        }

        private void EnsureDefaultsAssigned()
        {
            if (!TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false))
                return;

            if (string.IsNullOrWhiteSpace(_selectedStyleId) || !catalog.TryGetStyle(_selectedStyleId, out _))
                _selectedStyleId = catalog.DefaultStyleId;

            if (catalog.ParticlePresets.Count > 0 &&
                (string.IsNullOrWhiteSpace(_selectedParticlePresetId) ||
                 !catalog.TryGetParticlePreset(_selectedParticlePresetId, out _)))
            {
                _selectedParticlePresetId = !string.IsNullOrWhiteSpace(catalog.DefaultParticlePresetId)
                    ? catalog.DefaultParticlePresetId
                    : catalog.ParticlePresets[0].Id;
            }
        }

        private void SavePreferences()
        {
            _settingsStore?.Save(new CursorPreferences(_selectedStyleId, _selectedParticlePresetId));
        }

        private void Reconcile()
        {
            if (_disposed || _quitting || !IsFeatureEnabled)
            {
                ResetToSystemCursorAndStopParticles();
                Changed?.Invoke();
                return;
            }

            if (!TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: true))
            {
                ResetToSystemCursorAndStopParticles();
                Changed?.Invoke();
                return;
            }

            if (_stateStack.ShouldSuspendCustomCursor)
            {
                ResetHardwareCursorOnly();
                StopParticles();
                RestoreVisibilityIfOwned();
                Changed?.Invoke();
                return;
            }

            CursorSemanticState semanticState = _stateStack.ActiveState;
            if (semanticState == CursorSemanticState.Hidden)
            {
                _hardwareBackend.SetCursorVisible(false);
                _ownsVisibilityHidden = true;
                StopParticles();
                Changed?.Invoke();
                return;
            }

            RestoreVisibilityIfOwned();

            CursorStyleEntry effectiveStyle = ResolveEffectiveUnlockedStyle(catalog);
            _effectiveStyleId = effectiveStyle != null ? effectiveStyle.Id : string.Empty;

            if (effectiveStyle == null || effectiveStyle.UseSystemCursor)
            {
                ResetHardwareCursorOnly();
            }
            else
            {
                ApplyHardwareStyle(effectiveStyle, semanticState);
            }

            ApplyEffectiveParticlePreset(catalog, effectiveStyle);
            Changed?.Invoke();
        }

        private CursorStyleEntry ResolveEffectiveUnlockedStyle(CursorCatalogAsset catalog)
        {
            if (catalog.TryGetStyle(_selectedStyleId, out CursorStyleEntry selected) &&
                IsStyleUnlocked(selected, string.Empty))
            {
                return selected;
            }

            if (catalog.TryGetStyle(catalog.DefaultStyleId, out CursorStyleEntry fallbackDefault) &&
                IsStyleUnlocked(fallbackDefault, string.Empty))
            {
                return fallbackDefault;
            }

            if (catalog.TryGetSystemDefaultStyle(out CursorStyleEntry systemDefault))
                return systemDefault;

            return null;
        }

        private void ApplyHardwareStyle(CursorStyleEntry style, CursorSemanticState state)
        {
            IReadOnlyList<Texture2D> directFrames = style.DirectFrames;
            IReadOnlyList<string> assetKeys = style.FrameAssetKeys;
            Vector2 hotspot = style.Hotspot;
            float frameInterval = style.FrameInterval;
            string cacheKey = style.Id;

            if (style.TryGetStateOverride(state, out CursorStateFrameOverride stateOverride))
            {
                directFrames = stateOverride.DirectFrames;
                assetKeys = stateOverride.FrameAssetKeys;
                hotspot = stateOverride.Hotspot;
                frameInterval = stateOverride.FrameInterval;
                cacheKey = $"{style.Id}::{state}";
            }

            if (_hardwareStyleApplied &&
                string.Equals(_loadedStyleCacheKey, cacheKey, StringComparison.Ordinal) &&
                _activeFrames != null && _activeFrames.Length > 0 && _activeFrames[0] != null)
            {
                return;
            }

            if (string.Equals(_loadedStyleCacheKey, cacheKey, StringComparison.Ordinal) &&
                _activeFrames != null && _activeFrames.Length > 0 && _activeFrames[0] != null)
            {
                ApplyFramesToBackend(_activeFrames, hotspot, frameInterval, cacheKey);
                return;
            }

            if (string.Equals(_loadingStyleCacheKey, cacheKey, StringComparison.Ordinal))
                return;

            // Fast synchronous path when direct Texture2D references are present.
            if (directFrames != null && directFrames.Count > 0 && directFrames[0] != null)
            {
                CancelPendingStyleLoad();
                ReleaseActiveFramesLease();

                var framesCopy = new List<Texture2D>(directFrames.Count);
                bool incomplete = false;
                Texture2D baseFrame = directFrames[0];
                framesCopy.Add(baseFrame);
                for (int i = 1; i < directFrames.Count; i++)
                {
                    Texture2D f = directFrames[i];
                    if (f == null || f.width != baseFrame.width || f.height != baseFrame.height)
                    {
                        incomplete = true;
                        break;
                    }
                    framesCopy.Add(f);
                }

                if (incomplete)
                {
                    framesCopy.Clear();
                    framesCopy.Add(baseFrame);
                    LogAnimationFallbackOnce(style.Id);
                }

                _loadedStyleCacheKey = cacheKey;
                _activeFrames = framesCopy.ToArray();
                ApplyFramesToBackend(_activeFrames, hotspot, frameInterval, style.Id);
                return;
            }

            if (_assetProvider == null || assetKeys == null || assetKeys.Count == 0 || string.IsNullOrWhiteSpace(assetKeys[0]))
            {
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"style '{style.Id}' has no direct textures and no asset provider/keys");
                return;
            }

            BeginAsyncStyleLoad(cacheKey, style.Id, assetKeys, hotspot, frameInterval);
        }

        private void BeginAsyncStyleLoad(
            string cacheKey,
            string styleId,
            IReadOnlyList<string> assetKeys,
            Vector2 hotspot,
            float frameInterval)
        {
            CancelPendingStyleLoad();
            int version = ++_styleLoadVersion;
            _loadingStyleCacheKey = cacheKey;
            _styleLoadCts = new CancellationTokenSource();
            CancellationToken token = _styleLoadCts.Token;

            _ = LoadStyleFramesAsync(version, cacheKey, styleId, assetKeys, hotspot, frameInterval, token);
        }

        private async Task LoadStyleFramesAsync(
            int loadVersion,
            string cacheKey,
            string styleId,
            IReadOnlyList<string> assetKeys,
            Vector2 hotspot,
            float frameInterval,
            CancellationToken token)
        {
            CursorLoadedFramesResult result = null;
            try
            {
                result = await _assetProvider.LoadCursorFramesAsync(assetKeys, token);
            }
            catch (OperationCanceledException)
            {
                result?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                result?.Dispose();
                if (IsCurrentStyleLoad(loadVersion, cacheKey))
                {
                    _loadingStyleCacheKey = string.Empty;
                    ResetHardwareCursorOnly();
                    LogApplyFailureOnce(ex.Message);
                }
                return;
            }

            if (!IsCurrentStyleLoad(loadVersion, cacheKey))
            {
                result?.Dispose();
                return;
            }

            _loadingStyleCacheKey = string.Empty;
            if (result == null || !result.HasValidBaseFrame)
            {
                result?.Dispose();
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"{styleId} failed to load base cursor frame");
                return;
            }

            Texture2D baseFrame = result.Frames[0];
            if (!CursorCatalogAsset.IsHotspotWithinFrame(hotspot, baseFrame))
            {
                result.Dispose();
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"{styleId} hotspot is outside loaded base frame");
                return;
            }

            ReleaseActiveFramesLease();
            _activeFramesLease = result;
            _loadedStyleCacheKey = cacheKey;

            Texture2D[] framesToUse = result.Frames;
            if (result.AnimationIncomplete || (framesToUse.Length > 1 && !CursorCatalogAsset.HasValidAnimation(framesToUse, frameInterval)))
            {
                framesToUse = new[] { baseFrame };
                LogAnimationFallbackOnce(styleId);
            }

            _activeFrames = framesToUse;
            ApplyFramesToBackend(_activeFrames, hotspot, frameInterval, styleId);
        }

        private void ApplyFramesToBackend(
            Texture2D[] frames,
            Vector2 hotspot,
            float frameInterval,
            string styleLabel)
        {
            Texture2D baseFrame = frames[0];
            if (!CursorCatalogAsset.IsHotspotWithinFrame(hotspot, baseFrame))
            {
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"{styleLabel} hotspot is outside loaded base frame");
                return;
            }

            try
            {
                _hardwareBackend.SetCursor(baseFrame, hotspot, CursorMode.Auto);
                _hardwareStyleApplied = true;
                _activeHotspot = hotspot;
                _activeFrameInterval = frameInterval;
                _activeFrameIndex = 0;
                _animationTimer = 0f;
                _isAnimating = CursorCatalogAsset.HasValidAnimation(frames, frameInterval);
                if (!_isAnimating && frames.Length > 1)
                    LogAnimationFallbackOnce(styleLabel);
            }
            catch (Exception ex)
            {
                ResetHardwareCursorOnly();
                LogApplyFailureOnce(ex.Message);
            }
        }

        private void ApplyEffectiveParticlePreset(CursorCatalogAsset catalog, CursorStyleEntry effectiveStyle)
        {
            if (_particlePresenter == null || catalog.ParticlePresets.Count == 0)
            {
                _effectiveParticlePresetId = string.Empty;
                StopParticles();
                return;
            }

            CursorParticleEntry selected = ResolveSelectedUnlockedParticlePreset(catalog);
            _effectiveParticlePresetId = selected != null ? selected.Id : string.Empty;

            if (selected == null || selected.IsDisabledPreset)
            {
                StopParticles();
                return;
            }

            CursorParticleEntry resolved = selected;
            if (selected.FollowActiveCursorStyle)
            {
                if (effectiveStyle == null ||
                    string.IsNullOrWhiteSpace(effectiveStyle.DefaultParticlePresetId) ||
                    !catalog.TryGetParticlePreset(effectiveStyle.DefaultParticlePresetId, out CursorParticleEntry paired) ||
                    paired.IsDisabledPreset ||
                    paired.FollowActiveCursorStyle ||
                    !IsParticleUnlocked(paired, string.Empty))
                {
                    StopParticles();
                    return;
                }

                // Follow-cursor uses the active unlocked cursor's paired particle profile if unlocked.
                resolved = paired;
            }

            if (resolved.Profile == null || !resolved.Profile.Enabled)
            {
                StopParticles();
                return;
            }

            if (resolved.DirectSprite != null)
            {
                CancelPendingParticleLoad();
                ReleaseActiveParticleSpriteLease();
                StartParticlePresenter(resolved.Profile, resolved.DirectSprite);
                return;
            }

            if (!string.IsNullOrWhiteSpace(resolved.SpriteAssetKey) && _assetProvider != null)
            {
                if (string.Equals(_loadedParticleSpriteKey, resolved.SpriteAssetKey, StringComparison.Ordinal) &&
                    _loadedParticleSprite != null)
                {
                    StartParticlePresenter(resolved.Profile, _loadedParticleSprite);
                    return;
                }

                // Start immediately with fallback shape so there is zero dead gap, then swap sprite when loaded.
                StartParticlePresenter(resolved.Profile, null);
                BeginAsyncParticleSpriteLoad(resolved.SpriteAssetKey, resolved.Profile);
                return;
            }

            CancelPendingParticleLoad();
            ReleaseActiveParticleSpriteLease();
            StartParticlePresenter(resolved.Profile, null);
        }

        private CursorParticleEntry ResolveSelectedUnlockedParticlePreset(CursorCatalogAsset catalog)
        {
            if (catalog.TryGetParticlePreset(_selectedParticlePresetId, out CursorParticleEntry selected) &&
                IsParticleUnlocked(selected, string.Empty))
            {
                return selected;
            }

            if (!string.IsNullOrWhiteSpace(catalog.DefaultParticlePresetId) &&
                catalog.TryGetParticlePreset(catalog.DefaultParticlePresetId, out CursorParticleEntry defaultPreset) &&
                IsParticleUnlocked(defaultPreset, string.Empty))
            {
                return defaultPreset;
            }

            if (catalog.TryGetDisabledParticlePreset(out CursorParticleEntry disabled))
                return disabled;

            return null;
        }

        private void BeginAsyncParticleSpriteLoad(string spriteAssetKey, CursorParticleProfile profile)
        {
            CancelPendingParticleLoad();
            int version = ++_particleLoadVersion;
            _particleLoadCts = new CancellationTokenSource();
            CancellationToken token = _particleLoadCts.Token;
            _ = LoadParticleSpriteAsync(version, spriteAssetKey, profile, token);
        }

        private async Task LoadParticleSpriteAsync(
            int loadVersion,
            string spriteAssetKey,
            CursorParticleProfile profile,
            CancellationToken token)
        {
            CursorLoadedSpriteResult result = null;
            try
            {
                result = await _assetProvider.LoadParticleSpriteAsync(spriteAssetKey, token);
            }
            catch (OperationCanceledException)
            {
                result?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                result?.Dispose();
                if (IsCurrentParticleLoad(loadVersion))
                    LogParticleFailureOnce(ex.Message);
                return;
            }

            if (!IsCurrentParticleLoad(loadVersion))
            {
                result?.Dispose();
                return;
            }

            if (result == null || result.Sprite == null)
            {
                result?.Dispose();
                return;
            }

            ReleaseActiveParticleSpriteLease();
            _activeParticleSpriteLease = result;
            _loadedParticleSpriteKey = spriteAssetKey;
            _loadedParticleSprite = result.Sprite;
            StartParticlePresenter(profile, _loadedParticleSprite);
        }

        private void StartParticlePresenter(CursorParticleProfile profile, Sprite spriteOverride)
        {
            try
            {
                _particlePresenter?.Play(profile, spriteOverride);
            }
            catch (Exception ex)
            {
                StopParticles();
                LogParticleFailureOnce(ex.Message);
            }
        }

        private void StopParticles()
        {
            CancelPendingParticleLoad();
            _particlePresenter?.Stop();
            ReleaseActiveParticleSpriteLease();
        }

        private void ResetHardwareCursorOnly()
        {
            CancelPendingStyleLoad();
            _isAnimating = false;
            _hardwareStyleApplied = false;
            _activeFrameIndex = 0;
            _animationTimer = 0f;
            _activeFrames = Array.Empty<Texture2D>();
            _loadedStyleCacheKey = string.Empty;
            _loadingStyleCacheKey = string.Empty;
            _hardwareBackend.RestoreSystemCursor();
            ReleaseActiveFramesLease();
        }

        private void ResetToSystemCursorAndStopParticles()
        {
            ResetHardwareCursorOnly();
            StopParticles();
            RestoreVisibilityIfOwned();
        }

        private void RestoreVisibilityIfOwned()
        {
            if (!_ownsVisibilityHidden)
                return;

            _ownsVisibilityHidden = false;
            _hardwareBackend.SetCursorVisible(true);
        }

        private void CancelPendingStyleLoad()
        {
            _styleLoadVersion++;
            _loadingStyleCacheKey = string.Empty;
            if (_styleLoadCts != null)
            {
                _styleLoadCts.Cancel();
                _styleLoadCts.Dispose();
                _styleLoadCts = null;
            }
        }

        private void CancelPendingParticleLoad()
        {
            _particleLoadVersion++;
            if (_particleLoadCts != null)
            {
                _particleLoadCts.Cancel();
                _particleLoadCts.Dispose();
                _particleLoadCts = null;
            }
        }

        private void ReleaseActiveFramesLease()
        {
            _activeFramesLease?.Dispose();
            _activeFramesLease = null;
        }

        private void ReleaseActiveParticleSpriteLease()
        {
            _activeParticleSpriteLease?.Dispose();
            _activeParticleSpriteLease = null;
            _loadedParticleSpriteKey = string.Empty;
            _loadedParticleSprite = null;
        }

        private bool IsCurrentStyleLoad(int version, string cacheKey)
        {
            return !_disposed &&
                   !_quitting &&
                   IsFeatureEnabled &&
                   !_stateStack.ShouldSuspendCustomCursor &&
                   _stateStack.ActiveState != CursorSemanticState.Hidden &&
                   _styleLoadVersion == version &&
                   string.Equals(_loadingStyleCacheKey, cacheKey, StringComparison.Ordinal);
        }

        private bool IsCurrentParticleLoad(int version)
        {
            return !_disposed &&
                   !_quitting &&
                   IsFeatureEnabled &&
                   !_stateStack.ShouldSuspendCustomCursor &&
                   _stateStack.ActiveState != CursorSemanticState.Hidden &&
                   _particleLoadVersion == version;
        }

        private bool IsStyleUnlocked(CursorStyleEntry entry, string languageCode) =>
            EvaluateStyleUnlock(entry, languageCode).IsUnlocked;

        private bool IsParticleUnlocked(CursorParticleEntry entry, string languageCode) =>
            EvaluateParticleUnlock(entry, languageCode).IsUnlocked;

        private CursorUnlockStatus EvaluateStyleUnlock(CursorStyleEntry entry, string languageCode)
        {
            if (entry == null)
                return CursorUnlockStatus.Locked();
            if (entry.UseSystemCursor || entry.UnlockRule == null || !entry.UnlockRule.RequiresEvaluation)
                return CursorUnlockStatus.Unlocked;

            return _unlockEvaluator.EvaluateStyle(entry, languageCode);
        }

        private CursorUnlockStatus EvaluateParticleUnlock(CursorParticleEntry entry, string languageCode)
        {
            if (entry == null)
                return CursorUnlockStatus.Locked();
            if (entry.IsDisabledPreset || entry.FollowActiveCursorStyle ||
                entry.UnlockRule == null || !entry.UnlockRule.RequiresEvaluation)
            {
                return CursorUnlockStatus.Unlocked;
            }

            return _unlockEvaluator.EvaluateParticle(entry, languageCode);
        }

        private bool TryGetValidatedCatalog(out CursorCatalogAsset catalog, bool logFailure)
        {
            catalog = _catalog;
            if (catalog == null)
            {
                if (logFailure)
                    LogCatalogFailureOnce("cursor catalog is not assigned");
                return false;
            }

            if (catalog.ValidateConfiguration(out string reason))
                return true;

            if (logFailure)
                LogCatalogFailureOnce(reason);
            return false;
        }

        private void NotifyAvailabilityIfChanged(bool previousAvailable)
        {
            bool currentAvailable = IsFeatureEnabled;
            if (currentAvailable != previousAvailable)
                FeatureAvailabilityChanged?.Invoke(currentAvailable);
        }

        private void LogCatalogFailureOnce(string reason)
        {
            if (_catalogFailureLogged) return;
            _catalogFailureLogged = true;
            _logWarning($"[ZeroEngine.Display.Cursor] Cursor catalog is unavailable ({reason}); using system cursor.");
        }

        private void LogApplyFailureOnce(string reason)
        {
            if (_applyFailureLogged) return;
            _applyFailureLogged = true;
            _logWarning($"[ZeroEngine.Display.Cursor] Failed to apply custom cursor ({reason}); using system cursor.");
        }

        private void LogAnimationFallbackOnce(string styleId)
        {
            if (_animationFallbackLogged) return;
            _animationFallbackLogged = true;
            _logWarning($"[ZeroEngine.Display.Cursor] '{styleId}' animation is incomplete; using static base frame.");
        }

        private void LogParticleFailureOnce(string reason)
        {
            if (_particleFailureLogged) return;
            _particleFailureLogged = true;
            _logWarning($"[ZeroEngine.Display.Cursor] Cursor particles unavailable ({reason}); keeping hardware cursor.");
        }
    }
}
