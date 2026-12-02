using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Leaderboards.Catalog
{
    public static class LeaderboardCatalogChannel
    {
        public const string Production = "production";
        public const string Test = "test";

        public static bool IsValid(string channel) =>
            string.Equals(channel, Production, StringComparison.Ordinal) ||
            string.Equals(channel, Test, StringComparison.Ordinal);

        // Opt-in helper for Steam games: empty or exact "public" selects production; null or any beta selects test.
        public static string ResolveFromSteamBranch(string steamBranch) =>
            steamBranch != null &&
            (steamBranch.Length == 0 || string.Equals(steamBranch, "public", StringComparison.Ordinal))
                ? Production
                : Test;
    }

    public enum CatalogIsolationMode
    {
        SharedBackendNamespace,
        DedicatedDeployment
    }

    public sealed class CatalogChannelDeploymentBinding
    {
        public string Channel { get; }
        public string OriginBasePath { get; }
        public string BackendNamespace { get; }

        public CatalogChannelDeploymentBinding(string channel, string originBasePath, string backendNamespace)
        {
            if (!LeaderboardCatalogChannel.IsValid(channel))
                throw new ArgumentException("Channel must be 'production' or 'test'.", nameof(channel));
            OriginBasePath = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(originBasePath);
            if (string.IsNullOrEmpty(OriginBasePath))
                throw new ArgumentException("OriginBasePath must be a valid https:// origin/base path without userinfo, query, or fragment.", nameof(originBasePath));
            if (string.IsNullOrEmpty(backendNamespace) || !LeaderboardCatalogValidator.IsPrintableAscii(backendNamespace, 128))
                throw new ArgumentException("BackendNamespace must be printable ASCII (1..128 bytes).", nameof(backendNamespace));
            Channel = channel;
            BackendNamespace = backendNamespace;
        }
    }

    public sealed class LeaderboardCatalogIsolationPolicy
    {
        private readonly HashSet<string> allowedModes;
        private readonly HashSet<string> forbiddenProductionSubmitBoards;
        private readonly string[] productionForbiddenReadPrefixes;
        private readonly string[] productionForbiddenSubmitPrefixes;
        private readonly Dictionary<string, CatalogChannelDeploymentBinding> channelBindings;

        public CatalogIsolationMode Mode { get; }
        public string ProductionActiveReadPrefix { get; }
        public string TestActiveReadPrefix { get; }
        public string TestSubmitPrefix { get; }
        public string DeploymentId { get; }
        public IReadOnlyList<string> ProductionForbiddenReadPrefixes => productionForbiddenReadPrefixes;
        public IReadOnlyList<string> ProductionForbiddenSubmitPrefixes => productionForbiddenSubmitPrefixes;

        private LeaderboardCatalogIsolationPolicy(
            CatalogIsolationMode mode,
            HashSet<string> allowedModes,
            string productionActiveReadPrefix,
            string testActiveReadPrefix,
            string testSubmitPrefix,
            string[] productionForbiddenReadPrefixes,
            string[] productionForbiddenSubmitPrefixes,
            HashSet<string> forbiddenProductionSubmitBoards,
            string deploymentId,
            Dictionary<string, CatalogChannelDeploymentBinding> channelBindings)
        {
            Mode = mode;
            this.allowedModes = allowedModes;
            ProductionActiveReadPrefix = productionActiveReadPrefix ?? string.Empty;
            TestActiveReadPrefix = testActiveReadPrefix ?? string.Empty;
            TestSubmitPrefix = testSubmitPrefix ?? string.Empty;
            this.productionForbiddenReadPrefixes = productionForbiddenReadPrefixes ?? Array.Empty<string>();
            this.productionForbiddenSubmitPrefixes = productionForbiddenSubmitPrefixes ?? Array.Empty<string>();
            this.forbiddenProductionSubmitBoards = forbiddenProductionSubmitBoards ?? new HashSet<string>(StringComparer.Ordinal);
            DeploymentId = deploymentId ?? string.Empty;
            this.channelBindings = channelBindings ?? new Dictionary<string, CatalogChannelDeploymentBinding>(StringComparer.Ordinal);
        }

        public static LeaderboardCatalogIsolationPolicy SharedBackend(
            IEnumerable<string> allowedModes,
            string productionActiveReadPrefix,
            string testActiveReadPrefix,
            string testSubmitPrefix,
            IEnumerable<string> productionForbiddenReadPrefixes = null,
            IEnumerable<string> productionForbiddenSubmitPrefixes = null,
            IEnumerable<string> productionForbiddenSubmitBoards = null)
        {
            var modeSet = CopyRequiredAsciiSet(allowedModes, nameof(allowedModes), 32);
            if (string.IsNullOrEmpty(productionActiveReadPrefix) || !LeaderboardCatalogValidator.IsPrintableAscii(productionActiveReadPrefix, 64))
                throw new ArgumentException("productionActiveReadPrefix must be printable ASCII (1..64 bytes).", nameof(productionActiveReadPrefix));
            if (string.IsNullOrEmpty(testActiveReadPrefix) || !LeaderboardCatalogValidator.IsPrintableAscii(testActiveReadPrefix, 64))
                throw new ArgumentException("testActiveReadPrefix must be printable ASCII (1..64 bytes).", nameof(testActiveReadPrefix));
            if (string.IsNullOrEmpty(testSubmitPrefix) || !LeaderboardCatalogValidator.IsPrintableAscii(testSubmitPrefix, 64))
                throw new ArgumentException("testSubmitPrefix must be printable ASCII (1..64 bytes).", nameof(testSubmitPrefix));

            if (productionActiveReadPrefix.StartsWith(testActiveReadPrefix, StringComparison.Ordinal) ||
                testActiveReadPrefix.StartsWith(productionActiveReadPrefix, StringComparison.Ordinal))
                throw new ArgumentException("productionActiveReadPrefix and testActiveReadPrefix must be disjoint.");

            var forbidReadList = DeduplicatePrefixes(productionForbiddenReadPrefixes, testActiveReadPrefix, 64, nameof(productionForbiddenReadPrefixes));
            for (int i = 0; i < forbidReadList.Length; i++)
            {
                if (productionActiveReadPrefix.StartsWith(forbidReadList[i], StringComparison.Ordinal))
                    throw new ArgumentException($"productionActiveReadPrefix '{productionActiveReadPrefix}' is shadowed by forbidden prefix '{forbidReadList[i]}'.");
            }

            var forbidSubmitList = DeduplicatePrefixes(productionForbiddenSubmitPrefixes, testSubmitPrefix, 64, nameof(productionForbiddenSubmitPrefixes));
            var forbidBoards = CopyOptionalAsciiSet(productionForbiddenSubmitBoards, nameof(productionForbiddenSubmitBoards), 95);

            return new LeaderboardCatalogIsolationPolicy(
                CatalogIsolationMode.SharedBackendNamespace,
                modeSet,
                productionActiveReadPrefix,
                testActiveReadPrefix,
                testSubmitPrefix,
                forbidReadList,
                forbidSubmitList,
                forbidBoards,
                string.Empty,
                null);
        }

        public static LeaderboardCatalogIsolationPolicy DedicatedDeployment(
            string deploymentId,
            IEnumerable<string> allowedModes,
            IEnumerable<CatalogChannelDeploymentBinding> bindings,
            IEnumerable<string> productionForbiddenSubmitBoards = null)
        {
            if (string.IsNullOrEmpty(deploymentId) || !LeaderboardCatalogValidator.IsPrintableAscii(deploymentId, 64))
                throw new ArgumentException("deploymentId must be printable ASCII (1..64 bytes).", nameof(deploymentId));
            var modeSet = CopyRequiredAsciiSet(allowedModes, nameof(allowedModes), 32);
            if (bindings == null)
                throw new ArgumentNullException(nameof(bindings));

            var map = new Dictionary<string, CatalogChannelDeploymentBinding>(StringComparer.Ordinal);
            foreach (var b in bindings)
            {
                if (b == null)
                    throw new ArgumentException("Channel binding cannot be null.", nameof(bindings));
                if (map.ContainsKey(b.Channel))
                    throw new ArgumentException($"Duplicate channel binding for '{b.Channel}'.", nameof(bindings));
                map[b.Channel] = b;
            }
            if (map.Count == 0)
                throw new ArgumentException("DedicatedDeployment requires at least one channel binding.", nameof(bindings));

            if (map.TryGetValue(LeaderboardCatalogChannel.Production, out var prod) &&
                map.TryGetValue(LeaderboardCatalogChannel.Test, out var test))
            {
                if (string.Equals(prod.BackendNamespace, test.BackendNamespace, StringComparison.Ordinal))
                    throw new ArgumentException("DedicatedDeployment requires distinct BackendNamespace for production and test.");
                if (string.Equals(prod.OriginBasePath, test.OriginBasePath, StringComparison.Ordinal))
                    throw new ArgumentException("DedicatedDeployment requires distinct OriginBasePath for production and test.");
            }

            var forbidBoards = CopyOptionalAsciiSet(productionForbiddenSubmitBoards, nameof(productionForbiddenSubmitBoards), 95);
            return new LeaderboardCatalogIsolationPolicy(
                CatalogIsolationMode.DedicatedDeployment,
                modeSet,
                string.Empty,
                string.Empty,
                string.Empty,
                Array.Empty<string>(),
                Array.Empty<string>(),
                forbidBoards,
                deploymentId,
                map);
        }

        public bool IsModeAllowed(string mode) =>
            !string.IsNullOrEmpty(mode) && allowedModes.Contains(mode);

        public bool AllowsChannel(string channel)
        {
            if (!LeaderboardCatalogChannel.IsValid(channel)) return false;
            return Mode != CatalogIsolationMode.DedicatedDeployment || channelBindings.ContainsKey(channel);
        }

        public bool TryGetDeploymentBinding(string channel, out CatalogChannelDeploymentBinding binding)
        {
            binding = null;
            return Mode == CatalogIsolationMode.DedicatedDeployment &&
                   !string.IsNullOrEmpty(channel) &&
                   channelBindings.TryGetValue(channel, out binding);
        }

        public bool MatchesEndpoint(string endpoint, string channel)
        {
            string normalized = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(endpoint);
            if (string.IsNullOrEmpty(normalized) || !AllowsChannel(channel))
                return false;
            if (Mode != CatalogIsolationMode.DedicatedDeployment)
                return true;
            return channelBindings.TryGetValue(channel, out var binding) &&
                   string.Equals(binding.OriginBasePath, normalized, StringComparison.Ordinal);
        }

        public bool IsValidSubmitBoardForChannel(string submitBoard, string channel)
        {
            if (string.IsNullOrEmpty(submitBoard) || !LeaderboardCatalogValidator.IsPrintableAscii(submitBoard, 95) || !AllowsChannel(channel))
                return false;

            if (Mode == CatalogIsolationMode.DedicatedDeployment)
            {
                if (string.Equals(channel, LeaderboardCatalogChannel.Production, StringComparison.Ordinal) &&
                    forbiddenProductionSubmitBoards.Contains(submitBoard))
                    return false;
                return true;
            }

            if (string.Equals(channel, LeaderboardCatalogChannel.Production, StringComparison.Ordinal))
            {
                if (forbiddenProductionSubmitBoards.Contains(submitBoard))
                    return false;
                for (int i = 0; i < productionForbiddenSubmitPrefixes.Length; i++)
                {
                    if (submitBoard.StartsWith(productionForbiddenSubmitPrefixes[i], StringComparison.Ordinal))
                        return false;
                }
                return true;
            }

            return submitBoard.StartsWith(TestSubmitPrefix, StringComparison.Ordinal) &&
                   submitBoard.Length > TestSubmitPrefix.Length;
        }

        public bool IsValidActiveReadBoardForChannel(string readBoard, string channel)
        {
            if (string.IsNullOrEmpty(readBoard) || !LeaderboardCatalogValidator.IsPrintableAscii(readBoard, 127) || !AllowsChannel(channel))
                return false;

            if (Mode == CatalogIsolationMode.DedicatedDeployment)
                return true;

            if (string.Equals(channel, LeaderboardCatalogChannel.Production, StringComparison.Ordinal))
            {
                if (!readBoard.StartsWith(ProductionActiveReadPrefix, StringComparison.Ordinal) ||
                    readBoard.Length <= ProductionActiveReadPrefix.Length)
                    return false;
                for (int i = 0; i < productionForbiddenReadPrefixes.Length; i++)
                {
                    if (readBoard.StartsWith(productionForbiddenReadPrefixes[i], StringComparison.Ordinal))
                        return false;
                }
                return true;
            }

            return readBoard.StartsWith(TestActiveReadPrefix, StringComparison.Ordinal) &&
                   readBoard.Length > TestActiveReadPrefix.Length;
        }

        public bool IsValidArchiveReadBoardForChannel(string readBoard, string channel)
        {
            if (string.IsNullOrEmpty(readBoard) || !LeaderboardCatalogValidator.IsPrintableAscii(readBoard, 127) || !AllowsChannel(channel))
                return false;

            if (Mode == CatalogIsolationMode.DedicatedDeployment)
                return true;

            if (string.Equals(channel, LeaderboardCatalogChannel.Production, StringComparison.Ordinal))
            {
                for (int i = 0; i < productionForbiddenReadPrefixes.Length; i++)
                {
                    if (readBoard.StartsWith(productionForbiddenReadPrefixes[i], StringComparison.Ordinal))
                        return false;
                }
                return true;
            }

            return !readBoard.StartsWith(ProductionActiveReadPrefix, StringComparison.Ordinal);
        }

        private static HashSet<string> CopyRequiredAsciiSet(IEnumerable<string> items, string paramName, int maxBytes)
        {
            if (items == null) throw new ArgumentNullException(paramName);
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (string.IsNullOrEmpty(item) || !LeaderboardCatalogValidator.IsPrintableAscii(item, maxBytes))
                    throw new ArgumentException($"{paramName} contains an invalid entry.", paramName);
                set.Add(item);
            }
            if (set.Count == 0)
                throw new ArgumentException($"{paramName} must contain at least one item.", paramName);
            return set;
        }

        private static HashSet<string> CopyOptionalAsciiSet(IEnumerable<string> items, string paramName, int maxBytes)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (items == null) return set;
            foreach (var item in items)
            {
                if (string.IsNullOrEmpty(item) || !LeaderboardCatalogValidator.IsPrintableAscii(item, maxBytes))
                    throw new ArgumentException($"{paramName} contains an invalid entry.", paramName);
                set.Add(item);
            }
            return set;
        }

        private static string[] DeduplicatePrefixes(IEnumerable<string> optional, string required, int maxBytes, string paramName)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (optional != null)
            {
                foreach (var item in optional)
                {
                    if (string.IsNullOrEmpty(item) || !LeaderboardCatalogValidator.IsPrintableAscii(item, maxBytes))
                        throw new ArgumentException($"{paramName} contains an invalid prefix.", paramName);
                    if (seen.Add(item))
                        list.Add(item);
                }
            }
            if (seen.Add(required))
                list.Add(required);
            return list.ToArray();
        }
    }

    public sealed class LeaderboardCatalogEntry
    {
        private static readonly IReadOnlyDictionary<string, object> EmptyMeta =
            new ReadOnlyDictionary<string, object>(new Dictionary<string, object>(StringComparer.Ordinal));

        public string Slot { get; }
        public string Mode { get; }
        public int Season { get; }
        public string LogicalBoard { get; }
        public string SubmitBoard { get; }
        public string ReadBoard { get; }
        public bool Descending { get; }
        public bool Writable { get; }
        public bool ReadonlyArchive { get; }
        public IReadOnlyDictionary<string, object> Meta { get; }

        public LeaderboardOrder Order => Descending ? LeaderboardOrder.HigherIsBetter : LeaderboardOrder.LowerIsBetter;

        public LeaderboardCatalogEntry(
            string slot,
            string mode,
            int season,
            string logicalBoard,
            string submitBoard,
            string readBoard,
            bool descending,
            bool writable,
            bool readonlyArchive,
            IReadOnlyDictionary<string, object> meta = null)
        {
            Slot = slot ?? string.Empty;
            Mode = mode ?? string.Empty;
            Season = season;
            LogicalBoard = logicalBoard ?? string.Empty;
            SubmitBoard = submitBoard ?? string.Empty;
            ReadBoard = readBoard ?? string.Empty;
            Descending = descending;
            Writable = writable;
            ReadonlyArchive = readonlyArchive;
            Meta = FreezeMeta(meta);
        }

        internal static IReadOnlyDictionary<string, object> FreezeMeta(IReadOnlyDictionary<string, object> source)
        {
            if (source == null || source.Count == 0)
                return EmptyMeta;
            var copy = new Dictionary<string, object>(source.Count, StringComparer.Ordinal);
            foreach (var kv in source)
                copy[kv.Key] = kv.Value;
            return new ReadOnlyDictionary<string, object>(copy);
        }
    }

    public sealed class LeaderboardCatalogSnapshot
    {
        public int SchemaVersion { get; }
        public string Channel { get; }
        public string Revision { get; }
        public bool AcceptNewRuns { get; }
        public bool CollectEvidence { get; }
        public int TtlSeconds { get; }
        public string NoticeKey { get; }
        public IReadOnlyList<LeaderboardCatalogEntry> Entries { get; }
        public IReadOnlyDictionary<string, object> Meta { get; }

        public LeaderboardCatalogSnapshot(
            int schemaVersion,
            string channel,
            string revision,
            bool acceptNewRuns,
            bool collectEvidence,
            int ttlSeconds,
            string noticeKey,
            IReadOnlyList<LeaderboardCatalogEntry> entries,
            IReadOnlyDictionary<string, object> meta = null)
        {
            SchemaVersion = schemaVersion;
            Channel = channel ?? string.Empty;
            Revision = revision ?? string.Empty;
            AcceptNewRuns = acceptNewRuns;
            CollectEvidence = collectEvidence;
            TtlSeconds = ttlSeconds;
            NoticeKey = noticeKey ?? string.Empty;
            if (entries == null || entries.Count == 0)
            {
                Entries = Array.Empty<LeaderboardCatalogEntry>();
            }
            else
            {
                var copy = new LeaderboardCatalogEntry[entries.Count];
                for (int i = 0; i < entries.Count; i++)
                    copy[i] = entries[i];
                Entries = Array.AsReadOnly(copy);
            }
            Meta = LeaderboardCatalogEntry.FreezeMeta(meta);
        }
    }

    public sealed class LeaderboardCatalogCacheRecord
    {
        public const int CurrentFormatVersion = 1;

        public int FormatVersion { get; }
        public string Endpoint { get; }
        public string Channel { get; }
        public string ETag { get; }
        public long FetchedAtUnix { get; }
        public LeaderboardCatalogSnapshot Snapshot { get; }

        public LeaderboardCatalogCacheRecord(
            int formatVersion,
            string endpoint,
            string channel,
            string etag,
            long fetchedAtUnix,
            LeaderboardCatalogSnapshot snapshot)
        {
            FormatVersion = formatVersion;
            Endpoint = endpoint ?? string.Empty;
            Channel = channel ?? string.Empty;
            ETag = etag;
            FetchedAtUnix = fetchedAtUnix;
            Snapshot = snapshot;
        }
    }

    public enum LeaderboardCatalogFetchStatus
    {
        Updated,
        NotModified,
        Failed
    }

    public sealed class LeaderboardCatalogFetchResult
    {
        public LeaderboardCatalogFetchStatus Status { get; }
        public LeaderboardCatalogSnapshot Snapshot { get; }
        public string RawJson { get; }
        public string ETag { get; }
        public string Reason { get; }
        public int HttpStatus { get; }

        private LeaderboardCatalogFetchResult(
            LeaderboardCatalogFetchStatus status,
            LeaderboardCatalogSnapshot snapshot,
            string rawJson,
            string etag,
            string reason,
            int httpStatus)
        {
            Status = status;
            Snapshot = snapshot;
            RawJson = rawJson;
            ETag = etag;
            Reason = reason;
            HttpStatus = httpStatus;
        }

        public static LeaderboardCatalogFetchResult Updated(LeaderboardCatalogSnapshot snapshot, string etag, int httpStatus = 200) =>
            new(LeaderboardCatalogFetchStatus.Updated, snapshot, null, etag, null, httpStatus);

        public static LeaderboardCatalogFetchResult UpdatedRawJson(string rawJson, string etag, int httpStatus = 200) =>
            new(LeaderboardCatalogFetchStatus.Updated, null, rawJson, etag, null, httpStatus);

        public static LeaderboardCatalogFetchResult NotModified(string etag, int httpStatus = 304) =>
            new(LeaderboardCatalogFetchStatus.NotModified, null, null, etag, null, httpStatus);

        public static LeaderboardCatalogFetchResult Failed(string reason, int httpStatus = 0) =>
            new(LeaderboardCatalogFetchStatus.Failed, null, null, null, string.IsNullOrEmpty(reason) ? "fetch_failed" : reason, httpStatus);
    }

    public interface ILeaderboardCatalogTransport
    {
        Task<LeaderboardCatalogFetchResult> FetchCatalogAsync(string channel, string etag, CancellationToken cancellationToken = default);
    }

    public interface ILeaderboardCatalogStore
    {
        LeaderboardCatalogCacheRecord Load(string endpoint, string channel);
        void Save(LeaderboardCatalogCacheRecord record);
    }

    public enum LeaderboardCatalogRefreshStatus
    {
        CachedFresh,
        Updated,
        RefreshedNotModified,
        Failed,
        Skipped
    }

    public sealed class LeaderboardCatalogRefreshOutcome
    {
        public LeaderboardCatalogRefreshStatus Status { get; }
        public string Revision { get; }
        public string Reason { get; }
        public int HttpStatus { get; }

        private LeaderboardCatalogRefreshOutcome(LeaderboardCatalogRefreshStatus status, string revision, string reason, int httpStatus)
        {
            Status = status;
            Revision = revision;
            Reason = reason;
            HttpStatus = httpStatus;
        }

        public static LeaderboardCatalogRefreshOutcome CachedFresh(string revision) =>
            new(LeaderboardCatalogRefreshStatus.CachedFresh, revision, null, 0);

        public static LeaderboardCatalogRefreshOutcome Updated(string revision, int httpStatus = 200) =>
            new(LeaderboardCatalogRefreshStatus.Updated, revision, null, httpStatus);

        public static LeaderboardCatalogRefreshOutcome RefreshedNotModified(string revision, int httpStatus = 304) =>
            new(LeaderboardCatalogRefreshStatus.RefreshedNotModified, revision, null, httpStatus);

        public static LeaderboardCatalogRefreshOutcome Failed(string reason, int httpStatus = 0) =>
            new(LeaderboardCatalogRefreshStatus.Failed, null, string.IsNullOrEmpty(reason) ? "fetch_failed" : reason, httpStatus);

        public static LeaderboardCatalogRefreshOutcome Skipped(string reason) =>
            new(LeaderboardCatalogRefreshStatus.Skipped, null, string.IsNullOrEmpty(reason) ? "skipped" : reason, 0);
    }

    public enum CatalogRouteStatus
    {
        Resolved,
        NoDecision,
        Denied
    }

    public sealed class CatalogResolvedRoute
    {
        public string Endpoint { get; }
        public string DeploymentId { get; }
        public string Channel { get; }
        public string Slot { get; }
        public string LogicalBoard { get; }
        public string SubmitBoard { get; }
        public string ReadBoard { get; }
        public LeaderboardOrder Order { get; }
        public bool Descending => Order == LeaderboardOrder.HigherIsBetter;
        public string CatalogRevision { get; }
        public bool Writable { get; }
        public bool ReadonlyArchive { get; }

        public BoardRef ReadBoardRef => new(ReadBoard, Order);

        public CatalogResolvedRoute(
            string endpoint,
            string deploymentId,
            string channel,
            string slot,
            string logicalBoard,
            string submitBoard,
            string readBoard,
            LeaderboardOrder order,
            string catalogRevision,
            bool writable,
            bool readonlyArchive)
        {
            Endpoint = endpoint ?? string.Empty;
            DeploymentId = deploymentId ?? string.Empty;
            Channel = channel ?? string.Empty;
            Slot = slot ?? string.Empty;
            LogicalBoard = logicalBoard ?? string.Empty;
            SubmitBoard = submitBoard ?? string.Empty;
            ReadBoard = readBoard ?? string.Empty;
            Order = order;
            CatalogRevision = catalogRevision ?? string.Empty;
            Writable = writable;
            ReadonlyArchive = readonlyArchive;
        }
    }

    public readonly struct CatalogRouteResolution
    {
        public CatalogRouteStatus Status { get; }
        public CatalogResolvedRoute Route { get; }
        public string DenialReason { get; }

        private CatalogRouteResolution(CatalogRouteStatus status, CatalogResolvedRoute route, string denialReason)
        {
            Status = status;
            Route = route;
            DenialReason = denialReason;
        }

        public static CatalogRouteResolution Resolved(CatalogResolvedRoute route)
        {
            if (route == null) throw new ArgumentNullException(nameof(route));
            return new(CatalogRouteStatus.Resolved, route, null);
        }

        public static CatalogRouteResolution NoDecision() =>
            new(CatalogRouteStatus.NoDecision, null, null);

        public static CatalogRouteResolution Denied(string reason) =>
            new(CatalogRouteStatus.Denied, null, string.IsNullOrEmpty(reason) ? "denied" : reason);
    }
}
