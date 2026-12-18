using System;
using System.Collections.Generic;

namespace ZeroEngine.StatSystem.Core
{
    internal static class DefinitionStatModifierScratchGuard
    {
        [ThreadStatic]
        private static List<object> _activeScratches;

        internal static bool TryEnter(object scratch)
        {
            var list = _activeScratches;
            if (list == null)
            {
                list = new List<object>(4);
                _activeScratches = list;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], scratch))
                    return false;
            }
            list.Add(scratch);
            return true;
        }

        internal static void Exit(object scratch)
        {
            var list = _activeScratches;
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(list[i], scratch))
                {
                    list.RemoveAt(i);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Engine-independent store for definition-scoped and global stat modifiers.
    /// Guarantees per-grant unique identity for leak-free lease disposal, full comparer consistency,
    /// copy-then-commit atomic rollback, stable chronological tie-breaking matching live
    /// <c>ZeroEngine.StatSystem.Stat</c> insertion order, and zero-allocation warm read-only evaluation.
    /// </summary>
    public sealed class DefinitionStatModifierStore<TKey, TStatType, TModifier, TSource, TAdapter>
        where TModifier : class
        where TAdapter : struct, IStatModifierAdapter<TModifier, TSource>
    {
        private readonly struct StoredEntry
        {
            public readonly long GrantId;
            public readonly long Sequence;
            public readonly TModifier Modifier;

            public StoredEntry(long grantId, long sequence, TModifier modifier)
            {
                GrantId = grantId;
                Sequence = sequence;
                Modifier = modifier;
            }
        }

        private Dictionary<TStatType, List<StoredEntry>> _globalModifiers;
        private Dictionary<TKey, Dictionary<TStatType, List<StoredEntry>>> _definitionModifiers;
        private readonly IEqualityComparer<TKey> _keyComparer;
        private readonly IEqualityComparer<TStatType> _statTypeComparer;
        private readonly Comparison<TModifier> _comparison;
        private readonly Comparison<StoredEntry> _entryComparison;
        private readonly IEqualityComparer<TSource> _sourceComparer;
        private readonly TAdapter _adapter;
        private readonly List<TModifier> _internalEvalScratch = new List<TModifier>(16);
        private bool _evalScratchInUse;
        private long _nextGrantId;
        private long _nextSequence;

        public DefinitionStatModifierStore(
            Comparison<TModifier> comparison = null,
            IEqualityComparer<TKey> keyComparer = null,
            IEqualityComparer<TStatType> statTypeComparer = null,
            IEqualityComparer<TSource> sourceComparer = null,
            TAdapter adapter = default)
        {
            _adapter = adapter;
            _comparison = comparison ?? DefaultOrderComparison;
            _entryComparison = CompareEntries;
            _keyComparer = keyComparer;
            _statTypeComparer = statTypeComparer;
            _globalModifiers = new Dictionary<TStatType, List<StoredEntry>>(statTypeComparer);
            _definitionModifiers = new Dictionary<TKey, Dictionary<TStatType, List<StoredEntry>>>(keyComparer);
            _sourceComparer = sourceComparer ?? EqualityComparer<TSource>.Default;
        }

        public int DefinitionKeyCount => _definitionModifiers.Count;
        public int GlobalStatCount => _globalModifiers.Count;

        public int ActiveDefinitionModifierCount
        {
            get
            {
                int total = 0;
                foreach (var byStat in _definitionModifiers.Values)
                    foreach (var list in byStat.Values)
                        total += list.Count;
                return total;
            }
        }

        public int ActiveGlobalModifierCount
        {
            get
            {
                int total = 0;
                foreach (var list in _globalModifiers.Values)
                    total += list.Count;
                return total;
            }
        }

        public IDisposable Apply(TKey key, TStatType statType, IReadOnlyList<TModifier> modifiers)
        {
            if (IsNullValue(statType))
                throw new ArgumentNullException(nameof(statType));
            if (modifiers == null || modifiers.Count == 0)
                return EmptyLease.Instance;

            var snapshot = CopyNonNull(modifiers);
            if (snapshot.Count == 0)
                return EmptyLease.Instance;

            if (IsNullValue(key))
                return ApplyGlobalInternal(statType, snapshot);

            long grantId = ++_nextGrantId;
            AddDefinitionInternal(key, statType, grantId, snapshot);
            return new SingleGrantLease(() => RemoveDefinitionByGrant(key, statType, grantId));
        }

        public IDisposable ApplyGlobal(TStatType statType, IReadOnlyList<TModifier> modifiers)
        {
            if (IsNullValue(statType))
                throw new ArgumentNullException(nameof(statType));
            if (modifiers == null || modifiers.Count == 0)
                return EmptyLease.Instance;

            var snapshot = CopyNonNull(modifiers);
            if (snapshot.Count == 0)
                return EmptyLease.Instance;

            return ApplyGlobalInternal(statType, snapshot);
        }

        public int Remove(TKey key, TStatType statType, IReadOnlyList<TModifier> modifiers, TSource source)
        {
            if (IsNullValue(statType) || modifiers == null || modifiers.Count == 0) return 0;
            if (IsNullValue(key)) return RemoveGlobal(statType, modifiers, source);

            if (!_definitionModifiers.TryGetValue(key, out var byStat) ||
                !byStat.TryGetValue(statType, out var list))
                return 0;

            int removed = RemoveMatchingEntries(list, modifiers, source);
            PruneDefinitionBucket(key, statType, byStat, list);
            return removed;
        }

        public int RemoveGlobal(TStatType statType, IReadOnlyList<TModifier> modifiers, TSource source)
        {
            if (IsNullValue(statType) || modifiers == null || modifiers.Count == 0) return 0;
            if (!_globalModifiers.TryGetValue(statType, out var list)) return 0;

            int removed = RemoveMatchingEntries(list, modifiers, source);
            if (list.Count == 0) _globalModifiers.Remove(statType);
            return removed;
        }

        public int RemoveBySource(TSource source)
        {
            // Stage complete replacement dictionaries before swapping references so any exception
            // in _sourceComparer, _statTypeComparer, or _keyComparer leaves storage completely unchanged.
            int removed = 0;
            bool globalsChanged = false;
            var stagedGlobals = new List<KeyValuePair<TStatType, List<StoredEntry>>>(_globalModifiers.Count);

            foreach (var pair in _globalModifiers)
            {
                int bucketRemoved = FilterEntriesExcludingSource(pair.Value, source, out var kept);
                if (bucketRemoved == 0)
                {
                    stagedGlobals.Add(pair);
                    continue;
                }
                globalsChanged = true;
                removed += bucketRemoved;
                if (kept.Count > 0)
                    stagedGlobals.Add(new KeyValuePair<TStatType, List<StoredEntry>>(pair.Key, kept));
            }

            bool defsChanged = false;
            var stagedDefs = new List<(TKey Key, Dictionary<TStatType, List<StoredEntry>> Reused, List<KeyValuePair<TStatType, List<StoredEntry>>> Rebuilt)>(_definitionModifiers.Count);

            foreach (var keyPair in _definitionModifiers)
            {
                bool keyChanged = false;
                List<KeyValuePair<TStatType, List<StoredEntry>>> stagedByStat = null;
                foreach (var statPair in keyPair.Value)
                {
                    int bucketRemoved = FilterEntriesExcludingSource(statPair.Value, source, out var kept);
                    if (bucketRemoved == 0)
                    {
                        if (stagedByStat != null)
                            stagedByStat.Add(statPair);
                        continue;
                    }

                    if (!keyChanged)
                    {
                        keyChanged = true;
                        defsChanged = true;
                        stagedByStat = new List<KeyValuePair<TStatType, List<StoredEntry>>>(keyPair.Value.Count);
                        foreach (var prior in keyPair.Value)
                        {
                            if (ReferenceEquals(prior.Value, statPair.Value))
                                break;
                            stagedByStat.Add(prior);
                        }
                    }

                    removed += bucketRemoved;
                    if (kept.Count > 0)
                        stagedByStat.Add(new KeyValuePair<TStatType, List<StoredEntry>>(statPair.Key, kept));
                }

                if (!keyChanged)
                {
                    stagedDefs.Add((keyPair.Key, keyPair.Value, null));
                }
                else if (stagedByStat.Count > 0)
                {
                    stagedDefs.Add((keyPair.Key, null, stagedByStat));
                }
            }

            if (removed == 0)
                return 0;

            var nextGlobals = _globalModifiers;
            if (globalsChanged)
            {
                nextGlobals = new Dictionary<TStatType, List<StoredEntry>>(stagedGlobals.Count, _statTypeComparer);
                for (int i = 0; i < stagedGlobals.Count; i++)
                    nextGlobals[stagedGlobals[i].Key] = stagedGlobals[i].Value;
            }

            var nextDefs = _definitionModifiers;
            if (defsChanged)
            {
                nextDefs = new Dictionary<TKey, Dictionary<TStatType, List<StoredEntry>>>(stagedDefs.Count, _keyComparer);
                for (int i = 0; i < stagedDefs.Count; i++)
                {
                    var item = stagedDefs[i];
                    if (item.Reused != null)
                    {
                        nextDefs[item.Key] = item.Reused;
                    }
                    else
                    {
                        var rebuiltByStat = new Dictionary<TStatType, List<StoredEntry>>(item.Rebuilt.Count, _statTypeComparer);
                        for (int j = 0; j < item.Rebuilt.Count; j++)
                            rebuiltByStat[item.Rebuilt[j].Key] = item.Rebuilt[j].Value;
                        nextDefs[item.Key] = rebuiltByStat;
                    }
                }
            }

            _globalModifiers = nextGlobals;
            _definitionModifiers = nextDefs;
            return removed;
        }

        public void CopyModifiersTo(TKey key, TStatType statType, Action<TModifier> visitor)
        {
            if (visitor == null) throw new ArgumentNullException(nameof(visitor));
            if (IsNullValue(statType)) return;

            GetBuckets(key, statType, out var specific, out var global);
            if (specific == null && global == null)
                return;

            var snapshot = new List<TModifier>((specific?.Count ?? 0) + (global?.Count ?? 0));
            FillOrderedModifiers(specific, global, snapshot);
            for (int i = 0; i < snapshot.Count; i++)
                visitor(snapshot[i]);
        }

        public bool HasModifiers(TKey key, TStatType statType)
        {
            if (IsNullValue(statType)) return false;
            if (!IsNullValue(key) &&
                _definitionModifiers.TryGetValue(key, out var byStat) &&
                byStat.TryGetValue(statType, out var specific) &&
                specific.Count > 0)
                return true;

            return _globalModifiers.TryGetValue(statType, out var global) && global.Count > 0;
        }

        public float EvaluateOrdered(
            TKey key,
            TStatType statType,
            float baseValue,
            bool ceiling = false,
            bool allowNegative = true,
            List<TModifier> scratch = null)
        {
            if (IsNullValue(statType))
                return ApplyPostBounds(baseValue, ceiling, allowNegative);

            GetBuckets(key, statType, out var specific, out var global);
            if (specific == null && global == null)
                return ApplyPostBounds(baseValue, ceiling, allowNegative);

            var buffer = AcquireEvalBuffer(scratch, specific, global, out bool releaseInternal, out bool releaseCaller);
            try
            {
                FillOrderedModifiers(specific, global, buffer);
                return StatKernel<TModifier, TSource, TAdapter>.EvaluateOrdered(
                    baseValue, buffer, ceiling, allowNegative, _adapter);
            }
            finally
            {
                ReleaseEvalBuffer(buffer, releaseInternal, releaseCaller);
            }
        }

        public float EvaluateGrouped(
            TKey key,
            TStatType statType,
            float baseValue,
            float minimum = float.MinValue,
            float maximum = float.MaxValue,
            List<TModifier> scratch = null)
        {
            if (IsNullValue(statType))
                return (float)Math.Round(StatCurrentValue.Clamp(baseValue, minimum, maximum), 4);

            GetBuckets(key, statType, out var specific, out var global);
            if (specific == null && global == null)
                return (float)Math.Round(StatCurrentValue.Clamp(baseValue, minimum, maximum), 4);

            var buffer = AcquireEvalBuffer(scratch, specific, global, out bool releaseInternal, out bool releaseCaller);
            try
            {
                FillOrderedModifiers(specific, global, buffer);
                return StatKernel<TModifier, TSource, TAdapter>.EvaluateGrouped(
                    baseValue, buffer, minimum, maximum, _adapter);
            }
            finally
            {
                ReleaseEvalBuffer(buffer, releaseInternal, releaseCaller);
            }
        }

        public void Clear()
        {
            _definitionModifiers.Clear();
            _globalModifiers.Clear();
        }

        private IDisposable ApplyGlobalInternal(TStatType statType, List<TModifier> snapshot)
        {
            long grantId = ++_nextGrantId;
            AddGlobalInternal(statType, grantId, snapshot);
            return new SingleGrantLease(() => RemoveGlobalByGrant(statType, grantId));
        }

        private void AddDefinitionInternal(TKey key, TStatType statType, long grantId, List<TModifier> modifiers)
        {
            List<StoredEntry> existing = null;
            if (_definitionModifiers.TryGetValue(key, out var existingByStat))
                existingByStat.TryGetValue(statType, out existing);

            // Build and sort a complete replacement list BEFORE mutating any dictionary.
            var next = BuildMergedSortedList(existing, grantId, modifiers);

            if (existingByStat == null)
            {
                existingByStat = new Dictionary<TStatType, List<StoredEntry>>(_statTypeComparer)
                {
                    [statType] = next
                };
                _definitionModifiers[key] = existingByStat;
            }
            else
            {
                existingByStat[statType] = next;
            }
        }

        private void AddGlobalInternal(TStatType statType, long grantId, List<TModifier> modifiers)
        {
            _globalModifiers.TryGetValue(statType, out var existing);
            var next = BuildMergedSortedList(existing, grantId, modifiers);
            _globalModifiers[statType] = next;
        }

        private List<StoredEntry> BuildMergedSortedList(List<StoredEntry> existing, long grantId, List<TModifier> modifiers)
        {
            int existingCount = existing != null ? existing.Count : 0;
            var combined = new List<StoredEntry>(existingCount + modifiers.Count);
            if (existing != null)
                combined.AddRange(existing);

            long seq = _nextSequence;
            for (int i = 0; i < modifiers.Count; i++)
                combined.Add(new StoredEntry(grantId, ++seq, modifiers[i]));

            SortEntriesStable(combined);
            _nextSequence = seq;
            return combined;
        }

        private void RemoveDefinitionByGrant(TKey key, TStatType statType, long grantId)
        {
            if (!_definitionModifiers.TryGetValue(key, out var byStat) ||
                !byStat.TryGetValue(statType, out var list))
                return;

            RemoveEntriesByGrant(list, grantId);
            PruneDefinitionBucket(key, statType, byStat, list);
        }

        private void RemoveGlobalByGrant(TStatType statType, long grantId)
        {
            if (!_globalModifiers.TryGetValue(statType, out var list)) return;
            RemoveEntriesByGrant(list, grantId);
            if (list.Count == 0) _globalModifiers.Remove(statType);
        }

        private static void RemoveEntriesByGrant(List<StoredEntry> list, long grantId)
        {
            int write = 0;
            for (int read = 0; read < list.Count; read++)
            {
                if (list[read].GrantId != grantId)
                    list[write++] = list[read];
            }
            if (write < list.Count)
                list.RemoveRange(write, list.Count - write);
        }

        private int RemoveMatchingEntries(List<StoredEntry> list, IReadOnlyList<TModifier> modifiers, TSource source)
        {
            int removed = 0;
            for (int i = 0; i < modifiers.Count; i++)
            {
                var requested = modifiers[i];
                if (requested == null) continue;
                for (int j = 0; j < list.Count; j++)
                {
                    if (_adapter.Matches(list[j].Modifier, requested, source))
                    {
                        list.RemoveAt(j);
                        removed++;
                        break;
                    }
                }
            }
            return removed;
        }

        private int FilterEntriesExcludingSource(List<StoredEntry> list, TSource source, out List<StoredEntry> kept)
        {
            kept = null;
            int removed = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (_sourceComparer.Equals(_adapter.Source(list[i].Modifier), source))
                {
                    if (kept == null)
                    {
                        kept = new List<StoredEntry>(list.Count - 1);
                        for (int k = 0; k < i; k++) kept.Add(list[k]);
                    }
                    removed++;
                }
                else if (kept != null)
                {
                    kept.Add(list[i]);
                }
            }
            return removed;
        }

        private void PruneDefinitionBucket(
            TKey key,
            TStatType statType,
            Dictionary<TStatType, List<StoredEntry>> byStat,
            List<StoredEntry> list)
        {
            if (list.Count == 0) byStat.Remove(statType);
            if (byStat.Count == 0) _definitionModifiers.Remove(key);
        }

        private void GetBuckets(TKey key, TStatType statType, out List<StoredEntry> specific, out List<StoredEntry> global)
        {
            specific = null;
            if (!IsNullValue(key) &&
                _definitionModifiers.TryGetValue(key, out var byStat) &&
                byStat.TryGetValue(statType, out var foundSpecific) &&
                foundSpecific.Count > 0)
            {
                specific = foundSpecific;
            }

            global = null;
            if (_globalModifiers.TryGetValue(statType, out var foundGlobal) && foundGlobal.Count > 0)
                global = foundGlobal;
        }

        private List<TModifier> AcquireEvalBuffer(
            List<TModifier> callerScratch,
            List<StoredEntry> specific,
            List<StoredEntry> global,
            out bool releaseInternal,
            out bool releaseCaller)
        {
            releaseInternal = false;
            releaseCaller = false;

            if (callerScratch != null && DefinitionStatModifierScratchGuard.TryEnter(callerScratch))
            {
                callerScratch.Clear();
                releaseCaller = true;
                return callerScratch;
            }

            if (!_evalScratchInUse)
            {
                _evalScratchInUse = true;
                _internalEvalScratch.Clear();
                releaseInternal = true;
                return _internalEvalScratch;
            }

            return new List<TModifier>((specific?.Count ?? 0) + (global?.Count ?? 0));
        }

        private void ReleaseEvalBuffer(List<TModifier> buffer, bool releaseInternal, bool releaseCaller)
        {
            if (releaseCaller)
                DefinitionStatModifierScratchGuard.Exit(buffer);
            if (releaseInternal)
            {
                _internalEvalScratch.Clear();
                _evalScratchInUse = false;
            }
        }

        private void FillOrderedModifiers(List<StoredEntry> specific, List<StoredEntry> global, List<TModifier> destination)
        {
            if (global == null)
            {
                for (int i = 0; i < specific.Count; i++)
                    destination.Add(specific[i].Modifier);
                return;
            }

            if (specific == null)
            {
                for (int i = 0; i < global.Count; i++)
                    destination.Add(global[i].Modifier);
                return;
            }

            int ia = 0, ib = 0, ca = specific.Count, cb = global.Count;
            while (ia < ca && ib < cb)
            {
                if (CompareEntries(specific[ia], global[ib]) <= 0)
                    destination.Add(specific[ia++].Modifier);
                else
                    destination.Add(global[ib++].Modifier);
            }
            while (ia < ca) destination.Add(specific[ia++].Modifier);
            while (ib < cb) destination.Add(global[ib++].Modifier);
        }

        private int CompareEntries(StoredEntry x, StoredEntry y)
        {
            int cmp = _comparison(x.Modifier, y.Modifier);
            return cmp != 0 ? cmp : x.Sequence.CompareTo(y.Sequence);
        }

        private void SortEntriesStable(List<StoredEntry> list)
        {
            int count = list.Count;
            if (count <= 1) return;
            if (count <= 32)
            {
                for (int i = 1; i < count; i++)
                {
                    var key = list[i];
                    int j = i - 1;
                    while (j >= 0 && _entryComparison(list[j], key) > 0)
                    {
                        list[j + 1] = list[j];
                        j--;
                    }
                    list[j + 1] = key;
                }
                return;
            }
            // _entryComparison is a strict total order (unique monotonic Sequence tie-breaker),
            // so List.Sort produces the exact same stable chronological order for any N.
            list.Sort(_entryComparison);
        }

        private static bool IsNullValue<T>(T value) =>
            default(T) == null && EqualityComparer<T>.Default.Equals(value, default);

        private static List<TModifier> CopyNonNull(IReadOnlyList<TModifier> source)
        {
            var copy = new List<TModifier>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null) copy.Add(source[i]);
            }
            return copy;
        }

        private static float ApplyPostBounds(float value, bool ceiling, bool allowNegative)
        {
            if (ceiling) value = (float)Math.Ceiling(value);
            if (!allowNegative && value < 0f) value = 0f;
            if (value > int.MaxValue) value = int.MaxValue;
            return value;
        }

        private int DefaultOrderComparison(TModifier x, TModifier y)
        {
            return _adapter.Order(x).CompareTo(_adapter.Order(y));
        }

        private sealed class EmptyLease : IDisposable
        {
            internal static readonly EmptyLease Instance = new EmptyLease();
            public void Dispose() { }
        }

        private sealed class SingleGrantLease : IDisposable
        {
            private Action _onDispose;
            private bool _disposing;

            internal SingleGrantLease(Action onDispose) => _onDispose = onDispose;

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
