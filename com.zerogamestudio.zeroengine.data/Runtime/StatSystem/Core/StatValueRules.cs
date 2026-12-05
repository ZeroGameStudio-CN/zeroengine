using System;
using System.Collections.Generic;

namespace ZeroEngine.StatSystem.Core
{
    public enum StatCurrentLockMode { Fixed = 0, UpperBound = 1, LowerBound = 2, DecreaseOnly = 3 }

    /// <summary>The operation that produced a current-value write.</summary>
    public enum StatCurrentWriteKind { Delta = 0, Restore = 1 }

    public enum StatCurrentGainFilter { AllWrites = 0, DeltaOnly = 1 }
    public enum StatTransferDirection { Increase = 0, Decrease = 1, Both = 2 }

    public readonly struct StatMaximumTransferOptions
    {
        public StatTransferDirection Direction { get; }
        public bool IncludeExisting { get; }

        public StatMaximumTransferOptions(StatTransferDirection direction, bool includeExisting = false)
        {
            Direction = direction;
            IncludeExisting = includeExisting;
        }
    }

    public readonly struct StatMaximumProjection
    {
        public float? RetainedMaximum { get; }
        public double Transfer => Projected - Reference;
        internal double Projected { get; }
        internal double Reference { get; }

        public StatMaximumProjection(float? retainedMaximum, double transfer)
            : this(retainedMaximum, transfer, 0d) { }

        internal StatMaximumProjection(float? retainedMaximum, double projected, double reference)
        {
            RetainedMaximum = retainedMaximum;
            Projected = projected;
            Reference = reference;
        }
    }

    /// <summary>One maximum route's modifier projection and its lifetime.</summary>
    public sealed class StatMaximumRule : IDisposable
    {
        internal readonly Func<StatMaximumTransferOptions, StatMaximumProjection> Evaluate;
        private Action release;

        public StatMaximumRule(Func<StatMaximumTransferOptions, StatMaximumProjection> evaluate, Action release = null)
        {
            Evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
            this.release = release;
        }

        public void Dispose() => System.Threading.Interlocked.Exchange(ref release, null)?.Invoke();
    }

    /// <summary>One participating stat, with host-owned rounding, current-value events and modifiers.</summary>
    public sealed class StatValueRules
    {
        private readonly Func<StatMaximumRule> captureMaximum;
        private readonly bool supportsMaximumOptions;
        private readonly Action refreshCurrent;
        private readonly Action<float> receiveGain;
        private readonly List<Pin> pins = new();
        private readonly List<Route> gains = new();
        private readonly List<Route> maxima = new();
        private readonly List<Route> incoming = new();
        private Route publishedMaximum;
        private float? sourceMaximum;
        private MaximumSum receivedMaximum;
        private MaximumSum nextReceivedMaximum;
        private readonly List<StatValueRules> pendingTargetRefresh = new();
        private bool evaluatingMaximum;
        private bool projectionDirty;
        private bool maximumOwnerChanged;
        private bool sourceNeedsRefresh;

        public StatValueRules(Func<StatMaximumRule> captureMaximum,
            Action refreshCurrent, Action<float> receiveGain)
        {
            this.captureMaximum = captureMaximum ?? throw new ArgumentNullException(nameof(captureMaximum));
            this.refreshCurrent = refreshCurrent ?? throw new ArgumentNullException(nameof(refreshCurrent));
            this.receiveGain = receiveGain ?? throw new ArgumentNullException(nameof(receiveGain));
            supportsMaximumOptions = true;
        }

        public StatValueRules(Func<float> rawMaximum, Func<Func<float>> captureMaximum,
            Action refreshCurrent, Action<float> receiveGain)
            : this(LegacyCapture(rawMaximum, captureMaximum), refreshCurrent, receiveGain)
        {
            supportsMaximumOptions = false;
        }

        private static Func<StatMaximumRule> LegacyCapture(
            Func<float> rawMaximum, Func<Func<float>> captureMaximum)
        {
            if (rawMaximum == null) throw new ArgumentNullException(nameof(rawMaximum));
            if (captureMaximum == null) throw new ArgumentNullException(nameof(captureMaximum));
            return () =>
            {
                var retained = captureMaximum();
                return new StatMaximumRule(_ =>
                {
                    float raw = rawMaximum();
                    float left = retained();
                    return raw > left ? new StatMaximumProjection(left, raw, left) : default;
                });
            };
        }

