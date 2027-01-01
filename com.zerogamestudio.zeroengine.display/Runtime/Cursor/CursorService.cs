using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Display
{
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
        private readonly AsyncLoadSlot _styleSlot = new AsyncLoadSlot();
        private readonly AsyncLoadSlot _particleSlot = new AsyncLoadSlot();
        private readonly AsyncLoadSlot _accessorySlot = new AsyncLoadSlot();

        private CursorCatalogAsset _catalog;
        private bool _enabledByDefault, _initialized, _quitting, _disposed, _ownsVisibilityHidden;
        private bool? _featureEnabledOverride;
        private string _selectedStyleId = string.Empty, _selectedParticlePresetId = string.Empty, _selectedAccessoryId = string.Empty;
        private string _effectiveStyleId = string.Empty, _effectiveParticlePresetId = string.Empty, _effectiveAccessoryId = string.Empty;
        private bool _animationsEnabled = true, _accessoryElasticityEnabled = true;

        // Hardware cursor runtime state
        private CursorLoadedFramesResult _activeFramesLease, _idleFramesLease;
        private string _loadedStyleCacheKey = string.Empty;
        private Texture2D[] _activeFrames = Array.Empty<Texture2D>(), _idleFrames = Array.Empty<Texture2D>();
        private Vector2 _activeHotspot, _lastPointerScreenPosition;
        private float _activeFrameInterval, _idleDelaySeconds = 2.5f, _idleFrameInterval = 0.24f, _animationTimer, _pointerStationarySeconds;
        private int _activeFrameIndex;
        private bool _isAnimating, _isPointerIdle, _hasLastPointerSample, _hardwareStyleApplied;
        private Texture2D _lastAppliedFrame;

        // Particle & accessory leases
        private CursorLoadedSpriteResult _activeParticleSpriteLease;
        private string _loadedParticleSpriteKey = string.Empty;
        private Sprite _loadedParticleSprite;
        private CursorLoadedSpritesResult _activeAccessoryActiveLease, _activeAccessoryIdleLease, _activeAccessoryClickLease;
        private string _appliedAccessoryCacheKey = string.Empty;

        // One-shot diagnostic latches
        private bool _catalogFailureLogged, _applyFailureLogged, _animationFallbackLogged, _particleFailureLogged, _accessoryFailureLogged;

        public CursorService(
            IHardwareCursorBackend hardwareBackend = null, ICursorAssetProvider assetProvider = null,
            ICursorSettingsStore settingsStore = null, ICursorUnlockEvaluator unlockEvaluator = null,
            ICursorParticlePresenter particlePresenter = null, bool enabledByDefault = true,
            Action<string> logWarning = null, ICursorAccessoryPresenter accessoryPresenter = null)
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
        public bool IsFeatureEnabled => !_disposed && !_quitting && TryGetValidatedCatalog(out _, false) && ResolveFeatureEnabled(_hardwareBackend.IsSupported, _enabledByDefault, _featureEnabledOverride);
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
        public CursorAccessoryMotionState AccessoryMotionState => _accessoryPresenter != null ? _accessoryPresenter.CurrentMotionState : CursorAccessoryMotionState.Active;

        public static bool ResolveFeatureEnabled(bool desktopSupported, bool enabledByDefault, bool? sessionOverride) =>
            desktopSupported && (sessionOverride ?? enabledByDefault);

        public void Initialize(CursorCatalogAsset catalog, bool? enabledByDefault = null)
        {
            if (_disposed) return;
            bool previousAvailable = IsFeatureEnabled;
            _catalog = catalog;
            if (enabledByDefault.HasValue) _enabledByDefault = enabledByDefault.Value;

            if (!_initialized)
            {
                _initialized = true;
                if (_settingsStore != null && _settingsStore.TryLoad(out CursorPreferences saved))
                {
                    if (!string.IsNullOrWhiteSpace(saved.StyleId)) _selectedStyleId = saved.StyleId;
                    if (!string.IsNullOrWhiteSpace(saved.ParticlePresetId)) _selectedParticlePresetId = saved.ParticlePresetId;
                    if (!string.IsNullOrWhiteSpace(saved.AccessoryId)) _selectedAccessoryId = saved.AccessoryId;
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
            if (_enabledByDefault == enabled) return;
            bool prev = IsFeatureEnabled;
            _enabledByDefault = enabled;
            Reconcile();
            NotifyAvailabilityIfChanged(prev);
        }

        public void SetFeatureEnabledOverride(bool? enabledOverride)
        {
            if (_featureEnabledOverride == enabledOverride) return;
            bool prev = IsFeatureEnabled;
            _featureEnabledOverride = enabledOverride;
            Reconcile();
            NotifyAvailabilityIfChanged(prev);
        }

        public bool SelectStyle(string styleId, bool persist = true, bool allowLocked = false)
        {
            if (_disposed || !TryGetValidatedCatalog(out var catalog, true) || !catalog.TryGetStyle(styleId, out var entry)) return false;
            if (!allowLocked && !EvaluateStyleUnlock(entry, string.Empty).IsUnlocked) return false;
            _selectedStyleId = entry.Id;
            if (persist) SavePreferences();
            Reconcile();
            return true;
        }

        public bool SelectParticlePreset(string presetId, bool persist = true, bool allowLocked = false)
        {
            if (_disposed || !TryGetValidatedCatalog(out var catalog, true) || !catalog.TryGetParticlePreset(presetId, out var entry)) return false;
            if (!allowLocked && !EvaluateParticleUnlock(entry, string.Empty).IsUnlocked) return false;
            _selectedParticlePresetId = entry.Id;
            if (persist) SavePreferences();
            Reconcile();
            return true;
        }

        public bool SelectAccessory(string accessoryId, bool persist = true, bool allowLocked = false)
        {
            if (_disposed || !TryGetValidatedCatalog(out var catalog, true) || !catalog.TryGetAccessory(accessoryId, out var entry)) return false;
            if (!allowLocked && !EvaluateAccessoryUnlock(entry, string.Empty).IsUnlocked) return false;
            _selectedAccessoryId = entry.Id;
            if (persist) SavePreferences();
            Reconcile();
            return true;
        }

        public bool SetAnimationsEnabled(bool enabled, bool persist = true)
        {
            if (_disposed) return false;
            if (_animationsEnabled == enabled) { if (persist) SavePreferences(); return true; }

            _animationsEnabled = enabled;
            _accessoryPresenter?.SetAnimationsEnabled(_animationsEnabled);
            if (persist) SavePreferences();

            if (_hardwareStyleApplied && _activeFrames != null && _activeFrames.Length > 0 && _activeFrames[0] != null)
            {
                _pointerStationarySeconds = 0f;
                _isPointerIdle = false;
                _activeFrameIndex = 0;
                _animationTimer = 0f;
                _isAnimating = _animationsEnabled && CursorCatalogAsset.HasValidAnimation(_activeFrames, _activeFrameInterval);
                ApplyHardwareTexture(_activeFrames[0]);
            }

            Changed?.Invoke();
            return true;
        }

        public bool SetAccessoryElasticityEnabled(bool enabled, bool persist = true)
        {
            if (_disposed) return false;
            if (_accessoryElasticityEnabled == enabled) { if (persist) SavePreferences(); return true; }
            _accessoryElasticityEnabled = enabled;
            _accessoryPresenter?.SetElasticityEnabled(_accessoryElasticityEnabled);
            if (persist) SavePreferences();
            Changed?.Invoke();
            return true;
        }

        public void RefreshUnlockState() { if (_disposed) return; EnsureDefaultsAssigned(); Reconcile(); }
        public void SetSemanticState(string scopeKey, CursorSemanticState state, int priority = 0) { if (!_disposed && _stateStack.SetScopeState(scopeKey, state, priority)) Reconcile(); }
        public void ClearSemanticState(string scopeKey) { if (!_disposed && _stateStack.ClearScope(scopeKey)) Reconcile(); }
        public void SetHiddenByGamepad(bool hidden) { if (!_disposed && _stateStack.SetHiddenByGamepad(hidden)) Reconcile(); }
        public void OnApplicationFocus(bool focused) { if (!_disposed && _stateStack.SetFocused(focused)) Reconcile(); }
        public void SetWallpaperSuspended(bool suspended) { if (!_disposed && _stateStack.SetWallpaperSuspended(suspended)) Reconcile(); }

        public void OnApplicationQuit()
        {
            if (_quitting) return;
            bool prev = IsFeatureEnabled;
            _quitting = true;
            ResetToSystemCursorAndStopParticles();
            NotifyAvailabilityIfChanged(prev);
        }

        public void Tick(float unscaledDeltaTime) => Tick(unscaledDeltaTime, default);

        public void Tick(float unscaledDeltaTime, CursorPointerSample pointerSample)
        {
            if (!CanAdvanceCursorTick(unscaledDeltaTime) || UpdatePointerIdleState(unscaledDeltaTime, pointerSample) || !_isAnimating)
                return;

            Texture2D[] frames = _isPointerIdle && _idleFrames.Length > 0 ? _idleFrames : _activeFrames;
            float interval = _isPointerIdle && _idleFrames.Length > 0 ? _idleFrameInterval : _activeFrameInterval;
            if (frames == null || frames.Length < 2 || interval < CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)
            { _isAnimating = false; return; }

            _animationTimer += unscaledDeltaTime;
            if (_animationTimer < interval) return;

            int steps = (int)(_animationTimer / interval);
            _animationTimer -= steps * interval;
            _activeFrameIndex = (_activeFrameIndex + steps) % frames.Length;

            Texture2D frame = frames[_activeFrameIndex];
            if (frame == null) { _isAnimating = false; LogOnce(ref _animationFallbackLogged, $"'{_effectiveStyleId}' animation is incomplete; using static base frame."); return; }
            if (ReferenceEquals(frame, _lastAppliedFrame)) return;
            ApplyHardwareTexture(frame);
        }

        private bool CanAdvanceCursorTick(float dt) =>
            !_disposed && !_quitting && _hardwareStyleApplied && _animationsEnabled &&
            !_ownsVisibilityHidden && !_stateStack.ShouldSuspendCustomCursor && _stateStack.ActiveState != CursorSemanticState.Hidden &&
            CursorCatalogAsset.IsFinite(dt) && dt > 0f;

        public void NotifyPrimaryClick(Vector2 screenPosition)
        {
            if (_disposed || _quitting || !IsFeatureEnabled || _stateStack.ShouldSuspendCustomCursor) return;
            _pointerStationarySeconds = 0f;
            if (_isPointerIdle) SwitchPointerIdleMode(false);
            if (_particlePresenter != null && _particlePresenter.IsPlaying) _particlePresenter.TriggerClickBurst(screenPosition);
            if (_accessoryPresenter != null && _accessoryPresenter.IsShowing) _accessoryPresenter.TriggerClick();
        }

        public IReadOnlyList<CursorOptionView> GetStyleOptions(string languageCode, bool includeLocked = true) =>
            BuildOptions(TryGetValidatedCatalog(out var c, false) ? c.Styles : null, includeLocked,
                e => EvaluateStyleUnlock(e, languageCode),
                (e, u) => new CursorOptionView(e.Id, e.GetDisplayName(languageCode), u.IsUnlocked, u.LockReason, e.UseSystemCursor, e.Category, e.PreviewAssetKey));

        public IReadOnlyList<CursorOptionView> GetParticleOptions(string languageCode, bool includeLocked = true) =>
            BuildOptions(TryGetValidatedCatalog(out var c, false) ? c.ParticlePresets : null, includeLocked,
                e => EvaluateParticleUnlock(e, languageCode),
                (e, u) => new CursorOptionView(e.Id, e.GetDisplayName(languageCode), u.IsUnlocked, u.LockReason, e.IsDisabledPreset || e.FollowActiveCursorStyle, e.Category, e.SpriteAssetKey));

        public IReadOnlyList<CursorOptionView> GetAccessoryOptions(string languageCode, bool includeLocked = true) =>
            BuildOptions(TryGetValidatedCatalog(out var c, false) ? c.Accessories : null, includeLocked,
                e => EvaluateAccessoryUnlock(e, languageCode),
                (e, u) => new CursorOptionView(e.Id, e.GetDisplayName(languageCode), u.IsUnlocked, u.LockReason, e.IsDisabledAccessory || e.FollowActiveCursorStyle, e.Category, e.PreviewAssetKey));

        private static IReadOnlyList<CursorOptionView> BuildOptions<T>(IReadOnlyList<T> source, bool includeLocked, Func<T, CursorUnlockStatus> eval, Func<T, CursorUnlockStatus, CursorOptionView> map)
        {
            if (source == null || source.Count == 0) return Array.Empty<CursorOptionView>();
            var list = new List<CursorOptionView>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                CursorUnlockStatus unlock = eval(source[i]);
                if (includeLocked || unlock.IsUnlocked) list.Add(map(source[i], unlock));
            }
            return list;
        }

        public string GetEffectiveStyleDisplayName(string lang) => TryGetValidatedCatalog(out var c, false) && c.TryGetStyle(_effectiveStyleId, out var e) ? e.GetDisplayName(lang) : (_effectiveStyleId ?? string.Empty);
        public string GetEffectiveParticleDisplayName(string lang) => TryGetValidatedCatalog(out var c, false) && c.TryGetParticlePreset(_effectiveParticlePresetId, out var e) ? e.GetDisplayName(lang) : (_effectiveParticlePresetId ?? string.Empty);
        public string GetEffectiveAccessoryDisplayName(string lang) => TryGetValidatedCatalog(out var c, false) && c.TryGetAccessory(_effectiveAccessoryId, out var e) ? e.GetDisplayName(lang) : (_effectiveAccessoryId ?? string.Empty);
        public string GetTabSettingTitle(string lang) => TryGetValidatedCatalog(out var c, false) ? c.GetTabSettingTitle(lang) : "Cursor";
        public string GetStyleSettingTitle(string lang) => TryGetValidatedCatalog(out var c, false) ? c.GetStyleSettingTitle(lang) : "Cursor Style";
        public string GetParticleSettingTitle(string lang) => TryGetValidatedCatalog(out var c, false) ? c.GetParticleSettingTitle(lang) : "Cursor Particles";
        public string GetAccessorySettingTitle(string lang) => TryGetValidatedCatalog(out var c, false) ? c.GetAccessorySettingTitle(lang) : "Cursor Accessory";
        public string GetAnimationSettingTitle(string lang) => TryGetValidatedCatalog(out var c, false) ? c.GetAnimationSettingTitle(lang) : "Cursor Animation";
        public string GetElasticitySettingTitle(string lang) => TryGetValidatedCatalog(out var c, false) ? c.GetElasticitySettingTitle(lang) : "Accessory Physics";

        public string GetDiagnosticStatus()
        {
            string ov = _featureEnabledOverride.HasValue ? _featureEnabledOverride.Value.ToString() : "unset";
            string cat = TryGetValidatedCatalog(out _, false) ? "ready" : "unavailable";
            return $"[ZeroEngine.Display.Cursor] supported={IsDesktopSupported}, catalog={cat}, default={_enabledByDefault}, override={ov}, effective={IsFeatureEnabled}, style={_effectiveStyleId} (selected={_selectedStyleId}), accessory={_effectiveAccessoryId} (selected={_selectedAccessoryId}, showing={IsAccessoryShowing}, motion={AccessoryMotionState}), particle={_effectiveParticlePresetId} (selected={_selectedParticlePresetId}), animations={_animationsEnabled}, elasticity={_accessoryElasticityEnabled}, state={_stateStack.ActiveState}, pointerIdle={_isPointerIdle}, particlesPlaying={AreParticlesPlaying}.";
        }

        public void Dispose()
        {
            if (_disposed) return;
            bool prev = IsFeatureEnabled;
            _disposed = true;
            ResetToSystemCursorAndStopParticles();
            NotifyAvailabilityIfChanged(prev);
        }

        private void EnsureDefaultsAssigned()
        {
            if (!TryGetValidatedCatalog(out var catalog, false)) return;
            if (string.IsNullOrWhiteSpace(_selectedStyleId) || !catalog.TryGetStyle(_selectedStyleId, out _)) _selectedStyleId = catalog.DefaultStyleId;
            if (catalog.ParticlePresets.Count > 0 && (string.IsNullOrWhiteSpace(_selectedParticlePresetId) || !catalog.TryGetParticlePreset(_selectedParticlePresetId, out _)))
                _selectedParticlePresetId = !string.IsNullOrWhiteSpace(catalog.DefaultParticlePresetId) ? catalog.DefaultParticlePresetId : catalog.ParticlePresets[0].Id;
            if (catalog.Accessories.Count > 0 && (string.IsNullOrWhiteSpace(_selectedAccessoryId) || !catalog.TryGetAccessory(_selectedAccessoryId, out _)))
                _selectedAccessoryId = !string.IsNullOrWhiteSpace(catalog.DefaultAccessoryId) ? catalog.DefaultAccessoryId : catalog.Accessories[0].Id;
        }

        private void SavePreferences() =>
            _settingsStore?.Save(new CursorPreferences(_selectedStyleId, _selectedParticlePresetId, _selectedAccessoryId, _animationsEnabled, _accessoryElasticityEnabled));

        private void Reconcile()
        {
            if (_disposed || _quitting || !IsFeatureEnabled || !TryGetValidatedCatalog(out var catalog, true))
            { ResetToSystemCursorAndStopParticles(); Changed?.Invoke(); return; }

            if (_stateStack.ShouldSuspendCustomCursor)
            { ResetHardwareCursorOnly(); StopParticles(); HideAccessory(); RestoreVisibilityIfOwned(); Changed?.Invoke(); return; }

            CursorSemanticState state = _stateStack.ActiveState;
            if (state == CursorSemanticState.Hidden)
            { _hardwareBackend.SetCursorVisible(false); _ownsVisibilityHidden = true; StopParticles(); HideAccessory(); Changed?.Invoke(); return; }

            RestoreVisibilityIfOwned();
            CursorStyleEntry effectiveStyle = ResolveEffectiveUnlockedStyle(catalog);
            _effectiveStyleId = effectiveStyle != null ? effectiveStyle.Id : string.Empty;

            if (effectiveStyle == null || effectiveStyle.UseSystemCursor) ResetHardwareCursorOnly();
            else ApplyHardwareStyle(effectiveStyle, state);

            ApplyEffectiveParticlePreset(catalog, effectiveStyle);
            ApplyEffectiveAccessory(catalog, effectiveStyle);
            Changed?.Invoke();
        }

        private CursorStyleEntry ResolveEffectiveUnlockedStyle(CursorCatalogAsset catalog)
        {
            if (catalog.TryGetStyle(_selectedStyleId, out var sel) && EvaluateStyleUnlock(sel, string.Empty).IsUnlocked) return sel;
            if (catalog.TryGetStyle(catalog.DefaultStyleId, out var def) && EvaluateStyleUnlock(def, string.Empty).IsUnlocked) return def;
            return catalog.TryGetSystemDefaultStyle(out var sys) ? sys : null;
        }

        private void ApplyHardwareStyle(CursorStyleEntry style, CursorSemanticState state)
        {
            IReadOnlyList<Texture2D> directFrames = style.DirectFrames, directIdle = style.DirectIdleFrames;
            IReadOnlyList<string> assetKeys = style.FrameAssetKeys, idleKeys = style.IdleFrameAssetKeys;
            Vector2 hotspot = style.Hotspot;
            float interval = style.FrameInterval, idleDelay = Mathf.Max(0.2f, style.IdleDelaySeconds), idleInterval = style.IdleFrameInterval;
            string cacheKey = style.Id;

            if (style.TryGetStateOverride(state, out var so))
            {
                directFrames = so.DirectFrames; assetKeys = so.FrameAssetKeys;
                directIdle = Array.Empty<Texture2D>(); idleKeys = Array.Empty<string>();
                hotspot = so.Hotspot; interval = so.FrameInterval; cacheKey = $"{style.Id}::{state}";
            }

            if (string.Equals(_loadedStyleCacheKey, cacheKey, StringComparison.Ordinal) && _activeFrames.Length > 0 && _activeFrames[0] != null)
            {
                if (!_hardwareStyleApplied) ApplyFramesToBackend(_activeFrames, _idleFrames, hotspot, interval, idleDelay, idleInterval, cacheKey);
                return;
            }
            if (_styleSlot.IsInFlight(cacheKey)) return;

            if (directFrames != null && directFrames.Count > 0 && directFrames[0] != null)
            {
                ApplyDirectStyleFrames(cacheKey, style.Id, directFrames, directIdle, hotspot, interval, idleDelay, idleInterval);
                return;
            }

            if (_assetProvider == null || assetKeys == null || assetKeys.Count == 0 || string.IsNullOrWhiteSpace(assetKeys[0]))
            { ResetHardwareCursorOnly(); LogOnce(ref _applyFailureLogged, $"Failed to apply custom cursor (style '{style.Id}' has no direct textures and no asset provider/keys); using system cursor."); return; }

            var (ver, token) = _styleSlot.Begin(cacheKey);
            _ = LoadStyleFramesAsync(ver, cacheKey, style.Id, assetKeys, idleKeys, hotspot, interval, idleDelay, idleInterval, token);
        }

        private void ApplyDirectStyleFrames(string cacheKey, string styleId, IReadOnlyList<Texture2D> directFrames, IReadOnlyList<Texture2D> directIdle, Vector2 hotspot, float interval, float idleDelay, float idleInterval)
        {
            _styleSlot.Cancel();
            ReleaseActiveFramesLease();
            Texture2D baseFrame = directFrames[0];
            Texture2D[] frames = ExtractMatchingFramesOrBase(directFrames, baseFrame, styleId);
            _loadedStyleCacheKey = cacheKey;
            _activeFrames = frames;
            _idleFrames = ExtractMatchingFrames(directIdle, baseFrame);
            ApplyFramesToBackend(_activeFrames, _idleFrames, hotspot, interval, idleDelay, idleInterval, styleId);
        }

        private Texture2D[] ExtractMatchingFramesOrBase(IReadOnlyList<Texture2D> directFrames, Texture2D baseFrame, string styleId)
        {
            var copy = new List<Texture2D>(directFrames.Count) { baseFrame };
            for (int i = 1; i < directFrames.Count; i++)
            {
                Texture2D f = directFrames[i];
                if (f == null || f.width != baseFrame.width || f.height != baseFrame.height)
                { LogOnce(ref _animationFallbackLogged, $"'{styleId}' animation is incomplete; using static base frame."); return new[] { baseFrame }; }
                copy.Add(f);
            }
            return copy.ToArray();
        }

        private async Task LoadStyleFramesAsync(int version, string cacheKey, string styleId, IReadOnlyList<string> assetKeys, IReadOnlyList<string> idleKeys, Vector2 hotspot, float interval, float idleDelay, float idleInterval, CancellationToken token)
        {
            CursorLoadedFramesResult result = null, idleResult = null;
            try
            {
                result = await _assetProvider.LoadCursorFramesAsync(assetKeys, token);
                if (result != null && result.HasValidBaseFrame && HasAnyNonEmptyKey(idleKeys))
                    idleResult = await _assetProvider.LoadCursorFramesAsync(idleKeys, token);
            }
            catch (OperationCanceledException) { result?.Dispose(); idleResult?.Dispose(); return; }
            catch (Exception ex)
            {
                result?.Dispose(); idleResult?.Dispose();
                if (IsCurrentLoad(_styleSlot, version, cacheKey))
                { _styleSlot.ClearLoadingKey(); ResetHardwareCursorOnly(); LogOnce(ref _applyFailureLogged, $"Failed to apply custom cursor ({ex.Message}); using system cursor."); }
                return;
            }

            if (!IsCurrentLoad(_styleSlot, version, cacheKey)) { result?.Dispose(); idleResult?.Dispose(); return; }
            _styleSlot.ClearLoadingKey();

            if (result == null || !result.HasValidBaseFrame || !CursorCatalogAsset.IsHotspotWithinFrame(hotspot, result.Frames[0]))
            {
                string msg = result == null || !result.HasValidBaseFrame ? $"{styleId} failed to load base cursor frame" : $"{styleId} hotspot is outside loaded base frame";
                result?.Dispose(); idleResult?.Dispose(); ResetHardwareCursorOnly();
                LogOnce(ref _applyFailureLogged, $"Failed to apply custom cursor ({msg}); using system cursor.");
                return;
            }

            Texture2D baseFrame = result.Frames[0];
            Texture2D[] idleFrames = idleResult != null && idleResult.HasValidBaseFrame ? ExtractMatchingFrames(idleResult.Frames, baseFrame) : Array.Empty<Texture2D>();
            if (idleFrames.Length == 0) { idleResult?.Dispose(); idleResult = null; }

            ReleaseActiveFramesLease();
            _activeFramesLease = result; _idleFramesLease = idleResult; _loadedStyleCacheKey = cacheKey;

            Texture2D[] useFrames = result.Frames;
            if (result.AnimationIncomplete || (useFrames.Length > 1 && !CursorCatalogAsset.HasValidAnimation(useFrames, interval)))
            { useFrames = new[] { baseFrame }; LogOnce(ref _animationFallbackLogged, $"'{styleId}' animation is incomplete; using static base frame."); }

            _activeFrames = useFrames; _idleFrames = idleFrames;
            ApplyFramesToBackend(_activeFrames, _idleFrames, hotspot, interval, idleDelay, idleInterval, styleId);
        }

        private void ApplyFramesToBackend(Texture2D[] frames, Texture2D[] idleFrames, Vector2 hotspot, float interval, float idleDelay, float idleInterval, string styleLabel)
        {
            if (!CursorCatalogAsset.IsHotspotWithinFrame(hotspot, frames[0]))
            { ResetHardwareCursorOnly(); LogOnce(ref _applyFailureLogged, $"Failed to apply custom cursor ({styleLabel} hotspot is outside loaded base frame); using system cursor."); return; }

            _activeHotspot = hotspot;
            _activeFrameInterval = interval;
            _idleFrames = idleFrames ?? Array.Empty<Texture2D>();
            _idleDelaySeconds = Mathf.Max(0.2f, idleDelay);
            _idleFrameInterval = Mathf.Max(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds, idleInterval);
            _activeFrameIndex = 0; _animationTimer = 0f; _isPointerIdle = false; _pointerStationarySeconds = 0f;
            bool validAnim = CursorCatalogAsset.HasValidAnimation(frames, interval);
            _isAnimating = _animationsEnabled && validAnim;
            if (!validAnim && frames.Length > 1) LogOnce(ref _animationFallbackLogged, $"'{styleLabel}' animation is incomplete; using static base frame.");
            if (ApplyHardwareTexture(frames[0])) _hardwareStyleApplied = true;
        }

        private bool ApplyHardwareTexture(Texture2D frame)
        {
            try { _hardwareBackend.SetCursor(frame, _activeHotspot, CursorMode.Auto); _lastAppliedFrame = frame; return true; }
            catch (Exception ex) { _isAnimating = false; ResetHardwareCursorOnly(); LogOnce(ref _applyFailureLogged, $"Failed to apply custom cursor ({ex.Message}); using system cursor."); return false; }
        }

        private bool UpdatePointerIdleState(float dt, CursorPointerSample sample)
        {
            if (_idleFrames == null || _idleFrames.Length == 0) { _pointerStationarySeconds = 0f; _isPointerIdle = false; return false; }
            if (!sample.IsAvailable)
            {
                _hasLastPointerSample = false; _pointerStationarySeconds = 0f;
                if (_isPointerIdle) { SwitchPointerIdleMode(false); return true; }
                return false;
            }
            if (sample.PrimaryPressedThisFrame)
            {
                _hasLastPointerSample = true; _lastPointerScreenPosition = sample.ScreenPosition; _pointerStationarySeconds = 0f;
                if (_isPointerIdle) { SwitchPointerIdleMode(false); return true; }
                return false;
            }
            if (!_hasLastPointerSample) { _hasLastPointerSample = true; _lastPointerScreenPosition = sample.ScreenPosition; return false; }

            float moveDist = Vector2.Distance(sample.ScreenPosition, _lastPointerScreenPosition);
            _lastPointerScreenPosition = sample.ScreenPosition;
            _pointerStationarySeconds = moveDist < PointerStationaryPixelThreshold ? _pointerStationarySeconds + dt : 0f;
            bool shouldBeIdle = _pointerStationarySeconds >= _idleDelaySeconds;
            if (shouldBeIdle != _isPointerIdle) { SwitchPointerIdleMode(shouldBeIdle); return true; }
            return false;
        }

        private void SwitchPointerIdleMode(bool idle)
        {
            _isPointerIdle = _animationsEnabled && idle && _idleFrames != null && _idleFrames.Length > 0;
            Texture2D[] seq = _isPointerIdle ? _idleFrames : _activeFrames;
            float interval = _isPointerIdle ? _idleFrameInterval : _activeFrameInterval;
            if (seq == null || seq.Length == 0 || seq[0] == null) return;
            _activeFrameIndex = 0; _animationTimer = 0f;
            _isAnimating = _animationsEnabled && CursorCatalogAsset.HasValidAnimation(seq, interval);
            ApplyHardwareTexture(seq[0]);
        }

        private static Texture2D[] ExtractMatchingFrames(IReadOnlyList<Texture2D> source, Texture2D baseFrame)
        {
            if (source == null || source.Count == 0 || baseFrame == null) return Array.Empty<Texture2D>();
            var list = new List<Texture2D>(source.Count);
            for (int i = 0; i < source.Count; i++) if (source[i] != null && source[i].width == baseFrame.width && source[i].height == baseFrame.height) list.Add(source[i]);
            return list.Count > 0 ? list.ToArray() : Array.Empty<Texture2D>();
        }

        private void ApplyEffectiveParticlePreset(CursorCatalogAsset catalog, CursorStyleEntry effectiveStyle)
        {
            if (_particlePresenter == null || catalog.ParticlePresets.Count == 0) { _effectiveParticlePresetId = string.Empty; StopParticles(); return; }
            CursorParticleEntry selected = ResolveSelectedUnlockedParticlePreset(catalog);
            _effectiveParticlePresetId = selected != null ? selected.Id : string.Empty;
            CursorParticleEntry resolved = ResolveFollowedParticle(catalog, selected, effectiveStyle);
            if (resolved == null || resolved.Profile == null || !resolved.Profile.Enabled) { StopParticles(); return; }

            if (resolved.DirectSprite != null) { _particleSlot.Cancel(); ReleaseActiveParticleSpriteLease(); StartParticlePresenter(resolved.Profile, resolved.DirectSprite); return; }
            if (!string.IsNullOrWhiteSpace(resolved.SpriteAssetKey) && _assetProvider != null) { ApplyParticleSpriteAsset(resolved); return; }
            _particleSlot.Cancel(); ReleaseActiveParticleSpriteLease(); StartParticlePresenter(resolved.Profile, null);
        }

        private CursorParticleEntry ResolveFollowedParticle(CursorCatalogAsset catalog, CursorParticleEntry selected, CursorStyleEntry style)
        {
            if (selected == null || selected.IsDisabledPreset) return null;
            if (!selected.FollowActiveCursorStyle) return selected;
            if (style == null || string.IsNullOrWhiteSpace(style.DefaultParticlePresetId) || !catalog.TryGetParticlePreset(style.DefaultParticlePresetId, out var paired) ||
                paired.IsDisabledPreset || paired.FollowActiveCursorStyle || !EvaluateParticleUnlock(paired, string.Empty).IsUnlocked) return null;
            return paired;
        }

        private void ApplyParticleSpriteAsset(CursorParticleEntry resolved)
        {
            if (string.Equals(_loadedParticleSpriteKey, resolved.SpriteAssetKey, StringComparison.Ordinal) && _loadedParticleSprite != null)
            { StartParticlePresenter(resolved.Profile, _loadedParticleSprite); return; }
            if (_particleSlot.IsInFlight(resolved.SpriteAssetKey)) return;

            ReleaseActiveParticleSpriteLease();
            StartParticlePresenter(resolved.Profile, null);
            var (ver, token) = _particleSlot.Begin(resolved.SpriteAssetKey);
            _ = LoadParticleSpriteAsync(ver, resolved.SpriteAssetKey, resolved.Profile, token);
        }

        private CursorParticleEntry ResolveSelectedUnlockedParticlePreset(CursorCatalogAsset catalog)
        {
            if (catalog.TryGetParticlePreset(_selectedParticlePresetId, out var sel) && EvaluateParticleUnlock(sel, string.Empty).IsUnlocked) return sel;
            if (!string.IsNullOrWhiteSpace(catalog.DefaultParticlePresetId) && catalog.TryGetParticlePreset(catalog.DefaultParticlePresetId, out var def) && EvaluateParticleUnlock(def, string.Empty).IsUnlocked) return def;
            return catalog.TryGetDisabledParticlePreset(out var dis) ? dis : null;
        }

        private async Task LoadParticleSpriteAsync(int version, string key, CursorParticleProfile profile, CancellationToken token)
        {
            CursorLoadedSpriteResult result = null;
            try { result = await _assetProvider.LoadParticleSpriteAsync(key, token); }
            catch (OperationCanceledException) { result?.Dispose(); return; }
            catch (Exception ex) { result?.Dispose(); if (IsCurrentLoad(_particleSlot, version, key)) LogOnce(ref _particleFailureLogged, $"Cursor particles unavailable ({ex.Message}); keeping hardware cursor."); return; }

            if (!IsCurrentLoad(_particleSlot, version, key)) { result?.Dispose(); return; }
            _particleSlot.ClearLoadingKey();
            if (result == null || result.Sprite == null) { result?.Dispose(); ReleaseActiveParticleSpriteLease(); return; }

            ReleaseActiveParticleSpriteLease();
            _activeParticleSpriteLease = result; _loadedParticleSpriteKey = key; _loadedParticleSprite = result.Sprite;
            StartParticlePresenter(profile, _loadedParticleSprite);
        }

        private void StartParticlePresenter(CursorParticleProfile profile, Sprite sprite)
        {
            try { _particlePresenter?.Play(profile, sprite); }
            catch (Exception ex) { StopParticles(); LogOnce(ref _particleFailureLogged, $"Cursor particles unavailable ({ex.Message}); keeping hardware cursor."); }
        }

        private void StopParticles() { _particleSlot.Cancel(); _particlePresenter?.Stop(); ReleaseActiveParticleSpriteLease(); }

        private void ApplyEffectiveAccessory(CursorCatalogAsset catalog, CursorStyleEntry effectiveStyle)
        {
            if (_accessoryPresenter == null || catalog.Accessories.Count == 0) { _effectiveAccessoryId = string.Empty; HideAccessory(); return; }
            CursorAccessoryEntry selected = ResolveSelectedUnlockedAccessory(catalog);
            _effectiveAccessoryId = selected != null ? selected.Id : string.Empty;
            CursorAccessoryEntry resolved = ResolveFollowedAccessory(catalog, selected, effectiveStyle);
            if (resolved == null || resolved.Profile == null || !resolved.Profile.Enabled) { HideAccessory(); return; }

            string cacheKey = resolved.Id;
            if ((_accessoryPresenter.IsShowing && string.Equals(_appliedAccessoryCacheKey, cacheKey, StringComparison.Ordinal)) || _accessorySlot.IsInFlight(cacheKey))
                return;

            if (resolved.HasDirectBaseFrame)
            {
                _accessorySlot.Cancel(); ReleaseActiveAccessoryLeases();
                ShowAccessoryPresenter(cacheKey, resolved.Profile, CopySprites(resolved.DirectFrames), CopySprites(resolved.DirectIdleFrames), CopySprites(resolved.DirectClickFrames));
                return;
            }
            if (resolved.HasAssetKeyBaseFrame && _assetProvider != null)
            {
                var (ver, token) = _accessorySlot.Begin(cacheKey);
                _ = LoadAccessorySpritesAsync(ver, cacheKey, resolved.Profile, resolved.FrameAssetKeys, resolved.IdleFrameAssetKeys, resolved.ClickFrameAssetKeys, token);
                return;
            }
            HideAccessory(); LogOnce(ref _accessoryFailureLogged, $"Cursor accessory unavailable (accessory '{resolved.Id}' has no direct sprites and no asset provider/keys); keeping hardware cursor.");
        }

        private CursorAccessoryEntry ResolveFollowedAccessory(CursorCatalogAsset catalog, CursorAccessoryEntry selected, CursorStyleEntry style)
        {
            if (selected == null || selected.IsDisabledAccessory) return null;
            if (!selected.FollowActiveCursorStyle) return selected;
            if (style == null || string.IsNullOrWhiteSpace(style.DefaultAccessoryId) || !catalog.TryGetAccessory(style.DefaultAccessoryId, out var paired) ||
                paired.IsDisabledAccessory || paired.FollowActiveCursorStyle || !EvaluateAccessoryUnlock(paired, string.Empty).IsUnlocked) return null;
            return paired;
        }

        private CursorAccessoryEntry ResolveSelectedUnlockedAccessory(CursorCatalogAsset catalog)
        {
            if (catalog.TryGetAccessory(_selectedAccessoryId, out var sel) && EvaluateAccessoryUnlock(sel, string.Empty).IsUnlocked) return sel;
            if (!string.IsNullOrWhiteSpace(catalog.DefaultAccessoryId) && catalog.TryGetAccessory(catalog.DefaultAccessoryId, out var def) && EvaluateAccessoryUnlock(def, string.Empty).IsUnlocked) return def;
            return catalog.TryGetDisabledAccessory(out var dis) ? dis : null;
        }

        private async Task LoadAccessorySpritesAsync(int version, string cacheKey, CursorAccessoryProfile profile, IReadOnlyList<string> activeKeys, IReadOnlyList<string> idleKeys, IReadOnlyList<string> clickKeys, CancellationToken token)
        {
            CursorLoadedSpritesResult activeRes = null, idleRes = null, clickRes = null;
            try
            {
                activeRes = await _assetProvider.LoadAccessorySpritesAsync(activeKeys, token);
                if (activeRes != null && activeRes.HasValidBaseSprite)
                {
                    if (HasAnyNonEmptyKey(idleKeys)) idleRes = await _assetProvider.LoadAccessorySpritesAsync(idleKeys, token);
                    if (HasAnyNonEmptyKey(clickKeys)) clickRes = await _assetProvider.LoadAccessorySpritesAsync(clickKeys, token);
                }
            }
            catch (OperationCanceledException) { activeRes?.Dispose(); idleRes?.Dispose(); clickRes?.Dispose(); return; }
            catch (Exception ex)
            {
                activeRes?.Dispose(); idleRes?.Dispose(); clickRes?.Dispose();
                if (IsCurrentLoad(_accessorySlot, version, cacheKey))
                { _accessorySlot.ClearLoadingKey(); HideAccessory(); LogOnce(ref _accessoryFailureLogged, $"Cursor accessory unavailable ({ex.Message}); keeping hardware cursor."); }
                return;
            }

            if (!IsCurrentLoad(_accessorySlot, version, cacheKey)) { activeRes?.Dispose(); idleRes?.Dispose(); clickRes?.Dispose(); return; }
            _accessorySlot.ClearLoadingKey();
            if (activeRes == null || !activeRes.HasValidBaseSprite)
            { activeRes?.Dispose(); idleRes?.Dispose(); clickRes?.Dispose(); HideAccessory(); LogOnce(ref _accessoryFailureLogged, $"Cursor accessory unavailable (accessory '{cacheKey}' failed to load base sprite); keeping hardware cursor."); return; }

            if (idleRes != null && !idleRes.HasValidBaseSprite) { idleRes.Dispose(); idleRes = null; }
            if (clickRes != null && !clickRes.HasValidBaseSprite) { clickRes.Dispose(); clickRes = null; }
            ReleaseActiveAccessoryLeases();
            _activeAccessoryActiveLease = activeRes; _activeAccessoryIdleLease = idleRes; _activeAccessoryClickLease = clickRes;
            ShowAccessoryPresenter(cacheKey, profile, activeRes.Sprites, idleRes?.Sprites, clickRes?.Sprites);
        }

        private void ShowAccessoryPresenter(string cacheKey, CursorAccessoryProfile profile, Sprite[] active, Sprite[] idle, Sprite[] click)
        {
            try { _accessoryPresenter?.SetAnimationsEnabled(_animationsEnabled); _accessoryPresenter?.SetElasticityEnabled(_accessoryElasticityEnabled); _accessoryPresenter?.Show(profile, active, idle, click); _appliedAccessoryCacheKey = cacheKey; }
            catch (Exception ex) { HideAccessory(); LogOnce(ref _accessoryFailureLogged, $"Cursor accessory unavailable ({ex.Message}); keeping hardware cursor."); }
        }

        private void HideAccessory() { _accessorySlot.Cancel(); _appliedAccessoryCacheKey = string.Empty; _accessoryPresenter?.Hide(); ReleaseActiveAccessoryLeases(); }

        private void ResetHardwareCursorOnly()
        {
            _styleSlot.Cancel();
            _isAnimating = _isPointerIdle = _hasLastPointerSample = _hardwareStyleApplied = false;
            _pointerStationarySeconds = _animationTimer = 0f; _activeFrameIndex = 0; _lastAppliedFrame = null;
            _activeFrames = _idleFrames = Array.Empty<Texture2D>(); _loadedStyleCacheKey = string.Empty;
            _hardwareBackend.RestoreSystemCursor();
            ReleaseActiveFramesLease();
        }

        private void ResetToSystemCursorAndStopParticles() { ResetHardwareCursorOnly(); StopParticles(); HideAccessory(); RestoreVisibilityIfOwned(); }
        private void RestoreVisibilityIfOwned() { if (!_ownsVisibilityHidden) return; _ownsVisibilityHidden = false; _hardwareBackend.SetCursorVisible(true); }
        private void ReleaseActiveFramesLease() { _activeFramesLease?.Dispose(); _activeFramesLease = null; _idleFramesLease?.Dispose(); _idleFramesLease = null; }
        private void ReleaseActiveParticleSpriteLease() { _activeParticleSpriteLease?.Dispose(); _activeParticleSpriteLease = null; _loadedParticleSpriteKey = string.Empty; _loadedParticleSprite = null; }
        private void ReleaseActiveAccessoryLeases() { _activeAccessoryActiveLease?.Dispose(); _activeAccessoryActiveLease = null; _activeAccessoryIdleLease?.Dispose(); _activeAccessoryIdleLease = null; _activeAccessoryClickLease?.Dispose(); _activeAccessoryClickLease = null; }

        private bool IsCurrentLoad(AsyncLoadSlot slot, int version, string key) =>
            !_disposed && !_quitting && IsFeatureEnabled && !_stateStack.ShouldSuspendCustomCursor && _stateStack.ActiveState != CursorSemanticState.Hidden && slot.Matches(version, key);

        private CursorUnlockStatus EvaluateStyleUnlock(CursorStyleEntry e, string lang) =>
            e == null ? CursorUnlockStatus.Locked() : (e.UseSystemCursor || e.UnlockRule == null || !e.UnlockRule.RequiresEvaluation ? CursorUnlockStatus.Unlocked : _unlockEvaluator.EvaluateStyle(e, lang));

        private CursorUnlockStatus EvaluateParticleUnlock(CursorParticleEntry e, string lang) =>
            e == null ? CursorUnlockStatus.Locked() : (e.IsDisabledPreset || e.FollowActiveCursorStyle || e.UnlockRule == null || !e.UnlockRule.RequiresEvaluation ? CursorUnlockStatus.Unlocked : _unlockEvaluator.EvaluateParticle(e, lang));

        private CursorUnlockStatus EvaluateAccessoryUnlock(CursorAccessoryEntry e, string lang) =>
            e == null ? CursorUnlockStatus.Locked() : (e.IsDisabledAccessory || e.FollowActiveCursorStyle || e.UnlockRule == null || !e.UnlockRule.RequiresEvaluation ? CursorUnlockStatus.Unlocked : _unlockEvaluator.EvaluateAccessory(e, lang));

        private static bool HasAnyNonEmptyKey(IReadOnlyList<string> keys)
        {
            if (keys == null) return false;
            for (int i = 0; i < keys.Count; i++) if (!string.IsNullOrWhiteSpace(keys[i])) return true;
            return false;
        }

        private static Sprite[] CopySprites(IReadOnlyList<Sprite> source)
        {
            if (source == null || source.Count == 0) return Array.Empty<Sprite>();
            var list = new List<Sprite>(source.Count);
            for (int i = 0; i < source.Count; i++) if (source[i] != null) list.Add(source[i]);
            return list.Count > 0 ? list.ToArray() : Array.Empty<Sprite>();
        }

        private bool TryGetValidatedCatalog(out CursorCatalogAsset catalog, bool logFailure)
        {
            catalog = _catalog;
            if (catalog == null) { if (logFailure) LogOnce(ref _catalogFailureLogged, "Cursor catalog is unavailable (cursor catalog is not assigned); using system cursor."); return false; }
            if (catalog.ValidateConfiguration(out string reason)) return true;
            if (logFailure) LogOnce(ref _catalogFailureLogged, $"Cursor catalog is unavailable ({reason}); using system cursor.");
            catalog = null;
            return false;
        }

        private void NotifyAvailabilityIfChanged(bool previousAvailable) { bool curr = IsFeatureEnabled; if (curr != previousAvailable) FeatureAvailabilityChanged?.Invoke(curr); }
        private void LogOnce(ref bool latch, string message) { if (latch) return; latch = true; _logWarning($"[ZeroEngine.Display.Cursor] {message}"); }

        private sealed class AsyncLoadSlot
        {
            private int _version;
            private string _loadingKey = string.Empty;
            private CancellationTokenSource _cts;

            internal bool IsInFlight(string key) => string.Equals(_loadingKey, key, StringComparison.Ordinal) && _cts != null && !_cts.IsCancellationRequested;
            internal bool Matches(int version, string key) => _version == version && string.Equals(_loadingKey, key, StringComparison.Ordinal);
            internal void ClearLoadingKey() => _loadingKey = string.Empty;

            internal (int Version, CancellationToken Token) Begin(string key)
            {
                Cancel();
                int v = ++_version;
                _loadingKey = key ?? string.Empty;
                _cts = new CancellationTokenSource();
                return (v, _cts.Token);
            }

            internal void Cancel()
            {
                _version++;
                _loadingKey = string.Empty;
                if (_cts != null) { _cts.Cancel(); _cts.Dispose(); _cts = null; }
            }
        }
    }
}
