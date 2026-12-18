using System;
using System.Collections.Generic;

namespace ZeroEngine.BuffSystem.Runtime
{
    /// <summary>
    /// Describes one live Buff grant acquired on a <see cref="BuffGrantRegistry{TBuffKey, TGrantor}"/>.
    /// </summary>
    public readonly struct BuffGrantRequest<TBuffKey, TGrantor>
    {
        public readonly TBuffKey BuffKey;
        public readonly string Source;
        public readonly TGrantor Grantor;
        public readonly BuffLifecycleMode Mode;
        public readonly int RequestedStacks;

        /// <summary>
        /// Optional installation identity (e.g. an effect or scope instance). When non-null,
        /// repeating <see cref="BuffGrantRegistry{TBuffKey, TGrantor}.Acquire"/> for the same
        /// <c>(BuffKey, Source, InstallationKey)</c> updates the existing live lease idempotently
        /// instead of double-counting ownership. When null, each call creates a distinct live lease.
        /// </summary>
        public readonly object InstallationKey;

        public BuffGrantRequest(
            TBuffKey buffKey,
            string source,
            TGrantor grantor = default,
            BuffLifecycleMode mode = BuffLifecycleMode.Default,
            int requestedStacks = 1,
            object installationKey = null)
        {
            if (string.IsNullOrEmpty(source))
                throw new ArgumentException("A non-empty stable grant source is required.", nameof(source));

            BuffKey = buffKey;
            Source = source;
            Grantor = grantor;
            Mode = mode;
            RequestedStacks = Math.Max(1, requestedStacks);
            InstallationKey = installationKey;
        }
    }

    /// <summary>
    /// Deterministic refill instruction emitted for a surviving <see cref="BuffLifecycleMode.ConsumableCharge"/>
    /// owner on <see cref="BuffBoundary.NewCycle"/>.
    /// </summary>
    public readonly struct BuffRefillTarget<TBuffKey, TGrantor>
    {
        public readonly TBuffKey BuffKey;
        public readonly string PrimarySource;
        public readonly TGrantor Grantor;
        public readonly int RequestedStacks;

        public BuffRefillTarget(TBuffKey buffKey, string primarySource, TGrantor grantor, int requestedStacks)
        {
            BuffKey = buffKey;
            PrimarySource = primarySource;
            Grantor = grantor;
            RequestedStacks = Math.Max(1, requestedStacks);
        }
    }

    /// <summary>
    /// Outcome passed to an optional release callback when an active <see cref="IBuffGrantLease"/> is disposed.
    /// </summary>
    public readonly struct BuffGrantReleaseResult<TBuffKey, TGrantor>
    {
        public readonly TBuffKey BuffKey;
        public readonly string Source;
        public readonly TGrantor Grantor;
        public readonly BuffLifecycleMode Mode;
        public readonly int RequestedStacks;
        public readonly bool AnyRemainingForBuff;
        public readonly bool AnyRemainingForSource;

        public BuffGrantReleaseResult(
            TBuffKey buffKey,
            string source,
            TGrantor grantor,
            BuffLifecycleMode mode,
            int requestedStacks,
            bool anyRemainingForBuff,
            bool anyRemainingForSource)
        {
            BuffKey = buffKey;
            Source = source;
            Grantor = grantor;
            Mode = mode;
            RequestedStacks = requestedStacks;
            AnyRemainingForBuff = anyRemainingForBuff;
            AnyRemainingForSource = anyRemainingForSource;
        }
    }

    /// <summary>
    /// Idempotent handle representing one live Buff grant lease.
    /// Disposing a stale or already-disposed lease is a safe no-op.
    /// </summary>
    public interface IBuffGrantLease : IDisposable
    {
        string Source { get; }
        BuffLifecycleMode Mode { get; }
        int Generation { get; }
        bool IsActive { get; }
        bool IsCurrent { get; }
    }

    /// <summary>
    /// Deterministic transition outcome returned by <see cref="BuffGrantRegistry{TBuffKey, TGrantor}.Transition"/>.
    /// Hosts apply their own rendering/pooling/modifier effects according to this plan.
    /// </summary>
    public sealed class BuffTransitionPlan<TBuffKey, TGrantor>
    {
        public BuffBoundary Boundary { get; }
        public int CycleGeneration { get; }
        public int PersistentGeneration { get; }
        public bool KeepSourcePersistent { get; }
        public bool ClearedAllState { get; }
        public IReadOnlyList<BuffRefillTarget<TBuffKey, TGrantor>> ChargeRefillTargets { get; }

