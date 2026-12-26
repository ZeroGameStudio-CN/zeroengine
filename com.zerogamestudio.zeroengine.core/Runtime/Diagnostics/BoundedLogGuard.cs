using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityObject = UnityEngine.Object;

namespace ZeroEngine.Diagnostics
{
    /// <summary>
    /// Bounded runtime log guardrail for Player builds:
    /// 1) Strips stack traces from non-development Log (and optionally Warning) entries (A1).
    /// 2) Wraps <see cref="Debug.unityLogger"/> with hard per-signature, separate normal/error
    ///    signature-table, count, exact UTF-8 byte, and single-message/exception caps while
    ///    preserving exact pre-guard counts for feedback diagnostics and packaged smoke checks (A2/A3).
    /// Editor sessions remain unwrapped unless explicitly installed by unit tests.
    /// </summary>
    public static class BoundedLogGuard
    {
        public const string DefaultDisableArg = "--ze-disable-log-guard";
        public const string DefaultKeepWarningStackTraceArg = "--ze-keep-warning-stacktrace";

        public const int DefaultMaxPassedPerSignature = 3;
        public const int DefaultMaxTrackedSignatures = 2048;
        public const int DefaultMaxTrackedErrorSignatures = 512;
        public const int DefaultMaxPassedNormalCount = 5000;
        public const long DefaultMaxPassedNormalBytes = 2L * 1024L * 1024L;
        public const int DefaultMaxPassedErrorCount = 500;
        public const long DefaultMaxPassedErrorBytes = 1L * 1024L * 1024L;
        public const int DefaultMaxSingleNormalChars = 4096;
        public const int DefaultMaxSingleErrorChars = 8192;
        public const int DefaultMaxSingleExceptionStackChars = 16384;
        public const long DefaultMaxSingleExceptionBytes = 24L * 1024L;
        public const int DefaultMaxSignatureChars = 160;
        public const int DefaultMaxReentryDepth = 1;

        private const string TruncatedSuffix = " ...[truncated]";
        private const int MaxStackScanChars = 32768;
        private const int MaxStackScanLines = 128;
        private const int MaxSignatureStackFrames = 5;
        private const int MaxInnerExceptionDepth = 4;
        private const int MaxAggregateBranches = 4;
        private const int MaxTotalExceptionNodes = 8;
        private const int MaxFormatAlignmentWidth = 256;
        private const int MaxSignaturePreviewChars = 256;

        private static readonly HashSet<Type> TrustedStandardExceptionTypes = new()
        {
            typeof(Exception),
            typeof(SystemException),
            typeof(InvalidOperationException),
            typeof(ArgumentException),
            typeof(ArgumentNullException),
            typeof(NullReferenceException),
            typeof(IndexOutOfRangeException),
            typeof(KeyNotFoundException),
            typeof(FormatException),
            typeof(NotSupportedException),
            typeof(NotImplementedException),
            typeof(ObjectDisposedException),
            typeof(TimeoutException),
            typeof(OperationCanceledException),
            typeof(System.Threading.Tasks.TaskCanceledException),
            typeof(System.IO.IOException),
            typeof(UnauthorizedAccessException),
            typeof(UnityException),
            typeof(MissingReferenceException),
            typeof(UnassignedReferenceException),
            typeof(MissingComponentException),
        };

