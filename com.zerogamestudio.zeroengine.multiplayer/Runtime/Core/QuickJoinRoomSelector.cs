using System;
using System.Collections.Generic;
using System.Threading;

namespace ZeroEngine.Multiplayer
{
    public readonly struct QuickJoinSelectionOptions
    {
        public QuickJoinSelectionOptions(
            bool allowLockedRooms = false,
            int minimumOpenSlots = 1,
            int maxAcceptableRttMs = 0,
            bool preferMoreOpenSlots = true)
        {
            AllowLockedRooms = allowLockedRooms;
            MinimumOpenSlots = minimumOpenSlots < 1 ? 1 : minimumOpenSlots;
            MaxAcceptableRttMs = maxAcceptableRttMs < 0 ? 0 : maxAcceptableRttMs;
            PreferMoreOpenSlots = preferMoreOpenSlots;
        }

        public bool AllowLockedRooms { get; }
        public int MinimumOpenSlots { get; }
        public int MaxAcceptableRttMs { get; }
        public bool PreferMoreOpenSlots { get; }

        public static QuickJoinSelectionOptions Default => new QuickJoinSelectionOptions(false, 1, 0, true);
    }

    /// <summary>
    /// Deterministic quick-join selector ranking rooms by:
    /// 1) valid known RTT ascending (Unknown ranked last),
    /// 2) open slots (configurable direction, default more open slots first to reduce RoomFull races),
    /// 3) stable ordinal RoomId tie-breaker.
    /// </summary>
    public static class QuickJoinRoomSelector
    {
        public static RoomListing? SelectBest(
            IReadOnlyList<RoomListing> listings,
            QuickJoinSelectionOptions? options = null)
        {
            IReadOnlyList<RoomListing> sorted = SortCandidates(listings, options);
            return sorted.Count > 0 ? sorted[0] : (RoomListing?)null;
        }

        public static IReadOnlyList<RoomListing> SortCandidates(
            IReadOnlyList<RoomListing> listings,
            QuickJoinSelectionOptions? options = null)
        {
            if (listings == null || listings.Count == 0)
            {
                return Array.Empty<RoomListing>();
            }

            QuickJoinSelectionOptions resolved = options ?? QuickJoinSelectionOptions.Default;
            int minSlots = resolved.MinimumOpenSlots < 1 ? 1 : resolved.MinimumOpenSlots;
            var candidates = new List<RoomListing>(listings.Count);
            for (int i = 0; i < listings.Count; i++)
            {
                RoomListing listing = listings[i];
                if (listing.RoomId.IsEmpty || listing.MaxMembers <= 0)
                {
                    continue;
                }

                if (listing.OpenSlots < minSlots)
                {
                    continue;
                }

                if (listing.IsLocked && !resolved.AllowLockedRooms)
                {
                    continue;
                }

                if (resolved.MaxAcceptableRttMs > 0 &&
                    listing.Latency.HasValidRtt &&
                    listing.Latency.RttMs.Value > resolved.MaxAcceptableRttMs)
                {
                    continue;
                }

                candidates.Add(listing);
            }

            if (candidates.Count <= 1)
            {
                return candidates.AsReadOnly();
            }

            candidates.Sort((left, right) => Compare(left, right, resolved.PreferMoreOpenSlots));
            return candidates.AsReadOnly();
        }

        private static int Compare(RoomListing left, RoomListing right, bool preferMoreOpenSlots)
        {
            bool leftKnown = left.Latency.HasValidRtt;
            bool rightKnown = right.Latency.HasValidRtt;
            if (leftKnown != rightKnown)
            {
                return leftKnown ? -1 : 1;
            }

            if (leftKnown && rightKnown)
            {
                int rttCompare = left.Latency.RttMs.Value.CompareTo(right.Latency.RttMs.Value);
                if (rttCompare != 0)
                {
                    return rttCompare;
                }
            }

            int slotCompare = preferMoreOpenSlots
                ? right.OpenSlots.CompareTo(left.OpenSlots)
                : left.OpenSlots.CompareTo(right.OpenSlots);
            if (slotCompare != 0)
            {
                return slotCompare;
            }

            return StringComparer.Ordinal.Compare(left.RoomId.Value, right.RoomId.Value);
        }
    }

    /// <summary>
    /// Monotonic query-generation gate that discards late directory or room-code responses.
    /// </summary>
    public sealed class DirectoryQueryGenerationGate
    {
        private int _currentGeneration;

        public int CurrentGeneration => Volatile.Read(ref _currentGeneration);

        public int BeginQuery()
        {
            return Interlocked.Increment(ref _currentGeneration);
        }

        public int Invalidate()
        {
            return Interlocked.Increment(ref _currentGeneration);
        }

        public bool IsCurrent(int generation)
        {
            return generation > 0 && generation == CurrentGeneration;
        }
    }
}
