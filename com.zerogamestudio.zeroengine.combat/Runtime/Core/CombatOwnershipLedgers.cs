using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace ZeroEngine.Combat.Core
{
    // A false token still owns immunity. Keep ownership and positive sources separate so
    // replacing or removing one token never has to walk all the other sources.
    internal struct CombatSourceFlags
    {
        private readonly Dictionary<object, bool> tokens;
        private int positiveCount;
        private bool notifying;
        private Action<bool> changed;
        private Delegate[] cachedChangedList;
        public bool Value { get; private set; }
        public bool Any => positiveCount != 0;
        public int Count => tokens.Count;
        public event Action<bool> Changed
        {
            add
            {
                changed += value;
                cachedChangedList = null;
            }
            remove
            {
                changed -= value;
                cachedChangedList = null;
            }
        }

        public CombatSourceFlags(bool initial)
        {
            this = default;
            tokens = new Dictionary<object, bool>();
            Value = initial;
        }

        public void Set(object sourceToken, bool value)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (tokens.TryGetValue(sourceToken, out bool prior) && prior == value) return;
            tokens[sourceToken] = value;
            if (value != prior) positiveCount += value ? 1 : -1;
        }

        public void Remove(object sourceToken)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (tokens.Remove(sourceToken, out bool prior) && prior) positiveCount--;
        }

        public void Clear()
        {
            tokens.Clear();
            positiveCount = 0;
        }

        public void Publish(bool next)
        {
            if (Value == next) return;
            Value = next;
            if (notifying) return;
            notifying = true;
            List<Exception> exceptions = null;
            try
            {
                // Complete each listener snapshot even after a throw. A reentrant write
                // changes Value immediately, and only the final state needs another pass.
                do
                {
                    next = Value;
                    var snapshot = cachedChangedList;
                    if (snapshot == null)
                    {
                        var handlers = changed;
                        if (handlers == null) break;
                        snapshot = handlers.GetInvocationList();
                        cachedChangedList = snapshot;
                    }
                    for (int i = 0; i < snapshot.Length; i++)
                    {
                        try { ((Action<bool>)snapshot[i])(next); }
                        catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                    }
                }
                while (Value != next);
            }
            finally { notifying = false; }
            RethrowCollected(exceptions);
        }

        internal static void RethrowCollected(List<Exception> exceptions)
        {
            if (exceptions == null || exceptions.Count == 0) return;
            if (exceptions.Count == 1)
                ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
            throw new AggregateException(exceptions);
        }
    }

    /// <summary>
    /// Token-owned dodge / invulnerable-collision state ledger.
    /// Effective dodge is true when either the baseline default is true or any active source holds true.
    /// Reentrant listener mutations and listener exceptions still drain final live state to all subscribers
    /// before propagating exceptions so no subscriber is ever stranded with inverted state.
    /// </summary>
    public sealed class DodgeOwnershipLedger
    {
        private CombatSourceFlags sources;
        private bool defaultDodge;

        public DodgeOwnershipLedger(bool defaultDodge = false)
        {
            this.defaultDodge = defaultDodge;
            sources = new CombatSourceFlags(defaultDodge);
        }

        public bool DefaultDodge => defaultDodge;
        public bool EffectiveDodge { get => sources.Value; private set => sources.Publish(value); }
        public int ActiveSourceCount => sources.Count;
        public event Action<bool> EffectiveDodgeChanged
        {
            add => sources.Changed += value;
            remove => sources.Changed -= value;
        }

        public void SetDefault(bool value)
        {
            defaultDodge = value;
            EffectiveDodge = defaultDodge || sources.Any;
        }

        public void SetSource(object sourceToken, bool dodge)
        {
            sources.Set(sourceToken, dodge);
            EffectiveDodge = defaultDodge || sources.Any;
        }

        public void ClearSource(object sourceToken)
        {
            sources.Remove(sourceToken);
            EffectiveDodge = defaultDodge || sources.Any;
        }

        public void ClearAllSources()
        {
            sources.Clear();
            EffectiveDodge = defaultDodge;
        }
    }

    /// <summary>
    /// Token-owned damage immunity ledger tracking whether any active immunity source should display a visual indicator.
    /// Drains final live state to all subscribers even across reentrant mutations and exceptions.
    /// </summary>
    public sealed class DamageImmunityLedger
    {
        private CombatSourceFlags sources = new(false);
        public bool IsImmune => sources.Count > 0;
        public bool HasVisibleImmunity { get => sources.Value; private set => sources.Publish(value); }
        public int ActiveTokenCount => sources.Count;
        public event Action<bool> VisibleImmunityChanged
        {
            add => sources.Changed += value;
            remove => sources.Changed -= value;
        }

        public void SetSource(object sourceToken, bool showVisual = true)
        {
            sources.Set(sourceToken, showVisual);
            HasVisibleImmunity = sources.Any;
        }

        public void ClearSource(object sourceToken)
        {
            sources.Remove(sourceToken);
            HasVisibleImmunity = sources.Any;
        }

        public void ClearAllSources()
        {
            sources.Clear();
            HasVisibleImmunity = false;
        }
    }

    /// <summary>
    /// Generic token-owned super-armor level ledger supporting both permanent sources and
    /// cycle-attached sources that automatically invalidate when any non-attached source or baseline changes.
    /// Tracks attachment generation per token so stale queued invalidations are suppressed if a token has
    /// already been re-attached in a newer cycle, and drains all pending notifications across listener exceptions.
    /// </summary>
    public sealed class SuperArmorLedger<TLevel> where TLevel : struct
    {
        private readonly struct AttachedEntry
        {
            public readonly TLevel Level;
            public readonly int Generation;

            public AttachedEntry(TLevel level, int generation)
            {
                Level = level;
                Generation = generation;
            }
        }

        private readonly struct PendingInvalidation
        {
            public readonly object Token;
            public readonly int Generation;

            public PendingInvalidation(object token, int generation)
            {
                Token = token;
                Generation = generation;
            }
        }

        private readonly Dictionary<object, TLevel> activeSources = new();
        private readonly Dictionary<object, AttachedEntry> attachedSources = new();
        private readonly Dictionary<object, int> latestTokenGeneration = new();
        private readonly Queue<PendingInvalidation> pendingInvalidations = new();
        private readonly IComparer<TLevel> comparer;
        private TLevel baseline;
        private TLevel lastNotifiedLevel;
        private int nextAttachmentGeneration;
        private bool isNotifying;

        public SuperArmorLedger(TLevel baseline = default, IComparer<TLevel> comparer = null)
        {
            this.comparer = comparer ?? Comparer<TLevel>.Default;
            this.baseline = baseline;
            EffectiveLevel = baseline;
            lastNotifiedLevel = baseline;
        }

        private Action<TLevel> effectiveLevelChanged;
        private Delegate[] cachedEffectiveLevelChangedList;
        private Action<object> attachedSourceInvalidated;
        private Delegate[] cachedAttachedSourceInvalidatedList;

        public TLevel Baseline => baseline;
        public TLevel EffectiveLevel { get; private set; }
        public int CurrentCycle { get; private set; }
        public event Action<TLevel> EffectiveLevelChanged
        {
            add
            {
                effectiveLevelChanged += value;
                cachedEffectiveLevelChangedList = null;
            }
            remove
            {
                effectiveLevelChanged -= value;
                cachedEffectiveLevelChangedList = null;
            }
        }
        public event Action<object> AttachedSourceInvalidated
        {
            add
            {
                attachedSourceInvalidated += value;
                cachedAttachedSourceInvalidatedList = null;
            }
            remove
            {
                attachedSourceInvalidated -= value;
                cachedAttachedSourceInvalidatedList = null;
            }
        }

        public void SetBaseline(TLevel value)
        {
            if (comparer.Compare(baseline, value) == 0) return;
            baseline = value;
            AdvanceCycleAndQueueAttached();
            RecalculateAndNotify();
        }

        public void SetSource(object sourceToken, TLevel level)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeSources.TryGetValue(sourceToken, out var current) && comparer.Compare(current, level) == 0)
                return;

            attachedSources.Remove(sourceToken);
            activeSources[sourceToken] = level;
            latestTokenGeneration[sourceToken] = ++nextAttachmentGeneration;
            AdvanceCycleAndQueueAttached();
            RecalculateAndNotify();
        }

        public void SetAttachedToCurrentCycle(object sourceToken, TLevel level)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeSources.Remove(sourceToken))
                AdvanceCycleAndQueueAttached();

            int gen = ++nextAttachmentGeneration;
            attachedSources[sourceToken] = new AttachedEntry(level, gen);
            latestTokenGeneration[sourceToken] = gen;
            RecalculateAndNotify();
        }

        public void ClearSource(object sourceToken)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeSources.Remove(sourceToken))
            {
                AdvanceCycleAndQueueAttached();
                RecalculateAndNotify();
                return;
            }

            if (attachedSources.Remove(sourceToken))
                RecalculateAndNotify();
        }

        public void ClearAllSources()
        {
            if (activeSources.Count == 0 && attachedSources.Count == 0) return;

            bool hadActive = activeSources.Count > 0;
            activeSources.Clear();
            if (hadActive)
            {
                AdvanceCycleAndQueueAttached();
            }
            else
            {
                attachedSources.Clear();
            }

            RecalculateAndNotify();
        }

        private void AdvanceCycleAndQueueAttached()
        {
            CurrentCycle++;
            if (attachedSources.Count == 0) return;

            foreach (var kv in attachedSources)
                pendingInvalidations.Enqueue(new PendingInvalidation(kv.Key, kv.Value.Generation));
            attachedSources.Clear();
        }

        private void RecalculateAndNotify()
        {
            var max = baseline;
            foreach (var lvl in activeSources.Values)
            {
                if (comparer.Compare(lvl, max) > 0) max = lvl;
            }
            foreach (var entry in attachedSources.Values)
            {
                if (comparer.Compare(entry.Level, max) > 0) max = entry.Level;
            }

            EffectiveLevel = max;
            DrainNotifications();
        }

        private void DrainNotifications()
        {
            if (isNotifying) return;
            isNotifying = true;
            List<Exception> exceptions = null;
            try
            {
                while (pendingInvalidations.Count > 0 || comparer.Compare(EffectiveLevel, lastNotifiedLevel) != 0)
                {
                    while (pendingInvalidations.Count > 0)
                    {
                        var item = pendingInvalidations.Dequeue();
                        // Suppress stale invalidation if this token was superseded by a newer attachment or promotion
                        // to a permanent source (even if a subsequent cycle later invalidated that newer attachment).
                        if (latestTokenGeneration.TryGetValue(item.Token, out int latestGen) && latestGen > item.Generation)
                            continue;

                        var invSnapshot = cachedAttachedSourceInvalidatedList;
                        if (invSnapshot == null)
                        {
                            var invHandlers = attachedSourceInvalidated;
                            if (invHandlers == null) continue;
                            invSnapshot = invHandlers.GetInvocationList();
                            cachedAttachedSourceInvalidatedList = invSnapshot;
                        }
                        for (int i = 0; i < invSnapshot.Length; i++)
                        {
                            try { ((Action<object>)invSnapshot[i])(item.Token); }
                            catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                        }
                    }

                    if (comparer.Compare(EffectiveLevel, lastNotifiedLevel) != 0)
                    {
                        var publish = EffectiveLevel;
                        lastNotifiedLevel = publish;
                        var lvlSnapshot = cachedEffectiveLevelChangedList;
                        if (lvlSnapshot == null)
                        {
                            var lvlHandlers = effectiveLevelChanged;
                            if (lvlHandlers == null) continue;
                            lvlSnapshot = lvlHandlers.GetInvocationList();
                            cachedEffectiveLevelChangedList = lvlSnapshot;
                        }
                        for (int i = 0; i < lvlSnapshot.Length; i++)
                        {
                            try { ((Action<TLevel>)lvlSnapshot[i])(publish); }
                            catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                        }
                    }
                }
            }
            finally
            {
                isNotifying = false;
                if (pendingInvalidations.Count == 0 && latestTokenGeneration.Count > 0)
                    latestTokenGeneration.Clear();
            }

            CombatSourceFlags.RethrowCollected(exceptions);
        }
    }
}
