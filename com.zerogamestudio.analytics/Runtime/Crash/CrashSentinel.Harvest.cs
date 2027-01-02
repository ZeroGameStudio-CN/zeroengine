using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZGS.Analytics
{
    public static partial class CrashSentinel
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
        private static readonly Regex GenericCrashEventIdRegex = new(
            @"\A([a-z0-9][a-z0-9_.\-]{0,23}\.)([0-9a-f]{32})\z",
            RegexOptions.Compiled);
        private static readonly HashSet<string> ReservedCrashProperties = new(StringComparer.Ordinal)
        {
            "schema_version",
            "crash_kind",
            "previous_session_id",
            "previous_app_version",
            "previous_build_revision",
            "previous_build_time",
            "previous_graphics_api",
            "previous_scene",
            "previous_phase",
            "previous_duration_seconds",
            "native_crash_has_dump",
            "native_crash_has_error_log",
            "native_crash_attribution",
            "native_crash_utc",
            "native_crash_code",
            "native_crash_module",
            "native_crash_module_origin",
            "native_crash_module_hash",
            "native_crash_reason",
            "native_crash_summary_source",
            "native_crash_parse_status",
            "native_crash_access_kind",
            "native_crash_module_version",
            "native_crash_module_rva"
        };

        private enum FileReadStatus
        {
            Ok,
            IoError,
            Corrupt
        }

        [Serializable]
        internal sealed class SessionSentinelRecord
        {
            public int schema = 1;
            public string sessionId;
            public bool cleanShutdown;
            public bool isBackgrounded;
            public long backgroundedAtUtcMs;
            public long startedAtUtcMs;
            public long lastUpdatedUtcMs;
            public string appVersion;
            public string buildRevision;
            public string buildTimeUtc;
            public string platform;
            public string graphicsApi;
            public string lastScene;
            public string lastPhase;
            public int pid;
            public long processStartFileTimeUtc;
            public bool baselineComplete;
            public string baselineRootHash;
            public string[] baselineCrashDirs;
            public CrashSentinelCustomField[] customFields;
        }

        [Serializable]
        internal sealed class PendingCrashRecord
        {
            public int schema = 1;
            public string eventId;
            public long occurredAtUtcMs;
            public string crashKind;
            public string previousSessionId;
            public long previousStartedAtUtcMs;
            public string previousAppVersion;
            public string previousBuildRevision;
            public string previousBuildTime;
            public string previousGraphicsApi;
            public string previousScene;
            public string previousPhase;
            public long previousDurationSeconds;
            public bool nativeCrashHasDump;
            public bool nativeCrashHasErrorLog;
            public string nativeCrashUtc;
            public string nativeCrashCode;
            public string nativeCrashModule;
            public string nativeCrashModuleOrigin;
            public string nativeCrashModuleHash;
            public string nativeCrashReason;
            public string nativeCrashSummarySource;
            public string nativeCrashParseStatus;
            public string nativeCrashAccessKind;
            public string nativeCrashModuleVersion;
            public string nativeCrashModuleRva;
            public CrashSentinelCustomField[] customFields;
        }

        private readonly struct ExitedSentinelCandidate
        {
            public readonly string FilePath;
            public readonly SessionSentinelRecord Record;
            public readonly long ReferenceUtcMs;
            public readonly string EventId;

            public ExitedSentinelCandidate(
                string filePath,
                SessionSentinelRecord record,
                long referenceUtcMs,
                string eventId)
            {
                FilePath = filePath;
                Record = record;
                ReferenceUtcMs = referenceUtcMs;
                EventId = eventId;
            }
        }

        public static string BuildDeterministicCrashEventId(
            string previousSessionId,
            long startedAtUtcMs,
            string eventIdPrefix = null)
        {
            string prefix = CrashSentinelSanitizer.NormalizeEventIdPrefix(
                eventIdPrefix ?? ActiveOptions.EventIdPrefix);
            string seed = (previousSessionId ?? string.Empty) + "|" + startedAtUtcMs.ToString(CultureInfo.InvariantCulture);
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(seed));
            var hex = new StringBuilder(32);
            for (int i = 0; i < 16; i++)
                hex.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));
            return prefix + hex;
        }

        private static void HarvestPreviousSentinelsToPending(
            string sentinelsDir,
            string pendingDir,
            string ledgerPath,
            string ownSentinelPath,
            string nativeCrashRoot,
            DateTime nowUtc,
            long nowUtcMs,
            int currentPid,
            long currentStartFileTimeUtc,
            Func<int, long, int, long, CrashSentinelProcessLiveness> livenessProbe)
        {
            if (string.IsNullOrEmpty(sentinelsDir) || !Directory.Exists(sentinelsDir))
                return;
            if (HasReparseAncestorForPath(sentinelsDir))
                return;

            bool nativeCorrelationSupported = !string.IsNullOrWhiteSpace(nativeCrashRoot);
            var exitedCandidates = new List<ExitedSentinelCandidate>();
            bool anyUncertainContender = false;
            int scanned = 0;

            try
            {
                foreach (string file in Directory.EnumerateFiles(sentinelsDir, SentinelPrefix + "*" + SentinelSuffix))
                {
                    if (scanned >= MaxSentinelFilesToScan)
                    {
                        anyUncertainContender = true;
                        break;
                    }
                    scanned++;

                    if (string.Equals(file, ownSentinelPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    FileReadStatus readStatus = TryReadSentinel(file, nowUtcMs, out SessionSentinelRecord previous);
                    if (readStatus == FileReadStatus.IoError)
                    {
                        anyUncertainContender = true;
                        continue;
                    }

                    if (readStatus == FileReadStatus.Corrupt || previous == null)
                    {
                        TryDeleteFileQuietly(file);
                        continue;
                    }

                    if (previous.cleanShutdown)
                    {
                        TryDeleteFileQuietly(file);
                        continue;
                    }

                    CrashSentinelProcessLiveness liveness = livenessProbe(
                        previous.pid, previous.processStartFileTimeUtc, currentPid, currentStartFileTimeUtc);
                    if (liveness != CrashSentinelProcessLiveness.ConfirmedExited)
                    {
                        anyUncertainContender = true;
                        TryPruneAncientOrphanSentinel(file, previous, liveness, nowUtcMs);
                        continue;
                    }

                    // Re-read after confirming process exit to close the TOCTOU window where
                    // a sibling wrote cleanShutdown=true and deleted its sentinel during the probe.
                    FileReadStatus recheckStatus = TryReadSentinel(file, nowUtcMs, out SessionSentinelRecord confirmed);
                    if (recheckStatus != FileReadStatus.Ok || confirmed == null)
                    {
                        if (recheckStatus == FileReadStatus.IoError && File.Exists(file))
                            anyUncertainContender = true;
                        continue;
                    }

                    if (ShouldRetireSentinelWithoutCrash(confirmed, nativeCorrelationSupported))
                    {
                        TryDeleteFileQuietly(file);
                        continue;
                    }

                    if (!string.Equals(confirmed.sessionId, previous.sessionId, StringComparison.Ordinal) ||
                        confirmed.pid != previous.pid ||
                        confirmed.processStartFileTimeUtc != previous.processStartFileTimeUtc ||
                        confirmed.startedAtUtcMs != previous.startedAtUtcMs)
                    {
                        anyUncertainContender = true;
                        continue;
                    }

                    long referenceMs = ResolveReferenceUtcMs(confirmed, nowUtcMs);
                    string safeSessionId = CrashSentinelSanitizer.SanitizeIdentifier(confirmed.sessionId, 64, "unknown");
                    string eventId = BuildDeterministicCrashEventId(safeSessionId, confirmed.startedAtUtcMs);
                    exitedCandidates.Add(new ExitedSentinelCandidate(file, confirmed, referenceMs, eventId));
                }
            }
            catch
            {
                return;
            }

            if (exitedCandidates.Count == 0)
                return;

            exitedCandidates.Sort((left, right) =>
            {
                int cmp = right.ReferenceUtcMs.CompareTo(left.ReferenceUtcMs);
                return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(left.FilePath, right.FilePath);
            });

            bool currentNativeComplete = false;
            List<DirectoryInfo> currentNativeDirs = nativeCorrelationSupported
                ? EnumerateCandidateCrashDirectories(nativeCrashRoot, out currentNativeComplete)
                : new List<DirectoryInfo>();
            string currentRootHash = nativeCorrelationSupported ? ComputeLocalRootHash(nativeCrashRoot) : string.Empty;
            Dictionary<int, CrashSentinelNativeSummary> nativeByCandidate = ResolveUnambiguousNativeCrashes(
                exitedCandidates,
                anyUncertainContender,
                nativeCorrelationSupported,
                ledgerPath,
                currentNativeDirs,
                currentNativeComplete,
                currentRootHash,
                nowUtc,
                nowUtcMs,
                out bool deferRetiringContenders);

            if (deferRetiringContenders)
                return;

            long minValidAgeMs = nowUtcMs - (long)TimeSpan.FromDays(GetNativeCrashMaxAgeDays()).TotalMilliseconds;
            int pendingCount = CountPendingCrashFiles(pendingDir);
            int harvested = 0;

            for (int i = 0; i < exitedCandidates.Count && harvested < MaxEmissionsPerStartup; i++)
            {
                ExitedSentinelCandidate candidate = exitedCandidates[i];
                nativeByCandidate.TryGetValue(i, out CrashSentinelNativeSummary nativeCrash);
                if (TryHarvestExitedCandidate(candidate, nativeCrash, pendingDir, nowUtcMs, minValidAgeMs, ref pendingCount, out bool reachedPendingCap))
                    harvested++;
                else if (reachedPendingCap)
                    break;
            }
        }

        private static bool ShouldRetireSentinelWithoutCrash(SessionSentinelRecord record, bool nativeCorrelationSupported)
        {
            return record.cleanShutdown || (record.isBackgrounded && !nativeCorrelationSupported);
        }

        private static bool TryHarvestExitedCandidate(
            ExitedSentinelCandidate candidate,
            CrashSentinelNativeSummary nativeCrash,
            string pendingDir,
            long nowUtcMs,
            long minValidAgeMs,
            ref int pendingCount,
            out bool reachedPendingCap)
        {
            reachedPendingCap = false;
            if (candidate.Record.isBackgrounded && !nativeCrash.Found)
            {
                TryDeleteFileQuietly(candidate.FilePath);
                return false;
            }

            PendingCrashRecord crashItem = BuildPendingCrashRecord(candidate.Record, candidate.EventId, nativeCrash, nowUtcMs);
            string pendingPath = GetPendingCrashPath(pendingDir, crashItem.eventId);
            if (string.IsNullOrEmpty(pendingPath))
                return false;

            bool alreadyPending = File.Exists(pendingPath);
            if (alreadyPending)
            {
                FileReadStatus existingStatus = TryReadPendingCrash(
                    pendingPath, nowUtcMs, minValidAgeMs, out PendingCrashRecord existingItem);
                if (existingStatus == FileReadStatus.Ok &&
                    existingItem != null &&
                    string.Equals(existingItem.eventId, crashItem.eventId, StringComparison.Ordinal))
                {
                    TryDeleteFileQuietly(candidate.FilePath);
                    return true;
                }

                if (existingStatus == FileReadStatus.IoError)
                    return false;
            }
            else if (pendingCount >= MaxPendingCrashFiles)
            {
                reachedPendingCap = true;
                return false;
            }

            if (!TryWriteJsonAtomically(pendingPath, crashItem))
                return false;

            TryDeleteFileQuietly(candidate.FilePath);
            if (!alreadyPending)
                pendingCount++;
            return true;
        }

        private static bool DeliverPendingCrashes(string pendingDir, long nowUtcMs)
        {
            if (string.IsNullOrEmpty(pendingDir) || !Directory.Exists(pendingDir))
                return false;
            if (HasReparseAncestorForPath(pendingDir))
                return false;

            long minValidAgeMs = nowUtcMs - (long)TimeSpan.FromDays(GetNativeCrashMaxAgeDays()).TotalMilliseconds;
            var pendingList = new List<(string filePath, PendingCrashRecord item)>();
            int scanned = 0;

            try
            {
                foreach (string file in Directory.EnumerateFiles(pendingDir, PendingCrashPrefix + "*" + PendingCrashSuffix))
                {
                    if (scanned++ >= MaxPendingFilesToScan)
                        break;

                    FileReadStatus status = TryReadPendingCrash(file, nowUtcMs, minValidAgeMs, out PendingCrashRecord item);
                    if (status == FileReadStatus.IoError)
                        continue;

                    if (status == FileReadStatus.Corrupt || item == null)
                    {
                        TryDeleteFileQuietly(file);
                        continue;
                    }

                    pendingList.Add((file, item));
                }
            }
            catch
            {
                return false;
            }

            if (pendingList.Count == 0)
                return false;

            pendingList.Sort((left, right) =>
            {
                int cmp = right.item.occurredAtUtcMs.CompareTo(left.item.occurredAtUtcMs);
                return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(left.filePath, right.filePath);
            });

            bool anyAccepted = false;
            int attempted = 0;
            foreach ((string filePath, PendingCrashRecord item) in pendingList)
            {
                if (sessionCrashEmissions >= MaxEmissionsPerStartup || attempted++ >= MaxEmissionsPerStartup)
                    break;

                if (TryEmitPendingCrash(item))
                {
                    sessionCrashEmissions++;
                    anyAccepted = true;
                    TryDeleteFileQuietly(filePath);
                    try { AnalyticsService.Flush(); }
                    catch { /* Flush is best-effort after durable acceptance. */ }
                }
            }

            return anyAccepted;
        }

        private static PendingCrashRecord BuildPendingCrashRecord(
            SessionSentinelRecord previous,
            string eventId,
            CrashSentinelNativeSummary nativeCrash,
            long nowUtcMs)
        {
            long validStartMs = previous.startedAtUtcMs;
            long validUpdatedMs = IsValidUnixMs(previous.lastUpdatedUtcMs, nowUtcMs) &&
                                  previous.lastUpdatedUtcMs >= validStartMs
                ? previous.lastUpdatedUtcMs
                : validStartMs;

            long occurredAtUtcMs = nativeCrash.Found
                ? new DateTimeOffset(DateTime.SpecifyKind(nativeCrash.LastWriteUtc, DateTimeKind.Utc))
                    .ToUnixTimeMilliseconds()
                : validUpdatedMs;
            if (!IsValidUnixMs(occurredAtUtcMs, nowUtcMs))
                occurredAtUtcMs = validUpdatedMs;

            long durationSeconds = occurredAtUtcMs >= validStartMs
                ? (occurredAtUtcMs - validStartMs) / 1000L
                : 0L;

            string safeSessionId = CrashSentinelSanitizer.SanitizeIdentifier(previous.sessionId, 64, "unknown");
            return new PendingCrashRecord
            {
                schema = 1,
                eventId = eventId,
                occurredAtUtcMs = occurredAtUtcMs,
                crashKind = nativeCrash.Found ? "native_crash" : "unclean_exit",
                previousSessionId = safeSessionId,
                previousStartedAtUtcMs = validStartMs,
                previousAppVersion = CrashSentinelSanitizer.SanitizeIdentifier(previous.appVersion, 64, "unknown"),
                previousBuildRevision = CrashSentinelSanitizer.SanitizeIdentifier(previous.buildRevision, 64, "unknown"),
                previousBuildTime = CrashSentinelSanitizer.SanitizeIdentifier(previous.buildTimeUtc, 40, "unknown"),
                previousGraphicsApi = CrashSentinelSanitizer.SanitizeIdentifier(previous.graphicsApi, 32, "unknown"),
                previousScene = CrashSentinelSanitizer.SanitizeIdentifier(previous.lastScene, 64, string.Empty),
                previousPhase = CrashSentinelSanitizer.NormalizePhase(previous.lastPhase, ActiveOptions.PhaseNormalizer),
                previousDurationSeconds = durationSeconds,
                nativeCrashHasDump = nativeCrash.HasDump,
                nativeCrashHasErrorLog = nativeCrash.HasErrorLog,
                nativeCrashUtc = nativeCrash.Found
                    ? nativeCrash.LastWriteUtc.ToString("O", CultureInfo.InvariantCulture)
                    : string.Empty,
                nativeCrashCode = nativeCrash.Found ? nativeCrash.ExceptionCode : string.Empty,
                nativeCrashModule = nativeCrash.Found ? nativeCrash.ModuleName : string.Empty,
                nativeCrashModuleOrigin = nativeCrash.Found ? nativeCrash.ModuleOrigin : string.Empty,
                nativeCrashModuleHash = nativeCrash.Found ? nativeCrash.ModuleHash : string.Empty,
                nativeCrashReason = nativeCrash.Found ? nativeCrash.CrashReason : string.Empty,
                nativeCrashSummarySource = nativeCrash.Found ? nativeCrash.SummarySource : string.Empty,
                nativeCrashParseStatus = nativeCrash.Found ? nativeCrash.ParseStatus : string.Empty,
                nativeCrashAccessKind = nativeCrash.Found ? nativeCrash.AccessKind : string.Empty,
                nativeCrashModuleVersion = nativeCrash.Found ? nativeCrash.ModuleVersion : string.Empty,
                nativeCrashModuleRva = nativeCrash.Found ? nativeCrash.ModuleRva : string.Empty,
                customFields = SanitizeCustomFields(previous.customFields)
            };
        }

        private static bool TryEmitPendingCrash(PendingCrashRecord item)
        {
            if (item == null || string.IsNullOrEmpty(item.eventId) || !TryMatchCrashEventId(item.eventId, out _, out _))
                return false;

            try
            {
                CrashSentinelOptions options = ActiveOptions;
                var properties = new Dictionary<string, object>
                {
                    ["schema_version"] = 1,
                    ["crash_kind"] = item.crashKind == "native_crash" ? "native_crash" : "unclean_exit",
                    ["previous_session_id"] = CrashSentinelSanitizer.SanitizeIdentifier(item.previousSessionId, 64, "unknown"),
                    ["previous_app_version"] = CrashSentinelSanitizer.SanitizeIdentifier(item.previousAppVersion, 64, "unknown"),
                    ["previous_build_revision"] = CrashSentinelSanitizer.SanitizeIdentifier(item.previousBuildRevision, 64, "unknown"),
                    ["previous_build_time"] = CrashSentinelSanitizer.SanitizeIdentifier(item.previousBuildTime, 40, "unknown"),
                    ["previous_graphics_api"] = CrashSentinelSanitizer.SanitizeIdentifier(item.previousGraphicsApi, 32, "unknown"),
                    ["previous_scene"] = CrashSentinelSanitizer.SanitizeIdentifier(item.previousScene, 64, string.Empty),
                    ["previous_phase"] = CrashSentinelSanitizer.NormalizePhase(item.previousPhase, options.PhaseNormalizer),
                    ["previous_duration_seconds"] = Math.Max(0L, item.previousDurationSeconds),
                    ["native_crash_has_dump"] = item.nativeCrashHasDump,
                    ["native_crash_has_error_log"] = item.nativeCrashHasErrorLog
                };

                ApplyValidatedCustomFields(properties, item.customFields);

                if (item.crashKind == "native_crash")
                {
                    string normalizedCode = NormalizeStrictHexCode(item.nativeCrashCode);
                    string normalizedOrigin = NormalizeModuleOrigin(item.nativeCrashModuleOrigin);
                    properties["native_crash_attribution"] = "correlated_baseline_mtime";
                    properties["native_crash_utc"] = NormalizeStrictIsoUtc(item.nativeCrashUtc);
                    properties["native_crash_code"] = normalizedCode;
                    properties["native_crash_module"] = NormalizeFaultModuleForReplay(item.nativeCrashModule, normalizedOrigin);
                    properties["native_crash_module_origin"] = normalizedOrigin;
                    properties["native_crash_module_hash"] = NormalizeStrictModuleHash(item.nativeCrashModuleHash);
                    properties["native_crash_reason"] = NormalizeCrashReasonForReplay(item.nativeCrashReason, normalizedCode);
                    properties["native_crash_summary_source"] = NormalizeSummarySource(item.nativeCrashSummarySource);
                    properties["native_crash_parse_status"] = NormalizeParseStatus(item.nativeCrashParseStatus);
                    properties["native_crash_access_kind"] = NormalizeAccessKind(item.nativeCrashAccessKind);
                    properties["native_crash_module_version"] = NormalizeStrictModuleVersion(item.nativeCrashModuleVersion);
                    properties["native_crash_module_rva"] = NormalizeStrictModuleRva(item.nativeCrashModuleRva);
                }

                return AnalyticsService.TryLogEvent(
                    "crash",
                    properties,
                    new AnalyticsEventOptions(
                        eventId: item.eventId,
                        occurredAtUnixMs: item.occurredAtUtcMs,
                        durable: true));
            }
            catch
            {
                return false;
            }
        }

        private static CrashSentinelCustomField[] SanitizeCustomFields(IReadOnlyList<CrashSentinelCustomField> input)
        {
            if (input == null || input.Count == 0)
                return Array.Empty<CrashSentinelCustomField>();

            var result = new List<CrashSentinelCustomField>(Math.Min(input.Count, MaxCustomFields));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < input.Count && result.Count < MaxCustomFields; i++)
            {
                CrashSentinelCustomField field = input[i];
                if (!CrashSentinelSanitizer.IsValidCustomFieldKey(field.key) ||
                    ReservedCrashProperties.Contains(field.key) ||
                    !seen.Add(field.key))
                {
                    continue;
                }

                switch (field.type)
                {
                    case CrashSentinelCustomField.TypeString:
                        result.Add(CrashSentinelCustomField.String(
                            field.key,
                            CrashSentinelSanitizer.SanitizeIdentifier(field.stringValue, 64, string.Empty)));
                        break;
                    case CrashSentinelCustomField.TypeBool:
                        result.Add(CrashSentinelCustomField.Bool(field.key, field.boolValue));
                        break;
                    case CrashSentinelCustomField.TypeInt:
                        result.Add(CrashSentinelCustomField.Int(
                            field.key,
                            (int)Math.Clamp(field.longValue, int.MinValue, int.MaxValue)));
                        break;
                    case CrashSentinelCustomField.TypeLong:
                        result.Add(CrashSentinelCustomField.Long(field.key, field.longValue));
                        break;
                }
            }

            return result.Count == 0 ? Array.Empty<CrashSentinelCustomField>() : result.ToArray();
        }

        private static void ApplyValidatedCustomFields(
            Dictionary<string, object> properties,
            CrashSentinelCustomField[] fields)
        {
            if (fields == null || fields.Length == 0)
                return;

            CrashSentinelCustomField[] sanitized = SanitizeCustomFields(fields);
            for (int i = 0; i < sanitized.Length; i++)
            {
                CrashSentinelCustomField field = sanitized[i];
                switch (field.type)
                {
                    case CrashSentinelCustomField.TypeString:
                        properties[field.key] = field.stringValue ?? string.Empty;
                        break;
                    case CrashSentinelCustomField.TypeBool:
                        properties[field.key] = field.boolValue;
                        break;
                    case CrashSentinelCustomField.TypeInt:
                        properties[field.key] = (int)field.longValue;
                        break;
                    case CrashSentinelCustomField.TypeLong:
                        properties[field.key] = field.longValue;
                        break;
                }
            }
        }

        private static string BuildContextSignature(
            string scene,
            string phase,
            CrashSentinelCustomField[] fields)
        {
            var builder = new StringBuilder(128);
            builder.Append(scene).Append('|').Append(phase);
            if (fields != null)
            {
                for (int i = 0; i < fields.Length; i++)
                {
                    CrashSentinelCustomField f = fields[i];
                    builder.Append('|').Append(f.key).Append('=').Append(f.type).Append(':');
                    if (f.type == CrashSentinelCustomField.TypeString)
                        builder.Append(f.stringValue);
                    else if (f.type == CrashSentinelCustomField.TypeBool)
                        builder.Append(f.boolValue ? '1' : '0');
                    else
                        builder.Append(f.longValue.ToString(CultureInfo.InvariantCulture));
                }
            }

            return builder.ToString();
        }

        private static bool TryMatchCrashEventId(string eventId, out string prefix, out string hex)
        {
            prefix = null;
            hex = null;
            if (string.IsNullOrEmpty(eventId))
                return false;
            Match m = GenericCrashEventIdRegex.Match(eventId);
            if (!m.Success)
                return false;
            prefix = m.Groups[1].Value;
            hex = m.Groups[2].Value;
            return true;
        }

        private static string GetPendingCrashPath(string pendingDir, string eventId)
        {
            if (string.IsNullOrEmpty(pendingDir) || !TryMatchCrashEventId(eventId, out _, out string hex))
                return null;
            return Path.Combine(pendingDir, PendingCrashPrefix + hex + PendingCrashSuffix);
        }

        private static int CountPendingCrashFiles(string pendingDir)
        {
            if (string.IsNullOrEmpty(pendingDir) || !Directory.Exists(pendingDir))
                return 0;
            try
            {
                int count = 0;
                foreach (string _ in Directory.EnumerateFiles(pendingDir, PendingCrashPrefix + "*" + PendingCrashSuffix))
                {
                    if (++count >= MaxPendingCrashFiles)
                        return count;
                }
                return count;
            }
            catch
            {
                return MaxPendingCrashFiles;
            }
        }

        private static FileReadStatus TryReadPendingCrash(
            string path,
            long nowUtcMs,
            long minValidAgeMs,
            out PendingCrashRecord item)
        {
            item = null;
            FileReadStatus ioStatus = TryReadBoundedUtf8(path, out string json);
            if (ioStatus != FileReadStatus.Ok)
                return ioStatus;

            try
            {
                item = JsonUtility.FromJson<PendingCrashRecord>(json);
            }
            catch
            {
                return FileReadStatus.Corrupt;
            }

            if (item == null || item.schema != 1 || string.IsNullOrEmpty(item.eventId))
                return FileReadStatus.Corrupt;

            if (!TryMatchCrashEventId(item.eventId, out string prefix, out string hex))
                return FileReadStatus.Corrupt;

            string expectedFileName = PendingCrashPrefix + hex + PendingCrashSuffix;
            if (!string.Equals(Path.GetFileName(path), expectedFileName, StringComparison.OrdinalIgnoreCase))
                return FileReadStatus.Corrupt;

            if (item.crashKind != "unclean_exit" && item.crashKind != "native_crash")
                return FileReadStatus.Corrupt;
            if (!IsValidUnixMs(item.occurredAtUtcMs, nowUtcMs) || item.occurredAtUtcMs < minValidAgeMs)
                return FileReadStatus.Corrupt;

            if (string.IsNullOrWhiteSpace(item.previousSessionId) || !IsValidUnixMs(item.previousStartedAtUtcMs, nowUtcMs))
                return FileReadStatus.Corrupt;
            string safeSessionId = CrashSentinelSanitizer.SanitizeIdentifier(item.previousSessionId, 64, "unknown");
            string expectedEventId = BuildDeterministicCrashEventId(safeSessionId, item.previousStartedAtUtcMs, prefix);
            if (!string.Equals(item.eventId, expectedEventId, StringComparison.Ordinal))
                return FileReadStatus.Corrupt;

            if (item.crashKind == "native_crash")
            {
                if ((!item.nativeCrashHasDump && !item.nativeCrashHasErrorLog) ||
                    NormalizeStrictIsoUtc(item.nativeCrashUtc) == "unknown")
                {
                    return FileReadStatus.Corrupt;
                }
            }

            return FileReadStatus.Ok;
        }

        private static FileReadStatus TryReadSentinel(string path, long nowUtcMs, out SessionSentinelRecord record)
        {
            FileReadStatus ownershipStatus = TryReadSentinelOwnershipOnly(path, out record);
            if (ownershipStatus != FileReadStatus.Ok)
                return ownershipStatus;

            return IsValidUnixMs(record.startedAtUtcMs, nowUtcMs)
                ? FileReadStatus.Ok
                : FileReadStatus.Corrupt;
        }

        private static FileReadStatus TryReadSentinelOwnershipOnly(string path, out SessionSentinelRecord record)
        {
            record = null;
            FileReadStatus ioStatus = TryReadBoundedUtf8(path, out string json);
            if (ioStatus != FileReadStatus.Ok)
                return ioStatus;

            try
            {
                record = JsonUtility.FromJson<SessionSentinelRecord>(json);
            }
            catch
            {
                return FileReadStatus.Corrupt;
            }

            if (record == null || record.schema != 1 || string.IsNullOrWhiteSpace(record.sessionId))
                return FileReadStatus.Corrupt;

            return FileReadStatus.Ok;
        }

        private static FileReadStatus TryReadBoundedUtf8(string path, out string content)
        {
            content = null;
            try
            {
                if (!File.Exists(path))
                    return FileReadStatus.IoError;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return FileReadStatus.Corrupt;

                using var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[MaxJsonFileBytes + 1];
                int totalRead = 0;
                while (totalRead < buffer.Length)
                {
                    int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                    if (read <= 0)
                        break;
                    totalRead += read;
                }

                if (totalRead <= 0 || totalRead > MaxJsonFileBytes)
                    return FileReadStatus.Corrupt;

                int offset = totalRead >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
                content = Encoding.UTF8.GetString(buffer, offset, totalRead - offset);
                return string.IsNullOrWhiteSpace(content) ? FileReadStatus.Corrupt : FileReadStatus.Ok;
            }
            catch (IOException) { return FileReadStatus.IoError; }
            catch (UnauthorizedAccessException) { return FileReadStatus.IoError; }
            catch { return FileReadStatus.IoError; }
        }

        private static FileStream TryAcquireNonBlockingLock(string lockPath)
        {
            if (string.IsNullOrEmpty(lockPath) || HasReparseAncestorForPath(lockPath))
                return null;

            try
            {
                string dir = Path.GetDirectoryName(lockPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                    if (HasReparseAncestorForPath(dir))
                        return null;
                }
                if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0)
                    return null;
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch
            {
                return null;
            }
        }

        private static void TryPruneAncientOrphanSentinel(
            string file,
            SessionSentinelRecord previous,
            CrashSentinelProcessLiveness liveness,
            long nowUtcMs)
        {
            bool canPrune = liveness == CrashSentinelProcessLiveness.Unknown ||
                            (liveness == CrashSentinelProcessLiveness.Live && previous.processStartFileTimeUtc <= 0);
            if (canPrune && IsAncientOrphanSentinel(previous, nowUtcMs))
                TryDeleteFileQuietly(file);
        }

        private static bool IsAncientOrphanSentinel(SessionSentinelRecord previous, long nowUtcMs)
        {
            long referenceMs = ResolveReferenceUtcMs(previous, nowUtcMs);
            return nowUtcMs - referenceMs >= TimeSpan.FromDays(UnknownOrphanCleanupDays).TotalMilliseconds;
        }

        private static long ResolveReferenceUtcMs(SessionSentinelRecord previous, long nowUtcMs)
        {
            if (IsValidUnixMs(previous.lastUpdatedUtcMs, nowUtcMs) && previous.lastUpdatedUtcMs >= previous.startedAtUtcMs)
                return previous.lastUpdatedUtcMs;
            return previous.startedAtUtcMs;
        }

        private static bool IsValidUnixMs(long value, long nowUtcMs) =>
            value >= MinValidUnixMs && value <= nowUtcMs + MaxFutureToleranceMs;

        private static bool HasReparseAncestorForPath(string path) =>
            CrashSentinelSanitizer.HasUnsafePath(path, diagnosticsTrustRoot);

        private static bool TryWriteJsonAtomically<T>(string path, T payload)
        {
            if (string.IsNullOrEmpty(path) || payload == null || HasReparseAncestorForPath(path))
                return false;

            string tempPath = null;
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                    if (HasReparseAncestorForPath(directory))
                        return false;
                }
                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return false;

                string json = JsonUtility.ToJson(payload);
                tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json, Utf8NoBom);
                if (File.Exists(path))
                    File.Replace(tempPath, path, null);
                else
                    File.Move(tempPath, path);
                tempPath = null;
                return true;
            }
            catch
            {
                if (!string.IsNullOrEmpty(tempPath))
                    TryDeleteFileQuietly(tempPath);
                return false;
            }
        }

        private static void TryDeleteFileQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup failure.
            }
        }

        public static (int pid, long startFileTimeUtc) GetCurrentProcessIdentity()
        {
            try
            {
#if ENABLE_IL2CPP && !UNITY_EDITOR && UNITY_STANDALONE_OSX
                int pid = posix_getpid();
                return (pid, ReadDarwinProcessStartTimeUtc(pid));
#elif ENABLE_IL2CPP && !UNITY_EDITOR && (UNITY_STANDALONE_LINUX || UNITY_ANDROID || UNITY_IOS)
                return (posix_getpid(), 0L);
#else
                using var current = Process.GetCurrentProcess();
                return (current.Id, ReadProcessStartTime(current));
#endif
            }
            catch
            {
                return (0, 0L);
            }
        }

        public static long ReadProcessStartTime(Process process)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR && !UNITY_STANDALONE_WIN
            return 0L;