        public bool HasMaximumRedirect => maxima.Count != 0;
        public bool HasMaximumRules => maxima.Count != 0 || incoming.Count != 0;
        public bool IsActive => pins.Count != 0 || gains.Count != 0 || maxima.Count != 0 || incoming.Count != 0;
        public StatValueRules GainTarget => gains.Count != 0 && Accepts(gains[0].Options.Direction, 1d)
            ? gains[0].Target : null;

        public float EffectiveMaximum(float raw)
        {
            float retained = sourceMaximum ?? raw;
            double combined = receivedMaximum.WithBase(retained);
            if (retained >= 0f) combined = Math.Max(0d, combined);
            return (float)ClampToFloatRange(combined);
        }

        public float ResolveCurrent(float requested)
        {
            if (pins.Count != 0 && pins[pins.Count - 1].Mode == StatCurrentLockMode.DecreaseOnly)
                throw new InvalidOperationException("Decrease-only requires the previous value and write kind.");
            return ResolveCurrent(requested, requested, StatCurrentWriteKind.Delta);
        }

        // The host normalizes its own units before this call and clamps to its effective maximum after it.
        public float ResolveCurrent(float requested, float previous, StatCurrentWriteKind kind,
            Func<StatCurrentLockMode, float, float> normalizeLimit = null)
        {
            if (pins.Count == 0) return requested;
            var pin = pins[pins.Count - 1];
            float limit = normalizeLimit?.Invoke(pin.Mode, pin.Value) ?? pin.Value;
            return pin.Mode switch
            {
                StatCurrentLockMode.UpperBound => Math.Min(requested, limit),
                StatCurrentLockMode.LowerBound => Math.Max(requested, limit),
                StatCurrentLockMode.DecreaseOnly => Math.Min(requested,
                    kind == StatCurrentWriteKind.Restore ? limit : Math.Min(previous, limit)),
                _ => requested <= 0f && pin.AllowZero ? 0f : limit
            };
        }

        public IDisposable LockCurrent(float value, bool allowZero) =>
            LockCurrent(value, StatCurrentLockMode.Fixed, allowZero);

