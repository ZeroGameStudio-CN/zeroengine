using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Presence
{
    public readonly struct SeatFocusLink : IEquatable<SeatFocusLink>
    {
        public SeatFocusLink(
            byte observerSeatIndex,
            ulong observerOccupancyGeneration,
            byte targetSeatIndex,
            ulong targetOccupancyGeneration,
            uint stateEpoch,
            uint revision)
        {
            ObserverSeatIndex = observerSeatIndex;
            ObserverOccupancyGeneration = observerOccupancyGeneration;
            TargetSeatIndex = targetSeatIndex;
            TargetOccupancyGeneration = targetOccupancyGeneration;
            StateEpoch = stateEpoch;
            Revision = revision;
        }

        public byte ObserverSeatIndex { get; }
        public ulong ObserverOccupancyGeneration { get; }
        public byte TargetSeatIndex { get; }
        public ulong TargetOccupancyGeneration { get; }
        public uint StateEpoch { get; }
        public uint Revision { get; }

        public bool Equals(SeatFocusLink other)
        {
            return ObserverSeatIndex == other.ObserverSeatIndex &&
                   ObserverOccupancyGeneration == other.ObserverOccupancyGeneration &&
                   TargetSeatIndex == other.TargetSeatIndex &&
                   TargetOccupancyGeneration == other.TargetOccupancyGeneration &&
                   StateEpoch == other.StateEpoch &&
                   Revision == other.Revision;
        }

        public override bool Equals(object obj)
        {
            return obj is SeatFocusLink other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                ObserverSeatIndex,
                ObserverOccupancyGeneration,
                TargetSeatIndex,
                TargetOccupancyGeneration,
                StateEpoch,
                Revision);
        }

        public static bool operator ==(SeatFocusLink left, SeatFocusLink right) => left.Equals(right);
        public static bool operator !=(SeatFocusLink left, SeatFocusLink right) => !left.Equals(right);
    }

    public readonly struct SeatFocusBaselineSnapshot
    {
        private readonly IReadOnlyList<SeatFocusLink> _links;

        public SeatFocusBaselineSnapshot(
            SessionId sessionId,
            uint stateEpoch,
            uint revision,
            IReadOnlyList<SeatFocusLink> links)
        {
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            Revision = revision;
            _links = links ?? Array.Empty<SeatFocusLink>();
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public uint Revision { get; }
        public IReadOnlyList<SeatFocusLink> Links => _links ?? Array.Empty<SeatFocusLink>();
    }

    /// <summary>
    /// Tracks observer-to-target focus links keyed by (ObserverSeat, ObserverOccGen, TargetSeat, TargetOccGen)
    /// with bidirectional cleanup when either observer OR target leaves/expires/is revoked/rebound,
    /// receiver visibility filtering, late-join baseline projection, and multi-watcher counts.
    /// </summary>
    public sealed class SeatFocusRegistry
    {
        private sealed class SeatEntry
        {
            public bool IsBound;
            public ulong OccupancyGeneration;
            public bool HasTarget;
            public SeatFocusLink ActiveLink;
            public readonly HashSet<byte> Watchers = new HashSet<byte>();

            public void Reset()
            {
                IsBound = false;
                OccupancyGeneration = 0ul;
                HasTarget = false;
                ActiveLink = default(SeatFocusLink);
                Watchers.Clear();
            }
        }

        private readonly SeatEntry[] _seats = new SeatEntry[PointerPresenceConstants.MaxSeats];
        private readonly bool _allowSelfFocus;
        private readonly PresenceDiagnostics _diagnostics;
        private Func<int, SeatFocusLink, bool> _visibilityFilter;

        private SessionId _sessionId;
        private uint _stateEpoch = 1u;
        private uint _revision;
        private int _activeLinkCount;

        public SeatFocusRegistry(
            bool allowSelfFocus = false,
            Func<int, SeatFocusLink, bool> visibilityFilter = null,
            PresenceDiagnostics diagnostics = null)
        {
            _allowSelfFocus = allowSelfFocus;
            _visibilityFilter = visibilityFilter;
            _diagnostics = diagnostics ?? new PresenceDiagnostics();

            for (int i = 0; i < _seats.Length; i++)
            {
                _seats[i] = new SeatEntry();
            }
        }

        public SessionId SessionId => _sessionId;
        public uint StateEpoch => _stateEpoch;
        public uint Revision => _revision;
        public int ActiveLinkCount => _activeLinkCount;
        public bool AllowSelfFocus => _allowSelfFocus;
        public PresenceDiagnostics Diagnostics => _diagnostics;

        public void SetVisibilityFilter(Func<int, SeatFocusLink, bool> visibilityFilter)
        {
            _visibilityFilter = visibilityFilter;
        }

        public void BeginSession(SessionId sessionId, uint stateEpoch)
        {
            _sessionId = sessionId;
            _stateEpoch = stateEpoch == 0u ? 1u : stateEpoch;
            _revision = 0u;
            _activeLinkCount = 0;
            for (int i = 0; i < _seats.Length; i++)
            {
                _seats[i].Reset();
            }

            _diagnostics.SetActiveFocusLinks(0);
        }

        public void Clear()
        {
            BeginSession(default(SessionId), 1u);
        }

        /// <summary>
        /// Binds a seat occupancy. If the seat was previously occupied (seat reuse), any links
        /// involving the prior occupancy (both outgoing and incoming) are automatically purged first.
        /// </summary>
        public IReadOnlyList<SeatFocusLink> OnSeatBound(int seatIndex, ulong occupancyGeneration)
        {
            if (seatIndex < 0 || seatIndex >= _seats.Length || occupancyGeneration == 0ul)
            {
                return Array.Empty<SeatFocusLink>();
            }

            List<SeatFocusLink> removed = new List<SeatFocusLink>();
            SeatEntry seat = _seats[seatIndex];
            if (seat.IsBound)
            {
                RemoveAllLinksForSeat(seatIndex, removed);
                if (removed.Count > 0)
                {
                    _revision = PointerPresenceConstants.NextSequence(_revision);
                }
            }

            seat.IsBound = true;
            seat.OccupancyGeneration = occupancyGeneration;
            seat.HasTarget = false;
            seat.ActiveLink = default(SeatFocusLink);
            seat.Watchers.Clear();

            return removed;
        }

        /// <summary>
        /// Binds or rebinds a seat on a client mirror registry without advancing the local revision counter
        /// so authoritative server revision numbers on the incoming delta remain strictly monotonic.
        /// </summary>
        public IReadOnlyList<SeatFocusLink> BindSeatForMirror(int seatIndex, ulong occupancyGeneration)
        {
            if (seatIndex < 0 || seatIndex >= _seats.Length || occupancyGeneration == 0ul)
            {
                return Array.Empty<SeatFocusLink>();
            }

            List<SeatFocusLink> removed = new List<SeatFocusLink>();
            SeatEntry seat = _seats[seatIndex];
            if (seat.IsBound)
            {
                if (seat.OccupancyGeneration == occupancyGeneration)
                {
                    return Array.Empty<SeatFocusLink>();
                }

                RemoveAllLinksForSeat(seatIndex, removed);
            }

            seat.IsBound = true;
            seat.OccupancyGeneration = occupancyGeneration;
            seat.HasTarget = false;
            seat.ActiveLink = default(SeatFocusLink);
            seat.Watchers.Clear();

            return removed;
        }

        /// <summary>
        /// Bidirectionally cleans up focus links when a seat leaves, grace-expires, or is revoked:
        /// removes the seat's outgoing focus AND removes every other observer's link targeting this seat.
        /// </summary>
        public IReadOnlyList<SeatFocusLink> OnSeatRevoked(int seatIndex, ulong expectedOccupancyGeneration = 0ul)
        {
            if (seatIndex < 0 || seatIndex >= _seats.Length)
            {
                return Array.Empty<SeatFocusLink>();
            }

            SeatEntry seat = _seats[seatIndex];
            if (!seat.IsBound)
            {
                return Array.Empty<SeatFocusLink>();
            }

            if (expectedOccupancyGeneration != 0ul && seat.OccupancyGeneration != expectedOccupancyGeneration)
            {
                return Array.Empty<SeatFocusLink>();
            }

            List<SeatFocusLink> removed = new List<SeatFocusLink>();
            RemoveAllLinksForSeat(seatIndex, removed);
            if (removed.Count > 0)
            {
                _revision = PointerPresenceConstants.NextSequence(_revision);
            }

            seat.Reset();
            return removed;
        }

        public bool TrySetFocus(
            int observerSeatIndex,
            ulong observerOccupancyGeneration,
            int targetSeatIndex,
            ulong targetOccupancyGeneration,
            out SeatFocusLink link)
        {
            link = default(SeatFocusLink);

            if (!IsValidBoundSeat(observerSeatIndex, observerOccupancyGeneration) ||
                !IsValidBoundSeat(targetSeatIndex, targetOccupancyGeneration))
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            if (!_allowSelfFocus && observerSeatIndex == targetSeatIndex)
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            SeatEntry observer = _seats[observerSeatIndex];
            SeatEntry target = _seats[targetSeatIndex];

            if (observer.HasTarget)
            {
                if (observer.ActiveLink.TargetSeatIndex == targetSeatIndex &&
                    observer.ActiveLink.TargetOccupancyGeneration == targetOccupancyGeneration &&
                    observer.ActiveLink.ObserverOccupancyGeneration == observerOccupancyGeneration)
                {
                    link = observer.ActiveLink;
                    return true;
                }

                RemoveOutgoingLink(observerSeatIndex);
            }

            _revision = PointerPresenceConstants.NextSequence(_revision);
            link = new SeatFocusLink(
                (byte)observerSeatIndex,
                observerOccupancyGeneration,
                (byte)targetSeatIndex,
                targetOccupancyGeneration,
                _stateEpoch,
                _revision);

            observer.HasTarget = true;
            observer.ActiveLink = link;
            target.Watchers.Add((byte)observerSeatIndex);

            _activeLinkCount++;
            _diagnostics.RecordFocusUpdateAccepted();
            _diagnostics.SetActiveFocusLinks(_activeLinkCount);
            return true;
        }

        public bool ClearFocus(int observerSeatIndex, ulong expectedObserverOccupancyGeneration = 0ul)
        {
            if (observerSeatIndex < 0 || observerSeatIndex >= _seats.Length)
            {
                return false;
            }

            SeatEntry observer = _seats[observerSeatIndex];
            if (!observer.IsBound || !observer.HasTarget)
            {
                return false;
            }

            if (expectedObserverOccupancyGeneration != 0ul &&
                observer.OccupancyGeneration != expectedObserverOccupancyGeneration)
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            RemoveOutgoingLink(observerSeatIndex);
            _revision = PointerPresenceConstants.NextSequence(_revision);
            _diagnostics.RecordFocusUpdateAccepted();
            return true;
        }

        /// <summary>
        /// Applies an authoritative server focus-set delta to a client mirror while adopting the
        /// server's monotonic <paramref name="authoritativeRevision"/>. Passing <c>0u</c> falls back
        /// to local <see cref="TrySetFocus"/> revision sequencing for backward compatibility.
        /// </summary>
        public bool TryApplyAuthoritativeSetFocus(
            int observerSeatIndex,
            ulong observerOccupancyGeneration,
            int targetSeatIndex,
            ulong targetOccupancyGeneration,
            uint authoritativeRevision,
            out SeatFocusLink link)
        {
            if (authoritativeRevision == 0u)
            {
                return TrySetFocus(
                    observerSeatIndex,
                    observerOccupancyGeneration,
                    targetSeatIndex,
                    targetOccupancyGeneration,
                    out link);
            }

            link = default(SeatFocusLink);

            if (_revision != 0u && !MessageSequenceGate.IsNewer(authoritativeRevision, _revision))
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            if (!IsValidBoundSeat(observerSeatIndex, observerOccupancyGeneration) ||
                !IsValidBoundSeat(targetSeatIndex, targetOccupancyGeneration))
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            if (!_allowSelfFocus && observerSeatIndex == targetSeatIndex)
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            SeatEntry observer = _seats[observerSeatIndex];
            SeatEntry target = _seats[targetSeatIndex];

            if (observer.HasTarget)
            {
                if (observer.ActiveLink.TargetSeatIndex == targetSeatIndex &&
                    observer.ActiveLink.TargetOccupancyGeneration == targetOccupancyGeneration &&
                    observer.ActiveLink.ObserverOccupancyGeneration == observerOccupancyGeneration)
                {
                    _revision = authoritativeRevision;
                    link = new SeatFocusLink(
                        (byte)observerSeatIndex,
                        observerOccupancyGeneration,
                        (byte)targetSeatIndex,
                        targetOccupancyGeneration,
                        _stateEpoch,
                        _revision);
                    observer.ActiveLink = link;
                    return true;
                }

                RemoveOutgoingLink(observerSeatIndex);
            }

            _revision = authoritativeRevision;
            link = new SeatFocusLink(
                (byte)observerSeatIndex,
                observerOccupancyGeneration,
                (byte)targetSeatIndex,
                targetOccupancyGeneration,
                _stateEpoch,
                _revision);

            observer.HasTarget = true;
            observer.ActiveLink = link;
            target.Watchers.Add((byte)observerSeatIndex);

            _activeLinkCount++;
            _diagnostics.RecordFocusUpdateAccepted();
            _diagnostics.SetActiveFocusLinks(_activeLinkCount);
            return true;
        }

        /// <summary>
        /// Applies an authoritative server focus-clear delta to a client mirror while adopting the
        /// server's monotonic <paramref name="authoritativeRevision"/> even if the link was already absent,
        /// preventing older baselines from regressing mirror state. Passing <c>0u</c> falls back to
        /// local <see cref="ClearFocus"/> for backward compatibility.
        /// </summary>
        public bool TryApplyAuthoritativeClearFocus(
            int observerSeatIndex,
            ulong expectedObserverOccupancyGeneration,
            uint authoritativeRevision)
        {
            if (authoritativeRevision == 0u)
            {
                return ClearFocus(observerSeatIndex, expectedObserverOccupancyGeneration);
            }

            if (_revision != 0u && !MessageSequenceGate.IsNewer(authoritativeRevision, _revision))
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            if (observerSeatIndex < 0 || observerSeatIndex >= _seats.Length)
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            SeatEntry observer = _seats[observerSeatIndex];
            if (observer.IsBound &&
                expectedObserverOccupancyGeneration != 0ul &&
                observer.OccupancyGeneration != expectedObserverOccupancyGeneration)
            {
                _diagnostics.RecordFocusUpdateRejected();
                return false;
            }

            if (observer.IsBound && observer.HasTarget)
            {
                RemoveOutgoingLink(observerSeatIndex);
            }

            _revision = authoritativeRevision;
            _diagnostics.RecordFocusUpdateAccepted();
            return true;
        }

        public bool TryGetTargetOf(int observerSeatIndex, out SeatFocusLink link)
        {
            link = default(SeatFocusLink);
            if (observerSeatIndex < 0 || observerSeatIndex >= _seats.Length)
            {
                return false;
            }

            SeatEntry observer = _seats[observerSeatIndex];
            if (!observer.IsBound || !observer.HasTarget)
            {
                return false;
            }

            link = observer.ActiveLink;
            return true;
        }

        public int GetTargetSeatOf(int observerSeatIndex)
        {
            return TryGetTargetOf(observerSeatIndex, out SeatFocusLink link)
                ? link.TargetSeatIndex
                : -1;
        }

        public bool IsWatching(int observerSeatIndex, int targetSeatIndex)
        {
            return TryGetTargetOf(observerSeatIndex, out SeatFocusLink link) &&
                   link.TargetSeatIndex == targetSeatIndex;
        }

        public int GetWatcherCount(int targetSeatIndex, ulong expectedTargetOccupancyGeneration = 0ul)
        {
            if (targetSeatIndex < 0 || targetSeatIndex >= _seats.Length)
            {
                return 0;
            }

            SeatEntry target = _seats[targetSeatIndex];
            if (!target.IsBound)
            {
                return 0;
            }

            if (expectedTargetOccupancyGeneration != 0ul &&
                target.OccupancyGeneration != expectedTargetOccupancyGeneration)
            {
                return 0;
            }

            return target.Watchers.Count;
        }

        public bool HasWatchers(int targetSeatIndex, ulong expectedTargetOccupancyGeneration = 0ul)
        {
            return GetWatcherCount(targetSeatIndex, expectedTargetOccupancyGeneration) > 0;
        }

        public IReadOnlyList<SeatFocusLink> GetWatchersOf(int targetSeatIndex, ulong expectedTargetOccupancyGeneration = 0ul)
        {
            if (targetSeatIndex < 0 || targetSeatIndex >= _seats.Length)
            {
                return Array.Empty<SeatFocusLink>();
            }

            SeatEntry target = _seats[targetSeatIndex];
            if (!target.IsBound || target.Watchers.Count == 0)
            {
                return Array.Empty<SeatFocusLink>();
            }

            if (expectedTargetOccupancyGeneration != 0ul &&
                target.OccupancyGeneration != expectedTargetOccupancyGeneration)
            {
                return Array.Empty<SeatFocusLink>();
            }

            List<SeatFocusLink> result = new List<SeatFocusLink>(target.Watchers.Count);
            foreach (byte observerSeat in target.Watchers)
            {
                SeatEntry obs = _seats[observerSeat];
                if (obs.IsBound && obs.HasTarget && obs.ActiveLink.TargetSeatIndex == targetSeatIndex)
                {
                    result.Add(obs.ActiveLink);
                }
            }

            result.Sort((a, b) => a.ObserverSeatIndex.CompareTo(b.ObserverSeatIndex));
            return result;
        }

        public bool IsVisibleToRecipient(int recipientSeatIndex, in SeatFocusLink link)
        {
            if (_visibilityFilter == null)
            {
                return true;
            }

            return _visibilityFilter(recipientSeatIndex, link);
        }

        public IReadOnlyList<int> GetVisibleRecipients(in SeatFocusLink link)
        {
            List<int> recipients = new List<int>(PointerPresenceConstants.MaxSeats);
            for (int i = 0; i < _seats.Length; i++)
            {
                if (!_seats[i].IsBound)
                {
                    continue;
                }

                if (IsVisibleToRecipient(i, in link))
                {
                    recipients.Add(i);
                }
            }

            return recipients;
        }

        /// <summary>
        /// Builds a late-join baseline snapshot. Pass a non-negative recipientSeatIndex to apply
        /// receiver visibility filtering, or -1 for an unfiltered authoritative snapshot.
        /// </summary>
        public SeatFocusBaselineSnapshot BuildBaselineSnapshot(int recipientSeatIndex = -1)
        {
            List<SeatFocusLink> links = new List<SeatFocusLink>(_activeLinkCount);
            for (int i = 0; i < _seats.Length; i++)
            {
                SeatEntry seat = _seats[i];
                if (!seat.IsBound || !seat.HasTarget)
                {
                    continue;
                }

                if (recipientSeatIndex >= 0 && !IsVisibleToRecipient(recipientSeatIndex, in seat.ActiveLink))
                {
                    continue;
                }

                links.Add(seat.ActiveLink);
            }

            return new SeatFocusBaselineSnapshot(_sessionId, _stateEpoch, _revision, links);
        }

        /// <summary>
        /// Hydrates a client-side mirror registry from a late-join baseline snapshot.
        /// </summary>
        public bool ApplyBaselineSnapshot(in SeatFocusBaselineSnapshot baseline)
        {
            if (baseline.StateEpoch == 0u)
            {
                return false;
            }

            bool sameOrUnboundSession =
                (!_sessionId.IsEmpty && _sessionId == baseline.SessionId) ||
                (_sessionId.IsEmpty && _revision != 0u);
            if (sameOrUnboundSession)
            {
                if (baseline.StateEpoch != _stateEpoch)
                {
                    if (_stateEpoch != 0u && !MessageSequenceGate.IsNewer(baseline.StateEpoch, _stateEpoch))
                    {
                        return false;
                    }
                }
                else if (_revision != 0u)
                {
                    if (baseline.Revision == 0u || !MessageSequenceGate.IsNewer(baseline.Revision, _revision))
                    {
                        return false;
                    }
                }
            }

            BeginSession(baseline.SessionId, baseline.StateEpoch);
            IReadOnlyList<SeatFocusLink> links = baseline.Links;

            for (int i = 0; i < links.Count; i++)
            {
                SeatFocusLink link = links[i];
                if (link.ObserverSeatIndex >= _seats.Length || link.TargetSeatIndex >= _seats.Length ||
                    link.ObserverOccupancyGeneration == 0ul || link.TargetOccupancyGeneration == 0ul)
                {
                    continue;
                }

                EnsureBoundForBaseline(link.ObserverSeatIndex, link.ObserverOccupancyGeneration);
                EnsureBoundForBaseline(link.TargetSeatIndex, link.TargetOccupancyGeneration);

                SeatEntry obs = _seats[link.ObserverSeatIndex];
                SeatEntry tgt = _seats[link.TargetSeatIndex];
                if (obs.OccupancyGeneration != link.ObserverOccupancyGeneration ||
                    tgt.OccupancyGeneration != link.TargetOccupancyGeneration)
                {
                    continue;
                }

                if (!_allowSelfFocus && link.ObserverSeatIndex == link.TargetSeatIndex)
                {
                    continue;
                }

                if (obs.HasTarget)
                {
                    RemoveOutgoingLink(link.ObserverSeatIndex);
                }

                obs.HasTarget = true;
                obs.ActiveLink = link;
                tgt.Watchers.Add(link.ObserverSeatIndex);
                _activeLinkCount++;
            }

            _revision = baseline.Revision;
            _diagnostics.SetActiveFocusLinks(_activeLinkCount);
            return true;
        }

        private void EnsureBoundForBaseline(byte seatIndex, ulong occGen)
        {
            SeatEntry seat = _seats[seatIndex];
            if (!seat.IsBound || occGen > seat.OccupancyGeneration)
            {
                if (seat.IsBound)
                {
                    RemoveAllLinksForSeat(seatIndex, null);
                }

                seat.IsBound = true;
                seat.OccupancyGeneration = occGen;
            }
        }

        private bool IsValidBoundSeat(int seatIndex, ulong expectedOccGen)
        {
            if (seatIndex < 0 || seatIndex >= _seats.Length || expectedOccGen == 0ul)
            {
                return false;
            }

            SeatEntry seat = _seats[seatIndex];
            return seat.IsBound && seat.OccupancyGeneration == expectedOccGen;
        }

        private void RemoveOutgoingLink(int observerSeatIndex)
        {
            SeatEntry observer = _seats[observerSeatIndex];
            if (!observer.HasTarget)
            {
                return;
            }

            byte targetSeatIndex = observer.ActiveLink.TargetSeatIndex;
            if (targetSeatIndex < _seats.Length)
            {
                _seats[targetSeatIndex].Watchers.Remove((byte)observerSeatIndex);
            }

            observer.HasTarget = false;
            observer.ActiveLink = default(SeatFocusLink);

            if (_activeLinkCount > 0)
            {
                _activeLinkCount--;
            }

            _diagnostics.SetActiveFocusLinks(_activeLinkCount);
        }

        private void RemoveAllLinksForSeat(int seatIndex, List<SeatFocusLink> removed)
        {
            SeatEntry seat = _seats[seatIndex];

            // 1. Outgoing link if this seat was an observer.
            if (seat.HasTarget)
            {
                removed?.Add(seat.ActiveLink);
                RemoveOutgoingLink(seatIndex);
            }

            // 2. Incoming links if other seats were watching this seat as target.
            if (seat.Watchers.Count > 0)
            {
                byte[] watchersCopy = new byte[seat.Watchers.Count];
                seat.Watchers.CopyTo(watchersCopy);
                for (int i = 0; i < watchersCopy.Length; i++)
                {
                    byte obsSeat = watchersCopy[i];
                    SeatEntry observer = _seats[obsSeat];
                    if (observer.HasTarget && observer.ActiveLink.TargetSeatIndex == seatIndex)
                    {
                        removed?.Add(observer.ActiveLink);
                        RemoveOutgoingLink(obsSeat);
                    }
                }

                seat.Watchers.Clear();
            }
        }
    }
}
