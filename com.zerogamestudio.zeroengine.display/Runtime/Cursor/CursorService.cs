using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Host-agnostic cursor presentation service managing independent cursor styles, independent pixel-perfect accessories
    /// (charms / mascots with active/idle/click dynamics), independent particle presets, pointer idle animations,
    /// semantic state overrides, unlock evaluation, persistence, async frame loading, and safe system cursor restoration.
    /// </summary>
    public sealed class CursorService : IDisposable
    {
        private const float PointerStationaryPixelThreshold = 1.5f;

        private readonly IHardwareCursorBackend _hardwareBackend;
        private readonly ICursorAssetProvider _assetProvider;
        private readonly ICursorSettingsStore _settingsStore;
        private readonly ICursorUnlockEvaluator _unlockEvaluator;
        private readonly ICursorParticlePresenter _particlePresenter;
        private readonly ICursorAccessoryPresenter _accessoryPresenter;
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
        private string _selectedAccessoryId = string.Empty;
        private bool _animationsEnabled = true;
        private bool _accessoryElasticityEnabled = true;
        private string _effectiveStyleId = string.Empty;
        private string _effectiveParticlePresetId = string.Empty;
        private string _effectiveAccessoryId = string.Empty;

        // Hardware cursor runtime state
        private int _styleLoadVersion;
        private CancellationTokenSource _styleLoadCts;
        private CursorLoadedFramesResult _activeFramesLease;
        private CursorLoadedFramesResult _idleFramesLease;
        private string _loadedStyleCacheKey = string.Empty;
        private string _loadingStyleCacheKey = string.Empty;
        private Texture2D[] _activeFrames = Array.Empty<Texture2D>();
        private Texture2D[] _idleFrames = Array.Empty<Texture2D>();
        private Vector2 _activeHotspot;
        private float _activeFrameInterval;
        private float _idleDelaySeconds = 2.5f;
        private float _idleFrameInterval = 0.24f;
        private int _activeFrameIndex;
        private float _animationTimer;
        private bool _isAnimating;
        private bool _isPointerIdle;
        private bool _hasLastPointerSample;
        private Vector2 _lastPointerScreenPosition;
        private float _pointerStationarySeconds;
        private bool _hardwareStyleApplied;
        private Texture2D _lastAppliedFrame;

        // Particle runtime state
        private int _particleLoadVersion;
        private CancellationTokenSource _particleLoadCts;
        private CursorLoadedSpriteResult _activeParticleSpriteLease;
        private string _loadedParticleSpriteKey = string.Empty;
        private string _loadingParticleSpriteKey = string.Empty;
        private Sprite _loadedParticleSprite;

        // Accessory runtime state
        private int _accessoryLoadVersion;
        private CancellationTokenSource _accessoryLoadCts;
        private CursorLoadedSpritesResult _activeAccessoryActiveLease;
        private CursorLoadedSpritesResult _activeAccessoryIdleLease;
        private CursorLoadedSpritesResult _activeAccessoryClickLease;
        private string _appliedAccessoryCacheKey = string.Empty;
        private string _loadingAccessoryCacheKey = string.Empty;

        private bool _ownsVisibilityHidden;

        // One-shot diagnostic latches
        private bool _catalogFailureLogged;
        private bool _applyFailureLogged;
        private bool _animationFallbackLogged;
        private bool _particleFailureLogged;
        private bool _accessoryFailureLogged;

        public CursorService(
            IHardwareCursorBackend hardwareBackend = null,
            ICursorAssetProvider assetProvider = null,
            ICursorSettingsStore settingsStore = null,
            ICursorUnlockEvaluator unlockEvaluator = null,
            ICursorParticlePresenter particlePresenter = null,
            bool enabledByDefault = true,
            Action<string> logWarning = null,
            ICursorAccessoryPresenter accessoryPresenter = null)
        {
            _hardwareBackend = hardwareBackend ?? new UnityHardwareCursorBackend();
            _assetProvider = assetProvider;
            _settingsStore = settingsStore;
            _unlockEvaluator = unlockEvaluator ?? AlwaysUnlockedCursorEvaluator.Instance;
            _particlePresenter = particlePresenter;
            _accessoryPresenter = accessoryPresenter;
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
        public string SelectedAccessoryId => _selectedAccessoryId;
        public bool AnimationsEnabled => _animationsEnabled;
        public bool AccessoryElasticityEnabled => _accessoryElasticityEnabled;
        public string EffectiveStyleId => _effectiveStyleId;
        public string EffectiveParticlePresetId => _effectiveParticlePresetId;
        public string EffectiveAccessoryId => _effectiveAccessoryId;
        public bool IsAnimating => _isAnimating;
        public bool IsPointerIdle => _isPointerIdle;
        public int ActiveFrameIndex => _activeFrameIndex;
        public bool AreParticlesPlaying => _particlePresenter != null && _particlePresenter.IsPlaying;
        public bool IsAccessoryShowing => _accessoryPresenter != null && _accessoryPresenter.IsShowing;
        public CursorAccessoryMotionState AccessoryMotionState =>
            _accessoryPresenter != null ? _accessoryPresenter.CurrentMotionState : CursorAccessoryMotionState.Active;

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
                    if (!string.IsNullOrWhiteSpace(saved.AccessoryId))
                        _selectedAccessoryId = saved.AccessoryId;
                    _animationsEnabled = saved.AnimationsEnabled;
                    _accessoryElasticityEnabled = saved.AccessoryElasticityEnabled;
                }
            }

            _accessoryPresenter?.SetAnimationsEnabled(_animationsEnabled);
            _accessoryPresenter?.SetElasticityEnabled(_accessoryElasticityEnabled);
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
        /// Selects a cursor accessory (charm / mascot) independently of cursor style and particle preset selection.
        /// Works alongside both custom styles and <see cref="CursorBuiltInIds.SystemDefaultStyleId"/>.
        /// Returns false if the accessory does not exist or is locked (unless <paramref name="allowLocked"/> is true).
        /// </summary>
        public bool SelectAccessory(string accessoryId, bool persist = true, bool allowLocked = false)
        {
            if (_disposed || !TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: true))
                return false;

            if (!catalog.TryGetAccessory(accessoryId, out CursorAccessoryEntry entry))
                return false;

            if (!allowLocked && !IsAccessoryUnlocked(entry, string.Empty))
                return false;

            _selectedAccessoryId = entry.Id;
            if (persist)
                SavePreferences();

            Reconcile();
            return true;
        }

        /// <summary>
        /// Enables or disables dynamic pointer/accessory animations (idle sweeps, multi-frame active loops, and tether swing).
        /// When disabled, hardware cursors stay pinned to their clean base frame and accessories stay in their calm resting pose.
        /// </summary>
        public bool SetAnimationsEnabled(bool enabled, bool persist = true)
        {
            if (_disposed)
                return false;

            if (_animationsEnabled == enabled)
            {
                if (persist)
                    SavePreferences();
                return true;
            }

            _animationsEnabled = enabled;
            _accessoryPresenter?.SetAnimationsEnabled(_animationsEnabled);
            if (persist)
                SavePreferences();

            if (_hardwareStyleApplied && _activeFrames != null && _activeFrames.Length > 0 && _activeFrames[0] != null)
            {
                _pointerStationarySeconds = 0f;
                _isPointerIdle = false;
                _activeFrameIndex = 0;
                _animationTimer = 0f;
                _isAnimating = _animationsEnabled && CursorCatalogAsset.HasValidAnimation(_activeFrames, _activeFrameInterval);
                try
                {
                    _hardwareBackend.SetCursor(_activeFrames[0], _activeHotspot, CursorMode.Auto);
                    _lastAppliedFrame = _activeFrames[0];
                }
                catch (Exception ex)
                {
                    _isAnimating = false;
                    ResetHardwareCursorOnly();
                    LogApplyFailureOnce(ex.Message);
                }
            }

            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Enables or disables elastic tether/follow physics on the cursor accessory independently of sprite frame animations.
        /// </summary>
        public bool SetAccessoryElasticityEnabled(bool enabled, bool persist = true)
        {
            if (_disposed)
                return false;

            if (_accessoryElasticityEnabled == enabled)
            {
                if (persist)
                    SavePreferences();
                return true;
            }

            _accessoryElasticityEnabled = enabled;
            _accessoryPresenter?.SetElasticityEnabled(_accessoryElasticityEnabled);
            if (persist)
                SavePreferences();

            Changed?.Invoke();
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
        /// Call from the host's Update loop (or pass a <see cref="CursorPointerSample"/> via the 2-argument overload
        /// to enable stationary pointer idle animations).
        /// </summary>
        public void Tick(float unscaledDeltaTime)
        {
            Tick(unscaledDeltaTime, default);
        }

        /// <summary>
        /// Advances multi-frame hardware cursor animation and optional stationary pointer idle animation
        /// using unscaled realtime delta and the current pointer sample.
        /// </summary>
        public void Tick(float unscaledDeltaTime, CursorPointerSample pointerSample)
        {
            if (!CanAdvanceCursorTick(unscaledDeltaTime))
                return;

            if (UpdatePointerIdleState(unscaledDeltaTime, pointerSample))
                return;

            if (!_isAnimating)
                return;

            Texture2D[] currentFrames = _isPointerIdle && _idleFrames.Length > 0 ? _idleFrames : _activeFrames;
            float currentInterval = _isPointerIdle && _idleFrames.Length > 0 ? _idleFrameInterval : _activeFrameInterval;

            if (currentFrames == null || currentFrames.Length < 2 ||
                currentInterval < CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)
            {
                _isAnimating = false;
                return;
            }

            _animationTimer += unscaledDeltaTime;
            if (_animationTimer < currentInterval)
                return;

            int steps = (int)(_animationTimer / currentInterval);
            _animationTimer -= steps * currentInterval;
            _activeFrameIndex = (_activeFrameIndex + steps) % currentFrames.Length;

            Texture2D frame = currentFrames[_activeFrameIndex];
            if (frame == null)
            {
                _isAnimating = false;
                LogAnimationFallbackOnce(_effectiveStyleId);
                return;
            }

            if (ReferenceEquals(frame, _lastAppliedFrame))
                return;

            try
            {
                _hardwareBackend.SetCursor(frame, _activeHotspot, CursorMode.Auto);
                _lastAppliedFrame = frame;
            }
            catch (Exception ex)
            {
                _isAnimating = false;
                ResetHardwareCursorOnly();
                LogApplyFailureOnce(ex.Message);
            }
        }

        private bool CanAdvanceCursorTick(float unscaledDeltaTime)
        {
            if (_disposed || _quitting || !_hardwareStyleApplied || !_animationsEnabled)
                return false;
            if (_ownsVisibilityHidden || _stateStack.ShouldSuspendCustomCursor || _stateStack.ActiveState == CursorSemanticState.Hidden)
                return false;
            return !float.IsNaN(unscaledDeltaTime) && !float.IsInfinity(unscaledDeltaTime) && unscaledDeltaTime > 0f;
        }

        /// <summary>
        /// Triggers radial particle click burst and accessory click reaction if active.
        /// </summary>
        public void NotifyPrimaryClick(Vector2 screenPosition)
        {
            if (_disposed || _quitting || !IsFeatureEnabled || _stateStack.ShouldSuspendCustomCursor)
                return;

            _pointerStationarySeconds = 0f;
            if (_isPointerIdle)
                SwitchPointerIdleMode(false);

            if (_particlePresenter != null && _particlePresenter.IsPlaying)
                _particlePresenter.TriggerClickBurst(screenPosition);

            if (_accessoryPresenter != null && _accessoryPresenter.IsShowing)
                _accessoryPresenter.TriggerClick();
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

        public IReadOnlyList<CursorOptionView> GetAccessoryOptions(string languageCode, bool includeLocked = true)
        {
            if (!TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false) ||
                catalog.Accessories.Count == 0)
            {
                return Array.Empty<CursorOptionView>();
            }

            var result = new List<CursorOptionView>(catalog.Accessories.Count);
            for (int i = 0; i < catalog.Accessories.Count; i++)
            {
                CursorAccessoryEntry entry = catalog.Accessories[i];
                CursorUnlockStatus unlock = EvaluateAccessoryUnlock(entry, languageCode);
                if (!includeLocked && !unlock.IsUnlocked)
                    continue;

                result.Add(new CursorOptionView(
                    entry.Id,
                    entry.GetDisplayName(languageCode),
                    unlock.IsUnlocked,
                    unlock.LockReason,
                    entry.IsDisabledAccessory || entry.FollowActiveCursorStyle,
                    entry.Category,
                    entry.PreviewAssetKey));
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

        public string GetEffectiveAccessoryDisplayName(string languageCode)
        {
            if (TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false) &&
                catalog.TryGetAccessory(_effectiveAccessoryId, out CursorAccessoryEntry entry))
            {
                return entry.GetDisplayName(languageCode);
            }

            return _effectiveAccessoryId ?? string.Empty;
        }

        public string GetTabSettingTitle(string languageCode)
        {
            return TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false)
                ? catalog.GetTabSettingTitle(languageCode)
                : "Cursor";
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

        public string GetAccessorySettingTitle(string languageCode)
        {
            return TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false)
                ? catalog.GetAccessorySettingTitle(languageCode)
                : "Cursor Accessory";
        }

        public string GetAnimationSettingTitle(string languageCode)
        {
            return TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false)
                ? catalog.GetAnimationSettingTitle(languageCode)
                : "Cursor Animation";
        }

        public string GetElasticitySettingTitle(string languageCode)
        {
            return TryGetValidatedCatalog(out CursorCatalogAsset catalog, logFailure: false)
                ? catalog.GetElasticitySettingTitle(languageCode)
                : "Accessory Physics";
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
                   $"accessory={_effectiveAccessoryId} (selected={_selectedAccessoryId}, showing={IsAccessoryShowing}, motion={AccessoryMotionState}), " +
                   $"particle={_effectiveParticlePresetId} (selected={_selectedParticlePresetId}), " +
                   $"animations={_animationsEnabled}, elasticity={_accessoryElasticityEnabled}, state={_stateStack.ActiveState}, pointerIdle={_isPointerIdle}, particlesPlaying={AreParticlesPlaying}.";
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

            if (catalog.Accessories.Count > 0 &&
                (string.IsNullOrWhiteSpace(_selectedAccessoryId) ||
                 !catalog.TryGetAccessory(_selectedAccessoryId, out _)))
            {
                _selectedAccessoryId = !string.IsNullOrWhiteSpace(catalog.DefaultAccessoryId)
                    ? catalog.DefaultAccessoryId
                    : catalog.Accessories[0].Id;
            }
        }

        private void SavePreferences()
        {
            _settingsStore?.Save(new CursorPreferences(
                _selectedStyleId,
                _selectedParticlePresetId,
                _selectedAccessoryId,
                _animationsEnabled,
                _accessoryElasticityEnabled));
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
                HideAccessory();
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
                HideAccessory();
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
            ApplyEffectiveAccessory(catalog, effectiveStyle);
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
            IReadOnlyList<Texture2D> directIdleFrames = style.DirectIdleFrames;
            IReadOnlyList<string> idleAssetKeys = style.IdleFrameAssetKeys;
            Vector2 hotspot = style.Hotspot;
            float frameInterval = style.FrameInterval;
            float idleDelaySeconds = Mathf.Max(0.2f, style.IdleDelaySeconds);
            float idleFrameInterval = style.IdleFrameInterval;
            string cacheKey = style.Id;

            if (style.TryGetStateOverride(state, out CursorStateFrameOverride stateOverride))
            {
                directFrames = stateOverride.DirectFrames;
                assetKeys = stateOverride.FrameAssetKeys;
                directIdleFrames = Array.Empty<Texture2D>();
                idleAssetKeys = Array.Empty<string>();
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
                ApplyFramesToBackend(_activeFrames, _idleFrames, hotspot, frameInterval, idleDelaySeconds, idleFrameInterval, cacheKey);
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

                Texture2D[] idleCopy = ExtractMatchingFrames(directIdleFrames, baseFrame);

                _loadedStyleCacheKey = cacheKey;
                _activeFrames = framesCopy.ToArray();
                _idleFrames = idleCopy;
                ApplyFramesToBackend(_activeFrames, _idleFrames, hotspot, frameInterval, idleDelaySeconds, idleFrameInterval, style.Id);
                return;
            }

            if (_assetProvider == null || assetKeys == null || assetKeys.Count == 0 || string.IsNullOrWhiteSpace(assetKeys[0]))
            {
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"style '{style.Id}' has no direct textures and no asset provider/keys");
                return;
            }

            BeginAsyncStyleLoad(cacheKey, style.Id, assetKeys, idleAssetKeys, hotspot, frameInterval, idleDelaySeconds, idleFrameInterval);
        }

        private void BeginAsyncStyleLoad(
            string cacheKey,
            string styleId,
            IReadOnlyList<string> assetKeys,
            IReadOnlyList<string> idleAssetKeys,
            Vector2 hotspot,
            float frameInterval,
            float idleDelaySeconds,
            float idleFrameInterval)
        {
            CancelPendingStyleLoad();
            int version = ++_styleLoadVersion;
            _loadingStyleCacheKey = cacheKey;
            _styleLoadCts = new CancellationTokenSource();
            CancellationToken token = _styleLoadCts.Token;

            _ = LoadStyleFramesAsync(version, cacheKey, styleId, assetKeys, idleAssetKeys, hotspot, frameInterval, idleDelaySeconds, idleFrameInterval, token);
        }

        private async Task LoadStyleFramesAsync(
            int loadVersion,
            string cacheKey,
            string styleId,
            IReadOnlyList<string> assetKeys,
            IReadOnlyList<string> idleAssetKeys,
            Vector2 hotspot,
            float frameInterval,
            float idleDelaySeconds,
            float idleFrameInterval,
            CancellationToken token)
        {
            CursorLoadedFramesResult result = null;
            CursorLoadedFramesResult idleResult = null;
            try
            {
                result = await _assetProvider.LoadCursorFramesAsync(assetKeys, token);
                if (result != null && result.HasValidBaseFrame &&
                    idleAssetKeys != null && idleAssetKeys.Count > 0 && !string.IsNullOrWhiteSpace(idleAssetKeys[0]))
                {
                    idleResult = await _assetProvider.LoadCursorFramesAsync(idleAssetKeys, token);
                }
            }
            catch (OperationCanceledException)
            {
                result?.Dispose();
                idleResult?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                result?.Dispose();
                idleResult?.Dispose();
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
                idleResult?.Dispose();
                return;
            }

            _loadingStyleCacheKey = string.Empty;
            if (result == null || !result.HasValidBaseFrame)
            {
                result?.Dispose();
                idleResult?.Dispose();
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"{styleId} failed to load base cursor frame");
                return;
            }

            Texture2D baseFrame = result.Frames[0];
            if (!CursorCatalogAsset.IsHotspotWithinFrame(hotspot, baseFrame))
            {
                result.Dispose();
                idleResult?.Dispose();
                ResetHardwareCursorOnly();
                LogApplyFailureOnce($"{styleId} hotspot is outside loaded base frame");
                return;
            }

            Texture2D[] idleFrames = Array.Empty<Texture2D>();
            if (idleResult != null && idleResult.HasValidBaseFrame)
            {
                idleFrames = ExtractMatchingFrames(idleResult.Frames, baseFrame);
                if (idleFrames.Length == 0)
                {
                    idleResult.Dispose();
                    idleResult = null;
                }
            }
            else
            {
                idleResult?.Dispose();
                idleResult = null;
            }

            ReleaseActiveFramesLease();
            _activeFramesLease = result;
            _idleFramesLease = idleResult;
            _loadedStyleCacheKey = cacheKey;

            Texture2D[] framesToUse = result.Frames;
            if (result.AnimationIncomplete || (framesToUse.Length > 1 && !CursorCatalogAsset.HasValidAnimation(framesToUse, frameInterval)))
            {
                framesToUse = new[] { baseFrame };
                LogAnimationFallbackOnce(styleId);
            }

            _activeFrames = framesToUse;
            _idleFrames = idleFrames;
            ApplyFramesToBackend(_activeFrames, _idleFrames, hotspot, frameInterval, idleDelaySeconds, idleFrameInterval, styleId);
        }

        private void ApplyFramesToBackend(
            Texture2D[] frames,
            Texture2D[] idleFrames,
            Vector2 hotspot,
            float frameInterval,
            float idleDelaySeconds,
            float idleFrameInterval,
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
                _lastAppliedFrame = baseFrame;
                _hardwareStyleApplied = true;
                _activeHotspot = hotspot;
                _activeFrameInterval = frameInterval;
                _idleFrames = idleFrames ?? Array.Empty<Texture2D>();
                _idleDelaySeconds = Mathf.Max(0.2f, idleDelaySeconds);
                _idleFrameInterval = Mathf.Max(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds, idleFrameInterval);
                _activeFrameIndex = 0;
                _animationTimer = 0f;
                _isPointerIdle = false;
                _pointerStationarySeconds = 0f;
                bool hasValidAnim = CursorCatalogAsset.HasValidAnimation(frames, frameInterval);
                _isAnimating = _animationsEnabled && hasValidAnim;
                if (!hasValidAnim && frames.Length > 1)
                    LogAnimationFallbackOnce(styleLabel);
            }
            catch (Exception ex)
            {
                ResetHardwareCursorOnly();
                LogApplyFailureOnce(ex.Message);
            }
        }

        private bool UpdatePointerIdleState(float unscaledDeltaTime, CursorPointerSample pointerSample)
        {
            if (_idleFrames == null || _idleFrames.Length == 0)
            {
                _pointerStationarySeconds = 0f;
                _isPointerIdle = false;
                return false;
            }

            if (!pointerSample.IsAvailable)
            {
                _hasLastPointerSample = false;
                _pointerStationarySeconds = 0f;
                if (_isPointerIdle)
                {
                    SwitchPointerIdleMode(false);
                    return true;
                }
                return false;
            }

            if (pointerSample.PrimaryPressedThisFrame)
            {
                _hasLastPointerSample = true;
                _lastPointerScreenPosition = pointerSample.ScreenPosition;
                _pointerStationarySeconds = 0f;
                if (_isPointerIdle)
                {
                    SwitchPointerIdleMode(false);
                    return true;
                }
                return false;
            }

            if (!_hasLastPointerSample)
            {
                _hasLastPointerSample = true;
                _lastPointerScreenPosition = pointerSample.ScreenPosition;
                return false;
            }

            float moveDist = Vector2.Distance(pointerSample.ScreenPosition, _lastPointerScreenPosition);
            _lastPointerScreenPosition = pointerSample.ScreenPosition;

            if (moveDist < PointerStationaryPixelThreshold)
                _pointerStationarySeconds += unscaledDeltaTime;
            else
                _pointerStationarySeconds = 0f;

            bool shouldBeIdle = _pointerStationarySeconds >= _idleDelaySeconds;
            if (shouldBeIdle != _isPointerIdle)
            {
                SwitchPointerIdleMode(shouldBeIdle);
                return true;
            }

            return false;
        }

        private void SwitchPointerIdleMode(bool idle)
        {
            _isPointerIdle = _animationsEnabled && idle && _idleFrames != null && _idleFrames.Length > 0;
            Texture2D[] seq = _isPointerIdle ? _idleFrames : _activeFrames;
            float interval = _isPointerIdle ? _idleFrameInterval : _activeFrameInterval;
            if (seq == null || seq.Length == 0 || seq[0] == null)
                return;

            _activeFrameIndex = 0;
            _animationTimer = 0f;
            _isAnimating = _animationsEnabled && CursorCatalogAsset.HasValidAnimation(seq, interval);
            try
            {
                _hardwareBackend.SetCursor(seq[0], _activeHotspot, CursorMode.Auto);
                _lastAppliedFrame = seq[0];
            }
            catch (Exception ex)
            {
                _isAnimating = false;
                ResetHardwareCursorOnly();
                LogApplyFailureOnce(ex.Message);
            }
        }

        private static Texture2D[] ExtractMatchingFrames(IReadOnlyList<Texture2D> source, Texture2D baseFrame)
        {
            if (source == null || source.Count == 0 || baseFrame == null)
                return Array.Empty<Texture2D>();

            var list = new List<Texture2D>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                Texture2D f = source[i];
                if (f != null && f.width == baseFrame.width && f.height == baseFrame.height)
                    list.Add(f);
            }

            return list.Count > 0 ? list.ToArray() : Array.Empty<Texture2D>();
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
                ApplyParticleSpriteAsset(resolved);
                return;
            }

            CancelPendingParticleLoad();
            ReleaseActiveParticleSpriteLease();
            StartParticlePresenter(resolved.Profile, null);
        }

        private void ApplyParticleSpriteAsset(CursorParticleEntry resolved)
        {
            if (string.Equals(_loadedParticleSpriteKey, resolved.SpriteAssetKey, StringComparison.Ordinal) &&
                _loadedParticleSprite != null)
            {
                StartParticlePresenter(resolved.Profile, _loadedParticleSprite);
                return;
            }

            if (string.Equals(_loadingParticleSpriteKey, resolved.SpriteAssetKey, StringComparison.Ordinal) &&
                _particleLoadCts != null && !_particleLoadCts.IsCancellationRequested)
            {
                return;
            }

            ReleaseActiveParticleSpriteLease();
            // Start immediately with fallback shape so there is zero dead gap, then swap sprite when loaded.
            StartParticlePresenter(resolved.Profile, null);
            BeginAsyncParticleSpriteLoad(resolved.SpriteAssetKey, resolved.Profile);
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
            _loadingParticleSpriteKey = spriteAssetKey ?? string.Empty;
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

            _loadingParticleSpriteKey = string.Empty;
            if (result == null || result.Sprite == null)
            {
                result?.Dispose();
                ReleaseActiveParticleSpriteLease();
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

        private void ApplyEffectiveAccessory(CursorCatalogAsset catalog, CursorStyleEntry effectiveStyle)
        {
            if (_accessoryPresenter == null || catalog.Accessories.Count == 0)
            {
                _effectiveAccessoryId = string.Empty;
                HideAccessory();
                return;
            }

            CursorAccessoryEntry selected = ResolveSelectedUnlockedAccessory(catalog);
            _effectiveAccessoryId = selected != null ? selected.Id : string.Empty;

            if (selected == null || selected.IsDisabledAccessory)
            {
                HideAccessory();
                return;
            }

            CursorAccessoryEntry resolved = selected;
            if (selected.FollowActiveCursorStyle)
            {
                if (effectiveStyle == null ||
                    string.IsNullOrWhiteSpace(effectiveStyle.DefaultAccessoryId) ||
                    !catalog.TryGetAccessory(effectiveStyle.DefaultAccessoryId, out CursorAccessoryEntry paired) ||
                    paired.IsDisabledAccessory ||
                    paired.FollowActiveCursorStyle ||
                    !IsAccessoryUnlocked(paired, string.Empty))
                {
                    HideAccessory();
                    return;
                }

                resolved = paired;
            }

            if (resolved.Profile == null || !resolved.Profile.Enabled)
            {
                HideAccessory();
                return;
            }

            string cacheKey = resolved.Id;
            if (_accessoryPresenter.IsShowing &&
                string.Equals(_appliedAccessoryCacheKey, cacheKey, StringComparison.Ordinal))
            {
                return;
            }

            if (string.Equals(_loadingAccessoryCacheKey, cacheKey, StringComparison.Ordinal))
                return;

            if (resolved.HasDirectBaseFrame)
            {
                CancelPendingAccessoryLoad();
                ReleaseActiveAccessoryLeases();
                ShowAccessoryPresenter(
                    cacheKey,
                    resolved.Profile,
                    CopySprites(resolved.DirectFrames),
                    CopySprites(resolved.DirectIdleFrames),
                    CopySprites(resolved.DirectClickFrames));
                return;
            }

            if (resolved.HasAssetKeyBaseFrame && _assetProvider != null)
            {
                BeginAsyncAccessoryLoad(cacheKey, resolved);
                return;
            }

            HideAccessory();
            LogAccessoryFailureOnce($"accessory '{resolved.Id}' has no direct sprites and no asset provider/keys");
        }

        private CursorAccessoryEntry ResolveSelectedUnlockedAccessory(CursorCatalogAsset catalog)
        {
            if (catalog.TryGetAccessory(_selectedAccessoryId, out CursorAccessoryEntry selected) &&
                IsAccessoryUnlocked(selected, string.Empty))
            {
                return selected;
            }

            if (!string.IsNullOrWhiteSpace(catalog.DefaultAccessoryId) &&
                catalog.TryGetAccessory(catalog.DefaultAccessoryId, out CursorAccessoryEntry defaultAcc) &&
                IsAccessoryUnlocked(defaultAcc, string.Empty))
            {
                return defaultAcc;
            }

            if (catalog.TryGetDisabledAccessory(out CursorAccessoryEntry disabled))
                return disabled;

            return null;
        }

        private void BeginAsyncAccessoryLoad(string cacheKey, CursorAccessoryEntry entry)
        {
            CancelPendingAccessoryLoad();
            int version = ++_accessoryLoadVersion;
            _loadingAccessoryCacheKey = cacheKey;
            _accessoryLoadCts = new CancellationTokenSource();
            CancellationToken token = _accessoryLoadCts.Token;

            _ = LoadAccessorySpritesAsync(
                version,
                cacheKey,
                entry.Profile,
                entry.FrameAssetKeys,
                entry.IdleFrameAssetKeys,
                entry.ClickFrameAssetKeys,
                token);
        }

        private async Task LoadAccessorySpritesAsync(
            int loadVersion,
            string cacheKey,
            CursorAccessoryProfile profile,
            IReadOnlyList<string> activeKeys,
            IReadOnlyList<string> idleKeys,
            IReadOnlyList<string> clickKeys,
            CancellationToken token)
        {
            CursorLoadedSpritesResult activeResult = null;
            CursorLoadedSpritesResult idleResult = null;
            CursorLoadedSpritesResult clickResult = null;
            try
            {
                activeResult = await _assetProvider.LoadAccessorySpritesAsync(activeKeys, token);
                if (activeResult != null && activeResult.HasValidBaseSprite)
                {
                    if (HasAnyNonEmptyKey(idleKeys))
                        idleResult = await _assetProvider.LoadAccessorySpritesAsync(idleKeys, token);
                    if (HasAnyNonEmptyKey(clickKeys))
                        clickResult = await _assetProvider.LoadAccessorySpritesAsync(clickKeys, token);
                }
            }
            catch (OperationCanceledException)
            {
                activeResult?.Dispose();
                idleResult?.Dispose();
                clickResult?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                activeResult?.Dispose();
                idleResult?.Dispose();
                clickResult?.Dispose();
                if (IsCurrentAccessoryLoad(loadVersion, cacheKey))
                {
                    _loadingAccessoryCacheKey = string.Empty;
                    HideAccessory();
                    LogAccessoryFailureOnce(ex.Message);
                }
                return;
            }

            if (!IsCurrentAccessoryLoad(loadVersion, cacheKey))
            {
                activeResult?.Dispose();
                idleResult?.Dispose();
                clickResult?.Dispose();
                return;
            }

            _loadingAccessoryCacheKey = string.Empty;
            if (activeResult == null || !activeResult.HasValidBaseSprite)
            {
                activeResult?.Dispose();
                idleResult?.Dispose();
                clickResult?.Dispose();
                HideAccessory();
                LogAccessoryFailureOnce($"accessory '{cacheKey}' failed to load base sprite");
                return;
            }

            if (idleResult != null && !idleResult.HasValidBaseSprite)
            {
                idleResult.Dispose();
                idleResult = null;
            }

            if (clickResult != null && !clickResult.HasValidBaseSprite)
            {
                clickResult.Dispose();
                clickResult = null;
            }

            ReleaseActiveAccessoryLeases();
            _activeAccessoryActiveLease = activeResult;
            _activeAccessoryIdleLease = idleResult;
            _activeAccessoryClickLease = clickResult;

            ShowAccessoryPresenter(
                cacheKey,
                profile,
                activeResult.Sprites,
                idleResult?.Sprites,
                clickResult?.Sprites);
        }

        private void ShowAccessoryPresenter(
            string cacheKey,
            CursorAccessoryProfile profile,
            Sprite[] activeFrames,
            Sprite[] idleFrames,
            Sprite[] clickFrames)
        {
            try
            {
                _accessoryPresenter?.SetAnimationsEnabled(_animationsEnabled);
                _accessoryPresenter?.SetElasticityEnabled(_accessoryElasticityEnabled);
                _accessoryPresenter?.Show(profile, activeFrames, idleFrames, clickFrames);
                _appliedAccessoryCacheKey = cacheKey;
            }
            catch (Exception ex)
            {
                HideAccessory();
                LogAccessoryFailureOnce(ex.Message);
            }
        }

        private void HideAccessory()
        {
            CancelPendingAccessoryLoad();
            _appliedAccessoryCacheKey = string.Empty;
            _accessoryPresenter?.Hide();
            ReleaseActiveAccessoryLeases();
        }

        private void ResetHardwareCursorOnly()
        {
            CancelPendingStyleLoad();
            _isAnimating = false;
            _isPointerIdle = false;
            _hasLastPointerSample = false;
            _pointerStationarySeconds = 0f;
            _hardwareStyleApplied = false;
            _lastAppliedFrame = null;
            _activeFrameIndex = 0;
            _animationTimer = 0f;
            _activeFrames = Array.Empty<Texture2D>();
            _idleFrames = Array.Empty<Texture2D>();
            _loadedStyleCacheKey = string.Empty;
            _loadingStyleCacheKey = string.Empty;
            _hardwareBackend.RestoreSystemCursor();
            ReleaseActiveFramesLease();
        }

        private void ResetToSystemCursorAndStopParticles()
        {
            ResetHardwareCursorOnly();
            StopParticles();
            HideAccessory();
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
            _loadingParticleSpriteKey = string.Empty;
            if (_particleLoadCts != null)
            {
                _particleLoadCts.Cancel();
                _particleLoadCts.Dispose();
                _particleLoadCts = null;
            }
        }

        private void CancelPendingAccessoryLoad()
        {
            _accessoryLoadVersion++;
            _loadingAccessoryCacheKey = string.Empty;
            if (_accessoryLoadCts != null)
            {
                _accessoryLoadCts.Cancel();
                _accessoryLoadCts.Dispose();
                _accessoryLoadCts = null;
            }
        }

        private void ReleaseActiveFramesLease()
        {
            _activeFramesLease?.Dispose();
            _activeFramesLease = null;
            _idleFramesLease?.Dispose();
            _idleFramesLease = null;
        }

        private void ReleaseActiveParticleSpriteLease()
        {
            _activeParticleSpriteLease?.Dispose();
            _activeParticleSpriteLease = null;
            _loadedParticleSpriteKey = string.Empty;
            _loadedParticleSprite = null;
        }

        private void ReleaseActiveAccessoryLeases()
        {
            _activeAccessoryActiveLease?.Dispose();
            _activeAccessoryActiveLease = null;
            _activeAccessoryIdleLease?.Dispose();
            _activeAccessoryIdleLease = null;
            _activeAccessoryClickLease?.Dispose();
            _activeAccessoryClickLease = null;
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

        private bool IsCurrentAccessoryLoad(int version, string cacheKey)
        {
            return !_disposed &&
                   !_quitting &&
                   IsFeatureEnabled &&
                   !_stateStack.ShouldSuspendCustomCursor &&
                   _stateStack.ActiveState != CursorSemanticState.Hidden &&
                   _accessoryLoadVersion == version &&
                   string.Equals(_loadingAccessoryCacheKey, cacheKey, StringComparison.Ordinal);
        }

        private bool IsStyleUnlocked(CursorStyleEntry entry, string languageCode) =>
            EvaluateStyleUnlock(entry, languageCode).IsUnlocked;

        private bool IsParticleUnlocked(CursorParticleEntry entry, string languageCode) =>
            EvaluateParticleUnlock(entry, languageCode).IsUnlocked;

        private bool IsAccessoryUnlocked(CursorAccessoryEntry entry, string languageCode) =>
            EvaluateAccessoryUnlock(entry, languageCode).IsUnlocked;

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

        private CursorUnlockStatus EvaluateAccessoryUnlock(CursorAccessoryEntry entry, string languageCode)
        {
            if (entry == null)
                return CursorUnlockStatus.Locked();
            if (entry.IsDisabledAccessory || entry.FollowActiveCursorStyle ||
                entry.UnlockRule == null || !entry.UnlockRule.RequiresEvaluation)
            {
                return CursorUnlockStatus.Unlocked;
            }

            return _unlockEvaluator.EvaluateAccessory(entry, languageCode);
        }

        private static bool HasAnyNonEmptyKey(IReadOnlyList<string> keys)
        {
            if (keys == null || keys.Count == 0)
                return false;
            for (int i = 0; i < keys.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(keys[i]))
                    return true;
            }
            return false;
        }

        private static Sprite[] CopySprites(IReadOnlyList<Sprite> source)
        {
            if (source == null || source.Count == 0)
                return Array.Empty<Sprite>();
            var list = new List<Sprite>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null)
                    list.Add(source[i]);
            }
            return list.Count > 0 ? list.ToArray() : Array.Empty<Sprite>();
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

        private void LogAccessoryFailureOnce(string reason)
        {
            if (_accessoryFailureLogged) return;
            _accessoryFailureLogged = true;
            _logWarning($"[ZeroEngine.Display.Cursor] Cursor accessory unavailable ({reason}); keeping hardware cursor.");
        }
    }
}
