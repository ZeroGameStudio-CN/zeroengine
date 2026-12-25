#if ZE_TCE_HAS_DATA
using System;
using ZeroEngine.BuffSystem;

namespace ZeroEngine.TCE.Data
{
    /// <summary>
    /// Adapts a <see cref="BuffHandler"/> instance into a generation-checked <see cref="ITceLifetimeProvider"/>.
    /// Reports true remaining time across sequential stack expiry (<see cref="BuffExpireMode.RemoveOneStack"/>)
    /// and never mutates or advances Buff clocks.
    /// </summary>
    public sealed class BuffLifetimeProvider : ITceLifetimeProvider
    {
        private readonly BuffHandler _handler;
        private readonly int _expectedGeneration;

        public BuffLifetimeProvider(BuffHandler handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _expectedGeneration = handler.Generation;
        }

        public bool TryGetSnapshot(out TceLifetimeSnapshot snapshot)
        {
            if (_handler == null || _handler.Generation != _expectedGeneration)
            {
                snapshot = TceLifetimeSnapshot.Inactive(_expectedGeneration, 0);
                return false;
            }

            if (_handler.IsExpired)
            {
                snapshot = TceLifetimeSnapshot.Inactive(_expectedGeneration, _handler.DurationRevision);
                return false;
            }

            int generation = _handler.Generation;
            int revision = _handler.DurationRevision;

            if (!_handler.HasFiniteDuration)
            {
                snapshot = TceLifetimeSnapshot.Infinite(generation, revision);
                return true;
            }

            double remainingD = Math.Max(0d, _handler.RemainingTime);
            double totalD = Math.Max(remainingD, _handler.TotalDuration);

            // When stacks expire sequentially one-by-one and refresh per stack, report full time until final uninstall.
            if (_handler.Data != null
                && _handler.Data.ExpireMode == BuffExpireMode.RemoveOneStack
                && _handler.CurrentStacks > 1)
            {
                double perStack = Math.Max(0d, _handler.EffectiveDuration);
                double extraStacksDuration = (_handler.CurrentStacks - 1) * perStack;
                remainingD += extraStacksDuration;
                totalD = Math.Max(remainingD, totalD + extraStacksDuration);
            }

            float remaining = !double.IsFinite(remainingD) || remainingD >= float.MaxValue ? float.MaxValue : (float)remainingD;
            float total = !double.IsFinite(totalD) || totalD >= float.MaxValue ? float.MaxValue : (float)totalD;

            snapshot = TceLifetimeSnapshot.Finite(remaining, total, generation, revision);
            return true;
        }
    }
}
#endif
