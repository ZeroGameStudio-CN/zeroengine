#if ZE_TCE_HAS_DATA
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using ZeroEngine.StatSystem;
using ZeroEngine.StatSystem.Core;

namespace ZeroEngine.TCE.Data
{
    /// <summary>
    /// Concrete <see cref="ITceStatRuleOptionsTarget"/> adapter binding <see cref="Stats"/>
    /// into <see cref="TceStatRuleBinding"/> with fault-isolated, idempotent lifetime teardown.
    /// </summary>
    public sealed class TceStatRuleTargetAdapter : ITceStatRuleOptionsTarget, IDisposable
    {
        private readonly TceStatRuleBinding _binding;
        private Action _statRulesEnded;
        private bool _disposed;

        public TceStatRuleTargetAdapter(Stats stats)
        {
            if (stats == null) throw new ArgumentNullException(nameof(stats));

            _binding = new TceStatRuleBinding(
                (id, value, allowZero) => stats.LockCurrent(id, value, allowZero),
                (from, to, maximum, ratio) => stats.RedirectGain(from, to, maximum, ratio),
                (id, value, mode, allowZero) => stats.LockCurrent(id, value, MapLockMode(mode), allowZero),
                (from, to, ratio, filter, direction) =>
                    stats.RedirectGain(from, to, maximum: false, ratio, MapGainFilter(filter), new StatMaximumTransferOptions(MapDirection(direction))),
                (from, to, ratio, direction, includeExisting) =>
                    stats.RedirectGain(from, to, maximum: true, ratio, StatCurrentGainFilter.AllWrites, new StatMaximumTransferOptions(MapDirection(direction), includeExisting)));
        }

        public event Action StatRulesEnded
        {
            add
            {
                if (_disposed) return;
                _statRulesEnded += value;
            }
            remove => _statRulesEnded -= value;
        }

        public IDisposable LockCurrent(string id, float value, bool allowZero) =>
            _disposed ? null : _binding.LockCurrent(id, value, allowZero);

        public IDisposable RedirectGain(string from, string to, bool maximum, float ratio) =>
            _disposed ? null : _binding.RedirectGain(from, to, maximum, ratio);

        public IDisposable LockCurrent(string id, float value, TceStatCurrentLockMode mode, bool allowZero) =>
            _disposed ? null : _binding.LockCurrent(id, value, mode, allowZero);

        public IDisposable RedirectCurrentGain(
            string from,
            string to,
            float ratio,
            TceStatCurrentGainFilter filter,
            TceStatTransferDirection direction) =>
            _disposed ? null : _binding.RedirectCurrentGain(from, to, ratio, filter, direction);

        public IDisposable RedirectMaximumGain(
            string from,
            string to,
            float ratio,
            TceStatTransferDirection direction,
            bool includeExisting) =>
            _disposed ? null : _binding.RedirectMaximumGain(from, to, ratio, direction, includeExisting);

        public void EndLifetime() => Dispose();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Action handlers = _statRulesEnded;
            _statRulesEnded = null;
            if (handlers == null) return;

            Delegate[] invocationList = handlers.GetInvocationList();
            List<Exception> errors = null;
            for (int i = 0; i < invocationList.Length; i++)
            {
                try
                {
                    ((Action)invocationList[i]).Invoke();
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            if (errors != null && errors.Count == 1)
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors != null && errors.Count > 1)
                throw new AggregateException("One or more stat rule teardown listeners threw.", errors);
        }

        private static StatCurrentLockMode MapLockMode(TceStatCurrentLockMode mode) => mode switch
        {
            TceStatCurrentLockMode.Fixed => StatCurrentLockMode.Fixed,
            TceStatCurrentLockMode.UpperBound => StatCurrentLockMode.UpperBound,
            TceStatCurrentLockMode.LowerBound => StatCurrentLockMode.LowerBound,
            TceStatCurrentLockMode.DecreaseOnly => StatCurrentLockMode.DecreaseOnly,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        private static StatCurrentGainFilter MapGainFilter(TceStatCurrentGainFilter filter) => filter switch
        {
            TceStatCurrentGainFilter.AllWrites => StatCurrentGainFilter.AllWrites,
            TceStatCurrentGainFilter.DeltaOnly => StatCurrentGainFilter.DeltaOnly,
            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        };

        private static StatTransferDirection MapDirection(TceStatTransferDirection direction) => direction switch
        {
            TceStatTransferDirection.Increase => StatTransferDirection.Increase,
            TceStatTransferDirection.Decrease => StatTransferDirection.Decrease,
            TceStatTransferDirection.Both => StatTransferDirection.Both,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
    }
}
#endif
