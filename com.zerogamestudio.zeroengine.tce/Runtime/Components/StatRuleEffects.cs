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

    /// <summary>Bind a native ZE Stats collection with its LockCurrent and RedirectGain methods.</summary>
    public sealed class TceStatRuleBinding : ITceStatRuleTarget
    {
        private readonly Func<string, float, bool, IDisposable> pin;
        private readonly Func<string, string, bool, float, IDisposable> redirect;
        public event Action StatRulesEnded;

        public TceStatRuleBinding(Func<string, float, bool, IDisposable> pin,
            Func<string, string, bool, float, IDisposable> redirect)
        {
            this.pin = pin ?? throw new ArgumentNullException(nameof(pin));
            this.redirect = redirect ?? throw new ArgumentNullException(nameof(redirect));
        }

        public IDisposable LockCurrent(string id, float value, bool allowZero) => pin(id, value, allowZero);
        public IDisposable RedirectGain(string from, string to, bool maximum, float ratio) => redirect(from, to, maximum, ratio);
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
        "Fixes a current value for the lifetime of the effect.", "AllowZero preserves ordinary depletion.")]
    public sealed class LockStatCurrentEffectData : TceEffectData<LockStatCurrentEffect>, ITceComponentDataValidator
    {
        [TceFieldDoc("Host stat ID.")] public string Stat;
        [TceFieldDoc("Fixed value, limited by the effective maximum.")] public float Value = 1f;
        [TceFieldDoc("Let a depleted stat reach zero.")] public bool AllowZero = true;
        private bool Valid => !string.IsNullOrWhiteSpace(Stat) && float.IsFinite(Value) && Value >= 0f;
        public IDisposable Apply(ITceStatRuleTarget target) => Valid ? target.LockCurrent(Stat, Value, AllowZero) : null;
        public void Validate(TceComponentValidationContext context, List<TceValidationIssue> issues)
        {
            if (!Valid) issues.Add(new TceValidationIssue(TceValidationSeverity.Error, "stat_lock.invalid",
                context.Path, "Select a stat and a finite, nonnegative lock value."));
        }
    }

    public sealed class RedirectStatGainEffect : TceStatRuleEffect<RedirectStatGainEffectData>
    {
        protected override IDisposable Install(ITceStatRuleTarget target) => Data.Apply(target);
    }

    [Serializable]
    [TceComponentDoc(TceComponentDocCategory.Effect, "zeroengine.tce.effect.redirect_stat_gain", "Redirect Stat Gain",
        "Redirects positive current gains, newly acquired maximum bonuses, or both.", "Converted grants are terminal. Temporary maximum bonuses follow their original modifier sources.")]
    public sealed class RedirectStatGainEffectData : TceEffectData<RedirectStatGainEffect>, ITceComponentDataValidator
    {
        [TceFieldDoc("Source stat ID.")] public string From;
        [TceFieldDoc("Destination stat ID.")] public string To;
        [TceFieldDoc("Select current gains, maximum bonuses, or both using the same multiplier.")] public TceStatGainChannel Channel;
        [TceFieldDoc("Positive conversion multiplier.")] public float Ratio = 1f;
        private bool Valid => !string.IsNullOrWhiteSpace(From) && !string.IsNullOrWhiteSpace(To) &&
            !string.Equals(From.Trim(), To.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (Channel is TceStatGainChannel.Current or TceStatGainChannel.Maximum or TceStatGainChannel.Both) &&
            float.IsFinite(Ratio) && Ratio > 0f;

        public IDisposable Apply(ITceStatRuleTarget target)
        {
            if (!Valid) return null;
            if (Channel != TceStatGainChannel.Both)
                return target.RedirectGain(From, To, Channel == TceStatGainChannel.Maximum, Ratio);

            var current = target.RedirectGain(From, To, false, Ratio);
            if (current == null) return null;

            IDisposable maximum = null;
            try
            {
                maximum = target.RedirectGain(From, To, true, Ratio);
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
                context.Path, "Select two different stats, a gain channel and a positive finite ratio."));
        }
    }
}
