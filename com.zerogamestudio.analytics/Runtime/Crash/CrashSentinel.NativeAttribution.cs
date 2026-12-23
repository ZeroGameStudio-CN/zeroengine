using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZGS.Analytics
{
    public static partial class CrashSentinel
    {
        private const int MaxNativeReportDirectories = 128;

        private static readonly Regex ErrorLogCausedModuleRegex = new(
            @"^[ \t]*([^\r\n]+?\.(?:dll|exe|sys|ime|ocx|drv|ax|cpl))[ \t]+caused\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex ErrorLogInModuleRegex = new(
            @"^[ \t]*in[ \t]+module[ \t]+([^\r\n]+?\.(?:dll|exe|sys|ime|ocx|drv|ax|cpl))[ \t]+at\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex ErrorLogModuleRegex = new(
            @"([A-Za-z0-9_.\-]+\.(?:dll|exe|sys|ime|ocx|drv|ax|cpl))\s+caused\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ErrorLogReasonRegex = new(
            @"\bcaused[ \t]+(?:an?[ \t]+)?([A-Za-z][A-Za-z0-9 _/\-]{1,48}?)[ \t]*\(",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ErrorLogCodeRegex = new(
            @"\((0x[0-9a-fA-F]{6,8})\)",
            RegexOptions.Compiled);
        private static readonly Regex NativeExceptionCodeRegex = new(
            @"\A0x[0-9a-fA-F]{6,8}\z",
            RegexOptions.Compiled);
        private static readonly Regex SafeModuleFileNameRegex = new(
            @"\A[A-Za-z0-9_.\-]{1,64}\.(?:dll|exe|sys|ime|ocx|drv|ax|cpl)\z",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex StrictModuleHashRegex = new(
            @"\A[0-9a-f]{8}\z",
            RegexOptions.Compiled);
        private static readonly Regex StrictModuleVersionRegex = new(
            @"\A\d{1,5}\.\d{1,5}\.\d{1,5}\.\d{1,5}\z",
            RegexOptions.Compiled);
        private static readonly Regex StrictModuleRvaRegex = new(
            @"\A0x[0-9a-f]{1,8}\z",
            RegexOptions.Compiled);
        private static readonly HashSet<string> AllowedSummarySources = new(StringComparer.Ordinal)
        {
            "error_log", "minidump", "error_log+minidump", "none", "unknown"
        };
        private static readonly HashSet<string> AllowedParseStatuses = new(StringComparer.Ordinal)
        {
            "ok", "partial", "no_exception_stream", "invalid_header", "corrupt", "unavailable", "unknown"
        };
        private static readonly HashSet<string> AllowedAccessKinds = new(StringComparer.Ordinal)
        {
            "read", "write", "execute", "unknown"
        };
        private static readonly HashSet<string> AllowlistedFaultModules = new(StringComparer.OrdinalIgnoreCase)
        {
            "unityplayer.dll", "gameassembly.dll", "mono-2.0-bdwgc.dll", "baselib.dll",
            "ntdll.dll", "kernelbase.dll", "kernel32.dll", "user32.dll", "win32u.dll",
            "gdi32.dll", "ole32.dll", "combase.dll", "rpcrt4.dll", "ucrtbase.dll",
            "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcrt.dll",
            "d3d11.dll", "d3d12.dll", "dxgi.dll", "vulkan-1.dll", "opengl32.dll",
            "nvwgf2umx.dll", "nvwgf2um.dll", "nvldumdx.dll", "nvd3dumx.dll",
            "amdxc64.dll", "atidxx64.dll", "aticfx64.dll", "atiumd6a.dll",
            "igc64.dll", "igd10iumd64.dll", "igd12umd64.dll", "igdkmd64.sys",
            "steam_api64.dll", "steam_api.dll", "steamclient64.dll", "steamclient.dll",
            "tier0_s64.dll", "vstdlib_s64.dll", "gameoverlayrenderer64.dll",
            "fmodstudio.dll", "fmod.dll", "xaudio2_9.dll", "dinput8.dll", "xinput1_4.dll",
            "clr.dll", "coreclr.dll"
        };
        private static readonly HashSet<string> AllowedModuleOrigins = new(StringComparer.Ordinal)
        {
            "windows-system", "windows-driver", "game-dir", "steam",
            "program-files", "user-dir", "allowlisted", "unknown"
        };
        private static readonly HashSet<string> AllowedCrashReasons = new(StringComparer.Ordinal)
        {
            "access-violation", "stack-overflow", "illegal-instruction", "in-page-error",
            "int-divide-by-zero", "breakpoint", "cpp-exception", "float-exception",
            "privileged-instruction", "bounds-exceeded", "guard-page", "noncontinuable",
            "misalignment", "stack-buffer-overrun", "heap-corruption", "dxgi-device-removed",
            "other", "unknown"
        };
        private static readonly string[] TrustedWindowsSubDirs =
        {
            "system32/", "syswow64/", "winsxs/", "systemapps/", "systemresources/",
            "ime/", "microsoft.net/", "assembly/", "sysnative/"
        };

        [Serializable]
        private sealed class NativeLedgerEntry
        {
            public string folder;
            public string ownerEventId;
        }

        [Serializable]
        private sealed class NativeCrashLedger
        {
            public int schema = 1;
            public string rootHash;
            public NativeLedgerEntry[] entries = Array.Empty<NativeLedgerEntry>();
        }

        private static int GetNativeCrashMaxAgeDays() =>
            ActiveOptions.NativeCrashMaxAgeDays > 0
                ? ActiveOptions.NativeCrashMaxAgeDays
                : CrashSentinelOptions.DefaultNativeCrashMaxAgeDays;

        public static string NormalizeStrictHexCode(string code)
        {
            if (string.IsNullOrEmpty(code) || !NativeExceptionCodeRegex.IsMatch(code))
                return "unknown";
            return code.ToLowerInvariant();
        }

        public static string NormalizeStrictIsoUtc(string isoUtc)
        {
            if (string.IsNullOrEmpty(isoUtc))
                return "unknown";
            if (!DateTimeOffset.TryParseExact(
                    isoUtc,
                    "O",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset parsed))
            {
                return "unknown";
            }

            return parsed.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        }

        public static string NormalizeAllowlistedModule(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return "unknown";
            string name = ExtractFileName(rawName);
            return IsAllowlistedModule(name) ? name : "other-module";
        }

        public static string NormalizeFaultModuleForReplay(string rawName, string normalizedOrigin)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return "unknown";
            if (HasDirectorySeparator(rawName))
                return NormalizeAllowlistedModule(rawName);
            if (IsAllowlistedModule(rawName))
                return rawName;
            if (IsTrustedModuleOrigin(normalizedOrigin) && IsSafeTrustedModuleName(rawName))
                return rawName;
            return "other-module";
        }

        public static string NormalizeModuleOrigin(string origin) =>
            !string.IsNullOrEmpty(origin) && AllowedModuleOrigins.Contains(origin) ? origin : "unknown";

        public static string NormalizeStrictModuleHash(string hash) =>
            !string.IsNullOrEmpty(hash) && StrictModuleHashRegex.IsMatch(hash) ? hash : string.Empty;

        public static string NormalizeCrashReasonForReplay(string storedReason, string normalizedHexCode)
        {
            if (!string.IsNullOrEmpty(storedReason) && AllowedCrashReasons.Contains(storedReason))
                return storedReason;
            return MapExceptionCodeToReason(normalizedHexCode);
        }

        public static string NormalizeSummarySource(string source) =>
            !string.IsNullOrEmpty(source) && AllowedSummarySources.Contains(source) ? source : "unknown";

        public static string NormalizeParseStatus(string status) =>
            !string.IsNullOrEmpty(status) && AllowedParseStatuses.Contains(status) ? status : "unknown";

        public static string NormalizeAccessKind(string accessKind) =>
            !string.IsNullOrEmpty(accessKind) && AllowedAccessKinds.Contains(accessKind) ? accessKind : string.Empty;

        public static string NormalizeStrictModuleVersion(string version) =>
            !string.IsNullOrEmpty(version) && StrictModuleVersionRegex.IsMatch(version) ? version : string.Empty;

        public static string NormalizeStrictModuleRva(string rva)
        {
            if (string.IsNullOrEmpty(rva))
                return string.Empty;
            string lower = rva.ToLowerInvariant();
            return StrictModuleRvaRegex.IsMatch(lower) ? lower : string.Empty;
        }

        public static bool TryParseWindowsMinidumpSummary(
            string path,
            string gameInstallDir,
            out CrashSentinelMinidumpSummary summary) =>
            WindowsMinidumpSummaryParser.TryParse(path, gameInstallDir, out summary);

        public static string ComputeModuleNameHash(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return string.Empty;
            string lower = ExtractFileName(fileName).ToLowerInvariant();
            if (string.IsNullOrEmpty(lower))
                return string.Empty;
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(lower));
            var hex = new StringBuilder(8);
            for (int i = 0; i < 4; i++)
                hex.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));
            return hex.ToString();
        }

        public static void TryParseErrorLogSummary(
            string path,
            string gameInstallDir,
            out string exceptionCode,
            out string moduleName,
            out string moduleOrigin,
            out string moduleHash,
            out string crashReason)
        {
            exceptionCode = "unknown";
            moduleName = "unknown";
            moduleOrigin = "unknown";
            moduleHash = string.Empty;
            crashReason = "unknown";
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var buffer = new byte[Math.Min(MaxErrorLogHeaderBytes, (int)Math.Min(stream.Length, MaxErrorLogHeaderBytes))];
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    return;

                string header = Encoding.UTF8.GetString(buffer, 0, read);
                Match codeMatch = ErrorLogCodeRegex.Match(header);
                if (codeMatch.Success)
                    exceptionCode = NormalizeStrictHexCode(codeMatch.Groups[1].Value);

                Match reasonMatch = ErrorLogReasonRegex.Match(header);
                string rawReason = reasonMatch.Success ? reasonMatch.Groups[1].Value : null;
                crashReason = ClassifyErrorLogReason(rawReason, exceptionCode);

                string rawModule = ExtractFaultModuleCandidate(header);
                if (!string.IsNullOrEmpty(rawModule))
                {
                    ResolveFaultModule(
                        rawModule,
                        gameInstallDir,
                        out moduleName,
                        out moduleOrigin,
                        out moduleHash);
                }
            }
            catch
            {
                exceptionCode = "unknown";
                moduleName = "unknown";
                moduleOrigin = "unknown";
                moduleHash = string.Empty;
                crashReason = "unknown";
            }
        }

        public static void ResolveFaultModule(
            string rawPathOrName,
            string gameInstallDir,
            out string moduleName,
            out string moduleOrigin,
            out string moduleHash)
        {
            moduleName = "unknown";
            moduleOrigin = "unknown";
            moduleHash = string.Empty;
            if (string.IsNullOrWhiteSpace(rawPathOrName))
                return;

            string normalized = rawPathOrName.Trim().Trim('"').Replace('\\', '/');
            int lastSlash = normalized.LastIndexOf('/');
            string fileName = lastSlash >= 0 ? normalized.Substring(lastSlash + 1) : normalized;
            string dirPath = lastSlash > 0 ? normalized.Substring(0, lastSlash) : string.Empty;
            if (string.IsNullOrWhiteSpace(fileName))
                return;

            moduleHash = ComputeModuleNameHash(fileName);
            moduleOrigin = ClassifyFaultModuleOrigin(dirPath, fileName, gameInstallDir);

            if (IsAllowlistedModule(fileName))
                moduleName = fileName;
            else if (IsTrustedModuleOrigin(moduleOrigin) && IsSafeTrustedModuleName(fileName))
                moduleName = fileName;
            else
                moduleName = "other-module";
        }

        public static string ResolveWindowsReportRoot(string currentReportPath, string defaultReportRoot)
        {
            if (string.IsNullOrWhiteSpace(currentReportPath))
                return null;
            var directory = new DirectoryInfo(currentReportPath);
            return directory.Parent != null && !string.IsNullOrWhiteSpace(defaultReportRoot) &&
                   string.Equals(
                       directory.Parent.FullName,
                       new DirectoryInfo(defaultReportRoot).FullName,
                       StringComparison.OrdinalIgnoreCase)
                ? directory.Parent.FullName
                : directory.FullName;
        }

        internal static (string[] dirs, bool complete, string rootHash) CaptureBaselineCrashDirs(string root)
        {
            string rootHash = ComputeLocalRootHash(root);
            List<DirectoryInfo> directories = EnumerateCandidateCrashDirectories(root, out bool complete);
            var names = new List<string>(directories.Count);
            foreach (DirectoryInfo dir in directories)
            {
                if (!string.IsNullOrEmpty(dir.Name))
                    names.Add(dir.Name);
            }

            return (names.ToArray(), complete && !string.IsNullOrEmpty(rootHash), rootHash);
        }

        private static Dictionary<int, CrashSentinelNativeSummary> ResolveUnambiguousNativeCrashes(
            List<ExitedSentinelCandidate> candidates,
            bool anyUncertainContender,
            bool nativeCorrelationSupported,
            string ledgerPath,
            List<DirectoryInfo> currentNativeDirs,
            bool currentNativeComplete,
            string currentRootHash,
            DateTime nowUtc,
            long nowUtcMs,
            out bool deferRetiringContenders)
        {
            deferRetiringContenders = false;
            var result = new Dictionary<int, CrashSentinelNativeSummary>();
            if (!nativeCorrelationSupported)
                return result;

            bool hasContenderOverlap = candidates.Count > 1 || anyUncertainContender;
            if (!currentNativeComplete)
            {
                if (hasContenderOverlap)
                    deferRetiringContenders = true;
                return result;
            }
            if (string.IsNullOrEmpty(currentRootHash) || currentNativeDirs.Count == 0)
                return result;

            bool historyAvailable = TryLoadNativeCrashLedger(
                ledgerPath, currentRootHash, out List<NativeLedgerEntry> ledgerEntries);
            var ledgerByFolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (historyAvailable)
            {
                foreach (NativeLedgerEntry entry in ledgerEntries)
                    ledgerByFolder[entry.folder] = entry.ownerEventId ?? string.Empty;
            }

            bool hasIncompleteBaselineCandidate = false;
            for (int i = 0; i < candidates.Count; i++)
            {
                SessionSentinelRecord rec = candidates[i].Record;
                if (!rec.baselineComplete || rec.baselineCrashDirs == null ||
                    !string.Equals(rec.baselineRootHash, currentRootHash, StringComparison.Ordinal))
                {
                    anyUncertainContender = true;
                    hasIncompleteBaselineCandidate = true;
                    break;
                }
            }
            hasContenderOverlap = candidates.Count > 1 || anyUncertainContender;

            int maxAgeDays = GetNativeCrashMaxAgeDays();
            DateTime maxByNow = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc).AddSeconds(ClockJitterSeconds);
            DateTime minByAge = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc).AddDays(-maxAgeDays);
            long minClaimantReferenceMs = nowUtcMs - (long)TimeSpan.FromDays(maxAgeDays).TotalMilliseconds;

            var folderDetails = new List<(string name, DateTime lastWriteUtc, bool hasDump, bool hasErrorLog, string dumpPath, string errorLogPath)>();
            foreach (DirectoryInfo dir in currentNativeDirs)
            {
                try
                {
                    var dumpFile = new FileInfo(Path.Combine(dir.FullName, "crash.dmp"));
                    var errorLogFile = new FileInfo(Path.Combine(dir.FullName, "error.log"));
                    bool hasDump = IsSafeRegularFile(dumpFile);
                    bool hasErrorLog = IsSafeRegularFile(errorLogFile);
                    if (!hasDump && !hasErrorLog)
                        continue;

                    DateTime lastWriteUtc = DateTime.MinValue;
                    if (hasDump && dumpFile.LastWriteTimeUtc > lastWriteUtc)
                        lastWriteUtc = dumpFile.LastWriteTimeUtc;
                    if (hasErrorLog && errorLogFile.LastWriteTimeUtc > lastWriteUtc)
                        lastWriteUtc = errorLogFile.LastWriteTimeUtc;

                    if (lastWriteUtc < minByAge || lastWriteUtc > maxByNow)
                        continue;

                    folderDetails.Add((dir.Name, lastWriteUtc, hasDump, hasErrorLog, dumpFile.FullName, errorLogFile.FullName));
                }
                catch
                {
                    // Skip unreadable folder.
                }
            }

            if (folderDetails.Count == 0)
                return result;

            var folderClaimers = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                SessionSentinelRecord rec = candidates[i].Record;
                if (!rec.baselineComplete || rec.baselineCrashDirs == null ||
                    !string.Equals(rec.baselineRootHash, currentRootHash, StringComparison.Ordinal) ||
                    !IsValidUnixMs(rec.startedAtUtcMs, nowUtcMs) ||
                    candidates[i].ReferenceUtcMs < minClaimantReferenceMs)
                {
                    continue;
                }

                DateTime minBySessionStart = DateTimeOffset.FromUnixTimeMilliseconds(rec.startedAtUtcMs)
                    .UtcDateTime.AddSeconds(-ClockJitterSeconds);
                DateTime maxBySessionLastSeen = DateTimeOffset.FromUnixTimeMilliseconds(candidates[i].ReferenceUtcMs)
                    .UtcDateTime.AddDays(maxAgeDays);
                var baseline = new HashSet<string>(rec.baselineCrashDirs, StringComparer.OrdinalIgnoreCase);

                foreach (var folder in folderDetails)
                {
                    if (baseline.Contains(folder.name))
                        continue;
                    if (folder.lastWriteUtc < minBySessionStart || folder.lastWriteUtc > maxBySessionLastSeen)
                        continue;

                    if (!folderClaimers.TryGetValue(folder.name, out List<int> list))
                    {
                        list = new List<int>();
                        folderClaimers[folder.name] = list;
                    }
                    list.Add(i);
                }
            }

            if (folderClaimers.Count == 0 && !hasIncompleteBaselineCandidate)
                return result;

            if (!historyAvailable)
            {
                if (hasContenderOverlap)
                    deferRetiringContenders = true;
                return result;
            }

            bool ledgerChanged = false;
            bool hadAmbiguousContender = false;
            var candidateUpgrades = new Dictionary<int, CrashSentinelNativeSummary>();

            foreach (var folder in folderDetails)
            {
                bool hasClaimers = folderClaimers.TryGetValue(folder.name, out List<int> claimers) && claimers.Count > 0;
                if (!hasClaimers)
                {
                    if (hasIncompleteBaselineCandidate && !ledgerByFolder.ContainsKey(folder.name))
                    {
                        ledgerByFolder[folder.name] = string.Empty;
                        ledgerEntries.Add(new NativeLedgerEntry { folder = folder.name, ownerEventId = string.Empty });
                        ledgerChanged = true;
                        if (hasContenderOverlap)
                            hadAmbiguousContender = true;
                    }
                    continue;
                }

                if (ledgerByFolder.TryGetValue(folder.name, out string existingOwner))
                {
                    if (string.IsNullOrEmpty(existingOwner))
                        continue;

                    if (!anyUncertainContender &&
                        claimers.Count == 1 &&
                        string.Equals(candidates[claimers[0]].EventId, existingOwner, StringComparison.Ordinal))
                    {
                        AssignBestNativeUpgrade(candidateUpgrades, claimers[0], folder);
                    }
                    continue;
                }

                if (anyUncertainContender || claimers.Count != 1)
                {
                    ledgerByFolder[folder.name] = string.Empty;
                    ledgerEntries.Add(new NativeLedgerEntry { folder = folder.name, ownerEventId = string.Empty });
                    ledgerChanged = true;
                    if (hasContenderOverlap)
                        hadAmbiguousContender = true;
                    continue;
                }

                int ownerIndex = claimers[0];
                string ownerEventId = candidates[ownerIndex].EventId;
                ledgerByFolder[folder.name] = ownerEventId;
                ledgerEntries.Add(new NativeLedgerEntry { folder = folder.name, ownerEventId = ownerEventId });
                ledgerChanged = true;
                AssignBestNativeUpgrade(candidateUpgrades, ownerIndex, folder);
            }

            if (ledgerChanged)
            {
                if (ledgerEntries.Count > MaxLedgerEntries)
                    ledgerEntries.RemoveRange(0, ledgerEntries.Count - MaxLedgerEntries);
                bool persisted = TryWriteJsonAtomically(ledgerPath, new NativeCrashLedger
                {
                    schema = 1,
                    rootHash = currentRootHash,
                    entries = ledgerEntries.ToArray()
                });
                if (!persisted)
                {
                    if (hadAmbiguousContender)
                        deferRetiringContenders = true;
                    return result;
                }
            }

            return candidateUpgrades;
        }

        private static void AssignBestNativeUpgrade(
            Dictionary<int, CrashSentinelNativeSummary> upgrades,
            int ownerIndex,
            (string name, DateTime lastWriteUtc, bool hasDump, bool hasErrorLog, string dumpPath, string errorLogPath) folder)
        {
            if (!upgrades.TryGetValue(ownerIndex, out CrashSentinelNativeSummary existing) ||
                folder.lastWriteUtc > existing.LastWriteUtc)
            {
                string gameInstallDir = ResolveGameInstallDir();
                string code = "unknown";
                string module = "unknown";
                string moduleOrigin = "unknown";
                string moduleHash = string.Empty;
                string crashReason = "unknown";
                string accessKind = string.Empty;
                string moduleVersion = string.Empty;
                string moduleRva = string.Empty;
                bool errorLogContributed = false;
                bool minidumpContributed = false;

                if (folder.hasErrorLog)
                {
                    TryParseErrorLogSummary(
                        folder.errorLogPath,
                        gameInstallDir,
                        out code,
                        out module,
                        out moduleOrigin,
                        out moduleHash,
                        out crashReason);
                    errorLogContributed =
                        !string.Equals(code, "unknown", StringComparison.Ordinal) ||
                        !string.Equals(module, "unknown", StringComparison.Ordinal) ||
                        !string.Equals(crashReason, "unknown", StringComparison.Ordinal);
                }

                bool dumpAttempted = false;
                CrashSentinelMinidumpSummary dumpSummary = default;
                if (folder.hasDump)
                {
                    dumpAttempted = true;
                    if (TryParseWindowsMinidumpSummary(folder.dumpPath, gameInstallDir, out dumpSummary))
                    {
                        bool exceptionCodeCompatible =
                            string.Equals(code, "unknown", StringComparison.Ordinal) ||
                            string.Equals(code, dumpSummary.ExceptionCode, StringComparison.Ordinal);

                        if (string.Equals(code, "unknown", StringComparison.Ordinal) &&
                            !string.Equals(dumpSummary.ExceptionCode, "unknown", StringComparison.Ordinal))
                        {
                            code = dumpSummary.ExceptionCode;
                            minidumpContributed = true;
                        }

                        if (exceptionCodeCompatible &&
                            string.Equals(crashReason, "unknown", StringComparison.Ordinal) &&
                            !string.Equals(dumpSummary.CrashReason, "unknown", StringComparison.Ordinal))
                        {
                            crashReason = dumpSummary.CrashReason;
                            minidumpContributed = true;
                        }

                        bool moduleCameFromDump = false;
                        if (string.Equals(module, "unknown", StringComparison.Ordinal) &&
                            !string.Equals(dumpSummary.ModuleName, "unknown", StringComparison.Ordinal))
                        {
                            module = dumpSummary.ModuleName;
                            moduleOrigin = dumpSummary.ModuleOrigin;
                            moduleHash = dumpSummary.ModuleHash;
                            moduleCameFromDump = true;
                            minidumpContributed = true;
                        }

                        if (exceptionCodeCompatible && !string.IsNullOrEmpty(dumpSummary.AccessKind))
                        {
                            accessKind = dumpSummary.AccessKind;
                            minidumpContributed = true;
                        }

                        bool sameModule;
                        if (moduleCameFromDump)
                        {
                            sameModule = true;
                        }
                        else if (!string.IsNullOrEmpty(moduleHash) && !string.IsNullOrEmpty(dumpSummary.ModuleHash))
                        {
                            sameModule = string.Equals(moduleHash, dumpSummary.ModuleHash, StringComparison.Ordinal);
                        }
                        else
                        {
                            bool comparableNames =
                                !string.IsNullOrEmpty(module) &&
                                !string.Equals(module, "unknown", StringComparison.Ordinal) &&
                                !string.Equals(module, "other-module", StringComparison.Ordinal) &&
                                !string.IsNullOrEmpty(dumpSummary.ModuleName) &&
                                !string.Equals(dumpSummary.ModuleName, "unknown", StringComparison.Ordinal) &&
                                !string.Equals(dumpSummary.ModuleName, "other-module", StringComparison.Ordinal);
                            sameModule = comparableNames &&
                                string.Equals(module, dumpSummary.ModuleName, StringComparison.OrdinalIgnoreCase);
                        }
                        if (sameModule)
                        {
                            if (!string.IsNullOrEmpty(dumpSummary.ModuleVersion))
                            {
                                moduleVersion = dumpSummary.ModuleVersion;
                                minidumpContributed = true;
                            }

                            if (!string.IsNullOrEmpty(dumpSummary.ModuleRva))
                            {
                                moduleRva = dumpSummary.ModuleRva;
                                minidumpContributed = true;
                            }
                        }
                    }
                }

                string summarySource = (errorLogContributed, minidumpContributed) switch
                {
                    (true, true) => "error_log+minidump",
                    (true, false) => "error_log",
                    (false, true) => "minidump",
                    _ => "none"
                };

                string parseStatus;
                if (errorLogContributed)
                {
                    parseStatus = !string.Equals(code, "unknown", StringComparison.Ordinal) &&
                                  !string.Equals(module, "unknown", StringComparison.Ordinal)
                        ? "ok"
                        : "partial";
                }
                else if (dumpAttempted)
                {
                    parseStatus = dumpSummary.ParseStatus;
                }
                else
                {
                    parseStatus = "unavailable";
                }

                upgrades[ownerIndex] = new CrashSentinelNativeSummary(
                    true,
                    folder.name,
                    folder.lastWriteUtc,
                    folder.hasDump,
                    folder.hasErrorLog,
                    code,
                    module,
                    moduleOrigin,
                    moduleHash,
                    crashReason,
                    summarySource,
                    parseStatus,
                    accessKind,
                    moduleVersion,
                    moduleRva);
            }
        }

        private static bool TryLoadNativeCrashLedger(
            string path,
            string expectedRootHash,
            out List<NativeLedgerEntry> entries)
        {
            entries = new List<NativeLedgerEntry>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return true;

            FileReadStatus status = TryReadBoundedUtf8(path, out string json);
            if (status != FileReadStatus.Ok)
                return false;

            try
            {
                NativeCrashLedger ledger = JsonUtility.FromJson<NativeCrashLedger>(json);
                if (ledger == null || ledger.schema != 1 || ledger.entries == null)
                    return false;
                if (!string.Equals(ledger.rootHash, expectedRootHash, StringComparison.Ordinal))
                    return true;

                foreach (NativeLedgerEntry entry in ledger.entries)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.folder))
                        continue;
                    string owner = entry.ownerEventId ?? string.Empty;
                    if (owner.Length > 0 && !TryMatchCrashEventId(owner, out _, out _))
                        return false;
                    entries.Add(new NativeLedgerEntry { folder = entry.folder, ownerEventId = owner });
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsAllowlistedModule(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return false;
            if (AllowlistedFaultModules.Contains(fileName))
                return true;
            Func<string, bool> predicate = ActiveOptions.AdditionalAllowlistedModulePredicate;
            if (predicate != null)
            {
                try { return predicate(fileName); }
                catch { return false; }
            }
            return false;
        }

        private static string ExtractFaultModuleCandidate(string header)
        {
            Match causedMatch = ErrorLogCausedModuleRegex.Match(header);
            string causedPath = causedMatch.Success ? causedMatch.Groups[1].Value.Trim().Trim('"') : string.Empty;

            Match inModuleMatch = ErrorLogInModuleRegex.Match(header);
            string inModulePath = inModuleMatch.Success ? inModuleMatch.Groups[1].Value.Trim().Trim('"') : string.Empty;

            if (HasDirectorySeparator(causedPath))
                return causedPath;
            if (HasDirectorySeparator(inModulePath) &&
                (string.IsNullOrEmpty(causedPath) ||
                 string.Equals(ExtractFileName(causedPath), ExtractFileName(inModulePath), StringComparison.OrdinalIgnoreCase)))
            {
                return inModulePath;
            }
            if (!string.IsNullOrEmpty(causedPath))
                return causedPath;
            if (!string.IsNullOrEmpty(inModulePath))
                return inModulePath;

            Match inlineMatch = ErrorLogModuleRegex.Match(header);
            return inlineMatch.Success ? inlineMatch.Groups[1].Value.Trim().Trim('"') : string.Empty;
        }

        private static string ClassifyFaultModuleOrigin(string dirPath, string fileName, string gameInstallDir)
        {
            string normalizedDir = NormalizeDirSlashes(dirPath);
            if (string.IsNullOrEmpty(normalizedDir))
                return IsAllowlistedModule(fileName) ? "allowlisted" : "unknown";

            string normalizedGameDir = NormalizeDirSlashes(gameInstallDir);
            if (!string.IsNullOrEmpty(normalizedGameDir) &&
                (normalizedDir.Equals(normalizedGameDir, StringComparison.OrdinalIgnoreCase) ||
                 normalizedDir.StartsWith(normalizedGameDir + "/", StringComparison.OrdinalIgnoreCase)))
            {
                return "game-dir";
            }

            if (TryClassifyLiveWindowsDir(normalizedDir, out string liveWindowsOrigin))
                return liveWindowsOrigin;

            string withoutDrive = StripDrivePrefix(normalizedDir);
            string rooted = "/" + withoutDrive.Trim('/') + "/";

            if (rooted.StartsWith("/windows/", StringComparison.OrdinalIgnoreCase))
            {
                string rel = rooted.Substring("/windows/".Length);
                if (TryClassifyWindowsRelative(rel, out string windowsOrigin))
                    return windowsOrigin;
            }

            if (rooted.StartsWith("/users/", StringComparison.OrdinalIgnoreCase) ||
                rooted.StartsWith("/home/", StringComparison.OrdinalIgnoreCase) ||
                rooted.StartsWith("/documents and settings/", StringComparison.OrdinalIgnoreCase) ||
                rooted.IndexOf("/appdata/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "user-dir";
            }

            if (rooted.StartsWith("/program files (x86)/steam/", StringComparison.OrdinalIgnoreCase) ||
                rooted.StartsWith("/program files/steam/", StringComparison.OrdinalIgnoreCase) ||
                rooted.IndexOf("/steamlibrary/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rooted.IndexOf("/steamapps/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "steam";
            }

            if (rooted.StartsWith("/program files/", StringComparison.OrdinalIgnoreCase) ||
                rooted.StartsWith("/program files (x86)/", StringComparison.OrdinalIgnoreCase) ||
                rooted.StartsWith("/programdata/", StringComparison.OrdinalIgnoreCase))
            {
                return "program-files";
            }

            return IsAllowlistedModule(fileName) ? "allowlisted" : "unknown";
        }

        private static bool TryClassifyLiveWindowsDir(string normalizedDir, out string origin)
        {
            origin = null;
            try
            {
                string windowsDir = NormalizeDirSlashes(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                if (string.IsNullOrEmpty(windowsDir) ||
                    !normalizedDir.StartsWith(windowsDir + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string rel = normalizedDir.Substring(windowsDir.Length + 1) + "/";
                return TryClassifyWindowsRelative(rel, out origin);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryClassifyWindowsRelative(string relDirWithTrailingSlash, out string origin)
        {
            origin = null;
            if (string.IsNullOrEmpty(relDirWithTrailingSlash))
                return false;

            if (relDirWithTrailingSlash.StartsWith("system32/driverstore/", StringComparison.OrdinalIgnoreCase) ||
                relDirWithTrailingSlash.StartsWith("syswow64/driverstore/", StringComparison.OrdinalIgnoreCase) ||
                relDirWithTrailingSlash.StartsWith("system32/drivers/", StringComparison.OrdinalIgnoreCase) ||
                relDirWithTrailingSlash.StartsWith("syswow64/drivers/", StringComparison.OrdinalIgnoreCase))
            {
                origin = "windows-driver";
                return true;
            }

            foreach (string subDir in TrustedWindowsSubDirs)
            {
                if (relDirWithTrailingSlash.StartsWith(subDir, StringComparison.OrdinalIgnoreCase))
                {
                    origin = "windows-system";
                    return true;
                }
            }

            return false;
        }

        private static bool IsTrustedModuleOrigin(string origin) =>
            string.Equals(origin, "windows-system", StringComparison.Ordinal) ||
            string.Equals(origin, "windows-driver", StringComparison.Ordinal) ||
            string.Equals(origin, "game-dir", StringComparison.Ordinal);

        private static bool IsSafeTrustedModuleName(string fileName) =>
            !string.IsNullOrWhiteSpace(fileName) &&
            fileName[0] != '.' &&
            !fileName.Contains("..", StringComparison.Ordinal) &&
            SafeModuleFileNameRegex.IsMatch(fileName);

        private static string ClassifyErrorLogReason(string rawReason, string normalizedHexCode)
        {
            if (!string.IsNullOrWhiteSpace(rawReason))
            {
                string text = rawReason.Trim().ToLowerInvariant();
                if (text.Contains("access violation", StringComparison.Ordinal)) return "access-violation";
                if (text.Contains("stack overflow", StringComparison.Ordinal)) return "stack-overflow";
                if (text.Contains("illegal instruction", StringComparison.Ordinal)) return "illegal-instruction";
                if (text.Contains("in page error", StringComparison.Ordinal)) return "in-page-error";
                if (text.Contains("integer divide", StringComparison.Ordinal) || text.Contains("int divide", StringComparison.Ordinal)) return "int-divide-by-zero";
                if (text.Contains("breakpoint", StringComparison.Ordinal)) return "breakpoint";
                if (text.Contains("c++ exception", StringComparison.Ordinal)) return "cpp-exception";
                if (text.Contains("float", StringComparison.Ordinal)) return "float-exception";
                if (text.Contains("privileged instruction", StringComparison.Ordinal)) return "privileged-instruction";
                if (text.Contains("bounds exceeded", StringComparison.Ordinal)) return "bounds-exceeded";
                if (text.Contains("guard page", StringComparison.Ordinal)) return "guard-page";
                if (text.Contains("noncontinuable", StringComparison.Ordinal)) return "noncontinuable";
                if (text.Contains("misalignment", StringComparison.Ordinal)) return "misalignment";
                if (text.Contains("buffer overrun", StringComparison.Ordinal)) return "stack-buffer-overrun";
                if (text.Contains("heap corruption", StringComparison.Ordinal)) return "heap-corruption";

                string fromCode = MapExceptionCodeToReason(normalizedHexCode);
                return fromCode != "unknown" ? fromCode : "other";
            }

            return MapExceptionCodeToReason(normalizedHexCode);
        }

        internal static string MapExceptionCodeToReason(string normalizedHexCode)
        {
            switch (normalizedHexCode)
            {
                case "0xc0000005": return "access-violation";
                case "0xc00000fd": return "stack-overflow";
                case "0xc000001d": return "illegal-instruction";
                case "0xc0000006": return "in-page-error";
                case "0xc0000094": return "int-divide-by-zero";
                case "0x80000003": return "breakpoint";
                case "0xe06d7363": return "cpp-exception";
                case "0xc0000096": return "privileged-instruction";
                case "0xc000008c": return "bounds-exceeded";
                case "0x80000001": return "guard-page";
                case "0xc0000025": return "noncontinuable";
                case "0x80000002": return "misalignment";
                case "0xc0000409": return "stack-buffer-overrun";
                case "0xc0000374": return "heap-corruption";
                case "0x887a0005":
                case "0x887a0006":
                case "0x887a0007":
                    return "dxgi-device-removed";
                default:
                    return "unknown";
            }
        }

        private static List<DirectoryInfo> EnumerateCandidateCrashDirectories(string root, out bool complete)
        {
            complete = false;
            var directories = new List<DirectoryInfo>();
            if (string.IsNullOrWhiteSpace(root))
                return directories;

            try
            {
                var rootDir = new DirectoryInfo(root);
                if (rootDir.Parent == null)
                    return directories;

                if (!rootDir.Exists)
                {
                    if (!rootDir.Parent.Exists || HasReparseAncestor(rootDir.Parent))
                        return directories;

                    int parentScanned = 0;
                    foreach (DirectoryInfo sibling in rootDir.Parent.EnumerateDirectories())
                    {
                        if (++parentScanned > 512)
                            return directories;
                        if (string.Equals(sibling.Name, rootDir.Name, StringComparison.OrdinalIgnoreCase))
                            return directories;
                    }

                    complete = true;
                    return directories;
                }

                if (HasReparseAncestor(rootDir))
                    return directories;

                int scanned = 0;
                foreach (DirectoryInfo child in rootDir.EnumerateDirectories())
                {
                    if (scanned++ >= MaxNativeReportDirectories)
                        return directories;

                    if ((child.Attributes & FileAttributes.ReparsePoint) == 0)
                        directories.Add(child);
                }

                complete = true;
            }
            catch
            {
                complete = false;
            }

            return directories;
        }

        private static string ComputeLocalRootHash(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                return string.Empty;
            try
            {
                string full = Path.GetFullPath(root).TrimEnd('\\', '/').ToLowerInvariant();
                using var sha = SHA256.Create();
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(full));
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                    hex.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ResolveWindowsNativeCrashRoot()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            try
            {
                string defaultReportRoot = Path.Combine(
                    Path.GetTempPath(),
                    Application.companyName,
                    Application.productName,
                    "Crashes");
                return ResolveWindowsReportRoot(
                    UnityEngine.Windows.CrashReporting.crashReportFolder,
                    defaultReportRoot);
            }
            catch
            {
                return null;
            }
#else
            return null;
#endif
        }

        private static string ResolveGameInstallDir()
        {
            if (!string.IsNullOrEmpty(gameInstallDirOverrideForTests))
                return gameInstallDirOverrideForTests;
            if (Application.isEditor)
                return string.Empty;
            try
            {
                string dataPath = Application.dataPath;
                if (!string.IsNullOrEmpty(dataPath))
                {
                    string parent = Path.GetDirectoryName(dataPath.TrimEnd('\\', '/'));
                    if (!string.IsNullOrEmpty(parent))
                        return parent;
                }
                return AppContext.BaseDirectory ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsSafeRegularFile(FileInfo file)
        {
            file.Refresh();
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length > 0;
        }

        private static bool HasReparseAncestor(DirectoryInfo directory)
        {
            try
            {
                for (DirectoryInfo current = directory; current != null; current = current.Parent)
                {
                    if (!current.Exists || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool HasDirectorySeparator(string path) =>
            !string.IsNullOrEmpty(path) && (path.IndexOf('\\') >= 0 || path.IndexOf('/') >= 0);

        private static string ExtractFileName(string pathOrName)
        {
            if (string.IsNullOrWhiteSpace(pathOrName))
                return string.Empty;
            string normalized = pathOrName.Trim().Trim('"').Replace('\\', '/');
            int lastSlash = normalized.LastIndexOf('/');
            return lastSlash >= 0 ? normalized.Substring(lastSlash + 1) : normalized;
        }

        private static string NormalizeDirSlashes(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath))
                return string.Empty;

            string raw = dirPath.Trim().Trim('"').Replace('\\', '/');
            if (raw.StartsWith("//?/", StringComparison.Ordinal) ||
                raw.StartsWith("//./", StringComparison.Ordinal))
            {
                string afterDevicePrefix = raw.Substring(4);
                // Only allow extended local drive paths (\\?\C:\...); fail closed on \\?\UNC\... and device namespaces.
                if (afterDevicePrefix.Length < 3 ||
                    !((afterDevicePrefix[0] >= 'a' && afterDevicePrefix[0] <= 'z') ||
                      (afterDevicePrefix[0] >= 'A' && afterDevicePrefix[0] <= 'Z')) ||
                    afterDevicePrefix[1] != ':' ||
                    afterDevicePrefix[2] != '/')
                {
                    return string.Empty;
                }
                raw = afterDevicePrefix;
            }
            else if (raw.StartsWith("//", StringComparison.Ordinal))
            {
                // Fail closed on UNC network paths (\\server\share\...) so traversal cannot map to local trusted roots.
                return string.Empty;
            }

            string prefix = string.Empty;
            string rest = raw;
            if (rest.Length >= 2 &&
                ((rest[0] >= 'a' && rest[0] <= 'z') || (rest[0] >= 'A' && rest[0] <= 'Z')) &&
                rest[1] == ':')
            {
                // Fail closed on drive-relative paths (e.g. C:Games\POB without leading separator).
                if (rest.Length < 3 || rest[2] != '/')
                    return string.Empty;
                prefix = rest.Substring(0, 3);
                rest = rest.Substring(3);
            }
            else if (rest.StartsWith("/", StringComparison.Ordinal))
            {
                prefix = "/";
                rest = rest.Substring(1);
            }

            string[] parts = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var stack = new List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (string.Equals(part, ".", StringComparison.Ordinal))
                    continue;
                if (string.Equals(part, "..", StringComparison.Ordinal))
                {
                    if (stack.Count == 0)
                        return string.Empty; // Fail closed when traversal climbs past root.
                    stack.RemoveAt(stack.Count - 1);
                    continue;
                }
                stack.Add(part);
            }

            if (stack.Count == 0)
                return string.Empty;

            string joined = string.Join("/", stack);
            if (string.IsNullOrEmpty(prefix))
                return joined;
            return prefix + joined;
        }

        private static string StripDrivePrefix(string normalizedPath)
        {
            if (normalizedPath.Length >= 2 &&
                ((normalizedPath[0] >= 'a' && normalizedPath[0] <= 'z') ||
                 (normalizedPath[0] >= 'A' && normalizedPath[0] <= 'Z')) &&
                normalizedPath[1] == ':')
            {
                return normalizedPath.Substring(2);
            }
            return normalizedPath;
        }
    }
}
