using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Replication
{
    public enum RoomPropRole : byte
    {
        Generic = 0,
        Ally = 1,
        Neutral = 2,
        Destructible = 3,
        InteractiveDevice = 4,
        AnimatedScenery = 5,
        TimelineClock = 6
    }

    public enum RoomPropApplyResult : byte
    {
        Accepted = 0,
        DuplicateIgnored = 1,
        RejectedInvalid = 2,
        RejectedStaleEpoch = 3,
        RejectedStaleRevision = 4,
        RejectedTerminalImmutable = 5
    }

    /// <summary>
    /// Lightweight immutable state snapshot for a room-scoped replicated prop, ally,
    /// destructible, animated scenery element, minigame device, or timeline clock.
    /// </summary>
    public sealed class RoomPropState
    {
        public const int MaxCustomPayloadBytes = 4096;

        public RoomPropState(
            string propId,
            uint roomEpoch,
            RoomPropRole role,
            uint revision,
            int phase = 0,
            int currentDurability = 0,
            int maxDurability = 0,
            uint stateFlags = 0u,
            float scalarA = 0f,
            float scalarB = 0f,
            float scalarC = 0f,
            float scalarD = 0f,
            bool isTerminal = false,
            byte[] customPayload = null)
        {
            if (string.IsNullOrWhiteSpace(propId))
                throw new ArgumentException("Prop id is required.", nameof(propId));
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch), "Room epoch must be non-zero.");
            if (float.IsNaN(scalarA) || float.IsInfinity(scalarA) ||
                float.IsNaN(scalarB) || float.IsInfinity(scalarB) ||
                float.IsNaN(scalarC) || float.IsInfinity(scalarC) ||
                float.IsNaN(scalarD) || float.IsInfinity(scalarD))
                throw new ArgumentOutOfRangeException(nameof(scalarA), "Prop scalar values must be finite.");
            if (customPayload != null && customPayload.Length > MaxCustomPayloadBytes)
                throw new ArgumentOutOfRangeException(nameof(customPayload), "Custom payload exceeds maximum size.");

            PropId = propId.Trim();
            RoomEpoch = roomEpoch;
            Role = role;
            Revision = revision;
            Phase = phase;
            CurrentDurability = currentDurability;
            MaxDurability = maxDurability;
            StateFlags = stateFlags;
            ScalarA = scalarA;
            ScalarB = scalarB;
            ScalarC = scalarC;
            ScalarD = scalarD;
            IsTerminal = isTerminal;
            _customPayload = customPayload == null || customPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])customPayload.Clone();
        }

        private readonly byte[] _customPayload;

        public string PropId { get; }
        public uint RoomEpoch { get; }
        public RoomPropRole Role { get; }
        public uint Revision { get; }
        public int Phase { get; }
        public int CurrentDurability { get; }
        public int MaxDurability { get; }
        public uint StateFlags { get; }
        public float ScalarA { get; }
        public float ScalarB { get; }
        public float ScalarC { get; }
        public float ScalarD { get; }
        public bool IsTerminal { get; }
        public int CustomPayloadLength => _customPayload.Length;

        public byte[] CopyCustomPayload() =>
            _customPayload.Length == 0 ? Array.Empty<byte>() : (byte[])_customPayload.Clone();

        public RoomPropState WithRevision(uint nextRevision) =>
            new RoomPropState(
                PropId,
                RoomEpoch,
                Role,
                nextRevision,
                Phase,
                CurrentDurability,
                MaxDurability,
                StateFlags,
                ScalarA,
                ScalarB,
                ScalarC,
                ScalarD,
                IsTerminal,
                _customPayload);

        public RoomPropState WithTerminal(uint nextRevision, uint? nextFlags = null) =>
            new RoomPropState(
                PropId,
                RoomEpoch,
                Role,
                nextRevision,
                Phase,
                0,
                MaxDurability,
                nextFlags ?? StateFlags,
                ScalarA,
                ScalarB,
                ScalarC,
                ScalarD,
                isTerminal: true,
                customPayload: _customPayload);
    }

    /// <summary>
    /// Monotonically ordered room-scoped triggered presentation/animation cue
    /// (for example background character animations, phase transitions, VFX triggers).
    /// </summary>
    public sealed class RoomCueEvent
    {
        public const int MaxPayloadBytes = 2048;

        public RoomCueEvent(
            uint roomEpoch,
            ulong eventId,
            string propId,
            int channel,
            string cueKey,
            int paramInt = 0,
            float paramFloat = 0f,
            byte[] payload = null)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (eventId == 0ul)
                throw new ArgumentOutOfRangeException(nameof(eventId));
            if (string.IsNullOrWhiteSpace(propId))
                throw new ArgumentException("Prop id is required.", nameof(propId));
            if (string.IsNullOrWhiteSpace(cueKey))
                throw new ArgumentException("Cue key is required.", nameof(cueKey));
            if (float.IsNaN(paramFloat) || float.IsInfinity(paramFloat))
                throw new ArgumentOutOfRangeException(nameof(paramFloat), "Cue float parameter must be finite.");
            if (payload != null && payload.Length > MaxPayloadBytes)
                throw new ArgumentOutOfRangeException(nameof(payload));

            RoomEpoch = roomEpoch;
            EventId = eventId;
            PropId = propId.Trim();
            Channel = channel;
            CueKey = cueKey.Trim();
            ParamInt = paramInt;
            ParamFloat = paramFloat;
            _payload = payload == null || payload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])payload.Clone();
        }

        private readonly byte[] _payload;

        public uint RoomEpoch { get; }
        public ulong EventId { get; }
        public string PropId { get; }
        public int Channel { get; }
        public string CueKey { get; }
        public int ParamInt { get; }
        public float ParamFloat { get; }
        public int PayloadLength => _payload.Length;

        public byte[] CopyPayload() =>
            _payload.Length == 0 ? Array.Empty<byte>() : (byte[])_payload.Clone();
    }

    /// <summary>
    /// SDK-neutral authoritative state registry and client mirror for room-scoped props
    /// and triggered room cues. Supports late-join baseline capture/apply, monotonic revisions,
    /// irreversible terminal transitions, and bounded cue replay.
    /// </summary>
    public sealed class ReplicatedRoomPropRegistry
    {
        public const int DefaultMaxRecentCues = 128;

        private readonly Dictionary<string, RoomPropState> _props = new Dictionary<string, RoomPropState>(StringComparer.Ordinal);
        private readonly Queue<RoomCueEvent> _recentCues = new Queue<RoomCueEvent>();
        private readonly HashSet<ulong> _acceptedCueIds = new HashSet<ulong>();
        private readonly Queue<ulong> _acceptedCueOrder = new Queue<ulong>();
        private readonly int _maxRecentCues;
        private ulong _lastCueEventId;
        private ulong _baselineCueWatermark;

        public ReplicatedRoomPropRegistry(uint initialRoomEpoch = 1u, int maxRecentCues = DefaultMaxRecentCues)
        {
            if (initialRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(initialRoomEpoch));
            if (maxRecentCues < 8)
                throw new ArgumentOutOfRangeException(nameof(maxRecentCues));

            RoomEpoch = initialRoomEpoch;
            _maxRecentCues = maxRecentCues;
        }

        public uint RoomEpoch { get; private set; }
        public int PropCount => _props.Count;
        public ulong LastCueEventId => _lastCueEventId;

        public event Action<RoomPropState> PropChanged;
        public event Action<RoomCueEvent> CueAccepted;

        public void BeginRoom(uint nextRoomEpoch)
        {
            if (nextRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(nextRoomEpoch));

            RoomEpoch = nextRoomEpoch;
            _props.Clear();
            _recentCues.Clear();
            _acceptedCueIds.Clear();
            _acceptedCueOrder.Clear();
            _lastCueEventId = 0ul;
            _baselineCueWatermark = 0ul;
        }

        /// <summary>
        /// Host-side upsert that monotonically bumps revision for the target prop and returns
        /// the published immutable state. Rejects updates to an already-terminal prop.
        /// </summary>
        public bool TryPublishHostState(RoomPropState draft, out RoomPropState published)
        {
            published = null;
            if (draft == null || draft.RoomEpoch != RoomEpoch)
                return false;

            uint nextRevision = 1u;
            if (_props.TryGetValue(draft.PropId, out RoomPropState existing))
            {
                if (existing.IsTerminal || existing.Revision == uint.MaxValue)
                    return false;
                nextRevision = existing.Revision + 1u;
            }

            published = draft.Revision == nextRevision ? draft : draft.WithRevision(nextRevision);
            _props[published.PropId] = published;
            PropChanged?.Invoke(published);
            return true;
        }

        public bool TryMarkHostTerminal(string propId, uint? stateFlags, out RoomPropState published)
        {
            published = null;
            if (string.IsNullOrWhiteSpace(propId))
                return false;

            string key = propId.Trim();
            if (!_props.TryGetValue(key, out RoomPropState existing))
                return false;

            if (existing.IsTerminal || existing.Revision == uint.MaxValue)
            {
                published = existing;
                return false;
            }

            uint nextRevision = existing.Revision + 1u;
            published = existing.WithTerminal(nextRevision, stateFlags);
            _props[key] = published;
            PropChanged?.Invoke(published);
            return true;
        }

        public RoomCueEvent PublishHostCue(
            string propId,
            int channel,
            string cueKey,
            int paramInt = 0,
            float paramFloat = 0f,
            byte[] payload = null)
        {
            _lastCueEventId = _lastCueEventId == ulong.MaxValue ? 1ul : _lastCueEventId + 1ul;
            var cue = new RoomCueEvent(
                RoomEpoch,
                _lastCueEventId,
                propId,
                channel,
                cueKey,
                paramInt,
                paramFloat,
                payload);
            RecordCue(cue);
            CueAccepted?.Invoke(cue);
            return cue;
        }

        public RoomPropApplyResult TryApplyRemoteState(RoomPropState incoming)
        {
            if (incoming == null || incoming.Revision == 0u)
                return RoomPropApplyResult.RejectedInvalid;

            if (incoming.RoomEpoch != RoomEpoch)
                return RoomPropApplyResult.RejectedStaleEpoch;

            if (_props.TryGetValue(incoming.PropId, out RoomPropState existing))
            {
                if (existing.IsTerminal)
                {
                    return incoming.IsTerminal && incoming.Revision == existing.Revision
                        ? RoomPropApplyResult.DuplicateIgnored
                        : RoomPropApplyResult.RejectedTerminalImmutable;
                }

                if (incoming.Revision == existing.Revision)
                    return RoomPropApplyResult.DuplicateIgnored;

                if (incoming.Revision < existing.Revision)
                    return RoomPropApplyResult.RejectedStaleRevision;
            }

            _props[incoming.PropId] = incoming;
            PropChanged?.Invoke(incoming);
            return RoomPropApplyResult.Accepted;
        }

        public bool TryApplyRemoteCue(RoomCueEvent cue)
        {
            if (cue == null || cue.RoomEpoch != RoomEpoch)
                return false;

            if (cue.EventId <= _baselineCueWatermark)
                return false;

            if (_acceptedCueIds.Contains(cue.EventId))
                return false;

            if (_lastCueEventId >= (ulong)_maxRecentCues &&
                cue.EventId <= _lastCueEventId - (ulong)_maxRecentCues)
            {
                return false;
            }

            if (cue.EventId > _lastCueEventId)
                _lastCueEventId = cue.EventId;

            RecordCue(cue);
            CueAccepted?.Invoke(cue);
            return true;
        }

        public bool TryApplyBaseline(
            uint roomEpoch,
            IReadOnlyList<RoomPropState> baselineProps,
            ulong cueWatermark)
        {
            if (roomEpoch == 0u)
                return false;

            if (roomEpoch < RoomEpoch)
                return false;

            BeginRoom(roomEpoch);
            _baselineCueWatermark = cueWatermark;
            _lastCueEventId = cueWatermark;

            if (baselineProps != null)
            {
                for (int i = 0; i < baselineProps.Count; i++)
                {
                    RoomPropState state = baselineProps[i];
                    if (state == null || state.RoomEpoch != roomEpoch || state.Revision == 0u)
                        continue;

                    _props[state.PropId] = state;
                    PropChanged?.Invoke(state);
                }
            }

            return true;
        }

        public bool TryGetProp(string propId, out RoomPropState state)
        {
            state = null;
            if (string.IsNullOrWhiteSpace(propId))
                return false;
            return _props.TryGetValue(propId.Trim(), out state);
        }

        public RoomPropState[] CopySnapshot()
        {
            if (_props.Count == 0)
                return Array.Empty<RoomPropState>();

            var result = new RoomPropState[_props.Count];
            int idx = 0;
            foreach (RoomPropState state in _props.Values)
                result[idx++] = state;

            Array.Sort(result, (a, b) => StringComparer.Ordinal.Compare(a.PropId, b.PropId));
            return result;
        }

        public RoomCueEvent[] CopyRecentCues(ulong afterEventId = 0ul)
        {
            if (_recentCues.Count == 0)
                return Array.Empty<RoomCueEvent>();

            var list = new List<RoomCueEvent>(_recentCues.Count);
            foreach (RoomCueEvent cue in _recentCues)
            {
                if (cue.EventId > afterEventId)
                    list.Add(cue);
            }
            return list.ToArray();
        }

        private void RecordCue(RoomCueEvent cue)
        {
            _recentCues.Enqueue(cue);
            while (_recentCues.Count > _maxRecentCues)
                _recentCues.Dequeue();

            if (_acceptedCueIds.Add(cue.EventId))
            {
                _acceptedCueOrder.Enqueue(cue.EventId);
                while (_acceptedCueOrder.Count > _maxRecentCues * 2)
                    _acceptedCueIds.Remove(_acceptedCueOrder.Dequeue());
            }
        }
    }
}
