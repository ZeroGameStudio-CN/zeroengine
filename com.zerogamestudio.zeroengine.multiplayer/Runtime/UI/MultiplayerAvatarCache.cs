#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Multiplayer.UI
{
    public readonly struct AvatarCacheMetrics
    {
        public AvatarCacheMetrics(
            int currentEntries,
            int peakEntries,
            int activeRefCountedEntries,
            int inFlightRequests,
            int evictionCount,
            int botShortCircuitCount,
            int staleDiscardedCount)
        {
            CurrentEntries = currentEntries;
            PeakEntries = peakEntries;
            ActiveRefCountedEntries = activeRefCountedEntries;
            InFlightRequests = inFlightRequests;
            EvictionCount = evictionCount;
            BotShortCircuitCount = botShortCircuitCount;
            StaleDiscardedCount = staleDiscardedCount;
        }

        public int CurrentEntries { get; }
        public int PeakEntries { get; }
        public int ActiveRefCountedEntries { get; }
        public int InFlightRequests { get; }
        public int EvictionCount { get; }
        public int BotShortCircuitCount { get; }
        public int StaleDiscardedCount { get; }
    }

    /// <summary>
    /// Ref-counted lease on an avatar <see cref="Texture2D"/> returned by <see cref="MultiplayerAvatarCache"/>.
    /// Disposing releases the caller's reference so LRU eviction may reclaim owned textures safely.
    /// </summary>
    public sealed class AvatarTextureHandle : IDisposable
    {
        private Action _releaseAction;
        private bool _disposed;

        internal AvatarTextureHandle(
            AvatarCacheKey cacheKey,
            Texture2D texture,
            bool ownsTexture,
            Action releaseAction)
        {
            CacheKey = cacheKey;
            Texture = texture;
            OwnsTexture = ownsTexture;
            _releaseAction = releaseAction;
        }

        public AvatarCacheKey CacheKey { get; }
        public Texture2D Texture { get; }
        public bool OwnsTexture { get; }
        public bool IsDisposed => _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Action release = _releaseAction;
            _releaseAction = null;
            release?.Invoke();
        }
    }

    /// <summary>
    /// Unity-side avatar cache wrapping <see cref="IPlayerAvatarProvider"/> with Bot short-circuiting,
    /// <see cref="AvatarCacheKey"/> (<c>(ProviderId, UserId, Version, Size)</c>) indexing, single-pass
    /// bottom-up Y-flip + non-readable GPU upload, multi-subscriber dedup with per-subscriber cancellation,
    /// main-thread <c>bindingGeneration</c> staleness guard, ref-counted LRU eviction (never destroying
    /// <c>RefCount &gt; 0</c> or borrowed <c>OwnsTexture == false</c> textures), and Domain-Reload reset.
    /// </summary>
    public sealed class MultiplayerAvatarCache : IDisposable
    {
        private sealed class CacheEntry
        {
            public AvatarCacheKey Key;
            public Texture2D Texture;
            public bool OwnsTexture;
            public int RefCount;
            public LinkedListNode<AvatarCacheKey> LruNode;
        }

        private sealed class SubscriberWaiter
        {
            public readonly TaskCompletionSource<AvatarTextureHandle> Completion =
                new TaskCompletionSource<AvatarTextureHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly int ExpectedBindingGeneration;
            public readonly Func<int> CurrentGenerationGetter;
            public CancellationTokenRegistration CancellationRegistration;
            public bool Completed;

            public SubscriberWaiter(int expectedBindingGeneration, Func<int> currentGenerationGetter)
            {
                ExpectedBindingGeneration = expectedBindingGeneration;
                CurrentGenerationGetter = currentGenerationGetter;
            }
        }

        private sealed class InFlightLoad
        {
            public readonly AvatarCacheKey Key;
            public readonly CancellationTokenSource ProviderCts = new CancellationTokenSource();
            public readonly List<SubscriberWaiter> Waiters = new List<SubscriberWaiter>(4);
            public bool Finished;
            private int _ctsDisposed;

            public InFlightLoad(AvatarCacheKey key)
            {
                Key = key;
            }

            public void CancelProviderSafe()
            {
                if (Volatile.Read(ref _ctsDisposed) != 0)
                {
                    return;
                }

                try
                {
                    ProviderCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void DisposeProviderCtsSafe()
            {
                if (Interlocked.Exchange(ref _ctsDisposed, 1) == 0)
                {
                    ProviderCts.Dispose();
                }
            }
        }

        private static readonly List<WeakReference<MultiplayerAvatarCache>> ActiveInstances =
            new List<WeakReference<MultiplayerAvatarCache>>();

        private readonly Dictionary<AvatarCacheKey, CacheEntry> _entries = new Dictionary<AvatarCacheKey, CacheEntry>();
        private readonly LinkedList<AvatarCacheKey> _lruOrder = new LinkedList<AvatarCacheKey>();
        private readonly Dictionary<AvatarCacheKey, InFlightLoad> _inFlight = new Dictionary<AvatarCacheKey, InFlightLoad>();
        private readonly Dictionary<string, Texture2D> _botPresetTextures =
            new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        private IPlayerAvatarProvider _provider;
        private Texture2D _defaultBotTexture;
        private Texture2D _defaultFallbackTexture;
        private int _maxCachedEntries;
        private bool _disposed;

        private int _peakEntries;
        private int _evictionCount;
        private int _botShortCircuitCount;
        private int _staleDiscardedCount;

        public MultiplayerAvatarCache(
            IPlayerAvatarProvider provider = null,
            int maxCachedEntries = 64,
            Texture2D defaultFallbackTexture = null,
            Texture2D defaultBotTexture = null)
        {
            _provider = provider;
            _maxCachedEntries = Math.Max(1, maxCachedEntries);
            _defaultFallbackTexture = defaultFallbackTexture;
            _defaultBotTexture = defaultBotTexture;
            RegisterInstance(this);
        }

        /// <summary>Optional test hook to build Texture2D from <see cref="AvatarImageData"/>.</summary>
        public Func<AvatarImageData, Texture2D> TextureFactory { get; set; }

        /// <summary>Optional test hook observing texture destruction.</summary>
        public Action<Texture2D> DestroyTextureAction { get; set; }

        public int MaxCachedEntries
        {
            get => _maxCachedEntries;
            set
            {
                _maxCachedEntries = Math.Max(1, value);
                TryEvictOverflow();
            }
        }

        public int PeakEntries => _peakEntries;
        public int CurrentEntryCount => _entries.Count;
        public int InFlightCount => _inFlight.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            ResetAllInstancesForDomainReload();
        }

        /// <summary>Clears and disposes owned textures across all tracked caches (invoked on Domain Reload).</summary>
        public static void ResetAllInstancesForDomainReload()
        {
            for (int i = ActiveInstances.Count - 1; i >= 0; i--)
            {
                if (ActiveInstances[i].TryGetTarget(out MultiplayerAvatarCache cache))
                {
                    cache.Clear();
                }
            }

            ActiveInstances.Clear();
        }

        public void SetProvider(IPlayerAvatarProvider provider)
        {
            _provider = provider;
        }

        public void SetDefaultFallbackTexture(Texture2D texture)
        {
            _defaultFallbackTexture = texture;
        }

        public void SetDefaultBotTexture(Texture2D texture)
        {
            _defaultBotTexture = texture;
        }

        public void RegisterBotPresetTexture(string botProfileId, Texture2D texture)
        {
            if (string.IsNullOrWhiteSpace(botProfileId))
            {
                return;
            }

            string key = botProfileId.Trim();
            if (texture == null)
            {
                _botPresetTextures.Remove(key);
            }
            else
            {
                _botPresetTextures[key] = texture;
            }
        }

        public AvatarCacheMetrics GetMetrics()
        {
            int activeRefCounted = 0;
            foreach (CacheEntry entry in _entries.Values)
            {
                if (entry.RefCount > 0)
                {
                    activeRefCounted++;
                }
            }

            return new AvatarCacheMetrics(
                _entries.Count,
                _peakEntries,
                activeRefCounted,
                _inFlight.Count,
                _evictionCount,
                _botShortCircuitCount,
                _staleDiscardedCount);
        }

        /// <summary>
        /// Immediately returns a borrowed (<c>OwnsTexture == false</c>) Bot preset texture without touching
        /// <see cref="IPlayerAvatarProvider"/>.
        /// </summary>
        public AvatarTextureHandle AcquireBotAvatar(string botProfileId)
        {
            _botShortCircuitCount++;
            Texture2D preset = null;
            if (!string.IsNullOrWhiteSpace(botProfileId))
            {
                _botPresetTextures.TryGetValue(botProfileId.Trim(), out preset);
            }

            Texture2D resolved = preset != null
                ? preset
                : (_defaultBotTexture != null ? _defaultBotTexture : _defaultFallbackTexture);
            AvatarCacheKey botKey = new AvatarCacheKey(
                new UserIdentityKey("bot", new PlatformUserId(botProfileId ?? string.Empty)),
                string.Empty,
                AvatarSize.Medium);
            return new AvatarTextureHandle(botKey, resolved, ownsTexture: false, releaseAction: null);
        }

        /// <summary>
        /// Acquires an avatar texture for a <see cref="RoomMember"/>, short-circuiting Bot seats BEFORE
        /// invoking <see cref="IPlayerAvatarProvider"/>.
        /// </summary>
        public Task<AvatarTextureHandle> AcquireForMemberAsync(
            RoomMember member,
            AvatarSize size,
            CancellationToken cancellationToken,
            int expectedBindingGeneration = 0,
            Func<int> currentGenerationGetter = null,
            string version = "")
        {
            if (member.IsBot)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Task.FromCanceled<AvatarTextureHandle>(cancellationToken);
                }

                if (IsStaleGeneration(expectedBindingGeneration, currentGenerationGetter))
                {
                    _staleDiscardedCount++;
                    return Task.FromResult<AvatarTextureHandle>(null);
                }

                return Task.FromResult(AcquireBotAvatar(member.BotProfileId));
            }

            return AcquireAsync(
                member.User.Id,
                size,
                cancellationToken,
                expectedBindingGeneration,
                currentGenerationGetter,
                version);
        }

        /// <summary>
        /// Acquires a ref-counted avatar texture handle for <paramref name="userId"/>.
        /// Concurrent subscribers share one provider request; cancelling one subscriber never cancels another.
        /// Returns <c>null</c> if <paramref name="currentGenerationGetter"/> changed before completion.
        /// </summary>
        public Task<AvatarTextureHandle> AcquireAsync(
            PlatformUserId userId,
            AvatarSize size,
            CancellationToken cancellationToken,
            int expectedBindingGeneration = 0,
            Func<int> currentGenerationGetter = null,
            string version = "")
        {
            if (_disposed)
            {
                return Task.FromResult<AvatarTextureHandle>(null);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<AvatarTextureHandle>(cancellationToken);
            }

            if (IsStaleGeneration(expectedBindingGeneration, currentGenerationGetter))
            {
                _staleDiscardedCount++;
                return Task.FromResult<AvatarTextureHandle>(null);
            }

            IPlayerAvatarProvider provider = _provider;
            if (provider == null || userId.IsEmpty)
            {
                return Task.FromResult(CreateBorrowedFallbackHandle(userId, size, version));
            }

            AvatarCacheKey key = new AvatarCacheKey(
                new UserIdentityKey(provider.ProviderId, userId),
                version,
                size);

            if (_entries.TryGetValue(key, out CacheEntry existing))
            {
                if (existing.Texture != null)
                {
                    TouchLru(existing);
                    return Task.FromResult(RentHandle(existing));
                }

                RemoveEntry(existing, destroyIfOwned: false);
            }

            SubscriberWaiter waiter = new SubscriberWaiter(expectedBindingGeneration, currentGenerationGetter);
            if (!_inFlight.TryGetValue(key, out InFlightLoad load))
            {
                load = new InFlightLoad(key);
                _inFlight[key] = load;
                load.Waiters.Add(waiter);
                RegisterSubscriberCancellation(load, waiter, cancellationToken);
                _ = ExecuteProviderLoadAsync(provider, userId, size, load);
            }
            else
            {
                load.Waiters.Add(waiter);
                RegisterSubscriberCancellation(load, waiter, cancellationToken);
            }

            return waiter.Completion.Task;
        }

        /// <summary>
        /// Explicitly stores a borrowed (non-owned) fallback or external texture in the cache for testing or overrides.
        /// Borrowed entries are NEVER destroyed on LRU eviction or <see cref="Clear"/>.
        /// </summary>
        public void PutBorrowed(AvatarCacheKey key, Texture2D borrowedTexture)
        {
            if (_disposed || borrowedTexture == null)
            {
                return;
            }

            UpsertEntry(key, borrowedTexture, ownsTexture: false);
        }

        public bool TryGetRefCount(AvatarCacheKey key, out int refCount)
        {
            if (_entries.TryGetValue(key, out CacheEntry entry))
            {
                refCount = entry.RefCount;
                return true;
            }

            refCount = 0;
            return false;
        }

        public bool ContainsKey(AvatarCacheKey key)
        {
            return _entries.ContainsKey(key);
        }

        /// <summary>
        /// Cancels all in-flight loads and clears cached entries, destroying ONLY owned (<c>OwnsTexture == true</c>) textures.
        /// </summary>
        public void Clear()
        {
            foreach (InFlightLoad load in _inFlight.Values)
            {
                load.Finished = true;
                load.CancelProviderSafe();

                for (int i = 0; i < load.Waiters.Count; i++)
                {
                    SubscriberWaiter waiter = load.Waiters[i];
                    if (!waiter.Completed)
                    {
                        waiter.Completed = true;
                        waiter.CancellationRegistration.Dispose();
                        waiter.Completion.TrySetResult(null);
                    }
                }

                load.Waiters.Clear();
                load.DisposeProviderCtsSafe();
            }

            _inFlight.Clear();

            List<CacheEntry> snapshot = new List<CacheEntry>(_entries.Values);
            _entries.Clear();
            _lruOrder.Clear();

            for (int i = 0; i < snapshot.Count; i++)
            {
                CacheEntry entry = snapshot[i];
                if (entry.OwnsTexture && entry.Texture != null)
                {
                    InvokeDestroyTexture(entry.Texture);
                }

                entry.Texture = null;
                entry.RefCount = 0;
                entry.LruNode = null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Clear();
        }

        private async Task ExecuteProviderLoadAsync(
            IPlayerAvatarProvider provider,
            PlatformUserId userId,
            AvatarSize size,
            InFlightLoad load)
        {
            OperationResult<AvatarImageData> result;
            try
            {
                try
                {
                    result = await provider.GetAvatarAsync(userId, size, load.ProviderCts.Token);
                }
                catch (OperationCanceledException)
                {
                    CompleteInFlightAsFailed(load, cancelled: true);
                    return;
                }
                catch (Exception)
                {
                    CompleteInFlightAsFailed(load, cancelled: false);
                    return;
                }

                if (_disposed || load.Finished)
                {
                    return;
                }

                load.Finished = true;
                _inFlight.Remove(load.Key);

                if (!result.Succeeded || result.Value == null)
                {
                    DeliverFallbackToWaiters(load, userId, size);
                    return;
                }

                // Check if at least one non-cancelled, non-stale waiter remains before creating GPU texture.
                bool anyLiveWaiter = false;
                for (int i = 0; i < load.Waiters.Count; i++)
                {
                    SubscriberWaiter w = load.Waiters[i];
                    if (!w.Completed && !IsStaleGeneration(w.ExpectedBindingGeneration, w.CurrentGenerationGetter))
                    {
                        anyLiveWaiter = true;
                        break;
                    }
                }

                if (!anyLiveWaiter)
                {
                    for (int i = 0; i < load.Waiters.Count; i++)
                    {
                        SubscriberWaiter w = load.Waiters[i];
                        if (!w.Completed)
                        {
                            w.Completed = true;
                            w.CancellationRegistration.Dispose();
                            _staleDiscardedCount++;
                            w.Completion.TrySetResult(null);
                        }
                    }

                    load.Waiters.Clear();
                    return;
                }

                Texture2D createdTexture = BuildUnityTexture(result.Value);
                if (createdTexture == null)
                {
                    DeliverFallbackToWaiters(load, userId, size);
                    return;
                }

                // Defer eviction until AFTER RentHandle pins RefCount on this brand-new entry so a full cache of
                // pinned entries never self-evicts and destroys createdTexture before delivering to live waiters.
                CacheEntry entry = UpsertEntry(load.Key, createdTexture, ownsTexture: true, allowEviction: false);

                for (int i = 0; i < load.Waiters.Count; i++)
                {
                    SubscriberWaiter waiter = load.Waiters[i];
                    if (waiter.Completed)
                    {
                        continue;
                    }

                    waiter.Completed = true;
                    waiter.CancellationRegistration.Dispose();

                    if (IsStaleGeneration(waiter.ExpectedBindingGeneration, waiter.CurrentGenerationGetter))
                    {
                        _staleDiscardedCount++;
                        waiter.Completion.TrySetResult(null);
                    }
                    else
                    {
                        waiter.Completion.TrySetResult(RentHandle(entry));
                    }
                }

                load.Waiters.Clear();
                TryEvictOverflow();
            }
            finally
            {
                load.DisposeProviderCtsSafe();
            }
        }

        private void RegisterSubscriberCancellation(
            InFlightLoad load,
            SubscriberWaiter waiter,
            CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled)
            {
                return;
            }

            CancellationTokenRegistration reg = cancellationToken.Register(() =>
            {
                if (waiter.Completed)
                {
                    return;
                }

                waiter.Completed = true;
                load.Waiters.Remove(waiter);
                waiter.Completion.TrySetCanceled(cancellationToken);

                // Only cancel the shared provider load when ZERO active subscribers remain.
                if (!load.Finished && load.Waiters.Count == 0)
                {
                    load.Finished = true;
                    _inFlight.Remove(load.Key);
                    load.CancelProviderSafe();
                }
            });

            if (waiter.Completed)
            {
                reg.Dispose();
            }
            else
            {
                waiter.CancellationRegistration = reg;
            }
        }

        private void CompleteInFlightAsFailed(InFlightLoad load, bool cancelled)
        {
            if (load.Finished)
            {
                return;
            }

            load.Finished = true;
            _inFlight.Remove(load.Key);

            for (int i = 0; i < load.Waiters.Count; i++)
            {
                SubscriberWaiter waiter = load.Waiters[i];
                if (waiter.Completed)
                {
                    continue;
                }

                waiter.Completed = true;
                waiter.CancellationRegistration.Dispose();
                if (cancelled)
                {
                    waiter.Completion.TrySetCanceled();
                }
                else
                {
                    waiter.Completion.TrySetResult(CreateBorrowedFallbackHandle(load.Key.Identity.UserId, load.Key.Size, load.Key.Version));
                }
            }

            load.Waiters.Clear();
        }

        private void DeliverFallbackToWaiters(InFlightLoad load, PlatformUserId userId, AvatarSize size)
        {
            for (int i = 0; i < load.Waiters.Count; i++)
            {
                SubscriberWaiter waiter = load.Waiters[i];
                if (waiter.Completed)
                {
                    continue;
                }

                waiter.Completed = true;
                waiter.CancellationRegistration.Dispose();
                if (IsStaleGeneration(waiter.ExpectedBindingGeneration, waiter.CurrentGenerationGetter))
                {
                    _staleDiscardedCount++;
                    waiter.Completion.TrySetResult(null);
                }
                else
                {
                    waiter.Completion.TrySetResult(CreateBorrowedFallbackHandle(userId, size, load.Key.Version));
                }
            }

            load.Waiters.Clear();
        }

        private AvatarTextureHandle CreateBorrowedFallbackHandle(PlatformUserId userId, AvatarSize size, string version)
        {
            AvatarCacheKey key = new AvatarCacheKey(
                new UserIdentityKey("fallback", userId),
                version,
                size);
            return new AvatarTextureHandle(key, _defaultFallbackTexture, ownsTexture: false, releaseAction: null);
        }

        private CacheEntry UpsertEntry(AvatarCacheKey key, Texture2D texture, bool ownsTexture, bool allowEviction = true)
        {
            if (_entries.TryGetValue(key, out CacheEntry existing))
            {
                if (existing.OwnsTexture &&
                    existing.RefCount == 0 &&
                    existing.Texture != null &&
                    !ReferenceEquals(existing.Texture, texture))
                {
                    InvokeDestroyTexture(existing.Texture);
                }

                if (existing.RefCount == 0)
                {
                    existing.Texture = texture;
                    existing.OwnsTexture = ownsTexture;
                }
                else if (ownsTexture && texture != null && !ReferenceEquals(existing.Texture, texture))
                {
                    // Existing entry is actively pinned; do not overwrite/leak the new unreferenced owned texture.
                    InvokeDestroyTexture(texture);
                }

                TouchLru(existing);
                return existing;
            }

            LinkedListNode<AvatarCacheKey> node = _lruOrder.AddFirst(key);
            CacheEntry created = new CacheEntry
            {
                Key = key,
                Texture = texture,
                OwnsTexture = ownsTexture,
                RefCount = 0,
                LruNode = node
            };
            _entries[key] = created;
            if (_entries.Count > _peakEntries)
            {
                _peakEntries = _entries.Count;
            }

            if (allowEviction)
            {
                TryEvictOverflow();
            }

            return created;
        }

        private AvatarTextureHandle RentHandle(CacheEntry entry)
        {
            entry.RefCount++;
            return new AvatarTextureHandle(
                entry.Key,
                entry.Texture,
                entry.OwnsTexture,
                () => ReleaseEntryRef(entry));
        }

        private void ReleaseEntryRef(CacheEntry entry)
        {
            if (entry.RefCount > 0)
            {
                entry.RefCount--;
            }

            if (entry.RefCount == 0 && !_disposed)
            {
                TryEvictOverflow();
            }
        }

        private void TouchLru(CacheEntry entry)
        {
            if (entry.LruNode != null && entry.LruNode.List == _lruOrder)
            {
                _lruOrder.Remove(entry.LruNode);
                _lruOrder.AddFirst(entry.LruNode);
            }
        }

        private void TryEvictOverflow()
        {
            if (_entries.Count <= _maxCachedEntries)
            {
                return;
            }

            LinkedListNode<AvatarCacheKey> cursor = _lruOrder.Last;
            while (_entries.Count > _maxCachedEntries && cursor != null)
            {
                LinkedListNode<AvatarCacheKey> prev = cursor.Previous;
                if (_entries.TryGetValue(cursor.Value, out CacheEntry candidate) && candidate.RefCount == 0)
                {
                    RemoveEntry(candidate, destroyIfOwned: true);
                    _evictionCount++;
                }

                cursor = prev;
            }
        }

        private void RemoveEntry(CacheEntry entry, bool destroyIfOwned)
        {
            _entries.Remove(entry.Key);
            if (entry.LruNode != null && entry.LruNode.List == _lruOrder)
            {
                _lruOrder.Remove(entry.LruNode);
            }

            entry.LruNode = null;
            if (destroyIfOwned && entry.OwnsTexture && entry.Texture != null)
            {
                InvokeDestroyTexture(entry.Texture);
            }

            entry.Texture = null;
        }

        private Texture2D BuildUnityTexture(AvatarImageData imageData)
        {
            Func<AvatarImageData, Texture2D> customFactory = TextureFactory;
            if (customFactory != null)
            {
                return customFactory(imageData);
            }

            byte[] bottomUpBytes = imageData.CopyRgbaBytes(normalizeBottomUp: true);
            Texture2D tex = new Texture2D(imageData.Width, imageData.Height, TextureFormat.RGBA32, mipChain: false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.LoadRawTextureData(bottomUpBytes);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private void InvokeDestroyTexture(Texture2D texture)
        {
            if (texture == null)
            {
                return;
            }

            Action<Texture2D> custom = DestroyTextureAction;
            if (custom != null)
            {
                custom(texture);
            }
            else if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(texture);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static bool IsStaleGeneration(int expectedGeneration, Func<int> currentGenerationGetter)
        {
            return currentGenerationGetter != null && currentGenerationGetter() != expectedGeneration;
        }

        private static void RegisterInstance(MultiplayerAvatarCache instance)
        {
            for (int i = ActiveInstances.Count - 1; i >= 0; i--)
            {
                if (!ActiveInstances[i].TryGetTarget(out _))
                {
                    ActiveInstances.RemoveAt(i);
                }
            }

            ActiveInstances.Add(new WeakReference<MultiplayerAvatarCache>(instance));
        }
    }
}
#endif
