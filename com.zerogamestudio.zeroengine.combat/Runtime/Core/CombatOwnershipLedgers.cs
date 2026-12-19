using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace ZeroEngine.Combat.Core
{
    /// <summary>
    /// Token-owned dodge / invulnerable-collision state ledger.
    /// Effective dodge is true when either the baseline default is true or any active source holds true.
    /// Reentrant listener mutations and listener exceptions still drain final live state to all subscribers
    /// before propagating exceptions so no subscriber is ever stranded with inverted state.
    /// </summary>
    public sealed class DodgeOwnershipLedger
    {
        private readonly Dictionary<object, bool> activeSources = new();
        private bool defaultDodge;
        private bool lastNotifiedDodge;
        private bool isNotifying;

        public DodgeOwnershipLedger(bool defaultDodge = false)
        {
            this.defaultDodge = defaultDodge;
            EffectiveDodge = defaultDodge;
            lastNotifiedDodge = defaultDodge;
        }

        public bool DefaultDodge => defaultDodge;
        public bool EffectiveDodge { get; private set; }
        public int ActiveSourceCount => activeSources.Count;
        public event Action<bool> EffectiveDodgeChanged;

        public void SetDefault(bool value)
        {
            if (defaultDodge == value) return;
            defaultDodge = value;
            Recalculate();
        }

        public void SetSource(object sourceToken, bool dodge)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeSources.TryGetValue(sourceToken, out bool current) && current == dodge)
                return;

            activeSources[sourceToken] = dodge;
            Recalculate();
        }

        public void ClearSource(object sourceToken)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeSources.Remove(sourceToken))
                Recalculate();
        }

        public void ClearAllSources()
        {
            if (activeSources.Count == 0) return;
            activeSources.Clear();
            Recalculate();
        }

        private void Recalculate()
        {
            bool next = defaultDodge;
            if (!next)
            {
                foreach (var value in activeSources.Values)
                {
                    if (value)
                    {
                        next = true;
                        break;
                    }
                }
            }

            EffectiveDodge = next;
            DrainNotifications();
        }

        private void DrainNotifications()
        {
            if (isNotifying) return;
            isNotifying = true;
            List<Exception> exceptions = null;
            try
            {
                while (EffectiveDodge != lastNotifiedDodge)
                {
                    bool publish = EffectiveDodge;
                    lastNotifiedDodge = publish;
                    var handlers = EffectiveDodgeChanged;
                    if (handlers == null) continue;
                    foreach (Action<bool> handler in handlers.GetInvocationList())
                    {
                        try { handler(publish); }
                        catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                    }
                }
            }
            finally
            {
                isNotifying = false;
            }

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
    /// Token-owned damage immunity ledger tracking whether any active immunity source should display a visual indicator.
    /// Drains final live state to all subscribers even across reentrant mutations and exceptions.
    /// </summary>
    public sealed class DamageImmunityLedger
    {
        private readonly Dictionary<object, bool> activeTokens = new();
        private bool lastNotifiedVisible;
        private bool isNotifying;

        public bool IsImmune => activeTokens.Count > 0;
        public bool HasVisibleImmunity { get; private set; }
        public int ActiveTokenCount => activeTokens.Count;
        public event Action<bool> VisibleImmunityChanged;

        public void SetSource(object sourceToken, bool showVisual = true)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeTokens.TryGetValue(sourceToken, out bool existing) && existing == showVisual)
                return;

            activeTokens[sourceToken] = showVisual;
            Recalculate();
        }

        public void ClearSource(object sourceToken)
        {
            if (sourceToken == null) throw new ArgumentNullException(nameof(sourceToken));
            if (activeTokens.Remove(sourceToken))
                Recalculate();
        }

        public void ClearAllSources()
        {
            if (activeTokens.Count == 0) return;
            activeTokens.Clear();
            Recalculate();
        }

        private void Recalculate()
        {
            bool nextVisible = false;
            foreach (var show in activeTokens.Values)
            {
                if (show)
                {
                    nextVisible = true;
                    break;
                }
            }

            HasVisibleImmunity = nextVisible;
            DrainNotifications();
        }

        private void DrainNotifications()
        {
            if (isNotifying) return;
            isNotifying = true;
            List<Exception> exceptions = null;
            try
            {
                while (HasVisibleImmunity != lastNotifiedVisible)
                {
                    bool publish = HasVisibleImmunity;
                    lastNotifiedVisible = publish;
                    var handlers = VisibleImmunityChanged;
                    if (handlers == null) continue;
                    foreach (Action<bool> handler in handlers.GetInvocationList())
                    {
                        try { handler(publish); }
                        catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                    }
                }
            }
            finally
            {
                isNotifying = false;
            }

            DodgeOwnershipLedger.RethrowCollected(exceptions);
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

        public TLevel Baseline => baseline;
        public TLevel EffectiveLevel { get; private set; }
        public int CurrentCycle { get; private set; }
        public event Action<TLevel> EffectiveLevelChanged;
        public event Action<object> AttachedSourceInvalidated;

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

                        var invHandlers = AttachedSourceInvalidated;
                        if (invHandlers == null) continue;
                        foreach (Action<object> handler in invHandlers.GetInvocationList())
                        {
                            try { handler(item.Token); }
                            catch (Exception ex) { (exceptions ??= new List<Exception>()).Add(ex); }
                        }
                    }

                    if (comparer.Compare(EffectiveLevel, lastNotifiedLevel) != 0)
                    {
                        var publish = EffectiveLevel;
                        lastNotifiedLevel = publish;
                        var lvlHandlers = EffectiveLevelChanged;
                        if (lvlHandlers == null) continue;
                        foreach (Action<TLevel> handler in lvlHandlers.GetInvocationList())
                        {
                            try { handler(publish); }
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

            DodgeOwnershipLedger.RethrowCollected(exceptions);
        }
    }
}
