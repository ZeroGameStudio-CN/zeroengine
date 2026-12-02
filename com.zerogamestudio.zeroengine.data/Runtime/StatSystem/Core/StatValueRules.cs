using System;
using System.Collections.Generic;

namespace ZeroEngine.StatSystem.Core
{
    /// <summary>One participating stat, with host-owned rounding, current-value events and modifiers.</summary>
    public sealed class StatValueRules
    {
        private readonly Func<float> rawMaximum;
        private readonly Func<Func<float>> captureMaximum;
        private readonly Action refreshCurrent;
        private readonly Action<float> receiveGain;
        private readonly List<Pin> pins = new();
        private readonly List<Route> gains = new();
        private readonly List<Route> maxima = new();
        private readonly List<Route> incoming = new();
        private Func<float> retainedMaximum;
        private double divertedMaximum;
        private float? sourceMaximum;
        private float receivedMaximum;

        public StatValueRules(Func<float> rawMaximum, Func<Func<float>> captureMaximum,
            Action refreshCurrent, Action<float> receiveGain)
        {
            this.rawMaximum = rawMaximum ?? throw new ArgumentNullException(nameof(rawMaximum));
            this.captureMaximum = captureMaximum ?? throw new ArgumentNullException(nameof(captureMaximum));
            this.refreshCurrent = refreshCurrent ?? throw new ArgumentNullException(nameof(refreshCurrent));
            this.receiveGain = receiveGain ?? throw new ArgumentNullException(nameof(receiveGain));
        }

        public bool HasMaximumRedirect => maxima.Count != 0;
        public bool IsActive => pins.Count != 0 || gains.Count != 0 || maxima.Count != 0 || incoming.Count != 0;
        public StatValueRules GainTarget => gains.Count == 0 ? null : gains[0].Target;
        public float EffectiveMaximum(float raw) =>
            (float)Math.Min((double)(sourceMaximum ?? raw) + receivedMaximum, float.MaxValue);

        // The host normalizes its own units before this call and clamps to its effective maximum after it.
        public float ResolveCurrent(float requested)
        {
            if (pins.Count == 0) return requested;
            var pin = pins[pins.Count - 1];
            return requested <= 0f && pin.AllowZero ? 0f : pin.Value;
        }

        public IDisposable LockCurrent(float value, bool allowZero)
        {
            if (!Finite(value) || value < 0f) throw new ArgumentOutOfRangeException(nameof(value));
            var pin = new Pin(value, allowZero);
            pins.Add(pin);
            try { refreshCurrent(); }
            catch { pins.Remove(pin); throw; }
            return new Lease(() =>
            {
                bool wasEffective = pins.Count != 0 && ReferenceEquals(pins[pins.Count - 1], pin);
                pins.Remove(pin);
                if (wasEffective) refreshCurrent();
            });
        }

        public IDisposable RedirectGainTo(StatValueRules target, bool maximum, float ratio)
        {
            if (target == null || ReferenceEquals(this, target) || !Finite(ratio) || ratio <= 0f)
                throw new ArgumentException("A gain redirect needs a different target and a positive finite ratio.");

            var routes = maximum ? maxima : gains;
            var route = new Route(target, ratio);
            if (maximum && routes.Count == 0) retainedMaximum = captureMaximum();
            routes.Add(route);
            var lease = new Lease(() =>
            {
                bool wasEffective = ReferenceEquals(routes[0], route);
                routes.Remove(route);
                if (!maximum || !wasEffective) return;
                if (routes.Count == 0)
                {
                    retainedMaximum = null;
                    divertedMaximum = 0f;
                    sourceMaximum = null;
                }
                // Update both projections before notifying observers of either stat.
                route.Target.incoming.Remove(route);
                var next = routes.Count == 0 ? null : routes[0];
                if (next != null) SetContribution(next, divertedMaximum);
                bool previousChanged = route.Target.UpdateReceivedMaximum();
                bool nextChanged = next != null && !ReferenceEquals(next.Target, route.Target)
                    && next.Target.UpdateReceivedMaximum();
                if (previousChanged) route.Target.refreshCurrent();
                if (nextChanged) next.Target.refreshCurrent();
                refreshCurrent();
            });
            if (maximum && routes.Count == 1)
            {
                try
                {
                    ModifiersChanged();
                    if (divertedMaximum != 0f) refreshCurrent();
                }
                catch { lease.Dispose(); throw; }
            }
            return lease;
        }

