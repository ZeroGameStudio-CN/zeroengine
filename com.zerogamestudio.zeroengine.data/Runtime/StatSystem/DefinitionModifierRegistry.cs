using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ZeroEngine.StatSystem.Core;

namespace ZeroEngine.StatSystem
{
    /// <summary>
    /// Ready-to-use definition &amp; global stat modifier registry for <see cref="Stat"/> / <see cref="StatModifier"/>.
    /// Synchronizes live registered <see cref="Stat"/> instances with per-instance modifier clones tracked by
    /// grant reference identity (immune to mutable <see cref="StatModifier.Source"/> overwrites),
    /// returns per-grant <see cref="IDisposable"/> leases, and falls back to read-only evaluation
    /// matching live <see cref="Stat"/> order when a stat type is not registered.
    /// </summary>
    public sealed class DefinitionModifierRegistry<TKey, TStatType>
    {
        private struct ModifierAdapter : IStatModifierAdapter<StatModifier, object>
        {
            public ModifierKind Kind(StatModifier modifier) =>
                modifier.ModType == StatModType.Flat ? ModifierKind.Flat
                : modifier.ModType == StatModType.PercentAdd ? ModifierKind.AdditivePercent
                : modifier.ModType == StatModType.PercentMult ? ModifierKind.MultiplicativePercent
                : ModifierKind.Unknown;

            public float Value(StatModifier modifier) => modifier.GetValue();
            public int Order(StatModifier modifier) => modifier.Order;
            public int TypeId(StatModifier modifier) => (int)modifier.ModType;
            public object Source(StatModifier modifier) => modifier.Source;

            public bool Matches(StatModifier existing, StatModifier requested, object source) =>
                ReferenceEquals(existing, requested) ||
                (existing.ModType == requested.ModType &&
                 existing.Order == requested.Order &&
                 existing.Value.Equals(requested.Value) &&
                 Equals(existing.Source, source));
        }

