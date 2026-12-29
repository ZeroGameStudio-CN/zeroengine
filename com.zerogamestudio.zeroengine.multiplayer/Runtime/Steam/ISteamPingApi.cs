#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    /// <summary>
    /// Opt-in Steam SDR ping location API sharing the single <see cref="SteamRuntimeOwner"/>.
    /// Never initializes or pumps SteamAPI independently.
    /// </summary>
    public interface ISteamPingApi : IDisposable
    {
        event Action<bool> RelayNetworkReadinessChanged;

        void InitRelayNetworkAccess();
        bool IsRelayNetworkReady();
        bool TryGetLocalPingLocationString(out string pingLocation);
        bool TryEstimatePingMs(string remotePingLoc, out int rttMs);
    }

    public sealed class SteamworksPingApi : ISteamPingApi
    {
        private readonly ISteamRuntime _runtime;
        private Callback<SteamRelayNetworkStatus_t> _relayStatusCallback;
        private bool _lastReady;
        private bool _hasReportedReadiness;
        private bool _disposed;

        public SteamworksPingApi(ISteamRuntime runtime)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _relayStatusCallback = Callback<SteamRelayNetworkStatus_t>.Create(OnRelayNetworkStatus);
        }

        public event Action<bool> RelayNetworkReadinessChanged;

        public void InitRelayNetworkAccess()
        {
            if (_disposed || !_runtime.IsAvailable)
            {
                return;
            }

            try
            {
                SteamNetworkingUtils.InitRelayNetworkAccess();
            }
            catch (Exception)
            {
                // Best-effort warmup; relay readiness stays false until Steam succeeds.
            }
        }

        public bool IsRelayNetworkReady()
        {
            if (_disposed || !_runtime.IsAvailable)
            {
                return false;
            }

            try
            {
                ESteamNetworkingAvailability avail =
                    SteamNetworkingUtils.GetRelayNetworkStatus(out SteamRelayNetworkStatus_t _);
                bool ready = avail == ESteamNetworkingAvailability.k_ESteamNetworkingAvailability_Current;
                PublishReadinessTransition(ready);
                return ready;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool TryGetLocalPingLocationString(out string pingLocation)
        {
            pingLocation = string.Empty;
            if (_disposed || !_runtime.IsAvailable || !IsRelayNetworkReady())
            {
                return false;
            }

            try
            {
                float age = SteamNetworkingUtils.GetLocalPingLocation(out SteamNetworkPingLocation_t local);
                if (age < 0f)
                {
                    return false;
                }

                SteamNetworkingUtils.ConvertPingLocationToString(
                    ref local,
                    out string encoded,
                    Constants.k_cchMaxSteamNetworkingPingLocationString);
                if (string.IsNullOrWhiteSpace(encoded))
                {
                    return false;
                }

                pingLocation = encoded;
                return true;
            }
            catch (Exception)
            {
                pingLocation = string.Empty;
                return false;
            }
        }

        public bool TryEstimatePingMs(string remotePingLoc, out int rttMs)
        {
            rttMs = -1;
            if (_disposed || !_runtime.IsAvailable || string.IsNullOrWhiteSpace(remotePingLoc) ||
                !IsRelayNetworkReady())
            {
                return false;
            }

            try
            {
                if (!SteamNetworkingUtils.ParsePingLocationString(remotePingLoc, out SteamNetworkPingLocation_t remote))
                {
                    return false;
                }

                int estimate = SteamNetworkingUtils.EstimatePingTimeFromLocalHost(ref remote);
                if (estimate < 0)
                {
                    return false;
                }

                rttMs = estimate;
                return true;
            }
            catch (Exception)
            {
                rttMs = -1;
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Callback<SteamRelayNetworkStatus_t> callback = _relayStatusCallback;
            _relayStatusCallback = null;
            if (callback != null)
            {
                callback.Dispose();
            }
        }

        private void OnRelayNetworkStatus(SteamRelayNetworkStatus_t status)
        {
            if (_disposed)
            {
                return;
            }

            bool ready = status.m_eAvail == ESteamNetworkingAvailability.k_ESteamNetworkingAvailability_Current;
            PublishReadinessTransition(ready);
        }

        private void PublishReadinessTransition(bool ready)
        {
            if (_hasReportedReadiness && _lastReady == ready)
            {
                return;
            }

            _hasReportedReadiness = true;
            _lastReady = ready;
            Action<bool> handler = RelayNetworkReadinessChanged;
            if (handler != null)
            {
                handler(ready);
            }
        }
    }

    /// <summary>
    /// Steam SDR ping-location latency estimator implementing <see cref="IRoomLatencyEstimator"/>:
    /// - Multi-sample median filtering,
    /// - Configurable correction factor defaulting to <c>1.0f</c> (no silent 0.5x halving),
    /// - Self-hosted room short-circuit to <c>0ms</c> (<see cref="LatencyQualityBand.Local"/>),
    /// - Automatic cache invalidation and <see cref="RelayNetworkReady"/> signal when relay transitions to Current.
    /// </summary>
    public sealed class SteamPingLocationEstimator : IRoomLatencyEstimator, IDisposable
    {
        public const float DefaultCorrectionFactor = 1.0f;
        public const int DefaultSampleCount = 3;
        public const string SteamProviderId = "steam";

        private readonly object _gate = new object();
        private readonly ISteamRuntime _runtime;
        private readonly ISteamPingApi _pingApi;
        private readonly Func<RoomId, string> _pingLocationResolver;
        private readonly float _correctionFactor;
        private readonly int _sampleCount;
        private readonly Func<long> _monotonicClockMs;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly Dictionary<RoomId, string> _pingLocations = new Dictionary<RoomId, string>();
        private readonly Dictionary<RoomId, RoomLatencyEstimate> _cache = new Dictionary<RoomId, RoomLatencyEstimate>();

        private bool _relayWasReady;
        private bool _disposed;

        public SteamPingLocationEstimator(
            ISteamRuntime runtime,
            ISteamPingApi pingApi,
            Func<RoomId, string> pingLocationResolver = null,
            float correctionFactor = DefaultCorrectionFactor,
            int sampleCount = DefaultSampleCount,
            Func<long> monotonicClockMsProvider = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _pingApi = pingApi ?? throw new ArgumentNullException(nameof(pingApi));
            if (float.IsNaN(correctionFactor) || float.IsInfinity(correctionFactor) || correctionFactor <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(correctionFactor));
            }

            if (sampleCount < 1 || sampleCount > 15)
            {
                throw new ArgumentOutOfRangeException(nameof(sampleCount));
            }

            _pingLocationResolver = pingLocationResolver;
            _correctionFactor = correctionFactor;
            _sampleCount = sampleCount;
            _monotonicClockMs = monotonicClockMsProvider ?? (() => _stopwatch.ElapsedMilliseconds);
            _relayWasReady = _runtime.IsAvailable && _pingApi.IsRelayNetworkReady();
            _pingApi.RelayNetworkReadinessChanged += OnRelayReadinessChanged;
        }

        public float CorrectionFactor => _correctionFactor;
        public int SampleCount => _sampleCount;

        public event Action RelayNetworkReady;

        public void WarmUp()
        {
            if (_disposed || !_runtime.IsAvailable)
            {
                return;
            }

            _pingApi.InitRelayNetworkAccess();
            CheckRelayTransition();
        }

        public void SetRoomPingLocation(RoomId roomId, string pingLocation)
        {
            if (roomId.IsEmpty)
            {
                return;
            }

            lock (_gate)
            {
                if (SteamRoomMetadata.TrySanitizePingLocation(pingLocation, out string safe))
                {
                    if (_pingLocations.TryGetValue(roomId, out string existing) &&
                        string.Equals(existing, safe, StringComparison.Ordinal))
                    {
                        return;
                    }

                    _pingLocations[roomId] = safe;
                }
                else
                {
                    _pingLocations.Remove(roomId);
                }

                _cache.Remove(roomId);
            }
        }

        public void ClearRoomPingLocation(RoomId roomId)
        {
            lock (_gate)
            {
                _pingLocations.Remove(roomId);
                _cache.Remove(roomId);
            }
        }

        public RoomLatencyEstimate EstimateImmediate(RoomListing room, string remotePingLocationOverride = null)
        {
            if (_disposed || room.RoomId.IsEmpty)
            {
                return RoomLatencyEstimate.Unknown(room.RoomId);
            }

            long nowMs = _monotonicClockMs();
            PlatformUserId localUserId = _runtime.IsAvailable ? _runtime.LocalUser.Id : default(PlatformUserId);
            UserIdentityKey observer = new UserIdentityKey(SteamProviderId, localUserId);
            UserIdentityKey target = new UserIdentityKey(SteamProviderId, room.Host.Id);

            // Short-circuit self-hosted room to 0ms / Local regardless of SDR relay state.
            if (!localUserId.IsEmpty && !room.Host.Id.IsEmpty && localUserId == room.Host.Id)
            {
                RoomLatencyEstimate localEstimate = RoomLatencyEstimate.Create(
                    room.RoomId,
                    observer,
                    target,
                    LatencyRouteKind.Loopback,
                    0,
                    nowMs,
                    LatencyConfidence.Measured);
                lock (_gate)
                {
                    _cache[room.RoomId] = localEstimate;
                }

                return localEstimate;
            }

            if (!_runtime.IsAvailable)
            {
                return RoomLatencyEstimate.Unknown(room.RoomId);
            }

            string rawLocation = remotePingLocationOverride;
            if (string.IsNullOrEmpty(rawLocation))
            {
                lock (_gate)
                {
                    if (_cache.TryGetValue(room.RoomId, out RoomLatencyEstimate cached) && cached.HasValidRtt)
                    {
                        return cached;
                    }

                    _pingLocations.TryGetValue(room.RoomId, out rawLocation);
                }

                if (string.IsNullOrEmpty(rawLocation) && _pingLocationResolver != null)
                {
                    rawLocation = _pingLocationResolver(room.RoomId);
                }
            }

            if (!SteamRoomMetadata.TrySanitizePingLocation(rawLocation, out string sanitizedLocation))
            {
                return RoomLatencyEstimate.Unknown(room.RoomId);
            }

            if (!_pingApi.IsRelayNetworkReady())
            {
                _pingApi.InitRelayNetworkAccess();
                return RoomLatencyEstimate.Unknown(room.RoomId);
            }

            CheckRelayTransition();

            int[] samples = new int[_sampleCount];
            int validSamples = 0;
            for (int i = 0; i < _sampleCount; i++)
            {
                if (_pingApi.TryEstimatePingMs(sanitizedLocation, out int sampleMs) && sampleMs >= 0)
                {
                    samples[validSamples++] = sampleMs;
                }
            }

            if (validSamples == 0)
            {
                return RoomLatencyEstimate.Unknown(room.RoomId);
            }

            Array.Sort(samples, 0, validSamples);
            int medianRaw = ComputeMedian(samples, validSamples);
            int adjusted = (int)Math.Round(medianRaw * (double)_correctionFactor, MidpointRounding.AwayFromZero);
            if (adjusted < 0)
            {
                adjusted = 0;
            }

            RoomLatencyEstimate estimate = RoomLatencyEstimate.Create(
                room.RoomId,
                observer,
                target,
                LatencyRouteKind.Relay,
                adjusted,
                nowMs,
                LatencyConfidence.Estimated);

            lock (_gate)
            {
                _pingLocations[room.RoomId] = sanitizedLocation;
                _cache[room.RoomId] = estimate;
            }

            return estimate;
        }

        public Task<OperationResult<RoomLatencyEstimate>> EstimateRoomLatencyAsync(
            RoomListing room,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<RoomLatencyEstimate>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            if (_disposed)
            {
                return Task.FromResult(OperationResult<RoomLatencyEstimate>.Failure(
                    MultiplayerErrorCode.PlatformUnavailable,
                    "multiplayer.steam.ping_estimator_disposed"));
            }

            RoomLatencyEstimate estimate = EstimateImmediate(room);
            return Task.FromResult(OperationResult<RoomLatencyEstimate>.Success(estimate));
        }

        public void InvalidateEstimates()
        {
            lock (_gate)
            {
                _cache.Clear();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pingApi.RelayNetworkReadinessChanged -= OnRelayReadinessChanged;
            lock (_gate)
            {
                _cache.Clear();
                _pingLocations.Clear();
            }
        }

        private void OnRelayReadinessChanged(bool ready)
        {
            if (_disposed)
            {
                return;
            }

            bool transitionedToReady;
            lock (_gate)
            {
                transitionedToReady = ready && !_relayWasReady;
                _relayWasReady = ready;
                if (ready)
                {
                    _cache.Clear();
                }
            }

            if (transitionedToReady)
            {
                Action handler = RelayNetworkReady;
                if (handler != null)
                {
                    handler();
                }
            }
        }

        private void CheckRelayTransition()
        {
            bool ready = _pingApi.IsRelayNetworkReady();
            bool transitionedToReady;
            lock (_gate)
            {
                transitionedToReady = ready && !_relayWasReady;
                _relayWasReady = ready;
            }

            if (transitionedToReady)
            {
                Action handler = RelayNetworkReady;
                if (handler != null)
                {
                    handler();
                }
            }
        }

        private static int ComputeMedian(int[] sortedSamples, int count)
        {
            int mid = count / 2;
            if ((count & 1) == 1)
            {
                return sortedSamples[mid];
            }

            return (int)Math.Round((sortedSamples[mid - 1] + sortedSamples[mid]) * 0.5d, MidpointRounding.AwayFromZero);
        }
    }
}
#endif
