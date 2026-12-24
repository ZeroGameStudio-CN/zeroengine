using System;

namespace ZeroEngine.Performance
{
    /// <summary>
    /// Pure C# monotonic-clock cleanup gate that coalesces repeated resource-cleanup requests
    /// (such as Resources.UnloadUnusedAssets across consecutive room transitions), enforces a post-success cooldown,
    /// guarantees bounded max-deferral and urgent memory-pressure bypass, and retains pending state on failure.
    /// </summary>
    public sealed class ThrottledResourceCleanupGate
    {
        private readonly long _cooldownMs;
        private readonly long _maxDeferralMs;

        private bool _pending;
        private bool _urgent;
        private bool _hasFirstPendingTimestamp;
        private long _firstPendingAtMs;
        private bool _hasLastCompletedTimestamp;
        private long _lastCompletedAtMs;
        private bool _inFlight;
        private long _activeTicket;
        private long _nextTicket = 1;
        private bool _requestedWhileInFlight;
        private bool _urgentWhileInFlight;
        private int _completedCount;
        private int _coalescedRequestCount;

        public ThrottledResourceCleanupGate(long cooldownMs = 15_000, long maxDeferralMs = 60_000)
        {
            if (cooldownMs < 0)
                throw new ArgumentOutOfRangeException(nameof(cooldownMs));
            if (maxDeferralMs < 0)
                throw new ArgumentOutOfRangeException(nameof(maxDeferralMs));

            _cooldownMs = cooldownMs;
            _maxDeferralMs = maxDeferralMs;
        }

        public long CooldownMs => _cooldownMs;
        public long MaxDeferralMs => _maxDeferralMs;
        public bool HasPendingRequest => _pending || _requestedWhileInFlight;
        public bool IsInFlight => _inFlight;
        public bool IsUrgentPending => _urgent || _urgentWhileInFlight;
        public int CompletedCount => _completedCount;
        public int CoalescedRequestCount => _coalescedRequestCount;

        public void Request(bool urgent = false)
        {
            if (_inFlight)
            {
                if (_requestedWhileInFlight)
                    _coalescedRequestCount++;
                _requestedWhileInFlight = true;
                if (urgent)
                    _urgentWhileInFlight = true;
                return;
            }

            if (_pending)
                _coalescedRequestCount++;
            _pending = true;
            if (urgent)
                _urgent = true;
        }

        public void Request(long nowMs, bool urgent = false)
        {
            bool wasPending = _pending;
            Request(urgent);
            if (!_inFlight && !wasPending)
            {
                _firstPendingAtMs = nowMs;
                _hasFirstPendingTimestamp = true;
            }
        }

        public bool TryBegin(long nowMs, bool safe, out long ticket)
        {
            ticket = 0;
            if (_inFlight || !_pending)
                return false;

            if (!_hasFirstPendingTimestamp)
            {
                _firstPendingAtMs = nowMs;
                _hasFirstPendingTimestamp = true;
            }

            if (!safe)
                return false;

            bool cooldownElapsed = !_hasLastCompletedTimestamp || (nowMs - _lastCompletedAtMs) >= _cooldownMs;
            bool maxDeferralReached = (nowMs - _firstPendingAtMs) >= _maxDeferralMs;
            if (!_urgent && !cooldownElapsed && !maxDeferralReached)
                return false;

            _inFlight = true;
            _pending = false;
            _urgent = false;
            _hasFirstPendingTimestamp = false;
            _requestedWhileInFlight = false;
            _urgentWhileInFlight = false;
            _activeTicket = _nextTicket++;
            ticket = _activeTicket;
            return true;
        }

        public void Complete(long ticket, long nowMs, bool success)
        {
            if (!_inFlight || ticket <= 0 || ticket != _activeTicket)
                throw new InvalidOperationException($"Invalid or inactive cleanup ticket: {ticket}.");

            _inFlight = false;
            _activeTicket = 0;

            if (success)
            {
                _hasLastCompletedTimestamp = true;
                _lastCompletedAtMs = nowMs;
                _completedCount++;
                if (_requestedWhileInFlight)
                {
                    _pending = true;
                    _urgent = _urgentWhileInFlight;
                    _firstPendingAtMs = nowMs;
                    _hasFirstPendingTimestamp = true;
                }
            }
            else
            {
                // Preserve pending state on failed cleanup so the next safe window retries without cooldown penalty.
                _pending = true;
                _urgent = _urgentWhileInFlight;
                _firstPendingAtMs = nowMs;
                _hasFirstPendingTimestamp = true;
            }

            _requestedWhileInFlight = false;
            _urgentWhileInFlight = false;
        }

        public void Reset()
        {
            _pending = false;
            _urgent = false;
            _hasFirstPendingTimestamp = false;
            _firstPendingAtMs = 0;
            _hasLastCompletedTimestamp = false;
            _lastCompletedAtMs = 0;
            _inFlight = false;
            _activeTicket = 0;
            _requestedWhileInFlight = false;
            _urgentWhileInFlight = false;
            _completedCount = 0;
            _coalescedRequestCount = 0;
        }
    }
}
