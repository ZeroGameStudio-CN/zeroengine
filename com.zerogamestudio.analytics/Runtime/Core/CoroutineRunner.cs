using System;
using System.Threading;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// Lifecycle and coroutine runner for periodic batch flushing and feedback uploads.
    /// Enforces Unity main-thread boundaries for GameObject/coroutine creation and
    /// bounds OnApplicationPause persistence wait so mobile/console suspend stays responsive.
    /// </summary>
    public class CoroutineRunner : MonoBehaviour
    {
        private const int PauseFlushPersistenceBudgetMs = 250;

        private static CoroutineRunner _instance;
        private static readonly object Lock = new();
        private static int _mainThreadId = -1;
        private static int _pendingMainThreadFlush;
        private double _nextFlush;

        internal static void RegisterMainThread()
        {
            if (Volatile.Read(ref _mainThreadId) < 0)
                Interlocked.CompareExchange(ref _mainThreadId, Environment.CurrentManagedThreadId, -1);
        }

        internal static bool IsMainThread()
        {
            int mainId = Volatile.Read(ref _mainThreadId);
            // Before explicit registration (e.g. pure unit tests), treat first caller as main thread.
            if (mainId < 0) return true;
            return Environment.CurrentManagedThreadId == mainId;
        }

        internal static void RequestMainThreadFlush()
        {
            Volatile.Write(ref _pendingMainThreadFlush, 1);
        }

        internal static void ResetMainThreadForTests()
        {
            Volatile.Write(ref _mainThreadId, -1);
            Volatile.Write(ref _pendingMainThreadFlush, 0);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureMainThreadOnLoad()
        {
            Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId);
            Volatile.Write(ref _pendingMainThreadFlush, 0);
        }

        private void Awake()
        {
            Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId);
        }

        private void Update()
        {
            if (AnalyticsBootstrap.IsAutomationIsolated)
                return;

            ExceptionReporter.TryDrainPendingUnobservedTaskExceptionsOnMainThread();

            bool explicitFlush = Interlocked.Exchange(ref _pendingMainThreadFlush, 0) != 0;
            if (!explicitFlush && Time.realtimeSinceStartupAsDouble < _nextFlush)
                return;

            double interval = AnalyticsConfig.BatchFlushIntervalSeconds;
            if (interval < 1.0) interval = 10.0;
            _nextFlush = Time.realtimeSinceStartupAsDouble + interval;
            AnalyticsService.Flush();
        }

        private void OnApplicationPause(bool paused)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated)
                return;

            SessionManager.Instance.HandleApplicationPause(paused, Application.isMobilePlatform, flushProvider: false);
            if (!paused)
                return;

            // Bounded total persistence wait (<= 250ms) so mobile/console suspend never freezes main thread.
            AnalyticsService.FlushPersistence(PauseFlushPersistenceBudgetMs);
            AnalyticsService.Flush();
        }

        public static CoroutineRunner Instance
        {
            get
            {
                if (!IsMainThread() || !Application.isPlaying)
                    return null;
                if (_instance == null)
                {
                    lock (Lock)
                    {
                        if (_instance == null)
                        {
                            var go = new GameObject("[ZGS.Analytics.CoroutineRunner]");
                            _instance = go.AddComponent<CoroutineRunner>();
                            DontDestroyOnLoad(go);
                        }
                    }
                }
                return _instance;
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
        }
    }
}
