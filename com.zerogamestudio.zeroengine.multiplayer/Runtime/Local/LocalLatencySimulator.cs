using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer.Local
{
    public enum LocalLatencySimulationMode : byte
    {
        Fixed = 0,
        Jitter = 1,
        Unknown = 2,
        Timeout = 3,
        Unavailable = 4
    }

    /// <summary>
    /// Configurable pure-C# <see cref="IRoomLatencyEstimator"/> for non-Steam cross-platform
    /// testing (fixed RTT, deterministic jitter, unknown, timeout, unavailable, and self-host 0ms).
    /// </summary>
    public sealed class LocalLatencySimulator : IRoomLatencyEstimator
    {
        private readonly object _gate = new object();
        private readonly Dictionary<RoomId, RoomOverride> _overrides = new Dictionary<RoomId, RoomOverride>();
        private readonly Dictionary<RoomId, RoomLatencyEstimate> _cache = new Dictionary<RoomId, RoomLatencyEstimate>();
        private readonly UserIdentityKey _localObserver;
        private readonly string _providerId;
        private readonly Func<long> _monotonicClockMs;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

        private LocalLatencySimulationMode _mode;
        private int _baseRttMs;
        private int _jitterAmplitudeMs;
        private LatencyRouteKind _routeKind;
        private TimeSpan _simulatedDelay;
        private int _seed;
        private int _sampleCounter;

        public LocalLatencySimulator(
            LocalLatencySimulationMode mode = LocalLatencySimulationMode.Fixed,
            int baseRttMs = 25,
            int jitterAmplitudeMs = 0,
            LatencyRouteKind routeKind = LatencyRouteKind.Direct,
            UserIdentityKey localObserver = default,
            string providerId = "local",
            TimeSpan? simulatedDelay = null,
            int seed = 1337,
            Func<long> monotonicClockMsProvider = null)
        {
            if (baseRttMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(baseRttMs));
            }

            if (jitterAmplitudeMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(jitterAmplitudeMs));
            }

            _mode = mode;
            _baseRttMs = baseRttMs;
            _jitterAmplitudeMs = jitterAmplitudeMs;
            _routeKind = routeKind;
            _localObserver = localObserver;
            _providerId = string.IsNullOrWhiteSpace(providerId) ? "local" : providerId.Trim();
            _simulatedDelay = simulatedDelay ?? TimeSpan.Zero;
            if (_simulatedDelay < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(simulatedDelay));
            }

            _seed = seed;
            _monotonicClockMs = monotonicClockMsProvider ?? (() => _stopwatch.ElapsedMilliseconds);
        }

        public int EstimationCalls
        {
            get
            {
                lock (_gate)
                {
                    return _sampleCounter;
                }
            }
        }

        public void Configure(
            LocalLatencySimulationMode mode,
            int baseRttMs = 25,
            int jitterAmplitudeMs = 0,
            LatencyRouteKind routeKind = LatencyRouteKind.Direct,
            TimeSpan? simulatedDelay = null)
        {
            if (baseRttMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(baseRttMs));
            }

            if (jitterAmplitudeMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(jitterAmplitudeMs));
            }

            TimeSpan delay = simulatedDelay ?? TimeSpan.Zero;
            if (delay < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(simulatedDelay));
            }

            lock (_gate)
            {
                _mode = mode;
                _baseRttMs = baseRttMs;
                _jitterAmplitudeMs = jitterAmplitudeMs;
                _routeKind = routeKind;
                _simulatedDelay = delay;
                _cache.Clear();
            }
        }

        public void SetRoomFixedLatency(
            RoomId roomId,
            int rttMs,
            LatencyRouteKind routeKind = LatencyRouteKind.Direct)
        {
            if (roomId.IsEmpty)
            {
                throw new ArgumentException("RoomId must not be empty.", nameof(roomId));
            }

            if (rttMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rttMs));
            }

            lock (_gate)
            {
                _overrides[roomId] = new RoomOverride(LocalLatencySimulationMode.Fixed, rttMs, 0, routeKind);
                _cache.Remove(roomId);
            }
        }

        public void SetRoomJitterLatency(
            RoomId roomId,
            int baseRttMs,
            int jitterAmplitudeMs,
            LatencyRouteKind routeKind = LatencyRouteKind.Direct)
        {
            if (roomId.IsEmpty)
            {
                throw new ArgumentException("RoomId must not be empty.", nameof(roomId));
            }

            if (baseRttMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(baseRttMs));
            }

            if (jitterAmplitudeMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(jitterAmplitudeMs));
            }

            lock (_gate)
            {
                _overrides[roomId] = new RoomOverride(
                    LocalLatencySimulationMode.Jitter,
                    baseRttMs,
                    jitterAmplitudeMs,
                    routeKind);
                _cache.Remove(roomId);
            }
        }

        public void SetRoomMode(RoomId roomId, LocalLatencySimulationMode mode)
        {
            if (roomId.IsEmpty)
            {
                throw new ArgumentException("RoomId must not be empty.", nameof(roomId));
            }

            lock (_gate)
            {
                _overrides[roomId] = new RoomOverride(mode, _baseRttMs, _jitterAmplitudeMs, _routeKind);
                _cache.Remove(roomId);
            }
        }

        public void ClearRoomOverride(RoomId roomId)
        {
            lock (_gate)
            {
                _overrides.Remove(roomId);
                _cache.Remove(roomId);
            }
        }

        public async Task<OperationResult<RoomLatencyEstimate>> EstimateRoomLatencyAsync(
            RoomListing room,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return OperationResult<RoomLatencyEstimate>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled");
            }

            if (room.RoomId.IsEmpty)
            {
                return OperationResult<RoomLatencyEstimate>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.room_id_invalid");
            }

            TimeSpan delay;
            lock (_gate)
            {
                delay = _simulatedDelay;
            }

            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return OperationResult<RoomLatencyEstimate>.Failure(
                        MultiplayerErrorCode.Cancelled,
                        "multiplayer.error.cancelled");
                }
            }

            lock (_gate)
            {
                if (_cache.TryGetValue(room.RoomId, out RoomLatencyEstimate cached))
                {
                    return OperationResult<RoomLatencyEstimate>.Success(cached);
                }

                _sampleCounter++;
                long nowMs = _monotonicClockMs();
                UserIdentityKey target = new UserIdentityKey(_providerId, room.Host.Id);

                if (!_localObserver.IsEmpty && !room.Host.Id.IsEmpty && _localObserver.UserId == room.Host.Id)
                {
                    RoomLatencyEstimate localEstimate = RoomLatencyEstimate.Create(
                        room.RoomId,
                        _localObserver,
                        target,
                        LatencyRouteKind.Loopback,
                        0,
                        nowMs,
                        LatencyConfidence.Measured);
                    _cache[room.RoomId] = localEstimate;
                    return OperationResult<RoomLatencyEstimate>.Success(localEstimate);
                }

                LocalLatencySimulationMode mode = _mode;
                int baseRtt = _baseRttMs;
                int jitter = _jitterAmplitudeMs;
                LatencyRouteKind route = _routeKind;
                if (_overrides.TryGetValue(room.RoomId, out RoomOverride roomOverride))
                {
                    mode = roomOverride.Mode;
                    baseRtt = roomOverride.BaseRttMs;
                    jitter = roomOverride.JitterAmplitudeMs;
                    route = roomOverride.RouteKind;
                }

                switch (mode)
                {
                    case LocalLatencySimulationMode.Timeout:
                        return OperationResult<RoomLatencyEstimate>.Failure(
                            MultiplayerErrorCode.Timeout,
                            "multiplayer.local.latency_timeout",
                            room.RoomId.Value);

                    case LocalLatencySimulationMode.Unavailable:
                        return OperationResult<RoomLatencyEstimate>.Failure(
                            MultiplayerErrorCode.PlatformUnavailable,
                            "multiplayer.local.latency_unavailable",
                            room.RoomId.Value);

                    case LocalLatencySimulationMode.Unknown:
                    {
                        RoomLatencyEstimate unknown = RoomLatencyEstimate.Unknown(room.RoomId);
                        _cache[room.RoomId] = unknown;
                        return OperationResult<RoomLatencyEstimate>.Success(unknown);
                    }

                    case LocalLatencySimulationMode.Jitter:
                    {
                        int delta = ComputeDeterministicJitter(room.RoomId.Value, _seed, _sampleCounter, jitter);
                        int rtt = Math.Max(0, baseRtt + delta);
                        RoomLatencyEstimate estimate = RoomLatencyEstimate.Create(
                            room.RoomId,
                            _localObserver,
                            target,
                            route,
                            rtt,
                            nowMs,
                            LatencyConfidence.Estimated);
                        _cache[room.RoomId] = estimate;
                        return OperationResult<RoomLatencyEstimate>.Success(estimate);
                    }

                    default:
                    {
                        RoomLatencyEstimate estimate = RoomLatencyEstimate.Create(
                            room.RoomId,
                            _localObserver,
                            target,
                            route,
                            baseRtt,
                            nowMs,
                            LatencyConfidence.Measured);
                        _cache[room.RoomId] = estimate;
                        return OperationResult<RoomLatencyEstimate>.Success(estimate);
                    }
                }
            }
        }

        public void InvalidateEstimates()
        {
            lock (_gate)
            {
                _cache.Clear();
            }
        }

        private static int ComputeDeterministicJitter(string roomId, int seed, int counter, int amplitude)
        {
            if (amplitude <= 0)
            {
                return 0;
            }

            unchecked
            {
                uint hash = (uint)seed * 16777619u ^ (uint)counter * 2166136261u;
                for (int i = 0; i < roomId.Length; i++)
                {
                    hash = (hash ^ roomId[i]) * 16777619u;
                }

                int span = amplitude * 2 + 1;
                return (int)(hash % (uint)span) - amplitude;
            }
        }

        private readonly struct RoomOverride
        {
            public RoomOverride(
                LocalLatencySimulationMode mode,
                int baseRttMs,
                int jitterAmplitudeMs,
                LatencyRouteKind routeKind)
            {
                Mode = mode;
                BaseRttMs = baseRttMs;
                JitterAmplitudeMs = jitterAmplitudeMs;
                RouteKind = routeKind;
            }

            public LocalLatencySimulationMode Mode { get; }
            public int BaseRttMs { get; }
            public int JitterAmplitudeMs { get; }
            public LatencyRouteKind RouteKind { get; }
        }
    }
}