#else
            try { return process.StartTime.ToUniversalTime().ToFileTimeUtc(); }
            catch (Exception) { return 0; }
#endif
        }

        private const int PosixEsrch = 3;
        private const int DarwinProcPidTbsdInfo = 3;
        private const int DarwinProcBsdInfoSize = 136;
        private const int DarwinStartSecOffset = 120;
        private const int DarwinStartUsecOffset = 128;
        private const long UnixEpochFileTimeUtc = 116444736000000000L;
        private const ulong MaxReasonableUnixSeconds = 4_102_444_800UL; // 2100-01-01T00:00:00Z

        internal static long ParseDarwinProcBsdInfoStartFileTimeUtc(byte[] buffer, int bytesReturned)
        {
            if (buffer == null || bytesReturned < DarwinProcBsdInfoSize || buffer.Length < DarwinProcBsdInfoSize)
                return 0L;

            ulong sec = BitConverter.ToUInt64(buffer, DarwinStartSecOffset);
            ulong usec = BitConverter.ToUInt64(buffer, DarwinStartUsecOffset);
            if (sec == 0UL || sec > MaxReasonableUnixSeconds || usec >= 1_000_000UL)
                return 0L;

            long unixTicks = (long)sec * TimeSpan.TicksPerSecond + (long)usec * 10L;
            return UnixEpochFileTimeUtc + unixTicks;
        }

        internal static CrashSentinelProcessLiveness ClassifyPosixKillZeroResult(int killResult, int errnoValue)
        {
            if (killResult == 0)
                return CrashSentinelProcessLiveness.Live;

            if (errnoValue == PosixEsrch)
                return CrashSentinelProcessLiveness.ConfirmedExited;

            // EPERM (1, another UID / sandbox restriction) or any unexpected errno fails closed as Unknown,
            // matching Windows Win32Exception / UnauthorizedAccessException semantics.
            return CrashSentinelProcessLiveness.Unknown;
        }

        internal static CrashSentinelProcessLiveness ClassifyIosSingleProcessLiveness(
            int previousPid,
            long previousStartFileTimeUtc,
            int currentPid,
            long currentStartFileTimeUtc)
        {
            // iOS enforces a strict single-process sandbox per app bundle, and
            // HarvestPreviousSentinelsToPending already excludes ownSentinelPath.
            // Any prior sentinel with a distinct PID, distinct start timestamp, or
            // unavailable start timestamp (possible PID reuse after reboot) belongs
            // to an exited process rather than a live sibling.
            if (previousPid > 0 &&
                previousPid == currentPid &&
                previousStartFileTimeUtc > 0 &&
                currentStartFileTimeUtc > 0 &&
                previousStartFileTimeUtc == currentStartFileTimeUtc)
            {
                return CrashSentinelProcessLiveness.Live;
            }

            return CrashSentinelProcessLiveness.ConfirmedExited;
        }