        private sealed class ExceptionReferenceComparer : IEqualityComparer<Exception>
        {
            public static readonly ExceptionReferenceComparer Instance = new();
            public bool Equals(Exception x, Exception y) => ReferenceEquals(x, y);
            public int GetHashCode(Exception obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        /// <summary>
        /// Produces a strictly bounded, DAG-safe summary for an <see cref="AggregateException"/> without
        /// calling <see cref="AggregateException.Message"/> (which eagerly expands all inner trees).
        /// Reusable on fatal unhandled exception reporting paths.
        /// </summary>
        public static string SummarizeAggregateForDiagnostics(AggregateException aggregate, int maxChars = 1024)
        {
            if (aggregate == null)
                return "AggregateException";

            bool getterThrew = false;
            var sb = new StringBuilder(Math.Min(maxChars, 256));
            sb.Append(GuardHandler.SafeGetAggregateRootHeader(aggregate, ref getterThrew));

            var visited = new HashSet<Exception>(ExceptionReferenceComparer.Instance) { aggregate };
            var queue = new Queue<(Exception Ex, int Depth)>();
            bool truncated = false;
            int visitedNodes = 1;
            GuardHandler.EnqueueChildExceptions(aggregate, childDepth: 1, queue, visited, ref getterThrew, ref truncated);

            while (queue.Count > 0 && sb.Length < maxChars)
            {
                var (child, depth) = queue.Dequeue();
                if (child == null)
                    continue;
                if (depth > MaxInnerExceptionDepth || visitedNodes >= MaxTotalExceptionNodes)
                {
                    truncated = true;
                    break;
                }
                visitedNodes++;

                string cType = GuardHandler.SafeGetExceptionTypeName(child, ref getterThrew);
                string cMsg = child is AggregateException aggChild
                    ? GuardHandler.SafeGetAggregateRootHeader(aggChild, ref getterThrew)
                    : GuardHandler.SafeGetExceptionMessage(child, ref getterThrew);

                sb.Append(" ---> ").Append(cType);
                if (!string.IsNullOrEmpty(cMsg))
                    sb.Append(": ").Append(GuardHandler.TruncateForForward(cMsg, 160));

                GuardHandler.EnqueueChildExceptions(child, childDepth: depth + 1, queue, visited, ref getterThrew, ref truncated);
            }

            if (truncated)
                sb.Append(" ---> ...[inner chain truncated]");
            if (getterThrew)
                sb.Append(" [property-getter-error]");

            return GuardHandler.TruncateForForward(sb.ToString(), maxChars);
        }

        private static readonly object InstallSync = new();
        private static GuardHandler activeGuard;
        private static ILogHandler originalHandler;

        /// <summary>
        /// Bounded proxy exception forwarded only when an original exception exceeds single-entry
        /// size/depth limits or throws from its own property getters. Preserves LogType.Exception
        /// routing (e.g. Application.logMessageReceived) while strictly bounding Player.log output.
        /// </summary>
        public sealed class BoundedLogException : Exception
        {
            private readonly string boundedStackTrace;

            public string OriginalExceptionType { get; }

            public BoundedLogException(string originalExceptionType, string boundedMessage, string boundedStackTrace)
                : base(boundedMessage ?? string.Empty)
            {
                OriginalExceptionType = originalExceptionType ?? "Exception";
                this.boundedStackTrace = boundedStackTrace ?? string.Empty;
            }

            public override string StackTrace => boundedStackTrace;

            public override string ToString()
            {
                return boundedStackTrace.Length > 0
                    ? Message + "\n" + boundedStackTrace
                    : Message;
            }
        }

        public readonly struct Budget
        {
            public readonly int MaxPassedPerSignature;
            public readonly int MaxTrackedSignatures;
            public readonly int MaxTrackedErrorSignatures;
            public readonly int MaxPassedNormalCount;
            public readonly long MaxPassedNormalBytes;
            public readonly int MaxPassedErrorCount;
            public readonly long MaxPassedErrorBytes;
            public readonly int MaxSingleNormalChars;
            public readonly int MaxSingleErrorChars;
            public readonly int MaxSingleExceptionStackChars;
            public readonly long MaxSingleExceptionBytes;
            public readonly int MaxSignatureChars;
            public readonly int MaxReentryDepth;

            public Budget(
                int maxPassedPerSignature = DefaultMaxPassedPerSignature,
                int maxTrackedSignatures = DefaultMaxTrackedSignatures,
                int maxPassedNormalCount = DefaultMaxPassedNormalCount,
                long maxPassedNormalBytes = DefaultMaxPassedNormalBytes,
                int maxPassedErrorCount = DefaultMaxPassedErrorCount,
                long maxPassedErrorBytes = DefaultMaxPassedErrorBytes,
                int maxSingleNormalChars = DefaultMaxSingleNormalChars,
                int maxSingleErrorChars = DefaultMaxSingleErrorChars,
                int maxSignatureChars = DefaultMaxSignatureChars,
                int maxReentryDepth = DefaultMaxReentryDepth,
                int maxTrackedErrorSignatures = DefaultMaxTrackedErrorSignatures,
                int maxSingleExceptionStackChars = DefaultMaxSingleExceptionStackChars,
                long maxSingleExceptionBytes = DefaultMaxSingleExceptionBytes)
            {
                MaxPassedPerSignature = Math.Max(1, maxPassedPerSignature);
                MaxTrackedSignatures = Math.Max(1, maxTrackedSignatures);
                MaxTrackedErrorSignatures = Math.Max(1, maxTrackedErrorSignatures);
                MaxPassedNormalCount = Math.Max(0, maxPassedNormalCount);
                MaxPassedNormalBytes = Math.Max(0L, maxPassedNormalBytes);
                MaxPassedErrorCount = Math.Max(0, maxPassedErrorCount);
                MaxPassedErrorBytes = Math.Max(0L, maxPassedErrorBytes);
                MaxSingleNormalChars = Math.Max(64, maxSingleNormalChars);
                MaxSingleErrorChars = Math.Max(64, maxSingleErrorChars);
                MaxSingleExceptionStackChars = Math.Max(256, maxSingleExceptionStackChars);
                MaxSingleExceptionBytes = Math.Max(512L, maxSingleExceptionBytes);
                MaxSignatureChars = Math.Max(32, maxSignatureChars);
                MaxReentryDepth = Math.Max(0, maxReentryDepth);
            }

            public static Budget Default => new(
                DefaultMaxPassedPerSignature,
                DefaultMaxTrackedSignatures,
                DefaultMaxPassedNormalCount,
                DefaultMaxPassedNormalBytes,
                DefaultMaxPassedErrorCount,
                DefaultMaxPassedErrorBytes,
                DefaultMaxSingleNormalChars,
                DefaultMaxSingleErrorChars,
                DefaultMaxSignatureChars,
                DefaultMaxReentryDepth,
                DefaultMaxTrackedErrorSignatures,
                DefaultMaxSingleExceptionStackChars,
                DefaultMaxSingleExceptionBytes);
        }

        public readonly struct TypeStats
        {
            public readonly long Observed;
            public readonly long Passed;
            public readonly long Suppressed;

            public TypeStats(long observed, long passed, long suppressed)
            {
                Observed = observed;
                Passed = passed;
                Suppressed = suppressed;
            }
        }

        public readonly struct SignatureSummary
        {
            public readonly LogType LogType;
            public readonly string Signature;
            public readonly long Observed;
            public readonly long Passed;
            public readonly long Suppressed;

            public SignatureSummary(LogType logType, string signature, long observed, long passed, long suppressed)
            {
                LogType = logType;
                Signature = signature;
                Observed = observed;
                Passed = passed;
                Suppressed = suppressed;
            }
        }

        public sealed class Snapshot
        {
            public static readonly Snapshot Inactive = new(
                active: false,
                installed: false,
                uniqueNormalSignatures: 0,
                maxTrackedNormalSignatures: DefaultMaxTrackedSignatures,
                uniqueErrorSignatures: 0,
                maxTrackedErrorSignatures: DefaultMaxTrackedErrorSignatures,
                overflowObserved: 0,
                warningOverflowObserved: 0,
                errorOverflowObserved: 0,
                reentrantDropped: 0,
                estimatedNormalBytesPassed: 0,
                estimatedErrorBytesPassed: 0,
                maxWarningSignatureObserved: 0,
                topRepeatedWarningSignature: string.Empty,
                log: default,
                warning: default,
                error: default,
                assert: default,
                exception: default,
                topSignatures: Array.Empty<SignatureSummary>());

            public readonly bool Active;
            public readonly bool Installed;
            public readonly int UniqueNormalSignatures;
            public readonly int MaxTrackedNormalSignatures;
            public readonly int UniqueErrorSignatures;
            public readonly int MaxTrackedErrorSignatures;
            public readonly long OverflowObserved;
            public readonly long WarningOverflowObserved;
            public readonly long ErrorOverflowObserved;
            public readonly long ReentrantDropped;
            public readonly long EstimatedNormalBytesPassed;
            public readonly long EstimatedErrorBytesPassed;
            public readonly long MaxWarningSignatureObserved;
            public readonly string TopRepeatedWarningSignature;
            public readonly TypeStats Log;
            public readonly TypeStats Warning;
            public readonly TypeStats Error;
            public readonly TypeStats Assert;
            public readonly TypeStats Exception;
            public readonly SignatureSummary[] TopSignatures;

            public int UniqueSignatures => UniqueNormalSignatures + UniqueErrorSignatures;
            public int MaxTrackedSignatures => MaxTrackedNormalSignatures + MaxTrackedErrorSignatures;
            public bool Bypassed => Installed && !Active;
            public bool NormalTableSaturated => UniqueNormalSignatures >= MaxTrackedNormalSignatures;
            public bool ErrorTableSaturated => UniqueErrorSignatures >= MaxTrackedErrorSignatures;

            public long TotalObserved => SaturatingAdd(
                SaturatingAdd(Log.Observed, Warning.Observed),
                SaturatingAdd(Error.Observed, SaturatingAdd(Assert.Observed, Exception.Observed)));

            public long TotalPassed => SaturatingAdd(
                SaturatingAdd(Log.Passed, Warning.Passed),
                SaturatingAdd(Error.Passed, SaturatingAdd(Assert.Passed, Exception.Passed)));

            public long TotalSuppressed => SaturatingAdd(
                SaturatingAdd(Log.Suppressed, Warning.Suppressed),
                SaturatingAdd(Error.Suppressed, SaturatingAdd(Assert.Suppressed, Exception.Suppressed)));

            public long ErrorLikeObserved =>
                SaturatingAdd(Error.Observed, SaturatingAdd(Assert.Observed, Exception.Observed));

            public Snapshot(
                bool active,
                bool installed,
                int uniqueNormalSignatures,
                int maxTrackedNormalSignatures,
                int uniqueErrorSignatures,
                int maxTrackedErrorSignatures,
                long overflowObserved,
                long warningOverflowObserved,
                long errorOverflowObserved,
                long reentrantDropped,
                long estimatedNormalBytesPassed,
                long estimatedErrorBytesPassed,
                long maxWarningSignatureObserved,
                string topRepeatedWarningSignature,
                TypeStats log,
                TypeStats warning,
                TypeStats error,
                TypeStats assert,
                TypeStats exception,
                SignatureSummary[] topSignatures)
            {
                Active = active;
                Installed = installed;
                UniqueNormalSignatures = uniqueNormalSignatures;
                MaxTrackedNormalSignatures = maxTrackedNormalSignatures;
                UniqueErrorSignatures = uniqueErrorSignatures;
                MaxTrackedErrorSignatures = maxTrackedErrorSignatures;
                OverflowObserved = overflowObserved;
                WarningOverflowObserved = warningOverflowObserved;
                ErrorOverflowObserved = errorOverflowObserved;
                ReentrantDropped = reentrantDropped;
                EstimatedNormalBytesPassed = estimatedNormalBytesPassed;
                EstimatedErrorBytesPassed = estimatedErrorBytesPassed;
                MaxWarningSignatureObserved = maxWarningSignatureObserved;
                TopRepeatedWarningSignature = topRepeatedWarningSignature ?? string.Empty;
                Log = log;
                Warning = warning;
                Error = error;
                Assert = assert;
                Exception = exception;
                TopSignatures = topSignatures ?? Array.Empty<SignatureSummary>();
            }
        }

        public static bool IsInstalled
        {
            get
            {
                lock (InstallSync)
                {
                    return activeGuard != null;
                }
            }
        }

        /// <summary>
        /// True only when the guard is installed AND currently attached as <see cref="Debug.unityLogger"/>'s
        /// active log handler (detects downstream handler takeover).
        /// </summary>
        public static bool IsActive
        {
            get
            {
                GuardHandler guard;
                lock (InstallSync)
                {
                    guard = activeGuard;
                }
                return guard != null && ReferenceEquals(Debug.unityLogger.logHandler, guard);
            }
        }

        /// <summary>
        /// Opt-in Player bootstrap helper: skips Editor sessions and honors disable / keep-warning-stacktrace CLI flags.
        /// </summary>
        public static void InitializeForPlayer(
            string disableArg = DefaultDisableArg,
            string keepWarningStackTraceArg = DefaultKeepWarningStackTraceArg,
            Budget? budget = null)
        {
            Uninstall();
            if (Application.isEditor)
                return;

            string[] args = SafeGetCommandLineArgs();
            if (!string.IsNullOrEmpty(disableArg) && HasArg(args, disableArg))
                return;

            if (!Debug.isDebugBuild)
                ApplyReleaseStackTracePolicy(keepWarningStackTrace: !string.IsNullOrEmpty(keepWarningStackTraceArg) && HasArg(args, keepWarningStackTraceArg));

            Install(budget ?? Budget.Default);
        }

        public static void ApplyReleaseStackTracePolicy(bool keepWarningStackTrace = false)
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            if (!keepWarningStackTrace)
                Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
        }

        public readonly struct SuppressedExceptionNotice
        {
            public readonly string TypeName;
            public readonly string Message;
            public readonly string StackTrace;

            public SuppressedExceptionNotice(string typeName, string message, string stackTrace)
            {
                TypeName = typeName ?? string.Empty;
                Message = message ?? string.Empty;
                StackTrace = stackTrace ?? string.Empty;
            }
        }

        public static GuardHandler CreateHandler(
            ILogHandler inner,
            Budget budget,
            Action<SuppressedExceptionNotice> onSuppressedException = null,
            Func<bool> canNotifySuppressedException = null)
        {
            return new GuardHandler(
                inner ?? throw new ArgumentNullException(nameof(inner)),
                budget,
                onSuppressedException,
                canNotifySuppressedException);
        }

        private static Action<SuppressedExceptionNotice> suppressedExceptionNotifier;
        private static Func<bool> canNotifySuppressedExceptionCallback;

        public static void RegisterSuppressedExceptionSink(
            Action<SuppressedExceptionNotice> notifier,
            Func<bool> canNotify)
        {
            suppressedExceptionNotifier = notifier;
            canNotifySuppressedExceptionCallback = canNotify;
        }

