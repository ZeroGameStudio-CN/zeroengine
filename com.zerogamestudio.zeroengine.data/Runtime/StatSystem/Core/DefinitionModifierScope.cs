using System;
using System.Collections.Generic;

namespace ZeroEngine.StatSystem.Core
{
    /// <summary>
    /// Reference-isolated source identity for definition-level stat modifiers.
    /// Wraps a logical owner (such as an ability definition or gameplay system) so
    /// multiple runtime instances sharing the same owner never collide on removal.
    /// </summary>
    public sealed class DefinitionModifierToken
    {
        public object Owner { get; }
        public string Label { get; }

        public DefinitionModifierToken(object owner, string label = null)
        {
            Owner = owner;
            Label = label ?? string.Empty;
        }

        public override string ToString()
        {
            if (!string.IsNullOrEmpty(Label))
                return Owner != null ? $"{Label} ({Owner})" : Label;
            return Owner != null ? Owner.ToString() : nameof(DefinitionModifierToken);
        }
    }

    /// <summary>
    /// LIFO lease scope that tracks every applied definition modifier grant and guarantees
    /// deterministic, retry-safe, idempotent cleanup (0 grants -> 0 removals; N grants -> N removals).
    /// Any callback that throws is retained so a subsequent <see cref="ReleaseAll"/> or
    /// <see cref="Dispose"/> call can retry it instead of dropping the leak.
    /// </summary>
    public sealed class DefinitionModifierScope : IDisposable
    {
        private readonly List<Action> _releases = new List<Action>();
        private bool _disposed;

        public int Count => _releases.Count;
        public bool IsDisposed => _disposed;

        public void Track(Action release)
        {
            if (release == null) throw new ArgumentNullException(nameof(release));
            if (_disposed)
            {
                try
                {
                    release();
                }
                catch
                {
                    _releases.Add(release);
                    throw;
                }
                throw new ObjectDisposedException(nameof(DefinitionModifierScope));
            }
            _releases.Add(release);
        }

        public void Track(IDisposable lease)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            Track(lease.Dispose);
        }

        /// <summary>
        /// Releases all currently tracked grants in reverse (LIFO) order while keeping
        /// the scope reusable for subsequent activation cycles. If any callback throws,
        /// remaining callbacks still run and failed callbacks are preserved for retry.
        /// </summary>
        public int ReleaseAll()
        {
            int count = _releases.Count;
            if (count == 0) return 0;

            var snapshot = _releases.ToArray();
            _releases.Clear();

            List<Action> failed = null;
            List<Exception> errors = null;
            int succeeded = 0;

            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                var callback = snapshot[i];
                if (callback == null) continue;
                try
                {
                    callback();
                    succeeded++;
                }
                catch (Exception ex)
                {
                    (failed ??= new List<Action>()).Add(callback);
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            if (failed != null)
            {
                // failed is collected in LIFO execution order [B, A]; inserting each at index 0
                // restores original registration order [A, B] so the next retry stays LIFO (B, A).
                for (int i = 0; i < failed.Count; i++)
                    _releases.Insert(0, failed[i]);
            }

            if (errors != null)
            {
                if (errors.Count == 1) throw errors[0];
                throw new AggregateException(errors);
            }

            return succeeded;
        }

        public void Dispose()
        {
            _disposed = true;
            if (_releases.Count > 0)
                ReleaseAll();
        }
    }
}
