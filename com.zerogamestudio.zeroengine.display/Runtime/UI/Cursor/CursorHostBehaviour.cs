using System;
using UnityEngine;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Drop-in MonoBehaviour host binding <see cref="CursorService"/>, <see cref="CursorAccessoryOverlay"/>,
    /// and <see cref="CursorParticleOverlay"/> with single-point pointer sampling and zero-Update idle gating when disabled.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CursorHostBehaviour : MonoBehaviour
    {
        [SerializeField] private CursorCatalogAsset catalog;
        [SerializeField] private bool enabledByDefault = true;

        private CursorService _service;
        private CursorParticleOverlay _particleOverlay;
        private CursorAccessoryOverlay _accessoryOverlay;
        private Func<CursorPointerSample> _pointerSampleProvider;
        private bool _syncingEnabled;

        public CursorService Service => _service;
        public CursorParticleOverlay ParticleOverlay => _particleOverlay;
        public CursorAccessoryOverlay AccessoryOverlay => _accessoryOverlay;

        public CursorService Configure(
            CursorCatalogAsset cursorCatalog,
            ICursorAssetProvider assetProvider = null,
            ICursorSettingsStore settingsStore = null,
            ICursorUnlockEvaluator unlockEvaluator = null,
            Func<CursorPointerSample> pointerSampleProvider = null,
            IHardwareCursorBackend hardwareBackend = null,
            bool? customEnabledByDefault = null)
        {
            DisposeService();

            catalog = cursorCatalog != null ? cursorCatalog : catalog;
            if (customEnabledByDefault.HasValue) enabledByDefault = customEnabledByDefault.Value;
            _pointerSampleProvider = pointerSampleProvider;

            _particleOverlay = GetComponent<CursorParticleOverlay>();
            if (_particleOverlay == null) _particleOverlay = gameObject.AddComponent<CursorParticleOverlay>();
            _particleOverlay.PointerSampleProvider = pointerSampleProvider;
            _particleOverlay.DrivenByHost = true;

            _accessoryOverlay = GetComponent<CursorAccessoryOverlay>();
            if (_accessoryOverlay == null) _accessoryOverlay = gameObject.AddComponent<CursorAccessoryOverlay>();
            _accessoryOverlay.PointerSampleProvider = pointerSampleProvider;
            _accessoryOverlay.DrivenByHost = true;

            _service = new CursorService(
                hardwareBackend: hardwareBackend,
                assetProvider: assetProvider,
                settingsStore: settingsStore,
                unlockEvaluator: unlockEvaluator,
                particlePresenter: _particleOverlay,
                enabledByDefault: enabledByDefault,
                accessoryPresenter: _accessoryOverlay);
            _service.FeatureAvailabilityChanged += HandleFeatureAvailabilityChanged;

            if (catalog != null) _service.Initialize(catalog, enabledByDefault);
            SyncHostTickEnabled();
            return _service;
        }

        private void Awake()
        {
            if (_service == null && catalog != null) Configure(catalog);
        }

        private void LateUpdate() => StepFrame(Time.unscaledDeltaTime, Application.isFocused);

        public void StepFrame(float unscaledDeltaTime, bool applicationFocused = true)
        {
            if (_service == null || !_service.IsFeatureEnabled) return;

            CursorPointerSample sample = SamplePointer();
            _service.Tick(unscaledDeltaTime, sample);
            if (_accessoryOverlay != null && _accessoryOverlay.IsShowing)
                _accessoryOverlay.Step(unscaledDeltaTime, sample, applicationFocused);
            if (_particleOverlay != null && _particleOverlay.IsPlaying)
                _particleOverlay.Step(unscaledDeltaTime, sample, applicationFocused);
        }

        private CursorPointerSample SamplePointer()
        {
            if (_pointerSampleProvider != null) return _pointerSampleProvider();
#if ENABLE_LEGACY_INPUT_MANAGER
            return new CursorPointerSample(true, Input.mousePosition, Input.GetMouseButtonDown(0), Input.GetMouseButton(0));
#else
            return default;
#endif
        }

        private void HandleFeatureAvailabilityChanged(bool _) => SyncHostTickEnabled();

        private void SyncHostTickEnabled()
        {
            bool want = _service != null && _service.IsFeatureEnabled;
            if (enabled == want) return;
            _syncingEnabled = true;
            enabled = want;
            _syncingEnabled = false;
        }

        private void OnApplicationFocus(bool hasFocus) => _service?.OnApplicationFocus(hasFocus);
        private void OnApplicationQuit() => _service?.OnApplicationQuit();
        private void OnDisable() { if (!_syncingEnabled) _service?.OnApplicationFocus(false); }
        private void OnEnable() { if (!_syncingEnabled) _service?.OnApplicationFocus(Application.isFocused); }
        public void Shutdown() => DisposeService();
        private void OnDestroy() => DisposeService();

        private void DisposeService()
        {
            if (_service != null)
            {
                _service.FeatureAvailabilityChanged -= HandleFeatureAvailabilityChanged;
                _service.Dispose();
                _service = null;
            }
            SyncHostTickEnabled();
        }
    }
}
