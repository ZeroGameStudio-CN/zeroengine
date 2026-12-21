using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presentation
{
    public readonly struct WorldPresentationPredictionKey : IEquatable<WorldPresentationPredictionKey>
    {
        public WorldPresentationPredictionKey(
            uint epoch,
            int actorId,
            uint inputSequence,
            byte slot,
            ushort cue,
            string recipeId)
        {
            Epoch = epoch;
            ActorId = actorId;
            InputSequence = inputSequence;
            Slot = slot;
            Cue = cue;
            RecipeId = recipeId ?? string.Empty;
        }

        public uint Epoch { get; }
        public int ActorId { get; }
        public uint InputSequence { get; }
        public byte Slot { get; }
        public ushort Cue { get; }
        public string RecipeId { get; }

        public bool IsValid =>
            Epoch != 0u &&
            ActorId >= 0 &&
            InputSequence != 0u &&
            Cue != 0 &&
            !string.IsNullOrEmpty(RecipeId);

        public bool Equals(WorldPresentationPredictionKey other) =>
            Epoch == other.Epoch &&
            ActorId == other.ActorId &&
            InputSequence == other.InputSequence &&
            Slot == other.Slot &&
            Cue == other.Cue &&
            string.Equals(RecipeId, other.RecipeId, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is WorldPresentationPredictionKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Epoch;
                hash = (hash * 397) ^ ActorId;
                hash = (hash * 397) ^ (int)InputSequence;
                hash = (hash * 397) ^ Slot;
                hash = (hash * 397) ^ Cue;
                hash = (hash * 397) ^ (RecipeId != null ? StringComparer.Ordinal.GetHashCode(RecipeId) : 0);
                return hash;
            }
        }

        public static bool operator ==(WorldPresentationPredictionKey left, WorldPresentationPredictionKey right) => left.Equals(right);
        public static bool operator !=(WorldPresentationPredictionKey left, WorldPresentationPredictionKey right) => !left.Equals(right);
    }

    public enum WorldPresentationPredictionResolution : byte
    {
        /// <summary>No local prediction existed; play the authoritative presentation normally.</summary>
        PlayFresh = 0,
        /// <summary>An unconfirmed local prediction matched; adopt its local view ID without double-playing.</summary>
        AdoptLocal = 1,
        /// <summary>A local prediction already played and finished before authority arrived; do not replay the same occurrence.</summary>
        AlreadyCompletedLocally = 2
    }

    /// <summary>
    /// Tracks reversible client-side presentation predictions so the first authoritative confirmation
    /// adopts or reconciles the local effect without swallowing a second distinct authoritative occurrence
    /// that legitimately shares the same input and recipe.
    /// </summary>
    public sealed class WorldPresentationPredictionTracker
    {
        private sealed class Entry
        {
            public uint LocalViewId;
            public float BornAtSeconds;
            public bool Confirmed;
        }

        private readonly int _capacity;
        private readonly Dictionary<WorldPresentationPredictionKey, Entry> _entries =
            new Dictionary<WorldPresentationPredictionKey, Entry>();
        private readonly Queue<WorldPresentationPredictionKey> _order =
            new Queue<WorldPresentationPredictionKey>();

        public WorldPresentationPredictionTracker(int capacity = 128)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _capacity = capacity;
        }

        public int Count => _entries.Count;

        public bool TryBegin(
            WorldPresentationPredictionKey key,
            uint localViewId,
            float nowSeconds,
            Action<uint> onEvictView = null)
        {
            if (!key.IsValid || localViewId == 0u)
            {
                return false;
            }

            if (_entries.ContainsKey(key))
            {
                return false;
            }

            Remember(key, new Entry { LocalViewId = localViewId, BornAtSeconds = nowSeconds, Confirmed = false }, onEvictView);
            return true;
        }

        public WorldPresentationPredictionResolution ResolveAuthority(
            WorldPresentationPredictionKey key,
            float nowSeconds,
            out uint adoptedLocalViewId,
            Action<uint> onEvictView = null)
        {
            adoptedLocalViewId = 0u;
            if (!key.IsValid)
            {
                return WorldPresentationPredictionResolution.PlayFresh;
            }

            if (_entries.TryGetValue(key, out Entry existing))
            {
                if (existing.Confirmed)
                {
                    // A consumed prediction receipt must never swallow a distinct authoritative occurrence
                    // (wire EventId / ReplicatedLeaseLedger owns network retransmission deduplication).
                    return WorldPresentationPredictionResolution.PlayFresh;
                }

                existing.Confirmed = true;
                uint viewId = existing.LocalViewId;
                existing.LocalViewId = 0u;
                if (viewId != 0u)
                {
                    adoptedLocalViewId = viewId;
                    return WorldPresentationPredictionResolution.AdoptLocal;
                }

                return WorldPresentationPredictionResolution.AlreadyCompletedLocally;
            }

            Remember(key, new Entry { LocalViewId = 0u, BornAtSeconds = nowSeconds, Confirmed = true }, onEvictView);
            return WorldPresentationPredictionResolution.PlayFresh;
        }

        public void ConfirmTerminal(WorldPresentationPredictionKey key, float nowSeconds, Action<uint> onCancelView = null)
        {
            if (!key.IsValid)
            {
                return;
            }

            if (_entries.TryGetValue(key, out Entry existing))
            {
                uint viewId = existing.LocalViewId;
                existing.LocalViewId = 0u;
                existing.Confirmed = true;
                if (viewId != 0u)
                {
                    onCancelView?.Invoke(viewId);
                }
                return;
            }

            Remember(key, new Entry { LocalViewId = 0u, BornAtSeconds = nowSeconds, Confirmed = true }, onCancelView);
        }

        public int CancelForInput(int actorId, uint inputSequence, byte slot, Action<uint> onCancelView = null)
        {
            int cancelled = 0;
            foreach (KeyValuePair<WorldPresentationPredictionKey, Entry> pair in _entries)
            {
                if (pair.Key.ActorId == actorId &&
                    pair.Key.InputSequence == inputSequence &&
                    pair.Key.Slot == slot &&
                    !pair.Value.Confirmed &&
                    pair.Value.LocalViewId != 0u)
                {
                    uint viewId = pair.Value.LocalViewId;
                    pair.Value.LocalViewId = 0u;
                    onCancelView?.Invoke(viewId);
                    cancelled++;
                }
            }

            return cancelled;
        }

        public int Prune(
            float nowSeconds,
            float maxUnconfirmedAgeSeconds,
            float maxReceiptAgeSeconds,
            Func<uint, bool> isViewAlive,
            Action<uint> onExpireView = null)
        {
            int expired = 0;
            foreach (Entry entry in _entries.Values)
            {
                if (entry.LocalViewId != 0u &&
                    ((isViewAlive != null && !isViewAlive(entry.LocalViewId)) ||
                     nowSeconds - entry.BornAtSeconds > maxUnconfirmedAgeSeconds))
                {
                    uint viewId = entry.LocalViewId;
                    entry.LocalViewId = 0u;
                    onExpireView?.Invoke(viewId);
                    expired++;
                }
            }

            while (_order.Count > 0 &&
                   _entries.TryGetValue(_order.Peek(), out Entry oldest) &&
                   nowSeconds - oldest.BornAtSeconds > maxReceiptAgeSeconds)
            {
                WorldPresentationPredictionKey key = _order.Dequeue();
                if (_entries.Remove(key, out Entry removed) && removed.LocalViewId != 0u)
                {
                    onExpireView?.Invoke(removed.LocalViewId);
                    expired++;
                }
            }

            return expired;
        }

        public void Clear(Action<uint> onCancelView = null)
        {
            if (onCancelView != null)
            {
                foreach (Entry entry in _entries.Values)
                {
                    if (entry.LocalViewId != 0u)
                    {
                        onCancelView(entry.LocalViewId);
                    }
                }
            }

            _entries.Clear();
            _order.Clear();
        }

        private void Remember(WorldPresentationPredictionKey key, Entry entry, Action<uint> onEvictView)
        {
            while (_order.Count >= _capacity)
            {
                WorldPresentationPredictionKey oldest = _order.Dequeue();
                if (_entries.Remove(oldest, out Entry previous) && previous.LocalViewId != 0u)
                {
                    onEvictView?.Invoke(previous.LocalViewId);
                }
            }

            _entries[key] = entry;
            _order.Enqueue(key);
        }
    }
}
