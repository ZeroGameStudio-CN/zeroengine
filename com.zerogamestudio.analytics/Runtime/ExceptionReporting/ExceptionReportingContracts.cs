using System;
using System.Collections.Generic;

namespace ZGS.Analytics
{
    /// <summary>Action carried by server-driven X-ZGS-Exception-Policy directives.</summary>
    public enum ExceptionPolicyAction
    {
        Allow = 0,
        MuteAppException = 1
    }

    /// <summary>Distinguishes local enqueue, server-policy mute, quota/dedup suppression, and transient queue failure.</summary>
    public enum ExceptionSubmissionOutcome
    {
        Disabled = 0,
        Enqueued = 1,
        MutedByPolicy = 2,
        SuppressedByQuotaOrDedup = 3,
        TransientFailure = 4
    }

    /// <summary>Immutable snapshot of the build identity associated with an exception or running client.</summary>
    public readonly struct ExceptionBuildIdentity
    {
        public string AppId { get; }
        public string AppVersion { get; }
        public string CodeRevision { get; }
        public string BuildGuid { get; }
        public string Platform { get; }
        public string PlatformFamily { get; }
        public string StoreChannel { get; }
        public bool IsEditor { get; }

        public ExceptionBuildIdentity(
            string appId,
            string appVersion,
            string codeRevision,
            string buildGuid,
            string platform,
            string platformFamily,
            string storeChannel,
            bool isEditor)
        {
            AppId = (appId ?? string.Empty).Trim().ToUpperInvariant();
            AppVersion = ExceptionVersionNormalizer.NormalizeAppVersion(appVersion);
            CodeRevision = ExceptionVersionNormalizer.NormalizeCodeRevision(codeRevision);
            BuildGuid = (buildGuid ?? string.Empty).Trim();
            Platform = (platform ?? string.Empty).Trim();
            PlatformFamily = (platformFamily ?? string.Empty).Trim().ToLowerInvariant();
            StoreChannel = (storeChannel ?? string.Empty).Trim().ToLowerInvariant();
            IsEditor = isEditor;
        }
    }

    /// <summary>Optional game-specific main-thread context attached to emitted app_exception events.</summary>
    public sealed class ExceptionContextSnapshot
    {
        public string Scene { get; set; }
        public bool RunActive { get; set; }
        public string RunId { get; set; }
        public string RunMode { get; set; }
        public float ElapsedRunSeconds { get; set; }
        public int RoomIndex { get; set; }
        public bool IsDebugRun { get; set; }
        public bool IsModded { get; set; }
        public int ActiveModCount { get; set; }
        public string ActiveModSetFingerprint { get; set; }
        public IReadOnlyDictionary<string, object> ExtraProperties { get; set; }
    }

    /// <summary>Thread-safe snapshot captured on worker threads when spooling unhandled fatal exceptions.</summary>
    public readonly struct WorkerExceptionContextSnapshot
    {
        public bool HasScene { get; }
        public string Scene { get; }
        public bool RunActive { get; }
        public string RunId { get; }
        public string RunMode { get; }
        public float ElapsedRunSeconds { get; }
        public int RoomIndex { get; }
        public bool IsModded { get; }
        public int ActiveModCount { get; }
        public string ActiveModSetFingerprint { get; }

        public WorkerExceptionContextSnapshot(
            bool hasScene,
            string scene,
            bool runActive,
            string runId,
            string runMode,
            float elapsedRunSeconds,
            int roomIndex,
            bool isModded,
            int activeModCount,
            string activeModSetFingerprint)
        {
            HasScene = hasScene;
            Scene = scene ?? string.Empty;
            RunActive = runActive;
            RunId = runId ?? string.Empty;
            RunMode = runMode ?? string.Empty;
            ElapsedRunSeconds = elapsedRunSeconds;
            RoomIndex = roomIndex;
            IsModded = isModded;
            ActiveModCount = activeModCount;
            ActiveModSetFingerprint = activeModSetFingerprint ?? string.Empty;
        }
    }

    /// <summary>Per-game opt-in configuration for <see cref="ExceptionReporter"/>.</summary>
    public sealed class ExceptionReportingOptions
    {
        public static readonly string[] DefaultOwnedFramePrefixes = { "ZeroEngine.", "ZGS." };
        public static readonly string[] DefaultAcceptedReplayPrefixes = { "zgs.fatal." };

        /// <summary>Stack frame prefixes treated as studio/game-owned when preserving deep frames.</summary>
        public IReadOnlyList<string> OwnedFramePrefixes { get; set; } = DefaultOwnedFramePrefixes;

        /// <summary>Event ID prefix used for newly spooled worker-thread fatal records (e.g. "zgs.fatal." or "pob2.fatal.").</summary>
        public string EventIdPrefix { get; set; } = "zgs.fatal.";

        /// <summary>Event ID prefixes accepted when replaying previously spooled fatal files from disk.</summary>
        public IReadOnlyList<string> AcceptedReplayEventIdPrefixes { get; set; } = DefaultAcceptedReplayPrefixes;

        /// <summary>Opt-in migration flag to also drain legacy unpartitioned Diagnostics/pending-fatals files matching this app.</summary>
        public bool EnableLegacyUnpartitionedReplay { get; set; } = false;

        /// <summary>Maximum app_exception events emitted per session (clamped to [1, 100]).</summary>
        public int MaxReportsPerSession { get; set; } = 10;

        /// <summary>Non-fatal same-stack count required to emit a single durable recurring escalation.</summary>
        public int RecurringReportThreshold { get; set; } = 10;

        /// <summary>Whether worker-thread unhandled exceptions may spool to disk in non-Editor builds.</summary>
        public bool EnableWorkerFatalSpool { get; set; } = true;

        /// <summary>Whether TaskScheduler.UnobservedTaskException is captured into a bounded finalizer-safe queue and drained on main thread.</summary>
        public bool EnableUnobservedTaskExceptionCapture { get; set; } = true;

        /// <summary>Optional main-thread callback returning game-specific run/mod/debug context.</summary>
        public Func<ExceptionContextSnapshot> ContextProvider { get; set; }

        /// <summary>Optional lock-free callback returning session context safely from worker threads.</summary>
        public Func<WorkerExceptionContextSnapshot> WorkerContextProvider { get; set; }

        /// <summary>Optional unwrapper for proxy exception types (e.g. BoundedLogException).</summary>
        public Func<string, string> ExceptionTypeUnwrapper { get; set; }

        /// <summary>Optional summarizer for AggregateException messages.</summary>
        public Func<AggregateException, int, string> AggregateMessageSummarizer { get; set; }

        /// <summary>Optional event sink override (defaults to <see cref="AnalyticsService.TryLogEvent"/>).</summary>
        public Func<string, Dictionary<string, object>, AnalyticsEventOptions, bool> EventSink { get; set; }

        /// <summary>Optional flush callback override (defaults to <see cref="AnalyticsService.Flush"/>).</summary>
        public Action FlushAction { get; set; }
    }
}
