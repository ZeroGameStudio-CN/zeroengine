using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Leaderboards.Catalog
{
    public sealed class LeaderboardCatalogCache
    {
        private readonly object gate = new();
        private readonly ILeaderboardCatalogTransport transport;
        private readonly ILeaderboardCatalogStore store;
        private readonly Func<long> utcNowUnix;
        private readonly CancellationToken lifetimeCancellation;

        private LeaderboardCatalogSnapshot current;
        private string currentETag;
        private long lastFetchedAtUnix;
        private Dictionary<string, LeaderboardCatalogEntry> slotIndex = new(StringComparer.Ordinal);
        private Dictionary<string, LeaderboardCatalogEntry> logicalBoardIndex = new(StringComparer.Ordinal);
        private Task<LeaderboardCatalogRefreshOutcome> inflightRefresh;

        public string Endpoint { get; }
        public string Channel { get; }
        public LeaderboardCatalogIsolationPolicy Isolation { get; }

        public LeaderboardCatalogCache(
            string endpoint,
            string channel,
            LeaderboardCatalogIsolationPolicy isolation,
            ILeaderboardCatalogTransport transport,
            ILeaderboardCatalogStore store = null,
            Func<long> utcNowUnix = null,
            CancellationToken lifetimeCancellation = default)
        {
            Isolation = isolation ?? throw new ArgumentNullException(nameof(isolation));
            Endpoint = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(endpoint);
            if (string.IsNullOrEmpty(Endpoint))
                throw new ArgumentException("Endpoint must be a valid https:// URL.", nameof(endpoint));
            if (!isolation.MatchesEndpoint(Endpoint, channel))
                throw new ArgumentException("Endpoint and channel do not match the declared isolation policy.", nameof(channel));
            Channel = channel;
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            this.store = store;
            this.utcNowUnix = utcNowUnix ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            this.lifetimeCancellation = lifetimeCancellation;
        }

        public LeaderboardCatalogSnapshot Current
        {
            get { lock (gate) return current; }
        }

        public string CurrentETag
        {
            get { lock (gate) return currentETag; }
        }

        public long LastFetchedAtUnix
        {
            get { lock (gate) return lastFetchedAtUnix; }
        }

        public bool IsStale() => IsStale(utcNowUnix());

        public bool IsStale(long nowUnix)
        {
            lock (gate)
            {
                return IsStaleLocked(nowUnix);
            }
        }

        public bool LoadFromStore()
        {
            if (store == null) return false;
            var record = store.Load(Endpoint, Channel);
            if (record == null || !LeaderboardCatalogValidator.TryValidate(record.Snapshot, Channel, Isolation, out _))
                return false;
            lock (gate)
            {
                if (current != null) return true;
                ApplySnapshotLocked(record.Snapshot, record.ETag, record.FetchedAtUnix);
                return true;
            }
        }

        public bool TryGetSlot(string slot, out LeaderboardCatalogEntry entry)
        {
            entry = null;
            if (string.IsNullOrEmpty(slot)) return false;
            lock (gate)
                return slotIndex.TryGetValue(slot, out entry);
        }

        public bool TryGetByLogicalBoard(string logicalBoard, out LeaderboardCatalogEntry entry)
        {
            entry = null;
            if (string.IsNullOrEmpty(logicalBoard)) return false;
            lock (gate)
                return logicalBoardIndex.TryGetValue(logicalBoard, out entry);
        }

        // Read routing allows last-known-good validated snapshots even when stale (offline readability).
        public CatalogRouteResolution ResolveReadSlot(string slot)
        {
            if (string.IsNullOrEmpty(slot))
                return CatalogRouteResolution.NoDecision();
            lock (gate)
            {
                if (current == null || !slotIndex.TryGetValue(slot, out var entry))
                    return CatalogRouteResolution.NoDecision();
                return CatalogRouteResolution.Resolved(BuildRouteLocked(entry));
            }
        }

        public CatalogRouteResolution ResolveReadBoard(string logicalBoard)
        {
            if (string.IsNullOrEmpty(logicalBoard))
                return CatalogRouteResolution.NoDecision();
            lock (gate)
            {
                if (current == null || !logicalBoardIndex.TryGetValue(logicalBoard, out var entry))
                    return CatalogRouteResolution.NoDecision();
                return CatalogRouteResolution.Resolved(BuildRouteLocked(entry));
            }
        }

        // Write routing requires a FRESH validated snapshot; stale or unmanaged slots yield NoDecision (never write permission).
        public CatalogRouteResolution ResolveWritableSlot(string slot)
        {
            if (string.IsNullOrEmpty(slot))
                return CatalogRouteResolution.NoDecision();
            long now = utcNowUnix();
            lock (gate)
            {
                if (current == null || IsStaleLocked(now))
                    return CatalogRouteResolution.NoDecision();
                if (!current.AcceptNewRuns)
                    return CatalogRouteResolution.Denied("ranked_unavailable");
                if (!slotIndex.TryGetValue(slot, out var entry))
                    return CatalogRouteResolution.NoDecision();
                if (entry.ReadonlyArchive || !entry.Writable || string.IsNullOrEmpty(entry.SubmitBoard))
                    return CatalogRouteResolution.Denied("board_unavailable");
                return CatalogRouteResolution.Resolved(BuildRouteLocked(entry));
            }
        }

        public CatalogRouteResolution ResolveWritableLogicalBoard(string logicalBoard)
        {
            if (string.IsNullOrEmpty(logicalBoard))
                return CatalogRouteResolution.NoDecision();
            long now = utcNowUnix();
            lock (gate)
            {
                if (current == null || IsStaleLocked(now))
                    return CatalogRouteResolution.NoDecision();
                if (!current.AcceptNewRuns)
                    return CatalogRouteResolution.Denied("ranked_unavailable");
                if (!logicalBoardIndex.TryGetValue(logicalBoard, out var entry))
                    return CatalogRouteResolution.NoDecision();
                if (entry.ReadonlyArchive || !entry.Writable || string.IsNullOrEmpty(entry.SubmitBoard))
                    return CatalogRouteResolution.Denied("board_unavailable");
                return CatalogRouteResolution.Resolved(BuildRouteLocked(entry));
            }
        }

        public Task<LeaderboardCatalogRefreshOutcome> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<LeaderboardCatalogRefreshOutcome>(cancellationToken);

            TaskCompletionSource<LeaderboardCatalogRefreshOutcome> ownerTcs = null;
            Task<LeaderboardCatalogRefreshOutcome> sharedTask;
            lock (gate)
            {
                long now = utcNowUnix();
                if (!force && current != null && !IsStaleLocked(now))
                    return Task.FromResult(LeaderboardCatalogRefreshOutcome.CachedFresh(current.Revision));

                if (inflightRefresh == null)
                {
                    ownerTcs = new TaskCompletionSource<LeaderboardCatalogRefreshOutcome>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    inflightRefresh = ownerTcs.Task;
                }
                sharedTask = inflightRefresh;
            }

            if (ownerTcs != null)
                _ = CompleteRefreshAsync(ownerTcs);

            if (!cancellationToken.CanBeCanceled)
                return sharedTask;
            return WaitWithCallerCancellationAsync(sharedTask, cancellationToken);
        }

        private async Task CompleteRefreshAsync(TaskCompletionSource<LeaderboardCatalogRefreshOutcome> tcs)
        {
            LeaderboardCatalogRefreshOutcome outcome;
            try
            {
                outcome = await RunRefreshInternalAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                outcome = LeaderboardCatalogRefreshOutcome.Failed("transport_exception");
            }
            lock (gate)
            {
                if (ReferenceEquals(inflightRefresh, tcs.Task))
                    inflightRefresh = null;
            }
            tcs.TrySetResult(outcome);
        }

        private async Task<LeaderboardCatalogRefreshOutcome> RunRefreshInternalAsync()
        {
            try
            {
                string etagToSend;
                bool hasCachedEntity;
                lock (gate)
                {
                    hasCachedEntity = current != null;
                    etagToSend = hasCachedEntity && LeaderboardCatalogValidator.IsValidSingleEntityTag(currentETag)
                        ? currentETag
                        : null;
                }

                var result = await transport.FetchCatalogAsync(Channel, etagToSend, lifetimeCancellation).ConfigureAwait(false);

                // Defensive retry: 304 without a valid matching local entity unconditionally retries once without ETag.
                if (result != null && result.Status == LeaderboardCatalogFetchStatus.NotModified)
                {
                    bool mismatched304 = !hasCachedEntity || etagToSend == null ||
                        (!string.IsNullOrEmpty(result.ETag) && !LeaderboardCatalogValidator.EntityTagsEqualWeak(result.ETag, etagToSend));
                    if (mismatched304)
                    {
                        result = await transport.FetchCatalogAsync(Channel, null, lifetimeCancellation).ConfigureAwait(false);
                    }
                }

                if (result == null)
                    return LeaderboardCatalogRefreshOutcome.Failed("null_fetch_result");

                long fetchedAt = utcNowUnix();

                if (result.Status == LeaderboardCatalogFetchStatus.NotModified)
                {
                    LeaderboardCatalogCacheRecord toPersist = null;
                    string revision;
                    lock (gate)
                    {
                        if (current == null || !LeaderboardCatalogValidator.IsValidSingleEntityTag(currentETag))
                            return LeaderboardCatalogRefreshOutcome.Failed("unexpected_not_modified", result.HttpStatus);
                        string renewedETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(result.ETag)
                            ? result.ETag
                            : currentETag;
                        currentETag = renewedETag;
                        lastFetchedAtUnix = fetchedAt;
                        revision = current.Revision;
                        if (store != null && fetchedAt > 0)
                            toPersist = new LeaderboardCatalogCacheRecord(
                                LeaderboardCatalogCacheRecord.CurrentFormatVersion, Endpoint, Channel, renewedETag, fetchedAt, current);
                    }
                    TryPersist(toPersist);
                    return LeaderboardCatalogRefreshOutcome.RefreshedNotModified(revision, result.HttpStatus);
                }

                if (result.Status == LeaderboardCatalogFetchStatus.Updated)
                {
                    LeaderboardCatalogSnapshot parsed;
                    string reason;
                    if (result.Snapshot != null)
                    {
                        parsed = result.Snapshot;
                        if (!LeaderboardCatalogValidator.TryValidate(parsed, Channel, Isolation, out reason))
                            return LeaderboardCatalogRefreshOutcome.Failed("invalid_catalog_" + reason, result.HttpStatus);
                    }
                    else if (!string.IsNullOrEmpty(result.RawJson))
                    {
                        if (!LeaderboardCatalogValidator.TryParseAndValidate(result.RawJson, Channel, Isolation, out parsed, out reason))
                            return LeaderboardCatalogRefreshOutcome.Failed("invalid_catalog_" + reason, result.HttpStatus);
                    }
                    else
                    {
                        return LeaderboardCatalogRefreshOutcome.Failed("invalid_catalog_empty", result.HttpStatus);
                    }

                    string safeETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(result.ETag) ? result.ETag : null;
                    LeaderboardCatalogCacheRecord toPersist = null;
                    lock (gate)
                    {
                        ApplySnapshotLocked(parsed, safeETag, fetchedAt);
                        if (store != null && fetchedAt > 0)
                            toPersist = new LeaderboardCatalogCacheRecord(
                                LeaderboardCatalogCacheRecord.CurrentFormatVersion, Endpoint, Channel, safeETag, fetchedAt, parsed);
                    }
                    TryPersist(toPersist);
                    return LeaderboardCatalogRefreshOutcome.Updated(parsed.Revision, result.HttpStatus);
                }

                return LeaderboardCatalogRefreshOutcome.Failed(result.Reason, result.HttpStatus);
            }
            catch (OperationCanceledException)
            {
                return LeaderboardCatalogRefreshOutcome.Failed("cancelled");
            }
            catch (Exception)
            {
                return LeaderboardCatalogRefreshOutcome.Failed("transport_exception");
            }
        }

        private static async Task<LeaderboardCatalogRefreshOutcome> WaitWithCallerCancellationAsync(
            Task<LeaderboardCatalogRefreshOutcome> sharedTask,
            CancellationToken callerToken)
        {
            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (callerToken.Register(static state => ((TaskCompletionSource<bool>)state).TrySetResult(true), cancelTcs))
            {
                var finished = await Task.WhenAny(sharedTask, cancelTcs.Task).ConfigureAwait(false);
                if (finished == sharedTask)
                    return await sharedTask.ConfigureAwait(false);
                throw new OperationCanceledException(callerToken);
            }
        }

        private bool IsStaleLocked(long nowUnix)
        {
            if (current == null || lastFetchedAtUnix <= 0)
                return true;
            // Future timestamp (clock skew) must never extend write authorization.
            if (lastFetchedAtUnix > nowUnix)
                return true;
            return nowUnix - lastFetchedAtUnix >= current.TtlSeconds;
        }

        private CatalogResolvedRoute BuildRouteLocked(LeaderboardCatalogEntry entry) =>
            new(
                Endpoint,
                Isolation.DeploymentId,
                Channel,
                entry.Slot,
                entry.LogicalBoard,
                entry.SubmitBoard,
                entry.ReadBoard,
                entry.Order,
                current.Revision,
                entry.Writable,
                entry.ReadonlyArchive);

        private void ApplySnapshotLocked(LeaderboardCatalogSnapshot snapshot, string etag, long fetchedAtUnix)
        {
            var slots = new Dictionary<string, LeaderboardCatalogEntry>(snapshot.Entries.Count, StringComparer.Ordinal);
            var logicals = new Dictionary<string, LeaderboardCatalogEntry>(snapshot.Entries.Count, StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Entries.Count; i++)
            {
                var entry = snapshot.Entries[i];
                slots[entry.Slot] = entry;
                if (!logicals.ContainsKey(entry.LogicalBoard))
                    logicals[entry.LogicalBoard] = entry;
            }
            current = snapshot;
            currentETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(etag) ? etag : null;
            lastFetchedAtUnix = fetchedAtUnix;
            slotIndex = slots;
            logicalBoardIndex = logicals;
        }

        private void TryPersist(LeaderboardCatalogCacheRecord record)
        {
            if (store == null || record == null) return;
            try { store.Save(record); }
            catch (Exception) { /* Disk cache failure never breaks live catalog use. */ }
        }
    }
}
