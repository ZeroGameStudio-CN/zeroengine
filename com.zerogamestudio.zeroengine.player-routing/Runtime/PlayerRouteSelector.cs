using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace ZeroEngine.PlayerRouting
{
    /// <summary>
    /// Minimal v1 dual-entry route selector for ZeroEngine player services.
    /// Owns region-based default lane choice, per-service monotonic cooldown with
    /// single-probe recovery, network-change reset, and bounded single-failover checks.
    /// </summary>
    public sealed class PlayerRouteSelector
    {
        public const int MaxPhysicalAttemptsPerRound = 2;

        private static readonly long s_startTimestamp = Stopwatch.GetTimestamp();
        private static long s_nextSelectorId;

        private readonly object _sync = new object();
        private readonly long _selectorId;
        private readonly PlayerRouteEndpoints _endpoints;
        private readonly TimeSpan _cooldownDuration;
        private readonly TimeSpan _minimumFailoverBudget;
        private readonly TimeSpan _probeLeaseTimeout;
        private readonly Func<TimeSpan> _monotonicClock;
        private readonly PlayerRouteLane _preferredLane;
        private readonly Dictionary<string, ServiceRouteState> _serviceStates =
            new Dictionary<string, ServiceRouteState>(StringComparer.OrdinalIgnoreCase);

        private long _networkGeneration = 1;
        private long _nextAttemptId;

        public PlayerRouteEndpoints Endpoints => _endpoints;
        public PlayerRouteLane PreferredLane => _preferredLane;
        public PlayerRouteLane BackupLane => AlternateLane(_preferredLane);
        public TimeSpan MinimumFailoverBudget => _minimumFailoverBudget;

        public long NetworkGeneration
        {
            get
            {
                lock (_sync)
                {
                    return _networkGeneration;
                }
            }
        }

        public PlayerRouteSelector(PlayerRouteEndpoints endpoints)
            : this(new PlayerRouteSelectorOptions(endpoints))
        {
        }

        public PlayerRouteSelector(PlayerRouteSelectorOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (options.Endpoints == null)
            {
                throw new ArgumentException("Options.Endpoints is required.", nameof(options));
            }

            if (options.CooldownDuration <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "CooldownDuration must be greater than zero.");
            }

            if (options.MinimumFailoverBudget < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "MinimumFailoverBudget cannot be negative.");
            }

            if (options.ProbeLeaseTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "ProbeLeaseTimeout must be greater than zero.");
            }

            _selectorId = Interlocked.Increment(ref s_nextSelectorId);
            _endpoints = options.Endpoints;
            _cooldownDuration = options.CooldownDuration;
            _minimumFailoverBudget = options.MinimumFailoverBudget;
            _probeLeaseTimeout = options.ProbeLeaseTimeout;
            _monotonicClock = options.MonotonicClock ?? DefaultMonotonicClock;
            _preferredLane = (options.RegionMode != PlayerRouteRegionMode.Auto
                || options.LanguageTagProvider != null
                || options.UtcOffsetProvider != null)
                ? PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    options.RegionMode,
                    options.RegionIsoCodeProvider,
                    options.LanguageTagProvider,
                    options.UtcOffsetProvider)
                : ResolveInitialPreferredLane(options.RegionIsoCodeProvider);
        }

        public static PlayerRouteLane ResolveInitialPreferredLane(Func<string> regionIsoCodeProvider = null)
        {
            string isoCode = null;
            try
            {
                isoCode = regionIsoCodeProvider != null
                    ? regionIsoCodeProvider()
                    : RegionInfo.CurrentRegion?.TwoLetterISORegionName;
            }
            catch
            {
                return PlayerRouteLane.Edge;
            }

            if (string.IsNullOrWhiteSpace(isoCode))
            {
                return PlayerRouteLane.Edge;
            }

            return string.Equals(isoCode.Trim(), "CN", StringComparison.OrdinalIgnoreCase)
                ? PlayerRouteLane.Direct
                : PlayerRouteLane.Edge;
        }

        public PlayerRouteSelection Select(
            string service,
            string operation,
            PlayerRouteReplayPolicy replayPolicy)
        {
            string normalizedService = NormalizeRequired(service, nameof(service));
            string normalizedOperation = NormalizeRequired(operation, nameof(operation));

            lock (_sync)
            {
                TimeSpan now = ReadClockLocked();
                ServiceRouteState state = GetOrCreateStateLocked(normalizedService);
                PlayerRouteLane chosenLane = _preferredLane;
                bool isRecoveryProbe = false;

                if (state.HasCooldown)
                {
                    if (now < state.CooldownUntil)
                    {
                        chosenLane = BackupLane;
                    }
                    else if (state.ProbeInFlight && now < state.ProbeLeaseUntil)
                    {
                        chosenLane = BackupLane;
                    }
                    else
                    {
                        chosenLane = _preferredLane;
                        isRecoveryProbe = true;
                    }
                }

                long attemptId = ++_nextAttemptId;
                if (isRecoveryProbe)
                {
                    state.ProbeInFlight = true;
                    state.ProbeAttemptId = attemptId;
                    state.ProbeLeaseUntil = now + _probeLeaseTimeout;
                }

                return new PlayerRouteSelection(
                    selectorId: _selectorId,
                    attemptId: attemptId,
                    service: normalizedService,
                    operation: normalizedOperation,
                    replayPolicy: replayPolicy,
                    lane: chosenLane,
                    preferredLane: _preferredLane,
                    origin: _endpoints.GetOrigin(chosenLane),
                    attemptNumber: 1,
                    networkGeneration: _networkGeneration,
                    isRecoveryProbe: isRecoveryProbe);
            }
        }

        public void Report(PlayerRouteSelection attempt, PlayerRouteOutcome outcome)
        {
            ValidateSelection(attempt);

            lock (_sync)
            {
                RecordOutcomeLocked(attempt, outcome);
            }
        }

        public bool TryFailover(
            PlayerRouteSelection attempt,
            PlayerRouteOutcome outcome,
            TimeSpan remainingBudget,
            out PlayerRouteSelection failoverSelection)
        {
            ValidateSelection(attempt);
            failoverSelection = default;

            lock (_sync)
            {
                RecordOutcomeLocked(attempt, outcome);

                if (attempt.AttemptNumber >= MaxPhysicalAttemptsPerRound)
                {
                    return false;
                }

                if (!HasSufficientBudget(remainingBudget))
                {
                    return false;
                }

                if (!CanFailoverNow(attempt.ReplayPolicy, outcome))
                {
                    return false;
                }

                ServiceRouteState state = GetOrCreateStateLocked(attempt.Service);
                if (!state.TryMarkFailoverConsumed(attempt.AttemptId))
                {
                    return false;
                }

                PlayerRouteLane nextLane = AlternateLane(attempt.Lane);
                long attemptId = ++_nextAttemptId;
                failoverSelection = new PlayerRouteSelection(
                    selectorId: _selectorId,
                    attemptId: attemptId,
                    service: attempt.Service,
                    operation: attempt.Operation,
                    replayPolicy: attempt.ReplayPolicy,
                    lane: nextLane,
                    preferredLane: _preferredLane,
                    origin: _endpoints.GetOrigin(nextLane),
                    attemptNumber: attempt.AttemptNumber + 1,
                    networkGeneration: _networkGeneration,
                    isRecoveryProbe: false);
                return true;
            }
        }

        public void NotifyNetworkChanged()
        {
            lock (_sync)
            {
                _networkGeneration++;
                _serviceStates.Clear();
            }
        }

        public bool TryRewriteUri(Uri requestUri, PlayerRouteSelection selection, out Uri rewrittenUri)
        {
            ValidateSelection(selection);
            return _endpoints.TryRewriteUri(requestUri, selection.Lane, out rewrittenUri);
        }

        public Uri RewriteUri(Uri requestUri, PlayerRouteSelection selection)
        {
            ValidateSelection(selection);
            return _endpoints.RewriteUri(requestUri, selection.Lane);
        }

        private void RecordOutcomeLocked(PlayerRouteSelection attempt, PlayerRouteOutcome outcome)
        {
            if (attempt.NetworkGeneration != _networkGeneration)
            {
                return;
            }

            ServiceRouteState state = GetOrCreateStateLocked(attempt.Service);
            if (!state.TryMarkAttemptReported(attempt.AttemptId))
            {
                return;
            }

            TimeSpan now = ReadClockLocked();
            bool ownsProbe = attempt.IsRecoveryProbe
                && state.ProbeInFlight
                && state.ProbeAttemptId == attempt.AttemptId;

            if (attempt.Lane != _preferredLane)
            {
                return;
            }

            switch (outcome.Kind)
            {
                case PlayerRouteOutcomeKind.Succeeded:
                case PlayerRouteOutcomeKind.BusinessRejection:
                case PlayerRouteOutcomeKind.PayloadTooLarge413:
                    state.ClearCooldown();
                    break;

                case PlayerRouteOutcomeKind.TransportError:
                case PlayerRouteOutcomeKind.Timeout:
                case PlayerRouteOutcomeKind.EdgeFault:
                case PlayerRouteOutcomeKind.EdgeChallenge:
                    state.StartCooldown(now + _cooldownDuration);
                    break;

                case PlayerRouteOutcomeKind.OriginOrUnknown5xx:
                case PlayerRouteOutcomeKind.RateLimited429:
                    if (ownsProbe)
                    {
                        state.StartCooldown(now + _cooldownDuration);
                    }
                    break;

                case PlayerRouteOutcomeKind.Cancelled:
                    if (ownsProbe)
                    {
                        state.ReleaseProbe();
                    }
                    break;
            }
        }

        private bool HasSufficientBudget(TimeSpan remainingBudget)
        {
            if (remainingBudget <= TimeSpan.Zero)
            {
                return false;
            }

            return remainingBudget >= _minimumFailoverBudget;
        }

        private static bool CanFailoverNow(PlayerRouteReplayPolicy replayPolicy, PlayerRouteOutcome outcome)
        {
            if (replayPolicy == PlayerRouteReplayPolicy.DeferFailoverToNextRetry)
            {
                return false;
            }

            switch (outcome.Kind)
            {
                case PlayerRouteOutcomeKind.EdgeChallenge:
                    return true;

                case PlayerRouteOutcomeKind.TransportError:
                case PlayerRouteOutcomeKind.EdgeFault:
                case PlayerRouteOutcomeKind.Timeout:
                    if (outcome.ConfirmedUnsent)
                    {
                        return true;
                    }

                    return replayPolicy == PlayerRouteReplayPolicy.ReadOnlyIdempotent
                        || replayPolicy == PlayerRouteReplayPolicy.WriteWithSharedIdempotency;

                case PlayerRouteOutcomeKind.Succeeded:
                case PlayerRouteOutcomeKind.OriginOrUnknown5xx:
                case PlayerRouteOutcomeKind.RateLimited429:
                case PlayerRouteOutcomeKind.PayloadTooLarge413:
                case PlayerRouteOutcomeKind.BusinessRejection:
                case PlayerRouteOutcomeKind.Cancelled:
                default:
                    return false;
            }
        }

        private ServiceRouteState GetOrCreateStateLocked(string service)
        {
            if (!_serviceStates.TryGetValue(service, out ServiceRouteState state))
            {
                state = new ServiceRouteState();
                _serviceStates[service] = state;
            }

            return state;
        }

        private TimeSpan ReadClockLocked()
        {
            return _monotonicClock();
        }

        private void ValidateSelection(PlayerRouteSelection selection)
        {
            if (!selection.IsValid || selection.SelectorId != _selectorId)
            {
                throw new ArgumentException(
                    "Selection was not created by this PlayerRouteSelector instance.",
                    nameof(selection));
            }
        }

        private static PlayerRouteLane AlternateLane(PlayerRouteLane lane)
        {
            return lane == PlayerRouteLane.Direct ? PlayerRouteLane.Edge : PlayerRouteLane.Direct;
        }

        private static string NormalizeRequired(string value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Value cannot be null or whitespace.", paramName);
            }

            return value.Trim();
        }

        private static TimeSpan DefaultMonotonicClock()
        {
            long elapsedTicks = Stopwatch.GetTimestamp() - s_startTimestamp;
            double seconds = (double)elapsedTicks / Stopwatch.Frequency;
            return TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond));
        }

        private sealed class ServiceRouteState
        {
            private const int MaxTrackedAttempts = 512;

            private readonly HashSet<long> _reportedAttemptIds = new HashSet<long>();
            private readonly Queue<long> _reportedAttemptOrder = new Queue<long>();
            private readonly HashSet<long> _failoverAttemptIds = new HashSet<long>();
            private readonly Queue<long> _failoverAttemptOrder = new Queue<long>();

            public bool HasCooldown;
            public TimeSpan CooldownUntil;
            public bool ProbeInFlight;
            public long ProbeAttemptId;
            public TimeSpan ProbeLeaseUntil;

            public bool TryMarkAttemptReported(long attemptId)
            {
                return TryTrackId(attemptId, _reportedAttemptIds, _reportedAttemptOrder);
            }

            public bool TryMarkFailoverConsumed(long attemptId)
            {
                return TryTrackId(attemptId, _failoverAttemptIds, _failoverAttemptOrder);
            }

            private static bool TryTrackId(long attemptId, HashSet<long> set, Queue<long> order)
            {
                if (!set.Add(attemptId))
                {
                    return false;
                }

                order.Enqueue(attemptId);
                while (order.Count > MaxTrackedAttempts)
                {
                    long oldest = order.Dequeue();
                    set.Remove(oldest);
                }

                return true;
            }

            public void StartCooldown(TimeSpan cooldownUntil)
            {
                HasCooldown = true;
                CooldownUntil = cooldownUntil;
                ReleaseProbe();
            }

            public void ClearCooldown()
            {
                HasCooldown = false;
                CooldownUntil = TimeSpan.Zero;
                ReleaseProbe();
            }

            public void ReleaseProbe()
            {
                ProbeInFlight = false;
                ProbeAttemptId = 0;
                ProbeLeaseUntil = TimeSpan.Zero;
            }
        }
    }
}
