using UnityEngine;
using UnityEngine.Scripting;

namespace ZeroEngine.PlayerRouting.Unity
{
    /// <summary>
    /// Zero-GC debounce state machine for network reachability changes and mobile/desktop
    /// foreground resume events. Fires at most once after 1s stability, while foregrounded
    /// and reachable, with a >= 5s cooldown between notifications.
    /// </summary>
    internal struct NetworkChangeDebounceState
    {
        public const double ReachabilityPollIntervalSeconds = 1.0d;
        public const double StabilityWindowSeconds = 1.0d;
        public const double NotificationCooldownSeconds = 5.0d;

        private bool _initialized;
        private NetworkReachability _lastReachability;
        private bool _isForeground;
        private bool _pending;
        private double _lastChangeAt;
        private bool _hasNotified;
        private double _lastNotifiedAt;

        public bool IsPending => _pending;
        public bool IsForeground => _isForeground;
        public NetworkReachability LastReachability => _lastReachability;

        public void Initialize(NetworkReachability initialReachability, bool isForeground, double nowRealtime)
        {
            _initialized = true;
            _lastReachability = initialReachability;
            _isForeground = isForeground;
            _pending = false;
            _lastChangeAt = nowRealtime;
            _hasNotified = false;
            _lastNotifiedAt = nowRealtime;
        }

        public void OnReachabilitySample(NetworkReachability current, double nowRealtime)
        {
            if (!_initialized)
            {
                Initialize(current, isForeground: true, nowRealtime);
                return;
            }

            if (current != _lastReachability)
            {
                _lastReachability = current;
                _pending = true;
                _lastChangeAt = nowRealtime;
            }
        }

        public void OnPauseChanged(bool paused, double nowRealtime)
        {
            if (paused)
            {
                _isForeground = false;
                return;
            }

            _isForeground = true;
            _pending = true;
            _lastChangeAt = nowRealtime;
        }

        public void OnFocusChanged(bool hasFocus, double nowRealtime)
        {
            if (!hasFocus)
            {
                _isForeground = false;
                return;
            }

            _isForeground = true;
            _pending = true;
            _lastChangeAt = nowRealtime;
        }

        public bool TryConsumeNotification(double nowRealtime)
        {
            if (!_initialized || !_pending || !_isForeground)
            {
                return false;
            }

            // Defer firing while completely offline so reconnect can notify immediately once stable.
            if (_lastReachability == NetworkReachability.NotReachable)
            {
                return false;
            }

            if (nowRealtime - _lastChangeAt < StabilityWindowSeconds)
            {
                return false;
            }

            if (_hasNotified && (nowRealtime - _lastNotifiedAt < NotificationCooldownSeconds))
            {
                return false;
            }

            _pending = false;
            _hasNotified = true;
            _lastNotifiedAt = nowRealtime;
            return true;
        }
    }

    /// <summary>
    /// Single hidden DontDestroyOnLoad observer owned by PlayerRoutingHub.
    /// Zero per-frame heap allocations; polls Application.internetReachability once per second,
    /// watches pause/focus resume, debounces network notifications, and ticks active upload watchdogs.
    /// </summary>
    [Preserve]
    [AddComponentMenu("")]
    internal sealed class PlayerRoutingLifecycleObserver : MonoBehaviour
    {
        private static PlayerRoutingLifecycleObserver _instance;

        private NetworkChangeDebounceState _debounce;
        private double _lastPollRealtime;
        private bool _focusHooked;

        internal static bool HasActiveInstance => _instance != null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            DestroyIfExists();
        }

        internal static void EnsureRunning()
        {
            if (!Application.isPlaying || PlayerRoutingMainThreadDispatcher.IsShuttingDown || PlayerRoutingHub.IsAutomationIsolated)
            {
                return;
            }

            if (_instance != null)
            {
                return;
            }

            var host = new GameObject("[ZeroEngine.PlayerRouting.Lifecycle]");
            host.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild;
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<PlayerRoutingLifecycleObserver>();
        }

        internal static void DestroyIfExists()
        {
            PlayerRoutingLifecycleObserver existing = _instance;
            _instance = null;
            if (existing != null)
            {
                existing.UnhookFocus();
                if (Application.isPlaying)
                {
                    Destroy(existing.gameObject);
                }
                else
                {
                    DestroyImmediate(existing.gameObject);
                }
            }
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            double now = Time.realtimeSinceStartupAsDouble;
            _lastPollRealtime = now;
            _debounce.Initialize(Application.internetReachability, Application.isFocused, now);
            HookFocus();
        }

        private void Update()
        {
            if (!ReferenceEquals(_instance, this))
            {
                Destroy(gameObject);
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (now - _lastPollRealtime >= NetworkChangeDebounceState.ReachabilityPollIntervalSeconds)
            {
                _lastPollRealtime = now;
                _debounce.OnReachabilitySample(Application.internetReachability, now);
            }

            if (_debounce.TryConsumeNotification(now))
            {
                PlayerRoutingHub.NotifyNetworkChanged();
            }

            PlayerRoutingMainThreadDispatcher.TickActiveWatchers(now);
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            _debounce.OnPauseChanged(pauseStatus, Time.realtimeSinceStartupAsDouble);
        }

        private void HandleFocusChanged(bool hasFocus)
        {
            _debounce.OnFocusChanged(hasFocus, Time.realtimeSinceStartupAsDouble);
        }

        private void OnDestroy()
        {
            UnhookFocus();
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private void HookFocus()
        {
            if (_focusHooked)
            {
                return;
            }

            Application.focusChanged += HandleFocusChanged;
            _focusHooked = true;
        }

        private void UnhookFocus()
        {
            if (!_focusHooked)
            {
                return;
            }

            Application.focusChanged -= HandleFocusChanged;
            _focusHooked = false;
        }
    }
}
