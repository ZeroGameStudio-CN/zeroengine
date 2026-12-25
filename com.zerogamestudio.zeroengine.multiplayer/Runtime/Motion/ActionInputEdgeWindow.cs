using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Motion
{
    public enum ActionEdgePressKind : byte
    {
        Press = 0,
        Release = 1
    }

    public enum ActionEdgeAckStatus : byte
    {
        Accepted = 0,
        Executed = 1,
        Duplicate = 2,
        Rejected = 3,
        Expired = 4
    }

    /// <summary>
    /// Immutable discrete action edge (attack, skill, jump, dash, release) with independent sequence
    /// identity so retransmissions and combat rejections never stall locomotion or combo chaining.
    /// </summary>
    public readonly struct ActionInputEdge : IEquatable<ActionInputEdge>
    {
        public readonly uint Epoch;
        public readonly uint EdgeSequence;
        public readonly uint OriginTick;
        public readonly uint ActionMask;
        public readonly ActionEdgePressKind PressKind;
        public readonly sbyte DirectionX;
        public readonly sbyte DirectionY;

        public ActionInputEdge(
            uint epoch,
            uint edgeSequence,
            uint originTick,
            uint actionMask,
            ActionEdgePressKind pressKind = ActionEdgePressKind.Press,
            sbyte directionX = 0,
            sbyte directionY = 0)
        {
            Epoch = epoch;
            EdgeSequence = edgeSequence;
            OriginTick = originTick;
            ActionMask = actionMask;
            PressKind = pressKind;
            DirectionX = directionX;
            DirectionY = directionY;
        }

        public bool IsValid => EdgeSequence != 0u && ActionMask != 0u;

        public bool Equals(ActionInputEdge other) =>
            Epoch == other.Epoch
            && EdgeSequence == other.EdgeSequence
            && OriginTick == other.OriginTick
            && ActionMask == other.ActionMask
            && PressKind == other.PressKind
            && DirectionX == other.DirectionX
            && DirectionY == other.DirectionY;

        public override bool Equals(object obj) => obj is ActionInputEdge other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(Epoch, EdgeSequence, OriginTick, ActionMask, (byte)PressKind, DirectionX, DirectionY);
    }

    /// <summary>
    /// Owner-side bounded FIFO window of unacknowledged discrete action edges.
    /// Decouples local combo/action capture from RTT reconciliation delay while emitting up to K
    /// newest unacknowledged edges per outbound input packet.
    /// </summary>
    public sealed class ActionInputEdgeQueue
    {
        private readonly ActionInputEdge[] _ring;
        private int _head;
        private int _count;
        private uint _epoch;
        private uint _nextSequence = 1u;
        private uint _acknowledgedSequence;

        public ActionInputEdgeQueue(int capacity = 32)
        {
            if (capacity < 4)
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be >= 4.");
            _ring = new ActionInputEdge[capacity];
        }

        public int Capacity => _ring.Length;
        public int Count => _count;
        public uint Epoch => _epoch;
        public uint AcknowledgedSequence => _acknowledgedSequence;
        public uint LatestSequence => _count == 0 ? 0u : _ring[(_head + _count - 1) % _ring.Length].EdgeSequence;

        private static bool IsNewer(uint a, uint b) => unchecked((int)(a - b)) > 0;

        public void Reset(uint newEpoch)
        {
            Array.Clear(_ring, 0, _ring.Length);
            _head = 0;
            _count = 0;
            _epoch = newEpoch;
            _nextSequence = 1u;
            _acknowledgedSequence = 0u;
        }

        public ActionInputEdge Enqueue(
            uint originTick,
            uint actionMask,
            ActionEdgePressKind pressKind = ActionEdgePressKind.Press,
            sbyte directionX = 0,
            sbyte directionY = 0)
        {
            if (actionMask == 0u)
                throw new ArgumentOutOfRangeException(nameof(actionMask), "ActionMask must be non-zero.");

            uint seq = _nextSequence++;
            if (_nextSequence == 0u)
                _nextSequence = 1u;

            var edge = new ActionInputEdge(_epoch, seq, originTick, actionMask, pressKind, directionX, directionY);
            if (_count == _ring.Length)
            {
                // Drop oldest unacknowledged edge when local queue overflows.
                _ring[_head] = default;
                _head = (_head + 1) % _ring.Length;
                _count--;
            }

            int tail = (_head + _count) % _ring.Length;
            _ring[tail] = edge;
            _count++;
            return edge;
        }

        public int AcknowledgeThrough(uint epoch, uint committedSequence)
        {
            if (epoch != _epoch || committedSequence == 0u)
                return 0;
            if (_acknowledgedSequence != 0u && !IsNewer(committedSequence, _acknowledgedSequence))
                return 0;

            _acknowledgedSequence = committedSequence;
            int removed = 0;
            while (_count > 0 && !IsNewer(_ring[_head].EdgeSequence, committedSequence))
            {
                _ring[_head] = default;
                _head = (_head + 1) % _ring.Length;
                _count--;
                removed++;
            }
            return removed;
        }

        /// <summary>
        /// Copies up to <paramref name="maxWireCount"/> most recent unacknowledged edges in ascending
        /// sequence order for inclusion in an outbound input packet.
        /// </summary>
        public int CopyUnackedWindow(int maxWireCount, List<ActionInputEdge> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            if (maxWireCount <= 0 || _count == 0)
                return 0;

            int take = Math.Min(maxWireCount, _count);
            int startOffset = _count - take;
            for (int i = 0; i < take; i++)
            {
                int idx = (_head + startOffset + i) % _ring.Length;
                destination.Add(_ring[idx]);
            }
            return take;
        }
    }

    /// <summary>
    /// Server-side epoch-scoped deduplicator for discrete <see cref="ActionInputEdge"/> events.
    /// Guarantees idempotent duplicate handling without ever rejecting same-tick locomotion.
    /// </summary>
    public sealed class AuthorityActionEdgeDeduplicator
    {
        private readonly int _windowSize;
        private uint _epoch;
        private uint _highestSequence;
        private ulong _seenMask;

        public AuthorityActionEdgeDeduplicator(int windowSize = 64)
        {
            if (windowSize < 1 || windowSize > 64)
                throw new ArgumentOutOfRangeException(nameof(windowSize), "Window size must be in 1..64.");
            _windowSize = windowSize;
        }

        public uint Epoch => _epoch;
        public uint HighestAcceptedSequence => _highestSequence;

        private static bool IsNewer(uint a, uint b) => unchecked((int)(a - b)) > 0;

        public void Reset(uint newEpoch)
        {
            _epoch = newEpoch;
            _highestSequence = 0u;
            _seenMask = 0ul;
        }

        public bool TryAccept(
            in ActionInputEdge edge,
            uint currentAuthorityTick,
            uint maxAgeTicks,
            out ActionEdgeAckStatus status)
        {
            if (!edge.IsValid)
            {
                status = ActionEdgeAckStatus.Rejected;
                return false;
            }
            if (edge.Epoch != _epoch)
            {
                status = ActionEdgeAckStatus.Expired;
                return false;
            }
            if (maxAgeTicks > 0u && currentAuthorityTick > edge.OriginTick
                && unchecked(currentAuthorityTick - edge.OriginTick) > maxAgeTicks)
            {
                status = ActionEdgeAckStatus.Expired;
                return false;
            }

            if (_highestSequence == 0u)
            {
                _highestSequence = edge.EdgeSequence;
                _seenMask = 1ul;
                status = ActionEdgeAckStatus.Accepted;
                return true;
            }

            if (IsNewer(edge.EdgeSequence, _highestSequence))
            {
                uint delta = unchecked(edge.EdgeSequence - _highestSequence);
                if (delta >= 64u)
                    _seenMask = 1ul;
                else
                    _seenMask = (_seenMask << (int)delta) | 1ul;
                _highestSequence = edge.EdgeSequence;
                status = ActionEdgeAckStatus.Accepted;
                return true;
            }

            uint age = unchecked(_highestSequence - edge.EdgeSequence);
            if (age >= (uint)_windowSize)
            {
                status = ActionEdgeAckStatus.Expired;
                return false;
            }

            ulong bit = 1ul << (int)age;
            if ((_seenMask & bit) != 0ul)
            {
                status = ActionEdgeAckStatus.Duplicate;
                return false;
            }

            _seenMask |= bit;
            status = ActionEdgeAckStatus.Accepted;
            return true;
        }
    }
}