        public IDisposable LockCurrent(float value, StatCurrentLockMode mode, bool allowZero = true)
        {
            if (!Finite(value) || value < 0f) throw new ArgumentOutOfRangeException(nameof(value));
            if (mode is not (StatCurrentLockMode.Fixed or StatCurrentLockMode.UpperBound or
                StatCurrentLockMode.LowerBound or StatCurrentLockMode.DecreaseOnly))
                throw new ArgumentOutOfRangeException(nameof(mode));
            var pin = new Pin(value, mode, allowZero);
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

        public IDisposable RedirectGainTo(StatValueRules target, bool maximum, float ratio) =>
            RedirectGainTo(target, maximum, ratio, StatCurrentGainFilter.AllWrites);

        public IDisposable RedirectGainTo(StatValueRules target, bool maximum, float ratio,
            StatCurrentGainFilter currentFilter) =>
            RedirectGainTo(target, maximum, ratio, currentFilter, default);

        public IDisposable RedirectGainTo(StatValueRules target, bool maximum, float ratio,
            StatCurrentGainFilter currentFilter, StatMaximumTransferOptions options)
        {
            if (target == null || ReferenceEquals(this, target) || !Finite(ratio) || ratio <= 0f)
                throw new ArgumentException("A stat transfer needs a different target and a positive finite ratio.");
            if (currentFilter is not (StatCurrentGainFilter.AllWrites or StatCurrentGainFilter.DeltaOnly))
                throw new ArgumentOutOfRangeException(nameof(currentFilter));
            if (options.Direction is not (StatTransferDirection.Increase or StatTransferDirection.Decrease or StatTransferDirection.Both))
                throw new ArgumentOutOfRangeException(nameof(options));
            if (maximum && !supportsMaximumOptions && (options.IncludeExisting || options.Direction != StatTransferDirection.Increase))
                throw new NotSupportedException("This stat host does not project signed maximum transfers.");

            var routes = maximum ? maxima : gains;
            var projection = maximum
                ? captureMaximum() ?? throw new InvalidOperationException("The host did not supply a maximum projection.")
                : null;
            var route = new Route(target, ratio, currentFilter, options, projection);
            routes.Add(route);
            var lease = new Lease(() =>
            {
                bool wasEffective = ReferenceEquals(routes[0], route);
                routes.Remove(route);
                if (!maximum) return;
                try { route.Maximum.Dispose(); }
                finally
                {
                    if (wasEffective) RecalculateMaximum(ownerChanged: true);
                }
            });
            if (maximum && routes.Count == 1)
            {
                try { RecalculateMaximum(ownerChanged: true); }
                catch { lease.Dispose(); throw; }
            }
            return lease;
        }

        public bool TryRedirectGain(float requested) => TryRedirectGain(requested, StatCurrentWriteKind.Delta);

        public bool TryRedirectGain(float requested, StatCurrentWriteKind kind)
        {
            if (!Finite(requested) || gains.Count == 0) return false;
            var route = gains[0];
            if (!Accepts(route.Options.Direction, requested) ||
                (route.CurrentFilter == StatCurrentGainFilter.DeltaOnly && kind != StatCurrentWriteKind.Delta))
                return false;
            // A converted write is terminal. Cycles and duplicate owners cannot multiply it.
            route.Target.receiveGain((float)ClampToFloatRange((double)requested * route.Ratio));
            return true;
        }

        /// <summary>Called after a native modifier mutation, before rescaling the source current value.</summary>
        public void ModifiersChanged()
        {
            if (maxima.Count != 0) RecalculateMaximum(ownerChanged: false);
        }

        private void RecalculateMaximum(bool ownerChanged)
        {
            projectionDirty = true;
            maximumOwnerChanged |= ownerChanged;
            if (evaluatingMaximum) return;
            while (projectionDirty)
            {
                projectionDirty = false;
                var next = maxima.Count == 0 ? null : maxima[0];
                StatMaximumProjection value;
                try
                {
                    evaluatingMaximum = true;
                    value = next?.Maximum.Evaluate(next.Options) ?? default;
                }
                catch
                {
                    // Withdraw an obsolete result even if the new host evaluator fails.
                    evaluatingMaximum = false;
                    if (publishedMaximum != null && !maxima.Contains(publishedMaximum))
                    {
                        sourceNeedsRefresh = true;
                        PublishMaximum(null, default);
                    }
                    throw;
                }
                finally { evaluatingMaximum = false; }

                if (projectionDirty) continue;
                sourceNeedsRefresh |= maximumOwnerChanged && (publishedMaximum != null ||
                    next?.Options.IncludeExisting == true || value.Transfer != 0d);
                maximumOwnerChanged = false;
                PublishMaximum(next, value);
            }
        }

        private void PublishMaximum(Route next, StatMaximumProjection projection)
        {
            var previous = publishedMaximum;
            if (!ReferenceEquals(previous, next)) previous?.Target.incoming.Remove(previous);
            publishedMaximum = next;
            sourceMaximum = null;
            if (next != null)
            {
                bool valid = (!projection.RetainedMaximum.HasValue || Finite(projection.RetainedMaximum.Value)) &&
                    !double.IsNaN(projection.Transfer) && !double.IsInfinity(projection.Transfer);
                if (valid) sourceMaximum = projection.RetainedMaximum;
                next.PositiveTerm = valid ? ScaleMaximumTerm(projection.Projected, next.Ratio) : 0d;
                next.NegativeTerm = valid ? ScaleMaximumTerm(-projection.Reference, next.Ratio) : 0d;
                if (next.PositiveTerm == -next.NegativeTerm) next.Target.incoming.Remove(next);
                else if (!next.Target.incoming.Contains(next)) next.Target.incoming.Add(next);
            }

            // Keep pending notifications across nested publications, even when the
            // next owner supplies the same contribution to the same target.
            if (previous != null && previous.Target.UpdateReceivedMaximum())
                QueueRefresh(previous.Target);
            if (next != null && !ReferenceEquals(previous?.Target, next.Target) && next.Target.UpdateReceivedMaximum())
                QueueRefresh(next.Target);
            while (pendingTargetRefresh.Count != 0)
            {
                var target = pendingTargetRefresh[0];
                pendingTargetRefresh.RemoveAt(0);
                target.refreshCurrent();
            }
            if (!sourceNeedsRefresh) return;
            sourceNeedsRefresh = false;
            refreshCurrent();
        }

        private void QueueRefresh(StatValueRules target)
        {
            if (!pendingTargetRefresh.Contains(target)) pendingTargetRefresh.Add(target);
        }

        private static double ScaleMaximumTerm(double endpoint, float ratio)
        {
            // The largest supported contribution is the product of two native float values.
            double bound = (double)float.MaxValue * float.MaxValue;
            return Math.Max(-bound, Math.Min(endpoint * ratio, bound));
        }

        private bool UpdateReceivedMaximum()
        {
            nextReceivedMaximum.Clear();
            foreach (var route in incoming)
            {
                nextReceivedMaximum.Add(route.PositiveTerm);
                nextReceivedMaximum.Add(route.NegativeTerm);
            }
            if (receivedMaximum.SameTerms(nextReceivedMaximum)) return false;
            (receivedMaximum, nextReceivedMaximum) = (nextReceivedMaximum, receivedMaximum);
            return true;
        }

        // Keep non-overlapping residuals, not just one compensation. A recipient's
        // own maximum must survive cancellation across more than two scales.
        private struct MaximumSum
        {
            private double[] terms;
            private int count;
            internal void Clear() => count = 0;

            internal void Add(double value)
            {
                if (value == 0d) return;
                if (terms == null || terms.Length == count) Array.Resize(ref terms, Math.Max(4, count * 2));
                Accumulate(terms.AsSpan(), ref count, value);
            }

            internal double WithBase(float raw)
            {
                if (count == 0 || !Finite(raw)) return raw;
                Span<double> result = stackalloc double[count + 1];
                terms.AsSpan(0, count).CopyTo(result);
                int length = count;
                Accumulate(result, ref length, raw);
                double total = 0d;
                for (int i = 0; i < length; i++) total += result[i];
                return total;
            }

            internal bool SameTerms(MaximumSum other) => count == other.count &&
                (count == 0 || terms.AsSpan(0, count).SequenceEqual(other.terms.AsSpan(0, count)));

            private static void Accumulate(Span<double> values, ref int count, double value)
            {
                int write = 0;
                for (int i = 0; i < count; i++)
                {
                    double term = values[i];
                    if (Math.Abs(value) < Math.Abs(term)) (term, value) = (value, term);
                    double next = value + term;
                    double remainder = term - (next - value);
                    if (remainder != 0d) values[write++] = remainder;
                    value = next;
                }
                if (value != 0d) values[write++] = value;
                count = write;
            }
        }

        internal static bool Accepts(StatTransferDirection direction, double amount) =>
            (amount > 0d && direction != StatTransferDirection.Decrease) ||
            (amount < 0d && direction != StatTransferDirection.Increase);

        private static double ClampToFloatRange(double value) => Math.Max(-float.MaxValue, Math.Min(value, float.MaxValue));
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private sealed class Route
        {
            internal readonly StatValueRules Target;
            internal readonly float Ratio;
            internal readonly StatCurrentGainFilter CurrentFilter;
            internal readonly StatMaximumTransferOptions Options;
            internal readonly StatMaximumRule Maximum;
            internal double PositiveTerm;
            internal double NegativeTerm;

            internal Route(StatValueRules target, float ratio, StatCurrentGainFilter currentFilter,
                StatMaximumTransferOptions options, StatMaximumRule maximum)
            {
                Target = target;
                Ratio = ratio;
                CurrentFilter = currentFilter;
                Options = options;
                Maximum = maximum;
            }
        }

        private sealed class Pin
        {
            internal readonly float Value;
            internal readonly StatCurrentLockMode Mode;
            internal readonly bool AllowZero;

            internal Pin(float value, StatCurrentLockMode mode, bool allowZero)
            {
                Value = value;
                Mode = mode;
                AllowZero = allowZero;
            }
        }

        private sealed class Lease : IDisposable
        {
            private Action release;
            internal Lease(Action release) => this.release = release;
            public void Dispose() => System.Threading.Interlocked.Exchange(ref release, null)?.Invoke();
        }
    }

