using System;
using System.Threading;
using System.Threading.Tasks;
using ZeroEngine.Timing;
using ZeroEngine.Utils;

namespace ZeroEngine.Tweening
{
    public enum ZeroTweenLoopType
    {
        Restart = 0,
        Yoyo = 1,
    }

    /// <summary>
    /// Generation-guarded value-type handle identifying a tween registered in <see cref="ZeroTweenScheduler"/>.
    /// Supports zero-allocation fluent configuration.
    /// </summary>
    public readonly struct ZeroTweenHandle : IEquatable<ZeroTweenHandle>
    {
        public static readonly ZeroTweenHandle None = default;

        internal readonly int SlotIndex;
        internal readonly int Generation;

        internal ZeroTweenHandle(int slotIndex, int generation)
        {
            SlotIndex = slotIndex;
            Generation = generation;
        }

        public bool IsValid => Generation > 0 && SlotIndex >= 0;
        public bool IsActive => ZeroTweenScheduler.IsActive(this);
        public bool IsPlaying => ZeroTweenScheduler.IsPlaying(this);
        public bool IsPaused => ZeroTweenScheduler.IsPaused(this);

        public ZeroTweenHandle SetEase(ZeroEase ease)
        {
            ZeroTweenScheduler.SetEase(this, ease);
            return this;
        }

        public ZeroTweenHandle SetUpdate(bool unscaled)
        {
            ZeroTweenScheduler.SetUnscaled(this, unscaled);
            return this;
        }

        /// <summary>
        /// Binds this tween to a <see cref="TimeDomainId"/> managed by <see cref="TimeControlLocator.Service"/>.
        /// Delta time is scaled by that domain's live scale (e.g. battle speed or pause).
        /// </summary>
        public ZeroTweenHandle SetTimeDomain(TimeDomainId domain)
        {
            ZeroTweenScheduler.SetTimeDomain(this, domain);
            return this;
        }

        public ZeroTweenHandle SetDelay(float delaySeconds)
        {
            ZeroTweenScheduler.SetDelay(this, delaySeconds);
            return this;
        }

        /// <summary>
        /// Configures loop count. Values &lt;= 1 play once; &gt; 1 play that many half/full cycles
        /// (e.g. <c>SetLoops(2, ZeroTweenLoopType.Yoyo)</c> goes forward then back); &lt; 0 loops infinitely.
        /// </summary>
        public ZeroTweenHandle SetLoops(int loops, ZeroTweenLoopType loopType = ZeroTweenLoopType.Restart)
        {
            ZeroTweenScheduler.SetLoops(this, loops, loopType);
            return this;
        }

        public ZeroTweenHandle SetTarget(object target)
        {
            ZeroTweenScheduler.SetTarget(this, target);
            return this;
        }

        public ZeroTweenHandle OnComplete(Action callback)
        {
            ZeroTweenScheduler.SetOnComplete(this, callback);
            return this;
        }

        public ZeroTweenHandle OnKill(Action callback)
        {
            ZeroTweenScheduler.SetOnKill(this, callback);
            return this;
        }

        public ZeroTweenHandle Pause()
        {
            ZeroTweenScheduler.SetPaused(this, true);
            return this;
        }

        public ZeroTweenHandle Resume()
        {
            ZeroTweenScheduler.SetPaused(this, false);
            return this;
        }

        public void Kill(bool complete = false)
        {
            ZeroTweenScheduler.Kill(this, complete);
        }

        public Task AwaitAsync(CancellationToken cancellationToken = default)
        {
            return ZeroTweenScheduler.AwaitAsync(this, cancellationToken);
        }

        public bool Equals(ZeroTweenHandle other) =>
            SlotIndex == other.SlotIndex && Generation == other.Generation;

        public override bool Equals(object obj) => obj is ZeroTweenHandle other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (SlotIndex * 397) ^ Generation;
            }
        }

        public static bool operator ==(ZeroTweenHandle left, ZeroTweenHandle right) => left.Equals(right);
        public static bool operator !=(ZeroTweenHandle left, ZeroTweenHandle right) => !left.Equals(right);
    }
}
