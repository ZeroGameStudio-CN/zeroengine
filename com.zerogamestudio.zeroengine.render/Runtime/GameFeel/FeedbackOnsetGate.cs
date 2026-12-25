using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// One reservation per action for protected short cues. The initial capacity is a warm
    /// size. New peaks can grow storage, never expire live identities to admit another action.
    /// Use one gate per independent output role. Cancel a reservation if its sink fails.
    /// </summary>
    public sealed class FeedbackOnsetGate
    {
        private readonly FeedbackCoordinator history;
        private readonly double retention;
        public int Capacity => history.Capacity;
        public int Count => history.Count;

        public FeedbackOnsetGate(int initialCapacity, double retentionSeconds)
        {
            if (!(retentionSeconds > 0) || double.IsInfinity(retentionSeconds))
                throw new ArgumentOutOfRangeException(nameof(retentionSeconds));
            history = new FeedbackCoordinator(initialCapacity);
            retention = retentionSeconds;
        }

        public bool TryBegin(FeedbackKey key, double now, out FeedbackHandle reservation)
        {
            reservation = default;
            if (!key.IsValid) return true; // Legacy cues have no trustworthy identity.
            var proposal = history.Evaluate(key, 1, now);
            if (proposal.Decision == FeedbackDecision.ClockMovedBackwards)
            {
                Reset();
                proposal = history.Evaluate(key, 1, now);
            }
            if (proposal.Decision == FeedbackDecision.CapacityExceeded)
            {
                history.ExpandFullHistory();
                proposal = history.Evaluate(key, 1, now);
            }
            return proposal.CanPlay &&
                history.Commit(proposal, now + retention, out reservation) == FeedbackCommitResult.Committed;
        }

        public bool Cancel(FeedbackHandle reservation) => history.Cancel(reservation);
        public void Reset() => history.Reset();
    }
}