    /// <summary>Tracks the modifier occurrences present when a route is installed.
    /// Retired instances lose their exemption, including repeated occurrences of the same template.</summary>
    public sealed class StatModifierBaseline<T> where T : class
    {
        private Dictionary<T, int> original = new(ReferenceSourceComparer<T>.Instance);
        private Dictionary<T, int> surviving = new(ReferenceSourceComparer<T>.Instance);
        private readonly List<T> retained = new();
        private readonly List<T> inputSnapshot = new();
        private readonly List<StatModifierOperand> sampled = new();
        private readonly List<StatModifierOperand> sourceModifiers = new();
        private readonly List<StatModifierOperand> transferModifiers = new();
        private readonly List<StatModifierOperand> referenceModifiers = new();
        private readonly Func<T, bool> isGain;

        public StatModifierBaseline(IReadOnlyList<T> installed) : this(installed, _ => true) { }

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

        public IReadOnlyList<T> Select(IReadOnlyList<T> installed) => Select(installed, keepUnselected: true);

        public void Reconcile(IReadOnlyList<T> installed) => Select(installed, keepUnselected: false);

        private IReadOnlyList<T> Select(IReadOnlyList<T> installed, bool keepUnselected)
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
                else if (keepUnselected && !isGain(item)) retained.Add(item);
            }
            (original, surviving) = (surviving, original);
            return retained;
        }