        public BuffTransitionPlan(
            BuffBoundary boundary,
            int cycleGeneration,
            int persistentGeneration,
            bool keepSourcePersistent,
            bool clearedAllState,
            IReadOnlyList<BuffRefillTarget<TBuffKey, TGrantor>> chargeRefillTargets)
        {
            Boundary = boundary;
            CycleGeneration = cycleGeneration;
            PersistentGeneration = persistentGeneration;
            KeepSourcePersistent = keepSourcePersistent;
            ClearedAllState = clearedAllState;
            ChargeRefillTargets = chargeRefillTargets ?? Array.Empty<BuffRefillTarget<TBuffKey, TGrantor>>();
        }
    }

    /// <summary>
    /// Engine-agnostic lifecycle coordinator for Buff ownership, dual lease generations,
    /// seeded recovery sources, and <see cref="BuffChargeState"/> refill planning.
    /// </summary>
    public sealed class BuffGrantRegistry<TBuffKey, TGrantor>
    {
        private readonly struct InstallationLookupKey : IEquatable<InstallationLookupKey>
        {
            public readonly TBuffKey BuffKey;
            public readonly string Source;
            public readonly object InstallationKey;
            private readonly IEqualityComparer<TBuffKey> keyComparer;

            public InstallationLookupKey(
                TBuffKey buffKey,
                string source,
                object installationKey,
                IEqualityComparer<TBuffKey> keyComparer)
            {
                BuffKey = buffKey;
                Source = source;
                InstallationKey = installationKey;
                this.keyComparer = keyComparer;
            }

            public bool Equals(InstallationLookupKey other) =>
                keyComparer.Equals(BuffKey, other.BuffKey)
                && string.Equals(Source, other.Source, StringComparison.Ordinal)
                && Equals(InstallationKey, other.InstallationKey);

            public override bool Equals(object obj) => obj is InstallationLookupKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = keyComparer.GetHashCode(BuffKey);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Source);
                    hash = (hash * 397) ^ (InstallationKey != null ? InstallationKey.GetHashCode() : 0);
                    return hash;
                }
            }
        }

        private sealed class LiveGrantEntry : IBuffGrantLease
        {
            private readonly BuffGrantRegistry<TBuffKey, TGrantor> owner;

            public ulong SequenceOrder;
            public TBuffKey BuffKey;
            public string Source { get; }
            public TGrantor Grantor;
            public BuffLifecycleMode Mode { get; set; }
            public int RequestedStacks;
            public object InstallationKey;
            public int Generation { get; set; }
            public bool Disposed;
            public Action<BuffGrantReleaseResult<TBuffKey, TGrantor>> OnReleased;

            public bool IsActive => !Disposed && IsCurrent;
            public bool IsCurrent => owner.IsCurrentForMode(Mode, Generation);

            public LiveGrantEntry(
                BuffGrantRegistry<TBuffKey, TGrantor> owner,
                ulong sequenceOrder,
                BuffGrantRequest<TBuffKey, TGrantor> request,
                int generation,
                Action<BuffGrantReleaseResult<TBuffKey, TGrantor>> onReleased)
            {
                this.owner = owner;
                SequenceOrder = sequenceOrder;
                BuffKey = request.BuffKey;
                Source = request.Source;
                Grantor = request.Grantor;
                Mode = request.Mode;
                RequestedStacks = request.RequestedStacks;
                InstallationKey = request.InstallationKey;
                Generation = generation;
                OnReleased = onReleased;
            }

            public void Dispose() => owner.ReleaseEntry(this, invokeCallback: true);
        }

        private sealed class SeededSourceEntry
        {
            public TGrantor Grantor;
            public int Count;
            public int RequestedStacks;
        }

        private readonly IEqualityComparer<TBuffKey> keyComparer;
        private readonly Dictionary<TBuffKey, List<LiveGrantEntry>> liveByBuff;
        private readonly Dictionary<InstallationLookupKey, LiveGrantEntry> liveByInstallation;
        private readonly Dictionary<TBuffKey, Dictionary<string, SeededSourceEntry>> seededByBuff;
        private readonly Dictionary<TBuffKey, BuffChargeState> chargeStates;
        private ulong nextSequenceOrder;

        public int CycleGeneration { get; private set; }
        public int PersistentGeneration { get; private set; }
        public int LiveGrantCount { get; private set; }
        public IReadOnlyDictionary<TBuffKey, BuffChargeState> ChargeStates => chargeStates;

        public int ActiveBuffCount
        {
            get
            {
                if (seededByBuff.Count == 0) return liveByBuff.Count;
                if (liveByBuff.Count == 0) return seededByBuff.Count;
                var unique = new HashSet<TBuffKey>(liveByBuff.Keys, keyComparer);
                foreach (var key in seededByBuff.Keys) unique.Add(key);
                return unique.Count;
            }
        }

        public BuffGrantRegistry(IEqualityComparer<TBuffKey> keyComparer = null)
        {
            this.keyComparer = keyComparer ?? EqualityComparer<TBuffKey>.Default;
            liveByBuff = new Dictionary<TBuffKey, List<LiveGrantEntry>>(this.keyComparer);
            liveByInstallation = new Dictionary<InstallationLookupKey, LiveGrantEntry>();
            seededByBuff = new Dictionary<TBuffKey, Dictionary<string, SeededSourceEntry>>(this.keyComparer);
            chargeStates = new Dictionary<TBuffKey, BuffChargeState>(this.keyComparer);
        }

        public bool IsCycleCurrent(int generation) => CycleGeneration == generation;

        public bool IsPersistentCurrent(int generation) => PersistentGeneration == generation;

        public bool IsCurrentForMode(BuffLifecycleMode mode, int generation) =>
            mode == BuffLifecycleMode.Default
                ? CycleGeneration == generation
                : PersistentGeneration == generation;

        public int GetGenerationForMode(BuffLifecycleMode mode) =>
            mode == BuffLifecycleMode.Default ? CycleGeneration : PersistentGeneration;

        public void AdvanceCycleGeneration()
        {
            unchecked { CycleGeneration++; }
        }

        public void AdvancePersistentGeneration()
        {
            unchecked { PersistentGeneration++; }
        }

        /// <summary>
        /// Acquires a live Buff grant and returns an idempotent <see cref="IBuffGrantLease"/>.
        /// When <see cref="BuffGrantRequest{TBuffKey, TGrantor}.InstallationKey"/> is non-null and
        /// already active for the same <c>(BuffKey, Source, InstallationKey)</c>, updates that grant
        /// in place and returns the same lease without double-counting ownership.
        /// </summary>
        public IBuffGrantLease Acquire(
            BuffGrantRequest<TBuffKey, TGrantor> request,
            Action<BuffGrantReleaseResult<TBuffKey, TGrantor>> onReleased = null) =>
            Acquire(request, out _, onReleased);

        /// <summary>
        /// Acquires a live Buff grant, reporting via <paramref name="isNewGrant"/> whether a new
        /// ownership entry was created (<c>true</c>) or an existing installation was updated idempotently (<c>false</c>).
        /// </summary>
        public IBuffGrantLease Acquire(
            BuffGrantRequest<TBuffKey, TGrantor> request,
            out bool isNewGrant,
            Action<BuffGrantReleaseResult<TBuffKey, TGrantor>> onReleased = null)
        {
            int generation = GetGenerationForMode(request.Mode);
            if (request.InstallationKey != null)
            {
                var lookup = new InstallationLookupKey(
                    request.BuffKey,
                    request.Source,
                    request.InstallationKey,
                    keyComparer);

                if (liveByInstallation.TryGetValue(lookup, out var existing))
                {
                    if (!existing.Disposed && existing.IsCurrent)
                    {
                        if (request.Grantor != null) existing.Grantor = request.Grantor;
                        existing.RequestedStacks = request.RequestedStacks;
                        existing.Mode = request.Mode;
                        existing.Generation = generation;
                        if (onReleased != null) existing.OnReleased = onReleased;
                        isNewGrant = false;
                        return existing;
                    }

                    RemoveLiveEntryInternal(existing);
                }

                var created = new LiveGrantEntry(this, ++nextSequenceOrder, request, generation, onReleased);
                AddLiveEntryInternal(created);
                liveByInstallation[lookup] = created;
                isNewGrant = true;
                return created;
            }

            var entry = new LiveGrantEntry(this, ++nextSequenceOrder, request, generation, onReleased);
            AddLiveEntryInternal(entry);
            isNewGrant = true;
            return entry;
        }

        /// <summary>
        /// Records recovery/save-seeded owners strictly separated from live grants so clearing seeded
        /// owners on <see cref="BuffBoundary.NewCycle"/> never contaminates live requested stacks.
        /// </summary>
        public void SeedSavedSources(
            TBuffKey buffKey,
            TGrantor grantor,
            IDictionary<string, int> normalizedSourceCounts,
            int defaultStacks = 1)
        {
            if (normalizedSourceCounts == null || normalizedSourceCounts.Count == 0) return;
            var sources = GetOrCreateSeededSources(buffKey);
            int clampedStacks = Math.Max(1, defaultStacks);
            foreach (var pair in normalizedSourceCounts)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Value <= 0) continue;
                if (!sources.TryGetValue(pair.Key, out var entry))
                {
                    sources[pair.Key] = new SeededSourceEntry
                    {
                        Grantor = grantor,
                        Count = pair.Value,
                        RequestedStacks = clampedStacks,
                    };
                }
                else
                {
                    entry.Count += pair.Value;
                    if (entry.Grantor == null && grantor != null) entry.Grantor = grantor;
                    if (clampedStacks > entry.RequestedStacks) entry.RequestedStacks = clampedStacks;
                }
            }

            if (sources.Count == 0) seededByBuff.Remove(buffKey);
        }

        public bool HasActiveOwners(TBuffKey buffKey) =>
            HasLiveOwners(buffKey) || HasSeededOwners(buffKey);

        public bool HasLiveOwners(TBuffKey buffKey) =>
            liveByBuff.TryGetValue(buffKey, out var list) && list.Count > 0;

        public bool HasLiveOwners(TBuffKey buffKey, BuffLifecycleMode mode)
        {
            if (!liveByBuff.TryGetValue(buffKey, out var list) || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Mode == mode) return true;
            return false;
        }

        public bool HasSeededOwners(TBuffKey buffKey)
        {
            if (!seededByBuff.TryGetValue(buffKey, out var sources) || sources.Count == 0) return false;
            foreach (var entry in sources.Values)
                if (entry.Count > 0) return true;
            return false;
        }

        /// <summary>
        /// Computes the aggregate requested stack count across surviving live grants for <paramref name="buffKey"/>.
        /// </summary>
        public int GetLiveRequestedStacks(TBuffKey buffKey, BuffRefillPolicy policy = BuffRefillPolicy.SumRequestedStacks)
        {
            if (!liveByBuff.TryGetValue(buffKey, out var list) || list.Count == 0) return 0;
            if (policy == BuffRefillPolicy.FirstLiveGrant) return list[0].RequestedStacks;
            if (policy == BuffRefillPolicy.MaxRequestedStacks)
            {
                int max = 0;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].RequestedStacks > max) max = list[i].RequestedStacks;
                return max;
            }

            long sum = 0;
            for (int i = 0; i < list.Count; i++) sum += list[i].RequestedStacks;
            return (int)Math.Min(int.MaxValue, sum);
        }

        public Dictionary<string, int> CloneActiveSourceCounts(TBuffKey buffKey)
        {
            Dictionary<string, int> clone = null;
            if (liveByBuff.TryGetValue(buffKey, out var list) && list.Count > 0)
            {
                clone = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < list.Count; i++)
                {
                    var src = list[i].Source;
                    clone.TryGetValue(src, out int current);
                    clone[src] = current + 1;
                }
            }

            if (seededByBuff.TryGetValue(buffKey, out var seeded) && seeded.Count > 0)
            {
                foreach (var pair in seeded)
                {
                    if (pair.Value.Count <= 0) continue;
                    clone ??= new Dictionary<string, int>(StringComparer.Ordinal);
                    clone.TryGetValue(pair.Key, out int current);
                    clone[pair.Key] = current + pair.Value.Count;
                }
            }

            return clone;
        }

        /// <summary>
        /// Releases one owner matching <paramref name="normalizedSource"/> (or <paramref name="fallbackKeyMatcher"/>)
        /// for <paramref name="buffKey"/> without invoking lease release callbacks (caller owns the removal path).
        /// Prefers releasing a live grant (marking its lease disposed so a later <see cref="IDisposable.Dispose"/>
        /// cannot double-decrement a sibling), falling back to seeded counts.
        /// </summary>
        public bool TryReleaseBySource(
            TBuffKey buffKey,
            string normalizedSource,
            Func<IEnumerable<string>, string> fallbackKeyMatcher,
            out bool anyRemaining)
        {
            anyRemaining = false;
            bool hasLive = liveByBuff.TryGetValue(buffKey, out var liveList) && liveList.Count > 0;
            bool hasSeeded = seededByBuff.TryGetValue(buffKey, out var seededMap) && seededMap.Count > 0;
            if (!hasLive && !hasSeeded) return false;

            string matchedKey = null;
            if (!string.IsNullOrEmpty(normalizedSource) && ContainsSourceKey(liveList, seededMap, normalizedSource))
            {
                matchedKey = normalizedSource;
            }
            else if (fallbackKeyMatcher != null)
            {
                var allKeys = CollectSourceKeys(liveList, seededMap);
                matchedKey = fallbackKeyMatcher(allKeys);
            }

            if (matchedKey == null)
            {
                anyRemaining = HasActiveOwners(buffKey);
                return false;
            }

            if (hasLive)
            {
                for (int i = liveList.Count - 1; i >= 0; i--)
                {
                    if (!string.Equals(liveList[i].Source, matchedKey, StringComparison.Ordinal)) continue;
                    var entry = liveList[i];
                    entry.Disposed = true;
                    RemoveLiveEntryInternal(entry);
                    anyRemaining = HasActiveOwners(buffKey);
                    return true;
                }
            }

            if (hasSeeded && seededMap.TryGetValue(matchedKey, out var seededEntry) && seededEntry.Count > 0)
            {
                seededEntry.Count--;
                if (seededEntry.Count <= 0) seededMap.Remove(matchedKey);
                if (seededMap.Count == 0) seededByBuff.Remove(buffKey);
                anyRemaining = HasActiveOwners(buffKey);
                return true;
            }

            anyRemaining = HasActiveOwners(buffKey);
            return false;
        }

        public List<TBuffKey> ReleaseBySourceAcrossAllBuffs(
            string normalizedSource,
            Func<IEnumerable<string>, string> fallbackKeyMatcher = null,
            Func<TBuffKey, bool> filter = null)
        {
            var exhaustedBuffs = new List<TBuffKey>();
            if (liveByBuff.Count == 0 && seededByBuff.Count == 0) return exhaustedBuffs;

            var keys = new HashSet<TBuffKey>(liveByBuff.Keys, keyComparer);
            foreach (var key in seededByBuff.Keys) keys.Add(key);

            foreach (var buffKey in keys)
            {
                if (filter != null && !filter(buffKey)) continue;
                if (TryReleaseBySource(buffKey, normalizedSource, fallbackKeyMatcher, out bool anyRemaining) && !anyRemaining)
                    exhaustedBuffs.Add(buffKey);
            }

            return exhaustedBuffs;
        }

        /// <summary>
        /// Drops recovery/save-seeded owners while leaving surviving live grants and their exact
        /// requested stacks completely untouched.
        /// </summary>
        public void ClearSeededOwners(Func<TBuffKey, bool> filter = null)
        {
            if (seededByBuff.Count == 0) return;
            if (filter == null)
            {
                seededByBuff.Clear();
                return;
            }

            var toRemove = new List<TBuffKey>();
            foreach (var key in seededByBuff.Keys)
                if (filter(key)) toRemove.Add(key);
            for (int i = 0; i < toRemove.Count; i++)
                seededByBuff.Remove(toRemove[i]);
        }

        /// <summary>
        /// Collects deterministic refill targets ordered by earliest surviving grant acquisition order.
        /// </summary>
        public List<BuffRefillTarget<TBuffKey, TGrantor>> CollectRefillTargets(
            Func<TBuffKey, bool> filter = null,
            bool liveOnly = true,
            BuffRefillPolicy policy = BuffRefillPolicy.MaxRequestedStacks,
            BuffLifecycleMode? modeFilter = BuffLifecycleMode.ConsumableCharge)
        {
            var candidates = new List<(ulong order, BuffRefillTarget<TBuffKey, TGrantor> target)>();
            var handledKeys = new HashSet<TBuffKey>(keyComparer);

            foreach (var pair in liveByBuff)
            {
                var buffKey = pair.Key;
                if (filter != null && !filter(buffKey)) continue;
                var list = pair.Value;
                if (list.Count == 0) continue;

                LiveGrantEntry primary = null;
                LiveGrantEntry maxEntry = null;
                long sumStacks = 0;
                ulong firstOrder = ulong.MaxValue;

                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    if (modeFilter.HasValue && entry.Mode != modeFilter.Value) continue;
                    if (primary == null || entry.SequenceOrder < primary.SequenceOrder)
                    {
                        primary = entry;
                        firstOrder = entry.SequenceOrder;
                    }

                    if (maxEntry == null
                        || entry.RequestedStacks > maxEntry.RequestedStacks
                        || (entry.RequestedStacks == maxEntry.RequestedStacks && entry.SequenceOrder < maxEntry.SequenceOrder))
                    {
                        maxEntry = entry;
                    }

                    sumStacks += entry.RequestedStacks;
                }

                if (primary == null) continue;
                handledKeys.Add(buffKey);

                BuffRefillTarget<TBuffKey, TGrantor> target;
                switch (policy)
                {
                    case BuffRefillPolicy.SumRequestedStacks:
                        target = new BuffRefillTarget<TBuffKey, TGrantor>(
                            buffKey,
                            primary.Source,
                            primary.Grantor,
                            (int)Math.Min(int.MaxValue, sumStacks));
                        break;
                    case BuffRefillPolicy.FirstLiveGrant:
                        target = new BuffRefillTarget<TBuffKey, TGrantor>(
                            buffKey,
                            primary.Source,
                            primary.Grantor,
                            primary.RequestedStacks);
                        break;
                    default:
                        target = new BuffRefillTarget<TBuffKey, TGrantor>(
                            buffKey,
                            maxEntry.Source,
                            maxEntry.Grantor,
                            maxEntry.RequestedStacks);
                        break;
                }

                candidates.Add((firstOrder, target));
            }

            candidates.Sort((a, b) => a.order.CompareTo(b.order));
            var targets = new List<BuffRefillTarget<TBuffKey, TGrantor>>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++) targets.Add(candidates[i].target);

            if (!liveOnly && seededByBuff.Count > 0)
            {
                foreach (var pair in seededByBuff)
                {
                    if (handledKeys.Contains(pair.Key)) continue;
                    if (filter != null && !filter(pair.Key)) continue;

                    string chosenKey = null;
                    SeededSourceEntry chosenEntry = null;
                    long sumSeeded = 0;

                    foreach (var srcPair in pair.Value)
                    {
                        if (srcPair.Value.Count <= 0) continue;
                        sumSeeded += srcPair.Value.RequestedStacks;
                        bool better = chosenEntry == null
                            || (policy == BuffRefillPolicy.MaxRequestedStacks && srcPair.Value.RequestedStacks > chosenEntry.RequestedStacks)
                            || (policy == BuffRefillPolicy.MaxRequestedStacks
                                && srcPair.Value.RequestedStacks == chosenEntry.RequestedStacks
                                && string.CompareOrdinal(srcPair.Key, chosenKey) < 0)
                            || (policy != BuffRefillPolicy.MaxRequestedStacks
                                && string.CompareOrdinal(srcPair.Key, chosenKey) < 0);
                        if (better)
                        {
                            chosenKey = srcPair.Key;
                            chosenEntry = srcPair.Value;
                        }
                    }

                    if (chosenEntry != null)
                    {
                        int stacks = policy == BuffRefillPolicy.SumRequestedStacks
                            ? (int)Math.Min(int.MaxValue, sumSeeded)
                            : chosenEntry.RequestedStacks;
                        targets.Add(new BuffRefillTarget<TBuffKey, TGrantor>(
                            pair.Key,
                            chosenKey,
                            chosenEntry.Grantor,
                            stacks));
                    }
                }
            }

            return targets;
        }

        public BuffChargeState GetOrCreateChargeState(TBuffKey buffKey)
        {
            if (!chargeStates.TryGetValue(buffKey, out var state))
            {
                state = new BuffChargeState();
                chargeStates[buffKey] = state;
            }
            return state;
        }

        public bool TryGetChargeState(TBuffKey buffKey, out BuffChargeState state) =>
            chargeStates.TryGetValue(buffKey, out state);

        public BuffChargeState ReplaceChargeState(TBuffKey buffKey, BuffChargeState state = null)
        {
            var next = state ?? new BuffChargeState();
            chargeStates[buffKey] = next;
            return next;
        }

        public void RestoreChargeState(TBuffKey buffKey, BuffChargeSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var state = new BuffChargeState();
            state.Restore(snapshot);
            chargeStates[buffKey] = state;
        }

        public void RemoveChargeState(TBuffKey buffKey) => chargeStates.Remove(buffKey);

        public void RemoveBuff(TBuffKey buffKey)
        {
            if (liveByBuff.TryGetValue(buffKey, out var list))
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    list[i].Disposed = true;
                    RemoveLiveEntryInternal(list[i]);
                }
            }

            seededByBuff.Remove(buffKey);
            chargeStates.Remove(buffKey);
        }

        /// <summary>
        /// Clears active owners and charge states without advancing lease generations
        /// (for in-simulation recovery snapshots where installed owners remain live).
        /// </summary>
        public void ClearStatePreservingGenerations()
        {
            MarkAllLiveDisposed();
            liveByBuff.Clear();
            liveByInstallation.Clear();
            LiveGrantCount = 0;
            seededByBuff.Clear();
            chargeStates.Clear();
        }

        /// <summary>
        /// Executes a unified lifecycle boundary transition, updating lease generations,
        /// pruning transient/seeded ownership and stale charge states, and computing deterministic
        /// refill targets for surviving live <see cref="BuffLifecycleMode.ConsumableCharge"/> grants.
        /// </summary>
        public BuffTransitionPlan<TBuffKey, TGrantor> Transition(
            BuffBoundary boundary,
            Func<TBuffKey, bool> isExternallyRetained = null,
            BuffRefillPolicy refillPolicy = BuffRefillPolicy.MaxRequestedStacks)
        {
            if (boundary == BuffBoundary.HardReset)
            {
                AdvanceCycleGeneration();
                AdvancePersistentGeneration();
                ClearStatePreservingGenerations();
                return new BuffTransitionPlan<TBuffKey, TGrantor>(
                    boundary,
                    CycleGeneration,
                    PersistentGeneration,
                    keepSourcePersistent: false,
                    clearedAllState: true,
                    chargeRefillTargets: Array.Empty<BuffRefillTarget<TBuffKey, TGrantor>>());
            }

            AdvanceCycleGeneration();
            PurgeDefaultLiveGrants(isExternallyRetained);

            bool ShouldClear(TBuffKey key) => isExternallyRetained == null || !isExternallyRetained(key);

            ClearSeededOwners(ShouldClear);
            RemoveChargeStatesMatching(ShouldClear);

            if (boundary == BuffBoundary.NewCycle)
            {
                var refills = CollectRefillTargets(
                    filter: ShouldClear,
                    liveOnly: true,
                    policy: refillPolicy,
                    modeFilter: BuffLifecycleMode.ConsumableCharge);

                return new BuffTransitionPlan<TBuffKey, TGrantor>(
                    boundary,
                    CycleGeneration,
                    PersistentGeneration,
                    keepSourcePersistent: true,
                    clearedAllState: false,
                    chargeRefillTargets: refills);
            }

            return new BuffTransitionPlan<TBuffKey, TGrantor>(
                boundary,
                CycleGeneration,
                PersistentGeneration,
                keepSourcePersistent: true,
                clearedAllState: false,
                chargeRefillTargets: Array.Empty<BuffRefillTarget<TBuffKey, TGrantor>>());
        }

        private void ReleaseEntry(LiveGrantEntry entry, bool invokeCallback)
        {
            if (entry.Disposed) return;
            entry.Disposed = true;

            if (!IsCurrentForMode(entry.Mode, entry.Generation))
            {
                RemoveLiveEntryInternal(entry);
                return;
            }

            bool removed = RemoveLiveEntryInternal(entry);
            if (!removed || !invokeCallback || entry.OnReleased == null) return;

            bool anyForBuff = HasActiveOwners(entry.BuffKey);
            bool anyForSource = HasOwnerForSource(entry.BuffKey, entry.Source);
            entry.OnReleased.Invoke(new BuffGrantReleaseResult<TBuffKey, TGrantor>(
                entry.BuffKey,
                entry.Source,
                entry.Grantor,
                entry.Mode,
                entry.RequestedStacks,
                anyForBuff,
                anyForSource));
        }

        private void AddLiveEntryInternal(LiveGrantEntry entry)
        {
            if (!liveByBuff.TryGetValue(entry.BuffKey, out var list))
            {
                list = new List<LiveGrantEntry>();
                liveByBuff[entry.BuffKey] = list;
            }
            list.Add(entry);
            LiveGrantCount++;
        }

        private bool RemoveLiveEntryInternal(LiveGrantEntry entry)
        {
            if (entry.InstallationKey != null)
            {
                var lookup = new InstallationLookupKey(
                    entry.BuffKey,
                    entry.Source,
                    entry.InstallationKey,
                    keyComparer);
                if (liveByInstallation.TryGetValue(lookup, out var indexed) && ReferenceEquals(indexed, entry))
                    liveByInstallation.Remove(lookup);
            }

            if (!liveByBuff.TryGetValue(entry.BuffKey, out var list)) return false;
            int idx = list.IndexOf(entry);
            if (idx < 0) return false;
            list.RemoveAt(idx);
            LiveGrantCount--;
            if (list.Count == 0) liveByBuff.Remove(entry.BuffKey);
            return true;
        }

        private void PurgeDefaultLiveGrants(Func<TBuffKey, bool> isExternallyRetained)
        {
            if (liveByBuff.Count == 0) return;
            var keys = new List<TBuffKey>(liveByBuff.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                if (isExternallyRetained != null && isExternallyRetained(key)) continue;
                if (!liveByBuff.TryGetValue(key, out var list)) continue;
                for (int j = list.Count - 1; j >= 0; j--)
                {
                    if (list[j].Mode != BuffLifecycleMode.Default) continue;
                    var entry = list[j];
                    entry.Disposed = true;
                    RemoveLiveEntryInternal(entry);
                }
            }
        }

        private void RemoveChargeStatesMatching(Func<TBuffKey, bool> predicate)
        {
            if (chargeStates.Count == 0) return;
            var toRemove = new List<TBuffKey>();
            foreach (var key in chargeStates.Keys)
                if (predicate(key)) toRemove.Add(key);
            for (int i = 0; i < toRemove.Count; i++)
                chargeStates.Remove(toRemove[i]);
        }

        private void MarkAllLiveDisposed()
        {
            foreach (var list in liveByBuff.Values)
                for (int i = 0; i < list.Count; i++)
                    list[i].Disposed = true;
        }

        private Dictionary<string, SeededSourceEntry> GetOrCreateSeededSources(TBuffKey buffKey)
        {
            if (!seededByBuff.TryGetValue(buffKey, out var sources))
            {
                sources = new Dictionary<string, SeededSourceEntry>(StringComparer.Ordinal);
                seededByBuff[buffKey] = sources;
            }
            return sources;
        }

        private bool HasOwnerForSource(TBuffKey buffKey, string source)
        {
            if (liveByBuff.TryGetValue(buffKey, out var list))
            {
                for (int i = 0; i < list.Count; i++)
                    if (string.Equals(list[i].Source, source, StringComparison.Ordinal))
                        return true;
            }

            return seededByBuff.TryGetValue(buffKey, out var seeded)
                && seeded.TryGetValue(source, out var entry)
                && entry.Count > 0;
        }

        private static bool ContainsSourceKey(
            List<LiveGrantEntry> liveList,
            Dictionary<string, SeededSourceEntry> seededMap,
            string key)
        {
            if (liveList != null)
            {
                for (int i = 0; i < liveList.Count; i++)
                    if (string.Equals(liveList[i].Source, key, StringComparison.Ordinal))
                        return true;
            }

            return seededMap != null && seededMap.TryGetValue(key, out var entry) && entry.Count > 0;
        }

        private static IEnumerable<string> CollectSourceKeys(
            List<LiveGrantEntry> liveList,
            Dictionary<string, SeededSourceEntry> seededMap)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (liveList != null)
            {
                for (int i = 0; i < liveList.Count; i++)
                    keys.Add(liveList[i].Source);
            }

            if (seededMap != null)
            {
                foreach (var pair in seededMap)
                    if (pair.Value.Count > 0) keys.Add(pair.Key);
            }

            return keys;
        }
    }
}
