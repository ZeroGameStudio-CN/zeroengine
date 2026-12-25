using System;
using System.Collections.Generic;

namespace ZeroEngine.TCE
{
    /// <summary>The actor exposes its stat host directly or through NativeObject.</summary>
    public interface ITceStatRuleTarget
    {
        event Action StatRulesEnded;
        IDisposable LockCurrent(string id, float value, bool allowZero);
        IDisposable RedirectGain(string from, string to, bool maximum, float ratio);
    }

    public enum TceStatCurrentLockMode { Fixed = 0, UpperBound = 1, LowerBound = 2, DecreaseOnly = 3 }
    public enum TceStatCurrentGainFilter { AllWrites = 0, DeltaOnly = 1 }
    public enum TceStatTransferDirection { Increase = 0, Decrease = 1, Both = 2 }

    /// <summary>Optional lock modes and transfer options supplied by a stat host.</summary>
    public interface ITceStatRuleOptionsTarget : ITceStatRuleTarget
    {
        IDisposable LockCurrent(string id, float value, TceStatCurrentLockMode mode, bool allowZero);
        IDisposable RedirectCurrentGain(string from, string to, float ratio, TceStatCurrentGainFilter filter,
            TceStatTransferDirection direction);
        IDisposable RedirectMaximumGain(string from, string to, float ratio, TceStatTransferDirection direction,
            bool includeExisting);
    }

    /// <summary>Bind a native ZE Stats collection with its LockCurrent and RedirectGain methods.</summary>
    public sealed class TceStatRuleBinding : ITceStatRuleOptionsTarget
    {
        private readonly Func<string, float, bool, IDisposable> pin;
        private readonly Func<string, string, bool, float, IDisposable> redirect;
        private readonly Func<string, float, TceStatCurrentLockMode, bool, IDisposable> lockWithMode;
        private readonly Func<string, string, float, TceStatCurrentGainFilter, TceStatTransferDirection, IDisposable> redirectCurrent;
        private readonly Func<string, string, float, TceStatTransferDirection, bool, IDisposable> redirectMaximum;
        public event Action StatRulesEnded;

        public TceStatRuleBinding(Func<string, float, bool, IDisposable> pin,
            Func<string, string, bool, float, IDisposable> redirect)
        {
            this.pin = pin ?? throw new ArgumentNullException(nameof(pin));
            this.redirect = redirect ?? throw new ArgumentNullException(nameof(redirect));
        }

        public TceStatRuleBinding(Func<string, float, bool, IDisposable> pin,
            Func<string, string, bool, float, IDisposable> redirect,
            Func<string, float, TceStatCurrentLockMode, bool, IDisposable> lockWithMode,
            Func<string, string, float, TceStatCurrentGainFilter, TceStatTransferDirection, IDisposable> redirectCurrent,
            Func<string, string, float, TceStatTransferDirection, bool, IDisposable> redirectMaximum)
            : this(pin, redirect)
        {
            this.lockWithMode = lockWithMode;
            this.redirectCurrent = redirectCurrent;
            this.redirectMaximum = redirectMaximum;
        }

        public IDisposable LockCurrent(string id, float value, bool allowZero) => pin(id, value, allowZero);
        public IDisposable RedirectGain(string from, string to, bool maximum, float ratio) => redirect(from, to, maximum, ratio);

        public IDisposable LockCurrent(string id, float value, TceStatCurrentLockMode mode, bool allowZero) =>
            mode == TceStatCurrentLockMode.Fixed ? pin(id, value, allowZero) : lockWithMode?.Invoke(id, value, mode, allowZero);

        public IDisposable RedirectCurrentGain(string from, string to, float ratio, TceStatCurrentGainFilter filter,
            TceStatTransferDirection direction) =>
            filter == TceStatCurrentGainFilter.AllWrites && direction == TceStatTransferDirection.Increase
                ? redirect(from, to, false, ratio) : redirectCurrent?.Invoke(from, to, ratio, filter, direction);

        public IDisposable RedirectMaximumGain(string from, string to, float ratio, TceStatTransferDirection direction,
            bool includeExisting) =>
            direction == TceStatTransferDirection.Increase && !includeExisting
                ? redirect(from, to, true, ratio) : redirectMaximum?.Invoke(from, to, ratio, direction, includeExisting);