        /// <summary>Retire the first live occurrence of the native modifier before evaluating another mutation.</summary>
        public void ModifierRemoved(T modifier)
        {
            if (modifier == null || !original.TryGetValue(modifier, out int count)) return;
            if (count == 1) original.Remove(modifier);
            else original[modifier] = count - 1;
        }

        /// <summary>Evaluate both sides from one sampling of the live native modifier operations.</summary>
        public StatMaximumProjection Project(IReadOnlyList<T> installed, StatMaximumTransferOptions options,
            Func<T, StatModifierOperand> sample,
            Func<IReadOnlyList<StatModifierOperand>, float> evaluateSource,
            Func<IReadOnlyList<StatModifierOperand>, float> evaluateTransfer, bool multiplicativeValuesAreFactors = false)
        {
            inputSnapshot.Clear();
            for (int i = 0; i < installed.Count; i++) inputSnapshot.Add(installed[i]);
            var originalModifiers = Select(inputSnapshot, keepUnselected: false);
            sampled.Clear();
            sourceModifiers.Clear();
            transferModifiers.Clear();
            referenceModifiers.Clear();
            int nextOriginal = 0;
            bool keptAny = false;
            bool transferredAny = false;
            foreach (var item in inputSnapshot)
            {
                var modifier = sample(item);
                sampled.Add(modifier);
                float zero = multiplicativeValuesAreFactors && modifier.Kind == ModifierKind.MultiplicativePercent ? 1f : 0f;
                bool existing = nextOriginal < originalModifiers.Count && ReferenceEquals(item, originalModifiers[nextOriginal]);
                if (existing) nextOriginal++;
                bool inReference = existing && !options.IncludeExisting;
                bool moves = !inReference && modifier.Kind != ModifierKind.Unknown &&
                    StatValueRules.Accepts(options.Direction, modifier.Value - zero);
                // Each side keeps the real operations in its native order, including real zero separators.
                if (!moves) sourceModifiers.Add(modifier);
                bool separator = modifier.Kind == ModifierKind.Unknown || modifier.Value == zero;
                if (moves || inReference || separator) transferModifiers.Add(modifier);
                if (inReference || separator) referenceModifiers.Add(modifier);
                keptAny |= !moves;
                transferredAny |= moves;
            }

            IReadOnlyList<StatModifierOperand> empty = Array.Empty<StatModifierOperand>();
            if (!transferredAny) return new StatMaximumProjection(evaluateSource(sampled), 0d);
            var reference = options.IncludeExisting || originalModifiers.Count == 0 ? empty : referenceModifiers;
            float projectedValue = evaluateTransfer(transferModifiers);
            float referenceValue = evaluateTransfer(reference);
            double transfer = (double)projectedValue - referenceValue;
            if (transfer != 0d && !StatValueRules.Accepts(options.Direction, transfer))
                return new StatMaximumProjection(evaluateSource(sampled), 0d);
            return new StatMaximumProjection(evaluateSource(keptAny ? sourceModifiers : empty), projectedValue,
                referenceValue);
        }

        /// <summary>Keep acquisition membership when moving an existing owner's lease to another priority.</summary>
        public void CopyMembershipFrom(StatModifierBaseline<T> previous)
        {
            if (ReferenceEquals(this, previous)) return;
            original.Clear();
            foreach (var entry in previous.original) original.Add(entry.Key, entry.Value);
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