        public bool TryRedirectGain(float requested)
        {
            if (!(requested > 0f) || !Finite(requested) || gains.Count == 0) return false;
            var route = gains[0];
            float grant = requested * route.Ratio;
            if (!Finite(grant)) grant = float.MaxValue;
            // A converted grant is terminal. Cycles and duplicate owners cannot multiply it.
            route.Target.receiveGain(grant);
            return true;
        }

        /// <summary>Called once after a native modifier mutation, before rescaling the source current value.</summary>
        public void ModifiersChanged()
        {
            var baseline = retainedMaximum;
            if (baseline == null) return;
            float raw = rawMaximum();
            if (!ReferenceEquals(baseline, retainedMaximum)) return;
            float retained = baseline();
            if (!ReferenceEquals(baseline, retainedMaximum)) return;
            if (!Finite(raw) || !Finite(retained)) return;
            double diverted = Math.Max(0d, (double)raw - retained);
            sourceMaximum = diverted > 0d ? retained : (float?)null;
            if (divertedMaximum == diverted) return;
            divertedMaximum = diverted;
            var route = maxima[0];
            SetContribution(route, diverted);
            if (route.Target.UpdateReceivedMaximum()) route.Target.refreshCurrent();
        }

        private static void SetContribution(Route route, double amount)
        {
            route.Amount = Math.Min(amount * route.Ratio, float.MaxValue);
            if (!route.Target.incoming.Contains(route)) route.Target.incoming.Add(route);
        }

        private bool UpdateReceivedMaximum()
        {
            double sum = 0;
            foreach (var route in incoming) sum += route.Amount;
            float value = (float)Math.Min(sum, float.MaxValue);
            if (receivedMaximum == value) return false;
            receivedMaximum = value;
            return true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private sealed class Route
        {
            internal readonly StatValueRules Target;
            internal readonly float Ratio;
            internal double Amount;
            internal Route(StatValueRules target, float ratio) { Target = target; Ratio = ratio; }
        }

        private sealed class Pin
        {
            internal readonly float Value;
            internal readonly bool AllowZero;
            internal Pin(float value, bool allowZero) { Value = value; AllowZero = allowZero; }
        }

        private sealed class Lease : IDisposable
        {
            private Action release;
            internal Lease(Action release) => this.release = release;
            public void Dispose() => System.Threading.Interlocked.Exchange(ref release, null)?.Invoke();
        }
    }

    /// <summary>Replays the host's native order without positive modifiers acquired after installation.
    /// Retired instances lose their exemption, including repeated occurrences of the same template.</summary>
    public sealed class StatModifierBaseline<T> where T : class
    {
        private Dictionary<T, int> original = new(ReferenceSourceComparer<T>.Instance);
        private Dictionary<T, int> surviving = new(ReferenceSourceComparer<T>.Instance);
        private readonly List<T> retained = new();
        private readonly Func<T, bool> isGain;

        public StatModifierBaseline(IReadOnlyList<T> installed, Func<T, bool> isGain)
        {
            this.isGain = isGain;
            for (int i = 0; i < installed.Count; i++)
            {
                T item = installed[i];
                original.TryGetValue(item, out int count);
                original[item] = count + 1;
            }
        }

        public IReadOnlyList<T> Select(IReadOnlyList<T> installed)
        {
            retained.Clear();
            surviving.Clear();
            for (int i = 0; i < installed.Count; i++)
            {
                T item = installed[i];
                original.TryGetValue(item, out int count);
                surviving.TryGetValue(item, out int seen);
                if (seen < count)
                {
                    surviving[item] = seen + 1;
                    retained.Add(item);
                }
                else if (!isGain(item)) retained.Add(item);
            }
            (original, surviving) = (surviving, original);
            return retained;
        }

        public Dictionary<string, int> Capture(Func<T, string> stableKey)
        {
            var snapshot = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in original)
            {
                if (!isGain(entry.Key)) continue;
                string key = stableKey(entry.Key);
                snapshot.TryGetValue(key, out int count);
                snapshot[key] = checked(count + entry.Value);
            }
            return snapshot;
        }

        public void Restore(IReadOnlyList<T> installed, Dictionary<string, int> snapshot, Func<T, string> stableKey)
        {
            var remaining = new Dictionary<string, int>(snapshot, StringComparer.Ordinal);
            original.Clear();
            for (int i = 0; i < installed.Count; i++)
            {
                T item = installed[i];
                if (!isGain(item)) continue;
                string key = stableKey(item);
                if (!remaining.TryGetValue(key, out int count) || count <= 0) continue;
                remaining[key] = count - 1;
                original.TryGetValue(item, out int occurrences);
                original[item] = occurrences + 1;
            }
        }
    }
}
