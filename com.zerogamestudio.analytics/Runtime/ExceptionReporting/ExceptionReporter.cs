using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ZGS.Analytics
{
    /// <summary>
    /// Shared cross-project managed exception reporter for Zero OS Analytics.
    /// Owns stack sanitization, owned-frame preservation, normalized stack fingerprinting,
    /// per-session quota/dedup/recurring escalation, bounded worker-thread fatal spooling &amp;
    /// cross-version-safe replay, build identity propagation, and server-driven mute enforcement.
    /// </summary>
    public static class ExceptionReporter
    {
        public const int DefaultMaxReportsPerSession = 10;
        public const int DefaultRecurringReportThreshold = 10;

        private const int MaxMessageLength = 512;
        private const int MaxStackTopLength = 1024;
        private const int MaxSceneLength = 64;
        private const int MaxExceptionTypeLength = 128;
        private const int MaxStackFrames = 5;
        private const int MaxOwnedFrameScanLines = 32;
        private const int MaxAppendedOwnedFrames = 2;
        private const int MaxAppendedOwnedChars = 384;
        private const int MaxPendingFatalSlots = 4;
        private const int MaxPendingFatalFilesToScan = 8;
        private const int MaxForeignFilesToSkipPerPass = 32;
        private const int MaxStrayFilesToEnumerate = 64;
        private const int MaxAutoReplayFollowUpPasses = 16;
        private const int MaxFailedBackoffEntries = 64;
        private const int MaxPendingFileBytes = 64 * 1024;
        private const int MaxReplayPassBudgetMs = 2000;
        private const int MaxRecurringMainThreadWaitMs = 50;
        private const int RecurringFailureBackoffMs = 5000;
        private const int MaxConsecutiveReplayFailures = 2;
        private const int MaxTerminallyHandledTrackedFiles = 64;
        private const int MaxPendingUnobservedTaskExceptions = 8;
        private const int MaxExceptionUnwrapDepth = 8;
        private const int MaxResourceKeyLength = 128;
        private const int MaxResourceOperationLength = 64;
        private const int MaxResourceFrameTokenLength = 80;
        private const long MinValidUnixMs = 1577836800000L; // 2020-01-01T00:00:00Z
        private const long MaxFutureToleranceMs = 86_400_000L; // 1 day
        private const int MaxPendingAgeDays = 14;
        private const string PendingFatalsSubDir = "pending-fatals";
        private const string PendingFatalSlotPrefix = "fatal-slot-";
        private const string PendingFatalPrefix = "fatal-";
        private const string PendingFatalSuffix = ".v1.json";

        private enum StackReservationKind
        {
            Initial = 0,
            FatalUpgrade = 1,
            RecurringEscalation = 2
        }

        private struct StackReportState
        {
            public bool CommittedInitial;
            public bool CommittedFatal;
            public bool CommittedRecurring;
            public bool InFlightInitial;
            public bool InFlightFatal;
            public bool InFlightRecurring;
            public int OccurrenceCount;
            public long RecurringRetryAfterTicks;
        }

        private readonly struct PendingUnobservedTaskRecord
        {
            public readonly long SessionGen;
            public readonly string ExceptionType;
            public readonly string Message;
            public readonly string StackTrace;

            public PendingUnobservedTaskRecord(long sessionGen, string exceptionType, string message, string stackTrace)
            {
                SessionGen = sessionGen;
                ExceptionType = exceptionType;
                Message = message;
                StackTrace = stackTrace;
            }
        }

        private static readonly object Sync = new();
        private static readonly object UnobservedTaskSync = new();
        private static readonly List<PendingUnobservedTaskRecord> PendingUnobservedTasks =
            new(MaxPendingUnobservedTaskExceptions);
        private static int pendingUnobservedTaskCount;
        private static readonly Dictionary<string, StackReportState> ReportedStacks =
            new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> TerminallyHandledPendingFiles =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> StrayScanWatermarks =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex WindowsPath = new(
            @"(?i)(?:[a-z]:[\\/]|\\\\)[^\r\n\t]*",
            RegexOptions.Compiled);
        private static readonly Regex UnixPath = new(
            @"(?<![\w:])/(?:Users|home|private|var|tmp|opt|mnt|Volumes|storage|data|sdcard|Android|proc|etc|System)/[^\r\n\t )\]]*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex LineNumber = new(
            @"(?i)(?::line\s+\d+|:\d+)(?=\)?(?:\s|$))",
            RegexOptions.Compiled);
        private static readonly Regex Address = new(
            @"(?i)(?:0x[0-9a-f]+|\[0x[0-9a-f]+\])",
            RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex FrameUnityLocationSuffix = new(
            @"\)\s+\(at\s+.+\)\s*$",
            RegexOptions.Compiled);
        private static readonly Regex FrameClrLocationSuffix = new(
            @"\)(?:\s+(?:\[0x[0-9a-fA-F]+\]|0x[0-9a-fA-F]+))?\s+in\s+.+$",
            RegexOptions.Compiled);
        private static readonly Regex FrameTrailingAddressSuffix = new(
            @"\)\s+(?:\[0x[0-9a-fA-F]+\]|0x[0-9a-fA-F]+)\s*$",
            RegexOptions.Compiled);
        private static readonly Regex FrameSpaceBeforeParen = new(
            @"\s+\(",
            RegexOptions.Compiled);
        private static readonly Regex Hex32Pattern = new(
            @"\A[0-9a-f]{32}\z",
            RegexOptions.Compiled);
        private static readonly Regex StackHashPattern = new(
            @"\A[0-9a-f]{16}\z",
            RegexOptions.Compiled);
        private static readonly Regex ResourceUnsafePathPattern = new(
            @"(?i)(?:^[a-z]:[/\\]|^\\\\|^/(?:Users|home|private|var|tmp|opt|mnt|Volumes|storage|data|sdcard|Android|proc|etc|System)/)",
            RegexOptions.Compiled);
        private static readonly Regex ResourceOpBadCharsPattern = new(
            @"[^A-Za-z0-9_.-]+",
            RegexOptions.Compiled);
        private static readonly Regex ResourceFrameBadCharsPattern = new(
            @"[^A-Za-z0-9_./-]+",
            RegexOptions.Compiled);

        private static int reportCount;
        private static long sessionGeneration;
        private static volatile bool enabled;
        private static volatile bool listenersRegistered;
        private static volatile int mainThreadId;
        private static volatile bool workerSpoolEnabled;
        private static volatile bool testSnapshotOnly;
        private static volatile bool autoReplayScheduled;
        private static volatile string currentScene = string.Empty;
        private static volatile string configuredCodeRevision = string.Empty;
        private static volatile ExceptionReportingOptions activeOptions = new();
        private static volatile RuntimeSnapshot cachedSnapshot = RuntimeSnapshot.Empty;

        [ThreadStatic]
        private static bool reporting;

        public static bool IsEnabled => enabled;

        private sealed class RuntimeSnapshot
        {
            public static readonly RuntimeSnapshot Empty = new(
                string.Empty, string.Empty, false, false, false, false, 0, string.Empty,
                default, AnalyticsBuildPurpose.Off);

            public readonly string PersistentDataPath;
            public readonly string Scene;
            public readonly bool IsEditor;
            public readonly bool IsDebugRun;
            public readonly bool WorkerSpoolEnabled;
            public readonly bool IsModded;
            public readonly int ActiveModCount;
            public readonly string ActiveModSetFingerprint;
            public readonly ExceptionBuildIdentity BuildIdentity;
            public readonly AnalyticsBuildPurpose BuildPurpose;

            public RuntimeSnapshot(
                string persistentDataPath,
                string scene,
                bool isEditor,
                bool isDebugRun,
                bool workerSpoolEnabled,
                bool isModded,
                int activeModCount,
                string activeModSetFingerprint,
                ExceptionBuildIdentity buildIdentity,
                AnalyticsBuildPurpose buildPurpose = AnalyticsBuildPurpose.Release)
            {
                PersistentDataPath = persistentDataPath ?? string.Empty;
                Scene = scene ?? string.Empty;
                IsEditor = isEditor;
                IsDebugRun = isDebugRun;
                WorkerSpoolEnabled = workerSpoolEnabled;
                IsModded = isModded;
                ActiveModCount = activeModCount;
                ActiveModSetFingerprint = activeModSetFingerprint ?? string.Empty;
                BuildIdentity = buildIdentity;
                BuildPurpose = buildPurpose;
            }
        }

        private enum PendingReadStatus
        {
            Ok,
            IoError,
            Corrupt,
            ForeignApp
        }

        private enum PendingFileOutcome
        {
            Handled,
            ForeignApp,
            RetryLater
        }

        [Serializable]
        private sealed class PendingWorkerFatalRecord
        {
            public int schema = 1;
            public string eventId;
            public long occurredAtUnixMs;
            public string exceptionType;
            public string message;
            public string stackHash;
            public string stackTop;
            public string scene;
            public bool runActive;
            public string runId;
            public string runMode;
            public float elapsedRunSeconds;
            public int roomIndex;
            public bool isEditor;
            public bool isDebugRun;
            public bool isModded;
            public int activeModCount;
            public string activeModSetFingerprint;
            public string codeRevision;
            public string appVersion;
            public string appId;
            public string buildGuid;
            public string platform;
            public string platformFamily;
            public string storeChannel;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            UnregisterListeners();
            lock (Sync)
            {
                ReportedStacks.Clear();
                TerminallyHandledPendingFiles.Clear();
                StrayScanWatermarks.Clear();
                reportCount = 0;
            }

            Interlocked.Increment(ref sessionGeneration);
            enabled = false;
            mainThreadId = 0;
            workerSpoolEnabled = false;
            testSnapshotOnly = false;
            autoReplayScheduled = false;
            currentScene = string.Empty;
            configuredCodeRevision = string.Empty;
            activeOptions = new ExceptionReportingOptions();
            cachedSnapshot = RuntimeSnapshot.Empty;
            reporting = false;
        }

        public static void ConfigureCodeRevision(string rawRevision)
        {
            configuredCodeRevision = ExceptionVersionNormalizer.NormalizeCodeRevision(rawRevision);
            if (IsKnownMainThread())
                RefreshMainThreadSnapshot();
        }

        private static bool HasAuthorizedDelivery(ExceptionReportingOptions opts) =>
            testSnapshotOnly || opts?.EventSink != null || AnalyticsBootstrap.IsDefaultEventDeliveryActive;

        private static bool HasDurableSpoolDelivery(ExceptionReportingOptions opts, string targetAppId) =>
            testSnapshotOnly || opts?.EventSink != null || AnalyticsBootstrap.IsDefaultDurableEventStoreActiveForApp(targetAppId);

        internal static void OnDefaultDeliveryShutdown()
        {
            ExceptionReportingOptions opts = activeOptions;
            // Custom EventSink callers manage their own lifecycle independently of AnalyticsService.
            if (opts?.EventSink != null)
                return;

            Interlocked.Increment(ref sessionGeneration);
            enabled = false;
            workerSpoolEnabled = false;
            autoReplayScheduled = false;
            UnregisterListeners();
            cachedSnapshot = RuntimeSnapshot.Empty;
            lock (Sync)
            {
                ReportedStacks.Clear();
                reportCount = 0;
            }
        }

        /// <summary>
        /// Explicitly enables unified managed exception reporting with optional per-game hooks.
        /// Idempotent and safe to call from AfterAssembliesLoaded or BeforeSceneLoad.
        /// Default SDK reporting (no custom EventSink) strictly requires active normal event delivery.
        /// </summary>
        public static void Enable(ExceptionReportingOptions options = null)
        {
            ExceptionReportingOptions cloned = CloneOptions(options);
            bool wasEnabled = enabled;
            activeOptions = cloned;
            if (!HasAuthorizedDelivery(cloned))
            {
                Interlocked.Increment(ref sessionGeneration);
                enabled = false;
                workerSpoolEnabled = false;
                autoReplayScheduled = false;
                UnregisterListeners();
                return;
            }
            if (!wasEnabled)
            {
                Interlocked.Increment(ref sessionGeneration);
                ClearPendingUnobservedTaskExceptions();
                lock (Sync)
                {
                    ReportedStacks.Clear();
                    reportCount = 0;
                }
            }
            else if (!cloned.EnableUnobservedTaskExceptionCapture)
            {
                ClearPendingUnobservedTaskExceptions();
            }
            enabled = true;
            workerSpoolEnabled = activeOptions.EnableWorkerFatalSpool;
            if (CoroutineRunner.IsMainThread())
            {
                mainThreadId = Thread.CurrentThread.ManagedThreadId;
                try { currentScene = SceneManager.GetActiveScene().name ?? string.Empty; }
                catch { currentScene = string.Empty; }
                RefreshMainThreadSnapshot();
                if (cloned.EnableUnobservedTaskExceptionCapture && !AnalyticsBootstrap.IsAutomationIsolated)
                {
                    try { _ = CoroutineRunner.Instance; }
                    catch { }
                }
            }
            RegisterListeners();
        }

        public static void Disable()
        {
            Interlocked.Increment(ref sessionGeneration);
            enabled = false;
            autoReplayScheduled = false;
            UnregisterListeners();
        }

        public static void SetWorkerSpoolEnabled(bool spoolEnabled)
        {
            workerSpoolEnabled = spoolEnabled;
            if (IsKnownMainThread())
                RefreshMainThreadSnapshot();
        }

        public static bool TryReplayPendingWorkerFatalsOnMainThread()
        {
            long expectedSessionGen = Volatile.Read(ref sessionGeneration);
            RuntimeSnapshot snap = cachedSnapshot;
            ExceptionReportingOptions opts = activeOptions;
            if (!enabled ||
                !IsKnownMainThread() ||
                !workerSpoolEnabled ||
                snap.IsEditor ||
                !HasAuthorizedDelivery(opts) ||
                !HasDurableSpoolDelivery(opts, snap.BuildIdentity.AppId))
            {
                return true;
            }
            return ReplayPendingWorkerFatals(snap.PersistentDataPath, expectedSessionGen, snap, opts);
        }

        internal static void ScheduleStartupReplayOnMainThread()
        {
            long expectedSessionGen = Volatile.Read(ref sessionGeneration);
            if (TryReplayPendingWorkerFatalsOnMainThread())
                return;
            if (autoReplayScheduled || !IsKnownMainThread() || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                return;
            CoroutineRunner runner = CoroutineRunner.Instance;
            if (runner == null)
                return;
            autoReplayScheduled = true;
            runner.StartCoroutine(ReplayFollowUpCoroutine(expectedSessionGen));
        }

        private static System.Collections.IEnumerator ReplayFollowUpCoroutine(long expectedSessionGen)
        {
            try
            {
                for (int pass = 0; pass < MaxAutoReplayFollowUpPasses; pass++)
                {
                    yield return null;
                    if (!enabled || !IsKnownMainThread() || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                        yield break;
                    string beforeWatermarks = SnapshotWatermarksKey();
                    if (TryReplayPendingWorkerFatalsOnMainThread())
                        yield break;
                    string afterWatermarks = SnapshotWatermarksKey();
                    // Stop once a full scan wraps around with no forward watermark progress (only permanent foreign files left).
                    if (string.IsNullOrEmpty(afterWatermarks) ||
                        string.Equals(beforeWatermarks, afterWatermarks, StringComparison.Ordinal))
                    {
                        yield break;
                    }
                }
            }
            finally
            {
                if (Volatile.Read(ref sessionGeneration) == expectedSessionGen)
                    autoReplayScheduled = false;
            }
        }

        private static string SnapshotWatermarksKey()
        {
            lock (Sync)
            {
                if (StrayScanWatermarks.Count == 0)
                    return string.Empty;
                var sb = new StringBuilder();
                foreach (var kv in StrayScanWatermarks)
                {
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append(';');
                }
                return sb.ToString();
            }
        }

        public static bool CanNotifySuppressedExceptionOnCurrentThread()
        {
            ExceptionReportingOptions opts = activeOptions;
            int maxReports = ClampMaxReports(opts);
            return enabled && IsKnownMainThread() && Volatile.Read(ref reportCount) < maxReports;
        }

        /// <summary>
        /// Generic bridge for exceptions suppressed by a project log guard (e.g. BoundedLogGuard)
        /// so RecurringReportThreshold remains reachable without raising per-signature log caps.
        /// </summary>
        public static ExceptionSubmissionOutcome NotifySuppressedException(
            string exceptionType,
            string message,
            string stackTrace)
        {
            if (!enabled || string.IsNullOrWhiteSpace(stackTrace))
                return ExceptionSubmissionOutcome.Disabled;
            long capturedSessionGen = Volatile.Read(ref sessionGeneration);
            ExceptionReportingOptions capturedOpts = activeOptions;
            if (Volatile.Read(ref reportCount) >= ClampMaxReports(capturedOpts))
                return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;

            string resolvedType = !string.IsNullOrEmpty(exceptionType)
                ? exceptionType
                : ExtractExceptionType(message, capturedOpts);
            if (!enabled || Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                return ExceptionSubmissionOutcome.Disabled;
            return TryReportInternal(message, stackTrace, fatal: false, resolvedType, capturedSessionGen);
        }

        /// <summary>
        /// Emits a game-specific synthetic exception event (e.g. state-machine fault recovery)
        /// through the shared sanitization, dedup, quota, build-identity, and mute-policy pipeline.
        /// </summary>
        public static ExceptionSubmissionOutcome ReportCustomException(
            string exceptionType,
            string message,
            string syntheticStack,
            bool fatal = false,
            bool recurring = true,
            int occurrenceCount = 1,
            bool durable = true,
            IReadOnlyDictionary<string, object> extraProperties = null)
        {
            if (!enabled || reporting)
                return ExceptionSubmissionOutcome.Disabled;

            reporting = true;
            try
            {
                long capturedSessionGen = Volatile.Read(ref sessionGeneration);
                if (mainThreadId == 0)
                {
                    mainThreadId = Thread.CurrentThread.ManagedThreadId;
                    RefreshMainThreadSnapshot();
                }

                if (!IsKnownMainThread())
                    return ExceptionSubmissionOutcome.Disabled;

                if (!HasAuthorizedDelivery(activeOptions))
                    return ExceptionSubmissionOutcome.Disabled;

                RefreshMainThreadSnapshot();
                RuntimeSnapshot mainSnap = cachedSnapshot;
                if (ExceptionPolicyStore.IsMuted(mainSnap.BuildIdentity))
                {
                    ExceptionPolicyStore.RecordMutedException();
                    return ExceptionSubmissionOutcome.MutedByPolicy;
                }

                ExceptionReportingOptions opts = activeOptions;
                int maxReports = ClampMaxReports(opts);
                string stackHash = ComputeStackHash(syntheticStack);
                int clampedCount = Math.Max(1, occurrenceCount);
                bool reservationOwned = false;
                bool durableWaitFailed = false;
                bool isBoundedNonFatalDurable = !fatal && durable;

                lock (Sync)
                {
                    if (!enabled || Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                        return ExceptionSubmissionOutcome.Disabled;
                    bool exists = ReportedStacks.TryGetValue(stackHash, out StackReportState existing);
                    bool alreadyReported =
                        exists &&
                        (existing.CommittedInitial || existing.CommittedFatal || existing.CommittedRecurring ||
                         existing.InFlightInitial || existing.InFlightFatal || existing.InFlightRecurring);
                    if (alreadyReported || reportCount >= maxReports)
                        return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;
                    if (isBoundedNonFatalDurable &&
                        exists &&
                        existing.RecurringRetryAfterTicks > 0 &&
                        Stopwatch.GetTimestamp() < existing.RecurringRetryAfterTicks)
                    {
                        return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;
                    }
                    ReportedStacks[stackHash] = new StackReportState
                    {
                        InFlightInitial = true,
                        InFlightFatal = fatal,
                        InFlightRecurring = recurring,
                        OccurrenceCount = clampedCount,
                        RecurringRetryAfterTicks = exists ? existing.RecurringRetryAfterTicks : 0,
                    };
                    reportCount++;
                    reservationOwned = true;
                }

                try
                {
                    ExceptionContextSnapshot ctx = CaptureMainThreadGameContext(opts, mainSnap);
                    if (!enabled ||
                        Volatile.Read(ref sessionGeneration) != capturedSessionGen ||
                        !HasAuthorizedDelivery(opts))
                    {
                        return ExceptionSubmissionOutcome.Disabled;
                    }
                    var properties = BuildEventProperties(
                        fatal: fatal,
                        exceptionType: NormalizeExceptionType(exceptionType),
                        message: Truncate(Sanitize(message), MaxMessageLength),
                        stackHash: stackHash,
                        stackTop: BuildStackTop(syntheticStack, opts.OwnedFramePrefixes),
                        scene: Truncate(Sanitize(!string.IsNullOrEmpty(ctx.Scene) ? ctx.Scene : currentScene), MaxSceneLength),
                        ctx: ctx,
                        mainSnap: mainSnap,
                        occurrenceCount: clampedCount,
                        recurring: recurring,
                        extraProperties: extraProperties);

                    bool accepted = InvokeMainThreadEventSinkWithBudget(
                        opts,
                        properties,
                        fatal: fatal,
                        durable: durable,
                        out durableWaitFailed);
                    if (!accepted)
                        return ExceptionSubmissionOutcome.TransientFailure;
                    CommitStackReservation(capturedSessionGen, stackHash, StackReservationKind.Initial, fatal, recurring);
                    reservationOwned = false;
                    return ExceptionSubmissionOutcome.Enqueued;
                }
                finally
                {
                    if (reservationOwned)
                    {
                        RollbackStackReservation(
                            capturedSessionGen,
                            stackHash,
                            StackReservationKind.Initial,
                            fatal,
                            recurring,
                            applyRecurringBackoff: durableWaitFailed);
                    }
                }
            }
            catch
            {
                return ExceptionSubmissionOutcome.TransientFailure;
            }
            finally
            {
                reporting = false;
            }
        }

        /// <summary>
        /// Drains unobserved background Task exceptions buffered from the CLR finalizer thread
        /// onto the Unity main thread. Uses a single volatile read when empty (zero locks/allocs).
        /// </summary>
        public static int TryDrainPendingUnobservedTaskExceptionsOnMainThread()
        {
            if (Volatile.Read(ref pendingUnobservedTaskCount) == 0)
                return 0;
            if (!enabled)
                return 0;
            if (mainThreadId == 0 && CoroutineRunner.IsMainThread())
            {
                mainThreadId = Thread.CurrentThread.ManagedThreadId;
                RefreshMainThreadSnapshot();
            }
            if (!IsKnownMainThread())
                return 0;
            if (!(activeOptions?.EnableUnobservedTaskExceptionCapture ?? true))
            {
                ClearPendingUnobservedTaskExceptions();
                return 0;
            }

            PendingUnobservedTaskRecord[] drained;
            lock (UnobservedTaskSync)
            {
                if (PendingUnobservedTasks.Count == 0)
                {
                    Volatile.Write(ref pendingUnobservedTaskCount, 0);
                    return 0;
                }
                drained = PendingUnobservedTasks.ToArray();
                PendingUnobservedTasks.Clear();
                Volatile.Write(ref pendingUnobservedTaskCount, 0);
            }

            long currentGen = Volatile.Read(ref sessionGeneration);
            int reported = 0;
            for (int i = 0; i < drained.Length; i++)
            {
                PendingUnobservedTaskRecord item = drained[i];
                if (item.SessionGen != currentGen || !enabled || !(activeOptions?.EnableUnobservedTaskExceptionCapture ?? true))
                    continue;
                if (TryReportInternal(item.Message, item.StackTrace, fatal: false, item.ExceptionType, item.SessionGen)
                    == ExceptionSubmissionOutcome.Enqueued)
                {
                    reported++;
                }
            }
            return reported;
        }

        /// <summary>
        /// Reports a non-fatal resource / Addressables / asset load failure through the unified
        /// sanitization, key-based dedup, quota, build-identity, and mute-policy pipeline.
        /// </summary>
        public static ExceptionSubmissionOutcome ReportResourceLoadFailure(
            string exceptionType,
            string operationName,
            string assetKey,
            string detail = null,
            IReadOnlyDictionary<string, object> extraProperties = null)
        {
            if (!enabled || reporting)
                return ExceptionSubmissionOutcome.Disabled;

            try
            {
                string safeType = NormalizeExceptionType(exceptionType);
                if (string.Equals(safeType, "unknown", StringComparison.Ordinal))
                    safeType = "ResourceLoadException";
                string safeKey = SanitizeResourceKey(assetKey);
                string safeOp = SanitizeResourceOperation(operationName);
                string safeDetail = Truncate(Sanitize(detail), MaxMessageLength);

                // Exclude operationName from syntheticStack when assetKey yields a valid frame token
                // so chained load ops (e.g. CompletedOperation + ChainOperation) collapse into 1 report.
                string frameToken = !string.Equals(safeKey, "unknown", StringComparison.Ordinal)
                    ? SanitizeResourceFrameToken(safeKey)
                    : "unknown";
                if (string.Equals(frameToken, "unknown", StringComparison.Ordinal))
                    frameToken = SanitizeResourceFrameToken(safeOp);
                string syntheticStack = "ZGS.Analytics.ResourceLoadFailure." + frameToken + " ()";

                string message = !string.Equals(safeKey, "unknown", StringComparison.Ordinal)
                    ? $"{safeType}: resource load failed (key={safeKey}, op={safeOp})"
                    : $"{safeType}: resource load failed (op={safeOp})";
                if (!string.IsNullOrEmpty(safeDetail))
                    message += ": " + safeDetail;

                var merged = new Dictionary<string, object>(4 + (extraProperties?.Count ?? 0))
                {
                    ["resource_key"] = safeKey,
                    ["resource_operation"] = safeOp
                };
                if (extraProperties != null)
                {
                    foreach (var kv in extraProperties)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null && !merged.ContainsKey(kv.Key))
                            merged[kv.Key] = kv.Value;
                    }
                }

                return ReportCustomException(
                    exceptionType: safeType,
                    message: message,
                    syntheticStack: syntheticStack,
                    fatal: false,
                    recurring: false,
                    occurrenceCount: 1,
                    durable: false,
                    extraProperties: merged);
            }
            catch
            {
                return ExceptionSubmissionOutcome.TransientFailure;
            }
        }

        public static Dictionary<string, object> EnsureExceptionCodeRevision(
            string eventName,
            Dictionary<string, object> parameters,
            string rawCodeRevision)
        {
            if ((!string.Equals(eventName, "app_exception", StringComparison.Ordinal) &&
                 !string.Equals(eventName, "error", StringComparison.Ordinal)) ||
                parameters == null)
            {
                return parameters;
            }
            if (parameters.ContainsKey("code_revision"))
                return parameters;
            if (parameters.TryGetValue("worker_thread_replay", out object replayFlag) && replayFlag is true)
                return parameters;

            string normalized = ExceptionVersionNormalizer.NormalizeCodeRevision(rawCodeRevision);
            if (string.IsNullOrEmpty(normalized))
                return parameters;

            return new Dictionary<string, object>(parameters)
            {
                ["code_revision"] = normalized
            };
        }

        private static void RegisterListeners()
        {
            if (listenersRegistered)
                return;
            listenersRegistered = true;
            Application.logMessageReceived -= HandleLogMessage;
            Application.logMessageReceived += HandleLogMessage;
            AppDomain.CurrentDomain.UnhandledException -= HandleUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += HandleUnhandledException;
            TaskScheduler.UnobservedTaskException -= HandleUnobservedTaskException;
            TaskScheduler.UnobservedTaskException += HandleUnobservedTaskException;
            SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
            SceneManager.activeSceneChanged += HandleActiveSceneChanged;
        }

        private static void UnregisterListeners()
        {
            listenersRegistered = false;
            Application.logMessageReceived -= HandleLogMessage;
            AppDomain.CurrentDomain.UnhandledException -= HandleUnhandledException;
            TaskScheduler.UnobservedTaskException -= HandleUnobservedTaskException;
            SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
            ClearPendingUnobservedTaskExceptions();
        }

        private static void ClearPendingUnobservedTaskExceptions()
        {
            lock (UnobservedTaskSync)
            {
                PendingUnobservedTasks.Clear();
                Volatile.Write(ref pendingUnobservedTaskCount, 0);
            }
        }

        private static void HandleUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs args)
        {
            try
            {
                if (!enabled || args?.Exception == null)
                    return;
                // Capture sessionGeneration BEFORE reading activeOptions so a concurrent Disable/Enable
                // cannot invoke Session 1 callbacks or stamp Session 1 exceptions with Session 2's generation.
                long capturedGen = Volatile.Read(ref sessionGeneration);
                ExceptionReportingOptions capturedOpts = activeOptions;
                if (capturedOpts != null && !capturedOpts.EnableUnobservedTaskExceptionCapture)
                    return;
                try { args.SetObserved(); } catch { }
                EnqueueUnobservedTaskExceptionCore(args.Exception, capturedOpts, capturedGen);
            }
            catch
            {
                // Never throw on the CLR finalizer thread.
            }
        }

        private static bool EnqueueUnobservedTaskExceptionCore(
            Exception rawException,
            ExceptionReportingOptions opts,
            long capturedGen)
        {
            if (!enabled || rawException == null)
                return false;
            if (opts != null && !opts.EnableUnobservedTaskExceptionCapture)
                return false;

            Exception unwrapped = UnwrapUnobservedException(rawException);
            if (unwrapped == null)
                return false;

            string exceptionType = SafeGetUnhandledExceptionType(unwrapped, unwrapped, opts);
            string message = SafeGetUnhandledExceptionMessage(unwrapped, unwrapped, opts);
            string stackTrace = SafeGetUnhandledExceptionStackTrace(unwrapped);

            if (!enabled || Volatile.Read(ref sessionGeneration) != capturedGen)
                return false;

            lock (UnobservedTaskSync)
            {
                if (!enabled ||
                    Volatile.Read(ref sessionGeneration) != capturedGen ||
                    !(activeOptions?.EnableUnobservedTaskExceptionCapture ?? true))
                {
                    return false;
                }
                if (PendingUnobservedTasks.Count >= MaxPendingUnobservedTaskExceptions)
                    return false;
                PendingUnobservedTasks.Add(new PendingUnobservedTaskRecord(
                    capturedGen,
                    exceptionType,
                    message,
                    stackTrace));
                Volatile.Write(ref pendingUnobservedTaskCount, PendingUnobservedTasks.Count);
                return true;
            }
        }

        internal static Exception UnwrapUnobservedException(Exception exception, int depth = 0)
        {
            if (exception == null)
                return null;
            if (depth > MaxExceptionUnwrapDepth)
                return exception;
            if (exception is OperationCanceledException)
                return null;
            if (exception is AggregateException aggregate)
            {
                var inners = aggregate.InnerExceptions;
                if (inners == null || inners.Count == 0)
                    return exception;
                for (int i = 0; i < inners.Count; i++)
                {
                    Exception candidate = UnwrapUnobservedException(inners[i], depth + 1);
                    if (candidate != null)
                        return candidate;
                }
                return null;
            }
            return exception;
        }

        private static bool ContainsUnsafeResourcePathOrUri(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;
            if (value[0] == '/' || value[0] == '\\')
                return true;
            if (value.IndexOf("://", StringComparison.Ordinal) >= 0 ||
                value.IndexOf('\\') >= 0 ||
                value.IndexOf('?') >= 0 ||
                value.IndexOf('#') >= 0 ||
                value.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                value.IndexOf('\r') >= 0 ||
                value.IndexOf('\n') >= 0 ||
                value.IndexOf('\t') >= 0)
            {
                return true;
            }
            if (ResourceUnsafePathPattern.IsMatch(value) ||
                WindowsPath.IsMatch(value) ||
                UnixPath.IsMatch(value))
            {
                return true;
            }
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch < 32 || ch == 127)
                    return true;
            }
            return false;
        }

        internal static string SanitizeResourceKey(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
                return "unknown";
            string trimmed = rawKey.Trim();
            if (ContainsUnsafeResourcePathOrUri(trimmed))
                return "unknown";
            return trimmed.Length <= MaxResourceKeyLength
                ? trimmed
                : trimmed.Substring(0, MaxResourceKeyLength);
        }

        internal static string SanitizeResourceOperation(string rawOp)
        {
            if (string.IsNullOrWhiteSpace(rawOp))
                return "ResourceLoad";
            string trimmed = rawOp.Trim();
            if (ContainsUnsafeResourcePathOrUri(trimmed))
                return "ResourceLoad";
            string cleaned = ResourceOpBadCharsPattern.Replace(trimmed, "_").Trim('_', '.');
            if (cleaned.Length == 0)
                return "ResourceLoad";
            return cleaned.Length <= MaxResourceOperationLength
                ? cleaned
                : cleaned.Substring(0, MaxResourceOperationLength);
        }

        private static string SanitizeResourceFrameToken(string raw)
        {
            string cleaned = ResourceFrameBadCharsPattern.Replace((raw ?? string.Empty).Trim(), "_");
            while (cleaned.IndexOf("..", StringComparison.Ordinal) >= 0)
                cleaned = cleaned.Replace("..", "_");
            cleaned = cleaned.Trim('_', '.', '/');
            if (cleaned.Length == 0)
                return "unknown";
            return cleaned.Length <= MaxResourceFrameTokenLength
                ? cleaned
                : cleaned.Substring(0, MaxResourceFrameTokenLength);
        }

        private static void HandleActiveSceneChanged(Scene previous, Scene next)
        {
            currentScene = next.name ?? string.Empty;
            RefreshMainThreadSnapshot();
        }

        private static void HandleLogMessage(string condition, string stackTrace, LogType type)
        {
            if (!enabled || type != LogType.Exception)
                return;
            long capturedSessionGen = Volatile.Read(ref sessionGeneration);
            ExceptionReportingOptions capturedOpts = activeOptions;
            string exType = ExtractExceptionType(condition, capturedOpts);
            if (!enabled || Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                return;
            TryReportInternal(condition, stackTrace, fatal: false, exType, capturedSessionGen);
        }

        private static void HandleUnhandledException(object sender, UnhandledExceptionEventArgs args)
        {
            if (!enabled)
                return;
            // Capture session generation and options BEFORE invoking any project unwrapper/summarizer callbacks
            // so a Shutdown/re-Enable racing with callback execution cannot leak an old crash into a new session.
            long capturedSessionGen = Volatile.Read(ref sessionGeneration);
            ExceptionReportingOptions capturedOpts = activeOptions;

            object rawObj = null;
            try { rawObj = args?.ExceptionObject; } catch { }

            Exception exception = rawObj as Exception;
            string exceptionType = SafeGetUnhandledExceptionType(exception, rawObj, capturedOpts);
            string message = SafeGetUnhandledExceptionMessage(exception, rawObj, capturedOpts);
            string stackTrace = SafeGetUnhandledExceptionStackTrace(exception);

            if (!enabled || Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                return;

            TryReportInternal(message, stackTrace, fatal: true, exceptionType, capturedSessionGen);
        }

        private static string SafeGetUnhandledExceptionType(
            Exception exception,
            object rawObj,
            ExceptionReportingOptions opts)
        {
            try
            {
                string rawType = exception?.GetType().FullName ?? rawObj?.GetType().FullName;
                Func<string, string> unwrapper = opts?.ExceptionTypeUnwrapper;
                if (unwrapper != null && !string.IsNullOrEmpty(rawType))
                {
                    string unwrapped = unwrapper(rawType);
                    if (!string.IsNullOrEmpty(unwrapped))
                        return unwrapped;
                }
                return rawType;
            }
            catch
            {
                return "unknown";
            }
        }

        private static string SafeGetUnhandledExceptionMessage(
            Exception exception,
            object rawObj,
            ExceptionReportingOptions opts)
        {
            if (exception != null)
            {
                if (exception is AggregateException aggregate)
                {
                    Func<AggregateException, int, string> summarizer = opts?.AggregateMessageSummarizer;
                    if (summarizer != null)
                    {
                        try { return summarizer(aggregate, MaxMessageLength * 2); }
                        catch { }
                    }
                }

                try
                {
                    string msg = exception.Message;
                    return Truncate(msg ?? "Unhandled exception", MaxMessageLength * 2);
                }
                catch (Exception getterEx)
                {
                    return $"<message getter threw {getterEx.GetType().Name}>";
                }
            }

            if (rawObj != null)
            {
                try { return Truncate(rawObj.ToString() ?? "Unhandled exception", MaxMessageLength * 2); }
                catch (Exception toStringEx) { return $"<toString threw {toStringEx.GetType().Name}>"; }
            }

            return "Unhandled exception";
        }

        private static string SafeGetUnhandledExceptionStackTrace(Exception exception)
        {
            if (exception == null)
                return string.Empty;
            try
            {
                string stack = exception.StackTrace ?? string.Empty;
                return stack.Length <= 16384 ? stack : stack.Substring(0, 16384);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static ExceptionSubmissionOutcome TryReportInternal(
            string message,
            string stackTrace,
            bool fatal,
            string exceptionType,
            long? preCapturedSessionGen = null)
        {
            if (!enabled || reporting)
                return ExceptionSubmissionOutcome.Disabled;

            reporting = true;
            try
            {
                long capturedSessionGen = preCapturedSessionGen ?? Volatile.Read(ref sessionGeneration);
                if (Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                    return ExceptionSubmissionOutcome.Disabled;
                ExceptionReportingOptions opts = activeOptions;
                if (!HasAuthorizedDelivery(opts))
                    return ExceptionSubmissionOutcome.Disabled;

                bool isKnownMain = IsKnownMainThread();
                RuntimeSnapshot workerSnap = null;
                if (!isKnownMain)
                {
                    if (!fatal)
                        return ExceptionSubmissionOutcome.Disabled;
                    workerSnap = cachedSnapshot;
                    if (workerSnap.IsEditor || !workerSnap.WorkerSpoolEnabled || !HasDurableSpoolDelivery(opts, workerSnap.BuildIdentity.AppId))
                        return ExceptionSubmissionOutcome.Disabled;
                    if (ExceptionPolicyStore.IsMuted(workerSnap.BuildIdentity))
                    {
                        ExceptionPolicyStore.RecordMutedException();
                        return ExceptionSubmissionOutcome.MutedByPolicy;
                    }
                }
                else
                {
                    RefreshMainThreadSnapshot();
                    if (ExceptionPolicyStore.IsMuted(cachedSnapshot.BuildIdentity))
                    {
                        ExceptionPolicyStore.RecordMutedException();
                        return ExceptionSubmissionOutcome.MutedByPolicy;
                    }
                }

                int maxReports = ClampMaxReports(opts);
                int recurringThreshold = ClampRecurringThreshold(opts);
                string stackHash = ComputeStackHash(stackTrace);
                int observedCount;
                bool emitRecurring;
                bool reservedRecurring = false;
                StackReservationKind reservationKind;
                bool reservationOwned = false;
                bool recurringWaitFailed = false;

                lock (Sync)
                {
                    if (!enabled || Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                        return ExceptionSubmissionOutcome.Disabled;
                    bool exists = ReportedStacks.TryGetValue(stackHash, out StackReportState state);
                    int nextCount = state.OccurrenceCount < int.MaxValue
                        ? state.OccurrenceCount + 1
                        : int.MaxValue;
                    bool hasInitial = state.CommittedInitial || state.InFlightInitial;
                    bool hasFatal = state.CommittedFatal || state.InFlightFatal;
                    bool hasRecurring = state.CommittedRecurring || state.InFlightRecurring;

                    // R3-M7: Never re-reserve Initial after a FatalUpgrade or RecurringEscalation
                    // has already committed or is in flight for the same stack.
                    if (!exists || (!hasInitial && !hasFatal && !hasRecurring))
                    {
                        if (reportCount >= maxReports)
                            return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;
                        emitRecurring = false;
                        observedCount = exists ? nextCount : 1;
                        reservationKind = StackReservationKind.Initial;
                        state.InFlightInitial = true;
                        if (fatal) state.InFlightFatal = true;
                        state.OccurrenceCount = observedCount;
                        ReportedStacks[stackHash] = state;
                        reportCount++;
                        reservationOwned = true;
                    }
                    else if (fatal && !hasFatal)
                    {
                        if (reportCount >= maxReports)
                        {
                            state.OccurrenceCount = nextCount;
                            ReportedStacks[stackHash] = state;
                            return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;
                        }

                        emitRecurring = hasRecurring || nextCount >= recurringThreshold;
                        observedCount = nextCount;
                        reservationKind = StackReservationKind.FatalUpgrade;
                        state.InFlightFatal = true;
                        if (emitRecurring && !hasRecurring)
                        {
                            state.InFlightRecurring = true;
                            reservedRecurring = true;
                        }
                        state.OccurrenceCount = nextCount;
                        ReportedStacks[stackHash] = state;
                        reportCount++;
                        reservationOwned = true;
                    }
                    else if (!fatal && !hasFatal && !hasRecurring && nextCount >= recurringThreshold)
                    {
                        long nowTicks = Stopwatch.GetTimestamp();
                        if (reportCount >= maxReports ||
                            (state.RecurringRetryAfterTicks > 0 && nowTicks < state.RecurringRetryAfterTicks))
                        {
                            state.OccurrenceCount = nextCount;
                            ReportedStacks[stackHash] = state;
                            return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;
                        }

                        emitRecurring = true;
                        observedCount = nextCount;
                        reservationKind = StackReservationKind.RecurringEscalation;
                        state.InFlightRecurring = true;
                        reservedRecurring = true;
                        state.OccurrenceCount = nextCount;
                        ReportedStacks[stackHash] = state;
                        reportCount++;
                        reservationOwned = true;
                    }
                    else
                    {
                        state.OccurrenceCount = nextCount;
                        ReportedStacks[stackHash] = state;
                        return ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup;
                    }
                }

                try
                {
                    string normalizedType = NormalizeExceptionType(exceptionType);
                    string sanitizedMessage = Truncate(Sanitize(message), MaxMessageLength);
                    string stackTop = BuildStackTop(stackTrace, opts.OwnedFramePrefixes);

                    if (!isKnownMain)
                    {
                        WorkerExceptionContextSnapshot workerCtx = CaptureWorkerGameContext(opts);
                        // Re-verify session & authorization immediately before touching disk so
                        // Shutdown() racing with WorkerContextProvider cannot emit a post-shutdown spool file.
                        if (!enabled ||
                            Volatile.Read(ref sessionGeneration) != capturedSessionGen ||
                            !HasAuthorizedDelivery(opts) ||
                            !HasDurableSpoolDelivery(opts, workerSnap.BuildIdentity.AppId))
                        {
                            return ExceptionSubmissionOutcome.Disabled;
                        }
                        ExceptionBuildIdentity bid = workerSnap.BuildIdentity;
                        string rev = !string.IsNullOrEmpty(bid.CodeRevision) ? bid.CodeRevision : configuredCodeRevision;
                        string prefix = NormalizeEventIdPrefix(opts.EventIdPrefix);
                        bool persisted = TryPersistWorkerFatal(
                            workerSnap.PersistentDataPath,
                            workerSnap.BuildIdentity.AppId,
                            workerSnap.BuildPurpose,
                            new PendingWorkerFatalRecord
                            {
                                schema = 1,
                                eventId = prefix + Guid.NewGuid().ToString("N"),
                                occurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                exceptionType = normalizedType,
                                message = sanitizedMessage,
                                stackHash = stackHash,
                                stackTop = stackTop,
                                scene = Truncate(Sanitize(workerCtx.HasScene ? workerCtx.Scene : workerSnap.Scene), MaxSceneLength),
                                runActive = workerCtx.RunActive,
                                runId = SanitizeIdentifier(workerCtx.RunId, 64, string.Empty),
                                runMode = SanitizeIdentifier(workerCtx.RunMode, 32, string.Empty),
                                elapsedRunSeconds = float.IsFinite(workerCtx.ElapsedRunSeconds) ? workerCtx.ElapsedRunSeconds : 0f,
                                roomIndex = workerCtx.RoomIndex,
                                isEditor = workerSnap.IsEditor,
                                isDebugRun = workerSnap.IsDebugRun,
                                isModded = workerCtx.HasScene ? workerCtx.IsModded : workerSnap.IsModded,
                                activeModCount = workerCtx.HasScene ? workerCtx.ActiveModCount : workerSnap.ActiveModCount,
                                activeModSetFingerprint = SanitizeIdentifier(
                                    workerCtx.HasScene ? workerCtx.ActiveModSetFingerprint : workerSnap.ActiveModSetFingerprint,
                                    64,
                                    string.Empty),
                                codeRevision = rev,
                                appVersion = bid.AppVersion,
                                appId = bid.AppId,
                                buildGuid = Truncate(Sanitize(bid.BuildGuid), 128),
                                platform = Truncate(Sanitize(bid.Platform), 64),
                                platformFamily = SanitizeIdentifier(bid.PlatformFamily, 32, string.Empty),
                                storeChannel = SanitizeIdentifier(bid.StoreChannel, 32, string.Empty)
                            });
                        if (!persisted)
                            return ExceptionSubmissionOutcome.TransientFailure;
                        CommitStackReservation(capturedSessionGen, stackHash, reservationKind, fatal, reservedRecurring);
                        reservationOwned = false;
                        return ExceptionSubmissionOutcome.Enqueued;
                    }

                    RuntimeSnapshot mainSnap = cachedSnapshot;
                    ExceptionContextSnapshot ctx = CaptureMainThreadGameContext(opts, mainSnap);
                    if (!enabled ||
                        Volatile.Read(ref sessionGeneration) != capturedSessionGen ||
                        !HasAuthorizedDelivery(opts))
                    {
                        return ExceptionSubmissionOutcome.Disabled;
                    }
                    string scene = Truncate(Sanitize(!string.IsNullOrEmpty(ctx.Scene) ? ctx.Scene : currentScene), MaxSceneLength);
                    var properties = BuildEventProperties(
                        fatal: fatal,
                        exceptionType: normalizedType,
                        message: sanitizedMessage,
                        stackHash: stackHash,
                        stackTop: stackTop,
                        scene: scene,
                        ctx: ctx,
                        mainSnap: mainSnap,
                        occurrenceCount: observedCount,
                        recurring: emitRecurring,
                        extraProperties: ctx.ExtraProperties);

                    bool accepted = InvokeMainThreadEventSinkWithBudget(
                        opts,
                        properties,
                        fatal: fatal,
                        durable: fatal || emitRecurring,
                        out recurringWaitFailed);
                    if (!accepted)
                        return ExceptionSubmissionOutcome.TransientFailure;
                    CommitStackReservation(capturedSessionGen, stackHash, reservationKind, fatal, reservedRecurring);
                    reservationOwned = false;
                    return ExceptionSubmissionOutcome.Enqueued;
                }
                finally
                {
                    if (reservationOwned)
                        RollbackStackReservation(capturedSessionGen, stackHash, reservationKind, fatal, reservedRecurring, recurringWaitFailed);
                }
            }
            catch
            {
                return ExceptionSubmissionOutcome.TransientFailure;
            }
            finally
            {
                reporting = false;
            }
        }

        private static Dictionary<string, object> BuildEventProperties(
            bool fatal,
            string exceptionType,
            string message,
            string stackHash,
            string stackTop,
            string scene,
            ExceptionContextSnapshot ctx,
            RuntimeSnapshot mainSnap,
            int occurrenceCount,
            bool recurring,
            IReadOnlyDictionary<string, object> extraProperties)
        {
            var properties = new Dictionary<string, object>
            {
                ["schema_version"] = 1,
                ["fatal"] = fatal,
                ["exception_type"] = exceptionType,
                ["message"] = message,
                ["stack_hash"] = stackHash,
                ["stack_top"] = stackTop,
                ["scene"] = scene,
                ["run_active"] = ctx.RunActive,
                ["run_id"] = ctx.RunId ?? string.Empty,
                ["run_mode"] = ctx.RunMode ?? string.Empty,
                ["elapsed_run_seconds"] = float.IsFinite(ctx.ElapsedRunSeconds) ? ctx.ElapsedRunSeconds : 0f,
                ["room_index"] = ctx.RoomIndex,
                ["is_debug_run"] = mainSnap.IsDebugRun || ctx.IsDebugRun,
                ["is_editor"] = mainSnap.IsEditor,
                ["is_modded"] = ctx.IsModded || mainSnap.IsModded,
                ["active_mod_count"] = ctx.ActiveModCount > 0 ? ctx.ActiveModCount : mainSnap.ActiveModCount,
                ["active_mod_set_fingerprint"] = !string.IsNullOrEmpty(ctx.ActiveModSetFingerprint)
                    ? ctx.ActiveModSetFingerprint
                    : mainSnap.ActiveModSetFingerprint,
                ["occurrence_count"] = occurrenceCount,
                ["recurring"] = recurring,
            };

            string codeRevision = !string.IsNullOrEmpty(mainSnap.BuildIdentity.CodeRevision)
                ? mainSnap.BuildIdentity.CodeRevision
                : configuredCodeRevision;
            if (!string.IsNullOrEmpty(codeRevision))
                properties["code_revision"] = codeRevision;

            if (extraProperties != null)
            {
                foreach (var kv in extraProperties)
                {
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null && !properties.ContainsKey(kv.Key))
                        properties[kv.Key] = kv.Value;
                }
            }

            return properties;
        }

        public static string ComputeStackHash(string stackTrace)
        {
            string normalized = NormalizeStack(stackTrace);
            using SHA1 sha1 = SHA1.Create();
            byte[] digest = sha1.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            var builder = new StringBuilder(16);
            for (int i = 0; i < 8; i++)
                builder.Append(digest[i].ToString("x2"));
            return builder.ToString();
        }

        public static string BuildStackTop(string stackTrace) =>
            BuildStackTop(stackTrace, activeOptions.OwnedFramePrefixes);

        public static string BuildStackTop(string stackTrace, IReadOnlyList<string> ownedFramePrefixes)
        {
            string sanitized = Sanitize(stackTrace);
            string[] lines = sanitized.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var topLines = new List<string>(MaxStackFrames);
            var ownedExtras = new List<string>(MaxAppendedOwnedFrames);
            bool hasOwnedInTop = false;
            int nonEmptySeen = 0;

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0)
                    continue;

                nonEmptySeen++;
                if (topLines.Count < MaxStackFrames)
                {
                    topLines.Add(line);
                    if (IsOwnedFrameLine(line, ownedFramePrefixes))
                        hasOwnedInTop = true;
                    if (topLines.Count >= MaxStackFrames && hasOwnedInTop)
                        break;
                    continue;
                }

                if (nonEmptySeen > MaxOwnedFrameScanLines)
                    break;

                if (IsOwnedFrameLine(line, ownedFramePrefixes))
                {
                    ownedExtras.Add(line);
                    if (ownedExtras.Count >= MaxAppendedOwnedFrames)
                        break;
                }
            }

            if (topLines.Count == 0)
                return string.Empty;

            if (ownedExtras.Count == 0)
            {
                var builder = new StringBuilder();
                foreach (string line in topLines)
                {
                    if (builder.Length > 0) builder.Append('\n');
                    builder.Append(line);
                    if (builder.Length >= MaxStackTopLength) break;
                }
                return Truncate(builder.ToString(), MaxStackTopLength);
            }

            var extrasBuilder = new StringBuilder();
            foreach (string extra in ownedExtras)
            {
                if (extrasBuilder.Length == 0)
                {
                    extrasBuilder.Append(Truncate(extra, MaxAppendedOwnedChars));
                    continue;
                }
                if (extrasBuilder.Length + 1 + extra.Length > MaxAppendedOwnedChars)
                    break;
                extrasBuilder.Append('\n');
                extrasBuilder.Append(extra);
            }

            string extrasText = extrasBuilder.ToString();
            int topBudget = MaxStackTopLength - extrasText.Length - 1;
            if (topBudget <= 0)
                return Truncate(extrasText, MaxStackTopLength);

            var topBuilder = new StringBuilder();
            foreach (string line in topLines)
            {
                int sep = topBuilder.Length > 0 ? 1 : 0;
                if (topBuilder.Length + sep + line.Length > topBudget)
                    break;
                if (sep > 0) topBuilder.Append('\n');
                topBuilder.Append(line);
            }

            if (topBuilder.Length == 0)
                topBuilder.Append(Truncate(topLines[0], topBudget));

            topBuilder.Append('\n');
            topBuilder.Append(extrasText);
            return topBuilder.ToString();
        }

        private static bool IsOwnedFrameLine(string trimmedLine, IReadOnlyList<string> prefixes)
        {
            if (string.IsNullOrEmpty(trimmedLine) || prefixes == null || prefixes.Count == 0)
                return false;

            int index = 0;
            if (trimmedLine.Length > 3 && trimmedLine[0] == 'a' && trimmedLine[1] == 't' &&
                (trimmedLine[2] == ' ' || trimmedLine[2] == '\t'))
            {
                index = 3;
                while (index < trimmedLine.Length && (trimmedLine[index] == ' ' || trimmedLine[index] == '\t'))
                    index++;
            }

            if (index >= trimmedLine.Length || trimmedLine.IndexOf('(', index) <= index)
                return false;

            for (int i = 0; i < prefixes.Count; i++)
            {
                string prefix = prefixes[i];
                if (!string.IsNullOrEmpty(prefix) &&
                    string.CompareOrdinal(trimmedLine, index, prefix, 0, prefix.Length) == 0)
                {
                    return true;
                }
            }

            return false;
        }

        public static string Sanitize(string value) => Sanitize(value, Environment.UserName);

        public static string Sanitize(string value, string userName)
        {
            string sanitized = value ?? string.Empty;
            sanitized = WindowsPath.Replace(sanitized, "<path>");
            sanitized = UnixPath.Replace(sanitized, "<path>");
            string trimmedUser = userName?.Trim() ?? string.Empty;
            if (trimmedUser.Length >= 3)
            {
                sanitized = Regex.Replace(
                    sanitized,
                    @"(?<![A-Za-z0-9_.])" + Regex.Escape(trimmedUser) + @"(?![A-Za-z0-9_.(])",
                    "<user>",
                    RegexOptions.IgnoreCase);
            }
            return sanitized;
        }

        public static string ExtractExceptionType(string message) =>
            ExtractExceptionType(message, activeOptions);

        private static string ExtractExceptionType(string message, ExceptionReportingOptions opts)
        {
            string text = message?.Trim() ?? string.Empty;
            int separator = text.IndexOf(':');
            string candidate = separator > 0 ? text.Substring(0, separator).Trim() : text;

            Func<string, string> unwrapper = opts?.ExceptionTypeUnwrapper;
            if (separator > 0 && unwrapper != null)
            {
                string remainder = text.Substring(separator + 1).TrimStart();
                int innerSep = remainder.IndexOf(':');
                string innerCandidate = innerSep > 0 ? remainder.Substring(0, innerSep).Trim() : remainder;
                string unwrapped = candidate;
                try { unwrapped = unwrapper(candidate); }
                catch { unwrapped = candidate; }
                if (!string.Equals(unwrapped, candidate, StringComparison.Ordinal) &&
                    IsValidExceptionTypeCandidate(innerCandidate))
                {
                    return innerCandidate;
                }
            }

            return IsValidExceptionTypeCandidate(candidate) ? candidate : "unknown";
        }

        private static bool IsValidExceptionTypeCandidate(string candidate)
        {
            if (string.IsNullOrEmpty(candidate) ||
                !candidate.EndsWith("Exception", StringComparison.Ordinal) ||
                candidate.Length > MaxExceptionTypeLength)
            {
                return false;
            }

            foreach (char value in candidate)
            {
                if (!char.IsLetterOrDigit(value) &&
                    value != '.' && value != '_' && value != '+' && value != '`')
                {
                    return false;
                }
            }
            return true;
        }

        public static void ResetForTests()
        {
            UnregisterListeners();
            lock (Sync)
            {
                ReportedStacks.Clear();
                TerminallyHandledPendingFiles.Clear();
                StrayScanWatermarks.Clear();
                reportCount = 0;
            }

            Interlocked.Increment(ref sessionGeneration);
            enabled = false;
            mainThreadId = 0;
            workerSpoolEnabled = false;
            testSnapshotOnly = false;
            autoReplayScheduled = false;
            currentScene = string.Empty;
            configuredCodeRevision = string.Empty;
            activeOptions = new ExceptionReportingOptions();
            cachedSnapshot = RuntimeSnapshot.Empty;
            reporting = false;
        }

        internal static void ConfigureMainThreadForTests(
            int threadId,
            string persistentDataPath,
            bool isEditor,
            bool isDebugRun = false,
            string scene = "",
            bool spoolEnabled = true,
            bool snapshotOnly = true,
            string codeRevision = null,
            string appVersion = null,
            string appId = "POB",
            string storeChannel = "steam",
            string platform = "WindowsPlayer",
            string platformFamily = "pc",
            AnalyticsBuildPurpose buildPurpose = AnalyticsBuildPurpose.Release)
        {
            mainThreadId = threadId;
            workerSpoolEnabled = spoolEnabled && !isEditor;
            testSnapshotOnly = snapshotOnly;
            currentScene = scene ?? string.Empty;
            string rev = codeRevision != null
                ? ExceptionVersionNormalizer.NormalizeCodeRevision(codeRevision)
                : configuredCodeRevision;
            var bid = new ExceptionBuildIdentity(
                appId: appId,
                appVersion: appVersion ?? string.Empty,
                codeRevision: rev,
                buildGuid: string.Empty,
                platform: platform,
                platformFamily: platformFamily,
                storeChannel: storeChannel,
                isEditor: isEditor);
            cachedSnapshot = new RuntimeSnapshot(
                persistentDataPath ?? string.Empty,
                currentScene,
                isEditor,
                isEditor || isDebugRun,
                workerSpoolEnabled,
                false,
                0,
                string.Empty,
                bid,
                buildPurpose);
        }

        internal static bool ReplayPendingWorkerFatalForTests(string persistentDataPath) =>
            ReplayPendingWorkerFatals(persistentDataPath);

        internal static void InvokeUnhandledExceptionForTests(Exception exception) =>
            HandleUnhandledException(null, new UnhandledExceptionEventArgs(exception, isTerminating: true));

        internal static bool EnqueueUnobservedTaskExceptionForTests(Exception exception)
        {
            long capturedGen = Volatile.Read(ref sessionGeneration);
            return EnqueueUnobservedTaskExceptionCore(exception, activeOptions, capturedGen);
        }

        internal static ExceptionSubmissionOutcome ReportForTests(
            string message,
            string stackTrace,
            bool fatal,
            string scene)
        {
            currentScene = scene ?? string.Empty;
            if (mainThreadId == 0)
            {
                mainThreadId = Thread.CurrentThread.ManagedThreadId;
                RefreshMainThreadSnapshot();
            }
            return TryReportInternal(message, stackTrace, fatal, ExtractExceptionType(message));
        }

        private static bool IsKnownMainThread() =>
            mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId == mainThreadId;

        private static void RefreshMainThreadSnapshot()
        {
            if (testSnapshotOnly || !IsKnownMainThread())
                return;

            string persistentDataPath = cachedSnapshot.PersistentDataPath;
            try
            {
                if (string.IsNullOrEmpty(persistentDataPath))
                    persistentDataPath = Application.persistentDataPath ?? string.Empty;
            }
            catch { }

            DeviceInfo.DeviceStaticSnapshot deviceSnap = DeviceInfo.GetCachedOrCaptureSnapshot();
            string appId = !string.IsNullOrWhiteSpace(AnalyticsConfig.AppId) ? AnalyticsConfig.AppId : "DEFAULT";
            string storeChannel = DeviceInfo.ResolveEffectiveStoreChannel(null, out _);
            string rev = !string.IsNullOrEmpty(configuredCodeRevision)
                ? configuredCodeRevision
                : ExceptionVersionNormalizer.NormalizeCodeRevision(AnalyticsConfig.CodeRevision);
            var bid = new ExceptionBuildIdentity(
                appId: appId,
                appVersion: deviceSnap.AppVersion,
                codeRevision: rev,
                buildGuid: deviceSnap.BuildGuid,
                platform: deviceSnap.Platform,
                platformFamily: deviceSnap.PlatformFamily,
                storeChannel: storeChannel,
                isEditor: deviceSnap.IsEditor);

            ExceptionContextSnapshot ctx = CaptureMainThreadGameContext(activeOptions, cachedSnapshot);
            AnalyticsBuildPurpose purpose = AnalyticsBootstrap.RuntimeBuildPurpose;
            bool allowSpool = enabled &&
                              workerSpoolEnabled &&
                              !deviceSnap.IsEditor &&
                              HasAuthorizedDelivery(activeOptions) &&
                              HasDurableSpoolDelivery(activeOptions, appId);
            cachedSnapshot = new RuntimeSnapshot(
                persistentDataPath,
                Truncate(Sanitize(currentScene), MaxSceneLength),
                deviceSnap.IsEditor,
                deviceSnap.IsEditor || ctx.IsDebugRun,
                allowSpool,
                ctx.IsModded,
                ctx.ActiveModCount,
                SanitizeIdentifier(ctx.ActiveModSetFingerprint, 64, string.Empty),
                bid,
                purpose);
        }

        private static ExceptionContextSnapshot CaptureMainThreadGameContext(
            ExceptionReportingOptions opts,
            RuntimeSnapshot fallbackSnap)
        {
            if (testSnapshotOnly || opts?.ContextProvider == null)
            {
                return new ExceptionContextSnapshot
                {
                    Scene = currentScene,
                    IsDebugRun = fallbackSnap.IsDebugRun,
                    IsModded = fallbackSnap.IsModded,
                    ActiveModCount = fallbackSnap.ActiveModCount,
                    ActiveModSetFingerprint = fallbackSnap.ActiveModSetFingerprint
                };
            }

            try
            {
                return opts.ContextProvider() ?? new ExceptionContextSnapshot();
            }
            catch
            {
                return new ExceptionContextSnapshot();
            }
        }

        private static WorkerExceptionContextSnapshot CaptureWorkerGameContext(ExceptionReportingOptions opts)
        {
            if (opts?.WorkerContextProvider == null)
                return default;
            try
            {
                return opts.WorkerContextProvider();
            }
            catch
            {
                return default;
            }
        }

        private static bool InvokeMainThreadEventSinkWithBudget(
            ExceptionReportingOptions opts,
            Dictionary<string, object> properties,
            bool fatal,
            bool durable,
            out bool durableWaitFailed)
        {
            durableWaitFailed = false;
            if (!fatal && durable)
            {
                // Cap synchronous main-thread durable wait for ALL non-fatal durable reports
                // (automatic recurring escalations AND ReportCustomException regardless of recurring flag)
                // so a stalled disk writer cannot repeatedly freeze Unity frames for 5 seconds.
                long prevDeadline = FileEventQueueStore.ReplayDeadlineStopwatchTicks;
                long boundedDeadline = Stopwatch.GetTimestamp() +
                    (long)(MaxRecurringMainThreadWaitMs * (Stopwatch.Frequency / 1000.0));
                bool accepted;
                try
                {
                    FileEventQueueStore.ReplayDeadlineStopwatchTicks =
                        prevDeadline > 0 ? Math.Min(prevDeadline, boundedDeadline) : boundedDeadline;
                    accepted = InvokeEventSink(
                        opts,
                        "app_exception",
                        properties,
                        new AnalyticsEventOptions(durable: true));
                }
                finally
                {
                    FileEventQueueStore.ReplayDeadlineStopwatchTicks = prevDeadline;
                }
                if (!accepted)
                    durableWaitFailed = true;
                return accepted;
            }
            return InvokeEventSink(
                opts,
                "app_exception",
                properties,
                new AnalyticsEventOptions(durable: durable));
        }

        private static void CommitStackReservation(
            long capturedSessionGen,
            string stackHash,
            StackReservationKind kind,
            bool fatal,
            bool recurring)
        {
            lock (Sync)
            {
                if (Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                    return;
                if (!ReportedStacks.TryGetValue(stackHash, out StackReportState current))
                    return;
                if (kind == StackReservationKind.Initial)
                {
                    current.InFlightInitial = false;
                    current.CommittedInitial = true;
                    if (fatal) { current.InFlightFatal = false; current.CommittedFatal = true; }
                    if (recurring) { current.InFlightRecurring = false; current.CommittedRecurring = true; }
                }
                else if (kind == StackReservationKind.FatalUpgrade)
                {
                    current.InFlightFatal = false;
                    current.CommittedFatal = true;
                    if (recurring) { current.InFlightRecurring = false; current.CommittedRecurring = true; }
                }
                else if (kind == StackReservationKind.RecurringEscalation)
                {
                    current.InFlightRecurring = false;
                    current.CommittedRecurring = true;
                    current.RecurringRetryAfterTicks = 0;
                }
                ReportedStacks[stackHash] = current;
            }
        }

        private static void RollbackStackReservation(
            long capturedSessionGen,
            string stackHash,
            StackReservationKind kind,
            bool fatal,
            bool recurring,
            bool applyRecurringBackoff = false)
        {
            lock (Sync)
            {
                if (Volatile.Read(ref sessionGeneration) != capturedSessionGen)
                    return;
                if (reportCount > 0)
                    reportCount--;
                if (!ReportedStacks.TryGetValue(stackHash, out StackReportState current))
                    return;

                if (kind == StackReservationKind.Initial)
                {
                    current.InFlightInitial = false;
                    if (fatal) current.InFlightFatal = false;
                    if (recurring) current.InFlightRecurring = false;
                }
                else if (kind == StackReservationKind.FatalUpgrade)
                {
                    current.InFlightFatal = false;
                    if (recurring) current.InFlightRecurring = false;
                }
                else if (kind == StackReservationKind.RecurringEscalation)
                {
                    current.InFlightRecurring = false;
                }

                if (applyRecurringBackoff)
                {
                    long nowTicks = Stopwatch.GetTimestamp();
                    current.RecurringRetryAfterTicks = nowTicks +
                        (long)(RecurringFailureBackoffMs * (Stopwatch.Frequency / 1000.0));
                }

                bool anyActive =
                    current.CommittedInitial || current.CommittedFatal || current.CommittedRecurring ||
                    current.InFlightInitial || current.InFlightFatal || current.InFlightRecurring;
                if (!anyActive && !applyRecurringBackoff)
                {
                    ReportedStacks.Remove(stackHash);
                }
                else
                {
                    ReportedStacks[stackHash] = current;
                    if (!anyActive && applyRecurringBackoff)
                        PruneExpiredOrOverflowFailedBackoffLocked(stackHash);
                }
            }
        }

        private static void PruneExpiredOrOverflowFailedBackoffLocked(string keepHash)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            List<string> expired = null;
            int failedOnlyCount = 0;
            string oldestHash = null;
            long oldestTicks = long.MaxValue;

            foreach (var kv in ReportedStacks)
            {
                StackReportState s = kv.Value;
                bool active = s.CommittedInitial || s.CommittedFatal || s.CommittedRecurring ||
                              s.InFlightInitial || s.InFlightFatal || s.InFlightRecurring;
                if (active)
                    continue;
                if (s.RecurringRetryAfterTicks <= nowTicks && !string.Equals(kv.Key, keepHash, StringComparison.Ordinal))
                {
                    expired ??= new List<string>();
                    expired.Add(kv.Key);
                    continue;
                }
                failedOnlyCount++;
                if (!string.Equals(kv.Key, keepHash, StringComparison.Ordinal) &&
                    s.RecurringRetryAfterTicks < oldestTicks)
                {
                    oldestTicks = s.RecurringRetryAfterTicks;
                    oldestHash = kv.Key;
                }
            }

            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                    ReportedStacks.Remove(expired[i]);
            }
            if (failedOnlyCount > MaxFailedBackoffEntries && oldestHash != null)
                ReportedStacks.Remove(oldestHash);
        }

        private static string GetLegacyPendingWorkerFatalsDir(string persistentDataPath)
        {
            if (string.IsNullOrWhiteSpace(persistentDataPath))
                return null;
            return Path.Combine(persistentDataPath, "Diagnostics", PendingFatalsSubDir);
        }

        internal static string GetPartitionedPendingWorkerFatalsDir(
            string persistentDataPath,
            string appId,
            AnalyticsBuildPurpose buildPurpose)
        {
            string baseDir = GetLegacyPendingWorkerFatalsDir(persistentDataPath);
            if (string.IsNullOrEmpty(baseDir))
                return null;
            string safeApp = SanitizePartitionSegment(appId, "DEFAULT");
            string safePurpose = SanitizePartitionSegment(buildPurpose.ToString().ToLowerInvariant(), "release");
            return Path.Combine(baseDir, safeApp, safePurpose);
        }

        private static string SanitizePartitionSegment(string raw, string fallback)
        {
            string candidate = (raw ?? string.Empty).Trim();
            if (candidate.Length == 0)
                return fallback;
            var sb = new StringBuilder(Math.Min(candidate.Length, 32));
            for (int i = 0; i < candidate.Length && sb.Length < 32; i++)
            {
                char ch = candidate[i];
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-')
                    sb.Append(ch);
            }
            return sb.Length > 0 ? sb.ToString() : fallback;
        }

        private static bool HasUnsafeDiagnosticPath(string candidatePath, string rootPath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
                return true;
            try
            {
                string fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string cursor = fullCandidate;
                while (cursor.Length >= fullRoot.Length)
                {
                    if ((Directory.Exists(cursor) || File.Exists(cursor)) &&
                        (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                    if (string.Equals(cursor, fullRoot, StringComparison.OrdinalIgnoreCase))
                        break;
                    string parent = Path.GetDirectoryName(cursor);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase))
                        break;
                    cursor = parent;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool IsUnsafeLeafFilePath(string filePath, string rootPath)
        {
            if (HasUnsafeDiagnosticPath(filePath, rootPath))
                return true;
            try
            {
                if (Directory.Exists(filePath))
                    return true;
                if (File.Exists(filePath) && (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                    return true;
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool TrySerializeBoundedWorkerFatal(PendingWorkerFatalRecord record, out byte[] payload)
        {
            payload = null;
            if (record == null)
                return false;

            record.scene = Truncate(Sanitize(record.scene), MaxSceneLength);
            record.runId = SanitizeIdentifier(record.runId, 64, string.Empty);
            record.runMode = SanitizeIdentifier(record.runMode, 32, string.Empty);
            record.activeModSetFingerprint = SanitizeIdentifier(record.activeModSetFingerprint, 64, string.Empty);
            record.message = Truncate(Sanitize(record.message), MaxMessageLength);
            record.stackTop = Truncate(record.stackTop ?? string.Empty, MaxStackTopLength);

            payload = Encoding.UTF8.GetBytes(JsonUtility.ToJson(record));
            if (payload.Length <= MaxPendingFileBytes)
                return true;

            // Progressive trim preserving core crash identity (eventId, appId, appVersion, codeRevision, stackHash).
            record.runId = string.Empty;
            record.runMode = string.Empty;
            record.activeModSetFingerprint = string.Empty;
            record.scene = string.Empty;
            record.stackTop = Truncate(record.stackTop, 256);
            record.message = Truncate(record.message, 256);
            payload = Encoding.UTF8.GetBytes(JsonUtility.ToJson(record));
            return payload.Length <= MaxPendingFileBytes;
        }

        private static bool TryPersistWorkerFatal(
            string persistentDataPath,
            string appId,
            AnalyticsBuildPurpose buildPurpose,
            PendingWorkerFatalRecord record)
        {
            string directory = GetPartitionedPendingWorkerFatalsDir(persistentDataPath, appId, buildPurpose);
            if (string.IsNullOrEmpty(directory) || record == null || HasUnsafeDiagnosticPath(directory, persistentDataPath))
                return false;

            if (!TrySerializeBoundedWorkerFatal(record, out byte[] payload))
                return false;

            try
            {
                Directory.CreateDirectory(directory);
                if (HasUnsafeDiagnosticPath(directory, persistentDataPath))
                    return false;

                for (int slot = 0; slot < MaxPendingFatalSlots; slot++)
                {
                    string slotPath = Path.Combine(directory, PendingFatalSlotPrefix + slot + PendingFatalSuffix);
                    string lockPath = Path.Combine(directory, PendingFatalSlotPrefix + slot + ".lock");
                    if (IsUnsafeLeafFilePath(lockPath, persistentDataPath) || IsUnsafeLeafFilePath(slotPath, persistentDataPath))
                        continue;
                    string tempPath = null;
                    try
                    {
                        using var slotLock = new FileStream(
                            lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                        if (File.Exists(slotPath))
                            continue;

                        tempPath = slotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        using (var tempStream = new FileStream(
                            tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            tempStream.Write(payload, 0, payload.Length);
                            tempStream.Flush(flushToDisk: true);
                        }

                        File.Move(tempPath, slotPath);
                        tempPath = null;
                        return true;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    finally
                    {
                        if (!string.IsNullOrEmpty(tempPath))
                            TryDeleteFile(tempPath);
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool ReplayPendingWorkerFatals(string persistentDataPath) =>
            ReplayPendingWorkerFatals(
                persistentDataPath,
                Volatile.Read(ref sessionGeneration),
                cachedSnapshot,
                activeOptions);

        private static bool ReplayPendingWorkerFatals(
            string persistentDataPath,
            long expectedSessionGen,
            RuntimeSnapshot snap,
            ExceptionReportingOptions opts)
        {
            if (string.IsNullOrWhiteSpace(persistentDataPath))
                return true;
            if (!enabled || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                return true;

            var dirsToScan = new List<(string Dir, bool IsLegacyShared)>(2);
            string partitionedDir = GetPartitionedPendingWorkerFatalsDir(
                persistentDataPath, snap.BuildIdentity.AppId, snap.BuildPurpose);
            if (!string.IsNullOrEmpty(partitionedDir) && Directory.Exists(partitionedDir))
                dirsToScan.Add((partitionedDir, false));
            if (opts != null && opts.EnableLegacyUnpartitionedReplay)
            {
                string legacyDir = GetLegacyPendingWorkerFatalsDir(persistentDataPath);
                if (!string.IsNullOrEmpty(legacyDir) && Directory.Exists(legacyDir))
                    dirsToScan.Add((legacyDir, true));
            }
            if (dirsToScan.Count == 0)
                return true;

            long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long minValidAgeMs = nowUtcMs - (long)TimeSpan.FromDays(MaxPendingAgeDays).TotalMilliseconds;
            var budget = Stopwatch.StartNew();
            long deadlineTicks = Stopwatch.GetTimestamp() + (long)(MaxReplayPassBudgetMs * (Stopwatch.Frequency / 1000.0));
            int consecutiveSinkFailures = 0;
            bool allDrained = true;

            for (int d = 0; d < dirsToScan.Count; d++)
            {
                if (!enabled || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                    return false;
                if (budget.ElapsedMilliseconds >= MaxReplayPassBudgetMs ||
                    consecutiveSinkFailures >= MaxConsecutiveReplayFailures)
                {
                    allDrained = false;
                    break;
                }

                string directory = dirsToScan[d].Dir;
                bool isLegacyShared = dirsToScan[d].IsLegacyShared;
                if (HasUnsafeDiagnosticPath(directory, persistentDataPath))
                {
                    allDrained = false;
                    continue;
                }

                try
                {
                    for (int slot = 0; slot < MaxPendingFatalSlots; slot++)
                    {
                        if (!enabled || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                            return false;
                        if (budget.ElapsedMilliseconds >= MaxReplayPassBudgetMs ||
                            consecutiveSinkFailures >= MaxConsecutiveReplayFailures)
                        {
                            allDrained = false;
                            break;
                        }

                        string slotPath = Path.Combine(directory, PendingFatalSlotPrefix + slot + PendingFatalSuffix);
                        string lockPath = Path.Combine(directory, PendingFatalSlotPrefix + slot + ".lock");
                        if (IsUnsafeLeafFilePath(lockPath, persistentDataPath) || IsUnsafeLeafFilePath(slotPath, persistentDataPath))
                        {
                            allDrained = false;
                            continue;
                        }
                        try
                        {
                            using var slotLock = new FileStream(
                                lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                            if (!File.Exists(slotPath))
                                continue;
                            if (ProcessLockedPendingFatalFile(slotPath, isLegacyShared, nowUtcMs, minValidAgeMs, deadlineTicks, expectedSessionGen, snap, opts, ref consecutiveSinkFailures) != PendingFileOutcome.Handled)
                                allDrained = false;
                        }
                        catch (IOException) { allDrained = false; }
                        catch (UnauthorizedAccessException) { allDrained = false; }
                    }

                    if (!enabled || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                        return false;
                    if (budget.ElapsedMilliseconds >= MaxReplayPassBudgetMs ||
                        consecutiveSinkFailures >= MaxConsecutiveReplayFailures)
                    {
                        allDrained = false;
                        break;
                    }

                    string strayLockPath = Path.Combine(directory, "fatal-stray.lock");
                    if (IsUnsafeLeafFilePath(strayLockPath, persistentDataPath))
                    {
                        allDrained = false;
                        continue;
                    }
                    try
                    {
                        using var strayLock = new FileStream(
                            strayLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                        // Advance across the directory using a filename watermark so >64 foreign files
                        // can NEVER permanently starve own-app records behind the first window, while
                        // bounding memory & work per pass to at most MaxStrayFilesToEnumerate entries.
                        string dirKey = Path.GetFullPath(directory);
                        string watermark = null;
                        lock (Sync)
                        {
                            StrayScanWatermarks.TryGetValue(dirKey, out watermark);
                        }

                        var strayFiles = new List<(string Name, string FullPath)>(Math.Min(16, MaxStrayFilesToEnumerate));
                        bool hasMoreBeyondWindow = false;
                        int enumVisited = 0;
                        foreach (string file in Directory.EnumerateFiles(directory, PendingFatalPrefix + "*" + PendingFatalSuffix))
                        {
                            if ((++enumVisited & 31) == 0 && budget.ElapsedMilliseconds >= MaxReplayPassBudgetMs)
                            {
                                hasMoreBeyondWindow = true;
                                break;
                            }
                            string name = Path.GetFileName(file);
                            if (name.StartsWith(PendingFatalSlotPrefix, StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (!string.IsNullOrEmpty(watermark) &&
                                StringComparer.OrdinalIgnoreCase.Compare(name, watermark) <= 0)
                            {
                                continue;
                            }
                            if (strayFiles.Count < MaxStrayFilesToEnumerate)
                            {
                                InsertSortedBounded(strayFiles, (name, file));
                            }
                            else
                            {
                                hasMoreBeyondWindow = true;
                                // Keep the lexicographically smallest 64 names > watermark regardless of
                                // filesystem enumeration order so advancing the watermark never skips files.
                                if (StringComparer.OrdinalIgnoreCase.Compare(name, strayFiles[strayFiles.Count - 1].Name) < 0)
                                {
                                    strayFiles.RemoveAt(strayFiles.Count - 1);
                                    InsertSortedBounded(strayFiles, (name, file));
                                }
                            }
                        }

                        int actionableScanned = 0;
                        int foreignSkipped = 0;
                        string nextWatermark = null;
                        bool stoppedEarly = false;
                        for (int idx = 0; idx < strayFiles.Count; idx++)
                        {
                            if (!enabled || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                                return false;
                            if (budget.ElapsedMilliseconds >= MaxReplayPassBudgetMs ||
                                consecutiveSinkFailures >= MaxConsecutiveReplayFailures)
                            {
                                allDrained = false;
                                stoppedEarly = true;
                                break;
                            }
                            if (actionableScanned >= MaxPendingFatalFilesToScan ||
                                foreignSkipped >= MaxForeignFilesToSkipPerPass)
                            {
                                allDrained = false;
                                stoppedEarly = true;
                                break;
                            }
                            string file = strayFiles[idx].FullPath;
                            nextWatermark = strayFiles[idx].Name;
                            if (IsUnsafeLeafFilePath(file, persistentDataPath))
                            {
                                actionableScanned++;
                                allDrained = false;
                                continue;
                            }
                            PendingFileOutcome outcome = ProcessLockedPendingFatalFile(
                                file, isLegacyShared, nowUtcMs, minValidAgeMs, deadlineTicks, expectedSessionGen, snap, opts, ref consecutiveSinkFailures);
                            if (outcome == PendingFileOutcome.ForeignApp)
                            {
                                foreignSkipped++;
                                allDrained = false;
                            }
                            else
                            {
                                actionableScanned++;
                                if (outcome != PendingFileOutcome.Handled)
                                    allDrained = false;
                            }
                        }

                        if (hasMoreBeyondWindow)
                            allDrained = false;

                        lock (Sync)
                        {
                            if (Volatile.Read(ref sessionGeneration) == expectedSessionGen)
                            {
                                if ((stoppedEarly || hasMoreBeyondWindow) && !string.IsNullOrEmpty(nextWatermark))
                                    StrayScanWatermarks[dirKey] = nextWatermark;
                                else
                                    StrayScanWatermarks.Remove(dirKey);
                            }
                        }
                    }
                    catch (IOException) { allDrained = false; }
                    catch (UnauthorizedAccessException) { allDrained = false; }
                }
                catch
                {
                    allDrained = false;
                }
            }

            return allDrained;
        }

        private static PendingFileOutcome ProcessLockedPendingFatalFile(
            string file,
            bool isLegacySharedDir,
            long nowUtcMs,
            long minValidAgeMs,
            long deadlineTicks,
            long expectedSessionGen,
            RuntimeSnapshot currentSnap,
            ExceptionReportingOptions opts,
            ref int consecutiveSinkFailures)
        {
            if (!enabled || Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                return PendingFileOutcome.RetryLater;
            string currentAppId = (currentSnap.BuildIdentity.AppId ?? string.Empty).Trim().ToUpperInvariant();

            PendingReadStatus status = TryReadPendingWorkerFatal(
                file, nowUtcMs, minValidAgeMs, currentAppId, isLegacySharedDir, opts, out PendingWorkerFatalRecord record);
            if (status == PendingReadStatus.IoError)
                return PendingFileOutcome.RetryLater;
            if (status == PendingReadStatus.ForeignApp)
                return PendingFileOutcome.ForeignApp;
            if (status == PendingReadStatus.Corrupt)
                return TryDeleteFile(file) ? PendingFileOutcome.Handled : PendingFileOutcome.RetryLater;

            string fullPath = Path.GetFullPath(file);
            bool alreadyHandledSameRecord = false;
            lock (Sync)
            {
                if (TerminallyHandledPendingFiles.TryGetValue(fullPath, out string handledEventId))
                {
                    if (string.Equals(handledEventId, record.eventId, StringComparison.Ordinal))
                        alreadyHandledSameRecord = true;
                    else
                        TerminallyHandledPendingFiles.Remove(fullPath);
                }
            }
            if (alreadyHandledSameRecord)
            {
                if (TryDeleteFile(file))
                {
                    lock (Sync)
                        TerminallyHandledPendingFiles.Remove(fullPath);
                    return PendingFileOutcome.Handled;
                }
                return PendingFileOutcome.RetryLater;
            }

            string recordAppId = (record.appId ?? string.Empty).Trim().ToUpperInvariant();
            // In a shared legacy directory, never synthesize currentAppId for an unattributed
            // record when multiple ZGSServerProvider apps are registered (even via custom/pass-through EventSink).
            if (isLegacySharedDir &&
                string.IsNullOrEmpty(recordAppId) &&
                AnalyticsService.RegisteredServerProviderCount > 1)
            {
                return PendingFileOutcome.ForeignApp;
            }
            string targetAppId = !string.IsNullOrEmpty(recordAppId) ? recordAppId : currentAppId;
            if (!HasDurableSpoolDelivery(opts, targetAppId))
                return PendingFileOutcome.RetryLater;
            string replayedAppVersion = ExceptionVersionNormalizer.NormalizeAppVersion(record.appVersion);
            string replayedCodeRevision = ExceptionVersionNormalizer.NormalizeCodeRevision(record.codeRevision);
            bool hasRecordPlatform = !string.IsNullOrWhiteSpace(record.platform);
            bool hasRecordPlatformFamily = !string.IsNullOrWhiteSpace(record.platformFamily);
            string rawRecordChannel = !string.IsNullOrWhiteSpace(record.storeChannel)
                ? record.storeChannel.Trim().ToLowerInvariant()
                : string.Empty;
            bool hasRecordStoreChannel = rawRecordChannel.Length > 0 && DeviceInfo.IsValidStoreChannel(rawRecordChannel);
            bool hasIncompleteReplayIdentity = !hasRecordPlatform || !hasRecordStoreChannel;

            string replayedPlatform = hasRecordPlatform ? record.platform.Trim() : string.Empty;
            string replayedPlatformFamily = hasRecordPlatformFamily ? record.platformFamily.Trim().ToLowerInvariant() : string.Empty;
            string replayedStoreChannel = hasRecordStoreChannel ? rawRecordChannel : string.Empty;
            string replayedBuildGuid = !string.IsNullOrWhiteSpace(record.buildGuid) ? record.buildGuid.Trim() : string.Empty;

            // Evaluate server mute policy strictly against PROVEN original crash identity fields
            // (never backfill missing legacy platform/channel from current running build).
            var replayedIdentity = new ExceptionBuildIdentity(
                appId: targetAppId,
                appVersion: replayedAppVersion,
                codeRevision: replayedCodeRevision,
                buildGuid: replayedBuildGuid,
                platform: replayedPlatform,
                platformFamily: replayedPlatformFamily,
                storeChannel: replayedStoreChannel,
                isEditor: record.isEditor);

            if (!hasIncompleteReplayIdentity &&
                ExceptionPolicyStore.IsMutedForEvent(replayedIdentity, currentSnap.BuildIdentity, isReplay: true))
            {
                ExceptionPolicyStore.RecordMutedException();
                consecutiveSinkFailures = 0;
                return CompleteTerminallyHandledPendingFile(file, fullPath, record.eventId)
                    ? PendingFileOutcome.Handled
                    : PendingFileOutcome.RetryLater;
            }

            var properties = new Dictionary<string, object>
            {
                ["schema_version"] = 1,
                ["fatal"] = true,
                ["exception_type"] = NormalizeExceptionType(record.exceptionType),
                ["message"] = Truncate(Sanitize(record.message), MaxMessageLength),
                ["stack_hash"] = record.stackHash,
                ["stack_top"] = BuildStackTop(record.stackTop, opts.OwnedFramePrefixes),
                ["scene"] = SanitizeIdentifier(record.scene, MaxSceneLength, string.Empty),
                ["run_active"] = record.runActive,
                ["run_id"] = SanitizeIdentifier(record.runId, 64, string.Empty),
                ["run_mode"] = SanitizeIdentifier(record.runMode, 32, string.Empty),
                ["elapsed_run_seconds"] = float.IsFinite(record.elapsedRunSeconds) ? record.elapsedRunSeconds : 0f,
                ["room_index"] = record.roomIndex,
                ["is_debug_run"] = record.isDebugRun,
                ["is_editor"] = record.isEditor,
                ["is_modded"] = record.isModded,
                ["active_mod_count"] = record.activeModCount,
                ["active_mod_set_fingerprint"] = SanitizeIdentifier(record.activeModSetFingerprint, 64, string.Empty),
                ["worker_thread_replay"] = true,
                ["app_version"] = !string.IsNullOrEmpty(replayedAppVersion) ? replayedAppVersion : "unknown",
            };
            if (hasIncompleteReplayIdentity)
                properties["worker_thread_replay_incomplete_identity"] = true;
            if (!string.IsNullOrEmpty(targetAppId))
                properties["app_id"] = targetAppId;
            if (!string.IsNullOrEmpty(replayedCodeRevision))
                properties["code_revision"] = replayedCodeRevision;
            if (hasRecordPlatform)
                properties["platform"] = replayedPlatform;
            if (hasRecordPlatformFamily)
                properties["platform_family"] = replayedPlatformFamily;
            if (hasRecordStoreChannel)
                properties["store_channel"] = replayedStoreChannel;
            if (!string.IsNullOrEmpty(replayedBuildGuid))
                properties["build_id"] = replayedBuildGuid;

            long prevDeadline = FileEventQueueStore.ReplayDeadlineStopwatchTicks;
            bool accepted;
            try
            {
                FileEventQueueStore.ReplayDeadlineStopwatchTicks = deadlineTicks;
                accepted = InvokeEventSink(
                    opts,
                    "app_exception",
                    properties,
                    new AnalyticsEventOptions(
                        eventId: record.eventId,
                        occurredAtUnixMs: record.occurredAtUnixMs,
                        durable: true));
            }
            finally
            {
                FileEventQueueStore.ReplayDeadlineStopwatchTicks = prevDeadline;
            }

            if (accepted)
            {
                consecutiveSinkFailures = 0;
                try
                {
                    if (opts.FlushAction != null) opts.FlushAction();
                    else AnalyticsService.Flush();
                }
                catch { }
                return CompleteTerminallyHandledPendingFile(file, fullPath, record.eventId)
                    ? PendingFileOutcome.Handled
                    : PendingFileOutcome.RetryLater;
            }

            consecutiveSinkFailures++;
            return PendingFileOutcome.RetryLater;
        }

        private static bool CompleteTerminallyHandledPendingFile(string file, string fullPath, string eventId)
        {
            if (TryDeleteFile(file))
                return true;

            // Delete failed (e.g. transient AV/handle lock): try atomic rename away from active
            // pattern and bind deferred cleanup strictly to (fullPath, eventId) so a newer record
            // reusing the slot can never be deleted by mistake.
            try
            {
                string donePath = file + ".done";
                if (!File.Exists(donePath))
                {
                    File.Move(file, donePath);
                    TryDeleteFile(donePath);
                    return !File.Exists(file);
                }
            }
            catch { }

            lock (Sync)
            {
                if (!string.IsNullOrEmpty(eventId) && TerminallyHandledPendingFiles.Count < MaxTerminallyHandledTrackedFiles)
                    TerminallyHandledPendingFiles[fullPath] = eventId;
            }
            AnalyticsLog.LogWarning("[ZGS.Analytics] Failed to delete terminally handled pending fatal file; deferred cleanup.");
            return false;
        }

        private static PendingReadStatus TryReadPendingWorkerFatal(
            string path,
            long nowUtcMs,
            long minValidAgeMs,
            string currentAppId,
            bool isLegacySharedDir,
            ExceptionReportingOptions opts,
            out PendingWorkerFatalRecord record)
        {
            record = null;
            string json;
            try
            {
                if (!File.Exists(path))
                    return PendingReadStatus.IoError;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return isLegacySharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;

                using var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var buffer = new byte[MaxPendingFileBytes + 1];
                int totalRead = 0;
                while (totalRead < buffer.Length)
                {
                    int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                    if (read <= 0) break;
                    totalRead += read;
                }

                // In shared legacy directories, NEVER delete oversized/empty/unparseable files
                // before appId ownership can be proven.
                if (totalRead <= 0 || totalRead > MaxPendingFileBytes)
                    return isLegacySharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;

                int offset = totalRead >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
                json = Encoding.UTF8.GetString(buffer, offset, totalRead - offset);
            }
            catch (IOException) { return PendingReadStatus.IoError; }
            catch (UnauthorizedAccessException) { return PendingReadStatus.IoError; }
            catch { return PendingReadStatus.IoError; }

            if (string.IsNullOrWhiteSpace(json))
                return isLegacySharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;

            try { record = JsonUtility.FromJson<PendingWorkerFatalRecord>(json); }
            catch { return isLegacySharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt; }

            if (record == null)
                return isLegacySharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;

            // Check explicit appId ownership BEFORE schema/prefix/hash/age classification so
            // foreign-app OR unattributable shared-dir records are NEVER deleted as Corrupt.
            string recordAppId = (record.appId ?? string.Empty).Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(recordAppId) &&
                !string.IsNullOrEmpty(currentAppId) &&
                !string.Equals(recordAppId, currentAppId, StringComparison.OrdinalIgnoreCase))
            {
                return PendingReadStatus.ForeignApp;
            }

            bool unownedInSharedDir = isLegacySharedDir && string.IsNullOrEmpty(recordAppId);
            if (unownedInSharedDir && AnalyticsService.RegisteredServerProviderCount > 1)
                return PendingReadStatus.ForeignApp;

            if (record.schema != 1)
                return unownedInSharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;

            if (!IsValidReplayEventId(record.eventId, opts))
                return unownedInSharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;

            if (string.IsNullOrEmpty(record.stackHash) || !StackHashPattern.IsMatch(record.stackHash))
                return unownedInSharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;
            if (record.occurredAtUnixMs < MinValidUnixMs ||
                record.occurredAtUnixMs > nowUtcMs + MaxFutureToleranceMs ||
                record.occurredAtUnixMs < minValidAgeMs)
            {
                return unownedInSharedDir ? PendingReadStatus.ForeignApp : PendingReadStatus.Corrupt;
            }

            return PendingReadStatus.Ok;
        }

        private static bool IsValidReplayEventId(string eventId, ExceptionReportingOptions opts)
        {
            if (string.IsNullOrEmpty(eventId))
                return false;
            IReadOnlyList<string> prefixes = opts?.AcceptedReplayEventIdPrefixes;
            if (prefixes == null || prefixes.Count == 0)
                prefixes = ExceptionReportingOptions.DefaultAcceptedReplayPrefixes;

            for (int i = 0; i < prefixes.Count; i++)
            {
                string prefix = NormalizeEventIdPrefix(prefixes[i]);
                if (eventId.Length == prefix.Length + 32 &&
                    eventId.StartsWith(prefix, StringComparison.Ordinal) &&
                    Hex32Pattern.IsMatch(eventId.Substring(prefix.Length)))
                {
                    return true;
                }
            }

            string currentPrefix = NormalizeEventIdPrefix(opts?.EventIdPrefix);
            return eventId.Length == currentPrefix.Length + 32 &&
                   eventId.StartsWith(currentPrefix, StringComparison.Ordinal) &&
                   Hex32Pattern.IsMatch(eventId.Substring(currentPrefix.Length));
        }

        private static bool InvokeEventSink(
            ExceptionReportingOptions opts,
            string eventName,
            Dictionary<string, object> properties,
            AnalyticsEventOptions options)
        {
            try
            {
                if (opts?.EventSink != null)
                    return opts.EventSink(eventName, properties, options);
                return AnalyticsService.TryLogEvent(eventName, properties, options);
            }
            catch
            {
                return false;
            }
        }

        private static ExceptionReportingOptions CloneOptions(ExceptionReportingOptions source)
        {
            if (source == null)
                return new ExceptionReportingOptions();
            return new ExceptionReportingOptions
            {
                OwnedFramePrefixes = source.OwnedFramePrefixes != null
                    ? new List<string>(source.OwnedFramePrefixes)
                    : ExceptionReportingOptions.DefaultOwnedFramePrefixes,
                EventIdPrefix = NormalizeEventIdPrefix(source.EventIdPrefix),
                AcceptedReplayEventIdPrefixes = source.AcceptedReplayEventIdPrefixes != null
                    ? new List<string>(source.AcceptedReplayEventIdPrefixes)
                    : ExceptionReportingOptions.DefaultAcceptedReplayPrefixes,
                EnableLegacyUnpartitionedReplay = source.EnableLegacyUnpartitionedReplay,
                MaxReportsPerSession = source.MaxReportsPerSession,
                RecurringReportThreshold = source.RecurringReportThreshold,
                EnableWorkerFatalSpool = source.EnableWorkerFatalSpool,
                EnableUnobservedTaskExceptionCapture = source.EnableUnobservedTaskExceptionCapture,
                ContextProvider = source.ContextProvider,
                WorkerContextProvider = source.WorkerContextProvider,
                ExceptionTypeUnwrapper = source.ExceptionTypeUnwrapper,
                AggregateMessageSummarizer = source.AggregateMessageSummarizer,
                EventSink = source.EventSink,
                FlushAction = source.FlushAction
            };
        }

        private static int ClampMaxReports(ExceptionReportingOptions opts) =>
            Math.Max(1, Math.Min(100, opts?.MaxReportsPerSession ?? DefaultMaxReportsPerSession));

        private static int ClampRecurringThreshold(ExceptionReportingOptions opts) =>
            Math.Max(2, Math.Min(1000, opts?.RecurringReportThreshold ?? DefaultRecurringReportThreshold));

        private static string NormalizeEventIdPrefix(string prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix))
                return "zgs.fatal.";
            string trimmed = prefix.Trim().ToLowerInvariant();
            if (!trimmed.EndsWith(".", StringComparison.Ordinal))
                trimmed += ".";
            if (trimmed.Length > 32)
                return "zgs.fatal.";
            char first = trimmed[0];
            if (!((first >= 'a' && first <= 'z') || (first >= '0' && first <= '9')))
                return "zgs.fatal.";
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '.' || ch == '_' || ch == '-'))
                    return "zgs.fatal.";
            }
            return AnalyticsEventOptions.IsValidEventId(trimmed + "00000000000000000000000000000000")
                ? trimmed
                : "zgs.fatal.";
        }

        private static void InsertSortedBounded(
            List<(string Name, string FullPath)> list,
            (string Name, string FullPath) item)
        {
            int idx = list.Count;
            while (idx > 0 && StringComparer.OrdinalIgnoreCase.Compare(item.Name, list[idx - 1].Name) < 0)
                idx--;
            list.Insert(idx, item);
        }

        private static bool TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path))
                return true;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return !File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        internal static string NormalizeExceptionType(string exceptionType)
        {
            string candidate = exceptionType?.Trim() ?? string.Empty;
            if (candidate.Length == 0 || candidate.Length > MaxExceptionTypeLength)
                return "unknown";
            foreach (char value in candidate)
            {
                if (!char.IsLetterOrDigit(value) &&
                    value != '.' && value != '_' && value != '+' && value != '`')
                {
                    return "unknown";
                }
            }
            return candidate;
        }

        internal static string SanitizeIdentifier(string value, int maxLength, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback ?? string.Empty;
            string cleaned = Sanitize(value).Trim();
            cleaned = Whitespace.Replace(cleaned, "_");
            if (cleaned.Length == 0)
                return fallback ?? string.Empty;
            return cleaned.Length <= maxLength ? cleaned : cleaned.Substring(0, maxLength);
        }

        private static string NormalizeStack(string stackTrace)
        {
            string bounded = string.IsNullOrEmpty(stackTrace)
                ? string.Empty
                : (stackTrace.Length <= 32768 ? stackTrace : stackTrace.Substring(0, 32768));
            string[] lines = bounded.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var builder = new StringBuilder();
            int frames = 0;
            bool includedInnerHeader = false;
            foreach (string rawLine in lines)
            {
                string trimmed = rawLine.Trim();
                if (trimmed.Length == 0)
                    continue;
                if (!includedInnerHeader && frames == 0 && trimmed.StartsWith("Inner(", StringComparison.Ordinal))
                {
                    string innerLine = Sanitize(trimmed);
                    innerLine = LineNumber.Replace(innerLine, string.Empty);
                    innerLine = Address.Replace(innerLine, "<addr>");
                    innerLine = Whitespace.Replace(innerLine.Trim(), " ");
                    if (innerLine.Length == 0)
                        continue;
                    includedInnerHeader = true;
                    builder.Append(innerLine);
                    continue;
                }
                string line = trimmed;
                if (line.StartsWith("at ", StringComparison.Ordinal))
                    line = line.Substring(3).TrimStart();
                line = FrameUnityLocationSuffix.Replace(line, ")");
                line = FrameClrLocationSuffix.Replace(line, ")");
                line = FrameTrailingAddressSuffix.Replace(line, ")");
                line = Sanitize(line);
                line = LineNumber.Replace(line, string.Empty);
                line = Address.Replace(line, "<addr>");
                line = Whitespace.Replace(line.Trim(), " ");
                line = FrameSpaceBeforeParen.Replace(line, "(");
                if (line.Length == 0)
                    continue;
                if (builder.Length > 0)
                    builder.Append('\n');
                builder.Append(line);
                frames++;
                if (frames >= MaxStackFrames)
                    break;
            }
            return builder.ToString();
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
                return value ?? string.Empty;
            return value.Substring(0, maxLength);
        }
    }
}
