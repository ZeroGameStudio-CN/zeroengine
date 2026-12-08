using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Core;

namespace ZeroEngine.PlayerSettings
{
    /// <summary>
    /// Project bootstrap point with sole-owner registration, cancellation/destruction guards,
    /// awaitable ReadyTask, and reference-checked ServiceRegistry unregistration.
    /// </summary>
    public abstract class SettingsBootstrap : MonoBehaviour
    {
        private static SettingsBootstrap _activeOwner;
        private static int _globalGeneration;

        private CancellationTokenSource _lifetime;
        private TaskCompletionSource<SettingsInitializeResult> _readyTcs;
        private ISettingsService _registeredService;
        private int _instanceGeneration;
        private bool _isOwner;
        private bool _destroyed;

        public static SettingsBootstrap ActiveOwner => _activeOwner;

        public bool Ready { get; private set; }
        public SettingsInitializeResult InitializeResult { get; private set; }
        public ISettingsService RegisteredService => _registeredService;
        public Task<SettingsInitializeResult> ReadyTask =>
            _readyTcs != null ? _readyTcs.Task : Task.FromResult(InitializeResult);

        /// <summary>
        /// When true (default), a second live SettingsBootstrap will refuse ownership rather than
        /// overwriting or unregistering the active owner's ServiceRegistry entry.
        /// </summary>
        protected virtual bool EnforceSingleOwner => true;

        /// <summary>
        /// When true (default in PlayMode), marks the sole owner persistent across scene loads.
        /// </summary>
        protected virtual bool PersistAcrossSceneLoads => true;

        protected abstract SettingsService CreateService();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            // Only reset ZeroEngine.PlayerSettings's own static ownership state;
            // never clear unrelated packages registered in ServiceRegistry.
            _activeOwner = null;
            _globalGeneration++;
        }

        protected virtual void Awake()
        {
            BeginBootstrapLifecycle();
        }

        internal void BeginBootstrapLifecycle()
        {
            if (_destroyed || _lifetime != null)
                return;

            _readyTcs = new TaskCompletionSource<SettingsInitializeResult>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (EnforceSingleOwner && _activeOwner != null && !ReferenceEquals(_activeOwner, this))
            {
                _isOwner = false;
                InitializeResult = new SettingsInitializeResult(false, SettingsStoreSource.None, new[] { "duplicate-bootstrap-ignored" });
                _readyTcs.TrySetResult(InitializeResult);
                if (Application.isPlaying)
                    Destroy(gameObject);
                return;
            }

            _isOwner = true;
            _activeOwner = this;
            _instanceGeneration = ++_globalGeneration;
            if (PersistAcrossSceneLoads && Application.isPlaying)
                DontDestroyOnLoad(gameObject);

            _lifetime = new CancellationTokenSource();
            _ = InitializeOwnedServiceAsync(_instanceGeneration, _lifetime.Token);
        }

        private async Task InitializeOwnedServiceAsync(int generation, CancellationToken cancellationToken)
        {
            SettingsService service;
            try
            {
                service = CreateService();
            }
            catch (Exception exception)
            {
                FailInitialization("create-service-failed:" + exception.GetType().Name);
                Debug.LogError($"[SettingsBootstrap] CreateService threw: {exception}");
                return;
            }

            if (service == null)
            {
                FailInitialization("create-service-returned-null");
                Debug.LogError("[SettingsBootstrap] CreateService returned null.");
                return;
            }

            SettingsInitializeResult result;
            try
            {
                result = await service.InitializeAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                FailInitialization("initialization-cancelled");
                return;
            }
            catch (Exception exception)
            {
                FailInitialization("initialization-exception:" + exception.GetType().Name);
                Debug.LogError($"[SettingsBootstrap] InitializeAsync threw: {exception}");
                return;
            }

            // Guard against destruction, cancellation, or Domain-Reload-Disabled generation rollover during await.
            if (_destroyed || cancellationToken.IsCancellationRequested
                || !ReferenceEquals(_activeOwner, this) || generation != _globalGeneration)
            {
                FailInitialization("bootstrap-disposed-during-init");
                return;
            }

            InitializeResult = result;
            if (!result.Success)
            {
                Debug.LogError("[SettingsBootstrap] Initialization failed.");
                _readyTcs.TrySetResult(result);
                return;
            }

            _registeredService = service;
            ServiceRegistry.Register<ISettingsService>(service);
            OnServiceRegistered(service);
            Ready = true;
            _readyTcs.TrySetResult(result);
        }

        protected virtual void OnServiceRegistered(ISettingsService service) { }

        protected virtual void OnBeforeUnregisterService(ISettingsService service) { }

        private void FailInitialization(string error)
        {
            InitializeResult = new SettingsInitializeResult(false, SettingsStoreSource.None, new[] { error });
            Ready = false;
            _readyTcs?.TrySetResult(InitializeResult);
        }

        protected virtual void OnDestroy()
        {
            ShutdownBootstrapLifecycle();
        }

        internal void ShutdownBootstrapLifecycle()
        {
            if (_destroyed)
                return;

            _destroyed = true;
            Ready = false;

            if (_lifetime != null)
            {
                try { _lifetime.Cancel(); } catch { }
                _lifetime.Dispose();
                _lifetime = null;
            }

            // Reference-checked unregister: only unregister the exact instance THIS bootstrap registered.
            if (_registeredService != null)
            {
                ISettingsService owned = _registeredService;
                _registeredService = null;
                OnBeforeUnregisterService(owned);
                ServiceRegistry.Unregister(owned);
            }

            if (_isOwner && ReferenceEquals(_activeOwner, this))
                _activeOwner = null;

            _isOwner = false;
            _readyTcs?.TrySetResult(new SettingsInitializeResult(false, SettingsStoreSource.None, new[] { "bootstrap-destroyed" }));
        }
    }
}