        public void EndLifetime() => StatRulesEnded?.Invoke();
    }

    public enum TceStatGainChannel { Current = 0, Maximum = 1, Both = 2 }

    /// <summary>One rule per effect/recipient, including synchronous removal during installation.</summary>
    public sealed class TceStatRuleGrants : IDisposable
    {
        private sealed class Entry { public IDisposable Lease; public Action End; }
        private readonly Dictionary<ITceStatRuleTarget, Entry> entries = new();
        private bool disposed;

        public void Apply(ITceStatRuleTarget target, Func<ITceStatRuleTarget, IDisposable> install)
        {
            if (disposed || target == null || entries.ContainsKey(target)) return;
            var entry = new Entry();
            entry.End = () => Release(target, entry);
            entries.Add(target, entry);
            target.StatRulesEnded += entry.End;
            try
            {
                var lease = install(target);
                if (!entries.TryGetValue(target, out var current) || current != entry) lease?.Dispose();
                else if (lease == null) Release(target, entry);
                else entry.Lease = lease;
            }
            catch { Release(target, entry); throw; }
        }

        private void Release(ITceStatRuleTarget target, Entry entry)
        {
            if (!entries.TryGetValue(target, out var current) || current != entry) return;
            entries.Remove(target);
            target.StatRulesEnded -= entry.End;
            entry.Lease?.Dispose();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var pair in new List<KeyValuePair<ITceStatRuleTarget, Entry>>(entries))
                Release(pair.Key, pair.Value);
        }
    }

    public abstract class TceStatRuleEffect<T> : TceEffect<T> where T : TceEffectData
    {
        private readonly TceStatRuleGrants grants = new();
        protected abstract IDisposable Install(ITceStatRuleTarget target);

        public override void Execute(ITceActor target, object source)
        {
            var actor = target ?? Context.Owner;
            if (actor.IsAlive) grants.Apply(actor as ITceStatRuleTarget ?? actor.NativeObject as ITceStatRuleTarget, Install);
        }

        public override void OnUninstall() => grants.Dispose();
    }

    public sealed class LockStatCurrentEffect : TceStatRuleEffect<LockStatCurrentEffectData>
    {
        protected override IDisposable Install(ITceStatRuleTarget target) => Data.Apply(target);
    }

    [Serializable]
    [TceComponentDoc(TceComponentDocCategory.Effect, "zeroengine.tce.effect.lock_stat_current", "Lock Current Stat",
        "Locks a current value for the lifetime of the effect.", "Decrease Only blocks ordinary increases and caps explicit restoration. AllowZero applies to fixed values.")]
    public sealed class LockStatCurrentEffectData : TceEffectData<LockStatCurrentEffect>, ITceComponentDataValidator
    {
        [TceFieldDoc("Host stat ID.")] public string Stat;
        [TceFieldDoc("Fixed value, upper bound, lower bound, or decrease only.")] public TceStatCurrentLockMode Mode;
        [TceFieldDoc("Value used by the selected mode, limited by the effective maximum.")] public float Value = 1f;
        [TceFieldDoc("Let a fixed stat reach zero when depleted.")] public bool AllowZero = true;
        private bool Valid => !string.IsNullOrWhiteSpace(Stat) && float.IsFinite(Value) && Value >= 0f &&
            (Mode is TceStatCurrentLockMode.Fixed or TceStatCurrentLockMode.UpperBound or
                TceStatCurrentLockMode.LowerBound or TceStatCurrentLockMode.DecreaseOnly);

        public IDisposable Apply(ITceStatRuleTarget target)
        {
            if (!Valid) return null;
            return Mode == TceStatCurrentLockMode.Fixed ? target.LockCurrent(Stat, Value, AllowZero) :
                (target as ITceStatRuleOptionsTarget)?.LockCurrent(Stat, Value, Mode, AllowZero);
        }
        public void Validate(TceComponentValidationContext context, List<TceValidationIssue> issues)
        {
            if (!Valid) issues.Add(new TceValidationIssue(TceValidationSeverity.Error, "stat_lock.invalid",
                context.Path, "Select a stat, a lock mode and a finite, nonnegative value."));
        }
    }

    public sealed class RedirectStatGainEffect : TceStatRuleEffect<RedirectStatGainEffectData>
    {
        protected override IDisposable Install(ITceStatRuleTarget target) => Data.Apply(target);
    }

    [Serializable]
    [TceComponentDoc(TceComponentDocCategory.Effect, "zeroengine.tce.effect.redirect_stat_gain", "Redirect Stat Gain",
        "Redirects selected current changes and maximum modifiers.", "Converted changes are terminal. Maximum changes follow their original modifier sources.")]
    public sealed class RedirectStatGainEffectData : TceEffectData<RedirectStatGainEffect>, ITceComponentDataValidator
    {
        [TceFieldDoc("Source stat ID.")] public string From;
        [TceFieldDoc("Destination stat ID.")] public string To;
        [TceFieldDoc("Select current value, maximum value, or both using the same multiplier.")] public TceStatGainChannel Channel;
        [TceFieldDoc("Transfer current increases, decreases, or both.")] public TceStatTransferDirection CurrentDirection;
        [TceFieldDoc("Include explicit restoration or transfer only ordinary current deltas.")]
        public TceStatCurrentGainFilter CurrentGainFilter;
        [TceFieldDoc("Transfer maximum increases, decreases, or both.")] public TceStatTransferDirection MaximumDirection;
        [TceFieldDoc("Include modifiers already present when this effect starts.")]
        public bool IncludeExistingMaximumModifiers;
        [TceFieldDoc("Positive conversion multiplier.")] public float Ratio = 1f;
        private bool Valid => !string.IsNullOrWhiteSpace(From) && !string.IsNullOrWhiteSpace(To) &&
            !string.Equals(From.Trim(), To.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (Channel is TceStatGainChannel.Current or TceStatGainChannel.Maximum or TceStatGainChannel.Both) &&
            (Channel == TceStatGainChannel.Maximum || (IsDirection(CurrentDirection) &&
                CurrentGainFilter is TceStatCurrentGainFilter.AllWrites or TceStatCurrentGainFilter.DeltaOnly)) &&
            (Channel == TceStatGainChannel.Current || IsDirection(MaximumDirection)) &&
            float.IsFinite(Ratio) && Ratio > 0f;

        private static bool IsDirection(TceStatTransferDirection direction) =>
            direction is TceStatTransferDirection.Increase or TceStatTransferDirection.Decrease or TceStatTransferDirection.Both;

        private IDisposable InstallMaximum(ITceStatRuleTarget target) =>
            MaximumDirection == TceStatTransferDirection.Increase && !IncludeExistingMaximumModifiers
                ? target.RedirectGain(From, To, true, Ratio)
                : (target as ITceStatRuleOptionsTarget)?.RedirectMaximumGain(From, To, Ratio, MaximumDirection,
                    IncludeExistingMaximumModifiers);

        public IDisposable Apply(ITceStatRuleTarget target)
        {
            if (!Valid) return null;
            if (Channel == TceStatGainChannel.Maximum) return InstallMaximum(target);

            var current = CurrentDirection == TceStatTransferDirection.Increase &&
                          CurrentGainFilter == TceStatCurrentGainFilter.AllWrites
                ? target.RedirectGain(From, To, false, Ratio)
                : (target as ITceStatRuleOptionsTarget)?.RedirectCurrentGain(From, To, Ratio, CurrentGainFilter,
                    CurrentDirection);
            if (current == null || Channel == TceStatGainChannel.Current) return current;

            IDisposable maximum = null;
            try
            {
                maximum = InstallMaximum(target);
                if (maximum == null) return null;
                return new TceActionLease(() =>
                {
                    try { current.Dispose(); }
                    finally { maximum.Dispose(); }
                });
            }
            finally
            {
                if (maximum == null) current.Dispose();
            }
        }

        public void Validate(TceComponentValidationContext context, List<TceValidationIssue> issues)
        {
            if (!Valid) issues.Add(new TceValidationIssue(TceValidationSeverity.Error, "stat_redirect.invalid",
                context.Path, "Select two different stats, valid gain options and a positive finite ratio."));
        }
    }
}
