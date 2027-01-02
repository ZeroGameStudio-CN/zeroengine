using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ZGS.Analytics
{
    /// <summary>
    /// Cross-session crash sentinel and Windows native crash attribution service.
    /// Works out of the box with zero game code when <see cref="AnalyticsBootstrap"/> is active,
    /// and accepts optional project context/phase hooks via <see cref="Configure"/>.
    /// Never modifies or deletes native crash folders or uploads minidumps.
    /// </summary>
    public static partial class CrashSentinel
    {
        private const string SentinelsSubDir = "sentinels";
        private const string PendingCrashesSubDir = "pending-crashes";
        private const string NativeLedgerFileName = "native-crash-ledger.v1.json";
        private const string ProcessLockFileName = "crash-sentinel.lock";
        private const string SentinelPrefix = "session-";
        private const string SentinelSuffix = ".v1.json";
        private const string PendingCrashPrefix = "crash-";
        private const string PendingCrashSuffix = ".v1.json";
        private const int MaxSentinelFilesToScan = 32;
        private const int MaxPendingFilesToScan = 16;
        private const int MaxPendingCrashFiles = 4;
        private const int MaxEmissionsPerStartup = 2;
        private const int MaxLedgerEntries = 64;
        private const int MaxCustomFields = 16;
        private const int MaxJsonFileBytes = 64 * 1024;
        private const int MaxErrorLogHeaderBytes = 4096;
        private const int ClockJitterSeconds = 5;
        private const long MinValidUnixMs = 1577836800000L; // 2020-01-01T00:00:00Z
        private const long MaxFutureToleranceMs = 86_400_000L; // 1 day
        private const int UnknownOrphanCleanupDays = 7;
        private const long TransientPhaseExpiryMs = 120_000L;
        private const double DefaultContextPollIntervalSeconds = 1.0d;

        private static CrashSentinelOptions configuredOptions;
        private static string activeSentinelPath;
        private static SessionSentinelRecord activeRecord;
        private static bool initialized;
        private static string diagnosticsTrustRoot;
        private static bool contextDirty;
        private static string observedContextSignature;
        private static double nextHeartbeat;
        private static double lastPollRealtime;
        private static bool hasLastPollRealtime;
        private static string deferredDiagnosticsRoot;
        private static string deferredNativeCrashRoot;
        private static int deferredPendingRetriesRemaining;
        private static int sessionCrashEmissions;
        private static string transientPhase;
        private static long transientPhaseStartedUtcMs;
        private static string gameInstallDirOverrideForTests;
        private static CrashSentinelRunner activeRunner;

        public static bool HasActiveSentinel =>
            !string.IsNullOrEmpty(activeSentinelPath) && activeRecord != null;

        internal static CrashSentinelOptions ActiveOptions =>
            configuredOptions ?? DefaultOptions;

        private static readonly CrashSentinelOptions DefaultOptions = new();

        /// <summary>
        /// Configures optional project hooks before <see cref="RuntimeInitializeLoadType.AfterSceneLoad"/>.
        /// Calling Configure before initialization replaces any previous configuration.
        /// </summary>
        public static void Configure(CrashSentinelOptions options)
        {
            configuredOptions = options;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Application.quitting -= HandleApplicationQuitting;
            SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
            var existingRunner = activeRunner;
            activeRunner = null;
            if (existingRunner != null)
            {
                try
                {
                    if (Application.isPlaying)
                        UnityEngine.Object.Destroy(existingRunner.gameObject);
                    else
                        UnityEngine.Object.DestroyImmediate(existingRunner.gameObject);
                }
                catch
                {
                    // Ignore runner teardown failures during domain/play reset.
                }
            }

            configuredOptions = null;
            activeSentinelPath = null;
            activeRecord = null;
            diagnosticsTrustRoot = null;
            contextDirty = false;
            observedContextSignature = null;
            nextHeartbeat = 0;
            lastPollRealtime = 0;
            hasLastPollRealtime = false;
            initialized = false;
            deferredDiagnosticsRoot = null;
            deferredNativeCrashRoot = null;
            deferredPendingRetriesRemaining = 0;
            sessionCrashEmissions = 0;
            transientPhase = null;
            transientPhaseStartedUtcMs = 0;
            gameInstallDirOverrideForTests = null;
        }

        public static void ResetForTests()
        {
            ResetStatics();
        }

        internal static void SetGameInstallDirForTests(string path) =>
            gameInstallDirOverrideForTests = path;

        internal static bool ShouldAutoInitialize(
            bool alreadyInitialized,
            bool isEditor,
            bool isAutomationIsolated,
            bool autoInitialize,
            bool serviceInitialized,
            bool analyticsConfigured) =>
            !alreadyInitialized &&
            !isEditor &&
            !isAutomationIsolated &&
            autoInitialize &&
            serviceInitialized &&
            analyticsConfigured;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoInitialize()
        {
            CrashSentinelOptions options = ActiveOptions;
            if (!ShouldAutoInitialize(
                    initialized,
                    Application.isEditor,
                    AnalyticsBootstrap.IsAutomationIsolated,
                    options.AutoInitialize,
                    AnalyticsService.IsInitialized,
                    AnalyticsConfig.IsConfigured))
            {
                return;
            }

            initialized = true;
            try
            {
                if (options.ShouldSkipStartup != null && options.ShouldSkipStartup())
                    return;

                string subDir = CrashSentinelSanitizer.SanitizeIdentifier(
                    options.DiagnosticsSubDirectory, 48, CrashSentinelOptions.DefaultDiagnosticsSubDirectory);
                string diagnosticsRoot = Path.Combine(Application.persistentDataPath, subDir);
                string nativeCrashRoot = ResolveConfiguredNativeCrashRoot(options);
                CrashSentinelBuildInfo buildInfo = CaptureBuildInfo(options);
                CrashSentinelContext context = CaptureContext(options, null);

                ProcessStartup(
                    diagnosticsRoot,
                    nativeCrashRoot,
                    DateTime.UtcNow,
                    context,
                    AnalyticsService.SessionId,
                    buildInfo,
                    GetCurrentProcessIdentity(),
                    livenessProbe: null,
                    out bool hasDeferredWork);

                if (hasDeferredWork)
                {
                    deferredDiagnosticsRoot = diagnosticsRoot;
                    deferredNativeCrashRoot = nativeCrashRoot;
                    deferredPendingRetriesRemaining = 3;
                }

                Application.quitting -= HandleApplicationQuitting;
                Application.quitting += HandleApplicationQuitting;
                SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
                SceneManager.activeSceneChanged += HandleActiveSceneChanged;

                if (options.SpawnRunner && activeRunner == null)
                {
                    var host = new GameObject("[ZGS.CrashSentinel]");
                    host.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild;
                    UnityEngine.Object.DontDestroyOnLoad(host);
                    activeRunner = host.AddComponent<CrashSentinelRunner>();
                }
            }
            catch
            {
                // Sentinel telemetry must never block startup.
            }
        }

        /// <summary>
        /// Marks a high-priority transient lifecycle phase (for example, "feedback-submit")
        /// and optionally flushes the active sentinel immediately so hangs/crashes keep it on disk.
        /// </summary>
        public static void EnterTransientPhase(string phase, bool persistImmediately = true)
        {
            string normalized = CrashSentinelSanitizer.NormalizePhase(phase, ActiveOptions.PhaseNormalizer);
            if (normalized == "unknown")
                return;

            transientPhase = normalized;
            transientPhaseStartedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (persistImmediately)
                RefreshIfContextChanged(null);
            else
                contextDirty = true;
        }

        public static void ExitTransientPhase(string phase = null)
        {
            if (string.IsNullOrEmpty(transientPhase))
                return;
            if (!string.IsNullOrEmpty(phase) && !string.Equals(transientPhase, phase, StringComparison.Ordinal))
                return;

            transientPhase = null;
            transientPhaseStartedUtcMs = 0;
            RefreshIfContextChanged(null);
        }

        /// <summary>
        /// Notifies the sentinel that project runtime context or phase has changed.
        /// </summary>
        public static void NotifyContextChanged(bool persistImmediately = false, string sceneOverride = null)
        {
            contextDirty = true;
            if (persistImmediately)
                RefreshIfContextChanged(sceneOverride);
        }

        public static void Tick(double realtimeSeconds)
        {
            if (activeRecord == null || double.IsNaN(realtimeSeconds) || double.IsInfinity(realtimeSeconds))
                return;

            if (!string.IsNullOrEmpty(transientPhase) &&
                transientPhaseStartedUtcMs > 0 &&
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - transientPhaseStartedUtcMs >= TransientPhaseExpiryMs)
            {
                transientPhase = null;
                transientPhaseStartedUtcMs = 0;
                contextDirty = true;
            }

            bool clockMovedBackward = hasLastPollRealtime && realtimeSeconds < lastPollRealtime;
            bool pollDue = !hasLastPollRealtime ||
                           clockMovedBackward ||
                           realtimeSeconds - lastPollRealtime >= DefaultContextPollIntervalSeconds;
            if (!contextDirty && realtimeSeconds < nextHeartbeat && !pollDue)
                return;

            CrashSentinelOptions options = ActiveOptions;
            if (clockMovedBackward)
            {
                int heartbeatWindow = options.HeartbeatSeconds > 0
                    ? options.HeartbeatSeconds
                    : CrashSentinelOptions.DefaultHeartbeatSeconds;
                if (nextHeartbeat > realtimeSeconds + heartbeatWindow)
                    nextHeartbeat = realtimeSeconds + heartbeatWindow;
            }

            lastPollRealtime = realtimeSeconds;
            hasLastPollRealtime = true;
            CrashSentinelContext context = CaptureContext(options, null);
            CrashSentinelCustomField[] fields = SanitizeCustomFields(context?.CustomFields);
            string scene = CrashSentinelSanitizer.SanitizeIdentifier(context?.Scene, 64, string.Empty);
            string phase = ResolveEffectivePhase(context?.Phase, options);
            string signature = BuildContextSignature(scene, phase, fields);

            if (!contextDirty &&
                realtimeSeconds < nextHeartbeat &&
                string.Equals(observedContextSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            contextDirty = false;
            observedContextSignature = signature;
            int heartbeat = options.HeartbeatSeconds > 0
                ? options.HeartbeatSeconds
                : CrashSentinelOptions.DefaultHeartbeatSeconds;
            nextHeartbeat = realtimeSeconds + heartbeat;
            PersistActiveContext(scene, phase, fields);
        }

        public static bool TryDrainDeferredOnMainThread()
        {
            if (deferredPendingRetriesRemaining <= 0 ||
                sessionCrashEmissions >= MaxEmissionsPerStartup ||
                string.IsNullOrEmpty(deferredDiagnosticsRoot))
            {
                deferredPendingRetriesRemaining = 0;
                return true;
            }

            deferredPendingRetriesRemaining--;
            try
            {
                string diagnosticsRoot = deferredDiagnosticsRoot;
                string sentinelsDir = Path.Combine(diagnosticsRoot, SentinelsSubDir);
                string pendingDir = Path.Combine(diagnosticsRoot, PendingCrashesSubDir);
                string ledgerPath = Path.Combine(diagnosticsRoot, NativeLedgerFileName);
                string lockPath = Path.Combine(diagnosticsRoot, ProcessLockFileName);
                DateTime nowUtc = DateTime.UtcNow;
                long nowUtcMs = new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds();
                (int pid, long startFileTimeUtc) identity = GetCurrentProcessIdentity();

                using (FileStream coordinatorLock = TryAcquireNonBlockingLock(lockPath))
                {
                    if (coordinatorLock == null)
                        return deferredPendingRetriesRemaining <= 0;

                    HarvestPreviousSentinelsToPending(
                        sentinelsDir,
                        pendingDir,
                        ledgerPath,
                        activeSentinelPath,
                        deferredNativeCrashRoot,
                        nowUtc,
                        nowUtcMs,
                        identity.pid,
                        identity.startFileTimeUtc,
                        ProbeProcessLiveness);
                    DeliverPendingCrashes(pendingDir, nowUtcMs);
                }

                if (sessionCrashEmissions >= MaxEmissionsPerStartup || CountPendingCrashFiles(pendingDir) == 0)
                {
                    deferredPendingRetriesRemaining = 0;
                    return true;
                }

                return deferredPendingRetriesRemaining <= 0;
            }
            catch
            {
                return deferredPendingRetriesRemaining <= 0;
            }
        }

        public static bool ProcessStartup(
            string diagnosticsRoot,
            string nativeCrashRoot,
            DateTime nowUtc,
            CrashSentinelContext context,
            string currentSessionId,
            CrashSentinelBuildInfo buildInfo,
            (int pid, long startFileTimeUtc) processIdentity,
            Func<int, long, int, long, CrashSentinelProcessLiveness> livenessProbe,
            out bool hasDeferredWork)
        {
            hasDeferredWork = false;
            diagnosticsTrustRoot = Path.GetDirectoryName(Path.GetFullPath(diagnosticsRoot));
            sessionCrashEmissions = 0;
            string safeSessionId = CrashSentinelSanitizer.SanitizeIdentifier(
                currentSessionId, 64, Guid.NewGuid().ToString("N"));
            string sentinelsDir = Path.Combine(diagnosticsRoot, SentinelsSubDir);
            string pendingDir = Path.Combine(diagnosticsRoot, PendingCrashesSubDir);
            string ledgerPath = Path.Combine(diagnosticsRoot, NativeLedgerFileName);
            string lockPath = Path.Combine(diagnosticsRoot, ProcessLockFileName);
            string ownSentinelPath = Path.Combine(sentinelsDir, SentinelPrefix + safeSessionId + SentinelSuffix);

            long nowUtcMs = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc))
                .ToUnixTimeMilliseconds();

            bool anyAccepted = false;
            using (FileStream coordinatorLock = TryAcquireNonBlockingLock(lockPath))
            {
                if (coordinatorLock != null)
                {
                    HarvestPreviousSentinelsToPending(
                        sentinelsDir,
                        pendingDir,
                        ledgerPath,
                        ownSentinelPath,
                        nativeCrashRoot,
                        nowUtc,
                        nowUtcMs,
                        processIdentity.pid,
                        processIdentity.startFileTimeUtc,
                        livenessProbe ?? ProbeProcessLiveness);

                    anyAccepted = DeliverPendingCrashes(pendingDir, nowUtcMs);
                    if (sessionCrashEmissions < MaxEmissionsPerStartup && CountPendingCrashFiles(pendingDir) > 0)
                        hasDeferredWork = true;
                }
                else
                {
                    hasDeferredWork = true;
                }
            }

            // Arm the new session sentinel independently of prior record outcomes or lock contention.
            transientPhase = null;
            transientPhaseStartedUtcMs = 0;
            contextDirty = false;
            nextHeartbeat = 0;
            lastPollRealtime = 0;
            hasLastPollRealtime = false;
            CrashSentinelOptions options = ActiveOptions;
            (string[] baselineDirs, bool baselineComplete, string baselineRootHash) =
                CaptureBaselineCrashDirs(nativeCrashRoot);

            string safeScene = CrashSentinelSanitizer.SanitizeIdentifier(context?.Scene, 64, string.Empty);
            string safePhase = ResolveEffectivePhase(context?.Phase, options);
            CrashSentinelCustomField[] safeCustomFields = SanitizeCustomFields(context?.CustomFields);

            activeSentinelPath = ownSentinelPath;
            activeRecord = new SessionSentinelRecord
            {
                schema = 1,
                sessionId = safeSessionId,
                cleanShutdown = false,
                startedAtUtcMs = nowUtcMs,
                lastUpdatedUtcMs = nowUtcMs,
                appVersion = CrashSentinelSanitizer.SanitizeIdentifier(buildInfo.AppVersion, 64, "unknown"),
                buildRevision = CrashSentinelSanitizer.SanitizeIdentifier(buildInfo.BuildRevision, 64, "unknown"),
                buildTimeUtc = CrashSentinelSanitizer.SanitizeIdentifier(buildInfo.BuildTimeUtc, 40, "unknown"),
                platform = CrashSentinelSanitizer.SanitizeIdentifier(buildInfo.Platform, 32, "unknown"),
                graphicsApi = CrashSentinelSanitizer.SanitizeIdentifier(buildInfo.GraphicsApi, 32, "unknown"),
                lastScene = safeScene,
                lastPhase = safePhase,
                pid = processIdentity.pid,
                processStartFileTimeUtc = processIdentity.startFileTimeUtc,
                baselineComplete = baselineComplete,
                baselineRootHash = baselineRootHash,
                baselineCrashDirs = baselineDirs,
                customFields = safeCustomFields
            };
            observedContextSignature = BuildContextSignature(safeScene, safePhase, safeCustomFields);

            TryWriteJsonAtomically(ownSentinelPath, activeRecord);
            return anyAccepted;
        }

        public static void MarkCleanShutdown(
            string sentinelPath = null,
            string expectedSessionId = null,
            long? nowUtcMsOverride = null)
        {
            string path = sentinelPath ?? activeSentinelPath;
            string sessionId = expectedSessionId ?? activeRecord?.sessionId;

            if (sentinelPath == null ||
                (!string.IsNullOrEmpty(activeSentinelPath) &&
                 string.Equals(path, activeSentinelPath, StringComparison.OrdinalIgnoreCase)))
            {
                SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
                activeSentinelPath = null;
                activeRecord = null;
                nextHeartbeat = 0;
                lastPollRealtime = 0;
                hasLastPollRealtime = false;
            }

            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(sessionId))
                return;

            try
            {
                if (HasReparseAncestorForPath(path))
                    return;

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (!File.Exists(path))
                        return;

                    FileReadStatus status = TryReadSentinelOwnershipOnly(path, out SessionSentinelRecord onDisk);
                    if (status == FileReadStatus.IoError)
                    {
                        if (attempt < 2)
                            System.Threading.Thread.Sleep(attempt == 0 ? 5 : 15);
                        continue;
                    }

                    if (status != FileReadStatus.Ok || onDisk == null ||
                        !string.Equals(onDisk.sessionId, sessionId, StringComparison.Ordinal))
                    {
                        return;
                    }

                    onDisk.cleanShutdown = true;
                    if (nowUtcMsOverride.HasValue)
                        onDisk.lastUpdatedUtcMs = nowUtcMsOverride.Value;

                    bool markedClean = TryWriteJsonAtomically(path, onDisk);
                    try
                    {
                        if (!File.Exists(path))
                            return;
                        File.Delete(path);
                        return;
                    }
                    catch
                    {
                        if (markedClean && attempt == 2)
                            return;
                        if (attempt < 2)
                            System.Threading.Thread.Sleep(attempt == 0 ? 5 : 15);
                    }
                }
            }
            catch
            {
                // Shutdown cleanup must never throw.
            }
        }

        /// <summary>
        /// Updates the active crash sentinel when the app transitions to or from mobile background.
        /// Marking background state prevents normal mobile suspend/swipe-away/LMK termination from
        /// being misclassified as a foreground crash while preserving native crash attribution.
        /// </summary>
        public static void HandleApplicationPause(bool paused)
        {
            HandleApplicationPause(paused, Application.isMobilePlatform, nowUtcMsOverride: null);
        }

        internal static void HandleApplicationPause(
            bool paused,
            bool isMobilePlatform,
            long? nowUtcMsOverride = null)
        {
            if (!isMobilePlatform || activeRecord == null || string.IsNullOrEmpty(activeSentinelPath))
                return;

            try
            {
                long nowUtcMs = nowUtcMsOverride ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                activeRecord.isBackgrounded = paused;
                activeRecord.backgroundedAtUtcMs = paused ? nowUtcMs : 0L;
                activeRecord.lastUpdatedUtcMs = nowUtcMs;
                TryWriteJsonAtomically(activeSentinelPath, activeRecord);
            }
            catch
            {
                // Pause telemetry updates must never disrupt suspend/resume.
            }
        }

        private static void HandleApplicationQuitting()
        {
            MarkCleanShutdown();
        }

        private static void HandleActiveSceneChanged(Scene previous, Scene next)
        {
            transientPhase = null;
            transientPhaseStartedUtcMs = 0;
            RefreshIfContextChanged(next.name, forcePersist: true);
        }

        private static void RefreshIfContextChanged(string sceneOverride, bool forcePersist = false)
        {
            if (activeRecord == null || string.IsNullOrEmpty(activeSentinelPath))
                return;

            try
            {
                CrashSentinelOptions options = ActiveOptions;
                CrashSentinelContext context = CaptureContext(options, sceneOverride);
                string scene = CrashSentinelSanitizer.SanitizeIdentifier(
                    !string.IsNullOrEmpty(sceneOverride) ? sceneOverride : context?.Scene,
                    64,
                    string.Empty);
                string phase = ResolveEffectivePhase(context?.Phase, options);
                CrashSentinelCustomField[] fields = SanitizeCustomFields(context?.CustomFields);
                string signature = BuildContextSignature(scene, phase, fields);
                if (!forcePersist && string.Equals(observedContextSignature, signature, StringComparison.Ordinal))
                    return;

                contextDirty = false;
                observedContextSignature = signature;
                PersistActiveContext(scene, phase, fields);
            }
            catch
            {
                // Sentinel refresh must never disrupt runtime transitions.
            }
        }

        private static void PersistActiveContext(
            string scene,
            string phase,
            CrashSentinelCustomField[] fields)
        {
            if (activeRecord == null || string.IsNullOrEmpty(activeSentinelPath))
                return;

            try
            {
                activeRecord.lastScene = scene;
                activeRecord.lastPhase = phase;
                activeRecord.lastUpdatedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                activeRecord.customFields = fields;
                TryWriteJsonAtomically(activeSentinelPath, activeRecord);
            }
            catch
            {
                // Sentinel persistence must never disrupt gameplay.
            }
        }

        private static CrashSentinelBuildInfo CaptureBuildInfo(CrashSentinelOptions options)
        {
            if (options.BuildInfoProvider != null)
            {
                try { return options.BuildInfoProvider(); }
                catch { /* fall back to Unity defaults */ }
            }

            return new CrashSentinelBuildInfo(
                Application.version,
                "unknown",
                "unknown",
                Application.platform.ToString(),
                SystemInfo.graphicsDeviceType.ToString());
        }

        private static CrashSentinelContext CaptureContext(CrashSentinelOptions options, string sceneOverride)
        {
            if (options.ContextProvider != null)
            {
                try
                {
                    CrashSentinelContext provided = options.ContextProvider();
                    if (provided != null)
                    {
                        if (!string.IsNullOrEmpty(sceneOverride))
                            provided.Scene = sceneOverride;
                        return provided;
                    }
                }
                catch
                {
                    // Fall back to active scene.
                }
            }

            string sceneName = sceneOverride;
            if (string.IsNullOrEmpty(sceneName))
            {
                try { sceneName = SceneManager.GetActiveScene().name; }
                catch { sceneName = string.Empty; }
            }

            return new CrashSentinelContext(sceneName, "startup", null);
        }

        private static string ResolveEffectivePhase(string providerPhase, CrashSentinelOptions options)
        {
            if (!string.IsNullOrEmpty(transientPhase))
                return CrashSentinelSanitizer.NormalizePhase(transientPhase, options.PhaseNormalizer);
            if (!string.IsNullOrEmpty(providerPhase))
                return CrashSentinelSanitizer.NormalizePhase(providerPhase, options.PhaseNormalizer);
            return "startup";
        }

        private static string ResolveConfiguredNativeCrashRoot(CrashSentinelOptions options)
        {
            if (options.NativeCrashRootProvider != null)
            {
                try { return options.NativeCrashRootProvider(); }
                catch { return null; }
            }

            return ResolveWindowsNativeCrashRoot();
        }

        private sealed class CrashSentinelRunner : MonoBehaviour
        {
            private bool deferredDrained;
            private int deferredDrainAttempts;
            private double nextDeferredAttempt;

            private void Update()
            {
                if (!ReferenceEquals(activeRunner, this))
                {
                    Destroy(gameObject);
                    return;
                }

                double now = Time.realtimeSinceStartupAsDouble;
                CrashSentinel.Tick(now);

                if (!deferredDrained && now >= nextDeferredAttempt)
                {
                    deferredDrainAttempts++;
                    try
                    {
                        if (CrashSentinel.TryDrainDeferredOnMainThread() || deferredDrainAttempts >= 3)
                            deferredDrained = true;
                        else
                            nextDeferredAttempt = now + 10;
                    }
                    catch
                    {
                        if (deferredDrainAttempts >= 3)
                            deferredDrained = true;
                        else
                            nextDeferredAttempt = now + 10;
                    }
                }
            }

            private void OnApplicationPause(bool paused)
            {
                if (!ReferenceEquals(activeRunner, this))
                    return;

                CrashSentinel.HandleApplicationPause(paused);
            }

            private void OnDestroy()
            {
                if (ReferenceEquals(activeRunner, this))
                    activeRunner = null;
            }
        }
    }
}
