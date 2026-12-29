using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presentation
{
    public enum OptimisticConfirmMode : byte
    {
        /// <summary>
        /// Server/transport returns an explicit monotonic ackSeq + authoritative revision.
        /// Superseding predictions are permitted; stale acks/rejects are ignored.
        /// </summary>
        AckSequence = 0,

        /// <summary>
        /// Transport has no ackSeq (e.g. Steam lobby member metadata).
        /// Enforces at most one in-flight prediction; timeout triggers an authoritative refresh
        /// and transitions explicitly to Unknown if refresh fails.
        /// </summary>
        SingleInFlightRefresh = 1
    }

    public enum OptimisticResolutionStatus : byte
    {
        Confirmed = 0,
        Pending = 1,
        Rejected = 2,
        Unknown = 3
    }

    /// <summary>
    /// Lightweight session-scoped optimistic UI state supporting both AckSequence (Mode A)
    /// and SingleInFlightRefresh (Mode B) with strictly monotonic clock timeouts.
    /// Governance operations (kick/disband) must NEVER use optimistic success.
    /// </summary>
    public sealed class OptimisticValueState<T>
    {
        private readonly IEqualityComparer<T> _comparer;
        private T _confirmedValue;
        private T _pendingValue;
        private SessionId _sessionId;
        private ulong _confirmedRevision;
        private ulong _pendingSequence;
        private double _pendingDeadlineMonotonicSeconds;
        private OptimisticResolutionStatus _status;
        private string _lastRejectionReasonKey = string.Empty;
        private bool _refreshRequested;

        public OptimisticValueState(
            OptimisticConfirmMode mode,
            T initialValue = default,
            SessionId sessionId = default,
            IEqualityComparer<T> comparer = null)
        {
            Mode = mode;
            _comparer = comparer ?? EqualityComparer<T>.Default;
            _sessionId = sessionId;
            _confirmedValue = initialValue;
            _pendingValue = initialValue;
            _status = OptimisticResolutionStatus.Confirmed;
        }

        public OptimisticConfirmMode Mode { get; }
        public SessionId SessionId => _sessionId;
        public ulong ConfirmedRevision => _confirmedRevision;
        public ulong PendingSequence => _pendingSequence;
        public T ConfirmedValue => _confirmedValue;
        public T DisplayValue => _status == OptimisticResolutionStatus.Pending ? _pendingValue : _confirmedValue;
        public OptimisticResolutionStatus Status => _status;
        public bool HasPending => _status == OptimisticResolutionStatus.Pending;
        public bool NeedsAuthoritativeRefresh => _refreshRequested;
        public string LastRejectionReasonKey => _lastRejectionReasonKey;

        public bool TryPredict(
            T predictedValue,
            double nowMonotonicSeconds,
            double timeoutSeconds,
            out ulong pendingSequence)
        {
            if (double.IsNaN(nowMonotonicSeconds) || double.IsInfinity(nowMonotonicSeconds) ||
                timeoutSeconds <= 0d || double.IsNaN(timeoutSeconds) || double.IsInfinity(timeoutSeconds))
            {
                pendingSequence = 0ul;
                return false;
            }

            if (Mode == OptimisticConfirmMode.SingleInFlightRefresh && HasPending)
            {
                pendingSequence = 0ul;
                return false;
            }

            _pendingSequence++;
            _pendingValue = predictedValue;
            _pendingDeadlineMonotonicSeconds = nowMonotonicSeconds + timeoutSeconds;
            _status = OptimisticResolutionStatus.Pending;
            _lastRejectionReasonKey = string.Empty;
            _refreshRequested = false;
            pendingSequence = _pendingSequence;
            return true;
        }

        /// <summary>
        /// Mode A confirmation: ignores stale acks from older predictions or older sessions/revisions.
        /// </summary>
        public bool ApplyAck(
            SessionId sessionId,
            ulong ackSequence,
            ulong authoritativeRevision,
            T authoritativeValue)
        {
            if (sessionId != _sessionId)
            {
                return false;
            }

            if (authoritativeRevision < _confirmedRevision)
            {
                return false;
            }

            if (HasPending && ackSequence < _pendingSequence)
            {
                // Keep newer pending prediction visible, but advance confirmed baseline if revision is newer.
                if (authoritativeRevision > _confirmedRevision)
                {
                    _confirmedRevision = authoritativeRevision;
                    _confirmedValue = authoritativeValue;
                }

                return false;
            }

            if (ackSequence > _pendingSequence)
            {
                _pendingSequence = ackSequence;
            }

            _confirmedRevision = authoritativeRevision;
            _confirmedValue = authoritativeValue;
            _pendingValue = authoritativeValue;
            _status = OptimisticResolutionStatus.Confirmed;
            _lastRejectionReasonKey = string.Empty;
            _refreshRequested = false;
            return true;
        }

        /// <summary>
        /// Mode A/B rejection: ignores stale rejections whose sequence does not match the latest prediction.
        /// </summary>
        public bool ApplyReject(SessionId sessionId, ulong rejectedSequence, string reasonKey = "")
        {
            if (sessionId != _sessionId)
            {
                return false;
            }

            if (!HasPending || rejectedSequence != _pendingSequence)
            {
                return false;
            }

            _pendingValue = _confirmedValue;
            _status = OptimisticResolutionStatus.Rejected;
            _lastRejectionReasonKey = reasonKey ?? string.Empty;
            _refreshRequested = false;
            return true;
        }

        /// <summary>
        /// Advances monotonic clock; when an in-flight prediction times out, Mode B marks refresh needed
        /// and transitions to Unknown until authoritative readback succeeds; Mode A rolls back to Unknown.
        /// </summary>
        public bool Tick(double nowMonotonicSeconds)
        {
            if (!HasPending || double.IsNaN(nowMonotonicSeconds) || double.IsInfinity(nowMonotonicSeconds))
            {
                return false;
            }

            if (nowMonotonicSeconds < _pendingDeadlineMonotonicSeconds)
            {
                return false;
            }

            _refreshRequested = true;
            _status = OptimisticResolutionStatus.Unknown;
            _lastRejectionReasonKey = "multiplayer.optimistic.timeout";
            return true;
        }

        /// <summary>
        /// Applies an authoritative snapshot readback (Mode B refresh or Mode A server snapshot).
        /// </summary>
        public bool ApplyAuthoritativeRefresh(SessionId sessionId, T authoritativeValue, ulong revision = 0ul)
        {
            if (sessionId != _sessionId)
            {
                return false;
            }

            if (revision != 0ul && revision < _confirmedRevision)
            {
                return false;
            }

            if (revision != 0ul)
            {
                _confirmedRevision = revision;
            }

            _confirmedValue = authoritativeValue;
            _pendingValue = authoritativeValue;
            _status = OptimisticResolutionStatus.Confirmed;
            _lastRejectionReasonKey = string.Empty;
            _refreshRequested = false;
            return true;
        }

        /// <summary>
        /// Explicitly leaves state as Unknown when authoritative refresh fails (never fabricates Confirmed).
        /// </summary>
        public void MarkRefreshFailed(SessionId sessionId, string reasonKey = "")
        {
            if (sessionId != _sessionId)
            {
                return;
            }

            _status = OptimisticResolutionStatus.Unknown;
            _lastRejectionReasonKey = string.IsNullOrEmpty(reasonKey)
                ? "multiplayer.optimistic.refresh_failed"
                : reasonKey;
            _refreshRequested = false;
        }

        public bool MatchesConfirmed(T candidate)
        {
            return _comparer.Equals(_confirmedValue, candidate);
        }

        public void ResetForSession(SessionId nextSessionId, T initialConfirmedValue = default)
        {
            _sessionId = nextSessionId;
            _confirmedRevision = 0ul;
            _pendingSequence = 0ul;
            _confirmedValue = initialConfirmedValue;
            _pendingValue = initialConfirmedValue;
            _pendingDeadlineMonotonicSeconds = 0d;
            _status = OptimisticResolutionStatus.Confirmed;
            _lastRejectionReasonKey = string.Empty;
            _refreshRequested = false;
        }
    }
}
