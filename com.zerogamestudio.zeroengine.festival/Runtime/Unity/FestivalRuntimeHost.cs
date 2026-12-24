using System;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Global runtime facade for ZeroEngine.Festival.
    /// Safely resets static state on Domain Reload / Enter Play Mode without Domain Reload.
    /// </summary>
    public static class FestivalRuntime
    {
        private static FestivalService _service;
        private static FestivalCatalogAsset _catalog;
        private static IFestivalAssetLoader _assetLoader;
        private static IFestivalClock _clock;
        private static bool _initialized;

        public static bool IsInitialized => _initialized && _service != null;
        public static FestivalService Service => EnsureService();
        public static FestivalCatalogAsset Catalog => _catalog;
        public static IFestivalClock Clock => _clock;
        public static TrustedFestivalClock TrustedClock => _clock as TrustedFestivalClock;
        public static IFestivalAssetLoader AssetLoader => _assetLoader ?? DefaultPrefabFestivalAssetLoader.Instance;
        public static FestivalSnapshot Current => Service.Current;

        public static event Action<FestivalSnapshot> OnChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            if (_service != null)
            {
                _service.OnChanged -= HandleServiceChanged;
                _service.SetClock(null, refresh: false);
            }

            UnityHttpFestivalTimeCalibrator.CancelAll();
            _service = null;
            _catalog = null;
            _assetLoader = null;
            _clock = null;
            _initialized = false;
            OnChanged = null;
            FestivalPresentationControl.ResetStaticState();
        }

        public static void Initialize(
            FestivalCatalogAsset catalog,
            IFestivalClock clock = null,
            IFestivalPreferenceStore preferenceStore = null,
            IFestivalClaimStore claimStore = null,
            IFestivalAssetLoader assetLoader = null)
        {
            UnityHttpFestivalTimeCalibrator.CancelAll();
            _catalog = catalog;
            _assetLoader = assetLoader ?? DefaultPrefabFestivalAssetLoader.Instance;
            _clock = clock ?? new TrustedFestivalClock(
                platformTime: null,
                anchorStore: new PlayerPrefsFestivalTimeAnchorStore(),
                options: catalog != null ? catalog.ToClockOptions() : null);

            FestivalService service = EnsureService();
            service.SetOfflinePolicy(
                catalog != null ? catalog.OfflinePolicy : FestivalOfflinePolicy.AllowOfflineWithAntiTamper,
                refresh: false);
            service.SetClock(_clock, refresh: false);
            service.SetPreferenceStore(preferenceStore ?? new InMemoryFestivalPreferenceStore(), reload: false);
            service.SetClaimStore(claimStore ?? new InMemoryFestivalClaimStore());

            if (preferenceStore != null)
                service.SetPreference(preferenceStore.Load(), persist: false);

            service.ReplaceDefinitions(
                catalog != null ? catalog.BuildRuleDefinitions() : Array.Empty<FestivalRuleDefinition>(),
                notify: false);

            _initialized = true;
            service.Refresh(forceNotify: true);

            TryStartAutoHttpCalibration();
        }

        /// <summary>Use the game's UTC source. Only the calendar owns timezone and holiday policy.</summary>
        public static void InitializeWithClock(
            FestivalCatalogAsset catalog, ZeroEngine.Clock.IUtcClock clock,
            IFestivalPreferenceStore preferenceStore = null,
            IFestivalClaimStore claimStore = null,
            IFestivalAssetLoader assetLoader = null)
        {
            var view = TrustedFestivalClock.FromShared(clock, catalog ? catalog.ToClockOptions() : null);
            Initialize(catalog, view, preferenceStore, claimStore, assetLoader);
        }

        /// <summary>
        /// Convenience initializer that constructs a full 3-tier <see cref="TrustedFestivalClock"/>:
        /// 1) Platform server time, 2) Generic HTTPS Date header + monotonic Stopwatch,
        /// 3) Signed persistent high-water-mark anti-rollback &amp; in-session jump guard.
        /// </summary>
        public static void InitializeWithPlatformTime(
            FestivalCatalogAsset catalog,
            IFestivalPlatformTimeProvider platformTime,
            IFestivalTimeAnchorStore anchorStore = null,
            IFestivalPreferenceStore preferenceStore = null,
            IFestivalClaimStore claimStore = null,
            IFestivalAssetLoader assetLoader = null)
        {
            var trustedClock = new TrustedFestivalClock(
                platformTime: platformTime,
                anchorStore: anchorStore ?? new PlayerPrefsFestivalTimeAnchorStore(),
                options: catalog != null ? catalog.ToClockOptions() : null);

            Initialize(catalog, trustedClock, preferenceStore, claimStore, assetLoader);
        }

        /// <summary>
        /// Triggers an asynchronous HTTP Date calibration on the active <see cref="TrustedFestivalClock"/>
        /// if it is not yet verified and endpoints are configured on the catalog.
        /// </summary>
        public static bool TryStartAutoHttpCalibration(Action<bool, DateTime> onCompleted = null)
        {
            if (!Application.isPlaying
                || _catalog == null
                || !_catalog.EnableHttpDateCalibration
                || _catalog.HttpDateEndpoints == null
                || _catalog.HttpDateEndpoints.Count == 0
                || !(_clock is TrustedFestivalClock trusted)
                || trusted.UsesSharedClock || trusted.HasVerifiedAnchor)
            {
                return false;
            }

            return UnityHttpFestivalTimeCalibrator.TryStartCalibration(
                trusted,
                _catalog.HttpDateEndpoints,
                _catalog.HttpTimeoutSeconds,
                onCompleted);
        }

        public static void SetAssetLoader(IFestivalAssetLoader loader)
        {
            _assetLoader = loader ?? DefaultPrefabFestivalAssetLoader.Instance;
        }

        public static bool IsActive(string festivalId) => Service.IsActive(festivalId);
        public static bool IsPrimary(string festivalId) => Service.IsPrimary(festivalId);
        public static bool IsPeakDay(string festivalId) => Service.IsPeakDay(festivalId);
        public static bool IsRemoteAuthorityActive => Service.IsRemoteAuthorityActive;
        public static FestivalSnapshot RemoteAuthoritySnapshot => Service.RemoteAuthoritySnapshot;

        public static void SetRemoteAuthoritySnapshot(FestivalSnapshot snapshot, bool respectLocalOffPreference = true)
        {
            Service.SetRemoteAuthoritySnapshot(snapshot, respectLocalOffPreference);
        }

        public static void ClearRemoteAuthoritySnapshot()
        {
            Service.ClearRemoteAuthoritySnapshot();
        }

        public static bool TryGetPrimaryDefinition(out FestivalDefinitionAsset definition)
        {
            definition = null;
            FestivalSnapshot snapshot = Current;
            if (snapshot == null || _catalog == null || string.IsNullOrEmpty(snapshot.PrimaryFestivalId))
                return false;

            return _catalog.TryGetDefinition(snapshot.PrimaryFestivalId, out definition);
        }

        public static bool TryGetPrimaryExtension<T>(out T extension) where T : ScriptableObject
        {
            extension = null;
            return TryGetPrimaryDefinition(out var def) && def.TryGetExtension(out extension);
        }

        public static bool TryGetExtension<T>(string festivalId, out T extension) where T : ScriptableObject
        {
            extension = null;
            return _catalog != null
                && _catalog.TryGetDefinition(festivalId, out var def)
                && def.TryGetExtension(out extension);
        }

        public static FestivalApplyContext CreateRuntimeApplyContext() =>
            new FestivalApplyContext(isEditorPreview: false, assetLoader: AssetLoader);

        private static FestivalService EnsureService()
        {
            if (_service != null)
                return _service;

            _service = new FestivalService();
            _service.OnChanged += HandleServiceChanged;
            return _service;
        }

        private static void HandleServiceChanged(FestivalSnapshot snapshot)
        {
            OnChanged?.Invoke(snapshot);
        }
    }

    /// <summary>
    /// Optional scene-placed bootstrap component for games that want zero-code initialization
    /// and automatic midnight boundary refreshes.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FestivalRuntimeHost : MonoBehaviour
    {
        private const double MaxRefreshIntervalSeconds = 30d;
        private const double MidnightPaddingSeconds = 0.05d;

        [SerializeField] private FestivalCatalogAsset catalog;
        [SerializeField] private bool dontDestroyOnLoad = true;
        [SerializeField] private bool refreshOnApplicationFocus = true;

        private FestivalService _subscribedService;
        private double _nextRefreshRealtime;
        private bool _hasSchedule;
        private bool _scheduleDirty = true;

        public FestivalCatalogAsset Catalog => catalog;
        public double NextRefreshRealtime => _nextRefreshRealtime;

        private void Awake()
        {
            if (dontDestroyOnLoad && transform.parent == null)
                DontDestroyOnLoad(gameObject);

            if (!FestivalRuntime.IsInitialized || (catalog != null && FestivalRuntime.Catalog == null))
                FestivalRuntime.Initialize(catalog);

            BindScheduleSubscription();
            _scheduleDirty = true;
        }

        private void OnEnable()
        {
            BindScheduleSubscription();
            _scheduleDirty = true;
        }

        private void OnDisable()
        {
            UnbindScheduleSubscription();
        }

        private void Update()
        {
            TickAt(Time.realtimeSinceStartupAsDouble);
        }

        public void TickAt(double realtimeSeconds, FestivalService service = null)
        {
            FestivalService svc = service ?? (FestivalRuntime.IsInitialized ? FestivalRuntime.Service : null);
            if (svc == null)
                return;

            BindScheduleSubscription(svc);

            if (_hasSchedule && realtimeSeconds >= _nextRefreshRealtime)
            {
                _scheduleDirty = false;
                RefreshAndScheduleFromSingleRead(svc, realtimeSeconds);
                return;
            }

            if (_scheduleDirty)
            {
                _scheduleDirty = false;
                RefreshAndScheduleFromSingleRead(svc, realtimeSeconds);
            }
        }

        public static double ComputeNextRefreshDelaySeconds(TimeSpan? timeUntilNextCalendarDay)
        {
            if (!timeUntilNextCalendarDay.HasValue)
                return MaxRefreshIntervalSeconds;

            double seconds = timeUntilNextCalendarDay.Value.TotalSeconds;
            if (double.IsNaN(seconds) || double.IsInfinity(seconds))
                return MaxRefreshIntervalSeconds;

            return Math.Min(MaxRefreshIntervalSeconds, Math.Max(MidnightPaddingSeconds, seconds + MidnightPaddingSeconds));
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus && refreshOnApplicationFocus && FestivalRuntime.IsInitialized)
                RefreshAndReschedule(forwardPauseToClock: false);
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (!pauseStatus && refreshOnApplicationFocus && FestivalRuntime.IsInitialized)
                RefreshAndReschedule(forwardPauseToClock: true);
        }

        private void RefreshAndReschedule(bool forwardPauseToClock)
        {
            if (forwardPauseToClock &&
                FestivalRuntime.TrustedClock?.UtcClock is ZeroEngine.Clock.Unity.UnityUtcSynchronizer sync)
            {
                sync.OnApplicationPause(false);
            }

            FestivalService svc = FestivalRuntime.Service;
            _scheduleDirty = false;
            RefreshAndScheduleFromSingleRead(svc, Time.realtimeSinceStartupAsDouble);
        }

        private void RefreshAndScheduleFromSingleRead(FestivalService service, double nowRealtime)
        {
            service.RefreshWithNextCalendarDayDelay(out TimeSpan? untilMidnight);
            _nextRefreshRealtime = nowRealtime + ComputeNextRefreshDelaySeconds(untilMidnight);
            _hasSchedule = true;
        }

        private void BindScheduleSubscription(FestivalService target = null)
        {
            FestivalService svc = target ?? (FestivalRuntime.IsInitialized ? FestivalRuntime.Service : null);
            if (svc == null)
                return;

            if (ReferenceEquals(_subscribedService, svc))
                return;

            UnbindScheduleSubscription();
            _subscribedService = svc;
            _subscribedService.OnScheduleInputChanged += HandleScheduleInputChanged;
            _scheduleDirty = true;
        }

        private void UnbindScheduleSubscription()
        {
            if (_subscribedService != null)
            {
                _subscribedService.OnScheduleInputChanged -= HandleScheduleInputChanged;
                _subscribedService = null;
            }
        }

        private void HandleScheduleInputChanged()
        {
            _scheduleDirty = true;
        }
    }
}
