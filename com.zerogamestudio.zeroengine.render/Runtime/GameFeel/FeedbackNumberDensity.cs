using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Hysteresis for dense displays. Only adaptive streams can opt into
    /// short accumulation. Owner, source, group and beat remain those of the caller.</summary>
    public sealed class FeedbackNumberDensity
    {
        private readonly int enter, exit;
        private readonly float window, refresh;
        public bool Dense { get; private set; }

        public FeedbackNumberDensity(int enterCount, int exitCount, float windowSeconds, float refreshSeconds)
        {
            if (exitCount < 0) throw new ArgumentOutOfRangeException(nameof(exitCount));
            if (enterCount <= exitCount) throw new ArgumentOutOfRangeException(nameof(enterCount));
            if (!(windowSeconds > 0) || float.IsInfinity(windowSeconds))
                throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            if (!(refreshSeconds >= 0) || refreshSeconds > windowSeconds)
                throw new ArgumentOutOfRangeException(nameof(refreshSeconds));
            enter = enterCount;
            exit = exitCount;
            window = windowSeconds;
            refresh = refreshSeconds;
        }

        public void Reset() => Dense = false;

        /// <summary>Call on each display request. Pass false when the adapter is disabled.</summary>
        public void Observe(int count, bool enabled = true)
        {
            Dense = enabled && (Dense ? count > exit : count >= enter);
        }

        public FeedbackNumberContext Resolve(FeedbackNumberContext context, ref float duration, ref float refreshInterval)
        {
            if (!Dense || !context.CanMerge || context.Mode != FeedbackNumberMode.AdaptiveStream)
                return context;
            duration = Math.Max(duration, window);
            refreshInterval = Math.Max(refreshInterval, refresh);
            return new FeedbackNumberContext(FeedbackNumberMode.Accumulate, context.OwnerId,
                context.SourceId, context.GroupId, context.Important, context.BeatId);
        }
    }
}