#if ENABLE_IL2CPP && !UNITY_EDITOR && UNITY_STANDALONE_OSX
        private const string PosixLibName = "/usr/lib/libSystem.dylib";
#elif ENABLE_IL2CPP && !UNITY_EDITOR && UNITY_IOS
        private const string PosixLibName = "__Internal";
#elif ENABLE_IL2CPP && !UNITY_EDITOR && (UNITY_STANDALONE_LINUX || UNITY_ANDROID)
        private const string PosixLibName = "libc";
#endif

#if ENABLE_IL2CPP && !UNITY_EDITOR && (UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX || UNITY_ANDROID || UNITY_IOS)
        [DllImport(PosixLibName, EntryPoint = "getpid")]
        private static extern int posix_getpid();
#endif

#if ENABLE_IL2CPP && !UNITY_EDITOR && UNITY_STANDALONE_OSX
        private static long ReadDarwinProcessStartTimeUtc(int pid)
        {
            if (pid <= 0)
                return 0L;

            try
            {
                byte[] buffer = new byte[DarwinProcBsdInfoSize];
                int rc = darwin_proc_pidinfo(pid, DarwinProcPidTbsdInfo, 0UL, buffer, buffer.Length);
                return ParseDarwinProcBsdInfoStartFileTimeUtc(buffer, rc);
            }
            catch
            {
                return 0L;
            }
        }

        [DllImport(PosixLibName, EntryPoint = "proc_pidinfo")]
        private static extern int darwin_proc_pidinfo(int pid, int flavor, ulong arg, [Out] byte[] buffer, int bufferSize);