        public static void Install(Budget budget)
        {
            lock (InstallSync)
            {
                ILogHandler current = Debug.unityLogger.logHandler;
                if (activeGuard != null && ReferenceEquals(current, activeGuard))
                    return;

                ILogHandler baseHandler = Unwrap(current);
                if (baseHandler == null)
                    return;

                originalHandler = baseHandler;
                activeGuard = new GuardHandler(
                    baseHandler,
                    budget,
                    notice => suppressedExceptionNotifier?.Invoke(notice),
                    () => canNotifySuppressedExceptionCallback != null && canNotifySuppressedExceptionCallback());
                Debug.unityLogger.logHandler = activeGuard;
            }
        }

        public static void Uninstall()
        {
            lock (InstallSync)
            {
                if (activeGuard != null)
                {
                    if (ReferenceEquals(Debug.unityLogger.logHandler, activeGuard) && originalHandler != null)
                        Debug.unityLogger.logHandler = originalHandler;
                    activeGuard = null;
                    originalHandler = null;
                }
            }
        }

        public static Snapshot CaptureSnapshot(int topLimit = 20)
        {
            GuardHandler guard;
            lock (InstallSync)
            {
                guard = activeGuard;
            }
            if (guard == null)
                return Snapshot.Inactive;

            bool attached = ReferenceEquals(Debug.unityLogger.logHandler, guard);
            return guard.CaptureSnapshot(topLimit, active: attached, installed: true);
        }

        public static string FormatDiagnosticReport(int topLimit = 20)
        {
            return FormatDiagnosticReport(CaptureSnapshot(topLimit));
        }

