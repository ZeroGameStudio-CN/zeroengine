using System;

namespace ZeroEngine.Multiplayer.Replication
{
    public enum EventLedgerRejection : byte
    {
        None,
        InvalidEventId,
        Duplicate,
        TooOld,
        Ambiguous
    }

    /// <summary>Accepts a nonzero event once within the newest 64 sequence positions.</summary>
    public sealed class SlidingWindowEventLedger
    {
        private ulong _acceptedWindow;

        public const int WindowSize = 64;
        public bool HasAcceptedEvent { get; private set; }
        public uint NewestAcceptedEventId { get; private set; }

        public bool TryAccept(uint eventId, out EventLedgerRejection rejection)
        {
            if (!CanAccept(eventId, out rejection)) return false;

            if (!HasAcceptedEvent)
            {
                HasAcceptedEvent = true;
                NewestAcceptedEventId = eventId;
                _acceptedWindow = 1ul;
            }
            else if (MessageSequenceGate.IsNewer(eventId, NewestAcceptedEventId))
            {
                uint distance = unchecked(eventId - NewestAcceptedEventId);
                _acceptedWindow = distance >= WindowSize ? 1ul : (_acceptedWindow << (int)distance) | 1ul;
                NewestAcceptedEventId = eventId;
            }
            else
            {
                uint distance = unchecked(NewestAcceptedEventId - eventId);
                _acceptedWindow |= 1ul << (int)distance;
            }

            return true;
        }

        public bool CanAccept(uint eventId, out EventLedgerRejection rejection)
        {
            rejection = Classify(eventId);
            return rejection == EventLedgerRejection.None;
        }

        private EventLedgerRejection Classify(uint eventId)
        {
            if (eventId == 0u) return EventLedgerRejection.InvalidEventId;
            if (!HasAcceptedEvent || MessageSequenceGate.IsNewer(eventId, NewestAcceptedEventId))
                return EventLedgerRejection.None;

            uint distance = unchecked(NewestAcceptedEventId - eventId);
            if (distance == MessageSequenceGate.HalfRange) return EventLedgerRejection.Ambiguous;
            if (distance >= WindowSize) return EventLedgerRejection.TooOld;

            return (_acceptedWindow & (1ul << (int)distance)) != 0ul
                ? EventLedgerRejection.Duplicate
                : EventLedgerRejection.None;
        }

        /// <summary>Treats the recovered event and its retained history as already delivered.</summary>
        public void RestoreHighWatermark(uint eventId)
        {
            if (eventId == 0u)
            {
                Reset();
                return;
            }

            HasAcceptedEvent = true;
            NewestAcceptedEventId = eventId;
            _acceptedWindow = ulong.MaxValue;
        }

        public void Reset()
        {
            HasAcceptedEvent = false;
            NewestAcceptedEventId = 0u;
            _acceptedWindow = 0ul;
        }
    }

    public enum TrailingSequenceRejection : byte
    {
        None,
        InvalidSequence,
        Future,
        TooOld,
        NotNewer
    }

    /// <summary>Accepts advancing nonzero intents within the history of an application sequence.</summary>
    public sealed class TrailingSequenceGate
    {
        private readonly MessageSequenceGate _accepted = new();

        public bool HasAcceptedSequence => _accepted.HasAcceptedSequence;
        public uint LastAcceptedSequence => _accepted.LastAcceptedSequence;

        public bool TryAccept(uint sequence, uint applicationSequence, bool applicationSequenceHasWrapped,
            uint maximumHistory, out TrailingSequenceRejection rejection)
        {
            if (maximumHistory == 0u || maximumHistory >= MessageSequenceGate.HalfRange)
                throw new ArgumentOutOfRangeException(nameof(maximumHistory));

            rejection = Classify(sequence, applicationSequence, applicationSequenceHasWrapped, maximumHistory);
            return rejection == TrailingSequenceRejection.None && _accepted.TryAccept(sequence);
        }

        private TrailingSequenceRejection Classify(uint sequence, uint applicationSequence, bool hasWrapped, uint history)
        {
            if (sequence == 0u) return TrailingSequenceRejection.InvalidSequence;
            bool future = hasWrapped
                ? MessageSequenceGate.IsNewer(sequence, applicationSequence)
                : sequence > applicationSequence;
            if (future) return TrailingSequenceRejection.Future;
            if (_accepted.HasAcceptedSequence && !MessageSequenceGate.IsNewer(sequence, _accepted.LastAcceptedSequence))
                return TrailingSequenceRejection.NotNewer;
            if (unchecked(applicationSequence - sequence) > history) return TrailingSequenceRejection.TooOld;
            return TrailingSequenceRejection.None;
        }

        public void Reset() => _accepted.Reset();
    }

    public enum TickWindowRejection : byte
    {
        None,
        InvalidWindow,
        AmbiguousTickDistance,
        TooOld,
        TooFarInFuture
    }

    public static class TickWindowValidator
    {
        public static bool TryValidate(uint inputTick, uint currentTick, uint maximumPastTicks,
            uint maximumFutureTicks, out TickWindowRejection rejection)
        {
            rejection = Classify(inputTick, currentTick, maximumPastTicks, maximumFutureTicks);
            return rejection == TickWindowRejection.None;
        }

        private static TickWindowRejection Classify(uint inputTick, uint currentTick, uint past, uint future)
        {
            if (past >= MessageSequenceGate.HalfRange || future >= MessageSequenceGate.HalfRange)
                return TickWindowRejection.InvalidWindow;

            uint distance = unchecked(inputTick - currentTick);
            if (distance == MessageSequenceGate.HalfRange) return TickWindowRejection.AmbiguousTickDistance;
            if (distance < MessageSequenceGate.HalfRange)
                return distance <= future ? TickWindowRejection.None : TickWindowRejection.TooFarInFuture;

            return unchecked(currentTick - inputTick) <= past ? TickWindowRejection.None : TickWindowRejection.TooOld;
        }
    }
}