#endif

#if ENABLE_IL2CPP && !UNITY_EDITOR && (UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX || UNITY_ANDROID)
        private static CrashSentinelProcessLiveness ProbePosixProcessLiveness(int pid, long previousStartFileTimeUtc)
        {
            if (pid <= 0)
                return CrashSentinelProcessLiveness.Unknown;

            try
            {
                int rc = posix_kill(pid, 0);
                int err = rc == 0 ? 0 : Marshal.GetLastWin32Error();
                CrashSentinelProcessLiveness liveness = ClassifyPosixKillZeroResult(rc, err);
#if UNITY_STANDALONE_OSX
                if (liveness == CrashSentinelProcessLiveness.Live && previousStartFileTimeUtc > 0)
                {
                    long actualStart = ReadDarwinProcessStartTimeUtc(pid);
                    if (actualStart > 0 && actualStart != previousStartFileTimeUtc)
                        return CrashSentinelProcessLiveness.ConfirmedExited;
                }
#endif
                return liveness;
            }
            catch
            {
                return CrashSentinelProcessLiveness.Unknown;
            }
        }

        [DllImport(PosixLibName, EntryPoint = "kill", SetLastError = true)]
        private static extern int posix_kill(int pid, int sig);
#endif

        private static CrashSentinelProcessLiveness ClassifySamePidLiveness(
            long previousStartFileTimeUtc,
            long currentStartFileTimeUtc)
        {
            if (previousStartFileTimeUtc > 0 && currentStartFileTimeUtc > 0)
            {
                return previousStartFileTimeUtc == currentStartFileTimeUtc
                    ? CrashSentinelProcessLiveness.Live
                    : CrashSentinelProcessLiveness.ConfirmedExited;
            }

            return CrashSentinelProcessLiveness.Live;
        }

        public static CrashSentinelProcessLiveness ProbeProcessLiveness(
            int previousPid,
            long previousStartFileTimeUtc,
            int currentPid,
            long currentStartFileTimeUtc)
        {
#if UNITY_IOS && !UNITY_EDITOR
            // iOS sandbox forbids probing other processes (never invoke Process.GetProcessById/HasExited)
            // and guarantees only one instance of this app bundle can run at a time.
            return ClassifyIosSingleProcessLiveness(
                previousPid, previousStartFileTimeUtc, currentPid, currentStartFileTimeUtc);
#else
            if (previousPid <= 0)
                return CrashSentinelProcessLiveness.Unknown;

            if (previousPid == currentPid)
                return ClassifySamePidLiveness(previousStartFileTimeUtc, currentStartFileTimeUtc);

#if ENABLE_IL2CPP && !UNITY_EDITOR && !UNITY_STANDALONE_WIN
#if UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX || UNITY_ANDROID
            // On POSIX IL2CPP, Process.HasExited and Process.Dispose invoke unimplemented icalls
            // (NativeMethods::GetExitCodeProcess / CloseProcess) that trap via IL2CPP_UNREACHABLE
            // (SIGTRAP / brk #0x1), bypassing managed try/catch. Probe via POSIX libc kill(pid, 0)
            // and Darwin proc_pidinfo start-time identity.
            return ProbePosixProcessLiveness(previousPid, previousStartFileTimeUtc);
#else
            // Other non-Windows IL2CPP targets must never invoke Process.GetProcessById/HasExited.
            return CrashSentinelProcessLiveness.Unknown;
#endif
#else
            try
            {
                using var process = Process.GetProcessById(previousPid);
                if (process.HasExited)
                    return CrashSentinelProcessLiveness.ConfirmedExited;
                if (previousStartFileTimeUtc > 0)
                {
                    long actualStart = ReadProcessStartTime(process);
                    if (actualStart == 0) return CrashSentinelProcessLiveness.Live;
                    return actualStart == previousStartFileTimeUtc
                        ? CrashSentinelProcessLiveness.Live
                        : CrashSentinelProcessLiveness.ConfirmedExited;
                }

                return CrashSentinelProcessLiveness.Live;
            }
            catch (ArgumentException) { return CrashSentinelProcessLiveness.ConfirmedExited; }
            catch (InvalidOperationException) { return CrashSentinelProcessLiveness.ConfirmedExited; }
            catch (Win32Exception) { return CrashSentinelProcessLiveness.Unknown; }
            catch (UnauthorizedAccessException) { return CrashSentinelProcessLiveness.Unknown; }
            catch { return CrashSentinelProcessLiveness.Unknown; }
#endif
#endif
        }
    }
}