        public static string FormatDiagnosticReport(Snapshot snapshot)
        {
            snapshot ??= Snapshot.Inactive;
            var sb = new StringBuilder(512);
            sb.Append("guard_active: ").AppendLine(snapshot.Active ? "true" : "false");
            sb.Append("guard_installed: ").AppendLine(snapshot.Installed ? "true" : "false");
            if (snapshot.Bypassed)
                sb.AppendLine("guard_bypassed: true");
            sb.Append("observed_total: ").AppendLine(snapshot.TotalObserved.ToString(CultureInfo.InvariantCulture));
            sb.Append("passed_total: ").AppendLine(snapshot.TotalPassed.ToString(CultureInfo.InvariantCulture));
            sb.Append("suppressed_total: ").AppendLine(snapshot.TotalSuppressed.ToString(CultureInfo.InvariantCulture));
            sb.Append("unique_normal_signatures: ").Append(snapshot.UniqueNormalSignatures)
                .Append('/').AppendLine(snapshot.MaxTrackedNormalSignatures.ToString(CultureInfo.InvariantCulture));
            sb.Append("unique_error_signatures: ").Append(snapshot.UniqueErrorSignatures)
                .Append('/').AppendLine(snapshot.MaxTrackedErrorSignatures.ToString(CultureInfo.InvariantCulture));
            sb.Append("overflow_observed: ").AppendLine(snapshot.OverflowObserved.ToString(CultureInfo.InvariantCulture));
            sb.Append("warning_overflow_observed: ").AppendLine(snapshot.WarningOverflowObserved.ToString(CultureInfo.InvariantCulture));
            sb.Append("error_overflow_observed: ").AppendLine(snapshot.ErrorOverflowObserved.ToString(CultureInfo.InvariantCulture));
            sb.Append("reentrant_dropped: ").AppendLine(snapshot.ReentrantDropped.ToString(CultureInfo.InvariantCulture));
            sb.Append("passed_normal_bytes: ").AppendLine(snapshot.EstimatedNormalBytesPassed.ToString(CultureInfo.InvariantCulture));
            sb.Append("passed_error_bytes: ").AppendLine(snapshot.EstimatedErrorBytesPassed.ToString(CultureInfo.InvariantCulture));
            AppendTypeLine(sb, "Log", snapshot.Log);
            AppendTypeLine(sb, "Warning", snapshot.Warning);
            AppendTypeLine(sb, "Error", snapshot.Error);
            AppendTypeLine(sb, "Assert", snapshot.Assert);
            AppendTypeLine(sb, "Exception", snapshot.Exception);

            if (snapshot.TopSignatures.Length > 0)
            {
                sb.AppendLine("top_signatures:");
                for (int i = 0; i < snapshot.TopSignatures.Length; i++)
                {
                    var item = snapshot.TopSignatures[i];
                    sb.Append("  - [").Append(item.LogType).Append("] observed=").Append(item.Observed)
                        .Append(" passed=").Append(item.Passed)
                        .Append(" suppressed=").Append(item.Suppressed)
                        .Append(" sig=").AppendLine(item.Signature);
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static void AppendTypeLine(StringBuilder sb, string label, TypeStats stats)
        {
            sb.Append("type_").Append(label).Append(": observed=").Append(stats.Observed)
                .Append(" passed=").Append(stats.Passed)
                .Append(" suppressed=").AppendLine(stats.Suppressed.ToString(CultureInfo.InvariantCulture));
        }

        private static ILogHandler Unwrap(ILogHandler handler)
        {
            int hops = 0;
            while (handler is GuardHandler wrapped && hops++ < 8)
                handler = wrapped.InnerHandler;
            return handler;
        }

        private static string[] SafeGetCommandLineArgs()
        {
            try
            {
                return Environment.GetCommandLineArgs();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static bool HasArg(string[] args, string flag)
        {
            if (args == null)
                return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static long SaturatingAdd(long a, long b)
        {
            if (a <= 0 || b <= 0)
                return a + b;
            return long.MaxValue - a < b ? long.MaxValue : a + b;
        }

        public static void SaturatingIncrement(ref long value)
        {
            if (value < long.MaxValue)
                value++;
        }

        public sealed class GuardHandler : ILogHandler
        {
            private static readonly Regex GuidPattern = new(
                @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
                RegexOptions.Compiled);
            // Left boundary prevents matching "s://" inside "https://"; stop at whitespace so trailing error
            // reasons (e.g. "missing", "denied", HTTP codes) remain distinct in the signature.
            private static readonly Regex WindowsPathPattern = new(
                @"(?i)(?<![A-Za-z0-9_])(?:[a-z]:[\\/]|\\\\)[^\s""'<>|)\]]+",
                RegexOptions.Compiled);
            private static readonly Regex UnixPathPattern = new(
                @"(?<![\w:/])/(?:Users|home|private|var|tmp|opt|mnt|Volumes|storage|data|sdcard|Android)/[^\s""'<>|)\]]*",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);
            private static readonly Regex HexTokenPattern = new(
                @"(?:\b0x[0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*[a-fA-F])(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{8,}\b|\b[0-9a-fA-F]{16,}\b)",
                RegexOptions.Compiled);
            // Matches integer and decimal durations/sizes with optional space before unit (e.g. "1.2ms", "6001 milliseconds", "12 bytes").
            private static readonly Regex TimedMetricPattern = new(
                @"(?i)(?<![A-Za-z0-9_.])\d+(?:\.\d+)?(\s*(?:milliseconds?|ms|seconds?|sec|s|bytes?|kb|mb|gb))\b",
                RegexOptions.Compiled);
            private static readonly Regex FloatPattern = new(
                @"(?<![A-Za-z0-9_.])-?\d+\.\d+(?![A-Za-z0-9_.])",
                RegexOptions.Compiled);
            private static readonly Regex LargeNumberPattern = new(
                @"\b\d{4,}\b",
                RegexOptions.Compiled);
            private static readonly Regex WhitespacePattern = new(
                @"\s+",
                RegexOptions.Compiled);

            [ThreadStatic]
            private static int reentryDepth;

            private sealed class Entry
            {
                public readonly LogType LogType;
                public readonly string Signature;
                public long Observed;
                public long Passed;
                public long Suppressed;
                public int SuppressedExceptionNotified;

                public Entry(LogType logType, string signature)
                {
                    LogType = logType;
                    Signature = signature;
                }
            }

            private readonly struct SignatureKey : IEquatable<SignatureKey>
            {
                public readonly LogType LogType;
                public readonly string Signature;

                public SignatureKey(LogType logType, string signature)
                {
                    LogType = logType;
                    Signature = signature;
                }

                public bool Equals(SignatureKey other) =>
                    LogType == other.LogType && string.Equals(Signature, other.Signature, StringComparison.Ordinal);

                public override bool Equals(object obj) => obj is SignatureKey other && Equals(other);

                public override int GetHashCode() => HashCode.Combine((int)LogType, Signature);
            }

            private readonly struct ExceptionInspection
            {
                public readonly string TypeName;
                public readonly string Message;
                public readonly string StackTrace;
                public readonly string Signature;
                public readonly Exception ForwardException;
                public readonly long ForwardBytes;
                public readonly bool HasRealStackTrace;

                public ExceptionInspection(
                    string typeName,
                    string message,
                    string stackTrace,
                    string signature,
                    Exception forwardException,
                    long forwardBytes,
                    bool hasRealStackTrace = true)
                {
                    TypeName = typeName;
                    Message = message;
                    StackTrace = stackTrace;
                    Signature = signature;
                    ForwardException = forwardException;
                    ForwardBytes = forwardBytes;
                    HasRealStackTrace = hasRealStackTrace;
                }
            }

            private const int MaxSuppressedExceptionNotificationsPerSignature = 32;
            private const int MaxSuppressedExceptionNotificationsForOverflow = 64;

            private readonly object sync = new();
            private readonly Budget budget;
            private readonly Action<SuppressedExceptionNotice> onSuppressedException;
            private readonly Func<bool> canNotifySuppressedException;
            private readonly Dictionary<SignatureKey, Entry> normalEntries;
            private readonly Dictionary<SignatureKey, Entry> errorEntries;
            private readonly Entry[] overflowEntries = new Entry[5];
            private readonly long[] observedByType = new long[5];
            private readonly long[] passedByType = new long[5];
            private readonly long[] suppressedByType = new long[5];
            private long passedNormalCount;
            private long passedNormalBytes;
            private long passedErrorCount;
            private long passedErrorBytes;
            private long overflowObserved;
            private long reentrantDropped;

            public ILogHandler InnerHandler { get; }

            internal GuardHandler(
                ILogHandler innerHandler,
                Budget budget,
                Action<SuppressedExceptionNotice> onSuppressedException = null,
                Func<bool> canNotifySuppressedException = null)
            {
                InnerHandler = innerHandler ?? throw new ArgumentNullException(nameof(innerHandler));
                this.budget = budget;
                this.onSuppressedException = onSuppressedException;
                this.canNotifySuppressedException = canNotifySuppressedException;
                normalEntries = new Dictionary<SignatureKey, Entry>(Math.Min(256, budget.MaxTrackedSignatures));
                errorEntries = new Dictionary<SignatureKey, Entry>(Math.Min(128, budget.MaxTrackedErrorSignatures));
                for (int i = 0; i < overflowEntries.Length; i++)
                {
                    var logType = (LogType)i;
                    overflowEntries[i] = new Entry(logType, $"[overflow:{logType}]");
                }
            }

            public void LogFormat(LogType logType, UnityObject context, string format, params object[] args)
            {
                if (reentryDepth > budget.MaxReentryDepth)
                {
                    RecordReentrantDrop(logType);
                    return;
                }

                reentryDepth++;
                try
                {
                    bool errorLike = IsErrorLike(logType);
                    int maxForwardChars = errorLike ? budget.MaxSingleErrorChars : budget.MaxSingleNormalChars;
                    bool budgetExhausted = IsGlobalBudgetExhausted(errorLike);

                    // When global budget is already spent, render only a bounded prefix without calling
                    // arbitrary user ToString()/IFormattable implementations.
                    int renderCap = budgetExhausted ? MaxSignaturePreviewChars : maxForwardChars;
                    string rendered = RenderMessageBounded(format, args, renderCap, allowArbitraryToString: !budgetExhausted);
                    string signature = BuildFormatSignature(rendered, budget.MaxSignatureChars);

                    if (budgetExhausted)
                    {
                        RecordBudgetExhausted(logType, signature);
                        return;
                    }

                    string forwarded = TruncateForForward(rendered, maxForwardChars);
                    long exactBytes = MeasureUtf8Bytes(forwarded);

                    if (!TryReserve(logType, signature, exactBytes))
                        return;

                    // Always pass via "{0}" so braces in pre-formatted messages (e.g. JSON) cannot trigger FormatException.
                    InnerHandler.LogFormat(logType, context, "{0}", forwarded);
                }
                finally
                {
                    reentryDepth--;
                }
            }

            public void LogException(Exception exception, UnityObject context)
            {
                if (reentryDepth > budget.MaxReentryDepth)
                {
                    RecordReentrantDrop(LogType.Exception);
                    return;
                }

                reentryDepth++;
                try
                {
                    bool budgetExhausted = IsGlobalBudgetExhausted(errorLike: true);
                    bool eligibleToNotify = IsSuppressedNotificationEligible();

                    if (budgetExhausted)
                    {
                        // Always run the zero-traversal fast path FIRST to check signature/overflow quota
                        // before doing any bounded inner-chain traversal (prevents storm allocations after cap).
                        ExceptionInspection fastInspected = InspectException(
                            exception,
                            budgetExhausted: true,
                            needTelemetryIdentity: false);
                        bool shouldNotify = RecordBudgetExhausted(
                            LogType.Exception,
                            fastInspected.Signature,
                            eligibleToNotify && fastInspected.HasRealStackTrace);
                        if (shouldNotify)
                        {
                            ExceptionInspection telemetryInspected = InspectException(
                                exception,
                                budgetExhausted: true,
                                needTelemetryIdentity: true);
                            if (telemetryInspected.HasRealStackTrace)
                                NotifySuppressedExceptionSafe(telemetryInspected);
                        }
                        return;
                    }

                    ExceptionInspection inspected = InspectException(
                        exception,
                        budgetExhausted: false,
                        needTelemetryIdentity: eligibleToNotify);
                    bool shouldConsiderNotify = eligibleToNotify && inspected.HasRealStackTrace;

                    if (!TryReserve(LogType.Exception, inspected.Signature, inspected.ForwardBytes, shouldConsiderNotify, out bool notifySuppressed))
                    {
                        if (notifySuppressed)
                            NotifySuppressedExceptionSafe(inspected);
                        return;
                    }

                    InnerHandler.LogException(inspected.ForwardException, context);
                }
                finally
                {
                    reentryDepth--;
                }
            }

            public Snapshot CaptureSnapshot(int topLimit = 20, bool active = true, bool installed = true)
            {
                topLimit = Math.Max(0, topLimit);
                List<SignatureSummary> all;
                int uniqueNormalCount;
                int uniqueErrorCount;
                long overflowCount;
                long warningOverflowCount;
                long errorOverflowCount;
                long droppedCount;
                long normalBytes;
                long errorBytes;
                long maxWarningObserved = 0;
                string topWarningSignature = string.Empty;
                TypeStats logStats, warningStats, errorStats, assertStats, exceptionStats;

                lock (sync)
                {
                    uniqueNormalCount = normalEntries.Count;
                    uniqueErrorCount = errorEntries.Count;
                    overflowCount = overflowObserved;
                    warningOverflowCount = overflowEntries[TypeIndex(LogType.Warning)].Observed;
                    errorOverflowCount = SaturatingAdd(
                        overflowEntries[TypeIndex(LogType.Error)].Observed,
                        SaturatingAdd(
                            overflowEntries[TypeIndex(LogType.Assert)].Observed,
                            overflowEntries[TypeIndex(LogType.Exception)].Observed));
                    droppedCount = reentrantDropped;
                    normalBytes = passedNormalBytes;
                    errorBytes = passedErrorBytes;
                    logStats = BuildTypeStats(LogType.Log);
                    warningStats = BuildTypeStats(LogType.Warning);
                    errorStats = BuildTypeStats(LogType.Error);
                    assertStats = BuildTypeStats(LogType.Assert);
                    exceptionStats = BuildTypeStats(LogType.Exception);

                    all = topLimit > 0
                        ? new List<SignatureSummary>(normalEntries.Count + errorEntries.Count + overflowEntries.Length)
                        : null;

                    foreach (var entry in normalEntries.Values)
                    {
                        if (entry.LogType == LogType.Warning && entry.Observed > maxWarningObserved)
                        {
                            maxWarningObserved = entry.Observed;
                            topWarningSignature = entry.Signature;
                        }
                        if (all != null)
                        {
                            all.Add(new SignatureSummary(
                                entry.LogType, entry.Signature, entry.Observed, entry.Passed, entry.Suppressed));
                        }
                    }

                    foreach (var entry in errorEntries.Values)
                    {
                        if (all != null)
                        {
                            all.Add(new SignatureSummary(
                                entry.LogType, entry.Signature, entry.Observed, entry.Passed, entry.Suppressed));
                        }
                    }

                    // Overflow buckets are exposed in TopSignatures and dedicated overflow counters,
                    // NEVER folded into MaxWarningSignatureObserved so distinct overflow warnings cannot
                    // impersonate a single repeated warning signature.
                    for (int i = 0; i < overflowEntries.Length; i++)
                    {
                        var overflow = overflowEntries[i];
                        if (overflow.Observed <= 0) continue;
                        if (all != null)
                        {
                            all.Add(new SignatureSummary(
                                overflow.LogType, overflow.Signature, overflow.Observed, overflow.Passed, overflow.Suppressed));
                        }
                    }
                }

                SignatureSummary[] top;
                if (all == null || all.Count == 0)
                {
                    top = Array.Empty<SignatureSummary>();
                }
                else
                {
                    all.Sort(CompareSummaryDescending);
                    int take = Math.Min(topLimit, all.Count);
                    top = new SignatureSummary[take];
                    for (int i = 0; i < take; i++)
                        top[i] = all[i];
                }

                return new Snapshot(
                    active: active,
                    installed: installed,
                    uniqueNormalSignatures: uniqueNormalCount,
                    maxTrackedNormalSignatures: budget.MaxTrackedSignatures,
                    uniqueErrorSignatures: uniqueErrorCount,
                    maxTrackedErrorSignatures: budget.MaxTrackedErrorSignatures,
                    overflowObserved: overflowCount,
                    warningOverflowObserved: warningOverflowCount,
                    errorOverflowObserved: errorOverflowCount,
                    reentrantDropped: droppedCount,
                    estimatedNormalBytesPassed: normalBytes,
                    estimatedErrorBytesPassed: errorBytes,
                    maxWarningSignatureObserved: maxWarningObserved,
                    topRepeatedWarningSignature: topWarningSignature,
                    log: logStats,
                    warning: warningStats,
                    error: errorStats,
                    assert: assertStats,
                    exception: exceptionStats,
                    topSignatures: top);
            }

            private TypeStats BuildTypeStats(LogType logType)
            {
                int idx = TypeIndex(logType);
                return new TypeStats(observedByType[idx], passedByType[idx], suppressedByType[idx]);
            }

            private static int CompareSummaryDescending(SignatureSummary a, SignatureSummary b)
            {
                int cmp = b.Suppressed.CompareTo(a.Suppressed);
                if (cmp != 0) return cmp;
                cmp = b.Observed.CompareTo(a.Observed);
                if (cmp != 0) return cmp;
                return string.Compare(a.Signature, b.Signature, StringComparison.Ordinal);
            }

            private bool IsGlobalBudgetExhausted(bool errorLike)
            {
                lock (sync)
                {
                    return errorLike
                        ? passedErrorCount >= budget.MaxPassedErrorCount ||
                          SaturatingAdd(passedErrorBytes, 32L) > budget.MaxPassedErrorBytes
                        : passedNormalCount >= budget.MaxPassedNormalCount ||
                          SaturatingAdd(passedNormalBytes, 32L) > budget.MaxPassedNormalBytes;
                }
            }

            private void NotifySuppressedExceptionSafe(ExceptionInspection inspected)
            {
                var callback = onSuppressedException;
                if (callback == null)
                    return;
                try
                {
                    callback(new SuppressedExceptionNotice(
                        inspected.TypeName,
                        inspected.Message,
                        inspected.StackTrace));
                }
                catch
                {
                    // Suppressed-exception telemetry must never throw out of ILogHandler.
                }
            }

            private bool IsSuppressedNotificationEligible()
            {
                if (onSuppressedException == null)
                    return false;
                var predicate = canNotifySuppressedException;
                if (predicate == null)
                    return true;
                try
                {
                    return predicate();
                }
                catch
                {
                    return false;
                }
            }

            private bool TryReserveSuppressedExceptionNotificationLocked(Entry entry, LogType logType, int idx, bool eligibleToNotify)
            {
                if (!eligibleToNotify || logType != LogType.Exception || onSuppressedException == null)
                    return false;
                int cap = ReferenceEquals(entry, overflowEntries[idx])
                    ? MaxSuppressedExceptionNotificationsForOverflow
                    : MaxSuppressedExceptionNotificationsPerSignature;
                if (entry.SuppressedExceptionNotified >= cap)
                    return false;
                entry.SuppressedExceptionNotified++;
                return true;
            }

            private bool RecordBudgetExhausted(LogType logType, string signature, bool eligibleToNotify = false)
            {
                int idx = TypeIndex(logType);
                bool errorLike = IsErrorLike(logType);
                var key = new SignatureKey(logType, signature);

                lock (sync)
                {
                    SaturatingIncrement(ref observedByType[idx]);
                    Entry entry = ResolveOrAllocateEntryLocked(key, logType, errorLike, idx);
                    SaturatingIncrement(ref entry.Observed);
                    SaturatingIncrement(ref entry.Suppressed);
                    SaturatingIncrement(ref suppressedByType[idx]);
                    return TryReserveSuppressedExceptionNotificationLocked(entry, logType, idx, eligibleToNotify);
                }
            }

            private void RecordReentrantDrop(LogType logType)
            {
                int idx = TypeIndex(logType);
                lock (sync)
                {
                    SaturatingIncrement(ref reentrantDropped);
                    SaturatingIncrement(ref observedByType[idx]);
                    SaturatingIncrement(ref suppressedByType[idx]);
                }
            }

            private Entry ResolveOrAllocateEntryLocked(SignatureKey key, LogType logType, bool errorLike, int typeIdx)
            {
                var table = errorLike ? errorEntries : normalEntries;
                int cap = errorLike ? budget.MaxTrackedErrorSignatures : budget.MaxTrackedSignatures;
                if (table.TryGetValue(key, out Entry entry))
                    return entry;

                if (table.Count < cap)
                {
                    entry = new Entry(logType, key.Signature);
                    table.Add(key, entry);
                    return entry;
                }

                SaturatingIncrement(ref overflowObserved);
                return overflowEntries[typeIdx];
            }

            private bool TryReserve(LogType logType, string signature, long exactBytes) =>
                TryReserve(logType, signature, exactBytes, eligibleToNotify: false, out _);

            private bool TryReserve(LogType logType, string signature, long exactBytes, bool eligibleToNotify, out bool notifySuppressedException)
            {
                int idx = TypeIndex(logType);
                bool errorLike = IsErrorLike(logType);
                var key = new SignatureKey(logType, signature);

                lock (sync)
                {
                    SaturatingIncrement(ref observedByType[idx]);
                    Entry entry = ResolveOrAllocateEntryLocked(key, logType, errorLike, idx);
                    SaturatingIncrement(ref entry.Observed);

                    bool withinSignatureCap = entry.Passed < budget.MaxPassedPerSignature;
                    bool withinGlobalBudget = errorLike
                        ? passedErrorCount < budget.MaxPassedErrorCount &&
                          SaturatingAdd(passedErrorBytes, exactBytes) <= budget.MaxPassedErrorBytes
                        : passedNormalCount < budget.MaxPassedNormalCount &&
                          SaturatingAdd(passedNormalBytes, exactBytes) <= budget.MaxPassedNormalBytes;

                    if (withinSignatureCap && withinGlobalBudget)
                    {
                        SaturatingIncrement(ref entry.Passed);
                        SaturatingIncrement(ref passedByType[idx]);
                        if (errorLike)
                        {
                            SaturatingIncrement(ref passedErrorCount);
                            passedErrorBytes = SaturatingAdd(passedErrorBytes, exactBytes);
                        }
                        else
                        {
                            SaturatingIncrement(ref passedNormalCount);
                            passedNormalBytes = SaturatingAdd(passedNormalBytes, exactBytes);
                        }
                        notifySuppressedException = false;
                        return true;
                    }

                    SaturatingIncrement(ref entry.Suppressed);
                    SaturatingIncrement(ref suppressedByType[idx]);
                    notifySuppressedException = TryReserveSuppressedExceptionNotificationLocked(entry, logType, idx, eligibleToNotify);
                    return false;
                }
            }

            public static string RenderMessageBounded(
                string format,
                object[] args,
                int maxOutputChars,
                bool allowArbitraryToString = true)
            {
                int limit = Math.Max(32, maxOutputChars);
                if (format == null)
                {
                    if (args == null || args.Length == 0)
                        return string.Empty;
                    return SafeToStringBounded(args[0], limit + 1, allowArbitraryToString);
                }

                if (args == null || args.Length == 0)
                    return format.Length <= limit + 1 ? format : SafePrefix(format, limit + 1);

                if (args.Length == 1 && string.Equals(format, "{0}", StringComparison.Ordinal))
                    return SafeToStringBounded(args[0], limit + 1, allowArbitraryToString);

                return FormatBounded(format, args, limit + 1, allowArbitraryToString);
            }

            private static string FormatBounded(string format, object[] args, int maxChars, bool allowArbitraryToString)
            {
                // Bounded composite formatter: prevents OOM from huge alignment specifiers (e.g. "{0,10000000}")
                // or repeated placeholder amplification ("{0}{0}{0}...") before truncation.
                int scanCap = Math.Min(format.Length, Math.Max(maxChars * 4, 4096));
                var sb = new StringBuilder(Math.Min(maxChars, Math.Min(format.Length + 32, 512)));
                int i = 0;

                while (i < scanCap && sb.Length < maxChars)
                {
                    char c = format[i];
                    if (c == '{')
                    {
                        if (i + 1 < scanCap && format[i + 1] == '{')
                        {
                            sb.Append('{');
                            i += 2;
                            continue;
                        }

                        int close = format.IndexOf('}', i + 1, Math.Min(scanCap - (i + 1), 128));
                        if (close < 0)
                            return SafePrefix(format, maxChars);

                        if (!TryParsePlaceholder(format, i + 1, close, out int argIndex, out int alignment, out string argFormat) ||
                            argIndex < 0 || argIndex >= args.Length)
                        {
                            return SafePrefix(format, maxChars);
                        }

                        int remaining = maxChars - sb.Length;
                        string formatted = SafeFormatArg(args[argIndex], argFormat, remaining, allowArbitraryToString);
                        int clampedAlign = Math.Clamp(alignment, -MaxFormatAlignmentWidth, MaxFormatAlignmentWidth);
                        int pad = Math.Abs(clampedAlign) - formatted.Length;

                        if (pad > 0 && clampedAlign > 0)
                            AppendSpacesBounded(sb, pad, maxChars);

                        AppendBounded(sb, formatted, maxChars);

                        if (pad > 0 && clampedAlign < 0)
                            AppendSpacesBounded(sb, pad, maxChars);

                        i = close + 1;
                    }
                    else if (c == '}')
                    {
                        if (i + 1 < scanCap && format[i + 1] == '}')
                        {
                            sb.Append('}');
                            i += 2;
                            continue;
                        }
                        return SafePrefix(format, maxChars);
                    }
                    else
                    {
                        sb.Append(c);
                        i++;
                    }
                }

                return sb.ToString();
            }

            private static bool TryParsePlaceholder(string format, int start, int end, out int index, out int alignment, out string argFormat)
            {
                index = -1;
                alignment = 0;
                argFormat = null;
                if (start >= end)
                    return false;

                int pos = start;
                long parsedIndex = 0;
                int digits = 0;
                while (pos < end && format[pos] >= '0' && format[pos] <= '9')
                {
                    parsedIndex = parsedIndex * 10 + (format[pos] - '0');
                    if (parsedIndex > 100000)
                        return false;
                    digits++;
                    pos++;
                }
                if (digits == 0)
                    return false;
                index = (int)parsedIndex;

                while (pos < end && format[pos] == ' ')
                    pos++;

                if (pos < end && format[pos] == ',')
                {
                    pos++;
                    while (pos < end && format[pos] == ' ')
                        pos++;
                    bool neg = false;
                    if (pos < end && format[pos] == '-')
                    {
                        neg = true;
                        pos++;
                    }
                    long parsedAlign = 0;
                    int alignDigits = 0;
                    while (pos < end && format[pos] >= '0' && format[pos] <= '9')
                    {
                        if (parsedAlign < MaxFormatAlignmentWidth + 1)
                            parsedAlign = parsedAlign * 10 + (format[pos] - '0');
                        alignDigits++;
                        pos++;
                    }
                    if (alignDigits == 0)
                        return false;
                    int boundedAlign = (int)Math.Min(parsedAlign, MaxFormatAlignmentWidth);
                    alignment = neg ? -boundedAlign : boundedAlign;
                    while (pos < end && format[pos] == ' ')
                        pos++;
                }

                if (pos < end && format[pos] == ':')
                {
                    argFormat = format.Substring(pos + 1, end - (pos + 1));
                    return true;
                }

                return pos == end;
            }

            private static bool IsSafePrimitiveOrValueType(object value)
            {
                return value is bool or byte or sbyte or short or ushort or int or uint or long or ulong
                    or float or double or decimal or char or Enum or Guid or DateTime or DateTimeOffset or TimeSpan;
            }

            private static string SafeFormatArg(object value, string argFormat, int maxChars, bool allowArbitraryToString)
            {
                if (value == null)
                    return string.Empty;
                if (value is string text)
                    return text.Length <= maxChars ? text : SafePrefix(text, maxChars);
                if (value is StringBuilder builder)
                {
                    int take = Math.Min(builder.Length, maxChars);
                    if (take <= 0) return string.Empty;
                    string slice = builder.ToString(0, take);
                    return SafePrefix(slice, maxChars);
                }

                bool safeScalar = IsSafePrimitiveOrValueType(value);
                if (!allowArbitraryToString && !safeScalar)
                {
                    string placeholder = "<" + (value.GetType().Name ?? "object") + ">";
                    return placeholder.Length <= maxChars ? placeholder : SafePrefix(placeholder, maxChars);
                }

                try
                {
                    string rendered = !string.IsNullOrEmpty(argFormat) && value is IFormattable formattable &&
                                      (safeScalar || allowArbitraryToString)
                        ? formattable.ToString(argFormat, CultureInfo.InvariantCulture)
                        : value.ToString();
                    if (string.IsNullOrEmpty(rendered))
                        return string.Empty;
                    return rendered.Length <= maxChars ? rendered : SafePrefix(rendered, maxChars);
                }
                catch
                {
                    string fallback = value.GetType().FullName ?? "object";
                    return fallback.Length <= maxChars ? fallback : SafePrefix(fallback, maxChars);
                }
            }

            private static string SafeToStringBounded(object value, int maxChars, bool allowArbitraryToString)
            {
                if (value == null)
                    return "null";
                if (value is string text)
                    return text.Length <= maxChars ? text : SafePrefix(text, maxChars);
                if (value is StringBuilder builder)
                {
                    int take = Math.Min(builder.Length, maxChars);
                    if (take <= 0) return string.Empty;
                    return SafePrefix(builder.ToString(0, take), maxChars);
                }
                if (!allowArbitraryToString && !IsSafePrimitiveOrValueType(value))
                {
                    string placeholder = "<" + (value.GetType().Name ?? "object") + ">";
                    return placeholder.Length <= maxChars ? placeholder : SafePrefix(placeholder, maxChars);
                }
                try
                {
                    string rendered = value.ToString() ?? string.Empty;
                    return rendered.Length <= maxChars ? rendered : SafePrefix(rendered, maxChars);
                }
                catch
                {
                    return value.GetType().FullName ?? "object";
                }
            }

            private static void AppendBounded(StringBuilder sb, string text, int maxChars)
            {
                int remaining = maxChars - sb.Length;
                if (remaining <= 0 || string.IsNullOrEmpty(text))
                    return;
                if (text.Length <= remaining)
                {
                    sb.Append(text);
                }
                else
                {
                    int take = remaining;
                    if (take > 0 && char.IsHighSurrogate(text[take - 1]))
                        take--;
                    if (take > 0)
                        sb.Append(text, 0, take);
                }
            }

            private static void AppendSpacesBounded(StringBuilder sb, int count, int maxChars)
            {
                int take = Math.Min(count, maxChars - sb.Length);
                if (take > 0)
                    sb.Append(' ', take);
            }

            public static string BuildFormatSignature(string rendered, int maxChars)
            {
                if (string.IsNullOrEmpty(rendered))
                    return "<empty>";

                string head = ExtractFirstLineHead(rendered, 240);
                head = GuidPattern.Replace(head, "<guid>");
                head = WindowsPathPattern.Replace(head, "<path>");
                head = UnixPathPattern.Replace(head, "<path>");
                head = HexTokenPattern.Replace(head, "<hex>");
                head = TimedMetricPattern.Replace(head, static m => "<num>" + m.Groups[1].Value);
                head = FloatPattern.Replace(head, "<num>");
                head = LargeNumberPattern.Replace(head, "<num>");
                head = WhitespacePattern.Replace(head, " ").Trim();

                if (head.Length == 0)
                    return "<empty>";
                return head.Length <= maxChars ? head : SafePrefix(head, maxChars);
            }

            private ExceptionInspection InspectException(
                Exception exception,
                bool budgetExhausted,
                bool needTelemetryIdentity = false)
            {
                if (exception == null)
                {
                    return new ExceptionInspection(
                        "Exception",
                        string.Empty,
                        string.Empty,
                        "Exception:<null>",
                        null,
                        64L,
                        hasRealStackTrace: false);
                }

                bool getterThrew = false;
                bool isAggregateRoot = exception is AggregateException;
                bool allTrustedStandard = IsTrustedStandardException(exception);
                string typeName = SafeGetExceptionTypeName(exception, ref getterThrew);
                // Avoid calling AggregateException.Message because it eagerly concatenates every InnerException.
                string rawMessage = isAggregateRoot
                    ? SafeGetAggregateRootHeader((AggregateException)exception, ref getterThrew)
                    : SafeGetExceptionMessage(exception, ref getterThrew);
                string rawStack = SafeGetExceptionStackTrace(exception, ref getterThrew);

                List<string> topFrames = ExtractSignificantStackFrames(rawStack, maxFrames: MaxSignatureStackFrames);

                string firstInnerType = string.Empty;
                string firstInnerSite = string.Empty;
                bool firstInnerHasStack = false;
                bool hasOuterStack = !string.IsNullOrWhiteSpace(rawStack);

                // Budget-exhausted zero-traversal fast path when no telemetry notification is eligible.
                // When telemetry IS eligible (main thread, callback active, session cap not hit), share the
                // exact bounded BFS and stack-shaping rules below so normal and budget-exhausted paths produce
                // bit-for-bit identical stackHash identity (including AggregateException, deeper inner chains,
                // and long 5-frame stacks) without allocating a BoundedLogException proxy.
                if (budgetExhausted && !needTelemetryIdentity)
                {
                    Exception firstInner = GetFirstChildException(exception, ref getterThrew);
                    if (firstInner != null)
                    {
                        firstInnerType = SafeGetExceptionTypeName(firstInner, ref getterThrew);
                        string iStack = SafeGetExceptionStackTrace(firstInner, ref getterThrew);
                        var innerFrames = ExtractSignificantStackFrames(iStack, maxFrames: 1);
                        if (innerFrames.Count > 0)
                        {
                            firstInnerSite = innerFrames[0];
                            firstInnerHasStack = true;
                        }
                        else
                        {
                            string iMsg = firstInner is AggregateException aggFirst
                                ? SafeGetAggregateRootHeader(aggFirst, ref getterThrew)
                                : SafeGetExceptionMessage(firstInner, ref getterThrew);
                            firstInnerSite = BuildFormatSignature(iMsg, 96);
                        }
                    }

                    string fastSignature = BuildExceptionSignature(
                        typeName,
                        rawMessage,
                        topFrames,
                        firstInnerType,
                        firstInnerSite,
                        budget.MaxSignatureChars);
                    return new ExceptionInspection(
                        typeName,
                        string.Empty,
                        string.Empty,
                        fastSignature,
                        exception,
                        0L,
                        hasRealStackTrace: hasOuterStack || firstInnerHasStack);
                }

                bool exceedsSingleCaps =
                    !allTrustedStandard ||
                    getterThrew ||
                    rawMessage.Length > budget.MaxSingleErrorChars ||
                    rawStack.Length > budget.MaxSingleExceptionStackChars;

                long totalRawUtf8Bytes = exceedsSingleCaps
                    ? budget.MaxSingleExceptionBytes + 1L
                    : 64L
                      + SafeUtf8ByteCount(typeName)
                      + SafeUtf8ByteCount(rawMessage)
                      + SafeUtf8ByteCount(rawStack);

                bool innerTruncated = false;
                StringBuilder innerSummary = null;
                int visitedNodes = 1; // root counts as 1
                var visited = new HashSet<Exception>(ExceptionReferenceComparer.Instance) { exception };
                var pendingChildren = new Queue<(Exception Ex, int Depth)>();
                EnqueueChildExceptions(exception, childDepth: 1, pendingChildren, visited, ref getterThrew, ref innerTruncated);

                while (pendingChildren.Count > 0)
                {
                    var (currentInner, depth) = pendingChildren.Dequeue();
                    if (currentInner == null)
                        continue;

                    if (depth > MaxInnerExceptionDepth || visitedNodes >= MaxTotalExceptionNodes)
                    {
                        innerTruncated = true;
                        exceedsSingleCaps = true;
                        break;
                    }
                    visitedNodes++;

                    if (!IsTrustedStandardException(currentInner))
                    {
                        allTrustedStandard = false;
                        exceedsSingleCaps = true;
                    }

                    string iType = SafeGetExceptionTypeName(currentInner, ref getterThrew);
                    string iMsg = currentInner is AggregateException aggChild
                        ? SafeGetAggregateRootHeader(aggChild, ref getterThrew)
                        : SafeGetExceptionMessage(currentInner, ref getterThrew);
                    string iStack = SafeGetExceptionStackTrace(currentInner, ref getterThrew);

                    if (!exceedsSingleCaps)
                    {
                        if (iMsg.Length > budget.MaxSingleErrorChars || iStack.Length > budget.MaxSingleExceptionStackChars)
                        {
                            exceedsSingleCaps = true;
                            totalRawUtf8Bytes = budget.MaxSingleExceptionBytes + 1L;
                        }
                        else
                        {
                            totalRawUtf8Bytes = SaturatingAdd(
                                totalRawUtf8Bytes,
                                32L + SafeUtf8ByteCount(iType) + SafeUtf8ByteCount(iMsg) + SafeUtf8ByteCount(iStack));
                        }
                    }

                    if (string.IsNullOrEmpty(firstInnerType))
                    {
                        firstInnerType = iType;
                        var innerFrames = ExtractSignificantStackFrames(iStack, maxFrames: 1);
                        firstInnerHasStack = innerFrames.Count > 0;
                        firstInnerSite = firstInnerHasStack ? innerFrames[0] : BuildFormatSignature(iMsg, 96);
                    }

                    innerSummary ??= new StringBuilder(128);
                    if (innerSummary.Length < 512)
                    {
                        innerSummary.Append(" ---> ").Append(iType);
                        if (!string.IsNullOrEmpty(iMsg))
                            innerSummary.Append(": ").Append(TruncateForForward(iMsg, 160));
                    }

                    EnqueueChildExceptions(currentInner, childDepth: depth + 1, pendingChildren, visited, ref getterThrew, ref innerTruncated);
                }

                string signature = BuildExceptionSignature(
                    typeName,
                    rawMessage,
                    topFrames,
                    firstInnerType,
                    firstInnerSite,
                    budget.MaxSignatureChars);

                exceedsSingleCaps =
                    exceedsSingleCaps ||
                    !allTrustedStandard ||
                    getterThrew ||
                    innerTruncated ||
                    totalRawUtf8Bytes > budget.MaxSingleExceptionBytes;

                if (!exceedsSingleCaps)
                {
                    return new ExceptionInspection(
                        typeName,
                        rawMessage,
                        rawStack,
                        signature,
                        exception,
                        budgetExhausted ? 0L : totalRawUtf8Bytes,
                        hasRealStackTrace: hasOuterStack);
                }

                // Construct a strictly bounded, frozen proxy exception so custom/mutating getters,
                // AggregateExceptions, deep inner chains, or huge payloads can never bypass limits or crash downstream.
                string boundedMsgBody = TruncateForForward(rawMessage, Math.Max(64, budget.MaxSingleErrorChars - 256));
                var msgBuilder = new StringBuilder(Math.Min(budget.MaxSingleErrorChars, typeName.Length + boundedMsgBody.Length + 256));
                msgBuilder.Append(typeName);
                if (boundedMsgBody.Length > 0)
                    msgBuilder.Append(": ").Append(boundedMsgBody);
                if (innerSummary != null && innerSummary.Length > 0)
                    msgBuilder.Append(innerSummary);
                if (innerTruncated)
                    msgBuilder.Append(" ---> ...[inner chain truncated]");
                if (getterThrew)
                    msgBuilder.Append(" [property-getter-error]");

                string boundedMessage = TruncateForForward(msgBuilder.ToString(), budget.MaxSingleErrorChars);

                // Bound the outer stack FIRST (never allocate a copy of a megabyte rawStack before slicing),
                // and prepend firstInnerSite at line 1 so downstream exception reporters' 5-line stackHash
                // always distinguishes different inner call sites even when the outer stack has >= 5 frames.
                string boundedStack;
                if (!string.IsNullOrEmpty(firstInnerSite))
                {
                    string innerHeader = $"Inner({SafePrefix(firstInnerType, 96)}): {SafePrefix(firstInnerSite, 160)}";
                    int outerCap = Math.Max(0, budget.MaxSingleExceptionStackChars - innerHeader.Length - 1);
                    if (string.IsNullOrEmpty(rawStack) || outerCap == 0)
                    {
                        boundedStack = TruncateForForward(innerHeader, budget.MaxSingleExceptionStackChars);
                    }
                    else
                    {
                        string boundedOuter = TruncateForForward(rawStack, outerCap);
                        boundedStack = innerHeader + "\n" + boundedOuter;
                    }
                }
                else
                {
                    boundedStack = TruncateForForward(rawStack, budget.MaxSingleExceptionStackChars);
                }

                // Strictly enforce MaxSingleExceptionBytes AFTER subtracting fixed framing and type overhead.
                long fixedOverhead = 64L + SafeUtf8ByteCount(nameof(BoundedLogException));
                long remainingBytes = Math.Max(0L, budget.MaxSingleExceptionBytes - fixedOverhead);
                long msgBytes = SafeUtf8ByteCount(boundedMessage);
                long stackBytes = SafeUtf8ByteCount(boundedStack);

                if (msgBytes + stackBytes > remainingBytes)
                {
                    int msgByteCap;
                    if (stackBytes == 0)
                    {
                        msgByteCap = (int)Math.Min(int.MaxValue, remainingBytes);
                    }
                    else
                    {
                        long half = remainingBytes / 2;
                        long desiredMsg = Math.Min(msgBytes, Math.Max(half, remainingBytes - stackBytes));
                        msgByteCap = (int)Math.Min(int.MaxValue, Math.Max(0L, desiredMsg));
                    }

                    boundedMessage = TruncateToUtf8Bytes(boundedMessage, msgByteCap);
                    long actualMsgBytes = SafeUtf8ByteCount(boundedMessage);
                    int stackByteCap = (int)Math.Min(int.MaxValue, Math.Max(0L, remainingBytes - actualMsgBytes));
                    boundedStack = TruncateToUtf8Bytes(boundedStack, stackByteCap);
                }

                bool hasRealProxyStack = hasOuterStack || firstInnerHasStack;
                if (budgetExhausted)
                {
                    return new ExceptionInspection(
                        typeName,
                        boundedMessage,
                        hasRealProxyStack ? boundedStack : string.Empty,
                        signature,
                        exception,
                        0L,
                        hasRealStackTrace: hasRealProxyStack);
                }

                long proxyBytes = fixedOverhead + SafeUtf8ByteCount(boundedMessage) + SafeUtf8ByteCount(boundedStack);
                var proxy = new BoundedLogException(typeName, boundedMessage, boundedStack);
                return new ExceptionInspection(
                    typeName,
                    boundedMessage,
                    boundedStack,
                    signature,
                    proxy,
                    proxyBytes,
                    hasRealStackTrace: hasRealProxyStack);
            }

            private static bool IsTrustedStandardException(Exception exception)
            {
                if (exception == null)
                    return true;
                try
                {
                    return TrustedStandardExceptionTypes.Contains(exception.GetType());
                }
                catch
                {
                    return false;
                }
            }

            internal static string SafeGetAggregateRootHeader(AggregateException agg, ref bool getterThrew)
            {
                try
                {
                    int count = agg.InnerExceptions?.Count ?? 0;
                    return $"One or more errors occurred ({count} inner)";
                }
                catch
                {
                    getterThrew = true;
                    return "One or more errors occurred";
                }
            }

            private static Exception GetFirstChildException(Exception exception, ref bool getterThrew)
            {
                if (exception is AggregateException agg)
                {
                    try
                    {
                        var list = agg.InnerExceptions;
                        if (list != null && list.Count > 0)
                            return list[0];
                    }
                    catch
                    {
                        getterThrew = true;
                    }
                    return null;
                }
                return SafeGetInnerException(exception, ref getterThrew);
            }

            internal static void EnqueueChildExceptions(
                Exception parent,
                int childDepth,
                Queue<(Exception Ex, int Depth)> queue,
                HashSet<Exception> visited,
                ref bool getterThrew,
                ref bool innerTruncated)
            {
                if (parent is AggregateException agg)
                {
                    try
                    {
                        var list = agg.InnerExceptions;
                        if (list == null || list.Count == 0)
                            return;
                        int take = Math.Min(list.Count, MaxAggregateBranches);
                        if (list.Count > MaxAggregateBranches)
                            innerTruncated = true;
                        for (int i = 0; i < take; i++)
                        {
                            var child = list[i];
                            if (child != null && visited.Add(child))
                                queue.Enqueue((child, childDepth));
                        }
                    }
                    catch
                    {
                        getterThrew = true;
                    }
                    return;
                }

                Exception inner = SafeGetInnerException(parent, ref getterThrew);
                if (inner != null && visited.Add(inner))
                    queue.Enqueue((inner, childDepth));
            }

            public static string BuildExceptionSignature(
                string typeName,
                string rawMessage,
                List<string> topFrames,
                string firstInnerType,
                string firstInnerSite,
                int maxChars)
            {
                string primarySite = topFrames != null && topFrames.Count > 0
                    ? topFrames[0]
                    : BuildFormatSignature(rawMessage, 96);

                // Canonical full key captures up to 3 business frames + inner type/site so exceptions
                // routed through a shared helper or long type name never collapse onto the same signature.
                var canonical = new StringBuilder(256);
                canonical.Append(typeName);
                if (!string.IsNullOrEmpty(firstInnerType))
                    canonical.Append(" -> ").Append(firstInnerType);
                if (topFrames != null && topFrames.Count > 0)
                {
                    for (int i = 0; i < topFrames.Count; i++)
                        canonical.Append(" | ").Append(topFrames[i]);
                }
                else if (!string.IsNullOrEmpty(primarySite))
                {
                    canonical.Append(" | ").Append(primarySite);
                }
                if (!string.IsNullOrEmpty(firstInnerSite))
                    canonical.Append(" || ").Append(firstInnerSite);

                string fullCanonical = canonical.ToString();
                string hash8 = ComputeShortHashHex(fullCanonical);

                string innerSuffix = !string.IsNullOrEmpty(firstInnerType) ? " -> " + firstInnerType : string.Empty;
                string display = string.IsNullOrEmpty(primarySite)
                    ? typeName + innerSuffix
                    : typeName + innerSuffix + " @ " + primarySite;

                bool needsHashDisambiguator =
                    display.Length > maxChars ||
                    (topFrames != null && topFrames.Count > 1) ||
                    !string.IsNullOrEmpty(firstInnerSite);

                if (!needsHashDisambiguator)
                    return display;

                string hashTag = " #" + hash8;
                int headCap = Math.Max(16, maxChars - hashTag.Length);
                string head = display.Length <= headCap ? display : SafePrefix(display, headCap);
                return head + hashTag;
            }

            internal static string SafeGetExceptionTypeName(Exception exception, ref bool getterThrew)
            {
                try
                {
                    var t = exception.GetType();
                    return t.FullName ?? t.Name ?? "Exception";
                }
                catch
                {
                    getterThrew = true;
                    return "Exception";
                }
            }

            internal static string SafeGetExceptionMessage(Exception exception, ref bool getterThrew)
            {
                try
                {
                    return exception.Message ?? string.Empty;
                }
                catch (Exception ex)
                {
                    getterThrew = true;
                    return $"<message getter threw {ex.GetType().Name}>";
                }
            }

            private static string SafeGetExceptionStackTrace(Exception exception, ref bool getterThrew)
            {
                try
                {
                    return exception.StackTrace ?? string.Empty;
                }
                catch
                {
                    getterThrew = true;
                    return string.Empty;
                }
            }

            private static Exception SafeGetInnerException(Exception exception, ref bool getterThrew)
            {
                try
                {
                    return exception.InnerException;
                }
                catch
                {
                    getterThrew = true;
                    return null;
                }
            }

            // Align 5-frame extraction with downstream exception analytics reporters.NormalizeStack:
            // keep BCL/collection/helper frames in the 5-frame signature window (skipping only Unity's
            // own Debug/Logger wrapper frames) so Guard never collapses two stacks that Reporter distinguishes.
            internal static List<string> ExtractSignificantStackFrames(string stackTrace, int maxFrames)
            {
                var frames = new List<string>(maxFrames);
                if (string.IsNullOrEmpty(stackTrace))
                    return frames;

                string fallback = string.Empty;
                int scanLimit = Math.Min(stackTrace.Length, MaxStackScanChars);
                int start = 0;
                int linesScanned = 0;

                while (start < scanLimit && linesScanned < MaxStackScanLines && frames.Count < maxFrames)
                {
                    int end = stackTrace.IndexOf('\n', start, scanLimit - start);
                    if (end < 0) end = scanLimit;
                    string line = stackTrace.Substring(start, end - start).Trim();
                    start = end + 1;
                    linesScanned++;
                    if (line.Length == 0) continue;

                    if (line.StartsWith("at ", StringComparison.Ordinal))
                        line = line.Substring(3).TrimStart();

                    // Strip IL2CPP/Mono offset suffix (" [0x00000] in <...>:0" or " (at ...)")
                    int bracket = line.IndexOf(" [0x", StringComparison.Ordinal);
                    if (bracket > 0) line = line.Substring(0, bracket);
                    int inIndex = line.IndexOf(" in <", StringComparison.Ordinal);
                    if (inIndex > 0) line = line.Substring(0, inIndex);
                    int atFile = line.IndexOf(" (at ", StringComparison.Ordinal);
                    if (atFile > 0) line = line.Substring(0, atFile);

                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (fallback.Length == 0) fallback = line;

                    if (!IsLoggerWrapperFrame(line))
                        frames.Add(line);
                }

                if (frames.Count == 0 && fallback.Length > 0)
                    frames.Add(fallback);

                return frames;
            }

            private static bool IsLoggerWrapperFrame(string frame)
            {
                return frame.StartsWith("UnityEngine.Debug", StringComparison.Ordinal) ||
                       frame.StartsWith("UnityEngine.Logger", StringComparison.Ordinal) ||
                       frame.StartsWith("UnityEngine.DebugLogHandler", StringComparison.Ordinal);
            }

            private static string ComputeShortHashHex(string text)
            {
                unchecked
                {
                    uint hash = 2166136261u;
                    if (text != null)
                    {
                        for (int i = 0; i < text.Length; i++)
                        {
                            char c = text[i];
                            hash ^= (byte)(c & 0xFF);
                            hash *= 16777619u;
                            hash ^= (byte)(c >> 8);
                            hash *= 16777619u;
                        }
                    }
                    return hash.ToString("x8", CultureInfo.InvariantCulture);
                }
            }

            private static string ExtractFirstLineHead(string text, int maxChars)
            {
                int limit = Math.Min(text.Length, maxChars);
                for (int i = 0; i < limit; i++)
                {
                    char c = text[i];
                    if (c == '\r' || c == '\n')
                        return text.Substring(0, i);
                }
                return text.Length <= maxChars ? text : SafePrefix(text, maxChars);
            }

            private static string SafePrefix(string text, int maxChars)
            {
                if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
                    return text ?? string.Empty;
                int cut = maxChars;
                if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
                    cut--;
                return text.Substring(0, cut);
            }

            public static string TruncateForForward(string text, int maxChars)
            {
                if (maxChars <= 0 || string.IsNullOrEmpty(text))
                    return string.Empty;
                if (text.Length <= maxChars)
                    return text;
                if (maxChars <= TruncatedSuffix.Length)
                    return SafePrefix(text, maxChars);
                return SafePrefix(text, maxChars - TruncatedSuffix.Length) + TruncatedSuffix;
            }

            private static string TruncateToUtf8Bytes(string text, int maxBytes)
            {
                if (maxBytes <= 0 || string.IsNullOrEmpty(text))
                    return string.Empty;
                if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
                    return text;

                int suffixBytes = Encoding.UTF8.GetByteCount(TruncatedSuffix);
                bool appendSuffix = maxBytes > suffixBytes;
                int targetBytes = appendSuffix ? maxBytes - suffixBytes : maxBytes;
                int lo = 0;
                int hi = Math.Min(text.Length, targetBytes);
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    int probe = mid;
                    if (probe > 0 && char.IsHighSurrogate(text[probe - 1]))
                        probe--;
                    int bytes = Encoding.UTF8.GetByteCount(text.AsSpan(0, probe));
                    if (bytes <= targetBytes)
                        lo = mid;
                    else
                        hi = mid - 1;
                }
                string prefix = SafePrefix(text, lo);
                return appendSuffix ? prefix + TruncatedSuffix : prefix;
            }

            private static long SafeUtf8ByteCount(string text)
            {
                return string.IsNullOrEmpty(text) ? 0L : Encoding.UTF8.GetByteCount(text);
            }

            private static long MeasureUtf8Bytes(string text)
            {
                // Exact UTF-8 byte count (zero allocation) plus fixed line framing overhead.
                return 32L + SafeUtf8ByteCount(text);
            }

            private static bool IsErrorLike(LogType logType) =>
                logType == LogType.Error || logType == LogType.Assert || logType == LogType.Exception;

            private static int TypeIndex(LogType logType)
            {
                int index = (int)logType;
                return index >= 0 && index < 5 ? index : (int)LogType.Log;
            }
        }
    }
}
