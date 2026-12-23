using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ZGS.Analytics
{
    public enum CrashSentinelProcessLiveness
    {
        ConfirmedExited,
        Live,
        Unknown
    }

    public readonly struct CrashSentinelBuildInfo
    {
        public string AppVersion { get; }
        public string BuildRevision { get; }
        public string BuildTimeUtc { get; }
        public string Platform { get; }
        public string GraphicsApi { get; }

        public CrashSentinelBuildInfo(
            string appVersion,
            string buildRevision = "unknown",
            string buildTimeUtc = "unknown",
            string platform = "unknown",
            string graphicsApi = "unknown")
        {
            AppVersion = appVersion ?? "unknown";
            BuildRevision = buildRevision ?? "unknown";
            BuildTimeUtc = buildTimeUtc ?? "unknown";
            Platform = platform ?? "unknown";
            GraphicsApi = graphicsApi ?? "unknown";
        }
    }

    /// <summary>
    /// Bounded, JsonUtility-serializable scalar field persisted with a crash sentinel
    /// and emitted as a top-level property on the resulting crash event.
    /// </summary>
    [Serializable]
    public struct CrashSentinelCustomField
    {
        public const string TypeString = "string";
        public const string TypeBool = "bool";
        public const string TypeInt = "int";
        public const string TypeLong = "long";

        public string key;
        public string type;
        public string stringValue;
        public bool boolValue;
        public long longValue;

        public static CrashSentinelCustomField String(string key, string value) => new()
        {
            key = key ?? string.Empty,
            type = TypeString,
            stringValue = value ?? string.Empty
        };

        public static CrashSentinelCustomField Bool(string key, bool value) => new()
        {
            key = key ?? string.Empty,
            type = TypeBool,
            boolValue = value
        };

        public static CrashSentinelCustomField Int(string key, int value) => new()
        {
            key = key ?? string.Empty,
            type = TypeInt,
            longValue = value
        };

        public static CrashSentinelCustomField Long(string key, long value) => new()
        {
            key = key ?? string.Empty,
            type = TypeLong,
            longValue = value
        };
    }

    /// <summary>
    /// Project-supplied runtime context snapshot recorded on the active crash sentinel.
    /// </summary>
    public sealed class CrashSentinelContext
    {
        public string Scene;
        public string Phase;
        public IReadOnlyList<CrashSentinelCustomField> CustomFields;

        public CrashSentinelContext()
        {
        }

        public CrashSentinelContext(
            string scene,
            string phase = null,
            IReadOnlyList<CrashSentinelCustomField> customFields = null)
        {
            Scene = scene;
            Phase = phase;
            CustomFields = customFields;
        }
    }

    /// <summary>
    /// Optional project configuration for <see cref="CrashSentinel"/>.
    /// Games that do not call <see cref="CrashSentinel.Configure"/> still receive full
    /// zero-code crash detection, Windows native attribution, and feedback phase tracking.
    /// </summary>
    public sealed class CrashSentinelOptions
    {
        public const string DefaultEventIdPrefix = "zgs.crash.";
        public const string DefaultDiagnosticsSubDirectory = "Diagnostics";
        public const int DefaultNativeCrashMaxAgeDays = 14;
        public const int DefaultHeartbeatSeconds = 45;

        public string EventIdPrefix = DefaultEventIdPrefix;
        public string DiagnosticsSubDirectory = DefaultDiagnosticsSubDirectory;
        public int NativeCrashMaxAgeDays = DefaultNativeCrashMaxAgeDays;
        public int HeartbeatSeconds = DefaultHeartbeatSeconds;
        public bool AutoInitialize = true;
        public bool SpawnRunner = true;
        public Func<bool> ShouldSkipStartup;
        public Func<CrashSentinelBuildInfo> BuildInfoProvider;
        public Func<CrashSentinelContext> ContextProvider;
        public Func<string> NativeCrashRootProvider;
        public Func<string, string> PhaseNormalizer;
        public Func<string, bool> AdditionalAllowlistedModulePredicate;
    }

    public readonly struct CrashSentinelMinidumpSummary
    {
        public bool Parsed { get; }
        public string ParseStatus { get; }
        public string Architecture { get; }
        public string ExceptionCode { get; }
        public string CrashReason { get; }
        public string AccessKind { get; }
        public string ModuleName { get; }
        public string ModuleOrigin { get; }
        public string ModuleHash { get; }
        public string ModuleVersion { get; }
        public string ModuleRva { get; }

        public CrashSentinelMinidumpSummary(
            bool parsed,
            string parseStatus,
            string architecture,
            string exceptionCode,
            string crashReason,
            string accessKind,
            string moduleName,
            string moduleOrigin,
            string moduleHash,
            string moduleVersion,
            string moduleRva)
        {
            Parsed = parsed;
            ParseStatus = parseStatus ?? "unknown";
            Architecture = architecture ?? "unknown";
            ExceptionCode = exceptionCode ?? "unknown";
            CrashReason = crashReason ?? "unknown";
            AccessKind = accessKind ?? string.Empty;
            ModuleName = moduleName ?? "unknown";
            ModuleOrigin = moduleOrigin ?? "unknown";
            ModuleHash = moduleHash ?? string.Empty;
            ModuleVersion = moduleVersion ?? string.Empty;
            ModuleRva = moduleRva ?? string.Empty;
        }

        internal static CrashSentinelMinidumpSummary CreateFailure(
            string parseStatus,
            string architecture = "unknown") =>
            new(
                parsed: false,
                parseStatus: parseStatus,
                architecture: architecture,
                exceptionCode: "unknown",
                crashReason: "unknown",
                accessKind: string.Empty,
                moduleName: "unknown",
                moduleOrigin: "unknown",
                moduleHash: string.Empty,
                moduleVersion: string.Empty,
                moduleRva: string.Empty);
    }

    public readonly struct CrashSentinelNativeSummary
    {
        public bool Found { get; }
        public string FolderName { get; }
        public DateTime LastWriteUtc { get; }
        public bool HasDump { get; }
        public bool HasErrorLog { get; }
        public string ExceptionCode { get; }
        public string ModuleName { get; }
        public string ModuleOrigin { get; }
        public string ModuleHash { get; }
        public string CrashReason { get; }
        public string SummarySource { get; }
        public string ParseStatus { get; }
        public string AccessKind { get; }
        public string ModuleVersion { get; }
        public string ModuleRva { get; }

        public CrashSentinelNativeSummary(
            bool found,
            string folderName,
            DateTime lastWriteUtc,
            bool hasDump,
            bool hasErrorLog,
            string exceptionCode,
            string moduleName,
            string moduleOrigin = "unknown",
            string moduleHash = "",
            string crashReason = "unknown",
            string summarySource = "none",
            string parseStatus = "unavailable",
            string accessKind = "",
            string moduleVersion = "",
            string moduleRva = "")
        {
            Found = found;
            FolderName = folderName ?? string.Empty;
            LastWriteUtc = lastWriteUtc;
            HasDump = hasDump;
            HasErrorLog = hasErrorLog;
            ExceptionCode = exceptionCode ?? "unknown";
            ModuleName = moduleName ?? "unknown";
            ModuleOrigin = moduleOrigin ?? "unknown";
            ModuleHash = moduleHash ?? string.Empty;
            CrashReason = crashReason ?? "unknown";
            SummarySource = summarySource ?? "none";
            ParseStatus = parseStatus ?? "unavailable";
            AccessKind = accessKind ?? string.Empty;
            ModuleVersion = moduleVersion ?? string.Empty;
            ModuleRva = moduleRva ?? string.Empty;
        }
    }

    public static class CrashSentinelSanitizer
    {
        private static readonly Regex QueryStringRegex = new(
            @"\?[^\s""'<>]+",
            RegexOptions.Compiled);
        private static readonly Regex EventIdPrefixRegex = new(
            @"\A[a-z0-9][a-z0-9_.\-]{0,23}\.\z",
            RegexOptions.Compiled);
        private static readonly Regex CustomFieldKeyRegex = new(
            @"\A[a-z][a-z0-9_]{0,47}\z",
            RegexOptions.Compiled);
        private static readonly HashSet<string> DefaultPhaseTokens = new(StringComparer.Ordinal)
        {
            "startup", "gameplay", "wait", "ui", "loading",
            "room-enter", "room-transition", "feedback-submit", "save-load", "unknown"
        };

        public static string NormalizeEventIdPrefix(string prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix))
                return CrashSentinelOptions.DefaultEventIdPrefix;
            string trimmed = prefix.Trim();
            return EventIdPrefixRegex.IsMatch(trimmed)
                ? trimmed
                : CrashSentinelOptions.DefaultEventIdPrefix;
        }

        public static bool IsValidCustomFieldKey(string key) =>
            !string.IsNullOrEmpty(key) && CustomFieldKeyRegex.IsMatch(key);

        /// <summary>
        /// Validates an identifier-like field (scene, session, room, version, fingerprint) by
        /// rejecting paths and placeholders and allowing only safe non-path token characters.
        /// </summary>
        public static string SanitizeIdentifier(string value, int maxLength, string fallback = "unknown")
        {
            if (string.IsNullOrWhiteSpace(value) || maxLength <= 0)
                return fallback;

            string redacted = QueryStringRegex.Replace(value, "?<redacted>");
            if (string.IsNullOrWhiteSpace(redacted) ||
                redacted.Contains("<path>", StringComparison.Ordinal) ||
                redacted.Contains("<user>", StringComparison.Ordinal) ||
                redacted.IndexOf('\\') >= 0 ||
                redacted.IndexOf('/') >= 0)
            {
                return fallback;
            }

            return SanitizeToken(redacted, maxLength, fallback);
        }

        public static string SanitizeToken(string value, int maxLength, string fallback = "unknown")
        {
            if (string.IsNullOrWhiteSpace(value) || maxLength <= 0)
                return fallback;

            var builder = new StringBuilder(Math.Min(value.Length, maxLength));
            bool lastSeparator = false;
            foreach (char c in value)
            {
                bool allowed = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c is '.' or '_' or '-' or ':';
                if (allowed)
                {
                    builder.Append(c);
                    lastSeparator = false;
                }
                else if (!lastSeparator && builder.Length > 0)
                {
                    builder.Append('_');
                    lastSeparator = true;
                }

                if (builder.Length >= maxLength)
                    break;
            }

            string result = builder.ToString().Trim('_', '.');
            return string.IsNullOrEmpty(result) ? fallback : result;
        }

        public static string NormalizePhase(string rawPhase, Func<string, string> customNormalizer = null)
        {
            if (string.IsNullOrWhiteSpace(rawPhase))
                return "unknown";

            string trimmed = rawPhase.Trim();
            if (DefaultPhaseTokens.Contains(trimmed))
                return trimmed;

            if (customNormalizer != null)
            {
                try
                {
                    string custom = customNormalizer(trimmed);
                    if (!string.IsNullOrWhiteSpace(custom))
                    {
                        string sanitized = SanitizeIdentifier(custom, 64, "unknown");
                        if (!string.IsNullOrEmpty(sanitized))
                            return sanitized;
                    }
                }
                catch
                {
                    // Custom phase normalizer must never throw.
                }
            }

            return "unknown";
        }

        public static bool HasUnsafePath(string path, string trustedRoot)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(trustedRoot))
                return true;

            try
            {
                StringComparison comparison = Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                string root = Path.GetFullPath(trustedRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string current = Path.GetFullPath(path)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!current.StartsWith(root + Path.DirectorySeparatorChar, comparison))
                    return true;

                while (!string.Equals(
                           current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                           root,
                           comparison))
                {
                    try
                    {
                        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                            return true;
                    }
                    catch (FileNotFoundException)
                    {
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }

                    current = Path.GetDirectoryName(current);
                    if (current == null)
                        return true;
                }

                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}
