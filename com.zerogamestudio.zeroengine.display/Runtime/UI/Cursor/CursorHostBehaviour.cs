using System;
using UnityEngine;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Optional drop-in MonoBehaviour host that binds <see cref="CursorService"/>,
    /// <see cref="CursorAccessoryOverlay"/>, and <see cref="CursorParticleOverlay"/>
    /// to Unity's lifecycle (Update animation/idle stepping, focus changes, disable, and quit cleanup).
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

        public CursorService Service => _service;
        public CursorParticleOverlay ParticleOverlay => _particleOverlay;
        public CursorAccessoryOverlay AccessoryOverlay => _accessoryOverlay;

        /// <summary>
        /// Configures the host with optional custom adapters (Addressables provider, custom save store, unlock evaluator, input sampler).
        /// </summary>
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
            if (customEnabledByDefault.HasValue)
                enabledByDefault = customEnabledByDefault.Value;
            _pointerSampleProvider = pointerSampleProvider;

            _particleOverlay = GetComponent<CursorParticleOverlay>();
            if (_particleOverlay == null)
                _particleOverlay = gameObject.AddComponent<CursorParticleOverlay>();
            _particleOverlay.PointerSampleProvider = pointerSampleProvider;

            _accessoryOverlay = GetComponent<CursorAccessoryOverlay>();
            if (_accessoryOverlay == null)
                _accessoryOverlay = gameObject.AddComponent<CursorAccessoryOverlay>();
            _accessoryOverlay.PointerSampleProvider = pointerSampleProvider;

            _service = new CursorService(
                hardwareBackend: hardwareBackend,
                assetProvider: assetProvider,
                settingsStore: settingsStore,
                unlockEvaluator: unlockEvaluator,
                particlePresenter: _particleOverlay,
                enabledByDefault: enabledByDefault,
                accessoryPresenter: _accessoryOverlay);

            if (catalog != null)
                _service.Initialize(catalog, enabledByDefault);

            return _service;
        }

        private void Awake()
        {
            if (_service == null && catalog != null)
                Configure(catalog);
        }

        private void Update()
        {
            if (_service == null)
                return;

            if (_pointerSampleProvider != null)
                _service.Tick(Time.unscaledDeltaTime, _pointerSampleProvider());
            else
                _service.Tick(Time.unscaledDeltaTime);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _service?.OnApplicationFocus(hasFocus);
        }

        private void OnApplicationQuit()
        {
            _service?.OnApplicationQuit();
        }

        private void OnDisable()
        {
            _service?.OnApplicationFocus(false);
        }

        private void OnEnable()
        {
            _service?.OnApplicationFocus(Application.isFocused);
        }

        /// <summary>
        /// Deterministically disposes the hosted <see cref="CursorService"/> and restores the system cursor.
        /// Safe to call from tests or host shutdown sequences.
        /// </summary>
        public void Shutdown()
        {
            DisposeService();
        }

        private void OnDestroy()
        {
            DisposeService();
        }

        private void DisposeService()
        {
            if (_service != null)
            {
                _service.Dispose();
                _service = null;
            }
        }
    }
}
