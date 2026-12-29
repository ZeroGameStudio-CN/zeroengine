#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using System.Diagnostics;
using FishNet.Managing;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>
    /// FishNet implementation of <see cref="ISessionLatencyProvider"/> backed by
    /// <see cref="FishNet.Managing.Timing.TimeManager.RoundTripTime"/> and optional per-seat updates.
    /// Transport-neutral across SteamP2P, LocalDirect, LAN, Relay, and DedicatedServer.
    /// </summary>
    public sealed class FishNetLatencyProvider : ISessionLatencyProvider, IDisposable
    {
        private readonly object _gate = new object();
        private readonly Dictionary<int, SessionPeerLatency> _seatLatencies = new Dictionary<int, SessionPeerLatency>();
        private readonly NetworkManager _networkManager;
        private readonly Func<long> _monotonicMsClock;
        private readonly UserIdentityKey _observerIdentity;

        private int _serverSeatIndex;
        private LatencyRouteKind _routeKind;
        private long _lastTimeManagerRttMs = -1L;
        private long _lastTimeManagerSampledMs;
        private bool _disposed;

        public FishNetLatencyProvider(
            NetworkManager networkManager = null,
            TransportMode transportMode = TransportMode.LocalDirect,
            UserIdentityKey observerIdentity = default(UserIdentityKey),
            int serverSeatIndex = 0,
            Func<long> monotonicMsClock = null)
        {
            _networkManager = networkManager;
            _routeKind = MapRouteKind(transportMode);
            _observerIdentity = observerIdentity;
            _serverSeatIndex = serverSeatIndex;
            _monotonicMsClock = monotonicMsClock ?? DefaultMonotonicMs;

            if (_networkManager != null && _networkManager.TimeManager != null)
            {
                _networkManager.TimeManager.OnRoundTripTimeUpdated += HandleRoundTripTimeUpdated;
                if (_networkManager.IsClientStarted && _networkManager.TimeManager.RoundTripTime >= 0)
                {
                    HandleRoundTripTimeUpdated(_networkManager.TimeManager.RoundTripTime);
                }
            }
        }

        public LatencyRouteKind RouteKind => _routeKind;

        public static LatencyRouteKind MapRouteKind(TransportMode mode)
        {
            switch (mode)
            {
                case TransportMode.SteamP2P:
                case TransportMode.Relay:
                    return LatencyRouteKind.Relay;
                case TransportMode.LocalDirect:
                case TransportMode.LanDirect:
                    return LatencyRouteKind.Direct;
                case TransportMode.DedicatedServer:
                    return LatencyRouteKind.Dedicated;
                default:
                    return LatencyRouteKind.Unknown;
            }
        }

        public void SetTransportMode(TransportMode mode)
        {
            lock (_gate)
            {
                _routeKind = MapRouteKind(mode);
            }
        }

        public void UpdatePeerLatency(
            int seatIndex,
            int rttMs,
            UserIdentityKey targetIdentity = default(UserIdentityKey),
            LatencyRouteKind? routeOverride = null,
            LatencyConfidence confidence = LatencyConfidence.Measured)
        {
            if (seatIndex < 0)
            {
                return;
            }

            lock (_gate)
            {
                LatencyRouteKind route = routeOverride ?? _routeKind;
                long sampledAt = _monotonicMsClock();
                if (rttMs < 0)
                {
                    _seatLatencies[seatIndex] = SessionPeerLatency.Unknown(seatIndex);
                    return;
                }

                _seatLatencies[seatIndex] = new SessionPeerLatency(
                    seatIndex,
                    _observerIdentity,
                    targetIdentity,
                    route,
                    rttMs,
                    LatencyBandClassifier.Classify(rttMs, route),
                    sampledAt,
                    confidence);
            }
        }

        public void RemoveSeat(int seatIndex)
        {
            lock (_gate)
            {
                _seatLatencies.Remove(seatIndex);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _seatLatencies.Clear();
                _lastTimeManagerRttMs = -1L;
                _lastTimeManagerSampledMs = 0L;
            }
        }

        public bool TryGetPeerLatency(int seatIndex, out SessionPeerLatency latency)
        {
            if (seatIndex < 0)
            {
                latency = SessionPeerLatency.Unknown(seatIndex);
                return false;
            }

            lock (_gate)
            {
                if (_seatLatencies.TryGetValue(seatIndex, out latency))
                {
                    return latency.HasValidRtt;
                }

                if (seatIndex == _serverSeatIndex && TryBuildLocalClientLatencyLocked(out latency))
                {
                    return latency.HasValidRtt;
                }
            }

            latency = SessionPeerLatency.Unknown(seatIndex);
            return false;
        }

        public void CopyAllLatencies(List<SessionPeerLatency> output)
        {
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            output.Clear();
            lock (_gate)
            {
                bool hasServerSeat = false;
                foreach (KeyValuePair<int, SessionPeerLatency> pair in _seatLatencies)
                {
                    if (pair.Key == _serverSeatIndex)
                    {
                        hasServerSeat = true;
                    }

                    output.Add(pair.Value);
                }

                if (!hasServerSeat && _serverSeatIndex >= 0 && TryBuildLocalClientLatencyLocked(out SessionPeerLatency serverLatency))
                {
                    output.Add(serverLatency);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_networkManager != null && _networkManager.TimeManager != null)
            {
                _networkManager.TimeManager.OnRoundTripTimeUpdated -= HandleRoundTripTimeUpdated;
            }

            Clear();
        }

        private void HandleRoundTripTimeUpdated(long rttMs)
        {
            if (_disposed || rttMs < 0)
            {
                return;
            }

            lock (_gate)
            {
                _lastTimeManagerRttMs = rttMs;
                _lastTimeManagerSampledMs = _monotonicMsClock();
            }
        }

        private bool TryBuildLocalClientLatencyLocked(out SessionPeerLatency latency)
        {
            latency = SessionPeerLatency.Unknown(_serverSeatIndex);
            long rtt = _lastTimeManagerRttMs;
            long sampledAt = _lastTimeManagerSampledMs;

            if (rtt < 0 && _networkManager != null && _networkManager.IsClientStarted && _networkManager.TimeManager != null)
            {
                rtt = _networkManager.TimeManager.RoundTripTime;
                sampledAt = _monotonicMsClock();
            }

            if (rtt < 0)
            {
                return false;
            }

            int clampedRtt = rtt > int.MaxValue ? int.MaxValue : (int)rtt;
            LatencyRouteKind route = _networkManager != null && _networkManager.IsHostStarted
                ? LatencyRouteKind.Loopback
                : _routeKind;
            latency = new SessionPeerLatency(
                _serverSeatIndex,
                _observerIdentity,
                default(UserIdentityKey),
                route,
                clampedRtt,
                LatencyBandClassifier.Classify(clampedRtt, route),
                sampledAt,
                LatencyConfidence.Measured);
            return latency.HasValidRtt;
        }

        private static long DefaultMonotonicMs()
        {
            return (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        }
    }
}
#endif