        private sealed class StatIdentityComparer : IEqualityComparer<Stat>
        {
            internal static readonly StatIdentityComparer Instance = new StatIdentityComparer();
            public bool Equals(Stat x, Stat y) => ReferenceEquals(x, y);
            public int GetHashCode(Stat obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private readonly struct StatBinding
        {
            public readonly TKey Definition;
            public readonly TStatType StatType;
            public readonly RegistrationList Bucket;

            public StatBinding(TKey definition, TStatType statType, RegistrationList bucket)
            {
                Definition = definition;
                StatType = statType;
                Bucket = bucket;
            }
        }

        private sealed class ActiveGrant
        {
            public readonly long GrantId;
            public readonly bool IsGlobal;
            public readonly TKey Definition;
            public readonly TStatType StatType;
            public readonly object GrantToken;
            public readonly List<StatModifier> StoredModifiers;
            public readonly List<(Stat Stat, StatModifier Clone)> LiveClones = new List<(Stat, StatModifier)>();
            public bool IsActive = true;
            private List<RegistrationList> _matchedBuckets;

            public ActiveGrant(long grantId, bool isGlobal, TKey definition, TStatType statType, object grantToken, List<StatModifier> storedModifiers)
            {
                GrantId = grantId;
                IsGlobal = isGlobal;
                Definition = definition;
                StatType = statType;
                GrantToken = grantToken;
                StoredModifiers = storedModifiers;
            }

            public void RecordBucket(RegistrationList bucket)
            {
                if (bucket == null) return;
                if (_matchedBuckets == null)
                {
                    _matchedBuckets = new List<RegistrationList>(2) { bucket };
                    return;
                }
                for (int i = 0; i < _matchedBuckets.Count; i++)
                {
                    if (ReferenceEquals(_matchedBuckets[i], bucket))
                        return;
                }
                _matchedBuckets.Add(bucket);
            }

            public bool HasRecordedBucket(RegistrationList bucket)
            {
                if (_matchedBuckets == null || bucket == null) return false;
                for (int i = 0; i < _matchedBuckets.Count; i++)
                {
                    if (ReferenceEquals(_matchedBuckets[i], bucket))
                        return true;
                }
                return false;
            }

            public void RemoveClonesForStat(Stat stat)
            {
                int write = 0;
                for (int read = 0; read < LiveClones.Count; read++)
                {
                    if (!ReferenceEquals(LiveClones[read].Stat, stat))
                        LiveClones[write++] = LiveClones[read];
                }
                if (write < LiveClones.Count)
                    LiveClones.RemoveRange(write, LiveClones.Count - write);
            }
        }

        private sealed class RegistrationList
        {
            private readonly LinkedList<(Stat Stat, long Sequence)> _order = new LinkedList<(Stat, long)>();
            private readonly Dictionary<Stat, LinkedListNode<(Stat Stat, long Sequence)>> _nodes =
                new Dictionary<Stat, LinkedListNode<(Stat, long)>>(StatIdentityComparer.Instance);

            public int Count => _nodes.Count;
            public int PinCount;
            public Stat Latest => _order.Last != null ? _order.Last.Value.Stat : null;

            public void AddOrRefresh(Stat stat, long sequence)
            {
                if (_nodes.TryGetValue(stat, out var node))
                {
                    _order.Remove(node);
                    node.Value = (stat, sequence);
                }
                else
                {
                    node = new LinkedListNode<(Stat, long)>((stat, sequence));
                    _nodes.Add(stat, node);
                }
                _order.AddLast(node);
            }

            public bool Remove(Stat stat)
            {
                if (!_nodes.TryGetValue(stat, out var node)) return false;
                _nodes.Remove(stat);
                _order.Remove(node);
                return true;
            }

            public long GetSequence(Stat stat)
            {
                return _nodes.TryGetValue(stat, out var node) ? node.Value.Sequence : 0L;
            }

            public void RestoreWithSequence(Stat stat, long sequence)
            {
                if (_nodes.TryGetValue(stat, out var existing))
                {
                    _order.Remove(existing);
                    existing.Value = (stat, sequence);
                }
                else
                {
                    existing = new LinkedListNode<(Stat, long)>((stat, sequence));
                    _nodes.Add(stat, existing);
                }

                // Preserve exact chronological rank relative to both older and newer registrations
                // using the registry-wide monotonic sequence (survives empty-bucket pruning).
                var cursor = _order.First;
                while (cursor != null && cursor.Value.Sequence < sequence)
                    cursor = cursor.Next;

                if (cursor != null)
                    _order.AddBefore(cursor, existing);
                else
                    _order.AddLast(existing);
            }

            public Stat[] Snapshot()
            {
                var array = new Stat[_order.Count];
                int i = 0;
                for (var node = _order.First; node != null; node = node.Next)
                    array[i++] = node.Value.Stat;
                return array;
            }
        }

        private readonly DefinitionStatModifierStore<TKey, TStatType, StatModifier, object, ModifierAdapter> _store;
        private readonly IEqualityComparer<TKey> _keyComparer;
        private readonly IEqualityComparer<TStatType> _statTypeComparer;
        private readonly Dictionary<TKey, Dictionary<TStatType, RegistrationList>> _registeredStats;
        private readonly Dictionary<Stat, StatBinding> _statBindings =
            new Dictionary<Stat, StatBinding>(StatIdentityComparer.Instance);
        private readonly List<ActiveGrant> _activeGrants = new List<ActiveGrant>();
        private readonly List<(Stat Stat, StatModifier Clone)> _pendingRevocations = new List<(Stat, StatModifier)>();
        private readonly List<IDisposable> _pendingStoreDisposals = new List<IDisposable>();
        private readonly List<(TKey Definition, TStatType StatType, RegistrationList Bucket)> _pendingBucketPrunes =
            new List<(TKey, TStatType, RegistrationList)>();
        private readonly HashSet<Stat> _statsInTransition = new HashSet<Stat>(StatIdentityComparer.Instance);
        private readonly List<StatModifier> _evalScratch = new List<StatModifier>(16);
        private long _nextRegistrationSequence;
        private long _nextGrantId;
        private long _clearGeneration;

        public DefinitionModifierRegistry(
            IEqualityComparer<TKey> keyComparer = null,
            IEqualityComparer<TStatType> statTypeComparer = null)
        {
            _keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
            _statTypeComparer = statTypeComparer ?? EqualityComparer<TStatType>.Default;
            _store = new DefinitionStatModifierStore<TKey, TStatType, StatModifier, object, ModifierAdapter>(
                keyComparer: keyComparer,
                statTypeComparer: statTypeComparer);
            _registeredStats = new Dictionary<TKey, Dictionary<TStatType, RegistrationList>>(keyComparer);
        }

        public int ActiveDefinitionModifierCount
        {
            get
            {
                DrainPendingRevocations();
                return _store.ActiveDefinitionModifierCount;
            }
        }

        public int ActiveGlobalModifierCount
        {
            get
            {
                DrainPendingRevocations();
                return _store.ActiveGlobalModifierCount;
            }
        }

        public void RegisterStat(TKey definition, TStatType statType, Stat stat, float baseValue)
        {
            if (IsNullValue(definition)) throw new ArgumentNullException(nameof(definition));
            if (IsNullValue(statType)) throw new ArgumentNullException(nameof(statType));
            if (stat == null) throw new ArgumentNullException(nameof(stat));
            DrainPendingRevocations();
            if (!_statsInTransition.Add(stat))
                throw new InvalidOperationException("Re-entrant RegisterStat on the same Stat instance is not permitted.");

            try
            {
                bool hadPrior = _statBindings.TryGetValue(stat, out var prior);
                float priorBaseValue = stat.BaseValue;
                long priorSequence = hadPrior ? prior.Bucket.GetSequence(stat) : 0L;
                long startClearGeneration = _clearGeneration;

                // Stage all comparer-dependent lookups & bucket allocation BEFORE mutating prior state or stat.
                // Pin both targetBucket and prior.Bucket so concurrent UnregisterStat callbacks cannot prune
                // either bucket out of _registeredStats while this transition is in flight.
                var newGrants = CollectMatchingGrants(definition, statType);
                var priorGrants = hadPrior ? CollectMatchingGrants(prior.Definition, prior.StatType) : null;
                var pinnedTarget = GetOrCreateBucket(definition, statType);
                var pinnedPrior = hadPrior ? prior.Bucket : null;
                long targetBucketClearGen = startClearGeneration;
                long startGrantId = _nextGrantId;

                pinnedTarget.PinCount++;
                if (pinnedPrior != null)
                    pinnedPrior.PinCount++;

                var addedRecords = new List<(ActiveGrant Grant, StatModifier Clone)>();
                try
                {
                    try
                    {
                        if (hadPrior)
                        {
                            pinnedPrior.Remove(stat);
                            _statBindings.Remove(stat);
                            for (int i = 0; i < _activeGrants.Count; i++)
                                _activeGrants[i].RemoveClonesForStat(stat);
                        }

                        stat.ClearModifiers();

                        // Re-apply base & active grants in chronological order, tracking each exact clone instance.
                        stat.InitBase(baseValue, false);
                        if (_clearGeneration != targetBucketClearGen)
                        {
                            SwapPinnedBucket(ref pinnedTarget, GetOrCreateBucket(definition, statType));
                            targetBucketClearGen = _clearGeneration;
                        }

                        AttachCollectedGrantsToStat(
                            newGrants, startGrantId, startClearGeneration, pinnedTarget,
                            definition, statType, stat, addedRecords, abortOnClear: false);

                        // Ensure any nested binding created during callbacks is detached before committing.
                        if (_statBindings.TryGetValue(stat, out var current))
                        {
                            current.Bucket.Remove(stat);
                            _statBindings.Remove(stat);
                            QueueOrPruneEmptyBucket(current.Definition, current.StatType, current.Bucket);
                        }

                        if (_clearGeneration != targetBucketClearGen)
                        {
                            SwapPinnedBucket(ref pinnedTarget, GetOrCreateBucket(definition, statType));
                            targetBucketClearGen = _clearGeneration;
                        }

                        pinnedTarget.AddOrRefresh(stat, ++_nextRegistrationSequence);
                        _statBindings[stat] = new StatBinding(definition, statType, pinnedTarget);
                    }
                    catch
                    {
                        for (int i = addedRecords.Count - 1; i >= 0; i--)
                        {
                            var rec = addedRecords[i];
                            rec.Grant.RemoveClonesForStat(stat);
                            RevokeSingleCloneBestEffort(stat, rec.Clone);
                        }
                        if (hadPrior && _clearGeneration == startClearGeneration)
                        {
                            var restored = new List<(ActiveGrant Grant, StatModifier Clone)>();
                            try
                            {
                                try { stat.ClearModifiers(); }
                                catch { /* best-effort clear before restoring prior grants */ }
                                stat.InitBase(priorBaseValue, false);
                                if (_clearGeneration == startClearGeneration)
                                {
                                    AttachCollectedGrantsToStat(
                                        priorGrants, startGrantId, startClearGeneration, pinnedPrior,
                                        prior.Definition, prior.StatType, stat, restored, abortOnClear: true);
                                }
                                if (_clearGeneration == startClearGeneration)
                                {
                                    long seq = priorSequence > 0L ? priorSequence : ++_nextRegistrationSequence;
                                    pinnedPrior.RestoreWithSequence(stat, seq);
                                    _statBindings[stat] = prior;
                                }
                                else
                                {
                                    RevokeAllRecordedClones(stat, restored);
                                }
                            }
                            catch
                            {
                                RevokeAllRecordedClones(stat, restored);
                                // Only restore prior bucket membership if Clear() did NOT detach pinnedPrior.
                                if (_clearGeneration == startClearGeneration)
                                {
                                    long seq = priorSequence > 0L ? priorSequence : ++_nextRegistrationSequence;
                                    pinnedPrior.RestoreWithSequence(stat, seq);
                                    _statBindings[stat] = prior;
                                }
                            }
                        }
                        else if (!hadPrior)
                        {
                            try { stat.InitBase(priorBaseValue, false); }
                            catch { /* best-effort rollback */ }
                        }
                        throw;
                    }
                }
                finally
                {
                    pinnedTarget.PinCount--;
                    if (pinnedPrior != null)
                        pinnedPrior.PinCount--;

                    if (pinnedTarget.Count == 0 && pinnedTarget.PinCount == 0)
                        QueueOrPruneEmptyBucket(definition, statType, pinnedTarget);
                    if (pinnedPrior != null && !ReferenceEquals(pinnedPrior, pinnedTarget) &&
                        pinnedPrior.Count == 0 && pinnedPrior.PinCount == 0)
                        QueueOrPruneEmptyBucket(prior.Definition, prior.StatType, pinnedPrior);
                }
            }
            finally
            {
                _statsInTransition.Remove(stat);
            }
        }

        public void UnregisterStat(TKey definition, TStatType statType, Stat stat)
        {
            DrainPendingRevocations();
            if (IsNullValue(definition) || IsNullValue(statType) || stat == null) return;
            if (!DetachBindingOnly(definition, statType, stat))
                return;

            stat.ClearModifiers();
        }

        /// <summary>
        /// Applies modifiers to a specific definition (or globally when <paramref name="definition"/> is a null reference/nullable)
        /// using an isolated per-grant token and returns an idempotent <see cref="IDisposable"/> lease.
        /// For non-nullable value-type keys (such as <see cref="int"/>), call <see cref="ApplyGlobal"/> for global grants.
        /// </summary>
        public IDisposable Apply(
            TKey definition,
            TStatType statType,
            IReadOnlyList<StatModifier> modifiers,
            object owner = null)
        {
            if (IsNullValue(statType)) throw new ArgumentNullException(nameof(statType));
            if (IsNullValue(definition))
                return ApplyGlobal(statType, modifiers, owner);

            return ApplyInternal(isGlobal: false, definition, statType, modifiers, owner);
        }

        public IDisposable ApplyGlobal(
            TStatType statType,
            IReadOnlyList<StatModifier> modifiers,
            object owner = null)
        {
            if (IsNullValue(statType)) throw new ArgumentNullException(nameof(statType));
            return ApplyInternal(isGlobal: true, default, statType, modifiers, owner);
        }

        public float GetModifiedValue(TKey definition, TStatType statType, float defaultBaseValue = 0f)
        {
            DrainPendingRevocations();
            if (!IsNullValue(definition) &&
                !IsNullValue(statType) &&
                _registeredStats.TryGetValue(definition, out var byStat) &&
                byStat.TryGetValue(statType, out var registrations) &&
                registrations.Latest != null)
            {
                return registrations.Latest.Value;
            }

            return EvaluateValue(definition, statType, defaultBaseValue);
        }

        public float EvaluateValue(
            TKey definition,
            TStatType statType,
            float baseValue,
            float minimum = float.MinValue,
            float maximum = float.MaxValue)
        {
            DrainPendingRevocations();
            return _store.EvaluateGrouped(definition, statType, baseValue, minimum, maximum, _evalScratch);
        }

        public void Clear()
        {
            DrainPendingRevocations();
            // Snapshot live stats and clear registry state BEFORE invoking callbacks so re-entrant
            // Apply/RegisterStat calls inside ModifierRemoved land cleanly in the fresh registry.
            var liveStats = new List<Stat>(_statBindings.Count);
            foreach (var stat in _statBindings.Keys)
                liveStats.Add(stat);

            _clearGeneration++;
            for (int i = 0; i < _activeGrants.Count; i++)
                _activeGrants[i].IsActive = false;
            _registeredStats.Clear();
            _statBindings.Clear();
            _activeGrants.Clear();
            _pendingStoreDisposals.Clear();
            _pendingBucketPrunes.Clear();
            _store.Clear();

            List<Exception> errors = null;
            for (int i = 0; i < liveStats.Count; i++)
            {
                var stat = liveStats[i];
                // Skip any stat that was already re-registered during an earlier ModifierRemoved callback.
                if (_statBindings.ContainsKey(stat) || _statsInTransition.Contains(stat))
                    continue;
                try
                {
                    stat.ClearModifiers();
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            if (errors != null)
            {
                if (errors.Count == 1) throw errors[0];
                throw new AggregateException(errors);
            }
        }

        private IDisposable ApplyInternal(
            bool isGlobal,
            TKey definition,
            TStatType statType,
            IReadOnlyList<StatModifier> modifiers,
            object owner)
        {
            DrainPendingRevocations();
            if (modifiers == null || modifiers.Count == 0)
                return EmptyLease.Instance;

            var grantToken = new DefinitionModifierToken(owner);
            var granted = new List<StatModifier>(modifiers.Count);
            for (int i = 0; i < modifiers.Count; i++)
            {
                var sourceMod = modifiers[i];
                if (sourceMod == null) continue;
                granted.Add(CloneModifier(sourceMod, grantToken));
            }

            if (granted.Count == 0)
                return EmptyLease.Instance;

            var storeLease = isGlobal
                ? _store.ApplyGlobal(statType, granted)
                : _store.Apply(definition, statType, granted);
            var grant = new ActiveGrant(++_nextGrantId, isGlobal, definition, statType, grantToken, granted);
            _activeGrants.Add(grant);

            try
            {
                ApplyGrantToLiveStats(grant);
            }
            catch
            {
                grant.IsActive = false;
                _activeGrants.Remove(grant);
                RollbackGrantClonesBestEffort(grant);
                DisposeStoreLeaseBestEffort(storeLease);
                throw;
            }

            return new CallbackLease(() =>
            {
                grant.IsActive = false;
                _activeGrants.Remove(grant);
                Exception storeError = null;
                try
                {
                    storeLease.Dispose();
                }
                catch (Exception ex)
                {
                    storeError = ex;
                }

                Exception cloneError = null;
                try
                {
                    RevokeGrantClones(grant);
                }
                catch (Exception ex)
                {
                    cloneError = ex;
                }

                if (storeError != null && cloneError != null)
                    throw new AggregateException(storeError, cloneError);
                if (storeError != null)
                    throw storeError;
                if (cloneError != null)
                    throw cloneError;
            });
        }

        private List<ActiveGrant> CollectMatchingGrants(TKey definition, TStatType statType)
        {
            List<ActiveGrant> matched = null;
            for (int g = 0; g < _activeGrants.Count; g++)
            {
                var grant = _activeGrants[g];
                if (!_statTypeComparer.Equals(grant.StatType, statType))
                    continue;
                if (!grant.IsGlobal && !_keyComparer.Equals(grant.Definition, definition))
                    continue;
                (matched ??= new List<ActiveGrant>()).Add(grant);
            }
            return matched;
        }

        private static void SwapPinnedBucket(ref RegistrationList pinned, RegistrationList replacement)
        {
            if (ReferenceEquals(pinned, replacement)) return;
            if (pinned != null) pinned.PinCount--;
            pinned = replacement;
            if (pinned != null) pinned.PinCount++;
        }

        private void AttachCollectedGrantsToStat(
            List<ActiveGrant> collected,
            long startGrantId,
            long startClearGeneration,
            RegistrationList bucket,
            TKey definition,
            TStatType statType,
            Stat stat,
            List<(ActiveGrant Grant, StatModifier Clone)> recorded,
            bool abortOnClear)
        {
            HashSet<long> processedGrantIds = null;

            if (collected != null)
            {
                processedGrantIds = new HashSet<long>();
                for (int g = 0; g < collected.Count; g++)
                {
                    if (abortOnClear && _clearGeneration != startClearGeneration)
                        return;
                    var grant = collected[g];
                    if (!grant.IsActive)
                        continue;
                    processedGrantIds.Add(grant.GrantId);
                    AttachGrantModifiersToStat(grant, stat, recorded, abortOnClear, startClearGeneration);
                }
            }

            // Converge on any brand-new grants added during ClearModifiers() or AddModifier() callbacks
            // using immutable snapshots of _activeGrants so concurrent disposals cannot shift indices.
            long scannedUpToGrantId = startGrantId;
            while (_nextGrantId > scannedUpToGrantId)
            {
                if (abortOnClear && _clearGeneration != startClearGeneration)
                    return;
                long batchHighWater = _nextGrantId;
                var snapshot = _activeGrants.ToArray();
                for (int g = 0; g < snapshot.Length; g++)
                {
                    if (abortOnClear && _clearGeneration != startClearGeneration)
                        return;
                    var grant = snapshot[g];
                    if (!grant.IsActive || grant.GrantId <= startGrantId)
                        continue;
                    if (processedGrantIds != null && processedGrantIds.Contains(grant.GrantId))
                        continue;

                    bool sameEpoch = _clearGeneration == startClearGeneration;
                    bool matches = sameEpoch
                        ? grant.HasRecordedBucket(bucket)
                        : (_statTypeComparer.Equals(grant.StatType, statType) &&
                           (grant.IsGlobal || _keyComparer.Equals(grant.Definition, definition)));
                    if (!matches)
                        continue;

                    (processedGrantIds ??= new HashSet<long>()).Add(grant.GrantId);
                    AttachGrantModifiersToStat(grant, stat, recorded, abortOnClear, startClearGeneration);
                }
                scannedUpToGrantId = batchHighWater;
            }

            PruneInactiveRecordedClones(stat, recorded);
        }

        private void AttachGrantModifiersToStat(
            ActiveGrant grant,
            Stat stat,
            List<(ActiveGrant Grant, StatModifier Clone)> recorded,
            bool abortOnClear,
            long startClearGeneration)
        {
            for (int m = 0; m < grant.StoredModifiers.Count; m++)
            {
                if (!grant.IsActive || (abortOnClear && _clearGeneration != startClearGeneration))
                    break;
                long clearBefore = _clearGeneration;
                var clone = CloneModifier(grant.StoredModifiers[m], grant.GrantToken);
                grant.LiveClones.Add((stat, clone));
                recorded.Add((grant, clone));
                stat.AddModifier(clone);

                // If Clear() or Dispose() invalidated this (or earlier) grants while stat is not yet
                // in _statBindings, immediately revoke every inactive clone we added during this transition.
                if (!grant.IsActive || _clearGeneration != clearBefore)
                {
                    PruneInactiveRecordedClones(stat, recorded);
                    if (!grant.IsActive || (abortOnClear && _clearGeneration != startClearGeneration))
                        break;
                }
            }
        }

        private void PruneInactiveRecordedClones(Stat stat, List<(ActiveGrant Grant, StatModifier Clone)> recorded)
        {
            for (int i = recorded.Count - 1; i >= 0; i--)
            {
                var rec = recorded[i];
                if (!rec.Grant.IsActive)
                {
                    rec.Grant.RemoveClonesForStat(stat);
                    RevokeSingleCloneBestEffort(stat, rec.Clone);
                    recorded.RemoveAt(i);
                }
            }
        }

        private void RevokeAllRecordedClones(Stat stat, List<(ActiveGrant Grant, StatModifier Clone)> recorded)
        {
            for (int i = recorded.Count - 1; i >= 0; i--)
            {
                var rec = recorded[i];
                rec.Grant.RemoveClonesForStat(stat);
                RevokeSingleCloneBestEffort(stat, rec.Clone);
            }
            recorded.Clear();
        }

        private RegistrationList GetOrCreateBucket(TKey definition, TStatType statType)
        {
            if (!_registeredStats.TryGetValue(definition, out var byStat))
            {
                var created = new RegistrationList();
                byStat = new Dictionary<TStatType, RegistrationList>(_statTypeComparer)
                {
                    [statType] = created
                };
                _registeredStats[definition] = byStat;
                return created;
            }

            if (!byStat.TryGetValue(statType, out var existing))
            {
                existing = new RegistrationList();
                byStat[statType] = existing;
            }
            return existing;
        }

        private void QueueOrPruneEmptyBucket(TKey definition, TStatType statType, RegistrationList bucket)
        {
            if (bucket.Count != 0 || bucket.PinCount != 0) return;
            _pendingBucketPrunes.Add((definition, statType, bucket));
        }

        private bool TryPruneEmptyBucketNow(TKey definition, TStatType statType, RegistrationList bucket)
        {
            if (bucket.Count != 0 || bucket.PinCount != 0) return true;
            try
            {
                if (_registeredStats.TryGetValue(definition, out var byStat) &&
                    byStat.TryGetValue(statType, out var current) &&
                    ReferenceEquals(current, bucket))
                {
                    byStat.Remove(statType);
                    if (byStat.Count == 0)
                        _registeredStats.Remove(definition);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool DetachBindingOnly(TKey definition, TStatType statType, Stat stat)
        {
            if (!_registeredStats.TryGetValue(definition, out var byStat) ||
                !byStat.TryGetValue(statType, out var registrations) ||
                !registrations.Remove(stat))
                return false;

            _statBindings.Remove(stat);
            for (int i = 0; i < _activeGrants.Count; i++)
                _activeGrants[i].RemoveClonesForStat(stat);
            if (registrations.Count == 0 && registrations.PinCount == 0)
            {
                byStat.Remove(statType);
                if (byStat.Count == 0) _registeredStats.Remove(definition);
            }
            return true;
        }

        private void DisposeStoreLeaseBestEffort(IDisposable storeLease)
        {
            if (storeLease == null) return;
            try
            {
                storeLease.Dispose();
                return;
            }
            catch
            {
                // Immediate retry handles single-shot transient comparer faults during abort rollback.
            }

            try
            {
                storeLease.Dispose();
            }
            catch
            {
                _pendingStoreDisposals.Add(storeLease);
            }
        }

        private void RevokeSingleCloneBestEffort(Stat stat, StatModifier clone)
        {
            try
            {
                stat.RemoveModifier(clone);
                return;
            }
            catch
            {
                // Immediate retry handles single-shot transient callback failures during abort rollback.
            }

            try
            {
                stat.RemoveModifier(clone);
            }
            catch
            {
                _pendingRevocations.Add((stat, clone));
            }
        }

        private void RollbackGrantClonesBestEffort(ActiveGrant grant)
        {
            try
            {
                RevokeGrantClones(grant);
            }
            catch
            {
                // Immediate retry for single-shot transient RemoveModifier failures when no lease is returned.
            }

            if (grant.LiveClones.Count > 0)
            {
                try
                {
                    RevokeGrantClones(grant);
                }
                catch
                {
                    // Retain any persistently failing clones so subsequent registry operations drain them.
                }
            }

            if (grant.LiveClones.Count > 0)
            {
                for (int i = 0; i < grant.LiveClones.Count; i++)
                    _pendingRevocations.Add(grant.LiveClones[i]);
                grant.LiveClones.Clear();
            }
        }

        private void DrainPendingRevocations()
        {
            if (_pendingStoreDisposals.Count > 0)
            {
                var leases = _pendingStoreDisposals.ToArray();
                _pendingStoreDisposals.Clear();
                for (int i = leases.Length - 1; i >= 0; i--)
                {
                    try
                    {
                        leases[i].Dispose();
                    }
                    catch
                    {
                        _pendingStoreDisposals.Add(leases[i]);
                    }
                }
            }

            if (_pendingBucketPrunes.Count > 0)
            {
                var prunes = _pendingBucketPrunes.ToArray();
                _pendingBucketPrunes.Clear();
                for (int i = 0; i < prunes.Length; i++)
                {
                    var p = prunes[i];
                    if (!TryPruneEmptyBucketNow(p.Definition, p.StatType, p.Bucket))
                        _pendingBucketPrunes.Add(p);
                }
            }

            if (_pendingRevocations.Count == 0) return;
            var snapshot = _pendingRevocations.ToArray();
            _pendingRevocations.Clear();

            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                var item = snapshot[i];
                try
                {
                    item.Stat.RemoveModifier(item.Clone);
                }
                catch
                {
                    _pendingRevocations.Add(item);
                }
            }
        }

        private static StatModifier CloneModifier(StatModifier sourceMod, object source)
        {
            return new StatModifier(sourceMod.Value, sourceMod.ModType, sourceMod.Order, source)
            {
                Formula = sourceMod.Formula
            };
        }

        private static bool IsNullValue<T>(T value) =>
            default(T) == null && EqualityComparer<T>.Default.Equals(value, default);

        private void ApplyGrantToLiveStats(ActiveGrant grant)
        {
            if (!grant.IsGlobal)
            {
                if (_registeredStats.TryGetValue(grant.Definition, out var byStat) &&
                    byStat.TryGetValue(grant.StatType, out var registrations))
                {
                    grant.RecordBucket(registrations);
                    var stats = registrations.Snapshot();
                    for (int i = 0; i < stats.Length; i++)
                    {
                        for (int j = 0; j < grant.StoredModifiers.Count; j++)
                        {
                            if (!grant.IsActive) return;
                            var clone = CloneModifier(grant.StoredModifiers[j], grant.GrantToken);
                            grant.LiveClones.Add((stats[i], clone));
                            stats[i].AddModifier(clone);
                        }
                    }
                }
                return;
            }

            foreach (var byStat in _registeredStats.Values)
            {
                if (!byStat.TryGetValue(grant.StatType, out var registrations)) continue;
                grant.RecordBucket(registrations);
                var stats = registrations.Snapshot();
                for (int i = 0; i < stats.Length; i++)
                {
                    for (int j = 0; j < grant.StoredModifiers.Count; j++)
                    {
                        if (!grant.IsActive) return;
                        var clone = CloneModifier(grant.StoredModifiers[j], grant.GrantToken);
                        grant.LiveClones.Add((stats[i], clone));
                        stats[i].AddModifier(clone);
                    }
                }
            }
        }

        private static void RevokeGrantClones(ActiveGrant grant)
        {
            if (grant.LiveClones.Count == 0) return;
            var snapshot = grant.LiveClones.ToArray();
            grant.LiveClones.Clear();

            List<(Stat Stat, StatModifier Clone)> failed = null;
            List<Exception> errors = null;

            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                var item = snapshot[i];
                try
                {
                    item.Stat.RemoveModifier(item.Clone);
                }
                catch (Exception ex)
                {
                    (failed ??= new List<(Stat, StatModifier)>()).Add(item);
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            if (failed != null)
            {
                // failed was collected in LIFO order; inserting each at index 0 preserves original order for retry.
                for (int i = 0; i < failed.Count; i++)
                    grant.LiveClones.Insert(0, failed[i]);
            }

            if (errors != null)
            {
                if (errors.Count == 1) throw errors[0];
                throw new AggregateException(errors);
            }
        }

        private sealed class EmptyLease : IDisposable
        {
            internal static readonly EmptyLease Instance = new EmptyLease();
            public void Dispose() { }
        }

        private sealed class CallbackLease : IDisposable
        {
            private Action _onDispose;
            private bool _disposing;

            internal CallbackLease(Action onDispose) => _onDispose = onDispose;

            public void Dispose()
            {
                var action = _onDispose;
                if (action == null || _disposing) return;
                _disposing = true;
                try
                {
                    action();
                    _onDispose = null;
                }
                finally
                {
                    _disposing = false;
                }
            }
        }
    }
}
