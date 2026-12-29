#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    /// <summary>
    /// Opt-in Steam avatar API sharing the single <see cref="SteamRuntimeOwner"/>.
    /// Implements <c>Large -&gt; Medium -&gt; Small</c> fallback and event-driven <c>AvatarImageLoaded_t</c> delivery.
    /// </summary>
    public interface ISteamAvatarApi : IDisposable
    {
        event Action<ulong, int, int, int> AvatarImageLoaded;

        bool TryGetAvatarRgba(ulong steamId, AvatarSize size, out int w, out int h, out byte[] rgba);
        bool TryReadAvatarHandleRgba(int imageHandle, out int w, out int h, out byte[] rgba);
        bool IsAvatarPending(ulong steamId, AvatarSize size);
    }

    public sealed class SteamworksAvatarApi : ISteamAvatarApi
    {
        private readonly ISteamRuntime _runtime;
        private readonly HashSet<(ulong SteamId, AvatarSize Size)> _pendingKeys =
            new HashSet<(ulong, AvatarSize)>();
        private readonly object _gate = new object();
        private Callback<AvatarImageLoaded_t> _avatarLoadedCallback;
        private bool _disposed;

        public SteamworksAvatarApi(ISteamRuntime runtime)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _avatarLoadedCallback = Callback<AvatarImageLoaded_t>.Create(OnAvatarImageLoaded);
        }

        public event Action<ulong, int, int, int> AvatarImageLoaded;

        public bool IsAvatarPending(ulong steamId, AvatarSize size)
        {
            lock (_gate)
            {
                return _pendingKeys.Contains((steamId, size));
            }
        }

        public bool TryGetAvatarRgba(ulong steamId, AvatarSize size, out int w, out int h, out byte[] rgba)
        {
            w = 0;
            h = 0;
            rgba = null;
            if (_disposed || !_runtime.IsAvailable || steamId == 0)
            {
                return false;
            }

            CSteamID id = new CSteamID(steamId);
            if (!id.IsValid())
            {
                return false;
            }

            AvatarSize[] chain = GetFallbackChain(size);
            for (int i = 0; i < chain.Length; i++)
            {
                AvatarSize currentSize = chain[i];
                int handle = GetHandleForSize(id, currentSize);
                if (handle == -1)
                {
                    if (i == 0)
                    {
                        lock (_gate)
                        {
                            _pendingKeys.Add((steamId, size));
                        }

                        // Requested size is currently downloading; wait for AvatarImageLoaded_t rather than
                        // settling prematurely for a lower-resolution handle.
                        return false;
                    }

                    continue;
                }

                if (handle > 0 && TryReadAvatarHandleRgba(handle, out w, out h, out rgba))
                {
                    lock (_gate)
                    {
                        _pendingKeys.Remove((steamId, size));
                    }

                    return true;
                }
            }

            lock (_gate)
            {
                _pendingKeys.Remove((steamId, size));
            }

            return false;
        }

        public bool TryReadAvatarHandleRgba(int imageHandle, out int w, out int h, out byte[] rgba)
        {
            w = 0;
            h = 0;
            rgba = null;
            if (_disposed || !_runtime.IsAvailable || imageHandle <= 0)
            {
                return false;
            }

            try
            {
                if (!SteamUtils.GetImageSize(imageHandle, out uint rawW, out uint rawH) ||
                    rawW == 0 || rawH == 0 ||
                    rawW > AvatarImageData.MaxDimension || rawH > AvatarImageData.MaxDimension)
                {
                    return false;
                }

                int width = (int)rawW;
                int height = (int)rawH;
                if (!AvatarImageData.TryComputeRgbaByteCount(width, height, out int byteCount))
                {
                    return false;
                }

                byte[] buffer = new byte[byteCount];
                if (!SteamUtils.GetImageRGBA(imageHandle, buffer, byteCount))
                {
                    return false;
                }

                w = width;
                h = height;
                rgba = buffer;
                return true;
            }
            catch (Exception)
            {
                w = 0;
                h = 0;
                rgba = null;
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
            Callback<AvatarImageLoaded_t> callback = _avatarLoadedCallback;
            _avatarLoadedCallback = null;
            if (callback != null)
            {
                callback.Dispose();
            }

            lock (_gate)
            {
                _pendingKeys.Clear();
            }
        }

        private void OnAvatarImageLoaded(AvatarImageLoaded_t callback)
        {
            if (_disposed || !callback.m_steamID.IsValid())
            {
                return;
            }

            ulong steamId = callback.m_steamID.m_SteamID;
            lock (_gate)
            {
                int dim = callback.m_iWide >= callback.m_iTall ? callback.m_iWide : callback.m_iTall;
                if (dim >= 32)
                {
                    _pendingKeys.Remove((steamId, ResolveSizeBucket(callback.m_iWide, callback.m_iTall)));
                }
                else
                {
                    _pendingKeys.Remove((steamId, AvatarSize.Large));
                    _pendingKeys.Remove((steamId, AvatarSize.Medium));
                    _pendingKeys.Remove((steamId, AvatarSize.Small));
                }
            }

            Action<ulong, int, int, int> handler = AvatarImageLoaded;
            if (handler != null)
            {
                handler(steamId, callback.m_iImage, callback.m_iWide, callback.m_iTall);
            }
        }

        internal static AvatarSize ResolveSizeBucket(int width, int height)
        {
            int dim = width >= height ? width : height;
            if (dim <= 32)
            {
                return AvatarSize.Small;
            }

            if (dim <= 64)
            {
                return AvatarSize.Medium;
            }

            return AvatarSize.Large;
        }

        private static int GetHandleForSize(CSteamID id, AvatarSize size)
        {
            try
            {
                switch (size)
                {
                    case AvatarSize.Large:
                        return SteamFriends.GetLargeFriendAvatar(id);
                    case AvatarSize.Medium:
                        return SteamFriends.GetMediumFriendAvatar(id);
                    default:
                        return SteamFriends.GetSmallFriendAvatar(id);
                }
            }
            catch (Exception)
            {
                return 0;
            }
        }

        internal static AvatarSize[] GetFallbackChain(AvatarSize size)
        {
            switch (size)
            {
                case AvatarSize.Large:
                    return new[] { AvatarSize.Large, AvatarSize.Medium, AvatarSize.Small };
                case AvatarSize.Medium:
                    return new[] { AvatarSize.Medium, AvatarSize.Small };
                default:
                    return new[] { AvatarSize.Small };
            }
        }
    }

    /// <summary>
    /// Event-driven <see cref="IPlayerAvatarProvider"/> backed by <see cref="ISteamAvatarApi"/>.
    /// Deduplicates concurrent pending loads per <c>(steamId, size)</c>, isolates per-request cancellation,
    /// enforces a bounded wait timeout without polling, applies <c>Large -&gt; Medium -&gt; Small</c> fallback,
    /// and emits immutable <see cref="AvatarImageData"/> with <c>TopDownRowOrder = true</c>.
    /// </summary>
    public sealed class SteamAvatarProvider : IPlayerAvatarProvider, IDisposable
    {
        public static readonly TimeSpan DefaultLoadTimeout = TimeSpan.FromSeconds(5);

        private readonly object _gate = new object();
        private readonly ISteamRuntime _runtime;
        private readonly ISteamAvatarApi _avatarApi;
        private readonly IOperationTimer _operationTimer;
        private readonly TimeSpan _loadTimeout;
        private readonly Dictionary<(ulong SteamId, AvatarSize Size), PendingAvatarRequest> _pending =
            new Dictionary<(ulong, AvatarSize), PendingAvatarRequest>();
        private bool _disposed;

        public SteamAvatarProvider(
            ISteamRuntime runtime,
            ISteamAvatarApi avatarApi,
            IOperationTimer operationTimer = null,
            TimeSpan? loadTimeout = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _avatarApi = avatarApi ?? throw new ArgumentNullException(nameof(avatarApi));
            _operationTimer = operationTimer ?? new SteamOperationTimer();
            _loadTimeout = loadTimeout ?? DefaultLoadTimeout;
            if (_loadTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(loadTimeout));
            }

            _avatarApi.AvatarImageLoaded += OnAvatarImageLoaded;
        }

        public string ProviderId => "steam";

        public int ActivePendingCount
        {
            get
            {
                lock (_gate)
                {
                    return _pending.Count;
                }
            }
        }

        public Task<OperationResult<AvatarImageData>> GetAvatarAsync(
            PlatformUserId userId,
            AvatarSize size,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<AvatarImageData>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            if (_disposed || !_runtime.IsAvailable)
            {
                return Task.FromResult(OperationResult<AvatarImageData>.Failure(
                    MultiplayerErrorCode.PlatformUnavailable,
                    string.IsNullOrWhiteSpace(_runtime.UnavailableReasonKey)
                        ? "multiplayer.steam.offline"
                        : _runtime.UnavailableReasonKey));
            }

            if (userId.IsEmpty ||
                !ulong.TryParse(userId.Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId) ||
                steamId == 0)
            {
                return Task.FromResult(OperationResult<AvatarImageData>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.steam.avatar_user_id_invalid",
                    userId.Value ?? string.Empty));
            }

            if (TryBuildImmediateWithFallback(steamId, size, out AvatarImageData immediate, out bool pendingRequested))
            {
                return Task.FromResult(OperationResult<AvatarImageData>.Success(immediate));
            }

            if (!pendingRequested)
            {
                return Task.FromResult(OperationResult<AvatarImageData>.Failure(
                    MultiplayerErrorCode.PlatformUnavailable,
                    "multiplayer.steam.avatar_unavailable"));
            }

            (ulong SteamId, AvatarSize Size) key = (steamId, size);
            PendingAvatarRequest sharedRequest;
            bool createdNew = false;
            SubscriberWaiter subscriber = new SubscriberWaiter();

            lock (_gate)
            {
                if (_disposed)
                {
                    return Task.FromResult(OperationResult<AvatarImageData>.Failure(
                        MultiplayerErrorCode.PlatformUnavailable,
                        "multiplayer.steam.offline"));
                }

                if (!_pending.TryGetValue(key, out sharedRequest))
                {
                    sharedRequest = new PendingAvatarRequest(key);
                    _pending.Add(key, sharedRequest);
                    createdNew = true;
                }

                sharedRequest.Subscribers.Add(subscriber);
            }

            if (cancellationToken.CanBeCanceled)
            {
                CancellationTokenRegistration registration =
                    cancellationToken.Register(() => CancelSubscriber(sharedRequest, subscriber));
                bool alreadyCompleted;
                lock (_gate)
                {
                    alreadyCompleted = subscriber.Completed;
                    if (!alreadyCompleted)
                    {
                        subscriber.Registration = registration;
                    }
                }

                if (alreadyCompleted)
                {
                    registration.Dispose();
                }
            }

            if (createdNew)
            {
                _ = WaitForTimeoutAsync(sharedRequest);
            }

            return subscriber.Completion.Task;
        }

        public void Dispose()
        {
            List<PendingAvatarRequest> toCancel;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                toCancel = new List<PendingAvatarRequest>(_pending.Values);
                _pending.Clear();
            }

            _avatarApi.AvatarImageLoaded -= OnAvatarImageLoaded;
            OperationResult<AvatarImageData> cancelled = OperationResult<AvatarImageData>.Failure(
                MultiplayerErrorCode.Cancelled,
                "multiplayer.error.cancelled");
            for (int i = 0; i < toCancel.Count; i++)
            {
                FinishRequest(toCancel[i], cancelled);
            }
        }

        private bool TryBuildImmediateWithFallback(
            ulong steamId,
            AvatarSize requestedSize,
            out AvatarImageData imageData,
            out bool pendingRequested)
        {
            imageData = null;
            pendingRequested = false;

            if (_avatarApi.TryGetAvatarRgba(steamId, requestedSize, out int w, out int h, out byte[] rgba) &&
                AvatarImageData.TryCreate(w, h, rgba, true, out imageData, out _, BuildVersion(w, h)))
            {
                return true;
            }

            if (_avatarApi.IsAvatarPending(steamId, requestedSize))
            {
                pendingRequested = true;
                return false;
            }

            AvatarSize[] chain = SteamworksAvatarApi.GetFallbackChain(requestedSize);
            for (int i = 1; i < chain.Length; i++)
            {
                AvatarSize fallbackSize = chain[i];
                if (_avatarApi.TryGetAvatarRgba(steamId, fallbackSize, out int fw, out int fh, out byte[] frgba) &&
                    AvatarImageData.TryCreate(fw, fh, frgba, true, out imageData, out _, BuildVersion(fw, fh)))
                {
                    return true;
                }
            }

            return false;
        }

        private void OnAvatarImageLoaded(ulong steamId, int imageHandle, int width, int height)
        {
            List<PendingAvatarRequest> matching = null;
            lock (_gate)
            {
                if (_disposed || _pending.Count == 0)
                {
                    return;
                }

                int pendingForUser = 0;
                foreach (KeyValuePair<(ulong SteamId, AvatarSize Size), PendingAvatarRequest> pair in _pending)
                {
                    if (pair.Key.SteamId == steamId)
                    {
                        pendingForUser++;
                    }
                }

                if (pendingForUser == 0)
                {
                    return;
                }

                int dim = width >= height ? width : height;
                bool filterByBucket = pendingForUser > 1 && dim >= 32;
                AvatarSize bucket = SteamworksAvatarApi.ResolveSizeBucket(width, height);

                foreach (KeyValuePair<(ulong SteamId, AvatarSize Size), PendingAvatarRequest> pair in _pending)
                {
                    if (pair.Key.SteamId != steamId)
                    {
                        continue;
                    }

                    if (filterByBucket && pair.Key.Size != bucket)
                    {
                        continue;
                    }

                    if (matching == null)
                    {
                        matching = new List<PendingAvatarRequest>();
                    }

                    matching.Add(pair.Value);
                }
            }

            if (matching == null)
            {
                return;
            }

            for (int i = 0; i < matching.Count; i++)
            {
                PendingAvatarRequest request = matching[i];
                OperationResult<AvatarImageData> outcome = ResolveLoadedAvatar(request.Key.SteamId, request.Key.Size, imageHandle);
                CompleteAndRemove(request, outcome);
            }
        }

        private OperationResult<AvatarImageData> ResolveLoadedAvatar(ulong steamId, AvatarSize size, int imageHandle)
        {
            if (imageHandle > 0 &&
                _avatarApi.TryReadAvatarHandleRgba(imageHandle, out int hw, out int hh, out byte[] hrgba) &&
                AvatarImageData.TryCreate(hw, hh, hrgba, true, out AvatarImageData handleData, out _, BuildVersion(hw, hh)))
            {
                return OperationResult<AvatarImageData>.Success(handleData);
            }

            if (TryBuildImmediateWithFallback(steamId, size, out AvatarImageData fallbackData, out _))
            {
                return OperationResult<AvatarImageData>.Success(fallbackData);
            }

            return OperationResult<AvatarImageData>.Failure(
                MultiplayerErrorCode.PlatformUnavailable,
                "multiplayer.steam.avatar_read_failed");
        }

        private async Task WaitForTimeoutAsync(PendingAvatarRequest request)
        {
            try
            {
                await _operationTimer.WaitAsync(_loadTimeout, request.TimeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // Treat timer exception as timeout expiry.
            }

            bool stillActive;
            lock (_gate)
            {
                stillActive = !_disposed &&
                              _pending.TryGetValue(request.Key, out PendingAvatarRequest current) &&
                              ReferenceEquals(current, request);
            }

            if (!stillActive)
            {
                return;
            }

            // Before failing with Timeout, attempt smaller fallback sizes once.
            AvatarSize[] chain = SteamworksAvatarApi.GetFallbackChain(request.Key.Size);
            for (int i = 1; i < chain.Length; i++)
            {
                if (_avatarApi.TryGetAvatarRgba(request.Key.SteamId, chain[i], out int fw, out int fh, out byte[] frgba) &&
                    AvatarImageData.TryCreate(fw, fh, frgba, true, out AvatarImageData fallbackData, out _, BuildVersion(fw, fh)))
                {
                    CompleteAndRemove(request, OperationResult<AvatarImageData>.Success(fallbackData));
                    return;
                }
            }

            CompleteAndRemove(
                request,
                OperationResult<AvatarImageData>.Failure(
                    MultiplayerErrorCode.Timeout,
                    "multiplayer.steam.avatar_timeout"));
        }

        private void CancelSubscriber(PendingAvatarRequest request, SubscriberWaiter subscriber)
        {
            bool removeRequest = false;
            CancellationTokenRegistration registration = default;
            lock (_gate)
            {
                if (subscriber.Completed)
                {
                    return;
                }

                subscriber.Completed = true;
                registration = subscriber.Registration;
                subscriber.Registration = default;
                request.Subscribers.Remove(subscriber);
                if (request.Subscribers.Count == 0 &&
                    _pending.TryGetValue(request.Key, out PendingAvatarRequest current) &&
                    ReferenceEquals(current, request))
                {
                    _pending.Remove(request.Key);
                    removeRequest = true;
                }
            }

            registration.Dispose();
            subscriber.Completion.TrySetResult(OperationResult<AvatarImageData>.Failure(
                MultiplayerErrorCode.Cancelled,
                "multiplayer.error.cancelled"));

            if (removeRequest)
            {
                request.DisposeTimeout();
            }
        }

        private void CompleteAndRemove(PendingAvatarRequest request, OperationResult<AvatarImageData> result)
        {
            bool removed;
            lock (_gate)
            {
                removed = _pending.TryGetValue(request.Key, out PendingAvatarRequest current) &&
                          ReferenceEquals(current, request);
                if (removed)
                {
                    _pending.Remove(request.Key);
                }
            }

            if (removed)
            {
                FinishRequest(request, result);
            }
        }

        private void FinishRequest(PendingAvatarRequest request, OperationResult<AvatarImageData> result)
        {
            List<(SubscriberWaiter Waiter, CancellationTokenRegistration Registration)> subscribers;
            lock (_gate)
            {
                subscribers = new List<(SubscriberWaiter, CancellationTokenRegistration)>(request.Subscribers.Count);
                for (int i = 0; i < request.Subscribers.Count; i++)
                {
                    SubscriberWaiter waiter = request.Subscribers[i];
                    if (waiter.Completed)
                    {
                        continue;
                    }

                    waiter.Completed = true;
                    CancellationTokenRegistration reg = waiter.Registration;
                    waiter.Registration = default;
                    subscribers.Add((waiter, reg));
                }

                request.Subscribers.Clear();
            }

            request.DisposeTimeout();
            for (int i = 0; i < subscribers.Count; i++)
            {
                subscribers[i].Registration.Dispose();
                subscribers[i].Waiter.Completion.TrySetResult(result);
            }
        }

        private static string BuildVersion(int width, int height)
        {
            return width.ToString(CultureInfo.InvariantCulture) + "x" + height.ToString(CultureInfo.InvariantCulture);
        }

        private sealed class SubscriberWaiter
        {
            public TaskCompletionSource<OperationResult<AvatarImageData>> Completion { get; } =
                new TaskCompletionSource<OperationResult<AvatarImageData>>(TaskCreationOptions.RunContinuationsAsynchronously);
            public CancellationTokenRegistration Registration;
            public bool Completed;
        }

        private sealed class PendingAvatarRequest
        {
            private int _timeoutDisposed;

            public PendingAvatarRequest((ulong SteamId, AvatarSize Size) key)
            {
                Key = key;
                TimeoutCts = new CancellationTokenSource();
                Subscribers = new List<SubscriberWaiter>(2);
            }

            public (ulong SteamId, AvatarSize Size) Key { get; }
            public CancellationTokenSource TimeoutCts { get; }
            public List<SubscriberWaiter> Subscribers { get; }

            public void DisposeTimeout()
            {
                if (Interlocked.Exchange(ref _timeoutDisposed, 1) == 0)
                {
                    try
                    {
                        TimeoutCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }

                    TimeoutCts.Dispose();
                }
            }
        }
    }
}
#endif
